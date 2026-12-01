
// A thread-affine work queue for a Win32 UI thread: posted work is drained by a message-only window, and one queue serves
// every window on that thread. One window class per process — like WindowProcedure — because managed thread IDs are
// recycled and a class named after one would collide with a dead queue's registration.
// Why one per thread and how shutdown behaves: "Threading" in docs/DESIGN.md.

namespace Win32BlazorWebViewAot
{
	/// <summary>
	/// Schedules work onto a Win32 UI thread using <c>PostMessage</c>/<c>WM_APP</c>.
	/// </summary>
	public sealed class Win32MessageQueue : IDisposable
	{
		private const uint QueueMessage = ExtraWindowMessages.WM_APP;

		[ThreadStatic]
		private static Win32MessageQueue? t_current;

		// One class for the whole process, routed by HWND: a name derived from Environment.CurrentManagedThreadId would
		// collide once the CLR recycles an ID — RegisterClassW fails against the old registration and CreateWindowExW then
		// binds the NEW window to the OLD queue's procedure, so posted work drains into a dead queue's list.
		private const string ClassName = "Win32BlazorWebViewAot.Queue";

		private static readonly Lock s_gate = new();
		private static readonly Dictionary<nint, Win32MessageQueue> s_instances = new();

		private static ushort s_classAtom;

		private readonly ConcurrentQueue<WorkItem> _work = new();
		private nint _handle;
		private volatile bool _complete;

		// Queue thread only: true while a drain is running, so an entry caused by a sent message arriving during the input
		// pass below does not start a second drain inside the first.
		private bool _draining;

		/// <summary>Creates and starts a queue for the current thread.</summary>
		/// <exception cref="InvalidOperationException">The current thread is not STA, or already owns a queue.</exception>
		public Win32MessageQueue()
		{
			if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
			{
				throw new InvalidOperationException("A message queue must be created on an STA thread.");
			}

			if (t_current is not null)
			{
				throw new InvalidOperationException("This thread already owns a Win32MessageQueue. Reuse it with GetOrCreateForCurrentThread().");
			}

			EnsureClassRegistered();

			var instance = (nint)Native.GetModuleHandleW(default);
			var className = NativeText.From(ClassName);
			var windowName = NativeText.From("Win32BlazorWebViewAot queue");
			try
			{
				// A message-only window: no parent, no styles, just a target for PostMessage that never reaches the screen.
				_handle = Native.CreateWindowExW(
					0,
					className.Value,
					windowName.Value,
					0,
					0,
					0,
					0,
					0,
					HWND.MESSAGE,
					default,
					(HINSTANCE)instance,
					IntPtr.Zero).Value;
			}
			finally
			{
				className.Dispose();
				windowName.Dispose();
			}

			if (_handle == 0)
			{
				throw new InvalidOperationException($"Cannot create the message-only window: Win32 error {Marshal.GetLastWin32Error()}.");
			}

			// Map before anything can be posted; messages that arrive during CreateWindowExW itself (WM_NCCREATE, WM_CREATE)
			// fall through to DefWindowProcW in WndProc, which is correct: the queue message never arrives that early.
			lock (s_gate)
			{
				s_instances[_handle] = this;
			}

			SynchronizationContext = new Win32SynchronizationContext(this);
			t_current = this;
		}

		/// <summary>Registers the shared queue window class once per process.</summary>
		/// <exception cref="InvalidOperationException">The class could not be registered.</exception>
		private static unsafe void EnsureClassRegistered()
		{
			lock (s_gate)
			{
				if (s_classAtom != 0)
				{
					return;
				}

				var className = NativeText.From(ClassName);
				var windowClass = new WNDCLASSW
				{
					style = 0,
					// A static unmanaged entry point, not a delegate: nothing managed has to stay alive for the pointer to stay
					// valid, which is what makes one class for every queue safe across queue lifetimes.
					lpfnWndProc = (nint)(delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT>)&WndProc,
					hInstance = (HINSTANCE)(nint)Native.GetModuleHandleW(default),
					lpszClassName = className.Value,
				};

				var atom = Native.RegisterClassW(in windowClass);

				// Registration copies the class name, so the buffer is ours to release immediately.
				className.Dispose();
				if (atom == 0)
				{
					var error = Marshal.GetLastWin32Error();

					// 1410 = ERROR_CLASS_ALREADY_EXISTS: another component in the process registered the same name.
					if (error != 1410)
					{
						throw new InvalidOperationException($"RegisterClassW failed with Win32 error {error}.");
					}
				}

				s_classAtom = atom;
			}
		}

		/// <summary>The queue owned by the current thread, creating one when the thread has none.</summary>
		public static Win32MessageQueue GetOrCreateForCurrentThread() => t_current ?? new Win32MessageQueue();

