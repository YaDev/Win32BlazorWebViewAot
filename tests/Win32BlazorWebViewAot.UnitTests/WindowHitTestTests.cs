using DirectN;
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the <see cref="WindowHitTest"/> class of Win32BlazorWebViewAot, which decides whether a pointer belongs to the page
/// or to the invisible resize frame of a borderless window. Too thin and the window cannot be grabbed by hand (the drag lands
/// on the WebView instead); too thick and it swallows clicks near the edge. Corners must win over edges or a diagonal drag
/// becomes a one-axis resize.
/// </summary>
public sealed class WindowHitTestTests
{
    private const int Band = 8;

    // A window at an offset origin: nothing here may assume (0,0).
    private readonly RECT _window = new()
    {
        left = 100,
        top = 200,
        right = 1100,
        bottom = 800,
    };

    [Theory]
    [InlineData(107, 207, HitTestResult.HTTOPLEFT)]
    [InlineData(1092, 207, HitTestResult.HTTOPRIGHT)]
    [InlineData(107, 792, HitTestResult.HTBOTTOMLEFT)]
    [InlineData(1092, 792, HitTestResult.HTBOTTOMRIGHT)]
    public void HitTest_CornerWinsOverEitherEdge(int x, int y, int expected) =>
        Assert.Equal(expected, WindowHitTest.HitTest(new POINT(x, y), _window, Band));

    [Theory]
    [InlineData(103, 500, HitTestResult.HTLEFT)]
    [InlineData(1096, 500, HitTestResult.HTRIGHT)]
    [InlineData(600, 203, HitTestResult.HTTOP)]
    [InlineData(600, 796, HitTestResult.HTBOTTOM)]
    public void HitTest_EachEdgeAtItsOwnMidpoint(int x, int y, int expected) =>
        Assert.Equal(expected, WindowHitTest.HitTest(new POINT(x, y), _window, Band));

    [Theory]
    [InlineData(107, HitTestResult.HTLEFT)] // left + Band - 1 is still inside the band
    [InlineData(108, HitTestResult.HTCLIENT)] // left + Band is not: the comparison is `< border`
    public void HitTest_BandIsExclusiveOfTheBorderWidth(int x, int expected) =>
        Assert.Equal(expected, WindowHitTest.HitTest(new POINT(x, 500), _window, Band));

    [Theory]
    [InlineData(1099, HitTestResult.HTRIGHT)] // right - 1, the last pixel of the window
    [InlineData(1100, HitTestResult.HTRIGHT)] // one pixel outside: the frame stays grabbable from outside
    [InlineData(799, HitTestResult.HTBOTTOM)]
    [InlineData(800, HitTestResult.HTBOTTOM)]
    public void HitTest_RightAndBottomEdgesAreMeasuredFromTheLastPixel(int coordinate, int expected)
    {
        var horizontal = expected == HitTestResult.HTRIGHT;

        // Arrange: the varying coordinate is x for the right edge, y for the bottom one.
        var point = horizontal ? new POINT(coordinate, 500) : new POINT(600, coordinate);

        Assert.Equal(expected, WindowHitTest.HitTest(point, _window, Band));
    }

    [Fact]
    public void HitTest_DeepClientPointIsClient() =>
        Assert.Equal(
            HitTestResult.HTCLIENT,
            WindowHitTest.HitTest(new POINT(600, 500), _window, Band)
        );
}
