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
/// A small borderless window that paints a logo while the main window's page is still loading.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here waits for WebView2. The window answers <c>WM_PAINT</c> with GDI calls, so its own pixels are ready as soon
/// as Windows has created it — which is the point: a first browser start takes hundreds of milliseconds, and this window
/// covers that time instead of leaving an empty desktop on screen.
/// </para>
/// <para>
/// The extended style is named rather than left at its default. <see cref="WindowStyles.Composition"/> passes
/// <c>WS_EX_NOREDIRECTIONBITMAP</c>, which tells Windows a window's pixels come from a composition visual and that anything
/// drawn to the device context may be thrown away — right for a web view, wrong for painting. Here it is
/// <c>WS_EX_TOOLWINDOW</c>: no taskbar button and no Alt+Tab entry for a window that lives for one second.
/// </para>
/// </remarks>
internal sealed class SplashWindow(string title)
	: Win32Window(title, WindowStyles.Borderless, WINDOW_EX_STYLE.WS_EX_TOOLWINDOW)
{
	// The page's own palette (wwwroot/css/app.css), so the handoff to the page changes nothing but content. A COLORREF
	// holds blue first, which is why RGB(27, 29, 32) is written 0x201D1B here.
	private const uint BackgroundRgb = 0x00201D1B; // --bg #1b1d20
	private const uint TitleRgb = 0x00F7F5F4;      // --ink #f4f5f7
	private const uint NoteRgb = 0x00B8ADA3;       // --muted #a3adb8
	private const uint AccentRgb = 0x00FFC24C;     // --accent #4cc2ff

	/// <summary>Draws the splash. Every other message is left to Windows and to the base window.</summary>
	protected override bool TryHandleMessage(uint message, WPARAM wParam, LPARAM lParam, out LRESULT result)
	{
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
			Fill(deviceContext, new RECT(middleX - Px(28), middleY - Px(58), middleX + Px(28), middleY - Px(55)), AccentRgb);

			DrawLine(deviceContext, Title, Px(26), 600, TitleRgb,
				new RECT(area.left, middleY - Px(46), area.right, middleY - Px(6)));
			DrawLine(deviceContext, "Waiting for the page to load…", Px(12), 400, NoteRgb,
				new RECT(area.left, middleY + Px(2), area.right, middleY + Px(26)));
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
	private static void DrawLine(HDC deviceContext, string text, int emHeight, int weight, COLORREF color, RECT band)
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
				_ = Native.DrawTextW(deviceContext, new PWSTR(buffer), text.Length, ref band,
					DRAW_TEXT_FORMAT.DT_CENTER | DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_VCENTER);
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
