// A splash screen drawn by the window itself, so something is on screen before any browser exists.

using System;
using System.Runtime.InteropServices;
using DirectN;
using DirectN.Extensions.Utilities;
using Win32BlazorWebViewAot;
// Both DirectNAot and WebView2Aot expose a static `Functions` type, so the P/Invoke surface is aliased here exactly as the
// library does in its own GlobalUsings.cs.
using Native = DirectN.Functions;

namespace Win32BlazorWebViewAot.BlazorSplash;

/// <summary>
/// A small window that paints a logo while the main window's page is still loading.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here waits for WebView2. The window answers <c>WM_PAINT</c> with GDI calls, so its own pixels are ready as soon
/// as Windows has created it — which is the point: a first browser start takes hundreds of milliseconds, and this window
/// covers that time instead of leaving an empty desktop on screen.
/// </para>
/// <para>
/// The styles are written out instead of taken from <see cref="WindowStyles"/>, because a splash needs none of what those
/// carry:
/// </para>
/// <list type="bullet">
/// <item>
/// <description>
/// <c>WS_POPUP</c> — no caption and no frame. <see cref="WindowStyles.Borderless"/> keeps <c>WS_SYSMENU</c>,
/// <c>WS_MINIMIZEBOX</c> and <c>WS_MAXIMIZEBOX</c> so Alt+Space, taskbar jump lists and keyboard shortcuts keep working on
/// a window that draws its own title bar. Windows then also draws its own close button in the top-right corner — over
/// whatever this window paints. A splash has nothing to minimize or maximize, so those bits are left out.
/// </description>
/// </item>
/// <item>
/// <description>
/// <c>WS_EX_TOOLWINDOW</c> — no taskbar button and no Alt+Tab entry for a window that lives for one second.
/// </description>
/// </item>
/// <item>
/// <description>
/// <c>WS_EX_LAYERED</c>, paired with the color key below. The default <see cref="WindowStyles.Composition"/> instead passes
/// <c>WS_EX_NOREDIRECTIONBITMAP</c>, which tells Windows that the pixels come from a composition visual and that anything
/// drawn to the device context may be thrown away — right for a web view, wrong for painting.
/// </description>
/// </item>
/// </list>
/// </remarks>
internal sealed class SplashWindow : Win32Window
{
    // GDI writes color only: the alpha byte of every pixel it paints stays zero, and DWM reads that byte. A window painted
    // this way is blended into whatever sits behind it — a dark background lands as a faint tint, text looks like a
    // reflection. A layered window with a color key fixes that without per-pixel alpha: every pixel that is not the key color
    // is opaque, and this splash never paints the key anywhere.
    private const uint KeyRgb = 0x010203;

    /// <summary>Creates the window and hands Windows its color key — before anything is shown.</summary>
    /// <param name="title">The caption of the window.</param>
    public SplashWindow(string title)
        : base(
            title,
            WINDOW_STYLE.WS_POPUP,
            WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_LAYERED
        )
    {
        // The key is set here rather than in Program.cs because a layered window has no attributes at all until some call gives
        // it one: marking the window layered and stopping there leaves the splash invisible.
        _ = Native.SetLayeredWindowAttributes(
            Handle,
            KeyRgb,
            0,
            LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_COLORKEY
        );
    }

    // The page's own palette (wwwroot/css/app.css), so the handoff to the page changes nothing but content. A COLORREF
    // holds blue first, which is why RGB(27, 29, 32) is written 0x201D1B here.
    private const uint BackgroundRgb = 0x00201D1B; // --bg #1b1d20
    private const uint TitleRgb = 0x00F7F5F4; // --ink #f4f5f7
    private const uint NoteRgb = 0x00B8ADA3; // --muted #a3adb8
    private const uint AccentRgb = 0x00FFC24C; // --accent #4cc2ff

    /// <summary>Draws the splash. Every other message is left to Windows and to the base window.</summary>
    protected override bool TryHandleMessage(
        uint message,
        WPARAM wParam,
        LPARAM lParam,
        out LRESULT result
    )
    {
        // The window class carries no background brush, so erasing is left to us: filling here means the first frame on screen
        // is already the splash instead of an empty surface. Returning 1 tells Windows not to erase it again.
        if (message == MessageDecoder.WM_ERASEBKGND)
        {
            Fill(new HDC((nint)wParam.Value), ClientRect, BackgroundRgb);
            result = 1;
            return true;
        }

        if (message != MessageDecoder.WM_PAINT)
        {
            return base.TryHandleMessage(message, wParam, lParam, out result);
        }

        Paint();
        result = 0;
        return true;
    }

