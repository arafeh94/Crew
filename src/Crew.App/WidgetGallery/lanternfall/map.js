// Lanternfall's land, without the page: the lane from keep to keep, the river, and what stands where. The battle and the
// picture both read it. Metres; x goes right, z towards the viewer. The two halves mirror each other through the middle.
// Loaded by index.html (window.LanternMap) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(); else root.LanternMap = make(); })(typeof self !== "undefined" ? self : this, function () {
  const sq = v => v * v;   // never v ** 2: PCs may round it differently
  const P = [[-52, 30], [-39, 26], [-25, 13], [-11, 7], [0, 0], [11, -7], [25, -13], [39, -26], [52, -30]], S = [0], HALF = 6.4;
  for (let i = 1; i < P.length; i++) S.push(S[i - 1] + Math.sqrt(sq(P[i][0] - P[i - 1][0]) + sq(P[i][1] - P[i - 1][1])));
  const LEN = S[S.length - 1];
  /** The lane's nearest point: how far off it (d), how far along from Dawn's keep (s), and where (x, z). */
  function near(x, z) {
    let best = null;
    for (let i = 1; i < P.length; i++) { const [a, b] = P[i - 1], u = P[i][0] - a, v = P[i][1] - b, l = u * u + v * v, t = Math.max(0, Math.min(1, ((x - a) * u + (z - b) * v) / l)), X = a + u * t, Z = b + v * t, d = sq(x - X) + sq(z - Z); if (!best || d < best.d) best = { d, s: S[i - 1] + (S[i] - S[i - 1]) * t, x: X, z: Z }; }
    best.d = Math.sqrt(best.d); return best;
  }
  /** The point `s` along the lane, `off` metres to its right (seen from Dawn). */
  function at(s, off = 0) { s = Math.max(0, Math.min(LEN, s)); let i = 1; while (i < P.length - 1 && S[i] < s) i++; const l = S[i] - S[i - 1], u = (P[i][0] - P[i - 1][0]) / l, v = (P[i][1] - P[i - 1][1]) / l, t = s - S[i - 1]; return [P[i - 1][0] + u * t - v * off, P[i - 1][1] + v * t + u * off]; }
  const river = (x, z) => Math.abs(x * 11 - z * 7) / Math.sqrt(170);
  /** Both sides' buildings and the lanterns along the lane (side 0 Dawn, 1 Gloam, -1 unlit). */
  const PLACES = []; const both = (k, s, off) => { for (const p of [0, 1]) { const [x, z] = at(p ? LEN - s : s, p ? -off : off); PLACES.push({ k, p, x, z, s: p ? LEN - s : s }); } };
  both("keep", 5, 0); both("shrine", 24, -4.6); both("shrine", 43, 4.6); both("post", 15, 5.2); both("post", 33, 5.2); both("post", 51, -5.2); for (const q of [-1, 1]) { const [x, z] = at(LEN / 2 + q * 4.4, -q * 5.4); PLACES.push({ k: "post", p: -1, x, z, s: LEN / 2 }); }
  return { P, S, LEN, HALF, near, at, river, PLACES, W: 120, H: 84 };
});
