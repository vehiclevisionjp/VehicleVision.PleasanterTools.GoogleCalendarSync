///<reference types="svelte" />
;
import type { Snippet } from 'svelte';

;type $$ComponentProps =  { kind?: 'error' | 'ok' | 'warn'; children: Snippet };function $$render() {

  

  let { kind = 'error', children }:/*Ωignore_startΩ*/$$ComponentProps/*Ωignore_endΩ*/ = $props();
;
async () => {

 { svelteHTML.createElement("div", {   "class":`notice ${kind}`,"role":kind === 'error' ? 'alert' : 'status',});
  ;__sveltets_2_ensureSnippet(children());
 }
};
return { props: {} as any as $$ComponentProps, exports: {}, bindings: __sveltets_$$bindings(''), slots: {}, events: {} }}
const Notice__SvelteComponent_ = __sveltets_2_fn_component($$render());
/*Ωignore_startΩ*/type Notice__SvelteComponent_ = ReturnType<typeof Notice__SvelteComponent_>;
/*Ωignore_endΩ*/export default Notice__SvelteComponent_;