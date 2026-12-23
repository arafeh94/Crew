// The SQL package's page: the .sql file's database (its run configuration's, else the repository's used last). Its
// tables on the left; Data, a page of a table's rows to read and edit (changes wait for Review → Apply, which runs them
// in one transaction); Structure, a table's columns, keys and links; UML, the database as a diagram (drag, zoom, save).
// Crew holds the connection: this page asks through CrewHandler.sql and never sees the password. Each table's row in
// the list and each grid row is built once and kept; a filter only hides and shows them.
"use strict";
(function () {
  const H = CrewHandler;
  const $ = (id) => document.getElementById(id);
  const esc = H.esc;
  const PAGE = 200;

  let info = null;        // the database: {connected, name, engine, database, environment, readOnly, prod}
  let schema = null;      // {engine, tables, keys}
  let tables = [];        // schema.tables, sorted
  let current = null;     // the table on screen
  let tab = "data";
  let loadedFor = "";     // the file the page loaded for
  const rowsEl = new Map(); // table key → its element in the list
  const byKey = new Map();  // table key → the table
  const T = CrewSqlTables;
  let picked = { keys: new Set(), anchor: null }; // the tables the menu acts on (Ctrl/Shift+click picks several)

  // ---------------------------------------------------------------- start

  async function start(refresh) {
    show("loading");
    try {
      info = await H.sql("info");
    } catch (err) {
      info = { connected: false };
      $("noneWhy").textContent = err.message;
    }
    if (!info || !info.connected) { show("none"); return; }
    try { await loadSchema(refresh); }
    finally { if (pendingTab && info.connected) { const p = pendingTab; pendingTab = null; setTab(p); } }
  }

  async function loadSchema(refresh) {
    $("noneWhy").textContent = "Pick one to see its tables.";
    showDb();
    try {
      schema = await H.sql("schema", { refresh });
    } catch (err) {
      H.toast(err.message, true);
      schema = { tables: [], keys: [] };
    }
    tables = (schema.tables || []).slice().sort((a, b) => (a.schema || "").localeCompare(b.schema || "") || a.name.localeCompare(b.name));
    buildList();
    show("main");
    const wanted = current && find(current.schema, current.name);
    // The table the file is about, else the first one: Data is never empty while the database has tables.
    pick(wanted || guessTable() || tables[0] || null, { keepPage: !!wanted });
    if (tab === "uml") drawUml();
  }

  function show(what) {
    $("loading").hidden = what !== "loading";
    $("none").hidden = what !== "none";
    $("main").hidden = what !== "main";
    for (const id of ["refresh", "tabData", "tabStructure", "tabUml"]) $(id).disabled = what !== "main";
    $("db").hidden = what !== "main";
  }

  function showDb() {
    const env = String(info.environment || "").toLowerCase();
    $("db").className = env === "prod" ? "prod" : env === "staging" ? "staging" : "";
    $("dbName").textContent = info.name || info.database;
    $("dbMeta").textContent = `${engineName(info.engine)} · ${info.database}`;
    const tag = $("dbTag");
    tag.hidden = !(info.prod || info.readOnly);
    tag.textContent = info.prod ? "Prod" : "Read only";
    tag.className = "tag" + (info.prod ? " prod" : "");
    $("addRow").disabled = !!info.readOnly;
  }

  const engineName = (e) => ({ PostgreSql: "PostgreSQL", MySql: "MySQL", SqlServer: "SQL Server", Sqlite: "SQLite" })[e] || e || "";
  const keyOf = (t) => `${t.schema || ""}.${t.name}`;
  const find = (s, n) => tables.find((t) => (t.schema || "") === (s || "") && t.name === n) || tables.find((t) => t.name === n) || null;
  const lower = (s) => String(s).toLowerCase();

  /** The table the file is about: the first one its text reads, writes or makes that the database has. */
  function guessTable() {
    const text = (H.file && H.file.text) || "";
    const re = /\b(?:from|join|update|into|table)\s+((?:["`\[]?[\w$]+["`\]]?\.)?["`\[]?[\w$]+["`\]]?)/gi;
    let m;
    while ((m = re.exec(text))) {
      const parts = m[1].split(".").map((p) => p.replace(/^["`\[]|["`\]]$/g, ""));
      const t = tables.find((x) => lower(x.name) === lower(parts[parts.length - 1]) && (parts.length < 2 || lower(x.schema) === lower(parts[0])));
      if (t) return t;
    }
    return null;
  }

  // ---------------------------------------------------------------- the list of tables

  /**
   * The list, one element per table kept by its key: read again (a refresh, a table duplicated or dropped), a kept row
   * only has its count changed, a new table gets a row of its own, a gone one leaves, and the rest are put in order.
   */
  function buildList() {
    const list = $("list");
    const old = new Map(rowsEl);
    rowsEl.clear();
    byKey.clear();
    const nodes = [];
    const schemas = new Set(tables.map((t) => t.schema || ""));
    let last = null;
    for (const t of tables) {
      if (schemas.size > 1 && t.schema !== last) {
        const g = document.createElement("div");
        g.className = "group";
        g.textContent = t.schema || "default";
        g.dataset.schema = t.schema || "";
        nodes.push(g);
        last = t.schema;
      }
      const key = keyOf(t);
      const cols = String((t.detail && t.detail.length) || (t.columns || []).length);
      let el = old.get(key);
      if (el && el.classList.contains("view") === !!t.view) {
        const c = el.querySelector(".c");
        if (c.textContent !== cols) c.textContent = cols;
      } else {
        el = document.createElement("div");
        el.className = "t" + (t.view ? " view" : "");
        el.setAttribute("role", "option");
        el.tabIndex = -1;
        el.dataset.key = key;
        el.innerHTML = `<span class="crew-ico" aria-hidden="true">${t.view ? "&#xE8A1;" : "&#xEE94;"}</span><span class="n">${esc(t.name)}</span><span class="c">${cols}</span>`;
      }
      nodes.push(el);
      rowsEl.set(key, el);
      byKey.set(key, t);
    }
    if (!tables.length) list.innerHTML = `<div class="crew-empty"><p class="crew-empty-title">No tables</p></div>`;
    else list.replaceChildren(...nodes);
    picked.keys = new Set([...picked.keys].filter((k) => byKey.has(k)));
    paintPicked();
    filterList();
  }

  const rowOf = (e) => e.target.closest && e.target.closest("#list .t");
  $("list").addEventListener("click", (e) => {
    const el = rowOf(e);
    if (!el || el.querySelector(".rn")) return;
    const key = el.dataset.key;
    if (e.ctrlKey || e.metaKey || e.shiftKey) {
      picked = T.pick(picked, key, { ctrl: e.ctrlKey || e.metaKey, shift: e.shiftKey }, shownKeys());
      paintPicked();
      return;
    }
    pick(byKey.get(key));
  });
  $("list").addEventListener("dblclick", (e) => {
    const el = rowOf(e);
    if (!el || e.ctrlKey || e.shiftKey || el.querySelector(".rn")) return;
    pick(byKey.get(el.dataset.key));
    setTab("data");
  });
  $("list").addEventListener("contextmenu", (e) => {
    const el = rowOf(e);
    if (!el) return;
    e.preventDefault();
    if (!picked.keys.has(el.dataset.key)) { picked = T.pick(null, el.dataset.key, {}, []); paintPicked(); }
    openMenu(e.clientX, e.clientY);
  });
  $("list").addEventListener("keydown", (e) => {
    const el = rowOf(e);
    if (!el || e.target.closest(".rn")) return;
    if (e.key === "ContextMenu" || (e.key === "F10" && e.shiftKey)) {
      e.preventDefault();
      if (!picked.keys.has(el.dataset.key)) { picked = T.pick(null, el.dataset.key, {}, []); paintPicked(); }
      const r = el.getBoundingClientRect();
      openMenu(r.left + 24, r.bottom);
    } else if (e.key === "F2" && picked.keys.size === 1) {
      e.preventDefault();
      e.stopPropagation();
      act("rename");
    }
  });

  /** The keys as the list shows them now (filtered): Shift+click's range runs over these. */
  const shownKeys = () => tables.filter((t) => !rowsEl.get(keyOf(t)).hidden).map(keyOf);

  /** The tables the menu is for, tinted (the table on screen alone is marked already). */
  function paintPicked() {
    const shown = current ? keyOf(current) : null;
    const onlyShown = picked.keys.size === 1 && picked.keys.has(shown);
    for (const [k, el] of rowsEl) el.classList.toggle("sel", !onlyShown && picked.keys.has(k));
  }

  function matches(t, q) {
    return !q || lower(t.name).includes(q) || lower(`${t.schema}.${t.name}`).includes(q);
  }

  function filterList() {
    const q = lower($("q").value.trim());
    const shownSchemas = new Set();
    for (const t of tables) {
      const on = matches(t, q);
      rowsEl.get(keyOf(t)).hidden = !on;
      if (on) shownSchemas.add(t.schema || "");
    }
    for (const g of $("list").querySelectorAll(".group")) g.hidden = !shownSchemas.has(g.dataset.schema);
  }
  let umlFilterTimer = 0;
  $("q").addEventListener("input", () => {
    filterList();
    clearTimeout(umlFilterTimer);
    if (tab === "uml") umlFilterTimer = setTimeout(drawUml, 250);
  });
  $("q").addEventListener("keydown", (e) => {
    if (e.key !== "Enter") return;
    const q = lower($("q").value.trim());
    const first = tables.find((t) => matches(t, q));
    if (first) pick(first);
  });

  function pick(t, opts) {
    if (t !== current && grid && grid.count()) {
      H.toast("Apply or discard the changes first.", true);
      return;
    }
    const was = current;
    current = t;
    if (t) { picked = T.pick(null, keyOf(t), {}, []); paintPicked(); }
    for (const [k, el] of rowsEl) el.classList.toggle("on", !!t && k === keyOf(t));
    if (t) rowsEl.get(keyOf(t))?.scrollIntoView({ block: "nearest" });
    if (t !== was || !(opts && opts.keepPage)) { page = { offset: 0, order: [], desc: false, where: "" }; $("where").value = ""; }
    if (tab === "data") loadRows();
    if (tab === "structure") drawStructure();
    if (tab === "uml") focusUml(t);
  }

  // ---------------------------------------------------------------- the tables' menu

  const menuEl = $("tmenu");
  const pickedTables = () => [...picked.keys].map((k) => byKey.get(k)).filter(Boolean);

  /** The menu for the tables picked, at the pointer (kept inside the page). */
  function openMenu(x, y) {
    const list = pickedTables();
    if (!list.length) return;
    const head = list.length > 1 ? `<div class="mh">${list.length} tables</div>` : "";
    menuEl.innerHTML = head + T.menu(list, info).map((it) => {
      if (it === "-") return `<div class="ml" role="separator"></div>`;
      const ico = `<span class="crew-ico" aria-hidden="true">${it.icon}</span>`;
      if (it.formats) {
        return `<div class="mi fm" role="none">${ico}<span class="l">${esc(it.label)}</span><span class="fmts">`
          + it.formats.map((f) => `<button type="button" role="menuitem" data-id="export" data-fmt="${f}">${f.toUpperCase()}</button>`).join("") + `</span></div>`;
      }
      return `<button type="button" class="mi${it.danger ? " danger" : ""}" role="menuitem" data-id="${it.id}"${it.disabled ? " disabled" : ""}>`
        + `${ico}<span class="l">${esc(it.label)}</span>${it.id === "rename" ? `<span class="k">F2</span>` : ""}</button>`;
    }).join("");
    place(x, y);
  }

  function place(x, y) {
    menuEl.hidden = false;
    menuEl.style.left = "0px";
    menuEl.style.top = "0px";
    const r = menuEl.getBoundingClientRect();
    menuEl.style.left = Math.max(4, Math.min(x, innerWidth - r.width - 4)) + "px";
    menuEl.style.top = Math.max(4, Math.min(y, innerHeight - r.height - 4)) + "px";
    menuEl.dataset.x = x;
    menuEl.dataset.y = y;
    (menuEl.querySelector("button:not([disabled])") || menuEl).focus();
  }

  function closeMenu() {
    if (menuEl.hidden) return;
    menuEl.hidden = true;
    menuEl.innerHTML = "";
    const on = rowsEl.get([...picked.keys][0]);
    if (on && document.activeElement === document.body) on.focus();
  }

  menuEl.addEventListener("click", (e) => {
    const b = e.target.closest("button");
    if (!b || b.disabled) return;
    if (b.dataset.confirm) { const run = menuEl._run; closeMenu(); if (run) run(); return; }
    if (b.dataset.keep !== undefined) { closeMenu(); return; }
    act(b.dataset.id, b.dataset.fmt);
  });
  menuEl.addEventListener("keydown", (e) => {
    const items = [...menuEl.querySelectorAll("button:not([disabled])")];
    const i = items.indexOf(document.activeElement);
    if (e.key === "Escape") { e.preventDefault(); closeMenu(); }
    else if (e.key === "ArrowDown" || e.key === "ArrowUp") {
      e.preventDefault();
      const n = items.length;
      if (n) items[(i + (e.key === "ArrowDown" ? 1 : n - 1) + n) % n].focus();
    }
  });
  document.addEventListener("pointerdown", (e) => { if (!menuEl.hidden && !menuEl.contains(e.target)) closeMenu(); }, true);
  window.addEventListener("blur", closeMenu);
  $("list").addEventListener("scroll", closeMenu);

  /** The menu turned into its own confirm, where it was: the action's words, then it and Keep. */
  function confirmIn(c, run) {
    menuEl.innerHTML = `<div class="mc"><p>${esc(c.text)}</p>${c.note ? `<p class="note">${esc(c.note)}</p>` : ""}`
      + `<div class="btns"><button type="button" class="crew-btn ${c.danger ? "danger" : "primary"}" data-confirm="1">${esc(c.button)}</button>`
      + `<button type="button" class="crew-btn" data-keep>Keep</button></div></div>`;
    menuEl._run = run;
    place(+menuEl.dataset.x, +menuEl.dataset.y);
    menuEl.querySelector("[data-keep]").focus();
  }

  async function act(id, fmt) {
    const list = pickedTables();
    if (!list.length) return;
    const one = list[0];
    if (id === "data" || id === "structure") { closeMenu(); pick(one); setTab(id); return; }
    if (id === "copyName") { closeMenu(); copy(list.map((t) => t.name).join("\n"), list.length === 1 ? "Name copied." : `${list.length} names copied.`); return; }
    if (id === "copySelect") { closeMenu(); copy(T.selectSql(info.engine, one), "SELECT copied."); return; }
    if (id === "export") { closeMenu(); exportTables(list, fmt); return; }
    if (!guard()) { closeMenu(); return; }
    const go = () => (id === "rename" ? renameInRow(one) : change(id, list));
    const c = T.confirmOf(id, list, info);
    if (c) confirmIn(c, go);
    else { closeMenu(); go(); }
  }

  async function copy(text, done) {
    try {
      await navigator.clipboard.writeText(text);
      H.toast(done);
    } catch (err) {
      H.toast("Couldn't copy.", true);
    }
  }

  async function exportTables(list, format) {
    try {
      const r = await H.sql("export", { tables: list.map((t) => ({ schema: t.schema || "", name: t.name })), format });
      if (!r || !r.files) return; // the save was cancelled
      const rows = `${r.rows.toLocaleString()} ${r.rows === 1 ? "row" : "rows"}`;
      H.toast(r.files === 1 ? `Saved ${r.name} · ${rows}.` : `Saved ${r.files} files in ${r.name} · ${rows}.`);
    } catch (err) {
      H.toast(err.message, true);
    }
  }

  /** Duplicate, truncate or drop the tables picked (rename comes through its row's box); then the list is read again. */
  async function change(action, list, renamed) {
    const taken = new Set(tables.map((t) => t.name));
    const refs = list.map((t) => {
      const to = renamed || (action.startsWith("duplicate") ? T.freeName(taken, t.name) : undefined);
      if (to) taken.add(to);
      return { schema: t.schema || "", name: t.name, view: !!t.view, to };
    });
    try {
      const r = await H.sql("tables", { action, tables: refs, prod: !!info.prod });
      const s = T.summary(action, refs, r);
      H.toast(s.text, s.error);
      if (action === "rename" && r.done && current && keyOf(current) === keyOf(list[0])) current = { schema: list[0].schema, name: renamed };
      await loadSchema(true);
      if (action.startsWith("duplicate") && r.done) {
        const made = refs.map((x) => find(x.schema, x.to)).filter(Boolean);
        picked = { keys: new Set(made.map(keyOf)), anchor: made.length ? keyOf(made[0]) : null };
        paintPicked();
        rowsEl.get(picked.anchor)?.scrollIntoView({ block: "nearest" });
      }
    } catch (err) {
      H.toast(err.message, true);
    }
  }

  /** The table's name turned into a box in its row: Enter renames, Esc or leaving it keeps the name. */
  function renameInRow(t) {
    const el = rowsEl.get(keyOf(t));
    if (!el) return;
    const n = el.querySelector(".n");
    const box = document.createElement("input");
    box.className = "rn";
    box.value = t.name;
    box.spellcheck = false;
    box.setAttribute("aria-label", "New name");
    n.hidden = true;
    n.after(box);
    box.focus();
    box.select();
    let done = false;
    const end = (to) => {
      if (done) return;
      done = true;
      box.remove();
      n.hidden = false;
      el.focus();
      if (to && to !== t.name) change("rename", [t], to);
    };
    box.addEventListener("keydown", (e) => {
      e.stopPropagation();
      if (e.key === "Enter") { e.preventDefault(); end(box.value.trim()); }
      else if (e.key === "Escape") { e.preventDefault(); end(null); }
    });
    box.addEventListener("blur", () => end(null));
  }

  // ---------------------------------------------------------------- tabs

  for (const b of document.querySelectorAll(".seg button")) b.addEventListener("click", () => setTab(b.dataset.tab));

  let pendingTab = null; // a tab asked for (a command) before the database was read
  function setTab(name) {
    if (!info || !info.connected || !schema) { pendingTab = name; return; }
    tab = name;
    for (const b of document.querySelectorAll(".seg button")) b.setAttribute("aria-selected", String(b.dataset.tab === name));
    $("data").hidden = name !== "data";
    $("structure").hidden = name !== "structure";
    $("uml").hidden = name !== "uml";
    if (name === "data") loadRows();
    if (name === "structure") drawStructure();
    if (name === "uml") drawUml();
  }
  $("refresh").addEventListener("click", () => {
    if (grid && grid.count()) { H.toast("Apply or discard the changes first.", true); return; }
    start(true);
  });
  for (const id of ["choose", "chooseNone"]) $(id).addEventListener("click", () => H.sql("choose").catch((err) => H.toast(err.message, true)));

  // ---------------------------------------------------------------- Data

  let page = { offset: 0, order: [], desc: false, where: "" };
  let data = null;      // {columns, rows, more}
  let grid = null;      // CrewSqlGrid: the pending changes
  let colTypes = [];    // per column: {type, key, kind}
  let selected = -1;    // a read row picked (for Delete); new rows: "n<id>"
  let reading = 0;

  async function loadRows() {
    const t = current;
    $("pick").hidden = !!t;
    $("grid").hidden = !t;
    if (!t) { $("pageText").textContent = ""; setPending(); return; }
    if (grid && grid.count() && data && data.table === keyOf(t)) return; // keep the changes on screen
    const ask = ++reading;
    $("grid").querySelector("tbody").innerHTML = bones();
    const started = performance.now();
    try {
      const r = await H.sql("rows", { schema: t.schema || "", table: t.name, order: page.order, desc: page.desc, where: page.where, limit: PAGE, offset: page.offset });
      if (ask !== reading) return;
      data = { ...r, table: keyOf(t) };
      drawRows(t);
      H.timing(`sql rows ${t.name}: ${Math.round(performance.now() - started)} ms`);
    } catch (err) {
      if (ask !== reading) return;
      $("grid").querySelector("tbody").innerHTML = "";
      data = null;
      H.toast(err.message, true);
    }
  }

  function bones() {
    return Array.from({ length: 8 }, () => `<tr><td colspan="99"><div class="bone" style="width:${40 + Math.round(Math.random() * 50)}%"></div></td></tr>`).join("");
  }

  function linksFrom(t) {
    const out = new Map();
    for (const k of (schema && schema.keys) || []) if (lower(k.table) === lower(t.name)) out.set(lower(k.column), k);
    return out;
  }

  function drawRows(t) {
    const detail = t.detail || [];
    const fks = linksFrom(t);
    colTypes = data.columns.map((c) => {
      const d = detail.find((x) => x.name === c) || {};
      return { type: d.type || "", key: !!d.key, kind: CrewSqlGrid.kindOf(d.type), fk: fks.get(lower(c)) || null };
    });
    const key = detail.filter((c) => c.key).map((c) => c.name);
    grid = CrewSqlGrid.create(data.columns, data.rows, t.view ? [] : key);
    selected = -1;
    const head = $("grid").querySelector("thead");
    head.innerHTML = `<tr><th class="n">#</th>${data.columns.map((c, i) => {
      const ct = colTypes[i];
      const arrow = page.order[0] === c ? `<span class="arrow crew-ico" aria-hidden="true">${page.desc ? "&#xE70D;" : "&#xE70E;"}</span>` : "";
      return `<th class="col${ct.kind === "number" ? " num" : ""}" data-i="${i}"><div>${ct.key ? '<span class="pk">PK</span>' : ""}<span>${esc(c)}</span><span class="ty">${esc(ct.type)}</span>${arrow}</div></th>`;
    }).join("")}</tr>`;
    const body = $("grid").querySelector("tbody");
    const html = [];
    data.rows.forEach((row, r) => {
      html.push(`<tr data-r="${r}"><td class="n">${page.offset + r + 1}</td>${row.map((v, c) => cellHtml(v, c)).join("")}</tr>`);
    });
    body.innerHTML = html.join("");
    if (!data.rows.length) body.innerHTML = `<tr><td colspan="${data.columns.length + 1}" class="crew-muted" style="padding:16px">No rows</td></tr>`;
    const from = data.rows.length ? page.offset + 1 : 0;
    $("pageText").textContent = data.rows.length ? `Rows ${from}–${page.offset + data.rows.length}${data.more ? "+" : ""}` : "";
    $("prev").disabled = page.offset === 0;
    $("next").disabled = !data.more;
    $("addRow").disabled = !!info.readOnly || !!t.view;
    $("delRow").disabled = true;
    setPending();
  }

  function cellHtml(v, c, cls = "") {
    const ct = colTypes[c];
    const classes = [cls, ct.kind === "number" ? "num" : "", ct.fk && v !== null && v !== undefined ? "fk" : ""].filter(Boolean).join(" ");
    const inner = v === undefined ? '<span class="def">DEFAULT</span>' : v === null ? '<span class="null">NULL</span>' : esc(v.length > 400 ? v.slice(0, 400) + "…" : v);
    const go = ct.fk && v !== null && v !== undefined ? `<button class="go" aria-label="Open ${esc(ct.fk.refTable)}" data-hint="Open ${esc(ct.fk.refTable)}">&#xE8A7;</button>` : "";
    return `<td data-c="${c}"${classes ? ` class="${classes}"` : ""}>${inner}${go}</td>`;
  }

  // Sorting: a click on a column's head (again: the other way).
  $("grid").querySelector("thead").addEventListener("click", (e) => {
    const th = e.target.closest("th.col");
    if (!th || !data) return;
    if (grid && grid.count()) { H.toast("Apply or discard the changes first.", true); return; }
    const c = data.columns[+th.dataset.i];
    page.desc = page.order[0] === c ? !page.desc : false;
    page.order = [c];
    page.offset = 0;
    loadRows();
  });
  $("where").addEventListener("keydown", (e) => {
    if (e.key !== "Enter") return;
    if (grid && grid.count()) { H.toast("Apply or discard the changes first.", true); return; }
    page.where = $("where").value.trim();
    page.offset = 0;
    loadRows();
  });
  $("where").addEventListener("search", () => {
    if ($("where").value === "" && page.where) { page.where = ""; page.offset = 0; loadRows(); }
  });
  $("prev").addEventListener("click", () => { if (guard()) { page.offset = Math.max(0, page.offset - PAGE); loadRows(); } });
  $("next").addEventListener("click", () => { if (guard()) { page.offset += PAGE; loadRows(); } });
  function guard() {
    if (grid && grid.count()) { H.toast("Apply or discard the changes first.", true); return false; }
    return true;
  }

  const body = $("grid").querySelector("tbody");
  body.addEventListener("click", (e) => {
    const go = e.target.closest(".go");
    if (go) { followKey(go.closest("td")); return; }
    const tr = e.target.closest("tr[data-r], tr[data-new]");
    if (!tr) return;
    selectRow(tr);
  });
  body.addEventListener("dblclick", (e) => {
    const td = e.target.closest("td[data-c]");
    if (td) editCell(td);
  });
  document.addEventListener("keydown", (e) => {
    if (tab !== "data" || e.target.closest("input")) return;
    if (e.key === "Delete" && selected !== -1) { e.preventDefault(); deleteSelected(); }
    else if (e.key === "F2" && selected !== -1) {
      const tr = rowEl(selected);
      const td = tr && tr.querySelector("td[data-c]");
      if (td) { e.preventDefault(); editCell(td); }
    }
  });

  const rowEl = (sel) => (typeof sel === "string" ? body.querySelector(`tr[data-new="${sel.slice(1)}"]`) : body.querySelector(`tr[data-r="${sel}"]`));

  function selectRow(tr) {
    if (selected !== -1) rowEl(selected)?.classList.remove("sel");
    selected = tr.dataset.r !== undefined ? +tr.dataset.r : "n" + tr.dataset.new;
    tr.classList.add("sel");
    $("delRow").disabled = !!info.readOnly || !(grid.editable || typeof selected === "string");
    $("delRow").textContent = typeof selected === "number" && grid.isDeleted(selected) ? "Keep" : "Delete";
  }

  function why() {
    if (info.readOnly) return `${info.name} is read only.`;
    if (current && current.view) return "A view can't be edited here.";
    return "This table has no primary key: its rows can't be told apart.";
  }

  function editCell(td) {
    const tr = td.closest("tr");
    const c = +td.dataset.c;
    const isNew = tr.dataset.new !== undefined;
    const r = isNew ? +tr.dataset.new : +tr.dataset.r;
    if (info.readOnly || (!isNew && !grid.editable) || (!isNew && grid.isDeleted(r))) { H.toast(why(), true); return; }
    if (td.classList.contains("editing")) return;
    const now = isNew ? grid.added().find((a) => a.id === r).values[c] : grid.value(r, c);
    td.classList.add("editing");
    td.innerHTML = `<div class="cell"><input aria-label="${esc(data.columns[c])}" spellcheck="false"><button type="button" data-null>NULL</button></div>`;
    const input = td.querySelector("input");
    input.value = now == null ? "" : now;
    input.placeholder = now === null ? "NULL" : now === undefined ? "DEFAULT" : "";
    let value = now;
    input.addEventListener("input", () => { value = input.value; input.placeholder = ""; });
    td.querySelector("[data-null]").addEventListener("mousedown", (e) => { e.preventDefault(); value = null; done(true); });
    let finished = false;
    const done = (keep, move) => {
      if (finished) return;
      finished = true;
      if (keep) {
        if (isNew) grid.setNew(r, c, value);
        else grid.set(r, c, value);
      }
      const v = isNew ? grid.added().find((a) => a.id === r)?.values[c] : grid.value(r, c);
      td.outerHTML = cellHtml(v, c, !isNew && grid.isChanged(r, c) ? "changed" : "");
      setPending();
      if (move) {
        const next = tr.querySelector(`td[data-c="${c + move}"]`);
        if (next) editCell(next);
      }
    };
    input.addEventListener("keydown", (e) => {
      if (e.key === "Enter") { e.preventDefault(); done(true); }
      else if (e.key === "Escape") { e.preventDefault(); done(false); }
      else if (e.key === "Tab") { e.preventDefault(); done(true, e.shiftKey ? -1 : 1); }
      e.stopPropagation();
    });
    input.addEventListener("blur", () => done(true));
    input.focus();
    input.select();
  }

  $("addRow").addEventListener("click", () => {
    if (!data || !current) return;
    if (info.readOnly || current.view) { H.toast(why(), true); return; }
    const id = grid.add();
    const tr = document.createElement("tr");
    tr.className = "new";
    tr.dataset.new = String(id);
    tr.innerHTML = `<td class="n">+</td>${data.columns.map((_, c) => cellHtml(undefined, c)).join("")}`;
    const noRows = body.querySelector("tr:not([data-r]):not([data-new])");
    if (noRows) noRows.remove();
    body.append(tr);
    tr.scrollIntoView({ block: "nearest" });
    selectRow(tr);
    const first = tr.querySelector("td[data-c]");
    if (first) editCell(first);
    setPending();
  });

  $("delRow").addEventListener("click", deleteSelected);
  function deleteSelected() {
    if (selected === -1 || info.readOnly) return;
    if (typeof selected === "string") {
      grid.removeNew(+selected.slice(1));
      rowEl(selected)?.remove();
      selected = -1;
      $("delRow").disabled = true;
    } else {
      if (!grid.toggleDelete(selected)) { H.toast(why(), true); return; }
      const tr = rowEl(selected);
      tr.classList.toggle("gone", grid.isDeleted(selected));
      // A row kept again shows what was read (its changes were dropped when it was marked).
      for (const td of tr.querySelectorAll("td[data-c]")) td.outerHTML = cellHtml(grid.value(selected, +td.dataset.c), +td.dataset.c);
      $("delRow").textContent = grid.isDeleted(selected) ? "Keep" : "Delete";
    }
    setPending();
  }

  function setPending() {
    const n = grid ? grid.count() : 0;
    $("pending").hidden = n === 0;
    $("pendingCount").textContent = n === 1 ? "1 change" : `${n} changes`;
    if (n === 0) $("confirm").hidden = true;
  }

  $("discard").addEventListener("click", () => {
    grid.clear();
    setPending();
    drawRows(current);
  });

  $("review").addEventListener("click", async () => {
    try {
      const r = await H.sql("preview", { schema: current.schema || "", table: current.name, edits: grid.list() });
      $("confirmSql").textContent = r.sql.join("\n");
      const note = $("confirmNote");
      note.className = info.prod ? "prod" : "";
      note.textContent = info.prod ? `Runs on Prod · ${info.name}` : `Runs on ${info.name} in one transaction`;
      $("apply").className = "crew-btn " + (info.prod ? "danger" : "primary");
      $("confirm").hidden = false;
      $("apply").focus();
    } catch (err) {
      H.toast(err.message, true);
    }
  });
  $("cancel").addEventListener("click", () => { $("confirm").hidden = true; });
  $("apply").addEventListener("click", async () => {
    const btn = $("apply");
    btn.disabled = true;
    try {
      const n = grid.count();
      await H.sql("apply", { schema: current.schema || "", table: current.name, edits: grid.list(), prod: !!info.prod });
      grid.clear();
      $("confirm").hidden = true;
      H.toast(n === 1 ? "Saved 1 change." : `Saved ${n} changes.`);
      setPending();
      loadRows();
    } catch (err) {
      H.toast(err.message, true);
    } finally {
      btn.disabled = false;
    }
  });

  /** A foreign key's value followed: the table it points at, filtered to that row. */
  function followKey(td) {
    if (!td || !guard()) return;
    const tr = td.closest("tr");
    const c = +td.dataset.c;
    const fk = colTypes[c].fk;
    const v = tr.dataset.new !== undefined ? grid.added().find((a) => a.id === +tr.dataset.new)?.values[c] : grid.value(+tr.dataset.r, c);
    const t = find("", fk.refTable);
    if (!t) return;
    pick(t);
    page.where = CrewSqlGrid.whereEquals(info.engine, fk.refColumn, v);
    $("where").value = page.where;
    loadRows();
  }

  // ---------------------------------------------------------------- Structure

  function drawStructure() {
    const box = $("structureBody");
    const t = current;
    if (!t) { box.innerHTML = `<div class="crew-empty"><p class="crew-empty-title">Pick a table</p></div>`; return; }
    const fks = linksFrom(t);
    const refs = ((schema && schema.keys) || []).filter((k) => lower(k.refTable) === lower(t.name));
    const cols = t.detail && t.detail.length ? t.detail : (t.columns || []).map((c) => ({ name: c, type: "", nullable: true, key: false }));
    const link = (name, col) => `<a data-t="${esc(name)}">${esc(name)}</a>${col ? `.${esc(col)}` : ""}`;
    box.innerHTML = `
      <h2>${esc(t.name)}</h2>
      <p class="sub">${t.view ? "View" : "Table"}${t.schema ? ` · ${esc(t.schema)}` : ""} · ${cols.length} columns</p>
      <div class="actions"><button class="crew-btn" data-copy="select">Copy SELECT</button><button class="crew-btn" data-copy="insert">Copy INSERT</button></div>
      <h3>Columns</h3>
      <table class="crew-table"><thead><tr><th>Name</th><th>Type</th><th>Null</th><th>Key</th><th>Links to</th></tr></thead><tbody>
      ${cols.map((c) => {
        const fk = fks.get(lower(c.name));
        return `<tr><td>${esc(c.name)}</td><td>${esc(c.type)}</td><td>${c.nullable === false ? "NOT NULL" : '<span class="crew-muted">null</span>'}</td><td>${c.key ? "PK" : fk ? "FK" : ""}</td><td>${fk ? link(fk.refTable, fk.refColumn) : ""}</td></tr>`;
      }).join("")}
      </tbody></table>
      ${refs.length ? `<h3>Linked from</h3><table class="crew-table"><thead><tr><th>Table</th><th>Column</th><th>To</th></tr></thead><tbody>
        ${refs.map((k) => `<tr><td>${link(k.table)}</td><td>${esc(k.column)}</td><td>${esc(k.refColumn)}</td></tr>`).join("")}</tbody></table>` : ""}`;
  }
  $("structureBody").addEventListener("click", (e) => {
    const a = e.target.closest("a[data-t]");
    if (a) { const t = find("", a.dataset.t); if (t) pick(t); return; }
    const copy = e.target.closest("[data-copy]");
    if (!copy || !current) return;
    const cols = (current.detail && current.detail.length ? current.detail.map((c) => c.name) : current.columns || []);
    const q = (n) => quote(n);
    const name = (current.schema && !["public", "dbo", "main"].includes(current.schema) ? q(current.schema) + "." : "") + q(current.name);
    const text = copy.dataset.copy === "select"
      ? `SELECT ${cols.map(q).join(",\n       ")}\nFROM ${name};`
      : `INSERT INTO ${name} (${cols.map(q).join(", ")})\nVALUES (${cols.map(() => "?").join(", ")});`;
    navigator.clipboard.writeText(text).then(() => H.toast("Copied."), () => H.toast("Couldn't copy.", true));
  });

  function quote(n) {
    if (/^[a-z_][a-z0-9_$]*$/.test(n)) return n;
    if (info.engine === "MySql") return "`" + n.replace(/`/g, "``") + "`";
    if (info.engine === "SqlServer") return "[" + n.replace(/]/g, "]]") + "]";
    return '"' + n.replace(/"/g, '""') + '"';
  }

  // ---------------------------------------------------------------- UML

  let uml = null;         // the layout on screen: {boxes, edges, width, height}
  let view = { scale: 1, x: 0, y: 0 };
  let umlPicked = -1;
  let edgeEls = [];
  let boxEls = [];
  let fitted = false;

  function colors() {
    const css = getComputedStyle(document.documentElement);
    const v = (n, f) => css.getPropertyValue(n).trim() || f;
    // not a theme colour: the fallbacks only, when Crew hasn't sent its theme yet (the viewers' shared defaults)
    return {
      page: v("--crew-page", "#1a1a1a"), card: v("--crew-card", "#222222"), head: v("--crew-card2", "#2b2b2b"), border: v("--crew-border", "#343434"),
      text: v("--crew-text1", "#ededed"), muted: v("--crew-text2", "#a3a3a3"), accent: v("--crew-accent", "#c2410c"),
      accentText: v("--crew-accent-text", "#ff9a66"), info: v("--crew-info-text", "#93c5fd"), line: v("--crew-text2", "#a3a3a3"),
    };
  }

  function drawUml() {
    if (!schema) return;
    const q = lower($("q").value.trim());
    const only = q ? tables.filter((t) => matches(t, q)).map((t) => t.name) : null;
    const started = performance.now();
    uml = CrewSqlUml.layout(tables, schema.keys || [], only);
    const C = colors();
    const H0 = CrewSqlUml.HEAD, R = CrewSqlUml.ROW;
    const parts = [];
    uml.edges.forEach((e, i) => parts.push(`<path class="edge" data-e="${i}" fill="none" stroke="${C.line}" stroke-opacity=".7" stroke-width="1.4" d="${CrewSqlUml.route(uml.boxes, e).d}"/>`));
    uml.boxes.forEach((b, i) => {
      const fkCols = new Set(uml.edges.filter((e) => e.from === i).map((e) => lower(e.column)));
      const rows = b.cols.slice(0, CrewSqlUml.MAX_ROWS).map((c, k) => {
        const y = H0 + k * R + R / 2 + 4;
        const badge = c.key ? `<text x="12" y="${y}" font-size="9" font-weight="700" fill="${C.accentText}">PK</text>`
          : fkCols.has(lower(c.name)) ? `<text x="12" y="${y}" font-size="9" font-weight="700" fill="${C.info}">FK</text>` : "";
        return `${badge}<text x="34" y="${y}" font-size="12" fill="${C.text}">${esc(c.name)}</text><text x="${b.w - 12}" y="${y}" font-size="11" text-anchor="end" fill="${C.muted}">${esc(c.type)}</text>`;
      }).join("");
      const more = b.more ? `<text x="34" y="${H0 + CrewSqlUml.MAX_ROWS * R + R / 2 + 4}" font-size="11" fill="${C.muted}">… ${b.more} more</text>` : "";
      parts.push(`<g class="box" data-b="${i}" transform="translate(${b.x},${b.y})">
        <rect width="${b.w}" height="${b.h}" rx="8" fill="${C.card}" stroke="${C.border}"/>
        <path d="M0,8 a8,8 0 0 1 8,-8 h${b.w - 16} a8,8 0 0 1 8,8 v${H0 - 8} h-${b.w} z" fill="${C.head}"/>
        <line x1="0" y1="${H0}" x2="${b.w}" y2="${H0}" stroke="${C.border}"/>
        <text x="12" y="${H0 / 2 + 5}" font-size="13" font-weight="600" fill="${b.view ? C.info : C.text}">${esc(b.name)}</text>
        ${b.schema && !["public", "dbo", "main"].includes(b.schema) ? `<text x="${b.w - 12}" y="${H0 / 2 + 4}" font-size="10" text-anchor="end" fill="${C.muted}">${esc(b.schema)}</text>` : ""}
        ${rows}${more}
      </g>`);
    });
    const world = $("world");
    world.setAttribute("font-family", "Segoe UI, system-ui, sans-serif");
    world.innerHTML = parts.join("");
    edgeEls = [...world.querySelectorAll(".edge")];
    boxEls = [...world.querySelectorAll(".box")];
    $("umlCount").textContent = `${uml.boxes.length} tables · ${uml.edges.length} links`;
    umlPicked = -1;
    // The whole database first, nothing faded: a click on a table (or picking it on the left) brings out its links.
    if (!fitted || only) { fitView(); fitted = true; } else applyView();
    H.timing(`sql uml: ${uml.boxes.length} tables in ${Math.round(performance.now() - started)} ms`);
  }

  function applyView() {
    $("world").setAttribute("transform", `translate(${view.x},${view.y}) scale(${view.scale})`);
    $("zoom").textContent = `${Math.round(view.scale * 100)}%`;
  }
  function fitView() {
    const r = $("stage").getBoundingClientRect();
    view = CrewSqlUml.fit(uml.width + 60, uml.height, r.width || 800, r.height || 600); // 60: a table's loop to itself
    applyView();
  }
  $("fit").addEventListener("click", () => { if (uml) fitView(); });

  /** A table picked: its box and its links stand out, the rest fade; it comes into view. */
  function focusUml(t, quiet) {
    if (!uml) return;
    const i = t ? uml.boxes.findIndex((b) => b.name === t.name) : -1;
    highlight(i);
    if (i < 0 || quiet) return;
    const b = uml.boxes[i];
    const r = $("stage").getBoundingClientRect();
    const sx = view.x + b.x * view.scale, sy = view.y + b.y * view.scale;
    if (sx < 0 || sy < 0 || sx + b.w * view.scale > r.width || sy + b.h * view.scale > r.height) {
      view = { scale: view.scale, x: r.width / 2 - (b.x + b.w / 2) * view.scale, y: r.height / 2 - (b.y + b.h / 2) * view.scale };
      applyView();
    }
  }

  function highlight(i) {
    umlPicked = i;
    const near = new Set([i]);
    uml.edges.forEach((e, k) => {
      const on = i < 0 || e.from === i || e.to === i;
      edgeEls[k].classList.toggle("dim", !on);
      edgeEls[k].setAttribute("stroke", on && i >= 0 ? colors().accent : colors().line);
      if (on && i >= 0) { near.add(e.from); near.add(e.to); }
    });
    boxEls.forEach((el, k) => el.classList.toggle("dim", i >= 0 && !near.has(k)));
  }

  // Dragging a box moves it (its lines follow); dragging the background pans; the wheel zooms where the pointer is.
  const stage = $("stage");
  let drag = null;
  stage.addEventListener("pointerdown", (e) => {
    if (e.button !== 0 || !uml) return;
    const g = e.target.closest(".box");
    stage.setPointerCapture(e.pointerId);
    if (g) {
      const i = +g.dataset.b;
      drag = { kind: "box", i, from: { x: e.clientX, y: e.clientY }, start: { x: uml.boxes[i].x, y: uml.boxes[i].y }, moved: false };
    } else {
      drag = { kind: "pan", from: { x: e.clientX, y: e.clientY }, start: { x: view.x, y: view.y }, moved: false };
      stage.classList.add("panning");
    }
  });
  stage.addEventListener("pointermove", (e) => {
    if (!drag) return;
    const dx = e.clientX - drag.from.x, dy = e.clientY - drag.from.y;
    if (Math.abs(dx) + Math.abs(dy) > 3) drag.moved = true;
    if (!drag.moved) return;
    if (drag.kind === "pan") {
      view = { ...view, x: drag.start.x + dx, y: drag.start.y + dy };
      applyView();
    } else {
      const b = uml.boxes[drag.i];
      b.x = Math.round(drag.start.x + dx / view.scale);
      b.y = Math.round(drag.start.y + dy / view.scale);
      boxEls[drag.i].setAttribute("transform", `translate(${b.x},${b.y})`);
      uml.edges.forEach((ed, k) => { if (ed.from === drag.i || ed.to === drag.i) edgeEls[k].setAttribute("d", CrewSqlUml.route(uml.boxes, ed).d); });
    }
  });
  const endDrag = (e) => {
    if (!drag) return;
    const d = drag;
    drag = null;
    stage.classList.remove("panning");
    if (d.moved) return;
    if (d.kind === "box") {
      const t = find(uml.boxes[d.i].schema, uml.boxes[d.i].name);
      if (t) {
        if (current !== t) pick(t);
        else highlight(d.i);
      }
    } else highlight(-1);
  };
  stage.addEventListener("pointerup", endDrag);
  stage.addEventListener("pointercancel", () => { drag = null; stage.classList.remove("panning"); });
  stage.addEventListener("dblclick", (e) => {
    const g = e.target.closest(".box");
    if (!g) return;
    const b = uml.boxes[+g.dataset.b];
    const t = find(b.schema, b.name);
    if (t) { pick(t); setTab("data"); }
  });
  stage.addEventListener("wheel", (e) => {
    if (!uml) return;
    e.preventDefault();
    const r = stage.getBoundingClientRect();
    view = CrewSqlUml.zoomAt(view, Math.exp(-e.deltaY * 0.0015), e.clientX - r.left, e.clientY - r.top);
    applyView();
  }, { passive: false });

  /** The whole diagram as an SVG file (its own colours, as on screen). */
  function svgText() {
    const C = colors();
    const pad = 24;
    const x0 = Math.min(...uml.boxes.map((b) => b.x)) - pad, y0 = Math.min(...uml.boxes.map((b) => b.y)) - pad;
    const w = Math.ceil(Math.max(...uml.boxes.map((b) => b.x + b.w)) + 60 + pad - x0); // 60: a table's loop to itself
    const h = Math.ceil(Math.max(...uml.boxes.map((b) => b.y + b.h)) + pad - y0);
    return `<svg xmlns="http://www.w3.org/2000/svg" width="${w}" height="${h}" viewBox="${x0} ${y0} ${w} ${h}">`
      + `<rect x="${x0}" y="${y0}" width="${w}" height="${h}" fill="${C.page}"/>`
      + `<g font-family="Segoe UI, system-ui, sans-serif">${$("world").innerHTML.replace(/ class="[^"]*dim[^"]*"/g, "")}</g></svg>`;
  }
  const baseName = () => (H.file && H.file.name ? H.file.name.replace(/\.sql$/i, "") : "database") + "-uml";
  $("exportSvg").addEventListener("click", async () => {
    if (!uml || !uml.boxes.length) return;
    try {
      const r = await H.saveAs(baseName() + ".svg", new TextEncoder().encode(svgText()));
      if (r.saved) H.toast(`Saved ${r.name}.`);
    } catch (err) { H.toast(err.message, true); }
  });
  $("exportPng").addEventListener("click", async () => {
    if (!uml || !uml.boxes.length) return;
    try {
      const text = svgText();
      const m = /width="([\d.]+)" height="([\d.]+)"/.exec(text);
      const w = +m[1], h = +m[2];
      const scale = Math.min(2, 16000 / Math.max(w, h));
      const img = new Image();
      const url = URL.createObjectURL(new Blob([text], { type: "image/svg+xml" }));
      await new Promise((ok, no) => { img.onload = ok; img.onerror = () => no(new Error("Couldn't draw the diagram.")); img.src = url; });
      const canvas = document.createElement("canvas");
      canvas.width = Math.round(w * scale);
      canvas.height = Math.round(h * scale);
      canvas.getContext("2d").drawImage(img, 0, 0, canvas.width, canvas.height);
      URL.revokeObjectURL(url);
      const blob = await new Promise((ok) => canvas.toBlob(ok, "image/png"));
      const r = await H.saveAs(baseName() + ".png", new Uint8Array(await blob.arrayBuffer()));
      if (r.saved) H.toast(`Saved ${r.name}.`);
    } catch (err) { H.toast(err.message, true); }
  });

  // ---------------------------------------------------------------- Crew's side (after everything above is set up)

  H.onFile(async (f, how) => {
    if (how && how.same && loadedFor === f.doc) return;
    if (loadedFor !== f.doc) {
      // Another .sql file: maybe another database. Unapplied changes of the last one are dropped with it.
      grid = null; data = null; current = null; schema = null; uml = null; fitted = false;
    }
    loadedFor = f.doc;
    await start(false);
  });
  H.onCommand((id) => {
    if (id === "uml") setTab("uml");
    else if (id === "tables") setTab("data");
  });
  H.onTheme(() => { if (tab === "uml" && uml) drawUml(); });
  // Back from picking a database in Crew: look again.
  window.addEventListener("focus", () => { if (info && !info.connected) start(false); });
})();
