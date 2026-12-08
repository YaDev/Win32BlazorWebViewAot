# `HideUntilReady` — keep a window off screen until its page has loaded

Design note, 2026-12-07. Small change. Approach chosen by the owner: reveal on `NavigationCompleted`, no application hook in v1.

## Intent and why

A window built by this package appears as soon as `Run()` is called. The browser then needs time — create the
controller, navigate, load scripts. When a page pulls a large JavaScript bundle or boots WebAssembly, that gap is seconds
long, and what sits on screen for those seconds is an empty window in the background color added in v1.2.

Color hides the white flash. It does not hide emptiness. The goal here is one flag that keeps the window off screen until
the page has actually loaded, so a user never sees a window with nothing in it:

```csharp
using var window = new BlazorWebViewWindow("Editor")
{
    HideUntilReady = true,
};
return window.Run();
```

## Goals

- One property on the two view-hosting window types. No call required from the application.
- The reveal happens when the page's load has finished — `NavigationCompleted`, which Microsoft defines as raised when
  the web view "has completely loaded (`body.onload` has been raised) or loading stopped with error".
- A window always appears. A failed navigation reveals it, and a timeout reveals it if no navigation ever completes.
- The message loop runs normally while hidden, so startup is not delayed by hiding.

## Non-goals

- Application-defined readiness (a `NotifyContentReady()` call). Deferred: additive later, and nothing here blocks it.
- A splash screen, progress bar, or spinner page.
- Re-hiding on later navigations — an F5 reload does not blank the window again.
- Changing what `HideUntilFirstPaint` does; the two flags stay independent.

## Anti-goals

- A window that never shows because a page hung. The timeout and the failure path exist to prevent exactly this.
- An API where forgetting one call means a blank or missing window.

## Constraints

- Native AOT: no reflection-based plumbing.
- The browser controller is apartment-affine; visibility changes happen on the window's own thread.
- Existing behavior stays: `Run()` shows its window unless `Hide()` was the last visibility call (scenarios 58 and 59).
- Documentation voice rules for this repository: impersonal, no second person outside `docs/FAQ.md`, added prose lines
  at or below 124 columns.

## What was measured first (throwaway spike, Html sample)

The open question was whether document-lifecycle events arrive at all while a window is hidden — Chromium stops producing
frames for windows the desktop compositor is not drawing, which would have ruled out any frame-based signal. A temporary
patch hid the sample's window before `Run()` and logged each event:

```text
+0ms    main entered (window hidden)
+531ms  handlers wired
+656ms  ContentLoading
+687ms  DOMContentLoaded
+718ms  NavigationCompleted success=True
+734ms  Show() called, IsVisible=True
```

Frame sampling on the same run: no window until +2139 ms, then the backdrop color, then page content at +2340 ms. Three
conclusions:

1. Document events arrive while hidden — they are not frame-based, so `NavigationCompleted` is a usable release signal.
2. Calling `Show()` from inside that handler works and needs no extra dispatch.
3. Roughly 200 ms passes between showing and sampled content pixels, which the v1.2 backdrop covers. The two features
   compose: hiding until ready removes most of the gap, the color handles what is left.

## Approaches considered

| Approach | What it trades off | Result |
| --- | --- | --- |
| Reveal on `DOMContentLoaded` | Earliest signal; fires when the initial HTML is parsed, before subresources finish — a page with a large bundle still has nothing drawn at that moment | Not chosen as the default. Kept in mind if revealing sooner matters more than revealing loaded |
| Reveal on `NavigationCompleted` | Raised after `body.onload`, so declared scripts and styles are in; document-based, so it arrives while hidden (measured above). Does not wait for WebAssembly boot or first component render | **Chosen.** Best available automatic definition of "the page is there" |
| Reveal on the existing paint signal (`win:first-paint`, double `requestAnimationFrame`) | Means a real frame was produced, but frames stop while a window is hidden, so it can only ever release through its timeout in this position | Ruled out for hiding; stays as-is for `HideUntilFirstPaint` |
| Application signals readiness (`NotifyContentReady()`) | Exact — only the application knows when WebAssembly has booted and content exists — but every app must remember the call | Deferred to a later release, on the owner's call |

## Decided shape

- **Members.** `public bool HideUntilReady { get; set; }` and `public int ReadyTimeoutMs { get; set; } = 5000;` on
  `BlazorWebViewWindow` and `BorderlessBlazorWebViewWindow`. They belong to the pair because the flag needs both halves:
  it watches the view's navigation and changes the window's visibility. A plain `Win32Window` has no page, so it gets
  neither member. Set before `Run()`; a later change is ignored until the next run.
- **Waiting.** When the flag is set and nothing has shown the window by hand, `Run()` skips its own show step and starts
  watching. The page starts exactly as it does today for a hidden window (scenario 59).
- **Reveal.** One reveal per run, from whichever of these comes first: `NavigationCompleted` (whether or not
  `IsSuccess`), the `ReadyTimeoutMs` timer, or an application `Show()`. After that the flag has done its work and visibility
  belongs to the application.
- **Failure paths.** A navigation that completes with `IsSuccess == false` reveals the window — a page that failed is still
  better than no window at all. A view whose start fails outright also reveals it, so an error state is visible rather than
  absent.
- **Interaction with `HideUntilFirstPaint`.** Independent and complementary: this flag decides when the *window* appears,
  that one decides whether the browser's visual is shown before its first frame. Both on by default means a window appears
  once content exists, painted or nearly so.

## Left to the builder

- Private naming and where the watch state lives (window field versus a small helper).
- Whether `ReadyTimeoutMs` also gets a DIP-style sibling — no, unless asked.
- Lifetime scenario numbers for: reveal on load while hidden, timeout reveal, application `Show()` winning the race, and a
  failed navigation still revealing. Each needs the same care as scenarios 90 to 93: read visibility from Windows
  (`IsWindowVisible`), keep `"10b …"` last in the list.
- Log wording for a reveal that came from the timeout rather than from load.
