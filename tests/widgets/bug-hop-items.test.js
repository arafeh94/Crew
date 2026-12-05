// Tests for Bug Hop's race items: item boxes, and the bombs and banana peels dropped on the road of the players
// behind. Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-hop");
const G = require(path.join(dir, "game.js"));
const R = require(path.join(dir, "room.js"));

const DT = 1 / 120;

/** A race run (items on) with nothing in the way. */
function raceRun(seed) {
  const s = G.start(G.create({ seed: seed || 1, W: 1280, character: "dev" }), null, { items: true });
  s.untilNext = 1e12;
  return s;
}

/** Steps a run by `seconds`, keeping the hopper alive by jumping over whatever comes, and collects the events. */
function play(s, seconds, input) {
  const events = [];
  for (let t = 0; t < seconds && s.mode === "run"; t += DT) {
    G.step(s, DT, input ? input(s) : {});
    events.push(...s.events.map(e => ({ ...e })));
  }
  return events;
}

/** An item box placed right where the hopper will hop into it. */
function boxAt(s, x) {
  const k = G.KINDS.box;
  const o = { kind: "box", x, w: k.w, h: k.h, bottom: k.bottom, hit: false, done: false, seed: 0 };
  s.obs.push(o);
  return o;
}

test("item boxes come only in races", () => {
  const solo = G.start(G.create({ seed: 3, W: 1280 }));
  const race = G.start(G.create({ seed: 3, W: 1280 }), null, { items: true });
  for (let i = 0; i < 60 * 120; i++) {
    for (const s of [solo, race]) {
      if (s.mode !== "run") continue;
      s.invuln = 1; // nothing ends the run here
      G.step(s, DT, {});
    }
  }
  assert.equal(solo.obs.some(o => o.kind === "box"), false);
  assert.equal(solo.items, false);
  assert.ok(race.dist > G.C.BOX_FIRST + G.C.BOX_EVERY);
  assert.ok(race.untilBox < G.C.BOX_EVERY * 2, "boxes keep coming in a race");
});

test("a box needs a hop: running under it takes nothing, hopping into it gives an item", () => {
  const under = raceRun();
  boxAt(under, G.C.PX + 40);
  assert.deepEqual(play(under, 0.2).filter(e => e.type === "item"), []);

  const hop = raceRun();
  boxAt(hop, G.C.PX + 120);
  const ev = play(hop, 0.6, s => ({ jump: true, pressed: s.time < DT * 1.5 }));
  const item = ev.find(e => e.type === "item");
  assert.ok(item, "the hop took the box");
  assert.ok(G.ITEMS.includes(item.item));
});

test("a life only when one is missing; otherwise a bomb or a peel thrown from where you are", () => {
  const seen = new Set();
  for (let seed = 1; seed < 40; seed++) {
    const s = raceRun(seed);
    boxAt(s, G.C.PX + 120);
    const ev = play(s, 0.6, x => ({ jump: true, pressed: x.time < DT * 1.5 }));
    const item = ev.find(e => e.type === "item").item;
    seen.add(item);
    assert.notEqual(item, "life", "lives are full at the start");
    const thrown = ev.find(e => e.type === "throw");
    assert.equal(thrown.item, item);
    assert.ok(thrown.d > 0 && thrown.d <= s.dist);
    assert.equal(thrown.score, s.score);
  }
  assert.deepEqual([...seen].sort(), ["bomb", "peel"]);

  const hurt = raceRun(2);
  hurt.lives = hurt.maxLives - 1;
  let lives = 0;
  for (let seed = 1; seed < 40 && !lives; seed++) {
    const s = raceRun(seed);
    s.lives = s.maxLives - 1;
    boxAt(s, G.C.PX + 120);
    const ev = play(s, 0.6, x => ({ jump: true, pressed: x.time < DT * 1.5 }));
    if (ev.some(e => e.type === "item" && e.item === "life")) { lives++; assert.equal(s.lives, s.maxLives); }
  }
  assert.equal(lives, 1, "some box gives a life back");
});

test("a drop lands only on the road of players behind (fewer points), never on screen", () => {
  const s = raceRun();
  play(s, 1);
  s.score = 100;
  assert.equal(G.drop(s, "bomb", s.dist + 100, "Rana", 100), null, "level on points isn't behind");
  assert.equal(G.drop(s, "bomb", s.dist + 100, "Rana", 40), null, "ahead on points");
  assert.equal(G.drop(s, "rocket", s.dist + 5000, "Rana", 500), null, "only bombs and peels");
  const near = G.drop(s, "bomb", s.dist - 10, "Rana", 101);
  assert.ok(near.x >= s.W + 20, "a drop just ahead comes in from the right edge");
  assert.equal(near.by, "Rana");
  const far = G.drop(s, "peel", s.dist + 5000, "Ali", 500);
  assert.equal(Math.round(far.x), Math.round(G.C.PX + 5000));
});

