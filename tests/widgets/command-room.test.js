// Tests for the Command Room gallery widget (maps.js, sim.js, bot.js, room.js). Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const dir = "../../src/Crew.App/WidgetGallery/command-room/";
const Maps = require(dir + "maps.js"), S = require(dir + "sim.js"), Bot = require(dir + "bot.js"), Net = require(dir + "room.js");
const N = S.N;

const battle = (o = {}) => S.create({ map: "river", seed: 7, ore: 5000, win: "hq", players: [{ name: "A", team: 1 }, { name: "B", team: 2 }], ...o });
const run = (w, n, think) => { for (let i = 0; i < n && !w.over; i++) S.tick(w, [], think); return w; };
const own = (w, p, k) => w.list.filter(e => e.p === p && (!k || e.k === k));
/** Orders a building and waits for it, then puts it on the first place that takes it. */
function put(w, p, k) {
  S.command(w, p, { t: "make", k }); assert.equal(w.players[p].q.base && w.players[p].q.base.k, k, k + " was refused: " + S.blocked(w, p, k));
  for (let i = 0; i < 2000 && !w.players[p].q.base.ready; i++) S.tick(w, []);
  const hq = own(w, p, "hq")[0];
  for (let r = 1; r < 14; r++) for (let y = hq.y - r; y < hq.y + 4 + r; y++) for (let x = hq.x - r; x < hq.x + 4 + r; x++) if (S.canPlace(w, p, k, x, y)) { S.command(w, p, { t: "place", x, y }); return own(w, p, k).pop(); }
  assert.fail("no place for " + k);
}

test("every map is the same each time, and each start can walk to every other and to ore", () => {
  for (const m of Maps.LIST) {
    const a = Maps.build(m.id), b = Maps.build(m.id);
    assert.deepEqual([a.land, a.ore], [b.land, b.ore]);
    const seen = new Uint8Array(N * N), [sx, sy] = Maps.STARTS[0], todo = [[sx, sy]]; seen[sy * N + sx] = 1;
    while (todo.length) { const [x, y] = todo.pop(); for (const [i, j] of [[1, 0], [-1, 0], [0, 1], [0, -1]]) { const X = x + i, Y = y + j, t = Y * N + X; if (X < 0 || Y < 0 || X >= N || Y >= N || seen[t] || (a.land[t] && a.land[t] !== Maps.BRIDGE)) continue; seen[t] = 1; todo.push([X, Y]); } }
    for (const [x, y] of Maps.STARTS) {
      let near = 0; for (let t = 0; t < N * N; t++) if (a.ore[t] && seen[t] && (t % N - x) ** 2 + (Math.floor(t / N) - y) ** 2 < 400) near += a.ore[t];
      assert.ok(seen[y * N + x], `${m.id}: ${x},${y} is cut off`); assert.ok(near > 15000, `${m.id}: only ${near} ore near ${x},${y}`);
      for (let j = 0; j < 4; j++) for (let i = 0; i < 4; i++) assert.equal(a.land[(y + j) * N + x + i], 0, m.id);
    }
  }
});

test("a base grows step by step: needs, ore, a place near your own", () => {
  const w = battle({ ore: 9000 });
  assert.match(S.blocked(w, 0, "refinery"), /power/); assert.match(S.blocked(w, 0, "light"), /factory/);
  put(w, 0, "power"); assert.equal(w.players[0].ore, 8700);
  put(w, 0, "refinery"); assert.equal(own(w, 0, "harvester").length, 1);
  assert.equal(S.canPlace(w, 0, "power", 40, 7), false);              // far from everything of theirs
  put(w, 0, "barracks"); S.command(w, 0, { t: "make", k: "rifle" }); run(w, 40); assert.equal(own(w, 0, "rifle").length, 4);
  S.command(w, 0, { t: "make", k: "factory" }); const ore = w.players[0].ore; S.command(w, 0, { t: "cancel", k: "factory" }); assert.equal(w.players[0].ore, ore + 1500);
});

test("a harvester brings ore home by itself", () => {
  const w = battle(); put(w, 0, "power"); put(w, 0, "refinery"); const ore = w.players[0].ore; run(w, 900);
  assert.ok(w.players[0].ore > ore + 1000, `${w.players[0].ore - ore} in 90 s`);
});

test("units find the way over the bridge, and stand apart when they arrive", () => {
  const w = battle(), ids = own(w, 0).filter(e => !e.b).map(e => e.id); S.command(w, 0, { t: "move", ids, x: 45, y: 20 }); run(w, 700);
  for (const u of own(w, 0).filter(e => !e.b)) { assert.ok((u.x - 45) ** 2 + (u.y - 20) ** 2 < 16, `${u.k} stopped at ${u.x.toFixed(1)},${u.y.toFixed(1)}`); assert.equal(u.o.t, "idle"); }
  const t = own(w, 0, "light"); assert.ok((t[0].x - t[1].x) ** 2 + (t[0].y - t[1].y) ** 2 > .5);
});

