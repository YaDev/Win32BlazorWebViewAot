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
/// Scenarios 10b, 19, 23, 24, 29 and 30: the Win32MessageQueue - shutdown, recycled thread-id classes, awaited dispatch, dropped posts and pump fairness.
/// Add new queue/dispatcher scenarios here.
/// </summary>
internal static partial class Program
{
	private static void WorkOnClosedQueue(IServiceProvider services, int delay)
	{
		var window = OpenWindow(services, delay);
		WaitFor(() => BackgroundWorkState.Started >= 1, TimeSpan.FromSeconds(60), "background work to start");

		var dispatcher = window.View.Dispatcher;
		var queue = Win32MessageQueue.GetOrCreateForCurrentThread();

		var before = dispatcher.InvokeAsync(() => 1);
		if (before.IsFaulted)
		{
			throw before.Exception!.GetBaseException();
		}

		queue.Complete();

		var dropped = dispatcher.InvokeAsync(() => throw new InvalidOperationException("must not run"));
		WaitFor(() => dropped.IsCompleted, TimeSpan.FromSeconds(15), "work on a closed queue to settle");

		if (!dropped.IsFaulted)
		{
			throw new InvalidOperationException("Work posted to a closed queue completed instead of faulting.");
		}

		if (dropped.Exception!.GetBaseException() is not Win32DispatcherException)
		{
			throw new InvalidOperationException(
				$"Expected Win32DispatcherException for dropped work, got {dropped.Exception.GetBaseException().GetType().Name}.");
		}

		window.Close();
		WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
	}

	/// <summary>
	/// The queue's window class used to be named after the managed thread ID, which the CLR recycles — and its registration
	/// result was ignored. A second queue whose name was already taken therefore bound its message window to the FIRST
	/// registrant's window procedure: posted work never ran. Managed IDs do not recycle on demand, so this scenario forces
	/// the collision directly: it pre-registers a decoy class under the exact per-thread name before creating the queue.
	/// With one process-wide class and HWND-routed dispatch there is no thread-derived name to collide with, and the work runs.
	/// </summary>
	private static void QueueOnRecycledThreadIdRunsWork(IServiceProvider services, int delay)
	{
		using var ready = new ManualResetEventSlim(false);
		using var finished = new ManualResetEventSlim(false);
		Win32MessageQueue? queue = null;
		var ran = false;
		Exception? threadError = null;

		var worker = new Thread(() =>
		{
			try
			{
				// The name the per-thread registration would choose for THIS thread. Registering it first with a decoy
				// procedure reproduces "class already registered" exactly as a recycled managed ID would.
				var className = $"Win32BlazorWebViewAot.Queue.{Environment.CurrentManagedThreadId}";
				RootDecoyProcedure(className);

				queue = new Win32MessageQueue();
				ready.Set();

				while (!finished.Wait(TimeSpan.Zero))
				{
					PumpOnce();
				}
			}
			catch (Exception exception)
			{
				threadError = exception;
				ready.Set();
			}
			finally
			{
				queue?.Dispose();
				finished.Set();
			}
		});
		worker.SetApartmentState(ApartmentState.STA);
		worker.Start();

		if (!ready.Wait(TimeSpan.FromSeconds(15)))
		{
			finished.Set();
			worker.Join(TimeSpan.FromSeconds(10));
			throw new InvalidOperationException("The decoy-class thread never reported ready.");
		}

		if (threadError is not null)
		{
			throw new InvalidOperationException($"Creating a queue against a taken class name threw: {threadError.Message}", threadError);
		}

		// Post work to the queue that was built on top of the colliding class and wait for it to run.
		var posted = queue!.InvokeAsync(() => Volatile.Write(ref ran, true));
		var deadline = Stopwatch.StartNew();
		while (!posted.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(15))
		{
			PumpOnce(); // the main thread owns a queue too; keep it alive while waiting
		}

		finished.Set();
		worker.Join(TimeSpan.FromSeconds(10));

		if (posted.IsFaulted)
		{
			throw new InvalidOperationException($"The posted work faulted: {posted.Exception!.GetBaseException().Message}", posted.Exception);
		}

		if (!Volatile.Read(ref ran))
		{
			throw new InvalidOperationException(
				"Work posted to a queue whose window class name was already taken never ran — the window bound to the decoy procedure.");
		}
	}

