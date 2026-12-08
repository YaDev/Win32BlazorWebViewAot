using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using LifetimeTests.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Win32BlazorWebViewAot;
using Functions = DirectN.Functions;
using HWND = DirectN.HWND;
using PEEK_MESSAGE_REMOVE_TYPE = DirectN.PEEK_MESSAGE_REMOVE_TYPE;
using POINT = DirectN.POINT;
using SET_WINDOW_POS_FLAGS = DirectN.SET_WINDOW_POS_FLAGS;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// Scenarios 15-17 and 43: exceptions raised inside message handlers, queue subscribers, and the rules about which failures
/// are reported at all. Add new failure-reporting scenarios here.
/// </summary>
internal static partial class Program
{
    // A bug in one handler must not be a hard process crash. WM_MOVE lands on this thread's message loop and
    // OnMoved throws on purpose; the throw starts inside user32, so before the library had an exception boundary it unwound
    // native frames and the runtime failed the process — nothing here could catch it, and the scenario "fails" by never
    // returning. After the boundary the dispatch answers Windows, reports the failure, and this window is still usable.
    private static void ThrowingMessageHandlerIsReported(IServiceProvider services, int delay)
    {
        // The library's failure channel for this boundary: an app sees the exception instead of the process dying with it.
        // Claiming is part of what an app that handles a failure does — an unclaimed report is promoted, which scenario 17 covers.
        var reported = new List<Win32UnhandledExceptionEventArgs>();
        EventHandler<Win32UnhandledExceptionEventArgs> watch = (_, args) =>
        {
            lock (reported)
            {
                reported.Add(args);
            }

            args.Handled = true;
        };

        Win32Window.UnhandledMessageException += watch;
        try
        {
            MoveUntilHandlerThrows();
        }
        finally
        {
            Win32Window.UnhandledMessageException -= watch;
        }

        if (reported.Count == 0)
        {
            throw new InvalidOperationException(
                "The throwing handler was swallowed: Win32Window.UnhandledMessageException never fired."
            );
        }

        var first = reported[0].Exception;
        if (
            first is not InvalidOperationException
            || !first.Message.Contains("Deliberate handler failure", StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                $"The boundary reported the wrong exception: {first.GetType().Name}: {first.Message}"
            );
        }

        s_notes.Add($"boundary reported {reported.Count} failure(s) as {first.GetType().Name}");
    }

    /// <summary>A plain top-level window whose WM_MOVE handler always fails, with a marker naming the failure.</summary>
    private sealed class ThrowingWindow(string title) : Win32Window(title)
    {
        /// <summary>Text carried by the exception the handler throws.</summary>
        public string Marker { get; set; } = "Deliberate handler failure";

        protected override void OnMoved() => throw new InvalidOperationException($"{Marker}.");
    }

    /// <summary>Shows a window whose WM_MOVE handler throws, moves it once, and closes it again.</summary>
    private static void MoveUntilHandlerThrows()
    {
        var window = new ThrowingWindow("Win32BlazorWebViewAot.LifetimeTests")
        {
            QuitOnDestroy = false,
        };
        window.Show();
        Pump.For(TimeSpan.FromMilliseconds(250));

        if (!GetWindowRect(window.Handle, out var before))
        {
            throw new InvalidOperationException("GetWindowRect failed on a live window.");
        }

        // A move is what raises WM_MOVE. It is dispatched inline on this thread, so the handler throw happens inside the
        // call below rather than in a pump turn we would have to wait for.
        _ = SetWindowPos(
            window.Handle,
            HWND.Null,
            before.Left + 40,
            before.Top + 40,
            0,
            0,
            SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER
        );
        Pump.For(TimeSpan.FromMilliseconds(250));

        if (window.IsDisposed)
        {
            throw new InvalidOperationException(
                "A throwing handler destroyed the window instead of being reported."
            );
        }

        // The window must still answer afterwards: the boundary has to leave the message loop working, not merely keep the CLR
        // alive. Closing proves both — WM_CLOSE reaches DefWindowProcW and the instance is torn down normally.
        window.Close();
        WaitFor(
            () => window.IsDisposed,
            TimeSpan.FromSeconds(30),
            "the window to close after its handler threw"
        );
    }

