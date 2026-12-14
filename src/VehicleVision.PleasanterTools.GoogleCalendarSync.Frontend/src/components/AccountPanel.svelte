<script lang="ts">
  import { api } from '../lib/api';
  import { errorText } from '../lib/errors';
  import { ROLE_LABELS } from '../lib/i18n/labels';
  import { t } from '../lib/i18n/state.svelte';
  import type { Me } from '../lib/types';
  import Notice from './Notice.svelte';

  let { me }: { me: Me } = $props();

  let current = $state('');
  let next = $state('');
  let busy = $state(false);
  let error = $state('');
  let message = $state('');

  async function submit(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    busy = true;
    error = '';
    message = '';
    const result = await api.changePassword(current, next);
    busy = false;
    current = '';
    next = '';
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    message = t('passwordChanged');
  }
</script>

<div class="page-head"><h1>{t('accountTitle')}</h1></div>
<p>{t('accountSignedInAs', { loginId: me.loginId, role: t(ROLE_LABELS[me.role]) })}</p>

<div class="card">
  <h2>{t('changePassword')}</h2>
  {#if error}<Notice>{error}</Notice>{/if}
  {#if message}<Notice kind="ok">{message}</Notice>{/if}
  <form onsubmit={submit}>
    <div class="field">
      <label for="acc-cur">{t('currentPassword')}</label>
      <input id="acc-cur" type="password" autocomplete="current-password" required bind:value={current} />
    </div>
    <div class="field">
      <label for="acc-new">{t('newPassword')}</label>
      <input id="acc-new" type="password" autocomplete="new-password" required minlength="12" maxlength="128" bind:value={next} />
      <p class="hint">{t('passwordHint')}</p>
    </div>
    <button class="btn primary" type="submit" disabled={busy}>{t('changePassword')}</button>
  </form>
</div>
