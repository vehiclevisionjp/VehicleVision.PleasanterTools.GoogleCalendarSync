import { language } from './i18n/state.svelte';
import type { AdminUser, AuditEntry, ConfigView, Invitation, LoginResponse, Me, Role, SsoCheckResponse, StatusResponse, SyncSettings } from './types';

/**
 * 呼び出しの結果。**例外を投げずに返す**（画面は「通った / 通らなかった」と理由を出し分ける）。
 * サーバの `error`（日本語）は、400・409 の検証メッセージだけ画面へ出す。
 */
export type Result<T> = { ok: true; value: T } | { ok: false; status: number; message: string; code?: string };

async function call<T>(method: string, path: string, body?: unknown): Promise<Result<T>> {
  let response: Response;
  try {
    response = await fetch(`/api${path}`, {
      method,
      // 認証は cookie（HttpOnly・SameSite=Strict）。必ず送る
      credentials: 'same-origin',
      headers: body === undefined ? { 'Accept-Language': language() } : { 'Content-Type': 'application/json', 'Accept-Language': language() },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
  } catch {
    return { ok: false, status: 0, message: '' };
  }

  if (response.status === 204) {
    return { ok: true, value: undefined as T };
  }

  let json: unknown = null;
  try {
    json = await response.json();
  } catch {
    // 本文が無い・JSON でない
  }

  if (response.ok) {
    return { ok: true, value: json as T };
  }

  const errorBody = json as { error?: unknown; code?: unknown } | null;
  return {
    ok: false,
    status: response.status,
    message: typeof errorBody?.error === 'string' ? errorBody.error : '',
    code: typeof errorBody?.code === 'string' ? errorBody.code : undefined,
  };
}

const get = <T>(path: string) => call<T>('GET', path);
const post = <T>(path: string, body?: unknown) => call<T>('POST', path, body ?? {});
const put = <T>(path: string, body: unknown) => call<T>('PUT', path, body);
const del = <T>(path: string) => call<T>('DELETE', path);

const enc = encodeURIComponent;

export const api = {
  // ---- 認証 ----
  status: () => get<StatusResponse>('/auth/status'),
  pleasanterSsoCheck: () => post<SsoCheckResponse>('/auth/pleasanter-sso/check'),
  setup: (setupToken: string, loginId: string, password: string) => post<void>('/auth/setup', { setupToken, loginId, password }),
  login: (loginId: string, password: string) => post<LoginResponse>('/auth/login', { loginId, password }),
  loginTotp: (code: string) => post<LoginResponse>('/auth/login/totp', { code }),
  loginRecovery: (code: string) => post<LoginResponse>('/auth/login/recovery', { code }),
  enrollBegin: () => post<{ secret: string; uri: string }>('/auth/enroll/begin'),
  enrollComplete: (code: string) => post<{ recoveryCodes: string[]; user: Me }>('/auth/enroll/complete', { code }),
  acceptInvitation: (token: string, password: string) => post<LoginResponse>('/auth/invitations/accept', { token, password }),
  totpBegin: (password: string) => post<{ secret: string; uri: string }>('/auth/totp/begin', { password }),
  totpComplete: (code: string) => post<{ recoveryCodes: string[] }>('/auth/totp/complete', { code }),
  totpDisable: (password: string) => post<void>('/auth/totp/disable', { password }),
  logout: () => post<void>('/auth/logout'),
  me: () => get<Me>('/auth/me'),
  changePassword: (currentPassword: string, newPassword: string) => post<void>('/auth/password', { currentPassword, newPassword }),

  // ---- 設定 ----
  configs: () => get<ConfigView[]>('/admin/configs/'),
  createConfig: (settings: SyncSettings, googleCredential: string | null, pleasanterApiKey: string | null) =>
    post<ConfigView>('/admin/configs', { settings, googleCredential, pleasanterApiKey }),
  updateConfig: (id: string, settings: SyncSettings) => put<ConfigView>(`/admin/configs/${enc(id)}`, { settings }),
  setConfigEnabled: (id: string, enabled: boolean) => put<void>(`/admin/configs/${enc(id)}/enabled`, { enabled }),
  setConfigCredentials: (id: string, googleCredential: string | null, pleasanterApiKey: string | null) =>
    put<void>(`/admin/configs/${enc(id)}/credentials`, { googleCredential, pleasanterApiKey }),
  deleteConfig: (id: string) => del<void>(`/admin/configs/${enc(id)}`),

  // ---- 管理者 ----
  users: () => get<AdminUser[]>('/admin/users'),
  inviteUser: (loginId: string, role: Role) => post<{ user: AdminUser; invitation: Invitation }>('/admin/users', { loginId, role }),
  reinviteUser: (id: string) => post<{ user: AdminUser; invitation: Invitation }>(`/admin/users/${enc(id)}/invitation`),
  setUserRole: (id: string, role: Role) => put<void>(`/admin/users/${enc(id)}/role`, { role }),
  resetUserTotp: (id: string) => post<void>(`/admin/users/${enc(id)}/totp/reset`),
  setUserDisabled: (id: string, disabled: boolean) => put<void>(`/admin/users/${enc(id)}/disabled`, { disabled }),

  // ---- 監査ログ ----
  audit: (failedOnly: boolean, limit = 100) => get<AuditEntry[]>(`/admin/audit-logs?limit=${limit}${failedOnly ? '&failedOnly=true' : ''}`),
};
