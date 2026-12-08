namespace Win32BlazorWebViewAot;

/// <summary>
/// Non-client chrome: DWM corner preference, frame extension into the client area, non-client sizing rules, work-area and monitor math, hit-testing and the system menu. Add new frame/chrome behaviour here.
/// </summary>
public partial class Win32Window
{
    /// <summary>
    /// How Windows rounds the corners of this window. Defaults to <see cref="WindowCornerPreference.Round"/> and can be set
    /// at any point — in an object initializer, before <see cref="Show"/>, or while the window is on screen — because every
    /// assignment is handed to DWM. A maximized window is never rounded, whatever the value says.
    /// </summary>
    public WindowCornerPreference CornerPreference
    {
        get => _cornerPreference;
        set
        {
            if (_cornerPreference == value)
            {
                return;
            }

            _cornerPreference = value;

            // The constructor applies the default before any assignment can happen; a handle only exists from its
            // CreateWindowExW onwards, so this is the path that carries later changes to DWM.
            if (Handle.Value != 0)
            {
                ApplyCornerPreference();
            }
        }
    }

    private WindowCornerPreference _cornerPreference = WindowCornerPreference.Round;

    private unsafe void ApplyCornerPreference()
    {
        var preference = (int)_cornerPreference;

        // DWM ignores the call on Windows 10 and older, which is why this must not be fatal.
        _ = Native.DwmSetWindowAttribute(
            Handle,
            DWMWA_WINDOW_CORNER_PREFERENCE,
            (nint)(&preference),
            sizeof(int)
        );
    }

    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33;

    /// <summary>
    /// Extends the DWM frame into the whole client area with -1 margins, so DWM never draws its own caption or border
    /// over the composition content.
    /// </summary>
    private void ExtendDwmFrameIntoClientArea()
    {
        var margins = new MARGINS
        {
            cxLeftWidth = -1,
            cxRightWidth = -1,
            cyTopHeight = -1,
            cyBottomHeight = -1,
        };

        _ = Native.DwmExtendFrameIntoClientArea(Handle, margins);
    }

    /// <summary>
    /// Called from <c>WM_CONTEXTMENU</c> / non-client right-click. The default opens the window's system menu, which a
    /// borderless window would otherwise give no way to reach.
    /// </summary>
    protected virtual void OnContextMenu(POINT screenPoint)
    {
        // A right-click inside the page belongs to the page (its own context menu, or none); only the resize band and
        // the title area we do not draw get the system menu.
        if (HitTestResult.HTCLIENT == OnNonClientHitTest(screenPoint))
        {
            return;
        }

        ShowSystemMenu(screenPoint);
    }

    /// <summary>Enabled state of each system-menu item; true means enabled.</summary>
    internal readonly record struct SystemMenuStates(
        bool Minimize,
        bool Maximize,
        bool Restore,
        bool Move,
        bool Size
    );

    /// <summary>
    /// Maps a window state to the system menu's item states. A maximized window can still be minimized but cannot be moved or
    /// resized; a minimized window has nothing left to minimize and is restored instead.
    /// </summary>
    internal static SystemMenuStates ComputeSystemMenuStates(bool isMaximized, bool isMinimized) =>
        new(
            Minimize: !isMinimized,
            Maximize: !isMaximized && !isMinimized,
            Restore: isMaximized || isMinimized,
            Move: !isMaximized,
            Size: !isMaximized
        );

    /// <summary>Shows the standard restore/move/size/close menu at a screen point.</summary>
    public void ShowSystemMenu(POINT screenPoint)
    {
        var menu = Native.GetSystemMenu(Handle, false);
        if (menu.Value == 0)
        {
            return;
        }

        // The menu has to be re-laid-out for the current window state or an item stays clickable after a maximize.
        var states = ComputeSystemMenuStates(
            (bool)Native.IsZoomed(Handle),
            (bool)Native.IsIconic(Handle)
        );

        _ = Native.EnableMenuItem(
            menu,
            ExtraWindowMessages.SC_MINIMIZE,
            states.Minimize ? 0 : MENU_ITEM_FLAGS.MF_GRAYED
        );
        _ = Native.EnableMenuItem(
            menu,
            ExtraWindowMessages.SC_MAXIMIZE,
            states.Maximize ? 0 : MENU_ITEM_FLAGS.MF_GRAYED
        );
        _ = Native.EnableMenuItem(
            menu,
            ExtraWindowMessages.SC_RESTORE,
            states.Restore ? 0 : MENU_ITEM_FLAGS.MF_GRAYED
        );
        _ = Native.EnableMenuItem(
            menu,
            ExtraWindowMessages.SC_MOVE,
            states.Move ? 0 : MENU_ITEM_FLAGS.MF_GRAYED
        );
        _ = Native.EnableMenuItem(
            menu,
            ExtraWindowMessages.SC_SIZE,
            states.Size ? 0 : MENU_ITEM_FLAGS.MF_GRAYED
        );

        var command = Native.TrackPopupMenuEx(
            menu,
            ExtraWindowMessages.TPM_RETURNCMD | ExtraWindowMessages.TPM_RIGHTBUTTON,
            screenPoint.x,
            screenPoint.y,
            Handle,
            IntPtr.Zero
        );

        // With TPM_RETURNCMD the chosen command id comes back through the BOOL result; zero means nothing was picked.
        if ((long)command.Value != 0)
        {
            _ = Native.PostMessageW(
                Handle,
                MessageDecoder.WM_SYSCOMMAND,
                (WPARAM)(uint)command.Value
            );
        }
    }

