"use strict";
/* Command Room's page: the lobby, the view of the battle and your orders. The battle itself is in sim.js; it moves only
   by ticks and orders, so in a live match every PC plays the same one and only the orders travel (room.js). */
(() => {
  const crew = window.crew, Maps = window.CommandMaps, S = window.CommandSim, Bot = window.CommandBot, A = window.CommandArt, R = window.CommandNet, $ = id => document.getElementById(id);
  const TASK = "INSTRUCT-1127", N = S.N; // the team's game task, shared with the other gallery games
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const button = (cls, text, click) => { const b = el("button", cls, text); b.type = "button"; b.onclick = click; return b; };
  const first = n => String(n || "Someone").trim().split(/\s+/)[0], number = n => Math.floor(n).toLocaleString("en-US"), time = t => { const s = Math.floor(t / S.TICKS); return `${String(Math.floor(s / 60)).padStart(2, "0")}:${String(s % 60).padStart(2, "0")}`; };
  const AVATAR = ["info", "ok", "review", "accent-text", "warn"], CAP = s => s[0].toUpperCase() + s.slice(1);
  let me = null, team = [], net = null, invites = [], B = null;
  const no = new Set();
  let M = R.setup({ map: "river", slots: [] });

  let toastT = 0;
  function toast(text, bad) { const t = $("toast"); t.textContent = text; t.classList.toggle("error", !!bad); t.hidden = false; clearTimeout(toastT); toastT = setTimeout(() => { t.hidden = true; }, 3000); }

  // ---------- the lobby
  const myId = () => me && me.accountId ? me.accountId : "me", hosting = () => !net || net.role !== "guest";
  const mine = () => ({ id: myId(), name: me && me.name || "You", bot: "", colour: 0, team: 1 });
  const freeColour = () => [0, 1, 2, 3].find(c => !M.slots.some(s => s.colour === c)) ?? 0;
  function changed() {
    if (hosting()) crew.storage.set("match", { map: M.map, ore: M.ore, speed: M.speed, fog: M.fog, win: M.win, bots: M.slots.filter(s => s.bot).map(s => ({ bot: s.bot, team: s.team })) }).catch(() => {});
    if (net && net.role === "host") net.broadcast({ t: "setup", ...M }); drawLobby();
  }
  function drawLobby() {
    const can = hosting(), wait = net && net.role === "guest" && !M.slots.length;
    $("solo").setAttribute("aria-pressed", !net); $("mates").setAttribute("aria-pressed", !!net); $("solo").disabled = $("mates").disabled = !can; $("go").hidden = !can;
    $("people").replaceChildren(...M.slots.map((s, i) => {
      const li = el("li"), you = s.id === myId(), av = el("span", "av" + (s.bot ? " bot g" : ""), s.bot ? "\uE99A" : s.name[0].toUpperCase()), w = el("div", "grow"), c = button("colour", "", () => { let n = s.colour; do n = (n + 1) % 4; while (n !== s.colour && M.slots.some(x => x.colour === n)); if (n === s.colour) { const o = M.slots[(i + 1) % M.slots.length]; n = o.colour; o.colour = s.colour; } s.colour = n; changed(); });
      av.style.setProperty("--c", `var(--${AVATAR[i]})`); av.setAttribute("aria-hidden", "true"); w.append(el("b", "", you ? "You" : s.bot ? "Bot" : s.name), el("small", "", s.bot ? CAP(s.bot) : i === 0 && net ? "Host" : you ? "" : "Ready"));
      c.style.setProperty("--c", R.COLOURS[s.colour]); c.setAttribute("aria-label", `Colour of ${s.bot ? "bot" : s.name}`); c.disabled = !can;
      const pickOf = (list, now, label, set) => { const x = el("select", "field"); for (const [v, t] of list) { const o = el("option", "", t); o.value = v; x.append(o); } x.value = now; x.disabled = !can; x.setAttribute("aria-label", label); x.onchange = () => { set(x.value); changed(); }; return x; };
      li.append(av, w, c); if (s.bot) li.append(pickOf(R.LEVELS.map(l => [l, CAP(l)]), s.bot, "Bot's level", v => { s.bot = v; })); li.append(pickOf([1, 2, 3, 4].map(t => [t, `Team ${t}`]), s.team, `Team of ${s.bot ? "bot" : s.name}`, v => { s.team = +v; }));
      const d = button("drop g", "\uE711", () => { M.slots.splice(i, 1); changed(); }); d.setAttribute("aria-label", "Remove bot"); d.hidden = !s.bot || !can; li.append(d); return li;
    }), ...(wait ? [el("li", "muted", "Joining the room")] : []));
    $("addBot").hidden = !can; $("addBot").disabled = M.slots.length >= 4; $("inviteBtn").hidden = !net || !can; $("inviteBtn").disabled = !net || !net.room || M.slots.filter(s => s.id).length >= 4; $("leave").hidden = can;
    const p = R.problem(M); $("go").disabled = !!p || (net && net.connecting() > 0); $("note").textContent = can ? p : wait ? "" : `${first(net.room.host.name)} starts the battle.`;
    const row = (label, list, now, set) => { const d = el("div"), g = el("div", "seg"); g.setAttribute("role", "group"); g.setAttribute("aria-label", label); for (const [v, t] of list) { const b = button("", t, () => { set(v); changed(); }); b.setAttribute("aria-pressed", v === now); b.disabled = !can; g.append(b); } d.append(el("span", "", label), g); return d; };
    $("match").replaceChildren(row("Starting ore", R.ORE.map(o => [o, number(o)]), M.ore, v => { M.ore = v; }), row("Speed", Object.keys(R.SPEEDS).map(s => [s, CAP(s)]), M.speed, v => { M.speed = v; }), row("Fog of war", [[true, "On"], [false, "Off"]], M.fog, v => { M.fog = v; }), row("Win by", [["hq", "Destroy the HQ"], ["all", "Destroy all"]], M.win, v => { M.win = v; }));
    $("maps").replaceChildren(...Maps.LIST.map(m => { const b = button("", "", () => { M.map = m.id; changed(); }), c = el("canvas"); c.width = 400; c.height = 200; plan(c, m.id); b.append(c, m.name); b.setAttribute("aria-pressed", M.map === m.id); b.disabled = !can; return b; }));
    const m = Maps.byId(M.map); plan($("bigMap"), M.map, M.slots); $("mapName").textContent = m.name; $("mapAbout").textContent = `Up to 4 players · ${m.about.toLowerCase()}`;
  }
  /** A small picture of a map; with the players, their colours at their starts. */
  const plans = new Map();
  function plan(c, id, slots) {
    if (!plans.has(id)) { const w = { map: id, ...Maps.build(id) }, g = A.ground(w), x = g.getContext("2d"); for (let t = 0; t < N * N; t++) if (w.ore[t]) A.ore(x, t % N, Math.floor(t / N), w.ore[t]); for (const p of A.scenery(w)) A.prop(x, p); const s = A.make(1192, 596), q = s.getContext("2d"); q.imageSmoothingQuality = "high"; q.drawImage(g, 0, 0, 1192, 596); plans.set(id, s); }
    const g = c.getContext("2d"); g.clearRect(0, 0, c.width, c.height); g.imageSmoothingQuality = "high"; g.drawImage(plans.get(id), 0, 0, c.width, c.height);
    (slots || []).forEach((s, i) => { const [x, y] = A.iso(Maps.STARTS[i][0] + 2, Maps.STARTS[i][1] + 2), k = c.width / (N * A.TX * 2); g.beginPath(); g.arc((x + N * A.TX) * k, y * k, 13, 0, 7); g.fillStyle = R.COLOURS[s.colour]; g.fill(); g.lineWidth = 3; g.strokeStyle = "#fff"; g.stroke(); });
  }
  $("addBot").onclick = () => { M.slots.push({ id: "", name: "Bot", bot: "medium", colour: freeColour(), team: M.slots.some(s => s.team === 2) && net ? 1 : 2 }); changed(); };
  $("go").onclick = () => {
    if (!hosting() || R.problem(M)) return; const m = { t: "start", ...R.setup(M), seed: crypto.getRandomValues(new Uint32Array(1))[0] };
    if (net) { net.setState("playing"); net.broadcast(m); } begin(m);
  };

  // ---------- live rooms
  const live = () => !!(me && me.accountId && typeof RTCPeerConnection === "function");
  function party() {
    const p = CrewParty.create({ crew, issue: TASK, room: R, me: { id: me.accountId, name: me.name || "Someone" }, on: (e, d) => {
      if (net !== p) return;
      if (e === "change") { if (p.role === "host" && !B) gather(); else if (!B) drawLobby(); }
      else if (e === "message") heard(d);
      else if (e === "error") toast(d, true);
      else if (e === "closed") { net = null; if (B && !B.over) stop("The battle is over", d || "The host left."); else if (!B) { if (d) toast(d, true); alone(); } }
    } });
    return p;
  }
  /** The host's list follows who is in the room; a newcomer takes a bot's place when the table is full. */
  function gather() {
    const here = net.players().filter(p => p.host || p.state === "open"), ids = new Set(here.map(p => p.id)); M.slots = M.slots.filter(s => s.bot || ids.has(s.id));
    for (const p of here) if (!M.slots.some(s => s.id === p.id)) { if (M.slots.length >= 4) { const i = M.slots.findIndex(s => s.bot); if (i >= 0) M.slots.splice(i, 1); else continue; } M.slots.push({ id: p.id, name: p.name, bot: "", colour: freeColour(), team: M.slots.some(s => s.team === 2) ? 1 : 2 }); }
    changed();
  }
  function heard(m) {
    if (m.t === "setup" && net.role === "guest" && !B) { const { t, from, ...s } = m; M = s; drawLobby(); }
    else if (m.t === "start" && net.role === "guest" && !B) { M = R.setup(m); begin(m); }
    else if (!B || !B.live) return;
    else if (m.t === "orders" && net.role === "host") { const i = B.ids.indexOf(m.from); if (i >= 0) for (const c of m.c) B.pending.push([i, c]); }
    else if (m.t === "turn" && net.role === "guest") B.turns.push(m);
    else if (m.t === "leave" && net.role === "host") { const i = B.ids.indexOf(m.from); if (i >= 0) { B.pending.push([i, { t: "left" }]); note(`${first(B.slots[i].name)} left. A bot plays on for them.`); } }
    else if (m.t === "sum" && net.role === "host") { const had = B.sums.get(m.n); if (had != null && had !== m.h) { net.broadcast({ t: "ended" }); stop("The battle stopped", "The two PCs no longer showed the same battle."); } }
    else if (m.t === "ended") stop("The battle stopped", "The two PCs no longer showed the same battle.");
  }
  function alone() { const p = net; net = null; M.slots = [mine(), ...M.slots.filter(s => s.bot)].slice(0, 4); M.slots.forEach((s, i) => { if (i && s.colour === 0) s.colour = freeColour(); }); if (M.slots.length < 2) M.slots.push({ id: "", name: "Bot", bot: "easy", colour: freeColour(), team: 2 }); drawLobby(); if (p) p.leave(); look(); }
  $("solo").onclick = () => { if (net) alone(); }; $("leave").onclick = alone;
  $("mates").onclick = async () => {
    if (net) return; if (!live()) return toast("Connect Jira in Crew's Settings first.", true);
    const p = net = party(); $("invite").hidden = true; M.slots = [mine()]; drawLobby();
    try { await p.host(); if (net === p) drawLobby(); } catch (e) { if (net === p) { toast(e.message, true); alone(); } }
  };
  $("inviteBtn").onclick = () => {
    const mates = team.filter(p => !M.slots.some(s => s.id === p.accountId)), asked = new Set(net.room.invited);
    $("mateList").replaceChildren(...mates.map(p => { const li = el("li"), b = button("btn", asked.has(p.accountId) ? "Invited" : "Invite", async () => { b.disabled = true; try { await net.invite([{ accountId: p.accountId, name: p.name }]); b.textContent = "Invited"; } catch (e) { b.disabled = false; toast(e.message, true); } }); b.disabled = asked.has(p.accountId); li.append(el("span", "", p.name), b); return li; }));
    if (!mates.length) $("mateList").append(el("li", "muted", team.length ? "Everyone is here." : "Add teammates in Crew's Settings to invite them.")); $("mateBox").showModal();
  };
  let looking = false;
  async function look() { if (looking || B || net || !live() || document.hidden) return; looking = true; try { invites = await CrewParty.invites(crew, TASK, me.accountId, R); } catch { /* next time */ } looking = false; const r = invites.find(x => !no.has(x.id)); $("invite").hidden = !r || !!net; if (!r) return; $("inviteT").textContent = `${r.host.name} invited you to a battle`; $("inviteNo").onclick = () => { no.add(r.id); $("invite").hidden = true; }; $("inviteYes").onclick = () => join(r); }
  function join(r) { if (net) return; no.add(r.id); $("invite").hidden = true; const p = net = party(), was = M; M = { ...M, slots: [] }; p.join(r).catch(e => { if (net === p) { toast(e.message, true); M = was; alone(); } }); drawLobby(); }

  // ---------- a battle: its clock
  function begin(m) {
    const w = S.create({ map: m.map, seed: m.seed, ore: m.ore, win: m.win, players: m.slots.map(s => ({ name: s.name, team: s.team, bot: s.bot })) }), i = Math.max(0, m.slots.findIndex(s => s.id === myId()));
    B = { w, setup: m, slots: m.slots, me: i, team: m.slots[i].team, colour: m.slots.map(s => R.COLOURS[s.colour]), ids: m.slots.map(s => s.id), live: !!net, host: !net || net.role === "host", ms: R.SPEEDS[m.speed], next: performance.now() + 400, last: performance.now(), pending: [], turns: [], sums: new Map(), paused: false, over: false,
      cam: { x: 0, y: 0, z: 1 }, pick: new Set(), groups: {}, mode: null, tab: "base", fx: [], vis: new Uint8Array(N * N), known: new Uint8Array(N * N), seen: new Set(), alarm: null, ground: A.ground(w), props: A.scenery(w), mouse: { x: 0, y: 0, in: false }, keys: new Set(), hover: null };
    $("lobby").hidden = true; $("game").hidden = false; $("paused").hidden = true; $("alert").hidden = true; $("pause").hidden = B.live; size(); look2(); cards(); home(); draw.last = 0; requestAnimationFrame(draw); $("view").focus();
    if (B.w.players.length && !B.live) note("Build a power plant first, then a refinery");
  }
  // The page's own timers slow down when its tab is hidden; a worker's don't, and the others in a live battle wait for the host.
  const beat = new Worker(URL.createObjectURL(new Blob(["setInterval(()=>postMessage(0),20)"], { type: "text/javascript" })));
  beat.onmessage = () => { if (B) pump(performance.now()); };
  function pump(now) {
    if (B.over || B.paused) return;
    if (B.host) {
      if (now - B.next > 3000) B.next = now;                                  // the PC slept: go on from here
      for (let i = 0; i < 6 && now >= B.next && !B.over; i++) { const c = B.pending.splice(0, 80); if (net && B.live) net.broadcast({ t: "turn", n: B.w.tick + 1, c }); advance(c, now); B.next += B.ms; }
    } else for (let i = 0; i < 12 && B.turns.length && (B.turns.length > 3 || now >= B.next); i++) { const t = B.turns.shift(); if (t.n !== B.w.tick + 1) continue; advance(t.c, now); B.next = now + B.ms * .9; if (!B || B.over) return; }
  }
  function advance(orders, now) {
    const w = B.w, ev = S.tick(w, orders, Bot.think); B.last = now;
    if (B.live && w.tick % 100 === 0) { const h = S.hash(w); if (B.host) { B.sums.set(w.tick, h); B.sums.delete(w.tick - 3000); } else net.broadcast({ t: "sum", n: w.tick, h }); }
    if (w.tick % 3 === 0) look2(); if (ev.length) events(ev, now);
  }
  /** Your order: straight into the battle, or to the host, who sends it to everyone. */
  function say(c) { if (!B || B.over || !B.w.players[B.me].alive) return; if (c.ids) c.ids = c.ids.slice(0, 250); if (B.host) B.pending.push([B.me, c]); else net.broadcast({ t: "orders", c: [c] }); }

  let alertT = 0;
  function note(text, bad) { const a = $("alert"); a.textContent = text; a.classList.toggle("bad", !!bad); a.hidden = false; clearTimeout(alertT); alertT = setTimeout(() => { a.hidden = true; }, 3600); }
  const visible = (x, y) => !B.setup.fog || B.vis[Math.floor(y) * N + Math.floor(x)] === 1;
  function events(ev, now) {
    const mineIs = e => e.p === B.me, name = k => S.KINDS[k].name;
    for (const e of ev) {
      if (e.t === "shot") { if (visible(e.x, e.y) || visible(e.X, e.Y)) B.fx.push({ ...e, at: now, for: e.k === "artillery" ? 260 : e.k === "rocket" ? 200 : 110 }); }
      else if (e.t === "boom") { if (visible(e.x, e.y)) B.fx.push({ ...e, at: now, for: S.KINDS[e.k].b ? 900 : 450 }); if (mineIs(e) && S.KINDS[e.k].b) note(`${name(e.k)} lost`, true); }
      else if (e.t === "alarm" && mineIs(e)) { B.alarm = [e.x, e.y]; note(e.k === "harvester" ? "Your harvester is under attack" : "Your base is under attack", true); }
      else if (e.t === "ready" && mineIs(e)) note(`${name(e.k)} ready. Click it, then a place near your base`);
      else if (e.t === "taken") { if (mineIs(e)) note(`${name(e.k)} taken`); else if (e.from === B.me) note(`They took your ${name(e.k).toLowerCase()}`, true); }
      else if (e.t === "out") { if (e.p === B.me && !B.w.over) { note("Your base is gone. You can watch the rest."); B.pick.clear(); } else if (e.p !== B.me) note(`${B.slots[e.p].bot ? "A bot" : first(B.slots[e.p].name)} is out`); }
      else if (e.t === "over") { const won = e.team === B.team, s = B.w.players[B.me].stats; stop(won ? "Victory" : e.team < 0 ? "A draw" : "Defeat", won ? "Their bases are gone." : e.team < 0 ? "Nobody is left." : "Your side has nothing left to fight with.", [["Time", time(B.w.tick)], ["Made", s.made], ["Destroyed", s.killed], ["Lost", s.lost]]); }
    }
  }
  function stop(title, text, numbers) {
    if (!B || B.over) return; B.over = true; const again = !B.live && numbers;
    $("overT").textContent = title; $("overP").textContent = text; $("overN").replaceChildren(...(numbers || []).map(([k, v]) => { const d = el("div"); d.append(el("dt", "", k), el("dd", "", v)); return d; }));
    $("overYes").textContent = again ? "Play again" : "Menu"; $("overYes").onclick = again ? () => { $("over").close(); begin({ ...B.setup, seed: crypto.getRandomValues(new Uint32Array(1))[0] }); } : menu; $("overNo").hidden = !again; $("overNo").onclick = menu; $("over").showModal();
  }
  /** Back to the lobby. After a live battle everyone still in the room meets there again. */
  function menu() { const wasLive = B && B.live; B = null; $("over").close(); $("game").hidden = true; $("lobby").hidden = false; if (wasLive && net) { if (net.role === "host") { net.setState("open"); gather(); } else drawLobby(); } else if (wasLive || !M.slots.length) alone(); else drawLobby(); look(); }
  $("over").oncancel = e => e.preventDefault();

  // ---------- the view
  const view = $("view"), g = view.getContext("2d"), mini = $("mini").getContext("2d"), fog = A.make(N, N), fogG = fog.getContext("2d"), fogD = fogG.createImageData(N, N);
  let W = 0, H = 0, D = 1;
  function size() { const r = $("field").getBoundingClientRect(); D = Math.min(2, devicePixelRatio || 1); W = r.width; H = r.height; view.width = Math.round(W * D); view.height = Math.round(H * D); }
  new ResizeObserver(() => { if (B) size(); }).observe($("field"));
  const toWorld = (sx, sy) => { const c = B.cam, X = (sx - W / 2) / c.z + c.x, Y = (sy - H / 2) / c.z + c.y; return [(X / A.TX + Y / A.TY) / 2, (Y / A.TY - X / A.TX) / 2]; };
  const toScreen = (x, y, z = 0) => { const c = B.cam, [X, Y] = A.iso(x, y, z); return [(X - c.x) * c.z + W / 2, (Y - c.y) * c.z + H / 2]; };
  function center(x, y) { const [X, Y] = A.iso(x, y); B.cam.x = X; B.cam.y = Y; hold(); }
  /** The view stays on the map. */
  function hold() { const c = B.cam; c.z = Math.max(.5, Math.min(1.8, c.z)); let [x, y] = [(c.x / A.TX + c.y / A.TY) / 2, (c.y / A.TY - c.x / A.TX) / 2]; if (x < 0 || y < 0 || x > N || y > N) { x = Math.max(0, Math.min(N, x)); y = Math.max(0, Math.min(N, y)); [c.x, c.y] = A.iso(x, y); } }
  function home() { const w = B.w, b = w.list.find(e => e.p === B.me && e.k === "hq") || w.list.find(e => e.p === B.me); if (b) center(S.cx(b), S.cy(b)); }
  /** What your side sees now, and has seen. */
  function look2() {
    const w = B.w; B.vis.fill(0);
    for (const e of w.list) if (w.players[e.p].team === B.team) { const r = S.KINDS[e.k].sight, X = S.cx(e), Y = S.cy(e); for (let y = Math.max(0, Math.floor(Y - r)); y <= Math.min(N - 1, Y + r); y++) for (let x = Math.max(0, Math.floor(X - r)); x <= Math.min(N - 1, X + r); x++) if ((x + .5 - X) ** 2 + (y + .5 - Y) ** 2 <= r * r) { B.vis[y * N + x] = 1; B.known[y * N + x] = 1; } }
    const d = fogD.data; for (let t = 0; t < N * N; t++) { d[t * 4] = 11; d[t * 4 + 1] = 14; d[t * 4 + 2] = 8; d[t * 4 + 3] = !B.setup.fog || B.vis[t] ? 0 : B.known[t] ? 120 : 255; } fogG.putImageData(fogD, 0, 0);
    for (const e of w.list) if (e.b && shows(e)) B.seen.add(e.id);
  }
  function shows(e) { if (!B.setup.fog || B.w.players[e.p].team === B.team) return true; if (!e.b) return visible(e.x, e.y); for (let j = 0; j < e.h; j++) for (let i = 0; i < e.w; i++) if (B.vis[(e.y + j) * N + e.x + i]) return true; return false; }
  const drawn = e => shows(e) || (e.b && B.seen.has(e.id));

  function draw(now) {
    if (!B) return; const w = B.w, c = B.cam, dt = Math.min(60, now - (draw.last || now)); draw.last = now; scroll(dt);
    const k = B.paused || B.over ? 1 : Math.max(0, Math.min(1, (now - B.last) / B.ms)); // between the last two ticks, so movement is smooth
    g.setTransform(1, 0, 0, 1, 0, 0); g.fillStyle = "#0B0E08"; g.fillRect(0, 0, view.width, view.height); g.setTransform(D * c.z, 0, 0, D * c.z, D * (W / 2 - c.x * c.z), D * (H / 2 - c.y * c.z));
    g.drawImage(B.ground, -N * A.TX, 0);
    const l = c.x - W / 2 / c.z - 80, r = c.x + W / 2 / c.z + 80, t = c.y - H / 2 / c.z - 40, b = c.y + H / 2 / c.z + 130, on = (x, y) => { const X = (x - y) * A.TX, Y = (x + y) * A.TY; return X > l && X < r && Y > t && Y < b; };
    for (let i = 0; i < N * N; i++) if (w.ore[i]) { const x = i % N, y = (i - x) / N; if (on(x, y) && (!B.setup.fog || B.known[i])) A.ore(g, x, y, w.ore[i]); }
    const list = []; for (const p of B.props) if (on(p.x, p.y)) list.push(p);
    for (const e of w.list) { if (!on(S.cx(e), S.cy(e)) || !drawn(e)) continue; const x = e.b ? e.x : e.px + (e.x - e.px) * k, y = e.b ? e.y : e.py + (e.y - e.py) * k; list.push({ e, x, y, d: e.b ? x + y + (e.w + e.h) / 2 : x + y }); }
    list.sort((a, q) => a.d - q.d);
    for (const o of list) if (o.e && B.pick.has(o.e.id)) ring(o); for (const o of list) if (o.e) { if (o.e.b) A.building(g, o.e, B.colour[o.e.p]); else A.unit(g, o.e, B.colour[o.e.p], o.x, o.y, now, Math.abs(o.e.x - o.e.px) + Math.abs(o.e.y - o.e.py) > .01 && !B.paused); } else A.prop(g, o);
    shots(now); marks(now);
    if (B.setup.fog) { g.save(); g.transform(A.TX, A.TY, -A.TX, A.TY, 0, 0); g.imageSmoothingEnabled = true; g.drawImage(fog, 0, 0); g.strokeStyle = "#0B0E08"; g.lineWidth = .16; g.strokeRect(0, 0, N, N); g.restore(); }
    for (const o of list) if (o.e && (B.pick.has(o.e.id) || o.e.id === B.hover || (o.e.hp < S.KINDS[o.e.k].hp && shows(o.e)))) bar(o);
    rally(); ghost(); box();
    if (now - (draw.slow || 0) > 150) { draw.slow = now; small(); hud(); } requestAnimationFrame(draw);
  }
  function ring(o) { const e = o.e; g.lineWidth = 2; g.strokeStyle = e.p === B.me ? "#9BE86B" : "#FF7468"; g.beginPath(); if (e.b) { [[0, 0], [e.w, 0], [e.w, e.h], [0, e.h]].forEach(([i, j], n) => { const [x, y] = A.iso(o.x + i, o.y + j); n ? g.lineTo(x, y) : g.moveTo(x, y); }); g.closePath(); } else { const [x, y] = A.iso(o.x, o.y), r = S.KINDS[e.k].r * 62; g.ellipse(x, y, r, r / 2, 0, 0, 7); } g.stroke(); }
  function bar(o) {
    const e = o.e, K = S.KINDS[e.k], f = Math.max(0, e.hp / K.hp), n = e.b ? 26 + e.w * 9 : K.tank ? 34 : 20, [x, y] = e.b ? A.iso(o.x + e.w / 2, o.y + e.h / 2, { hq: 104, power: 74, refinery: 72, factory: 56, barracks: 46, turret: 40 }[e.k]) : A.iso(o.x, o.y, K.tank ? 34 : 28);
    g.fillStyle = "#14170F"; g.fillRect(x - n / 2, y, n, 5); g.fillStyle = f > .6 ? "#4CC986" : f > .3 ? "#E8B931" : "#F05252"; g.fillRect(x - n / 2 + 1, y + 1, (n - 2) * f, 3); if (e.k === "harvester" && e.p === B.me && e.load) { g.fillStyle = "#14170F"; g.fillRect(x - n / 2, y + 5, n, 4); g.fillStyle = "#F4D26A"; g.fillRect(x - n / 2 + 1, y + 5, (n - 2) * Math.min(1, e.load / K.load), 3); } if (e.fix) { g.font = "14px 'Segoe Fluent Icons'"; g.fillStyle = "#F4D26A"; g.fillText("\uE90F", x + n / 2 + 4, y + 9); }
  }
  function shots(now) {
    B.fx = B.fx.filter(f => now - f.at < f.for);
    for (const f of B.fx) {
      const k = (now - f.at) / f.for;
      if (f.t === "boom") { const [x, y] = A.iso(f.x, f.y, 10), r = (S.KINDS[f.k].b ? 60 : S.KINDS[f.k].tank ? 28 : 9) * (.4 + k * .8); g.globalAlpha = 1 - k; for (const [q, c] of [[1, "#5A4A3C"], [.75, "#F08A2C"], [.4, "#FFE08A"]]) { g.beginPath(); g.arc(x, y - k * 14, r * q, 0, 7); g.fillStyle = c; g.fill(); } g.globalAlpha = 1; continue; }
      const z = { turret: 24, heavy: 20, light: 16, artillery: 30, rifle: 11, rocket: 13 }[f.k] || 12, [x, y] = A.iso(f.x, f.y, z), [X, Y] = A.iso(f.X, f.Y, 10), a = f.k === "artillery" ? Math.sin(k * Math.PI) * 70 : 0, px = x + (X - x) * k, py = y + (Y - y) * k - a;
      if (f.k === "rifle") { g.strokeStyle = "rgba(255,224,138,.75)"; g.lineWidth = 1.2; g.beginPath(); g.moveTo(px, py); g.lineTo(px + (X - x) * .12, py + (Y - y) * .12); g.stroke(); }
      else { g.beginPath(); g.arc(px, py, f.k === "heavy" || f.k === "artillery" ? 4 : 3, 0, 7); g.fillStyle = "#FFE08A"; g.fill(); if (f.k === "rocket") { g.strokeStyle = "rgba(230,230,230,.5)"; g.lineWidth = 2; g.beginPath(); g.moveTo(px, py); g.lineTo(px - (X - x) * .15, py - (Y - y) * .15); g.stroke(); } }
      if (k > .8) { g.beginPath(); g.arc(X, Y, f.k === "artillery" ? 16 : f.k === "rifle" ? 2 : 7, 0, 7); g.fillStyle = "rgba(240,138,44,.7)"; g.fill(); }
    }
  }
  function rally() { const p = B.w.players[B.me]; for (const e of picked()) { const tab = e.b && e.p === B.me && S.KINDS[e.k].makes, r = tab && p.rally[tab]; if (!r) continue; const [x, y] = A.iso(S.cx(e), S.cy(e)), [X, Y] = A.iso(r[0], r[1]); g.setLineDash([8, 6]); g.strokeStyle = "rgba(155,232,107,.7)"; g.lineWidth = 2; g.beginPath(); g.moveTo(x, y); g.lineTo(X, Y); g.stroke(); g.setLineDash([]); g.fillStyle = "#9BE86B"; g.beginPath(); g.moveTo(X, Y); g.lineTo(X, Y - 22); g.lineTo(X + 14, Y - 17); g.lineTo(X, Y - 12); g.fill(); } }
  const spot = k => { const K = S.KINDS[k], [x, y] = toWorld(B.mouse.x, B.mouse.y); return [Math.round(x - K.w / 2), Math.round(y - K.h / 2)]; };
  function ghost() { if (!B.mode || !B.mode.place || !B.mouse.in) return; const [x, y] = spot(B.mode.place); A.ghost(g, B.mode.place, x, y, S.canPlace(B.w, B.me, B.mode.place, x, y) && (!B.setup.fog || B.known[y * N + x]), B.colour[B.me]); }
  function box() { const d = B.drag; if (!d || !d.on) return; g.setTransform(D, 0, 0, D, 0, 0); g.strokeStyle = "#9BE86B"; g.lineWidth = 1; g.fillStyle = "rgba(155,232,107,.12)"; const a = [Math.min(d.x, B.mouse.x), Math.min(d.y, B.mouse.y), Math.abs(d.x - B.mouse.x), Math.abs(d.y - B.mouse.y)]; g.fillRect(...a); g.strokeRect(...a); }
  function small() {
    const k = 504 / (N * A.TX * 2); mini.setTransform(1, 0, 0, 1, 0, 0); mini.fillStyle = "#0B0E08"; mini.fillRect(0, 0, 504, 252); mini.drawImage(plans.get(B.w.map) || B.ground, 0, 0, 504, 252);
    if (B.setup.fog) { mini.setTransform(A.TX * k, A.TY * k, -A.TX * k, A.TY * k, 252, 0); mini.drawImage(fog, 0, 0); mini.setTransform(1, 0, 0, 1, 0, 0); }
    for (const e of B.w.list) if (drawn(e)) { const [x, y] = A.iso(S.cx(e), S.cy(e)), s = e.b ? 6 + e.w * 2.5 : 6; mini.fillStyle = "#0B0E08"; mini.fillRect(x * k + 252 - s / 2 - 1, y * k - s / 2 - 1, s + 2, s + 2); mini.fillStyle = B.colour[e.p]; mini.fillRect(x * k + 252 - s / 2, y * k - s / 2, s, s); }
    const c = B.cam; mini.strokeStyle = "#fff"; mini.lineWidth = 2; mini.strokeRect((c.x - W / 2 / c.z) * k + 252, (c.y - H / 2 / c.z) * k, W / c.z * k, H / c.z * k);
  }

  // ---------- the panel
  const pics = new Map(); let made = [];
  const TAB = { base: "Base", troops: "Troops", tanks: "Tanks" };
  function cards() {
    $("tabs").replaceChildren(...S.TABS.map(t => { const b = button("", TAB[t], () => { B.tab = t; cards(); $("view").focus(); }); b.setAttribute("aria-pressed", B.tab === t); return b; }));
    made = Object.values(S.KINDS).filter(K => K.tab === B.tab).map(K => {
      const b = button("make", "", () => press(K)), key = K.k + B.colour[B.me]; if (!pics.has(key)) pics.set(key, A.icon(K.k, B.colour[B.me], 104, 84));
      const pic = el("canvas"); pic.width = 208; pic.height = 168; pic.getContext("2d").drawImage(pics.get(key), 0, 0); const line = el("i"), n = el("em"); line.hidden = n.hidden = true;
      b.append(pic, el("span", "", K.name), el("span", "", number(K.cost)), line, n); b.oncontextmenu = e => { e.preventDefault(); say({ t: "cancel", k: K.k }); if (B.mode && B.mode.place === K.k) mode(null); }; b.onmouseenter = () => { B.about = K; hud(); }; b.onmouseleave = () => { B.about = null; hud(); };
      return { K, b, line, n };
    });
    $("cards").replaceChildren(...made.map(m => m.b)); hud();
  }
  function press(K) { const q = B.w.players[B.me].q; $("view").focus(); if (K.b && q.base && q.base.k === K.k && q.base.ready) return mode({ place: K.k }); const no = S.blocked(B.w, B.me, K.k); if (no) return note(no); say({ t: "make", k: K.k }); }
  const ABOUT = { power: "Gives 100 power", refinery: "Turns ore into money. Comes with a harvester", barracks: "Trains troops", factory: "Makes tanks, and repairs them", turret: "Guards the ground around it. Needs power", hq: "A second one keeps you in the battle", rifle: "Cheap. Strong against troops", rocket: "Strong against tanks and buildings", engineer: "Takes over a building that is down to half", light: "Fast. Strong against riflemen", heavy: "Slow, tough and strong", artillery: "Reaches furthest, breaks easily", harvester: "Brings ore to the refinery" };
  function hud() {
    if (!B) return; const w = B.w, p = w.players[B.me], q = p.q; $("hOre").textContent = number(p.ore); $("hPower").textContent = `${p.used} of ${p.made}`; $("hud").classList.toggle("low", S.low(p)); $("hTime").textContent = time(w.tick);
    for (const { K, b, line, n } of made) {
      const list = K.b ? (q.base && q.base.k === K.k ? [q.base] : []) : q[K.tab].filter(x => x.k === K.k), now = K.b ? q.base : q[K.tab][0], on = now && now.k === K.k, ready = on && now.ready, no = S.blocked(w, B.me, K.k);
      b.classList.toggle("no", !!no && !list.length); b.classList.toggle("on", !!on && !ready); b.classList.toggle("ready", !!ready); line.hidden = !on || ready; if (on) line.style.setProperty("--p", 1 - now.left / now.time); n.hidden = !ready && (K.b || !list.length); n.textContent = ready ? "Place" : list.length;
    }
    let a = "", s = ""; if (B.about) { const no = S.blocked(w, B.me, B.about.k); a = no || `${B.about.name}, ${number(B.about.cost)}`; s = ABOUT[B.about.k] + "."; }
    else { const b = q.base, t = q.troops[0] || q.tanks[0], f = x => `${S.KINDS[x.k].name}, ${Math.ceil(x.left / S.TICKS / (S.low(p) ? .4 : 1))} s left`; a = b ? b.ready ? `${S.KINDS[b.k].name} is ready to place` : `Building ${f(b)}` : t ? `Making ${f(t)}` : "Nothing being made"; s = S.low(p) ? "Not enough power: everything is slow and turrets are off." : b && t ? `Making ${f(t)}` : p.alive ? "Right click a card to cancel one." : "Your base is gone."; }
    $("say1").textContent = a; $("say2").textContent = s;
    for (const id of [...B.pick]) if (!w.by.has(id) || !shows(w.by.get(id))) B.pick.delete(id); actions();
  }
  let actsWas = "";
  function actions() {
    const list = picked(), own = list.filter(e => e.p === B.me), units = own.filter(e => !e.b), b = own.find(e => e.b), counts = new Map(); for (const e of list) counts.set(e.k, (counts.get(e.k) || 0) + 1);
    const text = [...counts].map(([k, n]) => n > 1 || !list[0].b ? `${n} ${plural(k, n)}` : S.KINDS[k].name).slice(0, 3).join(", ") + (counts.size > 3 ? "…" : ""), is = [text, own.length > 0, !!units.length, b && b.k, b && b.fix, B.mode && B.mode.attack].join(); $("picked").hidden = !list.length; if (is === actsWas) return; actsWas = is;
    $("pickedT").textContent = text; const btn = (t, f, on) => { const x = button("btn" + (on != null && t === "Attack" && !on ? " primary" : ""), t, () => { f(); $("view").focus(); }); if (on) x.setAttribute("aria-pressed", "true"); return x; };
    $("acts").replaceChildren(...(units.length ? [btn("Attack", () => mode({ attack: true }), !!(B.mode && B.mode.attack)), btn("Guard", () => act("guard")), btn("Stop", () => act("stop")), btn("Repair", () => act("fix"))] : b ? [btn("Repair", () => act("fix"), b.fix), ...(b.k !== "hq" ? [btn("Sell", () => act("sell"))] : [])] : []));
  }
  const plural = (k, n) => { const t = S.KINDS[k].name.toLowerCase(); return n === 1 ? t : k === "rifle" ? "riflemen" : k === "artillery" ? "artillery" : k === "factory" ? "factories" : k === "refinery" ? "refineries" : k === "barracks" || k === "hq" ? t : t + "s"; };
  const picked = () => [...B.pick].map(id => B.w.by.get(id)).filter(Boolean), army = () => picked().filter(e => e.p === B.me && !e.b).map(e => e.id);
  function act(t) { const l = picked().filter(e => e.p === B.me); if (l.length) say({ t, ids: l.map(e => e.id) }); }
  function mode(m) { B.mode = m; $("view").classList.toggle("aim", !!m); actsWas = ""; actions(); }

  // ---------- the mouse and the keys
  function under(sx, sy) {
    let best = null, score = 26 * Math.max(.8, B.cam.z);
    for (const e of B.w.list) if (!e.b && shows(e)) { const [x, y] = toScreen(e.x, e.y, 9), d = Math.hypot(x - sx, y - sy) - (S.KINDS[e.k].tank ? 8 : 0); if (d < score) { score = d; best = e; } } if (best) return best;
    for (const up of [0, 18, 36]) { const [x, y] = toWorld(sx, sy + up * B.cam.z), X = Math.floor(x), Y = Math.floor(y); if (X >= 0 && Y >= 0 && X < N && Y < N) { const e = B.w.by.get(B.w.at[Y * N + X]); if (e && drawn(e)) return e; } } return null;
  }
  function rightClick(sx, sy, world) {
    const [x, y] = world || toWorld(sx, sy), ids = army(), e = world ? null : under(sx, sy); if (x < 0 || y < 0 || x >= N || y >= N) return;
    if (!ids.length) { const b = picked().filter(q => q.b && q.p === B.me && S.KINDS[q.k].makes); if (b.length) say({ t: "rally", ids: b.map(q => q.id), x, y }); return; }
    if (e && S.foes(B.w, B.me, e.p)) { say({ t: "attack", ids, id: e.id }); mark(x, y, "#FF7468"); }
    else if (e && e.b && e.p === B.me && e.k === "factory") say({ t: "fix", ids }); else if (B.w.ore[Math.floor(y) * N + Math.floor(x)] && picked().some(q => q.k === "harvester")) { say({ t: "harvest", ids, x, y }); mark(x, y, "#F4D26A"); } else { say({ t: "move", ids, x, y }); mark(x, y, "#9BE86B"); }
  }
  /** A ring where you sent them. */
  function mark(x, y, c) { const at = performance.now(), m = { x, y, c, at }; B.marks = [...(B.marks || []).filter(q => at - q.at < 400), m]; }
  function marks(now) { for (const m of B.marks || []) { const k = (now - m.at) / 400; if (k > 1) continue; const [x, y] = A.iso(m.x, m.y); g.globalAlpha = 1 - k; g.strokeStyle = m.c; g.lineWidth = 2; g.beginPath(); g.ellipse(x, y, 22 * (1 - k * .6), 11 * (1 - k * .6), 0, 0, 7); g.stroke(); g.globalAlpha = 1; } }
  const at = e => { const r = view.getBoundingClientRect(); B.mouse.x = e.clientX - r.left; B.mouse.y = e.clientY - r.top; };
  view.onpointerenter = () => { if (B) B.mouse.in = true; }; view.onpointerleave = () => { if (B) { B.mouse.in = false; B.hover = null; } };
  view.onpointerdown = e => {
    if (!B) return; at(e); view.focus(); view.setPointerCapture(e.pointerId); const { x, y } = B.mouse;
    if (e.button === 1) { e.preventDefault(); B.pan = { x, y }; return; }
    if (e.button === 2) { if (B.mode) return mode(null); return rightClick(x, y); }
    if (B.mode && B.mode.place) { const k = B.mode.place, [X, Y] = spot(k); if (S.canPlace(B.w, B.me, k, X, Y)) { say({ t: "place", x: X, y: Y }); mode(null); } else note("It needs free ground near your base"); return; }
    if (B.mode && B.mode.attack) { const [X, Y] = toWorld(x, y), q = under(x, y), ids = army(); if (q && S.foes(B.w, B.me, q.p)) say({ t: "attack", ids, id: q.id }); else say({ t: "amove", ids, x: X, y: Y }); mark(X, Y, "#FF7468"); return mode(null); }
    B.drag = { x, y, on: false, add: e.shiftKey };
  };
  view.onpointermove = e => { if (!B) return; at(e); const m = B.mouse, d = B.drag, p = B.pan; m.in = true; if (p) { B.cam.x -= (m.x - p.x) / B.cam.z; B.cam.y -= (m.y - p.y) / B.cam.z; p.x = m.x; p.y = m.y; hold(); } if (d && Math.abs(m.x - d.x) + Math.abs(m.y - d.y) > 8) d.on = true; if (!d) { const q = under(m.x, m.y); B.hover = q ? q.id : null; } };
  view.onpointerup = e => {
    if (!B) return; at(e); B.pan = null; const d = B.drag, m = B.mouse; B.drag = null; if (!d) return; if (!d.add) B.pick.clear();
    if (d.on) { const [l, r, t, b] = [Math.min(d.x, m.x), Math.max(d.x, m.x), Math.min(d.y, m.y), Math.max(d.y, m.y)], got = B.w.list.filter(q => { if (q.b || q.p !== B.me) return false; const [x, y] = toScreen(q.x, q.y, 8); return x >= l && x <= r && y >= t && y <= b; }), fight = got.filter(q => S.KINDS[q.k].range); for (const q of fight.length ? fight : got) B.pick.add(q.id); }
    else { const q = under(m.x, m.y), now = performance.now(), twice = B.click && now - B.click.at < 350 && q && B.click.k === q.k; B.click = { at: now, k: q && q.k }; if (q && twice && q.p === B.me && !q.b) { for (const v of B.w.list) if (v.p === B.me && v.k === q.k) { const [x, y] = toScreen(v.x, v.y); if (x > 0 && y > 0 && x < W && y < H) B.pick.add(v.id); } } else if (q) { if (d.add && B.pick.has(q.id)) B.pick.delete(q.id); else { if (d.add && (q.b || q.p !== B.me)) return; B.pick.add(q.id); } } }
    actions();
  };
  view.oncontextmenu = $("mini").oncontextmenu = e => e.preventDefault();
  view.onwheel = e => { if (!B) return; e.preventDefault(); at(e); const [x, y] = toWorld(B.mouse.x, B.mouse.y); B.cam.z *= e.deltaY < 0 ? 1.12 : 1 / 1.12; hold(); const [X, Y] = toScreen(x, y); B.cam.x += (X - B.mouse.x) / B.cam.z; B.cam.y += (Y - B.mouse.y) / B.cam.z; hold(); };
  const onMini = e => { const r = $("mini").getBoundingClientRect(), X = ((e.clientX - r.left) / r.width * 2 - 1) * N * A.TX, Y = (e.clientY - r.top) / r.height * N * A.TY * 2; return [(X / A.TX + Y / A.TY) / 2, (Y / A.TY - X / A.TX) / 2]; };
  $("mini").onpointerdown = e => { if (!B) return; const p = onMini(e); if (e.button === 2) return rightClick(0, 0, p); $("mini").setPointerCapture(e.pointerId); B.miniDrag = true; center(...p); }; $("mini").onpointermove = e => { if (B && B.miniDrag) center(...onMini(e)); }; $("mini").onpointerup = () => { if (B) B.miniDrag = false; };
  function scroll(dt) { const k = B.keys, m = B.mouse, e = 14, v = dt * .9 / B.cam.z; let x = 0, y = 0; if (k.has("ArrowLeft")) x--; if (k.has("ArrowRight")) x++; if (k.has("ArrowUp")) y--; if (k.has("ArrowDown")) y++; if (m.in && !B.drag && document.hasFocus() && !B.over) { if (m.x < e) x--; if (m.x > W - e) x++; if (m.y < e) y--; if (m.y > H - e) y++; } if (x || y) { B.cam.x += x * v; B.cam.y += y * v; hold(); } }
  addEventListener("keydown", e => {
    if (!B || document.querySelector("dialog[open]")) return; const k = e.key.toLowerCase(), digit = /^Digit([1-9])$/.exec(e.code); if (e.key.startsWith("Arrow")) { B.keys.add(e.key); e.preventDefault(); return; }
    if (digit) { e.preventDefault(); const n = digit[1]; if (e.ctrlKey) { B.groups[n] = army(); if (B.groups[n].length) note(`Group ${n} saved`); } else { const l = (B.groups[n] || []).filter(id => B.w.by.has(id)); if (!l.length) return; const now = performance.now(); if (B.lastGroup && B.lastGroup.n === n && now - B.lastGroup.at < 400) { const u = B.w.by.get(l[0]); center(u.x, u.y); } B.lastGroup = { n, at: now }; B.pick = new Set(l); actions(); } return; }
    if (e.ctrlKey || e.altKey || e.metaKey) return;
    if (k === "escape") { if (B.mode) mode(null); else if (B.pick.size) { B.pick.clear(); actions(); } else pause(!B.paused); } else if (k === "a") { if (army().length) mode({ attack: true }); } else if (k === "g") act("guard"); else if (k === "s") act("stop"); else if (k === "r") act("fix"); else if (k === "h") home(); else if (k === "p") pause(!B.paused);
    else if (k === "q") { B.pick = new Set(B.w.list.filter(u => u.p === B.me && !u.b && S.KINDS[u.k].range).map(u => u.id)); actions(); } else if (k === " " && e.target.tagName !== "BUTTON") { if (B.alarm) center(...B.alarm); } else return; e.preventDefault();
  });
  addEventListener("keyup", e => { if (B) B.keys.delete(e.key); }); addEventListener("blur", () => { if (B) { B.keys.clear(); B.mouse.in = false; } });
  function pause(on) { if (!B || B.live || B.over) return; B.paused = on; B.next = performance.now(); $("paused").hidden = !on; }
  $("pause").onclick = () => pause(!B.paused); $("resume").onclick = () => pause(false);
  $("quit").onclick = () => { if (!B || B.over) return; const m = B; if (!m.live) pause(true); $("overT").textContent = "Leave the battle?"; $("overP").textContent = m.live ? m.host ? "You are the host, so it ends for everyone." : "A bot plays on for you." : "It isn't saved."; $("overN").replaceChildren(); $("overYes").textContent = "Leave"; $("overYes").onclick = () => { m.over = true; if (m.live) { B = null; $("over").close(); $("game").hidden = true; $("lobby").hidden = false; alone(); } else menu(); }; $("overNo").hidden = false; $("overNo").textContent = "Stay"; $("overNo").onclick = () => $("over").close(); $("over").addEventListener("close", () => { $("overNo").textContent = "Menu"; if (B === m) pause(false); }, { once: true }); $("over").showModal(); };
  $("rules").onclick = () => $("help").showModal();
  addEventListener("pagehide", () => { if (net) net.leave(); });
  window.commandRoom = { get B() { return B; }, get M() { return M; }, say, toScreen, center }; // for the browser check

  // ---------- start
  (async () => {
    try { const s = await crew.storage.get("match"); if (s) M = R.setup({ ...s, slots: (s.bots || []).map((b, i) => ({ ...b, colour: i + 1 })) }); } catch { /* the usual */ }
    M.slots = [mine(), ...M.slots].slice(0, 4); if (M.slots.length < 2) M.slots.push({ id: "", name: "Bot", bot: "easy", colour: 1, team: 2 }); drawLobby(); crew.ready();
    try { const c = await crew.context(); me = c.user || null; team = (c.team || []).filter(p => p.accountId && me && p.accountId !== me.accountId); } catch { /* bots still play */ }
    if (!B && !net) { M.slots[0] = { ...M.slots[0], id: myId(), name: me && me.name || "You" }; drawLobby(); } look(); setInterval(look, 15000); crew.on("shown", look);
  })();
  fetch("meta.json").then(r => r.json()).then(m => { if (/^\d+(\.\d+)*$/.test(m.version || "")) { $("crewVer").textContent = m.version; $("crewVer").hidden = false; } }).catch(() => {});
})();
