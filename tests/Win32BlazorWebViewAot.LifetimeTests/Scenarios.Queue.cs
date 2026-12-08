using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using LifetimeTests.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Win32BlazorWebViewAot;
using Functions = DirectN.Functions;
using HWND = DirectN.HWND;
using PEEK_MESSAGE_REMOVE_TYPE = DirectN.PEEK_MESSAGE_REMOVE_TYPE;
using POINT = DirectN.POINT;
using SET_WINDOW_POS_FLAGS = DirectN.SET_WINDOW_POS_FLAGS;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// Scenarios 10b, 19, 23, 24, 29, 30 and 69: the Win32MessageQueue - shutdown, recycled thread-id classes, awaited dispatch, dropped posts, pump fairness and wake-up coalescing.
/// Add new queue/dispatcher scenarios here.
/// </summary>
internal static partial class Program
{
    private static void WorkOnClosedQueue(IServiceProvider services, int delay)
    {
        var window = OpenWindow(services, delay);
        WaitFor(
            () => BackgroundWorkState.Started >= 1,
            TimeSpan.FromSeconds(60),
            "background work to start"
        );

        var dispatcher = window.View.Dispatcher;
        var queue = Win32MessageQueue.GetOrCreateForCurrentThread();

        var before = dispatcher.InvokeAsync(() => 1);
        if (before.IsFaulted)
        {
            throw before.Exception!.GetBaseException();
        }

        queue.Complete();

        var dropped = dispatcher.InvokeAsync(() =>
            throw new InvalidOperationException("must not run")
        );
        WaitFor(
            () => dropped.IsCompleted,
            TimeSpan.FromSeconds(15),
            "work on a closed queue to settle"
        );

        if (!dropped.IsFaulted)
        {
            throw new InvalidOperationException(
                "Work posted to a closed queue completed instead of faulting."
            );
        }

        if (dropped.Exception!.GetBaseException() is not Win32DispatcherException)
        {
            throw new InvalidOperationException(
                $"Expected Win32DispatcherException for dropped work, got {dropped.Exception.GetBaseException().GetType().Name}."
            );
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
            throw new InvalidOperationException(
                $"Creating a queue against a taken class name threw: {threadError.Message}",
                threadError
            );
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
            throw new InvalidOperationException(
                $"The posted work faulted: {posted.Exception!.GetBaseException().Message}",
                posted.Exception
            );
        }

        if (!Volatile.Read(ref ran))
        {
            throw new InvalidOperationException(
                "Work posted to a queue whose window class name was already taken never ran — the window bound to the decoy procedure."
            );
        }
    }

    // Decoy window procedures, rooted for the life of the process: Windows calls through these pointers while the class lives.
    private static readonly List<DirectN.WNDPROC> s_decoyProcedures = [];