	// Decoy window procedures, rooted for the life of the process: Windows calls through these pointers while the class lives.
	private static readonly List<DirectN.WNDPROC> s_decoyProcedures = [];

	private static void RootDecoyProcedure(string className)
	{
		var decoy = new DirectN.WNDPROC(static (hwnd, message, wParam, lParam) =>
			DirectN.Functions.DefWindowProcW(hwnd, message, wParam, lParam));
		s_decoyProcedures.Add(decoy);

		var name = Marshal.StringToHGlobalUni(className);
		try
		{
			var windowClass = new DirectN.WNDCLASSW
			{
				style = 0,
				lpfnWndProc = Marshal.GetFunctionPointerForDelegate(decoy),
				hInstance = (DirectN.HINSTANCE)(nint)DirectN.Functions.GetModuleHandleW(default),
				lpszClassName = new DirectN.PWSTR(name),
			};

			if (DirectN.Functions.RegisterClassW(in windowClass) == 0)
			{
				throw new InvalidOperationException($"Decoy RegisterClassW failed for '{className}': Win32 error {Marshal.GetLastWin32Error()}.");
			}
		}
		finally
		{
			Marshal.FreeHGlobal(name);
		}
	}

	/// <summary>
	/// Work whose failure the caller is handed belongs to the caller: the task faults and that is the end of it. The unhandled
	/// path — report plus promotion — is for failures nobody will ever look at, which means the library's own discarded tasks and
	/// a browser that went away. Used to be every awaited failure was reported as well, and one with no subscriber willing to
	/// claim it took the process down.
	/// </summary>
	private static void AwaitedDispatchFailureStaysOutOfUnhandledPath(IServiceProvider services, int delay)
	{
		const string Marker = "Deliberate awaited dispatcher failure";

		var window = OpenWindow(services, delay);
		WaitFor(() => BackgroundWorkState.Started >= 1, TimeSpan.FromSeconds(60), "background work to start");

		// Phase A: the view must not raise UnhandledException for a failure its caller is about to observe. The harness's own
		// handler sets Handled, which would hide a promotion — so the event itself is what is counted here.
		var reported = 0;
		EventHandler<BlazorWebViewUnhandledExceptionEventArgs> watch = (_, _) => Interlocked.Increment(ref reported);
		window.View.UnhandledException += watch;
		try
		{
			var faulted = window.View.Dispatcher.InvokeAsync(() => throw new InvalidOperationException(Marker));
			WaitFor(() => faulted.IsCompleted, TimeSpan.FromSeconds(15), "the awaited work to fault");

			if (!faulted.IsFaulted)
			{
				throw new InvalidOperationException("Awaited dispatcher work completed instead of faulting its task.");
			}

			var baseException = faulted.Exception!.GetBaseException();
			if (baseException is not InvalidOperationException || !baseException.Message.Contains(Marker, StringComparison.Ordinal))
			{
				throw new InvalidOperationException(
					$"The caller saw {baseException.GetType().Name}: {baseException.Message} instead of the failure it threw.");
			}

			Pump.For(TimeSpan.FromMilliseconds(250));

			if (reported != 0)
			{
				throw new InvalidOperationException(
					$"An awaited failure was reported {reported} time(s) as unhandled even though the caller received it.");
			}
		}
		finally
		{
			window.View.UnhandledException -= watch;
		}

		// A faulted task is not a teardown: the dispatcher must keep working and the window must still close normally.
		var followUp = window.View.Dispatcher.InvokeAsync(() => 42);
		WaitFor(() => followUp.IsCompleted, TimeSpan.FromSeconds(15), "work dispatched after the faulted one");
		if (followUp.IsFaulted)
		{
			throw followUp.Exception!.GetBaseException();
		}

		if (followUp.Result != 42)
		{
			throw new InvalidOperationException($"Follow-up work returned {followUp.Result} instead of 42.");
		}

		window.Close();
		WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close after a faulted dispatch");

		// Phase B: nothing is subscribed here at all, so the only thing standing between this failure and the runtime's
		// unhandled path is the faulted task itself. Promotion is observable the way scenario 17 makes it observable: an
		// unobserved exception surfacing at collection.
		var bare = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests") { QuitOnDestroy = false };
		bare.Show();
		Pump.For(TimeSpan.FromMilliseconds(150));
		DrainUnobserved();
		try
		{
			var unwatched = bare.View.Dispatcher.InvokeAsync(() => throw new InvalidOperationException($"{Marker} with no subscriber"));
			WaitFor(() => unwatched.IsCompleted, TimeSpan.FromSeconds(15), "the unsubscribed dispatch to fault");

			if (!unwatched.IsFaulted)
			{
				throw new InvalidOperationException("The unsubscribed dispatch completed instead of faulting its task.");
			}

			// Reading Exception is what an app catching the failure does; it marks the task observed, so anything that still
			// reaches the unobserved path below was put there on purpose by a promotion.
			_ = unwatched.Exception;

			Pump.For(TimeSpan.FromMilliseconds(250));
			GC.Collect();
			GC.WaitForPendingFinalizers();
			GC.Collect();

			if (UnobservedContains(Marker))
			{
				throw new InvalidOperationException(
					"An awaited failure was promoted to the runtime's unhandled path even though its task handed it back.");
			}
		}
		finally
		{
			bare.Close();
			WaitFor(() => bare.IsDisposed, TimeSpan.FromSeconds(30), "the unsubscribed window to close");
		}
	}

