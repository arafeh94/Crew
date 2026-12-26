// Connect's page: onboarding (log profiles), the profile switcher, and the log explorer (search, facets, volume chart,
// a virtual table with raw rows, the detail panel) with bug reports through Crew. The logic lives in aws.js, logs.js,
// kinds.js, source.js and profiles.js; this file draws it and wires the clicks.
(() => {
  'use strict';
  const Aws = window.ConnectAws, L = window.ConnectLogs, S = window.ConnectSource, P = window.ConnectProfiles, O = window.ConnectOci;
  const K = window.ConnectKinds || {};
  const Ai = window.ConnectAi;
  const KINDS = [L.backend, K.celery, K.database, K.redis, K.elastic].filter(Boolean);
  const SWATCHES = 6;
  /** A profile's avatar colour slot: the one the user picked, else a steady one from its environment name. */
  const colorOf = p => (Number.isInteger(p.color) && p.color >= 0 && p.color < SWATCHES ? p.color : L.colorSlot(p.env));
  const kindOf = id => KINDS.find(k => k.id === id) || L.backend;
  const RANGES = [['5m', 'Last 5 min', 5], ['15m', 'Last 15 min', 15], ['1h', 'Last 1 hour', 60], ['24h', 'Last 24 hours', 1440], ['7d', 'Last 7 days', 10080]];
  const REGIONS = ['eu-central-1', 'eu-west-1', 'eu-west-2', 'eu-west-3', 'eu-north-1', 'eu-south-1', 'me-central-1', 'me-south-1', 'us-east-1', 'us-east-2', 'us-west-1', 'us-west-2', 'ap-south-1', 'ap-southeast-1', 'ap-southeast-2', 'ap-northeast-1', 'ca-central-1', 'sa-east-1'];
  const CARET = String.fromCharCode(0x25BE);
  const ROW = 33; // 32px row + its divider

  const $ = s => document.querySelector(s);
  const el = (tag, attrs = {}, ...kids) => {
    const e = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs)) {
      if (v === undefined || v === null || v === false) continue;
      if (k === 'class') e.className = v;
      else if (k === 'text') e.textContent = v;
      else if (k === 'style') e.style.cssText = v;
      else if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
      else if (v === true) e.setAttribute(k, '');
      else e.setAttribute(k, v);
    }
    for (const c of kids.flat()) if (c !== null && c !== undefined && c !== false) e.append(c.nodeType ? c : document.createTextNode(String(c)));
    return e;
  };
  const icon = code => el('span', { class: 'ico', 'aria-hidden': 'true', text: String.fromCharCode(code) });
  const now = () => Date.now();
  const errText = e => (e && e.message) || String(e);

  // ---------------------------------------------------------------- toasts

  function toast(text, error = false) {
    const t = el('div', { class: 'toast' + (error ? ' error' : ''), role: error ? 'alert' : 'status', text });
    $('#toasts').append(t);
    setTimeout(() => t.remove(), error ? 5000 : 2000);
  }

  async function copy(text, done) {
    try { await navigator.clipboard.writeText(text); toast(done); }
    catch { toast("Couldn't copy to the clipboard", true); }
  }

  // ---------------------------------------------------------------- state

  const store = { get: k => crew.storage.get(k), set: (k, v) => crew.storage.set(k, v) };
  const profiles = P.Profiles(store, P.IndexedDbKey());
  const queue = S.Queue(350);
  const logins = new Map(); // key id → decrypted login (memory only)
  const views = new Map();  // profile id → its explorer view
  let cur = null;           // the view on screen
  let hidden = false;

  async function loginFor(keyRef) {
    if (!logins.has(keyRef)) logins.set(keyRef, await profiles.login(keyRef));
    return logins.get(keyRef);
  }

  // A call cancelled while it waited its turn (another range was picked) is skipped, not sent.
  const callFor = profile => (action, payload, o = {}) => queue.run(async () => Aws.logs(await loginFor(profile.key), action, payload, { region: profile.region, signal: o.signal }));

  // ---------------------------------------------------------------- OCI (through connect's helper on this PC)

  const isOci = p => !!p && p.source === 'oci';
  const ociGroup = svc => `OCI · ${svc.code}`;

  /** The port and token connect's helper writes while it runs, from the folder the user picked once. */
  async function helperState() {
    const id = settings().ociFolder;
    if (!id || !crew.listFiles) return null;
    let files;
    try { files = await crew.listFiles(id, { extensions: ['json'] }); } catch { return null; }
    const f = files.find(x => x.path === O.STATE_FILE);
    if (!f) return null;
    try { return await (await fetch(f.url, { cache: 'no-store' })).json(); } catch { return null; }
  }
  const helper = O.Helper({ readState: helperState });

  function ociClient(v) {
    const c = O.Client({
      code: v.profile.service, helper,
      follow: () => v.live && !!v.range.preset,
      from: () => v.from,
      memory: { get: () => crew.storage.get('ociTail.' + v.profile.service), set: t => crew.storage.set('ociTail.' + v.profile.service, t) },
      onMode: () => { if (v === cur) { updateTopbar(); renderOciNote(v); } },
    });
    window.addEventListener('pagehide', () => { c.stop(); });
    return c;
  }

  function renderOciNote(v) {
    const box = $('#ociNote'), mode = v.oci && v.oci.mode;
    const text = mode === 'opening' ? 'Opening the tunnel to OCI. This takes about a minute.'
      : mode === 'fallback' ? 'Can’t reach the pods. Showing OCI Logging, which runs 3–5 minutes behind.' : '';
    box.hidden = !text || v.source.state === 'error';
    box.classList.toggle('warn', mode === 'fallback');
    box.firstElementChild.textContent = text;
    $('#ociRetry').hidden = mode !== 'fallback';
  }

  const settings = () => profiles.data.settings;
  const tz = () => settings().tz || 'UTC';

  // ---------------------------------------------------------------- boot

  async function boot() {
    await profiles.load();
    window.addEventListener('keydown', onKey);
    document.addEventListener('mousedown', e => {
      const t = e.target;
      if (t.closest('.menu, .modal-bg, .toasts, .resizer')) return;
      if (cur && cur.selected && !$('#drawer').hidden && !t.closest('#drawer') && !(t.closest('.row .line') && !t.closest('.chev'))) closeDrawer(cur);
      const side = $('#sidebar');
      if (side.classList.contains('open') && !t.closest('#sidebar, #filtersBtn')) side.classList.remove('open');
    });
    document.addEventListener('click', e => {
      if (!cur || !cur.expanded.size || e.target.closest('.menu, .modal-bg, .toasts, .resizer')) return;
      const row = e.target.closest('.row');
      const away = [...cur.expanded].filter(id => !row || row.dataset.id !== id);
      if (!away.length) return;
      for (const id of away) { cur.expanded.delete(id); const r = cur.rows.get(id); if (r) { r.remove(); cur.rows.delete(id); } }
      layout(cur);
      render(cur);
    }, true);
    window.addEventListener('resize', () => cur && render(cur));
    wireResizers();
    if (crew.on) {
      crew.on('hidden', () => { hidden = true; for (const v of views.values()) v.source.setHidden(true); });
      crew.on('shown', () => { hidden = false; for (const v of views.values()) v.source.setHidden(false); });
    }
    wireTopbar();
    if (!profiles.data.onboarded || !profiles.data.profiles.length) openOnboarding(1);
    else openProfile(settings().profile || profiles.data.profiles[0].id);
    crew.ready && crew.ready();
  }

  // ---------------------------------------------------------------- top bar

  function wireTopbar() {
    const q = $('#q');
    q.addEventListener('keydown', e => {
      if (!cur) return;
      if (e.key === 'Enter') { e.preventDefault(); if (aiMode) askAi(cur, q.value); else applyQuery(cur, q.value); }
      else if (e.key === 'Escape') { if (aiBusy) stopAi(); if (aiMode) setAiMode(false); q.value = cur.query; q.classList.remove('bad'); q.blur(); }
    });
    $('#aiBtn').hidden = !(crew.ask && Ai);
    $('#aiBtn').addEventListener('click', () => { if (!aiBusy) setAiMode(!aiMode); });
    $('#rangeBtn').addEventListener('click', e => openRangeMenu(e.currentTarget));
    $('#tzBtn').addEventListener('click', e => openZoneMenu(e.currentTarget, tz(), async z => {
      await profiles.setSettings({ tz: z });
      updateTopbar();
      if (cur) { buildHead(cur); refreshTimes(cur); renderDrawer(cur); }
    }));
    $('#liveBtn').addEventListener('click', () => cur && setLive(cur, !cur.live));
    $('#avatarBtn').addEventListener('click', e => openProfileMenu(e.currentTarget));
    $('#filtersBtn').addEventListener('click', () => $('#sidebar').classList.toggle('open'));
    $('#colsBtn').addEventListener('click', e => cur && openColumnsMenu(e.currentTarget));
    $('#csvBtn').addEventListener('click', () => cur && exportCsv(cur));
    $('#retryBtn').addEventListener('click', () => cur && startView(cur));
    $('#ociRetry').addEventListener('click', async () => { const v = cur; if (!v || !v.oci) return; v.source.stop(); await v.oci.reset(); startView(v); });
    $('#newPill').addEventListener('click', () => { $('#table').scrollTop = 0; });
    $('#table').addEventListener('scroll', () => { if (!cur) return; if ($('#table').scrollTop < 4) { cur.newCount = 0; updatePill(cur); } scheduleRender(cur); }, { passive: true });
  }

  // ---------------------------------------------------------------- resizable panes

  const PANES = {
    side: { key: 'sideW', css: '--side-w', def: 232, min: 180, max: 480, el: () => $('#sidebar'), size: (r, x) => x - r.left },
    drawer: { key: 'drawerW', css: '--drawer-w', def: 400, min: 320, max: 900, el: () => $('#drawer'), size: (r, x) => r.right - x },
  };

  function setPane(p, w, save) {
    const room = $('#explorer').clientWidth - 360; // the table keeps at least this much
    const width = Math.round(Math.max(p.min, Math.min(p.max, Math.max(p.min, room), w)));
    $('#explorer').style.setProperty(p.css, width + 'px');
    if (save) profiles.setSettings({ [p.key]: width });
    if (cur) render(cur);
    return width;
  }

  /** Drag the line between panes to resize; arrows nudge it; double-click puts it back. Widths are remembered. */
  function wireResizers() {
    for (const p of Object.values(PANES)) if (settings()[p.key]) $('#explorer').style.setProperty(p.css, settings()[p.key] + 'px');
    document.querySelectorAll('.resizer').forEach(h => {
      const p = PANES[h.dataset.pane];
      h.addEventListener('pointerdown', e => {
        if (e.button !== 0) return;
        e.preventDefault();
        h.setPointerCapture(e.pointerId);
        h.classList.add('dragging');
        document.body.classList.add('resizing');
        const r = p.el().getBoundingClientRect();
        let w = r.width;
        const move = ev => { w = setPane(p, p.size(r, ev.clientX), false); };
        const up = () => {
          h.removeEventListener('pointermove', move);
          h.classList.remove('dragging');
          document.body.classList.remove('resizing');
          setPane(p, w, true);
        };
        h.addEventListener('pointermove', move);
        h.addEventListener('pointerup', up, { once: true });
        h.addEventListener('pointercancel', up, { once: true });
      });
      h.addEventListener('dblclick', () => setPane(p, p.def, true));
      h.addEventListener('keydown', e => {
        if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
        e.preventDefault();
        e.stopPropagation();
        const grow = (e.key === 'ArrowRight') === (h.dataset.pane === 'side');
        setPane(p, p.el().getBoundingClientRect().width + (grow ? 16 : -16), true);
      });
    });
  }

  function showChrome(explorer) {
    for (const id of ['#search', '#rangeBtn', '#tzBtn', '#liveBtn', '#avatarBtn', '#env', '#filtersBtn']) $(id).hidden = !explorer;
    $('#setupStep').hidden = explorer;
    $('#explorer').hidden = !explorer;
    $('#onboard').hidden = explorer;
  }

  function updateTopbar() {
    if (!cur) return;
    const p = cur.profile;
    const env = $('#env');
    env.textContent = p.env;
    env.className = 'env-badge' + (L.isLive(p.env) ? ' live' : '');
    const r = cur.range;
    const preset = RANGES.find(x => x[0] === r.preset);
    $('#rangeBtn').textContent = preset ? `${preset[1]} · ${L.day(now(), tz())}` : `${L.day(r.from, tz())} ${L.clock(r.from, tz(), false).slice(0, 5)} – ${L.day(r.to, tz())} ${L.clock(r.to, tz(), false).slice(0, 5)}`;
    $('#tzBtn').textContent = `${L.zoneLabel(now(), tz())} ${CARET}`;
    $('#tzBtn').setAttribute('aria-label', `Time zone: ${L.zoneLabel(now(), tz())}`);
    const live = $('#liveBtn');
    const recon = cur.live && cur.source.state === 'reconnecting';
    live.className = 'btn live-btn' + (cur.live ? (recon ? ' reconnecting' : ' on') : '');
    live.textContent = recon ? 'Reconnecting…' : '● Live tail';
    const oci = cur.live && cur.oci && cur.source.state !== 'error' && cur.oci.mode;
    if (oci === 'opening') { live.className = 'btn live-btn'; live.textContent = '● Connecting'; }
    else if (oci === 'behind' || oci === 'fallback') { live.className = 'btn live-btn reconnecting'; live.textContent = '● 3–5 min behind'; }
    else if (oci === 'reconnecting') { live.className = 'btn live-btn reconnecting'; live.textContent = 'Reconnecting…'; }
    live.setAttribute('aria-pressed', String(cur.live));
    const av = $('#avatar');
    av.textContent = L.initials(p.env, kindOf(p.kind).label);
    av.style.setProperty('--c', `var(--avatar-${colorOf(p)})`);
    $('#avatarBtn').setAttribute('aria-label', `Profile: ${p.env} · ${kindOf(p.kind).label}`);
  }

  // ---------------------------------------------------------------- menus

  let openMenu = null;
  function closeMenu() {
    if (!openMenu) return;
    openMenu.el.remove();
    openMenu.anchor.setAttribute('aria-expanded', 'false');
    document.removeEventListener('mousedown', openMenu.off);
    openMenu = null;
  }
  function popup(anchor, menu, alignRight = false) {
    closeMenu();
    document.body.append(menu);
    const r = anchor.getBoundingClientRect();
    const w = menu.offsetWidth;
    menu.style.top = `${r.bottom + 6}px`;
    menu.style.left = `${Math.max(8, Math.min(window.innerWidth - w - 8, alignRight ? r.right - w : r.left))}px`;
    anchor.setAttribute('aria-expanded', 'true');
    // A click outside closes it; the listener goes with the menu, however the menu closes.
    const off = e => { if (!menu.contains(e.target) && !anchor.contains(e.target)) closeMenu(); };
    openMenu = { el: menu, anchor, off };
    document.addEventListener('mousedown', off);
  }

  function openRangeMenu(anchor) {
    const v = cur;
    const m = el('div', { class: 'menu', role: 'menu' });
    for (const [id, label] of RANGES) {
      m.append(el('button', { class: 'item' + (v.range.preset === id ? ' on' : ''), role: 'menuitem', text: label, onclick: () => { closeMenu(); setRange(v, { preset: id }); } }));
    }
    m.append(el('div', { class: 'sep' }));
    const toLocal = t => new Date(t + L.zoneOffset(t, tz())).toISOString().slice(0, 16);
    const fromLocal = s => L.fromZone(Date.parse(s + ':00Z'), tz());
    const { from, to } = rangeTimes(v.range);
    const a = el('input', { class: 'input', type: 'datetime-local', value: toLocal(from), 'aria-label': 'From' });
    const b = el('input', { class: 'input', type: 'datetime-local', value: toLocal(to), 'aria-label': 'To' });
    m.append(el('div', { class: 'custom' }, el('span', { class: 'label', text: `Custom (${tz()})` }), a, b,
      el('button', { class: 'btn primary sm', text: 'Apply', onclick: () => {
        const f = fromLocal(a.value), t = fromLocal(b.value);
        if (!(f < t)) { toast('The start has to be before the end', true); return; }
        closeMenu();
        setRange(v, { from: f, to: t });
      } })));
    popup(anchor, m);
  }

  const localZone = (() => { try { return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'; } catch { return 'UTC'; } })();
  const allZones = (() => { try { return Intl.supportedValuesOf('timeZone'); } catch { return ['Asia/Dubai', 'Europe/London', 'America/New_York']; } })();

  /** The time-zone dropdown (top bar and the default-view step): UTC and yours first, then every zone, with a search. */
  function openZoneMenu(anchor, current, pick) {
    if (openMenu && openMenu.anchor === anchor) { closeMenu(); return; }
    const t = now();
    const cur0 = L.zoneId(current);
    const m = el('div', { class: 'menu zone-menu', role: 'menu' });
    const search = el('input', { class: 'input', placeholder: 'Search city or zone', 'aria-label': 'Search time zones', autocomplete: 'off', spellcheck: 'false' });
    const list = el('div', { class: 'zones' });
    const item = (z, note) => el('button', { class: 'item' + (z === cur0 ? ' on' : ''), role: 'menuitem', onclick: () => { closeMenu(); pick(z); } },
      el('span', { class: 'z' }, el('b', { text: note || L.zoneCity(z) }), z !== 'UTC' ? el('small', { text: z.replace(/_/g, ' ') }) : null),
      el('span', { class: 'off', text: L.offsetText(t, z) }));
    const draw = () => {
      const q = search.value.trim().toLowerCase().replace(/\s+/g, '_');
      const kids = [];
      if (!q) {
        kids.push(item('UTC'));
        if (localZone !== 'UTC') kids.push(item(localZone, `Your time · ${L.zoneCity(localZone)}`));
        if (cur0 !== 'UTC' && cur0 !== localZone) kids.push(item(cur0));
        kids.push(el('div', { class: 'sep' }));
      }
      const hits = allZones.filter(z => !q || z.toLowerCase().includes(q) || L.zoneCity(z).toLowerCase().replace(/ /g, '_').includes(q) || L.offsetText(t, z).toLowerCase().replace('−', '-').includes(q.replace(/_/g, '')));
      for (const z of hits.slice(0, 80)) kids.push(item(z));
      if (!hits.length) kids.push(el('div', { class: 'muted', style: 'padding:8px 10px', text: 'No zone matches' }));
      list.replaceChildren(...kids);
    };
    search.addEventListener('input', draw);
    search.addEventListener('keydown', e => {
      if (e.key === 'Enter') { const b = list.querySelector('button.item'); if (b) b.click(); }
      else if (e.key === 'Escape') { e.stopPropagation(); closeMenu(); anchor.focus(); }
    });
    m.append(search, list);
    draw();
    popup(anchor, m, true);
    search.focus();
  }

  function openColumnsMenu(anchor) {
    const v = cur;
    const m = el('div', { class: 'menu', role: 'menu' });
    for (const c of v.kind.columns) {
      if (c.width === 'flex') continue;
      const box = el('input', { type: 'checkbox' });
      box.checked = !v.hiddenCols.has(c.key);
      box.addEventListener('change', () => { if (box.checked) v.hiddenCols.delete(c.key); else v.hiddenCols.add(c.key); rebuildRows(v); });
      m.append(el('label', { class: 'item facet', style: 'padding:8px 10px' }, box, el('span', { class: 'lbl', text: c.label })));
    }
    popup(anchor, m, true);
  }

  function openProfileMenu(anchor) {
    if (openMenu && openMenu.anchor === anchor) { closeMenu(); return; }
    const v = cur;
    const p = v.profile;
    const k = kindOf(p.kind);
    const st = v.source.state;
    const stateText = st === 'error' ? 'Not connected' : st === 'reconnecting' ? 'Reconnecting…' : 'Connected';
    const m = el('div', { class: 'menu profile-menu', role: 'menu' });
    m.append(el('div', { class: 'me' },
      el('span', { class: 'avatar', style: `--c: var(--avatar-${colorOf(p)})`, text: L.initials(p.env, k.label) }),
      el('span', { class: 't' },
        el('b', {}, `${p.env} · ${k.label} `, el('span', { class: 'state' + (st === 'error' ? ' bad' : ''), title: stateText, 'aria-label': stateText, text: '●' })),
        el('small', { text: p.group, title: p.group })),
      el('button', { class: 'btn ghost sm manage', text: 'Manage', onclick: () => { closeMenu(); openOnboarding(2, { manage: true, edit: p.id }); } })),
      swatches(p));
    const sw = el('div', { class: 'switch' }, el('span', { class: 'label', text: 'Switch profile' }));
    for (const o of profiles.data.profiles) {
      if (o.id === p.id) continue;
      const ok = kindOf(o.kind);
      const running = views.has(o.id) && views.get(o.id).live && views.get(o.id).source.state === 'live';
      sw.append(el('button', { class: 'item', role: 'menuitem', onclick: () => { closeMenu(); openProfile(o.id); } },
        el('span', { class: 'avatar', style: `--c: var(--avatar-${colorOf(o)})`, text: L.initials(o.env, ok.label) }),
        el('span', { class: 't' }, el('b', { text: `${o.env} · ${ok.label}` }), el('small', { text: o.group })),
        running ? el('span', { class: 'dot', 'aria-label': 'streaming' }) : null));
    }
    sw.append(el('button', { class: 'item', role: 'menuitem', onclick: () => { closeMenu(); openOnboarding(2, { manage: true }); } },
      el('span', { class: 'plus', text: '+' }), el('span', { text: 'Add another profile' })));
    m.append(sw);
    popup(anchor, m, true);
  }

  /** The profile's colour choices, in the profile menu: a pick recolours its avatars where they are. */
  function swatches(p) {
    const row = el('div', { class: 'swatches', role: 'radiogroup', 'aria-label': 'Profile colour' });
    const draw = () => row.querySelectorAll('button').forEach((b, i) => { b.classList.toggle('on', i === colorOf(p)); b.setAttribute('aria-checked', String(i === colorOf(p))); });
    for (let i = 0; i < SWATCHES; i++) {
      row.append(el('button', { class: 'swatch', role: 'radio', style: `--c: var(--avatar-${i})`, 'aria-label': `Colour ${i + 1}`, onclick: async () => {
        await profiles.updateProfile(p.id, { color: i });
        draw();
        document.querySelectorAll('.profile-menu .me .avatar').forEach(a => a.style.setProperty('--c', `var(--avatar-${i})`));
        updateTopbar();
      } }));
    }
    draw();
    return row;
  }

  function modal(build) {
    return new Promise(resolve => {
      const bg = el('div', { class: 'modal-bg' });
      const box = el('div', { class: 'modal', role: 'dialog', 'aria-modal': 'true' });
      const done = v => { bg.remove(); document.removeEventListener('keydown', esc, true); resolve(v); };
      const esc = e => { if (e.key === 'Escape') { e.stopPropagation(); done(null); } };
      document.addEventListener('keydown', esc, true);
      bg.addEventListener('mousedown', e => { if (e.target === bg) done(null); });
      build(box, done);
      bg.append(box);
      document.body.append(bg);
      const f = box.querySelector('button, input, select');
      if (f) f.focus();
    });
  }

  // ---------------------------------------------------------------- views (one per opened profile)

  function makeView(profile) {
    const kind = kindOf(profile.kind);
    const v = {
      profile, kind,
      query: '', match: () => true,
      range: { preset: settings().range || '15m' },
      live: settings().live !== false,
      filtered: [], tops: [], total: 0,
      selected: null, focus: null,
      expanded: new Set(), rawTab: new Map(), heights: new Map(),
      hiddenCols: new Set(), seen: {}, rows: new Map(),
      newCount: 0, scrollTop: 0, lastFacets: 0, zooms: [],
      tbody: el('div', { class: 'tbody', role: 'rowgroup' }),
      histoBars: [],
    };
    if (isOci(profile)) v.oci = ociClient(v);
    v.source = S.Source({
      group: profile.group, kind, call: v.oci ? v.oci.call : callFor(profile),
      onChange: c => onSourceChange(v, c),
      onState: s => onSourceState(v, s),
    });
    if (v.oci) { const stop = v.source.stop; v.source.stop = () => { stop(); v.oci.stop(); }; } // its tunnel closes too
    v.source.setHidden(hidden);
    v.tbody.addEventListener('click', e => onRowClick(v, e));
    return v;
  }

  function rangeTimes(r) {
    if (r.preset) { const m = (RANGES.find(x => x[0] === r.preset) || RANGES[1])[2]; const t = now(); return { from: t - m * 60e3, to: t }; }
    return { from: r.from, to: r.to };
  }

  function startView(v) {
    const { from, to } = rangeTimes(v.range);
    v.from = from; v.to = to;
    v.load = { at: performance.now(), first: null, ms: null }; // how long the range takes to load: see loaded()
    v.source.start({ from, to, live: v.live && !!v.range.preset });
  }

  /** A chart click or drag: the range it covers, keeping where it came from so Zoom out goes back a step. */
  function zoomTo(v, r) {
    const back = { range: v.range, live: v.live };
    setRange(v, r);
    v.zooms.push(back);
    renderSummary(v);
  }

  function zoomOut(v) {
    const back = v.zooms.pop();
    if (!back) return;
    const rest = v.zooms;
    v.live = back.live && !!back.range.preset;
    setRange(v, back.range);
    v.zooms = rest;
    renderSummary(v);
  }

  function setRange(v, r) {
    v.zooms = []; // a range picked from the menu (or a zoom out) starts over
    v.range = r;
    if (r.preset) profiles.setSettings({ range: r.preset });
    else v.live = false;
    updateTopbar();
    startView(v);
  }

  function setLive(v, on) {
    v.live = on;
    if (on && !v.range.preset) v.range = { preset: '15m' };
    if (on) { $('#table').scrollTop = 0; startView(v); }
    else { if (v.load && v.load.ms == null) v.load = null; v.source.stop(); } // a load cut short has no time
    updateTopbar();
  }

  const placeholderFor = v => (v && v.kind.id !== 'backend' ? 'Search: level:ERROR  field:value  -word  "exact text"' : 'Search: tenant_id:46 OR tenant_id:9  status:5xx  -path:/health');

  function openProfile(id) {
    const p = profiles.profile(id) || profiles.data.profiles[0];
    if (!p) { openOnboarding(2); return; }
    if (cur) { cur.scrollTop = $('#table').scrollTop; cur.tbody.remove(); }
    let v = views.get(p.id);
    const fresh = !v;
    if (!v) { v = makeView(p); views.set(p.id, v); }
    cur = v;
    profiles.setSettings({ profile: p.id });
    showChrome(true);
    $('#q').value = v.query;
    if (aiMode) setAiMode(false);
    $('#q').placeholder = placeholderFor(v);
    $('#q').classList.remove('bad');
    document.querySelectorAll('#table > .tbody').forEach(t => { if (t !== v.tbody) t.remove(); });
    $('#thead').parentNode.insertBefore(v.tbody, $('#empty'));
    buildHead(v);
    buildHisto(v);
    $('#sidebar').replaceChildren();
    v.facetEls = null;
    updateTopbar();
    if (fresh) startView(v);
    else { refreshAll(v); $('#table').scrollTop = v.scrollTop; }
    renderDrawer(v);
    renderOciNote(v);
  }

  // ---------------------------------------------------------------- source → screen

  function onSourceState(v, s) {
    if (s.state === 'idle' || s.state === 'live' || s.state === 'error') loaded(v, s.state);
    if (v !== cur) return;
    updateTopbar();
    const banner = $('#banner');
    if (s.state === 'error') {
      banner.hidden = false;
      banner.firstElementChild.textContent = s.message || 'Something went wrong.';
      $('#retryBtn').textContent = s.fatal ? 'Edit profile' : 'Retry';
      $('#retryBtn').onclick = s.fatal ? () => openOnboarding(2, { manage: true, edit: v.profile.id }) : () => startView(v);
      if (s.fatal) logins.delete(v.profile.key);
    } else if (s.state !== 'reconnecting') banner.hidden = true;
    $('#histo').classList.toggle('loading', s.state === 'loading');
    // Every state, not only loading: a load that ends with no events changes no row, so nothing else swaps the
    // skeleton for "No activity" (it stayed up as if still loading).
    renderEmpty(v);
    renderOciNote(v);
    const note = $('#note');
    note.hidden = !v.source.truncated;
    if (v.source.truncated) note.textContent = `Showing the newest ${v.source.events.length.toLocaleString()} events of this range. Narrow the range or the search to see older ones.`;
  }

  function onSourceChange(v, c) {
    if (v.load && v.load.first == null && v.load.ms == null && c.added.length) v.load.first = performance.now() - v.load.at;
    if (c.reset) {
      for (const r of v.rows.values()) r.remove();
      v.rows.clear();
      v.heights.clear();
      if (!c.added.length) { v.filtered = []; if (v === cur) refreshAll(v); return; }
    }
    for (const id of c.removed) { const r = v.rows.get(id); if (r) { r.remove(); v.rows.delete(id); } v.expanded.delete(id); v.heights.delete(id); if (v.selected === id) v.selected = null; }
    for (const ev of c.changed) { const r = v.rows.get(ev.id); if (r) { r.remove(); v.rows.delete(ev.id); } }
    if (v !== cur) return;
    // Rows added above the view keep what's on screen where it is; count them for the "new events" pill.
    const table = $('#table');
    let above = 0;
    if (!c.reset && table.scrollTop > 4) {
      const topTs = v.filtered.length ? v.filtered[0].ts : -Infinity;
      for (const ev of c.added) if (ev.ts >= topTs && v.match(ev)) above++;
      if (above) { v.newCount += above; table.scrollTop += above * ROW; }
    }
    refreshAll(v, !c.reset);
    if (c.changed.some(ev => ev.id === v.selected)) renderDrawer(v);
  }

  function refreshAll(v, throttled = false) {
    v.filtered = v.source.events.filter(v.match);
    layout(v);
    render(v);
    const t = now();
    if (!throttled || t - v.lastFacets > 600) { v.lastFacets = t; renderFacets(v); renderHisto(v); renderSummary(v); }
    else if (!v.facetTimer) v.facetTimer = setTimeout(() => { v.facetTimer = null; if (v === cur) { v.lastFacets = now(); renderFacets(v); renderHisto(v); renderSummary(v); } }, 650);
    updatePill(v);
    renderEmpty(v);
  }

  function updatePill(v) {
    const pill = $('#newPill');
    pill.hidden = !(v.newCount > 0 && $('#table').scrollTop > 4);
    pill.textContent = `↑ ${v.newCount} new event${v.newCount === 1 ? '' : 's'}`;
  }

  // ---------------------------------------------------------------- search

  // ---------------------------------------------------------------- AI search (crew.ask, through Relay)

  let aiMode = false, aiBusy = false, aiRun = 0;
  const AI_WAIT = 25e3; // longer than this and the model is too slow for a search box

  function setAiMode(on) {
    aiMode = on;
    const q = $('#q'), b = $('#aiBtn');
    $('#search').classList.toggle('ai', on);
    b.setAttribute('aria-pressed', String(on));
    q.classList.remove('bad');
    q.value = on ? '' : (cur ? cur.query : '');
    q.placeholder = on ? 'Ask in plain words: 401s on /auth for tenant 46 in the last hour' : placeholderFor(cur);
    q.focus();
  }

  async function askAi(v, question) {
    question = question.trim();
    if (!question || aiBusy) return;
    const q = $('#q'), box = $('#search'), b = $('#aiBtn');
    const run = ++aiRun;
    aiBusy = true;
    box.classList.add('thinking');
    q.readOnly = true;
    b.textContent = 'Thinking…';
    let timer;
    try {
      const t = now();
      const text = Ai.prompt({ question, kind: v.kind.label, events: v.source.events, now: t, zone: L.zoneCity(tz()), offset: L.offsetText(t, tz()), query: v.query });
      const late = new Promise((_, no) => { timer = setTimeout(() => no(new Error(`no answer in ${AI_WAIT / 1000} s; the AI model is too slow right now (Esc stops it sooner)`)), AI_WAIT); });
      const reply = await Promise.race([crew.ask(text, { schema: Ai.SCHEMA }), late]);
      if (run !== aiRun || v !== cur) return;
      const r = Ai.read(reply, L.compile);
      setAiMode(false);
      applyQuery(v, r.query);
      if (r.range) setRange(v, r.range);
      toast(r.summary ? `AI: ${r.summary}` : 'AI search applied');
    } catch (e) {
      if (run === aiRun) toast(`AI search: ${errText(e)}`, true);
    } finally {
      clearTimeout(timer);
      if (run === aiRun) endAi();
    }
  }

  /** Esc while the AI thinks: its answer, when it comes, is dropped. */
  function stopAi() { aiRun++; endAi(); }

  function endAi() {
    aiBusy = false;
    $('#search').classList.remove('thinking');
    $('#q').readOnly = false;
    $('#aiBtn').textContent = String.fromCharCode(0x2726) + ' Ask AI';
  }

  function applyQuery(v, text) {
    const q = $('#q');
    try {
      v.match = L.compile(text);
      v.query = text.trim();
      q.classList.remove('bad');
      q.value = v.query;
    } catch (e) {
      q.classList.add('bad');
      toast(`Search: ${errText(e)}`, true);
      return;
    }
    $('#table').scrollTop = 0;
    v.newCount = 0;
    refreshAll(v);
  }

  // ---------------------------------------------------------------- facets

  const LEVEL_SW = { INFO: 'var(--info)', WARN: 'var(--warn)', ERROR: 'var(--error)' };
  const STATUS_SW = { '2xx': 'var(--ok)', '3xx': 'var(--info)', '4xx': 'var(--warn)', '5xx': 'var(--error)' };

  function renderFacets(v) {
    const side = $('#sidebar');
    const groups = L.facets(v.source.events, v.kind, v.query, v.seen);
    if (!v.facetEls) { v.facetEls = new Map(); side.replaceChildren(); }
    v.openFacets = v.openFacets || new Set();
    for (const g of groups) {
      let sec = v.facetEls.get(g.key);
      if (!sec) {
        // The group's heading with All and None (tick or untick the whole group), and Show more under a long one.
        const all = el('button', { class: 'link', type: 'button', text: 'All', title: 'Tick all' });
        const none = el('button', { class: 'link', type: 'button', text: 'None', title: 'Untick all' });
        const more = el('button', { class: 'link more', type: 'button', hidden: true });
        sec = { el: el('section', {}, el('div', { class: 'fhead' }, el('h2', { class: 'label', text: g.title }), el('span', { class: 'fall' }, all, none)), more),
          items: new Map(), all, none, more, values: [] };
        all.addEventListener('click', () => applyQuery(v, L.toggleGroup(v.query, g.key, sec.values, true)));
        none.addEventListener('click', () => applyQuery(v, L.toggleGroup(v.query, g.key, sec.values, false)));
        more.addEventListener('click', () => {
          if (v.openFacets.has(g.key)) v.openFacets.delete(g.key); else v.openFacets.add(g.key);
          renderFacets(v);
        });
        v.facetEls.set(g.key, sec);
        side.append(sec.el);
      }
      sec.values = g.items.map(it => it.value);
      const { shown, hidden } = L.shownFacets(g.items, v.openFacets.has(g.key));
      const visible = new Set(shown.map(it => it.value));
      const order = [];
      for (const it of g.items) {
        let row = sec.items.get(it.value);
        if (!row) {
          const box = el('input', { type: 'checkbox' });
          box.addEventListener('change', () => {
            const next = L.toggleFacet(v.query, g.key, it.value, box.checked);
            applyQuery(v, next);
          });
          const sw = g.key === 'level' ? LEVEL_SW[it.value] : g.key === 'status' ? STATUS_SW[it.value] : null;
          row = { el: el('label', { class: 'facet' }, box, el('span', { class: 'sw', style: sw ? `background:${sw}` : null }), el('span', { class: 'lbl', text: it.label }), el('span', { class: 'n' })), box };
          sec.items.set(it.value, row);
        }
        row.box.checked = it.on;
        row.el.querySelector('.n').textContent = it.count.toLocaleString();
        row.el.classList.toggle('zero', it.count === 0);
        row.el.hidden = !visible.has(it.value);
        order.push(row.el);
      }
      for (const [val, row] of sec.items) if (!order.includes(row.el)) { row.el.remove(); sec.items.delete(val); }
      order.forEach((r, i) => { if (sec.el.children[i + 1] !== r) sec.el.insertBefore(r, sec.el.children[i + 1] || null); });
      sec.all.disabled = g.items.every(it => it.on);
      sec.none.disabled = g.items.length === 0 || g.items.every(it => !it.on);
      const open = v.openFacets.has(g.key);
      sec.more.hidden = !open && hidden === 0;
      sec.more.textContent = open ? 'Show less' : `Show ${hidden.toLocaleString()} more`;
    }
  }

  // ---------------------------------------------------------------- volume chart

  const BARS = 40;
  function buildHisto(v) {
    const h = $('#histo');
    h.replaceChildren();
    v.histoBars = [];
    for (let i = 0; i < BARS; i++) {
      const b = el('div', { class: 'bar' }, el('i', { class: 'i' }), el('i', { class: 'w' }), el('i', { class: 'e' }));
      v.histoBars.push(b);
      h.append(b);
    }
    const tip = el('div', { class: 'tip', hidden: true });
    h.append(tip);
    let drag = null;
    const at = e => { const r = h.getBoundingClientRect(); return Math.max(0, Math.min(BARS - 1, Math.floor((e.clientX - r.left - 20) / ((r.width - 40) / BARS)))); };
    h.onmousemove = e => {
      if (!v.buckets) return;
      const i = at(e), b = v.buckets[i];
      tip.hidden = false;
      tip.textContent = `${L.clock(b.t0, tz(), false)}–${L.clock(b.t1, tz(), false)}  info ${b.INFO} · warn ${b.WARN} · error ${b.ERROR}`;
      const r = h.getBoundingClientRect();
      tip.style.left = `${Math.min(r.width - tip.offsetWidth - 8, Math.max(8, e.clientX - r.left + 10))}px`;
      if (drag) { drag.b = i; v.histoBars.forEach((bar, j) => bar.classList.toggle('sel', j >= Math.min(drag.a, drag.b) && j <= Math.max(drag.a, drag.b))); }
    };
    h.onmouseleave = () => { tip.hidden = true; };
    h.onmousedown = e => { drag = { a: at(e), b: at(e) }; e.preventDefault(); };
    window.addEventListener('mouseup', () => {
      if (!drag || v !== cur) { drag = null; return; }
      const a = Math.min(drag.a, drag.b), b = Math.max(drag.a, drag.b);
      drag = null;
      v.histoBars.forEach(bar => bar.classList.remove('sel'));
      if (!v.buckets) return;
      zoomTo(v, { from: Math.floor(v.buckets[a].t0), to: Math.ceil(v.buckets[b].t1) });
    });
  }

  function renderHisto(v) {
    const from = v.from ?? rangeTimes(v.range).from;
    const to = v.live && v.range.preset ? now() : v.to ?? now();
    const buckets = L.histogram(v.filtered, from, to, BARS);
    v.buckets = buckets;
    const max = Math.max(1, ...buckets.map(b => b.INFO + b.WARN + b.ERROR));
    buckets.forEach((b, i) => {
      const [ii, w, e] = v.histoBars[i].children;
      ii.style.height = `${(b.INFO / max) * 100}%`;
      w.style.height = `${(b.WARN / max) * 100}%`;
      e.style.height = `${(b.ERROR / max) * 100}%`;
    });
  }

  function renderSummary(v) {
    const s = L.summary(v.filtered);
    const parts = [`<b>${s.total.toLocaleString()}</b> event${s.total === 1 ? '' : 's'}`, `${s.warn} warning${s.warn === 1 ? '' : 's'}`, `${s.error} error${s.error === 1 ? '' : 's'}`];
    if (v.kind.id === 'backend') parts.push(`${s.tenants} tenant${s.tenants === 1 ? '' : 's'}`);
    if (v.load && v.load.ms != null) parts.push(`loaded in ${secs(v.load.ms)}` + (v.load.first != null && v.load.ms - v.load.first > 500 ? ` (first rows ${secs(v.load.first)})` : ''));
    $('#summary').innerHTML = parts.join(' · ');
    // Ways back, beside the count: only while there is something to undo.
    const resets = [];
    if (v.zooms.length) resets.push(el('button', { class: 'chip-btn', onclick: () => zoomOut(v) }, icon(0xE71F), 'Zoom out'));
    if (v.query) resets.push(el('button', { class: 'chip-btn', onclick: () => applyQuery(v, '') }, icon(0xE711), 'Clear filters'));
    $('#resets').replaceChildren(...resets);
  }

  /**
   * A range finished loading (or failed): keeps how long it took, from startView to the last window from AWS, for
   * the summary line, and writes it to the console with the range and the number of events.
   */
  function loaded(v, state) {
    if (!v.load || v.load.ms != null) return;
    v.load.ms = performance.now() - v.load.at;
    const span = secs((v.to - v.from), true);
    console.info(`Connect: ${v.profile.env} ${v.kind.label} · ${span} range · ${state === 'error' ? 'failed' : v.source.events.length + ' events'} in ${Math.round(v.load.ms)} ms` +
      (v.load.first != null ? ` (first rows ${Math.round(v.load.first)} ms)` : ''));
    if (state === 'error') v.load = null;
    else if (v === cur) renderSummary(v);
  }

  /** ms as "850 ms", "4.2 s" or "1 min 5 s"; long: a span such as "5 days" or "2 h". */
  function secs(ms, long) {
    if (long) { const h = ms / 36e5; return h >= 48 ? `${Math.round(h / 24)} days` : h >= 1 ? `${Math.round(h)} h` : `${Math.round(ms / 6e4)} min`; }
    if (ms < 1000) return `${Math.round(ms)} ms`;
    if (ms < 60e3) return `${(ms / 1000).toFixed(1)} s`;
    return `${Math.floor(ms / 60e3)} min ${Math.round((ms % 60e3) / 1000)} s`;
  }

  function exportCsv(v) {
    const blob = new Blob([L.csv(v.filtered, v.kind, tz())], { type: 'text/csv' });
    const a = el('a', { href: URL.createObjectURL(blob), download: `${v.profile.env}-${v.kind.label}-${new Date(now()).toISOString().slice(0, 16).replace(':', '')}.csv`.replace(/\s+/g, '-') });
    document.body.append(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(a.href), 1000);
  }

  // ---------------------------------------------------------------- table

  function columns(v) { return v.kind.columns.filter(c => !v.hiddenCols.has(c.key)); }

  function buildHead(v) {
    const cols = columns(v);
    const tpl = ['28px', '104px', '64px', ...cols.map(c => (c.width === 'flex' ? 'minmax(240px, 1fr)' : c.width + 'px'))].join(' ');
    $('#table').style.setProperty('--cols', tpl);
    const head = $('#thead');
    head.replaceChildren(el('div'), el('div', { text: `Time (${L.offsetText(now(), tz())})` }), el('div', { text: 'Level' }), ...cols.map(c => el('div', { class: c.align === 'right' ? 'right' : null, text: c.label })));
  }

  function rebuildRows(v) {
    for (const r of v.rows.values()) r.remove();
    v.rows.clear();
    buildHead(v);
    render(v);
  }

  function refreshTimes(v) {
    buildHead(v);
    for (const [id, r] of v.rows) { const ev = v.source.byId.get(id); const t = r.querySelector('.time'); if (ev && t) t.textContent = L.clock(ev.ts, tz()); }
    renderHisto(v);
  }

  function layout(v) {
    const n = v.filtered.length;
    const tops = new Array(n + 1);
    let y = 0;
    for (let i = 0; i < n; i++) {
      tops[i] = y;
      const id = v.filtered[i].id;
      y += v.expanded.has(id) ? (v.heights.get(id) || 380) : ROW;
    }
    tops[n] = y;
    v.tops = tops;
    v.total = y;
    v.tbody.style.height = `${y}px`;
  }

  let rafPending = null;
  function scheduleRender(v) {
    if (rafPending) return;
    rafPending = requestAnimationFrame(() => { rafPending = null; if (v === cur) render(v); });
  }

  function render(v) {
    const table = $('#table');
    const headH = $('#thead').offsetHeight;
    const top = Math.max(0, table.scrollTop - headH);
    const bottom = top + table.clientHeight;
    const tops = v.tops;
    let lo = 0, hi = v.filtered.length;
    while (lo < hi) { const m = (lo + hi) >> 1; if (tops[m + 1] <= top) lo = m + 1; else hi = m; }
    const first = Math.max(0, lo - 8);
    const keep = new Set();
    for (let i = first; i < v.filtered.length && tops[i] < bottom + 8 * ROW; i++) {
      const ev = v.filtered[i];
      let r = v.rows.get(ev.id);
      if (!r) { r = buildRow(v, ev); v.rows.set(ev.id, r); }
      if (r.parentNode !== v.tbody) v.tbody.append(r);
      r.style.top = `${tops[i]}px`;
      r.classList.toggle('sel', v.selected === ev.id);
      r.classList.toggle('focus', v.focus === ev.id && v.selected !== ev.id);
      keep.add(ev.id);
    }
    for (const [id, r] of v.rows) if (!keep.has(id)) { r.remove(); if (!v.expanded.has(id)) v.rows.delete(id); }
  }

  function cellText(v, ev, c) {
    const val = L.valueOf(ev, c.key);
    if (c.format) { try { return c.format(val, ev); } catch { return ''; } }
    return val == null ? '' : String(val);
  }

  function buildRow(v, ev) {
    const r = el('div', { class: `row ${ev.level}`, role: 'row', 'data-id': ev.id });
    const open = v.expanded.has(ev.id);
    const chev = el('button', { class: 'chev', 'aria-expanded': String(open), 'aria-label': open ? 'Close raw event' : 'Open raw event', 'data-act': 'raw' }, icon(0xE76C));
    const cells = [el('div', {}, chev), el('div', { class: 'time', text: L.clock(ev.ts, tz()) }), el('div', {}, el('span', { class: `badge ${ev.level}`, text: ev.level }))];
    for (const c of columns(v)) {
      if (c.key === 'request') {
        const { lead, rest } = L.requestCell(ev);
        const reported = profiles.data.reports[ev.id];
        cells.push(el('div', {}, lead ? el('span', { class: 'lead', text: lead }) : null, rest, reported ? el('span', { class: 'jira-badge', text: reported }) : null));
        continue;
      }
      let text = cellText(v, ev, c);
      if (c.width === 'flex' && !text) text = ev.title;
      let tone = '';
      if (c.tone) { try { tone = c.tone(L.valueOf(ev, c.key), ev) || ''; } catch { tone = ''; } }
      const reported = c.width === 'flex' ? profiles.data.reports[ev.id] : null;
      cells.push(el('div', { class: [c.align === 'right' ? 'right' : '', tone ? 'tone-' + tone : ''].join(' ').trim() || null }, text, reported ? el('span', { class: 'jira-badge', text: reported }) : null));
    }
    r.append(el('div', { class: 'line', 'data-act': 'select' }, cells));
    if (open) r.append(buildRaw(v, ev));
    return r;
  }

  function onRowClick(v, e) {
    const row = e.target.closest('.row');
    if (!row) return;
    const id = row.dataset.id;
    const act = e.target.closest('[data-act]');
    if (!act) return;
    if (act.dataset.act === 'raw') { e.stopPropagation(); toggleRaw(v, id); return; }
    if (act.dataset.act === 'tab') { v.rawTab.set(id, act.dataset.tab); redrawRow(v, id); return; }
    if (act.dataset.act === 'copyjson') { copyJson(v, id); return; }
    if (act.dataset.act === 'report') { const ev = v.source.byId.get(id); if (ev) report(v, ev); return; }
    if (act.dataset.act === 'select') { if (v.selected === id) closeDrawer(v); else select(v, id); }
  }

  function redrawRow(v, id) {
    const r = v.rows.get(id);
    if (r) { r.remove(); v.rows.delete(id); }
    layout(v);
    render(v);
  }

  function toggleRaw(v, id) {
    if (v.expanded.has(id)) v.expanded.delete(id); else v.expanded.add(id);
    redrawRow(v, id);
  }

  function select(v, id) {
    v.selected = id;
    v.focus = id;
    render(v);
    renderDrawer(v);
  }

  // ---------------------------------------------------------------- raw row viewer

  function buildRaw(v, ev) {
    const tab = v.rawTab.get(ev.id) || 'raw';
    const value = ev.json || { message: ev.text, stream: ev.stream, timestamp: new Date(ev.ts).toISOString() };
    const { lines, truncated } = L.jsonLines(value);
    const notes = [];
    if (truncated.length) notes.push(...truncated.map(k => el('span', { class: 'trunc', text: `${k} truncated` })));
    if (ev.json && ev.json.response_body && /REDACTED/.test(String(ev.json.response_body) + String(ev.json.request_body))) notes.push('secrets redacted by the logger');
    const what = el('span', { class: 'what' }, notes.length ? notes : ev.json ? 'as logged' : 'plain text line');
    const bar = el('div', { class: 'bar' },
      el('div', { class: 'tabs', role: 'tablist' },
        el('button', { class: tab === 'raw' ? 'on' : null, role: 'tab', 'aria-selected': String(tab === 'raw'), 'data-act': 'tab', 'data-tab': 'raw', text: 'Raw event' }),
        el('button', { class: tab === 'access' ? 'on' : null, role: 'tab', 'aria-selected': String(tab === 'access'), 'data-act': 'tab', 'data-tab': 'access', text: 'Access line' })),
      what,
      el('button', { class: 'btn sm', 'data-act': 'copyjson', text: 'Copy JSON' }),
      el('button', { class: 'btn primary sm', 'data-act': 'report', text: 'Report to Jira' }));
    const code = el('div', { class: 'code' });
    if (tab === 'raw') {
      lines.forEach((toks, i) => code.append(el('div', { class: 'ln' }, el('span', { class: 'no', text: String(i + 1) }), ...toks.map(([c, t]) => (c ? el('span', { class: 'j-' + c, text: t }) : t)))));
    } else {
      const during = ev.accessLine ? null : duringOf(v, ev);
      code.append(el('div', { class: 'ln', style: 'padding:0 14px; white-space:pre-wrap' }, ev.accessLine || (during ? `Logged inside ${during.title} (trace ${ev.fields.trace}).` : ev.fields && ev.fields.method ? 'No access line was found for this request.' : 'Not a request: this line was logged on its own.')));
    }
    const foot = tab !== 'raw' ? null : el('div', { class: 'foot', text: ev.accessLine ? ev.accessLine.replace(/^(\w+):\s+/, '$1:     ') : ev.text.split('\n')[0].slice(0, 400) });
    const box = el('div', { class: 'raw' }, bar, code, foot);
    // The row's height follows what it holds (several can be open; each is measured).
    requestAnimationFrame(() => {
      const row = box.parentNode;
      if (!row) return;
      const h = row.offsetHeight + 1;
      if (Math.abs((v.heights.get(ev.id) || 0) - h) > 1) { v.heights.set(ev.id, h); layout(v); render(v); }
    });
    return box;
  }

  function duringOf(v, ev) {
    const t = ev.fields && ev.fields.trace;
    if (!t) return null;
    return v.source.events.find(e => e !== ev && e.fields && e.fields.trace === t && e.fields.method) || null;
  }

  function copyJson(v, id) {
    const ev = v.source.byId.get(id);
    if (!ev) return;
    copy(ev.json ? JSON.stringify(ev.json, null, 2) : ev.text, 'Copied JSON');
  }

  // ---------------------------------------------------------------- detail drawer

  /** Words that look like code (snake_case, dotted names, 'quoted') in mono and amber. */
  function codeWords(text) {
    const out = [];
    const re = /(`[^`]+`|'[^'\s][^']*'|\b[a-z]+_[a-z0-9_]+\b|\b\w+\.\w+(?:\.\w+)*\(?\)?|\buser\b|\btenant\b)/g;
    let last = 0, m;
    while ((m = re.exec(text))) {
      if (m.index > last) out.push(text.slice(last, m.index));
      out.push(el('code', { text: m[0].replace(/^`|`$/g, '') }));
      last = m.index + m[0].length;
    }
    out.push(text.slice(last));
    return out;
  }

  function closeDrawer(v) {
    v.selected = null;
    render(v);
    renderDrawer(v);
  }

  function renderDrawer(v) {
    const d = $('#drawer');
    const ev = v && v.selected ? v.source.byId.get(v.selected) : null;
    if (!ev) {
      // Slides out, then hides (unless it was reopened meanwhile).
      if (!d.hidden && !d.classList.contains('out')) {
        d.classList.add('out');
        setTimeout(() => { if (d.classList.contains('out')) { d.classList.remove('out'); d.hidden = true; d.replaceChildren(); } }, 140);
      }
      return;
    }
    d.classList.remove('out');
    d.hidden = false;
    const project = profiles.data.projects[v.profile.id];
    const head = el('div', { class: 'head' },
      el('span', { class: `badge ${ev.level}`, text: ev.level === 'WARN' ? 'WARNING' : ev.level }),
      el('button', { class: 'icon-btn', 'aria-label': 'Close details', onclick: () => closeDrawer(v) }, icon(0xE711)));
    const acts = el('div', { class: 'acts' },
      el('button', { class: 'btn primary', onclick: () => report(v, ev) }, el('span', { text: '+' }), 'Report bug in Jira'),
      el('button', { class: 'btn', onclick: () => { const b = bugDraft(v, ev); copy(`${b.summary}\n\n${b.description}`, 'Copied the bug text'); } }, 'Copy'));
    const to = project ? el('div', { class: 'to' }, `Reports go to ${project} · `, el('button', { class: 'link', text: 'change', onclick: () => chooseProject(v, true) })) : null;
    const scroll = el('div', { class: 'scroll' });
    scroll.append(el('h3', {}, ev.fields && ev.fields.method ? ev.title : codeWords(ev.title)));
    const grid = el('dl', { class: 'grid' });
    const rows = [...((ev.detail && ev.detail.grid) || [])];
    const during = duringOf(v, ev);
    if (during && !rows.some(r => r[0] === 'during')) rows.splice(1, 0, ['during', during.title]);
    rows.push(['time', L.zoneId(tz()) === 'UTC' ? `${L.clock(ev.ts, 'UTC', false)} UTC` : `${L.clock(ev.ts, 'UTC', false)} UTC · ${L.clock(ev.ts, tz(), false)} ${L.zoneCity(tz())}`]);
    if (ev.stream) rows.push(['stream', ev.stream]);
    for (const [k, val] of rows) {
      const dd = el('dd');
      if (k === 'trace_id') dd.append(el('button', { class: 'link mono', text: val, onclick: () => { $('#q').value = `trace_id:${val}`; applyQuery(v, `trace_id:${val}`); } }));
      else dd.textContent = val;
      grid.append(el('dt', { text: k }), dd);
    }
    scroll.append(grid);
    const stack = ev.detail && ev.detail.stack;
    if (stack && stack.length && ev.level !== 'INFO') {
      scroll.append(el('h4', { class: 'label', style: 'margin:0', text: 'Stack · app frames only' }));
      const box = el('div', { class: 'stack' });
      const frames = stack.slice().reverse(); // innermost first
      const app = frames.filter(f => f.app);
      const lib = frames.filter(f => !f.app);
      // A frame: where (the full path on hover; a click copies file:line), the function, and the line of code.
      const frame = (f, cls, where) => el('button', { class: ['frame', cls].filter(Boolean).join(' '), title: `${f.path || f.file}:${f.line}`, onclick: () => copy(`${f.file}:${f.line}`, `Copied ${f.file}:${f.line}`) },
        el('span', { class: 'loc', text: `${where}:${f.line}` }), el('span', { class: 'fn', text: f.fn }), f.code ? el('code', { class: 'src', text: f.code }) : null);
      (app.length ? app : frames.slice(0, 1)).forEach((f, i) => box.append(frame(f, i === 0 ? 'top' : null, f.file.split('/').slice(-2).join('/'))));
      if (lib.length && app.length) {
        const names = [...new Set(lib.map(f => f.file.split('/')[0]))].slice(0, 4).join(', ');
        const more = el('button', { class: 'more', text: `+ ${lib.length} library frame${lib.length === 1 ? '' : 's'} (${names})` });
        more.onclick = () => { more.replaceWith(...lib.map(f => frame(f, 'lib', f.file))); };
        box.append(more);
      }
      scroll.append(box);
    }
    for (const b of (ev.detail && ev.detail.blocks) || []) scroll.append(el('div', { class: 'block' }, el('h4', { class: 'label', style: 'margin:0', text: b.title }), el('pre', { text: b.text })));
    const code = ev.detail && ev.detail.code;
    if (code && !(stack && stack.length && ev.level !== 'INFO' && code.lang === 'text')) scroll.append(el('div', { class: 'block' }, el('h4', { class: 'label', style: 'margin:0', text: code.lang === 'sql' ? 'Query' : 'Text' }), el('pre', { text: code.text })));
    d.replaceChildren(head, acts, ...(to ? [to] : []), scroll);
  }

  // ---------------------------------------------------------------- Jira

  function bugDraft(v, ev) {
    const p = v.profile;
    const f = ev.fields || {};
    const lines = [`Found in the ${p.env} ${v.kind.label} logs with Connect.`, ''];
    lines.push(`- Environment: ${p.env}`, `- Log group: ${p.group}`, `- Time: ${new Date(ev.ts).toISOString().replace('T', ' ').slice(0, 23)} UTC${L.zoneId(tz()) === 'UTC' ? '' : ` · ${L.clock(ev.ts, tz())} ${L.zoneLabel(ev.ts, tz())}`}`);
    if (f.method) lines.push(`- Request: ${ev.title}${f.status != null ? ` → ${f.status}` : ''}${f.latency != null ? ` (${Math.round(f.latency)} ms)` : ''}`);
    for (const [k, val] of (ev.detail && ev.detail.grid) || []) if (!['status', 'latency'].includes(k)) lines.push(`- ${k}: ${val}`);
    const stack = ev.detail && ev.detail.stack;
    if (stack && stack.length) {
      const app = stack.filter(x => x.app);
      lines.push('', 'Stack (app frames, innermost last):', '```text', ...(app.length ? app : stack).map(x => `${x.file}:${x.line} in ${x.fn}`), '```');
    }
    const raw = ev.json ? JSON.stringify(ev.json, null, 2) : ev.text;
    if (raw.length <= 3000) lines.push('', 'Raw event:', '```' + (ev.json ? 'json' : 'text'), raw, '```');
    else lines.push('', 'The raw event is attached.');
    const enc = s => btoa(unescape(encodeURIComponent(s)));
    return {
      summary: `${p.env}: ${ev.title}`.slice(0, 120),
      description: lines.join('\n'),
      labels: ['connect'],
      files: raw.length > 3000 ? [{ name: `event-${String(ev.id).slice(-12)}.${ev.json ? 'json' : 'txt'}`, type: ev.json ? 'application/json' : 'text/plain', data: enc(raw) }] : [],
    };
  }

  async function chooseProject(v, force = false) {
    let projects;
    try { projects = await crew.jiraProjects(); }
    catch (e) { toast(`Couldn't read Crew's Jira projects: ${errText(e)}`, true); return null; }
    if (!projects || !projects.length) { toast('Crew has no Jira project set up. Add one in Crew’s Settings.', true); return null; }
    const saved = profiles.data.projects[v.profile.id];
    if (!force && saved && projects.some(p => p.key === saved)) return saved;
    let key = projects.length === 1 ? projects[0].key : null;
    if (!key) {
      key = await modal((box, done) => {
        box.append(el('h2', { text: 'Which Jira project should the bug go to?' }),
          el('p', { class: 'muted', style: 'margin:0', text: `Remembered for ${v.profile.env} · ${v.kind.label}; change it from the details panel.` }));
        const list = el('div', { class: 'list' });
        for (const p of projects) list.append(el('button', { class: 'opt', onclick: () => done(p.key) }, el('b', { text: p.key }), el('span', { text: p.name })));
        box.append(list, el('div', { class: 'row-end' }, el('button', { class: 'btn ghost', text: 'Cancel', onclick: () => done(null) })));
      });
    }
    if (key) { await profiles.setProject(v.profile.id, key); if (force) renderDrawer(v); }
    return key;
  }

  async function report(v, ev) {
    if (!crew.reportBug || !crew.jiraProjects) { toast('This Crew can’t open bug reports yet. Update Crew.', true); return; }
    const project = await chooseProject(v);
    if (!project) return;
    try {
      const r = await crew.reportBug({ project, ...bugDraft(v, ev) });
      if (!r) return;
      await profiles.setReport(ev.id, r.key);
      toast(`Sent to Crew · ${r.key}`);
      const row = v.rows.get(ev.id);
      if (row) { row.remove(); v.rows.delete(ev.id); render(v); }
    } catch (e) { toast(errText(e), true); }
  }

  // ---------------------------------------------------------------- empty and loading

  function renderEmpty(v) {
    const box = $('#empty');
    const loading = v.source.state === 'loading' && !v.source.events.length;
    if (loading) {
      v.tbody.hidden = true;
      box.hidden = false;
      box.className = '';
      box.replaceChildren(...Array.from({ length: 12 }, (_, i) => el('div', { class: 'skel' }, el('i', { style: 'width:84px' }), el('i', { style: 'width:44px' }), el('i', { style: `width:${180 + ((i * 53) % 220)}px` }), el('i', { style: 'width:36px' }))));
      return;
    }
    v.tbody.hidden = false;
    if (v.filtered.length || v.source.state === 'error') { box.hidden = true; return; }
    box.hidden = false;
    box.className = 'empty';
    const chips = el('div', { class: 'chips' });
    if (v.query) {
      const terms = v.query.split(/\s+(?=(?:[^"]*"[^"]*")*[^"]*$)/).filter(Boolean);
      for (const t of terms) chips.append(el('span', { class: 'chip' }, t, el('button', { 'aria-label': `Remove ${t}`, text: '×', onclick: () => applyQuery(v, terms.filter(x => x !== t).join(' ')) })));
    }
    const quiet = !v.query && v.source.events.length === 0;
    const wider = widerRange(v.range);
    const preset = RANGES.find(x => x[0] === v.range.preset);
    const where = preset ? `in the ${preset[1].toLowerCase()}` : 'in this range';
    const ask = wider ? ` Look further back, over the ${wider.label.toLowerCase()}?` : '';
    box.replaceChildren(
      el('h3', { text: quiet ? `No activity ${where}` : 'No events match' }),
      el('div', { text: quiet ? `Nothing was logged ${where}.${ask}${v.live ? ' New lines will appear here as they arrive.' : ''}` : 'Remove a filter or widen the range.' }),
      chips,
      wider ? el('button', { class: 'btn', text: `Show the ${wider.label.toLowerCase()}`, onclick: () => setRange(v, wider.range()) }) : null);
  }

  /**
   * The next longer range to offer when a range comes back empty: the next preset (a custom range gets the first
   * preset longer than it), then the last 30 days. null when the range is already that long.
   */
  function widerRange(r) {
    const { from, to } = rangeTimes(r);
    const next = RANGES.find(x => x[2] * 60e3 > to - from + 1000);
    if (next) return { label: next[1], range: () => ({ preset: next[0] }) };
    if (to - from < 29 * 864e5) return { label: 'Last 30 days', range: () => { const t = now(); return { from: t - 30 * 864e5, to: t }; } };
    return null;
  }

  // ---------------------------------------------------------------- keyboard

  function onKey(e) {
    const typing = /INPUT|TEXTAREA|SELECT/.test((e.target && e.target.tagName) || '');
    if (e.key === 'Escape') {
      if (openMenu) { closeMenu(); return; }
      if ($('#sidebar').classList.contains('open')) { $('#sidebar').classList.remove('open'); return; }
      if (cur && cur.selected && !typing) closeDrawer(cur);
      return;
    }
    if (typing || !cur || $('#explorer').hidden || e.ctrlKey || e.metaKey || e.altKey) return;
    const v = cur;
    const idx = () => v.filtered.findIndex(x => x.id === (v.focus || v.selected));
    const move = d => {
      if (!v.filtered.length) return;
      const i = Math.max(0, Math.min(v.filtered.length - 1, idx() + d));
      v.focus = v.filtered[i].id;
      if (v.selected) { v.selected = v.focus; renderDrawer(v); }
      const t = $('#table'), y = v.tops[i] + $('#thead').offsetHeight;
      if (y < t.scrollTop + 32) t.scrollTop = y - 32; else if (y + ROW > t.scrollTop + t.clientHeight) t.scrollTop = y + ROW - t.clientHeight;
      render(v);
    };
    if (e.key === '/') { e.preventDefault(); $('#q').focus(); $('#q').select(); }
    else if (e.key === 'j' || e.key === 'ArrowDown') { e.preventDefault(); move(1); }
    else if (e.key === 'k' || e.key === 'ArrowUp') { e.preventDefault(); move(-1); }
    else if (e.key === 'Enter' && v.focus) { e.preventDefault(); select(v, v.focus); }
    else if ((e.key === ' ' || e.key === 'ArrowRight' || e.key === 'ArrowLeft') && (v.focus || v.selected)) {
      e.preventDefault();
      const id = v.focus || v.selected;
      const open = v.expanded.has(id);
      if (e.key === ' ' || (e.key === 'ArrowRight' && !open) || (e.key === 'ArrowLeft' && open)) toggleRaw(v, id);
    } else if (e.key === 'c' && (v.selected || v.focus)) copyJson(v, v.selected || v.focus);
  }

  // ---------------------------------------------------------------- onboarding

  const ob = { step: 1, manage: false, edit: null, form: null, testing: false, oci: { ok: false, type: '', msg: '' } };

  function blankForm(keep = {}) {
    return { source: 'aws', service: 's3', env: '', keyRef: profiles.data.keys.length ? profiles.data.keys[profiles.data.keys.length - 1].id : 'new', keyId: '', secret: '', region: 'eu-central-1', groups: null, readable: null, listDenied: false, group: '', kind: null, kindPicked: false, msg: '', ok: false, who: null, ...keep };
  }

  function openOnboarding(step, { manage = false, edit = null } = {}) {
    closeMenu();
    if (cur) { cur.scrollTop = $('#table').scrollTop; }
    ob.step = step;
    ob.manage = manage || profiles.data.onboarded;
    ob.edit = edit;
    ob.form = edit ? formFor(edit) : blankForm();
    if (ob.form.source === 'oci') checkOci();
    showChrome(false);
    renderOnboarding();
  }

  function formFor(id) {
    const p = profiles.profile(id);
    if (!p) return blankForm();
    if (isOci(p)) return blankForm({ source: 'oci', service: p.service, env: p.env, group: p.group, kind: p.kind });
    return blankForm({ env: p.env, keyRef: p.key, region: p.region, group: p.group, kind: p.kind, kindPicked: true, readable: [p.group], ok: true, msg: '' });
  }

  function renderOnboarding() {
    const root = $('#onboard');
    $('#setupStep').textContent = `Setup · step ${ob.step} of 3`;
    const steps = el('nav', { class: 'steps', 'aria-label': 'Setup steps' });
    [['Welcome', 1], ['Connect log profiles', 2], ['Pick your default view', 3]].forEach(([label, n]) => {
      const done = n < ob.step;
      steps.append(el('button', { class: 'step' + (n === ob.step ? ' on' : '') + (done ? ' done' : ''), 'aria-current': n === ob.step ? 'step' : null, onclick: () => { if (n === 1 || profiles.data.profiles.length || n === 2) { ob.step = n; renderOnboarding(); } } },
        el('span', { class: 'num', text: done ? '✓' : String(n) }), label));
    });
    const added = el('div', { class: 'added' }, el('h2', { class: 'label', text: 'Profiles added' }));
    for (const p of profiles.data.profiles) {
      const k = kindOf(p.kind);
      const v = views.get(p.id);
      const bad = v && v.source.state === 'error';
      added.append(el('button', { class: 'pcard' + (ob.edit === p.id && ob.step === 2 ? ' on' : ''), style: `--c: var(--avatar-${colorOf(p)})`, onclick: () => { ob.step = 2; ob.edit = p.id; ob.form = formFor(p.id); if (isOci(p)) checkOci(); renderOnboarding(); } },
        el('span', { class: 'd' }), el('span', {}, el('b', { text: p.env }), el('small', { text: `${k.label} · ${p.group}` })),
        el('span', { class: 'st' + (bad ? ' bad' : ''), text: ob.edit === p.id && ob.step === 2 ? 'Editing' : bad ? 'Error' : 'Connected' })));
    }
    if (ob.step === 2 && !ob.edit) {
      const f = ob.form;
      added.append(el('div', { class: 'pcard on', style: `--c: var(--avatar-${colorOf(f)})` }, el('span', { class: 'd' }),
        el('span', {}, el('b', { text: f.env || 'New profile' }), el('small', { text: `${f.kind ? kindOf(f.kind).label : 'Backend'} · ${f.group || 'editing…'}` })),
        el('span', { class: 'st draft', text: 'Draft' })));
    }
    if (profiles.data.profiles.length || ob.step === 2) steps.append(added);
    const main = el('div', { class: 'main' }, el('div', {}, ob.step === 1 ? welcome() : ob.step === 2 ? profileForm() : defaultsForm()));
    root.replaceChildren(steps, main);
  }

  function welcome() {
    return el('div', { class: 'welcome' },
      el('h2', { class: 'title', text: 'Logs for QA, live' }),
      el('p', { class: 'lead', text: 'Connect reads your environments’ logs straight from AWS CloudWatch. Nothing to install: add an AWS access key once, pick the log group, and watch it live.' }),
      el('ul', {}, el('li', { text: 'One profile per environment and service, e.g. Production · Backend or Staging · Celery.' }),
        el('li', { text: 'Search and filter requests, open any line raw, see where an error came from.' }),
        el('li', { text: 'Report a bug to Jira from a log line, with the details filled in.' })),
      el('div', {}, el('button', { class: 'btn primary', text: profiles.data.profiles.length ? 'Continue' : 'Get started', onclick: () => { ob.step = 2; renderOnboarding(); } })));
  }

  function profileForm() {
    const f = ob.form;
    const editing = ob.edit ? profiles.profile(ob.edit) : null;
    const wrap = el('div', { class: 'form' });
    wrap.append(el('div', {},
      el('h2', { class: 'title', text: editing ? 'Edit log profile' : 'Add a log profile' }),
      el('p', { class: 'lead', style: 'margin:0', text: 'A profile is one place logs come from. Add one for each environment and service QA needs to check. You can switch between them from the top bar any time.' })));

    const env = el('input', { class: 'input', id: 'f-env', value: f.env, placeholder: 'e.g. Production, Staging, Dev', autocomplete: 'off' });
    env.addEventListener('input', () => { f.env = env.value; refreshDraftCard(); });
    wrap.append(el('label', { class: 'field' }, el('span', { text: 'Environment' }), env, el('small', { text: 'Shown as the badge in the top bar, e.g. Production, Staging, Dev.' })));

    if (!editing) {
      const seg = el('div', { class: 'seg', role: 'radiogroup', 'aria-label': 'Logs from' });
      for (const [id, label] of [['aws', 'AWS'], ['oci', 'OCI']]) seg.append(el('button', { type: 'button', role: 'radio', class: f.source === id ? 'on' : '', 'aria-checked': String(f.source === id), text: label, onclick: () => pickSource(id) }));
      wrap.append(el('div', { class: 'field' }, el('span', { text: 'Logs from' }), seg));
    }
    if (f.source === 'oci') { ociFields(wrap, f); wrap.append(formFoot(editing, !ob.oci.ok)); return wrap; }

    if (profiles.data.keys.length) {
      const sel = el('select', { class: 'input', id: 'f-keyref' });
      for (const k of profiles.data.keys) sel.append(el('option', { value: k.id, text: `${profiles.masked(k.keyId)}${k.login ? ' · ' + k.login : ''}` }));
      sel.append(el('option', { value: 'new', text: 'A new access key…' }));
      sel.value = f.keyRef;
      sel.addEventListener('change', () => { f.keyRef = sel.value; f.groups = f.readable = null; f.ok = false; f.msg = ''; renderOnboarding(); });
      wrap.append(el('label', { class: 'field' }, el('span', { text: 'AWS key' }), sel, el('small', { text: 'Profiles can share a key: pick one you saved, or add a new one.' })));
    }

    if (f.keyRef === 'new' || !profiles.data.keys.length) {
      const key = el('input', { class: 'input mono', id: 'f-key', value: f.keyId, placeholder: 'AKIA…', autocomplete: 'off', spellcheck: 'false' });
      key.addEventListener('input', () => { f.keyId = key.value.trim(); f.ok = false; });
      const secret = el('input', { class: 'input mono', id: 'f-secret', type: 'password', value: f.secret, autocomplete: 'off', spellcheck: 'false' });
      secret.addEventListener('input', () => { f.secret = secret.value; f.ok = false; });
      const eye = el('button', { class: 'icon-btn', type: 'button', 'aria-label': 'Show the secret', style: 'width:44px;height:auto;border:1px solid var(--border)' }, icon(0xE7B3));
      eye.addEventListener('click', () => { const show = secret.type === 'password'; secret.type = show ? 'text' : 'password'; eye.setAttribute('aria-label', show ? 'Hide the secret' : 'Show the secret'); });
      wrap.append(el('div', { class: 'two' },
        el('label', { class: 'field' }, el('span', { text: 'AWS access key' }), key),
        el('div', { class: 'field' }, el('label', { for: 'f-secret', style: 'font-weight:600' }, 'AWS secret'), el('div', { class: 'secret' }, secret, eye))));
    } else if (editing) {
      const k = profiles.key(f.keyRef);
      const secret = el('input', { class: 'input mono', id: 'f-secret', type: 'password', placeholder: 'Leave empty to keep the saved secret', autocomplete: 'off' });
      secret.addEventListener('input', () => { f.secret = secret.value; f.ok = false; });
      wrap.append(el('label', { class: 'field' }, el('span', { text: `New secret for ${profiles.masked(k && k.keyId)}` }), secret));
    }

    const policy = JSON.stringify({ Version: '2012-10-17', Statement: [{ Effect: 'Allow', Action: ['logs:DescribeLogGroups', 'logs:FilterLogEvents'], Resource: '*' }] }, null, 2);
    wrap.append(el('div', { class: 'lock' }, icon(0xE72E),
      el('div', {}, 'Saved encrypted on this PC and never shown again. Use a read-only IAM user that can only read logs: ',
        el('code', { text: 'logs:DescribeLogGroups' }), ', ', el('code', { text: 'logs:FilterLogEvents' }), '. ',
        el('button', { class: 'link', text: 'Copy policy', onclick: () => copy(policy, 'Copied the IAM policy') }))));

    const region = el('select', { class: 'input', style: 'width:auto', 'aria-label': 'AWS region' });
    for (const r of REGIONS) region.append(el('option', { value: r, text: r }));
    region.value = f.region;
    region.addEventListener('change', () => { f.region = region.value; f.groups = f.readable = null; f.ok = false; renderOnboarding(); });
    const status = el('span', { class: ob.testing ? 'muted' : f.ok ? 'ok' : f.msg ? 'bad' : 'muted', role: 'status', text: ob.testing ? f.msg || 'Testing…' : f.msg });
    const test = el('button', { class: 'btn', text: ob.testing ? 'Testing…' : 'Test connection', disabled: ob.testing, onclick: testConnection });
    wrap.append(el('div', { class: 'test-row' }, test, region, status));

    if (f.listDenied) {
      const g = el('input', { class: 'input mono', id: 'f-group', value: f.group, placeholder: '/ecs/my-app/backend' });
      g.addEventListener('input', () => { f.group = g.value.trim(); if (!f.kindPicked) f.kind = L.guessKind(f.group, KINDS).id; });
      wrap.append(el('label', { class: 'field' }, el('span', { text: 'Log group' }), g, el('small', { text: 'This key can’t list log groups: paste the name. It’s checked when you save.' })));
    } else {
      const g = el('select', { class: 'input mono', id: 'f-group', disabled: !f.readable || !f.readable.length });
      if (!f.readable) g.append(el('option', { value: '', text: 'Test the connection to load the log groups' }));
      else for (const name of f.readable) g.append(el('option', { value: name, text: name }));
      if (f.readable && f.readable.length) { if (!f.readable.includes(f.group)) f.group = f.readable[0]; g.value = f.group; if (!f.kindPicked) f.kind = L.guessKind(f.group, KINDS).id; }
      g.addEventListener('change', () => { f.group = g.value; if (!f.kindPicked) { f.kind = L.guessKind(f.group, KINDS).id; renderOnboarding(); } else refreshDraftCard(); });
      wrap.append(el('label', { class: 'field' }, el('span', { text: 'Log group' }), g, el('small', { text: 'Loaded from AWS after the connection test.' })));
    }

    const kinds = el('div', { class: 'kinds', role: 'radiogroup', 'aria-label': 'Log viewer' });
    const chosen = f.kind || 'backend';
    for (const k of KINDS) {
      kinds.append(el('button', { class: 'kind' + (k.id === chosen ? ' on' : ''), role: 'radio', 'aria-checked': String(k.id === chosen), onclick: () => { f.kind = k.id; f.kindPicked = true; renderOnboarding(); } },
        el('b', { text: k.label }), el('small', { text: k.description }), el('span', { class: 'radio', 'aria-hidden': 'true' })));
    }
    wrap.append(el('div', { class: 'field' }, el('span', { text: 'Log viewer' }), kinds));

    wrap.append(formFoot(editing));
    return wrap;
  }

  function formFoot(editing, off = false) {
    const foot = el('div', { class: 'form-foot' });
    foot.append(el('button', { class: 'btn ghost', text: 'Back', onclick: () => { if (ob.manage && profiles.data.profiles.length) leaveOnboarding(); else { ob.step = 1; renderOnboarding(); } } }));
    if (editing) foot.append(el('button', { class: 'btn ghost danger', text: 'Remove profile', onclick: () => removeProfile(editing) }));
    foot.append(el('span', { class: 'sp' }));
    if (editing) foot.append(el('button', { class: 'btn primary', text: 'Save', disabled: off, onclick: () => saveProfile('done') }));
    else {
      foot.append(el('button', { class: 'btn', text: 'Save and add another', disabled: off, onclick: () => saveProfile('another') }));
      foot.append(el('button', { class: 'btn primary', text: ob.manage ? 'Save and open' : 'Save and continue', disabled: off, onclick: () => saveProfile('continue') }));
    }
    return foot;
  }

  // The OCI half of the form: no key, only whether connect's helper is there, and which service.
  const COMMAND = 'connect-ui.bat --no-browser';
  const CACHE = '\\\\wsl.localhost\\Ubuntu\\home\\<you>\\.cache\\connect';

  function pickSource(id) {
    const f = ob.form;
    if (f.source === id) return;
    f.source = id;
    f.group = ''; f.kind = null; f.kindPicked = false; f.ok = false; f.msg = '';
    if (id === 'oci') { pickService(f.service); checkOci(); } else { f.groups = f.readable = null; }
    renderOnboarding();
  }

  function pickService(code) {
    const f = ob.form, svc = O.SERVICES.find(s => s.code === code) || O.SERVICES[0];
    f.service = svc.code; f.kind = svc.kind; f.group = ociGroup(svc);
  }

  /** Looks whether connect's helper answers; the form's login box shows what it found. */
  async function checkOci() {
    ob.oci = { ...ob.oci, busy: true };
    const got = { ok: false, type: '', msg: '' };
    if (!settings().ociFolder) got.type = 'folder';
    else try { await helper.check(); got.ok = true; } catch (e) { got.type = e.type || 'error'; got.msg = e.message; }
    ob.oci = got;
    if (ob.step === 2 && ob.form && ob.form.source === 'oci' && !$('#onboard').hidden) renderOnboarding();
  }

  async function pickOciFolder() {
    let folder;
    try { folder = await crew.pickFolder(); } catch (e) { toast(errText(e), true); return; }
    if (!folder) return;
    await profiles.setSettings({ ociFolder: folder.id });
    await checkOci();
  }

  function ociFields(wrap, f) {
    const s = ob.oci;
    const copyLine = text => el('div', { class: 'cmd' }, el('code', { text }), el('button', { class: 'icon-btn', type: 'button', 'aria-label': 'Copy', onclick: () => copy(text, 'Copied') }, icon(0xE8C8)));
    const check = el('button', { class: 'btn', type: 'button', text: s.busy ? 'Checking…' : 'Check', disabled: !!s.busy, onclick: () => { checkOci(); renderOnboarding(); } });
    const [tone, code, title, text, act, extra] = s.ok ? ['ok', 0xE73E, 'Ready', 'Uses the OCI login already on this PC, through Connect. No key is saved here.', check]
      : !s.type ? ['', 0xE895, 'Checking', 'Looking for Connect on this PC.', check]
        : s.type === 'folder' ? ['', 0xE8B7, 'Choose Connect’s folder', 'Asked once. Paste this in the picker, with your WSL user name:', el('button', { class: 'btn', type: 'button', text: 'Choose', onclick: pickOciFolder }), copyLine(CACHE)]
          : s.type === 'HelperBlocked' ? ['bad', 0xE783, 'Connect doesn’t allow this widget yet', 'Add this address to API_ORIGINS in connect-ui.py, then restart it.', check, copyLine(location.origin)]
            : s.type === 'HelperDown' ? ['bad', 0xE783, 'Connect isn’t running', 'Run this in your connect folder and keep it open.', check, copyLine(COMMAND)]
              : ['bad', 0xE783, 'Connect can’t be used', s.msg, check];
    const i = icon(code);
    if (tone) i.classList.add(tone);
    const box = el('div', { class: 'oci-login', role: 'status' }, el('div', { class: 'row1' }, i, el('div', {}, el('b', { text: title }), el('small', { text })), act), extra);
    if (s.type === 'HelperDown') box.append(el('div', {}, el('button', { class: 'link', type: 'button', text: 'Change folder', onclick: pickOciFolder })));
    wrap.append(el('div', { class: 'field' }, el('span', { text: 'OCI login' }), box));

    const list = el('div', { class: 'kinds two-up', role: 'radiogroup', 'aria-label': 'Service' });
    for (const svc of O.SERVICES) {
      const on = svc.code === f.service;
      list.append(el('button', { class: 'kind' + (on ? ' on' : ''), type: 'button', role: 'radio', 'aria-checked': String(on), onclick: () => { pickService(svc.code); renderOnboarding(); } },
        el('b', { text: svc.label }), el('small', { text: svc.description }), el('span', { class: 'radio', 'aria-hidden': 'true' })));
    }
    wrap.append(el('div', { class: 'field' }, el('span', { text: 'Service' }), list));
  }

  function refreshDraftCard() {
    const card = document.querySelector('.added .pcard.on');
    if (!card || ob.edit) return;
    const f = ob.form;
    card.querySelector('b').textContent = f.env || 'New profile';
    card.querySelector('small').textContent = `${kindOf(f.kind || 'backend').label} · ${f.group || 'editing…'}`;
  }

  async function formLogin(f) {
    if (f.keyRef === 'new' || !profiles.data.keys.length) {
      if (!/^(AKIA|ASIA)[A-Z0-9]{12,}$/.test(f.keyId)) throw Object.assign(new Error('That doesn’t look like an AWS access key (AKIA…).'), { type: 'Input' });
      if (!f.secret) throw Object.assign(new Error('Enter the secret too.'), { type: 'Input' });
      return { accessKeyId: f.keyId, secretAccessKey: f.secret };
    }
    if (f.secret) return { accessKeyId: profiles.key(f.keyRef).keyId, secretAccessKey: f.secret };
    return loginFor(f.keyRef);
  }

  async function testConnection() {
    const f = ob.form;
    ob.testing = true;
    f.msg = 'Checking the key…';
    f.ok = false;
    renderOnboarding();
    const say = t => { f.msg = t; const s = document.querySelector('.test-row [role=status]'); if (s) s.textContent = t; };
    try {
      const login = await formLogin(f);
      const opts = { region: f.region };
      f.who = await Aws.identity(login, opts);
      say(`Signed in as ${f.who.login}. Listing log groups…`);
      let groups;
      try { groups = await Aws.logGroups(login, opts); f.listDenied = false; }
      catch (e) { if (/AccessDenied|NotAuthorized/.test(e.type)) { f.listDenied = true; groups = []; } else throw e; }
      f.groups = groups;
      let candidates = groups;
      if (groups.length > 40 && f.env.trim()) {
        const words = f.env.toLowerCase().split(/\s+/).filter(Boolean);
        const named = groups.filter(g => words.some(w => g.toLowerCase().includes(w)));
        if (named.length) candidates = named;
      }
      candidates = candidates.slice(0, 40);
      const readable = [];
      for (let i = 0; i < candidates.length; i++) {
        say(`Signed in as ${f.who.login}. Checking access ${i + 1} of ${candidates.length}…`);
        if (await queue.run(() => Aws.canRead(login, candidates[i], opts))) readable.push(candidates[i]);
      }
      if (ob.edit && f.group && !readable.includes(f.group) && f.listDenied) readable.push(f.group);
      f.readable = readable;
      f.ok = !f.listDenied ? readable.length > 0 : true;
      f.msg = f.listDenied ? `✓ Signed in as ${f.who.login} · this key can’t list log groups: paste one below`
        : readable.length ? `✓ Connected · ${readable.length} log group${readable.length === 1 ? '' : 's'} found` : `Signed in as ${f.who.login}, but this key can’t read any log group in ${f.region}.`;
    } catch (e) {
      f.ok = false;
      f.msg = e.type === 'Input' || e.type === 'SecretLost' ? e.message : L.explain(e);
    }
    ob.testing = false;
    renderOnboarding();
  }

  async function saveProfile(next) {
    const f = ob.form;
    if (!f.env.trim()) { toast('Give the profile an environment name', true); document.getElementById('f-env')?.focus(); return; }
    if (f.source === 'oci') { await saveOci(f, next); return; }
    if (!f.group) { toast(f.listDenied ? 'Paste the log group name' : 'Test the connection and pick a log group first', true); return; }
    try {
      const login = await formLogin(f);
      if (!f.ok || f.listDenied || (ob.edit && f.secret)) {
        if (!(await queue.run(() => Aws.canRead(login, f.group, { region: f.region })))) { toast(L.explain({ type: 'AccessDeniedException' }, f.group), true); return; }
        if (!f.who) f.who = await Aws.identity(login, { region: f.region });
      }
      let keyRef = f.keyRef;
      if (keyRef === 'new' || !profiles.data.keys.length) keyRef = await profiles.saveKey({ keyId: login.accessKeyId, secret: login.secretAccessKey, login: f.who && f.who.login, account: f.who && f.who.account });
      else if (f.secret) keyRef = await profiles.saveKey({ keyId: login.accessKeyId, secret: f.secret });
      logins.delete(keyRef);
      const data = { env: f.env.trim(), key: keyRef, group: f.group, kind: f.kind || 'backend', region: f.region };
      await storeProfile(data, next, { env: f.env, keyRef, region: f.region });
    } catch (e) {
      toast(e.type === 'Input' || e.type === 'SecretLost' ? e.message : L.explain(e, f.group), true);
    }
  }

  /** Saves the form's profile and goes on: another one, its logs, or the last setup step. */
  async function storeProfile(data, next, keep) {
    let p;
    if (ob.edit) {
      p = await profiles.updateProfile(ob.edit, data);
      const v = views.get(p.id);
      if (v) { v.load = null; v.source.stop(); for (const r of v.rows.values()) r.remove(); views.delete(p.id); if (cur === v) cur = null; }
    } else p = await profiles.addProfile(data);
    toast(`Saved ${data.env} · ${kindOf(data.kind).label}`);
    if (next === 'another') { ob.edit = null; ob.form = blankForm(keep); if (ob.form.source === 'oci') pickService(ob.form.service); renderOnboarding(); return; }
    if (next === 'done' || ob.manage) { await profiles.setOnboarded(true); cur = null; openProfile(p.id); return; }
    ob.step = 3;
    renderOnboarding();
  }

  async function saveOci(f, next) {
    // Two profiles on one service would fight over its one tail.
    const twin = profiles.data.profiles.find(p => isOci(p) && p.service === f.service && p.id !== ob.edit);
    if (twin) { toast(`${twin.env} already shows these logs`, true); return; }
    const other = O.SERVICES.find(s => s.code !== f.service);
    await storeProfile({ env: f.env.trim(), source: 'oci', service: f.service, group: f.group, kind: f.kind }, next, { source: 'oci', service: other.code, env: f.env });
  }

  async function removeProfile(p) {
    const ok = await modal((box, done) => {
      box.append(el('h2', { text: `Remove ${p.env} · ${kindOf(p.kind).label}?` }),
        el('p', { class: 'muted', style: 'margin:0', text: isOci(p) ? 'Your OCI login on this PC stays as it is.' : 'Its key is removed too when no other profile uses it.' }),
        el('div', { class: 'row-end' }, el('button', { class: 'btn ghost', text: 'Cancel', onclick: () => done(false) }), el('button', { class: 'btn primary', text: 'Remove', onclick: () => done(true) })));
    });
    if (!ok) return;
    const v = views.get(p.id);
    if (v) { v.load = null; v.source.stop(); v.tbody.remove(); views.delete(p.id); if (cur === v) cur = null; }
    await profiles.removeProfile(p.id);
    toast(`Removed ${p.env}`);
    ob.edit = null;
    ob.form = blankForm();
    if (!profiles.data.profiles.length) { await profiles.setOnboarded(false); ob.manage = false; }
    renderOnboarding();
  }

  function defaultsForm() {
    const s = settings();
    const wrap = el('div', { class: 'form' });
    wrap.append(el('div', {}, el('h2', { class: 'title', text: 'Pick your default view' }), el('p', { class: 'lead', style: 'margin:0', text: 'What opens when you open Connect. You can change all of it from the top bar.' })));
    const prof = el('select', { class: 'input' });
    for (const p of profiles.data.profiles) prof.append(el('option', { value: p.id, text: `${p.env} · ${kindOf(p.kind).label} · ${p.group}` }));
    prof.value = s.profile || (profiles.data.profiles[0] && profiles.data.profiles[0].id);
    const range = el('select', { class: 'input' });
    for (const [id, label] of RANGES) range.append(el('option', { value: id, text: label }));
    range.value = s.range || '15m';
    let zone = s.tz || 'UTC', live = s.live !== false;
    const seg = el('button', { class: 'btn', type: 'button', 'aria-haspopup': 'menu', 'aria-label': 'Time zone' });
    const drawSeg = () => { seg.textContent = `${L.zoneLabel(now(), zone)} ${CARET}`; };
    seg.addEventListener('click', () => openZoneMenu(seg, zone, z => { zone = z; drawSeg(); }));
    drawSeg();
    const liveBox = el('input', { type: 'checkbox', id: 'f-live' });
    liveBox.checked = live;
    wrap.append(el('label', { class: 'field' }, el('span', { text: 'Default profile' }), prof),
      el('label', { class: 'field' }, el('span', { text: 'Time range' }), range),
      el('div', { class: 'field' }, el('span', { text: 'Time zone' }), el('div', {}, seg)),
      el('label', { class: 'facet', style: 'font-size:14px' }, liveBox, el('span', { text: 'Start with Live tail on' })));
    wrap.append(el('div', { class: 'form-foot' },
      el('button', { class: 'btn ghost', text: 'Back', onclick: () => { ob.step = 2; renderOnboarding(); } }),
      el('span', { class: 'sp' }),
      el('button', { class: 'btn primary', text: 'Open logs', disabled: !profiles.data.profiles.length, onclick: async () => {
        await profiles.setSettings({ profile: prof.value, range: range.value, tz: zone, live: liveBox.checked });
        await profiles.setOnboarded(true);
        for (const v of views.values()) { v.range = { preset: range.value }; v.live = liveBox.checked; }
        cur = null;
        openProfile(prof.value);
      } })));
    return wrap;
  }

  function leaveOnboarding() {
    const id = (cur && cur.profile.id) || settings().profile;
    cur = null;
    openProfile(id);
  }

  boot().catch(e => { toast(`Connect couldn't start: ${errText(e)}`, true); crew.ready && crew.ready(); });
})();
