using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests <see cref="WebViewColor"/> and the color chosen for the startup gap.
/// </summary>
/// <remarks>
/// The byte order is the risky part: WebView2's own color struct lists alpha first, while this one lists it last so that
/// <c>new WebViewColor(13, 21, 36)</c> reads like any other color. A conversion that copies fields in declaration order
/// would put red where alpha belongs and every app would get a transparent or black page background instead of the color it
/// asked for, so each channel is asserted by name rather than by position. </remarks>
public sealed class WebViewColorTests
{
    [Fact]
    public void Conversion_KeepsRedInRed() =>
        Assert.Equal((byte)13, new WebViewColor(13, 21, 36).ToCompositionColor().R);

    [Fact]
    public void Conversion_KeepsGreenInGreen() =>
        Assert.Equal((byte)21, new WebViewColor(13, 21, 36).ToCompositionColor().G);

    [Fact]
    public void Conversion_KeepsBlueInBlue() =>
        Assert.Equal((byte)36, new WebViewColor(13, 21, 36).ToCompositionColor().B);

    [Fact]
    public void Conversion_KeepsAlphaInAlpha() =>
        Assert.Equal((byte)200, new WebViewColor(13, 21, 36, 200).ToCompositionColor().A);

    [Fact]
    public void Defaults_FullAlphaWhenOmitted() =>
        Assert.Equal(byte.MaxValue, new WebViewColor(1, 2, 3).A);

    [Fact]
    public void Equality_ComparesBytesNotIdentity() =>
        Assert.Equal(new WebViewColor(13, 21, 36), new WebViewColor(13, 21, 36));

    [Fact]
    public void Inequality_DifferentAlphaIsDifferentColor() =>
        Assert.NotEqual(new WebViewColor(13, 21, 36), new WebViewColor(13, 21, 36, 128));

    [Fact]
    public void White_IsOpaqueWhite() =>
        Assert.Equal(new WebViewColor(255, 255, 255, 255), WebViewColor.White);

    [Fact]
    public void Conversion_VisualColorKeepsRedInRed() =>
        Assert.Equal((byte)13, new WebViewColor(13, 21, 36).ToVisualColor().R);

    [Fact]
    public void Conversion_VisualColorKeepsGreenInGreen() =>
        Assert.Equal((byte)21, new WebViewColor(13, 21, 36).ToVisualColor().G);

    [Fact]
    public void Conversion_VisualColorKeepsBlueInBlue() =>
        Assert.Equal((byte)36, new WebViewColor(13, 21, 36).ToVisualColor().B);

    [Fact]
    public void Conversion_VisualColorKeepsAlphaInAlpha() =>
        Assert.Equal((byte)200, new WebViewColor(13, 21, 36, 200).ToVisualColor().A);

    [Fact]
    public void Backdrop_DarkAppModeIsDarkGray() =>
        Assert.Equal(new WebViewColor(32, 32, 32), StartupBackdrop.FromAppsUseLightTheme(0));

    [Fact]
    public void Backdrop_LightAppModeIsWhite() =>
        Assert.Equal(WebViewColor.White, StartupBackdrop.FromAppsUseLightTheme(1));

    [Fact]
    public void Backdrop_MissingRegistryValueIsWhite() =>
        Assert.Equal(WebViewColor.White, StartupBackdrop.FromAppsUseLightTheme(null));

    [Fact]
    public void Backdrop_OpaqueRegardlessOfMode()
    {
        Assert.Equal(byte.MaxValue, StartupBackdrop.FromAppsUseLightTheme(0).A);
        Assert.Equal(byte.MaxValue, StartupBackdrop.FromAppsUseLightTheme(1).A);
    }
}