test("nobody ever stands in water, rock or a building", () => {
  const w = battle({ players: [{ name: "A", team: 1, bot: "hard" }, { name: "B", team: 2, bot: "hard" }] });
  for (let i = 0; i < 2500; i++) { S.tick(w, [], Bot.think); if (i % 50 === 0) for (const u of w.list) if (!u.b) assert.ok(S.walk(w, Math.floor(u.x), Math.floor(u.y)), `${u.k} at ${u.x},${u.y}, tick ${i}`); }
});

test("tanks beat riflemen, rockets beat tanks, for the same ore", () => {
  const fight = (a, na, b, nb) => {
    const w = battle(); w.list.filter(e => !e.b).forEach(e => { w.by.delete(e.id); }); w.list = w.list.filter(e => e.b);
    const add = (p, k, n, x) => { for (let i = 0; i < n; i++) { const u = { ...proto(k), id: w.next++, p, x, y: 24 + i * .8 }; u.px = u.hx = u.x; u.py = u.hy = u.y; w.list.push(u); w.by.set(u.id, u); } };
    const proto = k => ({ b: false, k, dx: 0, dy: 1, ax: 0, ay: 1, hp: S.KINDS[k].hp, cd: 0, tg: 0, o: { t: "idle" }, still: 0, clear: false, load: 0 });
    add(0, a, na, 14); add(1, b, nb, 24); S.command(w, 0, { t: "amove", ids: own(w, 0, a).map(e => e.id), x: 24, y: 26 }); S.command(w, 1, { t: "amove", ids: own(w, 1, b).map(e => e.id), x: 14, y: 26 }); run(w, 600);
    return own(w, 0, a).length > own(w, 1, b).length ? a : b;
  };
  assert.equal(fight("light", 4, "rifle", 28), "light"); assert.equal(fight("rocket", 11, "light", 4), "rocket"); assert.equal(fight("rifle", 25, "rocket", 10), "rifle");
});

test("orders only move your own, and nonsense is ignored", () => {
  const w = battle(), theirs = own(w, 1, "light")[0], x = theirs.x;
  for (const c of [{ t: "move", ids: [theirs.id], x: 5, y: 5 }, { t: "attack", ids: [999], id: 5 }, { t: "make", k: "nope" }, { t: "place", x: 1, y: 1 }, { t: "sell", ids: own(w, 0, "hq").map(e => e.id) }, null]) S.command(w, 0, c);
  run(w, 30); assert.equal(theirs.x, x); assert.equal(own(w, 0, "hq").length, 1);
});

test("an engineer takes a damaged building, and only hurts a sound one", () => {
  const w = battle(), hq = own(w, 1, "hq")[0]; for (const e of own(w, 1)) if (!e.b) { w.by.delete(e.id); w.list.splice(w.list.indexOf(e), 1); }
  const send = () => { w.players[0].q.troops.push({ k: "engineer", left: 1, time: 1 }); };
  put(w, 0, "power"); put(w, 0, "barracks"); send(); run(w, 3); const e = own(w, 0, "engineer")[0]; e.x = hq.x - 1.5; e.y = hq.y + .5; S.command(w, 0, { t: "attack", ids: [e.id], id: hq.id }); run(w, 30);
  assert.equal(hq.p, 1); assert.equal(hq.hp, 2000); hq.hp = 1200; send(); run(w, 3); const f = own(w, 0, "engineer")[0]; f.x = hq.x - 1.5; f.y = hq.y + .5; S.command(w, 0, { t: "attack", ids: [f.id], id: hq.id }); run(w, 30);
  assert.equal(hq.p, 0); assert.deepEqual(w.over, { team: 1 });
});

test("the same orders give the same battle; bots play it to the end", () => {
  const o = { players: [{ name: "A", team: 1, bot: "medium" }, { name: "B", team: 2, bot: "hard" }, { name: "C", team: 1, bot: "easy" }, { name: "D", team: 2, bot: "medium" }] };
  const a = battle(o), b = battle(o), orders = i => i % 97 === 5 ? [[0, { t: "amove", ids: a.list.filter(e => e.p === 0 && !e.b).map(e => e.id), x: 40, y: 40 }]] : [];
  for (let i = 0; i < 4000; i++) { const c = orders(i); S.tick(a, c, Bot.think); S.tick(b, JSON.parse(JSON.stringify(c)), Bot.think); if (i % 200 === 0) assert.equal(S.hash(a), S.hash(b), "tick " + i); }
  for (const map of Maps.LIST) { const w = run(battle({ map: map.id, players: [{ name: "A", team: 1, bot: "hard" }, { name: "B", team: 2, bot: "easy" }] }), 30000, Bot.think); assert.ok(w.over, map.id + " never ended"); assert.equal(w.over.team, 1, map.id); }
});

