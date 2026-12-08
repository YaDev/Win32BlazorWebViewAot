using DirectN.Extensions.Com;
using Microsoft.Extensions.DependencyInjection;
using WebView2;
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// D9: an application that shares one WebView2 environment across windows must not be stuck with a failed creation. The provider
/// memoizes the creation task, which is what makes ten windows open one browser instead of ten — but a cached task caches whatever
/// it holds, including a failure. A runtime that was not installed yet, or a user data folder briefly locked by another process,
/// therefore used to break every window for the rest of the application's life even though the second attempt would have worked.
/// These tests pin both halves: a failure is handed to the callers of that attempt and then forgotten, while success still happens
/// exactly once and is shared by concurrent callers.
/// </summary>
public sealed class CoreWebView2EnvironmentProviderTests
{
    [Fact]
    public async Task AFailedCreationIsNotCachedForever()
    {
        var attempts = 0;
        var provider = CreateProvider(() =>
        {
            attempts++;

            // The realistic shape: creation fails once (runtime not ready, folder locked) and would succeed on a later try.
            return attempts == 1
                ? ValueTask.FromException<IComObject<ICoreWebView2Environment>>(
                    new InvalidOperationException("The WebView2 runtime is not available yet.")
                )
                : ValueTask.FromResult<IComObject<ICoreWebView2Environment>>(new FakeEnvironment());
        });

        var first = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.GetEnvironmentAsync().AsTask()
        );
        Assert.Contains("not available", first.Message, StringComparison.Ordinal);

        var second = await provider.GetEnvironmentAsync();

        Assert.NotNull(second);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task AFactoryThatThrowsSynchronouslyIsRetried()
    {
        // The other failure shape: the factory blows up before returning a task. Worth pinning separately because the container this
        // class used to hold — Lazy<T> in ExecutionAndPublication mode — memoizes that throw too, so one bad call poisoned every view.
        var attempts = 0;
        var provider = CreateProvider(() =>
        {
            attempts++;

            if (attempts == 1)
            {
                throw new InvalidOperationException("The WebView2 loader could not be found.");
            }

            return ValueTask.FromResult<IComObject<ICoreWebView2Environment>>(
                new FakeEnvironment()
            );
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.GetEnvironmentAsync().AsTask()
        );

        Assert.NotNull(await provider.GetEnvironmentAsync());
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task ConcurrentCallersShareOneCreation()
    {
        var attempts = 0;
        var creation = new TaskCompletionSource<IComObject<ICoreWebView2Environment>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var provider = CreateProvider(() =>
        {
            attempts++;
            return new ValueTask<IComObject<ICoreWebView2Environment>>(creation.Task);
        });

        var firstView = provider.GetEnvironmentAsync();
        var secondView = provider.GetEnvironmentAsync();

        Assert.Equal(1, attempts);

        var environment = new FakeEnvironment();
        creation.SetResult(environment);

        Assert.True(ReferenceEquals(environment, await firstView));
        Assert.True(ReferenceEquals(environment, await secondView));
    }

    [Fact]
    public async Task ASuccessfulCreationHappensOnce()
    {
        var attempts = 0;
        var environment = new FakeEnvironment();
        var provider = CreateProvider(() =>
        {
            attempts++;
            return ValueTask.FromResult<IComObject<ICoreWebView2Environment>>(environment);
        });

        Assert.True(ReferenceEquals(environment, await provider.GetEnvironmentAsync()));
        Assert.True(ReferenceEquals(environment, await provider.GetEnvironmentAsync()));
        Assert.Equal(1, attempts);
    }

    /// <summary>
    /// The token passed to GetEnvironmentAsync ends one wait and never reaches the shared factory call, so stopping a wait does not
    /// change what the other waiters receive.
    /// </summary>
    [Fact]
    public async Task AWaitingViewCanStopWaitingWithoutCancellingTheSharedCreation()
    {
        var attempts = 0;
        var creation = new TaskCompletionSource<IComObject<ICoreWebView2Environment>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var provider = CreateProvider(() =>
        {
            attempts++;
            return new ValueTask<IComObject<ICoreWebView2Environment>>(creation.Task);
        });

        using var cancellation = new CancellationTokenSource();
        var waitingView = provider.GetEnvironmentAsync(cancellation.Token).AsTask();

        Assert.Equal(1, attempts);

        cancellation.Cancel();

        // WaitAsync reports the stop as a cancellation; TaskCanceledException is the subclass it actually throws.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            waitingView.WaitAsync(TimeSpan.FromSeconds(5))
        );

        var environment = new FakeEnvironment();
        creation.SetResult(environment);

        // The creation ran on and its result is still shared: one caller stopping does not change what the others receive.
        Assert.True(ReferenceEquals(environment, await provider.GetEnvironmentAsync()));
        Assert.Equal(1, attempts);
    }

    /// <summary>
    /// With every waiter gone there is no catch block left for a failure that arrives later, and a cached failure would be handed to
    /// every later caller for the rest of the process; an observation continuation reads it instead.
    /// </summary>
    [Fact]
    public async Task ACreationThatFailsAfterEveryWaiterLeftIsStillForgotten()
    {
        var attempts = 0;
        var creation = new TaskCompletionSource<IComObject<ICoreWebView2Environment>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var provider = CreateProvider(() =>
        {
            attempts++;

            return attempts == 1
                ? new ValueTask<IComObject<ICoreWebView2Environment>>(creation.Task)
                : ValueTask.FromResult<IComObject<ICoreWebView2Environment>>(new FakeEnvironment());
        });

        using var cancellation = new CancellationTokenSource();
        var waitingView = provider.GetEnvironmentAsync(cancellation.Token).AsTask();

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            waitingView.WaitAsync(TimeSpan.FromSeconds(5))
        );

        creation.SetException(
            new InvalidOperationException("The WebView2 runtime is not available yet.")
        );

        // The failure is dropped by a continuation, so this waits for that rather than assuming an order of threads.
        var retried = await RetryUntilCreationSucceedsAsync(provider);

        Assert.NotNull(retried);
        Assert.Equal(2, attempts);
    }

    private static async Task<IComObject<ICoreWebView2Environment>> RetryUntilCreationSucceedsAsync(
        DefaultCoreWebView2EnvironmentProvider provider
    )
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            try
            {
                // A cached failure throws here, so returning means the cache was emptied and a second creation ran.
                return await provider.GetEnvironmentAsync();
            }
            catch (InvalidOperationException) { }

            await Task.Delay(20);
        }

        throw new TimeoutException("The failed creation was still being handed to new callers.");
    }

    private static DefaultCoreWebView2EnvironmentProvider CreateProvider(
        Func<ValueTask<IComObject<ICoreWebView2Environment>>> create
    ) => new(new ServiceCollection().BuildServiceProvider(), (_, _) => create());

    /// <summary>
    /// Stands in for a real environment. The provider only stores and hands back the object, so nothing here has to be COM — which is
    /// also what keeps this suite free of apartments, runtimes and browsers.
    /// </summary>
    private sealed class FakeEnvironment : IComObject<ICoreWebView2Environment>
    {
        public bool IsDisposed { get; private set; }

        public nint AddRef() => 1;

        public ICoreWebView2Environment Object { get; } = null!;

        System.Runtime.InteropServices.Marshalling.ComObject IComObject.Object => null!;

        public Type InterfaceType => typeof(ICoreWebView2Environment);

        public void Dispose() => IsDisposed = true;
    }
}
