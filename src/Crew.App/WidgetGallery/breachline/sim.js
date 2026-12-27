// Breachline's rules without the page: moving, shooting, money, rounds, the jammer, the rescue and each map's own twist.
// People and bots drive a body with the same input. Loaded by index.html (window.BreachSim) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(require("./maps.js")); else root.BreachSim = make(root.BreachMaps); })(typeof self !== "undefined" ? self : this, function (Maps) {
  const R = .3, TALL = 1.75, LOW = 1, STEP = .46, GRAV = 13.5, JUMP = 5, RUN = 4.9;
  const KEEPERS = 0, CUTTERS = 1, NAMES = ["Keepers", "Cutters"];
  const PLANT = 3.5, DEFUSE = 7, FUSE = 38, FREE = 2, BUY = 7, BUYTIME = 22, END = 5;
  const START = 900, MAX = 12000, WIN = 2900, LOSS = [1500, 1900, 2300, 2700], KILL = 250;
  // spread is in radians; kick is how far one shot lifts the view
  const GUNS = {
    wren: { name: "Wren", kind: "pistol", slot: 2, price: 0, note: "Quiet, accurate", dmg: 27, rate: 5.6, mag: 14, extra: 56, load: 1.6, spread: .006, move: .02, kick: .011, far: 26, quiet: true, speed: 1, semi: true },
    shrike: { name: "Shrike", kind: "heavy", slot: 2, price: 650, note: "Slow, hits hard", dmg: 54, rate: 2.7, mag: 8, extra: 32, load: 2, spread: .007, move: .04, kick: .034, far: 34, speed: .98, semi: true },
    swift: { name: "Swift", kind: "smg", slot: 1, price: 1250, note: "Fast on the move", dmg: 23, rate: 13.2, mag: 28, extra: 112, load: 2, spread: .014, move: .016, kick: .009, far: 18, speed: .99 },
    bittern: { name: "Bittern", kind: "shot", slot: 1, price: 1700, note: "Doorways", dmg: 15, pellets: 9, rate: 1.25, mag: 6, extra: 30, load: 2.8, spread: .055, move: .012, kick: .05, far: 9, speed: .95, semi: true },
    kestrel: { name: "Kestrel", kind: "rifle", slot: 1, price: 2800, note: "All-round, red dot", dmg: 33, rate: 10.4, mag: 30, extra: 90, load: 2.3, spread: .0045, zoomSpread: .0016, dot: 1, move: .05, kick: .0125, far: 55, speed: .92 },
    heron: { name: "Heron", kind: "long", slot: 1, price: 4600, note: "Scoped, one shot", dmg: 112, rate: .75, mag: 5, extra: 20, load: 3.2, spread: .05, zoomSpread: .0006, move: .09, kick: .06, far: 200, speed: .84, semi: true, zoom: 2 },
  };
  const GEAR = { vest: { name: "Vest", kind: "vest", price: 700, note: "Body armour" }, smoke: { name: "Smoke", kind: "smoke", price: 300, note: "Blocks sight", max: 1 }, flare: { name: "Flare", kind: "flash", price: 250, note: "Blinds briefly", max: 2 }, ember: { name: "Ember", kind: "burn", price: 450, note: "Burning ground", max: 1 } };
  const THROW = ["smoke", "flare", "ember"];
  const BOTS = [["Alder", "Birch", "Cedar", "Hazel", "Rowan"], ["Flint", "Slate", "Shale", "Basalt", "Chert"]];
  const clamp = (v, a, b) => Math.max(a, Math.min(b, v)), LENGTHS = { short: 5, full: 9 };

  // ---------- the solid world
  const live = s => !s.off && !s.broken;
  function hit(w, x, y, z, h) {
    for (const s of w.solids) if (x + R > s.x0 && x - R < s.x1 && z + R > s.z0 && z - R < s.z1 && y + h > s.y0 && y < s.y1 && live(s)) return s;
    return ground(w, x, z) > y + .001 ? w : null;
  }
  const ground = (w, x, z) => { const r = R * .8; return Math.max(w.height(x - r, z - r), w.height(x + r, z - r), w.height(x - r, z + r), w.height(x + r, z + r)); };
  /** The highest thing to stand on under (or just above) these feet. */
  function support(w, x, y, z, up) {
    let best = ground(w, x, z), on = null; if (best > y + up) best = -9;
    for (const s of w.solids) if (s.y1 <= y + up && s.y1 > best && x + R > s.x0 && x - R < s.x1 && z + R > s.z0 && z - R < s.z1 && live(s)) { best = s.y1; on = s; }
    return { y: best, on };
  }
  /** The first solid a ray meets: { t, solid, n } or null. */
  function ray(w, ox, oy, oz, dx, dy, dz, max) {
    let t = max, solid = null, n = null; const ix = 1 / (dx || 1e-9), iy = 1 / (dy || 1e-9), iz = 1 / (dz || 1e-9);
    for (const s of w.solids) {
      if (!live(s)) continue;
      const ax = (s.x0 - ox) * ix, bx = (s.x1 - ox) * ix, ay = (s.y0 - oy) * iy, by = (s.y1 - oy) * iy, az = (s.z0 - oz) * iz, bz = (s.z1 - oz) * iz;
      const nx = Math.min(ax, bx), ny = Math.min(ay, by), nz = Math.min(az, bz), a = Math.max(nx, ny, nz), b = Math.min(Math.max(ax, bx), Math.max(ay, by), Math.max(az, bz));
      if (a > b || b < 0 || a >= t || a < 0) continue; t = a; solid = s; n = a === nx ? [-Math.sign(dx), 0, 0] : a === ny ? [0, -Math.sign(dy), 0] : [0, 0, -Math.sign(dz)];
    }
    if (dy < 0 || oy < 0) for (let d = .2; d < t; d += .3) if (oy + dy * d < w.height(ox + dx * d, oz + dz * d)) { let a = d - .3, b = d; for (let i = 0; i < 6; i++) { const m = (a + b) / 2; if (oy + dy * m < w.height(ox + dx * m, oz + dz * m)) b = m; else a = m; } t = Math.max(0, a); solid = w; n = [0, 1, 0]; break; }
    return solid ? { t, solid, n } : null;
  }
  const eye = p => p.y + 1.62 - .74 * p.low, tall = p => TALL - (TALL - LOW) * p.low;
  const aim = (yaw, pitch) => [-Math.sin(yaw) * Math.cos(pitch), Math.sin(pitch), -Math.cos(yaw) * Math.cos(pitch)];
  function smoky(g, a, b) { for (const s of g.smokes) { if (s.age < .5) continue; const dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2], l = dx * dx + dy * dy + dz * dz || 1, t = clamp(((s.x - a[0]) * dx + (s.y + 1 - a[1]) * dy + (s.z - a[2]) * dz) / l, 0, 1); if (Math.hypot(a[0] + dx * t - s.x, a[1] + dy * t - s.y - 1, a[2] + dz * t - s.z) < 2.3) return true; } return false; }
  function sees(g, a, b) { const dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2], d = Math.hypot(dx, dy, dz) || 1, h = ray(g.w, a[0], a[1], a[2], dx / d, dy / d, dz / d, d - .05); if (h && !(h.solid.glass === true)) return false; return !smoky(g, a, b); }

  // ---------- a match
  function create(o) {
    const map = Maps.byId(o.map), w = Maps.build(map), n = o.team || map.team, rnd = o.random || Math.random;
    const g = { map, w, rnd, level: o.level || "medium", first: LENGTHS[o.length] || LENGTHS.short, size: n, friendly: !!o.friendly, score: [0, 0], losses: [0, 0], swapped: false, round: 0, history: [], phase: "buy", t: 0, clock: 0, time: 0, events: [], people: [], smokes: [], fires: [], thrown: [], jammer: null, hostages: [], twist: {}, noises: [], winner: -1 };
    const side = o.side === undefined ? KEEPERS : o.side; g.swapped = side === CUTTERS;   // team 0 is the person's team
    for (let t = 0; t < 2; t++) for (let i = 0; i < n; i++) { const you = t === 0 && i === 0 && !o.watch; g.people.push({ id: g.people.length, team: t, you, bot: !you, key: "", name: you ? o.name || "You" : "Bot " + BOTS[t][i], money: START, k: 0, d: 0, a: 0, dmg: 0, guns: {}, gear: {}, last: null, x: 0, y: 0, z: 0 }); }
    // A match with teammates: each person sits in the slot the room gave them; bots keep the rest.
    if (o.humans) { g.swapped = false; for (const p of g.people) if (p.you) Object.assign(p, { you: false, bot: true, name: "Bot " + BOTS[p.team][0] }); for (const h of o.humans) { const p = g.people[h.slot]; if (p) Object.assign(p, { bot: false, you: !!h.me, key: h.id, name: h.name }); } }
    startRound(g); return g;
  }
  const sideOf = (g, p) => p.team ^ (g.swapped ? 1 : 0), attackSide = g => g.map.mode === "rescue" ? KEEPERS : CUTTERS;
  const attacks = (g, p) => sideOf(g, p) === attackSide(g), say = (g, type, more) => g.events.push({ type, ...more });
  const alive = (g, team) => g.people.filter(p => p.team === team && p.hp > 0);
  const gun = p => p.guns[p.slot], give = (p, id) => { const G = GUNS[id]; p.guns[G.slot] = { id, ammo: G.mag, left: G.extra }; };
  function startRound(g) {
    g.round++; const w = g.w, S = w.S, m = g.map; Object.assign(g, { phase: "buy", t: BUY, clock: m.time, time: 0, smokes: [], fires: [], thrown: [], noises: [], reason: "", mvp: null });
    for (const s of w.solids) s.broken = false; g.twist = { water: -1.9, cart: m.cart ? 8 : 0, spin: 0, turning: true, moved: 0, moving: 0, used: false };
    if (w.cars.length && g.trainAt) for (const s of w.movers) { s.x0 -= g.trainAt; s.x1 -= g.trainAt; } g.trainAt = 0;
    const seats = [0, 0];
    for (const p of g.people) {
      const dead = !(p.hp > 0) || g.round === 1 || p.reset, a = attacks(g, p), r = a ? m.atk : m.dfn, i = seats[a ? 0 : 1]++, cols = 2;
      p.x = (r[0] + r[2] * (.3 + .4 * (i % cols))) * S; p.z = (r[1] + r[3] * (.14 + .72 * (Math.floor(i / cols) + .5) / Math.ceil(g.size / cols))) * S; p.y = w.height(p.x, p.z);
      Object.assign(p, { hp: 100, vx: 0, vy: 0, vz: 0, low: 0, floor: true, pitch: 0, cool: 0, load: 0, heat: 0, punch: 0, punchX: 0, blind: 0, job: 0, jobKind: "", zoom: false, step: 0, hurtBy: {}, held: false, wasUse: false, reset: false, swap: 0, side: sideOf(g, p), carry: false });
      p.yaw = Math.atan2(-(w.W / 2 - p.x), -(w.H / 2 - p.z)); if (dead) { p.guns = {}; p.gear = {}; p.armour = 0; give(p, "wren"); } p.armour = p.armour || 0; p.slot = p.guns[1] ? 1 : 2; p.pick = null;
      for (const s in p.guns) { const G = GUNS[p.guns[s].id]; p.guns[s].ammo = G.mag; p.guns[s].left = G.extra; }
    }
    g.jammer = null; if (m.mode === "jammer") { const c = g.people.filter(p => attacks(g, p)), p = c[Math.floor(g.rnd() * c.length)]; p.carry = true; g.jammer = { state: "carried", x: 0, y: 0, z: 0, t: FUSE }; }
    g.hostages = []; if (m.train) { const t = m.train; for (let i = 0; i < 2; i++) g.hostages.push({ x: (t.x + t.hold * t.step + 5 + i * 5) * S, y: .06, z: (t.y + t.h / 2 + 1.5) * S, yaw: 0, state: "held", lead: null, vy: 0, low: 0, aboard: true }); }
    moveTwist(g, 0); say(g, "round", { n: g.round });
  }
  /** Buys one thing; false when it can't be bought. */
  function buy(g, p, id) {
    if (!canBuy(g, p)) return false; const G = GUNS[id], E = GEAR[id]; if (!G && !E) return false;
    if (G) { if (p.money < G.price || (p.guns[G.slot] && p.guns[G.slot].id === id)) return false; p.money -= G.price; give(p, id); p.slot = G.slot; p.load = 0; p.pick = null; }
    else { if (p.money < E.price || (id === "vest" ? p.armour >= 100 : (p.gear[id] || 0) >= E.max)) return false; p.money -= E.price; if (id === "vest") p.armour = 100; else p.gear[id] = (p.gear[id] || 0) + 1; }
    say(g, "buy", { who: p.id }); return true;
  }
  const canBuy = (g, p) => p.hp > 0 && (g.phase === "buy" || (g.phase === "live" && g.time < BUYTIME - BUY)) && Maps.inside(attacks(g, p) ? g.map.atk : g.map.dfn, p.x / g.w.S, p.z / g.w.S);
  const inSite = (g, p) => g.map.sites.findIndex(r => Maps.inside(r, p.x / g.w.S, p.z / g.w.S));
  const noise = (g, x, z, team, loud) => { g.noises.push({ x, z, team, loud, at: g.time }); if (g.noises.length > 40) g.noises.shift(); };

  function hurt(g, p, dmg, by, how, head) {
    if (g.mirror || p.hp <= 0 || g.phase === "over") return; if (by && by !== p && by.team === p.team && !g.friendly) return;
    if (p.armour > 0 && how !== "water" && how !== "fire") { const s = Math.min(p.armour, dmg * .38); p.armour -= s; dmg -= s; }
    dmg = Math.min(dmg, p.hp); p.hp -= dmg; if (p.hp < .5) { dmg += p.hp; p.hp = 0; } if (by && by !== p) { p.hurtBy[by.id] = (p.hurtBy[by.id] || 0) + dmg; if (by.team !== p.team) by.dmg += dmg; }
    p.hitAt = g.time; say(g, "hurt", { who: p.id, by: by ? by.id : -1, dmg, head, x: p.x, y: eye(p) - .2, z: p.z });
    if (p.hp > 0) return;
    p.d++; p.low = 0; p.job = 0; p.zoom = false; if (by && by !== p) { if (by.team !== p.team) { by.k++; by.money = Math.min(MAX, by.money + KILL); } else by.k--; }
    for (const id in p.hurtBy) { const q = g.people[id]; if (q !== by && q.team !== p.team && p.hurtBy[id] >= 40) q.a++; }
    if (p.carry) { p.carry = false; Object.assign(g.jammer, { state: "dropped", x: p.x, y: Math.max(g.w.height(p.x, p.z), p.y - 3), z: p.z }); say(g, "dropped"); }
    for (const h of g.hostages) if (h.lead === p.id) { h.lead = null; h.state = "held"; }
    say(g, "kill", { who: p.id, by: by ? by.id : -1, how, head: !!head, x: p.x, y: p.y, z: p.z });
  }
  function bodyHit(p, ox, oy, oz, dx, dy, dz, max) { // { t, part }
    const ey = eye(p), cx = p.x - Math.sin(p.yaw) * .05, cz = p.z - Math.cos(p.yaw) * .05, lx = cx - ox, ly = ey + .04 - oy, lz = cz - oz, b = lx * dx + ly * dy + lz * dz, d2 = lx * lx + ly * ly + lz * lz - b * b;
    if (b > 0 && b < max && d2 < .0225) return { t: b - .1, part: "head" };
    const a = dx * dx + dz * dz; if (a < 1e-6) return null; const px = p.x - ox, pz = p.z - oz, k = (px * dx + pz * dz) / a, ex = px - dx * k, ez = pz - dz * k, d = Math.hypot(ex, ez), y = oy + dy * k, top = ey - .12, hip = p.y + (ey - p.y) * .52;
    if (k <= 0 || k > max || y < p.y || y > top) return null; return d < (y > hip ? .27 : .2) ? { t: Math.max(0, k - .2), part: y > hip ? "body" : "legs" } : null;
  }
  function bullet(g, p, dx, dy, dz, G) {
    let ox = p.x, oy = eye(p), oz = p.z, left = 180;
    for (let k = 0; k < 4; k++) {
      const h = ray(g.w, ox, oy, oz, dx, dy, dz, left); let best = null, who = null; const max = h ? h.t : left;
      for (const q of g.people) if (q !== p && q.hp > 0) { const b = bodyHit(g.past ? g.past(p, q) : q, ox, oy, oz, dx, dy, dz, max); if (b && (!best || b.t < best.t)) { best = b; who = q; } }
      if (best) { const d = Math.hypot(who.x - p.x, who.z - p.z), fall = d > G.far ? Math.max(.45, 1 - (d - G.far) / (G.far * 2.2)) : 1; hurt(g, who, G.dmg * fall * (best.part === "head" ? 3.5 : best.part === "legs" ? .72 : 1), p, G.kind, best.part === "head"); return [ox + dx * best.t, oy + dy * best.t, oz + dz * best.t]; }
      if (!h) return [ox + dx * left, oy + dy * left, oz + dz * left]; const x = ox + dx * h.t, y = oy + dy * h.t, z = oz + dz * h.t;
      if (h.solid.glass === true) { if (!g.mirror) { h.solid.broken = true; say(g, "glass", { x, y, z, i: g.w.glass.indexOf(h.solid) }); noise(g, x, z, -1, 14); } ox = x + dx * .02; oy = y + dy * .02; oz = z + dz * .02; left -= h.t + .02; continue; }
      if (h.solid.box && !g.mirror) { g.twist.turning = !g.twist.turning; say(g, "switch", { on: g.twist.turning, x, y, z }); }
      say(g, "mark", { by: p.id, x, y, z, n: h.n, kind: h.solid.kind || "floor" }); return [x, y, z];
    } return [ox, oy, oz];
  }
  function shoot(g, p, inp) {
    const s = gun(p), G = GUNS[s.id]; if (p.cool > 0 || p.load > 0 || p.swap > 0 || (G.semi && p.held && !p.bot)) return; p.held = true;
    if (s.ammo <= 0) { p.cool = .25; if (s.left > 0) startLoad(g, p); else say(g, "click", { who: p.id }); return; }
    s.ammo--; p.cool = 1 / G.rate; const sp = Math.hypot(p.vx, p.vz) / RUN, spread = (p.zoom && G.zoomSpread !== undefined ? G.zoomSpread : G.spread) * (1 - .35 * p.low) + G.move * Math.max(0, sp - .3) + (p.floor ? 0 : .09) + (G.pellets ? 0 : p.heat * .0022);
    const ends = []; for (let i = 0; i < (G.pellets || 1); i++) { const a = g.rnd() * 6.283, r = Math.sqrt(g.rnd()) * spread, [dx, dy, dz] = aim(p.yaw + p.punchX + Math.cos(a) * r, clamp(p.pitch + p.punch + Math.sin(a) * r, -1.55, 1.55)); ends.push(bullet(g, p, dx, dy, dz, G)); }
    p.punch += G.kick * (p.heat < 8 ? 1 : .35) * (p.zoom && G.dot ? .75 : 1); p.punchX += G.kick * .55 * Math.sin(p.heat * .72 + 1) * (p.heat > 4 ? 1 : .3); p.heat = Math.min(16, p.heat + 1); if (G.zoom) p.zoom = false;
    noise(g, p.x, p.z, p.team, G.quiet ? 14 : 45); say(g, "shot", { who: p.id, gun: s.id, ends });
  }
  const startLoad = (g, p) => { const s = gun(p), G = GUNS[s.id]; if (p.load > 0 || s.ammo >= G.mag || s.left <= 0) return; p.load = G.load; p.zoom = false; say(g, "load", { who: p.id, gun: s.id }); };
  function toss(g, p, id) { p.gear[id]--; const [x, y, z] = aim(p.yaw, Math.min(1.4, p.pitch + .12)); if (!g.mirror) g.thrown.push({ id, by: p.id, x: p.x + x * .4, y: eye(p) - .1 + y * .4, z: p.z + z * .4, vx: x * 14 + p.vx * .4, vy: y * 14 + 1.6, vz: z * 14 + p.vz * .4, t: id === "flare" ? 1.5 : id === "smoke" ? 1.7 : 3 }); p.pick = null; p.swap = .45; say(g, "throw", { who: p.id }); }

  function body(g, p, inp, dt) {
    const w = g.w, frozen = g.phase === "buy", G = GUNS[gun(p).id], busy = p.job > 0;
    p.yaw = inp.yaw; p.pitch = clamp(inp.pitch, -1.5, 1.5);
    const want = inp.crouch ? 1 : 0; if (want > p.low) p.low = Math.min(1, p.low + dt * 6); else if (want < p.low && !hit(w, p.x, p.y + .01, p.z, Math.min(TALL, tall(p) + dt * 5))) p.low = Math.max(0, p.low - dt * 6);
    let f = clamp(inp.f || 0, -1, 1), s = clamp(inp.s || 0, -1, 1); const l = Math.hypot(f, s); if (l > 1) { f /= l; s /= l; } if (frozen || busy) f = s = 0;
    const wet = g.map.flood && Maps.inside(g.map.flood, p.x / w.S, p.z / w.S) && p.y < g.twist.water - .3;
    const top = RUN * G.speed * (inp.walk ? .5 : 1) * (1 - .55 * p.low) * (p.zoom ? G.dot ? .7 : .5 : 1) * (wet ? .4 : 1), sn = Math.sin(p.yaw), cs = Math.cos(p.yaw), tx = (-sn * f + cs * s) * top, tz = (-cs * f - sn * s) * top, k = Math.min(1, dt * (p.floor ? 11 : 1.8));
    p.vx += (tx - p.vx) * k; p.vz += (tz - p.vz) * k; if (inp.jump && p.floor && !frozen && !busy && !p.jumped) { p.vy = JUMP; p.floor = false; p.jumped = true; } if (!inp.jump) p.jumped = false;
    slide(w, p, dt); if (p.landed > 6.5) hurt(g, p, (p.landed - 6.5) * 11, null, "fall"); p.landed = 0;
    if (wet) hurt(g, p, 14 * dt, null, "water");
    const v = Math.hypot(p.vx, p.vz); if (p.floor && v > 1) { p.step += v * dt; if (p.step > 2) { p.step = 0; const soft = v < RUN * .62; say(g, "step", { who: p.id, soft }); const belts = g.map.train && p.z / w.S < 21 && p.x / w.S > 24 && p.x / w.S < 58; if (!soft && !belts) noise(g, p.x, p.z, p.team, 13); } }
    // hands
    p.cool -= dt; p.swap = Math.max(0, p.swap - dt); p.blind = Math.max(0, p.blind - dt); p.heat = Math.max(0, p.heat - dt * 7); p.punch *= Math.exp(-dt * 6); p.punchX *= Math.exp(-dt * 6);
    if (inp.slot && inp.slot !== p.slot && p.guns[inp.slot]) { p.slot = inp.slot; p.swap = .45; p.load = 0; p.zoom = false; p.heat = 0; p.pick = null; }
    if (inp.pick && (p.gear[inp.pick] || 0) > 0) { p.pick = inp.pick; p.zoom = false; p.load = 0; } if (inp.zoom !== undefined) p.zoom = inp.zoom && p.load <= 0 && p.cool <= .6 && !p.pick ? Math.min(+inp.zoom, G.zoom || G.dot || 0) : 0;   // 1 or 2: how near a scope looks; a red dot has one
    if (p.load > 0) { p.load -= dt; if (p.load <= 0) { const q = gun(p), n = Math.min(GUNS[q.id].mag - q.ammo, q.left); q.ammo += n; q.left -= n; } }
    if (inp.reload && !p.pick) startLoad(g, p); if (!inp.fire) p.held = false; else if (!frozen && !busy) { if (p.pick) { if (!p.held && p.swap <= 0) { p.held = true; toss(g, p, p.pick); } } else shoot(g, p, inp); }
    use(g, p, inp, dt);
  }
  function slide(w, p, dt) {
    const h = tall(p);
    for (const [a, v] of [["x", "vx"], ["z", "vz"]]) { const n = p[a] + p[v] * dt, x = a === "x" ? n : p.x, z = a === "z" ? n : p.z; if (!hit(w, x, p.y + .002, z, h)) { p[a] = n; continue; } const s = support(w, x, p.y, z, STEP); if (s.y > p.y && !hit(w, x, s.y + .002, z, h)) { p[a] = n; p.y = s.y; if (p.vy < 0) p.vy = 0; } else p[v] = 0; }
    if (p.floor && p.vy <= 0) { const s = support(w, p.x, p.y, p.z, .05); if (s.y >= p.y - .5) { p.y = s.y; p.on = s.on; p.vy = 0; return; } p.floor = false; }
    p.vy -= GRAV * dt; const y = p.y + p.vy * dt, c = hit(w, p.x, y, p.z, h);
    if (!c) { p.y = y; p.floor = false; p.on = null; return; }
    if (p.vy <= 0) { const s = support(w, p.x, p.y, p.z, .05); p.landed = -p.vy; p.y = Math.max(s.y, y); p.on = s.on; p.floor = true; } p.vy = 0;
  }
  function use(g, p, inp, dt) {
    if (g.mirror) return;
    let kind = "", need = 0, target = null; const S = g.w.S, j = g.jammer, a = attacks(g, p);
    if (inp.use && p.floor && (g.phase === "live" || g.phase === "planted")) {
      if (p.carry && inSite(g, p) >= 0) { kind = "plant"; need = PLANT; } else if (j && j.state === "planted" && !a && Math.hypot(p.x - j.x, p.z - j.z) < 1.6 && Math.abs(p.y - j.y) < 1.5) { kind = "defuse"; need = DEFUSE; }
      else if (a) { target = g.hostages.find(h => h.state === "held" && Math.hypot(h.x - p.x, h.z - p.z) < 2.1 && Math.abs(h.y - p.y) < 1.6); if (target) { kind = "free"; need = FREE; } }
      if (!kind && g.map.train && !a && !g.twist.used && Maps.inside(g.map.dfn, p.x / S, p.z / S) && !p.wasUse) shunt(g);
    }
    p.wasUse = !!inp.use; if (!kind) { p.job = 0; p.jobKind = ""; return; } if (p.jobKind !== kind) { p.job = 0; p.jobKind = kind; say(g, "job", { who: p.id, kind }); } p.job += dt; p.jobNeed = need; if (p.job < need) return;
    p.job = 0; p.jobKind = "";
    if (kind === "plant") { p.carry = false; Object.assign(j, { state: "planted", x: p.x, y: p.y, z: p.z, t: FUSE, site: inSite(g, p) }); g.phase = "planted"; p.money = Math.min(MAX, p.money + 300); g.planter = p.id; say(g, "planted", { site: j.site }); }
    else if (kind === "defuse") { p.money = Math.min(MAX, p.money + 300); finish(g, 1 - attackSide(g), "Jammer switched off", p); } else { target.state = "follow"; target.lead = p.id; target.aboard = false; p.money = Math.min(MAX, p.money + 150); say(g, "freed", { who: p.id }); }
  }
  function shunt(g) { if (!g.map.train || g.twist.used) return false; g.twist.used = true; g.twist.moving = 7; say(g, "bell"); return true; }

  // ---------- what each map does on its own
  function carry(g, s, dx, dz) { s.x0 += dx; s.x1 += dx; s.z0 += dz; s.z1 += dz; }
  function moveTwist(g, dt) {
    const w = g.w, S = w.S, T = g.twist, m = g.map, folk = g.mirror ? g.people.filter(p => p.you) : g.people;
    if (m.flood && g.phase !== "buy" && (g.phase === "planted" ? T.water > -1.9 : g.clock < 45)) { if (T.water <= -1.89) say(g, "flood"); T.water = Math.min(.1, T.water + dt * .35); }
    if (m.cart) { T.cart -= dt; if (T.cart < -9) T.cart = m.cart.every - 9; const run = T.cart < 0 && T.cart > -9; if (run && !T.rolling) say(g, "cart"); T.rolling = run; const at = m.cart.from + (m.cart.to - m.cart.from) * (-T.cart / 9);
      w.movers.forEach((s, i) => { const y = at - i * 3.6; s.off = !run || y < m.cart.from + 7.5 || y > m.cart.to - 10; const l = 3 * S; s.z0 = y * S; s.z1 = s.z0 + l; if (!s.off) for (const p of folk) if (p.hp > 0 && p.x + R > s.x0 && p.x - R < s.x1 && p.z + R > s.z0 && p.z - R < s.z1 + .1 && p.y < s.y1 - .1) { hurt(g, p, 26, null, "cart"); const out = p.x < (s.x0 + s.x1) / 2 ? s.x0 - R - .02 : s.x1 + R + .02; if (!hit(w, out, p.y + .01, p.z, tall(p))) p.x = out; else p.z = s.z1 + R + .05; } }); }
    if (m.ring) { const [cx, cy, r] = m.ring, d = T.turning ? dt * .42 : 0; T.spin += d; w.movers.forEach((s, i) => { const a = T.spin + i * Math.PI / 4, q = (i % 2 ? 6.2 : 9.4), h = (s.x1 - s.x0) / 2, x = (cx + Math.cos(a) * q) * S, z = (cy + Math.sin(a) * q) * S; s.x0 = x - h; s.x1 = x + h; s.z0 = z - h; s.z1 = z + h; });
      if (d) for (const p of folk) if (p.hp > 0 && p.floor && Math.hypot(p.x / S - cx, p.z / S - cy) < r) { const x = p.x - cx * S, z = p.z - cy * S, c = Math.cos(d), n = Math.sin(d), nx = cx * S + x * c - z * n, nz = cy * S + x * n + z * c; if (!hit(w, nx, p.y + .01, nz, tall(p))) { p.x = nx; p.z = nz; }
        for (const s of w.movers) if (p.x + R > s.x0 && p.x - R < s.x1 && p.z + R > s.z0 && p.z - R < s.z1 && p.y < s.y1 - .05) { const ax = p.x - (s.x0 + s.x1) / 2, az = p.z - (s.z0 + s.z1) / 2, q = Math.hypot(ax, az) || 1; p.x += ax / q * .06; p.z += az / q * .06; } } }
    if (T.moving > 0) { T.moving -= dt; if (T.moving < 6) { const full = m.train.step * S, d = Math.min(full - g.trainAt, full / 6 * dt); g.trainAt += d; for (const p of folk) if (p.hp > 0 && p.on && p.on.ride) p.x += d; for (const h of g.hostages) if (h.aboard) h.x += d; for (const s of w.movers) carry(g, s, d, 0);
        for (const p of folk) if (p.hp > 0) { const s = hit(w, p.x, p.y + .01, p.z, tall(p)); if (s && s.ride) { p.x = s.x1 + R + .01; if (hit(w, p.x, p.y + .01, p.z, tall(p))) { p.x = s.x0 - R - .01; } } } if (g.trainAt >= full - .001) { T.moving = 0; T.moved = 1; say(g, "trainstop"); } } }
  }
  function items(g, dt) {
    for (const t of g.thrown) { t.t -= dt; t.vy -= 11 * dt; const v = Math.hypot(t.vx, t.vy, t.vz), d = v * dt; if (v > .05) { const h = ray(g.w, t.x, t.y, t.z, t.vx / v, t.vy / v, t.vz / v, d + .06); if (h) { if (h.solid.glass === true) { h.solid.broken = true; say(g, "glass", { x: t.x, y: t.y, z: t.z, i: g.w.glass.indexOf(h.solid) }); } const n = h.n, k = t.vx * n[0] + t.vy * n[1] + t.vz * n[2]; t.vx = (t.vx - 1.45 * k * n[0]) * .72; t.vy = (t.vy - 1.45 * k * n[1]) * .72; t.vz = (t.vz - 1.45 * k * n[2]) * .72; if (v > 2) say(g, "bounce", { x: t.x, y: t.y, z: t.z }); if (t.id === "ember" && n[1] > .7) t.t = 0; } else { t.x += t.vx * dt; t.y += t.vy * dt; t.z += t.vz * dt; } }
      if (t.t > 0) continue; const by = g.people[t.by];
      if (t.id === "smoke") g.smokes.push({ x: t.x, y: Math.max(t.y - .1, g.w.height(t.x, t.z)), z: t.z, age: 0 }); else if (t.id === "ember") g.fires.push({ x: t.x, y: t.y, z: t.z, age: 0, by: t.by });
      else for (const p of g.people) if (p.hp > 0) { const a = [p.x, eye(p), p.z], d2 = Math.hypot(t.x - p.x, t.y + .1 - a[1], t.z - p.z); if (d2 > 22 || !sees(g, a, [t.x, t.y + .1, t.z])) continue; const [fx, fy, fz] = aim(p.yaw, p.pitch), dot = ((t.x - p.x) * fx + (t.y - a[1]) * fy + (t.z - p.z) * fz) / (d2 || 1); p.blind = Math.max(p.blind, (dot > .3 ? 3 : dot > -.2 ? 1.6 : .5) * (1 - d2 / 30)); }
      say(g, "pop", { id: t.id, x: t.x, y: t.y, z: t.z }); noise(g, t.x, t.z, by.team, 30); }
    g.thrown = g.thrown.filter(t => t.t > 0); for (const s of g.smokes) s.age += dt; g.smokes = g.smokes.filter(s => s.age < 15);
    for (const f of g.fires) { f.age += dt; for (const p of g.people) if (p.hp > 0 && Math.hypot(p.x - f.x, p.z - f.z) < 2.3 && Math.abs(p.y - f.y) < 1.4) hurt(g, p, 24 * dt, g.people[f.by].team === p.team ? null : g.people[f.by], "fire"); } g.fires = g.fires.filter(f => f.age < 6.5 && !g.smokes.some(s => Math.hypot(s.x - f.x, s.z - f.z) < 2.5));
    const j = g.jammer; if (j && j.state === "dropped") for (const p of g.people) if (p.hp > 0 && attacks(g, p) && Math.hypot(p.x - j.x, p.z - j.z) < 1.1 && Math.abs(p.y - j.y) < 1.5) { p.carry = true; j.state = "carried"; say(g, "picked", { who: p.id }); break; }
    for (const h of g.hostages) if (h.state === "follow" && Maps.inside(g.map.atk, h.x / g.w.S, h.z / g.w.S)) { h.state = "safe"; h.lead = null; say(g, "safe"); }
  }
  // ---------- rounds
  function finish(g, side, reason, who) {
    if (g.phase === "end" || g.phase === "over") return; const team = side ^ (g.swapped ? 1 : 0), lose = 1 - team; g.score[team]++; g.history.push(side); g.reason = reason; g.phase = "end"; g.t = END; g.won = team; g.wonSide = side; g.mvp = who || null;
    g.losses[team] = 0; const l = LOSS[Math.min(LOSS.length - 1, g.losses[lose])]; g.losses[lose]++; for (const p of g.people) { p.job = 0; p.money = Math.min(MAX, p.money + (p.team === team ? WIN : l)); } say(g, "end", { side, team, reason });
  }
  function judge(g) {
    const A = attackSide(g), ta = A ^ (g.swapped ? 1 : 0), a = alive(g, ta).length, d = alive(g, 1 - ta).length, j = g.jammer, stand = g.map.mode === "stand";
    if (g.hostages.length && g.hostages.every(h => h.state === "safe")) return finish(g, A, "Hostages brought out");
    if (g.phase === "planted") { if (j.t <= 0) return finish(g, A, "The jammer went live", g.people[g.planter]); if (!d) return finish(g, A, NAMES[1 - A] + " are out"); return; }
    if (!a && !d) return finish(g, stand ? (g.rnd() < .5 ? 0 : 1) : 1 - A, "Nobody left"); if (!a) return finish(g, 1 - A, NAMES[A] + " are out"); if (!d) return finish(g, A, NAMES[1 - A] + " are out");
    if (g.clock <= 0) { if (!stand) return finish(g, 1 - A, "Time ran out"); const hp = t => alive(g, t).reduce((s, p) => s + p.hp + 100, 0); return finish(g, hp(ta) > hp(1 - ta) ? A : 1 - A, "Time ran out, the healthier team wins"); }
  }
  function nextRound(g) {
    if (Math.max(...g.score) >= g.first) { g.phase = "over"; g.winner = g.score[0] > g.score[1] ? 0 : 1; say(g, "over", { team: g.winner }); return; }
    if (g.round === g.first - 1) { g.swapped = !g.swapped; g.losses = [0, 0]; for (const p of g.people) { p.money = START; p.reset = true; } say(g, "swap"); } startRound(g);
  }
  // g.mirror: a guest's copy of the host's match (room.js). Only your own body moves here, nobody is hurt, and nothing
  // breaks or is decided: the host says so. g.past(p, q): where p saw q when they fired (the host sets it for guests).
  /** One step. inputs[id] is each body's input this step. */
  function step(g, inputs, dt) {
    if (g.phase === "over") return; g.time += dt;
    if (g.phase === "buy") { g.t -= dt; if (g.t <= 0) { g.phase = "live"; g.time = 0; say(g, "go"); } } else if (g.phase === "live") g.clock -= dt; else if (g.phase === "planted") g.jammer.t -= dt; else if (g.phase === "end") { g.t -= dt; if (g.t <= 0) return nextRound(g); }
    moveTwist(g, dt); for (const p of g.people) if (p.hp > 0) body(g, p, inputs[p.id] || { yaw: p.yaw, pitch: p.pitch }, dt); items(g, dt); if (g.phase === "live" || g.phase === "planted") judge(g);
  }
  return { KEEPERS, CUTTERS, NAMES, GUNS, GEAR, THROW, LENGTHS, RUN, PLANT, DEFUSE, FUSE, R, TALL, LOW, create, step, buy, canBuy, gun, eye, tall, aim, ray, hit, support, sees, sideOf, attackSide, attacks, alive, inSite, shunt, slide, finish, hurt, body, moveTwist };
});