test("someone who left is played on by a bot", () => {
  const w = battle(); S.tick(w, [[1, { t: "left" }]], Bot.think); run(w, 900, Bot.think); assert.ok(own(w, 1, "refinery").length);
});

test("messages off the network are checked", () => {
  const read = m => Net.read(JSON.stringify(m));
  assert.equal(read({ t: "orders", c: [{ t: "hack" }, { t: "make", k: "constructor" }] }), null);
  assert.deepEqual(read({ t: "orders", c: [{ t: "move", ids: [3], x: 900, y: -4, z: 1 }] }).c, [{ t: "move", ids: [3], x: 63.99, y: 0 }]);
  assert.deepEqual(read({ t: "turn", n: 4, c: [[1, { t: "left" }], [0, { t: "stop", ids: ["x"] }]] }).c, [[1, { t: "left" }]]);
  const s = Net.setup({ map: "mars", ore: 1, slots: [{ id: "a", name: "Sam", team: 1 }, { id: "a", team: 2 }, { bot: "hard", team: 9 }] });
  assert.deepEqual([s.map, s.ore, s.slots.length, s.slots[1].team], ["river", 5000, 2, 4]);
  assert.equal(Net.problem(s), ""); assert.match(Net.problem({ slots: s.slots.map(x => ({ ...x, team: 1 })) }), /same team/);
});

test("everything that can be made has a model, whole and inside its picture", () => {
  const M = require(dir + "models.js");
  for (const k of Object.keys(S.KINDS)) for (const part of M.tops(k) || k === "hq" ? ["", "top"] : [""]) {
    const o = M.get(k, part, 0), [left, up, right, down] = o.room; assert.ok(o.v.length > 300, k); let out = 0;
    for (let i = 0; i < o.v.length; i += 10) { const [p, q, z] = o.v.subarray(i, i + 3); for (let d = 0; d < (o.v.length && !S.KINDS[k].b || part ? 16 : 1); d++) { const c = Math.cos(d * Math.PI / 8), n = Math.sin(d * Math.PI / 8), x = p * c - q * n, y = p * n + q * c, X = (x - y) * 32, Y = (x + y) * 16 - z * M.TALL; assert.ok(Number.isFinite(X + Y), k); if (X < -left || X > right || Y < -up || Y > down) out++; } }
    assert.equal(out, 0, `${k} ${part}: ${out} corners outside its picture`);
  }
});

test("more factories make tanks faster: half as fast again for each", () => {
  const time = n => { const w = battle({ ore: 10000 }), P = w.players[0]; const own1 = w.list.find(e => e.p === 0 && e.k === "hq"); for (let i = 0; i < n; i++) { const f = { ...own1, id: w.next++, k: "factory", x: 20, y: 2 + i * 5, w: 4, h: 3, hp: 1600 }; w.list.push(f); w.by.set(f.id, f); } const p = { ...own1, id: w.next++, k: "power", x: 26, y: 2, w: 3, h: 2, hp: 800 }; for (let i = 0; i < 2; i++) w.list.push({ ...p, id: w.next++ }); S.count(w);
    S.command(w, 0, { t: "make", k: "heavy" }); let t = 0; while (P.q.tanks.length && t < 999) { S.tick(w, []); t++; } return t; };
  assert.deepEqual([time(1), time(2), time(3)], [160, 107, 80]);
});

/** Puts a unit on the map at once. */
const place = (w, p, k, x, y) => { const u = { b: false, k, id: w.next++, p, x, y, px: x, py: y, hx: x, hy: y, dx: 0, dy: 1, ax: 0, ay: 1, hp: S.KINDS[k].hp, cd: 0, tg: 0, o: { t: "idle" }, still: 0, clear: false, load: 0 }; w.list.push(u); w.by.set(u.id, u); return u; };
const clear = w => { for (const e of w.list) if (!e.b) w.by.delete(e.id); w.list = w.list.filter(e => e.b); };
const nations = (a, b) => ({ players: [{ name: "A", team: 1, nation: a }, { name: "B", team: 2, nation: b }] });

