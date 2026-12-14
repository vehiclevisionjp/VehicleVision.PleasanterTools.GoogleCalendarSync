///<reference types="svelte" />
;
import { api } from './lib/api';
import { resolveLanguage, t } from './lib/i18n/state.svelte';
import type { MessageKey } from './lib/i18n/messages';
import type { Me } from './lib/types';
import AccountPanel from './components/AccountPanel.svelte';
import AuditLogList from './components/AuditLogList.svelte';
import ConfigList from './components/ConfigList.svelte';
import LanguageSelect from './components/LanguageSelect.svelte';
import LoginPanel from './components/LoginPanel.svelte';
import SetupPanel from './components/SetupPanel.svelte';
import UserList from './components/UserList.svelte';
function $$render() {

  
  
  
  
  
  
  
  
  
  
  

  type Phase = 'loading' | 'setup' | 'login' | 'app';
  type Tab = 'configs' | 'users' | 'audit' | 'account';

  const ROOT = '/admin';

  let phase = $state<Phase>('loading');
  let me = $state<Me | null>(null);
  let tab = $state<Tab>('configs');
  let notice = $state('');

  /** 画面の出し分けは役割で行う（サーバも同じ検査をする。画面は親切のため）。 */
  const TABS: { id: Tab; label: MessageKey; adminOnly: boolean }[] = [
    { id: 'configs', label: 'navConfigs', adminOnly: false },
    { id: 'users', label: 'navUsers', adminOnly: true },
    { id: 'audit', label: 'navAudit', adminOnly: true },
    { id: 'account', label: 'navAccount', adminOnly: false },
  ];

  const visibleTabs = $derived(TABS.filter((x) => !x.adminOnly || me?.role === 'Administrator'));

  function tabFromPath(): Tab {
    const segment = location.pathname.replace(/^\/admin\/?/, '').split('/')[0] ?? '';
    return TABS.find((x) => x.id === segment)?.id ?? 'configs';
  }

  function go(next: Tab): void {
    tab = next;
    history.pushState(null, '', next === 'configs' ? `${ROOT}/` : `${ROOT}/${next}`);
  }

  function enter(value: Me): void {
    me = value;
    const wanted = tabFromPath();
    tab = visibleTabs.some((x) => x.id === wanted) ? wanted : 'configs';
    phase = 'app';
  }

  async function boot(): Promise<void> {
    resolveLanguage();
    const status = await api.status();
    if (status.ok && status.value.needsSetup) {
      phase = 'setup';
      return;
    }

    const current = await api.me();
    if (current.ok) {
      enter(current.value);
      return;
    }

    phase = 'login';
  }

  /** 本文へ移動する。URL のハッシュは変えず、本文へフォーカスを移す。 */
  function skipToContent(event: Event): void {
    event.preventDefault();
    document.getElementById('main-content')?.focus();
  }

  async function signOut(): Promise<void> {
    await api.logout();
    me = null;
    notice = '';
    phase = 'login';
  }

  $effect(() => {
    void boot();
    const onPop = (): void => {
      if (phase === 'app') {
        tab = tabFromPath();
      }
    };
    addEventListener('popstate', onPop);
    return () => removeEventListener('popstate', onPop);
  });
;
async () => {

if(phase === 'loading'){
   { svelteHTML.createElement("div", { "class":`auth-wrap`,}); { svelteHTML.createElement("p", { "class":`muted`,});t('loading'); } }
} else if (phase === 'setup'){
   { const $$_lenaPputeS0C = __sveltets_2_ensureComponent(SetupPanel); new $$_lenaPputeS0C({ target: __sveltets_2_any(), props: {   "ondone":() => {
      notice = t('setupDone');
      phase = 'login';
    },}});}
} else if (phase === 'login'){
   { const $$_lenaPnigoL0C = __sveltets_2_ensureComponent(LoginPanel); new $$_lenaPnigoL0C({ target: __sveltets_2_any(), props: {   notice,"onsignedin":enter,}});}
} else if (me){
   { svelteHTML.createElement("a", {     "class":`skip-link`,"href":`#main-content`,"onclick":skipToContent,});t('skipToContent'); }
   { svelteHTML.createElement("header", { "class":`shell-header`,});
     { svelteHTML.createElement("span", { "class":`brand`,});t('appName'); }
     { svelteHTML.createElement("nav", {   "class":`nav`,"aria-label":t('appName'),});
         for(let item of __sveltets_2_ensureArray(visibleTabs)){item.id;
         { svelteHTML.createElement("button", {     "type":`button`,"aria-current":tab === item.id ? 'page' : undefined,"onclick":() => go(item.id),});t(item.label); }
      }
     }
     { svelteHTML.createElement("div", { "class":`header-tools`,});
       { const $$_tceleSegaugnaL2C = __sveltets_2_ensureComponent(LanguageSelect); new $$_tceleSegaugnaL2C({ target: __sveltets_2_any(), props: {}});}
       { svelteHTML.createElement("span", { "class":`small muted`,});me.loginId; }
       { svelteHTML.createElement("button", {     "class":`btn small`,"type":`button`,"onclick":signOut,}); { svelteHTML.createElement("span", {   "class":`material-icons`,"aria-hidden":`true`,});  }t('signOut'); }
     }
   }
   { svelteHTML.createElement("main", {   "id":`main-content`,"tabindex":-1,});
    if(tab === 'configs'){
       { const $$_tsiLgifnoC1C = __sveltets_2_ensureComponent(ConfigList); new $$_tsiLgifnoC1C({ target: __sveltets_2_any(), props: {  "role":me.role,}});}
    } else if (tab === 'users'){
       { const $$_tsiLresU1C = __sveltets_2_ensureComponent(UserList); new $$_tsiLresU1C({ target: __sveltets_2_any(), props: { me,}});}
    } else if (tab === 'audit'){
       { const $$_tsiLgoLtiduA1C = __sveltets_2_ensureComponent(AuditLogList); new $$_tsiLgoLtiduA1C({ target: __sveltets_2_any(), props: {}});}
    }else{
       { const $$_lenaPtnuoccA1C = __sveltets_2_ensureComponent(AccountPanel); new $$_lenaPtnuoccA1C({ target: __sveltets_2_any(), props: { me,}});}
    }
   }
}
};
return { props: {} as Record<string, never>, exports: {}, bindings: __sveltets_$$bindings(''), slots: {}, events: {} }}
const App__SvelteComponent_ = __sveltets_2_fn_component($$render());
/*Ωignore_startΩ*/type App__SvelteComponent_ = ReturnType<typeof App__SvelteComponent_>;
/*Ωignore_endΩ*/export default App__SvelteComponent_;