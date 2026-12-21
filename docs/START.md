# Start here

This guide creates a minimal Blazor Hybrid application that hosts a Razor component in a native Windows window. It uses the
published `Win32BlazorWebViewAot` package. If you are working in this repository, you can also run the included samples;
those use a `ProjectReference` instead of the package.

## What you need

- **Windows and the .NET 10 SDK.** The library targets `net10.0-windows10.0.19041.0`.
- **Microsoft Edge WebView2 Runtime.** It comes preinstalled on Windows 11 and you can install it if it is not already present, or provide a fixed-version folder. See
  [WebView2 distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution).

## Install the package

From your project directory, run:

```powershell
dotnet add package Win32BlazorWebViewAot
```

Or add this `PackageReference` to your project file:

```xml
<ItemGroup>
  <PackageReference Include="Win32BlazorWebViewAot" />
</ItemGroup>
```

The package includes its MSBuild defaults and the native `WebView2Loader.dll` for all three architectures (x64, x86 & ARM64).


## Create your app

The example uses `MyApp` as the project and namespace name. Create these
files:

```text
MyApp/
  MyApp.csproj
  Program.cs
  App.razor
  wwwroot/
    index.html
```

### 1. Project file

`MyApp.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk.Razor">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <RootNamespace>MyApp</RootNamespace>
    <AssemblyName>MyApp</AssemblyName>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Win32BlazorWebViewAot" />
  </ItemGroup>

  <ItemGroup>
    <!-- Razor static web assets do not copy to a WinExe output folder automatically. -->
    <Content Update="wwwroot\**" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
```

### 2. Startup code

`Program.cs`:

```csharp
using System;
using Microsoft.Extensions.DependencyInjection;
using MyApp;
using Win32BlazorWebViewAot;

internal static class Program
{
    [STAThread] // Required by the Win32 window and WebView2 thread model.
    private static int Main()
    {
        var services = new ServiceCollection();
        services.AddWin32BlazorWebViewAot();

#if DEBUG
        services.AddBlazorWebViewDeveloperTools(); // F12 opens DevTools; F5 reloads in Debug.
#endif

        using var window = new BlazorWebViewWindow("My App")
        {
            Services = services.BuildServiceProvider(),
            HostPage = "wwwroot/index.html",
            Width = 800,
            Height = 600,
        };

        window.RootComponents.Add<App>("#app"); // Mount App at the element with id="app".

        return window.Run(); // Show the window, start the page, and pump messages until it closes.
    }
}
```

The important startup steps are:

- `AddWin32BlazorWebViewAot()` registers the library's services.
- `Services` supplies the dependency-injection container to the window.
- `HostPage` identifies the HTML file that hosts the Blazor application.
- `RootComponents.Add<App>("#app")` mounts your root component at the matching HTML element.
- `Run()` shows this window, starts its page, and processes window messages until the window closes. It does not show other
  windows you created.

### 3. Root component

`App.razor`:

```razor
@namespace MyApp

<h1>Hello from Win32BlazorWebViewAot</h1>
<p>This Blazor component is running in a native window.</p>
```

The component does not need a router for this minimal example because `RootComponents.Add` mounts it directly.

### 4. Host page

`wwwroot/index.html`:

```html
<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <meta http-equiv="Content-Security-Policy" content="default-src 'self'; base-uri 'self'; object-src 'none'" />
    <title>My App</title>
    <base href="/" />
</head>
<body>
    <div id="app">Loading...</div>
    <script src="_framework/blazor.webview.js"></script>
</body>
</html>
```

The `#app` element is the mount point used by `RootComponents.Add<App>("#app")`. The script loads Blazor's WebView
integration. The CSP is the same starting policy used by the repository samples; see
[Content Security Policy](API.md#content-security-policy) for details.

## Build, run, and verify

From the `MyApp` directory, run:

```powershell
dotnet restore
dotnet build
dotnet run
```

A successful run opens an 800 × 600 window titled **My App**. The page displays “Hello from Win32BlazorWebViewAot” and the
supporting paragraph. In a Debug build, F12 opens DevTools and F5 reloads the page; these features are disabled in Release
builds.

To hide a window before calling `Run()` — for example, for a tray application or a delayed splash screen — call `Hide()`
before `Run()` and call `Show()` when you want it to appear. The page starts either way, so a later `Show()` displays a
loaded page. Only the window whose `Run()` you called is shown; other windows keep their current visibility state.

## Run the repository samples

Run these commands from the repository root. The samples use a `ProjectReference` to the library in this repository, not
the published package. Their project files include the repository's build imports because a raw `ProjectReference` does not
import the package's build files.

```powershell
dotnet run --project samples/Win32BlazorWebViewAot.Blazor            # Blazor app with a native title bar
dotnet run --project samples/Win32BlazorWebViewAot.BlazorBorderless  # Blazor app with a page-drawn title bar
dotnet run --project samples/Win32BlazorWebViewAot.BlazorSplash      # Splash screen until the page is ready
dotnet run --project samples/Win32BlazorWebViewAot.Html              # HTML and JavaScript with a native title bar
dotnet run --project samples/Win32BlazorWebViewAot.HtmlBorderless    # HTML and JavaScript with a page-drawn title bar
dotnet run --project samples/Win32BlazorWebViewAot.React             # React and TypeScript with a page-drawn title bar
dotnet run --project samples/Win32BlazorWebViewAot.Vue               # Vue 3 and TypeScript with a page-drawn title bar
```

The React and Vue samples require **Node.js 20.19 or later, or 22.12 or later**.

To verify that the repository itself builds, run:

```powershell
dotnet build Win32BlazorWebViewAot.slnx
```

## Next steps

- Read [API.md](API.md) for window, view, browser-setting, and MSBuild details.
- Use [FAQ.md](FAQ.md) when startup, publishing, or window behavior does not match your expectations.
- See [NUGET.md](NUGET.md) for the package contents and dependencies.
