namespace Win32BlazorWebViewAot;

/// <summary>
/// Message routing: DispatchMessage, the process-wide unhandled-failure event, and the protected On* hooks subclasses override. Add new message hooks here.
/// </summary>
public partial class Win32Window
{
	/// <summary>
	/// Raised when a message handler throws — an override of one of the <c>On*</c> methods, or a composition callback
	/// reached from one. The message that failed has already been answered with <c>DefWindowProcW</c>, so the window stays
	/// alive and keeps receiving input; what a subscriber decides is whether the exception is also promoted to the
	/// runtime's unhandled-exception path. Set <see cref="Win32UnhandledExceptionEventArgs.Handled"/> to say it has been
	/// dealt with; otherwise — and when there is no subscriber at all — it is promoted, because a failure that only
	/// disappears is worse than one a debugger or host crash handler can see.
	/// </summary>
	/// <remarks>
	/// Handlers run on the window's UI thread, so this event does too. It is process-wide rather than per instance: the
	/// point is to catch failures from windows an application never got a reference to, including its own subclasses that
	/// failed while being created.
	/// </remarks>
	public static event EventHandler<Win32UnhandledExceptionEventArgs>? UnhandledMessageException;

	/// <summary>
	/// Reports an exception that escaped a message handler. The window procedure calls it instead of letting the throw
	/// unwind: the frames above a window procedure belong to native <c>user32</c>, and with
	/// <c>DisableRuntimeMarshalling</c> there is no marshaler to catch anything either, so an escaping handler fails the
	/// process and nothing in <see cref="Run"/> can observe it.
	/// </summary>
	internal static void ReportHandlerFailure(Exception exception)
	{
		var args = new Win32UnhandledExceptionEventArgs(exception);
		try
		{
			UnhandledMessageException?.Invoke(null, args);
		}
		catch (Exception handlerException)
		{
			// A failing subscriber must not replace the original failure, and must not escape either — it is being called
			// from inside the same window procedure that is trying not to crash.
			Win32MessageQueue.RethrowAsUnhandled(new AggregateException(exception, handlerException));
			return;
		}

		if (!args.Handled)
		{
			Win32MessageQueue.RethrowAsUnhandled(exception);
		}
	}

	/// <summary>
	/// Where a context menu was invoked. A keyboard invocation — Shift+F10 or the Menu key — sends
	/// <c>WM_CONTEXTMENU</c> with <c>lParam == -1</c>, which is not a coordinate: decoded as one it is (-1,-1), a screen corner
	/// outside every window, so the hit test below it never sees the page and the system menu pops in the top-left of the screen.
	/// Win32 says to place such a menu at the cursor, which is what an app's focused content sits under.
	/// </summary>
	private unsafe POINT ContextMenuPoint(LPARAM lParam)
	{
		if ((long)lParam.Value == -1)
		{
			if (Native.GetCursorPos(out POINT cursor))
			{
				return cursor;
			}
		}

		return MessageParameters.ToScreenPoint(lParam);
	}

