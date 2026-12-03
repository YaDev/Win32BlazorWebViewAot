namespace Win32BlazorWebViewAot;

/// <summary>
/// Window geometry: size, interactive limits, and the verbs that reposition or resize a live window. Add new geometry behaviour here.
/// </summary>
public partial class Win32Window
{
	// The interactive limits are kept as the DIP intent behind the pixels an application wrote down, so a window moved to another
	// scale keeps the size that was set; WM_GETMINMAXINFO converts them again for the display in use.
	private double? _minWidthDip;
	private double? _minHeightDip;
	private double? _maxWidthDip;
	private double? _maxHeightDip;

	// SetWindowPos clamps the requested size to the tracking sizes read from WM_GETMINMAXINFO during that same call — measured: a 320×200
	// request on a window with a 640×400 minimum lands at 640×400. A size set from code is not bounded by the interactive limits, so those
	// limits are suspended for the duration of one programmatic size change.
	private bool _suspendSizeLimits;

	/// <summary>
	/// Width of the whole window in physical pixels — the same unit as <see cref="WindowRect"/> and the constructor's
	/// <c>rect</c>. The getter returns the value Windows currently reports, so the width measured on a display with a different scale is
	/// that display's pixel width. An assignment resizes the window in one call; the top-left corner does not move, so the right edge
	/// changes, and a maximized window is restored before the new size is applied. The client area is resized with the window, which is
	/// the surface the page occupies.
	/// </summary>
	/// <exception cref="ObjectDisposedException">The window has been destroyed.</exception>
	public int Width
	{
		get => WindowRect.Width;
		set => SetWindowSize(value, WindowRect.Height);
	}

	/// <summary>
	/// Height of the whole window in physical pixels — the same unit as <see cref="WindowRect"/> and the constructor's
	/// <c>rect</c>. The getter returns the value Windows currently reports, so the height measured on a display with a different scale is
	/// that display's pixel height. An assignment resizes the window in one call; the top-left corner does not move, so the bottom edge
	/// changes, and a maximized window is restored before the new size is applied. The client area is resized with the window, which is
	/// the surface the page occupies.
	/// </summary>
	/// <exception cref="ObjectDisposedException">The window has been destroyed.</exception>
	public int Height
	{
		get => WindowRect.Height;
		set => SetWindowSize(WindowRect.Width, value);
	}

	/// <summary>
	/// Smallest width reachable by sizing the window at its border, in physical pixels of the display the window is on — a limit set
	/// once follows the window across a DPI change instead of freezing the pixels of one scale. <see langword="null"/> — the default —
	/// keeps the built-in floor of 200 device-independent pixels scaled by the display, so a window that sets nothing behaves as before.
	/// The limit applies to sizing at the border and never to an assignment to <see cref="Width"/>, nor to the constructor's rectangle.
	/// A value larger than <see cref="MaxWidth"/> is passed through as written; during sizing the smaller of the two then applies.
	/// </summary>
	public int? MinWidth
	{
		get => WindowDpiHelper.LimitToPixels(_minWidthDip, Dpi);
		set => _minWidthDip = ToLimitDip(value);
	}

	/// <summary>
	/// Smallest height reachable by sizing the window at its border, in physical pixels of the display the window is on. As with
	/// <see cref="MinWidth"/>, <see langword="null"/> keeps the built-in floor of 120 device-independent pixels and a size set from code
	/// is not restricted.
	/// </summary>
	public int? MinHeight
	{
		get => WindowDpiHelper.LimitToPixels(_minHeightDip, Dpi);
		set => _minHeightDip = ToLimitDip(value);
	}

	/// <summary>
	/// Largest width reachable by sizing the window at its border, in physical pixels of the display the window is on.
	/// <see langword="null"/> — the default — leaves the axis at the value Windows computes. The limit does not restrict a size set from
	/// code, and it does not cap <see cref="Maximize"/>: a maximized window still fills the monitor work area.
	/// </summary>
	public int? MaxWidth
	{
		get => WindowDpiHelper.LimitToPixels(_maxWidthDip, Dpi);
		set => _maxWidthDip = ToLimitDip(value);
	}

	/// <summary>
	/// Largest height reachable by sizing the window at its border, in physical pixels of the display the window is on. As with
	/// <see cref="MaxWidth"/>, neither a size set from code nor <see cref="Maximize"/> is restricted.
	/// </summary>
	public int? MaxHeight
	{
		get => WindowDpiHelper.LimitToPixels(_maxHeightDip, Dpi);
		set => _maxHeightDip = ToLimitDip(value);
	}

	/// <summary>
	/// The pixels an application wrote down, as the DIP intent behind them at this window's current DPI. A window that has no DPI yet is
	/// read at 96 — the scale its creation rectangle was drawn against.
	/// </summary>
	private double? ToLimitDip(int? pixels) =>
		pixels is null ? null : WindowDpiHelper.PixelToDip(pixels.Value, Dpi != 0 ? Dpi : WindowDpiHelper.BaseDpi);

	/// <summary>
	/// Sets both interactive minimum dimensions in one call, in physical pixels — equivalent to assigning <see cref="MinWidth"/> and
	/// <see cref="MinHeight"/>. A value of <c>0</c> means "no limit on that axis", which is the spelling Windows Forms uses and no real
	/// window size can be. Limits restrict sizing at the border only. One Win32 behaviour is worth knowing: the minimum in force when a
	/// sizing drag begins is the one used for that drag.
	/// </summary>
	public void SetMinimumSize(int width, int height)
	{
		MinWidth = ResolveLimit(width);
		MinHeight = ResolveLimit(height);
	}

