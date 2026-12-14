import { describe, expect, it } from 'vitest';
import { emptyForm, formFrom, toInt, toSettings } from './configForm';
import type { ConfigView } from './types';

describe('設定の入力欄', () => {
  it('既定は、サーバの既定と同じ値', () => {
    const s = toSettings({ ...emptyForm(), id: 'sales', siteId: '1234', googleCalendarId: 'a@group.calendar.google.com' });
    expect(s.detection).toEqual({ mode: 'polling', intervalSeconds: 60 });
    expect(s.recurrence).toEqual({ mode: 'expand', windowPastDays: 30, windowFutureDays: 365, writeBack: 'instanceOnly' });
    expect(s.mapping).toEqual({ from: 'StartTime', to: 'CompletionTime', title: 'Title', description: 'Body', location: null, recurringEventId: null });
    expect(s.allDay).toBe('auto');
  });

  it('論理削除のときだけ、列と値を送る', () => {
    const base = { ...emptyForm(), logicalColumn: ' ClassA ', logicalValue: 'deleted' };
    expect(toSettings({ ...base, delete: 'logical' }).logicalDelete).toEqual({ column: 'ClassA', value: 'deleted' });
    expect(toSettings({ ...base, delete: 'physical' }).logicalDelete).toBeNull();
  });

  it('空の省略可の欄は null、前後の空白は落とす', () => {
    const s = toSettings({ ...emptyForm(), id: ' x ', description: '  ', location: ' Place ' });
    expect(s.id).toBe('x');
    expect(s.mapping.description).toBeNull();
    expect(s.mapping.location).toBe('Place');
  });

  it('数字でない欄は 0 にして、サーバに不正と言わせる', () => {
    expect(toSettings({ ...emptyForm(), siteId: 'abc' }).siteId).toBe(0);
    expect(toInt('12')).toBe(12);
    expect(toInt(' 7 ')).toBe(7);
    expect(Number.isNaN(toInt('1.5'))).toBe(true);
    expect(Number.isNaN(toInt(''))).toBe(true);
  });

  it('既存の設定から入力欄を作り、戻すと同じになる', () => {
    const view = {
      settings: {
        id: 'sales',
        siteId: 9,
        googleCalendarId: 'a@group.calendar.google.com',
        apiKeyUserTimeZoneId: 'Asia/Tokyo',
        direction: 'googleToPleasanter',
        detection: { mode: 'webhook', intervalSeconds: 120 },
        recurrence: { mode: 'ignore', windowPastDays: 7, windowFutureDays: 90, writeBack: 'none' },
        mapping: { from: 'DateA', to: 'DateB', title: 'Title', description: null, location: 'ClassB', recurringEventId: 'ClassA' },
        allDay: 'always',
        delete: 'logical',
        logicalDelete: { column: 'Status', value: '900' },
      },
    } as unknown as ConfigView;
    expect(toSettings(formFrom(view))).toEqual(view.settings);
  });
});
