<script lang="ts">
  import { untrack } from 'svelte';
  import { api } from '../lib/api';
  import { emptyForm, formFrom, toSettings } from '../lib/configForm';
  import { errorText } from '../lib/errors';
  import { ALLDAY_LABELS, DELETE_LABELS, DETECTION_LABELS, DIRECTION_LABELS, RECURRENCE_LABELS, WRITEBACK_LABELS } from '../lib/i18n/labels';
  import { t } from '../lib/i18n/state.svelte';
  import type { ConfigView } from '../lib/types';
  import Modal from './Modal.svelte';
  import Notice from './Notice.svelte';

  let { view, onclose, onchanged }: { view: ConfigView | null; onclose: () => void; onchanged: () => void } = $props();

  // 開いた時点の値で始める（編集中に親の値が変わっても、入力途中の内容を上書きしない）
  const initial = untrack(() => view);
  const isNew = initial === null;
  let form = $state(initial === null ? emptyForm() : formFrom(initial));
  let googleKey = $state('');
  let apiKey = $state('');
  let apiKeyHint = $state(initial?.pleasanterApiKeyHint ?? null);
  let hasGoogle = $state(initial?.hasGoogleCredential ?? false);
  let hasApiKey = $state(initial?.hasPleasanterApiKey ?? false);
  let busy = $state(false);
  let error = $state('');
  let message = $state('');

  async function save(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    busy = true;
    error = '';
    message = '';
    const settings = toSettings(form);
    const result = isNew
      ? await api.createConfig(settings, googleKey.trim() === '' ? null : googleKey, apiKey === '' ? null : apiKey)
      : await api.updateConfig(settings.id, settings);
    busy = false;
    // 認証情報を画面に残さない
    if (isNew) {
      googleKey = '';
      apiKey = '';
    }

    if (!result.ok) {
      error = errorText(result);
      return;
    }

    onchanged();
    if (isNew) {
      onclose();
      return;
    }

    message = t('saved');
  }

  async function saveCredentials(): Promise<void> {
    busy = true;
    error = '';
    message = '';
    const result = await api.setConfigCredentials(form.id, googleKey.trim() === '' ? null : googleKey, apiKey === '' ? null : apiKey);
    busy = false;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    hasGoogle = hasGoogle || googleKey.trim() !== '';
    hasApiKey = hasApiKey || apiKey !== '';
    apiKeyHint = null;
    googleKey = '';
    apiKey = '';
    message = t('credentialsSaved');
    onchanged();
  }

  const id = (name: string): string => `cfg-${name}`;
</script>

