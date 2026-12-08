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
/// Scenarios 1a-10a: closing, disposing and crashing windows while the view is mid-work.
/// Add new shutdown/teardown scenarios here.
/// </summary>
internal static partial class Program
{
    // the supported shutdown path, with work still running. The window's WM_CLOSE teardown disposes the view;
    // the component's task must still reach its end afterwards instead of being abandoned mid-await.
    private static void CloseDuringAsyncWork(
        IServiceProvider services,
        int delay,
        bool throwException
    )
    {
        var window = OpenWindow(services, delay, throwException);

        WaitFor(
            () => BackgroundWorkState.Started >= 1,
            TimeSpan.FromSeconds(60),
            "background work to start"
        );
        Pump.For(s_hold);

        window.Close();
        WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "window to close");

        // The task outlives the view: it finishes (or faults) on the thread pool, and nothing about that may reach the host.
        WaitFor(
            () => BackgroundWorkState.Finished >= 1,
            FromDelay(delay, 30),
            "background work to finish"
        );
    }

    // closing while a call into JavaScript is in flight. The reply can never arrive — the renderer is gone —
    // so the awaiting component must be faulted by Blazor rather than left pending forever.
    private static void CloseDuringJsInterop(IServiceProvider services, int delay)
    {
        var window = OpenWindow(services, delay, awaitJsInterop: true);

        WaitFor(
            () => BackgroundWorkState.JsStarted >= 1,
            TimeSpan.FromSeconds(60),
            "the JS interop call to start"
        );
        Pump.For(TimeSpan.FromMilliseconds(300));

        window.Close();
        WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "window to close");

        // Pending interop is released by renderer disposal: the component reaches its finally block. If this times out with
        // JsFinished still 0, the await was orphaned — a real leak, not a slow machine.
        WaitFor(
            () => BackgroundWorkState.Finished >= 1,
            FromDelay(delay, 30),
            "the awaited interop to be released"
        );

        if (BackgroundWorkState.JsFinished >= 1)
        {
            // Not a failure — the page answered before teardown. Recorded so the run says which case actually happened.
            s_notes.Add(
                "the JS promise resolved before disposal; interop was not in flight at close"
            );
        }
    }

    // WM_CLOSE lands while CreateCoreWebView2CompositionControllerAsync is still pending. The startup task
    // must end (completed or faulted) and the window must go away without an exception escaping from a half-built browser.
    private static void CloseDuringInitialization(IServiceProvider services, int delay)
    {
        var window = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        Configure(window.View, services, delay);

        window.Show();

        // No pumping in between: the close is posted before any initialization callback can be delivered.
        var start = window.View.StartWebViewAsync();
        window.Close();

        WaitFor(() => start.IsCompleted, TimeSpan.FromSeconds(60), "startup to settle");
        WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "window to close");

        if (start.IsFaulted)
        {
            // A browser that was cancelled mid-creation is expected; it must not have taken the process down. Report which
            // way it went so a change in behaviour is visible rather than silently accepted.
            s_notes.Add($"startup faulted as {start.Exception!.GetBaseException().GetType().Name}");
        }

        if (!window.View.IsDisposed)
        {
            throw new InvalidOperationException(
                "The window closed but its view was never disposed."
            );
        }
    }

    // the browser exists and the first Navigate has been issued, but the page (and Blazor's own startup) is
    // still loading when the user closes the window.
    private static void CloseDuringNavigation(IServiceProvider services, int delay)
    {
        var window = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };

        using var initialized = new ManualResetEventSlim();
        window.View.BlazorWebViewInitialized += (_, _) => initialized.Set();

        Configure(window.View, services, delay);
        window.Show();

        var start = window.View.StartWebViewAsync();
        WaitFor(() => start.IsCompleted, TimeSpan.FromSeconds(60), "startup to settle");
        if (start.IsFaulted)
        {
            throw start.Exception!.GetBaseException();
        }

        // Initialized means the controller and IPC bridge exist; the host page is loading right now.
        if (!initialized.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new TimeoutException("Timed out waiting for BlazorWebViewInitialized.");
        }

        window.Close();
        WaitFor(
            () => window.IsDisposed,
            TimeSpan.FromSeconds(30),
            "window to close during navigation"
        );
    }

    // the documented order — dispose the view while the HWND is still alive (component disposal needs a live
    // browser and a pumping loop), then destroy the window.
    private static void DisposeViewBeforeWindow(IServiceProvider services, int delay)
    {
        var window = OpenWindow(services, delay);

        WaitFor(
            () => BackgroundWorkState.Started >= 1,
            TimeSpan.FromSeconds(60),
            "background work to start"
        );
        Pump.For(s_hold);

        var dispose = window.View.DisposeAsync().AsTask();
        WaitFor(() => dispose.IsCompleted, TimeSpan.FromSeconds(30), "the view to dispose");
        if (dispose.IsFaulted)
        {
            throw dispose.Exception!.GetBaseException();
        }

        if (!window.View.IsDisposed)
        {
            throw new InvalidOperationException(
                "DisposeAsync completed without marking the view disposed."
            );
        }

        window.Dispose();
        WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(10), "the window to be destroyed");
        WaitFor(
            () => BackgroundWorkState.Finished >= 1,
            FromDelay(delay, 30),
            "background work to finish"
        );
    }

    // disposal is idempotent — the same task for a second call, and a window that survives being disposed
    // twice (the second one from a finalizer path in real apps).
    private static void DisposeTwice(IServiceProvider services, int delay)
    {
        var window = OpenWindow(services, delay);

        WaitFor(
            () => BackgroundWorkState.Started >= 1,
            TimeSpan.FromSeconds(60),
            "background work to start"
        );

        var first = window.View.DisposeAsync().AsTask();
        var second = window.View.DisposeAsync().AsTask();
        if (!ReferenceEquals(first, second))
        {
            throw new InvalidOperationException(
                "The second DisposeAsync started a second teardown."
            );
        }

        WaitFor(() => first.IsCompleted, TimeSpan.FromSeconds(30), "the view to dispose");
        if (first.IsFaulted)
        {
            throw first.Exception!.GetBaseException();
        }

        window.Dispose();
        window.Dispose();

        if (!window.IsDisposed)
        {
            throw new InvalidOperationException(
                "The window reports itself alive after two Dispose calls."
            );
        }

        WaitFor(
            () => BackgroundWorkState.Finished >= 1,
            FromDelay(delay, 30),
            "background work to finish"
        );
    }

    // several views on one UI thread share its message queue and synchronization context; closing them at the
    // same time must not interleave teardown into a half-disposed state.
    private static void CloseMultipleWindows(IServiceProvider services, int delay, int count)
    {
        var windows = new List<BlazorWebViewWindow>(count);
        for (var i = 0; i < count; i++)
        {
            var window = OpenWindow(services, delay, throwException: i % 2 == 1);
            windows.Add(window);
        }

        WaitFor(
            () => BackgroundWorkState.Started >= count,
            TimeSpan.FromSeconds(90),
            $"{count} windows to start work"
        );
        Pump.For(s_hold);

        foreach (var window in windows)
        {
            window.Close();
        }

        WaitFor(
            () => windows.TrueForAll(w => w.IsDisposed),
            TimeSpan.FromSeconds(60),
            "all windows to close"
        );
        WaitFor(
            () => BackgroundWorkState.Finished >= count,
            FromDelay(delay, 60),
            $"{count} work items to finish"
        );
    }

    // one environment behind two views. Closing the first must not dispose what the second still uses, and
    // closing the last must not double-dispose the shared environment.
    private static void CloseSharedEnvironment(int delay)
    {
        var environmentsCreated = 0;

        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Error);
            builder.AddProvider(new CapturingLoggerProvider(s_logged));
        });
        services
            .AddWin32BlazorWebViewAot()
            .UseSharedCoreWebView2Environment(
                (_, cancellationToken) =>
                {
                    Interlocked.Increment(ref environmentsCreated);
                    // The runtime call is nullable-returning: a WebView2 that hands back nothing is an environment creation failure.
                    return new ValueTask<DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2Environment>>(
                        WebView2.Functions.CreateCoreWebView2EnvironmentWithOptionsAsync(
                            null,
                            null,
                            null
                        )!
                    );
                }
            );

        using var provider = services.BuildServiceProvider();

        var first = OpenWindow(provider, delay);
        var second = OpenWindow(provider, delay);

        WaitFor(
            () => BackgroundWorkState.Started >= 2,
            TimeSpan.FromSeconds(90),
            "both windows to start work"
        );
        Pump.For(s_hold);

        if (Volatile.Read(ref environmentsCreated) != 1)
        {
            throw new InvalidOperationException(
                $"Expected one shared environment, created {environmentsCreated}."
            );
        }

        first.Close();
        WaitFor(() => first.IsDisposed, TimeSpan.FromSeconds(30), "the first window to close");

        // The survivor keeps working: its browser was not owned by the window that went away.
        Pump.For(s_hold);
        if (BackgroundWorkState.Started < 2)
        {
            throw new InvalidOperationException("Closing one view stopped the other's work.");
        }

        second.Close();
        WaitFor(() => second.IsDisposed, TimeSpan.FromSeconds(30), "the second window to close");
        WaitFor(
            () => BackgroundWorkState.Finished >= 2,
            FromDelay(delay, 60),
            "both work items to finish"
        );
    }

    // kill the browser process and check that the crash is reported through BrowserProcessFailed, that the
    // window still closes cleanly, and that no exception from an already-dead COM object escapes.
    private static void BrowserProcessCrash(IServiceProvider services, int delay)
    {
        var before = SnapshotBrowserProcesses();

        var window = OpenWindow(services, delay);
        WaitFor(
            () => BackgroundWorkState.Started >= 1,
            TimeSpan.FromSeconds(60),
            "background work to start"
        );

        var ours = WaitForOwnBrowserProcess(before);
        if (ours.Count == 0)
        {
            throw new InvalidOperationException(
                "No msedgewebview2 process appeared after starting the view; cannot simulate a crash on this machine."
            );
        }

        WaitFor(
            () => window.View.WebView is not null,
            TimeSpan.FromSeconds(30),
            "the browser to be reachable"
        );

        var crashed = new ManualResetEventSlim();
        string? reportedKind = null;
        bool? terminal = null;
        window.View.BrowserProcessFailed += (_, e) =>
        {
            reportedKind = e.ProcessFailedKind.ToString();
            terminal = e.IsTerminal;
            crashed.Set();
        };

        foreach (var process in ours)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception exception)
            {
                // A process that already exited on its own is the outcome we were trying to cause.
                s_notes.Add($"kill({process.Id}): {exception.GetType().Name}");
            }
        }

        Pump.For(TimeSpan.FromSeconds(2));
        if (!crashed.Wait(TimeSpan.FromSeconds(30)))
        {
            throw new InvalidOperationException(
                "The browser died but BrowserProcessFailed never fired."
            );
        }

        s_notes.Add($"reported {reportedKind}, terminal={terminal}");

        // Closing after a crash is the interesting part: every COM call in teardown now returns a dead-object HRESULT.
        window.Close();
        WaitFor(
            () => window.IsDisposed,
            TimeSpan.FromSeconds(30),
            "the window to close after a browser crash"
        );
    }

    // work dispatched from another thread while the view is being torn down must complete or fault — never
    // hang — and its failure must not reach the host's unhandled path as an app bug.
    private static void DispatcherWorkDuringShutdown(IServiceProvider services, int delay)
    {
        var window = OpenWindow(services, delay);
        WaitFor(
            () => BackgroundWorkState.Started >= 1,
            TimeSpan.FromSeconds(60),
            "background work to start"
        );

        var dispatcher = window.View.Dispatcher;
        var tasks = new List<Task>();
        using var dispatched = new ManualResetEventSlim();
        using var worker = new ManualResetEventSlim();

        var thread = new Thread(() =>
        {
            for (var i = 0; i < 50; i++)
            {
                tasks.Add(dispatcher.InvokeAsync(() => { }));
            }

            dispatched.Set();
            worker.Wait(TimeSpan.FromSeconds(30));
        });
        thread.IsBackground = true;
        thread.Start();

        if (!dispatched.Wait(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("Timed out dispatching work to the UI thread.");
        }

        // Teardown begins while that work is queued behind it.
        var dispose = window.View.DisposeAsync().AsTask();
        window.Close();

        worker.Set();
        thread.Join(TimeSpan.FromSeconds(30));

        WaitFor(
            () => tasks.TrueForAll(t => t.IsCompleted),
            TimeSpan.FromSeconds(30),
            "all dispatched work to settle"
        );
        WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");

        var ran = 0;
        foreach (var task in tasks)
        {
            if (task.IsFaulted)
            {
                // Expected for the items that arrived after the renderer went away. Any exception type is acceptable here as
                // long as it stayed attached to its own task, which is what this scenario is about.
                continue;
            }

            ran++;
        }

        s_notes.Add($"{ran}/{tasks.Count} dispatched items ran before shutdown");
    }

    // An application may hand its window to something that disposes it from wherever that work happens — a cancellation callback,
    // a task continuation. Disposing must still close the window instead of throwing out of Dispose: BlazorWebView.DisposeAsync
    // starts with ThrowIfNotOnUIThread, so today that throw escapes Dispose before any teardown has run.
    private static void DisposeFromAnotherThreadStillCloses(IServiceProvider services, int delay)
    {
        using var started = new ManualResetEventSlim(false);
        using var loopEnded = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        var exitCode = int.MinValue;
        Exception? threadError = null;
        Exception? disposeError = null;

        var worker = new Thread(() =>
        {
            try
            {
                Win32MessageQueue.GetOrCreateForCurrentThread();

                // QuitOnDestroy stays at its default: the destruction this disposal causes is what ends Run().
                window = new BlazorWebViewWindow("Win32BlazorWebViewAot.ForeignDispose");
                Configure(window.View, services, delay);
                window.Show();

                // Started by a continuation rather than waited for here: startup completes on the loop Run is about to pump,
                // and blocking this thread before that would stall the very work being awaited.
                var start = window.View.StartWebViewAsync();
                _ = start.ContinueWith(
                    t =>
                    {
                        if (t.IsFaulted)
                        {
                            threadError = t.Exception!.GetBaseException();
                        }

                        started.Set();
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.None,
                    TaskScheduler.Default
                );

                exitCode = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
                started.Set();
            }
            finally
            {
                loopEnded.Set();
            }
        });

        worker.IsBackground = true;
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();

        try
        {
            if (!started.Wait(TimeSpan.FromSeconds(90)))
            {
                throw new TimeoutException(
                    "Timed out waiting for the view to start on the window thread."
                );
            }

            if (threadError is not null)
            {
                throw new InvalidOperationException(
                    $"The window thread failed early: {threadError.GetType().Name}: {threadError.Message}"
                );
            }

            // The disposal under test, on this thread rather than the one that created the window.
            try
            {
                window!.Dispose();
            }
            catch (Exception exception)
            {
                disposeError = exception;
            }

            if (disposeError is not null)
            {
                throw new InvalidOperationException(
                    $"Dispose threw {disposeError.GetType().Name} from a foreign thread: {disposeError.Message}"
                );
            }

            // And it is not only silent survival: the window really goes away, on its own thread, and that close ends Run().
            WaitFor(
                () => window!.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the foreign-thread disposal to mark the window disposed"
            );
            WaitFor(
                () => !Functions.IsWindow(window!.Handle),
                TimeSpan.FromSeconds(30),
                "the HWND to be destroyed on the thread that owns it"
            );

            if (!loopEnded.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new TimeoutException(
                    "Disposing the window from another thread never ended its message loop."
                );
            }

            worker.Join(TimeSpan.FromSeconds(30));

            if (threadError is not null)
            {
                throw new InvalidOperationException(
                    $"The window thread failed during teardown: {threadError.GetType().Name}: {threadError.Message}"
                );
            }

            if (exitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Run() returned exit code {exitCode} instead of WM_QUIT's 0."
                );
            }
        }
        finally
        {
            // Whatever failed, do not leave a live window pumping on an orphan thread. Disposing again from here is the same
            // hand-off the scenario is testing, which is exactly why it has to be safe.
            if (!loopEnded.IsSet && window is not null)
            {
                window.Dispose();
                _ = loopEnded.Wait(TimeSpan.FromSeconds(30));
            }
        }
    }

    // Closing a window destroys it, so QuitOnDestroy may end the thread's loop only when nothing else on that thread is left to
    // pump for: an app with two windows keeps running after the user closes one of them and quits when the last one goes.
    private static void LastWindowCloseEndsTheLoop(IServiceProvider services, int delay)
    {
        using var firstClosed = new ManualResetEventSlim(false);
        using var survivorWorked = new ManualResetEventSlim(false);
        using var loopEnded = new ManualResetEventSlim(false);

        Win32MessageQueue? queue = null;
        Win32Window? closing = null;
        Win32Window? survivor = null;
        var exitCode = int.MinValue;
        Exception? threadError = null;

        var worker = new Thread(() =>
        {
            try
            {
                queue = Win32MessageQueue.GetOrCreateForCurrentThread();

                // Both windows leave QuitOnDestroy at its default: the first close must not quit, the second one must.
                closing = new Win32Window("Win32BlazorWebViewAot.LastQuitClosing");
                survivor = new Win32Window("Win32BlazorWebViewAot.LastQuitSurvivor");
                closing.Show();
                survivor.Show();

                _ = queue.TryPost(closing.Close);
                _ = queue.TryPost(() => firstClosed.Set());

                exitCode = closing.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
                firstClosed.Set();
            }
            finally
            {
                loopEnded.Set();
            }
        });

        worker.IsBackground = true;
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();

        try
        {
            if (!firstClosed.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new TimeoutException("The first window never closed.");
            }

            WaitFor(
                () => closing!.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the first window to close"
            );

            // The loop has to still be running: a window is alive on this thread and nobody asked the app to quit. Under the old
            // rule Run() returned with the first WM_DESTROY, so this is where a regression shows up.
            Pump.For(TimeSpan.FromSeconds(1));
            if (loopEnded.IsSet)
            {
                throw new InvalidOperationException(
                    "Closing one of two live windows ended the message loop while the other was still open."
                );
            }

            // And it is a working loop, not one stalled inside teardown.
            if (!queue!.TryPost(() => survivorWorked.Set()))
            {
                throw new InvalidOperationException(
                    "Could not post work to the queue that survived the first close."
                );
            }

            WaitFor(
                () => survivorWorked.IsSet,
                TimeSpan.FromSeconds(10),
                "work to run on the surviving loop"
            );

            // Closing the last live window is what ends it.
            if (!queue.TryPost(survivor!.Close))
            {
                throw new InvalidOperationException("Could not post the second close.");
            }

            if (!loopEnded.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new TimeoutException("Closing the last live window never ended Run().");
            }

            worker.Join(TimeSpan.FromSeconds(30));

            if (threadError is not null)
            {
                throw new InvalidOperationException(
                    $"The pump thread failed: {threadError.GetType().Name}: {threadError.Message}"
                );
            }

            if (exitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Run() returned exit code {exitCode} instead of WM_QUIT's 0."
                );
            }

            if (!survivor.IsDisposed)
            {
                throw new InvalidOperationException(
                    "The loop ended but the last window was never destroyed."
                );
            }
        }
        finally
        {
            // Whatever failed, do not leave a live window pumping on an orphan thread.
            if (!loopEnded.IsSet && queue is not null)
            {
                _ = queue.TryPost(() => survivor?.Close());
                _ = loopEnded.Wait(TimeSpan.FromSeconds(30));
            }

            closing?.Dispose();
            survivor?.Dispose();
        }
    }

    // Dispose is a teardown, not just a release of handles: an owner that throws its window away instead of closing it expects
    // the same end as a close, because Run() is what returns. That needs WM_DESTROY to reach the window — the message routing
    // entry has to outlive DestroyWindow — otherwise the HWND disappears and the loop keeps pumping with nothing left in it.
    private static void DisposeOnItsOwnThreadEndsTheLoop(IServiceProvider services, int delay)
    {
        using var loopEnded = new ManualResetEventSlim(false);

        Win32MessageQueue? queue = null;
        Win32Window? window = null;
        var exitCode = int.MinValue;
        Exception? threadError = null;

        var worker = new Thread(() =>
        {
            try
            {
                queue = Win32MessageQueue.GetOrCreateForCurrentThread();

                // QuitOnDestroy stays at its default: this disposal is the only thing that can end the loop.
                window = new Win32Window("Win32BlazorWebViewAot.OwningDispose");
                window.Show();

                // Posted rather than called directly, so the teardown runs on the pump exactly as a close would.
                _ = queue.TryPost(window.Dispose);

                exitCode = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }
            finally
            {
                loopEnded.Set();
            }
        });

        worker.IsBackground = true;
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();

        try
        {
            if (!loopEnded.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new TimeoutException(
                    "Disposing the window on its own thread never ended Run()."
                );
            }

            worker.Join(TimeSpan.FromSeconds(30));

            if (threadError is not null)
            {
                throw new InvalidOperationException(
                    $"The pump thread failed: {threadError.GetType().Name}: {threadError.Message}"
                );
            }

            if (exitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Run() returned exit code {exitCode} instead of WM_QUIT's 0."
                );
            }

            // Not just a quit: the window really was destroyed, which is what raised the WM_DESTROY that ended the loop.
            if (!window!.IsDisposed || Functions.IsWindow(window.Handle))
            {
                throw new InvalidOperationException(
                    "The loop ended but the disposed window outlived it."
                );
            }
        }
        finally
        {
            // A thread that is still pumping owns a live window; hand it the same disposal and wait for it to land.
            if (!loopEnded.IsSet && queue is not null)
            {
                _ = queue.TryPost(() => window?.Dispose());
                _ = loopEnded.Wait(TimeSpan.FromSeconds(30));
            }

            window?.Dispose();
        }
    }

    // Windows sends these two when the user logs off or the machine shuts down. The harness has no way to end its own session,
    // so they are sent to the window exactly as the shell sends them.
    private const uint WmQueryEndSession = 0x0011;
    private const uint WmEndSession = 0x0016;

    /// <summary>
    /// A close the application refuses has to leave the window as it was: still open, and not marked as closing, so any later
    /// close still works. The latch used to be set before the hooks ran and never cleared, which turned one refused close into a
    /// window that no later request could shut down.
    /// </summary>
    private static void CancelledCloseLeavesTheWindowClosable(IServiceProvider unused, int delay)
    {
        var window = new CloseProbeWindow("Win32BlazorWebViewAot.CancelledClose");

        try
        {
            var refuse = true;
            var closingCount = 0;
            var closedCount = 0;
            window.Closing += (_, e) =>
            {
                closingCount++;
                e.Cancel = refuse;
            };
            window.Closed += (_, _) => closedCount++;

            Pump.For(TimeSpan.FromMilliseconds(200));

            window.Close();
            Pump.For(TimeSpan.FromMilliseconds(500));

            if (closingCount != 1)
            {
                throw new InvalidOperationException(
                    $"Closing ran {closingCount} time(s) for one close request."
                );
            }

            if (window.IsDisposed)
            {
                throw new InvalidOperationException("A cancelled close destroyed the window.");
            }

            // The point of the scenario: a refused close must not leave the window half-closed, or nothing can close it later.
            if (window.IsClosing)
            {
                throw new InvalidOperationException(
                    "A cancelled close left IsClosing true; the window is stuck closing."
                );
            }

            refuse = false;
            window.Close();
            WaitFor(
                () => window.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the second close to take effect"
            );
            Pump.For(TimeSpan.FromMilliseconds(200));

            if (closingCount != 2 || closedCount != 1)
            {
                throw new InvalidOperationException(
                    $"Closing ran {closingCount} time(s) and Closed {closedCount} time(s); a refused close followed by a real one is two and one."
                );
            }

            s_notes.Add(
                "refused close left the window open and closable; the next close destroyed it (Closed once)"
            );
        }
        finally
        {
            window.Dispose();
        }
    }

    /// <summary>
    /// A logoff or shutdown has to reach a window holding a live view, or the renderer never disposes its components and the
    /// process is killed mid-render. <c>WM_QUERYENDSESSION</c> asks and must be answered TRUE; <c>WM_ENDSESSION</c> says it really
    /// happened and starts the same teardown a close would, which cannot be refused at that point.
    /// </summary>
    private static void SessionEndReachesALiveView(IServiceProvider services, int delay)
    {
        UnmountProbe.Reset();

        var window = OpenWindow(services, delay);
        window.View.RootComponents.Add<UnmountProbe>("#extra");
        WaitFor(
            () => UnmountProbe.Mounted >= 1,
            TimeSpan.FromSeconds(30),
            "the probe component to mount"
        );

        try
        {
            var sessionEndingCount = 0;
            var closedCount = 0;
            window.SessionEnding += (_, _) => sessionEndingCount++;
            window.Closed += (_, _) => closedCount++;

            // Answering FALSE would hold up the whole session, so the window consents — and consenting is not yet a teardown.
            var consent = Functions.SendMessageW(
                window.Handle.Value,
                WmQueryEndSession,
                IntPtr.Zero,
                0
            );
            if (consent != 1)
            {
                throw new InvalidOperationException(
                    $"WM_QUERYENDSESSION answered {consent}; the window must answer TRUE."
                );
            }

            if (sessionEndingCount != 1)
            {
                throw new InvalidOperationException(
                    $"SessionEnding ran {sessionEndingCount} time(s) for one query."
                );
            }

            if (window.IsClosing || window.IsDisposed)
            {
                throw new InvalidOperationException(
                    "Answering the session query already started tearing the window down."
                );
            }

            // wParam TRUE: the session really is ending. A cancelled shutdown arrives as FALSE and must change nothing.
            _ = Functions.SendMessageW(window.Handle.Value, WmEndSession, 1, 0);

            WaitFor(
                () => window.IsDisposed,
                TimeSpan.FromSeconds(60),
                "the window to close at session end"
            );
            WaitFor(
                () => UnmountProbe.Disposed >= 1,
                TimeSpan.FromSeconds(60),
                "teardown to reach the mounted component"
            );

            if (closedCount != 1)
            {
                throw new InvalidOperationException(
                    $"Closed ran {closedCount} time(s); one session end closes once."
                );
            }

            s_notes.Add(
                "WM_QUERYENDSESSION answered TRUE, WM_ENDSESSION closed the window and disposed the mounted component"
            );
        }
        finally
        {
            window.Dispose();
        }
    }

    /// <summary>A plain top-level window with no view, for exercising the close path on its own.</summary>
    private sealed class CloseProbeWindow(string title) : Win32Window(title) { }
}
