namespace Win32BlazorWebViewAot;

/// <summary>
/// Window icons: title-bar, taskbar and Alt+Tab icon application, the Win32 icon imports behind it, and handle cleanup on teardown. Add new icon behaviour here.
/// </summary>
public partial class Win32Window
{
    private nint _hiconBig;

    private nint _hiconSmall;

    /// <summary>
    /// Builds this window's big and small HICONs at the sizes the shell actually asks for and installs them with
    /// WM_SETICON. The system metrics come per-monitor where available: a 48 px icon is right at 100 % scale, but the
    /// taskbar on a 250 % display wants more pixels than a downscaled bitmap can give it.
    /// </summary>
    /// <remarks>
    /// The handles from a previous install are released only after the new ones are in place. WM_SETICON keeps the pointer it was given
    /// until something replaces it, so destroying first leaves the caption and the taskbar button reading memory that is already gone.
    /// </remarks>
    private void ApplyIcon()
    {
        var (previousBig, previousSmall) = (_hiconBig, _hiconSmall);
        var previousShared = _iconsShared;
        _hiconBig = 0;
        _hiconSmall = 0;
        _iconsShared = false;

        if (_icon is not { } icon)
        {
            if (!TryApplyApplicationIcon())
            {
                _ = Native.SendMessageW(
                    Handle,
                    WmSetIcon,
                    new WPARAM { Value = IconBig },
                    new LPARAM()
                );
                _ = Native.SendMessageW(
                    Handle,
                    WmSetIcon,
                    new WPARAM { Value = IconSmall },
                    new LPARAM()
                );
            }

            ReleaseIconHandles(previousShared, previousBig, previousSmall);
            return;
        }

        var dpi = Dpi != 0 ? Dpi : WindowDpiHelper.BaseDpi;
        _hiconBig = icon.CreateHicon(
            Native.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CXICON, dpi),
            Native.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CYICON, dpi)
        );
        _hiconSmall = icon.CreateHicon(
            Native.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CXSMICON, dpi),
            Native.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CYSMICON, dpi)
        );

        _ = Native.SendMessageW(
            Handle,
            WmSetIcon,
            new WPARAM { Value = IconBig },
            new LPARAM { Value = _hiconBig }
        );
        _ = Native.SendMessageW(
            Handle,
            WmSetIcon,
            new WPARAM { Value = IconSmall },
            new LPARAM { Value = _hiconSmall }
        );

        ReleaseIconHandles(previousShared, previousBig, previousSmall);
    }

    /// <summary>
    /// Installs the executable's own icon group, sized for this window's DPI. The .NET SDK writes an
    /// <c>ApplicationIcon</c> over the app host's default group, which is named <see cref="IdiApplication"/>; a project
    /// that set <c>/win32icon</c> directly gets it as resource 1 instead, so both names are tried. The handles are
    /// shared (<c>LR_SHARED</c>) because the module owns them and every icon-less window in the process wants the same ones.
    /// </summary>
    private bool TryApplyApplicationIcon()
    {
        var module = (nint)Native.GetModuleHandleW(default); // null module name = the executable itself
        if (module == 0)
        {
            return false;
        }

        var dpi = Dpi != 0 ? Dpi : WindowDpiHelper.BaseDpi;
        var big = LoadApplicationIcon(
            module,
            Native.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CXICON, dpi),
            Native.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CYICON, dpi)
        );
        var small = LoadApplicationIcon(
            module,
            Native.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CXSMICON, dpi),
            Native.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CYSMICON, dpi)
        );
        if (big == 0 && small == 0)
        {
            // The executable carries no icon: leave the window to Windows' own blank caption rather than install a
            // generic one the developer never asked for.
            return false;
        }

        _hiconBig = big;
        _hiconSmall = small;
        _iconsShared = true;

        _ = Native.SendMessageW(
            Handle,
            WmSetIcon,
            new WPARAM { Value = IconBig },
            new LPARAM { Value = _hiconBig }
        );
        _ = Native.SendMessageW(
            Handle,
            WmSetIcon,
            new WPARAM { Value = IconSmall },
            new LPARAM { Value = _hiconSmall }
        );
        return true;
    }

    private static nint LoadApplicationIcon(nint module, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return 0;
        }

        // MAKEINTRESOURCE: an ordinal resource name is the number itself in a pointer-sized argument. DirectN's PWSTR carries
        // both meanings — a real string and an ordinal — without choosing, so the construction says which one this is.
        var icon = Native.LoadImageW(
            module,
            new PWSTR((nint)IdiApplication),
            GDI_IMAGE_TYPE.IMAGE_ICON,
            width,
            height,
            IMAGE_FLAGS.LR_SHARED
        );
        return icon != 0
            ? icon
            : Native.LoadImageW(
                module,
                new PWSTR((nint)1),
                GDI_IMAGE_TYPE.IMAGE_ICON,
                width,
                height,
                IMAGE_FLAGS.LR_SHARED
            );
    }

    private void DestroyIconHandles()
    {
        ReleaseIconHandles(_iconsShared, _hiconBig, _hiconSmall);
        _hiconBig = 0;
        _hiconSmall = 0;
        _iconsShared = false;
    }

    /// <summary>
    /// Releases the handles one install left behind. Module-owned ones (<paramref name="shared"/>) are forgotten rather than destroyed:
    /// the executable's icon group belongs to every window in the process.
    /// </summary>
    private static void ReleaseIconHandles(bool shared, nint big, nint small)
    {
        if (shared)
        {
            return;
        }

        if (big != 0)
        {
            _ = Native.DestroyIcon(big);
        }

        if (small != 0)
        {
            _ = Native.DestroyIcon(small);
        }
    }

    // WM_SETICON wParam: 1 = big (taskbar, Alt+Tab), 0 = small (title bar, system menu).
    private const uint WmSetIcon = 0x0080;

    private const nuint IconBig = 1;

    private const nuint IconSmall = 0;

    private const int IdiApplication = 32512;
}
