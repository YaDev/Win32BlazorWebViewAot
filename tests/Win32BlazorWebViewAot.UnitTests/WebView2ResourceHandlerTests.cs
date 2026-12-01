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
		Assert.Equal("https://0.0.0.1/*", WebView2ResourceHandler.BuildRequestFilter(new Uri("https://0.0.0.1/")));
	}

	[Fact]
	public void BuildRequestFilter_UsesTheOriginRatherThanTheWholeUri()
	{
		// A base address that carries a path would narrow the pattern to one file; one that carries a query would match nothing.
		// The origin is what is served, so the origin is what is intercepted.
		Assert.Equal("https://0.0.0.1/*", WebView2ResourceHandler.BuildRequestFilter(new Uri("https://0.0.0.1/index.html")));
		Assert.Equal("http://localhost:5000/*", WebView2ResourceHandler.BuildRequestFilter(new Uri("http://localhost:5000/app/?x=1")));
	}

	[Fact]
	public void MakeSeekable_SizesTheBufferToContentOfKnownLength()
	{
		// A source that hands out one byte per read: an unsized buffer then grows repeatedly and settles on a capacity of its own
		// choosing. Every asset here has a known length, so the copy is allocated once at that size.
		using var result = WebView2ResourceHandler.MakeSeekable(new DribblingStream(System.Text.Encoding.UTF8.GetBytes(new string('x', 1000))));

		var buffer = Assert.IsType<MemoryStream>(result);
		Assert.Equal(1000, buffer.Length);
		Assert.Equal(1000, buffer.Capacity);
	}

	[Fact]
	public void MakeSeekable_ServesContentThatCannotReportALength()
	{
		// The sizing is an optimization, never a requirement: a stream that throws on Length still has to be served.
		using var result = WebView2ResourceHandler.MakeSeekable(new LengthlessStream(System.Text.Encoding.UTF8.GetBytes("hello world")));

		Assert.Equal(11, result.Length);
		using var reader = new StreamReader(result);
		Assert.Equal("hello world", reader.ReadToEnd());
	}

	private static WatchedStream Source(string text) => new(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));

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

		public override long Seek(long offset, SeekOrigin origin) => origin switch
		{
			SeekOrigin.Begin => Position = offset,
			SeekOrigin.Current => Position += offset,
			_ => Position = bytes.LongLength + offset,
		};

		public override void Flush()
		{
		}

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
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

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void Flush()
		{
		}

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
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
