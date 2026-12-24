// Lanternfall's battle, without the page. It moves only by ticks and orders, and uses nothing that differs between PCs
// (no clock, no Math.random, no sin or cos), so in a live match every PC can play the same battle from the same orders.
// Loaded by index.html (window.LanternSim, after map.js and heroes.js) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(require("./map.js"), require("./heroes.js")); else root.LanternSim = make(root.LanternMap, root.LanternHeroes); })(typeof self !== "undefined" ? self : this, function (Map_, { HEROES }) {
  const TICKS = 20, sec = s => Math.round(s * TICKS), TOP = 10, WAVE = sec(26), LATE = sec(960), BURN = sec(1800), KEYS = ["q", "w", "e", "r"];
  const ITEMS = [{ id: "dagger", name: "Dagger", cost: 450, does: "Strike 18% faster", haste: .18 }, { id: "mace", name: "Mace", cost: 600, does: "+22 attack", atk: 22 }, { id: "shield", name: "Shield", cost: 650, does: "+220 health, +5 armour", hp: 220, armour: 5 }, { id: "lamp", name: "Hand Lantern", cost: 400, does: "See further, mana comes back faster", see: 4, manaRe: 2.5 }, { id: "estoc", name: "Estoc", cost: 1300, does: "+48 attack", atk: 48 }, { id: "hammer", name: "War Hammer", cost: 1500, does: "+30 attack, blows slow", atk: 30, slows: true }], MOST = 6;
  const GUARD = { hp: 330, atk: 17, armour: 1, speed: 3.7, reach: 1.9, every: 1.2, r: .5 }, SHRINE = { hp: 1900, atk: 105, armour: 9, reach: 8.6, every: 1.35, r: 2.4 }, KEEP = { hp: 3600, atk: 0, armour: 8, reach: 0, every: 9, r: 3.1 }, SEE = { hero: 10.5, guard: 6.5, shrine: 11, keep: 13, post: 9 };
  const XP = [0, 180, 430, 760, 1180, 1700, 2320, 3040, 3860, 4800], LEARN = ["q", "e", "w", "q", "q", "r", "e", "e", "w", "r"], rank = (h, k) => LEARN.slice(0, h.lvl).filter(x => x === k).length;
  const sq = v => v * v, far = (a, b) => Math.sqrt(sq(a.x - b.x) + sq(a.z - b.z));

  /** A new battle. players: [{side, hero, bot: "easy"|"medium"|"hard"|""}] in the order their orders name them. */
  function create({ seed = 1, players }) {
    const w = { tick: 0, seed: seed >>> 0, id: 1, list: [], by: new Map(), shots: [], bolts: [], zones: [], heroes: [], events: [], kills: [0, 0], over: -1, walls: [], lanes: players.length < 5 ? [1] : [0, 1, 2] };   // small matches are fought in the middle
    for (const p of Map_.PLACES) { const K = p.k === "keep" ? KEEP : p.k === "shrine" ? SHRINE : null; add(w, { k: p.k, p: p.p, x: p.x, z: p.z, s: p.s, lane: p.lane, hp: K ? K.hp : 1, max: K ? K.hp : 1, K, fx: 0, fz: 1 }); }
    w.walls = w.list.filter(e => e.k !== "post"); players.forEach((p, i) => { const K = HEROES[p.hero], h = add(w, { k: "hero", p: p.side, hero: p.hero, who: i, bot: p.bot || "", K, lvl: 1, xp: 0, gold: 500, items: [], cds: { q: 0, w: 0, e: 0, r: 0 }, kills: 0, deaths: 0, assists: 0, last: 0, hurt: new Map() }); h.lane = -1; h.plan = 0; w.heroes.push(h); h.max = h.maxMana = 0; stats(h); spawn(h, i); });
    return w;
  }
  function add(w, e) { Object.assign(e, { id: w.id++, cd: 0, wind: 0, slow: 0, slowBy: 1, stun: 0, shield: 0, shieldT: 0, nodie: 0, weak: 0, weakBy: 1, rage: 0, quick: 0, root: 0, hide: 0, edge: 0, push: 0, px: 0, pz: 0, hush: 0, burn: 0, burnBy: 0, burnOf: 0, hot: 0, hotBy: 0, swift: 0, swiftBy: 1, hard: 0, hardBy: 0, crack: 0, crackBy: 0, thorns: 0, thornsBy: 0, taunt: 0, tauntBy: 0, dead: 0, order: null, tg: 0, moving: false, act: null }); w.list.push(e); w.by.set(e.id, e); return e; }
  function rnd(w) { w.seed = (w.seed + 0x6D2B79F5) | 0; let t = Math.imul(w.seed ^ w.seed >>> 15, w.seed | 1); t ^= t + Math.imul(t ^ t >>> 7, t | 61); return ((t ^ t >>> 14) >>> 0) / 4294967296; }
  /** A hero's numbers at their level with their items; health and mana keep their share. */
  function stats(h) {
    const K = h.K, n = h.lvl - 1, sum = k => h.items.reduce((a, i) => a + (ITEMS[i][k] || 0), 0), a = h.max ? h.hp / h.max : 1, b = h.maxMana ? h.mana / h.maxMana : 1;
    h.max = Math.round(K.hp + K.hpUp * n + sum("hp")); h.maxMana = Math.round(K.mana + K.manaUp * n); h.hp = h.max * a; h.mana = h.maxMana * b; h.atk = K.atk + K.atkUp * n + sum("atk"); h.armour = K.armour + K.armourUp * n + sum("armour"); h.haste = 1 + sum("haste"); h.see = SEE.hero + sum("see"); h.manaRe = K.manaRe + .15 * n + sum("manaRe"); h.hpRe = K.hpRe + .35 * n; h.slows = h.items.some(i => ITEMS[i].slows);
  }
  const home = Map_.home, atHome = h => { const [x, z] = home(h.p); return sq(h.x - x) + sq(h.z - z) < 64; };
  function spawn(h, i = 0) { const [x, z] = home(h.p); const q = (i % 5 - 2) * 1.35; h.x = x + q; h.z = z + q; h.way = null; h.fx = h.p ? -1 : 1; h.fz = 0; h.hp = h.max; h.mana = h.maxMana; h.dead = 0; h.order = null; h.tg = 0; h.act = null; h.push = h.stun = h.slow = h.weak = h.rage = h.quick = h.root = h.hide = h.edge = h.nodie = h.shield = h.shieldT = h.wind = h.hush = h.burn = h.hot = h.swift = h.hard = h.crack = h.thorns = h.taunt = 0; h.rush = null; h.was4 = []; }

  const foes = (a, b) => b.p >= 0 && a.p !== b.p, solid = e => e.k !== "post" && e.k !== "lamp", alive = e => e && !e.dead && (e.k === "post" || e.hp > 0), size = e => e.K ? e.K.r : .4;
  /** Whether a side sees a place: near its lit lanterns, its buildings and its people. */
  function sees(w, p, x, z) { for (const e of w.list) { if (e.p !== p || e.dead) continue; const r = e.see || SEE[e.k]; if (sq(e.x - x) + sq(e.z - z) < r * r) return true; } return false; }
  /** Whether a side sees someone: near its light, and not under a veil. */
  const spots = (w, p, e) => e.p === p || !(e.hide > w.tick) && sees(w, p, e.x, e.z);
  /** A keep is safe until both shrines of one lane are down; a lane's inner shrine is safe until its outer one is. */
  const safe = (w, e) => { if (e.k !== "keep" && e.k !== "shrine") return false; const up = [0, 0, 0]; let out = false; for (const q of w.walls) if (q.k === "shrine" && q.p === e.p && !q.dead) { up[q.lane]++; if (q.lane === e.lane && q.s > e.s) out = true; } return e.k === "keep" ? up.every(n => n > 0) : out; };

  function harm(w, from, to, dmg, how) {
    if (from && from.pet) from = w.by.get(from.pet) || from; if (!alive(to) || !solid(to)) return 0; if (safe(w, to)) { w.events.push({ t: "safe", id: to.id }); return 0; }
    if (to.k !== "hero" && to.k !== "guard") dmg *= 1 + Math.max(0, w.tick - LATE) / sec(240);   // long matches end: walls give way
    if (from && from.weak > w.tick) dmg *= from.weakBy; const hard = Math.max(-8, (to.armourNow || 0) + (to.hard > w.tick ? to.hardBy : 0) - (to.crack > w.tick ? to.crackBy : 0)); dmg *= 1 - hard / (hard + 26); if (to.shieldT > w.tick && to.shield > 0) { const s = Math.min(to.shield, dmg); to.shield -= s; dmg -= s; }
    to.hp -= dmg; if (how === "blow" && to.thorns > w.tick && from && alive(from) && from.k !== "shrine") harm(w, to, from, dmg * to.thornsBy, "thorns"); if (to.nodie > w.tick && to.hp < 1) to.hp = 1; to.last = w.tick; if (from && from.k === "hero") { if (to.k === "hero") to.hurt.set(from.id, w.tick); from.last = w.tick; if (from.rage > w.tick && how === "blow") from.hp = Math.min(from.max, from.hp + dmg * .45); }
    if (to.act && to.act.k === "home") to.act = null; w.events.push({ t: "hit", id: to.id, from: from ? from.id : 0, n: Math.round(dmg), how }); if (to.hp <= 0 && !to.dead) fall(w, to, from); return dmg;
  }
  function gain(w, h, xp, gold) { h.gold += gold; h.xp += xp; while (h.lvl < TOP && h.xp >= XP[h.lvl]) { h.lvl++; stats(h); w.events.push({ t: "level", id: h.id }); } }
  function fall(w, e, by) {
    e.hp = 0; e.dead = w.tick; e.act = null; e.wind = 0; e.moving = false; const near = w.heroes.filter(h => h.p !== e.p && !h.dead && far(h, e) < 14);
    if (e.pet) { } else if (e.k === "guard") { near.forEach(h => gain(w, h, Math.round(62 / near.length), 0)); if (by && by.k === "hero") { gain(w, by, 0, 42); w.events.push({ t: "gold", id: e.id, to: by.id, n: 42 }); } }
    else if (e.k === "hero") {
      e.deaths++; e.back = w.tick + sec(5 + e.lvl * 2.2); w.kills[1 - e.p]++; const helped = [...e.hurt].filter(([, t]) => w.tick - t < sec(9)).map(([id]) => w.by.get(id)), k = by && by.k === "hero" ? by : helped[helped.length - 1]; if (k) { k.kills++; gain(w, k, 0, 220 + e.lvl * 15); w.events.push({ t: "gold", id: e.id, to: k.id, n: 220 + e.lvl * 15 }); } helped.forEach(h => { if (h !== k) { h.assists++; gain(w, h, 0, 90); } }); near.forEach(h => gain(w, h, Math.round((120 + e.lvl * 45) / near.length), 0)); e.hurt.clear();
      w.events.push({ t: "kill", id: e.id, by: k ? k.id : 0 });
    } else if (e.k === "shrine") { w.heroes.forEach(h => { if (h.p !== e.p) gain(w, h, 100, 160); }); w.events.push({ t: "shrine", id: e.id }); } else if (e.k === "keep") { w.over = 1 - e.p; w.events.push({ t: "over", side: w.over }); }
    if (e.k !== "hero") w.events.push({ t: "fall", id: e.id });
  }

  // ---------- abilities
  const inFront = (h, e, dx, dz, r, wide) => { const x = e.x - h.x, z = e.z - h.z, d = Math.sqrt(x * x + z * z); return d < r + size(e) && (d < 1 || (x * dx + z * dz) / d > wide); };
  const around = (w, h, r, f) => w.list.filter(e => alive(e) && solid(e) && f(e) && far(h, e) < r + size(e));
  const at = (v, n) => Array.isArray(v) ? v[Math.min(n, v.length - 1)] : v, moves = e => e.k === "hero" || e.k === "guard";
  function cast(w, h, k, x, z) {
    const s = h.K.skills[k], n = rank(h, k) - 1; if (n < 0 || h.cds[k] > w.tick || h.mana < s.mana || h.stun > w.tick || h.hush > w.tick || h.push > 0 || h.act && h.act.k !== "home") return false; if (s.as === "swap" && !swapWith(w, h, x, z)) return false;
    let dx = x - h.x, dz = z - h.z; const l = Math.sqrt(dx * dx + dz * dz), f = s.far && l > s.far ? s.far / l : 1; if (!(s.give && s.give.hide)) h.hide = 0; if (s.aim && l > .05) { h.fx = dx / l; h.fz = dz / l; } h.mana -= s.mana; h.cds[k] = w.tick + sec(s.cd); h.act = { k, at: w.tick, x: h.x + dx * f, z: h.z + dz * f, hit: w.tick + sec(s.as === "dash" || s.as === "blink" ? .1 : .32), end: w.tick + sec(.62), n }; h.wind = 0; h.last = w.tick; w.events.push({ t: "cast", id: h.id, k }); return true;
  }
  const swapWith = (w, h, x, z) => { let best = null, d = 9; for (const e of w.heroes) if (e !== h && !e.dead && far(h, e) < h.K.skills[KEYS.find(k => h.K.skills[k].as === "swap")].far + 1 && spots(w, h.p, e)) { const q = sq(e.x - x) + sq(e.z - z); if (q < d) { d = q; best = e; } } return best; };
  const slow = (w, e, by, s) => { if (moves(e)) { e.slowBy = e.slow > w.tick ? Math.min(e.slowBy, by) : by; e.slow = Math.max(e.slow, w.tick + sec(s)); } };
  /** Moves someone `m` metres along (x, z), quickly. */
  const shove = (e, x, z, m, s = .3) => { const l = Math.sqrt(x * x + z * z); if (l < .01 || !moves(e)) return; e.push = sec(s); e.px = x / l * m / s; e.pz = z / l * m / s; e.rush = null; };
  /** Everything an ability does to one enemy. (cx, cz): where a push starts from; (dx, dz): the way it blows, if it has one. */
  function hurt(w, h, e, q, n, cx, cz, dx, dz) {
    let dealt = 0; if (q.dmg) dealt = harm(w, h, e, at(q.dmg, n), "spell"); if (q.leech && h.hp > 0) mend(w, h, h, dealt * q.leech); if (!alive(e) || !moves(e) || safe(w, e)) return;
    if (q.slow) slow(w, e, q.slow[0], at(q.slow[1], n)); if (q.weak) { e.weak = w.tick + sec(q.weak[1]); e.weakBy = 1 - at(q.weak[0], n); } if (q.crack) { e.crack = w.tick + sec(q.crack[1]); e.crackBy = at(q.crack[0], n); } if (q.burn) { e.burn = w.tick + sec(q.burn[1]); e.burnBy = at(q.burn[0], n); e.burnOf = h.id; } if (q.hush) e.hush = w.tick + sec(at(q.hush, n));
    if (q.root) { e.root = Math.max(e.root, w.tick + sec(at(q.root, n))); if (e.act && e.act.k === "home") e.act = null; } if (q.stun) { e.stun = Math.max(e.stun, w.tick + sec(at(q.stun, n))); e.act = null; e.wind = 0; } if (q.taunt) { e.taunt = w.tick + sec(at(q.taunt, n)); e.tauntBy = h.id; e.act = null; }
    if (q.push) { let x = dx, z = dz, m = q.push; if (x == null) { x = e.x - cx; z = e.z - cz; if (m < 0) { x = -x; z = -z; m = Math.min(-m, Math.max(0, Math.sqrt(x * x + z * z) - 1)); } } shove(e, x, z, m); }
  }
  function mend(w, by, e, n) { const m = Math.max(0, Math.min(e.max - e.hp, n)); e.hp += m; if (n >= 1) w.events.push({ t: "heal", id: e.id, by: by.id, n: Math.round(m) }); }
  /** What an ability gives to one of your own. */
  function give(w, h, e, q, n) {
    if (q.shield) { e.shield = at(q.shield, n); e.shieldT = w.tick + sec(5); } if (q.heal) mend(w, h, e, at(q.heal, n)); if (q.regen) { e.hot = w.tick + sec(q.regen[1]); e.hotBy = at(q.regen[0], n); } if (q.nodie) e.nodie = w.tick + sec(at(q.nodie, n)); if (q.rage) e.rage = w.tick + sec(at(q.rage, n)); if (q.quick) e.quick = w.tick + sec(at(q.quick, n));
    if (q.swift) { e.swift = w.tick + sec(at(q.swift[1], n)); e.swiftBy = q.swift[0]; } if (q.armour) { e.hard = w.tick + sec(q.armour[1]); e.hardBy = at(q.armour[0], n); } if (q.thorns) { e.thorns = w.tick + sec(q.thorns[1]); e.thornsBy = at(q.thorns[0], n); } if (q.clean) e.slow = e.root = e.weak = e.burn = e.crack = e.hush = 0; if (q.cost) e.hp = Math.max(1, e.hp - e.max * q.cost);
    if (q.hide && e.k === "hero") { e.hide = w.tick + sec(at(q.hide, n)); e.edge = q.edge ? at(q.edge, n) : 0; for (const t of w.list) if (t.tg === e.id) t.tg = 0; }
  }
  function land(w, h) {
    const { k, n } = h.act, s = h.K.skills[k], foe = e => foes(h, e) && !(s.only === "hero" && e.k !== "hero"), spot = { x: h.act.x, z: h.act.z }, H = s.hurt; w.events.push({ t: "skill", id: h.id, k, x: h.x, z: h.z, fx: h.fx, fz: h.fz, X: spot.x, Z: spot.z }); const told = w.events[w.events.length - 1], own = { p: h.p, from: h.id, hero: h.hero, k, n };
    if (s.as === "ring") for (const e of around(w, h, s.r, foe)) hurt(w, h, e, H, n, h.x, h.z);
    if (s.as === "cone") for (const e of around(w, h, s.r, q => foe(q) && inFront(h, q, h.fx, h.fz, s.r, s.wide))) hurt(w, h, e, H, n, h.x, h.z, h.fx, h.fz);
    if (s.as === "zone") { const c = s.follow ? h : spot, wait = s.fly ? Math.max(.1, far(h, spot) / s.fly) : s.trap ? .8 : s.delay || (s.follow ? .05 : .3); w.zones.push({ id: w.id++, ...own, x: c.x, z: c.z, x0: h.x + h.fx, z0: h.z + h.fz, t0: w.tick, r: s.r, at: w.tick + Math.max(2, Math.round(wait * TICKS)), times: s.times || 1, gap: sec(s.gap || 0), on: s.follow ? h.id : 0, ahead: s.ahead || 0, till: s.trap ? w.tick + sec(s.trap) : 0 }); if (s.lamp) add(w, { k: "lamp", p: h.p, x: c.x, z: c.z, s: 0, hp: 1, max: 1, K: null, fx: 0, fz: 1, see: 8, till: w.tick + sec(s.times * s.gap + 1) }); }
    if (s.as === "bolt") for (let i = 0, m = s.fan || 1; i < m; i++) { const a = (i - (m - 1) / 2) * .2, c = 1 - a * a / 2, l = Math.sqrt(c * c + a * a), dx = (h.fx * c - h.fz * a) / l, dz = (h.fz * c + h.fx * a) / l; w.bolts.push({ id: w.id++, ...own, x: h.x + dx, z: h.z + dz, dx, dz, left: s.r, long: s.r, v: s.v, r: s.width || .55, first: !!s.first, back: !!s.back, hit: new Set() }); }
    if (s.as === "dash") { const d = s.away ? -1 : 1, t = s.r > 9 ? .7 : s.r > 7 ? .42 : .3; if (s.burst) for (const e of around(w, h, s.burst, foe)) hurt(w, h, e, H, n, h.x, h.z); h.push = sec(t); h.px = h.fx * d * s.r / t; h.pz = h.fz * d * s.r / t; h.rush = H && !s.burst ? { s, n, hit: new Set() } : null; }
    if (s.as === "blink") { w.events.push({ t: "blink", id: h.id, x: h.x, z: h.z }); h.x = spot.x; h.z = spot.z; keepIn(w, h); for (const e of around(w, h, s.r, foe)) hurt(w, h, e, H, n, h.x, h.z); told.X = h.x; told.Z = h.z; }
    if (s.as === "chain") {
      let c = null, d = 1e9; for (const e of around(w, h, s.far, foe)) { if (e.k !== "hero" && e.k !== "guard" || e.hide > w.tick) continue; const q = sq(e.x - spot.x) + sq(e.z - spot.z) - (e.k === "hero" ? 6 : 0); if (q < d) { d = q; c = e; } } const line = [[h.x, h.z]], done = new Set(); if (!c) return again(w, h, k, s, told);
      for (let i = 0; i < s.jumps && c; i++) { done.add(c.id); line.push([c.x, c.z]); const from = { x: c.x, z: c.z }; hurt(w, h, c, H, i ? Math.max(0, n) : n, h.x, h.z); if (s.carry) { h.x = c.x + h.fx * 1.4; h.z = c.z + h.fz * 1.4; keepIn(w, h); } c = null; d = s.r; for (const e of w.list) if (alive(e) && moves(e) && foe(e) && !done.has(e.id) && !(e.hide > w.tick)) { const q = far(e, from); if (q < d) { d = q; c = e; } } } w.events.push({ t: "chain", id: h.id, k, p: h.p, line });
    }
    if (s.as === "finish") {
      let t = null; for (const e of around(w, h, s.r, q => foes(h, q) && q.k === "hero" && !(q.hide > w.tick))) if (!t || e.hp / e.max < t.hp / t.max) t = e; if (!t) return again(w, h, k, s, told); const d = far(h, t) || 1, r = size(t) + size(h) + .3; h.fx = (t.x - h.x) / d; h.fz = (t.z - h.z) / d; told.X = t.x; told.Z = t.z;
      if (s.behind) { w.events.push({ t: "blink", id: h.id, x: h.x, z: h.z }); h.x = t.x + h.fx * r; h.z = t.z + h.fz * r; h.fx = -h.fx; h.fz = -h.fz; keepIn(w, h); } hurt(w, h, t, { ...H, dmg: at(H.dmg, n) * (2 - t.hp / t.max) }, n, h.x, h.z);
    }
    if (s.as === "swap") { const e = swapWith(w, h, spot.x, spot.z); if (!e) return again(w, h, k, s, told); const { x, z } = h; w.events.push({ t: "blink", id: h.id, x, z }, { t: "blink", id: e.id, x: e.x, z: e.z }); h.x = e.x; h.z = e.z; e.x = x; e.z = z; e.push = 0; if (e.act && e.act.k === "home") e.act = null; if (foes(h, e)) hurt(w, h, e, H, n, h.x, h.z); told.X = h.x; told.Z = h.z; }
    if (s.as === "rewind") { const q = h.was4[0]; if (q) { w.events.push({ t: "blink", id: h.id, x: h.x, z: h.z }); h.x = q[0]; h.z = q[1]; if (q[2] > h.hp) mend(w, h, h, q[2] - h.hp); h.slow = h.root = h.burn = 0; told.X = h.x; told.Z = h.z; } }
    if (s.as === "call") for (let i = 0; i < s.n; i++) { const a = i - (s.n - 1) / 2, K = { ...GUARD, atk: at(s.atk, n), speed: 5, r: s.twin ? size(h) : GUARD.r, reach: s.twin ? 2 : GUARD.reach }, e = add(w, { k: "guard", pet: h.id, twin: s.twin ? h.hero : "", p: h.p, x: h.x - h.fz * a * 1.7 + h.fx * 1.2, z: h.z + h.fx * a * 1.7 + h.fz * 1.2, lane: 0, K, hp: at(s.hp, n), max: at(s.hp, n), fx: h.fx, fz: h.fz, till: w.tick + sec(at(s.secs, n)) }); keepIn(w, e); w.events.push({ t: "call", id: e.id, by: h.id }); }
    if (s.give) for (const e of s.to === "allies" ? around(w, h, s.r, e => e.p === h.p && moves(e)) : [h]) give(w, h, e, s.give, n);
  }
  /** Nobody was there: the ability is ready again soon. */
  function again(w, h, k, s, told) { h.cds[k] = w.tick + sec(2); h.mana += s.mana; told.none = true; }

  // ---------- orders
  function obey(w, h, c) {
    if (!h || h.dead || w.over >= 0) return; const stop = () => { if (h.act && h.act.k === "home") h.act = null; h.tg = 0; };
    if (c.t === "go" || c.t === "amove") { stop(); h.wind = 0; const [x, z] = Map_.stand(c.x, c.z); h.order = { t: c.t, x, z }; } else if (c.t === "hit") { const e = w.by.get(c.id); if (alive(e) && foes(h, e) && solid(e)) { stop(); h.order = { t: "hit", id: e.id }; } } else if (c.t === "light") { const e = w.by.get(c.id); if (e && e.k === "post" && e.p !== h.p) { stop(); h.order = { t: "light", id: e.id }; } }
    else if (c.t === "stop") { stop(); h.order = { t: "stop" }; } else if (c.t === "cast" && KEYS.includes(c.k)) cast(w, h, c.k, c.x, c.z); else if (c.t === "home") { if (!h.act && h.stun <= w.tick) { h.order = { t: "stop" }; h.tg = 0; h.act = { k: "home", at: w.tick, end: w.tick + sec(4.5) }; w.events.push({ t: "home", id: h.id }); } }
    else if (c.t === "buy") { const i = ITEMS.findIndex(q => q.id === c.id); if (i >= 0 && h.gold >= ITEMS[i].cost && h.items.length < MOST && atHome(h)) { h.gold -= ITEMS[i].cost; h.items.push(i); stats(h); w.events.push({ t: "buy", id: h.id }); } }
  }

  // ---------- moving
  function walk(w, e, x, z, stop) {
    let gx = x, gz = z; const d0 = Math.sqrt(sq(x - e.x) + sq(z - e.z)); if (d0 <= stop) return true;
    if (e.k === "hero" && d0 > 3) { let q = e.way; if (!q || w.tick >= q.t || Math.abs(q.X - x) + Math.abs(q.Z - z) > 2.5 || sq(q.x - e.x) + sq(q.z - e.z) < 1) { const [a, b] = Map_.route(e.x, e.z, x, z); q = e.way = { X: x, Z: z, x: a, z: b, t: w.tick + 8, on: a === x && b === z }; } if (!q.on) { gx = q.x; gz = q.z; } }
    let dx = gx - e.x, dz = gz - e.z, d = Math.sqrt(dx * dx + dz * dz) || 1; dx /= d; dz /= d;
    for (const q of w.solid) { if (q === e || q.dead) continue; const ox = q.x - e.x, oz = q.z - e.z, r = size(q) + size(e) + .5, on = ox * dx + oz * dz; if (on < 0 || on > r + 2.6 || on > d) continue; const side = ox * dz - oz * dx; if (Math.abs(side) < r) { const s = side > 0 ? 1 : -1, k = 1.25 * (1 - on / (r + 2.6)); dx -= dz * s * k; dz += dx * s * k; const l = Math.sqrt(dx * dx + dz * dz) || 1; dx /= l; dz /= l; } }
    const v = e.speedNow / TICKS, m = Math.min(v, d0 - stop + .01); e.x += dx * m; e.z += dz * m; e.fx = dx; e.fz = dz; e.moving = true; return false;
  }
  function keepIn(w, e) { [e.x, e.z] = Map_.stand(e.x, e.z); for (const q of w.solid) { if (q.dead) continue; const r = size(q) + size(e), x = e.x - q.x, z = e.z - q.z, d = Math.sqrt(x * x + z * z); if (d < r && d > .001) { e.x = q.x + x / d * r; e.z = q.z + z / d * r; } } }

  // ---------- fighting
  function strike(w, e, t) {
    const reach = e.K.reach + size(t) + (e.k === "shrine" ? 0 : size(e) * .4), d = far(e, t); if (d > reach) { if (e.k !== "shrine") walk(w, e, t.x, t.z, reach - .15); return; }
    e.fx = (t.x - e.x) / (d || 1); e.fz = (t.z - e.z) / (d || 1); if (e.cd > w.tick || e.wind) return; const every = e.K.every / (e.haste || 1) / (e.rage > w.tick ? 1.5 : 1) / (e.quick > w.tick ? 1.45 : 1); e.cd = w.tick + sec(every); e.wind = w.tick + sec(e.k === "shrine" ? .1 : every * .3); e.on = t.id; w.events.push({ t: "swing", id: e.id });
  }
  function blow(w, e) {
    e.wind = 0; const t = w.by.get(e.on); if (!alive(t)) return; const atk = e.k === "hero" ? e.atk : e.K.atk;
    if (e.k === "shrine") { w.shots.push({ id: w.id++, p: e.p, from: e.id, to: t.id, x: e.x, z: e.z, y: 6, v: 15, dmg: t.k === "hero" ? atk * (1 + .22 * (e.heat = e.heatOn === t.id ? Math.min(5, (e.heat || 0) + 1) : 0)) : atk * 1.15 }); e.heatOn = t.id; return; }
    if (e.K.shot) { if (e.hide > w.tick) e.hide = 0; w.shots.push({ id: w.id++, p: e.p, from: e.id, to: t.id, x: e.x + e.fx, z: e.z + e.fz, y: 2.2, v: e.K.shot.v, look: e.K.shot.look, hero: e.hero, slows: e.slows, how: "blow", dmg: atk * (.94 + rnd(w) * .12) }); return; }
    if (far(e, t) > e.K.reach + size(t) + 1.4) return; if (e.hide > w.tick) { e.hide = 0; if (e.edge) harm(w, e, t, e.edge, "spell"); if (!alive(t)) return; } harm(w, e, t, atk * (.94 + rnd(w) * .12) * (e.k === "guard" && t.k !== "guard" ? t.k === "hero" ? .7 : 1.5 : 1), "blow"); if (e.slows) slow(w, t, .75, 1.2);
  }
  function pick(w, e, r) {   // who a guard or a shrine goes for: guards first, then heroes, then walls; a shrine defends its hero
    let best = null, val = 1e9; if (e.k === "shrine") for (const h of w.heroes) if (!h.dead && h.p !== e.p && !(h.hide > w.tick) && far(e, h) < r && w.heroes.some(q => q.p === e.p && q.hurt.get(h.id) > w.tick - sec(2) && far(e, q) < r + 3)) return h;
    for (const t of w.list) { if (!alive(t) || !solid(t) || !foes(e, t) || t.hide > w.tick || safe(w, t)) continue; const d = far(e, t) - size(t); if (d > r) continue; const v = d + (t.k === "guard" ? 0 : t.k === "hero" ? 3 : 1); if (v < val) { val = v; best = t; } } return best;
  }
  function heroAct(w, h) {
    if (h.act) { if (h.act.k === "home") { if (w.tick >= h.act.end) { const [x, z] = home(h.p); w.events.push({ t: "blink", id: h.id, x: h.x, z: h.z }); h.x = x; h.z = z; h.act = null; } return; } if (w.tick === h.act.hit) land(w, h); if (w.tick >= h.act.end) h.act = null; return; }
    if (h.taunt > w.tick) { const t = w.by.get(h.tauntBy); if (alive(t)) { if (h.wind) { if (w.tick >= h.wind) blow(w, h); return; } return strike(w, h, t); } } const o = h.order; if (h.wind) { if (w.tick >= h.wind) blow(w, h); return; } if (!o || o.t === "stop") { const t = w.by.get(h.tg); if (o && o.t === "stop" && !h.tg) return; if (alive(t) && far(h, t) < h.K.reach + 4.6 && spots(w, h.p, t)) return strike(w, h, t); h.tg = 0; if (w.tick % 5 === 0 && !(h.hide > w.tick)) { const n = pick(w, h, Math.max(5, h.K.reach)); if (n) h.tg = n.id; } return; }
    if (o.t === "go") { if (walk(w, h, o.x, o.z, .12) || stuck(w, h)) h.order = null; return; } if (o.t === "hit") { const t = w.by.get(o.id); if (!alive(t) || !spots(w, h.p, t)) { h.order = null; return; } h.tg = t.id; return strike(w, h, t); }
    if (o.t === "light") { const t = w.by.get(o.id); if (!t || t.p === h.p) { h.order = null; return; } if (!walk(w, h, t.x, t.z, 1.7)) { o.n = 0; return; } h.fx = (t.x - h.x) / 1.7; h.fz = (t.z - h.z) / 1.7; if (++o.n >= sec(2)) { t.p = h.p; h.order = null; gain(w, h, 45, 60); w.events.push({ t: "light", id: t.id, by: h.id }); } return; }
    if (o.t === "amove") { let t = w.by.get(h.tg); if (!alive(t) || far(h, t) > h.K.reach + 5 || !spots(w, h.p, t)) { t = pick(w, h, Math.max(6, h.K.reach + 1)); h.tg = t ? t.id : 0; } if (t) return strike(w, h, t); if (walk(w, h, o.x, o.z, .3) || stuck(w, h)) h.order = null; }
  }
  const stuck = (w, h) => { if (w.tick % 10 || h.root > w.tick) return false; const s = h.was && Math.abs(h.was[0] - h.x) + Math.abs(h.was[1] - h.z) < .15; h.was = [h.x, h.z]; return s; };

  /** One step. orders: [[player, order]]. Returns what happened, for the picture and the sound. */
  function tick(w, orders, think) {
    w.tick++; w.events = []; w.solid = w.walls; if (w.over >= 0) return w.events;
    for (const [i, c] of orders || []) if (c.t === "left") { if (w.heroes[i]) w.heroes[i].bot = "medium"; } else obey(w, w.heroes[i], c); const turn = l => w.tick % 2 ? l : [...l].reverse(); if (think) for (const h of turn(w.heroes)) if (h.bot) for (const c of think(w, h) || []) obey(w, h, c);
    if (w.tick % WAVE === sec(4)) for (const l of w.lanes) for (let i = 0; i < 4; i++) for (const p of w.tick / WAVE & 1 ? [1, 0] : [0, 1]) { const q = Map_.at(l, 12 - i * 1.3, (i % 2 ? 1 : -1) * .9), [x, z] = p ? [q[1], q[0]] : q, up = 1 + Math.min(1.2, w.tick / sec(900)); add(w, { k: "guard", p, x, z, lane: l, K: GUARD, hp: GUARD.hp * up, max: GUARD.hp * up, fx: p ? -1 : 1, fz: 0 }); }
    if (w.tick === BURN) w.events.push({ t: "burn" }); if (w.tick >= BURN && w.tick % TICKS === 0) for (const e of turn(w.list)) if ((e.k === "shrine" || e.k === "keep") && !e.dead) { e.hp -= e.max * .004; if (e.hp <= 0) fall(w, e, null); if (w.over >= 0) return w.events; }
    for (const e of turn(w.list)) {   // neither side always goes first
      if (e.k === "post" || e.k === "lamp") { if (e.till && w.tick >= e.till && !e.dead) { e.dead = w.tick; e.hp = 0; } continue; } if (e.dead) { if (e.k === "hero" && w.tick >= e.back) { spawn(e, e.who); w.events.push({ t: "back", id: e.id }); } continue; }
      e.moving = false; e.armourNow = e.k === "hero" ? e.armour : e.K.armour; e.speedNow = (e.K.speed || 0) * (e.root > w.tick ? 0 : e.slow > w.tick ? e.slowBy : 1) * (e.hide > w.tick ? 1.2 : 1) * (e.swift > w.tick ? e.swiftBy : 1);
      if (e.k === "hero") { const rest = atHome(e); e.gold += 1.6 / TICKS; e.hp = Math.min(e.max, e.hp + (rest ? e.max * .12 : e.hpRe * (w.tick - e.last > sec(6) ? 2.5 : 1)) / TICKS); e.mana = Math.min(e.maxMana, e.mana + (rest ? e.maxMana * .12 : e.manaRe) / TICKS); }
      if (e.till && w.tick >= e.till) { e.dead = w.tick; e.hp = 0; w.events.push({ t: "fade", id: e.id }); continue; } if (e.k === "hero" && w.tick % 10 === 0) { e.was4.push([e.x, e.z, e.hp]); if (e.was4.length > 8) e.was4.shift(); }
      if (w.tick % 10 === 0) { if (e.burn > w.tick) harm(w, w.by.get(e.burnOf), e, e.burnBy / 2, "burn"); if (e.dead) continue; if (e.hot > w.tick) mend(w, e, e, e.hotBy / 2); }
      if (e.push > 0) { e.push--; e.x += e.px / TICKS; e.z += e.pz / TICKS; if (e.rush) { const u = e.rush; for (const q of around(w, e, 1.3, t => foes(e, t) && !u.hit.has(t.id))) { u.hit.add(q.id); hurt(w, e, q, u.s.hurt, u.n, e.x, e.z, u.s.r > 9 ? q.x - e.x || 1 : null, q.z - e.z); if (u.s.stop && q.k === "hero") { e.push = 0; break; } } if (!e.push) e.rush = null; } keepIn(w, e); if (e.act && w.tick >= e.act.end) e.act = null; continue; }
      if (e.stun > w.tick) continue;
      if (e.k === "hero") heroAct(w, e);
      else if (e.k === "guard" || e.k === "shrine") { if (e.wind) { if (w.tick >= e.wind) blow(w, e); continue; } let t = w.by.get(e.tg); if (!alive(t) || t.hide > w.tick || (w.tick + e.id) % 12 === 0) { t = pick(w, e, e.k === "shrine" ? SHRINE.reach : 6); e.tg = t ? t.id : 0; } if (e.taunt > w.tick && alive(w.by.get(e.tauntBy))) t = w.by.get(e.tauntBy); if (t) strike(w, e, t); else if (e.pet) { const o = w.by.get(e.pet); if (alive(o) && far(e, o) > 2.6) walk(w, e, o.x, o.z, 2.2); } else if (e.k === "guard") { const s = Map_.near(e.x, e.z, e.lane).s, [x, z] = Map_.at(e.lane, s + (e.p ? -5 : 5), (e.id % 3 - 1) * 1.3); walk(w, e, x, z, .2); } }
      if (w.over >= 0) return w.events;
    }
    const m = w.list.filter(e => !e.dead && (e.k === "hero" || e.k === "guard")); for (let i = 0; i < m.length; i++) for (let j = i + 1; j < m.length; j++) { const a = m[i], b = m[j], r = size(a) + size(b), x = b.x - a.x, z = b.z - a.z, d2 = x * x + z * z; if (d2 >= r * r || d2 < 1e-6) continue; const d = Math.sqrt(d2), k = (r - d) / d * .3, wa = a.k === "hero" && b.k === "guard" ? .25 : a.k === "guard" && b.k === "hero" ? .75 : .5; a.x -= x * k * wa * 2; a.z -= z * k * wa * 2; b.x += x * k * (1 - wa) * 2; b.z += z * k * (1 - wa) * 2; } for (const e of m) keepIn(w, e);
    for (const s of w.shots) { const t = w.by.get(s.to); if (!alive(t)) { s.gone = true; continue; } const x = t.x - s.x, z = t.z - s.z, d = Math.sqrt(x * x + z * z), v = s.v / TICKS; s.y += (1.4 - s.y) * Math.min(1, v / Math.max(d, .01)); if (d <= v + .3) { s.gone = true; if (!s.look) w.events.push({ t: "burst", p: s.p, x: t.x, z: t.z }); harm(w, w.by.get(s.from), t, s.dmg, s.how || "shot"); if (s.slows && alive(t)) slow(w, t, .75, 1.2); } else { s.x += x / d * v; s.z += z / d * v; } } w.shots = w.shots.filter(s => !s.gone);
    // what flies straight, and what falls on a place
    for (const b of w.bolts) for (let i = 0; i < 2 && !b.gone; i++) {
      const v = b.v / TICKS / 2, h = w.by.get(b.from), s = HEROES[b.hero].skills[b.k]; if (b.home) { const x = h.x - b.x, z = h.z - b.z, d = Math.sqrt(x * x + z * z); if (d < 1 || h.dead) { b.gone = true; break; } b.dx = x / d; b.dz = z / d; } b.x += b.dx * v; b.z += b.dz * v; b.left -= v;
      for (const e of w.list) { if (!alive(e) || !solid(e) || !foes(b, e) || b.hit.has(e.id) || far(b, e) > b.r + size(e)) continue; if (b.first && !moves(e)) continue; b.hit.add(e.id); let q = s.hurt; if (s.grow) q = { ...q, stun: q.stun + s.grow * (1 - Math.max(0, b.left) / b.long) }; hurt(w, h, e, q, b.n, b.x, b.z, b.dx, b.dz); if (b.first) { w.events.push({ t: "pin", x: e.x, z: e.z, p: b.p, hero: b.hero, k: b.k }); if (s.hook && alive(e)) { const d = far(h, e) - 1.7; if (d > .3) shove(e, h.x - e.x, h.z - e.z, d, Math.max(.15, d / 20)); e.stun = Math.max(e.stun, w.tick + sec(.45)); } b.gone = true; break; } }
      if (b.left <= 0) { if (b.back && !b.home) { b.home = true; b.hit = new Set(); b.left = 60; } else b.gone = true; } }
    w.bolts = w.bolts.filter(b => !b.gone);
    for (const q of w.zones) {
      const h = w.by.get(q.from), s = HEROES[q.hero].skills[q.k]; if (q.on) { if (h.dead) { q.times = 0; continue; } q.x = h.x + h.fx * q.ahead; q.z = h.z + h.fz * q.ahead; } if (w.tick < q.at) continue; const inside = e => alive(e) && solid(e) && far(q, e) < q.r + size(e);
      if (q.till) { if (w.tick >= q.till) { q.times = 0; continue; } if (!w.list.some(e => moves(e) && foes(q, e) && far(q, e) < 1.1 + size(e) && alive(e))) continue; }
      w.events.push({ t: "zone", hero: q.hero, k: q.k, p: q.p, x: q.x, z: q.z, r: q.r, left: q.times - 1 }); for (const e of w.list) if (inside(e)) { if (s.hurt && foes(q, e)) hurt(w, h, e, s.hurt, q.n, q.x, q.z); if (s.mend && e.p === q.p && moves(e)) mend(w, h, e, at(s.mend, q.n)); } q.times--; q.at = w.tick + q.gap; }
    w.zones = w.zones.filter(q => q.times > 0);
    const old = e => e.dead && (e.k === "guard" && w.tick - e.dead > (e.pet ? 2 : sec(4)) || e.k === "lamp"); if (w.list.some(old)) w.list = w.list.filter(e => { const out = old(e); if (out) w.by.delete(e.id); return !out; });
    return w.events;
  }
  /** A number that differs as soon as two PCs' battles do. */
  function sum(w) { let h = w.tick; for (const e of [...w.list, ...w.bolts.map(b => ({ x: b.x, z: b.z, hp: b.left }))]) for (const v of [e.x, e.z, e.hp]) h = Math.imul(h ^ Math.round(v * 1000), 0x01000193) >>> 0; return h; }
  return { TICKS, TOP, SEE, KEYS, HEROES, ITEMS, MOST, XP, WAVE, create, tick, sees, spots, safe, rank, atHome, far, sum, sec, size };
});
