'use strict';
/* Time & Balance — clocked hours, reports, where the time went, and balance suggestions. */
(() => {
  const crew = window.crew;
  if (!crew) return;

  // ---------------------------------------------------------------- helpers
  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => [...r.querySelectorAll(s)];
  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const pad = n => String(n).padStart(2, '0');
  const sum = a => a.reduce((x, y) => x + (+y || 0), 0);
  const clamp = (v, a, b) => Math.max(a, Math.min(b, v));
  const HOUR = 3.6e6, DAYMS = 864e5;
  const dk = t => { const d = new Date(t); return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`; };
  const parseDk = k => { const [y, m, d] = k.split('-').map(Number); return new Date(y, m - 1, d); };
  const addDays = (d, n) => { const x = new Date(d); x.setDate(x.getDate() + n); return x; };
  const todayK = () => dk(Date.now());
  const dayStart = k => parseDk(k).getTime();
  const toMs = v => {
    if (v == null || v === '') return null;
    if (typeof v === 'number') return v < 1e12 ? v * 1000 : v;
    const t = Date.parse(String(v).replace(/([+-]\d\d)(\d\d)$/, '$1:$2'));
    return isNaN(t) ? null : t;
  };
  const fmtH = h => { const m = Math.round((+h || 0) * 60); if (m <= 0) return '0m'; const a = Math.floor(m / 60), b = m % 60; return a ? (b ? `${a}h ${pad(b)}m` : `${a}h`) : `${b}m`; };
  const fmtSigned = h => (Math.round(h * 60) === 0 ? '±' : h < 0 ? '−' : '+') + fmtH(Math.abs(h));
  const fmtClock = t => t ? new Date(t).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' }) : '—';
  const fmtMinOfDay = m => m == null ? '—' : fmtClock(new Date(2000, 0, 1, Math.floor(m / 60), Math.round(m % 60)).getTime());
  const fmtHour = h => new Date(2000, 0, 1, h % 24).toLocaleTimeString([], { hour: 'numeric' });
  const fmtDay = k => parseDk(k).toLocaleDateString([], { weekday: 'short', day: 'numeric', month: 'short' });
  const minOfDay = t => { const d = new Date(t); return d.getHours() * 60 + d.getMinutes(); };
  const dur = ms => { if (!(ms > 0)) return '0:00:00'; const s = Math.floor(ms / 1000); return `${Math.floor(s / 3600)}:${pad(Math.floor(s / 60) % 60)}:${pad(s % 60)}`; };
  const rel = t => { const m = Math.round((Date.now() - t) / 60000); return m < 1 ? 'just now' : m < 60 ? `${m} min ago` : m < 1440 ? `${Math.round(m / 60)} h ago` : `${Math.round(m / 1440)} days ago`; };
  const ic = (code, cls = '') => `<span class="ico ${cls}" aria-hidden="true">&#x${code};</span>`;
  const WD = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
  const avg = a => a.length ? sum(a) / a.length : null;
  const errText = e => (e && (e.message || e.error)) || String(e || 'Something went wrong');
  const jiraErr = r => (r && r.body && ((r.body.errorMessages || [])[0] || (r.body.errors && Object.values(r.body.errors)[0]))) || `Jira returned ${r && r.status}`;

  // Validated categorical palette (light / dark steps), used for series identity.
  const PAL = {
    light: ['#257de0', '#f47230', '#00b894', '#f2a600', '#ee7fac', '#008a17', '#6a4ce2', '#ec4647'],
    dark: ['#338ced', '#e76624', '#00a888', '#d28e05', '#e24d8b', '#0aac23', '#9887ef', '#eb6263'],
  };
  const isDark = () => (ctx.theme && typeof ctx.theme.dark === 'boolean') ? ctx.theme.dark : matchMedia('(prefers-color-scheme: dark)').matches;
  const pal = i => (isDark() ? PAL.dark : PAL.light)[i % 8];
  const inkOn = i => (i % 8) === 3 ? '#0b0b0b' : '#ffffff';
  const C_TRACK = () => pal(0), C_JIRA = () => pal(1);

  // ---------------------------------------------------------------- state
  const DEF = {
    v: 1, days: {}, meta: {}, colors: {}, pin: null, local: null, lastTick: 0, ai: null,
    settings: { target: 8, workDays: [1, 2, 3, 4, 5], lateHour: 19, breakGoal: 30 },
    ui: { view: 'today', range: 'week', src: 'tracked' },
  };
  let S = JSON.parse(JSON.stringify(DEF));
  let ctx = {};
  let myIssues = [];                 // open issues assigned to me
  let wl = null;                     // Jira worklogs: { from, byDay: {dk: {KEY: hours}}, at }
  let me = null;                     // accountId
  const ui = { view: 'today', range: 'week', src: 'tracked', confirmLog: null, busyClock: false, aiBusy: false, aiErr: null, aiTried: false, sheet: null, pickQ: '', pickRes: null, pickBusy: false, loadMine: false, loadWl: false, wlErr: null, clearArm: false };
  let ctxAt = 0;                     // when ctx (and its clock) was read

  let saveT = null;
  const save = () => { clearTimeout(saveT); saveT = setTimeout(() => { S.ui = { view: ui.view, range: ui.range, src: ui.src }; Promise.resolve(crew.storage.set('tb-state', S)).catch(() => {}); }, 700); };

  async function load() {
    let saved = null;
    try { saved = await crew.storage.get('tb-state'); } catch { /* first run */ }
    if (saved && typeof saved === 'object') {
      S = Object.assign(JSON.parse(JSON.stringify(DEF)), saved);
      S.settings = Object.assign({}, DEF.settings, saved.settings || {});
      S.ui = Object.assign({}, DEF.ui, saved.ui || {});
    }
    ui.view = S.ui.view; ui.range = S.ui.range; ui.src = S.ui.src;
    // keep ~13 months of history
    const cut = dk(addDays(new Date(), -400));
    for (const k of Object.keys(S.days)) if (k < cut) delete S.days[k];
  }

  const day = k => S.days[k] || (S.days[k] = { clockH: 0, workMin: 0, breakMin: 0, first: null, last: null, tasks: {}, events: [], logged: {} });
  const isWorkday = k => S.settings.workDays.includes(parseDk(k).getDay());
  const remember = t => {
    if (!t || !t.key || String(t.key).startsWith('_')) return;
    const o = S.meta[t.key] || {};
    S.meta[t.key] = { summary: t.summary || o.summary || '', status: t.status || o.status || '', type: t.type || o.type || '' };
  };
  const projColor = p => {
    if (!(p in S.colors)) { const used = Object.keys(S.colors).length; if (used >= 8) return null; S.colors[p] = used; save(); }
    return S.colors[p];
  };

  // ---------------------------------------------------------------- clock
  function clock() {
    if (ctx.clock) return { src: 'teams', state: ctx.clock.state || 'out', since: toMs(ctx.clock.since), todayHours: +ctx.clock.todayHours || 0 };
    const l = S.local || { state: 'out', since: null };
    return { src: 'local', state: l.state, since: l.since, todayHours: null };
  }

  function segments(k, now = Date.now()) {
    const d = S.days[k]; if (!d) return [];
    const ev = d.events.slice().sort((a, b) => a.t - b.t);
    const end = dayStart(k) + DAYMS, out = [];
    ev.forEach((e, i) => {
      if (e.type === 'out') return;
      const b = i < ev.length - 1 ? ev[i + 1].t : (k === todayK() ? now : Math.max(d.last || e.t, e.t));
      if (b > e.t) out.push({ type: e.type, a: e.t, b: Math.min(b, end) });
    });
    return out;
  }
  const segSum = (k, type) => sum(segments(k).filter(s => s.type === type).map(s => (s.b - s.a) / HOUR));

  // Hours worked today: Crew's whole-day total from the Teams clock (see hours.js), or the widget's own clock.
  function liveToday() {
    const c = clock();
    if (c.src === 'local') return segSum(todayK(), 'in');
    return TBHours.today(c, ctxAt, Date.now(), (S.days[todayK()] || {}).workMin);
  }

  // Which task(s) the current clocked-in time belongs to.
  function activeTasks() {
    if (S.pin) return { src: 'pinned', list: [S.pin] };
    const prog = myIssues.filter(i => i.cat === 'indeterminate');
    const f = ctx.focusedIssue;
    const pf = f && prog.find(i => i.key === f.key);
    if (pf) return { src: 'focused', list: [pf] };
    if (prog.length) return { src: 'progress', list: prog.slice(0, 3) };
    if (f && f.key) return { src: 'viewing', list: [{ key: f.key, summary: f.summary, status: f.status, type: f.type }] };
    return { src: 'none', list: [] };
  }

  // Add the time since the last tick to today, under the state that was true during it.
  function accumulate() {
    const now = Date.now(), dt = S.lastTick ? now - S.lastTick : 0;
    S.lastTick = now;
    if (dt <= 0 || dt > 10 * 60000) return;
    const c = clock(), d = day(todayK()), min = dt / 60000;
    if (c.state === 'in') {
      d.workMin += min;
      const a = activeTasks();
      if (!a.list.length) d.tasks._none = (d.tasks._none || 0) + min;
      else for (const t of a.list) { d.tasks[t.key] = (d.tasks[t.key] || 0) + min / a.list.length; remember(t); }
    } else if (c.state === 'break') d.breakMin += min;
  }

  // Record clock state changes as today's events (for the timeline, start/end and breaks).
  function syncEvents() {
    const c = clock(), k = todayK(), d = day(k), now = Date.now();
    const last = d.events[d.events.length - 1];
    const lastType = last ? last.type : 'out';
    if (c.state === lastType) return;
    let t = c.since && c.since <= now ? c.since : now;
    if (t < dayStart(k)) t = dayStart(k);
    if (last && t < last.t) t = now;
    d.events.push({ t, type: c.state });
    if (d.events.length > 200) d.events.splice(0, d.events.length - 200);
  }

  function updateDay() {
    const c = clock(), now = Date.now(), k = todayK(), d = day(k);
    const segs = segments(k, now);
    const firstIn = segs.find(s => s.type === 'in');
    if (firstIn) d.first = d.first ? Math.min(d.first, firstIn.a) : firstIn.a;
    if (c.state === 'in' || c.state === 'break') d.last = now;
    else if (segs.length) d.last = Math.max(d.last || 0, segs[segs.length - 1].b);
    const h = liveToday();
    if (!d.first && h > 0.05 && c.state === 'in' && c.since) d.first = Math.max(dayStart(k), c.since);
    d.breakMin = Math.max(d.breakMin, segSum(k, 'break') * 60);
    if (c.src === 'local' || h > 0) d.clockH = h;   // a clock-out never wipes the day
  }

  let tickP = null;
  function tick() {
    if (tickP) return tickP;
    tickP = (async () => {
      try {
        accumulate();
        await refreshCtx();
        syncEvents();
        updateDay();
        save();
        updateTabButtons();
        render();
      } catch (e) { console.error(e); } finally { tickP = null; }
    })();
    return tickP;
  }

  async function refreshCtx() {
    try { const c = await crew.context(); if (c) { ctx = c; ctxAt = Date.now(); } } catch { /* keep last */ }
    if (ctx.user && ctx.user.accountId) me = ctx.user.accountId;
  }

  function onClockEvent(c) {
    accumulate();
    if (c && typeof c === 'object' && c.state) { ctx.clock = c; ctxAt = Date.now(); }
    syncEvents(); updateDay(); save(); updateTabButtons(); render();
    tick();
  }

  async function doClock(action) {
    const c = clock();
    if (c.src === 'teams') {
      ui.busyClock = true; render();
      try { await crew.clock(action); } catch (e) { toast('Clock: ' + errText(e)); }
      ui.busyClock = false;
      await tick();
      return;
    }
    accumulate();
    const st = action === 'in' ? 'in' : action === 'out' ? 'out' : (c.state === 'break' ? 'in' : 'break');
    S.local = { state: st, since: Date.now() };
    syncEvents(); updateDay(); save(); updateTabButtons(); render();
  }

  let tabSt = null;
  function updateTabButtons() {
    const st = clock().state; if (st === tabSt) return; tabSt = st;
    const b = st === 'out' ? { id: 'in', icon: '\uE768', label: 'Clock in' }
      : st === 'in' ? { id: 'break', icon: '\uE769', label: 'Take a break' }
        : { id: 'break', icon: '\uE768', label: 'End break' };
    Promise.resolve(crew.tabButtons([b])).catch(() => {});
  }

  async function setPin(p) {
    accumulate();
    S.pin = p ? { key: p.key, summary: p.summary || '', status: p.status || '', type: p.type || '' } : null;
    if (p) remember(p);
    save(); render();
  }

  // ---------------------------------------------------------------- Jira
  const norm = i => ({ key: i.key, summary: (i.fields && i.fields.summary) || '', status: (i.fields && i.fields.status && i.fields.status.name) || '', cat: (i.fields && i.fields.status && i.fields.status.statusCategory && i.fields.status.statusCategory.key) || '', type: (i.fields && i.fields.issuetype && i.fields.issuetype.name) || '' });

  async function jql(q, fields, max = 100) {
    const out = []; let token = null, guard = 0;
    do {
      let p = `/rest/api/3/search/jql?jql=${encodeURIComponent(q)}&fields=${fields}&maxResults=${Math.min(100, max)}`;
      if (token) p += `&nextPageToken=${encodeURIComponent(token)}`;
      const r = await crew.jira('GET', p);
      if (!r || r.status >= 400) throw new Error(jiraErr(r));
      const b = r.body || {};
      out.push(...(b.issues || []));
      token = b.nextPageToken && b.isLast !== true ? b.nextPageToken : null;
    } while (token && out.length < max && ++guard < 10);
    return out;
  }

  async function pool(items, n, fn) {
    let i = 0;
    await Promise.all(Array.from({ length: Math.min(n, items.length) }, async () => { while (i < items.length) { const x = items[i++]; try { await fn(x); } catch (e) { console.warn(e); } } }));
  }

  async function loadMine() {
    if (ui.loadMine) return; ui.loadMine = true; spinRefresh();
    try {
      const iss = await jql('assignee = currentUser() AND statusCategory != Done ORDER BY updated DESC', 'summary,status,issuetype', 60);
      myIssues = iss.map(norm); myIssues.forEach(remember);
      if (S.pin) { const p = myIssues.find(i => i.key === S.pin.key); if (p) Object.assign(S.pin, { summary: p.summary, status: p.status }); }
      save();
    } catch (e) { console.warn('loadMine', e); }
    ui.loadMine = false; spinRefresh(); render();
  }

  function worklogFrom() {
    const t = new Date(); t.setHours(0, 0, 0, 0);
    const a = new Date(t.getFullYear(), t.getMonth() - 1, 1), b = addDays(t, -62);
    return a < b ? a : b;
  }

  async function loadWorklogs() {
    if (ui.loadWl) return; ui.loadWl = true; spinRefresh();
    try {
      if (!me) { const r = await crew.jira('GET', '/rest/api/3/myself'); if (r && r.status < 400 && r.body) me = r.body.accountId; }
      const from = worklogFrom(), fromK = dk(from), fromMs = from.getTime();
      const iss = await jql(`worklogAuthor = currentUser() AND worklogDate >= "${fromK}" ORDER BY updated DESC`, 'summary,status,issuetype,worklog', 300);
      const byDay = {};
      await pool(iss, 4, async i => {
        remember(norm(i));
        const w = (i.fields && i.fields.worklog) || {};
        let logs = w.worklogs || [];
        if ((w.total || 0) > logs.length) {
          const r = await crew.jira('GET', `/rest/api/3/issue/${encodeURIComponent(i.key)}/worklog?startedAfter=${fromMs}&maxResults=5000`);
          if (r && r.status < 400 && r.body) logs = r.body.worklogs || logs;
        }
        for (const x of logs) {
          if (me && (!x.author || x.author.accountId !== me)) continue;
          const t = toMs(x.started); if (!t || t < fromMs) continue;
          const k = dk(t); (byDay[k] = byDay[k] || {});
          byDay[k][i.key] = (byDay[k][i.key] || 0) + (x.timeSpentSeconds || 0) / 3600;
        }
      });
      wl = { from: fromK, byDay, at: Date.now() }; ui.wlErr = null; save();
    } catch (e) { ui.wlErr = errText(e); console.warn('worklogs', e); }
    ui.loadWl = false; spinRefresh(); render();
  }

  const refreshJira = () => Promise.all([loadMine(), loadWorklogs()]);
  const spinRefresh = () => { const b = $('#btnRefresh'); if (b) b.classList.toggle('spin', ui.loadMine || ui.loadWl); };

  function jiraTime(ms) {
    const d = new Date(ms), off = -d.getTimezoneOffset(), a = Math.abs(off);
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}.000${off >= 0 ? '+' : '-'}${pad(Math.floor(a / 60))}${pad(a % 60)}`;
  }

  async function logWork(key, minutes) {
    const secs = Math.max(60, Math.round(minutes) * 60), now = Date.now();
    const started = jiraTime(Math.max(dayStart(todayK()), now - secs * 1000));
    try {
      const r = await crew.jira('POST', `/rest/api/3/issue/${encodeURIComponent(key)}/worklog`, { timeSpentSeconds: secs, started });
      if (!r || r.status >= 400) throw new Error(jiraErr(r));
      const d = day(todayK()); d.logged[key] = (d.logged[key] || 0) + secs / 60;
      if (wl) { const t = (wl.byDay[todayK()] = wl.byDay[todayK()] || {}); t[key] = (t[key] || 0) + secs / 3600; }
      save(); toast(`Logged ${fmtH(secs / 3600)} on ${key}`);
      setTimeout(loadWorklogs, 4000);
    } catch (e) { toast(`Couldn't log work on ${key}: ${errText(e)}`); }
    ui.confirmLog = null; render();
  }

  // ---------------------------------------------------------------- data shaping
  function rangeDays(r) {
    const t = new Date(); t.setHours(0, 0, 0, 0);
    const dow = (t.getDay() + 6) % 7;
    let a, b = t;
    if (r === 'week') { a = addDays(t, -dow); b = addDays(a, 6); }
    else if (r === 'lastweek') { a = addDays(t, -dow - 7); b = addDays(a, 6); }
    else if (r === 'month') { a = new Date(t.getFullYear(), t.getMonth(), 1); b = new Date(t.getFullYear(), t.getMonth() + 1, 0); }
    else if (r === 'lastmonth') { a = new Date(t.getFullYear(), t.getMonth() - 1, 1); b = new Date(t.getFullYear(), t.getMonth(), 0); }
    else { a = addDays(t, -29); }
    const out = []; for (let d = new Date(a); d <= b; d = addDays(d, 1)) out.push(dk(d));
    return out;
  }
  const lastNDays = (n, includeToday = true) => { const out = []; for (let i = n - (includeToday ? 1 : 0); i >= (includeToday ? 0 : 1); i--) out.push(dk(addDays(new Date(), -i))); return out; };

  function dayInfo(k) {
    const d = S.days[k], T = todayK();
    const jt = wl && wl.byDay[k] ? wl.byDay[k] : null;
    const jira = jt ? sum(Object.values(jt)) : 0;
    const clockH = k === T ? liveToday() : d ? (d.clockH || (d.workMin || 0) / 60) : 0;
    const hours = clockH > 0.01 ? clockH : jira;
    const tasks = d ? d.tasks : {};
    return { k, d, jira, jt: jt || {}, clock: clockH, hours, src: clockH > 0.01 ? 'clock' : jira > 0 ? 'jira' : 'none', first: d && d.first, last: d && d.last, breakMin: d ? d.breakMin || 0 : 0, tasks };
  }

  function stats(keys) {
    const T = todayK(), t = S.settings.target;
    const past = keys.filter(k => k <= T);
    const infos = past.map(dayInfo);
    const worked = infos.filter(i => i.hours > 0.05);
    const total = sum(infos.map(i => i.hours));
    const clockTot = sum(infos.map(i => i.clock)), jiraTot = sum(infos.map(i => i.jira));
    const wdays = past.filter(isWorkday).length;
    const open = clock().state !== 'out';
    const due = TBHours.due(past, { today: T, target: t, isWorkday, open, hoursToday: past.includes(T) ? dayInfo(T).hours : 0 });
    const timed = worked.filter(i => i.first && i.last && i.src === 'clock' && !(i.k === T && open));
    const longest = worked.reduce((m, i) => (!m || i.hours > m.hours ? i : m), null);
    let streak = 0, run = 0;
    for (const i of infos) { run = i.hours > 0.25 ? run + 1 : 0; streak = Math.max(streak, run); }
    const tracked = worked.filter(i => i.d && i.d.workMin > 60);
    return {
      past, infos, worked, total, clockTot, jiraTot, wdays, target: due,
      avg: worked.length ? total / worked.length : 0,
      longest,
      long: worked.filter(i => i.hours > t + 2),
      late: timed.filter(i => minOfDay(i.last) >= S.settings.lateHour * 60 || dk(i.last) !== i.k),
      weekend: worked.filter(i => !isWorkday(i.k)),
      avgStart: avg(timed.map(i => minOfDay(i.first))),
      avgEnd: avg(timed.map(i => minOfDay(i.last))),
      avgBreak: avg(tracked.map(i => i.breakMin)),
      lowBreak: tracked.filter(i => i.clock > 6 && i.breakMin < 15),
      streak,
      avgTasks: avg(tracked.map(i => Object.keys(i.tasks).filter(x => !x.startsWith('_') && i.tasks[x] >= 10).length)),
    };
  }

  function taskAgg(keys) {
    const agg = {};
    const add = (key, f, v, k) => { const o = agg[key] || (agg[key] = { key, min: 0, jira: 0, days: new Set() }); o[f] += v; if (v > 0.5) o.days.add(k); };
    for (const k of keys) {
      const i = dayInfo(k); let tr = 0;
      for (const [key, m] of Object.entries(i.tasks)) { add(key, 'min', m, k); tr += m; }
      const un = i.clock * 60 - tr; if (un >= 5) add('_untracked', 'min', un, k);
      for (const [key, h] of Object.entries(i.jt)) add(key, 'jira', h * 60, k);
    }
    return agg;
  }

  // ---------------------------------------------------------------- balance
  function balance() {
    const keys = lastNDays(14, false);
    const s = stats(keys), t = S.settings.target;
    const notes = [];
    if (s.worked.length < 2) return { s, score: null, notes: [{ lvl: 'info', title: 'Not enough history yet', text: 'Keep the widget running while you clock in, or log work in Jira — the balance check needs a few days of data.' }] };
    let score = 100;
    const over = s.avg - t;
    if (over > 0.25) {
      score -= Math.min(30, over * 12);
      notes.push({ lvl: over > 1.5 ? 'crit' : 'warn', title: `Averaging ${fmtH(s.avg)} a day`, text: `That's ${fmtH(over)} above your ${t}h target. Set a fixed stop time and move the last open item into tomorrow's plan instead of finishing it tonight.` });
    } else if (s.avg < t - 1.5 && s.worked.length >= 3) {
      notes.push({ lvl: 'info', title: `Averaging ${fmtH(s.avg)} a day`, text: `Below your ${t}h target. If that isn't planned, check for time that isn't clocked or logged in Jira.` });
    } else notes.push({ lvl: 'good', title: `Averaging ${fmtH(s.avg)} a day`, text: `Close to your ${t}h target — a sustainable pace.` });
    if (s.long.length) {
      score -= Math.min(20, s.long.length * 5);
      notes.push({ lvl: s.long.length >= 3 ? 'crit' : 'warn', title: `${s.long.length} long day${s.long.length > 1 ? 's' : ''} over ${t + 2}h`, text: `${s.long.slice(0, 3).map(i => fmtDay(i.k)).join(', ')}${s.long.length > 3 ? '…' : ''}. Follow a long day with a short one, and flag scope early when a task keeps growing.` });
    }
    if (s.late.length) {
      score -= Math.min(20, s.late.length * 4);
      notes.push({ lvl: s.late.length >= 3 ? 'warn' : 'info', title: `Finished after ${fmtHour(S.settings.lateHour)} on ${s.late.length} day${s.late.length > 1 ? 's' : ''}`, text: `Block 30 minutes before your stop time to wrap up, write tomorrow's first step, and clock out.` });
    }
    if (s.weekend.length) {
      score -= Math.min(20, s.weekend.length * 7);
      notes.push({ lvl: 'warn', title: `Worked ${s.weekend.length} day${s.weekend.length > 1 ? 's' : ''} off`, text: `${s.weekend.map(i => fmtDay(i.k)).join(', ')}. Protect at least one full day off each week.` });
    }
    if (s.lowBreak.length) {
      score -= Math.min(15, s.lowBreak.length * 3);
      notes.push({ lvl: 'warn', title: `${s.lowBreak.length} long day${s.lowBreak.length > 1 ? 's' : ''} with almost no breaks`, text: `Over 6 hours with under 15 minutes of break. Take a short break every 90 minutes — use the Take a break button so it's tracked.` });
    }
    if (s.streak > 6) {
      score -= 10;
      notes.push({ lvl: 'crit', title: `${s.streak} days in a row without a day off`, text: 'Plan a recovery day this week.' });
    }
    if (s.avgTasks != null && s.avgTasks > 4) notes.push({ lvl: 'info', title: `About ${Math.round(s.avgTasks)} tasks a day`, text: 'Frequent switching costs focus. Batch similar work and keep one or two issues In Progress at a time.' });
    const agg = Object.values(taskAgg(s.past)).filter(r => !r.key.startsWith('_'));
    const tot = sum(agg.map(r => Math.max(r.min, r.jira)));
    const top = agg.sort((a, b) => Math.max(b.min, b.jira) - Math.max(a.min, a.jira))[0];
    if (top && tot > 120 && Math.max(top.min, top.jira) / tot > 0.5) notes.push({ lvl: 'info', title: `${top.key} took ${Math.round(Math.max(top.min, top.jira) / tot * 100)}% of your task time`, text: `${(S.meta[top.key] || {}).summary || ''} — if it keeps growing, consider splitting it or asking for help.` });
    if (s.clockTot > 5 && s.jiraTot / s.clockTot < 0.5) notes.push({ lvl: 'info', title: `${Math.round(s.jiraTot / s.clockTot * 100)}% of clocked time is logged in Jira`, text: 'Use the Log buttons on Today to turn tracked time into worklogs in one click.' });
    if (notes.every(n => n.lvl === 'good' || n.lvl === 'info')) notes.unshift({ lvl: 'good', title: 'Your hours look balanced', text: 'No long days, late finishes or weekend work in the last two weeks. Keep it up.' });
    const rank = { crit: 0, warn: 1, info: 2, good: 3 };
    notes.sort((a, b) => rank[a.lvl] - rank[b.lvl]);
    return { s, score: clamp(Math.round(score), 0, 100), notes };
  }

  async function runAI() {
    if (ui.aiBusy) return;
    ui.aiBusy = true; ui.aiErr = null; ui.aiTried = true; render();
    try {
      const keys = lastNDays(28);
      const rows = keys.map(dayInfo).map(i => ({
        date: i.k, weekday: WD[parseDk(i.k).getDay()], hours: +i.hours.toFixed(2), source: i.src,
        start: i.first && i.src === 'clock' ? fmtClock(i.first) : null, end: i.last && i.src === 'clock' ? fmtClock(i.last) : null,
        breakMin: Math.round(i.breakMin), jiraLogged: +i.jira.toFixed(2),
        tasks: Object.entries(i.tasks).filter(([k, m]) => !k.startsWith('_') && m >= 10).sort((a, b) => b[1] - a[1]).slice(0, 3).map(([k, m]) => `${k} ${(S.meta[k] || {}).summary || ''} (${fmtH(m / 60)})`),
      }));
      const b = balance();
      const prompt = `You are a supportive, practical work-life balance coach for a software team member who works in Jira and clocks in on a Teams time clock.
Their target is ${S.settings.target} hours a day on ${S.settings.workDays.map(d => WD[d]).join(', ')}. A late finish is after ${fmtHour(S.settings.lateHour)}.
Here are the last 28 days (hours = clocked hours, or Jira-logged hours when there is no clock data; start/end are local times; breakMin is minutes on break; tasks are the Jira issues the time went to):
${JSON.stringify(rows)}
Computed findings for the last 14 days: ${JSON.stringify(b.notes.map(n => n.title))}.
Write a one-sentence headline about how their workload and balance look, then 3 to 5 specific, practical suggestions to balance their hours and time across tasks. Refer to actual days, times and issue keys where it helps. Keep each suggestion under 45 words. Be kind and direct; no generic platitudes.`;
      const schema = {
        type: 'object',
        properties: {
          headline: { type: 'string' },
          suggestions: { type: 'array', items: { type: 'object', properties: { title: { type: 'string' }, detail: { type: 'string' } }, required: ['title', 'detail'] } },
        },
        required: ['headline', 'suggestions'],
      };
      const r = await crew.ask(prompt, { schema });
      let j = r && r.json;
      if (!j && r && r.answer) { try { j = JSON.parse((r.answer.match(/\{[\s\S]*\}/) || [])[0]); } catch { j = { headline: r.answer, suggestions: [] }; } }
      if (!j) throw new Error((r && r.error) || 'The AI returned no answer');
      S.ai = { at: Date.now(), day: todayK(), headline: j.headline || '', suggestions: (j.suggestions || []).slice(0, 6) };
      save();
    } catch (e) { ui.aiErr = errText(e); }
    ui.aiBusy = false; render();
  }

  // ---------------------------------------------------------------- charts
  let charts = [];
  const chart = (fn, h) => { const id = 'c' + charts.length; charts.push({ id, fn }); return `<div class="chart" id="${id}" style="height:${h}px"></div>`; };
  function drawCharts() {
    for (const c of charts) { const el = document.getElementById(c.id); if (el) el.innerHTML = c.fn(Math.max(200, el.clientWidth || 300)); }
  }
  function niceTop(max) {
    for (const st of [0.5, 1, 2, 4, 5, 10, 20, 40, 50, 100]) { const n = Math.ceil(max / st); if (n <= 5) return { top: Math.max(n, 1) * st, step: st }; }
    return { top: Math.ceil(max / 200) * 200, step: 200 };
  }
  // Column with 4px rounded data end, square at the baseline.
  function colPath(x, base, w, h, r = 4) {
    if (h <= 0.5) return '';
    r = Math.min(r, w / 2, h);
    const y = base - h;
    return `M${x},${base}V${y + r}Q${x},${y} ${x + r},${y}H${x + w - r}Q${x + w},${y} ${x + w},${y + r}V${base}Z`;
  }
  const attr = s => esc(s).replace(/\n/g, '&#10;');

  // labels[], series [{name,color,values[]}], target, tips[], bold[] (index), future[] (index)
  function colChart(w, h, { labels, series, target, tips, bold = [], future = [] }) {
    const n = labels.length, padL = 34, padR = 8, padT = 16, padB = 24;
    const pw = w - padL - padR, ph = h - padT - padB;
    const maxV = Math.max(0, ...series.flatMap(s => s.values.map(v => +v || 0)));
    const { top, step } = niceTop(Math.max(maxV, target ? target * 1.12 : 0, 1));
    const y = v => padT + ph - (v / top) * ph;
    const band = pw / n, ns = series.length;
    const bw = Math.max(2, Math.min(24, (band * 0.7 - 2 * (ns - 1)) / ns));
    const gw = bw * ns + 2 * (ns - 1);
    let g = '';
    for (let v = 0; v <= top + 1e-9; v += step) {
      if (v > 0) g += `<line class="grid" x1="${padL}" x2="${w - padR}" y1="${y(v)}" y2="${y(v)}"/>`;
      g += `<text x="${padL - 6}" y="${y(v) + 4}" text-anchor="end">${v}h</text>`;
    }
    let bars = '';
    for (let i = 0; i < n; i++) {
      const x0 = padL + i * band + (band - gw) / 2;
      if (future.includes(i)) { bars += `<rect class="future" x="${x0}" y="${y(0) - 3}" width="${gw}" height="3" rx="1.5"/>`; continue; }
      series.forEach((s, si) => { const v = +s.values[i] || 0; const p = colPath(x0 + si * (bw + 2), y(0), bw, (v / top) * ph); if (p) bars += `<path d="${p}" fill="${s.color}"/>`; });
    }
    let tgt = '';
    if (target) tgt = `<line class="target" x1="${padL}" x2="${w - padR}" y1="${y(target)}" y2="${y(target)}"/><text class="lab" x="${w - padR}" y="${y(target) - 5}" text-anchor="end">${target}h target</text>`;
    const every = Math.max(1, Math.ceil(n / Math.max(1, Math.floor(pw / 38))));
    let xl = '';
    for (let i = 0; i < n; i++) if (i % every === 0 || bold.includes(i)) xl += `<text x="${padL + i * band + band / 2}" y="${h - 6}" text-anchor="middle" class="${bold.includes(i) ? 'strong' : ''}">${esc(labels[i])}</text>`;
    let hits = '';
    for (let i = 0; i < n; i++) hits += `<rect class="hit" x="${padL + i * band}" y="${padT}" width="${band}" height="${ph + padB}" data-tip="${attr(tips[i] || '')}"/>`;
    return `<svg width="${w}" height="${h}" viewBox="0 0 ${w} ${h}" role="img">${g}<line class="axis" x1="${padL}" x2="${w - padR}" y1="${y(0)}" y2="${y(0)}"/>${bars}${tgt}${xl}${hits}</svg>`;
  }

  // Start/end per day: a line from clock-in to clock-out.
  function startEndChart(w, rows) {
    const rowH = 22, padL = 92, padR = 12, padT = 20, padB = 22;
    const h = padT + rows.length * rowH + padB;
    let lo = Math.min(7 * 60, ...rows.map(r => r.s)), hi = Math.max(19 * 60, ...rows.map(r => r.e));
    lo = Math.floor(lo / 60) * 60; hi = Math.min(24 * 60, Math.max(Math.ceil(hi / 60) * 60, S.settings.lateHour * 60 + 120));
    const x = m => padL + (m - lo) / (hi - lo) * (w - padL - padR);
    let g = '';
    const late = S.settings.lateHour * 60;
    if (late < hi) g += `<rect x="${x(Math.max(late, lo))}" y="${padT - 4}" width="${x(hi) - x(Math.max(late, lo))}" height="${rows.length * rowH + 4}" fill="var(--crew-warning)" fill-opacity=".10" rx="3"/><text x="${x(hi)}" y="${padT - 8}" text-anchor="end">after ${esc(fmtHour(S.settings.lateHour))}</text>`;
    const stepH = (hi - lo) / 60 > 12 ? 3 : 2;
    for (let m = lo; m <= hi; m += stepH * 60) g += `<line class="grid" x1="${x(m)}" x2="${x(m)}" y1="${padT - 4}" y2="${padT + rows.length * rowH}"/><text x="${x(m)}" y="${h - 6}" text-anchor="middle">${esc(fmtHour(m / 60))}</text>`;
    rows.forEach((r, i) => {
      const cy = padT + i * rowH + rowH / 2;
      g += `<text x="${padL - 10}" y="${cy + 4}" text-anchor="end" class="${r.bold ? 'strong' : ''}">${esc(r.label)}</text>`;
      g += `<line x1="${x(r.s)}" x2="${x(r.e)}" y1="${cy}" y2="${cy}" stroke="${C_TRACK()}" stroke-opacity=".45" stroke-width="2" stroke-linecap="round"/>`;
      for (const m of [r.s, r.e]) g += `<circle cx="${x(m)}" cy="${cy}" r="4.5" fill="${C_TRACK()}" stroke="var(--crew-card)" stroke-width="2"/>`;
      g += `<rect class="hit" x="0" y="${cy - rowH / 2}" width="${w}" height="${rowH}" data-tip="${attr(r.tip)}"/>`;
    });
    return `<svg width="${w}" height="${h}" viewBox="0 0 ${w} ${h}" role="img">${g}</svg>`;
  }

  function ring(pct, size, stroke, color) {
    const r = (size - stroke) / 2, C = 2 * Math.PI * r, p = clamp(pct, 0, 1), c = size / 2;
    const arc = p > 0.004 ? `<circle cx="${c}" cy="${c}" r="${r}" stroke="${color}" stroke-width="${stroke}" stroke-linecap="round" stroke-dasharray="${(C * p).toFixed(2)} ${C.toFixed(2)}" transform="rotate(-90 ${c} ${c})"/>` : '';
    return `<svg class="ring" width="${size}" height="${size}" viewBox="0 0 ${size} ${size}" aria-hidden="true"><circle cx="${c}" cy="${c}" r="${r}" stroke="var(--crew-card2)" stroke-width="${stroke}"/>${arc}</svg>`;
  }

  // ---------------------------------------------------------------- views
  const isCompact = () => (ctx.window && ctx.window.state === 'compact') || window.innerWidth < 420;

  function render() {
    if (!S) return;
    charts = [];
    const compact = isCompact();
    document.body.classList.toggle('compact', compact);
    document.documentElement.style.colorScheme = isDark() ? 'dark' : 'light';
    const v = compact ? 'today' : ui.view;
    $$('.tabs button').forEach(b => { b.classList.toggle('on', b.dataset.view === v); b.setAttribute('aria-selected', b.dataset.view === v); });
    renderPill();
    const main = $('#main'), st = main.scrollTop;
    main.innerHTML = v === 'reports' ? vReports() : v === 'tasks' ? vTasks() : v === 'balance' ? vBalance() : vToday();
    main.scrollTop = st;
    drawCharts();
    if (v === 'balance' && !ui.aiTried && !ui.aiBusy && (!S.ai || S.ai.day !== todayK()) && stats(lastNDays(14, false)).worked.length >= 3) setTimeout(runAI, 50);
  }

  function renderPill() {
    const c = clock(), p = $('#pill');
    const h = fmtH(liveToday());
    p.innerHTML = c.state === 'in' ? `<span class="dot in"></span>In · <span data-live="today">${h}</span>` : c.state === 'break' ? `<span class="dot brk"></span>Break · ${h}` : `<span class="dot"></span>Out · ${h}`;
    p.title = `Today: ${h}`;
  }

  function live() {
    const c = clock(), now = Date.now();
    $$('[data-live="session"]').forEach(e => { e.textContent = c.since ? dur(now - c.since) : ''; });
    const t = fmtH(liveToday());
    $$('[data-live="today"]').forEach(e => { if (e.textContent !== t) e.textContent = t; });
  }

  const rangeBar = () => `<div class="chips" role="group" aria-label="Period">${[['week', 'This week'], ['lastweek', 'Last week'], ['month', 'This month'], ['lastmonth', 'Last month'], ['d30', 'Last 30 days']].map(([k, l]) => `<button data-range="${k}" class="${ui.range === k ? 'on' : ''}">${l}</button>`).join('')}</div>`;
  const loadingNote = () => ui.loadWl && !wl ? `<span class="muted sm"><span class="spinner"></span> Loading Jira worklogs…</span>` : ui.wlErr ? `<span class="err sm">${ic('E783')} ${esc(ui.wlErr)}</span>` : wl ? `<span class="muted sm">Jira worklogs ${rel(wl.at)}</span>` : '';

  function taskName(key) {
    if (key === '_none') return { name: 'No active task', hint: 'Clocked in with nothing In Progress or pinned', special: true };
    if (key === '_untracked') return { name: 'Untracked time', hint: "Clocked time while this widget wasn't running", special: true };
    const m = S.meta[key] || {};
    return { name: m.summary || key, hint: [m.type, m.status].filter(Boolean).join(' · '), special: false };
  }

  function taskRow(r, max, { action = '', valSub = '', mainMin = r.min } = {}) {
    const n = taskName(r.key);
    const keyHtml = n.special ? `<span class="muted">—</span>` : `<button class="key" data-open="${esc(r.key)}" title="Open ${esc(r.key)} in Crew">${esc(r.key)}</button>`;
    const pct = v => `${clamp(v / max * 100, 0, 100).toFixed(1)}%`;
    return `<div class="trow ${n.special ? 'special' : ''}">
      ${keyHtml}
      <div class="tsum"><div title="${esc(n.name)}">${esc(n.name)}</div>${n.hint ? `<small>${esc(n.hint)}</small>` : ''}</div>
      <div class="bars2" data-tip="${attr(`${n.special ? n.name : r.key}\nTracked while clocked in: ${fmtH(r.min / 60)}\nLogged in Jira: ${fmtH(r.jira / 60)}`)}">
        <div class="hbar"><i style="width:${r.min > 0 ? pct(r.min) : '0%'};background:${C_TRACK()}"></i></div>
        <div class="hbar"><i style="width:${r.jira > 0 ? pct(r.jira) : '0%'};background:${C_JIRA()}"></i></div>
      </div>
      <div class="tval"><b>${fmtH(mainMin / 60)}</b><small>${valSub || (r.jira ? `Jira ${fmtH(r.jira / 60)}` : '&nbsp;')}</small></div>
      <div class="tact">${action}</div>
    </div>`;
  }
  const trLegend = () => `<span class="legend"><span><i style="background:${C_TRACK()}"></i>Tracked while clocked in</span><span><i style="background:${C_JIRA()}"></i>Logged in Jira</span></span>`;

  // ----- Today
  function vToday() {
    const c = clock(), now = Date.now(), T = todayK(), d = day(T), t = S.settings.target;
    const h = liveToday(), over = h - t;
    const ringCol = over > 2 ? 'var(--crew-critical)' : over > 0 ? 'var(--crew-warning)' : 'var(--crew-accent)';
    const sinceTxt = c.since ? ` since ${fmtClock(c.since)} · <span data-live="session">${dur(now - c.since)}</span>` : '';
    const stLine = c.state === 'in' ? `<span class="dot in"></span><b>Clocked in</b>${sinceTxt}`
      : c.state === 'break' ? `<span class="dot brk"></span><b>On a break</b>${sinceTxt}`
        : `<span class="dot"></span><b>Clocked out</b>${c.since && dk(c.since) === T ? ` at ${fmtClock(c.since)}` : ''}`;
    const dis = ui.busyClock ? 'disabled' : '';
    const btns = c.state === 'out' ? `<button class="btn primary" data-clock="in" ${dis}>${ic('E768')}Clock in</button>`
      : c.state === 'in' ? `<button class="btn" data-clock="break" ${dis}>${ic('E769')}Take a break</button><button class="btn" data-clock="out" ${dis}>${ic('E71A')}Clock out</button>`
        : `<button class="btn primary" data-clock="break" ${dis}>${ic('E768')}End break</button><button class="btn" data-clock="out" ${dis}>${ic('E71A')}Clock out</button>`;
    let tgt;
    if (over >= -1 / 120) tgt = over < 1 / 60 ? 'Reached' : `${fmtH(over)} over`;
    else if (c.state === 'in') tgt = `${fmtH(-over)} left <small>(${fmtClock(now + (-over) * HOUR)})</small>`;
    else tgt = `${fmtH(-over)} left`;
    const wkKeys = rangeDays('week');
    const wkH = sum(wkKeys.filter(k => k <= T).map(k => dayInfo(k).hours));
    const wkT = wkKeys.filter(isWorkday).length * t;
    const monthH = ctx.workHours && ctx.workHours.month === T.slice(0, 7) && ctx.workHours.hours != null ? +ctx.workHours.hours : sum(rangeDays('month').filter(k => k <= T).map(k => dayInfo(k).hours));
    const jiraToday = wl && wl.byDay[T] ? sum(Object.values(wl.byDay[T])) : 0;

    const hero = `<div class="card">
      <div class="hero">
        <div class="ring-wrap">${ring(h / t, 164, 14, ringCol)}<div class="ring-c"><div class="big" data-live="today">${fmtH(h)}</div><div class="muted sm">of ${t}h today</div></div></div>
        <div class="hero-side">
          <div class="state-line">${stLine}</div>
          <div class="actions">${btns}</div>
          <div class="facts">
            <div><span>Started</span><b>${fmtClock(d.first)}</b></div>
            <div><span>Breaks</span><b>${fmtH(d.breakMin / 60)}</b></div>
            <div><span>Daily target</span><b>${tgt}</b></div>
            <div><span>This week</span><b>${fmtH(wkH)} <small>of ${wkT}h</small></b></div>
            <div class="nc"><span>This month</span><b>${fmtH(monthH)}</b></div>
            <div class="nc"><span>Logged in Jira today</span><b>${fmtH(jiraToday)}</b></div>
          </div>
        </div>
      </div>
      ${c.src === 'local' ? `<div class="note">${ic('E946')}<span>The Teams time clock isn't set up in Crew, so this widget keeps its own clock. Set it up in Crew to use your Teams hours.</span></div>` : ''}
    </div>`;

    // now working on
    const a = activeTasks();
    const srcTxt = { pinned: `${ic('E718')} Pinned by you`, focused: `${ic('E7B3')} Auto · In Progress and open in Home`, progress: `${ic('E8FD')} Auto · your In Progress issues${a.list.length > 1 ? ' (time is split)' : ''}`, viewing: `${ic('E7B3')} Auto · issue open in Home`, none: `${ic('E7BA', 'lv-warn')} No active task — pick one so clocked time lands on it` }[a.src];
    const nowCard = `<div class="card">
      <h3>${ic('E7C1')} Now working on <span class="right"><button class="btn sm" id="btnPick">${ic('E70F')}Change</button>${S.pin ? `<button class="btn sm ghost" data-unpin>${ic('E77A')}Unpin</button>` : ''}</span></h3>
      <div class="now-task">
        ${a.list.map(i => `<div class="row"><button class="key" data-open="${esc(i.key)}">${esc(i.key)}</button><span class="s" title="${esc(i.summary)}">${esc(i.summary || (S.meta[i.key] || {}).summary || '')}</span></div>`).join('')}
        <div class="src">${srcTxt}</div>
      </div>
      <h4>Today's timeline</h4>
      ${timeline(T)}
    </div>`;

    // where today went
    const jt = (wl && wl.byDay[T]) || {};
    const keys = new Set([...Object.keys(d.tasks).filter(k => d.tasks[k] >= 0.5), ...Object.keys(jt)]);
    const rows = [...keys].map(key => ({ key, min: d.tasks[key] || 0, jira: (jt[key] || 0) * 60 })).sort((x, y) => (y.min - x.min) || (y.jira - x.jira));
    const untracked = h * 60 - sum(Object.values(d.tasks));
    if (untracked >= 5) rows.push({ key: '_untracked', min: untracked, jira: 0 });
    const max = Math.max(1, ...rows.map(r => Math.max(r.min, r.jira)));
    const list = rows.length ? `<div class="trows">${rows.map(r => taskRow(r, max, { action: logAction(r, d) })).join('')}</div>`
      : `<div class="empty">${ic('E916')}Nothing tracked yet today. Clock in and keep an issue In Progress (or pin one) — the time lands on it automatically.</div>`;
    const tasksCard = `<div class="card span-all">
      <h3>${ic('E8FD')} Where today's time went <span class="right">${trLegend()}</span></h3>
      ${list}
    </div>`;

    // this week mini chart
    const wk = wkKeys.map(dayInfo);
    const weekCard = `<div class="card nc">
      <h3>${ic('E787')} This week <span class="right muted sm">${fmtH(wkH)} of ${wkT}h</span></h3>
      ${chart(w => colChart(w, 170, {
        labels: wk.map(i => WD[parseDk(i.k).getDay()]),
        series: [{ name: 'Hours', color: C_TRACK(), values: wk.map(i => i.hours) }],
        target: t, bold: [wk.findIndex(i => i.k === T)], future: wk.map((i, n) => i.k > T ? n : -1).filter(n => n >= 0),
        tips: wk.map(i => `${fmtDay(i.k)}\nWorked: ${fmtH(i.hours)}${i.src === 'jira' ? ' (from Jira worklogs)' : ''}${i.jira && i.src === 'clock' ? `\nLogged in Jira: ${fmtH(i.jira)}` : ''}`),
      }), 170)}
    </div>`;

    return `<div class="grid">${hero}${nowCard}${weekCard}${tasksCard}${quickBalance()}</div>`;
  }

  function logAction(r, d) {
    if (r.key.startsWith('_')) return '';
    const done = Math.max(r.jira, d.logged[r.key] || 0);
    const unl = Math.round((r.min - done) / 5) * 5;
    if (ui.confirmLog === r.key) return `<button class="btn sm primary" data-logok="${esc(r.key)}" data-min="${unl}">Log ${fmtH(unl / 60)}?</button><button class="btn sm ghost" data-logno title="Cancel">${ic('E711')}</button>`;
    if (unl >= 5) return `<button class="btn sm" data-log="${esc(r.key)}" title="Add a ${fmtH(unl / 60)} worklog to ${esc(r.key)} in Jira">${ic('E710')}Log ${fmtH(unl / 60)}</button>`;
    if (done > 0 && r.min > 0) return `<span class="ok">${ic('E73E')}Logged</span>`;
    return '';
  }

  function quickBalance() {
    const b = balance();
    if (b.score == null) return '';
    const L = level(b.score);
    const n = b.notes[0];
    return `<div class="card nc">
      <h3>${ic('E95E')} Balance · last 2 weeks <span class="right"><button class="btn sm ghost" data-view="balance">Details ${ic('E76C')}</button></span></h3>
      <div class="score-lbl"><span class="${L.cls}">${ic(L.icon)}</span>${b.score}/100 · ${L.label}</div>
      <ul class="insights" style="margin-top:10px">${noteLi(n)}</ul>
    </div>`;
  }

  function timeline(k) {
    const now = Date.now(), segs = segments(k, now), base = dayStart(k);
    if (!segs.length) return `<div class="muted sm">No clock sessions recorded yet today.</div>`;
    let a = Math.min(8, Math.floor((segs[0].a - base) / HOUR)), b = Math.max(18, Math.ceil((Math.max(...segs.map(s => s.b)) - base) / HOUR));
    if (k === todayK()) b = Math.max(b, Math.ceil((now - base) / HOUR));
    a = clamp(a, 0, 23); b = clamp(b, a + 1, 24);
    const pos = ms => clamp(((ms - base) / HOUR - a) / (b - a) * 100, 0, 100);
    const step = b - a > 12 ? 3 : 2;
    let ticks = ''; for (let x = a; x <= b; x += step) ticks += `<span style="left:${(x - a) / (b - a) * 100}%">${esc(fmtHour(x))}</span>`;
    const segHtml = segs.map(s => `<i class="${s.type === 'in' ? 'seg-w' : 'seg-b'}" style="left:${pos(s.a)}%;width:${Math.max(0.6, pos(s.b) - pos(s.a))}%;${s.type === 'in' ? `background:${C_TRACK()}` : ''}" data-tip="${attr(`${s.type === 'in' ? 'Working' : 'Break'}\n${fmtClock(s.a)} – ${fmtClock(s.b)} · ${fmtH((s.b - s.a) / HOUR)}`)}"></i>`).join('');
    return `<div class="tl">${segHtml}${k === todayK() ? `<i class="now" style="left:${pos(now)}%" data-tip="Now"></i>` : ''}</div>
      <div class="tl-axis">${ticks}</div>
      <div class="legend" style="margin-top:6px"><span><i style="background:${C_TRACK()}"></i>Working</span><span><i style="background:repeating-linear-gradient(45deg,var(--crew-text3) 0 2px,transparent 2px 4px)"></i>Break</span></div>`;
  }

  // ----- Reports
  function vReports() {
    const keys = rangeDays(ui.range), T = todayK(), t = S.settings.target;
    const s = stats(keys);
    const diff = s.total - s.target;
    const jiraPct = s.clockTot > 0.1 ? Math.round(s.jiraTot / s.clockTot * 100) : null;
    const teamsMonth = (ui.range === 'month' && ctx.workHours && ctx.workHours.month === T.slice(0, 7) && ctx.workHours.hours != null) ? `<div class="tile"><div class="lbl">Teams clock this month</div><div class="val">${fmtH(+ctx.workHours.hours)}</div><div class="sub">As reported by Teams</div></div>` : '';
    const tiles = `<div class="tiles">
      <div class="tile"><div class="lbl">Total worked</div><div class="val">${fmtH(s.total)}</div><div class="sub">${s.worked.length} day${s.worked.length === 1 ? '' : 's'} worked</div></div>
      <div class="tile"><div class="lbl">Average per day worked</div><div class="val">${fmtH(s.avg)}</div><div class="sub">Target ${t}h</div></div>
      <div class="tile"><div class="lbl">Against target</div><div class="val">${fmtSigned(diff)}</div><div class="sub ${diff > 0.5 ? 'warn' : ''}">${fmtH(s.target)} for ${s.wdays} workday${s.wdays === 1 ? '' : 's'} so far</div></div>
      <div class="tile"><div class="lbl">Logged in Jira</div><div class="val">${fmtH(s.jiraTot)}</div><div class="sub">${jiraPct != null ? `${jiraPct}% of clocked time` : 'No clock data in this period'}</div></div>
      <div class="tile"><div class="lbl">Typical day</div><div class="val fit">${s.avgStart != null ? `${fmtMinOfDay(s.avgStart)} – ${fmtMinOfDay(s.avgEnd)}` : '—'}</div><div class="sub">Average break ${s.avgBreak != null ? fmtH(s.avgBreak / 60) : '—'}</div></div>
      <div class="tile"><div class="lbl">Longest day</div><div class="val">${s.longest ? fmtH(s.longest.hours) : '—'}</div><div class="sub">${s.longest ? fmtDay(s.longest.k) : 'No days yet'}</div></div>
      ${teamsMonth}
    </div>`;

    const infos = keys.map(dayInfo);
    const labels = infos.map(i => { const d = parseDk(i.k); return keys.length <= 7 ? `${WD[d.getDay()]} ${d.getDate()}` : `${d.getDate()}`; });
    const chartCard = `<div class="card span-all">
      <h3>${ic('E9D2')} Daily hours <span class="right"><span class="legend"><span><i style="background:${C_TRACK()}"></i>Clocked</span><span><i style="background:${C_JIRA()}"></i>Logged in Jira</span><span><i class="line" style="background:var(--crew-text2)"></i>Target</span></span></span></h3>
      ${chart(w => colChart(w, 230, {
        labels, target: t,
        series: [{ name: 'Clocked', color: C_TRACK(), values: infos.map(i => i.clock) }, { name: 'Jira', color: C_JIRA(), values: infos.map(i => i.jira) }],
        bold: [keys.indexOf(T)].filter(x => x >= 0), future: infos.map((i, n) => i.k > T ? n : -1).filter(n => n >= 0),
        tips: infos.map(i => `${fmtDay(i.k)}${isWorkday(i.k) ? '' : ' · day off'}\nClocked: ${fmtH(i.clock)}\nLogged in Jira: ${fmtH(i.jira)}${i.first && i.src === 'clock' ? `\n${fmtClock(i.first)} – ${fmtClock(i.last)}` : ''}`),
      }), 230)}
      <div class="note">${ic('E946')}<span>Clocked hours are recorded by this widget from the day it was added; earlier days show your Jira worklogs.</span></div>
    </div>`;

    const rows = infos.filter(i => i.k <= T).reverse();
    const body = rows.map(i => {
      const wd = isWorkday(i.k), dv = i.hours - dueOn(i);
      const top = topTasks(i).slice(0, 3).map(([k, m]) => `${k} ${fmtH(m / 60)}`).join(', ');
      return `<tr class="${wd ? '' : 'off'} ${i.k === T ? 'today' : ''}">
        <td>${esc(fmtDay(i.k))}${wd ? '' : ' <span class="tag">day off</span>'}</td>
        <td>${i.src === 'clock' ? fmtClock(i.first) : '—'}</td>
        <td>${i.src === 'clock' && i.k !== T ? fmtClock(i.last) : i.k === T && clock().state !== 'out' ? 'now' : i.src === 'clock' ? fmtClock(i.last) : '—'}</td>
        <td class="num">${i.clock > 0.01 ? fmtH(i.clock) : '—'}</td>
        <td class="num">${i.breakMin >= 1 ? fmtH(i.breakMin / 60) : '—'}</td>
        <td class="num">${i.jira ? fmtH(i.jira) : '—'}</td>
        <td class="num ${i.hours > 0 && dv > 0.25 ? 'pos' : 'neg'}">${i.hours > 0 || wd ? fmtSigned(dv) : '—'}</td>
        <td class="wrap">${esc(top) || '—'}</td>
      </tr>`;
    }).join('');
    const tableCard = `<div class="card span-all">
      <h3>${ic('E8A5')} Full report <span class="right"><button class="btn sm" data-export="days">${ic('E896')}Export CSV</button></span></h3>
      <div class="tbl-wrap"><table class="tbl">
        <thead><tr><th>Date</th><th>In</th><th>Out</th><th class="num">Clocked</th><th class="num">Breaks</th><th class="num">Jira logged</th><th class="num">vs target</th><th>Main tasks</th></tr></thead>
        <tbody>${body || `<tr><td colspan="8" class="muted">No days in this period yet.</td></tr>`}</tbody>
        <tfoot><tr><td>Total · ${s.worked.length} days</td><td></td><td></td><td class="num">${fmtH(s.clockTot)}</td><td class="num">${fmtH(sum(s.infos.map(i => i.breakMin)) / 60)}</td><td class="num">${fmtH(s.jiraTot)}</td><td class="num">${fmtSigned(diff)}</td><td></td></tr></tfoot>
      </table></div>
    </div>`;

    return `<div class="toolbar">${rangeBar()}<span class="grow"></span>${loadingNote()}</div>${tiles}<div class="grid">${chartCard}${tableCard}</div>`;
  }

  // The target a day counts towards: none on days off, today's share so far on today (hours.js).
  const dueOn = i => !isWorkday(i.k) ? 0 : i.k === todayK() ? TBHours.dueToday(S.settings.target, clock().state !== 'out', i.hours) : S.settings.target;

  function topTasks(i) {
    const m = {};
    for (const [k, v] of Object.entries(i.tasks)) if (!k.startsWith('_')) m[k] = v;
    for (const [k, h] of Object.entries(i.jt)) m[k] = Math.max(m[k] || 0, h * 60);
    return Object.entries(m).filter(([, v]) => v >= 1).sort((a, b) => b[1] - a[1]);
  }

  // ----- Tasks
  function vTasks() {
    const keys = rangeDays(ui.range).filter(k => k <= todayK());
    const agg = taskAgg(keys);
    const f = ui.src === 'jira' ? 'jira' : 'min';
    const rows = Object.values(agg).filter(r => r[f] >= 1).sort((a, b) => b[f] - a[f]);
    const total = sum(rows.map(r => r[f]));
    const max = Math.max(1, ...rows.map(r => Math.max(r.min, r.jira)));

    // by project
    const proj = {};
    for (const r of rows) { if (r.key.startsWith('_')) continue; const p = r.key.split('-')[0]; proj[p] = (proj[p] || 0) + r[f]; }
    const pr = Object.entries(proj).sort((a, b) => b[1] - a[1]);
    const ptot = sum(pr.map(p => p[1]));
    const shown = pr.slice(0, 5), rest = sum(pr.slice(5).map(p => p[1]));
    const blocks = shown.map(([p, v]) => ({ p, v, ci: projColor(p) }));
    if (rest > 0) blocks.push({ p: 'Other', v: rest, ci: null });
    const segbar = ptot > 0 ? `<div class="segbar" role="img" aria-label="${attr(blocks.map(b => `${b.p} ${Math.round(b.v / ptot * 100)}%`).join(', '))}">${blocks.map(b => {
      const share = b.v / ptot, bg = b.ci == null ? 'var(--crew-text3)' : pal(b.ci), ink = b.ci == null ? '#ffffff' : inkOn(b.ci);
      return `<div style="flex:${share} 1 0;background:${bg};color:${ink}" data-tip="${attr(`${b.p}\n${fmtH(b.v / 60)} · ${Math.round(share * 100)}%`)}">${share >= 0.1 ? `${Math.round(share * 100)}%` : ''}</div>`;
    }).join('')}</div><div class="legend">${blocks.map(b => `<span><i style="background:${b.ci == null ? 'var(--crew-text3)' : pal(b.ci)}"></i>${esc(b.p)} · ${fmtH(b.v / 60)}</span>`).join('')}</div>` : '';

    // by type
    const types = {};
    for (const r of rows) { if (r.key.startsWith('_')) continue; const ty = (S.meta[r.key] || {}).type || 'Other'; types[ty] = (types[ty] || 0) + r[f]; }
    const tyHtml = Object.entries(types).sort((a, b) => b[1] - a[1]).map(([ty, v]) => `<span class="tag">${esc(ty)} · ${fmtH(v / 60)} · ${Math.round(v / (ptot || 1) * 100)}%</span>`).join(' ');

    const listHtml = rows.length ? `<div class="trows">${rows.map(r => taskRow(r, max, {
      mainMin: r[f],
      valSub: `${Math.round(r[f] / (total || 1) * 100)}% · ${r.days.size} day${r.days.size === 1 ? '' : 's'}`,
    })).join('')}</div>`
      : `<div class="empty">${ic('E8FD')}${ui.src === 'jira' ? 'No Jira worklogs in this period.' : 'No tracked task time in this period yet. Time is tracked while you are clocked in, against your In Progress or pinned issue.'}</div>`;

    return `<div class="toolbar">${rangeBar()}
        <div class="seg" role="group" aria-label="Source"><button data-src="tracked" class="${ui.src !== 'jira' ? 'on' : ''}">Tracked while clocked in</button><button data-src="jira" class="${ui.src === 'jira' ? 'on' : ''}">Logged in Jira</button></div>
        <span class="grow"></span>${loadingNote()}</div>
      <div class="grid">
        <div class="card span-all">
          <h3>${ic('E8FD')} Where your time went <span class="muted sm" style="font-weight:400">${fmtH(total / 60)} across ${rows.filter(r => !r.key.startsWith('_')).length} task${rows.length === 1 ? '' : 's'}</span><span class="right">${trLegend()}<button class="btn sm" data-export="tasks">${ic('E896')}Export CSV</button></span></h3>
          ${listHtml}
        </div>
        ${ptot > 0 ? `<div class="card"><h3>${ic('E8F1')} By project</h3>${segbar}</div>` : ''}
        ${tyHtml ? `<div class="card"><h3>${ic('E8EC')} By issue type</h3><div style="display:flex;gap:6px;flex-wrap:wrap">${tyHtml}</div></div>` : ''}
      </div>`;
  }

  // ----- Balance
  function level(score) {
    return score >= 80 ? { cls: 'lv-good', icon: 'E930', label: 'Healthy', color: 'var(--crew-success)' }
      : score >= 60 ? { cls: 'lv-warn', icon: 'E7BA', label: 'Keep an eye on it', color: 'var(--crew-warning)' }
        : { cls: 'lv-crit', icon: 'E783', label: 'Overloaded', color: 'var(--crew-critical)' };
  }
  const LV = { good: ['E930', 'lv-good', 'Good'], warn: ['E7BA', 'lv-warn', 'Warning'], crit: ['E783', 'lv-crit', 'Attention'], info: ['E946', 'lv-info', 'Info'] };
  const noteLi = n => `<li><span class="${LV[n.lvl][1]}" title="${LV[n.lvl][2]}">${ic(LV[n.lvl][0])}</span><div><b>${esc(n.title)}</b><span>${esc(n.text)}</span></div></li>`;

  function vBalance() {
    const b = balance(), s = b.s, t = S.settings.target;
    const L = b.score == null ? null : level(b.score);
    const scoreCard = `<div class="card">
      <h3>${ic('E95E')} Balance score <span class="right muted sm">last 14 days</span></h3>
      <div class="score-card">
        <div class="ring-wrap">${ring(b.score == null ? 0 : b.score / 100, 132, 12, L ? L.color : 'var(--crew-text3)')}<div class="ring-c"><div class="score">${b.score == null ? '–' : b.score}</div><div class="muted sm">of 100</div></div></div>
        <div style="flex:1;min-width:160px">
          ${L ? `<div class="score-lbl"><span class="${L.cls}">${ic(L.icon)}</span>${L.label}</div>` : `<div class="score-lbl">Not enough data</div>`}
          <p class="ai-head">${esc(b.notes[0] ? b.notes[0].title : '')}</p>
        </div>
      </div>
      <div class="facts">
        <div><span>Average day</span><b>${fmtH(s.avg)}</b></div>
        <div><span>Days over ${t + 2}h</span><b>${s.long.length}</b></div>
        <div><span>Late finishes</span><b>${s.late.length}</b></div>
        <div><span>Days off worked</span><b>${s.weekend.length}</b></div>
        <div><span>Typical day</span><b>${s.avgStart != null ? `${fmtMinOfDay(s.avgStart)}–${fmtMinOfDay(s.avgEnd)}` : '—'}</b></div>
        <div><span>Average break</span><b>${s.avgBreak != null ? fmtH(s.avgBreak / 60) : '—'}</b></div>
      </div>
    </div>`;
    const insights = `<div class="card"><h3>${ic('E82F')} What stands out</h3><ul class="insights">${b.notes.map(noteLi).join('')}</ul></div>`;

    // start / end chart
    const se = lastNDays(14).map(dayInfo).filter(i => i.src === 'clock' && i.first && i.last).map(i => {
      const s0 = minOfDay(i.first), e0 = dk(i.last) !== i.k ? 24 * 60 : Math.max(minOfDay(i.last), s0 + 1);
      return { label: fmtDay(i.k), s: s0, e: e0, bold: i.k === todayK(), tip: `${fmtDay(i.k)}\n${fmtClock(i.first)} → ${i.k === todayK() && clock().state !== 'out' ? 'now' : fmtClock(i.last)}\nWorked ${fmtH(i.hours)}${i.breakMin >= 1 ? ` · breaks ${fmtH(i.breakMin / 60)}` : ''}` };
    });
    const seCard = `<div class="card"><h3>${ic('E823')} When you start and stop <span class="right muted sm">last 14 days</span></h3>
      ${se.length ? chart(w => startEndChart(w, se), 20 + se.length * 22 + 22) : `<div class="empty">${ic('E823')}Start and end times appear after a few days of clocking in with the widget running.</div>`}</div>`;

    // weekday pattern (last 8 weeks)
    const wk = {}; for (const i of lastNDays(56).map(dayInfo)) { if (i.hours <= 0.05) continue; const d = parseDk(i.k).getDay(); (wk[d] = wk[d] || []).push(i.hours); }
    const order = [1, 2, 3, 4, 5, 6, 0];
    const wdCard = `<div class="card"><h3>${ic('E787')} Your week pattern <span class="right muted sm">average per weekday · 8 weeks</span></h3>
      ${chart(w => colChart(w, 180, {
        labels: order.map(d => WD[d]), target: t,
        series: [{ name: 'Average', color: C_TRACK(), values: order.map(d => avg(wk[d] || []) || 0) }],
        tips: order.map(d => wk[d] ? `${WD[d]}s\nAverage ${fmtH(avg(wk[d]))} over ${wk[d].length} day${wk[d].length > 1 ? 's' : ''}` : `${WD[d]}s\nNo work recorded`),
      }), 180)}</div>`;

    let aiBody;
    if (ui.aiBusy) aiBody = `<div class="muted"><span class="spinner"></span> Looking at your last 4 weeks…</div>`;
    else if (ui.aiErr) aiBody = `<div class="err">${ic('E783')} ${esc(ui.aiErr)}</div>`;
    else if (S.ai) aiBody = `${S.ai.headline ? `<p class="ai-head">${esc(S.ai.headline)}</p>` : ''}<ol class="sugg">${S.ai.suggestions.map(x => `<li><b>${esc(x.title)}</b><span>${esc(x.detail)}</span></li>`).join('')}</ol><div class="muted sm" style="margin-top:8px">Generated ${rel(S.ai.at)}</div>`;
    else aiBody = `<div class="muted">Personal suggestions from AI based on your hours, start and end times, breaks and tasks over the last 4 weeks.</div>`;
    const aiCard = `<div class="card span-all"><h3>${ic('E945')} Suggestions to balance your time <span class="right"><button class="btn sm ${S.ai ? '' : 'primary'}" data-ai ${ui.aiBusy ? 'disabled' : ''}>${ic('E72C')}${S.ai ? 'Refresh' : 'Get suggestions'}</button></span></h3>${aiBody}</div>`;

    return `<div class="grid">${scoreCard}${insights}${aiCard}${seCard}${wdCard}</div>`;
  }

  // ---------------------------------------------------------------- sheets
  function renderSheet() {
    const el = $('#sheet');
    if (!ui.sheet) { el.hidden = true; el.innerHTML = ''; return; }
    el.hidden = false;
    if (ui.sheet === 'picker') {
      el.innerHTML = `<div class="panel" role="dialog" aria-label="Pick a task">
        <header>${ic('E7C1')} What are you working on?<button class="icon-btn" data-close title="Close">${ic('E711')}</button></header>
        <div class="body">
          <input class="inp" id="pickQ" placeholder="Search issues or type a key, e.g. ABC-123" value="${esc(ui.pickQ)}" autocomplete="off">
          <div class="pick-list" id="pickList">${pickList()}</div>
        </div></div>`;
      const q = $('#pickQ'); q.focus(); q.setSelectionRange(q.value.length, q.value.length);
    } else if (ui.sheet === 'settings') {
      const st = S.settings, n = Object.keys(S.days).length, firstK = Object.keys(S.days).sort()[0];
      el.innerHTML = `<div class="panel" role="dialog" aria-label="Settings">
        <header>${ic('E713')} Settings<button class="icon-btn" data-close title="Close">${ic('E711')}</button></header>
        <div class="body">
          <label class="f">Daily target (hours)<input class="inp" type="number" min="1" max="16" step="0.5" id="setTarget" value="${st.target}"></label>
          <div class="f" style="display:flex;flex-direction:column;gap:6px;font-size:12px;color:var(--crew-text2)">Work days
            <div class="days-pick">${[1, 2, 3, 4, 5, 6, 0].map(d => `<button data-wd="${d}" class="${st.workDays.includes(d) ? 'on' : ''}">${WD[d]}</button>`).join('')}</div></div>
          <label class="f">A finish counts as late after<select class="inp" id="setLate">${[16, 17, 18, 19, 20, 21, 22, 23].map(x => `<option value="${x}" ${x === st.lateHour ? 'selected' : ''}>${esc(fmtHour(x))}</option>`).join('')}</select></label>
          <div class="note">${ic('E946')}<span>Clocked time is attributed to the issue you pin on Today; otherwise to your In Progress issues (split evenly), or the issue open in Home's side panel.</span></div>
          <div class="muted sm">${n ? `History: ${n} day${n > 1 ? 's' : ''} recorded since ${esc(fmtDay(firstK))}.` : 'No history recorded yet.'}</div>
          <div style="display:flex;gap:8px;flex-wrap:wrap">
            <button class="btn" data-export="all">${ic('E896')}Export all history (CSV)</button>
            <button class="btn danger" id="btnClear">${ic('E74D')}${ui.clearArm ? 'Click again to erase' : 'Clear tracked history'}</button>
          </div>
        </div></div>`;
    }
  }

  function pickList() {
    const items = ui.pickRes || myIssues;
    const cur = S.pin && S.pin.key;
    const auto = `<button class="pick-item ${!cur ? 'on' : ''}" data-pick="">${'<b>Auto</b>'}<span>Follow my In Progress issues</span><small>Time is split across issues you have In Progress</small></button>`;
    const body = ui.pickBusy ? `<div class="muted sm" style="padding:8px"><span class="spinner"></span> Searching…</div>`
      : items.length ? items.map(i => `<button class="pick-item ${cur === i.key ? 'on' : ''}" data-pick="${esc(i.key)}"><b>${esc(i.key)}</b><span title="${esc(i.summary)}">${esc(i.summary)}</span><small>${esc([i.type, i.status].filter(Boolean).join(' · '))}</small></button>`).join('')
        : `<div class="muted sm" style="padding:8px">${ui.pickRes ? 'No matching issues.' : ui.loadMine ? 'Loading your issues…' : 'No open issues assigned to you.'}</div>`;
    return (ui.pickQ ? '' : auto) + `<div class="muted sm" style="padding:6px 2px 2px">${ui.pickRes ? 'Search results' : 'Assigned to you'}</div>` + body;
  }

  let pickT = null;
  function onPickInput(v) {
    ui.pickQ = v; clearTimeout(pickT);
    if (!v.trim()) { ui.pickRes = null; ui.pickBusy = false; $('#pickList').innerHTML = pickList(); return; }
    pickT = setTimeout(async () => {
      const q = v.trim();
      const local = myIssues.filter(i => (i.key + ' ' + i.summary).toLowerCase().includes(q.toLowerCase()));
      ui.pickBusy = true; ui.pickRes = local; $('#pickList') && ($('#pickList').innerHTML = pickList());
      try {
        const isKey = /^[A-Za-z][A-Za-z0-9_]*-\d+$/.test(q);
        const j = isKey ? `key = "${q.toUpperCase()}"` : `text ~ "${q.replace(/["\\]/g, ' ')}*" ORDER BY updated DESC`;
        const res = (await jql(j, 'summary,status,issuetype', 20)).map(norm);
        if (ui.pickQ === v) { const seen = new Set(local.map(i => i.key)); ui.pickRes = [...local, ...res.filter(i => !seen.has(i.key))]; }
      } catch { /* keep local matches */ }
      if (ui.pickQ === v) { ui.pickBusy = false; const pl = $('#pickList'); if (pl) pl.innerHTML = pickList(); }
    }, 350);
  }

  // ---------------------------------------------------------------- export
  function download(name, rows) {
    const csv = rows.map(r => r.map(v => { v = v == null ? '' : String(v); return /[",\r\n]/.test(v) ? `"${v.replace(/"/g, '""')}"` : v; }).join(',')).join('\r\n');
    const a = document.createElement('a');
    a.href = URL.createObjectURL(new Blob(['\ufeff' + csv], { type: 'text/csv;charset=utf-8' }));
    a.download = name; document.body.appendChild(a); a.click();
    setTimeout(() => { URL.revokeObjectURL(a.href); a.remove(); }, 2000);
  }
  const h2 = h => (+h || 0).toFixed(2);
  function exportDays(keys, name) {
    const rows = [['Date', 'Weekday', 'Work day', 'Clock in', 'Clock out', 'Clocked hours', 'Break minutes', 'Jira logged hours', 'Hours vs target', 'Tasks (tracked or logged)']];
    for (const k of keys.filter(x => x <= todayK())) {
      const i = dayInfo(k), wd = isWorkday(k);
      rows.push([k, WD[parseDk(k).getDay()], wd ? 'yes' : 'no', i.src === 'clock' ? fmtClock(i.first) : '', i.src === 'clock' ? fmtClock(i.last) : '', h2(i.clock), Math.round(i.breakMin), h2(i.jira), h2(i.hours - dueOn(i)),
        topTasks(i).map(([key, m]) => `${key} ${(S.meta[key] || {}).summary || ''} (${h2(m / 60)}h)`).join('; ')]);
    }
    download(name, rows);
  }
  function exportTasks() {
    const keys = rangeDays(ui.range).filter(k => k <= todayK());
    const rows = [['Key', 'Summary', 'Type', 'Status', 'Tracked hours', 'Jira logged hours', 'Days']];
    Object.values(taskAgg(keys)).sort((a, b) => Math.max(b.min, b.jira) - Math.max(a.min, a.jira)).forEach(r => {
      const n = taskName(r.key), m = S.meta[r.key] || {};
      rows.push([r.key.startsWith('_') ? '' : r.key, n.name, m.type || '', m.status || '', h2(r.min / 60), h2(r.jira / 60), r.days.size]);
    });
    download(`time-by-task-${ui.range}-${todayK()}.csv`, rows);
  }

  // ---------------------------------------------------------------- tooltip & toast
  const tip = $('#tip');
  let tipEl = null;
  document.addEventListener('mouseover', e => {
    const t = e.target.closest && e.target.closest('[data-tip]');
    tipEl = t && t.getAttribute('data-tip') ? t : null;
    if (!tipEl) { tip.hidden = true; return; }
    tip.textContent = tipEl.getAttribute('data-tip'); tip.hidden = false; placeTip(e);
  });
  document.addEventListener('mousemove', e => { if (tipEl) placeTip(e); });
  document.addEventListener('mouseleave', () => { tip.hidden = true; tipEl = null; });
  function placeTip(e) {
    const r = tip.getBoundingClientRect();
    let x = e.clientX + 14, y = e.clientY + 14;
    if (x + r.width > innerWidth - 6) x = e.clientX - r.width - 14;
    if (y + r.height > innerHeight - 6) y = e.clientY - r.height - 14;
    tip.style.left = Math.max(6, x) + 'px'; tip.style.top = Math.max(6, y) + 'px';
  }
  let toastT = null;
  function toast(msg) {
    const t = $('#toast'); t.textContent = msg; t.hidden = false;
    clearTimeout(toastT); toastT = setTimeout(() => { t.hidden = true; }, 4000);
  }

  // ---------------------------------------------------------------- input
  document.addEventListener('click', e => {
    const el = e.target.closest('button, [data-open]');
    if (!el) { if (e.target === $('#sheet')) { ui.sheet = null; renderSheet(); } return; }
    const ds = el.dataset;
    if (ds.view) { ui.view = ds.view; save(); render(); }
    else if (ds.range) { ui.range = ds.range; save(); render(); }
    else if (ds.src) { ui.src = ds.src; save(); render(); }
    else if (ds.open) { Promise.resolve(crew.openIssue(ds.open)).catch(err => toast(errText(err))); }
    else if (ds.clock) doClock(ds.clock);
    else if (ds.log) { ui.confirmLog = ds.log; render(); }
    else if (ds.logok) logWork(ds.logok, +ds.min);
    else if ('logno' in ds) { ui.confirmLog = null; render(); }
    else if ('unpin' in ds) setPin(null);
    else if ('ai' in ds) runAI();
    else if (ds.export) {
      if (ds.export === 'days') exportDays(rangeDays(ui.range), `hours-${ui.range}-${todayK()}.csv`);
      else if (ds.export === 'tasks') exportTasks();
      else exportDays(Object.keys(S.days).concat(wl ? Object.keys(wl.byDay) : []).filter((k, i, a) => a.indexOf(k) === i).sort(), `hours-all-${todayK()}.csv`);
    }
    else if ('close' in ds) { ui.sheet = null; renderSheet(); }
    else if ('pick' in ds) {
      const key = ds.pick;
      const it = key && ((ui.pickRes || []).concat(myIssues).find(i => i.key === key) || { key, summary: (S.meta[key] || {}).summary || '' });
      setPin(it || null); ui.sheet = null; ui.pickQ = ''; ui.pickRes = null; renderSheet();
    }
    else if ('wd' in ds) {
      const d = +ds.wd, w = S.settings.workDays;
      S.settings.workDays = w.includes(d) ? w.filter(x => x !== d) : [...w, d].sort();
      save(); renderSheet(); render();
    }
    else if (el.id === 'btnPick') { ui.sheet = 'picker'; ui.pickQ = ''; ui.pickRes = null; renderSheet(); if (!myIssues.length) loadMine().then(() => { const pl = $('#pickList'); if (pl) pl.innerHTML = pickList(); }); }
    else if (el.id === 'btnSettings') { ui.sheet = 'settings'; ui.clearArm = false; renderSheet(); }
    else if (el.id === 'btnRefresh') { tick(); refreshJira(); }
    else if (el.id === 'btnClear') {
      if (!ui.clearArm) { ui.clearArm = true; renderSheet(); return; }
      S.days = {}; S.ai = null; S.lastTick = Date.now(); ui.clearArm = false;
      syncEvents(); updateDay(); save(); renderSheet(); render(); toast('Tracked history cleared');
    }
  });
  document.addEventListener('input', e => {
    if (e.target.id === 'pickQ') onPickInput(e.target.value);
  });
  document.addEventListener('change', e => {
    if (e.target.id === 'setTarget') { const v = +e.target.value; if (v >= 1 && v <= 16) { S.settings.target = v; save(); render(); } }
    if (e.target.id === 'setLate') { S.settings.lateHour = +e.target.value; save(); render(); }
  });
  document.addEventListener('keydown', e => {
    if (e.key === 'Escape' && ui.sheet) { ui.sheet = null; renderSheet(); }
    if (e.key === 'Enter' && e.target.id === 'pickQ') { const first = $('#pickList [data-pick]:not([data-pick=""])'); if (first) first.click(); }
  });

  let rsT = null;
  const onResize = () => { cancelAnimationFrame(rsT); rsT = requestAnimationFrame(() => { const c = isCompact(); if (c !== document.body.classList.contains('compact')) render(); else drawCharts(); }); };
  window.addEventListener('resize', onResize);
  if (window.ResizeObserver) new ResizeObserver(onResize).observe($('#main'));

  // ---------------------------------------------------------------- start
  async function start() {
    try {
      await refreshCtx();
      await load();
      syncEvents(); updateDay();
      render();
    } catch (e) {
      console.error(e);
      $('#main').innerHTML = `<div class="empty">${ic('E783')}Couldn't start: ${esc(errText(e))}</div>`;
    }
    requestAnimationFrame(() => { Promise.resolve(crew.ready()).catch(() => {}); });

    const on = (n, f) => { try { crew.on(n, f); } catch { /* older Crew */ } };
    on('clockIn', onClockEvent); on('clockOut', onClockEvent); on('break', onClockEvent);
    on('focusChanged', f => { accumulate(); ctx.focusedIssue = f || null; render(); });
    let mineT = null; const soonMine = () => { clearTimeout(mineT); mineT = setTimeout(loadMine, 3000); };
    on('issueChanged', soonMine); on('issueAssigned', soonMine);
    let lastPoll = 0; on('polled', () => { if (Date.now() - lastPoll > 4 * 60000) { lastPoll = Date.now(); loadMine(); } });
    on('themeChanged', t => { ctx.theme = t; render(); });
    on('window', w => { ctx.window = w; render(); });
    on('shown', () => { render(); tick(); });
    on('tabButton', p => { if (p && (p.id === 'in' || p.id === 'break')) doClock(p.id); });

    updateTabButtons();
    setInterval(tick, 30000);
    setInterval(live, 1000);
    setInterval(loadMine, 5 * 60000);
    setInterval(loadWorklogs, 15 * 60000);
    tick();
    refreshJira();
  }
  start();
})();
