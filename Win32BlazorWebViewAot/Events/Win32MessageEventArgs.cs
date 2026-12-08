namespace Win32BlazorWebViewAot;

/// <summary>
/// Reports a message the library does not handle, and lets the subscriber answer it.
/// </summary>
/// <param name="message">The window message identifier.</param>
/// <param name="wParam">First message parameter, as Windows delivered it.</param>
/// <param name="lParam">Second message parameter, as Windows delivered it.</param>
/// <remarks>
/// <para>
/// Raised for a message that reached the end of routing: not one of the messages this window handles itself, and not claimed by
/// <see cref="Win32Window.TryHandleMessage"/>. A hot key, a tray-icon callback, <c>WM_POWERBROADCAST</c>, a device or theme change
/// arrives here rather than being answered by Windows behind the application's back.
/// </para>
/// <para>
/// Set <see cref="Handled"/> to answer instead of calling <c>DefWindowProcW</c>. Leaving it false means "Windows decides", which is
/// what every message that nobody wants still needs — dropping a message Windows expects an answer for misbehaves in ways that are
/// hard to trace back.
/// </para>
/// </remarks>
public sealed class Win32MessageEventArgs(uint message, nint wParam, nint lParam) : EventArgs
{
    /// <summary>The window message identifier.</summary>
    public uint Message { get; } = message;

    /// <summary>First message parameter.</summary>
    public nint WParam { get; } = wParam;

    /// <summary>Second message parameter.</summary>
    public nint LParam { get; } = lParam;

    /// <summary>
    /// True once a subscriber has answered. The window then returns <see cref="Result"/> instead of asking Windows.
    /// </summary>
    public bool Handled { get; set; }

    /// <summary>The answer to return, read only when <see cref="Handled"/> is true. Zero by default.</summary>
    public nint Result { get; set; }

    /// <inheritdoc />
    public override string ToString() => $"0x{Message:X4} (handled: {Handled}, result: {Result})";
}
