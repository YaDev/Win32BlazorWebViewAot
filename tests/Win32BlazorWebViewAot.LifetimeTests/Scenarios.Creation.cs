using System;
using System.Collections.Generic;
using Win32BlazorWebViewAot;
using HWND = DirectN.HWND;
using SIZE = DirectN.SIZE;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// Message routing during window creation: who owns a message that arrives while <c>CreateWindowExW</c> is still running.
/// Add new creation/routing scenarios here.
/// </summary>
internal static partial class Program
{
    private const uint WmSize = 0x0005;

    /// <summary>
    /// Regression: the window procedure consulted a thread-static "currently creating" marker before the HWND table, so any
    /// message delivered inside a creation sequence was handed to the window under construction — and adopting its handle
    /// overwrote that window's own <see cref="Win32Window.Handle"/> with someone else's. Today nothing sends such a message
    /// on purpose; this drives one deliberately, which is what an owned or child window, or a hook, would do.
    /// </summary>
    private static void CreationDoesNotStealAnExistingWindow(IServiceProvider services, int delay)
    {
        var existing = new ResizeCountingWindow("Win32BlazorWebViewAot.RoutingProbe")
        {
            QuitOnDestroy = false,
        };

        try
        {
            existing.Show();
            Pump.For(TimeSpan.FromMilliseconds(200));

            // Showing the probe raises resizes of its own, so delivery is measured as a delta from here.
            var shown = existing.ResizeCount;

            // Creating the second window sends a WM_SIZE to the first from inside its own OnCreate.
            var second = new CreationTimeSenderWindow(existing.Handle) { QuitOnDestroy = false };

            if (existing.ResizeCount != shown + 1)
            {
                throw new InvalidOperationException(
                    $"The message sent during creation reached the probe window {existing.ResizeCount - shown} time(s), expected exactly 1."
                );
            }

            // The theft signature: a window answering for a handle that is not its own. Creation legitimately adopts the
            // live handle, so every value recorded here must be the handle the window ended up with.
            AssertHandledOnlyItself(existing);
            AssertHandledOnlyItself(second);

            if (second.HandleDuringSend != second.Handle)
            {
                throw new InvalidOperationException(
                    $"The new window's Handle was overwritten with the other window's during creation "
                        + $"({second.HandleDuringSend.Value:x} instead of {second.Handle.Value:x})."
                );
            }

            // Afterwards both windows must still route their own messages, and only their own.
            var probeTotal = existing.ResizeCount;
            var secondTotal = second.ResizeCount;

            _ = SendMessageW(second.Handle, WmSize, IntPtr.Zero, 0);
            Pump.For(TimeSpan.FromMilliseconds(200));

            if (second.ResizeCount != secondTotal + 1)
            {
                throw new InvalidOperationException(
                    "The created window does not receive its own messages afterwards."
                );
            }

            if (existing.ResizeCount != probeTotal)
            {
                throw new InvalidOperationException(
                    "The probe window picked up a message addressed to the other window."
                );
            }

            AssertHandledOnlyItself(existing);
            AssertHandledOnlyItself(second);

            second.Close();
            WaitFor(
                () => second.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the created window to close"
            );
        }
        finally
        {
            existing.Close();
            WaitFor(
                () => existing.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the probe window to close"
            );
        }
    }

    private static void AssertHandledOnlyItself(ResizeCountingWindow window)
    {
        foreach (var handledAs in window.HandledAs)
        {
            if (handledAs != window.Handle.Value)
            {
                throw new InvalidOperationException(
                    $"{window.GetType().Name} answered a message as {handledAs:x}, which is not its own handle {window.Handle.Value:x}."
                );
            }
        }
    }

