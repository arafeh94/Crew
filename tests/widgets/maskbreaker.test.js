// Maskbreaker: the rules of a fight, and that live matches stay the same on every PC over a bad connection.
const test = require("node:test"), assert = require("node:assert/strict"), path = require("node:path");
const DIR = path.join(__dirname, "../../src/Crew.App/WidgetGallery/maskbreaker/"), D = require(DIR + "fighters.js"), S = require(DIR + "sim.js"), Bot = require(DIR + "bot.js"), R = require(DIR + "room.js"), Match = require(DIR + "match.js");
const { F, ST, G, PH } = S, rng = seed => () => (seed = (seed * 1103515245 + 12345) & 0x7fffffff) / 0x7fffffff;
/** A fight past the intro, the two `gap` apart. */
function fight(a, b, gap = 6500) { const s = S.create({ a: D.index(a), b: D.index(b), need: 2 }); while (s[G.phase] !== PH.fight) S.tick(s, 0, 0); s[S.at(0) + F.x] = -gap / 2; s[S.at(1) + F.x] = gap / 2; return s; }
/** Plays [buttons of the first, frames, buttons of the second] lines and returns what happened. */
function run(s, ...lines) { const ev = []; for (const [a, n, b = 0] of lines) for (let i = 0; i < n; i++) S.tick(s, a, b, ev); return ev; }
const hp = (s, i) => S.get(s, i, "hp"), did = (ev, k) => ev.some(e => e.k === k);

