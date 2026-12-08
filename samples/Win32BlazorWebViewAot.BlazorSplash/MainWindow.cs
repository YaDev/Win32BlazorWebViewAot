// The window that hosts the page, with one extra duty: take away the splash screen when it appears.

using Win32BlazorWebViewAot;

namespace Win32BlazorWebViewAot.BlazorSplash;

/// <summary>
/// A borderless web view window that closes a splash screen at the moment it comes on screen.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="BlazorWebViewWindow.HideUntilReady"/> holds this window back until its page has loaded, and the reveal is an
/// ordinary <see cref="Win32Window.Show"/> call. Overriding <see cref="Win32Window.OnVisibilityChanged"/> is how a subclass
/// learns about it — there is no visibility event on a window, and the override also covers a window shown by hand instead.
/// </para>
/// <para>
/// Both changes land inside one pass of the message loop: this window is up before the splash is destroyed, so nothing
/// empty shows between them.
/// </para>
/// </remarks>
internal sealed class MainWindow(string title) : BorderlessBlazorWebViewWindow(title)
{
    /// <summary>The window to close on the first reveal. Leaving it unset means this window has no splash.</summary>
    public Win32Window? Splash { get; init; }

    protected override void OnVisibilityChanged(bool isVisible)
    {
        base.OnVisibilityChanged(isVisible);

        if (isVisible)
        {
            Splash?.Close();
        }
    }
}