    /// <summary>
    /// a field your own constructor assigns does not exist yet when a creation-time override runs, because
    /// <c>CreateWindowExW</c> sends <c>WM_CREATE</c> before any derived constructor body executes. Both halves of the contract are
    /// pinned here: <see cref="Win32Window.OnCreate"/> still answers inside creation — so it must see this field as null, and that is a
    /// documented limit rather than a bug — while <see cref="Win32Window.OnConstructed"/> arrives from a posted message, which no loop can
    /// retrieve until the thread pumps, by which point every constructor for the object has returned.
    /// </summary>
    private static void ConstructedHookFollowsTheConstructor(IServiceProvider unused, int delay)
    {
        var window = new ConstructionOrderWindow { QuitOnDestroy = false };

        try
        {
            // Construction is already over when the ctor returns: WM_CREATE was answered inside CreateWindowExW, which is before this
            // class's own constructor body ran. Seeing null here is the documented contract, not a defect — it is what OnConstructed is for.
            if (window.SeenInOnCreate is not null)
            {
                throw new InvalidOperationException(
                    $"OnCreate saw '{window.SeenInOnCreate}' but the derived field is assigned after base(), so WM_CREATE must have been "
                        + "answered later than CreateWindowExW sends it. If creation really moved, revisit what OnCreate may read."
                );
            }

            Pump.For(TimeSpan.FromMilliseconds(200));

            if (!window.ConstructedRaised)
            {
                throw new InvalidOperationException(
                    "The window finished constructing and the thread pumped messages, but OnConstructed never ran. It is raised from a "
                        + "message posted during construction, so it has to arrive on the first pump after that."
                );
            }

            if (window.SeenInOnConstructed != ConstructionOrderWindow.Marker)
            {
                throw new InvalidOperationException(
                    $"OnConstructed saw '{window.SeenInOnConstructed ?? "null"}' instead of '{ConstructionOrderWindow.Marker}'. The hook exists "
                        + "precisely because it runs after the constructor, so a derived field must hold its value there."
                );
            }

            s_notes.Add(
                $"OnCreate saw '{window.SeenInOnCreate ?? "null"}'; OnConstructed saw '{window.SeenInOnConstructed}'"
            );
        }
        finally
        {
            window.Close();
            WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the probe window to close");
        }
    }

    /// <summary>
    /// A window whose only state is a field assigned in the constructor body — after <c>base()</c>, which is where the hazard lives.
    /// Field initializers would run before <c>base()</c> and prove nothing.
    /// </summary>
    private sealed class ConstructionOrderWindow : Win32Window
    {
        public const string Marker = "constructed";

        private readonly string? _lateAssigned;

        public ConstructionOrderWindow()
            : base("Win32BlazorWebViewAot.ConstructionOrder")
        {
            _lateAssigned = Marker;
        }

        /// <summary>What the field held while <see cref="OnCreate"/> ran.</summary>
        public string? SeenInOnCreate { get; private set; }

        /// <summary>What the field held while <see cref="OnConstructed"/> ran.</summary>
        public string? SeenInOnConstructed { get; private set; }

        /// <summary>Whether the deferred hook ran at all.</summary>
        public bool ConstructedRaised { get; private set; }

        protected override void OnCreate()
        {
            base.OnCreate();
            SeenInOnCreate = _lateAssigned;
        }

        protected override void OnConstructed()
        {
            base.OnConstructed();
            ConstructedRaised = true;
            SeenInOnConstructed = _lateAssigned;
        }
    }

