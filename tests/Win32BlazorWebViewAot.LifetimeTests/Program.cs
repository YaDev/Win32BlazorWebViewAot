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
using WebView2;
using WebView2.Utilities;
using Win32BlazorWebViewAot;
using Functions = DirectN.Functions;
using HWND = DirectN.HWND;
using PEEK_MESSAGE_REMOVE_TYPE = DirectN.PEEK_MESSAGE_REMOVE_TYPE;
using POINT = DirectN.POINT;
using SET_WINDOW_POS_FLAGS = DirectN.SET_WINDOW_POS_FLAGS;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// The lifetime harness: seventy-six scenarios driven against real windows and a real WebView2 runtime. A scenario fails
/// when it throws, when an exception reaches a view's unhandled-exception handler (that means something escaped, which is
/// what would crash a real app), or when work that must finish never finishes.
/// </summary>
/// <remarks>
/// This file holds the runner and its shared services. The scenarios live in themed partial-class files —
/// <c>Scenarios.Shutdown.cs</c>, <c>Scenarios.Input.cs</c>, <c>Scenarios.FailureReporting.cs</c>, <c>Scenarios.Chrome.cs</c>,
/// <c>Scenarios.Queue.cs</c>, <c>Scenarios.WebView.cs</c>, <c>Scenarios.DragDrop.cs</c>, <c>Scenarios.Resources.cs</c>,
/// <c>Scenarios.Creation.cs</c> — and raw Win32 interop plus shared
/// window-probing helpers live in <c>Scenarios.NativeInterop.cs</c>. Register a new scenario here, but put its body in the
/// file for its category.
/// </remarks>
/// <remarks>
/// Usage: <c>Win32BlazorWebViewAot.LifetimeTests [delayMs] [--hold ms] [--only substring] [--verbose]</c>, or
/// <c>--crash-probe mode</c>. Exit code 0 = all pass. <c>--crash-probe</c> does not run scenarios: it queues work that
/// throws and pumps, so the exit code answers whether a failure nobody claims ends the process (see scenario 17). Modes:
/// <c>promote</c>, <c>suppress</c>, <c>teardown-complete</c>, <c>teardown-announced</c>, <c>policy-failfast</c>,
/// <c>policy-exitprocess</c>, <c>policy-ignore</c>, <c>process-exit-dispatch</c> (scenarios 88 and 89).
/// The scenarios run on one STA thread and pump Win32 messages themselves (<see cref="Pump"/>), because the library's own
/// callbacks — WebView2 completion, queued work — are delivered by that loop. Nothing here may block the thread.
/// </remarks>
internal static partial class Program
{
    private static readonly ConcurrentQueue<string> s_fatal = new();
    private static readonly ConcurrentQueue<string> s_unobserved = new();

    private static readonly ConcurrentQueue<string> s_logged = new();
    private static readonly ConcurrentQueue<string> s_urlLoading = new();

    /// <summary>
    /// The browser settings the newest view ended up with, read back off the live WebView rather than trusted from the object the
    /// application configured — scenario 41 is about whether they arrive at all.
    /// </summary>
    private static readonly ConcurrentQueue<ViewHardening> s_hardening = new();

    private static readonly List<string> s_notes = [];

    /// <param name="PasswordAutosave">Whether the browser may offer to save passwords typed into the page.</param>
    /// <param name="GeneralAutofill">Whether form values may be autofilled from the browser profile.</param>
    /// <param name="SwipeNavigation">Whether swipe gestures navigate back and forward.</param>
    /// <param name="ZoomControl">Whether keyboard zoom works.</param>
    /// <param name="PinchZoom">Whether a pinch gesture zooms the page.</param>
    /// <param name="ScriptDialogs">Whether the page may raise <c>alert</c>, <c>confirm</c> and <c>prompt</c>.</param>
    /// <param name="HostObjects">Whether page script can reach objects the application registered.</param>
    private sealed record ViewHardening(
        bool PasswordAutosave,
        bool GeneralAutofill,
        bool SwipeNavigation,
        bool ZoomControl,
        bool PinchZoom,
        bool ScriptDialogs,
        bool HostObjects
    );

    private static bool s_verbose;
    private static TimeSpan s_hold = TimeSpan.FromMilliseconds(1200);

