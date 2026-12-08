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
using Win32BlazorWebViewAot;
using DROPEFFECT = DirectN.DROPEFFECT;
using Functions = DirectN.Functions;
using HWND = DirectN.HWND;
using IDropTarget = DirectN.IDropTarget;
using MODIFIERKEYS_FLAGS = DirectN.MODIFIERKEYS_FLAGS;
using PEEK_MESSAGE_REMOVE_TYPE = DirectN.PEEK_MESSAGE_REMOVE_TYPE;
using POINT = DirectN.POINT;
using POINTL = DirectN.POINTL;
using SET_WINDOW_POS_FLAGS = DirectN.SET_WINDOW_POS_FLAGS;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// Scenarios 33 and 36: the OLE drop registration - take-over of an occupied slot, ownership across host replacement,
/// and what the target answers when there is no browser behind it. Add new drag & drop scenarios here.
/// </summary>
internal static partial class Program
{
    /// <summary>
    /// Regression: when a host found the window's drop slot already taken, OLE answered DRAGDROP_E_ALREADYREGISTERED
    /// and the old code treated that as a successful take-over — it stored its own target while OLE kept routing drops to
    /// the previous one. Worse, when that replaced host later retired it revoked the registration outright, so the newer
    /// owner silently accepted no files at all.
    ///
    /// Composition allows only one visual per HWND, so two hosts cannot literally share a window here; the scenario
    /// reproduces both halves on separate windows instead. First, a host initializes against a slot an earlier target
    /// never revoked and must end up actually registered. Second, a window whose composition owner has been replaced —
    /// exactly what AttachComposition does when a view is recreated — must keep its drop registration when the retired
    /// host disposes.
    /// </summary>
    private static void ReplacedDropTargetKeepsRegistration(IServiceProvider services, int delay)
    {
        // OLE must be initialized on this thread before any raw registration, exactly as a host does around its own.
        OleApartment.AddRef();
        try
        {
            TakeOverOccupiedDropSlot();
            RetiredHostKeepsSuccessorsRegistration();
        }
        finally
        {
            OleApartment.Release();
        }
    }

    /// <summary>
    /// A registration made here and never revoked stands in for a leaked slot. Initializing a host against it used to
    /// throw (or, when OLE answered ALREADYREGISTERED, store a target OLE would never route drops to); now the host
    /// revokes the stale entry and binds itself.
    /// </summary>
    private static void TakeOverOccupiedDropSlot()
    {
        using var window = new Win32Window("Win32BlazorWebViewAot.DropTargetTakeover")
        {
            QuitOnDestroy = false,
        };

        var stale = new CompositionDropTarget(window.Handle, () => null);
        var staleResult = Functions.RegisterDragDrop(window.Handle, stale);
        if (staleResult.IsError)
        {
            throw new InvalidOperationException(
                $"Setting up the stale drop registration failed with 0x{staleResult.Value:x8}."
            );
        }

        try
        {
            using var host = new CompositionWebViewHost(window);
            if (!host.AllowDrop)
            {
                throw new InvalidOperationException(
                    "A host that took over an occupied drop slot did not report drops as enabled."
                );
            }
        }
        finally
        {
            // Revoking whatever is bound at the end is best-effort cleanup for both the stale and the host registration.
            _ = Functions.RevokeDragDrop(window.Handle);
        }
    }

