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
using MINMAXINFO = DirectN.MINMAXINFO;
using MONITOR_FROM_FLAGS = DirectN.MONITOR_FROM_FLAGS;
using MONITORINFO = DirectN.MONITORINFO;
using PEEK_MESSAGE_REMOVE_TYPE = DirectN.PEEK_MESSAGE_REMOVE_TYPE;
using POINT = DirectN.POINT;
using SET_WINDOW_POS_FLAGS = DirectN.SET_WINDOW_POS_FLAGS;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// Scenarios 64-67: window geometry — size, limits, verbs, bounds. Add new geometry scenarios here.
/// <para>
/// Manual check for the interactive limits, which no assertion can reach because a sizing drag is modal: on a window created with
/// <c>SetMaximumSize(800, 600)</c> and <c>SetMinimumSize(480, 320)</c>, dragging a border outward or inward ends at those values. Scenario 65
/// covers the other half — a size set from code is not bounded.
/// </para>
/// </summary>
internal static partial class Program
{
    /// <summary>
    /// <c>Width</c> and <c>Height</c> are read from and written to the live window rather than stored fields. An assignment before
    /// <see cref="Win32Window.Show"/> reaches the handle created by the constructor; an assignment while the window is on screen
    /// changes the right and bottom edges, so the client area — the surface the page occupies — grows with it; and a size change on a
    /// maximized window restores the window before applying the new size.
    /// </summary>
    private static void SizePropertiesReportAndApplyPixels(IServiceProvider services, int delay)
    {
        using var window = new Win32BlazorWebViewAot.Win32Window(
            "Win32BlazorWebViewAot.GeometrySize"
        )
        {
            QuitOnDestroy = false,
        };

        // Before Show(): assignment through a property reaches the handle created by the constructor.
        window.Width = 1000;
        window.Height = 700;
        if (window.WindowRect.Width != 1000 || window.WindowRect.Height != 700)
        {
            throw new InvalidOperationException(
                $"Expected 1000×700 before Show, got {window.WindowRect.Width}×{window.WindowRect.Height}."
            );
        }

        window.Show();
        Pump.For(TimeSpan.FromMilliseconds(150));
        var clientBefore = window.ClientRect;

        // After Show(): WM_SIZE → OnResized → composition resize is what makes the client area track a programmatic size change.
        window.Width = 1200;
        if (window.WindowRect.Width != 1200)
        {
            throw new InvalidOperationException(
                $"Expected width 1200 after a live set, got {window.WindowRect.Width}."
            );
        }

        Pump.For(TimeSpan.FromMilliseconds(150));
        if (window.ClientRect.Width - clientBefore.Width != 200)
        {
            throw new InvalidOperationException(
                $"The client area grew {window.ClientRect.Width - clientBefore.Width}px while the window grew 200px — "
                    + "the composition visual was not resized with the window."
            );
        }

        // A size change moves the right and bottom edges; the origin stays where it was.
        var beforeSize = window.WindowRect;
        window.Height = 640;
        var afterSize = window.WindowRect;
        if (afterSize.left != beforeSize.left || afterSize.top != beforeSize.top)
        {
            throw new InvalidOperationException(
                $"Sizing moved the top-left corner from ({beforeSize.left},{beforeSize.top}) to ({afterSize.left},{afterSize.top})."
            );
        }

        // A maximized window is restored before the requested size is applied.
        window.Maximize();
        Pump.For(TimeSpan.FromMilliseconds(150));
        window.Width = 700;
        if (window.IsMaximized || window.WindowRect.Width != 700)
        {
            throw new InvalidOperationException(
                $"Sizing a maximized window left it zoomed={window.IsMaximized} at {window.WindowRect.Width}px."
            );
        }
    }

