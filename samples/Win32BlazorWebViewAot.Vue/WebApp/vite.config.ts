import { defineConfig, type Plugin } from 'vite';
// The one piece of configuration the React sample does not have: Vite's core handles .ts, but a single-file component (.vue) needs
// this plugin to split its <template>, <script> and <style> blocks and compile the template into render functions.
import vue from '@vitejs/plugin-vue';

/**
 * The tag for Blazor's client script, written into the built page rather than kept in the source.
 *
 * `_framework/blazor.webview.js` is not an npm package and is not a file this project owns — the Win32BlazorWebViewAot build
 * supplies it (see `Win32BlazorWebViewAot.targets`). Left in the source HTML, Vite would treat that path as an import to resolve
 * and fail the bundle. So `index.html` carries a `<!-- blazor.webview -->` placeholder and this plugin swaps it for the real tag
 * after bundling, which is also when `autostart="false"` matters: nothing starts itself, so `dotnet.ts` calls Blazor.start() once
 * and every call awaits that promise.
 *
 * In `npm run dev` the placeholder stays a comment. A plain browser tab then has no window.DotNet at all, and dotnet.ts rejects with
 * a clear message that App.vue writes into the readout instead of throwing over an undefined object.
 */
function blazorWebViewScript(): Plugin {
	return {
		name: 'win32-blazor-webview-script',
		transformIndexHtml(html) {
			return html.replace(
				'<!-- blazor.webview -->',
				'<script src="_framework/blazor.webview.js" autostart="false"></script>',
			);
		},
	};
}

export default defineConfig({
	// Relative asset URLs, so the page works however the host maps its root — and from file:// while checking markup.
	base: './',

	build: {
		// The .NET project serves wwwroot/ as its site, so that is where the bundle belongs. It is generated output: see
		// .gitignore, and Win32BlazorWebViewAot.Vue.csproj's NpmBuild target, which runs this on a dotnet build.
		outDir: '../wwwroot',

		// Vite refuses to empty a directory outside its own project root unless told to in as many words. The folder holds
		// nothing but this bundle — the library puts _framework/ in the build output, not here — so stale hashed assets from an
		// earlier build are the only thing an old index.html could otherwise pick up.
		emptyOutDir: true,

		// No source maps. Everything in wwwroot ships — the library embeds the whole folder into a single-file publish — so a map
		// here would add about 1 MB to the exe and then be served to the page as if it were content. Debug against the real thing
		// with `npm run dev`, which serves unbundled source with hot reload, or pass --sourcemap for one build when you need a map
		// inside the window.
		sourcemap: false,
	},

	plugins: [vue(), blazorWebViewScript()],
});
