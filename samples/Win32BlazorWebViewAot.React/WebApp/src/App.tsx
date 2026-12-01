import { useCallback, useEffect, useRef, useState } from 'react';
import { callDotNet } from './dotnet.js';

/** What the page shows for one round trip with .NET. */
type LogEntry = { readonly id: number; readonly text: string };

/**
 * The sample's page: a React app running inside a borderless Win32BlazorWebViewAot window.
 *
 * Everything here is ordinary React — state, effects, events. The only part specific to this host is where a value comes from:
 * `callDotNet` awaits `[JSInvokable]` methods in DotNetBridge.cs, so the numbers below were produced by C#, not by the page.
 */
export function App() {
	const [clicks, setClicks] = useState(0);
	const [log, setLog] = useState<LogEntry[]>([]);
	const [titleDraft, setTitleDraft] = useState('');
	const nextId = useRef(1);

	const writeLine = useCallback((text: string) => {
		setLog((entries) => [...entries, { id: nextId.current++, text }]);
	}, []);

	/**
	 * Run a call and log either its answer or the failure — a page that only ever shows success proves nothing.
	 * The trailing comma on `<T,>` is required: inside a .tsx file a bare `<T>` parses as a JSX element.
	 */
	const askDotNet = useCallback(
		<T,>(request: Promise<T>, present: (value: T) => string) => {
			request.then((value) => writeLine(present(value))).catch((error: unknown) => writeLine(`JS -> .NET failed: ${error}`));
		},
		[writeLine],
	);

	// Handshake on mount: one awaited call proves the path works end to end before anyone clicks. Each method also logs on the
	// .NET side, so "a line appeared in the page" and "C# actually ran" stay two separate confirmations.
	useEffect(() => {
		askDotNet(callDotNet<string[]>('GetRuntimeFactsAsync'), (facts) => `.NET is up — ${facts[0]}`);
	}, [askDotNet]);

	return (
		<div className="scroll-container">
			<main className="page">
				<h1>React in a borderless Win32 window</h1>
				<p className="lede">
					Vite builds this app into <code>wwwroot/</code>, and the same host that serves Blazor serves it: no server, no
					circuit, just files read by WebView2. The bar above is drawn here, in JSX, and drives the native window through{' '}
					<code>chrome.webview.postMessage</code>.
				</p>

				<div className="row">
					<button
						className="primary"
						onClick={() => {
							setClicks((count) => count + 1);
						}}
					>
						Clicked {clicks} time{clicks === 1 ? '' : 's'}
					</button>
					<button onClick={() => askDotNet(Promise.resolve(`${window.innerWidth}x${window.innerHeight}`), (size) => `viewport ${size}, dpr ${window.devicePixelRatio}`)}>
						Read viewport
					</button>
					<a className="link" href="https://react.dev" target="_blank">
						React docs (external browser)
					</a>
				</div>

				<h2>Call into .NET</h2>
				<p className="lede">
					These buttons use <code>DotNet.invokeMethodAsync</code> into <code>DotNetBridge.cs</code>, because they pass typed
					arguments and want a value back. Renaming the window is the clearest proof: the caption that comes back is what C#
					decided to set, and an empty title comes back as a refusal.
				</p>

				<div className="row">
					<button onClick={() => askDotNet(callDotNet<string>('GetMachineName'), (name) => `machine ${name}`)}>
						Machine name (plain value)
					</button>
					<button onClick={() => askDotNet(callDotNet<number>('SumAsync', 21, 21), (sum) => `21 + 21 = ${sum} (awaited; the clock kept ticking through the 250 ms delay)`)}>
						Sum 21 + 21 (arguments)
					</button>
					<button onClick={() => askDotNet(callDotNet<string[]>('GetRuntimeFactsAsync'), (facts) => facts.join('\n'))}>
						Runtime facts (several values)
					</button>
				</div>

				<div className="row">
					<input
						type="text"
						placeholder="New window title"
						size={24}
						value={titleDraft}
						onChange={(event) => setTitleDraft(event.target.value)}
					/>
					<button
						onClick={() =>
							askDotNet(
								callDotNet<string>('SetWindowTitleAsync', titleDraft),
								(applied) => `caption is now "${applied}" (asked for "${titleDraft}")`,
							)
						}
					>
						Rename window
					</button>
				</div>

				{log.length > 0 ? (
					<pre id="readout">
						{log.map((entry) => `${entry.text}\n`).join('')}
					</pre>
				) : null}

				<p className="fineprint">
					JS clock: <Clock /> — a ticking clock proves script is alive.
				</p>
			</main>
		</div>
	);
}

/** A clock in its own component so the one-second tick re-renders this subtree only, never the whole page. */
function Clock() {
	const [now, setNow] = useState(() => new Date().toLocaleTimeString());

	useEffect(() => {
		const timer = setInterval(() => setNow(new Date().toLocaleTimeString()), 1000);
		return () => clearInterval(timer);
	}, []);

	return <span>{now}</span>;
}
