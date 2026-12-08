// A top-level native window: HWND, message pump, borderless frame, DPI, resize hit-testing and the input hooks a
// composition-hosted WebView needs. It knows nothing about Blazor.

using System.Runtime.CompilerServices;

namespace Win32BlazorWebViewAot;

/// <summary>
/// A native Win32 top-level window with its own message loop, independent of any UI framework.
/// </summary>
/// <remarks>
/// <para>
/// The window is created on the calling thread, which must be an STA thread; WebView2 and the composition tree are
/// both thread-affine. Create, use and dispose a window on that single thread.
/// </para>
/// <para>
/// Subclasses hook individual messages by overriding the <c>On*</c> methods. <see cref="BlazorWebViewWindow"/> uses
/// them to drive a <see cref="BlazorWebView"/>; <see cref="CompositionWebViewHost"/> is attached through
/// <see cref="AttachComposition"/>.
/// </para>
/// <para>
/// The class is split into themed partial files: this one holds creation, visibility and the message loop;
/// <c>Win32Window.MessageHandling.cs</c> the routing and <c>On*</c> hooks; <c>Win32Window.Input.cs</c> pointer
/// input and cursors; <c>Win32Window.Chrome.cs</c> DWM, non-client sizing, hit-testing and the system menu;
/// <c>Win32Window.Icon.cs</c> icon application; <c>Win32Window.Composition.cs</c> the composition surface.
/// Add a new member to the file for its theme.
/// </para>
/// </remarks>
public partial class Win32Window : IDisposable
{
    /// <summary>
    /// Whether creating a window makes the process per-monitor DPI aware (v2). Leave it <see langword="true"/> — that is what
    /// keeps the page correctly scaled on a high-DPI monitor, and it is the default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set it to <see langword="false"/> before creating any window when the process sets its own awareness — through an
    /// application manifest that declares <c>dpiAwareness</c>, or a <c>SetProcessDpiAwarenessContext</c> call at startup. Only
    /// the first such call takes effect and later ones fail, so a library attempt arriving second fails quietly. The switch
    /// records that decision in code instead of leaving it to call order.
    /// </para>
    /// <para>
    /// Process-wide and irreversible once a window exists: changing it afterwards cannot undo the value the first call set, so
    /// this is a startup setting, not a per-window one.
    /// </para>
    /// </remarks>
    public static bool ManagesProcessDpiAwareness { get; set; } = true;

    private readonly WINDOW_STYLE _style;

    private readonly WINDOW_EX_STYLE _extendedStyle;

    private string _title = string.Empty;

    private CompositionWebViewHost? _composition;

    private HCURSOR _webViewCursor;

    private bool _isMouseTracking;

    private bool _hasMouseCapture;

    private bool _closeRequested;

    // The show state last reported by WM_SIZE. StateChanged fires on a change of this value, not on every step of a border
    // drag.
    private WindowShowState _showState;

    /// <summary>
    /// Whether <see cref="Run"/> should still put this window on screen. Only <see cref="Show"/> and <see cref="Hide"/> write
    /// it, so the last of those calls before <see cref="Run"/> is what decides; after that the value is never read again.
    /// </summary>
    private bool _showAtRun = true;

    private bool _isDisposed;

    // Set when the constructed message has already raised OnConstructed, so a second arrival changes nothing.
    private bool _constructedRaised;

    // Names this window in the dispose request it posts to itself; see DisposeTokenMatches.
    private readonly DisposeToken _disposeToken = new(NewDisposeToken());

