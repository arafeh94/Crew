// Preview helper: only runs when the page is opened outside Crew (no window.crew). Crew ignores it.
// ?light for the light theme, ?place=amman to skip the internet lookup, ?view=month|athkar|settings.
(() => {
  if (window.crew) return;
  const q = new URLSearchParams(location.search);
  const vars = q.has('light')
    ? { strip: '#eeeeee', page: '#f3f3f3', card: '#ffffff', card2: '#f7f7f7', border: '#e3e3e3', text1: '#1b1b1b', text2: '#5d5d5d', text3: '#8a8a8a', accent: '#0067c0', 'accent-hover': '#1975c5', 'accent-pressed': '#3183ca', 'accent-text': '#003e92', 'on-accent': '#ffffff', success: '#0f7b0f', warning: '#9d5d00', critical: '#c42b1c', info: '#0067c0', review: '#8764b8' }
    : { strip: '#141414', page: '#1A1A1A', card: '#222222', card2: '#2B2B2B', border: '#343434', text1: '#EDEDED', text2: '#A3A3A3', text3: '#6E6E6E', accent: '#C2410C', 'accent-hover': '#D14B13', 'accent-pressed': '#A8380A', 'accent-text': '#FF9A66', 'on-accent': '#FFFFFF', success: '#3CC47C', warning: '#E8B931', critical: '#F05252', info: '#5EA2FF', review: '#A78BFA' };
  for (const [k, v] of Object.entries(vars)) document.documentElement.style.setProperty('--crew-' + k, v);
  window.addEventListener('error', e => { const d = document.createElement('pre'); d.style.cssText = 'position:fixed;bottom:0;left:0;right:0;background:#c00;color:#fff;z-index:999;margin:0;padding:6px;font-size:11px'; d.textContent = 'ERROR: ' + e.message + ' @' + e.lineno; document.body.appendChild(d); });

  const store = {};
  if (q.get('place') === 'amman') store['pt-state'] = { loc: { name: 'Amman', country: 'Jordan', lat: 31.95, lng: 35.93, tz: 'Asia/Amman', auto: true, at: Date.now() }, view: q.get('view') || 'today' };
  const reminders = new Map();
  window.mockReminders = reminders;
  window.crew = {
    storage: { get: async k => store[k] ?? null, set: async (k, v) => { store[k] = JSON.parse(JSON.stringify(v)); }, remove: async k => { delete store[k]; }, keys: async () => Object.keys(store) },
    reminders: {
      set: async (id, r) => { const at = new Date(r.at).getTime(); reminders.set(id, { id, at, title: r.title, text: r.text, until: r.until ?? null, stay: !!r.stay }); return reminders.get(id); },
      remove: async id => reminders.delete(id),
      list: async () => [...reminders.values()].filter(r => r.at > Date.now()).sort((a, b) => a.at - b.at),
    },
    on: () => {}, off: () => {}, ready: () => {}, context: async () => ({}),
  };
})();
