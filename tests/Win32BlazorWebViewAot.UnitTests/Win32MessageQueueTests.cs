using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the message-id rule used by the drain's input-yield pass in <see cref="Win32MessageQueue"/>. The pass may only take keyboard
/// and mouse messages, because taking anything else runs that message's window procedure re-entrantly inside the queue's own window
/// procedure: a <c>WM_SYSCOMMAND</c> move loop, a menu loop or a dialog initialization then blocks the drain for its whole duration and
/// every wake-up posted meanwhile is merely re-posted. The old bound was one contiguous range, which both took those control messages
/// and stopped short of <c>WM_MOUSEWHEEL</c>. Everything that needs a live queue (the peek/remove loop itself) belongs to the
/// real-window tests rather than here.
/// </summary>
public sealed class Win32MessageQueueTests
{
    // WM_KEYFIRST..WM_UNICHAR: WM_KEYDOWN, WM_KEYUP, WM_CHAR, WM_DEADCHAR, WM_SYSKEYDOWN, WM_SYSKEYUP, WM_SYSCHAR, WM_SYSDEADCHAR, WM_UNICHAR.
    [Theory]
    [InlineData(0x0100)]
    [InlineData(0x0101)]
    [InlineData(0x0102)]
    [InlineData(0x0103)]
    [InlineData(0x0104)]
    [InlineData(0x0105)]
    [InlineData(0x0106)]
    [InlineData(0x0107)]
    [InlineData(0x0109)]
    public void IsDrainInputMessage_KeyboardMessage_IsTaken(uint messageId) =>
        Assert.True(Win32MessageQueue.IsDrainInputMessage(messageId));

    // WM_MOUSEMOVE, the button messages, then the ids past the old bound of 0x0209: wheel, both XBUTTONs and horizontal wheel.
    [Theory]
    [InlineData(0x0200)]
    [InlineData(0x0201)]
    [InlineData(0x0202)]
    [InlineData(0x0203)]
    [InlineData(0x0204)]
    [InlineData(0x0205)]
    [InlineData(0x0206)]
    [InlineData(0x0207)]
    [InlineData(0x0208)]
    [InlineData(0x0209)]
    [InlineData(0x020A)]
    [InlineData(0x020B)]
    [InlineData(0x020C)]
    [InlineData(0x020D)]
    [InlineData(0x020E)]
    public void IsDrainInputMessage_MouseMessageIncludingWheel_IsTaken(uint messageId) =>
        Assert.True(Win32MessageQueue.IsDrainInputMessage(messageId));

    // Control messages that sat inside the old range. Each one either starts a modal loop (system command, menu) or is not keyboard or
    // mouse input at all (timer, scroll, dialog and color requests). The IME ids stay queued for the pump.
    [Theory]
    [InlineData(0x010D)] // WM_IME_STARTCOMPOSITION
    [InlineData(0x010E)] // WM_IME_ENDCOMPOSITION
    [InlineData(0x010F)] // WM_IME_COMPOSITION
    [InlineData(0x0110)] // WM_INITDIALOG
    [InlineData(0x0111)] // WM_COMMAND
    [InlineData(0x0112)] // WM_SYSCOMMAND
    [InlineData(0x0113)] // WM_TIMER
    [InlineData(0x0114)] // WM_HSCROLL
    [InlineData(0x0115)] // WM_VSCROLL
    [InlineData(0x0116)] // WM_INITMENU
    [InlineData(0x011F)] // WM_MENUSELECT
    [InlineData(0x0129)] // WM_ENTERIDLE
    [InlineData(0x0132)] // WM_CTLCOLORMSG
    [InlineData(0x0138)] // WM_CTLCOLORSTATIC
    public void IsDrainInputMessage_ControlMessageInsideOldRange_IsLeftQueued(uint messageId) =>
        Assert.False(Win32MessageQueue.IsDrainInputMessage(messageId));

    [Fact]
    public void IsDrainInputMessage_ImeChar_IsLeftQueued() =>
        // WM_IME_CHAR (0x0286) lies outside both spans, so the pump handles it and offers it to the browser before translating.
        Assert.False(Win32MessageQueue.IsDrainInputMessage(0x0286));

    [Theory]
    [InlineData(0x0012)] // WM_QUIT — must stay in the queue for GetMessage to end the pump
    [InlineData(0x000F)] // WM_PAINT
    [InlineData(0x00FF)] // one below the keyboard span
    public void IsDrainInputMessage_OutsideBothSpans_IsLeftQueued(uint messageId) =>
        Assert.False(Win32MessageQueue.IsDrainInputMessage(messageId));

    [Fact]
    public void IsDrainInputMessage_AboveHorizontalWheel_IsLeftQueued() =>
        // WM_NCLBUTTONDOWN starts the span of non-client messages; resizing must not run inside a drain.
        Assert.False(Win32MessageQueue.IsDrainInputMessage(0x020F));

    [Fact]
    public void IsDrainInputMessage_Zero_IsLeftQueued() =>
        Assert.False(Win32MessageQueue.IsDrainInputMessage(0));
}