    /// <summary>
    /// The ownership rule: once another host holds the window's composition, the drop registration belongs to that one,
    /// so disposing the replaced host must not revoke it — doing so left the newer owner silently accepting no files.
    /// </summary>
    private static void RetiredHostKeepsSuccessorsRegistration()
    {
        using var window = new Win32Window("Win32BlazorWebViewAot.DropTargetRetired")
        {
            QuitOnDestroy = false,
        };
        using var successorWindow = new Win32Window("Win32BlazorWebViewAot.DropTargetSuccessor")
        {
            QuitOnDestroy = false,
        };

        var retiring = new CompositionWebViewHost(window); // clean registration on this HWND
        CompositionWebViewHost? successor = null;
        try
        {
            successor = new CompositionWebViewHost(successorWindow);
            window.AttachComposition(successor); // the replacement: ownership of the window's slots moves to the newer host

            retiring.Dispose(); // must leave a registration it no longer owns in place
            retiring = null;

            // Probe: revoking succeeds only while something is still registered on this HWND. DRAGDROP_E_NOTREGISTERED
            // means the retired host revoked its successor and drops would stop working after a view recreation.
            Pump.For(TimeSpan.FromMilliseconds(200));

            // Probe by registering a throwaway target: an occupied slot answers ALREADYREGISTERED (or INVALIDHWND when the
            // window's composition changed since the registration was made), while a slot the retired host revoked accepts
            // the new target with S_OK — proof that nothing was left protecting the successor.
            var probeTarget = new CompositionDropTarget(window.Handle, () => null);
            var probe = Functions.RegisterDragDrop(window.Handle, probeTarget);
            _ = Functions.RevokeDragDrop(window.Handle); // unbind the probe target whichever way the probe went

            if (probe.IsSuccess)
            {
                throw new InvalidOperationException(
                    "After the replaced host retired, nothing was registered for drops on this window: it revoked a "
                        + "registration its successor owns, so a view recreation would silently stop accepting files."
                );
            }

            const int DragdropAlreadyRegistered = unchecked((int)0x80040100);
            const int DragdropInvalidHwnd = unchecked((int)0x80040101);
            if (probe.Value is not (DragdropAlreadyRegistered or DragdropInvalidHwnd))
            {
                throw new InvalidOperationException(
                    $"The drop-registration probe failed with 0x{probe.Value:x8}."
                );
            }
        }
        finally
        {
            retiring?.Dispose();
            successor?.Dispose();
            Pump.For(TimeSpan.FromMilliseconds(200));
        }
    }

