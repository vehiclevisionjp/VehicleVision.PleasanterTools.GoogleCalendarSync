///<reference types="svelte" />
;
import { api } from '../lib/api';
import { errorText } from '../lib/errors';
import { dt, t } from '../lib/i18n/state.svelte';
import type { AuditEntry } from '../lib/types';
import Notice from './Notice.svelte';
function $$render() {

  
  
  
  
  

  let entries = $state<AuditEntry[]>([]);
  let loaded = $state(false);
  let error = $state('');
  let failedOnly = $state(false);

  async function load(): Promise<void> {
    const result = await api.audit(failedOnly);
    loaded = true;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    error = '';
    entries = result.value;
  }

  /** 詳細は `{"detail":"..."}` の中身だけを出す（壊れていれば出さない）。 */
  function detailOf(entry: AuditEntry): string {
    if (!entry.detailJson) {
      return '';
    }

    try {
      const value = (JSON.parse(entry.detailJson) as { detail?: unknown }).detail;
      return typeof value === 'string' ? value : '';
    } catch {
      return '';
    }
  }

  $effect(() => {
    void load();
  });
;
async () => {

 { svelteHTML.createElement("div", { "class":`page-head`,});
   { svelteHTML.createElement("h1", {});t('auditTitle'); }
   { svelteHTML.createElement("button", {     "type":`button`,"class":`btn`,"onclick":load,}); { svelteHTML.createElement("span", {   "class":`material-icons`,"aria-hidden":`true`,});  }t('refresh'); }
 }
 { svelteHTML.createElement("p", { "class":`muted`,});t('auditIntro'); }
 { svelteHTML.createElement("label", { "class":`check`,});
   { svelteHTML.createElement("input", {      "type":`checkbox`,"bind:checked":failedOnly,"onchange":load,});/*Ωignore_startΩ*/() => failedOnly = __sveltets_2_any(null);/*Ωignore_endΩ*/}
  t('auditFailedOnly');
 }
if(error){ { const $$_ecitoN0C = __sveltets_2_ensureComponent(Notice); new $$_ecitoN0C({ target: __sveltets_2_any(), props: {children:() => { return __sveltets_2_any(0); },}});error; Notice}}

 { svelteHTML.createElement("div", { "class":`card table-wrap`,});
  if(!loaded){
     { svelteHTML.createElement("p", { "class":`muted`,});t('loading'); }
  } else if (entries.length === 0){
     { svelteHTML.createElement("p", { "class":`muted`,});t('auditEmpty'); }
  }else{
     { svelteHTML.createElement("table", {});
       { svelteHTML.createElement("thead", {});
         { svelteHTML.createElement("tr", {});
           { svelteHTML.createElement("th", {});t('colWhen'); }
           { svelteHTML.createElement("th", {});t('colAction'); }
           { svelteHTML.createElement("th", {});t('colActor'); }
           { svelteHTML.createElement("th", {});t('colTarget'); }
           { svelteHTML.createElement("th", {});t('colResult'); }
           { svelteHTML.createElement("th", {});t('colDetail'); }
         }
       }
       { svelteHTML.createElement("tbody", {});
            for(let entry of __sveltets_2_ensureArray(entries)){let index = 1;index;
           { svelteHTML.createElement("tr", {});
             { svelteHTML.createElement("td", {});dt(entry.occurredAt); }
             { svelteHTML.createElement("td", { "class":`mono`,});entry.action; }
             { svelteHTML.createElement("td", { "class":`mono`,});entry.actorLoginId ?? ''; }
             { svelteHTML.createElement("td", { "class":`mono`,});entry.targetType ?? '';entry.targetId ? ` ${entry.targetId}` : ''; }
             { svelteHTML.createElement("td", {}); { svelteHTML.createElement("span", { "class":`badge ${entry.succeeded ? 'ok' : 'bad'}`,});entry.succeeded ? t('resultOk') : t('resultFailed'); } }
             { svelteHTML.createElement("td", { "class":`small muted`,});detailOf(entry); }
           }
        }
       }
     }
  }
 }
};
return { props: {} as Record<string, never>, exports: {}, bindings: __sveltets_$$bindings(''), slots: {}, events: {} }}
const AuditLogList__SvelteComponent_ = __sveltets_2_fn_component($$render());
/*Ωignore_startΩ*/type AuditLogList__SvelteComponent_ = ReturnType<typeof AuditLogList__SvelteComponent_>;
/*Ωignore_endΩ*/export default AuditLogList__SvelteComponent_;