	/// <summary>
	/// Regression: a post Windows refused must not leave its work queued. It once did — TryPost returned false and
	/// faulted the caller's task, yet the delegate stayed in the list, so the next successful drain ran work whose owner
	/// had already been told it would never run. The scenario floods a queue whose thread is not pumping until a post
	/// fails (the receiving thread's message quota is finite), then drains and requires exactly the accepted items to run.
	/// </summary>
	private static void DroppedPostNeverRuns(IServiceProvider services, int delay)
	{
		using var ready = new ManualResetEventSlim(false);
		using var startDraining = new ManualResetEventSlim(false);
		using var settled = new ManualResetEventSlim(false);

		var ran = 0;
		var accepted = 0;
		var dropped = false;
		string? threadError = null;
		Win32MessageQueue? queue = null;

		var worker = new Thread(() =>
		{
			try
			{
				queue = Win32MessageQueue.GetOrCreateForCurrentThread();
				ready.Set();

				// Accept nothing until the flood is over: every posted message must still be sitting in the queue.
				_ = startDraining.Wait(TimeSpan.FromSeconds(60));
				Pump.For(TimeSpan.FromSeconds(20));
				queue.Dispose();
			}
			catch (Exception exception)
			{
				threadError = $"{exception.GetType().Name}: {exception.Message}";
			}
			finally
			{
				settled.Set();
			}
		});

		worker.SetApartmentState(ApartmentState.STA);
		worker.Start();

		if (!ready.Wait(TimeSpan.FromSeconds(30)))
		{
			throw new TimeoutException("Timed out waiting for the queue thread to start.");
		}

		try
		{
			// PostMessageW fails once the receiving thread's post quota is exhausted — that failure is the defect path.
			while (accepted < 60_000)
			{
				if (!queue!.TryPost(() => _ = Interlocked.Increment(ref ran)))
				{
					dropped = true;
					break;
				}

				accepted++;
			}
		}
		finally
		{
			startDraining.Set();
		}

		if (!settled.Wait(TimeSpan.FromSeconds(120)))
		{
			throw new TimeoutException("Timed out waiting for the queue thread to drain.");
		}

		worker.Join(TimeSpan.FromSeconds(30));
		if (threadError is not null)
		{
			throw new InvalidOperationException($"The queue thread failed: {threadError}");
		}

		if (!dropped)
		{
			// No quota pressure on this machine — the drop path stayed unreachable; say so rather than pass silently.
			s_notes.Add($"post quota not reached after {accepted} posts — drop path untested here");
			return;
		}

		if (ran != accepted)
		{
			throw new InvalidOperationException(
				$"The queue ran {ran} items but only {accepted} posts were accepted: the refused item stayed queued and executed anyway.");
		}
	}

