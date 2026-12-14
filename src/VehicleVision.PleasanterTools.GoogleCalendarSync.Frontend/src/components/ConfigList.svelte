<script lang="ts">
  import { api } from '../lib/api';
  import { errorText } from '../lib/errors';
  import { dt, t } from '../lib/i18n/state.svelte';
  import type { ConfigView, Role } from '../lib/types';
  import ConfigEditor from './ConfigEditor.svelte';
  import ConfirmDialog from './ConfirmDialog.svelte';
  import Notice from './Notice.svelte';

  let { role }: { role: Role } = $props();

  const canEdit = $derived(role === 'Administrator');

  let items = $state<ConfigView[]>([]);
  let loaded = $state(false);
  let error = $state('');
  let editing = $state<ConfigView | 'new' | null>(null);
  let confirm = $state<{ kind: 'delete' | 'disable'; item: ConfigView } | null>(null);
  let busy = $state(false);

  async function load(): Promise<void> {
    const result = await api.configs();
    loaded = true;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    error = '';
    items = result.value;
  }

  async function toggle(item: ConfigView): Promise<void> {
    if (item.isEnabled) {
      confirm = { kind: 'disable', item };
      return;
    }

    await setEnabled(item, true);
  }

  async function setEnabled(item: ConfigView, enabled: boolean): Promise<void> {
    busy = true;
    const result = await api.setConfigEnabled(item.settings.id, enabled);
    busy = false;
    confirm = null;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    await load();
  }

  async function remove(item: ConfigView): Promise<void> {
    busy = true;
    const result = await api.deleteConfig(item.settings.id);
    busy = false;
    confirm = null;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    await load();
  }

  function credentials(item: ConfigView): boolean {
    return item.hasGoogleCredential && item.hasPleasanterApiKey;
  }

  $effect(() => {
    void load();
  });
</script>

<div class="page-head">
  <h1>{t('configsTitle')}</h1>
  <div class="toolbar">
    <button type="button" class="btn" onclick={load}><span class="material-icons" aria-hidden="true">refresh</span>{t('refresh')}</button>
    {#if canEdit}
      <button type="button" class="btn primary" onclick={() => (editing = 'new')}><span class="material-icons" aria-hidden="true">add</span>{t('configNew')}</button>
    {/if}
  </div>
</div>
<p class="muted">{t('configsIntro')}</p>
{#if !canEdit}<Notice kind="warn">{t('viewerNotice')}</Notice>{/if}
{#if error}<Notice>{error}</Notice>{/if}

<div class="card table-wrap">
  {#if !loaded}
    <p class="muted">{t('loading')}</p>
  {:else if items.length === 0}
    <p class="muted">{t('configEmpty')}</p>
  {:else}
    <table>
      <thead>
        <tr>
          <th>{t('colId')}</th>
          <th>{t('colCalendar')}</th>
          <th>{t('colSite')}</th>
          <th>{t('colStatus')}</th>
          <th>{t('colLastSync')}</th>
          <th class="num">{t('colFailures')}</th>
          <th>{t('colCredentials')}</th>
          {#if canEdit}<th>{t('colActions')}</th>{/if}
        </tr>
      </thead>
      <tbody>
        {#each items as item (item.settings.id)}
          <tr>
            <td class="mono">{item.settings.id}</td>
            <td class="mono">{item.settings.googleCalendarId}</td>
            <td class="num">{item.settings.siteId}</td>
            <td>
              <span class="badge {item.isEnabled ? 'ok' : 'warn'}">{item.isEnabled ? t('statusEnabled') : t('statusDisabled')}</span>
              {#if item.state?.lastStatus === 'error'}
                <span class="badge bad">{t('syncError')}</span>
              {:else if item.state?.lastStatus === 'ok'}
                <span class="badge ok">{t('syncOk')}</span>
              {:else}
                <span class="muted small">{t('syncNever')}</span>
              {/if}
              {#if item.state?.lastMessage}<div class="small muted">{item.state.lastMessage}</div>{/if}
              {#if item.watchChannel}<div class="small muted">{t('channelExpires', { when: dt(item.watchChannel.expiresAt) })}</div>{/if}
            </td>
            <td>{dt(item.state?.lastGoogleSyncAt ?? item.state?.lastPleasanterSyncAt)}</td>
            <td class="num">{item.state?.consecutiveFailures ?? 0}</td>
            <td>
              <span class="badge {credentials(item) ? 'ok' : 'bad'}">{credentials(item) ? t('credentialsComplete') : t('credentialsMissing')}</span>
            </td>
            {#if canEdit}
              <td class="actions">
                <button type="button" class="btn small" onclick={() => (editing = item)}>{t('edit')}</button>
                <button type="button" class="btn small" disabled={busy} onclick={() => toggle(item)}>{item.isEnabled ? t('disable') : t('enable')}</button>
                <button type="button" class="btn small danger" onclick={() => (confirm = { kind: 'delete', item })}>{t('deleteConfig')}</button>
              </td>
            {/if}
          </tr>
        {/each}
      </tbody>
    </table>
  {/if}
</div>

{#if editing}
  <ConfigEditor
    view={editing === 'new' ? null : editing}
    onclose={() => (editing = null)}
    onchanged={() => {
      void load();
    }}
  />
{/if}

{#if confirm}
  {@const target = confirm}
  <ConfirmDialog
    title={target.kind === 'delete' ? t('deleteTitle') : t('disableTitle')}
    message={target.kind === 'delete' ? t('deleteMessage', { id: target.item.settings.id }) : t('disableMessage', { id: target.item.settings.id })}
    danger={target.kind === 'delete'}
    {busy}
    oncancel={() => (confirm = null)}
    onconfirm={() => (target.kind === 'delete' ? remove(target.item) : setEnabled(target.item, false))}
  />
{/if}
