using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using LifetimeTests.Components;
using Win32BlazorWebViewAot;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Functions = DirectN.Functions;
using HWND = DirectN.HWND;
using POINT = DirectN.POINT;
using PEEK_MESSAGE_REMOVE_TYPE = DirectN.PEEK_MESSAGE_REMOVE_TYPE;
using SET_WINDOW_POS_FLAGS = DirectN.SET_WINDOW_POS_FLAGS;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// Scenarios 15-17 and 43: exceptions raised inside message handlers, queue subscribers, and the rules about which failures
/// are reported at all. Add new failure-reporting scenarios here.
/// </summary>
internal static partial class Program
{
	// A bug in one handler must not be a hard process crash. WM_MOVE lands on this thread's message loop and
	// OnMoved throws on purpose; the throw starts inside user32, so before the library had an exception boundary it unwound
	// native frames and the runtime failed the process — nothing here could catch it, and the scenario "fails" by never
	// returning. After the boundary the dispatch answers Windows, reports the failure, and this window is still usable.
	private static void ThrowingMessageHandlerIsReported(IServiceProvider services, int delay)
	{
		// The library's failure channel for this boundary: an app sees the exception instead of the process dying with it.
		var reported = new List<Win32UnhandledExceptionEventArgs>();
		EventHandler<Win32UnhandledExceptionEventArgs> watch = (_, args) =>
		{
			lock (reported)
			{
				reported.Add(args);
			}
		};

		Win32Window.UnhandledMessageException += watch;
		try
		{
			MoveUntilHandlerThrows();
		}
		finally
		{
			Win32Window.UnhandledMessageException -= watch;
		}

		if (reported.Count == 0)
		{
			throw new InvalidOperationException(
				"The throwing handler was swallowed: Win32Window.UnhandledMessageException never fired.");
		}

		var first = reported[0].Exception;
		if (first is not InvalidOperationException || !first.Message.Contains("Deliberate handler failure", StringComparison.Ordinal))
		{
			throw new InvalidOperationException($"The boundary reported the wrong exception: {first.GetType().Name}: {first.Message}");
		}

		s_notes.Add($"boundary reported {reported.Count} failure(s) as {first.GetType().Name}");
	}

	/// <summary>A plain top-level window whose WM_MOVE handler always fails, with a marker naming the failure.</summary>
	private sealed class ThrowingWindow(string title) : Win32Window(title)
	{
		/// <summary>Text carried by the exception the handler throws.</summary>
		public string Marker { get; set; } = "Deliberate handler failure";

		protected override void OnMoved() => throw new InvalidOperationException($"{Marker}.");
	}

	/// <summary>Shows a window whose WM_MOVE handler throws, moves it once, and closes it again.</summary>
	private static void MoveUntilHandlerThrows()
	{
		var window = new ThrowingWindow("Win32BlazorWebViewAot.LifetimeTests") { QuitOnDestroy = false };
		window.Show();
		Pump.For(TimeSpan.FromMilliseconds(250));

		if (!GetWindowRect(window.Handle, out var before))
		{
			throw new InvalidOperationException("GetWindowRect failed on a live window.");
		}

		// A move is what raises WM_MOVE. It is dispatched inline on this thread, so the handler throw happens inside the
		// call below rather than in a pump turn we would have to wait for.
		_ = SetWindowPos(
			window.Handle,
			HWND.Null,
			before.Left + 40,
			before.Top + 40,
			0,
			0,
			SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER);
		Pump.For(TimeSpan.FromMilliseconds(250));

		if (window.IsDisposed)
		{
			throw new InvalidOperationException("A throwing handler destroyed the window instead of being reported.");
		}

		// The window must still answer afterwards: the boundary has to leave the message loop working, not merely keep the CLR
		// alive. Closing proves both — WM_CLOSE reaches DefWindowProcW and the instance is torn down normally.
		window.Close();
		WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close after its handler threw");
	}

