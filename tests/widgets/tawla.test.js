// Tests for the Tawla gallery widget (rules.js, bot.js, room.js). Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const T = require("../../src/Crew.App/WidgetGallery/tawla/rules.js");
const Bot = require("../../src/Crew.App/WidgetGallery/tawla/bot.js");
const Room = require("../../src/Crew.App/WidgetGallery/tawla/room.js");

/** A position from {point: count} for each player, each on their own numbers; the rest are already off. */
function pos(game, a, b, pinned = {}) {
  const s = T.create(game);
  [a, b].forEach((side, p) => { s.c[p].fill(0); let n = 0; for (const [r, k] of Object.entries(side)) { s.c[p][r] = k; n += k; } s.c[p][0] = 15 - n; });
  for (const [p, r] of Object.entries(pinned)) s.pin[p][r] = 1;
  return s;
}
const total = (s, p) => s.c[p].reduce((a, b) => a + b, 0);

test("both games start with 15 checkers each, on the right points", () => {
  assert.deepEqual([T.pips(T.create("mahbusa"), 0), T.pips(T.create("sheshbesh"), 1)], [360, 167]);
  for (const g of ["mahbusa", "sheshbesh"]) assert.deepEqual([0, 1].map(p => total(T.create(g), p)), [15, 15]);
});

test("Sheshbesh: a single checker is hit and comes back from the bar first", () => {
  let s = pos("sheshbesh", { 10: 2, 1: 2 }, { 18: 1, 20: 2, 3: 1 }); // their 18 is my 7, their 20 my 5
  assert.equal(T.target(s, 0, 10, 5), -1);   // two there: closed
  assert.equal(T.target(s, 0, 10, 3), 7);
  s = T.move(s, 0, 10, 3);
  assert.deepEqual([s.c[1][18], s.c[1][25]], [0, 1]);
  assert.equal(T.target(s, 1, 3, 1), -1);    // nothing else moves while one is on the bar
  assert.deepEqual(T.steps(s, 1, [4, 2]).map(x => x.from), [25, 25]);
});

test("Mahbusa: a single checker is locked where it stands until the other leaves", () => {
  let s = pos("mahbusa", { 10: 2 }, { 18: 1, 12: 3 });
  s = T.move(s, 0, 10, 3);
  assert.deepEqual([s.c[1][18], s.pin[1][18], s.c[1][25]], [1, 1, 0]);
  assert.equal(T.target(s, 1, 18, 1), -1);
  assert.equal(T.target(T.move(s, 0, 10, 3), 0, 7, 1), 6);
  const two = T.move(s, 0, 10, 3);
  assert.equal(two.c[0][7], 2);
  const s2 = pos("mahbusa", { 7: 1 }, { 18: 1, 20: 2 }, { 1: 18 });
  assert.equal(T.target(s2, 1, 20, 2), -1);  // one of mine under one of theirs: the point is theirs
  assert.equal(T.move(s2, 0, 7, 1).pin[1][18], 0);
});

test("both dice must be played when they can; only one: the bigger", () => {
  // 6 then 5 or 5 then 6 works only from one side: a play that strands the second die isn't offered.
  const s = pos("sheshbesh", { 12: 1, 8: 1 }, { 18: 2, 24: 2 }); // my 7 and my 1 are closed
  const first = T.steps(s, 0, [5, 6]);
  for (const x of first) assert.ok(T.steps(T.move(s, 0, x.from, x.die), 0, [x.die === 5 ? 6 : 5]).length, JSON.stringify(x));
  const one = pos("sheshbesh", { 10: 1 }, { 22: 2 }); // my 3 closed: 5 to 5 or 2 to 8, then the other is blocked
  assert.deepEqual(T.steps(one, 0, [2, 5]).map(x => x.die), [5]);
  assert.deepEqual(T.plays(one, 0, [2, 5]).map(x => x.steps), [[[10, 5]]]);
});