<Modal title={isNew ? t('editorNewTitle') : t('editorEditTitle', { id: form.id })} wide {onclose}>
  {#if error}<Notice>{error}</Notice>{/if}
  {#if message}<Notice kind="ok">{message}</Notice>{/if}
  <form onsubmit={save}>
    <div class="grid">
      <div class="field">
        <label for={id('id')}>{t('fId')}</label>
        <input id={id('id')} type="text" required maxlength="64" disabled={!isNew} bind:value={form.id} />
        <p class="hint">{isNew ? t('fIdHint') : t('fixedAfterCreate')}</p>
      </div>
      <div class="field">
        <label for={id('site')}>{t('fSiteId')}</label>
        <input id={id('site')} type="text" inputmode="numeric" required disabled={!isNew} bind:value={form.siteId} />
        {#if !isNew}<p class="hint">{t('fixedAfterCreate')}</p>{/if}
      </div>
      <div class="field">
        <label for={id('cal')}>{t('fCalendarId')}</label>
        <input id={id('cal')} type="text" required disabled={!isNew} bind:value={form.googleCalendarId} />
        <p class="hint">{isNew ? t('fCalendarIdHint') : t('fixedAfterCreate')}</p>
      </div>
      <div class="field">
        <label for={id('tz')}>{t('fTimeZone')}</label>
        <input id={id('tz')} type="text" required bind:value={form.apiKeyUserTimeZoneId} />
        <p class="hint">{t('fTimeZoneHint')}</p>
      </div>
      <div class="field">
        <label for={id('dir')}>{t('fDirection')}</label>
        <select id={id('dir')} bind:value={form.direction}>
          {#each Object.entries(DIRECTION_LABELS) as [value, key] (value)}<option {value}>{t(key)}</option>{/each}
        </select>
      </div>
      <div class="field">
        <label for={id('allday')}>{t('fAllDay')}</label>
        <select id={id('allday')} bind:value={form.allDay}>
          {#each Object.entries(ALLDAY_LABELS) as [value, key] (value)}<option {value}>{t(key)}</option>{/each}
        </select>
      </div>
    </div>

    <fieldset>
      <legend>{t('fDetection')}</legend>
      <div class="grid">
        <div class="field">
          <label for={id('det')}>{t('fDetection')}</label>
          <select id={id('det')} bind:value={form.detectionMode}>
            {#each Object.entries(DETECTION_LABELS) as [value, key] (value)}<option {value}>{t(key)}</option>{/each}
          </select>
        </div>
        <div class="field">
          <label for={id('interval')}>{t('fInterval')}</label>
          <input id={id('interval')} type="text" inputmode="numeric" required bind:value={form.intervalSeconds} />
        </div>
      </div>
    </fieldset>

    <fieldset>
      <legend>{t('fRecurrence')}</legend>
      <div class="grid">
        <div class="field">
          <label for={id('rec')}>{t('fRecurrence')}</label>
          <select id={id('rec')} bind:value={form.recurrenceMode}>
            {#each Object.entries(RECURRENCE_LABELS) as [value, key] (value)}<option {value}>{t(key)}</option>{/each}
          </select>
        </div>
        <div class="field">
          <label for={id('wb')}>{t('fWriteBack')}</label>
          <select id={id('wb')} bind:value={form.writeBack}>
            {#each Object.entries(WRITEBACK_LABELS) as [value, key] (value)}<option {value}>{t(key)}</option>{/each}
          </select>
        </div>
        <div class="field">
          <label for={id('past')}>{t('fWindowPast')}</label>
          <input id={id('past')} type="text" inputmode="numeric" required bind:value={form.windowPastDays} />
        </div>
        <div class="field">
          <label for={id('future')}>{t('fWindowFuture')}</label>
          <input id={id('future')} type="text" inputmode="numeric" required bind:value={form.windowFutureDays} />
        </div>
      </div>
    </fieldset>

    <fieldset>
      <legend>{t('fDelete')}</legend>
      <div class="grid">
        <div class="field">
          <label for={id('del')}>{t('fDelete')}</label>
          <select id={id('del')} bind:value={form.delete}>
            {#each Object.entries(DELETE_LABELS) as [value, key] (value)}<option {value}>{t(key)}</option>{/each}
          </select>
        </div>
        {#if form.delete === 'logical'}
          <div class="field">
            <label for={id('lcol')}>{t('fLogicalColumn')}</label>
            <input id={id('lcol')} type="text" required bind:value={form.logicalColumn} />
          </div>
          <div class="field">
            <label for={id('lval')}>{t('fLogicalValue')}</label>
            <input id={id('lval')} type="text" required bind:value={form.logicalValue} />
          </div>
        {/if}
      </div>
    </fieldset>

    <fieldset>
      <legend>{t('mappingTitle')}</legend>
      <div class="grid">
        <div class="field">
          <label for={id('from')}>{t('fMapFrom')}</label>
          <input id={id('from')} type="text" required bind:value={form.from} />
        </div>
        <div class="field">
          <label for={id('to')}>{t('fMapTo')}</label>
          <input id={id('to')} type="text" required bind:value={form.to} />
        </div>
        <div class="field">
          <label for={id('title')}>{t('fMapTitle')}</label>
          <input id={id('title')} type="text" required bind:value={form.title} />
        </div>
        <div class="field">
          <label for={id('desc')}>{t('fMapDescription')} <span class="muted small">({t('optional')})</span></label>
          <input id={id('desc')} type="text" bind:value={form.description} />
        </div>
        <div class="field">
          <label for={id('loc')}>{t('fMapLocation')} <span class="muted small">({t('optional')})</span></label>
          <input id={id('loc')} type="text" bind:value={form.location} />
        </div>
        <div class="field">
          <label for={id('rid')}>{t('fMapRecurring')} <span class="muted small">({t('optional')})</span></label>
          <input id={id('rid')} type="text" bind:value={form.recurringEventId} />
        </div>
      </div>
    </fieldset>

    {#if isNew}
      <fieldset>
        <legend>{t('credentialsTitle')}</legend>
        <div class="field">
          <label for={id('gkey')}>{t('fGoogleKey')} <span class="muted small">({t('optional')})</span></label>
          <textarea id={id('gkey')} rows="5" autocomplete="off" spellcheck="false" bind:value={googleKey}></textarea>
          <p class="hint">{t('fGoogleKeyHint')}</p>
        </div>
        <div class="field">
          <label for={id('apikey')}>{t('fApiKey')} <span class="muted small">({t('optional')})</span></label>
          <input id={id('apikey')} type="password" autocomplete="off" bind:value={apiKey} />
          <p class="hint">{t('fApiKeyHint')}</p>
        </div>
      </fieldset>
    {/if}

    <div class="dialog-actions">
      <button type="button" class="btn" onclick={onclose}>{t('close')}</button>
      <button type="submit" class="btn primary" disabled={busy}>{isNew ? t('create') : t('save')}</button>
    </div>
  </form>

  {#if !isNew}
    <form
      onsubmit={(event) => {
        event.preventDefault();
        void saveCredentials();
      }}
    >
      <fieldset>
        <legend>{t('credentialsTitle')}</legend>
        <div class="field">
          <label for={id('gkey2')}>{t('fGoogleKey')}</label>
          <textarea id={id('gkey2')} rows="4" autocomplete="off" spellcheck="false" bind:value={googleKey}></textarea>
          <p class="hint">{hasGoogle ? `${t('credentialRegistered')} — ${t('credentialKeepBlank')}` : t('fGoogleKeyHint')}</p>
        </div>
        <div class="field">
          <label for={id('apikey2')}>{t('fApiKey')}</label>
          <input id={id('apikey2')} type="password" autocomplete="off" bind:value={apiKey} />
          <p class="hint">
            {hasApiKey
              ? `${apiKeyHint ? t('credentialRegisteredHint', { hint: apiKeyHint }) : t('credentialRegistered')} — ${t('credentialKeepBlank')}`
              : t('fApiKeyHint')}
          </p>
        </div>
        <button type="submit" class="btn" disabled={busy || (googleKey.trim() === '' && apiKey === '')}>{t('credentialsSave')}</button>
      </fieldset>
    </form>
  {/if}
</Modal>