		/// <summary>The queue of the current thread, or <see langword="null"/>.</summary>
		public static Win32MessageQueue? Current => t_current;

		/// <summary>The synchronization context that resumes async work on this queue's thread.</summary>
		public Win32SynchronizationContext SynchronizationContext { get; }

		/// <summary>The thread this queue drains work on.</summary>
		public int ThreadId { get; } = Environment.CurrentManagedThreadId;

		/// <summary>Raised when a queued callback throws and nothing else observed it.</summary>
		public event EventHandler<Win32UnhandledExceptionEventArgs>? UnhandledException;

		/// <summary><see langword="true"/> once the queue stopped accepting work.</summary>
		public bool IsComplete => _complete;

		/// <summary><see langword="true"/> when the calling thread is the queue's thread.</summary>
		public bool CheckAccess() => ThreadId == Environment.CurrentManagedThreadId;

		/// <summary>
		/// Queues work without waiting.
		/// </summary>
		/// <returns><see langword="false"/> when the queue is closed and the work will never run.</returns>
		public bool TryPost(Action callback)
		{
			ArgumentNullException.ThrowIfNull(callback);

			if (_complete)
			{
				return false;
			}

			// Capture so the caller's ExecutionContext (culture, Activity, logical call context) survives the hop. The item
			// carries a veto flag because a refused post cannot remove it again: ConcurrentQueue has no arbitrary removal.
			var context = ExecutionContext.Capture();
			var item = new WorkItem(() => Execute(callback, context));
			_work.Enqueue(item);

			if (!_complete && !Native.PostMessageW(new HWND { Value = _handle }, QueueMessage, default, default))
			{
				// Windows refused the message (the receiving thread's post quota is finite) or the window is gone. Cancel the
				// item so no later drain runs work whose caller was just told it would never run; a drain already past this
				// entry cannot be recalled, which is as far as any queue can promise.
				item.Cancelled = true;
				return false;
			}

			return true;
		}

		/// <summary>Queues work and returns a task that completes when it ran (or faults when it throws).</summary>
		public Task InvokeAsync(Action callback) => Schedule(callback).Task;

		/// <inheritdoc cref="InvokeAsync(Action)"/>
		public Task<TResult> InvokeAsync<TResult>(Func<TResult> callback)
		{
			ArgumentNullException.ThrowIfNull(callback);

			var source = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
			if (!TryPost(() =>
			{
				try
				{
					source.TrySetResult(callback());
				}
				catch (Exception exception)
				{
					source.TrySetException(exception);
				}
			}))
			{
				source.TrySetException(new Win32DispatcherException("The UI thread is no longer processing work."));
			}

			return source.Task;
		}

		/// <summary>
		/// Stops accepting work. Work already queued still drains, so pending component continuations finish.
		/// </summary>
		/// <summary>
		/// Stops accepting work: later posts fault with <see cref="Win32DispatcherException"/>, and anything already queued stays
		/// queued. <see cref="Win32Window.Run"/> calls this through <see cref="Dispose"/> when the pump ends; a host that pumps its
		/// own messages calls it when its shutdown starts.
		/// </summary>
		public void Complete() => _complete = true;

		/// <inheritdoc />
		public void Dispose()
		{
			lock (s_gate)
			{
				if (_handle != 0)
				{
					_ = s_instances.Remove(_handle);
				}
			}

			Complete();

			if (_handle != 0)
			{
				Native.DestroyWindow(new HWND { Value = _handle });
				_handle = 0;
			}

			if (ReferenceEquals(t_current, this))
			{
				t_current = null;
			}
		}

		private TaskCompletionSource<object?> Schedule(Action callback)
		{
			var source = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);

			if (!TryPost(() =>
			{
				try
				{
					callback();
					source.TrySetResult(null);
				}
				catch (Exception exception)
				{
					source.TrySetException(exception);
				}
			}))
			{
				source.TrySetException(new Win32DispatcherException("The UI thread is no longer processing work."));
			}

			return source;
		}

		private void Execute(Action callback, ExecutionContext? context)
		{
			if (context is null)
			{
				callback();
				return;
			}

			ExecutionContext.Run(context, static state => ((Action)state!)(), callback);
		}

