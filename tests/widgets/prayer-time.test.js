// Tests for the Salaty (prayer times) widget's calculation (praytimes.js). Run: node --test tests/widgets/prayer-time.test.js
const test = require('node:test');
const assert = require('node:assert');
const path = require('path');
const PT = require(path.join(__dirname, '..', '..', 'src', 'Crew.App', 'WidgetGallery', 'prayer-time', 'praytimes.js'));

const hm = (ms, tz) => new Intl.DateTimeFormat('en-GB', { timeZone: tz, hour: '2-digit', minute: '2-digit' }).format(ms);
const DAY = { y: 2026, m: 12, d: 23 };

// Expected values from api.aladhan.com for 23 Dec 2026 (same methods); within a minute of rounding.
const CASES = [
  ['Amman, MWL', 31.95, 35.93, 'MWL', 'Asia/Amman', ['06:06', '07:33', '12:35', '15:19', '17:37', '19:00']],
  ['Makkah, Umm al-Qura', 21.42, 39.83, 'Makkah', 'Asia/Riyadh', ['05:33', '06:55', '12:20', '15:24', '17:45', '19:15']],
  ['London, ISNA', 51.51, -0.13, 'ISNA', 'Europe/London', ['06:20', '08:05', '12:00', '13:38', '15:55', '17:39']],
  ['Jakarta, Kemenag', -6.2, 106.85, 'Kemenag', 'Asia/Jakarta', ['04:12', '05:37', '11:52', '15:19', '18:06', '19:22']],
];
const mins = s => { const [h, m] = s.split(':').map(Number); return h * 60 + m; };

for (const [name, lat, lng, method, tz, want] of CASES) {
  test(`times: ${name}`, () => {
    const t = PT.dayTimes(DAY, lat, lng, { method });
    PT.PRAYERS.forEach((k, i) => assert.ok(Math.abs(mins(hm(t[k], tz)) - mins(want[i])) <= 1, `${k}: ${hm(t[k], tz)} vs ${want[i]}`));
  });
}

test('times come in order and on the minute', () => {
  const t = PT.dayTimes(DAY, 31.95, 35.93, { method: 'MWL' });
  for (let i = 1; i < PT.PRAYERS.length; i++) assert.ok(t[PT.PRAYERS[i]] > t[PT.PRAYERS[i - 1]]);
  for (const k of PT.PRAYERS) assert.strictEqual(t[k] % 60000, 0);
});

test('Hanafi Asr is later than standard', () => {
  const a = PT.dayTimes(DAY, 31.95, 35.93, { asr: 'standard' }).asr, b = PT.dayTimes(DAY, 31.95, 35.93, { asr: 'hanafi' }).asr;
  assert.ok(b - a > 30 * 60000);
});

test('Umm al-Qura Isha: 90 minutes after Maghrib, 120 in Ramadan', () => {
  const t = PT.dayTimes(DAY, 21.42, 39.83, { method: 'Makkah' });
  assert.strictEqual(t.isha - t.maghrib, 90 * 60000);
  const r = PT.dayTimes(DAY, 21.42, 39.83, { method: 'Makkah', ramadan: true });
  assert.strictEqual(r.isha - r.maghrib, 120 * 60000);
});

test('adjustments move a prayer by minutes', () => {
  const a = PT.dayTimes(DAY, 31.95, 35.93, {}), b = PT.dayTimes(DAY, 31.95, 35.93, { adjust: { dhuhr: 3, isha: -2 } });
  assert.strictEqual(b.dhuhr - a.dhuhr, 3 * 60000);
  assert.strictEqual(b.isha - a.isha, -2 * 60000);
  assert.strictEqual(b.asr, a.asr);
});

test('high latitude summer still gives every time', () => {
  const t = PT.dayTimes({ y: 2026, m: 6, d: 21 }, 59.33, 18.07, { method: 'MWL' });   // Stockholm
  for (const k of PT.PRAYERS) assert.ok(Number.isFinite(t[k]), k);
  assert.ok(t.fajr < t.sunrise && t.isha > t.maghrib);
});

