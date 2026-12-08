using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using LifetimeTests.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
// The friendly wrappers over WebView2's event arguments (Cancel, State, Uri) are extension members of this namespace.
using WebView2.Utilities;
using Win32BlazorWebViewAot;
using Functions = DirectN.Functions;
using HWND = DirectN.HWND;
using PEEK_MESSAGE_REMOVE_TYPE = DirectN.PEEK_MESSAGE_REMOVE_TYPE;
using POINT = DirectN.POINT;
using SET_WINDOW_POS_FLAGS = DirectN.SET_WINDOW_POS_FLAGS;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// Scenarios 18, 20-22, 38, 40, 44 and 76: WebView2 behaviour - scheme allow-lists, foreign navigations, environment ownership,
/// root-component mounting, starting again after a start attempt failed, what a document from another origin may do to the
/// interop bookkeeping, whether a call that starts in JavaScript gets its answer back, and which folder serves a host page
/// stored inside the site root.
/// Add new WebView2-behaviour scenarios here.
/// </summary>
internal static partial class Program
{
    // The environment wrapper of the most recently initialized view (scenario 20: owner and release are what it proves).
    private static volatile DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2Environment>? s_lastInitializedEnvironment;

    // The browser of the most recently initialized view, so a scenario can run script on the page side of the channel (44).
    private static volatile DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2>? s_lastWebView;

    // A scheme with no handler registered anywhere: if the host shell-executes it, nothing visible happens and only a
    // "Failed to launch" warning shows; if the host refuses by policy, a refusal log names the scheme before any attempt.
    private const string ProbeSchemeUri = "win32aotblazor-s1probe://payload";