		// Stdcall because Windows is the caller and user32 says so: Winapi on x86 means stdcall, and this library ships win-x86.
		[UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
		private static LRESULT WndProc(HWND hwnd, uint message, WPARAM wParam, LPARAM lParam)
		{
			Win32MessageQueue? queue;
			lock (s_gate)
			{
				_ = s_instances.TryGetValue(hwnd.Value, out queue);
			}

			// Messages before the handle is mapped or after it is dropped must still be answered: a window procedure that
			// skips DefWindowProcW for them leaks default handling.
			if (queue is null || message != QueueMessage)
			{
				return Native.DefWindowProcW(hwnd, message, wParam, lParam);
			}

			// A reentrant entry — a message reaching this procedure while a drain is already running on the thread, which the
			// input pass below makes possible — must not start a second drain: that would run callbacks twice over. It asks
			// for another turn instead of being answered and forgotten, so work whose wake-up arrived here still runs.
			if (queue._draining)
			{
				_ = Native.PostMessageW(hwnd, QueueMessage, default, default);
				return 0;
			}

			queue._draining = true;
			try
			{
				// Drain only what was ready on entry, so a component that re-posts itself waits for the next message instead
				// of extending this one forever. That bound alone is not enough to keep input alive: Windows serves posted
				// messages ahead of input ones, so a queue whose own wake-ups never stop arriving holds cursor and keyboard
				// events behind them for as long as it runs. Handing the queued input its turn between items is what makes
				// the promise real.
				var budget = queue._work.Count;
				while (budget-- > 0 && queue._work.TryDequeue(out var item))
				{
					if (item.Cancelled)
					{
						continue; // Its post was refused and its caller already saw the failure.
					}

					try
					{
						item.Invoke();
					}
					catch (Exception exception)
					{
						queue.Report(exception);
					}

					DispatchPendingInput();
				}
			}
			catch (Exception exception)
			{
				// Reporting is not infallible: Report calls subscribers, and a subscriber that fails is called from inside this
				// window procedure. Its frames above are native user32 ones, so the throw would fail the process; it goes to the
				// same boundary an application's own handler failure gets.
				Win32Window.ReportHandlerFailure(exception);
			}
			finally
			{
				queue._draining = false;
			}

			return 0;
		}

		// WM_KEYFIRST .. WM_MOUSELAST: the queued input range — key down/up and char, mouse move, buttons and wheel.
		private const uint WmKeyFirst = 0x0100;
		private const uint WmMouseLast = 0x0209;

		/// <summary>
		/// Dispatches the input messages already queued for this thread. Called between work items, because a posted message —
		/// including this queue's own wake-up — outranks input in the Windows queue: without this pass a component that keeps
		/// reposting itself would hold cursor and keyboard events waiting until it stopped.
		/// </summary>
		private static void DispatchPendingInput()
		{
			// Look before taking, and stop at anything that is not input. A pending WM_QUIT is handed back even by a filtered
			// PeekMessageW — user32 answers the request to quit ahead of any range — so removing messages here can swallow it,
			// and a quit that is removed is gone for good: Win32Window.Run would then pump forever waiting for the message that
			// was supposed to end it, which is what happened to an app that closed or disposed its window from posted work.
			// Removing by exact id below keeps this pass inside the input range whatever else is queued.
			while (Native.PeekMessageW(out var message, HWND.Null, WmKeyFirst, WmMouseLast, PEEK_MESSAGE_REMOVE_TYPE.PM_NOREMOVE).Value != 0)
			{
				if (message.message < WmKeyFirst || message.message > WmMouseLast)
				{
					return; // The pump above owns this one.
				}

				if (Native.PeekMessageW(out _, HWND.Null, message.message, message.message, PEEK_MESSAGE_REMOVE_TYPE.PM_REMOVE).Value == 0)
				{
					return; // Nothing was taken, so dispatching what was only peeked would repeat it or spin here.
				}

				_ = Native.TranslateMessage(in message);
				_ = Native.DispatchMessageW(in message);
			}
		}

		/// <summary>One unit of posted work, with a flag that can still veto it after its post was refused.</summary>
		private sealed class WorkItem(Action invoke)
		{
			public volatile bool Cancelled;

			public void Invoke() => invoke();
		}

		private void Report(Exception exception)
		{
			var args = new Win32UnhandledExceptionEventArgs(exception);
			UnhandledException?.Invoke(this, args);

			if (!args.Handled)
			{
				RethrowAsUnhandled(exception);
			}
		}

		/// <summary>
		/// Promotes an exception to the runtime's unhandled-exception path (so a debugger or the host's crash handler sees
		/// it) instead of letting it disappear with the message loop.
		/// </summary>
		public static void RethrowAsUnhandled(Exception exception) =>
			Task.Factory.StartNew(static state => ExceptionDispatchInfo.Capture((Exception)state!).Throw(),
				exception, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
	}

	/// <summary>Carries an exception raised by queued work and lets a handler mark it handled.</summary>
	public sealed class Win32UnhandledExceptionEventArgs(Exception exception) : EventArgs
	{
		/// <summary>The exception thrown by the callback.</summary>
		public Exception Exception { get; } = exception ?? throw new ArgumentNullException(nameof(exception));

		/// <summary>Set it to keep the exception from being promoted to an unhandled exception.</summary>
		public bool Handled { get; set; }
	}
}
