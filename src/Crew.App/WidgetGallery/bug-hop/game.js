// Bug Hop's game logic, without the page: the runner's jump, obstacles, speed, collisions and score.
// Loaded by index.html (window.BugHop) and by the node tests (module.exports). Units are logical pixels, y up from
// the ground, seconds for time.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.BugHop = make();
})(typeof self !== "undefined" ? self : this, function () {
  const C = {
    G: 2400,            // gravity
    JUMP: 720,          // take-off speed: a full jump is 0.6 s long and 108 high
    CUT: 300,           // letting go of the key early caps the rise at this speed: a short hop
    BUFFER: 0.12,       // a press this long before landing still jumps on landing
    SPEED: 300,         // starting run speed
    ACCEL: 7,           // speed gained per second
    MAX_SPEED: 720,
    PX: 48, PW: 22, PH: 26, // the runner's box
    INSET: 3,           // hitboxes shrink by this much, so a graze doesn't count
    SCORE_UNIT: 12,     // distance per point
  };

  // The obstacles, each unlocked from a score. w/h are the box; h may be a range.
  const KINDS = [
    { kind: "bug", from: 0, w: 20, h: 14 },
    { kind: "bugs", from: 120, w: 38, h: 14 },
    { kind: "stack", from: 250, w: 22, h: [28, 44] },
  ];

  // A small seeded random number generator (mulberry32), so a seed replays the same run.
  function rng(seed) {
    let a = seed >>> 0;
    return () => {
      a = (a + 0x6d2b79f5) >>> 0;
      let t = a;
      t = Math.imul(t ^ (t >>> 15), t | 1);
      t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }

  /** A fresh game, waiting for the first jump. W is the visible width in logical pixels. */
  function create(seed, W) {
    return {
      mode: "ready", W: W || 600, rand: rng(seed == null ? Date.now() : seed),
      speed: C.SPEED, dist: 0, score: 0, time: 0,
      p: { y: 0, vy: 0, ground: true, buffer: 0 },
      obs: [], untilNext: 0,
    };
  }

  /** Starts (or restarts) a run with the same random generator. */
  function start(s) {
    Object.assign(s, { mode: "run", speed: C.SPEED, dist: 0, score: 0, time: 0, obs: [], untilNext: s.W * 0.6 });
    s.p = { y: 0, vy: 0, ground: true, buffer: 0 };
    return s;
  }

  /** Distance from one obstacle's front to the next one's: always room to land and take off again. */
  function gap(speed, rand) {
    return speed * 0.72 + 70 + rand() * (speed * 0.9 + 120);
  }

  function spawn(s) {
    const open = KINDS.filter(k => s.score >= k.from);
    const k = open[Math.floor(s.rand() * open.length)];
    const h = Array.isArray(k.h) ? Math.round(k.h[0] + s.rand() * (k.h[1] - k.h[0])) : k.h;
    s.obs.push({ kind: k.kind, x: s.W + 10, w: k.w, h });
    s.untilNext = gap(s.speed, s.rand) + k.w;
  }

  /** Whether the runner (at height y) touches obstacle o. */
  function hits(y, o) {
    const i = C.INSET;
    const px1 = C.PX + i, px2 = C.PX + C.PW - i, py1 = y, py2 = y + C.PH - i;
    return px2 > o.x + i && px1 < o.x + o.w - i && py1 < o.h - i && py2 > 0;
  }

  /**
   * Advances a running game by dt seconds. held: the jump key is down; pressed: it went down since the last step.
   * Returns "over" on the step the runner hits something, else undefined.
   */
  function step(s, dt, held, pressed) {
    if (s.mode !== "run") return;
    dt = Math.min(dt, 0.05);
    s.time += dt;
    s.speed = Math.min(C.MAX_SPEED, s.speed + C.ACCEL * dt);
    const move = s.speed * dt;
    s.dist += move;
    s.score = Math.floor(s.dist / C.SCORE_UNIT);

    const p = s.p;
    if (pressed) p.buffer = C.BUFFER;
    if (p.ground && p.buffer > 0) { p.vy = C.JUMP; p.ground = false; p.buffer = 0; }
    p.buffer = Math.max(0, p.buffer - dt);
    if (!p.ground) {
      if (!held && p.vy > C.CUT) p.vy = C.CUT;
      p.vy -= C.G * dt;
      p.y += p.vy * dt;
      if (p.y <= 0) { p.y = 0; p.vy = 0; p.ground = true; }
    }

    for (const o of s.obs) o.x -= move;
    s.obs = s.obs.filter(o => o.x + o.w > -40);
    s.untilNext -= move;
    if (s.untilNext <= 0) spawn(s);

    if (s.obs.some(o => hits(p.y, o))) { s.mode = "over"; return "over"; }
  }

  const pad = n => String(Math.max(0, Math.floor(n))).padStart(5, "0");

  return { C, KINDS, rng, create, start, step, hits, gap, pad };
});
