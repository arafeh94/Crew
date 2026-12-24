// Tests for Breachline (src/Crew.App/WidgetGallery/breachline): the maps, moving, shooting, money, each mode's ending,
// each map's twist, and bots playing whole matches. Run: node --test tests/widgets/breachline.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "breachline");
const M = require(path.join(dir, "maps.js")), S = require(path.join(dir, "sim.js")), B = require(path.join(dir, "bot.js"));
const dice = seed => () => (seed = (seed * 16807) % 2147483647) / 2147483647, DT = 1 / 60;
const match = (map, more) => S.create({ map, random: dice(7), ...more });
const run = (g, s, inputs = {}) => { for (let i = 0; i < s * 60; i++) S.step(g, inputs, DT); };
const live = (map, more) => { const g = match(map, more); run(g, 7.1); assert.equal(g.phase, "live"); g.events.length = 0; return g; };
const hold = (p, more) => ({ [p.id]: { yaw: p.yaw, pitch: 0, ...more } });
const put = (g, p, x, z, y) => { p.x = x * g.w.S; p.z = z * g.w.S; p.y = y === undefined ? g.w.height(p.x, p.z) : y; p.vx = p.vy = p.vz = 0; };
const keeper = g => g.people.find(p => S.sideOf(g, p) === 0), cutter = g => g.people.find(p => S.sideOf(g, p) === 1);

