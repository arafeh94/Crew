"use strict";
/* Test Runs' page. What a run is and how it is kept on its task are in runs.js. */
(() => {
  const crew = window.crew, R = window.Runs, $ = id => document.getElementById(id), enc = encodeURIComponent;
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const button = (cls, text, click, glyph) => { const b = el("button", cls); b.type = "button"; if (glyph) { const i = el("i", "g", glyph); i.setAttribute("aria-hidden", "true"); b.append(i); } b.append(text); b.onclick = click; return b; };
  const COLOURS = ["review", "ok", "accent-text", "info", "warn", "bad"], NAMES = { new: ["Not started", "t2"], running: ["Running", "info"], passed: ["Passed", "ok"], failed: ["Failed", "bad"] };
  const tasks = new Map();   // key → {title, status, kind}
  const runs = new Map();    // run id → run
  let me = null, team = [], own = [], known = [], whose = "team", open = null, step = 0, state = "loading", error = "", projects = [];

  let toastT = 0;
  function toast(text, bad) { const t = $("toast"); t.textContent = text; t.classList.toggle("error", !!bad); t.hidden = false; clearTimeout(toastT); toastT = setTimeout(() => { t.hidden = true; }, 3000); }
  const keep = (k, v) => crew.storage.set(k, v).catch(() => toast("Couldn't save it on this PC", true));
  const reason = (r, key) => { const b = r && r.body, m = b && ((b.errorMessages && b.errorMessages[0]) || (b.errors && Object.values(b.errors)[0])); return r && (r.status === 401 || r.status === 403) ? `You can't change ${key}. Ask for Edit rights on it.` : m || `Jira answered ${r && r.status}`; };

  // ---------- Jira: the tasks, and the runs kept on them
  function take(issues) {
    for (const i of issues || []) {
      const f = i.fields || {};
      tasks.set(i.key, { title: f.summary || "", status: f.status ? f.status.name : "", kind: f.status && f.status.statusCategory ? f.status.statusCategory.key : "" });
      const found = R.read(i.properties && i.properties[R.PROPERTY], i.key), ids = new Set(found.map(r => r.id));
      for (const r of runs.values()) if (r.key === i.key && !ids.has(r.id) && !saving.has(r.key)) runs.delete(r.id);
      for (const r of found) if (!saving.has(r.key) && !(runs.get(r.id) && runs.get(r.id).at > r.at)) { const had = runs.get(r.id); if (had) Object.assign(had, r); else runs.set(r.id, r); }
    }
  }
  let loading = false;
  async function load() {
    if (loading) return;
    loading = true;
    const fields = ["summary", "status"];
    try {
      if (projects.length) {
        const jql = `project in (${projects.map(p => `"${p}"`).join(",")}) AND updated >= -30d ORDER BY updated DESC`;
        let next = "";
        for (let page = 0; page < 3; page++) {
          const r = await crew.jira("GET", `/rest/api/3/search/jql?jql=${enc(jql)}&fields=${fields}&properties=${R.PROPERTY}&maxResults=100` + (next ? "&nextPageToken=" + enc(next) : ""));
          if (r.status !== 200) throw new Error(reason(r, "these tasks"));
          take(r.body.issues); next = r.body.nextPageToken;
          if (!next) break;
        }
      }
      const older = known.filter(k => !tasks.has(k)); // runs of yours on tasks nobody touched for a month
      if (older.length) { const r = await crew.jira("POST", "/rest/api/3/issue/bulkfetch", { issueIdsOrKeys: older.slice(0, 100), fields, properties: [R.PROPERTY] }); if (r.status === 200) take(r.body.issues); }
      state = "ok"; error = "";
    } catch (e) { state = runs.size ? "ok" : "error"; error = String(e && e.message || e); if (runs.size) toast(error, true); }
    loading = false;
    if (open && !runs.has(open.id)) { close(); toast("That run was deleted"); } else if (open) { if (!mine(open)) drawRun(); } else drawHome();
  }

  /** Writes a run to its task: one write at a time for a task, on top of what is there now (a teammate's runs stay). */
  const saving = new Map();
  function save(run, remove) {
    if (!remove) run.at = Date.now();
    const s = saving.get(run.key) || { last: Promise.resolve(), n: 0 }; saving.set(run.key, s); s.n++;
    const path = `/rest/api/3/issue/${enc(run.key)}/properties/${R.PROPERTY}`;
    s.last = s.last.then(async () => {
      if (!remove && s.n > 1 && run.id === s.latest) return true;                // a newer write of this run follows
      const got = await crew.jira("GET", path);
      if (got.status !== 200 && got.status !== 404) throw new Error(reason(got, run.key));
      const r = await crew.jira("PUT", path, R.put(got.status === 200 && got.body ? got.body.value : null, run, remove));
      if (r.status !== 200 && r.status !== 201) throw new Error(reason(r, run.key));
      return true;
    }).catch(e => { toast(`Couldn't save the run: ${e.message}`, true); return false; }).finally(() => { if (!--s.n) saving.delete(run.key); });
    s.latest = run.id;
    if (!remove && !known.includes(run.key)) { known = [run.key, ...known].slice(0, 100); keep("known", known); }
    return s.last;
  }
  let typing = 0, unsaved = null;
  const saveSoon = run => { unsaved = run; clearTimeout(typing); typing = setTimeout(flush, 900); };
  function flush() { clearTimeout(typing); const r = unsaved; unsaved = null; if (r) save(r); }

  const mine = run => !!me && run.by.id === me.accountId;
  const title = key => { const t = tasks.get(key); return t ? t.title : ""; };
  const tag = (text, c) => { const t = el("span", "tag", text); t.style.setProperty("--c", `var(--${c})`); return t; };
  function face(p) { const a = el("span", "av", p.name.split(/\s+/).map(x => x[0]).slice(0, 2).join("").toUpperCase()); let h = 0; for (const c of p.id) h = (h * 31 + c.charCodeAt(0)) >>> 0; a.style.setProperty("--c", `var(--${COLOURS[h % COLOURS.length]})`); a.title = p.name; a.setAttribute("role", "img"); a.setAttribute("aria-label", p.name); return a; }
  function meter(m, run) { const c = R.count(run); m.children[0].style.width = c.pass / c.all * 100 + "%"; m.children[1].style.width = c.fail / c.all * 100 + "%"; }

  // ---------- all runs
  function drawHome() {
    $("mine").setAttribute("aria-pressed", whose === "mine"); $("team").setAttribute("aria-pressed", whose === "team");
    const box = $("runs"), q = $("find").value.trim().toLowerCase();
    const say = (t, p, b) => { const d = el("div", "empty"); d.append(el("b", "", t), p); if (b) { const a = el("div", "acts"); a.style.marginTop = "14px"; a.append(b); d.append(a); } box.replaceChildren(d); };
    if (state === "loading") return box.replaceChildren(...[60, 45, 52].map(w => { const b = el("div", "bone"); b.style.width = w + "%"; return b; }));
    if (state === "error") return say("Couldn't read the runs", error, button("btn", "Try again", () => { state = "loading"; drawHome(); load(); }));
    const list = R.sort([...runs.values()].filter(r => (whose === "team" || mine(r)) && (!q || (r.key + " " + title(r.key)).toLowerCase().includes(q))));
    if (!list.length) return say(q ? "No run matches" : whose === "mine" ? "You have no runs" : "No runs yet", q ? "Look for part of the title, or the task's key." : "Press New run, or start from a template below.");
    const t = el("table"), h = el("tr"), thead = el("thead"), tb = el("tbody");
    for (const x of ["Task", "Environment", "Progress", "Result", "Tester", ""]) h.append(el("th", "", x));
    thead.append(h);
    for (const r of list) {
      const tr = el("tr"), c = R.count(r), [name, colour] = NAMES[R.state(r)], task = el("td"), key = button("link", r.key, e => { e.stopPropagation(); crew.openIssue(r.key); });
      task.append(button("open", title(r.key) || r.key, e => { e.stopPropagation(); show(r); }), key);
      const m = el("span", "meter"); m.append(el("i"), el("u")); meter(m, r);
      const prog = el("td"), env = el("td"), res = el("td"), who = el("td"), del = el("td");
      env.append(tag(r.env, "t2")); prog.append(m, el("span", "muted", `${c.pass + c.fail} of ${c.all}`)); res.append(tag(name, colour)); who.append(face(r.by));
      if (mine(r)) { const d = button("drop g", "\uE74D", async e => { e.stopPropagation(); if (await ask("Delete this run?", `${r.key} on ${r.env}. Bugs already sent to Jira stay.`, "Delete")) { runs.delete(r.id); drawHome(); save(r, true); for (let i = 0; i < r.steps.length; i++) crew.files.remove(shotName(r, i)).catch(() => {}); } }); d.setAttribute("aria-label", "Delete run"); d.title = "Delete"; del.append(d); }
      tr.append(task, env, prog, res, who, del); tr.onclick = () => show(r); tb.append(tr);
    }
    t.append(thead, tb); box.replaceChildren(t);
  }
  const templates = () => [...R.TEMPLATES, ...own];
  function drawTemplates() {
    $("templates").replaceChildren(...templates().map(t => {
      const c = el("div", "card"), b = button("", "", () => openNew(t.name)); b.replaceChildren(el("b", "", t.name), el("span", "muted", `${t.steps.length} step${t.steps.length === 1 ? "" : "s"}${t.about ? " · " + t.about : ""}`)); c.append(b);
      if (own.includes(t)) { const d = button("drop g", "\uE74D", async () => { if (await ask("Delete this template?", `"${t.name}". Runs made from it stay.`, "Delete")) { own = own.filter(x => x !== t); keep("templates", own); drawTemplates(); } }); d.setAttribute("aria-label", `Delete ${t.name}`); d.title = "Delete"; c.append(d); }
      return c;
    }));
  }

  function ask(head, text, yes, input) {
    $("askT").textContent = head; $("askP").textContent = text; $("askYes").textContent = yes; $("askIn").hidden = !input; $("askIn").required = !!input; $("askIn").value = "";
    const d = $("ask"); d.returnValue = "no"; d.showModal();
    return new Promise(done => { d.onclose = () => done(d.returnValue === "yes" ? input ? $("askIn").value.trim() : true : null); });
  }

  // ---------- a new run
  let picked = null;
  const QA = /\b(qa|test|testing|review|verify|uat)\b/i;
  function drawTasks() {
    const q = $("nTask").value.trim().toLowerCase(), all = [...tasks].map(([key, t]) => ({ key, ...t })).filter(t => t.kind !== "done" || q);
    const list = all.filter(t => !q || (t.key + " " + t.title).toLowerCase().includes(q) || (picked && t.key === picked)).sort((a, b) => QA.test(b.status) - QA.test(a.status)).slice(0, 40), key = q.toUpperCase();
    if (R.KEY.test(key) && !tasks.has(key)) list.unshift({ key, title: "Use this task", status: "" });
    $("nTasks").replaceChildren(...list.map(t => { const li = el("li"); li.setAttribute("role", "option"); li.setAttribute("aria-selected", t.key === picked); li.append(el("span", "", t.key), el("span", "", t.title), el("span", "muted", t.status)); li.onclick = () => { picked = t.key; $("nTask").value = t.key; $("nBad").textContent = ""; drawTasks(); }; return li; }));
    if (!list.length) $("nTasks").append(el("li", "muted", q ? "No task matches. Type its full key to use it." : "No open tasks read yet. Type a task's key."));
  }
  function openNew(name) {
    picked = null; $("nTask").value = ""; $("nBad").textContent = "";
    $("nTemplate").replaceChildren(...templates().map(t => el("option", "", t.name))); $("nTemplate").value = name || R.TEMPLATES[0].name; fill();
    $("nWho").replaceChildren(...[{ accountId: me.accountId, name: "Me" }, ...team].map(p => { const o = el("option", "", p.name); o.value = p.accountId; return o; }));
    drawTasks(); $("newBox").showModal(); $("nTask").focus();
  }
  const fill = () => { const t = templates().find(x => x.name === $("nTemplate").value); $("nSteps").value = t ? t.steps.join("\n") : ""; };
  $("nTemplate").onchange = fill; $("nNo").onclick = () => $("newBox").close();
  $("nTask").oninput = () => { const k = $("nTask").value.trim().toUpperCase(); picked = tasks.has(k) ? k : null; drawTasks(); };
  $("nTask").onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); const li = $("nTasks").querySelector("li[role]"); if (li) li.click(); $("nEnv").focus(); } };
  $("nSave").onclick = async () => {
    const steps = R.steps($("nSteps").value);
    if (!steps.length) { $("nBad").textContent = "Write at least one step first."; return; }
    const name = await ask("Save these steps as a template", "It stays on this PC.", "Save", true);
    if (!name) return;
    if (R.TEMPLATES.some(t => t.name.toLowerCase() === name.toLowerCase())) { $("nBad").textContent = `"${name}" is a built-in template. Pick another name.`; return; }
    own = [...own.filter(t => t.name.toLowerCase() !== name.toLowerCase()), { name, about: "", steps }]; keep("templates", own); drawTemplates();
    $("nTemplate").replaceChildren(...templates().map(t => el("option", "", t.name))); $("nTemplate").value = name; toast("Template saved");
  };
  $("newForm").onsubmit = async e => {
    e.preventDefault();
    const key = (picked || $("nTask").value).trim().toUpperCase(), list = R.steps($("nSteps").value), who = $("nWho").value, by = who === me.accountId ? { id: who, name: me.name } : { id: who, name: team.find(p => p.accountId === who).name };
    if (!R.KEY.test(key)) { $("nBad").textContent = "Pick a task from the list, or type its key."; return $("nTask").focus(); }
    if (!list.length) { $("nBad").textContent = "Write at least one step."; return $("nSteps").focus(); }
    const run = R.create({ key, env: $("nEnv").value, by, list, now: Date.now() }), go = $("newForm").querySelector(".primary");
    go.disabled = true; $("nBad").textContent = "";
    const ok = await save(run); go.disabled = false;
    if (!ok) { $("nBad").textContent = `Couldn't save it on ${key}. Check the key, and that you can edit that task.`; return; }
    runs.set(run.id, run); keep("env", run.env); $("newBox").close();
    if (mine(run)) show(run); else { drawHome(); toast(`Run made for ${by.name}`); }
    if (!tasks.has(key)) load();
  };

  // ---------- one run
  const shotName = (run, i) => `shots/${run.id}-${i}.png`;
  function show(run) { open = run; step = Math.max(0, run.steps.findIndex(s => s.r === R.TODO)); if (run.done) step = Math.max(0, run.steps.findIndex(s => s.r === R.FAIL)); $("home").hidden = true; $("run").hidden = false; rows = null; drawRun(true); }
  function close() { flush(); open = null; $("home").hidden = false; $("run").hidden = true; drawTop(); drawHome(); }
  function drawTop() {
    $("back").hidden = !open; $("new").hidden = !!open; $("finish").hidden = !open || !mine(open) || open.done; if (open) $("finish").disabled = !R.canFinish(open);
    $("sub").textContent = open ? `${open.key}${title(open.key) ? " · " + title(open.key) : ""}` : "Checklists for the tasks waiting on QA";
  }
  let rows = null;
  function drawRun(scroll) {
    drawTop();
    const run = open, c = R.count(run), can = mine(run) && !run.done;
    $("env").textContent = run.env; $("progress").textContent = `${c.pass + c.fail} of ${c.all} steps${c.fail ? ` · ${c.fail} failed` : ""}${mine(run) ? "" : ` · ${run.by.name}`}`; meter($("meter"), run);
    if (!rows) {
      rows = run.steps.map((s, i) => {
        const li = el("li"), what = button("what", "", () => { step = i; drawRun(); }), text = el("span", "", s.t), note = el("small"); what.replaceChildren(text, note);
        const mark = (cls, label, g, v) => { const b = button(`btn mark ${cls}`, label, () => set(i, v), g); b.setAttribute("aria-label", `${label}: ${s.t}`); return b; };
        const pass = mark("pass", "Pass", "\uE73E", R.PASS), fail = mark("fail", "Fail", "\uE711", R.FAIL);
        li.append(el("span", "n", i + 1), what, pass, fail); return { li, note, pass, fail };
      });
      $("steps").replaceChildren(...rows.map(r => r.li));
    }
    rows.forEach((r, i) => {
      const s = run.steps[i]; r.li.className = (s.r === R.FAIL ? "bad " : "") + (i === step ? "now" : "");
      r.pass.setAttribute("aria-pressed", s.r === R.PASS); r.fail.setAttribute("aria-pressed", s.r === R.FAIL); r.pass.disabled = r.fail.disabled = !can;
      r.note.textContent = s.bug ? `Bug ${s.bug}` : s.r === R.FAIL && s.note ? s.note.split("\n")[0].slice(0, 90) : ""; r.note.hidden = !r.note.textContent;
    });
    if (scroll) rows[step].li.scrollIntoView({ block: "nearest" });
    drawDetail();
  }
  function set(i, v) {
    const s = open.steps[i]; s.r = s.r === v ? R.TODO : v; step = i;
    if (s.r === R.PASS) { const next = open.steps.findIndex((x, j) => j > i && x.r === R.TODO); if (next > 0) step = next; }
    flush(); save(open); drawRun(true);
    if (s.r === R.FAIL) { const n = $("detail").querySelector("textarea"); if (n) n.focus(); }
  }

  let detailOf = "";
  function drawDetail() {
    const run = open, i = step, s = run.steps[i], can = mine(run) && !run.done, box = $("detail"), is = [run.id, i, s.r, s.bug, can, mine(run)].join();
    if (detailOf === is && box.children.length) return;
    detailOf = is;
    const head = el("h2", "", s.r === R.FAIL ? `Step ${i + 1} failed` : `Step ${i + 1}`), list = [head];
    if (!mine(run)) list.push(el("p", "", `${run.by.name} is testing this. You can watch, or take it over.`), actsOf(button("btn", "Take over", async () => { if (await ask("Take over this run?", `It becomes yours, with the steps ${run.by.name} already marked.`, "Take over")) { run.by = { id: me.accountId, name: me.name }; await save(run); drawRun(); } })));
    if (run.done && mine(run)) list.push(el("p", "", "This run is finished."), actsOf(button("btn", "Reopen", () => { run.done = false; save(run); drawRun(); })));
    if (s.r !== R.FAIL) { list.push(el("p", "", s.t)); if (can) list.push(el("p", "", "Mark it Pass or Fail. A failed step takes a note, a screenshot and a bug.")); return box.replaceChildren(...list); }
    const note = el("textarea"), nl = el("label", "", "What happened"); note.rows = 3; note.maxLength = 1000; note.value = s.note; note.readOnly = !mine(run); note.oninput = () => { s.note = note.value; saveSoon(run); }; nl.append(note); list.push(nl);
    const shot = el("div", "shot none", mine(run) ? "No screenshot yet" : "Screenshots stay on the tester's PC until the bug is sent"); shot.id = "shot"; list.push(shot);
    if (mine(run)) {
      const acts = actsOf(button("btn", "Capture", capture, "\uE722"), button("btn", "Paste", pasteShot, "\uE77F")), rm = button("btn", "Remove", async () => { await crew.files.remove(shotName(run, i)).catch(() => {}); drawShot(run, i); }); rm.id = "shotRemove"; rm.hidden = true; acts.append(rm); list.push(acts, el("hr"));
      if (s.bug) list.push(el("h2", "", "Bug sent"), actsOf(button("link", s.bug, () => crew.openIssue(s.bug))));
      else {
        const name = el("input", "field"), tl = el("label", "", "Title"); name.maxLength = 120; name.value = s.title; name.placeholder = `${s.t}: fails on ${run.env}`.slice(0, 120); name.oninput = () => { s.title = name.value; saveSoon(run); }; tl.append(name);
        const go = actsOf(button("btn primary", "Create bug", e => report(e.currentTarget), "\uEBE8")); go.classList.add("end");
        list.push(el("h2", "", "Bug for Jira"), tl, el("p", "", `Filled in from this run: ${i ? `steps 1 to ${i + 1}` : "step 1"}, ${run.env}, the screenshot and ${run.key}. You check it before it is sent.`), go);
      }
    } else if (s.bug) list.push(actsOf(button("link", s.bug, () => crew.openIssue(s.bug))));
    box.replaceChildren(...list); if (mine(run)) drawShot(run, i);
  }
  const actsOf = (...b) => { const a = el("div", "acts"); a.append(...b); return a; };

  // ---------- the screenshot: drag on it to draw a red box
  async function drawShot(run, i) {
    const f = await crew.files.get(shotName(run, i)).catch(() => null), box = $("shot");
    if (!box || open !== run || step !== i) return;
    $("shotRemove").hidden = !f; box.classList.toggle("none", !f);
    if (!f) return box.replaceChildren("No screenshot yet");
    const img = new Image(); img.src = await dataUrl(f.url); await img.decode().catch(() => {});
    if (!box.isConnected) return;
    const cv = el("canvas"), g = cv.getContext("2d"); cv.width = img.naturalWidth; cv.height = img.naturalHeight; g.drawImage(img, 0, 0); cv.setAttribute("role", "img"); cv.setAttribute("aria-label", "Screenshot of the failed step"); cv.title = "Drag to mark a place";
    let from = null, base = null; const at = e => { const r = cv.getBoundingClientRect(); return [(e.clientX - r.left) * cv.width / r.width, (e.clientY - r.top) * cv.height / r.height]; };
    const rect = e => { const [x, y] = at(e); g.putImageData(base, 0, 0); g.strokeStyle = "#D92D20"; g.lineWidth = Math.max(3, cv.width / 260); g.strokeRect(Math.min(x, from[0]), Math.min(y, from[1]), Math.abs(x - from[0]), Math.abs(y - from[1])); return Math.abs(x - from[0]) + Math.abs(y - from[1]) > cv.width / 80; };
    cv.onpointerdown = e => { from = at(e); base = g.getImageData(0, 0, cv.width, cv.height); cv.setPointerCapture(e.pointerId); };
    cv.onpointermove = e => { if (from) rect(e); };
    cv.onpointerup = e => { if (!from) return; if (rect(e)) crew.files.save(shotName(run, i), cv.toDataURL("image/png")).catch(() => toast("Couldn't keep the mark", true)); else g.putImageData(base, 0, 0); from = null; };
    box.replaceChildren(cv);
  }
  async function dataUrl(url) { if (url.startsWith("data:")) return url; const b = await (await fetch(url, { cache: "no-store" })).blob(); return new Promise((ok, no) => { const r = new FileReader(); r.onload = () => ok(r.result); r.onerror = no; r.readAsDataURL(b); }); }
  async function keepShot(source, w, h) {
    const k = Math.min(1, 1920 / w), cv = el("canvas"), run = open, i = step; cv.width = Math.round(w * k); cv.height = Math.round(h * k); cv.getContext("2d").drawImage(source, 0, 0, cv.width, cv.height);
    try { await crew.files.save(shotName(run, i), cv.toDataURL("image/png")); drawShot(run, i); } catch { toast("Couldn't keep the screenshot", true); }
  }
  async function capture() {
    let stream;
    try { stream = await navigator.mediaDevices.getDisplayMedia({ video: true }); } catch (e) { if (e.name !== "NotAllowedError") toast("Couldn't capture the screen. Press Win+Shift+S, then Paste.", true); return; }
    try { const v = el("video"); v.muted = true; v.srcObject = stream; await v.play(); await new Promise(r => setTimeout(r, 350)); await keepShot(v, v.videoWidth, v.videoHeight); } catch { toast("Couldn't capture the screen. Press Win+Shift+S, then Paste.", true); } finally { stream.getTracks().forEach(t => t.stop()); }
  }
  const useImage = async blob => { const b = await createImageBitmap(blob); await keepShot(b, b.width, b.height); };
  async function pasteShot() {
    try { for (const it of await navigator.clipboard.read()) { const t = it.types.find(x => x.startsWith("image/")); if (t) return useImage(await it.getType(t)); } toast("There is no picture to paste. Press Win+Shift+S first."); } catch { toast("Press Ctrl+V to paste the picture"); }
  }
  addEventListener("paste", e => { if (!open || !mine(open) || open.steps[step].r !== R.FAIL) return; const f = [...(e.clipboardData ? e.clipboardData.files : [])].find(x => x.type.startsWith("image/")); if (f) { e.preventDefault(); useImage(f); } });

  async function report(b) {
    const run = open, i = step; flush(); b.disabled = true;
    try {
      const f = await crew.files.get(shotName(run, i)).catch(() => null), files = f ? [{ name: `${run.key}-step-${i + 1}.png`, type: "image/png", data: (await dataUrl(f.url)).split(",")[1] }] : [];
      const made = await crew.reportBug({ ...R.bug(run, i, title(run.key)), files });
      if (made && made.key) { run.steps[i].bug = made.key; save(run); toast(`${made.key} created`); if (open === run) drawRun(); }
    } catch (e) { toast(`Couldn't open the bug: ${e.message}`, true); }
    b.disabled = false;
  }

  // ---------- buttons and start
  $("new").onclick = () => openNew(); $("back").onclick = close; $("find").oninput = drawHome;
  $("mine").onclick = () => { whose = "mine"; drawHome(); }; $("team").onclick = () => { whose = "team"; drawHome(); };
  $("finish").onclick = async () => {
    const run = open, c = R.count(run), left = c.all - c.pass - c.fail;
    if (left && !await ask("Finish now?", `${left} step${left === 1 ? " isn't" : "s aren't"} tested yet. The run is kept as failed.`, "Finish")) return;
    run.done = true; save(run); close(); toast(c.fail ? "Finished: failed" : "Finished: passed");
  };
  addEventListener("pagehide", flush);

  (async () => {
    drawHome(); drawTop();
    const get = async (k, d) => { try { const v = await crew.storage.get(k); return v ?? d; } catch { return d; } };
    own = (await get("templates", [])).filter(t => t && t.name && Array.isArray(t.steps)); known = await get("known", []); $("nEnv").value = await get("env", "uat"); drawTemplates();
    try { const c = await crew.context(); me = c.user; team = (c.team || []).filter(p => p.accountId && p.accountId !== me.accountId); } catch { /* below */ }
    crew.ready();
    if (!me || !me.accountId) { state = "error"; error = "Connect Jira in Crew's Settings first."; $("new").disabled = true; for (const b of $("templates").querySelectorAll("button")) b.disabled = true; return drawHome(); }
    try { projects = (await crew.jiraProjects()).map(p => p.key).filter(k => /^[A-Z][A-Z0-9_]*$/.test(k)); } catch { /* your own runs still show */ }
    load(); crew.on("shown", load); setInterval(() => { if (!document.hidden) load(); }, 120000);
  })();
  fetch("meta.json").then(r => r.json()).then(m => { if (/^\d+(\.\d+)*$/.test(m.version || "")) { $("crewVer").textContent = m.version; $("crewVer").hidden = false; } }).catch(() => {});
})();
