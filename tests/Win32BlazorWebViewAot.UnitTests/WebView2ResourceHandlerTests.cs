using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests how <see cref="WebView2ResourceHandler"/> hands content to the browser. The browser wraps what it gets in a COM stream
/// and seeks around inside it, so the library always copies into a seekable buffer — and because that copy is what makes the
/// original disposable, serving an asset must release its source handle rather than keep a file or embedded resource open for the
/// lifetime of the page.
/// </summary>
public sealed class WebView2ResourceHandlerTests
{
    [Fact]
    public void MakeSeekable_CopiesTheBytes()
    {
        using var result = WebView2ResourceHandler.MakeSeekable(Source("hello world"));

        using var reader = new StreamReader(result);
        Assert.Equal("hello world", reader.ReadToEnd());
    }

    [Fact]
    public void MakeSeekable_ReturnsASeekableStreamPositionedAtZero()
    {
        using var result = WebView2ResourceHandler.MakeSeekable(Source("hello world"));

        Assert.True(result.CanSeek);
        Assert.Equal(0, result.Position);

        // The browser seeks before it reads; whatever comes back must answer that.
        _ = result.Seek(6, SeekOrigin.Begin);
        using var reader = new StreamReader(result);
        Assert.Equal("world", reader.ReadToEnd());
    }

    [Fact]
    public void MakeSeekable_DisposesTheSourceBeforeReturning()
    {
        var source = Source("hello world");

        using var result = WebView2ResourceHandler.MakeSeekable(source);

        // A served asset that keeps its handle open locks the file for the life of the page.
        Assert.True(source.Disposed);
    }

    /// <summary>
    /// The browser is told which requests to send here, and it should only ever be asked about one origin. A filter of "*" puts every
    /// font, image and API call the page makes through managed code on its way to the network, and logs each one as a miss.
    /// </summary>
    [Fact]
    public void BuildRequestFilter_CoversTheAppOriginAndNothingElse()
    {
        Assert.Equal(
            "https://0.0.0.1/*",
            WebView2ResourceHandler.BuildRequestFilter(new Uri("https://0.0.0.1/"))
        );
    }

    [Fact]
    public void BuildRequestFilter_UsesTheOriginRatherThanTheWholeUri()
    {
        // A base address that carries a path would narrow the pattern to one file; one that carries a query would match nothing.
        // The origin is what is served, so the origin is what is intercepted.
        Assert.Equal(
            "https://0.0.0.1/*",
            WebView2ResourceHandler.BuildRequestFilter(new Uri("https://0.0.0.1/index.html"))
        );
        Assert.Equal(
            "http://localhost:5000/*",
            WebView2ResourceHandler.BuildRequestFilter(new Uri("http://localhost:5000/app/?x=1"))
        );
    }

    [Fact]
    public void MakeSeekable_SizesTheBufferToContentOfKnownLength()
    {
        // A source that hands out one byte per read: an unsized buffer then grows repeatedly and settles on a capacity of its own
        // choosing. Every asset here has a known length, so the copy is allocated once at that size.
        using var result = WebView2ResourceHandler.MakeSeekable(
            new DribblingStream(System.Text.Encoding.UTF8.GetBytes(new string('x', 1000)))
        );

        var buffer = Assert.IsType<MemoryStream>(result);
        Assert.Equal(1000, buffer.Length);
        Assert.Equal(1000, buffer.Capacity);
    }

    [Fact]
    public void MakeSeekable_ServesContentThatCannotReportALength()
    {
        // The sizing is an optimization, never a requirement: a stream that throws on Length still has to be served.
        using var result = WebView2ResourceHandler.MakeSeekable(
            new LengthlessStream(System.Text.Encoding.UTF8.GetBytes("hello world"))
        );

        Assert.Equal(11, result.Length);
        using var reader = new StreamReader(result);
        Assert.Equal("hello world", reader.ReadToEnd());
    }

    /// <summary>
    /// A ranged request has to be answered with 206 and the matching headers, or a media element cannot seek: Chromium requests one
    /// byte range at a time and reads a response without that status as a full body. The plan is computed before any copying so
    /// the status line, the header set and the slice to read are decided in one place.
    /// </summary>
    [Fact]
    public void PlanContent_WithoutRangeHeader_ServesTheWholeAssetAndOffersRanges()
    {
        var plan = WebView2ResourceHandler.PlanContent(
            Bytes(1000),
            200,
            "OK",
            new Dictionary<string, string> { ["Content-Type"] = "application/octet-stream" },
            rangeHeader: null
        );

        Assert.Equal(200, plan.StatusCode);
        Assert.Equal("OK", plan.StatusMessage);
        Assert.Equal(0, plan.Start);
        Assert.Equal(1000, plan.Length);
        Assert.Equal("bytes", plan.Headers["Accept-Ranges"]);
        Assert.Equal("application/octet-stream", plan.Headers["Content-Type"]);
    }

