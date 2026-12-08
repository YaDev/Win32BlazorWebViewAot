// DPI handling for a per-monitor-v2 aware window. The resize-target math it implements:
//   ResizePixels       = ceil(ResizeBorderDIP * DPI / 96)
//   EffectiveResizeDIP = max(4, ConfiguredResizeDIP)

namespace Win32BlazorWebViewAot;

/// <summary>
/// Converts between device-independent pixels (DIP) and physical pixels for a given window DPI.
/// </summary>
internal static class WindowDpiHelper
{
    /// <summary>The DPI a DIP is defined against.</summary>
    public const int BaseDpi = 96;

    /// <summary>The smallest a resize hit target may be, however small the application configures it.</summary>
    public const int MinimumResizeBorderDip = 4;

    /// <summary>
    /// The default resize hit target in DIP. "minimum 4 DIP" is a floor, not the default: four pixels with
    /// no visible border is nearly impossible to grab by hand (the drag lands on the WebView page instead). Eight DIP
    /// matches what Windows itself uses for a native frame — <c>SM_CXFRAME + SM_CXPADDEDBORDER</c>.
    /// </summary>
    public const int DefaultResizeBorderDip = 8;

    private static int _awarenessSet;

    /// <summary>
    /// Makes the process per-monitor DPI aware (v2) — what makes <c>WM_DPICHANGED</c> and <c>GetDpiForWindow</c> meaningful —
    /// unless the application asked us not to. Returns whether Windows accepted this call: false when the host opted out, when an
    /// earlier window already settled it here, and when the process declared awareness some other way.
    /// </summary>
    /// <remarks>
    /// A refusal is an expected outcome rather than an error: the first call sets the process state, every later one returns E_ACCESSDENIED.
    /// The result is therefore "this ask made the difference", not "the process is aware" — those differ exactly in the manifest case.
    /// </remarks>
    internal static bool TryEnsurePerMonitorDpiAwareness(bool requested) =>
        RequestAwareness(requested, ref _awarenessSet, () =>
            (int)
                Native.SetProcessDpiAwarenessContext(
                    DPI_AWARENESS_CONTEXT.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
                ) != 0
        );

    /// <summary>
    /// The once-per-process rule behind <see cref="TryEnsurePerMonitorDpiAwareness"/>, with the flag and the ask passed in so the rule
    /// is testable without changing this process. A settled flag stays settled: awareness cannot be taken back, so a refused ask has no
    /// second chance worth a retry.
    /// </summary>
    internal static bool RequestAwareness(
        bool requested,
        ref int settledFlag,
        Func<bool> askWindows
    )
    {
        if (!requested || Interlocked.Exchange(ref settledFlag, 1) != 0)
        {
            return false;
        }

        try
        {
            return askWindows();
        }
        catch (EntryPointNotFoundException)
        {
            // Windows before 1703 has no such export; the window still works at system DPI.
            return false;
        }
    }

    /// <summary>The DPI of <paramref name="hwnd"/>, falling back to 96 when the API is unavailable.</summary>
    public static uint GetWindowDpi(HWND hwnd)
    {
        try
        {
            var dpi = Native.GetDpiForWindow(hwnd);
            return dpi == 0 ? BaseDpi : dpi;
        }
        catch (EntryPointNotFoundException)
        {
            return BaseDpi;
        }
    }

    /// <summary>
    /// Converts a DIP length to whole physical pixels at <paramref name="dpi"/>, rounding up. Rounding up rather than to nearest
    /// is deliberate for hit targets: a border rounded down can become unreachable, and one extra pixel of grab band costs nothing.
    /// </summary>
    public static int DipToPixel(int dip, uint dpi) =>
        (int)Math.Ceiling(dip * (double)dpi / BaseDpi);

    /// <summary>
    /// Converts a DIP length to physical pixels at <paramref name="dpi"/> as a fraction — this overload rounds nothing, so it suits
    /// geometry that stays sub-pixel honest (composition sizes, offsets) and is rounded once at the point it becomes an integer.
    /// </summary>
    public static double DipToPixel(double dip, uint dpi) => dip * dpi / BaseDpi;

    /// <summary>Converts physical pixels to DIP at <paramref name="dpi"/>.</summary>
    public static double PixelToDip(int pixels, uint dpi) => pixels * (double)BaseDpi / dpi;

    /// <summary>
    /// The pixel value of a length written in DIP at <paramref name="dpi"/> — the one rounding rule for every
    /// such conversion here. It rounds to the nearest pixel rather than up: these are numbers an application
    /// wrote down, and a pixel added by rounding would give the window a size nobody asked for. A DPI of zero
    /// reads as <see cref="BaseDpi"/>.
    /// </summary>
    public static int RoundDipToPixels(double dip, uint dpi) =>
        (int)Math.Round(dip * (dpi == 0 ? BaseDpi : dpi) / BaseDpi, MidpointRounding.AwayFromZero);

    /// <summary>
    /// The pixel value of a stored limit at <paramref name="dpi"/>, or <see langword="null"/> for an axis with no limit.
    /// </summary>
    public static int? LimitToPixels(double? dip, uint dpi) =>
        dip is null ? null : RoundDipToPixels(dip.Value, dpi);

    /// <summary>
    /// The resize border to use for hit-testing: the configured DIP value, raised to the
    /// <see cref="MinimumResizeBorderDip"/> floor, then converted to whole pixels by rounding up so the target stays reachable at
    /// high DPI.
    /// </summary>
    public static int GetResizeBorderPixels(int configuredResizeBorderDip, uint dpi)
    {
        var effectiveDip = Math.Max(MinimumResizeBorderDip, configuredResizeBorderDip);
        return DipToPixel(effectiveDip, dpi);
    }
}
