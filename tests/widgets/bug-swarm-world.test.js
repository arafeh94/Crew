// Tests for Bug Swarm's map (world.js) and its enemies' behaviours (game.js). Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-swarm");
const W = require(path.join(dir, "world.js"));
const G = require(path.join(dir, "game.js"));
const D = require(path.join(dir, "data.js"));

test("the same seed makes the same map; another seed another one", () => {
  const a = W.chunk(5, 2, -3), b = W.chunk(5, 2, -3), c = W.chunk(6, 2, -3);
  assert.deepEqual(a, b);
  assert.notDeepEqual(a, c);
});

test("the map has every kind of thing, and every area", () => {
  const types = new Set(), areas = new Set();
  for (let x = -12; x <= 12; x++) for (let y = -12; y <= 12; y++) { W.chunk(1, x, y).forEach(o => types.add(o.type)); areas.add(W.biome(1, x, y)); }
  for (const t of ["tree", "pine", "rock", "mountain", "bush", "grass", "flower", "pond"]) assert.ok(types.has(t), t);
  assert.deepEqual([...areas].sort(), ["forest", "meadow", "rocky"]);
});

test("nothing solid where a run starts, and solid things don't overlap in a square", () => {
  for (let seed = 1; seed < 30; seed++) {
    const w = W.make(seed);
    assert.equal(w.near(0, 0, 120).length, 0, "seed " + seed);
  }
  for (let x = -6; x <= 6; x++) for (let y = -6; y <= 6; y++) {
    const solids = W.chunk(3, x, y).filter(o => o.solid);
    for (let i = 0; i < solids.length; i++) for (let j = i + 1; j < solids.length; j++)
      assert.ok(Math.hypot(solids[i].x - solids[j].x, solids[i].y - solids[j].y) > solids[i].r + solids[j].r, `${x},${y}`);
  }
});

test("push moves things out of what's solid, and leaves open ground alone", () => {
  const w = W.make(4);
  let solid = null;
  for (let x = 1; x < 10 && !solid; x++) solid = W.chunk(4, x, 0).find(o => o.solid);
  const o = { x: solid.x + 1, y: solid.y };
  assert.ok(w.push(o, 12));
  assert.ok(Math.hypot(o.x - solid.x, o.y - solid.y) >= solid.r + 12 - 1e-9);
  const open = { x: 0, y: 0 };
  assert.equal(w.push(open, 12), false);
  assert.deepEqual(open, { x: 0, y: 0 });
});

test("players walk round trees and rocks instead of through them", () => {
  const s = G.create({ seed: 4, length: 300, players: [{ id: "a", character: "frontend" }] });
  let solid = null;
  for (let x = 1; x < 10 && !solid; x++) solid = W.chunk(4, x, 0).find(o => o.solid && o.type !== "mountain");
  const p = s.players[0];
  p.x = solid.x - solid.r - 40; p.y = solid.y;
  p.weapons = {};
  for (let i = 0; i < 60; i++) { s.bugs = []; s.spawnDebt = 0; G.input(s, "a", 1, 0); G.step(s); s.events = []; }
  for (let i = 0; i < 5; i++) assert.ok(Math.hypot(p.x - solid.x, p.y - solid.y) >= solid.r + G.PLAYER_R - 0.5);
});

const one = (kind, o = {}) => {
  const s = G.create({ seed: 11, length: 600, players: [{ id: "a", character: "backend" }] });
  s.players[0].weapons = {};
  s.spawnDebt = -1e9; s.nextMiniboss = 1e9; s.waves = 9; s.bossesSpawned = 2;
  s.t = s.length * (D.BUGS[kind].after || 0);
  const b = { id: 999, kind, x: o.x ?? 300, y: o.y ?? 0, r: D.BUGS[kind].r, hp: 999, maxHp: 999, dmg: 1, speed: D.BUGS[kind].speed, xp: 1, slow: 0, blink: false, born: 0, dead: false, cd: {},
    key: null, summary: null, timer: o.timer ?? 1, timer2: 6, hitAt: -9, tpAt: -9, charge: false, dashing: 0, dir: null, spin: 1, ring: 0, final: !!o.final };
  s.bugs.push(b);
  return { s, b, p: s.players[0] };
};
const run = (s, seconds) => { for (let i = 0; i < seconds * 30; i++) { s.players.forEach(p => p.hp = p.maxHp); G.step(s); s.events = []; } };

