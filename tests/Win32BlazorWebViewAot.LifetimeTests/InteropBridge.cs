using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.JSInterop;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// The .NET side of a call that starts in JavaScript, for scenario 44: page code calls these through
/// <c>DotNet.invokeMethodAsync</c>, with no component and no Razor anywhere on the path.
/// </summary>
/// <remarks>
/// <para>
/// The two methods differ in exactly one thing, which is what makes the scenario able to name a cause instead of only a
/// symptom. <see cref="EchoAsync"/> answers with a reference type; <see cref="SumAsync"/> answers with a value type boxed out
/// of its <see cref="Task{TResult}"/>. Under Native AOT that box is the difference between a reply and silence: Blazor reads
/// the result off a non-generic <see cref="Task"/> through <c>TaskGenericsUtil.TaskResultGetter&lt;T&gt;</c>, which it builds with
/// <c>MakeGenericType</c> plus <c>Activator.CreateInstance</c>, and an instantiation nothing roots has no native code to run. The
/// exception then dies on an internal continuation, so the page is never told anything — its promise simply never settles.
/// </para>
/// <para>
/// Like the samples, these methods survive trimming only because <c>Program.Main</c> names this type in a
/// <see cref="System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute"/>; nothing calls them directly.
/// </para>
/// </remarks>
public static class InteropBridge
{
    private static readonly List<string> s_calls = [];

    /// <summary>
    /// What arrived on the .NET side, in order. A page that never gets an answer and a page that never sent a call are different
    /// failures, and this is the only way to tell them apart from the harness.
    /// </summary>
    public static string[] Seen()
    {
        lock (s_calls)
        {
            return [.. s_calls];
        }
    }

    public static void Reset()
    {
        lock (s_calls)
        {
            s_calls.Clear();
        }
    }

    /// <summary>The control: arguments in, reference-type answer back. This one has always worked under AOT.</summary>
    [JSInvokable(nameof(EchoAsync))]
    public static Task<string> EchoAsync(string text)
    {
        Record($"EchoAsync({text})");
        return Task.FromResult("echo " + text);
    }

    /// <summary>Arguments in, value-type answer back — the shape that hung silently in Native AOT builds.</summary>
    [JSInvokable(nameof(SumAsync))]
    public static async Task<int> SumAsync(int first, int second)
    {
        Record($"SumAsync({first}, {second})");

        // Slow on purpose, like the sample: a reply that arrives late must still arrive, and an await is what puts the result
        // through the boxed path this scenario is about.
        await Task.Delay(150).ConfigureAwait(false);
        return first + second;
    }

    private static void Record(string call)
    {
        lock (s_calls)
        {
            s_calls.Add(call);
        }
    }
}
