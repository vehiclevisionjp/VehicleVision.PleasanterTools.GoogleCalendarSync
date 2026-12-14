///<reference types="svelte" />
;
import type { Snippet } from 'svelte';
import { t } from '../lib/i18n/state.svelte';

;type $$ComponentProps =  { title: string; wide?: boolean; danger?: boolean; onclose: () => void; children: Snippet };function $$render() {

  
  

  let {
    title,
    wide = false,
    danger = false,
    onclose,
    children,
  }:/*Ωignore_startΩ*/$$ComponentProps/*Ωignore_endΩ*/ = $props();

  let dialog: HTMLDialogElement | undefined = $state();

  // 表示したら、モーダルとして開く（フォーカスの閉じ込め・Esc は <dialog> が行う）
  $effect(() => {
    if (dialog && !dialog.open) {dialog.showModal();}
  });
;
async () => {

 { const $$_dialog0 = svelteHTML.createElement("dialog", {      "aria-labelledby":`modal-title`,"onclose":onclose,});dialog = $$_dialog0;wide;danger;
   { svelteHTML.createElement("h2", { "id":`modal-title`,});title; }
  ;__sveltets_2_ensureSnippet(children());
   { svelteHTML.createElement("span", { "class":`visually-hidden`,});t('close'); }
 }
};
return { props: {} as any as $$ComponentProps, exports: {}, bindings: __sveltets_$$bindings(''), slots: {}, events: {} }}
const Modal__SvelteComponent_ = __sveltets_2_fn_component($$render());
/*Ωignore_startΩ*/type Modal__SvelteComponent_ = ReturnType<typeof Modal__SvelteComponent_>;
/*Ωignore_endΩ*/export default Modal__SvelteComponent_;