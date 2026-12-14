///<reference types="svelte" />
;
import { api } from '../lib/api';
import { errorText } from '../lib/errors';
import { t } from '../lib/i18n/state.svelte';
import type { Me } from '../lib/types';
import LanguageSelect from './LanguageSelect.svelte';
import Notice from './Notice.svelte';

;type $$ComponentProps =  { notice?: string; onsignedin: (me: Me) => void };function $$render() {

  
  
  
  
  
  

  let { notice = '', onsignedin }:/*Ωignore_startΩ*/$$ComponentProps/*Ωignore_endΩ*/ = $props();

  let loginId = $state('');
  let password = $state('');
  let busy = $state(false);
  let error = $state('');

  async function submit(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    busy = true;
    error = '';
    const login = await api.login(loginId.trim(), password);
    busy = false;
    if (!login.ok) {
      // ID が無い・パスワードが違う・無効・ロック中は、外へ同じ応答（理由を伝えない）
      error = login.status === 401 ? t('loginFailed') : errorText(login);
      return;
    }

    password = '';
    onsignedin(login.value);
  }
;
async () => {

 { svelteHTML.createElement("div", { "class":`auth-wrap`,});
   { svelteHTML.createElement("div", { "class":`card auth-card`,});
     { svelteHTML.createElement("div", { "class":`page-head`,});
       { svelteHTML.createElement("h1", {});t('loginTitle'); }
       { const $$_tceleSegaugnaL3C = __sveltets_2_ensureComponent(LanguageSelect); new $$_tceleSegaugnaL3C({ target: __sveltets_2_any(), props: {}});}
     }
    if(notice){ { const $$_ecitoN2C = __sveltets_2_ensureComponent(Notice); new $$_ecitoN2C({ target: __sveltets_2_any(), props: { children:() => { return __sveltets_2_any(0); },"kind":`ok`,}});notice; Notice}}
    if(error){ { const $$_ecitoN2C = __sveltets_2_ensureComponent(Notice); new $$_ecitoN2C({ target: __sveltets_2_any(), props: {children:() => { return __sveltets_2_any(0); },}});error; Notice}}
     { svelteHTML.createElement("form", { "onsubmit":submit,});
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":`login-id`,});t('loginId'); }
         { svelteHTML.createElement("input", {          "id":`login-id`,"type":`text`,"autocomplete":`username`,"required":true,"maxlength":64,"bind:value":loginId,});/*Ωignore_startΩ*/() => loginId = __sveltets_2_any(null);/*Ωignore_endΩ*/}
       }
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":`login-pw`,});t('password'); }
         { svelteHTML.createElement("input", {        "id":`login-pw`,"type":`password`,"autocomplete":`current-password`,"required":true,"bind:value":password,});/*Ωignore_startΩ*/() => password = __sveltets_2_any(null);/*Ωignore_endΩ*/}
       }
       { svelteHTML.createElement("button", {     "class":`btn primary`,"type":`submit`,"disabled":busy,});t('loginSubmit'); }
     }
   }
 }
};
return { props: {} as any as $$ComponentProps, exports: {}, bindings: __sveltets_$$bindings(''), slots: {}, events: {} }}
const LoginPanel__SvelteComponent_ = __sveltets_2_fn_component($$render());
/*Ωignore_startΩ*/type LoginPanel__SvelteComponent_ = ReturnType<typeof LoginPanel__SvelteComponent_>;
/*Ωignore_endΩ*/export default LoginPanel__SvelteComponent_;