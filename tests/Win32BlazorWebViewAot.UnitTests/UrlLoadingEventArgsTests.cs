using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the default navigation policy of <see cref="UrlLoadingEventArgs"/>: the app's own origin stays in the WebView,
/// everything else is handed to an external browser. The security-relevant half is that a scheme which is not http or https —
/// <c>file:</c>, <c>data:</c>, a registered protocol handler — is never internal, because rendering such content inside this
/// app's window would run it with the app's own privileges and its JS interop bridge.
/// </summary>
public sealed class UrlLoadingEventArgsTests
{
    private readonly Uri _app = new("http://0.0.0.1:8080/index.html");

    /// <summary>The schemes the shipped settings allow out to the OS browser.</summary>
    private static readonly string[] BrowserSchemes = ["http", "https"];

    [Fact]
    public void CreateWithDefaultLoadingStrategy_SameHostHttp_StaysInWebView() =>
        Assert.Equal(
            UrlLoadingStrategy.OpenInWebView,
            UrlLoadingEventArgs
                .CreateWithDefaultLoadingStrategy(new Uri("http://0.0.0.1:8080/other.js"), _app)
                .UrlLoadingStrategy
        );

    [Fact]
    public void CreateWithDefaultLoadingStrategy_HttpsSameOrigin_StaysInWebView() =>
        Assert.Equal(
            UrlLoadingStrategy.OpenInWebView,
            UrlLoadingEventArgs
                .CreateWithDefaultLoadingStrategy(
                    new Uri("https://0.0.0.1:8080/other.js"),
                    new Uri("https://0.0.0.1:8080/index.html")
                )
                .UrlLoadingStrategy
        );

    [Fact]
    public void CreateWithDefaultLoadingStrategy_SameHostAndPortOtherScheme_LeavesApp()
    {
        // Scheme is part of an origin, so http and https on one host and port are two servers as far as this policy is concerned.
        Assert.Equal(
            UrlLoadingStrategy.OpenExternally,
            UrlLoadingEventArgs
                .CreateWithDefaultLoadingStrategy(new Uri("https://0.0.0.1:8080/other.js"), _app)
                .UrlLoadingStrategy
        );
    }

    [Fact]
    public void CreateWithDefaultLoadingStrategy_DifferentHost_LeavesApp() =>
        Assert.Equal(
            UrlLoadingStrategy.OpenExternally,
            UrlLoadingEventArgs
                .CreateWithDefaultLoadingStrategy(new Uri("https://example.com/"), _app)
                .UrlLoadingStrategy
        );

    [Theory]
    [InlineData("file:///C:/x.html")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("ms-msdt://payload/")]
    [InlineData("myapp://0.0.0.1/payload")] // same authority as the app, foreign scheme: still not internal
    [InlineData("file://0.0.0.1/C:/x.html")]
    public void CreateWithDefaultLoadingStrategy_NonHttpScheme_LeavesApp(string url) =>
        Assert.Equal(
            UrlLoadingStrategy.OpenExternally,
            UrlLoadingEventArgs
                .CreateWithDefaultLoadingStrategy(new Uri(url), _app)
                .UrlLoadingStrategy
        );

    [Fact]
    public void CreateWithDefaultLoadingStrategy_RelativeUri_IsInternal()
    {
        // A relative URI has no Scheme to inspect — asking for one throws — yet it resolves against the app's own page.
        var args = UrlLoadingEventArgs.CreateWithDefaultLoadingStrategy(
            new Uri("app/main.css", UriKind.Relative),
            _app
        );

        Assert.Equal(UrlLoadingStrategy.OpenInWebView, args.UrlLoadingStrategy);
    }

    /// <summary>
    /// "Internal" means this app's own origin, and an origin is scheme plus host plus port. Comparing hosts alone called a
    /// different service on the same machine internal — <c>http://0.0.0.1:8080/</c> rendered inside an app served on
    /// <c>http://0.0.0.1/</c>, with this app's interop bridge reachable from its page.
    /// </summary>
    [Fact]
    public void CreateWithDefaultLoadingStrategy_SameHostDifferentPort_LeavesApp()
    {
        var app = new Uri("http://0.0.0.1/");

        Assert.Equal(
            UrlLoadingStrategy.OpenExternally,
            UrlLoadingEventArgs
                .CreateWithDefaultLoadingStrategy(new Uri("http://0.0.0.1:8080/page.html"), app)
                .UrlLoadingStrategy
        );
    }

    [Fact]
    public void CreateWithDefaultLoadingStrategy_AppOnAPort_HostWithoutOneLeavesApp()
    {
        // The other direction: the bare host is a different server whenever the app was given one with a port.
        Assert.Equal(
            UrlLoadingStrategy.OpenExternally,
            UrlLoadingEventArgs
                .CreateWithDefaultLoadingStrategy(new Uri("http://0.0.0.1/other.js"), _app)
                .UrlLoadingStrategy
        );
    }

    [Theory]
    [InlineData("https://localhost:443/app", "https://localhost/page.html")]
    [InlineData("http://localhost:80/app", "http://localhost/page.html")]
    public void CreateWithDefaultLoadingStrategy_DefaultPortWrittenOut_StaysInWebView(
        string appUrl,
        string targetUrl
    )
    {
        // Writing the scheme's default port is the same origin, because Uri drops it — the comparison has to agree.
        Assert.Equal(
            UrlLoadingStrategy.OpenInWebView,
            UrlLoadingEventArgs
                .CreateWithDefaultLoadingStrategy(new Uri(targetUrl), new Uri(appUrl))
                .UrlLoadingStrategy
        );
    }

    /// <summary>
    /// The target an accepted external navigation turns into. It reaches <c>ShellExecute</c>, which parses the string again, so the
    /// escaped form is the one naming the intended target: <see cref="Uri.ToString"/> decodes <c>%20</c> and <c>%25</c>, and a
    /// decoded copy points somewhere else. A relative URI has no scheme to check — reading it throws — and nothing to resolve against.
    /// </summary>
    [Theory]
    [InlineData("https://example.com/a%20b?q=x%20z#frag")]
    [InlineData("https://example.com/100%25")]
    public void TryGetExternalLaunchTarget_AllowedScheme_KeepsTheEscapedForm(string url)
    {
        Assert.True(
            WebView2NavigationHandler.TryGetExternalLaunchTarget(
                new Uri(url),
                BrowserSchemes,
                out var target
            )
        );

        Assert.Equal(url, target);
    }

    [Theory]
    [InlineData("file:///C:/Windows/system.ini")]
    [InlineData("search-ms:query=credentials")]
    [InlineData("cmd:///c pause")]
    public void TryGetExternalLaunchTarget_SchemeOffTheAllowList_HasNoTarget(string url) =>
        Assert.False(
            WebView2NavigationHandler.TryGetExternalLaunchTarget(
                new Uri(url),
                BrowserSchemes,
                out _
            )
        );

    [Fact]
    public void TryGetExternalLaunchTarget_RelativeUri_HasNoTarget()
    {
        // Before the scheme check, because the scheme check is what would throw here.
        Assert.False(
            WebView2NavigationHandler.TryGetExternalLaunchTarget(
                new Uri("pages/report.html", UriKind.Relative),
                BrowserSchemes,
                out var target
            )
        );

        Assert.Null(target);
    }

    [Fact]
    public void Constructor_NullUrl_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new UrlLoadingEventArgs(null!));
}