    // Scenario 44 calls InteropBridge from JavaScript only, so nothing here references it and the trimmer would take it away.
    [System.Diagnostics.CodeAnalysis.DynamicDependency(
        System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods,
        typeof(InteropBridge)
    )]
    [STAThread]
    private static int Main(string[] args)
    {
        var delay = args.Length > 0 && int.TryParse(args[0], out var parsed) ? parsed : 3000;
        s_verbose = Array.IndexOf(args, "--verbose") >= 0;
        var holdIndex = Array.IndexOf(args, "--hold");
        if (
            holdIndex >= 0
            && holdIndex + 1 < args.Length
            && int.TryParse(args[holdIndex + 1], out var hold)
        )
        {
            s_hold = TimeSpan.FromMilliseconds(hold);
        }

        // Set before the handlers below: a probe run must not execute the scenario list.
        var crashProbe = GetOptionValue(args, "--crash-probe");

        var only = GetOptionValue(args, "--only");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            // The process dies after this handler runs, so print immediately rather than queueing.
            Console.WriteLine($"FATAL AppDomain.UnhandledException: {e.ExceptionObject}");
            Console.Out.Flush();
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            s_unobserved.Enqueue(e.Exception.GetBaseException().Message);
            e.SetObserved();
        };

        // The AppDomain handler above is deliberately installed first: in probe mode it is the evidence that the runtime's
        // unhandled path ran before termination.
        if (crashProbe is not null)
        {
            return RunCrashProbe(crashProbe);
        }

