// Lanternfall's battle, without the page. It moves only by ticks and orders, and uses nothing that differs between PCs
// (no clock, no Math.random, no sin or cos), so in a live match every PC can play the same battle from the same orders.
// Loaded by index.html (window.LanternSim, after map.js) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(require("./map.js")); else root.LanternSim = make(root.LanternMap); })(typeof self !== "undefined" ? self : this, function (Map_) {
  const TICKS = 20, sec = s => Math.round(s * TICKS), TOP = 10, WAVE = sec(26), LATE = sec(960), BURN = sec(1800), KEYS = ["q", "w", "e", "r"];
  const HEROES = {
    warden: { name: "Brannoch", title: "The Bell-Warden", role: "Guardian", hp: 640, hpUp: 78, mana: 300, manaUp: 34, atk: 54, atkUp: 5, armour: 6, armourUp: 1.1, speed: 4.6, reach: 2.1, every: 1.55, hpRe: 2.6, manaRe: 1.9, r: .75,
      about: "Stands in front, holds the lane, and rings enemies to a stop.",
      skills: { q: { name: "Toll", mana: 80, cd: 9, r: 4.8, dmg: [90, 145, 200, 255], text: "A ring of sound hurts and slows everyone near you" }, w: { name: "Bulwark", mana: 70, cd: 14, r: 5.5, shield: [110, 170, 230, 290], text: "A shield for you and the allies beside you" }, e: { name: "Bell Swing", mana: 90, cd: 12, r: 3.6, dmg: [80, 130, 180, 230], aim: true, text: "Knocks the enemies in front of you back and stuns them" }, r: { name: "Last Bell", mana: 140, cd: 80, r: 9, secs: [3, 4, 5], text: "For a few seconds nobody near you on your team can die" } } },
    horn: { name: "Gravehorn", title: "The Horned Hunger", role: "Brawler", hp: 610, hpUp: 74, mana: 260, manaUp: 28, atk: 62, atkUp: 6.2, armour: 4, armourUp: .9, speed: 4.75, reach: 2.4, every: 1.6, hpRe: 2.9, manaRe: 1.6, r: .85,
      about: "Charges in, sweeps a whole crowd, and heals on every blow.",
      skills: { q: { name: "Cleave", mana: 70, cd: 7, r: 4.2, dmg: [95, 150, 205, 260], aim: true, text: "A wide sweep of the axe through everyone in front" }, w: { name: "Charge", mana: 80, cd: 13, r: 8, dmg: [60, 95, 130, 165], aim: true, fast: true, text: "Rush forward and slow the enemies you hit" }, e: { name: "Dread Roar", mana: 70, cd: 15, r: 5, cut: [.2, .28, .36, .44], text: "Enemies near you hit weaker and walk slower" }, r: { name: "Grave Hunger", mana: 120, cd: 75, r: 0, secs: [7, 9, 11], text: "Strike faster and heal from every blow" } } },
    wick: { name: "Wick", title: "The Lamplighter", role: "Mage", hp: 490, hpUp: 62, mana: 380, manaUp: 44, atk: 46, atkUp: 4, armour: 2, armourUp: .7, speed: 4.5, reach: 6.6, every: 1.6, hpRe: 1.9, manaRe: 2.6, r: .65, shot: { v: 15, look: "fire" },
      about: "Throws fire from behind the line and keeps the others standing.",
      skills: { q: { name: "Flare", mana: 75, cd: 6.5, r: 2.5, far: 8.5, dmg: [95, 150, 205, 260], aim: true, text: "Throw fire that bursts where it lands" }, w: { name: "Warm Light", mana: 85, cd: 13, r: 5.5, heal: [80, 130, 180, 230], text: "Heals you and the allies near you" }, e: { name: "Glare", mana: 80, cd: 13, r: 5.6, cut: [.2, .28, .36, .44], dmg: [50, 85, 120, 155], aim: true, text: "Blinds those in front: they hit weaker and walk slower" }, r: { name: "Small Sun", mana: 150, cd: 70, r: 4.2, far: 10, dmg: [260, 380, 500], aim: true, text: "A sun falls where you point, a moment later" } } },
    fenn: { name: "Fenn", title: "The Quiet Arrow", role: "Archer", hp: 440, hpUp: 54, mana: 270, manaUp: 30, atk: 45, atkUp: 5.2, armour: 1, armourUp: .7, speed: 4.6, reach: 6.8, every: 1.55, hpRe: 2, manaRe: 1.7, r: .65, shot: { v: 22, look: "arrow" },
      about: "Hits from far away, and is gone before they reach him.",
      skills: { q: { name: "Long Arrow", mana: 70, cd: 8, r: 13, dmg: [90, 145, 200, 255], aim: true, text: "An arrow that goes through everyone in its way" }, w: { name: "Tumble", mana: 50, cd: 11, r: 0, secs: [2.5, 3, 3.5, 4], aim: true, fast: true, text: "Roll aside, then shoot faster for a while" }, e: { name: "Pin", mana: 80, cd: 13, r: 10, dmg: [60, 95, 130, 165], aim: true, text: "Nails the first enemy it hits to the ground" }, r: { name: "Arrow Rain", mana: 140, cd: 75, r: 4.4, far: 11, dmg: [55, 80, 105], aim: true, text: "Arrows fall on a place for three seconds" } } },
    sable: { name: "Sable", title: "The Moth Knife", role: "Assassin", hp: 590, hpUp: 74, mana: 280, manaUp: 32, atk: 60, atkUp: 6.6, armour: 5, armourUp: 1, speed: 5, reach: 2, every: 1.25, hpRe: 3.2, manaRe: 1.7, r: .65,
      about: "Steps out of the dark, finishes the wounded, and steps back in.",
      skills: { q: { name: "Twin Cut", mana: 60, cd: 6, r: 3.3, dmg: [100, 155, 210, 265], aim: true, text: "Both knives, through everyone in front" }, w: { name: "Dark Step", mana: 70, cd: 12, far: 6.5, r: 1.8, dmg: [40, 70, 100, 130], aim: true, fast: true, text: "Vanish and appear where you point, cutting those there" }, e: { name: "Moth Veil", mana: 70, cd: 16, r: 0, secs: [3, 3.5, 4, 4.5], dmg: [50, 85, 120, 155], text: "Nobody sees you, and your next blow hurts more" }, r: { name: "Put Out", mana: 120, cd: 65, r: 5, dmg: [170, 260, 350], text: "Strike the weakest hero near you: harder the more hurt they are" } } },
  };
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
  function add(w, e) { Object.assign(e, { id: w.id++, cd: 0, wind: 0, slow: 0, slowBy: 1, stun: 0, shield: 0, shieldT: 0, nodie: 0, weak: 0, weakBy: 1, rage: 0, quick: 0, root: 0, hide: 0, edge: 0, push: 0, px: 0, pz: 0, dead: 0, order: null, tg: 0, moving: false, act: null }); w.list.push(e); w.by.set(e.id, e); return e; }
  function rnd(w) { w.seed = (w.seed + 0x6D2B79F5) | 0; let t = Math.imul(w.seed ^ w.seed >>> 15, w.seed | 1); t ^= t + Math.imul(t ^ t >>> 7, t | 61); return ((t ^ t >>> 14) >>> 0) / 4294967296; }
  /** A hero's numbers at their level with their items; health and mana keep their share. */
  function stats(h) {
    const K = h.K, n = h.lvl - 1, sum = k => h.items.reduce((a, i) => a + (ITEMS[i][k] || 0), 0), a = h.max ? h.hp / h.max : 1, b = h.maxMana ? h.mana / h.maxMana : 1;
    h.max = Math.round(K.hp + K.hpUp * n + sum("hp")); h.maxMana = Math.round(K.mana + K.manaUp * n); h.hp = h.max * a; h.mana = h.maxMana * b; h.atk = K.atk + K.atkUp * n + sum("atk"); h.armour = K.armour + K.armourUp * n + sum("armour"); h.haste = 1 + sum("haste"); h.see = SEE.hero + sum("see"); h.manaRe = K.manaRe + .15 * n + sum("manaRe"); h.hpRe = K.hpRe + .35 * n; h.slows = h.items.some(i => ITEMS[i].slows);
  }
  const home = Map_.home, atHome = h => { const [x, z] = home(h.p); return sq(h.x - x) + sq(h.z - z) < 64; };
  function spawn(h, i = 0) { const [x, z] = home(h.p); const q = (i % 5 - 2) * 1.35; h.x = x + q; h.z = z + q; h.way = null; h.fx = h.p ? -1 : 1; h.fz = 0; h.hp = h.max; h.mana = h.maxMana; h.dead = 0; h.order = null; h.tg = 0; h.act = null; h.push = h.stun = h.slow = h.weak = h.rage = h.quick = h.root = h.hide = h.edge = h.nodie = h.shield = h.shieldT = h.wind = 0; }

  const foes = (a, b) => b.p >= 0 && a.p !== b.p, solid = e => e.k !== "post", alive = e => e && !e.dead && (e.k === "post" || e.hp > 0), size = e => e.K ? e.K.r : .4;
  /** Whether a side sees a place: near its lit lanterns, its buildings and its people. */
  function sees(w, p, x, z) { for (const e of w.list) { if (e.p !== p || e.dead) continue; const r = e.k === "hero" ? e.see : SEE[e.k]; if (sq(e.x - x) + sq(e.z - z) < r * r) return true; } return false; }
  /** Whether a side sees someone: near its light, and not under a veil. */
  const spots = (w, p, e) => e.p === p || !(e.hide > w.tick) && sees(w, p, e.x, e.z);
  /** A keep is safe until both shrines of one lane are down; a lane's inner shrine is safe until its outer one is. */
  const safe = (w, e) => { if (e.k !== "keep" && e.k !== "shrine") return false; const up = [0, 0, 0]; let out = false; for (const q of w.walls) if (q.k === "shrine" && q.p === e.p && !q.dead) { up[q.lane]++; if (q.lane === e.lane && q.s > e.s) out = true; } return e.k === "keep" ? up.every(n => n > 0) : out; };

  function harm(w, from, to, dmg, how) {
    if (!alive(to) || to.k === "post") return 0; if (safe(w, to)) { w.events.push({ t: "safe", id: to.id }); return 0; }
    if (to.k !== "hero" && to.k !== "guard") dmg *= 1 + Math.max(0, w.tick - LATE) / sec(240);   // long matches end: walls give way
    if (from && from.weak > w.tick) dmg *= from.weakBy; dmg *= 1 - to.armourNow / (to.armourNow + 26); if (to.shieldT > w.tick && to.shield > 0) { const s = Math.min(to.shield, dmg); to.shield -= s; dmg -= s; }
    to.hp -= dmg; if (to.nodie > w.tick && to.hp < 1) to.hp = 1; to.last = w.tick; if (from && from.k === "hero") { if (to.k === "hero") to.hurt.set(from.id, w.tick); from.last = w.tick; if (from.rage > w.tick && how === "blow") from.hp = Math.min(from.max, from.hp + dmg * .45); }
    if (to.act && to.act.k === "home") to.act = null; w.events.push({ t: "hit", id: to.id, from: from ? from.id : 0, n: Math.round(dmg), how }); if (to.hp <= 0) fall(w, to, from); return dmg;
  }
  function gain(w, h, xp, gold) { h.gold += gold; h.xp += xp; while (h.lvl < TOP && h.xp >= XP[h.lvl]) { h.lvl++; stats(h); w.events.push({ t: "level", id: h.id }); } }
  function fall(w, e, by) {
    e.hp = 0; e.dead = w.tick; e.act = null; e.wind = 0; e.moving = false; const near = w.heroes.filter(h => h.p !== e.p && !h.dead && far(h, e) < 14);
    if (e.k === "guard") { near.forEach(h => gain(w, h, Math.round(62 / near.length), 0)); if (by && by.k === "hero") { gain(w, by, 0, 42); w.events.push({ t: "gold", id: e.id, to: by.id, n: 42 }); } }
    else if (e.k === "hero") {
      e.deaths++; e.back = w.tick + sec(5 + e.lvl * 2.2); w.kills[1 - e.p]++; const helped = [...e.hurt].filter(([, t]) => w.tick - t < sec(9)).map(([id]) => w.by.get(id)), k = by && by.k === "hero" ? by : helped[helped.length - 1]; if (k) { k.kills++; gain(w, k, 0, 220 + e.lvl * 15); w.events.push({ t: "gold", id: e.id, to: k.id, n: 220 + e.lvl * 15 }); } helped.forEach(h => { if (h !== k) { h.assists++; gain(w, h, 0, 90); } }); near.forEach(h => gain(w, h, Math.round((120 + e.lvl * 45) / near.length), 0)); e.hurt.clear();
      w.events.push({ t: "kill", id: e.id, by: k ? k.id : 0 });
    } else if (e.k === "shrine") { w.heroes.forEach(h => { if (h.p !== e.p) gain(w, h, 100, 160); }); w.events.push({ t: "shrine", id: e.id }); } else if (e.k === "keep") { w.over = 1 - e.p; w.events.push({ t: "over", side: w.over }); }
    if (e.k !== "hero") w.events.push({ t: "fall", id: e.id });
  }

  // ---------- abilities
  const inFront = (h, e, dx, dz, r, wide) => { const x = e.x - h.x, z = e.z - h.z, d = Math.sqrt(x * x + z * z); return d < r + size(e) && (d < 1 || (x * dx + z * dz) / d > wide); };
  const around = (w, h, r, f) => w.list.filter(e => alive(e) && solid(e) && f(e) && far(h, e) < r + size(e));
  function cast(w, h, k, x, z) {
    const s = h.K.skills[k], n = rank(h, k) - 1; if (n < 0 || h.cds[k] > w.tick || h.mana < s.mana || h.stun > w.tick || h.push > 0 || h.act && h.act.k !== "home") return false;
    let dx = x - h.x, dz = z - h.z; const l = Math.sqrt(dx * dx + dz * dz), f = s.far && l > s.far ? s.far / l : 1; if (k !== "e" || h.hero !== "sable") h.hide = 0; if (s.aim && l > .05) { h.fx = dx / l; h.fz = dz / l; } h.mana -= s.mana; h.cds[k] = w.tick + sec(s.cd); h.act = { k, at: w.tick, x: h.x + dx * f, z: h.z + dz * f, hit: w.tick + sec(s.fast ? .1 : .32), end: w.tick + sec(.62), n }; h.wind = 0; h.last = w.tick; w.events.push({ t: "cast", id: h.id, k }); return true;
  }
  const slow = (w, e, by, s) => { if (e.k === "hero" || e.k === "guard") { e.slowBy = e.slow > w.tick ? Math.min(e.slowBy, by) : by; e.slow = Math.max(e.slow, w.tick + sec(s)); } };
  function land(w, h) {
    const { k, n } = h.act, s = h.K.skills[k], foe = e => foes(h, e), ally = e => e.p === h.p && (e.k === "hero" || e.k === "guard"); w.events.push({ t: "skill", id: h.id, k, x: h.x, z: h.z, fx: h.fx, fz: h.fz, X: h.act.x, Z: h.act.z }); const told = w.events[w.events.length - 1];
    const spot = { x: h.act.x, z: h.act.z }, zone = o => w.zones.push({ id: w.id++, p: h.p, from: h.id, ...spot, x0: h.x + h.fx, z0: h.z + h.fz, t0: w.tick, r: s.r, dmg: s.dmg[n], times: 1, gap: 0, ...o }), bolt = o => w.bolts.push({ id: w.id++, p: h.p, from: h.id, x: h.x + h.fx, z: h.z + h.fz, dx: h.fx, dz: h.fz, left: s.r, dmg: s.dmg[n], hit: new Set(), ...o });
    if (h.hero === "warden") {
      if (k === "q") for (const e of around(w, h, s.r, foe)) { harm(w, h, e, s.dmg[n], "spell"); slow(w, e, .55, 2.5); }
      if (k === "w") for (const e of around(w, h, s.r, ally)) { e.shield = s.shield[n]; e.shieldT = w.tick + sec(5); }
      if (k === "e") for (const e of around(w, h, s.r, q => foe(q) && inFront(h, q, h.fx, h.fz, s.r, .2))) { harm(w, h, e, s.dmg[n], "spell"); if (e.k === "hero" || e.k === "guard") { e.stun = w.tick + sec(1.1); e.act = null; e.wind = 0; e.push = sec(.3); e.px = h.fx * 9; e.pz = h.fz * 9; } }
      if (k === "r") for (const e of around(w, h, s.r, ally)) e.nodie = w.tick + sec(s.secs[n]);
    } else if (h.hero === "wick") {
      if (k === "q") zone({ at: w.tick + Math.max(2, Math.round(far(h, spot) / 18 * TICKS)), k: "flare" });
      if (k === "w") for (const e of around(w, h, s.r, ally)) { const m = Math.min(e.max - e.hp, s.heal[n]); e.hp += m; w.events.push({ t: "heal", id: e.id, by: h.id, n: Math.round(m) }); }
      if (k === "e") for (const e of around(w, h, s.r, q => foe(q) && inFront(h, q, h.fx, h.fz, s.r, .45))) { harm(w, h, e, s.dmg[n], "spell"); e.weak = w.tick + sec(3.5); e.weakBy = 1 - s.cut[n]; slow(w, e, .6, 2.4); }
      if (k === "r") zone({ at: w.tick + sec(.95), k: "sun" });
    } else if (h.hero === "fenn") {
      if (k === "q") bolt({ v: 26, r: .55, k: "long" });
      if (k === "w") { h.push = sec(.3); h.px = h.fx * 15; h.pz = h.fz * 15; h.quick = w.tick + sec(s.secs[n]); }
      if (k === "e") bolt({ v: 24, r: .5, k: "pin", first: true });
      if (k === "r") zone({ at: w.tick + sec(.5), k: "rain", times: 7, gap: sec(.45) });
    } else if (h.hero === "sable") {
      if (k === "q") for (const e of around(w, h, s.r, q => foe(q) && inFront(h, q, h.fx, h.fz, s.r, 0))) harm(w, h, e, s.dmg[n], "spell");
      if (k === "w") { h.x = spot.x; h.z = spot.z; keepIn(w, h); for (const e of around(w, h, s.r, foe)) harm(w, h, e, s.dmg[n], "spell"); }
      if (k === "e") { h.hide = w.tick + sec(s.secs[n]); h.edge = s.dmg[n]; for (const e of w.list) if (e.tg === h.id) e.tg = 0; }
      if (k === "r") { let t = null; for (const e of around(w, h, s.r, q => foe(q) && q.k === "hero")) if (!t || e.hp / e.max < t.hp / t.max) t = e; if (t) { const d = far(h, t) || 1, r = size(t) + size(h) + .3; w.events.push({ t: "blink", id: h.id, x: h.x, z: h.z }); h.fx = (t.x - h.x) / d; h.fz = (t.z - h.z) / d; h.x = t.x + h.fx * r; h.z = t.z + h.fz * r; h.fx = -h.fx; h.fz = -h.fz; keepIn(w, h); told.X = t.x; told.Z = t.z; harm(w, h, t, s.dmg[n] * (1 + (1 - t.hp / t.max)), "spell"); } else { h.cds[k] = w.tick + sec(3); h.mana += s.mana; told.none = true; } }
    } else {
      if (k === "q") for (const e of around(w, h, s.r, q => foe(q) && inFront(h, q, h.fx, h.fz, s.r, -.25))) harm(w, h, e, s.dmg[n], "spell");
      if (k === "w") { h.push = sec(.42); h.px = h.fx * 19; h.pz = h.fz * 19; h.rush = { n, hit: new Set() }; }
      if (k === "e") for (const e of around(w, h, s.r, foe)) { e.weak = w.tick + sec(4); e.weakBy = 1 - s.cut[n]; slow(w, e, .65, 2.2); }
      if (k === "r") h.rage = w.tick + sec(s.secs[n]);
    }
  }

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
    if (e.K.shot) { w.shots.push({ id: w.id++, p: e.p, from: e.id, to: t.id, x: e.x + e.fx, z: e.z + e.fz, y: 2.2, v: e.K.shot.v, look: e.K.shot.look, slows: e.slows, how: "blow", dmg: atk * (.94 + rnd(w) * .12) }); return; }
    if (far(e, t) > e.K.reach + size(t) + 1.4) return; if (e.hide > w.tick) { e.hide = 0; harm(w, e, t, e.edge, "spell"); if (!alive(t)) return; } harm(w, e, t, atk * (.94 + rnd(w) * .12) * (e.k === "guard" && t.k !== "guard" ? t.k === "hero" ? .7 : 1.5 : 1), "blow"); if (e.slows) slow(w, t, .75, 1.2);
  }
  function pick(w, e, r) {   // who a guard or a shrine goes for: guards first, then heroes, then walls; a shrine defends its hero
    let best = null, val = 1e9; if (e.k === "shrine") for (const h of w.heroes) if (!h.dead && h.p !== e.p && !(h.hide > w.tick) && far(e, h) < r && w.heroes.some(q => q.p === e.p && q.hurt.get(h.id) > w.tick - sec(2) && far(e, q) < r + 3)) return h;
    for (const t of w.list) { if (!alive(t) || !solid(t) || !foes(e, t) || t.hide > w.tick || safe(w, t)) continue; const d = far(e, t) - size(t); if (d > r) continue; const v = d + (t.k === "guard" ? 0 : t.k === "hero" ? 3 : 1); if (v < val) { val = v; best = t; } } return best;
  }
  function heroAct(w, h) {
    if (h.act) { if (h.act.k === "home") { if (w.tick >= h.act.end) { const [x, z] = home(h.p); w.events.push({ t: "blink", id: h.id, x: h.x, z: h.z }); h.x = x; h.z = z; h.act = null; } return; } if (w.tick === h.act.hit) land(w, h); if (w.tick >= h.act.end) h.act = null; return; }
    const o = h.order; if (h.wind) { if (w.tick >= h.wind) blow(w, h); return; } if (!o || o.t === "stop") { const t = w.by.get(h.tg); if (o && o.t === "stop" && !h.tg) return; if (alive(t) && far(h, t) < h.K.reach + 4.6 && spots(w, h.p, t)) return strike(w, h, t); h.tg = 0; if (w.tick % 5 === 0 && !(h.hide > w.tick)) { const n = pick(w, h, Math.max(5, h.K.reach)); if (n) h.tg = n.id; } return; }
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
      if (e.k === "post") continue; if (e.dead) { if (e.k === "hero" && w.tick >= e.back) { spawn(e, e.who); w.events.push({ t: "back", id: e.id }); } continue; }
      e.moving = false; e.armourNow = e.k === "hero" ? e.armour : e.K.armour; e.speedNow = (e.K.speed || 0) * (e.root > w.tick ? 0 : e.slow > w.tick ? e.slowBy : 1) * (e.hide > w.tick ? 1.2 : 1);
      if (e.k === "hero") { const rest = atHome(e); e.gold += 1.6 / TICKS; e.hp = Math.min(e.max, e.hp + (rest ? e.max * .12 : e.hpRe * (w.tick - e.last > sec(6) ? 2.5 : 1)) / TICKS); e.mana = Math.min(e.maxMana, e.mana + (rest ? e.maxMana * .12 : e.manaRe) / TICKS); }
      if (e.push > 0) { e.push--; e.x += e.px / TICKS; e.z += e.pz / TICKS; if (e.rush) { for (const q of around(w, e, 1.3, t => foes(e, t) && !e.rush.hit.has(t.id))) { e.rush.hit.add(q.id); harm(w, e, q, e.K.skills.w.dmg[e.rush.n], "spell"); slow(w, q, .5, 2); } if (!e.push) e.rush = null; } keepIn(w, e); if (e.act && w.tick >= e.act.end) e.act = null; continue; }
      if (e.stun > w.tick) continue;
      if (e.k === "hero") heroAct(w, e);
      else if (e.k === "guard" || e.k === "shrine") { if (e.wind) { if (w.tick >= e.wind) blow(w, e); continue; } let t = w.by.get(e.tg); if (!alive(t) || t.hide > w.tick || (w.tick + e.id) % 12 === 0) { t = pick(w, e, e.k === "shrine" ? SHRINE.reach : 6); e.tg = t ? t.id : 0; } if (t) strike(w, e, t); else if (e.k === "guard") { const s = Map_.near(e.x, e.z, e.lane).s, [x, z] = Map_.at(e.lane, s + (e.p ? -5 : 5), (e.id % 3 - 1) * 1.3); walk(w, e, x, z, .2); } }
      if (w.over >= 0) return w.events;
    }
    const m = w.list.filter(e => !e.dead && (e.k === "hero" || e.k === "guard")); for (let i = 0; i < m.length; i++) for (let j = i + 1; j < m.length; j++) { const a = m[i], b = m[j], r = size(a) + size(b), x = b.x - a.x, z = b.z - a.z, d2 = x * x + z * z; if (d2 >= r * r || d2 < 1e-6) continue; const d = Math.sqrt(d2), k = (r - d) / d * .3, wa = a.k === "hero" && b.k === "guard" ? .25 : a.k === "guard" && b.k === "hero" ? .75 : .5; a.x -= x * k * wa * 2; a.z -= z * k * wa * 2; b.x += x * k * (1 - wa) * 2; b.z += z * k * (1 - wa) * 2; } for (const e of m) keepIn(w, e);
    for (const s of w.shots) { const t = w.by.get(s.to); if (!alive(t)) { s.gone = true; continue; } const x = t.x - s.x, z = t.z - s.z, d = Math.sqrt(x * x + z * z), v = s.v / TICKS; s.y += (1.4 - s.y) * Math.min(1, v / Math.max(d, .01)); if (d <= v + .3) { s.gone = true; if (!s.look) w.events.push({ t: "burst", p: s.p, x: t.x, z: t.z }); harm(w, w.by.get(s.from), t, s.dmg, s.how || "shot"); if (s.slows && alive(t)) slow(w, t, .75, 1.2); } else { s.x += x / d * v; s.z += z / d * v; } } w.shots = w.shots.filter(s => !s.gone);
    // what flies straight, and what falls on a place
    for (const b of w.bolts) for (let i = 0; i < 2 && !b.gone; i++) { const v = b.v / TICKS / 2; b.x += b.dx * v; b.z += b.dz * v; b.left -= v; for (const e of w.list) { if (!alive(e) || !solid(e) || !foes(b, e) || b.hit.has(e.id) || far(b, e) > b.r + size(e)) continue; b.hit.add(e.id); harm(w, w.by.get(b.from), e, b.dmg, "spell"); if (b.first) { if (e.k === "hero" || e.k === "guard") { e.root = w.tick + sec(1.6); if (e.act && e.act.k === "home") e.act = null; } w.events.push({ t: "pin", x: e.x, z: e.z, p: b.p }); b.gone = true; break; } } if (b.left <= 0) b.gone = true; } w.bolts = w.bolts.filter(b => !b.gone);
    for (const q of w.zones) if (w.tick >= q.at) { w.events.push({ t: "zone", k: q.k, p: q.p, x: q.x, z: q.z, r: q.r }); for (const e of w.list) if (alive(e) && solid(e) && foes(q, e) && far(q, e) < q.r + size(e)) { harm(w, w.by.get(q.from), e, q.dmg, "spell"); if (q.k === "rain") slow(w, e, .6, .8); } q.times--; q.at = w.tick + q.gap; } w.zones = w.zones.filter(q => q.times > 0);
    if (w.list.some(e => e.k === "guard" && e.dead && w.tick - e.dead > sec(4))) w.list = w.list.filter(e => { const out = e.k === "guard" && e.dead && w.tick - e.dead > sec(4); if (out) w.by.delete(e.id); return !out; });
    return w.events;
  }
  /** A number that differs as soon as two PCs' battles do. */
  function sum(w) { let h = w.tick; for (const e of [...w.list, ...w.bolts.map(b => ({ x: b.x, z: b.z, hp: b.left }))]) for (const v of [e.x, e.z, e.hp]) h = Math.imul(h ^ Math.round(v * 1000), 0x01000193) >>> 0; return h; }
  return { TICKS, TOP, SEE, KEYS, HEROES, ITEMS, MOST, XP, WAVE, create, tick, sees, spots, safe, rank, atHome, far, sum, sec, size };
});
