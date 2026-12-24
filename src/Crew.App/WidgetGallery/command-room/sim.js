// Command Room's battle, without the page. Ten ticks a second; the same setup and the same orders give the same battle
// on every PC (no clock, no Math.random, plain arithmetic), so players only send each other their orders.
// Loaded by index.html (window.CommandSim, after maps.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./maps.js"));
  else root.CommandSim = make(root.CommandMaps);
})(typeof self !== "undefined" ? self : this, function (Maps) {
  const N = Maps.N, TICKS = 10, NEAR = 4;
  // time in ticks, speed in tiles a second, reload in ticks. hit: damage against people, vehicles and buildings.
  const KINDS = {
    power: { name: "Power", tab: "base", w: 3, h: 2, hp: 800, cost: 300, time: 80, power: 100, sight: 5 },
    refinery: { name: "Refinery", tab: "base", w: 3, h: 3, hp: 1400, cost: 1200, time: 160, power: -30, sight: 5, needs: "power" },
    barracks: { name: "Barracks", tab: "base", w: 3, h: 2, hp: 900, cost: 500, time: 100, power: -15, sight: 5, needs: "power", makes: "troops" },
    factory: { name: "Factory", tab: "base", w: 4, h: 3, hp: 1600, cost: 1500, time: 200, power: -35, sight: 5, needs: "refinery", makes: "tanks" },
    turret: { name: "Turret", tab: "base", w: 1, h: 1, hp: 700, cost: 600, time: 100, power: -15, sight: 9, needs: "barracks", range: 7, reload: 12, hit: [30, 42, 20] },
    lab: { name: "Lab", tab: "base", w: 3, h: 3, hp: 1200, cost: 1800, time: 220, power: -50, sight: 6, needs: "factory" },
    tower: { name: "Tower", tab: "base", w: 2, h: 2, hp: 1300, cost: 1200, time: 160, power: -30, sight: 11, needs: "lab", range: 9, reload: 22, hit: [55, 95, 40] },
    hq: { name: "HQ", tab: "base", w: 4, h: 4, hp: 3000, cost: 3000, time: 400, power: 20, sight: 9, needs: "factory" },
    rifle: { name: "Rifleman", tab: "troops", hp: 90, cost: 100, time: 35, speed: 1.6, sight: 7, r: .22, range: 4.5, reload: 5, hit: [9, 1.1, 1.6] },
    grenadier: { name: "Grenadier", tab: "troops", hp: 90, cost: 200, time: 50, speed: 1.5, sight: 7, r: .22, range: 5, reload: 18, hit: [26, 14, 26], blast: .9 },
    rocket: { name: "Rocket", tab: "troops", hp: 80, cost: 250, time: 60, speed: 1.35, sight: 7, r: .22, range: 6, reload: 20, hit: [14, 52, 40] },
    burner: { name: "Burner", tab: "troops", nation: "north", hp: 150, cost: 300, time: 60, speed: 1.5, sight: 7, r: .22, range: 2.7, reload: 3, hit: [9, 3.6, 9], blast: .7 },
    sapper: { name: "Sapper", tab: "troops", nation: "solvane", hp: 90, cost: 400, time: 70, speed: 2.3, sight: 7, r: .22, bomb: 900 },
    ranger: { name: "Ranger", tab: "troops", nation: "verdania", hp: 75, cost: 500, time: 90, speed: 1.5, sight: 10, r: .22, range: 8.5, reload: 26, hit: [95, 10, 5] },
    shock: { name: "Shock trooper", tab: "troops", nation: "kestrel", hp: 110, cost: 400, time: 70, speed: 1.4, sight: 7, r: .22, range: 4.6, reload: 18, hit: [26, 58, 28] },
    medic: { name: "Medic", tab: "troops", hp: 80, cost: 300, time: 60, speed: 1.6, sight: 6, r: .22, heals: 3.5 },
    engineer: { name: "Engineer", tab: "troops", hp: 60, cost: 500, time: 80, speed: 1.6, sight: 6, r: .22 },
    scout: { name: "Scout", tab: "tanks", hp: 170, cost: 400, time: 60, speed: 3.6, sight: 11, r: .36, tank: true, range: 4.5, reload: 5, hit: [10, 3.2, 2] },
    light: { name: "Light tank", tab: "tanks", hp: 320, cost: 700, time: 100, speed: 2.7, sight: 7, r: .45, tank: true, range: 5, reload: 14, hit: [45, 34, 24] },
    heavy: { name: "Heavy tank", tab: "tanks", hp: 640, cost: 1200, time: 160, speed: 1.8, sight: 7, r: .5, tank: true, range: 5.5, reload: 17, hit: [60, 60, 45] },
    artillery: { name: "Artillery", tab: "tanks", hp: 200, cost: 1000, time: 150, speed: 1.5, sight: 7, r: .48, tank: true, range: 10, least: 2.5, reload: 40, hit: [70, 55, 120], blast: 1.3 },
    barrage: { name: "Barrage", tab: "tanks", needs: "lab", hp: 230, cost: 1600, time: 190, speed: 1.6, sight: 7, r: .5, tank: true, range: 11, least: 3, reload: 75, hit: [70, 60, 85], blast: 2.2 },
    bastion: { name: "Bastion", tab: "tanks", nation: "north", needs: "lab", hp: 1150, cost: 2200, time: 260, speed: 1.2, sight: 7, r: .62, tank: true, range: 6, reload: 18, hit: [70, 95, 75], self: .6 },
    raider: { name: "Raider", tab: "tanks", nation: "solvane", needs: "lab", hp: 330, cost: 800, time: 85, speed: 3.4, sight: 8, r: .38, tank: true, range: 6, reload: 18, hit: [26, 70, 50] },
    hunter: { name: "Hunter", tab: "tanks", nation: "verdania", needs: "lab", hp: 360, cost: 1100, time: 130, speed: 1.9, sight: 9, r: .48, tank: true, range: 8.5, least: 1.6, reload: 24, hit: [30, 125, 60] },
    arc: { name: "Arc tank", tab: "tanks", nation: "kestrel", needs: "lab", hp: 440, cost: 1300, time: 160, speed: 1.9, sight: 7, r: .48, tank: true, range: 5, reload: 20, hit: [50, 62, 36], jumps: 2 },
    harvester: { name: "Harvester", tab: "tanks", hp: 600, cost: 1400, time: 150, speed: 1.8, sight: 5, r: .55, tank: true, load: 700 },
  };
  for (const [k, v] of Object.entries(KINDS)) { v.k = k; v.b = v.tab === "base"; v.armour = v.b ? 2 : v.tank ? 1 : 0; }
  const TABS = ["base", "troops", "tanks"];
  // Everyone has the same base; a nation adds one strength, a soldier (from the barracks) and a vehicle (from the Lab).
  const NATIONS = {
    north: { name: "Northreach", about: "Tanks take 15% less damage", units: ["burner", "bastion"] },
    solvane: { name: "Solvane", about: "Vehicles are 20% faster", units: ["sapper", "raider"] },
    verdania: { name: "Verdania", about: "Troops train 30% faster", units: ["ranger", "hunter"] },
    kestrel: { name: "Kestrel", about: "Power plants give 50% more", units: ["shock", "arc"] },
  };
  /** How much faster a nation makes what is on this tab. */
  const drill = (p, tab) => tab === "troops" && p.nation === "verdania" ? 1.3 : 1;
  const isOf = (w, p, n) => w.players[p].nation === n, speed = (w, u) => KINDS[u.k].speed * (KINDS[u.k].tank && isOf(w, u.p, "solvane") ? 1.2 : 1);

  /** o: {map, seed, ore, win: "hq"|"all", players: [{name, team, nation, bot: ""|"easy"|"medium"|"hard"}]} (2 to 4). */
  function create(o) {
    const { land, ore } = Maps.build(o.map);
    const w = { map: o.map, win: o.win === "all" ? "all" : "hq", tick: 0, seed: o.seed >>> 0, land, ore, rich: ore.slice(), at: new Int32Array(N * N), next: 1, list: [], by: new Map(), ev: [], fields: new Map(), version: 1, over: null, players: [] };
    o.players.forEach((p, i) => {
      w.players.push({ i, name: p.name, team: p.team, nation: NATIONS[p.nation] ? p.nation : "north", bot: p.bot || "", ore: o.ore, alive: true, made: 0, used: 0, q: { base: null, troops: [], tanks: [] }, rally: { troops: null, tanks: null }, stats: { made: 0, lost: 0, killed: 0, mined: 0 }, hurt: -999, hurtX: 0, hurtY: 0, wave: 0 });
      const [x, y] = Maps.STARTS[i], inX = x < N / 2 ? 1 : -1, inY = y < N / 2 ? 1 : -1;
      addBuilding(w, i, "hq", x, y);
      for (let j = 0; j < 2; j++) addUnit(w, i, "light", x + 2 + inX * 4, y + 1 + j * 2);
      for (let j = 0; j < 3; j++) addUnit(w, i, "rifle", x + 1 + j, y + 2 + inY * 4);
    });
    count(w);
    return w;
  }
  const rand = w => { w.seed = (w.seed + 0x6D2B79F5) >>> 0; let t = Math.imul(w.seed ^ w.seed >>> 15, w.seed | 1); t ^= t + Math.imul(t ^ t >>> 7, t | 61); return ((t ^ t >>> 14) >>> 0) / 4294967296; };

  function addBuilding(w, p, k, x, y) {
    const K = KINDS[k], b = { id: w.next++, b: true, k, p, x, y, w: K.w, h: K.h, hp: K.hp, cd: 0, tg: 0, fix: false, born: w.tick };
    for (let j = 0; j < K.h; j++) for (let i = 0; i < K.w; i++) w.at[(y + j) * N + x + i] = b.id;
    w.list.push(b); w.by.set(b.id, b); w.version++; w.fields.clear();
    return b;
  }
  function addUnit(w, p, k, x, y) {
    const u = { id: w.next++, b: false, k, p, x, y, px: x, py: y, dx: 0, dy: 1, ax: 0, ay: 1, hp: KINDS[k].hp, cd: 0, tg: 0, o: { t: "idle" }, hx: x, hy: y, still: 0, clear: false, load: 0 };
    w.list.push(u); w.by.set(u.id, u);
    return u;
  }
  const inside = (x, y) => x >= 0 && y >= 0 && x < N && y < N;
  const walk = (w, x, y) => inside(x, y) && (w.land[y * N + x] === 0 || w.land[y * N + x] === 3) && !w.at[y * N + x];
  const foes = (w, a, b) => w.players[a].team !== w.players[b].team;
  const cx = e => e.b ? e.x + e.w / 2 : e.x, cy = e => e.b ? e.y + e.h / 2 : e.y;
  /** From a unit to the nearest edge of e, squared. */
  function gap2(u, e) {
    if (!e.b) { const x = u.x - e.x, y = u.y - e.y; return x * x + y * y; }
    const X = cx(u), Y = cy(u), x = X < e.x ? e.x - X : X > e.x + e.w ? X - e.x - e.w : 0, y = Y < e.y ? e.y - Y : Y > e.y + e.h ? Y - e.y - e.h : 0;
    return x * x + y * y;
  }
  const gapOf = (a, e) => a.b ? gap2({ x: cx(a), y: cy(a) }, e) : gap2(a, e);

  // ---------- power, building and training
  /** Power made and used, and what each player has. */
  function count(w) {
    for (const p of w.players) { p.made = p.used = 0; p.has = {}; }
    for (const e of w.list) { const p = w.players[e.p]; p.has[e.k] = (p.has[e.k] || 0) + 1; if (e.b) { const v = KINDS[e.k].power; if (v > 0) p.made += p.nation === "kestrel" && e.k === "power" ? v * 1.5 : v; else p.used -= v; } }
  }
  const low = p => p.used > p.made;
  /** Why player p can't make k now ("" when they can). */
  function blocked(w, p, k) {
    const P = w.players[p], K = KINDS[k], q = P.q[K.tab];
    if (K.nation && K.nation !== P.nation) return `Only ${NATIONS[K.nation].name} has it`;
    if (K.needs && !P.has[K.needs]) return `Needs a ${KINDS[K.needs].name.toLowerCase()}`;
    if (K.tab === "troops" && !P.has.barracks) return "Needs a barracks";
    if (K.tab === "tanks" && !P.has.factory) return "Needs a factory";
    if (K.tab === "base" ? !!q : q.length >= 9) return K.tab === "base" ? (q.k === k && q.ready ? "Ready to place" : "One building at a time") : "The queue is full";
    return P.ore < K.cost ? `Needs ${Math.ceil(K.cost - P.ore)} more ore` : "";
  }
  function canPlace(w, p, k, x, y) {
    const K = KINDS[k];
    for (let j = 0; j < K.h; j++) for (let i = 0; i < K.w; i++) { const X = x + i, Y = y + j; if (!inside(X, Y) || w.land[Y * N + X] !== 0 || w.at[Y * N + X] || w.ore[Y * N + X]) return false; }
    let near = false;
    for (const e of w.list) {
      if (e.b) { if (!near && e.p === p && x <= e.x + e.w + NEAR && e.x <= x + K.w + NEAR && y <= e.y + e.h + NEAR && e.y <= y + K.h + NEAR) near = true; }
      else if (e.x > x - .3 && e.x < x + K.w + .3 && e.y > y - .3 && e.y < y + K.h + .3 && foes(w, p, e.p)) return false;
    }
    return near;
  }
  /** How fast n barracks or factories work together: each one more adds half. */
  const pace = n => 1 + (Math.max(1, n) - 1) * .5;
  function produce(w) {
    for (const p of w.players) {
      if (!p.alive) continue;
      const slow = low(p) ? .4 : 1, b = p.q.base;
      if (b && !b.ready) { b.left -= slow; if (b.left <= 0) { b.left = 0; b.ready = true; w.ev.push({ t: "ready", p: p.i, k: b.k }); } }
      for (const tab of ["troops", "tanks"]) {
        const q = p.q[tab], from = tab === "troops" ? "barracks" : "factory", n = p.has[from] || 0;
        if (!q.length || !n) continue;
        q[0].left -= slow * pace(n) * drill(p, tab);
        if (q[0].left > 0) continue;
        const home = w.list.find(e => e.b && e.p === p.i && e.k === from), spot = home && exit(w, home);
        if (!spot) { q[0].left = 1; continue; }                       // no room to come out: it waits
        const u = addUnit(w, p.i, q.shift().k, spot[0], spot[1]); p.stats.made++;
        const r = p.rally[tab]; if (u.k === "harvester") u.o = { t: "harvest" }; else if (r) order(w, [u], { t: "move", x: r[0], y: r[1] });
        w.ev.push({ t: "made", p: p.i, k: u.k });
      }
    }
  }
  /** A free tile beside a building, the front first. */
  function exit(w, b) {
    for (let r = 1; r < 5; r++) for (let i = -r; i < b.w + r; i++) for (const y of [b.y + b.h - 1 + r, b.y - r]) if (walk(w, b.x + i, y)) return [b.x + i + .5, y + .5];
    for (let r = 1; r < 5; r++) for (let j = 0; j < b.h; j++) for (const x of [b.x + b.w - 1 + r, b.x - r]) if (walk(w, x, b.y + j)) return [x + .5, b.y + j + .5];
    return null;
  }

  // ---------- orders
  /** One player's order. Anything that isn't theirs, or isn't possible, is ignored. */
  function command(w, p, c) {
    const P = w.players[p]; if (!P || !c) return;
    if (c.t === "left") { P.bot = P.bot || "medium"; return; }        // a player who left: a bot carries on
    if (!P.alive) return;
    const K = KINDS[c.k];
    if (c.t === "make" && K) { if (blocked(w, p, c.k)) return; P.ore -= K.cost; const it = { k: c.k, left: K.time, time: K.time }; if (K.b) P.q.base = it; else P.q[K.tab].push(it); return; }
    if (c.t === "cancel" && K) { if (K.b) { if (P.q.base && P.q.base.k === c.k) { P.q.base = null; P.ore += K.cost; } } else { const q = P.q[K.tab]; for (let i = q.length - 1; i >= 0; i--) if (q[i].k === c.k) { q.splice(i, 1); P.ore += K.cost; break; } } return; }
    if (c.t === "place") {
      const b = P.q.base; if (!b || !b.ready || !canPlace(w, p, b.k, c.x, c.y)) return;
      const made = addBuilding(w, p, b.k, c.x, c.y); P.q.base = null; P.stats.made++; count(w); push(w, made);
      if (b.k === "refinery") { const s = exit(w, made); if (s) addUnit(w, p, "harvester", s[0], s[1]).o = { t: "harvest" }; }
      w.ev.push({ t: "placed", p, x: cx(made), y: cy(made) }); return;
    }
    const mine = (Array.isArray(c.ids) ? c.ids : []).map(id => w.by.get(id)).filter(e => e && e.p === p), units = mine.filter(e => !e.b), buildings = mine.filter(e => e.b);
    if (c.t === "rally") { for (const b of buildings) { const tab = KINDS[b.k].makes; if (tab) P.rally[tab] = [c.x, c.y]; } return; }
    if (c.t === "sell") { for (const b of buildings) if (b.k !== "hq") { P.ore += Math.round(KINDS[b.k].cost / 2 * b.hp / KINDS[b.k].hp); remove(w, b); w.ev.push({ t: "sold", p, x: cx(b), y: cy(b) }); } count(w); return; }
    if (c.t === "fix") { for (const b of buildings) b.fix = !b.fix; for (const u of units) if (KINDS[u.k].tank) u.o = { t: "fix" }; return; }
    order(w, units, c);
  }
  function order(w, units, c) {
    if (c.t === "stop" || c.t === "guard") { for (const u of units) { u.o = c.t === "guard" ? { t: "guard" } : { t: "idle" }; u.hx = u.x; u.hy = u.y; u.tg = 0; } return; }
    if (c.t === "attack") {
      const e = w.by.get(c.id); if (!e) return;
      for (const u of units) if (u.k === "engineer" || KINDS[u.k].bomb) { if (e.b && foes(w, u.p, e.p)) u.o = { t: "enter", id: e.id }; } else if (KINDS[u.k].heals) order(w, [u], { t: "move", x: (u.x + cx(e) * 2) / 3, y: (u.y + cy(e) * 2) / 3 }); else if (KINDS[u.k].range && foes(w, u.p, e.p)) { u.o = { t: "attack", id: e.id }; u.tg = e.id; }
      return;
    }
    if (c.t === "harvest") { for (const u of units) if (u.k === "harvester") u.o = { t: "harvest", x: Math.floor(c.x), y: Math.floor(c.y) }; else order(w, [u], { t: "move", x: c.x, y: c.y }); return; }
    if (c.t !== "move" && c.t !== "amove") return;
    const g = reachable(w, Math.floor(c.x), Math.floor(c.y)); if (!g) return;
    // Everyone walks to one place and then to a spot of their own around it.
    const spots = around(w, g[0], g[1], units.length, units.some(u => KINDS[u.k].tank) ? 1 : .62), sorted = units.slice().sort((a, b) => (KINDS[b.k].range || 0) - (KINDS[a.k].range || 0) || a.id - b.id);
    const pace = c.pace ? Math.min(...units.map(u => speed(w, u))) : 0;          // a bot's wave keeps together
    sorted.forEach((u, i) => { const [x, y] = spots[i] || [g[0] + .5, g[1] + .5]; u.o = { t: c.t === "amove" && KINDS[u.k].range ? "amove" : "move", x, y, gx: g[0], gy: g[1], pace }; u.tg = 0; u.still = 0; u.clear = false; });
  }
  function reachable(w, x, y) {
    x = Math.max(0, Math.min(N - 1, x)); y = Math.max(0, Math.min(N - 1, y));
    for (let r = 0; r < 12; r++) for (let j = -r; j <= r; j++) for (let i = -r; i <= r; i++) if (Math.max(Math.abs(i), Math.abs(j)) === r && walk(w, x + i, y + j)) return [x + i, y + j];
    return null;
  }
  function around(w, gx, gy, n, step) {
    const out = [];
    for (let r = 0; out.length < n && r < 14; r++) for (let j = -r; j <= r; j++) for (let i = -r; i <= r; i++) { if (Math.max(Math.abs(i), Math.abs(j)) !== r || out.length >= n) continue; const x = gx + .5 + i * step, y = gy + .5 + j * step; if (walk(w, Math.floor(x), Math.floor(y))) out.push([x, y]); }
    return out;
  }

  // ---------- finding the way: one field of distances for each goal, shared by everyone going there
  const COST = [[1, 0, 10], [-1, 0, 10], [0, 1, 10], [0, -1, 10], [1, 1, 14], [1, -1, 14], [-1, 1, 14], [-1, -1, 14]];
  function field(w, key, goals) {
    const had = w.fields.get(key); if (had) return had;
    const d = new Int32Array(N * N).fill(1e9), ring = Array.from({ length: 15 }, () => []);
    for (const [x, y] of goals) { d[y * N + x] = 0; ring[0].push(y * N + x); }
    for (let now = 0, empty = 0; empty < 15; now++) {
      const b = ring[now % 15]; if (!b.length) { empty++; continue; } empty = 0; ring[now % 15] = [];
      for (const t of b) {
        if (d[t] !== now) continue; const x = t % N, y = (t - x) / N;
        for (const [i, j, c] of COST) { const X = x + i, Y = y + j; if (!walk(w, X, Y) || (c === 14 && (!walk(w, X, y) || !walk(w, x, Y)))) continue; const n = Y * N + X; if (now + c < d[n]) { d[n] = now + c; ring[(now + c) % 15].push(n); } }
      }
    }
    if (w.fields.size >= 90) w.fields.delete(w.fields.keys().next().value);
    w.fields.set(key, d);
    return d;
  }
  const toTile = (w, x, y) => field(w, y * N + x, [[x, y]]);
  function toBuilding(w, b) { const g = []; for (let i = -1; i <= b.w; i++) for (const y of [b.y - 1, b.y + b.h]) if (walk(w, b.x + i, y)) g.push([b.x + i, y]); for (let j = 0; j < b.h; j++) for (const x of [b.x - 1, b.x + b.w]) if (walk(w, x, b.y + j)) g.push([x, b.y + j]); return field(w, "b" + b.id, g); }
  /** Nothing in the way of a straight walk. */
  function straight(w, x, y, X, Y, r) {
    const dx = X - x, dy = Y - y, n = Math.ceil(Math.sqrt(dx * dx + dy * dy) * 3); if (n > 45) return false;
    for (let i = 1; i <= n; i++) { const a = x + dx * i / n, b = y + dy * i / n; if (!walk(w, Math.floor(a - r), Math.floor(b - r)) || !walk(w, Math.floor(a + r), Math.floor(b + r)) || !walk(w, Math.floor(a + r), Math.floor(b - r)) || !walk(w, Math.floor(a - r), Math.floor(b + r))) return false; }
    return true;
  }
  /** One tick's walk towards (X, Y), by the field `d` until the way there is straight. True once there. */
  function go(w, u, X, Y, d, close = .12) {
    let tx = X, ty = Y; const dist = Math.sqrt((X - u.x) ** 2 + (Y - u.y) ** 2);
    if (dist <= close) return true;
    if ((w.tick + u.id) % 4 === 0 || !u.clear) u.clear = straight(w, u.x, u.y, X, Y, Math.min(.3, KINDS[u.k].r));
    if (!u.clear && d) {
      const x = Math.floor(u.x), y = Math.floor(u.y); let best = inside(x, y) ? d[y * N + x] : 1e9, bx = x, by = y;
      for (const [i, j, c] of COST) { const a = x + i, b = y + j; if (!walk(w, a, b) || (c === 14 && (!walk(w, a, y) || !walk(w, x, b)))) continue; if (d[b * N + a] < best) { best = d[b * N + a]; bx = a; by = b; } }
      if (bx === x && by === y && best > 0) { u.still++; return false; }
      tx = bx + .5; ty = by + .5;
    }
    const dx = tx - u.x, dy = ty - u.y, l = Math.sqrt(dx * dx + dy * dy) || 1, s = Math.min(l, (u.o.pace || speed(w, u)) / TICKS);
    u.dx = dx / l; u.dy = dy / l; step(w, u, u.x + u.dx * s, u.y + u.dy * s);
    return false;
  }
  /** Moves u there, or along the wall when something is in the way. */
  function step(w, u, x, y) {
    if (walk(w, Math.floor(x), Math.floor(y))) { u.x = x; u.y = y; } else if (walk(w, Math.floor(x), Math.floor(u.y))) u.x = x; else if (walk(w, Math.floor(u.x), Math.floor(y))) u.y = y;
  }
  /** Whoever stands where a building goes up steps aside. */
  function push(w, b) { for (const u of w.list) if (!u.b && u.x > b.x - .2 && u.x < b.x + b.w + .2 && u.y > b.y - .2 && u.y < b.y + b.h + .2) { const s = reachable(w, Math.floor(u.x), Math.floor(u.y)); if (s) { u.x = s[0] + .5; u.y = s[1] + .5; } } }

  /** Units don't stand in each other: those too close move apart. */
  function spread(w, units) {
    const cell = new Map(); for (const u of units) { const k = Math.floor(u.y) * N + Math.floor(u.x), c = cell.get(k); if (c) c.push(u); else cell.set(k, [u]); }
    for (const u of units) {
      let sx = 0, sy = 0; const X = Math.floor(u.x), Y = Math.floor(u.y), r = KINDS[u.k].r;
      for (let j = -1; j <= 1; j++) for (let i = -1; i <= 1; i++) for (const v of cell.get((Y + j) * N + X + i) || []) {
        if (v === u) continue; const dx = u.x - v.x, dy = u.y - v.y, d2 = dx * dx + dy * dy, m = r + KINDS[v.k].r; if (d2 >= m * m) continue;
        const d = Math.sqrt(d2), k = (m - d) * (v.k === "harvester" ? .7 : .4); if (d > .001) { sx += dx / d * k; sy += dy / d * k; } else { const a = u.id < v.id ? 1 : -1; sx += a * .1; sy += a * .05; }
      }
      if (sx || sy) { const l = Math.sqrt(sx * sx + sy * sy), k = l > .16 ? .16 / l : 1; step(w, u, u.x + sx * k, u.y + sy * k); }
    }
  }

  // ---------- fighting
  function acquire(w, e, reach) {
    const K = KINDS[e.k], X = cx(e), Y = cy(e), R = reach * reach, least = (K.least || 0) ** 2; let best = 0, score = 1e9;
    for (const t of w.list) {
      if (t.p === e.p || !foes(w, e.p, t.p)) continue; const x = cx(t) - X, y = cy(t) - Y; if (Math.abs(x) > reach + 3 || Math.abs(y) > reach + 3) continue;
      const d = gapOf(e, t); if (d > R || d < least) continue; const T = KINDS[t.k], s = d + (T.range ? 0 : T.b ? 90 : 30); if (s < score) { score = s; best = t.id; }
    }
    return best;
  }
  function fire(w, e, t) {
    const K = KINDS[e.k], X = cx(t), Y = cy(t); e.cd = K.reload; const l = Math.sqrt((X - cx(e)) ** 2 + (Y - cy(e)) ** 2) || 1; e.ax = (X - cx(e)) / l; e.ay = (Y - cy(e)) / l;
    const shot = { t: "shot", k: e.k, id: e.id, x: cx(e), y: cy(e), X, Y, ax: e.ax, ay: e.ay, p: e.p }; w.ev.push(shot);
    if (K.jumps) { // lightning: on to the nearest others, a little weaker each time
      const hit = [t]; shot.to = []; for (let i = 0, f = .7; i < K.jumps; i++, f *= .7) { const a = hit[hit.length - 1]; let best = null, d = 9; for (const v of w.list) if (!hit.includes(v) && foes(w, e.p, v.p)) { const q = gapOf(a, v); if (q < d) { d = q; best = v; } } if (!best) break; hit.push(best); shot.to.push([cx(best), cy(best)]); }
      hit.forEach((v, i) => hurt(w, v, K.hit[KINDS[v.k].armour] * [1, .7, .49][i], e)); return;
    }
    if (!K.blast) return hurt(w, t, K.hit[KINDS[t.k].armour], e);
    for (const v of w.list.slice()) if (foes(w, e.p, v.p)) { const d = gap2({ x: X, y: Y }, v); if (d < K.blast * K.blast) hurt(w, v, K.hit[KINDS[v.k].armour] * (v === t ? 1 : .5), e); }
  }
  function hurt(w, t, n, by) {
    if (t.hp <= 0) return; if (KINDS[t.k].tank && isOf(w, t.p, "north")) n *= .85; t.hp -= n; const P = w.players[t.p];
    if (t.b || t.k === "harvester") { if (w.tick - P.hurt > 80) w.ev.push({ t: "alarm", p: t.p, x: cx(t), y: cy(t), k: t.k }); P.hurt = w.tick; P.hurtX = cx(t); P.hurtY = cy(t); }
    if (t.hp > 0) { if (!t.b && t.o.t === "idle" && !t.tg && KINDS[t.k].range && w.by.has(by.id)) t.tg = by.id; return; }
    P.stats.lost++; w.players[by.p].stats.killed++; w.ev.push({ t: "boom", id: t.id, x: cx(t), y: cy(t), k: t.k, p: t.p }); remove(w, t);
  }
  function remove(w, e) {
    e.hp = Math.min(e.hp, 0); w.by.delete(e.id); const i = w.list.indexOf(e); if (i >= 0) w.list.splice(i, 1);
    if (e.b) { for (let j = 0; j < e.h; j++) for (let k = 0; k < e.w; k++) w.at[(e.y + j) * N + e.x + k] = 0; w.fields.clear(); w.version++; w.recount = true; }
  }

  /** A fighting unit's tick. */
  function fight(w, u) {
    const K = KINDS[u.k], o = u.o; let t = u.tg ? w.by.get(u.tg) : null; if (!t || !foes(w, u.p, t.p)) { t = null; u.tg = 0; }
    if (o.t === "attack" && !t) { u.o = { t: "idle" }; u.hx = u.x; u.hy = u.y; }
    const post = o.t === "idle" || o.t === "guard", leash = o.t === "guard" ? 8 : 4;
    if ((w.tick + u.id) % 5 === 0 && o.t !== "attack" && (!t || !KINDS[t.k].range || o.t === "move")) { const n = acquire(w, u, o.t === "move" ? K.range : o.t === "idle" ? Math.max(K.range, 5) + 1 : Math.max(K.range, K.sight)); if (n) { u.tg = n; t = w.by.get(n); } }
    if (t) {
      const d = gap2(u, t), near = d <= K.range * K.range, tooNear = K.least && d < K.least * K.least;
      if (near && !tooNear) { if (!u.cd) fire(w, u, t); if (o.t !== "move") return; }
      else if (o.t === "move" || tooNear) { if (o.t !== "attack") u.tg = 0; }
      else if (post && (u.x - u.hx) ** 2 + (u.y - u.hy) ** 2 > leash * leash) { u.tg = 0; }
      else { const X = cx(t), Y = cy(t); go(w, u, X, Y, t.b ? toBuilding(w, t) : toTile(w, Math.floor(X), Math.floor(Y))); return; }
    }
    if (o.t === "move" || o.t === "amove") return travel(w, u);
    if (post && !u.tg && (u.x - u.hx) ** 2 + (u.y - u.hy) ** 2 > 1.5) go(w, u, u.hx, u.hy, homeField(w, u), .6);
  }
  const homeField = (w, u) => { const x = Math.floor(u.hx), y = Math.floor(u.hy); return walk(w, x, y) ? toTile(w, x, y) : null; };
  function travel(w, u) {
    const o = u.o, x = u.x, y = u.y, there = go(w, u, o.x, o.y, walk(w, o.gx, o.gy) ? toTile(w, o.gx, o.gy) : null), near = (o.x - u.x) ** 2 + (o.y - u.y) ** 2;
    if (Math.abs(u.x - x) + Math.abs(u.y - y) < .02 || near < 2.2) u.still++;     // others stand on its spot: close is good enough
    if (there || u.still > (near < 9 ? 14 : 80)) { u.o = { t: "idle" }; u.hx = u.x; u.hy = u.y; u.still = 0; }
  }

  // ---------- the others: harvesters, engineers, tanks being repaired
  function mine(w, u) {
    const o = u.o, K = KINDS.harvester, P = w.players[u.p];
    if (u.load >= K.load || o.back) {
      o.back = true; let ref = w.by.get(o.ref);
      if (!ref) { let best = 1e9; for (const b of w.list) if (b.b && b.k === "refinery" && b.p === u.p) { const d = gap2(u, b); if (d < best) { best = d; ref = b; } } if (!ref) return; o.ref = ref.id; }
      if (gap2(u, ref) > 1.1) { go(w, u, cx(ref), cy(ref), toBuilding(w, ref)); return; }
      const n = Math.min(35, u.load); u.load -= n; P.ore += n; P.stats.mined += n; if (u.load <= 0) { u.load = 0; o.back = false; o.ref = 0; } return;
    }
    const x = Math.floor(u.x), y = Math.floor(u.y);
    if (o.x == null || !w.ore[o.y * N + o.x]) {
      let best = 1e9, bx = -1, by = -1; const hx = o.x == null ? u.x : o.x, hy = o.y == null ? u.y : o.y;
      if ((w.tick + u.id) % 5) return;
      const taken = new Set(); for (const v of w.list) if (v !== u && v.k === "harvester" && v.o.t === "harvest" && v.o.x != null) taken.add(v.o.y * N + v.o.x);
      for (let t = 0; t < N * N; t++) if (w.ore[t] > 40 && !taken.has(t) && !w.at[t]) { const a = t % N, b = (t - a) / N, d = (a - hx) ** 2 + (b - hy) ** 2; if (d < best) { best = d; bx = a; by = b; } }
      if (bx < 0) { if (u.load) o.back = true; return; } o.x = bx; o.y = by;
    }
    if (x !== o.x || y !== o.y) { if (go(w, u, o.x + .5, o.y + .5, toTile(w, o.x, o.y), .3)) u.still = 0; else if (++u.still > 160) { u.still = 0; o.x = o.y = null; } return; }
    u.still = 0; const n = Math.min(8, w.ore[o.y * N + o.x], K.load - u.load); w.ore[o.y * N + o.x] -= n; u.load += n;
  }
  function enter(w, u) {
    const b = w.by.get(u.o.id); if (!b || !foes(w, u.p, b.p)) { u.o = { t: "idle" }; return; }
    if (gap2(u, b) > 1) { go(w, u, cx(b), cy(b), toBuilding(w, b)); return; }
    remove(w, u);
    if (KINDS[u.k].bomb) { w.ev.push({ t: "blast", x: u.x, y: u.y, p: u.p }); w.recount = true; return hurt(w, b, KINDS[u.k].bomb, u); }
    if (b.hp <= KINDS[b.k].hp / 2) { w.players[b.p].stats.lost++; w.ev.push({ t: "taken", p: u.p, from: b.p, k: b.k, x: cx(b), y: cy(b) }); b.p = u.p; b.tg = 0; b.fix = false; w.recount = true; } else hurt(w, b, KINDS[b.k].hp / 3, u);
  }
  function mend(w, u) {
    const K = KINDS[u.k], P = w.players[u.p]; let f = null, best = 1e9; for (const b of w.list) if (b.b && b.k === "factory" && b.p === u.p) { const d = gap2(u, b); if (d < best) { best = d; f = b; } }
    if (!f || u.hp >= K.hp) { u.o = u.k === "harvester" ? { t: "harvest" } : { t: "idle" }; u.hx = u.x; u.hy = u.y; return; }
    if (best > 4) { go(w, u, cx(f), cy(f), toBuilding(w, f)); return; }
    const c = K.cost * .3 * 8 / K.hp; if (P.ore >= c) { P.ore -= c; u.hp = Math.min(K.hp, u.hp + 8); }
  }

  /** A medic looks after the soldiers around it. `did`: when it last helped someone, for the page to show. */
  function heal(w, u) { const r = KINDS[u.k].heals ** 2; for (const v of w.list) if (!v.b && !KINDS[v.k].tank && v !== u && v.hp > 0 && v.hp < KINDS[v.k].hp && !foes(w, u.p, v.p) && gap2(u, v) < r) { v.hp = Math.min(KINDS[v.k].hp, v.hp + 4); u.did = w.tick; } }

  // ---------- a tick
  /** orders: [[player, order]]. think(w, p): a bot's turn to give its own orders. */
  function tick(w, orders, think) {
    w.ev = []; if (w.over) return w.ev;
    w.tick++; for (const u of w.list) if (!u.b) { u.px = u.x; u.py = u.y; }
    for (const [p, c] of orders || []) command(w, p, c);
    if (think) for (const p of w.players) if (p.bot && p.alive) think(w, p.i);
    produce(w);
    const units = w.list.filter(e => !e.b);
    for (const e of w.list.slice()) {
      if (e.hp <= 0) continue; if (e.cd) e.cd--; const P = w.players[e.p], K = KINDS[e.k];
      if (e.b) {
        if (e.fix) { const c = K.cost * .3 * 6 / K.hp; if (e.hp >= K.hp) e.fix = false; else if (P.ore >= c) { P.ore -= c; e.hp = Math.min(K.hp, e.hp + 6); } }
        if (K.range && !low(P)) { let t = e.tg ? w.by.get(e.tg) : null; if (!t || !foes(w, e.p, t.p) || gapOf(e, t) > K.range * K.range) { e.tg = 0; t = null; if ((w.tick + e.id) % 4 === 0) { e.tg = acquire(w, e, K.range); t = w.by.get(e.tg); } } if (t && !e.cd) fire(w, e, t); }
      } else {
        if (K.heals && (w.tick + e.id) % 5 === 0) heal(w, e); if (K.self && e.hp < K.hp) e.hp = Math.min(K.hp, e.hp + K.self);
        if (e.o.t === "fix") mend(w, e);
      else if (e.o.t === "harvest") mine(w, e);
      else if (e.o.t === "enter") enter(w, e);
      else if (K.range) fight(w, e);
      else if (e.o.t === "move") travel(w, e);
      else if (e.k === "harvester" && ++e.still > 80) { e.still = 0; e.o = { t: "harvest" }; }                // left alone, it goes back to work
      }
    }
    spread(w, units.filter(u => u.hp > 0));
    if (w.recount) { w.recount = false; count(w); } else if (w.tick % 5 === 0) count(w);
    if (w.tick % 60 === 0) for (let t = 0; t < N * N; t++) if (w.rich[t] && w.ore[t] < w.rich[t] && !w.at[t]) w.ore[t] = Math.min(w.rich[t], w.ore[t] + 8);
    if (w.tick % 5 === 0) judge(w);
    return w.ev;
  }
  function judge(w) {
    for (const p of w.players) {
      if (!p.alive || (w.win === "hq" ? p.has.hq : Object.keys(p.has).some(k => KINDS[k].b))) continue;
      p.alive = false; w.ev.push({ t: "out", p: p.i });
      for (const e of w.list.filter(x => x.p === p.i)) { w.ev.push({ t: "boom", x: cx(e), y: cy(e), k: e.k, p: e.p }); remove(w, e); }
      count(w);
    }
    const teams = new Set(w.players.filter(p => p.alive).map(p => p.team));
    if (teams.size < 2) { w.over = { team: teams.size ? [...teams][0] : -1 }; w.ev.push({ t: "over", team: w.over.team }); }
  }

  /** A number both sides must agree on: a different one means the battles have drifted apart. */
  function hash(w) {
    let h = w.tick ^ w.seed; const add = n => { h = Math.imul(h ^ (n | 0), 16777619); };
    for (const p of w.players) add(p.ore * 16); for (const e of w.list) { add(e.id); add(e.hp * 16); add(e.x * 1024); add(e.y * 1024); }
    return h >>> 0;
  }
  return { N, TICKS, NEAR, KINDS, TABS, NATIONS, drill, create, tick, command, blocked, canPlace, low, pace, foes, walk, cx, cy, gap2, hash, rand, count, exit };
});
