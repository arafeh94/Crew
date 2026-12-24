// Tidekeep's live matches: what may come off the network, who sits where, and that every PC keeps the same match.
const test = require("node:test"), assert = require("node:assert/strict"), path = require("node:path");
const D = path.join(__dirname, "../../src/Crew.App/WidgetGallery/tidekeep/"), Maps = require(D + "maps.js"), Sim = require(D + "sim.js"), R = require(D + "room.js"), Match = require(D + "match.js");
const read = m => R.read(JSON.stringify(m)), seats = (...t) => t.map(([id, team, bot]) => ({ id, name: id, team, bot: bot || "", colour: 0 }));

test("orders off the network are checked", () => {
  assert.equal(read({ t: "orders", c: [{ t: "left" }, { t: "build", k: "keep", x: 1, y: 1 }, { t: "build", k: "constructor" }, { t: "train", k: "wall" }, { t: "move", ids: [] }, { t: "move", ids: ["1"] }, { t: "hold", ids: Array(251).fill(1) }, null] }), null);
  assert.deepEqual(read({ t: "orders", c: [{ t: "move", ids: [3, 3], x: 900, y: -4, z: 1 }, { t: "build", k: "farm", x: 3.4, y: 9 }, { t: "tax", n: 9 }] }).c, [{ t: "move", ids: [3], x: Maps.N - .01, y: 0 }, { t: "build", k: "farm", x: 3, y: 9 }, { t: "tax", n: 3 }]);
  assert.deepEqual(read({ t: "turn", n: 4, c: [[2, { t: "left" }], [9, { t: "food", n: 1 }], "x"] }).c, [[2, { t: "left" }], [3, { t: "food", n: 1 }]]);
});
test("a setup is made whole: known map and rules, one seat each, a colour each", () => {
  const s = R.setup({ map: "mars", goods: "all", tides: 4, peace: 7, slots: [...seats(["a", 1], ["a", 2], ["b", 9]), { bot: "hard" }, { bot: "no" }] });
  assert.equal(s.map, "skerries"); assert.equal(s.goods, "normal"); assert.equal(s.tides, "normal"); assert.equal(s.peace, 3000); assert.deepEqual(s.slots.map(x => x.id || x.bot), ["a", "b", "hard"]); assert.equal(new Set(s.slots.map(x => x.colour)).size, 3);
  assert.match(R.problem(R.setup({ slots: seats(["a", 1], ["b", 1]) })), /same team/); assert.match(R.problem(R.setup({ slots: seats(["a", 1]) })), /Add a bot/);
});
test("a newcomer takes a bot's place when it is full; someone who left gives theirs up", () => {
  const p = (...n) => n.map(id => ({ id, name: id })), full = R.setup({ slots: seats(["a", 1], ["", 2, "easy"], ["", 2, "easy"], ["", 1, "easy"]) }).slots;
  const s = R.seat(full, p("a", "b")); assert.equal(s.length, 4); assert.ok(s.some(x => x.id === "b")); assert.equal(s.filter(x => x.bot).length, 2); assert.equal(new Set(s.map(x => x.colour)).size, 4);
  assert.deepEqual(R.seat(R.seat([], p("a", "b", "c")), p("a", "c")).map(x => x.id), ["a", "c"]);
});
test("peace keeps the sea up until it ends", () => {
  const w = Sim.create({ map: "skerries", seed: 1, goods: "few", tides: "fast", peace: 3000, players: [{ name: "a", team: 1 }, { name: "b", team: 2 }] });
  assert.deepEqual(Sim.tide(w, 0), { low: false, left: 3000 }); for (let t = 0; t < 3000; t++) assert.equal(Sim.tide(w, t).low, false); assert.deepEqual(Sim.tide(w, 3000), { low: true, left: w.lowFor }); assert.equal(Sim.tide(w, 3000 + w.lowFor).low, false);
});

/** A room of PCs joined by wires that carry text, each message late by its own number of steps but in order. */
function table(names, setup) {
  let now = 0; const pcs = [], wire = [], post = (to, from, m, late) => wire.push([now + late, to, JSON.stringify({ ...m, from })]);
  names.forEach((id, i) => {
    let on; const pc = { id, log: [], gone: false }, host = i === 0, late = 20 + i * 45;
    const here = () => pcs.filter(p => !p.gone);
    const net = { role: host ? "host" : "guest", connecting: () => 0, setState(s) { pc.state = s; }, leave() { pc.gone = true; pcs[0].hear({ t: "leave", from: id }); pcs[0].fire("change"); },
      players: () => here().map((p, j) => ({ id: p.id, name: p.id, host: j === 0, ready: j === 0 || !!p.ready, state: "open" })),
      broadcast(m) { if (!host) { if (m.t === "ready") pc.ready = m.ready; post(pcs[0], id, m, late); } else for (const p of here()) if (p !== pc) post(p, id, m, 20 + pcs.indexOf(p) * 45); } };
    pc.hear = m => on("message", m); pc.fire = e => on(e); pcs.push(pc);
    pc.L = Match.room({ party: f => { on = f; return net; }, me: { id, name: id }, setup, now: () => now, seed: () => 77, on: (e, d) => pc.log.push(e === "match" ? d[0] : e) });
  });
  pcs[0].fire("change");
  const step = n => { for (let k = 0; k < n; k++) { now += 20; for (let i = 0; i < wire.length;) if (wire[i][0] <= now) { const [, to, text] = wire.splice(i, 1)[0], m = R.read(text); assert.ok(m, "a message was dropped: " + text.slice(0, 80)); if (!to.gone) to.hear(m); } else i++; for (const p of pcs) if (!p.gone && p.L.match) p.L.match.pump(now); } };
  return { pcs, step };
}
/** Holds the host still until every message has landed, then every PC must be at the same tick with the same match. */
const same = (step, a, ...others) => { const h = a.L.match; h.paused = true; step(60); for (const p of others) { const w = p.L.match.w; assert.equal(w.tick, h.w.tick, p.id + "'s tick"); assert.equal(Sim.hash(w), Sim.hash(h.w), p.id + "'s match"); } h.paused = false; };

