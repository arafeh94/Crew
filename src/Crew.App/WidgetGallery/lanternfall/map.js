// Lanternfall's land, without the page: three lanes from keep to keep, the river across them, and what stands where. The
// battle and the picture both read it. Metres; x goes right, z towards the viewer. Dawn's half is Gloam's seen across the
// river: (x, z) there is (z, x) here. Loaded by index.html (window.LanternMap) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(); else root.LanternMap = make(); })(typeof self !== "undefined" ? self : this, function () {
  const sq = v => v * v, KEEP = [[-44, 44], [44, -44]], HALF = 6.4, WADE = 3.2, YARD = 11.5;   // never v ** 2: PCs may round it differently
  const path = (P, half) => { const S = [0]; for (let i = 1; i < P.length; i++) S.push(S[i - 1] + Math.sqrt(sq(P[i][0] - P[i - 1][0]) + sq(P[i][1] - P[i - 1][1]))); return { P, S, half, len: S[S.length - 1] }; };
  /** A lane from Dawn's half of it, up to the river; Gloam's half mirrors it. */
  const lane = l => path([...l, ...l.slice(0, -1).reverse().map(([x, z]) => [z, x])], HALF);
  const LANES = [lane([[-44, 44], [-46, 29], [-44.5, 11], [-47, -8], [-45, -26], [-38, -38]]), lane([[-44, 44], [-32, 31], [-19, 21], [-10, 8], [0, 0]]), lane([[-44, 44], [-29, 46], [-11, 44.5], [8, 47], [26, 45], [38, 38]])], NAMES = ["Top", "Middle", "Bottom"];
  const WATER = path([[-38, -38], [0, 0], [38, 38]], WADE), PATHS = [...LANES, WATER];
  function on(p, x, z) {
    let best = null; const { P, S } = p;
    for (let i = 1; i < P.length; i++) { const [a, b] = P[i - 1], u = P[i][0] - a, v = P[i][1] - b, l = u * u + v * v, t = Math.max(0, Math.min(1, ((x - a) * u + (z - b) * v) / l)), X = a + u * t, Z = b + v * t, d = sq(x - X) + sq(z - Z); if (!best || d < best.d) best = { d, s: S[i - 1] + (S[i] - S[i - 1]) * t, x: X, z: Z }; }
    best.d = Math.sqrt(best.d); return best;
  }
  /** The nearest point of a lane, or of whichever lane is closest: how far off it (d), how far along from Dawn's keep (s), where (x, z), and which (lane). */
  function near(x, z, l) { if (l != null) return { ...on(LANES[l], x, z), lane: l }; let best = null; for (let i = 0; i < 3; i++) { const q = on(LANES[i], x, z); if (!best || q.d < best.d) { best = q; q.lane = i; } } return best; }
  /** The point `s` along a lane, `off` metres to its right (seen from Dawn). */
  function along(p, s, off = 0) { const { P, S, len } = p; s = Math.max(0, Math.min(len, s)); let i = 1; while (i < P.length - 1 && S[i] < s) i++; const l = S[i] - S[i - 1], u = (P[i][0] - P[i - 1][0]) / l, v = (P[i][1] - P[i - 1][1]) / l, t = s - S[i - 1]; return [P[i - 1][0] + u * t - v * off, P[i - 1][1] + v * t + u * off]; }
  const at = (l, s, off) => along(LANES[l], s, off), len = l => LANES[l].len, yard = (x, z) => Math.min(...KEEP.map(([a, b]) => Math.sqrt(sq(x - a) + sq(z - b))));
  /** How far a place is from open ground's middle: a lane, or the yard around a keep. */
  const open = (x, z) => Math.min(near(x, z).d, Math.max(0, yard(x, z) - YARD + HALF));
  const river = (x, z) => Math.abs(x - z) / Math.sqrt(2);

  // ---------- where one can walk: the lanes, the yards and the shallow river
  const inside = (x, z) => yard(x, z) <= YARD || PATHS.some(p => on(p, x, z).d <= p.half);
  /** The nearest place one can stand. */
  function stand(x, z) {
    let best = null, val = 1e9; for (const [a, b] of KEEP) { const d = Math.sqrt(sq(x - a) + sq(z - b)); if (d <= YARD) return [x, z]; if (d - YARD < val) { val = d - YARD; best = [a + (x - a) / d * YARD, b + (z - b) / d * YARD]; } }
    for (const p of PATHS) { const q = on(p, x, z); if (q.d <= p.half) return [x, z]; if (q.d - p.half < val) { val = q.d - p.half; best = [q.x + (x - q.x) / q.d * p.half, q.z + (z - q.z) / q.d * p.half]; } } return best;
  }
  function clear(x, z, X, Z) { const n = Math.ceil(Math.sqrt(sq(X - x) + sq(Z - z)) / 1.2); for (let i = 1; i < n; i++) if (!inside(x + (X - x) * i / n, z + (Z - z) * i / n)) return false; return true; }
  // the ways between places, worked out once: stops along every path, and the next stop from each to each
  const STOPS = []; for (const p of PATHS) { const n = Math.round(p.len / 6); for (let i = 0; i <= n; i++) { const [x, z] = along(p, p.len * i / n); if (yard(x, z) > 7) STOPS.push([x, z]); } }
  const N = STOPS.length, D = new Float64Array(N * N).fill(1e9), NEXT = new Int16Array(N * N).fill(-1); for (let i = 0; i < N; i++) for (let j = 0; j < N; j++) { const [a, b] = STOPS[i], [c, d] = STOPS[j], l = Math.sqrt(sq(a - c) + sq(b - d)); if (l < 13 && clear(a, b, c, d)) { D[i * N + j] = l; NEXT[i * N + j] = j; } } for (let k = 0; k < N; k++) for (let i = 0; i < N; i++) for (let j = 0; j < N; j++) { const v = D[i * N + k] + D[k * N + j]; if (v < D[i * N + j] - 1e-9) { D[i * N + j] = v; NEXT[i * N + j] = NEXT[i * N + k]; } }
  /** Where to head first on the way from (x, z) to (X, Z): the goal itself if nothing is between. */
  function route(x, z, X, Z) {
    if (clear(x, z, X, Z)) return [X, Z]; let b = 0, db = 1e9; STOPS.forEach(([p, q], i) => { const d = sq(p - X) + sq(q - Z); if (d < db) { db = d; b = i; } });
    let a = -1, da = 1e9; STOPS.forEach(([p, q], i) => { const d = Math.sqrt(sq(p - x) + sq(q - z)), v = d + D[i * N + b]; if (d < 14 && v < da && clear(x, z, p, q)) { da = v; a = i; } }); if (a < 0) { STOPS.forEach(([p, q], i) => { const d = sq(p - x) + sq(q - z); if (d < da) { da = d; a = i; } }); return STOPS[a]; }
    for (let i = 0, n = a; i < 4 && n !== b; i++) { n = NEXT[n * N + b]; if (n < 0 || !clear(x, z, STOPS[n][0], STOPS[n][1])) break; a = n; } return STOPS[a];
  }

  /** Both sides' buildings and lanterns (side 0 Dawn, 1 Gloam, -1 unlit). s counts from the owner's keep. */
  const PLACES = [], both = (k, l, s, off) => { const [x, z] = l < 0 ? KEEP[0] : at(l, s, off); PLACES.push({ k, p: 0, x, z, s, lane: l }, { k, p: 1, x: z, z: x, s, lane: l }); };
  both("keep", -1, 0, 0); for (const [l, a, b, o] of [[0, 29, 55, 1], [1, 23, 41, 1], [2, 29, 55, -1]]) { both("shrine", l, a, -4.6 * o); both("shrine", l, b, 4.6 * o); both("post", l, a + (b - a) / 2, -5.4 * o); both("post", l, b + (l === 1 ? 10 : 15), 5.4 * o); }
  for (const v of [-42.4, -20, -4.6, 4.6, 20, 42.4]) PLACES.push({ k: "post", p: -1, x: v, z: v, s: 0, lane: -1 });
  const home = p => p ? [38.6, -38.6] : [-38.6, 38.6];
  return { LANES, NAMES, KEEP, HALF, YARD, near, at, len, open, yard, river, inside, stand, clear, route, home, PLACES, W: 120, H: 120 };
});
