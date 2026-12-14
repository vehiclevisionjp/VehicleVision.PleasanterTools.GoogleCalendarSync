<script lang="ts">
  import { api } from '../lib/api';
  import { errorText } from '../lib/errors';
  import { ROLE_LABELS } from '../lib/i18n/labels';
  import { dt, t } from '../lib/i18n/state.svelte';
  import type { AdminUser, Me, Role } from '../lib/types';
  import ConfirmDialog from './ConfirmDialog.svelte';
  import Modal from './Modal.svelte';
  import Notice from './Notice.svelte';

  let { me }: { me: Me } = $props();

  let users = $state<AdminUser[]>([]);
  let loaded = $state(false);
  let error = $state('');
  let message = $state('');
  let adding = $state(false);
  let loginId = $state('');
  let password = $state('');
  let role = $state<Role>('Viewer');
  let busy = $state(false);
  let resetTarget = $state<AdminUser | null>(null);

  async function load(): Promise<void> {
    const result = await api.users();
    loaded = true;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    users = result.value;
  }

  async function create(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    busy = true;
    error = '';
    const result = await api.createUser(loginId.trim(), password, role);
    busy = false;
    password = '';
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    adding = false;
    loginId = '';
    message = t('userCreated');
    await load();
  }

  async function changeRole(user: AdminUser, next: Role): Promise<void> {
    error = '';
    const result = await api.setUserRole(user.id, next);
    if (!result.ok) {
      error = errorText(result);
    }

    await load();
  }

  async function toggle(user: AdminUser): Promise<void> {
    error = '';
    const result = await api.setUserDisabled(user.id, !user.isDisabled);
    if (!result.ok) {
      error = errorText(result);
    }

    await load();
  }

  async function resetTotp(user: AdminUser): Promise<void> {
    busy = true;
    error = '';
    message = '';
    const result = await api.resetUserTotp(user.id);
    busy = false;
    resetTarget = null;
    if (!result.ok) {
      error = errorText(result);
    } else {
      message = t('totpResetDone');
    }

    await load();
  }

  $effect(() => {
    void load();
  });
</script>

<div class="page-head">
  <h1>{t('usersTitle')}</h1>
  <button type="button" class="btn primary" onclick={() => (adding = true)}><span class="material-icons" aria-hidden="true">person_add</span>{t('userNew')}</button>
</div>
{#if message}<Notice kind="ok">{message}</Notice>{/if}
{#if error}<Notice>{error}</Notice>{/if}

<div class="card table-wrap">
  {#if !loaded}
    <p class="muted">{t('loading')}</p>
  {:else}
    <table>
      <thead>
        <tr>
          <th>{t('colLoginId')}</th>
          <th>{t('colRole')}</th>
          <th>{t('colStatus')}</th>
          <th>{t('colTotp')}</th>
          <th>{t('colLastLogin')}</th>
          <th>{t('colCreated')}</th>
          <th>{t('colActions')}</th>
        </tr>
      </thead>
      <tbody>
        {#each users as user (user.id)}
          <tr>
            <td class="mono">{user.loginId}</td>
            <td>
              <select
                aria-label={t('fRole')}
                value={user.role}
                disabled={user.id === me.id}
                onchange={(e) => changeRole(user, e.currentTarget.value as Role)}
              >
                {#each Object.entries(ROLE_LABELS) as [value, key] (value)}<option {value}>{t(key)}</option>{/each}
              </select>
            </td>
            <td><span class="badge {user.isDisabled ? 'bad' : 'ok'}">{user.isDisabled ? t('userDisabledBadge') : t('statusEnabled')}</span></td>
            <td><span class="badge {user.totpEnabled ? 'ok' : 'warn'}">{user.totpEnabled ? t('totpStateOn') : t('totpStateOff')}</span></td>
            <td>{dt(user.lastLoginAt)}</td>
            <td>{dt(user.createdAt)}</td>
            <td class="actions">
              <button type="button" class="btn small" disabled={user.id === me.id} onclick={() => toggle(user)}>
                {user.isDisabled ? t('userEnable') : t('userDisable')}
              </button>
              {#if user.totpEnabled}
                <button type="button" class="btn small" onclick={() => (resetTarget = user)}>{t('totpReset')}</button>
              {/if}
            </td>
          </tr>
        {/each}
      </tbody>
    </table>
  {/if}
</div>

{#if adding}
  <Modal title={t('userNew')} onclose={() => (adding = false)}>
    <form onsubmit={create}>
      <div class="field">
        <label for="nu-id">{t('loginId')}</label>
        <input id="nu-id" type="text" autocomplete="off" required maxlength="64" bind:value={loginId} />
      </div>
      <div class="field">
        <label for="nu-pw">{t('password')}</label>
        <input id="nu-pw" type="password" autocomplete="new-password" required minlength="12" maxlength="128" bind:value={password} />
        <p class="hint">{t('passwordHint')} {t('initialPasswordHint')}</p>
      </div>
      <div class="field">
        <label for="nu-role">{t('fRole')}</label>
        <select id="nu-role" bind:value={role}>
          {#each Object.entries(ROLE_LABELS) as [value, key] (value)}<option {value}>{t(key)}</option>{/each}
        </select>
      </div>
      <div class="dialog-actions">
        <button type="button" class="btn" onclick={() => (adding = false)}>{t('cancel')}</button>
        <button type="submit" class="btn primary" disabled={busy}>{t('create')}</button>
      </div>
    </form>
  </Modal>
{/if}

{#if resetTarget}
  {@const target = resetTarget}
  <ConfirmDialog
    title={t('totpReset')}
    message={t('totpResetMessage', { loginId: target.loginId })}
    danger
    {busy}
    oncancel={() => (resetTarget = null)}
    onconfirm={() => resetTotp(target)}
  />
{/if}
