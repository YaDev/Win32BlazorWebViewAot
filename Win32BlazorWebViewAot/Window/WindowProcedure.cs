// One window class per process, one WNDPROC, and a table that routes a message back to the managed window that owns
// the HWND. The procedure itself is a static [UnmanagedCallersOnly] entry point rather than a delegate: a delegate has to be
// rooted for as long as Windows holds its address, and a class registered once per process outlives every object that could
// have owned it — so there would be nothing to keep the pointer valid if the root ever went away.

namespace Win32BlazorWebViewAot;

/// <summary>
/// Registers the native window class used by <see cref="Win32Window"/> and dispatches its messages.
/// </summary>
internal static class WindowProcedure
{
    /// <summary>The registered window class name.</summary>
    internal const string ClassName = "Win32BlazorWebViewAot.Window";

    private static readonly Lock Gate = new();
    private static readonly Dictionary<nint, Win32Window> Instances = new();

    // The window being created. CreateWindowExW sends WM_NCCREATE / WM_GETMINMAXINFO / WM_NCCALCSIZE / WM_CREATE
    // synchronously, before it has a handle to return and therefore before the HWND can be mapped; creation is serialized
    // on the creating thread, so exactly one window can be in this state at a time. Consulted for those messages ONLY,
    // and only when the handle is not in the table: a message naming a window that already exists belongs to that window,
    // whatever else is mid-creation on the thread.
    [ThreadStatic]
    private static Win32Window? _creating;

    private const nint IdcArrow = 32512;
    internal const int ErrorClassAlreadyExists = 1410;
    private static bool _classRegistered;
    private static HINSTANCE _module;

    /// <summary>The module instance to pass to <c>CreateWindowExW</c>.</summary>
    public static HINSTANCE ModuleInstance => _module;

    /// <summary>This class's window procedure, as the value Windows keeps in the class record.</summary>
    internal static unsafe nint ProcedurePointer =>
        (nint)(delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT>)&WndProc;

    /// <summary>
    /// Whether the class registered under <paramref name="className"/> answers to <paramref name="expectedProcedure"/>. A name another
    /// component took first is answered false even though the name exists — and a window bound to that procedure has its messages read
    /// by somebody else's routing table.
    /// </summary>
    internal static bool ClassUsesProcedure(string className, nint expectedProcedure)
    {
        var name = NativeText.From(className);
        try
        {
            return (int)
                    Native.GetClassInfoW(
                        (HINSTANCE)(nint)Native.GetModuleHandleW(default),
                        name.Value,
                        out var registered
                    ) != 0
                && registered.lpfnWndProc == expectedProcedure;
        }
        finally
        {
            name.Dispose();
        }
    }

    /// <summary>
    /// Registers the window class once per process.
    /// </summary>
    /// <exception cref="InvalidOperationException">The class could not be registered.</exception>
    public static unsafe void EnsureRegistered()
    {
        lock (Gate)
        {
            if (_classRegistered)
            {
                return;
            }

            _module = (HINSTANCE)(nint)Native.GetModuleHandleW(default);

            var className = NativeText.From(ClassName);
            var windowClass = new WNDCLASSW
            {
                style = WNDCLASS_STYLES.CS_HREDRAW | WNDCLASS_STYLES.CS_VREDRAW,
                // A static unmanaged entry point, not a delegate: there is no managed object whose collection would leave
                // Windows holding a pointer into freed memory (see the class remarks).
                lpfnWndProc = (nint)
                    (delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT>)&WndProc,
                cbClsExtra = 0,
                cbWndExtra = 0,
                hInstance = _module,
                hIcon = default,
                hCursor = Native.LoadCursorW(default, new PWSTR((nint)IdcArrow)), // MAKEINTRESOURCE(IDC_ARROW)
                hbrBackground = default, // composition supplies the pixels; a brush would only add flicker.
                lpszMenuName = default,
                lpszClassName = className.Value,
            };

            var atom = Native.RegisterClassW(in windowClass);

            // Registration copies the class name, so the buffer is ours to release immediately.
            className.Dispose();
            if (atom == 0)
            {
                var error = Marshal.GetLastWin32Error();

                // 1410 = ERROR_CLASS_ALREADY_EXISTS is not an answer on its own: whoever holds the name also owns every window that binds
                // to it. The existing class counts only when its procedure is this one, which is what a registration by this process leaves.
                if (
                    error != ErrorClassAlreadyExists
                    || !ClassUsesProcedure(ClassName, ProcedurePointer)
                )
                {
                    throw new InvalidOperationException(
                        error == ErrorClassAlreadyExists
                            ? $"The window class name '{ClassName}' belongs to another component's window procedure, so a window created here would have its messages routed there."
                            : $"RegisterClassW failed with Win32 error {error}."
                    );
                }
            }

            _classRegistered = true;
        }
    }

