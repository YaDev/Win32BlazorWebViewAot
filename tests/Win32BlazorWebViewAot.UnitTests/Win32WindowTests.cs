using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the decisions of <see cref="Win32Window"/> that are pure rules. Dragging a borderless window enters a modal move loop,
/// so the page never sees a DOM <c>dblclick</c> on the title bar; the library re-detects the second click itself and this is the
/// rule it uses — two clicks within the system double-click time, close enough together to still be aimed at the same caption
/// button. Likewise whether <see cref="Win32Window.Run"/> should put its window on screen: the application's last visibility call
/// wins, and a window already showing is not shown again. Everything that needs a live window handle (the drag loop itself, resize
/// cursors, capture, the <c>ShowWindow</c> call) belongs to the real-window tests rather than here.
/// </summary>
public sealed class Win32WindowTests
{
    [Fact]
    public void IsCaptionDoubleClick_InsideTimeAndRectangle_ReturnsTrue() =>
        Assert.True(
            Win32Window.IsCaptionDoubleClick(
                elapsedMs: 50,
                dx: 2,
                dy: 2,
                doubleClickTimeMs: 500,
                widthPx: 62,
                heightPx: 62
            )
        );

    [Fact]
    public void IsCaptionDoubleClick_AfterDoubleClickTime_ReturnsFalse() =>
        Assert.False(
            Win32Window.IsCaptionDoubleClick(
                elapsedMs: 500,
                dx: 2,
                dy: 2,
                doubleClickTimeMs: 500,
                widthPx: 62,
                heightPx: 62
            )
        );

    [Fact]
    public void IsCaptionDoubleClick_OutsideDoubleClickRectangle_ReturnsFalse() =>
        // Half the caption width is the tolerance; a click that drifted past it aimed at a different button.
        Assert.False(
            Win32Window.IsCaptionDoubleClick(
                elapsedMs: 50,
                dx: 32,
                dy: 0,
                doubleClickTimeMs: 500,
                widthPx: 62,
                heightPx: 62
            )
        );

    [Fact]
    public void IsCaptionDoubleClick_OutsideDoubleClickRectangleVertically_ReturnsFalse() =>
        Assert.False(
            Win32Window.IsCaptionDoubleClick(
                elapsedMs: 50,
                dx: 0,
                dy: 32,
                doubleClickTimeMs: 500,
                widthPx: 62,
                heightPx: 62
            )
        );

    [Fact]
    public void IsCaptionDoubleClick_NegativeDeltasWithinRectangle_ReturnsTrue() =>
        Assert.True(
            Win32Window.IsCaptionDoubleClick(
                elapsedMs: 50,
                dx: -20,
                dy: -20,
                doubleClickTimeMs: 500,
                widthPx: 62,
                heightPx: 62
            )
        );

    [Fact]
    public void IsCaptionDoubleClick_NegativeElapsed_ReturnsFalse() =>
        // A negative elapsed time means the tick count wrapped; comparing it as unsigned would accept almost any gap.
        Assert.False(
            Win32Window.IsCaptionDoubleClick(
                elapsedMs: -1,
                dx: 2,
                dy: 2,
                doubleClickTimeMs: 500,
                widthPx: 62,
                heightPx: 62
            )
        );

    [Fact]
    public void ShouldShowAtRun_NeverToldOtherwise_ShowsTheWindow() =>
        // The common case: an application created a window and never said anything about visibility.
        Assert.True(Win32Window.ShouldShowAtRun(showRequested: true, isVisible: false));

    [Fact]
    public void ShouldShowAtRun_HiddenBeforeRun_StaysOffScreen() =>
        // A tray application, or a splash that is not due yet, said so with Hide().
        Assert.False(Win32Window.ShouldShowAtRun(showRequested: false, isVisible: false));

    [Fact]
    public void ShouldShowAtRun_ShownAgainAfterHide_ShowsTheWindow() =>
        // Last call wins in both directions — Show() after Hide() is an application changing its mind.
        Assert.True(Win32Window.ShouldShowAtRun(showRequested: true, isVisible: false));

    [Fact]
    public void ShouldShowAtRun_AlreadyVisible_DoesNotShowAgain() =>
        // Code that still calls Show() before Run() gets no second show pass, so nothing repaints for nothing.
        Assert.False(Win32Window.ShouldShowAtRun(showRequested: true, isVisible: true));

