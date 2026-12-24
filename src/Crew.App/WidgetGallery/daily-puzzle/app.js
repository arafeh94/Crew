"use strict";
/* Daily Puzzle's page: the grid, the keyboard, past days and the team board. The rules and what the team sees are in
   game.js. Every element is built once and changed in place. */
(() => {
  const crew = window.crew, G = window.PuzzleGame, $ = id => document.getElementById(id);
  const DEFAULT_TASK = "INSTRUCT-1127"; // the team's game task, shared with the other gallery games
  const KEY = /^[A-Za-z][A-Za-z0-9_]*-\d+$/, PAST = 30;
  const COLOURS = ["review", "ok", "accent-text", "info", "warn", "bad"];
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const long = date => new Date(date + "T00:00:00").toLocaleDateString("en-GB", { weekday: "long", day: "numeric", month: "long" });

  let today = G.dateOf(new Date()), date = today;  // `date` is the day on the grid: today, or a past one played later
  let games = {}, typed = "", me = null, team = [], task = DEFAULT_TASK, view = "today", editingTask = false;
  const answer = () => G.answerFor(date), guesses = () => games[date] ? games[date].g : [];
  const state = () => G.state(guesses(), answer());

  let toastT = 0;
  function toast(text, error) { const t = $("toast"); t.textContent = text; t.classList.toggle("error", !!error); t.hidden = false; clearTimeout(toastT); toastT = setTimeout(() => { t.hidden = true; }, 2600); $("say").textContent = text; }

  // ---------- the grid and the keyboard
  const rows = Array.from({ length: G.TRIES }, () => {
    const row = el("div", "row"), cells = Array.from({ length: G.LEN }, (_, i) => { const c = el("span", "sq"); c.style.setProperty("--i", i); return c; });
    row.setAttribute("role", "img"); row.append(...cells); $("grid").append(row);
    return { row, cells };
  });
  const keys = {};
  for (const line of ["qwertyuiop", "asdfghjkl", "+zxcvbnm-"]) {
    const div = el("div");
    for (const c of line) {
      const b = el("button", "key" + ("+-".includes(c) ? " wide" : ""), c === "+" ? "Enter" : c === "-" ? "" : c);
      b.type = "button";
      if (c === "-") { b.setAttribute("aria-label", "Delete"); b.append(el("i", "g", "\uE750")); }
      b.onclick = () => { press(c === "+" ? "Enter" : c === "-" ? "Backspace" : c); if (c !== "+") b.blur(); };
      keys[c] = b; div.append(b);
    }
    $("keys").append(div);
  }

  const SAID = ["not in the word", "elsewhere", "right place"];
  function drawGrid() {
    const g = guesses(), playing = state() === "playing";
    rows.forEach(({ row, cells }, r) => {
      const now = playing && r === g.length, word = g[r] || (now ? typed : ""), s = g[r] ? G.score(g[r], answer()) : null;
      row.classList.toggle("now", now);
      cells.forEach((c, i) => {
        c.textContent = word[i] || "";
        c.classList.toggle("typed", now && !!word[i]);
        if (s) c.dataset.c = s[i]; else delete c.dataset.c;
      });
      row.setAttribute("aria-label", s ? `Try ${r + 1}: ` + [...word].map((x, i) => `${x.toUpperCase()} ${SAID[s[i]]}`).join(", ") : `Try ${r + 1}: ${word ? word.toUpperCase() : "empty"}`);
    });
    const best = G.letters(g, answer());
    for (const [c, b] of Object.entries(keys)) {
      if (c in best) b.dataset.c = best[c]; else delete b.dataset.c;
      if (/[a-z]/.test(c)) b.setAttribute("aria-label", c.toUpperCase() + (c in best ? ", " + SAID[best[c]] : ""));
    }
    drawEnd();
  }

  function drawEnd() {
    const s = state(), over = s !== "playing", n = guesses().length;
    $("end").hidden = !over; $("keys").hidden = over;
    if (!over) return;
    $("endText").textContent = s === "solved" ? `Solved in ${n}` : `The word was ${answer().toUpperCase()}`;
    const d = new Date(), left = new Date(d.getFullYear(), d.getMonth(), d.getDate() + 1) - d, m = Math.ceil(left / 60000);
    $("endNote").textContent = date !== today ? "Played later, so it doesn't count for your streak." : `Next word in ${m >= 60 ? Math.floor(m / 60) + " h " : ""}${m % 60} min`;
  }

  function drawNumbers() {
    const n = G.stats(games, today);
    $("nStreak").textContent = n.streak; $("nPlayed").textContent = n.played; $("nSolved").textContent = n.solved + "%"; $("nAverage").textContent = n.average ? n.average.toFixed(1) : "0";
  }

  function drawDay() {
    $("sub").textContent = `${long(today)} · the same word for everyone`;
    $("back").hidden = date === today; $("backDate").textContent = date === today ? "" : long(date);
    drawGrid(); drawNumbers();
  }

  const animate = (row, name) => { row.classList.remove(name); void row.offsetWidth; row.classList.add(name); setTimeout(() => row.classList.remove(name), 900); };

  function press(k) {
    if (rollOver() || view !== "today" || $("help").open || state() !== "playing") return;
    if (k === "Backspace") { typed = typed.slice(0, -1); return drawGrid(); }
    if (/^[a-z]$/i.test(k)) { if (typed.length < G.LEN) { typed += k.toLowerCase(); drawGrid(); } return; }
    if (k !== "Enter") return;
    const r = rows[guesses().length].row;
    if (typed.length < G.LEN) { animate(r, "no"); return toast("Five letters, please"); }
    if (!G.isWord(typed)) { animate(r, "no"); return toast("Not in the word list"); }
    if (!games[date]) games[date] = date === today ? { g: [] } : { g: [], late: true };
    games[date].g.push(typed); typed = "";
    save();
    drawGrid(); drawNumbers(); animate(r, "flip");
    $("say").textContent = r.getAttribute("aria-label") + (state() === "playing" ? "" : ". " + $("endText").textContent);
    if (date === today) { drawTeam(); share(); }
  }

  let saving = Promise.resolve();
  function save() { const v = JSON.parse(JSON.stringify(games)); saving = saving.then(() => crew.storage.set("games", v)).catch(() => toast("Couldn't save your game", true)); }

  /** After midnight the page moves to the new day; true when it just did. A half-typed word is dropped. */
  function rollOver() {
    const now = G.dateOf(new Date());
    if (now === today) return false;
    if (date === today) { date = now; typed = ""; }
    today = now; drawDay(); drawPast(); drawTeam(); loadTeam();
    return true;
  }

  // ---------- past days
  const dayRows = new Map();
  function drawPast() {
    if (view !== "past") return;
    const list = [];
    for (let i = 1; i <= PAST; i++) {
      const d = G.addDays(today, -i);
      if (G.dayNumber(d) < 0) break;
      let r = dayRows.get(d);
      if (!r) {
        const li = el("li"), word = el("span", "word"), who = el("div", "who"), title = el("b", "", long(d)), note = el("span"), mini = el("div", "mini"), play = el("button", "btn", "Play");
        play.type = "button"; play.setAttribute("aria-label", "Play " + long(d)); play.onclick = () => { date = d; typed = ""; show("today"); };
        who.append(title, note); li.append(who, word, mini, play);
        r = { li, word, note, mini, play, was: "" }; dayRows.set(d, r);
      }
      const g = games[d] ? games[d].g : [], a = G.answerFor(d), s = G.state(g, a), key = s + g.length;
      if (r.was !== key) {
        r.was = key;
        r.word.textContent = s === "playing" ? "" : a;
        r.note.textContent = s === "solved" ? `Solved in ${g.length}` + (games[d].late ? ", later" : "") : s === "lost" ? "Not solved" : g.length ? "Not finished" : "Not played";
        r.note.classList.toggle("won", s === "solved");
        miniRows(r.mini, g.map(w => G.score(w, a))); r.play.hidden = s !== "playing";
      }
      list.push(r.li);
    }
    if (!list.length) list.push(el("li", "muted", "Past words show here from tomorrow."));
    const ul = $("days");
    if (list.length !== ul.children.length || list.some((li, i) => ul.children[i] !== li)) ul.replaceChildren(...list);
  }

  function show(v) {
    view = v;
    $("today").hidden = v !== "today"; $("past").hidden = v !== "past";
    $("toToday").setAttribute("aria-pressed", v === "today"); $("toPast").setAttribute("aria-pressed", v === "past");
    if (v === "past") drawPast(); else drawDay();
  }

  // ---------- the team board
  const miniRows = (box, list) => box.replaceChildren(...list.map(s => { const i = el("i"); for (const c of s) { const u = el("u"); u.dataset.c = c; i.append(u); } return i; }));
  const people = new Map(); // id → its row, kept
  let players = null, error = "", loading = false, again = false;
  const path = k => `/rest/api/3/issue/${encodeURIComponent(task)}/properties` + (k ? "/" + encodeURIComponent(k) : "");

  function drawTeam() {
    $("team").hidden = !me;
    if (!me) return;
    drawFoot();
    const ul = $("players");
    if (!players) {
      if (error) ul.replaceChildren();
      else if (!ul.children.length) for (let i = 0; i < 3; i++) { const li = el("li"), a = el("span", "bone"), b = el("span", "bone"); a.style.width = "28px"; b.style.flex = "1"; li.append(a, b); ul.append(li); }
      return;
    }
    const all = new Map(team.map(p => [p.accountId, { id: p.accountId, name: p.name || "Someone", rows: [], state: "none" }]));
    for (const v of players) { const p = G.readPlayer(v, today); if (p && (p.rows.length || all.has(p.id))) all.set(p.id, p); }
    all.set(me.accountId, G.readPlayer(G.property(me, games, today), today)); // your own row comes from here, at once
    const list = G.board([...all.values()]).map(p => {
      let r = people.get(p.id);
      if (!r) {
        const li = el("li"), av = el("span", "av"), who = el("div", "who"), name = el("b"), note = el("span"), mini = el("div", "mini");
        let h = 0; for (const c of p.id) h = (h * 31 + c.charCodeAt(0)) >>> 0;
        av.style.background = `var(--${COLOURS[h % COLOURS.length]})`; av.setAttribute("aria-hidden", "true"); mini.setAttribute("aria-hidden", "true");
        who.append(name, note); li.append(av, who, mini); r = { li, av, name, note, mini, was: "" }; people.set(p.id, r);
      }
      const key = p.name + p.state + p.rows.join();
      if (r.was !== key) {
        r.was = key;
        r.name.textContent = p.id === me.accountId ? "You" : p.name; r.av.textContent = p.name[0].toUpperCase();
        r.note.textContent = { solved: `Solved in ${p.rows.length}`, lost: "Not solved", playing: "Playing", none: "Not started" }[p.state];
        r.note.className = p.state === "solved" ? "won" : "";
        miniRows(r.mini, p.rows);
      }
      return r.li;
    });
    if (list.length !== ul.children.length || list.some((li, i) => ul.children[i] !== li)) ul.replaceChildren(...list);
  }

  let footWas = null;
  function drawFoot() {
    const f = $("foot"), is = [task, editingTask, error].join("|");
    if (footWas === is) return;
    footWas = is;
    if (editingTask) {
      const input = el("input", "field"), ok = el("button", "btn", "Save");
      input.value = task; input.setAttribute("aria-label", "Jira task for the team board"); ok.type = "button";
      ok.onclick = async () => {
        const k = input.value.trim().toUpperCase();
        if (!KEY.test(k)) { input.classList.add("wrong"); return input.focus(); }
        editingTask = false;
        if (k !== task) { task = k; players = null; error = ""; $("players").replaceChildren(); await crew.storage.set("task", k).catch(() => {}); if (guesses().length) share(); }
        drawTeam(); loadTeam();
      };
      input.onkeydown = e => { e.stopPropagation(); if (e.key === "Enter") ok.click(); if (e.key === "Escape") { editingTask = false; drawFoot(); } };
      f.replaceChildren(input, ok); input.focus(); input.select();
      return;
    }
    const open = el("button", "link", task), change = el("button", "link", error ? "Try again" : "Change");
    open.type = change.type = "button"; open.onclick = () => crew.openIssue(task);
    change.onclick = () => { if (error) loadTeam(); else { editingTask = true; drawFoot(); } };
    if (error) { const other = el("button", "link", "Change"); other.type = "button"; other.onclick = () => { editingTask = true; drawFoot(); }; f.replaceChildren(el("span", "", error), change, other); }
    else f.replaceChildren(el("span", "", "Kept on"), open, el("span", "", "·"), change);
  }

  async function loadTeam() {
    if (!me) return;
    if (loading) { again = true; return; }
    loading = true;
    const on = task;
    try {
      const r = await crew.jira("GET", path());
      if (r.status !== 200) throw new Error(r.status === 404 ? `${on} isn't there, or you can't see it.` : "Couldn't read the team board.");
      const names = ((r.body && r.body.keys) || []).map(k => k.key).filter(k => G.isPlayer(k) && k !== G.propertyKey(me.accountId)).slice(0, 60);
      const got = await Promise.all(names.map(k => crew.jira("GET", path(k)).then(x => x.status === 200 && x.body ? x.body.value : null, () => null)));
      if (on === task) { players = got.filter(Boolean); error = ""; }
    } catch (e) { if (on === task) error = String(e && e.message || "Couldn't read the team board."); }
    loading = false;
    drawTeam();
    if (again) { again = false; loadTeam(); }
  }

  /** Puts today's colours on the task: one write at a time, the latest one last. */
  let sharing = false, shareAgain = false;
  async function share() {
    if (!me) return;
    if (sharing) { shareAgain = true; return; }
    sharing = true;
    try {
      const r = await crew.jira("PUT", path(G.propertyKey(me.accountId)), G.property(me, games, today));
      if (r.status !== 200 && r.status !== 201) throw new Error();
    } catch { toast("Your team can't see this guess yet: Jira didn't take it", true); }
    sharing = false;
    if (shareAgain) { shareAgain = false; share(); }
  }

  // ---------- start
  $("toToday").onclick = () => { date = today; typed = ""; show("today"); };
  $("leave").onclick = () => { date = today; typed = ""; show("today"); };
  $("toPast").onclick = () => show("past");
  $("rules").onclick = () => $("help").showModal();
  addEventListener("keydown", e => {
    if (e.ctrlKey || e.altKey || e.metaKey || e.target.closest("input, dialog")) return;
    if (e.key === "Enter" && e.target.closest("button")) return; // the button's own click
    if (e.key === "Backspace" || e.key === "Enter" || /^[a-z]$/i.test(e.key)) { e.preventDefault(); press(e.key); }
  });
  setInterval(() => { if (!rollOver() && state() !== "playing") drawEnd(); }, 20000);
  setInterval(() => { if (!document.hidden) loadTeam(); }, 120000);

  (async () => {
    let first = false;
    try { const saved = await crew.storage.get("games"); first = !saved; games = G.readGames(saved); } catch { toast("Couldn't read your past games", true); }
    try { const k = await crew.storage.get("task"); if (typeof k === "string" && KEY.test(k)) task = k; } catch { /* the default */ }
    drawDay();
    crew.ready();
    if (first) $("help").showModal();
    try { const c = await crew.context(); me = c.user && c.user.accountId ? c.user : null; team = (c.team || []).filter(p => p.accountId); } catch { me = null; }
    drawTeam(); loadTeam();
    crew.on("shown", () => { if (!rollOver()) loadTeam(); });
  })();
  fetch("meta.json").then(r => r.json()).then(m => { if (/^\d+(\.\d+)*$/.test(m.version || "")) { $("crewVer").textContent = m.version; $("crewVer").hidden = false; } }).catch(() => {});
})();