    // The other half of the boundary's contract: a subscriber that marks a reported failure handled has said it dealt with it, so
    // nothing is promoted; one that does not must still see the process end. Promotion IS termination, so it cannot be observed from
    // inside the process that dies — an unobserved-task event on a collector thread says nothing about whether an application's host
    // sees the failure. Each phase therefore runs a child copy of this harness and reads its exit code.
    private static void HandledFlagControlsPromotion(IServiceProvider services, int delay)
    {
        var promoted = RunCrashProbeChild(ProbePromote);
        if (
            promoted.ExitCode == 0
            || !promoted.Output.Contains(CrashProbeMarker, StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                $"A failure no subscriber claimed was not promoted: the child exited {promoted.ExitCode} ({Summarize(probeOutput: promoted.Output)})."
            );
        }

        var suppressed = RunCrashProbeChild(ProbeSuppress);
        if (
            suppressed.ExitCode != 0
            || !suppressed.Output.Contains(ProbeSurvived, StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                $"Handled was ignored: the child whose subscriber claimed the failure exited {suppressed.ExitCode} "
                    + $"({Summarize(probeOutput: suppressed.Output)})."
            );
        }

        s_notes.Add(
            $"unclaimed failure ended the child with exit code {promoted.ExitCode}; a claimed one ran to completion"
        );
    }

    // Teardown must not turn a report into a crash. Which upstream failures are an expected race with shutdown is decided by
    // matching exception wording (Win32Dispatcher.TryExplainShutdownRace); if that wording moves, an unclaimed report arrives
    // during teardown instead of being excused, and promoting it would replace a normal exit with a faulting process.
    private const string TeardownProbeMarker = "Win32BlazorWebViewAot harness teardown failure";
    private const string ProbeTeardownCompleted = "teardown-complete";
    private const string ProbeTeardownAnnounced = "teardown-announced";

    /// <summary>
    /// A failure reported after shutdown has begun reaches subscribers and ends the process as a normal exit. Both halves of
    /// "shutdown has begun" are probed: the queue closed, and teardown announced before anything was closed.
    /// </summary>
    private static void TeardownFailureIsReportedWithoutCrashing(
        IServiceProvider services,
        int delay
    )
    {
        var closed = RunCrashProbeChild(ProbeTeardownCompleted);
        if (
            closed.ExitCode != 0
            || !closed.Output.Contains(ProbeSurvived, StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                $"An unclaimed failure after the queue was closed ended the process: exit {closed.ExitCode} "
                    + $"({Summarize(probeOutput: closed.Output)})."
            );
        }

        var announced = RunCrashProbeChild(ProbeTeardownAnnounced);
        if (
            announced.ExitCode != 0
            || !announced.Output.Contains(ProbeSurvived, StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                $"An unclaimed failure after shutdown was announced ended the process: exit {announced.ExitCode} "
                    + $"({Summarize(probeOutput: announced.Output)})."
            );
        }

        s_notes.Add(
            "unclaimed failures during teardown reported and exited 0; promotion still applies outside shutdown (17)"
        );
    }

    private const string CrashProbeMarker = "Win32BlazorWebViewAot harness deliberate promotion";
    private const string ProbePromote = "promote";
    private const string ProbeSuppress = "suppress";
    private const string ProbeSurvived = "SURVIVED";

    // Modes that leave the failure unclaimed so the configured policy alone explains what happened to the child.
    private const string ProbePolicyFailFast = "policy-failfast";
    private const string ProbePolicyExitProcess = "policy-exitprocess";
    private const string ProbePolicyIgnore = "policy-ignore";
    private const string ProbeProcessExitDispatch = "process-exit-dispatch";
    private const string HandlerCompleted = "HANDLER-COMPLETED";
    private const string HandlerTimedOut = "HANDLER-TIMEOUT";