    private static void RootDecoyProcedure(string className)
    {
        var decoy = new DirectN.WNDPROC(
            static (hwnd, message, wParam, lParam) =>
                DirectN.Functions.DefWindowProcW(hwnd, message, wParam, lParam)
        );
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
                throw new InvalidOperationException(
                    $"Decoy RegisterClassW failed for '{className}': Win32 error {Marshal.GetLastWin32Error()}."
                );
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
    private static void AwaitedDispatchFailureStaysOutOfUnhandledPath(
        IServiceProvider services,
        int delay
    )
    {
        const string Marker = "Deliberate awaited dispatcher failure";

        var window = OpenWindow(services, delay);
        WaitFor(
            () => BackgroundWorkState.Started >= 1,
            TimeSpan.FromSeconds(60),
            "background work to start"
        );

        // Phase A: the view must not raise UnhandledException for a failure its caller is about to observe. The harness's own
        // handler sets Handled, which would hide a promotion — so the event itself is what is counted here.
        var reported = 0;
        EventHandler<BlazorWebViewUnhandledExceptionEventArgs> watch = (_, _) =>
            Interlocked.Increment(ref reported);
        window.View.UnhandledException += watch;
        try
        {
            var faulted = window.View.Dispatcher.InvokeAsync(() =>
                throw new InvalidOperationException(Marker)
            );
            WaitFor(
                () => faulted.IsCompleted,
                TimeSpan.FromSeconds(15),
                "the awaited work to fault"
            );

            if (!faulted.IsFaulted)
            {
                throw new InvalidOperationException(
                    "Awaited dispatcher work completed instead of faulting its task."
                );
            }

            var baseException = faulted.Exception!.GetBaseException();
            if (
                baseException is not InvalidOperationException
                || !baseException.Message.Contains(Marker, StringComparison.Ordinal)
            )
            {
                throw new InvalidOperationException(
                    $"The caller saw {baseException.GetType().Name}: {baseException.Message} instead of the failure it threw."
                );
            }

            Pump.For(TimeSpan.FromMilliseconds(250));

            if (reported != 0)
            {
                throw new InvalidOperationException(
                    $"An awaited failure was reported {reported} time(s) as unhandled even though the caller received it."
                );
            }
        }
        finally
        {
            window.View.UnhandledException -= watch;
        }

        // A faulted task is not a teardown: the dispatcher must keep working and the window must still close normally.
        var followUp = window.View.Dispatcher.InvokeAsync(() => 42);
        WaitFor(
            () => followUp.IsCompleted,
            TimeSpan.FromSeconds(15),
            "work dispatched after the faulted one"
        );
        if (followUp.IsFaulted)
        {
            throw followUp.Exception!.GetBaseException();
        }

        if (followUp.Result != 42)
        {
            throw new InvalidOperationException(
                $"Follow-up work returned {followUp.Result} instead of 42."
            );
        }

        window.Close();
        WaitFor(
            () => window.IsDisposed,
            TimeSpan.FromSeconds(30),
            "the window to close after a faulted dispatch"
        );

        // Phase B: nothing is subscribed here at all, so the only thing standing between this failure and the runtime's
        // unhandled path is the faulted task itself. Promotion ends a process — scenario 17 measures that in a child — so anything
        // reaching the collector below was placed on a detached path in addition to being handed back to the caller.
        var bare = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        bare.Show();
        Pump.For(TimeSpan.FromMilliseconds(150));
        DrainUnobserved();
        try
        {
            var unwatched = bare.View.Dispatcher.InvokeAsync(() =>
                throw new InvalidOperationException($"{Marker} with no subscriber")
            );
            WaitFor(
                () => unwatched.IsCompleted,
                TimeSpan.FromSeconds(15),
                "the unsubscribed dispatch to fault"
            );

            if (!unwatched.IsFaulted)
            {
                throw new InvalidOperationException(
                    "The unsubscribed dispatch completed instead of faulting its task."
                );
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
                    "An awaited failure was promoted to the runtime's unhandled path even though its task handed it back."
                );
            }
        }
        finally
        {
            bare.Close();
            WaitFor(
                () => bare.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the unsubscribed window to close"
            );
        }
    }

