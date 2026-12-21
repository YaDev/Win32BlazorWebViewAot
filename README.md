# Win32BlazorWebViewAot

Build lightweight Native AOT apps with Blazor Hybrid or embed other web frontends in your existing Native AOT apps.

Win32BlazorWebViewAot hosts Blazor Hybrid and other web frontends in native Windows windows and supports Native AOT
publishing. **Thoroughly tested** with unit tests and real-window application tests—see
[Development](#development).

## Features

- **Lightweight Blazor Hybrid.** Build Blazor Hybrid apps with Native AOT, without WinForms or WPF.
- **Any web frontend.** Use Razor components, HTML and JavaScript, React, Angular, Vue, or another browser-side framework.
- **Native Windows behavior.** Rounded corners, high-DPI layout, mouse capture, drag and drop, and keyboard focus.
- **Embed web UI.** Add Blazor or other web frontends to an existing Native AOT app, with direct JavaScript/.NET
  interop.

## Requirements

- Windows 10 build 19041 or later, or Windows 11.
- .NET 10 SDK.
- [Microsoft Edge WebView2 Runtime](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution):
  preinstalled on Windows 11 and most Windows 10 devices; install it if it is not present.

## Installation

```powershell
dotnet add package Win32BlazorWebViewAot
```

See [package notes](docs/NUGET.md) for project-file and dependency details.

## Get started

Follow the [start guide](docs/START.md) to create and verify your first window.

[View the samples](docs/START.md#run-the-repository-samples) for Blazor, HTML/JavaScript, React, and Vue examples.

## Documentation

[Documentation index](docs/README.md) · [API reference](docs/API.md) · [FAQ](docs/FAQ.md)

Questions and bug reports belong on the
[project page on GitHub](https://github.com/YaDev/Win32BlazorWebViewAot).

## Development

From the repository root:

```powershell
dotnet build Win32BlazorWebViewAot.slnx
```

Unit tests:

```powershell
dotnet test tests/Win32BlazorWebViewAot.UnitTests -c Debug
```

For the real-window lifetime tests:

```powershell
dotnet build tests/Win32BlazorWebViewAot.LifetimeTests -c Debug
.\tests\Win32BlazorWebViewAot.LifetimeTests\bin\Debug\net10.0-windows10.0.19041.0\Win32BlazorWebViewAot.LifetimeTests.exe
```

To publish a single-file Native AOT sample:

```powershell
dotnet publish samples/Win32BlazorWebViewAot.Html -c Release -r win-x64 -p:PublishAot=true
```

## License

Licensed under the [MIT license](LICENSE).
