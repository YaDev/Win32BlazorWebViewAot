<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import TitleBar from './TitleBar.vue';
import { callDotNet } from './dotnet';

/** The caption Windows shows in Alt+Tab and Explorer; the page's own bar renders the same string. */
const TITLE = 'Win32BlazorWebViewAot Vue Sample';
document.title = TITLE;

const clicks = ref(0);
const lines = ref<string[]>([]);
const titleDraft = ref('');
const clock = ref(new Date().toLocaleTimeString());

const readout = computed(() => `${lines.value.join('\n')}\n`);

function writeLine(text: string) {
	lines.value.push(text);
}

/** Run a call and log either its answer or the failure — a page that only ever shows success proves nothing. */
function askDotNet<T>(request: Promise<T>, present: (value: T) => string) {
	request.then((value) => writeLine(present(value))).catch((error: unknown) => writeLine(`JS -> .NET failed: ${error}`));
}

/*
 * These live in the script rather than inline in the template on purpose. A Vue template compiles its expressions against the
 * component instance, and only a short list of globals (Math, Date, JSON…) is reachable from there — so `window` or `Promise`
 * written inside a template is not the browser object but a lookup on the instance, which vue-tsc rejects.
 */
function readViewport() {
	askDotNet(
		Promise.resolve(`${window.innerWidth}x${window.innerHeight}`),
		(size) => `viewport ${size}, dpr ${window.devicePixelRatio}`,
	);
}

/** The proof that this is a two-way channel: .NET sets the caption and reports what it actually settled on. */
function renameWindow() {
	const requested = titleDraft.value;
	askDotNet(
		callDotNet<string>('SetWindowTitleAsync', requested),
		(applied) => `caption is now "${applied}" (asked for "${requested}")`,
	);
}

// Handshake on mount: one awaited call proves the path works end to end before anyone clicks. Each method also logs on the .NET
// side, so "a line appeared in the page" and "C# actually ran" stay two separate confirmations.
onMounted(() => {
	askDotNet(callDotNet<string[]>('GetRuntimeFactsAsync'), (facts) => `.NET is up — ${facts[0]}`);

	// A one-second tick that re-renders only the clock's own text node: Vue tracks dependencies per binding, so this sample needs
	// no equivalent of React's separate Clock component to keep the rest of the page still.
	const timer = setInterval(() => (clock.value = new Date().toLocaleTimeString()), 1000);
	onBeforeUnmount(() => clearInterval(timer));
});
</script>

<template>
	<TitleBar :title="TITLE" />

	<div class="scroll-container">
		<main class="page">
			<h1>Vue in a borderless Win32 window</h1>
			<p class="lede">
				Vite builds this app into <code>wwwroot/</code>, and the same host that serves Blazor serves it: no server, no circuit,
				just files read by WebView2. The bar above is drawn here, in a single-file component, and drives the native window
				through <code>chrome.webview.postMessage</code>.
			</p>

			<div class="row">
				<button class="primary" @click="clicks++">Clicked {{ clicks }} time{{ clicks === 1 ? '' : 's' }}</button>
				<button @click="readViewport">Read viewport</button>
				<a class="link" href="https://vuejs.org" target="_blank">Vue docs (external browser)</a>
			</div>

			<h2>Call into .NET</h2>
			<p class="lede">
				These buttons use <code>DotNet.invokeMethodAsync</code> into <code>DotNetBridge.cs</code>, because they pass typed
				arguments and want a value back. Renaming the window is the clearest proof: the caption that comes back is what C#
				decided to set, and an empty title comes back as a refusal.
			</p>

			<div class="row">
				<button @click="askDotNet(callDotNet<string>('GetMachineName'), (name) => `machine ${name}`)">
					Machine name (plain value)
				</button>
				<button @click="askDotNet(callDotNet<number>('SumAsync', 21, 21), (sum) => `21 + 21 = ${sum} (awaited; the clock kept ticking through the 250 ms delay)`)">
					Sum 21 + 21 (arguments)
				</button>
				<button @click="askDotNet(callDotNet<string[]>('GetRuntimeFactsAsync'), (facts) => facts.join('\n'))">
					Runtime facts (several values)
				</button>
			</div>

			<div class="row">
				<input v-model="titleDraft" type="text" placeholder="New window title" size="24" />
				<button @click="renameWindow">Rename window</button>
			</div>

			<pre v-if="lines.length" id="readout">{{ readout }}</pre>

			<p class="fineprint">JS clock: <span>{{ clock }}</span> — a ticking clock proves script is alive.</p>
		</main>
	</div>
</template>
