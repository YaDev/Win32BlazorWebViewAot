import type { MouseEvent } from 'react';
import { sendWindowMessage } from './dotnet.js';

/**
 * The window's title bar, drawn by the page because this window is borderless.
 *
 * Three rules carried over from the plain HTML sample (see its `wwwroot/js/app.js`), each of which is a bug if missed:
 *
 * - Pressing the bar sends `win:drag` on **mousedown**, not click. Program.cs hands the pointer to Windows' native move loop,
 *   and that only tracks correctly while the button is still down.
 * - There is no double-click handler. Once the pointer goes native, the DOM never completes a click pair; `Win32Window.BeginDrag`
 *   re-detects the double-click from Win32 facts and maximizes or restores itself.
 * - The caption buttons stop mousedown from bubbling, so pressing one clicks instead of starting a drag.
 */
export function TitleBar({ title }: { title: string }) {
	const onDragStart = (event: MouseEvent<HTMLElement>) => {
		if (event.button === 0) {
			sendWindowMessage('win:drag');
		}
	};

	return (
		<header id="titlebar" onMouseDown={onDragStart}>
			<span className="title">{title}</span>
			<div className="caption-buttons" onMouseDown={(event) => event.stopPropagation()}>
				<button className="caption" aria-label="Minimize" onClick={() => sendWindowMessage('win:minimize')}>
					&#x1F5D5;
				</button>
				<button className="caption" aria-label="Maximize or restore" onClick={() => sendWindowMessage('win:maximize')}>
					&#x25A1;
				</button>
				<button className="caption close" aria-label="Close" onClick={() => sendWindowMessage('win:close')}>
					&#x2715;
				</button>
			</div>
		</header>
	);
}
