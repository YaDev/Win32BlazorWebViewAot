using DirectN;
using DirectN.Extensions.Utilities; // MessageDecoder: the WM_* constants the library switches on
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the <see cref="MessageParameters"/> class of Win32BlazorWebViewAot: the layer that turns the packed halves of
/// <c>WPARAM</c>/<c>LPARAM</c> into coordinates and flags. Everything the window procedure believes about where the pointer
/// is comes through here, so a wrong shift is not a rounding detail — packing y by 32 instead of 16 made every pixel of a
/// native frame answer <c>HTNOWHERE</c>, and the window simply could not be resized.
/// </summary>
public sealed class MessageParametersTests
{
    [Fact]
    public void FromScreenPoint_PacksXInLowWordAndYInHighWord()
    {
        // Arrange: MAKELPARAM puts x in the low word and y in the high word of a 32-bit value.
        var point = new POINT(1234, 5678);

        // Act.
        var packed = MessageParameters.FromScreenPoint(point);

        // Assert: the packing itself, not just the round trip — y in the high word means bits 16..31 hold 5678.
        Assert.Equal(0x162E_04D2, (long)packed.Value & 0xFFFF_FFFF);
        Assert.Equal(point, MessageParameters.ToScreenPoint(packed));
    }

    [Theory]
    [InlineData(-8, -1)]
    [InlineData(-1, -1024)]
    [InlineData(-32768, 32767)]
    public void FromScreenPoint_RoundTripsNegativeCoordinates(int x, int y)
    {
        // Arrange: a monitor left or above the primary one produces negative screen coordinates.
        var point = new POINT(x, y);

        // Act / Assert.
        Assert.Equal(
            point,
            MessageParameters.ToScreenPoint(MessageParameters.FromScreenPoint(point))
        );
    }

    [Fact]
    public void ShortLow_SignExtendsTheLowWord()
    {
        // 0x8000 in the low word is -32767-1 read as a SHORT, which is what makes a coordinate negative rather than 32768.
        Assert.Equal(short.MinValue, MessageParameters.ShortLow(0x0001_8000));
    }

    [Fact]
    public void ShortHigh_SignExtendsTheHighWord()
    {
        // Bits 16..31 are the high word: 0xFFFF there reads as -1, not as 65535.
        Assert.Equal(-1, MessageParameters.ShortHigh(unchecked((nint)0x0000_0000_FFFF_0000)));
        Assert.Equal(120, MessageParameters.ShortHigh(0x0078_0000));
    }

    [Theory]
    [InlineData(0x0078_0000, 120)] // one notch away from the user
    [InlineData(0xFF88_0000, -120)] // one notch toward the user: the delta travels as a WORD, and (short)0xFF88 == -120
    [InlineData(0x0000_0009, 0)] // keys only — nothing in the high word
    public void WheelDelta_ReadsHighWordOfWParam(uint wParam, int expected) =>
        Assert.Equal(expected, MessageParameters.WheelDelta(new WPARAM { Value = wParam }));

    [Fact]
    public void KeyStates_ReadsLowWordOnly()
    {
        // MK_LBUTTON (0x1) with a wheel delta riding in the high word: the modifier mask must not pick it up.
        Assert.Equal(0x0009u, MessageParameters.KeyStates(new WPARAM { Value = 0x0078_0009 }));
    }

    [Fact]
    public void XButton_ReadsHighWordOfWParam()
    {
        // XBUTTON1 is 1, XBUTTON2 is 2 — the identifier lives in the high word of wParam.
        Assert.Equal(1, MessageParameters.XButton(new WPARAM { Value = 0x0001_0000 }));
    }

    [Fact]
    public void PointerId_ReadsLowWordOfWParam()
    {
        Assert.Equal(0x42u, MessageParameters.PointerId(new WPARAM { Value = 0x1234_0042 }));
    }

    [Fact]
    public void NewDpi_UnpacksTheDpiWords()
    {
        // WM_DPICHANGED carries the new DPI as two WORDs of wParam: x-axis in the low word, y-axis in the high one. Windows
        // reports the same value in both for a Windows app; they are DPI values (96/120/144/192), not a scale factor.
        var wParam = new WPARAM { Value = (168u << 16) | 144u };

        Assert.Equal((144, 168), MessageParameters.NewDpi(wParam));
    }

    [Theory]
    [InlineData(0u, false)] // SIZE_RESTORED
    [InlineData(1u, true)] // SIZE_MINIMIZED
    [InlineData(2u, false)]
    [InlineData(3u, false)] // SIZE_MAXHIDE must not read as either
    public void IsMinimizeSize_MatchesOnlySizeMinimized(uint wParam, bool expected) =>
        Assert.Equal(expected, MessageParameters.IsMinimizeSize(new WPARAM { Value = wParam }));

    [Theory]
    [InlineData(0u, false)]
    [InlineData(1u, false)]
    [InlineData(2u, true)] // SIZE_MAXIMIZED
    [InlineData(3u, false)]
    public void IsMaximizeSize_MatchesOnlySizeMaximized(uint wParam, bool expected) =>
        Assert.Equal(expected, MessageParameters.IsMaximizeSize(new WPARAM { Value = wParam }));

    [Theory]
    [InlineData(MessageDecoder.WM_LBUTTONDOWN)]
    [InlineData(MessageDecoder.WM_RBUTTONDOWN)]
    [InlineData(MessageDecoder.WM_MBUTTONDOWN)]
    [InlineData(MessageDecoder.WM_XBUTTONDOWN)]
    [InlineData(MessageDecoder.WM_LBUTTONDBLCLK)] // a double-click re-takes capture; it is not inherited from click one
    [InlineData(MessageDecoder.WM_RBUTTONDBLCLK)]
    [InlineData(MessageDecoder.WM_MBUTTONDBLCLK)]
    public void IsButtonDown_CountsDoubleClickAsAPress(uint message) =>
        Assert.True(MessageParameters.IsButtonDown(message));

    [Theory]
    [InlineData(MessageDecoder.WM_LBUTTONUP)]
    [InlineData(MessageDecoder.WM_RBUTTONUP)]
    [InlineData(MessageDecoder.WM_MBUTTONUP)]
    [InlineData(MessageDecoder.WM_XBUTTONUP)]
    public void IsButtonUp_MatchesReleaseHalfOnly(uint message) =>
        Assert.True(MessageParameters.IsButtonUp(message));

    [Theory]
    [InlineData(MessageDecoder.WM_LBUTTONDOWN)]
    [InlineData(MessageDecoder.WM_LBUTTONDBLCLK)]
    [InlineData(MessageDecoder.WM_MOUSEMOVE)]
    public void IsButtonUp_DoesNotMatchPressOrMove(uint message) =>
        Assert.False(MessageParameters.IsButtonUp(message));

    [Theory]
    [InlineData(MessageDecoder.WM_LBUTTONUP)]
    [InlineData(MessageDecoder.WM_MOUSEWHEEL)]
    public void IsButtonDown_DoesNotMatchReleaseOrWheel(uint message) =>
        Assert.False(MessageParameters.IsButtonDown(message));
}
