namespace Win32BlazorWebViewAot;

/// <summary>
/// Carries a failure that nobody awaited, so the application decides whether the process continues. Work you awaited yourself is
/// not reported here — its task faults and you catch it.
/// </summary>
public sealed class BlazorWebViewUnhandledExceptionEventArgs(Exception exception) : EventArgs
{
    /// <summary>The exception.</summary>
    public Exception Exception { get; } =
        exception ?? throw new ArgumentNullException(nameof(exception));

    /// <summary>
    /// Set it to keep the process alive. Otherwise the exception is promoted to an unhandled exception, which is what
    /// a crash reporter or debugger expects for a real bug.
    /// </summary>
    public bool Handled { get; set; }
}