test("five maps; everyone starts on free ground and can walk to every place that matters", () => {
  assert.equal(M.MAPS.length, 5);
  for (const m of M.MAPS) {
    const g = match(m.id), G = B.graph(g), c = r => B.near(G, (r[0] + r[2] / 2) * g.w.S, 0, (r[1] + r[3] / 2) * g.w.S);
    for (const p of g.people) assert.equal(S.hit(g.w, p.x, p.y + .01, p.z, S.TALL), null, m.id);
    assert.ok(B.route(g, G, c(m.atk), c(m.dfn)), m.id + " spawns"); for (const s of m.sites) assert.ok(B.route(g, G, c(m.atk), c(s)) && B.route(g, G, c(m.dfn), c(s)), m.id + " site");
    for (const h of g.hostages) assert.ok(B.route(g, G, c(m.atk), B.near(G, h.x, h.y, h.z)), m.id + " hostage");
  }
});
test("walls stop a body, and nobody moves while buying", () => {
  const g = match("coldwater"), p = g.people[0], x = p.x; run(g, 1, hold(p, { f: 1 })); assert.equal(p.x, x);
  run(g, 6.2); run(g, 6, { [p.id]: { yaw: -Math.PI / 2, pitch: 0, f: 1 } }); assert.ok(p.x < 96 * g.w.S && p.x > x);
});
test("buying takes the money, once, and only at your own start", () => {
  const g = match("coldwater"), p = g.people[0]; assert.equal(S.buy(g, p, "kestrel"), false); p.money = 5000;
  assert.ok(S.buy(g, p, "kestrel")); assert.equal(p.money, 2200); assert.equal(S.buy(g, p, "kestrel"), false); assert.ok(S.buy(g, p, "vest")); assert.equal(S.buy(g, p, "vest"), false);
  put(g, p, 49, 35); assert.equal(S.buy(g, p, "smoke"), false);
});
test("a head shot does more than a body shot, armour helps, walls stop bullets, friends are safe", () => {
  const shot = (y, vest) => { const g = live("coldwater"), a = keeper(g), b = cutter(g); put(g, a, 28, 39.5); put(g, b, 20, 39.5); a.guns[2].ammo = 14; if (vest) b.armour = 100; const e = S.eye(a), d = 8 * g.w.S; g.rnd = () => 0; S.step(g, { [a.id]: { yaw: Math.PI / 2, pitch: Math.atan2(y - e, d), fire: true } }, DT); return 100 - b.hp; };
  const head = shot(1.66), body = shot(1.2); assert.ok(body > 20 && head > body * 3); assert.ok(shot(1.2, true) < body);
  const g = live("coldwater"), a = keeper(g), b = cutter(g), c = g.people.find(p => p !== a && p.team === a.team); put(g, a, 28, 39.5); put(g, b, 28, 12); for (let i = 0; i < 60; i++) S.step(g, { [a.id]: { yaw: 0, pitch: 0, fire: i % 20 === 0 } }, DT); assert.equal(b.hp, 100);
  put(g, c, 20, 39.5); S.hurt(g, c, 50, a, "rifle"); assert.equal(c.hp, 100);
});
test("the jammer: planted, then switched off or left to go live", () => {
  for (const off of [true, false]) {
    const g = live("coldwater"), c = g.people.find(p => p.carry), k = keeper(g); put(g, c, 60, 8); run(g, 3.7, hold(c, { use: true })); assert.equal(g.phase, "planted");
    if (off) { put(g, k, 60.5, 8.5); run(g, 7.2, hold(k, { use: true })); assert.equal(g.wonSide, 0); assert.match(g.reason, /switched off/); } else { run(g, S.FUSE + .2); assert.equal(g.wonSide, 1); assert.match(g.reason, /went live/); }
  }
});
test("the rescue: freed hostages follow their Keeper to the snowplough", () => {
  const g = live("freight-depot"), k = keeper(g), bots = B.create(g); bots.round = g.round; for (const p of g.people) p.bot = false;
  for (const h of g.hostages) { put(g, k, (h.x + .8) / g.w.S, h.z / g.w.S, .06); run(g, 2.1, hold(k, { use: true })); assert.equal(h.state, "follow"); }
  put(g, k, 9, 40); for (let i = 0; i < 60 * 40 && g.phase === "live"; i++) { B.inputs(g, bots, DT, {}); S.step(g, hold(k), DT); } assert.match(g.reason, /brought out/); assert.equal(g.wonSide, 0);
});
test("each map's twist", () => {
  let g = live("coldwater"); g.clock = 45; put(g, g.people[0], 47, 54); run(g, 9); assert.ok(g.twist.water > 0 && g.people[0].hp < 100);
  g = live("glasshouse"); const pane = g.w.glass[0], p = g.people[0]; put(g, p, 35.5, 18.4, .4); S.step(g, { [p.id]: { yaw: Math.PI, pitch: 0, fire: true } }, DT); assert.ok(pane.broken); const broken = g.w.glass.filter(s => s.broken); assert.ok(broken.length < g.w.glass.length && broken.every(s => s.x0 < 15.1 && s.x1 > 14.7)); // only panes on the bullet's line
  g = live("last-carousel"); const h = g.w.movers[0], x = h.x0; run(g, 1); assert.notEqual(h.x0, x); g.twist.turning = false; const y = h.x0; run(g, 1); assert.equal(h.x0, y);
  g = live("freight-depot"); const a = g.hostages[0].x; assert.ok(S.shunt(g)); assert.equal(S.shunt(g), false); run(g, 8); assert.ok(Math.abs(g.hostages[0].x - a - 14.5 * .8) < .01);
  g = live("harrow-quarry"); let seen = 0; for (let i = 0; i < 60 * 26; i++) { S.step(g, {}, DT); if (g.w.movers.some(s => !s.off)) seen++; } assert.ok(seen > 60);
});
test("you can crawl under the train but not stand there", () => { const g = match("freight-depot"), w = g.w; assert.ok(S.hit(w, 28 * .8, -1.09, 40 * .8, S.TALL)); assert.equal(S.hit(w, 28 * .8, -1.09, 40 * .8, S.LOW), null); });
test("sides swap at half-time and money starts again", () => { const g = match("last-carousel"), was = S.sideOf(g, g.people[0]); for (let i = 0; i < 4; i++) { run(g, 7.2); S.finish(g, i % 2, "test"); run(g, 5.1); } assert.equal(S.sideOf(g, g.people[0]), 1 - was); assert.ok(g.people.every(p => p.money === 900)); });
test("bots finish whole matches on every map, and either side can win", () => {
  for (const m of M.MAPS) { const wins = [0, 0]; for (let k = 0; k < 3; k++) { const g = S.create({ map: m.id, watch: true, random: dice(11 + k * 97) }), b = B.create(g); for (let i = 0; i < 60 * 60 * 25 && g.phase !== "over"; i++) { S.step(g, B.inputs(g, b, DT, {}), DT); for (const e of g.events) if (e.type === "end") wins[e.side]++; g.events.length = 0; } assert.equal(g.phase, "over", m.id); assert.equal(Math.max(...g.score), g.first); } assert.ok(wins[0] && wins[1], m.id + " " + wins); }
});
