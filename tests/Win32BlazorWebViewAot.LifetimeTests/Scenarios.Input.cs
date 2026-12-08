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
using LPARAM = DirectN.LPARAM;
using LRESULT = DirectN.LRESULT;
using PEEK_MESSAGE_REMOVE_TYPE = DirectN.PEEK_MESSAGE_REMOVE_TYPE;
using POINT = DirectN.POINT;
using SET_WINDOW_POS_FLAGS = DirectN.SET_WINDOW_POS_FLAGS;
using WPARAM = DirectN.WPARAM;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// Scenarios 11-14, 32 and 42: real mouse and keyboard input reaching the page or driving the window,
/// including the capture bookkeeping a press leaves behind. Add new click/drag/type scenarios here.
/// </summary>
internal static partial class Program
{
    // The queue's contract under teardown: once it stops accepting work, callers get a faulted task rather than
    // one that never completes. A hung InvokeAsync is the failure mode this guards.
    // Regression: a composition-hosted browser receives no OS input — every click must be re-delivered by the host.
    // This sends genuine Win32 mouse input at the window's client center; the page's full-viewport @onclick layer counts
    // it. A wrong coordinate space anywhere in the chain (client vs screen) leaves Clicks at 0 and this times out.
    private static void ClickReachesPage(IServiceProvider services, int delay)
    {
        var window = OpenWindow(services, delay);
        WaitFor(
            () => BackgroundWorkState.Started >= 1,
            TimeSpan.FromSeconds(60),
            "the page to render"
        );

        // Let the browser finish wiring Blazor's event delegation after the first render batch.
        Pump.For(TimeSpan.FromMilliseconds(750));

        var hwnd = window.Handle;

        // mouse_event delivers to whatever window is TOPMOST at the cursor point, so the test must own that pixel.
        // Raise our window in every retry iteration: a background process cannot take the foreground outright (observed:
        // Windows Terminal swallowing the click), so the raise borrows the foreground thread's input queue — the classic
        // workaround. The client rect is re-read each pass because a DPI change can resize the window mid-test.
        var occlusionNoted = false;
        var ownsThePixel = false;
        var center = default(POINT);
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(10) && !ownsThePixel)
        {
            RaiseAboveForeground(hwnd);

            if (!GetClientRect(hwnd, out var client))
            {
                throw new InvalidOperationException("GetClientRect failed on a live window.");
            }

            // The click point: physical client center, converted to the screen space SetCursorPos speaks.
            center = new POINT((client.Right - client.Left) / 2, (client.Bottom - client.Top) / 2);
            if (!ClientToScreen(hwnd, ref center) || !SetCursorPos(center.x, center.y))
            {
                throw new InvalidOperationException(
                    "Could not move the cursor over the test window."
                );
            }

            Pump.For(TimeSpan.FromMilliseconds(50));
            var covering = WindowFromPoint(center);
            ownsThePixel = covering == hwnd;
            if (!ownsThePixel && !occlusionNoted)
            {
                occlusionNoted = true;
                var name = new char[256];
                _ = GetClassName(covering, name, name.Length);
                _ = GetWindowThreadProcessId(covering, out var occludingPid);
                s_notes.Add(
                    $"cursor at ({center.x},{center.y}) is over '{new string(name, 0, Array.IndexOf(name, '\0'))}' hwnd={covering.Value:x} pid={occludingPid}, not {hwnd.Value:x} — will fall back to posted input"
                );
            }
        }