    /// <summary>
    /// The four limit properties reach Windows through <c>WM_GETMINMAXINFO</c>, so this scenario sends that message to the window and reads the
    /// tracking sizes from what comes back. Three things are pinned: with nothing set, the built-in floor applies and the seeded maximum is
    /// unchanged; an application's value replaces it per axis, with the other axis unaffected; and a minimum above the maximum is passed on as
    /// written rather than rewritten. The last block covers the ruling that limits constrain sizing at the border only — a size set from
    /// code still lands below the minimum.
    /// </summary>
    private static void SizeLimitsBindTheBorderNotCode(IServiceProvider services, int delay)
    {
        using var window = new Win32BlazorWebViewAot.Win32Window(
            "Win32BlazorWebViewAot.GeometryLimits"
        )
        {
            QuitOnDestroy = false,
        };

        // The built-in floor, in the pixels of this display.
        var floorWidth = WindowDpiHelper.DipToPixel(200, window.Dpi);
        var floorHeight = WindowDpiHelper.DipToPixel(120, window.Dpi);

        // Nothing set: the built-in floor applies, and an unset maximum leaves the seeded value in place.
        var limits = AskForLimits(window, windowsMaximum: 30000);
        if (limits.ptMinTrackSize.x != floorWidth || limits.ptMinTrackSize.y != floorHeight)
        {
            throw new InvalidOperationException(
                $"A window with no limits set reports {limits.ptMinTrackSize.x}×{limits.ptMinTrackSize.y}, expected the built-in "
                    + $"floor {floorWidth}×{floorHeight} at DPI {window.Dpi}."
            );
        }

        if (limits.ptMaxTrackSize.x != 30000 || limits.ptMaxTrackSize.y != 30000)
        {
            throw new InvalidOperationException(
                $"A window with no maximum set overwrote Windows' tracking size with "
                    + $"{limits.ptMaxTrackSize.x}×{limits.ptMaxTrackSize.y}."
            );
        }

        // One axis of each kind: both values arrive, and the axes with no assignment are unchanged from the previous call.
        window.MinWidth = 480;
        window.MaxHeight = 900;
        limits = AskForLimits(window, windowsMaximum: 30000);
        if (limits.ptMinTrackSize.x != 480 || limits.ptMaxTrackSize.y != 900)
        {
            throw new InvalidOperationException(
                $"MinWidth=480 with MaxHeight=900 reached Windows as {limits.ptMinTrackSize.x}×{limits.ptMaxTrackSize.y}."
            );
        }

        if (limits.ptMinTrackSize.y != floorHeight || limits.ptMaxTrackSize.x != 30000)
        {
            throw new InvalidOperationException(
                $"Setting one axis disturbed the other: minimum y {limits.ptMinTrackSize.y} (expected {floorHeight}), "
                    + $"maximum x {limits.ptMaxTrackSize.x} (expected 30000)."
            );
        }

        // An inverted pair is passed through — no exception, and neither value rewritten.
        window.MinWidth = 900;
        window.MaxWidth = 600;
        limits = AskForLimits(window, windowsMaximum: 30000);
        if (limits.ptMinTrackSize.x != 900 || limits.ptMaxTrackSize.x != 600)
        {
            throw new InvalidOperationException(
                $"MinWidth=900 with MaxWidth=600 reached Windows as {limits.ptMinTrackSize.x} minimum / "
                    + $"{limits.ptMaxTrackSize.x} maximum."
            );
        }

        // A limit never blocks a size set from code: below the minimum is still applied.
        window.SetMinimumSize(640, 400);
        if (window.MinWidth != 640 || window.MinHeight != 400)
        {
            throw new InvalidOperationException(
                $"SetMinimumSize(640, 400) stored {window.MinWidth}×{window.MinHeight}."
            );
        }

        window.Width = 320;
        window.Height = 200;
        if (window.WindowRect.Width != 320 || window.WindowRect.Height != 200)
        {
            throw new InvalidOperationException(
                $"A minimum of 640×400 blocked a size set from code: the window reports "
                    + $"{window.WindowRect.Width}×{window.WindowRect.Height}."
            );
        }

        // 0 is the spelling of "no limit on that axis", which is what null means for the properties.
        window.SetMinimumSize(0, 0);
        if (window.MinWidth is not null || window.MinHeight is not null)
        {
            throw new InvalidOperationException(
                $"SetMinimumSize(0, 0) left {window.MinWidth}×{window.MinHeight} instead of clearing both axes."
            );
        }

        limits = AskForLimits(window, windowsMaximum: 30000);
        if (limits.ptMinTrackSize.x != floorWidth)
        {
            throw new InvalidOperationException(
                $"Clearing the minimum left {limits.ptMinTrackSize.x}px rather than the built-in floor of {floorWidth}px."
            );
        }
    }

