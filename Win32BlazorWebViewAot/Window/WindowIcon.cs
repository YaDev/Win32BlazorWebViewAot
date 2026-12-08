using System.Reflection;
using System.Runtime.InteropServices;

namespace Win32BlazorWebViewAot;

/// <summary>
/// An application or window icon, loaded from a file, raw bytes, or an embedded resource. The container is an
/// <c>.ico</c> file: Windows icons are raster resources — there is no vector-icon path anywhere in the Win32 stack —
/// so design in whatever format you like but ship the <c>.ico</c>, ideally with 16, 32 and 48 px entries so every
/// surface (title bar, taskbar, Alt+Tab) gets a crisp size instead of a scaled one.
/// </summary>
/// <remarks>
/// A <see cref="WindowIcon"/> is immutable and may be shared by any number of windows; the windows never dispose it,
/// its creator does. Assign it to <see cref="Win32Window.Icon"/> to show it in the title bar, taskbar and Alt+Tab.
/// </remarks>
public sealed class WindowIcon : IDisposable
{
    /// <summary>
    /// The manifest resource name the package's build wiring embeds a consumer's icon under, so that
    /// <see cref="FromApplication"/> finds it without either side hard-coding a path twice.
    /// </summary>
    public const string ApplicationResourceName = "win32blazorwebviewaot.application.ico";

    // Measured on Windows 11: CreateIconFromResourceEx rejects every entry at dwVersion 0x00010000 and accepts them at
    // 0x00020000 — the version of the .ico format, not of the image.
    private const uint Version = 0x00020000;

    // ICONDIR is 6 bytes; each ICONDIRENTRY is 16. Sizes/offsets inside the container are little-endian on every platform.
    private const int DirectorySize = 6;
    private const int EntrySize = 16;

    private readonly byte[] _container;
    private readonly (int Width, int Height, int Offset, int Length)[] _entries;

    private WindowIcon(byte[] container, (int Width, int Height, int Offset, int Length)[] entries)
    {
        _container = container;
        _entries = entries;
    }

