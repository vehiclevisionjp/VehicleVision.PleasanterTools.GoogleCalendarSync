///<reference types="svelte" />
;
import { untrack } from 'svelte';
import { api } from '../lib/api';
import { emptyForm, formFrom, toSettings } from '../lib/configForm';
import { errorText } from '../lib/errors';
import { ALLDAY_LABELS, DELETE_LABELS, DETECTION_LABELS, DIRECTION_LABELS, RECURRENCE_LABELS, WRITEBACK_LABELS } from '../lib/i18n/labels';
import { t } from '../lib/i18n/state.svelte';
import type { ConfigView } from '../lib/types';
import Modal from './Modal.svelte';
import Notice from './Notice.svelte';

;type $$ComponentProps =  { view: ConfigView | null; onclose: () => void; onchanged: () => void };function $$render() {

  
  
  
  
  
  
  
  
  

  let { view, onclose, onchanged }:/*Ωignore_startΩ*/$$ComponentProps/*Ωignore_endΩ*/ = $props();

  // 開いた時点の値で始める（編集中に親の値が変わっても、入力途中の内容を上書きしない）
  const initial = untrack(() => view);
  const isNew = initial === null;
  let form = $state(initial === null ? emptyForm() : formFrom(initial));
  let googleKey = $state('');
  let apiKey = $state('');
  let apiKeyHint = $state(initial?.pleasanterApiKeyHint ?? null);
  let hasGoogle = $state(initial?.hasGoogleCredential ?? false);
  let hasApiKey = $state(initial?.hasPleasanterApiKey ?? false);
  let busy = $state(false);
  let error = $state('');
  let message = $state('');

  async function save(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    busy = true;
    error = '';
    message = '';
    const settings = toSettings(form);
    const result = isNew
      ? await api.createConfig(settings, googleKey.trim() === '' ? null : googleKey, apiKey === '' ? null : apiKey)
      : await api.updateConfig(settings.id, settings);
    busy = false;
    // 認証情報を画面に残さない
    if (isNew) {
      googleKey = '';
      apiKey = '';
    }

    if (!result.ok) {
      error = errorText(result);
      return;
    }

    onchanged();
    if (isNew) {
      onclose();
      return;
    }

    message = t('saved');
  }

  async function saveCredentials(): Promise<void> {
    busy = true;
    error = '';
    message = '';
    const result = await api.setConfigCredentials(form.id, googleKey.trim() === '' ? null : googleKey, apiKey === '' ? null : apiKey);
    busy = false;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    hasGoogle = hasGoogle || googleKey.trim() !== '';
    hasApiKey = hasApiKey || apiKey !== '';
    apiKeyHint = null;
    googleKey = '';
    apiKey = '';
    message = t('credentialsSaved');
    onchanged();
  }

  const id = (name: string): string => `cfg-${name}`;
;
async () => {

 { const $$_ladoM0C = __sveltets_2_ensureComponent(Modal); new $$_ladoM0C({ target: __sveltets_2_any(), props: {   children:() => { return __sveltets_2_any(0); },"title":isNew ? t('editorNewTitle') : t('editorEditTitle', { id: form.id }),"wide":true,onclose,}});
  if(error){ { const $$_ecitoN1C = __sveltets_2_ensureComponent(Notice); new $$_ecitoN1C({ target: __sveltets_2_any(), props: {children:() => { return __sveltets_2_any(0); },}});error; Notice}}
  if(message){ { const $$_ecitoN1C = __sveltets_2_ensureComponent(Notice); new $$_ecitoN1C({ target: __sveltets_2_any(), props: { children:() => { return __sveltets_2_any(0); },"kind":`ok`,}});message; Notice}}
   { svelteHTML.createElement("form", { "onsubmit":save,});
     { svelteHTML.createElement("div", { "class":`grid`,});
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":id('id'),});t('fId'); }
         { svelteHTML.createElement("input", {          "id":id('id'),"type":`text`,"required":true,"maxlength":64,"disabled":!isNew,"bind:value":form.id,});/*Ωignore_startΩ*/() => form.id = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         { svelteHTML.createElement("p", { "class":`hint`,});isNew ? t('fIdHint') : t('fixedAfterCreate'); }
       }
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":id('site'),});t('fSiteId'); }
         { svelteHTML.createElement("input", {          "id":id('site'),"type":`text`,"inputmode":`numeric`,"required":true,"disabled":!isNew,"bind:value":form.siteId,});/*Ωignore_startΩ*/() => form.siteId = __sveltets_2_any(null);/*Ωignore_endΩ*/}
        if(!isNew){ { svelteHTML.createElement("p", { "class":`hint`,});t('fixedAfterCreate'); }}
       }
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":id('cal'),});t('fCalendarId'); }
         { svelteHTML.createElement("input", {        "id":id('cal'),"type":`text`,"required":true,"disabled":!isNew,"bind:value":form.googleCalendarId,});/*Ωignore_startΩ*/() => form.googleCalendarId = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         { svelteHTML.createElement("p", { "class":`hint`,});isNew ? t('fCalendarIdHint') : t('fixedAfterCreate'); }
       }
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":id('tz'),});t('fTimeZone'); }
         { svelteHTML.createElement("input", {      "id":id('tz'),"type":`text`,"required":true,"bind:value":form.apiKeyUserTimeZoneId,});/*Ωignore_startΩ*/() => form.apiKeyUserTimeZoneId = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         { svelteHTML.createElement("p", { "class":`hint`,});t('fTimeZoneHint'); }
       }
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":id('dir'),});t('fDirection'); }
         { svelteHTML.createElement("select", {   "id":id('dir'),"bind:value":form.direction,});/*Ωignore_startΩ*/() => form.direction = __sveltets_2_any(null);/*Ωignore_endΩ*/
             for(let [value, key] of __sveltets_2_ensureArray(Object.entries(DIRECTION_LABELS))){value; { svelteHTML.createElement("option", {value,});t(key); }}
         }
       }
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":id('allday'),});t('fAllDay'); }
         { svelteHTML.createElement("select", {   "id":id('allday'),"bind:value":form.allDay,});/*Ωignore_startΩ*/() => form.allDay = __sveltets_2_any(null);/*Ωignore_endΩ*/
             for(let [value, key] of __sveltets_2_ensureArray(Object.entries(ALLDAY_LABELS))){value; { svelteHTML.createElement("option", {value,});t(key); }}
         }
       }
     }

     { svelteHTML.createElement("fieldset", {});
       { svelteHTML.createElement("legend", {});t('fDetection'); }
       { svelteHTML.createElement("div", { "class":`grid`,});
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('det'),});t('fDetection'); }
           { svelteHTML.createElement("select", {   "id":id('det'),"bind:value":form.detectionMode,});/*Ωignore_startΩ*/() => form.detectionMode = __sveltets_2_any(null);/*Ωignore_endΩ*/
               for(let [value, key] of __sveltets_2_ensureArray(Object.entries(DETECTION_LABELS))){value; { svelteHTML.createElement("option", {value,});t(key); }}
           }
         }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('interval'),});t('fInterval'); }
           { svelteHTML.createElement("input", {        "id":id('interval'),"type":`text`,"inputmode":`numeric`,"required":true,"bind:value":form.intervalSeconds,});/*Ωignore_startΩ*/() => form.intervalSeconds = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         }
       }
     }

     { svelteHTML.createElement("fieldset", {});
       { svelteHTML.createElement("legend", {});t('fRecurrence'); }
       { svelteHTML.createElement("div", { "class":`grid`,});
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('rec'),});t('fRecurrence'); }
           { svelteHTML.createElement("select", {   "id":id('rec'),"bind:value":form.recurrenceMode,});/*Ωignore_startΩ*/() => form.recurrenceMode = __sveltets_2_any(null);/*Ωignore_endΩ*/
               for(let [value, key] of __sveltets_2_ensureArray(Object.entries(RECURRENCE_LABELS))){value; { svelteHTML.createElement("option", {value,});t(key); }}
           }
         }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('wb'),});t('fWriteBack'); }
           { svelteHTML.createElement("select", {   "id":id('wb'),"bind:value":form.writeBack,});/*Ωignore_startΩ*/() => form.writeBack = __sveltets_2_any(null);/*Ωignore_endΩ*/
               for(let [value, key] of __sveltets_2_ensureArray(Object.entries(WRITEBACK_LABELS))){value; { svelteHTML.createElement("option", {value,});t(key); }}
           }
         }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('past'),});t('fWindowPast'); }
           { svelteHTML.createElement("input", {        "id":id('past'),"type":`text`,"inputmode":`numeric`,"required":true,"bind:value":form.windowPastDays,});/*Ωignore_startΩ*/() => form.windowPastDays = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('future'),});t('fWindowFuture'); }
           { svelteHTML.createElement("input", {        "id":id('future'),"type":`text`,"inputmode":`numeric`,"required":true,"bind:value":form.windowFutureDays,});/*Ωignore_startΩ*/() => form.windowFutureDays = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         }
       }
     }

     { svelteHTML.createElement("fieldset", {});
       { svelteHTML.createElement("legend", {});t('fDelete'); }
       { svelteHTML.createElement("div", { "class":`grid`,});
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('del'),});t('fDelete'); }
           { svelteHTML.createElement("select", {   "id":id('del'),"bind:value":form.delete,});/*Ωignore_startΩ*/() => form.delete = __sveltets_2_any(null);/*Ωignore_endΩ*/
               for(let [value, key] of __sveltets_2_ensureArray(Object.entries(DELETE_LABELS))){value; { svelteHTML.createElement("option", {value,});t(key); }}
           }
         }
        if(form.delete === 'logical'){
           { svelteHTML.createElement("div", { "class":`field`,});
             { svelteHTML.createElement("label", { "for":id('lcol'),});t('fLogicalColumn'); }
             { svelteHTML.createElement("input", {      "id":id('lcol'),"type":`text`,"required":true,"bind:value":form.logicalColumn,});/*Ωignore_startΩ*/() => form.logicalColumn = __sveltets_2_any(null);/*Ωignore_endΩ*/}
           }
           { svelteHTML.createElement("div", { "class":`field`,});
             { svelteHTML.createElement("label", { "for":id('lval'),});t('fLogicalValue'); }
             { svelteHTML.createElement("input", {      "id":id('lval'),"type":`text`,"required":true,"bind:value":form.logicalValue,});/*Ωignore_startΩ*/() => form.logicalValue = __sveltets_2_any(null);/*Ωignore_endΩ*/}
           }
        }
       }
     }

     { svelteHTML.createElement("fieldset", {});
       { svelteHTML.createElement("legend", {});t('mappingTitle'); }
       { svelteHTML.createElement("div", { "class":`grid`,});
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('from'),});t('fMapFrom'); }
           { svelteHTML.createElement("input", {      "id":id('from'),"type":`text`,"required":true,"bind:value":form.from,});/*Ωignore_startΩ*/() => form.from = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('to'),});t('fMapTo'); }
           { svelteHTML.createElement("input", {      "id":id('to'),"type":`text`,"required":true,"bind:value":form.to,});/*Ωignore_startΩ*/() => form.to = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('title'),});t('fMapTitle'); }
           { svelteHTML.createElement("input", {      "id":id('title'),"type":`text`,"required":true,"bind:value":form.title,});/*Ωignore_startΩ*/() => form.title = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('desc'),});t('fMapDescription');  { svelteHTML.createElement("span", { "class":`muted small`,}); t('optional');  } }
           { svelteHTML.createElement("input", {      "id":id('desc'),"type":`text`,"bind:value":form.description,});/*Ωignore_startΩ*/() => form.description = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('loc'),});t('fMapLocation');  { svelteHTML.createElement("span", { "class":`muted small`,}); t('optional');  } }
           { svelteHTML.createElement("input", {      "id":id('loc'),"type":`text`,"bind:value":form.location,});/*Ωignore_startΩ*/() => form.location = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('rid'),});t('fMapRecurring');  { svelteHTML.createElement("span", { "class":`muted small`,}); t('optional');  } }
           { svelteHTML.createElement("input", {      "id":id('rid'),"type":`text`,"bind:value":form.recurringEventId,});/*Ωignore_startΩ*/() => form.recurringEventId = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         }
       }
     }

    if(isNew){
       { svelteHTML.createElement("fieldset", {});
         { svelteHTML.createElement("legend", {});t('credentialsTitle'); }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('gkey'),});t('fGoogleKey');  { svelteHTML.createElement("span", { "class":`muted small`,}); t('optional');  } }
           { svelteHTML.createElement("textarea", {         "id":id('gkey'),"rows":5,"autocomplete":`off`,"spellcheck":`false`,"bind:value":googleKey,});/*Ωignore_startΩ*/() => googleKey = __sveltets_2_any(null);/*Ωignore_endΩ*/ }
           { svelteHTML.createElement("p", { "class":`hint`,});t('fGoogleKeyHint'); }
         }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('apikey'),});t('fApiKey');  { svelteHTML.createElement("span", { "class":`muted small`,}); t('optional');  } }
           { svelteHTML.createElement("input", {        "id":id('apikey'),"type":`password`,"autocomplete":`off`,"bind:value":apiKey,});/*Ωignore_startΩ*/() => apiKey = __sveltets_2_any(null);/*Ωignore_endΩ*/}
           { svelteHTML.createElement("p", { "class":`hint`,});t('fApiKeyHint'); }
         }
       }
    }

     { svelteHTML.createElement("div", { "class":`dialog-actions`,});
       { svelteHTML.createElement("button", {     "type":`button`,"class":`btn`,"onclick":onclose,});t('close'); }
       { svelteHTML.createElement("button", {     "type":`submit`,"class":`btn primary`,"disabled":busy,});isNew ? t('create') : t('save'); }
     }
   }

  if(!isNew){
     { svelteHTML.createElement("form", {   "onsubmit":(event) => {
        event.preventDefault();
        void saveCredentials();
      },});
       { svelteHTML.createElement("fieldset", {});
         { svelteHTML.createElement("legend", {});t('credentialsTitle'); }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('gkey2'),});t('fGoogleKey'); }
           { svelteHTML.createElement("textarea", {         "id":id('gkey2'),"rows":4,"autocomplete":`off`,"spellcheck":`false`,"bind:value":googleKey,});/*Ωignore_startΩ*/() => googleKey = __sveltets_2_any(null);/*Ωignore_endΩ*/ }
           { svelteHTML.createElement("p", { "class":`hint`,});hasGoogle ? `${t('credentialRegistered')} — ${t('credentialKeepBlank')}` : t('fGoogleKeyHint'); }
         }
         { svelteHTML.createElement("div", { "class":`field`,});
           { svelteHTML.createElement("label", { "for":id('apikey2'),});t('fApiKey'); }
           { svelteHTML.createElement("input", {        "id":id('apikey2'),"type":`password`,"autocomplete":`off`,"bind:value":apiKey,});/*Ωignore_startΩ*/() => apiKey = __sveltets_2_any(null);/*Ωignore_endΩ*/}
           { svelteHTML.createElement("p", { "class":`hint`,});
            hasApiKey
              ? `${apiKeyHint ? t('credentialRegisteredHint', { hint: apiKeyHint }) : t('credentialRegistered')} — ${t('credentialKeepBlank')}`
              : t('fApiKeyHint');
           }
         }
         { svelteHTML.createElement("button", {     "type":`submit`,"class":`btn`,"disabled":busy || (googleKey.trim() === '' && apiKey === ''),});t('credentialsSave'); }
       }
     }
  }
 Modal}
};
return { props: {} as any as $$ComponentProps, exports: {}, bindings: __sveltets_$$bindings(''), slots: {}, events: {} }}
const ConfigEditor__SvelteComponent_ = __sveltets_2_fn_component($$render());
/*Ωignore_startΩ*/type ConfigEditor__SvelteComponent_ = ReturnType<typeof ConfigEditor__SvelteComponent_>;
/*Ωignore_endΩ*/export default ConfigEditor__SvelteComponent_;