namespace Win32BlazorWebViewAot;

/// <summary>
/// Reports that a window became, or stopped being, the active window.
/// </summary>
/// <param name="isActive">The window just became active; false when it lost activation.</param>
public sealed class WindowActivatedEventArgs(bool isActive) : EventArgs
{
    /// <summary>True while this window is the one receiving keyboard input.</summary>
    public bool IsActive { get; } = isActive;

    /// <inheritdoc />
    public override string ToString() => IsActive ? "active" : "inactive";
}

/// <summary>
/// Reports the client size a window has after a resize.
/// </summary>
/// <param name="isMinimized">The window is minimized, so this size is not one an application laid out for.</param>
/// <param name="isMaximized">The window fills the monitor work area.</param>
/// <param name="clientWidth">New client width in physical pixels.</param>
/// <param name="clientHeight">New client height in physical pixels.</param>
public sealed class WindowSizeChangedEventArgs(
    bool isMinimized,
    bool isMaximized,
    int clientWidth,
    int clientHeight
) : EventArgs
{
    /// <summary>The window is minimized.</summary>
    public bool IsMinimized { get; } = isMinimized;

    /// <summary>The window is maximized.</summary>
    public bool IsMaximized { get; } = isMaximized;

    /// <summary>New client width in physical pixels.</summary>
    public int ClientWidth { get; } = clientWidth;

    /// <summary>New client height in physical pixels.</summary>
    public int ClientHeight { get; } = clientHeight;

    /// <inheritdoc />
    public override string ToString() =>
        $"{ClientWidth}x{ClientHeight} (minimized: {IsMinimized}, maximized: {IsMaximized})";
}

/// <summary>
/// Reports the show state a window has after being minimized, maximized or restored.
/// </summary>
/// <param name="isMaximized">The window fills the monitor work area.</param>
/// <param name="isMinimized">The window is minimized.</param>
/// <remarks>
/// Neither flag set means a normal floating window. Both are read from Windows rather than from what the application asked
/// for, so Win+Up and dragging a caption to the screen edge report themselves here too.
/// </remarks>
public sealed class WindowStateChangedEventArgs(bool isMaximized, bool isMinimized) : EventArgs
{
    /// <summary>The window is maximized.</summary>
    public bool IsMaximized { get; } = isMaximized;

    /// <summary>The window is minimized.</summary>
    public bool IsMinimized { get; } = isMinimized;

    /// <inheritdoc />
    public override string ToString() =>
        IsMaximized ? "maximized"
        : IsMinimized ? "minimized"
        : "normal";
}

/// <summary>
/// Reports the DPI a window moved to, with the bounds Windows proposed for it.
/// </summary>
/// <param name="dpi">New dots per inch of the display holding the window; 96 at 100 % scale.</param>
/// <param name="suggestedBounds">Window bounds in screen coordinates, already scaled for <paramref name="dpi"/>.</param>
/// <remarks>
/// The library applies these bounds before raising the event, so they report what was done rather than a suggestion an
/// application still has to honour.
/// </remarks>
public sealed class WindowDpiChangedEventArgs(uint dpi, RECT suggestedBounds) : EventArgs
{
    /// <summary>New dots per inch; 96 at 100 % scale.</summary>
    public uint Dpi { get; } = dpi;

    /// <summary>Window bounds in screen coordinates, scaled for <see cref="Dpi"/>.</summary>
    public RECT SuggestedBounds { get; } = suggestedBounds;

    /// <inheritdoc />
    public override string ToString() =>
        $"{Dpi} dpi ({SuggestedBounds.Width}x{SuggestedBounds.Height})";
}
