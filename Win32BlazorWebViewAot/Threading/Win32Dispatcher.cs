// Blazor's Dispatcher over the Win32 message queue: inline on the UI thread, scheduled from other threads, and a completed
// queue rejects everything — including UI-thread dispatches — instead of running against a teardown in progress.
//
// A failure here belongs to whoever asked for the work: it faults their task and stops. Reporting is reserved for failures that
// have no awaiter — the work this library deliberately drops, and anything run through the queue's posted callbacks — because
// reporting something the caller already caught turns a handled bug into an unhandled report.

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Runs Blazor work on a Win32 UI thread. A failure faults the awaiting caller's task; only work nobody awaits is
/// reported through the view's unhandled path.
/// </summary>
internal sealed class Win32Dispatcher(
    Win32MessageQueue queue,
    Action<Exception> onUnhandledException
) : Dispatcher
{
    private readonly Win32MessageQueue _queue = queue
        ?? throw new ArgumentNullException(nameof(queue));
    private readonly Action<Exception> _onUnhandledException = onUnhandledException
        ?? throw new ArgumentNullException(nameof(onUnhandledException));

    /// <summary>
    /// Set once the view starts tearing itself down. Failures that are a race with that shutdown are logged rather than
    /// reported, so the same failure outside shutdown stays visible to the application.
    /// </summary>
    private volatile bool _shuttingDown;

    /// <summary>Where suppressed failures are recorded; the view installs its own logger once it has resolved one.</summary>
    internal ILogger Logger { get; set; } = NullLogger<Win32Dispatcher>.Instance;

    /// <inheritdoc />
    public override bool CheckAccess() => _queue.CheckAccess();

    // None of the four overrides below is async. Every one of them runs on Blazor's hottest path — rendering and event
    // dispatch call them several times per frame — and an async method allocates a state machine plus its task even when the work
    // runs inline on this thread. Failures still reach the caller as a faulted task rather than a synchronous throw, matching the
    // documented Dispatcher contract; reporting one here would report twice what the caller already catches.
    /// <inheritdoc />
    public override Task InvokeAsync(Action workItem)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(workItem);

            // A closed queue is expected during teardown, so it faults the caller's task without reaching the unhandled-exception path.
            ThrowIfQueueClosed();
            if (CheckAccess())
            {
                workItem();
                return Task.CompletedTask;
            }

            return _queue.InvokeAsync(workItem);
        }
        catch (Exception exception)
        {
            return Task.FromException(exception);
        }
    }

    /// <inheritdoc />
    public override Task InvokeAsync(Func<Task> workItem)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(workItem);
            ThrowIfQueueClosed();
            if (CheckAccess())
            {
                return workItem(); // The task the callback returns is returned as it stands.
            }

            return _queue.InvokeAsync(() => workItem()).Unwrap();
        }
        catch (Exception exception)
        {
            return Task.FromException(exception);
        }
    }

    /// <inheritdoc />
    public override Task<TResult> InvokeAsync<TResult>(Func<TResult> workItem)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(workItem);
            ThrowIfQueueClosed();
            if (CheckAccess())
            {
                return Task.FromResult(workItem());
            }

            return _queue.InvokeAsync(workItem);
        }
        catch (Exception exception)
        {
            return Task.FromException<TResult>(exception);
        }
    }

    /// <inheritdoc />
    public override Task<TResult> InvokeAsync<TResult>(Func<Task<TResult>> workItem)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(workItem);
            ThrowIfQueueClosed();
            if (CheckAccess())
            {
                return workItem();
            }

            return _queue.InvokeAsync(() => workItem()).Unwrap();
        }
        catch (Exception exception)
        {
            return Task.FromException<TResult>(exception);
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
            TaskScheduler.Default
        );
    }

    /// <summary>
    /// Reports a failure from unawaited work that is already in hand instead of on a task. The same shutdown filtering
    /// <see cref="ObserveUnawaited"/> applies determines whether it reaches the application.
    /// </summary>
    internal void ReportUnawaitedFailure(Exception exception) =>
        ReportFailure(new AggregateException(exception));

    /// <summary>
    /// Marks the start of shutdown. Call it before closing anything, so a failure from work that is already in flight
    /// is recognised as teardown rather than as an application bug.
    /// </summary>
    internal void NotifyShuttingDown()
    {
        _shuttingDown = true;

        // The queue promotes an unclaimed report on its own, so the announcement has to reach it as well.
        _queue.AnnounceShutdown();
    }

    /// <summary>
    /// Whether failures should be read as racing shutdown: either the view said so, or the message loop is already
    /// finished, in which case there is no thread left to hand a report to.
    /// </summary>
    internal bool IsShuttingDown => _shuttingDown || _queue.IsComplete;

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
            LogShutdownRaceSuppressed(Logger, exception, reason);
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

        return IsRendererWordingMatch(exception)
            ? "the renderer no longer has the component that threw"
            : null;
    }

    // Microsoft.AspNetCore.Components' GetRequiredComponentState throws this sentence; it alone identifies the race.
    private const string RendererMissingComponentWording =
        "The renderer does not have a component with ID";

    // One Warning per process about leaning on that sentence; every later suppression stays at Debug. Internal so the unit
    // test can start from a known state — production code only ever takes it.
    internal static int ShutdownRaceWarningPending = 1;

    /// <summary>
    /// Records a failure excused as a race with shutdown, and raises this process's single Warning about the excuse that reads
    /// text. Without that Warning a build quietly stops excusing anything once upstream rewords itself.
    /// </summary>
    internal static void LogShutdownRaceSuppressed(
        ILogger logger,
        Exception exception,
        string reason
    )
    {
        logger.IgnoringShutdownRace(exception, exception.GetType().Name, reason);

        if (
            IsRendererWordingMatch(exception)
            && Interlocked.Exchange(ref ShutdownRaceWarningPending, 0) == 1
        )
        {
            logger.ShutdownRaceWordingDependence(exception, RendererMissingComponentWording);
        }
    }

    /// <summary>
    /// True for the missing-component failure recognised by its wording. The disposal race is told apart by type, so it never
    /// takes this branch.
    /// </summary>
    internal static bool IsRendererWordingMatch(Exception exception) =>
        exception is ArgumentException argumentException
        && argumentException.Message.StartsWith(
            RendererMissingComponentWording,
            StringComparison.Ordinal
        );
}