    /// <summary>
    /// Regression: a post Windows refused must not leave its work queued. It once did — TryPost returned false and
    /// faulted the caller's task, yet the delegate stayed in the list, so the next successful drain ran work whose owner
    /// had already received a failure for it.
    /// The quota is filled by messages addressed to a window of the harness rather than by flooding the queue: one wake-up covers a
    /// whole batch, so queue posts alone no longer reach the limit. Pumping stays paused while the quota is filled — a wake-up still
    /// queued means no PostMessageW call happens at all, and dispatching those messages would free the slots under test.
    /// The last part covers the caller that discards the result: a continuation posted through the synchronization context has no task of
    /// its own, so only the queue's unhandled path can report a failed post.
    /// </summary>
    private static void DroppedPostNeverRuns(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var pumpRequested = new ManualResetEventSlim(false);
        using var stopAll = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        var ran = 0;
        var accepted = 0;
        var refusedRan = false;
        var continuationRan = false;
        var dropped = false;
        var quotaFilledBy = 0;
        Exception? reported = null;
        string? threadError = null;
        Win32MessageQueue? queue = null;
        IntPtr foreignWindow = IntPtr.Zero;

        var worker = new Thread(() =>
        {
            try
            {
                queue = Win32MessageQueue.GetOrCreateForCurrentThread();

                // A window of this thread, so messages addressed to it consume the same per-thread quota the queue's wake-up needs.
                foreignWindow = CreateMessageCountingWindow();
                ready.Set();

                // Pumping is switched on and off from the scenario: first running work, then paused while the quota is filled until a post
                // fails, then resumed so later drains reveal whether a failed item stayed in the list.
                while (!stopAll.IsSet)
                {
                    if (pumpRequested.IsSet)
                    {
                        Pump.For(TimeSpan.FromMilliseconds(50));
                    }
                    else
                    {
                        Thread.Sleep(5);
                    }
                }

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
            // Work accepted while there was room: these must run, so a failed post afterwards separates quota exhaustion from a drain that
            // never happened at all. One wake-up covers the whole group.
            const int acceptedCount = 32;
            pumpRequested.Set();
            while (accepted < acceptedCount)
            {
                if (!queue!.TryPost(() => _ = Interlocked.Increment(ref ran)))
                {
                    throw new InvalidOperationException(
                        $"Post {accepted} was refused before the quota was touched."
                    );
                }

                accepted++;
            }

            WaitFor(
                () => Volatile.Read(ref ran) == accepted,
                TimeSpan.FromSeconds(30),
                "the accepted work to run"
            );

            // Pump paused: dispatching anything here would consume a wake-up (leaving none queued, so no PostMessageW would be attempted)
            // and would free the slots being filled.
            pumpRequested.Reset();
            Thread.Sleep(150);

            // Fill the thread's quota with messages outside this library. PostMessageW fails at the limit — that failure is the defect
            // path, and reaching it through another window keeps it reachable however few wake-ups the queue itself posts.
            while (
                quotaFilledBy < 200_000
                && PostMessageW(
                    foreignWindow,
                    0x8000 /* private */
                    ,
                    IntPtr.Zero,
                    IntPtr.Zero
                ) != IntPtr.Zero
            )
            {
                quotaFilledBy++;
            }

            dropped = !queue!.TryPost(() => refusedRan = true);

            // A continuation has no task to carry the failure, so the queue's report is the only place it surfaces. Marked handled here:
            // a report whose Handled flag stays false is promoted and ends the process.
            queue.UnhandledException += (_, args) =>
            {
                reported = args.Exception;
                args.Handled = true;
            };
            queue.SynchronizationContext.Post(_ => continuationRan = true, null);

            // Free the quota and resume pumping: an item whose post failed would be picked up by one of the later drains if it had been
            // left in the list.
            pumpRequested.Set();
            var recovered = false;
            for (var attempt = 0; attempt < 400 && !recovered; attempt++)
            {
                recovered = queue.TryPost(() => _ = Interlocked.Increment(ref ran));
                if (!recovered)
                {
                    Thread.Sleep(25);
                }
            }

            WaitFor(
                () => Volatile.Read(ref ran) == accepted + 1,
                TimeSpan.FromSeconds(30),
                "work posted after the quota freed to run"
            );
        }
        finally
        {
            stopAll.Set();
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new TimeoutException("Timed out waiting for the queue thread to stop.");
        }

        worker.Join(TimeSpan.FromSeconds(30));
        if (threadError is not null)
        {
            throw new InvalidOperationException($"The queue thread failed: {threadError}");
        }

        s_notes.Add(
            $"accepted {accepted}, refused by quota after {quotaFilledBy} foreign messages, reported: {reported?.GetType().Name ?? "nothing"}"
        );

        if (quotaFilledBy == 0)
        {
            throw new InvalidOperationException(
                "No message was accepted by the quota — the thread never reached the limit to be refused at."
            );
        }

        if (!dropped)
        {
            throw new InvalidOperationException(
                $"A post survived a quota full of {quotaFilledBy} messages: the refusal path went untested, so a refused item could still be left queued."
            );
        }

        if (refusedRan || ran != accepted + 1)
        {
            throw new InvalidOperationException(
                $"The queue ran {ran} items ({accepted} accepted, then one after the quota freed): a refused item stayed queued and executed anyway."
            );
        }

        if (continuationRan)
        {
            throw new InvalidOperationException("A continuation whose post was refused still ran.");
        }

        if (reported is not Win32DispatcherException)
        {
            throw new InvalidOperationException(
                $"The dropped continuation reported {reported?.GetType().Name ?? "nothing"}; a refusal nobody sees leaves the await that posted it suspended."
            );
        }
    }

    /// <summary>
    /// One wake-up message covers everything already in the managed list, so posting one per item spent the receiving thread's finite quota
    /// on signaling — which is how a busy producer reached the failed-post path in scenario 29 — and added one PostMessageW call per queued
    /// callback. Measured as headroom: after a batch is queued with nothing pumping, the slots still free on that thread give the number of
    /// messages the batch cost. An earlier version measured with <c>GetQueueStatus</c>, whose count did not track the wake-ups posted here,
    /// so the quota itself is the measurement.
    /// </summary>
    private static void WakeUpsAreCoalesced(IServiceProvider services, int delay)
    {
        const int itemCount = 5_000;

        using var ready = new ManualResetEventSlim(false);
        using var flooded = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        var ran = 0;
        var headroom = 0;
        IntPtr foreignWindow = IntPtr.Zero;
        string? threadError = null;
        Win32MessageQueue? queue = null;

        var worker = new Thread(() =>
        {
            try
            {
                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                foreignWindow = CreateMessageCountingWindow();
                ready.Set();

                _ = flooded.Wait(TimeSpan.FromSeconds(120));

                // Nothing pumped yet, so no item of the batch has run. Slots still free on this thread: a batch that posted one wake-up per
                // item has already used itemCount of them, and the limit is about 10,000.
                while (
                    headroom < 20_000
                    && PostMessageW(
                        foreignWindow,
                        0x8000 /* private */
                        ,
                        IntPtr.Zero,
                        IntPtr.Zero
                    ) != IntPtr.Zero
                )
                {
                    headroom++;
                }

                // Everything measured, so pump until the batch has run rather than for a fixed stretch of time.
                var draining = Stopwatch.StartNew();
                while (
                    Volatile.Read(ref ran) < itemCount
                    && draining.Elapsed < TimeSpan.FromSeconds(60)
                )
                {
                    PumpOnce();
                }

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
            for (var i = 0; i < itemCount; i++)
            {
                if (!queue!.TryPost(() => _ = Interlocked.Increment(ref ran)))
                {
                    throw new InvalidOperationException(
                        $"Item {i} of {itemCount} was refused before anything was pumped."
                    );
                }
            }
        }
        finally
        {
            flooded.Set();
        }

        if (!settled.Wait(TimeSpan.FromSeconds(180)))
        {
            throw new TimeoutException("Timed out waiting for the queue thread to drain.");
        }

        worker.Join(TimeSpan.FromSeconds(30));
        if (threadError is not null)
        {
            throw new InvalidOperationException($"The queue thread failed: {threadError}");
        }

        s_notes.Add(
            $"{itemCount} items queued with {headroom} of about 10,000 message slots still free; ran {ran}"
        );

        if (headroom < 9_000)
        {
            throw new InvalidOperationException(
                $"Only {headroom} of about 10,000 message slots were free after queueing {itemCount} items: each one posted its own wake-up, so a busy producer spends the thread's quota on announcements."
            );
        }

        if (ran != itemCount)
        {
            throw new InvalidOperationException(
                $"Only {ran} of {itemCount} queued items ran: coalescing the wake-up dropped work that was already in the list."
            );
        }
    }

    /// <summary>
    /// Regression: work that reposts itself must yield the window procedure between batches so input gets its turn. The
    /// drain once dequeued self-reposted work in the same loop, so a component re-posting on every run kept the thread
    /// inside one message until it stopped — queued mouse moves over the window went undispatched for the whole chain.
    /// The second phase covers a different property: which ids that pass may take. A batch queued in one go stays inside a single
    /// message, so only this pass can dispatch anything while it runs — wheel messages must be taken there, and control messages such as
    /// <c>WM_TIMER</c> must stay queued for the pump.
    /// </summary>
    private static void SelfRepostingWorkYieldsToInput(IServiceProvider services, int delay)
    {
        var queue = Win32MessageQueue.GetOrCreateForCurrentThread();

        using var probe = new MoveProbeWindow("Win32BlazorWebViewAot.YieldScenario")
        {
            QuitOnDestroy = false,
        };

        // A window of the harness rather than of this library, because its procedure receives every message id dispatched on this thread —
        // including WM_MOUSEWHEEL and WM_TIMER, for which Win32Window offers no hook. The drain's old range took the timer (0x0113) and
        // stopped short of the wheel (0x020A), so both counts show which ids this pass may touch.
        var counter = CreateMessageCountingWindow();
        if (counter == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                $"The counting window could not be created: Win32 error {Marshal.GetLastWin32Error()}."
            );
        }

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
        // Wheel delivery is not asserted here: with one item in flight the pump returns between batches and dispatches any message it
        // retrieves, which is why phase two measures that id inside a batch instead.
        var wheelsAtChainEnd = -1;
        var timersDuringChain = -1;
        var done = false;
        var batchFinished = false; // Read by the marker thread below to bound its posting loop.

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
                // Read here, before this message ends and the outer pump resumes: anything dispatched after that is no longer evidence of
                // which ids the drain took.
                movesAtChainEnd = probe.MoveCount;
                wheelsAtChainEnd = Volatile.Read(ref s_wheelDispatched);
                timersDuringChain = Volatile.Read(ref s_timerDispatched);
                done = true;
            }
        };

        var marker = new Thread(() =>
        {
            // Real cursor motion: WM_MOUSEMOVE is queued by the system and only dispatched when the pump comes back.
            // (A cross-thread SetWindowPos would prove nothing — sent messages run on the calling thread.)
            var y = pixelY;
            var deadline = Environment.TickCount64 + 12000;
            while ((!done || !batchFinished) && Environment.TickCount64 < deadline)
            {
                y = y == pixelY ? pixelY + 2 : pixelY;
                _ = SetCursorPos(pixelX, y);

                // Posted from another thread, so it sits in this thread's posted-message queue as a recorded wheel notch would: only a pass
                // that takes 0x020A dispatches it before the chain ends.
                _ = PostMessageW(
                    counter,
                    0x020A /* WM_MOUSEWHEEL */
                    ,
                    (nint)(120 << 16),
                    IntPtr.Zero
                );
                Thread.Sleep(15);
            }
        });

        marker.IsBackground = true;
        marker.Start();

        // Started before the batch occupies the thread, so its WM_TIMER is queued while work runs. Windows keeps one pending message per
        // timer, which is why one call shows whether the id stayed queued instead of being dispatched and removed.
        _ = SetTimer(counter, new UIntPtr(1), 25, IntPtr.Zero);

        _ = queue.TryPost(chain);
        Pump.For(TimeSpan.FromSeconds(3));

        // Phase two: a batch queued in one go. The drain takes its budget on entry, so all of it runs inside the queue's own window
        // procedure and no further pump turn runs until the last item finished — anything dispatched before that was taken by the input
        // pass, the only code here that selects message ids.
        const int batchSize = 120;
        var batchStep = 0;
        var wheelsDuringBatch = -1;
        var timersDuringBatch = -1;
        var movesDuringBatch = -1;
        var wheelBaseline = Volatile.Read(ref s_wheelDispatched);
        var timerBaseline = Volatile.Read(ref s_timerDispatched);
        probe.MoveCount = 0;

        Action batchItem = null!;
        batchItem = () =>
        {
            batchStep++;
            Thread.Sleep(5); // Long enough for the marker thread to queue input between two items of one drain.
            if (batchStep < batchSize)
            {
                return;
            }

            wheelsDuringBatch = Volatile.Read(ref s_wheelDispatched) - wheelBaseline;
            timersDuringBatch = Volatile.Read(ref s_timerDispatched) - timerBaseline;
            movesDuringBatch = probe.MoveCount;
            batchFinished = true;
        };

        for (var i = 0; i < batchSize; i++)
        {
            _ = queue.TryPost(batchItem);
        }

        Pump.For(TimeSpan.FromSeconds(4));

        marker.Join(TimeSpan.FromSeconds(8));
        var timersAfterPump = Volatile.Read(ref s_timerDispatched);
        _ = KillTimer(counter, new UIntPtr(1));
        _ = DestroyWindow(counter);

        probe.Close();
        Pump.For(TimeSpan.FromMilliseconds(200));

        s_notes.Add(
            $"chain: moves {movesAtChainEnd}, wheels {wheelsAtChainEnd}, timers {timersDuringChain}; batch: moves {movesDuringBatch}, wheels {wheelsDuringBatch}, timers {timersDuringBatch}; timers after pump {timersAfterPump}"
        );

        if (!done)
        {
            throw new InvalidOperationException("The self-reposting chain never completed.");
        }

        if (movesAtChainEnd == 0)
        {
            throw new InvalidOperationException(
                "No queued mouse move was dispatched while the reposting chain ran: the drain loop kept the thread inside one message end to end."
            );
        }

        if (timersDuringChain != 0)
        {
            throw new InvalidOperationException(
                $"{timersDuringChain} WM_TIMER messages were dispatched inside the drain: a control message taken here runs its window procedure re-entrantly, and a modal loop started that way blocks every later wake-up."
            );
        }

        if (!batchFinished)
        {
            throw new InvalidOperationException(
                $"The {batchSize}-item batch never completed — an item of it did not run."
            );
        }

        if (movesDuringBatch == 0)
        {
            throw new InvalidOperationException(
                "No queued mouse move was dispatched inside the single message that drained the batch: the input pass took nothing there."
            );
        }

        if (wheelsDuringBatch == 0)
        {
            throw new InvalidOperationException(
                "A queued WM_MOUSEWHEEL (0x020A) stayed waiting for a whole batch of posted work: the input pass stops at 0x0209, so wheel messages are served last."
            );
        }

        if (timersDuringBatch != 0)
        {
            throw new InvalidOperationException(
                $"{timersDuringBatch} WM_TIMER messages were dispatched inside the batch: a control message taken here runs its window procedure re-entrantly, and a modal loop started that way blocks every later wake-up."
            );
        }

        if (timersAfterPump == 0)
        {
            throw new InvalidOperationException(
                "The timer set before the work never arrived after it: leaving WM_TIMER for the pump must keep it queued, not lose it."
            );
        }
    }

    /// <summary>A window that counts dispatched WM_MOUSEMOVEs — proof that the message pump got a turn.</summary>
    private sealed class MoveProbeWindow(string title) : Win32Window(title)
    {
        public int MoveCount;

        protected override void OnMouseMove(uint keyStates, POINT clientPoint) =>
            _ = Interlocked.Increment(ref MoveCount);
    }

    // Dispatch counts for the harness-owned window below. They are static because Windows calls that procedure with no managed receiver.
    private static int s_wheelDispatched;
    private static int s_timerDispatched;
    private static long s_lastTimerTickMs;
    private static long s_maxTimerGapMs;
    private static int s_counterClass;

    /// <summary>
    /// Starts the timer-latency half of the counting window over again: ticks counted from here, and the first gap measured from now.
    /// A thread that stays inside one callback shows a gap; a thread that keeps dispatching does not.
    /// </summary>
    private static void ResetTimerProbe()
    {
        Volatile.Write(ref s_timerDispatched, 0);
        Volatile.Write(ref s_lastTimerTickMs, Environment.TickCount64);
        Volatile.Write(ref s_maxTimerGapMs, 0);
    }

    /// <summary>
    /// Creates a message-only window whose procedure is written here rather than in the library, so a scenario can count dispatched ids
    /// the library has no hook for. The caller destroys it.
    /// </summary>
    private static IntPtr CreateMessageCountingWindow()
    {
        Volatile.Write(ref s_wheelDispatched, 0);
        Volatile.Write(ref s_timerDispatched, 0);

        var procedure = new DirectN.WNDPROC(
            static (hwnd, message, wParam, lParam) =>
            {
                if (
                    message == 0x020A /* WM_MOUSEWHEEL */
                )
                {
                    _ = Interlocked.Increment(ref s_wheelDispatched);
                }
                else if (
                    message == 0x0113 /* WM_TIMER */
                )
                {
                    _ = Interlocked.Increment(ref s_timerDispatched);

                    var now = Environment.TickCount64;
                    var gap = now - Interlocked.Exchange(ref s_lastTimerTickMs, now);
                    if (gap > Volatile.Read(ref s_maxTimerGapMs))
                    {
                        Volatile.Write(ref s_maxTimerGapMs, gap);
                    }
                }

                return DirectN.Functions.DefWindowProcW(hwnd, message, wParam, lParam);
            }
        );
        s_decoyProcedures.Add(procedure); // Rooted for the life of the process, as the decoy procedures above are.

        const string className = "Win32BlazorWebViewAot.MessageCounter";
        var name = Marshal.StringToHGlobalUni(className);
        try
        {
            if (Interlocked.CompareExchange(ref s_counterClass, 1, 0) == 0)
            {
                var windowClass = new DirectN.WNDCLASSW
                {
                    style = 0,
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(procedure),
                    hInstance = (DirectN.HINSTANCE)
                        (nint)DirectN.Functions.GetModuleHandleW(default),
                    lpszClassName = new DirectN.PWSTR(name),
                };

                if (DirectN.Functions.RegisterClassW(in windowClass) == 0)
                {
                    throw new InvalidOperationException(
                        $"RegisterClassW for the counting window failed: Win32 error {Marshal.GetLastWin32Error()}."
                    );
                }
            }

            return DirectN
                .Functions.CreateWindowExW(
                    0,
                    new DirectN.PWSTR(name),
                    new DirectN.PWSTR(name),
                    0,
                    0,
                    0,
                    0,
                    0,
                    HWND.MESSAGE,
                    default,
                    (DirectN.HINSTANCE)(nint)DirectN.Functions.GetModuleHandleW(default),
                    IntPtr.Zero
                )
                .Value;
        }
        finally
        {
            Marshal.FreeHGlobal(name);
        }
    }

    /// <summary>
    /// Work queued after shutdown faults with <see cref="Win32DispatcherException"/> rather than hanging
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
            throw new TimeoutException(
                $"Timed out waiting for the pump thread to settle. {threadError}"
            );
        }

