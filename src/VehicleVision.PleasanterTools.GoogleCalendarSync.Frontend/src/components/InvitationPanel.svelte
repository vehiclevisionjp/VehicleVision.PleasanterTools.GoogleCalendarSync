<script lang="ts">
  import { api } from '../lib/api';
  import { errorText } from '../lib/errors';
  import { t } from '../lib/i18n/state.svelte';
  import type { LoginResponse } from '../lib/types';
  import LanguageSelect from './LanguageSelect.svelte';
  import Notice from './Notice.svelte';

  /** 招待の URL（<c>/admin/?invite=…</c>）から開く。パスワードを決めると、2 要素の方針に従ってログインへ進む。 */
  let { token, onaccepted, oncancel }: { token: string; onaccepted: (value: LoginResponse) => void; oncancel: () => void } = $props();

  let password = $state('');
  let busy = $state(false);
  let error = $state('');

  async function submit(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    busy = true;
    error = '';
    const result = await api.acceptInvitation(token, password);
    busy = false;
    password = '';
    if (!result.ok) {
      // 無い・期限切れ・使用済みは、同じ応答（理由を伝えない）
      error = result.status === 401 ? t('inviteInvalid') : errorText(result);
      return;
    }

    onaccepted(result.value);
  }
</script>

<div class="auth-wrap">
  <div class="card auth-card">
    <div class="page-head">
      <h1>{t('inviteTitle')}</h1>
      <LanguageSelect />
    </div>
    <p class="hint">{t('inviteHint')}</p>
    {#if error}<Notice>{error}</Notice>{/if}
    <form onsubmit={submit}>
      <div class="field">
        <label for="inv-pw">{t('newPassword')}</label>
        <input id="inv-pw" type="password" autocomplete="new-password" required minlength="12" maxlength="128" bind:value={password} />
        <p class="hint">{t('passwordHint')}</p>
      </div>
      <div class="dialog-actions">
        <button type="button" class="btn" onclick={oncancel}>{t('backToLogin')}</button>
        <button class="btn primary" type="submit" disabled={busy}>{t('inviteSubmit')}</button>
      </div>
    </form>
  </div>
</div>
