///<reference types="svelte" />
;
import { api } from '../lib/api';
import { errorText } from '../lib/errors';
import { ROLE_LABELS } from '../lib/i18n/labels';
import { t } from '../lib/i18n/state.svelte';
import type { Me } from '../lib/types';
import Notice from './Notice.svelte';

;type $$ComponentProps =  { me: Me };function $$render() {

  
  
  
  
  
  

  let { me }:/*Ωignore_startΩ*/$$ComponentProps/*Ωignore_endΩ*/ = $props();

  let current = $state('');
  let next = $state('');
  let busy = $state(false);
  let error = $state('');
  let message = $state('');

  async function submit(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    busy = true;
    error = '';
    message = '';
    const result = await api.changePassword(current, next);
    busy = false;
    current = '';
    next = '';
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    message = t('passwordChanged');
  }
;
async () => {

 { svelteHTML.createElement("div", { "class":`page-head`,}); { svelteHTML.createElement("h1", {});t('accountTitle'); } }
 { svelteHTML.createElement("p", {});t('accountSignedInAs', { loginId: me.loginId, role: t(ROLE_LABELS[me.role]) }); }

 { svelteHTML.createElement("div", { "class":`card`,});
   { svelteHTML.createElement("h2", {});t('changePassword'); }
  if(error){ { const $$_ecitoN1C = __sveltets_2_ensureComponent(Notice); new $$_ecitoN1C({ target: __sveltets_2_any(), props: {children:() => { return __sveltets_2_any(0); },}});error; Notice}}
  if(message){ { const $$_ecitoN1C = __sveltets_2_ensureComponent(Notice); new $$_ecitoN1C({ target: __sveltets_2_any(), props: { children:() => { return __sveltets_2_any(0); },"kind":`ok`,}});message; Notice}}
   { svelteHTML.createElement("form", { "onsubmit":submit,});
     { svelteHTML.createElement("div", { "class":`field`,});
       { svelteHTML.createElement("label", { "for":`acc-cur`,});t('currentPassword'); }
       { svelteHTML.createElement("input", {        "id":`acc-cur`,"type":`password`,"autocomplete":`current-password`,"required":true,"bind:value":current,});/*Ωignore_startΩ*/() => current = __sveltets_2_any(null);/*Ωignore_endΩ*/}
     }
     { svelteHTML.createElement("div", { "class":`field`,});
       { svelteHTML.createElement("label", { "for":`acc-new`,});t('newPassword'); }
       { svelteHTML.createElement("input", {            "id":`acc-new`,"type":`password`,"autocomplete":`new-password`,"required":true,"minlength":12,"maxlength":128,"bind:value":next,});/*Ωignore_startΩ*/() => next = __sveltets_2_any(null);/*Ωignore_endΩ*/}
       { svelteHTML.createElement("p", { "class":`hint`,});t('passwordHint'); }
     }
     { svelteHTML.createElement("button", {     "class":`btn primary`,"type":`submit`,"disabled":busy,});t('changePassword'); }
   }
 }
};
return { props: {} as any as $$ComponentProps, exports: {}, bindings: __sveltets_$$bindings(''), slots: {}, events: {} }}
const AccountPanel__SvelteComponent_ = __sveltets_2_fn_component($$render());
/*Ωignore_startΩ*/type AccountPanel__SvelteComponent_ = ReturnType<typeof AccountPanel__SvelteComponent_>;
/*Ωignore_endΩ*/export default AccountPanel__SvelteComponent_;