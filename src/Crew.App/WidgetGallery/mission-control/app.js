(() => {
'use strict';

/* ================= helpers ================= */
const $ = (s, r = document) => r.querySelector(s);
const $$ = (s, r = document) => [...r.querySelectorAll(s)];
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const DAY = 86400000;
const CAT_RANK = { new: 0, indeterminate: 1, done: 2 };
const catRank = c => CAT_RANK[c] ?? 1;
const reduced = matchMedia('(prefers-reduced-motion: reduce)').matches;
const g = code => `<i class="g">&#x${code};</i>`;
const debounce = (fn, ms) => { let t; return (...a) => { clearTimeout(t); t = setTimeout(() => fn(...a), ms); }; };
const startOfDay = d => { const x = new Date(d); x.setHours(0, 0, 0, 0); return x; };

const S = {
  me: null, site: '',
  issues: [], meta: new Map(), statusCache: new Map(),
  view: 'status', projects: new Set(), search: '', quick: 'all', hideEmpty: false,
  triage: null, priorities: [], trans: new Map(), pending: new Set(),
  loading: false, loadedAt: 0, error: null, first: true,
  drag: null, reloadQueued: false, lanes: [],
  drawerKey: null, detail: null, drafts: {}, launchFrom: null, launchedKey: null,
};

function ago(t) {
  const m = Math.max(0, (Date.now() - t) / 60000);
  if (m < 60) return `${Math.max(1, Math.floor(m))}m`;
  const h = m / 60;
  if (h < 24) return `${Math.floor(h)}h`;
  return `${Math.floor(h / 24)}d`;
}
function fmtDate(t) { return new Date(t).toLocaleDateString(undefined, { month: 'short', day: 'numeric' }); }

/* ================= Jira ================= */
function jiraError(b, status) {
  if (!b) return `Jira answered ${status}`;
  if (typeof b === 'string') return b.slice(0, 220) || `Jira answered ${status}`;
  const m = [...(b.errorMessages || []), ...Object.entries(b.errors || {}).map(([k, v]) => `${k}: ${v}`)];
  return m.join(' · ') || b.message || `Jira answered ${status}`;
}
async function jira(method, path, body) {
  const r = await crew.jira(method, path, body);
  if (r.status >= 400) throw new Error(jiraError(r.body, r.status));
  return r.body;
}

function adfToText(n) {
  if (!n) return '';
  if (typeof n === 'string') return n;
  switch (n.type) {
    case 'text': return n.text || '';
    case 'hardBreak': return '\n';
    case 'mention': return n.attrs?.text || '@someone';
    case 'emoji': return n.attrs?.text || n.attrs?.shortName || '';
    case 'inlineCard': case 'blockCard': return n.attrs?.url || '';
    case 'mediaSingle': case 'mediaGroup': case 'media': return '[attachment]\n';
    case 'rule': return '———\n';
  }
  const inner = (n.content || []).map(adfToText).join('');
  switch (n.type) {
    case 'paragraph': case 'heading': case 'codeBlock': case 'blockquote': case 'panel': return inner.replace(/\n+$/, '') + '\n\n';
    case 'listItem': return '• ' + inner.replace(/\n+$/, '') + '\n';
    case 'bulletList': case 'orderedList': return inner + '\n';
    case 'tableRow': return inner + '\n';
    case 'tableCell': case 'tableHeader': return inner.trim() + '  ';
    default: return inner;
  }
}
const adfText = n => adfToText(n).replace(/\n{3,}/g, '\n\n').trim();
function textToAdf(text) {
  const paras = text.trim().split(/\n\s*\n/).map(p => {
    const lines = p.split('\n');
    const content = [];
    lines.forEach((l, i) => { if (i) content.push({ type: 'hardBreak' }); if (l) content.push({ type: 'text', text: l }); });
    return { type: 'paragraph', content };
  });
  return { type: 'doc', version: 1, content: paras };
}

/* ================= issue model ================= */
function norm(raw) {
  const f = raw.fields || {};
  const st = f.status || {};
  const cat = st.statusCategory?.key || 'new';
  const created = Date.parse(f.created) || Date.now();
  const scc = Date.parse(f.statuscategorychangedate) || 0;
  let since = 0;
  const ch = raw.changelog;
  if (ch && Array.isArray(ch.histories)) {
    for (const h of ch.histories) {
      if (h.items && h.items.some(i => i.field === 'status')) { const t = Date.parse(h.created); if (t > since) since = t; }
    }
    if (!since) since = (ch.total > ch.histories.length && scc) ? scc : created;
  } else since = scc || created;
  if (scc > since) since = scc;
  return {
    key: raw.key, id: raw.id, summary: f.summary || '',
    status: st.name || '?', statusId: st.id, cat,
    priority: f.priority ? { id: f.priority.id, name: f.priority.name } : null,
    type: { name: f.issuetype?.name || 'Task', subtask: !!f.issuetype?.subtask },
    project: { key: f.project?.key || raw.key.split('-')[0], name: f.project?.name || '' },
    due: f.duedate || null, updated: Date.parse(f.updated) || 0, created, since,
  };
}
const byKey = k => S.issues.find(i => i.key === k);
const daysIn = i => (Date.now() - i.since) / DAY;
const isStuck = i => i.cat === 'indeterminate' && daysIn(i) >= 3;
function dueDiff(i) {
  if (!i.due) return null;
  return Math.round((new Date(i.due + 'T00:00:00') - startOfDay(new Date())) / DAY);
}
const dueSoon = i => i.cat !== 'done' && i.due != null && dueDiff(i) <= 2;
const issueUrl = key => S.site ? `${S.site.replace(/\/$/, '')}/browse/${key}` : '';

function prioColor(n = '') {
  n = n.toLowerCase();
  if (/highest|blocker|critical|urgent|p0/.test(n)) return 'var(--critical)';
  if (/high|major|p1/.test(n)) return 'var(--warning)';
  if (/medium|normal|p2/.test(n)) return 'var(--accent)';
  if (/lowest|trivial|p4/.test(n)) return 'var(--t3)';
  if (/low|minor|p3/.test(n)) return 'var(--info)';
  return 'var(--border)';
}
function prioWeight(p) {
  if (!p) return 9;
  const ix = S.priorities.findIndex(x => x.id === p.id);
  if (ix >= 0) return ix;
  const n = p.name.toLowerCase();
  return /highest|blocker|critical/.test(n) ? 0 : /high|major/.test(n) ? 1 : /medium/.test(n) ? 2 : /lowest|trivial/.test(n) ? 4 : /low|minor/.test(n) ? 3 : 5;
}
function typeGlyph(t) {
  const n = t.name.toLowerCase();
  let c = 'E7C3', col = 'var(--info)';
  if (t.subtask || /sub/.test(n)) { c = 'E8FD'; col = 'var(--t2)'; }
  else if (/bug|defect|incident/.test(n)) { c = 'EBE8'; col = 'var(--critical)'; }
  else if (/epic/.test(n)) { c = 'E945'; col = 'var(--review)'; }
  else if (/story/.test(n)) { c = 'E8F1'; col = 'var(--success)'; }
  else if (/task/.test(n)) { c = 'E73A'; col = 'var(--info)'; }
  return `<i class="g ti" title="${esc(t.name)}" style="color:${col}">&#x${c};</i>`;
}
function laneColor(name, cat) {
  const n = (name || '').toLowerCase();
  if (/block|hold|imped/.test(n)) return 'var(--critical)';
  if (/review|qa|test|verif|approv/.test(n)) return 'var(--review)';
  if (cat === 'done') return 'var(--success)';
  if (cat === 'new') return 'var(--info)';
  return 'var(--accent)';
}

/* ================= loading ================= */
async function load() {
  if (S.drag || S.loading) { S.reloadQueued = true; return; }
  S.loading = true; setSync();
  try {
    const jql = 'assignee = currentUser() AND (statusCategory != Done OR statusCategoryChangedDate >= -3d) ORDER BY updated DESC';
    const fields = 'summary,status,priority,issuetype,project,duedate,updated,created,statuscategorychangedate';
    let token = null, expand = true;
    const all = [];
    for (let page = 0; page < 6; page++) {
      const p = `/rest/api/3/search/jql?jql=${encodeURIComponent(jql)}&fields=${fields}&maxResults=100`
        + (expand ? '&expand=changelog' : '') + (token ? `&nextPageToken=${encodeURIComponent(token)}` : '');
      const r = await crew.jira('GET', p);
      if (r.status === 400 && expand) { expand = false; all.length = 0; token = null; page = -1; continue; }
      if (r.status >= 400) throw new Error(jiraError(r.body, r.status));
      all.push(...(r.body?.issues || []));
      token = r.body?.nextPageToken;
      if (!token || r.body?.isLast) break;
    }
    S.issues = all.map(norm);
    S.trans.clear();
    await loadMeta();
    S.error = null;
    S.loadedAt = Date.now();
  } catch (e) {
    S.error = e.message || String(e);
    if (S.issues.length) toast(`Couldn't refresh from Jira: ${S.error}`, 'bad');
  } finally {
    S.loading = false;
  }
  render();
  if (S.drawerKey) { if (byKey(S.drawerKey)) loadDetail(S.drawerKey, true); }
  if (S.launchedKey) {
    const el = cardEl(S.launchedKey);
    if (el && S.launchFrom) { el.scrollIntoView({ block: 'nearest', inline: 'nearest' }); comet(S.launchFrom, el); }
    S.launchedKey = null; S.launchFrom = null;
  }
  if (S.reloadQueued) { S.reloadQueued = false; reloadSoon(1200); }
}
const reloadSoon = debounce(() => load(), 700);

function projectStatuses(k) {
  if (!S.statusCache.has(k)) {
    const p = jira('GET', `/rest/api/3/project/${encodeURIComponent(k)}/statuses`).catch(e => { S.statusCache.delete(k); throw e; });
    S.statusCache.set(k, p);
  }
  return S.statusCache.get(k);
}
async function loadMeta() {
  const types = new Map();
  for (const i of S.issues) {
    if (!types.has(i.project.key)) types.set(i.project.key, new Set());
    types.get(i.project.key).add(i.type.name);
  }
  const keys = [...types.keys()];
  const res = await Promise.all(keys.map(k => projectStatuses(k).catch(() => [])));
  const meta = new Map();
  let order = 0;
  const add = (name, cat, pk) => {
    const k = name.toLowerCase();
    let m = meta.get(k);
    if (!m) { m = { name, cat: cat || 'new', order: order++, projects: new Set() }; meta.set(k, m); }
    m.projects.add(pk);
  };
  keys.forEach((pk, ix) => {
    const want = types.get(pk);
    for (const t of (Array.isArray(res[ix]) ? res[ix] : [])) {
      if (!want.has(t.name)) continue;
      for (const s of t.statuses || []) add(s.name, s.statusCategory?.key, pk);
    }
  });
  for (const i of S.issues) add(i.status, i.cat, i.project.key);
  S.meta = meta;
}
function getTransitions(key) {
  if (!S.trans.has(key)) {
    const p = jira('GET', `/rest/api/3/issue/${encodeURIComponent(key)}/transitions`)
      .then(b => (b.transitions || []).filter(t => t.isAvailable !== false && t.to))
      .catch(e => { S.trans.delete(key); throw e; });
    S.trans.set(key, p);
  }
  return S.trans.get(key);
}
async function loadPriorities() {
  try {
    const b = await jira('GET', '/rest/api/3/priority');
    S.priorities = (Array.isArray(b) ? b : b.values || []).map(p => ({ id: p.id, name: p.name }));
  } catch {
    try { const b = await jira('GET', '/rest/api/3/priority/search?maxResults=50'); S.priorities = (b.values || []).map(p => ({ id: p.id, name: p.name })); } catch { /* none */ }
  }
}

/* ================= view model ================= */
function visible() {
  const q = S.search.trim().toLowerCase();
  return S.issues.filter(i =>
    (!S.projects.size || S.projects.has(i.project.key)) &&
    (!q || i.key.toLowerCase().includes(q) || i.summary.toLowerCase().includes(q) || i.status.toLowerCase().includes(q) || i.type.name.toLowerCase().includes(q)) &&
    (S.quick === 'all' || (S.quick === 'stuck' && isStuck(i)) || (S.quick === 'due' && dueSoon(i))));
}
function buildLanes(list) {
  if (S.view === 'phase') {
    return [
      { id: 'cat:new', title: 'Launch pad', sub: 'To do', cat: 'new' },
      { id: 'cat:indeterminate', title: 'In orbit', sub: 'In progress', cat: 'indeterminate' },
      { id: 'cat:done', title: 'Landed', sub: 'Done · last 3 days', cat: 'done' },
    ].map(l => ({ ...l, color: laneColor('', l.cat), issues: list.filter(i => i.cat === l.cat) }));
  }
  const active = S.projects.size ? S.projects : null;
  return [...S.meta.values()]
    .filter(m => !active || [...m.projects].some(p => active.has(p)))
    .sort((a, b) => catRank(a.cat) - catRank(b.cat) || a.order - b.order)
    .map(m => ({
      id: 'st:' + m.name.toLowerCase(), title: m.name, cat: m.cat,
      sub: m.cat === 'new' ? 'To do' : m.cat === 'done' ? 'Done · last 3 days' : 'In progress',
      color: laneColor(m.name, m.cat),
      issues: list.filter(i => i.status.toLowerCase() === m.name.toLowerCase()),
    }));
}
function laneTarget(lane, issue, transitions) {
  if (!lane || !transitions) return null;
  if (lane.id.startsWith('st:')) {
    const n = lane.id.slice(3);
    if (issue.status.toLowerCase() === n) return null;
    return transitions.find(t => t.to.name?.toLowerCase() === n) || null;
  }
  const cat = lane.id.slice(4);
  if (issue.cat === cat) return null;
  return transitions.find(t => t.to.statusCategory?.key === cat) || null;
}
const laneHas = (lane, issue) => lane.id.startsWith('st:') ? issue.status.toLowerCase() === lane.id.slice(3) : issue.cat === lane.id.slice(4);
function sortIssues(a, b) {
  const ra = S.triage?.rank?.[a.key] || 99, rb = S.triage?.rank?.[b.key] || 99;
  return ra - rb || prioWeight(a.priority) - prioWeight(b.priority) || (a.cat === 'indeterminate' ? a.since - b.since : 0) || b.updated - a.updated;
}

/* ================= rendering ================= */
const board = $('#board'), overlay = $('#overlay');
const cardEl = key => board.querySelector(`.card[data-key="${CSS.escape(key)}"]`);

function dueHtml(i) {
  const d = dueDiff(i);
  if (d == null || i.cat === 'done') return '';
  let cls = '', txt;
  if (d < 0) { cls = 'late'; txt = `Overdue ${-d}d`; }
  else if (d === 0) { cls = 'soon'; txt = 'Due today'; }
  else if (d === 1) { cls = 'soon'; txt = 'Tomorrow'; }
  else if (d <= 6) { cls = d <= 2 ? 'soon' : ''; txt = new Date(i.due + 'T00:00:00').toLocaleDateString(undefined, { weekday: 'short' }); }
  else txt = fmtDate(i.due + 'T00:00:00');
  return `<span class="pill due ${cls}" title="Due ${esc(i.due)}">${g('E787')}${txt}</span>`;
}
function cardHtml(i) {
  const days = daysIn(i);
  const stuck = isStuck(i);
  const rank = S.triage?.rank?.[i.key];
  let style = `--pc:${prioColor(i.priority?.name)};`;
  if (stuck) style += `--gp:${Math.round(Math.min(32, 9 + (days - 3) * 3))}%;`;
  if (i.cat === 'done') style += `opacity:${Math.max(.4, 1 - (days / 3) * .6).toFixed(2)};`;
  const cls = ['card', stuck && 'stuck', i.cat === 'done' && 'done', S.pending.has(i.key) && 'pending', S.drawerKey === i.key && 'selected'].filter(Boolean).join(' ');
  const ageTitle = stuck ? `Stuck in ${i.status} for ${Math.floor(days)} days` : `In ${i.status} for ${ago(i.since)}`;
  return `<article class="${cls}" data-key="${esc(i.key)}" tabindex="0" style="${style}" aria-label="${esc(i.key)} ${esc(i.summary)}, ${esc(i.status)}">
    <div class="c-top">${typeGlyph(i.type)}<span class="key">${esc(i.key)}</span>${rank ? `<span class="rank" title="AI triage pick #${rank}">#${rank}</span>` : ''}<span class="age${stuck ? ' hot' : ''}" title="${esc(ageTitle)}">${g('E823')}${ago(i.since)}</span></div>
    <div class="sum">${esc(i.summary)}</div>
    <div class="c-bot">${S.view === 'phase' ? `<span class="pill st">${esc(i.status)}</span>` : ''}<span class="pill" title="${esc(i.project.name)}">${esc(i.project.key)}</span>${dueHtml(i)}<span class="prio">${esc(i.priority?.name || '')}</span></div>
  </article>`;
}

function render() {
  renderHeader();
  overlay.innerHTML = '';
  if (S.error && !S.issues.length) {
    board.innerHTML = '';
    overlay.innerHTML = `<div class="state"><div class="planet bad"></div><h2>Lost contact with Jira</h2><p>${esc(S.error)}</p><button class="btn primary" data-act="retry">${g('E72C')} Try again</button></div>`;
    return;
  }
  if (!S.issues.length) {
    board.innerHTML = '';
    overlay.innerHTML = S.loadedAt
      ? `<div class="state"><div class="planet"></div><h2>All clear, commander</h2><p>Nothing in Jira is assigned to you right now.</p><button class="btn primary" data-act="launch">Launch a new issue</button></div>`
      : `<div class="state"><div class="radar"></div><h2>Establishing uplink</h2><p>Scanning Jira for your issues…</p></div>`;
    return;
  }
  const scroll = {};
  $$('.lane', board).forEach(l => { scroll[l.dataset.lane] = $('.lane-body', l).scrollTop; });
  const boardScroll = board.scrollLeft;
  const list = visible();
  S.lanes = buildLanes(list);
  board.innerHTML = S.lanes.map(l => `
    <section class="lane${l.issues.length ? '' : ' empty'}" data-lane="${esc(l.id)}" data-cat="${esc(l.cat)}" style="--lc:${l.color}">
      <div class="lane-head"><span class="lane-orbit"></span><div class="lane-title"><b title="${esc(l.title)}">${esc(l.title)}</b><small>${esc(l.sub)}</small></div><span class="lane-count">${l.issues.length}</span></div>
      <div class="lane-body">${l.issues.length ? l.issues.slice().sort(sortIssues).map(cardHtml).join('') : `<div class="lane-empty">${l.cat === 'done' ? 'Nothing landed lately' : 'Quiet orbit'}</div>`}</div>
    </section>`).join('');
  $$('.lane', board).forEach(l => { const s = scroll[l.dataset.lane]; if (s) $('.lane-body', l).scrollTop = s; });
  board.scrollLeft = boardScroll;
  if (!list.length) {
    overlay.innerHTML = `<div class="state"><h2>No issues match</h2><p>Try another search or filter.</p><button class="btn" data-act="clear">Clear filters</button></div>`;
  }
}

function renderHeader() {
  const scope = S.issues.filter(i => !S.projects.size || S.projects.has(i.project.key));
  const n = c => scope.filter(i => i.cat === c).length;
  const stuck = scope.filter(isStuck).length;
  const due = scope.filter(dueSoon).length;
  $('#stats').innerHTML = `
    <span class="stat" style="--c:var(--info)"><i class="dot"></i><b>${n('new')}</b> on the pad</span>
    <span class="stat" style="--c:var(--accent)"><i class="dot"></i><b>${n('indeterminate')}</b> in orbit</span>
    <span class="stat" style="--c:var(--success)"><i class="dot"></i><b>${n('done')}</b> landed</span>
    <button class="stat${S.quick === 'stuck' ? ' on' : ''}" data-quick="stuck" style="--c:var(--critical)" title="In progress for 3+ days without moving"><i class="dot"></i><b>${stuck}</b> stuck 3d+</button>
    <button class="stat${S.quick === 'due' ? ' on' : ''}" data-quick="due" style="--c:var(--warning)" title="Overdue or due within 2 days"><i class="dot"></i><b>${due}</b> due soon</button>`;
  const projects = [...new Map(S.issues.map(i => [i.project.key, i.project])).values()].sort((a, b) => a.key.localeCompare(b.key));
  $('#projects').innerHTML = projects.length > 1
    ? `<button class="chip${S.projects.size ? '' : ' on'}" data-proj="">All projects</button>` + projects.map(p => `<button class="chip${S.projects.has(p.key) ? ' on' : ''}" data-proj="${esc(p.key)}" title="${esc(p.name)}">${esc(p.key)}</button>`).join('')
    : '';
  $$('#view button').forEach(b => b.classList.toggle('on', b.dataset.view === S.view));
  $('#hideEmpty').classList.toggle('on', S.hideEmpty);
  $('#hideEmpty').setAttribute('aria-pressed', String(S.hideEmpty));
  document.body.classList.toggle('hide-empty', S.hideEmpty);
  setSync();
}
function setSync() {
  const el = $('#sync');
  el.classList.toggle('busy', S.loading);
  $('#refreshBtn').classList.toggle('busy', S.loading);
  if (S.loading) { el.textContent = S.loadedAt ? 'Syncing with Jira…' : 'Establishing uplink…'; return; }
  if (!S.loadedAt) { el.textContent = S.error ? 'Offline' : ''; return; }
  const n = S.issues.filter(i => i.cat !== 'done').length;
  el.textContent = `${n} open · synced ${Date.now() - S.loadedAt < 60000 ? 'just now' : ago(S.loadedAt) + ' ago'}`;
}
setInterval(() => { if (!S.drag && document.visibilityState === "visible") setSync(); }, 30000);

/* ================= header interactions ================= */
$('#q').addEventListener('input', debounce(e => { S.search = e.target.value; render(); }, 120));
$('#view').addEventListener('click', e => {
  const b = e.target.closest('button'); if (!b) return;
  S.view = b.dataset.view; savePrefs(); render();
});
$('#hideEmpty').addEventListener('click', () => { S.hideEmpty = !S.hideEmpty; savePrefs(); renderHeader(); });
$('#stats').addEventListener('click', e => {
  const b = e.target.closest('[data-quick]'); if (!b) return;
  S.quick = S.quick === b.dataset.quick ? 'all' : b.dataset.quick; render();
});
$('#projects').addEventListener('click', e => {
  const b = e.target.closest('[data-proj]'); if (!b) return;
  const k = b.dataset.proj;
  if (!k) S.projects.clear();
  else if (S.projects.has(k)) S.projects.delete(k); else S.projects.add(k);
  savePrefs(); render();
});
$('#refreshBtn').addEventListener('click', () => { S.statusCache.clear(); load(); });
$('#launchBtn').addEventListener('click', openLaunch);
$('#triageBtn').addEventListener('click', triage);
overlay.addEventListener('click', e => {
  const a = e.target.closest('[data-act]')?.dataset.act;
  if (a === 'retry') load();
  if (a === 'launch') openLaunch();
  if (a === 'clear') { S.search = ''; $('#q').value = ''; S.quick = 'all'; S.projects.clear(); render(); }
});

/* ================= drag & drop ================= */
let hoverTimer = null;
board.addEventListener('pointerover', e => {
  const c = e.target.closest('.card'); if (!c || S.drag) return;
  clearTimeout(hoverTimer);
  hoverTimer = setTimeout(() => getTransitions(c.dataset.key).catch(() => {}), 180);
});
board.addEventListener('keydown', e => {
  const c = e.target.closest('.card'); if (!c) return;
  if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); openDrawer(c.dataset.key); }
});
board.addEventListener('dblclick', e => { const c = e.target.closest('.card'); if (c) crew.openIssue(c.dataset.key); });
board.addEventListener('pointerdown', e => {
  const card = e.target.closest('.card');
  if (!card || e.button !== 0 || S.drag) return;
  const issue = byKey(card.dataset.key); if (!issue) return;
  e.preventDefault();
  card.focus({ preventScroll: true });
  const start = { x: e.clientX, y: e.clientY };
  let d = null;
  const move = ev => {
    if (!d) {
      if (Math.hypot(ev.clientX - start.x, ev.clientY - start.y) < 6) return;
      d = beginDrag(card, issue, start);
    }
    dragMove(d, ev);
  };
  const up = ev => {
    window.removeEventListener('pointermove', move);
    window.removeEventListener('pointerup', up);
    window.removeEventListener('pointercancel', up);
    if (d) endDrag(d, ev.type === 'pointercancel');
    else if (ev.type === 'pointerup') openDrawer(issue.key);
  };
  window.addEventListener('pointermove', move);
  window.addEventListener('pointerup', up);
  window.addEventListener('pointercancel', up);
});

function beginDrag(card, issue, start) {
  const r = card.getBoundingClientRect();
  const ghost = card.cloneNode(true);
  ghost.classList.add('ghost');
  ghost.classList.remove('selected', 'stuck');
  Object.assign(ghost.style, { width: r.width + 'px', left: r.left + 'px', top: r.top + 'px', opacity: 1 });
  document.body.appendChild(ghost);
  card.classList.add('placeholder');
  document.body.classList.add('dragging');
  const d = { card, issue, ghost, off: { x: start.x - r.left, y: start.y - r.top }, origin: r, transitions: null, over: null, lastX: start.x, tilt: 0, auto: 0, raf: 0 };
  S.drag = d;
  $$('.lane', board).forEach(l => l.classList.add('probing'));
  getTransitions(issue.key).then(list => {
    if (S.drag !== d) return;
    d.transitions = list; markLanes(d);
  }).catch(err => {
    if (S.drag !== d) return;
    d.transitions = []; markLanes(d);
    toast(`Couldn't ask Jira which moves are allowed: ${err.message}`, 'bad');
  });
  const loop = () => {
    if (S.drag !== d) return;
    if (d.auto) board.scrollLeft += d.auto;
    d.raf = requestAnimationFrame(loop);
  };
  d.raf = requestAnimationFrame(loop);
  return d;
}
function markLanes(d) {
  $$('.lane', board).forEach(el => {
    const lane = S.lanes.find(l => l.id === el.dataset.lane);
    const t = laneTarget(lane, d.issue, d.transitions);
    const home = lane && laneHas(lane, d.issue);
    el.classList.remove('probing');
    el.classList.toggle('allowed', !!t);
    el.classList.toggle('blocked', !t && !home);
    el._t = t;
  });
}
function dragMove(d, ev) {
  const vx = ev.clientX - d.lastX; d.lastX = ev.clientX;
  d.tilt = Math.max(-8, Math.min(8, d.tilt * .8 + vx * .5));
  d.ghost.style.left = (ev.clientX - d.off.x) + 'px';
  d.ghost.style.top = (ev.clientY - d.off.y) + 'px';
  d.ghost.style.transform = `rotate(${d.tilt.toFixed(1)}deg) scale(1.03)`;
  const br = board.getBoundingClientRect();
  const edge = 70;
  d.auto = ev.clientX < br.left + edge ? -Math.ceil((br.left + edge - ev.clientX) / 5) : ev.clientX > br.right - edge ? Math.ceil((ev.clientX - (br.right - edge)) / 5) : 0;
  const el = document.elementFromPoint(ev.clientX, ev.clientY);
  const lane = el && el.closest ? el.closest('.lane') : null;
  if (lane !== d.over) {
    d.over?.classList.remove('over');
    lane?.classList.add('over');
    d.over = lane;
  }
  // scroll the lane body under the pointer when near its top/bottom
  if (lane) {
    const body = $('.lane-body', lane), rb = body.getBoundingClientRect();
    if (ev.clientY > rb.bottom - 40) body.scrollTop += 8; else if (ev.clientY < rb.top + 30) body.scrollTop -= 8;
  }
}
function endDrag(d, cancelled) {
  cancelAnimationFrame(d.raf);
  S.drag = null;
  document.body.classList.remove('dragging');
  const laneEl = d.over;
  const t = !cancelled && laneEl ? laneEl._t : null;
  const lane = laneEl && S.lanes.find(l => l.id === laneEl.dataset.lane);
  $$('.lane', board).forEach(el => { el.classList.remove('allowed', 'blocked', 'probing', 'over'); el._t = null; });
  if (t) {
    moveIssue(d.issue, t, d.ghost);
  } else {
    if (!cancelled && lane && !laneHas(lane, d.issue)) {
      if (!d.transitions) toast('Still checking with Jira which moves are allowed. Try again in a second.');
      else toast(`Your Jira workflow doesn't allow ${d.issue.key} to go from ${d.issue.status} to ${lane.title}.`, 'bad');
    }
    const gr = d.ghost.getBoundingClientRect();
    const o = d.card.isConnected ? d.card.getBoundingClientRect() : d.origin;
    const a = d.ghost.animate([
      { transform: d.ghost.style.transform },
      { transform: `translate(${o.left - gr.left}px, ${o.top - gr.top}px) rotate(0deg) scale(1)` },
    ], { duration: reduced ? 1 : 320, easing: 'cubic-bezier(.3,.7,.2,1)' });
    a.onfinish = () => { d.ghost.remove(); d.card.classList.remove('placeholder'); };
  }
  if (S.reloadQueued) { S.reloadQueued = false; reloadSoon(); }
}

