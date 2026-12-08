namespace Win32BlazorWebViewAot;

/// <summary>
/// A read-only window over another stream, which it owns and disposes. Large ranged responses are answered through it
/// instead of being copied: the browser reads in blocks and seeks around, so a window keeps both the allocation and each
/// individual read small while still answering rewinds. Every read re-positions the source, because <c>IStream.Clone</c>
/// hands out views that share one inner stream with positions of their own.
/// </summary>
internal sealed class BoundedRangeStream(Stream source, long start, long length) : Stream
{
    private readonly Stream _source = source;

    private long _position;

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    /// <summary>The size of the window — what the browser is told to expect, not the size of the asset behind it.</summary>
    public override long Length => length;

    public override long Position
    {
        get => _position;
        set => _position = Clamp(value);
    }

    /// <summary>The source is read-only, so nothing is buffered here and there is nowhere to push it.</summary>
    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var remaining = length - _position;
        if (remaining <= 0 || count == 0)
        {
            return 0;
        }

        _source.Seek(start + _position, SeekOrigin.Begin);
        var read = _source.Read(buffer, offset, (int)Math.Min(remaining, count));
        _position += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => length + offset,
        };

        // Clamped rather than refused: walking past the end asks for what is left of nothing, and an exception here would surface
        // inside a COM call.
        _position = Clamp(target);
        return _position;
    }

    /// <summary>Refuses a resize but accepts being set to its own size, which is all a checking caller can ask.</summary>
    public override void SetLength(long value)
    {
        if (value != length)
        {
            throw new NotSupportedException("A served range cannot change size.");
        }
    }

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException("Served content is read-only.");

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _source.Dispose();
        }

        base.Dispose(disposing);
    }

    private long Clamp(long value) => Math.Clamp(value, 0, length);
}
