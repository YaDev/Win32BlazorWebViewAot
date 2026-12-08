// The two icon-creation entry points this library needs and DirectNAot does not project, declared here rather than scattered:
// everything else native goes through DirectN's generated `Functions` surface (see GlobalUsings.cs), so a call that is NOT of
// that shape should be findable in one place. Source-generated `[LibraryImport]` because the library disables runtime marshalling
// — these signatures are blittable, which is also why `fIcon` stays an int: a C# bool would pass as one byte and corrupt the call.

using System.Runtime.InteropServices;

namespace Win32BlazorWebViewAot;

/// <summary>Raw user32 icon creation, for containers parsed by <see cref="WindowIcon"/>.</summary>
internal static partial class NativeIconInterop
{
    /// <summary>Builds an HICON from one entry of a parsed .ico container. Returns zero when the entry cannot be rendered.</summary>
    [LibraryImport("user32.dll")]
    internal static unsafe partial nint CreateIconFromResourceEx(
        byte* pbIconStart,
        int cbIconData,
        int fIcon,
        uint dwVersion,
        int cxDesired,
        int cyDesired,
        uint fuFlags
    );

    /// <summary>Finds the container entry best matching a requested size. Returns its index, or zero when none can be used.</summary>
    [LibraryImport("user32.dll")]
    internal static unsafe partial int LookupIconIdFromDirectoryEx(
        byte* presbits,
        int fIcon,
        int cxDesired,
        int cyDesired,
        uint flags
    );
}
