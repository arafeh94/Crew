"use strict";
/* Tawla's page: the start screen, the board and the match. The rules are in rules.js, the bot in bot.js, live matches
   in room.js (messages) and crew-party.js (the connection). The board always shows your side: you move from 24 to 1. */
(() => {
  const crew = window.crew, T = window.TawlaRules, Bot = window.TawlaBot, R = window.TawlaRoom, $ = id => document.getElementById(id);
  const TASK = "INSTRUCT-1127"; // the team's game task, shared with the other gallery games
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const button = (cls, text, click) => { const b = el("button", cls, text); b.type = "button"; b.onclick = click; return b; };
  const svg = (tag, at) => { const e = document.createElementNS("http://www.w3.org/2000/svg", tag); for (const k in at) e.setAttribute(k, at[k]); return e; };
  const wait = ms => new Promise(r => setTimeout(r, ms)), slow = matchMedia("(prefers-reduced-motion: reduce)");
  const first = n => String(n || "Someone").trim().split(/\s+/)[0], COLOURS = ["review", "ok", "accent-text", "info", "bad"];
  const pick = { game: "mahbusa", to: 5, clock: 60, level: "medium" };
  let me = null, team = [], M = null, net = null, waiting = null, invites = [], no = new Set();

  let toastT = 0;
  function toast(text, bad) { const t = $("toast"); t.textContent = text; t.classList.toggle("error", !!bad); t.hidden = false; clearTimeout(toastT); toastT = setTimeout(() => { t.hidden = true; }, 3200); }

  // ---------- the start screen
  const LOOK = [["#F3E7D0", "#D8C29B", "#FFF8EA"], ["#3A2A24", "#1F1512", "#5A443B"]];
  function checker(p, r, x = 0, y = 0) { const g = svg("g", { transform: `translate(${x} ${y})` }), [a, b, c] = LOOK[p]; g.append(svg("circle", { cx: 1, cy: 3, r, fill: "#000", "fill-opacity": .3 }), svg("circle", { r, fill: a, stroke: b, "stroke-width": 2 }), svg("circle", { r: r * .62, fill: "none", stroke: c, "stroke-width": 1.5 })); return g; }
  function drawStart() {
    $("games").replaceChildren(...Object.entries(T.GAMES).map(([id, g]) => {
      const b = button("", "", () => { pick.game = id; keep(); drawStart(); }), s = svg("svg", { width: 66, height: 56, "aria-hidden": "true" }), d = el("span"), text = id === "mahbusa" ? "Lock single checkers in place. Everyone starts from one point." : "The classic: hit single checkers and send them back to the bar.";
      s.append(checker(id === "mahbusa" ? 1 : 0, 20, 23, 32), checker(id === "mahbusa" ? 0 : 1, 20, 41, 24)); d.append(el("b", "", g.name), el("span", "muted", text)); b.append(s, d); b.setAttribute("aria-pressed", pick.game === id); return b;
    }));
    const seg = (box, list, now, label, set) => $(box).replaceChildren(...list.map(v => { const b = button("", label(v), () => { set(v); keep(); drawStart(); }); b.setAttribute("aria-pressed", v === now); return b; }));
    seg("to", R.TO, pick.to, String, v => { pick.to = v; }); seg("clock", R.CLOCK, pick.clock, v => v ? `${v} s` : "None", v => { pick.clock = v; });
    const rows = [], bot = el("li"), icon = el("span", "av bot g", "\uE99A"), who = el("div", "grow"), levels = el("div", "seg"), play = button("btn primary", "Play", () => startBot());
    icon.setAttribute("aria-hidden", "true"); who.append(el("b", "", "Bot"), el("small", "", "On this PC")); levels.setAttribute("role", "group"); levels.setAttribute("aria-label", "Bot's level");
    levels.append(...["easy", "medium", "hard"].map(l => { const b = button("", l[0].toUpperCase() + l.slice(1), () => { pick.level = l; keep(); drawStart(); }); b.setAttribute("aria-pressed", pick.level === l); return b; }));
    play.disabled = !!waiting; bot.append(icon, who, levels, play); rows.push(bot);
    for (const p of team) {
      const li = el("li"), av = el("span", "av", p.name[0].toUpperCase()), w = el("div", "grow"), mine = waiting && waiting.id === p.accountId; let h = 0; for (const c of p.accountId) h = (h * 31 + c.charCodeAt(0)) >>> 0;
      av.style.setProperty("--c", `var(--${COLOURS[h % COLOURS.length]})`); av.setAttribute("aria-hidden", "true"); w.append(el("b", "", p.name), el("small", "", mine ? waiting.text : "Jira tells them, and they join from Tawla"));
      const b = button("btn", mine ? "Cancel" : "Invite", () => mine ? leave() : invite(p)); b.disabled = !!waiting && !mine; li.append(av, w, b); rows.push(li);
    }
    $("people").replaceChildren(...rows);
    $("foot").hidden = !me || !!team.length; $("foot").textContent = "Add teammates in Crew's Settings to invite them.";
  }
  const keep = () => crew.storage.set("pick", { ...pick }).catch(() => {});

  // ---------- live matches
  const live = () => !!(me && me.accountId && typeof RTCPeerConnection === "function");
  function party() {
    const mine = CrewParty.create({ crew, issue: TASK, room: R, me: { id: me.accountId, name: me.name || "Someone" }, on: (e, d) => {
      if (net !== mine) return;
      if (e === "change" && mine.role === "host" && !M) { const p = mine.players().find(x => !x.host && x.state === "open"); if (p) { mine.setState("playing"); const m = { t: "start", ...R.setup(pick), seed: crypto.getRandomValues(new Uint32Array(1))[0] }; mine.broadcast(m); startMatch({ ...m, live: true, me: 0, names: [me.name, p.name] }); } }
      else if (e === "message") heard(d);
      else if (e === "error") toast(d, true);
      else if (e === "closed") { net = null; waiting = null; if (M && !M.over) ended(d || "The other player left."); else { if (d) toast(d, true); drawStart(); } }
    } });
    return mine;
  }
  async function invite(p) {
    if (!live()) return toast("Connect Jira in Crew's Settings first.", true);
    waiting = { id: p.accountId, text: "Opening a room" }; drawStart(); const mine = net = party();
    try { await mine.host(); await mine.invite([{ accountId: p.accountId, name: p.name }]); if (net === mine && waiting) { waiting.text = `Invited. Waiting for ${first(p.name)}`; drawStart(); } }
    catch (e) { if (net === mine) { toast(e.message, true); leave(); } }
  }
  async function join(room) {
    if (net) return; no.add(room.id); drawInvite(); waiting = { id: "", text: "" }; const mine = net = party(); toast(`Joining ${first(room.host.name)}`); drawStart();
    try { await mine.join(room); } catch (e) { if (net === mine) { toast(e.message, true); leave(); } }
  }
  function leave() { const p = net; net = null; waiting = null; drawStart(); if (p) p.leave(); }
  function heard(m) {
    if (m.t === "start" && net.role === "guest" && !M) startMatch({ ...m, live: true, me: 1, names: [net.room.host.name, me.name] });
    else if (!M || !M.live) return;
    else if (m.t === "turn") { M.inbox.push(m); takeTurn(); }
    else if (m.t === "resign" && !M.over) finish(M.me, `${first(M.names[1 - M.me])} resigned.`);
    else if (m.t === "leave" && !M.over) ended(`${first(M.names[1 - M.me])} left the match.`);
  }
  let looking = false;
  async function look() {
    if (looking || M || net || !live() || document.hidden) return;
    looking = true; try { invites = await CrewParty.invites(crew, TASK, me.accountId, R); } catch { /* next time */ } looking = false; drawInvite();
  }
  function drawInvite() {
    const r = invites.find(x => !no.has(x.id)); $("invite").hidden = !r || !!net; if (!r) return;
    $("inviteT").textContent = `${r.host.name} invited you to a match`; $("inviteYes").onclick = () => join(r); $("inviteNo").onclick = () => { no.add(r.id); drawInvite(); };
  }

  // ---------- the match
  function startBot() { startMatch({ ...pick, seed: crypto.getRandomValues(new Uint32Array(1))[0], live: false, me: 0, names: ["You", "Bot"] }); }
  function startMatch(o) {
    M = { game: o.game, to: o.to, clock: o.clock, seed: o.seed, live: o.live, me: o.me, names: o.names, level: pick.level, score: [0, 0], g: -1, first: 0, inbox: [], over: false, id: {} };
    waiting = null; $("start").hidden = true; $("play").hidden = false; $("resign").hidden = $("undo").hidden = false; $("sub").textContent = `${T.GAMES[M.game].name} · first to ${M.to}`;
    nextGame();
  }
  function nextGame() {
    M.g++; M.n = 0; M.s = T.create(M.game); M.log = []; M.played = []; M.end = null;
    if (M.g === 0) M.first = T.opening(M.seed).first;
    M.turn = M.first; place(M.s, true); $("over").close(); begin();
  }
  async function begin() {
    const m = M, id = M.id = {}; // a new id: whatever still ran for the last turn stops
    m.dice = m.g === 0 && m.n === 0 ? T.opening(m.seed).dice : T.dice(m.seed, m.g, m.n + 1);
    m.left = T.spread(m.dice); m.before = m.s; m.played = []; m.sel = 0; m.phase = "roll"; drawDice(true); draw();
    await wait(slow.matches ? 50 : 550); if (M !== m || m.id !== id) return;
    const stuck = !T.steps(m.s, m.turn, m.left).length;
    if (stuck) { toast(m.turn === m.me ? `No move with ${m.dice.join(" and ")}` : `${first(m.names[m.turn])} can't move`); await wait(1300); if (M !== m || m.id !== id) return; }
    if (m.turn === m.me) { m.phase = "play"; if (stuck) return commit(); m.until = m.clock ? Date.now() + m.clock * 1000 : 0; return draw(); }
    m.phase = "wait"; draw();
    if (m.live) return takeTurn();
    if (stuck) return after();
    await wait(slow.matches ? 50 : 450); if (M !== m || m.id !== id) return;
    playOut(Bot.choose(m.s, m.turn, m.left, m.level));
  }
  /** A teammate's turn, once it has come and the board is ready for it. */
  function takeTurn() {
    if (!M || M.phase !== "wait" || M.over || !M.live) return;
    M.inbox = M.inbox.filter(x => x.g > M.g || (x.g === M.g && x.n >= M.n));
    const i = M.inbox.findIndex(x => x.g === M.g && x.n === M.n); if (i < 0) return;
    const [t] = M.inbox.splice(i, 1); let s = M.s, left = M.left;
    for (const [from, die] of t.steps) { if (!T.steps(s, M.turn, left).some(x => x.from === from && x.die === die)) return ended("The two boards no longer match, so the match stopped."); s = T.move(s, M.turn, from, die); left = drop(left, die); }
    if (!T.result(s) && T.steps(s, M.turn, left).length) return ended("The two boards no longer match, so the match stopped.");
    playOut(t.steps);
  }
  const drop = (l, d) => { const i = l.indexOf(d); return l.filter((_, j) => j !== i); };
  async function playOut(steps) {
    const m = M, id = m.id; m.phase = "moving";
    for (const [from, die] of steps) { doStep(from, die); await wait(slow.matches ? 30 : 420); if (M !== m || m.id !== id) return; }
    after();
  }
  function doStep(from, die) {
    const to = T.target(M.s, M.turn, from, die); M.past = M.s; M.s = T.move(M.s, M.turn, from, die); M.left = drop(M.left, die); M.played.push([from, die, to]); M.sel = 0; place(M.s); drawDice(); draw();
  }
  /** Your turn is done: tell the other, then on. */
  function commit() { if (M.live && net) net.broadcast({ t: "turn", g: M.g, n: M.n, steps: M.played.map(x => [x[0], x[1]]) }); after(); }
  function after() {
    const m = M; m.log.push({ p: m.turn, dice: m.dice, steps: m.played }); m.played = []; const r = T.result(m.s);
    if (r) { m.end = r; m.phase = "over"; draw(); if (r.winner >= 0) { m.score[r.winner] += r.points; m.first = r.winner; } else m.first = 1 - m.first; return gameOver(r); }
    m.turn = 1 - m.turn; m.n++; begin();
  }
  const WHY = { home: "All 15 checkers are off.", mars: "The other side took nothing off, so it counts double.", mother: "The mother is locked, so it counts double.", mothers: "Both mothers are locked. Nobody gets a point." };
  function gameOver(r) {
    const won = r.winner === M.me, name = first(M.names[1 - M.me]);
    if (r.winner >= 0 && M.score[r.winner] >= M.to) return finish(r.winner, WHY[r.why]);
    draw(); show(r.winner < 0 ? "A draw" : won ? `You won ${r.points === 2 ? "two points" : "a point"}` : `${name} won ${r.points === 2 ? "two points" : "a point"}`, `${WHY[r.why]} It is ${M.score[M.me]} to ${M.score[1 - M.me]}, first to ${M.to}.`, "Next game", nextGame);
  }
  function finish(winner, why) {
    M.over = true; M.id = {}; M.phase = "over"; draw(); const again = !M.live;
    show(winner === M.me ? "You won the match" : `${first(M.names[winner])} won the match`, `${why} ${M.score[M.me]} to ${M.score[1 - M.me]}.`, again ? "Play again" : "Menu", again ? startBot : toStart, !again);
  }
  function ended(why) { M.over = true; M.id = {}; M.phase = "over"; draw(); show("The match is over", why, "Menu", toStart, true); }
  function show(t, p, yes, fn, alone) { $("overT").textContent = t; $("overP").textContent = p; $("overYes").textContent = yes; $("overYes").onclick = fn; $("overNo").hidden = !!alone; $("overNo").onclick = toStart; if (!$("over").open) $("over").showModal(); }
  function toStart() { M = null; $("over").close(); $("play").hidden = true; $("start").hidden = false; $("undo").hidden = $("resign").hidden = true; $("sub").textContent = "Play a bot, or a teammate live"; leave(); look(); }
  $("over").oncancel = e => e.preventDefault();

  // ---------- the board
  const PW = 68, IX = 26, TOP = 28, BOT = 668, MID = 470;
  const px = r => { const i = r > 12 ? r - 13 : 12 - r; return IX + i * PW + PW / 2 + (i > 5 ? 72 : 0); };
  const B = $("board"), layer = {}, pcs = [], hits = [];
  (function build() {
    const rect = (x, y, w, h, fill, rx = 0) => B.append(svg("rect", { x, y, width: w, height: h, fill, rx }));
    rect(0, 0, 940, 696, "#5B3821", 12); rect(5, 5, 930, 686, "#6E4529", 9); rect(IX, TOP, 408, 640, "#C99A64", 3); rect(IX + 480, TOP, 408, 640, "#C99A64", 3); rect(434, TOP, 72, 640, "#5B3821"); rect(462, 170, 16, 60, "#C9A24A", 3); rect(462, 466, 16, 60, "#C9A24A", 3);
    for (let r = 1; r <= 24; r++) { const x = px(r), up = r > 12, a = up ? TOP : BOT, b = up ? TOP + 250 : BOT - 250; B.append(svg("polygon", { points: `${x - 31},${a} ${x + 31},${a} ${x},${b}`, fill: r % 2 ? "#8A4B2A" : "#EBD3A6" })); const t = svg("text", { x, y: up ? 21 : 686, fill: "#F0DDBE", "font-size": 13, "font-weight": 600, "text-anchor": "middle" }); t.textContent = r; B.append(t); }
    for (const k of ["pieces", "ghosts", "dice", "hits"]) B.append(layer[k] = svg("g", {}));
    for (let r = 0; r <= 25; r++) { const at = r === 25 ? { x: 434, y: 240, width: 72, height: 216 } : r ? { x: px(r) - 34, y: r > 12 ? TOP : BOT - 290, width: 68, height: 290 } : { x: 914, y: 380, width: 26, height: 316 }, h = svg("rect", { ...at, class: "hit" }); h.onclick = () => tap(r); h.onkeydown = e => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); tap(r); } }; layer.hits.append(h); hits.push(h); }
    for (let p = 0; p < 2; p++) for (let i = 0; i < 15; i++) { const g = checker(p, 22); g.append(svg("circle", { r: 26, fill: "none", stroke: "#FF9A66", "stroke-width": 3, class: "ring" })); g.classList.add("pc"); layer.pieces.append(g); pcs.push({ p, at: 24, g }); }
  })();

  /** Puts the 30 checkers where s has them: those already right stay, so only what moved slides. */
  function place(s, fresh) {
    for (const p of [0, 1]) {
      const mine = pcs.filter(x => x.p === p), left = s.c[p].slice(), move = [];
      if (fresh) for (const x of mine) x.at = -1;
      for (const x of mine) if (x.at >= 0 && left[x.at] > 0) left[x.at]--; else move.push(x);
      for (let r = 25; r >= 0; r--) while (left[r]-- > 0) move.pop().at = r;
      for (let r = 0; r <= 25; r++) {
        const here = mine.filter(x => x.at === r), n = here.length, own = p === M.me, v = r === 0 || r === 25 ? r : own ? r : 25 - r; // the point as you count it
        const under = r > 0 && r < 25 && s.pin[p][r], over = r > 0 && r < 25 && s.pin[1 - p][25 - r];
        here.forEach((x, i) => {
          let X, Y;
          if (r === 25) { X = MID; Y = own ? 380 + i * 30 : 316 - i * 30; } else if (r === 0) { X = 927; Y = own ? 620 : 76; }
          else { const gap = Math.min(45, 230 / Math.max(1, n - 1 + (over ? 1 : 0))), d = 26 + i * gap + (over ? 18 : 0); X = px(v); Y = v > 12 ? TOP + d : BOT - d; }
          x.g.style.transform = `translate(${X}px, ${Y}px)`; x.g.removeAttribute("transform"); x.g.classList.toggle("off", r === 0); x.y = Y; x.i = i; x.top = i === n - 1 && !under;
          x.want = r * 100 + i + (under ? 0 : 50);
        });
      }
    }
    const order = pcs.slice().sort((a, b) => a.want - b.want); if (order.some((x, i) => layer.pieces.children[i] !== x.g)) requestAnimationFrame(() => { for (const x of order) if (layer.pieces.lastChild !== x.g) layer.pieces.append(x.g); });
  }
  const DOTS = { 1: [4], 2: [0, 8], 3: [0, 4, 8], 4: [0, 2, 6, 8], 5: [0, 2, 4, 6, 8], 6: [0, 2, 3, 5, 6, 8] };
  function drawDice(roll) {
    const all = T.spread(M.dice), left = M.left.slice(), own = M.turn === M.me, z = all.length > 2 ? 40 : 48, gap = 12, w = all.length * z + (all.length - 1) * gap, x0 = (own ? 710 : 230) - w / 2;
    layer.dice.replaceChildren(...all.map((n, i) => {
      const g = svg("g", { transform: `translate(${x0 + i * (z + gap)} ${348 - z / 2})` }), d = svg("g", { class: "die" + (roll && !slow.matches ? " roll" : "") }), k = left.lastIndexOf(n); if (k >= 0) left.splice(k, 1); else d.classList.add("used");
      d.append(svg("rect", { x: 2, y: 4, width: z, height: z, rx: 9, fill: "#000", "fill-opacity": .3 }), svg("rect", { width: z, height: z, rx: 9, fill: "#FBF4E6" }), ...DOTS[n].map(q => svg("circle", { cx: z * (.25 + q % 3 * .25), cy: z * (.25 + Math.floor(q / 3) * .25), r: z * .085, fill: "#2A1D18" }))); g.append(d); return g;
    }));
    layer.dice.setAttribute("role", "img"); layer.dice.setAttribute("aria-label", `Dice: ${M.dice.join(" and ")}`);
  }

  /** Where the picked checker can go with one die or more in a row: point → its steps. */
  function ways(from) {
    const out = new Map(), walk = (s, left, at, path) => { for (const x of T.steps(s, M.me, left)) { if (x.from !== at) continue; const p = [...path, [x.from, x.die]]; if (!out.has(x.to) || out.get(x.to).length > p.length) out.set(x.to, p); if (x.to > 0) walk(T.move(s, M.me, x.from, x.die), drop(left, x.die), x.to, p); } };
    walk(M.s, M.left, from, []); return out;
  }
  const mine = () => !!M && M.phase === "play" && M.turn === M.me;
  async function tap(r) {
    if (!mine()) return;
    const go = M.sel ? ways(M.sel) : new Map(), from = new Set(T.steps(M.s, M.me, M.left).map(x => x.from));
    if (go.has(r)) { const m = M, id = m.id; m.phase = "moving"; for (const [f, d] of go.get(r)) { doStep(f, d); await wait(go.get(r).length > 1 && !slow.matches ? 260 : 0); if (M !== m || m.id !== id) return; } m.phase = "play"; draw(); if (T.result(m.s)) commit(); return; }
    if (from.has(r) && r !== M.sel) { const w = ways(r); M.sel = r; if (w.size === 1 && w.has(0)) return tap(0); } else M.sel = 0;
    draw();
  }

  function draw() {
    if (!M) return;
    const on = mine(), steps = on ? T.steps(M.s, M.me, M.left) : [], from = new Set(steps.map(x => x.from)), go = on && M.sel ? ways(M.sel) : new Map();
    for (const x of pcs) { const own = x.p === M.me && x.top; x.g.classList.toggle("can", own && from.has(x.at) && !M.sel); x.g.classList.toggle("sel", own && M.sel > 0 && x.at === M.sel); }
    layer.ghosts.replaceChildren(...[...go.keys()].map(r => { if (!r) return svg("circle", { class: "ghost", cx: 914, cy: 540, r: 22 }); const n = M.s.c[M.me][r], o = M.s.c[1 - M.me][25 - r], d = 26 + Math.min(n * 45, 230) + (M.game === "mahbusa" && o ? 18 : 0); return svg("circle", { class: "ghost", cx: px(r), cy: r > 12 ? TOP + d : BOT - d, r: 22 }); }));
    hits.forEach((h, r) => { const can = from.has(r) || go.has(r), l = !r ? "Take it off" : r === 25 ? "The bar" : `Point ${r}: ${M.s.c[M.me][r] ? `${M.s.c[M.me][r]} of yours` : M.s.c[1 - M.me][25 - r] ? `${M.s.c[1 - M.me][25 - r]} of theirs` : "empty"}${go.has(r) ? ", move here" : ""}`; h.classList.toggle("on", can); if (can) { h.setAttribute("tabindex", 0); h.setAttribute("role", "button"); h.setAttribute("aria-label", l); } else { h.removeAttribute("tabindex"); h.removeAttribute("role"); h.removeAttribute("aria-label"); } });
    for (const slot of [0, 1]) drawWho(slot);
    $("undo").disabled = !on || !M.played.length; $("done").disabled = !on || steps.length > 0; $("done").textContent = on && steps.length ? `${M.left.length} to play` : on ? "Done" : "Done";
    drawLog(); drawTip(steps);
  }
  function drawWho(slot) {
    const p = slot ? 1 - M.me : M.me, box = $("who" + slot), turn = M.turn === p && !M.over && M.phase !== "over"; box.classList.toggle("turn", turn);
    if (!box.children.length || box.dataset.p !== String(p)) { box.dataset.p = p; const h = el("header"), s = svg("svg", { width: 42, height: 42, "aria-hidden": "true" }), d = el("div"); s.append(checker(p, 18, 21, 20)); d.append(el("b"), el("span")); h.append(s, d, el("time")); const dl = el("dl"); for (const k of ["Score", "Pips left", "Home"]) { const x = el("div"); x.append(el("dt", "", k), el("dd")); dl.append(x); } box.replaceChildren(h, dl); }
    box.querySelector("b").textContent = p === M.me ? "You" : M.names[p]; box.querySelector("header span").textContent = turn ? p === M.me ? "Your move" : M.live ? "Their move" : "Thinking" : "Waiting";
    const dd = box.querySelectorAll("dd"); dd[0].textContent = M.score[p]; dd[1].textContent = T.pips(M.s, p); dd[2].textContent = M.s.c[p][0]; tick();
  }
  const point = (p, r) => r === 25 ? "bar" : r === 0 ? "off" : p === M.me ? r : 25 - r;
  const said = (p, steps) => steps.length ? steps.map(([a, , b]) => `${point(p, a)}/${point(p, b)}`).join(", ") : "No move";
  function drawLog() {
    const list = [...M.log]; if (M.phase !== "over") list.push({ p: M.turn, dice: M.dice, steps: M.played, now: true });
    $("log").replaceChildren(...list.map(x => { const li = el("li", x.now ? "now" : ""); li.append(el("span", "", x.p === M.me ? "You" : first(M.names[x.p])), el("span", "", x.dice.join("-")), el("span", "", x.now && !x.steps.length ? x.p === M.me ? "Pick a checker" : "" : said(x.p, x.steps))); return li; })); $("log").scrollTop = 1e6;
  }
  function drawTip(steps) {
    const s = M.s, me = M.me, held = []; let T1 = T.GAMES[M.game].name, t = "";
    if (M.game === "mahbusa") { for (let r = 1; r < 25; r++) if (s.pin[1 - me][25 - r]) held.push(r); const lost = []; for (let r = 1; r < 25; r++) if (s.pin[me][r]) lost.push(r); t = held.length || lost.length ? [held.length ? `You hold one of theirs on ${held.join(", ")}.` : "", lost.length ? `Yours on ${lost.join(", ")} is locked until they leave.` : ""].filter(Boolean).join(" ") : "Land on a single checker and it is locked until you leave."; }
    else t = s.c[me][25] ? "Your checker on the bar comes in first." : s.c[1 - me][25] ? "They have a checker on the bar. Close your home to keep it there." : "Land on a single checker to send it to the bar.";
    if (mine() && !steps.length) { T1 = "All played"; t = "Press Done to end your turn, or Undo to change it."; }
    $("tipT").textContent = T1; $("tip").textContent = t;
  }

  // ---------- the clock: at zero the game plays the rest of your turn for you
  function tick() {
    for (const slot of [0, 1]) { const t = $("who" + slot).querySelector("time"); if (!t) continue; const on = slot === 0 && mine() && M.until, s = on ? Math.max(0, Math.ceil((M.until - Date.now()) / 1000)) : 0; t.textContent = on ? s : ""; t.classList.toggle("low", on && s <= 10); }
  }
  setInterval(() => {
    if (!M || !mine() || !M.until) return; tick();
    if (Date.now() < M.until) return;
    toast("Time is up, so the turn was played for you"); for (const [f, d] of T.steps(M.s, M.me, M.left).length ? Bot.choose(M.s, M.me, M.left, "easy") : []) doStep(f, d); commit();
  }, 250);

  // ---------- buttons and start
  $("done").onclick = () => { if (mine() && !T.steps(M.s, M.me, M.left).length) { M.phase = "sent"; commit(); } };
  $("undo").onclick = () => { if (!mine() || !M.played.length) return; const keepers = M.played.slice(0, -1); M.s = M.before; M.left = T.spread(M.dice); M.played = []; for (const [f, d, to] of keepers) { M.s = T.move(M.s, M.me, f, d); M.left = drop(M.left, d); M.played.push([f, d, to]); } M.sel = 0; place(M.s); drawDice(); draw(); };
  $("resign").onclick = () => { if (!M || M.over) return; const m = M; show("Resign the match?", `${first(m.names[1 - m.me])} wins it.`, "Resign", () => { if (M !== m || m.over) return; if (m.live && net) net.broadcast({ t: "resign" }); finish(1 - m.me, "You resigned."); }); $("overNo").textContent = "Keep playing"; $("overNo").onclick = () => $("over").close(); $("over").addEventListener("close", () => { $("overNo").textContent = "Menu"; }, { once: true }); };
  $("rules").onclick = () => $("help").showModal();
  addEventListener("keydown", e => { if (e.key === "Escape" && mine() && M.sel) { M.sel = 0; draw(); } });
  addEventListener("pagehide", () => { if (net) net.leave(); });
  window.tawla = { get match() { return M; } }; // for the browser check

  (async () => {
    try { const p = await crew.storage.get("pick"); if (p) Object.assign(pick, R.setup(p), { level: ["easy", "medium", "hard"].includes(p.level) ? p.level : "medium" }); } catch { /* the usual */ }
    drawStart(); crew.ready();
    try { const c = await crew.context(); me = c.user || null; team = (c.team || []).filter(p => p.accountId && me && p.accountId !== me.accountId); } catch { /* the bot still plays */ }
    drawStart(); look(); setInterval(look, 15000); crew.on("shown", look);
  })();
  fetch("meta.json").then(r => r.json()).then(m => { if (/^\d+(\.\d+)*$/.test(m.version || "")) { $("crewVer").textContent = m.version; $("crewVer").hidden = false; } }).catch(() => {});
})();
