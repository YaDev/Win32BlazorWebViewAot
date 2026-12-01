// Blazor's Dispatcher over the Win32 message queue: inline on the UI thread, scheduled from other threads, and a completed
// queue rejects everything — including UI-thread dispatches — instead of running against a teardown in progress.
//
// A failure here belongs to whoever asked for the work: it faults their task and stops. Reporting is reserved for failures that
// have no awaiter — the work this library deliberately drops, and anything run through the queue's posted callbacks — because
// reporting something the caller already caught turns a handled bug into an unhandled report.
// The rules it upholds and why: "Threading" in docs/DESIGN.md.

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Win32BlazorWebViewAot
{
	/// <summary>
	/// Runs Blazor work on a Win32 UI thread. A failure faults the awaiting caller's task; only work nobody awaits is
	/// reported through the view's unhandled path.
	/// </summary>
	internal sealed class Win32Dispatcher(Win32MessageQueue queue, Action<Exception> onUnhandledException) : Dispatcher
	{
		private readonly Win32MessageQueue _queue = queue ?? throw new ArgumentNullException(nameof(queue));
		private readonly Action<Exception> _onUnhandledException = onUnhandledException ?? throw new ArgumentNullException(nameof(onUnhandledException));

		/// <summary>
		/// Set once the view starts tearing itself down. Failures that are a race with that shutdown are logged rather than
		/// reported, so the same failure outside shutdown stays visible to the application.
		/// </summary>
		private volatile bool _shuttingDown;

		/// <summary>Where suppressed failures are recorded; the view installs its own logger once it has resolved one.</summary>
		internal ILogger Logger { get; set; } = NullLogger<Win32Dispatcher>.Instance;

		/// <inheritdoc />
		public override bool CheckAccess() => _queue.CheckAccess();

		/// <inheritdoc />
		public override async Task InvokeAsync(Action workItem)
		{
			ArgumentNullException.ThrowIfNull(workItem);

			// Rejection lives outside the try: a closed queue is expected during teardown and faults the caller's task,
			// but it is not a work failure, so it must not reach the unhandled-exception path.
			ThrowIfQueueClosed();
			try
			{
				if (CheckAccess())
				{
					workItem();
				}
				else
				{
					await _queue.InvokeAsync(workItem).ConfigureAwait(false);
				}
			}
			catch
			{
				// The caller awaits this task and sees the failure. Reporting it as well would double-report every
				// handled bug, and promoting one nobody marks handled would report a failure that was never unhandled.
				throw;
			}
		}

		/// <inheritdoc />
		public override async Task InvokeAsync(Func<Task> workItem)
		{
			ArgumentNullException.ThrowIfNull(workItem);

			ThrowIfQueueClosed();
			try
			{
				if (CheckAccess())
				{
					await workItem().ConfigureAwait(false);
				}
				else
				{
					await _queue.InvokeAsync(() => workItem()).Unwrap().ConfigureAwait(false);
				}
			}
			catch
			{
				throw;
			}
		}

		/// <inheritdoc />
		public override async Task<TResult> InvokeAsync<TResult>(Func<TResult> workItem)
		{
			ArgumentNullException.ThrowIfNull(workItem);

			ThrowIfQueueClosed();
			try
			{
				return CheckAccess() ? workItem() : await _queue.InvokeAsync(workItem).ConfigureAwait(false);
			}
			catch
			{
				throw;
			}
		}

		/// <inheritdoc />
		public override async Task<TResult> InvokeAsync<TResult>(Func<Task<TResult>> workItem)
		{
			ArgumentNullException.ThrowIfNull(workItem);

			ThrowIfQueueClosed();
			try
			{
				return CheckAccess()
					? await workItem().ConfigureAwait(false)
					: await _queue.InvokeAsync(() => workItem()).Unwrap().ConfigureAwait(false);
			}
			catch
			{
				throw;
			}
		}

		/// <summary>
		/// Watches work whose task the caller drops on purpose. Nobody can await it, so a failure would vanish into the finalizer
		/// queue; this is what keeps the unhandled path meaningful now that awaited failures report nothing.
		/// </summary>
		internal void ObserveUnawaited(Task work)
		{
			ArgumentNullException.ThrowIfNull(work);

			if (work.IsFaulted)
			{
				// Failed before the caller could hand it over. Reading Exception also marks it observed, which is correct:
				// it has been reported, so the runtime should not raise it a second time at collection.
				ReportFailure(work.Exception!);
				return;
			}

			if (work.IsCompletedSuccessfully)
			{
				return;
			}

			_ = work.ContinueWith(
				static (faulted, state) => ((Win32Dispatcher)state!).ReportFailure(faulted.Exception!),
				this,
				CancellationToken.None,
				TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
				TaskScheduler.Default);
		}

		/// <summary>
		/// Marks the start of shutdown. Call it before closing anything, so a failure from work that is already in flight
		/// is recognised as racing teardown rather than as an application bug.
		/// </summary>
		internal void NotifyShuttingDown() => _shuttingDown = true;

		/// <summary>
		/// Whether failures should be read as racing shutdown: either the view said so, or the message loop is already
		/// finished, in which case there is no thread left to hand a report to.
		/// </summary>
		private bool IsShuttingDown => _shuttingDown || _queue.IsComplete;

		private void ReportFailure(AggregateException exception)
		{
			var baseException = exception.GetBaseException();

			// A queue that completed mid-work is teardown, not a bug: the same case ThrowIfQueueClosed treats as expected.
			if (baseException is Win32DispatcherException)
			{
				return;
			}

			Report(baseException);
		}

		private void ThrowIfQueueClosed()
		{
			if (_queue.IsComplete)
			{
				throw new Win32DispatcherException("The UI thread is no longer processing work.");
			}
		}

		private void Report(Exception exception)
		{
			// Only shutdown may excuse a failure, and only these two kinds of failure are excused. Outside shutdown both
			// mean something real: an object used after disposal is a bug in whoever used it, and so is rendering into a
			// component the renderer has never heard of. Suppressed failures are logged because the second rule depends on
			// upstream wording — if that changes, the noise reappears here rather than silently swallowing real reports.
			if (TryExplainShutdownRace(exception, IsShuttingDown) is { } reason)
			{
				Logger.IgnoringShutdownRace(exception, exception.GetType().Name, reason);
				return;
			}

			if (CheckAccess())
			{
				_onUnhandledException(exception);
				return;
			}

			_ = _queue.TryPost(() => _onUnhandledException(exception));
		}

		/// <summary>
		/// Returns why <paramref name="exception"/> is a race with shutdown, or <see langword="null"/> when it must be
		/// reported. Nothing about either case can be recognised by type: the first is a plain
		/// <see cref="ObjectDisposedException"/>, and the second comes from
		/// <c>Microsoft.AspNetCore.Components.RenderTree.Renderer.GetRequiredComponentState</c> as a bare
		/// <see cref="ArgumentException"/> with no error code and nothing in <see cref="Exception.Data"/>, so its wording is
		/// all there is to match on. That is why the match is confined to shutdown and every suppression is logged.
		/// </summary>
		internal static string? TryExplainShutdownRace(Exception exception, bool shuttingDown)
		{
			if (!shuttingDown)
			{
				return null;
			}

			if (exception is ObjectDisposedException)
			{
				return "the browser or view it was dispatched to is already gone";
			}

			return IsRendererDisposedRace(exception)
				? "the renderer no longer has the component that threw"
				: null;
		}

		private static bool IsRendererDisposedRace(Exception exception) =>
			exception is ArgumentException argumentException &&
			argumentException.Message.StartsWith("The renderer does not have a component with ID", StringComparison.Ordinal);
	}
}