    /// <summary>
    /// What a construction that failed leaves behind. A view subscribes to its message queue, and may install that queue's
    /// synchronization context on the thread, before the composition host is built. Neither was undone when building the host
    /// threw: the subscription kept the abandoned view alive and still answering the queue, and the thread went on carrying a
    /// context whose work goes to a view nobody holds. The failure forced here comes from a window whose handle is already
    /// destroyed, which is one step before drop registration — see the note on scenario 84 in the plan ledger for why a real
    /// registration failure cannot be produced inside one process.
    /// </summary>
    private static void AbandonedViewLeavesNothingBehind(IServiceProvider services, int delay)
    {
        Exception? threadFailure = null;
        var observed = "not reached";

        // A thread of its own, because the harness main thread already carries a context from the views it has hosted and a
        // rollback there would be invisible.
        var worker = new Thread(() =>
        {
            try
            {
                if (SynchronizationContext.Current is not null)
                {
                    var started = SynchronizationContext.Current.GetType().Name;
                    throw new InvalidOperationException(
                        $"This thread starts with {started} installed, so a restored context would prove nothing."
                    );
                }

                var window = new Win32Window("Win32BlazorWebViewAot.AbandonedView")
                {
                    QuitOnDestroy = false,
                };
                window.Show();
                Pump.For(TimeSpan.FromMilliseconds(100));

                var queue = Win32MessageQueue.GetOrCreateForCurrentThread();
                window.Dispose(); // the handle is gone, so building a composition host for it now fails

                var outcome = TryBuildAView(window, queue);
                if (outcome is null)
                {
                    throw new InvalidOperationException(
                        "A view built for a destroyed window constructed without throwing, so this scenario rolled back nothing."
                    );
                }

                observed = $"constructor threw {outcome.GetType().Name}";
                if (SynchronizationContext.Current is not null)
                {
                    throw new InvalidOperationException(
                        $"The abandoned view left {SynchronizationContext.Current.GetType().Name} installed on this thread; "
                            + "a constructor that gives up has to put the thread back as it found it."
                    );
                }

                Pump.For(TimeSpan.FromMilliseconds(100)); // let anything still in flight from the failed attempt arrive
            }
            catch (Exception exception)
            {
                threadFailure = exception;
            }
        })
        {
            IsBackground = true,
        };

        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        if (!worker.Join(TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException(
                "The thread building the abandoned view did not finish."
            );
        }

        if (threadFailure is not null)
        {
            throw new InvalidOperationException(
                $"The abandoned-view check failed ({observed}).",
                threadFailure
            );
        }

        // The same rule seen from a window that works: registration succeeded, so nothing is recorded as failed, and turning
        // drops off and back on still binds a target the window can use.
        using var live = new Win32Window("Win32BlazorWebViewAot.AbandonedViewLive")
        {
            QuitOnDestroy = false,
        };
        using var host = new CompositionWebViewHost(live);
        if (host.DropRegistrationFailure is not null)
        {
            throw new InvalidOperationException(
                $"A host that registered for drops still reported a failure: {host.DropRegistrationFailure.Message}"
            );
        }

        if (!host.AllowDrop)
        {
            throw new InvalidOperationException(
                "A host built for a live window does not accept drops."
            );
        }

        host.AllowDrop = false;
        host.AllowDrop = true;
        if (!host.AllowDrop || host.DropRegistrationFailure is not null)
        {
            throw new InvalidOperationException(
                $"Drops turned back on without a working target (AllowDrop={host.AllowDrop}, "
                    + $"failure={host.DropRegistrationFailure?.Message ?? "none"})."
            );
        }
    }

    /// <summary>Builds a view that is expected to fail, and reports what its constructor drew.</summary>
    private static Exception? TryBuildAView(Win32Window window, Win32MessageQueue queue)
    {
        try
        {
            new BlazorWebView(window, queue);
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    /// <summary>
    /// Regression: with no controller behind it — before startup, or after the browser died mid-drag — the target returned
    /// S_OK from DragEnter and DragOver while leaving <c>pdwEffect</c> exactly as the source offered it. The source therefore
    /// drew a copy/move cursor over a window that was going to refuse the drop; only <c>Drop</c> refused honestly.
    /// All four now answer "nothing", so the cursor matches the outcome.
    /// </summary>
    private static void DropTargetRefusesWithoutBrowser(IServiceProvider services, int delay)
    {
        using var window = new Win32Window("Win32BlazorWebViewAot.DropTargetNoBrowser")
        {
            QuitOnDestroy = false,
        };
        window.Show();
        Pump.For(TimeSpan.FromMilliseconds(150));

        var target = new CompositionDropTarget(window.Handle, () => null);
        var point = new POINTL { x = 10, y = 10 };

        foreach (var offered in new[] { DROPEFFECT.DROPEFFECT_COPY, DROPEFFECT.DROPEFFECT_MOVE })
        {
            // DragEnter: the effect the source is told about decides the cursor it draws.
            var enterEffect = offered;
            var entered = ((IDropTarget)target).DragEnter(
                null!,
                (MODIFIERKEYS_FLAGS)0,
                point,
                ref enterEffect
            );
            if (!entered.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"DragEnter failed with 0x{entered.Value:x8} instead of refusing politely."
                );
            }

            if (enterEffect != DROPEFFECT.DROPEFFECT_NONE)
            {
                throw new InvalidOperationException(
                    $"DragEnter left the effect as {enterEffect}: the source will advertise a drop over a window with no browser."
                );
            }

            // DragOver repeats the negotiation on every move, so it has to refuse the same way.
            var overEffect = offered;
            var over = ((IDropTarget)target).DragOver((MODIFIERKEYS_FLAGS)0, point, ref overEffect);
            if (!over.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"DragOver failed with 0x{over.Value:x8} instead of refusing politely."
                );
            }

            if (overEffect != DROPEFFECT.DROPEFFECT_NONE)
            {
                throw new InvalidOperationException(
                    $"DragOver left the effect as {overEffect}: the cursor keeps promising a drop that will be refused."
                );
            }

            // DragLeave has no effect to negotiate, but it must still let the drag end cleanly.
            var leave = ((IDropTarget)target).DragLeave();
            if (!leave.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"DragLeave failed with 0x{leave.Value:x8}; a source would wait on a stuck cursor."
                );
            }

            // Drop was the one sibling that refused correctly. Pinned so the three cannot drift apart again.
            var dropEffect = offered;
            var dropped = ((IDropTarget)target).Drop(
                null!,
                (MODIFIERKEYS_FLAGS)0,
                point,
                ref dropEffect
            );
            if (!dropped.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Drop failed with 0x{dropped.Value:x8} instead of refusing politely."
                );
            }

            if (dropEffect != DROPEFFECT.DROPEFFECT_NONE)
            {
                throw new InvalidOperationException(
                    $"Drop reported {dropEffect} although nothing could have been accepted."
                );
            }
        }
    }
}
