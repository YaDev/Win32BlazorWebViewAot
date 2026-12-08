namespace Win32BlazorWebViewAot;

/// <summary>
/// Pointer input and cursors: caption drag, double-click detection, mouse capture, mouse move/leave forwarding, WM_SETCURSOR resize cursors. Add new input or cursor behaviour here.
/// </summary>
public partial class Win32Window
{
    /// <summary>
    /// Width of the resize band in device-independent pixels, defaulting to
    /// <see cref="WindowDpiHelper.DefaultResizeBorderDip"/> (the native frame's grab width). Clamped to at least 4 DIP
    /// by <see cref="WindowDpiHelper.GetResizeBorderPixels"/>, the floor requires.
    /// </summary>
    public int ResizeBorderDip { get; set; } = WindowDpiHelper.DefaultResizeBorderDip;

    /// <summary>
    /// Starts the native window-move loop, as if the OS title bar had been grabbed. Call while a mouse button is
    /// still down — e.g. from a page drag region's mousedown handler — so Windows tracks the pointer until release.
    /// A maximized window cannot be moved this way; restore it first (see <see cref="Restore"/>).
    /// Only borderless windows need it — a window with a native caption (<see cref="TitleBarWin32Window"/>) is dragged by
    /// its own title bar, and calling this there just starts a second move loop.
    /// </summary>
    public unsafe void BeginDrag()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        // A native caption maximizes on double-click; a page-drawn one cannot, because the first mousedown already
        // handed the pointer to the modal move loop below — the browser never sees a completed click pair, so no DOM
        // dblclick event can fire. Re-detect it from the same facts Windows uses: this press follows the previous drag's
        // release within GetDoubleClickTime and inside the SM_CXDOUBLECLK x SM_CYDOUBLECLK rectangle around it.
        if (_lastDragEndTicks != 0)
        {
            if (
                Native.GetCursorPos(out POINT cursor)
                && IsCaptionDoubleClick(
                    elapsedMs: Environment.TickCount64 - _lastDragEndTicks,
                    dx: cursor.x - _lastDragEndPos.x,
                    dy: cursor.y - _lastDragEndPos.y,
                    doubleClickTimeMs: Native.GetDoubleClickTime(),
                    widthPx: Native.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXDOUBLECLK),
                    heightPx: Native.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYDOUBLECLK)
                )
            )
            {
                _lastDragEndTicks = 0;
                if (Native.IsZoomed(Handle))
                {
                    Restore();
                }
                else
                {
                    Maximize();
                }

                return;
            }
        }

        // ReleaseCapture hands the pointer to DefWindowProc, and the synthesized non-client down starts its modal
        // move loop. This is the standard recipe for hosts that let the page drive window movement.
        //
        // The parameter carries the pointer position, as a real non-client down does: Windows measures the offset it drags by from
        // that point, so an empty one moves the window by whatever the last tracked gesture left over. Zero stays only where the
        // cursor cannot be read at all.
        _ = Native.ReleaseCapture();
        var dragStart = Native.GetCursorPos(out POINT pressPoint)
            ? MessageParameters.FromScreenPoint(pressPoint)
            : new LPARAM();

        _ = Native.SendMessageW(
            Handle,
            MessageDecoder.WM_NCLBUTTONDOWN,
            new WPARAM { Value = (nuint)HitTestResult.HTCAPTION },
            dragStart
        );

        // The loop consumed the release that ended it; remember where and when, for the double-click above.
        if (Native.GetCursorPos(out POINT endPos))
        {
            _lastDragEndTicks = Environment.TickCount64;
            _lastDragEndPos = endPos;
        }
        else
        {
            _lastDragEndTicks = 0;
        }
    }

    /// <summary>
    /// Asks this thread's message queue to start the move loop, instead of starting it here. Use it from a WebView2 event handler or
    /// an <c>[JSInvokable]</c> method: the modal loop then runs on a later turn of the pump rather than nested inside the callback that
    /// asked for it, so the events arriving while the window is dragged are still delivered. Returns <see langword="false"/> when this
    /// thread has no queue pumping — call <see cref="BeginDrag"/> directly from a thread that owns the window but does not pump.
    /// </summary>
    public bool TryPostBeginDrag() => Win32MessageQueue.Current?.TryPost(BeginDrag) ?? false;

    /// <summary>
    /// Posts the drag as <see cref="TryPostBeginDrag"/> does and completes once the move loop has ended, so an application can await the
    /// gesture rather than guess when the pointer was released. The task faults with <see cref="InvalidOperationException"/> — never a
    /// throw at the call site — when this thread has no queue, or its queue stopped accepting work.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The window has been destroyed.</exception>
    public Task BeginDragAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        var queue = Win32MessageQueue.Current;
        if (queue is null)
        {
            return Task.FromException(
                new InvalidOperationException(
                    "BeginDragAsync needs the message queue of the thread that pumps this window, and this thread has none."
                )
            );
        }

        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        if (
            !queue.TryPost(() =>
            {
                try
                {
                    BeginDrag();
                    completion.TrySetResult();
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            })
        )
        {
            completion.TrySetException(
                new InvalidOperationException(
                    "The message queue of this window's thread no longer accepts work, so the drag cannot start."
                )
            );
        }

        return completion.Task.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Whether a caption press follows the previous drag release closely enough to be the native double-click that
    /// maximizes: inside <paramref name="doubleClickTimeMs"/> and inside the rectangle of
    /// <paramref name="widthPx"/> x <paramref name="heightPx"/> centered on the release point, edges inclusive.
    /// Exposed for the harness; a real modal move loop needs a real mouse.
    /// </summary>
    internal static bool IsCaptionDoubleClick(
        long elapsedMs,
        int dx,
        int dy,
        uint doubleClickTimeMs,
        int widthPx,
        int heightPx
    ) =>
        elapsedMs >= 0
        && (ulong)elapsedMs < doubleClickTimeMs
        && Math.Abs((long)dx) * 2 <= widthPx
        && Math.Abs((long)dy) * 2 <= heightPx;

    /// <summary>
    /// Sets the cursor that <c>WM_SETCURSOR</c> applies while the pointer is over the client area, which is how a
    /// composition-hosted WebView shows its own text/link/resize cursors.
    /// </summary>
    internal void SetWebViewCursor(HCURSOR cursor) => _webViewCursor = cursor;

    /// <summary>
    /// Called for every <c>WM_POINTER*</c> message of a touch or pen contact. The default forwards it to the browser.
    /// </summary>
    /// <param name="message">The pointer message.</param>
    /// <param name="pointerId">The id identifying this contact across its whole lifecycle.</param>
    /// <returns>
    /// <see langword="true"/> when the contact was consumed and the message is answered; <see langword="false"/> to have
    /// the window answer it through <c>DefWindowProcW</c>, which is what turns a contact into mouse input on a runtime that
    /// cannot take pointers. Return <see langword="true"/> only if you handled the contact yourself.
    /// </returns>
    protected virtual bool OnPointer(uint message, uint pointerId) =>
        _composition?.SendPointer(message, pointerId) ?? false;

    /// <summary>Called for every client-area <c>WM_MOUSEMOVE</c>.</summary>
    protected virtual void OnMouseMove(uint keyStates, POINT clientPoint) =>
        _composition?.SendMouseMove(keyStates, clientPoint);

    /// <summary>Called when the pointer left the client area (after <c>TrackMouseEvent</c> armed it).</summary>
    protected virtual void OnMouseLeave() => _composition?.SendMouseLeave();

    /// <summary>
    /// Takes mouse capture so a drag that leaves the window keeps producing messages for the page.
    /// </summary>
    /// <remarks>
    /// <c>SetCapture</c> cannot answer whether this window now has capture: it names the window that previously held it, so
    /// <see cref="IntPtr.Zero"/> means "nobody else had it" just as readily as "capturing is impossible", and it is also what a
    /// window already holding capture gets back. Judging the call by that value left <see cref="_hasMouseCapture"/> false after a
    /// successful capture, so the release on button-up found nothing to undo and the window stayed captured — which sends every later
    /// mouse message to it as client input with hit-testing skipped: caption buttons stop answering and dragging the frame does
    /// nothing, until activation quietly releases capture. So ask who holds capture afterwards.
    /// <para/>
    /// The browser takes capture on this same window while it tracks a drag, which is why the answer cannot come from our own bookkeeping.
    /// </remarks>
    private void SetMouseCapture()
    {
        if (_hasMouseCapture)
        {
            return;
        }

        _ = Native.SetCapture(Handle);
        _hasMouseCapture = Native.GetCapture().Value == Handle.Value;
    }

    /// <summary>
    /// Ends mouse capture once no button is held. Releases even when the flag says we never took it, because the browser may have
    /// taken capture on our window for its own drag and leaves that to us to undo.
    /// </summary>
    private void ReleaseMouseCapture()
    {
        if (!_hasMouseCapture && Native.GetCapture().Value != Handle.Value)
        {
            return;
        }

        _hasMouseCapture = false;
        _ = Native.ReleaseCapture();
    }

    /// <summary>True while any mouse button is still down, read from the async key state.</summary>
    private bool HasButtonsPressed()
    {
        foreach (
            var virtualKey in new[]
            {
                VIRTUAL_KEY.VK_LBUTTON,
                VIRTUAL_KEY.VK_RBUTTON,
                VIRTUAL_KEY.VK_MBUTTON,
                VIRTUAL_KEY.VK_XBUTTON1,
                VIRTUAL_KEY.VK_XBUTTON2,
            }
        )
        {
            if ((Native.GetAsyncKeyState((int)virtualKey) & unchecked((short)0x8000)) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private void HandleMouseMove(WPARAM wParam, LPARAM lParam)
    {
        if (!_isMouseTracking)
        {
            var tracking = new TRACKMOUSEEVENT
            {
                cbSize = (uint)System.Runtime.CompilerServices.Unsafe.SizeOf<TRACKMOUSEEVENT>(),
                dwFlags = TRACKMOUSEEVENT_FLAGS.TME_LEAVE,
                hwndTrack = Handle,
            };

            _isMouseTracking = Native.TrackMouseEvent(ref tracking);
        }

        // While captured, moves outside the window still arrive; they are client-relative and negative, which is exactly
        // what the browser expects for a drag that continued past the edge.
        OnMouseMove(MessageParameters.KeyStates(wParam), MessageParameters.ToPoint(lParam));
    }

    private LRESULT OnSetCursor(WPARAM wParam, LPARAM lParam)
    {
        // The low word of lParam is the hit-test area, the next word the mouse message that caused this.
        var hitTest = (short)(lParam.Value & 0xFFFF);
        if (hitTest == HitTestResult.HTCLIENT && _webViewCursor.Value != 0)
        {
            _ = Native.SetCursor(_webViewCursor);
            return 1; // handled: keep the WebView's cursor instead of the class cursor
        }

        // Over the resize band, set the stock size cursor ourselves. DefWindowProc does not map our synthesized
        // non-client hit codes to one (verified live: hovering HTRIGHT kept the arrow), which is exactly why Microsoft's
        // custom-frame sample and Chrome's message handler do this by hand.
        var resizeCursor = ResizeCursorFor(hitTest);
        if (resizeCursor != 0)
        {
            _ = Native.SetCursor(new HCURSOR(resizeCursor));
            return 1;
        }

        // Forward wParam unchanged: it is the window under the cursor, and DefWindowProc needs a real HWND to do its
        // half — resetting the pointer to the class arrow over the caption and buttons. Handing it anything else (a
        // cursor handle, zero) makes it silently set nothing, which left a stale size cursor across the whole title bar
        // once the mouse had touched the resize band.
        return Native.DefWindowProcW(Handle, MessageDecoder.WM_SETCURSOR, wParam, lParam);
    }

    /// <summary>The stock resize cursor for a hit-test code, or zero when the code is not a resize edge/corner.</summary>
    private static nint ResizeCursorFor(short hitTest) =>
        hitTest switch
        {
            HitTestResult.HTLEFT or HitTestResult.HTRIGHT => LoadStockCursor(IdcSizeWe),
            HitTestResult.HTTOP or HitTestResult.HTBOTTOM => LoadStockCursor(IdcSizeNs),
            HitTestResult.HTTOPLEFT or HitTestResult.HTBOTTOMRIGHT => LoadStockCursor(IdcSizeNwse),
            HitTestResult.HTTOPRIGHT or HitTestResult.HTBOTTOMLEFT => LoadStockCursor(IdcSizeNesw),
            _ => 0,
        };

    // MAKEINTRESOURCE cursor ids (Winuser.h). Loading by id returns the shared system cursor instance.
    private const uint IdcSizeNwse = 32642;

    private const uint IdcSizeNesw = 32643;

    private const uint IdcSizeWe = 32644;

    private const uint IdcSizeNs = 32645;

    // A null instance handle means "system cursor", and the id travels in a pointer-sized argument (MAKEINTRESOURCE), which is
    // what DirectN's PWSTR stands for here.
    private static nint LoadStockCursor(uint id) =>
        Native.LoadCursorW(default, new PWSTR((nint)id));
}