    /// <summary>
    /// Sends <c>WM_GETMINMAXINFO</c> with the tracking sizes seeded the way Windows seeds them, so a value that differs from the seed comes
    /// from the library rather than from an uninitialised field.
    /// </summary>
    private static MINMAXINFO AskForLimits(
        Win32BlazorWebViewAot.Win32Window window,
        int windowsMaximum
    )
    {
        var info = new MINMAXINFO
        {
            ptMinTrackSize = new POINT { x = 0, y = 0 },
            ptMaxTrackSize = new POINT { x = windowsMaximum, y = windowsMaximum },
        };

        _ = SendMessageMinMaxInfo(window.Handle, WmGetMinMaxInfo, IntPtr.Zero, ref info);
        return info;
    }

    /// <summary>
    /// <c>Move</c> changes the origin and nothing else; <see cref="Win32Window.Center()"/> places the window inside the work area of the
    /// monitor it is on, keeping its size; and <see cref="Win32Window.Center(Win32BlazorWebViewAot.Win32Window)"/> centres over another
    /// window yet still leaves no part of it outside that work area. None of the three activates the window or changes its order.
    /// </summary>
    private static void MoveAndCenterRepositionWithoutResizing(IServiceProvider services, int delay)
    {
        var start = new DirectN.RECT
        {
            left = 200,
            top = 150,
            right = 800,
            bottom = 550,
        };
        using var window = new Win32BlazorWebViewAot.Win32Window(
            "Win32BlazorWebViewAot.GeometryVerbs",
            rect: start
        )
        {
            QuitOnDestroy = false,
        };

        window.Show();
        Pump.For(TimeSpan.FromMilliseconds(150));

        // Move: origin changes by exactly the requested amount, size untouched.
        var before = window.WindowRect;
        window.Move(before.left + 40, before.top + 30);
        Pump.For(TimeSpan.FromMilliseconds(150));
        var moved = window.WindowRect;
        if (moved.left != before.left + 40 || moved.top != before.top + 30)
        {
            throw new InvalidOperationException(
                $"Move({before.left + 40}, {before.top + 30}) left the origin at ({moved.left},{moved.top})."
            );
        }

        if (moved.Width != before.Width || moved.Height != before.Height)
        {
            throw new InvalidOperationException(
                $"Move changed the size from {before.Width}×{before.Height} to {moved.Width}×{moved.Height}."
            );
        }

        // Center(): inside the work area, same size.
        var workArea = WorkAreaOf(window);
        if (!window.Center())
        {
            throw new InvalidOperationException(
                "Center() reported no monitor for a window that is on screen."
            );
        }

        Pump.For(TimeSpan.FromMilliseconds(150));
        var centered = window.WindowRect;
        AssertInsideWorkArea(centered, workArea, "Center()");
        if (centered.Width != before.Width || centered.Height != before.Height)
        {
            throw new InvalidOperationException(
                $"Center() changed the size from {before.Width}×{before.Height} to {centered.Width}×{centered.Height}."
            );
        }

        // Center(owner): an owner near the work-area edge is where the clamp matters.
        using var owner = new Win32BlazorWebViewAot.Win32Window(
            "Win32BlazorWebViewAot.GeometryOwner",
            rect: new DirectN.RECT
            {
                left = workArea.right - 120,
                top = workArea.bottom - 90,
                right = workArea.right + 480,
                bottom = workArea.bottom + 390,
            }
        )
        {
            QuitOnDestroy = false,
        };

        owner.Show();
        Pump.For(TimeSpan.FromMilliseconds(150));
        if (!window.Center(owner))
        {
            throw new InvalidOperationException(
                "Center(owner) reported no monitor for a window that is on screen."
            );
        }

        Pump.For(TimeSpan.FromMilliseconds(150));
        var overOwner = window.WindowRect;
        AssertInsideWorkArea(overOwner, workArea, "Center(owner)");
        if (overOwner.Width != before.Width || overOwner.Height != before.Height)
        {
            throw new InvalidOperationException(
                $"Center(owner) changed the size from {before.Width}×{before.Height} to {overOwner.Width}×{overOwner.Height}."
            );
        }

        // Resize is the verb form of the size properties: same effect, one call for both axes.
        window.Resize(640, 420);
        Pump.For(TimeSpan.FromMilliseconds(150));
        if (window.WindowRect.Width != 640 || window.WindowRect.Height != 420)
        {
            throw new InvalidOperationException(
                $"Resize(640, 420) left the window at {window.WindowRect.Width}×{window.WindowRect.Height}."
            );
        }
    }