	/// <summary>
	/// Routes one message. Kept as a single switch so the handled set is auditable against.
	/// </summary>
	internal unsafe LRESULT DispatchMessage(uint message, WPARAM wParam, LPARAM lParam)
	{
		// A registered id exists only at run time, so neither private message can be a case label; both are matched here.
		if (PrivateMessages.IsMine(message))
		{
			return HandlePrivateMessage(message, lParam);
		}

		switch (message)
		{
			case MessageDecoder.WM_CREATE:
				OnCreate();

				// The caption icon is not inherited from the exe by Windows — install it now unless an Icon was already set.
				if (_icon is null)
				{
					ApplyIcon();
				}

				// Windows auto-adds WS_BORDER|WS_DLGFRAME (caption bits) to windows carrying WS_SYSMENU with min/max boxes.
				// Our WM_NCCALCSIZE already says "client == window", but DWM keeps drawing the caption it assumed at creation
				// until a frame change forces a non-client recalculation — observed as a title bar that shows at startup and
				// only vanishes after minimize/restore — the same SetWindowPos(SWP_FRAMECHANGED) Microsoft's custom-frame samples use.
				WindowStyles.ApplyFrameChange(Handle);
				return 0;

			case MessageDecoder.WM_SIZE:
				OnResized(MessageParameters.IsMinimizeSize(wParam), MessageParameters.IsMaximizeSize(wParam), new SIZE(MessageParameters.ShortLow(lParam.Value), MessageParameters.ShortHigh(lParam.Value)));
				return 0;

			case MessageDecoder.WM_MOVE:
				OnMoved();
				return 0;

			case MessageDecoder.WM_DPICHANGED:
				HandleDpiChanged(wParam, lParam);
				return 0;

			case MessageDecoder.WM_NCCALCSIZE:
				return OnNonClientCalcSize(wParam, lParam);

			case MessageDecoder.WM_GETMINMAXINFO:
				OnGetMinMaxInfo(ref Unsafe.AsRef<MINMAXINFO>((void*)lParam.Value));
				return 0;

			case MessageDecoder.WM_NCHITTEST:
				return (LRESULT)OnNonClientHitTest(MessageParameters.ToScreenPoint(lParam));

			case MessageDecoder.WM_SETFOCUS:
				OnFocusChanged(setOrKill: true);
				return 0;

			case MessageDecoder.WM_KILLFOCUS:
				OnFocusChanged(setOrKill: false);
				return 0;

			case MessageDecoder.WM_ACTIVATE:
				// Negative margins tell DWM the whole frame is client area (the standard custom-frame recipe).
				// Without it a caption remnant can be drawn over our composed content —
				// which is exactly what must NOT happen when a native caption is wanted: there DWM owns the non-client area.
				if (Chrome == WindowChrome.Borderless)
				{
					ExtendDwmFrameIntoClientArea();
				}
				OnActivated((uint)(wParam.Value & 0xFFFF) != 0);
				return 0;

			case MessageDecoder.WM_SETCURSOR:
				return OnSetCursor(wParam, lParam);

			case MessageDecoder.WM_MOUSEMOVE:
				HandleMouseMove(wParam, lParam);
				return 0;

			case MessageDecoder.WM_MOUSELEAVE:
				_isMouseTracking = false;
				OnMouseLeave();
				return 0;

			// Touch and pen arrive as pointer messages. They are forwarded in addition to the mouse messages Windows
			// synthesizes, because the page needs real touch semantics (pinch, hover-free taps) to behave correctly.
			// When nothing took the contact — no browser yet, or a runtime that cannot accept pointers — the message must
			// still reach DefWindowProcW: that is what promotes it to the legacy mouse messages. Answering it with 0 here
			// would leave touch and pen doing nothing at all.
			case MessageDecoder.WM_POINTERDOWN:
			case MessageDecoder.WM_POINTERUPDATE:
			case MessageDecoder.WM_POINTERUP:
			case MessageDecoder.WM_POINTERENTER:
			case MessageDecoder.WM_POINTERLEAVE:
				return OnPointer(message, MessageParameters.PointerId(wParam))
					? 0
					: Native.DefWindowProcW(Handle, message, wParam, lParam);

			case MessageDecoder.WM_CAPTURECHANGED:
				// Capture was taken from us (a system drag, an Alt+Tab, a modal). The browser must stop tracking the button.
				if (_hasMouseCapture)
				{
					_hasMouseCapture = false;
					_composition?.SendMouseLeave();
				}

				return 0;

			case MessageDecoder.WM_NCRBUTTONUP:
			case MessageDecoder.WM_CONTEXTMENU:
				OnContextMenu(ContextMenuPoint(lParam));
				return 0;

			case MessageDecoder.WM_MOUSEWHEEL:
			case MessageDecoder.WM_MOUSEHWHEEL:
				_composition?.SendMouseWheel(
					message == MessageDecoder.WM_MOUSEHWHEEL,
					MessageParameters.WheelDelta(wParam),
					MessageParameters.KeyStates(wParam),
					ScreenToClient(MessageParameters.ToScreenPoint(lParam)));
				return 0;

			case MessageDecoder.WM_LBUTTONDOWN:
			case MessageDecoder.WM_LBUTTONUP:
			case MessageDecoder.WM_LBUTTONDBLCLK:
			case MessageDecoder.WM_RBUTTONDOWN:
			case MessageDecoder.WM_RBUTTONUP:
			case MessageDecoder.WM_RBUTTONDBLCLK:
			case MessageDecoder.WM_MBUTTONDOWN:
			case MessageDecoder.WM_MBUTTONUP:
			case MessageDecoder.WM_MBUTTONDBLCLK:
			case MessageDecoder.WM_XBUTTONDOWN:
			case MessageDecoder.WM_XBUTTONUP:
				// Capture keeps the drag alive when the pointer leaves the window mid-drag; without it the browser loses
				// the button and a text selection stops at the edge.
				if (MessageParameters.IsButtonDown(message))
				{
					SetMouseCapture();
				}

				// lParam of a client-area button message is ALREADY in client coordinates — unlike the wheel, which
				// arrives in screen coordinates. SendMouseInput wants client coordinates too (the official WebView2
				// sample converts the wheel point with ScreenToClient before sending), so forwarding must not convert.
				_composition?.SendMouseButton(
					message,
					MessageParameters.KeyStates(wParam),
					MessageParameters.ToPoint(lParam));

				if (MessageParameters.IsButtonUp(message) && !HasButtonsPressed())
				{
					ReleaseMouseCapture();
				}

				return 0;

			case MessageDecoder.WM_CLOSE:
				HandleClose();
				return 0;

			case MessageDecoder.WM_DESTROY:
				WindowProcedure.Remove(Handle);
				OnDestroyed();

				// The HWND is gone whoever destroyed it, so the managed wrapper is dead too. Running Dispose here (it is
				// idempotent, and skips DestroyWindow because IsWindow is now false) makes owners that wait on IsDisposed —
				// the deferred-close pattern in particular, where WM_CLOSE only starts an async teardown — observe the
				// teardown without having to call Dispose themselves.
				Dispose();

				// Quit only when this was the last live window of the thread. Dispose above already took it out of the count, so an
				// empty set means nothing is left here to pump for; a second window still open keeps the application running.
				if (QuitOnDestroy && ThreadWindows.IsEmpty(_threadWindows))
				{
					Native.PostQuitMessage(0);
				}

				return 0;

			default:
				return Native.DefWindowProcW(Handle, message, wParam, lParam);
		}
	}