test("every fighter has the shared blows and three specials, a full power and whole numbers", () => {
  for (const f of D.F) { assert.deepEqual(["jab", "throw", "super", "upper"].map(k => f.moves[f.at[k]].id), ["jab", "throw", "super", "upper"]); assert.equal(f.specials.length, 4, f.id); assert.equal(new Set(f.specials.map(m => m.cmd + m.btn)).size, 4); for (const m of f.moves) for (const h of m.hits) for (const k in h) assert.ok(Number.isInteger(h[k]) && h.at + h.len < m.all, `${f.id} ${m.id} ${k}`); }
});
test("blocking: low blows need a crouch, overheads need standing, throws can't be blocked", () => {
  for (const [name, btn, guard, blocked] of [["heavy", S.H, S.B, 1], ["heavy", S.H, S.B | S.D, 1], ["sweep", S.D | S.K, S.B, 0], ["sweep", S.D | S.K, S.B | S.D, 1], ["over", S.R | S.H, S.B | S.D, 0], ["over", S.R | S.H, S.B, 1], ["throw", S.P | S.B, S.B, 0]]) {
    const s = fight("varrok", "tamba", 5600), ev = run(s, [0, 4, guard], [btn, 4, guard], [0, 60, guard]); assert.equal(did(ev, "block"), !!blocked, name + " against " + guard); assert.equal(hp(s, 1) < 960, !blocked, name); }
});
test("a jab goes over a crouching fighter; a fighter who isn't in reach isn't hit", () => {
  let s = fight("tamba", "varrok"); run(s, [0, 3, S.D], [S.P, 3, S.D], [0, 25, S.D]); assert.equal(hp(s, 1), 1000); s = fight("tamba", "varrok", 14000); run(s, [S.P, 3], [0, 25]); assert.equal(hp(s, 1), 1000);
});
test("a combo: jab, cross and hook, or a special from a blow that landed", () => {
  const s = fight("tamba", "varrok", 5600), ev = run(s, [S.P, 2], [0, 10], [S.P, 2], [0, 10], [S.H, 2], [0, 40]); assert.equal(Math.max(...ev.filter(e => e.k === "hit").map(e => e.n)), 3);
  const t = fight("tamba", "varrok", 5600), e2 = run(t, [S.P, 2], [0, 6], [S.L, 2], [0, 2], [S.R, 2], [S.P, 3], [0, 40]); assert.ok(e2.some(e => e.k === "move" && D.F[0].moves[e.n].id === "sunstrike")); assert.equal(e2.filter(e => e.k === "hit").length, 2);
});
test("commands follow the side a fighter looks to, and full power asks for a full bar", () => {
  const s = fight("varrok", "tamba", 12000), ev = run(s, [0, 2, S.R], [0, 2], [0, 2, S.L], [0, 3, S.P], [0, 5]); assert.ok(ev.some(e => e.who === 1 && e.k === "move" && D.F[0].moves[e.n].id === "sunstrike"));
  assert.ok(!did(run(s, [0, 90], [S.P | S.K, 3], [0, 60]), "super")); s[S.at(0) + F.power] = S.POWER; assert.ok(did(run(s, [S.P | S.K, 3], [0, 3]), "super")); assert.equal(S.get(s, 0, "power"), 0);
});
test("a mask breaks once, staggers its owner, and then blows hurt more", () => {
  const hit = broken => { const s = fight("varrok", "tamba", 6000); s[S.at(1) + F.mask] = broken ? 0 : 10; s[S.at(1) + F.broken] = broken; const ev = run(s, [S.H, 3], [0, 40]); return [1000 - hp(s, 1), ev.filter(e => e.k === "break").length, S.get(s, 1, "st")]; };
  const [a, n, st] = hit(0), [b, m] = hit(1); assert.equal(n, 1); assert.equal(m, 0); assert.equal(st, ST.reel); assert.ok(b > a);
});
test("Tamba's guard catches a blow and answers it; blocked blows warm the gold", () => {
  const s = fight("tamba", "varrok", 6000), ev = run(s, [S.D, 2], [0, 1], [S.L, 2, 0], [S.B, 3, S.H], [0, 50]); assert.ok(did(ev, "parry")); assert.ok(hp(s, 1) < 1000); assert.equal(hp(s, 0), 1000);
  const t = fight("tamba", "varrok", 6000); run(t, [S.B, 5], [S.B, 3, S.H], [S.B, 40]); assert.equal(S.get(t, 0, "heat"), 1);
});
test("Varrok's chain pulls them in, and small blows don't stop his own", () => {
  const s = fight("varrok", "tamba", 16000), ev = run(s, [S.L, 2], [0, 2], [S.R, 2], [S.P, 3], [0, 50]); assert.ok(did(ev, "hit")); assert.ok(Math.abs(S.get(s, 1, "x") - S.get(s, 0, "x")) < 7000);
  const t = fight("varrok", "tamba", 6000), e2 = run(t, [S.H, 3], [0, 1, 0], [0, 3, S.P], [0, 40]); assert.ok(did(e2, "soak")); assert.ok(hp(t, 1) < 1000);
});
test("two throws at once break apart", () => { const s = fight("tamba", "tamba", 5400), ev = run(s, [S.P | S.B, 3, S.P | S.B], [0, 40]); assert.ok(did(ev, "tech")); assert.equal(hp(s, 0) + hp(s, 1), 2000); });
test("fighters face each other, stay in the court and never stand in one another", () => {
  const r = rng(5), s = fight("ilse", "rusk"); for (let n = 0; n < 9000; n++) { if (n % 7 === 0) run.a = [r() * 256 | 0, r() * 256 | 0]; S.tick(s, ...run.a); const x = S.get(s, 0, "x"), y = S.get(s, 1, "x"); assert.ok(Math.abs(x) <= S.WALL && Math.abs(y) <= S.WALL); for (const i of [0, 1]) for (const k of ["hp", "mask", "power"]) assert.ok(S.get(s, i, k) >= 0); if (s[G.phase] === PH.over) { s.set(fight("ilse", "rusk")); } }
});
test("every pair plays to an end with bots, and hard beats easy", () => {
  let won = 0; const r = rng(3); for (let a = 0; a < 6; a++) for (let b = 0; b < 6; b++) { const s = S.create({ a, b, need: 2 }), x = Bot.create(0, "hard", r), y = Bot.create(1, "easy", r); let n = 0; while (s[G.phase] !== PH.over && n++ < 60 * 400) S.tick(s, x(s), y(s)); assert.equal(s[G.phase], PH.over); won += s[G.won] === 0; } assert.ok(won > 28, won + " of 36");
});
test("the same buttons give the same fight, also from a copy taken halfway", () => {
  const go = (s, r, n) => { for (let i = 0; i < n; i++) S.tick(s, r[i % r.length], r[(i * 3) % r.length]); return s; }, r = Array.from({ length: 997 }, rng(9)).map(v => v * 256 | 0), a = go(S.create({ a: 0, b: 1 }), r, 997), c = new Int32Array(a); go(a, r, 997); go(c, r, 997); assert.equal(S.hash(a), S.hash(c));
});

