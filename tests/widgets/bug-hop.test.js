// Tests for Bug Hop's game logic. Run: node --test tests/widgets
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const G = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-hop", "game.js"));

const DT = 1 / 120;
const HOPPERS = ["ducky", "java", "python", "dev", "pointer", "patch"];

/** A run with nothing in the way. */
function clearRun(character) {
  const s = G.start(G.create({ seed: 1, W: 1280, character }));
  s.untilNext = 1e12;
  return s;
}

/** Jumps once, holding the key for holdFor seconds; returns the peak height and the time in the air. */
function jump(character, holdFor) {
  const s = clearRun(character);
  let top = 0, t = 0;
  G.step(s, DT, { jump: true, pressed: true });
  while (!s.p.ground) { t += DT; G.step(s, DT, { jump: t < holdFor }); top = Math.max(top, s.p.y); }
  return { top, air: t };
}

/** An obstacle placed right in front of the hopper. */
function obstacleAt(s, kind, x) {
  const k = G.KINDS[kind];
  const o = { kind, x, w: k.w, h: k.h, bottom: k.bottom, hit: false, done: false, key: "BUG-1", prio: "HIGH" };
  s.obs.push(o);
  return o;
}

test("nothing moves on the start screen until a run starts", () => {
  const s = G.create({ seed: 1 });
  G.step(s, 1, { jump: true, pressed: true });
  assert.equal(s.mode, "ready");
  assert.equal(s.dist, 0);
  G.idle(s, 0.5);
  assert.ok(s.scroll > 0, "the ground still scrolls");
  assert.equal(s.dist, 0);
});

test("a held jump goes about 180 high; Ducky's floats 15% longer at the same height", () => {
  const plain = jump("dev", 10), ducky = jump("ducky", 10);
  assert.ok(plain.top > 170 && plain.top < 190, `peak ${plain.top}`);
  assert.ok(Math.abs(ducky.top - plain.top) < 6, `ducky peak ${ducky.top}`);
  assert.ok(ducky.air > plain.air * 1.12 && ducky.air < plain.air * 1.18, `airtime ${plain.air} vs ${ducky.air}`);
});

test("a tap is a short hop: over a bug card (68) but not a blocker stack (136)", () => {
  const hop = jump("dev", 0);
  assert.ok(hop.top > 80 && hop.top < 120, `hop ${hop.top}`);
  assert.ok(hop.top < G.KINDS.blocker.h);
});

test("a press just before landing jumps on landing", () => {
  const s = clearRun("dev");
  G.step(s, DT, { jump: true, pressed: true });
  while (s.p.vy > 0 || s.p.y > 30) G.step(s, DT, { jump: true });
  G.step(s, DT, { jump: true, pressed: true });
  assert.equal(s.p.ground, false);
  for (let i = 0; i < 20 && s.events.every(e => e.type !== "land"); i++) G.step(s, DT, { jump: true });
  G.step(s, DT, { jump: true });
  assert.ok(s.p.y > 0, "took off again");
});

test("ducking lowers the hopper under a merge conflict; standing runs into it", () => {
  for (const duck of [false, true]) {
    const s = clearRun("dev");
    for (let i = 0; i < 30; i++) G.step(s, DT, { duck });
    obstacleAt(s, "conflict", G.C.PX + 120);
    for (let i = 0; i < 120 && s.obs.length && !s.obs[0].done; i++) G.step(s, DT, { duck });
    assert.equal(s.obs[0].hit, !duck, duck ? "ducked under" : "ran into it");
  }
});

test("Python ducks at once and drops twice as fast; the others take a moment", () => {
  const py = clearRun("python"), dev = clearRun("dev");
  G.step(py, DT, { duck: true }); G.step(dev, DT, { duck: true });
  assert.equal(py.p.duck, 1);
  assert.ok(dev.p.duck > 0 && dev.p.duck < 1);
  const fall = c => {
    const s = clearRun(c);
    G.step(s, DT, { jump: true, pressed: true });
    while (s.p.vy > 0) G.step(s, DT, { jump: true });
    let t = 0;
    while (!s.p.ground) { t += DT; G.step(s, DT, { duck: true }); }
    return t;
  };
  assert.ok(fall("python") < fall("dev") * 0.85, "python lands sooner");
});