    [Fact]
    public void ShouldShowAtRun_HiddenButVisible_LeavesItAlone() =>
        // The application asked for hidden; if it is somehow showing, that is the application's doing and no cue to show it again.
        Assert.False(Win32Window.ShouldShowAtRun(showRequested: false, isVisible: true));

    [Fact]
    public void ResolveMinimumTrackSize_ApplicationValue_WinsOverEveryDefault() =>
        // A minimum of 64px is used as written: the built-in floor is a default, not a constraint.
        Assert.Equal(
            64,
            Win32Window.ResolveMinimumTrackSize(
                requested: 64,
                windowsDefault: 0,
                builtInMinimum: 200
            )
        );

    [Fact]
    public void ResolveMinimumTrackSize_NothingRequested_KeepsTheBuiltInFloor() =>
        Assert.Equal(
            200,
            Win32Window.ResolveMinimumTrackSize(
                requested: null,
                windowsDefault: 0,
                builtInMinimum: 200
            )
        );

    [Fact]
    public void ResolveMinimumTrackSize_NothingRequestedAndWindowsLarger_KeepsTheLargerValue() =>
        // The behaviour with no limit set is unchanged: Windows' own minimum is never lowered.
        Assert.Equal(
            350,
            Win32Window.ResolveMinimumTrackSize(
                requested: null,
                windowsDefault: 350,
                builtInMinimum: 200
            )
        );

    [Fact]
    public void ResolveMinimumTrackSize_InvertedPair_StillReturnsTheRequestedMinimum() =>
        // A minimum above the maximum is passed through untouched — rewriting either value would leave no trace of what was requested.
        Assert.Equal(
            900,
            Win32Window.ResolveMinimumTrackSize(
                requested: 900,
                windowsDefault: 0,
                builtInMinimum: 200
            )
        );

    [Theory]
    [InlineData(0, null)]
    [InlineData(640, 640)]
    [InlineData(-5, -5)] // Only 0 is the spelling of "no limit"; any other value reaches Windows as written.
    public void ResolveLimit_ZeroMeansNoLimit(int value, int? expected) =>
        Assert.Equal(expected, Win32Window.ResolveLimit(value));

    [Fact]
    public void ResolveCenteredOrigin_AnchorIsWorkArea_PlacesTheWindowInTheMiddle() =>
        Assert.Equal(
            new DirectN.POINT { x = 560, y = 240 },
            Win32Window.ResolveCenteredOrigin(WorkArea(), WorkArea(), width: 800, height: 600)
        );

    [Fact]
    public void ResolveCenteredOrigin_AnchorBeyondTheEdge_ClampsInsideTheWorkArea() =>
        // An owner parked in the bottom-right corner would otherwise leave the centred window partly off screen.
        Assert.Equal(
            new DirectN.POINT { x = 1120, y = 480 },
            Win32Window.ResolveCenteredOrigin(
                WorkArea(),
                Anchor(left: 1800, top: 1000, width: 600, height: 600),
                width: 800,
                height: 600
            )
        );

    [Fact]
    public void ResolveCenteredOrigin_NegativeWorkAreaOffset_KeepsTheWindowInsideIt() =>
        // A monitor left of the primary one has negative coordinates; clamping to zero would put the window on the wrong display.
        Assert.Equal(
            new DirectN.POINT { x = -850, y = -330 },
            Win32Window.ResolveCenteredOrigin(
                WorkArea(left: -1000, top: -400, right: 0, bottom: 600),
                Anchor(-900, -350, 800, 600),
                width: 700,
                height: 560
            )
        );

    [Fact]
    public void ResolveCenteredOrigin_WindowLargerThanTheWorkArea_StartsAtItsTopLeft() =>
        // No origin places such a window fully inside; the work area's top-left leaves the largest part visible.
        Assert.Equal(
            new DirectN.POINT { x = 0, y = 0 },
            Win32Window.ResolveCenteredOrigin(WorkArea(), WorkArea(), width: 4000, height: 3000)
        );

