using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LifetimeTests.Components;
using WebView2.Utilities;
using Functions = DirectN.Functions;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// Scenarios 58 to 62: who decides whether a window is on screen. <see cref="Win32Window.Run"/> shows the window it was called on, unless the
/// application said otherwise with <see cref="Win32Window.Hide"/> first — so forgetting to show is no longer a silent failure, and a window an
/// application is deliberately holding back stays off screen. The rest keep that rule narrow: the last call before <see cref="Win32Window.Run"/>
/// decides, only the run window is shown, and visibility stays changeable as often as the application likes afterwards.
/// Add new visibility scenarios here.
/// </summary>
internal static partial class Program
{
    /// <summary>
    /// The shape almost every application uses: create a window, hand it its page, run it — without a call that says "put it on screen".
    /// Today the loop turns happily either way, so an application that forgets to show gets a running pump and nothing visible. The page has
    /// to come up too, because showing happens before the first pump delivers <see cref="Win32Window.OnConstructed"/>, where auto-start begins.
    /// Runs on its own STA thread so the harness keeps its own loop, like <see cref="SecondLoopOnOneThreadStartsItsView"/>.
    /// </summary>
    private static void RunShowsItsOwnWindow(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;

        var worker = new Thread(() =>
        {
            try
            {
                // QuitOnDestroy stays at its default: the close the harness posts is what ends Run().
                window = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests auto show");

                // Deliberately no Show(): this scenario exists to prove Run() does it.
                Configure(window.View, services, delay);
                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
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

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            // Give the worker its first pass through the loop, which is where a window that was never shown gets shown.
            Pump.For(TimeSpan.FromSeconds(3));

            if (queue is null)
            {
                throw new InvalidOperationException("The worker never published its queue.");
            }

            // The window's own flag would pass even if nothing reached Win32, so ask Windows what it is showing.
            if (window is null || !Functions.IsWindowVisible(window.Handle))
            {
                throw new InvalidOperationException("Run() pumped without showing its own window.");
            }

            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "the page of a window that Run() showed to render"
            );
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// The other half of the rule: a window the application hid before running it stays off screen — a tray application or a splash that is not
    /// due yet — and its page still comes up, so the moment it is finally shown there is something correct on it. Both halves are read from the
    /// window's own thread where it matters: the browser controller is apartment-affine, so its visibility is recorded by work posted into the loop.
    /// Runs on its own STA thread, like <see cref="SecondLoopOnOneThreadStartsItsView"/>.
    /// </summary>
    private static void HiddenBeforeRunStaysHiddenAndRendersWhenShown(
        IServiceProvider services,
        int delay
    )
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;
        (bool Window, bool Browser)? shown = null;

        var worker = new Thread(() =>
        {
            try
            {
                window = new BlazorWebViewWindow(
                    "Win32BlazorWebViewAot.LifetimeTests hidden at run"
                );
                Configure(window.View, services, delay);

                // The application's way of saying "not yet": Hide() is the last visibility call before Run().
                window.Hide();
                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            Pump.For(TimeSpan.FromSeconds(3));

            if (queue is null || window is null)
            {
                throw new InvalidOperationException("The worker never published its queue.");
            }

            if (Functions.IsWindowVisible(window.Handle))
            {
                throw new InvalidOperationException(
                    "Run() showed a window the application hid before running it."
                );
            }

            // Hidden is not the same as stopped: the page has to come up anyway, or showing the window later reveals nothing but blank space.
            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "a hidden window's page to start"
            );

            if (!queue.TryPost(window.Show))
            {
                throw new InvalidOperationException(
                    "The loop's queue refused the Show(), so it could not be tested."
                );
            }

            // Read on the owning thread: the controller belongs to this apartment, so a harness-thread read would be unsupported rather than proof.
            if (
                !queue.TryPost(() =>
                    shown = (
                        Functions.IsWindowVisible(window.Handle),
                        window.View.Controller?.IsVisible ?? false
                    )
                )
            )
            {
                throw new InvalidOperationException(
                    "The loop's queue refused the read, so it could not be tested."
                );
            }

            WaitFor(
                () => shown is not null,
                TimeSpan.FromSeconds(30),
                "the shown window's state to be recorded"
            );

            if (shown != (true, true))
            {
                throw new InvalidOperationException(
                    $"A window shown after running hidden should show its browser too, got window {shown!.Value.Window}, browser {shown.Value.Browser}."
                );
            }
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Which call decides, when an application made both of them: the last one before <see cref="Win32Window.Run"/>. Plain windows are enough —
    /// this is about the window rule, not the browser — and each loop holds exactly one window, so closing it is what lets the worker move on to
    /// the next case.
    /// </summary>
    private static void LastVisibilityCallBeforeRunWins(IServiceProvider services, int delay)
    {
        using var firstReady = new ManualResetEventSlim(false);
        using var secondReady = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        // One queue per loop: Run() retires the thread's queue when it returns, so the second window's close has to go to a fresh one.
        Win32MessageQueue? firstQueue = null;
        Win32MessageQueue? secondQueue = null;
        Win32Window? hiddenLast = null;
        Win32Window? shownLast = null;
        Action? closeHidden = null;
        Action? closeShown = null;
        Exception? threadError = null;

        var worker = new Thread(() =>
        {
            try
            {
                // Shown, then hidden: Hide() is the last word, so Run() must leave it off screen.
                hiddenLast = new Win32Window("Win32BlazorWebViewAot.LifetimeTests hide last");
                hiddenLast.Show();
                hiddenLast.Hide();
                firstQueue = Win32MessageQueue.GetOrCreateForCurrentThread();
                closeHidden = hiddenLast.Close;
                firstReady.Set();

                _ = hiddenLast.Run();

                // Hidden, then shown: Show() is the last word, so Run() must leave it on screen.
                shownLast = new Win32Window("Win32BlazorWebViewAot.LifetimeTests show last");
                shownLast.Hide();
                shownLast.Show();
                secondQueue = Win32MessageQueue.GetOrCreateForCurrentThread();
                closeShown = shownLast.Close;
                secondReady.Set();

                _ = shownLast.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!firstReady.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached its first Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            Pump.For(TimeSpan.FromSeconds(1.5));

            if (hiddenLast is null || Functions.IsWindowVisible(hiddenLast.Handle))
            {
                throw new InvalidOperationException(
                    "A Hide() after Show() before Run() has to leave the window off screen."
                );
            }

            _ = firstQueue?.TryPost(closeHidden!);

            if (!secondReady.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new InvalidOperationException(
                    $"Closing the only window of a loop did not end it, so the second case never ran: {threadError?.Message ?? "no exception"}."
                );
            }

            Pump.For(TimeSpan.FromSeconds(1.5));

            if (shownLast is null || !Functions.IsWindowVisible(shownLast.Handle))
            {
                throw new InvalidOperationException(
                    "A Show() after Hide() before Run() has to leave the window on screen."
                );
            }

            _ = secondQueue?.TryPost(closeShown!);
        }
        finally
        {
            // Whatever failed above, both loops have to be let go or this thread pumps until the process is killed.
            if (firstQueue is not null && closeHidden is not null)
            {
                _ = firstQueue.TryPost(closeHidden);
            }

            if (secondQueue is not null && closeShown is not null)
            {
                _ = secondQueue.TryPost(closeShown);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(30)))
        {
            throw new InvalidOperationException("The worker never finished both message loops.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// The scope limit that keeps create-now/reveal-later alive: <see cref="Win32Window.Run"/> shows the window it was called on and nobody else.
    /// A helper window the application is holding back stays off screen, and it still counts as a live window — closing the run window next to it
    /// must not end the loop, because that counting rule is what lets an application keep a pump alive for a window it has not revealed.
    /// </summary>
    private static void RunDoesNotShowOtherWindows(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);

        BlazorWebViewWindow? main = null;
        Win32Window? helper = null;
        Win32MessageQueue? queue = null;
        Action? closeMain = null;
        Action? closeHelper = null;
        Exception? threadError = null;

        var worker = new Thread(() =>
        {
            try
            {
                // Both keep QuitOnDestroy at its default, so the loop ends when the last of them is gone — shown or not.
                helper = new Win32Window("Win32BlazorWebViewAot.LifetimeTests held back");

                main = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests run window");
                Configure(main.View, services, delay);
                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                closeMain = main.Close;
                closeHelper = helper.Close;
                ready.Set();

                _ = main.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "the run window's page to render"
            );

            if (helper is null || Functions.IsWindowVisible(helper.Handle))
            {
                throw new InvalidOperationException(
                    "Run() showed a second window the application never asked it to show."
                );
            }

            // Closing the run window must leave the loop turning: the helper is still alive on this thread, hidden though it is.
            _ = queue?.TryPost(closeMain!);
            Pump.For(TimeSpan.FromSeconds(2));

            if (threadError is not null)
            {
                throw new InvalidOperationException(
                    $"The worker failed while closing one of two windows: {threadError}"
                );
            }

            if (main is null || !main.IsDisposed)
            {
                throw new InvalidOperationException(
                    "The run window never closed, so the loop's lifetime was not tested."
                );
            }

            _ = queue?.TryPost(closeHelper!);
        }
        finally
        {
            if (queue is not null)
            {
                if (closeMain is not null)
                {
                    _ = queue.TryPost(closeMain);
                }

                if (closeHelper is not null)
                {
                    _ = queue.TryPost(closeHelper);
                }
            }
        }

        WaitFor(
            () => threadError is not null || queue?.IsComplete == true,
            TimeSpan.FromSeconds(30),
            "the loop to end once both windows were gone"
        );

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Auto-show must not take visibility away from the application afterwards: hide and show it again, as often as you like. Each step is posted
    /// separately, so every one of them runs between messages of a live loop rather than inside one call — which is how an application's own
    /// notification handler would do it. The browser's visibility is read on the window's thread, because its controller is apartment-affine.
    /// </summary>
    private static void VisibilityTogglesKeepWorkingAfterAutoShow(
        IServiceProvider services,
        int delay
    )
    {
        using var ready = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;
        var states = new List<(bool Window, bool Browser)>();

        var worker = new Thread(() =>
        {
            try
            {
                window = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests toggling");
                Configure(window.View, services, delay);
                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "the window that Run() showed to render its page"
            );

            if (window is null || queue is null)
            {
                throw new InvalidOperationException("The worker never published its queue.");
            }

            // Each record reads Windows' own answer next to the window's, so a flag that lies about the screen is caught rather than trusted.
            void Record()
            {
                lock (states)
                {
                    states.Add((Functions.IsWindowVisible(window.Handle), window.IsVisible));
                }
            }

            var steps = new Action[]
            {
                window.Hide,
                Record,
                window.Show,
                Record,
                window.Hide,
                Record,
                window.Show,
                Record,
            };
            foreach (var step in steps)
            {
                if (!queue.TryPost(step))
                {
                    throw new InvalidOperationException(
                        "The running loop refused a visibility step, so the toggling could not be tested."
                    );
                }
            }

            WaitFor(
                () =>
                {
                    lock (states)
                    {
                        return states.Count == 4;
                    }
                },
                TimeSpan.FromSeconds(30),
                "all four visibility reads to arrive"
            );

            lock (states)
            {
                if (
                    !states.SequenceEqual([
                        (false, false),
                        (true, true),
                        (false, false),
                        (true, true),
                    ])
                )
                {
                    throw new InvalidOperationException(
                        $"Every Show() and Hide() after auto-show has to reach the screen; got {string.Join(" ", states.Select(s => $"({s.Window},{s.Browser})"))}."
                    );
                }
            }

            // The browser has to follow the last call too, and only this apartment may ask it.
            var browserVisible = false;
            using var read = new ManualResetEventSlim(false);
            if (
                !queue.TryPost(() =>
                {
                    browserVisible = window.View.Controller?.IsVisible ?? false;
                    read.Set();
                })
            )
            {
                throw new InvalidOperationException(
                    "The running loop refused the browser read, so it could not be tested."
                );
            }

            if (!read.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new InvalidOperationException("The running loop never ran the browser read.");
            }

            if (!browserVisible)
            {
                throw new InvalidOperationException(
                    "The window is shown but its browser is not, so a page left hidden would come up blank."
                );
            }
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// "Start minimized" has to survive auto-show. <see cref="Win32Window.Minimize"/> is not a hide — Windows puts the window on screen, just
    /// iconified — so showing it again would restore it and hand the user an ordinary window they never asked for. The page still has to come up:
    /// an application that opens in the tray expects a working window the moment its icon is clicked.
    /// </summary>
    private static void MinimizedBeforeRunStaysMinimized(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;

        var worker = new Thread(() =>
        {
            try
            {
                window = new BlazorWebViewWindow(
                    "Win32BlazorWebViewAot.LifetimeTests minimized at run"
                );
                Configure(window.View, services, delay);

                // The application's opening move: start in the tray.
                window.Minimize();
                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            Pump.For(TimeSpan.FromSeconds(3));

            if (window is null)
            {
                throw new InvalidOperationException("The worker never created its window.");
            }

            if (!Functions.IsIconic(window.Handle))
            {
                throw new InvalidOperationException(
                    "Run() restored a window the application minimized before running it."
                );
            }

            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "a minimized window's page to start"
            );
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Scenario 90: the browser is held back until its page has painted. The window itself appears as it always does, so what is measured is
    /// the state of the gate at two moments — once nothing has been drawn yet (the initialized event, where the controller exists but no frame
    /// does) and once the page has rendered. The application's flag stays <see langword="true"/> throughout: the gate is not an override of it.
    /// What holds the pixels back is the browser's visual staying out of the composition tree, which is what <c>IsPaintGated</c> reports; the
    /// controller is deliberately told to render the whole time. That third reading pins the trap this design had to avoid: a controller with
    /// IsVisible false produces no frames at all, so its page could never report that it had painted and only the timeout would ever open the
    /// gate. Whether pixels actually reach the screen is the frame guard's job (plan_white_screen.md Task 4), not this scenario's.
    /// </summary>
    private static void StartingViewWaitsForFirstPaint(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;
        (bool App, bool Browser, bool Gated)? unpainted = null;
        (bool App, bool Browser, bool Gated)? painted = null;

        var worker = new Thread(() =>
        {
            try
            {
                window = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests paint gate");
                Configure(window.View, services, delay);

                // No timeout: the only thing allowed to open this gate is the page's own signal, so a green run proves the signal path works
                // rather than proving a timer fired first. Scenario 91 covers the timer.
                window.View.FirstPaintTimeoutMs = 0;

                // The controller exists here and no frame has been produced yet: this is the moment the gate must be holding.
                window.View.BlazorWebViewInitialized += (_, _) =>
                    unpainted = ReadGateState(window.View);

                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            Pump.For(TimeSpan.FromSeconds(3));

            if (queue is null)
            {
                throw new InvalidOperationException("The worker never published its queue.");
            }

            WaitFor(
                () => unpainted is not null,
                TimeSpan.FromSeconds(60),
                "the gate state during start-up to be recorded"
            );

            // The page has to come up even though nothing was shown yet: the gate hides pixels, it does not stop start-up.
            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "a gated view's page to render"
            );

            if (!queue.TryPost(() => painted = ReadGateState(window!.View)))
            {
                throw new InvalidOperationException(
                    "The loop's queue refused the read, so it could not be tested."
                );
            }

            WaitFor(
                () => painted is not null,
                TimeSpan.FromSeconds(30),
                "the gate state after painting to be recorded"
            );

            // Held by the gate, and rendering: without that combination the gate could never open on its own.
            if (unpainted != (true, true, true))
            {
                throw new InvalidOperationException(
                    $"An unpainted browser should be gated while still rendering, with the app's own flag untouched, "
                        + $"got {FormatGate(unpainted)}."
                );
            }

            if (painted != (true, true, false))
            {
                throw new InvalidOperationException(
                    $"A painted browser should be visible with its gate open, got {FormatGate(painted)}."
                );
            }
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Scenario 91: a start-up that can never paint still stops hiding itself. Every navigation is cancelled, so no document reaches the
    /// browser and the page's own paint signal can never arrive; only the timeout can end the gate. Without it the window would keep showing
    /// an empty surface for as long as the application left it open.
    /// </summary>
    private static void UnpaintedStartupReleasesOnTimeout(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;
        bool? heldDuringStartUp = null;
        (bool Gated, bool Browser)? state = null;

        var worker = new Thread(() =>
        {
            try
            {
                window = new BlazorWebViewWindow(
                    "Win32BlazorWebViewAot.LifetimeTests paint timeout"
                );
                Configure(window.View, services, delay);

                // Short enough that the scenario does not wait on a default of seconds, long enough that no real first frame can beat it.
                window.View.FirstPaintTimeoutMs = 750;

                // Nothing is ever served to the browser: no document means no frame and therefore no paint signal.
                window.View.UrlLoading += (_, e) => e.UrlLoadingStrategy = UrlLoadingStrategy.Hide;
                window.View.BlazorWebViewInitialized += (_, _) =>
                    heldDuringStartUp = window.View.IsPaintGated;

                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            Pump.For(TimeSpan.FromSeconds(3));

            if (queue is null)
            {
                throw new InvalidOperationException("The worker never published its queue.");
            }

            WaitFor(
                () => heldDuringStartUp is not null,
                TimeSpan.FromSeconds(60),
                "the browser to be created with nothing to paint"
            );

            if (heldDuringStartUp != true)
            {
                throw new InvalidOperationException(
                    "A browser with no document should start behind the gate."
                );
            }

            // Read on the owning thread until the timeout has had its chance: 40 rounds of half a second is far past 750 ms.
            var released = false;
            for (var attempt = 0; attempt < 40 && !released; attempt++)
            {
                state = null;

                if (
                    !queue.TryPost(() =>
                        state = (
                            window!.View.IsPaintGated,
                            window.View.Controller?.IsVisible ?? false
                        )
                    )
                )
                {
                    throw new InvalidOperationException(
                        "The loop's queue refused the read, so it could not be tested."
                    );
                }

                WaitFor(
                    () => state is not null,
                    TimeSpan.FromSeconds(10),
                    "the gate state to be recorded"
                );
                released = state == (false, true);

                if (!released)
                {
                    Thread.Sleep(500);
                }
            }

            if (!released)
            {
                throw new InvalidOperationException(
                    $"A start-up that can never paint must be released by the timeout; last state was gated {state?.Gated}, "
                        + $"browser visible {state?.Browser}."
                );
            }
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Scenario 92: the gate opens, and a view the application hid stays hidden. Both owners write to one browser, so an open gate must not
    /// become a way of showing something the application asked to keep off screen — and setting the application's flag back has to bring the
    /// page up, because by then it is painted.
    /// </summary>
    private static void AppKeepsViewHiddenAfterPaintGate(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;
        (bool App, bool Browser, bool Gated)? hidden = null;
        (bool App, bool Browser, bool Gated)? shown = null;

        var worker = new Thread(() =>
        {
            try
            {
                window = new BlazorWebViewWindow(
                    "Win32BlazorWebViewAot.LifetimeTests gate yields to app"
                );
                Configure(window.View, services, delay);

                // The application's own decision, taken before start-up: the gate must not undo it later.
                window.View.IsVisible = false;

                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            Pump.For(TimeSpan.FromSeconds(3));

            if (queue is null)
            {
                throw new InvalidOperationException("The worker never published its queue.");
            }

            // The page renders while hidden, which is also the moment the gate opens.
            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "a hidden gated view's page to render"
            );

            if (!queue.TryPost(() => hidden = ReadGateState(window!.View)))
            {
                throw new InvalidOperationException(
                    "The loop's queue refused the read, so it could not be tested."
                );
            }

            WaitFor(
                () => hidden is not null,
                TimeSpan.FromSeconds(30),
                "the hidden state to be recorded"
            );

            if (hidden != (false, false, false))
            {
                throw new InvalidOperationException(
                    $"An open gate must leave an app-hidden view hidden, got {FormatGate(hidden)}."
                );
            }

            if (!queue.TryPost(() => window!.View.IsVisible = true))
            {
                throw new InvalidOperationException(
                    "The loop's queue refused the show, so it could not be tested."
                );
            }

            if (!queue.TryPost(() => shown = ReadGateState(window!.View)))
            {
                throw new InvalidOperationException(
                    "The loop's queue refused the second read, so it could not be tested."
                );
            }

            WaitFor(
                () => shown is not null,
                TimeSpan.FromSeconds(30),
                "the shown state to be recorded"
            );

            if (shown != (true, true, false))
            {
                throw new InvalidOperationException(
                    $"A view shown by the application should display its page, got {FormatGate(shown)}."
                );
            }
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Scenario 93: the window is already on screen while its page still has nothing to draw, and the color covering it is one
    /// the application named. A frame capture proves what a person sees; this keeps that promise where a capture cannot run
    /// (plan_white_screen.md Task 4). Two readings of the window are new — scenarios 90 to 92 asked only about the
    /// view and its browser, so a window that never appeared would have passed them. The first reading happens at
    /// <see cref="BlazorWebView.BlazorWebViewInitialized"/>, when the controller exists and no frame does. What fills
    /// the client area then is the backdrop, not a page. There is deliberately no timeout, so only the page's own paint
    /// signal opens it.
    /// </summary>
    private static void EarlyWindowCarriesItsBackdrop(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        var backdrop = new WebViewColor(13, 21, 36);
        var lateBackdrop = new WebViewColor(200, 0, 120);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;
        (bool Window, bool Gated)? unpainted = null;
        (WebViewColor? Color, bool Gated)? painted = null;
        WebViewColor? lateColor = null;

        var worker = new Thread(() =>
        {
            try
            {
                // The color is named before the window first appears, which is how a sample sets it.
                window = new BlazorWebViewWindow(
                    "Win32BlazorWebViewAot.LifetimeTests early backdrop"
                )
                {
                    BackgroundColor = backdrop,
                };
                Configure(window.View, services, delay);

                // No timeout: a green run then proves the page's signal opened the gate, not a timer.
                window.View.FirstPaintTimeoutMs = 0;

                // Nothing has been drawn here. The window should be up; its browser should still be held back.
                window.View.BlazorWebViewInitialized += (_, _) =>
                    unpainted = (
                        Functions.IsWindowVisible(window.Handle),
                        window.View.IsPaintGated
                    );

                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            Pump.For(TimeSpan.FromSeconds(3));

            if (queue is null)
            {
                throw new InvalidOperationException("The worker never published its queue.");
            }

            WaitFor(
                () => unpainted is not null,
                TimeSpan.FromSeconds(60),
                "the window state during start-up to be recorded"
            );

            // An early window and a held-back browser together are what keeps the gap covered instead of empty.
            if (unpainted != (true, true))
            {
                throw new InvalidOperationException(
                    $"An unpainted start-up should show its window with its browser still gated, got window "
                        + $"{unpainted?.Window} and gated {unpainted?.Gated}."
                );
            }

            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "the page of an early window to render"
            );

            if (
                !queue.TryPost(() =>
                    painted = (window!.View.BackgroundColor, window.View.IsPaintGated)
                )
            )
            {
                throw new InvalidOperationException(
                    "The loop's queue refused the read, so it could not be tested."
                );
            }

            WaitFor(
                () => painted is not null,
                TimeSpan.FromSeconds(30),
                "the painted state to be recorded"
            );

            if (painted?.Color != backdrop)
            {
                throw new InvalidOperationException(
                    $"The window's background color should reach the view, got {painted?.Color}."
                );
            }

            if (painted?.Gated != false)
            {
                throw new InvalidOperationException(
                    "A rendered page should open the gate its window started behind."
                );
            }

            // Changing the color after start-up is allowed: it repaints what was named before the window appeared.
            if (
                !queue.TryPost(() => window!.BackgroundColor = lateBackdrop)
                || !queue.TryPost(() => lateColor = window!.View.BackgroundColor)
            )
            {
                throw new InvalidOperationException(
                    "The loop's queue refused the second color, so it could not be tested."
                );
            }

            WaitFor(
                () => lateColor is not null,
                TimeSpan.FromSeconds(30),
                "the later color to be recorded"
            );

            if (lateColor != lateBackdrop)
            {
                throw new InvalidOperationException(
                    $"A background color set after start-up should apply, got {lateColor}."
                );
            }
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Scenario 94: a subclass decides the show step and hears every visibility change. <see cref="Win32Window.Run"/> asks
    /// <see cref="Win32Window.ShowWindowAtRun"/> whether to put its window on screen, so a subclass can hold it back without
    /// an application
    /// calling <see cref="Win32Window.Hide"/> ; <see cref="Win32Window.OnVisibilityChanged"/> then reports both directions,
    /// because a subclass that
    /// waits for something has to stop waiting when the application shows or hides the window itself. A flag on a view-hosting
    /// window is built on
    /// these two hooks.
    /// </summary>
    private static void SubclassDecidesTheShowStep(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        VisibilityProbeWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;

        var worker = new Thread(() =>
        {
            try
            {
                window = new VisibilityProbeWindow(
                    "Win32BlazorWebViewAot.LifetimeTests visibility hooks"
                );

                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            Pump.For(TimeSpan.FromSeconds(3));

            if (window is null)
            {
                throw new InvalidOperationException("The worker never created its window.");
            }

            // Run() asked once, and obeyed the answer: a subclass that refuses the show step keeps the window off screen on its own.
            if (window.ShowAtRunCalls != 1)
            {
                throw new InvalidOperationException(
                    $"Run() should consult ShowWindowAtRun() exactly once, got {window.ShowAtRunCalls}."
                );
            }

            if (Functions.IsWindowVisible(window.Handle))
            {
                throw new InvalidOperationException(
                    "A window whose subclass refused the show step should stay off screen."
                );
            }

            // Showing reports itself through the hook, and Windows agrees that the window is on screen.
            if (queue is null || !queue.TryPost(window.Show))
            {
                throw new InvalidOperationException(
                    "The loop's queue refused the show, so it could not be tested."
                );
            }

            WaitFor(
                () => window.Visibility.Contains("shown", StringComparison.Ordinal),
                TimeSpan.FromSeconds(30),
                "the hook to record a show"
            );

            if (!Functions.IsWindowVisible(window.Handle))
            {
                throw new InvalidOperationException("Show() should put the window on screen.");
            }

            // Hiding reports itself too: a hook that only fires when showing would leave a waiting subclass waiting.
            if (!queue.TryPost(window.Hide))
            {
                throw new InvalidOperationException(
                    "The loop's queue refused the hide, so it could not be tested."
                );
            }

            WaitFor(
                () => window.Visibility.Contains("hidden", StringComparison.Ordinal),
                TimeSpan.FromSeconds(30),
                "the hook to record a hide"
            );

            if (Functions.IsWindowVisible(window.Handle))
            {
                throw new InvalidOperationException("Hide() should take the window off screen.");
            }

            // One Run(), one show step, and both visibility calls in the order they happened.
            if (window.ShowAtRunCalls != 1 || window.Visibility != "shown,hidden")
            {
                throw new InvalidOperationException(
                    $"The show step should be consulted once and the hook should report both changes in order, got "
                        + $"{window.ShowAtRunCalls} consults and {window.Visibility}."
                );
            }
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Scenario 95: a page that finishes loading while its window is off screen still reports that load. The browser stops
    /// producing frames
    /// for windows nobody draws, so a signal built on painting could never arrive here — the document's own lifecycle events
    /// can, and that is
    /// what lets a window be held back until its page is there. The reading is taken inside the handler: it has to show that
    /// the report
    /// arrived while Windows still said the window was hidden.
    /// </summary>
    private static void HiddenPageReportsItsLoadFinished(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;
        (bool IsSuccess, bool WasVisible)? finished = null;

        var worker = new Thread(() =>
        {
            try
            {
                window = new BlazorWebViewWindow(
                    "Win32BlazorWebViewAot.LifetimeTests load signal while hidden"
                );
                Configure(window.View, services, delay);

                // Wired before the window is held back: what is being proven is delivery to a window that is off screen.
                window.View.NavigationFinished += isSuccess =>
                    finished = (isSuccess, Functions.IsWindowVisible(window.Handle));

                // Nothing shows this window, so only the page's own report can end the wait.
                window.Hide();

                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            Pump.For(TimeSpan.FromSeconds(3));

            if (queue is null)
            {
                throw new InvalidOperationException("The worker never published its queue.");
            }

            WaitFor(
                () => finished is not null,
                TimeSpan.FromSeconds(60),
                "the page of a hidden window to report its load"
            );

            // A successful load, reported while the window was still off screen: the signal does not depend on drawn frames.
            if (finished != (true, false))
            {
                throw new InvalidOperationException(
                    $"A hidden page should report a successful load while Windows still reports it hidden, got success "
                        + $"{finished?.IsSuccess} with visible {finished?.WasVisible}."
                );
            }

            // The page really did come up: a document that failed fast would satisfy the reading above without proving delivery.
            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "the hidden page to render its component"
            );
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Scenario 96: <see cref="BlazorWebViewWindow.HideUntilReady"/> keeps a window off screen until its page has loaded. The timeout is set far
    /// beyond what a load needs, so only the document's own report can bring the window on screen here. Both readings come from Windows: one taken
    /// inside the load report, which proves the window was still away when the page finished, and one afterwards, which proves the report moved it.
    /// </summary>
    private static void HiddenWindowAppearsWhenPageLoads(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;
        bool? visibleAtLoad = null;

        var worker = new Thread(() =>
        {
            try
            {
                window = new BlazorWebViewWindow(
                    "Win32BlazorWebViewAot.LifetimeTests hide until ready"
                )
                {
                    HideUntilReady = true,

                    // Far longer than a load takes, so the navigation always wins here. Scenario 97 covers the timer.
                    ReadyTimeoutMs = 60_000,
                };
                Configure(window.View, services, delay);

                // Read on the window's own thread at the moment the page reports itself: what is being proven is that the hold is still on.
                window.View.NavigationFinished += _ =>
                    visibleAtLoad = Functions.IsWindowVisible(window.Handle);

                // The application also asked for a hidden start, which is how a page is normally brought up out of sight.
                window.Hide();

                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            WaitFor(
                () => visibleAtLoad is not null,
                TimeSpan.FromSeconds(60),
                "the page of a waiting window to report its load"
            );

            if (visibleAtLoad != false)
            {
                throw new InvalidOperationException(
                    $"A window that waits for its page should still be off screen when that page finishes, got visible {visibleAtLoad}."
                );
            }

            if (queue is null)
            {
                throw new InvalidOperationException("The worker never published its queue.");
            }

            // The report is what moves the window: nothing else was asked to show it.
            WaitFor(
                () => Functions.IsWindowVisible(window!.Handle),
                TimeSpan.FromSeconds(30),
                "the finished page to reveal its window"
            );
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Scenario 97: a wait with no page to load is ended by the timer. The view is never started, so nothing can ever report a navigation; the
    /// window's own timeout is the only thing left that can bring it on screen. A window that waits forever is the failure this path prevents.
    /// </summary>
    private static void UnloadedWaitIsEndedByTimer(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;
        var reports = new List<bool>();

        var worker = new Thread(() =>
        {
            try
            {
                // ReadyTimeoutMs keeps its default: five seconds, long enough to read the hidden state and short enough to wait out.
                window = new BlazorWebViewWindow(
                    "Win32BlazorWebViewAot.LifetimeTests ready timeout"
                )
                {
                    HideUntilReady = true,

                    // No start means no browser and no navigation, so no load report can ever arrive.
                    AutoStartWebView = false,
                };
                Configure(window.View, services, delay);
                window.View.NavigationFinished += isSuccess =>
                {
                    lock (reports)
                    {
                        reports.Add(isSuccess);
                    }
                };

                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            // The handle exists from construction, so the held-back state is readable before the timeout has any chance to run.
            if (window is null || Functions.IsWindowVisible(window.Handle))
            {
                throw new InvalidOperationException(
                    "A window waiting for a page it will never load appeared anyway."
                );
            }

            WaitFor(
                () => Functions.IsWindowVisible(window!.Handle),
                TimeSpan.FromSeconds(30),
                "the ready timeout to reveal the window"
            );

            lock (reports)
            {
                if (reports.Count > 0)
                {
                    throw new InvalidOperationException(
                        $"A view that was never started reported {reports.Count} navigation(s)."
                    );
                }
            }
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Scenario 98: a show by hand ends the wait, and a later hide stays hidden. The window comes on screen because the application asked, then goes
    /// away because the application asked again. A load that finishes after that must not contradict the last call — visibility belongs to the
    /// application once it has taken it.
    /// </summary>
    private static void ApplicationShowEndsTheWait(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);
        using var loadReported = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;

        var worker = new Thread(() =>
        {
            try
            {
                window = new BlazorWebViewWindow(
                    "Win32BlazorWebViewAot.LifetimeTests show ends the wait"
                )
                {
                    HideUntilReady = true,

                    // The timer must not be the answer here; only the application's own calls are under test.
                    ReadyTimeoutMs = 60_000,
                };
                Configure(window.View, services, delay);
                window.View.NavigationFinished += _ => loadReported.Set();

                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            if (window is null)
            {
                throw new InvalidOperationException("The worker never created its window.");
            }

            if (queue is null)
            {
                throw new InvalidOperationException("The worker never published its queue.");
            }

            // Taken before the show, which is posted at once so that it lands ahead of the page: a window already revealed by its own load
            // would leave nothing for the application to take over. A report seen first means the page was simply quicker.
            if (Functions.IsWindowVisible(window.Handle) && !loadReported.IsSet)
            {
                throw new InvalidOperationException(
                    "The window appeared on its own while it was still waiting."
                );
            }

            _ = queue.TryPost(window.Show);
            WaitFor(
                () => Functions.IsWindowVisible(window.Handle),
                TimeSpan.FromSeconds(30),
                "the application's Show to reach Windows"
            );

            // Let the load finish while the window is on screen: that report is what must not move visibility again.
            if (!loadReported.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    "The page never reported its load, so a late report had nothing to contradict."
                );
            }

            _ = queue.TryPost(window.Hide);
            Pump.For(TimeSpan.FromSeconds(3));

            if (Functions.IsWindowVisible(window.Handle))
            {
                throw new InvalidOperationException(
                    "The application hid the window and it came back."
                );
            }

            // A second look after everything has settled: a reveal that was still queued would land by now.
            Pump.For(TimeSpan.FromSeconds(5));

            if (Functions.IsWindowVisible(window.Handle))
            {
                throw new InvalidOperationException(
                    "A finished load re-showed a window the application had hidden."
                );
            }
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Scenario 99: a view whose start fails still reveals its window. The host page does not exist, so the failure lands before a browser is built
    /// and no navigation can ever report anything. A window that stayed away would hide the very error state an application needs to show.
    /// </summary>
    private static void FailedStartStillRevealsWindow(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;
        bool? visibleAtFailure = null;

        var worker = new Thread(() =>
        {
            try
            {
                window = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests failed start")
                {
                    HideUntilReady = true,

                    // Only the failed start can end this wait.
                    ReadyTimeoutMs = 60_000,
                };
                Configure(window.View, services, delay);

                window.View.StartFailed += () =>
                    visibleAtFailure = Functions.IsWindowVisible(window.Handle);

                // Set after Configure, which points every view at a page that is really there.
                window.HostPage = @"wwwroot\this-page-does-not-exist.html";

                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            WaitFor(
                () => Functions.IsWindowVisible(window!.Handle),
                TimeSpan.FromSeconds(60),
                "a failed start to reveal its window"
            );

            if (visibleAtFailure != false)
            {
                throw new InvalidOperationException(
                    $"The report of a failed start should arrive while the window is still off screen, got visible {visibleAtFailure}."
                );
            }
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        // The missing host page is reported to the view like any other start failure, and this scenario wants exactly that one.
        AcknowledgeExpectedReports(@"this-page-does-not-exist");

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// Scenario 100: a navigation that fails still reveals its window. The page the application would load is cancelled, so the only navigation that
    /// can finish is one this scenario starts to an address no name server will resolve. Success is not part of the signal — a page that failed is
    /// still better than no window at all.
    /// </summary>
    private static void FailedNavigationStillRevealsWindow(IServiceProvider services, int delay)
    {
        using var ready = new ManualResetEventSlim(false);
        using var settled = new ManualResetEventSlim(false);
        using var browserReady = new ManualResetEventSlim(false);

        BlazorWebViewWindow? window = null;
        Win32MessageQueue? queue = null;
        Action? close = null;
        Exception? threadError = null;
        bool? visibleAtFailure = null;
        var reports = new List<bool>();

        var worker = new Thread(() =>
        {
            try
            {
                window = new BlazorWebViewWindow(
                    "Win32BlazorWebViewAot.LifetimeTests failed navigation"
                )
                {
                    HideUntilReady = true,

                    // Only the failing navigation can end this wait.
                    ReadyTimeoutMs = 60_000,
                };
                Configure(window.View, services, delay);

                // Two decisions here. The application's own page is held back, so no successful load can be what reveals the window. Everything
                // else — which is only the address posted below — stays inside the WebView: an outside origin is handed to the operating system's
                // browser by default, and that would open a browser window instead of failing here.
                window.View.UrlLoading += (_, e) =>
                {
                    e.UrlLoadingStrategy = e.Url.AbsoluteUri.Contains(
                        "index.html",
                        StringComparison.Ordinal
                    )
                        ? UrlLoadingStrategy.Hide
                        : UrlLoadingStrategy.OpenInWebView;
                };

                window.View.NavigationFinished += isSuccess =>
                {
                    lock (reports)
                    {
                        reports.Add(isSuccess);
                    }

                    visibleAtFailure ??= Functions.IsWindowVisible(window.Handle);
                };
                window.View.BlazorWebViewInitialized += (_, _) => browserReady.Set();

                queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                close = window.Close;
                ready.Set();

                _ = window.Run();
            }
            catch (Exception exception)
            {
                threadError = exception;
            }

            settled.Set();
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.IsBackground = true;
        worker.Start();

        try
        {
            if (!ready.Wait(TimeSpan.FromSeconds(60)))
            {
                throw new InvalidOperationException(
                    $"The worker never reached Run(): {threadError?.Message ?? "no exception"}."
                );
            }

            if (!browserReady.Wait(TimeSpan.FromSeconds(90)))
            {
                throw new InvalidOperationException(
                    "The browser was never initialized, so nothing could be navigated."
                );
            }

            if (queue is null)
            {
                throw new InvalidOperationException("The worker never published its queue.");
            }

            // A reserved top-level domain fails at name resolution, which needs no network and no server of its own.
            _ = queue.TryPost(() =>
                _ = window!.View.WebView?.Navigate(
                    "https://this-host-does-not-exist.invalid/",
                    throwOnError: false
                )
            );

            WaitFor(
                () => Functions.IsWindowVisible(window!.Handle),
                TimeSpan.FromSeconds(60),
                "a failed navigation to reveal its window"
            );

            if (visibleAtFailure != false)
            {
                throw new InvalidOperationException(
                    $"A failing navigation should report while the window is still off screen, got visible {visibleAtFailure}."
                );
            }

            lock (reports)
            {
                if (reports.Any(static ok => ok))
                {
                    throw new InvalidOperationException(
                        "A successful load reported, so the reveal proves nothing about a failed one."
                    );
                }
            }
        }
        finally
        {
            if (queue is not null && close is not null)
            {
                _ = queue.TryPost(close);
            }
        }

        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException("The worker never finished its message loop.");
        }

        if (threadError is not null)
        {
            throw new InvalidOperationException($"The worker thread failed: {threadError}");
        }
    }

    /// <summary>
    /// A window that refuses the show step and records what it was asked. The two readings are published under a lock because
    /// the harness reads
    /// them from its own thread while the window's thread writes them.
    /// </summary>
    private sealed class VisibilityProbeWindow(string title) : Win32Window(title)
    {
        private readonly object _gate = new();

        private int _showAtRunCalls;

        private readonly List<string> _visibility = [];

        /// <summary>The answer this subclass gives: do not show me when the loop starts.</summary>
        protected override bool ShowWindowAtRun()
        {
            lock (_gate)
            {
                _showAtRunCalls++;
            }

            return false;
        }

        protected override void OnVisibilityChanged(bool isVisible)
        {
            base.OnVisibilityChanged(isVisible);

            lock (_gate)
            {
                _visibility.Add(isVisible ? "shown" : "hidden");
            }
        }

        /// <summary>How many times <see cref="Win32Window.Run"/> asked this window whether to show.</summary>
        public int ShowAtRunCalls
        {
            get
            {
                lock (_gate)
                {
                    return _showAtRunCalls;
                }
            }
        }

        /// <summary>The visibility changes, in the order they happened — <c>"shown,hidden"</c>.</summary>
        public string Visibility
        {
            get
            {
                lock (_gate)
                {
                    return string.Join(',', _visibility);
                }
            }
        }
    }

    /// <summary>Reads the three answers that describe the paint gate. Always called on the window's own thread: the controller belongs to
    /// that apartment, so a read from the harness thread would be unsupported rather than proof.</summary>
    private static (bool App, bool Browser, bool Gated) ReadGateState(BlazorWebView view) =>
        (view.IsVisible, view.Controller?.IsVisible ?? false, view.IsPaintGated);

    private static string FormatGate((bool App, bool Browser, bool Gated)? state) =>
        state is null
            ? "nothing recorded"
            : $"app {state.Value.App}, browser {state.Value.Browser}, gated {state.Value.Gated}";
}
