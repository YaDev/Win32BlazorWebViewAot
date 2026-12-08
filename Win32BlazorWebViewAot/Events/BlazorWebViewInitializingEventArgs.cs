using DirectN.Extensions.Com;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Lets the application configure WebView2 before the browser is created.
/// </summary>
public sealed class BlazorWebViewInitializingEventArgs
{
    private WebView2Settings _settings;

    /// <summary>
    /// Creates arguments carrying a fresh <see cref="WebView2Settings"/>, which is what an application raising the event itself
    /// wants; the library hands each view its copy of the registered instance instead.
    /// </summary>
    public BlazorWebViewInitializingEventArgs()
        : this(new WebView2Settings()) { }

    internal BlazorWebViewInitializingEventArgs(WebView2Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <summary>
    /// The browser settings for THIS view, already a copy of the instance registered in dependency injection. Change what you
    /// want changed here and it affects this window only; assign a whole <see cref="WebView2Settings"/> of your own to replace them.
    /// </summary>
    /// <remarks>
    /// The library applies whatever this holds once the browser exists, so edits made in this handler are not overwritten. Values
    /// set on the registered instance stay the starting point for every other window — writing there would be a process-wide change.
    /// </remarks>
    /// <exception cref="ArgumentNullException">An assignment of <see langword="null"/>: startup dereferences these
    /// settings, so failing there would say nothing about the assignment that left them out.</exception>
    public WebView2Settings Settings
    {
        get => _settings;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _settings = value;
        }
    }

    /// <summary>
    /// Where WebView2 keeps its profile (cache, cookies). Defaults to <c>%LocalAppData%\&lt;app&gt;.WebView2</c>,
    /// because the default location under the app directory is not writable when installed to Program Files.
    /// </summary>
    public string? UserDataFolder { get; set; }

    /// <summary>A fixed-version browser folder to run from, or <see langword="null"/> for the system-installed
    /// Microsoft Edge WebView2 Runtime.</summary>
    public string? BrowserExecutableFolder { get; set; }

    /// <summary>Additional environment options, or <see langword="null"/>.</summary>
    public IComObject<ICoreWebView2EnvironmentOptions>? EnvironmentOptions { get; set; }

    /// <summary>
    /// An environment the application created itself. When set it wins over the folder/options above and the view does
    /// not dispose it: the caller owns its lifetime.
    /// </summary>
    public IComObject<ICoreWebView2Environment>? CoreWebView2Environment { get; set; }
}