test("drops keep room to jump, from each other and from obstacles", () => {
  const s = raceRun();
  play(s, 1);
  const room = s.speed * 0.7 + 240;
  const a = G.drop(s, "bomb", s.dist + 3000, "A", 9), b = G.drop(s, "peel", s.dist + 3000, "B", 9), c = G.drop(s, "bomb", s.dist + 3010, "C", 9);
  const all = [a, b, c].sort((x, y) => x.x - y.x);
  for (let i = 1; i < all.length; i++) assert.ok(all[i].x - (all[i - 1].x + all[i - 1].w) >= room - 1e-6);
  // The next obstacle spawned comes after them, with room too.
  s.untilNext = 0;
  G.step(s, DT, {});
  const next = s.obs.find(o => !G.KINDS[o.kind].special);
  assert.ok(next.x >= all[2].x + all[2].w + room - s.speed * DT * 2);
});

test("a bomb costs a life; jumping it costs nothing and scores nothing", () => {
  const s = raceRun();
  G.drop(s, "bomb", s.dist + 1, "Rana", 9);
  s.obs[0].x = G.C.PX + 40;
  const lives = s.lives;
  const ev = play(s, 0.3);
  assert.equal(s.lives, lives - 1);
  assert.ok(ev.some(e => e.type === "hit" && e.o.kind === "bomb"));

  const jumper = raceRun();
  G.drop(jumper, "bomb", jumper.dist + 1, "Rana", 9);
  jumper.obs[0].x = G.C.PX + 260;
  play(jumper, 1.2, x => ({ jump: x.time < 0.5, pressed: x.time < DT * 1.5 }));
  assert.equal(jumper.lives, jumper.maxLives);
  assert.equal(jumper.score, 0);
});

test("a banana peel: no life lost, but a slip that stops jumping, ends the combo and costs points", () => {
  const s = raceRun();
  s.score = 120; s.combo = 3;
  G.drop(s, "peel", s.dist + 1, "Ali", 500);
  s.obs[0].x = G.C.PX + 40;
  const ev = play(s, 0.05);
  const slip = ev.find(e => e.type === "slip");
  assert.ok(slip);
  assert.equal(slip.lost, G.C.SLIP_COST);
  assert.equal(s.score, 120 - G.C.SLIP_COST);
  assert.equal(s.combo, 0);
  assert.equal(s.lives, s.maxLives);
  G.step(s, DT, { jump: true, pressed: true });
  assert.ok(s.p.ground, "can't jump while slipping");
  play(s, G.C.SLIP);
  G.step(s, DT, { jump: true, pressed: true });
  assert.ok(!s.p.ground, "jumps again once the slip is over");

  const poor = raceRun();
  poor.score = 20;
  G.drop(poor, "peel", poor.dist + 1, "Ali", 500);
  poor.obs[0].x = G.C.PX + 40;
  play(poor, 0.05);
  assert.equal(poor.score, 0, "never below zero");
});

test("snapshots carry the race items, the run's clock and a slip", () => {
  const s = raceRun();
  play(s, 0.5);
  G.drop(s, "bomb", s.dist + 3000, "A", 9);
  G.drop(s, "peel", s.dist + 1000, "B", 9);
  boxAt(s, 900);
  s.slip = 0.2;
  const back = R.readSnap(JSON.parse(JSON.stringify(R.snap(s, "dev"))), G.KINDS);
  assert.deepEqual(back.obs.map(o => o.kind).sort(), ["bomb", "box", "peel"]);
  assert.equal(back.tm, Math.round(s.time * 1000));
  assert.equal(back.slip, 1);
  assert.equal(back.obs.find(o => o.kind === "box").bottom, G.KINDS.box.bottom);
  // A taken box isn't sent.
  s.obs.find(o => o.kind === "box").hit = true;
  assert.equal(R.readSnap(R.snap(s, "dev"), G.KINDS).obs.some(o => o.kind === "box"), false);
});

test("drop messages: only bombs and peels, with a distance", () => {
  assert.deepEqual(R.read(JSON.stringify({ t: "drop", item: "bomb", d: 1234.5, score: "120", from: "acc-1" })), { from: "acc-1", t: "drop", item: "bomb", d: 1234.5, score: 120 });
  assert.equal(R.read(JSON.stringify({ t: "drop", item: "life", d: 5 })), null);
  assert.equal(R.read(JSON.stringify({ t: "drop", item: "peel", d: "x" })).d, 0);
});