    // The code Environment.FailFast reports, which is what the ExitProcess policy ends with so tooling reads a managed abort.
    private const int UnclaimedFailureExit = unchecked((int)0x80131623);

    // A probe child that aborts must not stop on a Windows Error Reporting dialog: nobody is watching these runs. The kernel
    // hard-error box is a separate path and survives both settings, so no scenario may cause one — see
    // UnclaimedFailureEndsProcessUnderEachPolicy.
    private const uint SemFailCriticalErrors = 0x0001;
    private const uint SemNoGpFaultErrorBox = 0x0002;

    // WerSetFlags value that disables the error-reporting user interface, which SetErrorMode alone does not cover.
    private const uint WerFaultReportingNoUi = 32;

    /// <summary>
    /// Child-process mode: queue work that throws, then pump. With no subscriber the promotion ends this process; with one that marks
    /// the failure handled, the run reaches its end and prints <see cref="ProbeSurvived"/>.
    /// </summary>
    private static int RunCrashProbe(string mode)
    {
        // Set before anything can fail, so reporting stays out of the way of an abort that is the whole point of a probe. Both
        // calls are process-wide and inherited by any further child.
        _ = SetErrorMode(SemFailCriticalErrors | SemNoGpFaultErrorBox);
        _ = WerSetFlags(WerFaultReportingNoUi);

        var queue = Win32MessageQueue.GetOrCreateForCurrentThread();
        var claimed = 0;

        if (mode.Equals(ProbeSuppress, StringComparison.Ordinal))
        {
            EventHandler<Win32UnhandledExceptionEventArgs> claim = (_, args) =>
            {
                args.Handled = true;
                _ = Interlocked.Increment(ref claimed);
            };

            queue.UnhandledException += claim;
        }

        var teardown =
            mode.Equals(ProbeTeardownCompleted, StringComparison.Ordinal)
            || mode.Equals(ProbeTeardownAnnounced, StringComparison.Ordinal);

        EventHandler<Win32UnhandledExceptionEventArgs> observer = (_, args) =>
        {
            Console.WriteLine(
                $"REPORTED {args.Exception.GetType().Name}: {args.Exception.Message}"
            );
        };

        var policy = ResolveProbePolicy(mode);
        if (policy is not null)
        {
            Win32MessageQueue.UnhandledExceptionPolicy = policy.Value;

            // Deliberately unclaimed: these probes are about what the policy does, not about a claim being honored.
            queue.UnhandledException += observer;
        }

        if (mode.Equals(ProbeProcessExitDispatch, StringComparison.Ordinal))
        {
            AddProcessExitHandlerThatDispatches(queue);
        }

        if (teardown)
        {
            // Deliberately not marking the failure handled: this probe is about promotion, not about claims.
            queue.UnhandledException += observer;

            if (!queue.TryPost(static () => throw new ArgumentException(TeardownProbeMarker)))
            {
                Console.WriteLine("PROBE-REFUSED the queue would not take the work.");
                return 3;
            }

            if (mode.Equals(ProbeTeardownAnnounced, StringComparison.Ordinal))
            {
                new Win32Dispatcher(queue, _ => { }).NotifyShuttingDown();
            }
            else
            {
                queue.Complete();
            }
        }
        else if (!queue.TryPost(static () => throw new InvalidOperationException(CrashProbeMarker)))
        {
            Console.WriteLine("PROBE-REFUSED the queue would not take the work.");
            return 3;
        }

        Pump.For(TimeSpan.FromSeconds(5));

        // Surviving without ever being asked is a different defect from surviving because a claim was honored.
        if (mode.Equals(ProbeSuppress, StringComparison.Ordinal) && Volatile.Read(ref claimed) == 0)
        {
            Console.WriteLine("PROBE-NOTREPORTED the failure never reached a subscriber.");
            return 4;
        }

        Console.WriteLine(ProbeSurvived);
        return 0;
    }

