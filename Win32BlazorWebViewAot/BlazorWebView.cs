// The public entry point of the library: a Razor-component view hosted in a Win32 window's composition tree. Owns the
// dispatcher, the composition host and the WebView manager, and disposes them in that order.

using System.Collections.Specialized;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Hosts Razor components in a WebView2 rendered through the composition tree of a <see cref="Win32Window"/>.
/// </summary>
/// <remarks>
/// <para>
/// Create, start and dispose the view on the window's UI thread, which must be an STA thread running a message loop.
/// Use <see cref="BlazorWebViewWindow"/> to get a window that drives the view for you.
/// </para>
/// <para>
/// A view attached directly to a hand-written <see cref="Win32Window"/> tracks nothing by itself: the composition host
/// follows the window's client area, focus and input through <see cref="Win32Window.AttachComposition"/>, but a move
/// notification still has to be forwarded from <see cref="Win32Window.OnMoved"/>.
/// </para>
/// </remarks>
public class BlazorWebView : IAsyncDisposable
{
    private readonly Win32MessageQueue _queue;
    private readonly Win32Dispatcher _dispatcher;
    private readonly CompositionWebViewHost _compositionHost;

    private WebView2AotBlazorManager? _manager;

    // Root-component adds and removes, queued behind each other so two collection changes cannot interleave their awaits against
    // one mounted set. Applied on the dispatcher thread.
    private readonly DiffSequencer<RootComponent> _diffs;
    private ILogger _logger = NullLogger<BlazorWebView>.Instance;
    private string? _hostPage;
    private Assembly? _embeddedContentAssembly;
    private string _embeddedContentBaseFolder = EmbeddedContent.DefaultBaseFolder;
    private string _startPath = "/";
    private IServiceProvider? _services;
    private Task? _startTask;
    private Task? _disposeTask;

    /// <summary>
    /// Creates a view that renders into <paramref name="window"/>. Must run on the window's thread.
    /// </summary>
    /// <param name="window">The window whose composition tree hosts the browser.</param>
    /// <remarks>
    /// Work for the UI thread goes through the thread's <see cref="Win32MessageQueue"/>, created on demand. Several
    /// views on one thread share that queue and therefore its synchronization context.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The calling thread is not STA.</exception>
    public BlazorWebView(Win32Window window)
        : this(window, Win32MessageQueue.GetOrCreateForCurrentThread()) { }