test("each nation has its own soldier and vehicle, and nobody else can make them", () => {
  for (const [n, T] of Object.entries(S.NATIONS)) {
    const w = battle(nations(n, "north")), P = w.players[0]; P.has = { barracks: 1, factory: 1, lab: 1, power: 1, refinery: 1, hq: 1 };
    assert.deepEqual(Object.keys(S.KINDS).filter(k => S.KINDS[k].nation === n), T.units);
    for (const k of Object.keys(S.KINDS).filter(k => S.KINDS[k].nation)) assert.equal(!/^Only/.test(S.blocked(w, 0, k)), T.units.includes(k), `${n} ${k}`);
    P.has.lab = 0; assert.match(S.blocked(w, 0, T.units[1]), /lab/); assert.match(S.blocked(w, 0, "barrage"), /lab/); assert.match(S.blocked(w, 0, "tower"), /lab/); assert.equal(S.blocked(w, 0, T.units[0]), "");
  }
});

test("a nation's strength works: armour, speed, training and power", () => {
  const lost = n => { const w = battle(nations("verdania", n)); clear(w); const t = place(w, 1, "heavy", 30, 12); place(w, 0, "hunter", 24, 12); run(w, 5); return S.KINDS.heavy.hp - t.hp; };
  assert.ok(Math.abs(lost("north") / lost("solvane") - .85) < .001);
  const went = n => { const w = battle(nations(n, "north")); clear(w); const t = place(w, 0, "light", 12, 14); S.command(w, 0, { t: "move", ids: [t.id], x: 30, y: 14 }); run(w, 30); return Math.hypot(t.x - 12, t.y - 14); };
  assert.ok(went("solvane") > went("north") * 1.15);
  const made = n => { const w = battle(nations(n, "north")); return put(w, 0, "power") && S.tick(w, []) && w.players[0].made; }; assert.equal(made("kestrel") - made("north"), S.KINDS.power.power * .5);
  assert.equal(S.drill({ nation: "verdania" }, "troops"), 1.3); assert.equal(S.drill({ nation: "verdania" }, "tanks"), 1);
});

test("a medic heals troops, a sapper blows up a building, lightning jumps on, the bastion mends itself", () => {
  let w = battle(); clear(w); const m = place(w, 0, "medic", 14, 14), r = place(w, 0, "rifle", 15, 14), t = place(w, 0, "light", 14, 16), foe = place(w, 1, "rifle", 60, 60); r.hp = 20; t.hp = 50; foe.hp = 5; run(w, 100); assert.equal(r.hp, S.KINDS.rifle.hp); assert.equal(t.hp, 50); assert.equal(foe.hp, 5); assert.ok(m.did > 0);
  w = battle(nations("solvane", "north")); clear(w); const hq = own(w, 1, "hq")[0], s = place(w, 0, "sapper", hq.x - 1.5, hq.y + .5); S.command(w, 0, { t: "attack", ids: [s.id], id: hq.id }); run(w, 30); assert.equal(hq.hp, S.KINDS.hq.hp - S.KINDS.sapper.bomb); assert.equal(own(w, 0, "sapper").length, 0);
  w = battle(nations("kestrel", "solvane")); clear(w); place(w, 0, "arc", 20, 12); const line = [0, 1, 2, 3].map(i => place(w, 1, "heavy", 24 + i * 1.5, 12)); for (let i = 0; i < 12 && line[0].hp === S.KINDS.heavy.hp; i++) S.tick(w, []); assert.deepEqual(line.map(e => e.hp < S.KINDS.heavy.hp), [true, true, true, false]);
  w = battle(); clear(w); const b = place(w, 0, "bastion", 14, 14); b.hp = 500; run(w, 100); assert.ok(b.hp > 550 && b.hp < 570, String(b.hp));
});

test("bots build the Lab and use their nation's units; a slot's nation is checked", () => {
  for (const n of Object.keys(S.NATIONS)) { const w = battle({ players: [{ name: "A", team: 1, nation: n, bot: "hard" }, { name: "B", team: 2, nation: "north" }], win: "all" }), made = new Set(); w.list.filter(e => e.p === 1 && e.k === "hq").forEach(e => { e.hp = 1e7; }); for (let i = 0; i < 9000 && !w.over; i++) { S.tick(w, [], Bot.think); for (const e of w.list) if (e.p === 0) made.add(e.k); } for (const k of ["lab", "tower", ...S.NATIONS[n].units]) assert.ok(made.has(k), `${n} never made ${k}`); }
  assert.deepEqual(Net.setup({ slots: [{ id: "a", name: "Sam", nation: "kestrel" }, { bot: "easy", nation: "constructor" }] }).slots.map(s => s.nation), ["kestrel", "north"]);
  assert.equal(Net.read(JSON.stringify({ t: "nation", nation: "toString" })), null); assert.equal(Net.read(JSON.stringify({ t: "nation", nation: "solvane" })).nation, "solvane");
});
