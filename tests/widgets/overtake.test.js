// Tests for Overtake (src/Crew.App/WidgetGallery/overtake): the maps, the driving, laps, race messages and the
// leaderboard. Run: node --test tests/widgets/overtake.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "overtake");
const T = require(path.join(dir, "tracks.js"));
const G = require(path.join(dir, "game.js"));
const R = require(path.join(dir, "room.js"));
const S = require(path.join(dir, "scores.js"));

const tracks = new Map(T.MAPS.map(m => [m.id, T.build(m)]));
const cedar = tracks.get("cedar-loop");

/** Someone who can drive: aims at the road ahead, slows for bends. off: which side of the road to keep to. */
function driver(g, off) {
  const v = G.speed(g), aim = g.track.at(g.s + 42 + v * 0.17, off || 0);
  const turn = Math.atan2(Math.sin(Math.atan2(aim.y - g.y, aim.x - g.x) - g.a), Math.cos(Math.atan2(aim.y - g.y, aim.x - g.x) - g.a));
  const bend = g.track.at(g.s + 30 + v * 0.35).bend, top = bend ? (g.track.map.grip < 6 ? 165 : 215) : 400;
  return { left: turn < -0.05, right: turn > 0.05, up: v < top, down: v > top + 25 };
}
function race(track, laps, seconds, off) {
  const g = G.create(track, laps, 0);
  G.start(g);
  for (let t = 0; t < seconds * 120 && g.mode === "run"; t++) G.step(g, G.STEP, driver(g, off), []);
  return g;
}

test("every map fits the screen, and its parts of the road keep apart", () => {
  for (const [id, t] of tracks) {
    for (const p of t.P) assert.ok(p.x > T.HALF && p.x < T.W - T.HALF && p.y > T.HALF - 14 && p.y < T.H - T.HALF, `${id} runs off the screen at ${p.x},${p.y}`);
    for (let i = 0; i < t.P.length; i += 6) for (let j = i; j < t.P.length; j += 6) {
      const along = Math.min(t.S[j] - t.S[i], t.len - t.S[j] + t.S[i]);
      if (along > 260) assert.ok(Math.hypot(t.P[i].x - t.P[j].x, t.P[i].y - t.P[j].y) > 2 * T.HALF + 20, `${id}: the road touches itself`);
    }
  }
});

test("nothing stands on the road or under the standings, and the slicks are on the road", () => {
  for (const [id, t] of tracks) {
    assert.ok(t.things.length >= 12, `${id} has things beside the road (${t.things.length})`);
    const [hx, hy] = t.map.hud;
    for (const [x, y] of [[hx, hy], [hx + T.HUD_W, hy], [hx, hy + T.HUD_H], [hx + T.HUD_W, hy + T.HUD_H], [hx, hy + T.HUD_H / 2], [hx + T.HUD_W, hy + T.HUD_H / 2]])
      assert.ok(t.project(x, y).d > T.HALF, `${id}: the standings cover the road`);
    for (const k of t.things) if (k.r) assert.ok(t.project(k.x, k.y).d - k.r >= T.HALF + 10, id);
    for (const k of t.slicks) assert.ok(t.project(k.x, k.y).d < T.HALF);
    assert.deepEqual(T.build(t.map).things, t.things, "the same on every PC");
  }
});

test("a driver gets round every map, in a sensible time and without being put back", () => {
  for (const [id, t] of tracks) {
    const g = race(t, 3, 150);
    assert.equal(g.mode, "done", `${id}: lap ${g.lap} after ${g.time.toFixed(0)} s`);
    assert.ok(g.best > 9 && g.best < 32, `${id}: a lap of ${g.best.toFixed(1)} s`);
    assert.deepEqual(g.events.filter(e => e.type === "reset" || e.type === "splash"), [], id);
    assert.equal(g.events.filter(e => e.type === "lap").length, 2);
    assert.ok(Math.abs(g.total - g.time) < 1e-9);
  }
});

