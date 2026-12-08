# `HideUntilReady` Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give the two view-hosting window types a `HideUntilReady` flag that keeps the window off screen until its page has finished loading, so nobody sees an empty window.

**Architecture:** The browser's own `NavigationCompleted` event is the release signal: `WebView2AotBlazorManager` raises it as an internal signal, `BlazorWebView` forwards it, and `BlazorWebViewWindow` turns it (or a timeout, or a failed start) into one `Show()` call. `Win32Window` gains two protected extension points so the window subclass can skip `Run()`'s show step and hear every visibility change — no new public surface on the base class.

**Tech Stack:** C# / .NET 10 (`net10.0-windows10.0.19041.0`), Native AOT, WebView2Aot COM bindings, DirectN P/Invoke, xUnit unit tests plus a console lifetime harness.

**Spec:** `docs/superpowers/specs/2026-12-07-hide-until-ready-design.md`

## Global Constraints

- Target framework `net10.0-windows10.0.19041.0`; Native AOT — no reflection-based plumbing (no `dynamic`, no serialization, no `MethodInfo.Invoke`).
- The browser controller is apartment-affine: visibility changes happen on the window's own thread; a pool timer reaches it by posting onto that thread's `Win32MessageQueue`.
- Existing behavior stays: `Run()` shows its window unless `Hide()` was the last visibility call (`Win32Window.ShouldShowAtRun(bool, bool)` keeps its name and signature — unit tests in `tests/Win32BlazorWebViewAot.UnitTests/Win32WindowTests.cs` pin it).
- New members are exactly `public bool HideUntilReady { get; set; }` (default `false`) and `public int ReadyTimeoutMs { get; set; } = 5000;`, on the view-hosting windows only. A plain `Win32Window` gets neither.
- One reveal per run, from whichever comes first: navigation finished (`IsSuccess` true **or** false), a failed start, the `ReadyTimeoutMs` timer, or any application visibility call. After that the flag does nothing and later navigations never re-hide.
- `ReadyTimeoutMs <= 0` means no timeout (same convention as `FirstPaintTimeoutMs`).
- Independent of `HideUntilFirstPaint`; do not change what that flag or its gate does.
- Docs voice: impersonal, no anthropomorphism, American English, junior-readable, no second person outside `docs/FAQ.md`; added prose lines at or below 124 columns.
- In `tests/Win32BlazorWebViewAot.LifetimeTests/Program.cs`, the entry `"10b Work posted to a closed queue faults instead of hanging"` stays the last item in the scenario list.

## Review Focus

These are the cases no single task's happy-path test covers; each line names the owning task, and that task carries a step pinning it.

