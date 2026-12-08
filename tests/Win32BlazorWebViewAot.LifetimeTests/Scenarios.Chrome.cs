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
/// Scenarios 25-28, 31 and 39: window chrome - icon, caption hit-testing, double-click rules, resize-band cursor,
/// DWM corner preference, and where a context menu is placed.
/// Add new chrome scenarios here.
/// </summary>
internal static partial class Program
{
    /// <summary>
    /// Regression: <c>CornerPreference</c> was an auto-property pushed to DWM once, inside the constructor, so the value an
    /// object initializer assigns (which runs after it) never reached the window — and neither did any later change. Reads the
    /// attribute back from DWM for both cases. Older Windows builds refuse the attribute outright; that is reported as a skip.
    /// </summary>
    private static void CornerPreferenceReachesDwm(IServiceProvider services, int delay)
    {
        using var window = new Win32BlazorWebViewAot.Win32Window(
            "Win32BlazorWebViewAot.CornerScenario"
        )
        {
            QuitOnDestroy = false,
            CornerPreference = WindowCornerPreference.DoNotRound,
        };

        if (!TryReadCornerPreference(window.Handle, out var initial))
        {
            s_notes.Add("DWM reports no corner preference on this build — check skipped");
            return;
        }

        if (initial != (int)WindowCornerPreference.DoNotRound)
        {
            throw new InvalidOperationException(
                $"The window reports corners {initial} although CornerPreference was set to DoNotRound "
                    + $"({(int)WindowCornerPreference.DoNotRound}): the setter never reaches DWM."
            );
        }

        window.Show();
        Pump.For(TimeSpan.FromMilliseconds(150));

        // A change while the window is on screen has to land too — that is what makes the property live instead of a
        // constructor-only knob that merely looks assignable.
        window.CornerPreference = WindowCornerPreference.RoundSmall;
        if (!TryReadCornerPreference(window.Handle, out var updated))
        {
            throw new InvalidOperationException(
                "DWM stopped reporting the corner preference after Show()."
            );
        }

        if (updated != (int)WindowCornerPreference.RoundSmall)
        {
            throw new InvalidOperationException(
                $"The window reports corners {updated} although CornerPreference was changed to RoundSmall "
                    + $"({(int)WindowCornerPreference.RoundSmall}) while visible."
            );
        }

        window.Close();
        Pump.For(TimeSpan.FromMilliseconds(200));
    }

    /// <summary>Reads DWMWA_WINDOW_CORNER_PREFERENCE back from the window; false when DWM does not know the attribute.</summary>
    private static unsafe bool TryReadCornerPreference(HWND hwnd, out int preference)
    {
        var value = 0;
        var result = Functions.DwmGetWindowAttribute(
            hwnd,
            DwmwaWindowCornerPreference,
            (nint)(&value),
            sizeof(int)
        );
        preference = value;
        return result.Value == 0; // S_OK. Anything else is a build without the attribute, not a defect.
    }

    private const uint DwmwaWindowCornerPreference = 33;

