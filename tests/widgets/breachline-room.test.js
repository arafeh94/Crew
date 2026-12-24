// Tests for Breachline with teammates (src/Crew.App/WidgetGallery/breachline/room.js): seats, what comes off the
// network, and a host and guests playing over a slow line that loses messages. Run: node --test tests/widgets/breachline-room.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "breachline");
const M = require(path.join(dir, "maps.js")), S = require(path.join(dir, "sim.js")), B = require(path.join(dir, "bot.js")), R = require(path.join(dir, "room.js"));
const dice = seed => () => (seed = (seed * 16807) % 2147483647) / 2147483647, DT = 1 / 60, FAST = new Set(["in", "snap"]);

/** A host and guests, with a line of `lag` steps each way that drops `loss` of the fast messages. */
function room(map, o = {}) {
  const lag = o.lag ?? 4, loss = o.loss ?? .05, rnd = dice(5), ids = ["host", "ana", "bo"].slice(0, 1 + (o.guests ?? 1)), players = ids.map((id, i) => ({ id, name: id, side: i === 1 ? "cutters" : "keepers" }));
  const msg = R.read(JSON.stringify({ t: "start", map, length: "short", level: "medium", friendly: "off", seats: R.seat(players, map) })); let now = 0; const wire = [];
  const post = (to, m) => { if (FAST.has(m.t) && rnd() < loss) return; wire.push({ at: now + lag + (FAST.has(m.t) ? Math.floor(rnd() * 3) : 0), to, text: JSON.stringify(m) }); };
  const g = R.create(msg, "host", dice(o.seed ?? 9)), bots = B.create(g), H = R.host(g, ids.slice(1)); if (o.still) g.people.forEach(p => p.bot = false);
  const guests = ids.slice(1).map(id => { const c = R.create(msg, id, dice(3)), C = R.guest(c, id, m => post("host", { ...m, from: id })); C.g = c; C.id = id; C.inp = null; C.seen = []; post("host", { t: "loaded", from: id }); return C; });
  const me = g.people.find(p => p.you), hosted = { g, H, me, guests, inp: null, seen: [] };
  hosted.run = (n, each) => { for (let i = 0; i < n; i++) { now++;
    for (let k = 0; k < wire.length; k++) if (wire[k].at <= now) { const w = wire.splice(k--, 1)[0], m = R.read(w.text); assert.ok(m, w.text.slice(0, 80)); if (w.to === "host") H.message(m); else guests.find(C => C.id === w.to).message(m); }
    if (H.ready() && g.phase !== "over") { const all = {}; if (hosted.inp) all[me.id] = hosted.inp; H.inputs(all); if (o.still) { } else B.inputs(g, bots, DT, all); S.step(g, all, DT); for (const m of H.after()) for (const C of guests) post(C.id, m); hosted.seen.push(...g.events); g.events.length = 0; }
    for (const C of guests) { C.step(C.inp || { yaw: C.me.yaw, pitch: 0 }); C.seen.push(...C.g.events); } if (each) each(i); } };
  return hosted;
}
const near = (a, b) => Math.hypot(a.x - b.x, a.y - b.y, a.z - b.z);

