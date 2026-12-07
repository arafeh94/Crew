// Sahra's page: the home screen (pick a game), the room (invite teammates, choose seats), and the table (the game).
// Solo, your own Sahra runs the table with bots in the other seats. In a room, the host's Sahra runs it for everyone
// (table.js) and each guest gets only their own view over the connection (party.js); a guest's clicks go back to
// the host as moves. Either way the page draws views the same way: ui-cards.js for card games, ui-dama.js for Dama.
(() => {
  const R = window.SahraRoom, C = window.SahraCards, CT = window.SahraCardTable;
  const ENGINES = { tarneeb: window.SahraTarneeb, leekha: window.SahraLeekha, trix: window.SahraTrix, dama: window.SahraDama };
  const crew = window.crew || null;
  const $ = id => document.getElementById(id);
  const DEFAULT_TASK = "INSTRUCT-1127"; // the team's game task (Bug Hop's and Backlog's); rooms are kept on it
  const KEY = /^[A-Za-z][A-Za-z0-9_]*-\d+$/;
  const debug = new URLSearchParams(location.search).has("debug");

  const GAMES = {
    tarneeb: {
      name: "Tarneeb", blurb: "Bid, name the trump, take tricks with your partner.",
      about: "Two teams, partners sit across. <b>Bid</b> 7 to 13 tricks; the highest bidder names the <b>trump</b> and leads. Make your bid and score the tricks you took; fall short and lose your bid while the others score theirs. First team to the target wins.",
      opts: [{ key: "target", label: "Play to", values: [31, 41, 61], def: 41 }],
    },
    leekha: {
      name: "Leekha", blurb: "Dodge hearts, the Q♠ and the 10♦. Double them.",
      about: "Everyone for themself. Pass <b>3 cards</b> each round (right, then left). Hearts cost 1, the <b>Q♠ 13</b> and the <b>10♦ 10</b>. Can't follow suit while holding one? You must play it. Whoever holds them may <b>double</b> them (26 and 20). When someone reaches the end, whoever has the fewest points wins.",
      opts: [{ key: "target", label: "Ends at", values: [51, 101, 151], def: 101 }],
    },
    trix: {
      name: "Trix", blurb: "Four kingdoms, five contracts each, doubles on K♥ and queens.",
      about: "Each player owns a <b>kingdom</b> and picks its five contracts in turn: <b>King</b> of hearts −75, <b>Queens</b> −25 each, <b>Diamonds</b> −10 each, <b>Ltoosh</b> −15 a trick, and <b>Trix</b> (lay out from the jacks: 200, 150, 100, 50). In King and Queens you may <b>double</b>: the taker loses double and you gain the card's value.",
      opts: [{ key: "partners", label: "Play", values: [false, true], names: ["Solo", "Partners"], def: false }],
    },
    dama: {
      name: "Dama", blurb: "Turkish draughts: orthogonal moves, flying kings.",
      about: "Men step <b>forward or sideways</b>. Capturing is a must, and you must take the <b>most pieces</b>. Reach the far row to become a <b>king</b> that flies along rows and columns. Take or block every piece to win.",
      opts: [{ key: "level", label: "Bot", values: [1, 2, 3], names: ["Easy", "Normal", "Hard"], def: 2 }],
    },
  };
  const CONTRACTS = {
    king: { name: "King", note: "−75 for the K♥", icon: () => [CT.suitSvg("H"), txt("span", "k", "K")] },
    queens: { name: "Queens", note: "−25 each", icon: () => [txt("span", "k", "Q"), CT.suitSvg("S")] },
    diamonds: { name: "Diamonds", note: "−10 each", icon: () => [CT.suitSvg("D"), CT.suitSvg("D")] },
    ltoosh: { name: "Ltoosh", note: "−15 a trick", icon: () => [txt("span", "k", "13")] },
    trix: { name: "Trix", note: "200 · 150 · 100 · 50", icon: () => [txt("span", "k", "J"), CT.suitSvg("H")] },
  };
  const SUITS = { S: "spades", H: "hearts", D: "diamonds", C: "clubs" };
  const AVATARS = CT.AVATARS;

  // ---------- small helpers
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const txt = el;
  const btn = (text, cls, onclick) => { const b = el("button", "btn" + (cls ? " " + cls : ""), text); b.type = "button"; if (onclick) b.onclick = onclick; return b; };
  /** Text with <b>…</b> marks, built without innerHTML. */
  function rich(parent, s) {
    String(s).split(/(<b>.*?<\/b>)/).forEach(part => {
      const m = /^<b>(.*)<\/b>$/.exec(part);
      parent.append(m ? el("b", null, m[1]) : document.createTextNode(part));
    });
    return parent;
  }
  const first = n => String(n || "").split(" ")[0] || "Someone";
  const msg = e => (e && e.message) || String(e);
  const signed = n => (n > 0 ? "+" : n < 0 ? "−" : "") + Math.abs(n);
  function cardChip(id) {
    const s = el("span", "row"); s.style.gap = "2px"; s.style.display = "inline-flex";
    s.append(el("b", null, id[0] === "T" ? "10" : id[0]), CT.suitSvg(id[1]));
    return s;
  }

  const store = {
    async get(k) { try { return crew ? await crew.storage.get(k) : JSON.parse(localStorage.getItem("sahra." + k) || "null"); } catch { return null; } },
    async set(k, v) { try { if (crew) await crew.storage.set(k, v); else localStorage.setItem("sahra." + k, JSON.stringify(v)); } catch { } },
  };

  function note(text, kind) {
    const box = $("notes");
    while (box.children.length >= 3) box.firstElementChild.remove();
    const n = el("div", "note " + (kind || ""), text);
    box.append(n);
    setTimeout(() => n.remove(), 2800);
  }

  // ---------- state
  let screen = "home", game = "tarneeb", opts = {}, me = null, task = DEFAULT_TASK, editingTask = false;
  let net = null, room = null;          // the party and the room's setup ({game, opts, seats}) while in a room
  let table = null;                     // the table host (solo, or the room's host)
  let view = null, mySeat = 0;          // the latest view of the game, and my seat (-1 watching)
  let selected = new Set(), dbl = new Set();
  let team = [], invites = [], lobbyError = "", picking = null;
  const dismissed = new Set();

  for (const g of Object.keys(GAMES)) { opts[g] = {}; for (const o of GAMES[g].opts) opts[g][o.key] = o.def; }

  // ---------- screens
  function setScreen(name) {
    screen = name;
    $("home").hidden = name !== "home";
    $("lobby").hidden = name !== "lobby";
    $("table").hidden = name !== "table";
    if (name !== "home") stopLooking();
    renderInvite();
    if (name === "home") renderHome();
    if (name !== "table") { closeMenu(); }
  }

  // ---------- home
  const tiles = new Map();
  function buildHome() {
    const box = $("games");
    for (const [key, g] of Object.entries(GAMES)) {
      const b = el("button", "game"); b.type = "button"; b.setAttribute("aria-pressed", "false");
      const art = el("div", "art" + (key === "dama" ? " wood" : ""));
      art.append(...artFor(key));
      const t = el("div", "txt"); t.append(el("b", null, g.name), el("span", null, g.blurb));
      b.append(art, t);
      b.onclick = () => { game = key; store.set("game", key); renderHome(); };
      b.ondblclick = () => playSolo();
      box.append(b);
      tiles.set(key, b);
    }
    $("play").onclick = () => playSolo();
    $("hostBtn").onclick = () => openRoom();
    $("joinBtn").onclick = () => looking ? stopLooking() : startLooking();
  }

  function mini(id, x, y, r) {
    const m = el("div", "mini");
    if (!id) m.classList.add("back");
    else { m.append(el("span", "r " + id[1], id[0] === "T" ? "10" : id[0]), CT.suitSvg(id[1])); m.classList.add(id[1]); }
    m.style.left = x + "%"; m.style.top = y + "px"; m.style.transform = `rotate(${r}deg)`;
    return m;
  }
  function artFor(key) {
    if (key === "tarneeb") return [mini("AS", 22, 28, -14), mini("KH", 38, 20, -4), mini("JD", 54, 22, 7), mini(null, 68, 30, 16)];
    if (key === "leekha") return [mini("QS", 30, 22, -10), mini("TD", 48, 18, 4), mini("7H", 64, 26, 14)];
    if (key === "trix") return [mini("KH", 26, 22, -12), mini("QD", 42, 16, -3), mini("QC", 56, 18, 6), mini("JS", 70, 26, 14)];
    const b = el("div", "minib");
    const pat = "bbbb" + "...." + ".w.." + "wwww";
    for (const ch of pat) b.append(el("i", ch === "b" ? "b" : ch === "w" ? "w" : ""));
    return [b];
  }

  function renderHome() {
    for (const [key, b] of tiles) b.setAttribute("aria-pressed", key === game ? "true" : "false");
    const box = $("opts"), g = GAMES[game];
    box.replaceChildren();
    const r = el("div", "row");
    for (const o of g.opts) r.append(el("span", "sec", o.label.toUpperCase()), seg(o, opts[game][o.key], v => { opts[game][o.key] = v; store.set("opts", opts); renderHome(); }));
    box.append(r, rich(el("div", "about"), g.about));
    const can = !!(crew && me && me.accountId && typeof RTCPeerConnection === "function");
    $("hostBtn").hidden = !can; $("joinBtn").hidden = !can;
    renderTaskLine();
  }

  function seg(o, value, set) {
    const s = el("div", "seg"); s.setAttribute("role", "group"); s.setAttribute("aria-label", o.label);
    o.values.forEach((v, i) => {
      const b = el("button", null, o.names ? o.names[i] : String(v)); b.type = "button";
      b.setAttribute("aria-pressed", v === value ? "true" : "false");
      b.onclick = () => set(v);
      s.append(b);
    });
    return s;
  }

  function renderTaskLine() {
    const line = $("taskLine");
    line.hidden = !crew;
    if (!crew) return;
    line.replaceChildren();
    if (editingTask) {
      const input = el("input", "field"); input.value = task; input.setAttribute("aria-label", "Task key");
      const done = async () => {
        const k = input.value.trim().toUpperCase();
        if (!KEY.test(k)) { input.focus(); note("That isn't a task key", "warn"); return; }
        task = k; editingTask = false; await store.set("task", k); stopLooking(); renderTaskLine();
      };
      input.onkeydown = e => { if (e.key === "Enter") done(); if (e.key === "Escape") { editingTask = false; renderTaskLine(); } };
      line.append(el("span", null, "Rooms on"), input, btn("Save", "", done));
      setTimeout(() => input.focus(), 0);
    } else {
      const open = el("button", "link", task); open.type = "button"; open.onclick = () => crew.openIssue(task);
      const change = el("button", "link", "Change"); change.type = "button"; change.onclick = () => { editingTask = true; renderTaskLine(); };
      line.append(el("span", null, "Rooms on"), open, el("span", null, "·"), change);
    }
  }

  // ---------- playing: solo, or the host's table
  function myId() { return (me && me.accountId) || "me"; }
  function myName() { return (me && me.name) || "You"; }

  function playSolo() {
    const n = R.GAMES[game].seats;
    const seats = [myId(), ...new Array(n - 1).fill(null)];
    startTable({ game, opts: opts[game], seats }, { [myId()]: myName() });
  }

  function startTable(setup, names) {
    if (table) table.close();
    const E = ENGINES[setup.game];
    resetTable(setup.game);
    setScreen("table");
    table = window.SahraTable.create({
      engine: E, seed: ((Math.random() * 4294967294) >>> 0) + 1, opts: setup.opts, seats: setup.seats, players: names, room: !!net,
      dealer: Math.floor(Math.random() * 4), pace: debug ? Number(new URLSearchParams(location.search).get("pace")) || 1 : 1,
      watchers: net ? net.players().map(p => p.id).filter(id => !setup.seats.includes(id)) : [],
      show: (seat, v) => {
        const id = seat >= 0 ? table.seats[seat] : null;
        if (seat >= 0 && id === myId()) return show(v);
        if (!net) return;
        if (seat >= 0) { if (id) net.sendTo(id, { t: "view", v }); }
        else for (const p of net.players()) if (p.id !== myId() && !table.seats.includes(p.id)) net.sendTo(p.id, { t: "view", v });
      },
    });
    if (!setup.seats.includes(myId())) show(table.view(-1));
    table.start();
  }

  /** A move of mine: to my own table, or to the host. */
  function act(a) {
    if (table) {
      const err = table.act(mySeat, a);
      if (err && err !== "not now") note(err, "warn");
    } else if (net) net.broadcast({ t: "act", a });
  }

  // ---------- the table on screen
  let cards = null, dama = null, shownGame = null;
  function resetTable(g) {
    if (cards) cards.clear();
    if (dama) dama.clear();
    view = null; selected = new Set(); dbl = new Set(); shownGame = g; sheetKey = ""; promptKey = "";
    $("board").hidden = g !== "dama";
    $("prompt").classList.remove("show"); $("sheet").classList.remove("show");
  }

  function show(v) {
    if (!v || typeof v !== "object" || !ENGINES[v.game]) return;
    if (screen !== "table") setScreen("table");
    if (shownGame !== v.game || (view && view.table !== v.table)) resetTable(v.game);
    const was = view;
    view = v; mySeat = Number.isInteger(v.seat) ? v.seat : -1;
    if (v.game === "dama") {
      if (!dama) dama = window.SahraDamaBoard.create($("board"), $("grid"), $("seatsBox"), { move: (from, path) => act({ type: "move", from, path }) });
      dama.render(v);
    } else {
      if (!cards) cards = CT.create($("cards"), $("seatsBox"), { play: card => act({ type: "play", card }), toggle: pick });
      if (was && was.round !== v.round) { selected = new Set(); dbl = new Set(); }
      if (v.phase !== "pass") selected = new Set();
      if (was && was.round === v.round && was.phase === "bid" && v.phase === "bid" && v.summary && v.summary.redeal) note("Everyone passed: dealing again", "info");
      if (v.game === "tarneeb" && v.summary && v.summary.redeal && (!was || was.round !== v.round)) note("Everyone passed: dealing again", "info");
      cards.render(v, cardExtra(v, was));
    }
    hud(v);
    prompt(v);
    sheet(v);
    events(v, was);
  }

  /** What the card table needs besides the view: clicks, picks, bubbles and badges. */
  function cardExtra(v, was) {
    const legal = v.legal || [];
    const playable = new Set(legal.filter(a => a.type === "play").map(a => a.card));
    const passing = was && was.round === v.round && was.phase === "pass" && v.phase !== "pass";
    const pass = v.game === "leekha" && v.seat >= 0 ? { to: v.dir === 1 ? C.next(v.seat) : C.prev(v.seat), from: v.dir === 1 ? C.prev(v.seat) : C.next(v.seat) } : null;
    const lastRow = v.game === "trix" && v.phase === "trix" && v.last && v.last.winner < 0 ? new Set(v.last.cards.map(t => t.card)) : null;
    return {
      playable, dimOthers: playable.size > 0, picking: v.phase === "pass" && legal.some(a => a.type === "give"), selected,
      passTo: passing && pass ? pass.to : undefined, passFrom: passing && pass ? pass.from : undefined, hot: lastRow,
      turn: seat => turnOf(v, seat),
      meta: seat => seatMeta(v, seat),
      bubble: seat => bubbleOf(v, seat),
    };
  }

  function turnOf(v, seat) {
    if (v.phase === "play" || v.phase === "bid" || v.phase === "trump" || v.phase === "trix") return v.turn === seat;
    if (v.phase === "contract") return v.owner === seat;
    if (v.phase === "pass") return v.passed ? !v.passed[seat] : false;
    if (v.phase === "double") return (v.asking || []).includes(seat);
    return false;
  }

  function tag(text, cls) { return el("span", "tag2" + (cls ? " " + cls : ""), text); }

  function seatMeta(v, seat) {
    const out = [];
    if (v.room && v.players[seat].bot) out.push(tag("Bot")); // in a room, a bot's name could be a teammate's
    if (v.game === "tarneeb") {
      if (v.bid && v.bid.seat === seat) out.push(tag("Bid " + v.bid.n, "gold"));
      if (v.dealer === seat && v.phase === "bid") out.push(tag("Dealer"));
      if (v.phase === "play" || v.phase === "collect" || v.phase === "end") out.push(document.createTextNode(`${v.taken[seat]} trick${v.taken[seat] === 1 ? "" : "s"}`));
    } else if (v.game === "leekha") {
      for (const [card, by] of Object.entries(v.doubled || {})) if (by === seat) { const t = tag("", "red"); t.append(cardChip(card), document.createTextNode(" ×2")); out.push(t); }
      out.push(document.createTextNode(`${v.pts ? v.pts[seat] : 0} pts`));
    } else if (v.game === "trix") {
      if (v.owner === seat) out.push(tag("Kingdom", "gold"));
      for (const [card, by] of Object.entries(v.doubled || {})) if (by === seat) { const t = tag("", "red"); t.append(cardChip(card), document.createTextNode(" ×2")); out.push(t); }
      out.push(document.createTextNode(`${v.scores[seat]}`));
    }
    return out;
  }

  function bubbleOf(v, seat) {
    if (v.game === "tarneeb" && (v.phase === "bid" || v.phase === "trump") && v.bids && v.bids[seat] != null) return v.bids[seat] === "pass" ? "Pass" : String(v.bids[seat]);
    if (v.game === "leekha" && v.phase === "pass" && v.passed && v.passed[seat] && seat !== v.seat) return "Ready";
    return null;
  }

  // ---------- the score panel
  function hud(v) {
    const box = $("hud");
    box.replaceChildren();
    const t = el("div", "title");
    const menuBtn = el("button"); menuBtn.id = "menuBtn"; menuBtn.type = "button"; menuBtn.setAttribute("aria-label", "Menu");
    menuBtn.append(svgUse("dots", "0 0 16 16"));
    menuBtn.onclick = e => { e.stopPropagation(); toggleMenu(); };
    t.append(el("span", "grow", GAMES[v.game].name), menuBtn);
    box.append(t);
    const line = (label, value, cls) => { const l = el("div", "line" + (cls ? " " + cls : "")); l.append(el("span", null, label), el("b", null, String(value))); box.append(l); };
    const seat = v.seat >= 0 ? v.seat : 0, us = seat % 2;
    if (v.game === "leekha") {
      v.players.forEach((p, i) => line(i === v.seat ? "You" : first(p.name), v.scores[i], i === v.seat ? "us" : ""));
      box.append(el("div", "sub", `Ends at ${v.target} · fewest wins`));
    } else if (v.game === "tarneeb") {
      line("Us", v.scores[us], "us"); line("Them", v.scores[1 - us]);
      box.append(el("div", "sub", v.game === "tarneeb" ? `First to ${v.target}` : `Ends at ${v.target} · fewer wins`));
      if (v.game === "tarneeb" && v.trump) {
        const tr = el("span", "trump"); tr.append(CT.suitSvg(v.trump), document.createTextNode(`Trump · ${first(v.players[v.bid.seat].name)} ${v.bid.n}`));
        box.append(tr);
      }
    } else if (v.game === "trix") {
      if (v.teams) { line("Us", v.teamScores[us], "us"); line("Them", v.teamScores[1 - us]); }
      else v.players.forEach((p, i) => line(i === v.seat ? "You" : first(p.name), v.scores[i], i === v.seat ? "us" : ""));
      const owner = v.players[v.owner];
      box.append(el("div", "sub", `Kingdom ${Math.min(v.kingdom + 1, 4)} of 4 · ${v.owner === v.seat ? "yours" : first(owner.name) + "'s"}${v.contract ? " · " + CONTRACTS[v.contract].name : ""}`));
    } else if (v.game === "dama") {
      box.append(el("div", "sub", v.phase === "play" ? (v.turn === v.seat ? "Your move" : `${first(v.players[v.turn].name)} to move`) : "Game over"));
      if (v.quiet >= 40) box.append(el("div", "sub", `Draw in ${60 - v.quiet} moves without a capture`));
    }
  }

  function svgUse(id, box) {
    const NS = "http://www.w3.org/2000/svg", s = document.createElementNS(NS, "svg"), u = document.createElementNS(NS, "use");
    s.setAttribute("viewBox", box); s.setAttribute("aria-hidden", "true"); u.setAttribute("href", "#" + id); s.append(u);
    return s;
  }

  // ---------- the menu
  function toggleMenu() { const m = $("menu"); if (m.hidden) openMenu(); else closeMenu(); }
  function openMenu() {
    const m = $("menu");
    m.replaceChildren();
    const item = (text, fn) => { const b = el("button", null, text); b.type = "button"; b.setAttribute("role", "menuitem"); b.onclick = () => { closeMenu(); fn(); }; m.append(b); };
    if (net && net.role === "host") { item("Back to room", () => backToRoom()); item("Close room", () => leaveRoom()); }
    else if (net) item("Leave", () => leaveRoom());
    else { item("New game", () => playSolo()); item("Quit", () => quit()); }
    const h = $("hud").getBoundingClientRect();
    m.style.top = (h.bottom + 6) + "px";
    m.hidden = false;
    setTimeout(() => m.querySelector("button")?.focus(), 0);
  }
  function closeMenu() { $("menu").hidden = true; }
  addEventListener("click", e => { if (!$("menu").hidden && !$("menu").contains(e.target)) closeMenu(); });
  addEventListener("keydown", e => { if (e.key === "Escape") closeMenu(); });

  function quit() { if (table) table.close(); table = null; resetTable(null); setScreen("home"); }

  // ---------- the prompt: what you're asked to decide
  let promptKey = "";
  function prompt(v) {
    const box = $("prompt"), legal = v.legal || [];
    const key = [v.game, v.round, v.phase, v.turn, legal.map(a => a.type + (a.n || a.contract || "")).join(","), selected.size, [...dbl].join(","), (v.asking || []).join(","), (v.passed || []).join(",")].join("|");
    if (key === promptKey) return;
    promptKey = key;
    const q = (text) => el("div", "q", text), hint = text => el("div", "hint", text);
    const parts = [];
    const has = t => legal.some(a => a.type === t);
    if (v.phase === "bid" && has("bid")) {
      const row = el("div", "opts2");
      for (let n = 7; n <= 13; n++) {
        const ok = legal.some(a => a.type === "bid" && a.n === n);
        const b = el("button", "num", String(n)); b.type = "button"; b.disabled = !ok; b.onclick = () => act({ type: "bid", n });
        row.append(b);
      }
      const p = el("button", "num", "Pass"); p.type = "button"; p.onclick = () => act({ type: "pass" });
      row.append(p);
      parts.push(q(v.bid ? `Beat ${v.bid.n}, or pass` : "Your bid"), row);
    } else if (v.phase === "trump" && has("trump")) {
      const row = el("div", "opts2");
      for (const s of C.SUITS) { const b = el("button", "suitbtn"); b.type = "button"; b.setAttribute("aria-label", SUITS[s]); b.append(CT.suitSvg(s)); b.onclick = () => act({ type: "trump", suit: s }); row.append(b); }
      parts.push(q(`You won the bid at ${v.bid.n}. Pick the trump`), row);
    } else if (v.phase === "pass" && has("give")) {
      const to = v.players[v.dir === 1 ? C.next(v.seat) : C.prev(v.seat)];
      const go = btn(selected.size === 3 ? "Pass" : `Pick ${3 - selected.size} more`, "primary", () => { act({ type: "give", cards: [...selected] }); });
      go.disabled = selected.size !== 3;
      parts.push(q(`Pick 3 cards to pass ${v.dir === 1 ? "right" : "left"} to ${first(to.name)}`), go);
    } else if (v.phase === "pass") {
      const left = v.players.filter((p, i) => !v.passed[i]).map(p => first(p.name));
      parts.push(hint(`Waiting for ${list(left)} to pass`));
    } else if (v.phase === "double" && has("double")) {
      const cards = legal.find(a => a.type === "double").cards;
      const worth = c => v.game === "leekha" ? (c === "QS" ? "26" : "20") : (c === "KH" ? "150" : "50");
      if (cards.length === 1) {
        const c = cards[0];
        const row = el("div", "opts2");
        row.append(btn("Double", "primary", () => act({ type: "double", cards: [c] })), btn("No", "", () => act({ type: "double", cards: [] })));
        const qq = el("div", "q"); qq.append(document.createTextNode("Double your "), cardChip(c), document.createTextNode("?"));
        parts.push(qq, hint(v.game === "leekha" ? `Everyone sees it. Whoever takes it gets ${worth(c)} points.` : `Everyone sees it. Whoever takes it loses ${worth(c)}, and you gain ${c === "KH" ? 75 : 25}.`), row);
      } else {
        const row = el("div", "opts2");
        for (const c of cards) {
          const b = el("button", "toggle"); b.type = "button"; b.setAttribute("aria-pressed", dbl.has(c) ? "true" : "false");
          b.append(cardChip(c)); b.onclick = () => { dbl.has(c) ? dbl.delete(c) : dbl.add(c); prompt(view); };
          row.append(b);
        }
        const go = el("div", "opts2"); go.append(btn(dbl.size ? `Double ${dbl.size}` : "No doubles", "primary", () => { act({ type: "double", cards: [...dbl] }); dbl = new Set(); }));
        parts.push(q("Pick the cards to double"), hint("Everyone sees them. Whoever takes a doubled card loses double, and you gain its value."), row, go);
      }
    } else if (v.phase === "double") {
      // No names: who may double would give away who holds the cards.
      parts.push(hint("Waiting for doubles"));
    } else if (v.phase === "contract" && has("contract")) {
      const row = el("div", "opts2");
      for (const [k, c] of Object.entries(CONTRACTS)) {
        const ok = legal.some(a => a.contract === k);
        const b = el("button", "contract"); b.type = "button"; if (!ok) b.setAttribute("aria-disabled", "true");
        const ic = el("div", "ic"); ic.append(...c.icon());
        b.append(ic, el("b", null, c.name), el("span", null, ok ? c.note : "Played"));
        b.onclick = () => { if (ok) act({ type: "contract", contract: k }); };
        row.append(b);
      }
      parts.push(q("Your kingdom: pick a contract"), row);
    } else if (v.phase === "contract") {
      parts.push(hint(`${first(v.players[v.owner].name)} is picking a contract`));
    } else if (v.phase === "trix" && has("pass")) {
      parts.push(q("Nothing fits"), btn("Pass", "primary", () => act({ type: "pass" })));
    }
    if (!parts.length) { box.classList.remove("show"); return; }
    box.replaceChildren(...parts);
    const g = cards && cards.geometry;
    box.style.bottom = g ? (g.ch * 1.12 + 26) + "px" : "160px";
    box.style.top = "auto";
    box.classList.add("show");
    const focus = box.querySelector("button:not(:disabled)");
    if (focus && document.activeElement === document.body) focus.focus({ preventScroll: true });
  }

  const list = names => names.length <= 1 ? (names[0] || "") : names.slice(0, -1).join(", ") + " and " + names[names.length - 1];

  function pick(card) {
    if (!view || view.phase !== "pass") return;
    if (selected.has(card)) selected.delete(card);
    else if (selected.size < 3) selected.add(card);
    show(view);
  }

  // ---------- the sheet: a round's tally, the game's end
  let sheetKey = "";
  function sheet(v) {
    const box = $("sheet");
    const end = v.phase === "end", over = v.phase === "over" || (v.game === "dama" && v.over);
    const key = `${v.game}|${v.round}|${v.phase}|${(v.ready || []).join()}`;
    if (!end && !over) { box.classList.remove("show"); sheetKey = ""; return; }
    if (key === sheetKey) return;
    sheetKey = key;
    const parts = [];
    const won = (v.winners || []).includes(v.seat);
    if (over) {
      parts.push(svgUse("trophy", "0 0 100 100"));
      parts[0].setAttribute("class", "trophy");
      const who = (v.winners || []).map(i => i === v.seat ? "You" : first(v.players[i].name));
      parts.push(el("h2", null, v.game === "dama" && !(v.winners || []).length ? "A draw" : won ? (who.length > 1 ? "You and " + list(who.filter(w => w !== "You")) + " win!" : "You win!") : `${list(who)} win${who.length > 1 ? "" : "s"}`));
      if (v.game === "dama") parts.push(el("p", null, v.reason === "resigned" ? "The other side resigned." : v.reason === "draw" ? "No way left to win for either side." : "No moves left for the other side."));
    } else parts.push(el("h2", null, roundTitle(v)));
    if (v.game !== "dama") parts.push(tally(v, over));
    if (end && v.summary) { const p = roundNote(v); if (p) parts.push(el("p", null, p)); }
    const row = el("div", "row");
    if (end) {
      if ((v.legal || []).some(a => a.type === "ready")) row.append(btn("Continue", "primary", () => act({ type: "ready" })));
      else {
        const wait = v.players.filter((p, i) => !p.bot && !v.ready[i]).map(p => first(p.name));
        row.append(el("span", "waitfor", wait.length ? `Waiting for ${list(wait)}` : "Next round…"));
      }
    } else {
      if (!net) { row.append(btn("Again", "primary", () => playSolo()), btn("Menu", "", () => quit())); }
      else if (net.role === "host") row.append(btn("Again", "primary", () => startGame()), btn("Room", "", () => backToRoom()));
      else row.append(el("span", "waitfor", "Waiting for the host"), btn("Leave", "", () => leaveRoom()));
    }
    parts.push(row);
    box.replaceChildren(...parts);
    box.classList.add("show");
    setTimeout(() => box.querySelector(".btn.primary")?.focus({ preventScroll: true }), 50);
  }

  function roundTitle(v) {
    const s = v.summary || {};
    if (v.game === "tarneeb") return `${s.made ? "Made it" : "Fell short"}: ${first(v.players[s.bid.seat].name)} bid ${s.bid.n}`;
    if (v.game === "leekha") return `Round ${v.round + 1}`;
    if (v.game === "trix") return `${CONTRACTS[s.contract].name} · ${first(v.players[s.owner].name)}'s kingdom`;
    return "";
  }

  function roundNote(v) {
    const s = v.summary;
    if (v.game === "tarneeb") return `Took ${s.took[C.team(s.bid.seat)]} of 13${s.made ? "" : `: −${s.bid.n === 13 ? 16 : s.bid.n}`}.`;
    if (v.game === "leekha") {
      const who = (s.leekhas || []).filter(l => l.seat != null).map(l => `${l.card === "QS" ? "Q♠" : "10♦"}${s.doubled[l.card] != null ? " (doubled)" : ""} to ${first(v.players[l.seat].name)}`);
      return who.length ? who.join(" · ") : "";
    }
    if (v.game === "trix" && s.contract === "trix") return "Out first: " + s.finish.map(i => first(v.players[i].name)).join(", ");
    return "";
  }

  function tally(v, over) {
    const box = el("div", "tally");
    const bad = v.game === "leekha"; // Leekha's points count against you
    const row = (name, delta, total, win) => {
      const r = el("div", "r" + (win ? " win" : ""));
      r.append(el("span", "nm", name));
      const good = bad ? delta < 0 : delta > 0, worse = bad ? delta > 0 : delta < 0;
      r.append(el("span", "d " + (good ? "up" : worse ? "down" : ""), over || delta == null ? "" : signed(delta)));
      r.append(el("span", "t", String(total)));
      box.append(r);
    };
    const s = v.summary || {}, w = new Set(v.winners || []);
    const seat = v.seat >= 0 ? v.seat : 0, us = seat % 2;
    if (v.game === "tarneeb" || (v.game === "trix" && v.teams)) {
      const scores = v.game === "trix" ? v.teamScores : v.scores;
      const delta = v.game === "trix" ? (s.delta ? [s.delta[0] + s.delta[2], s.delta[1] + s.delta[3]] : [0, 0]) : (s.delta || [0, 0]);
      const names = t => `${first(v.players[t].name)} & ${first(v.players[t + 2].name)}`;
      for (const t of [us, 1 - us]) row((t === us ? "Us · " : "Them · ") + names(t), delta[t], scores[t], w.has(t));
    } else {
      const order = [0, 1, 2, 3].sort((a, b) => bad ? v.scores[a] - v.scores[b] : v.scores[b] - v.scores[a]); // the best first
      for (const i of order) row(i === v.seat ? "You" : v.players[i].name, s.delta ? s.delta[i] : 0, v.scores[i], w.has(i));
    }
    return box;
  }

  /** Notes for things that happen: a doubled card shown, someone leaving. */
  function events(v, was) {
    if (!was || was.game !== v.game) return;
    for (const [card, seat] of Object.entries(v.doubled || {})) {
      if (was.doubled && was.doubled[card] != null) continue;
      note(`${seat === v.seat ? "You" : first(v.players[seat].name)} doubled the ${CT.cardName(card)}`, "info");
    }
    if (v.players && was.players) v.players.forEach((p, i) => { if (p.bot && !was.players[i].bot) note(`${first(was.players[i].name)} left. A bot plays their seat`, "warn"); });
  }

  // ---------- rooms
  function setupNow() { return room; }

  function newParty() {
    return window.SahraParty.create({
      crew, issue: task, me: { id: myId(), name: myName() }, setup: setupNow,
      on: (e, d) => {
        if (e === "change") { if (net && net.role === "guest" && net.setup) room = net.setup; if (screen === "lobby") renderLobby(); }
        else if (e === "message") onMessage(d);
        else if (e === "error") { lobbyError = d; if (screen === "lobby") renderLobby(); else note(d, "warn"); }
        else if (e === "closed") roomClosed(d);
      },
    });
  }

  async function loadTeam() {
    try { team = ((await crew.context()).team || []).filter(m => m.accountId && m.accountId !== myId()); } catch { team = []; }
  }

  async function enterRoom(hosting, begin) {
    lobbyError = ""; picking = null;
    net = newParty();
    const mine = net;
    room = hosting ? { game, opts: { ...opts[game] }, seats: [myId()] } : null;
    setScreen("lobby"); renderLobby();
    try { await begin(mine); }
    catch (e) { if (net === mine) { net = null; room = null; mine.leave(); setScreen("home"); } note(msg(e), "warn"); }
    if (screen === "lobby") renderLobby();
  }

  function openRoom() {
    if (!crew || !me || net) return;
    loadTeam().then(() => { if (screen === "lobby") renderLobby(); });
    enterRoom(true, p => p.host(game));
  }

  function joinRoom(r) {
    if (!crew || !me || net) return;
    dismissed.add(r.id); invites = invites.filter(x => x.id !== r.id);
    enterRoom(false, p => p.join(r));
  }

  async function leaveRoom() {
    const p = net;
    net = null; room = null;
    if (table) { table.close(); table = null; }
    if (p) await p.leave();
    resetTable(null);
    setScreen("home");
  }

  function roomClosed(why) {
    if (!net) return;
    net = null; room = null;
    if (table) { table.close(); table = null; }
    if (why) note(why, "warn");
    resetTable(null);
    setScreen("home");
  }

  function onMessage(m) {
    if (!net) return;
    if (net.role === "host") {
      if (m.t === "act" && table) { const seat = table.seatOf(m.from); if (seat >= 0) table.act(seat, m.a); }
      else if (m.t === "leave") { if (table) table.leave(m.from); if (room) room.seats = room.seats.map(id => id === m.from ? null : id); if (screen === "lobby") renderLobby(); }
    } else {
      if (m.t === "view") show(m.v);
      else if (m.t === "back") { resetTable(null); setScreen("lobby"); renderLobby(); }
    }
  }

  /** Host: everyone to the table. */
  function startGame() {
    if (!net || net.role !== "host" || !room) return;
    const players = net.players().filter(p => p.state === "open");
    const n = R.GAMES[room.game].seats;
    room.seats = R.seat(players, room.seats, n);
    const names = {}; for (const p of players) names[p.id] = p.name;
    net.setState("playing");
    net.refresh();
    startTable(room, names);
  }

  function backToRoom() {
    if (!net || net.role !== "host") return;
    if (table) { table.close(); table = null; }
    net.setState("open");
    net.broadcast({ t: "back" });
    resetTable(null);
    setScreen("lobby"); renderLobby();
  }

  function renderLobby() {
    if (!net) return;
    const box = $("lobbyBox"), host = net.role === "host", hostName = net.room ? net.room.host.name : "the host";
    const keep = box.contains(document.activeElement) ? document.activeElement.dataset.key : null;
    box.replaceChildren();
    const head = el("div", "row");
    head.append(el("h2", null, host ? "Your table" : `${first(hostName)}'s table`), btn(host ? "Close" : "Leave", "", () => leaveRoom()));
    box.append(head);
    const players = net.players().filter(p => p.state === "open" || p.host);
    const g = room ? room.game : (net.room && net.room.game) || "tarneeb";
    const n = R.GAMES[g].seats;
    // Partners sit across in Tarneeb, and in Trix played in partners; Leekha is everyone for themself.
    const teams = n === 4 && (g === "tarneeb" || (g === "trix" && !!(room && room.opts.partners)));

    if (host) {
      const gs = el("div", "seg"); gs.setAttribute("role", "group"); gs.setAttribute("aria-label", "Game");
      for (const [k, info] of Object.entries(GAMES)) {
        const b = el("button", null, info.name); b.type = "button"; b.dataset.key = "g" + k;
        b.setAttribute("aria-pressed", k === g ? "true" : "false");
        b.onclick = () => { room.game = k; room.opts = { ...opts[k] }; game = k; picking = null; net.setGame(k); net.refresh(); renderLobby(); };
        gs.append(b);
      }
      box.append(gs);
      const or = el("div", "row");
      for (const o of GAMES[g].opts) or.append(el("span", "sec", o.label.toUpperCase()), seg(o, room.opts[o.key], v => { room.opts[o.key] = v; opts[g][o.key] = v; store.set("opts", opts); net.refresh(); renderLobby(); }));
      box.append(or);
    } else {
      box.append(el("div", "sec", `${GAMES[g].name.toUpperCase()}${room && room.opts && GAMES[g].opts[0] ? " · " + optText(g, room.opts) : ""}`));
    }

    // The seats: a little table. The host clicks two seats to swap them (pick your partner).
    const seats = R.seat(players, room ? room.seats : [], n);
    if (host) room.seats = seats;
    const t = el("div", "seats" + (n === 2 ? " two" : ""));
    const pos = n === 2 ? [[50, 78], [50, 22]] : [[50, 80], [86, 50], [50, 20], [14, 50]];
    seats.forEach((id, i) => {
      const p = players.find(x => x.id === id);
      const b = el("button", "lseat" + (host ? " can" : "") + (picking === i ? " picked" : "")); b.type = "button"; b.dataset.key = "s" + i;
      b.style.left = pos[i][0] + "%"; b.style.top = pos[i][1] + "%";
      const av = el("span", "av" + (p ? "" : " bot"), p ? CT.initials(p.name) : "B");
      if (p) av.style.background = AVATARS[CT.hash(p.id) % AVATARS.length];
      b.append(av, el("span", "nm", p ? (p.id === myId() ? `${first(p.name)} (you)` : p.name) : "Bot"));
      if (teams) b.append(el("span", "tm", i % 2 === 0 ? "TEAM A" : "TEAM B"));
      b.setAttribute("aria-label", `Seat ${i + 1}: ${p ? p.name : "bot"}`);
      if (host) b.onclick = () => {
        if (picking == null) picking = i;
        else { if (picking !== i) room.seats = R.swap(room.seats, picking, i); picking = null; net.refresh(); }
        renderLobby();
      };
      t.append(b);
    });
    box.append(t);
    const watching = players.filter(p => !seats.includes(p.id));
    if (watching.length) box.append(el("div", "watch", `Watching: ${watching.map(p => first(p.name)).join(", ")}`));
    if (host) box.append(el("p", "muted", n === 4 ? `Click two seats to swap them.${teams ? " Partners sit across." : ""} Bots play the empty seats.` : "Two play; anyone else watches. A bot plays an empty seat."));

    if (host) {
      const inRoom = new Set(net.players().map(p => p.id)), invited = new Set(net.room ? net.room.invited : []);
      const mates = team.filter(m => !inRoom.has(m.accountId));
      if (mates.length && net.players().length < R.MAX) {
        box.append(el("div", "sec", "INVITE TEAMMATES"));
        const listBox = el("div", "team");
        for (const m of mates) {
          const row = el("div", "mate"), av = el("span", "av", CT.initials(m.name));
          av.style.background = AVATARS[CT.hash(m.accountId) % AVATARS.length];
          const b = btn(invited.has(m.accountId) ? "Invited" : "Invite", "", null);
          b.disabled = invited.has(m.accountId) || !net.room; b.dataset.key = "i" + m.accountId;
          b.onclick = async () => {
            b.disabled = true; b.textContent = "Sending…";
            try { await net.invite([{ accountId: m.accountId, name: m.name }]); lobbyError = ""; }
            catch (e) { lobbyError = msg(e); }
            renderLobby();
          };
          row.append(av, el("span", "nm", m.name), b);
          listBox.append(row);
        }
        box.append(listBox);
      } else if (!team.length) box.append(el("p", "muted", "Your Crew team list is empty. Add teammates in Crew's Settings to invite them."));
      const go = btn("Start", "primary", () => startGame());
      go.dataset.key = "start";
      go.disabled = !net.room || net.connecting() > 0;
      box.append(go);
    } else box.append(el("p", "muted", players.length ? `Waiting for ${first(hostName)} to start…` : "Asking the host to let you in…"));
    if (lobbyError) box.append(el("p", "bad", lobbyError));
    if (keep) box.querySelector(`[data-key="${CSS.escape(keep)}"]`)?.focus();
  }

  function optText(g, o) {
    const d = GAMES[g].opts[0], v = o[d.key];
    return `${d.label} ${d.names ? d.names[d.values.indexOf(v)] || "" : v}`.toUpperCase();
  }

  // ---------- an invite on the home screen
  function renderInvite() {
    const bar = $("inviteBar"), r = invites.find(x => !dismissed.has(x.id));
    bar.hidden = !(r && screen === "home" && !net);
    if (bar.hidden) return;
    $("inviteText").replaceChildren(el("b", null, r.host.name), document.createTextNode(` invited you to ${GAMES[r.game].name}`));
    $("inviteJoin").onclick = () => joinRoom(r);
    $("inviteNo").onclick = () => { dismissed.add(r.id); renderInvite(); };
  }

  // Rooms are looked up on Jira only after Join is pressed: every 2 s for 2 minutes, or until an invite turns up
  // (the same as Backlog and Bug Hop). Nothing calls Jira for rooms before that.
  const LOOK_EVERY = 2000, LOOK_FOR = 120000;
  let looking = null, checking = false;
  function startLooking() {
    if (!crew || !me || net) return;
    stopLooking();
    dismissed.clear(); invites = [];
    looking = { until: Date.now() + LOOK_FOR, timer: setInterval(checkInvites, LOOK_EVERY) };
    renderJoin(); renderInvite(); checkInvites();
  }
  function stopLooking() { if (!looking) return; clearInterval(looking.timer); looking = null; renderJoin(); }
  function renderJoin() {
    const b = $("joinBtn");
    b.classList.toggle("on", !!looking);
    b.setAttribute("aria-pressed", looking ? "true" : "false");
    b.textContent = looking ? "Looking… Stop" : "Join";
  }
  async function checkInvites() {
    if (!looking || checking || net || screen !== "home" || document.hidden) return;
    if (Date.now() > looking.until) { stopLooking(); note("No table invites you yet. Ask the host to invite you, then press Join.", "warn"); return; }
    checking = true;
    try { invites = await window.SahraParty.invites(crew, task, myId()); } catch { }
    finally { checking = false; }
    if (!looking) return;
    if (invites.some(r => !dismissed.has(r.id))) stopLooking();
    renderInvite();
  }

  // ---------- layout
  let resizeT = null;
  addEventListener("resize", () => {
    clearTimeout(resizeT);
    resizeT = setTimeout(() => { if (cards) cards.layout(); if (dama) dama.layout(); if (view) { promptKey = ""; prompt(view); } }, 60);
  });
  addEventListener("keydown", e => {
    if (screen !== "table" || !view || e.target.closest("input")) return;
    if (e.key === "Enter" && $("sheet").classList.contains("show")) { const b = $("sheet").querySelector(".btn.primary"); if (b && document.activeElement !== b) { e.preventDefault(); b.click(); } }
  });

  if (debug) window.__sahra = { view: () => view, table: () => table, act, show, net: () => net };

  // ---------- start
  buildHome();
  setScreen("home");
  if (crew) crew.ready().catch(() => { });
  (async () => {
    const g = await store.get("game"); if (g && GAMES[g]) game = g;
    const o = await store.get("opts");
    if (o && typeof o === "object") for (const k of Object.keys(GAMES)) if (o[k] && typeof o[k] === "object") for (const d of GAMES[k].opts) if (d.values.includes(o[k][d.key])) opts[k][d.key] = o[k][d.key];
    if (crew) {
      try { const k = await store.get("task"); if (typeof k === "string" && KEY.test(k)) task = k.toUpperCase(); } catch { }
      try { me = (await crew.context()).user || null; } catch { }
      crew.on("theme", () => { });
    }
    renderHome();
  })();
})();