async function moveIssue(issue, t, ghost) {
  const prev = { status: issue.status, statusId: issue.statusId, cat: issue.cat, since: issue.since };
  const from = ghost ? ghost.getBoundingClientRect() : cardEl(issue.key)?.getBoundingClientRect();
  if (ghost) {
    ghost.animate([{ opacity: 1, transform: ghost.style.transform }, { opacity: 0, transform: 'scale(.4)' }], { duration: 220, easing: 'ease-in' }).onfinish = () => ghost.remove();
  }
  Object.assign(issue, { status: t.to.name, statusId: t.to.id, cat: t.to.statusCategory?.key || issue.cat, since: Date.now() });
  S.trans.delete(issue.key);
  S.pending.add(issue.key);
  render();
  const el = cardEl(issue.key);
  if (el) {
    el.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    if (from) comet(from, el); else el.classList.add('settle');
  } else toast(`${issue.key} moved to ${t.to.name}, which your filters hide.`);
  try {
    await jira('POST', `/rest/api/3/issue/${encodeURIComponent(issue.key)}/transitions`, { transition: { id: t.id } });
    S.pending.delete(issue.key);
    const e2 = cardEl(issue.key);
    if (e2) { e2.classList.remove('pending'); setTimeout(() => e2.classList.add('landed'), 50); }
    toast(`${issue.key} → ${t.to.name}`, 'good');
    if (S.drawerKey === issue.key) loadDetail(issue.key, true);
    renderHeader();
  } catch (err) {
    S.pending.delete(issue.key);
    Object.assign(issue, prev);
    render();
    const needsScreen = t.hasScreen || /required|field/i.test(err.message);
    toast(`${issue.key} couldn't move to ${t.to.name}: ${err.message}`, 'bad',
      needsScreen ? { label: 'Open in Crew', fn: () => crew.openIssue(issue.key) } : null);
  }
}

