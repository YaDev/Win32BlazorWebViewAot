using System;
using System.Runtime.InteropServices;
using Microsoft.JSInterop;

namespace Win32BlazorWebViewAot.Blazor;

/// <summary>
/// The smallest JavaScript-to-.NET call there is: one static method a page reaches with
/// <c>DotNet.invokeMethodAsync('Win32BlazorWebViewAot.Blazor', 'GetAppInfo')</c>, with no component and no
/// <see cref="IJSRuntime"/> involved.
/// </summary>
/// <remarks>
/// <para>
/// This is the other direction from what <c>Pages/Home.razor</c> does. A component calls JavaScript through
/// <see cref="IJSRuntime"/>; anything on the page — a script file such as <c>wwwroot/js/bridge.js</c>, a vendored library,
/// a bookmarklet — calls into .NET through the global <c>DotNet</c> that <c>_framework/blazor.webview.js</c> installs. Both
/// need the target to carry
/// <see cref="JSInvokableAttribute"/> and both name the declaring assembly as JS's first argument.
/// </para>
/// <para>
/// Only <c>invokeMethodAsync</c> works here. The synchronous <c>DotNet.invokeMethod</c> is a Blazor WebAssembly feature; on
/// this host it throws "isn't supported", so even a plain string like the one below arrives as a resolved promise.
/// </para>
/// <para>
/// Discovery is reflection-based, which means trimming and Native AOT drop these methods unless something roots them —
/// <c>Program.Main</c> does that with a <see cref="System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute"/>. Get it
/// wrong and the build stays green while every call answers "not found".
/// </para>
/// </remarks>
public static class DotNetBridge
{
    /// <summary>Set by <c>Program</c> so an arriving call is visible in the console; that log line is how this sample is verified.</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>Raised for the component that shows the call log, so everything on screen is rendered by Blazor.</summary>
    public static event Action<string>? InfoReturned;

    /// <summary>Returns a fact only .NET knows, to prove the value crossed the boundary rather than being invented in JS.</summary>
    [JSInvokable(nameof(GetAppInfo))]
    public static string GetAppInfo()
    {
        Log?.Invoke("GetAppInfo");

        var info =
            $".NET {Environment.Version} on {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture})";
        InfoReturned?.Invoke(info);

        return info;
    }

    /// <summary>
    /// The main window, handed over by <c>Program.Main</c>. Static because <see cref="JSInvokableAttribute"/> methods must
    /// be static; the same trick as <see cref="Log"/> above.
    /// </summary>
    public static Win32Window? Window { get; set; }

    /// <summary>
    /// Resizes the window from page code, in physical pixels. Not bounded by <see cref="Win32Window.MinWidth"/> or
    /// <see cref="Win32Window.MaxHeight"/>: those constrain sizing at the border, never a call from code.
    /// </summary>
    public static void ResizeWindow(int width, int height) => Window?.Resize(width, height);

    /// <summary>Places the window in the middle of the work area of the monitor it is on, keeping its size.</summary>
    public static void CenterWindow() => Window?.Center();

    private static WindowIcon? _appIcon;
    private static WindowIcon? _resourceIcon;
    private static int _iconStep;

    /// <summary>
    /// Swaps the window's icon live: app icon → an icon embedded under a custom name → no icon (the exe fallback).
    /// A <see cref="Win32Window.Icon"/> setter must run on the window's UI thread, and a <c>[JSInvokable]</c> call
    /// already arrives on Blazor's dispatcher, which is that thread here — no InvokeAsync needed.
    /// </summary>
    [JSInvokable(nameof(ToggleWindowIcon))]
    public static string ToggleWindowIcon()
    {
        Log?.Invoke("ToggleWindowIcon");

        if (Window is null)
        {
            return "no window attached";
        }

        _iconStep = (_iconStep + 1) % 3;
        string shown;
        switch (_iconStep)
        {
            case 0:
                // The icon the csproj named via Win32BlazorWebViewAotIcon — read back out of this assembly.
                // FromApplication returns null when no icon was embedded; the assignment then means "exe fallback".
                _appIcon ??= WindowIcon.FromApplication()!;
                Window.Icon = _appIcon;
                shown = "app.ico (from FromApplication)";
                break;
            case 1:
                // A different icon, embedded under its own logical name — per-window control.
                _resourceIcon ??= WindowIcon.FromEmbeddedResource(
                    typeof(DotNetBridge).Assembly,
                    "sample.window.ico"
                );
                Window.Icon = _resourceIcon;
                shown = "window.ico (from FromEmbeddedResource)";
                break;
            default:
                // Null hands the caption back to Windows, which falls back to the exe's native icon.
                Window.Icon = null;
                shown = "none (exe fallback)";
                break;
        }

        var message =
            _iconStep == 0 && _appIcon is null
                ? "no embedded app icon — check Win32BlazorWebViewAotIcon in the csproj"
                : $"title bar icon → {shown}";
        InfoReturned?.Invoke(message);
        return message;
    }

    /// <summary>Reports a failed call — a typo in the assembly or method name, or a click before Blazor attached.</summary>
    [JSInvokable(nameof(ReportBridgeFailure))]
    public static void ReportBridgeFailure(string message)
    {
        Log?.Invoke($"GetAppInfo failed: {message}");
        InfoReturned?.Invoke($"call failed: {message}");
    }
}