    /// <summary>Marks <paramref name="window"/> as the window being created, so creation-time messages reach it.</summary>
    public static void BeginCreation(Win32Window window) => _creating = window;

    /// <summary>Clears the creating-window marker once <c>CreateWindowExW</c> has returned.</summary>
    public static void EndCreation() => _creating = null;

    /// <summary>Associates <paramref name="hwnd"/> with its managed window. Call before the window receives messages.</summary>
    public static void Add(HWND hwnd, Win32Window window)
    {
        lock (Gate)
        {
            Instances[hwnd.Value] = window;
        }
    }

    /// <summary>Drops the association. After this the procedure falls back to <c>DefWindowProcW</c>.</summary>
    public static void Remove(HWND hwnd)
    {
        lock (Gate)
        {
            _ = Instances.Remove(hwnd.Value);
        }
    }

    /// <summary>
    /// Finds the managed window a pumped message belongs to. A message loop takes messages for every window of its thread,
    /// and some arrive carrying a child or owned handle, so the handle is walked up to its root owner before the table is
    /// consulted — that is the window whose browser, if any, gets first refusal on the keystroke.
    /// </summary>
    /// <returns>The owning window, or <see langword="null"/> for a thread message or a handle this library does not know.</returns>
    public static Win32Window? Resolve(HWND hwnd)
    {
        if (hwnd.Value == 0)
        {
            return null;
        }

        var root = Native.GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOTOWNER);
        lock (Gate)
        {
            if (Instances.TryGetValue(root.Value, out var owner))
            {
                return owner;
            }

            // A message raised before the root was mapped still names the handle it came from.
            return Instances.TryGetValue(hwnd.Value, out var direct) ? direct : null;
        }
    }

    /// <summary>
    /// The messages <c>CreateWindowExW</c> sends before it can return a handle. Nothing else arrives in that window: the
    /// library never passes <c>WS_VISIBLE</c>, so no paint or move traffic joins the creation sequence.
    /// </summary>
    /// <remarks>
    /// Routing by <c>GWLP_USERDATA</c> would remove the table lookup from every message, but user32 exports only the
    /// 32-bit <c>Get/SetWindowLongW</c> on win-x86 — where this library is supported — so a pointer cannot be stored there
    /// portably. The uncontended lock is the cheaper price.
    /// </remarks>
    private static bool IsCreationMessage(uint message) =>
        message == MessageDecoder.WM_NCCREATE
        || message == MessageDecoder.WM_GETMINMAXINFO
        || message == MessageDecoder.WM_NCCALCSIZE
        || message == MessageDecoder.WM_CREATE;

    // Stdcall because Windows is the caller and user32 says so: Winapi on x86 means stdcall, and this library ships win-x86.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WndProc(HWND hwnd, uint message, WPARAM wParam, LPARAM lParam)
    {
        // The table first. A message that names a window which already exists belongs to that window and nobody else —
        // consulting the window under construction ahead of the table handed such messages to it instead, and adopting the
        // handle overwrote its own with someone else's.
        Win32Window? window;
        lock (Gate)
        {
            _ = Instances.TryGetValue(hwnd.Value, out window);
        }

        if (window is null && IsCreationMessage(message) && _creating is { } creating)
        {
            // CreateWindowExW has no return value yet while it sends the creation messages; adopt the live handle so
            // handlers (and our DefWindowProcW fallback) never operate on a zero HWND. WM_NCCREATE answered through a
            // zero-handle DefWindowProcW returns FALSE, which fails CreateWindowExW with ERROR_INVALID_WINDOW_HANDLE.
            creating.AdoptCreationHandle(hwnd);
            window = creating;
        }

        // Messages that arrive before the instance is known (or after it is gone) must still be answered: a window
        // procedure that does not call DefWindowProcW for them leaks default handling.
        if (window is null)
        {
            return Native.DefWindowProcW(hwnd, message, wParam, lParam);
        }

        try
        {
            return window.DispatchMessage(message, wParam, lParam);
        }
        catch (Exception exception)
        {
            // The exception boundary between Windows and managed code. Everything above this frame is native user32, so a
            // throw from a handler cannot be caught by the application's Run loop — it fails the process instead. Answer the
            // message the way an unhandled one is answered and route the failure to the reporting path.
            Win32Window.ReportHandlerFailure(exception);
            return Native.DefWindowProcW(hwnd, message, wParam, lParam);
        }
    }
}