	// The other half of the boundary's contract: an app that marks a reported failure handled has said it dealt with it, so
	// nothing is promoted to the runtime's unhandled path; one that does not must still see it there. Absence alone proves
	// nothing, so phase A runs first as a control and fails if promotion is not observable in this process at all.
	private static void HandledFlagControlsPromotion(IServiceProvider services, int delay)
	{
		// Phase A (control): no subscriber sets Handled, so the failure must reach TaskScheduler.UnobservedTaskException.
		DrainUnobserved();
		ThrowOnceAndCollect("Deliberate unhandled failure", handled: false);
		if (!UnobservedContains("Deliberate unhandled failure"))
		{
			throw new InvalidOperationException(
				"An unhandled boundary failure never reached the unobserved-task path, so phase B would prove nothing.");
		}

		// Phase B: the same failure with a subscriber that marks it handled must stay out of that path.
		DrainUnobserved();
		ThrowOnceAndCollect("Deliberate suppressed failure", handled: true);
		if (UnobservedContains("Deliberate suppressed failure"))
		{
			throw new InvalidOperationException(
				"Handled was ignored: the failure was promoted to an unhandled exception after a subscriber claimed it.");
		}
	}

	/// <summary>Moves a window whose handler throws once, then gives finalizers a turn so any promotion becomes observable.</summary>
	private static void ThrowOnceAndCollect(string marker, bool handled)
	{
		EventHandler<Win32UnhandledExceptionEventArgs> watch = (_, args) =>
		{
			if (handled)
			{
				args.Handled = true;
			}
		};

		Win32Window.UnhandledMessageException += watch;
		try
		{
			var window = new ThrowingWindow("Win32BlazorWebViewAot.LifetimeTests") { QuitOnDestroy = false, Marker = marker };
			window.Show();
			Pump.For(TimeSpan.FromMilliseconds(150));

			if (!GetWindowRect(window.Handle, out var before))
			{
				throw new InvalidOperationException("GetWindowRect failed on a live window.");
			}

			_ = SetWindowPos(
				window.Handle,
				HWND.Null,
				before.Left + 30,
				before.Top + 30,
				0,
				0,
				SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER);

			Pump.For(TimeSpan.FromMilliseconds(150));
			window.Close();
			WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
		}
		finally
		{
			Win32Window.UnhandledMessageException -= watch;
		}

		// Promotion is a faulted task nobody awaits, so it surfaces when the task is finalized.
		for (var i = 0; i < 2; i++)
		{
			GC.Collect();
			GC.WaitForPendingFinalizers();
		}

		Pump.For(TimeSpan.FromMilliseconds(250));
	}

	/// <summary>
	/// Removes the reports a scenario provoked on purpose from the harness's own fatal list. Every view is subscribed to that list,
	/// because in an application a report is the crash path, so a scenario about reporting has to acknowledge exactly its own
	/// failures and leave anything else there untouched.
	/// </summary>
	private static void AcknowledgeExpectedReports(string marker)
	{
		var kept = s_fatal.Where(entry => !entry.Contains(marker, StringComparison.Ordinal)).ToArray();

		while (!s_fatal.IsEmpty)
		{
			_ = s_fatal.TryDequeue(out _);
		}

		foreach (var entry in kept)
		{
			s_fatal.Enqueue(entry);
		}
	}

	private static void DrainUnobserved()
	{
		while (s_unobserved.TryDequeue(out _))
		{
		}
	}

	private static bool UnobservedContains(string marker) =>
		s_unobserved.ToArray().Any(message => message.Contains(marker, StringComparison.Ordinal));