    /// <summary>
    /// Called from <c>WM_NCCALCSIZE</c>. With a native title bar the default answer is Windows' own, so the client area
    /// really stops below the caption and the composition visual cannot overlap it. Borderless removes the whole
    /// non-client frame — which is what lets HTML reach the window edges — and when maximized clamps the client area to
    /// the monitor work area so content does not run under where the taskbar would be.
    /// </summary>
    protected virtual unsafe LRESULT OnNonClientCalcSize(WPARAM wParam, LPARAM lParam)
    {
        if (wParam.Value == 0 || HasNativeTitleBar)
        {
            return Native.DefWindowProcW(Handle, MessageDecoder.WM_NCCALCSIZE, wParam, lParam);
        }

        ref var parameters = ref Unsafe.AsRef<NCCALCSIZE_PARAMS>((void*)lParam.Value);
        if (Native.IsZoomed(Handle))
        {
            parameters.rgrc[0] = GetMonitorWorkArea();
        }

        // Returning 0 with an unmodified rgrc[0] means "the client area is the whole window".
        return 0;
    }

    /// <summary>
    /// Called from <c>WM_GETMINMAXINFO</c>. The base applies <see cref="MinWidth"/>, <see cref="MinHeight"/>,
    /// <see cref="MaxWidth"/> and <see cref="MaxHeight"/> as pixels for this display, and for an axis with no value the larger of
    /// Windows' own minimum and the built-in floor of 200 × 120 device-independent pixels applies. The maximum feeds
    /// <c>ptMaxTrackSize</c> only, so a maximized window still reaches the work area. Borderless maximizes to the monitor work area (it has no
    /// frame of its own to account for); with a native caption Windows does that arithmetic itself.
    /// </summary>
    /// <remarks>
    /// An override that does not call <c>base</c> also drops the borderless maximize-to-work-area correction and both tracking-size rules.
    /// </remarks>
    protected virtual void OnGetMinMaxInfo(ref MINMAXINFO info)
    {
        var monitor = GetMonitorInfo();
        if (monitor is null)
        {
            return;
        }

        var workArea = monitor.Value.workArea;
        var monitorBounds = monitor.Value.monitorBounds;

        if (!HasNativeTitleBar)
        {
            info.ptMaxSize.x = workArea.right - workArea.left;
            info.ptMaxSize.y = workArea.bottom - workArea.top;
            info.ptMaxPosition.x = workArea.left - monitorBounds.left;
            info.ptMaxPosition.y = workArea.top - monitorBounds.top;
        }

        // SetWindowPos reads WM_GETMINMAXINFO while it runs and clamps the requested size to the values returned there. A size set from code
        // is not bounded by the interactive limits, so during such a call the seeded values are left in place.
        if (_suspendSizeLimits)
        {
            return;
        }

        var minimumWidth = WindowDpiHelper.DipToPixel(200, Dpi);
        var minimumHeight = WindowDpiHelper.DipToPixel(120, Dpi);

        // The stored limits are DIP, so they are converted for the display this window is on now — a limit set at 100 % still means the
        // same size after a move to 150 %.
        info.ptMinTrackSize.x = ResolveMinimumTrackSize(
            WindowDpiHelper.LimitToPixels(MinWidthDip, Dpi),
            info.ptMinTrackSize.x,
            minimumWidth
        );
        info.ptMinTrackSize.y = ResolveMinimumTrackSize(
            WindowDpiHelper.LimitToPixels(MinHeightDip, Dpi),
            info.ptMinTrackSize.y,
            minimumHeight
        );

        if (WindowDpiHelper.LimitToPixels(MaxWidthDip, Dpi) is { } maxWidth)
        {
            info.ptMaxTrackSize.x = maxWidth;
        }

        if (WindowDpiHelper.LimitToPixels(MaxHeightDip, Dpi) is { } maxHeight)
        {
            info.ptMaxTrackSize.y = maxHeight;
        }
    }

    /// <summary>
    /// Called from <c>WM_NCHITTEST</c>. With a native caption the answer is Windows', because it knows where its own
    /// caption, buttons and frame are — that is what gives caption drag, snap layouts and double-click maximize. The
    /// borderless default claims the thin outer band as a resize target and leaves the rest of the window to the WebView
    /// (input region, never a rendering inset).
    /// </summary>
    protected virtual int OnNonClientHitTest(POINT screenPoint)
    {
        if (HasNativeTitleBar)
        {
            // DefWindowProcW wants the screen point as a MAKELPARAM-style LPARAM; FromScreenPoint is the exact inverse of
            // the decode that produced this argument, which matters — a wrong shift makes every frame pixel HTNOWHERE and
            // silently costs the window its resize borders (a regression check for this lives in the lifetime harness).
            return (int)
                Native
                    .DefWindowProcW(
                        Handle,
                        MessageDecoder.WM_NCHITTEST,
                        default,
                        MessageParameters.FromScreenPoint(screenPoint)
                    )
                    .Value;
        }

        var border = WindowDpiHelper.GetResizeBorderPixels(ResizeBorderDip, Dpi);

        // A maximized window has no resize edges.
        if (Native.IsZoomed(Handle))
        {
            return HitTestResult.HTCLIENT;
        }

        return WindowHitTest.HitTest(screenPoint, WindowRect, border);
    }

    private RECT GetMonitorWorkArea() => GetMonitorInfo()?.workArea ?? ClientRect;

    private unsafe (RECT monitorBounds, RECT workArea)? GetMonitorInfo()
    {
        var monitor = Native.MonitorFromWindow(Handle, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (monitor.Value == 0)
        {
            return null;
        }

        var info = new MONITORINFO { cbSize = (uint)Unsafe.SizeOf<MONITORINFO>() };
        return Native.GetMonitorInfoW(monitor, ref info) ? (info.rcMonitor, info.rcWork) : null;
    }
}
