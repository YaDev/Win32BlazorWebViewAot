// Applies "these items should exist" diffs one at a time, so two changes to a collection cannot interleave their awaits against the
// same mounted set. Used by <see cref="BlazorWebView"/> for its root components; generic so the sequencing is testable without a browser.

namespace Win32BlazorWebViewAot;

/// <summary>
/// Applies diffs toward a desired item list one at a time, in request order, and records an item as mounted only once its add has
/// returned successfully.
/// </summary>
/// <param name="marshal">Runs the diff body on the thread that owns the items.</param>
/// <remarks>
/// A failure on one item is handed to the caller's report callback and the remaining items still run, so a component that cannot be
/// unmounted does not stop the components after it. <see cref="Reset"/> marks the mounted set as describing a renderer that no longer
/// exists: diffs already running then record nothing further.
/// </remarks>
internal sealed class DiffSequencer<TItem>(Func<Func<Task>, Task> marshal)
{
    private readonly HashSet<TItem> _mounted = [];
    private readonly Func<Func<Task>, Task> _marshal = marshal
        ?? throw new ArgumentNullException(nameof(marshal));

    // The diff in flight or last queued. Every new diff starts by awaiting it, which is what keeps the order.
    private Task _tail = Task.CompletedTask;
    private int _generation;

    /// <summary>How many items have an add that returned successfully and no successful remove since.</summary>
    internal int MountedCount => _mounted.Count;

    /// <summary>Whether <paramref name="item"/> is recorded as mounted.</summary>
    internal bool IsMounted(TItem item) => _mounted.Contains(item);

    /// <summary>
    /// Queues a diff toward <paramref name="desired"/>. It starts after the previous diff finishes.
    /// </summary>
    internal Task QueueAsync(
        IReadOnlyList<TItem> desired,
        Func<TItem, Task> add,
        Func<TItem, Task> remove,
        Action<Exception> onFailure
    )
    {
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(remove);
        ArgumentNullException.ThrowIfNull(onFailure);

        var previous = _tail;

        // Copied so a collection changed during this diff cannot alter what the diff was asked to reach.
        TItem[] wanted = [.. desired];
        var generation = _generation;

        _tail = _marshal(() => ApplyAsync(previous, wanted, add, remove, onFailure, generation));
        return _tail;
    }

    /// <summary>Empties the mounted set for a renderer that is gone. Diffs already running record nothing afterwards.</summary>
    internal void Reset()
    {
        _generation++;
        _mounted.Clear();
    }

    private async Task ApplyAsync(
        Task previous,
        TItem[] wanted,
        Func<TItem, Task> add,
        Func<TItem, Task> remove,
        Action<Exception> onFailure,
        int generation
    )
    {
        try
        {
            await previous.ConfigureAwait(true);
        }
        catch
        {
            // That diff reported its own failure. This one only needed the ordering.
        }

        foreach (var item in _mounted.Where(item => !wanted.Contains(item)).ToArray())
        {
            if (generation != _generation)
            {
                return;
            }

            try
            {
                await remove(item).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                onFailure(exception);
                continue; // The item stays recorded: the remove failed, so the renderer still has it mounted.
            }

            if (generation == _generation)
            {
                _mounted.Remove(item);
            }
        }

        foreach (var item in wanted)
        {
            if (generation != _generation || _mounted.Contains(item))
            {
                continue;
            }

            try
            {
                await add(item).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                onFailure(exception);
                continue; // Not recorded: a mount that failed must not later be reported as an unmount of something unknown.
            }

            if (generation == _generation)
            {
                _mounted.Add(item);
            }
        }
    }
}