    /// <summary>The policy a probe mode runs under; <see langword="null"/> for the modes predating the policy knob.</summary>
    private static Win32UnhandledExceptionBehavior? ResolveProbePolicy(string mode) =>
        mode switch
        {
            ProbePolicyFailFast => Win32UnhandledExceptionBehavior.FailFast,
            ProbePolicyExitProcess => Win32UnhandledExceptionBehavior.ExitProcess,
            ProbePolicyIgnore => Win32UnhandledExceptionBehavior.Ignore,
            ProbeProcessExitDispatch => Win32UnhandledExceptionBehavior.ExitProcess,
            _ => null,
        };

    /// <summary>
    /// Registers an exit handler that marshals to this thread's queue and waits for the work to run. A process ending inside a
    /// window procedure leaves that wait standing on the very thread it is waiting for, which is how shutdown hangs.
    /// </summary>
    private static void AddProcessExitHandlerThatDispatches(Win32MessageQueue queue)
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            using var ran = new ManualResetEventSlim();

            if (!queue.TryPost(ran.Set))
            {
                Console.WriteLine("HANDLER-REFUSED the queue would not take the work.");
            }
            else
            {
                Console.WriteLine(
                    ran.Wait(TimeSpan.FromSeconds(5)) ? HandlerCompleted : HandlerTimedOut
                );
            }

