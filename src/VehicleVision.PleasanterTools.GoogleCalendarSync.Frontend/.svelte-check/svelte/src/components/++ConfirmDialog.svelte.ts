///<reference types="svelte" />
;
import { t } from '../lib/i18n/state.svelte';
import Modal from './Modal.svelte';

;type $$ComponentProps =  { title: string; message: string; danger?: boolean; busy?: boolean; onconfirm: () => void; oncancel: () => void };function $$render() {

  
  

  let {
    title,
    message,
    danger = false,
    busy = false,
    onconfirm,
    oncancel,
  }:/*Ωignore_startΩ*/$$ComponentProps/*Ωignore_endΩ*/ = $props();
;
async () => {

 { const $$_ladoM0C = __sveltets_2_ensureComponent(Modal); new $$_ladoM0C({ target: __sveltets_2_any(), props: {   children:() => { return __sveltets_2_any(0); },title,danger,"onclose":oncancel,}});
   { svelteHTML.createElement("p", {});message; }
   { svelteHTML.createElement("div", { "class":`dialog-actions`,});
     { svelteHTML.createElement("button", {     "type":`button`,"class":`btn`,"onclick":oncancel,});t('cancel'); }
     { svelteHTML.createElement("button", {       "type":`button`,"class":`btn ${danger ? 'danger' : 'primary'}`,"disabled":busy,"onclick":onconfirm,});t('confirm'); }
   }
 Modal}
};
return { props: {} as any as $$ComponentProps, exports: {}, bindings: __sveltets_$$bindings(''), slots: {}, events: {} }}
const ConfirmDialog__SvelteComponent_ = __sveltets_2_fn_component($$render());
/*Ωignore_startΩ*/type ConfirmDialog__SvelteComponent_ = ReturnType<typeof ConfirmDialog__SvelteComponent_>;
/*Ωignore_endΩ*/export default ConfirmDialog__SvelteComponent_;