test("Pointer gets one mid-air jump per jump, nobody else does", () => {
  for (const c of ["pointer", "dev"]) {
    const s = clearRun(c);
    G.step(s, DT, { jump: true, pressed: true });
    for (let i = 0; i < 20; i++) G.step(s, DT, { jump: true });
    const vy = s.p.vy;
    G.step(s, DT, { jump: true, pressed: true });
    const doubled = s.events.some(e => e.type === "doubleJump");
    assert.equal(doubled, c === "pointer");
    if (doubled) {
      assert.ok(s.p.vy > vy);
      G.step(s, DT, { jump: true, pressed: true });
      assert.ok(!s.events.some(e => e.type === "doubleJump"), "only one");
    }
  }
});

test("a hit costs a life and a second of safety; the last life ends the run", () => {
  const s = clearRun("dev");
  assert.equal(s.lives, 4, "Dev starts with 4");
  const a = obstacleAt(s, "bug", G.C.PX + 60);
  G.step(s, DT, {});
  assert.equal(a.hit, true);
  assert.equal(s.lives, 3);
  obstacleAt(s, "bug", G.C.PX + 60);
  G.step(s, DT, {});
  assert.equal(s.lives, 3, "still safe");
  for (let i = 0; i < 3; i++) {
    s.invuln = 0;
    obstacleAt(s, "bug", G.C.PX + 60);
    G.step(s, DT, {});
  }
  assert.equal(s.lives, 0);
  assert.equal(s.mode, "over");
  assert.equal(s.killer.kind, "bug");
  assert.equal(G.create({ character: "ducky" }).lives, 3);
});

test("Java's shield takes the first hit", () => {
  const s = clearRun("java");
  assert.equal(s.shield, 1);
  obstacleAt(s, "bug", G.C.PX + 60);
  G.step(s, DT, {});
  assert.equal(s.shield, 0);
  assert.equal(s.lives, 3);
  assert.ok(s.events.some(e => e.type === "shield"));
});

test("clears score 10 / 25 / 15, and clears close together build a combo up to x4", () => {
  const s = clearRun("dev");
  const pass = kind => { const o = obstacleAt(s, kind, -500); o.h = 0; G.step(s, DT, { duck: true }); };
  pass("bug");
  assert.equal(s.score, 10);
  pass("blocker");
  assert.equal(s.score, 10 + 25 * 2);
  pass("conflict");
  assert.equal(s.score, 60 + 15 * 3);
  pass("bug"); pass("bug");
  assert.equal(s.combo, 4, "capped");
  assert.equal(s.score, 105 + 40 + 40);
  for (let t = 0; t < 1.3; t += DT) G.step(s, DT, {});
  pass("bug");
  assert.equal(s.combo, 1, "too slow: the combo starts over");
  assert.equal(s.bestCombo, 4);
  assert.equal(s.bugs, 1 + 2 + 2 + 1);
  assert.equal(s.conflicts, 1);
});

test("Patch gets a lost life back every 10 bugs, never above the start", () => {
  const s = clearRun("patch");
  s.lives = 1;
  const pass = () => { obstacleAt(s, "bug", -500); G.step(s, DT, {}); };
  for (let i = 0; i < 9; i++) pass();
  assert.equal(s.lives, 1);
  pass();
  assert.equal(s.lives, 2);
  for (let i = 0; i < 20; i++) pass();
  assert.equal(s.lives, 3, "back to the start, no further");
  const d = clearRun("dev");
  d.lives = 1;
  for (let i = 0; i < 10; i++) { obstacleAt(d, "bug", -500); G.step(d, DT, {}); }
  assert.equal(d.lives, 1, "only Patch");
});

