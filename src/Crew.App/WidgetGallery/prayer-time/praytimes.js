'use strict';
/* Salaty (prayer times) — the calculation: sun position, the five prayers (+ sunrise) for a day and place, the methods,
   Hijri dates and the reminder plan. No DOM here, so node tests can load it. Based on the PrayTimes.org formulas. */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.PT = factory();
})(typeof self !== 'undefined' ? self : this, function () {
  const PRAYERS = ['fajr', 'sunrise', 'dhuhr', 'asr', 'maghrib', 'isha'];
  const NAMES = { fajr: 'Fajr', sunrise: 'Sunrise', dhuhr: 'Dhuhr', asr: 'Asr', maghrib: 'Maghrib', isha: 'Isha' };

  // fajr/isha: degrees below the horizon; isha "90 min" = minutes after maghrib; maghrib: minutes after sunset or
  // an angle (deg). ramadanIsha: Isha's minutes in Ramadan (Umm al-Qura).
  const METHODS = [
    { id: 'MWL', name: 'Muslim World League', fajr: 18, isha: 17 },
    { id: 'Makkah', name: 'Umm al-Qura, Makkah', fajr: 18.5, isha: '90 min', ramadanIsha: 120 },
    { id: 'Egypt', name: 'Egyptian General Authority', fajr: 19.5, isha: 17.5 },
    { id: 'Jordan', name: 'Ministry of Awqaf, Jordan', fajr: 18, isha: 18 },
    { id: 'Karachi', name: 'University of Islamic Sciences, Karachi', fajr: 18, isha: 18 },
    { id: 'ISNA', name: 'ISNA, North America', fajr: 15, isha: 15 },
    { id: 'Gulf', name: 'Gulf Region', fajr: 19.5, isha: '90 min' },
    { id: 'Dubai', name: 'Dubai', fajr: 18.2, isha: 18.2 },
    { id: 'Kuwait', name: 'Kuwait', fajr: 18, isha: 17.5 },
    { id: 'Qatar', name: 'Qatar', fajr: 18, isha: '90 min' },
    { id: 'Singapore', name: 'Singapore (MUIS)', fajr: 20, isha: 18 },
    { id: 'JAKIM', name: 'Malaysia (JAKIM)', fajr: 20, isha: 18 },
    { id: 'Kemenag', name: 'Indonesia (Kemenag)', fajr: 20, isha: 18 },
    { id: 'Turkey', name: 'Turkey (Diyanet)', fajr: 18, isha: 17 },
    { id: 'Algeria', name: 'Algeria', fajr: 18, isha: 17 },
    { id: 'Morocco', name: 'Morocco', fajr: 19, isha: 17 },
    { id: 'Tunisia', name: 'Tunisia', fajr: 18, isha: 18 },
    { id: 'France', name: 'France (UOIF)', fajr: 12, isha: 12 },
    { id: 'Russia', name: 'Russia', fajr: 16, isha: 15 },
    { id: 'Tehran', name: 'Tehran, Institute of Geophysics', fajr: 17.7, isha: 14, maghrib: 4.5 },
    { id: 'Jafari', name: 'Shia Ithna Ashari (Jafari)', fajr: 16, isha: 14, maghrib: 4 },
  ];
  const method = id => METHODS.find(m => m.id === id) || METHODS[0];
  const methodFacts = m => `Fajr ${m.fajr}°  ·  Isha ${typeof m.isha === 'string' ? m.isha : m.isha + '°'}`;

  // ---------------------------------------------------------------- degree maths
  const rad = d => d * Math.PI / 180, deg = r => r * 180 / Math.PI;
  const sin = d => Math.sin(rad(d)), cos = d => Math.cos(rad(d)), tan = d => Math.tan(rad(d));
  const asin = x => deg(Math.asin(x)), acos = x => deg(Math.acos(x)), atan2 = (y, x) => deg(Math.atan2(y, x));
  const acot = x => deg(Math.atan(1 / x));
  const fix = (a, b) => { a = a - b * Math.floor(a / b); return a < 0 ? a + b : a; };
  const fixAngle = a => fix(a, 360), fixHour = h => fix(h, 24);
  const diff = (a, b) => fixHour(b - a);

  function julian(y, m, d) {
    if (m <= 2) { y -= 1; m += 12; }
    const A = Math.floor(y / 100), B = 2 - A + Math.floor(A / 4);
    return Math.floor(365.25 * (y + 4716)) + Math.floor(30.6001 * (m + 1)) + d + B - 1524.5;
  }

  function sunPosition(jd) {
    const D = jd - 2451545.0;
    const g = fixAngle(357.529 + 0.98560028 * D);
    const q = fixAngle(280.459 + 0.98564736 * D);
    const L = fixAngle(q + 1.915 * sin(g) + 0.020 * sin(2 * g));
    const e = 23.439 - 0.00000036 * D;
    const RA = atan2(cos(e) * sin(L), cos(L)) / 15;
    return { declination: asin(sin(e) * sin(L)), equation: q / 15 - fixHour(RA) };
  }

  /**
   * The day's times as epoch milliseconds (exact, not rounded).
   * date {y, m, d} is the calendar day at the place; o {method, asr: 'standard'|'hanafi', adjust: {fajr: min, ...}, ramadan}.
   */
  function times(date, lat, lng, o = {}) {
    const m = method(o.method);
    const jDate = julian(date.y, date.m, date.d) - lng / (15 * 24);
    const midDay = t => fixHour(12 - sunPosition(jDate + t).equation);
    const angleTime = (angle, t, ccw) => {
      const decl = sunPosition(jDate + t).declination;
      const x = (-sin(angle) - sin(decl) * sin(lat)) / (cos(decl) * cos(lat));
      const T = acos(x) / 15;
      return midDay(t) + (ccw ? -T : T);
    };
    const asrTime = (factor, t) => {
      const decl = sunPosition(jDate + t).declination;
      return angleTime(-acot(factor + tan(Math.abs(lat - decl))), t);
    };
    const isMin = v => typeof v === 'string';
    const mins = v => parseFloat(v);
    const ishaV = o.ramadan && m.ramadanIsha ? m.ramadanIsha + ' min' : m.isha;
    const maghribV = m.maghrib == null ? '0 min' : m.maghrib;

    // one refinement pass from rough guesses (day portions)
    const p = { fajr: 5, sunrise: 6, dhuhr: 12, asr: 13, sunset: 18, maghrib: 18, isha: 18 };
    for (const k in p) p[k] /= 24;
    const t = {
      fajr: angleTime(m.fajr, p.fajr, true),
      sunrise: angleTime(0.833, p.sunrise, true),
      dhuhr: midDay(p.dhuhr),
      asr: asrTime(o.asr === 'hanafi' ? 2 : 1, p.asr),
      sunset: angleTime(0.833, p.sunset),
      maghrib: isMin(maghribV) ? NaN : angleTime(maghribV, p.maghrib),
      isha: isMin(ishaV) ? NaN : angleTime(ishaV, p.isha),
    };
    // local solar time -> UTC hours
    for (const k in t) t[k] -= lng / 15;
    if (isMin(maghribV)) t.maghrib = t.sunset + mins(maghribV) / 60;
    if (isMin(ishaV)) t.isha = t.maghrib + mins(ishaV) / 60;

    // high latitudes (angle-based): when the sun never gets low enough, cap by a portion of the night
    const night = diff(t.sunset, t.sunrise);
    const capped = (time, base, angle, ccw) => {
      const portion = angle / 60 * night;
      const gap = ccw ? diff(time, base) : diff(base, time);
      return (isNaN(time) || gap > portion) ? base + (ccw ? -portion : portion) : time;
    };
    t.fajr = capped(t.fajr, t.sunrise, m.fajr, true);
    if (!isMin(ishaV)) t.isha = capped(t.isha, t.sunset, ishaV, false);
    if (!isMin(maghribV)) t.maghrib = capped(t.maghrib, t.sunset, maghribV, false);

    const day0 = Date.UTC(date.y, date.m - 1, date.d);
    const adj = o.adjust || {};
    const out = {};
    for (const k of PRAYERS) out[k] = day0 + (t[k] + (+adj[k] || 0) / 60) * 3.6e6;
    return out;
  }

  /** Rounded to the minute, the way the times are shown and alerted. */
  function dayTimes(date, lat, lng, o) {
    const t = times(date, lat, lng, o);
    for (const k of PRAYERS) t[k] = Math.round(t[k] / 60000) * 60000;
    return t;
  }

  // ---------------------------------------------------------------- dates in a time zone
  const fmtCache = new Map();
  const dtf = (key, opts) => { let f = fmtCache.get(key); if (!f) { f = new Intl.DateTimeFormat('en-US', opts); fmtCache.set(key, f); } return f; };
  const parts = (f, ms) => Object.fromEntries(f.formatToParts(new Date(ms)).map(p => [p.type, p.value]));

  /** The calendar day {y, m, d} at the place's time zone for an instant. */
  function ymd(ms, tz) {
    const p = parts(dtf('ymd|' + tz, { timeZone: tz, year: 'numeric', month: 'numeric', day: 'numeric' }), ms);
    return { y: +p.year, m: +p.month, d: +p.day };
  }
  const addDays = (date, n) => { const x = new Date(Date.UTC(date.y, date.m - 1, date.d + n)); return { y: x.getUTCFullYear(), m: x.getUTCMonth() + 1, d: x.getUTCDate() }; };
  const key = date => `${date.y}-${String(date.m).padStart(2, '0')}-${String(date.d).padStart(2, '0')}`;
  const weekday = date => new Date(Date.UTC(date.y, date.m - 1, date.d)).getUTCDay();

  const HIJRI_MONTHS = ['Muharram', 'Safar', 'Rabi I', 'Rabi II', 'Jumada I', 'Jumada II', 'Rajab', "Sha'ban", 'Ramadan', 'Shawwal', "Dhu al-Qa'dah", 'Dhu al-Hijjah'];
  /** Umm al-Qura Hijri date of a calendar day: {y, m, d, month}. */
  function hijri(date) {
    const f = dtf('hijri', { timeZone: 'UTC', calendar: 'islamic-umalqura', year: 'numeric', month: 'numeric', day: 'numeric' });
    const p = parts(f, Date.UTC(date.y, date.m - 1, date.d, 12));
    const m = parseInt(p.month, 10), y = parseInt(p.year, 10), d = parseInt(p.day, 10);
    return { y, m, d, month: HIJRI_MONTHS[m - 1] || '' };
  }

  // ---------------------------------------------------------------- reminders
  /**
   * The reminders wanted from now on: [{id, at, title, text}].
   * days: [{date, t}] (dayTimes per day, soonest first); s: {before, alerts: {fajr: {before, at}}, athkarRemind};
   * place: shown in the text; clock(ms): "2:21 PM"; horizon: how far ahead (ms).
   */
  const PLAN_DAYS = 14, LATE = 30 * 60000;
  function plan(days, s, now, place, clock, horizon = PLAN_DAYS * 864e5) {
    const out = [];
    const where = place ? ` in ${place}` : '';
    for (const { date, t } of days) {
      for (const k of PRAYERS) {
        const a = (s.alerts && s.alerts[k]) || {};
        const at = t[k], name = NAMES[k];
        if (a.before && s.before > 0) out.push({ id: `${key(date)}-${k}-before`, at: at - s.before * 60000, until: at, stay: true,
          title: `${name} in ${s.before} minutes`, text: `${clock(at)}${where}` });
        if (a.at) out.push({ id: `${key(date)}-${k}-at`, at, until: at + LATE, stay: false,
          title: k === 'sunrise' ? 'Sunrise: Fajr time has ended' : `It's time for ${name}`, text: `${clock(at)}${where}` });
      }
      if (s.athkarRemind) {
        const at = Math.min(t.fajr + 20 * 60000, t.sunrise - 5 * 60000);
        out.push({ id: `${key(date)}-athkar`, at, until: t.sunrise, stay: false, title: 'Morning athkar', text: 'A few minutes for the morning athkar' });
      }
    }
    return out.filter(r => r.at > now && r.at <= now + horizon).sort((a, b) => a.at - b.at);
  }

  return { PRAYERS, NAMES, METHODS, method, methodFacts, times, dayTimes, ymd, addDays, key, weekday, hijri, HIJRI_MONTHS, plan, PLAN_DAYS };
});
