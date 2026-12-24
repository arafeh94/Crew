// Overtake's maps, without the page: each track's shape, what the ground does to a car, and the things beside the
// road (trees, rocks, buildings) placed the same way on every PC. All in the map's own units: 1280 × 720, scaled to
// the window when drawn. Loaded by index.html (window.OvertakeTracks) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.OvertakeTracks = make();
})(typeof self !== "undefined" ? self : this, function () {
  const W = 1280, H = 720;
  const HALF = 44;      // half the road's width
  const LINE = 250;     // the start line, along the lap

  // verts: the corners in driving order, each rounded by r. grip: how fast a slide stops (1 / s). grass: the fastest
  // a car goes off the road. hud: where the standings go, on ground inside the track. item: what grows beside the
  // road. water: [x0, y0, x1, y1] to fall into. slick: a patch on the road {s along the lap, off, kind}.
  const MAPS = [
    { id: "cedar-loop", name: "Cedar Loop", note: "Medium", r: 70, grip: 9, grass: 120, item: "tree", count: 34, hud: [146, 226], slicks: [{ s: 2250, off: 14, kind: "oil" }],
      verts: [[80, 90], [470, 90], [470, 370], [690, 370], [690, 90], [1200, 90], [1200, 330], [880, 330], [880, 490], [1200, 490], [1200, 636], [80, 636]] },
    { id: "dune-run", name: "Dune Run", note: "Fast", r: 70, grip: 8, grass: 95, item: "desert", count: 22, hud: [483, 330], slicks: [{ s: 2500, off: -14, kind: "oil" }],
      verts: [[80, 84], [1200, 84], [1200, 636], [990, 636], [990, 300], [750, 300], [750, 636], [80, 636], [80, 460], [420, 460], [420, 270], [80, 270]] },
    { id: "snow-pass", name: "Snow Pass", note: "Slippery", r: 70, grip: 5, grass: 100, item: "pine", count: 32, hud: [180, 158], slicks: [{ s: 2350, off: 0, kind: "ice" }],
      verts: [[80, 84], [560, 84], [560, 260], [800, 260], [800, 84], [1200, 84], [1200, 440], [900, 440], [900, 636], [560, 636], [560, 450], [320, 450], [320, 636], [80, 636]] },
    { id: "harbour", name: "Harbour", note: "Fast", r: 70, grip: 9, grass: 120, item: "palm", count: 24, hud: [150, 156], slicks: [{ s: 2150, off: 14, kind: "oil" }],
      water: [[832, 0, 1280, 228], [0, 512, 348, 720]],
      verts: [[80, 84], [760, 84], [760, 300], [1200, 300], [1200, 636], [930, 636], [930, 480], [710, 480], [710, 636], [420, 636], [420, 440], [80, 440]] },
    { id: "autumn-park", name: "Autumn Park", note: "Easy", r: 70, grip: 9, grass: 130, item: "autumn", count: 36, hud: [480, 190], slicks: [{ s: 1980, off: 12, kind: "oil" }],
      pond: [780, 520, 66, 35],
      verts: [[360, 84], [1200, 84], [1200, 260], [940, 260], [940, 440], [1200, 440], [1200, 636], [360, 636], [360, 470], [80, 470], [80, 250], [360, 250]] },
    { id: "downtown", name: "Downtown", note: "Tight corners", r: 62, grip: 9, grass: 150, item: "block", count: 60, hud: [419, 296], slicks: [{ s: 2500, off: 12, kind: "oil" }],
      verts: [[80, 80], [620, 80], [620, 250], [860, 250], [860, 80], [1200, 80], [1200, 640], [940, 640], [940, 430], [680, 430], [680, 640], [80, 640], [80, 420], [360, 420], [360, 250], [80, 250]] },
  ];
  const HUD_W = 204, HUD_H = 208;

  /** The same numbers on every PC from the same seed (mulberry32). */
  function random(seed) {
    let a = seed >>> 0;
    return () => { a = (a + 0x6D2B79F5) | 0; let t = Math.imul(a ^ (a >>> 15), 1 | a); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  }

  /** The road's middle as points about 4 apart, corners rounded: [{x, y, bend}] and the distance along to each. */
  function centre(verts, r) {
    const P = [], n = verts.length;
    const unit = (p, q) => { const d = Math.hypot(q[0] - p[0], q[1] - p[1]); return [(q[0] - p[0]) / d, (q[1] - p[1]) / d]; };
    const straight = (x, y) => {
      const q = P[P.length - 1], m = Math.max(1, Math.floor(Math.hypot(x - q.x, y - q.y) / 4));
      for (let k = 1; k < m; k++) P.push({ x: q.x + (x - q.x) * k / m, y: q.y + (y - q.y) * k / m, bend: false });
    };
    for (let i = 0; i < n; i++) {
      const b = verts[i], d1 = unit(verts[(i + n - 1) % n], b), d2 = unit(b, verts[(i + 1) % n]);
      const s = [b[0] - d1[0] * r, b[1] - d1[1] * r], c = [s[0] + d2[0] * r, s[1] + d2[1] * r];
      if (P.length) straight(s[0], s[1]);
      for (let k = 0; k <= 24; k++) {
        const t = k / 24 * Math.PI / 2;
        P.push({ x: c[0] - d2[0] * r * Math.cos(t) + d1[0] * r * Math.sin(t), y: c[1] - d2[1] * r * Math.cos(t) + d1[1] * r * Math.sin(t), bend: true });
      }
    }
    straight(P[0].x, P[0].y);
    const S = [0];
    for (let i = 0; i < P.length; i++) { const q = P[(i + 1) % P.length]; S.push(S[i] + Math.hypot(q.x - P[i].x, q.y - P[i].y)); }
    return { P, S };
  }

  const mod = (v, m) => ((v % m) + m) % m;

  /** A map ready to race: its road, and what stands beside it. */
  function build(map) {
    const { P, S } = centre(map.verts, map.r), N = P.length, len = S[N];
    const index = s => { let lo = 0, hi = N - 1; while (lo < hi) { const m = (lo + hi + 1) >> 1; if (S[m] <= s) lo = m; else hi = m - 1; } return lo; };

    /** The place `s` along the lap and `off` to the right of the road's middle: {x, y, a (the way the road goes)}. */
    function at(s, off) {
      s = mod(s, len);
      const i = index(s), p = P[i], q = P[(i + 1) % N], t = (s - S[i]) / ((S[i + 1] - S[i]) || 1), a = Math.atan2(q.y - p.y, q.x - p.x);
      return { x: p.x + (q.x - p.x) * t - Math.sin(a) * (off || 0), y: p.y + (q.y - p.y) * t + Math.cos(a) * (off || 0), a, bend: p.bend };
    }

    /**
     * Where (x, y) is on the road: {s, off, d (distance from its middle)}. Only the road near `near` counts, so a car
     * that cuts across to another part of the track doesn't get the distance it skipped.
     */
    function project(x, y, near) {
      const all = near == null, i0 = all ? 0 : index(mod(near, len));
      let best = null;
      for (let k = all ? 0 : -22; k < (all ? N : 22); k++) {
        const i = mod(i0 + k, N), p = P[i], q = P[(i + 1) % N], dx = q.x - p.x, dy = q.y - p.y, l2 = dx * dx + dy * dy || 1;
        const t = Math.max(0, Math.min(1, ((x - p.x) * dx + (y - p.y) * dy) / l2)), ex = x - p.x - dx * t, ey = y - p.y - dy * t, d = Math.hypot(ex, ey);
        if (!best || d < best.d) best = { d, s: S[i] + (S[i + 1] - S[i]) * t, off: dx * ey - dy * ex < 0 ? -d : d };
      }
      return best;
    }

    const T = { map, P, S, len, at, project };
    T.slicks = map.slicks.map(k => ({ ...at(k.s, k.off), kind: k.kind, rx: k.kind === "ice" ? 40 : 26, ry: k.kind === "ice" ? 22 : 11 }));
    T.things = scatter(T);
    return T;
  }

  /** The trees, rocks or buildings: {x, y, r, v} (round) or {x, y, w, h, v} (a block), clear of the road and the standings. */
  function scatter(T) {
    const { map } = T, rand = random([...map.id].reduce((h, c) => (Math.imul(h, 31) + c.charCodeAt(0)) | 0, 7)), list = [];
    const keep = [[map.hud[0], map.hud[1], map.hud[0] + HUD_W, map.hud[1] + HUD_H], ...(map.water || []).map(w => [w[0] - 20, w[1] - 20, w[2] + 20, w[3] + 20])];
    if (map.pond) { const [x, y, rx, ry] = map.pond; keep.push([x - rx - 12, y - ry - 12, x + rx + 12, y + ry + 12]); }
    const mid = T.P.filter((_, i) => i % 3 === 0); // close enough to keep things off the road, and quick
    const clear = (x, y) => { let d = Infinity; for (const p of mid) d = Math.min(d, (p.x - x) ** 2 + (p.y - y) ** 2); return Math.sqrt(d); };
    if (map.item === "block") {
      for (let i = 0; i < 8000 && list.length < map.count; i++) {
        const w = [44, 60, 80, 110][Math.floor(rand() * 4)], h = [40, 56, 80][Math.floor(rand() * 3)], v = rand();
        const x = 4 + Math.floor(rand() * (W - w - 8) / 6) * 6, y = 4 + Math.floor(rand() * (H - h - 8) / 6) * 6;
        const hit = (a, b, c, d, m) => x < c + m && a < x + w + m && y < d + m && b < y + h + m;
        if (keep.some(k => hit(...k, 4)) || list.some(b => hit(b.x, b.y, b.x + b.w, b.y + b.h, 8))) continue;
        let near = Infinity;
        for (let a = 0; a <= 4; a++) for (let b = 0; b <= 4; b++) near = Math.min(near, clear(x + w * a / 4, y + h * b / 4));
        if (near >= 60) list.push({ x, y, w, h, v });
      }
      return list;
    }
    for (let i = 0; i < 2500 && list.length < map.count; i++) {
      const x = 16 + rand() * (W - 32), y = 16 + rand() * (H - 32), r = [13, 16, 20][Math.floor(rand() * 3)], v = rand();
      if (keep.some(k => x > k[0] - r - 4 && x < k[2] + r + 4 && y > k[1] - r - 4 && y < k[3] + r + 4)) continue;
      if (list.some(q => Math.hypot(x - q.x, y - q.y) < r + q.r + 8) || clear(x, y) < 58 + r) continue;
      list.push({ x, y, r, v });
    }
    return list;
  }

  const byId = id => MAPS.find(m => m.id === id) || null;
  return { W, H, HALF, LINE, HUD_W, HUD_H, MAPS, build, byId, random };
});
