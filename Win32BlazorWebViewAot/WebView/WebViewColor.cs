// A color an application can name for the parts of its window that are not drawn by the page.

namespace Win32BlazorWebViewAot;

/// <summary>
/// An 8-bit color, given as red, green and blue with alpha last and optional.
/// </summary>
/// <remarks>
/// WebView2's own color struct lists alpha first. Keeping it last here means <c>new WebViewColor(13, 21, 36)</c> reads the
/// way a color does in CSS and in every design tool, so the numbers line up with what was picked. The conversion is written
/// field by field for that reason — copying in declaration order would move red into alpha and turn the color transparent
/// or black.
/// </remarks>
public readonly record struct WebViewColor(byte R, byte G, byte B, byte A = 255)
{
    /// <summary>The color a light-themed Windows desktop gets behind a page that has not painted yet.</summary>
    public static readonly WebViewColor White = new(255, 255, 255);

    /// <summary>
    /// Rewrites this color into the shape WebView2 takes, moving alpha to the front without changing any channel's value.
    /// </summary>
    internal COREWEBVIEW2_COLOR ToCompositionColor() =>
        new()
        {
            A = A,
            R = R,
            G = G,
            B = B,
        };

    /// <summary>
    /// Rewrites this color into the shape Windows.UI.Composition takes for a solid brush. That struct lists alpha first and
    /// WebViewColor lists it last, so each channel is named rather than copied in order.
    /// </summary>
    internal Windows.UI.Color ToVisualColor() =>
        new()
        {
            A = A,
            R = R,
            G = G,
            B = B,
        };

    /// <summary>
    /// Returns the red, green and blue as <c>#RRGGBB</c>, which is how a color is written in a page's style sheet.
    /// </summary>
    public override string ToString() => $"#{R:x2}{G:x2}{B:x2}";
}
