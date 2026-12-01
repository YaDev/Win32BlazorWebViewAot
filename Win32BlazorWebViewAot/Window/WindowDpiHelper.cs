// DPI handling for a per-monitor-v2 aware window. The resize-target math it implements:
//   ResizePixels       = ceil(ResizeBorderDIP * DPI / 96)
//   EffectiveResizeDIP = max(4, ConfiguredResizeDIP)

namespace Win32BlazorWebViewAot
{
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

		private static bool _awarenessSet;

		/// <summary>
		/// Makes the process per-monitor DPI aware (v2) — what makes <c>WM_DPICHANGED</c> and <c>GetDpiForWindow</c> meaningful —
		/// unless the application asked us not to. Returns whether this call is the one that asked Windows: false both when the host
		/// opted out and when an earlier window already settled it.
		/// </summary>
		/// <remarks>
		/// The call is a no-op in effect when the process already declared awareness through its application manifest — Windows lets
		/// one caller win and answers E_ACCESSDENIED to the rest, which is an expected outcome rather than an error. Whether the probe
		/// is internal: "we left the process alone" and "we asked and were refused" look identical from outside a running process.
		/// </remarks>
		internal static bool TryEnsurePerMonitorDpiAwareness(bool requested)
		{
			if (!requested || _awarenessSet)
			{
				return false;
			}

			_awarenessSet = true;
			try
			{
				Native.SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
			}
			catch (Exception)
			{
				// Older OS, or awareness already fixed by the manifest. Either way the window still works at system DPI.
			}

			return true;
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
		public static int DipToPixel(int dip, uint dpi) => (int)Math.Ceiling(dip * (double)dpi / BaseDpi);

		/// <summary>
		/// Converts a DIP length to physical pixels at <paramref name="dpi"/> as a fraction — this overload rounds nothing, so it suits
		/// geometry that stays sub-pixel honest (composition sizes, offsets) and is rounded once at the point it becomes an integer.
		/// </summary>
		public static double DipToPixel(double dip, uint dpi) => dip * dpi / BaseDpi;

		/// <summary>Converts physical pixels to DIP at <paramref name="dpi"/>.</summary>
		public static double PixelToDip(int pixels, uint dpi) => pixels * (double)BaseDpi / dpi;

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
}