	// The second entry point of the same boundary: the message-only window that drains Win32MessageQueue is a window
	// procedure too, and its own reporting path can throw — a subscriber to Win32MessageQueue.UnhandledException that fails
	// is called from inside it. Same consequence as scenario 15 (the throw starts under user32), so the same boundary applies.
	private static void ThrowingQueueSubscriberIsReported(IServiceProvider services, int delay)
	{
		var reported = new List<Win32UnhandledExceptionEventArgs>();
		EventHandler<Win32UnhandledExceptionEventArgs> watch = (_, args) =>
		{
			lock (reported)
			{
				reported.Add(args);
			}
		};

		var queue = Win32MessageQueue.GetOrCreateForCurrentThread();
		EventHandler<Win32UnhandledExceptionEventArgs> badSubscriber = (_, args) =>
		{
			if (args.Exception.Message.Contains("Deliberate queued failure", StringComparison.Ordinal))
			{
				throw new InvalidOperationException("Deliberate subscriber failure.");
			}
		};

		Win32Window.UnhandledMessageException += watch;
		queue.UnhandledException += badSubscriber;
		try
		{
			if (!queue.TryPost(static () => throw new InvalidOperationException("Deliberate queued failure.")))
			{
				throw new InvalidOperationException("The queue refused the work, so the scenario proved nothing.");
			}

			Pump.For(TimeSpan.FromMilliseconds(500));

			// The drain loop must still be running: work posted after the failure has to reach the UI thread, or every view on
			// this queue would silently stop making progress.
			var drained = false;
			if (!queue.TryPost(() => drained = true))
			{
				throw new InvalidOperationException("The queue stopped accepting work after a subscriber threw.");
			}

			WaitFor(() => drained, TimeSpan.FromSeconds(10), "the queue to drain later work after a subscriber threw");

			if (reported.Count == 0)
			{
				throw new InvalidOperationException(
					"The throwing subscriber was swallowed: Win32Window.UnhandledMessageException never fired.");
			}

			s_notes.Add($"boundary reported {reported.Count} failure(s) from the queue drain");
		}
		finally
		{
			queue.UnhandledException -= badSubscriber;
			Win32Window.UnhandledMessageException -= watch;
		}
	}

	/// <summary>
	/// A failure from work nobody awaits reaches the application, with one exception: a race with shutdown. Used to be that any
	/// <see cref="ObjectDisposedException"/> was dropped wherever it came from, so an object used after disposal inside component
	/// mount or unmount vanished without a trace — and stayed hidden however long the app ran. Now only the view closing excuses
	/// it, which is what this scenario pins in both directions: reported while running, silent once teardown has been announced.
	/// </summary>
	private static void DisposedObjectFailureIsReportedUntilShutdown(IServiceProvider services, int delay)
	{
		const string Marker = "Win32BlazorWebViewAot harness disposed object";

		var window = OpenWindow(services, delay);

		var reported = new List<Exception>();
		EventHandler<BlazorWebViewUnhandledExceptionEventArgs> watch = (_, args) =>
		{
			lock (reported)
			{
				reported.Add(args.Exception);
			}

			// Claim the failure: an unclaimed report is promoted, which belongs to another scenario.
			args.Handled = true;
		};

		window.View.UnhandledException += watch;
		try
		{
			var dispatcher = (Win32Dispatcher)window.View.Dispatcher;

			// Phase A: the view is running, so a disposed object is a bug and must surface.
			dispatcher.ObserveUnawaited(window.View.Dispatcher.InvokeAsync(
				() => throw new ObjectDisposedException(Marker)));

			WaitFor(
				() => { lock (reported) { return reported.Count >= 1; } },
				TimeSpan.FromSeconds(15),
				"a disposed-object failure from unawaited work to be reported while the view runs");

			var first = reported[0];
			if (first is not ObjectDisposedException || !first.Message.Contains(Marker, StringComparison.Ordinal))
			{
				throw new InvalidOperationException(
					$"The report carried {first.GetType().Name}: {first.Message} instead of the disposed-object failure.");
			}

			// Phase B: teardown announced, which is exactly when the browser and view are gone under work still in flight.
			dispatcher.NotifyShuttingDown();
			dispatcher.ObserveUnawaited(window.View.Dispatcher.InvokeAsync(
				() => throw new ObjectDisposedException(Marker)));

			Pump.For(TimeSpan.FromMilliseconds(500));

			lock (reported)
			{
				if (reported.Count != 1)
				{
					throw new InvalidOperationException(
						$"A failure racing shutdown was reported ({reported.Count} report(s) in total); the same failure while " +
						"running must be reported, but not once teardown has begun.");
				}
			}

			// The one report is the expected outcome of phase A, not a crash this scenario caused.
			AcknowledgeExpectedReports(Marker);

			s_notes.Add($"reported while running as {first.GetType().Name}, suppressed during shutdown");
		}
		finally
		{
			window.View.UnhandledException -= watch;
		}

		window.Close();
		WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close after both phases");
	}
}
