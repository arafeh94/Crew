// Preview helper: only runs when the page is opened outside Crew (no window.crew). Crew ignores it.
(() => {
  if (window.crew) return;
  const q = new URLSearchParams(location.search);
  const dark = q.has('dark');
  const vars = dark
    ? { strip: '#1c1c1c', page: '#202020', card: '#2b2b2b', card2: '#323232', border: '#3d3d3d', text1: '#f3f3f3', text2: '#c5c5c5', text3: '#8f8f8f', accent: '#4cc2ff', 'accent-hover': '#47b1e8', 'accent-pressed': '#42a1d2', 'accent-text': '#99ebff', 'on-accent': '#000000', success: '#6ccb5f', warning: '#fce100', critical: '#ff99a4', info: '#60cdff', review: '#d7a6ff' }
    : { strip: '#eeeeee', page: '#f3f3f3', card: '#ffffff', card2: '#f7f7f7', border: '#e3e3e3', text1: '#1b1b1b', text2: '#5d5d5d', text3: '#8a8a8a', accent: '#0067c0', 'accent-hover': '#1975c5', 'accent-pressed': '#3183ca', 'accent-text': '#003e92', 'on-accent': '#ffffff', success: '#0f7b0f', warning: '#9d5d00', critical: '#c42b1c', info: '#0067c0', review: '#8764b8' };
  for (const [k, v] of Object.entries(vars)) document.documentElement.style.setProperty('--crew-' + k, v);
  window.addEventListener('error', e => { const d = document.createElement('pre'); d.style.cssText = 'position:fixed;bottom:0;left:0;right:0;background:#c00;color:#fff;z-index:999;margin:0;padding:6px;font-size:11px'; d.textContent = 'ERROR: ' + e.message + ' @' + e.lineno; document.body.appendChild(d); });

  const pad = n => String(n).padStart(2, '0');
  const dk = d => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
  const issues = [
    ['CRW-101', 'Build time report widget', 'In Progress', 'indeterminate', 'Story'],
    ['CRW-88', 'Fix login redirect loop on SSO', 'In Review', 'indeterminate', 'Bug'],
    ['OPS-12', 'Rotate staging certificates', 'To Do', 'new', 'Task'],
    ['CRW-120', 'Board filter by sprint', 'To Do', 'new', 'Story'],
    ['WEB-7', 'Landing page copy update', 'In Progress', 'indeterminate', 'Task'],
  ];
  const fields = i => ({ summary: i[1], status: { name: i[2], statusCategory: { key: i[3] } }, issuetype: { name: i[4] } });
  const store = {};
  const days = {}, wlogs = {};
  let seed = 7; const rnd = () => (seed = (seed * 9301 + 49297) % 233280) / 233280;
  for (let i = 1; i <= 40; i++) {
    const d = new Date(); d.setDate(d.getDate() - i); d.setHours(0, 0, 0, 0);
    const wd = d.getDay(); if ((wd === 0 || wd === 6) && rnd() > 0.15) continue;
    if (i > 26) { // older: only Jira worklogs
      for (const [k] of issues.slice(0, 3)) (wlogs[k] = wlogs[k] || []).push({ author: { accountId: 'me' }, started: new Date(d.getTime() + 10 * 3.6e6).toISOString(), timeSpentSeconds: Math.round((1 + rnd() * 2.5) * 3600) });
      continue;
    }
    const start = d.getTime() + (8 + rnd() * 1.5) * 3.6e6;
    const hours = 6.5 + rnd() * 3.8 + (i % 6 === 0 ? 1.5 : 0);
    const brk = rnd() < 0.25 ? 5 : 20 + rnd() * 40;
    const end = start + hours * 3.6e6 + brk * 60000;
    const tasks = {}; let left = hours * 60;
    for (const [k] of issues) { if (left <= 0) break; const m = Math.min(left, 40 + rnd() * 200); tasks[k] = m; left -= m; }
    days[dk(d)] = { clockH: hours, workMin: hours * 60, breakMin: brk, first: start, last: end, tasks, events: [{ t: start, type: 'in' }, { t: start + 3 * 3.6e6, type: 'break' }, { t: start + 3 * 3.6e6 + brk * 60000, type: 'in' }, { t: end, type: 'out' }], logged: {} };
    for (const [k, m] of Object.entries(tasks)) if (rnd() < 0.7) (wlogs[k] = wlogs[k] || []).push({ author: { accountId: 'me' }, started: new Date(start).toISOString(), timeSpentSeconds: Math.round(m * 60 * 0.9) });
  }
  const sod = new Date(); sod.setHours(0, 5, 0, 0); const t0 = new Date(Math.max(sod.getTime(), Date.now() - 5.3 * 3.6e6)); const span = Date.now() - t0.getTime();
  const today = dk(new Date());
  days[today] = { clockH: 0, workMin: 0, breakMin: 12, first: t0.getTime(), last: Date.now(), tasks: { 'CRW-101': 140, 'CRW-88': 55, _none: 10 }, events: [{ t: t0.getTime(), type: 'in' }, { t: t0.getTime() + span * 0.45, type: 'break' }, { t: t0.getTime() + span * 0.5, type: 'in' }], logged: {} };
  wlogs['CRW-88'] = (wlogs['CRW-88'] || []).concat({ author: { accountId: 'me' }, started: new Date().toISOString(), timeSpentSeconds: 3600 });
  store['tb-state'] = { days, meta: {}, settings: { target: 8, workDays: [1, 2, 3, 4, 5], lateHour: 19 }, lastTick: Date.now() - 30000, ui: { view: q.get('view') || 'today', range: q.get('range') || 'week', src: 'tracked' } };
  const clockState = { state: 'in', since: new Date(t0.getTime() + span * 0.5).toISOString() };
  // Like Crew: todayHours is the whole day without breaks, and stays put once clocked out.
  const worked = { bank: span * 0.45, from: t0.getTime() + span * 0.5 };
  const handlers = {};
  window.crew = {
    context: async () => ({
      user: { accountId: 'me', name: 'Demo User', siteUrl: 'https://example.atlassian.net' },
      clock: { ...clockState, todayHours: (worked.bank + (clockState.state === 'in' ? Date.now() - worked.from : 0)) / 3.6e6 },
      workHours: { month: today.slice(0, 7), hours: 21.5 },
      focusedIssue: null, theme: { name: dark ? 'Dark' : 'Light', dark }, window: { width: innerWidth, height: innerHeight, state: 'normal' },
    }),
    on: (n, h) => { (handlers[n] = handlers[n] || []).push(h); }, off: () => {},
    ready: async () => { document.title += ' ✓'; },
    jira: async (m, p) => {
      if (p.includes('/search/jql')) {
        if (p.includes('worklogAuthor')) return { status: 200, body: { isLast: true, issues: issues.filter(i => wlogs[i[0]]).map(i => ({ key: i[0], fields: { ...fields(i), worklog: { total: wlogs[i[0]].length, worklogs: wlogs[i[0]] } } })) } };
        return { status: 200, body: { isLast: true, issues: issues.filter(i => i[3] !== 'done').map(i => ({ key: i[0], fields: fields(i) })) } };
      }
      if (m === 'POST') return { status: 201, body: {} };
      return { status: 200, body: { accountId: 'me', worklogs: [] } };
    },
    ask: async () => { await new Promise(r => setTimeout(r, 300)); return { json: { headline: 'You are working long, steady weeks — mostly on CRW-101 — with short breaks and a few late finishes.', suggestions: [{ title: 'Set a hard stop at 18:00', detail: 'Three of your last ten days ran past 19:00. Put a recurring 17:30 wrap-up block in your calendar.' }, { title: 'Take a real lunch break', detail: 'Several 9h+ days had under 15 minutes of break. Use Take a break so it is tracked.' }, { title: 'Split CRW-101', detail: 'It absorbs over half your time. Break it into smaller issues so progress and estimates are visible.' }] } }; },
    openIssue: async k => console.log('open', k), focusIssue: async () => {}, notify: async () => {}, tabButtons: async () => {},
    clock: async a => { const now = Date.now(); if (clockState.state === 'in') worked.bank += now - worked.from; worked.from = now; clockState.state = a === 'out' ? 'out' : a === 'in' ? 'in' : clockState.state === 'break' ? 'in' : 'break'; clockState.since = new Date().toISOString(); },
    storage: { get: async k => store[k], set: async (k, v) => { store[k] = v; }, remove: async k => { delete store[k]; }, keys: async () => Object.keys(store) },
  };
})();