    private void Paint()
    {
        var deviceContext = Native.BeginPaint(Handle, out PAINTSTRUCT paint);
        try
        {
            var area = ClientRect;
            Fill(deviceContext, area, BackgroundRgb);

            // The block is placed in DIPs and multiplied by this window's DPI (96 at 100 %), so it keeps the same physical size on a
            // display set to 150 %.
            var scale = Dpi / 96.0;
            int Px(double dips) => (int)Math.Round(dips * scale);

            var middleX = (area.left + area.right) / 2;
            var middleY = area.top + (area.Height / 2);

            // A short rule in the accent color, so the window reads as an application rather than as an empty box.
            Fill(
                deviceContext,
                new RECT(middleX - Px(30), middleY - Px(58), middleX + Px(30), middleY - Px(54)),
                AccentRgb
            );

            DrawLine(
                deviceContext,
                Title,
                Px(26),
                600,
                TitleRgb,
                new RECT(area.left, middleY - Px(46), area.right, middleY - Px(4))
            );
            DrawLine(
                deviceContext,
                "Waiting for the page to load…",
                Px(13),
                400,
                NoteRgb,
                new RECT(area.left, middleY + Px(6), area.right, middleY + Px(32))
            );
        }
        finally
        {
            _ = Native.EndPaint(Handle, in paint);
        }
    }

    /// <summary>Fills a rectangle with one solid color.</summary>
    private static void Fill(HDC deviceContext, RECT area, COLORREF color)
    {
        var brush = Native.CreateSolidBrush(color);
        try
        {
            _ = Native.FillRect(deviceContext, in area, brush);
        }
        finally
        {
            _ = Native.DeleteObject(new HGDIOBJ(brush.Value));
        }
    }

    /// <summary>Draws one centered line of text inside the band it is given.</summary>
    /// <param name="deviceContext">The device context <c>BeginPaint</c> handed out.</param>
    /// <param name="text">The text to draw.</param>
    /// <param name="emHeight">Text height in pixels, already scaled for the window's DPI.</param>
    /// <param name="weight">Font weight — 400 regular, 600 semibold.</param>
    /// <param name="color">Text color.</param>
    /// <param name="band">Where to draw: full width, one line tall.</param>
    private static void DrawLine(
        HDC deviceContext,
        string text,
        int emHeight,
        int weight,
        COLORREF color,
        RECT band
    )
    {
        var logFont = new LOGFONTW
        {
            // Negative asks for the letter height itself instead of that height plus the space above and below it.
            lfHeight = -emHeight,
            lfWeight = weight,
            lfCharSet = FONT_CHARSET.DEFAULT_CHARSET,
            lfQuality = FONT_QUALITY.CLEARTYPE_QUALITY,

            // The face name is a 32-character buffer inside the struct; assigning a string writes it and leaves the rest zero.
            lfFaceName = "Segoe UI",
        };

        var font = Native.CreateFontIndirectW(in logFont);
        var previous = Native.SelectObject(deviceContext, new HGDIOBJ(font.Value));
        try
        {
            _ = Native.SetTextColor(deviceContext, color);

            // 1 is TRANSPARENT: keep the pixels behind the letters instead of painting a box in the background color first.
            _ = Native.SetBkMode(deviceContext, 1);

            // A copy in unmanaged memory, so nothing has to be pinned: the text stays put even if the garbage collector moves
            // the string while Windows reads it.
            var buffer = Marshal.StringToHGlobalUni(text);
            try
            {
                _ = Native.DrawTextW(
                    deviceContext,
                    new PWSTR(buffer),
                    text.Length,
                    ref band,
                    DRAW_TEXT_FORMAT.DT_CENTER
                        | DRAW_TEXT_FORMAT.DT_SINGLELINE
                        | DRAW_TEXT_FORMAT.DT_VCENTER
                );
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            _ = Native.SelectObject(deviceContext, previous);
            _ = Native.DeleteObject(new HGDIOBJ(font.Value));
        }
    }
}
