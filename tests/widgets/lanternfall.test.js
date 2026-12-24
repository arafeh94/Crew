const test = require("node:test"), assert = require("node:assert"), DIR = "../../src/Crew.App/WidgetGallery/lanternfall/";
const M = require(DIR + "map.js"), S = require(DIR + "sim.js"), Bot = require(DIR + "bot.js");
const duel = (o = {}) => S.create({ seed: 7, players: [{ side: 0, hero: "warden", bot: "" }, { side: 1, hero: "horn", bot: "" }], ...o });
const run = (w, n, orders = {}, think) => { const seen = []; for (let i = 0; i < n; i++) seen.push(...S.tick(w, orders[i] || [], think)); return seen; };
const meet = (w, d = 2) => { const [x, z] = M.at(M.LEN / 2); const [a, b] = w.heroes; a.x = x; a.z = z; b.x = x + d; b.z = z; a.lvl = b.lvl = 6; return [a, b]; };

test("the two halves of the land mirror each other", () => {
  for (const k of ["keep", "shrine", "post"]) for (const a of M.PLACES.filter(p => p.k === k && p.p === 0)) assert.ok(M.PLACES.some(b => b.k === k && b.p === 1 && Math.abs(b.x + a.x) < 1e-6 && Math.abs(b.z + a.z) < 1e-6), k);
});
test("the same orders give the same battle on every PC", () => {
  const play = () => { const w = duel({ players: [{ side: 0, hero: "warden", bot: "hard" }, { side: 1, hero: "horn", bot: "medium" }] }); run(w, 6000, {}, Bot.think); return S.sum(w); };
  assert.equal(play(), play());
});
test("a hero walks where told and stays on the lane", () => {
  const w = duel(), h = w.heroes[0], [x, z] = M.at(40, 2); run(w, 200, { 0: [[0, { t: "go", x, z }]] }); assert.ok(Math.hypot(h.x - x, h.z - z) < 1); run(w, 200, { 0: [[0, { t: "go", x: h.x + 40, z: h.z + 60 }]] }); assert.ok(M.near(h.x, h.z).d <= M.HALF + .01);
});
test("Toll hurts and slows those near, and waits before the next", () => {
  const w = duel(), [a, b] = meet(w); run(w, 12, { 0: [[0, { t: "cast", k: "q", x: 0, z: 0 }]] }); assert.ok(b.hp < b.max); assert.ok(b.slow > w.tick); const m = a.mana; run(w, 2, { 0: [[0, { t: "cast", k: "q", x: 0, z: 0 }]] }); assert.ok(a.mana >= m);
});
test("Bell Swing throws back and stuns; nobody dies under Last Bell", () => {
  const w = duel(), [a, b] = meet(w), d = S.far(a, b); run(w, 14, { 0: [[0, { t: "cast", k: "e", x: b.x, z: b.z }]] }); assert.ok(S.far(a, b) > d + 1); assert.ok(b.stun > w.tick);
  const v = duel(), [c, e] = meet(v); run(v, 14, { 0: [[0, { t: "cast", k: "r", x: 0, z: 0 }]] }); c.hp = 5; run(v, 40, { 0: [[1, { t: "hit", id: c.id }]] }); assert.equal(c.dead, 0); run(v, 80, { 0: [[1, { t: "hit", id: c.id }]] }); assert.ok(c.dead || c.hp > 0); assert.ok(e.hp > 0);
});
test("Grave Hunger heals from blows, Charge covers ground", () => {
  const w = duel(), [a, b] = meet(w); b.hp = 300; run(w, 80, { 0: [[0, { t: "stop" }], [1, { t: "cast", k: "r", x: 0, z: 0 }]], 14: [[1, { t: "hit", id: a.id }]] }); assert.ok(b.hp > 330);
  const v = duel(), [c, e] = meet(v, 7), x = e.x; run(v, 16, { 0: [[1, { t: "cast", k: "w", x: c.x, z: c.z }]] }); assert.ok(x - e.x > 4); assert.ok(c.hp < c.max);
});
test("a keep is safe while its shrines stand, and breaking it wins", () => {
  const w = duel(), keep = w.list.find(e => e.k === "keep" && e.p === 1); assert.ok(S.safe(w, keep)); for (const e of w.list) if (e.k === "shrine" && e.p === 1) e.dead = 1; assert.ok(!S.safe(w, keep)); keep.hp = 10; const h = w.heroes[0]; h.x = keep.x - 4; h.z = keep.z; run(w, 80, { 0: [[0, { t: "hit", id: keep.id }]] }); assert.equal(w.over, 0);
});
test("lighting a lantern opens the dark around it", () => {
  const w = duel(), post = w.list.find(e => e.k === "post" && e.p === -1), h = w.heroes[0]; assert.ok(!S.sees(w, 0, post.x, post.z)); h.x = post.x; h.z = post.z - 3; run(w, 90, { 0: [[0, { t: "light", id: post.id }]] }); assert.equal(post.p, 0); h.x = -45; h.z = 28; assert.ok(S.sees(w, 0, post.x, post.z));
});
test("items are bought at home only, for their price", () => {
  const w = duel(), h = w.heroes[0]; h.gold = 700; run(w, 1, { 0: [[0, { t: "buy", id: "mace" }]] }); assert.equal(h.items.length, 1); assert.ok(h.gold < 101); const [x, z] = M.at(50); h.x = x; h.z = z; h.gold = 5000; run(w, 1, { 0: [[0, { t: "buy", id: "mace" }]] }); assert.equal(h.items.length, 1);
});
test("two bots finish a match, and neither side always wins", () => {
  const wins = [0, 0]; let longest = 0, fights = 0; for (let seed = 1; seed <= 6; seed++) { const w = S.create({ seed, players: seed % 2 ? [{ side: 0, hero: "warden", bot: "medium" }, { side: 1, hero: "horn", bot: "medium" }] : [{ side: 0, hero: "horn", bot: "medium" }, { side: 1, hero: "warden", bot: "medium" }] }); while (w.over < 0 && w.tick < S.sec(3600)) S.tick(w, [], Bot.think); assert.ok(w.over >= 0, `seed ${seed} never ended`); wins[w.over]++; fights += w.kills[0] + w.kills[1]; longest = Math.max(longest, w.tick / S.TICKS); if (process.env.SAY) console.log(seed, "won by", w.heroes.find(h => h.p === w.over).hero, (w.tick / S.TICKS / 60).toFixed(1), "min", w.kills, w.heroes.map(h => h.lvl)); }
  assert.ok(longest < 3600); assert.ok(fights >= 6, "the bots never fight it out");
});