    /// <summary>
    /// Creates a view whose UI-thread work goes through <paramref name="queue"/> instead of the calling thread's own.
    /// </summary>
    /// <param name="window">The window whose composition tree hosts the browser.</param>
    /// <param name="queue">The queue of the thread that owns <paramref name="window"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="queue"/> belongs to another thread.</exception>
    public BlazorWebView(Win32Window window, Win32MessageQueue queue)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(queue);

        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            throw new InvalidOperationException(
                "A BlazorWebView must be created on an STA thread. Mark the entry point with [STAThread]."
            );
        }

        if (!queue.CheckAccess())
        {
            throw new ArgumentException(
                "The message queue must belong to the thread that owns the window.",
                nameof(queue)
            );
        }

        _queue = queue;
        _queue.UnhandledException += HandleQueueUnhandledException;
        _dispatcher = new Win32Dispatcher(_queue, HandleDispatchedFailure);
        _diffs = new(work => _dispatcher.InvokeAsync(work));

        // WebView2's COM objects are thread-affine, so an await in startup or component code has to come back here.
        // A host that already installed a context keeps its own. One left over from a loop this thread already finished is the
        // exception: it posts to a queue whose pump is gone, so every await it carries would be dropped without a word.
        var previousContext = SynchronizationContext.Current;
        var installsContext =
            previousContext is null or Win32SynchronizationContext { IsStale: true };
        if (installsContext)
        {
            SynchronizationContext.SetSynchronizationContext(_queue.SynchronizationContext);
        }

        Window = window;
        try
        {
            _compositionHost = new CompositionWebViewHost(window);
        }
        catch
        {
            // A view whose construction threw is never started. Left as is, the queue keeps a strong reference to it through
            // this handler, and the thread carries a context installed for a view that was abandoned. Undo both so a caller
            // that catches the exception finds the state it had before.
            _queue.UnhandledException -= HandleQueueUnhandledException;
            if (installsContext)
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }

            throw;
        }

        RootComponents.CollectionChanged += HandleRootComponentsChanged;
    }

    /// <summary>The window this view renders into.</summary>
    public Win32Window Window { get; }

    /// <summary>The Blazor dispatcher that runs work on this view's UI thread.</summary>
    public Dispatcher Dispatcher => _dispatcher;

    /// <summary>
    /// Path of the host page inside the application's static content, e.g. <c>wwwroot/index.html</c>.
    /// Must be set before <see cref="StartWebViewAsync"/>.
    /// </summary>
    public string? HostPage
    {
        get => _hostPage;
        set
        {
            ThrowIfStarted();
            _hostPage = value;
        }
    }

    /// <summary>Path the app navigates to once Blazor has started. Defaults to <c>/</c>.</summary>
    public string StartPath
    {
        get => _startPath;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            ThrowIfStarted();
            _startPath = value;
        }
    }

    /// <summary>The components mounted in the host page. Add and remove entries before or after start.</summary>
    public RootComponentsCollection RootComponents { get; } = new();

    /// <summary>Services for this view and its components. Must be set before <see cref="StartWebViewAsync"/>.</summary>
    public IServiceProvider? Services
    {
        get => _services;
        set
        {
            ThrowIfStarted();
            _services = value;
        }
    }

    /// <summary>
    /// Assembly whose embedded resources carry the site's static content, or <see langword="null"/> to look at the entry
    /// assembly — which is what the build embeds into by default. Set it when a Razor class library carries the content.
    /// </summary>
    /// <remarks>
    /// Content found here is served ahead of the files next to the executable, so an app published without a content
    /// folder still renders, and a stale folder left in an output directory cannot shadow the bytes that shipped inside
    /// the exe. An assembly with no embedded content changes nothing: such an app keeps reading from disk.
    /// See <see cref="CreateFileProvider"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Set after the view has started.</exception>
    public Assembly? EmbeddedContentAssembly
    {
        get => _embeddedContentAssembly;
        set
        {
            ThrowIfStarted();
            _embeddedContentAssembly = value;
        }
    }

    /// <summary>
    /// Resource folder the content is embedded under, matched to the build's <c>Win32BlazorWebViewAotEmbeddedBaseFolder</c>.
    /// Defaults to <c>wwwroot</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Set after the view has started.</exception>
    public string EmbeddedContentBaseFolder
    {
        get => _embeddedContentBaseFolder;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            ThrowIfStarted();
            _embeddedContentBaseFolder = value;
        }
    }

    /// <summary>The browser controller, or <see langword="null"/> before start and after disposal.</summary>
    /// <remarks>Do not close or dispose it: the view owns its lifetime.</remarks>
    public IComObject<ICoreWebView2Controller>? Controller => _compositionHost.Controller;

    /// <summary>The browser, or <see langword="null"/> before start and after disposal.</summary>
    /// <remarks>Do not dispose it: the view owns its lifetime.</remarks>
    public IComObject<ICoreWebView2>? WebView => _compositionHost.WebView;

    /// <summary>The composition controller this view renders through, or <see langword="null"/> before start.</summary>
    public IComObject<ICoreWebView2CompositionController>? CompositionController =>
        _compositionHost.CompositionController;

    /// <summary>
    /// Whether drags started outside the window (from Explorer or another application) reach the page. On by default; a
    /// composition-hosted browser has no window of its own, so the host owns the drop target and forwards to it.
    /// </summary>
    public bool AllowDrop
    {
        get => _compositionHost.AllowDrop;
        set
        {
            ThrowIfNotOnUIThread();
            _compositionHost.AllowDrop = value;
        }
    }

    /// <summary>
    /// Whether the application wants the browser shown. The browser renders only while this is
    /// <see langword="true"/> <i>and</i> the window is neither minimized nor hidden, so a resize or a minimize/restore cycle
    /// never contradicts what was set here. Set it before starting the view to open with the page already hidden.
    /// </summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            ThrowIfNotOnUIThread();
            _isVisible = value;
            _compositionHost.SetContentVisible(value);
        }
    }

    private bool _isVisible = true;

    /// <summary>
    /// Whether a view that is starting stays off screen until its page has drawn a first frame. On by default: creating the browser
    /// takes most of a second, and a browser shown before then fills the window with an opaque surface that carries no page.
    /// The window itself still appears when <see cref="Win32Window.Run"/> is called — only the browser is held back, so the client area
    /// shows what the window paints. Set it to <see langword="false"/> before starting to show the browser as soon as it exists, which
    /// is how every release up to 1.2 behaved.
    /// </summary>
    public bool HideUntilFirstPaint { get; set; } = true;

    /// <summary>
    /// How long <see cref="HideUntilFirstPaint"/> waits for a first frame before the browser is shown anyway, in milliseconds
    /// (3000 by default). A page that never paints — a navigation the app cancels, or one that fails to load — would otherwise stay off
    /// screen for as long as the window stayed open. Zero or a negative number removes the wait, so only the page's own signal opens it.
    /// </summary>
    public int FirstPaintTimeoutMs { get; set; } = DefaultFirstPaintTimeoutMs;

    private const int DefaultFirstPaintTimeoutMs = 3000;

    /// <summary>
    /// The color that fills the window until the page draws itself, and shows through any part of a page that draws
    /// nothing. Left unset it follows Windows' light or dark app mode: white on a light desktop, RGB(32, 32, 32) on a
    /// dark one. Naming the color the style sheet will paint makes startup read as one color instead of a flash of
    /// something else.
    /// </summary>
    /// <remarks>
    /// Set it with the other window properties, before the window first appears — that is when the color is needed:
    /// <code>
    /// using var window = new BorderlessBlazorWebViewWindow("Sample") { BackgroundColor = new WebViewColor(13, 21, 36),
    /// };
    /// </code>
    /// Setting it later repaints the background and tells the browser to use that color where a page draws nothing.
    /// </remarks>
    public WebViewColor? BackgroundColor
    {
        get => _compositionHost.BackgroundColor;
        set => _compositionHost.BackgroundColor = value;
    }

    /// <summary><see langword="true"/> while the start-up paint gate holds this view's browser off screen.</summary>
    internal bool IsPaintGated => _compositionHost.IsPaintGated;

    /// <summary>
    /// Raised when a navigation of this view ends, with the browser's verdict: <see langword="true"/> once the page has
    /// loaded,
    /// <see langword="false"/> when loading stopped with an error. Fires for every navigation, including one started by hand,
    /// and on the
    /// window's own thread — the browser raises its events there. Not application API; a window holding itself back until its
    /// page exists
    /// listens here.
    /// </summary>
    internal event Action<bool>? NavigationFinished;

    /// <summary>
    /// Raised when starting this view gave up, before any navigation could finish — no host page to serve, no browser to
    /// create. A window
    /// waiting for a page has to stop waiting on that too, because an error the user can see is better than no window at all.
    /// Not
    /// application API.
    /// </summary>
    internal event Action? StartFailed;

    /// <summary><see langword="true"/> once disposal has started.</summary>
    public bool IsDisposed => _disposeTask is not null;

    /// <summary>Decides where a link opens. By default the app's own origin stays and everything else leaves.</summary>
    public event EventHandler<UrlLoadingEventArgs>? UrlLoading;

    /// <summary>
    /// Configures this view's browser before it exists: <see cref="BlazorWebViewInitializingEventArgs.Settings"/> holds settings that
    /// belong to this window alone, alongside the user data folder and environment options.
    /// </summary>
    public event EventHandler<BlazorWebViewInitializingEventArgs>? BlazorWebViewInitializing;

    /// <summary>Hands over the browser objects after creation, before the first navigation.</summary>
    public event EventHandler<BlazorWebViewInitializedEventArgs>? BlazorWebViewInitialized;

    /// <summary>
    /// Raised on the UI thread for a failure that has no awaiter: work this package runs and deliberately drops, an
    /// <c>async void</c> continuation posted through the queue, or a browser process that went away. Work you awaited yourself
    /// is not reported here — its task faults and you catch it, which is also how Blazor surfaces component failures to an
    /// <c>ErrorBoundary</c>. Set <see cref="BlazorWebViewUnhandledExceptionEventArgs.Handled"/> to keep the process alive;
    /// otherwise the failure is promoted, which reports it and ends the process.
    /// </summary>
    public event EventHandler<BlazorWebViewUnhandledExceptionEventArgs>? UnhandledException;

    /// <summary>
    /// Raised when a WebView2 browser process dies. Subscribing is how an app survives one: without a handler a terminal
    /// failure (browser or renderer exit) is promoted to an unhandled exception, because a window that can no longer
    /// render is not a window worth keeping open silently.
    /// </summary>
    public event EventHandler<BrowserProcessFailedEventArgs>? BrowserProcessFailed;

    /// <summary>
    /// Starts the browser and Blazor. Completes once the host page navigation has been issued. Calling it again while a start
    /// is running or after one succeeded returns that same task; calling it after an attempt was cancelled or faulted starts a
    /// fresh one, because the failed attempt tore down everything it had built.
    /// </summary>
    /// <exception cref="InvalidOperationException"><see cref="HostPage"/> or <see cref="Services"/> is not set.</exception>
    /// <exception cref="Exception">WebView2 could not start, e.g. no runtime installed, or the host page is missing.</exception>
    public Task StartWebViewAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ThrowIfNotOnUIThread();

        // A completed attempt that failed is not returned: caching it made one cancellation — an app timeout, a disposed
        // CancellationTokenSource — or one fault permanent, with no way to fix the cause and try again.
        if (_startTask is null || IsFailedAttempt(_startTask))
        {
            _startTask = StartAttemptAsync(cancellationToken);
        }

        return _startTask;
    }

    private static bool IsFailedAttempt(Task task) =>
        task.IsCompleted && (task.IsFaulted || task.IsCanceled);

    /// <summary>
    /// Whether a start has been asked for on this view. Supports <see cref="AutoStart"/>: a window that starts its own page must
    /// not disturb an application that already decided when to start. Not application API.
    /// </summary>
    internal bool StartRequested => _startTask is not null;

    /// <summary>
    /// Starts the view for a window reaching its first pump, unless it has nothing to show or something already started it.
    /// Nobody awaits the result, so the dispatcher watches it exactly as it watches a root component being mounted: a failure
    /// reaches the application's unhandled-failure handler instead of vanishing into an unobserved task. Not application API.
    /// </summary>
    internal void AutoStart()
    {
        if (HostPage is null || _startTask is not null)
        {
            return;
        }

        _dispatcher.ObserveUnawaited(StartWebViewAsync());
    }

    /// <summary>
    /// One start attempt. When it fails, whatever it managed to build is taken back down and the attempt itself is
    /// forgotten, so a later call starts from a clean view instead of colliding with half a browser.
    /// </summary>
    private async Task StartAttemptAsync(CancellationToken cancellationToken)
    {
        try
        {
            await StartCoreAsync(cancellationToken).ConfigureAwait(true);
        }
        catch
        {
            // Reported before the teardown: anything waiting on this page has to learn that none is coming, so a window holding
            // itself
            // back can show itself rather than wait for a load that will never happen.
            StartFailed?.Invoke();

            // Cleared after the teardown rather than before it: while the browser is coming down this task is still the attempt
            // in flight, so a concurrent StartWebViewAsync returns it instead of starting a competing one.
            await ResetAfterFailedStartAsync().ConfigureAwait(true);
            _startTask = null;
            throw;
        }
    }

    /// <summary>
    /// Undoes a partial start: bridge and components first (their teardown needs a live browser), then the browser and its
    /// visual, then the environment that created it — the order <see cref="DisposeCoreAsync"/> uses for the same reason. The
    /// composition host itself survives, because it belongs to the window and the next attempt needs it.
    /// </summary>
    private async Task ResetAfterFailedStartAsync()
    {
        var manager = _manager;
        _manager = null;

        // The mount set is bookkeeping about a renderer that is going away; leaving it populated would make the retry skip
        // every component, because adding one that is already in the set does nothing.
        _diffs.Reset();

        try
        {
            if (manager is not null)
            {
                manager.BrowserProcessFailed -= HandleBrowserProcessFailed;
                manager.NavigationFinished -= HandleNavigationFinished;

                try
                {
                    await manager.DisposeAsync().ConfigureAwait(true);
                }
                catch (Exception exception)
                {
                    // Best effort: the failure being cleaned up may itself be that the browser went away.
                    _logger.PartialStartTeardownFailed(exception);
                }
            }
        }
        finally
        {
            _compositionHost.ResetBrowser();
            manager?.ReleaseOwnedEnvironment();
        }
    }

    /// <summary>
    /// Starts the wait for a first frame. The timer runs on the thread pool, so its continuation only posts onto this view's queue:
    /// the gate belongs to the window's thread. A queue that has stopped means the window is gone, and there is nothing left to show.
    /// </summary>
    private void ArmPaintTimeout()
    {
        if (FirstPaintTimeoutMs <= 0)
        {
            return;
        }

        _ = Task.Delay(FirstPaintTimeoutMs)
            .ContinueWith(
                static (_, state) => ((BlazorWebView)state!).ReleasePaintGateOnce(),
                this,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
    }

    private void ReleasePaintGateOnce()
    {
        if (IsDisposed)
        {
            return;
        }

        _ = _queue.TryPost(() => _compositionHost.ReleasePaintGate());
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        if (HostPage is null)
        {
            throw new InvalidOperationException(
                $"'{nameof(HostPage)}' must be set before calling '{nameof(StartWebViewAsync)}'."
            );
        }

        if (Services is null)
        {
            throw new InvalidOperationException(
                $"'{nameof(Services)}' must be set before calling '{nameof(StartWebViewAsync)}'."
            );
        }

        _logger = Services.GetService<ILogger<BlazorWebView>>()
            ?? NullLogger<BlazorWebView>.Instance;

        // The dispatcher exists from construction, before any service provider is known, so it gets the logger here.
        _dispatcher.Logger = _logger;

        // Losing drag & drop is the one capability a view can give up without the application noticing, so it is reported once,
        // here. An explicit AllowDrop that succeeds clears the failure, and then nothing is written.
        if (_compositionHost.DropRegistrationFailure is { } dropFailure)
        {
            _logger.DropRegistrationSkipped(dropFailure);
        }

        // Asked for before resolving the host page: a page that exists only inside the executable resolves because this
        // answers, so the order matters and the provider is built once for both uses.
        var embeddedContent = EmbeddedContent.Create(
            EmbeddedContentAssembly,
            EmbeddedContentBaseFolder
        );

        // The base folder comes from the provider: it maps a page path onto a path inside the assembly.
        var (_, hostPageFullPath) = HostPageLocator.Resolve(
            HostPage,
            AppContext.BaseDirectory,
            embeddedContent,
            EmbeddedContentBaseFolder
        );

        // Content on disk and content inside the assembly share one root, so the host page is named by its path
        // from that root; both sources then return the same file for it. See HostPageLocator.ResolveContentRoot.
        var (contentRootDir, hostPageRelativePath) = HostPageLocator.ResolveContentRoot(
            hostPageFullPath,
            AppContext.BaseDirectory,
            EmbeddedContentBaseFolder
        );

        _logger.CreatingFileProvider(contentRootDir, hostPageRelativePath);

        var manager = new WebView2AotBlazorManager(
            _compositionHost,
            Services,
            _dispatcher,
            CreateFileProvider(contentRootDir),
            RootComponents.JSComponents,
            hostPageRelativePath,
            args => UrlLoading?.Invoke(this, args),
            args => BlazorWebViewInitializing?.Invoke(this, args),
            args => BlazorWebViewInitialized?.Invoke(this, args),
            _logger
        );

        _manager = manager;
        manager.BrowserProcessFailed += HandleBrowserProcessFailed;
        manager.NavigationFinished += HandleNavigationFinished;

        // Armed here rather than in the host's constructor, so a view that never starts holds nothing back. The gate goes up before
        // the browser exists: InitializeAsync is what creates it and attaches its render target, and ApplyVisibility writes the
        // controller as soon as the host has one, so there is no moment of an on-screen browser with no page in it.
        if (HideUntilFirstPaint)
        {
            _compositionHost.BeginPaintGate();
            ArmPaintTimeout();
        }

        try
        {
            // The browser has to exist before anything can navigate: a navigation issued to a window with no browser is
            // dropped rather than queued, and the app would open on a blank page.
            await manager.InitializeAsync(cancellationToken).ConfigureAwait(true);
        }
        catch
        {
            // A start-up that failed will never paint, so leaving the gate up would hide the browser for good. Only the gate armed
            // above is undone here; the failure itself still goes to whoever awaited this.
            _compositionHost.ReleasePaintGate();
            throw;
        }

        foreach (var rootComponent in RootComponents)
        {
            _logger.AddingRootComponent(
                rootComponent.ComponentType.FullName ?? string.Empty,
                rootComponent.Selector,
                rootComponent.Parameters?.Count ?? 0
            );
        }

        // The page is not loaded yet, so this normally completes synchronously. Nothing awaits the diff, so a failing mount is
        // reported through the dispatcher's unawaited-work path rather than left on a task nobody holds.
        _dispatcher.ObserveUnawaited(QueueMountDiff([.. RootComponents], manager));

        _logger.StartingInitialNavigation(StartPath);
        manager.Navigate(StartPath);
    }

    /// <summary>
    /// Creates the provider that serves static assets: content embedded in the assembly first, then the files under
    /// <paramref name="contentRootDir"/>. Override to serve content from elsewhere; combine with a
    /// <see cref="CompositeFileProvider"/> to keep either source.
    /// </summary>
    /// <param name="contentRootDir">Directory all asset paths are relative to. It is the site root — the folder
    /// named by <see cref="EmbeddedContentBaseFolder"/> beside the executable — when the host page is inside it,
    /// and otherwise the folder holding the host page.</param>
    public virtual IFileProvider CreateFileProvider(string contentRootDir)
    {
        var embedded = EmbeddedContent.Create(EmbeddedContentAssembly, EmbeddedContentBaseFolder);

        // In development the content is not copied next to the executable; Microsoft's static-content provider serves it.
        IFileProvider disk = Directory.Exists(contentRootDir)
            ? new PhysicalFileProvider(contentRootDir)
            : new NullFileProvider();

        return ComposeContentProvider(embedded, disk);
    }

    /// <summary>
    /// Builds the provider that serves each request: content inside the assembly first, then files on disk. Both
    /// are rooted at the same site root, so one path returns the same file from either source.
    /// </summary>
    /// <param name="embedded">Content compiled into the assembly, or <see langword="null"/> when it has none.</param>
    /// <param name="disk">Files beside the executable, or a provider that returns no files.</param>
    /// <remarks>
    /// Internal so unit tests can check this together with host-page resolution without creating a window or a browser.
    /// </remarks>
    internal static IFileProvider ComposeContentProvider(
        IFileProvider? embedded,
        IFileProvider disk
    )
    {
        return embedded switch
        {
            null => disk,
            _ when disk is NullFileProvider => embedded,
            _ => new CompositeFileProvider(embedded, disk),
        };
    }

    /// <summary>
    /// Runs <paramref name="workItem"/> with the scoped services a component would see.
    /// </summary>
    /// <returns><see langword="false"/> when Blazor is not running, so the work item was never called.</returns>
    public virtual async Task<bool> TryDispatchAsync(Action<IServiceProvider> workItem)
    {
        ArgumentNullException.ThrowIfNull(workItem);

        var manager = _manager;
        return manager is not null
            && !IsDisposed
            && await manager.TryDispatchAsync(workItem).ConfigureAwait(false);
    }

    /// <summary>Tells the browser its window moved so anchored popups follow it.</summary>
    public void NotifyParentWindowPositionChanged()
    {
        ThrowIfNotOnUIThread();
        _compositionHost.NotifyParentWindowPositionChanged();
    }

    /// <summary>Moves keyboard focus into the browser.</summary>
    /// <returns><see langword="true"/> when the browser existed and took the focus.</returns>
    public bool MoveFocus(
        COREWEBVIEW2_MOVE_FOCUS_REASON reason =
            COREWEBVIEW2_MOVE_FOCUS_REASON.COREWEBVIEW2_MOVE_FOCUS_REASON_PROGRAMMATIC
    )
    {
        ThrowIfNotOnUIThread();
        return Controller is { } controller
            && controller.MoveFocus(reason, throwOnError: false).IsSuccess;
    }

    /// <summary>
    /// Disconnects components and the browser. Must run on the UI thread; later calls return the same task.
    /// </summary>
    /// <remarks>
    /// Await this before destroying the window: component disposal needs a live browser, and the message loop has to
    /// keep pumping while it runs.
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        if (_disposeTask is null)
        {
            ThrowIfNotOnUIThread();

            // Announced here rather than in the overridable body: teardown starts now, whatever an override does next,
            // and work already in flight that reaches for a closing object is racing shutdown instead of failing.
            _dispatcher.NotifyShuttingDown();
            _disposeTask = DisposeCoreAsync();
        }

        return new ValueTask(_disposeTask);
    }

    /// <summary>
    /// Starts teardown without awaiting it, for an owner that cannot await — a window being disposed rather than closed.
    /// A view already tearing down is left alone, and a failure goes where every other unawaited failure of this view goes
    /// instead of into the finalizer queue. Never throws: called from a foreign thread it hands the job to this view's own
    /// queue, and if that queue has completed there is no pump left to run it on, which is logged rather than thrown.
    /// </summary>
    internal void DisposeUnawaited()
    {
        if (_disposeTask is not null)
        {
            return;
        }

        if (!_queue.CheckAccess())
        {
            if (_queue.TryPost(DisposeUnawaited))
            {
                return;
            }

            _logger.ViewDisposalDropped();
            return;
        }

        _dispatcher.ObserveUnawaited(DisposeAsync().AsTask());
    }

    /// <summary>
    /// Reports a teardown failure that nobody awaited: always an error in the log, then handed to the same unhandled path
    /// as any other failure of this view — which stays quiet once the view is gone, because promoting a failure after its
    /// own object has been released would crash an application that has already moved on.
    /// </summary>
    internal void ReportTeardownFailure(Exception exception)
    {
        _logger.ViewTeardownFailed(exception);
        HandleDispatchedFailure(exception);
    }

    /// <summary>Tears the view down. Override to add teardown, and call the base implementation.</summary>
    protected virtual async Task DisposeCoreAsync()
    {
        RootComponents.CollectionChanged -= HandleRootComponentsChanged;

        // Captured before the field is nulled: the finally below releases through this local, because _manager is
        // deliberately gone by then and releasing through the field was always a no-op.
        var manager = _manager;
        try
        {
            if (manager is not null)
            {
                _manager = null;

                try
                {
                    await DisconnectIpcAsync().ConfigureAwait(true);
                }
                catch (Exception exception)
                {
                    // Best effort: the browser process may already be gone.
                    _logger.IpcBridgeDisconnectFailed(exception);
                }

                // Components first: their disposal code can no longer run once the browser is closed.
                await _dispatcher.InvokeAsync(manager.DisposeAsync).ConfigureAwait(true);
            }
        }
        finally
        {
            // Then the browser and its visual, then the environment that created them. The queue and its
            // synchronization context deliberately stay alive: whoever is awaiting this disposal still needs them, and
            // other views on the thread share them.
            _compositionHost.Dispose();
            manager?.ReleaseOwnedEnvironment();

            _queue.UnhandledException -= HandleQueueUnhandledException;
        }
    }

    /// <summary>
    /// Silences the JS side of the IPC bridge before teardown, so a late message cannot reach a disposed renderer
    /// (dotnet/maui#34855).
    /// </summary>
    protected virtual async Task DisconnectIpcAsync()
    {
        if (WebView is { } webView)
        {
            await webView
                .ExecuteScriptAsync(
                    """
                    window.external = {
                    	sendMessage: message => {},
                    	receiveMessage: callback => {}
                    };
                    """
                )
                .ConfigureAwait(true);
        }
    }

    private void HandleRootComponentsChanged(
        object? sender,
        NotifyCollectionChangedEventArgs eventArgs
    )
    {
        // Before start the collection is applied by StartCoreAsync; after disposal there is nothing to apply it to.
        if (_manager is not { } manager || IsDisposed)
        {
            return;
        }

        // Snapshot on the thread that owns the collection: Clear raises Reset with both item lists null, so the
        // event args cannot say what went away. Diffing the wanted set against the mounted set can.
        var desired = RootComponents.ToArray();

        // A collection change has no awaiter either — the caller was a UI event on the collection.
        _dispatcher.ObserveUnawaited(QueueMountDiff(desired, manager));
    }

    /// <summary>
    /// Queues one diff toward <paramref name="desired"/>. Diffs run one at a time in request order, and a component is recorded as
    /// mounted only once its add has returned successfully, so a failed mount is never followed by an unmount of something the
    /// renderer never received.
    /// </summary>
    private Task QueueMountDiff(RootComponent[] desired, WebView2AotBlazorManager manager) =>
        _diffs.QueueAsync(
            desired,
            component => component.AddToWebViewManagerAsync(manager),
            component => component.RemoveFromWebViewManagerAsync(manager),
            _dispatcher.ReportUnawaitedFailure
        );

    /// <summary>
    /// Passes the browser's report that a navigation ended on to whoever is waiting for this view's page — see
    /// <see cref="NavigationFinished"/> .
    /// </summary>
    private void HandleNavigationFinished(bool isSuccess) => NavigationFinished?.Invoke(isSuccess);

    private void HandleBrowserProcessFailed(BrowserProcessFailedEventArgs args)
    {
        BrowserProcessFailed?.Invoke(this, args);

        if (args.IsTerminal && BrowserProcessFailed is null)
        {
            HandleDispatchedFailure(
                new InvalidOperationException(
                    $"The WebView2 {args} and the page can no longer render."
                )
            );
        }
    }

    private void HandleDispatchedFailure(Exception exception)
    {
        if (IsDisposed)
        {
            // Nothing left to promote it to. The caller's task still faults.
            _logger.DispatchAfterDisposalIgnored(exception);
            return;
        }

        var args = new BlazorWebViewUnhandledExceptionEventArgs(exception);
        try
        {
            RaiseUnhandledException(args);
        }
        catch (Exception handlerException)
        {
            if (!_dispatcher.IsShuttingDown)
            {
                Win32MessageQueue.RethrowAsUnhandled(
                    new AggregateException(exception, handlerException)
                );
            }

            return;
        }

        // During teardown the report stays a report: which upstream failures are an expected race is decided by matching
        // exception wording, so promotion here would end the process whenever that wording moves.
        if (!args.Handled && !_dispatcher.IsShuttingDown)
        {
            Win32MessageQueue.RethrowAsUnhandled(exception);
        }
    }

    private void HandleQueueUnhandledException(
        object? sender,
        Win32UnhandledExceptionEventArgs eventArgs
    )
    {
        if (eventArgs.Handled)
        {
            return;
        }

        // Work posted through the synchronization context (async void continuations) reaches the same handler a
        // component exception does, so an app has one place to decide whether to survive.
        var args = new BlazorWebViewUnhandledExceptionEventArgs(eventArgs.Exception);
        RaiseUnhandledException(args);
        eventArgs.Handled = args.Handled;
    }

    private void RaiseUnhandledException(BlazorWebViewUnhandledExceptionEventArgs args)
    {
        UnhandledException?.Invoke(this, args);

        // Logged after the invocation so the level can follow the outcome: a failure with Handled set is a
        // deliberate choice by the application, and an Error entry would describe it as a defect.
        if (args.Handled)
        {
            _logger.UnhandledExceptionMarkedHandled(args.Exception);
        }
        else
        {
            _logger.UnhandledExceptionRaised(args.Exception);
        }
    }

    private void ThrowIfStarted()
    {
        if (_startTask is not null)
        {
            throw new InvalidOperationException(
                "This property cannot be changed after the view has started."
            );
        }
    }

    private void ThrowIfNotOnUIThread()
    {
        if (!_queue.CheckAccess())
        {
            throw new InvalidOperationException(
                "A BlazorWebView must be used on the thread that created it."
            );
        }
    }
}
