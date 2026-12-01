import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './App.js';
import { TitleBar } from './TitleBar.js';
import './app.css';

/** The caption Windows shows in Alt+Tab and Explorer; the page's own bar renders the same string. */
const TITLE = 'Win32BlazorWebViewAot React Sample';

document.title = TITLE;

const rootElement = document.getElementById('root');
if (!rootElement) {
	throw new Error('index.html has no <div id="root"> to mount into.');
}

createRoot(rootElement).render(
	<StrictMode>
		<TitleBar title={TITLE} />
		<App />
	</StrictMode>,
);