/* ================= effects ================= */
function comet(from, el) {
  const to = el.getBoundingClientRect();
  const a = { x: from.left + from.width / 2, y: from.top + from.height / 2 };
  const b = { x: to.left + to.width / 2, y: to.top + to.height / 2 };
  const dx = b.x - a.x, dy = b.y - a.y, dist = Math.hypot(dx, dy);
  if (reduced || dist < 30) { el.classList.add('settle'); setTimeout(() => el.classList.remove('settle'), 900); return; }
  const ang = Math.atan2(dy, dx) * 180 / Math.PI;
  el.classList.add('incoming');
  const c = document.createElement('div');
  c.className = 'comet';
  c.style.left = a.x + 'px'; c.style.top = a.y + 'px';
  c.innerHTML = '<i class="tail"></i><i class="head"></i>';
  document.body.appendChild(c);
  const dur = Math.min(950, 420 + dist * .45);
  // slight arc: pass through a point offset perpendicular to the path
  const px = -dy / dist * Math.min(60, dist * .15), py = dx / dist * Math.min(60, dist * .15);
  c.animate([
    { transform: `translate(0,0) rotate(${ang}deg)` },
    { transform: `translate(${dx / 2 + px}px, ${dy / 2 + py}px) rotate(${ang}deg)`, offset: .5 },
    { transform: `translate(${dx}px, ${dy}px) rotate(${ang}deg)` },
  ], { duration: dur, easing: 'cubic-bezier(.45,.05,.25,1)' }).onfinish = () => {
    c.remove();
    el.classList.remove('incoming');
    el.classList.add('settle');
    burst(b.x, b.y);
    setTimeout(() => el.classList.remove('settle'), 900);
  };
  $('.tail', c).animate([
    { width: '0px', opacity: .3 },
    { width: Math.min(260, dist * .55) + 'px', opacity: 1, offset: .55 },
    { width: '12px', opacity: 0 },
  ], { duration: dur, easing: 'ease-out', fill: 'forwards' });
}
function burst(x, y) {
  if (reduced) return;
  for (let i = 0; i < 12; i++) {
    const s = document.createElement('i');
    s.className = 'spark';
    s.style.left = x + 'px'; s.style.top = y + 'px';
    document.body.appendChild(s);
    const ang = (i / 12) * Math.PI * 2 + Math.random() * .4;
    const r = 30 + Math.random() * 40;
    s.animate([{ transform: 'translate(0,0) scale(1)', opacity: 1 }, { transform: `translate(${Math.cos(ang) * r}px, ${Math.sin(ang) * r}px) scale(.2)`, opacity: 0 }],
      { duration: 600 + Math.random() * 300, easing: 'cubic-bezier(.2,.7,.3,1)' }).onfinish = () => s.remove();
  }
}

