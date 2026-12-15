/** サーバの応答の形（GoogleCalendarSync.Web の管理 API。camelCase）。 */

export type Role = 'Administrator' | 'Viewer';

export type Me = {
  id: string;
  loginId: string;
  role: Role;
  isDisabled: boolean;
  lastLoginAt: string | null;
  createdAt: string;
  totpEnabled: boolean;
  /** SAML で入ったセッションか(ログアウトで IdP へも頼むため)。 */
  viaSaml?: boolean;
};

/** ログインの応答。2 要素認証が要るときは、コードの確認の段階へ進む。 */
export type LoginResponse = { step: 'done'; user: Me; recoveryCodesLeft: number | null } | { step: 'totp' } | { step: 'enroll' };

export type TwoFactorPolicy = 'Required' | 'Optional' | 'Disabled';

export type SsoOption = { enabled: true; loginUrl: string; buttonLabel: string };

export type SamlOption = { enabled: true; buttonLabel: string; logout: boolean };

export type StatusResponse = {
  needsSetup: boolean;
  twoFactor: TwoFactorPolicy;
  pleasanterSso: SsoOption | null;
  saml: SamlOption | null;
  /** 外部ログイン(SAML)のあと、2 要素の途中で戻ってきたときの続き。 */
  pendingStep: 'totp' | 'enroll' | null;
};

export type SsoCheckResponse = { status: 'unauthenticated' } | { status: 'signedIn'; next: 'done' | 'totp' | 'enroll' };

export type Invitation = { token: string; expiresAt: string };

export type Direction = 'both' | 'googleToPleasanter' | 'pleasanterToGoogle';
export type DetectionMode = 'polling' | 'webhook';
export type RecurrenceMode = 'expand' | 'ignore';
export type RecurrenceWriteBack = 'instanceOnly' | 'none';
export type AllDayMode = 'auto' | 'always' | 'never';
export type DeleteMode = 'physical' | 'logical';

export type SyncSettings = {
  id: string;
  siteId: number;
  googleCalendarId: string;
  apiKeyUserTimeZoneId: string;
  direction: Direction;
  detection: { mode: DetectionMode; intervalSeconds: number };
  recurrence: { mode: RecurrenceMode; windowPastDays: number; windowFutureDays: number; writeBack: RecurrenceWriteBack };
  mapping: {
    from: string;
    to: string;
    title: string;
    description: string | null;
    location: string | null;
    recurringEventId: string | null;
  };
  allDay: AllDayMode;
  delete: DeleteMode;
  logicalDelete: { column: string; value: string } | null;
};

export type SyncStateView = {
  lastGoogleSyncAt: string | null;
  lastPleasanterSyncAt: string | null;
  lastStatus: string | null;
  lastMessage: string | null;
  consecutiveFailures: number;
};

export type ConfigView = {
  settings: SyncSettings;
  hasGoogleCredential: boolean;
  hasPleasanterApiKey: boolean;
  pleasanterApiKeyHint: string | null;
  isEnabled: boolean;
  createdAt: string;
  updatedAt: string;
  state: SyncStateView | null;
  watchChannel: { expiresAt: string } | null;
};

export type AdminUser = {
  id: string;
  loginId: string;
  role: Role;
  isDisabled: boolean;
  lastLoginAt: string | null;
  createdAt: string;
  totpEnabled: boolean;
  invitationPending: boolean;
};

export type AuditEntry = {
  occurredAt: string;
  action: string;
  succeeded: boolean;
  statusCode: number | null;
  actorLoginId: string | null;
  targetType: string | null;
  targetId: string | null;
  detailJson: string | null;
  ipAddress: string | null;
};