            Console.Out.Flush();
        };
    }

    /// <summary>Runs this executable again in probe mode and returns its exit code plus both output streams.</summary>
    private static (int ExitCode, string Output) RunCrashProbeChild(string mode)
    {
        var path = Environment.ProcessPath
            ?? throw new InvalidOperationException(
                "Environment.ProcessPath is unavailable, so the probe child cannot be started."
            );

        using var process = Process.Start(
            new ProcessStartInfo(path, $"--crash-probe {mode}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            }
        ) ?? throw new InvalidOperationException("The probe child did not start.");

        // Both streams read concurrently: a crashed runtime writes its exception and stack to stderr, and a full buffer would stall it.
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(TimeSpan.FromSeconds(90)))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException(
                $"The '{mode}' probe child did not exit within 90s."
            );
        }

        _ = Task.WhenAll(stdout, stderr).Wait(TimeSpan.FromSeconds(15));
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private static string Summarize(string probeOutput)
    {
        var text = probeOutput.ReplaceLineEndings(" ").Trim();
        return text.Length <= 240 ? text : text[..240] + "…";
    }

    /// <summary>
    /// Removes the reports a scenario provoked on purpose from the harness's own fatal list. Every view is subscribed to that list,
    /// because in an application a report is the crash path, so a scenario about reporting has to acknowledge exactly its own
    /// failures and leave anything else there untouched.
    /// </summary>
    private static void AcknowledgeExpectedReports(string marker)
    {
        var kept = s_fatal
            .Where(entry => !entry.Contains(marker, StringComparison.Ordinal))
            .ToArray();

        while (!s_fatal.IsEmpty)
        {
            _ = s_fatal.TryDequeue(out _);
        }

        foreach (var entry in kept)
        {
            s_fatal.Enqueue(entry);
        }
    }

    private static void DrainUnobserved()
    {
        while (s_unobserved.TryDequeue(out _)) { }
    }

    private static bool UnobservedContains(string marker) =>
        s_unobserved.ToArray().Any(message => message.Contains(marker, StringComparison.Ordinal));

    // The second entry point of the same boundary: the message-only window that drains Win32MessageQueue is a window
    // procedure too, and its own reporting path can throw — a subscriber to Win32MessageQueue.UnhandledException that fails
    // is called from inside it. Same consequence as scenario 15 (the throw starts under user32), so the same boundary applies.
    private static void ThrowingQueueSubscriberIsReported(IServiceProvider services, int delay)
    {
        // Claimed for the same reason as scenario 15: this scenario is about the boundary surviving a throwing subscriber, not about
        // what an unclaimed report does.
        var reported = new List<Win32UnhandledExceptionEventArgs>();
        EventHandler<Win32UnhandledExceptionEventArgs> watch = (_, args) =>
        {
            lock (reported)
            {
                reported.Add(args);
            }

            args.Handled = true;
        };

        var queue = Win32MessageQueue.GetOrCreateForCurrentThread();
        EventHandler<Win32UnhandledExceptionEventArgs> badSubscriber = (_, args) =>
        {
            if (
                args.Exception.Message.Contains(
                    "Deliberate queued failure",
                    StringComparison.Ordinal
                )
            )
            {
                throw new InvalidOperationException("Deliberate subscriber failure.");
            }
        };

        Win32Window.UnhandledMessageException += watch;
        queue.UnhandledException += badSubscriber;
        try
        {
            if (
                !queue.TryPost(static () =>
                    throw new InvalidOperationException("Deliberate queued failure.")
                )
            )
            {
                throw new InvalidOperationException(
                    "The queue refused the work, so the scenario proved nothing."
                );
            }

            Pump.For(TimeSpan.FromMilliseconds(500));

            // The drain loop must still be running: work posted after the failure has to reach the UI thread, or every view on
            // this queue would silently stop making progress.
            var drained = false;
            if (!queue.TryPost(() => drained = true))
            {
                throw new InvalidOperationException(
                    "The queue stopped accepting work after a subscriber threw."
                );
            }

            WaitFor(
                () => drained,
                TimeSpan.FromSeconds(10),
                "the queue to drain later work after a subscriber threw"
            );

            if (reported.Count == 0)
            {
                throw new InvalidOperationException(
                    "The throwing subscriber was swallowed: Win32Window.UnhandledMessageException never fired."
                );
            }

            s_notes.Add($"boundary reported {reported.Count} failure(s) from the queue drain");
        }
        finally
        {
            queue.UnhandledException -= badSubscriber;
            Win32Window.UnhandledMessageException -= watch;
        }
    }

    /// <summary>
    /// A failure from work nobody awaits reaches the application, with one exception: a race with shutdown. Used to be that any
    /// <see cref="ObjectDisposedException"/> was dropped wherever it came from, so an object used after disposal inside component
    /// mount or unmount vanished without a trace — and stayed hidden however long the app ran. Now only the view closing excuses
    /// it, which is what this scenario pins in both directions: reported while running, silent once teardown has been announced.
    /// </summary>
    private static void DisposedObjectFailureIsReportedUntilShutdown(
        IServiceProvider services,
        int delay
    )
    {
        const string Marker = "Win32BlazorWebViewAot harness disposed object";

        var window = OpenWindow(services, delay);

        var reported = new List<Exception>();
        EventHandler<BlazorWebViewUnhandledExceptionEventArgs> watch = (_, args) =>
        {
            lock (reported)
            {
                reported.Add(args.Exception);
            }

            // Claim the failure: an unclaimed report is promoted, which belongs to another scenario.
            args.Handled = true;
        };

        window.View.UnhandledException += watch;
        try
        {
            var dispatcher = (Win32Dispatcher)window.View.Dispatcher;

            // Phase A: the view is running, so a disposed object is a bug and must surface.
            dispatcher.ObserveUnawaited(
                window.View.Dispatcher.InvokeAsync(() => throw new ObjectDisposedException(Marker))
            );

            WaitFor(
                () =>
                {
                    lock (reported)
                    {
                        return reported.Count >= 1;
                    }
                },
                TimeSpan.FromSeconds(15),
                "a disposed-object failure from unawaited work to be reported while the view runs"
            );

            var first = reported[0];
            if (
                first is not ObjectDisposedException
                || !first.Message.Contains(Marker, StringComparison.Ordinal)
            )
            {
                throw new InvalidOperationException(
                    $"The report carried {first.GetType().Name}: {first.Message} instead of the disposed-object failure."
                );
            }

            // Phase B: teardown announced, which is exactly when the browser and view are gone under work still in flight.
            dispatcher.NotifyShuttingDown();
            dispatcher.ObserveUnawaited(
                window.View.Dispatcher.InvokeAsync(() => throw new ObjectDisposedException(Marker))
            );

            Pump.For(TimeSpan.FromMilliseconds(500));

            lock (reported)
            {
                if (reported.Count != 1)
                {
                    throw new InvalidOperationException(
                        $"A failure racing shutdown was reported ({reported.Count} report(s) in total); the same failure while "
                            + "running must be reported, but not once teardown has begun."
                    );
                }
            }

            // The one report is the expected outcome of phase A, not a crash this scenario caused.
            AcknowledgeExpectedReports(Marker);

            s_notes.Add(
                $"reported while running as {first.GetType().Name}, suppressed during shutdown"
            );
        }
        finally
        {
            window.View.UnhandledException -= watch;
        }

        window.Close();
        WaitFor(
            () => window.IsDisposed,
            TimeSpan.FromSeconds(30),
            "the window to close after both phases"
        );
    }

    // The log level for a failure raised by BlazorWebView.UnhandledException follows the outcome: Debug when a handler set Handled,
    // Error otherwise. Captured at Debug with levels recorded, since a capture limited to Error records no lower entry.
    private static void HandledFailureIsLoggedBelowError(IServiceProvider services, int delay)
    {
        const string Marker = "Win32BlazorWebViewAot harness handled failure probe";

        var seen = new ConcurrentQueue<string>();
        var scoped = new ServiceCollection();
        scoped.AddWin32BlazorWebViewAot();
        scoped.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Debug);
            builder.AddProvider(new CapturingLoggerProvider(seen, LogLevel.Debug, showLevel: true));
        });

        using var provider = scoped.BuildServiceProvider();
        var window = OpenWindow(provider, delay);

        EventHandler<BlazorWebViewUnhandledExceptionEventArgs> watch = (_, args) =>
            args.Handled = true;
        window.View.UnhandledException += watch;
        try
        {
            var dispatcher = (Win32Dispatcher)window.View.Dispatcher;
            dispatcher.ObserveUnawaited(
                window.View.Dispatcher.InvokeAsync(() =>
                    throw new InvalidOperationException(Marker)
                )
            );

            WaitFor(
                () => seen.Any(entry => entry.Contains(Marker, StringComparison.Ordinal)),
                TimeSpan.FromSeconds(15),
                "a failure marked handled to be logged"
            );

            var entries = seen.Where(entry => entry.Contains(Marker, StringComparison.Ordinal))
                .ToArray();
            if (entries.Any(entry => !entry.StartsWith("Debug ", StringComparison.Ordinal)))
            {
                throw new InvalidOperationException(
                    $"A failure marked handled was logged above Debug: {string.Join(" | ", entries)}"
                );
            }

            AcknowledgeExpectedReports(Marker);
            s_notes.Add($"marked-handled failure logged as: {entries[0]}");
        }
        finally
        {
            window.View.UnhandledException -= watch;
        }

        window.Close();
        WaitFor(
            () => window.IsDisposed,
            TimeSpan.FromSeconds(30),
            "the window to close after the log check"
        );
    }

    // What an unclaimed failure does is one setting (Win32MessageQueue.UnhandledExceptionPolicy), not a consequence of which
    // generator built the assembly, so each value gets its own child process. The failure stays unclaimed in every phase, so
    // only the policy can explain the exit code.
    private static void UnclaimedFailureEndsProcessUnderEachPolicy(
        IServiceProvider services,
        int delay
    )
    {
        // FailFast is asserted only where it can be watched quietly. A just-in-time build dies here with exit 0xE0434352.
        // Native AOT reports the escaped exception on its worker thread, then raises a kernel hard error that Windows shows as
        // a modal box no setting inside this process suppresses — measured with SEM_FAILCRITICALERRORS,
        // SEM_NOGPFAULTERRORBOX, and WerSetFlags for both WER_FAULT_REPORTING_NO_UI and WER_FAULT_REPORTING_FLAG_QUEUE. How a
        // configured behavior resolves is covered by unit tests on both shapes, and making ExitProcess the default rests on that
        // divergence — see Win32MessageQueue.UnhandledExceptionPolicy.
        if (RuntimeFeature.IsDynamicCodeSupported)
        {
            var failFast = RunCrashProbeChild(ProbePolicyFailFast);
            if (
                !failFast.Output.Contains(
                    "FATAL AppDomain.UnhandledException",
                    StringComparison.Ordinal
                ) || !failFast.Output.Contains(CrashProbeMarker, StringComparison.Ordinal)
            )
            {
                throw new InvalidOperationException(
                    $"The FailFast policy never reached the runtime's unhandled path: exit {failFast.ExitCode} "
                        + $"({Summarize(probeOutput: failFast.Output)})."
                );
            }

            if (failFast.ExitCode == 0)
            {
                throw new InvalidOperationException(
                    $"The FailFast policy did not end this just-in-time child: exit {failFast.ExitCode} "
                        + $"({Summarize(probeOutput: failFast.Output)})."
                );
            }

            s_notes.Add(
                $"FailFast child exited {failFast.ExitCode} after the runtime reported its escaped exception"
            );
        }
        else
        {
            s_notes.Add(
                "FailFast probe not run under Native AOT: it ends in a kernel hard error whose dialog cannot be suppressed"
            );
        }

        var exited = RunCrashProbeChild(ProbePolicyExitProcess);
        if (
            exited.ExitCode != UnclaimedFailureExit
            || !exited.Output.Contains(CrashProbeMarker, StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                $"The ExitProcess policy did not end the child with {UnclaimedFailureExit}: exit {exited.ExitCode} "
                    + $"({Summarize(probeOutput: exited.Output)})."
            );
        }

        var ignored = RunCrashProbeChild(ProbePolicyIgnore);
        if (
            ignored.ExitCode != 0
            || !ignored.Output.Contains("REPORTED", StringComparison.Ordinal)
            || !ignored.Output.Contains(ProbeSurvived, StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                $"The Ignore policy did not leave the child running with its report: exit {ignored.ExitCode} "
                    + $"({Summarize(probeOutput: ignored.Output)})."
            );
        }

        s_notes.Add(
            $"ExitProcess child exited {exited.ExitCode}, Ignore child ran on after its report"
        );
    }

    // Ending a process runs the application's exit handlers on whichever thread asked for that exit. Asked from inside a
    // window procedure, an exit handler that marshals to the UI thread waits for a pump standing inside the exit call, so
    // termination has to move off the reporting thread. The child prints which of the two happened; a timeout means its UI
    // thread never came back.
    private static void ProcessExitHandlerDispatchingToUiThreadDoesNotHang(
        IServiceProvider services,
        int delay
    )
    {
        var probe = RunCrashProbeChild(ProbeProcessExitDispatch);

        if (!probe.Output.Contains(HandlerCompleted, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"An exit handler that dispatches to the UI thread did not finish its work: exit {probe.ExitCode} "
                    + $"({Summarize(probeOutput: probe.Output)})."
            );
        }

        if (probe.ExitCode != UnclaimedFailureExit)
        {
            throw new InvalidOperationException(
                $"The child exited {probe.ExitCode} instead of {UnclaimedFailureExit} after its exit handler ran "
                    + $"({Summarize(probeOutput: probe.Output)})."
            );
        }

        s_notes.Add(
            $"exit handler reached the UI thread and the child exited {probe.ExitCode} inside the timeout"
        );
    }
}