/* ================= toasts ================= */
function toast(msg, kind = '', action = null) {
  const t = document.createElement('div');
  t.className = 'toast ' + kind;
  t.innerHTML = `<span>${esc(msg)}</span>`;
  if (action) {
    const b = document.createElement('button');
    b.textContent = action.label;
    b.onclick = () => { action.fn(); t.remove(); };
    t.appendChild(b);
  }
  const box = $('#toasts');
  box.appendChild(t);
  while (box.children.length > 4) box.firstChild.remove();
  setTimeout(() => { t.classList.add('out'); setTimeout(() => t.remove(), 350); }, action ? 8000 : kind === 'bad' ? 6500 : 3800);
}

/* ================= drawer ================= */
const drawer = $('#drawer');
function openDrawer(key) {
  S.drawerKey = key;
  S.detail = null;
  document.body.classList.add('drawer-open');
  drawer.setAttribute('aria-hidden', 'false');
  $$('.card.selected', board).forEach(c => c.classList.remove('selected'));
  cardEl(key)?.classList.add('selected');
  renderDrawer();
  loadDetail(key);
}
function closeDrawer() {
  S.drawerKey = null; S.detail = null;
  document.body.classList.remove('drawer-open');
  drawer.setAttribute('aria-hidden', 'true');
  $$('.card.selected', board).forEach(c => c.classList.remove('selected'));
}
$('#scrim').addEventListener('click', closeDrawer);

