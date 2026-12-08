// A thread-affine work queue for a Win32 UI thread: posted work is drained by a message-only window, and one queue serves
// every window on that thread. One window class per process — like WindowProcedure — because managed thread IDs are
// recycled and a class named after one would collide with a dead queue's registration.

namespace Win32BlazorWebViewAot;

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

    private static bool s_classRegistered;

    // This queue class's window procedure, as the value Windows keeps in the class record.
    private static unsafe nint ProcedurePointer =>
        (nint)(delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT>)&WndProc;

    // The two ways work never reaches a caller: the queue stopped accepting it, or it was disposed with the item still queued.
    private const string ClosedMessage = "The UI thread is no longer processing work.";
    private const string AbandonedMessage = "The message queue was disposed before this work ran.";

    private readonly ConcurrentQueue<WorkItem> _work = new();
    private nint _handle;
    private volatile bool _complete;

    // Set when teardown starts, before the queue is closed: an unclaimed failure at that point must not end the process.
    private volatile bool _shutdownAnnounced;

    // Queue thread only: true while a drain is running, so an entry caused by a sent message arriving during the input
    // pass below does not start a second drain inside the first.
    private bool _draining;

    // 1 while a wake-up message is queued and not yet taken, so later items share it. A thread's post quota is finite, and one
    // WM_APP per item spends that quota on signaling rather than on capacity.
    private int _wakePending;

    /// <summary>Creates and starts a queue for the current thread.</summary>
    /// <exception cref="InvalidOperationException">The current thread is not STA, or already owns a queue.</exception>
    public Win32MessageQueue()
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            throw new InvalidOperationException(
                "A message queue must be created on an STA thread."
            );
        }

        if (t_current is not null)
        {
            throw new InvalidOperationException(
                "This thread already owns a Win32MessageQueue. Reuse it with GetOrCreateForCurrentThread()."
            );
        }

        EnsureClassRegistered();

        var instance = (nint)Native.GetModuleHandleW(default);
        var className = NativeText.From(ClassName);
        var windowName = NativeText.From("Win32BlazorWebViewAot queue");
        try
        {
            // A message-only window: no parent, no styles, just a target for PostMessage that never reaches the screen.
            _handle = Native
                .CreateWindowExW(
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
                    IntPtr.Zero
                )
                .Value;
        }
        finally
        {
            className.Dispose();
            windowName.Dispose();
        }

        if (_handle == 0)
        {
            throw new InvalidOperationException(
                $"Cannot create the message-only window: Win32 error {Marshal.GetLastWin32Error()}."
            );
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
            if (s_classRegistered)
            {
                return;
            }

            var className = NativeText.From(ClassName);
            var windowClass = new WNDCLASSW
            {
                style = 0,
                // A static unmanaged entry point, not a delegate: nothing managed has to stay alive for the pointer to stay
                // valid, which is what makes one class for every queue safe across queue lifetimes.
                lpfnWndProc = (nint)
                    (delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT>)&WndProc,
                hInstance = (HINSTANCE)(nint)Native.GetModuleHandleW(default),
                lpszClassName = className.Value,
            };

            var atom = Native.RegisterClassW(in windowClass);

            // Registration copies the class name, so the buffer is ours to release immediately.
            className.Dispose();
            if (atom == 0)
            {
                var error = Marshal.GetLastWin32Error();

                // 1410 = ERROR_CLASS_ALREADY_EXISTS is not an answer on its own: a message-only window bound to another component's
                // procedure would have its wake-ups read by that component. The existing class counts only when its procedure is this one.
                if (
                    error != WindowProcedure.ErrorClassAlreadyExists
                    || !WindowProcedure.ClassUsesProcedure(ClassName, ProcedurePointer)
                )
                {
                    throw new InvalidOperationException(
                        error == WindowProcedure.ErrorClassAlreadyExists
                            ? $"The message queue class name '{ClassName}' belongs to another component's window procedure."
                            : $"RegisterClassW failed with Win32 error {error}."
                    );
                }
            }

            s_classRegistered = true;
        }
    }

    /// <summary>The queue owned by the current thread, creating one when the thread has none.</summary>
    public static Win32MessageQueue GetOrCreateForCurrentThread() =>
        t_current ?? new Win32MessageQueue();

    /// <summary>The queue of the current thread, or <see langword="null"/>.</summary>
    public static Win32MessageQueue? Current => t_current;

    /// <summary>The synchronization context that resumes async work on this queue's thread.</summary>
    public Win32SynchronizationContext SynchronizationContext { get; }

    /// <summary>The thread this queue drains work on.</summary>
    public int ThreadId { get; } = Environment.CurrentManagedThreadId;

    /// <summary>Raised when a queued callback throws and nothing else observed it.</summary>
    public event EventHandler<Win32UnhandledExceptionEventArgs>? UnhandledException;

    // The behavior applied when UnhandledExceptionPolicy holds a value this build does not define.
    internal const Win32UnhandledExceptionBehavior DefaultUnhandledExceptionPolicy =
        Win32UnhandledExceptionBehavior.ExitProcess;

    /// <summary>
    /// What every queue in the process does with a failure no handler claimed. The default is the same whether the
    /// application was compiled just-in-time or with Native AOT, so one build fails the way its developer read about it.
    /// </summary>
    public static Win32UnhandledExceptionBehavior UnhandledExceptionPolicy { get; set; } =
        DefaultUnhandledExceptionPolicy;

    /// <summary><see langword="true"/> once the queue stopped accepting work.</summary>
    public bool IsComplete => _complete;

    /// <summary><see langword="true"/> when the calling thread is the queue's thread.</summary>
    public bool CheckAccess() => ThreadId == Environment.CurrentManagedThreadId;

    /// <summary>
    /// Queues work without waiting.
    /// </summary>
    /// <returns><see langword="false"/> when the queue is closed and the work will never run.</returns>
    public bool TryPost(Action callback) => TryPost(callback, abandoned: null);

    // abandoned: called with Win32DispatcherException when the queue is disposed while this item is still queued. A caller
    // waiting on a task passes one; without it that wait has no end.
    private bool TryPost(Action callback, Action<Exception>? abandoned)
    {
        ArgumentNullException.ThrowIfNull(callback);

        if (_complete)
        {
            return false;
        }

        // Capture so the caller's ExecutionContext (culture, Activity, logical call context) survives the hop. The item
        // carries a veto flag because a refused post cannot remove it again: ConcurrentQueue has no arbitrary removal.
        var context = ExecutionContext.Capture();
        var item = new WorkItem(() => Execute(callback, context), abandoned);
        _work.Enqueue(item);

        // Complete() can land between the test above and this enqueue, and the drain that follows it may already have run. An item left
        // behind there has no pump and no abandoner, so its caller waits on a task nothing will complete: settle it here instead. A drain
        // that took the item first makes this a no-op — both paths end in TrySetException.
        if (_complete)
        {
            item.Cancelled = true;
            item.Abandon(new Win32DispatcherException(AbandonedMessage));
            return false;
        }

        // Only the 0 -> 1 transition posts: a wake-up already queued covers this item too, because the drain clears the flag
        // before it counts items (see WndProc), so an item added after that count gets a wake-up of its own.
        if (
            Interlocked.Exchange(ref _wakePending, 1) == 0
            && !Native.PostMessageW(new HWND { Value = _handle }, QueueMessage, default, default)
        )
        {
            // PostMessageW returned false (the receiving thread's post quota is finite) or the window is gone. Clear the flag — no
            // wake-up exists, and leaving it set would fold every later item into a message that will never arrive. Cancel the item
            // so no later drain runs work whose caller has just received a failure; a drain already past this entry cannot be
            // recalled, which is the limit of what such a queue can guarantee.
            Interlocked.Exchange(ref _wakePending, 0);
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

        var source = new TaskCompletionSource<TResult>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        if (
            !TryPost(
                () =>
                {
                    try
                    {
                        source.TrySetResult(callback());
                    }
                    catch (Exception exception)
                    {
                        source.TrySetException(exception);
                    }
                },
                exception => source.TrySetException(exception)
            )
        )
        {
            source.TrySetException(new Win32DispatcherException(ClosedMessage));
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

    /// <summary>Marks that teardown has started, so an unclaimed failure stops being reported rather than ending the process.</summary>
    internal void AnnounceShutdown() => _shutdownAnnounced = true;

    /// <summary>Whether shutdown has begun: announced, or the queue no longer accepts work.</summary>
    internal bool IsTeardown => _shutdownAnnounced || _complete;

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

        // Queued work has no pump left to run it, and its caller is waiting on a task only this queue can complete. Items whose
        // post was refused are dropped instead: their caller already saw the refusal.
        while (_work.TryDequeue(out var item))
        {
            if (!item.Cancelled)
            {
                item.Abandon(new Win32DispatcherException(AbandonedMessage));
            }
        }

        if (ReferenceEquals(t_current, this))
        {
            t_current = null;
        }
    }

    private TaskCompletionSource<object?> Schedule(Action callback)
    {
        var source = new TaskCompletionSource<object?>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        if (
            !TryPost(
                () =>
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
                },
                exception => source.TrySetException(exception)
            )
        )
        {
            source.TrySetException(new Win32DispatcherException(ClosedMessage));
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
            // This wake-up is consumed now, so the next item queued posts a fresh one. Clearing before the count below is what
            // keeps a wake-up from being lost: an item counted here runs in this pass, and one added later posts its own wake-up.
            Interlocked.Exchange(ref queue._wakePending, 0);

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

    // The two spans of user input: WM_KEYFIRST (0x0100) .. WM_UNICHAR (0x0109), and WM_MOUSEMOVE (0x0200) .. WM_MOUSEHWHEEL
    // (0x020E). WM_MOUSELAST is 0x020A, so the wheel and both XBUTTON messages sit past the bound this pass used to stop at.
    private const uint WmKeyboardFirst = 0x0100;
    private const uint WmKeyboardLast = 0x0109;
    private const uint WmMouseFirst = 0x0200;
    private const uint WmMouseLast = 0x020E;

    /// <summary>
    /// Whether the drain may take a queued message. Only keyboard and mouse messages qualify: taking any other one runs its window
    /// procedure re-entrantly inside this queue's own window procedure, and a system command move loop, a menu loop or a dialog
    /// initialization started there blocks the drain for as long as it lasts — during which every wake-up posted meanwhile is only
    /// re-posted. The IME messages (0x010D..0x010F) stay queued for the pump, which offers them to the browser before translating.
    /// </summary>
    internal static bool IsDrainInputMessage(uint messageId) =>
        messageId is >= WmKeyboardFirst and <= WmKeyboardLast or >= WmMouseFirst and <= WmMouseLast;

    /// <summary>
    /// Dispatches the input messages already queued for this thread. Called between work items, because a posted message —
    /// including this queue's own wake-up — outranks input in the Windows queue: without this pass a component that keeps
    /// reposting itself would hold cursor and keyboard events waiting until it stopped.
    /// </summary>
    private static void DispatchPendingInput()
    {
        // Two passes rather than one filtered range over both spans: WM_TIMER (0x0113) lies between them, and stopping at it
        // would keep the mouse messages queued until the drain ends.
        DispatchInputRange(WmKeyboardFirst, WmKeyboardLast);
        DispatchInputRange(WmMouseFirst, WmMouseLast);
    }

    private static void DispatchInputRange(uint first, uint last)
    {
        // Peek first and stop at anything unexpected. A pending WM_QUIT is returned even by a filtered PeekMessageW — user32 returns
        // it ahead of any range — so removing messages here can swallow it, and a removed quit is gone for good: Win32Window.Run would
        // then pump forever for a message that will not come again, observed when a window was closed or disposed from posted work.
        // Removing by exact id below keeps this pass inside the input range whatever else is queued.
        while (
            Native
                .PeekMessageW(
                    out var message,
                    HWND.Null,
                    first,
                    last,
                    PEEK_MESSAGE_REMOVE_TYPE.PM_NOREMOVE
                )
                .Value != 0
        )
        {
            if (!IsDrainInputMessage(message.message))
            {
                return; // A WM_QUIT retrieved ahead of the range is left for the pump that ends Run.
            }

            if (
                Native
                    .PeekMessageW(
                        out _,
                        HWND.Null,
                        message.message,
                        message.message,
                        PEEK_MESSAGE_REMOVE_TYPE.PM_REMOVE
                    )
                    .Value == 0
            )
            {
                return; // Nothing was taken, so dispatching what was only peeked would repeat it or spin here.
            }

            // Same pre-translate step as the pump, so a keystroke taken here still reaches the browser it is aimed at.
            Win32Window.TranslateAndDispatch(message);
        }
    }

    /// <summary>
    /// One unit of posted work: a flag that can still veto it after its post was refused, and the way to tell its caller the queue
    /// was disposed before it ran.
    /// </summary>
    private sealed class WorkItem(Action invoke, Action<Exception>? abandon)
    {
        public volatile bool Cancelled;

        public void Invoke() => invoke();

        public void Abandon(Exception exception) => abandon?.Invoke(exception);
    }

    /// <summary>
    /// Reports work whose wake-up post failed while the pump was still running. A caller that discarded the result — an await
    /// continuation posted through <see cref="Win32SynchronizationContext"/> — has no task to carry the failure, so without a report
    /// the continuation never resumes.
    /// </summary>
    internal void ReportRefusedPost(Exception exception)
    {
        try
        {
            Report(exception);
        }
        catch (Exception handlerFailure)
        {
            // A subscriber that throws here was called from whatever thread posted, outside a window procedure, so its frames are managed.
            RethrowAsUnhandled(handlerFailure);
        }
    }

    private void Report(Exception exception)
    {
        var args = new Win32UnhandledExceptionEventArgs(exception);
        UnhandledException?.Invoke(this, args);

        if (args.Handled || IsTeardown)
        {
            // Promotion is a crash. Which upstream failures count as an expected race with shutdown is decided by matching
            // exception wording in Win32Dispatcher.TryExplainShutdownRace, so once that wording moves an unclaimed report
            // arrives here during teardown; ending the process then replaces a normal exit with a faulting one.
            return;
        }

        RethrowAsUnhandled(exception);
    }

    // 0x80131623 is the code Environment.FailFast reports, so exit-code tooling reads a managed abort either way.
    // FailFast itself is avoided: Windows shows a fastfail as a stack-overrun dialog that waits for a click.
    private const int UnhandledFailureExitCode = unchecked((int)0x80131623);

    // How long the exit thread lets the reporting window procedure return to its pump before ending the process.
    private static readonly TimeSpan TerminationGrace = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Ends the process for a failure no handler claimed, as <see cref="UnhandledExceptionPolicy"/> directs. Ending it
    /// never runs on the calling thread: this is reached from inside a window procedure, and an application's
    /// <see cref="AppDomain.ProcessExit"/> handlers run synchronously on whichever thread calls
    /// <see cref="Environment.Exit(int)"/>, so a handler that marshals to the UI thread would wait for a pump standing
    /// inside the exit call.
    /// </summary>
    public static void RethrowAsUnhandled(Exception exception)
    {
        _ = TryResolvePolicy(UnhandledExceptionPolicy, out var policy);

        switch (policy)
        {
            case Win32UnhandledExceptionBehavior.Ignore:
                return;

            case Win32UnhandledExceptionBehavior.ExitProcess:
                ExitOnBackgroundThread(exception);
                return;

            default:
                PromoteOnWorkerThread(exception);
                return;
        }
    }

    /// <summary>
    /// Maps a configured behavior to one this build acts on. Nothing depends on which runtime the assembly runs on, so
    /// an application that picks a behavior gets it under just-in-time compilation and under Native AOT alike.
    /// </summary>
    /// <returns><see langword="false"/> when <paramref name="configured"/> is not a defined member;
    /// <paramref name="resolved"/> then holds the default.</returns>
    internal static bool TryResolvePolicy(
        Win32UnhandledExceptionBehavior configured,
        out Win32UnhandledExceptionBehavior resolved
    )
    {
        if (Enum.IsDefined(configured))
        {
            resolved = configured;
            return true;
        }

        resolved = DefaultUnhandledExceptionPolicy;
        return false;
    }

    /// <summary>Raises the failure on a worker thread so the runtime's unhandled-exception path runs.</summary>
    private static void PromoteOnWorkerThread(Exception exception) =>
        // preferLocal: false keeps the throw out of this thread's local work queue, so no pump turn runs it back here.
        ThreadPool.UnsafeQueueUserWorkItem(
            static state => ExceptionDispatchInfo.Throw((Exception)state!),
            exception,
            preferLocal: false
        );

    /// <summary>Writes the failure where a console run would read it, then ends the process from another thread.</summary>
    private static void ExitOnBackgroundThread(Exception exception)
    {
        try
        {
            // Nothing else reports the failure here, so the exception text goes where the runtime would have written it.
            Console.Error.WriteLine(exception);
        }
        catch (IOException)
        {
            // A closed standard error must not keep a process alive that is already ending.
        }

        // A dedicated thread rather than a pool worker: an application this broken may have no worker free. The grace period
        // gives the window procedure that reported its turn to return, so exit handlers marshalling to the UI thread find
        // that pump running.
        new Thread(() =>
        {
            Thread.Sleep(TerminationGrace);
            Environment.Exit(UnhandledFailureExitCode);
        })
        {
            IsBackground = true,
            Name = "Win32BlazorWebViewAot unclaimed failure",
        }.Start();
    }
}

/// <summary>What a message queue does with a failure that no handler claimed.</summary>
public enum Win32UnhandledExceptionBehavior
{
    /// <summary>
    /// Raise the exception on a worker thread so the runtime's own unhandled-exception path runs. Under just-in-time
    /// compilation that ends the process and a debugger or crash handler can write a dump; under Native AOT it reports
    /// the failure — standard error and <see cref="AppDomain.UnhandledException"/> — then raises a kernel hard error whose
    /// dialog Windows shows on the desktop, while the process itself keeps running — both measured rather than assumed.
    /// Choose <see cref="ExitProcess"/> to end either build without a dialog.
    /// </summary>
    FailFast,

    /// <summary>Write the exception to standard error, then end the process with <see cref="Environment.Exit(int)"/>,
    /// which runs any <see cref="AppDomain.ProcessExit"/> handler the application registered. This is the default: it
    /// ends a just-in-time and a Native AOT build alike, with the same exit code.</summary>
    ExitProcess,

    /// <summary>Leave the process running. The report still reaches
    /// <see cref="Win32MessageQueue.UnhandledException"/> subscribers; past them the failure is dropped and the pump keeps
    /// working.</summary>
    Ignore,
}

/// <summary>Carries an exception raised by queued work and lets a handler mark it handled.</summary>
public sealed class Win32UnhandledExceptionEventArgs(Exception exception) : EventArgs
{
    /// <summary>The exception thrown by the callback.</summary>
    public Exception Exception { get; } =
        exception ?? throw new ArgumentNullException(nameof(exception));

    /// <summary>Set it to keep the exception from being promoted to an unhandled exception.</summary>
    public bool Handled { get; set; }
}
