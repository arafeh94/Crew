// Tidekeep's world, without the page. Ten ticks a second; the same setup and the same orders give the same match on
// every PC (no clock, no Math.random, plain arithmetic and square roots), so players only send each other their orders.
// Loaded by index.html (window.TideSim, after maps.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./maps.js"));
  else root.TideSim = make(root.TideMaps);
})(typeof self !== "undefined" ? self : this, function (Maps) {
  const { N, SEA, LAND, SAND, ROCK } = Maps, TICKS = 10, REACH = 17;
  // Buildings: time in ticks; jobs: people it needs; up: 1 = you stand on top of it, 2 = stairs, joining ground and top.
  // Troops: speed in tiles a second, reload in ticks, hit: damage to people, engines and buildings.
  const KINDS = {
    keep: { name: "Keep", w: 5, h: 5, hp: 6000, time: 1, cost: {} },
    farm: { name: "Farm", tab: "work", w: 4, h: 3, hp: 250, time: 80, cost: { timber: 20 }, jobs: 3, gives: { food: .055 } },
    mill: { name: "Mill", tab: "work", w: 2, h: 2, hp: 450, time: 140, cost: { timber: 40 }, jobs: 2 },
    sawpit: { name: "Sawpit", tab: "work", w: 3, h: 2, hp: 300, time: 70, cost: { timber: 15 }, jobs: 3, gives: { timber: .07 } },
    quarry: { name: "Quarry", tab: "work", w: 3, h: 3, hp: 500, time: 100, cost: { timber: 25 }, jobs: 3, gives: { stone: .06 }, on: ROCK },
    smithy: { name: "Smithy", tab: "work", w: 3, h: 2, hp: 500, time: 160, cost: { stone: 30 }, jobs: 3, takes: { timber: .012, stone: .012 }, gives: { arms: .02 } },
    store: { name: "Store", tab: "work", w: 3, h: 2, hp: 500, time: 90, cost: { timber: 20 } },
    alehouse: { name: "Alehouse", tab: "work", w: 3, h: 2, hp: 400, time: 140, cost: { timber: 35 }, jobs: 2, takes: { food: .015 } },
    wall: { name: "Wall", tab: "walls", w: 1, h: 1, hp: 700, time: 15, cost: { stone: 2 }, up: 1 },
    tower: { name: "Tower", tab: "walls", w: 2, h: 2, hp: 2200, time: 120, cost: { stone: 30 }, up: 1, far: 3, over: true },
    gate: { name: "Gate", tab: "walls", w: 2, h: 2, hp: 1500, time: 80, cost: { timber: 20 }, over: true },
    stairs: { name: "Stairs", tab: "walls", w: 1, h: 1, hp: 400, time: 25, cost: { stone: 5 }, up: 2 },
    pitch: { name: "Pitch", tab: "walls", w: 1, h: 1, hp: 300, time: 60, cost: { timber: 15 }, burns: 110, reload: 250 },
    stakes: { name: "Stakes", tab: "walls", w: 1, h: 1, hp: 200, time: 20, cost: { timber: 6 }, open: true, pricks: 14 },
    spear: { name: "Spears", tab: "army", hp: 90, cost: { coin: 10, arms: 1 }, time: 40, speed: 1.7, r: .24, range: 1.2, reload: 9, hit: [15, 7, 4] },
    archer: { name: "Archers", tab: "army", hp: 55, cost: { coin: 14, arms: 1 }, time: 50, speed: 1.75, r: .24, range: 8, reload: 16, hit: [13, 2, .6], shoots: true },
    shield: { name: "Shields", tab: "army", hp: 160, cost: { coin: 22, arms: 2 }, time: 65, speed: 1.45, r: .26, range: 1.1, reload: 9, hit: [19, 9, 6], guard: .45 },
    warden: { name: "Wardens", tab: "army", hp: 280, cost: { coin: 40, arms: 3 }, time: 110, speed: 1.5, r: .28, range: 1.3, reload: 9, hit: [34, 18, 13], guard: .7 },
    ladder: { name: "Ladders", tab: "army", hp: 70, cost: { timber: 15 }, time: 50, speed: 1.8, r: .26, climbs: true },
    ram: { name: "Ram", tab: "army", hp: 850, cost: { timber: 60 }, time: 150, speed: .95, r: .7, range: 1.5, reload: 22, hit: [0, 20, 190], guard: .25, engine: true, crew: 4 },
    slinger: { name: "Slinger", tab: "army", hp: 260, cost: { timber: 90 }, time: 200, speed: .8, r: .7, range: 14, least: 4, reload: 60, hit: [45, 60, 170], blast: 1.4, shoots: true, engine: true, crew: 3 },
  };
  for (const [k, v] of Object.entries(KINDS)) { v.k = k; v.b = v.w != null; v.armour = v.b ? 2 : v.engine ? 1 : 0; v.crew = v.crew || 1; }
  const GOODS = ["timber", "stone", "food", "arms", "coin"], START = { few: [90, 60, 70, 6, 80], normal: [220, 160, 120, 14, 200], plenty: [500, 420, 300, 40, 600] };
  const FOOD = [["None", 0, -8], ["Half", .5, -3], ["Full", 1, 4], ["Extra", 1.6, 7]], TAX = [["None", 0, 3], ["Low", .0016, 1], ["Fair", .0032, -2], ["High", .006, -6]];
  const TIDES = { slow: [2400, 1200], normal: [1800, 900], fast: [1100, 600] }, EAT = .0025, CROWD = 160, WAVES = 6;

  const inside = (x, y) => x >= 0 && y >= 0 && x < N && y < N, foes = (w, a, b) => w.players[a].team !== w.players[b].team;
  const cx = e => e.b ? e.x + e.w / 2 : e.x, cy = e => e.b ? e.y + e.h / 2 : e.y;

  /** o: {map, mode: "conquest"|"hold", seed, goods, tides, peace (ticks), players: [{name, team, bot: ""|"easy"|"medium"|"hard"}]}
   *  (2 to 4; from 1 to hold out). To hold out is to stand together against raiders, who are one more player without a keep. */
  function create(o) {
    const m = Maps.build(o.map), [high, low] = TIDES[o.tides] || TIDES.normal;
    const w = { map: o.map, tick: 0, seed: o.seed >>> 0, land: m.land, homes: m.at, high, lowFor: low, peace: Math.max(0, o.peace | 0), from: Math.max(0, (o.peace | 0) - high), at: new Int32Array(N * N), ladders: new Int8Array(N * N).fill(-1), next: 1, list: [], by: new Map(), ev: [], fields: new Map(), version: 1, low: false, players: [], over: null, hold: o.mode === "hold", wave: 0 };
    o.players.forEach((p, i) => {
      const s = START[o.goods] || START.normal, P = { i, name: p.name, team: p.team, bot: p.bot || "", alive: true, people: 14, homes: 0, busy: 0, mood: 60, meal: 2, tax: 2, fed: true, queue: [], rally: null, count: {}, troops: 0, mind: {}, stats: { trained: 0, lost: 0, killed: 0, drowned: 0 }, alarm: -999 };
      GOODS.forEach((g, j) => { P[g] = s[j]; }); w.players.push(P); const [x, y] = m.at[i];
      const k = add(w, i, "keep", x - 2, y - 2); k.built = 1; k.hp = KINDS.keep.hp; P.keep = k.id; for (let j = 0; j < 6; j++) unit(w, i, j < 3 ? "spear" : "archer", x - 2.5 + j, y + 4.5);
    });
    if (w.hold) { const P = { ...w.players[0], i: w.players.length, name: "Raiders", team: 9, bot: "", raid: true, people: 0, mood: 0, keep: 0, queue: [], count: {}, mind: {}, stats: { trained: 0, lost: 0, killed: 0, drowned: 0 } }; for (const g of GOODS) P[g] = 0; w.players.push(P); }
    tally(w); return w;
  }
  const rand = w => { w.seed = (w.seed + 0x6D2B79F5) >>> 0; let t = Math.imul(w.seed ^ (w.seed >>> 15), w.seed | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  function add(w, p, k, x, y) { const K = KINDS[k], b = { id: w.next++, b: true, k, p, x, y, w: K.w, h: K.h, hp: K.hp * .1, built: 0, cd: 0, staff: 0, hit: -999 }; for (let j = 0; j < K.h; j++) for (let i = 0; i < K.w; i++) w.at[(y + j) * N + x + i] = b.id; w.list.push(b); w.by.set(b.id, b); changed(w); return b; }
  function unit(w, p, k, x, y) { const u = { id: w.next++, b: false, k, p, x, y, px: x, py: y, dx: 0, dy: 1, hp: KINDS[k].hp, cd: 0, tg: 0, o: null, hx: x, hy: y, still: 0, up: 0 }; w.list.push(u); w.by.set(u.id, u); return u; }
  function changed(w) { w.version++; w.fields.clear(); }

  // ---------- the tide
  /** {low, left}: whether the sandbars are dry, and the ticks until that turns. Peace is the sea staying up: the first
   *  low tide comes when it ends, so nobody can cross before. */
  function tide(w, t = w.tick) { if (t < w.from) return { low: false, left: w.from + w.high - t }; const c = w.high + w.lowFor, q = (t - w.from) % c; return q < w.high ? { low: false, left: w.high - q } : { low: true, left: c - q }; }
  function turnTide(w) {
    const low = tide(w).low; if (low === w.low) return; w.low = low; if (!low) w.ladders.fill(-1); changed(w);   // the sea takes the ladders with it
    w.ev.push({ t: "tide", low }); if (low && w.hold && w.wave < WAVES) raid(w);
    if (!low) for (const u of w.list.filter(e => !e.b && w.land[tileOf(e)] === SAND)) { w.players[u.p].stats.drowned++; w.ev.push({ t: "drown", x: u.x, y: u.y, p: u.p, k: u.k }); remove(w, u); }
  }
  /** The raiders' next wave: it lands in the middle of every sandbar that leads to someone, and goes for the nearest keep. */
  function raid(w) {
    const P = w.players[w.players.length - 1], n = w.players.length - 1, bars = Maps.byId(w.map).bars.filter(b => b.some(i => i < n && w.players[i].alive)); w.wave++; w.ev.push({ t: "wave", n: w.wave });
    const each = Math.round((6 + w.wave * 7) * (.55 + .45 * n) / Math.max(1, bars.length));
    for (const [i, j] of bars) {
      const x = (w.homes[i][0] + w.homes[j][0]) / 2, y = (w.homes[i][1] + w.homes[j][1]) / 2, put = k => { P.stats.trained++; return unit(w, P.i, k, x + rand(w) * 3 - 1.5, y + rand(w) * 3 - 1.5); };
      for (let q = 0; q < each; q++) put(q % 9 === 8 && w.wave > 1 ? "ladder" : w.wave > 3 && q % 5 === 4 ? "warden" : ["spear", "spear", "archer", "shield"][q % 4]);
      if (w.wave > 1) for (let q = 0; q < (w.wave >> 1); q++) put("ram"); if (w.wave > 3) put("slinger");
    }
    w.recount = true;
  }
  function raiders(w) { // whoever has nothing to do goes for the nearest keep
    const p = w.players.length - 1; for (const u of w.list) { if (u.b || u.p !== p || u.o) continue; let best = null, d = 1e9; for (const P of w.players) { const k = P.alive && !P.raid && w.by.get(P.keep); if (!k) continue; const q = gap2(u.x, u.y, k); if (q < d) { d = q; best = k; } } if (best) order(w, [u], { t: "attack", id: best.id }); }
  }
  const tileOf = u => Math.floor(u.y) * N + Math.floor(u.x);

  // ---------- where one can go
  /** What stands on a tile: null, or the building. */
  const on = (w, t) => w.at[t] ? w.by.get(w.at[t]) : null;
  const dry = (w, t) => w.land[t] === LAND || w.land[t] === ROCK || (w.low && w.land[t] === SAND);
  /** 0 ground, 1 on top of a wall, 2 stairs, -1 no way through: for team member p. A building going up is only ground. */
  function level(w, p, t) {
    if (!dry(w, t)) return -1; const b = on(w, t); if (!b) return 0; const K = KINDS[b.k];
    if (K.open) return 0; if (b.built < 1) return foes(w, p, b.p) ? -1 : 0; if (K.up) return K.up;
    return b.k === "gate" && !foes(w, p, b.p) ? 0 : -1;
  }
  /** Whether p's people get from tile a to tile b: up and down only by stairs or a ladder of their own side. */
  function step(w, p, a, b, engine) {
    const A = level(w, p, a), B = level(w, p, b); if (B < 0) return false; if (engine) return B === 0; if (A < 0 || A === B || A === 2 || B === 2) return true;
    const l = w.ladders[A === 1 ? a : b]; return l >= 0 && !foes(w, p, l);
  }
  const COST = [[1, 0, 10], [-1, 0, 10], [0, 1, 10], [0, -1, 10], [1, 1, 14], [1, -1, 14], [-1, 1, 14], [-1, -1, 14]], FAR = 1e9, BREAK = 260;
  /** Distances to the goals for one side, shared by everyone going there. Someone else's building can be broken through, at a price. */
  function field(w, p, key, goals, engine) {
    key = w.players[p].team + (engine ? "e" : "f") + key; const had = w.fields.get(key); if (had) return had;
    const d = new Int32Array(N * N).fill(FAR), size = BREAK + 20, ring = Array.from({ length: size }, () => []); let left = 0;
    for (const t of goals) { d[t] = 0; ring[0].push(t); left++; }
    for (let now = 0; left > 0; now++) {
      const b = ring[now % size]; if (!b.length) continue; ring[now % size] = [];
      for (const t of b) {
        left--; if (d[t] !== now) continue; const x = t % N, y = (t - x) / N;
        for (let q = 0; q < 8; q++) {
          const [i, j, c] = COST[q], X = x + i, Y = y + j; if (!inside(X, Y)) continue; const n = Y * N + X; if (d[n] <= now + c || !dry(w, n)) continue;
          let price = c;
          if (!step(w, p, n, t, engine)) { const B = on(w, t), C = on(w, n); if (c === 14 || !((B && foes(w, p, B.p)) || (C && foes(w, p, C.p)))) continue; price += B ? BREAK - 10 : 0; }   // down from a wall that will be broken by then
          else if (c === 14 && (!step(w, p, n, y * N + X, engine) || !step(w, p, n, Y * N + x, engine))) continue;
          if (level(w, p, n) < 0) { const B = on(w, n); if (!B || !foes(w, p, B.p)) continue; }
          if (now + price < d[n]) { d[n] = now + price; ring[(now + price) % size].push(n); left++; }
        }
      }
    }
    if (w.fields.size >= 70) w.fields.delete(w.fields.keys().next().value); w.fields.set(key, d); return d;
  }
  function edge(w, b) { const g = []; for (let i = -1; i <= b.w; i++) for (let j = -1; j <= b.h; j++) if ((i < 0 || j < 0 || i === b.w || j === b.h) && inside(b.x + i, b.y + j) && dry(w, (b.y + j) * N + b.x + i)) g.push((b.y + j) * N + b.x + i); return g; }
  function fieldTo(w, u, e) { const eng = !!KINDS[u.k].engine; if (e.b) return field(w, u.p, "b" + e.id, edge(w, e), eng); const t = tileOf(e); return field(w, u.p, "t" + t, [t], eng); }

  // ---------- building and people
  const why = (P, cost) => { for (const g of GOODS) if (cost[g] && P[g] < cost[g]) return `Needs ${Math.ceil(cost[g] - P[g])} more ${g}`; return ""; };
  const pay = (P, cost) => { for (const g of GOODS) if (cost[g]) P[g] -= cost[g]; };
  /** Why p can't have k now ("" when they can). */
  function blocked(w, p, k) { const P = w.players[p], K = KINDS[k]; if (K.b) return why(P, K.cost); if (P.queue.length >= 20) return "The queue is full"; if (P.troops + P.queue.length >= CROWD) return "Your army is full"; return why(P, K.cost) || (P.people - 4 < K.crew ? "Needs more people" : ""); }
  /** A tower or a gate may take the place of one's own wall. */
  const ownWall = (w, p, t) => { const b = w.by.get(w.at[t]); return !!b && b.k === "wall" && b.p === p; };
  function canPlace(w, p, k, x, y) {
    const K = KINDS[k], [hx, hy] = w.homes[p]; let rock = 0;
    for (let j = 0; j < K.h; j++) for (let i = 0; i < K.w; i++) { const X = x + i, Y = y + j, t = Y * N + X; if (!inside(X, Y) || (w.at[t] && !(K.over && ownWall(w, p, t))) || (X - hx) ** 2 + (Y - hy) ** 2 > REACH * REACH) return false; if (w.land[t] === ROCK) rock++; else if (w.land[t] !== LAND) return false; }
    if (K.on === ROCK && rock < K.w * K.h / 2) return false;
    for (const u of w.list) if (!u.b && foes(w, p, u.p) && u.x > x - 2 && u.x < x + K.w + 2 && u.y > y - 2 && u.y < y + K.h + 2) return false;
    return true;
  }
  function tally(w) { for (const P of w.players) { P.count = {}; P.troops = 0; P.homes = 14; } for (const e of w.list) { const P = w.players[e.p]; if (e.b) { if (e.built < 1) continue; P.count[e.k] = (P.count[e.k] || 0) + 1; if (KINDS[e.k].tab === "work") P.homes += 4; } else P.troops += 1; } }
  const room = P => 400 + 250 * (P.count.store || 0);
  /** What moves the mood, as the page shows it: [[label, amount]]. */
  function moods(P) { const f = FOOD[P.fed ? P.meal : 0], out = [[f[0] + " food", f[2]], [TAX[P.tax][0] + " tax", TAX[P.tax][2]]]; if (P.ale) out.push(["Ale", P.ale]); if (P.people > P.homes) out.push(["Crowded", -3]); return out; }
  function live(w) {
    const hands = w.players.map(P => P.people);
    for (const P of w.players) { P.busy = 0; P.make = { timber: 0, stone: 0, food: 0, arms: 0, coin: 0 }; P.ale = 0; }
    for (const b of w.list) {
      if (!b.b) continue; const P = w.players[b.p], K = KINDS[b.k];
      if (b.built < 1) { b.built = Math.min(1, b.built + 1 / K.time); b.hp = Math.min(K.hp, b.hp + K.hp * .9 / K.time); if (b.built >= 1) { changed(w); w.recount = true; w.ev.push({ t: "built", p: b.p, k: b.k, x: cx(b), y: cy(b) }); } continue; }
      if (!K.jobs) continue; b.staff = Math.min(K.jobs, hands[b.p]); hands[b.p] -= b.staff; P.busy += b.staff; if (!b.staff) continue; let f = b.staff / K.jobs;
      if (K.takes) { for (const g of GOODS) if (K.takes[g] && P[g] < K.takes[g] * f) f = 0; for (const g of GOODS) if (K.takes[g]) P[g] -= K.takes[g] * f; }
      if (b.k === "alehouse") { if (f) P.ale = Math.min(3, P.ale + 1); continue; }
      if (K.gives) for (const g of GOODS) if (K.gives[g]) P.make[g] += K.gives[g] * f * (b.k === "farm" ? 1 + Math.min(.6, .6 * 3 * (P.count.mill || 0) / Math.max(1, P.count.farm)) : 1);
    }
    for (const P of w.players) {
      if (!P.alive || P.raid) continue; const cap = room(P), eat = P.people * EAT * FOOD[P.meal][1]; P.make.coin = P.people * TAX[P.tax][1];
      for (const g of GOODS) P[g] = Math.min(g === "coin" ? 99999 : Math.max(cap, P[g]), P[g] + P.make[g]);
      P.fed = P.food >= eat; P.food = Math.max(0, P.food - eat);
      if (w.tick % 10 === 0) { let m = 0; for (const [, n] of moods(P)) m += n; P.mood = Math.min(100, Math.max(0, P.mood + m / 10)); }
      if (w.tick % 40 === 0) { if (P.mood >= 50 && P.people < P.homes) P.people++; else if (P.mood < 35 && P.people > 4) P.people--; }
      const q = P.queue[0]; if (q && --q.left <= 0) { const s = exit(w, w.by.get(P.keep), q.k); if (s) { P.queue.shift(); const u = unit(w, P.i, q.k, s[0], s[1]); P.stats.trained++; w.recount = true; w.ev.push({ t: "trained", p: P.i, k: q.k }); if (P.rally) order(w, [u], { t: "move", x: P.rally[0], y: P.rally[1] }); } else q.left = 1; }
    }
  }
  function exit(w, b) { if (!b) return null; for (let r = 1; r < 7; r++) for (let j = b.h - 1 + r; j >= -r; j--) for (let i = -r; i < b.w + r; i++) { if (i > -r && i < b.w + r - 1 && j > -r && j < b.h - 1 + r) continue; const X = b.x + i, Y = b.y + j; if (inside(X, Y) && level(w, b.p, Y * N + X) === 0) return [X + .5, Y + .5]; } return null; }

  // ---------- orders
  /** One player's order. Anything that isn't theirs, or isn't possible, is ignored. */
  function command(w, p, c) {
    const P = w.players[p]; if (!P || !c) return; if (c.t === "left") { P.bot = P.bot || "medium"; return; } if (!P.alive) return;
    const K = Object.prototype.hasOwnProperty.call(KINDS, c.k) ? KINDS[c.k] : null;
    if (c.t === "build" && K && K.b && K.tab) { if (blocked(w, p, c.k) || !canPlace(w, p, c.k, c.x, c.y)) return; pay(P, K.cost); if (K.over) for (let j = 0; j < K.h; j++) for (let i = 0; i < K.w; i++) { const b = on(w, (c.y + j) * N + c.x + i); if (b) remove(w, b); } nudge(w, add(w, p, c.k, c.x, c.y)); return; }
    if (c.t === "wall") { for (const [x, y] of line(c.x, c.y, c.X, c.Y)) command(w, p, { t: "build", k: "wall", x, y }); return; }
    if (c.t === "train" && K && !K.b) { if (blocked(w, p, c.k)) return; pay(P, K.cost); P.people -= K.crew; P.queue.push({ k: c.k, left: K.time, time: K.time }); return; }
    if (c.t === "cancel" && K) { for (let i = P.queue.length - 1; i >= 0; i--) if (P.queue[i].k === c.k) { P.queue.splice(i, 1); for (const g of GOODS) if (K.cost[g]) P[g] += K.cost[g]; P.people += K.crew; break; } return; }
    if (c.t === "food") { P.meal = Math.min(3, Math.max(0, c.n | 0)); return; } if (c.t === "tax") { P.tax = Math.min(3, Math.max(0, c.n | 0)); return; } if (c.t === "rally") { P.rally = [c.x, c.y]; return; }
    const mine = (Array.isArray(c.ids) ? c.ids : []).map(id => w.by.get(id)).filter(e => e && e.p === p);
    if (c.t === "raze") { for (const b of mine) if (b.b && b.k !== "keep") { for (const g of GOODS) if (KINDS[b.k].cost[g]) P[g] += KINDS[b.k].cost[g] / 2 * b.hp / KINDS[b.k].hp; remove(w, b); } return; }
    if (c.t === "repair") { for (const b of mine) if (b.b && !besieged(w, b)) { const f = 1 - b.hp / KINDS[b.k].hp, cost = {}; for (const g of GOODS) if (KINDS[b.k].cost[g]) cost[g] = KINDS[b.k].cost[g] * f; if (b.built >= 1 && f > 0 && !why(P, cost)) { pay(P, cost); b.hp = KINDS[b.k].hp; } } return; }
    order(w, mine.filter(e => !e.b), c);
  }
  /** Hit in the last ten seconds: nobody can mend it now. */
  const besieged = (w, b) => w.tick - b.hit < 100;
  /** Tiles from one to the other, corner by corner, so a wall has no gaps to slip through. */
  function line(x, y, X, Y) { const out = [[x, y]]; let n = 0; while ((x !== X || y !== Y) && n++ < 60) { if (Math.abs(X - x) >= Math.abs(Y - y)) x += X > x ? 1 : -1; else y += Y > y ? 1 : -1; out.push([x, y]); } return out; }
  function order(w, units, c) {
    if (c.t === "hold") { for (const u of units) { u.o = { t: "hold" }; u.hx = u.x; u.hy = u.y; u.tg = 0; } return; }
    if (c.t === "attack") { const e = w.by.get(c.id); if (e) for (const u of units) if (foes(w, u.p, e.p)) { u.o = { t: "attack", id: e.id }; u.tg = 0; } return; }
    if (c.t === "man") { // onto the walls: archers first, each to a place of their own
      const tops = []; for (const b of w.list) if (b.b && b.built >= 1 && KINDS[b.k].up === 1 && units.length && !foes(w, units[0].p, b.p)) for (let j = 0; j < b.h; j++) for (let i = 0; i < b.w; i++) { const d = (b.x + i - c.x) ** 2 + (b.y + j - c.y) ** 2; tops.push([d - (b.k === "tower" ? 6 : 0), b.x + i, b.y + j]); }
      tops.sort((a, b) => a[0] - b[0] || a[2] - b[2] || a[1] - b[1]); units.filter(u => !KINDS[u.k].engine).sort((a, b) => (KINDS[b.k].range || 0) - (KINDS[a.k].range || 0) || a.id - b.id).forEach((u, i) => { const s = tops[i % Math.max(1, tops.length)]; if (s) go(u, "move", s[1] + .5, s[2] + .5); }); return;
    }
    if (c.t !== "move" && c.t !== "amove") return; if (!units.length) return;
    const x = Math.min(N - 1, Math.max(0, Math.floor(c.x))), y = Math.min(N - 1, Math.max(0, Math.floor(c.y))), p = units[0].p, spots = [], here = level(w, p, y * N + x), step_ = units.some(u => KINDS[u.k].engine) ? 1 : .58, R = Math.ceil(12 / step_);
    for (let r = 0; spots.length < units.length && r < R; r++) for (let j = -r; j <= r; j++) for (let i = -r; i <= r; i++) { if (Math.max(Math.abs(i), Math.abs(j)) !== r || spots.length >= units.length) continue; const X = x + .5 + i * step_, Y = y + .5 + j * step_; if (!inside(Math.floor(X), Math.floor(Y))) continue; const l = level(w, p, Math.floor(Y) * N + Math.floor(X)); if (l >= 0 && (here < 0 || l === here)) spots.push([X, Y]); }
    units.slice().sort((a, b) => (KINDS[a.k].range || 0) - (KINDS[b.k].range || 0) || a.id - b.id).forEach((u, i) => { const s = spots[i] || [x + .5, y + .5]; go(u, c.t, s[0], s[1]); });
  }
  function go(u, t, x, y) { u.o = { t, x, y }; u.tg = 0; u.still = 0; }
  function nudge(w, b) { for (const u of w.list) if (!u.b && u.x > b.x - .1 && u.x < b.x + b.w + .1 && u.y > b.y - .1 && u.y < b.y + b.h + .1) { const s = exit(w, b); if (s) { u.x = s[0]; u.y = s[1]; } } }

  // ---------- walking
  const speed = (w, u) => KINDS[u.k].speed / TICKS;
  function shift(w, u, x, y) { // moves there, or along what is in the way
    const a = tileOf(u), eng = !!KINDS[u.k].engine, ok = (X, Y) => { const b = Math.floor(Y) * N + Math.floor(X); return inside(Math.floor(X), Math.floor(Y)) && (a === b || step(w, u.p, a, b, eng)); };
    if (ok(x, y)) { u.x = x; u.y = y; } else if (ok(x, u.y)) u.x = x; else if (ok(u.x, y)) u.y = y; else return false; u.up = level(w, u.p, tileOf(u)) === 1 ? 1 : 0; return true;
  }
  /** One tick along a field. Returns "there", "walk", or the building that has to be broken or climbed first. */
  function walk(w, u, d, X, Y, close) {
    const dx0 = X - u.x, dy0 = Y - u.y; if (dx0 * dx0 + dy0 * dy0 <= close * close) return "there";
    const x = Math.floor(u.x), y = Math.floor(u.y), t = y * N + x; let tx = X, ty = Y;
    if (Math.floor(X) !== x || Math.floor(Y) !== y) {
      let best = d[t], n = -1, wall = null;
      for (let q = 0; q < 8; q++) { const [i, j, c] = COST[q], a = x + i, b = y + j; if (!inside(a, b)) continue; const k = b * N + a; if (d[k] >= best) continue; if (step(w, u.p, t, k, KINDS[u.k].engine)) { if (c === 14 && (!step(w, u.p, t, y * N + a, KINDS[u.k].engine) || !step(w, u.p, t, b * N + x, KINDS[u.k].engine))) continue; best = d[k]; n = k; wall = null; } else if (c === 10) { const B = on(w, k); if (B && foes(w, u.p, B.p)) { best = d[k]; wall = B; n = k; } } }
      if (wall) return wall; if (n < 0) { u.still++; return "walk"; } tx = n % N + .5; ty = Math.floor(n / N) + .5;
    }
    const dx = tx - u.x, dy = ty - u.y, l = Math.sqrt(dx * dx + dy * dy) || 1, s = Math.min(l, speed(w, u)); u.dx = dx / l; u.dy = dy / l; if (!shift(w, u, u.x + u.dx * s, u.y + u.dy * s)) u.still++; return "walk";
  }
  function spread(w, units) {
    const cell = new Map(); for (const u of units) { const k = tileOf(u), c = cell.get(k); if (c) c.push(u); else cell.set(k, [u]); }
    for (const u of units) { let sx = 0, sy = 0; const X = Math.floor(u.x), Y = Math.floor(u.y), r = KINDS[u.k].r; for (let j = -1; j <= 1; j++) for (let i = -1; i <= 1; i++) { const c = cell.get((Y + j) * N + X + i); if (c) for (const v of c) { if (v === u) continue; const dx = u.x - v.x, dy = u.y - v.y, m = r + KINDS[v.k].r, q = dx * dx + dy * dy; if (q >= m * m) continue; const l = Math.sqrt(q); if (l > .001) { sx += dx / l * (m - l) * .4; sy += dy / l * (m - l) * .4; } else sx += u.id < v.id ? .08 : -.08; } } if (sx || sy) { const l = Math.sqrt(sx * sx + sy * sy), k = l > .14 ? .14 / l : 1; shift(w, u, u.x + sx * k, u.y + sy * k); } }
  }

  // ---------- fighting
  function gap2(X, Y, e) { if (!e.b) return (X - e.x) ** 2 + (Y - e.y) ** 2; const x = X < e.x ? e.x - X : X > e.x + e.w ? X - e.x - e.w : 0, y = Y < e.y ? e.y - Y : Y > e.y + e.h ? Y - e.y - e.h : 0; return x * x + y * y; }
  const far = (w, u) => { const K = KINDS[u.k]; if (!K.shoots || !u.up) return K.range; const b = on(w, tileOf(u)); return K.range + 2 + (b && KINDS[b.k].far || 0); };
  /** Hand to hand needs both on the same height. */
  const touch = (u, t) => KINDS[u.k].shoots || t.b || u.up === t.up;
  /** Who is near, by squares of 8 tiles: rebuilt every tick, so nobody has to look through everyone. */
  function squares(w) { const g = new Map(); for (const e of w.list) if (!e.b) { const k = (Math.floor(e.y) >> 3) * 16 + (Math.floor(e.x) >> 3), c = g.get(k); if (c) c.push(e); else g.set(k, [e]); } w.near = g; }
  function seek(w, u, reach) {
    let best = null, score = reach * reach; const X = Math.floor(u.x), Y = Math.floor(u.y), least = (KINDS[u.k].least || 0) ** 2;
    for (let j = (Y - Math.ceil(reach)) >> 3; j <= (Y + Math.ceil(reach)) >> 3; j++) for (let i = (X - Math.ceil(reach)) >> 3; i <= (X + Math.ceil(reach)) >> 3; i++) { if (i < 0 || i > 15) continue; const c = w.near.get(j * 16 + i); if (c) for (const t of c) if (t.hp > 0 && foes(w, u.p, t.p) && touch(u, t)) { const d = gap2(u.x, u.y, t); if (d < score && d >= least) { score = d; best = t; } } }
    return best;
  }
  function strike(w, u, t) {
    const K = KINDS[u.k], X = cx(t), Y = cy(t), l = Math.sqrt((X - u.x) ** 2 + (Y - u.y) ** 2) || 1; u.cd = K.reload; u.dx = (X - u.x) / l; u.dy = (Y - u.y) / l; w.ev.push({ t: "hit", k: u.k, id: u.id, x: u.x, y: u.y, up: u.up, X, Y, to: t.id, p: u.p });
    const n = v => K.hit[KINDS[v.k].armour] * (K.shoots && !K.engine && v.up ? .55 : 1);
    if (!K.blast) return hurt(w, t, n(t), u.p, K.shoots); for (const v of w.list.slice()) if (foes(w, u.p, v.p)) { const d = gap2(X, Y, v); if (d < K.blast * K.blast) hurt(w, v, n(v) * (v === t ? 1 : .5), u.p); }
  }
  function hurt(w, t, n, by, arrow) {
    if (t.hp <= 0) return; if (arrow && KINDS[t.k].guard) n *= KINDS[t.k].guard; t.hp -= n; if (t.b) t.hit = w.tick; const P = w.players[t.p]; if (t.b && w.tick - P.alarm > 100) { P.alarm = w.tick; w.ev.push({ t: "alarm", p: t.p, by, k: t.k, x: cx(t), y: cy(t) }); }
    if (t.hp > 0) return; if (!t.b) { P.stats.lost++; w.players[by].stats.killed++; } w.ev.push({ t: "down", id: t.id, k: t.k, x: cx(t), y: cy(t), p: t.p, by }); remove(w, t);
  }
  function remove(w, e) {
    e.hp = Math.min(e.hp, 0); w.by.delete(e.id); const i = w.list.indexOf(e); if (i >= 0) w.list.splice(i, 1); w.recount = true;
    if (e.b) { for (let j = 0; j < e.h; j++) for (let k = 0; k < e.w; k++) { const t = (e.y + j) * N + e.x + k; w.at[t] = 0; w.ladders[t] = -1; } changed(w); }
  }
  function act(w, u) {
    const K = KINDS[u.k], o = u.o; if (u.cd) u.cd--;
    let t = u.tg ? w.by.get(u.tg) : null; if (t && (!foes(w, u.p, t.p) || !touch(u, t))) t = null; if (!t) u.tg = 0;
    if (o && o.t === "attack") { const e = w.by.get(o.id); if (!e) { u.o = null; u.hx = u.x; u.hy = u.y; return; } if (K.range && gap2(u.x, u.y, e) <= far(w, u) ** 2 && touch(u, e) && !(K.least && gap2(u.x, u.y, e) < K.least ** 2)) { if (!u.cd) strike(w, u, e); return; } if (!t) return advance(w, u, fieldTo(w, u, e), cx(e), cy(e), .3); }
    if (K.range && !K.engine && (w.tick + u.id) % 4 === 0 && (!o || o.t !== "move")) { const n = seek(w, u, Math.max(far(w, u), u.up || (o && o.t === "hold") ? 0 : 5)); if (n) { t = n; u.tg = n.id; } }
    if (K.engine && K.shoots && !o && (w.tick + u.id) % 10 === 0 && !t) { let best = K.range ** 2; for (const b of w.list) if (b.b && foes(w, u.p, b.p)) { const d = gap2(u.x, u.y, b); if (d < best && d >= K.least ** 2) { best = d; t = b; u.tg = b.id; } } }
    if (t && (!o || o.t !== "move")) { const d = gap2(u.x, u.y, t); if (d <= far(w, u) ** 2) { if (!u.cd) strike(w, u, t); return; } if (!K.engine && !u.up && !(o && o.t === "hold") && d < 49) return advance(w, u, fieldTo(w, u, t), cx(t), cy(t), .3); u.tg = 0; }
    if (o && (o.t === "move" || o.t === "amove")) { const g = Math.floor(o.y) * N + Math.floor(o.x), r = advance(w, u, field(w, u.p, "t" + g, [g], !!K.engine), o.x, o.y, .15), d = (o.x - u.x) ** 2 + (o.y - u.y) ** 2; if (Math.abs(u.x - u.px) + Math.abs(u.y - u.py) < .02 && d < 4) u.still++; if (r === "there" || u.still > (d < 9 ? 15 : 120)) { u.o = null; u.hx = u.x; u.hy = u.y; u.still = 0; } }
  }
  /** Walks on, and deals with what stands in the way: a ladder goes up, everyone else breaks it down. */
  function advance(w, u, d, X, Y, close) {
    const r = walk(w, u, d, X, Y, close); if (typeof r === "string") return r; const K = KINDS[u.k];
    if (K.climbs) { if (KINDS[r.k].up !== 1 || r.built < 1) return "walk"; let q = -1, b = 9; for (let j = 0; j < r.h; j++) for (let i = 0; i < r.w; i++) { const e = (r.x + i + .5 - u.x) ** 2 + (r.y + j + .5 - u.y) ** 2; if (e < b) { b = e; q = (r.y + j) * N + r.x + i; } } if (q >= 0) { w.ladders[q] = u.p; w.ev.push({ t: "ladder", x: q % N, y: Math.floor(q / N), fx: u.x, fy: u.y, p: u.p }); remove(w, u); changed(w); } return "walk"; }
    if (K.hit && !u.cd) strike(w, u, r); return "walk";
  }
  function defences(w) {
    for (const b of w.list.slice()) { if (!b.b || b.built < 1 || b.hp <= 0) continue; const K = KINDS[b.k]; if (b.cd) b.cd--;
      if (K.pricks) { for (const u of w.near.get((b.y >> 3) * 16 + (b.x >> 3)) || []) if (u.hp > 0 && foes(w, b.p, u.p) && Math.floor(u.x) === b.x && Math.floor(u.y) === b.y && (w.tick + u.id) % 6 === 0) { hurt(w, u, K.pricks, b.p); b.hp -= 6; if (b.hp <= 0) { remove(w, b); break; } } }
      if (K.burns && !b.cd && (w.tick + b.id) % 5 === 0) { const hit = w.list.filter(u => !u.b && foes(w, b.p, u.p) && gap2(u.x, u.y, b) < 6.3); if (hit.length > 2) { b.cd = K.reload; w.ev.push({ t: "burn", x: cx(b), y: cy(b), p: b.p }); for (const u of hit) hurt(w, u, K.burns, b.p); } } }
  }

  // ---------- a tick
  /** orders: [[player, order]]. think(w, p): a bot's turn to give its own orders. */
  function tick(w, orders, think) {
    w.ev = []; if (w.over) return w.ev; w.tick++; turnTide(w); for (const u of w.list) if (!u.b) { u.px = u.x; u.py = u.y; }
    for (const [p, c] of orders || []) command(w, p, c); if (think) for (const P of w.players) if (P.bot && P.alive) think(w, P.i);
    live(w); if (w.hold && w.tick % 20 === 0) raiders(w); squares(w); for (const u of w.list.slice()) if (!u.b && u.hp > 0) act(w, u); defences(w); spread(w, w.list.filter(u => !u.b));
    if (w.recount || w.tick % 20 === 0) { w.recount = false; tally(w); } judge(w); return w.ev;
  }
  function judge(w) {
    for (const P of w.players) if (P.alive && !P.raid && !w.by.has(P.keep)) { P.alive = false; w.ev.push({ t: "out", p: P.i }); for (const e of w.list.filter(x => x.p === P.i && !x.b)) remove(w, e); }
    if (w.hold && w.wave >= WAVES && !w.low) w.players[w.players.length - 1].alive = false;   // the sea came back after the last wave: the hold stands
    const teams = new Set(w.players.filter(P => P.alive).map(P => P.team)); if (teams.size < 2) { w.over = { team: teams.size ? [...teams][0] : -1 }; w.ev.push({ t: "over", team: w.over.team }); }
  }
  /** A number all PCs must agree on: a different one means the matches have drifted apart. */
  function hash(w) { let h = w.tick ^ w.seed; const mix = n => { h = Math.imul(h ^ (n | 0), 16777619); }; for (const P of w.players) { for (const g of GOODS) mix(P[g] * 64); mix(P.people); mix(P.mood * 64); } for (const e of w.list) { mix(e.id); mix(e.hp * 16); mix(e.x * 1024); mix(e.y * 1024); } return h >>> 0; }
  return { N, TICKS, REACH, KINDS, GOODS, FOOD, TAX, TIDES, CROWD, WAVES, create, tick, command, blocked, canPlace, besieged, line, tide, level, moods, room, foes, cx, cy, gap2, hash, rand, unit, add, field, exit };
});