    /// <summary>Creates a window. Nothing is sent to the message loop until <see cref="Show"/> or <see cref="Run"/>.</summary>
    /// <param name="title">The caption (taskbar text and Alt+Tab label).</param>
    /// <param name="style">
    /// Window styles; defaults to <see cref="WindowStyles.TitleBar"/>, so Windows draws a normal title bar. Pass
    /// <see cref="WindowStyles.Borderless"/> (or use <see cref="BorderlessWin32Window"/>) to give the page the whole window.
    /// The chrome-dependent message handling follows this value — see <see cref="Chrome"/>.
    /// </param>
    /// <param name="extendedStyle">Extended styles; defaults to <c>WS_EX_NOREDIRECTIONBITMAP</c>.</param>
    /// <param name="rect">Initial window rectangle in physical pixels, or <see langword="null"/> for the system default
    /// position.</param>
    /// <exception cref="InvalidOperationException">The calling thread is not STA, or the window could not be
    /// created.</exception>
    public Win32Window(
        string? title = null,
        WINDOW_STYLE style = WindowStyles.TitleBar,
        WINDOW_EX_STYLE extendedStyle = WindowStyles.Composition,
        RECT? rect = null
    )
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            throw new InvalidOperationException(
                "A window must be created on an STA thread. Mark the entry point with [STAThread]."
            );
        }

        Title = title ?? string.Empty;
        _style = style;
        _extendedStyle = extendedStyle;

        // Awareness is the one setting here that a host may want to settle itself, and it cannot be taken back once asked for.
        _ = WindowDpiHelper.TryEnsurePerMonitorDpiAwareness(ManagesProcessDpiAwareness);

        WindowProcedure.EnsureRegistered();

        // WM_CREATE and the first WM_NCCALCSIZE arrive from inside CreateWindowExW, before a handle exists to map.
        WindowProcedure.BeginCreation(this);
        try
        {
            // Windows copies the class name and the caption, so both buffers are released as soon as the call returns.
            var className = NativeText.From(WindowProcedure.ClassName);
            var caption = NativeText.From(Title);
            try
            {
                Handle = Native.CreateWindowExW(
                    _extendedStyle,
                    className.Value,
                    caption.Value,
                    _style,
                    rect?.left ?? CW_USEDEFAULT,
                    rect?.top ?? CW_USEDEFAULT,
                    rect?.Width ?? CW_USEDEFAULT,
                    rect?.Height ?? CW_USEDEFAULT,
                    HWND.Null,
                    default,
                    WindowProcedure.ModuleInstance,
                    IntPtr.Zero
                );
            }
            finally
            {
                className.Dispose();
                caption.Dispose();
            }

            if (Handle.Value == 0)
            {
                throw new InvalidOperationException(
                    $"CreateWindowExW failed with Win32 error {Marshal.GetLastWin32Error()}."
                );
            }
        }
        finally
        {
            WindowProcedure.EndCreation();
        }

        WindowProcedure.Add(Handle, this);

        // The set this window counts toward, kept on the instance: see ThreadWindows.
        _threadWindows = ThreadWindows.Join(this);

        Dpi = WindowDpiHelper.GetWindowDpi(Handle);
        ApplyCornerPreference();

        // Registered ids are resolved here rather than on first dispatch: a failure to register one is a window that cannot be
        // built safely, and the constructor is where that belongs instead of inside the window procedure.
        _ = PrivateMessages.Constructed;
        _ = PrivateMessages.DisposeRequested;

        // Posting — not calling — is the whole point: no loop can retrieve a posted message until this thread pumps, by which
        // time every constructor for the object has returned. See OnConstructed. If PostMessageW fails (window destruction or
        // resource exhaustion) the hook simply does not run; there is no logger in hand this early to say so.
        _ = Native.PostMessageW(Handle, PrivateMessages.Constructed);
    }

    private const int CW_USEDEFAULT = unchecked((int)0x80000000);

    /// <summary>The window handle. Never zero after a successful construction.</summary>
    public HWND Handle { get; private set; }

    /// <summary>
    /// Records the handle Windows hands to the window procedure during creation. CreateWindowExW sends WM_NCCREATE,
    /// WM_NCCALCSIZE and WM_CREATE before it returns a value, and answering them through DefWindowProcW with the
    /// still-zero property fails (WM_NCCREATE returning FALSE is exactly the error-1400 creation failure), so the
    /// procedure adopts the live hwnd parameter into the property as soon as it is known.
    /// </summary>
    internal void AdoptCreationHandle(HWND hwnd) => Handle = hwnd;

    /// <summary>The current DPI of the window (96 at 100%, 144 at 150%).</summary>
    public uint Dpi { get; private set; }

    /// <summary>
    /// Whether Windows draws a caption on this window or the page owns the whole frame. Read straight off the styles
    /// given to <c>CreateWindowExW</c>, so it is fixed for the life of the HWND.
    /// </summary>
    internal WindowChrome Chrome =>
        WindowStyles.HasTitleBar(_style) ? WindowChrome.TitleBar : WindowChrome.Borderless;

    /// <summary>Whether Windows draws this window's title bar. Convenience over <see cref="Chrome"/>.</summary>
    protected bool HasNativeTitleBar => Chrome == WindowChrome.TitleBar;

    /// <summary>The caption text (taskbar and Alt+Tab label), even though no frame draws it.</summary>
    /// <exception cref="InvalidOperationException">Set from a thread other than the one that created the window.</exception>
    public string Title
    {
        get => _title;
        set
        {
            ThrowIfNotOnOwnerThread();
            _title = value ?? string.Empty;
            if (!_isDisposed && Handle.Value != 0)
            {
                var text = NativeText.From(_title);
                try
                {
                    _ = Native.SetWindowTextW(Handle, text.Value);
                }
                finally
                {
                    text.Dispose();
                }
            }
        }
    }

    private WindowIcon? _icon;

    // True when the installed handles came from LoadImageW with LR_SHARED: they belong to the module, not to this window,
    // so DestroyIcon must leave them alone — every window showing the application icon shares them.
    private bool _iconsShared;

    // The live windows of the thread that created this one, joined during construction and left on teardown (ThreadWindows).
    private List<Win32Window>? _threadWindows;

    // Captured while the constructor runs, which is the only thread that can create a window: everything Windows owns for
    // this HWND — DestroyWindow, the composition host's COM objects — has to be released there (see Dispose).
    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;

    // The members below touch window state that carries no lock — caption text, the icon handles being replaced under a paint,
    // the visibility flag the loop reads — so a foreign thread is refused instead of leaving two threads editing one window.
    private void ThrowIfNotOnOwnerThread([CallerMemberName] string? member = null)
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
        {
            throw new InvalidOperationException(
                $"{member} must be called on the thread that created this window."
            );
        }
    }

    /// <summary>
    /// The icon shown in this window's title bar, the taskbar button and Alt+Tab. Assign any <see cref="WindowIcon"/>;
    /// assign <see langword="null"/> to fall back to the executable's own icon. Windows keeps its own copy once set.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Like <see cref="Title"/>, this must be touched from the window's UI thread. The handle exists from the
    /// constructor, so setting it before or after <see cref="Show"/> behaves identically.
    /// </para>
    /// <para>
    /// The fallback is applied rather than inherited: Windows reads the title bar icon from <c>WM_GETICON</c> and then
    /// from the window class, and looks at the executable only for the taskbar button. So a window that never sets this
    /// property gets the exe's first icon group installed during creation — see <see cref="TryApplyApplicationIcon"/>.
    /// A window on an executable that carries no icon stays blank, which is what Windows itself would show.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">Set from a thread other than the one that created the window.</exception>
    public WindowIcon? Icon
    {
        get => _icon;
        set
        {
            ThrowIfNotOnOwnerThread();
            _icon = value;
            if (!_isDisposed && Handle.Value != 0)
            {
                ApplyIcon();
            }
        }
    }

    /// <summary>
    /// Whether destroying this window ends the message loop of its thread (<c>PostQuitMessage</c>). Default
    /// <see langword="true"/>, and it takes effect only when this was the last live window on that thread: closing one of two
    /// windows leaves the application running, closing the second ends <see cref="Run"/>.
    /// </summary>
    /// <remarks>
    /// A window counts whether or not it is shown, so a splash or hidden helper window still open when the main window closes
    /// keeps the loop alive. Set this to <see langword="false"/> on such a window — or on every window of an application that
    /// quits on its own terms.
    /// </remarks>
    public bool QuitOnDestroy { get; set; } = true;

    /// <summary>The client rectangle in physical pixels. With the borderless frame this is the whole window.</summary>
    public RECT ClientRect
    {
        get
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            _ = Native.GetClientRect(Handle, out var rect);
            return rect;
        }
    }

    /// <summary>
    /// The window rectangle in screen coordinates, in physical pixels — the same unit as the constructor's <c>rect</c>.
    /// Assigning moves and resizes the window in one call, restoring it first when maximized. As with <see cref="Width"/>, the
    /// interactive limits do not bound a rectangle set from code.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The window has been destroyed.</exception>
    public RECT WindowRect
    {
        get
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            _ = Native.GetWindowRect(Handle, out var rect);
            return rect;
        }
        set
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);

            // Same rule as Width and Height: a maximized window is restored first, so the rectangle lands where it can be seen.
            if (IsMaximized)
            {
                Restore();
            }

            _suspendSizeLimits = true;
            try
            {
                _ = Native.SetWindowPos(
                    Handle,
                    HWND.Null,
                    value.left,
                    value.top,
                    value.Width,
                    value.Height,
                    SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
                );
            }
            finally
            {
                _suspendSizeLimits = false;
            }
        }
    }

    /// <summary>Whether the window is shown.</summary>
    public bool IsVisible { get; private set; }

    /// <summary>The window is maximized — read from Windows, never cached, so external changes (Win+Up) show up.</summary>
    public bool IsMaximized => Handle.Value != 0 && Native.IsZoomed(Handle);

    /// <summary>True once a close has been requested and teardown (possibly asynchronous) is under way.</summary>
    public bool IsClosing => _closeRequested;

    /// <inheritdoc />
    public bool IsDisposed => _isDisposed;

    /// <summary>
    /// Shows the window, creating its visual on first use. Call it at any point from the window's own thread — before
    /// <see cref="Run"/>, while the loop is turning, or again after a <see cref="Hide"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Called from a thread other than the one that created the
    /// window.</exception>
    public void Show()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ThrowIfNotOnOwnerThread();
        _showAtRun = true;
        _ = Native.ShowWindow(Handle, SHOW_WINDOW_CMD.SW_SHOW);
        _ = Native.UpdateWindow(Handle);
        IsVisible = true;

        // A hidden browser keeps rendering into a surface nobody sees; the host needs to know either way.
        _composition?.SetWindowVisible(true);

        OnVisibilityChanged(true);
    }

    /// <summary>
    /// Hides the window without destroying it. Calling it before <see cref="Run"/> also means "do not show me yet", which is
    /// how a tray application or a splash screen that should stay off screen starts its page anyway.
    /// </summary>
    /// <exception cref="InvalidOperationException">Called from a thread other than the one that created the
    /// window.</exception>
    public void Hide()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ThrowIfNotOnOwnerThread();
        _showAtRun = false;
        _ = Native.ShowWindow(Handle, SHOW_WINDOW_CMD.SW_HIDE);
        IsVisible = false;
        _composition?.SetWindowVisible(false);

        OnVisibilityChanged(false);
    }

    /// <summary>Minimizes the window.</summary>
    public void Minimize() => _ = Native.ShowWindow(Handle, SHOW_WINDOW_CMD.SW_MINIMIZE);

    /// <summary>Maximizes the window to the monitor work area (see <see cref="OnGetMinMaxInfo"/>).</summary>
    public void Maximize() => _ = Native.ShowWindow(Handle, SHOW_WINDOW_CMD.SW_MAXIMIZE);

    /// <summary>Restores a minimized or maximized window.</summary>
    public void Restore() => _ = Native.ShowWindow(Handle, SHOW_WINDOW_CMD.SW_RESTORE);

    private long _lastDragEndTicks;

    private POINT _lastDragEndPos;

    /// <summary>
    /// Requests close. The window answers with <see cref="OnCloseRequested"/>, which may defer destruction so
    /// asynchronous teardown (Razor component disposal) can finish on a live message loop.
    /// </summary>
    public void Close() => _ = Native.PostMessageW(Handle, MessageDecoder.WM_CLOSE);

    /// <summary>
    /// Runs the message loop of this thread until <c>WM_QUIT</c>. Must be called on the window's thread.
    /// </summary>
    /// <returns>The exit code carried by <c>WM_QUIT</c>, or <c>-1</c> if <c>GetMessageW</c> failed.</returns>
    /// <remarks>
    /// The window is shown first unless the application called <see cref="Hide"/> more recently than <see cref="Show"/>, so an
    /// application that does not care when the window appears has nothing to remember. Showing happens before the first
    /// message is taken, which is what makes it useful: a web view starts at <see cref="OnConstructed"/> during that first
    /// pass, and needs a visible HWND to size its visual against rather than an invisible one. A subclass may refuse that show
    /// step instead — see <see cref="ShowWindowAtRun"/>.
    /// <para>
    /// Returning also ends this thread's <see cref="Win32MessageQueue"/>: nothing can run on a queue whose pump is gone, so
    /// completing it turns a later post into <see cref="Win32DispatcherException"/> instead of work that waits forever. A host
    /// that pumps the messages itself owns the queue and has to complete it by hand.
    /// </para>
    /// </remarks>
    public int Run()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        try
        {
            if (ShowWindowAtRun())
            {
                Show();
            }

            return PumpUntilQuit();
        }
        finally
        {
            // Own the queue's lifetime: Run is what makes it usable, so Run leaving is what retires it. Dispose runs on the
            // owning thread, which is the only thread allowed to destroy the message-only window.
            Win32MessageQueue.Current?.Dispose();
        }
    }

    /// <summary>
    /// The rule behind <see cref="Run"/> showing its window: the application's last visibility call asked for it, and Windows
    /// is not already showing it. Kept apart from <see cref="Run"/> because that part needs a live handle while this part is a
    /// decision.
    /// </summary>
    internal static bool ShouldShowAtRun(bool showRequested, bool isVisible) =>
        showRequested && !isVisible;

    /// <summary>
    /// The step <see cref="Run"/> takes to decide whether to show its window. The default is the rule in
    /// <see cref="ShouldShowAtRun(bool, bool)">the static form</see>: the application's last visibility call wins. A subclass
    /// overrides it to hold the window back on its own terms — returning <see langword="false"/> means nothing is shown until
    /// somebody calls <see cref="Show"/>.
    /// </summary>
    protected virtual bool ShowWindowAtRun() => ShouldShowAtRun(_showAtRun, IsVisible);

    /// <summary>
    /// Reports a visibility change after it has happened: <see langword="true"/> at the end of <see cref="Show"/>,
    /// <see langword="false"/> at the end of <see cref="Hide"/>. A subclass that is waiting for something uses this to stop
    /// waiting — an application that shows or hides the window itself has taken over, and its call should not be contradicted
    /// later.
    /// </summary>
    protected virtual void OnVisibilityChanged(bool isVisible) { }

    private int PumpUntilQuit()
    {
        MSG message;
        while (true)
        {
            var result = Native.GetMessageW(out message, HWND.Null, 0, 0);
            if (result.Value == 0)
            {
                // WM_QUIT: wParam carries the exit code.
                return (int)message.wParam.Value;
            }

            if (result.Value < 0)
            {
                return -1;
            }

            TranslateAndDispatch(message, fallbackOwner: this);
        }
    }

    /// <summary>
    /// Whether a message can carry text or a traversal command — the case where a composition-hosted browser must receive it
    /// before <c>TranslateMessage</c>. The span covers WM_KEYFIRST (0x0100) .. WM_UNICHAR (0x0109) and the IME messages
    /// 0x010D..0x010F; pointer input reaches a composition host through its own forwarding, so offering mouse, paint or timer
    /// messages adds one COM call per message that cannot change the result.
    /// </summary>
    internal static bool NeedsBrowserAccelerator(uint messageId) =>
        messageId is >= 0x0100 and <= 0x010F;

    /// <summary>
    /// Offers a message to the browser owning its target window, translates it unless that consumed it, then dispatches it.
    /// Messages the browser handled are dispatched as well, because its own window procedure has to receive them too.
    /// </summary>
    /// <param name="message">The message as retrieved from the queue.</param>
    /// <param name="fallbackOwner">
    /// The window used when the routing table has no entry for the message's own handle. The first offer goes to the window a
    /// message names, not to whichever window <see cref="Run"/> was called on: one loop takes every message of the thread, so
    /// offering them all to one browser would leave a second window without its accelerators.
    /// </param>
    internal static void TranslateAndDispatch(MSG message, Win32Window? fallbackOwner = null)
    {
        if (NeedsBrowserAccelerator(message.message))
        {
            unsafe
            {
                // The pointer refers to this local copy, so a rewrite by the browser is visible in the copy dispatched below.
                var target = WindowProcedure.Resolve(message.hwnd) ?? fallbackOwner;
                if (target?._composition?.TryTranslateAccelerator((nint)(&message)) != true)
                {
                    _ = Native.TranslateMessage(in message);
                }
            }
        }
        else
        {
            _ = Native.TranslateMessage(in message);
        }

        _ = Native.DispatchMessageW(in message);
    }

    /// <summary>Releases the window: destroys the HWND and detaches it from the message routing table.</summary>
    /// <remarks>
    /// Safe to call from any thread, and never throws. On the window's own thread it tears down immediately. From another
    /// thread it hands the whole teardown to that thread — <c>DestroyWindow</c> does nothing for a window owned by a foreign
    /// thread, and releasing a composition host off its apartment is worse than useless — so the window reports
    /// <see cref="IsDisposed"/> once that thread has next pumped. A window whose thread never pumps again is not released;
    /// it dies with the process.
    /// </remarks>
    public void Dispose()
    {
        if (!_isDisposed && Environment.CurrentManagedThreadId != _ownerThreadId)
        {
            // Posted, not sent: a SendMessage from here would run the window procedure on this thread's call stack while it
            // belongs to another. If the post fails the owning thread is gone or the HWND already destroyed, and there is
            // nothing left to hand over.
            // The token travels in lParam: the id says this library posted something, the token names which window it was for.
            if (
                Native.PostMessageW(
                    Handle,
                    PrivateMessages.DisposeRequested,
                    default,
                    new LPARAM(unchecked((nint)_disposeToken.Value))
                )
            )
            {
                return;
            }
        }

        DisposeCore();
    }

    // The teardown itself, always on the thread that owns the window: from Dispose once it is there, or from the message
    // a foreign Dispose posted. Kept separate so a handed-over disposal cannot be re-marshalled by a subclass override.
    private void DisposeCore()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases native resources. Overrides must call the base implementation.</summary>
    protected virtual void Dispose(bool disposing)
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;

        if (disposing)
        {
            // Leave before the window is destroyed: the WM_DESTROY handler asks whether anything is left on this thread, and
            // the window answering that question must not be part of the answer.
            ThreadWindows.Leave(_threadWindows, this);

            DestroyIconHandles();
            _composition?.Dispose();
            _composition = null;

            // Destroyed while still routed: WM_DESTROY has to reach this instance, because that is where a thread asks
            // whether its last window is gone and posts WM_QUIT. Removing the routing entry first — as this used to do —
            // left the message to DefWindowProcW, so a Dispose destroyed the window and Run() kept pumping forever.
            // The only caller is above, where _isDisposed is already set, so the question is just whether the HWND survives.
            if (Native.IsWindow(Handle))
            {
                _ = Native.DestroyWindow(Handle);
            }

            // The destruction above already dropped it through WM_DESTROY; this covers a window that was destroyed by
            // someone else, or one whose HWND outlives a teardown on a foreign thread.
            WindowProcedure.Remove(Handle);
        }
    }
}
