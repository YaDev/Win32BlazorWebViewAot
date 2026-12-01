using Microsoft.Extensions.Logging;

namespace Win32BlazorWebViewAot
{
	/// <summary>
	/// Answers browser requests for the application's own origin out of Blazor's static content, with no HTTP server.
	/// </summary>
	internal sealed class WebView2ResourceHandler(WebView2AotBlazorManager manager, IComObject<ICoreWebView2Environment> environment, ILogger logger)
	{
		private readonly WebView2AotBlazorManager _manager = manager;
		private readonly IComObject<ICoreWebView2Environment> _environment = environment;
		private readonly ILogger _logger = logger;

		/// <summary>
		/// Asks the browser to route this application's own requests through <see cref="Handle"/>. Scoped to the origin rather than
		/// "*": a page that loads a font, an image or an API call from somewhere else has no reason to cross into managed code on its
		/// way out, and every request that does arrive is one this handler can only refuse.
		/// </summary>
		public static void RegisterFilter(IComObject<ICoreWebView2> webView, Uri appOrigin) =>
			webView.AddWebResourceRequestedFilter(BuildRequestFilter(appOrigin), COREWEBVIEW2_WEB_RESOURCE_CONTEXT.COREWEBVIEW2_WEB_RESOURCE_CONTEXT_ALL);

		/// <summary>
		/// The URI pattern for <paramref name="appOrigin"/>: scheme, host and port, then everything below them. WebView2 matches the
		/// pattern against whole request URIs, so the trailing wildcard is what keeps <c>https://0.0.0.1/</c> covering its own paths.
		/// Internal so a test can read the pattern without starting a browser.
		/// </summary>
		internal static string BuildRequestFilter(Uri appOrigin) =>
			appOrigin.GetLeftPart(UriPartial.Authority) + "/*";

		/// <summary>
		/// Serves one request. Returns without touching the response when Blazor has nothing for the URI, which lets the
		/// browser handle it normally (a real network URL, for instance).
		/// </summary>
		public void Handle(ICoreWebView2WebResourceRequestedEventArgs eventArgs)
		{
			// The resource context is why the browser asked: a document request may fall back to the host page (client
			// routing), a fetch or an image must never do that.
			var context = eventArgs.ResourceContext;
			var allowHostPageFallback =
				context == COREWEBVIEW2_WEB_RESOURCE_CONTEXT.COREWEBVIEW2_WEB_RESOURCE_CONTEXT_DOCUMENT ||
				context == COREWEBVIEW2_WEB_RESOURCE_CONTEXT.COREWEBVIEW2_WEB_RESOURCE_CONTEXT_OTHER;

			using var request = eventArgs.Request;
			var rawUri = request?.Uri;
			var requestUri = QueryStringHelper.RemovePossibleQueryString(rawUri);

			_logger.HandlingWebRequest(requestUri);

			if (!_manager.TryGetResponse(requestUri!, allowHostPageFallback, out var statusCode, out var statusMessage, out var content, out var headers))
			{
				// A request we hold nothing for is a request for somebody else's origin: inside this app's own origin the content
				// provider always answers, with its own 404 page when there is no file. So this is not a failure worth a Warning —
				// it is the browser fetching something that was never ours to serve.
				_logger.RequestOutsideAppOrigin(requestUri);
				return;
			}

			var headerString = string.Join("\r\n", headers.Select(kvp => $"{kvp.Key}: {kvp.Value}"));

			// The browser wraps whatever it is handed in an IStream and seeks it before reading, so the stream that leaves here
			// has to answer Seek — and it has to stop holding anything open. Answering from memory does both: every asset of a
			// desktop app is small, and copying it closes the file or resource handle now instead of whenever the browser gets
			// around to releasing the IStream, which may be never if the page stops asking.
			var contentStream = new ManagedIStream(MakeSeekable(content), owned: true);

			_logger.ResponseContentBeingSent(requestUri, statusCode);

			using var reasonPhrase = new Pwstr(statusMessage);
			using var headersValue = new Pwstr(headerString);
			_environment.Object.CreateWebResourceResponse(contentStream, statusCode, reasonPhrase, headersValue, out var responseNative).ThrowOnError();

			using var response = new ComObject<ICoreWebView2WebResourceResponse>(responseNative);
			eventArgs.put_Response(response.Object).ThrowOnError();
		}

		/// <summary>
		/// Copies <paramref name="content"/> into memory, closing it in the process, and returns the copy — which the browser
		/// can seek, rewind and hold for as long as it likes without keeping anything of ours open. Internal so the lifetime
		/// harness can watch the source handle without starting a browser.
		/// </summary>
		internal static Stream MakeSeekable(Stream content)
		{
			using (content)
			{
				// Sized up front where the length is known: a file or an embedded resource always states its size, and copying into
				// a buffer that already fits it means one write instead of a series of reallocations inside the browser's callback.
				var buffer = TryGetContentLength(content, out var length) ? new MemoryStream(length) : new MemoryStream();
				content.CopyTo(buffer);
				buffer.Position = 0;
				return buffer;
			}
		}

		/// <summary>
		/// The size to allocate, or false for the content that cannot say — a stream from a network source throws on
		/// <see cref="Stream.Length"/>, and an unknown size is no reason to refuse to serve it.
		/// </summary>
		private static bool TryGetContentLength(Stream content, out int length)
		{
			try
			{
				if (content.Length > int.MaxValue)
				{
					length = 0;
					return false;
				}

				length = (int)content.Length;
				return true;
			}
			catch (NotSupportedException)
			{
				length = 0;
				return false;
			}
		}
	}
}