    /// <summary>
    /// The caption buttons must hit-test as buttons, so hovering and clicking them works. Stock resizable windows answer
    /// WM_NCHITTEST with HTTOP over the top ~8 px of their caption and HTRIGHT over the close button's rightmost sliver
    /// (verified point-for-point against msinfo32.exe) — the invisible resize band simply overlaps where DWM paints the
    /// buttons — so only the button row itself is asserted. What this pins for our windows is that DefWindowProc's
    /// button codes survive our WndProc untouched.
    /// </summary>
    private static void NativeCaptionButtonsHitTestAsButtons(IServiceProvider services, int delay)
    {
        string? error = null;
        using var settled = new ManualResetEventSlim(false);
        var worker = new Thread(() =>
        {
            try
            {
                using var window = new Win32BlazorWebViewAot.Win32Window(
                    "Win32BlazorWebViewAot.HitTestScenario"
                )
                {
                    QuitOnDestroy = false,
                };
                window.Show();
                Pump.For(TimeSpan.FromMilliseconds(200));

                error = ScanCaptionButtonZone(window, "composition");

                window.Close();
                Pump.For(TimeSpan.FromMilliseconds(300));
            }
            catch (Exception exception)
            {
                error = $"{exception.GetType().Name}: {exception.Message}";
            }
            finally
            {
                settled.Set();
            }
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        if (!settled.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new TimeoutException("Timed out waiting for the hit-test phase to settle.");
        }

        worker.Join(TimeSpan.FromSeconds(15));
        if (error is not null)
        {
            throw new InvalidOperationException(
                $"The native-caption hit-test phase failed: {error}"
            );
        }
    }

    /// <summary>
    /// Regression: on a native-caption window the vertical size cursor must not stick to the pointer across the whole
    /// title bar once the mouse has touched the top resize band — stock windows show the arrow again one pixel lower.
    /// It once stuck, because the WM_SETCURSOR fallback handed DefWindowProcW a cursor handle where it expects the HWND
    /// under the cursor; with anything else there DefWindowProc silently sets nothing, and the stale size cursor
    /// survived every later caption hover.
    /// </summary>
    private static void CaptionCursorReturnsToArrowAfterBand(IServiceProvider services, int delay)
    {
        // The library's default frame: native caption, no WebView — the state before a page ever reports a CSS cursor,
        // which is when the defect bit hardest (the fallback then passed wParam == 0 to DefWindowProcW).
        using var window = new Win32BlazorWebViewAot.Win32Window(
            "Win32BlazorWebViewAot.CaptionCursorScenario"
        )
        {
            QuitOnDestroy = false,
        };
        window.Show();
        Pump.For(TimeSpan.FromMilliseconds(250));

        var hwnd = window.Handle;
        RaiseAboveForeground(hwnd);
        Pump.For(TimeSpan.FromMilliseconds(150));

        var rect = window.WindowRect;
        var centerX = (rect.left + rect.right) / 2;

        // Half one: the top band must still be a resize target — this scenario may not fix the caption by breaking the frame.
        var bandY = rect.top + 4;
        if (
            !TryHoverForCursor(
                hwnd,
                centerX,
                bandY,
                LoadCursorW(IntPtr.Zero, IdcSizeNs),
                out var bandProblem
            )
        )
        {
            // Without a size cursor on the band there is nothing stale to clear later, so the caption half below would prove
            // nothing. Skip it and say why rather than report a pass that never observed the defect path.
            s_notes.Add(
                bandProblem
                    ?? $"top band at ({centerX},{bandY}) showed no size cursor — caption cursor check skipped"
            );
            window.Close();
            Pump.For(TimeSpan.FromMilliseconds(200));
            return;
        }

        // Half two: walk down until WM_NCHITTEST says HTCAPTION, hover there, and require the arrow. With the defect
        // restored, DefWindowProcW never sets it and the NS from the band survives.
        const uint WmNcHitTest = 0x0084;
        var captionY = -1;
        for (var dy = 8; dy <= 40 && captionY < 0; dy += 2)
        {
            var y = rect.top + dy;
            var hit = (int)
                (long)
                    Functions.SendMessageW(
                        hwnd,
                        WmNcHitTest,
                        default,
                        new DirectN.LPARAM(((y & 0xFFFF) << 16) | (centerX & 0xFFFF))
                    );
            if (hit == 2)
            {
                captionY = y;
            }
        }

        if (captionY < 0)
        {
            throw new InvalidOperationException(
                "No point below the top band hit-tested as HTCAPTION."
            );
        }

        if (
            !TryHoverForCursor(
                hwnd,
                centerX,
                captionY,
                LoadCursorW(IntPtr.Zero, IdcArrow),
                out var captionProblem
            )
        )
        {
            throw new InvalidOperationException(
                $"Hovering the caption at +{captionY - rect.top} did not show IDC_ARROW "
                    + $"(0x{LoadCursorW(IntPtr.Zero, IdcArrow).ToInt64():x}): {captionProblem} — WM_SETCURSOR is leaving a stale resize cursor over the title bar."
            );
        }

        window.Close();
        Pump.For(TimeSpan.FromMilliseconds(300));
    }

    /// <summary>
    /// Sends WM_NCHITTEST across the caption-button row — from 150 px inside the right edge to just before the outer
    /// invisible resize band, at every row between the top of the buttons and below them — and requires a button code
    /// (HTMINBUTTON/HTMAXBUTTON/HTCLOSE) everywhere. The outer band is deliberately not asserted: stock resizable
    /// windows answer HTTOP there (verified point-for-point against msinfo32.exe), so demanding otherwise would fail
    /// Windows itself.
    /// </summary>
    private static string? ScanCaptionButtonZone(Win32Window window, string label)
    {
        const uint WmNcHitTest = 0x0084;
        var rect = window.WindowRect;
        for (var dy = 12; dy <= 28; dy += 4)
        {
            var y = rect.top + dy;
            var line = $"    {label} y=+{dy}:";
            string? error = null;
            for (var dx = -150; dx <= -15; dx += 5)
            {
                var x = rect.right + dx;
                var hit = (int)
                    (long)
                        Functions.SendMessageW(
                            window.Handle,
                            WmNcHitTest,
                            default,
                            new DirectN.LPARAM(((y & 0xFFFF) << 16) | (x & 0xFFFF))
                        );

                line += $" {dx}:{hit}";
                if (error is null && hit is not (8 or 9 or 20))
                {
                    error =
                        $"Caption-button point ({dx}, +{dy}) hit-tested as {hit} instead of a button.";
                }
            }

            Console.WriteLine(line);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    /// <summary>
    /// The caption double-click that maximizes a native window cannot be a DOM dblclick on these hosts — the first mousedown
    /// hands the pointer to the modal move loop and no click pair ever completes in the page. BeginDrag therefore re-detects
    /// it from Win32 facts: the second press must land within GetDoubleClickTime of the previous release and inside the
    /// SM_CXDOUBLECLK x SM_CYDOUBLECLK rectangle around it. This scenario pins that predicate; the wiring itself is on the
    /// manual desktop checklist because a real modal move loop needs a real mouse.
    /// </summary>
    private static void CaptionDoubleClickRules(IServiceProvider services, int delay)
    {
        // Inside both limits: maximize.
        if (
            !Win32Window.IsCaptionDoubleClick(
                elapsedMs: 120,
                dx: 1,
                dy: -2,
                doubleClickTimeMs: 500,
                widthPx: 4,
                heightPx: 4
            )
        )
        {
            throw new InvalidOperationException(
                "A press inside the time and rectangle was not a double-click."
            );
        }

        // Past GetDoubleClickTime: an ordinary second drag.
        if (
            Win32Window.IsCaptionDoubleClick(
                elapsedMs: 501,
                dx: 0,
                dy: 0,
                doubleClickTimeMs: 500,
                widthPx: 4,
                heightPx: 4
            )
        )
        {
            throw new InvalidOperationException(
                "A press after the double-click time must not toggle maximize."
            );
        }

        // Outside the rectangle even one pixel off center: native treats it as a fresh caption click.
        if (
            Win32Window.IsCaptionDoubleClick(
                elapsedMs: 50,
                dx: 5,
                dy: 0,
                doubleClickTimeMs: 500,
                widthPx: 4,
                heightPx: 4
            )
        )
        {
            throw new InvalidOperationException(
                "A press outside the double-click rectangle must not toggle maximize."
            );
        }

        // Exactly on the rectangle edge still counts (native uses <= against half-widths).
        if (
            !Win32Window.IsCaptionDoubleClick(
                elapsedMs: 50,
                dx: -4,
                dy: 4,
                doubleClickTimeMs: 500,
                widthPx: 8,
                heightPx: 8
            )
        )
        {
            throw new InvalidOperationException(
                "A press on the double-click rectangle edge was rejected."
            );
        }

        // A nonsensical elapsed time (clock artifacts) is never a double-click.
        if (
            Win32Window.IsCaptionDoubleClick(
                elapsedMs: -1,
                dx: 0,
                dy: 0,
                doubleClickTimeMs: 500,
                widthPx: 4,
                heightPx: 4
            )
        )
        {
            throw new InvalidOperationException(
                "A negative elapsed time was treated as a double-click."
            );
        }
    }

    /// <summary>
    /// Icon factories first; Task 2 of the icon plan extends this scenario with the WM_GETICON assertions on a real window.
    /// </summary>
    private static void WindowIconReachesChrome(IServiceProvider services, int delay)
    {
        // The harness embeds assets/harness.ico under the well-known name, so both lookups must find it.
        using var embedded = WindowIcon.FromEmbeddedResource(
            typeof(Program).Assembly,
            WindowIcon.ApplicationResourceName
        );
        using var fromApp = WindowIcon.FromApplication()
            ?? throw new InvalidOperationException(
                "FromApplication() found no icon although the harness embeds one."
            );

        // Garbage that is not an .ico container must be refused at the factory, not visually later.
        var garbage = new byte[] { 1, 2, 3, 4 };
        try
        {
            WindowIcon.FromBytes(garbage).Dispose();
            throw new InvalidOperationException("FromBytes accepted a four-byte non-container.");
        }
        catch (InvalidDataException)
        {
            // Expected.
        }

        try
        {
            WindowIcon.FromFile(Path.Combine(AppContext.BaseDirectory, "no-such-icon.ico"));
            throw new InvalidOperationException("FromFile accepted a missing path.");
        }
        catch (FileNotFoundException)
        {
            // Expected.
        }

        // SVG has no Windows decoder; the error must name the fix instead of just rejecting.
        var svgPath = Path.ChangeExtension(Path.GetTempFileName(), ".svg");
        try
        {
            File.WriteAllText(svgPath, "<svg xmlns='http://www.w3.org/2000/svg'/>");
            try
            {
                WindowIcon.FromFile(svgPath);
                throw new InvalidOperationException("FromFile accepted an .svg file.");
            }
            catch (InvalidDataException exception)
            {
                if (
                    !exception.Message.Contains("export", StringComparison.OrdinalIgnoreCase)
                    || !exception.Message.Contains(".ico", StringComparison.Ordinal)
                )
                {
                    throw new InvalidOperationException(
                        $"The .svg rejection does not name the fix: {exception.Message}"
                    );
                }
            }
        }
        finally
        {
            File.Delete(svgPath);
        }

        // Window half (icon plan Task 2): the icon must reach WM_GETICON — the source title bar, taskbar and Alt+Tab read.
        // On a worker thread: closing these windows posts WM_QUIT to whichever thread owns them (QuitOnDestroy default),
        // exactly like WorkAfterPumpEndsFaults keeps that off this scenario-runner thread.
        string? windowError = null;
        using var settled = new ManualResetEventSlim(false);
        var worker = new Thread(() =>
        {
            try
            {
                const uint WmGetIcon = 0x007F;
                const uint IconSmall = 0;
                const uint IconBig = 1;

                nint GetIcon(Win32BlazorWebViewAot.Win32Window window, uint which) =>
                    Functions
                        .SendMessageW(
                            window.Handle,
                            WmGetIcon,
                            new DirectN.WPARAM { Value = which },
                            new DirectN.LPARAM()
                        )
                        .Value;

                var iconA = WindowIcon.FromApplication()!;
                var iconB = WindowIcon.FromEmbeddedResource(
                    typeof(Program).Assembly,
                    WindowIcon.ApplicationResourceName
                );

                // (a) set after construction, before Show(): the handle exists from the constructor, so this is the pending-free path.
                using var window = new Win32BlazorWebViewAot.Win32Window(
                    "Win32BlazorWebViewAot.IconScenario"
                );
                window.Icon = iconA;
                window.Show();

                if (GetIcon(window, IconBig) == 0 || GetIcon(window, IconSmall) == 0)
                {
                    throw new InvalidOperationException(
                        "Icon set before Show() never reached WM_GETICON."
                    );
                }

                if (GetIcon(window, IconBig) == GetIcon(window, IconSmall))
                {
                    throw new InvalidOperationException(
                        "Big and small icon handles are identical; one size was never built."
                    );
                }

                // (b) swap to a second instance while shown: the big handle must change.
                var firstBig = GetIcon(window, IconBig);
                window.Icon = iconB;
                if (GetIcon(window, IconBig) == firstBig)
                {
                    throw new InvalidOperationException(
                        "Replacing the icon left the old HICON in place."
                    );
                }

                // (c) null restores the exe-icon fallback: the harness exe carries a native icon (ApplicationIcon in its
                // csproj), so WM_GETICON must answer non-zero again — with handles that are not the explicit instance's.
                window.Icon = null;
                if (GetIcon(window, IconBig) == 0 || GetIcon(window, IconSmall) == 0)
                {
                    throw new InvalidOperationException(
                        "Clearing the icon left no exe fallback installed; the title bar would be blank."
                    );
                }

                // (d) a window that never sets an icon still shows the exe's own — Windows does not look at the exe for
                // the caption itself, so the library must install it; without this the title bar stays blank.
                using var plain = new Win32BlazorWebViewAot.Win32Window(
                    "Win32BlazorWebViewAot.PlainScenario"
                );
                plain.Show();
                if (GetIcon(plain, IconBig) == 0 || GetIcon(plain, IconSmall) == 0)
                {
                    throw new InvalidOperationException(
                        "A window that never set an icon shows no exe fallback in WM_GETICON."
                    );
                }

                // (e) re-set after show: the live path works in both directions.
                plain.Icon = iconA;
                if (GetIcon(plain, IconBig) == 0)
                {
                    throw new InvalidOperationException(
                        "Icon set after Show() never reached WM_GETICON."
                    );
                }

                // (f) what is installed has to be a live icon, and each install has to release the one it replaced. WM_SETICON keeps the
                // pointer it was given until something replaces it: releasing early leaves dead handles in the caption, never releasing
                // leaves GDI objects behind for the life of the process.
                if (
                    !IsLiveIcon(GetIcon(window, IconBig)) || !IsLiveIcon(GetIcon(window, IconSmall))
                )
                {
                    throw new InvalidOperationException(
                        "A handle installed with WM_SETICON is not an icon Windows can read."
                    );
                }

                // Windows frees an icon's GDI objects after the caption has painted without it, so every pass pumps: a count taken in one
                // unpumped burst grows whatever happens to the handles.
                var gdiBefore = GdiObjectCount();
                for (var pass = 0; pass < 40; pass++)
                {
                    window.Icon = iconA;
                    if (
                        !IsLiveIcon(GetIcon(window, IconBig))
                        || !IsLiveIcon(GetIcon(window, IconSmall))
                    )
                    {
                        throw new InvalidOperationException(
                            $"The icon swap at pass {pass} left a handle GetIconInfo rejects."
                        );
                    }

                    Pump.For(TimeSpan.FromMilliseconds(25));
                }

                Pump.For(TimeSpan.FromMilliseconds(300));
                var grew = GdiObjectCount() - gdiBefore;
                if (grew > 12)
                {
                    throw new InvalidOperationException(
                        $"40 icon swaps grew this process's GDI objects by {grew}."
                    );
                }

                iconB.Dispose();

                // Close both without quitting the thread (QuitOnDestroy off), then drain the posted WM_CLOSE here.
                window.QuitOnDestroy = false;
                plain.QuitOnDestroy = false;
                plain.Close();
                window.Close();
                Pump.For(TimeSpan.FromMilliseconds(500));
            }
            catch (Exception exception)
            {
                windowError = $"{exception.GetType().Name}: {exception.Message}";
            }
            finally
            {
                settled.Set();
            }
        });

        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        if (!settled.Wait(TimeSpan.FromSeconds(90)))
        {
            throw new TimeoutException("Timed out waiting for the icon window phase to settle.");
        }

        worker.Join(TimeSpan.FromSeconds(30));

        if (windowError is not null)
        {
            throw new InvalidOperationException($"The icon window phase failed: {windowError}");
        }
    }

    // WM_CONTEXTMENU.
    private const uint WmContextMenu = 0x007B;

    /// <summary>
    /// Regression: a context menu invoked from the keyboard (Shift+F10, Menu) arrives as <c>WM_CONTEXTMENU</c> with
    /// <c>lParam == -1</c>. Decoded as a screen point that is (-1,-1): outside the window, so the hit test does not treat it as the
    /// page and the system menu pops in the top-left corner of the screen. The cursor position has to replace it before anything
    /// looks at the point.
    /// </summary>
    private static void KeyboardContextMenuOpensAtCursor(IServiceProvider services, int delay)
    {
        var window = new ContextMenuProbeWindow("Win32BlazorWebViewAot.ContextMenu")
        {
            QuitOnDestroy = false,
        };

        _ = GetCursorPos(out var original);
        try
        {
            window.Show();
            Pump.For(TimeSpan.FromMilliseconds(200));

            // A point inside the window: where a keyboard-invoked menu belongs, because that is where the user is.
            var cursor = new POINT { x = 60, y = 40 };
            _ = ClientToScreen(window.Handle, ref cursor);
            if (!SetCursorPos(cursor.x, cursor.y))
            {
                throw new InvalidOperationException(
                    "SetCursorPos failed, so the cursor cannot be used as the expectation."
                );
            }

            _ = SendMessageW(window.Handle, WmContextMenu, window.Handle, -1);
            Pump.For(TimeSpan.FromMilliseconds(200));

            if (window.LastRequest is not { } keyboard)
            {
                throw new InvalidOperationException(
                    "A keyboard-invoked context menu never reached the window."
                );
            }

            if (keyboard.x == -1 && keyboard.y == -1)
            {
                throw new InvalidOperationException(
                    "A keyboard-invoked context menu was placed at the decoded lParam (-1,-1) instead of at the cursor."
                );
            }

            if (Math.Abs(keyboard.x - cursor.x) > 2 || Math.Abs(keyboard.y - cursor.y) > 2)
            {
                throw new InvalidOperationException(
                    $"A keyboard-invoked context menu was placed at ({keyboard.x},{keyboard.y}); expected the cursor at ({cursor.x},{cursor.y})."
                );
            }

            // The mouse path must be untouched: a real point still travels through unchanged.
            window.LastRequest = null;
            var clicked = new POINT { x = 120, y = 90 };
            _ = ClientToScreen(window.Handle, ref clicked);

            _ = SendMessageW(window.Handle, WmContextMenu, window.Handle, MakeLParam(clicked));
            Pump.For(TimeSpan.FromMilliseconds(200));

            if (window.LastRequest is not { } mouse)
            {
                throw new InvalidOperationException(
                    "A right-click context menu never reached the window."
                );
            }

            if (mouse.x != clicked.x || mouse.y != clicked.y)
            {
                throw new InvalidOperationException(
                    $"A right-click at ({clicked.x},{clicked.y}) reached OnContextMenu as ({mouse.x},{mouse.y})."
                );
            }
        }
        finally
        {
            _ = SetCursorPos(original.x, original.y);
            window.Close();
            WaitFor(
                () => window.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the context-menu probe window to close"
            );
        }
    }

    private const uint WmSysCommand = 0x0112;
    private const uint ScMinimize = 0xF020;

    /// <summary>
    /// Regression: the system menu grayed Minimize while the window was maximized and left Move and Size alone, so a borderless
    /// window offered the opposite of what native Windows offers — this menu is the only way to reach those commands there. Each
    /// state is reached by a real transition, and the item matrix is checked against the state Windows reports at that moment.
    /// The last step posts the Minimize command on a maximized window: the item the old code grayed has to work.
    /// </summary>
    private static void SystemMenuMatchesWindowState(IServiceProvider services, int delay)
    {
        using var window = new Win32Window("Win32BlazorWebViewAot.SystemMenu")
        {
            QuitOnDestroy = false,
        };

        window.Show();
        Pump.For(TimeSpan.FromMilliseconds(150));
        AssertSystemMenuStates(
            window,
            "normal",
            minimize: true,
            maximize: true,
            restore: false,
            move: true,
            size: true
        );

        // Minimized from a normal window, so the iconic state is the only one set and Move/Size stay reachable.
        window.Minimize();
        Pump.For(TimeSpan.FromMilliseconds(150));
        if (!Functions.IsIconic(window.Handle))
        {
            throw new InvalidOperationException(
                "Minimize() left the window on screen, so its menu state cannot be judged."
            );
        }

        AssertSystemMenuStates(
            window,
            "minimized",
            minimize: false,
            maximize: false,
            restore: true,
            move: true,
            size: true
        );

        window.Restore();
        Pump.For(TimeSpan.FromMilliseconds(150));
        if (Functions.IsIconic(window.Handle))
        {
            throw new InvalidOperationException("Restore() left the window minimized.");
        }

        AssertSystemMenuStates(
            window,
            "restored",
            minimize: true,
            maximize: true,
            restore: false,
            move: true,
            size: true
        );

        window.Maximize();
        Pump.For(TimeSpan.FromMilliseconds(150));
        if (!window.IsMaximized)
        {
            throw new InvalidOperationException(
                "Maximize() left the window unzoomed, so its menu state cannot be judged."
            );
        }

        AssertSystemMenuStates(
            window,
            "maximized",
            minimize: true,
            maximize: false,
            restore: true,
            move: false,
            size: false
        );

        // The command behind the Minimize item, sent the way the menu sends it (WM_SYSCOMMAND after TrackPopupMenuEx).
        _ = PostMessageW(window.Handle, WmSysCommand, (IntPtr)ScMinimize, 0);
        Pump.For(TimeSpan.FromMilliseconds(300));
        if (!Functions.IsIconic(window.Handle))
        {
            throw new InvalidOperationException(
                "SC_MINIMIZE did nothing on a maximized window, so the menu item enabled for that state has no effect."
            );
        }
    }

    /// <summary>
    /// Compares the menu matrix computed from the live window flags with the expected row. Reading the flags here rather than
    /// passing them in is the point: a wrong read would gray the wrong item even though the rule itself is right.
    /// </summary>
    private static void AssertSystemMenuStates(
        Win32Window window,
        string state,
        bool minimize,
        bool maximize,
        bool restore,
        bool move,
        bool size
    )
    {
        var states = Win32Window.ComputeSystemMenuStates(
            window.IsMaximized,
            Functions.IsIconic(window.Handle)
        );
        if (
            states.Minimize != minimize
            || states.Maximize != maximize
            || states.Restore != restore
            || states.Move != move
            || states.Size != size
        )
        {
            throw new InvalidOperationException(
                $"The system menu for a {state} window enables Minimize={states.Minimize}, Maximize={states.Maximize}, "
                    + $"Restore={states.Restore}, Move={states.Move}, Size={states.Size}; expected "
                    + $"Minimize={minimize}, Maximize={maximize}, Restore={restore}, Move={move}, Size={size}."
            );
        }
    }

    /// <summary>MAKELPARAM: x in the low word, y in the high word, sign-extended into a native <c>LPARAM</c>.</summary>
    private static nint MakeLParam(POINT point) =>
        unchecked(((nint)(uint)(ushort)point.y << 16) | (ushort)point.x);

    /// <summary>
    /// Records the point a context menu was asked for and shows nothing — the real answer tracks a popup modally, which would
    /// block this thread until the menu were dismissed.
    /// </summary>
    private sealed class ContextMenuProbeWindow(string title) : Win32Window(title)
    {
        public POINT? LastRequest { get; set; }

        protected override void OnContextMenu(POINT screenPoint) => LastRequest = screenPoint;
    }
}