test('every method gives times', () => {
  for (const m of PT.METHODS) {
    const t = PT.dayTimes(DAY, 31.95, 35.93, { method: m.id });
    for (const k of PT.PRAYERS) assert.ok(Number.isFinite(t[k]), `${m.id} ${k}`);
  }
});

test('ymd follows the place time zone', () => {
  const at = Date.UTC(2026, 11, 23, 22, 30);                     // 01:30 on the 24th in Amman
  assert.deepStrictEqual(PT.ymd(at, 'Asia/Amman'), { y: 2026, m: 12, d: 24 });
  assert.deepStrictEqual(PT.ymd(at, 'America/New_York'), { y: 2026, m: 12, d: 23 });
});

test('hijri date (Umm al-Qura)', () => {
  const h = PT.hijri(DAY);
  assert.strictEqual(h.y, 1448); assert.strictEqual(h.m, 7); assert.strictEqual(h.month, 'Rajab');
});

test('plan: before and at reminders, only ahead and within the horizon', () => {
  const t = PT.dayTimes(DAY, 31.95, 35.93, {});
  const alerts = Object.fromEntries(PT.PRAYERS.map(k => [k, { before: k !== 'sunrise', at: k !== 'sunrise' }]));
  const now = t.dhuhr + 5 * 60000;
  const out = PT.plan([{ date: DAY, t }], { before: 10, alerts, athkarRemind: true }, now, 'Amman', ms => hm(ms, 'Asia/Amman'));
  assert.deepStrictEqual(out.map(r => r.id), ['2026-12-23-asr-before', '2026-12-23-asr-at', '2026-12-23-maghrib-before', '2026-12-23-maghrib-at', '2026-12-23-isha-before', '2026-12-23-isha-at']);
  assert.strictEqual(out[0].at, t.asr - 10 * 60000);
  assert.strictEqual(out[0].title, 'Asr in 10 minutes');
  assert.strictEqual(out[0].text, `${hm(t.asr, 'Asia/Amman')} in Amman`);
  assert.strictEqual(out[1].title, "It's time for Asr");
  assert.deepStrictEqual([out[0].until, out[0].stay], [t.asr, true]);
  assert.deepStrictEqual([out[1].until, out[1].stay], [t.asr + 30 * 60000, false]);
});

test('plan: two weeks ahead, each late one with an end', () => {
  const days = Array.from({ length: PT.PLAN_DAYS + 1 }, (_, i) => { const date = PT.addDays(DAY, i); return { date, t: PT.dayTimes(date, 45.95, -66.67, {}) }; });
  const alerts = Object.fromEntries(PT.PRAYERS.map(k => [k, { before: true, at: true }]));
  const now = days[0].t.isha;
  const out = PT.plan(days, { before: 10, alerts, athkarRemind: true }, now, '', String);
  for (const { date } of days.slice(1, -1)) assert.strictEqual(out.filter(r => r.id.startsWith(PT.key(date) + '-')).length, 13);
  assert.ok(out.every(r => Number.isInteger(r.at) && Number.isInteger(r.until)));  // Crew reads whole milliseconds
  assert.ok(out.every(r => Number.isFinite(r.until) && r.until > r.at));
  assert.strictEqual(new Set(out.map(r => r.id)).size, out.length);
});

test('plan: switched-off alerts and the athkar reminder', () => {
  const t = PT.dayTimes(DAY, 31.95, 35.93, {});
  const alerts = Object.fromEntries(PT.PRAYERS.map(k => [k, { before: false, at: k === 'fajr' }]));
  const out = PT.plan([{ date: DAY, t }], { before: 10, alerts, athkarRemind: true }, t.fajr - 60 * 60000, '', String);
  assert.deepStrictEqual(out.map(r => r.id), ['2026-12-23-fajr-at', '2026-12-23-athkar']);
  assert.ok(out[1].at > t.fajr && out[1].at < t.sunrise);
});
