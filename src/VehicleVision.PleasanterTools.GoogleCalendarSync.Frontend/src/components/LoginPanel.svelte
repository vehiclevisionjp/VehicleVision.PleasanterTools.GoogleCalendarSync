<script lang="ts">
  import { api } from '../lib/api';
  import { errorText } from '../lib/errors';
  import { t } from '../lib/i18n/state.svelte';
  import type { LoginResponse, Me } from '../lib/types';
  import LanguageSelect from './LanguageSelect.svelte';
  import Notice from './Notice.svelte';
  import TotpEnroll from './TotpEnroll.svelte';

  let {
    notice = '',
    initialStep = 'password',
    onsignedin,
  }: { notice?: string; initialStep?: 'password' | 'totp' | 'enroll'; onsignedin: (me: Me, recoveryCodesLeft: number | null) => void } = $props();

  let loginId = $state('');
  let password = $state('');
  let busy = $state(false);
  let error = $state('');
  // 2 要素認証の段階（パスワードは通っている）
  // 開いたときの段階だけを使う（招待の受け取りの直後は、2 要素の続きから始める）
  // svelte-ignore state_referenced_locally
  let step = $state<'password' | 'totp' | 'recovery' | 'enroll'>(initialStep);
  let code = $state('');

  function finish(value: LoginResponse): void {
    if (value.step === 'totp') {
      step = 'totp';
      code = '';
      return;
    }

    if (value.step === 'enroll') {
      // 2 要素が必須で、まだ登録していない。登録を済ませるまで、管理画面は使えない
      step = 'enroll';
      return;
    }

    onsignedin(value.user, value.recoveryCodesLeft);
  }

  async function submitCode(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    busy = true;
    error = '';
    const result = step === 'recovery' ? await api.loginRecovery(code.trim()) : await api.loginTotp(code.trim());
    busy = false;
    if (!result.ok) {
      code = '';
      // 期限切れ・ロックも同じ応答。パスワードの段階へ戻して、やり直せるようにする
      error = result.status === 401 ? t('loginFailed') : errorText(result);
      return;
    }

    finish(result.value);
  }

  function back(): void {
    step = 'password';
    code = '';
    error = '';
  }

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
    finish(login.value);
  }
</script>

<div class="auth-wrap">
  <div class="card auth-card">
    <div class="page-head">
      <h1>{t('loginTitle')}</h1>
      <LanguageSelect />
    </div>
    {#if notice}<Notice kind="ok">{notice}</Notice>{/if}
    {#if error}<Notice>{error}</Notice>{/if}
    {#if step === 'enroll'}
      <TotpEnroll oncomplete={(user) => onsignedin(user, null)} oncancel={back} />
    {:else if step !== 'password'}
      <form onsubmit={submitCode}>
        <h2>{t('totpLoginTitle')}</h2>
        <p class="hint">{step === 'recovery' ? t('recoveryLoginHint') : t('totpLoginHint')}</p>
        <div class="field">
          <label for="login-code">{step === 'recovery' ? t('recoveryCode') : t('totpCode')}</label>
          <input
            id="login-code"
            type="text"
            class="mono"
            autocomplete="one-time-code"
            inputmode={step === 'recovery' ? 'text' : 'numeric'}
            required
            maxlength="16"
            autocapitalize="off"
            spellcheck="false"
            bind:value={code}
          />
        </div>
        <div class="dialog-actions">
          <button type="button" class="btn" onclick={back}>{t('backToLogin')}</button>
          <button type="button" class="btn" onclick={() => ((step = step === 'recovery' ? 'totp' : 'recovery'), (code = ''), (error = ''))}>
            {step === 'recovery' ? t('totpUseApp') : t('totpUseRecovery')}
          </button>
          <button class="btn primary" type="submit" disabled={busy}>{t('totpVerify')}</button>
        </div>
      </form>
    {:else}
    <form onsubmit={submit}>
      <div class="field">
        <label for="login-id">{t('loginId')}</label>
        <input id="login-id" type="text" autocomplete="username" required maxlength="64" bind:value={loginId} />
      </div>
      <div class="field">
        <label for="login-pw">{t('password')}</label>
        <input id="login-pw" type="password" autocomplete="current-password" required bind:value={password} />
      </div>
      <button class="btn primary" type="submit" disabled={busy}>{t('loginSubmit')}</button>
    </form>
    {/if}
  </div>
</div>
