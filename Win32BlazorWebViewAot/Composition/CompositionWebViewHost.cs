// The WebView2 half of a window: an ICoreWebView2CompositionController wired into the visual tree, plus the input and
// cursor plumbing only composition hosting needs. Knows nothing about Blazor.

namespace Win32BlazorWebViewAot;

/// <summary>
/// Hosts a WebView2 browser as a visual in a window's composition tree and forwards native input to it.
/// </summary>
internal sealed class CompositionWebViewHost : IDisposable
{
    private readonly Win32Window _window;
    private IComObject<ICoreWebView2CompositionController>? _compositionController;
    private IComObject<ICoreWebView2Controller>? _controller;
    private IComObject<ICoreWebView2>? _webView;
    private IComObject<ICoreWebView2Controller2>? _colorableController;
    private CompositionControllerEvents? _controllerEvents;
    private CompositionPointerHandler? _pointerHandler;
    private IComObject<IOleInPlaceActiveObject>? _inPlaceActiveObject;
    private CompositionDropTarget? _dropTarget;
    private bool _isDisposed;

    /// <summary>Creates the composition surface for <paramref name="window"/> and attaches it to its message flow.</summary>
    public CompositionWebViewHost(Win32Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        _window = window;

        // Start from where the window actually stands: a view created before Show() has nothing to render yet.
        _windowVisible = window.IsVisible;
        Target = new CompositionTarget(window.Handle);

        try
        {
            window.AttachComposition(this);

            // The backdrop goes in before the window has ever been shown, because that is when it is needed: a window that
            // appears with nothing composed in it reads as a blank white rectangle until the first real frame arrives. Its
            // color starts as this user's app-mode color and changes only if the application names one — see BackgroundColor.
            _systemBackdropColor = StartupBackdrop.SystemDefault;
            _backdropColor = _systemBackdropColor;
            _backdropVisual = Target.Compositor.CreateSpriteVisual();
            _backdropVisual.Brush = Target.Compositor.CreateColorBrush(
                _backdropColor.ToVisualColor()
            );
            Target.RootVisual.Children.InsertAtBottom(_backdropVisual);

            SizeClientVisuals(window.ClientRect);
            Target.Resize(window.ClientRect);

            // A composition-hosted page can only receive a drop because this host registered for it, so it is on by default. Failing
            // there costs the window its drops, not the view: registration stays off and the failure is reported once at start.
            try
            {
                AllowDrop = true;
            }
            catch (Exception exception)
            {
                DropRegistrationFailure = exception;
            }
        }
        catch
        {
            // Nothing disposes an object whose constructor threw, and the window now holds this host as its composition
            // surface. Releasing here is what keeps the visual and any apartment reference from outliving the attempt.
            Dispose();
            throw;
        }
    }

    /// <summary>The composition tree this host renders into.</summary>
    public CompositionTarget Target { get; }

    /// <summary>
    /// The color that fills the client area until the page draws itself, and shows through any part of a page that draws
    /// nothing. Unset follows this user's light or dark app mode: white on a light desktop, RGB(32, 32, 32) on a dark
    /// one. Naming a color takes effect at once, so an assignment made before the window first appears is carried by its
    /// very first frame.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The host has been disposed.</exception>
    public WebViewColor? BackgroundColor
    {
        get => _namedBackgroundColor;
        set
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);

