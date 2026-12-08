// A window that owns a BlazorWebView and drives it from its own messages. Close is deferred: the view is disposed on the
// message queue first, and the HWND is destroyed only afterwards.

namespace Win32BlazorWebViewAot;

/// <summary>
/// A Win32 window with the normal Windows title bar, whose client area is a Blazor application.
/// </summary>
/// <remarks>
/// <para>
/// To give the page the whole window instead — no OS caption, so the HTML draws its own bar — use
/// <see cref="BorderlessBlazorWebViewWindow"/>.
/// </para>
/// <example>
/// <code>
/// using var window = new BlazorWebViewWindow("My App")
/// {
///     Services = services,
///     HostPage = "wwwroot/index.html",
/// };
/// window.RootComponents.Add&lt;App&gt;("#app");
/// window.Show();
///
/// // Run() starts the page at its first pass through the message loop — every await in startup is delivered by that
/// // pump — and then returns once the last window on this thread is gone.
/// return window.Run();
/// </code>
/// </example>
/// <para>
/// <see cref="Win32Window.Close"/> and the close button both run that teardown. Dispose without a prior
/// <see cref="BlazorWebView.DisposeAsync"/> is supported but skips component disposal.
/// </para>
/// </remarks>
public class BlazorWebViewWindow : Win32Window
{
    private Task? _closeTask;

    // The wait for the page: one flag, plus the queue to post the reveal onto. Arming happens inside Run(), on the window's own thread.
    private bool _readyWatchArmed;
    private Win32MessageQueue? _readyWatchQueue;

    /// <summary>Creates a window and the view that fills it.</summary>
    /// <param name="title">Caption text (taskbar and Alt+Tab).</param>
    /// <param name="rect">Initial size in physical pixels, or <see langword="null"/> for the system default.</param>
    public BlazorWebViewWindow(string? title = null, RECT? rect = null)
        : this(title, WindowStyles.TitleBar, WindowStyles.Composition, rect) { }

    /// <summary>
    /// Creates a window with an explicit frame, for subclasses that sell a different chrome under their own name —
    /// see <see cref="BorderlessBlazorWebViewWindow"/>. Chrome cannot change after construction: styles are fixed at
    /// <c>CreateWindowExW</c> time.
    /// </summary>
    /// <param name="title">Caption text (taskbar and Alt+Tab).</param>
    /// <param name="style">Frame styles, e.g. <see cref="WindowStyles.TitleBar"/> or <see cref="WindowStyles.Borderless"/>.</param>
    /// <param name="extendedStyle">Extended styles; see <see cref="WindowStyles.Composition"/>.</param>
    /// <param name="rect">Initial size in physical pixels, or <see langword="null"/> for the system default.</param>
    protected BlazorWebViewWindow(
        string? title,
        WINDOW_STYLE style,
        WINDOW_EX_STYLE extendedStyle,
        RECT? rect
    )
        : base(title, style, extendedStyle, rect)
    {
        View = new BlazorWebView(this);

        // Subscribed once for the life of the window: both handlers do nothing while no wait is armed.
        View.NavigationFinished += HandlePageReported;
        View.StartFailed += HandleReadySignal;
    }

    /// <summary>The view this window hosts.</summary>
    public BlazorWebView View { get; }

    /// <inheritdoc cref="BlazorWebView.Services"/>
    public IServiceProvider? Services
    {
        get => View.Services;
        set => View.Services = value;
    }

    /// <inheritdoc cref="BlazorWebView.BackgroundColor"/>
    public WebViewColor? BackgroundColor
    {
        get => View.BackgroundColor;
        set => View.BackgroundColor = value;
    }

    /// <inheritdoc cref="BlazorWebView.HostPage"/>
    public string? HostPage
    {
        get => View.HostPage;
        set => View.HostPage = value;
    }

    /// <inheritdoc cref="BlazorWebView.StartPath"/>
    public string StartPath
    {
        get => View.StartPath;
        set => View.StartPath = value;
    }

    /// <summary>The components mounted in the host page.</summary>
    public RootComponentsCollection RootComponents => View.RootComponents;

