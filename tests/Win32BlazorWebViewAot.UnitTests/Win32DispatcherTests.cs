using Microsoft.Extensions.Logging;
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests which failures of work nobody awaits may be treated as a race with shutdown (<see cref="Win32Dispatcher"/>). The gate is
/// the point: while the view closes, an object disappearing and a renderer that has forgotten a component are both expected, but
/// the same two failures while the application is running are real bugs and have to reach its unhandled handler. Nothing here can
/// be recognised by type alone — upstream throws a bare <see cref="ArgumentException"/> for a missing component with no error code
/// — so the wording is matched, confined to shutdown, and pinned below so a change upstream shows up as a failing test rather than
/// as silently swallowed reports.
/// </summary>
public sealed class Win32DispatcherTests
{
    [Fact]
    public void TryExplainShutdownRace_DisposedObjectWhileShuttingDown_IsExplained() =>
        Assert.NotNull(
            Win32Dispatcher.TryExplainShutdownRace(
                new ObjectDisposedException("Browser"),
                shuttingDown: true
            )
        );

    [Fact]
    public void TryExplainShutdownRace_DisposedObjectWhileRunning_IsReported() =>
        // A disposed cancellation token or stream used mid-run is an application bug, not shutdown noise.
        Assert.Null(
            Win32Dispatcher.TryExplainShutdownRace(
                new ObjectDisposedException("CancellationTokenSource"),
                shuttingDown: false
            )
        );

    [Fact]
    public void TryExplainShutdownRace_RendererMissingComponentWhileShuttingDown_IsExplained() =>
        Assert.NotNull(
            Win32Dispatcher.TryExplainShutdownRace(RendererMissingComponent(48), shuttingDown: true)
        );

    [Fact]
    public void TryExplainShutdownRace_RendererMissingComponentWhileRunning_IsReported() =>
        Assert.Null(
            Win32Dispatcher.TryExplainShutdownRace(
                RendererMissingComponent(48),
                shuttingDown: false
            )
        );

    [Fact]
    public void TryExplainShutdownRace_UnrelatedFailureWhileShuttingDown_IsReported() =>
        // Shutdown excuses the two races above, not everything that happens to fail during it.
        Assert.Null(
            Win32Dispatcher.TryExplainShutdownRace(
                new InvalidOperationException("Bad parameters"),
                shuttingDown: true
            )
        );

    [Fact]
    public void TryExplainShutdownRace_OtherArgumentFailureWhileShuttingDown_IsReported() =>
        Assert.Null(
            Win32Dispatcher.TryExplainShutdownRace(
                new ArgumentException("The renderer was not created."),
                shuttingDown: true
            )
        );

    [Fact]
    public void TryExplainShutdownRace_MatchesTheWordingUpstreamActuallyThrows() =>
        // Verbatim from Renderer.GetRequiredComponentState in Microsoft.AspNetCore.Components, which is the only signal
        // available for this race. If upstream rewords it, this test fails and the match below has to be revisited — a miss
        // there would turn a benign shutdown race back into reported noise.
        Assert.NotNull(
            Win32Dispatcher.TryExplainShutdownRace(
                new ArgumentException("The renderer does not have a component with ID 306."),
                shuttingDown: true
            )
        );

    [Fact]
    public void IsRendererWordingMatch_RendererMissingComponent_IsTheWordingBranch() =>
        Assert.True(Win32Dispatcher.IsRendererWordingMatch(RendererMissingComponent(48)));

    [Fact]
    public void IsRendererWordingMatch_OtherFailures_AreNotTheWordingBranch()
    {
        // The disposal branch is recognised by type, and a different sentence about the renderer is not this race.
        Assert.False(
            Win32Dispatcher.IsRendererWordingMatch(new ObjectDisposedException("Browser"))
        );
        Assert.False(
            Win32Dispatcher.IsRendererWordingMatch(
                new ArgumentException("The renderer was not created.")
            )
        );
    }

    [Fact]
    public void LogShutdownRaceSuppressed_WordingMatch_WarnsOncePerProcess()
    {
        // Both suppressions are recorded, but the dependence on upstream wording is one fact per process: a second Warning
        // would bury the application's own entries in shutdown noise.
        var logger = new CountingLogger();
        Win32Dispatcher.ShutdownRaceWarningPending = 1;

        Win32Dispatcher.LogShutdownRaceSuppressed(
            logger,
            RendererMissingComponent(48),
            MissingComponentReason
        );
        Win32Dispatcher.LogShutdownRaceSuppressed(
            logger,
            RendererMissingComponent(49),
            MissingComponentReason
        );

        Assert.Equal(2, logger.Debugs);
        Assert.Equal(1, logger.Warnings);
    }

    [Fact]
    public void LogShutdownRaceSuppressed_DisposedObject_LeavesTheWarningForAWordingMatch()
    {
        var logger = new CountingLogger();
        Win32Dispatcher.ShutdownRaceWarningPending = 1;

        Win32Dispatcher.LogShutdownRaceSuppressed(
            logger,
            new ObjectDisposedException("Browser"),
            DisposedReason
        );

        Assert.Equal(1, logger.Debugs);
        Assert.Equal(0, logger.Warnings);
        Assert.Equal(1, Win32Dispatcher.ShutdownRaceWarningPending);
    }

    private const string MissingComponentReason =
        "the renderer no longer has the component that threw";
    private const string DisposedReason =
        "the browser or view it was dispatched to is already gone";

    private static ArgumentException RendererMissingComponent(int componentId) =>
        new($"The renderer does not have a component with ID {componentId}.");

    /// <summary>A logger that counts entries by level, so the once-per-process Warning can be asserted.</summary>
    private sealed class CountingLogger : ILogger
    {
        public int Debugs { get; private set; }

        public int Warnings { get; private set; }

        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            Debugs += logLevel == LogLevel.Debug ? 1 : 0;
            Warnings += logLevel == LogLevel.Warning ? 1 : 0;
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();

            public void Dispose() { }
        }
    }
}
