namespace Win32BlazorWebViewAot;

/// <summary>
/// One settings callback, held as a service so every view picks it up. Registering each callback separately is what lets
/// <see cref="IWin32BlazorWebViewAotBuilder.ConfigureWebView2Settings"/> be called more than once and in any order
/// relative to the application's own <see cref="WebView2Settings"/> registration.
/// </summary>
internal sealed class WebView2SettingsCallback(Action<WebView2Settings> configure)
{
    /// <summary>Applies this callback's changes to one view's settings.</summary>
    public Action<WebView2Settings> Configure { get; } =
        configure ?? throw new ArgumentNullException(nameof(configure));
}