    /// <summary>
    /// The page calls window.open() with a dead custom scheme. That request must surface on the app's UrlLoading event —
    /// today it bypasses every policy and goes straight to Process.Start(UseShellExecute) — and the launch itself must be
    /// refused because the scheme is not http/https/mailto.
    /// </summary>
    private static void NewWindowSchemeAllowList(IServiceProvider services, int delay)
    {
        var window = OpenWindow(services, delay, newWindowUri: ProbeSchemeUri);
        WaitFor(
            () => BackgroundWorkState.Started >= 1,
            TimeSpan.FromSeconds(60),
            "background work to start"
        );

        // The new-window request must reach the app's UrlLoading event with the probe URI.
        WaitFor(
            () =>
                s_urlLoading.Any(entry =>
                    entry.Contains(ProbeSchemeUri, StringComparison.OrdinalIgnoreCase)
                ),
            TimeSpan.FromSeconds(30),
            "the UrlLoading event to report the new-window request"
        );

        // And it must have been refused before any shell attempt: a policy refusal, not a launch failure.
        WaitFor(
            () =>
                s_logged.Any(entry =>
                    entry.Contains("Refused", StringComparison.Ordinal)
                    && entry.Contains(ProbeSchemeUri, StringComparison.OrdinalIgnoreCase)
                ),
            TimeSpan.FromSeconds(10),
            "a refusal log naming the probe scheme"
        );

        if (s_logged.Any(entry => entry.Contains("Failed to launch", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"The probe scheme reached Process.Start: {string.Join(" | ", s_logged)}"
            );
        }

        window.Close();
        WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
    }

    /// <summary>
    /// The view creates — and so owns — its environment unless the app supplies one, and owning means teardown must release
    /// it. DisposeCoreAsync used to null _manager before the finally that released through the field, making that call always a
    /// no-op: the environment survived until some finalizer felt like it. The shared half guards the other side of the same
    /// boundary — an app-owned environment must NOT be disposed when one view closes.
    /// </summary>
    private static void OwnedEnvironmentReleasedOnClose(IServiceProvider services, int delay)
    {
        // (a) Default path: library-created, library-owned. Closing must dispose it.
        var window = OpenWindow(services, delay);
        var owned = s_lastInitializedEnvironment
            ?? throw new InvalidOperationException(
                "No environment was captured at initialization."
            );

        window.Close();
        WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");

        WaitFor(
            () => owned.IsDisposed,
            TimeSpan.FromSeconds(15),
            "the owned environment to be disposed by teardown"
        );

        // (b) App-supplied shared path: the app owns it; one view closing must leave it usable.
        DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2Environment>? shared = null;
        var sharedServices = new ServiceCollection();
        sharedServices.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Error);
            builder.AddProvider(new CapturingLoggerProvider(s_logged));
        });
        sharedServices
            .AddWin32BlazorWebViewAot()
            .UseSharedCoreWebView2Environment(
                async (_, cancellationToken) =>
                {
                    // The runtime call is nullable-returning: a WebView2 that hands back nothing is an environment creation failure.
                    var environment =
                        await WebView2.Functions.CreateCoreWebView2EnvironmentWithOptionsAsync(
                            null,
                            null,
                            null
                        )
                        ?? throw new InvalidOperationException("WebView2 returned no environment.");
                    shared = environment; // app-owned: the library must never dispose this one
                    return environment;
                }
            );

        using var provider = sharedServices.BuildServiceProvider();
        var second = OpenWindow(provider, delay);
        if (!ReferenceEquals(shared, s_lastInitializedEnvironment))
        {
            throw new InvalidOperationException(
                "The shared-environment view initialized with an environment other than the app's own."
            );
        }

        second.Close();
        WaitFor(
            () => second.IsDisposed,
            TimeSpan.FromSeconds(30),
            "the shared-environment window to close"
        );

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        if (shared!.IsDisposed)
        {
            throw new InvalidOperationException(
                "Teardown disposed the app-owned shared environment."
            );
        }
    }

    /// <summary>
    /// RootComponents.Clear() raises NotifyCollectionChanged with a bare Reset — no old or new items — so a handler that
    /// only reads those lists unmounts nothing and the components keep living in the renderer. The probe's Dispose is the
    /// observable: it must run after Clear(), while the window itself stays open.
    /// </summary>
    private static void ClearRootComponentsUnmounts(IServiceProvider services, int delay)
    {
        UnmountProbe.Reset();

        var window = OpenWindow(services, delay);
        window.View.RootComponents.Add<UnmountProbe>("#extra");

        WaitFor(
            () => UnmountProbe.Mounted >= 1,
            TimeSpan.FromSeconds(30),
            "the probe component to mount"
        );

        window.View.RootComponents.Clear();

        WaitFor(
            () => UnmountProbe.Disposed >= 1,
            TimeSpan.FromSeconds(30),
            "Clear() to unmount the mounted probe"
        );

        // Two changes with no settle between them: both diffs describe the same mounted set, so they must run one after the other.
        // Interleaved, they act on each other's snapshot — the instance being removed can be skipped, or a component the renderer
        // never received can be handed to it for removal. The end state is what the collection says: one probe mounted.
        window.View.RootComponents.Add<UnmountProbe>("#extra");
        WaitFor(
            () => UnmountProbe.Mounted >= 2,
            TimeSpan.FromSeconds(30),
            "the second probe to mount"
        );

        window.View.RootComponents.Clear();
        window.View.RootComponents.Add<UnmountProbe>("#extra");

        WaitFor(
            () => UnmountProbe.Mounted >= 3 && UnmountProbe.Disposed >= 2,
            TimeSpan.FromSeconds(30),
            "the rapid pair to leave one probe mounted and the earlier one unmounted"
        );

        Pump.For(TimeSpan.FromMilliseconds(500));
        if (UnmountProbe.Disposed != 2)
        {
            throw new InvalidOperationException(
                $"Two changes in a row disposed probes {UnmountProbe.Disposed} times; expected the one instance to go once."
            );
        }

        // The view must still tear down cleanly, and what is mounted at that moment has to be tracked well enough to be unmounted.
        window.Close();
        WaitFor(
            () => window.IsDisposed,
            TimeSpan.FromSeconds(30),
            "the window to close after clearing components"
        );
        WaitFor(
            () => UnmountProbe.Disposed >= 3,
            TimeSpan.FromSeconds(30),
            "the probe left mounted to dispose with the view"
        );
    }

    /// <summary>The origin the library serves an app from — <c>https://0.0.0.1/</c>, see <c>HostAddressHelper</c>.</summary>
    private static readonly Uri AppOrigin = new("https://0.0.0.1/");

    // A dead custom scheme and a real local file: both are top-level navigations a page could attempt, and neither may be
    // rendered inside the app's own WebView, where the app's privileges — and for file:, its whole filesystem reach — apply.
    private const string ProbeNavigateUri = "win32aotblazor-s2probe://payload";

    private const string LocalFileUri = "file:///C:/Windows/win.ini";

    /// <summary>
    /// The default loading policy used to treat every non-http(s) scheme as internal because of operator precedence, so a
    /// page could load <c>file:</c>, <c>data:</c> or a custom protocol inside the app. Two layers are asserted: the policy
    /// function itself for every shape of URI, and a genuine in-page navigation to a dead scheme, which must be cancelled,
    /// refused before the shell, and surviveable by the app.
    /// </summary>
    private static void ForeignSchemeNavigationStaysOutOfWebView(
        IServiceProvider services,
        int delay
    )
    {
        // (a) The default strategy. Only same-host http(s) stays in; foreign hosts and every other scheme leave.
        AssertDefaultStrategy(
            new Uri("https://0.0.0.1/index.html"),
            UrlLoadingStrategy.OpenInWebView
        );
        // Scheme is part of the origin, and only https on this address is served here: an http request to the same address is
        // outside the filter this library registers, so it belongs with the network rather than inside this window.
        AssertDefaultStrategy(new Uri("http://0.0.0.1/page"), UrlLoadingStrategy.OpenExternally);
        // A relative URI resolves against the app's own page, so it is internal too — a policy that only compares hosts
        // would cancel it and break in-app links.
        AssertDefaultStrategy(
            new Uri("/relative/page", UriKind.Relative),
            UrlLoadingStrategy.OpenInWebView
        );
        AssertDefaultStrategy(
            new Uri("https://example.com/docs"),
            UrlLoadingStrategy.OpenExternally
        );
        AssertDefaultStrategy(new Uri(ProbeNavigateUri), UrlLoadingStrategy.OpenExternally);
        AssertDefaultStrategy(new Uri(LocalFileUri), UrlLoadingStrategy.OpenExternally);

        // (b) A real top-level navigation to a dead custom scheme: cancelled inside, and never handed to the shell.
        var probeWindow = OpenWindow(services, delay, navigateUri: ProbeNavigateUri);
        WaitFor(
            () =>
                s_urlLoading.Any(entry =>
                    entry.Contains(ProbeNavigateUri, StringComparison.OrdinalIgnoreCase)
                ),
            TimeSpan.FromSeconds(30),
            "the UrlLoading event to report the probe-scheme navigation"
        );
        AssertNavigationStaysOut(probeWindow, ProbeNavigateUri);

        probeWindow.Close();
        WaitFor(
            () => probeWindow.IsDisposed,
            TimeSpan.FromSeconds(30),
            "the probe-scheme window to close"
        );

        // file: is covered by the policy assertion above rather than a live navigation: Chromium refuses a web-to-file
        // top-level navigation on its own, so no NavigationStarting event ever reaches the host to be judged.
    }

    private static void AssertDefaultStrategy(Uri uri, UrlLoadingStrategy expected)
    {
        var actual = UrlLoadingEventArgs
            .CreateWithDefaultLoadingStrategy(uri, AppOrigin)
            .UrlLoadingStrategy;
        if (actual != expected)
        {
            throw new InvalidOperationException(
                $"The default loading strategy for '{uri}' was {actual}, expected {expected}."
            );
        }
    }

    /// <summary>
    /// A foreign-scheme navigation must be reported as leaving the WebView, refused before any shell attempt, and cancelled
    /// so the app's own page survives it.
    /// </summary>
    private static void AssertNavigationStaysOut(BlazorWebViewWindow window, string uri)
    {
        var entry = s_urlLoading.First(entry =>
            entry.Contains(uri, StringComparison.OrdinalIgnoreCase)
        );
        if (entry.StartsWith(nameof(UrlLoadingStrategy.OpenInWebView), StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The app was allowed to load a foreign URI in its own WebView: {entry}."
            );
        }

        WaitFor(
            () =>
                s_logged.Any(line =>
                    line.Contains("Refused", StringComparison.Ordinal)
                    && line.Contains(uri, StringComparison.OrdinalIgnoreCase)
                ),
            TimeSpan.FromSeconds(10),
            $"a refusal log naming {uri}"
        );

        if (s_logged.Any(line => line.Contains("Failed to launch", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"The foreign URI reached Process.Start: {string.Join(" | ", s_logged)}"
            );
        }

        // The navigation is cancelled, so the page — and therefore the dispatcher — must still be there afterwards.
        var alive = window.View.Dispatcher.InvokeAsync(() => true);
        WaitFor(
            () => alive.IsCompleted,
            TimeSpan.FromSeconds(15),
            "the view to stay usable after a cancelled navigation"
        );
        if (alive.IsFaulted)
        {
            throw alive.Exception!.GetBaseException();
        }
    }

    // A page the app does not own, served out of this project's own content under a hostname WebView2 maps itself (see
    // Configure). The app lives on https://0.0.0.1/, so any other name is somebody else's origin; nothing here touches the network.
    internal const string ForeignPageHost = "win32aotblazor-s3probe.invalid";
    private const string ForeignPageOrigin = "https://" + ForeignPageHost;
    private const string ForeignPageFileName = "win32aotblazor-foreign-page.html";
    private const string ForeignPageUri = ForeignPageOrigin + "/" + ForeignPageFileName;

    /// <summary>
    /// The folder the probe hostname serves, which has to be a real directory on disk.
    /// </summary>
    /// <remarks>
    /// A build keeps this project's content loose in <c>wwwroot</c> beside the executable. A publish embeds it — that is what makes
    /// one-file apps work at all, and the harness publishes as Native AOT too — so there is no folder to map, and the page is
    /// unpacked from this assembly's own resources into a temporary directory instead. Either way the bytes are the file in this
    /// repository; nothing here writes a different document than the one under test.
    /// </remarks>
    internal static string ForeignPageRoot { get; } = ResolveForeignPageRoot();

    private static string ResolveForeignPageRoot()
    {
        var contentRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (File.Exists(Path.Combine(contentRoot, ForeignPageFileName)))
        {
            return contentRoot;
        }

        // Embedded layout: static web assets arrive as '<base folder>.<path>' resources, so this is the same page the app itself serves.
        var assembly = typeof(Program).Assembly;
        var resourceName = assembly
            .GetManifestResourceNames()
            .FirstOrDefault(name =>
                name.EndsWith(ForeignPageFileName, StringComparison.OrdinalIgnoreCase)
            );
        if (resourceName is null)
        {
            throw new FileNotFoundException(
                $"No hostile page to serve: neither '{Path.Combine(contentRoot, ForeignPageFileName)}' nor a "
                    + $"'{ForeignPageFileName}' resource in '{assembly.GetName().Name}'."
            );
        }

        var scratchRoot = Path.Combine(Path.GetTempPath(), "win32aotblazor-s3probe");
        Directory.CreateDirectory(scratchRoot);
        using (
            var embedded = assembly.GetManifestResourceStream(resourceName)
                ?? throw new FileNotFoundException(
                    $"The '{resourceName}' resource has no content.",
                    resourceName
                )
        )
        using (var target = File.Create(Path.Combine(scratchRoot, ForeignPageFileName)))
        {
            embedded.CopyTo(target);
        }

        return scratchRoot;
    }

    /// <summary>
    /// Regression: every call the host forwards into JavaScript is recorded, so that teardown can release an awaiter the dead
    /// browser will never answer. That bookkeeping used to run on the message's contents before its origin was checked, so a page the app
    /// does not own could clear an entry — and the awaiter it belonged to would then be left without the reply teardown owes it.
    /// Drives exactly that: park a call the page will never settle, forge its reply from a foreign origin, close, and require the
    /// abandoned awaiter to be released anyway.
    /// </summary>
    private static void ForeignPageCannotClearInteropTracking(IServiceProvider services, int delay)
    {
        var window = OpenWindow(services, delay, foreignPageUri: ForeignPageUri);

        try
        {
            WaitFor(
                () => BackgroundWorkState.ForeignProbeCallId is not null,
                TimeSpan.FromSeconds(30),
                "the parked call's id"
            );
            WaitFor(
                () => BackgroundWorkState.ForeignProbeNavigated,
                TimeSpan.FromSeconds(15),
                "the WebView to be handed to the hostile page"
            );

            // What the hostile page says about itself. Once it replaced the app's page there is no interop channel left to ask on,
            // so it reports through a navigation request for a dead scheme: refused by the allow-list, never shell-executed, but
            // visible here. Without it a green run could not tell a refused forgery from a page that never loaded.
            string probe;
            try
            {
                WaitFor(
                    () =>
                        s_urlLoading.Any(entry =>
                            entry.Contains("win32aotblazor-s3probe:", StringComparison.Ordinal)
                        ),
                    TimeSpan.FromSeconds(15),
                    "the hostile page to report its origin"
                );
                probe = s_urlLoading.First(entry =>
                    entry.Contains("win32aotblazor-s3probe:", StringComparison.Ordinal)
                );
            }
            catch (TimeoutException exception)
            {
                throw new InvalidOperationException(
                    $"{exception.Message} Parked call id: {BackgroundWorkState.ForeignProbeCallId ?? "<none>"}. "
                        + $"Expected a request from {ForeignPageUri} naming its own origin. "
                        + $"Navigation decisions: {(s_urlLoading.Count == 0 ? "<none>" : string.Join(" | ", s_urlLoading))}",
                    exception
                );
            }

            s_notes.Add($"hostile page reported: {probe}");

            if (!probe.Contains("h=1", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The hostile page had no host message channel, so it could not forge anything: {probe}"
                );
            }

            if (!probe.Contains(Uri.EscapeDataString(ForeignPageOrigin), StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The page did not load under a foreign origin, so this is not testing the guard: {probe}"
                );
            }

            // Give the forged message time to be delivered and take effect before anything closes.
            Pump.For(TimeSpan.FromMilliseconds(500));

            if (BackgroundWorkState.ParkedInteropEnded is not null)
            {
                throw new InvalidOperationException(
                    $"The parked call ended while the view was still open ({BackgroundWorkState.ParkedInteropEnded}), so the forgery was acted on."
                );
            }

            window.Close();
            WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");

            // Teardown answers every call still tracked. A forgery that cleared the tracking entry leaves this awaiter with no
            // answer coming, and the wait below is what catches it.
            WaitFor(
                () => BackgroundWorkState.ParkedInteropEnded is not null,
                FromDelay(delay, 30),
                "the abandoned interop call to be released by teardown"
            );

            s_notes.Add($"parked call ended: {BackgroundWorkState.ParkedInteropEnded}");
        }
        finally
        {
            if (!window.IsDisposed)
            {
                window.Close();
                WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
            }
        }
    }

    /// <summary>
    /// Regression: a page that calls into .NET with arguments and gets a value type back went unanswered in Native AOT builds,
    /// and nothing anywhere reported it. Blazor reads the result off the returned <see cref="Task"/> without knowing its type, so
    /// it builds a private <c>TaskGenericsUtil.TaskResultGetter&lt;T&gt;</c> by reflection; under AOT that instantiation exists only if
    /// something roots it, and when it does not the exception is thrown on an internal continuation nobody awaits. No reply frame
    /// is ever sent, so the page's promise never settles - a call that hangs rather than fails, which is why this scenario waits for
    /// the value itself instead of watching for an error.
    /// </summary>
    private static void JavaScriptCallWithValueTypeResultReturns(
        IServiceProvider services,
        int delay
    )
    {
        var window = OpenWindow(services, delay);

        try
        {
            InteropBridge.Reset();

            var webView = s_lastWebView;
            if (webView is null)
            {
                throw new InvalidOperationException(
                    "No browser was handed to BlazorWebViewInitialized, so the page side of the channel cannot be driven."
                );
            }

            // The channel appears when blazor.webview.js finishes starting; without this a fast machine could evaluate before DotNet exists.
            WaitFor(
                () =>
                    Evaluate(
                        webView,
                        "typeof DotNet !== 'undefined' && typeof DotNet.invokeMethodAsync === 'function'"
                    ) == "true",
                TimeSpan.FromSeconds(30),
                "the page to have a DotNet interop channel"
            );

            // The control first: arguments are fine when the answer is a reference type, so a failure here means something other
            // than the boxed-value-type path is wrong, and the message says which.
            var echo = CallBridge(webView, "EchoAsync", "'ping'");
            s_notes.Add($"reference-type reply: {echo}");
            if (echo != "OK \"echo ping\"")
            {
                throw new InvalidOperationException(
                    $"A JavaScript call returning a string did not come back as expected ({echo}), so the interop channel itself is at fault."
                );
            }

            // The regression: two arguments in, an int out. Before build/rd.xml rooted TaskResultGetter<int>, this never returned.
            var sum = CallBridge(webView, "SumAsync", "21, 21");
            s_notes.Add($"value-type reply: {sum}");
            if (sum != "OK 42")
            {
                throw new InvalidOperationException(
                    $"The page asked .NET to add 21 and 21 and did not get 42 back ({sum}). A call that never settles means the reply "
                        + "frame was never sent: check that every value type a [JSInvokable] method can return is rooted in build/rd.xml."
                );
            }

            // And again, to be sure it is a reliable answer rather than one that raced through on the first try.
            var repeat = CallBridge(webView, "SumAsync", "2, 40");
            if (repeat != "OK 42")
            {
                throw new InvalidOperationException(
                    $"The second value-type call did not come back either ({repeat})."
                );
            }

            window.Close();
            WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
        }
        finally
        {
            if (!window.IsDisposed)
            {
                window.Close();
                WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
            }
        }
    }

    /// <summary>
    /// Asks for a <c>[JSInvokable]</c> method on <see cref="InteropBridge"/> from the page's side and returns what JavaScript saw:
    /// <c>OK &lt;json&gt;</c>, <c>REJECT &lt;message&gt;</c>, or <c>&lt;never settled&gt;</c> after the wait ran out.
    /// </summary>
    /// <remarks>
    /// The outcome is parked in a page global and read back, because WebView2's own script completion reports the value an
    /// expression evaluates to and does NOT await a promise - reading that straight would report a pending call as an empty object,
    /// which looks exactly like a reply that arrived with nothing in it. Polling is what makes "never answered" observable at all.
    /// </remarks>
    private static string CallBridge(
        DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2> webView,
        string method,
        string arguments,
        int seconds = 20
    )
    {
        var slot = "__interop_" + method;
        var read = $"window['{slot}']";

        // A synchronous throw in the kickoff is a different fault from a reply that never arrives, and both look like silence from
        // here, so the page reports which one it was.
        void Kick() =>
            _ = Evaluate(
                webView,
                $"window['{slot}'] = 'PENDING'; try {{ DotNet.invokeMethodAsync('Win32BlazorWebViewAot.LifetimeTests', '{method}', {arguments})"
                    + $".then(v => window['{slot}'] = 'OK ' + JSON.stringify(v), "
                    + $"e => window['{slot}'] = 'REJECT ' + (e && (e.message || String(e)))); }} "
                    + $"catch (e) {{ window['{slot}'] = 'THREW ' + (e && (e.message || String(e))); }}",
                10
            );

        // Re-issued until it is answered, because `typeof DotNet !== 'undefined'` only says the script has loaded: a call made before
        // the connection completes is never sent and its promise is never settled. Retrying gets past that window without pretending
        // a reply that never comes is a readiness problem - the deadline below still has to be met.
        var outcome = "<never settled>";
        var attempts = 0;
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            attempts++;
            Kick();

            var round = Stopwatch.StartNew();
            while (round.Elapsed < TimeSpan.FromSeconds(2))
            {
                var reported = Evaluate(webView, read, 10);
                if (reported is not null && reported != "PENDING")
                {
                    outcome = reported;
                    break;
                }

                PumpOnce();
            }

            if (outcome != "<never settled>")
            {
                break;
            }
        }

        if (outcome == "<never settled>")
        {
            // Which half broke matters: nothing recorded here means the call never reached .NET, everything recorded means the
            // answer was computed and then lost on its way back to the page - which is exactly what a missing root does.
            s_notes.Add(
                $"{method} unanswered after {attempts} attempt(s) in {elapsed.Elapsed.TotalSeconds:N1}s. "
                    + $"Bridge saw: {(InteropBridge.Seen().Length == 0 ? "<nothing>" : string.Join(" | ", InteropBridge.Seen()))}"
            );
        }

        return outcome;
    }

    /// <summary>
    /// Runs script on the page and returns its result, pumping Win32 messages until the browser answers. WebView2 reports the value
    /// as JSON text, so a string comes back quoted and is decoded here once rather than in every caller.
    /// </summary>
    private static string? Evaluate(
        DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2> webView,
        string script,
        int seconds = 20
    )
    {
        var pending = WebView2.Utilities.ICoreWebView2Extensions.ExecuteScriptAsync(
            webView,
            script
        );
        var stopwatch = Stopwatch.StartNew();
        while (!pending.IsCompleted && stopwatch.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            PumpOnce();
        }

        if (!pending.IsCompleted)
        {
            throw new TimeoutException(
                $"Script on the page never finished after {stopwatch.Elapsed.TotalSeconds:N1}s, so whatever it awaited never settled: {script}"
            );
        }

        // WebView2 hands back the JSON encoding of the value: booleans and numbers as they are, strings quoted. Decoding it here
        // keeps every caller comparing against what JavaScript actually held.
        var reported = pending.Result;
        if (reported is { Length: >= 2 } && reported[0] == '"' && reported[^1] == '"')
        {
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<string>(reported);
            }
            catch (System.Text.Json.JsonException)
            {
                return reported[1..^1];
            }
        }

        return reported;
    }

    /// <summary>
    /// The browser switches a desktop application wants off (S4): password autosave, form autofill, swipe navigation, keyboard
    /// zoom and pinch zoom — plus the one it deliberately leaves on, the page's own script dialogs. They are read back off the live
    /// WebView rather than from the object the application configured, because a setting that never reaches the browser looks exactly
    /// like one that was never set. (On a runtime too old for a given switch the binding leaves it alone and reads back <c>false</c>,
    /// so the defaults half of this stays honest on an old browser while the flipped half would name the missing switch.)
    /// </summary>
    private static void HardeningSettingsReachTheWebView(IServiceProvider services, int delay)
    {
        // An application that configures nothing gets the desktop posture without having to know these exist.
        var window = OpenWindow(services, delay);
        ViewHardening applied;
        try
        {
            WaitFor(
                () => !s_hardening.IsEmpty,
                FromDelay(delay, 30),
                "the browser to report its settings"
            );
            applied = s_hardening.ToArray()[^1];
        }
        finally
        {
            window.Close();
            WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the first window to close");
        }

        var expected = new ViewHardening(
            PasswordAutosave: false,
            GeneralAutofill: false,
            SwipeNavigation: false,
            ZoomControl: false,
            PinchZoom: false,
            ScriptDialogs: true,
            HostObjects: false
        );

        s_notes.Add($"browser settings as applied: {applied}");
        if (applied != expected)
        {
            throw new InvalidOperationException(
                $"The default posture did not reach the browser. Expected {expected}, found {applied}."
            );
        }

        // Then the same knobs turned the other way by the application, which is what makes them settings instead of policy. The
        // options object is a per-application singleton, so writing it here is exactly what an app does at startup.
        var configured = services.GetRequiredService<WebView2Settings>();
        configured.IsPasswordAutosaveEnabled = true;
        configured.IsGeneralAutofillEnabled = true;
        configured.IsSwipeNavigationEnabled = true;
        configured.IsZoomControlEnabled = true;
        configured.IsPinchZoomEnabled = true;
        configured.AreDefaultScriptDialogsEnabled = false;
        configured.AreHostObjectsAllowed = true;

        var second = OpenWindow(services, delay);
        try
        {
            WaitFor(
                () => s_hardening.Count >= 2,
                FromDelay(delay, 30),
                "the second view's settings"
            );
            applied = s_hardening.ToArray()[^1];

            var overridden = new ViewHardening(
                PasswordAutosave: true,
                GeneralAutofill: true,
                SwipeNavigation: true,
                ZoomControl: true,
                PinchZoom: true,
                ScriptDialogs: false,
                HostObjects: true
            );

            s_notes.Add($"browser settings as overridden: {applied}");
            if (applied != overridden)
            {
                throw new InvalidOperationException(
                    $"An application's own choices did not reach the browser. Expected {overridden}, found {applied}."
                );
            }
        }
        finally
        {
            if (!second.IsDisposed)
            {
                second.Close();
                WaitFor(
                    () => second.IsDisposed,
                    TimeSpan.FromSeconds(30),
                    "the second window to close"
                );
            }
        }
    }

    /// <summary>
    /// D8: two windows on the same service provider get browser settings of their own. Scenario 41 covers one application-wide
    /// posture reaching a browser; this covers the other half — that changing it for one window changes nobody else's. Before the
    /// fix every view shared one mutable <see cref="WebView2Settings"/>, so there was nothing to differ: whichever window asked for
    /// password autosave first switched it on for the process, and a per-window handler had no settings object to write to at all.
    /// Both directions are asserted here — the window that configured itself gets its values, the window that configured nothing keeps
    /// the desktop posture, and the instance registered in DI is still untouched afterwards.
    /// </summary>
    private static void PerViewBrowserSettingsDoNotBleed(IServiceProvider services, int delay)
    {
        var defaults = new ViewHardening(
            PasswordAutosave: false,
            GeneralAutofill: false,
            SwipeNavigation: false,
            ZoomControl: false,
            PinchZoom: false,
            ScriptDialogs: true,
            HostObjects: false
        );

        // The first window opts out of two hardening switches for itself, the way an app would for a window that shows documents a
        // user might want to zoom or save a password in.
        var configured = OpenWindow(services, delay, initializing: e =>
        {
            e.Settings.IsPasswordAutosaveEnabled = true;
            e.Settings.IsZoomControlEnabled = true;
        });

        ViewHardening applied;
        try
        {
            WaitFor(() => !s_hardening.IsEmpty, FromDelay(delay, 30), "the first view's settings");
            applied = s_hardening.ToArray()[^1];
        }
        finally
        {
            configured.Close();
            WaitFor(
                () => configured.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the first window to close"
            );
        }

        var expected = new ViewHardening(
            PasswordAutosave: true,
            GeneralAutofill: false,
            SwipeNavigation: false,
            ZoomControl: true,
            PinchZoom: false,
            ScriptDialogs: true,
            HostObjects: false
        );

        s_notes.Add($"window A: {applied}");
        if (applied != expected)
        {
            throw new InvalidOperationException(
                $"A window's own browser settings did not reach its WebView. Expected {expected}, found {applied}."
            );
        }

        // The second window configures nothing, so it must get the posture every unconfigured window gets — not what the first one asked for.
        var plain = OpenWindow(services, delay);
        try
        {
            WaitFor(
                () => s_hardening.Count >= 2,
                FromDelay(delay, 30),
                "the second view's settings"
            );
            applied = s_hardening.ToArray()[^1];
        }
        finally
        {
            if (!plain.IsDisposed)
            {
                plain.Close();
                WaitFor(
                    () => plain.IsDisposed,
                    TimeSpan.FromSeconds(30),
                    "the second window to close"
                );
            }
        }

        s_notes.Add($"window B: {applied}");
        if (applied != defaults)
        {
            throw new InvalidOperationException(
                $"Another window's browser settings bled into this one. Expected the default posture {defaults}, found {applied}."
            );
        }

        // And the object the application registered is a template, not a thing views edit: had it been written, every later window in
        // the process — including windows from scenarios that have not run yet — would inherit these two switches.
        var template = services.GetRequiredService<WebView2Settings>();
        if (template.IsPasswordAutosaveEnabled || template.IsZoomControlEnabled)
        {
            throw new InvalidOperationException(
                $"A window wrote the shared settings instance (password autosave {template.IsPasswordAutosaveEnabled}, "
                    + $"zoom control {template.IsZoomControlEnabled}). Views must copy it, not edit it."
            );
        }
    }

    /// <summary>
    /// A page can ask for three things a browser answers with its own user interface: load somebody
    /// else's site in a frame, take a device or a location, save a file. An application window has none of
    /// that chrome — no address bar to show whose page a frame is, no bubble to ask about a camera, no
    /// shelf to say a download arrived — so all three are refused unless the view's own settings open them.
    /// Both directions are driven on a live browser, and what is asserted is the decision the browser saw:
    /// the harness registers a listener of its own after the library's and reads the arguments as they
    /// stand once the library has answered.
    /// </summary>
    private static void FramesPermissionsAndDownloadsAreRefusedByDefault(
        IServiceProvider services,
        int delay
    )
    {
        // A hostname this app does not own, mapped by Configure when the scenario asks for it.
        var frameUri = ForeignPageOrigin + "/win32aotblazor-frame-probe.html";

        // An application that configures nothing: every one of the three is refused.
        var refusals = AskForFramePermissionAndDownload(services, delay, frameUri, openThem: false);
        s_notes.Add($"default view: {refusals}");
        if (refusals != "frame=blocked, permission=denied, download=cancelled")
        {
            throw new InvalidOperationException(
                $"An unconfigured view let the page have something it should not. Expected frame=blocked, permission=denied, "
                    + $"download=cancelled, found {refusals}."
            );
        }

        // Then the same three opened for one window, which is what makes them settings rather than policy.
        var allowances = AskForFramePermissionAndDownload(
            services,
            delay,
            frameUri,
            openThem: true
        );
        s_notes.Add($"opened view: {allowances}");
        if (allowances != "frame=allowed, permission=granted, download=allowed")
        {
            throw new InvalidOperationException(
                $"A view that opened these three did not get them. Expected frame=allowed, permission=granted, download=allowed, "
                    + $"found {allowances}."
            );
        }

        // The instance registered in DI is a template: opening the three for one window must not open them for every later one.
        var template = services.GetRequiredService<WebView2Settings>();
        if (
            template.AllowedFrameOrigins.Count != 0
            || template.AllowPermissions
            || template.AllowDownloads
        )
        {
            throw new InvalidOperationException(
                $"A window wrote the shared settings instance ({template.AllowedFrameOrigins.Count} allowed frame origins, "
                    + $"permissions {template.AllowPermissions}, downloads {template.AllowDownloads}). Views must copy it, not edit it."
            );
        }
    }

    /// <summary>
    /// Opens a window, asks its page for a foreign frame, a permission and a download, and reports how
    /// the browser was left holding each one. With <paramref name="openThem"/> the view's own settings
    /// open all three before its first navigation.
    /// </summary>
    private static string AskForFramePermissionAndDownload(
        IServiceProvider services,
        int delay,
        string frameUri,
        bool openThem
    )
    {
        var viewsSeen = s_hardening.Count;

        // A browser profile of this attempt's own. Chromium remembers what an origin was denied and stops
        // asking the host about it, so a scenario that denies permissions on the harness's shared folder
        // would never see a request again after its first pass — and an application that grants them wants
        // the same answer whether or not somebody refused this page yesterday.
        var profile = Path.Combine(
            Path.GetTempPath(),
            "win32aotblazor-s87",
            Guid.NewGuid().ToString("N")
        );
        var window = OpenWindow(services, delay, foreignPageHost: true, initializing: e =>
        {
            e.UserDataFolder = profile;

            if (openThem)
            {
                e.Settings.AllowedFrameOrigins.Add(ForeignPageOrigin);
                e.Settings.AllowPermissions = true;
                e.Settings.AllowDownloads = true;
            }
        });

        // The browser of THIS view: the queue of settings reports only grows, so a count above the one
        // taken before the open means the newest webview is the window just opened.
        WaitFor(
            () => s_hardening.Count > viewsSeen && s_lastWebView is not null,
            FromDelay(delay, 60),
            "this view's browser"
        );
        var probe = new RequestProbe(s_lastWebView!);

        try
        {
            // The permission APIs exist only in a secure context. Asked from an insecure page no request is
            // ever raised, so this check is what keeps a green run from meaning "nothing was asked" instead
            // of "it was asked and refused".
            if (Evaluate(probe.WebView, "window.isSecureContext === true", 20) != "true")
            {
                throw new InvalidOperationException(
                    "The app's own page is not a secure context, so it cannot request any permission."
                );
            }

            // A frame the application never opened. It is hidden because a refused frame renders an error page inside the window.
            Evaluate(
                probe.WebView,
                "(() => { const f = document.createElement('iframe');"
                    + $" f.src = '{frameUri}'; f.style.display = 'none'; document.body.appendChild(f); return 'added'; }})()",
                20
            );

            // Location and notifications rather than camera or microphone: a granted device would start
            // capturing on the machine this test run belongs to, which no probe is entitled to do.
            Evaluate(
                probe.WebView,
                "(() => { try { navigator.geolocation.getCurrentPosition(() => {}, () => {}); } catch (e) {}"
                    + " try { if (window.Notification) { Notification.requestPermission(() => {}); } }"
                    + " catch (e) {} return 'asked'; })()",
                20
            );

            // A file the page saves through a blob URL, so nothing has to be served for it and no path on disk is involved.
            Evaluate(
                probe.WebView,
                "(() => { const url = URL.createObjectURL(new Blob(['probe'], { type: 'text/plain' }));"
                    + " const a = document.createElement('a'); a.href = url; a.download = 'win32aotblazor-probe.txt';"
                    + " document.body.appendChild(a); a.click(); return 'clicked'; })()",
                20
            );

            WaitFor(
                () => probe.Frames.Count > 0,
                TimeSpan.FromSeconds(45),
                "the frame request to be answered"
            );
            WaitFor(
                () => probe.Permissions.Count > 0,
                TimeSpan.FromSeconds(45),
                "a permission request to be answered"
            );
            WaitFor(
                () => probe.Downloads.Count > 0,
                TimeSpan.FromSeconds(45),
                "the download to be answered"
            );

            // Every request of that kind the view saw has to carry the same answer: a page asking twice
            // must not find the second one open.
            return $"frame={Distinct(probe.Frames)}, permission={Distinct(probe.Permissions)}, download={Distinct(probe.Downloads)}";
        }
        finally
        {
            // Unsubscribed while the browser is still alive: removing a handler from a closed one throws.
            probe.Dispose();
            window.Close();
            WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");

            // The profile is scratch. The browser process lets go of it a moment after the view closes, so this is best effort.
            try
            {
                Directory.Delete(profile, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The one answer a list holds, or the answers it holds — several is itself a finding.</summary>
    private static string Distinct(List<string> answers) =>
        answers.Distinct().Count() == 1 ? answers[0] : string.Join("+", answers);

    /// <summary>
    /// A second listener on the same browser, registered after the library's so that each request is read
    /// as the library left it. That is the decision the browser acts on; a log line would only say what
    /// was intended.
    /// </summary>
    private sealed class RequestProbe : IDisposable
    {
        private readonly WebView2.Utilities.CoreWebView2Events _events;

        internal RequestProbe(DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2> webView)
        {
            WebView = webView;
            _events = new WebView2.Utilities.CoreWebView2Events(webView);

            _events.FrameNavigationStarting += (_, e) =>
                Frames.Add(e.Cancel ? "blocked" : "allowed");
            _events.PermissionRequested += (_, e) =>
                Permissions.Add(
                    e.State switch
                    {
                        WebView2.COREWEBVIEW2_PERMISSION_STATE.COREWEBVIEW2_PERMISSION_STATE_DENY =>
                            "denied",
                        WebView2
                            .COREWEBVIEW2_PERMISSION_STATE
                            .COREWEBVIEW2_PERMISSION_STATE_ALLOW => "granted",
                        _ => e.State.ToString(),
                    }
                );
            _events.DownloadStarting += (_, e) =>
            {
                Downloads.Add(e.Cancel ? "cancelled" : "allowed");

                // A download the library let through is cancelled here: a probe must not leave a file in whoever's Downloads folder
                // WebView2 defaults to, and the decision under test has already been recorded above.
                if (!e.Cancel)
                {
                    e.Cancel = true;
                }
            };
        }

        internal DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2> WebView { get; }

        internal List<string> Frames { get; } = [];

        internal List<string> Permissions { get; } = [];

        internal List<string> Downloads { get; } = [];

        public void Dispose() => _events.Dispose();
    }

    /// <summary>
    /// How an attempt ended, for failure messages. A helper because only the task's aggregate carries an exception, and a
    /// cancelled task has none — which is precisely the outcome this scenario must be able to name.
    /// </summary>
    private static string OutcomeOf(Task task) =>
        task.IsCanceled
            ? "cancelled"
            : task.Exception?.GetBaseException().ToString() ?? "did not fail";

    /// <summary>
    /// Regression: the start task was cached whatever its outcome, so one cancellation or one fault made a view permanently
    /// unstartable — and left whatever the attempt had already built behind it. Both shapes are driven here: a token cancelled
    /// before any browser exists, and an application handler that throws once the browser does.
    /// </summary>
    private static void FailedStartCanBeRetried(IServiceProvider services, int delay)
    {
        // (a) The attempt was cancelled. Nothing of the browser's exists yet, so a retry has only the cached task to beat.
        var cancelled = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        try
        {
            Configure(cancelled.View, services, delay);
            cancelled.Show();

            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var firstAttempt = cancelled.View.StartWebViewAsync(cts.Token);
            WaitFor(
                () => firstAttempt.IsCompleted,
                TimeSpan.FromSeconds(60),
                "the cancelled attempt to settle"
            );
            if (firstAttempt.IsCompletedSuccessfully)
            {
                throw new InvalidOperationException(
                    "A start asked to stop before it began completed successfully, so the retry proves nothing."
                );
            }

            var retry = cancelled.View.StartWebViewAsync();
            WaitFor(
                () => retry.IsCompleted,
                TimeSpan.FromSeconds(90),
                "the start after a cancellation to settle"
            );
            if (!retry.IsCompletedSuccessfully)
            {
                throw new InvalidOperationException(
                    $"A view whose start was cancelled can never start again: {OutcomeOf(retry)}."
                );
            }

            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(60),
                "the retried app to render"
            );
        }
        finally
        {
            cancelled.Close();
            WaitFor(
                () => cancelled.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the cancelled window to close"
            );
        }

        // (b) The attempt faulted with a browser already created — the hard case: the retry has to find that browser gone.
        var window = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        try
        {
            Configure(window.View, services, delay);

            // The app's own initialized handler fails once. It runs after the browser and its controller exist, which is
            // exactly the half-built state a retry must not collide with.
            var initializations = 0;
            window.View.BlazorWebViewInitialized += (_, _) =>
            {
                if (Interlocked.Increment(ref initializations) == 1)
                {
                    throw new InvalidOperationException(
                        "Deliberate failure inside the first start attempt."
                    );
                }
            };

            window.Show();
            var faulted = window.View.StartWebViewAsync();
            WaitFor(
                () => faulted.IsCompleted,
                TimeSpan.FromSeconds(90),
                "the failing attempt to settle"
            );
            if (
                faulted.Exception?.GetBaseException()
                is not InvalidOperationException
                {
                    Message: "Deliberate failure inside the first start attempt."
                }
            )
            {
                throw new InvalidOperationException(
                    $"The injected handler failure did not fault the start: {OutcomeOf(faulted)}."
                );
            }

            // A failed attempt must also give up its claim on the configuration, or an app cannot fix what went wrong.
            try
            {
                window.View.HostPage = @"wwwroot\index.html";
            }
            catch (InvalidOperationException exception)
            {
                throw new InvalidOperationException(
                    $"A view whose start failed still treats itself as started: {exception.Message}"
                );
            }

            var second = window.View.StartWebViewAsync();
            WaitFor(
                () => second.IsCompleted,
                TimeSpan.FromSeconds(90),
                "the start after a faulted attempt to settle"
            );
            if (!second.IsCompletedSuccessfully)
            {
                throw new InvalidOperationException(
                    $"A view whose first start faulted with a browser already created can never start again: {OutcomeOf(second)}."
                );
            }

            if (initializations != 2)
            {
                throw new InvalidOperationException(
                    $"The retry initialized the browser on attempt {initializations}; expected a second, freshly created one."
                );
            }

            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(60),
                "the retried app to render"
            );
        }
        finally
        {
            window.Close();
            WaitFor(
                () => window.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the retried window to close"
            );
        }
    }

    /// <summary>
    /// Regression: a start whose token was cancelled while it waited for a shared environment kept waiting, because the token was read at
    /// one point only. Stopping must return promptly, leave nothing of the attempt attached, and leave the creation running so a later view
    /// shares it. The scenario controls when the environment exists, so the wait is what is under test rather than WebView2 timing.
    /// </summary>
    private static void StopWaitingForASharedEnvironment(int delay)
    {
        var environmentsCreated = 0;
        var handover =
            new TaskCompletionSource<DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2Environment>>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );

        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Error));
        services
            .AddWin32BlazorWebViewAot()
            .UseSharedCoreWebView2Environment(
                (_, _) =>
                {
                    Interlocked.Increment(ref environmentsCreated);
                    return new ValueTask<DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2Environment>>(
                        handover.Task
                    );
                }
            );

        using var provider = services.BuildServiceProvider();

        var stoppingView = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        var otherView = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };

        try
        {
            Configure(stoppingView.View, provider, delay);
            stoppingView.Show();

            using var cancellation = new CancellationTokenSource();
            var starting = stoppingView.View.StartWebViewAsync(cancellation.Token);
            Pump.For(TimeSpan.FromMilliseconds(500));

            if (Volatile.Read(ref environmentsCreated) != 1)
            {
                throw new InvalidOperationException(
                    $"The start never reached the shared creation ({environmentsCreated} calls)."
                );
            }

            cancellation.Cancel();
            WaitFor(
                () => starting.IsCompleted,
                TimeSpan.FromSeconds(15),
                "the stopped start to settle"
            );

            if (!starting.IsCanceled)
            {
                throw new InvalidOperationException(
                    $"Cancelling did not stop the wait for the shared environment: {OutcomeOf(starting)}."
                );
            }

            if (stoppingView.View.Controller is not null)
            {
                throw new InvalidOperationException(
                    "The stopped attempt left a browser controller attached to its window."
                );
            }

            // Created only now: the WebView2 loader is loaded by a start attempt, and calling into it before that fails with
            // DllNotFoundException. What matters above is a caller ending its wait, not how long creation takes.
            var environmentCreation =
                WebView2.Functions.CreateCoreWebView2EnvironmentWithOptionsAsync(null, null, null)!;
            WaitFor(
                () => environmentCreation.IsCompleted,
                TimeSpan.FromSeconds(60),
                "the environment to be created"
            );

            if (environmentCreation.Result is not { } environment)
            {
                throw new InvalidOperationException(
                    "WebView2 returned no environment to hand over."
                );
            }

            handover.SetResult(environment);

            var retry = stoppingView.View.StartWebViewAsync();
            WaitFor(
                () => retry.IsCompleted,
                TimeSpan.FromSeconds(90),
                "the start after the stopped wait to settle"
            );
            if (!retry.IsCompletedSuccessfully || stoppingView.View.Controller is null)
            {
                throw new InvalidOperationException(
                    $"A view whose start stopped at the shared creation cannot start again: {OutcomeOf(retry)}."
                );
            }

            // The creation ran on through that wait, so the second view takes the same environment instead of starting a second one.
            Configure(otherView.View, provider, delay);
            otherView.Show();

            var otherStart = otherView.View.StartWebViewAsync();
            WaitFor(
                () => otherStart.IsCompleted,
                TimeSpan.FromSeconds(90),
                "the view that kept waiting to start"
            );
            if (!otherStart.IsCompletedSuccessfully || otherView.View.Controller is null)
            {
                throw new InvalidOperationException(
                    $"The view that kept waiting never got the environment: {OutcomeOf(otherStart)}."
                );
            }

            if (Volatile.Read(ref environmentsCreated) != 1)
            {
                throw new InvalidOperationException(
                    $"Expected one shared environment, created {environmentsCreated}."
                );
            }
        }
        finally
        {
            stoppingView.Close();
            otherView.Close();
            WaitFor(
                () => stoppingView.IsDisposed && otherView.IsDisposed,
                TimeSpan.FromSeconds(60),
                "both windows to close"
            );
        }
    }

    // The origin the app is served from, and a host nobody can resolve (RFC 6761 reserves .invalid), used by
    // ForeignRequestsStayOutOfOurHandler to tell the two halves of that scenario apart.
    private const string AppOriginHost = "0.0.0.1";
    private const string ForeignProbeHost = "win32aotblazor-d4probe.invalid";

    /// <summary>
    /// A borderless window needs a WinRT dispatcher queue on its thread, and that queue deliberately outlives the windows that asked for
    /// it. Releasing it with the last window crashes: CoreMessaging completes a dispatcher shutdown asynchronously, from its own window
    /// procedure, so the deferred completion runs against a controller we already let go — an access violation inside native code that no
    /// catch block can reach. Pinning "it survives" is what keeps a future leak fix from
    /// rediscovering that. The second half confirms the next window renders on the queue this thread still holds.
    /// </summary>
    private static void DispatcherQueueOutlivesItsWindows(IServiceProvider services, int delay)
    {
        var first = OpenWindow(services, delay);

        try
        {
            WaitFor(
                () => CompositionTarget.HoldsDispatcherQueueOnCurrentThread,
                TimeSpan.FromSeconds(30),
                "this thread to hold a dispatcher queue while its window is open"
            );

            first.Close();
            WaitFor(() => first.IsDisposed, TimeSpan.FromSeconds(30), "the first window to close");

            if (!CompositionTarget.HoldsDispatcherQueueOnCurrentThread)
            {
                throw new InvalidOperationException(
                    "Closing the last composition tree released the thread's dispatcher queue. CoreMessaging finishes a dispatcher "
                        + "shutdown asynchronously and delivers DispatcherQueue::CompleteShutdown from its own window procedure, so releasing "
                        + "the controller while this thread keeps pumping lets that completion run against freed memory: an access violation "
                        + "inside CoreMessaging that no catch block can reach."
                );
            }

            s_notes.Add("queue still held after the first window closed: True");

            // The next window reuses the queue this thread already holds; rendering proves the compositor activated against it
            // instead of failing with "the caller must initialize DispatcherQueue on this thread".
            var startedBefore = BackgroundWorkState.Started;
            var second = OpenWindow(services, delay);

            try
            {
                if (!CompositionTarget.HoldsDispatcherQueueOnCurrentThread)
                {
                    throw new InvalidOperationException(
                        "Reopening a window lost the thread's dispatcher queue."
                    );
                }

                WaitFor(
                    () => BackgroundWorkState.Started > startedBefore,
                    TimeSpan.FromSeconds(60),
                    "the reopened app to render"
                );
            }
            finally
            {
                if (!second.IsDisposed)
                {
                    second.Close();
                    WaitFor(
                        () => second.IsDisposed,
                        TimeSpan.FromSeconds(30),
                        "the reopened window to close"
                    );
                }
            }
        }
        finally
        {
            if (!first.IsDisposed)
            {
                first.Close();
                WaitFor(
                    () => first.IsDisposed,
                    TimeSpan.FromSeconds(30),
                    "the first window to close"
                );
            }
        }
    }

    /// <summary>
    /// A page that asks for something belonging to somebody else must not drag this library into the answer. The browser is told to
    /// route only the application's own origin here, so a foreign request never crosses into managed code at all: no callback, no
    /// log line about content we were never going to supply. The app's own content still has to come from us, which is what the
    /// positive half of this checks — otherwise "we saw nothing" would also be true of a handler that stopped serving entirely.
    /// </summary>
    private static void ForeignRequestsStayOutOfOurHandler(IServiceProvider unused, int delay)
    {
        // This scenario reads the handler's own log lines, so it needs its own logger at Debug: the shared provider filters those
        // out before they reach anyone, and a capture that cannot see the message proves nothing about whether it was sent.
        var seen = new ConcurrentQueue<string>();
        var viewServices = new ServiceCollection();
        viewServices.AddWin32BlazorWebViewAot();
        viewServices.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Debug);
            builder.AddProvider(new CapturingLoggerProvider(seen, LogLevel.Debug));
        });

        using var provider = viewServices.BuildServiceProvider();
        var window = OpenWindow(provider, delay);

        try
        {
            var webView = s_lastWebView
                ?? throw new InvalidOperationException(
                    "No browser was handed to BlazorWebViewInitialized, so the page cannot be asked for anything."
                );

            // The page is ours and its interop channel is up, which means every byte of it came through this library's handler.
            WaitFor(
                () =>
                    Evaluate(
                        webView,
                        "typeof DotNet !== 'undefined' && typeof DotNet.invokeMethodAsync === 'function'"
                    ) == "true",
                TimeSpan.FromSeconds(30),
                "the page to have a DotNet interop channel"
            );

            // The control: the same logger has to be able to see requests for the application's own origin. Without this, an empty
            // queue below could mean "nothing was intercepted" or merely "nothing was captured".
            if (!seen.Any(line => line.Contains(AppOriginHost, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException(
                    $"The capturing logger saw no request for the application's own origin ({AppOriginHost}), so it cannot prove anything "
                        + $"about requests for other origins. Lines captured: {seen.Count}."
                );
            }

            // A name under .invalid, which RFC 6761 reserves and no resolver can answer: whatever the browser does next, the only
            // question here is whether this library was consulted on the way out.
            Evaluate(
                webView,
                $"void fetch('https://{ForeignProbeHost}/probe.png').catch(() => 'refused'); 'started'"
            );
            Pump.For(TimeSpan.FromSeconds(5));

            var foreign = seen.Where(line =>
                    line.Contains(ForeignProbeHost, StringComparison.Ordinal)
                )
                .ToList();
            s_notes.Add(
                $"{seen.Count} log lines captured, {foreign.Count} mention the foreign host"
            );
            if (foreign.Count > 0)
            {
                throw new InvalidOperationException(
                    $"A request for {ForeignProbeHost} reached this library ({foreign.Count} log lines, first: {foreign[0]}). The browser "
                        + "should only be asking the application's handler about its own origin; every other request belongs to the network."
                );
            }

            // And the app is still healthy after being asked for something foreign — a handler that threw on the way would show up here.
            if (Evaluate(webView, "document.body.innerText.length > 0") != "true")
            {
                throw new InvalidOperationException(
                    "The page has no visible text any more, so serving broke somewhere."
                );
            }

            window.Close();
            WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
        }
        finally
        {
            if (!window.IsDisposed)
            {
                window.Close();
                WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
            }
        }
    }

    /// <summary>
    /// A window that is only shown has to fill itself: no application code called start, so the first pump must bring up the browser
    /// and render the page. This is the shape the documentation shows — <c>Show()</c>, then <c>Run()</c>.
    /// </summary>
    private static void ShownWindowStartsWithoutAnExplicitCall(IServiceProvider services, int delay)
    {
        var window = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        try
        {
            Configure(window.View, services, delay);
            window.Show();

            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "the shown window to start its page on its own"
            );
            if (!window.View.StartRequested)
            {
                throw new InvalidOperationException(
                    "The page rendered although no start was ever requested."
                );
            }
        }
        finally
        {
            window.Close();
            WaitFor(
                () => window.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the auto-started window to close"
            );
        }
    }

    /// <summary>
    /// Opting out has to mean something: a window with <c>AutoStartWebView = false</c> stays dark until the application starts it, and
    /// starting it by hand is one attempt, not two. The second half pins the boundary the other way — a view hosted on a plain
    /// <see cref="Win32Window"/> owns its own pumping and must never gain a hidden start.
    /// </summary>
    private static void AutoStartCanBeTurnedOff(IServiceProvider services, int delay)
    {
        var window = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
            AutoStartWebView = false,
        };
        var initializations = 0;
        try
        {
            Configure(window.View, services, delay);
            window.View.BlazorWebViewInitialized += (_, _) =>
                Interlocked.Increment(ref initializations);
            window.Show();

            // Long enough that the first pump has certainly run: if auto-start were happening, it would have happened by now.
            Pump.For(TimeSpan.FromSeconds(2));
            if (window.View.StartRequested || BackgroundWorkState.Started != 0)
            {
                throw new InvalidOperationException(
                    $"AutoStartWebView = false was ignored: requested {window.View.StartRequested}, page work {BackgroundWorkState.Started}."
                );
            }

            var start = window.StartWebViewAsync();
            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "the hand-started window to render"
            );
            if (!start.IsCompletedSuccessfully || !window.View.StartRequested)
            {
                throw new InvalidOperationException(
                    $"The start the application asked for did not run: {OutcomeOf(start)}."
                );
            }

            if (Interlocked.CompareExchange(ref initializations, 0, 0) != 1)
            {
                throw new InvalidOperationException(
                    $"Expected exactly one browser initialization for a hand-started window, got {initializations} — auto-start ran as well."
                );
            }
        }
        finally
        {
            window.Close();
            WaitFor(
                () => window.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the opted-out window to close"
            );
        }

        // The advanced host: a bare window with the view placed on it by hand. Nothing here may start itself.
        var plain = new Win32Window("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        try
        {
            var view = new BlazorWebView(plain);
            Configure(view, services, delay);
            plain.Show();

            Pump.For(TimeSpan.FromSeconds(2));
            if (view.StartRequested)
            {
                throw new InvalidOperationException(
                    "A view on a plain Win32Window started itself. Auto-start belongs to BlazorWebViewWindow; a host that pumps its own "
                        + "messages has to keep deciding when its page begins."
                );
            }
        }
        finally
        {
            plain.Close();
            WaitFor(
                () => plain.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the plain host window to close"
            );
        }
    }

    /// <summary>
    /// The case a one-time sweep at the start of <c>Run()</c> would miss: a second window opened while the loop is already turning,
    /// from a menu command or a call out of JavaScript. It must fill itself too.
    /// </summary>
    private static void WindowOpenedWhilePumpingStartsItself(IServiceProvider services, int delay)
    {
        var first = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        try
        {
            Configure(first.View, services, delay);
            first.Show();
            var opened = first.StartWebViewAsync();
            WaitFor(
                () => BackgroundWorkState.Started >= 1,
                TimeSpan.FromSeconds(90),
                "the first window to render"
            );
            if (!opened.IsCompletedSuccessfully)
            {
                throw new InvalidOperationException(
                    $"The explicitly started window did not come up: {OutcomeOf(opened)}."
                );
            }

            // The loop is provably live at this point, so anything the second window needs must arrive through it.
            var later = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
            {
                QuitOnDestroy = false,
            };
            try
            {
                Configure(later.View, services, delay);
                later.Show();
                WaitFor(
                    () => BackgroundWorkState.Started >= 2,
                    TimeSpan.FromSeconds(90),
                    "the window opened mid-loop to start its page"
                );
            }
            finally
            {
                if (!later.IsDisposed)
                {
                    later.Close();
                    WaitFor(
                        () => later.IsDisposed,
                        TimeSpan.FromSeconds(30),
                        "the mid-loop window to close"
                    );
                }
            }
        }
        finally
        {
            first.Close();
            WaitFor(() => first.IsDisposed, TimeSpan.FromSeconds(30), "the first window to close");
        }
    }

    /// <summary>
    /// Two windows shown before anything pumps: each one starts at its own first pump and renders into its own view, so neither
    /// waits for a loop that began before it existed.
    /// </summary>
    private static void TwoWindowsShownBeforePumpingBothStart(IServiceProvider services, int delay)
    {
        var left = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        var right = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        try
        {
            Configure(left.View, services, delay);
            left.Show();
            Configure(right.View, services, delay);
            right.Show();

            WaitFor(
                () => BackgroundWorkState.Started >= 2,
                TimeSpan.FromSeconds(120),
                "both shown windows to start their pages"
            );
            if (!left.View.StartRequested || !right.View.StartRequested)
            {
                throw new InvalidOperationException(
                    $"Only one window started itself: left {left.View.StartRequested}, right {right.View.StartRequested}."
                );
            }
        }
        finally
        {
            left.Close();
            right.Close();
            WaitFor(
                () => left.IsDisposed && right.IsDisposed,
                TimeSpan.FromSeconds(30),
                "both windows to close"
            );
        }
    }

    /// <summary>
    /// When the library starts a page for the application, nobody holds the task — so a failure must arrive through
    /// <see cref="BlazorWebView.UnhandledException"/> exactly once. Twice would mean two watchers on one start; zero times would mean
    /// the faulted task is simply dropped, which in an application is a window that stays blank with nothing to go on.
    /// </summary>
    private static void AutoStartFailureIsReportedOnce(IServiceProvider services, int delay)
    {
        const string Marker = "Deliberate auto-start failure.";

        var window = new BlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        var reported = new List<Exception>();
        EventHandler<BlazorWebViewUnhandledExceptionEventArgs> watch = (_, args) =>
        {
            lock (reported)
            {
                reported.Add(args.Exception);
            }

            args.Handled = true;
        };

        try
        {
            Configure(window.View, services, delay);
            window.View.UnhandledException += watch;

            // The app's own handler fails after the browser exists — the same half-built state scenario 38 injects, only now nobody is
            // holding the start that runs into it.
            window.View.BlazorWebViewInitialized += (_, _) =>
                throw new InvalidOperationException(Marker);

            window.Show();

            WaitFor(
                () =>
                {
                    lock (reported)
                    {
                        return reported.Count >= 1;
                    }
                },
                TimeSpan.FromSeconds(90),
                "a failed auto-start to reach the application's unhandled-failure handler"
            );

            // Room for a second report, if one were coming.
            Pump.For(TimeSpan.FromMilliseconds(500));

            lock (reported)
            {
                if (reported.Count != 1)
                {
                    throw new InvalidOperationException(
                        $"Expected exactly one unhandled report for a failed auto-start, got {reported.Count}."
                    );
                }

                if (!reported[0].Message.Contains(Marker, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"The report did not carry the injected failure: {reported[0]}"
                    );
                }
            }

            // The other half of the same fact: this failure was claimed by a subscriber, so nothing about it belongs on a detached
            // path — one reaching the collector below would mean a second copy was promoted as well.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Pump.For(TimeSpan.FromMilliseconds(250));
            if (UnobservedContains(Marker))
            {
                throw new InvalidOperationException(
                    "The failed auto-start also raised an unobserved task exception, so a shipped application would crash on it."
                );
            }

            // The harness watches every view's failures as fatal; this one is the scenario's own expectation, not a leak.
            AcknowledgeExpectedReports(Marker);
        }
        finally
        {
            window.View.UnhandledException -= watch;
            window.Close();
            WaitFor(
                () => window.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the window whose auto-start failed to close"
            );
        }
    }

    // Scenario 76's layout: a host page inside the site root, one asset beside it, and a file with the same
    // name at the site root. The two copies hold different text, so a request answered from the wrong folder
    // shows up in the response body.
    private const string NestedHostPage = @"wwwroot\admin\index.html";
    private const string NestedTitle = "Win32BlazorWebViewAot nested host page";
    private const string FolderProbeName = "scenario-76-folder-probe.txt";
    private const string NestedFolderText = "served from admin";
    private const string RootFolderText = "served from the content root";

    /// <summary>
    /// A window whose host page is stored inside the site root opens on that page. The first document request
    /// carries no path, so it is served from the host page's path within the content root. While that path was
    /// only a file name, a window pointed at <c>wwwroot/admin/index.html</c> opened on the file at the site root:
    /// in development Microsoft's static web assets manifest is checked before any provider this library passes,
    /// and in a publish the content inside the assembly is named by site path.
    /// </summary>
    private static void NestedHostPageServesItsOwnFolder(IServiceProvider services, int delay)
    {
        var window = new BorderlessBlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };

        // No root components: this checks which folder serves a request, not the component channel. The
        // unhandled-exception capture below is kept, because an exception that reaches the host still fails
        // the scenario.
        window.View.HostPage = NestedHostPage;
        window.View.Services = services;
        window.View.BlazorWebViewInitialized += (_, e) => s_lastWebView = e.WebView;
        window.View.UnhandledException += (_, e) =>
        {
            s_fatal.Enqueue(
                $"UnhandledException: {e.Exception.GetType().Name}: {e.Exception.Message}"
            );
            e.Handled = true;
        };

        window.Show();

        var start = window.View.StartWebViewAsync();
        WaitFor(() => start.IsCompleted, TimeSpan.FromSeconds(90), "the nested host page to start");
        if (start.IsFaulted)
        {
            throw start.Exception!.GetBaseException();
        }

        try
        {
            var webView = RequireWebView();

            // The document that opened first. A wrong content root shows up as the site root page's title.
            string? title = null;
            var opened = Stopwatch.StartNew();
            while (
                !string.Equals(
                    title = Evaluate(webView, "document.title"),
                    NestedTitle,
                    StringComparison.Ordinal
                )
                && opened.Elapsed < TimeSpan.FromSeconds(15)
            )
            {
                Pump.For(TimeSpan.FromMilliseconds(200));
            }

            if (!string.Equals(title, NestedTitle, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The window opened on '{title}' at {Evaluate(webView, "location.href")} instead of the nested page "
                        + $"'{NestedTitle}', so navigating to '/' did not serve '{NestedHostPage}'."
                );
            }

            // The same document requested by its full path from the site root. In a publish this is served
            // from inside the assembly.
            var nested = FetchProbe(webView, "admin/index.html", rangeHeader: null, ProbeBody.Full);
            if (
                !nested.StartsWith("200|", StringComparison.Ordinal)
                || !nested.Contains("nested-host-page-marker", StringComparison.Ordinal)
            )
            {
                throw new InvalidOperationException(
                    $"'admin/index.html' did not return the nested page's bytes. Expected status 200 and the "
                        + $"'nested-host-page-marker' element; got: {Head(nested)}"
                );
            }

            // An asset beside the host page, requested by its full path. A different file with the same name
            // exists at the site root.
            var nestedAsset = FetchProbe(
                webView,
                "admin/" + FolderProbeName,
                rangeHeader: null,
                ProbeBody.Full
            );
            if (!nestedAsset.EndsWith("|" + NestedFolderText, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"'admin/{FolderProbeName}' returned '{Head(nestedAsset)}'; expected the copy beside the host page "
                        + $"('{NestedFolderText}')."
                );
            }

            // A bare file name resolves at the site root, as it does for any web page.
            var rootAsset = FetchProbe(webView, FolderProbeName, rangeHeader: null, ProbeBody.Full);
            if (!rootAsset.EndsWith("|" + RootFolderText, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"'{FolderProbeName}' returned '{Head(rootAsset)}'; a bare name should resolve at the site root "
                        + $"('{RootFolderText}'), not the host page's folder ('{NestedFolderText}')."
                );
            }

            s_notes.Add(
                $"nested host page: '/' opened wwwroot/admin/index.html; 'admin/{FolderProbeName}' served from that folder "
                    + $"and the bare name still resolved at the site root"
            );
        }
        finally
        {
            window.Close();
            WaitFor(
                () => window.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the nested-page window to close"
            );
        }
    }

    /// <summary>Shortens a response body so a failure message stays readable instead of logging a whole page.</summary>
    private static string Head(string value) => value.Length <= 200 ? value : value[..200] + " […]";
}