test("messages off the network are checked", () => {
  const read = m => R.read(JSON.stringify(m)); assert.equal(read({ t: "start", g: 1, a: { id: "a", f: 1 }, b: { id: "a", f: 2 } }), null); assert.equal(read({ t: "start", a: { id: "a" } }), null);
  assert.deepEqual(read({ t: "in", g: 1, n: 5, s: [1, 999, "x"], v: 4000 }), { t: "in", g: 1, n: 5, s: [1, 255, 0], v: 999 }); assert.equal(read({ t: "in", n: 1, s: Array(9999).fill(1) }).s.length, R.MOST);
  assert.deepEqual(read({ t: "setup", mode: "x", need: 9, order: ["a", "a", "b", "<"], wins: { a: 3, z: 1 }, out: ["q"] }), { t: "setup", mode: "stay", need: 2, order: ["a", "b"], wins: { a: 3 }, out: [], champion: "" });
});
test("who fights next: the winner stays on, or a cup", () => {
  let s = R.gather(R.setup({}), ["a", "b", "c"]); assert.deepEqual(R.next(s), ["a", "b"]); s = R.after(s, "b", "a"); assert.deepEqual(R.next(s), ["b", "c"]); assert.equal(s.wins.b, 1); s = R.after(s, "b", "c"); assert.deepEqual(R.next(s), ["b", "a"]); assert.deepEqual(R.gather(s, ["c", "a"]).order, ["a", "c"]);
  s = R.setup({ mode: "cup", order: ["a", "b", "c", "d"] }); s = R.after(s, "b", "a"); assert.deepEqual(R.next(s), ["c", "d"]); s = R.after(s, "c", "d"); assert.deepEqual(R.next(s), ["b", "c"]); s = R.after(s, "c", "b"); assert.equal(s.champion, "c"); assert.deepEqual(R.next(s), ["a", "b"]);
});

/** A room of PCs on wires: each message late by `late` ms and some more, "in" messages may get lost or overtake. */
function table(names, { late = 45, shake = 25, lose = .08, fighters = {} } = {}) {
  let now = 0; const r = rng(11), pcs = [], wire = [], RELAY = new Set(["ready", "in", "need", "more", "sum"]);
  const post = (to, m, from) => { const fast = m.t === "in"; if (fast && r() < lose) return; const t = now + late + (fast ? r() * shake : 0); if (!fast) to.slow = Math.max(to.slow || 0, t); wire.push([fast ? t : to.slow, to, JSON.stringify({ ...m, from })]); };
  names.forEach((id, i) => {
    let on; const host = i === 0, pc = { id, log: [], ev: [], held: 0, r: rng(i + 21) }, here = () => pcs.filter(p => !p.gone);
    const net = { role: host ? "host" : "guest", connecting: () => 0, refresh() {}, setState(s) { pc.state = s; }, leave() { pc.gone = true; pcs[0].hear({ t: "leave", from: id }); pcs[0].fire("change"); }, players: () => here().map(p => ({ id: p.id, name: p.id, f: p.f || 0, host: p === pcs[0], ready: p === pcs[0] || !!p.ready, state: "open" })),
      broadcast(m) { if (host) for (const p of here()) { if (p !== pc) post(p, m, id); } else { if (m.t === "ready") { pc.ready = m.ready; pc.f = m.f; } post(pcs[0], m, id); } } };
    pc.hear = m => { if (host && RELAY.has(m.t)) for (const p of here()) if (p !== pc && p.id !== m.from) post(p, m, m.from); on("message", m); }; pc.fire = e => on(e); pcs.push(pc); pc.f = D.index(fighters[id] || "tamba");
    pc.L = Match.room({ party: f => { on = f; return net; }, me: { id, name: id }, fighter: () => pc.f, input: () => pc.held, now: () => now, on: (e, d) => { pc.log.push(e === "match" ? d[0] : e); if (e === "match" && d[0] === "seen") pc.ev.push(...d[1]); if (e === "result") pc.result = d; } });
  });
  pcs[0].fire("change");
  const step = ms => { for (const end = now + ms; now < end;) { now += 8; for (let i = 0; i < wire.length;) if (wire[i][0] <= now) { const [, to, text] = wire.splice(i, 1)[0], m = R.read(text); assert.ok(m, text.slice(0, 90)); if (!to.gone) to.hear(m); } else i++; for (const p of pcs) if (!p.gone) { if (p.r() < .12) p.held = p.bot ? p.bot(p.L.match.s) : p.r() * 256 | 0; if (p.L.match) p.L.match.pump(now); } } };
  return { pcs, step, ready: () => { for (const p of pcs.slice(1)) p.L.ready(true); step(400); } };
}
const calm = (pcs, step) => { for (const p of pcs) { p.r = () => 1; p.held = 0; } step(600); };

