using DirectN;
using DirectN.Extensions.Utilities; // MessageDecoder: the WM_* constants the library switches on
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the rules behind this library's private window messages (<see cref="PrivateMessages"/> and the guards on
/// <see cref="Win32Window"/>). A message id in the <c>WM_APP</c> range is a fixed number, so any process that can post to
/// the window can name it: one carrying the dispose slot tore the window down, and one carrying the constructed slot re-ran
/// the construction hook. Registered ids are not guessable numbers, and a per-window token rejects a posted dispose that did
/// not come from this window's own <c>Dispose</c>. The rules here are the parts that need no window to check.
/// </summary>
public sealed class PrivateMessageTokenTests
{
    [Fact]
    public void RegisteredIds_AreDistinctFromEachOther()
    {
        Assert.NotEqual(PrivateMessages.Constructed, PrivateMessages.DisposeRequested);
    }

    [Fact]
    public void RegisteredIds_ReplaceTheFixedWmAppSlots()
    {
        // The old ids were WM_APP+1 and WM_APP+2. A registered id is handed out by user32, so neither fixed slot may still
        // answer as one of these messages — that is what takes the guesswork out of posting one.
        Assert.NotEqual(ExtraWindowMessages.WM_APP + 1, PrivateMessages.Constructed);
        Assert.NotEqual(ExtraWindowMessages.WM_APP + 2, PrivateMessages.DisposeRequested);
    }

    [Fact]
    public void IsMine_AnswersOnlyForTheRegisteredIds()
    {
        Assert.True(PrivateMessages.IsMine(PrivateMessages.Constructed));
        Assert.True(PrivateMessages.IsMine(PrivateMessages.DisposeRequested));

        // The message queue's wake-up slot stays where it is, and ordinary messages are not claimed.
        Assert.False(PrivateMessages.IsMine(ExtraWindowMessages.WM_APP));
        Assert.False(PrivateMessages.IsMine(MessageDecoder.WM_CLOSE));
    }

    [Fact]
    public void NewDisposeToken_TwoDraws_Differ()
    {
        Assert.NotEqual(Win32Window.NewDisposeToken(), Win32Window.NewDisposeToken());
    }

    [Fact]
    public void NewDisposeToken_NeverReturnsZero()
    {
        // Zero is the value a post carries when nobody set lParam, so a token of zero would accept an untagged request.
        for (var i = 0; i < 10_000; i++)
        {
            Assert.NotEqual(0u, Win32Window.NewDisposeToken());
        }
    }

    [Fact]
    public void DisposeTokenMatches_AcceptsOnlyItsOwnValue()
    {
        Assert.True(Win32Window.DisposeTokenMatches(expected: 42, received: 42));
        Assert.False(Win32Window.DisposeTokenMatches(expected: 42, received: 43));

        // A post with no lParam at all is the shape a foreign request has.
        Assert.False(Win32Window.DisposeTokenMatches(expected: 42, received: 0));
    }

    [Fact]
    public void ShouldRaiseConstructed_FirstArrivalOnly()
    {
        Assert.True(Win32Window.ShouldRaiseConstructed(alreadyRaised: false));
        Assert.False(Win32Window.ShouldRaiseConstructed(alreadyRaised: true));
    }
}
