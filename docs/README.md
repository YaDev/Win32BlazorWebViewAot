# Win32BlazorWebViewAot Documentation

Use this page to find guides, references, troubleshooting help, and release history. For the project overview,
installation, samples, and development instructions, see the [main README](../README.md).

## Documentation

| Document                     | Use it for                                                                                                        |
| ---------------------------- | ----------------------------------------------------------------------------------------------------------------- |
| [START.md](START.md)         | Create and verify a first window.                                                                                 |
| [API.md](API.md)             | Look up public types, members, and MSBuild properties.                                                            |
| [FAQ.md](FAQ.md)             | Diagnose startup, publishing, window, and interop problems.                                                       |
| [CHANGELOG.md](CHANGELOG.md) | Review changes by release.                                                                                        |
| [NUGET.md](NUGET.md)         | Review the [package official NuGet document](https://www.nuget.org/packages/Win32BlazorWebViewAot), its contents, and dependencies. |

## External references

The documents above describe this library. For dependency and platform details, use these references.

### Blazor and .NET

- [Blazor Hybrid hosts](https://learn.microsoft.com/en-us/aspnet/core/blazor/hybrid/).
- [Razor component lifecycle](https://learn.microsoft.com/en-us/aspnet/core/blazor/components/lifecycle) and
  [disposal](https://learn.microsoft.com/en-us/aspnet/core/blazor/components/component-disposal).
- [JavaScript interop](https://learn.microsoft.com/en-us/aspnet/core/blazor/javascript-interoperability/),
  [calling .NET from JavaScript](https://learn.microsoft.com/en-us/aspnet/core/blazor/javascript-interoperability/call-dotnet-from-javascript),
  and [`Microsoft.JSInterop`](https://learn.microsoft.com/en-us/dotnet/api/microsoft.jsinterop).
- [Razor class libraries](https://learn.microsoft.com/en-us/aspnet/core/blazor/components/class-libraries) and
  [hybrid static files](https://learn.microsoft.com/en-us/aspnet/core/blazor/hybrid/static-files).
- [Dependency injection in .NET](https://learn.microsoft.com/en-us/dotnet/core/extensions/dependency-injection/overview).
- [`DynamicDependencyAttribute`](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.codeanalysis.dynamicdependencyattribute)
  and
  [System.Text.Json source generation](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/source-generation).

### WebView2 and native Windows

- [WebView2 distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution) and
  [download](https://developer.microsoft.com/en-us/microsoft-edge/webview2/).
- [WebView2Aot](https://github.com/smourier/WebView2Aot) and [DirectN AOT](https://github.com/smourier/DirectNAot).
- [`ICoreWebView2CompositionController`](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/win32/icorewebview2compositioncontroller).
- [`DwmSetWindowAttribute`](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmsetwindowattribute)
  and
  [DPI awareness](https://learn.microsoft.com/en-us/windows/win32/hidpi/setting-the-default-dpi-awareness-for-a-process).

### AOT and publishing

- [Native AOT](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/),
  [preparing libraries for trimming](https://learn.microsoft.com/en-us/dotnet/core/deploying/trimming/prepare-libraries-for-trimming),
  and [single-file publish](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview).