        var scenarios = new (string Name, Action<IServiceProvider, int> Run)[]
        {
            ("1a Close window while a component runs async work", (sp, ms) =>
                CloseDuringAsyncWork(sp, ms, throwException: false)
            ),
            ("1b Close window while a component runs async work that fails", (sp, ms) =>
                CloseDuringAsyncWork(sp, ms, throwException: true)
            ),
            ("2  Close window while a component awaits JavaScript interop", (sp, ms) =>
                CloseDuringJsInterop(sp, ms)
            ),
            ("3  Close window while WebView2 is still initializing", (sp, ms) =>
                CloseDuringInitialization(sp, ms)
            ),
            ("4  Close window during initial navigation", (sp, ms) =>
                CloseDuringNavigation(sp, ms)
            ),
            ("5  Dispose the view before the HWND is destroyed", (sp, ms) =>
                DisposeViewBeforeWindow(sp, ms)
            ),
            ("6  Dispose twice (view and window)", (sp, ms) => DisposeTwice(sp, ms)),
            ("7  Close multiple windows on one UI thread", (sp, ms) =>
                CloseMultipleWindows(sp, ms, count: 4)
            ),
            ("8  Close windows that share one WebView2 environment", (sp, ms) =>
                CloseSharedEnvironment(ms)
            ),
            ("9  Simulate a WebView2 browser process crash", (sp, ms) =>
                BrowserProcessCrash(sp, ms)
            ),
            ("10a Dispatcher work issued during shutdown", (sp, ms) =>
                DispatcherWorkDuringShutdown(sp, ms)
            ),
            ("11 Real mouse click reaches the Blazor page", (sp, ms) => ClickReachesPage(sp, ms)),
            ("12 Dragging the window edge resizes it", (sp, ms) => EdgeDragResizesWindow(sp, ms)),
            ("13 Dragging the caption strip moves the window", (sp, ms) =>
                CaptionDragMovesWindow(sp, ms)
            ),
            ("14 Native title bar window resizes from its frame", (sp, ms) =>
                NativeFrameDragResizesWindow(sp, ms)
            ),
            ("15 A message handler that throws does not kill the process", (sp, ms) =>
                ThrowingMessageHandlerIsReported(sp, ms)
            ),
            ("16 A queue subscriber that throws does not kill the process", (sp, ms) =>
                ThrowingQueueSubscriberIsReported(sp, ms)
            ),
            ("17 Marking a reported failure handled keeps it out of the unhandled path", (sp, ms) =>
                HandledFlagControlsPromotion(sp, ms)
            ),
            (
                "18 A new-window request for a non-browser scheme is refused, not shell-executed",
                (sp, ms) => NewWindowSchemeAllowList(sp, ms)
            ),
            ("19 A queue whose window class name was taken still runs its own work", (sp, ms) =>
                QueueOnRecycledThreadIdRunsWork(sp, ms)
            ),
            (
                "20 An owned WebView2 environment is released on close; a shared one survives",
                (sp, ms) => OwnedEnvironmentReleasedOnClose(sp, ms)
            ),
            ("21 Clearing root components unmounts the mounted components", (sp, ms) =>
                ClearRootComponentsUnmounts(sp, ms)
            ),
            ("22 A navigation to a foreign scheme stays out of the WebView", (sp, ms) =>
                ForeignSchemeNavigationStaysOutOfWebView(sp, ms)
            ),
            (
                "23 Work the caller awaits faults its task and stays out of the unhandled path",
                (sp, ms) => AwaitedDispatchFailureStaysOutOfUnhandledPath(sp, ms)
            ),
            ("24 Work posted after Run returns faults instead of hanging", (sp, ms) =>
                WorkAfterPumpEndsFaults(sp, ms)
            ),
            ("25 A window icon reaches title bar, taskbar and Alt+Tab", (sp, ms) =>
                WindowIconReachesChrome(sp, ms)
            ),
            (
                "26 Caption double-click detection matches the native time and rectangle rules",
                (sp, ms) => CaptionDoubleClickRules(sp, ms)
            ),
            ("27 A native caption hit-tests its buttons as buttons", (sp, ms) =>
                NativeCaptionButtonsHitTestAsButtons(sp, ms)
            ),
            ("28 The caption cursor returns to the arrow after the resize band", (sp, ms) =>
                CaptionCursorReturnsToArrowAfterBand(sp, ms)
            ),
            ("31 A corner preference set after construction reaches DWM", (sp, ms) =>
                CornerPreferenceReachesDwm(sp, ms)
            ),
            ("32 Typed characters reach the page", (sp, ms) => TypingReachesPage(sp, ms)),
            ("29 A refused post never runs later", (sp, ms) => DroppedPostNeverRuns(sp, ms)),
            ("30 Self-reposting work yields the pump to input", (sp, ms) =>
                SelfRepostingWorkYieldsToInput(sp, ms)
            ),
            ("33 A replaced drop target does not unregister its successor", (sp, ms) =>
                ReplacedDropTargetKeepsRegistration(sp, ms)
            ),
            ("34 Served content releases its source stream", (sp, ms) =>
                ServedContentReleasesItsSource(sp, ms)
            ),
            ("35 A hidden view stays hidden through resize and minimize", (sp, ms) =>
                HiddenViewStaysHiddenThroughResize(sp, ms)
            ),
            ("36 A drop target with no browser refuses the drop", (sp, ms) =>
                DropTargetRefusesWithoutBrowser(sp, ms)
            ),
            ("37 Creating a window does not steal an existing one's messages", (sp, ms) =>
                CreationDoesNotStealAnExistingWindow(sp, ms)
            ),
            ("38 A view whose start failed can start again", (sp, ms) =>
                FailedStartCanBeRetried(sp, ms)
            ),
            ("39 A keyboard context menu opens at the cursor", (sp, ms) =>
                KeyboardContextMenuOpensAtCursor(sp, ms)
            ),
            ("40 A page from another origin cannot clear interop tracking", (sp, ms) =>
                ForeignPageCannotClearInteropTracking(sp, ms)
            ),
            ("41 Browser hardening settings reach the WebView", (sp, ms) =>
                HardeningSettingsReachTheWebView(sp, ms)
            ),
            ("42 Mouse capture is released when a press ends", (sp, ms) =>
                MouseCaptureReleasedAfterClick(sp, ms)
            ),
            ("43 A disposed-object failure is reported until shutdown begins", (sp, ms) =>
                DisposedObjectFailureIsReportedUntilShutdown(sp, ms)
            ),
            ("44 A JavaScript call with arguments and a value-type result returns", (sp, ms) =>
                JavaScriptCallWithValueTypeResultReturns(sp, ms)
            ),
            ("45 A request for another origin stays out of this library's handler", (sp, ms) =>
                ForeignRequestsStayOutOfOurHandler(sp, ms)
            ),
            ("46 The thread's dispatcher queue outlives its windows", (sp, ms) =>
                DispatcherQueueOutlivesItsWindows(sp, ms)
            ),
            ("47 A field assigned after base() is visible to OnConstructed", (sp, ms) =>
                ConstructedHookFollowsTheConstructor(sp, ms)
            ),
            ("48 Two windows get their own browser settings", (sp, ms) =>
                PerViewBrowserSettingsDoNotBleed(sp, ms)
            ),
            (
                "49 Closing one of two windows keeps the loop running; closing the last ends it",
                (sp, ms) => LastWindowCloseEndsTheLoop(sp, ms)
            ),
            ("50 Disposing a window from another thread still closes it", (sp, ms) =>
                DisposeFromAnotherThreadStillCloses(sp, ms)
            ),
            ("51 Disposing a window on its own thread ends its loop", (sp, ms) =>
                DisposeOnItsOwnThreadEndsTheLoop(sp, ms)
            ),
            ("52 A shown window starts its page with no explicit call", (sp, ms) =>
                ShownWindowStartsWithoutAnExplicitCall(sp, ms)
            ),
            ("53 Auto-start can be turned off and a plain host never starts itself", (sp, ms) =>
                AutoStartCanBeTurnedOff(sp, ms)
            ),
            ("54 A window opened while the loop runs starts its own page", (sp, ms) =>
                WindowOpenedWhilePumpingStartsItself(sp, ms)
            ),
            ("55 Two windows shown before any pumping both start", (sp, ms) =>
                TwoWindowsShownBeforePumpingBothStart(sp, ms)
            ),
            ("56 An auto-start failure reaches UnhandledException once", (sp, ms) =>
                AutoStartFailureIsReportedOnce(sp, ms)
            ),
            ("57 A thread can run a second loop and start its next window", (sp, ms) =>
                SecondLoopOnOneThreadStartsItsView(sp, ms)
            ),
            ("58 Run shows its own window when the app never did", (sp, ms) =>
                RunShowsItsOwnWindow(sp, ms)
            ),
            (
                "59 Hide before Run keeps the window off screen and still renders when shown",
                (sp, ms) => HiddenBeforeRunStaysHiddenAndRendersWhenShown(sp, ms)
            ),
            ("60 The last Show or Hide before Run decides", (sp, ms) =>
                LastVisibilityCallBeforeRunWins(sp, ms)
            ),
            ("61 Run does not show a second window the app is holding back", (sp, ms) =>
                RunDoesNotShowOtherWindows(sp, ms)
            ),
            ("62 Show and Hide keep working repeatedly after Run showed the window", (sp, ms) =>
                VisibilityTogglesKeepWorkingAfterAutoShow(sp, ms)
            ),
            ("63 A window minimized before Run stays minimized", (sp, ms) =>
                MinimizedBeforeRunStaysMinimized(sp, ms)
            ),
            ("64 Window size properties report and apply physical pixels", (sp, ms) =>
                SizePropertiesReportAndApplyPixels(sp, ms)
            ),
            ("65 Interactive size limits bind the border, not code", (sp, ms) =>
                SizeLimitsBindTheBorderNotCode(sp, ms)
            ),
            ("66 Move and Center reposition without resizing or activating", (sp, ms) =>
                MoveAndCenterRepositionWithoutResizing(sp, ms)
            ),
            ("67 Window bounds read and write as one rectangle", (sp, ms) =>
                WindowBoundsReadAndWriteAsOneRectangle(sp, ms)
            ),
            (
                "68 Work still queued when the queue is disposed faults instead of hanging",
                (sp, ms) => WorkQueuedAtDisposalFaults(sp, ms)
            ),
            ("69 A batch of queued work needs one wake-up message", (sp, ms) =>
                WakeUpsAreCoalesced(sp, ms)
            ),
            (
                "70 A start stopped while waiting for a shared environment leaves that creation intact",
                (sp, ms) => StopWaitingForASharedEnvironment(ms)
            ),
            ("71 A large asset is served without stalling the pump", (sp, ms) =>
                LargeAssetServedWithoutStallingThePump(sp, ms)
            ),
            ("72 A ranged request gets partial content and its headers", (sp, ms) =>
                RangedRequestGetsPartialContent(sp, ms)
            ),
            ("73 Window members refuse a call from another thread", (sp, ms) =>
                WindowMembersRefuseAForeignThread(sp, ms)
            ),
            ("74 A failure marked handled is logged below Error", (sp, ms) =>
                HandledFailureIsLoggedBelowError(sp, ms)
            ),
            ("75 An unclaimed failure during teardown is reported without crashing", (sp, ms) =>
                TeardownFailureIsReportedWithoutCrashing(sp, ms)
            ),
            ("76 A nested host page serves its own folder", (sp, ms) =>
                NestedHostPageServesItsOwnFolder(sp, ms)
            ),
            ("77 A foreign message cannot destroy or re-run a window", (sp, ms) =>
                ForeignMessageCannotDestroyOrReRunAWindow(sp, ms)
            ),
            ("78 A cancelled close leaves the window closable", (sp, ms) =>
                CancelledCloseLeavesTheWindowClosable(sp, ms)
            ),
            ("79 Session end reaches a live view", (sp, ms) => SessionEndReachesALiveView(sp, ms)),
            ("80 A subclass handles a message the library does not know", (sp, ms) =>
                SubclassHandlesAMessageTheLibraryDoesNotKnow(sp, ms)
            ),
            ("81 The system menu matches the window state", (sp, ms) =>
                SystemMenuMatchesWindowState(sp, ms)
            ),
            ("82 DIP size members round-trip", (sp, ms) => DipSizeMembersRoundTrip(sp, ms)),
            ("83 Posting a drag needs this thread's queue", (sp, ms) =>
                PostedDragNeedsTheThreadsQueue(sp, ms)
            ),
            ("84 A view abandoned by a failed construction leaves nothing behind", (sp, ms) =>
                AbandonedViewLeavesNothingBehind(sp, ms)
            ),
            ("85 A deferred answer survives a forced collection", (sp, ms) =>
                DeferredAnswerSurvivesCollection(sp, ms)
            ),
            ("86 A large ranged request does not buffer the asset", (sp, ms) =>
                LargeRangedRequestDoesNotBufferTheAsset(sp, ms)
            ),
            (
                "87 A page cannot open a frame, grab a permission or start a download by default",
                (sp, ms) => FramesPermissionsAndDownloadsAreRefusedByDefault(sp, ms)
            ),
            ("88 An unclaimed failure ends the process under each policy", (sp, ms) =>
                UnclaimedFailureEndsProcessUnderEachPolicy(sp, ms)
            ),
            (
                "89 A ProcessExit handler that dispatches to the UI thread does not hang shutdown",
                (sp, ms) => ProcessExitHandlerDispatchingToUiThreadDoesNotHang(sp, ms)
            ),
            ("90 A starting view stays hidden until its page paints", (sp, ms) =>
                StartingViewWaitsForFirstPaint(sp, ms)
            ),
            ("91 An unpainted start-up is released by the timeout", (sp, ms) =>
                UnpaintedStartupReleasesOnTimeout(sp, ms)
            ),
            ("92 The app keeps a view hidden after the paint gate releases", (sp, ms) =>
                AppKeepsViewHiddenAfterPaintGate(sp, ms)
            ),
            ("93 An early window is covered by its own backdrop", (sp, ms) =>
                EarlyWindowCarriesItsBackdrop(sp, ms)
            ),
            // 10b MUST stay last: it completes THIS thread's Win32MessageQueue, which is terminal — every later scenario
            // would fault its dispatcher work with Win32DispatcherException (observed when 11 ran after it).
            ("94 A subclass decides the show step and hears every visibility change", (sp, ms) =>
                SubclassDecidesTheShowStep(sp, ms)
            ),
            ("95 A hidden window's page still reports its load finished", (sp, ms) =>
                HiddenPageReportsItsLoadFinished(sp, ms)
            ),
            ("96 A hidden window appears when its page finishes loading", (sp, ms) =>
                HiddenWindowAppearsWhenPageLoads(sp, ms)
            ),
            ("97 A wait with no page to load is ended by the timer", (sp, ms) =>
                UnloadedWaitIsEndedByTimer(sp, ms)
            ),
            ("98 An application Show ends the wait and a later Hide stays hidden", (sp, ms) =>
                ApplicationShowEndsTheWait(sp, ms)
            ),
            ("99 A view whose start fails still reveals its window", (sp, ms) =>
                FailedStartStillRevealsWindow(sp, ms)
            ),
            ("100 A navigation that fails still reveals its window", (sp, ms) =>
                FailedNavigationStillRevealsWindow(sp, ms)
            ),
            ("10b Work posted to a closed queue faults instead of hanging", (sp, ms) =>
                WorkOnClosedQueue(sp, ms)
            ),
        };

