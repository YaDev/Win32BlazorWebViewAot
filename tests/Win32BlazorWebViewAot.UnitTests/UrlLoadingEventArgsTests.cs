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

	[Fact]
	public void CreateWithDefaultLoadingStrategy_SameHostHttp_StaysInWebView() =>
		Assert.Equal(UrlLoadingStrategy.OpenInWebView,
			UrlLoadingEventArgs.CreateWithDefaultLoadingStrategy(new Uri("http://0.0.0.1:8080/other.js"), _app).UrlLoadingStrategy);

	[Fact]
	public void CreateWithDefaultLoadingStrategy_HttpsSameHost_StaysInWebView() =>
		Assert.Equal(UrlLoadingStrategy.OpenInWebView,
			UrlLoadingEventArgs.CreateWithDefaultLoadingStrategy(new Uri("https://0.0.0.1:8080/other.js"), _app).UrlLoadingStrategy);

	[Fact]
	public void CreateWithDefaultLoadingStrategy_DifferentHost_LeavesApp() =>
		Assert.Equal(UrlLoadingStrategy.OpenExternally,
			UrlLoadingEventArgs.CreateWithDefaultLoadingStrategy(new Uri("https://example.com/"), _app).UrlLoadingStrategy);

	[Theory]
	[InlineData("file:///C:/x.html")]
	[InlineData("data:text/html,<script>alert(1)</script>")]
	[InlineData("ms-msdt://payload/")]
	[InlineData("myapp://0.0.0.1/payload")]   // same authority as the app, foreign scheme: still not internal
	[InlineData("file://0.0.0.1/C:/x.html")]
	public void CreateWithDefaultLoadingStrategy_NonHttpScheme_LeavesApp(string url) =>
		Assert.Equal(UrlLoadingStrategy.OpenExternally,
			UrlLoadingEventArgs.CreateWithDefaultLoadingStrategy(new Uri(url), _app).UrlLoadingStrategy);

	[Fact]
	public void CreateWithDefaultLoadingStrategy_RelativeUri_IsInternal()
	{
		// A relative URI has no Scheme to inspect — asking for one throws — yet it resolves against the app's own page.
		var args = UrlLoadingEventArgs.CreateWithDefaultLoadingStrategy(new Uri("app/main.css", UriKind.Relative), _app);

		Assert.Equal(UrlLoadingStrategy.OpenInWebView, args.UrlLoadingStrategy);
	}

	[Fact]
	public void Constructor_NullUrl_Throws() =>
		Assert.Throws<ArgumentNullException>(() => new UrlLoadingEventArgs(null!));
}
