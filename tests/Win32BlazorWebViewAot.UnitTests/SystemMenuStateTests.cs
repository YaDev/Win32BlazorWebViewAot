using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the rule behind <see cref="Win32Window.ShowSystemMenu"/>: which system-menu items are enabled for a given window
/// state. A borderless window has no other way to reach this menu, so its items have to read like the native ones —
/// Minimize is dead only while minimized, and Move/Size are dead only while maximized. Everything that needs a live menu
/// handle (the gray flags themselves, tracking, the chosen command) belongs to the real-window harness instead of here.
/// </summary>
public sealed class SystemMenuStateTests
{
    [Fact]
    public void ComputeSystemMenuStates_NormalWindow_EnablesEveryItemExceptRestore()
    {
        var states = Win32Window.ComputeSystemMenuStates(isMaximized: false, isMinimized: false);

        Assert.True(states.Minimize);
        Assert.True(states.Maximize);
        Assert.False(states.Restore);
        Assert.True(states.Move);
        Assert.True(states.Size);
    }

    [Fact]
    public void ComputeSystemMenuStates_Maximized_KeepsMinimizeAndRestoreEnabled()
    {
        var states = Win32Window.ComputeSystemMenuStates(isMaximized: true, isMinimized: false);

        Assert.True(states.Minimize);
        Assert.False(states.Maximize);
        Assert.True(states.Restore);
        Assert.False(states.Move);
        Assert.False(states.Size);
    }

    [Fact]
    public void ComputeSystemMenuStates_Minimized_DisablesOnlyMinimize()
    {
        var states = Win32Window.ComputeSystemMenuStates(isMaximized: false, isMinimized: true);

        Assert.False(states.Minimize);
        Assert.False(states.Maximize);
        Assert.True(states.Restore);
        Assert.True(states.Move);
        Assert.True(states.Size);
    }
}
