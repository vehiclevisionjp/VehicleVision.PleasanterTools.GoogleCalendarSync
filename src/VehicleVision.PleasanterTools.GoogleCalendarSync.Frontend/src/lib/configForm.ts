import type { ConfigView, SyncSettings } from './types';

/** 画面の入力欄の値（数値も文字列で持つ。入力途中の空を許すため）。 */
export type ConfigForm = {
  id: string;
  siteId: string;
  googleCalendarId: string;
  apiKeyUserTimeZoneId: string;
  direction: SyncSettings['direction'];
  detectionMode: SyncSettings['detection']['mode'];
  intervalSeconds: string;
  recurrenceMode: SyncSettings['recurrence']['mode'];
  windowPastDays: string;
  windowFutureDays: string;
  writeBack: SyncSettings['recurrence']['writeBack'];
  allDay: SyncSettings['allDay'];
  delete: SyncSettings['delete'];
  logicalColumn: string;
  logicalValue: string;
  from: string;
  to: string;
  title: string;
  description: string;
  location: string;
  recurringEventId: string;
};

/** 新規の既定（サーバの SyncSettings の既定と同じ値）。 */
export function emptyForm(): ConfigForm {
  return {
    id: '',
    siteId: '',
    googleCalendarId: '',
    apiKeyUserTimeZoneId: 'Asia/Tokyo',
    direction: 'both',
    detectionMode: 'polling',
    intervalSeconds: '60',
    recurrenceMode: 'expand',
    windowPastDays: '30',
    windowFutureDays: '365',
    writeBack: 'instanceOnly',
    allDay: 'auto',
    delete: 'logical',
    logicalColumn: '',
    logicalValue: '',
    from: 'StartTime',
    to: 'CompletionTime',
    title: 'Title',
    description: 'Body',
    location: '',
    recurringEventId: '',
  };
}

/** 既存の設定から入力欄の値を作る。 */
export function formFrom(view: ConfigView): ConfigForm {
  const s = view.settings;
  return {
    id: s.id,
    siteId: String(s.siteId),
    googleCalendarId: s.googleCalendarId,
    apiKeyUserTimeZoneId: s.apiKeyUserTimeZoneId,
    direction: s.direction,
    detectionMode: s.detection.mode,
    intervalSeconds: String(s.detection.intervalSeconds),
    recurrenceMode: s.recurrence.mode,
    windowPastDays: String(s.recurrence.windowPastDays),
    windowFutureDays: String(s.recurrence.windowFutureDays),
    writeBack: s.recurrence.writeBack,
    allDay: s.allDay,
    delete: s.delete,
    logicalColumn: s.logicalDelete?.column ?? '',
    logicalValue: s.logicalDelete?.value ?? '',
    from: s.mapping.from,
    to: s.mapping.to,
    title: s.mapping.title,
    description: s.mapping.description ?? '',
    location: s.mapping.location ?? '',
    recurringEventId: s.mapping.recurringEventId ?? '',
  };
}

/** 数字だけの文字列を整数にする。空・数字以外は NaN。 */
export function toInt(text: string): number {
  return /^\s*-?\d+\s*$/.test(text) ? Number.parseInt(text, 10) : Number.NaN;
}

const orNull = (text: string): string | null => (text.trim() === '' ? null : text.trim());

/**
 * 入力欄の値から、サーバへ送る設定を作る。内容の検証はサーバが行う（ここでは形だけ）。
 * 数字でない欄は NaN のまま送らず、null にして、サーバに「不正」と言わせる。
 */
export function toSettings(form: ConfigForm): SyncSettings {
  const int = (text: string): number => {
    const value = toInt(text);
    return Number.isNaN(value) ? 0 : value;
  };

  return {
    id: form.id.trim(),
    siteId: int(form.siteId),
    googleCalendarId: form.googleCalendarId.trim(),
    apiKeyUserTimeZoneId: form.apiKeyUserTimeZoneId.trim(),
    direction: form.direction,
    detection: { mode: form.detectionMode, intervalSeconds: int(form.intervalSeconds) },
    recurrence: {
      mode: form.recurrenceMode,
      windowPastDays: int(form.windowPastDays),
      windowFutureDays: int(form.windowFutureDays),
      writeBack: form.writeBack,
    },
    mapping: {
      from: form.from.trim(),
      to: form.to.trim(),
      title: form.title.trim(),
      description: orNull(form.description),
      location: orNull(form.location),
      recurringEventId: orNull(form.recurringEventId),
    },
    allDay: form.allDay,
    delete: form.delete,
    logicalDelete: form.delete === 'logical' ? { column: form.logicalColumn.trim(), value: form.logicalValue.trim() } : null,
  };
}
