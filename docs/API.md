# API reference

This reference lists the library's public members and their behavior. If you are building your first application, start with
[START.md](START.md). Use this document to look up details after the getting-started guide.

Key terms used in this reference:

- **STA** — single-threaded apartment, the thread model required by Win32 window creation.
- **HWND** — Win32 window handle.
- **DIP** — device-independent pixel, a unit that scales with the display.
- **Native AOT** — ahead-of-time compilation to a native executable.
- **Trimming** — removal of unused code during publish.
- **CSP** — Content Security Policy, a browser rule set for controlling loaded resources.

## Contents

- [Registration](#registration)
- [Windows](#windows)
  - [Construction](#construction)
  - [Sizing](#sizing)
  - [Overriding a window](#overriding-a-window)
- [Window icons](#window-icons)
- [The view](#the-view)
- [Event arguments](#event-arguments)
- [Browser settings](#browser-settings)
  - [Content Security Policy](#content-security-policy)
- [Unhandled failures](#unhandled-failures)
- [MSBuild properties](#msbuild-properties)

## Registration

Register the library in your application's service collection. The developer-tools call is normally for Debug builds; see the
[FAQ](FAQ.md#f12-and-f5-do-nothing).

```csharp
services.AddWin32BlazorWebViewAot();
services.AddBlazorWebViewDeveloperTools(); // Debug only; see the FAQ.
```

- `IWin32BlazorWebViewAotBuilder.UseSharedCoreWebView2Environment(IComObject<ICoreWebView2Environment>)` shares one
  environment across views.
- `IWin32BlazorWebViewAotBuilder.UseSharedCoreWebView2Environment(Func<IServiceProvider, CancellationToken, ValueTask<IComObject<ICoreWebView2Environment>>>)`
  creates the environment once, on first use.
- `IWin32BlazorWebViewAotBuilder.ConfigureWebView2Settings(Action<WebView2Settings>)` configures the app-wide settings
  template without depending on registration order. See [Browser settings](#browser-settings).
- `BlazorWebViewDeveloperTools.Enabled` controls DevTools and browser accelerator keys. The default is `false`.

## Windows

| Type | Frame |
| --- | --- |
| `BlazorWebViewWindow` | Native caption; the client area hosts a Blazor app. This is the usual choice. |
| `BorderlessBlazorWebViewWindow` | No frame; the page occupies every edge. |
| `Win32Window` | No page; a native window on its own, and the base class of the other two types. |

Both view-hosting types derive from the public `Win32Window` class. It provides the members below.

### Visibility and lifecycle

| Member | Notes |
| --- | --- |
| `Show()` `Hide()` `Minimize()` `Maximize()` `Restore()` | Visibility can change on the window's own thread before `Run()`, while it pumps messages, or afterward. `Hide()` before `Run()` keeps the window off screen until `Show()`; the page starts either way, so a later `Show()` displays a loaded page. |
| `Run()` | Shows this window unless `Hide()` was the last visibility call, then pumps messages until the window is destroyed and returns the exit code. It does not affect other windows. For a view-hosting window, the first pass also starts the page unless `AutoStartWebView` is `false`. `Hide()` before `Run()` keeps it hidden; `HideUntilReady` can delay showing it until the page is ready. |
| `Close()` | Posts `WM_CLOSE`; shutdown runs in order. |
| `Dispose()` | Releases the window without waiting for a close. It is safe from **any** thread and never throws. If called on another thread, it posts the teardown request to the thread that owns the window, so `IsDisposed` becomes true when that thread next pumps. A thread that stops pumping leaves its window alive until the process exits. Destroying the HWND ends the loop; disposing the last live window of a thread returns from `Run()`. See [Closing or disposing a window does not end `Run()`](FAQ.md#closing-or-disposing-a-window-does-not-end-run). |
| `QuitOnDestroy` | Defaults to `true` and takes effect only when this is the **last live window** on its thread. Closing one of two windows leaves the application running; closing the second returns from `Run()`. Hidden windows count, so a splash or helper window can keep the loop alive unless `QuitOnDestroy` is `false`. |
| `static bool ManagesProcessDpiAwareness` | Defaults to `true`: the first window calls `SetProcessDpiAwarenessContext` for Per-Monitor v2 awareness **for the whole process**. Set it to `false` before any window exists to leave awareness to the application manifest or an explicit startup call. The first call fixes the value; later calls fail, and that failure is ignored, so the setting cannot be undone. |
| `IsVisible` `IsMaximized` `IsClosing` `IsDisposed` | Current state. `IsMaximized` is read from the operating system on each access, not cached. |

### Dragging and geometry

| Member | Notes |
| --- | --- |
| `BeginDrag()` | Starts the native move loop while a mouse button is down. A second press within the double-click time is reported as a native double-click, so the window maximizes or restores instead. A page-drawn title bar needs no `dblclick` handler because the move loop consumes the DOM click pair. |
| `TryPostBeginDrag()` `BeginDragAsync(CancellationToken)` | Request the same move loop on a later message-pump turn instead of inside the caller. Use these when the request comes from a WebView2 event handler or an `[JSInvokable]` method: the loop is modal, so running it there holds that callback and every browser event behind it until the pointer is released. `TryPostBeginDrag()` returns `false` when this thread has no queue pumping; call `BeginDrag()` directly in that case. `BeginDragAsync` completes when the loop ends. |
| `ShowSystemMenu(POINT)` | Opens the Alt+Space menu at a screen point. |
| `Title` `Icon` `Handle` `Dpi` `ClientRect` `WindowRect` | Rectangles and DPI use screen pixels. `Title` and `Icon` are UI-thread properties and can be assigned before or after `Show()`. Each icon change updates the title bar, taskbar, and Alt+Tab together; `null` restores the executable-icon fallback. `WindowRect` is writable; see [Sizing](#sizing). |
| `Width` `Height` | Whole window in screen pixels, read from the operating system on each access. Assignment keeps the top-left corner fixed, so the right and bottom edges move. A maximized window is restored first. The client area is the surface occupied by the page. If these values are unassigned at creation, `CW_USEDEFAULT` supplies the default width and height; see [Construction](#construction) and [the FAQ](FAQ.md#a-new-window-covers-most-of-the-screen). |
| `MinWidth` `MinHeight` `MaxWidth` `MaxHeight` | Interactive limits per axis, in screen pixels. With `null` (the default), the built-in minimum is 200 × 120 DIPs scaled by the display, and there is no maximum. A minimum larger than the maximum is passed through as given. |
| `SetMinimumSize(w, h)` `SetMaximumSize(w, h)` | Sets both axes in one call; equivalent to assigning the two properties, where `0` means no limit on that axis. |
| `Resize(w, h)` `Move(x, y)` | Sets size or origin in screen pixels. Neither activates the window nor changes its order among windows. With no origin at creation, the first window is placed near the desktop's top-left corner and later windows are cascaded by about 25 DIP with the size unchanged. See [the FAQ](FAQ.md#two-windows-open-almost-on-top-of-each-other). |
| `SizeDip` `LocationDip` `MinWidthDip` `MinHeightDip` `MaxWidthDip` `MaxHeightDip` `ResizeDip(w, h)` | The same geometry in **DIPs** — device-independent pixels, the unit that remains visually consistent across display-scale changes. `SizeDip` and `LocationDip` are `(double, double)` tuples; the four limit properties are nullable like their pixel counterparts. See [Sizing](#sizing). |
| `Center()` `Center(owner)` | Centers the window in the work area of its current monitor or of another window, moved back until it fits. Size, activation, and order are unchanged; the return value is `false` only when no monitor can be read. |
| `CornerPreference` | `Default`, `DoNotRound`, `Round` (default), or `RoundSmall`. It can be assigned in an object initializer or while the window is visible. Each assignment is passed to DWM; a maximized window is never rounded. |
| `ResizeBorderDip` | Input band on a borderless window; default 8 DIP. |

### Events and messages

| Member | Notes |
| --- | --- |
| `Closing` `Closed` | `Closing` carries `CancelEventArgs`: setting `Cancel = true` refuses the close and the window remains closable. `Closed` follows a completed teardown. |
| `Activated` `Resized` `StateChanged` `DpiChanged` | Report focus (`IsActive`), client size after a resize or scale change, minimize/maximize/restore, and a DPI change with the suggested bounds. They are raised from message dispatch on the window's own thread. |
| `SessionEnding` | Covers logoff or shutdown. The operating system handles the session first so it can end; the event then fires and normal teardown runs. Asynchronous cleanup still completes. `OnSessionEnding()` is the subclass hook. |
| `MessageReceived` | Every message this window handles that no override claimed first; see [Overriding a window](#overriding-a-window). |
| `static event UnhandledMessageException` | Reports exceptions thrown inside the window procedure. |

A plain `Win32Window` can be a splash or helper window, or the base class for a subclass that draws its own chrome. It pumps
messages like any other window; `QuitOnDestroy = false` keeps it from ending the thread's loop when closed:

```csharp
using var splash = new Win32Window("Loading")
{
    Width = 360,
    Height = 120,
    QuitOnDestroy = false,
};
splash.Show();
```

A plain window that paints its own content instead of hosting a page needs these styles:

- **`WINDOW_STYLE.WS_POPUP` rather than `WindowStyles.Borderless`.** `Borderless` keeps `WS_SYSMENU`, `WS_MINIMIZEBOX`,
  and `WS_MAXIMIZEBOX` so Alt+Space, taskbar jump lists, and keyboard shortcuts keep working on a window that draws its own
  title bar. The operating system also draws its close button in the top-right corner, over whatever was painted. A
  caption-less card has nothing to minimize or maximize, so those bits stay out.
- **`WS_EX_TOOLWINDOW`** — no taskbar button and no Alt+Tab entry for a window that lives for only a short time.
- **`WS_EX_LAYERED`, paired with a color key.** GDI writes color only: the alpha byte of every pixel it paints stays zero,
  and DWM reads that byte. A window painted this way is blended into whatever sits behind it, so a dark background can look
  like a faint tint and text can look like a reflection. A never-painted color key makes every other pixel opaque and keeps
  the rounded corners:

```csharp
// Set the key before showing the window; a layered window has no attributes until a call provides them.
_ = Native.SetLayeredWindowAttributes(Handle, 0x010203, 0, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_COLORKEY);
```

The default extended style, `WindowStyles.Composition`, passes `WS_EX_NOREDIRECTIONBITMAP` instead. That is appropriate for
a web view but not for painting, because it allows content drawn to the device context to be discarded. The window class also
has no background brush, so fill on `WM_ERASEBKGND` to show content in the first frame rather than an empty surface. See
`samples/Win32BlazorWebViewAot.BlazorSplash/SplashWindow.cs` for a complete example.

A page can also be attached manually with `new BlazorWebView(window)`. That path never starts automatically, so
`StartWebViewAsync()` is required; see [`AutoStartWebView`](#the-view).

### Construction

| Type | Constructor signature |
| --- | --- |
| `BlazorWebViewWindow` | `BlazorWebViewWindow(string? title = null, RECT? rect = null)` |
| `BorderlessBlazorWebViewWindow` | `BorderlessBlazorWebViewWindow(string? title = null, RECT? rect = null)` |
| `Win32Window` | `Win32Window(string? title = null, WINDOW_STYLE style = WindowStyles.TitleBar, WINDOW_EX_STYLE extendedStyle = WindowStyles.Composition, RECT? rect = null)` |

| Argument | Notes |
| --- | --- |
| `title` | Caption, taskbar text, and Alt+Tab label; `null` gives an empty label. |
| `rect` | Initial whole-window rectangle in screen pixels, including the frame, as `left`, `top`, `right`, and `bottom`. If `null`, the default origin and size are used: the first window appears near the desktop's top-left at about three quarters of the screen width, and later windows are offset by roughly 25 DIP. See [the FAQ](FAQ.md#two-windows-open-almost-on-top-of-each-other). |
| `style` `extendedStyle` | Public on `Win32Window` and `protected` on both view-hosting types for a subclass that provides other chrome. Use `WindowStyles.TitleBar` or `WindowStyles.Borderless`, with `WS_EX_NOREDIRECTIONBITMAP`. Styles are fixed at `CreateWindowExW` time, so changing the frame requires another window. |

The constructor calls `CreateWindowExW` and requires an **STA** thread. Another apartment, or a failed creation, throws
`InvalidOperationException`. Nothing reaches the message loop until `Show()` or `Run()`.

### Sizing

Unless a member name ends in `Dip`, the geometry in this section uses **screen pixels**. This includes the constructor's
`RECT`, `WindowRect`, `ClientRect`, `Width`, and `Height`. No conversion is applied automatically: `Width = 1000` reads back
as `1000` at the current display scale.

- **A scale change preserves visual size, not pixel count.** The operating system applies a scale change on
  `WM_DPICHANGED`, so pixel values grow. A 1000 px window at 100% measures about 1500 px after moving to a 150% display.
  This library does not change that behavior.
- **A size written for WPF is in logical pixels.** Windows Presentation Foundation (WPF) uses logical pixels. Multiply
  inside the application — for example, `Width = 800` in WPF is 1200 screen pixels at 150% — or use the DIP members, which
  perform the conversion with the shared `RoundDipToPixels(dip, dpi)` rule.
- **Interactive limits read back as written.** `MinWidth = 800` remains `800` after the window moves to a display at another
  scale. Earlier versions stored limits as DIPs at the scale in force when they were written, so the same value could read
  back halved or doubled. Remove any code that compensated for that old behavior.
- **Limits apply to sizing at the border, not to sizes set in code.** `SetWindowPos` clamps to the tracking sizes it reads
  during that call, so the limits are suspended for one such call. A size below `MinWidth` or above `MaxWidth`, set through
  `Width`, `Height`, `Resize`, or `WindowRect`, is applied exactly as written. Dragging a border still stops at both values.
- **A sizing drag uses the minimum in force when the drag began.** Assigning `MinWidth` during a drag cannot go below the
  value captured at the start.
- **The page fills the client area.** It is resized through `WM_SIZE`, so there is no separate call for the page's own size;
  `ClientRect` reports the size the page received.
- `MaxWidth` and `MaxHeight` do not apply to a maximized window; maximizing uses the monitor work area.
  `OnGetMinMaxInfo(ref MINMAXINFO)` remains the override point. An override that does not call `base` also drops the
  borderless maximize-to-work-area correction and both tracking-size rules.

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
window.SetMinimumSize(640, 400); // Equivalent to MinWidth = 640; MinHeight = 400.
window.Resize(900, 600);
window.Center();
```

### Overriding a window

Subclassing `Win32Window` changes its frame or adds input handling. Most overrides behave like ordinary members, but three
run while `CreateWindowExW` is still in progress — before the base constructor returns and before any assignment in a derived
constructor body has happened.

| Override | When | What it may read |
| --- | --- | --- |
| `OnGetMinMaxInfo(ref MINMAXINFO)` | Inside `CreateWindowExW`; supplies size limits | Base state (styles, monitor) and field initializers |
| `OnNonClientCalcSize(...)` | Inside `CreateWindowExW`; computes the client rectangle | Same |
| `OnCreate()` | Inside `CreateWindowExW`, after the HWND exists | Same |
| `OnConstructed()` | First message pump after construction | Everything; construction is complete |

Those three messages arrive from *inside* `CreateWindowExW`, before the base constructor returns and therefore before the
derived constructor. A field assigned in a constructor body, or a property set by an object initializer, still has its default
value at that point; reference-type fields read `null` instead of throwing.

```csharp
sealed class EditorWindow : Win32Window
{
    readonly string _untitled = "Untitled"; // Field initializers run before base(), so OnCreate sees this value.
    readonly string _path;

    public EditorWindow(string path) : base(path)
    {
        _path = path; // Runs AFTER OnCreate has already run.
    }

    protected override void OnCreate()
    {
        // _untitled holds "Untitled" here; _path is still null.
    }

    protected override void OnConstructed()
    {
        Title = System.IO.Path.GetFileName(_path); // Construction is complete by this point.
    }
}
```

`OnConstructed` is raised from a message posted at the end of the base constructor, and only that thread's own loop retrieves
a posted message. This keeps it on the owning thread. It runs once per window, and not at all if the thread never pumps or the
window dies before its first pump. An exception escaping it reaches the same failure boundary as any other handler, so catch
and log inside it when appropriate.

Two more overrides cover messages that have no dedicated hook. `TryHandleMessage(message, wParam, lParam, out result)`
answers one directly; returning `true` supplies the result to return to the operating system and stops further routing.
`OnSessionEnding()` runs when the operating system starts to end the session.

Routing is fixed: a `TryHandleMessage` override may claim the message with its own result; otherwise `MessageReceived` fires,
where `Handled = true` plus `Result` claims it; anything left goes to `DefWindowProcW`. Messages the browser consumes first,
such as text input or the mouse wheel over the page, reach neither. This covers `WM_HOTKEY`, `WM_COPYDATA`, tray-icon
callbacks, `WM_DEVICECHANGE`, `WM_SETTINGCHANGE`, and theme changes without a subclass per message.

## Window icons

`WindowIcon` is one parsed `.ico` container assigned to `Win32Window.Icon`. Only `.ico` files are supported. Export an SVG as
`.ico` with 16, 32, and 48 px entries first.

| Member | Notes |
| --- | --- |
| `FromFile(path)` `FromBytes(icoContainer)` | Loads a loose `.ico` file or its bytes. `.svg` and `.png` are rejected with a message requiring an `.ico` export. |
| `FromEmbeddedResource(assembly, name)` | Loads an icon compiled into an assembly under any logical name. |
| `FromApplication()` | Returns the icon selected by the `Win32BlazorWebViewAotIcon` project property, or `null`. It resolves under single-file publish because the copy is inside the assembly. |
| `Dispose()` | Releases the parsed container. Each window holds its own copy of the image data it applied, so disposal is safe as soon as no window still references it. |

The project-file setting applies the icon to Explorer, the title bar, the taskbar, and Alt+Tab:

```xml
<Win32BlazorWebViewAotIcon>assets\app.ico</Win32BlazorWebViewAotIcon>
```

For per-window control, for example a document window with its own icon:

```csharp
window.Icon = WindowIcon.FromEmbeddedResource(typeof(Program).Assembly, "docs.ico");
// Later, or from a button handler on the UI thread:
window.Icon = null; // Restore the executable fallback.
```

## The view

`BlazorWebView` is the view hosted by these windows. `BlazorWebViewWindow` exposes the same surface directly, so most
applications never construct a view manually.

### Host page and startup

| Member | Notes |
| --- | --- |
| `Services` `HostPage` `StartPath` | The host page path is relative to the project, for example `wwwroot/index.html`. A page below the content root, such as `wwwroot/admin/index.html`, is served as itself and takes its relative assets from that root in development and when content is embedded. |
| `RootComponents.Add<TComponent>(selector, parameters?)` | Mounts at a CSS selector. Components can be added before or after startup, and changes apply without reloading the page. One selector holds one component: adding a second throws `ArgumentException`, and the type must implement `IComponent`. Comparison is trimmed and case-insensitive (`"#app"` and `"#App "` are one element); replacing the component at an index remains allowed. |
| `StartWebViewAsync(CancellationToken)` | Creates the browser, mounts root components, and issues the first navigation. A direct call is rarely needed: showing a window and calling `Run()` performs both steps. A direct call chooses the moment, such as after a splash screen or sign-in, and must not be awaited before pumping because its callbacks arrive through that pump. A call while startup is in flight returns the same task; a canceled or faulted attempt releases its resources so another call can start again. |
| `Dispatcher` | Blazor's dispatcher over the window's message queue. A failure faults the awaiting task instead of being reported as unhandled. |
| `Window` `Controller` `WebView` `CompositionController` | Direct access to the underlying objects; the last three are `null` until startup completes. |

### Browser and content

| Member | Notes |
| --- | --- |
| `AllowDrop` | Defaults to `true`. Registration during construction is best effort: if it fails, a Warning is logged (`Drag & drop is unavailable on this window; the page still works.`) and the value stays `false`; the page starts either way. An `AllowDrop` assignment made by hand still reports failure as an exception. |
| `IsVisible` | Shows or hides the page. The browser renders only while this is `true` and the window is neither minimized nor hidden, so a resize does not change it. |
| `BackgroundColor` | The color behind the page. It fills the client area before startup has drawn anything and shows through wherever a page paints nothing. Assign a `WebViewColor` before the window first appears, for example `BackgroundColor = new WebViewColor(13, 21, 36)`. The default `null` follows the Windows light or dark app mode: white or RGB(32, 32, 32). That mode is read once when the view is constructed from `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme`; an unreadable value means light. Assigning later repaints the current surface and passes the color to the browser. |
| `HideUntilFirstPaint` | Defaults to `true`: the browser stays out of the composition tree until its first frame arrives, so the startup gap shows `BackgroundColor` rather than an unpainted surface. The window itself still appears when `Run()` is called; only the page is held back, and the browser keeps rendering while held so that first frame can arrive. Set it to `false` before starting for the behavior of releases up to v1.2. On a window, use `window.View.HideUntilFirstPaint = false`. |
| `FirstPaintTimeoutMs` | Default 3000 ms: how long `HideUntilFirstPaint` waits for the first frame before showing the browser anyway. A page that never paints stops at this timeout rather than remaining covered. `0` or less removes the limit; then only a first frame or a failed start releases it. |
| `EmbeddedContentAssembly` `EmbeddedContentBaseFolder` | Identifies content in another assembly, such as a Razor class library. |
| `CreateFileProvider(contentRootDir)` | Override to serve content from a different provider. |
| `TryDispatchAsync(Action<IServiceProvider>)` | Runs work on the UI thread; returns `false` once shutdown has started. |
| `MoveFocus(reason)` `NotifyParentWindowPositionChanged()` | Focus and geometry handoffs to the browser. |

Events: `UrlLoading`, `BlazorWebViewInitializing`, `BlazorWebViewInitialized`, `UnhandledException`, and
`BrowserProcessFailed`.

`WebViewColor` names a color for `BackgroundColor`. It is a `readonly record struct` of four bytes: `R`, `G`, `B`, and `A`,
where the default 255 means opaque. `new WebViewColor(13, 21, 36)` is the usual form, `WebViewColor.White` is provided, and
`ToString()` returns `#rrggbb`.

### Window-specific startup members

`BlazorWebViewWindow` and `BorderlessBlazorWebViewWindow` add four members of their own:

| Member | Notes |
| --- | --- |
| `BackgroundColor` | Sets [`BlazorWebView.BackgroundColor`](#the-view) on the window's own view, so the startup color can be set in a window initializer without reaching through `View`. |
| `AutoStartWebView` | Defaults to `true`: the page starts when the message loop first runs, so `return window.Run();` is the whole startup. Setting it to `false` defers startup to an explicit `StartWebViewAsync()` call. Only these two window types start it automatically; a view placed on a plain `Win32Window` by hand is never started. |
| `HideUntilReady` | Defaults to `false`. Set it to `true` and `Run()` skips its own show step, so no empty window reaches the screen. The window appears when the page reports its load finished — a load that ends with an error reveals it too — or after `ReadyTimeoutMs`, whichever comes first. A start that fails before a browser exists also reveals it, so an error state is visible. Showing or hiding the window manually ends the wait for good; from that call on, visibility follows the application and a later load report does not move it. The value is read at `Run()` time, so an assignment afterward takes effect on the next run. This member is on the window, not on `View`. |
| `ReadyTimeoutMs` | Default 5000 ms: how long `HideUntilReady` gives the page before showing the window anyway. A page that never finishes stops at this timeout. `0` or less removes the limit; then only a load report (finished or failed) or a failed start reveals the window. |

## Event arguments

### Navigation and browser events

| Type | Carries |
| --- | --- |
| `UrlLoadingEventArgs` | `Url` and `UrlLoadingStrategy`, which a handler may rewrite: `OpenInWebView`, `OpenExternally`, or `Hide`. Raised for ordinary navigations and new-window requests (`target="_blank"`, `window.open`). The default for a new-window request is `OpenExternally`; `OpenInWebView` blocks it, so no second WebView is opened. |
| `BlazorWebViewInitializingEventArgs` | `Settings` (a copy belonging to this view alone), plus `UserDataFolder`, `BrowserExecutableFolder`, `EnvironmentOptions`, and `CoreWebView2Environment` — all before the browser exists. |
| `BlazorWebViewInitializedEventArgs` | The browser objects before the first navigation. Settings are already applied, so this is where a switch not exposed by the package can still be set on the live `CoreWebView2.Settings`. |
| `BlazorWebViewUnhandledExceptionEventArgs` | `Exception` and `Handled`. Raised only for failures with no awaiting caller: dropped work, a posted `async void` continuation, or a browser process that has exited. Work dispatched by application code faults its own task instead. |
| `BrowserProcessFailedEventArgs` | The WebView2 failure kind, exit code, and `IsTerminal`. |

### Window and message events

| Type | Carries |
| --- | --- |
| `Win32UnhandledExceptionEventArgs` | `Exception` and `Handled`, from the window-procedure boundary. |
| `Win32MessageEventArgs` | `Message`, `WParam`, `LParam`, and settable `Handled` / `Result`. Raised for messages no override claimed. |
| `WindowActivatedEventArgs` | `IsActive`. |
| `WindowSizeChangedEventArgs` | `IsMinimized`, `IsMaximized`, `ClientWidth`, and `ClientHeight`. |
| `WindowStateChangedEventArgs` | `IsMaximized` and `IsMinimized`. |
| `WindowDpiChangedEventArgs` | `Dpi` and `SuggestedBounds` — the rectangle suggested for the new scale, in screen pixels. |

The default navigation policy allows only HTTP(S) URLs on the application's origin, plus relative URLs. An origin consists of
the **scheme, host, and port** together. Other schemes — `file:`, `data:`, and registered protocol handlers — are blocked
because rendering them in the WebView would give foreign content the application's privileges. Set `UrlLoadingStrategy` to
`OpenInWebView` in the handler to allow a URL explicitly.

External launches (the `OpenExternally` outcome) use only the schemes listed in
`WebView2Settings.ExternalLaunchSchemes` (default `http`, `https`, and `mailto`). Anything else is not launched, and a warning
is logged.

## Browser settings

The registered values are read once per view. Either callback configures them, and neither depends on registration order:

```csharp
builder.Services.AddWin32BlazorWebViewAot(settings => settings.IsZoomControlEnabled = true);
// Or, on the builder returned by that call:
builder.Services.AddWin32BlazorWebViewAot().ConfigureWebView2Settings(settings => settings.AllowDownloads = true);
```

A manually registered `WebView2Settings` instance still works. The builder adds only missing registrations (`TryAddSingleton`)
and leaves yours in place. Callbacks run per view on that view's own copy, after the template and developer-tools decision and
before the application's `BlazorWebViewInitializing`, so one window's choice does not reach another:

```csharp
builder.Services.AddSingleton(new WebView2Settings { AreDefaultScriptDialogsEnabled = false });
builder.Services.AddWin32BlazorWebViewAot();
```

The registered object is the app-wide **template**. Each view copies it before its browser exists and applies the copy, so a
change in one view — including enabling developer tools for a single window — cannot affect another view. Configuration belongs
at startup rather than in response to runtime events.

For a single window with different values, `Settings` in `BlazorWebViewInitializing` already holds that view's copy:

```csharp
window.BlazorWebViewInitializing += (_, e) =>
{
    e.Settings.IsZoomControlEnabled = true; // This window only.
};
```

Everything is applied to the browser *before* `BlazorWebViewInitialized` fires. Handlers of that later event can still reach
the live `CoreWebView2.Settings` for a switch this package does not expose.

### Browser behavior

| Property | Default | Reason |
| --- | --- | --- |
| `AreDevToolsEnabled` | `false` | DevTools are disabled in shipped applications. `AddBlazorWebViewDeveloperTools()` enables them for Debug, together with the required accelerator keys. |
| `AreDefaultContextMenusEnabled` | `false` | The desktop application provides its own right-click menu. |
| `IsStatusBarEnabled` | `false` | The URL preview strip is browser UI, not part of an application window. |
| `AreBrowserAcceleratorKeysEnabled` | `false` | Browser shortcuts such as Ctrl+R, F5, Ctrl+F, and Ctrl+P are disabled. Text-editing shortcuts such as Ctrl+C/V/X/A/Z remain available. |
| `IsBuiltInErrorPageEnabled` | `true` | A failed navigation shows its reason instead of leaving a blank window. |
| `ZoomFactor` | `1.0` | Sets the initial zoom; user zoom controls are configured separately. |
| `IsPasswordAutosaveEnabled` | `false` | Passwords remain in the application's chosen store, and the browser does not prompt to save them. |
| `IsGeneralAutofillEnabled` | `false` | Browser autofill is disabled for application forms. |
| `IsSwipeNavigationEnabled` | `false` | There is no browser navigation history for swipe gestures; page content can provide its own gestures. |
| `IsZoomControlEnabled` | `false` | Keyboard zoom (Ctrl with `+`, `-`, or `0`) is disabled; `ZoomFactor` still sets the rendered zoom. |
| `IsPinchZoomEnabled` | `false` | Prevents unintended pinch gestures from changing the page layout. |
| `AreDefaultScriptDialogsEnabled` | `true` | Keeps `alert`, `confirm`, and `prompt` available so a script or library can report a problem. An application that draws its own dialogs sets this to `false`. |

### Security and external content

| Property | Default | Reason |
| --- | --- | --- |
| `ExternalLaunchSchemes` | `http`, `https`, `mailto` | The only schemes passed to the operating system for an external navigation or new-window request. Others, such as `file:`, `search-ms:`, and registered protocol handlers, are not launched and a warning is logged. |
| `AllowedFrameOrigins` | Empty | HTTP(S) origins whose frames may load inside the page. The application's own origin and frames with no origin (`about:blank`, `data:`, or a relative path) pass; every other origin is blocked and logged. Add an entry only for content that must be embedded. |
| `AllowPermissions` | `false` | Whether requests for camera, microphone, location, clipboard, or notifications are granted. There is no browser prompt in an application window, so a grant happens silently; the default denies. Requests and grants are logged. |
| `AllowDownloads` | `false` | Whether a page-started download proceeds; otherwise it is blocked and logged. Files are not saved to disk without permission. |
| `ExternalLaunchesPerMinute` | `10` (`0` = unlimited) | Rate limit for handing an address to the operating system, counted per scheme and per view. Excess launches are dropped and logged so a page cannot keep opening them. |

`AreHostObjectsAllowed` defaults to `false`. Host objects are a bridge into application code, so they stay off until one is
registered and the switch is opened. A switch that the installed runtime does not support is skipped instead of raising an
error, so an application on an older runtime keeps that runtime's behavior.

### Content Security Policy

The page supplies the CSP; this package sets none. Each page carries its own policy, and `index.html` is served verbatim, so a
`<meta>` tag near the top of `<head>` is parsed and enforced by WebView2 without another setting:

```html
<head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <meta http-equiv="Content-Security-Policy" content="default-src 'self'; base-uri 'self'; object-src 'none'" />
    <!-- everything else -->
</head>
```

Three directives make up the policy:

- `default-src` covers scripts, styles, images, and fonts.
- `base-uri` stops an injected `<base>` tag from redirecting relative URLs.
- `object-src 'none'` excludes `<object>` and `<embed>`.

The samples include this line in `index.html`, after `charset` and `viewport` and before the stylesheet link, so it governs
every `<link>` and `<script>` below it.

The requirements of a WebView application differ from browser-app recipes in the ASP.NET Core documentation:

- **No `connect-src` entries for the framework.** Blazor's WebView transport uses `chrome.webview` messaging, not `fetch` or a
  WebSocket, so there is no `ws:` or `wss:` entry to allow.
- **No `'unsafe-eval'` or `'wasm-unsafe-eval'`.** Framework startup and interop do not require string evaluation. A page that
  loads WebAssembly may need `'wasm-unsafe-eval'` in `script-src`.
- **Inline `<script>` blocks and inline event handlers are blocked.** Declare hashes with `'unsafe-hashes'` and the appropriate
  `'sha256-...'` value, or move the script to a file. The samples use `wwwroot/js/bridge.js`.
- **Inline `style="..."` attributes are blocked.** Use classes and a stylesheet, or add `style-src 'self' 'unsafe-inline'`.
  The latter restores the injection risk that a CSP is meant to block.
- **Add directives only for content that is loaded.** `img-src 'self' data:` covers images embedded as data URIs, and
  `connect-src 'self'` covers application code that calls `fetch`. Every additional directive widens what the page may load.
- **Code passed as a string is blocked.** Inline handlers and `eval`/`new Function` fail as they do on the web;
  `'unsafe-eval'` restores them only where genuinely required. In a Blazor app, `JS.InvokeAsync<string>("eval", "...")` also
  fails. Use a named function in an external file instead, as the samples do.

Two protections are unavailable to a `<meta>` tag and to application code alike, because every byte served from this origin
comes through the package's resource handler and there is no response hook:

- `frame-ancestors`, which has no effect in a meta-tag policy; it is read only as a response header.
- Headers on non-page assets, such as `X-Content-Type-Options`, `Cross-Origin-Resource-Policy`, and `Cache-Control` on an
  image, font, or JSON file.

The navigation policy compares the URL's origin with the application's origin, using scheme, host, and port. Closing a gap
that requires an origin comparison needs a response hook this package does not expose. Until one exists, serve content that
did not originate with the application from another location.

## Unhandled failures

A failure with no awaiting caller — dropped work, a posted `async void` continuation that faulted, or a browser process that
exited — reaches `UnhandledException`. One setting controls what happens next in both JIT and Native AOT builds:

```csharp
Win32MessageQueue.UnhandledExceptionPolicy = Win32UnhandledExceptionBehavior.Ignore; // Default: ExitProcess.
```

- `ExitProcess` (default): Writes the exception to standard error, then ends the process with exit code `0x80131623`. The code
  is the same in both build shapes.
- `FailFast`: In a JIT build, the runtime reports the escaped exception and the process dies with `0xE0434352`. In Native AOT,
  a kernel hard error is raised after the report; the operating system displays its own "System Error" dialog, which cannot be
  suppressed from inside the process with `SetErrorMode` (`SEM_FAILCRITICALERRORS` and `SEM_NOGPFAULTERRORBOX`) or the tested
  `WerSetFlags` modes. The process then finishes with exit code `0`. That dialog is why this is not the default.
- `Ignore`: Reports the failure and keeps the application running in both build shapes.

`Handled = true` keeps the process running for that failure alone; the policy decides every unclaimed failure. Process exit
never runs on the reporting thread: `AppDomain.ProcessExit` handlers run synchronously on whichever thread calls
`Environment.Exit`, so a handler that marshals to the UI thread could wait on a pump inside its own exit call. A dedicated
thread ends the process after a short grace.

A shutdown race is logged at Debug instead of raised when the browser or view is gone, or the renderer no longer holds the
component that threw. The second case is recognized only by an ASP.NET Core error-message sentence. The first occurrence logs
a Warning naming that wording; later occurrences remain at Debug.

## MSBuild properties

Set these properties in the application project file. The defaults come from `build/Win32BlazorWebViewAot.targets` and the
library `.csproj`.

- `Win32BlazorWebViewAotEmbedContent` — **Default:** `true` for `dotnet publish`, `false` for a build of any configuration.
  **Effect:** Compiles static content into the assembly instead of shipping it beside the executable. A normal build produces a
  folder that runs directly, so its content stays as loose files and HTML or CSS edits appear on reload. Setting `true` also
  embeds content in a build.
- `Win32BlazorWebViewAotEmbeddedBaseFolder` — **Default:** `wwwroot`. **Effect:** Prefix stripped from resource names; it must
  match `BlazorWebView.EmbeddedContentBaseFolder`.
- `Win32BlazorWebViewAotContentRoot` — **Default:** `wwwroot`. **Effect:** Folder searched when a project has no static web
  assets.
- `Win32BlazorWebViewAotProvideBlazorWebViewJs` — **Default:** `true`. **Effect:** Supplies `_framework/blazor.webview.js` and
  `blazor.modules.json` to projects without static web assets.
- `Win32BlazorWebViewAotDisableRdXml` — **Default:** unset; set `true` to skip. **Effect:** Stops rooting the generic JSON
  converters requested at runtime by Blazor's IPC.
- `Win32BlazorWebViewAotIcon` — **Default:** `$(ApplicationIcon)` when set, otherwise off. **Effect:** Sends an `.ico` to both
  destinations: the executable's native resources for Explorer and an embedded resource named
  `WindowIcon.ApplicationResourceName`. `FromApplication()` still resolves under single-file publish.
- `Win32BlazorWebViewAotEmbedWebView2Loader` — **Default:** `true`. **Effect:** With a `RuntimeIdentifier` — set by every
  self-contained, Native AOT, and single-file publish — embeds **that one architecture** of `WebView2Loader.dll` into the
  application assembly as `runtimes\win-<arch>\native\WebView2Loader.dll`. This keeps the executable single-file without
  including architectures the process cannot load. With no `RuntimeIdentifier`, nothing is embedded and NuGet places the DLL
  beside the executable.
- `Win32BlazorWebViewAotLoaderDir` — **Default:** unset. **Effect:** Points to a folder containing `WebView2Loader.dll` for a
  project that stores it outside the paths this build searches.

Content naming changed in 1.1.0: resource names are the site path (`wwwroot/css/app.css`) rather than a dotted name
(`wwwroot.css.app.css`), and only that name maps a request to bytes. Rebuilding is enough for an application whose content the
package embeds; content embedded by hand requires an explicit `<LogicalName>`, and 1.0.0's dotted names no longer resolve.

The following values are defaults applied only where the property was left empty, and so are the defaults set on the consuming
project: `TrimMode=partial`, `JsonSerializerIsReflectionEnabledByDefault=true`, `StaticWebAssetBasePath=/`, and
`StaticWebAssetProjectMode=Root`. Set the last two yourself when one window hosts several Blazor apps or when content shares a
site root.
