using System.Runtime.InteropServices;
using DirectN;
using Win32BlazorWebViewAot;
using Xunit;
// The library aliases DirectN's P/Invoke surface under this name; the test project has no global usings of its own.
using Native = DirectN.Functions;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the check behind window-class registration. Registering a name another component already took answers
/// <c>ERROR_CLASS_ALREADY_EXISTS</c>, and accepting that answer means every window created here binds to that component's window
/// procedure — its messages then go to a routing table this library never sees. The rule under test: an existing class counts only when
/// it answers to this library's own procedure. Registration itself needs no window, so these run without a message loop.
/// </summary>
public sealed class WindowProcedureTests
{
    [Fact]
    public void ClassUsesProcedure_NameNobodyRegistered_IsFalse()
    {
        Assert.False(WindowProcedure.ClassUsesProcedure(DecoyName, 0x1000));
    }

    [Fact]
    public void ClassUsesProcedure_OwnClassAndOwnProcedure_IsTrue()
    {
        WindowProcedure.EnsureRegistered();

        Assert.True(
            WindowProcedure.ClassUsesProcedure(
                WindowProcedure.ClassName,
                WindowProcedure.ProcedurePointer
            )
        );
    }

    [Fact]
    public void ClassUsesProcedure_ClassExistsButProcedureIsAnother_IsFalse()
    {
        // A class registered here under a name of its own, then asked about as if it were somebody else's.
        RegisterDecoy(WindowProcedure.ProcedurePointer);

        Assert.False(WindowProcedure.ClassUsesProcedure(DecoyName, 0x1000));
        Assert.True(
            WindowProcedure.ClassUsesProcedure(DecoyName, WindowProcedure.ProcedurePointer)
        );
    }

    private const string DecoyName = "Win32BlazorWebViewAot.UnitTests.DecoyClass";

    private static void RegisterDecoy(nint procedure)
    {
        var className = NativeText.From(DecoyName);
        try
        {
            var windowClass = new WNDCLASSW
            {
                style = 0,
                lpfnWndProc = procedure,
                hInstance = (HINSTANCE)(nint)Native.GetModuleHandleW(default),
                lpszClassName = className.Value,
            };

            // Already registered by an earlier test in this process: the point is only that the name exists.
            if (Native.RegisterClassW(in windowClass) == 0 && Marshal.GetLastWin32Error() != 1410)
            {
                throw new InvalidOperationException(
                    $"Registering the decoy class failed with Win32 error {Marshal.GetLastWin32Error()}."
                );
            }
        }
        finally
        {
            className.Dispose();
        }
    }
}
