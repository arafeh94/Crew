// Tidekeep's bots. They see what a player sees and give the same orders. Loaded by index.html (window.TideBot) and the tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./maps.js"), require("./sim.js"));
  else root.TideBot = make(root.TideMaps, root.TideSim);
})(typeof self !== "undefined" ? self : this, function (Maps, Sim) {
  const N = Maps.N, LEVEL = { easy: { every: 45, army: 22, most: 40 }, medium: { every: 25, army: 34, most: 80 }, hard: { every: 12, army: 46, most: 140 } };
  const PLAN = ["sawpit", "farm", "quarry", "farm", "smithy", "mill", "sawpit", "farm", "alehouse", "smithy", "quarry", "store", "farm", "farm", "smithy", "alehouse"], RING = 9;
  /** The hold's wall: a square around the keep with corner towers, a gate towards each neighbour, stairs inside. */
  function wallPlan(w, p) {
    const [hx, hy] = w.homes[p], out = [], gates = new Set(), bars = Maps.byId(w.map).bars;
    for (const [a, b] of bars) if (a === p || b === p) { const [x, y] = w.homes[a === p ? b : a], dx = x - hx, dy = y - hy; gates.add(Math.abs(dx) > Math.abs(dy) ? (dx > 0 ? "e" : "w") : dy > 0 ? "s" : "n"); }
    const G = { e: [RING, 0], w: [-RING, 0], s: [0, RING], n: [0, -RING] };
    for (const g of gates) out.push(["gate", hx + G[g][0] - (g === "w" ? 1 : 0), hy + G[g][1] - (g === "n" ? 1 : 0)]);
    for (const [i, j] of [[RING, RING], [-RING - 1, RING], [RING, -RING - 1], [-RING - 1, -RING - 1]]) out.push(["tower", hx + i, hy + j]);
    for (let i = -RING; i <= RING; i++) out.push(["wall", hx + i, hy - RING], ["wall", hx + RING, hy + i], ["wall", hx + i, hy + RING], ["wall", hx - RING, hy + i]);
    for (const [i, j] of [[RING - 1, 5], [-RING + 1, 5], [5, RING - 1], [5, -RING + 1]]) out.push(["stairs", hx + i, hy + j]);
    return out;
  }
  function spot(w, p, k) { const [hx, hy] = w.homes[p], K = Sim.KINDS[k]; for (let r = 4; r < Sim.REACH; r++) for (let j = -r; j <= r; j++) for (let i = -r; i <= r; i++) { if (Math.max(Math.abs(i), Math.abs(j)) !== r) continue; const x = hx + i, y = hy + j; if (K.on == null && (lane(i, K.w) || lane(j, K.h) || crosses(i, j, K))) continue; if (Sim.canPlace(w, p, k, x, y)) return [x, y]; } return null; }
  const lane = (a, n) => a <= 1 && a + n > 0, over = (a, n, q) => a <= q && a + n > q, crosses = (i, j, K) => { for (const q of [RING, -RING, RING - 1, -RING + 1, -RING - 1]) if (over(i, K.w, q) || over(j, K.h, q)) return true; return false; };
  function think(w, p) {
    const P = w.players[p], L = LEVEL[P.bot] || LEVEL.medium; if ((w.tick + p * 7) % L.every) return; const M = P.mind, give = c => Sim.command(w, p, c), have = {}; for (const e of w.list) if (e.b && e.p === p) have[e.k] = (have[e.k] || 0) + 1;
    give({ t: "tax", n: P.mood > 70 ? 3 : P.mood > 45 ? 2 : P.mood > 30 ? 1 : 0 }); give({ t: "food", n: P.food < 15 ? 1 : P.food > 250 && P.mood < 60 ? 3 : 2 });
    const want = {}; let building = 0; for (const e of w.list) if (e.b && e.p === p && e.built < 1) building++;
    if (building < 4) for (const k of PLAN) { want[k] = (want[k] || 0) + 1; if ((have[k] || 0) >= want[k]) continue; if (!Sim.blocked(w, p, k)) { const s = spot(w, p, k); if (s) { give({ t: "build", k, x: s[0], y: s[1] }); break; } } else if (want[k] === 1) break; }
    if (have.quarry && have.farm >= 2) { M.wall = M.wall || wallPlan(w, p); let n = 0; for (const [k, x, y] of M.wall) { if (n >= 6 || P.stone < 25 || P.timber < 30) break; if (w.at[y * N + x] || !Sim.canPlace(w, p, k, x, y)) continue; give({ t: "build", k, x, y }); n++; } }
    for (const e of w.list) if (e.b && e.p === p && e.built >= 1 && e.hp < Sim.KINDS[e.k].hp * .7 && P.stone > 60 && !Sim.besieged(w, e)) { give({ t: "repair", ids: [e.id] }); break; }
    const army = w.list.filter(e => !e.b && e.p === p), n = k => army.filter(e => e.k === k).length + P.queue.filter(q => q.k === k).length;
    if (army.length + P.queue.length < L.most && P.queue.length < 4) give({ t: "train", k: n("ram") < 2 && army.length > 14 ? "ram" : n("ladder") < 4 && army.length > 12 ? "ladder" : n("slinger") < 1 && P.bot !== "easy" && army.length > 20 ? "slinger" : ["archer", "spear", "archer", "shield", "warden"][Math.floor(Sim.rand(w) * 5)] });
    // home while the sea is up; over the sandbar the moment it dries, if there are enough of them
    const T = Sim.tide(w), idle = army.filter(e => !e.o), [hx, hy] = w.homes[p];
    if (T.low && T.left > w.lowFor * .55 && army.length >= L.army && w.tick > w.peace) {
      const near = Maps.byId(w.map).bars.filter(b => b.includes(p)).map(b => b[0] === p ? b[1] : b[0]).filter(q => w.players[q] && w.players[q].alive && Sim.foes(w, p, q)); let to = w.players[near[0]];
      for (const q of near) if (w.players[q].troops < to.troops) to = w.players[q]; if (!to) to = w.players.find(q => q.alive && q.team !== P.team);
      if (to && M.out !== Math.floor((w.tick - w.from) / (w.high + w.lowFor))) { M.out = Math.floor((w.tick - w.from) / (w.high + w.lowFor)); const go = army.filter(e => !e.up || Sim.rand(w) < .5).map(e => e.id); M.away = go; give({ t: "attack", ids: go, id: to.keep }); }
    } else if (idle.length && w.tick % 100 < L.every) { const men = idle.filter(e => !e.up && e.k === "archer"), rest = idle.filter(e => e.k !== "archer" && (e.x - hx) ** 2 + (e.y - hy) ** 2 > 90 && (e.x - hx) ** 2 + (e.y - hy) ** 2 < 500); if (men.length && have.stairs) give({ t: "man", ids: men.map(e => e.id), x: hx, y: hy + RING }); if (rest.length) give({ t: "amove", ids: rest.map(e => e.id), x: hx, y: hy + 5 }); }
  }
  return { LEVEL, PLAN, wallPlan, think };
});