	/// <summary>
	/// Regression: work that reposts itself must yield the window procedure between batches so input gets its turn. The
	/// drain once dequeued self-reposted work in the same loop, so a component re-posting on every run kept the thread
	/// inside one message until it stopped — queued mouse moves over the window went undispatched for the whole chain.
	/// </summary>
	private static void SelfRepostingWorkYieldsToInput(IServiceProvider services, int delay)
	{
		var queue = Win32MessageQueue.GetOrCreateForCurrentThread();

		using var probe = new MoveProbeWindow("Win32BlazorWebViewAot.YieldScenario") { QuitOnDestroy = false };
		probe.Show();
		Pump.For(TimeSpan.FromMilliseconds(200));
		RaiseAboveForeground(probe.Handle);
		Pump.For(TimeSpan.FromMilliseconds(150));

		// The marker needs a pixel the probe really owns: WM_MOUSEMOVE follows the cursor, not our wishes.
		if (!GetWindowRect(probe.Handle, out var frame))
		{
			throw new InvalidOperationException("GetWindowRect failed on the probe window.");
		}

		var pixelX = frame.Right - 80;
		var pixelY = frame.Top + 120;
		if (WindowFromPoint(new POINT(pixelX, pixelY)) != probe.Handle)
		{
			s_notes.Add("probe pixel owned by another window — yield check skipped");
			probe.Close();
			Pump.For(TimeSpan.FromMilliseconds(200));
			return;
		}

		// Does cursor motion deliver WM_MOUSEMOVE to this thread at all here? If not, the observable below proves nothing.
		_ = SetCursorPos(pixelX, pixelY);
		Pump.For(TimeSpan.FromMilliseconds(250));
		s_notes.Add($"warm-up moves={probe.MoveCount}");

		const int chainLength = 8;
		var step = 0;
		var movesAtChainEnd = -1;
		var done = false;

		Action chain = null!;
		chain = () =>
		{
			step++;
			if (step == 1)
			{
				probe.MoveCount = 0; // Ignore any move queued before the chain claimed the thread.
			}

			Thread.Sleep(30); // Long enough for the marker thread to knock on the pump between batches.
			if (step < chainLength)
			{
				_ = queue.TryPost(chain);
			}
			else
			{
				movesAtChainEnd = probe.MoveCount;
				done = true;
			}
		};

		var marker = new Thread(() =>
		{
			// Real cursor motion: WM_MOUSEMOVE is queued by the system and only dispatched when the pump comes back.
			// (A cross-thread SetWindowPos would prove nothing — sent messages run on the calling thread.)
			var y = pixelY;
			var deadline = Environment.TickCount64 + 5000;
			while (!done && Environment.TickCount64 < deadline)
			{
				y = y == pixelY ? pixelY + 2 : pixelY;
				_ = SetCursorPos(pixelX, y);
				Thread.Sleep(15);
			}
		});

		marker.IsBackground = true;
		marker.Start();

		_ = queue.TryPost(chain);
		Pump.For(TimeSpan.FromSeconds(3));
		marker.Join(TimeSpan.FromSeconds(6));

		probe.Close();
		Pump.For(TimeSpan.FromMilliseconds(200));

		s_notes.Add($"moves at chain end: {movesAtChainEnd}, steps: {step}");

		if (!done)
		{
			throw new InvalidOperationException("The self-reposting chain never completed.");
		}

		if (movesAtChainEnd == 0)
		{
			throw new InvalidOperationException(
				"No queued mouse move was dispatched while the reposting chain ran: the drain loop kept the thread inside one message end to end.");
		}
	}

	/// <summary>A window that counts dispatched WM_MOUSEMOVEs — proof that the message pump got a turn.</summary>
	private sealed class MoveProbeWindow(string title) : Win32Window(title)
	{
		public int MoveCount;