test("two PCs and a watcher see the same fight over a bad connection, without waiting", () => {
  const { pcs, step, ready } = table(["a", "b", "c"], { fighters: { a: "tamba", b: "varrok" } }), [a, b, c] = pcs; step(200); assert.match(a.L.problem(), /Waiting for b/); ready(); assert.equal(a.L.problem(), ""); assert.ok(a.L.begin()); step(20000);
  assert.ok(a.L.match.rolled > 30, "it did go back"); assert.ok(a.L.match.s[0] > 1050, "frames in 20 s: " + a.L.match.s[0]); assert.ok(Math.abs(a.L.match.s[0] - b.L.match.s[0]) < 8); assert.equal(c.L.match.mine, -1); assert.equal(b.L.match.mine, 1); calm(pcs, step);
  const n = Math.min(...pcs.map(p => p.L.match.s[0])); for (const p of pcs) assert.ok(!p.log.includes("drift")); assert.equal(hp(a.L.match.s, 0), hp(b.L.match.s, 0)); assert.equal(hp(a.L.match.s, 1), hp(c.L.match.s, 1)); assert.ok(n > 1000);
});
test("a match ends the same for everyone, and the next two are up", () => {
  const { pcs, step, ready } = table(["a", "b", "c"], { fighters: { a: "varrok", b: "rusk" }, late: 30 }), [a, b, c] = pcs; ready(); a.L.begin(); step(100); for (const [i, p] of [a, b].entries()) { const f = Bot.create(i, i ? "easy" : "hard", p.r); p.r = rng(4); let last = -1; p.bot = s => f(s); } pcs.forEach(p => { p.r = (r => () => r() * .1)(rng(4)); }); delete c.bot;
  for (let k = 0; k < 60 && !pcs.every(p => p.result); k++) step(5000); for (const p of pcs) { assert.ok(p.result, p.id); assert.equal(p.result.won?.id, a.result.won?.id); assert.ok(!p.log.includes("drift")); } step(200); assert.deepEqual(c.L.setup, a.L.setup); assert.equal(a.L.setup.order[1], "c"); assert.ok(a.L.begin()); step(500); assert.equal(c.L.match.mine, 1); assert.equal(c.L.match.g, 2);
});
test("someone who leaves gives the match away, also when the host only watches", () => {
  const { pcs, step, ready } = table(["h", "b", "c"]), [h, b, c] = pcs; ready(); h.L.change({ order: ["b", "c", "h"] }); step(200); h.L.begin(); step(3000); b.L.leave(); step(500); for (const p of [h, c]) { assert.equal(p.result.won.id, "c"); assert.ok(p.result.walked); } assert.equal(h.state, "open");
});
test("a PC that drifts apart stops the match on both", () => { const { pcs: [a, b], step, ready } = table(["a", "b"]); ready(); a.L.begin(); step(4000); b.L.match.s[S.at(0) + F.wins] += 1; step(6000); assert.ok(a.log.includes("drift") && b.log.includes("drift")); });
test("a dead line only pauses the fight; it goes on when the buttons arrive", () => { const { pcs: [a, b], step, ready } = table(["a", "b"], { lose: .6 }); ready(); a.L.begin(); step(15000); assert.ok(a.L.match.s[0] > 500 && !a.log.includes("drift") && !b.log.includes("drift")); });
