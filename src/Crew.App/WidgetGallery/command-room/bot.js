// Command Room's bots. They play by the same orders as people, inside the battle, so every PC runs the same bot.
// Loaded by index.html (window.CommandBot, after sim.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./sim.js"));
  else root.CommandBot = make(root.CommandSim);
})(typeof self !== "undefined" ? self : this, function (S) {
  const N = S.N;
  const LEVELS = {
    // every: ticks between looks · first: the first attack · wave, grow, most: how many go · army: the most it keeps ·
    // queue: how many it trains at once · keep: ore it leaves unspent
    easy: { every: 40, first: 3600, wave: 6, grow: 1, most: 12, army: 13, queue: 1, turrets: 1, refineries: 1, diggers: 2, factories: 1, keep: 700, lab: false, medics: 0 },
    medium: { every: 20, first: 2700, wave: 12, grow: 3, most: 26, army: 30, queue: 1, turrets: 2, refineries: 2, diggers: 3, factories: 1, keep: 300, lab: true, medics: 1 },
    hard: { every: 8, first: 2100, wave: 16, grow: 5, most: 45, army: 70, queue: 3, turrets: 3, refineries: 3, diggers: 6, factories: 2, keep: 0, lab: true, medics: 2, towers: 2 },
  };
  function think(w, i) {
    const P = w.players[i], L = LEVELS[P.bot]; if (!L || (w.tick + i * 3) % L.every) return;
    const has = P.has, own = w.list.filter(e => e.p === i), hq = own.find(e => e.k === "hq") || own.find(e => e.b); if (!hq) return;
    const say = c => S.command(w, i, c), make = k => { if (!S.blocked(w, i, k)) { say({ t: "make", k }); return true; } return false; };

    // The base, in order: power first, then what makes money, then what makes an army.
    const q = P.q.base;
    if (q && q.ready) { const s = spot(w, i, q.k, hq); if (s) say({ t: "place", x: s[0], y: s[1] }); else say({ t: "cancel", k: q.k }); }
    else if (!q) {
      const want = !has.power || P.made - P.used < 20 ? "power" : !has.refinery ? "refinery" : !has.barracks ? "barracks" : !has.factory ? "factory" : !has.hq ? "hq"
        : (has.turret || 0) < 1 ? "turret" : (has.refinery || 0) < L.refineries ? "refinery" : L.lab && !has.lab ? "lab" : (has.turret || 0) < L.turrets ? "turret" : has.lab && (has.tower || 0) < (L.towers || 0) ? "tower" : has.factory < L.factories ? "factory" : L.factories > 1 && P.ore > 2500 && has.barracks < 3 ? "barracks" : null;
      if (want) make(want);
    }
    const [own1, own2] = S.NATIONS[P.nation].units, diggers = (has.harvester || 0) + P.q.tanks.filter(x => x.k === "harvester").length;
    const men = own.filter(e => !e.b && S.KINDS[e.k].range).length, room = men + P.q.troops.length + P.q.tanks.length < L.army;
    const saving = !has.factory || !has.refinery || (P.want && men >= L.wave && S.KINDS[P.want].cost > P.ore); // the base first, and later a big vehicle, before more soldiers
    if (P.q.tanks.length < L.queue && has.factory) { if (diggers < Math.min(L.diggers, 2 * (has.refinery || 0))) make("harvester"); else if (room && P.ore > L.keep) { if (!P.want) { const r = S.rand(w); P.want = has.lab && r < .4 ? own2 : has.lab && r < .5 ? "barrage" : r < .55 ? "scout" : r < .74 ? "light" : r < .92 ? "heavy" : "artillery"; } if (make(P.want) || S.KINDS[P.want].needs === "lab" && !has.lab) P.want = null; } }
    if (room && P.q.troops.length < L.queue && has.barracks && P.ore > (saving ? 2300 : L.keep + 100)) { const r = S.rand(w); if (has.lab && (has.medic || 0) < L.medics) make("medic"); else make(r < .38 ? "rifle" : r < .62 ? "rocket" : r < .76 ? "grenadier" : own1 === "sapper" && (has.sapper || 0) > 0 ? "rifle" : own1); }
    for (const b of own) if (b.b && !b.fix && b.hp < S.KINDS[b.k].hp * .7 && P.ore > 200) say({ t: "fix", ids: [b.id] });

    for (const u of own) if (S.KINDS[u.k].bomb && u.o.t === "idle" && w.tick >= L.first) { const t = target(w, i, u); if (t) say({ t: "attack", ids: [u.id], id: t.id }); }
    // The army: home when the base is hit, out in waves that grow.
    const army = own.filter(e => !e.b && S.KINDS[e.k].range), idle = army.filter(e => e.o.t === "idle" && !e.tg);
    if (w.tick - P.hurt < 40) { const near = army.filter(e => e.o.t !== "attack" && (e.x - P.hurtX) ** 2 + (e.y - P.hurtY) ** 2 < 900 && !e.tg); if (near.length) say({ t: "amove", ids: near.map(e => e.id), x: P.hurtX, y: P.hurtY }); return; }
    const size = Math.min(L.most, L.wave + P.wave * L.grow);
    if (w.tick >= L.first && idle.length >= size) { const t = target(w, i, hq); if (t) { say({ t: "amove", ids: [...idle, ...own.filter(e => S.KINDS[e.k].heals && e.o.t === "idle")].map(e => e.id), x: S.cx(t), y: S.cy(t), pace: true }); P.wave++; } }
    else { const far = idle.filter(e => (e.x - S.cx(hq)) ** 2 + (e.y - S.cy(hq)) ** 2 > 400); if (far.length) { const t = target(w, i, far[0]); if (t && far.length >= 4) say({ t: "amove", ids: far.map(e => e.id), x: S.cx(t), y: S.cy(t) }); else { const [x, y] = front(hq, 5); say({ t: "move", ids: far.map(e => e.id), x, y }); } } }
  }
  /** The nearest enemy building; an HQ counts as nearer. */
  function target(w, i, from) { let best = null, score = 1e9; for (const e of w.list) if (e.b && S.foes(w, i, e.p)) { const s = Math.sqrt((S.cx(e) - S.cx(from)) ** 2 + (S.cy(e) - S.cy(from)) ** 2) - (e.k === "hq" ? 8 : 0); if (s < score) { score = s; best = e; } } return best; }
  function front(hq, d) { const x = S.cx(hq), y = S.cy(hq), dx = N / 2 - x, dy = N / 2 - y, l = Math.sqrt(dx * dx + dy * dy) || 1; return [x + dx / l * d, y + dy / l * d]; }
  /** Where to put a building: near the HQ with a way round it, a refinery towards the ore, turrets towards the middle. */
  function spot(w, i, k, hq) {
    const K = S.KINDS[k]; let ax = S.cx(hq), ay = S.cy(hq), best = null, score = 1e9;
    if (k === "turret" || k === "tower") [ax, ay] = front(hq, 7);
    if (k === "refinery") { let near = 1e9, ox = ax, oy = ay; for (let t = 0; t < N * N; t++) if (w.ore[t]) { const x = t % N, y = (t - x) / N, d = (x - ax) ** 2 + (y - ay) ** 2; if (d < near) { near = d; ox = x; oy = y; } } ax = ox; ay = oy; }
    const hx = Math.floor(S.cx(hq)), hy = Math.floor(S.cy(hq));
    for (let y = hy - 16; y <= hy + 14; y++) for (let x = hx - 16; x <= hx + 14; x++) {
      const s = (x + K.w / 2 - ax) ** 2 + (y + K.h / 2 - ay) ** 2; if (s >= score || !S.canPlace(w, i, k, x, y)) continue;
      let room = true; for (let b = -1; b <= K.h && room; b++) for (let a = -1; a <= K.w; a++) { const X = x + a, Y = y + b; if (X < 0 || Y < 0 || X >= N || Y >= N || w.at[Y * N + X]) { room = false; break; } }
      if (room) { score = s; best = [x, y]; }
    }
    return best;
  }
  return { think, LEVELS };
});
