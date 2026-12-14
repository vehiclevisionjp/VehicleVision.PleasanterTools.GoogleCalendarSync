///<reference types="svelte" />
;
import { chooseLanguage, language, t } from '../lib/i18n/state.svelte';
import { LANGUAGES, LANGUAGE_NAMES, type Language } from '../lib/i18n/messages';
function $$render() {

  
  
;
async () => {

  { svelteHTML.createElement("select", {        "class":`lang`,"aria-label":t('language'),"value":language(),"onchange":(e) => chooseLanguage(e.currentTarget.value as Language),});
     for(let code of __sveltets_2_ensureArray(LANGUAGES)){code;
     { svelteHTML.createElement("option", { "value":code,});LANGUAGE_NAMES[code]; }
  }
 }
};
return { props: {} as Record<string, never>, exports: {}, bindings: "", slots: {}, events: {} }}
const LanguageSelect__SvelteComponent_ = __sveltets_2_isomorphic_component(__sveltets_2_with_any_event($$render()));
/*Ωignore_startΩ*/type LanguageSelect__SvelteComponent_ = InstanceType<typeof LanguageSelect__SvelteComponent_>;
/*Ωignore_endΩ*/export default LanguageSelect__SvelteComponent_;