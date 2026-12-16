<script lang="ts">
  import QRCode from 'qrcode';
  import { api } from '../lib/api';
  import { errorText } from '../lib/errors';
  import { t } from '../lib/i18n/state.svelte';
  import type { Me } from '../lib/types';
  import Notice from './Notice.svelte';

  /**
   * ログイン途中（Pending）の 2 要素認証の登録。2 要素が必須の設定で、まだ登録していない人が通る。
   * 開くと自動で始め（秘密鍵はサーバが作って預ける）、確認のコードが合えば、復旧コードを 1 度だけ見せてから、ログイン後へ進める。
   */
  let { oncomplete, oncancel }: { oncomplete: (user: Me) => void; oncancel: () => void } = $props();

  let enrolling = $state<{ secret: string; qr: string } | null>(null);
  let code = $state('');
  let busy = $state(false);
  let error = $state('');
  let recoveryCodes = $state<string[]>([]);
  let signedIn = $state<Me | null>(null);

  async function begin(): Promise<void> {
    busy = true;
    error = '';
    const result = await api.enrollBegin();
    if (!result.ok) {
      busy = false;
      error = errorText(result);
      return;
    }

    // QR はブラウザの中だけで描く（秘密鍵を外部のサービスへ渡さない）
    const qr = await QRCode.toDataURL(result.value.uri, { margin: 1, width: 192, errorCorrectionLevel: 'M' });
    busy = false;
    enrolling = { secret: result.value.secret, qr };
  }

  async function complete(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    busy = true;
    error = '';
    const result = await api.enrollComplete(code.trim());
    busy = false;
    code = '';
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    enrolling = null;
    recoveryCodes = result.value.recoveryCodes;
    signedIn = result.value.user;
  }

  $effect(() => {
    void begin();
  });
</script>

<h2>{t('enrollTitle')}</h2>
{#if error}<Notice>{error}</Notice>{/if}
{#if recoveryCodes.length > 0 && signedIn}
  {@const user = signedIn}
  <h3>{t('recoveryTitle')}</h3>
  <p>{t('recoveryShownOnce')}</p>
  <ul class="mono">
    {#each recoveryCodes as recovery (recovery)}<li>{recovery}</li>{/each}
  </ul>
  <button type="button" class="btn primary" onclick={() => oncomplete(user)}>{t('recoverySaved')}</button>
{:else if enrolling}
  <p class="hint">{t('enrollRequiredHint')}</p>
  <img src={enrolling.qr} alt={t('totpQrAlt')} width="192" height="192" />
  <p class="small">{t('totpSecretLabel')}: <span class="mono">{enrolling.secret}</span></p>
  <form onsubmit={complete}>
    <div class="field">
      <label for="enroll-code">{t('totpCode')}</label>
      <input id="enroll-code" type="text" class="mono" inputmode="numeric" autocomplete="one-time-code" required maxlength="8" bind:value={code} />
    </div>
    <div class="dialog-actions">
      <button type="button" class="btn" onclick={oncancel}>{t('backToLogin')}</button>
      <button class="btn primary" type="submit" disabled={busy}>{t('totpVerify')}</button>
    </div>
  </form>
{:else if !busy}
  <div class="dialog-actions">
    <button type="button" class="btn" onclick={oncancel}>{t('backToLogin')}</button>
  </div>
{:else}
  <p class="muted">{t('loading')}</p>
{/if}
