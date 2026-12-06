// Bug Swarm's map, without the page: trees, rocks, mountains, bushes, grass, flowers and ponds, made from the run's
// seed in 512-pixel squares as players walk, so every player in a team run sees the same map (the seed comes in the
// start message). Trees, rocks and mountains are solid: players and bugs go round them (push). The rest is only
// drawn. Areas change slowly across the map: forest, meadow and rocky ground.
// Loaded by index.html (window.BugSwarmWorld) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.BugSwarmWorld = make();
})(typeof self !== "undefined" ? self : this, function () {
  const CHUNK = 512, CLEAR = 240, KEEP = 600;

  /** A whole-number hash of the seed and two coordinates. */
  function hash(seed, x, y, salt) {
    let h = (seed ^ Math.imul(x | 0, 0x27d4eb2d) ^ Math.imul(y | 0, 0x165667b1) ^ Math.imul(salt | 0, 0x9e3779b9)) >>> 0;
    h = Math.imul(h ^ (h >>> 15), 0x2c1b3c6d) >>> 0;
    h = Math.imul(h ^ (h >>> 12), 0x297a2d39) >>> 0;
    return (h ^ (h >>> 15)) >>> 0;
  }
  /** A seeded random in [0, 1) for one square. */
  function stream(seed, cx, cy) {
    let s = hash(seed, cx, cy, 7) || 1;
    return () => { s = (s + 0x6d2b79f5) >>> 0; let t = s; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  }
  /** Smooth noise in [0, 1) over squares: neighbouring squares get similar ground. */
  function noise(seed, x, y, salt) {
    const gx = Math.floor(x), gy = Math.floor(y), fx = x - gx, fy = y - gy;
    const v = (a, b) => hash(seed, a, b, salt) / 4294967296;
    const sm = t => t * t * (3 - 2 * t);
    const a = v(gx, gy) + (v(gx + 1, gy) - v(gx, gy)) * sm(fx), b = v(gx, gy + 1) + (v(gx + 1, gy + 1) - v(gx, gy + 1)) * sm(fx);
    return a + (b - a) * sm(fy);
  }

  /** What kind of ground a square is: "forest", "meadow" or "rocky". */
  function biome(seed, cx, cy) {
    const f = noise(seed, cx / 3.5, cy / 3.5, 1), r = noise(seed, cx / 4.5, cy / 4.5, 2);
    if (r > 0.64) return "rocky";
    if (f > 0.52) return "forest";
    return "meadow";
  }

  /**
   * The things in one square: [{id, type, x, y, r (what blocks, 0 when nothing does), size (how big it's drawn),
   * v (a variant 0..1), solid}]. Nothing solid near the middle, where a run starts.
   */
  function chunk(seed, cx, cy) {
    const rnd = stream(seed, cx, cy), x0 = cx * CHUNK, y0 = cy * CHUNK, kind = biome(seed, cx, cy), out = [];
    let n = 0;
    const free = (x, y, r) => Math.hypot(x, y) > CLEAR + r && out.every(o => !o.solid || Math.hypot(o.x - x, o.y - y) > o.r + r + 30);
    const put = (type, r, size, solid, margin) => {
      for (let tries = 0; tries < 8; tries++) {
        const x = x0 + margin + rnd() * (CHUNK - margin * 2), y = y0 + margin + rnd() * (CHUNK - margin * 2);
        if (solid && !free(x, y, r)) continue;
        out.push({ id: `${cx},${cy},${n++}`, type, x, y, r: solid ? r : 0, size, v: rnd(), solid });
        return;
      }
    };
    const count = (lo, hi) => lo + Math.floor(rnd() * (hi - lo + 1));
    if (kind === "rocky") {
      if (rnd() < 0.55) { const size = 95 + rnd() * 55; put("mountain", size * 0.82, size, true, size + 10); }
      for (let i = count(2, 4); i > 0; i--) { const s = 14 + rnd() * 16; put("rock", s, s, true, 30); }
      for (let i = count(0, 2); i > 0; i--) put("pine", 13, 30 + rnd() * 10, true, 40);
      for (let i = count(3, 6); i > 0; i--) put("grass", 0, 8 + rnd() * 6, false, 10);
    } else if (kind === "forest") {
      for (let i = count(5, 8); i > 0; i--) { const pine = rnd() < 0.45, s = pine ? 30 + rnd() * 12 : 36 + rnd() * 18; put(pine ? "pine" : "tree", pine ? 13 : 15, s, true, 45); }
      for (let i = count(2, 4); i > 0; i--) put("bush", 0, 16 + rnd() * 10, false, 20);
      for (let i = count(4, 8); i > 0; i--) put("grass", 0, 8 + rnd() * 6, false, 10);
      if (rnd() < 0.25) { const s = 14 + rnd() * 10; put("rock", s, s, true, 30); }
    } else {
      if (rnd() < 0.18) put("pond", 0, 60 + rnd() * 50, false, 120);
      for (let i = count(0, 2); i > 0; i--) put("tree", 15, 36 + rnd() * 16, true, 45);
      for (let i = count(1, 3); i > 0; i--) put("bush", 0, 14 + rnd() * 10, false, 20);
      for (let i = count(8, 14); i > 0; i--) put("grass", 0, 8 + rnd() * 6, false, 10);
      for (let i = count(4, 9); i > 0; i--) put("flower", 0, 4 + rnd() * 3, false, 10);
      if (rnd() < 0.35) { const s = 12 + rnd() * 10; put("rock", s, s, true, 30); }
    }
    return out;
  }

  /**
   * A map for one seed: squares are made once and kept (the furthest dropped past KEEP squares).
   * near(x, y, r) → the solid things within r · inView(x0, y0, x1, y1) → everything in that box · push(o, r) moves
   * o (x, y) out of anything solid it stands in, sliding round it; true when it did.
   */
  function make(seed) {
    seed = (seed >>> 0) || 1;
    const cache = new Map();
    const at = (cx, cy) => {
      const k = cx + "," + cy;
      let c = cache.get(k);
      if (!c) {
        if (cache.size >= KEEP) cache.delete(cache.keys().next().value);
        c = chunk(seed, cx, cy);
        c.solids = c.filter(o => o.solid);
        cache.set(k, c);
      }
      return c;
    };
    function near(x, y, r) {
      const out = [], x0 = Math.floor((x - r - 160) / CHUNK), x1 = Math.floor((x + r + 160) / CHUNK);
      const y0 = Math.floor((y - r - 160) / CHUNK), y1 = Math.floor((y + r + 160) / CHUNK);
      for (let cx = x0; cx <= x1; cx++) for (let cy = y0; cy <= y1; cy++)
        for (const o of at(cx, cy).solids) if ((o.x - x) ** 2 + (o.y - y) ** 2 <= (o.r + r) ** 2) out.push(o);
      return out;
    }
    function inView(x0, y0, x1, y1) {
      const out = [];
      for (let cx = Math.floor((x0 - 160) / CHUNK); cx <= Math.floor((x1 + 160) / CHUNK); cx++)
        for (let cy = Math.floor((y0 - 160) / CHUNK); cy <= Math.floor((y1 + 160) / CHUNK); cy++)
          for (const o of at(cx, cy)) if (o.x + o.size > x0 && o.x - o.size < x1 && o.y + o.size > y0 && o.y - o.size < y1) out.push(o);
      return out;
    }
    function push(o, r) {
      let moved = false;
      for (const s of near(o.x, o.y, r)) {
        const dx = o.x - s.x, dy = o.y - s.y, d = Math.hypot(dx, dy) || 0.01, need = s.r + r;
        if (d >= need) continue;
        o.x = s.x + dx / d * need; o.y = s.y + dy / d * need;
        moved = true;
      }
      return moved;
    }
    return { seed, near, inView, push, biome: (x, y) => biome(seed, Math.floor(x / CHUNK), Math.floor(y / CHUNK)) };
  }

  return { CHUNK, CLEAR, make, chunk, biome };
});
