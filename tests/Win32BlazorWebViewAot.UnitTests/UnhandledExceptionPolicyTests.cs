using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the one knob that decides what happens to a failure no handler claimed (<see cref="Win32MessageQueue"/>).
/// Before it, the answer came from which code generator built the assembly: just-in-time compilation threw on a worker
/// thread and Native AOT exited the process inline. One default for both shapes is what these tests pin, plus the
/// fallback for a value this build does not know. Whether a policy really ends a process cannot be seen from inside the
/// process that dies, so scenarios 88 and 89 read child exit codes; here only
/// <see cref="Win32UnhandledExceptionBehavior.Ignore"/> is exercised directly — surviving the call is the assertion.
/// </summary>
public sealed class UnhandledExceptionPolicyTests
{
    [Fact]
    public void DefaultPolicy_EndsTheProcessInBothShapes() =>
        // Measured: handing the failure to the runtime ends a just-in-time process but leaves a Native AOT one running (it
        // prints the exception, raises AppDomain.UnhandledException and exits 0 at the end of its own run). Exiting is
        // therefore the only default that means the same thing in both shapes — and it is what this library has done on
        // the AOT path since v1.1.1.
        Assert.Equal(
            Win32UnhandledExceptionBehavior.ExitProcess,
            Win32MessageQueue.UnhandledExceptionPolicy
        );

    [Fact]
    public void TryResolvePolicy_EveryDefinedValue_ResolvesToItself()
    {
        // No value is remapped, so the resolution does not depend on which runtime this assembly runs on: an application that
        // picks a behavior gets it under just-in-time compilation and under Native AOT alike.
        foreach (var behavior in Enum.GetValues<Win32UnhandledExceptionBehavior>())
        {
            Assert.True(Win32MessageQueue.TryResolvePolicy(behavior, out var resolved));
            Assert.Equal(behavior, resolved);
        }
    }

    [Fact]
    public void TryResolvePolicy_ValueFromANewerBuild_FallsBackToTheDefault()
    {
        Assert.False(
            Win32MessageQueue.TryResolvePolicy(
                (Win32UnhandledExceptionBehavior)99,
                out var resolved
            )
        );
        Assert.Equal(Win32UnhandledExceptionBehavior.ExitProcess, resolved);

        // A cast of any other number is the same mistake.
        Assert.False(
            Win32MessageQueue.TryResolvePolicy((Win32UnhandledExceptionBehavior)(-1), out resolved)
        );
        Assert.Equal(Win32UnhandledExceptionBehavior.ExitProcess, resolved);
    }

    [Fact]
    public void Policy_IsReadableAndWritable()
    {
        var original = Win32MessageQueue.UnhandledExceptionPolicy;
        try
        {
            Win32MessageQueue.UnhandledExceptionPolicy =
                Win32UnhandledExceptionBehavior.ExitProcess;
            Assert.Equal(
                Win32UnhandledExceptionBehavior.ExitProcess,
                Win32MessageQueue.UnhandledExceptionPolicy
            );
        }
        finally
        {
            Win32MessageQueue.UnhandledExceptionPolicy = original;
        }
    }

    [Fact]
    public void RethrowAsUnhandled_Ignore_KeepsTheCallerRunning()
    {
        var original = Win32MessageQueue.UnhandledExceptionPolicy;
        try
        {
            Win32MessageQueue.UnhandledExceptionPolicy = Win32UnhandledExceptionBehavior.Ignore;

            // Reaching the assertion is the proof: either policy would have taken this test host down with it.
            Win32MessageQueue.RethrowAsUnhandled(
                new InvalidOperationException("Policy says ignore.")
            );

            Assert.Equal(
                Win32UnhandledExceptionBehavior.Ignore,
                Win32MessageQueue.UnhandledExceptionPolicy
            );
        }
        finally
        {
            Win32MessageQueue.UnhandledExceptionPolicy = original;
        }
    }
}
