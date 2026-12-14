<script lang="ts">
  import { api } from '../lib/api';
  import { errorText } from '../lib/errors';
  import { dt, t } from '../lib/i18n/state.svelte';
  import type { AuditEntry } from '../lib/types';
  import Notice from './Notice.svelte';

  let entries = $state<AuditEntry[]>([]);
  let loaded = $state(false);
  let error = $state('');
  let failedOnly = $state(false);

  async function load(): Promise<void> {
    const result = await api.audit(failedOnly);
    loaded = true;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    error = '';
    entries = result.value;
  }

  /** 詳細は `{"detail":"..."}` の中身だけを出す（壊れていれば出さない）。 */
  function detailOf(entry: AuditEntry): string {
    if (!entry.detailJson) {
      return '';
    }

    try {
      const value = (JSON.parse(entry.detailJson) as { detail?: unknown }).detail;
      return typeof value === 'string' ? value : '';
    } catch {
      return '';
    }
  }

  $effect(() => {
    void load();
  });
</script>

<div class="page-head">
  <h1>{t('auditTitle')}</h1>
  <button type="button" class="btn" onclick={load}><span class="material-icons" aria-hidden="true">refresh</span>{t('refresh')}</button>
</div>
<p class="muted">{t('auditIntro')}</p>
<label class="check">
  <input type="checkbox" bind:checked={failedOnly} onchange={load} />
  {t('auditFailedOnly')}
</label>
{#if error}<Notice>{error}</Notice>{/if}

<div class="card table-wrap">
  {#if !loaded}
    <p class="muted">{t('loading')}</p>
  {:else if entries.length === 0}
    <p class="muted">{t('auditEmpty')}</p>
  {:else}
    <table>
      <thead>
        <tr>
          <th>{t('colWhen')}</th>
          <th>{t('colAction')}</th>
          <th>{t('colActor')}</th>
          <th>{t('colTarget')}</th>
          <th>{t('colResult')}</th>
          <th>{t('colDetail')}</th>
        </tr>
      </thead>
      <tbody>
        {#each entries as entry, index (index)}
          <tr>
            <td>{dt(entry.occurredAt)}</td>
            <td class="mono">{entry.action}</td>
            <td class="mono">{entry.actorLoginId ?? ''}</td>
            <td class="mono">{entry.targetType ?? ''}{entry.targetId ? ` ${entry.targetId}` : ''}</td>
            <td><span class="badge {entry.succeeded ? 'ok' : 'bad'}">{entry.succeeded ? t('resultOk') : t('resultFailed')}</span></td>
            <td class="small muted">{detailOf(entry)}</td>
          </tr>
        {/each}
      </tbody>
    </table>
  {/if}
</div>