    [Fact]
    public void PlanContent_MiddleRange_PlansAPartialResponseWithItsOwnLength()
    {
        var plan = WebView2ResourceHandler.PlanContent(
            Bytes(1000),
            200,
            "OK",
            new Dictionary<string, string>(),
            "bytes=100-199"
        );

        Assert.Equal(206, plan.StatusCode);
        Assert.Equal("Partial Content", plan.StatusMessage);
        Assert.Equal(100, plan.Start);
        Assert.Equal(100, plan.Length);
        Assert.Equal("bytes 100-199/1000", plan.Headers["Content-Range"]);
        Assert.Equal("100", plan.Headers["Content-Length"]);
    }

    [Fact]
    public void PlanContent_OpenEndedRange_PlansFromTheOffsetToTheEnd()
    {
        var plan = WebView2ResourceHandler.PlanContent(
            Bytes(1000),
            200,
            "OK",
            new Dictionary<string, string>(),
            "bytes=900-"
        );

        Assert.Equal(206, plan.StatusCode);
        Assert.Equal(900, plan.Start);
        Assert.Equal(100, plan.Length);
        Assert.Equal("bytes 900-999/1000", plan.Headers["Content-Range"]);
    }

    [Fact]
    public void PlanContent_SuffixRange_PlansTheTail()
    {
        var plan = WebView2ResourceHandler.PlanContent(
            Bytes(1000),
            200,
            "OK",
            new Dictionary<string, string>(),
            "bytes=-40"
        );

        Assert.Equal(206, plan.StatusCode);
        Assert.Equal(960, plan.Start);
        Assert.Equal(40, plan.Length);
        Assert.Equal("bytes 960-999/1000", plan.Headers["Content-Range"]);
    }

    [Fact]
    public void PlanContent_RangePastTheEnd_PlansStatus416WithNoBody()
    {
        // RFC 9110 §15.5.17: nothing in the request can be satisfied, so the answer carries no bytes and says how long the asset is.
        var plan = WebView2ResourceHandler.PlanContent(
            Bytes(1000),
            200,
            "OK",
            new Dictionary<string, string>(),
            "bytes=4000-5000"
        );

        Assert.Equal(416, plan.StatusCode);
        Assert.Equal("Range Not Satisfiable", plan.StatusMessage);
        Assert.Equal(0, plan.Length);
        Assert.Equal("*/1000", plan.Headers["Content-Range"]);
    }

    [Theory]
    [InlineData("bytes=")]
    [InlineData("bytes=abc-def")]
    [InlineData("bytes=1-2-3")]
    [InlineData("items=0-9")]
    [InlineData("bytes=0-9,20-29")]
    [InlineData("bytes=-")]
    [InlineData("0-100")]
    public void PlanContent_RangeItCannotHonor_ServesTheWholeAsset(string rangeHeader)
    {
        // A partly understood range answered as 206 gives Chromium the wrong bytes and breaks playback silently. Serving the
        // whole body under the original status is what a server without range support returns, and stays a valid response.
        var plan = WebView2ResourceHandler.PlanContent(
            Bytes(1000),
            200,
            "OK",
            new Dictionary<string, string>(),
            rangeHeader
        );

        Assert.Equal(200, plan.StatusCode);
        Assert.Equal(0, plan.Start);
        Assert.Equal(1000, plan.Length);
        Assert.False(plan.Headers.ContainsKey("Content-Range"));
    }

    [Fact]
    public void PlanContent_RangeOnAFailureResponse_IsIgnored()
    {
        // A miss comes back with an empty body; slicing it or calling it partial would describe content that is not there.
        var plan = WebView2ResourceHandler.PlanContent(
            Stream.Null,
            404,
            "Not found",
            new Dictionary<string, string>(),
            "bytes=0-9"
        );

        Assert.Equal(404, plan.StatusCode);
        Assert.Equal("Not found", plan.StatusMessage);
        Assert.False(plan.Headers.ContainsKey("Content-Range"));
    }

