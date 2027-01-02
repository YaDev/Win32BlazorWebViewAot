# Changelog

This file records changes by release. For current setup instructions, see [START.md](START.md); for member details, see
[API.md](API.md). Breaking changes and security notes are called out explicitly.

## Releases

- [v1.2.2](#v122)
- [v1.2.1](#v121)
- [v1.2.0](#v120)
- [v1.1.1](#v111)
- [v1.1.0](#v110)
- [v1.0.0](#v100)

## v1.2.2

### Security

- Updated the Microsoft .NET 10 package versions to 10.0.16 to address GHSA-rqwp-67g9-2w53 (CVE-2026-136568), a
  high-severity denial-of-service vulnerability in ASP.NET Core validation. This includes
  `Microsoft.AspNetCore.Components.WebView`, `Microsoft.AspNetCore.Components.Web`,
  `Microsoft.Extensions.FileProviders.Embedded`, `Microsoft.Extensions.FileProviders.Physical`, and the logging packages
  used by the samples and tests.


## v1.2.1

### Added

- `HideUntilReady` lets a window stay off screen until its page is ready. It skips the show step of `Run()`, so an empty
  window never reaches the screen. The window appears when loading finishes or after `ReadyTimeoutMs` (default 5000 ms).
  Showing it manually ends the wait. See [API.md](API.md#windows).
- `BackgroundColor`, typed as the new `WebViewColor`, sets the window and browser to the page's own color. If it is unset,
  the view follows the Windows light or dark app mode. See [API.md](API.md#the-view).
- `samples/Win32BlazorWebViewAot.BlazorSplash` provides a splash-screen sample. It shows a caption-less logo window and
  then swaps it for the main window when that page is ready.
- Style notes for a plain `Win32Window` painted with GDI: use `WS_POPUP`, `WS_EX_TOOLWINDOW`, and a layered color key.
  See [API.md](API.md#windows).

### Fixed

- A window no longer opens as an empty white rectangle. The browser stays out of the composition tree until its first
  frame, so the startup gap shows the window's background color. This gap was about 0.4 seconds on a sample window,
  measured frame by frame. Set `HideUntilFirstPaint = false` to restore the earlier behavior. See
  [API.md](API.md#the-view).

## v1.2.0

### Breaking changes

- Frames, permissions, and downloads are blocked by default. Frames from another origin, requests for camera, microphone,
  location, clipboard, or notifications, and page-started downloads are refused and logged (`FrameRefused`,
  `PermissionDenied`, and `DownloadCancelled`). Allow them with `WebView2Settings.AllowedFrameOrigins`,
  `AllowPermissions = true`, and `AllowDownloads = true`. See [API.md](API.md#browser-settings).
- Root components are checked when they are mounted. Two components at one selector now throw `ArgumentException` instead
  of mounting twice, which made `RemoveRootComponentAsync(selector)` ambiguous. Selectors compare trimmed and
  case-insensitively. Replacing the component at an index remains allowed, and a type that does not implement `IComponent`
  throws at mount time.

### Added

- Window events: `Closing` can cancel a close, and `Closed` follows the teardown that occurs. `Activated`, `Resized`,
  `StateChanged`, and `DpiChanged` report focus, size, minimize/maximize, and scale changes. `SessionEnding` (hook
  `OnSessionEnding`) covers logoff and shutdown. See [API.md](API.md#windows).
- A hook for messages the library does not expose: override `TryHandleMessage(message, wParam, lParam, out result)` to
  answer a message, or subscribe to `MessageReceived` to watch them. This covers `WM_HOTKEY`, `WM_COPYDATA`, tray-icon
  callbacks, and theme changes. Unclaimed messages go to `DefWindowProcW`. See
  [API.md](API.md#overriding-a-window).
- Geometry in DIPs: `MinWidthDip`, `MinHeightDip`, `MaxWidthDip`, `MaxHeightDip`, `SizeDip`, `LocationDip`,
  `ResizeDip(width, height)`, and the shared rounding rule `RoundDipToPixels(dip, dpi)`. The constructor's `RECT`, `Width`,
  `Height`, and `WindowRect` still use screen pixels. See [API.md](API.md#sizing).
- A caption drag that can be queued: `TryPostBeginDrag()` and `BeginDragAsync(CancellationToken)` start the native move
  loop on a later message-pump turn. A drag requested from a WebView2 event handler or an `[JSInvokable]` method no longer
  blocks browser events. Double-click still maximizes or restores.
- Browser settings without registration order: `AddWin32BlazorWebViewAot(Action<WebView2Settings>)` and
  `IWin32BlazorWebViewAotBuilder.ConfigureWebView2Settings(...)` configure the application-wide template after the call.
  A registered `WebView2Settings` instance no longer has to be added first. See [API.md](API.md#browser-settings).
- Host objects are opt-in through `WebView2Settings.AreHostObjectsAllowed` (default `false`), replacing an unconditional
  off.
- External launches are rate limited by `ExternalLaunchesPerMinute` (default 10; `0` means unlimited). The limit applies
  per scheme and view; excess launches are dropped and logged.
- One unhandled-failure policy: `Win32UnhandledExceptionBehavior` (`FailFast`, `ExitProcess`, or `Ignore`) with
  `Win32MessageQueue.UnhandledExceptionPolicy`, honored in both build shapes. See
  [API.md](API.md#unhandled-failures).

### Changed

- An unclaimed failure ends the process the same way in every build shape. The default `ExitProcess` policy writes the
  exception to standard error and exits with code `0x80131623`. The exit runs on its own thread, so a `ProcessExit`
  handler that marshals to the UI thread cannot deadlock. See [API.md](API.md#unhandled-failures).
- Interactive size limits survive a display-scale change. Previously, limits were stored as DIPs at the scale in force
  when written: `MinWidth = 800` on a 200% display read back as `400` after moving to 100%. A limit now reads back as it
  was written. Remove any code that doubled values, or use the `*Dip` properties.
- One shutdown-race suppression requires framework wording. Of the two races excused during teardown, one is recognized
  only by a sentence from ASP.NET Core. The first suppression logs a Warning naming that sentence; later occurrences stay
  at Debug. Without this check, an upstream rewording could stop excusing real shutdown races silently.

### Fixed

- A nested host page and its assets now resolve correctly. `wwwroot/admin/index.html` resolves to itself instead of a
  root-level `index.html`, and its relative assets resolve against the site root rather than one folder too high. This
  works in development and with embedded content. The v1.1.1 package did not contain this fix. See
  [API.md](API.md#the-view).
- System menu items match the window state. A maximized window can be minimized again, and Move and Size are disabled
  while maximized, as with a native caption.
- `OnConstructed` runs once per window, not on every arrival of the message behind it.
- A drag-and-drop registration failure no longer prevents the page from starting. The failure is logged and `AllowDrop`
  stays `false`; assigning `AllowDrop` manually still reports failure as an exception.
- A view abandoned by a failed constructor leaves nothing behind. The message-queue subscription is removed, and any
  installed `SynchronizationContext` is restored before the exception propagates.
- Large ranged responses stream in bounded chunks instead of buffering the whole requested slice. Seeking `<video>` or
  `<audio>` over a large asset no longer allocates the whole asset on the large object heap.
- A deferred answer keeps its request arguments alive. The library owns and releases the COM reference from the browser's
  callback. Previously, the finalizer dropped that extra reference, which could leave a response set after collection.
- Assigning `null` to `BlazorWebViewInitializingEventArgs.Settings` throws `ArgumentNullException` at the assignment
  instead of surfacing as a `NullReferenceException` deeper inside startup.

### Security

- Private window messages now use registered IDs, and a dispose request names its window. Both previously used fixed
  slots (`WM_APP + 1` and `WM_APP + 2`), so any process posting to those numbers could run another application's
  construction or teardown path. They now come from `RegisterWindowMessageW`, and a posted disposal carries a per-window
  token required on arrival.
- Frames, permissions, and downloads are blocked by default, and external launches are throttled. See the breaking
  changes above.

## v1.1.1

### Added

- Publishing embedded content now produces two build warnings: one when embedding is enabled but no resource carries the
  `wwwroot/` prefix, and one when site content is left outside the executable. Both situations otherwise produce a blank
  window. These are warnings only, so custom embedding can continue to build.

### Changed

- Logging uses source-generated entries with fixed event IDs. A failure is logged after subscribers run: Debug when one
  marks it handled, and Error only when none does.
- The repository builds with any .NET 10 SDK band. A `.gitattributes` file keeps test fixture bytes independent of
  line-ending settings.

### Fixed

- Failures and shutdown:
  - An exception with no subscriber ends the process. The re-throw was previously made inside a task, which left the
    application running on a blank page. Under Native AOT, an escaped exception was reported without ending the process,
    so the failure is now written to standard error before the exit.
  - Work still queued when a window closes faults with `Win32DispatcherException` instead of never returning.
  - A failed `PostMessageW` call is delivered to `UnhandledException`. Its await continuation previously vanished with no
    log and no exception.
  - A failure reported during shutdown no longer turns a normal exit into a crash; subscribers still receive it.
- Input while work is busy:
  - Mouse wheel and extra-button messages are dispatched between queued items. The range previously stopped at `0x0209`,
    one below `WM_MOUSELAST`.
  - Timer, command, menu, and color messages are left out of that pass, where a move or menu loop stalled every posted
    callback.
  - Keys taken between queued items keep tab traversal, browser accelerators, and IME composition. They now go through
    the pump's accelerator step, which runs only for keyboard messages.
  - A batch of queued work costs one wake-up message instead of one per item.
- View startup:
  - Root component changes are applied one after another. A failure on one component no longer stops the rest, and a mount
    is recorded only after the renderer accepts it.
  - Cancellation is honored during controller creation and while waiting for a shared environment. Stopping that wait
    leaves the creation intact for other views.
- Served content:
  - Files above 1 MB are copied off the UI thread, so input keeps flowing while a large asset loads.
  - `Range` requests return `206` with `Content-Range`, and one past the end returns `416`; `<video>` and `<audio>` can
    seek.
- Window layer:
  - A window class name registered by another module is rejected. It was previously accepted, and the window bound to that
    module's procedure.
  - Icons are installed before the previous handles are released, avoiding references to freed handles and leaks per
    assignment. They are re-applied after a DPI change.
  - `MinWidth`, `MinHeight`, `MaxWidth`, and `MaxHeight` rescale on a DPI change; setters and getters still use screen
    pixels.
  - A failed per-monitor DPI awareness call is reported as a failure.
  - Setting `Title` or `Icon`, or calling `Show()` or `Hide()`, from another thread now throws
    `InvalidOperationException` instead of running unchecked.

### Security

- An address is judged by scheme, host, and port. Hosts alone previously counted `http://0.0.0.1:8080/` as application
  content for an app served from `https://0.0.0.1/`.
- An external launch uses the escaped absolute address instead of the decoded form passed to the shell.

## v1.1.0

### Added

- Window size and limits are settable: `Width`, `Height`, `MinWidth`, `MinHeight`, `MaxWidth`, `MaxHeight`,
  `SetMinimumSize`, `SetMaximumSize`, `Resize`, `Move`, `Center`, and a writable `WindowRect` on `Win32Window`, all in
  screen pixels. See [API.md](API.md#sizing).
- Startup is a single call. A window is visible and its page is running after one `Run()` call, with no separate display or
  start call and no task to await.
- A thread can run a second message loop. After one window closes, the synchronization context installed for a second
  window on the same thread is no longer bound to the finished message loop. That condition previously left its page blank
  with no exception and no event.
- Window icons: the `Icon` property sets the title bar, taskbar, and Alt+Tab icon together, using the size for the
  display's scale. If `Icon` is unset, the application icon applies.
- Six more `WebView2Settings` properties: password saving, autofill, swipe navigation, keyboard zoom, pinch zoom, and the
  JavaScript `alert`, `confirm`, and `prompt` dialogs. The first five are off by default.
- Per-window browser settings: each window has its own `WebView2Settings` instance, so two windows can be configured
  differently through `BlazorWebViewInitializing`.
- New documentation: [API.md](API.md) covers every public type.

### Changed

- `StartAsync` is now `StartWebViewAsync`. It starts the web view inside the window; the old name could be read as starting
  the window itself.
- Embedded site files are addressed by their real path. Resource names are the site path (`wwwroot/css/app.css`) rather
  than a dotted name (`wwwroot.css.app.css`). Lookup is case-insensitive: `/index.html`, `./index.html`, and `css\app.css`
  all resolve. A resource embedded without an explicit logical name is no longer served; rebuilding regenerates it under
  its site path.
- The package's build logic now applies in the consuming project:
  - Its targets also run for projects that reference this package transitively.
  - Defaults no longer overwrite properties set by the application.
  - Content embedding runs only on publish, not on a plain Release build.
  - A published executable includes one `WebView2Loader.dll`, matching the architecture of its `RuntimeIdentifier` — about
    330 KB smaller than before.
- Only the application's own origin is intercepted. Requests for another address are passed to the browser directly
  instead of being routed through this library's resource handler.
- Closing one window no longer ends the application while other windows are open. The message loop ends when the last
  window on that thread is destroyed. Setting `QuitOnDestroy = false` stops a splash or helper window from keeping that
  loop running.
- `Dispose()` is safe from any thread and never throws. When called on another thread, it posts the request to the thread
  that owns the window, so the window closes when that thread next pumps messages.
- Process DPI awareness is enabled by default, with an opt-out. The first window sets per-monitor DPI awareness for the
  whole process. Setting `Win32Window.ManagesProcessDpiAwareness = false` before any window exists leaves the setting to
  the application manifest or startup code.
- A failure no longer ends the process by itself. An exception in a message handler, a posted callback, or shutdown is
  delivered to `UnhandledException` and logged; an exception with no subscriber still ends the process.
- Fewer public types: composition plumbing is internal, so the public surface contains only types that application code
  calls.

### Fixed

- Value-type results from .NET now reach JavaScript under Native AOT. The call arrived and the value was computed, but no
  response was sent back, so the pending JavaScript call never resolved and nothing was logged.
- Mouse, touch, and keyboard:
  - Mouse capture is released when a press ends; a capture left open blocked window resizing.
  - The resize cursor no longer remains set over the title bar.
  - Edge-drag resize and caption-drag move are handled on framed and borderless windows alike.
  - Double-clicking a page-drawn title bar maximizes or restores, as with a native title bar.
  - Touch and pen input is handled on Windows versions without pointer support.
  - Keyboard shortcuts are delivered to the browser of the focused window.
- Window behavior:
  - A hidden view stays hidden through resize and minimize.
  - A change to rounded corners takes effect at any time.
  - A keyboard-invoked context menu opens at the cursor instead of the top-left corner of the screen.
  - Creating a second window on a thread no longer diverts the first window's messages.
- The work queue:
  - Mouse and keyboard messages already in the thread queue are dispatched between work items, so continuous
    self-reposting cannot keep input messages unserved.
  - A post to a closed queue fails immediately instead of running after shutdown.
  - A thread ID is no longer reused by two UI threads at once, which could hang or crash the application.
  - An exception inside queued work is delivered to `UnhandledException` instead of ending the process.
- Browser lifecycle:
  - An owned WebView2 environment is released when its last window closes; a shared environment is left intact.
  - The result of a failed `StartWebViewAsync` call is not cached, so a second call starts again.
  - One early failure no longer blocks startup for every later window on the same environment.
  - A browser process failure now raises `BrowserProcessFailed`. With no subscriber attached, a terminal failure is
    delivered to `UnhandledException` instead of leaving the page blank.
- Served content: served bytes are copied into memory, so the file or resource handle is released as soon as the copy
  completes. The browser wraps the bytes in an `IStream`, and releasing that stream is not guaranteed; previously, the
  handle stayed open until the window closed.
- Razor components: `RootComponents.Clear()` now unmounts the mounted components. The collection-changed event it raises
  has two `null` item lists, so no component is identified in the event arguments, and the previous handler therefore
  unmounted nothing.
- Build: a project that sets `ApplicationIcon` no longer fails compilation with `CS1508`. Previously, the package added a
  second `EmbeddedResource` under the same logical name. When that name was already present, no item was added, so the
  project's item was used — the same precedence as every other default in these targets.
- Drag and drop: replacing a drop target leaves the replacement registered, and a target now reports only the drop effects
  it supports.

### Security

- A new-window request is opened externally only for `http` and `https`; any other scheme is cancelled rather than passed
  to the shell.
- Schemes other than HTTP(S) are no longer treated as application content.
- The origin check now runs before JavaScript interop bookkeeping, so a page from another origin cannot forge or clear
  interop state.

## v1.0.0

### Added

- Initial stable release of the package.
- Core functionality and baseline documentation.
