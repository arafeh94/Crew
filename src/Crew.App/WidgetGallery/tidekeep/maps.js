// Tidekeep's islands: land, rock to quarry, and the sandbars that only show at low tide. The same map comes out the
// same on every PC (whole-number noise, no clock, no Math.random). Loaded by index.html (window.TideMaps) and the tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.TideMaps = make();
})(typeof self !== "undefined" ? self : this, function () {
  const N = 112, SEA = 0, LAND = 1, SAND = 2, ROCK = 3;
  const LIST = [
    { id: "skerries", name: "Four Skerries", about: "Four islands. Sandbars join them all at low tide.", seed: 4, r: 21, at: [[27, 27], [85, 27], [85, 85], [27, 85]], bars: [[0, 1], [1, 2], [2, 3], [3, 0]] },
    { id: "sandbar", name: "The Long Sandbar", about: "Four islands in a row. The two in the middle have a neighbour on each side.", seed: 9, r: 19, at: [[21, 21], [40, 66], [73, 40], [90, 90]], bars: [[0, 1], [1, 2], [2, 3]] },
    { id: "ring", name: "Broken Ring", about: "Four islands in a ring. Two ways in, and two ways out.", seed: 15, r: 20, at: [[56, 22], [90, 56], [56, 90], [22, 56]], bars: [[0, 1], [1, 2], [2, 3], [3, 0]] },
  ];
  const byId = id => LIST.find(m => m.id === id) || null;
  const hash = (x, y, s) => { let n = (Math.imul(x, 374761393) + Math.imul(y, 668265263) + Math.imul(s, 1440662683)) | 0; n = Math.imul(n ^ (n >>> 13), 1274126177); return ((n ^ (n >>> 16)) >>> 0) / 4294967296; };
  function noise(x, y, s) { const i = Math.floor(x), j = Math.floor(y), a = x - i, b = y - j, u = a * a * (3 - 2 * a), v = b * b * (3 - 2 * b), p = hash(i, j, s) * (1 - u) + hash(i + 1, j, s) * u, q = hash(i, j + 1, s) * (1 - u) + hash(i + 1, j + 1, s) * u; return p * (1 - v) + q * v; }
  /** {land, at, bars}: land[y * N + x] is SEA, LAND, SAND or ROCK. */
  function build(id) {
    const m = byId(id) || LIST[0], land = new Uint8Array(N * N);
    for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) {
      const n = noise(x / 7, y / 7, m.seed) * .7 + noise(x / 3, y / 3, m.seed + 1) * .3; let t = SEA;
      for (const [i, j] of m.bars) {
        const [ax, ay] = m.at[i], [bx, by] = m.at[j], dx = bx - ax, dy = by - ay, f = Math.min(1, Math.max(0, ((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy))), ex = x - ax - f * dx, ey = y - ay - f * dy, w = 2.6 + n * 2.2;
        if (ex * ex + ey * ey < w * w) t = SAND;
      }
      for (const [ax, ay] of m.at) { const r = m.r * (.72 + n * .42), dx = x - ax, dy = y - ay, d = dx * dx + dy * dy; if (d < r * r) t = d > 110 && noise(x / 4, y / 4, m.seed + 7) > .7 ? ROCK : LAND; }
      if (x < 2 || y < 2 || x > N - 3 || y > N - 3) t = SEA;
      land[y * N + x] = t;
    }
    // Every island gets rock beside its hold, so nobody starts without stone.
    for (const [ax, ay] of m.at) for (let j = 0; j < 4; j++) for (let i = 0; i < 4; i++) land[(ay - 11 + j) * N + ax + 4 + i] = ROCK;
    return { land, at: m.at, bars: m.bars };
  }
  return { N, SEA, LAND, SAND, ROCK, LIST, byId, build, noise, hash };
});
