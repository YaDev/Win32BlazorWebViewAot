using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the <see cref="WindowDpiHelper"/> class of Win32BlazorWebViewAot, which converts between device-independent pixels
/// and physical pixels. Rounding matters here: a resize target that rounds down can collapse to zero pixels on a high-DPI
/// display, and a hit band smaller than the configured minimum is impossible to grab by hand. Reading a window's DPI needs a live
/// window and belongs to the real-window tests; deciding whether to touch process awareness does not, so it is pinned here.
/// </summary>
public sealed class WindowDpiHelperTests
{
	[Theory]
	[InlineData(8, 96u, 8)]
	[InlineData(8, 120u, 10)]
	[InlineData(8, 144u, 12)]
	[InlineData(8, 192u, 16)]
	[InlineData(1, 144u, 2)]      // one DIP at 150% is 1.5px: rounding up keeps it grabbable
	public void DipToPixel_RoundsUpToIntegers(int dip, uint dpi, int expected) =>
		Assert.Equal(expected, WindowDpiHelper.DipToPixel(dip, dpi));

	[Fact]
	public void DipToPixel_DoubleOverloadDoesNotRound() =>
		Assert.Equal(12.5, WindowDpiHelper.DipToPixel(8d, 150u));

	[Fact]
	public void PixelToDip_InvertsTheScale() =>
		Assert.Equal(8d, WindowDpiHelper.PixelToDip(12, 144u));

	[Theory]
	[InlineData(0)]
	[InlineData(2)]
	public void GetResizeBorderPixels_NeverBelowMinimumDip(int configured) =>
		Assert.Equal(WindowDpiHelper.MinimumResizeBorderDip, WindowDpiHelper.GetResizeBorderPixels(configured, 96u));

	[Theory]
	[InlineData(96u)]
	[InlineData(120u)]
	[InlineData(144u)]
	[InlineData(192u)]
	[InlineData(240u)]
	public void GetResizeBorderPixels_NeverRoundsToZeroAtHighDpi(uint dpi)
	{
		var pixels = WindowDpiHelper.GetResizeBorderPixels(WindowDpiHelper.DefaultResizeBorderDip, dpi);

		Assert.True(pixels >= 8, $"{WindowDpiHelper.DefaultResizeBorderDip} DIP at {dpi} DPI yielded {pixels}px");
	}

	/// <summary>
	/// A host that settles DPI awareness itself — an application manifest declaring it, or its own call at startup — says so through
	/// <see cref="Win32Window.ManagesProcessDpiAwareness"/>, and then the process must be left untouched. All three steps are asserted
	/// in one test because they are one story: declined, asked once, asked again. Windows lets a single caller win, so the second
	/// window on any thread has nothing to do.
	/// </summary>
	[Fact]
	public void TryEnsurePerMonitorDpiAwareness_LeavesTheProcessAloneWhenDeclined()
	{
		Assert.False(WindowDpiHelper.TryEnsurePerMonitorDpiAwareness(requested: false));

		// The first window that asks is the one that settles it.
		Assert.True(WindowDpiHelper.TryEnsurePerMonitorDpiAwareness(requested: true));

		// And a later window must not repeat a call Windows would refuse anyway.
		Assert.False(WindowDpiHelper.TryEnsurePerMonitorDpiAwareness(requested: true));
	}
}