test("every swarm kind turns up over a run", () => {
  const s = G.create({ seed: 3, length: 300, players: [{ id: "a", character: "frontend" }] });
  const seen = new Set();
  // the swarm is cleared every second, as if squashed, so new bugs keep coming
  for (let i = 0; i < 300 * 30; i++) { s.players.forEach(p => p.hp = p.maxHp); G.step(s); s.bugs.forEach(b => seen.add(b.kind)); s.events = []; if (i % 30 === 0) s.bugs = []; }
  for (const k of D.SWARM) assert.ok(seen.has(k), k);
});

test("a race condition rushes in bursts", () => {
  const { s, b } = one("race", { timer: 0.01 });
  const x0 = b.x;
  run(s, 0.3);
  assert.ok(x0 - b.x > D.BUGS.race.speed * 0.3 * 2, "it dashed");
});

test("a null pointer keeps its distance and shoots; one shot at a time lands", () => {
  const { s, b, p } = one("nullptr", { x: 150, timer: 0.01 });
  run(s, 0.1);
  assert.ok(s.foes.length >= 1, "it shot");
  assert.ok(b.x > 150, "it backed off");
  s.foes = [];
  for (let i = 0; i < 5; i++) s.foes.push({ id: i, x: p.x, y: p.y, vx: 0, vy: 0, r: 6, dmg: 10, life: 1 });
  const hp = p.hp = p.maxHp;
  G.step(s);
  assert.equal(p.hp, hp - 10);
});

test("a deadlock shrugs off small hits and can't be pushed back", () => {
  const { s, b, p } = one("deadlock", { x: 60 });
  p.weapons = { review: 1 };
  const hp = b.hp;
  run(s, 1);
  const st = G.weaponStats("review", 1, p);
  assert.ok(hp - b.hp <= Math.ceil(1 / st.tick) * Math.max(1, st.dmg - D.BUGS.deadlock.armor) + 1e-9);
});

test("a Heisenbug jumps away when hit", () => {
  const { s, b, p } = one("heisen", { x: 60 });
  p.weapons = { review: 1 };
  const before = { x: b.x, y: b.y };
  G.step(s);
  const log = s.events.filter(e => e.k === "tp");
  assert.equal(log.length, 1);
  assert.ok(Math.hypot(b.x - before.x, b.y - before.y) > 60);
});

test("scope creep drops more bugs as it goes", () => {
  const { s } = one("creep", { timer: 0.01 });
  run(s, 0.1);
  assert.equal(s.bugs.filter(b => b.kind === "swarm").length, 2);
});

test("an infinite loop circles instead of walking straight in", () => {
  const { s, b } = one("loop");
  run(s, 1);
  assert.ok(Math.abs(b.y) > 30, "it went round");
});

test("a task winds up, then rushes; an epic shoots rings and calls in bugs", () => {
  const t = one("miniboss", { timer: 0.5 });
  G.step(t.s);
  assert.equal(t.b.charge, true);
  run(t.s, 0.6);
  assert.ok(t.b.dashing > 0);
  const e = one("boss", { timer: 0.01, final: true });
  e.b.timer2 = 0.01;
  G.step(e.s);
  assert.equal(e.s.foes.length, 18);
  assert.equal(e.s.bugs.filter(b => b.kind === "swarm").length, 6);
});

test("sprint review: a ring of bugs closes in round every player", () => {
  const s = G.create({ seed: 2, length: 100, players: [{ id: "a", character: "frontend" }, { id: "b", character: "qa" }] });
  const log = [];
  for (let i = 0; i < 31 * 30; i++) { s.players.forEach(p => p.hp = p.maxHp); G.step(s); log.push(...s.events); s.events = []; }
  assert.equal(log.filter(e => e.k === "wave").length, 1);
});
