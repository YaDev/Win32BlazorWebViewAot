# FAQ

Symptom first, then the cause. Everything here is behavior of this library, not of Blazor or WebView2 in general.

## "Cannot receive IPC messages when no page is attached"

This is thrown by every `[JSInvokable]` call when Blazor never started against the document. Autostart searches for components and
render them; a plain HTML page has none, so the start fails and the document stays unattached. Load the script with
`autostart="false"` and await `Blazor.start()` before calling.

## A JS call works in Debug and returns "not found" in Release or after publish

The bridge methods are discovered by reflection and nothing references them statically, so the trimmer removes them; the build reports
nothing and the failure appears only at run time. Root them with `[DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(MyBridge))]`
on `Main`.

## A JS call into .NET does nothing at all under Native AOT, with no exception anywhere

If the method returns a value type — `Task<int>` is the common one — Blazor boxes the result off a non-generic `Task`
through a private generic helper it builds by reflection. Under Native AOT that instantiation exists only if something roots
it; when nothing does, the exception lands on an internal continuation no code awaits, so **no reply is sent**: your promise
never settles and even `.catch()` never runs. Returning one of those is fine; returning your own struct or another value
type needs a root in your app:

```csharp
[DynamicDependency(DynamicallyAccessedMemberTypes.All,
	"Microsoft.JSInterop.Infrastructure.TaskGenericsUtil+TaskResultGetter`1[[My.Point,My.App]]",
	"Microsoft.JSInterop")]