    /// <summary>
    /// Whether external drags (from Explorer or another application) reach the page. On by default.
    /// </summary>
    public bool AllowDrop
    {
        get => View.AllowDrop;
        set => View.AllowDrop = value;
    }

    /// <inheritdoc cref="BlazorWebView.UnhandledException"/>
    public event EventHandler<BlazorWebViewUnhandledExceptionEventArgs>? UnhandledException
    {
        add => View.UnhandledException += value;
        remove => View.UnhandledException -= value;
    }

    /// <inheritdoc cref="BlazorWebView.BrowserProcessFailed"/>
    public event EventHandler<BrowserProcessFailedEventArgs>? BrowserProcessFailed
    {
        add => View.BrowserProcessFailed += value;
        remove => View.BrowserProcessFailed -= value;
    }

    /// <inheritdoc cref="BlazorWebView.UrlLoading"/>
    public event EventHandler<UrlLoadingEventArgs>? UrlLoading
    {
        add => View.UrlLoading += value;
        remove => View.UrlLoading -= value;
    }

    /// <inheritdoc cref="BlazorWebView.BlazorWebViewInitializing"/>
    public event EventHandler<BlazorWebViewInitializingEventArgs>? BlazorWebViewInitializing
    {
        add => View.BlazorWebViewInitializing += value;
        remove => View.BlazorWebViewInitializing -= value;
    }

    /// <inheritdoc cref="BlazorWebView.BlazorWebViewInitialized"/>
    public event EventHandler<BlazorWebViewInitializedEventArgs>? BlazorWebViewInitialized
    {
        add => View.BlazorWebViewInitialized += value;
        remove => View.BlazorWebViewInitialized -= value;
    }

    /// <summary>
    /// Whether this window starts its own page when the message loop first runs, so that showing the window and calling
    /// <see cref="Win32Window.Run"/> is all an application has to do. Default <see langword="true"/>. Set it to
    /// <see langword="false"/> to choose the moment yourself — after a splash screen closes, or after the user signs in — and call
    /// <see cref="StartWebViewAsync"/> then. Calling that method yourself always wins: an already running start is never restarted.
    /// </summary>
    public bool AutoStartWebView { get; set; } = true;

    /// <summary>
    /// Keeps the window off screen until its page has finished loading, so an empty window is never what a user sees first. Default
    /// <see langword="false"/>: <see cref="Win32Window.Run"/> shows the window as it always did.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With the flag set, <see cref="Win32Window.Run"/> skips its own show step and waits. The window appears when the page reports its load
    /// finished — whether that load ended well or with an error — or after <see cref="ReadyTimeoutMs"/>, whichever comes first. A start that fails
    /// before a page exists reveals it too, so an error state is visible rather than absent.
    /// </para>
    /// <para>
    /// Showing or hiding the window by hand ends the wait for good: from that call on, visibility belongs to the application and a later load report
    /// does not move it. Both members are read at <see cref="Win32Window.Run"/> time; assigning afterwards is ignored until the next run.
    /// </para>
    /// </remarks>
    public bool HideUntilReady { get; set; }

    /// <summary>
    /// How long <see cref="HideUntilReady"/> waits for the page before showing the window anyway, in milliseconds. Default 5000. A value of zero or
    /// less removes the limit, which leaves the load report as the only thing that reveals the window.
    /// </summary>
    public int ReadyTimeoutMs { get; set; } = 5000;

    /// <summary>Starts the web view in this window: creates the browser, mounts the root components, and issues the first
    /// navigation. See <see cref="BlazorWebView.StartWebViewAsync"/>.</summary>
    public Task StartWebViewAsync(CancellationToken cancellationToken = default) =>
        View.StartWebViewAsync(cancellationToken);

    /// <inheritdoc />
    protected override void OnConstructed()
    {
        base.OnConstructed();

        // Runs on the first pump after construction, which is the earliest point where a start can make progress: its awaits come
        // back through this thread's queue. A window created while another one already pumps gets here too, so no window waits for
        // a loop that started before it existed.
        if (AutoStartWebView)
        {
            View.AutoStart();
        }
    }