		protected override void OnMouseMove(uint keyStates, POINT clientPoint) => _ = Interlocked.Increment(ref MoveCount);
	}

	/// <summary>
	/// DESIGN.md promises that work queued after shutdown faults with <see cref="Win32DispatcherException"/> rather than hanging
	/// against a window that no longer pumps. The pump ends when <c>Run()</c> returns, so that is the moment the thread's queue has
	/// to be completed — until it was, nothing ever completed a queue in production and this post simply never ran.
	/// </summary>
	private static void WorkAfterPumpEndsFaults(IServiceProvider services, int delay)
	{
		using var ready = new ManualResetEventSlim(false);
		using var settled = new ManualResetEventSlim(false);

		Win32MessageQueue? queue = null;
		var completedFlag = false;
		var ran = false;
		string? outcome = null;
		Exception? threadError = null;

		var worker = new Thread(() =>
		{
			try
			{
				queue = Win32MessageQueue.GetOrCreateForCurrentThread();

				// QuitOnDestroy stays at its default: closing the window posts WM_QUIT, which is what ends Run().
				var window = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests");
				window.Show();

				// Close as the first thing the loop does, so this thread needs no outside hand and the scenario cannot stall.
				_ = queue.TryPost(window.Close);
				ready.Set();

				_ = window.Run();

				completedFlag = queue.IsComplete;

				// Post without pumping anything: a live queue would run this, a completed one must fault the task outright.
				var posted = queue.InvokeAsync(() => ran = true);
				for (var attempt = 0; attempt < 100 && !posted.IsCompleted; attempt++)
				{
					Thread.Sleep(50);
				}

				if (!posted.IsCompleted)
				{
					outcome = "hung: the work sat in a queue whose pump had already ended";
				}
				else if (posted.IsFaulted)
				{
					var baseException = posted.Exception!.GetBaseException();
					outcome = $"{baseException.GetType().Name}: {baseException.Message}";
				}

				settled.Set();
			}
			catch (Exception exception)
			{
				threadError = exception;
				ready.Set();
				settled.Set();
			}
		});

		worker.SetApartmentState(ApartmentState.STA);
		worker.Start();

		if (!ready.Wait(TimeSpan.FromSeconds(60)))
		{
			throw new TimeoutException("Timed out waiting for the pump thread to start.");
		}

		if (!settled.Wait(TimeSpan.FromSeconds(90)))
		{
			throw new TimeoutException($"Timed out waiting for the pump thread to settle. {threadError}");
		}

		worker.Join(TimeSpan.FromSeconds(30));

		if (threadError is not null)
		{
			throw new InvalidOperationException($"The pump thread failed: {threadError.GetType().Name}: {threadError.Message}");
		}

		if (!completedFlag)
		{
			throw new InvalidOperationException("Run() returned but the thread's message queue was never completed.");
		}

		if (ran)
		{
			throw new InvalidOperationException("Work posted after Run() returned still ran.");
		}

		if (outcome is null || !outcome.StartsWith(nameof(Win32DispatcherException), StringComparison.Ordinal))
		{
			throw new InvalidOperationException(
				$"Expected Win32DispatcherException for work posted after the pump ended, got {outcome ?? "no outcome"}.");
		}
	}

