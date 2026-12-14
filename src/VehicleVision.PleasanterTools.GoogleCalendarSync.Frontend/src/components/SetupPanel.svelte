<script lang="ts">
  import { api } from '../lib/api';
  import { errorText } from '../lib/errors';
  import { t } from '../lib/i18n/state.svelte';
  import LanguageSelect from './LanguageSelect.svelte';
  import Notice from './Notice.svelte';

  let { ondone }: { ondone: () => void } = $props();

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
</script>

<div class="auth-wrap">
  <div class="card auth-card">
    <div class="page-head">
      <h1>{t('setupTitle')}</h1>
      <LanguageSelect />
    </div>
    <p>{t('setupIntro')}</p>
    {#if error}<Notice>{error}</Notice>{/if}
    <form onsubmit={submit}>
      <div class="field">
        <label for="setup-token">{t('setupToken')}</label>
        <input id="setup-token" type="password" autocomplete="off" required bind:value={setupToken} />
        <p class="hint">{t('setupTokenHint')}</p>
      </div>
      <div class="field">
        <label for="setup-id">{t('loginId')}</label>
        <input id="setup-id" type="text" autocomplete="username" required maxlength="64" bind:value={loginId} />
      </div>
      <div class="field">
        <label for="setup-pw">{t('password')}</label>
        <input id="setup-pw" type="password" autocomplete="new-password" required minlength="12" maxlength="128" bind:value={password} />
        <p class="hint">{t('passwordHint')}</p>
      </div>
      <button class="btn primary" type="submit" disabled={busy}>{t('setupSubmit')}</button>
    </form>
  </div>
</div>