async function loadDetail(key, quiet) {
  try {
    const [b, trans] = await Promise.all([
      jira('GET', `/rest/api/3/issue/${encodeURIComponent(key)}?fields=summary,status,priority,assignee,reporter,duedate,description,issuetype,project,labels,created,updated,comment`),
      getTransitions(key).catch(() => []),
      S.priorities.length ? null : loadPriorities(),
    ]);
    if (S.drawerKey !== key) return;
    S.detail = { key, f: b.fields || {}, trans };
    const i = byKey(key);
    if (i) {
      i.summary = b.fields.summary ?? i.summary;
      i.priority = b.fields.priority ? { id: b.fields.priority.id, name: b.fields.priority.name } : i.priority;
      i.due = b.fields.duedate || null;
    }
    renderDrawer();
  } catch (e) {
    if (S.drawerKey !== key) return;
    if (!quiet || !S.detail) { S.detail = { key, error: e.message }; renderDrawer(); }
  }
}

function avatar(u, size = 26) {
  if (!u) return `<span class="ava" style="width:${size}px;height:${size}px;background:var(--glass2);color:var(--t3)">${g('E77B')}</span>`;
  const ini = (u.displayName || '?').split(/\s+/).map(w => w[0]).slice(0, 2).join('').toUpperCase();
  const src = u.avatarUrls?.['48x48'];
  return `<span class="ava" style="width:${size}px;height:${size}px">${src ? `<img src="${esc(src)}" alt="" onerror="this.remove()">` : ''}${src ? '' : esc(ini)}</span>`;
}

