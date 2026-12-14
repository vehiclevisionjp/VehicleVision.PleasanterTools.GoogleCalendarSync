///<reference types="svelte" />
;
import { api } from '../lib/api';
import { errorText } from '../lib/errors';
import { dt, t } from '../lib/i18n/state.svelte';
import type { ConfigView, Role } from '../lib/types';
import ConfigEditor from './ConfigEditor.svelte';
import ConfirmDialog from './ConfirmDialog.svelte';
import Notice from './Notice.svelte';

;type $$ComponentProps =  { role: Role };function $$render() {

  
  
  
  
  
  
  

  let { role }:/*Ωignore_startΩ*/$$ComponentProps/*Ωignore_endΩ*/ = $props();

  const canEdit = $derived(role === 'Administrator');

  let items = $state<ConfigView[]>([]);
  let loaded = $state(false);
  let error = $state('');
  let editing = $state<ConfigView | 'new' | null>(null);
  let confirm = $state<{ kind: 'delete' | 'disable'; item: ConfigView } | null>(null);
  let busy = $state(false);

  async function load(): Promise<void> {
    const result = await api.configs();
    loaded = true;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    error = '';
    items = result.value;
  }

  async function toggle(item: ConfigView): Promise<void> {
    if (item.isEnabled) {
      confirm = { kind: 'disable', item };
      return;
    }

    await setEnabled(item, true);
  }

  async function setEnabled(item: ConfigView, enabled: boolean): Promise<void> {
    busy = true;
    const result = await api.setConfigEnabled(item.settings.id, enabled);
    busy = false;
    confirm = null;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    await load();
  }

  async function remove(item: ConfigView): Promise<void> {
    busy = true;
    const result = await api.deleteConfig(item.settings.id);
    busy = false;
    confirm = null;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    await load();
  }

  function credentials(item: ConfigView): boolean {
    return item.hasGoogleCredential && item.hasPleasanterApiKey;
  }

  $effect(() => {
    void load();
  });
;
async () => {

 { svelteHTML.createElement("div", { "class":`page-head`,});
   { svelteHTML.createElement("h1", {});t('configsTitle'); }
   { svelteHTML.createElement("div", { "class":`toolbar`,});
     { svelteHTML.createElement("button", {     "type":`button`,"class":`btn`,"onclick":load,}); { svelteHTML.createElement("span", {   "class":`material-icons`,"aria-hidden":`true`,});  }t('refresh'); }
    if(canEdit){
       { svelteHTML.createElement("button", {     "type":`button`,"class":`btn primary`,"onclick":() => (editing = 'new'),}); { svelteHTML.createElement("span", {   "class":`material-icons`,"aria-hidden":`true`,});  }t('configNew'); }
    }
   }
 }
 { svelteHTML.createElement("p", { "class":`muted`,});t('configsIntro'); }
if(!canEdit){ { const $$_ecitoN0C = __sveltets_2_ensureComponent(Notice); new $$_ecitoN0C({ target: __sveltets_2_any(), props: { children:() => { return __sveltets_2_any(0); },"kind":`warn`,}});t('viewerNotice'); Notice}}
if(error){ { const $$_ecitoN0C = __sveltets_2_ensureComponent(Notice); new $$_ecitoN0C({ target: __sveltets_2_any(), props: {children:() => { return __sveltets_2_any(0); },}});error; Notice}}

 { svelteHTML.createElement("div", { "class":`card table-wrap`,});
  if(!loaded){
     { svelteHTML.createElement("p", { "class":`muted`,});t('loading'); }
  } else if (items.length === 0){
     { svelteHTML.createElement("p", { "class":`muted`,});t('configEmpty'); }
  }else{
     { svelteHTML.createElement("table", {});
       { svelteHTML.createElement("thead", {});
         { svelteHTML.createElement("tr", {});
           { svelteHTML.createElement("th", {});t('colId'); }
           { svelteHTML.createElement("th", {});t('colCalendar'); }
           { svelteHTML.createElement("th", {});t('colSite'); }
           { svelteHTML.createElement("th", {});t('colStatus'); }
           { svelteHTML.createElement("th", {});t('colLastSync'); }
           { svelteHTML.createElement("th", { "class":`num`,});t('colFailures'); }
           { svelteHTML.createElement("th", {});t('colCredentials'); }
          if(canEdit){ { svelteHTML.createElement("th", {});t('colActions'); }}
         }
       }
       { svelteHTML.createElement("tbody", {});
           for(let item of __sveltets_2_ensureArray(items)){item.settings.id;
           { svelteHTML.createElement("tr", {});
             { svelteHTML.createElement("td", { "class":`mono`,});item.settings.id; }
             { svelteHTML.createElement("td", { "class":`mono`,});item.settings.googleCalendarId; }
             { svelteHTML.createElement("td", { "class":`num`,});item.settings.siteId; }
             { svelteHTML.createElement("td", {});
               { svelteHTML.createElement("span", { "class":`badge ${item.isEnabled ? 'ok' : 'warn'}`,});item.isEnabled ? t('statusEnabled') : t('statusDisabled'); }
              if(item.state?.lastStatus === 'error'){
                 { svelteHTML.createElement("span", { "class":`badge bad`,});t('syncError'); }
              } else if (item.state?.lastStatus === 'ok'){
                 { svelteHTML.createElement("span", { "class":`badge ok`,});t('syncOk'); }
              }else{
                 { svelteHTML.createElement("span", { "class":`muted small`,});t('syncNever'); }
              }
              if(item.state?.lastMessage){ { svelteHTML.createElement("div", { "class":`small muted`,});item.state.lastMessage; }}
              if(item.watchChannel){ { svelteHTML.createElement("div", { "class":`small muted`,});t('channelExpires', { when: dt(item.watchChannel.expiresAt) }); }}
             }
             { svelteHTML.createElement("td", {});dt(item.state?.lastGoogleSyncAt ?? item.state?.lastPleasanterSyncAt); }
             { svelteHTML.createElement("td", { "class":`num`,});item.state?.consecutiveFailures ?? 0; }
             { svelteHTML.createElement("td", {});
               { svelteHTML.createElement("span", { "class":`badge ${credentials(item) ? 'ok' : 'bad'}`,});credentials(item) ? t('credentialsComplete') : t('credentialsMissing'); }
             }
            if(canEdit){
               { svelteHTML.createElement("td", { "class":`actions`,});
                 { svelteHTML.createElement("button", {     "type":`button`,"class":`btn small`,"onclick":() => (editing = item),});t('edit'); }
                 { svelteHTML.createElement("button", {       "type":`button`,"class":`btn small`,"disabled":busy,"onclick":() => toggle(item),});item.isEnabled ? t('disable') : t('enable'); }
                 { svelteHTML.createElement("button", {     "type":`button`,"class":`btn small danger`,"onclick":() => (confirm = { kind: 'delete', item }),});t('deleteConfig'); }
               }
            }
           }
        }
       }
     }
  }
 }

if(editing){
   { const $$_rotidEgifnoC0C = __sveltets_2_ensureComponent(ConfigEditor); new $$_rotidEgifnoC0C({ target: __sveltets_2_any(), props: {       "view":editing === 'new' ? null : editing,"onclose":() => (editing = null),"onchanged":() => {
      void load();
    },}});}
}

if(confirm){
  const target = confirm;
   { const $$_golaiDmrifnoC0C = __sveltets_2_ensureComponent(ConfirmDialog); new $$_golaiDmrifnoC0C({ target: __sveltets_2_any(), props: {            "title":target.kind === 'delete' ? t('deleteTitle') : t('disableTitle'),"message":target.kind === 'delete' ? t('deleteMessage', { id: target.item.settings.id }) : t('disableMessage', { id: target.item.settings.id }),"danger":target.kind === 'delete',busy,"oncancel":() => (confirm = null),"onconfirm":() => (target.kind === 'delete' ? remove(target.item) : setEnabled(target.item, false)),}});}
}
};
return { props: {} as any as $$ComponentProps, exports: {}, bindings: __sveltets_$$bindings(''), slots: {}, events: {} }}
const ConfigList__SvelteComponent_ = __sveltets_2_fn_component($$render());
/*Ωignore_startΩ*/type ConfigList__SvelteComponent_ = ReturnType<typeof ConfigList__SvelteComponent_>;
/*Ωignore_endΩ*/export default ConfigList__SvelteComponent_;