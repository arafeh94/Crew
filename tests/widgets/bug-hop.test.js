// Tests for Bug Hop's game logic. Run: node --test tests/widgets
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const G = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-hop", "game.js"));

const DT = 1 / 120;

function peak(holdFor) {
  const s = G.start(G.create(1, 600));
  s.untilNext = 1e9; // nothing in the way
  let top = 0, t = 0;
  G.step(s, DT, true, true);
  while (!s.p.ground) { t += DT; G.step(s, DT, t < holdFor, false); top = Math.max(top, s.p.y); }
  return top;
}

test("waits for the first jump before anything moves", () => {
  const s = G.create(1, 600);
  G.step(s, 1, true, true);
  assert.equal(s.mode, "ready");
  assert.equal(s.dist, 0);
});

test("a held jump goes about 108 high and lands back on the ground", () => {
  const top = peak(10);
  assert.ok(top > 100 && top < 112, `peak ${top}`);
});

test("letting go early makes a short hop", () => {
  assert.ok(peak(0.02) < peak(10) * 0.6);
});

test("a press just before landing jumps on landing", () => {
  const s = G.start(G.create(1, 600));
  s.untilNext = 1e9;
  G.step(s, DT, true, true);
  while (s.p.vy > 0 || s.p.y > 40) G.step(s, DT, true, false);
  G.step(s, DT, true, true); // still in the air
  assert.equal(s.p.ground, false);
  for (let i = 0; i < 20 && s.p.vy <= 0; i++) G.step(s, DT, true, false);
  assert.ok(s.p.vy > 0, "jumped again without a second press");
});

test("running into an obstacle ends the run, jumping over it doesn't", () => {
  const ob = { kind: "bug", x: G.C.PX, w: 20, h: 14 };
  assert.equal(G.hits(0, ob), true);
  assert.equal(G.hits(40, ob), false);
  assert.equal(G.hits(0, { ...ob, x: G.C.PX + 60 }), false);

  const s = G.start(G.create(1, 600));
  s.untilNext = 1e9;
  s.obs.push({ kind: "bug", x: 200, w: 20, h: 14 });
  let r;
  for (let i = 0; i < 240 && !r; i++) r = G.step(s, DT, false, false);
  assert.equal(r, "over");
  assert.equal(s.mode, "over");
});

test("speed rises over time and stops at the maximum", () => {
  const s = G.start(G.create(1, 600));
  s.untilNext = 1e9;
  for (let i = 0; i < 120 * 10; i++) G.step(s, DT, false, false);
  assert.ok(s.speed > G.C.SPEED + 60);
  for (let i = 0; i < 120 * 200; i++) G.step(s, DT, false, false);
  assert.equal(s.speed, G.C.MAX_SPEED);
  assert.ok(s.score > 0);
});

test("a single 50 ms frame doesn't move further than a capped step", () => {
  const s = G.start(G.create(1, 600));
  G.step(s, 5, false, false);
  assert.ok(s.dist <= G.C.SPEED * 0.05 + 1);
});

test("every run can be cleared: a simple bot survives three minutes on several seeds", () => {
  for (const seed of [1, 2, 3, 42, 1234, 99999]) {
    const s = G.start(G.create(seed, 800));
    let jumpAt = -1;
    for (let i = 0; i < 120 * 180; i++) {
      const next = s.obs.find(o => o.x + o.w > G.C.PX);
      const ahead = next ? (next.x - (G.C.PX + G.C.PW)) / s.speed : Infinity;
      const press = s.p.ground && ahead < 0.2 && ahead > 0 && jumpAt !== next;
      if (press) jumpAt = next;
      assert.equal(G.step(s, DT, true, press), undefined, `seed ${seed} died at score ${s.score}`);
    }
    assert.ok(s.score > 2000, `seed ${seed} score ${s.score}`);
  }
});

test("all obstacle kinds show up once the score unlocks them", () => {
  const s = G.start(G.create(7, 800));
  const seen = new Set();
  s.dist = 1000 * G.C.SCORE_UNIT;
  for (let i = 0; i < 300; i++) { s.untilNext = 0; G.step(s, DT, false, false); s.mode = "run"; s.obs.forEach(o => seen.add(o.kind)); s.obs = []; }
  assert.deepEqual([...seen].sort(), ["bug", "bugs", "stack"]);
});

test("scores are padded to five digits", () => {
  assert.equal(G.pad(42), "00042");
  assert.equal(G.pad(123456), "123456");
});