function renderDrawer() {
  const key = S.drawerKey; if (!key) return;
  const i = byKey(key);
  const d = S.detail && S.detail.key === key ? S.detail : null;
  const f = d?.f || {};
  const type = f.issuetype ? { name: f.issuetype.name, subtask: f.issuetype.subtask } : i?.type || { name: 'Issue' };
  const summary = f.summary ?? i?.summary ?? '';
  const status = f.status?.name || i?.status || '';
  const cat = f.status?.statusCategory?.key || i?.cat || 'new';
  const focusId = document.activeElement && drawer.contains(document.activeElement) ? document.activeElement.dataset.f : null;
  const dueVal = f.duedate !== undefined ? (f.duedate || '') : (i?.due || '');
  const prioId = f.priority?.id || i?.priority?.id || '';
  const prios = S.priorities.length ? S.priorities : (i?.priority ? [i.priority] : []);
  const comments = (f.comment?.comments || []).slice(-6);
  const since = i ? `${isStuck(i) ? 'stuck ' : ''}for ${ago(i.since)}` : '';

  drawer.innerHTML = `
    <div class="d-head">${typeGlyph(type)}<span class="key">${esc(key)}</span><span class="muted">${esc(f.project?.name || i?.project.name || '')}</span><span class="sp"></span>
      <button class="btn icon" data-act="close" title="Close (Esc)">${g('E711')}</button></div>
    <div class="d-scroll">
      <textarea class="d-sum" data-f="summary" rows="1" spellcheck="true" title="Click to rename">${esc(summary)}</textarea>
      <div class="d-sec"><h4>Trajectory <small>${esc(since)}</small></h4>
        <div class="traj"><span class="now" style="--lc:${laneColor(status, cat)}">${esc(status)}</span>
        ${d ? (d.trans?.length ? `<span class="arrow">${g('E72A')}</span>` + d.trans.filter(t => t.to.name !== status).map(t => `<button class="go" style="--lc:${laneColor(t.to.name, t.to.statusCategory?.key)}" data-trans="${esc(t.id)}" title="${esc(t.name)}">${esc(t.to.name)}</button>`).join('') : '<span class="muted">No moves available from here</span>') : '<span class="muted">Checking allowed moves…</span>'}
        </div></div>
      ${d?.error ? `<div class="d-sec"><p class="muted">Couldn't load details: ${esc(d.error)}</p></div>` : ''}
      <div class="d-sec"><h4>Flight data</h4>
        <div class="fields">
          <label class="field">Priority<select data-f="priority" ${d ? '' : 'disabled'}>${prios.map(p => `<option value="${esc(p.id)}" ${p.id === prioId ? 'selected' : ''}>${esc(p.name)}</option>`).join('')}${prioId ? '' : '<option value="" selected>None</option>'}</select></label>
          <label class="field">Due date<div class="due-row"><input type="date" data-f="due" value="${esc(dueVal)}" ${d ? '' : 'disabled'}>${dueVal ? `<button class="btn icon small" data-act="clearDue" title="Clear due date">${g('E711')}</button>` : ''}</div></label>
          <div class="field wide">Assignee
            <div class="who">${avatar(f.assignee)}<span>${esc(f.assignee?.displayName || (d ? 'Unassigned' : '…'))}</span><span class="sp"></span>
              ${d && f.assignee?.accountId !== S.me?.accountId ? `<button class="btn small" data-act="takeMe">Assign to me</button>` : ''}</div>
            <div class="people"><input class="inp" data-f="people" placeholder="Hand off to… (type a name)" ${d ? '' : 'disabled'}><div class="res"></div></div>
          </div>
        </div>
      </div>
      <div class="d-sec"><h4>Mission brief</h4>${d ? (f.description ? `<div class="desc">${esc(adfText(f.description))}</div>` : '<p class="muted">No description.</p>') : '<div class="skel"></div><div class="skel" style="width:70%"></div>'}</div>
      <div class="d-sec"><h4>Comms <small>${f.comment ? `${f.comment.total} comment${f.comment.total === 1 ? '' : 's'}` : ''}</small></h4>
        <div class="comments">${d ? (comments.length ? comments.map(c => `<div class="cm">${avatar(c.author, 26)}<div class="body"><div class="meta"><b>${esc(c.author?.displayName || 'Someone')}</b><span>${esc(ago(Date.parse(c.created)))} ago</span></div><div class="txt">${esc(adfText(c.body))}</div></div></div>`).join('') : '<p class="muted">No comments yet.</p>') : '<div class="skel"></div>'}</div>
        <div class="composer"><textarea data-f="comment" placeholder="Write a comment… (@name to mention, Ctrl+Enter to send)">${esc(S.drafts[key] || '')}</textarea>
          <div class="r"><span class="muted">${f.comment?.total > 6 ? `Showing the latest 6 · ` : ''}Posted as you</span><button class="btn primary small" data-act="send">${g('E724')} Send</button></div></div>
      </div>
    </div>
    <div class="d-foot">
      <button class="btn" data-act="crew">${g('E8A7')} Open in Crew</button>
      <button class="btn" data-act="focus">${g('E80F')} Show on Home</button>
      <button class="btn icon" data-act="jira" title="Open in Jira in your browser">${g('E774')}</button>
    </div>`;
  autosize($('.d-sum', drawer));
  if (focusId) $(`[data-f="${focusId}"]`, drawer)?.focus();
}
function autosize(t) { if (!t) return; t.style.height = 'auto'; t.style.height = t.scrollHeight + 2 + 'px'; }

drawer.addEventListener('click', async e => {
  const key = S.drawerKey; if (!key) return;
  const tr = e.target.closest('[data-trans]');
  if (tr) {
    const t = S.detail?.trans?.find(x => x.id === tr.dataset.trans);
    const i = byKey(key);
    if (t && i) { tr.disabled = true; await moveIssue(i, t, null); }
    else if (t) { try { await jira('POST', `/rest/api/3/issue/${encodeURIComponent(key)}/transitions`, { transition: { id: t.id } }); toast(`${key} → ${t.to.name}`, 'good'); S.trans.delete(key); loadDetail(key); } catch (err) { toast(err.message, 'bad'); } }
    return;
  }
  const person = e.target.closest('[data-person]');
  if (person) { assign(key, person.dataset.person, person.dataset.name); return; }
  const act = e.target.closest('[data-act]')?.dataset.act;
  if (act === 'close') closeDrawer();
  else if (act === 'crew') crew.openIssue(key);
  else if (act === 'focus') crew.focusIssue(key);
  else if (act === 'jira') { const u = issueUrl(key); if (u) window.open(u, '_blank'); }
  else if (act === 'takeMe') assign(key, S.me.accountId, S.me.name);
  else if (act === 'clearDue') setField(key, { duedate: null }, 'Due date cleared');
  else if (act === 'send') sendComment(key);
});
drawer.addEventListener('change', e => {
  const key = S.drawerKey; const f = e.target.dataset.f;
  if (f === 'priority' && e.target.value) setField(key, { priority: { id: e.target.value } }, `Priority set to ${e.target.selectedOptions[0].text}`);
  if (f === 'due') setField(key, { duedate: e.target.value || null }, e.target.value ? `Due ${fmtDate(e.target.value + 'T00:00:00')}` : 'Due date cleared');
});
const searchPeople = debounce(async (key, q, box) => {
  if (!q.trim()) { box.innerHTML = ''; return; }
  try {
    const users = await jira('GET', `/rest/api/3/user/assignable/search?issueKey=${encodeURIComponent(key)}&query=${encodeURIComponent(q)}&maxResults=8`);
    if (S.drawerKey !== key) return;
    box.innerHTML = users.length ? users.map(u => `<button data-person="${esc(u.accountId)}" data-name="${esc(u.displayName)}">${avatar(u, 22)}${esc(u.displayName)}</button>`).join('') : '<span class="muted" style="padding:4px 8px">Nobody found who can take this issue</span>';
  } catch (err) { box.innerHTML = `<span class="muted" style="padding:4px 8px">${esc(err.message)}</span>`; }
}, 250);
drawer.addEventListener('input', e => {
  const f = e.target.dataset.f;
  if (f === 'summary') autosize(e.target);
  if (f === 'comment') S.drafts[S.drawerKey] = e.target.value;
  if (f === 'people') searchPeople(S.drawerKey, e.target.value, e.target.nextElementSibling);
});
drawer.addEventListener('keydown', e => {
  const f = e.target.dataset.f;
  if (f === 'summary' && e.key === 'Enter') { e.preventDefault(); e.target.blur(); }
  if (f === 'comment' && e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); sendComment(S.drawerKey); }
});
drawer.addEventListener('focusout', e => {
  if (e.target.dataset.f !== 'summary') return;
  const key = S.drawerKey, v = e.target.value.replace(/\s+/g, ' ').trim();
  const old = S.detail?.f?.summary ?? byKey(key)?.summary;
  if (v && v !== old) setField(key, { summary: v }, 'Renamed');
  else if (!v) e.target.value = old || '';
});

async function setField(key, fields, okMsg) {
  try {
    await jira('PUT', `/rest/api/3/issue/${encodeURIComponent(key)}`, { fields });
    const i = byKey(key);
    if (i) {
      if ('summary' in fields) i.summary = fields.summary;
      if ('duedate' in fields) i.due = fields.duedate;
      if ('priority' in fields) { const p = S.priorities.find(x => x.id === fields.priority.id); if (p) i.priority = { ...p }; }
      i.updated = Date.now();
    }
    if (S.detail?.key === key) {
      if ('summary' in fields) S.detail.f.summary = fields.summary;
      if ('duedate' in fields) S.detail.f.duedate = fields.duedate;
      if ('priority' in fields) S.detail.f.priority = S.priorities.find(x => x.id === fields.priority.id) || S.detail.f.priority;
    }
    toast(`${key}: ${okMsg}`, 'good');
    render(); renderDrawer();
  } catch (err) {
    toast(`${key}: ${err.message}`, 'bad');
    loadDetail(key, true);
  }
}
async function assign(key, accountId, name) {
  try {
    await jira('PUT', `/rest/api/3/issue/${encodeURIComponent(key)}/assignee`, { accountId });
    if (accountId === S.me?.accountId) {
      toast(`${key} is yours`, 'good');
      loadDetail(key, true); reloadSoon();
    } else {
      toast(`${key} handed off to ${name}`, 'good');
      const el = cardEl(key);
      const finish = () => { S.issues = S.issues.filter(i => i.key !== key); closeDrawer(); render(); };
      if (el && !reduced) { el.classList.add('leaving'); setTimeout(finish, 650); } else finish();
    }
  } catch (err) { toast(`${key}: ${err.message}`, 'bad'); }
}
async function sendComment(key) {
  const ta = $('[data-f="comment"]', drawer);
  const text = (ta?.value || '').trim();
  if (!text) return;
  const btn = $('[data-act="send"]', drawer);
  btn.disabled = true;
  try {
    await crew.comment(key, text);
    S.drafts[key] = '';
    toast(`Comment sent on ${key}`, 'good');
    await loadDetail(key, true);
    const list = $('.comments', drawer); list?.lastElementChild?.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  } catch (err) {
    toast(`Couldn't send the comment: ${err.message || err}`, 'bad');
    btn.disabled = false;
  }
}

/* ================= launch (create issue) ================= */
const modal = $('#launch'), form = $('#launchForm');
let projectsList = null;
const typeCache = new Map();
async function openLaunch() {
  modal.hidden = false;
  form.reset();
  $('.m-err', form).hidden = true;
  const ps = form.project;
  ps.innerHTML = '<option>Loading…</option>';
  form.summary.focus();
  try {
    if (!projectsList) projectsList = await crew.jiraProjects();
    if (!projectsList.length) {
      const ks = [...new Set(S.issues.map(i => i.project.key))];
      projectsList = ks.map(k => ({ key: k, name: S.issues.find(i => i.project.key === k).project.name || k }));
    }
    const prefs = (await crew.storage.get('prefs').catch(() => null)) || {};
    const def = [...S.projects][0] || prefs.lastProject || projectsList[0]?.key;
    ps.innerHTML = projectsList.map(p => `<option value="${esc(p.key)}" ${p.key === def ? 'selected' : ''}>${esc(p.name && p.name !== p.key ? `${p.name} (${p.key})` : p.key)}</option>`).join('');
    if (!S.priorities.length) await loadPriorities();
    form.priority.innerHTML = '<option value="">Default</option>' + S.priorities.map(p => `<option value="${esc(p.id)}">${esc(p.name)}</option>`).join('');
    const med = S.priorities.find(p => /medium/i.test(p.name));
    if (med) form.priority.value = med.id;
    await loadTypes();
  } catch (err) { showFormError(err.message || String(err)); }
}
async function loadTypes() {
  const k = form.project.value; if (!k) return;
  const ts = form.type;
  ts.innerHTML = '<option>Loading…</option>';
  try {
    if (!typeCache.has(k)) {
      const b = await jira('GET', `/rest/api/3/issue/createmeta/${encodeURIComponent(k)}/issuetypes?maxResults=50`);
      typeCache.set(k, (b.issueTypes || b.values || []).filter(t => !t.subtask));
    }
    const types = typeCache.get(k);
    const def = types.find(t => /^task$/i.test(t.name)) || types.find(t => /story/i.test(t.name)) || types[0];
    ts.innerHTML = types.map(t => `<option value="${esc(t.id)}" ${t === def ? 'selected' : ''}>${esc(t.name)}</option>`).join('');
  } catch (err) { ts.innerHTML = ''; showFormError(`Couldn't load issue types for ${k}: ${err.message}`); }
}
form.project.addEventListener('change', loadTypes);
modal.addEventListener('click', e => { if (e.target === modal || e.target.closest('[data-close]')) modal.hidden = true; });
function showFormError(m) { const p = $('.m-err', form); p.textContent = m; p.hidden = false; }

