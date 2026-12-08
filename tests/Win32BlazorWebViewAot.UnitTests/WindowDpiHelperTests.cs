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
    [InlineData(1, 144u, 2)] // one DIP at 150% is 1.5px: rounding up keeps it grabbable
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
        Assert.Equal(
            WindowDpiHelper.MinimumResizeBorderDip,
            WindowDpiHelper.GetResizeBorderPixels(configured, 96u)
        );

    [Theory]
    [InlineData(96u)]
    [InlineData(120u)]
    [InlineData(144u)]
    [InlineData(192u)]
    [InlineData(240u)]
    public void GetResizeBorderPixels_NeverRoundsToZeroAtHighDpi(uint dpi)
    {
        var pixels = WindowDpiHelper.GetResizeBorderPixels(
            WindowDpiHelper.DefaultResizeBorderDip,
            dpi
        );

        Assert.True(
            pixels >= 8,
            $"{WindowDpiHelper.DefaultResizeBorderDip} DIP at {dpi} DPI yielded {pixels}px"
        );
    }

    /// <summary>
    /// A host that settles DPI awareness itself — an application manifest declaring it, or its own call at startup — says so through
    /// <see cref="Win32Window.ManagesProcessDpiAwareness"/>, and then the process must be left untouched. Only the refusals are asserted
    /// on the real entry point: whether Windows accepts the ask depends on what this process already declared, so the accepted/refused
    /// pair is covered through <see cref="WindowDpiHelper.RequestAwareness"/> with a stand-in for the API.
    /// </summary>
    [Fact]
    public void TryEnsurePerMonitorDpiAwareness_LeavesTheProcessAloneWhenDeclined()
    {
        Assert.False(WindowDpiHelper.TryEnsurePerMonitorDpiAwareness(requested: false));

        // The first call to reach the flag settles it, whatever the stand-in returns.
        _ = WindowDpiHelper.TryEnsurePerMonitorDpiAwareness(requested: true);

        // And a later window must not repeat a call Windows would refuse anyway.
        Assert.False(
            WindowDpiHelper.TryEnsurePerMonitorDpiAwareness(requested: true),
            "a second window has nothing left to ask"
        );
    }

    /// <summary>
    /// The answer the caller gets is the answer Windows gave, not the fact that a call was made. A process that was already aware — by
    /// manifest or by an earlier module — answers refusal, and reporting success there would describe awareness nobody confirmed.
    /// </summary>
    [Fact]
    public void RequestAwareness_WhenWindowsRefuses_ReportsFalse()
    {
        var settled = 0;

        Assert.False(WindowDpiHelper.RequestAwareness(requested: true, ref settled, () => false));
    }

    [Fact]
    public void RequestAwareness_WhenWindowsAccepts_ReportsTrue()
    {
        var settled = 0;

        Assert.True(WindowDpiHelper.RequestAwareness(requested: true, ref settled, () => true));
    }

    [Fact]
    public void RequestAwareness_AskedOnce_DoesNotAskAgain()
    {
        // Awareness cannot be taken back, so a second ask is worse than useless: it can only fail.
        var settled = 0;
        var asks = 0;

        Assert.True(WindowDpiHelper.RequestAwareness(requested: true, ref settled, () =>
            {
                asks++;
                return true;
            }));
        Assert.False(WindowDpiHelper.RequestAwareness(requested: true, ref settled, () =>
            {
                asks++;
                return true;
            }));
        Assert.Equal(1, asks);
    }

    [Fact]
    public void RequestAwareness_Declined_DoesNotAsk()
    {
        var settled = 0;
        var asks = 0;

        Assert.False(WindowDpiHelper.RequestAwareness(requested: false, ref settled, () =>
            {
                asks++;
                return true;
            }));
        Assert.Equal(0, asks);
    }

    /// <summary>
    /// An interactive size limit is stored as the DIP intent behind it and converted again when Windows asks for the tracking sizes, so a
    /// window moved to another scale keeps the size its application meant. The conversion back has to return the very pixel value it was
    /// given at that DPI: rounding up turns one of these round trips into a limit one pixel larger than the number that was set.
    /// </summary>
    [Theory]
    [InlineData(96u)]
    [InlineData(120u)]
    [InlineData(125u)]
    [InlineData(144u)]
    [InlineData(150u)]
    [InlineData(175u)]
    [InlineData(192u)]
    public void LimitToPixels_ReturnsThePixelValueItWasGivenAtThatDpi(uint dpi)
    {
        foreach (var pixels in new[] { 3, 7, 200, 321, 640, 1080, 4097 })
        {
            var stored = WindowDpiHelper.PixelToDip(pixels, dpi);

            Assert.Equal(pixels, WindowDpiHelper.LimitToPixels(stored, dpi));
        }
    }

    [Fact]
    public void LimitToPixels_AfterADpiChange_ScalesTheStoredIntent()
    {
        var stored = WindowDpiHelper.PixelToDip(640, 96u);

        Assert.Equal(960, WindowDpiHelper.LimitToPixels(stored, 144u));
    }

    [Fact]
    public void LimitToPixels_NoLimitStored_IsNull()
    {
        Assert.Null(WindowDpiHelper.LimitToPixels(null, 144u));
    }

    /// <summary>
    /// The one rounding rule behind every device-independent size an application writes down: nearest pixel,
    /// a halfway value away from zero. Rounding to nearest keeps a size set in DIP the size the window gets;
    /// rounding up would add a pixel to every axis at once, and truncating would take one away.
    /// </summary>
    [Theory]
    [InlineData(100d, 96u, 100)]
    [InlineData(400d, 120u, 500)]
    [InlineData(3d, 192u, 6)]
    [InlineData(0.5d, 96u, 1)] // exactly halfway: away from zero
    [InlineData(5d, 144u, 8)] // one DIP at 150% is 7.5px
    [InlineData(3.25d, 192u, 7)] // 6.5px on a 200% display
    [InlineData(800d, 0u, 800)] // a window with no DPI yet reads as the base scale
    public void RoundDipToPixels_RoundsToTheNearestPixelAwayFromZero(
        double dip,
        uint dpi,
        int expected
    ) => Assert.Equal(expected, WindowDpiHelper.RoundDipToPixels(dip, dpi));

    /// <summary>
    /// A limit written in pixels is stored as the DIP intent behind it at the DPI of that moment, so a window
    /// moved to another scale keeps the size its application meant. Reading it back on the display it was set
    /// on has to return the same pixel value — an approximation there would move the limit by a pixel each time
    /// the property is read and written.
    /// </summary>
    [Theory]
    [InlineData(96u)]
    [InlineData(120u)]
    [InlineData(144u)]
    [InlineData(150u)]
    [InlineData(192u)]
    public void ToLimitDip_RoundTripsToThePixelValueItWasGiven(uint dpi)
    {
        foreach (var pixels in new[] { 1, 8, 200, 640, 1920 })
        {
            var stored = Win32Window.ToLimitDip(pixels, dpi);

            Assert.Equal(pixels, WindowDpiHelper.RoundDipToPixels(stored!.Value, dpi));
        }
    }

    [Fact]
    public void ToLimitDip_NoLimit_IsNull()
    {
        Assert.Null(Win32Window.ToLimitDip(null, 144u));
    }
}