        if (only is not null)
        {
            scenarios =
            [
                .. scenarios.Where(s => s.Name.Contains(only, StringComparison.OrdinalIgnoreCase)),
            ];
            if (scenarios.Length == 0)
            {
                Console.WriteLine($"No scenario matches '{only}'.");
                return 2;
            }
        }

        var results = new List<(string Name, string Outcome, string Detail)>();
        foreach (var (name, run) in scenarios)
        {
            Console.WriteLine($"--- {name}");

            s_fatal.Clear();
            s_unobserved.Clear();
            s_logged.Clear();
            s_urlLoading.Clear();
            s_hardening.Clear();
            s_notes.Clear();
            s_lastWebView = null;
            BackgroundWorkState.Reset();

            var stopwatch = Stopwatch.StartNew();
            string? error = null;
            try
            {
                run(CreateServices(), delay);
            }
            catch (Exception exception)
            {
                error = $"{exception.GetType().Name}: {exception.Message}";
                if (s_verbose)
                {
                    Console.WriteLine(exception);
                }
            }

            // Give late continuations and finalizers a chance to surface what they would have thrown.
            Pump.For(TimeSpan.FromMilliseconds(500));
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Pump.For(TimeSpan.FromMilliseconds(200));

            // A view reporting an unhandled exception is a failure: in an app that is the crash path.
            var failures = new List<string>();
            if (error is not null)
            {
                failures.Add(error);
            }

            failures.AddRange(s_fatal);

            // Not failures, but worth printing: the component's own fire-and-forget task observing a disposed renderer, and
            // the error boundary logging the exception the scenario threw on purpose.
            var info = new List<string>(s_notes);
            if (!s_unobserved.IsEmpty)
            {
                info.Add($"unobserved task exceptions: {string.Join(" | ", s_unobserved)}");
            }

            if (!s_logged.IsEmpty)
            {
                info.Add($"error logs: {string.Join(" | ", s_logged)}");
            }

            var outcome = failures.Count == 0 ? "PASS" : "FAIL";
            var detail = string.Join("; ", failures);
            if (info.Count > 0)
            {
                detail = (detail.Length > 0 ? detail + "; " : "") + string.Join("; ", info);
            }

            results.Add((name, outcome, detail));
            Console.WriteLine(
                $"    {outcome} in {stopwatch.Elapsed.TotalSeconds:N1}s "
                    + $"(work started {BackgroundWorkState.Started}, finished {BackgroundWorkState.Finished}"
                    + $"{(BackgroundWorkState.LastFailure is { } failure ? $"; component failure kept in-component: {failure}" : "")})"
            );
        }