    // A composition-hosted browser has no child window to receive keys, so it is offered the messages that can carry text or a traversal
    // command before translation. Offering any other id costs one COM call per message and never returns true.
    [Theory]
    [InlineData(0x0100)] // WM_KEYDOWN
    [InlineData(0x0102)] // WM_CHAR
    [InlineData(0x0104)] // WM_SYSKEYDOWN — Alt combinations are browser accelerators
    [InlineData(0x0109)] // WM_UNICHAR
    [InlineData(0x010D)] // WM_IME_STARTCOMPOSITION
    [InlineData(0x010E)] // WM_IME_ENDCOMPOSITION
    [InlineData(0x010F)] // WM_IME_COMPOSITION
    public void NeedsBrowserAccelerator_TextOrTraversalMessage_IsOffered(uint messageId) =>
        Assert.True(Win32Window.NeedsBrowserAccelerator(messageId));

    [Theory]
    [InlineData(0x000F)] // WM_PAINT
    [InlineData(0x0084)] // WM_NCHITTEST
    [InlineData(0x0111)] // WM_COMMAND
    [InlineData(0x0113)] // WM_TIMER
    [InlineData(0x0200)] // WM_MOUSEMOVE — pointer input reaches the browser through its own forwarding, not this step
    [InlineData(0x020A)] // WM_MOUSEWHEEL
    public void NeedsBrowserAccelerator_OtherMessage_IsNotOffered(uint messageId) =>
        Assert.False(Win32Window.NeedsBrowserAccelerator(messageId));

    // Close is a decision over three facts: whether a close is already under way, whether the application cancelled this one
    // (Closing event or OnCloseRequested), and whether destruction has to wait for asynchronous teardown.
    [Fact]
    public void DecideClose_FirstCloseWithNothingInItsWay_DestroyNow() =>
        Assert.Equal(
            Win32Window.CloseDecision.DestroyNow,
            Win32Window.DecideClose(
                alreadyClosing: false,
                cancelledByApp: false,
                defersDestruction: false
            )
        );

    [Fact]
    public void DecideClose_FirstCloseCancelledByApplication_Cancelled() =>
        // A cancelled close destroys nothing and, because HandleClose clears the latch on this answer, leaves the window able
        // to be closed again later.
        Assert.Equal(
            Win32Window.CloseDecision.Cancelled,
            Win32Window.DecideClose(
                alreadyClosing: false,
                cancelledByApp: true,
                defersDestruction: false
            )
        );

    [Fact]
    public void DecideClose_CancelAfterACloseIsUnderWay_Ignored() =>
        // The first close owns the shutdown. A later WM_CLOSE — a second Alt+F4, a taskbar "close window" — must not run the
        // hooks again, and must not cancel a teardown already in flight either.
        Assert.Equal(
            Win32Window.CloseDecision.Ignore,
            Win32Window.DecideClose(
                alreadyClosing: true,
                cancelledByApp: true,
                defersDestruction: false
            )
        );

    [Fact]
    public void DecideClose_SecondCloseWhileTeardownDefers_Ignored() =>
        Assert.Equal(
            Win32Window.CloseDecision.Ignore,
            Win32Window.DecideClose(
                alreadyClosing: true,
                cancelledByApp: false,
                defersDestruction: true
            )
        );

    [Fact]
    public void DecideClose_FirstCloseThatDefers_Defer() =>
        // Teardown of a live view is asynchronous: the owner calls DestroyWindow itself once that work finishes.
        Assert.Equal(
            Win32Window.CloseDecision.Defer,
            Win32Window.DecideClose(
                alreadyClosing: false,
                cancelledByApp: false,
                defersDestruction: true
            )
        );

    [Fact]
    public void DecideClose_CancelAndDeferTogether_CancelledWins() =>
        // A cancelling handler means "stay open", so nothing may be scheduled for destruction; the defer answer would leave a
        // window that is closing but was never asked to close again.
        Assert.Equal(
            Win32Window.CloseDecision.Cancelled,
            Win32Window.DecideClose(
                alreadyClosing: false,
                cancelledByApp: true,
                defersDestruction: true
            )
        );

    private static DirectN.RECT WorkArea(
        int left = 0,
        int top = 0,
        int right = 1920,
        int bottom = 1080
    ) =>
        new()
        {
            left = left,
            top = top,
            right = right,
            bottom = bottom,
        };

    private static DirectN.RECT Anchor(int left, int top, int width, int height) =>
        new()
        {
            left = left,
            top = top,
            right = left + width,
            bottom = top + height,
        };
}