	/// <summary>
	/// Sets both interactive maximum dimensions in one call, in physical pixels — equivalent to assigning <see cref="MaxWidth"/> and
	/// <see cref="MaxHeight"/>. A value of <c>0</c> means "no limit on that axis". As with the minimum, a maximized window is not capped
	/// (see <see cref="MaxWidth"/>).
	/// </summary>
	public void SetMaximumSize(int width, int height)
	{
		MaxWidth = ResolveLimit(width);
		MaxHeight = ResolveLimit(height);
	}

	/// <summary>
	/// Resizes the window in physical pixels, in one call for both axes — the verb form of <see cref="Width"/> and
	/// <see cref="Height"/>. The top-left corner does not move, a maximized window is restored first, and the interactive limits do not
	/// bound the request (see <see cref="MinWidth"/>).
	/// </summary>
	/// <exception cref="ObjectDisposedException">The window has been destroyed.</exception>
	public void Resize(int width, int height) => SetWindowSize(width, height);

	/// <summary>
	/// Moves the window to a screen position given in physical pixels, leaving its size alone. The window is not activated and its
	/// position among the other windows does not change.
	/// </summary>
	/// <exception cref="ObjectDisposedException">The window has been destroyed.</exception>
	public void Move(int x, int y)
	{
		ObjectDisposedException.ThrowIf(_isDisposed, this);

		_ = Native.SetWindowPos(Handle, HWND.Null, x, y, 0, 0,
			SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
	}

	/// <summary>
	/// Places the window in the middle of the work area — the monitor region left after taskbars and docked tool windows — of the monitor
	/// it is currently on. The size does not change, and neither activation nor window order does.
	/// </summary>
	/// <returns><see langword="true"/> when the window was moved; <see langword="false"/> when no monitor could be read for it.</returns>
	/// <exception cref="ObjectDisposedException">The window has been destroyed.</exception>
	public bool Center() => CenterIn(anchor: null);

	/// <summary>
	/// Places the window in the middle of another window — the placement used by a dialog shown over its owner. Where that centre would put
	/// part of the window outside the work area, the position is moved back inside it: clamped to the nearest edge rather than centred on an
	/// off-screen point. Size, activation and window order are unchanged.
	/// </summary>
	/// <returns><see langword="true"/> when the window was moved; <see langword="false"/> when no monitor could be read for it.</returns>
	/// <exception cref="ObjectDisposedException">The window has been destroyed.</exception>
	public bool Center(Win32Window owner)
	{
		ArgumentNullException.ThrowIfNull(owner);
		return CenterIn(owner.WindowRect);
	}

	/// <summary>
	/// Reads the monitor once and applies the origin that centres this window in it. The work area is both the anchor (no owner) and the
	/// clamp, so a window larger than the work area is placed at its top-left corner rather than extending past two edges.
	/// </summary>
	private bool CenterIn(RECT? anchor)
	{
		ObjectDisposedException.ThrowIf(_isDisposed, this);

		var monitor = GetMonitorInfo();
		if (monitor is null)
		{
			return false;
		}

		var workArea = monitor.Value.workArea;
		var windowRect = WindowRect;
		var origin = ResolveCenteredOrigin(workArea, anchor ?? workArea, windowRect.Width, windowRect.Height);
		Move(origin.x, origin.y);
		return true;
	}

	/// <summary>
	/// Finds the top-left corner that centres a window of the given size within <paramref name="anchor"/>, then moves it so the whole window
	/// stays inside <paramref name="workArea"/>. Coordinates are physical screen pixels, which may be negative on a monitor left of the
	/// primary one — hence clamping against the work area rather than against zero.
	/// </summary>
	internal static POINT ResolveCenteredOrigin(RECT workArea, RECT anchor, int width, int height)
	{
		var x = anchor.left + ((anchor.right - anchor.left) - width) / 2;
		var y = anchor.top + ((anchor.bottom - anchor.top) - height) / 2;

		// A window wider or taller than the work area has no origin that fits; its top-left corner shows the most of it.
		if (width >= workArea.right - workArea.left || height >= workArea.bottom - workArea.top)
		{
			return new POINT { x = workArea.left, y = workArea.top };
		}

		return new POINT
		{
			x = Math.Clamp(x, workArea.left, workArea.right - width),
			y = Math.Clamp(y, workArea.top, workArea.bottom - height),
		};
	}

	/// <summary>
	/// Decides the minimum tracking size for one axis: an application's value is used as written, and where none was given the larger of
	/// Windows' own minimum and the built-in floor applies. No comparison against a maximum is made here.
	/// </summary>
	internal static int ResolveMinimumTrackSize(int? requested, int windowsDefault, int builtInMinimum) =>
		requested ?? Math.Max(windowsDefault, builtInMinimum);

	/// <summary>
	/// Reads one dimension of a limit pair: <c>0</c> is the spelling of "no limit on that axis"; every other value is a limit.
	/// </summary>
	internal static int? ResolveLimit(int value) => value == 0 ? null : value;

	/// <summary>
	/// Applies a size to the live window in one call. A maximized window is restored first, because otherwise the new size would be
	/// written to a rectangle that stays off screen until the next restore. The move flags keep the origin fixed, so only the right
	/// and bottom edges change. No rounding or scaling is applied to the values passed to Windows, and <see cref="_suspendSizeLimits"/>
	/// keeps the interactive limits from clamping the request — they constrain sizing at the border, not a size set from code.
	/// </summary>
	private void SetWindowSize(int width, int height)
	{
		ObjectDisposedException.ThrowIf(_isDisposed, this);

		if (IsMaximized)
		{
			Restore();
		}

		_suspendSizeLimits = true;
		try
		{
			_ = Native.SetWindowPos(Handle, HWND.Null, 0, 0, width, height,
				SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
		}
		finally
		{
			_suspendSizeLimits = false;
		}
	}
}
