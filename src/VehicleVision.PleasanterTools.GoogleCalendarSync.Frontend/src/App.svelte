<script lang="ts">
  import { api } from './lib/api';
  import { resolveLanguage, t } from './lib/i18n/state.svelte';
  import type { MessageKey } from './lib/i18n/messages';
  import type { LoginResponse, Me, SamlOption, SsoOption } from './lib/types';
  import AccountPanel from './components/AccountPanel.svelte';
  import AuditLogList from './components/AuditLogList.svelte';
  import ConfigList from './components/ConfigList.svelte';
  import LanguageSelect from './components/LanguageSelect.svelte';
  import InvitationPanel from './components/InvitationPanel.svelte';
  import LoginPanel from './components/LoginPanel.svelte';
  import Notice from './components/Notice.svelte';
  import SetupPanel from './components/SetupPanel.svelte';
  import UserList from './components/UserList.svelte';

  type Phase = 'loading' | 'setup' | 'login' | 'invite' | 'app';
  type Tab = 'configs' | 'users' | 'audit' | 'account';

  const ROOT = '/admin';

  let phase = $state<Phase>('loading');
  let me = $state<Me | null>(null);
  let tab = $state<Tab>('configs');
  let notice = $state('');
  let sso = $state<SsoOption | null>(null);
  let saml = $state<SamlOption | null>(null);
  let loginError = $state('');

  const SAML_ERRORS: Record<string, MessageKey> = {
    invalid: 'samlInvalid',
    'unknown-user': 'ssoUnknownUser',
    disabled: 'ssoDisabled',
    locked: 'ssoLocked',
    'setup-required': 'ssoSetupRequired',
    'rate-limited': 'samlRateLimited',
  };
  /** 招待の URL（?invite=…）のトークン。受け取るまで保持し、受け取ったらアドレスバーから消す。 */
  let inviteToken = $state('');
  /** 招待の受け取り後、2 要素の続きから始める（登録済み: totp、必須で未登録: enroll）。 */
  let loginStep = $state<'password' | 'totp' | 'enroll'>('password');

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

  function enter(value: Me, recoveryCodesLeft: number | null = null): void {
    me = value;
    notice = recoveryCodesLeft === null ? '' : t('recoveryLeft', { count: recoveryCodesLeft });

    const wanted = tabFromPath();
    tab = visibleTabs.some((x) => x.id === wanted) ? wanted : 'configs';
    phase = 'app';
  }

  async function boot(): Promise<void> {
    resolveLanguage();
    const invite = new URLSearchParams(location.search).get('invite');
    if (invite) {
      inviteToken = invite;
      // トークンを履歴・Referer に残さない
      history.replaceState(null, '', location.pathname);
      phase = 'invite';
      return;
    }

    // 外部ログイン(SAML)の失敗は ?samlError= で戻ってくる。履歴に残さず、文言にして見せる
    const samlError = new URLSearchParams(location.search).get('samlError');
    if (samlError) {
      history.replaceState(null, '', location.pathname);
      const key = SAML_ERRORS[samlError];
      loginError = key ? t(key) : t('samlInvalid');
    }

    const status = await api.status();
    sso = status.ok ? status.value.pleasanterSso : null;
    saml = status.ok ? status.value.saml : null;
    if (status.ok && status.value.pendingStep) {
      // SAML で戻ってきた、2 要素の途中
      loginStep = status.value.pendingStep;
      phase = 'login';
      return;
    }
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

  function accepted(value: LoginResponse): void {
    inviteToken = '';
    if (value.step === 'done') {
      enter(value.user, value.recoveryCodesLeft);
      notice = t('inviteDone');
      return;
    }

    loginStep = value.step;
    phase = 'login';
  }

  async function signOut(): Promise<void> {
    if (me?.viaSaml && saml?.logout) {
      // こちらのセッションを捨て、IdP へ単一ログアウトを頼む(IdP から画面へ戻る)
      location.href = '/api/auth/saml/logout';
      return;
    }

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
</script>

{#if phase === 'loading'}
  <div class="auth-wrap"><p class="muted">{t('loading')}</p></div>
{:else if phase === 'setup'}
  <SetupPanel
    ondone={() => {
      notice = t('setupDone');
      phase = 'login';
    }}
  />
{:else if phase === 'invite'}
  <InvitationPanel
    token={inviteToken}
    onaccepted={accepted}
    oncancel={() => {
      inviteToken = '';
      phase = 'loading';
      void boot();
    }}
  />
{:else if phase === 'login'}
  <LoginPanel {notice} {sso} {saml} initialError={loginError} initialStep={loginStep} onsignedin={(value, left) => ((loginStep = 'password'), enter(value, left))} />
{:else if me}
  <a class="skip-link" href="#main-content" onclick={skipToContent}>{t('skipToContent')}</a>
  <header class="shell-header">
    <span class="brand">{t('appName')}</span>
    <nav class="nav" aria-label={t('appName')}>
      {#each visibleTabs as item (item.id)}
        <button type="button" aria-current={tab === item.id ? 'page' : undefined} onclick={() => go(item.id)}>{t(item.label)}</button>
      {/each}
    </nav>
    <div class="header-tools">
      <LanguageSelect />
      <span class="small muted">{me.loginId}</span>
      <button class="btn small" type="button" onclick={signOut}><span class="material-icons" aria-hidden="true">logout</span>{t('signOut')}</button>
    </div>
  </header>
  <main id="main-content" tabindex="-1">
    {#if notice}<Notice kind="ok">{notice}</Notice>{/if}
    {#if tab === 'configs'}
      <ConfigList role={me.role} />
    {:else if tab === 'users'}
      <UserList {me} />
    {:else if tab === 'audit'}
      <AuditLogList />
    {:else}
      <AccountPanel {me} onchanged={(value) => (me = value)} />
    {/if}
  </main>
{/if}
