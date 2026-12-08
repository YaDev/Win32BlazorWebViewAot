using System.Runtime.InteropServices;
using Win32BlazorWebViewAot;
using Win32BlazorWebViewAot.UnitTests.Fixtures;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the <c>.ico</c> container handling of <see cref="WindowIcon"/>. Windows only accepts a window icon as an icon group, so
/// the library parses the container itself and asks the system for a handle at the size it needs — which is also what makes these
/// assertions about the parser rather than about the fixture bytes: a wrong entry selection fails the handle call. The failure
/// messages matter as much as the refusals, because "export your SVG to .ico" is the fix a developer can act on.
/// </summary>
public sealed class WindowIconTests
{
    private static string Asset(string name) =>
        Path.Combine(
            Path.GetDirectoryName(typeof(WindowIconTests).Assembly.Location)!,
            "assets",
            name
        );

    [Fact]
    public void FromBytes_ValidContainer_ProducesIconHandles()
    {
        using var icon = WindowIcon.FromBytes(File.ReadAllBytes(Asset("sample.ico")));

        var handle = icon.CreateHicon(32, 32);

        Assert.NotEqual(nint.Zero, handle);
        DestroyIcon(handle);
    }

    [Fact]
    public void FromBytes_TooShort_Throws()
    {
        var ex = Assert.Throws<InvalidDataException>(() =>
            WindowIcon.FromBytes(IcoFixtures.TruncatedHeader())
        );

        Assert.Contains("Too short", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FromBytes_WrongContainerType_Throws()
    {
        var ex = Assert.Throws<InvalidDataException>(() =>
            WindowIcon.FromBytes(IcoFixtures.CursorContainer())
        );

        Assert.Contains("reserved=0, type=1", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FromBytes_EntryPointsOutsideFile_Throws()
    {
        var ex = Assert.Throws<InvalidDataException>(() =>
            WindowIcon.FromBytes(IcoFixtures.EntryPointsOutsideFile())
        );

        Assert.Contains("points outside the file", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FromFile_SvgPath_ExplainsTheFix()
    {
        // The extension is recognised before the file is opened, so this needs no real drawing on disk.
        var ex = Assert.Throws<InvalidDataException>(() =>
            WindowIcon.FromFile("assets/drawing.svg")
        );

        Assert.Contains("export it to .ico", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FromFile_MissingFile_Throws()
    {
        var ex = Assert.Throws<FileNotFoundException>(() =>
            WindowIcon.FromFile(Asset("absent.ico"))
        );

        Assert.Contains("absent.ico", ex.Message, StringComparison.Ordinal);
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