	/// <summary>
	/// Answers the two messages this library posts to its own windows. A post that did not come from this window is dropped
	/// here, because answering one would re-run construction work or destroy the window.
	/// </summary>
	private LRESULT HandlePrivateMessage(uint message, LPARAM lParam)
	{
		if (message == PrivateMessages.Constructed)
		{
			// Posted at the end of the constructor, so this is the first message that runs with every constructor for the object
			// finished. A window torn down before its first pump never gets here (Windows discards messages queued to a destroyed
			// HWND); the disposal check covers the paths where the wrapper died while the HWND outlived it.
			if (!_isDisposed && ShouldRaiseConstructed(_constructedRaised))
			{
				_constructedRaised = true;
				OnConstructed();
			}

			return 0;
		}

		// The other half of a Dispose that was called from a foreign thread: it arrives here, on the thread this window belongs
		// to, where destroying it actually works. A token that does not match names no window this one owns.
		if (DisposeTokenMatches(_disposeToken.Value, unchecked((uint)lParam.Value)))
		{
			DisposeCore();
		}

		return 0;
	}

	/// <summary>
	/// A number naming one window's dispose request. The registered id is public knowledge — any process can read it out of
	/// this executable — so the id alone says only that something was posted; the token in <c>lParam</c> names the window.
	/// </summary>
	/// <param name="Value">The value carried in <c>lParam</c>; never zero.</param>
	internal readonly record struct DisposeToken(uint Value);

	/// <summary>Draws a token for one window. Zero is left out, because that is what an unset <c>lParam</c> carries.</summary>
	internal static uint NewDisposeToken() => unchecked((uint)Random.Shared.Next(1, int.MaxValue));

	/// <summary>True when <paramref name="received"/> names the window expecting it. Zero never does.</summary>
	internal static bool DisposeTokenMatches(uint expected, uint received) => received != 0 && received == expected;

	/// <summary>True while the constructed message still has to raise <see cref="OnConstructed"/>.</summary>
	internal static bool ShouldRaiseConstructed(bool alreadyRaised) => !alreadyRaised;

	/// <summary>Converts a screen point to this window's client coordinates.</summary>
	protected POINT ScreenToClient(POINT screenPoint)
	{
		var point = screenPoint;
		_ = Native.ScreenToClient(Handle, ref point);
		return point;
	}

	/// <summary>Converts a client point to screen coordinates.</summary>
	protected POINT ClientToScreen(POINT clientPoint)
	{
		var point = clientPoint;
		_ = Native.ClientToScreen(Handle, ref point);
		return point;
	}

