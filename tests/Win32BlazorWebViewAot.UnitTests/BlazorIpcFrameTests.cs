using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebView;
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Guards <see cref="BlazorIpcFrame"/>, which spells out a wire format owned by <c>Microsoft.AspNetCore.Components.WebView</c>:
/// the prefix on every message and the two message-type names this library reads and writes. Nothing enforces that format from the
/// compiler side — it is a private upstream constant plus members of private enums — so these tests read it back out of the
/// referenced assembly at run time. When upstream moves, they fail here with an explanation instead of the library quietly losing
/// track of calls into JavaScript. The remaining tests pin the frame shape itself: what this class writes must be parseable as the
/// four-element array Blazor expects, whose fourth element is a JSON string holding the call id, a success flag and the text.
/// </summary>
public sealed class BlazorIpcFrameTests
{
    /// <summary>
    /// The upstream type whose private constant and nested enums define the format. Resolving it is itself part of the guard: if
    /// the type is gone, everything built on it has to be re-examined, so a missing type fails loudly rather than being skipped.
    /// </summary>
    private static Type UpstreamIpcCommon { get; } =
        typeof(WebViewManager).Assembly.GetType("Microsoft.AspNetCore.Components.WebView.IpcCommon")
        ?? throw new InvalidOperationException(
            "Microsoft.AspNetCore.Components.WebView no longer exposes IpcCommon. The private IPC format this library mirrors has moved: "
                + "update BlazorIpcFrame and the entries in build/rd.xml to match the new shape."
        );

    [Fact]
    public void MessagePrefix_MatchesTheConstantUpstreamFramesMessagesWith()
    {
        var field = UpstreamIpcCommon.GetField(
            "_ipcMessagePrefix",
            BindingFlags.NonPublic | BindingFlags.Static
        )
            ?? throw new InvalidOperationException(
                "IpcCommon no longer has a private _ipcMessagePrefix constant. The message prefix is now sourced differently: "
                    + "re-derive BlazorIpcFrame.MessagePrefix from it."
            );

        Assert.Equal(field.GetRawConstantValue(), BlazorIpcFrame.MessagePrefix);
    }

    [Fact]
    public void BeginInvokeJsType_IsStillAnUpstreamOutgoingMessageType()
    {
        var upstream = NestedEnum("OutgoingMessageType");

        Assert.Contains(BlazorIpcFrame.BeginInvokeJsType, Enum.GetNames(upstream));
    }

    [Fact]
    public void EndInvokeJsType_IsStillAnUpstreamIncomingMessageType()
    {
        var upstream = NestedEnum("IncomingMessageType");

        Assert.Contains(BlazorIpcFrame.EndInvokeJsType, Enum.GetNames(upstream));
    }

    [Fact]
    public void CreateEndInvokeJs_WritesTheFourElementFrameUpstreamExpects()
    {
        var frame = BlazorIpcFrame.CreateEndInvokeJs(
            42,
            "JavaScript interop was cancelled because the WebView was closed."
        );

        using var outer = ParseAfterPrefix(frame);
        var elements = outer.RootElement.EnumerateArray().ToArray();

        Assert.Equal(4, elements.Length);
        Assert.Equal("EndInvokeJS", elements[0].GetString());
        Assert.Equal(42, elements[1].GetInt64());
        Assert.False(elements[2].GetBoolean());

        using var payload = JsonDocument.Parse(elements[3].GetString()!);
        var fields = payload.RootElement.EnumerateArray().ToArray();

        Assert.Equal(3, fields.Length);
        Assert.Equal(42, fields[0].GetInt64());
        Assert.False(fields[1].GetBoolean());
        Assert.Equal(
            "JavaScript interop was cancelled because the WebView was closed.",
            fields[2].GetString()
        );
    }

    [Fact]
    public void CreateEndInvokeJs_KeepsFailureTextThatContainsQuotesReadable()
    {
        const string detail = "The call \"counter.Click\" failed.";

        var frame = BlazorIpcFrame.CreateEndInvokeJs(7, detail);

        using var outer = ParseAfterPrefix(frame);
        var payloadText = outer.RootElement.EnumerateArray().ElementAt(3).GetString();

        using var payload = JsonDocument.Parse(payloadText!);

        Assert.Equal(detail, payload.RootElement.EnumerateArray().ElementAt(2).GetString());
    }

    [Fact]
    public void TryReadCallId_ReadsBackTheIdFromAFrameThisClassBuilt()
    {
        var frame = BlazorIpcFrame.CreateEndInvokeJs(long.MaxValue, "cancelled");

        Assert.True(
            BlazorIpcFrame.TryReadCallId(frame, BlazorIpcFrame.EndInvokeJsType, out var callId)
        );
        Assert.Equal(long.MaxValue, callId);
    }

    [Theory]
    [InlineData(
        "__bwv:[\"BeginInvokeJS\",7,\"My.Assembly\",\"My.Type.Method\"]",
        BlazorIpcFrame.BeginInvokeJsType,
        true,
        7
    )]
    [InlineData(
        "__bwv:[\"EndInvokeJS\",0,false,\"[0,true,null]\"]",
        BlazorIpcFrame.EndInvokeJsType,
        true,
        0
    )]
    [InlineData(
        "__bwv:[\"BeginInvokeJS\",9223372036854775807,\"a\",\"b\"]",
        BlazorIpcFrame.BeginInvokeJsType,
        true,
        long.MaxValue
    )]
    [InlineData("__bwv:[\"RenderBatch\",{ }]", BlazorIpcFrame.BeginInvokeJsType, false, 0)] // a batch is not a call
    [InlineData(
        "__bwv:[\"BeginInvokeJS\",7,\"a\",\"b\"]",
        BlazorIpcFrame.EndInvokeJsType,
        false,
        0
    )] // wrong type name
    [InlineData("[\"BeginInvokeJS\",7,\"a\",\"b\"]", BlazorIpcFrame.BeginInvokeJsType, false, 0)] // unframed message
    [InlineData("__bwv:[\"BeginInvokeJS\",x7]", BlazorIpcFrame.BeginInvokeJsType, false, 0)] // id must be digits
    [InlineData("__bwv:[\"BeginInvokeJS\"]", BlazorIpcFrame.BeginInvokeJsType, false, 0)] // no id at all
    [InlineData("developer-message", BlazorIpcFrame.BeginInvokeJsType, false, 0)] // unrelated channel traffic
    public void TryReadCallId_OnlyAcceptsAFramedMessageOfTheRequestedType(
        string message,
        string typeName,
        bool expected,
        long expectedId
    )
    {
        var found = BlazorIpcFrame.TryReadCallId(message, typeName, out var callId);

        Assert.Equal(expected, found);
        Assert.Equal(expected ? expectedId : 0, callId);
    }

    /// <summary>Parses the JSON array that follows the transport prefix, which is what upstream deserializes.</summary>
    private static JsonDocument ParseAfterPrefix(string frame)
    {
        Assert.StartsWith(BlazorIpcFrame.MessagePrefix, frame, StringComparison.Ordinal);
        return JsonDocument.Parse(frame[BlazorIpcFrame.MessagePrefix.Length..]);
    }

    private static Type NestedEnum(string name) =>
        UpstreamIpcCommon.GetNestedType(name)
        ?? throw new InvalidOperationException(
            $"IpcCommon no longer has a nested {name} enum. Its members are serialized by name into every frame: "
                + "re-derive the type names in BlazorIpcFrame from the replacement."
        );
}
