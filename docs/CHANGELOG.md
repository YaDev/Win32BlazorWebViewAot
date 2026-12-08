# Changelog

## Unreleased

### Fixed
- **A window no longer opens as an empty white rectangle.** A page takes a moment before it draws anything, and that gap
showed the browser's own white background — about 0.4 seconds of it on a sample window, measured frame by frame. The
browser is now held out of the composition tree until its first frame arrives, so the gap shows the window's background
color instead. This changes what a window looks like at start-up; `window.View.HideUntilFirstPaint = false` restores the
earlier behavior. A page that never paints is released by `FirstPaintTimeoutMs` (default 3000 ms), so nothing stays
covered for as long as the window is open. See [API.md](API.md#the-view).

### Added
- **A window can stay off screen until its page is ready.** `HideUntilReady` on `BlazorWebViewWindow` and
`BorderlessBlazorWebViewWindow` skips the show step of `Run()`, so an empty window never reaches the screen. The window
appears when the page reports its load finished — a load that ends with an error reveals it too — or after
`ReadyTimeoutMs` (default 5000 ms), whichever comes first; `0` or less removes that limit. A start that fails before a
browser exists also reveals the window, so an error state is visible rather than absent. Showing or hiding the window by
hand ends the wait, and visibility then follows the application. See [API.md](API.md#windows).
- **A color for the start-up gap.** `BlazorWebView.BackgroundColor`, and the same property on `BlazorWebViewWindow` and
`BorderlessBlazorWebViewWindow`, typed as the new `WebViewColor` (`R`, `G`, `B`, `A`). Naming the page's own color means
start-up never shows a color the application does not use. Left unset, it follows Windows' light or dark app mode — white,
or RGB(32, 32, 32). The color also goes to the browser, so it shows wherever a page paints nothing.
See [API.md](API.md#the-view).
- **A splash screen sample.** `samples/Win32BlazorWebViewAot.BlazorSplash` starts with a small caption-less window
that paints its own logo, then swaps it for the main window at the moment that window's page is ready —
`HideUntilReady`, plus an override of `OnVisibilityChanged` to close the splash.
- **Style notes for a window that paints its own content.** A plain `Win32Window` drawn with GDI needs `WS_POPUP`,
`WS_EX_TOOLWINDOW` and a layered color key, or Windows paints a close button over it and blends its colors into whatever
sits behind. See [API.md](API.md#windows).

## v1.2.0

### Breaking changes
- **Frames, permissions and downloads are closed unless opened.** Frames from another origin, requests for camera,
microphone, location, clipboard or notifications, and page-started downloads are refused and logged (`FrameRefused`,
`PermissionDenied`, `DownloadCancelled`). Open them with `WebView2Settings.AllowedFrameOrigins`, `AllowPermissions = true`
and `AllowDownloads = true`. See [API.md](API.md#browser-settings).
- **Root components are checked when they are mounted.** Two components at one selector now throw `ArgumentException`
instead of mounting twice, which made `RemoveRootComponentAsync(selector)` ambiguous; selectors compare trimmed and
case-insensitively. Replacing the component already mounted at an index stays allowed, and a type that does not implement
`IComponent` throws here too.

### Added
- **Window events.** `Closing` can cancel a close and `Closed` follows the teardown that does happen; `Activated`,
`Resized`, `StateChanged` and `DpiChanged` report focus, size, minimize/maximize and scale changes, and `SessionEnding`
(hook `OnSessionEnding`) covers logoff and shutdown. See [API.md](API.md#windows).
- **A hook for messages the library does not expose.** Override `TryHandleMessage(message, wParam, lParam, out result)` to
answer a message, or subscribe to `MessageReceived` to watch them — `WM_HOTKEY`, `WM_COPYDATA`, tray-icon callbacks, theme
changes. Anything unclaimed goes to `DefWindowProcW`. See [API.md](API.md#overriding-a-window).
- **Geometry in DIPs.** `MinWidthDip`, `MinHeightDip`, `MaxWidthDip`, `MaxHeightDip`, `SizeDip`, `LocationDip`,
`ResizeDip(width, height)` and the shared rounding rule `RoundDipToPixels(dip, dpi)`. Screen pixels still back the
constructor's `RECT`, `Width`, `Height` and `WindowRect`. See [API.md](API.md#sizing).
- **A caption drag that can be queued.** `TryPostBeginDrag()` and `BeginDragAsync(CancellationToken)` start the native move
loop on a later turn of the message pump, so a drag asked for from a WebView2 event handler or an `[JSInvokable]` method no
longer blocks browser events. Double-click still maximizes or restores.
- **Browser settings without registration order.** `AddWin32BlazorWebViewAot(Action<WebView2Settings>)` and
`IWin32BlazorWebViewAotBuilder.ConfigureWebView2Settings(...)` configure the application-wide template after the call, so a
registered `WebView2Settings` instance no longer has to be added first. See [API.md](API.md#browser-settings).
- **Host objects are opt-in.** `WebView2Settings.AreHostObjectsAllowed` (default `false`) replaces an unconditional off.
- **External launches are rate limited.** `ExternalLaunchesPerMinute` (default 10, `0` for unlimited) caps handing addresses
to the operating system per scheme and view; a launch over the limit is dropped and logged.
- **One unhandled-failure policy.** `Win32UnhandledExceptionBehavior` (`FailFast`, `ExitProcess`, `Ignore`) with
`Win32MessageQueue.UnhandledExceptionPolicy`, honored in both build shapes. See [API.md](API.md#unhandled-failures).

### Changed
- **An unclaimed failure ends the process the same way everywhere.** The default `ExitProcess` policy writes the exception
to standard error, then exits with code `0x80131623` in both build shapes; the exit runs on its own thread so a
`ProcessExit` handler that marshals to the UI thread cannot deadlock. See [API.md](API.md#unhandled-failures).
- **Interactive size limits survive a display-scale change.** They were stored as DIPs at the scale in force when written,
so `MinWidth = 800` on a 200 % display read back as `400` after a move to 100 %. A limit now reads back as it was written;
code that doubled values can drop the doubling or use the `*Dip` properties.
- **A shutdown-race excuse that reads framework wording says so.** One of the two races excused during teardown is
recognized only by a sentence from ASP.NET Core, so the first suppression that way raises one Warning naming the sentence
and later ones stay at Debug; without it an upstream rewording would stop excusing real shutdown races silently.

### Fixed
- **A nested host page and its assets.** `wwwroot/admin/index.html` resolves to itself instead of a root-level `index.html`,
and its relative assets resolve against the site root rather than one folder too high — in development and with embedded
content. (The v1.1.1 package did not contain this fix.) See [API.md](API.md#the-view).
- **System menu items match the window state.** A maximized window can be minimized again, and Move and Size are disabled
while maximized, as with a native caption.
- **`OnConstructed` runs once per window**, not on every arrival of the message behind it.
- **A drag-and-drop registration that fails no longer prevents the page from starting.** The failure is logged and
`AllowDrop` stays `false`; assigning `AllowDrop` by hand still reports a failure as an exception.
- **A view abandoned by a failed constructor leaves nothing behind** — the message-queue subscription is removed and any
installed `SynchronizationContext` restored before the exception propagates.
- **Large ranged responses stream in bounded chunks** instead of buffering the whole requested slice, so seeking `<video>`
or `<audio>` over a large asset no longer allocates it on the large object heap.
- **A deferred answer keeps its request arguments alive.** The COM reference from the browser's callback is owned and
released by this library; before, the finalizer dropped that extra reference, which could leave a response set after
collection.
- **Assigning `null` to `BlazorWebViewInitializingEventArgs.Settings` throws `ArgumentNullException`** at the assignment
instead of surfacing as a `NullReferenceException` deeper inside startup.

### Security
- **Private window messages are registered ids, and a dispose request names its window.** Both used fixed slots
(`WM_APP + 1`, `WM_APP + 2`), so any process posting to those numbers could run another application's construction or
teardown path; they now come from `RegisterWindowMessageW`, and a posted disposal carries a per-window token required on
arrival.
- **Frames, permissions and downloads default closed**, and external launches are throttled — see Breaking changes above.

## v1.1.1

### Added
- **Two build warnings around embedded content**: publishing with embedding enabled but no resource carrying the `wwwroot/` prefix, and publishing with site content left outside the executable — both otherwise show as a blank window. Warnings only, so custom embedding keeps building.

### Changed
- **Logging uses source-generated entries with fixed event ids.** A failure is logged after subscribers run: Debug when one marks it handled, Error only when none does.
- **The repository builds on any .NET 10 SDK band**, and a `.gitattributes` file keeps test fixture bytes independent of line-ending settings.

### Fixed
- **Failures and shutdown:**
  - An exception with no subscriber ends the process; the re-throw was made inside a task, which left the application running on a blank page. Under Native AOT an escaped exception was reported without ending the process, so there the failure is written to standard error before the exit.
  - Work still queued when a window closes faults with `Win32DispatcherException` instead of never returning.
  - A post that `PostMessageW` fails is delivered to `UnhandledException`; its await continuation previously vanished with no log and no exception.
  - A failure reported during shutdown no longer turns a normal exit into a crash; subscribers still receive it.
- **Input while work is busy:**
  - Mouse wheel and extra-button messages are dispatched between queued items; the range stopped at `0x0209`, one below `WM_MOUSELAST`.
  - Timer, command, menu and color messages are left out of that pass, where a move or menu loop stalled every posted callback.
  - Keys taken between queued items keep tab traversal, browser accelerators and IME composition — they now go through the pump's accelerator step, which runs only for keyboard messages.
  - A batch of queued work costs one wake-up message instead of one per item.
- **View startup:**
  - Root component changes are applied one after another; a failure on one component no longer stops the rest, and a mount is recorded only once the renderer accepts it.
  - Cancellation is honored during controller creation and while waiting for a shared environment — stopping that wait leaves the creation intact for other views.
- **Served content:**
  - Files above 1 MB are copied off the UI thread, so input keeps flowing while a large asset loads.
  - `Range` requests return `206` with `Content-Range`, and one past the end returns `416`; `<video>` and `<audio>` can seek.
  - A nested host page resolves to itself instead of matching a root-level `index.html`.
    *(shipped in v1.2.0 — the v1.1.1 package did not contain this fix)*
- **Window layer:**
  - A window class name registered by another module is rejected; it was accepted before, and the window bound to that module's procedure.
  - Icons are installed before the previous handles are released — no reference to freed handles, no leak per assignment — and re-applied after a DPI change.
  - `MinWidth`, `MinHeight`, `MaxWidth` and `MaxHeight` rescale on a DPI change; setters and getters still take screen pixels.
  - A failed per-monitor DPI awareness call is reported as a failure.
  - Setting `Title` or `Icon`, or calling `Show()`/`Hide()`, from another thread now throws `InvalidOperationException` instead of running unchecked.

### Security
- An address is judged by scheme, host and port; hosts alone previously counted `http://0.0.0.1:8080/` as application content for an app served from `https://0.0.0.1/`.
- An external launch uses the escaped absolute address instead of the decoded form passed to the shell.

## v1.1.0

### Added
- **Window size and limits are settable.** `Width`, `Height`, `MinWidth`, `MinHeight`, `MaxWidth`, `MaxHeight`, `SetMinimumSize`, `SetMaximumSize`, `Resize`, `Move`, `Center` and a writable `WindowRect` on `Win32Window`, all in screen pixels; see [API.md](API.md#sizing).
- **Startup is a single call.** A window is visible and its page running after a single `Run()` — no separate display or start call, and no task to await.
- **A thread can run a second message loop.** After one window closes, the synchronization context installed for a second window on the same thread is no longer bound to the finished message loop — the condition that left its page blank with no exception and no event.
- **Window icons.** The `Icon` property sets the title bar, taskbar and Alt+Tab icon together, using the size for the display's scale. With `Icon` unset, the application icon applies.
- **Six more `WebView2Settings` properties**: password saving, autofill, swipe navigation, keyboard zoom, pinch zoom, and the JavaScript `alert`, `confirm` and `prompt` dialogs. The first five are off by default.
- **Per-window browser settings.** Each window has its own `WebView2Settings` instance, so two windows can be configured differently through the `BlazorWebViewInitializing` event.
- **New documentation:** [API.md](API.md) for every public type.

### Changed
- **`StartAsync` is now `StartWebViewAsync`.** It starts the web view inside the window; the old name could be read as starting the window itself.
- **Embedded site files are addressed by their real path.** Resource names are the site path (`wwwroot/css/app.css`) rather than a dotted name (`wwwroot.css.app.css`). Lookup is case-insensitive: `/index.html`, `./index.html` and `css\app.css` all resolve. A resource embedded without an explicit logical name is no longer served; rebuilding regenerates it under its site path.
- **The package's build logic now applies in the consuming project.**
  - Its targets also run for projects that reference this package transitively.
  - Defaults no longer overwrite properties set by the application.
  - Content embedding runs only on publish, not on a plain Release build.
  - A published executable includes one `WebView2Loader.dll`, matching the architecture of its `RuntimeIdentifier` — about 330 KB smaller than before.
- **Only the application's own origin is intercepted.** Requests for another address are passed to the browser directly instead of routed through this library's resource handler.
- **Closing one window no longer ends the application** while other windows are open; the message loop now ends when the last window on that thread is destroyed. Setting `QuitOnDestroy = false` stops a splash or helper window from keeping that loop running.
- **`Dispose()` is safe from any thread and never throws.** Called on another thread, it posts the request to the thread that owns the window, so the window closes when that thread next pumps messages.
- **Process DPI awareness is enabled by default, with an opt-out.** The first window sets per-monitor DPI awareness for the whole process. Setting `Win32Window.ManagesProcessDpiAwareness = false` before any window exists leaves the setting to the application manifest or startup code.
- **A failure no longer ends the process.** An exception in a message handler, a posted callback or shutdown is delivered to `UnhandledException` and logged; an exception with no subscriber still ends the process.
- **Fewer public types.** Composition plumbing is internal now, so the public surface contains only types that application code calls.

### Fixed
- **Value-type results from .NET now reach JavaScript under Native AOT.** The call arrived and the value was computed, but no response was sent back, so the pending JavaScript call never resolved and nothing was logged.
- **Mouse, touch and keyboard:**
  - Mouse capture is released when a press ends; a capture left open blocked window resizing.
  - The resize cursor no longer remains set over the title bar.
  - Edge-drag resize and caption-drag move are handled on framed and borderless windows alike.
  - Double-clicking a page-drawn title bar maximizes or restores, as with a native title bar.
  - Touch and pen input is handled on Windows versions without pointer support.
  - Keyboard shortcuts are delivered to the browser of the focused window.
- **Window behavior:**
  - A hidden view stays hidden through resize and minimize.
  - A change to rounded corners takes effect at any time.
  - A keyboard-invoked context menu opens at the cursor instead of the top-left corner of the screen.
  - Creating a second window on a thread no longer diverts the first window's messages.
- **The work queue:**
  - Mouse and keyboard messages already in the thread queue are dispatched between work items, so continuous self-reposting cannot keep input messages unserved.
  - A post to a closed queue fails immediately instead of running after shutdown.
  - A thread id is no longer reused by two UI threads at once, which could hang or crash the application.
  - An exception inside queued work is delivered to `UnhandledException` instead of ending the process.
- **Browser lifecycle:**
  - An owned WebView2 environment is released when its last window closes; a shared environment is left intact.
  - The result of a failed `StartWebViewAsync` call is not cached, so a second call starts again.
  - One early failure no longer blocks startup for every later window on the same environment.
  - A browser process failure now raises `BrowserProcessFailed`; with no subscriber attached, a terminal failure is delivered to `UnhandledException` instead of leaving the page blank.
- **Served content:** served bytes are copied into memory, so the file or resource handle is released as soon as the copy completes. The browser wraps the bytes in an `IStream`, and releasing that stream is not guaranteed, so the handle previously stayed open until the window closed.
- **Razor components:** `RootComponents.Clear()` now unmounts the mounted components. The collection-changed event it raises has two null item lists, so no component is identified in the event arguments, and the previous handler therefore unmounted nothing.
- **Build:** a project that sets `ApplicationIcon` no longer fails compilation with `CS1508`. Previously the package added a second `EmbeddedResource` under the same logical name; when that name is already present no item is added, so the project's item is used — the same precedence as every other default in these targets.
- **Drag and drop:** replacing a drop target leaves the replacement registered, and a target now reports only the drop effects it supports.

### Security
- A new-window request is opened externally only for `http` and `https`; any other scheme is cancelled rather than passed to the shell.
- Schemes other than http(s) are no longer treated as application content.
- The origin check now runs before JavaScript interop bookkeeping, so a page from another origin cannot forge or clear interop state.

## v1.0.0

### Added
- Initial stable release of the package.
- Core functionality and baseline documentation.
