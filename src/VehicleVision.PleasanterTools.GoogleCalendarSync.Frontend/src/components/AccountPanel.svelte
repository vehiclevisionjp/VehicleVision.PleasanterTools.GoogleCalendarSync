<script lang="ts">
  import QRCode from 'qrcode';
  import { api } from '../lib/api';
  import { errorText } from '../lib/errors';
  import { ROLE_LABELS } from '../lib/i18n/labels';
  import { t } from '../lib/i18n/state.svelte';
  import type { Me } from '../lib/types';
  import Notice from './Notice.svelte';

  let { me, onchanged }: { me: Me; onchanged: (me: Me) => void } = $props();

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

  // ---- 2 要素認証 ----
  let totpPassword = $state('');
  let totpCode = $state('');
  let totpError = $state('');
  let totpMessage = $state('');
  let totpBusy = $state(false);
  let enrolling = $state<{ secret: string; qr: string } | null>(null);
  let recoveryCodes = $state<string[]>([]);

  async function refreshMe(): Promise<void> {
    const result = await api.me();
    if (result.ok) {
      onchanged(result.value);
    }
  }

  async function beginTotp(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    totpBusy = true;
    totpError = '';
    totpMessage = '';
    const result = await api.totpBegin(totpPassword);
    totpPassword = '';
    if (!result.ok) {
      totpBusy = false;
      totpError = result.status === 401 ? t('passwordRejected') : errorText(result);
      return;
    }

    // QR はブラウザの中だけで描く（秘密鍵を外部のサービスへ渡さない）
    const qr = await QRCode.toDataURL(result.value.uri, { margin: 1, width: 192, errorCorrectionLevel: 'M' });
    totpBusy = false;
    enrolling = { secret: result.value.secret, qr };
    totpCode = '';
  }

  async function completeTotp(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    totpBusy = true;
    totpError = '';
    const result = await api.totpComplete(totpCode.trim());
    totpBusy = false;
    totpCode = '';
    if (!result.ok) {
      totpError = errorText(result);
      return;
    }

    enrolling = null;
    recoveryCodes = result.value.recoveryCodes;
    totpMessage = t('totpEnabledDone');
    await refreshMe();
  }

  async function disableTotp(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    totpBusy = true;
    totpError = '';
    totpMessage = '';
    const result = await api.totpDisable(totpPassword);
    totpBusy = false;
    totpPassword = '';
    if (!result.ok) {
      totpError = result.status === 401 ? t('passwordRejected') : errorText(result);
      return;
    }

    totpMessage = t('totpDisabledDone');
    await refreshMe();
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

<div class="card">
  <h2>{t('totpTitle')} <span class="badge {me.totpEnabled ? 'ok' : 'warn'}">{me.totpEnabled ? t('totpStateOn') : t('totpStateOff')}</span></h2>
  {#if totpError}<Notice>{totpError}</Notice>{/if}
  {#if totpMessage}<Notice kind="ok">{totpMessage}</Notice>{/if}

  {#if recoveryCodes.length > 0}
    <h3>{t('recoveryTitle')}</h3>
    <p>{t('recoveryShownOnce')}</p>
    <ul class="mono">
      {#each recoveryCodes as code (code)}<li>{code}</li>{/each}
    </ul>
    <button type="button" class="btn primary" onclick={() => (recoveryCodes = [])}>{t('recoverySaved')}</button>
  {:else if enrolling}
    <p>{t('totpEnrollHint')}</p>
    <img src={enrolling.qr} alt={t('totpQrAlt')} width="192" height="192" />
    <p class="small">{t('totpSecretLabel')}: <span class="mono">{enrolling.secret}</span></p>
    <form onsubmit={completeTotp}>
      <div class="field">
        <label for="acc-totp-code">{t('totpCode')}</label>
        <input id="acc-totp-code" type="text" class="mono" inputmode="numeric" autocomplete="one-time-code" required maxlength="8" bind:value={totpCode} />
      </div>
      <div class="dialog-actions">
        <button type="button" class="btn" onclick={() => (enrolling = null)}>{t('cancel')}</button>
        <button class="btn primary" type="submit" disabled={totpBusy}>{t('totpVerify')}</button>
      </div>
    </form>
  {:else}
    <form onsubmit={me.totpEnabled ? disableTotp : beginTotp}>
      <div class="field">
        <label for="acc-totp-pw">{t('currentPassword')}</label>
        <input id="acc-totp-pw" type="password" autocomplete="current-password" required bind:value={totpPassword} />
        <p class="hint">{t('totpAskPassword')}</p>
      </div>
      <button class="btn {me.totpEnabled ? 'danger' : 'primary'}" type="submit" disabled={totpBusy}>
        {me.totpEnabled ? t('totpDisable') : t('totpEnable')}
      </button>
    </form>
  {/if}
</div>
