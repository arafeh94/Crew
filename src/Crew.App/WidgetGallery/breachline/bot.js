// Breachline's bots: where they can walk, what they see, and how they play each mode. A bot returns the same input a
// person's keys give, so it follows every rule of sim.js. Loaded by index.html (window.BreachBots) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(require("./maps.js"), require("./sim.js")); else root.BreachBots = make(root.BreachMaps, root.BreachSim); })(typeof self !== "undefined" ? self : this, function (Maps, Sim) {
  const SKILL = { easy: { react: .75, err: .075, turn: 4.5, fov: .35 }, medium: { react: .42, err: .042, turn: 7, fov: .15 }, hard: { react: .24, err: .022, turn: 11, fov: -.05 } };
  const { GW, GH } = Maps, UP = 1.15, DOWN = 3.4;

  // ---------- the walking graph: one or more standing heights per square
  function graph(g) {
    const w = g.w, S = w.S, cells = new Array(GW * GH), nodes = [];
    for (let j = 0; j < GH; j++) for (let i = 0; i < GW; i++) {
      const x = (i + .5) * S, z = (j + .5) * S, tops = []; if (w.walk[j * GW + i]) tops.push(w.height(x, z));
      for (const s of w.solids) if (s.y1 < 3.2 && s.kind !== "cart" && s.kind !== "horse" && s.kind !== "carroof" && !s.off && x > s.x0 && x < s.x1 && z > s.z0 && z < s.z1) tops.push(s.y1);
      for (const y of tops) { const st = Sim.support(w, x, y, z, .35).y, yy = Math.max(y, st); if (cells[j * GW + i] && cells[j * GW + i].some(n => Math.abs(n.y - yy) < .3)) continue; const high = !Sim.hit(w, x, yy + .01, z, Sim.TALL); if (!high && Sim.hit(w, x, yy + .01, z, Sim.LOW)) continue; const n = { i: nodes.length, cx: i, cy: j, x, y: yy, z, low: !high, cost: 0, g: 0, f: 0, seen: 0, from: null, out: [] }; nodes.push(n); (cells[j * GW + i] = cells[j * GW + i] || []).push(n); }
    }
    const at = (i, j) => i >= 0 && j >= 0 && i < GW && j < GH ? cells[j * GW + i] : null;
    const link = (a, b) => { const d = b.y - a.y; return d <= UP && d >= -DOWN; };
    for (const n of nodes) { let walls = 0;
      for (const [i, j] of [[1, 0], [-1, 0], [0, 1], [0, -1]]) { const l = at(n.cx + i, n.cy + j); if (!l) { walls++; continue; } let any = false; for (const m of l) if (link(n, m)) { n.out.push([m, S + (m.y - n.y > .75 ? 5 : 0) + (n.y - m.y > 1.3 ? 4 : 0) + (m.low ? S * 1.2 : 0)]); if (Math.abs(m.y - n.y) < .75) any = true; } if (!any) walls++; }
      for (const [i, j] of [[1, 1], [1, -1], [-1, 1], [-1, -1]]) { const l = at(n.cx + i, n.cy + j), p = at(n.cx + i, n.cy), q = at(n.cx, n.cy + j), flat = c => c && c.some(m => Math.abs(m.y - n.y) < .3); if (l && flat(p) && flat(q)) for (const m of l) if (Math.abs(m.y - n.y) < .3) n.out.push([m, S * 1.42 + (m.low ? S * 1.2 : 0)]); }
      n.cost = walls * S * .55; n.wet = !!(w.map.flood && Maps.inside(w.map.flood, n.cx + .5, n.cy + .5)); }
    return { S, cells, nodes, at, mark: 0 };
  }
  function near(G, x, y, z) { const ci = Math.floor(x / G.S), cj = Math.floor(z / G.S); let best = null, d = 1e9; for (let r = 0; r < 5; r++) { for (let j = -r; j <= r; j++) for (let i = -r; i <= r; i++) { if (Math.max(Math.abs(i), Math.abs(j)) !== r) continue; for (const n of G.at(ci + i, cj + j) || []) { const q = Math.hypot(n.x - x, n.z - z) + Math.abs(n.y - y) * 2.5; if (q < d) { d = q; best = n; } } } if (best && d < (r + 1) * G.S) break; } return best; }
  /** A path of nodes between two places, or null. */
  function route(g, G, a, b) {
    if (!a || !b) return null; const mark = ++G.mark, heap = [], flood = g.twist.water > -1.6;
    const push = n => { let i = heap.push(n) - 1; while (i > 0) { const p = (i - 1) >> 1; if (heap[p].f <= n.f) break; heap[i] = heap[p]; i = p; } heap[i] = n; };
    const pop = () => { const t = heap[0], n = heap.pop(); if (heap.length) { let i = 0; for (;;) { let c = i * 2 + 1; if (c >= heap.length) break; if (c + 1 < heap.length && heap[c + 1].f < heap[c].f) c++; if (heap[c].f >= n.f) break; heap[i] = heap[c]; i = c; } heap[i] = n; } return t; };
    a.g = 0; a.f = 0; a.seen = mark; a.from = null; a.shut = 0; push(a);
    while (heap.length) { const n = pop(); if (n === b) { const p = []; for (let q = b; q; q = q.from) p.push(q); return p.reverse(); } if (n.shut === mark) continue; n.shut = mark; for (const [m, c] of n.out) { const v = n.g + c + m.cost + (m.wet && flood ? 60 : 0) + (m.busy || 0); if (m.seen === mark && m.g <= v) continue; m.seen = mark; m.shut = 0; m.g = v; m.f = v + Math.hypot(m.x - b.x, m.z - b.z); m.from = n; push(m); } } return null;
  }
  function straight(G, a, b) { const d = Math.hypot(b.x - a.x, b.z - a.z), n = Math.ceil(d / (G.S * .4)); let y = a.y; for (let i = 1; i < n; i++) { const x = a.x + (b.x - a.x) * i / n, z = a.z + (b.z - a.z) * i / n; for (const o of [-.28, .28]) { const l = G.at(Math.floor((x + o) / G.S), Math.floor((z + o) / G.S)), m = l && l.find(q => Math.abs(q.y - y) < .3 && !q.low); if (!m) return false; } } return Math.abs(b.y - a.y) < .3 && !b.low; }

  // ---------- the team's plan
  const pickOf = (g, l) => l[Math.floor(g.rnd() * l.length)];
  function create(g) { const B = { G: graph(g), minds: new Map(), round: 0, info: [[], []], plan: null, shifted: 0 }; return B; }
  const spotIn = (g, G, r) => { for (let k = 0; k < 40; k++) { const n = pickOf(g, (G.at(Math.floor(r[0] + g.rnd() * r[2]), Math.floor(r[1] + g.rnd() * r[3])) || [])); if (n && !n.low && n.out.length > 2 && n.y < 1) return n; } return null; };
  const viaNode = (G, S, v) => near(G, (v[0] + .5) * S, 0, (v[1] + .5) * S);
  function plan(g, B) {
    B.round = g.round; B.info = [[], []]; const m = g.map, S = g.w.S; if (B.shifted !== g.trainAt) { B.G = graph(g); B.shifted = g.trainAt; } const G = B.G; B.site = Math.floor(g.rnd() * Math.max(1, m.sites.length)); B.minds.clear(); let d = 0, a = 0;
    const vias = [...m.via].sort(() => g.rnd() - .5); B.late = 1 + g.rnd() * 6;
    for (const p of g.people) { const at = Sim.attacks(g, p), mind = { goal: null, path: null, k: 0, next: 0, look: g.rnd() * .15, err: [0, 0], errAt: 0, target: null, seenAt: 0, spot: 0, wait: 0, stuck: 0, side: 1, sideAt: 0, via: null, role: "", watch: null, lx: 0, lz: 0, off: 0, nade: g.rnd() * 8 + 3 }; B.minds.set(p.id, mind); if (!p.bot) { if (at) a++; else d++; continue; }
      if (m.mode === "stand") { mind.role = "hunt"; mind.via = viaNode(G, S, vias[(at ? a++ : d++) % vias.length]); }
      else if (at) { mind.role = "attack"; mind.via = g.rnd() < .85 ? viaNode(G, S, vias[Math.floor(a++ / 2) % vias.length]) : null; mind.wait = g.rnd() * 2; }
      else { mind.role = "hold"; const i = d++; mind.zone = m.sites.length ? m.sites[i % m.sites.length] : i < 2 ? [m.train.x + m.train.hold * m.train.step + g.trainAt / S, m.train.y + 1, m.train.w, 9] : pickOf(g, [[24, 25, 50, 8], [24, 47, 50, 8], [60, 47, 20, 8]]); }
      shop(g, p); }
  }
  function shop(g, p) { const m = p.money, own = p.guns[1]; if (!own) { if (m >= 4600 + 700 && g.rnd() < .22) Sim.buy(g, p, "heron"); else if (m >= 2800) Sim.buy(g, p, "kestrel"); else if (m >= 1950) Sim.buy(g, p, g.rnd() < .7 ? "swift" : "bittern"); else if (g.losses[p.team] < 2 && m >= 1900) Sim.buy(g, p, "swift"); } Sim.buy(g, p, "vest"); if (p.money > 900) { if (g.rnd() < .5) Sim.buy(g, p, "flare"); if (g.rnd() < .5) Sim.buy(g, p, "smoke"); if (g.rnd() < .3) Sim.buy(g, p, "ember"); } }

  // ---------- one bot's step
  function think(g, B, p, dt) {
    const M = B.minds.get(p.id), K = SKILL[p.level || g.level] || SKILL.medium, G = B.G, inp = { yaw: p.yaw, pitch: p.pitch, f: 0, s: 0 }; if (!M) return inp; const e = Sim.eye(p), S = g.w.S, now = g.round * 1000 + g.time + (g.phase === "buy" ? 0 : 100);
    M.look -= dt; if (M.look <= 0) { M.look = .1 + g.rnd() * .05; see(g, B, p, M, K, now); }
    const t = M.target && M.target.hp > 0 ? M.target : null, foe = t && now - M.seenAt < .35;
    if (now > M.errAt) { const far = t ? Math.min(1.6, 5 / Math.max(3, Math.hypot(t.x - p.x, t.z - p.z)) + .6) : 1; M.err = [(g.rnd() - .5) * 2 * K.err * far, (g.rnd() - .5) * 1.4 * K.err * far]; M.errAt = now + .25 + g.rnd() * .3; }
    // looking
    let yaw = p.yaw, pitch = 0, rate = K.turn;
    if (t && now - M.seenAt < 1.6) { const x = M.tx, y = M.ty, z = M.tz, d = Math.hypot(x - p.x, z - p.z); yaw = Math.atan2(-(x - p.x), -(z - p.z)) + M.err[0] - p.punchX * .7; pitch = Math.atan2(y - e, d) + M.err[1] - p.punch * .7; }
    else { rate = K.turn * .55; if (M.watch && now < M.watchTill) yaw = Math.atan2(-(M.watch.x - p.x), -(M.watch.z - p.z)); else if (M.face && !M.path) yaw = Math.atan2(-(M.face.x - p.x), -(M.face.z - p.z)) + Math.sin(now * .7 + p.id) * .25; else if (Math.hypot(p.vx, p.vz) > .8) yaw = Math.atan2(-p.vx, -p.vz); }
    let dy = Math.atan2(Math.sin(yaw - p.yaw), Math.cos(yaw - p.yaw)); const st = 1 - Math.exp(-rate * dt); inp.yaw = p.yaw + dy * st; inp.pitch = p.pitch + (pitch - p.pitch) * st;
    if (p.blind > .5) { inp.yaw = p.yaw + Math.sin(now * 5) * .03; inp.crouch = true; return inp; }
    const s = Sim.gun(p), W = Sim.GUNS[s.id]; if (g.phase === "buy" || g.phase === "end") return inp;
    if (p.guns[1] && p.slot === 2 && (p.guns[1].ammo > 0 || p.guns[1].left > 0)) inp.slot = 1; else if (p.slot === 1 && s.ammo <= 0 && (s.left <= 0 || (foe && p.load <= 0)) && p.guns[2].ammo > 0) inp.slot = 2;
    if (s.ammo < W.mag * .35 && !foe && now - M.seenAt > 1.5) inp.reload = true;
    // fighting
    const d = t ? Math.hypot(t.x - p.x, t.z - p.z) : 99, onJob = p.jobKind && p.job > p.jobNeed * .55;
    if (foe && now - M.spot > K.react) {
      inp.zoom = !!W.zoom && d > 5; const good = Math.abs(dy) < Math.max(.035, .32 / d) + (W.pellets ? .05 : 0), range = W.pellets ? d < 13 : true;
      if (good && range && (!W.zoom || p.zoom || d < 6)) { M.burst = (M.burst || 0) + dt; inp.fire = d < 14 || M.burst % .75 < .38; }
      if (!onJob) { if (now > M.sideAt) { M.side = g.rnd() < .5 ? -1 : 1; M.sideAt = now + .4 + g.rnd() * .6; } inp.s = W.zoom ? 0 : M.side * (d > 24 ? .25 : .8); inp.f = W.pellets && d > 7 ? 1 : 0; inp.crouch = d > 18 && !W.zoom && M.side > 0; inp.walk = d > 14; if (drop(g, p, inp, S)) inp.s = 0; return inp; }
    } else if (M.burst) M.burst = 0;
    // using gear on the way in
    M.nade -= dt; if (M.nade < 0 && !foe && !p.pick && M.goal && g.phase === "live") { const id = Sim.THROW.find(q => p.gear[q] > 0), q = Math.hypot(M.goal.x - p.x, M.goal.z - p.z); M.nade = 6 + g.rnd() * 9; if (id && q < 20 && q > 7 && !g.people.some(o => o !== p && o.hp > 0 && o.team === p.team && Math.hypot(o.x - p.x, o.z - p.z) > 4 && Math.hypot(o.x - M.goal.x, o.z - M.goal.z) < 7)) { inp.pick = id; M.toss = { x: M.goal.x, z: M.goal.z, till: now + 1 }; } }
    if (M.toss && now < M.toss.till && p.pick) { inp.yaw = p.yaw + Math.atan2(Math.sin(Math.atan2(-(M.toss.x - p.x), -(M.toss.z - p.z)) - p.yaw), Math.cos(Math.atan2(-(M.toss.x - p.x), -(M.toss.z - p.z)) - p.yaw)) * .3; inp.pitch = p.pitch + (.18 - p.pitch) * .3; inp.fire = now > M.toss.till - .4; return inp; } if (p.pick && !M.toss) inp.slot = p.slot; if (M.toss && now >= M.toss.till) { M.toss = null; p.pick = null; }
    decide(g, B, p, M, now, inp); walk(g, B, p, M, inp, dt, now); return inp;
  }
  // don't strafe off a ledge
  const drop = (g, p, inp, S) => { const x = p.x + Math.cos(p.yaw) * inp.s * .9, z = p.z - Math.sin(p.yaw) * inp.s * .9; return Sim.support(g.w, x, p.y, z, .3).y < p.y - .7; };
  function see(g, B, p, M, K, now) {
    const eyeAt = [p.x, Sim.eye(p), p.z], [fx, , fz] = Sim.aim(p.yaw, 0); let best = null, score = 1e9; if (p.blind > .3) return;
    for (const q of g.people) { if (q.hp <= 0 || q.team === p.team) continue; const dx = q.x - p.x, dz = q.z - p.z, d = Math.hypot(dx, dz) || 1, dot = (dx * fx + dz * fz) / d; if (dot < K.fov && d > 2.5 && q !== M.target) continue; if (d > 75) continue;
      const head = [q.x, Sim.eye(q), q.z], chest = [q.x, q.y + (Sim.eye(q) - q.y) * .68, q.z], a = Sim.sees(g, eyeAt, chest), b = a || Sim.sees(g, eyeAt, head); if (!b) continue; const v = d - (q === M.target ? 8 : 0); if (v < score) { score = v; best = { q, at: a ? chest : head }; } }
    if (best) { if (M.target !== best.q || now - M.seenAt > 1.2) M.spot = now + g.rnd() * .12 + Math.min(.25, score * .006); M.target = best.q; M.seenAt = now; [M.tx, M.ty, M.tz] = best.at; if (g.level === "hard" && g.rnd() < .25) M.ty = Sim.eye(best.q); B.info[p.team].push({ x: best.q.x, y: best.q.y, z: best.q.z, at: now, id: best.q.id }); if (B.info[p.team].length > 30) B.info[p.team].shift(); return; }
    if (now - M.seenAt > 1.6) { if (p.hitAt > g.time - .4 && !M.path) M.next = 0; for (let i = g.noises.length - 1; i >= 0; i--) { const n = g.noises[i]; if (g.time - n.at > .5) break; if (n.team === p.team || Math.hypot(n.x - p.x, n.z - p.z) > n.loud) continue; M.watch = n; M.watchTill = now + 1.4 + g.rnd(); break; } }
  }
  const go = (g, B, p, M, node, why, face) => { if (!node) return; if (M.goal === node && M.why === why) return; M.goal = node; M.why = why; M.face = face || null; M.path = route(g, B.G, near(B.G, p.x, p.y, p.z), node); M.k = 0; if (!M.path) M.next = 0; };
  function faceFrom(g, B, node) { const r = g.map[Sim.attackSide(g) === Sim.sideOf(g, { team: 0 }) ? "atk" : "atk"], S = g.w.S, a = near(B.G, (r[0] + r[2] / 2) * S, 0, (r[1] + r[3] / 2) * S), p = route(g, B.G, a, node); if (!p) return null; let l = 0; for (let i = p.length - 1; i > 0; i--) { l += Math.hypot(p[i].x - p[i - 1].x, p[i].z - p[i - 1].z); if (l > 9) return p[i - 1]; } return p[0]; }
  function decide(g, B, p, M, now, inp) {
    const G = B.G, S = g.w.S, m = g.map, j = g.jammer, at = Sim.attacks(g, p), here = q => q && Math.hypot(q.x - p.x, q.z - p.z);
    if (g.phase === "planted") {
      const jn = B.jn && B.jnRound === g.round ? B.jn : (B.jnRound = g.round, B.jn = near(G, j.x, j.y, j.z));
      if (!at) { const mates = g.people.filter(q => q.bot && q.hp > 0 && q.team === p.team), first = mates.reduce((a, q) => Math.hypot(q.x - j.x, q.z - j.z) < Math.hypot(a.x - j.x, a.z - j.z) ? q : a, p); if (first === p) { if (Math.hypot(p.x - j.x, p.z - j.z) < 1.2) { M.path = null; M.goal = null; inp.use = true; inp.crouch = true; return; } go(g, B, p, M, jn, "defuse"); } else if (now > M.next) { M.next = now + 6; go(g, B, p, M, spotIn(g, G, m.sites[j.site]), "cover", j); } }
      else if (now > M.next || M.why !== "guard") { M.next = now + 7 + g.rnd() * 5; const n = spotIn(g, G, m.sites[j.site]); go(g, B, p, M, n, "guard", null); if (n) { const a = near(G, (m.dfn[0] + m.dfn[2] / 2) * S, 0, (m.dfn[1] + m.dfn[3] / 2) * S), r = route(g, G, a, n); M.face = r && r[Math.max(0, r.length - Math.ceil(9 / S))]; } } return;
    }
    if (M.role === "hunt") { if (M.via) { go(g, B, p, M, M.via, "via"); if (here(M.via) < 2 || !M.path) M.via = null; return; } if (now > M.next) { M.next = now + 3 + g.rnd() * 3; const l = B.info[p.team].filter(i => now - i.at < 7).pop(); go(g, B, p, M, l ? near(G, l.x, l.y, l.z) : viaNode(G, S, pickOf(g, m.via)), "hunt" + now); } return; }
    if (at) {
      if (now - g.round * 1000 - 100 < M.wait) return; if (j && j.state === "dropped") { const mates = g.people.filter(q => q.bot && q.hp > 0 && q.team === p.team), first = mates.reduce((a, q) => Math.hypot(q.x - j.x, q.z - j.z) < Math.hypot(a.x - j.x, a.z - j.z) ? q : a, p); if (first === p) { go(g, B, p, M, near(G, j.x, j.y, j.z), "fetch"); if (M.path === null && here(j) < 2.5) steer(p, inp, j.x, j.z); return; } }
      if (g.hostages.length) {
        const mine = g.hostages.filter(h => h.lead === p.id), held = g.hostages.filter(h => h.state === "held"); const claim = held.find(h => here(h) < 2 && Math.abs(h.y - p.y) < 1.4); if (claim) { inp.use = true; M.path = null; M.goal = null; return; }
        if (mine.length && (!held.length || g.clock < 45)) { M.via = null; const n = near(G, (m.atk[0] + m.atk[2] / 2) * S, 0, (m.atk[1] + m.atk[3] / 2) * S); go(g, B, p, M, n, "home"); if (mine.some(h => here(h) > 7)) { M.pause = now + .4; } if (now < (M.pause || 0)) inp.hold = true; return; }
        if (M.via && g.clock > 40) { go(g, B, p, M, M.via, "via"); if (here(M.via) < 2.5 || !M.path) M.via = null; return; }
        if (held.length) { const h = held[p.id % held.length]; if (now > M.next || M.why !== "free") { M.next = now + 3; M.goal = null; go(g, B, p, M, near(G, h.x, h.y, h.z), "free"); } if (!M.path && here(h) < 4) steer(p, inp, h.x, h.z); return; }
        const led = g.hostages.find(h => h.state === "follow"); if (led && now > M.next) { M.next = now + 2; go(g, B, p, M, near(G, led.x, led.y, led.z), "escort" + now); } return;
      }
      if (M.via && g.clock > 45) { go(g, B, p, M, M.via, "via"); if (here(M.via) < 2.5 || !M.path) M.via = null; return; }
      const r = m.sites[B.site]; if (p.carry && Sim.inSite(g, p) >= 0 && (M.why === "plant" && !M.path || g.clock < 12)) { inp.use = true; M.path = null; return; }
      if (p.carry && now > M.next && !M.path) M.next = 0; if (M.why !== "plant" || now > M.next && !M.path) { M.next = now + 6 + g.rnd() * 4; M.goal = null; go(g, B, p, M, spotIn(g, G, r), "plant"); if (!p.carry && M.goal) { const l = B.info[p.team].filter(i => now - i.at < 5).pop(); M.face = l || null; } } return;
    }
    // holding
    const heard = B.info[p.team].filter(i => now - i.at < 6), l = heard[heard.length - 1]; const freed = g.hostages.find(h => h.state === "follow");
    if (freed && now > M.next) { M.next = now + 2.5; const q = p.id % 2 ? near(G, freed.x, freed.y, freed.z) : near(G, (m.atk[0] + m.atk[2] + 4) * S, 0, freed.z); go(g, B, p, M, q, "chase" + now); return; }
    if (g.map.train && !g.twist.used && l && Math.hypot(l.x - g.hostages[0].x, l.z - g.hostages[0].z) < 9 && g.people.some(q => q.bot && q.hp > 0 && q.team === p.team && Maps.inside(m.dfn, q.x / S, q.z / S))) Sim.shunt(g);
    if (heard.length > 1 && l && here(l) < 60 * S && M.why !== "help" && g.rnd() < .006) { go(g, B, p, M, near(G, l.x, l.y, l.z), "help"); M.next = now + 6; return; }
    if (now > M.next || !M.why) { M.next = now + 16 + g.rnd() * 14; const n = spotIn(g, G, M.zone); if (n) go(g, B, p, M, n, "hold" + now, faceFrom(g, B, n)); }
  }
  function steer(p, inp, x, z) { const a = Math.atan2(-(x - p.x), -(z - p.z)) - p.yaw; inp.f = Math.cos(a); inp.s = -Math.sin(a); }
  function walk(g, B, p, M, inp, dt, now) {
    if (inp.use || inp.hold || !M.path) { M.stuck = 0; return; } const P = M.path; while (M.k < P.length && Math.hypot(P[M.k].x - p.x, P[M.k].z - p.z) < Math.max(.35, B.G.S * .45) && Math.abs(P[M.k].y - p.y) < 1.2) M.k++;
    if (M.k >= P.length) { M.path = null; return; } let k = M.k; const me = { x: p.x, y: p.y, z: p.z }; while (k + 1 < P.length && k < M.k + 7 && straight(B.G, me, P[k + 1])) k++; M.k = k; const n = P[k]; steer(p, inp, n.x, n.z);
    if (n.low || (P[M.k + 1] && P[M.k + 1].low) || P[M.k].low || Sim.hit(g.w, p.x, p.y + .01, p.z, Sim.TALL)) inp.crouch = true; if (P[M.k].y - p.y > .5 && Math.hypot(P[M.k].x - p.x, P[M.k].z - p.z) < 1.5) inp.jump = p.floor;
    if (M.why && M.why.startsWith("hold") === false && B.info[p.team].some(i => now - i.at < 2 && Math.hypot(i.x - p.x, i.z - p.z) < 14)) inp.walk = p.id % 2 === 0;
    for (const q of g.people) if (q !== p && q.hp > 0 && q.team === p.team) { const dx = p.x - q.x, dz = p.z - q.z, d = Math.hypot(dx, dz); if (d < .8 && d > .01) { inp.s += (dx * Math.cos(p.yaw) - dz * Math.sin(p.yaw)) / d * .5; } }
    M.stuck += dt; if (M.stuck > .7) { const moved = Math.hypot(p.x - M.lx, p.z - M.lz); M.lx = p.x; M.lz = p.z; M.stuck = 0; if (moved < .25) { M.off++; inp.jump = true; M.dodge = now + .35; M.dodgeSide = g.rnd() < .5 ? -1 : 1; if (M.off > 2) { M.off = 0; if (P[M.k]) P[M.k].busy = 15; M.path = route(g, B.G, near(B.G, p.x, p.y, p.z), M.goal); M.k = 0; } } else M.off = 0; } if (now < (M.dodge || 0)) { inp.s = M.dodgeSide; inp.jump = true; }
  }
  function followers(g, B, dt) {
    for (const h of g.hostages) { const p = h.lead !== null && g.people[h.lead]; if (h.state !== "follow" || !p) continue; h.t = (h.t || 0) - dt; const d = Math.hypot(p.x - h.x, p.z - h.z);
      if (h.t <= 0) { h.t = .5; h.path = d > 2 ? route(g, B.G, near(B.G, h.x, h.y, h.z), near(B.G, p.x, p.y, p.z)) : null; h.k = 1; } h.vx = h.vz = 0; h.floor = h.floor !== false;
      if (h.path && h.k < h.path.length) { const n = h.path[h.k], q = Math.hypot(n.x - h.x, n.z - h.z); if (q < .4) h.k++; else { h.yaw = Math.atan2(-(n.x - h.x), -(n.z - h.z)); h.vx = (n.x - h.x) / q * 4.6; h.vz = (n.z - h.z) / q * 4.6; } h.low = n.low || Sim.hit(g.w, h.x, h.y + .01, h.z, Sim.TALL) ? 1 : 0; if (h.floor && n.y - h.y > .45 && q < 1.5) { h.vy = 5; h.floor = false; } } Sim.slide(g.w, h, dt); }
  }
  /** Every bot's input for this step. */
  function inputs(g, B, dt, all) { if (B.round !== g.round) plan(g, B); if (g.twist.moved && B.shifted !== g.trainAt) { B.G = graph(g); B.shifted = g.trainAt; for (const M of B.minds.values()) { M.path = null; M.goal = null; M.next = 0; if (M.via) M.via = near(B.G, M.via.x, M.via.y, M.via.z); } for (const h of g.hostages) h.path = null; } followers(g, B, dt); for (const p of g.people) if (p.bot && p.hp > 0) all[p.id] = think(g, B, p, dt); return all; }
  return { create, inputs, graph, near, route };
});