	/// <summary>
	/// Called from <c>WM_CREATE</c>, before the window is shown.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Windows sends <c>WM_CREATE</c> from inside <c>CreateWindowExW</c>, which means it arrives while the instance is still
	/// half-built: any field a derived constructor assigns — in its body, or by an object initializer — still holds its default
	/// here. Answer <see cref="OnGetMinMaxInfo"/> and <see cref="OnNonClientCalcSize"/> the same way: from state this class owns
	/// (styles, handle, monitor queries), or from your own field initializers — those run before <c>base()</c>, so they are the one
	/// kind of derived state an override here can rely on. Anything assigned in a constructor body belongs in
	/// <see cref="OnConstructed"/>.
	/// </para>
	/// </remarks>
	protected virtual void OnCreate()
	{
	}

	/// <summary>
	/// Called once, on the first message pump after the window finished constructing.
	/// </summary>
	/// <remarks>
	/// <para>
	/// This exists because <see cref="OnCreate"/> cannot see a derived class's state: <c>WM_CREATE</c> is sent inside
	/// <c>CreateWindowExW</c>, so the base constructor has not returned yet, let alone the derived one. The hook here is raised
	/// from a message posted at the end of the base constructor, and only the thread's own loop can retrieve a posted message —
	/// by then every constructor for the object has returned, so fields, properties and <c>this</c>-captured handlers are all
	/// in place. Use it for anything that needs the finished object: attaching a view, starting a timer, reading configuration
	/// off derived members.
	/// </para>
	/// <para>
	/// It is exactly once per window, and only if the thread pumps. A window created on a thread that never enters a message
	/// loop — or one destroyed before its first pump — does not raise it. Overriding code runs inside message dispatch, so an
	/// exception escapes as though Windows had thrown it; a hook that can fail should catch and log.
	/// </para>
	/// </remarks>
	protected virtual void OnConstructed()
	{
	}

	/// <summary>
	/// Called from <c>WM_SIZE</c>. The default keeps the composition visual stretched across the client area.
	/// </summary>
	/// <param name="isMinimized">The window was minimized; rendering can be throttled.</param>
	/// <param name="isMaximized">The window is now maximized.</param>
	/// <param name="clientSize">New client size in physical pixels.</param>
	protected virtual void OnResized(bool isMinimized, bool isMaximized, SIZE clientSize)
	{
		// Only the window's half of the decision: the host also weighs what the application asked for, so this never
		// re-shows a view the app hid.
		_composition?.SetWindowVisible(!isMinimized);

		if (isMinimized)
		{
			return;
		}

		_composition?.Resize(ClientRect);
	}

	/// <summary>
	/// Called from <c>WM_MOVE</c>. The default tells the browser its parent moved, which is what keeps anchored popups
	/// (select dropdowns, date pickers) glued to the page while the window travels between monitors.
	/// </summary>
	protected virtual void OnMoved() => _composition?.NotifyParentWindowPositionChanged();

	/// <summary>Called from <c>WM_SETFOCUS</c> and <c>WM_KILLFOCUS</c>.</summary>
	protected virtual void OnFocusChanged(bool setOrKill)
	{
		if (setOrKill)
		{
			_composition?.MoveFocus();
		}
	}

	/// <summary>Called from <c>WM_ACTIVATE</c>.</summary>
	protected virtual void OnActivated(bool isActive)
	{
	}

	/// <summary>Called from <c>WM_CLOSE</c>.</summary>
	/// <returns>
	/// <see langword="true"/> when destruction is deferred — the owner must then call <see cref="DestroyWindow"/>
	/// itself once asynchronous teardown completes. <see langword="false"/> destroys the window immediately.
	/// </returns>
	protected virtual bool OnCloseRequested() => false;

	/// <summary>Called from <c>WM_DESTROY</c>, after the window left the routing table.</summary>
	protected virtual void OnDestroyed()
	{
	}

	/// <summary>Destroys the HWND. Used by owners that deferred destruction from <see cref="OnCloseRequested"/>.</summary>
	protected void DestroyWindow() => _ = Native.DestroyWindow(Handle);

	private void HandleClose()
	{
		if (_closeRequested)
		{
			// A second WM_CLOSE while teardown runs is ignored: the first one owns the shutdown.
			return;
		}

		_closeRequested = true;
		if (!OnCloseRequested())
		{
			DestroyWindow();
		}
	}
}
