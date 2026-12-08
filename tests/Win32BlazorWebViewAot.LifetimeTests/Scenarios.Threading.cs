using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Win32BlazorWebViewAot;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// Thread affinity of the window layer: the members documented as belonging to the window's own thread, and what a call from anywhere
/// else does. Add new thread-affinity scenarios here.
/// </summary>
internal static partial class Program
{
    /// <summary>
    /// <see cref="Win32Window.Title"/>, <see cref="Win32Window.Icon"/>, <see cref="Win32Window.Show"/> and
    /// <see cref="Win32Window.Hide"/> are documented as calls for the window's own thread. Each one reaches the HWND straight through, so a
    /// call from a pool thread is not stopped by Windows — what it skips is this library's own state, which carries no lock: the caption
    /// text field, the icon handles being replaced under a paint, and the visibility flag the message loop reads. Refusing the caller is
    /// the only answer that leaves both sides agreeing about the window.
    /// </summary>
    private static void WindowMembersRefuseAForeignThread(IServiceProvider services, int delay)
    {
        using var window = new Win32BlazorWebViewAot.Win32Window(
            "Win32BlazorWebViewAot.ForeignThread"
        )
        {
            QuitOnDestroy = false,
        };
        using var icon = WindowIcon.FromApplication()!;

        var accepted = new List<string>();

        foreach (
            var (name, call) in new (string Name, Action Call)[]
            {
                ("Title", () => window.Title = "written from a pool thread"),
                ("Icon", () => window.Icon = icon),
                ("Show", () => window.Show()),
                ("Hide", () => window.Hide()),
            }
        )
        {
            Exception? failure = null;
            try
            {
                Task.Run(call).GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                failure = exception is AggregateException aggregate
                    ? aggregate.InnerException!
                    : exception;
            }

            if (failure is not InvalidOperationException)
            {
                accepted.Add(
                    failure is null
                        ? $"{name} ran on a pool thread"
                        : $"{name} threw {failure.GetType().Name} instead of refusing the foreign thread"
                );
            }
        }

        if (accepted.Count > 0)
        {
            throw new InvalidOperationException(string.Join("; ", accepted));
        }

        // The same four members still work from the thread that created the window — a guard that refuses everything would pass above too.
        window.Title = "written from its own thread";
        window.Icon = icon;
        window.Show();
        window.Hide();

        if (window.IsDisposed)
        {
            throw new InvalidOperationException(
                "The window reported itself disposed during the owner-thread calls."
            );
        }
    }
}