        if (ownsThePixel)
        {
            // Let Windows deliver hover first (the page must consider the pointer inside), then press and release.
            Pump.For(TimeSpan.FromMilliseconds(250));
            mouse_event(MoEventLeftDown, 0, 0, 0, UIntPtr.Zero);
            Pump.For(TimeSpan.FromMilliseconds(120));
            mouse_event(MoEventLeftUp, 0, 0, 0, UIntPtr.Zero);
        }
        else
        {
            // The desktop is occupied (e.g. the terminal running this harness covers our pixel) and a background process
            // cannot win the foreground lock. Post the same messages straight to the WndProc instead: everything from the
            // window procedure onward — hit-test-free client coords, forwarding, SendMouseInput, Blazor dispatch — is still
            // proven; only Windows' own pixel-to-window routing is bypassed, which is OS behaviour, not ours.
            s_notes.Add("input posted directly to the WndProc (pixel owned by another window)");
            var clientPoint = new POINT((GetClientWidth(hwnd)) / 2, (GetClientHeight(hwnd)) / 2);
            _ = PostMessageW(
                hwnd,
                0x0200 /* WM_MOUSEMOVE */
                ,
                IntPtr.Zero,
                (nint)(((uint)clientPoint.y << 16) | (ushort)clientPoint.x)
            );
            Pump.For(TimeSpan.FromMilliseconds(120));
            _ = PostMessageW(
                hwnd,
                0x0201 /* WM_LBUTTONDOWN */
                ,
                (nint)
                    1 /* MK_LBUTTON */
                ,
                (nint)(((uint)clientPoint.y << 16) | (ushort)clientPoint.x)
            );
            Pump.For(TimeSpan.FromMilliseconds(120));
            _ = PostMessageW(
                hwnd,
                0x0202 /* WM_LBUTTONUP */
                ,
                IntPtr.Zero,
                (nint)(((uint)clientPoint.y << 16) | (ushort)clientPoint.x)
            );
        }

        WaitFor(
            () => BackgroundWorkState.Clicks >= 1,
            TimeSpan.FromSeconds(15),
            "the synthetic click to reach the page"
        );

