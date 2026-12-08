using System.Globalization;
using System.Text.Json;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Owns the shape of a Blazor WebView IPC frame, which is an upstream implementation detail rather than a contract:
/// <c>Microsoft.AspNetCore.Components.WebView.IpcCommon</c> prefixes every message with <see cref="MessagePrefix"/> and
/// puts a message-type name — a member of its nested <c>OutgoingMessageType</c>/<c>IncomingMessageType</c> enums — first in
/// a JSON array, so the rest of this library can only reach those literals by spelling them out. This class is the single
/// place that does; nothing else here contains the prefix or a type name.
/// <para>
/// Because the format is private, an upstream change breaks call tracking with no compile error. Two things keep that loud:
/// <c>tests/Win32BlazorWebViewAot.UnitTests/BlazorIpcFrameTests.cs</c> reads these literals back out of the referenced
/// assembly at run time and fails when they move, and the dependency version is pinned in the project file.
/// </para>
/// <para>
/// The same private types are rooted by name in <c>build/rd.xml</c>, whose header carries the matching note. Both this class
/// and that file exist only while Blazor serializes IPC with reflection-based System.Text.Json; both can go away once it ships
/// source-generated serialization. This class has a second exit condition: the reason the library writes a frame at all is that
/// Blazor does not fault calls still in flight when a runtime disconnects (dotnet/aspnetcore#70392, open as of 2026-11) — once it
/// does, nothing here needs to speak the format. See the remarks on <see cref="TryReadCallId"/> for why parsing is hand-rolled
/// rather than a real JSON read.
/// </para>
/// </summary>
internal static class BlazorIpcFrame
{
    /// <summary>
    /// Mirrors the private constant <c>IpcCommon._ipcMessagePrefix</c>. Every message on the channel — in both directions —
    /// is this prefix followed by a JSON array.
    /// </summary>
    public const string MessagePrefix = "__bwv:";

    /// <summary>
    /// Mirrors <c>IpcCommon.OutgoingMessageType.BeginInvokeJS</c>: the message where .NET asks JavaScript for a value, which is
    /// what this library watches going out to know a call is in flight.
    /// </summary>
    public const string BeginInvokeJsType = "BeginInvokeJS";

    /// <summary>
    /// Mirrors <c>IpcCommon.IncomingMessageType.EndInvokeJS</c>: the message where JavaScript answers a call it was given.
    /// </summary>
    public const string EndInvokeJsType = "EndInvokeJS";

    /// <summary>
    /// Builds the frame that answers an outstanding call into JavaScript, as though the page had sent it:
    /// <c>__bwv:["EndInvokeJS",&lt;callId&gt;,false,"&lt;payload&gt;"]</c>. The last element is itself a JSON string —
    /// <c>[&lt;callId&gt;,false,"&lt;resultOrException&gt;"]</c> — because that is what
    /// <c>IpcReceiver.EndInvokeJS</c> hands to <c>Microsoft.JSInterop.Infrastructure.DotNetDispatcher.EndInvokeJS</c>, which
    /// parses it into the call id, a success flag, and either the result or the exception text.
    /// </summary>
    /// <param name="callId">The id the call was made with, as it appeared in the outgoing frame.</param>
    /// <param name="resultOrException">Plain text describing why the call failed; it is escaped, so quotes are safe.</param>
    public static string CreateEndInvokeJs(long callId, string resultOrException)
    {
        var id = callId.ToString(CultureInfo.InvariantCulture);

        // The payload DotNetDispatcher.EndInvokeJS expects from the page: [callId, wasSuccessful, resultOrException].
        // JsonEncodedText escapes a value but does not quote it, so the quotes around the text are written here.
        var invocationResult = string.Concat(
            "[",
            id,
            ",false,\"",
            JsonEncodedText.Encode(resultOrException).ToString(),
            "\"]"
        );

        // The framed message as blazor.webview.js would send it: type name first, then the transport's own envelope.
        // JsonEncodedText escapes the payload without reflection, so this stays NativeAOT-safe.
        return string.Concat(
            MessagePrefix,
            "[\"",
            EndInvokeJsType,
            "\",",
            id,
            ",false,\"",
            JsonEncodedText.Encode(invocationResult).ToString(),
            "\"]"
        );
    }

    /// <summary>
    /// Reads the call id from a framed message shaped like <c>__bwv:["TypeName",123,...</c>. Hand-rolled because a full JSON
    /// parse of every frame — most of which are render batches — would cost more than tracking is worth. Only the leading
    /// digits after the type name are read, so an unexpected shape simply reports no id instead of throwing.
    /// </summary>
    /// <param name="message">The framed message, exactly as it crossed the channel.</param>
    /// <param name="typeName">One of <see cref="BeginInvokeJsType"/> or <see cref="EndInvokeJsType"/>.</param>
    /// <param name="callId">The id on success; zero otherwise.</param>
    public static bool TryReadCallId(string message, string typeName, out long callId)
    {
        var prefix = string.Concat(MessagePrefix, "[\"", typeName, "\",");
        if (!message.StartsWith(prefix, StringComparison.Ordinal))
        {
            callId = 0;
            return false;
        }

        var start = prefix.Length;
        var end = start;
        while (end < message.Length && char.IsAsciiDigit(message[end]))
        {
            end++;
        }

        callId = 0;
        return end > start && long.TryParse(message.AsSpan(start, end - start), out callId);
    }
}
