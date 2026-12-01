/**
 * The page's one door into .NET.
 *
 * Two channels are in use in this sample, and this file wraps both so components never touch the raw objects:
 *
 * 1. `chrome.webview.postMessage` — fire-and-forget strings. TitleBar.tsx uses it for drag/minimize/maximize/close, which is all
 *    a window operation needs.
 * 2. `DotNet.invokeMethodAsync` — typed arguments in, a value back. That is what a React component wants: a promise it can await
 *    and put into state.
 *
 * For a call to arrive, three things have to line up: the host page loads `_framework/blazor.webview.js` (the build supplies that
 * file — see vite.config.ts), something calls `Blazor.start()` (below, once), and the call names the assembly that declares the
 * `[JSInvokable]` methods — DotNetBridge.cs in `Win32BlazorWebViewAot.React`.
 */

/** The assembly that declares the [JSInvokable] methods. A string, so a typo fails at runtime rather than at compile time. */
const ASSEMBLY = 'Win32BlazorWebViewAot.React';

/** Resolved once interop is up; every caller awaits it instead of racing page load against script load. */
const ready: Promise<void> = window.Blazor
	? window.Blazor.start().then(() => undefined)
	: Promise.reject(new Error('blazor.webview.js did not load — check that the build supplied _framework/blazor.webview.js'));

/** Call a [JSInvokable] static method on DotNetBridge and get its result back as a promise. */
export function callDotNet<T>(method: string, ...args: unknown[]): Promise<T> {
	const dotnet = window.DotNet;
	if (!dotnet) {
		return Promise.reject(new Error('window.DotNet is missing — blazor.webview.js did not load'));
	}

	return ready.then(() => dotnet.invokeMethodAsync<T>(ASSEMBLY, method, ...args));
}

/** True when the page is running inside a Win32BlazorWebViewAot window rather than a plain browser tab. */
export function hasNativeChannel(): boolean {
	return typeof window.chrome?.webview !== 'undefined';
}

/** Send one of the window-chrome messages Program.cs listens for on WebMessageReceived. */
export function sendWindowMessage(message: WindowMessage): void {
	window.chrome?.webview?.postMessage?.(message);
}

/** The strings Program.cs maps onto Win32Window operations. Keep in step with the switch in Program.cs. */
export type WindowMessage = 'win:drag' | 'win:minimize' | 'win:maximize' | 'win:close';
