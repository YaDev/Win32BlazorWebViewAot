using System.Diagnostics;
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Handing a page-supplied URI to the shell is the one navigation decision that leaves the app, so it
/// is rate limited: a page in a loop could otherwise start an external handler as fast as it can
/// navigate. The decision is a static helper over state the caller owns — no hidden fields — which is
/// what lets these tests move time instead of waiting for it.
/// </summary>
public sealed class ExternalLaunchThrottleTests
{
    [Fact]
    public void TryAllowExternalLaunch_AllowsUpToTheLimitInsideTheWindow()
    {
        var launches = NewLaunches();
        var clock = new FakeClock();

        Assert.True(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "https",
                perMinuteLimit: 3,
                clock
            )
        );
        Assert.True(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "https",
                perMinuteLimit: 3,
                clock
            )
        );
        Assert.True(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "https",
                perMinuteLimit: 3,
                clock
            )
        );

        // The fourth inside the same minute is the one that has to be refused.
        Assert.False(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "https",
                perMinuteLimit: 3,
                clock
            )
        );
    }

    [Fact]
    public void TryAllowExternalLaunch_ResetsAfterTheWindowPasses()
    {
        var launches = NewLaunches();
        var clock = new FakeClock();

        Assert.True(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "mailto",
                perMinuteLimit: 1,
                clock
            )
        );
        Assert.False(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "mailto",
                perMinuteLimit: 1,
                clock
            )
        );

        clock.Advance(TimeSpan.FromSeconds(61));

        Assert.True(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "mailto",
                perMinuteLimit: 1,
                clock
            )
        );
    }

    [Fact]
    public void TryAllowExternalLaunch_SlidesTheWindowInsteadOfResettingItWholesale()
    {
        var launches = NewLaunches();
        var clock = new FakeClock();

        Assert.True(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "https",
                perMinuteLimit: 2,
                clock
            )
        );
        clock.Advance(TimeSpan.FromSeconds(40));
        Assert.True(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "https",
                perMinuteLimit: 2,
                clock
            )
        );

        // Both launches are still inside the last minute, so there is nothing left for a third.
        Assert.False(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "https",
                perMinuteLimit: 2,
                clock
            )
        );

        // The first one ages out; the second is still counted.
        clock.Advance(TimeSpan.FromSeconds(25));
        Assert.True(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "https",
                perMinuteLimit: 2,
                clock
            )
        );
        Assert.False(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "https",
                perMinuteLimit: 2,
                clock
            )
        );
    }

    [Fact]
    public void TryAllowExternalLaunch_CountsEachSchemeSeparately()
    {
        var launches = NewLaunches();
        var clock = new FakeClock();

        Assert.True(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "mailto",
                perMinuteLimit: 1,
                clock
            )
        );
        Assert.False(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "mailto",
                perMinuteLimit: 1,
                clock
            )
        );

        // A page that exhausted its mailto allowance must not thereby lose the right to open a web page.
        Assert.True(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "https",
                perMinuteLimit: 1,
                clock
            )
        );
    }

    [Fact]
    public void TryAllowExternalLaunch_IgnoresTheSchemeCase()
    {
        var launches = NewLaunches();
        var clock = new FakeClock();

        Assert.True(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "HTTPS",
                perMinuteLimit: 1,
                clock
            )
        );

        // Schemes are compared the way the allow-list compares them: case-insensitively.
        Assert.False(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "https",
                perMinuteLimit: 1,
                clock
            )
        );
    }

    [Fact]
    public void TryAllowExternalLaunch_ZeroMeansUnlimited()
    {
        var launches = NewLaunches();
        var clock = new FakeClock();

        for (var attempt = 0; attempt < 1_000; attempt++)
        {
            Assert.True(
                WebView2NavigationHandler.TryAllowExternalLaunch(
                    launches,
                    "https",
                    perMinuteLimit: 0,
                    clock
                )
            );
        }

        // Unlimited means nothing is counted, so an application that turns the limit off leaves no bookkeeping behind.
        Assert.Empty(launches);
    }

    [Fact]
    public void TryAllowExternalLaunch_NegativeLimitIsUnlimitedToo()
    {
        var launches = NewLaunches();
        var clock = new FakeClock();

        // An application writing -1 means the same thing as 0; refusing every launch because of a sign would be its own bug.
        Assert.True(
            WebView2NavigationHandler.TryAllowExternalLaunch(
                launches,
                "https",
                perMinuteLimit: -1,
                clock
            )
        );
        Assert.Empty(launches);
    }

    private static Dictionary<string, Queue<long>> NewLaunches() =>
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A clock that only moves when a test says so.</summary>
    private sealed class FakeClock : TimeProvider
    {
        private long _now;

        public override long TimestampFrequency => Stopwatch.Frequency;

        public override long GetTimestamp() => _now;

        public void Advance(TimeSpan by) => _now += (long)(by.TotalSeconds * Stopwatch.Frequency);
    }
}
