# Win32BlazorWebViewAot

Install from [nuget.org](https://www.nuget.org/packages/Win32BlazorWebViewAot): `dotnet add package Win32BlazorWebViewAot`.

| Document | Purpose |
| --- | --- |
| [START.md](START.md) | Installation, the first window, and how to build and verify this repo |
| [API.md](API.md) | The types and main members in use, plus the available MSBuild properties |
| [FAQ.md](FAQ.md) | Failures, and behavior that differs between Debug and Release |
| [CHANGELOG.md](CHANGELOG.md) | What changed in each release |
| [NUGET.md](NUGET.md) | Purpose, contents, and dependencies of the published package |

## External references

The documents above describe this library only. Documentation for its dependencies and related
platform features is linked below:

| Topic | Reference |
| --- | --- |
| Blazor Hybrid hosts, and how a desktop host differs from Server or WebAssembly | [ASP.NET Core Blazor Hybrid](https://learn.microsoft.com/en-us/aspnet/core/blazor/hybrid/) |
| Razor component lifecycle and disposal | [lifecycle](https://learn.microsoft.com/en-us/aspnet/core/blazor/components/lifecycle), [disposal](https://learn.microsoft.com/en-us/aspnet/core/blazor/components/component-disposal) |
| JS interop: `[JSInvokable]`, `DotNet.invokeMethodAsync`, `IJSRuntime` | [overview](https://learn.microsoft.com/en-us/aspnet/core/blazor/javascript-interoperability/), [calling .NET from JS](https://learn.microsoft.com/en-us/aspnet/core/blazor/javascript-interoperability/call-dotnet-from-javascript), [`Microsoft.JSInterop`](https://learn.microsoft.com/en-us/dotnet/api/microsoft.jsinterop) |
| Razor class libraries and their `_content/{PACKAGE ID}/…` asset paths | [components in an RCL](https://learn.microsoft.com/en-us/aspnet/core/blazor/components/class-libraries), [hybrid static files](https://learn.microsoft.com/en-us/aspnet/core/blazor/hybrid/static-files) |
| The DI container this library registers into | [Dependency injection in .NET](https://learn.microsoft.com/en-us/dotnet/core/extensions/dependency-injection/overview) |
| The Microsoft Edge WebView2 Runtime — system-installed versus a fixed-version folder | [distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution), [download](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) |
| The AOT-compatible WebView2 bindings this library calls through, and the Windows type definitions behind them | [WebView2Aot](https://github.com/smourier/WebView2Aot), [DirectN AOT](https://github.com/smourier/DirectNAot) |
| The COM interface this library drives directly | [`ICoreWebView2CompositionController`](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/win32/icorewebview2compositioncontroller) |
| Native AOT, trimming, single-file publish | [Native AOT](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/), [preparing libraries for trimming](https://learn.microsoft.com/en-us/dotnet/core/deploying/trimming/prepare-libraries-for-trimming), [single file](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview) |
| Rooting reflection-discovered members; source-generated JSON | [`DynamicDependencyAttribute`](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.codeanalysis.dynamicdependencyattribute), [System.Text.Json source generation](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/source-generation) |
| Rounded corners and process DPI awareness, which the window layer sets automatically | [`DwmSetWindowAttribute`](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmsetwindowattribute), [setting DPI awareness](https://learn.microsoft.com/en-us/windows/win32/hidpi/setting-the-default-dpi-awareness-for-a-process) |
