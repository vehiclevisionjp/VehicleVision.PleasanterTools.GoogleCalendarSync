///<reference types="svelte" />
;
import { api } from '../lib/api';
import { errorText } from '../lib/errors';
import { t } from '../lib/i18n/state.svelte';
import LanguageSelect from './LanguageSelect.svelte';
import Notice from './Notice.svelte';

;type $$ComponentProps =  { ondone: () => void };function $$render() {

  
  
  
  
  

  let { ondone }:/*Ωignore_startΩ*/$$ComponentProps/*Ωignore_endΩ*/ = $props();

  let setupToken = $state('');
  let loginId = $state('');
  let password = $state('');
  let busy = $state(false);
  let error = $state('');

  async function submit(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    busy = true;
    error = '';
    const result = await api.setup(setupToken, loginId.trim(), password);
    busy = false;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    // 合言葉・パスワードを画面に残さない
    setupToken = '';
    password = '';
    ondone();
  }
;
async () => {

 { svelteHTML.createElement("div", { "class":`auth-wrap`,});
   { svelteHTML.createElement("div", { "class":`card auth-card`,});
     { svelteHTML.createElement("div", { "class":`page-head`,});
       { svelteHTML.createElement("h1", {});t('setupTitle'); }
       { const $$_tceleSegaugnaL3C = __sveltets_2_ensureComponent(LanguageSelect); new $$_tceleSegaugnaL3C({ target: __sveltets_2_any(), props: {}});}
     }
     { svelteHTML.createElement("p", {});t('setupIntro'); }
    if(error){ { const $$_ecitoN2C = __sveltets_2_ensureComponent(Notice); new $$_ecitoN2C({ target: __sveltets_2_any(), props: {children:() => { return __sveltets_2_any(0); },}});error; Notice}}
     { svelteHTML.createElement("form", { "onsubmit":submit,});
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":`setup-token`,});t('setupToken'); }
         { svelteHTML.createElement("input", {        "id":`setup-token`,"type":`password`,"autocomplete":`off`,"required":true,"bind:value":setupToken,});/*Ωignore_startΩ*/() => setupToken = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         { svelteHTML.createElement("p", { "class":`hint`,});t('setupTokenHint'); }
       }
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":`setup-id`,});t('loginId'); }
         { svelteHTML.createElement("input", {          "id":`setup-id`,"type":`text`,"autocomplete":`username`,"required":true,"maxlength":64,"bind:value":loginId,});/*Ωignore_startΩ*/() => loginId = __sveltets_2_any(null);/*Ωignore_endΩ*/}
       }
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":`setup-pw`,});t('password'); }
         { svelteHTML.createElement("input", {            "id":`setup-pw`,"type":`password`,"autocomplete":`new-password`,"required":true,"minlength":12,"maxlength":128,"bind:value":password,});/*Ωignore_startΩ*/() => password = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         { svelteHTML.createElement("p", { "class":`hint`,});t('passwordHint'); }
       }
       { svelteHTML.createElement("button", {     "class":`btn primary`,"type":`submit`,"disabled":busy,});t('setupSubmit'); }
     }
   }
 }
};
return { props: {} as any as $$ComponentProps, exports: {}, bindings: __sveltets_$$bindings(''), slots: {}, events: {} }}
const SetupPanel__SvelteComponent_ = __sveltets_2_fn_component($$render());
/*Ωignore_startΩ*/type SetupPanel__SvelteComponent_ = ReturnType<typeof SetupPanel__SvelteComponent_>;
/*Ωignore_endΩ*/export default SetupPanel__SvelteComponent_;