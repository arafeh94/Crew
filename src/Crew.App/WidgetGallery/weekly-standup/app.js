// Weekly Standup: the page. Logic lives in week.js, slide shapes in layout.js, drawing in render.js.
// Everyone's slides are Jira issue properties on one task (the "meeting task"): standup.<week>.<accountId> for each
// slide, standup.<week>.idx (who changed what, polled every 5 s while the widget is in front) and standup.team (the
// shared settings). Each person writes only their own slide, so nobody overwrites anyone else.
(function () {
  "use strict";
  const W = window.StandupWeek, L = window.StandupLayout, R = window.StandupRender, P = window.StandupPalettes;
  const $ = id => document.getElementById(id);
  const enc = encodeURIComponent;
  const now = () => Date.now();
  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const POLL = 5000, SWEEP = 60000, TEAM_POLL = 30000, SAVE_AFTER = 1000;
  const ROLES = ["Dev", "Intern Dev", "QA", "DevOps", "Design", "Product", "Lead"];

  // ---------------------------------------------------------------- small helpers

  function el(tag, attrs, ...kids) {
    const e = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v == null || v === false) continue;
      if (k === "class") e.className = v;
      else if (k === "text") e.textContent = v;
      else if (k.startsWith("on")) e.addEventListener(k.slice(2), v);
      else e.setAttribute(k, v === true ? "" : v);
    }
    for (const k of kids.flat()) if (k != null) e.append(k);
    return e;
  }
  let toastTimer = 0;
  function toast(text, err) {
    const t = $("toast");
    t.textContent = text; t.className = "toast" + (err ? " err" : ""); t.hidden = false;
    clearTimeout(toastTimer); toastTimer = setTimeout(() => (t.hidden = true), err ? 5000 : 3200);
  }
  const errText = e => (e && (e.message || String(e))) || "unknown error";

  // Text widths for wrapping, with the font the slides use (PowerPoint uses the same one).
  const ctx2d = document.createElement("canvas").getContext("2d");
  const widths = new Map();
  function measure(s, size, weight) {
    const k = `${weight}|${size}|${s}`;
    let w = widths.get(k);
    if (w === undefined) {
      ctx2d.font = `${weight >= 600 ? 600 : weight >= 500 ? 500 : 400} ${size}px "${L.FONT}"`;
      w = ctx2d.measureText(s).width;
      if (widths.size > 20000) widths.clear();
      widths.set(k, w);
    }
    return w;
  }

  // ---------------------------------------------------------------- Jira

  async function jira(method, path, body) {
    const r = await crew.jira(method, path, body);
    return { status: r.status, body: r.body };
  }
  /** A JQL search: the issues, or null when Jira refused the JQL (an unknown field, say). */
  async function search(jql, fields, max = 50) {
    const r = await jira("GET", `/rest/api/3/search/jql?maxResults=${max}&fields=${enc(fields)}&jql=${enc(jql)}`);
    if (r.status === 400) return null;
    if (r.status >= 300) throw new Error(jiraError(r));
    return (r.body && r.body.issues) || [];
  }
  const jiraError = r => (r.body && (r.body.errorMessages || []).concat(Object.values(r.body.errors || {})).join(" ")) || `Jira answered ${r.status}`;

  const prop = {
    async get(key) {
      const r = await jira("GET", `/rest/api/3/issue/${enc(S.task)}/properties/${enc(key)}`);
      if (r.status === 404) return undefined;
      if (r.status >= 300) throw new Error(jiraError(r));
      return r.body && r.body.value;
    },
    async put(key, value) {
      const r = await jira("PUT", `/rest/api/3/issue/${enc(S.task)}/properties/${enc(key)}`, value);
      if (r.status >= 300) throw new Error(jiraError(r));
    },
    async keys() {
      const r = await jira("GET", `/rest/api/3/issue/${enc(S.task)}/properties`);
      if (r.status >= 300) throw new Error(jiraError(r));
      return ((r.body && r.body.keys) || []).map(k => k.key);
    },
  };

  // ---------------------------------------------------------------- state

  const S = {
    me: null,               // {accountId, name}
    people: [],             // {accountId, name}: me and the watched team
    task: null,             // the meeting task's key
    team: W.team({}),       // shared settings
    wk: null,               // W.meeting(...)
    slides: new Map(),      // accountId -> saved slide (from Jira)
    drafts: new Map(),      // accountId -> slide drafted from Jira (not saved; for people who haven't opened it)
    idx: {},                // the week's index as last read
    mine: null,             // my slide (also in slides once saved)
    myWeek: null,           // my week from Jira (candidates)
    meta: null,             // W.meta
    selected: null,         // the thumb in the middle: an accountId, "cover", "qa" or "blockers"
    view: "deck",
    shown: true,
    aiUsed: false,
  };
  const myId = () => S.me && S.me.accountId;
  const roleOf = id => S.team.roles[id] || (S.slides.get(id) || {}).role || "Dev";
  const isQa = id => S.team.qa.includes(id);
  const personOf = id => S.people.find(p => p.accountId === id) || { accountId: id, name: (S.slides.get(id) || {}).name || "Someone" };
  /** The slide shown for a person: theirs if saved, else a draft from Jira, else an empty one. */
  const slideOf = id => S.slides.get(id) || S.drafts.get(id) || W.clean({ accountId: id, name: personOf(id).name, role: roleOf(id) });
  const theme = () => P.get(S.team.theme);
  const deckLabel = () => `Weekly Standup  ·  ${W.dayLabel(S.wk.at, true)}`;
  const weekLabel = () => W.range(S.wk.from, Math.min(now(), S.wk.at));

  // ---------------------------------------------------------------- start

  async function start() {
    bindStatic();
    try {
      const c = await crew.context();
      S.me = c.user && c.user.accountId ? { accountId: c.user.accountId, name: c.user.name || "Me" } : null;
      if (!S.me) throw new Error("Connect Jira in Crew's Settings first");
      const team = (c.team || []).filter(m => m.accountId && m.accountId !== S.me.accountId).map(m => ({ accountId: m.accountId, name: m.name }));
      S.people = [S.me, ...team];
      S.task = await crew.storage.get("task");
      if (!S.task) S.task = await findTask(true);
      if (!S.task) { showSetup(); crew.ready(); return; }
      await openTask();
    } catch (e) {
      show("mine");
      toast(`Couldn't start: ${errText(e)}`, true);
    }
    crew.ready();
  }

  /** Loads the task's team settings and this week's slides, then shows the deck. */
  async function openTask() {
    show("loading");
    S.team = W.team(await prop.get(W.keys.team));
    S.wk = W.meeting(now(), S.team.day, S.team.time);
    // anyone who has a slide this week is in the deck, watched by me or not
    await readAll();
    for (const s of S.slides.values()) if (!S.people.some(p => p.accountId === s.accountId)) S.people.push({ accountId: s.accountId, name: s.name || "Someone" });
    S.selected = myId();
    $("when").textContent = `${W.dayLabel(S.wk.at)}  ·  ${weekLabel()}`;
    show("mine");
    buildThumbs();
    renderTeam();
    await loadMine();
    drawStage();
    loop();
    draftOthers();
  }

  /** Every slide of the week on the task (the index, then any slide the index missed). */
  async function readAll() {
    S.idx = (await prop.get(W.keys.index(S.wk.key))) || {};
    const prefix = `standup.${S.wk.key}.`;
    const keys = (await prop.keys()).filter(k => k.startsWith(prefix) && !k.endsWith(".idx"));
    await pool(keys, 4, async k => {
      const v = await prop.get(k);
      if (v) { const s = W.clean(v); if (s.accountId) S.slides.set(s.accountId, s); }
    });
  }

  async function pool(list, n, fn) {
    const q = [...list];
    await Promise.all(Array.from({ length: Math.min(n, q.length) }, async () => { while (q.length) { try { await fn(q.shift()); } catch { /* one failure doesn't stop the rest */ } } }));
  }

  // ---------------------------------------------------------------- one person's week from Jira

  async function jiraMeta() {
    if (S.meta) return S.meta;
    const cached = await crew.storage.get("meta");
    if (cached && cached.at > now() - 864e5) return (S.meta = cached.meta);
    const [st, pr, fl] = await Promise.all([jira("GET", "/rest/api/3/status"), jira("GET", "/rest/api/3/priority"), jira("GET", "/rest/api/3/field")]);
    S.meta = W.meta(st.body, pr.body, fl.body);
    crew.storage.set("meta", { at: now(), meta: S.meta });
    return S.meta;
  }

  /** A person's week: the numbers and the issues for each card. mine: also what they touched. */
  async function weekFor(id, mine) {
    const m = await jiraMeta();
    const q = W.queries(id, S.wk, now()), f = W.fields(m.flagged);
    const [delivered, lastWeek, open, sprint, bugs, touched] = await Promise.all([
      search(q.delivered, f, 50), search(q.lastWeek, "summary", 100), search(q.open, f, 60),
      search(q.sprint, f, 15).then(r => r || search(q.todo, f, 8)), search(q.bugs, "summary", 50),
      mine ? search(q.touched, f, 10) : Promise.resolve([]),
    ]);
    return W.week({ delivered, lastWeek, open, sprint, bugs, touched }, m);
  }

  /** My slide: the saved one with today's numbers, or a new one from Jira (and the AI, once). */
  async function loadMine() {
    const id = myId();
    let wk = null;
    try { wk = await weekFor(id, true); } catch (e) { toast(`Couldn't read your Jira issues: ${errText(e)}`, true); }
    S.myWeek = wk;
    const saved = S.slides.get(id);
    if (saved) {
      S.mine = W.clean({ ...saved, name: S.me.name, role: roleOf(id) });
      if (wk && JSON.stringify(wk.tiles) !== JSON.stringify(S.mine.tiles)) { S.mine.tiles = wk.tiles; save(true); }
      S.aiUsed = !!(await crew.storage.get(`ai.${S.wk.key}`));
    } else {
      S.mine = wk ? W.draft({ accountId: id, name: S.me.name, role: roleOf(id) }, wk) : W.clean({ accountId: id, name: S.me.name, role: roleOf(id) });
      if (wk) await aiFill(wk, false);
      save(true);
    }
    S.slides.set(id, S.mine);
    buildJira();
    updateThumb(id);
    updateReady();
    remind();
  }

  /** One AI call: short bullets from the issue titles. Keeps what I added by hand and my blockers' details. */
  async function aiFill(wk, loud) {
    $("aiLine").textContent = "Writing bullets…";
    $("btnRedo").disabled = true;
    let out = null;
    try {
      const off = new Set(S.mine.off);
      const on = { ...wk, groups: Object.fromEntries(Object.entries(wk.groups).map(([k, v]) => [k, v.filter(i => !off.has(i.key))])) };
      const r = await crew.ask(W.prompt({ name: S.me.name, role: roleOf(myId()) }, on, S.wk), { schema: W.SCHEMA });
      out = r && !r.error ? W.readAi(r.json, on) : null;
      if (!out && loud) toast(r && r.error ? `AI: ${r.error}` : "The AI gave nothing usable; the bullets are Jira's titles", true);
    } catch (e) { if (loud) toast(`AI: ${errText(e)}`, true); }
    if (out) {
      const old = S.mine;
      const byKey = new Map(old.block.flatMap(b => b.keys.map(k => [k, b])));
      const handMade = sec => old[sec].filter(b => !b.keys.length);
      const next = W.clean({ ...old, done: [...out.done, ...handMade("done")], next: [...out.next, ...handMade("next")],
        block: [...out.block.map(b => { const was = b.keys.map(k => byKey.get(k)).find(Boolean); return { ...b, needs: was && was.needs, by: was && was.by, owner: (was && was.owner) || S.me }; }), ...handMade("block")] });
      S.mine = next;
      S.aiUsed = true;
      crew.storage.set(`ai.${S.wk.key}`, true);
    }
    $("btnRedo").disabled = false;
    aiLine();
    return !!out;
  }
  const aiLine = () => ($("aiLine").textContent = S.aiUsed ? "Bullets written by AI" : "Bullets from Jira titles");

  /** Drafts for people who haven't opened the widget this week, a few at a time. */
  async function draftOthers() {
    const todo = S.people.filter(p => p.accountId !== myId() && !S.slides.has(p.accountId) && !S.drafts.has(p.accountId));
    await pool(todo, 2, async p => {
      const wk = await weekFor(p.accountId, false);
      S.drafts.set(p.accountId, W.draft({ accountId: p.accountId, name: p.name, role: roleOf(p.accountId) }, wk));
      updateThumb(p.accountId);
      updateTeamRow(p.accountId);
      if (S.selected === p.accountId || playAt != null) drawStage();
    });
  }

  // ---------------------------------------------------------------- saving and syncing

  let saveTimer = 0, saving = Promise.resolve();
  /** Saves my slide about a second after the last change (now: at once). */
  function save(nowToo) {
    clearTimeout(saveTimer);
    const run = () => (saving = saving.then(writeMine).catch(e => toast(`Couldn't save: ${errText(e)}`, true)));
    if (nowToo) run(); else saveTimer = setTimeout(run, SAVE_AFTER);
  }
  async function writeMine() {
    const s = S.mine;
    s.accountId = myId(); s.name = S.me.name; s.role = roleOf(myId());
    s.editedAt = Math.max(now(), s.editedAt + 1); s.editingAt = now();
    await prop.put(W.keys.slide(S.wk.key, s.accountId), s);
    // the index: read, set my entry, write (a lost race is caught by the minute's sweep)
    const idx = (await prop.get(W.keys.index(S.wk.key))) || {};
    idx[s.accountId] = W.entry(s);
    await prop.put(W.keys.index(S.wk.key), idx);
    S.idx = { ...S.idx, [s.accountId]: idx[s.accountId] };
  }
  /** Any change to my slide: draw it, save soon. */
  function changed(s) {
    s.editingAt = now();
    S.mine = s;
    S.slides.set(myId(), s);
    drawStage();
    updateThumb(myId());
    syncJira();
    updateTeamRow(myId());
    save(false);
  }

  let lastSweep = 0, lastTeam = 0, looping = false;
  async function loop() {
    if (looping) return;
    looping = true;
    while (true) {
      await sleep(POLL);
      if (!S.shown || document.visibilityState === "hidden" || !S.wk) continue;
      try {
        if (W.meeting(now(), S.team.day, S.team.time).key !== S.wk.key) { location.reload(); return; }
        const idx = (await prop.get(W.keys.index(S.wk.key))) || {};
        const ids = W.changed(S.idx, idx).filter(id => id !== myId());
        S.idx = idx;
        await pool(ids, 4, fetchSlide);
        if (now() - lastSweep > SWEEP) {
          lastSweep = now();
          const prefix = `standup.${S.wk.key}.`;
          const known = new Set([...S.slides.keys()].map(a => W.keys.slide(S.wk.key, a)));
          const missing = (await prop.keys()).filter(k => k.startsWith(prefix) && !k.endsWith(".idx") && !known.has(k));
          await pool(missing, 3, async k => { const v = await prop.get(k); if (v) took(W.clean(v)); });
        }
        if (now() - lastTeam > TEAM_POLL) { lastTeam = now(); await pullTeam(); }
        refreshStates();
      } catch { /* the next round tries again */ }
    }
  }
  async function fetchSlide(id) {
    const v = await prop.get(W.keys.slide(S.wk.key, id));
    if (v) took(W.clean(v));
  }
  /** A teammate's slide arrived: keep it, redraw only what shows it. */
  function took(s) {
    if (!s.accountId || s.accountId === myId()) return;
    const isNew = !S.people.some(p => p.accountId === s.accountId);
    if (isNew) S.people.push({ accountId: s.accountId, name: s.name || "Someone" });
    S.slides.set(s.accountId, s);
    S.drafts.delete(s.accountId);
    if (isNew) { buildThumbs(); renderTeam(); }
    updateThumb(s.accountId);
    updateTeamRow(s.accountId);
    drawStage();
    updateThumb("cover"); updateThumb("blockers"); updateThumb("qa");
    updateReady();
  }
  async function pullTeam() {
    const t = W.team(await prop.get(W.keys.team));
    if (JSON.stringify(t) === JSON.stringify(S.team)) return;
    const themeChanged = t.theme !== S.team.theme, orderChanged = JSON.stringify([t.order, t.qa]) !== JSON.stringify([S.team.order, S.team.qa]);
    S.team = t;
    if (orderChanged) { buildThumbs(); }
    if (themeChanged) { for (const id of thumbs.keys()) updateThumb(id, true); drawStage(); }
    renderTeam();
    remind();
  }
  /** Changes the shared settings: read, change, write, so two people's changes don't undo each other. */
  async function setTeam(fn) {
    try {
      const t = W.team(await prop.get(W.keys.team));
      fn(t);
      const clean = W.team(t);
      await prop.put(W.keys.team, clean);
      const before = S.team;
      S.team = clean;
      if (JSON.stringify([before.order, before.qa]) !== JSON.stringify([clean.order, clean.qa])) buildThumbs();
      if (before.theme !== clean.theme) { for (const id of thumbs.keys()) updateThumb(id, true); drawStage(); }
      if (before.day !== clean.day || before.time !== clean.time) { toast("Meeting changed: reloading the week"); setTimeout(() => location.reload(), 900); }
      renderTeam();
      remind();
    } catch (e) { toast(`Couldn't save the team settings: ${errText(e)}`, true); renderTeam(); }
  }

  // ---------------------------------------------------------------- the deck: thumbnails

  const thumbs = new Map(); // id -> {btn, mini, state, sig}
  /** The deck's pages, in order: the cover, each person (QA people share their slide), QA, the blockers. */
  function pages() {
    const people = W.ordered(S.people, S.team.order);
    const solo = people.filter(p => !isQa(p.accountId));
    const qa = people.filter(p => isQa(p.accountId));
    const rows = W.blockers(people.map(p => slideOf(p.accountId)));
    const list = [{ id: "cover" }, ...solo.map(p => ({ id: p.accountId, person: p }))];
    for (let i = 0; i < qa.length; i += 4) list.push({ id: i ? `qa${i}` : "qa", qa: qa.slice(i, i + 4) });
    for (let i = 0; i < Math.max(1, rows.length); i += 4) list.push({ id: i ? `blockers${i}` : "blockers", rows: rows.slice(i, i + 4) });
    return list;
  }
  /** The shapes of one page. */
  function shapes(pg, all, opts = {}) {
    const t = opts.theme || theme(), m = opts.measure || measure;
    const page = all.indexOf(pg) + 1, total = all.length, label = deckLabel();
    if (pg.id === "cover") {
      const people = W.ordered(S.people, S.team.order), slides = people.map(p => slideOf(p.accountId));
      const known = slides.filter(s => s.tiles.lastWeek != null);
      return L.cover({
        date: W.dayLabel(S.wk.at, true), week: weekLabel(), total, people,
        ready: slides.filter(s => s.ready).length,
        delivered: slides.reduce((a, s) => a + s.tiles.delivered, 0),
        lastWeek: known.length ? known.reduce((a, s) => a + s.tiles.lastWeek, 0) : null,
        inProgress: slides.reduce((a, s) => a + s.tiles.inProgress, 0),
        blockers: slides.reduce((a, s) => a + s.block.length, 0),
      }, t, { measure: m });
    }
    if (pg.qa) return L.qa(pg.qa.map(p => slideOf(p.accountId)), t, { measure: m, page, total, label });
    if (pg.rows) return L.blockers(pg.rows, t, { measure: m, page, total, label, now: now() });
    const s = slideOf(pg.id);
    return L.person({ ...s, name: personOf(pg.id).name, role: roleOf(pg.id) }, t, {
      measure: m, page, total, label, week: weekLabel(), edit: !!opts.edit,
    });
  }

  function buildThumbs() {
    const box = $("thumbs");
    const all = pages();
    const ids = new Set(all.map(p => p.id));
    for (const [id, t] of thumbs) if (!ids.has(id)) { t.btn.remove(); thumbs.delete(id); }
    for (const pg of all) {
      let t = thumbs.get(pg.id);
      if (!t) {
        const mini = el("div", { class: "mini" }), name = el("div", { class: "name" }), state = el("div", { class: "state" });
        const btn = el("button", { class: "thumb", onclick: () => select(pg.id) }, mini, name, state);
        t = { btn, mini, name, state, sig: "" };
        thumbs.set(pg.id, t);
      }
      box.append(t.btn); // moves it into place; nothing is rebuilt
      updateThumb(pg.id);
    }
    if (!thumbs.has(S.selected)) S.selected = myId();
    for (const [id, t] of thumbs) t.btn.classList.toggle("sel", id === S.selected);
  }

  function thumbText(id) {
    if (id === "cover") return ["Cover", "", null];
    if (/^qa/.test(id)) { const qa = S.people.filter(p => isQa(p.accountId)); return ["QA Team", `${qa.filter(p => (S.slides.get(p.accountId) || {}).ready).length} of ${qa.length} ready`, "warn"]; }
    if (/^blockers/.test(id)) { const n = W.blockers(S.people.map(p => slideOf(p.accountId))).length; return ["Blockers & help", n ? `${n} blocker${n > 1 ? "s" : ""}` : "Nothing blocked", null]; }
    const s = S.slides.get(id), name = personOf(id).name;
    if (id === myId()) return [name, s && s.ready ? "You · ready" : "You · editing", s && s.ready ? "ok" : "acc"];
    if (!s) return [name, S.drafts.has(id) ? "Draft from Jira" : "Not started", ""];
    if (W.editingNow(s, now()) && !s.ready) return [name, "Editing · now", "info"];
    return [name, s.ready ? "Ready" : `Edited ${W.ago(s.editedAt, now())}`, s.ready ? "ok" : ""];
  }

  /** Redraws one thumbnail, only when what it shows changed. */
  function updateThumb(id, force) {
    const t = thumbs.get(id);
    if (!t) return;
    const [name, state, dot] = thumbText(id);
    t.name.textContent = name;
    t.state.replaceChildren(...stateKids(state, dot));
    const all = pages(), pg = all.find(p => p.id === id);
    if (!pg) return;
    const sig = JSON.stringify([id.startsWith("blockers") || id === "cover" || id.startsWith("qa") ? all.map(p => p.id) : null,
      id === "cover" || id.startsWith("qa") || id.startsWith("blockers") ? S.people.map(p => slideOf(p.accountId).editedAt) : slideOf(id), S.team.theme, roleOf(id), all.length]);
    if (!force && sig === t.sig) return;
    t.sig = sig;
    t.mini.innerHTML = R.svg(shapes(pg, all));
  }
  const stateKids = (state, dot) => (state ? [dot != null ? el("span", { class: `dot ${dot}` }) : null, el("span", { text: state })].filter(Boolean) : []);
  function refreshStates() { for (const id of thumbs.keys()) { const t = thumbs.get(id), [, state, dot] = thumbText(id); t.state.replaceChildren(...stateKids(state, dot)); } }

  function select(id) {
    closeEditor(true);
    S.selected = id;
    for (const [k, t] of thumbs) t.btn.classList.toggle("sel", k === id);
    drawStage();
  }

  // ---------------------------------------------------------------- the deck: the slide in the middle

  /** Redraws what shows slides: My slide (editable), the Deck's chosen slide (read only), Play. */
  function drawStage() {
    if (!S.wk) return;
    const all = pages();
    drawMine(all);
    drawDeck(all);
    if (playAt != null) drawPlay(all);
  }

  function drawMine(all) {
    if (!S.mine || edit || drag) return; // never under the text box or a drag
    const pg = all.find(p => p.id === myId());
    if (!pg) return;
    $("stage").innerHTML = R.svg(shapes(pg, all, { edit: true }), { hits: true });
    $("blockerPanel").hidden = !S.mine.block.length;
    drawBlockers();
  }

  function drawDeck(all) {
    const pg = all.find(p => p.id === S.selected) || all[0];
    if (!pg) return;
    $("deckStage").innerHTML = R.svg(shapes(pg, all));
    const s = S.slides.get(pg.id);
    let text = "Made from everyone's slides", dot = null;
    if (pg.id === myId()) text = "Your slide. Change it in My slide";
    else if (pg.person) {
      const first = pg.person.name.split(" ")[0];
      if (s && W.editingNow(s, now()) && !s.ready) { text = `${first} is editing this slide now  ·  only ${first} can change it`; dot = "info"; }
      else if (s) { text = `Only ${first} can change this slide  ·  edited ${W.ago(s.editedAt, now())}`; dot = s.ready ? "ok" : null; }
      else text = `${pg.person.name} hasn't opened the widget this week: a draft from their Jira issues`;
    }
    $("noteText").textContent = text;
    $("noteDot").className = dot ? `dot ${dot}` : "dot";
    $("noteDot").hidden = !dot;
  }

  // ---------------------------------------------------------------- Play: the deck full screen

  let playAt = null; // the page shown, or null when not playing
  const pageTitle = pg => pg.id === "cover" ? "Cover" : pg.qa ? "QA Team" : pg.rows ? "Blockers & help" : personOf(pg.id).name;
  function startPlay() {
    if (!S.wk) return;
    closeEditor(true);
    const all = pages();
    const from = S.view === "deck" ? all.findIndex(p => p.id === S.selected) : 0;
    playAt = Math.max(0, from);
    $("play").hidden = false;
    drawPlay(all);
    const el = $("play");
    if (el.requestFullscreen) el.requestFullscreen().catch(() => {});
  }
  function drawPlay(all) {
    all = all || pages();
    playAt = Math.min(Math.max(0, playAt), all.length - 1);
    const pg = all[playAt];
    $("playStage").innerHTML = R.svg(shapes(pg, all));
    $("playAt").textContent = `${playAt + 1} / ${all.length}  ·  ${pageTitle(pg)}`;
    $("playPrev").disabled = playAt === 0;
    $("playNext").disabled = playAt === all.length - 1;
  }
  function stepPlay(d) { if (playAt == null) return; const n = pages().length; const to = Math.min(n - 1, Math.max(0, playAt + d)); if (to !== playAt) { playAt = to; drawPlay(); } }
  function stopPlay() {
    if (playAt == null) return;
    playAt = null;
    $("play").hidden = true;
    if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
  }

  // editing: a text box over the bullet, drag to move, click the status to switch it
  let edit = null; // {section, index, isNew}
  function openEditor(section, index, box, isNew) {
    closeEditor(true);
    const ed = $("editor"), st = $("stage"), k = st.clientWidth / L.WIDTH;
    edit = { section, index, isNew };
    ed.value = isNew ? "" : S.mine[section][index].text;
    Object.assign(ed.style, { left: `${box.x * k}px`, top: `${box.y * k}px`, width: `${box.w * k}px`, minHeight: `${Math.max(34, box.h * k)}px`, fontSize: `${Math.max(12, 17 * k)}px` });
    ed.hidden = false;
    autoSize();
    ed.focus();
    ed.setSelectionRange(ed.value.length, ed.value.length);
  }
  function autoSize() { const ed = $("editor"); ed.style.height = "auto"; ed.style.height = `${ed.scrollHeight}px`; }
  function closeEditor(commit) {
    const ed = $("editor");
    if (!edit) return;
    const e = edit; edit = null;
    ed.hidden = true;
    if (!commit) { drawStage(); return; }
    const text = ed.value.replace(/\s+/g, " ").trim();
    const s = W.clean(S.mine);
    if (e.isNew) {
      if (!text) { drawStage(); return; }
      s[e.section].push(e.section === "block" ? { text, keys: [], owner: S.me } : { text, keys: [] });
    } else {
      const b = s[e.section][e.index];
      if (!b || b.text === text) { drawStage(); return; }
      if (text) b.text = text; else s[e.section].splice(e.index, 1);
    }
    changed(W.clean(s));
  }

  let drag = null;
  function stageDown(ev) {
    const hit = ev.target.closest && ev.target.closest(".hit");
    if (!hit) return;
    const kind = hit.dataset.kind, section = hit.dataset.section, index = +hit.dataset.index;
    if (kind === "status") { const s = W.clean(S.mine); s.status = W.status(s) === "At risk" ? "On track" : "At risk"; changed(s); return; }
    if (kind === "add") { openEditor(section, index, boxOf(hit), true); ev.preventDefault(); return; }
    if (kind !== "bullet") return;
    ev.preventDefault();
    drag = { section, index, x: ev.clientX, y: ev.clientY, on: false, hit };
    hit.setPointerCapture && hit.setPointerCapture(ev.pointerId);
  }
  function stageMove(ev) {
    if (!drag) return;
    if (!drag.on && Math.hypot(ev.clientX - drag.x, ev.clientY - drag.y) < 6) return;
    if (!drag.on) {
      drag.on = true; closeEditor(true);
      $("stage").classList.add("dragging");
      const g = $("dragGhost"); g.textContent = S.mine[drag.section][drag.index].text; g.hidden = false;
    }
    const g = $("dragGhost"); g.style.left = `${ev.clientX + 12}px`; g.style.top = `${ev.clientY + 8}px`;
    const card = cardAt(ev.clientX, ev.clientY);
    for (const c of $("stage").querySelectorAll(".hit-card")) c.classList.toggle("over", c === card);
  }
  function stageUp(ev) {
    if (!drag) return;
    const d = drag; drag = null;
    $("dragGhost").hidden = true;
    $("stage").classList.remove("dragging");
    if (!d.on) { openEditor(d.section, d.index, boxOf(d.hit), false); return; }
    const card = cardAt(ev.clientX, ev.clientY);
    if (!card) { drawStage(); return; }
    const to = card.dataset.section;
    // the index: before the first bullet of that card whose middle is below the pointer
    const bullets = [...$("stage").querySelectorAll(`.hit-bullet[data-section="${to}"]`)];
    let at = bullets.findIndex(b => { const r = b.getBoundingClientRect(); return ev.clientY < r.top + r.height / 2; });
    if (at < 0) at = bullets.length;
    if (to === d.section && at > d.index) at--;
    if (to === d.section && at === d.index) { drawStage(); return; }
    const moved = W.move(S.mine, { section: d.section, index: d.index }, { section: to, index: at });
    // a bullet dragged into Blockers is mine to chase until someone else takes it
    if (to === "block" && to !== d.section && moved.block[at] && !moved.block[at].owner) moved.block[at].owner = { accountId: myId(), name: S.me.name };
    changed(moved);
  }
  function cardAt(x, y) {
    for (const c of $("stage").querySelectorAll(".hit-card")) { const r = c.getBoundingClientRect(); if (x >= r.left && x <= r.right && y >= r.top && y <= r.bottom) return c; }
    return null;
  }
  const boxOf = hit => ({ x: +hit.getAttribute("x"), y: +hit.getAttribute("y"), w: +hit.getAttribute("width"), h: +hit.getAttribute("height") });

  // blocker details: who it needs, who owns it, by when
  function drawBlockers() {
    const box = $("blockerRows");
    box.replaceChildren(...S.mine.block.map((b, i) => {
      const needs = el("div", { class: "chips" },
        ...(b.needs || []).map((p, j) => el("span", { class: "chip" }, avatar(p), p.name.split(" ")[0],
          el("button", { class: "x", "aria-label": `Remove ${p.name}`, onclick: () => setBlock(i, s => s.needs.splice(j, 1)) }, "×"))),
        el("button", { class: "chip add", "aria-label": "Add a person", onclick: e => pickPerson(e.currentTarget, p => setBlock(i, s => { s.needs = s.needs || []; if (!s.needs.some(n => n.accountId === p.accountId)) s.needs.push(p); })) }, "+"));
      const owner = b.owner
        ? el("button", { class: "chip", onclick: e => pickPerson(e.currentTarget, p => setBlock(i, s => (s.owner = p))) }, avatar(b.owner), b.owner.name)
        : el("button", { class: "chip ghost-chip", onclick: e => pickPerson(e.currentTarget, p => setBlock(i, s => (s.owner = p))) }, "Assign");
      const date = el("input", { type: "date", value: b.by || "", onchange: e => setBlock(i, s => { if (e.target.value) s.by = e.target.value; else delete s.by; }) });
      return el("div", { class: "brow" }, el("span", { class: "txt", title: b.text, text: b.text }), needs, el("div", {}, owner), date);
    }));
  }
  function setBlock(i, fn) { const s = W.clean(S.mine); if (!s.block[i]) return; fn(s.block[i]); changed(W.clean(s)); }

  /** A person's initials on their colour, as Crew draws people (colours from Theme.cs, light or dark). */
  function avatar(p, big) {
    const dark = !/light/.test(getComputedStyle(document.documentElement).colorScheme || "");
    const list = dark ? P.projDark : P.projLight;
    const c = list[W.hue(p.accountId || p.name) % list.length];
    return el("span", { class: "av" + (big ? " lg" : ""), style: `background:color-mix(in srgb, ${c} 18%, transparent);color:${c}` }, W.initials(p.name));
  }

  // ---------------------------------------------------------------- the deck: Jira picks on the right

  const picks = new Map(); // key -> button
  function buildJira() {
    const list = $("jiraList");
    picks.clear();
    $("jiraSub").textContent = `Your issues, ${weekLabel()}`;
    if (!S.myWeek) { list.replaceChildren(el("div", { class: "empty", text: "Jira didn't answer. Your slide still works by hand." })); aiLine(); $("btnRedo").disabled = true; return; }
    const g = S.myWeek.groups;
    const groups = [["Done", "done", g.done], ["Next", "next", g.next], ["Blocked", "block", g.block], ["Also touched", "done", g.also]];
    list.replaceChildren(...groups.flatMap(([title, section, items]) => [
      el("div", { class: "grp" }, title, el("span", { class: "n", text: String(items.length) })),
      ...(items.length ? items.map(i => {
        const b = el("button", { class: "pick", title: `${i.key} · ${i.status}\n${i.summary}`, onclick: () => changed(W.tick(S.mine, section, i, !W.onSlide(S.mine, i.key))) },
          el("span", { class: "box" }, checkSvg()), el("span", { class: "key", text: i.key.replace(/^.*-/, "") }), el("span", { class: "ttl", text: i.summary }));
        picks.set(i.key, b);
        return b;
      }) : [el("div", { class: "empty", text: "None" })]),
    ]));
    syncJira();
    aiLine();
    $("btnRedo").disabled = false;
  }
  function syncJira() { for (const [k, b] of picks) b.classList.toggle("on", W.onSlide(S.mine, k)); }
  function checkSvg() {
    const s = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    s.setAttribute("width", "10"); s.setAttribute("height", "10"); s.setAttribute("viewBox", "0 0 10 10");
    s.innerHTML = '<path d="M1.5 5.2 4 7.5 8.5 2.5" fill="none" stroke="var(--on-acc)" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/>';
    return s;
  }

  // ---------------------------------------------------------------- Ready, reminders

  function updateReady() {
    const b = $("btnReady");
    b.disabled = !S.mine;
    const r = !!(S.mine && S.mine.ready);
    b.textContent = r ? "Ready ✓" : "Ready";
    b.classList.toggle("primary", !r);
    b.classList.toggle("on", r);
    $("btnExport").disabled = !S.wk;
    $("btnPlay").disabled = !S.wk;
  }
  async function remind() {
    if (!S.wk || !S.mine) return;
    const id = `ready-${S.wk.key}`;
    const at = new Date(S.wk.at); at.setDate(at.getDate() - 1); at.setHours(18, 0, 0, 0);
    try {
      if (S.team.remind && !S.mine.ready && at.getTime() > now())
        await crew.reminders.set(id, { at: at.getTime(), title: "Weekly Standup", text: "Your slide isn't Ready yet." });
      else await crew.reminders.remove(id);
    } catch { /* reminders are a nicety */ }
  }

  // ---------------------------------------------------------------- Team tab

  const rows = new Map(); // accountId -> {row, role, grp, dot, state, when}
  let dragId = null;
  function renderTeam() {
    if (!S.wk) return;
    const box = $("peopleRows");
    const people = W.ordered(S.people, S.team.order);
    for (const p of people) {
      let r = rows.get(p.accountId);
      if (!r) {
        const role = el("select", { onchange: e => setTeam(t => (t.roles[p.accountId] = e.target.value)) }, ...ROLES.map(x => el("option", { value: x, text: x })));
        const grp = el("button", { class: "grp-btn", onclick: () => setTeam(t => { t.qa = t.qa.includes(p.accountId) ? t.qa.filter(x => x !== p.accountId) : [...t.qa, p.accountId]; }) }, "QA Team");
        const dot = el("span", { class: "dot" }), state = el("span"), when = el("span", { class: "muted" });
        const row = el("div", { class: "prow", draggable: "true" },
          el("span", { class: "grip", "aria-hidden": "true" }, gripSvg()),
          el("span", { class: "who" }, avatar(p, true), el("span", { text: p.name })),
          role, el("span", {}, grp), el("span", { class: "state" }, dot, state), when);
        row.addEventListener("dragstart", e => { dragId = p.accountId; e.dataTransfer.effectAllowed = "move"; });
        row.addEventListener("dragover", e => { if (dragId && dragId !== p.accountId) { e.preventDefault(); row.classList.add("drop"); } });
        row.addEventListener("dragleave", () => row.classList.remove("drop"));
        row.addEventListener("drop", e => {
          e.preventDefault(); row.classList.remove("drop");
          const from = dragId; dragId = null;
          if (!from || from === p.accountId) return;
          const ids = W.ordered(S.people, S.team.order).map(x => x.accountId).filter(x => x !== from);
          ids.splice(ids.indexOf(p.accountId), 0, from);
          setTeam(t => (t.order = ids));
        });
        r = { row, role, grp, dot, state, when };
        rows.set(p.accountId, r);
      }
      box.append(r.row); // in order, moved not rebuilt
      updateTeamRow(p.accountId);
    }
    // meeting
    $("mDay").value = String(S.team.day);
    $("mTime").value = S.team.time;
    $("mTask").textContent = S.task || "";
    $("remind").setAttribute("aria-checked", String(S.team.remind));
    $("chatPick").textContent = S.team.chat ? S.team.chat.name || "A chat" : "Pick a chat";
    drawThemes();
    updateCounts();
  }
  function updateTeamRow(id) {
    const r = rows.get(id);
    if (!r) return;
    r.role.value = roleOf(id);
    r.grp.classList.toggle("on", isQa(id));
    r.grp.textContent = isQa(id) ? "QA Team" : "Own slide";
    const s = S.slides.get(id);
    const [label, cls] = s ? (s.ready ? ["Ready", "ok"] : W.editingNow(s, now()) ? ["Editing now", "info"] : ["Started", ""]) : S.drafts.has(id) ? ["Draft from Jira", ""] : ["Not started", ""];
    r.dot.className = `dot ${cls}`;
    r.state.textContent = label;
    r.when.textContent = s ? W.ago(s.editedAt, now()) : "—";
    updateCounts();
  }
  function updateCounts() {
    const n = S.people.length, ready = S.people.filter(p => (S.slides.get(p.accountId) || {}).ready);
    $("readyCount").textContent = `${ready.length} of ${n} ready`;
    $("readyBar").style.width = `${n ? (ready.length / n) * 100 : 0}%`;
    const not = S.people.filter(p => !S.slides.has(p.accountId)).map(p => p.name);
    $("notStarted").textContent = not.length ? `Not started: ${not.slice(0, 4).join(", ")}${not.length > 4 ? ` and ${not.length - 4} more` : ""}` : "Everyone has started";
  }
  function drawThemes() {
    const box = $("themes");
    if (box.childElementCount !== P.names.length) box.replaceChildren(...P.names.map(n => {
      const t = P.get(n);
      return el("button", { class: "theme", "data-theme": n, onclick: () => setTeam(x => (x.theme = n)) },
        el("span", { class: "sw", style: `background:${t.Page}` }, el("b", { style: `background:${t.Accent}` }), el("i", { style: `left:5px;background:${t.Card}` }), el("i", { style: `left:28px;background:${t.Card}` })),
        el("span", { class: "nm", text: n }), el("span", { class: "dk", text: t.dark ? "Dark" : "Light" }));
    }));
    for (const b of box.children) b.classList.toggle("sel", b.dataset.theme === S.team.theme);
  }
  function gripSvg() {
    const s = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    s.setAttribute("width", "10"); s.setAttribute("height", "16");
    s.innerHTML = [0, 6, 12].flatMap(y => [`<circle cx="2" cy="${y + 2}" r="1.6" fill="currentColor"/>`, `<circle cx="8" cy="${y + 2}" r="1.6" fill="currentColor"/>`]).join("");
    return s;
  }

  // ---------------------------------------------------------------- export

  let exporting = false;
  async function everyone() {
    const missing = S.people.filter(p => !S.slides.has(p.accountId) && !S.drafts.has(p.accountId));
    if (missing.length) { toast(`Reading ${missing.length} more ${missing.length > 1 ? "people's" : "person's"} Jira issues…`); await draftOthers(); }
  }
  async function exportDeck(kind) {
    if (exporting || !S.wk) return;
    exporting = true;
    $("exportMenu").hidden = true;
    try {
      await everyone();
      const base = `Weekly Standup ${S.wk.key}`;
      const file = kind === "pdf" ? `${base}.pdf` : `${base}.pptx`;
      const data = kind === "pdf" ? pdfData() : await pptxData();
      await crew.files.save(file, data);
      await crew.files.export(file);
      toast(`Saved ${file} to Downloads`);
    } catch (e) { toast(`Couldn't export: ${errText(e)}`, true); }
    exporting = false;
  }
  async function pptxData() {
    const pres = new window.PptxGenJS();
    pres.layout = "LAYOUT_WIDE";
    pres.title = `Weekly Standup ${W.dayLabel(S.wk.at, true)}`;
    const t = theme(), all = pages();
    for (const pg of all) {
      const slide = pres.addSlide();
      slide.background = { color: t.Page.replace("#", "") };
      R.pptxSlide(pres, slide, shapes(pg, all, { theme: t }));
    }
    const b64 = await pres.write({ outputType: "base64" });
    return "data:application/vnd.openxmlformats-officedocument.presentationml.presentation;base64," + b64;
  }
  function pdfData() {
    const { jsPDF } = window.jspdf;
    const doc = new jsPDF({ orientation: "landscape", unit: "pt", format: [L.WIDTH, L.HEIGHT], compress: true });
    const m = R.pdfMeasure(doc), t = theme(), all = pages();
    all.forEach((pg, i) => { if (i) doc.addPage([L.WIDTH, L.HEIGHT], "landscape"); R.pdfSlide(doc, shapes(pg, all, { theme: t, measure: m })); });
    return doc.output("datauristring");
  }

  /** Share: the deck to my Crew folder in OneDrive, a link to it in the team's Teams chat. */
  async function share() {
    if (!S.team.chat) { toast("Pick the team's Teams chat first", true); return; }
    if (exporting) return;
    exporting = true;
    try {
      const st = await crew.cloud.status();
      if (!st || !st.ready) throw new Error((st && st.error) || "Allow OneDrive storage in Crew's Settings → Microsoft first");
      await everyone();
      const name = `Weekly Standup ${S.wk.key}.pptx`;
      await crew.cloud.save(name, await pptxData());
      // the folder Crew reports is "Apps/<app>/<widget's folder>"; Graph's approot is the "Apps/<app>" part
      const rel = String(st.folder || "").split("/").filter(Boolean).slice(2).concat(name).map(enc).join("/");
      const link = await crew.microsoft("POST", `/v1.0/me/drive/special/approot:/${rel}:/createLink`, { type: "view", scope: "organization" }, { scope: "files" });
      const url = link && link.body && link.body.link && link.body.link.webUrl;
      if (!url) throw new Error(graphError(link) || "OneDrive gave no link");
      const ready = S.people.filter(p => (S.slides.get(p.accountId) || {}).ready).length;
      const html = `<p>Weekly Standup, ${escHtml(W.dayLabel(S.wk.at))}: <a href="${escHtml(url)}">the deck</a> (${ready} of ${S.people.length} slides ready)</p>`;
      const sent = await crew.microsoft("POST", `/v1.0/chats/${enc(S.team.chat.id)}/messages`, { body: { contentType: "html", content: html } }, { scope: "chat" });
      if (sent.status >= 300) throw new Error(graphError(sent));
      toast(`Shared in ${S.team.chat.name || "the chat"}`);
    } catch (e) { toast(`Couldn't share: ${errText(e)}`, true); }
    exporting = false;
  }
  const graphError = r => r && r.body && r.body.error ? r.body.error.message || r.body.error.code : r ? `Microsoft answered ${r.status}` : "";
  const escHtml = s => String(s).replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);

  // ---------------------------------------------------------------- pickers (people, chats)

  let pickDone = null;
  function openPicker(anchor, load, onPick, placeholder) {
    const pk = $("picker"), input = $("pickerSearch"), list = $("pickerList");
    const r = anchor.getBoundingClientRect();
    pk.style.left = `${Math.min(r.left, innerWidth - 290)}px`;
    pk.style.top = `${Math.min(r.bottom + 4, innerHeight - 330)}px`;
    pk.hidden = false;
    input.value = ""; input.placeholder = placeholder || "Search";
    let seq = 0;
    const fill = async () => {
      const my = ++seq;
      let items = [];
      try { items = await load(input.value.trim()); } catch (e) { closePicker(); toast(errText(e), true); return; }
      if (my !== seq) return;
      list.replaceChildren(...items.map(it => it.group ? el("div", { class: "grp-l", text: it.group })
        : el("button", { onclick: () => { closePicker(); onPick(it.value); } }, it.icon || null, el("span", { text: it.label }))));
    };
    input.oninput = () => { clearTimeout(input._t); input._t = setTimeout(fill, 200); };
    input.onkeydown = e => { if (e.key === "Escape") closePicker(); if (e.key === "Enter") { const b = list.querySelector("button"); if (b) b.click(); } };
    pickDone = e => { if (!pk.contains(e.target) && e.target !== anchor) closePicker(); };
    setTimeout(() => document.addEventListener("pointerdown", pickDone), 0);
    fill();
    input.focus();
  }
  function closePicker() { $("picker").hidden = true; if (pickDone) document.removeEventListener("pointerdown", pickDone); pickDone = null; }

  function pickPerson(anchor, onPick) {
    openPicker(anchor, async q => {
      const team = S.people.filter(p => !q || p.name.toLowerCase().includes(q.toLowerCase()));
      const out = [{ group: "Team" }, ...team.map(p => ({ label: p.name, value: { accountId: p.accountId, name: p.name }, icon: avatar(p) }))];
      if (q.length >= 2) {
        try {
          const r = await jira("GET", `/rest/api/3/user/search?maxResults=8&query=${enc(q)}`);
          const more = (Array.isArray(r.body) ? r.body : []).filter(u => u.accountType === "atlassian" && !team.some(p => p.accountId === u.accountId));
          if (more.length) out.push({ group: "Jira" }, ...more.map(u => ({ label: u.displayName, value: { accountId: u.accountId, name: u.displayName }, icon: avatar({ accountId: u.accountId, name: u.displayName }) })));
        } catch { /* team only */ }
      }
      return out;
    }, onPick, "Search people");
  }

  let chats = null;
  function pickChat(anchor) {
    openPicker(anchor, async q => {
      if (!chats) {
        const r = await crew.microsoft("GET", "/v1.0/me/chats?$top=50&$expand=members&$orderby=lastMessagePreview/createdDateTime desc", null, { scope: "chat" });
        if (r.status >= 300) { toast(`Teams: ${graphError(r)}`, true); return []; }
        chats = (r.body.value || []).map(c => ({ id: c.id, name: c.topic || (c.members || []).map(m => m.displayName).filter(n => n && n !== S.me.name).slice(0, 4).join(", ") || "Chat" }));
      }
      return chats.filter(c => !q || c.name.toLowerCase().includes(q.toLowerCase())).map(c => ({ label: c.name, value: c }));
    }, c => setTeam(t => (t.chat = { id: c.id, name: c.name })), "Search chats");
  }

  // ---------------------------------------------------------------- setup: the meeting task

  /** The team's task, found by its label; quiet: only when there's exactly one. */
  async function findTask(quiet) {
    const found = (await search('labels = "crew-standup" ORDER BY created DESC', "summary,project", 10)) || [];
    if (quiet) return found.length === 1 ? found[0].key : null;
    return found;
  }
  async function showSetup() {
    show("setup");
    const found = await findTask(false).catch(() => []);
    $("found").replaceChildren(...(found.length ? found.map(i => el("button", { class: "btn", onclick: () => useTask(i.key) }, `${i.key} · ${i.fields.summary}`)) : [el("div", { class: "sub", text: "No standup task found yet." })]));
    try {
      const projects = await crew.jiraProjects();
      $("taskProject").replaceChildren(...projects.map(p => el("option", { value: p.key, text: p.name && p.name !== p.key ? `${p.name} (${p.key})` : p.key })));
    } catch { /* type a key instead */ }
  }
  async function useTask(key) {
    key = String(key || "").trim().toUpperCase();
    if (!/^[A-Z][A-Z0-9_]*-\d+$/.test(key)) { toast("That isn't a Jira key", true); return; }
    const r = await jira("GET", `/rest/api/3/issue/${enc(key)}?fields=summary`);
    if (r.status >= 300) { toast(`Can't open ${key}: ${jiraError(r)}`, true); return; }
    S.task = key;
    await crew.storage.set("task", key);
    S.slides.clear(); S.drafts.clear();
    await openTask();
  }
  async function createTask() {
    const project = $("taskProject").value;
    if (!project) { toast("Pick a project", true); return; }
    try {
      const types = await jira("GET", `/rest/api/3/issue/createmeta/${enc(project)}/issuetypes`);
      const list = (types.body && (types.body.issueTypes || types.body.values)) || [];
      const type = list.find(t => /^task$/i.test(t.name)) || list.find(t => !t.subtask);
      if (!type) throw new Error("no issue type to use");
      const r = await jira("POST", "/rest/api/3/issue", { fields: { project: { key: project }, summary: "Weekly Standup", issuetype: { id: type.id }, labels: ["crew-standup"] } });
      if (r.status >= 300) throw new Error(jiraError(r));
      await useTask(r.body.key);
      toast(`Made ${r.body.key}. Teammates find it by itself the first time they open the widget.`);
    } catch (e) { toast(`Couldn't make the task: ${errText(e)}`, true); }
  }

  // ---------------------------------------------------------------- wiring

  function show(view) {
    for (const v of ["mine", "deck", "team", "setup", "loading"]) $(v).hidden = v !== view;
    if (view === "mine" || view === "deck" || view === "team") {
      S.view = view;
      for (const b of document.querySelectorAll(".tabs button")) b.setAttribute("aria-selected", String(b.dataset.view === view));
    }
    document.querySelector(".tabs").style.visibility = view === "setup" ? "hidden" : "";
  }

  function bindStatic() {
    for (const b of document.querySelectorAll(".tabs button")) b.addEventListener("click", () => { if (S.wk) { closeEditor(true); show(b.dataset.view); } });
    $("btnReady").addEventListener("click", () => { const s = W.clean(S.mine); s.ready = !s.ready; S.mine = s; changed(s); save(true); updateReady(); remind(); });
    $("btnExport").addEventListener("click", e => { e.stopPropagation(); $("exportMenu").hidden = !$("exportMenu").hidden; });
    document.addEventListener("click", () => ($("exportMenu").hidden = true));
    for (const b of document.querySelectorAll("[data-export]")) b.addEventListener("click", () => exportDeck(b.dataset.export));
    $("btnShare").addEventListener("click", share);
    $("btnPlay").addEventListener("click", startPlay);
    $("playPrev").addEventListener("click", () => stepPlay(-1));
    $("playNext").addEventListener("click", () => stepPlay(1));
    $("playExit").addEventListener("click", stopPlay);
    $("playStage").addEventListener("click", () => stepPlay(1));
    document.addEventListener("keydown", e => {
      if (playAt == null) return;
      const k = e.key;
      if (k === "ArrowRight" || k === "PageDown" || k === " " || k === "Enter") stepPlay(1);
      else if (k === "ArrowLeft" || k === "PageUp" || k === "Backspace") stepPlay(-1);
      else if (k === "Home") stepPlay(-1e3);
      else if (k === "End") stepPlay(1e3);
      else if (k === "Escape") stopPlay();
      else return;
      e.preventDefault();
    });
    document.addEventListener("fullscreenchange", () => { if (!document.fullscreenElement) stopPlay(); });
    $("btnRedo").addEventListener("click", async () => { if (S.myWeek && await aiFill(S.myWeek, true)) changed(S.mine); });
    const stage = $("stage");
    stage.addEventListener("pointerdown", stageDown);
    stage.addEventListener("pointermove", stageMove);
    stage.addEventListener("pointerup", stageUp);
    stage.addEventListener("pointercancel", () => { drag = null; $("dragGhost").hidden = true; stage.classList.remove("dragging"); });
    const ed = $("editor");
    ed.addEventListener("input", autoSize);
    ed.addEventListener("keydown", e => { if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); closeEditor(true); } else if (e.key === "Escape") closeEditor(false); });
    ed.addEventListener("blur", () => closeEditor(true));
    window.addEventListener("resize", () => closeEditor(true));
    $("mDay").replaceChildren(...["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"].map((d, i) => el("option", { value: String(i), text: d })));
    $("mDay").addEventListener("change", e => setTeam(t => (t.day = +e.target.value)));
    $("mTime").addEventListener("change", e => { if (/^\d{1,2}:\d{2}$/.test(e.target.value)) setTeam(t => (t.time = e.target.value)); });
    $("mTask").addEventListener("click", () => S.task && crew.openIssue(S.task));
    $("mTaskChange").addEventListener("click", showSetup);
    $("remind").addEventListener("click", () => setTeam(t => (t.remind = !t.remind)));
    $("chatPick").addEventListener("click", e => pickChat(e.currentTarget));
    $("useKey").addEventListener("click", () => useTask($("taskKey").value));
    $("taskKey").addEventListener("keydown", e => { if (e.key === "Enter") useTask($("taskKey").value); });
    $("createTask").addEventListener("click", createTask);
    crew.on("shown", () => { S.shown = true; });
    crew.on("hidden", () => { S.shown = false; closeEditor(true); });
    // leave nothing unsaved
    window.addEventListener("beforeunload", () => { if (saveTimer) { clearTimeout(saveTimer); writeMine(); } });
  }

  if (window.crew) start();
  else document.addEventListener("DOMContentLoaded", () => toast("Open this in Crew", true));
})();
