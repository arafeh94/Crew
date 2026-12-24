"use strict";
/* Release Radar's page. Which task a commit belongs to and what each branch misses is in radar.js. */
(() => {
  const crew = window.crew, R = window.Radar, $ = id => document.getElementById(id);
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const icon = ch => { const i = el("i", "g", ch); i.setAttribute("aria-hidden", "true"); return i; };
  const COLOURS = ["review", "ok", "accent-text", "info", "warn", "bad"], REST = 50;
  const repos = new Map();     // path → {path, name, state: new|loading|ok|error, order, branches, waiting, released, error, row}
  const issues = new Map();    // key → {title, status, kind, who} or null when Jira hasn't it
  let projects = [], saved = { hidden: [], chains: {}, last: "" }, now = null, view = "waiting", by = "task", busy = false;

  let toastT = 0;
  function toast(text, error) { const t = $("toast"); t.textContent = text; t.classList.toggle("error", !!error); t.hidden = false; clearTimeout(toastT); toastT = setTimeout(() => { t.hidden = true; }, 2800); }
  const save = () => crew.storage.set("settings", saved).catch(() => toast("Couldn't save your choice", true));
  function ago(at) {
    const d = new Date(at), m = Math.round((Date.now() - d) / 60000), time = d.toLocaleTimeString("en-GB", { hour: "2-digit", minute: "2-digit" });
    if (m < 1) return "Just now";
    if (m < 60) return `${m} min ago`;
    const days = Math.round((new Date().setHours(0, 0, 0, 0) - new Date(d).setHours(0, 0, 0, 0)) / 864e5);
    return days === 0 ? `Today, ${time}` : days === 1 ? `Yesterday, ${time}` : d.toLocaleDateString("en-GB", { day: "numeric", month: "short", year: d.getFullYear() === new Date().getFullYear() ? undefined : "numeric" });
  }

  // ---------- reading a project
  async function read(r, fetch) {
    if (r.reading) return r.reading;
    r.reading = (async () => {
      if (r.state !== "ok") r.state = "loading";
      drawRepo(r); if (r === now) draw();
      try {
        const got = await crew.git.branches(r.path, { fetch: !!fetch });
        if (fetch && !got.fetched) toast(`Couldn't reach ${r.name}'s remote. Showing the branches as last fetched.`, true);
        const names = got.branches.map(b => b.name), order = R.chain(names, saved.chains[r.path]), at = order.map(n => got.branches.find(b => b.name === n));
        const same = at.map(b => b.name + b.sha).join();
        if (r.state !== "ok" || r.same !== same) {
          const [first, ...later] = order, missing = {};
          await Promise.all(later.map(async b => { missing[b] = await crew.git.log(r.path, { on: first, missingFrom: b, limit: 1000 }); }));
          const last = order.length ? await crew.git.log(r.path, { on: order[order.length - 1], limit: 300 }) : [];
          const w = R.waiting(order, missing, projects);
          Object.assign(r, { same, order, branches: at, names, waiting: w, released: R.released(last, projects, w.tasks).slice(0, REST), last: last.filter(c => c.parents.length < 2).slice(0, REST) });
        }
        r.state = "ok"; r.error = "";
      } catch (e) { r.state = r.waiting ? "ok" : "error"; r.error = String(e && e.message || e); if (r.waiting) toast(r.error, true); }
      r.reading = null;
      drawRepo(r); if (r === now) { draw(); titles(r); }
    })();
    return r.reading;
  }

  /** The tasks' titles, statuses and people, from Jira: each key once. */
  async function titles(r) {
    if (!r.waiting) return;
    const want = [...r.waiting.tasks, ...r.released].map(t => t.key).filter(k => !issues.has(k));
    for (let i = 0; i < want.length; i += 100) {
      const some = want.slice(i, i + 100);
      try {
        const x = await crew.jira("POST", "/rest/api/3/issue/bulkfetch", { issueIdsOrKeys: some, fields: ["summary", "status", "assignee"] });
        if (x.status !== 200) throw new Error();
        for (const k of some) issues.set(k, null);
        for (const s of x.body.issues || []) { const f = s.fields || {}; issues.set(s.key, { title: f.summary || "", status: f.status ? f.status.name : "", kind: f.status && f.status.statusCategory ? f.status.statusCategory.key : "", who: f.assignee ? f.assignee.displayName : "" }); }
      } catch { toast("Couldn't read the tasks' titles from Jira", true); break; }
    }
    if (want.length && r === now) draw();
  }

  // ---------- the repositories
  function drawRepo(r) {
    if (!r.row) {
      const li = el("li"), b = el("button"), dot = el("u"), name = el("b", "", r.name), sub = el("small");
      b.type = "button"; b.title = r.path; b.append(dot, name, sub); b.onclick = () => pick(r); li.append(b); r.row = { li, b, sub };
    }
    const n = r.waiting ? r.waiting.tasks.length : 0, l = r.waiting ? r.waiting.loose.length : 0;
    r.row.sub.textContent = r.state === "error" ? "Couldn't read it" : r.state !== "ok" ? "Reading" : r.order.length < 2 ? "One branch" : n ? `${R.plural(n, "task")} waiting` : l ? `${R.plural(l, "commit")} waiting` : "Everything released";
    r.row.b.style.setProperty("--c", r.state === "error" ? "var(--bad)" : r.state !== "ok" || r.order.length < 2 ? "var(--t2)" : n || l ? "var(--warn)" : "var(--ok)");
    r.row.b.setAttribute("aria-current", r === now);
  }
  const shown = () => [...repos.values()].filter(r => !saved.hidden.includes(r.path));
  function pick(r) {
    const was = now; now = r; if (was) drawRepo(was); if (!r) return draw();
    saved.last = r.path; save(); drawRepo(r); draw(); titles(r);
    if (!r.fetched) { r.fetched = true; Promise.resolve(r.reading).then(() => read(r, true)); }
  }
  function drawRepos() { $("repos").replaceChildren(...shown().map(r => { drawRepo(r); return r.row.li; })); }

  // ---------- the branches and the list
  const tag = (text, c) => { const t = el("span", "tag", text); t.style.setProperty("--c", `var(--${c})`); return t; };
  function draw() {
    const r = now, ready = r && r.waiting;
    $("envs").replaceChildren(...(ready ? r.branches : []).map((b, i) => {
      const d = el("div", "card env"), p = el("p"), h = i ? r.waiting.behind[b.name] : null;
      p.append(el("code", "", b.sha.slice(0, 7)), ago(b.at)); p.title = `${b.author}: ${b.subject}`;
      d.append(el("b", "", b.name), el("small", "", R.ABOUT[b.name] || ""), p, !h || !h.commits ? tag(i ? "Up to date" : "Newest", "ok") : tag(`${h.tasks ? R.plural(h.tasks, "task") : R.plural(h.commits, "commit")} behind ${r.order[0]}`, "warn"));
      return d;
    }));
    $("branches").hidden = !ready; $("listT").textContent = (by === "task" ? "Tasks" : "Commits") + (view === "waiting" ? " on their way" : " released");
    $("byTask").setAttribute("aria-pressed", by === "task"); $("byCommit").setAttribute("aria-pressed", by === "commit"); $("toWaiting").setAttribute("aria-pressed", view === "waiting"); $("toReleased").setAttribute("aria-pressed", view === "released");
    const box = $("rows"); $("next").hidden = true;
    if (!r) return box.replaceChildren(say("No repositories to show", repos.size ? "Press Choose to show one." : "Add your project folders in Crew's Settings, under Projects."));
    if (r.state === "error") return box.replaceChildren(say("Couldn't read this repository", r.error));
    if (!ready) return box.replaceChildren(...[70, 55, 62].map(w => { const b = el("div", "bone"); b.style.width = w + "%"; return b; }));
    if (!r.order.length) return box.replaceChildren(say("No release branches found", "Press Branches to name the ones your releases pass."));
    const wait = view === "waiting", loose = r.waiting.loose.length;
    if (wait && r.order.length < 2) return box.replaceChildren(say("Only one release branch here", "Press Branches to name the others."));
    const items = by === "task" ? (wait ? r.waiting.tasks : r.released) : wait ? commitsWaiting(r) : r.last;
    if (!items.length) return box.replaceChildren(wait ? loose ? say(`${R.plural(loose, "commit")} without a task`, "Their messages and branches name no Jira task. Press Commits to see them.") : say("Nothing is waiting", `Every branch has everything on ${r.order[0]}.`) : say("No tasks found", "The newest commits here name no Jira task."));
    const t = el("table"), head = el("tr"), tb = el("tbody");
    for (const x of [by === "task" ? "Task" : "Commit", ...(by === "task" ? ["Status"] : [])]) head.append(el("th", "", x));
    if (wait) for (const b of r.order) head.append(el("th", "st", b)); else head.append(el("th", "", "Last change"));
    const thead = el("thead"); thead.append(head);
    for (const x of items) {
      const tr = el("tr"), td = el("td"), what = el("div", "what"), text = el("div");
      if (by === "task") {
        const s = issues.get(x.key), who = s && s.who, av = el("span", "av" + (who ? "" : " none"), who ? who.split(/\s+/).map(p => p[0]).slice(0, 2).join("").toUpperCase() : "");
        if (who) { let h = 0; for (const c of who) h = (h * 31 + c.charCodeAt(0)) >>> 0; av.style.setProperty("--c", `var(--${COLOURS[h % COLOURS.length]})`); av.title = who; }
        const key = el("button", "link", x.key); key.type = "button"; key.onclick = () => crew.openIssue(x.key);
        text.append(el("b", "", s && s.title || x.commits[0].subject), key, el("span", "muted", ` · ${R.plural(x.commits.length, "commit")}`)); what.append(av, text); td.append(what); tr.append(td);
        const st = el("td"); if (s && s.status) st.append(tag(s.status, s.kind === "done" ? "ok" : s.kind === "new" ? "warn" : "info")); tr.append(st);
      } else { text.append(el("b", "", x.subject), el("span", "muted", `${x.sha.slice(0, 7)} · ${x.author} · ${ago(x.at)}`)); what.append(text); td.append(what); tr.append(td); }
      if (wait) for (const b of r.order) { const c = el("td", "st"), d = el("span", "dot" + (x.on[b] ? " on" : "")); d.setAttribute("role", "img"); d.setAttribute("aria-label", x.on[b] ? `On ${b}` : `Not on ${b}`); if (x.on[b]) d.append(icon("\uE73E")); c.append(d); tr.append(c); }
      else tr.append(el("td", "muted", ago(x.at)));
      tb.append(tr);
    }
    t.append(thead, tb); box.replaceChildren(t);
    if (wait && by === "task" && loose) box.append(el("div", "empty", `${R.plural(loose, "more commit")} waiting without a task. Press Commits to see ${loose === 1 ? "it" : "them"}.`));
    const next = R.steps(r.order, r.waiting.tasks);
    $("next").hidden = !wait || by !== "task" || !next.length;
    $("nextT").textContent = next.map(s => `${R.plural(s.tasks.length, "task")} can go to ${s.to}`).join(", ") + ".";
  }
  const say = (title, text) => { const d = el("div", "empty"); d.append(el("b", "", title), text); return d; };
  /** Every commit that waits, a task's or not, once, with the branches it is on. */
  function commitsWaiting(r) {
    const all = new Map(r.waiting.loose.map(c => [c.sha, c]));
    for (const t of r.waiting.tasks) for (const c of t.commits) all.set(c.sha, { ...c, on: Object.fromEntries(r.order.map(b => [b, !(r.waiting.behind[b] && missingFrom(r, b, c.sha))])) });
    return [...all.values()].sort((a, b) => Date.parse(b.at) - Date.parse(a.at));
  }
  const missingFrom = (r, b, sha) => r.waiting.shas[b].has(sha);

  // ---------- buttons
  $("byTask").onclick = () => { by = "task"; draw(); }; $("byCommit").onclick = () => { by = "commit"; draw(); };
  $("toWaiting").onclick = () => { view = "waiting"; draw(); }; $("toReleased").onclick = () => { view = "released"; draw(); };
  $("refresh").onclick = async () => {
    if (busy) return;
    busy = true; $("refresh").classList.add("busy"); issues.clear();
    for (const r of [now, ...shown().filter(x => x !== now)].filter(Boolean)) { r.fetched = true; await r.reading; await read(r, true); } // one at a time: a fetch each
    busy = false; $("refresh").classList.remove("busy");
  };
  $("copy").onclick = async () => {
    const text = R.notes(now.name, R.steps(now.order, now.waiting.tasks), k => { const s = issues.get(k); return s ? s.title : ""; });
    try { await navigator.clipboard.writeText(text); toast("Notes copied"); } catch { toast("Couldn't copy the notes", true); }
  };
  $("choose").onclick = () => {
    $("chooseList").replaceChildren(...[...repos.values()].map(r => { const l = el("label"), c = el("input"); c.type = "checkbox"; c.checked = !saved.hidden.includes(r.path); c.onchange = () => { saved.hidden = saved.hidden.filter(p => p !== r.path); if (!c.checked) saved.hidden.push(r.path); }; l.title = r.path; l.append(c, r.name); return l; }));
    $("chooseBox").showModal();
  };
  $("chooseBox").onclose = () => { save(); drawRepos(); if (!now || saved.hidden.includes(now.path)) pick(shown()[0] || null); for (const r of shown()) if (r.state === "new") read(r); };
  $("branches").onclick = () => { $("branchIn").value = now.order.join(", "); $("branchBad").textContent = ""; $("branchBox").showModal(); };
  $("branchNo").onclick = () => $("branchBox").close();
  const setChain = list => { if (list) saved.chains[now.path] = list; else delete saved.chains[now.path]; save(); now.same = ""; $("branchBox").close(); read(now); };
  $("branchReset").onclick = () => setChain(null);
  $("branchForm").onsubmit = e => {
    e.preventDefault();
    const list = [...new Set($("branchIn").value.split(",").map(s => s.trim()).filter(Boolean))], no = list.filter(n => !now.names.includes(n));
    if (!list.length) $("branchBad").textContent = "Name at least one branch."; else if (no.length) $("branchBad").textContent = `This repository has no branch called ${no.join(", ")}.`; else setChain(list);
  };

  // ---------- start
  (async () => {
    draw();
    let c = {};
    try { c = await crew.context(); } catch { toast("Couldn't read your projects from Crew", true); }
    try { const s = await crew.storage.get("settings"); if (s && Array.isArray(s.hidden)) saved = { hidden: s.hidden, chains: s.chains || {}, last: s.last || "" }; } catch { /* the usual */ }
    try { projects = (await crew.jiraProjects()).map(p => p.key); } catch { projects = []; }
    for (const path of c.repos || []) if (path) repos.set(path, { path, name: path.split(/[\\/]/).filter(Boolean).pop() || path, state: "new" });
    drawRepos(); now = shown().find(r => r.path === saved.last) || shown()[0] || null; draw(); crew.ready();
    if (!crew.git) { $("rows").replaceChildren(say("Update Crew to use Release Radar", "This version of Crew can't read branches for widgets yet.")); return; }
    const rest = shown().filter(r => r !== now);
    if (now) { await read(now); pick(now); }
    for (const r of rest) await read(r);
    crew.on("shown", () => { if (now && !busy) read(now); });
  })();
  fetch("meta.json").then(r => r.json()).then(m => { if (/^\d+(\.\d+)*$/.test(m.version || "")) { $("crewVer").textContent = m.version; $("crewVer").hidden = false; } }).catch(() => {});
})();
