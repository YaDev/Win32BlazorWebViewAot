// Which windows a UI thread still owns, so closing one can tell whether anything is left to pump for.
//
// The set is per-thread because a window lives on the thread that created it: its messages, and therefore its WM_DESTROY,
// are handled there. Each window keeps the reference to the set it joined instead of looking at the current thread's set when
// it dies — Dispose may be called from any thread, and teardown on a worker thread must still decrement the count of the
// thread that owns the window rather than some other thread's.

namespace Win32BlazorWebViewAot;

/// <summary>The live windows of each UI thread.</summary>
internal static class ThreadWindows
{
    [ThreadStatic]
    private static List<Win32Window>? t_live;

    // One gate for every set: the sets themselves are thread-local, but Leave can run on a foreign thread.
    private static readonly Lock Gate = new();

    /// <summary>Adds <paramref name="window"/> to the live set of the thread creating it, and returns that set.</summary>
    public static List<Win32Window> Join(Win32Window window)
    {
        var live = t_live ??= [];
        lock (Gate)
        {
            live.Add(window);
        }

        return live;
    }

    /// <summary>
    /// Removes the window from the set it joined. The reference is kept, because the teardown that leaves still has to ask
    /// whether anything remains; removing a window twice simply removes nothing.
    /// </summary>
    public static void Leave(List<Win32Window>? live, Win32Window window)
    {
        if (live is null)
        {
            return;
        }

        lock (Gate)
        {
            _ = live.Remove(window);
        }
    }

    /// <summary>Whether the thread that owns <paramref name="live"/> has no window left alive.</summary>
    public static bool IsEmpty(List<Win32Window>? live) => live is null || live.Count == 0;
}
