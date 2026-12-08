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
| `IWin32BlazorWebViewAotBuilder.ConfigureWebView2Settings(Action<WebView2Settings>)` | configure the app-wide settings template without worrying about registration order — see [Browser settings](#browser-settings) |
| `BlazorWebViewDeveloperTools.Enabled` | controls DevTools and the browser accelerator keys. Defaults to `false` |

## Windows

| Type | Frame |
| --- | --- |
| `BlazorWebViewWindow` | native caption, client area hosts a Blazor app — the usual choice |
| `BorderlessBlazorWebViewWindow` | no frame drawn; the page occupies every edge |
| `Win32Window` | no page — the native window on its own, and the base class of both types above |

Both view-hosting types derive from `Win32Window`, which is public and can be used directly. It provides every member below:

| Member | Notes |
| --- | --- |
| `Show()` `Hide()` `Minimize()` `Maximize()` `Restore()` | visibility can change at any point from the window's own thread — before `Run()`, while it pumps, or again after. `Hide()` before `Run()` keeps the window off screen until `Show()`; the page starts either way, so a window shown later displays a loaded page rather than an empty one |
| `Run()` | shows this window unless `Hide()` was the last visibility call, then pumps messages until the window is destroyed and returns the exit code. Affects no other window. On a window that hosts a view, that same first pass also starts the page — see `AutoStartWebView` below. Two ways hold a window back: `Hide()` before this call keeps it away until something calls `Show()`, while `HideUntilReady` on a view-hosting window ends with the window on screen once its page is there |
| `Close()` | posts `WM_CLOSE`; shutdown runs in order |
| `Dispose()` | releases the window without waiting for a close. Safe from **any** thread and never throws: called on another thread it posts the teardown request to the thread that owns the window, so `IsDisposed` becomes true when that thread next pumps (a thread that stops pumping leaves its window alive until the process exits). Destroying the HWND is what ends the loop, so disposing the last live window of a thread returns from `Run()` — see [FAQ](FAQ.md#closing-or-disposing-a-window-does-not-end-run) |
| `BeginDrag()` | starts the native move loop; called while a mouse button is down. A second press within the double-click time is reported as a native double-click, so the window maximizes or restores instead; a page-drawn title bar requires no `dblclick` handler because the move loop consumes the DOM click pair |
| `TryPostBeginDrag()` `BeginDragAsync(CancellationToken)` | ask for the same move loop on a later turn of the message pump instead of inside the caller. Needed when the request comes from a WebView2 event handler or an `[JSInvokable]` method: the loop is modal, so running it there holds that callback and every browser event behind it until the pointer is released. `TryPostBeginDrag()` returns `false` when this thread has no queue pumping — call `BeginDrag()` directly in that case. `BeginDragAsync` completes once the loop has ended |
| `ShowSystemMenu(POINT)` | opens the Alt+Space menu at a screen point |
| `Title` `Icon` `Handle` `Dpi` `ClientRect` `WindowRect` | rects and DPI are screen pixels; `Icon` is UI thread like `Title`, assignable before or after `Show()`, and each change updates the title bar, taskbar and Alt+Tab together. `null` restores the executable-icon fallback. `WindowRect` is also writable — see [Sizing](#sizing) |
| `Width` `Height` | whole window in screen pixels, read from Windows on each access. An assignment keeps the top-left corner fixed, so the right and bottom edges move; a maximized window is restored first. The client area changes with the window, which is the surface the page occupies. Left unassigned at creation, `CW_USEDEFAULT` goes to `CreateWindowExW` for width and height and Windows chooses the size — see [Construction](#construction) ([FAQ](FAQ.md#a-new-window-covers-most-of-the-screen)) |
| `MinWidth` `MinHeight` `MaxWidth` `MaxHeight` | interactive limits per axis, in screen pixels. With `null` — the default — Windows applies its own limit for that axis: the built-in minimum is 200 × 120 screen-independent pixels scaled by the display, and there is no maximum. A minimum larger than the maximum is passed through as given |
| `SetMinimumSize(w, h)` `SetMaximumSize(w, h)` | both axes in one call; equivalent to assigning the two properties, where `0` means "no limit on that axis" |
| `Resize(w, h)` `Move(x, y)` | size or origin in one call, same unit as above. Neither activates the window nor changes its order among windows. With no origin at creation, `CW_USEDEFAULT` places the first window near the desktop's top-left corner and cascades each later one by about 25 DIP with the size unchanged ([FAQ](FAQ.md#two-windows-open-almost-on-top-of-each-other)) |
| `SizeDip` `LocationDip` `MinWidthDip` `MinHeightDip` `MaxWidthDip` `MaxHeightDip` `ResizeDip(w, h)` | the same geometry in **DIPs** — device-independent pixels, the unit that survives a display-scale change. `SizeDip` and `LocationDip` are `(double, double)` tuples; the four limit properties are nullable like their pixel twins. See [Sizing](#sizing) |
| `Center()` `Center(owner)` | places the window at the center of the work area of the monitor it is on, or of another window, moved back until it fits inside that work area. Size, activation and order are unchanged; the return value is `false` only when no monitor can be read |
| `CornerPreference` | `Default`, `DoNotRound`, `Round` (default), `RoundSmall`; assignable at any time — in an object initializer or while the window is visible — and each assignment is passed to DWM (a maximized window is never rounded) |
| `ResizeBorderDip` | input band on a borderless window, default 8 DIP |
| `QuitOnDestroy` | default `true`, and it takes effect only when this is the **last live window** on its thread: closing one of two windows leaves the application running, closing the second returns from `Run()`. A window counts whether shown or hidden, so a splash or helper window left open after the main one closes keeps that loop running unless `QuitOnDestroy` is set to `false` |
| `static bool ManagesProcessDpiAwareness` | default `true`: the first window calls `SetProcessDpiAwarenessContext` for Per-Monitor v2 awareness, **for the whole process**. Setting it `false` before any window exists leaves awareness to the application — a manifest `dpiAwareness` entry, or an explicit call at startup. The value is fixed by the first call in the process and every later call returns failure; that failure is ignored here, so nothing can undo the setting afterwards |
| `IsVisible` `IsMaximized` `IsClosing` `IsDisposed` | state; `IsMaximized` is read from Windows on each access, never cached |
| `Closing` `Closed` | `Closing` carries `CancelEventArgs`: setting `Cancel = true` refuses this close and the window stays closable afterwards. `Closed` follows a teardown that happened |
| `Activated` `Resized` `StateChanged` `DpiChanged` | focus (`IsActive`), client size after a resize or scale change, minimize/maximize/restore, and a DPI change with the bounds Windows suggests. Raised from message dispatch on the window's own thread |
| `SessionEnding` | logoff or shutdown. Windows is answered first so the session can end, then this event fires and the normal teardown runs — async cleanup still completes. `OnSessionEnding()` is the subclass hook |
| `MessageReceived` | every message this window handles that no override claimed first; see [Overriding a window](#overriding-a-window) |
| `static event UnhandledMessageException` | reports exceptions thrown inside the window procedure |

A plain `Win32Window` is a splash or helper window, or the base for a subclass that draws its own chrome. It pumps messages
like any other window; `QuitOnDestroy = false` keeps it from ending the thread's loop when closed:

```csharp
using var splash = new Win32Window("Loading")
{
    Width = 360,
    Height = 120,
    QuitOnDestroy = false,
};
splash.Show();
```

A plain window that paints its own content instead of hosting a page needs three style bits written out, or it will not
look like the solid card intended:

- **`WINDOW_STYLE.WS_POPUP` rather than `WindowStyles.Borderless`.** `Borderless` keeps `WS_SYSMENU`, `WS_MINIMIZEBOX`
  and `WS_MAXIMIZEBOX` so Alt+Space, taskbar jump lists and keyboard shortcuts keep working on a window that draws its
  own title bar. Windows then also draws its own close button in the top-right corner, on top of whatever was painted.
  A caption-less card has nothing to minimize or maximize, so those bits stay out.
- **`WS_EX_TOOLWINDOW`** — no taskbar button and no Alt+Tab entry for a window that lives for one second.
- **`WS_EX_LAYERED`, paired with a color key.** GDI writes color only: the alpha byte of every pixel it paints stays zero,
  and DWM reads that byte. A window painted this way is blended into whatever sits behind it, so a dark background lands
  as a faint tint and text looks like a reflection. Naming one never-painted color as the transparency key makes every
  other pixel opaque, and the rounded corners stay:

```csharp
// The key has to be set before anything is shown: a layered window keeps no attributes until some call gives it one.
_ = Native.SetLayeredWindowAttributes(Handle, 0x010203, 0, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_COLORKEY);
```

The default extended style, `WindowStyles.Composition`, passes `WS_EX_NOREDIRECTIONBITMAP` instead — right for a web view,
wrong for painting, because it tells Windows that anything drawn to the device context may be thrown away. The window class
also carries no background brush, so filling on `WM_ERASEBKGND` is what makes the first frame on screen already show the
content rather than an empty surface. All of this together, in a sample:
`samples/Win32BlazorWebViewAot.BlazorSplash/SplashWindow.cs`.

A page can still be attached to one by hand with `new BlazorWebView(window)`. That path never starts automatically, so
`StartWebViewAsync()` is required — see [`AutoStartWebView`](#the-view).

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
- **A size written for WPF is in logical pixels.** Either multiply inside the application — `Width = 800` in WPF is 1200 screen pixels at 150 % — or use the DIP members below, which do that conversion with one shared rounding rule (`RoundDipToPixels(dip, dpi)`).
- **Interactive limits read back as written.** `MinWidth = 800` stays `800` after the window moves to a display at another scale. Before that round-trip was fixed, limits were stored in DIPs at the scale in force when written, so the same value read back halved or doubled; code that compensated for the drift should drop the compensation.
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

`OnConstructed` is raised from a message posted at the end of the base constructor, and only that thread's own loop
retrieves a posted message — which keeps it on the owning thread. It runs once per window, and not at all if the thread
never pumps or the window dies before its first pump. An exception escaping it reaches the same failure boundary as any
other handler's, so catching and logging inside is worthwhile.

**Two more overrides cover messages that have no dedicated hook.** `TryHandleMessage(message, wParam, lParam, out result)` answers one
directly; returning `true` supplies the result Windows receives and stops further routing. `OnSessionEnding()` runs when Windows starts to
end the session.

Routing is fixed: a `TryHandleMessage` override may claim the message with its own result; otherwise `MessageReceived`
fires, where `Handled = true` plus `Result` claims it; anything left goes to `DefWindowProcW`. Messages the browser consumes
first — text input, mouse wheel over the page — reach neither. That covers `WM_HOTKEY`, `WM_COPYDATA`, tray-icon callbacks,
`WM_DEVICECHANGE`, `WM_SETTINGCHANGE` and theme changes without a subclass per message.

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
| `Services` `HostPage` `StartPath` | the host page path is relative to the project, e.g. `wwwroot/index.html`. A page below the content root — `wwwroot/admin/index.html` — is served as itself and takes its relative assets from that root, in development and when content is embedded |
| `RootComponents.Add<TComponent>(selector, parameters?)` | mounts at a CSS selector; components can be added before or after startup, and changes apply without reloading the page. One selector may hold one component: adding a second throws `ArgumentException`, and the type must implement `IComponent`. Comparison is trimmed and case-insensitive (`"#app"`, `"#App "` are one element); replacing the component already at an index stays allowed |
| `StartWebViewAsync(CancellationToken)` | creates the browser, mounts the root components, and issues the first navigation. A direct call is rarely needed: showing a window and calling `Run()` performs both steps. Calling it directly selects the moment — after a splash screen or a sign-in — and must not be awaited before pumping, since its callbacks arrive through that pump. A call while startup is in flight returns the same task; a canceled or faulted attempt releases its resources, so another call starts again |
| `Dispatcher` | Blazor's dispatcher over the window's message queue. A failure faults the awaiting task instead of being reported as unhandled |
| `Window` `Controller` `WebView` `CompositionController` | direct access to the underlying objects; the last three are null until startup completes |
| `AllowDrop` | default `true`. The registration done during construction is best effort: if it fails, a Warning is logged (`Drag & drop is unavailable on this window; the page still works.`) and the value stays `false` — the page starts either way. An `AllowDrop` assignment made by hand still reports a failure as an exception |
| `IsVisible` | shows or hides the page; the browser renders only while this is `true` and the window is neither minimized nor hidden, so a resize does not change it |
| `BackgroundColor` | the color behind the page. It fills the client area while start-up has drawn nothing, and shows through wherever a page paints nothing. Assign a `WebViewColor` before the window first appears — `BackgroundColor = new WebViewColor(13, 21, 36)` — so the color is known when the window is shown. Left `null` (the default), it follows Windows' light or dark app mode: white, or RGB(32, 32, 32). That mode is read once when the view is constructed from `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme`, and a value that cannot be read means light. Assigning later repaints what is already on screen, and passes the color to the browser as its own page color |
| `HideUntilFirstPaint` | default `true`: the browser stays out of the composition tree until its first frame arrives, so the gap at start-up shows `BackgroundColor` rather than an unpainted surface. The window itself still appears when `Run()` is called — only the page is held back, and the browser keeps rendering while held, which is what lets that first frame arrive. Set it to `false` before starting for the behavior of releases up to v1.2. On a window this member sits on the view: `window.View.HideUntilFirstPaint = false` |
| `FirstPaintTimeoutMs` | default 3000: how long `HideUntilFirstPaint` waits for that first frame before showing the browser anyway, in milliseconds. A page that never paints therefore stops at a timeout rather than staying covered for as long as the window is open. `0` or less removes the limit — then only a first frame or a failed start releases it |
| `EmbeddedContentAssembly` `EmbeddedContentBaseFolder` | for content that lives in another assembly, e.g. a Razor class library |
| `CreateFileProvider(contentRootDir)` | overridden to serve content from a different provider entirely |
| `TryDispatchAsync(Action<IServiceProvider>)` | runs work on the UI thread; returns false once shutdown has started |
| `MoveFocus(reason)` `NotifyParentWindowPositionChanged()` | focus and geometry handoffs to the browser |

Events: `UrlLoading`, `BlazorWebViewInitializing`, `BlazorWebViewInitialized`, `UnhandledException`, `BrowserProcessFailed`.

`WebViewColor` names a color for `BackgroundColor`: a `readonly record struct` of four bytes — `R`, `G`, `B`, and `A`
where the default 255 means opaque. `new WebViewColor(13, 21, 36)` is the usual form, `WebViewColor.White` is provided, and
`ToString()` returns `#rrggbb`.

`BlazorWebViewWindow` and `BorderlessBlazorWebViewWindow` add four members of their own:

| Member | Notes |
| --- | --- |
| `BackgroundColor` | sets [`BlazorWebView.BackgroundColor`](#the-view) on the window's own view, so the start-up color can be named in a window initializer without reaching through `View` |
| `AutoStartWebView` | default `true`: the page starts when the message loop first runs, so `return window.Run();` is the whole startup. Setting it `false` defers the start to an explicit `StartWebViewAsync()` call. Only these two window types start it automatically; a view placed on a plain `Win32Window` by hand is never started |
| `HideUntilReady` | default `false`. Set to `true` and `Run()` skips its own show step, so no empty window reaches the screen: the window appears when the page reports its load finished — a load that ends with an error reveals it too — or after `ReadyTimeoutMs`, whichever comes first. A start that fails before a browser exists also reveals it, so an error state is visible rather than absent. Showing or hiding the window by hand ends the wait for good: from that call on, visibility follows the application and a later load report does not move it. Read at `Run()` time, so an assignment afterwards takes effect on the next run. This sits on the window, not on `View` |
| `ReadyTimeoutMs` | default 5000: how long `HideUntilReady` gives the page before the window is shown anyway, in milliseconds. A page that never finishes therefore stops at a timeout instead of staying unseen for as long as the application runs. `0` or less removes the limit — then only a load report (finished or failed) or a failed start reveals the window |

## Event arguments

| Type | Carries |
| --- | --- |
| `UrlLoadingEventArgs` | `Url`, and `UrlLoadingStrategy`, which a handler may rewrite: `OpenInWebView`, `OpenExternally`, `Hide`. Raised for ordinary navigations *and* for new-window requests (`target="_blank"`, `window.open`), where the default is `OpenExternally`; on a new-window request `OpenInWebView` blocks it — no second WebView is ever opened |
| `BlazorWebViewInitializingEventArgs` | `Settings` (a copy belonging to this view alone), plus `UserDataFolder`, `BrowserExecutableFolder`, `EnvironmentOptions`, `CoreWebView2Environment` — all before the browser exists |
| `BlazorWebViewInitializedEventArgs` | the browser objects, before the first navigation; settings are already applied, so this is where a switch not exposed by the package can still be set on the live `CoreWebView2.Settings` |
| `BlazorWebViewUnhandledExceptionEventArgs` | `Exception`, `Handled`. Raised only for failures with no awaiting caller — dropped work, a posted `async void` continuation, a browser process that has exited. Work dispatched by application code faults its own task instead |
| `BrowserProcessFailedEventArgs` | the WebView2 failure kind, exit code, and `IsTerminal` |
| `Win32UnhandledExceptionEventArgs` | `Exception`, `Handled`, from the window-procedure boundary |
| `Win32MessageEventArgs` | `Message`, `WParam`, `LParam`, and settable `Handled` / `Result`. Raised for messages no override claimed |
| `WindowActivatedEventArgs` | `IsActive` |
| `WindowSizeChangedEventArgs` | `IsMinimized`, `IsMaximized`, `ClientWidth`, `ClientHeight` |
| `WindowStateChangedEventArgs` | `IsMaximized`, `IsMinimized` |
| `WindowDpiChangedEventArgs` | `Dpi` and `SuggestedBounds` — the rectangle Windows proposes for the new scale, in screen pixels |

The default policy behind that event allows only the application's own origin inside the browser: http(s) on the app host,
plus relative URLs. Every other scheme — `file:`, `data:`, a registered protocol handler — is canceled, because serving it
through this origin would hand that content the application's privileges. Set `UrlLoadingStrategy` to `OpenInWebView` in the
handler to allow one again.

External launches (the `OpenExternally` outcome) shell-execute only the schemes listed in `WebView2Settings.ExternalLaunchSchemes`
(default `http`, `https`, `mailto`). Anything else is not launched, and a warning is logged.

## Browser settings

The registered values are read once per view. Either callback configures them, and neither depends on registration order:

```csharp
builder.Services.AddWin32BlazorWebViewAot(settings => settings.IsZoomControlEnabled = true);
// or, on the builder returned by that call:
builder.Services.AddWin32BlazorWebViewAot().ConfigureWebView2Settings(settings => settings.AllowDownloads = true);
```

A hand-made `AddSingleton(new WebView2Settings { … })` before the call still works — the builder adds only what is missing
(`TryAddSingleton`) and leaves that registration in place. Callbacks run per view on that view's own copy, after the template and the
developer-tools decision and before the application's `BlazorWebViewInitializing`, so one window's choice never reaches another:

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
| `AllowedFrameOrigins` | empty | http(s) origins whose frames may load inside the page. The application's own origin always passes, as does a frame with no origin (`about:blank`, `data:`, a relative path); every other origin is cancelled and logged. Add an entry only for content that has to be embedded |
| `AllowPermissions` | `false` | whether a request for camera, microphone, location, clipboard or notifications is granted. There is no browser bubble in an application window, so a grant happens silently — which is why the default denies. Requests and grants are logged |
| `AllowDownloads` | `false` | whether a download started by the page proceeds; otherwise it is cancelled and logged. Files landing on disk unasked is not what an application window expects |
| `ExternalLaunchesPerMinute` | `10` (`0` = unlimited) | rate limit on handing an address to the operating system, counted per scheme and per view. A launch over the limit is dropped and logged, so a page that loops cannot keep opening things |

`AreHostObjectsAllowed` defaults to `false`: host objects are a bridge into application code, so they stay off until one is registered and
the switch is opened. A switch the installed runtime does not support is skipped instead of raising an error, so an application running on an
older runtime keeps that runtime's behavior.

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

Three directives make up the policy: `default-src` covers scripts, styles, images and fonts; `base-uri` stops an injected
`<base>` tag from redirecting relative URLs; `object-src 'none'` excludes `<object>` and `<embed>`. All six samples carry
exactly this line in `index.html`, after `charset` and `viewport` and before the stylesheet link, so it governs every
`<link>` and `<script>` below it.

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
-
**Code passed as a string is blocked on both sides.*violates
the following Content Security Policy directive* console error, then surfaces as an unhandled exception and raises Blazor's
error UI. The equivalent is a named function on * Inline handlers and `eval`/`new Function` fail as they do on the web; `'unsafe-eval'` restores them where genuinely required. In a Blazor app, `JS.InvokeAsync<string>("eval", "…")` fails with a *, called by name — what the samples do in `window`.

Two protections are unavailable to a `<meta>` tag and to application code alike, because every byte served from this origin comes out of
the package's resource handler and there is no response hook:

- `frame-ancestors`, which has no effect in a meta-tag policy; it is read only as a response header.
- Headers on non-page assets: `X-Content-Type-Options`, `Cross-Origin-Resource-Policy`, `Cache-Control` on an image, font or JSON file.

The navigation policy classifies a URL by
**host*is*
that origin. Closing the gap needs an origin comparison; header-only protections need a response hook this package does not
expose. Until one exists, serve content that did not originate with the application somewhere else.

## Unhandled failures

A failure with no awaiting caller — dropped work, a posted `async void` continuation that faulted, a browser process that exited — reaches
`UnhandledException`. What happens next is one setting, the same in a just-in-time build and a Native AOT build:

```csharp
Win32MessageQueue.UnhandledExceptionPolicy = Win32UnhandledExceptionBehavior.Ignore;   // default: ExitProcess
```

| Value | Measured behavior |
| --- | --- |
| `ExitProcess` (default) | The exception is written to standard error, then the process ends with exit code `0x80131623`. Same code in both build shapes |
| `FailFast` | Just in time: the runtime reports the escaped exception and the process dies with `0xE0434352`. Native AOT: after the report, a kernel hard error is raised — **Windows shows its own "System Error" dialog**, which cannot be suppressed from inside the process (`SetErrorMode` with `SEM_FAILCRITICALERRORS` and `SEM_NOGPFAULTERRORBOX`, and both `WerSetFlags` modes were tried against a published build), then the process finishes with exit code `0`. That dialog is why this is not the default |
| `Ignore` | The failure is reported and the application keeps running, in both shapes |

`Handled = true` keeps the process running for that failure alone; the policy decides every unclaimed one. Ending never runs
on the reporting thread: `AppDomain.ProcessExit` handlers run synchronously on whichever thread calls `Environment.Exit`, so
a handler that marshals to the UI thread would wait on a pump standing inside its own exit call. A dedicated thread ends the
process after a short grace.

A shutdown race is logged at Debug instead of raised: the browser or view it was dispatched to is gone, or the renderer no
longer holds the component that threw. The second case is recognized only by a sentence from ASP.NET Core, so the first
excuse of that kind raises one Warning naming the wording this build depends on.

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

Everything above is a default applied only where the property was left empty, and so are the ones set on the consuming
project: `TrimMode=partial`, `JsonSerializerIsReflectionEnabledByDefault=true`, `StaticWebAssetBasePath=/`,
`StaticWebAssetProjectMode=Root`. The last two need setting by hand when one window hosts several Blazor apps, or when
content shares a site root.