	/// <summary>
	/// A thread can outlive one window and open another: show a window, run it to its close, then do it again on the same thread.
	/// <see cref="Win32Window.Run"/> retires the thread's message queue when it returns, so the view built for the second window has to
	/// notice that the context it inherited points at a pump that is gone. If it does not, its awaits post into nothing and the page
	/// never renders — silently, which is the worst way for an application to fail. Runs on its own STA thread so the harness keeps its
	/// own loop, like <see cref="WorkAfterPumpEndsFaults"/>.
	/// </summary>
	private static void SecondLoopOnOneThreadStartsItsView(IServiceProvider services, int delay)
	{
		using var firstShown = new ManualResetEventSlim(false);
		using var secondShown = new ManualResetEventSlim(false);
		using var settled = new ManualResetEventSlim(false);

		Win32MessageQueue? firstQueue = null;
		Win32MessageQueue? secondQueue = null;
		Action? firstClose = null;
		Action? secondClose = null;
		var reports = new List<Exception>();
		Exception? threadError = null;

		var worker = new Thread(() =>
		{
			void Watch(object? sender, BlazorWebViewUnhandledExceptionEventArgs args)
			{
				lock (reports)
				{
					reports.Add(args.Exception);
				}

				args.Handled = true;
			}

			try
			{
				// QuitOnDestroy stays at its default, so closing each window posts WM_QUIT and ends that loop on its own.
				var first = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests second loop 1");
				first.View.UnhandledException += Watch;
				Configure(first.View, services, delay);
				first.Show();
				firstQueue = Win32MessageQueue.GetOrCreateForCurrentThread();
				firstClose = first.Close;
				firstShown.Set();

				// The harness closes this window once its page has rendered — never before, or the start would be cut off rather than tested.
				_ = first.Run();

				var second = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests second loop 2");
				second.View.UnhandledException += Watch;
				Configure(second.View, services, delay);
				second.Show();
				secondQueue = Win32MessageQueue.GetOrCreateForCurrentThread();
				secondClose = second.Close;
				secondShown.Set();

				_ = second.Run();
			}
			catch (Exception exception)
			{
				threadError = exception;
			}

			settled.Set();
		});

		worker.SetApartmentState(ApartmentState.STA);

		// A scenario that fails part-way leaves a loop still turning on this thread, and a foreground thread would keep the whole run
		// alive after the verdict. Background means a failure reports instead of stalling.
		worker.IsBackground = true;
		worker.Start();

		static void CloseOnItsThread(Win32MessageQueue? queue, Action? close, string which)
		{
			if (queue is null || close is null)
			{
				throw new InvalidOperationException($"The worker never published the {which} window's queue.");
			}

			if (!queue.TryPost(close))
			{
				throw new InvalidOperationException($"The {which} loop's queue refused the close, so its Run() would never return.");
			}
		}

		try
		{
			if (!firstShown.Wait(TimeSpan.FromSeconds(60)))
		{
			throw new InvalidOperationException("The worker thread never showed a window on its first loop.");
		}

			WaitFor(() => BackgroundWorkState.Started >= 1, TimeSpan.FromSeconds(90), "the window on the thread's first loop to render its page");
			CloseOnItsThread(firstQueue, firstClose, "first");

			if (!secondShown.Wait(TimeSpan.FromSeconds(60)))
			{
				throw new InvalidOperationException(
					$"The worker never opened a window on a second loop after the first Run() returned: {threadError?.Message ?? "no exception"}.");
			}

			// The whole point of the scenario: a fresh view on a thread whose previous pump is gone still brings its page up.
			WaitFor(
				() => BackgroundWorkState.Started >= 2,
				TimeSpan.FromSeconds(90),
				"the window on the same thread's second loop to render its page");
			CloseOnItsThread(secondQueue, secondClose, "second");

			if (!settled.Wait(TimeSpan.FromSeconds(60)))
			{
				throw new InvalidOperationException("The worker never finished both message loops.");
			}

			if (threadError is not null)
			{
				throw new InvalidOperationException($"The worker thread failed: {threadError}");
			}

			lock (reports)
			{
				if (reports.Count > 0)
				{
					throw new InvalidOperationException(
						$"Both loops ran, but the views reported failures: {string.Join(" | ", reports.Select(r => $"{r.GetType().Name}: {r.Message}"))}");
				}
			}

			if (firstQueue?.IsComplete != true || secondQueue?.IsComplete != true)
			{
				throw new InvalidOperationException(
					$"Each loop has to retire its own queue: first {firstQueue?.IsComplete}, second {secondQueue?.IsComplete}.");
			}
		}
		finally
		{
			// Whatever failed above, both loops have to be let go or this thread pumps until the process is killed.
			if (firstQueue is not null && firstClose is not null)
			{
				_ = firstQueue.TryPost(firstClose);
			}

			if (secondQueue is not null && secondClose is not null)
			{
				_ = secondQueue.TryPost(secondClose);
			}
		}
	}
}
