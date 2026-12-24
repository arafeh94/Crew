"use strict";
/* Command Room's page: the lobby, the view of the battle and your orders. The battle itself is in sim.js; it moves only
   by ticks and orders, so in a live match every PC plays the same one and only the orders travel (room.js). */
(() => {
  const crew = window.crew, Maps = window.CommandMaps, S = window.CommandSim, Bot = window.CommandBot, A = window.CommandArt, R = window.CommandNet, Fx = window.CommandFx, $ = id => document.getElementById(id);
  const TASK = "INSTRUCT-1127", N = S.N; // the team's game task, shared with the other gallery games
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const button = (cls, text, click) => { const b = el("button", cls, text); b.type = "button"; b.onclick = click; return b; };
  const first = n => String(n || "Someone").trim().split(/\s+/)[0], number = n => Math.floor(n).toLocaleString("en-US"), time = t => { const s = Math.floor(t / S.TICKS); return `${String(Math.floor(s / 60)).padStart(2, "0")}:${String(s % 60).padStart(2, "0")}`; };
  const AVATAR = ["info", "ok", "review", "accent-text", "warn"], CAP = s => s[0].toUpperCase() + s.slice(1);
  let me = null, team = [], net = null, invites = [], B = null;
  const no = new Set();
  let M = R.setup({ map: "river", slots: [] }), nation = "north"; // yours; kept for the next battle
  const NATIONS = Object.entries(S.NATIONS), anyNation = () => NATIONS[Math.floor(Math.random() * NATIONS.length)][0];
  /** A nation's own mark. */
  const MARK = { north: "M2 18 9 5l3 6 2-3 8 10z", solvane: "M12 7.5a4.5 4.5 0 1 1 0 9 4.5 4.5 0 0 1 0-9ZM11 1h2v4h-2zM11 19h2v4h-2zM1 11h4v2H1zM19 11h4v2h-4zM3.6 5 5 3.6l2.8 2.8-1.4 1.4zM16.2 17.6l1.4-1.4 2.8 2.8-1.4 1.4zM3.6 19l2.8-2.8 1.4 1.4L5 20.4zM16.2 6.4 19 3.6 20.4 5l-2.8 2.8z", verdania: "M12 1c5 3 7 7 7 11s-3 7-6 7.6V23h-2v-3.4C8 19 5 16 5 12s2-8 7-11Z", kestrel: "M14 1 4 13.5h6.5L9 23l11-13h-7z" };
  function sign(n) { const s = document.createElementNS("http://www.w3.org/2000/svg", "svg"), p = document.createElementNS("http://www.w3.org/2000/svg", "path"); s.setAttribute("viewBox", "0 0 24 24"); s.setAttribute("class", "sign " + n); s.setAttribute("aria-hidden", "true"); p.setAttribute("d", MARK[n]); s.append(p); return s; }

  let toastT = 0;
  function toast(text, bad) { const t = $("toast"); t.textContent = text; t.classList.toggle("error", !!bad); t.hidden = false; clearTimeout(toastT); toastT = setTimeout(() => { t.hidden = true; }, 3000); }

  // The ground is painted by the graphics card on its own canvas; without one, A.ground draws a plain one.
  const land = window.CommandLand.create($("land")), calm = matchMedia("(prefers-reduced-motion: reduce)");

  const pics = new Map(), iconOf = (k, c) => { const key = k + c; if (!pics.has(key)) pics.set(key, A.icon(k, c, 104, 84)); return pics.get(key); };

  // ---------- the lobby
  const myId = () => me && me.accountId ? me.accountId : "me", hosting = () => !net || net.role !== "guest";
  const mine = () => ({ id: myId(), name: me && me.name || "You", bot: "", colour: 0, team: 1, nation });
  const freeColour = () => [0, 1, 2, 3].find(c => !M.slots.some(s => s.colour === c)) ?? 0;
  function changed() {
    if (hosting()) crew.storage.set("match", { map: M.map, ore: M.ore, speed: M.speed, fog: M.fog, win: M.win, nation, bots: M.slots.filter(s => s.bot).map(s => ({ bot: s.bot, team: s.team, nation: s.nation })) }).catch(() => {});
    if (net && net.role === "host") net.broadcast({ t: "setup", ...M }); drawLobby();
  }
  /** Your own nation: a guest tells the host, whose list everyone sees. */
  function choose(n) { nation = n; const s = M.slots.find(x => x.id === myId()); if (s) s.nation = n; if (hosting()) return changed(); crew.storage.get("match").then(m => crew.storage.set("match", { ...(m || {}), nation })).catch(() => {}); net.broadcast({ t: "nation", nation }); drawLobby(); }
  function drawLobby() {
    const can = hosting(), wait = net && net.role === "guest" && !M.slots.length;
    $("solo").setAttribute("aria-pressed", !net); $("mates").setAttribute("aria-pressed", !!net); $("solo").disabled = $("mates").disabled = !can; $("go").hidden = !can;
    $("people").replaceChildren(...M.slots.map((s, i) => {
      const li = el("li"), you = s.id === myId(), av = el("span", "av" + (s.bot ? " bot g" : ""), s.bot ? "\uE99A" : s.name[0].toUpperCase()), w = el("div", "grow"), c = button("colour", "", () => { let n = s.colour; do n = (n + 1) % 4; while (n !== s.colour && M.slots.some(x => x.colour === n)); if (n === s.colour) { const o = M.slots[(i + 1) % M.slots.length]; n = o.colour; o.colour = s.colour; } s.colour = n; changed(); });
      av.style.setProperty("--c", `var(--${AVATAR[i]})`); av.setAttribute("aria-hidden", "true"); w.append(el("b", "", you ? "You" : s.bot ? "Bot" : s.name), el("small", "", s.bot ? CAP(s.bot) : i === 0 && net ? "Host" : you ? "" : "Ready"));
      c.style.setProperty("--c", R.COLOURS[s.colour]); c.setAttribute("aria-label", `Colour of ${s.bot ? "bot" : s.name}`); c.disabled = !can;
      const pickOf = (list, now, label, set) => { const x = el("select", "field"); for (const [v, t] of list) { const o = el("option", "", t); o.value = v; x.append(o); } x.value = now; x.disabled = !can; x.setAttribute("aria-label", label); x.onchange = () => { set(x.value); changed(); }; return x; };
      const flag = el("span", "flag"), whose = pickOf(NATIONS.map(([k, n]) => [k, n.name]), s.nation, `Nation of ${s.bot ? "bot" : s.name}`, v => { s.nation = v; }); whose.disabled = you ? false : !can || !s.bot; if (you) whose.onchange = () => choose(whose.value); flag.append(sign(s.nation), whose);
      li.append(av, w); if (s.bot) li.append(pickOf(R.LEVELS.map(l => [l, CAP(l)]), s.bot, "Bot's level", v => { s.bot = v; })); li.append(c, flag, pickOf([1, 2, 3, 4].map(t => [t, `Team ${t}`]), s.team, `Team of ${s.bot ? "bot" : s.name}`, v => { s.team = +v; }));
      const d = button("drop g", "\uE711", () => { M.slots.splice(i, 1); changed(); }); d.setAttribute("aria-label", "Remove bot"); d.hidden = !s.bot || !can; li.append(d); return li;
    }), ...(wait ? [el("li", "muted", "Joining the room")] : []));
    const my = M.slots.find(s => s.id === myId()); $("nations").replaceChildren(...(my ? NATIONS.map(([k, n]) => { const b = button("", "", () => choose(k)), h = el("span", "head"), pic = el("canvas"), col = R.COLOURS[my.colour]; h.append(sign(k), el("b", "", n.name)); pic.width = 248; pic.height = 144; const q = pic.getContext("2d"); q.drawImage(iconOf(n.units[0], col), -34, 22, 144, 116); q.drawImage(iconOf(n.units[1], col), 68, 8, 172, 139); b.append(h, el("span", "muted", n.about), el("span", "", n.units.map(u => S.KINDS[u].name).join(", ")), pic); b.setAttribute("aria-pressed", my.nation === k); return b; }) : [])); $("addBot").hidden = !can; $("addBot").disabled = M.slots.length >= 4; $("inviteBtn").hidden = !net || !can; $("inviteBtn").disabled = !net || !net.room || M.slots.filter(s => s.id).length >= 4; $("leave").hidden = can;
    const p = R.problem(M); $("go").disabled = !!p || (net && net.connecting() > 0); $("note").textContent = can ? p : wait ? "" : `${first(net.room.host.name)} starts the battle.`;
    const row = (label, list, now, set) => { const d = el("div"), g = el("div", "seg"); g.setAttribute("role", "group"); g.setAttribute("aria-label", label); for (const [v, t] of list) { const b = button("", t, () => { set(v); changed(); }); b.setAttribute("aria-pressed", v === now); b.disabled = !can; g.append(b); } d.append(el("span", "", label), g); return d; };
    $("match").replaceChildren(row("Starting ore", R.ORE.map(o => [o, number(o)]), M.ore, v => { M.ore = v; }), row("Speed", Object.keys(R.SPEEDS).map(s => [s, CAP(s)]), M.speed, v => { M.speed = v; }), row("Fog of war", [[true, "On"], [false, "Off"]], M.fog, v => { M.fog = v; }), row("Win by", [["hq", "Destroy the HQ"], ["all", "Destroy all"]], M.win, v => { M.win = v; }));
    $("maps").replaceChildren(...Maps.LIST.map(m => { const b = button("", "", () => { M.map = m.id; changed(); }), c = el("canvas"); c.width = 400; c.height = 200; plan(c, m.id); b.append(c, m.name); b.setAttribute("aria-pressed", M.map === m.id); b.disabled = !can; return b; }));
    const m = Maps.byId(M.map); plan($("bigMap"), M.map, M.slots); $("mapName").textContent = m.name; $("mapAbout").textContent = `Up to 4 players · ${m.about.toLowerCase()}`;
  }
  // While you choose, the pictures this battle needs are made, so it starts without a stutter.
  setInterval(() => { if (!B && !document.hidden && M.slots.length) { A.warm(M.map, M.slots.map(s => ({ colour: R.COLOURS[s.colour], nation: s.nation }))); A.bake(2); } }, 25);
  /** A small picture of a map; with the players, their colours at their starts. */
  const plans = new Map();
  function plan(c, id, slots) {
    if (!plans.has(id)) { const w = { map: id, ...Maps.build(id) }, s = A.make(1192, 596), q = s.getContext("2d"), k = 1192 / (N * A.TX * 2), all = A.scenery(w); q.imageSmoothingQuality = "high"; q.drawImage(land ? land.plan(w, 1192) : A.ground(w), 0, 0, 1192, 596); q.setTransform(k, 0, 0, k, 596, 0); for (const p of all.under) A.prop(q, p); for (let t = 0; t < N * N; t++) if (w.ore[t]) A.ore(q, t % N, Math.floor(t / N), w.ore[t]); for (const p of all) A.prop(q, p); plans.set(id, s); }
    const g = c.getContext("2d"); g.clearRect(0, 0, c.width, c.height); g.imageSmoothingQuality = "high"; g.drawImage(plans.get(id), 0, 0, c.width, c.height);
    (slots || []).forEach((s, i) => { const [x, y] = A.iso(Maps.STARTS[i][0] + 2, Maps.STARTS[i][1] + 2), k = c.width / (N * A.TX * 2); g.beginPath(); g.arc((x + N * A.TX) * k, y * k, 13, 0, 7); g.fillStyle = R.COLOURS[s.colour]; g.fill(); g.lineWidth = 3; g.strokeStyle = "#fff"; g.stroke(); });
  }
  $("addBot").onclick = () => { M.slots.push({ id: "", name: "Bot", bot: "medium", nation: anyNation(), colour: freeColour(), team: M.slots.some(s => s.team === 2) && net ? 1 : 2 }); changed(); };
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
    for (const p of here) if (!M.slots.some(s => s.id === p.id)) { if (M.slots.length >= 4) { const i = M.slots.findIndex(s => s.bot); if (i >= 0) M.slots.splice(i, 1); else continue; } M.slots.push({ id: p.id, name: p.name, bot: "", nation: "north", colour: freeColour(), team: M.slots.some(s => s.team === 2) ? 1 : 2 }); }
    changed();
  }
  function heard(m) {
    if (m.t === "setup" && net.role === "guest" && !B) { const { t, from, ...s } = m, i = s.slots.find(x => x.id === myId()); M = s; if (i && !net.told) { net.told = true; if (i.nation !== nation) return choose(nation); } drawLobby(); }
    else if (m.t === "nation" && net.role === "host" && !B) { const s = M.slots.find(x => x.id === m.from); if (s && s.nation !== m.nation) { s.nation = m.nation; changed(); } }
    else if (m.t === "start" && net.role === "guest" && !B) { M = R.setup(m); begin(m); }
    else if (!B || !B.live) return;
    else if (m.t === "orders" && net.role === "host") { const i = B.ids.indexOf(m.from); if (i >= 0) for (const c of m.c) B.pending.push([i, c]); }
    else if (m.t === "turn" && net.role === "guest") B.turns.push(m);
    else if (m.t === "leave" && net.role === "host") { const i = B.ids.indexOf(m.from); if (i >= 0) { B.pending.push([i, { t: "left" }]); note(`${first(B.slots[i].name)} left. A bot plays on for them.`); } }
    else if (m.t === "sum" && net.role === "host") { const had = B.sums.get(m.n); if (had != null && had !== m.h) { net.broadcast({ t: "ended" }); stop("The battle stopped", "The two PCs no longer showed the same battle."); } }
    else if (m.t === "ended") stop("The battle stopped", "The two PCs no longer showed the same battle.");
  }
  function alone() { const p = net; net = null; M.slots = [mine(), ...M.slots.filter(s => s.bot)].slice(0, 4); M.slots.forEach((s, i) => { if (i && s.colour === 0) s.colour = freeColour(); }); if (M.slots.length < 2) M.slots.push({ id: "", name: "Bot", bot: "easy", nation: anyNation(), colour: freeColour(), team: 2 }); drawLobby(); if (p) p.leave(); look(); }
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
    const w = S.create({ map: m.map, seed: m.seed, ore: m.ore, win: m.win, players: m.slots.map(s => ({ name: s.name, team: s.team, nation: s.nation, bot: s.bot })) }), i = Math.max(0, m.slots.findIndex(s => s.id === myId()));
    B = { w, setup: m, slots: m.slots, me: i, team: m.slots[i].team, colour: m.slots.map(s => R.COLOURS[s.colour]), ids: m.slots.map(s => s.id), live: !!net, host: !net || net.role === "host", ms: R.SPEEDS[m.speed], next: performance.now() + 400, last: performance.now(), pending: [], turns: [], sums: new Map(), paused: false, over: false,
      cam: { x: 0, y: 0, z: 1, to: 1, vx: 0, vy: 0, push: 0 }, pick: new Set(), groups: {}, mode: null, tab: "base", fx: Fx.create({ snow: m.map === "frozen" }), looks: new Map(), shown: m.ore, vis: new Uint8Array(N * N), known: new Uint8Array(N * N), seen: new Set(), alarm: null, ground: land ? null : A.ground(w), props: A.scenery(w), fog: new Float32Array(N * N).fill(1), mouse: { x: 0, y: 0, in: false }, keys: new Set(), hover: null };
    if (land) land.use(w); A.warm(m.map, m.slots.map(s => ({ colour: R.COLOURS[s.colour], nation: s.nation }))); $("lobby").hidden = true; $("game").hidden = false; $("paused").hidden = true; $("alert").hidden = true; $("pause").hidden = B.live; size(); look2(); cards(); home(); draw.last = 0; requestAnimationFrame(draw); $("view").focus();
    if (B.w.players.length && !B.live) note("Build a power plant first, then a refinery");
  }
  // The page's own timers slow down when its tab is hidden; a worker's don't, and the others in a live battle wait for the host.
  const beat = new Worker(URL.createObjectURL(new Blob(["setInterval(()=>postMessage(0),20)"], { type: "text/javascript" })));
  beat.onmessage = () => { if (B) pump(performance.now()); };
  /** Runs the ticks that are due. Each counts from when it was due, not from when it ran, so movement never waits for one. */
  function pump(now) {
    if (B.over || B.paused) return;
    if (B.host) {
      if (now - B.next > 3000) B.next = now;                                  // the PC slept: go on from here
      for (let i = 0; i < 6 && now >= B.next && !B.over; i++) { const c = B.pending.splice(0, 80); if (net && B.live) net.broadcast({ t: "turn", n: B.w.tick + 1, c }); advance(c, B.next); if (!B) return; B.next += B.ms; }
    } else for (let i = 0; i < 12 && B.turns.length && (B.turns.length > 3 || now >= B.next); i++) { const t = B.turns.shift(); if (t.n !== B.w.tick + 1) continue; const due = Math.max(B.next, now - B.ms); advance(t.c, due); if (B) B.next = due + B.ms * (B.turns.length > 1 ? .9 : 1); if (!B || B.over) return; }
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
      if (e.t === "shot") { if (visible(e.x, e.y) || visible(e.X, e.Y)) fired(e); }
      else if (e.t === "blast") { if (visible(e.x, e.y)) B.fx.boom(e.x, e.y, 1.6, !calm.matches); }
      else if (e.t === "boom") { if (visible(e.x, e.y)) gone(e); if (mineIs(e) && S.KINDS[e.k].b) note(`${name(e.k)} lost`, true); }
      else if (e.t === "placed" || e.t === "sold") { if (visible(e.x, e.y)) for (let i = 0; i < 7; i++) B.fx.dust(e.x + Math.random() * 3 - 1.5, e.y + Math.random() * 3 - 1.5, 1.8); }
      else if (e.t === "alarm" && mineIs(e)) { B.alarm = [e.x, e.y]; note(e.k === "harvester" ? "Your harvester is under attack" : "Your base is under attack", true); }
      else if (e.t === "ready" && mineIs(e)) note(`${name(e.k)} ready. Click it, then a place near your base`);
      else if (e.t === "taken") { if (mineIs(e)) note(`${name(e.k)} taken`); else if (e.from === B.me) note(`They took your ${name(e.k).toLowerCase()}`, true); }
      else if (e.t === "out") { if (e.p === B.me && !B.w.over) { note("Your base is gone. You can watch the rest."); B.pick.clear(); } else if (e.p !== B.me) note(`${B.slots[e.p].bot ? "A bot" : first(B.slots[e.p].name)} is out`); }
      else if (e.t === "over") { const won = e.team === B.team, s = B.w.players[B.me].stats; stop(won ? "Victory" : e.team < 0 ? "A draw" : "Defeat", won ? "Their bases are gone." : e.team < 0 ? "Nobody is left." : "Your side has nothing left to fight with.", [["Time", time(B.w.tick)], ["Made", s.made], ["Destroyed", s.killed], ["Lost", s.lost]]); }
    }
  }
  /** A shot leaves its gun: the flash, the kick, and what flies. */
  function fired(e) {
    const v = B.looks.get(e.id), t = Math.atan2(e.ay == null ? e.Y - e.y : e.ay, e.ax == null ? e.X - e.x : e.ax); if (v) { v.t = t; v.kick = 1; if (!v.moving) v.a = A.tank(e.k) ? v.a : t; }
    const [x, y, z] = A.muzzle(e.k, v && !S.KINDS[e.k].b && performance.now() - v.at < 250 ? v.x : e.x, v && !S.KINDS[e.k].b && performance.now() - v.at < 250 ? v.y : e.y, t), [X, Y] = A.iso(e.X, e.Y), u = B.w.by.get(B.w.at[Math.floor(e.Y) * N + Math.floor(e.X)]); B.fx.shot(e.k, x, y, z, X, Y, u && u.b ? A.BODY[u.k] * .5 : 9, e.to && e.to.map(p => A.iso(...p)));
  }
  /** Something was destroyed: a blast its size, and a vehicle leaves its burnt hull for a while. */
  function gone(e) {
    const K = S.KINDS[e.k], [X, Y] = toScreen(e.x, e.y), near = X > 0 && Y > 0 && X < W && Y < H, v = B.looks.get(e.id); B.fx.boom(e.x, e.y, K.b ? K.w : K.tank ? .9 : .2, near && !calm.matches);
    if (K.tank) { const [x, y] = A.iso(e.x, e.y); B.fx.wreck(A.wreck(e.k, v ? v.a : 0, B.colour[e.p]), x, y); }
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
  const view = $("view"), g = view.getContext("2d"), mini = $("mini").getContext("2d"), fog = A.make(N, N), fogG = fog.getContext("2d"), fogD = fogG.createImageData(N, N), under2 = $("land");
  let W = 0, H = 0, D = 1;
  function size() { const r = $("field").getBoundingClientRect(); D = Math.min(2, devicePixelRatio || 1); W = r.width; H = r.height; view.width = Math.round(W * D); view.height = Math.round(H * D); if (land) { under2.width = view.width; under2.height = view.height; } }
  new ResizeObserver(() => { if (B) size(); }).observe($("field"));
  const toWorld = (sx, sy) => { const c = B.cam, X = (sx - W / 2) / c.z + c.x, Y = (sy - H / 2) / c.z + c.y; return [(X / A.TX + Y / A.TY) / 2, (Y / A.TY - X / A.TX) / 2]; };
  const toScreen = (x, y, z = 0) => { const c = B.cam, [X, Y] = A.iso(x, y, z); return [(X - c.x) * c.z + W / 2, (Y - c.y) * c.z + H / 2]; };
  function center(x, y) { const [X, Y] = A.iso(x, y), c = B.cam; c.x = X; c.y = Y; c.vx = c.vy = 0; c.goal = null; hold(); }
  /** Glides there. */
  function glide(x, y) { if (calm.matches) return center(x, y); B.cam.goal = A.iso(x, y); }
  /** The view stays on the map. */
  function hold() { const c = B.cam; c.z = Math.max(.45, Math.min(2, c.z)); let [x, y] = [(c.x / A.TX + c.y / A.TY) / 2, (c.y / A.TY - c.x / A.TX) / 2]; if (x < 0 || y < 0 || x > N || y > N) { x = Math.max(0, Math.min(N, x)); y = Math.max(0, Math.min(N, y)); [c.x, c.y] = A.iso(x, y); } }
  function home(soft) { const w = B.w, b = w.list.find(e => e.p === B.me && e.k === "hq") || w.list.find(e => e.p === B.me); if (b) (soft ? glide : center)(S.cx(b), S.cy(b)); }
  /** What your side sees now, and has seen. */
  function look2() {
    const w = B.w; B.vis.fill(0);
    for (const e of w.list) if (w.players[e.p].team === B.team) { const r = S.KINDS[e.k].sight, X = S.cx(e), Y = S.cy(e); for (let y = Math.max(0, Math.floor(Y - r)); y <= Math.min(N - 1, Y + r); y++) for (let x = Math.max(0, Math.floor(X - r)); x <= Math.min(N - 1, X + r); x++) if ((x + .5 - X) ** 2 + (y + .5 - Y) ** 2 <= r * r) { B.vis[y * N + x] = 1; B.known[y * N + x] = 1; } }
    for (const e of w.list) if (e.b && shows(e)) B.seen.add(e.id);
  }
  function shows(e) { if (!B.setup.fog || B.w.players[e.p].team === B.team) return true; if (!e.b) return visible(e.x, e.y); for (let j = 0; j < e.h; j++) for (let i = 0; i < e.w; i++) if (B.vis[(e.y + j) * N + e.x + i]) return true; return false; }
  const drawn = e => shows(e) || (e.b && B.seen.has(e.id));

  /** The fog eases towards what is seen now, and has soft edges. */
  function mist(dt) {
    const f = B.fog, d = fogD.data, k = 1 - Math.exp(-dt / 130); let moved = false; for (let t = 0; t < N * N; t++) { const to = !B.setup.fog || B.vis[t] ? 0 : B.known[t] ? .46 : 1, q = to - f[t]; if (q) { f[t] = Math.abs(q) < .01 ? to : f[t] + q * k; moved = true; } } if (!moved && B.misted) return; B.misted = true;
    for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) { const l = x ? -1 : 0, r = x < N - 1 ? 1 : 0, u = y ? -N : 0, b = y < N - 1 ? N : 0, t = y * N + x, a = (f[t] * 4 + (f[t + l] + f[t + r] + f[t + u] + f[t + b]) * 2 + f[t + l + u] + f[t + r + u] + f[t + l + b] + f[t + r + b]) / 16; d[t * 4] = 11; d[t * 4 + 1] = 14; d[t * 4 + 2] = 8; d[t * 4 + 3] = a * 255; } fogG.putImageData(fogD, 0, 0);
  }
  const turnTo = (a, b, most) => { let d = (b - a) % (2 * Math.PI); if (d > Math.PI) d -= 2 * Math.PI; if (d < -Math.PI) d += 2 * Math.PI; return a + Math.max(-most, Math.min(most, d)); };
  /** How a unit or a building looks now. It follows the battle, but turns, rolls and kicks back in its own time. */
  function pose(e, x, y, now, dt) {
    let v = B.looks.get(e.id); if (!v) { B.looks.set(e.id, v = { x, y, a: Math.atan2(e.dy || 1, e.dx || 0), t: Math.atan2(e.ay || 1, e.ax || 0), kick: 0, walk: 0, moving: false, at: now, spin: e.id, up: e.b && B.w.tick - e.born < 9 && B.w.tick > 5 ? 0 : 1, mark: 0, puff: 0 }); if (!e.b) v.t = v.a; }
    if (now - v.at > 400 || Math.abs(x - v.x) + Math.abs(y - v.y) > 2) { v.x = x; v.y = y; } v.at = now; if (!dt) return v; const s = dt / 1000, f = B.fx; v.kick = Math.max(0, v.kick - dt / 190);
    if (e.b) {
      if (v.up < 1) { v.up = Math.min(1, v.up + dt / 1000); if (Math.random() < dt / 45) f.dust(e.x + Math.random() * e.w, e.y + Math.random() * e.h, 1.3); } v.spin += s * (S.low(B.w.players[e.p]) ? .15 : 1.1); if (e.tg) v.t = turnTo(v.t, Math.atan2(e.ay, e.ax), s * 9); else v.t += Math.sin(now / 1900 + e.id) * s * .35; return v;
    }
    const to = 1 - Math.exp(-dt / 45), nx = v.x + (x - v.x) * to, ny = v.y + (y - v.y) * to, gone = Math.hypot(nx - v.x, ny - v.y); v.x = nx; v.y = ny; const going = Math.abs(e.x - e.px) + Math.abs(e.y - e.py) > .035; v.still = going ? 0 : (v.still || 0) + dt; v.moving = v.still < 140 && !B.paused; v.walk += gone;
    const tank = A.tank(e.k), h = v.moving ? Math.atan2(e.dy, e.dx) : e.tg && A.fixed(e.k) ? Math.atan2(e.ay, e.ax) : v.a; v.a = turnTo(v.a, h, s * (tank ? 5.5 : 13)); v.t = turnTo(v.t, e.tg ? Math.atan2(e.ay, e.ax) : v.moving || tank ? v.a : v.t, s * (tank ? 6.5 : 14)); if (tank && v.moving) { v.mark += gone; if (v.mark > .24) { v.mark = 0; f.track(v.x, v.y, Math.cos(v.a), Math.sin(v.a), { light: .31, heavy: .38, scout: .23, raider: .3, barrage: .3, bastion: .46, hunter: .34, arc: .34 }[e.k] || .36); if (Math.random() < .55) f.dust(v.x - Math.cos(v.a) * .5, v.y - Math.sin(v.a) * .5, .8); } } return v;
  }
  /** Chimneys smoke, wrecked things burn, harvesters throw up ore. */
  function breathe(e, v, dt) {
    const f = B.fx, K = S.KINDS[e.k], hurt = e.hp / K.hp, now = p => Math.random() < p * dt / 1000, at = (x, y, z) => { const [a, b] = A.iso(x, y); return [a, b, z]; }; if (e.b && v.up < 1) return;
    if (e.b) { const on = !S.low(B.w.players[e.p]); if (on && e.k === "power") for (const x of [.86, 2.14]) if (now(2.6)) f.smoke(...at(e.x + x, e.y + .78, 64), 1.25, "steam", .3); if (on && e.k === "refinery" && now(3.4)) f.smoke(...at(e.x + 1.66, e.y + .38, 80), .7, "smoke", .4); if (on && e.k === "factory" && B.w.players[e.p].q.tanks.length && now(4)) f.smoke(...at(e.x + 3.6, e.y + (Math.random() < .5 ? .5 : .85), 64), .75, "smoke", .42); if (hurt < .55) { const n = e.w * e.h > 4 ? 3 : 1, m = hurt < .28 ? 2.2 : 1; for (let i = 0; i < n; i++) if (now(9 * m)) { const r = (i * 37 + e.id * 13) % 10 / 10, q = (i * 53 + e.id * 7) % 10 / 10; f.flame(...at(e.x + e.w * (.25 + r * .5), e.y + e.h * (.25 + q * .5), A.BODY[e.k] * .62), hurt < .28 ? 1.25 : .85); } } }
    else if (K.heals) { if (B.w.tick - (e.did || -99) < 6 && now(5)) f.heal(...at(v.x, v.y, 30)); }
    else if (K.tank) { if (hurt < .4 && now(6)) f.smoke(...at(v.x, v.y, 18), .6); if (e.k === "harvester" && e.o.t === "harvest" && !e.o.back && !v.moving && B.w.ore[Math.floor(e.y) * N + Math.floor(e.x)] && now(16)) { const [a, b, z] = at(v.x + Math.cos(v.a) * .85, v.y + Math.sin(v.a) * .85, 6); f.sparks(a, b, z, 1, 34); if (now(5)) f.dust(v.x + Math.cos(v.a) * .85, v.y + Math.sin(v.a) * .85, .7); } }
  }

  function draw(now) {
    if (!B) return; pump(now); if (!B) return; const w = B.w, c = B.cam, dt = Math.min(60, now - (draw.last || now)), run = B.paused || B.over ? 0 : dt; draw.last = now; scroll(dt); mist(dt); B.fx.step(run); A.bake(1);
    const k = B.paused || B.over ? 1 : Math.max(0, Math.min(1, (now - B.last) / B.ms)), q = B.fx.shake * c.z, jx = q ? Math.sin(now * .071) * q : 0, jy = q ? Math.cos(now * .093) * q * .7 : 0, zoom = D * c.z, ox = Math.round(D * (W / 2 - c.x * c.z + jx)), oy = Math.round(D * (H / 2 - c.y * c.z + jy)); // between the last two ticks, so movement is smooth
    g.setTransform(1, 0, 0, 1, 0, 0); if (land) { land.draw((view.width / 2 - ox) / zoom, (view.height / 2 - oy) / zoom, zoom, now / 1000); g.clearRect(0, 0, view.width, view.height); } else { g.fillStyle = "#0B0E08"; g.fillRect(0, 0, view.width, view.height); } g.setTransform(zoom, 0, 0, zoom, ox, oy); if (!land) g.drawImage(B.ground, -N * A.TX, 0);
    const l = c.x - W / 2 / c.z - 110, r = c.x + W / 2 / c.z + 110, t = c.y - H / 2 / c.z - 50, b = c.y + H / 2 / c.z + 140, onP = (X, Y) => X > l && X < r && Y > t && Y < b, on = (x, y) => onP((x - y) * A.TX, (x + y) * A.TY);
    for (const p of B.props.under) if (on(p.x, p.y)) A.prop(g, p); B.fx.under(g, onP);
    for (let i = 0; i < N * N; i++) if (w.ore[i]) { const x = i % N, y = (i - x) / N; if (on(x, y) && (!B.setup.fog || B.known[i])) { A.ore(g, x, y, w.ore[i]); if (Math.random() < run / 9000) { const [X, Y] = A.iso(x + .2 + Math.random() * .6, y + .2 + Math.random() * .6); B.fx.shine(X, Y, 12); } } }
    const list = []; for (const p of B.props) if (on(p.x, p.y)) list.push(p);
    for (const e of w.list) { if (!on(S.cx(e), S.cy(e)) || !drawn(e)) continue; const v = pose(e, e.b ? e.x : e.px + (e.x - e.px) * k, e.b ? e.y : e.py + (e.y - e.py) * k, now, run), x = e.b ? e.x : v.x, y = e.b ? e.y : v.y; if (run && shows(e)) breathe(e, v, run); list.push({ e, v, x, y, d: e.b ? x + y + (e.w + e.h) / 2 : x + y }); }
    list.sort((a, q) => a.d - q.d); const swept = B.drag && B.drag.on ? new Set(boxed().map(e => e.id)) : null;
    for (const o of list) if (o.e && (B.pick.has(o.e.id) || (swept && swept.has(o.e.id)) || o.e.id === B.hover)) ring(o, now, !B.pick.has(o.e.id)); for (const o of list) if (o.e) { if (o.e.b) A.building(g, o.e, B.colour[o.e.p], o.v); else A.unit(g, o.e, B.colour[o.e.p], o.x, o.y, o.v); } else A.prop(g, o);
    B.fx.over(g, onP); marks(now);
    if (B.setup.fog) { g.save(); g.transform(A.TX, A.TY, -A.TX, A.TY, 0, 0); g.imageSmoothingEnabled = true; g.imageSmoothingQuality = "high"; g.drawImage(fog, 0, 0); g.restore(); }
    for (const o of list) if (o.e && (B.pick.has(o.e.id) || o.e.id === B.hover || (o.e.hp < S.KINDS[o.e.k].hp && shows(o.e)))) bar(o);
    rally(now); ghost(now); box(); steer(); aim();
    if (now - (draw.slow || 0) > 150) { draw.slow = now; small(); hud(); if (B && B.looks.size > w.list.length + 60) for (const id of B.looks.keys()) if (!w.by.has(id)) B.looks.delete(id); } money(dt); requestAnimationFrame(draw);
  }
  /** What is picked: a ring under a unit, corners round a building. soft: only pointed at. */
  function ring(o, now, soft) {
    const e = o.e, c = e.p === B.me ? "#A6F56F" : w2(e) ? "#7CC4FF" : "#FF7468"; g.strokeStyle = c; g.globalAlpha = soft ? .5 : 1; g.lineWidth = 2;
    if (e.b) { const m = .12, p = [[-m, -m], [e.w + m, -m], [e.w + m, e.h + m], [-m, e.h + m]].map(([i, j]) => A.iso(o.x + i, o.y + j)); g.beginPath(); p.forEach(([x, y], i) => { for (const q of [p[(i + 1) % 4], p[(i + 3) % 4]]) { g.moveTo(x, y); g.lineTo(x + (q[0] - x) * .24, y + (q[1] - y) * .24); } }); g.lineWidth = 2.6; g.stroke(); }
    else { const [x, y] = A.iso(o.x, o.y), at = B.picked && now - B.picked < 220 ? 1 + (1 - (now - B.picked) / 220) * .45 : 1, r = S.KINDS[e.k].r * 60 * (soft ? 1 : at) + 2; g.beginPath(); g.ellipse(x, y, r, r / 2, 0, 0, 7); g.globalAlpha *= .22; g.fillStyle = c; g.fill(); g.globalAlpha = soft ? .5 : 1; g.stroke(); } g.globalAlpha = 1;
  }
  const w2 = e => B.w.players[e.p].team === B.team;
  function bar(o) {
    const e = o.e, K = S.KINDS[e.k], f = Math.max(0, e.hp / K.hp), n = e.b ? 30 + e.w * 10 : K.tank ? 34 : 20, [x, y] = e.b ? A.iso(o.x + e.w / 2, o.y + e.h / 2, A.TALLEST[e.k] + 6) : A.iso(o.x, o.y, K.tank ? 40 : 34), h = e.b ? 6 : 5, l = Math.round(x - n / 2), t = Math.round(y);
    g.fillStyle = "rgba(10,12,8,.82)"; g.beginPath(); g.roundRect(l - 1, t - 1, n + 2, h + 2, 2.5); g.fill(); g.fillStyle = f > .6 ? "#55D88B" : f > .3 ? "#F0BE38" : "#F4594F"; g.fillRect(l, t, n * f, h); g.fillStyle = "rgba(255,255,255,.3)"; g.fillRect(l, t, n * f, 1.4); g.fillStyle = "rgba(10,12,8,.6)"; const s = e.b ? 8 : K.tank ? 5 : 3; for (let i = 1; i < s; i++) g.fillRect(l + n * i / s, t, .8, h);
    if (e.k === "harvester" && e.p === B.me && e.load) { g.fillStyle = "rgba(10,12,8,.82)"; g.fillRect(l - 1, t + h + 1, n + 2, 4); g.fillStyle = "#F7C63C"; g.fillRect(l, t + h + 1, n * Math.min(1, e.load / K.load), 3); } if (e.fix) { g.font = "14px 'Segoe Fluent Icons'"; g.fillStyle = "#F4D26A"; g.fillText("\uE90F", x + n / 2 + 5, y + 9); }
  }
  function rally(now) { const p = B.w.players[B.me]; for (const e of picked()) { const tab = e.b && e.p === B.me && S.KINDS[e.k].makes, r = tab && p.rally[tab]; if (!r) continue; const [x, y] = A.iso(S.cx(e), S.cy(e)), [X, Y] = A.iso(r[0], r[1]); g.setLineDash([8, 6]); g.lineDashOffset = -now / 45; g.strokeStyle = "rgba(155,232,107,.7)"; g.lineWidth = 2; g.beginPath(); g.moveTo(x, y); g.lineTo(X, Y); g.stroke(); g.setLineDash([]); g.fillStyle = "#9BE86B"; g.beginPath(); g.moveTo(X, Y); g.lineTo(X, Y - 22); g.lineTo(X + 14, Y - 17); g.lineTo(X, Y - 12); g.fill(); } }
  const spot = k => { const K = S.KINDS[k], [x, y] = toWorld(B.mouse.x, B.mouse.y); return [Math.round(x - K.w / 2), Math.round(y - K.h / 2)]; };
  function ghost(now) { if (!B.mode || !B.mode.place || !B.mouse.in) return; const [x, y] = spot(B.mode.place); A.ghost(g, B.mode.place, x, y, S.canPlace(B.w, B.me, B.mode.place, x, y) && (!B.setup.fog || B.known[y * N + x]), B.colour[B.me], now); }
  /** While the right button scrolls: where it was pressed, and which way it pulls. */
  function steer() { const s = B.steer; if (!s || !s.on) return; const m = B.mouse, a = Math.atan2(m.y - s.y, m.x - s.x); g.setTransform(D, 0, 0, D, 0, 0); g.lineCap = "round"; for (const [w, c] of [[5, "rgba(10,12,8,.6)"], [2, "#FFFFFF"]]) { g.strokeStyle = c; g.lineWidth = w; g.beginPath(); g.moveTo(s.x + 11, s.y); g.arc(s.x, s.y, 11, 0, 7); g.moveTo(s.x + Math.cos(a) * 11, s.y + Math.sin(a) * 11); g.lineTo(m.x, m.y); for (const q of [2.6, -2.6]) { g.moveTo(m.x, m.y); g.lineTo(m.x + Math.cos(a + q) * 11, m.y + Math.sin(a + q) * 11); } g.stroke(); } }
  function box() { const d = B.drag; if (!d || !d.on) return; g.setTransform(D, 0, 0, D, 0, 0); g.strokeStyle = "#9BE86B"; g.lineWidth = 1; g.fillStyle = "rgba(155,232,107,.12)"; const a = [Math.min(d.x, B.mouse.x), Math.min(d.y, B.mouse.y), Math.abs(d.x - B.mouse.x), Math.abs(d.y - B.mouse.y)]; g.fillRect(...a); g.strokeRect(...a); }
  function small() {
    const k = 504 / (N * A.TX * 2); mini.setTransform(1, 0, 0, 1, 0, 0); mini.fillStyle = "#0B0E08"; mini.fillRect(0, 0, 504, 252); if (plans.has(B.w.map)) mini.drawImage(plans.get(B.w.map), 0, 0, 504, 252);
    if (B.setup.fog) { mini.setTransform(A.TX * k, A.TY * k, -A.TX * k, A.TY * k, 252, 0); mini.drawImage(fog, 0, 0); mini.setTransform(1, 0, 0, 1, 0, 0); }
    for (const e of B.w.list) if (drawn(e)) { const [x, y] = A.iso(S.cx(e), S.cy(e)), s = e.b ? 6 + e.w * 2.5 : 6; mini.fillStyle = "#0B0E08"; mini.fillRect(x * k + 252 - s / 2 - 1, y * k - s / 2 - 1, s + 2, s + 2); mini.fillStyle = B.colour[e.p]; mini.fillRect(x * k + 252 - s / 2, y * k - s / 2, s, s); }
    const c = B.cam; mini.strokeStyle = "#fff"; mini.lineWidth = 2; mini.strokeRect((c.x - W / 2 / c.z) * k + 252, (c.y - H / 2 / c.z) * k, W / c.z * k, H / c.z * k);
  }

  // ---------- the panel
  let made = [];
  const TAB = { base: "Base", troops: "Troops", tanks: "Tanks" };
  function cards() {
    $("tabs").replaceChildren(...S.TABS.map(t => { const b = button("", TAB[t], () => { B.tab = t; cards(); $("view").focus(); }); b.setAttribute("aria-pressed", B.tab === t); return b; }));
    made = Object.values(S.KINDS).filter(K => K.tab === B.tab && (!K.nation || K.nation === B.slots[B.me].nation)).map(K => {
      const b = button("make" + (K.nation ? " own " + K.nation : ""), "", () => press(K));
      const pic = el("canvas"); pic.width = 208; pic.height = 168; pic.getContext("2d").drawImage(iconOf(K.k, B.colour[B.me]), 0, 0); if (K.nation) b.append(sign(K.nation)); const line = el("i"), n = el("em"); line.hidden = n.hidden = true;
      b.append(pic, el("span", "", K.name), el("span", "", number(K.cost)), line, n); b.oncontextmenu = e => { e.preventDefault(); say({ t: "cancel", k: K.k }); if (B.mode && B.mode.place === K.k) mode(null); }; b.onmouseenter = () => { B.about = K; hud(); }; b.onmouseleave = () => { B.about = null; hud(); };
      return { K, b, line, n };
    });
    $("cards").replaceChildren(...made.map(m => m.b)); hud();
  }
  function press(K) { const q = B.w.players[B.me].q; $("view").focus(); if (K.b && q.base && q.base.k === K.k && q.base.ready) return mode({ place: K.k }); const no = S.blocked(B.w, B.me, K.k); if (no) return note(no); say({ t: "make", k: K.k }); }
  const ABOUT = { power: "Gives 100 power", refinery: "Turns ore into money. Comes with a harvester", barracks: "Trains troops. Each extra one adds 50% speed", factory: "Makes and repairs tanks. Each extra one adds 50% speed", turret: "Guards the ground around it. Needs power", lab: "Opens the tower, the barrage and your nation's vehicle", tower: "A heavy turret with long reach. Needs power",
    grenadier: "Hits a small area. Good on groups", medic: "Heals the troops around it by itself", burner: "Burns troops and buildings up close", sapper: "Runs in and blows up a building. One use", ranger: "Reaches furthest on foot. One shot, one soldier", shock: "Electric shots that hurt tanks most", scout: "Cheap and fast. Sees furthest", barrage: "Twelve rockets over a wide area. Can't hit close by", bastion: "Two cannons, slow and tough. Repairs itself", raider: "The fastest unit. Two rockets, then away", hunter: "Outranges every tank. Weak up close", arc: "Lightning that jumps to three targets",
    hq: "A second one keeps you in the battle", rifle: "Cheap. Strong against troops", rocket: "Strong against tanks and buildings", engineer: "Takes over a building that is down to half", light: "Fast. Strong against riflemen", heavy: "Slow, tough and strong", artillery: "Reaches furthest, breaks easily", harvester: "Brings ore to the refinery" };
  function hud() {
    if (!B) return; const w = B.w, p = w.players[B.me], q = p.q; $("hPower").textContent = `${p.used} of ${Math.round(p.made)}`; $("hud").classList.toggle("low", S.low(p)); $("hTime").textContent = time(w.tick);
    for (const { K, b, line, n } of made) {
      const list = K.b ? (q.base && q.base.k === K.k ? [q.base] : []) : q[K.tab].filter(x => x.k === K.k), now = K.b ? q.base : q[K.tab][0], on = now && now.k === K.k, ready = on && now.ready, no = S.blocked(w, B.me, K.k);
      b.classList.toggle("no", !!no && !list.length); b.classList.toggle("on", !!on && !ready); b.classList.toggle("ready", !!ready); line.hidden = !on || ready; if (on) line.style.setProperty("--p", 1 - now.left / now.time); n.hidden = !ready && (K.b || !list.length); n.textContent = ready ? "Place" : list.length;
    }
    let a = "", s = ""; if (B.about) { const no = S.blocked(w, B.me, B.about.k); a = no || `${B.about.name}, ${number(B.about.cost)}`; s = ABOUT[B.about.k] + "."; }
    else { const b = q.base, t = q.troops[0] || q.tanks[0], f = x => `${S.KINDS[x.k].name}, ${Math.ceil(x.left * B.ms / 1000 / (S.low(p) ? .4 : 1) / (S.KINDS[x.k].b ? 1 : S.pace(p.has[S.KINDS[x.k].tank ? "factory" : "barracks"] || 1) * S.drill(p, S.KINDS[x.k].tab)))} s left`; a = b ? b.ready ? `${S.KINDS[b.k].name} is ready to place` : `Building ${f(b)}` : t ? `Making ${f(t)}` : "Nothing being made"; s = S.low(p) ? "Not enough power: everything is slow and turrets are off." : b && t ? `Making ${f(t)}` : p.alive ? "Right click a card to cancel one." : "Your base is gone."; }
    $("say1").textContent = a; $("say2").textContent = s;
    for (const id of [...B.pick]) if (!w.by.has(id) || !shows(w.by.get(id))) B.pick.delete(id); actions();
  }
  /** The ore counts up and down to what you have. */
  let paid = "";
  function money(dt) { if (!B) return; const to = B.w.players[B.me].ore, d = to - B.shown; B.shown = Math.abs(d) < 2 ? to : B.shown + d * (1 - Math.exp(-dt / 110)); const t = number(B.shown); if (t !== paid) $("hOre").textContent = paid = t; }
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
  /** Where a unit is on the map: as it is drawn, or as the battle has it when it is out of view. */
  const where = e => { const v = B.looks.get(e.id); return v && performance.now() - v.at < 250 ? v : e; };
  /** What is under the mouse, as it is drawn: the nearest unit by its own size, or the frontmost building. */
  function under(sx, sy) {
    let best = null, score = 1; const z = B.cam.z, c = B.cam, X = (sx - W / 2) / z + c.x, Y = (sy - H / 2) / z + c.y, slack = Math.max(0, 5 / z - 3);
    for (const e of B.w.list) if (!e.b && shows(e)) { const v = where(e), tank = S.KINDS[e.k].tank, [x, y] = A.iso(v.x, v.y, tank ? 11 : 13), d = Math.hypot((x - X) / ((tank ? 27 + S.KINDS[e.k].r * 12 : 12) + slack), (y - Y) / ((tank ? 21 : 18) + slack)); if (d < score) { score = d; best = e; } } if (best) return best;
    let front = -1; for (const e of B.w.list) if (e.b && drawn(e)) { const [x, y] = A.iso(e.x, e.y), h = A.BODY[e.k], l = x - e.h * A.TX, r = x + e.w * A.TX, d = e.x + e.y + e.w + e.h; if (X < l || X > r || d < front) continue; const low = y + (e.w + e.h) * A.TY - (X < x + (e.w - e.h) * A.TX ? (x + (e.w - e.h) * A.TX - X) / 2 : (X - x - (e.w - e.h) * A.TX) / 2), high = y - h + Math.abs(X - x) / 2; if (Y <= low && Y >= high) { front = d; best = e; } } return best;
  }
  function rightClick(sx, sy, world) {
    const [x, y] = world || toWorld(sx, sy), ids = army(), e = world ? null : under(sx, sy); if (x < 0 || y < 0 || x >= N || y >= N) return;
    if (!ids.length) { const b = picked().filter(q => q.b && q.p === B.me && S.KINDS[q.k].makes); if (b.length) say({ t: "rally", ids: b.map(q => q.id), x, y }); return; }
    if (e && S.foes(B.w, B.me, e.p)) { say({ t: "attack", ids, id: e.id }); mark(S.cx(e), S.cy(e), "#FF7468", e.b ? e.w * 34 : 34); }
    else if (e && e.b && e.p === B.me && e.k === "factory") say({ t: "fix", ids }); else if (B.w.ore[Math.floor(y) * N + Math.floor(x)] && picked().some(q => q.k === "harvester")) { say({ t: "harvest", ids, x, y }); mark(x, y, "#F4D26A"); } else { say({ t: "move", ids, x, y }); mark(x, y, "#9BE86B"); }
  }
  /** A ring where you sent them. */
  function mark(x, y, c, r = 24) { const at = performance.now(), m = { x, y, c, at, r }; B.marks = [...(B.marks || []).filter(q => at - q.at < 520), m]; }
  function marks(now) { for (const m of B.marks || []) { const k = (now - m.at) / 520; if (k >= 1 || k < 0) continue; const e = 1 - (1 - k) ** 3, [x, y] = A.iso(m.x, m.y); g.globalAlpha = Math.min(1, (1 - k) * 2.2); g.strokeStyle = g.fillStyle = m.c; g.lineWidth = 2.4; g.beginPath(); g.ellipse(x, y, m.r * (1.15 - e * .6), m.r * (1.15 - e * .6) / 2, 0, 0, 7); g.stroke(); for (let i = 0; i < 4; i++) { const a = i * Math.PI / 2, d = m.r * (1.7 - e * 1.05), X = x + Math.cos(a) * d, Y = y + Math.sin(a) * d / 2, u = -Math.cos(a), v = -Math.sin(a) / 2; g.beginPath(); g.moveTo(X + u * 8, Y + v * 8); g.lineTo(X - v * 10, Y + u * 5); g.lineTo(X + v * 10, Y - u * 5); g.fill(); } g.globalAlpha = 1; } }
  // The pointer says what a click would do here.
  const POINT = (() => { const pic = (f, x, y, or) => { const c = A.make(32, 32), q = c.getContext("2d"); q.lineCap = q.lineJoin = "round"; for (const [w, s] of [[5, "rgba(10,12,8,.75)"], [2.2, null]]) { q.lineWidth = w; f(q, s); } return `url(${c.toDataURL()}) ${x} ${y}, ${or}`; }, lines = (q, s, c, l) => { q.strokeStyle = s || c; q.beginPath(); for (const p of l) p.forEach(([x, y], i) => i ? q.lineTo(x, y) : q.moveTo(x, y)); q.stroke(); };
    const foe = c => (q, s) => { lines(q, s, c, [[[16, 2], [16, 10]], [[16, 22], [16, 30]], [[2, 16], [10, 16]], [[22, 16], [30, 16]]]); q.beginPath(); q.arc(16, 16, 9, 0, 7); q.stroke(); }, go = (q, s) => lines(q, s, "#A6F56F", [[[16, 3], [16, 10]], [[12, 7], [16, 11], [20, 7]], [[16, 29], [16, 22]], [[12, 25], [16, 21], [20, 25]], [[3, 16], [10, 16]], [[7, 12], [11, 16], [7, 20]], [[29, 16], [22, 16]], [[25, 12], [21, 16], [25, 20]]]), dig = (q, s) => lines(q, s, "#F7C63C", [[[16, 5], [25, 14], [16, 27], [7, 14], [16, 5]], [[7, 14], [25, 14]]]), pick = (q, s) => lines(q, s, "#FFFFFF", [[[5, 11], [5, 5], [11, 5]], [[21, 5], [27, 5], [27, 11]], [[27, 21], [27, 27], [21, 27]], [[11, 27], [5, 27], [5, 21]]]);
    return { attack: pic(foe("#FF7468"), 16, 16, "crosshair"), move: pic(go, 16, 16, "default"), ore: pic(dig, 16, 16, "default"), pick: pic(pick, 16, 16, "pointer"), plain: "default", scroll: "none", take: pic(foe("#7CC4FF"), 16, 16, "crosshair") }; })();
  let shape = "";
  function aim() {
    if (!B) return; const m = B.mouse, e = B.hover && B.w.by.get(B.hover), have = picked().filter(q => q.p === B.me && !q.b); let s = "plain"; if (B.steer && B.steer.on) s = "scroll"; else if (B.mode && B.mode.attack) s = "attack"; else if (B.mode || B.over || (B.drag && B.drag.on)) s = "plain";
    else if (e && have.length && S.foes(B.w, B.me, e.p)) s = have.every(q => q.k === "engineer") && e.b ? "take" : "attack"; else if (e) s = "pick"; else if (have.length && m.in) { const [x, y] = toWorld(m.x, m.y); s = x < 0 || y < 0 || x >= N || y >= N ? "plain" : have.some(q => q.k === "harvester") && B.w.ore[Math.floor(y) * N + Math.floor(x)] ? "ore" : "move"; } if (s !== shape) view.style.cursor = POINT[shape = s];
  }
  const at = e => { const r = view.getBoundingClientRect(); B.mouse.x = e.clientX - r.left; B.mouse.y = e.clientY - r.top; };
  view.onpointerenter = () => { if (B) B.mouse.in = true; }; view.onpointerleave = () => { if (B) { B.mouse.in = false; B.hover = null; } };
  /** Your units inside the box being drawn; soldiers and tanks before harvesters. */
  function boxed() { const d = B.drag, m = B.mouse, l = Math.min(d.x, m.x), r = Math.max(d.x, m.x), t = Math.min(d.y, m.y), b = Math.max(d.y, m.y), got = B.w.list.filter(q => { if (q.b || q.p !== B.me) return false; const v = where(q), [x, y] = toScreen(v.x, v.y, 10); return x >= l - 6 && x <= r + 6 && y >= t - 6 && y <= b + 6; }), fight = got.filter(q => S.KINDS[q.k].range || S.KINDS[q.k].heals); return fight.length ? fight : got; }
  // Left picks at once, on the press. Right gives an order on a click, and scrolls while it is held and pulled.
  view.onpointerdown = e => {
    if (!B) return; at(e); view.focus(); view.setPointerCapture(e.pointerId); const { x, y } = B.mouse; B.cam.goal = null;
    if (e.button === 1) { e.preventDefault(); B.pan = { x, y }; return; }
    if (e.button === 2) { B.drag = null; B.steer = { x, y, on: false }; return; }
    if (e.button !== 0) return;
    if (B.mode && B.mode.place) { const k = B.mode.place, [X, Y] = spot(k); if (S.canPlace(B.w, B.me, k, X, Y)) { say({ t: "place", x: X, y: Y }); mode(null); } else note("It needs free ground near your base"); return; }
    if (B.mode && B.mode.attack) { const [X, Y] = toWorld(x, y), q = under(x, y), ids = army(); if (q && S.foes(B.w, B.me, q.p)) say({ t: "attack", ids, id: q.id }); else say({ t: "amove", ids, x: X, y: Y }); mark(X, Y, "#FF7468"); return mode(null); }
    B.drag = { x, y, on: false, add: e.shiftKey }; const q = under(x, y), now = performance.now(), twice = q && B.click && now - B.click.at < 380 && B.click.k === q.k; B.click = { at: now, k: q && q.k }; B.drag.hit = !!q; if (!q) return;
    if (twice && q.p === B.me && !q.b) { for (const v of B.w.list) if (v.p === B.me && v.k === q.k) { const [a, b] = toScreen(v.x, v.y); if (a > 0 && b > 0 && a < W && b < H) B.pick.add(v.id); } }
    else if (e.shiftKey) { if (B.pick.has(q.id)) B.pick.delete(q.id); else if (!q.b && q.p === B.me) B.pick.add(q.id); } else { B.pick.clear(); B.pick.add(q.id); } B.picked = now; actions();
  };
  view.onpointermove = e => { if (!B) return; at(e); const m = B.mouse, d = B.drag, p = B.pan, s = B.steer; m.in = true; if (p) { B.cam.x -= (m.x - p.x) / B.cam.z; B.cam.y -= (m.y - p.y) / B.cam.z; p.x = m.x; p.y = m.y; hold(); } if (s && Math.hypot(m.x - s.x, m.y - s.y) > 7) s.on = true; if (d && Math.abs(m.x - d.x) + Math.abs(m.y - d.y) > 8) d.on = true; if (!d && !s) { const q = under(m.x, m.y); B.hover = q ? q.id : null; } };
  view.onpointerup = e => {
    if (!B) return; at(e); if (e.button === 1) { B.pan = null; return; }
    if (e.button === 2) { const s = B.steer; B.steer = null; if (!s || s.on) return; if (B.mode) return mode(null); return rightClick(s.x, s.y); }
    const d = B.drag; if (!d || e.button !== 0) return; if (d.on) { const got = boxed(); if (!d.add) B.pick.clear(); for (const q of got) B.pick.add(q.id); B.picked = performance.now(); } else if (!d.hit && !d.add) B.pick.clear(); B.drag = null; actions();
  };
  view.onpointercancel = view.onlostpointercapture = e => { if (B && !e.buttons) B.drag = B.pan = B.steer = null; };
  view.oncontextmenu = $("mini").oncontextmenu = e => e.preventDefault();
  view.onwheel = e => { if (!B) return; e.preventDefault(); at(e); const c = B.cam; c.goal = null; c.to = Math.max(.45, Math.min(2, c.to * Math.exp(-Math.max(-160, Math.min(160, e.deltaY)) * .0016))); c.on = [B.mouse.x, B.mouse.y]; };
  const onMini = e => { const r = $("mini").getBoundingClientRect(), X = ((e.clientX - r.left) / r.width * 2 - 1) * N * A.TX, Y = (e.clientY - r.top) / r.height * N * A.TY * 2; return [(X / A.TX + Y / A.TY) / 2, (Y / A.TY - X / A.TX) / 2]; };
  $("mini").onpointerdown = e => { if (!B) return; const p = onMini(e); if (e.button === 2) return rightClick(0, 0, p); $("mini").setPointerCapture(e.pointerId); B.miniDrag = true; center(...p); }; $("mini").onpointermove = e => { if (B && B.miniDrag) center(...onMini(e)); }; $("mini").onpointerup = () => { if (B) B.miniDrag = false; };
  /** Moves the view: arrows, the screen's edges and the held right button. It gathers speed and slows down softly. */
  function scroll(dt) {
    const k = B.keys, m = B.mouse, c = B.cam, e = 12, s = B.steer; let x = 0, y = 0, now = false; if (k.has("ArrowLeft")) x--; if (k.has("ArrowRight")) x++; if (k.has("ArrowUp")) y--; if (k.has("ArrowDown")) y++;
    if (m.in && !B.drag && !s && document.hasFocus() && !B.over) { if (m.x < e) x--; if (m.x > W - e) x++; if (m.y < e) y--; if (m.y > H - e) y++; } if (x || y) { x = Math.sign(x); y = Math.sign(y); c.push = Math.min(1, c.push + dt / 650); const l = Math.hypot(x, y), v = (.85 + 1.5 * c.push) / l; x *= v; y *= v; c.goal = null; } else c.push = 0;
    if (s && s.on) { const X = m.x - s.x, Y = m.y - s.y, d = Math.hypot(X, Y), v = Math.min(4.5, d * .0085 + d * d * .00003); x = X / (d || 1) * v; y = Y / (d || 1) * v; now = true; c.goal = null; }
    const f = 1 - Math.exp(-dt / (now ? 35 : 70)); c.vx += (x - c.vx) * f; c.vy += (y - c.vy) * f; if (Math.abs(c.vx) + Math.abs(c.vy) > .01) { c.x += c.vx * dt / c.z; c.y += c.vy * dt / c.z; hold(); } else c.vx = c.vy = 0;
    if (c.goal) { const q = 1 - Math.exp(-dt / 75), X = c.goal[0] - c.x, Y = c.goal[1] - c.y; c.x += X * q; c.y += Y * q; if (Math.hypot(X, Y) < 1) c.goal = null; hold(); }
    if (Math.abs(c.to - c.z) > .001) { const [a, b] = c.on || [W / 2, H / 2], p = [(a - W / 2) / c.z + c.x, (b - H / 2) / c.z + c.y]; c.z += (c.to - c.z) * (1 - Math.exp(-dt / 60)); if (Math.abs(c.to - c.z) <= .001) c.z = c.to; c.x = p[0] - (a - W / 2) / c.z; c.y = p[1] - (b - H / 2) / c.z; hold(); }
  }
  /** Q, W and E pick your fighters, soldiers or tanks: those on screen, or with a second press all over the map. Shift adds. */
  const ARMY = { q: ["units", () => true], w: ["infantry", K => !K.tank], e: ["tanks", K => K.tank] };
  function muster(k, add) {
    const now = performance.now(), all = B.lastArmy && B.lastArmy.k === k && now - B.lastArmy.at < 400, [name, fits] = ARMY[k], mine = B.w.list.filter(u => u.p === B.me && !u.b && (S.KINDS[u.k].range || S.KINDS[u.k].heals) && fits(S.KINDS[u.k])); B.lastArmy = { k, at: now };
    const got = all ? mine : mine.filter(u => { const v = where(u), [x, y] = toScreen(v.x, v.y, 10); return x > 0 && y > 0 && x < W && y < H; });
    if (!got.length) return note(mine.length ? `No ${name} on screen. Press ${k.toUpperCase()} twice for all` : `You have no ${name}`); if (!add) B.pick.clear(); for (const u of got) B.pick.add(u.id); B.picked = now; actions();
  }
  addEventListener("keydown", e => {
    if (!B || document.querySelector("dialog[open]")) return; const k = e.key.toLowerCase(), digit = /^Digit([1-9])$/.exec(e.code); if (e.key.startsWith("Arrow")) { B.keys.add(e.key); e.preventDefault(); return; }
    if (digit) { e.preventDefault(); const n = digit[1]; if (e.ctrlKey) { B.groups[n] = army(); if (B.groups[n].length) note(`Group ${n} saved`); } else { const l = (B.groups[n] || []).filter(id => B.w.by.has(id)); if (!l.length) return; const now = performance.now(); if (B.lastGroup && B.lastGroup.n === n && now - B.lastGroup.at < 400) { const u = B.w.by.get(l[0]); glide(u.x, u.y); } B.lastGroup = { n, at: now }; B.pick = new Set(l); actions(); } return; }
    if (e.ctrlKey || e.altKey || e.metaKey) return;
    if (k === "escape") { if (B.mode) mode(null); else if (B.pick.size) { B.pick.clear(); actions(); } else pause(!B.paused); } else if (k === "a") { if (army().length) mode({ attack: true }); } else if (k === "g") act("guard"); else if (k === "s") act("stop"); else if (k === "r") act("fix"); else if (k === "h") home(true); else if (k === "p") pause(!B.paused);
    else if (ARMY[k]) { if (!e.repeat) muster(k, e.shiftKey); } else if (k === " " && e.target.tagName !== "BUTTON") { if (B.alarm) glide(...B.alarm); } else return; e.preventDefault();
  });
  addEventListener("keyup", e => { if (B) B.keys.delete(e.key); }); addEventListener("blur", () => { if (B) { B.keys.clear(); B.mouse.in = false; B.steer = B.pan = B.drag = null; } });
  function pause(on) { if (!B || B.live || B.over) return; B.paused = on; B.next = performance.now(); $("paused").hidden = !on; }
  $("pause").onclick = () => pause(!B.paused); $("resume").onclick = () => pause(false);
  $("quit").onclick = () => { if (!B || B.over) return; const m = B; if (!m.live) pause(true); $("overT").textContent = "Leave the battle?"; $("overP").textContent = m.live ? m.host ? "You are the host, so it ends for everyone." : "A bot plays on for you." : "It isn't saved."; $("overN").replaceChildren(); $("overYes").textContent = "Leave"; $("overYes").onclick = () => { m.over = true; if (m.live) { B = null; $("over").close(); $("game").hidden = true; $("lobby").hidden = false; alone(); } else menu(); }; $("overNo").hidden = false; $("overNo").textContent = "Stay"; $("overNo").onclick = () => $("over").close(); $("over").addEventListener("close", () => { $("overNo").textContent = "Menu"; if (B === m) pause(false); }, { once: true }); $("over").showModal(); };
  $("rules").onclick = () => $("help").showModal();
  addEventListener("pagehide", () => { if (net) net.leave(); });
  window.commandRoom = { land, get B() { return B; }, get M() { return M; }, say, toScreen, center }; // for the browser check

  // ---------- start
  (async () => {
    try { const s = await crew.storage.get("match"); if (s) { M = R.setup({ ...s, slots: (s.bots || []).map((b, i) => ({ nation: anyNation(), ...b, colour: i + 1 })) }); if (S.NATIONS[s.nation]) nation = s.nation; } } catch { /* the usual */ }
    M.slots = [mine(), ...M.slots].slice(0, 4); if (M.slots.length < 2) M.slots.push({ id: "", name: "Bot", bot: "easy", nation: anyNation(), colour: 1, team: 2 }); drawLobby(); crew.ready();
    try { const c = await crew.context(); me = c.user || null; team = (c.team || []).filter(p => p.accountId && me && p.accountId !== me.accountId); } catch { /* bots still play */ }
    if (!B && !net) { M.slots[0] = { ...M.slots[0], id: myId(), name: me && me.name || "You" }; drawLobby(); } look(); setInterval(look, 15000); crew.on("shown", look);
  })();
  fetch("meta.json").then(r => r.json()).then(m => { if (/^\d+(\.\d+)*$/.test(m.version || "")) { $("crewVer").textContent = m.version; $("crewVer").hidden = false; } }).catch(() => {});
})();