        worker.Join(TimeSpan.FromSeconds(30));

        if (threadError is not null)
        {
            throw new InvalidOperationException(
                $"The pump thread failed: {threadError.GetType().Name}: {threadError.Message}"
            );
        }

        if (!completedFlag)
        {
            throw new InvalidOperationException(
                "Run() returned but the thread's message queue was never completed."
            );
        }

        if (ran)
        {
            throw new InvalidOperationException("Work posted after Run() returned still ran.");
        }

        if (
            outcome is null
            || !outcome.StartsWith(nameof(Win32DispatcherException), StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                $"Expected Win32DispatcherException for work posted after the pump ended, got {outcome ?? "no outcome"}."
            );
        }
    }

    /// <summary>
    /// Regression: work that was accepted but never dequeued kept its caller waiting forever. <c>Dispose</c> completed the queue and
    /// destroyed its message window while leaving the items still in it untouched, so nothing ever completed their tasks — and a host
    /// that pumps its own messages, or disposes from another thread, reaches that state without any quit message involved.
    /// The owning thread never pumps here, which makes "still queued at disposal" exact rather than racy. The awaiter must see
    /// <see cref="Win32DispatcherException"/> naming the disposal — not the refusal a post made after shutdown gets (scenario 24).
    /// </summary>
    private static void WorkQueuedAtDisposalFaults(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var disposeNow = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        Win32MessageQueue? queue = null;
        var ran = false;
        Exception? threadError = null;

        var worker = new Thread(() =>
        {
            try
            {
                queue = new Win32MessageQueue();
                ready.Set();

                // No pumping at all: the posted wake-up stays unread, so the item is certainly still queued when Dispose runs.
                _ = disposeNow.Wait(TimeSpan.FromSeconds(60));
                queue.Dispose();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }
            finally
            {
                settled.Set();
            }
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true; // A failure mid-scenario must not keep the harness alive on a waiting thread.
        worker.Start();

        if (!ready.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new TimeoutException(
                "Timed out waiting for the queue thread to create its queue."
            );
        }

        var pending = queue!.InvokeAsync(() => Volatile.Write(ref ran, true));

        // Accepted work on a live queue must not have settled yet — otherwise the fault below could come from anywhere.
        Thread.Sleep(250);
        if (pending.IsCompleted)
        {
            throw new InvalidOperationException(
                "The posted work settled before disposal, so nothing was queued at teardown here."
            );
        }

        disposeNow.Set();

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new TimeoutException(
                $"Timed out waiting for the queue thread to dispose. {threadError}"
            );
        }

        worker.Join(TimeSpan.FromSeconds(30));
        if (threadError is not null)
        {
            throw new InvalidOperationException(
                $"The queue thread failed: {threadError.GetType().Name}: {threadError.Message}"
            );
        }

        // The queue is gone, so nothing will ever run this item; the wait has to end with a fault rather than silence.
        for (var attempt = 0; attempt < 200 && !pending.IsCompleted; attempt++)
        {
            Thread.Sleep(50);
        }

        if (!pending.IsCompleted)
        {
            throw new InvalidOperationException(
                "Work queued when the queue was disposed never completed: its awaiter is still waiting on a queue that no longer exists."
            );
        }

        if (Volatile.Read(ref ran))
        {
            throw new InvalidOperationException(
                "Work queued at disposal ran after its queue was destroyed."
            );
        }

        var baseException = pending.Exception!.GetBaseException();
        if (baseException is not Win32DispatcherException)
        {
            throw new InvalidOperationException(
                $"Expected Win32DispatcherException for work queued at disposal, got {baseException.GetType().Name}: {baseException.Message}."
            );
        }

        // The distinction that matters: abandoned by disposal, not refused as a post after shutdown (scenario 24's path).
        if (!baseException.Message.Contains("disposed", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The item faulted with the closed-queue refusal instead of the disposal fault: {baseException.Message}."
            );
        }

        s_notes.Add($"queued work abandoned as {baseException.GetType().Name}");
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
                var first = new BlazorWebViewWindow(
                    "Win32BlazorWebViewAot.LifetimeTests second loop 1"
                );
                first.View.UnhandledException += Watch;
                Configure(first.View, services, delay);
                first.Show();
                firstQueue = Win32MessageQueue.GetOrCreateForCurrentThread();
                firstClose = first.Close;
                firstShown.Set();

                // The harness closes this window once its page has rendered — never before, or the start would be cut off rather than tested.
                _ = first.Run();

                var second = new BlazorWebViewWindow(
                    "Win32BlazorWebViewAot.LifetimeTests second loop 2"
                );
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
                throw new InvalidOperationException(
                    $"The worker never published the {which} window's queue."
                );
            }

            if (!queue.TryPost(close))
            {
                throw new InvalidOperationException(
                    $"The {which} loop's queue refused the close, so its Run() would never return."
                );
            }
        }

        try
        {
            if (!firstShown.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    "The worker thread never showed a window on its first loop."
                );
            }

            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "the window on the thread's first loop to render its page"
            );
            CloseOnItsThread(firstQueue, firstClose, "first");

            if (!secondShown.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never opened a window on a second loop after the first Run() returned: {threadError?.Message ?? "no exception"}."
                );
            }

            // The whole point of the scenario: a fresh view on a thread whose previous pump is gone still brings its page up.
            WaitFor(
                () => BackgroundWorkState.Started >= 2,
                TimeSpan.FromSeconds(90),
                "the window on the same thread's second loop to render its page"
            );
            CloseOnItsThread(secondQueue, secondClose, "second");

            if (!settled.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    "The worker never finished both message loops."
                );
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
                        $"Both loops ran, but the views reported failures: {string.Join(" | ", reports.Select(r => $"{r.GetType().Name}: {r.Message}"))}"
                    );
                }
            }

            if (firstQueue?.IsComplete != true || secondQueue?.IsComplete != true)
            {
                throw new InvalidOperationException(
                    $"Each loop has to retire its own queue: first {firstQueue?.IsComplete}, second {secondQueue?.IsComplete}."
                );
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
