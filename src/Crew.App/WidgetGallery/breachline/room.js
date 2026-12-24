// Breachline with teammates, without the page: the room's messages (crew-room.js's shared scheme) and the two ends of a
// match. The host's PC runs the whole match (sim.js) and sends everyone a picture of it twenty times a second. A guest
// sends their keys and aim, moves their own body at once so nothing feels late, and is eased to where the host has them.
// The others are drawn a tenth of a second behind, and the host judges a guest's shot against what they saw then.
// Loaded by index.html (window.BreachRoom, after crew-room.js, maps.js and sim.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./crew-room.js"), require("./maps.js"), require("./sim.js"));
  else root.BreachRoom = make(root.CrewRoom, root.BreachMaps, root.BreachSim);
})(typeof self !== "undefined" ? self : this, function (CrewRoom, Maps, S) {
  const { num, int, isObj, str } = CrewRoom.check, DT = 1 / 60, EVERY = 3, BEHIND = 6, REWIND = 24;
  const GUNS = Object.keys(S.GUNS), PHASES = ["buy", "live", "planted", "end", "over"], JAM = ["carried", "dropped", "planted"], HELD = ["held", "follow", "safe"], JOBS = ["", "plant", "defuse", "free"], LEVELS = ["easy", "medium", "hard"];
  const arr = (v, n) => Array.isArray(v) ? v.slice(0, n) : [], pos = v => num(v, -400, 400), r3 = v => Math.round(v * 1000) / 1000, wrap = a => Math.atan2(Math.sin(a), Math.cos(a));
  const setup = m => ({ map: Maps.MAPS.some(x => x.id === m.map) ? m.map : Maps.MAPS[0].id, length: m.length === "full" ? "full" : "short", level: LEVELS.includes(m.level) ? m.level : "medium", friendly: m.friendly === "on" ? "on" : "off" });

  const scheme = CrewRoom.make({
    prefix: "breachline", game: "Breachline", emoji: "\u{1F3AF}", play: "match", profile: v => ({ side: v.side === "cutters" ? "cutters" : "keepers" }),
    messages: {
      setup, loaded: () => ({}),
      start: (m, c) => ({ ...setup(m), seats: arr(m.seats, CrewRoom.MAX).map(s => isObj(s) && c.account(s.id) ? { id: s.id, name: c.name(s.name), slot: int(s.slot, 0, 9) } : null).filter(Boolean) }),
      in: m => ({ n: int(m.n, 0, 1e9), y: num(m.y, -1e5, 1e5), p: num(m.p, -1.5, 1.5), f: num(m.f, -1, 1), s: num(m.s, -1, 1), b: int(m.b, 0, 127), c: int(m.c, 0, 1e9), v: num(m.v, 0, 1e9) }),
      act: m => ({ slot: m.slot === 1 || m.slot === 2 ? m.slot : 0, pick: S.THROW.includes(m.pick) ? m.pick : null, buy: Object.prototype.hasOwnProperty.call(S.GUNS, m.buy) || Object.prototype.hasOwnProperty.call(S.GEAR, m.buy) ? m.buy : null }),
      snap: m => ({ s: isObj(m.s) ? m.s : null }), ev: m => ({ l: arr(m.l, 400), s: isObj(m.s) ? m.s : null }),
    },
  });

  /** Who sits where: everyone on the side they picked while it has room, else on the other. → [{id, name, slot}] */
  function seat(players, mapId) {
    const n = Maps.byId(mapId).team, used = [0, 0];
    return (players || []).slice(0, CrewRoom.MAX).map(p => { let t = p.side === "cutters" ? 1 : 0; if (used[t] >= n) t = 1 - t; return { id: p.id, name: p.name, slot: t * n + used[t]++ }; });
  }
  const create = (m, me, random) => S.create({ map: m.map, length: m.length, level: m.level, friendly: m.friendly === "on", random, humans: m.seats.map(s => ({ ...s, me: s.id === me })) });

  // ---------- the picture of a match, and reading one
  const gunRow = q => q ? [GUNS.indexOf(q.id), q.ammo, q.left] : [-1, 0, 0];
  function pack(g, tick, acks, spots) {
    const T = g.twist, j = g.jammer, l = (list, f) => list.map(x => f(x).map(v => typeof v === "number" ? r3(v) : v));
    return { n: tick, a: acks, ph: PHASES.indexOf(g.phase), t: r3(g.t), c: r3(g.clock), tm: r3(g.time), rd: g.round, sc: g.score, hi: g.history, sw: g.swapped ? 1 : 0, rs: g.reason,
      j: j ? [JAM.indexOf(j.state), r3(j.x), r3(j.y), r3(j.z), r3(j.t)] : null, tw: [T.water, T.cart, T.spin, T.turning ? 1 : 0, T.moved, T.moving, T.used ? 1 : 0, g.trainAt || 0].map(r3),
      p: l(g.people, p => [p.x, p.y, p.z, p.vx, p.vy, p.vz, p.yaw, p.pitch, p.low, p.hp, p.armour, p.money, p.k, p.d, p.a, p.dmg, p.slot, S.THROW.indexOf(p.pick), ...gunRow(p.guns[1]), ...gunRow(p.guns[2]), ...S.THROW.map(t => p.gear[t] || 0), (p.carry ? 1 : 0) | (p.floor ? 2 : 0) | (p.zoom ? 4 : 0) | (p.bot ? 8 : 0), p.load, p.job, p.jobNeed || 0, JOBS.indexOf(p.jobKind), p.blind, p.cool, p.punch]),
      h: l(g.hostages, h => [h.x, h.y, h.z, h.yaw, HELD.indexOf(h.state), h.low, h.vx || 0, h.vz || 0, h.aboard ? 1 : 0]), th: l(g.thrown, t => [S.THROW.indexOf(t.id), t.x, t.y, t.z, t.vx, t.vy, t.vz]), sm: l(g.smokes, s => [s.x, s.y, s.z, s.age]), fi: l(g.fires, f => [f.x, f.y, f.z, f.age]), sp: spots };
  }
  /** An event off the network with only known, checked fields, or null. */
  const TYPES = new Set(["round", "go", "buy", "hurt", "kill", "shot", "mark", "glass", "load", "click", "throw", "bounce", "pop", "step", "job", "planted", "freed", "safe", "dropped", "picked", "flood", "cart", "bell", "trainstop", "switch", "swap", "end", "over"]), WHO = new Set(["hurt", "kill", "shot", "load", "click", "throw", "step", "buy", "job", "freed", "picked"]);
  function event(e, people) {
    if (!isObj(e) || !TYPES.has(e.type)) return null; const o = { type: e.type }, who = v => Number.isInteger(v) && v >= 0 && v < people;
    if (WHO.has(e.type)) { if (!who(e.who)) return null; o.who = e.who; } if (e.by !== undefined) o.by = who(e.by) ? e.by : -1;
    for (const k of ["x", "y", "z"]) if (e[k] !== undefined) o[k] = pos(e[k]); for (const k of ["side", "team", "site"]) if (e[k] !== undefined) o[k] = int(e[k], 0, 1); for (const k of ["head", "soft", "on"]) if (e[k] !== undefined) o[k] = !!e[k]; for (const k of ["how", "reason", "kind"]) if (e[k] !== undefined) o[k] = str(e[k], 60);
    if (e.type === "hurt") o.dmg = num(e.dmg, 0, 100); if (e.type === "glass") o.i = int(e.i, 0, 999); if (e.type === "round") o.n = int(e.n, 1, 99); if (e.type === "mark") o.n = [0, 1, 2].map(i => num(arr(e.n, 3)[i], -1, 1));
    if (e.type === "shot" || e.type === "load") { if (!GUNS.includes(e.gun)) return null; o.gun = e.gun; } if (e.type === "shot") o.ends = arr(e.ends, 12).map(b => [0, 1, 2].map(i => pos(arr(b, 3)[i]))); if (e.type === "pop") { if (!S.THROW.includes(e.id)) return null; o.id = e.id; } return o;
  }

  // ---------- the host's end
  /** wants: the accounts to wait for. spots(team) → [[person, x, z]] that team's radar shows. */
  function host(g, wants, spots) {
    const guests = new Map(), H = { tick: 0, guests }; let out = [], round = false; const past = new Map();
    for (const p of g.people) if (p.key && wants.includes(p.key)) guests.set(p.key, { p, loaded: false, seq: 0, seen: 0, clicks: 0, shots: 0, at: 0, inp: { yaw: p.yaw, pitch: 0 }, slot: 0, pick: null });
    g.past = (p, q) => { const G = p.key && guests.get(p.key), h = G && past.get(q.id); if (!h) return q; const back = Math.max(0, Math.min(REWIND, H.tick - G.seen)), i = Math.floor(back), a = h[(H.tick - i + 64) % 32], b = h[(H.tick - i - 1 + 64) % 32]; if (!a || !b || Math.abs(a.x - b.x) + Math.abs(a.z - b.z) > 1) return a || q; const k = back - i, m = f => a[f] + (b[f] - a[f]) * k; return { x: m("x"), y: m("y"), z: m("z"), low: m("low"), yaw: a.yaw }; };
    H.ready = () => [...guests.values()].every(G => G.loaded);
    H.message = m => { const G = guests.get(m.from); if (!G) return false;
      if (m.t === "loaded") { G.loaded = true; round = true; } else if (m.t === "act") { if (m.slot) G.slot = m.slot; if (m.pick) G.pick = m.pick; if (m.buy) S.buy(g, G.p, m.buy); }
      else if (m.t === "in" && m.n > G.seq) { const b = m.b; G.shots = Math.min(3, G.shots + Math.max(0, m.c - G.clicks)); G.clicks = m.c; G.seq = m.n; G.seen = Math.min(H.tick, m.v); G.at = H.tick; G.inp = { yaw: m.y, pitch: m.p, f: m.f, s: m.s, jump: !!(b & 1), crouch: !!(b & 2), walk: !!(b & 4), fire: !!(b & 8), use: !!(b & 16), reload: !!(b & 32), zoom: !!(b & 64) }; } return true; };
    /** The guests' inputs for this step, into all. */
    H.inputs = all => { for (const G of guests.values()) { const p = G.p; if (!(p.hp > 0)) { G.shots = 0; continue; } const quiet = H.tick - G.at > 45, i = all[p.id] = quiet ? { yaw: p.yaw, pitch: p.pitch } : { ...G.inp, slot: G.slot, pick: G.pick }; if (G.shots > 0 && !quiet) { G.shots--; i.fire = true; p.held = false; } G.slot = 0; G.pick = null; } };
    /** After each step, before the page drains g.events. → messages to send now. */
    H.after = () => {
      H.tick++; for (const p of g.people) { let h = past.get(p.id); if (!h) past.set(p.id, h = []); h[H.tick % 32] = { x: p.x, y: p.y, z: p.z, low: p.low, yaw: p.yaw }; }
      for (const e of g.events) { if (e.type === "round") round = true; out.push(e); } const now = round || g.events.some(e => e.type === "over"); if (!now && H.tick % EVERY) return [];
      const acks = {}; for (const [k, G] of guests) acks[k] = G.seq; const s = pack(g, H.tick, acks, [0, 1].map(t => spots ? spots(t).map(a => a.map(r3)) : [])), msgs = []; if (out.length || round) msgs.push({ t: "ev", l: out.map(e => ({ ...e, ...(e.ends ? { ends: e.ends.map(b => b.map(r3)) } : {}) })), s: now ? s : undefined }); if (!now) msgs.push({ t: "snap", s }); out = []; round = false; return msgs;
    };
    /** Someone left: a bot takes their place. */
    H.leave = key => { const G = guests.get(key); if (!G) return null; guests.delete(key); G.p.bot = true; G.p.key = ""; return G.p; };
    return H;
  }

  // ---------- a guest's end
  /** key: my account. send(message) goes to the host. */
  function guest(g, key, send) {
    const me = g.people.find(p => p.you), C = { me, tick: 0, spots: [[], []], started: false }, track = new Map(); let seq = 0, view = 0, last = 0, clicks = 0, bits = 0, wasFire = false, touched = -99; const hist = new Map(); let news = [];
    g.mirror = true; g.events.length = 0;
    const gunOf = (a, i) => { const id = GUNS[int(a[i], -1, GUNS.length - 1)]; return id ? { id, ammo: int(a[i + 1], 0, 200), left: int(a[i + 2], 0, 900) } : undefined; };
    function apply(m, full) {
      const n = num(m.n, 0, 1e9); if (n < last || (n === last && !full)) return; last = n; const jump = !C.started || full; if (!C.started || Math.abs(n - BEHIND - view) > 40) view = n - BEHIND; C.started = true;
      g.phase = PHASES[int(m.ph, 0, 4)]; g.t = num(m.t, -1, 99); g.clock = num(m.c, -1, 999); g.time = num(m.tm, 0, 9999); g.round = int(m.rd, 1, 99); g.score = [0, 1].map(i => int(arr(m.sc, 2)[i], 0, 99)); g.history = arr(m.hi, 40).map(v => int(v, 0, 1)); g.swapped = !!m.sw; g.reason = str(m.rs, 60);
      if (g.jammer && Array.isArray(m.j)) Object.assign(g.jammer, { state: JAM[int(m.j[0], 0, 2)], x: pos(m.j[1]), y: pos(m.j[2]), z: pos(m.j[3]), t: num(m.j[4], 0, 99) });
      const w = arr(m.tw, 8), T = g.twist, at = num(w[7], 0, 200), by = at - (g.trainAt || 0); Object.assign(T, { water: num(w[0], -3, 3), cart: num(w[1], -99, 99), turning: !!w[3], moved: num(w[4], 0, 1), moving: num(w[5], 0, 9), used: !!w[6] }); if (jump || Math.abs(num(w[2], 0, 1e6) - T.spin) > .15) T.spin = num(w[2], 0, 1e6); if (g.w.cars.length && by) { for (const s of g.w.movers) { s.x0 += by; s.x1 += by; } g.trainAt = at; }
      const rows = arr(m.p, 10); g.people.forEach((p, i) => { const a = arr(rows[i], 36); if (a.length < 35) return; const o = { n, x: pos(a[0]), y: pos(a[1]), z: pos(a[2]), yaw: num(a[6], -1e5, 1e5), pitch: num(a[7], -1.6, 1.6), low: num(a[8], 0, 1) }, was = p.hp, fl = int(a[27], 0, 15);
        p.hp = num(a[9], 0, 100); p.armour = num(a[10], 0, 100); p.money = int(a[11], 0, 99999);[p.k, p.d, p.a, p.dmg] = [12, 13, 14, 15].map(k => num(a[k], -99, 99999)); p.side = S.sideOf(g, p); p.carry = !!(fl & 1); if (fl & 8 && !p.bot) p.bot = true; p.job = num(a[29], 0, 20); p.jobNeed = num(a[30], 0, 20); p.jobKind = JOBS[int(a[31], 0, 3)]; if (p !== me || num(a[32], 0, 9) > p.blind + .3) p.blind = num(a[32], 0, 9);
        const g1 = gunOf(a, 18), g2 = gunOf(a, 21) || p.guns[2], mine = p === me, bought = mine && ((g1 && g1.id) !== (p.guns[1] && p.guns[1].id) || g2.id !== p.guns[2].id), calm = !mine || jump || bought || seq - touched > 36;
        if (calm) { p.guns = g1 ? { 1: g1, 2: g2 } : { 2: g2 }; p.slot = int(a[16], 1, 2); if (!p.guns[p.slot]) p.slot = 2; p.pick = S.THROW[int(a[17], -1, 2)] || null; p.load = num(a[28], 0, 9); S.THROW.forEach((t, k) => p.gear[t] = int(a[24 + k], 0, 9)); if (!mine) { p.cool = num(a[33], -1e6, 9); p.zoom = !!(fl & 4); p.punch = num(a[34], -1, 1); } } else S.THROW.forEach((t, k) => { if (int(a[24 + k], 0, 9) > (p.gear[t] || 0)) p.gear[t] = int(a[24 + k], 0, 9); });
        if (!mine) { let q = track.get(i); if (!q || jump || (was <= 0 && p.hp > 0)) track.set(i, q = []); q.push(o); if (q.length > 12) q.shift(); p.vx = num(a[3], -30, 30); p.vy = num(a[4], -60, 60); p.vz = num(a[5], -30, 30); p.floor = !!(fl & 2); if (q.length === 1) { place(p, o); p.px = p.x; p.py = p.y; p.pz = p.z; } return; }
        const h = hist.get(int(isObj(m.a) ? m.a[key] : 0, 0, 1e9)); if (jump || !h || !(was > 0)) { place(p, o); p.px = p.x; p.py = p.y; p.pz = p.z; p.vx = p.vy = p.vz = 0; hist.clear(); if (jump) { p.yaw = o.yaw; Object.assign(p, { load: 0, swap: 0, cool: 0, punch: 0, punchX: 0, heat: 0 }); } return; }
        const ex = o.x - h.x, ey = o.y - h.y, ez = o.z - h.z, d = Math.hypot(ex, ey, ez), k = d > 1.5 ? 1 : d > .02 ? .2 : 0; if (!k) return; const x = p.x + ex * k, y = p.y + (Math.abs(ey) > .6 || k === 1 ? ey * k : 0), z = p.z + ez * k; if (k === 1 || !S.hit(g.w, x, y + .01, z, S.tall(p))) { p.x = x; p.y = y; p.z = z; for (const v of hist.values()) { v.x += ex * k; v.y += k === 1 ? ey : 0; v.z += ez * k; } } });
      const hs = arr(m.h, 2); g.hostages.forEach((h, i) => { const a = arr(hs[i], 9); if (a.length < 9) return; h.to = [pos(a[0]), pos(a[1]), pos(a[2])]; h.yaw = num(a[3], -1e5, 1e5); h.state = HELD[int(a[4], 0, 2)]; h.low = num(a[5], 0, 1); h.vx = num(a[6], -9, 9); h.vz = num(a[7], -9, 9); h.aboard = !!a[8]; if (jump)[h.x, h.y, h.z] = h.to; });
      g.thrown = arr(m.th, 40).map(a => ({ id: S.THROW[int(arr(a, 7)[0], 0, 2)], x: pos(a[1]), y: pos(a[2]), z: pos(a[3]), vx: num(a[4], -60, 60), vy: num(a[5], -60, 60), vz: num(a[6], -60, 60) }));
      const keep = (had, rows) => arr(rows, 40).map(r => { const a = arr(r, 4), x = pos(a[0]), z = pos(a[2]), o = had.find(q => q.x === x && q.z === z) || { x, y: pos(a[1]), z }; o.age = num(a[3], 0, 99); return o; }); g.smokes = keep(g.smokes, m.sm); g.fires = keep(g.fires, m.fi);
      C.spots = [0, 1].map(t => arr(arr(m.sp, 2)[t], 10).map(a => ({ id: int(arr(a, 3)[0], 0, g.people.length - 1), x: pos(a[1]), z: pos(a[2]) })));
    }
    const place = (p, o) => { p.x = o.x; p.y = o.y; p.z = o.z; p.low = o.low; p.pitch = o.pitch; p.yaw = o.yaw; };
    C.message = m => {
      if (m.t === "snap") { if (m.s) apply(m.s, false); return; } if (m.t !== "ev") return;
      const l = m.l.map(e => event(e, g.people.length)).filter(Boolean); for (const e of l) if (e.type === "round") for (const s of g.w.solids) s.broken = false; else if (e.type === "glass" && g.w.glass[e.i]) g.w.glass[e.i].broken = true; if (m.s) apply(m.s, true);
      for (const e of l) if (!(e.who === me.id && ["shot", "load", "click", "step", "throw"].includes(e.type)) && !(e.type === "mark" && e.by === me.id)) news.push(e); // your own are shown the moment you make them
    };
    /** One step here: inp is your input. Fills g.events for the page. */
    C.step = inp => {
      g.events.length = 0; if (!C.started) return; seq++; view += 1 + Math.max(-.5, Math.min(.5, (last + 1.5 - BEHIND - view) * .04));
      for (const [i, q] of track) { const p = g.people[i]; let a = q[0], b = q[q.length - 1]; for (let k = 0; k + 1 < q.length; k++) if (q[k + 1].n >= view) { a = q[k]; b = q[k + 1]; break; } else a = b; if (Math.hypot(b.x - a.x, b.z - a.z) > 2.5) a = b; const t = b.n > a.n ? Math.max(0, Math.min(1, (view - a.n) / (b.n - a.n))) : 1, m = f => a[f] + (b[f] - a[f]) * t; if (p.hp > 0) place(p, { x: m("x"), y: m("y"), z: m("z"), low: m("low"), pitch: m("pitch"), yaw: a.yaw + wrap(b.yaw - a.yaw) * t }); }
      for (const h of g.hostages) if (h.to) { h.x += (h.to[0] - h.x) * .25; h.y += (h.to[1] - h.y) * .25; h.z += (h.to[2] - h.z) * .25; } for (const t of g.thrown) { t.x += t.vx * DT; t.y += t.vy * DT; t.z += t.vz * DT; } for (const s of g.smokes) s.age += DT; for (const f of g.fires) f.age += DT;
      if (g.phase !== "over") S.moveTwist(g, DT); g.events.length = 0;
      if (inp && me.hp > 0 && g.phase !== "over") {
        if (inp.slot || inp.pick) { send({ t: "act", slot: inp.slot || 0, pick: inp.pick || null }); touched = seq; } if (inp.fire && !wasFire) clicks++; wasFire = !!inp.fire; S.body(g, me, inp, DT); if (g.events.some(e => e.type === "shot" || e.type === "load" || e.type === "throw")) touched = seq;
        hist.set(seq, { x: me.x, y: me.y, z: me.z }); hist.delete(seq - 120); bits |= (inp.jump ? 1 : 0) | (inp.reload ? 32 : 0); if (seq % 2 === 0) { send({ t: "in", n: seq, y: r3(inp.yaw), p: r3(inp.pitch), f: inp.f || 0, s: inp.s || 0, c: clicks, v: r3(Math.max(0, view)), b: bits | (inp.crouch ? 2 : 0) | (inp.walk ? 4 : 0) | (inp.fire ? 8 : 0) | (inp.use ? 16 : 0) | (inp.zoom ? 64 : 0) }); bits = 0; }
      } else wasFire = false;
      if (news.length) { g.events.push(...news); news = []; }
    };
    C.buy = id => send({ t: "act", buy: id });
    return C;
  }
  return { ...scheme, seat, create, host, guest, event, pack };
});