form.addEventListener('submit', async e => {
  e.preventDefault();
  $('.m-err', form).hidden = true;
  const go = $('#launchGo');
  const project = form.project.value, typeId = form.type.value, summary = form.summary.value.trim();
  if (!project || !typeId || !summary) return showFormError('Pick a project and a type, and write a summary.');
  const fields = { project: { key: project }, issuetype: { id: typeId }, summary };
  if (S.me?.accountId) fields.assignee = { accountId: S.me.accountId };
  const desc = form.description.value.trim();
  if (desc) fields.description = textToAdf(desc);
  if (form.priority.value) fields.priority = { id: form.priority.value };
  if (form.due.value) fields.duedate = form.due.value;
  go.disabled = true;
  try {
    let r = await crew.jira('POST', '/rest/api/3/issue', { fields });
    const later = {};
    if (r.status === 400 && r.body?.errors) {
      const drop = Object.keys(r.body.errors).filter(k => k in fields && !['project', 'issuetype', 'summary'].includes(k));
      if (drop.length) {
        drop.forEach(k => { later[k] = fields[k]; delete fields[k]; });
        r = await crew.jira('POST', '/rest/api/3/issue', { fields });
      }
    }
    if (r.status >= 400) throw new Error(jiraError(r.body, r.status));
    const key = r.body.key;
    // fields the create screen didn't take: try to set them afterwards
    if (later.assignee) await crew.jira('PUT', `/rest/api/3/issue/${key}/assignee`, { accountId: later.assignee.accountId }).catch(() => {});
    const rest = { ...later }; delete rest.assignee;
    if (Object.keys(rest).length) await crew.jira('PUT', `/rest/api/3/issue/${key}`, { fields: rest }).catch(() => {});
    savePrefs({ lastProject: project });
    S.launchFrom = go.getBoundingClientRect();
    liftoff(S.launchFrom);
    modal.hidden = true;
    toast(`${key} launched 🚀`, 'good', { label: 'Open', fn: () => crew.openIssue(key) });
    S.launchedKey = key;
    S.statusCache.delete(project);
    setTimeout(load, 500);
  } catch (err) {
    showFormError(err.message || String(err));
  } finally { go.disabled = false; }
});
function liftoff(r) {
  if (reduced) return;
  const NS = 'http://www.w3.org/2000/svg';
  const s = document.createElementNS(NS, 'svg');
  s.setAttribute('viewBox', '0 0 16 16'); s.setAttribute('class', 'liftoff');
  s.innerHTML = $('#launchGo svg').innerHTML;
  s.style.left = (r.left + 20) + 'px'; s.style.top = (r.top + r.height / 2) + 'px';
  document.body.appendChild(s);
  s.animate([{ transform: 'translate(0,0) scale(1)', opacity: 1 }, { transform: 'translate(120px,-260px) scale(1.6)', opacity: 0 }], { duration: 900, easing: 'cubic-bezier(.5,0,.8,.4)' }).onfinish = () => s.remove();
}

/* ================= AI triage ================= */
async function triage() {
  const open = S.issues.filter(i => i.cat !== 'done');
  if (!open.length) { toast('Nothing in orbit to triage.'); return; }
  const btn = $('#triageBtn');
  btn.classList.add('busy'); btn.disabled = true;
  const plan = $('#plan');
  plan.hidden = false; plan.className = 'loading';
  plan.innerHTML = `<h3>Flight plan <small>plotting a course…</small></h3><div class="picks">Reading your ${open.length} open issues</div>`;
  const today = new Date().toISOString().slice(0, 10);
  const lines = open.sort(sortIssues).slice(0, 60).map(i =>
    `${i.key} | ${i.type.name} | status: ${i.status} (${i.cat === 'new' ? 'not started' : 'in progress'}, ${Math.floor(daysIn(i))} days in this status) | priority: ${i.priority?.name || 'none'} | due: ${i.due || 'none'} | ${i.summary}`);
  const prompt = `You help a software team member plan their working day. Today is ${today}.
These are the open Jira issues assigned to them:
${lines.join('\n')}

Choose up to 5 issues they should tackle first today, best first. Weigh overdue and near due dates, priority, work stuck in progress for days, and finishing work already started before starting new work.
For each pick give a reason of at most 14 words. Also write a one-sentence briefing in a calm, slightly playful mission-control voice (no emojis).
Only use issue keys from the list.`;
  const schema = {
    type: 'object',
    properties: {
      briefing: { type: 'string' },
      picks: { type: 'array', items: { type: 'object', properties: { key: { type: 'string' }, why: { type: 'string' } }, required: ['key', 'why'] } },
    },
    required: ['briefing', 'picks'],
  };
  try {
    const r = await crew.ask(prompt, { schema });
    if (r?.error) throw new Error(r.error);
    let j = r?.json;
    if (!j && r?.answer) { try { j = JSON.parse(r.answer.replace(/^```(json)?|```$/g, '')); } catch { /* fallthrough */ } }
    if (!j?.picks) throw new Error('The AI gave no usable answer.');
    const picks = j.picks.filter(p => byKey(p.key)).slice(0, 5);
    const rank = {};
    picks.forEach((p, ix) => { rank[p.key] = ix + 1; });
    S.triage = { day: today, briefing: j.briefing || '', picks, rank };
    crew.storage.set('triage', S.triage).catch(() => {});
    renderPlan(); render();
  } catch (err) {
    plan.hidden = true;
    toast(`AI triage failed: ${err.message || err}`, 'bad');
  } finally { btn.classList.remove('busy'); btn.disabled = false; }
}
function renderPlan() {
  const plan = $('#plan');
  const t = S.triage;
  if (!t || !t.picks.length) { plan.hidden = true; return; }
  plan.hidden = false; plan.className = '';
  plan.innerHTML = `<h3><svg viewBox="0 0 16 16" width="13" height="13" fill="currentColor"><path d="M8 0l1.6 4.4L14 6l-4.4 1.6L8 12 6.4 7.6 2 6l4.4-1.6z"/></svg>Today's flight plan <small>AI triage</small></h3>
    ${t.briefing ? `<p>${esc(t.briefing)}</p>` : ''}
    <div class="picks">${t.picks.map((p, ix) => `<button class="pick" data-key="${esc(p.key)}"><span class="n">${ix + 1}</span><span><b>${esc(p.key)}</b><em>${esc(p.why)}</em></span></button>`).join('')}</div>
    <button class="btn icon small x" data-act="dismiss" title="Dismiss">${g('E711')}</button>`;
}
$('#plan').addEventListener('click', e => {
  if (e.target.closest('[data-act="dismiss"]')) { S.triage = null; crew.storage.remove('triage').catch(() => {}); renderPlan(); render(); return; }
  const p = e.target.closest('.pick');
  if (p) { const el = cardEl(p.dataset.key); el?.scrollIntoView({ block: 'nearest', inline: 'center', behavior: 'smooth' }); openDrawer(p.dataset.key); }
});

