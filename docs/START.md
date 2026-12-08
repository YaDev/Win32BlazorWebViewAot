# Start here

## What you need

- .NET 10 SDK. The library targets `net10.0-windows10.0.19041.0`, so your project must target that TFM or later, on Windows.
- The Microsoft Edge WebView2 Runtime (preinstalled on Windows 10 and 11), or a fixed-version folder. See
  [distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution). 
- Any CPU: win-x64, win-x86, win-arm64. Runtime legs are tested on x64 and x86; ARM64 publishes clean but has not been tested.

## Install

From [nuget.org](https://www.nuget.org/packages/Win32BlazorWebViewAot):

```powershell
dotnet add package Win32BlazorWebViewAot
```

Or add this to the project file:

```xml
<ItemGroup>
  <PackageReference Include="Win32BlazorWebViewAot" Version="1.2.0" />
</ItemGroup>
```

The package brings its own MSBuild defaults and the native `WebView2Loader.dll` for all three architectures.


## First window

`Program.cs`:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Win32BlazorWebViewAot;

internal static class Program
{
    [STAThread]                       // WebView2 and the composition tree are thread-affine
    private static int Main()
    {
        var services = new ServiceCollection();
        services.AddWin32BlazorWebViewAot();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();   // F12 opens DevTools, F5 reloads. Release: neither works.
#endif

        using var window = new BlazorWebViewWindow("My App")
        {
            Services = services.BuildServiceProvider(),
            HostPage = "wwwroot/index.html",
			Width = 800,
			Height = 600,
        };

        window.RootComponents.Add<App>("#app");      // Add Razor component

        return window.Run();   // shows the window, starts the page, then pumps messages until window closes
    }
}
```

`Run()` shows the window it was called on. To keep one off screen — an application that lives in the tray, or a splash that is not due yet —
call `Hide()` before `Run()`, and `Show()` when you want it; its page starts either way, so there is no blank moment. Only the window whose
`Run()` you called is shown: another window you created stays as you left it.


## Run the samples

The samples use a `ProjectReference` to the library in this repository, not the published package.

```powershell
dotnet run --project samples/Win32BlazorWebViewAot.Blazor            # Blazor app, Windows draws the title bar
dotnet run --project samples/Win32BlazorWebViewAot.BlazorBorderless  # Blazor app, page draws its own title bar
dotnet run --project samples/Win32BlazorWebViewAot.BlazorSplash      # Blazor app, splash screen until the page loads
dotnet run --project samples/Win32BlazorWebViewAot.Html              # HTML + JS, native title bar
dotnet run --project samples/Win32BlazorWebViewAot.HtmlBorderless    # HTML + JS, page-drawn title bar
dotnet run --project samples/Win32BlazorWebViewAot.React             # React + TypeScript, page-drawn title bar
dotnet run --project samples/Win32BlazorWebViewAot.Vue               # Vue 3 + TypeScript, page-drawn title bar
```

The React and Vue samples require **Node.js** — 20.19 or later, or 22.12 or later.