private static int Main() => …;
```

Reference types (`string`, `string[]`, a class) were never affected, which is why a bridge works everywhere except in the one method that
adds two numbers. Returning `Task<string>` avoids the root entirely.

## My app already runs its own message loop or `SynchronizationContext`

You do not have to give it up. `BlazorWebView` installs a queue's `SynchronizationContext` only when the thread has **none** — so install yours before creating the view and ours is skipped, and component work then flows through whatever you installed. Two consequences worth knowing:

- A replaced context is never restored, because awaits already handed to a queue must return to it. If your host swaps contexts mid-flight, finish or cancel pending component work first.
- A borderless window also needs a WinRT dispatcher queue on its thread, which a plain Win32 pump is not, so that queue is
created and kept for the life of the **thread**, not of the window. Closing a window does not release it: CoreMessaging
finishes a dispatcher shutdown asynchronously from its own window procedure, so dropping the controller while the thread
keeps pumping lets that deferred completion run against freed memory — an access violation no `catch` can reach. If your
host owns dispatcher queues on this thread, create yours before the first window and it is used instead.

## A field my own constructor assigns reads null inside `OnCreate`

Because Windows sends `WM_CREATE` from *inside* `CreateWindowExW`. That call is the base constructor, so the derived constructor has not started yet when the override runs — anything you assign in a constructor body, or through an object initializer (`new MyWindow { Path = p }`), still holds its default. It reads null rather than throwing, which is why this is easy to miss.

- Field **initializers** are the exception: they run before `base()`, so state given that way is visible in a creation-time override.
- For everything else use `OnConstructed()`. It runs on the first pump after construction — raised from a message posted at the end of the base constructor, and only your message loop can retrieve a posted message — so the object is complete there. See [API.md](API.md#overriding-a-window).

`OnGetMinMaxInfo` and `OnNonClientCalcSize` have the same limit; they arrive even earlier, still inside `CreateWindowExW`. Answer all three from state `Win32Window` itself owns.

## The page I published shows HTML I edited out weeks ago

Embedded content is served ahead of files beside the exe — deliberately, so an outdated folder cannot override the published copy. Either delete
the leftover `wwwroot/` next to the executable or stop embedding with `Win32BlazorWebViewAotEmbedContent=false`.

## Debug edits do not show up

They should: only `dotnet publish` embeds, so a build — Debug or Release — reads its content from disk. If an edit is invisible, you
are almost certainly running a published build rather than `dotnet run`, or you set `Win32BlazorWebViewAotEmbedContent=true` on the
build, or the file is not under the content root (`Win32BlazorWebViewAotContentRoot`, default `wwwroot`).

## AOT publish fails inside Blazor's IPC serialization with a project reference

A raw `ProjectReference` does not import the package's `build/*.props` and `*.targets`, which is where the trimming defaults are defined.

## The app gets the package through another project and nothing is wired up

It should be: build files ship under both `build/` (direct reference) and `buildTransitive/` (a reference arriving through
one of your own projects), so a shared UI library can hold the `PackageReference` while the application keeps content
embedding and the loader copy. If it is not happening, check that the referencing project restored after upgrading — build
assets are captured in `obj/project.assets.json`. A raw `ProjectReference` to the sources still needs the manual import
above.

## `StaticWebAssetBasePath` I set has no effect

It does. The package's `/` is a default applied only when you left the property empty, and so is
`StaticWebAssetProjectMode = Root`. Set them yourself when one window hosts several Blazor apps or content shares a site with an
existing root.

## `WebView2Loader.dll` was not found

The probe looks, in order: for a native library your single-file app already bundles; beside the executable and under
`runtimes\win-<arch>\native`; then for a copy embedded in **your own** assembly, which is what the build adds when you
publish with a `RuntimeIdentifier`. So this failure means either a framework-dependent output missing that architecture's
DLL (look under `runtimes\`), or `Win32BlazorWebViewAotEmbedWebView2Loader=false` shipped without the file. A build that
finds nothing to embed reports it — "found no win-x64 WebView2Loader.dll to embed" — and leaves the loose DLL in place
rather than producing an exe that cannot start; `Win32BlazorWebViewAotLoaderDir` points at a folder holding a copy.

## The window shows one flat color for a moment before the page appears

That gap is real. Windows draws the window as soon as `Run()` is called; the page needs longer — the browser is created,
the Blazor circuit connects, then a first frame arrives. Nothing exists to draw in between.

Set `BackgroundColor` on the window to the color your page starts with, and the gap stops reading as an empty window:

```csharp
using var window = new BorderlessBlazorWebViewWindow("Editor")
{
    BackgroundColor = new WebViewColor(13, 21, 36),   // the color the style sheet opens with
};
```

Left unset, that color follows Windows' light or dark app mode. The browser is also held back (`HideUntilFirstPaint`,
default `true`) until its first frame, so an unpainted white surface is never what you see. A page that never paints is
released after `FirstPaintTimeoutMs` (default 3000 ms)
rather than staying covered — both members are in [API.md](API.md#the-view). A window that stays empty forever has a
different cause: [the window opens and stays empty](#the-window-opens-and-stays-empty-with-nothing-in-the-log).

If coloring the gap is not enough, `HideUntilReady` on the window keeps the whole window off screen until the page has
loaded, so an empty one never appears. It shows the window when that load finishes — or after `ReadyTimeoutMs`, if it never
does: [API.md](API.md#windows).

## The window opens and stays empty, with nothing in the log

No Microsoft Edge WebView2 Runtime installed — that is the browser component every window renders in, and Windows does not
always include it. Install it, or point at a fixed-version folder you ship with `BrowserExecutableFolder` during
`BlazorWebViewInitializing` — [distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution).

## F12 and F5 do nothing

In release builds that is the design: DevTools and browser accelerator keys are off, because they would otherwise take keys the application handles. They come back in
Debug through `services.AddBlazorWebViewDeveloperTools()`, which this package maps onto the WebView2 user-agent settings that
open DevTools and re-enable the reload keys.

## Two windows need different browser settings

Set them per window in `BlazorWebViewInitializing` — `e.Settings` is already a copy belonging to that view, so editing it changes that
window alone:

```csharp
debugWindow.BlazorWebViewInitializing += (_, e) => e.Settings.IsZoomControlEnabled = true;
```

What you registered in dependency injection is the template every window copies; leave it as the shared starting point. Earlier builds
shared one mutable instance, so a change made for one window — including developer tools, which used to be written into that object —
appeared in every later window in the process. That no longer happens: developer tools are unlocked on each view's own copy.

## An iframe in my page shows nothing, a permission never asks, or a download does nothing

Since 1.2.0 all three are refused by default, and a desktop window has no address bar to explain the silence — check the
log, where each refusal is recorded (`FrameRefused`, `PermissionDenied`, `DownloadCancelled`). To open one:

```csharp
builder.Services.AddWin32BlazorWebViewAot(settings =>
{
    settings.AllowedFrameOrigins.Add("https://example.com");   // frames from that origin load
    settings.AllowPermissions = true;                          // grants arrive without a prompt, so grant deliberately
    settings.AllowDownloads = true;                            // files may land on disk
});
```

Frames with no origin (`about:blank`, `data:`, a relative path) always pass. Defaults and their rules are in
[API.md](API.md#browser-settings).

## Mounting a second component at one selector throws `ArgumentException`

Intended. The selector is the handle `RemoveRootComponentAsync(selector)` uses, so two components under one name made
unmounting ambiguous: both mounted and only one could ever be removed. Keep one component per selector — nesting inside it
is what Blazor expects. Comparison rules, replacing a mounted component, and the `IComponent` check are in
[API.md](API.md#the-view).

## I need a Windows message this library doesn't expose

Two ways, depending on whether you own the window class:

- **Watching:** subscribe to `Win32Window.MessageReceived`. The handler gets `Message`, `WParam`, `LParam` and may claim the message by setting
  `Handled = true` with a `Result`.
- **Answering from your own subclass:** override `protected virtual bool TryHandleMessage(uint message, WPARAM wParam, LPARAM lParam, out LRESULT result)`
  and return `true` with the result Windows should receive.

Routing is: your override first, then `MessageReceived`, then `DefWindowProcW`. That covers `WM_HOTKEY`, `WM_COPYDATA`, tray-icon messages of
your own, `WM_DEVICECHANGE`, `WM_SETTINGCHANGE` and theme changes. Messages the browser consumes before the window sees them — typing into the
page, mouse wheel over it — reach neither.

## `StartWebViewAsync` never completes

It was awaited before `Run()`. Its continuations are COM callbacks delivered by this thread's message loop, so the pump has to be
running: ask for the start, then call `Run()` without awaiting it. A page that `Run()` starts for you cannot stall this way — that start begins on the window's first pass through the loop, with the pump already turning.

## A new window covers most of the screen

`Width` and `Height` were never assigned, so `CW_USEDEFAULT` reaches `CreateWindowExW` for both and Windows picks the size. Measured on a
3840 × 2160 display at 175 % scale, every window created that way came up 2880 × 1523 — three quarters of the screen width, whatever the frame style.
Set both before the first `Run()`, or change them later with `Resize(width, height)`:

```csharp
using var window = new BlazorWebViewWindow("My App") { Width = 900, Height = 600 };
```

## Two windows open almost on top of each other

With no origin given, Windows places the first window near the desktop's top-left corner and shifts each later one by about
25 DIP on both axes (+44 physical pixels at 175 % scale) with identical size, so they overlap except for that offset. The
shift continues from any `CW_USEDEFAULT` window already on the desktop rather than restarting per process. `Center()` moves
a window to the middle of its monitor's work area; `Move(x, y)` and the constructor's `rect` set an exact origin.

## Clicking a caption button also moves the window

The mousedown that hit the button reached the drag region too. Stop propagation on the button container, and start the drag only from the
title-bar handler — with `TryPostBeginDrag()` when that handler is a browser callback or an `[JSInvokable]` method (see the next entry),
`BeginDrag()` when it runs directly on the window's own thread.

## Dragging a page-drawn title bar freezes the window, or the page stops responding

`Win32Window.BeginDrag()` enters Windows' modal move loop and does not return until you release the button. Called from a
`WebMessageReceived` handler or an `[JSInvokable]` method, that loop runs *inside* the browser's callback: message delivery waits behind it,
so the page goes quiet for the length of the drag. Ask for the drag instead and it starts on the next turn of the pump:

```csharp
if (!window.TryPostBeginDrag())
{
    window.BeginDrag();   // this thread owns the window but pumps no queue
}
```

`BeginDragAsync(cancellationToken)` is the same thing with a task that completes when the loop ends. Double-clicking the bar still maximizes
or restores — that detection comes from Win32 facts inside `BeginDrag`, not from DOM click events, so posting it changes nothing.

## Closing one window quits the whole app, or a hidden window keeps the message loop running

`Run()` returns when the last live window of its thread is destroyed, so closing one of two windows leaves the application
running. Two cases are easy to miss: a window counts whether it is shown or only hidden, so a splash or helper window still
open when the main one closes keeps that loop running — set `QuitOnDestroy = false` on it. And if no close should end the
loop, because you pump messages yourself or decide when to stop, set `QuitOnDestroy = false` on every window and post
`WM_QUIT` when you mean it (`DirectN.Functions.PostQuitMessage(0)`).

## Closing or disposing a window does not end `Run()`

Work backwards from what ends the loop: the last live window of that thread being destroyed, on its own thread. So check, in order —

- another window is still alive on that thread (hidden ones count), see the entry above;
- `QuitOnDestroy` was set to `false`, which means this window never ends the loop;
- the disposal came from a foreign thread and that window's own thread never pumps again — nothing destroyed the HWND, so nothing
  requests that the loop stop. Pump it, or close the window on its own thread.

`Close()` is the usual route because it runs ordered teardown first; `Dispose()` is the shortcut for an owner that is throwing the
window away, and both end the loop the same way once the HWND is gone.

## Work posted after closing throws `Win32DispatcherException`

Expected. Once shutdown starts, queued work faults instead of hanging against a window that no longer pumps:
`Win32Window.Run()` completes this thread's queue when it returns, so anything posted after that fails immediately rather
than waiting behind a finished loop. If you run your own message loop, call `Win32MessageQueue.Complete()` when your
shutdown begins. Either way, cancel producers when the window reports `IsClosing`.

## Where does an exception from my component or my `InvokeAsync` go?

To the caller awaiting it. `Dispatcher.InvokeAsync` faults the task you were handed and nothing else happens, and a throw
inside a component follows Blazor's own path into an `ErrorBoundary` or the renderer's logging. `UnhandledException` is only
for failures that have no awaiter — work this package runs and drops, or a browser process that died.

The policy behind that event is `Win32MessageQueue.UnhandledExceptionPolicy`; its default ends the process with code
`0x80131623` in both build shapes. Options, the `Handled = true` escape and why `FailFast` is not the default are in
[API.md](API.md#unhandled-failures). Throws inside your own `Win32Window.On*` overrides are a different boundary.

## `DotNet.invokeMethod` throws "isn't supported"

It is (strictly)[https://learn.microsoft.com/en-us/aspnet/core/blazor/javascript-interoperability/call-dotnet-from-javascript?view=aspnetcore-10.0] supported only in Blazor WebAssembly. Use `DotNet.invokeMethodAsync` instead.

## I set an icon but the taskbar still shows the old one

Windows caches icons in two places — Explorer by file path, the taskbar by app user model ID — so a rebuilt exe can keep showing
the previous glyph. Run `ie4uinit.exe -show`, or restart Explorer, and pin the new build rather than an old copy of the same
path. The window's own title bar is never cached: if that one changed, the icon wiring is correct.

## Single-file publish lost my icon file

Loose files are not included in a single-file bundle — `WindowIcon.FromFile("app.ico")` cannot find what was never published. Name the
icon once via `Win32BlazorWebViewAotIcon` in the csproj: the build embeds it into the assembly, so `WindowIcon.FromApplication()`
resolves it in Debug, JIT, AOT and single-file alike. See [API.md](API.md#window-icons).

## How do I set a Content Security Policy?

In your own `index.html`, as in any other Blazor app: a `<meta http-equiv="Content-Security-Policy">` at the top of
`<head>`. The package sends no policy and needs no setting — your page is served verbatim, so the browser enforces what you
write. Start from `default-src 'self'; base-uri 'self'; object-src 'none'`, the line all six samples include. Then expect
what breaks on the web: inline `<script>` blocks and handlers need hashes or a file, inline `style="…"` attributes need
`style-src 'self' 'unsafe-inline'`, and code given as a string is refused — including `JS.InvokeAsync("eval", …)` from C#.
The verified recipe, why no `ws:` or `'unsafe-eval'` is needed, and the two protections a meta tag cannot express are in
[API.md](API.md#content-security-policy).