            _namedBackgroundColor = value;
            ApplyBackdropColor();
        }
    }

    /// <summary>
    /// What the constructor's attempt at drop registration drew, or <see langword="null"/> when it succeeded. A later explicit
    /// <see cref="AllowDrop"/> that works clears it.
    /// </summary>
    internal Exception? DropRegistrationFailure { get; private set; }

    /// <summary>
    /// Whether the window accepts drags started outside it. Setting it registers or revokes the OLE drop
    /// target, so it can be changed at any time; drops that arrive before the browser exists are refused.
    /// </summary>
    /// <exception cref="InvalidOperationException">OLE could not be initialized on this thread (it must be STA).</exception>
    public bool AllowDrop
    {
        get => _dropTarget is not null;
        set
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);

            if (value == (_dropTarget is not null))
            {
                return;
            }

            if (value)
            {
                OleApartment.AddRef();

                var target = new CompositionDropTarget(_window.Handle, () =>
                    _compositionController
                );
                var result = Native.RegisterDragDrop(_window.Handle, target);

                // A stale registration — one a previous holder of this HWND never revoked — comes back as
                // DRAGDROP_E_ALREADYREGISTERED, or as DRAGDROP_E_INVALIDHWND when the window gained its composition visual
                // after that registration was made and OLE's record for the HWND went stale. Either way OLE keeps routing
                // drops to whatever it already holds, so taking over means revoking first and registering again; storing
                // this target while OLE still points elsewhere would leave drops going to a controller nobody can reach.
                // A genuinely unusable HWND fails the retry too and still throws below.
                if (result.Value is DragdropAlreadyRegistered or DragdropInvalidHwnd)
                {
                    _ = Native.RevokeDragDrop(_window.Handle);
                    result = Native.RegisterDragDrop(_window.Handle, target);
                }

                if (result.IsError)
                {
                    OleApartment.Release();
                    throw new InvalidOperationException(
                        $"RegisterDragDrop failed with 0x{result.Value:x8}; drag & drop is unavailable on this window."
                    );
                }

                _dropTarget = target;
                DropRegistrationFailure = null;
                return;
            }

            ReleaseDropTarget();
        }
    }

    /// <summary>The composition controller, or <see langword="null"/> before the browser is created.</summary>
    internal IComObject<ICoreWebView2CompositionController>? CompositionController =>
        _compositionController;

    /// <summary>
    /// The same browser as its common base interface, for code that expects an ordinary controller (bounds, focus).
    /// </summary>
    internal IComObject<ICoreWebView2Controller>? Controller => _controller;

    /// <summary>The browser instance, or <see langword="null"/> before initialization completes.</summary>
    internal IComObject<ICoreWebView2>? WebView => _webView;

    /// <summary>
    /// Creates the composition controller for <paramref name="environment"/>, attaches it to the root visual and
    /// stretches it across the client area. Must run on the window's UI thread.
    /// </summary>
    /// <remarks>
    /// Cancelling <paramref name="cancellationToken"/> stops this method between steps, including during controller creation,
    /// which is the slowest one. A controller that completes after this wait stopped is released by an observer: a DirectNAot
    /// wrapper gives up its COM reference only in Dispose.
    /// </remarks>
    internal async Task InitializeAsync(
        IComObject<ICoreWebView2Environment> environment,
        CancellationToken cancellationToken
    )
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentNullException.ThrowIfNull(environment);

        if (_compositionController is not null)
        {
            throw new InvalidOperationException(
                "The composition controller has already been created."
            );
        }

        // The creation keeps running when its wait is cancelled, so the task is kept here for an observer that releases a late result.
        var creation = environment.CreateCoreWebView2CompositionControllerAsync(_window.Handle);
        IComObject<ICoreWebView2CompositionController> compositionController;
        try
        {
            compositionController = await creation.WaitAsync(cancellationToken).ConfigureAwait(true)
                ?? throw new InvalidOperationException(
                    $"WebView2 returned no composition controller. Runtime: {WebView2Functions.GetAvailableCoreWebView2BrowserVersionStringWithOptions(null, null) ?? "not installed"}"
                );
        }
        catch
        {
            ReleaseLateController(creation);
            throw;
        }

        try
        {
            _compositionController = compositionController;

            cancellationToken.ThrowIfCancellationRequested();

            // A second wrapper over the same browser object: it holds its own reference and is disposed on its own,
            // which is why this is not double disposal.
            var baseController = compositionController.As<ICoreWebView2Controller>()!;
            _controller = baseController;
            _webView = baseController.CoreWebView2
                ?? throw new InvalidOperationException("The WebView2 controller has no browser.");

            // The color a document paints where it draws nothing, asked for before anything navigates: a page's very first
            // frame is its own empty background. A runtime without this interface keeps whatever the page says, and the
            // backdrop still covers the time before the page draws.
            _colorableController = baseController.As<ICoreWebView2Controller2>();
            ApplyBackdropColor();

            _controllerEvents = new CompositionControllerEvents(compositionController);
            _controllerEvents.CursorChanged += HandleCursorChanged;

            _pointerHandler = new CompositionPointerHandler(compositionController);

            // The browser has no window of its own, so keyboard messages reach it only through this interface.
            _inPlaceActiveObject = compositionController.As<IOleInPlaceActiveObject>();

            var clientRect = _window.ClientRect;
            baseController.Bounds = clientRect;

            // The two controller owners go in before the render target does, so a choice made before the browser existed — a view the
            // app hid during startup, or a window that was hidden while it initialized — is applied as soon as there is one.
            ApplyVisibility();

            // The browser renders into a visual of its own instead of straight into the root, which is what makes it possible to hold
            // the page back: the render target exists from this moment (a browser with no render target paints nothing and never
            // recovers), while the visual joins the tree only when the paint gate opens. The controller stays visible throughout —
            // measured, a controller with IsVisible false produces no frames at all, so hiding it would also hide the very signal that
            // says the page has painted.
            _browserVisual = Target.Compositor.CreateSpriteVisual();
            SizeClientVisuals(clientRect);
            compositionController.RootVisualTarget = _browserVisual;
            UpdateBrowserAttachment();

            Target.Resize(clientRect);
        }
        catch
        {
            ReleaseBrowser();
            throw;
        }
    }

    /// <summary>
    /// Releases a composition controller whose creation completed after this host stopped waiting for it. The wrapper holds its own
    /// COM reference and DirectNAot releases only in Dispose, so nothing else would let go of a late success.
    /// </summary>
    /// <remarks>
    /// The continuation runs on the current synchronization context when there is one — the controller belongs to the thread that asked
    /// for it. Without a context WebView2 raises its callback on that same thread, and the release follows inline.
    /// </remarks>
    private static void ReleaseLateController(
        Task<IComObject<ICoreWebView2CompositionController>?> creation
    )
    {
        var scheduler = SynchronizationContext.Current is null
            ? TaskScheduler.Default
            : TaskScheduler.FromCurrentSynchronizationContext();
        _ = creation.ContinueWith(ReleaseCompleted, scheduler);
    }

    private static void ReleaseCompleted(
        Task<IComObject<ICoreWebView2CompositionController>?> completed
    )
    {
        if (completed.Status == TaskStatus.RanToCompletion)
        {
            completed.Result?.Dispose();
            return;
        }

        _ = completed.Exception; // Reading it marks the task observed.
    }

    /// <summary>Keeps the visual and the browser bounds in step with the client area.</summary>
    internal void Resize(RECT clientRect)
    {
        if (_isDisposed)
        {
            return;
        }

        // A child visual is not sized by its parent, so these follow the client area by hand.
        SizeClientVisuals(clientRect);

        Target.Resize(clientRect);

        if (_controller is { } controller)
        {
            // Setting bounds on a browser that was just closed throws the invalid-state HRESULT; layout is advisory.
            try
            {
                controller.Bounds = clientRect;
            }
            catch (Exception)
            {
                // Ignored: the browser is going away.
            }
        }
    }

    // Two independent reasons for the browser to stop rendering: the window is minimized or hidden, and the application asked for an
    // invisible view. Each owner sets its own flag and the answer is the AND of both, computed here — a plain write from either side
    // lets one owner undo the other, so a resize used to re-show a view the app had hidden.
    private bool _windowVisible = true;
    private bool _contentVisible = true;

    // A third reason exists, and it hides nothing by writing to the controller. A browser's first presented frame is opaque and carries
    // no page, so a view shown at that moment shows white for as long as the document takes to load. BeginPaintGate keeps the browser's
    // visual out of the composition tree until the page reports a painted frame, and ReleasePaintGate puts it in for good. Keeping the
    // controller visible while gated is what makes the signal reachable: with IsVisible false Chromium produces no frames, so nothing is
    // ever drawn and nothing ever reports that it has been.
    private SpriteVisual? _backdropVisual;
    private WebViewColor? _namedBackgroundColor;
    private WebViewColor _systemBackdropColor = WebViewColor.White;
    private WebViewColor _backdropColor = WebViewColor.White;
    private SpriteVisual? _browserVisual;
    private bool _browserAttached;
    private bool _paintGated;

    /// <summary>Whether the paint gate is holding this browser's visual out of the composition tree right now. A browser that is hidden
    /// for another reason has nothing to hold back, so an attached visual means the gate is open even when it was never released.</summary>
    internal bool IsPaintGated => _paintGated && !_browserAttached;

    /// <summary>
    /// Keeps the browser's visual out of the composition tree until <see cref="ReleasePaintGate"/> runs. Asked for before the browser
    /// exists as well: the flag is what carries the decision, because there is no visual to hold back yet.
    /// </summary>
    internal void BeginPaintGate()
    {
        _paintGated = true;
        UpdateBrowserAttachment();
    }

    /// <summary>Ends the gate for good. Later navigations are not gated again, so a reload never blanks the window.</summary>
    internal void ReleasePaintGate()
    {
        if (!_paintGated)
        {
            return;
        }

        _paintGated = false;
        UpdateBrowserAttachment();
    }

    /// <summary>
    /// Adds the browser's visual to the window's tree. Called once per browser: a visual added twice would be moved, not duplicated.
    /// </summary>
    private void AttachBrowserVisual()
    {
        if (_isDisposed || _browserAttached || _browserVisual is not { } visual)
        {
            return;
        }

        _browserAttached = true;
        // InsertAtTop: the browser composes above anything else the window draws, which is what a later backdrop sibling goes under.
        Target.RootVisual.Children.InsertAtTop(visual);
        Target.Commit();
    }

    /// <summary>
    /// Decides whether the browser's visual belongs in the tree: once it is there it stays, and before that it goes in when the page has
    /// painted — or sooner, when something else already hides the browser. A minimized window or an application flag off leaves nothing to
    /// protect, and attaching then means a later show reveals the page as soon as it draws rather than waiting on the gate.
    /// </summary>
    private void UpdateBrowserAttachment()
    {
        if (_browserAttached)
        {
            return;
        }

        // Held only while the browser would otherwise be on screen: once either owner hides it there is nothing left to protect.
        if (!_paintGated || !_windowVisible || !_contentVisible)
        {
            AttachBrowserVisual();
        }
    }

    /// <summary>Sizes the two visuals that cover the window: the backdrop and, once it exists, the browser.</summary>
    private void SizeClientVisuals(RECT clientRect)
    {
        var size = new System.Numerics.Vector2(clientRect.Width, clientRect.Height);

        if (_backdropVisual is { } backdrop)
        {
            backdrop.Size = size;
        }

        if (_browserVisual is { } browser)
        {
            browser.Size = size;
        }
    }

    /// <summary>
    /// Repaints the window's background with the color the application named, or with this user's app-mode color when it
    /// named none, and hands that same color to a browser which already exists so an area a page leaves unpainted
    /// matches the window. The registry is read once per host (in the constructor), so asking for the color again costs
    /// nothing.
    /// </summary>
    private void ApplyBackdropColor()
    {
        _backdropColor = _namedBackgroundColor ?? _systemBackdropColor;

        if (_backdropVisual is { } backdrop)
        {
            backdrop.Brush = Target.Compositor.CreateColorBrush(_backdropColor.ToVisualColor());
        }

        if (_colorableController is { } colorable)
        {
            colorable
                .Object.put_DefaultBackgroundColor(_backdropColor.ToCompositionColor())
                .ThrowOnError();
        }
    }

    /// <summary>
    /// Hides or shows the browser because the window did: minimized, restored, hidden or shown. Before the browser exists
    /// the request is only remembered and applied when it is created.
    /// </summary>
    internal void SetWindowVisible(bool visible)
    {
        if (_windowVisible == visible)
        {
            return;
        }

        _windowVisible = visible;
        ApplyVisibility();
        UpdateBrowserAttachment();
    }

    /// <summary>
    /// Hides or shows the browser because the application asked it to. Remembered until the browser exists, so setting it
    /// during startup is not lost.
    /// </summary>
    internal void SetContentVisible(bool visible)
    {
        if (_contentVisible == visible)
        {
            return;
        }

        _contentVisible = visible;
        ApplyVisibility();
        UpdateBrowserAttachment();
    }

    /// <summary>Pushes the combined decision to the browser, which is the only thing that ever gets written.</summary>
    private void ApplyVisibility()
    {
        if (_controller is not { } controller)
        {
            return;
        }

        try
        {
            controller.IsVisible = _windowVisible && _contentVisible;
        }
        catch (Exception)
        {
            // Ignored: the browser is going away.
        }
    }

    /// <summary>Moves keyboard focus into the browser.</summary>
    internal void MoveFocus() =>
        _ = _controller?.MoveFocus(
            COREWEBVIEW2_MOVE_FOCUS_REASON.COREWEBVIEW2_MOVE_FOCUS_REASON_PROGRAMMATIC,
            throwOnError: false
        );

    /// <summary>Tells the browser its parent window moved, so dropdowns and popups anchor correctly.</summary>
    internal void NotifyParentWindowPositionChanged() =>
        _ = _controller?.NotifyParentWindowPositionChanged(throwOnError: false);

    /// <summary>Forwards a client-area pointer move.</summary>
    internal void SendMouseMove(uint keyStates, POINT clientPoint) =>
        SendMouse(CompositionInputHandler.MoveKind, keyStates, 0, clientPoint);

    /// <summary>Forwards a client-area mouse button message.</summary>
    internal void SendMouseButton(uint message, uint keyStates, POINT clientPoint)
    {
        if (CompositionInputHandler.ButtonKind(message) is not { } kind)
        {
            return;
        }

        // Double-clicks arrive as down/up/dblclk; the browser needs all three to select words and lines.
        SendMouse(kind, keyStates, 0, clientPoint);
    }

    /// <summary>
    /// Forwards a wheel message. Wheel messages carry screen coordinates (unlike every other mouse message), so the
    /// caller converts them before arriving here.
    /// </summary>
    internal void SendMouseWheel(bool isHorizontal, int delta, uint keyStates, POINT clientPoint) =>
        SendMouse(
            CompositionInputHandler.WheelKind(isHorizontal),
            keyStates,
            unchecked((uint)delta),
            clientPoint
        );

    /// <summary>Tells the browser the pointer left the window, so hover states can clear.</summary>
    internal void SendMouseLeave() => SendMouse(CompositionInputHandler.LeaveKind, 0, 0, default);

    /// <summary>
    /// Forwards one <c>WM_POINTER*</c> message (touch or pen). Does nothing when the installed runtime cannot describe a
    /// pointer; mouse messages keep working in that case.
    /// </summary>
    /// <summary>
    /// Hands one pointer message to the browser. False means there was no browser to take it, or the runtime refused
    /// pointers: the window must then let <c>DefWindowProcW</c> answer the message.
    /// </summary>
    internal bool SendPointer(uint message, uint pointerId) =>
        _pointerHandler is { } handler && handler.Send(message, pointerId, _window.Handle);

    /// <summary>
    /// Gives the browser first refusal on a keyboard message before the loop translates it. This is how tab traversal,
    /// browser accelerators and IME-driven text composition arrive at a composition-hosted page.
    /// </summary>
    /// <param name="messageAddress">Address of the <c>MSG</c> being pumped; WebView2 reads it, it is not copied.</param>
    /// <returns><see langword="true"/> when the browser consumed the message and the loop must not translate it.</returns>
    internal bool TryTranslateAccelerator(nint messageAddress)
    {
        if (_isDisposed || _inPlaceActiveObject is null)
        {
            return false;
        }

        // S_OK only. This is IOleInPlaceActiveObject, whose contract answers S_FALSE for "the message was not translated"
        // and instructs the container to do its own translation in exactly that case; a success-code test (SUCCEEDED is
        // >= 0) would swallow S_FALSE and skip TranslateMessage. A composition-hosted page builds text from the key events
        // it receives, so typing survives either way here — the strict test is what the contract asks for, and it is what a
        // windowed hosting mode or an older runtime would need. Anything else, including a browser that just died, leaves
        // the message to the normal loop.
        return _inPlaceActiveObject.Object.TranslateAccelerator(messageAddress).Value == 0;
    }

    private void SendMouse(
        COREWEBVIEW2_MOUSE_EVENT_KIND kind,
        uint keyStates,
        uint mouseData,
        POINT clientPoint
    )
    {
        if (_isDisposed || _compositionController is null)
        {
            return;
        }

        // The browser can disappear under us (crash, teardown); input is best-effort by nature.
        _ = _compositionController.Object.SendMouseInput(
            kind,
            CompositionInputHandler.TranslateKeyStates(keyStates),
            mouseData,
            clientPoint
        );
    }

    // OLE drag-registration failures are not HRESULTs in the system range, so DirectN exposes no fields for them.
    private const int DragdropAlreadyRegistered = unchecked((int)0x80040100);
    private const int DragdropInvalidHwnd = unchecked((int)0x80040101);
    private const int DragdropNotRegistered = unchecked((int)0x80040001);

    /// <summary>
    /// Unregisters the drop target and drops this host's reference on the thread's OLE apartment. Revoking is best-effort:
    /// a window being torn down may already have lost its registration, which is the case the error reports.
    /// </summary>
    private void ReleaseDropTarget()
    {
        if (Interlocked.Exchange(ref _dropTarget, null) is null)
        {
            return;
        }

        // The registration belongs to the HWND, so a host that another one replaced must not revoke it: doing so would
        // unregister the newer target and leave that host believing drops are enabled. Its own apartment reference is still
        // released below, because that count is per host.
        if (_window.IsAttachedComposition(this))
        {
            var result = Native.RevokeDragDrop(_window.Handle);
            System.Diagnostics.Debug.Assert(
                result.IsSuccess || result.Value == DragdropNotRegistered,
                $"RevokeDragDrop failed with 0x{result.Value:x8}"
            );
        }

        OleApartment.Release();
    }

    private void HandleCursorChanged(object? sender, HCURSOR cursor)
    {
        if (_isDisposed)
        {
            return;
        }

        // WM_SETCURSOR applies it on the next mouse move; applying it now also covers a cursor change while the
        // pointer is stationary (a page restyling the element under the pointer).
        _window.SetWebViewCursor(cursor);
        _ = Native.SetCursor(cursor);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;

        // Revoke before closing the browser: a drag still in flight must not be forwarded to a controller that is gone.
        ReleaseDropTarget();
        ReleaseBrowser();

        // The backdrop belongs to the window rather than to one browser: it leaves with the host and survives a browser restart.
        if (Interlocked.Exchange(ref _backdropVisual, null) is { } backdropVisual)
        {
            try
            {
                Target.RootVisual.Children.Remove(backdropVisual);
            }
            catch (Exception)
            {
                // The tree may already be gone with the window.
            }

            backdropVisual.Dispose();
        }

        Target.Dispose();
    }

    /// <summary>
    /// Drops a browser that a start attempt created but never finished with, so a later attempt can create a fresh one.
    /// The host stays usable: it belongs to the window, not to one attempt, and its composition visual and drop registration
    /// are exactly what the next browser needs.
    /// </summary>
    internal void ResetBrowser()
    {
        if (!_isDisposed)
        {
            ReleaseBrowser();
        }
    }

    private void ReleaseBrowser()
    {
        // Order matters: unsubscribe, then detach the visual, then close the controller, then drop the wrappers.
        Interlocked.Exchange(ref _controllerEvents, null)?.Dispose();
        Interlocked.Exchange(ref _pointerHandler, null);
        Interlocked.Exchange(ref _inPlaceActiveObject, null)?.Dispose();
        Interlocked.Exchange(ref _colorableController, null)?.Dispose();

        var compositionController = Interlocked.Exchange(ref _compositionController, null);
        if (compositionController is not null)
        {
            try
            {
                compositionController.RootVisualTarget = null;
            }
            catch (Exception)
            {
                // The browser process may already be gone.
            }
        }

        // The visual goes with the browser it rendered: a start attempt that is retried creates a fresh one.
        if (Interlocked.Exchange(ref _browserVisual, null) is { } browserVisual)
        {
            _browserAttached = false;
            try
            {
                Target.RootVisual.Children.Remove(browserVisual);
            }
            catch (Exception)
            {
                // The tree may already be gone with the window.
            }

            browserVisual.Dispose();
        }

        var controller = Interlocked.Exchange(ref _controller, null);
        controller?.Close(throwOnError: false);

        Interlocked.Exchange(ref _webView, null)?.Dispose();
        controller?.Dispose();
        compositionController?.Dispose();
    }
}