test("three people and a bot play one match, each giving orders; one leaves and a bot plays on", () => {
  const { pcs, step } = table(["a", "b", "c"], { goods: "plenty", tides: "fast", peace: 0, slots: [{ bot: "hard", team: 2 }] }), [a, b, c] = pcs; step(20);
  assert.deepEqual(b.L.setup, a.L.setup); assert.equal(a.L.setup.slots.length, 4); assert.match(a.L.problem(), /Waiting for b/); assert.equal(a.L.start(), false);
  b.L.team("b", 2); c.L.team("b", 1); b.L.ready(true); c.L.ready(true); step(20); assert.equal(a.L.setup.slots.find(s => s.id === "b").team, 2); assert.equal(b.L.start(), false); assert.ok(a.L.start()); step(60);
  assert.equal(a.state, "playing"); for (const p of pcs) { const M = p.L.match, [x, y] = M.w.homes[M.me]; assert.equal(M.w.players[M.me].name, p.id); assert.ok(M.say({ t: "build", k: "farm", x: x + 5, y: y + 3 })); assert.ok(M.say({ t: "train", k: "archer" })); assert.ok(M.say({ t: "move", ids: M.w.list.filter(e => !e.b && e.p === M.me).map(e => e.id), x: x + 6, y: y - 5 })); }
  step(1500); for (const p of pcs) { const M = p.L.match; assert.equal(M.w.players[M.me].count.farm, 1, p.id + "'s farm"); assert.equal(M.w.players[M.me].stats.trained, 1); } same(step, a, b, c);
  const seat = c.L.match.me; c.L.leave(); step(3000); assert.ok(a.log.includes("left")); assert.equal(b.L.match.w.players[seat].bot, "medium"); same(step, a, b); assert.ok(!a.log.includes("drift") && !b.log.includes("drift"));
  a.L.back(); step(20); assert.equal(b.L.match, null); assert.equal(a.state, "open"); assert.deepEqual(a.L.setup.slots.map(s => s.id || s.bot), ["hard", "a", "b"]); assert.ok(a.L.start());
});
test("a guest can't order someone else's troops, or give up their seat", () => {
  const { pcs: [a, b], step } = table(["a", "b"], { goods: "plenty", peace: 6000 }); b.L.team("b", 2); b.L.ready(true); step(20); assert.ok(a.L.start()); step(60); const w = a.L.match.w, u = w.list.find(e => !e.b && e.p === 0), x = u.x; assert.ok(b.L.match.say({ t: "move", ids: [u.id], x: x + 9, y: u.y })); b.L.net.broadcast({ t: "orders", c: [{ t: "left" }, { t: "tax", n: 0 }] }); step(60); assert.ok(Math.abs(u.x - x) < 1); assert.equal(w.players[1].bot, ""); assert.equal(w.players[1].tax, 0);
});
test("a PC that drifts apart stops the match on both", () => {
  const { pcs: [a, b], step } = table(["a", "b"], { peace: 6000 }); b.L.team("b", 2); b.L.ready(true); step(20); a.L.start(); step(200); b.L.match.w.players[0].coin += 5; step(1200); assert.ok(a.log.includes("drift") && b.log.includes("drift")); assert.ok(a.L.match.over && b.L.match.over);
});
test("eighty orders for a whole army still fit in the messages", () => {
  const sent = [], M = Match.create({ start: { ...R.setup({ slots: seats(["a", 1], ["b", 2]) }), seed: 1 }, me: "a", role: "host", now: 0, send: m => sent.push(m) }), ids = Array.from({ length: 160 }, (_, i) => 1e8 + i);
  for (let i = 0; i < 80; i++) M.say({ t: "amove", ids, x: 5, y: 5 }); for (let t = 0; t < 2000; t += 20) M.pump(t); assert.equal(M.pending.length, 0); assert.equal(sent.reduce((n, m) => n + m.c.length, 0), 80); for (const m of sent) assert.ok(read(m), "too long: " + JSON.stringify(m).length);
});
