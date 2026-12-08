using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Root-component diffing: each collection change queues one diff, and diffs apply in request order against a single mounted set.
/// Two changes in a row used to start a diff each and await inside it, so `Clear()` then `Add()` interleaved and left the mounted set
/// describing components the renderer had never been given. These pin the ordering, the rule that the set changes only after an
/// operation returns, and the per-item failure boundary — none of which needs a browser or a window.
/// </summary>
public sealed class DiffSequencerTests
{
    // Items stand in for components and the delegates for manager calls, so sequencing is tested without either.
    private static DiffSequencer<string> Create() => new(work => work());

    [Fact]
    public async Task AQueuedDiffWaitsForTheOneBeforeIt()
    {
        var sequencer = Create();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();

        var first = sequencer.QueueAsync(["a"], Add(calls, gate.Task), Remove(calls), NoFailure);

        // A Clear() arriving now describes a set the first diff is still mounting into.
        var second = sequencer.QueueAsync([], Add(calls, null), Remove(calls), NoFailure);

        Assert.Equal(["add a"], calls);

        gate.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(["add a", "remove a"], calls);
        Assert.Equal(0, sequencer.MountedCount);
    }

    [Fact]
    public async Task AMountIsRecordedOnlyAfterItsTaskCompletes()
    {
        var sequencer = Create();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var diff = sequencer.QueueAsync(["a"], _ => gate.Task, Completed, NoFailure);

        Assert.False(sequencer.IsMounted("a"));

        gate.SetResult();
        await diff;

        Assert.True(sequencer.IsMounted("a"));
    }

    [Fact]
    public async Task OneFailingRemoveStillLetsTheRemainingItemsThrough()
    {
        var sequencer = Create();
        var failures = new List<Exception>();
        var removed = new List<string>();
        var boom = new InvalidOperationException("The renderer never had this component.");

        await sequencer.QueueAsync(["a", "b"], Completed, Completed, NoFailure);

        await sequencer.QueueAsync(
            [],
            Completed,
            item =>
            {
                if (item == "a")
                {
                    return Task.FromException(boom);
                }

                removed.Add(item);
                return Task.CompletedTask;
            },
            failures.Add
        );

        Assert.Equal(["b"], removed);
        Assert.Single(failures);
        Assert.True(ReferenceEquals(boom, failures[0]));

        // The remove that failed leaves its item recorded, so a later diff keeps trying to unmount it.
        Assert.True(sequencer.IsMounted("a"));
        Assert.False(sequencer.IsMounted("b"));
    }

    [Fact]
    public async Task AFailedMountIsNotRecordedAndNeverUnmounted()
    {
        var sequencer = Create();
        var failures = new List<Exception>();
        var removed = new List<string>();

        await sequencer.QueueAsync(
            ["a"],
            _ =>
                Task.FromException(
                    new InvalidOperationException("Rendering the component failed.")
                ),
            Completed,
            failures.Add
        );

        Assert.Single(failures);
        Assert.Equal(0, sequencer.MountedCount);

        await sequencer.QueueAsync([], Completed, Remove(removed, null), NoFailure);

        Assert.Empty(removed);
    }

    [Fact]
    public async Task AResetDuringAnInFlightMountLeavesNothingRecorded()
    {
        var sequencer = Create();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var diff = sequencer.QueueAsync(["a"], _ => gate.Task, Completed, NoFailure);

        // The renderer this diff was mounting into is gone (a start attempt failed and tore down).
        sequencer.Reset();

        gate.SetResult();
        await diff;

        Assert.Equal(0, sequencer.MountedCount);
    }

    private static void NoFailure(Exception exception) =>
        throw new InvalidOperationException($"Unexpected failure: {exception}");

    private static Task Completed(string item) => Task.CompletedTask;

    private static Func<string, Task> Add(List<string> calls, Task? gate = null) =>
        item =>
        {
            calls.Add($"add {item}");
            return gate ?? Task.CompletedTask;
        };

    private static Func<string, Task> Remove(List<string> calls, Task? gate = null) =>
        item =>
        {
            calls.Add($"remove {item}");
            return gate ?? Task.CompletedTask;
        };
}