    private static DirectN.RECT WorkAreaOf(Win32BlazorWebViewAot.Win32Window window)
    {
        var monitor = Functions.MonitorFromWindow(
            new IntPtr(window.Handle.Value),
            MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST
        );
        var info = new MONITORINFO
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>(),
        };
        if (!(bool)Functions.GetMonitorInfoW(monitor, ref info))
        {
            throw new InvalidOperationException(
                "No monitor information for the window under test."
            );
        }

        return info.rcWork;
    }

    private static void AssertInsideWorkArea(DirectN.RECT rect, DirectN.RECT workArea, string what)
    {
        if (
            rect.left < workArea.left
            || rect.top < workArea.top
            || rect.right > workArea.right
            || rect.bottom > workArea.bottom
        )
        {
            throw new InvalidOperationException(
                $"{what} placed the window at ({rect.left},{rect.top})-({rect.right},{rect.bottom}), outside the work area "
                    + $"({workArea.left},{workArea.top})-({workArea.right},{workArea.bottom})."
            );
        }
    }

    /// <summary>
    /// <see cref="Win32Window.WindowRect"/> was read-only: one assignment now moves and resizes the window in a single step, which is what
    /// an application porting code that writes bounds expects. The second half covers a destroyed window — every geometry member reports
    /// <see cref="ObjectDisposedException"/> rather than passing a dead handle to user32.
    /// </summary>
    private static void WindowBoundsReadAndWriteAsOneRectangle(IServiceProvider services, int delay)
    {
        using var window = new Win32BlazorWebViewAot.Win32Window(
            "Win32BlazorWebViewAot.GeometryBounds",
            rect: new DirectN.RECT
            {
                left = 100,
                top = 100,
                right = 500,
                bottom = 300,
            }
        )
        {
            QuitOnDestroy = false,
        };

        var target = new DirectN.RECT
        {
            left = 640,
            top = 220,
            right = 1240,
            bottom = 700,
        };
        window.WindowRect = target;
        Pump.For(TimeSpan.FromMilliseconds(150));

        var read = window.WindowRect;
        if (
            read.left != target.left
            || read.top != target.top
            || read.Width != 600
            || read.Height != 480
        )
        {
            throw new InvalidOperationException(
                $"Assigning ({target.left},{target.top})-({target.right},{target.bottom}) produced "
                    + $"({read.left},{read.top})-({read.right},{read.bottom})."
            );
        }

        // Assigning bounds to a maximized window restores it first — the same rule Width and Height follow, because otherwise the
        // rectangle is written somewhere invisible until the next restore.
        window.Maximize();
        Pump.For(TimeSpan.FromMilliseconds(150));
        window.WindowRect = target;
        Pump.For(TimeSpan.FromMilliseconds(150));
        if (window.IsMaximized)
        {
            throw new InvalidOperationException(
                "Assigning WindowRect left the window maximized, so the rectangle went unseen."
            );
        }

        // A destroyed window answers every geometry member with ObjectDisposedException, as ClientRect already did.
        var disposed = new Win32BlazorWebViewAot.Win32Window(
            "Win32BlazorWebViewAot.GeometryDisposed"
        )
        {
            QuitOnDestroy = false,
        };
        disposed.Dispose();
        foreach (
            var access in new Action[]
            {
                () => _ = disposed.Width,
                () => disposed.Height = 400,
                () => _ = disposed.WindowRect,
                () =>
                    disposed.WindowRect = new DirectN.RECT
                    {
                        left = 0,
                        top = 0,
                        right = 10,
                        bottom = 10,
                    },
                () => disposed.Resize(400, 300),
                () => _ = disposed.SizeDip,
                () => disposed.SizeDip = (10, 10),
                () => disposed.ResizeDip(10, 10),
                () => _ = disposed.LocationDip,
                () => disposed.LocationDip = (0, 0),
                () => disposed.Move(0, 0),
                () => disposed.Center(),
            }
        )
        {
            try
            {
                access();
            }
            catch (ObjectDisposedException)
            {
                continue;
            }

            throw new InvalidOperationException(
                "A geometry member accepted a destroyed window instead of throwing ObjectDisposedException."
            );
        }
    }

    /// <summary>
    /// The device-independent members are the same window geometry read through a scale: assigning
    /// <c>SizeDip</c> lands on the pixel size that scale implies, reading reports the current pixels converted
    /// back, and an interactive limit written in DIP reaches <c>WM_GETMINMAXINFO</c> as this display's pixels.
    /// A window moving between monitors is what those numbers are for, so what is checked here is that the
    /// conversion runs once, in both directions, and never drifts.
    /// </summary>
    private static void DipSizeMembersRoundTrip(IServiceProvider services, int delay)
    {
        using var window = new Win32BlazorWebViewAot.Win32Window(
            "Win32BlazorWebViewAot.GeometryDip"
        )
        {
            QuitOnDestroy = false,
        };

        window.Show();
        Pump.For(TimeSpan.FromMilliseconds(150));
        var dpi = window.Dpi;

        // A size written in DIP resizes the window once, to the nearest pixel.
        window.SizeDip = (900, 600);
        Pump.For(TimeSpan.FromMilliseconds(150));
        if (
            window.WindowRect.Width != WindowDpiHelper.RoundDipToPixels(900, dpi)
            || window.WindowRect.Height != WindowDpiHelper.RoundDipToPixels(600, dpi)
        )
        {
            throw new InvalidOperationException(
                $"SizeDip = (900, 600) at DPI {dpi} produced {window.WindowRect.Width}×{window.WindowRect.Height}px; expected "
                    + $"{WindowDpiHelper.RoundDipToPixels(900, dpi)}×{WindowDpiHelper.RoundDipToPixels(600, dpi)}px."
            );
        }

        AssertWithinHalfDip(window.SizeDip.Width, 900, "SizeDip width after assigning it");
        AssertWithinHalfDip(window.SizeDip.Height, 600, "SizeDip height after assigning it");

        // Reading reports the pixels Windows currently has, converted back at this window's scale.
        window.Resize(1234, 777);
        Pump.For(TimeSpan.FromMilliseconds(150));
        AssertWithinHalfDip(
            window.SizeDip.Width,
            WindowDpiHelper.PixelToDip(1234, dpi),
            "SizeDip width after Resize(1234, 777)"
        );
        var expectedHeightDip = WindowDpiHelper.PixelToDip(777, dpi);
        AssertWithinHalfDip(
            window.SizeDip.Height,
            expectedHeightDip,
            "SizeDip height after Resize(1234, 777)"
        );

        // A maximized window reports the area it covers rather than the size assigned before it was maximized.
        var widthBeforeMaximizeDip = window.SizeDip.Width;
        window.Maximize();
        Pump.For(TimeSpan.FromMilliseconds(150));
        var maximizedWidthDip = WindowDpiHelper.PixelToDip(window.WindowRect.Width, dpi);
        AssertWithinHalfDip(
            window.SizeDip.Width,
            maximizedWidthDip,
            "SizeDip width while maximized"
        );
        if (window.SizeDip.Width <= widthBeforeMaximizeDip)
        {
            throw new InvalidOperationException(
                $"A maximized window reports {window.SizeDip.Width:N1} DIP wide, no more than the {widthBeforeMaximizeDip:N1} DIP it "
                    + "was before, so its size was read from the wrong rectangle."
            );
        }

        // Restoring returns the same number that was assigned before the maximize — no drift through the round trip.
        window.Restore();
        Pump.For(TimeSpan.FromMilliseconds(150));
        AssertWithinHalfDip(
            window.SizeDip.Width,
            WindowDpiHelper.PixelToDip(1234, dpi),
            "SizeDip width after restore"
        );

        // A position written in DIP moves the window to the nearest pixel.
        window.LocationDip = (120, 90);
        Pump.For(TimeSpan.FromMilliseconds(150));
        if (
            window.WindowRect.left != WindowDpiHelper.RoundDipToPixels(120, dpi)
            || window.WindowRect.top != WindowDpiHelper.RoundDipToPixels(90, dpi)
        )
        {
            throw new InvalidOperationException(
                $"LocationDip = (120, 90) at DPI {dpi} produced ({window.WindowRect.left},{window.WindowRect.top})px; expected "
                    + $"({WindowDpiHelper.RoundDipToPixels(120, dpi)},{WindowDpiHelper.RoundDipToPixels(90, dpi)})px."
            );
        }

        AssertWithinHalfDip(window.LocationDip.X, 120, "LocationDip X after assigning it");
        AssertWithinHalfDip(window.LocationDip.Y, 90, "LocationDip Y after assigning it");

        // A limit written in DIP reaches Windows as this display's pixels; reading the pixel form leaves the
        // stored intent alone.
        window.MinWidthDip = 400;
        var limits = AskForLimits(window, windowsMaximum: 30000);
        if (limits.ptMinTrackSize.x != WindowDpiHelper.RoundDipToPixels(400, dpi))
        {
            throw new InvalidOperationException(
                $"MinWidthDip = 400 reached WM_GETMINMAXINFO as {limits.ptMinTrackSize.x}px; expected "
                    + $"{WindowDpiHelper.RoundDipToPixels(400, dpi)}px at DPI {dpi}."
            );
        }

        if (window.MinWidth != limits.ptMinTrackSize.x || window.MinWidthDip != 400)
        {
            throw new InvalidOperationException(
                $"Reading the pixel form moved the limit: MinWidth {window.MinWidth} (tracking size {limits.ptMinTrackSize.x}), "
                    + $"MinWidthDip {window.MinWidthDip}."
            );
        }

        // The two spellings describe one stored value: writing pixels moves the DIP intent by exactly this display's scale.
        window.MinWidth = 500;
        AssertWithinHalfDip(
            window.MinWidthDip!.Value,
            WindowDpiHelper.PixelToDip(500, dpi),
            "MinWidthDip after MinWidth = 500"
        );
    }

    /// <summary>
    /// Half a DIP is the most a conversion to whole pixels can lose. More than that means a value was converted twice, or at
    /// another scale.
    /// </summary>
    private static void AssertWithinHalfDip(double actual, double expected, string what)
    {
        if (Math.Abs(actual - expected) > 0.5)
        {
            throw new InvalidOperationException(
                $"{what} is {actual:N2}; expected {expected:N2} within half a DIP."
            );
        }
    }

    private const uint WmGetMinMaxInfo = 0x0024;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageMinMaxInfo(
        IntPtr hWnd,
        uint message,
        IntPtr wParam,
        ref MINMAXINFO lParam
    );
}
