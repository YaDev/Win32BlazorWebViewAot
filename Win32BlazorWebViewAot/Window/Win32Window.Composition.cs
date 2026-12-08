namespace Win32BlazorWebViewAot;

/// <summary>
/// The composition surface: attaching the WebView host, ownership of its per-window resources, and DPI changes forwarded to it. Add new composition plumbing here.
/// </summary>
public partial class Win32Window
{
    /// <summary>
    /// Attaches the composition surface and WebView host that renders into this window. Called once, before
    /// <see cref="Show"/>; the window then keeps the visual sized to the client area.
    /// </summary>
    internal void AttachComposition(CompositionWebViewHost host)
    {
        _composition = host ?? throw new ArgumentNullException(nameof(host));
    }

    /// <summary>
    /// Whether <paramref name="host"/> is still the composition surface of this window. A per-HWND resource such as the OLE
    /// drop registration belongs to whichever host holds it now, so an older one must leave it alone when it retires.
    /// </summary>
    internal bool IsAttachedComposition(CompositionWebViewHost host) =>
        ReferenceEquals(_composition, host);

    /// <summary>
    /// Called after a <c>WM_DPICHANGED</c> was applied. The default resizes the visual and re-runs hit-test math.
    /// </summary>
    /// <param name="newDpi">The new DPI of the window.</param>
    protected virtual void OnDpiChanged(uint newDpi) => _composition?.Resize(ClientRect);

    private unsafe void HandleDpiChanged(WPARAM wParam, LPARAM lParam)
    {
        Dpi = (uint)MessageParameters.NewDpi(wParam).X;

        // Windows proposes a window rectangle scaled for the new DPI: the visual size is what survives, so the pixel values grow. Honour it.
        var suggested = Unsafe.Read<RECT>((void*)lParam.Value);
        _ = Native.SetWindowPos(
            Handle,
            HWND.Null,
            suggested.left,
            suggested.top,
            suggested.Width,
            suggested.Height,
            SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED
        );

        // The icon sizes come from the display metrics, so a window that moved to another scale is showing bitmaps built for the old one.
        ApplyIcon();

        OnDpiChanged(Dpi);
    }
}
