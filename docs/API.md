# API reference

This reference lists the main application public members and their behavior.
If you are building your first application, start with [START.md](START.md). Use this document to look up details after the
getting-started guide.

Key terms used in this reference:

- **STA** — single-threaded apartment, the thread model required by Win32 window creation.
- **HWND** — Win32 window handle.
- **DIP** — device-independent pixel, a unit that scales with the display.
- **Native AOT** — ahead-of-time compilation to a native executable.
- **Trimming** — removal of unused code during publish.
- **CSP** — Content Security Policy, a browser rule set for controlling loaded resources.

## Contents

Registration:

- [BlazorWebViewServiceCollectionExtensions](#blazorwebviewservicecollectionextensions)
- [IWin32BlazorWebViewAotBuilder](#iwin32blazorwebviewaotbuilder)
- [BlazorWebViewDeveloperTools](#blazorwebviewdevelopertools)

Windows:

- [Win32Window](#win32window)
  - [Construction](#construction)
  - [Sizing](#sizing)
  - [Overriding a window](#overriding-a-window)
- [BlazorWebViewWindow](#blazorwebviewwindow)
- [BorderlessBlazorWebViewWindow](#borderlessblazorwebviewwindow)

View and components:

- [BlazorWebView](#blazorwebview)
- [RootComponentsCollection](#rootcomponentscollection)
- [RootComponent](#rootcomponent)

Supporting types:

- [WindowIcon](#windowicon)
- [WebViewColor](#webviewcolor)
- [WindowStyles](#windowstyles)
- [WindowCornerPreference](#windowcornerpreference)
- [UrlLoadingStrategy](#urlloadingstrategy)
- [WebView2Settings](#webview2settings)

Event arguments:

- [UrlLoadingEventArgs](#urlloadingeventargs)
- [BlazorWebViewInitializingEventArgs](#blazorwebviewinitializingeventargs)
- [BlazorWebViewInitializedEventArgs](#blazorwebviewinitializedeventargs)
- [BlazorWebViewUnhandledExceptionEventArgs](#blazorwebviewunhandledexceptioneventargs)
- [BrowserProcessFailedEventArgs](#browserprocessfailedeventargs)
- [Win32UnhandledExceptionEventArgs](#win32unhandledexceptioneventargs)
- [Win32MessageEventArgs](#win32messageeventargs)
- [WindowActivatedEventArgs](#windowactivatedeventargs)
- [WindowSizeChangedEventArgs](#windowsizechangedeventargs)
- [WindowStateChangedEventArgs](#windowstatechangedeventargs)
- [WindowDpiChangedEventArgs](#windowdpichangedeventargs)

Guides:

- [Browser settings](#browser-settings)
- [Content Security Policy](#content-security-policy)
- [Unhandled failures](#unhandled-failures)
- [MSBuild properties](#msbuild-properties)

## Registration

Register the library in your application's service collection. The developer-tools call is normally for Debug builds; see the
[FAQ](FAQ.md#f12-and-f5-do-nothing).

### BlazorWebViewServiceCollectionExtensions

Provides the service-registration extension methods.

#### BlazorWebViewServiceCollectionExtensions methods

| Method | Description |
| --- | --- |
| `AddBlazorWebViewDeveloperTools(IServiceCollection)` | Enables developer tools and browser accelerator keys, and returns `IServiceCollection`. Call it from a Debug build when you need the browser console. |
| `AddWin32BlazorWebViewAot(IServiceCollection)` | Adds the Blazor Hybrid and WebView2 services and returns `IWin32BlazorWebViewAotBuilder`. Registrations use `TryAdd`, so an existing application registration takes precedence. |
| `AddWin32BlazorWebViewAot(IServiceCollection, Action<WebView2Settings>)` | Adds the same services and applies the callback to each view's own settings copy, regardless of registration order. |

```csharp
services.AddWin32BlazorWebViewAot();
services.AddBlazorWebViewDeveloperTools(); // Debug only; see the FAQ.
```

### IWin32BlazorWebViewAotBuilder

Returned by `AddWin32BlazorWebViewAot`.

#### IWin32BlazorWebViewAotBuilder properties

| Property | Description |
| --- | --- |
| `Services` | The service collection being configured. |

#### IWin32BlazorWebViewAotBuilder methods

| Method | Description |
| --- | --- |
| `ConfigureWebView2Settings(Action<WebView2Settings>)` | Applies a callback to each view's own settings copy after developer-tools settings are settled and before the view's initialization event. See [Browser settings](#browser-settings). |
| `UseSharedCoreWebView2Environment(Func<IServiceProvider, CancellationToken, ValueTask<IComObject<ICoreWebView2Environment>>>)` | Creates one environment on the first requesting view and runs on that view's thread. |
| `UseSharedCoreWebView2Environment(IComObject<ICoreWebView2Environment>)` | Shares a caller-owned environment; views do not dispose it. |

The environment overload shares a caller-owned environment; views do not dispose it. Share it only across windows on the
same UI thread. The factory overload creates one environment on the first requesting view and runs on that view's thread.
A failed creation is retried on the next view. The application owns the returned environment. The factory does not receive
the requesting view's cancellation token, so one view's canceled wait does not cancel creation for the other views.

### BlazorWebViewDeveloperTools

#### BlazorWebViewDeveloperTools properties

| Property | Default | Description |
| --- | --- | --- |
| `Enabled` | `false` | Controls whether browser developer tools are enabled. Use `AddBlazorWebViewDeveloperTools()` in a Debug build to enable them. |

## Windows

The window types form one inheritance hierarchy:

| Type | Frame | Base type |
| --- | --- | --- |
| `BlazorWebViewWindow` | Native caption; the client area hosts a Blazor app. This is the usual choice. | `Win32Window` |
| `BorderlessBlazorWebViewWindow` | No frame; the page occupies every edge. | `BlazorWebViewWindow` |
| `Win32Window` | No page; a native window on its own. | None |

`Win32Window` is the base type for native windows and for both view-hosting types. The subsections below document its
members and behaviors. Derived types list their own or forwarded members and link back to this section for inherited API.

### Win32Window

`Win32Window` implements `IDisposable` and owns the native window, message loop, geometry, input, and window events.

#### Win32Window constructors

| Constructor | Notes |
| --- | --- |
| `Win32Window(string? title = null, WINDOW_STYLE style = WindowStyles.TitleBar, WINDOW_EX_STYLE extendedStyle = WindowStyles.Composition, RECT? rect = null)` | Creates the native window and its handle. |

#### Win32Window properties

Rectangles and DPI use screen pixels unless a member name ends in `Dip`; see [Sizing](#sizing). DIP values remain visually
consistent across display-scale changes. If width or height is unassigned at creation, `CW_USEDEFAULT` supplies the default.
Changing either dimension keeps the top-left corner fixed and moves the right or bottom edge. `Title` and `Icon` are
UI-thread properties and can be assigned before or after `Show()`. With `null`, minimum limits use the built-in 200 × 120
DIPs scaled by the display and maximum limits are unlimited; a minimum larger than a maximum is passed through as given.
See [the FAQ](FAQ.md#a-new-window-covers-most-of-the-screen) for default window coverage.

| Property | Notes |
| --- | --- |
| `ClientRect` | The client area in screen pixels; the page is resized through `WM_SIZE`. |
| `CornerPreference` | `Default`, `DoNotRound`, `Round` (default), or `RoundSmall`. It can be assigned in an object initializer or while the window is visible. Each assignment is passed to DWM; a maximized window is never rounded. |
| `Dpi` | The current DPI used for geometry conversion. |
| `Handle` | The native window handle. |
| `Height` | Whole window height in screen pixels, read from the operating system on each access. Assignment keeps the top-left corner fixed; a maximized window is restored first. |
| `Icon` | The window icon. Changes update the title bar, taskbar, and Alt+Tab; `null` restores the executable-icon fallback. |
| `IsClosing` | Whether a close has been requested. |
| `IsDisposed` | Whether disposal has started. |
| `IsMaximized` | Whether the window is maximized; read from the operating system on each access. |
| `IsVisible` | Whether the window is visible. |
| `LocationDip` | The window origin in DIPs as a `(double, double)` tuple. |
| `ManagesProcessDpiAwareness` | Static property. Defaults to `true`: the first window calls `SetProcessDpiAwarenessContext` for Per-Monitor v2 awareness **for the whole process**. Set it to `false` before any window exists to leave awareness to the application manifest or an explicit startup call. The first call fixes the value; later calls fail, and that failure is ignored, so the setting cannot be undone. |
| `MaxHeight` | Maximum height in screen pixels; `null` means no maximum. |
| `MaxHeightDip` | Maximum height in DIPs; nullable like `MaxHeight`. |
| `MaxWidth` | Maximum width in screen pixels; `null` means no maximum. |
| `MaxWidthDip` | Maximum width in DIPs; nullable like `MaxWidth`. |
| `MinHeight` | Minimum height in screen pixels; `null` uses the default minimum. |
| `MinHeightDip` | Minimum height in DIPs; nullable like `MinHeight`. |
| `MinWidth` | Minimum width in screen pixels; `null` uses the default minimum. |
| `MinWidthDip` | Minimum width in DIPs; nullable like `MinWidth`. |
| `QuitOnDestroy` | Defaults to `true` and takes effect only when this is the **last live window** on its thread. Closing one of two windows leaves the application running; closing the second returns from `Run()`. Hidden windows count, so a splash or helper window can keep the loop alive unless `QuitOnDestroy` is `false`. |
| `ResizeBorderDip` | Input band on a borderless window; default 8 DIP. |
| `SizeDip` | The whole window size in DIPs as a `(double, double)` tuple. |
| `Title` | Caption, taskbar text, and Alt+Tab label. |
| `Width` | Whole window width in screen pixels, read from the operating system on each access. Assignment keeps the top-left corner fixed; a maximized window is restored first. |
| `WindowRect` | The whole window rectangle in screen pixels; writable; see [Sizing](#sizing). |

#### Win32Window methods

| Method | Notes |
| --- | --- |
| `BeginDrag()` | Starts the native move loop while a mouse button is down. A second press within the double-click time is reported as a native double-click, so the window maximizes or restores instead. A page-drawn title bar needs no `dblclick` handler because the move loop consumes the DOM click pair. |
| `BeginDragAsync(CancellationToken)` | Requests the native move loop on a later message-pump turn and completes when the loop ends. Use it from a WebView2 event handler or an `[JSInvokable]` method when running the modal loop there would hold the callback and browser events. |
| `Center()` | Centers the window in the work area of its current monitor, moved back until it fits. |
| `Center(owner)` | Centers the window in the work area of another window's monitor, moved back until it fits. |
| `Close()` | Posts `WM_CLOSE`; shutdown runs in order. |
| `Dispose()` | Releases the window without waiting for a close. It is safe from **any** thread and never throws. If called on another thread, it posts the teardown request to the thread that owns the window, so `IsDisposed` becomes true when that thread next pumps. A thread that stops pumping leaves its window alive until the process exits. Destroying the HWND ends the loop; disposing the last live window of a thread returns from `Run()`. See [Closing or disposing a window does not end `Run()`](FAQ.md#closing-or-disposing-a-window-does-not-end-run). |
| `Hide()` | Hides the window. Calling it before `Run()` keeps the window off screen until `Show()`; the page starts either way. |
| `Maximize()` | Maximizes the window. |
| `Minimize()` | Minimizes the window. |
| `Move(x, y)` | Sets the window origin in screen pixels. Neither activates the window nor changes its order among windows. With no origin at creation, the first window is placed near the desktop's top-left corner and later windows are cascaded by about 25 DIP with the size unchanged. |
| `Resize(w, h)` | Sets the window size in screen pixels. Neither activates the window nor changes its order among windows. |
| `ResizeDip(w, h)` | Sets the window size in DIPs; see [Sizing](#sizing). |
| `Restore()` | Restores the window. |
| `Run()` | Shows this window unless `Hide()` was the last visibility call, then pumps messages until the window is destroyed and returns the exit code. It does not affect other windows. For a view-hosting window, the first pass also starts the page unless `AutoStartWebView` is `false`. `Hide()` before `Run()` keeps it hidden; `HideUntilReady` can delay showing it until the page is ready. |
| `SetMaximumSize(w, h)` | Sets both maximum axes in one call; equivalent to assigning `MaxWidth` and `MaxHeight`, where `0` means no limit on that axis. |
| `SetMinimumSize(w, h)` | Sets both minimum axes in one call; equivalent to assigning `MinWidth` and `MinHeight`, where `0` means no limit on that axis. |
| `Show()` | Shows the window. It can be called before `Run()`, while messages pump, or afterward; a later `Show()` displays a loaded page. |
| `ShowSystemMenu(POINT)` | Opens the Alt+Space menu at a screen point. |
| `TryPostBeginDrag()` | Requests the same move loop on a later message-pump turn; returns `false` when this thread has no queue pumping. Call `BeginDrag()` directly in that case. |

Size, activation, and order are unchanged by `Center()` and `Center(owner)`; the return value is `false` only when no
monitor can be read.

#### Win32Window events

| Event | Notes |
| --- | --- |
| `Activated` | Reports focus (`IsActive`); raised from message dispatch on the window's own thread. |
| `Closed` | Follows a completed teardown. |
| `Closing` | Carries `CancelEventArgs`: setting `Cancel = true` refuses the close and the window remains closable. |
| `DpiChanged` | Reports a DPI change with the suggested bounds; raised from message dispatch on the window's own thread. |
| `MessageReceived` | Every message this window handles that no override claimed first; see [Overriding a window](#overriding-a-window). |
| `Resized` | Reports the client size after a resize or scale change; raised from message dispatch on the window's own thread. |
| `SessionEnding` | Covers logoff or shutdown. The operating system handles the session first so it can end; the event then fires and normal teardown runs. Asynchronous cleanup still completes. `OnSessionEnding()` is the subclass hook. |
| `StateChanged` | Reports minimize, maximize, or restore; raised from message dispatch on the window's own thread. |
| `UnhandledMessageException` | Static event; reports exceptions thrown inside the window procedure. |

#### Visibility and lifecycle

Visibility can change on the window's own thread before `Run()`, while it pumps messages, or afterward. See
[Win32Window methods](#win32window-methods) and [Win32Window properties](#win32window-properties) for the individual
members.

#### Dragging and geometry

See [Win32Window properties](#win32window-properties) and [Win32Window methods](#win32window-methods) for dragging and
geometry members. Geometry units and sizing rules are in [Sizing](#sizing).

#### Events and messages

Events are raised from message dispatch on the window's own thread unless a row notes otherwise.

Event argument types are documented in [Event arguments](#event-arguments).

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
`StartWebViewAsync()` is required; see [`AutoStartWebView`](#blazorwebviewwindow-properties).

#### Construction

The constructor signature is listed in [Win32Window constructors](#win32window-constructors).

| Argument | Notes |
| --- | --- |
| `title` | Caption, taskbar text, and Alt+Tab label; `null` gives an empty label. |
| `rect` | Initial whole-window rectangle in screen pixels, including the frame, as `left`, `top`, `right`, and `bottom`. If `null`, the default origin and size are used: the first window appears near the desktop's top-left at about three quarters of the screen width, and later windows are offset by roughly 25 DIP. See [the FAQ](FAQ.md#two-windows-open-almost-on-top-of-each-other). |
| `style` | Public on `Win32Window` and `protected` on both view-hosting types for a subclass that provides other chrome. Use `WindowStyles.TitleBar` or `WindowStyles.Borderless`. Styles are fixed at `CreateWindowExW` time. |
| `extendedStyle` | Public on `Win32Window` and `protected` on both view-hosting types for a subclass that provides other chrome. Use `WS_EX_NOREDIRECTIONBITMAP`. Styles are fixed at `CreateWindowExW` time, so changing the frame requires another window. |

The constructor calls `CreateWindowExW` and requires an **STA** thread. Another apartment, or a failed creation, throws
`InvalidOperationException`. Nothing reaches the message loop until `Show()` or `Run()`.

#### Sizing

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

#### Overriding a window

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

### BlazorWebViewWindow

`BlazorWebViewWindow` derives from `Win32Window` and hosts a `BlazorWebView` in a window with the native title bar.

#### BlazorWebViewWindow constructors

| Constructor | Description |
| --- | --- |
| `BlazorWebViewWindow(string? title = null, RECT? rect = null)` | Creates the window and its view with `WindowStyles.TitleBar` and `WindowStyles.Composition`. |
| `protected BlazorWebViewWindow(string? title, WINDOW_STYLE style, WINDOW_EX_STYLE extendedStyle, RECT? rect)` | Allows a subclass to choose the frame; styles are fixed at creation. |

#### BlazorWebViewWindow properties

| Property | Description |
| --- | --- |
| `AllowDrop` | Forwarded to `View.AllowDrop`. |
| `AutoStartWebView` | Defaults to `true`: the page starts when the message loop first runs, so `return window.Run();` is the whole startup. Setting it to `false` defers startup to an explicit `StartWebViewAsync()` call. Both view-hosting window types start it automatically; a view placed on a plain `Win32Window` by hand is never started. |
| `BackgroundColor` | Forwarded to `View.BackgroundColor`; see [The view](#the-view). |
| `HideUntilReady` | Defaults to `false`. Set it to `true` and `Run()` skips its own show step, so no empty window reaches the screen. The window appears when the page reports its load finished — a load that ends with an error reveals it too — or after `ReadyTimeoutMs`, whichever comes first. A start that fails before a browser exists also reveals it, so an error state is visible. Showing or hiding the window manually ends the wait for good; from that call on, visibility follows the application and a later load report does not move it. The value is read at `Run()` time, so an assignment afterward takes effect on the next run. This member is on the window, not on `View`. |
| `HostPage` | Forwarded to `View.HostPage`. |
| `ReadyTimeoutMs` | Default 5000 ms: how long `HideUntilReady` gives the page before showing the window anyway. A page that never finishes stops at this timeout. `0` or less removes the limit; then only a load report (finished or failed) or a failed start reveals the window. |
| `RootComponents` | The view's `RootComponentsCollection`. |
| `Services` | Forwarded to `View.Services`. |
| `StartPath` | Forwarded to `View.StartPath`. |
| `View` | The hosted `BlazorWebView`; see [The view](#the-view). |

#### BlazorWebViewWindow methods

| Method | Description |
| --- | --- |
| `StartWebViewAsync(CancellationToken)` | Forwarded to `View.StartWebViewAsync`; creates the browser, mounts components, and starts navigation. |

#### Window startup members

Automatic startup and ready-window visibility are controlled by the properties in
[BlazorWebViewWindow properties](#blazorwebviewwindow-properties).

#### BlazorWebViewWindow events

| Event | Description |
| --- | --- |
| `BlazorWebViewInitialized` | Forwarded to the view's initialized event. |
| `BlazorWebViewInitializing` | Forwarded to the view's initialization event. |
| `BrowserProcessFailed` | Forwarded to the view's browser-process failure event. |
| `UnhandledException` | Forwarded to the view's unhandled-exception event. |
| `UrlLoading` | Forwarded to the view's navigation event. |

See [Event arguments](#event-arguments) for the event-argument types.

#### Overrides

`OnConstructed`, `ShowWindowAtRun`, `OnVisibilityChanged`, `OnActivated`, `OnCloseRequested`, and `Dispose(bool)` implement
automatic startup, ready-window visibility, focus, and teardown. The base construction and override timing rules are in
[Overriding a window](#overriding-a-window).

### BorderlessBlazorWebViewWindow

`BorderlessBlazorWebViewWindow` derives from `BlazorWebViewWindow`. It declares only the following constructor; all other
members are inherited from `BlazorWebViewWindow` and `Win32Window`.

#### BorderlessBlazorWebViewWindow constructors

| Constructor | Description |
| --- | --- |
| `BorderlessBlazorWebViewWindow(string? title = null, RECT? rect = null)` | Creates a borderless window and its view with `WindowStyles.Borderless` and `WindowStyles.Composition`. The frame is fixed at creation. |

<a id="window-icons"></a>

## Supporting types

### WindowIcon

`WindowIcon` is one parsed `.ico` container assigned to `Win32Window.Icon`. Only `.ico` files are supported. Export an SVG as
`.ico` with 16, 32, and 48 px entries first.

#### WindowIcon constants

| Constant | Notes |
| --- | --- |
| `ApplicationResourceName` | The manifest resource name used by the build wiring and `FromApplication()`. |

#### WindowIcon methods

| Method | Notes |
| --- | --- |
| `Dispose()` | Provided for `IDisposable`; the icon owns no unmanaged resources, and windows do not dispose a shared icon. The creator retains ownership of the managed container. |
| `FromApplication()` | Returns the icon embedded under `ApplicationResourceName`, searching the entry assembly and the library assembly; returns `null` when no valid icon is found. |
| `FromBytes(icoContainer)` | Loads an `.ico` container from its bytes. `.svg` and `.png` are rejected with a message requiring an `.ico` export. |
| `FromEmbeddedResource(assembly, name)` | Loads an icon compiled into an assembly under any logical name. |
| `FromFile(path)` | Loads a loose `.ico` file. `.svg` and `.png` are rejected with a message requiring an `.ico` export. |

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

### WebViewColor

`WebViewColor` is a `readonly record struct` used by `BlazorWebView.BackgroundColor`.

#### WebViewColor constructors

| Constructor | Description |
| --- | --- |
| `WebViewColor(byte R, byte G, byte B, byte A = 255)` | Creates a color with red, green, blue, and optional alpha channels; the default alpha is opaque. |

#### WebViewColor properties

| Property | Description |
| --- | --- |
| `A` | The alpha channel; defaults to `255` (opaque). |
| `B` | The blue channel. |
| `G` | The green channel. |
| `R` | The red channel. |

#### WebViewColor fields

| Field | Description |
| --- | --- |
| `White` | The opaque white color. |

#### WebViewColor methods

| Method | Description |
| --- | --- |
| `ToString()` | Returns the red, green, and blue channels as `#rrggbb`. |

### WindowStyles

Provides the style constants and helpers used by `Win32Window` constructors.

#### WindowStyles constants

| Constant | Description |
| --- | --- |
| `Borderless` | A resizable top-level window without a drawn caption or frame; native sizing, snap layouts, and the system menu remain available. |
| `Composition` | The extended style for composition-rendered content: `WS_EX_NOREDIRECTIONBITMAP`. |
| `TitleBar` | A normal top-level window with the Windows caption and frame. |

#### WindowStyles methods

| Method | Description |
| --- | --- |
| `ApplyFrameChange(hwnd)` | Requests a frame recomputation after non-client size changes; intended for native window customization. |
| `HasTitleBar(style)` | Returns `true` when `WS_CAPTION` is present. |

### WindowCornerPreference

Controls DWM window-corner rounding through `Win32Window.CornerPreference`.

#### WindowCornerPreference values

| Value | Description |
| --- | --- |
| `Default` | Uses the system default; on Windows 11 this means rounded corners. |
| `DoNotRound` | Uses square corners. |
| `Round` | Uses the standard rounded radius. |
| `RoundSmall` | Uses the smaller radius for compact windows. |

A maximized window is never rounded. Windows 10 and earlier ignore the corner attribute.

### UrlLoadingStrategy

Specifies where a navigation opened by `UrlLoadingEventArgs` should go.

#### UrlLoadingStrategy values

| Value | Description |
| --- | --- |
| `Hide` | Cancels the navigation without opening it anywhere. |
| `OpenExternally` | Opens in the operating system's default handler, outside the application. |
| `OpenInWebView` | Opens inside the current WebView. |

## The view

### BlazorWebView

`BlazorWebView` implements `IAsyncDisposable` and hosts Razor components in a `Win32Window`'s composition tree.
Create, start, and dispose it on the window's STA UI thread with a message loop. `BlazorWebViewWindow` creates and drives
one automatically.

#### BlazorWebView constructors

| Constructor | Description |
| --- | --- |
| `BlazorWebView(Win32Window window)` | Uses the message queue of the window's thread. |
| `BlazorWebView(Win32Window window, Win32MessageQueue queue)` | Uses the specified queue; it must belong to the window's thread. |

#### BlazorWebView properties

| Property | Notes |
| --- | --- |
| `AllowDrop` | Defaults to `true`. Registration during construction is best effort: if it fails, a Warning is logged (`Drag & drop is unavailable on this window; the page still works.`) and the value stays `false`; the page starts either way. An `AllowDrop` assignment made by hand still reports failure as an exception. |
| `BackgroundColor` | The color behind the page. It fills the client area before startup has drawn anything and shows through wherever a page paints nothing. Assign a `WebViewColor` before the window first appears, for example `BackgroundColor = new WebViewColor(13, 21, 36)`. The default `null` follows the Windows light or dark app mode: white or RGB(32, 32, 32). That mode is read once when the view is constructed from `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme`; an unreadable value means light. Assigning later repaints the current surface and passes the color to the browser. |
| `CompositionController` | The composition controller this view renders through, or `null` before start. |
| `Controller` | The browser controller, or `null` before start and after disposal. |
| `Dispatcher` | Blazor's dispatcher over the window's message queue. A failure faults the awaiting task instead of being reported as unhandled. |
| `EmbeddedContentAssembly` | Identifies content in another assembly, such as a Razor class library. |
| `EmbeddedContentBaseFolder` | The base folder for embedded content in another assembly. |
| `FirstPaintTimeoutMs` | Default 3000 ms: how long `HideUntilFirstPaint` waits for the first frame before showing the browser anyway. A page that never paints stops at this timeout rather than remaining covered. `0` or less removes the limit; then only a first frame or a failed start releases it. |
| `HideUntilFirstPaint` | Defaults to `true`: the browser stays out of the composition tree until its first frame arrives, so the startup gap shows `BackgroundColor` rather than an unpainted surface. The window itself still appears when `Run()` is called; only the page is held back, and the browser keeps rendering while held so that first frame can arrive. Set it to `false` before starting for the behavior of releases up to v1.2. On a window, use `window.View.HideUntilFirstPaint = false`. |
| `HostPage` | The host page path inside the application's static content, for example `wwwroot/index.html`; must be set before startup. |
| `IsDisposed` | `true` once disposal has started. |
| `IsVisible` | Shows or hides the page. The browser renders only while this is `true` and the window is neither minimized nor hidden, so a resize does not change it. |
| `RootComponents` | The collection used to mount components; see [RootComponentsCollection](#rootcomponentscollection). |
| `Services` | Services for this view and its components; must be set before startup. |
| `StartPath` | The path the app navigates to once Blazor has started; defaults to `/`. |
| `WebView` | The browser instance, or `null` before start and after disposal. |
| `Window` | Direct access to the underlying window. |

#### BlazorWebView methods

| Method | Notes |
| --- | --- |
| `CreateFileProvider(contentRootDir)` | Override to serve content from a different provider. |
| `DisposeAsync()` | Disconnects components and the browser. It must run on the UI thread; later calls return the same task. |
| `MoveFocus(reason)` | Hands focus to the browser. |
| `NotifyParentWindowPositionChanged()` | Hands the parent window geometry to the browser. |
| `StartWebViewAsync(CancellationToken)` | Creates the browser, mounts root components, and issues the first navigation. A direct call is rarely needed: showing a window and calling `Run()` performs both steps. A direct call chooses the moment, such as after a splash screen or sign-in, and must not be awaited before pumping because its callbacks arrive through that pump. A call while startup is in flight returns the same task; a canceled or faulted attempt releases its resources so another call can start again. |
| `TryDispatchAsync(Action<IServiceProvider>)` | Runs work on the UI thread; returns `false` once shutdown has started. |

#### Host page and startup

See [BlazorWebView properties](#blazorwebview-properties) and [BlazorWebView methods](#blazorwebview-methods) for
host-page and startup members.

#### Browser and content

See [BlazorWebView properties](#blazorwebview-properties) and [BlazorWebView methods](#blazorwebview-methods) for browser,
content, focus, and disposal members.

#### BlazorWebView events

| Event | Description |
| --- | --- |
| `BlazorWebViewInitialized` | Provides the browser objects after creation and before the first navigation. |
| `BlazorWebViewInitializing` | Configures this view's browser before it exists. |
| `BrowserProcessFailed` | Reports a WebView2 browser-process failure. |
| `UnhandledException` | Reports failures that have no awaiting caller. |
| `UrlLoading` | Specifies where a navigation opens. |

Event argument types are documented in [Event arguments](#event-arguments).

For color values, see [WebViewColor](#webviewcolor).

### RootComponentsCollection

`RootComponentsCollection` is an `ObservableCollection<RootComponent>` and an `IJSComponentConfiguration`. Add components
before or after startup; changes are applied without reloading the page.

#### RootComponentsCollection properties

| Property | Description |
| --- | --- |
| `JSComponents` | Configuration for components that JavaScript creates and removes. |

#### RootComponentsCollection methods

| Method | Description |
| --- | --- |
| `Add<TComponent>(string selector, IDictionary<string, object?>? parameters = null)` | Adds a component where `TComponent : IComponent`, and returns the collection. A selector can have only one component; comparison ignores padding and case. Replacing the component at an index is allowed. |

The inherited `ObservableCollection<RootComponent>` methods manage insertion, removal, and replacement.

### RootComponent

`RootComponent` describes one Razor component mounted at a CSS selector.

#### RootComponent constructors

| Constructor | Description |
| --- | --- |
| `RootComponent(string selector, Type componentType, IDictionary<string, object?>? parameters = null)` | Creates a root-component entry. `componentType` must implement `IComponent`; `selector` cannot be null, empty, or whitespace. |

#### RootComponent properties

| Property | Description |
| --- | --- |
| `ComponentType` | The component type to mount. |
| `Parameters` | The component parameters, or `null`. |
| `Selector` | The CSS selector of the element into which the component renders. It is unique among root components. |

## Event arguments

### UrlLoadingEventArgs

Describes a navigation and lets a handler choose its destination.

#### UrlLoadingEventArgs constructors

| Constructor | Description |
| --- | --- |
| `UrlLoadingEventArgs(Uri url)` | Creates arguments for `url`; `url` cannot be `null`. |

#### UrlLoadingEventArgs properties

| Property | Description |
| --- | --- |
| `Url` | The URL being loaded. |
| `UrlLoadingStrategy` | Gets or sets `OpenInWebView`, `OpenExternally`, or `Hide`. |

#### UrlLoadingEventArgs methods

| Method | Description |
| --- | --- |
| `CreateWithDefaultLoadingStrategy(Uri url, Uri baseUri)` | Applies the default policy: relative URLs and HTTP(S) URLs on the same origin stay in the WebView; other URLs open externally. |

This event is raised for ordinary navigations and new-window requests such as `target="_blank"` and `window.open`. A
new-window request starts with `OpenExternally`; setting `OpenInWebView` prevents a second WebView from opening.

### BlazorWebViewInitializingEventArgs

Configures a view's browser before it exists.

#### BlazorWebViewInitializingEventArgs constructors

| Constructor | Description |
| --- | --- |
| `BlazorWebViewInitializingEventArgs()` | Creates arguments with a fresh `WebView2Settings` instance. |

#### BlazorWebViewInitializingEventArgs properties

| Property | Description |
| --- | --- |
| `BrowserExecutableFolder` | A fixed-version browser folder, or `null` for the system-installed runtime. |
| `CoreWebView2Environment` | An application-created environment, or `null`. When set, it takes precedence and the view does not dispose it. |
| `EnvironmentOptions` | Additional WebView2 environment options, or `null`. |
| `Settings` | Gets or sets the settings for this view. The library supplies a copy of the registered template; assigning `null` is not allowed. |
| `UserDataFolder` | The WebView2 profile folder. |

### BlazorWebViewInitializedEventArgs

Provides the browser objects after creation and before the first navigation.

#### BlazorWebViewInitializedEventArgs constructors

| Constructor | Description |
| --- | --- |
| `BlazorWebViewInitializedEventArgs(IComObject<ICoreWebView2Environment> environment, IComObject<ICoreWebView2Controller> controller, IComObject<ICoreWebView2> webView, IComObject<ICoreWebView2CompositionController>? compositionController = null)` | Creates arguments with the supplied browser objects. |

#### BlazorWebViewInitializedEventArgs properties

| Property | Description |
| --- | --- |
| `CompositionController` | The composition controller, or `null` for a non-composition host. |
| `Controller` | The browser controller. |
| `Environment` | The WebView2 environment in use. |
| `WebView` | The browser instance. |

Settings have already been applied. This event can still change settings on the live `CoreWebView2.Settings` that the
package does not expose.

### BlazorWebViewUnhandledExceptionEventArgs

Carries a failure that has no awaiting caller.

#### BlazorWebViewUnhandledExceptionEventArgs constructors

| Constructor | Description |
| --- | --- |
| `BlazorWebViewUnhandledExceptionEventArgs(Exception exception)` | Creates arguments for `exception`; `exception` cannot be `null`. |

#### BlazorWebViewUnhandledExceptionEventArgs properties

| Property | Description |
| --- | --- |
| `Exception` | The exception. |
| `Handled` | Set to `true` to keep the process running for this failure. |

Dropped work, a posted `async void` continuation, and a browser process exit can reach this event. Work dispatched by
application code faults its own task instead.

### BrowserProcessFailedEventArgs

Reports a WebView2 browser-process failure.

#### BrowserProcessFailedEventArgs constructors

| Constructor | Description |
| --- | --- |
| `BrowserProcessFailedEventArgs(COREWEBVIEW2_PROCESS_FAILED_KIND processFailedKind, int exitCode)` | Creates arguments for a process failure. |

#### BrowserProcessFailedEventArgs properties

| Property | Description |
| --- | --- |
| `ExitCode` | The process exit code, or `0` when the runtime did not report one. |
| `IsTerminal` | `true` when this view can never render again. |
| `ProcessFailedKind` | The WebView2 failure kind. |

#### BrowserProcessFailedEventArgs methods

| Method | Description |
| --- | --- |
| `ToString()` | Returns the failure kind and exit code. |

### Win32UnhandledExceptionEventArgs

Carries an exception from the window message queue.

#### Win32UnhandledExceptionEventArgs constructors

| Constructor | Description |
| --- | --- |
| `Win32UnhandledExceptionEventArgs(Exception exception)` | Creates arguments for `exception`; `exception` cannot be `null`. |

#### Win32UnhandledExceptionEventArgs properties

| Property | Description |
| --- | --- |
| `Exception` | The exception thrown by the callback. |
| `Handled` | Set to `true` to prevent promotion to an unhandled exception. |

### Win32MessageEventArgs

Reports a window message that was not claimed during routing.

#### Win32MessageEventArgs constructors

| Constructor | Description |
| --- | --- |
| `Win32MessageEventArgs(uint message, nint wParam, nint lParam)` | Creates arguments for a window message. |

#### Win32MessageEventArgs properties

| Property | Description |
| --- | --- |
| `Handled` | Set to `true` to return `Result` instead of calling `DefWindowProcW`. |
| `LParam` | The `lParam` message parameter as Windows delivered it. |
| `Message` | The window message identifier. |
| `Result` | The answer returned when `Handled` is `true`; zero by default. |
| `WParam` | The `wParam` message parameter as Windows delivered it. |

#### Win32MessageEventArgs methods

| Method | Description |
| --- | --- |
| `ToString()` | Returns the message, handled state, and result for diagnostics. |

### WindowActivatedEventArgs

#### WindowActivatedEventArgs constructors

| Constructor | Description |
| --- | --- |
| `WindowActivatedEventArgs(bool isActive)` | Creates arguments for an activation change. |

#### WindowActivatedEventArgs properties

| Property | Description |
| --- | --- |
| `IsActive` | `true` while the window receives keyboard input. |

#### WindowActivatedEventArgs methods

| Method | Description |
| --- | --- |
| `ToString()` | Returns `active` or `inactive`. |

### WindowSizeChangedEventArgs

#### WindowSizeChangedEventArgs constructors

| Constructor | Description |
| --- | --- |
| `WindowSizeChangedEventArgs(bool isMinimized, bool isMaximized, int clientWidth, int clientHeight)` | Creates arguments for a client-size change. |

#### WindowSizeChangedEventArgs properties

| Property | Description |
| --- | --- |
| `ClientHeight` | The new client height in physical pixels. |
| `ClientWidth` | The new client width in physical pixels. |
| `IsMaximized` | Whether the window is maximized. |
| `IsMinimized` | Whether the window is minimized. |

#### WindowSizeChangedEventArgs methods

| Method | Description |
| --- | --- |
| `ToString()` | Returns the size and window state for diagnostics. |

### WindowStateChangedEventArgs

#### WindowStateChangedEventArgs constructors

| Constructor | Description |
| --- | --- |
| `WindowStateChangedEventArgs(bool isMaximized, bool isMinimized)` | Creates arguments for a minimize, maximize, or restore change. |

#### WindowStateChangedEventArgs properties

| Property | Description |
| --- | --- |
| `IsMaximized` | Whether the window is maximized; read from Windows. |
| `IsMinimized` | Whether the window is minimized; read from Windows. |

#### WindowStateChangedEventArgs methods

| Method | Description |
| --- | --- |
| `ToString()` | Returns `maximized`, `minimized`, or `normal`. |

### WindowDpiChangedEventArgs

#### WindowDpiChangedEventArgs constructors

| Constructor | Description |
| --- | --- |
| `WindowDpiChangedEventArgs(uint dpi, RECT suggestedBounds)` | Creates arguments for a DPI change. |

#### WindowDpiChangedEventArgs properties

| Property | Description |
| --- | --- |
| `Dpi` | The new DPI; 96 at 100% scale. |
| `SuggestedBounds` | The window bounds in screen coordinates, scaled for `Dpi`. The library applies these bounds before raising the event. |

#### WindowDpiChangedEventArgs methods

| Method | Description |
| --- | --- |
| `ToString()` | Returns the DPI and bounds size for diagnostics. |

### Navigation policy

The default navigation policy allows only HTTP(S) URLs on the application's origin, plus relative URLs. An origin consists of
the **scheme, host, and port** together. Other schemes — `file:`, `data:`, and registered protocol handlers — are blocked
because rendering them in the WebView would give foreign content the application's privileges. Set `UrlLoadingStrategy` to
`OpenInWebView` in the handler to allow a URL explicitly.

### External launches

External launches (the `OpenExternally` outcome) use only the schemes listed in
`WebView2Settings.ExternalLaunchSchemes` (default `http`, `https`, and `mailto`). Anything else is not launched, and a warning
is logged.

## Browser settings

### WebView2Settings

`WebView2Settings` holds the application-wide settings template and each view's own copy. Its public properties are grouped
in the tables below.

#### Configuration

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

#### WebView2Settings properties

##### Browser behavior

| Property | Default | Reason |
| --- | --- | --- |
| `AreBrowserAcceleratorKeysEnabled` | `false` | Browser shortcuts such as Ctrl+R, F5, Ctrl+F, and Ctrl+P are disabled. Text-editing shortcuts such as Ctrl+C/V/X/A/Z remain available. |
| `AreDefaultContextMenusEnabled` | `false` | The desktop application provides its own right-click menu. |
| `AreDefaultScriptDialogsEnabled` | `true` | Keeps `alert`, `confirm`, and `prompt` available so a script or library can report a problem. An application that draws its own dialogs sets this to `false`. |
| `AreDevToolsEnabled` | `false` | DevTools are disabled in shipped applications. `AddBlazorWebViewDeveloperTools()` enables them for Debug, together with the required accelerator keys. |
| `IsBuiltInErrorPageEnabled` | `true` | A failed navigation shows its reason instead of leaving a blank window. |
| `IsGeneralAutofillEnabled` | `false` | Browser autofill is disabled for application forms. |
| `IsPasswordAutosaveEnabled` | `false` | Passwords remain in the application's chosen store, and the browser does not prompt to save them. |
| `IsPinchZoomEnabled` | `false` | Prevents unintended pinch gestures from changing the page layout. |
| `IsStatusBarEnabled` | `false` | The URL preview strip is browser UI, not part of an application window. |
| `IsSwipeNavigationEnabled` | `false` | There is no browser navigation history for swipe gestures; page content can provide its own gestures. |
| `IsZoomControlEnabled` | `false` | Keyboard zoom (Ctrl with `+`, `-`, or `0`) is disabled; `ZoomFactor` still sets the rendered zoom. |
| `ZoomFactor` | `1.0` | Sets the initial zoom; user zoom controls are configured separately. |

##### Security and external content

| Property | Default | Reason |
| --- | --- | --- |
| `AllowDownloads` | `false` | Whether a page-started download proceeds; otherwise it is blocked and logged. Files are not saved to disk without permission. |
| `AllowedFrameOrigins` | Empty | HTTP(S) origins whose frames may load inside the page. The application's own origin and frames with no origin (`about:blank`, `data:`, or a relative path) pass; every other origin is blocked and logged. Add an entry only for content that must be embedded. |
| `AllowPermissions` | `false` | Whether requests for camera, microphone, location, clipboard, or notifications are granted. There is no browser prompt in an application window, so a grant happens silently; the default denies. Requests and grants are logged. |
| `AreHostObjectsAllowed` | `false` | Host objects are a bridge into application code, so they stay off until one is registered and the switch is opened. A switch that the installed runtime does not support is skipped instead of raising an error, so an application on an older runtime keeps that runtime's behavior. |
| `ExternalLaunchesPerMinute` | `10` (`0` = unlimited) | Rate limit for handing an address to the operating system, counted per scheme and per view. Excess launches are dropped and logged so a page cannot keep opening them. |
| `ExternalLaunchSchemes` | `http`, `https`, `mailto` | The only schemes passed to the operating system for an external navigation or new-window request. Others, such as `file:`, `search-ms:`, and registered protocol handlers, are not launched and a warning is logged. |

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

`Handled = true` keeps the process running for that failure alone; the policy determines every unclaimed failure. Process
exit never runs on the reporting thread: `AppDomain.ProcessExit` handlers run synchronously on whichever thread calls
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
