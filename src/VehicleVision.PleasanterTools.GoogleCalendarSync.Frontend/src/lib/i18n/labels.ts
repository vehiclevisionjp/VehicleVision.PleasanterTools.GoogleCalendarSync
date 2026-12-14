import type { Role } from '../types';
import type { MessageKey } from './messages';

/** 列挙の値 → 文言のキー。 */
export const DIRECTION_LABELS = { both: 'dirBoth', googleToPleasanter: 'dirGoogleToPleasanter', pleasanterToGoogle: 'dirPleasanterToGoogle' } as const satisfies Record<string, MessageKey>;
export const DETECTION_LABELS = { polling: 'detPolling', webhook: 'detWebhook' } as const satisfies Record<string, MessageKey>;
export const RECURRENCE_LABELS = { expand: 'recExpand', ignore: 'recIgnore' } as const satisfies Record<string, MessageKey>;
export const WRITEBACK_LABELS = { instanceOnly: 'wbInstanceOnly', none: 'wbNone' } as const satisfies Record<string, MessageKey>;
export const ALLDAY_LABELS = { auto: 'adAuto', always: 'adAlways', never: 'adNever' } as const satisfies Record<string, MessageKey>;
export const DELETE_LABELS = { physical: 'delPhysical', logical: 'delLogical' } as const satisfies Record<string, MessageKey>;
export const ROLE_LABELS: Record<Role, MessageKey> = { Administrator: 'roleAdministrator', Viewer: 'roleViewer' };
