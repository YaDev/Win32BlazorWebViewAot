# Win32BlazorWebViewAot

Hybrid Blazor/Web apps and windows that run under Native AOT.

The package puts a web page — Razor components, plain HTML and JavaScript, React, Angular, Vue, or any other browser-side
framework — inside a native Win32 window, with direct calls between the page and C#. It contains the window classes, the
web view host, and the MSBuild assets an application imports. Dependencies are `Microsoft.AspNetCore.Components.WebView`
and `WebView2Aot` — nothing from WinForms or WPF.

## How to use

### Installation

From the .NET CLI:

```powershell
dotnet add package Win32BlazorWebViewAot
```

### Quick start

A simple hybrid Blazor app — one window, one root component:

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

## Documentation

Full documentation — start guide, API reference, and FAQ — lives in the
[docs folder](https://github.com/YaDev/Win32BlazorWebViewAot/tree/main/docs).

## Reporting issues

Bugs and feature requests are tracked on
[GitHub Issues](https://github.com/YaDev/Win32BlazorWebViewAot/issues).

## License

Licensed under the MIT license.
