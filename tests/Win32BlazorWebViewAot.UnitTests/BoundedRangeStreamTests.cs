using System.Text;
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the window a large ranged response is served through. The browser seeks inside whatever it is handed, so a window
/// over the source answers those seeks itself, and it owns the source because the browser ends the response.
/// </summary>
public sealed class BoundedRangeStreamTests : IDisposable
{
    private const string Content = "hello world, this is a longer asset";

    private readonly string _tempPath = Path.Combine(
        AppContext.BaseDirectory,
        $"bounded-range-{Guid.NewGuid():N}.bin"
    );

    [Fact]
    public void Read_HandsOutOnlyTheWindow()
    {
        using var stream = Window(0, 5);

        Assert.Equal("hello", ReadToEnd(stream));
    }

    [Fact]
    public void Length_IsTheWindowRatherThanTheSource()
    {
        using var stream = Window(6, 5);

        Assert.Equal(5, stream.Length);
        Assert.Equal(0, stream.Position);
    }

    [Fact]
    public void Rewind_ReReadsTheSameBytes()
    {
        using var stream = Window(6, 11);

        var first = ReadToEnd(stream);
        stream.Position = 0;
        var second = ReadToEnd(stream);

        Assert.Equal("world, this", first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Seek_MiddleOfTheWindow_ReadsFromThere()
    {
        using var stream = Window(6, 11);

        stream.Seek(7, SeekOrigin.Begin);

        Assert.Equal("this", ReadToEnd(stream));
    }

    [Fact]
    public void Seek_PastTheEndIsClampedAndReadsNothingMore()
    {
        var source = new CountingStream(Encoding.UTF8.GetBytes(Content));
        using var stream = new BoundedRangeStream(source, 6, 11);

        stream.Seek(9_000, SeekOrigin.Begin);

        Assert.Equal(stream.Length, stream.Position);
        Assert.Equal(0, stream.Read(new byte[16], 0, 16));
        Assert.Equal(0, source.Reads);
    }

    [Fact]
    public void Read_PastTheEndStopsAtTheWindowEvenThoughTheSourceContinues()
    {
        // The window stops mid-asset: "onger" is followed by " asset" in the source, which must not arrive.
        using var stream = Window(24, 5);

        Assert.Equal("onger", ReadToEnd(stream));
    }

    [Fact]
    public void Dispose_ClosesTheFileItWasGiven()
    {
        File.WriteAllBytes(_tempPath, Encoding.UTF8.GetBytes(Content));
        var source = new FileStream(_tempPath, FileMode.Open, FileAccess.Read, FileShare.Read);

        using (new BoundedRangeStream(source, 6, 5)) { }

        // A handle still open would make this throw IOException for a sharing violation.
        using var exclusive = new FileStream(
            _tempPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.None
        );
        Assert.True(exclusive.CanRead);
    }

    [Fact]
    public void Write_AndSetLength_AreRefused()
    {
        using var stream = Window(0, 5);

        Assert.False(stream.CanWrite);
        Assert.Throws<NotSupportedException>(() => stream.Write(new byte[1], 0, 1));
        Assert.Throws<NotSupportedException>(() => stream.SetLength(1));
    }

    [Fact]
    public void ServeRange_BelowTheCap_CopiesIntoMemoryAndClosesTheSource()
    {
        var source = new CountingStream(Encoding.UTF8.GetBytes(Content));

        using var served = WebView2ResourceHandler.ServeRange(source, 6, 5);

        Assert.IsType<MemoryStream>(served);
        Assert.True(source.Disposed);
        Assert.Equal("world", ReadToEnd(served));
    }

    [Fact]
    public void ServeRange_AboveTheCap_StreamsThroughAWindowAndKeepsTheSourceOpen()
    {
        const long Total = WebView2ResourceHandler.MaxInMemoryCopyBytes + 1024;
        var source = new CountingStream(new byte[1]);

        using var served = WebView2ResourceHandler.ServeRange(source, 0, Total);

        Assert.IsType<BoundedRangeStream>(served);
        Assert.False(source.Disposed);
        Assert.Equal(Total, served.Length);

        served.Dispose();
        Assert.True(source.Disposed);
    }

    [Fact]
    public void ServeRange_UnknownLength_CopiesToTheEnd()
    {
        var source = new CountingStream(Encoding.UTF8.GetBytes(Content)) { ReportLength = false };

        using var served = WebView2ResourceHandler.ServeRange(source, 0, -1);

        Assert.IsType<MemoryStream>(served);
        Assert.Equal(Content.Length, served.Length);
    }

    public void Dispose()
    {
        if (File.Exists(_tempPath))
        {
            File.Delete(_tempPath);
        }
    }

    private BoundedRangeStream Window(long start, long length) =>
        new(new MemoryStream(Encoding.UTF8.GetBytes(Content)), start, length);

    private static string ReadToEnd(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        return reader.ReadToEnd();
    }

    /// <summary>A readable stream that counts the reads it is asked for, so a window can prove where it stopped.</summary>
    private sealed class CountingStream(byte[] bytes) : Stream
    {
        private long _position;

        public int Reads { get; private set; }

        public bool Disposed { get; private set; }

        /// <summary>When false, <see cref="Length"/> throws the way a network stream does.</summary>
        public bool ReportLength { get; init; } = true;

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length =>
            ReportLength
                ? bytes.LongLength
                : throw new NotSupportedException("This stream does not know its size.");

        public override long Position
        {
            get => _position;
            set => _position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Reads++;
            if (_position >= bytes.LongLength)
            {
                return 0;
            }

            var taken = (int)Math.Min(count, bytes.LongLength - _position);
            Array.Copy(bytes, _position, buffer, offset, taken);
            _position += taken;
            return taken;
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            _position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                _ => bytes.LongLength + offset,
            };

        public override void Flush() { }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Disposed = true;
            }

            base.Dispose(disposing);
        }
    }
}