test("the first lap counts from the grid's start line, not before it", () => {
  const g = G.create(cedar, 3, 3);
  assert.ok(g.p < 0);
  G.start(g);
  while (g.p < 50) G.step(g, G.STEP, driver(g), []);
  assert.equal(g.lap, 1);
  assert.equal(g.last, 0);
});

test("grid places don't overlap", () => {
  const cars = [0, 1, 2, 3].map(i => G.create(cedar, 3, i));
  for (const a of cars) for (const b of cars) if (a !== b) assert.ok(Math.hypot(a.x - b.x, a.y - b.y) > 28);
});

test("driving back over the line doesn't give a lap", () => {
  const g = G.create(cedar, 3, 0);
  G.start(g);
  for (let i = 0; i < 5; i++) {
    const p = cedar.at(T.LINE + 30); Object.assign(g, { x: p.x, y: p.y }); G.step(g, G.STEP, {}, []);
    const q = cedar.at(T.LINE - 30); Object.assign(g, { x: q.x, y: q.y }); G.step(g, G.STEP, {}, []);
  }
  assert.equal(g.lap, 1);
  assert.ok(g.p < 100);
});

test("cutting across to another part of the track gives nothing, and the car is put back", () => {
  const g = G.create(cedar, 3, 0);
  G.start(g);
  const far = { x: g.x + 60, y: 636 }; // straight down to the bottom straight, most of a lap ahead
  Object.assign(g, { x: far.x, y: far.y });
  for (let i = 0; i < 120 && !g.events.length; i++) G.step(g, G.STEP, {}, []);
  assert.equal(g.events[0].type, "reset");
  assert.equal(g.lap, 1);
  assert.ok(g.p < 200, "progress " + g.p);
  assert.ok(cedar.project(g.x, g.y).d < 1);
});

test("off the road is slow; the harbour's water puts you back", () => {
  const g = G.create(cedar, 3, 0);
  G.start(g);
  const p = cedar.at(700, 70);
  Object.assign(g, { x: p.x, y: p.y, a: p.a, s: 700, vx: Math.cos(p.a) * 300, vy: Math.sin(p.a) * 300 });
  G.step(g, G.STEP, { up: true }, []);
  assert.ok(g.off && G.speed(g) < 300);
  const harbour = tracks.get("harbour"), h = G.create(harbour, 3, 0);
  G.start(h);
  Object.assign(h, { x: 850, y: 200, s: harbour.project(760, 200).s });
  G.step(h, G.STEP, {}, []);
  assert.equal(h.events[0].type, "splash");
});

test("oil spins the car once per crossing and slows it", () => {
  const g = G.create(cedar, 3, 0), k = cedar.slicks[0];
  G.start(g);
  Object.assign(g, { x: k.x, y: k.y, a: k.a, s: cedar.project(k.x, k.y).s, vx: Math.cos(k.a) * 250, vy: Math.sin(k.a) * 250 });
  G.step(g, G.STEP, { up: true }, []); G.step(g, G.STEP, { up: true }, []);
  assert.equal(g.events.filter(e => e.type === "spin").length, 1);
  assert.ok(g.spin > 0 && G.speed(g) < 150);
});

test("cars that touch are pushed apart and the one behind slows down", () => {
  const g = G.create(cedar, 3, 0);
  G.start(g);
  g.vx = 250;
  const other = { x: g.x + 40, y: g.y + 2, a: g.a, vx: 0, vy: 0 };
  G.step(g, G.STEP, { up: true }, [other]);
  assert.ok(g.vx < 150, "speed " + g.vx);
  assert.equal(g.events[0].type, "bump");
  for (let i = 0; i < 60; i++) G.step(g, G.STEP, {}, [other]);
  assert.ok(Math.hypot(g.x + 11 - (other.x - 11), g.y - other.y) > 23);
});

