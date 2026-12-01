/// <reference types="vite/client" />

/**
 * Ambient typings for the two objects a Win32BlazorWebViewAot window puts on the page, plus WebView2's own channel.
 *
 * Same shape as the React sample's `env.d.ts`: everything is optional, because the same bundle runs in three situations — inside
 * our window with interop up, inside our window before `_framework/blazor.webview.js` has loaded, and in a plain browser tab opened
 * by `npm run dev`. TypeScript should let the code ask which one it is instead of pretending the objects are always there.
 */

interface DotNetCallSite {
	/**
	 * Call a `[JSInvokable]` static method and await its value. The synchronous `invokeMethod` is not implemented on this
	 * channel — it answers "isn't supported" — so even a plain `string` return arrives as a promise.
	 */
	invokeMethodAsync<T>(assemblyName: string, methodIdentifier: string, ...args: unknown[]): Promise<T>;
}

interface BlazorGlobal {
	/** Starts the messenger and attaches the page. The host page loads the script with `autostart="false"`, so something has to
	 *  call this — see `dotnet.ts`. */
	start(): Promise<void>;
}

interface WebView2Channel {
	/** Fire-and-forget JS → .NET messaging, received by `CoreWebView2Events.WebMessageReceived` in Program.cs. */
	postMessage?(message: string): void;
}

declare global {
	interface Window {
		DotNet?: DotNetCallSite;
		Blazor?: BlazorGlobal;
		chrome?: {
			webview?: WebView2Channel;
		};
	}
}

// The `*.vue` import fallback lives in shims-vue.d.ts, not here: this file ends with `export {}`, and TypeScript stops honouring
// wildcard ambient modules inside a module.

export {};
