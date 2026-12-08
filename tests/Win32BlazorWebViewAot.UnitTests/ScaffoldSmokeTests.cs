using DirectN;
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Not a test of behaviour: it proves the harness itself. The suite reaches internals through
/// <c>InternalsVisibleTo</c>, whose match is by assembly name and fails silently by not compiling, and it names DirectN's
/// value types, which reach this project only as transitive references. Both risks are retired here, in one assertion,
/// before any real test depends on them.
/// </summary>
public sealed class ScaffoldSmokeTests
{
    [Fact]
    public void Runner_ReachesInternalsAndDirectNTypes()
    {
        // Arrange: the types every other file in this project is written against.
        var point = new POINT(1, 2);
        var rect = new RECT
        {
            left = 0,
            top = 0,
            right = 4,
            bottom = 4,
        };

        // Act / Assert: an internal static of the library, and a message parameter that packs through DirectN.
        Assert.Equal(WindowDpiHelper.BaseDpi, 96);
        Assert.Equal(5, point.x + rect.right);
        Assert.Equal((nint)7, new LPARAM(7).Value);
    }
}
