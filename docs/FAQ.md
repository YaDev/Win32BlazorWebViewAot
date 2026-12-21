# FAQ

If you are new to the library, complete [START.md](START.md) first. Each entry below starts with a symptom, then explains the cause and the fix. Code identifiers keep their exact spelling from the API.

## Contents

Startup, components, and JavaScript interop:

- [IPC messages with no page attached](#cannot-receive-ipc-messages-when-no-page-is-attached)
- [JS call "not found" in Release or after publish](#a-js-call-works-in-debug-and-returns-not-found-in-release-or-after-publish)
- [Value-type `Task<T>` never replies under Native AOT](#a-js-call-into-net-does-nothing-at-all-under-native-aot-with-no-exception-anywhere)
- [Which types can cross between JavaScript and .NET?](#which-types-can-cross-between-javascript-and-net)
- [System.Text.Json does not support a type I need to send](#systemtextjson-does-not-support-a-type-i-need-to-send)
- [Mounting two components at one selector throws `ArgumentException`](#mounting-a-second-component-at-one-selector-throws-argumentexception)
- [`StartWebViewAsync` never completes](#startwebviewasync-never-completes)
- [Where component and `InvokeAsync` exceptions go](#where-does-an-exception-from-my-component-or-my-invokeasync-go)
- [`DotNet.invokeMethod` throws "isn't supported"](#dotnetinvokemethod-throws-isnt-supported)

Windows and lifecycle:

- [My app runs its own message loop or `SynchronizationContext`](#my-app-already-runs-its-own-message-loop-or-synchronizationcontext)
- [An access violation no `catch` reaches after a borderless window closes](#closing-a-borderless-window-can-raise-an-access-violation-no-catch-reaches)
- [A constructor-assigned field reads null inside `OnCreate`](#a-field-my-own-constructor-assigns-reads-null-inside-oncreate)
- [The window shows one flat color for a moment](#the-window-shows-one-flat-color-for-a-moment-before-the-page-appears)
- [The window opens and stays empty, with nothing in the log](#the-window-opens-and-stays-empty-with-nothing-in-the-log)
- [F12 and F5 do nothing](#f12-and-f5-do-nothing)
- [Two windows need different browser settings](#two-windows-need-different-browser-settings)
- [A new window covers most of the screen](#a-new-window-covers-most-of-the-screen)
- [Two windows open almost on top of each other](#two-windows-open-almost-on-top-of-each-other)
- [Clicking a caption button also moves the window](#clicking-a-caption-button-also-moves-the-window)
- [Dragging a page-drawn title bar freezes the window](#dragging-a-page-drawn-title-bar-freezes-the-window-or-the-page-stops-responding)
- [One close quits the app; a hidden window holds the loop](#closing-one-window-quits-the-whole-app-or-a-hidden-window-keeps-the-message-loop-running)
- [Closing or disposing a window does not end `Run()`](#closing-or-disposing-a-window-does-not-end-run)
- [Work posted after closing throws `Win32DispatcherException`](#work-posted-after-closing-throws-win32dispatcherexception)
- [A Windows message this library doesn't expose](#i-need-a-windows-message-this-library-doesnt-expose)

Build and publish:

- [The page I published shows HTML I edited out weeks ago](#the-page-i-published-shows-html-i-edited-out-weeks-ago)
- [Debug edits do not show up](#debug-edits-do-not-show-up)
- [AOT publish fails with a project reference](#aot-publish-fails-inside-blazors-ipc-serialization-with-a-project-reference)
- [Package arrives through another project; nothing wired up](#the-app-gets-the-package-through-another-project-and-nothing-is-wired-up)
- [`StaticWebAssetBasePath` I set has no effect](#staticwebassetbasepath-i-set-has-no-effect)
- [`WebView2Loader.dll` was not found](#webview2loaderdll-was-not-found)
- [I set an icon but the taskbar still shows the old one](#i-set-an-icon-but-the-taskbar-still-shows-the-old-one)
- [Single-file publish lost my icon file](#single-file-publish-lost-my-icon-file)

Content and security:

- [An iframe, a permission prompt, or a download does nothing](#an-iframe-in-my-page-shows-nothing-a-permission-prompt-never-appears-or-a-download-does-nothing)
- [How do I set a Content Security Policy?](#how-do-i-set-a-content-security-policy)

## Startup, components, and JavaScript interop

### "Cannot receive IPC messages when no page is attached"

**Cause:** Blazor has not started against the page, so `[JSInvokable]` calls cannot reach it. Automatic startup mounts
registered root components; a plain HTML page has none, and startup fails before the document is attached.

**Fix:** Load the script with `autostart="false"`, then await `Blazor.start()` before making the call.

### A JS call works in Debug and returns "not found" in Release or after publish

**Cause:** Blazor discovers bridge methods through reflection. If no static reference keeps them, the trimmer—the publish
step that removes unused code—can remove them without a build warning.

**Fix:** Root the bridge type with the following attribute on `Main`:

```csharp
[DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(MyBridge))]
```

*Rooting* means marking a type as required even when no static reference points to it.

### A JS call into .NET does nothing at all under Native AOT, with no exception anywhere

**Cause:** Under Native AOT (ahead-of-time compilation to a native executable), a `[JSInvokable]` method that returns
`Task<T>` where `T` is a value type can fail to send a response. Blazor uses a private generic helper created through
reflection to box the result. If nothing keeps that helper, the exception occurs on an internal continuation that no code
awaits. The JavaScript promise then remains pending, and `.catch()` does not run.

**Fix:** Return `Task`, or use a reference type such as `string`, to avoid this case. If you must return a value type, root
the required type in your application.

Put this attribute on `Main`, replacing `My.Point` and `My.App` with your value type and assembly names:

```csharp
[DynamicDependency(DynamicallyAccessedMemberTypes.All,
    "Microsoft.JSInterop.Infrastructure.TaskGenericsUtil+TaskResultGetter`1[[My.Point,My.App]]",
    "Microsoft.JSInterop")]
private static int Main()
{
    // Keep your existing startup code here.
    return 0;
}
```

Reference types such as `string`, `string[]`, and classes avoid this root. `Task<string>` is one example.

### Which types can cross between JavaScript and .NET?

Arguments, return values, and `InvokeAsync` payloads cross the bridge as JSON written by System.Text.Json in reflection
mode. Use the following rules when designing your types.

What works in both directions:

- Primitives (`string`, `int`, `long`, `double`, `bool`), plus `decimal` and `Guid`.
- Enums cross as their numeric value. JavaScript sees `2`, not `"Monday"`.
- `DateTime` and `DateTimeOffset` cross as ISO-8601 text, which a JavaScript `Date` parses. A `DateTime` with no kind
  carries no zone information.
- Arrays, `List<T>`, other collections of supported types, `Dictionary<string, T>`, and `JsonElement` for raw JSON.
- Plain classes and structs with public properties that have both a getter and a setter, and a parameterless constructor
  or one marked `[JsonConstructor]`.
- `byte[]` uses a dedicated binary path and arrives as a `Uint8Array`, not base64 text.
- `DotNetObjectReference<T>` and `IJSObjectReference` cross as handles to live objects, not copies.

Common problems:

- **Public fields are dropped.** System.Text.Json serializes properties only by default. A type whose data lives in public
  fields can therefore arrive as `{}`, with no exception. Make the data properties instead.
- Names arrive camelCased: `FirstName` becomes `firstName`. Use `[JsonPropertyName("…")]` when the exact name matters on
  the JavaScript side. The .NET side reads incoming JSON case-insensitively, so only the outbound direction needs care.
- A reference cycle throws a `JsonException`. Nesting deeper than 32 levels is refused because Blazor caps depth at 32,
  not System.Text.Json's usual 64.
- Interface-typed or abstract-base members serialize as their declared type. Keeping the derived shape requires
  `[JsonPolymorphic]` (.NET 7 or later).

Blazor does not expose these serializer settings, so adapt your types instead of trying to reconfigure them. For a
value-type result that never replies under Native AOT, see [A JS call into .NET does nothing at all under Native
AOT](#a-js-call-into-net-does-nothing-at-all-under-native-aot-with-no-exception-anywhere). For types outside this list,
see the next entry.

### System.Text.Json does not support a type I need to send

**Cause:** The bridge uses reflection-based System.Text.Json, which supports only part of the .NET type system. Published
builds can have additional limitations because the linker can remove reflection-based code that is not rooted. The package
roots the generic JSON converters used by Blazor's IPC requests under `PublishAot`, but it does not root your model types.
See [MSBuild properties](API.md#msbuild-properties).

**Fix:** Choose one of these approaches:

- **Serialize it yourself.** Write custom serialization and deserialization code, then pass each payload as a `string` or
  `byte[]` across the bridge.
- **Generate serializers at compile time.** Use System.Text.Json source generation (`JsonSerializerContext` with
  `[JsonSerializable]`) to emit serialization code into the assembly. This avoids reflection at runtime. A third-party
  JSON package that supports source generation for AOT builds can work the same way.

For a value-type result that never replies, see [A JS call into .NET does nothing at all under Native
AOT](#a-js-call-into-net-does-nothing-at-all-under-native-aot-with-no-exception-anywhere).

### Mounting a second component at one selector throws `ArgumentException`

**Cause:** Each selector can identify only one root component. `RemoveRootComponentAsync(selector)` uses the selector as
its handle, so mounting two components at the same selector makes removal ambiguous.

**Fix:** Keep one component per selector and nest components inside it instead. The component type must implement
`IComponent`. Selectors are compared after trimming and ignoring case. Replacing the component at an index remains
allowed. See [the view API](API.md#the-view) for the comparison and replacement rules.

### `StartWebViewAsync` never completes

**Cause:** You awaited `StartWebViewAsync()` before `Run()`. Its continuations are COM callbacks delivered by the window
thread's message loop, so the loop must be running.

**Fix:** Do not await it before the message loop is running. Start the web view without awaiting it, then call `Run()` so
the message pump can process the callbacks. When `Run()` starts the page automatically, this problem does not occur.

### Where does an exception from my component or my `InvokeAsync` go?

`Dispatcher.InvokeAsync` returns a task. Exceptions from your component or `InvokeAsync` go to the caller awaiting that
task. Blazor handles component exceptions through an `ErrorBoundary` or the renderer's logging.

Handle the awaited task or use Blazor's error handling. `UnhandledException` is for failures with no awaiting caller,
such as dropped background work or a browser process failure. `Win32MessageQueue.UnhandledExceptionPolicy` controls
unclaimed failures; with the default policy, an unclaimed failure ends the process with code `0x80131623` in both JIT and
Native AOT builds. See [unhandled failures](API.md#unhandled-failures) for the options and the `Handled = true` escape.
Exceptions in your own `Win32Window.On*` overrides use a different boundary.

### `DotNet.invokeMethod` throws "isn't supported"

`DotNet.invokeMethod` is [supported only in Blazor WebAssembly](https://learn.microsoft.com/en-us/aspnet/core/blazor/javascript-interoperability/call-dotnet-from-javascript?view=aspnetcore-10.0).
Use `DotNet.invokeMethodAsync` instead.

## Windows and lifecycle

### My app already runs its own message loop or `SynchronizationContext`

A `SynchronizationContext` schedules work on a particular thread. `BlazorWebView` installs one only when the thread has
none. Install your own context before creating the view if your application already uses one; component work will flow
through it.

- A replaced context is not restored, because pending awaits must return to it. Finish or cancel pending component work
  before changing contexts.
- A borderless window also needs a WinRT dispatcher queue. A Win32 message pump, which retrieves and dispatches Windows
  messages, is not a WinRT dispatcher queue. The package creates the queue for the thread and keeps it for the thread's
  lifetime. See [Closing a borderless window can raise an access violation no `catch` reaches](#closing-a-borderless-window-can-raise-an-access-violation-no-catch-reaches)
  for the teardown risk.

### Closing a borderless window can raise an access violation no `catch` reaches

**Cause:** A borderless window uses a dispatcher queue that remains alive for the thread, even after the window closes.
CoreMessaging completes dispatcher shutdown asynchronously. If the controller is released while the thread keeps pumping
messages, the deferred completion can access freed memory. This can cause an access violation that a normal `catch` block
cannot handle.

**Fix:** If your application owns dispatcher queues on that thread, create your queue before the first window so the
package uses it.

### A field my own constructor assigns reads null inside `OnCreate`

**Cause:** `CreateWindowExW` sends `WM_CREATE` before the base constructor returns. During `OnCreate`, the derived
constructor has not run, so fields assigned in its body or by an object initializer still have their default values.
Reference-type fields read `null` rather than throwing.

- Field initializers run before `base()` and are visible in creation-time overrides.
- Use `OnConstructed()` for state that depends on completed construction. It runs on the first message pump after
  construction.

`OnGetMinMaxInfo` and `OnNonClientCalcSize` run even earlier. Read only state owned by `Win32Window` in these overrides.
See [overriding a window](API.md#overriding-a-window).

### The window shows one flat color for a moment before the page appears

**Cause:** `Run()` shows the window before WebView2 and Blazor have produced a first frame. The window can therefore
appear as a flat color while startup continues.

**Fix:** Set `BackgroundColor` to match your page's initial color:

```csharp
using var window = new BorderlessBlazorWebViewWindow("Editor")
{
    BackgroundColor = new WebViewColor(13, 21, 36), // Match the page's initial style.
};
```

If `BackgroundColor` is unset, the view follows the Windows light or dark app mode. `HideUntilFirstPaint` (default
`true`) hides the browser until its first frame. `FirstPaintTimeoutMs` (default 3000 ms) shows it after a timeout if no
frame arrives. See [the view API](API.md#the-view).

To keep the entire window hidden until the page is ready, use `HideUntilReady` and `ReadyTimeoutMs`. For a window that
stays empty, see [The window opens and stays empty, with nothing in the log](#the-window-opens-and-stays-empty-with-nothing-in-the-log).

### The window opens and stays empty, with nothing in the log

**Cause:** The Microsoft Edge WebView2 Runtime is not installed. WebView2 is the browser component that renders the page,
and it is not included in every Windows installation.

**Fix:** Install the runtime, or specify a fixed-version folder with `BrowserExecutableFolder` during
`BlazorWebViewInitializing`. See [WebView2 distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution).

### F12 and F5 do nothing

**Cause:** Release builds disable DevTools and browser accelerator keys so they do not conflict with application
shortcuts.

**Fix:** In Debug, register `services.AddBlazorWebViewDeveloperTools()`. The package uses the WebView2 user settings to
enable DevTools and the reload keys.

### Two windows need different browser settings

**Fix:** Handle `BlazorWebViewInitializing` for each window. `e.Settings` is a copy for that view, so changes affect only
that window:

```csharp
debugWindow.BlazorWebViewInitializing += (_, e) => e.Settings.IsZoomControlEnabled = true;
```

The object registered in dependency injection is the template copied for each view. Earlier versions shared one mutable
instance; current versions do not.

### A new window covers most of the screen

**Cause:** If you do not set `Width` and `Height`, `CW_USEDEFAULT` is passed to `CreateWindowExW`, and the default size
can cover most of the screen. On a 3840 × 2160 display at 175% scale, the measured default was 2880 × 1523.

**Fix:** Set both dimensions before `Run()`, or call `Resize(width, height)` later:

```csharp
using var window = new BlazorWebViewWindow("My App") { Width = 900, Height = 600 };
```

### Two windows open almost on top of each other

**Cause:** When no origin is specified, the first window is placed near the desktop's top-left corner. Later windows are
offset by about 25 device-independent pixels (DIPs) on both axes, so they overlap. DIPs scale with display settings; at
175% scale, the offset is about 44 physical pixels. The offset continues from existing default-position windows rather
than restarting for each process.

**Fix:** Use `Center()` to center a window on its monitor's work area, or use `Move(x, y)` and the constructor's `rect`
to set an exact origin.

### Clicking a caption button also moves the window

**Cause:** The mouse-down event reaches both the caption button and the drag region.

**Fix:** Stop propagation on the button container and start dragging only from the title-bar handler. Use
`TryPostBeginDrag()` for browser callbacks or `[JSInvokable]` methods; use `BeginDrag()` when the handler runs directly
on the window's own thread. See [Dragging a page-drawn title bar freezes the
window](#dragging-a-page-drawn-title-bar-freezes-the-window-or-the-page-stops-responding).

### Dragging a page-drawn title bar freezes the window, or the page stops responding

**Cause:** `Win32Window.BeginDrag()` enters the native modal move loop and does not return until the mouse button is
released. If it runs inside a `WebMessageReceived` or `[JSInvokable]` callback, browser message delivery waits and the
page appears frozen.

**Fix:** Post the drag request so it starts on a later message-pump turn:

```csharp
if (!window.TryPostBeginDrag())
{
    window.BeginDrag(); // This thread owns the window but pumps no queue.
}
```

`BeginDragAsync(cancellationToken)` provides the same behavior with a task that completes when the move loop ends.
Double-click detection still comes from the native move loop, not DOM click events.

### Closing one window quits the whole app, or a hidden window keeps the message loop running

**Cause:** `Run()` returns when the last live window on its thread is destroyed. Closing one of two windows leaves the
application running, and hidden windows count as live windows.

**Fix:** If a splash or helper window should not keep the loop alive, set `QuitOnDestroy = false` on it. If your
application manages the message loop itself, set `QuitOnDestroy = false` on every window and post `WM_QUIT` when you want
to exit (`DirectN.Functions.PostQuitMessage(0)`).

### Closing or disposing a window does not end `Run()`

**Cause:** `Run()` ends only after the last live window on its thread is destroyed and that thread stops pumping. Check
these possibilities in order:

- Another window is still alive on the thread; hidden windows count.
- `QuitOnDestroy` is `false`.
- The window was disposed from another thread, and its own thread no longer pumps messages. The HWND (Win32 window
  handle) may still exist, so the loop is not notified to stop.

Use `Close()` for ordered teardown. `Dispose()` is a shortcut for discarding a window; both end the loop after the HWND is
destroyed.

### Work posted after closing throws `Win32DispatcherException`

**Cause:** After shutdown starts, the queue no longer waits for a window that cannot process work. `Run()` completes the
thread's queue when it returns, so later posts fail immediately.

**Fix:** If you own the message loop, call `Win32MessageQueue.Complete()` when shutdown begins. Cancel producers when
`IsClosing` becomes `true`.

### I need a Windows message this library doesn't expose

You can watch or handle messages that the library does not expose:

- **Watch:** subscribe to `Win32Window.MessageReceived`. The event supplies `Message`, `WParam`, and `LParam`; set
  `Handled = true` and `Result` to claim the message.
- **Handle in a subclass:** override `TryHandleMessage` and return `true` with the result to return to Windows. Its full
  form is `protected virtual bool TryHandleMessage(uint message, WPARAM wParam, LPARAM lParam, out LRESULT result)`.

Routing is the subclass override first, then `MessageReceived`, then `DefWindowProcW`. This covers `WM_HOTKEY`,
`WM_COPYDATA`, tray-icon messages of your own, `WM_DEVICECHANGE`, `WM_SETTINGCHANGE`, and theme changes. Messages consumed
by WebView2's own input handling, such as typing into the page or using the mouse wheel over it, do not reach either hook.

## Build and publish

### The page I published shows HTML I edited out weeks ago

**Cause:** Published content is embedded in the assembly and served before loose files beside the executable. An outdated
`wwwroot` folder cannot override the embedded copy.

**Fix:** Delete the leftover `wwwroot` folder beside the executable, or disable embedding with
`Win32BlazorWebViewAotEmbedContent=false`.

### Debug edits do not show up

**Cause:** Only `dotnet publish` embeds content by default. `dotnet build` reads content from disk in both Debug and
Release.

**Fix:** Run the application with `dotnet run`, or check that you did not set `Win32BlazorWebViewAotEmbedContent=true`.
Also verify that the file is under the content root, `Win32BlazorWebViewAotContentRoot` (default `wwwroot`).

### AOT publish fails inside Blazor's IPC serialization with a project reference

**Cause:** A raw `ProjectReference` does not import the package's `build/*.props` and `*.targets` files, which define the
trimming defaults.

**Fix:** Use a `PackageReference` where possible, or import the required build files manually. See [The app gets the
package through another project and nothing is wired up](#the-app-gets-the-package-through-another-project-and-nothing-is-wired-up)
for transitive references.

### The app gets the package through another project and nothing is wired up

**Cause:** NuGet build assets are included in `build/` for direct references and `buildTransitive/` for references through
another project. A raw `ProjectReference` to source code does not import them.

**Fix:** If the package arrives through a shared library, confirm that the referencing project restored after upgrading.
Build assets are recorded in `obj/project.assets.json`. For a raw source `ProjectReference`, use the manual import
described above.

### `StaticWebAssetBasePath` I set has no effect

**What happens:** The package's `/` value is only a default when the property is empty. Your value is used when you set
it. `StaticWebAssetProjectMode = Root` is also a default.

**Fix:** Set these properties yourself when one window hosts several Blazor apps or when your content shares a site root.

### `WebView2Loader.dll` was not found

**Cause:** The loader cannot find `WebView2Loader.dll` in any of the locations it checks:

1. A native library already bundled into a single-file app.
2. Beside the executable or under `runtimes\win-<arch>\native`.
3. A copy embedded in your application assembly when you publish with a `RuntimeIdentifier`.

**Fix:** Check that the output includes the DLL for your architecture under `runtimes\`, or publish with
`Win32BlazorWebViewAotEmbedWebView2Loader=true` and a `RuntimeIdentifier`. If you store the DLL elsewhere, set
`Win32BlazorWebViewAotLoaderDir` to its folder.

If no matching DLL is found for embedding, the build logs `found no win-x64 WebView2Loader.dll to embed` and leaves the
loose DLL in place.

### I set an icon but the taskbar still shows the old one

**Cause:** Explorer and the taskbar cache icons by file path and app user model ID. Rebuilding an executable at the same
path can therefore leave the old icon visible.

**Fix:** Run `ie4uinit.exe -show` or restart Explorer, and make sure you are launching the new build rather than an old
copy. The window's own title bar is not cached; if that icon changed, the icon wiring is correct.

### Single-file publish lost my icon file

**Cause:** Single-file publish does not include loose files. `WindowIcon.FromFile("app.ico")` cannot load an icon that
was not published.

**Fix:** Set `Win32BlazorWebViewAotIcon` in the project file. The build embeds the icon in the assembly, and
`WindowIcon.FromApplication()` resolves it in Debug, JIT, Native AOT, and single-file builds. See [window icons](API.md#window-icons).

## Content and security

### An iframe in my page shows nothing, a permission prompt never appears, or a download does nothing

**Cause:** Since 1.2.0, cross-origin frames, permission requests, and page-started downloads are blocked by default. A
desktop window does not show a browser prompt for these blocked requests.

**Fix:** Check the log for `FrameRefused`, `PermissionDenied`, or `DownloadCancelled`, then enable only the features you
need:

```csharp
builder.Services.AddWin32BlazorWebViewAot(settings =>
{
    settings.AllowedFrameOrigins.Add("https://example.com"); // Allow frames from this origin.
    settings.AllowPermissions = true; // Grants requests without a prompt; enable deliberately.
    settings.AllowDownloads = true; // Saves downloads to disk.
});
```

Frames without an origin (`about:blank`, `data:`, or relative paths) are allowed. See [browser settings](API.md#browser-settings)
for the defaults and rules.

### How do I set a Content Security Policy?

**Cause:** The package does not add a Content Security Policy (CSP). Your `index.html` must define one if you want to
restrict script, style, and other resource loading.

**Fix:** Add a `<meta http-equiv="Content-Security-Policy">` near the top of `<head>`:

```html
<meta http-equiv="Content-Security-Policy" content="default-src 'self'; base-uri 'self'; object-src 'none'" />
```

Then account for inline scripts, event handlers, and style attributes. Inline scripts and handlers require hashes or
external files; inline styles require `style-src 'self' 'unsafe-inline'`. String evaluation such as
`JS.InvokeAsync("eval", "...")` is blocked.

See [Content Security Policy](API.md#content-security-policy) for the complete recipe, why the samples do not need `ws:`
or `'unsafe-eval'`, and the protections that a meta-tag policy cannot provide.