test("a long gap passes on the clock without moving the car across the map", () => {
  const g = G.create(cedar, 3, 0);
  G.start(g); g.vx = 300;
  const x = g.x;
  G.advance(g, 5, {}, []);
  assert.ok(Math.abs(g.time - 5) < 0.02);
  assert.ok(g.x - x < 20);
});

test("times read as minutes, seconds and hundredths", () => {
  assert.equal(G.clock(75.214), "1:15.21");
  assert.equal(G.clock(9.05), "0:09.05");
  assert.equal(G.clock(59.999), "0:59.99");
  assert.equal(G.clock(41.66, 1), "0:41.6");
  assert.equal(G.clock(0), "\u2013");
});

test("a sent car reads back; a broken one is dropped", () => {
  const g = race(cedar, 3, 4);
  const m = R.read(JSON.stringify({ ...R.snap(g), from: "acc-a" })), v = R.readSnap(m.raw);
  assert.equal(m.from, "acc-a");
  assert.ok(Math.abs(v.x - g.x) < 0.1 && Math.abs(v.a - g.a) < 0.01 && v.lap === g.lap);
  assert.equal(R.readSnap({ x: "1", y: 2 }), null);
  assert.equal(R.readSnap({ tm: 1, x: 99999, y: 2, a: 0, p: 0 }).x, T.W);
});

test("start and setup only carry maps, laps and players that exist", () => {
  const m = R.read(JSON.stringify({ t: "start", at: 5, map: "../x", laps: 99, grid: [{ id: "acc-a", color: 77 }, { id: "bad id" }, null] }));
  assert.deepEqual([m.map, m.laps, m.grid], ["cedar-loop", 5, [{ id: "acc-a", color: 7 }]]);
  assert.deepEqual(R.read(JSON.stringify({ t: "setup", map: "harbour", laps: 10 })), { t: "setup", map: "harbour", laps: 10 });
  assert.equal(R.read(JSON.stringify({ t: "done", time: 0 })), null);
});

test("two players with one colour get two colours on the grid", () => {
  assert.deepEqual(R.grid([{ id: "a", color: 0 }, { id: "b", color: 0 }, { id: "c", color: 1 }]).map(p => p.color), [0, 1, 2]);
});

test("the ranking: finished by time, then the furthest along, then who left", () => {
  const list = [
    { id: "far", name: "F", color: 0, p: 900, time: 0, best: 0 }, { id: "gone", name: "G", color: 1, p: 5000, time: 0, best: 0, left: true },
    { id: "slow", name: "S", color: 2, p: 1, time: 80, best: 15 }, { id: "fast", name: "Q", color: 3, p: 0, time: 70, best: 14 }, { id: "near", name: "N", color: 4, p: 100, time: 0, best: 0 }];
  assert.deepEqual(R.ranking(list).map(r => r.id), ["fast", "slow", "far", "near", "gone"]);
});

test("a posted lap reads back, and each map has its own board", () => {
  const post = (id, map, lap, at) => ({ author: { accountId: id, displayName: id }, created: at, body: S.comment({ map, lap, laps: 5 }).body });
  const list = S.entries([
    post("a", "cedar-loop", 15000, "2026-12-01T10:00:00Z"), post("b", "cedar-loop", 14320, "2026-12-02T10:00:00Z"), post("a", "cedar-loop", 14320, "2026-12-03T10:00:00Z"),
    post("a", "harbour", 13000, "2026-12-03T10:00:00Z"), { author: { accountId: "c" }, body: "[[bughop v1]] score=9" }, { author: { accountId: "d" }, body: "[[overtake v1]] map=moon lap=5000 laps=5" }]);
  assert.equal(list.length, 4);
  assert.deepEqual(S.board(list, "cedar-loop").map(e => [e.id, e.lap]), [["b", 14320], ["a", 14320]]);
  assert.deepEqual(S.places(list, { id: "a", map: "cedar-loop", lap: 14000, at: "" }), { before: 2, after: 1 });
  assert.match(S.friendly({ map: "cedar-loop", lap: 14320, laps: 5 }), /Cedar Loop: 0:14\.32/);
});
