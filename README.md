# Win32BlazorWebViewAot

Hybrid Blazor/Web apps and windows that run under Native AOT.

Native AOT compiles .NET code ahead of time into machine code, so the built app runs without a just-in-time (JIT) compiler. No WinForms,
no WPF, and no COM interop that relies on reflection.

- **Any web frontend.** Razor components, plain HTML and JavaScript, React, Vue, or any other browser-side framework.
- **Direct calls between the page and .NET.** A C# method invoked from JavaScript returns its result to the awaiting caller; window
  commands — drag, minimize, close — can come from the page.
- **Native window behavior.** Rounded corners, high-DPI layout that stays crisp through live display-scale changes, mouse capture,
  drag and drop, and keyboard focus.

## Requirements

- Windows 10 or 11.
- .NET 10 SDK.
- [Microsoft Edge WebView2 Runtime](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution) — preinstalled on
  Windows 10 and 11.

## Installation

```powershell
dotnet add package Win32BlazorWebViewAot
```

Project file equivalent:

```xml
<ItemGroup>
  <PackageReference Include="Win32BlazorWebViewAot" Version="*" />
</ItemGroup>
```

## A minimal window

```csharp
using Microsoft.Extensions.DependencyInjection;
using Win32BlazorWebViewAot;

[STAThread]
internal static int Main()
{
    var services = new ServiceCollection();
    services.AddWin32BlazorWebViewAot();

    using var window = new BlazorWebViewWindow("My App")
    {
        Services = services.BuildServiceProvider(),
        HostPage = "wwwroot/index.html",
    };

    window.RootComponents.Add<App>("#app");   // A Razor component mounted at #app

    return window.Run();   // displays the window and starts the page
}
```

## Project structure

| Path | Contents |
|---|---|
| `Win32BlazorWebViewAot/` | The library and the MSBuild assets imported by consuming projects |
| `samples/` | Seven runnable apps — Blazor, HTML + JS, React, Vue — each with a native or page-drawn title bar |
| `tests/` | Unit tests, plus real-window lifetime tests |
| `docs/` | Start guide, API reference, FAQ, changelog, package notes |
| `Win32BlazorWebViewAot.slnx` | Solution covering the library, samples, and tests |

## Samples

Samples reference the library by project path rather than as a published package, so they run from the repository root:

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

## Documentation

| Document | Purpose |
|---|---|
| [Start here](docs/START.md) | Installing the package and getting a first window on screen |
| [API reference](docs/API.md) | The types and main members in use, plus the available MSBuild properties |
| [FAQ](docs/FAQ.md) | Symptom-first answers — empty window, missing keys, Release behaving differently |
| [Changelog](docs/CHANGELOG.md) | What changed in each release |
| [Package notes](docs/NUGET.md) | Short reference for the published package |

Troubleshooting starts with the [FAQ](docs/FAQ.md). Questions and bug reports belong on the
[project page on GitHub](https://github.com/YaDev/Win32BlazorWebViewAot).

## Development

Full build:

```powershell
dotnet build Win32BlazorWebViewAot.slnx
```

Unit tests:

```powershell
dotnet test tests/Win32BlazorWebViewAot.UnitTests -c Debug
```

Real-window tests:

```powershell
dotnet build tests/Win32BlazorWebViewAot.LifetimeTests -c Debug
.\tests\Win32BlazorWebViewAot.LifetimeTests\bin\Debug\net10.0-windows10.0.19041.0\Win32BlazorWebViewAot.LifetimeTests.exe
```

Single-file Native AOT publish of one sample:

```powershell
dotnet publish samples/Win32BlazorWebViewAot.Html -c Release -r win-x64 -p:PublishAot=true
```

## License

Licensed under the [MIT license](LICENSE).