        Console.WriteLine();
        Console.WriteLine("==== Summary");
        foreach (var (name, outcome, detail) in results)
        {
            Console.WriteLine($"{outcome}  {name}{(detail.Length > 0 ? $"\n      {detail}" : "")}");
        }

        return results.TrueForAll(r => r.Outcome == "PASS") ? 0 : 1;
    }

    private static IServiceProvider CreateServices()
    {
        var services = new ServiceCollection();
        services.AddWin32BlazorWebViewAot();
        services.AddLogging(builder =>
        {
            // Warning, not Error: scenario 18 asserts on the refusal log line the navigation handler writes at Warning. The provider
            // must request that level too — a source-generated helper checks IsEnabled first, so an entry below the provider's own
            // minimum is filtered before the provider is called.
            builder.SetMinimumLevel(LogLevel.Warning);
            builder.AddProvider(new CapturingLoggerProvider(s_logged, LogLevel.Warning));
        });

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Opens a window for the bulk of the scenarios. Borderless on purpose: that is the frame whose hit-test, DWM and
    /// maximize handling is the delicate part, so it stays covered here. The two hand-built windows in
    /// <see cref="CloseDuringInitialization"/> and <see cref="CloseDuringNavigation"/> use the default
    /// <see cref="BlazorWebViewWindow"/>, which now carries a native title bar, so both frames are exercised.
    /// </summary>
    private static BlazorWebViewWindow OpenWindow(
        IServiceProvider services,
        int delay,
        bool throwException = false,
        bool awaitJsInterop = false,
        string? newWindowUri = null,
        string? navigateUri = null,
        string? foreignPageUri = null,
        bool foreignPageHost = false,
        Action<BlazorWebViewInitializingEventArgs>? initializing = null
    )
    {
        var window = new BorderlessBlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            // The harness owns the loop; a scenario closing its last window must not post WM_QUIT and end the run.
            QuitOnDestroy = false,
        };

        Configure(
            window.View,
            services,
            delay,
            throwException,
            awaitJsInterop,
            newWindowUri,
            navigateUri,
            foreignPageUri,
            foreignPageHost,
            initializing
        );

        window.Show();

        var start = window.View.StartWebViewAsync();
        WaitFor(() => start.IsCompleted, TimeSpan.FromSeconds(90), "WebView2 to initialize");
        if (start.IsFaulted)
        {
            throw start.Exception!.GetBaseException();
        }

        return window;
    }

    private static void Configure(
        BlazorWebView view,
        IServiceProvider services,
        int delay,
        bool throwException = false,
        bool awaitJsInterop = false,
        string? newWindowUri = null,
        string? navigateUri = null,
        string? foreignPageUri = null,
        bool foreignPageHost = false,
        Action<BlazorWebViewInitializingEventArgs>? initializing = null
    )
    {
        view.HostPage = @"wwwroot\index.html";
        view.Services = services;
        view.RootComponents.Add<App>(
            "#app",
            new Dictionary<string, object?>
            {
                [nameof(App.Delay)] = delay,
                [nameof(App.ThrowException)] = throwException,
                [nameof(App.AwaitJsInterop)] = awaitJsInterop,
                [nameof(App.NewWindowUri)] = newWindowUri,
                [nameof(App.NavigateUri)] = navigateUri,
                [nameof(App.ForeignPageUri)] = foreignPageUri,
            }
        );

        // Scenario 48 configures one window's browser and nobody else's — the seam an application uses for exactly that.
        if (initializing is not null)
        {
            view.BlazorWebViewInitializing += (_, e) => initializing(e);
        }

        // Every navigation decision the view makes, captured for scenario 18. Scenario 40 also decides one here: a page on
        // another host is something production hands to the OS browser, but this scenario needs it inside the WebView because what
        // is under test is how the host treats messages from a document it does not own.
        view.UrlLoading += (_, e) =>
        {
            if (
                foreignPageUri is not null
                && e.Url.AbsoluteUri.StartsWith(foreignPageUri, StringComparison.Ordinal)
            )
            {
                e.UrlLoadingStrategy = UrlLoadingStrategy.OpenInWebView;
            }

            s_urlLoading.Enqueue($"{e.UrlLoadingStrategy} {e.Url}");
        };

        if (foreignPageUri is not null || foreignPageHost)
        {
            // Scenario 40 needs a document under an origin this app does not own, and it has to come from local content: the app's
            // own address answers only its own origin, so every other loopback port or scheme simply fails to load. A mapped
            // hostname is WebView2's own way of serving a folder under an arbitrary name — no server, nothing on the network.
            // ForeignPageRoot finds that folder whether this build kept its content loose or published with it embedded.
            view.BlazorWebViewInitialized += (_, e) =>
                e.WebView.SetVirtualHostNameToFolderMapping(
                    ForeignPageHost,
                    ForeignPageRoot,
                    COREWEBVIEW2_HOST_RESOURCE_ACCESS_KIND.COREWEBVIEW2_HOST_RESOURCE_ACCESS_KIND_ALLOW
                );
        }

        // The browser objects of the newest view; scenario 20 asks whether an owned environment was released.
        view.BlazorWebViewInitialized += (_, e) => s_lastInitializedEnvironment = e.Environment;

        // Scenario 44 runs script in the live browser to start a call from the page's side of the channel.
        view.BlazorWebViewInitialized += (_, e) => s_lastWebView = e.WebView;

        // What the browser actually has switched on, read back after the library applied its settings (the event fires after that,
        // which is the ordering scenario 41 depends on). A setting that never reaches WebView2 is invisible to everything else here.
        view.BlazorWebViewInitialized += (_, e) =>
        {
            using var settings = e.WebView.Settings;
            if (settings is not null)
            {
                s_hardening.Enqueue(
                    new ViewHardening(
                        settings.IsPasswordAutosaveEnabled,
                        settings.IsGeneralAutofillEnabled,
                        settings.IsSwipeNavigationEnabled,
                        settings.IsZoomControlEnabled,
                        settings.IsPinchZoomEnabled,
                        settings.AreDefaultScriptDialogsEnabled,
                        settings.AreHostObjectsAllowed
                    )
                );
            }
        };

        // Reaching this handler is the failure: it means an exception escaped to the host, which in an app is a crash.
        view.UnhandledException += (_, e) =>
        {
            s_fatal.Enqueue(
                $"UnhandledException: {e.Exception.GetType().Name}: {e.Exception.Message}"
            );
            if (s_verbose)
            {
                Console.WriteLine(e.Exception);
            }

            e.Handled = true;
        };
    }

    private static void WaitFor(Func<bool> condition, TimeSpan timeout, string what)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.Elapsed > timeout)
            {
                throw new TimeoutException(
                    $"Timed out waiting for {what} after {stopwatch.Elapsed.TotalSeconds:N1}s."
                );
            }

            PumpOnce();
        }
    }

    /// <summary>A wait that scales with the scenario's own work length.</summary>
    private static TimeSpan FromDelay(int delay, int seconds) =>
        TimeSpan.FromMilliseconds(delay + (seconds * 1000));

    private static HashSet<int> SnapshotBrowserProcesses() =>
        [.. Process.GetProcessesByName("msedgewebview2").Select(p => p.Id)];

    /// <summary>
    /// The WebView2 processes that appeared for this run. Identity is by pid set rather than parent process id: the browser
    /// spawns its children in an order that varies, and only "new since we started a view" is stable.
    /// </summary>
    private static List<Process> WaitForOwnBrowserProcess(HashSet<int> before)
    {
        var processes = new List<Process>();
        WaitFor(
            () =>
            {
                processes.Clear();
                foreach (var process in Process.GetProcessesByName("msedgewebview2"))
                {
                    if (!before.Contains(process.Id))
                    {
                        processes.Add(process);
                    }
                }

                return processes.Count > 0;
            },
            TimeSpan.FromSeconds(30),
            "the WebView2 browser process to appear"
        );

        return processes;
    }

    private static string? GetOptionValue(string[] args, string option)
    {
        var index = Array.IndexOf(args, option);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    /// <summary>
    /// Captures log lines. They are reported with the scenario but are not failures by themselves, except where a scenario reads
    /// them as evidence — those pass the level they need, because a capture that cannot see the message proves nothing about it.
    /// </summary>
    private sealed class CapturingLoggerProvider(
        ConcurrentQueue<string> sink,
        LogLevel minimum = LogLevel.Error,
        bool showLevel = false
    ) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= minimum;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            var message = exception is null
                ? formatter(state, exception)
                : $"{exception.GetType().Name}: {exception.Message}";

            // The level belongs in the entry wherever a scenario asserts on it; a capture limited to Error records no lower level.
            sink.Enqueue(showLevel ? $"{logLevel} {message}" : message);
        }

        public void Dispose() { }
    }

    /// <summary>
    /// Drains the thread's Win32 queue so scenarios can be written as a straight line. The library delivers WebView2
    /// callbacks and queued work through this loop, so a scenario that blocks instead of pumping deadlocks itself.
    /// </summary>
    private static class Pump
    {
        public static void For(TimeSpan duration)
        {
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.Elapsed < duration)
            {
                PumpOnce();
            }
        }
    }

    private static void PumpOnce()
    {
        var any = false;
        while (
            Functions
                .PeekMessageW(out var message, HWND.Null, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_REMOVE)
                .Value != 0
        )
        {
            any = true;
            _ = Functions.TranslateMessage(in message);
            _ = Functions.DispatchMessageW(in message);
        }

        if (!any)
        {
            // Nothing to do: yield without burning a core. Work arriving from another thread posts WM_APP and wakes us.
            Thread.Sleep(5);
        }
    }
}