test("taking off: only with everyone home, a bigger die only for the furthest", () => {
  const s = pos("sheshbesh", { 4: 1, 2: 1 }, { 1: 1 });
  assert.equal(T.target(s, 0, 4, 6), 0);
  assert.equal(T.target(s, 0, 2, 6), -1);
  assert.equal(T.target(s, 0, 2, 2), 0);
  assert.equal(T.target(pos("sheshbesh", { 7: 1, 2: 1 }, { 1: 1 }), 0, 2, 2), -1);
});

test("the end: one point, two when the other took nothing off, and the locked mother", () => {
  assert.equal(T.result(pos("sheshbesh", { 1: 1 }, { 1: 1 })), null);
  assert.deepEqual(T.result(pos("sheshbesh", {}, { 1: 3 })), { winner: 0, points: 1, why: "home" });
  assert.equal(T.result(pos("mahbusa", {}, { 1: 15 })).points, 2);
  assert.deepEqual(T.result(pos("mahbusa", { 1: 1, 9: 14 }, { 24: 1, 5: 14 }, { 1: 24 })), { winner: 0, points: 2, why: "mother" });
  assert.equal(T.result(pos("mahbusa", { 1: 1, 24: 14 }, { 24: 1, 5: 14 }, { 1: 24 })), null);
  assert.equal(T.result(pos("mahbusa", { 1: 1, 24: 1 }, { 24: 1, 1: 1 }, { 0: 24, 1: 24 })).winner, -1);
});

test("the dice are fair, and the same for both players", () => {
  assert.deepEqual(T.dice(77, 2, 5), T.dice(77, 2, 5));
  const n = new Array(7).fill(0);
  for (let i = 0; i < 6000; i++) for (const d of T.dice(1234, 0, i)) n[d]++;
  for (let d = 1; d <= 6; d++) assert.ok(n[d] > 1850 && n[d] < 2150, d + ": " + n[d]);
  const o = T.opening(5); assert.equal(o.first, o.dice[0] > o.dice[1] ? 0 : 1);
  assert.deepEqual(T.spread([3, 3]), [3, 3, 3, 3]);
});

/** Plays a whole game between two levels; every position on the way keeps the rules. */
function game(kind, levels, seed) {
  let s = T.create(kind), p = T.opening(seed).first, x = seed;
  const rand = () => (x = (x * 16807) % 2147483647) / 2147483647;
  for (let n = 0; n < 600; n++) {
    let left = T.spread(T.dice(seed, 0, n));
    const play = Bot.choose(s, p, left, levels[p], rand);
    for (const [from, die] of play) {
      assert.ok(T.steps(s, p, left).some(y => y.from === from && y.die === die), "a bot's move the rules don't offer");
      s = T.move(s, p, from, die); left.splice(left.indexOf(die), 1);
      if (T.result(s)) break;
    }
    if (!T.result(s)) assert.equal(T.steps(s, p, left).length, 0, "the bot left a die it could play");
    assert.deepEqual([total(s, 0), total(s, 1)], [15, 15]);
    const r = T.result(s); if (r) return r;
    p = 1 - p;
  }
  assert.fail("the game never ended");
}

test("bots finish whole games by the rules", () => {
  for (const kind of ["mahbusa", "sheshbesh"]) for (let i = 1; i <= 8; i++) game(kind, ["medium", "easy"], i * 7919);
});

test("medium beats easy", () => {
  for (const kind of ["mahbusa", "sheshbesh"]) {
    let won = 0;
    for (let i = 1; i <= 40; i++) won += game(kind, i % 2 ? ["medium", "easy"] : ["easy", "medium"], i * 104729).winner === (i % 2 ? 0 : 1) ? 1 : 0;
    assert.ok(won >= 27, `${kind}: ${won} of 40`);
  }
});

test("moves from a teammate are checked", () => {
  assert.deepEqual(Room.read(JSON.stringify({ t: "turn", g: 0, n: 3, steps: [[24, 6], [99, 2]] })).steps, [[24, 6], [25, 2]]);
  assert.equal(Room.read(JSON.stringify({ t: "turn", steps: [[1, 1], [1, 1], [1, 1], [1, 1], [1, 1]] })), null);
  assert.deepEqual(Room.setup({ game: "poker", to: 4, clock: 5 }), { game: "mahbusa", to: 5, clock: 60 });
});
