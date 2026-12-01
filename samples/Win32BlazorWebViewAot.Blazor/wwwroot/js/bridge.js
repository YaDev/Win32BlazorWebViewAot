// The other direction of interop: this file calls INTO .NET with no component and no IJSRuntime. The target is the
// [JSInvokable] GetAppInfo in DotNetBridge.cs, and the first argument names its assembly — a string, so a typo fails at runtime
// rather than at build. It has to be invokeMethodAsync: the synchronous DotNet.invokeMethod is Blazor WebAssembly only and throws
// "isn't supported" here, so even a plain string comes back as a promise.
//
// The listener is delegated because the button itself is rendered by Home.razor after startup, and its answers are kept in .NET
// state and rendered by Blazor — writing into the component's subtree from here would be wiped by the next render.
//
// This script lives in a file rather than inline because index.html sets a Content Security Policy of `default-src 'self'`, which
// is what a WebView app needs and nothing more: an inline <script> block would need its hash added to the policy, and a hash has to
// be recomputed every time the script changes.
document.addEventListener('click', (event) => {
	const assembly = 'Win32BlazorWebViewAot.Blazor';
	if (event.target.closest('#btn-bridge')) {
		DotNet.invokeMethodAsync(assembly, 'GetAppInfo')
			.catch((error) => DotNet.invokeMethodAsync(assembly, 'ReportBridgeFailure', String(error)));
	} else if (event.target.closest('#btn-icon')) {
		// Sets Win32Window.Icon from C# — watch the native caption and taskbar change on every click.
		DotNet.invokeMethodAsync(assembly, 'ToggleWindowIcon')
			.catch((error) => DotNet.invokeMethodAsync(assembly, 'ReportBridgeFailure', String(error)));
	}
});

// The other direction over the same boundary: named entry points for the Razor components' IJSRuntime calls, e.g.
// JS.InvokeAsync<string>("win32aotblazorSetTitle", …). They are functions with names rather than a string handed to `eval`,
// because evaluating a string is precisely what the page's Content Security Policy forbids — asking IJSRuntime for "eval" by
// name fails with an 'unsafe-eval' violation. Anything .NET wants to run in the browser lives here instead.
window.win32aotblazorSetTitle = (text) => {
	document.title = text;

	// Returning the value lets the readout show something that came back from the page rather than one C# invented.
	return document.title;
};

window.win32aotblazorReadViewport = () =>
	window.innerWidth + 'x' + window.innerHeight + ' at dpr ' + window.devicePixelRatio;