    /// <summary>
    /// A message posted from outside must not destroy a window or run its construction hook twice. Both private messages once
    /// sat on fixed <c>WM_APP</c> slots, so any process posting to the HWND could name them: one carrying the dispose slot
    /// tore the window down, one carrying the constructed slot re-ran the hook. They are registered ids now, and a dispose
    /// request carries a token of its own.
    /// </summary>
    private static void ForeignMessageCannotDestroyOrReRunAWindow(
        IServiceProvider unused,
        int delay
    )
    {
        var window = new ConstructedCountingWindow { QuitOnDestroy = false };

        try
        {
            Pump.For(TimeSpan.FromMilliseconds(200));

            if (window.ConstructedCount != 1)
            {
                throw new InvalidOperationException(
                    $"OnConstructed ran {window.ConstructedCount} time(s) for one window; the documented count is exactly once."
                );
            }

            // The two slots these messages used to occupy. Nothing claims them now, so each falls through to DefWindowProcW.
            PostForeign(window, ExtraWindowMessages.WM_APP + 1);
            PostForeign(window, ExtraWindowMessages.WM_APP + 2);

            // The ids in use: the constructed one again — a repeat must not run the hook twice — and a dispose request carrying
            // no token, which is what a post from outside this library looks like.
            PostForeign(window, PrivateMessages.Constructed);
            PostForeign(window, PrivateMessages.DisposeRequested);

            Pump.For(TimeSpan.FromMilliseconds(500));

            if (window.IsDisposed)
            {
                throw new InvalidOperationException(
                    "A posted message destroyed the window. A dispose request is answered only when its lParam carries this "
                        + "window's token, so an untagged post has to be dropped."
                );
            }

            if (window.ConstructedCount != 1)
            {
                throw new InvalidOperationException(
                    $"OnConstructed ran {window.ConstructedCount} time(s) after foreign posts; the guard is a flag set on the "
                        + "first arrival, so later ones change nothing."
                );
            }

            s_notes.Add(
                "posts to both old slots and both registered ids: window alive, OnConstructed still ran once"
            );
        }
        finally
        {
            // The window's own disposal still has to work after all that.
            window.Dispose();
            WaitFor(
                () => window.IsDisposed,
                TimeSpan.FromSeconds(30),
                "the probe window to dispose"
            );
        }
    }

    /// <summary>Posts one message with no wParam and no lParam — the shape a request from another process has.</summary>
    private static void PostForeign(Win32Window window, uint message)
    {
        if (PostMessageW(window.Handle.Value, message, IntPtr.Zero, IntPtr.Zero) == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                $"PostMessageW for message 0x{message:X} failed; the window may already be gone."
            );
        }
    }

    /// <summary>A window that counts how often its construction hook ran.</summary>
    private sealed class ConstructedCountingWindow : Win32Window
    {
        public ConstructedCountingWindow()
            : base("Win32BlazorWebViewAot.ForeignMessageProbe") { }

        /// <summary>How many times <see cref="OnConstructed"/> has run.</summary>
        public int ConstructedCount { get; private set; }

        protected override void OnConstructed()
        {
            base.OnConstructed();
            ConstructedCount++;
        }
    }

    /// <summary>A plain window that counts resizes and records the handle it believed it had while handling each one.</summary>
    private class ResizeCountingWindow(string title) : Win32Window(title)
    {
        public int ResizeCount { get; private set; }

        /// <summary>The value of <see cref="Win32Window.Handle"/> at every resize this window handled.</summary>
        public List<nint> HandledAs { get; } = [];

        protected override void OnResized(bool isMinimized, bool isMaximized, SIZE clientSize)
        {
            base.OnResized(isMinimized, isMaximized, clientSize);
            ResizeCount++;
            HandledAs.Add(Handle.Value);
        }
    }

    /// <summary>
    /// A window that sends a message to an existing one from inside its own creation sequence, and records the handle it
    /// believed it had at that moment.
    /// </summary>
    private sealed class CreationTimeSenderWindow(HWND other)
        : ResizeCountingWindow("Win32BlazorWebViewAot.RoutingSecond")
    {
        public HWND HandleDuringSend { get; private set; }

        protected override void OnCreate()
        {
            base.OnCreate();

            // Sent, not posted: it reaches the other window's procedure right here, while this one is still being created.
            _ = SendMessageW(other, WmSize, IntPtr.Zero, 0);
            HandleDuringSend = Handle;
        }
    }
}
