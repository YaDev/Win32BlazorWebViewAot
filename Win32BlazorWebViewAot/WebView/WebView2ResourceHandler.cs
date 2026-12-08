using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Answers browser requests for the application's own origin out of Blazor's static content, with no HTTP server.
/// </summary>
internal sealed class WebView2ResourceHandler(
    WebView2AotBlazorManager manager,
    IComObject<ICoreWebView2Environment> environment,
    ILogger logger,
    Win32Dispatcher? dispatcher
)
{
    /// <summary>
    /// The largest response copied inside the request callback. Below it a deferral costs more than the copy; above it the copy
    /// holds the pump, so input and paint wait for it. Internal so a test can name the boundary instead of guessing it.
    /// </summary>
    internal const long InMemoryCopyThresholdBytes = 1024 * 1024;

    /// <summary>
    /// The largest slice worth copying before answering. Above it the copy is the memory: a media element asking for
    /// <c>bytes=0-</c> on a large asset would otherwise buffer the whole file in the large object heap, and a window over
    /// the source answers just as well. Internal so tests and the lifetime harness can name the boundary rather than guess.
    /// </summary>
    internal const long MaxInMemoryCopyBytes = 8 * 1024 * 1024;

    /// <summary>Read block for content copies — the same size <see cref="Stream.CopyTo(Stream)"/> uses.</summary>
    private const int CopyBlockBytes = 81920;

    private readonly WebView2AotBlazorManager _manager = manager;
    private readonly IComObject<ICoreWebView2Environment> _environment = environment;
    private readonly ILogger _logger = logger;
    private readonly Win32Dispatcher? _dispatcher = dispatcher;

    /// <summary>
    /// The stream to answer with: a copy of the slice below <see cref="MaxInMemoryCopyBytes"/>, a window over the source
    /// above it. Either result owns <paramref name="content"/>.
    /// </summary>
    internal static Stream ServeRange(Stream content, long start, long length)
    {
        // A negative length means "to the end" on a stream that cannot state its size, so there is no window to compute and the
        // copy is the only answer. It falls in this branch by being small.
        if (length <= MaxInMemoryCopyBytes)
        {
            return CopyRange(content, start, length);
        }

        return new BoundedRangeStream(content, start, length);
    }

    /// <summary>
    /// Asks the browser to route this application's own requests through <see cref="Handle"/>. Scoped to the origin rather than
    /// "*": a page that loads a font, an image or an API call from somewhere else has no reason to cross into managed code on its
    /// way out, and every request that does arrive is one this handler can only refuse.
    /// </summary>
    public static void RegisterFilter(IComObject<ICoreWebView2> webView, Uri appOrigin) =>
        webView.AddWebResourceRequestedFilter(
            BuildRequestFilter(appOrigin),
            COREWEBVIEW2_WEB_RESOURCE_CONTEXT.COREWEBVIEW2_WEB_RESOURCE_CONTEXT_ALL
        );

    /// <summary>
    /// The URI pattern for <paramref name="appOrigin"/>: scheme, host and port, then everything below them. WebView2 matches the
    /// pattern against whole request URIs, so the trailing wildcard is what keeps <c>https://0.0.0.1/</c> covering its own paths.
    /// Internal so a test can read the pattern without starting a browser.
    /// </summary>
    internal static string BuildRequestFilter(Uri appOrigin) =>
        appOrigin.GetLeftPart(UriPartial.Authority) + "/*";

    /// <summary>
    /// Serves one request. Returns without touching the response when Blazor has nothing for the URI, which lets the
    /// browser handle it normally (a real network URL, for instance). A response above
    /// <see cref="InMemoryCopyThresholdBytes"/> is answered through a deferral with the work off this thread, and one above
    /// <see cref="MaxInMemoryCopyBytes"/> is streamed through a window instead of copied.
    /// </summary>
    public void Handle(ICoreWebView2WebResourceRequestedEventArgs eventArgs)
    {
        // The resource context is why the browser asked: a document request may fall back to the host page (client
        // routing), a fetch or an image must never do that.
        var context = eventArgs.ResourceContext;
        var allowHostPageFallback =
            context == COREWEBVIEW2_WEB_RESOURCE_CONTEXT.COREWEBVIEW2_WEB_RESOURCE_CONTEXT_DOCUMENT
            || context == COREWEBVIEW2_WEB_RESOURCE_CONTEXT.COREWEBVIEW2_WEB_RESOURCE_CONTEXT_OTHER;

        using var request = eventArgs.Request;
        var rawUri = request?.Uri;
        var requestUri = QueryStringHelper.RemovePossibleQueryString(rawUri);

        _logger.HandlingWebRequest(requestUri);

        if (
            !_manager.TryGetResponse(
                requestUri!,
                allowHostPageFallback,
                out var statusCode,
                out var statusMessage,
                out var content,
                out var headers
            )
        )
        {
            // A request we hold nothing for is a request for somebody else's origin: inside this app's own origin the content
            // provider always answers, with its own 404 page when there is no file. So this is not a failure worth a Warning —
            // it is the browser fetching something that was never ours to serve.
            _logger.RequestOutsideAppOrigin(requestUri);
            return;
        }

        // Read here: the request object belongs to this callback, and a header fetched after a deferral moved the answer
        // off this call would be a COM call on an object the browser is free to have released.
        var plan = PlanContent(
            content,
            statusCode,
            statusMessage,
            headers,
            TryReadRangeHeader(request)
        );

        // The marshaller gives this callback a reference of its own that nobody else releases, so taking it
        // over here is what fixes when the browser's object comes back. A wrapper made from an interface already
        // held adds no reference, so releasing it cannot take one too many.
        var args = new ComObject<ICoreWebView2WebResourceRequestedEventArgs>(eventArgs);

        if (plan.Defer && _dispatcher is { } dispatcher)
        {
            // The answer lands later, so the reference travels with it and ends when the deferral does.
            ServeDeferred(args, content, plan, requestUri, dispatcher);
            return;
        }

        using (args)
        {
            WriteResponse(args, ServeRange(content, plan.Start, plan.Length), plan, requestUri);
        }
    }

    /// <summary>
    /// Computes what one response looks like — status line, headers, and which slice of <paramref name="content"/> to read — without
    /// reading or releasing anything. Internal so the ranged and thresholded halves of serving are testable without a browser; the
    /// caller keeps ownership of <paramref name="content"/> and hands it to <see cref="CopyRange"/>.
    /// </summary>
    internal static ContentServingPlan PlanContent(
        Stream content,
        int statusCode,
        string statusMessage,
        IDictionary<string, string> headers,
        string? rangeHeader
    )
    {
        var responseHeaders = new Dictionary<string, string>(
            headers,
            StringComparer.OrdinalIgnoreCase
        );

        // A stream with no reported Length bounds no slice, so Accept-Ranges — which advertises that slices work — is left out.
        if (!TryGetContentLength(content, out var total))
        {
            return new ContentServingPlan(
                statusCode,
                statusMessage,
                responseHeaders,
                0,
                -1,
                Defer: false
            );
        }

        if (statusCode != 200)
        {
            return new ContentServingPlan(
                statusCode,
                statusMessage,
                responseHeaders,
                0,
                total,
                Defer: total > InMemoryCopyThresholdBytes
            );
        }

        responseHeaders["Accept-Ranges"] = "bytes";

        var outcome = TryParseByteRange(rangeHeader, total, out var start, out var end);
        if (outcome == RangeOutcome.Satisfied)
        {
            var length = end - start + 1;
            responseHeaders["Content-Range"] = string.Create(
                CultureInfo.InvariantCulture,
                $"bytes {start}-{end}/{total}"
            );
            responseHeaders["Content-Length"] = length.ToString(CultureInfo.InvariantCulture);
            return new ContentServingPlan(
                206,
                "Partial Content",
                responseHeaders,
                start,
                length,
                Defer: length > InMemoryCopyThresholdBytes
            );
        }

        if (outcome == RangeOutcome.Unsatisfiable)
        {
            // RFC 9110 §15.5.17: no byte in the request exists, so the answer carries none and states the real size.
            responseHeaders["Content-Range"] = string.Create(
                CultureInfo.InvariantCulture,
                $"*/{total}"
            );
            responseHeaders["Content-Length"] = "0";
            return new ContentServingPlan(
                416,
                "Range Not Satisfiable",
                responseHeaders,
                0,
                0,
                Defer: false
            );
        }

        return new ContentServingPlan(
            statusCode,
            statusMessage,
            responseHeaders,
            0,
            total,
            Defer: total > InMemoryCopyThresholdBytes
        );
    }

    /// <summary>
    /// Reads <paramref name="start"/> for <paramref name="length"/> bytes out of <paramref name="content"/>, closing it in the process.
    /// A negative length copies to the end, which is all a stream with no reported size allows. The copy makes the answer seekable
    /// and releases the file or resource handle at once rather than when the browser lets go of its <c>IStream</c>. Internal so the
    /// lifetime harness can watch the source handle without starting a browser.
    /// </summary>
    internal static Stream CopyRange(Stream content, long start, long length)
    {
        using (content)
        {
            if (length == 0)
            {
                return new MemoryStream();
            }

            if (start > 0)
            {
                content.Seek(start, SeekOrigin.Begin);
            }

            // Sized up front where the length is known: a file or an embedded resource always states its size, and copying into
            // a buffer that already fits it means one write instead of a series of reallocations inside the browser's callback.
            var buffer =
                length > 0 && length <= int.MaxValue
                    ? new MemoryStream((int)length)
                    : new MemoryStream();
            CopyBounded(content, buffer, length);
            buffer.Position = 0;
            return buffer;
        }
    }

    /// <summary>
    /// Copies content into memory and closes the source — the whole of it, which is what a request without a Range header gets.
    /// </summary>
    internal static Stream MakeSeekable(Stream content) =>
        CopyRange(content, 0, TryGetContentLength(content, out var length) ? length : -1);

    private static void CopyBounded(Stream source, Stream target, long limit)
    {
        var block = new byte[CopyBlockBytes];
        var remaining = limit < 0 ? long.MaxValue : limit;

        while (remaining > 0)
        {
            var read = source.Read(
                block,
                0,
                remaining < block.Length ? (int)remaining : block.Length
            );
            if (read == 0)
            {
                return;
            }

            target.Write(block, 0, read);
            remaining -= read;
        }
    }

    /// <summary>
    /// The outcome of one <c>Range</c> header. A header that cannot be honored is answered with the whole body under the original
    /// status: a 206 built from a partly understood range returns bytes the request never named.
    /// </summary>
    private enum RangeOutcome
    {
        Ignored,
        Satisfied,
        Unsatisfiable,
    }

    /// <summary>
    /// Parses a single byte range — <c>bytes=first-last</c>, <c>bytes=first-</c>, <c>bytes=-suffix</c>. Multiple ranges are left for
    /// the caller to serve whole: a multipart body needs a boundary and a content type of its own, which media elements do not use.
    /// </summary>
    private static RangeOutcome TryParseByteRange(
        string? rangeHeader,
        long total,
        out long start,
        out long end
    )
    {
        start = 0;
        end = 0;

        if (
            rangeHeader is null
            || !rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)
        )
        {
            return RangeOutcome.Ignored;
        }

        var spec = rangeHeader["bytes=".Length..];
        if (spec.Length == 0 || spec.Contains(','))
        {
            return RangeOutcome.Ignored;
        }

        var dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return RangeOutcome.Ignored;
        }

        var firstText = spec[..dash];
        var lastText = spec[(dash + 1)..];

        if (firstText.Length == 0)
        {
            // Suffix form: the last N bytes. Zero is a request for nothing, which no byte of the asset satisfies.
            if (
                !long.TryParse(
                    lastText,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var suffix
                )
                || total == 0
            )
            {
                return RangeOutcome.Ignored;
            }

            if (suffix == 0)
            {
                return RangeOutcome.Unsatisfiable;
            }

            start = Math.Max(0, total - suffix);
            end = total - 1;
            return RangeOutcome.Satisfied;
        }

        // Not a number at all is a header to disregard; a number past the end is a real answer (416).
        if (
            !long.TryParse(
                firstText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var first
            )
        )
        {
            return RangeOutcome.Ignored;
        }

        if (first >= total)
        {
            return RangeOutcome.Unsatisfiable;
        }

        long last;
        if (lastText.Length == 0)
        {
            last = total - 1;
        }
        else if (
            !long.TryParse(lastText, NumberStyles.None, CultureInfo.InvariantCulture, out last)
        )
        {
            return RangeOutcome.Ignored;
        }

        if (Math.Min(last, total - 1) < first)
        {
            return RangeOutcome.Ignored;
        }

        start = first;
        end = Math.Min(last, total - 1);
        return RangeOutcome.Satisfied;
    }

    /// <summary>
    /// The requested range, or <see langword="null"/>. Read through <c>Contains</c> because the friendly getter throws on a header
    /// that is absent, and an ordinary request has no Range header at all.
    /// </summary>
    private static string? TryReadRangeHeader(IComObject<ICoreWebView2WebResourceRequest>? request)
    {
        if (request?.Headers is not { } headers)
        {
            return null;
        }

        using (headers)
        {
            return headers.Contains("Range") ? headers.GetHeader("Range") : null;
        }
    }

    /// <summary>
    /// Writes the response for the browser. The stream handed over stays owned by the wrapper around it: the browser seeks and
    /// rewinds that stream, so there is no point at which this code could release it. That wrapper therefore carries the
    /// asset's source along with it, released when the browser lets go — which is what a streamed range costs. The caller
    /// owns the event args.
    /// </summary>
    private void WriteResponse(
        IComObject<ICoreWebView2WebResourceRequestedEventArgs> eventArgs,
        Stream served,
        ContentServingPlan plan,
        string? requestUri
    )
    {
        var headerString = string.Join(
            "\r\n",
            plan.Headers.Select(kvp => $"{kvp.Key}: {kvp.Value}")
        );

        _logger.ResponseContentBeingSent(requestUri, plan.StatusCode);

        var contentStream = new ManagedIStream(served, owned: true);
        using var reasonPhrase = new Pwstr(plan.StatusMessage);
        using var headersValue = new Pwstr(headerString);
        _environment
            .Object.CreateWebResourceResponse(
                contentStream,
                plan.StatusCode,
                reasonPhrase,
                headersValue,
                out var responseNative
            )
            .ThrowOnError();

        using var response = new ComObject<ICoreWebView2WebResourceResponse>(responseNative);
        eventArgs.Object.put_Response(response.Object).ThrowOnError();
    }

    /// <summary>
    /// Starts the off-thread answer for a large asset. Completing this callback without a deferral ends it, so the browser falls
    /// back to its own handling of a request that has no other source. Takes over the event args, releasing
    /// them here or handing them to the answer.
    /// </summary>
    private void ServeDeferred(
        IComObject<ICoreWebView2WebResourceRequestedEventArgs> eventArgs,
        Stream content,
        ContentServingPlan plan,
        string? requestUri,
        Win32Dispatcher dispatcher
    )
    {
        IComObject<ICoreWebView2Deferral>? deferral;
        try
        {
            deferral = eventArgs.GetDeferral();
        }
        catch (Exception exception)
        {
            // GetDeferral returns null only while the browser is shutting down, when there is no target left to answer.
            content.Dispose();
            eventArgs.Dispose();
            _logger.ResponseDeferralFailed(exception, requestUri);
            return;
        }

        if (deferral is null)
        {
            content.Dispose();
            eventArgs.Dispose();
            _logger.ResponseDeferralMissing(requestUri);
            return;
        }

        _ = ServeDeferredAsync(eventArgs, content, plan, requestUri, dispatcher, deferral);
    }

    /// <summary>
    /// Copies the slice on a pool thread, then answers and completes the deferral on this app's UI thread — both are COM work on an
    /// apartment-affine object. Holds the event args for exactly that span and releases them with the deferral,
    /// so the browser's request object is not waiting on a finalizer. Nothing escapes: a browser or a queue that
    /// disappears mid-copy has nobody left to notify, and a faulted task nobody holds would stay silent anyway.
    /// </summary>
    private async Task ServeDeferredAsync(
        IComObject<ICoreWebView2WebResourceRequestedEventArgs> eventArgs,
        Stream content,
        ContentServingPlan plan,
        string? requestUri,
        Win32Dispatcher dispatcher,
        IComObject<ICoreWebView2Deferral> deferral
    )
    {
        Stream? served = null;
        try
        {
            served = await Task.Run(() => ServeRange(content, plan.Start, plan.Length))
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // ServeRange owns the source only once it starts running.
            content.Dispose();
            _logger.OffUiThreadReadFailed(exception, requestUri);
        }

        try
        {
            await dispatcher
                .InvokeAsync(() =>
                {
                    try
                    {
                        if (served is not null)
                        {
                            WriteResponse(eventArgs, served, plan, requestUri);
                        }
                    }
                    catch (Exception exception)
                    {
                        _logger.DeferredRequestAnswerFailed(exception, requestUri);
                    }
                    finally
                    {
                        deferral.Complete();
                    }
                })
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // The pump ended between the copy and the handover: no thread is left to run this answer.
            served?.Dispose();
            _logger.UiThreadGoneBeforeAnswer(exception, requestUri);
        }
        finally
        {
            deferral.Dispose();
            eventArgs.Dispose();
        }
    }

    /// <summary>
    /// The size to allocate, or false when the stream reports none — a network-backed stream throws on
    /// <see cref="Stream.Length"/>, and an unknown size still has to be served.
    /// </summary>
    private static bool TryGetContentLength(Stream content, out long length)
    {
        try
        {
            length = content.Length;
            return length >= 0;
        }
        catch (NotSupportedException)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>
    /// What one response carries: the status line, the headers to send, and the slice of the resolved content to read. A
    /// <see cref="Length"/> of -1 means "to the end", which is all a stream that cannot state its size allows; 0 means an empty body.
    /// </summary>
    internal readonly record struct ContentServingPlan(
        int StatusCode,
        string StatusMessage,
        IDictionary<string, string> Headers,
        long Start,
        long Length,
        bool Defer
    );
}