test("blockers come after 50 points, merge conflicts after 100, never three of a kind in a row", () => {
  const seen = { bug: 0, blocker: 0, conflict: 0 };
  const s = G.start(G.create({ seed: 7 }));
  let run = 0, last = null;
  for (let i = 0; i < 4000; i++) {
    s.score = i < 1000 ? 0 : i < 2000 ? 60 : 200;
    s.untilNext = 0;
    G.step(s, DT, {});
    const o = s.obs[s.obs.length - 1];
    if (i < 1000) assert.equal(o.kind, "bug");
    if (i >= 1000 && i < 2000) assert.notEqual(o.kind, "conflict");
    seen[o.kind]++;
    run = o.kind === last ? run + 1 : 1;
    last = o.kind;
    if (i >= 1000) assert.ok(run <= 2, "three in a row");
    s.obs.length = 0;
    s.lives = 9; s.invuln = 0;
  }
  assert.ok(seen.blocker > 100 && seen.conflict > 100, JSON.stringify(seen));
});

test("bug cards use the keys the page hands in, blocker stacks get two", () => {
  let n = 0;
  const s = G.start(G.create({ seed: 3, ticket: () => ({ key: "INSTRUCT-" + ++n, prio: "HIGH" }) }));
  s.untilNext = 0;
  G.step(s, DT, {});
  assert.equal(s.obs[0].key, "INSTRUCT-1");
  s.score = 60; s.last = "bug"; s.repeats = 2; s.untilNext = 0;
  G.step(s, DT, {});
  const b = s.obs[s.obs.length - 1];
  assert.equal(b.kind, "blocker");
  assert.deepEqual(b.keys, ["INSTRUCT-2", "INSTRUCT-3"]);
});

/** A simple bot: full jumps timed on the next ground obstacle, ducks under merge conflicts. */
function bot(s) {
  const front = G.C.PX + G.C.HIT_X + G.C.HIT_W, back = G.C.PX + G.C.HIT_X;
  const ahead = s.obs.filter(o => o.x + o.w > back).sort((a, b) => a.x - b.x);
  const conflict = ahead.find(o => o.kind === "conflict" && o.x - front < s.speed * 0.25);
  if (conflict) return { duck: true };
  const next = ahead.find(o => o.kind !== "conflict");
  const at = next ? next.x - front : Infinity;
  const go = s.p.ground && at < Math.max(12, s.speed * 0.275 - 71);
  return { jump: !s.p.ground || go, pressed: go };
}

test("every run can be cleared: a simple bot lasts three minutes with every hopper", () => {
  for (const c of HOPPERS) {
    for (const seed of [1, 2, 3]) {
      const s = G.start(G.create({ seed, character: c }));
      let hits = 0;
      for (let t = 0; t < 180 && s.mode === "run"; t += 1 / 60) {
        G.step(s, 1 / 60, bot(s));
        hits += s.events.filter(e => e.type === "hit" || e.type === "shield").length;
      }
      assert.equal(hits, 0, `${c} seed ${seed} got hit (speed ${Math.round(s.speed)}, score ${s.score})`);
      assert.equal(s.speed, G.C.MAX_SPEED);
    }
  }
});

test("a long frame doesn't move further than a capped step", () => {
  const s = clearRun("dev");
  G.step(s, 1, {});
  assert.ok(s.dist <= G.C.SPEED * 0.05 + 1);
});

test("the run moves through the sprint: Monday to release day, then the next sprint", () => {
  assert.deepEqual(G.when(0, 12), { sprint: 12, day: 1, name: "Monday", label: "MON" });
  assert.equal(G.when(G.C.DAY * 2.5, 12).name, "Wednesday");
  assert.deepEqual(G.when(G.C.DAY * 5, 12), { sprint: 12, day: 6, name: "release day", label: "RELEASE" });
  assert.equal(G.when(G.C.DAY * 6, 12).sprint, 13);
  assert.equal(G.when(G.C.DAY * 6, null).sprint, null);
});

test("scores are padded to five digits", () => {
  assert.equal(G.pad(253), "00253");
  assert.equal(G.pad(0), "00000");
  assert.equal(G.pad(123456), "123456");
});
