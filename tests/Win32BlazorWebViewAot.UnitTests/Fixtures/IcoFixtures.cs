namespace Win32BlazorWebViewAot.UnitTests.Fixtures;

/// <summary>
/// Builds the malformed <c>.ico</c> containers the parser has to refuse. A container is a six-byte header (reserved, type, image
/// count) followed by sixteen-byte directory entries that point at the image bytes, little-endian throughout. These are built by
/// hand because the interesting cases — a truncated header, a cursor instead of an icon, an entry pointing past the end of the
/// file — are exactly what no well-formed tool produces.
/// </summary>
public static class IcoFixtures
{
    private const int HeaderSize = 6;
    private const int EntrySize = 16;

    /// <summary>Fewer bytes than a header plus one directory entry.</summary>
    public static byte[] TruncatedHeader() => [0, 0, 1, 0, 1, 0, 32, 32];

    /// <summary>A valid-looking container whose type byte says cursor (2) rather than icon (1).</summary>
    public static byte[] CursorContainer() => Container(type: 2);

    /// <summary>An entry whose image offset points past the end of the array.</summary>
    public static byte[] EntryPointsOutsideFile()
    {
        var bytes = Container(type: 1);
        WriteInt32(bytes, HeaderSize + 12, bytes.Length + 1024);
        return bytes;
    }

    private static byte[] Container(ushort type)
    {
        var bytes = new byte[HeaderSize + EntrySize + 4];

        // Header: reserved, type, one image.
        WriteUInt16(bytes, 0, 0);
        WriteUInt16(bytes, 2, type);
        WriteUInt16(bytes, 4, 1);

        // One entry: 32x32, four bytes of image data right after the directory.
        bytes[HeaderSize] = 32;
        bytes[HeaderSize + 1] = 32;
        WriteInt32(bytes, HeaderSize + 8, 4);
        WriteInt32(bytes, HeaderSize + 12, HeaderSize + EntrySize);

        return bytes;
    }

    private static void WriteUInt16(byte[] target, int at, ushort value) =>
        BitConverter.TryWriteBytes(target.AsSpan(at), value);

    private static void WriteInt32(byte[] target, int at, int value) =>
        BitConverter.TryWriteBytes(target.AsSpan(at), value);
}