    /// <inheritdoc />
    protected override bool ShowWindowAtRun()
    {
        if (!HideUntilReady)
        {
            return base.ShowWindowAtRun();
        }

        // A window that is already on screen was put there by the application, so there is nothing to hold back and nothing to wait for.
        if (IsVisible)
        {
            return false;
        }

        ArmReadyWatch();
        return false;
    }

    /// <inheritdoc />
    protected override void OnVisibilityChanged(bool isVisible)
    {
        // Any visibility call hands visibility over, including the reveal below, which clears the flag before it shows. A load report that arrives
        // afterwards must not contradict what was just asked for.
        _readyWatchArmed = false;

        base.OnVisibilityChanged(isVisible);
    }

    /// <summary>
    /// Starts the wait: remembers where to post the reveal and sets the timer. The timer runs on the thread pool, so its continuation only posts
    /// onto this window's queue — visibility belongs to the window's own thread.
    /// </summary>
    private void ArmReadyWatch()
    {
        // Run() is where this happens, and the view has already made this thread own a queue by then. Creating one here would only matter for a
        // window whose queue was retired between construction and the run.
        _readyWatchQueue = Win32MessageQueue.Current
            ?? Win32MessageQueue.GetOrCreateForCurrentThread();
        _readyWatchArmed = true;

        if (ReadyTimeoutMs <= 0)
        {
            return;
        }

        _ = Task.Delay(ReadyTimeoutMs)
            .ContinueWith(
                static (_, state) => ((BlazorWebViewWindow)state!).RevealFromTimer(),
                this,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
    }

    /// <summary>Timer path: the wait is over with no load report, so show the window as it stands.</summary>
    private void RevealFromTimer() => HandleReadySignal();

    /// <summary>Load path: a finished page reveals the window whether that load ended well or with an error.</summary>
    private void HandlePageReported(bool isSuccess) => HandleReadySignal();

    /// <summary>
    /// Ends the wait by asking for one reveal on the window's own thread. A queue that has stopped means the window is gone, so a refused post needs
    /// no answer here.
    /// </summary>
    private void HandleReadySignal()
    {
        if (!_readyWatchArmed || IsDisposed)
        {
            return;
        }

        _ = _readyWatchQueue?.TryPost(RevealOnce);
    }

    /// <summary>
    /// Shows the window once. The flag goes down before the call, because showing raises a visibility change and that change ends the wait too.
    /// </summary>
    private void RevealOnce()
    {
        if (!_readyWatchArmed || IsDisposed)
        {
            return;
        }

        _readyWatchArmed = false;
        Show();
    }

    /// <inheritdoc />
    protected override void OnActivated(bool isActive)
    {
        if (isActive)
        {
            View.MoveFocus();
        }
    }

    /// <summary>
    /// Defers destruction until the view finished disposing asynchronously, which is what lets a component's
    /// asynchronous disposal logic run against a live browser.
    /// </summary>
    protected override bool OnCloseRequested()
    {
        _closeTask ??= CloseCoreAsync();
        return true;
    }

    private async Task CloseCoreAsync()
    {
        try
        {
            await View.DisposeAsync().ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            // A window that fails to close cleanly still has to close — the caller is waiting on teardown, not on this
            // exception — but failing quietly is how a leaked browser becomes invisible. Reported, then swallowed.
            View.ReportTeardownFailure(exception);
        }
        finally
        {
            // Back on the UI thread through the queue's synchronization context. Destroying the HWND raises WM_DESTROY,
            // which posts WM_QUIT and ends Run().
            DestroyWindow();
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _readyWatchArmed = false;
            View.NavigationFinished -= HandlePageReported;
            View.StartFailed -= HandleReadySignal;

            // Disposal of the view is normally done by CloseCoreAsync. Reaching here without it means the owner threw
            // the window away synchronously: start releasing the browser, but neither await on a message loop that may be
            // gone nor drop what that release failed with. Base.Dispose also guarantees this runs on the window's own thread.
            View.DisposeUnawaited();
        }

        base.Dispose(disposing);
    }
}