    [Fact]
    public void PlanContent_UnknownLength_CopiesEverythingAndClaimsNoRanges()
    {
        // Accept-Ranges states that a later ranged request gets a slice, so it cannot appear beside content of unknown length.
        var plan = WebView2ResourceHandler.PlanContent(
            new LengthlessStream(System.Text.Encoding.UTF8.GetBytes("hello world")),
            200,
            "OK",
            new Dictionary<string, string>(),
            "bytes=0-4"
        );

        Assert.Equal(200, plan.StatusCode);
        Assert.Equal(-1, plan.Length);
        Assert.False(plan.Headers.ContainsKey("Accept-Ranges"));
        Assert.False(plan.Defer);
    }

    [Fact]
    public void PlanContent_AboveTheInMemoryThreshold_PlansTheCopyOffTheUIThread()
    {
        // The copy is what holds the pump: above the threshold it has to leave the UI thread, below it a deferral would cost more than the copy.
        var plan = WebView2ResourceHandler.PlanContent(
            Bytes(WebView2ResourceHandler.InMemoryCopyThresholdBytes + 1),
            200,
            "OK",
            new Dictionary<string, string>(),
            null
        );

        Assert.True(plan.Defer);
    }

    [Fact]
    public void PlanContent_BelowTheInMemoryThreshold_PlansAnInlineCopy()
    {
        var plan = WebView2ResourceHandler.PlanContent(
            Bytes(WebView2ResourceHandler.InMemoryCopyThresholdBytes),
            200,
            "OK",
            new Dictionary<string, string>(),
            null
        );

        Assert.False(plan.Defer);
    }

    [Fact]
    public void PlanContent_RangeAboveTheThreshold_StillPlansTheSliceOffTheUIThread()
    {
        var plan = WebView2ResourceHandler.PlanContent(
            Bytes(4 << 20),
            200,
            "OK",
            new Dictionary<string, string>(),
            "bytes=1-3000000"
        );

        Assert.Equal(206, plan.StatusCode);
        Assert.True(plan.Defer);
    }

    [Fact]
    public void PlanContent_LeavesTheSourceOpenForTheCallerToCopy()
    {
        var source = Source("hello world");

        var plan = WebView2ResourceHandler.PlanContent(
            source,
            200,
            "OK",
            new Dictionary<string, string>(),
            null
        );

        Assert.False(source.Disposed);
        Assert.Equal(11, plan.Length);
        source.Dispose();
    }

    [Fact]
    public void CopyRange_CopiesTheSliceAndClosesTheSource()
    {
        var source = Source("hello world");

        using var slice = WebView2ResourceHandler.CopyRange(source, 6, 5);

        Assert.True(source.Disposed);
        Assert.Equal(0, slice.Position);
        using var reader = new StreamReader(slice);
        Assert.Equal("world", reader.ReadToEnd());
    }

    [Fact]
    public void CopyRange_ZeroLengthClosesTheSourceAndAnswersEmpty()
    {
        var source = Source("hello world");

        using var slice = WebView2ResourceHandler.CopyRange(source, 0, 0);

        Assert.True(source.Disposed);
        Assert.Equal(0, slice.Length);
    }

    [Fact]
    public void CopyRange_NegativeLengthCopiesToTheEndOfAStreamThatCannotCount()
    {
        var source = new LengthlessStream(System.Text.Encoding.UTF8.GetBytes("hello world"));

        using var slice = WebView2ResourceHandler.CopyRange(source, 0, -1);

        Assert.Equal(11, slice.Length);
    }

    private static WatchedStream Source(string text) =>
        new(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));

    private static MemoryStream Bytes(long length) => new(new byte[(int)length]);

    /// <summary>A readable stream with a known length that hands out one byte per read, so buffer growth stays visible.</summary>
    private sealed class DribblingStream(byte[] bytes) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => bytes.LongLength;

        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= bytes.LongLength)
            {
                return 0;
            }

            buffer[offset] = bytes[Position];
            Position++;
            return 1;
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            origin switch
            {
                SeekOrigin.Begin => Position = offset,
                SeekOrigin.Current => Position += offset,
                _ => Position = bytes.LongLength + offset,
            };

        public override void Flush() { }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    /// <summary>A readable stream that refuses to report a length, the way a network stream does.</summary>
    private sealed class LengthlessStream(byte[] bytes) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var taken = Math.Min(count, bytes.Length - _position);
            if (taken <= 0)
            {
                return 0;
            }

            Array.Copy(bytes, _position, buffer, offset, taken);
            _position += taken;
            return taken;
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void Flush() { }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    /// <summary>A stream that records disposal, so the release is observable without holding a real file open.</summary>
    private sealed class WatchedStream(MemoryStream inner) : MemoryStream(inner.ToArray())
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
