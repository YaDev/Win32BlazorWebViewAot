<script setup lang="ts">
import { sendWindowMessage } from './dotnet';

defineProps<{ title: string }>();

/**
 * Three rules carried over from the plain HTML sample (see its `wwwroot/js/app.js`), each of which is a bug if missed:
 *
 * - Pressing the bar sends `win:drag` on **mousedown**, not click. Program.cs hands the pointer to Windows' native move loop, and
 *   that only tracks correctly while the button is still down.
 * - There is no double-click handler. Once the pointer goes native, the DOM never completes a click pair; `Win32Window.BeginDrag`
 *   re-detects the double-click from Win32 facts and maximizes or restores itself.
 * - The caption buttons stop mousedown from bubbling, so pressing one clicks instead of starting a drag.
 */
function onDragStart(event: MouseEvent) {
	if (event.button === 0) {
		sendWindowMessage('win:drag');
	}
}
</script>

<template>
	<header id="titlebar" @mousedown="onDragStart">
		<span class="title">{{ title }}</span>
		<div class="caption-buttons" @mousedown.stop>
			<button class="caption" aria-label="Minimize" @click="sendWindowMessage('win:minimize')">
				&#x1F5D5;
			</button>
			<button class="caption" aria-label="Maximize or restore" @click="sendWindowMessage('win:maximize')">
				&#x25A1;
			</button>
			<button class="caption close" aria-label="Close" @click="sendWindowMessage('win:close')">
				&#x2715;
			</button>
		</div>
	</header>
</template>