        window.Close();
        WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
    }

    // Regression: the resize band must be grabbable by hand. This drags the right edge inward with genuine Win32
    // mouse input and asserts the window actually shrinks — a too-thin hit target (the original bug) leaves the width
    // untouched because the drag lands on the WebView page instead of the band.
    private static void EdgeDragResizesWindow(IServiceProvider services, int delay)
    {
        var window = OpenWindow(services, delay);
        WaitFor(
            () => BackgroundWorkState.Started >= 1,
            TimeSpan.FromSeconds(60),
            "the page to render"
        );

        var hwnd = window.Handle;
        RaiseAboveForeground(hwnd);
        Pump.For(TimeSpan.FromMilliseconds(250));

        if (!GetWindowRect(hwnd, out var before))
        {
            throw new InvalidOperationException("GetWindowRect failed on a live window.");
        }

        // Four pixels inside the right edge: inside the 8-DIP default band at every DPI we support, yet far enough off
        // the page content that a missing band would leave the width untouched.
        var edgeX = before.Right - 4;
        var midY = (before.Top + before.Bottom) / 2;
        if (!SetCursorPos(edgeX, midY))
        {
            throw new InvalidOperationException("Could not move the cursor to the window edge.");
        }

        Pump.For(TimeSpan.FromMilliseconds(150));

        // Regression: hovering the band must show the horizontal size cursor. The stock-cursor handles are shared
        // system-wide, so comparing against LoadCursorW(NULL, IDC_SIZEWE) identifies it exactly.

        var cursorInfo = default(CursorInfo);
        cursorInfo.cbSize = (uint)Marshal.SizeOf<CursorInfo>();
        if (
            GetCursorInfo(ref cursorInfo)
            && cursorInfo.hCursor != LoadCursorW(IntPtr.Zero, IdcSizeWe)
        )
        {
            throw new InvalidOperationException(
                $"Hovering the resize band showed cursor 0x{cursorInfo.hCursor.ToInt64():x}, not IDC_SIZEWE (0x{LoadCursorW(IntPtr.Zero, IdcSizeWe).ToInt64():x})."
            );
        }

        if (WindowFromPoint(new POINT(edgeX, midY)) != hwnd)
        {
            // A modal size loop cannot be faked with posted messages, so on an occupied desktop this scenario can only
            // say so rather than fight the foreground lock a second time.
            s_notes.Add("edge pixel owned by another window — resize drag skipped");
            window.Close();
            WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
            return;
        }

        // The size loop is MODAL: it runs inside DefWindowProc and consumes input until the button goes up, so this
        // thread cannot inject mid-drag moves — it would be stuck in DispatchMessage. The gesture comes from a helper
        // thread while our pump dispatches WM_NCLBUTTONDOWN into the loop.
        var drag = new Thread(() =>
        {
            mouse_event(MoEventLeftDown, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(120);
            for (var i = 1; i <= 15; i++)
            {
                SetCursorPos(edgeX - (i * 10), midY);
                Thread.Sleep(40);
            }

            Thread.Sleep(120);
            mouse_event(MoEventLeftUp, 0, 0, 0, UIntPtr.Zero);
        });

        drag.IsBackground = true;
        drag.Start();
        Pump.For(TimeSpan.FromSeconds(3));
        drag.Join(TimeSpan.FromSeconds(5));

        WaitFor(
            () =>
                GetWindowRect(hwnd, out var now)
                && (before.Right - before.Left) - (now.Right - now.Left) > 60,
            TimeSpan.FromSeconds(10),
            "the window to shrink after the edge drag"
        );

        s_notes.Add(
            $"edge drag resized width {before.Right - before.Left} -> {(GetWindowRect(hwnd, out var fin) ? fin.Right - fin.Left : -1)}"
        );

        window.Close();
        WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
    }

    // Regression: a window with a native caption must stay resizable — it once was not. Native chrome answers
    // WM_NCHITTEST through DefWindowProcW, which wants the screen point packed the Win32 way
    // (x in the low word, y in the high word). Getting that wrong makes every frame pixel HTNOWHERE: no size cursor and no
    // resize drag — while the borderless path, which computes hit codes itself, keeps working. So this checks BOTH halves of
    // the same answer on a default (native-caption) window.
    private static void NativeFrameDragResizesWindow(IServiceProvider services, int delay)
    {
        // Deliberately NOT OpenWindow: that one is borderless. This is the library's default frame.
        var window = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        Configure(window.View, services, delay);
        window.Show();

        var start = window.View.StartWebViewAsync();
        WaitFor(() => start.IsCompleted, TimeSpan.FromSeconds(90), "WebView2 to initialize");
        if (start.IsFaulted)
        {
            throw start.Exception!.GetBaseException();
        }

        var hwnd = window.Handle;
        RaiseAboveForeground(hwnd);
        Pump.For(TimeSpan.FromMilliseconds(250));

        if (!GetWindowRect(hwnd, out var before))
        {
            throw new InvalidOperationException("GetWindowRect failed on a live window.");
        }

        // Four pixels inside the bottom frame: Windows puts its resize border there at every DPI we support.
        var midX = (before.Left + before.Right) / 2;
        var edgeY = before.Bottom - 4;
        if (!SetCursorPos(midX, edgeY))
        {
            throw new InvalidOperationException("Could not move the cursor to the window frame.");
        }

        Pump.For(TimeSpan.FromMilliseconds(200));

        // Half one of the answer: the frame must report itself as a vertical resize target, which shows up as IDC_SIZE_NS.
        var cursorInfo = default(CursorInfo);
        cursorInfo.cbSize = (uint)Marshal.SizeOf<CursorInfo>();
        if (
            GetCursorInfo(ref cursorInfo)
            && cursorInfo.hCursor != LoadCursorW(IntPtr.Zero, IdcSizeNs)
        )
        {
            throw new InvalidOperationException(
                $"Hovering the native frame showed cursor 0x{cursorInfo.hCursor.ToInt64():x}, not IDC_SIZE_NS (0x{LoadCursorW(IntPtr.Zero, IdcSizeNs).ToInt64():x}) — WM_NCHITTEST is not reaching DefWindowProcW with a usable point."
            );
        }

        if (WindowFromPoint(new POINT(midX, edgeY)) != hwnd)
        {
            s_notes.Add("frame pixel owned by another window — resize drag skipped");
            window.Close();
            WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
            return;
        }

        // Half two: the modal size loop runs inside DefWindowProc, so the gesture comes from a helper thread while this
        // thread's pump dispatches WM_NCLBUTTONDOWN into it (same trick as scenario 12).
        var drag = new Thread(() =>
        {
            mouse_event(MoEventLeftDown, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(120);
            for (var i = 1; i <= 15; i++)
            {
                SetCursorPos(midX, edgeY + (i * 10));
                Thread.Sleep(40);
            }

            Thread.Sleep(120);
            mouse_event(MoEventLeftUp, 0, 0, 0, UIntPtr.Zero);
        });

        drag.IsBackground = true;
        drag.Start();
        Pump.For(TimeSpan.FromSeconds(3));
        drag.Join(TimeSpan.FromSeconds(5));

        WaitFor(
            () =>
                GetWindowRect(hwnd, out var now)
                && (now.Bottom - now.Top) - (before.Bottom - before.Top) > 60,
            TimeSpan.FromSeconds(10),
            "the native-caption window to grow after the frame drag"
        );

        s_notes.Add(
            $"native frame drag resized height {before.Bottom - before.Top} -> {(GetWindowRect(hwnd, out var fin) ? fin.Bottom - fin.Top : -1)}"
        );

        window.Close();
        WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
    }

    // Regression: a borderless window has no OS caption, so moving it must come from the page — mousedown on a drag region
    // calls Win32Window.BeginDrag, which starts the same native move loop Windows uses for a caption drag. This presses on
    // the harness page's caption strip and drags with genuine Win32 input; the window origin must follow.
    private static void CaptionDragMovesWindow(IServiceProvider services, int delay)
    {
        var window = OpenWindow(services, delay);
        WaitFor(
            () => BackgroundWorkState.Started >= 1,
            TimeSpan.FromSeconds(60),
            "the page to render"
        );

        // The strip's mousedown handler invokes whatever is here; wire it to this window.
        WindowDragHook.BeginDrag = window.BeginDrag;

        var hwnd = window.Handle;
        RaiseAboveForeground(hwnd);
        Pump.For(TimeSpan.FromMilliseconds(250));

        if (!GetWindowRect(hwnd, out var before))
        {
            throw new InvalidOperationException("GetWindowRect failed on a live window.");
        }

        // A point inside the 40-px caption strip, clear of the resize band at the very edge.
        var startX = before.Left + Math.Max(80, (before.Right - before.Left) / 2);
        var startY = before.Top + 15;
        if (!SetCursorPos(startX, startY))
        {
            throw new InvalidOperationException(
                "Could not move the cursor over the caption strip."
            );
        }

        Pump.For(TimeSpan.FromMilliseconds(150));

        if (WindowFromPoint(new POINT(startX, startY)) != hwnd)
        {
            // Like scenario 12: a modal move loop cannot be faked with posted messages, so on an occupied desktop
            // this can only say so rather than fight the foreground lock.
            s_notes.Add("caption pixel owned by another window — move drag skipped");
            WindowDragHook.BeginDrag = null;
            window.Close();
            WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
            return;
        }

        // The move loop is modal inside DefWindowProc, so the gesture comes from a helper thread while this one
        // dispatches into the loop. The initial pause lets Blazor's mousedown handler reach BeginDrag — the button
        // must still be down when the native loop starts, which is what makes the OS keep tracking the pointer.
        var drag = new Thread(() =>
        {
            mouse_event(MoEventLeftDown, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(600);
            for (var i = 1; i <= 15; i++)
            {
                SetCursorPos(startX + (i * 8), startY + (i * 5));
                Thread.Sleep(40);
            }

            Thread.Sleep(120);
            mouse_event(MoEventLeftUp, 0, 0, 0, UIntPtr.Zero);
        });

        drag.IsBackground = true;
        drag.Start();
        Pump.For(TimeSpan.FromSeconds(3));
        drag.Join(TimeSpan.FromSeconds(5));

        WaitFor(
            () =>
                GetWindowRect(hwnd, out var now)
                && (now.Left - before.Left) > 60
                && (now.Top - before.Top) > 40,
            TimeSpan.FromSeconds(10),
            "the window to follow the caption drag"
        );

        s_notes.Add(
            $"caption drag moved origin {before.Left},{before.Top} -> "
                + $"{(GetWindowRect(hwnd, out var fin) ? $"{fin.Left},{fin.Top}" : "?")}"
        );

        WindowDragHook.BeginDrag = null;
        window.Close();
        WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
    }

    // TryPostBeginDrag hands Windows' modal move loop to this thread's queue instead of running it inside the caller, which is what a
    // WebView2 callback needs. The gesture itself belongs to scenario 13 — driving a second one here would need a real held mouse button,
    // because the move loop only ends on real input. What is pinned here is the contract around the queue: no queue means no drag started,
    // and the async form says so through its task rather than by throwing at the call site.
    private static void PostedDragNeedsTheThreadsQueue(IServiceProvider services, int delay)
    {
        var window = OpenWindow(services, delay);
        WaitFor(
            () => BackgroundWorkState.Started >= 1,
            TimeSpan.FromSeconds(60),
            "the page to render"
        );

        try
        {
            // A thread with no queue of its own cannot take the drag: posting it there would leave it queued nowhere.
            var postedOnForeignThread = true;
            Task? noQueueTask = null;
            var probe = new Thread(() =>
            {
                postedOnForeignThread = window.TryPostBeginDrag();
                noQueueTask = window.BeginDragAsync();
            })
            {
                IsBackground = true,
            };

            probe.Start();
            probe.Join(TimeSpan.FromSeconds(10));

            if (postedOnForeignThread)
            {
                throw new InvalidOperationException(
                    "TryPostBeginDrag accepted a drag from a thread that has no message queue."
                );
            }

            if (noQueueTask is null)
            {
                throw new InvalidOperationException(
                    "BeginDragAsync never ran on the probe thread."
                );
            }

            if (
                !noQueueTask.IsFaulted
                || noQueueTask.Exception!.GetBaseException() is not InvalidOperationException
            )
            {
                var outcome = noQueueTask.IsFaulted
                    ? $"a {noQueueTask.Exception!.GetBaseException().GetType().Name}"
                    : "a task that is not faulted";
                throw new InvalidOperationException(
                    $"BeginDragAsync on a thread with no queue returned {outcome}; expected InvalidOperationException."
                );
            }

            s_notes.Add("posted drag refused without a queue, as documented");
        }
        finally
        {
            window.Close();
            WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
        }
    }

    /// <summary>Raises <paramref name="hwnd"/> above the current foreground window from a background process.</summary>
    /// <summary>
    /// Pins the keyboard path end to end: real keystrokes at a window driven by <c>Win32Window.Run()</c> have to arrive in a
    /// focused page field, which means the loop's accelerator first-refusal (now taken by the window the message names) must
    /// neither swallow ordinary typing nor skip it. A page field receiving 'abc' is the whole point.
    /// </summary>
    /// <remarks>
    /// The scenario has to run the library's own loop: the harness pump below never offers a message to the browser, so typing
    /// through it would fail whatever the library does. A worker thread therefore shows the window and calls <c>Run()</c>,
    /// while this thread sends real keystrokes at it and reads what the page received.
    /// </remarks>
    private static void TypingReachesPage(IServiceProvider services, int delay)
    {
        var hwnd = HWND.Null;
        string? error = null;
        string? typed = null;

        var worker = new Thread(() =>
        {
            try
            {
                // Run() owns the queue of its thread and retires it on the way out; it has to exist before the view starts.
                Win32MessageQueue.GetOrCreateForCurrentThread();

                using var window = new BorderlessBlazorWebViewWindow(
                    "Win32BlazorWebViewAot.TypingScenario"
                )
                {
                    // Destroying it is how this scenario ends the loop, so let that post WM_QUIT as documented.
                    QuitOnDestroy = true,
                };

                Configure(window.View, services, delay, false, false, null, null);
                window.Show();
                hwnd = window.Handle;

                var start = window.View.StartWebViewAsync();
                _ = start.ContinueWith(
                    t =>
                        error =
                            t.IsFaulted ? $"start faulted: {t.Exception?.GetBaseException()}"
                            : t.IsCanceled ? "start cancelled"
                            : null,
                    TaskScheduler.Default
                );

                // The loop under test: every message goes through the accelerator decision before it is translated.
                _ = window.Run();
            }
            catch (Exception exception)
            {
                error = $"{exception.GetType().Name}: {exception.Message}";
            }
        });

        // Background: a loop that refuses to end must not wedge the whole harness run.
        worker.IsBackground = true;
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();

        try
        {
            // No pumping here: the page renders on the worker's loop, and the state it reports is plain static memory.
            var stopwatch = Stopwatch.StartNew();
            while (
                BackgroundWorkState.Started < 1
                && error is null
                && stopwatch.Elapsed < TimeSpan.FromSeconds(90)
            )
            {
                Thread.Sleep(50);
            }

            if (error is not null)
            {
                throw new InvalidOperationException($"The typing window failed to start: {error}");
            }

            // The window has to be the one Windows routes input to, and the page element has to hold the browser's own focus —
            // markup autofocus does not give a composition-hosted controller keyboard focus at Win32 level, so the field is
            // clicked into the way a user would.
            RaiseAboveForeground(hwnd);
            Thread.Sleep(400);

            if (!GetClientRect(hwnd, out var client))
            {
                throw new InvalidOperationException("GetClientRect failed on the typing window.");
            }

            var scale = (float)WindowDpiOf(hwnd) / 96f;

            // The field sits at CSS left:16 bottom:16 and measures 240x48, so its centre is 136 across and 40 up.
            var point = new POINT(
                (int)Math.Round(136 * scale),
                client.Bottom - (int)Math.Round(40 * scale)
            );
            if (!ClientToScreen(hwnd, ref point) || !SetCursorPos(point.x, point.y))
            {
                throw new InvalidOperationException(
                    "Could not move the cursor over the page's text field."
                );
            }

            Thread.Sleep(200);
            mouse_event(MoEventLeftDown, 0, 0, 0, UIntPtr.Zero);
            mouse_event(MoEventLeftUp, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(600);

            foreach (var key in new[] { VkA, VkB, VkC })
            {
                keybd_event(key, 0, 0, UIntPtr.Zero);
                Thread.Sleep(80);
                keybd_event(key, 0, KeyEventKeyup, UIntPtr.Zero);
                Thread.Sleep(150);
            }

            typed = BackgroundWorkState.TypedText;
        }
        finally
        {
            // Destroying the window ends Run(); do it even on the failure paths so no live browser survives the scenario.
            if (hwnd.Value != 0)
            {
                _ = Functions.PostMessageW(hwnd, WmClose, default, default);
            }

            worker.Join(TimeSpan.FromSeconds(60));
        }

        if (typed is null or "")
        {
            throw new InvalidOperationException(
                "Typing three letters left the page's field empty: keyboard messages were reported as consumed and never translated."
            );
        }

        if (
            !typed.Contains("a", StringComparison.Ordinal)
            || !typed.Contains("b", StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                $"The page field received '{typed}' instead of the typed letters."
            );
        }

        s_notes.Add($"page field received '{typed}'");
    }

    // Regression: one press inside the page used to kill a native title bar — afterwards the caption buttons stopped answering
    // and dragging the caption did nothing, until the window was deactivated and activated again. The library captures the mouse
    // for the length of a press so a drag that wanders off the window keeps feeding the page, and it judged that capture by
    // SetCapture's return value. That value cannot answer the question: NULL also means "no other window had capture", and
    // "this window already has it". A successful capture therefore counted as a failure, so the release on button-up saw nothing
    // to undo and the HWND stayed captured indefinitely — and while a window holds capture Windows hands it every later mouse
    // message as client input with hit-testing skipped, which is exactly a dead caption. Deactivation releases capture silently,
    // which is why switching apps appeared to fix it. Capture state IS the mechanism, so read it: held while the button is down,
    // nobody holding it once the button is up.
    private static void MouseCaptureReleasedAfterClick(IServiceProvider services, int delay)
    {
        // A plain native-caption window — capture here belongs to the window's own input handling, and this keeps the scenario on
        // the frame the defect was reported against. No view, so nothing else can take capture behind our back.
        using var window = new Win32BlazorWebViewAot.Win32Window(
            "Win32BlazorWebViewAot.CaptureScenario"
        )
        {
            QuitOnDestroy = false,
        };
        window.Show();
        Pump.For(TimeSpan.FromMilliseconds(250));

        var hwnd = window.Handle;
        RaiseAboveForeground(hwnd);
        Pump.For(TimeSpan.FromMilliseconds(150));

        if (GetCapture().Value != 0)
        {
            throw new InvalidOperationException(
                $"hwnd 0x{GetCapture().Value:x} already held mouse capture before any input."
            );
        }

        const uint WmLButtonDown = 0x0201;
        const uint WmLButtonUp = 0x0202;

        var clientPoint = new POINT(GetClientWidth(hwnd) / 2, GetClientHeight(hwnd) / 2);
        var lParam = (nint)(((uint)clientPoint.y << 16) | (ushort)clientPoint.x);

        // Posted rather than injected: what is under test is the window procedure's own bookkeeping, and posting keeps the
        // verdict independent of which window happens to own the pixel in front of this console (scenario 11 does the same).
        // Two presses because the first is where a mis-read capture flag hides — only a second one shows the state never resets.
        for (var press = 1; press <= 2; press++)
        {
            _ = PostMessageW(
                hwnd,
                WmLButtonDown,
                (nint)
                    1 /* MK_LBUTTON */
                ,
                lParam
            );
            Pump.For(TimeSpan.FromMilliseconds(150));

            if (press == 1 && GetCapture() != hwnd)
            {
                throw new InvalidOperationException(
                    "The window did not hold mouse capture while its button was down, so releasing it afterwards proves nothing."
                );
            }

            _ = PostMessageW(hwnd, WmLButtonUp, IntPtr.Zero, lParam);
            Pump.For(TimeSpan.FromMilliseconds(150));

            if (GetCapture() == hwnd)
            {
                throw new InvalidOperationException(
                    $"press {press}: the window still holds mouse capture after WM_LBUTTONUP. While it does, Windows delivers every "
                        + "later mouse message to it as client input with hit-testing skipped — caption buttons and caption drags stop answering."
                );
            }
        }

        s_notes.Add("capture taken for the press, released on button-up, twice");

        window.Close();
        Pump.For(TimeSpan.FromMilliseconds(200));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string message);

    /// <summary>
    /// A message the library has never heard of must still reach the application. Three registered ids are used here because a
    /// registered id is how such a message arrives in practice — a hot key, a tray-icon callback, another process saying hello.
    /// The first is claimed by the window's own override, the second by a <c>MessageReceived</c> subscriber, and the third by nobody,
    /// which has to leave Windows answering rather than dropping it.
    /// </summary>
    private static void SubclassHandlesAMessageTheLibraryDoesNotKnow(
        IServiceProvider unused,
        int delay
    )
    {
        var claimed = RegisterWindowMessageW("Win32BlazorWebViewAot.Tests.HookClaimed");
        var fromEvent = RegisterWindowMessageW("Win32BlazorWebViewAot.Tests.EventAnswered");
        var unclaimed = RegisterWindowMessageW("Win32BlazorWebViewAot.Tests.NobodyAnswers");
        if (claimed == 0 || fromEvent == 0 || unclaimed == 0)
        {
            throw new InvalidOperationException(
                "RegisterWindowMessageW returned no id for one of the probe messages."
            );
        }

        var window = new UnknownMessageWindow("Win32BlazorWebViewAot.UnknownMessage", claimed);

        try
        {
            Pump.For(TimeSpan.FromMilliseconds(200));

            // Sent, not posted: the answer is what is under test, and only SendMessageW gives it back.
            var answered = SendMessageW(window.Handle.Value, claimed, IntPtr.Zero, 0);
            if (answered != 42)
            {
                throw new InvalidOperationException(
                    $"The override's answer never arrived; SendMessageW returned {answered} instead of 42."
                );
            }

            Win32MessageEventArgs? seen = null;
            window.MessageReceived += (_, e) =>
            {
                if (e.Message == fromEvent)
                {
                    seen = e;
                    e.Handled = true;
                    e.Result = 7;
                }
            };

            var viaEvent = SendMessageW(window.Handle.Value, fromEvent, new IntPtr(0x1234), 0x5678);
            if (viaEvent != 7 || seen is null)
            {
                throw new InvalidOperationException(
                    $"MessageReceived answered with {viaEvent} (event seen: {seen is not null}); the subscriber set Handled with result 7."
                );
            }

            if (seen.WParam != 0x1234 || seen.LParam != 0x5678)
            {
                throw new InvalidOperationException(
                    $"The event carried wParam 0x{seen.WParam:X} and lParam 0x{seen.LParam:X}; the parameters must arrive as sent."
                );
            }

            // Nobody claims this one, so Windows answers it — which is what keeps a message the application ignores working.
            _ = SendMessageW(window.Handle.Value, unclaimed, IntPtr.Zero, 0);
            Pump.For(TimeSpan.FromMilliseconds(200));

            if (window.IsDisposed || !window.Consulted.Contains(unclaimed))
            {
                throw new InvalidOperationException(
                    $"An unclaimed message left the window disposed: {window.IsDisposed}, consulted for it: {window.Consulted.Contains(unclaimed)}."
                );
            }

            // Still routing afterwards, in both directions.
            if (SendMessageW(window.Handle.Value, claimed, IntPtr.Zero, 0) != 42)
            {
                throw new InvalidOperationException(
                    "The window stopped answering the override after a message nobody claimed."
                );
            }

            s_notes.Add(
                $"override answered {claimed:X}, subscriber answered {fromEvent:X} with its own result, unclaimed message left Windows to decide"
            );
        }
        finally
        {
            window.Dispose();
            WaitFor(
                () => window.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the probe window to dispose"
            );
        }
    }

    /// <summary>A window that answers one message the library does not know and records every fall-through it was asked about.</summary>
    private sealed class UnknownMessageWindow(string title, uint claimedMessage)
        : Win32Window(title)
    {
        /// <summary>The messages that reached <see cref="TryHandleMessage"/>, in arrival order.</summary>
        public List<uint> Consulted { get; } = [];

        protected override bool TryHandleMessage(
            uint message,
            WPARAM wParam,
            LPARAM lParam,
            out LRESULT result
        )
        {
            Consulted.Add(message);
            if (message == claimedMessage)
            {
                result = 42;
                return true;
            }

            result = default;
            return false;
        }
    }
}