/* ================= starfield ================= */
const sky = { c: $('#sky'), x: null, stars: [], w: 0, h: 0, dpr: 1, run: false, mx: 0, my: 0, tx: 0, ty: 0, last: 0, rgb: '255,255,255', alpha: 1, shoot: null, nextShoot: 0 };
sky.x = sky.c.getContext('2d');
function cssRgb(varName) {
  const p = document.createElement('i');
  p.style.color = `var(${varName})`; p.style.display = 'none';
  document.body.appendChild(p);
  const c = getComputedStyle(p).color; p.remove();
  const m = c.match(/[\d.]+/g);
  return m ? m.slice(0, 3).join(',') : '255,255,255';
}
function skyTheme() {
  const light = document.body.classList.contains('light');
  sky.rgb = light ? cssRgb('--t3') : '235,240,255';
  sky.accent = cssRgb('--accent');
  sky.alpha = light ? .55 : 1;
}
function skyResize() {
  sky.dpr = Math.min(2, devicePixelRatio || 1);
  sky.w = innerWidth; sky.h = innerHeight;
  sky.c.width = Math.round(sky.w * sky.dpr); sky.c.height = Math.round(sky.h * sky.dpr);
  const n = Math.min(650, Math.round(sky.w * sky.h / 2400));
  if (sky.stars.length < n) {
    for (let k = sky.stars.length; k < n; k++) {
      const z = Math.random() ** 2.2;
      sky.stars.push({ x: Math.random() * sky.w, y: Math.random() * sky.h, z, r: .35 + z * 1.4, a: .25 + z * .75, tw: Math.random() * 6.28, sp: .0008 + Math.random() * .002 });
    }
  } else sky.stars.length = n;
  for (const s of sky.stars) { if (s.x > sky.w) s.x = Math.random() * sky.w; if (s.y > sky.h) s.y = Math.random() * sky.h; }
  if (!sky.run) skyDraw(performance.now(), 0);
}
function skyDraw(t, dt) {
  const { x: ctx, w, h } = sky;
  ctx.setTransform(sky.dpr, 0, 0, sky.dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);
  sky.mx += (sky.tx - sky.mx) * .05; sky.my += (sky.ty - sky.my) * .05;
  for (const s of sky.stars) {
    s.x -= (.004 + s.z * .012) * dt;
    if (s.x < -4) { s.x = w + 4; s.y = Math.random() * h; }
    const px = s.x + sky.mx * s.z * 26, py = s.y + sky.my * s.z * 18;
    const a = s.a * (.6 + .4 * Math.sin(t * s.sp + s.tw)) * sky.alpha;
    ctx.fillStyle = `rgba(${sky.rgb},${a.toFixed(3)})`;
    if (s.r > 1.2) {
      ctx.beginPath(); ctx.arc(px, py, s.r, 0, 6.283); ctx.fill();
      ctx.fillStyle = `rgba(${sky.accent},${(a * .18).toFixed(3)})`;
      ctx.beginPath(); ctx.arc(px, py, s.r * 3.2, 0, 6.283); ctx.fill();
    } else ctx.fillRect(px, py, s.r * 1.6, s.r * 1.6);
  }
  // shooting star
  if (!sky.shoot && t > sky.nextShoot && dt) {
    sky.shoot = { x: Math.random() * w * .8 + w * .2, y: Math.random() * h * .4, life: 0 };
    sky.nextShoot = t + 9000 + Math.random() * 14000;
  }
  if (sky.shoot) {
    const s = sky.shoot; s.life += dt;
    const p = s.life / 900;
    if (p >= 1) sky.shoot = null;
    else {
      const hx = s.x - p * 260, hy = s.y + p * 130;
      const grd = ctx.createLinearGradient(hx, hy, hx + 90, hy - 45);
      grd.addColorStop(0, `rgba(${sky.rgb},${(.9 * (1 - p) * sky.alpha).toFixed(3)})`);
      grd.addColorStop(1, `rgba(${sky.rgb},0)`);
      ctx.strokeStyle = grd; ctx.lineWidth = 1.4;
      ctx.beginPath(); ctx.moveTo(hx, hy); ctx.lineTo(hx + 90, hy - 45); ctx.stroke();
    }
  }
}
function skyLoop(t) {
  if (!sky.run) return;
  requestAnimationFrame(skyLoop);
  const dt = t - sky.last;
  if (dt < 33) return; // ~30 fps is plenty for a backdrop
  sky.last = t;
  skyDraw(t, Math.min(dt, 100));
}
function skyStart() { if (sky.run || reduced) return; sky.run = true; sky.last = performance.now(); requestAnimationFrame(skyLoop); }
function skyStop() { sky.run = false; }
addEventListener('pointermove', e => { sky.tx = e.clientX / innerWidth - .5; sky.ty = e.clientY / innerHeight - .5; }, { passive: true });
addEventListener('resize', skyResize);
document.addEventListener('visibilitychange', () => document.visibilityState === 'visible' ? skyStart() : skyStop());

/* ================= theme, window, prefs ================= */
function applyTheme(theme) {
  if (theme && typeof theme.dark === 'boolean') document.body.classList.toggle('light', !theme.dark);
  else {
    const m = cssRgb('--page').split(',').map(Number);
    document.body.classList.toggle('light', (m[0] * .299 + m[1] * .587 + m[2] * .114) > 140);
  }
  skyTheme();
  if (!sky.run) skyDraw(performance.now(), 0);
}
function applyWindow(w) {
  document.body.classList.toggle('compact', w?.state === 'compact');
}
async function savePrefs(extra) {
  try {
    const prev = (await crew.storage.get('prefs')) || {};
    await crew.storage.set('prefs', { ...prev, view: S.view, projects: [...S.projects], hideEmpty: S.hideEmpty, ...(extra || {}) });
  } catch { /* storage is best effort */ }
}

addEventListener('keydown', e => {
  if (e.key !== 'Escape') return;
  if (!modal.hidden) modal.hidden = true;
  else if (S.drawerKey) closeDrawer();
  else if (S.drag) { /* handled by pointer */ }
});

/* ================= start ================= */
async function start() {
  skyResize();
  applyTheme(null);
  skyStart();
  render();
  if (!window.crew) {
    overlay.innerHTML = '<div class="state"><div class="planet bad"></div><h2>Open this inside Crew</h2><p>Mission Control needs Crew to talk to Jira.</p></div>';
    return;
  }
  // first view (the uplink screen) is on screen: hand over from Crew's loader
  requestAnimationFrame(() => requestAnimationFrame(() => crew.ready()));

  try {
    const ctx = await crew.context();
    S.me = ctx.user ? { accountId: ctx.user.accountId, name: ctx.user.name } : null;
    S.site = ctx.user?.siteUrl || '';
    applyTheme(ctx.theme);
    applyWindow(ctx.window);
  } catch { /* fall back below */ }
  try {
    const [prefs, tri] = await Promise.all([crew.storage.get('prefs').catch(() => null), crew.storage.get('triage').catch(() => null)]);
    if (prefs) { if (prefs.view) S.view = prefs.view; S.hideEmpty = !!prefs.hideEmpty; if (Array.isArray(prefs.projects)) S.projects = new Set(prefs.projects); }
    if (tri && tri.day === new Date().toISOString().slice(0, 10)) S.triage = tri;
  } catch { /* ignore */ }
  if (!S.me?.accountId) {
    try { const m = await jira('GET', '/rest/api/3/myself'); S.me = { accountId: m.accountId, name: m.displayName }; } catch { /* ignore */ }
  }
  if (!S.site) { try { const si = await jira('GET', '/rest/api/3/serverInfo'); S.site = si.baseUrl || ''; } catch { /* ignore */ } }
  loadPriorities();
  await load();
  if (S.triage) { S.triage.picks = S.triage.picks.filter(p => byKey(p.key)); renderPlan(); render(); }
  // drop project filters that no longer match any issue
  if ([...S.projects].some(k => !S.issues.some(i => i.project.key === k))) {
    S.projects = new Set([...S.projects].filter(k => S.issues.some(i => i.project.key === k)));
    render();
  }

  const nudge = () => reloadSoon();
  crew.on('issueChanged', nudge);
  crew.on('issueAssigned', nudge);
  crew.on('issueCreated', nudge);
  crew.on('polled', () => { if (Date.now() - S.loadedAt > 45000) reloadSoon(); });
  crew.on('themeChanged', t => applyTheme(t));
  crew.on('window', w => applyWindow(w));
  crew.on('hidden', skyStop);
  crew.on('shown', () => { skyStart(); if (Date.now() - S.loadedAt > 30000) reloadSoon(); else render(); });
}
start();
})();
