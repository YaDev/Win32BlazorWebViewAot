/**
 * Fallback type for a single-file component import.
 *
 * `npm run build` checks this project with vue-tsc, which reads `.vue` files directly and gives an import like `./App.vue` its real
 * prop types — resolving the actual file beats a wildcard declaration here, so nothing is weakened under the build. This exists for
 * everything else that speaks plain TypeScript: an editor without Vue language support, or a bare `npx tsc`, which would otherwise
 * report "Cannot find module './App.vue'" against code that builds fine.
 *
 * It has to be its own file with no top-level import or export of anything: inside a module, TypeScript stops treating
 * `declare module '*.vue'` as an ambient declaration, which is why it does not live in env.d.ts next to the window typings.
 */
declare module '*.vue' {
	import type { DefineComponent } from 'vue';

	const component: DefineComponent<{}, {}, any>;
	export default component;
}