test("everyone sits on the side they picked while it has room", () => {
  const four = ["a", "b", "c", "d"].map(id => ({ id, name: id, side: "cutters" })); assert.deepEqual(R.seat(four, "coldwater").map(s => s.slot), [5, 6, 7, 8]); const n = M.byId("glasshouse").team; assert.deepEqual(R.seat(four, "glasshouse").map(s => s.slot), [n, n + 1, n + 2, 0]);
});
test("messages off the network are checked", () => {
  const read = m => R.read(JSON.stringify(m)); const i = read({ t: "in", n: 5, y: "x", p: 99, f: 7, s: -7, b: 9999, c: 1, v: -4 }); assert.deepEqual([i.p, i.f, i.s, i.b, i.v], [1.5, 1, -1, 127, 0]); assert.equal(read({ t: "act", buy: "constructor", pick: "gun", slot: 9 }).buy, null);
  assert.equal(R.event({ type: "shot", who: 44, gun: "kestrel" }, 10), null); assert.equal(R.event({ type: "shot", who: 1, gun: "toString" }, 10), null); assert.equal(R.event({ type: "nope" }, 10), null); assert.equal(read({ t: "start", map: "x", seats: [{ id: "a", slot: 77 }] }).seats[0].slot, 9);
  const x = room("coldwater"); x.run(30); const C = x.guests[0]; for (const s of [{}, { n: 1e9, p: "x", tw: 4, h: {}, sm: [[]], th: [[]], sp: [[["a"]]] }]) C.message(R.read(JSON.stringify({ t: "ev", l: [null, {}, { type: "glass", i: 999 }], s }))); C.step({ yaw: 0, pitch: 0 }); assert.ok(Number.isFinite(C.me.x));
});
test("the match waits until every guest has loaded", () => { const x = room("coldwater", { lag: 40 }); x.run(38); assert.equal(x.H.tick, 0); x.run(20); assert.ok(x.H.tick > 0); });
test("a guest moves at once, and both ends agree where they are", () => {
  for (const lag of [1, 4, 8]) { const x = room("coldwater", { still: true, lag }), C = x.guests[0], p = x.g.people[C.me.id]; x.run(450); assert.equal(C.g.phase, "live"); const from = { x: C.me.x, y: C.me.y, z: C.me.z }; C.inp = { yaw: -Math.PI / 2, pitch: 0, f: 1, s: 0 }; x.run(2); assert.ok(near(C.me, from) > .01, "moves before the host hears: " + near(C.me, from) + " " + C.me.floor); x.run(120); assert.ok(near(C.me, from) > 4); C.inp = { yaw: 1, pitch: 0 }; x.run(80); assert.ok(near(C.me, p) < .15, lag + " apart " + near(C.me, p)); }
});
test("a guest sees the others where they are", () => { const x = room("coldwater", { still: true }), C = x.guests[0]; x.run(450); x.inp = { yaw: Math.PI / 2, pitch: 0, f: 1 }; let worst = 0; x.run(100, i => { if (i > 20) worst = Math.max(worst, near(C.g.people[x.me.id], x.me)); }); assert.ok(worst < 1.4, "behind by " + worst); x.inp = null; x.run(60); assert.ok(near(C.g.people[x.me.id], x.me) < .05); });
test("a guest's shot counts when it was on target on their screen", () => {
  const x = room("coldwater", { still: true, lag: 5, loss: 0 }), C = x.guests[0], p = x.g.people[C.me.id], q = x.me, k = x.g.w.S; x.run(450); const put = (a, X, Z) => Object.assign(a, { x: X * k, z: Z * k, y: x.g.w.height(X * k, Z * k), vx: 0, vz: 0 }); put(p, 36, 39.5); put(q, 54, 37); x.run(60); assert.ok(near(C.me, p) < .1);
  x.g.rnd = () => 0; C.g.rnd = () => 0; let hits = 0, shots = 0; for (let i = 0; i < 6; i++) { q.hp = 100; x.inp = { yaw: i % 2 ? 0 : Math.PI, pitch: 0, f: 1 }; const n = x.seen.length; x.run(22); const t = C.g.people[q.id], dx = t.x - C.me.x, dz = t.z - C.me.z, aim = { yaw: Math.atan2(-dx, -dz), pitch: Math.atan2(t.y + 1.2 - S.eye(C.me), Math.hypot(dx, dz)) }; C.inp = { ...aim, fire: true }; x.run(1); C.inp = aim; x.run(24); const l = x.seen.slice(n); shots += l.filter(e => e.type === "shot" && e.who === p.id).length; hits += l.some(e => e.type === "hurt" && e.by === p.id) ? 1 : 0; }
  assert.equal(shots, 6, "every click is one shot"); assert.ok(hits >= 5, hits + " of 6 hit"); assert.ok(C.seen.some(e => e.type === "hurt" && e.by === C.me.id)); assert.equal(C.seen.filter(e => e.type === "shot" && e.who === C.me.id).length, 6, "shown once"); assert.equal(C.me.guns[2].ammo, p.guns[2].ammo);
});
test("a guest buys, throws and switches through the host", () => {
  const x = room("coldwater", { still: true }), C = x.guests[0], p = x.g.people[C.me.id]; x.run(30); p.money = 5000; C.buy("kestrel"); C.buy("smoke"); x.run(20); assert.equal(p.guns[1].id, "kestrel"); assert.equal(C.me.guns[1].id, "kestrel"); assert.equal(C.me.money, 5000 - S.GUNS.kestrel.price - S.GEAR.smoke.price);
  x.run(430); C.inp = { yaw: 0, pitch: .3, pick: "smoke" }; x.run(1); C.inp = { yaw: 0, pitch: .3 }; x.run(30); C.inp = { yaw: 0, pitch: .3, fire: true }; x.run(3); C.inp = { yaw: 0, pitch: .3 }; x.run(180); assert.equal(x.g.smokes.length, 1); assert.equal(C.g.smokes.length, 1); assert.equal(C.me.gear.smoke, 0); C.inp = { yaw: 0, pitch: 0, slot: 2 }; x.run(1); C.inp = { yaw: 0, pitch: 0 }; x.run(60); assert.equal(p.slot, 2); assert.equal(C.me.slot, 2);
});
test("someone who leaves is replaced by a bot", () => { const x = room("coldwater", { guests: 2 }); x.run(60); const p = x.H.leave("ana"); assert.ok(p.bot); x.run(60); assert.ok(x.guests[1].g.people[p.id].bot); });
test("whole matches with a guest end the same on both ends, on every map", () => {
  for (const m of M.MAPS) { const x = room(m.id, { guests: 2 }), size = []; let far = 0; x.run(60 * 60 * 30, i => { if (x.g.phase === "over") return; if (i % 60 === 0 && x.H.tick) { size.push(JSON.stringify(R.pack(x.g, 1, {}, [[], []])).length); for (const C of x.guests) for (const q of C.g.people) if (q.hp > 0 && x.g.people[q.id].hp > 0 && C.g.round === x.g.round && C.g.phase === "live") far = Math.max(far, near(q, x.g.people[q.id])); } });
    assert.equal(x.g.phase, "over", m.id); for (const C of x.guests) { assert.equal(C.g.phase, "over"); assert.deepEqual(C.g.score, x.g.score); assert.equal(C.seen.filter(e => e.type === "over").length, 1); assert.equal(C.seen.filter(e => e.type === "kill").length, x.seen.filter(e => e.type === "kill").length); assert.deepEqual(C.g.people.map(p => [p.k, p.d]), x.g.people.map(p => [p.k, p.d])); } assert.ok(Math.max(...size) < 9000, m.id + " " + Math.max(...size)); assert.ok(far < 3.5, m.id + " apart " + far); console.log(m.id, "largest picture", Math.max(...size), "bytes, furthest apart", far.toFixed(2)); }
});
