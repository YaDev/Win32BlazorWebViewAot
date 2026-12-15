# FAQ

Symptom first, then the cause. Most entries describe behavior of this library rather than Blazor or WebView2 in
general; where an answer rests on the platform, that is noted in the entry.

## Contents

**Startup, components, and JavaScript interop**

- [IPC messages with no page attached](#cannot-receive-ipc-messages-when-no-page-is-attached)
- [JS call "not found" in Release or after publish](#a-js-call-works-in-debug-and-returns-not-found-in-release-or-after-publish)
- [Value-type `Task<T>` never replies under Native AOT](#a-js-call-into-net-does-nothing-at-all-under-native-aot-with-no-exception-anywhere)
- [Which types can cross between JavaScript and .NET?](#which-types-can-cross-between-javascript-and-net)
- [System.Text.Json does not support a type I need to send](#systemtextjson-does-not-support-a-type-i-need-to-send)
- [Mounting two components at one selector throws `ArgumentException`](#mounting-a-second-component-at-one-selector-throws-argumentexception)
- [`StartWebViewAsync` never completes](#startwebviewasync-never-completes)
- [Where component and `InvokeAsync` exceptions go](#where-does-an-exception-from-my-component-or-my-invokeasync-go)
- [`DotNet.invokeMethod` throws "isn't supported"](#dotnetinvokemethod-throws-isnt-supported)

**Windows and lifecycle**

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

**Build and publish**

- [The page I published shows HTML I edited out weeks ago](#the-page-i-published-shows-html-i-edited-out-weeks-ago)
- [Debug edits do not show up](#debug-edits-do-not-show-up)
- [AOT publish fails with a project reference](#aot-publish-fails-inside-blazors-ipc-serialization-with-a-project-reference)
- [Package arrives through another project; nothing wired up](#the-app-gets-the-package-through-another-project-and-nothing-is-wired-up)
- [`StaticWebAssetBasePath` I set has no effect](#staticwebassetbasepath-i-set-has-no-effect)
- [`WebView2Loader.dll` was not found](#webview2loaderdll-was-not-found)
- [I set an icon but the taskbar still shows the old one](#i-set-an-icon-but-the-taskbar-still-shows-the-old-one)
- [Single-file publish lost my icon file](#single-file-publish-lost-my-icon-file)

**Content and security**

- [An iframe, a permission prompt, or a download does nothing](#an-iframe-in-my-page-shows-nothing-a-permission-prompt-never-appears-or-a-download-does-nothing)
- [How do I set a Content Security Policy?](#how-do-i-set-a-content-security-policy)

## "Cannot receive IPC messages when no page is attached"

This is thrown by every `[JSInvokable]` call when Blazor never started against the document. Autostart mounts the
registered root components at startup; a plain HTML page registers none, so the start fails and the document stays
unattached. Load the script with `autostart="false"` and await `Blazor.start()` before calling.

## A JS call works in Debug and returns "not found" in Release or after publish

The bridge methods are discovered by reflection and nothing references them statically, so the trimmer (the publish step
that removes unused code) drops them; the build produces no warning and the failure appears only at run time. Keep them by
*rooting* them — marking a type as required even though no static reference points to it — with
`[DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(MyBridge))]` on `Main`.

## A JS call into .NET does nothing at all under Native AOT, with no exception anywhere

Under Native AOT (ahead-of-time compilation to a native exe), a `[JSInvokable]` method that returns `Task<value-type>` can
silently never reply. Returning `Task`, or a reference type such as `string`, avoids the problem; returning your own struct
or another value type needs a root in your app.

The cause: if the method returns a value type — `Task<int>` is the common one — Blazor boxes the result off a non-generic
`Task` through a private generic helper built by reflection. Under Native AOT that instantiation exists only if something
roots it; when nothing does, the exception lands on an internal continuation no code awaits, so **no reply is sent**: your
promise never settles and even `.catch()` never runs.

Put this attribute on `Main`, naming the value type you return (substitute your own type for `My.Point`):

```csharp
[DynamicDependency(DynamicallyAccessedMemberTypes.All,
    "Microsoft.JSInterop.Infrastructure.TaskGenericsUtil+TaskResultGetter`1[[My.Point,My.App]]",
    "Microsoft.JSInterop")]
private static int Main() => …;   // … stands for your existing body
```

Reference types (`string`, `string[]`, a class) were never affected, which is why a bridge works everywhere except in the
one method that adds two numbers. Returning `Task<string>` avoids the root entirely.

## Which types can cross between JavaScript and .NET?

Everything crossing the bridge — arguments, return values, `InvokeAsync` payloads — travels as JSON written by
System.Text.Json in reflection mode. Anything expressible in JSON crosses; anything else cannot.

What works in both directions:

- Primitives (`string`, `int`, `long`, `double`, `bool`), plus `decimal` and `Guid`.
- Enums cross as their numeric value — JavaScript sees `2`, not `"Monday"`.
- `DateTime` and `DateTimeOffset` cross as ISO-8601 text, which a JS `Date` parses. A `DateTime` with no kind carries no
  zone information.
- Arrays, `List<T>`, other collections of supported types, `Dictionary<string, T>`, and `JsonElement` for raw JSON you do
  not want to type.
- Plain classes and structs: public properties with both a getter and a setter, and a parameterless constructor (or one
  marked `[JsonConstructor]`).
- `byte[]` travels a dedicated binary path and arrives as a `Uint8Array`, not base64 text.
- `DotNetObjectReference<T>` and `IJSObjectReference` cross as handles to live objects, not copies.

The traps that cost the most time:

- **Public fields are dropped.** System.Text.Json serializes properties only by default; a type whose data lives in
  public fields therefore arrives as `{}`, with no exception anywhere. Make them properties.
- Names arrive camelCased: `FirstName` becomes `firstName`. Use `[JsonPropertyName("…")]` when the exact name matters on
  the JavaScript side. The .NET side reads incoming JSON case-insensitively, so only the outbound direction needs care.
- A reference cycle throws a `JsonException`, and nesting deeper than 32 levels is refused — Blazor caps depth at 32,
  not System.Text.Json's usual 64.
- Interface-typed or abstract-base members serialize as their declared type; keeping the derived shape needs
  `[JsonPolymorphic]` (.NET 7+).

The serializer settings belong to Blazor and are not exposed, so adapt your types instead of trying to reconfigure it. A
value-type return that never replies under Native AOT is a separate failure with its own fix: [A JS call into .NET does
nothing at all under Native AOT](#a-js-call-into-net-does-nothing-at-all-under-native-aot-with-no-exception-anywhere).
Types outside this list — or serialization that fails only in a published build — are the subject of the next entry.

## System.Text.Json does not support a type I need to send

The bridge serializes arguments and return values with reflection-based System.Text.Json, which supports only part of
the .NET type system: the types listed above cross; anything else throws at the call or arrives as `{}`. Under trimming
and Native AOT the limit widens — STJ builds converters for collection types through `MakeGenericType`, and the linker
keeps such an instantiation only when something roots it. This package roots the instantiations Blazor's IPC requests at
runtime by default under `PublishAot` ([API.md](API.md#msbuild-properties)); your own model types are not among them.

Two ways to move data outside that subset:

- **Serialize it yourself.** Write a custom serialization/deserialization class for the type, turn each payload into
  `string` or `byte[]`, and pass those across the bridge.
- **Generate serializers at compile time.** System.Text.Json source generation (`JsonSerializerContext` with
  `[JsonSerializable]`) emits serialization code into the assembly, so no reflection runs in a published build and there
  is nothing to root. A third-party JSON package that generates source for AOT builds works the same way when STJ itself
  cannot handle the type.

A value-type return that never replies is a separate failure with its own fix: [A JS call into .NET does nothing at all
under Native AOT](#a-js-call-into-net-does-nothing-at-all-under-native-aot-with-no-exception-anywhere); the related MSBuild
properties are in [API.md](API.md#msbuild-properties).

## My app already runs its own message loop or `SynchronizationContext`

You do not have to give it up. `BlazorWebView` installs a queue's `SynchronizationContext` only when the thread has
**none** — so install yours before creating the view; the installation here is skipped, and component work then flows
through whatever you installed. Two consequences worth knowing:

- A replaced context is never restored, because awaits already handed to a queue must return to it. If your host swaps
  contexts mid-flight, finish or cancel pending component work first.
- A borderless window also needs a WinRT dispatcher queue on its thread; a plain Win32 message pump — the loop that
  repeatedly retrieves and dispatches Windows messages — is not one, so this package creates it; it is kept for the life
  of the **thread**, not of the window — see [Closing a borderless window can raise an access violation no `catch`
  reaches](#closing-a-borderless-window-can-raise-an-access-violation-no-catch-reaches) for the teardown risk.

## Closing a borderless window can raise an access violation no `catch` reaches

The dispatcher queue behind a borderless window is created and kept for the life of the **thread**, not of the window —
closing a window does not release it. CoreMessaging finishes a dispatcher shutdown asynchronously from its own window
procedure, so dropping the controller while the thread keeps pumping lets that deferred completion run against freed
memory: an access violation no `catch` can reach. If your host owns dispatcher queues on this thread, create yours
before the first window and it is used instead.

## A field my own constructor assigns reads null inside `OnCreate`

Because Windows sends `WM_CREATE` from *inside* `CreateWindowExW`. That call is the base constructor, so the derived
constructor has not started yet when the override runs — anything you assign in a constructor body, or through an object
initializer (`new MyWindow { Path = p }`), still holds its default. It reads null rather than throwing, which is why this is
easy to miss.

- Field **initializers** are the exception: they run before `base()`, so state given that way is visible in a
  creation-time override.
- For everything else use `OnConstructed()`. It runs on the first pump after construction — raised from a message posted at
  the end of the base constructor, and only your message loop can retrieve a posted message — so the object is complete
  there. See [API.md](API.md#overriding-a-window).

`OnGetMinMaxInfo` and `OnNonClientCalcSize` have the same limit; they arrive even earlier, still inside
`CreateWindowExW`. Answer all three from state `Win32Window` itself owns.

## The page I published shows HTML I edited out weeks ago

Embedded content is served ahead of files beside the exe — by design, so an outdated folder cannot override the published
copy. Either delete the leftover `wwwroot/` next to the executable or stop embedding with
`Win32BlazorWebViewAotEmbedContent=false`.

## Debug edits do not show up

They should: only `dotnet publish` embeds, so a build — Debug or Release — reads its content from disk. If an edit is
invisible, you are almost certainly running a published build rather than `dotnet run`, or you set
`Win32BlazorWebViewAotEmbedContent=true` on the build, or the file is not under the content root
(`Win32BlazorWebViewAotContentRoot`, default `wwwroot`).

## AOT publish fails inside Blazor's IPC serialization with a project reference

A raw `ProjectReference` does not import the package's `build/*.props` and `*.targets`, which is where the
trimming defaults are defined.

## The app gets the package through another project and nothing is wired up

It should be: build files are included under both `build/` (direct reference) and `buildTransitive/` (a reference arriving
through one of your own projects), so a shared UI library can hold the `PackageReference` while the application keeps
content embedding and the loader copy. If it is not happening, check that the referencing project restored after
upgrading — build assets are captured in `obj/project.assets.json`. A raw `ProjectReference` to the sources still needs
the manual import above.

## `StaticWebAssetBasePath` I set has no effect

It does. The package's `/` is a default applied only when you left the property empty, and so is
`StaticWebAssetProjectMode = Root`. Set them yourself when one window hosts several Blazor apps or content shares a site
with an existing root.

## `WebView2Loader.dll` was not found

The loader searches these locations, in order: a native library your single-file app already bundles; beside the executable
and under `runtimes\win-<arch>\native`; then a copy embedded in **your own** assembly, which is what the build adds when you
publish with a `RuntimeIdentifier`. So this failure means either a framework-dependent output missing that architecture's
DLL (look under `runtimes\`), or a build published with `Win32BlazorWebViewAotEmbedWebView2Loader=false` and no
`WebView2Loader.dll` beside the executable. A build that finds no DLL to embed logs this message — "found no win-x64
WebView2Loader.dll to embed" — and leaves the loose DLL in place rather than producing an exe that cannot start;
`Win32BlazorWebViewAotLoaderDir` points at a folder holding a copy.

## The window shows one flat color for a moment before the page appears

That gap is real. Windows draws the window as soon as `Run()` is called; the page needs longer — WebView2 is created,
the Blazor circuit (the link between the page and your .NET components) connects, then a first frame arrives. Nothing
exists to draw in between.

Set `BackgroundColor` on the window to the color your page starts with, and the window no longer looks blank during the gap:

```csharp
using var window = new BorderlessBlazorWebViewWindow("Editor")
{
    BackgroundColor = new WebViewColor(13, 21, 36),   // the color the style sheet opens with
};
```

Left unset, that color follows Windows' light or dark app mode. WebView2 also stays hidden until it paints its first
frame (`HideUntilFirstPaint`, default `true`), so an unpainted white surface is never what you see. A page that never
paints is released after `FirstPaintTimeoutMs` (default 3000 ms) rather than staying covered — both members are in
[API.md](API.md#the-view). A window that stays empty forever has a different cause: [the window opens and stays
empty](#the-window-opens-and-stays-empty-with-nothing-in-the-log).

If coloring the gap is not enough, `HideUntilReady` on the window keeps the whole window off screen until the page has
loaded, so an empty one never appears. It shows the window when that load finishes — or after `ReadyTimeoutMs`, if it never
does: [API.md](API.md#windows).

## The window opens and stays empty, with nothing in the log

No Microsoft Edge WebView2 Runtime installed — the browser component every page renders in; Windows does not always include
it. Install it, or point at a fixed-version folder you ship with `BrowserExecutableFolder` during
`BlazorWebViewInitializing` —
[distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution).

## F12 and F5 do nothing

In release builds that is the design: DevTools and browser accelerator keys are off, because they would otherwise take
keys the application handles. They come back in Debug through `services.AddBlazorWebViewDeveloperTools()`, which this
package maps onto the WebView2 user-agent settings that open DevTools and re-enable the reload keys.

## Two windows need different browser settings

Set them per window in `BlazorWebViewInitializing` — `e.Settings` is already a copy belonging to that view, so editing
it changes that window alone:

```csharp
debugWindow.BlazorWebViewInitializing += (_, e) => e.Settings.IsZoomControlEnabled = true;
```

What you registered in dependency injection is the template every window copies; leave it as the shared starting point.
Earlier builds shared one mutable instance, so a change made for one window — including developer tools, which used to
be written into that object — appeared in every later window in the process. That no longer happens: developer tools are
unlocked on each view's own copy.

## An iframe in my page shows nothing, a permission prompt never appears, or a download does nothing

Since 1.2.0 all three are refused by default, and a desktop window shows nothing to indicate that anything was blocked —
check the log, which records each blocked request (`FrameRefused`, `PermissionDenied`, `DownloadCancelled`). To allow one:

```csharp
builder.Services.AddWin32BlazorWebViewAot(settings =>
{
    settings.AllowedFrameOrigins.Add("https://example.com");   // frames from that origin load
    settings.AllowPermissions = true;                          // requests are granted with no prompt, so enable deliberately
    settings.AllowDownloads = true;                            // downloads are saved to disk
});
```

Frames with no origin (`about:blank`, `data:`, a relative path) always pass. Defaults and their rules are in
[API.md](API.md#browser-settings).

## Mounting a second component at one selector throws `ArgumentException`

Intended. The selector is the handle `RemoveRootComponentAsync(selector)` uses, so two components under one name made
unmounting ambiguous: both mounted and only one could ever be removed. Keep one component per selector — nesting
components inside it is the supported pattern. Comparison rules, replacing a mounted component, and the `IComponent`
check are in [API.md](API.md#the-view).

## I need a Windows message this library doesn't expose

Two ways, depending on whether you own the window class:

- **Watching:** subscribe to `Win32Window.MessageReceived`. The handler gets `Message`, `WParam`, `LParam` and may claim
  the message by setting `Handled = true` with a `Result`.
- **Answering from your own subclass:** override `TryHandleMessage` and return `true` with the result Windows should
  receive. Its full form is
  `protected virtual bool TryHandleMessage(uint message, WPARAM wParam, LPARAM lParam, out LRESULT result)`.

Routing is: your override first, then `MessageReceived`, then `DefWindowProcW`. That covers `WM_HOTKEY`, `WM_COPYDATA`,
tray-icon messages of your own, `WM_DEVICECHANGE`, `WM_SETTINGCHANGE` and theme changes. Messages consumed by WebView2's
own input handling — typing into the page, mouse wheel over it — never reach either hook.

## `StartWebViewAsync` never completes

It was awaited before `Run()`. Its continuations are COM callbacks delivered by this thread's message loop, so the pump
has to be running: call `StartWebViewAsync()` without awaiting it, then call `Run()`. A page that `Run()` starts for you
cannot stall this way — that start begins on the window's first pass through the loop, with the pump already turning.

## A new window covers most of the screen

`Width` and `Height` were never assigned, so `CW_USEDEFAULT` reaches `CreateWindowExW` for both and Windows picks the
size. Measured on a 3840 × 2160 display at 175% scale, every window created that way came up 2880 × 1523 — three quarters
of the screen width, whatever the frame style. Set both before the first `Run()`, or change them later with
`Resize(width, height)`:

```csharp
using var window = new BlazorWebViewWindow("My App") { Width = 900, Height = 600 };
```

## Two windows open almost on top of each other

With no origin given, Windows places the first window near the desktop's top-left corner and shifts each later one by about
25 device-independent pixels (DIP) on both axes (+44 physical pixels at 175% scale) with identical size, so they overlap
except for that offset. The shift continues from any `CW_USEDEFAULT` window already on the desktop rather than restarting
per process. `Center()` moves
a window to the middle of its monitor's work area; `Move(x, y)` and the constructor's `rect` set an exact origin.

## Clicking a caption button also moves the window

The mousedown that hit the button reached the drag region too. Stop propagation on the button container, and start the
drag only from the title-bar handler — with `TryPostBeginDrag()` when that handler is a browser callback or an
`[JSInvokable]` method (see [Dragging a page-drawn title bar freezes the
window](#dragging-a-page-drawn-title-bar-freezes-the-window-or-the-page-stops-responding)),
`BeginDrag()` when it runs directly on the window's own thread.

## Dragging a page-drawn title bar freezes the window, or the page stops responding

`Win32Window.BeginDrag()` enters Windows' modal move loop and does not return until you release the button. Called from a
`WebMessageReceived` handler or an `[JSInvokable]` method, that loop runs *inside* the browser's callback: message
delivery waits behind it, so the page stops responding during the drag. Post the request instead, and it starts on the
next turn of the pump:

```csharp
if (!window.TryPostBeginDrag())
{
    window.BeginDrag();   // this thread owns the window but pumps no queue
}
```

`BeginDragAsync(cancellationToken)` is the same thing with a task that completes when the loop ends. Double-clicking the
bar still maximizes or restores — that detection comes from Win32 facts inside `BeginDrag`, not from DOM click events,
so posting it changes nothing.

## Closing one window quits the whole app, or a hidden window keeps the message loop running

`Run()` returns when the last live window of its thread is destroyed, so closing one of two windows leaves the application
running. Two cases are easy to miss: a window counts whether it is shown or only hidden, so a splash or helper window still
open when the main one closes keeps that loop running — set `QuitOnDestroy = false` on it. And if no close should end the
loop, because you pump messages yourself or decide when to stop, set `QuitOnDestroy = false` on every window and post
`WM_QUIT` when you mean it (`DirectN.Functions.PostQuitMessage(0)`).

## Closing or disposing a window does not end `Run()`

Work backwards from what ends the loop: the last live window of that thread being destroyed, on its own thread.
So check, in order —

- another window is still alive on that thread (hidden ones count), see the entry above;
- `QuitOnDestroy` was set to `false`, which means this window never ends the loop;
- the disposal came from a foreign thread and that window's own thread never pumps again — nothing destroyed the HWND (the
  Win32 window handle), so nothing requests that the loop stop. Pump it, or close the window on its own thread.

`Close()` is the usual route because it runs ordered teardown first; `Dispose()` is the shortcut for an owner that is
throwing the window away, and both end the loop the same way once the HWND is gone.

## Work posted after closing throws `Win32DispatcherException`

Expected. Once shutdown starts, queued work faults instead of waiting on a window that no longer pumps:
`Win32Window.Run()` completes this thread's queue when it returns, so anything posted after that fails immediately rather
than waiting behind a finished loop. If you run your own message loop, call `Win32MessageQueue.Complete()` when your
shutdown begins. Either way, cancel producers when `IsClosing` becomes true.

## Where does an exception from my component or my `InvokeAsync` go?

To the caller awaiting it. `Dispatcher.InvokeAsync` faults the task you were handed and nothing else happens, and a throw
inside a component is handled by Blazor through its `ErrorBoundary` or the renderer's logging. `UnhandledException` is only
for failures that have no awaiter — work this package runs and drops, or a browser process that died.

The setting behind that event is `Win32MessageQueue.UnhandledExceptionPolicy`; with its default, an unclaimed failure
ends the process with code `0x80131623` in both build shapes. Options, the `Handled = true` escape and why `FailFast`
is not the default are in [API.md](API.md#unhandled-failures). Throws inside your own `Win32Window.On*` overrides are a
different boundary.

## `DotNet.invokeMethod` throws "isn't supported"

It is
[supported](https://learn.microsoft.com/en-us/aspnet/core/blazor/javascript-interoperability/call-dotnet-from-javascript?view=aspnetcore-10.0)
only in Blazor WebAssembly. Use `DotNet.invokeMethodAsync` instead.

## I set an icon but the taskbar still shows the old one

Windows caches icons in two places — Explorer by file path, the taskbar by app user model ID — so a rebuilt exe can keep
showing the old icon. Run `ie4uinit.exe -show`, or restart Explorer, and pin the new build rather than an old copy of
the same path. The window's own title bar is never cached: if that one changed, the icon wiring is correct.

## Single-file publish lost my icon file

Loose files are not included in a single-file bundle — `WindowIcon.FromFile("app.ico")` cannot find what was never
published. Name the icon once via `Win32BlazorWebViewAotIcon` in the csproj: the build embeds it into the assembly, so
`WindowIcon.FromApplication()` resolves it in Debug, JIT, AOT and single-file alike. See
[API.md](API.md#window-icons).

## How do I set a Content Security Policy?

In your own `index.html`, as in any other Blazor app: a `<meta http-equiv="Content-Security-Policy">` at the top of
`<head>`. The package sends no policy and needs no setting — your page is served verbatim, so the browser enforces what you
write. Start from `default-src 'self'; base-uri 'self'; object-src 'none'`, the line every sample includes. Then expect
what breaks on the web: inline `<script>` blocks and handlers need hashes or a file, inline `style="…"` attributes need
`style-src 'self' 'unsafe-inline'`, and code given as a string is refused — including `JS.InvokeAsync("eval", …)` from C#.
The verified recipe, why no `ws:` or `'unsafe-eval'` is needed, and the two protections a meta tag cannot express are in
[API.md](API.md#content-security-policy).