1. **A page that never finishes loading** (huge bundle, hung script) → the window still appears when `ReadyTimeoutMs` expires, not after it has sat off screen for the life of the process. — Task 3, scenario 97.
2. **A navigation that fails** (unreachable address, blocked document) → the window appears anyway; a visible error page beats no window at all, so the `IsSuccess` value must not gate the reveal. — Task 3, scenario 100.
3. **A start that throws before any navigation exists** (missing host page, browser creation failure) → the window appears anyway. — Task 3, scenario 99.
4. **The application takes over visibility while the flag is set** (`Show()` early, or `Hide()` on purpose), and a reload after the reveal → its call wins immediately and neither a later navigation nor the timer contradicts it; the watch is one-shot, so a second `NavigationCompleted` cannot re-show what was hidden. — Task 1 (hook fires in both directions), Task 3, scenario 98.
5. **A hidden window whose events arrive while nothing is drawn** → document-lifecycle events still reach managed code when the HWND is invisible (measured in the spec's spike); if that ever stopped being true, only the timer would reveal, so both paths must exist rather than one. — Task 2, scenario 95 proves delivery while hidden; Task 3 keeps the timer as the fallback.

---

### Task 1: `Win32Window` hands its show step and its visibility changes to subclasses

Today `Run()` decides on its own whether to show (`Win32BlazorWebViewAot/Window/Win32Window.cs:418`) and nothing tells a subclass that visibility changed. Both are needed before any flag can hold a window back.

**Files:**
- Modify: `Win32BlazorWebViewAot/Window/Win32Window.cs` (`Show()` ~L350, `Hide()` ~L368, `Run()` L412-431)
- Test: `tests/Win32BlazorWebViewAot.LifetimeTests/Scenarios.Visibility.cs`, registered in `tests/Win32BlazorWebViewAot.LifetimeTests/Program.cs`

**Interfaces:**
- Consumes: nothing new.
- Produces (both `protected virtual`, on `Win32Window`):
  - `bool ShowWindowAtRun()` — default body `ShouldShowAtRun(_showAtRun, IsVisible)`; called from `Run()` in place of the static call. Returning `false` means "do not show at Run".
  - `void OnVisibilityChanged(bool isVisible)` — invoked as the last statement of `Show()` with `true` and of `Hide()` with `false`. Base implementation is empty.

- [ ] **Step 1: Write the failing scenario** `94 A subclass decides the show step and hears every visibility change` in `Scenarios.Visibility.cs`, following the shape of `StartingViewWaitsForFirstPaint` (same file, L629): an STA worker thread creates a private `sealed class VisibilityProbeWindow : Win32Window` that overrides both new members into captured lists, then runs the loop; the test thread reads visibility with `Functions.IsWindowVisible(window.Handle)` and posts work with `queue.TryPost`.
  - With `ShowWindowAtRun()` returning `false`, assert: it was consulted exactly once by `Run()`, and Windows still reports the window hidden after `Pump.For(TimeSpan.FromSeconds(3))`.
  - Then post `window.Show()`; assert `OnVisibilityChanged(true)` was recorded and `IsWindowVisible` is true.
  - Then post `window.Hide()`; assert `OnVisibilityChanged(false)` was recorded and `IsWindowVisible` is false — so the hook reports both directions, not just showing.
  - Register it after `"93 An early window is covered by its own backdrop"` in `Program.cs`, keeping `"10b …"` last.

- [ ] **Step 2: Run it to verify it fails**

Run: `dotnet build tests/Win32BlazorWebViewAot.LifetimeTests -c Debug`
Expected: build error CS0115 — `no suitable method found to override` for both new members.

- [ ] **Step 3: Implement the two extension points in `Win32Window.cs`**

Add `protected virtual bool ShowWindowAtRun() => ShouldShowAtRun(_showAtRun, IsVisible);` next to the existing static (L437), and call it from `Run()` (`if (ShowWindowAtRun()) { Show(); }`). Add `protected virtual void OnVisibilityChanged(bool isVisible) { }` and invoke it after `_composition?.SetWindowVisible(...)` in `Show()` and in `Hide()`. Keep the static `ShouldShowAtRun(bool, bool)` untouched — it stays the rule the default body uses. Extend the XML docs of `Run()` by one sentence: a subclass can refuse that show step, see `ShowWindowAtRun`.

- [ ] **Step 4: Run the scenario and the unit tests**

Run: `dotnet build tests/Win32BlazorWebViewAot.LifetimeTests -c Debug` then, from `tests/Win32BlazorWebViewAot.LifetimeTests/bin/Debug/net10.0-windows10.0.19041.0`, `./Win32BlazorWebViewAot.LifetimeTests.exe 1500 --only "subclass decides" > <repo>/.tmp/t1.log 2>&1` and grep `^(PASS|FAIL)`.
Run: `dotnet test tests/Win32BlazorWebViewAot.UnitTests -c Debug`
Expected: scenario prints `PASS`; unit tests still all pass (the four `ShouldShowAtRun_*` facts included).

- [ ] **Step 5: Commit**

```bash
git add Win32BlazorWebViewAot/Window/Win32Window.cs tests/Win32BlazorWebViewAot.LifetimeTests
git commit -m "Add: a show step and a visibility hook for window subclasses"
```

---

### Task 2: The view reports that its page finished loading, or that starting failed

The reveal needs two facts the view does not currently publish: a navigation ended (with or without success) and a start gave up. Both stay internal — the application keeps no new event to handle.

**Files:**
- Modify: `Win32BlazorWebViewAot/WebView/WebView2AotBlazorManager.cs` (event subscriptions L184-209, internal events near L477)
- Modify: `Win32BlazorWebViewAot/BlazorWebView.cs` (`StartAttemptAsync` catch ~L368-380, internal members area near `IsPaintGated` L284)
- Test: `tests/Win32BlazorWebViewAot.LifetimeTests/Scenarios.Visibility.cs`, registered in `Program.cs`

**Interfaces:**
- Consumes: `CoreWebView2Events.NavigationCompleted` (already available on the registration object the manager creates at L184); `ICoreWebView2NavigationCompletedEventArgs.IsSuccess`.
- Produces:
  - On `WebView2AotBlazorManager`: `internal event Action<bool>? NavigationFinished;` — raised from the `NavigationCompleted` handler with `eventArgs.IsSuccess`, once per navigation, and not raised after disposal (guard on `_isDisposed` like `OnWebMessageReceived` does).
  - On `BlazorWebView`: `internal event Action<bool>? NavigationFinished;` (forwarded verbatim) and `internal event Action? StartFailed;` (raised in `StartAttemptAsync`'s `catch`, before teardown and rethrow, so a start that never reached navigation still reports).

- [ ] **Step 1: Write the failing scenario** `95 A hidden window's page still reports its load finished`: worker thread creates a `BlazorWebViewWindow`, `Configure(window.View, services, delay)`, subscribes `window.View.NavigationFinished += (_, isSuccess) => finished = isSuccess;` **before** `window.Hide()`, then `Run()`. Assert: `finished` becomes non-null within 60 s (the event is delivered although nothing was shown), its value is `true`, and at the moment it arrives `Functions.IsWindowVisible(window.Handle)` is still false — proving delivery does not depend on frames being drawn.

- [ ] **Step 2: Run it to verify it fails**

Run: `dotnet build tests/Win32BlazorWebViewAot.LifetimeTests -c Debug`
Expected: build error CS1061 — `'BlazorWebView' does not contain a definition for 'NavigationFinished'`.

- [ ] **Step 3: Raise the signal in the manager**

Subscribe `_webViewEvents.NavigationCompleted += OnNavigationCompleted;` beside the other subscriptions (L184-209) and add `private void OnNavigationCompleted(object? sender, ICoreWebView2NavigationCompletedEventArgs eventArgs)` that returns early when `_isDisposed`, then raises `NavigationFinished?.Invoke(eventArgs.IsSuccess)`. Declare the event next to `internal event Action<BrowserProcessFailedEventArgs>? BrowserProcessFailed;` (L477) with a comment in the same voice: the view turns this into its own signal, nothing here decides policy. Read only `IsSuccess` — `HttpStatusCode` lives on `ICoreWebView2NavigationCompletedEventArgs2` and is not needed.

- [ ] **Step 4: Forward it from the view and add the start-failure signal**

In `BlazorWebView`, declare the two internal events; subscribe `manager.NavigationFinished += HandleNavigationFinished;` where `manager.BrowserProcessFailed += HandleBrowserProcessFailed;` already sits (L502) and unsubscribe in `ResetAfterFailedStartAsync` next to that existing `-=`. In `StartAttemptAsync`'s `catch`, raise `StartFailed?.Invoke();` before the teardown `await`. Both handlers run on the window's own thread — the browser raises its events there, so no dispatch is added.

- [ ] **Step 5: Run the scenario**

Run: build, then `./Win32BlazorWebViewAot.LifetimeTests.exe 1500 --only "still reports its load finished" > <repo>/.tmp/t2.log 2>&1` from the Debug output folder; grep `^(PASS|FAIL)`.
Expected: `PASS`.

- [ ] **Step 6: Commit**

```bash
git add Win32BlazorWebViewAot/WebView/WebView2AotBlazorManager.cs Win32BlazorWebViewAot/BlazorWebView.cs tests/Win32BlazorWebViewAot.LifetimeTests
git commit -m "Add: load-finished and start-failed signals from the view"
```

---

### Task 3: `HideUntilReady` and `ReadyTimeoutMs` on the view-hosting windows

This is the flag itself. `BorderlessBlazorWebViewWindow : BlazorWebViewWindow`, so implementing it once on `BlazorWebViewWindow` covers both types named in the spec.

**Files:**
- Modify: `Win32BlazorWebViewAot/BlazorWebViewWindow.cs` (members near `AutoStartWebView` L145, overrides near `OnConstructed` L152, `Dispose(bool)` L205)
- Test: `tests/Win32BlazorWebViewAot.LifetimeTests/Scenarios.Visibility.cs`, registered in `Program.cs`

**Interfaces:**
- Consumes (Task 1): `protected override bool ShowWindowAtRun()`, `protected override void OnVisibilityChanged(bool isVisible)`. Consumes (Task 2): `View.NavigationFinished` (`Action<bool>`), `View.StartFailed` (`Action`).
- Produces: `public bool HideUntilReady { get; set; }` (default `false`) and `public int ReadyTimeoutMs { get; set; } = 5000;` on both view-hosting window types. Read by Task 4's docs only.

Behavior to implement, in one private state field plus three small methods:
- `ShowWindowAtRun()` override: return `base.ShowWindowAtRun()` when `HideUntilReady` is `false`; when the base would not show (the application already chose visibility with `Hide()`, or the window is visible), return `false` and arm nothing; otherwise arm the watch and return `false`.
- Arming captures `Win32MessageQueue.Current` in a field, sets `_readyWatchArmed = true`, subscribes to `View.NavigationFinished` and `View.StartFailed` (subscribe once in the constructor is fine — the handlers do nothing while unarmed), and arms the timer by copying the shape of `BlazorWebView.ArmPaintTimeout` (`Task.Delay(ReadyTimeoutMs).ContinueWith(static (_, s) => ((BlazorWebViewWindow)s!).RevealFromTimer(), this, …, TaskScheduler.Default)`), returning early when `ReadyTimeoutMs <= 0`.
- Reveal: one private method that takes no argument, ignores the navigation's success value (both outcomes reveal), returns immediately unless `_readyWatchArmed`, clears the flag **before** calling `Show()`, and is a no-op when `IsDisposed`. The timer path posts it onto the captured queue with `TryPost` (a closed queue means the window is gone, so a `false` return is fine).
- `OnVisibilityChanged(bool)` override: clear `_readyWatchArmed`, then chain to `base`. Any visibility call by anyone ends the watch — including this reveal, which already cleared it.
- Unsubscribe both view handlers in `Dispose(bool)`.

- [ ] **Step 1: Write the failing scenarios** (same file and shape as Task 2's; each reads Windows with `Functions.IsWindowVisible(window.Handle)`):
  - `96 A hidden window appears when its page finishes loading` — `HideUntilReady = true`, `ReadyTimeoutMs = 60_000` so only a navigation can win, `window.Hide()` before `Run()`. Assert: hidden right after start-up, visible within 60 s.
  - `97 A wait with no page to load is ended by the timer` — `HideUntilReady = true`, `AutoStartWebView = false` (nothing can ever navigate), `ReadyTimeoutMs = 400`. Assert: hidden before the pump gets going, visible within 30 s.
  - `98 An application Show ends the wait and a later Hide stays hidden` — `HideUntilReady = true`, `ReadyTimeoutMs = 60_000`; post `window.Show()` from the test thread immediately after `Run()`. Assert: visible quickly, then post `window.Hide()` **after** waiting past load completion (wait for `View.NavigationFinished` or 10 s), and assert Windows still reports it hidden three seconds later — a finished navigation never re-shows what the application hid.
  - `99 A view whose start fails still reveals its window` — `HideUntilReady = true`, `ReadyTimeoutMs = 60_000`, `HostPage = "wwwroot/this-page-does-not-exist.html"` (so `HostPageLocator.Resolve` throws `FileNotFoundException` before the browser exists), and `window.View.UnhandledException += (_, e) => e.Handled = true;` so the auto-start failure is claimed instead of ending the process. Assert: visible within 60 s even though no navigation ever started.
  - `100 A navigation that fails still reveals its window` — `HideUntilReady = true`, `AutoStartWebView = false` (so the app's own page never navigates), `ReadyTimeoutMs = 60_000`. After `BlazorWebViewInitialized` fires, post onto the loop: `_ = window.View.WebView?.Navigate("https://this-host-does-not-exist.invalid/")` (the friendly wrapper returns an `HRESULT`; a reserved TLD means name resolution fails without a network). Assert: visible within 60 s, which only a completed-with-error navigation can have caused.
  - Register all five after `"95 …"`, keeping `"10b …"` last.

- [ ] **Step 2: Run them to verify they fail**

Run: `dotnet build tests/Win32BlazorWebViewAot.LifetimeTests -c Debug`
Expected: build error CS1061 on `HideUntilReady` / `ReadyTimeoutMs`.

- [ ] **Step 3: Implement the members and the watch in `BlazorWebViewWindow.cs`**

XML docs in the file's existing voice, naming the mechanism rather than a decision: `HideUntilReady` says the window appears when its page has finished loading or after `ReadyTimeoutMs`, whichever comes first, and that showing or hiding it by hand ends the wait; `ReadyTimeoutMs` says `0` or less removes the limit. Both are read at `Run()` time — note that in the doc so a later assignment is understood to be ignored until the next run.

- [ ] **Step 4: Run the five scenarios**

From `tests/Win32BlazorWebViewAot.LifetimeTests/bin/Debug/net10.0-windows10.0.19041.0`, run once per scenario with `--only` on a distinctive substring (`"appears when its page"`, `"no page to load"`, `"Show ends the wait"`, `"start fails still reveals"`, `"navigation that fails"`), redirecting to `.tmp/`.
Expected: five `PASS` lines, no `FAIL`. The last two are what prove the reveal does not depend on a successful load.

- [ ] **Step 5: Run the visibility and web-view groups for regressions**

Run the harness with `--only "visibility"`-style substrings that cover scenarios 58, 59 (last visibility call wins) and 90-93 (paint gate), plus `dotnet test tests/Win32BlazorWebViewAot.UnitTests -c Debug`.
Expected: all green — the flag changes nothing for an application that leaves it `false`.

- [ ] **Step 6: Commit**

```bash
git add Win32BlazorWebViewAot/BlazorWebViewWindow.cs tests/Win32BlazorWebViewAot.LifetimeTests
git commit -m "Add: HideUntilReady keeps a window off screen until its page loads"
```

---

### Task 4: Documentation for the flag, then the full verification pass

**Files:**
- Modify: `docs/API.md` (window-members table L235-241, the `Run()` row L30, and the `HideUntilFirstPaint` / `FirstPaintTimeoutMs` rows L222-223 if a cross-reference helps)
- Modify: `docs/CHANGELOG.md` (`Unreleased` → `### Added`)
- Optional: `docs/FAQ.md` — only if an answer already exists that the flag changes; otherwise no FAQ entry.

**Interfaces:**
- Consumes: Task 3's two public members, verbatim names.
- Produces: nothing code consumes.

- [ ] **Step 1: Update `docs/API.md`** — change "add two members of their own" to the new count and add one row per member in the existing table style: what it does, its default, that it sits on the window (not on `View`), that a navigation which fails still reveals, and that `0` or less removes the time limit. Add a pointer from the `Run()` row so the two ways of holding a window back (`Hide()` before `Run`, and this flag) are not confused with each other. Keep every added line at or below 124 columns and impersonal.

- [ ] **Step 2: Update `docs/CHANGELOG.md`** under `Unreleased` → `### Added`: one entry, short sentences, naming both window types and the default timeout. No second person.

- [ ] **Step 3: Verify the docs read correctly** — re-read the changed passages against the voice rules (no anthropomorphism, no `you`, terms explained inline) and check line lengths with e.g. `awk 'length > 124' docs/API.md docs/CHANGELOG.md` limited to added lines.
Expected: no over-long added lines, no second-person hits outside `docs/FAQ.md`.

- [ ] **Step 4: Full verification pass** (once for the whole feature, per the owner's cadence)

```bash
dotnet test tests/Win32BlazorWebViewAot.UnitTests -c Release
dotnet build tests/Win32BlazorWebViewAot.LifetimeTests -c Debug   # then run the exe with no --only filter
dotnet publish tests/Win32BlazorWebViewAot.LifetimeTests -c Release -p:PublishAot=true
# and run the published win-x64 exe from bin/Release/net10.0-windows10.0.19041.0/win-x64/publish
```
Expected: unit tests all pass; every lifetime scenario passes in JIT **and** in the AOT publish shape (redirect output to `.tmp/` and grep `^(PASS|FAIL)`).

- [ ] **Step 5: Commit, then hand the branch to the owner** — do not push or merge unprompted.

```bash
git add docs/API.md docs/CHANGELOG.md docs/superpowers
git commit -m "Docs: keeping a window off screen until its page loads"
```

---

## Notes for whoever executes this

- `docs/superpowers/**` is untracked on this branch; the spec and this plan get committed with Task 4's `git add docs/superpowers`.
- Scenario numbers are assigned in list order in `Program.cs`; if another branch has taken 94-100, renumber all seven and keep `"10b …"` last.
- The spike behind the design measured `NavigationCompleted` about 720 ms after `main`, arriving while the window was hidden — so scenario 96's 60 s wait is generous on purpose; a green run must not be able to come from the timer, which is why its timeout is raised.