    /// <summary>Loads an <c>.ico</c> file from disk.</summary>
    /// <exception cref="FileNotFoundException">The path does not exist.</exception>
    /// <exception cref="InvalidDataException">
    /// The file is not an <c>.ico</c> container. A path ending in <c>.svg</c> gets a message naming the fix: Windows has no
    /// SVG decoder, so the drawing must be exported to <c>.ico</c> first.
    /// </exception>
    public static WindowIcon FromFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        // Checked before reading: an app that ships its vector source next to the exe is a common mistake, and "not an .ico
        // container" would send the developer hunting for file corruption instead of telling them what Windows can load.
        if (Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"'{path}' is an SVG drawing, and Windows has no vector-icon path — export it to .ico (16/32/48 px) and load that."
            );
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"No icon file at '{path}'.", path);
        }

        return FromBytes(File.ReadAllBytes(path));
    }

    /// <summary>Loads an <c>.ico</c> container held in memory.</summary>
    /// <exception cref="InvalidDataException">The bytes are not a well-formed <c>.ico</c> container.</exception>
    public static WindowIcon FromBytes(ReadOnlyMemory<byte> icoContainer) =>
        Parse(icoContainer.ToArray());

    /// <summary>Loads an <c>.ico</c> container stored as a manifest resource of <paramref name="assembly"/>.</summary>
    /// <exception cref="InvalidOperationException">The assembly has no manifest resource with that name.</exception>
    /// <exception cref="InvalidDataException">The resource is not a well-formed <c>.ico</c> container.</exception>
    public static WindowIcon FromEmbeddedResource(Assembly assembly, string resourceName)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(resourceName);

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Assembly {assembly.GetName().Name} has no manifest resource '{resourceName}'. "
                    + $"Available: {string.Join(", ", assembly.GetManifestResourceNames().Where(n => n.Contains(".ico", StringComparison.OrdinalIgnoreCase)))}"
            );

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return Parse(memory.ToArray());
    }

    /// <summary>
    /// Finds the icon embedded under <see cref="ApplicationResourceName"/> — the build wiring's well-known name. Looks in the
    /// entry assembly first, then in the assembly that declares this type's callers' shared base (a library hosting several
    /// apps); returns <see langword="null"/> when neither carries one, because "no custom icon" is a normal state.
    /// </summary>
    public static WindowIcon? FromApplication()
    {
        var candidates = new[] { Assembly.GetEntryAssembly(), typeof(WindowIcon).Assembly };
        foreach (var assembly in candidates)
        {
            if (assembly is null)
            {
                continue;
            }

            // Case-insensitive: MSBuild lower-cases some logical names depending on how the item was produced.
            var name = assembly
                .GetManifestResourceNames()
                .FirstOrDefault(n =>
                    string.Equals(n, ApplicationResourceName, StringComparison.OrdinalIgnoreCase)
                );
            if (name is not null)
            {
                try
                {
                    return FromEmbeddedResource(assembly, name);
                }
                catch (InvalidDataException)
                {
                    // A corrupt well-known resource should degrade to the exe-icon fallback, not take down startup.
                    return null;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Creates an <c>HICON</c> at the requested pixel size from the best-matching container entry. The caller owns the handle
    /// and must destroy it with <c>DestroyIcon</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The system refused to build the icon.</exception>
    internal nint CreateHicon(int width, int height)
    {
        nint handle;
        unsafe
        {
            // Fixed pointer + no SetLastError: runtime marshalling is off in this library (Native AOT), where span
            // parameters and Marshal.GetLastWin32Error plumbing are both unsupported at the interop boundary.
            fixed (byte* data = _container)
            {
                // Let the system pick which container entry can become a size-by-size icon here — it knows which
                // encodings CreateIconFromResourceEx accepts on this OS (PNG always; plain uncompressed BMP entries are
                // rejected), and prefers an exact match, then the nearest larger, falling back to scaling.
                var index = NativeIconInterop.LookupIconIdFromDirectoryEx(
                    data,
                    1,
                    width,
                    height,
                    LRDefaultSize
                );
                if (index == 0)
                {
                    throw new InvalidOperationException(
                        $"No entry of this container can produce a {width}x{height} icon."
                    );
                }

                // Measured on Windows 11: given raw .ico memory, the "resource identifier" this returns is the selected
                // entry's dwImageOffset (54 for a first entry at offset 54), not a directory index. Match on offset,
                // keeping the documented 1-based-index reading as a fallback in case that ever changes.
                var match = Array.FindIndex(_entries, e => e.Offset == index);
                if (match < 0 && index >= 1 && index <= _entries.Length)
                {
                    match = index - 1;
                }

                if (match < 0)
                {
                    throw new InvalidOperationException(
                        $"LookupIconIdFromDirectoryEx returned {index}, which matches no entry of this {_entries.Length}-entry container."
                    );
                }

                var entry = _entries[match];
                handle = NativeIconInterop.CreateIconFromResourceEx(
                    data + entry.Offset,
                    entry.Length,
                    1,
                    Version,
                    width,
                    height,
                    LRDefaultSize
                );
            }
        }
        if (handle == 0)
        {
            throw new InvalidOperationException(
                $"CreateIconFromResourceEx refused a {width}x{height} icon from this container."
            );
        }

        return handle;
    }

    /// <summary>Releases the container. Handles handed out by <see cref="CreateHicon"/> are the caller's to destroy.</summary>
    public void Dispose() { }

    private static WindowIcon Parse(byte[] container)
    {
        if (container.Length < DirectorySize + EntrySize)
        {
            throw new InvalidDataException("Too short to be an .ico container.");
        }

        if (BitConverter.ToUInt16(container, 0) != 0 || BitConverter.ToUInt16(container, 2) != 1)
        {
            throw new InvalidDataException(
                "Not an .ico container: the header must read reserved=0, type=1 (icon)."
            );
        }

        var count = BitConverter.ToUInt16(container, 4);
        if (count == 0)
        {
            throw new InvalidDataException("The .ico container holds no images.");
        }

        if (container.Length < DirectorySize + (long)count * EntrySize)
        {
            throw new InvalidDataException(
                $"The .ico header promises {count} entries but the file ends inside the directory."
            );
        }

        var entries = new (int Width, int Height, int Offset, int Length)[count];
        for (var i = 0; i < count; i++)
        {
            var at = DirectorySize + i * EntrySize;

            // A zero width/height byte means 256.
            var w = container[at] == 0 ? 256 : container[at];
            var h = container[at + 1] == 0 ? 256 : container[at + 1];
            var length = BitConverter.ToInt32(container, at + 8);
            var offset = BitConverter.ToInt32(container, at + 12);

            if (length <= 0 || offset < DirectorySize || offset + (long)length > container.Length)
            {
                throw new InvalidDataException(
                    $"Entry {i} of the .ico container points outside the file."
                );
            }

            entries[i] = (w, h, offset, length);
        }

        return new WindowIcon(container, entries);
    }

    // LR_DEFAULTSIZE: let the system scale rather than fail when no entry matches the requested size exactly.
    // The two user32 calls themselves live in NativeIconInterop.cs — DirectN does not project them.
    private const uint LRDefaultSize = 0x0040;
}
