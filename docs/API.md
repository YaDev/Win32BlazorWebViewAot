# API reference

## Registration

```csharp
services.AddWin32BlazorWebViewAot();          // returns IWin32BlazorWebViewAotBuilder
services.AddBlazorWebViewDeveloperTools();     // Debug only, normally; see the FAQ
```

| Member | Purpose |
| --- | --- |
| `IWin32BlazorWebViewAotBuilder.UseSharedCoreWebView2Environment(IComObject<ICoreWebView2Environment>)` | share one environment across views |
| `IWin32BlazorWebViewAotBuilder.UseSharedCoreWebView2Environment(Func<IServiceProvider, CancellationToken, ValueTask<IComObject<ICoreWebView2Environment>>>)` | create the environment once, on first use |
| `BlazorWebViewDeveloperTools.Enabled` | controls DevTools and the browser accelerator keys. Defaults to `false` |

## Windows

| Type | Frame |
| --- | --- |
| `BlazorWebViewWindow` | native caption, client area hosts a Blazor app — the usual choice |
| `BorderlessBlazorWebViewWindow` | no frame drawn; the page occupies every edge |

`Win32Window` is the base class and provides the members below:

| Member | Notes |
| --- | --- |
| `Show()` `Hide()` `Minimize()` `Maximize()` `Restore()` | visibility can change at any point from the window's own thread — before `Run()`, while it pumps, or again after. `Hide()` before `Run()` keeps the window off screen until `Show()`; the page starts either way, so a window shown later displays a loaded page rather than an empty one |
| `Run()` | shows this window unless `Hide()` was the last visibility call, then pumps messages until the window is destroyed and returns the exit code. Affects no other window. On a window that hosts a view, that same first pass also starts the page — see `AutoStartWebView` below |
| `Close()` | posts `WM_CLOSE`; shutdown runs in order |
| `Dispose()` | releases the window without waiting for a close. Safe from **any** thread and never throws: called on another thread it posts the teardown request to the thread that owns the window, so `IsDisposed` becomes true when that thread next pumps (a thread that stops pumping leaves its window alive until the process exits). Destroying the HWND is what ends the loop, so disposing the last live window of a thread returns from `Run()` — see [FAQ](FAQ.md#closing-or-disposing-a-window-does-not-end-run) |
| `BeginDrag()` | starts the native move loop; called while a mouse button is down. A second press within the double-click time is reported as a native double-click, so the window maximizes or restores instead; a page-drawn title bar requires no `dblclick` handler because the move loop consumes the DOM click pair |
| `ShowSystemMenu(POINT)` | opens the Alt+Space menu at a screen point |
| `Title` `Icon` `Handle` `Dpi` `ClientRect` `WindowRect` | rects and DPI are screen pixels; `Icon` is UI thread like `Title`, assignable before or after `Show()`, and each change updates the title bar, taskbar and Alt+Tab together. `null` restores the executable-icon fallback. `WindowRect` is also writable — see [Sizing](#sizing) |
| `Width` `Height` | whole window in screen pixels, read from Windows on each access. An assignment keeps the top-left corner fixed, so the right and bottom edges move; a maximized window is restored first. The client area changes with the window, which is the surface the page occupies. Left unassigned at creation, `CW_USEDEFAULT` goes to `CreateWindowExW` for width and height and Windows chooses the size — see [Construction](#construction) ([FAQ](FAQ.md#a-new-window-covers-most-of-the-screen)) |
| `MinWidth` `MinHeight` `MaxWidth` `MaxHeight` | interactive limits per axis, in screen pixels. With `null` — the default — Windows applies its own limit for that axis: the built-in minimum is 200 × 120 screen-independent pixels scaled by the display, and there is no maximum. A minimum larger than the maximum is passed through as given |
| `SetMinimumSize(w, h)` `SetMaximumSize(w, h)` | both axes in one call; equivalent to assigning the two properties, where `0` means "no limit on that axis" |
| `Resize(w, h)` `Move(x, y)` | size or origin in one call, same unit as above. Neither activates the window nor changes its order among windows. With no origin at creation, `CW_USEDEFAULT` places the first window near the desktop's top-left corner and cascades each later one by about 25 DIP with the size unchanged ([FAQ](FAQ.md#two-windows-open-almost-on-top-of-each-other)) |
| `Center()` `Center(owner)` | places the window at the center of the work area of the monitor it is on, or of another window, moved back until it fits inside that work area. Size, activation and order are unchanged; the return value is `false` only when no monitor can be read |
| `CornerPreference` | `Default`, `DoNotRound`, `Round` (default), `RoundSmall`; assignable at any time — in an object initializer or while the window is visible — and each assignment is passed to DWM (a maximized window is never rounded) |
| `ResizeBorderDip` | input band on a borderless window, default 8 DIP |
| `QuitOnDestroy` | default `true`, and it takes effect only when this is the **last live window** on its thread: closing one of two windows leaves the application running, closing the second returns from `Run()`. A window counts whether shown or hidden, so a splash or helper window left open after the main one closes keeps that loop running unless `QuitOnDestroy` is set to `false` |
| `static bool ManagesProcessDpiAwareness` | default `true`: the first window calls `SetProcessDpiAwarenessContext` for Per-Monitor v2 awareness, **for the whole process**. Setting it `false` before any window exists leaves awareness to the application — a manifest `dpiAwareness` entry, or an explicit call at startup. The value is fixed by the first call in the process and every later call returns failure; that failure is ignored here, so nothing can undo the setting afterwards |
| `IsVisible` `IsMaximized` `IsClosing` `IsDisposed` | state; `IsMaximized` is read from Windows on each access, never cached |
| `static event UnhandledMessageException` | reports exceptions thrown inside the window procedure |

### Construction

```csharp
new BlazorWebViewWindow(string? title = null, RECT? rect = null)
new BorderlessBlazorWebViewWindow(string? title = null, RECT? rect = null)
new Win32Window(string? title = null, WINDOW_STYLE style = WindowStyles.TitleBar,
                WINDOW_EX_STYLE extendedStyle = WindowStyles.Composition, RECT? rect = null)
```

| Argument | Notes |
| --- | --- |
| `title` | Caption, taskbar text and Alt+Tab label; `null` gives an empty one |
| `rect` | Initial window rectangle in screen pixels — the whole window, frame included, as `left`, `top`, `right`, `bottom`. Left `null`, origin **and** size go to Windows: the first window is placed near the desktop's top-left at about three quarters of the screen width and each later one is offset by roughly 25 DIP ([FAQ](FAQ.md#two-windows-open-almost-on-top-of-each-other)) |
| `style` `extendedStyle` | Public on `Win32Window`, `protected` on both view-hosting types for a subclass that sells other chrome under its own name: `WindowStyles.TitleBar` or `WindowStyles.Borderless`, with `WS_EX_NOREDIRECTIONBITMAP`. Chrome cannot change after construction — styles are fixed at `CreateWindowExW` time, so a different frame means another window |

The constructor calls `CreateWindowExW`, so it needs an **STA** thread; any other apartment throws `InvalidOperationException`, and so does a failed creation. Nothing reaches the message loop until `Show()` or `Run()`.

### Sizing

Every size on this page is **screen pixels** — the unit of the constructor's `RECT`, `WindowRect`, `ClientRect` and what Windows
reports in its own tools. No conversion is applied anywhere: `Width = 1000` reads back as `1000` at the display scale the window is on.

- **A scale change preserves visual size, not pixel count.** Windows rescales a window on `WM_DPICHANGED`, so pixel values grow: a 1000 px
  window at 100 % measures about 1500 px after a move to a 150 % display. That is Windows' behavior and this library does not change it.
- **A size written for WPF is in logical pixels.** The conversion is one multiplication inside the application — `Width = 800` in WPF is
  1200 screen pixels at 150 %.
- **Limits apply to sizing at the border, not to sizes set in code.** `SetWindowPos` clamps to the tracking sizes it reads during that call, so
  for one such call the limits are suspended: a size below `MinWidth` or above `MaxWidth`, set through `Width`, `Height`, `Resize` or
  `WindowRect`, is applied exactly as written. Dragging a border still stops at both values.
- **A sizing drag uses the minimum in force when the drag began**, so assigning `MinWidth` mid-drag cannot go below the value captured
  at the start.
- **The page fills the client area.** It is resized through `WM_SIZE`, so there is no separate call for the page's own size;
  `ClientRect` reports the size the page received.
- `MaxWidth` and `MaxHeight` do not apply to a maximized window: maximizing sizes to the monitor work area. `OnGetMinMaxInfo(ref MINMAXINFO)` remains the
  override point, and an override that does not call `base` also drops the borderless maximize-to-work-area correction along with both
  tracking-size rules.

```csharp
var window = new BlazorWebViewWindow("Editor")
{
    Width = 1280,
    Height = 800,
    MinWidth = 480,
    MinHeight = 320,
};
return window.Run();
```

Later, from a handler on the window's own thread:

```csharp
window.SetMinimumSize(640, 400);   // equivalent to MinWidth = 640; MinHeight = 400;
window.Resize(900, 600);
window.Center();
```

### Overriding a window

Subclassing `Win32Window` changes its frame or adds input handling. Most overrides behave like ordinary members, but three run while
`CreateWindowExW` is still in progress — before the base constructor returns and before any assignment in a derived constructor
body has happened:

| Override | When | What it may read |
| --- | --- | --- |
| `OnGetMinMaxInfo(ref MINMAXINFO)` | inside `CreateWindowExW`, supplies size limits | base state (styles, monitor), field initializers |
| `OnNonClientCalcSize(...)` | inside `CreateWindowExW`, computes the client rect | same |
| `OnCreate()` | inside `CreateWindowExW`, after the HWND exists | same |
| `OnConstructed()` | first message pump after construction | everything — construction is complete |

Those three messages arrive from *inside* `CreateWindowExW`, before the base constructor returns and therefore before the derived one.
A field assigned in a constructor body — or a property set by an object initializer — still holds `null` at that point, and reading
it returns null instead of throwing:

```csharp
sealed class EditorWindow : Win32Window
{
    readonly string _untitled = "Untitled";   // field initializers run before base(), so OnCreate sees the value
    readonly string _path;

    public EditorWindow(string path) : base(path)
    {
        _path = path;                         // runs AFTER OnCreate has already run
    }

    protected override void OnCreate()
    {
        // _untitled holds "Untitled" here; _path is still null.
    }

    protected override void OnConstructed()
    {
        Title = System.IO.Path.GetFileName(_path);   // construction is complete by this point
    }
}
```

`OnConstructed` is raised from a message posted at the end of the base constructor, and only that thread's own loop can retrieve a
posted message, which keeps it on the owning thread. It runs once per window, on the UI thread, and not at all if the thread never pumps or
the window is destroyed before its first pump. Because it runs inside message dispatch, an exception that escapes it reaches the same
failure boundary as one thrown by any other handler — so catching and logging inside it is worthwhile.

## Window icons

`WindowIcon` is one parsed `.ico` container; it is assigned to `Win32Window.Icon`. Windows accepts no vector format: an icon drawn as
SVG must be exported as `.ico` with 16, 32 and 48 px entries.

| Member | Notes |
| --- | --- |
| `FromFile(path)` `FromBytes(icoContainer)` | a loose `.ico`, or its bytes. Not `.svg` or `.png`; those are rejected with a message stating that an `.ico` export is required |
| `FromEmbeddedResource(assembly, name)` | an icon compiled into an assembly under any logical name |
| `FromApplication()` | the icon selected by the `Win32BlazorWebViewAotIcon` property (see below), or `null`. Resolves under single-file publish because the copy is inside the assembly |
| `Dispose()` | releases the parsed container; each window holds its own copy of the image data it applied, so disposal is safe as soon as no window still references it |

The one-line application setup — Explorer, title bar, taskbar and Alt+Tab all covered:

```xml
<Win32BlazorWebViewAotIcon>assets\app.ico</Win32BlazorWebViewAotIcon>
```

Per-window control, for example a document window showing its own icon:

```csharp
window.Icon = WindowIcon.FromEmbeddedResource(typeof(Program).Assembly, "docs.ico");
// later, or from a button handler on the UI thread:
window.Icon = null; // back to the executable fallback
```

## The view

`BlazorWebView` is the view that these windows host. `BlazorWebViewWindow` exposes the same surface directly, so most applications never construct
one of these.

| Member | Notes |
| --- | --- |
| `Services` `HostPage` `StartPath` | the host page path is relative to the project, e.g. `wwwroot/index.html` |
| `RootComponents.Add<TComponent>(selector, parameters?)` | mounts at a CSS selector; components can be added before or after startup, and changes apply without reloading the page |
| `StartWebViewAsync(CancellationToken)` | creates the browser, mounts the root components, and issues the first navigation. A direct call is rarely needed: showing a window and calling `Run()` performs both steps. Calling it directly selects the moment — after a splash screen or a sign-in — and must not be awaited before pumping, since its callbacks arrive through that pump. A call while startup is in flight returns the same task; a canceled or faulted attempt releases its resources, so another call starts again |
| `Dispatcher` | Blazor's dispatcher over the window's message queue. A failure faults the awaiting task instead of being reported as unhandled |
| `Window` `Controller` `WebView` `CompositionController` | direct access to the underlying objects; the last three are null until startup completes |
| `AllowDrop` | default `true` |
| `IsVisible` | shows or hides the page; the browser renders only while this is `true` and the window is neither minimized nor hidden, so a resize does not change it |
| `EmbeddedContentAssembly` `EmbeddedContentBaseFolder` | for content that lives in another assembly, e.g. a Razor class library |
| `CreateFileProvider(contentRootDir)` | overridden to serve content from a different provider entirely |
| `TryDispatchAsync(Action<IServiceProvider>)` | runs work on the UI thread; returns false once shutdown has started |
| `MoveFocus(reason)` `NotifyParentWindowPositionChanged()` | focus and geometry handoffs to the browser |

Events: `UrlLoading`, `BlazorWebViewInitializing`, `BlazorWebViewInitialized`, `UnhandledException`, `BrowserProcessFailed`.

`BlazorWebViewWindow` and `BorderlessBlazorWebViewWindow` add one member of their own:

| Member | Notes |
| --- | --- |
| `AutoStartWebView` | default `true`: the page starts when the message loop first runs, so `return window.Run();` is the whole startup. Setting it `false` defers the start to an explicit `StartWebViewAsync()` call. Only these two window types start it automatically; a view placed on a plain `Win32Window` by hand is never started |

## Event arguments

| Type | Carries |
| --- | --- |
| `UrlLoadingEventArgs` | `Url`, and `UrlLoadingStrategy`, which a handler may rewrite: `OpenInWebView`, `OpenExternally`, `Hide`. Raised for ordinary navigations *and* for new-window requests (`target="_blank"`, `window.open`), where the default is `OpenExternally`; on a new-window request `OpenInWebView` blocks it — no second WebView is ever opened |
| `BlazorWebViewInitializingEventArgs` | `Settings` (a copy belonging to this view alone), plus `UserDataFolder`, `BrowserExecutableFolder`, `EnvironmentOptions`, `CoreWebView2Environment` — all before the browser exists |
| `BlazorWebViewInitializedEventArgs` | the browser objects, before the first navigation; settings are already applied, so this is where a switch not exposed by the package can still be set on the live `CoreWebView2.Settings` |
| `BlazorWebViewUnhandledExceptionEventArgs` | `Exception`, `Handled`. Raised only for failures with no awaiting caller — dropped work, a posted `async void` continuation, a browser process that has exited. Work dispatched by application code faults its own task instead |
| `BrowserProcessFailedEventArgs` | the WebView2 failure kind, exit code, and `IsTerminal` |
| `Win32UnhandledExceptionEventArgs` | `Exception`, `Handled`, from the window-procedure boundary |

The default policy behind that event allows only the application's own origin inside the browser: http(s) on the app host, plus
relative URLs, which resolve against the app page. Every other scheme — `file:`, `data:`, a registered protocol handler — is
canceled, because serving it through this origin would give that content the application's privileges. A scheme can be allowed again
by setting `UrlLoadingStrategy` to `OpenInWebView` inside the handler.

External launches (the `OpenExternally` outcome) shell-execute only the schemes listed in `WebView2Settings.ExternalLaunchSchemes`
(default `http`, `https`, `mailto`). Anything else is not launched, and a warning is logged.

## Browser settings

The registered values are read once per view. `AddWin32BlazorWebViewAot` supplies a default instance, so a registration made
*before* that call takes precedence: the builder adds only what is missing (`TryAddSingleton`) and leaves the earlier registration in
place:

```csharp
builder.Services.AddSingleton(new WebView2Settings { AreDefaultScriptDialogsEnabled = false });
builder.Services.AddWin32BlazorWebViewAot();
```

That registered object is the app-wide **template**. Each view copies it before its browser exists and applies the copy, so a change in one
view — including enabling developer tools for a single window — cannot affect the settings applied to another view. Configuration
belongs at startup rather than in response to runtime events.

For a single window with different values, `Settings` in `BlazorWebViewInitializing` already holds this view's copy:

```csharp
window.BlazorWebViewInitializing += (_, e) =>
{
    e.Settings.IsZoomControlEnabled = true;   // this window only
};
```

Everything is applied to the browser *before* `BlazorWebViewInitialized` fires, so handlers of that later event can still reach the live
`CoreWebView2.Settings` for a switch this package does not expose. Each default below was chosen for a desktop window:

| Property | Default | Reason |
| --- | --- | --- |
| `AreDevToolsEnabled` | `false` | Developer tools have no place in a shipped application. `AddBlazorWebViewDeveloperTools()` turns them on, together with the accelerator keys the console requires |
| `AreDefaultContextMenusEnabled` | `false` | A desktop application draws its own right-click menu |
| `IsStatusBarEnabled` | `false` | The URL preview strip belongs to a browser, not to an application window |
| `AreBrowserAcceleratorKeysEnabled` | `false` | Ctrl+R, F5, Ctrl+F and Ctrl+P are the keys that make a window behave like a browser page. Text-editing shortcuts (Ctrl+C/V/X/A/Z) are unaffected |
| `IsBuiltInErrorPageEnabled` | `true` | A failed navigation shows its reason instead of leaving a blank window |
| `ZoomFactor` | `1.0` | The zoom at which the application renders; user zoom control is switched off separately below |
| `IsPasswordAutosaveEnabled` | `false` | Credentials stay in whatever store the application uses rather than in a browser profile, and a save prompt inside an application window has no meaning for the user |
| `IsGeneralAutofillEnabled` | `false` | Browser autofill holds addresses and phone numbers, which is not what application forms collect |
| `IsSwipeNavigationEnabled` | `false` | There is no navigation history for a two-finger swipe to traverse, so the gesture is better used by page content |
| `IsZoomControlEnabled` | `false` | Keyboard zoom (Ctrl with `+`, `-`, `0`) is browser chrome; `ZoomFactor` still sets the rendered zoom |
| `IsPinchZoomEnabled` | `false` | An unintended pinch reflows the entire page layout, which a desktop UI does not expect |
| `AreDefaultScriptDialogsEnabled` | `true` | The one setting left enabled: `alert`, `confirm` and `prompt` are often the only way a script or library reports a problem, so disabling them drops those messages silently. An application that draws its own dialogs sets this to `false` |
| `ExternalLaunchSchemes` | `http`, `https`, `mailto` | The only schemes passed to the operating system when a navigation or new-window request goes outside the application. Anything else — `file:`, `search-ms:`, any registered protocol handler — is not launched, and a warning is logged |

Host objects stay unavailable (`AreHostObjectsAllowed = false`): they are a bridge into application code, so they remain off unless one
is registered explicitly. A switch the installed runtime does not support is skipped instead of raising an error, so an application running
on an older runtime keeps that runtime's behavior.

### Content Security Policy

**The page supplies the CSP; this package sets none.** That matches how Blazor handles it elsewhere: each page carries its own policy,
and `index.html` is served verbatim, so a `<meta>` tag at the top of `<head>` is parsed and enforced by WebView2 with nothing
else to enable:

```html
<head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <meta http-equiv="Content-Security-Policy" content="default-src 'self'; base-uri 'self'; object-src 'none'" />
    <!-- everything else -->
</head>
```

Three directives make up the whole policy: `default-src` is the fallback for scripts, styles, images and fonts alike; `base-uri` prevents
an injected `<base>` tag from redirecting relative URLs; `object-src 'none'` excludes `<object>` and `<embed>`. All six samples include
exactly this line in their `index.html`. The tag belongs after `charset` and
`viewport` and before the stylesheet link, so it governs every `<link>` and `<script>` below it.

The requirements of a WebView application differ from the browser-app recipes in the ASP.NET Core docs:

- **No `connect-src` entries for the framework.** Blazor's WebView transport carries its traffic over `chrome.webview` messaging, not
  `fetch` or a WebSocket, so there is no `ws:`/`wss:` to allow-list.
- **No `'unsafe-eval'` and no `'wasm-unsafe-eval'`.** Those are for the Mono/WASM runtime. Startup and interop complete
  under `'self'` alone; no string evaluation is involved (verified end to end). A page that loads WebAssembly is the one case where
  `'wasm-unsafe-eval'` has to be added to `script-src`.
- **Inline `<script>` blocks and inline event handlers are blocked**, exactly as they are on the web: hashes can be declared with
  `'unsafe-hashes'` plus `'sha256…'` (the browser logs each blocked hash in its console), or the script moves to a file — which is what
  the samples do, in `wwwroot/js/bridge.js`.
- **Inline `style="…"` attributes are blocked as well**, because `default-src` also applies to `style-src`. Either classes and a stylesheet
  replace them (all six samples do) or `style-src 'self' 'unsafe-inline'` is added, which re-enables the injection risk that a CSP is
  meant to block.
- **Each directive corresponds to content that is actually loaded.** `img-src 'self' data:` covers images embedded as data URIs;
  `connect-src 'self'` covers application code that calls `fetch`. Every additional directive widens what the page may load, so one is added only where content genuinely requires it.
- **Code passed as a string is blocked on both sides.** Inline handlers and `eval`/`new Function` fail the way they do
  on the web; `'unsafe-eval'` restores them where genuinely required. In a Blazor app, `JS.InvokeAsync<string>("eval", "…")` evaluates
  a string in the page: it fails with an *Evaluating a string as
  JavaScript violates the following Content Security Policy directive* console error, surfaces as an unhandled exception in the
  component, and raises Blazor's error UI. The equivalent is a named function on `window`, called by name, as the samples
  do in `wwwroot/js/bridge.js` (`win32aotblazorSetTitle`, `win32aotblazorReadViewport`).

Two protections are unavailable to a `<meta>` tag and to application code alike, because every byte served from this origin comes out of
the package's resource handler and there is no response hook:

- `frame-ancestors`, which has no effect in a meta-tag policy; it is read only as a response header.
- Headers on non-page assets: `X-Content-Type-Options`, `Cross-Origin-Resource-Policy`, `Cache-Control` on an image, font or JSON file.

The exposure this leaves is narrow but real: the navigation policy classifies a URL as internal or external by **host**, not origin, so
a page on the same host at another port or scheme counts as internal and can load inside the WebView — and could then embed this origin
in an iframe. Messages from such a document are rejected outright — interop tracking cannot be cleared or forged from there — but the
page itself runs with the full privileges of the origin, because it *is* that origin. Closing that gap requires comparing origins rather
than hosts, and header-only protections require a response hook this package does not expose; until one exists, content that did not
originate with the application should be served from somewhere else.

## MSBuild properties

Each property below is set in the application project file. Defaults were read out of `build/Win32BlazorWebViewAot.targets` and the
library `.csproj`.

| Property | Default | Effect |
| --- | --- | --- |
| `Win32BlazorWebViewAotEmbedContent` | `true` for `dotnet publish`, `false` for a build of any configuration | compiles static content into the assembly instead of shipping it beside the executable. A build produces a folder that is run directly, so its content stays as loose files and an HTML or CSS edit appears on reload; setting `true` embeds in a build as well |
| `Win32BlazorWebViewAotEmbeddedBaseFolder` | `wwwroot` | prefix stripped from resource names; must match `BlazorWebView.EmbeddedContentBaseFolder` |
| `Win32BlazorWebViewAotContentRoot` | `wwwroot` | folder globbed when a project has no static web assets |
| `Win32BlazorWebViewAotProvideBlazorWebViewJs` | `true` | supplies `_framework/blazor.webview.js` and `blazor.modules.json` to projects without static web assets |
| `Win32BlazorWebViewAotDisableRdXml` | unset; set `true` to skip | stops rooting the generic JSON converters requested at runtime by Blazor's IPC |
| `Win32BlazorWebViewAotIcon` | `$(ApplicationIcon)` when that is set, otherwise off | an `.ico` sent to *both* destinations: the executable's native resources (Explorer) and an embedded resource named `WindowIcon.ApplicationResourceName` (`FromApplication()`, still resolves under single-file publish) |
| `Win32BlazorWebViewAotEmbedWebView2Loader` | `true` | with a `RuntimeIdentifier` — which every self-contained, Native AOT and single-file publish sets — compiles **that one architecture** of `WebView2Loader.dll` into the application assembly as `runtimes\win-<arch>\native\WebView2Loader.dll`, so the executable stays a single file without including architectures that process cannot load. With no `RuntimeIdentifier` nothing is embedded and NuGet places the DLL beside the executable |
| `Win32BlazorWebViewAotLoaderDir` | unset | a folder containing `WebView2Loader.dll`, for a project that stores it outside the paths this build searches |

Content naming changed in 1.1.0: resource names are the site path (`wwwroot/css/app.css`) rather than a dotted name
(`wwwroot.css.app.css`), and only that name maps a request to bytes. Rebuilding is enough for an application whose content this
package embeds; content embedded by hand requires an explicit `<LogicalName>`, and 1.0.0's dotted names no longer resolve.

Everything above is a default applied only where the property was left empty, and so are the three the package sets on the consuming
project: `TrimMode=partial`, `JsonSerializerIsReflectionEnabledByDefault=true`, plus `StaticWebAssetBasePath=/` and
`StaticWebAssetProjectMode=Root`. Those two have to be set by hand when one window hosts several Blazor apps, or when content shares a
site with something else at the root.
