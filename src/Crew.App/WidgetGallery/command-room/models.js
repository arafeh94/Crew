// Command Room's models: every building, vehicle, soldier, rock and tree as a small 3D mesh, made from a few shapes.
// x and y are in tiles, z in pixels of height. Loaded by index.html (window.CommandModels) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.CommandModels = make();
})(typeof self !== "undefined" ? self : this, function () {
  const TALL = 39.2;                                   // pixels of height in one tile, at the angle we look from
  const MAT = { plain: 0, team: 1, glow: 2, metal: 3, glass: 4 };
  const rgb = c => [1, 3, 5].map(i => parseInt(c.slice(i, i + 2), 16) / 255);

  /** A mesh being built. `v` holds 10 numbers a corner: place, direction, colour, material. */
  function mesh() {
    const v = []; let T = { x: 0, y: 0, z: 0, c: 1, s: 0 };
    const put = (p, n, col, m) => {
      v.push(T.x + p[0] * T.c - p[1] * T.s, T.y + p[0] * T.s + p[1] * T.c, (T.z + p[2]) / TALL, n[0] * T.c - n[1] * T.s, n[0] * T.s + n[1] * T.c, n[2], col[0], col[1], col[2], m);
    };
    const unit = n => { const l = Math.hypot(...n) || 1; return n.map(a => a / l); };
    /** A flat face, any number of corners in a ring. */
    function face(ps, c, m = 0) {
      let x = 0, y = 0, z = 0; ps.forEach((a, i) => { const b = ps[(i + 1) % ps.length], az = a[2] / TALL, bz = b[2] / TALL; x += (a[1] - b[1]) * (az + bz); y += (az - bz) * (a[0] + b[0]); z += (a[0] - b[0]) * (a[1] + b[1]); });
      if (Math.hypot(x, y, z) < 1e-9) return; const n = unit([x, y, z]), col = rgb(c); for (let i = 1; i < ps.length - 1; i++) for (const p of [ps[0], ps[i], ps[i + 1]]) put(p, n, col, m);
    }
    const up = (ring, z) => ring.map(p => [p[0], p[1], z]);
    function inset(ring, d) { const n = ring.length, X = ring.reduce((a, p) => a + p[0], 0) / n, Y = ring.reduce((a, p) => a + p[1], 0) / n; return ring.map(([x, y]) => { const l = Math.hypot(X - x, Y - y) || 1; return [x + (X - x) / l * d, y + (Y - y) / l * d]; }); }
    /** Two rings with as many corners, joined. */
    const loft = (a, b, c, m) => a.forEach((p, i) => { const j = (i + 1) % a.length; face([p, a[j], b[j], b[i]], c, m); });
    /** A solid on a floor plan. b: how much its top edge is cut away; in: how much it leans in; top: another colour there. */
    function prism(ring, z, h, c, o = {}) {
      const m = o.m || 0, b = o.b == null ? .035 : o.b, lean = o.in ? inset(ring, o.in) : ring; loft(up(ring, z), up(lean, z + h - b * TALL), c, m); const t = inset(lean, b * 1.4); loft(up(lean, z + h - b * TALL), up(t, z + h), c, m); face(up(t, z + h), o.top || c, o.mt == null ? m : o.mt);
    }
    function box(x, y, w, d, z, h, c, o = {}) { const k = o.cut || 0; prism(k ? [[x + k, y], [x + w - k, y], [x + w, y + k], [x + w, y + d - k], [x + w - k, y + d], [x + k, y + d], [x, y + d - k], [x, y + k]] : [[x, y], [x + w, y], [x + w, y + d], [x, y + d]], z, h, c, o); }
    /** Turned on a lathe: profile [[radius, z], ...] from the bottom up, round (x, y). */
    function lathe(x, y, prof, c, o = {}) {
      const n = o.seg || 20, m = o.m || 0, col = rgb(c), at = (i, r, z) => { const a = i / n * 2 * Math.PI; return [x + Math.cos(a) * r, y + Math.sin(a) * r, z]; };
      for (let k = 0; k < prof.length - 1; k++) {
        const [r, z] = prof[k], [R, Z] = prof[k + 1], dr = R - r, dz = (Z - z) / TALL, l = Math.hypot(dr, dz) || 1, nn = i => { const a = i / n * 2 * Math.PI; return [Math.cos(a) * dz / l, Math.sin(a) * dz / l, -dr / l]; };
        for (let i = 0; i < n; i++) { const q = [[at(i, r, z), nn(i)], [at(i + 1, r, z), nn(i + 1)], [at(i + 1, R, Z), nn(i + 1)], [at(i, R, Z), nn(i)]]; for (const j of [0, 1, 2, 0, 2, 3]) put(q[j][0], q[j][1], col, m); }
      }
    }
    const cyl = (x, y, r, z, h, c, o = {}) => { const b = o.b == null ? .03 : o.b, R = o.r2 == null ? r : o.r2; lathe(x, y, [[r, z], [R, z + h - b * TALL], [R - b, z + h], [0, z + h]], c, o); };
    const ball = (x, y, z, r, c, o = {}) => { const p = [], k = o.k || 6, from = o.half ? 0 : -k; for (let i = from; i <= k; i++) { const a = i / k * Math.PI / 2; p.push([Math.cos(a) * r, z + Math.sin(a) * r * TALL * (o.sz || 1)]); } lathe(x, y, p, c, { seg: 14, ...o }); };
    /** A round bar from a to b. */
    function tube(a, b, r, c, o = {}) {
      const n = o.seg || 10, m = o.m || 0, col = rgb(c), R = o.r2 == null ? r : o.r2, A = [a[0], a[1], a[2] / TALL], B = [b[0], b[1], b[2] / TALL], d = unit(B.map((q, i) => q - A[i])), s = Math.abs(d[2]) > .9 ? [1, 0, 0] : [0, 0, 1];
      const u = unit([d[1] * s[2] - d[2] * s[1], d[2] * s[0] - d[0] * s[2], d[0] * s[1] - d[1] * s[0]]), w = [d[1] * u[2] - d[2] * u[1], d[2] * u[0] - d[0] * u[2], d[0] * u[1] - d[1] * u[0]];
      const nn = i => { const t = i / n * 2 * Math.PI; return u.map((q, k) => q * Math.cos(t) + w[k] * Math.sin(t)); }, at = (P, i, q) => { const e = nn(i); return [P[0] + e[0] * q, P[1] + e[1] * q, (P[2] + e[2] * q) * TALL]; };
      for (let i = 0; i < n; i++) { const q = [[at(A, i, r), nn(i)], [at(A, i + 1, r), nn(i + 1)], [at(B, i + 1, R), nn(i + 1)], [at(B, i, R), nn(i)]]; for (const j of [0, 1, 2, 0, 2, 3]) put(q[j][0], q[j][1], col, m); }
      for (const [P, q] of [[A, r], [B, R]]) face(Array.from({ length: n }, (_, i) => at(P, i, q)), o.end || c, o.end ? 0 : m);
    }
    /** A side view [[x, z], ...] pulled out from y0 to y1. */
    function slab(side, y0, y1, c, o = {}) { const m = o.m || 0, b = o.b || 0, X = side.reduce((a, p) => a + p[0], 0) / side.length, Z = side.reduce((a, p) => a + p[1], 0) / side.length, cut = side.map(([x, z]) => [x + (X - x) * b, z + (Z - z) * b]), at = (s, y) => s.map(([x, z]) => [x, y, z]), e = b ? .03 : 0; loft(at(side, y0 + e), at(side, y1 - e), c, m); if (e) { loft(at(cut, y0), at(side, y0 + e), c, m); loft(at(side, y1 - e), at(cut, y1), c, m); } face(at(cut, y0), c, m); face(at(cut, y1), c, m); }
    /** Everything f draws, moved to (x, y, z) and turned by a. */
    function at(x, y, z, a, f) { const was = T, c = Math.cos(a), s = Math.sin(a); T = { x: was.x + x * was.c - y * was.s, y: was.y + x * was.s + y * was.c, z: was.z + z, c: was.c * c - was.s * s, s: was.s * c + was.c * s }; f(); T = was; }
    return { v, face, loft, prism, box, lathe, cyl, ball, tube, slab, at };
  }

  // ---------- the palette
  const WALL = "#B3AB99", WALL2 = "#8F897C", STONE = "#8F8D86", PAD = "#77766F", DARK = "#2D2E2C", STEEL = "#8C9196", GUN = "#3A3D40", LIGHT = "#FFD27A", PIPE = "#B9B4A8", AMBER = "#E0A92C", TEAM = "#FFFFFF", TEAM2 = "#B8B8B8", GLASS = "#22384A", RUST = "#8A5A3A";
  const team = { m: MAT.team }, metal = { m: MAT.metal }, glass = { m: MAT.glass, b: .01 }, glow = { m: MAT.glow, b: .01 };
  function pad(g, w, d) { g.box(.04, .04, w - .08, d - .08, 0, 3, PAD, { cut: .12, b: .03 }); for (let i = 1; i < w; i++) g.box(i - .012, .1, .024, d - .2, 2.6, .7, "#5F5E58", { b: 0 }); for (let i = 1; i < d; i++) g.box(.1, i - .012, w - .2, .024, 2.6, .7, "#5F5E58", { b: 0 }); }
  /** Yellow and black along the front of a pad. */
  function hazard(g, x, y, w, z = 3) { const n = Math.round(w / .12); for (let i = 0; i < n; i++) g.box(x + i * w / n, y, w / n, .08, z, .6, i % 2 ? DARK : AMBER, { b: 0 }); }
  const fan = (g, x, y, r, z) => { g.cyl(x, y, r, z, 4, STEEL, metal); g.cyl(x, y, r * .78, z + 3.4, 1, DARK, { b: 0 }); for (let i = 0; i < 4; i++) g.at(x, y, z + 4.2, i * Math.PI / 4, () => g.box(-r * .7, -.018, r * 1.4, .036, 0, .6, STEEL, { b: 0 })); };
  const vent = (g, x, y, w, d, z) => { g.box(x, y, w, d, z, 6, WALL2); for (let i = 0; i < 3; i++) g.box(x + .03, y + d * (.2 + i * .26), w - .06, .03, z + 5.6, .8, DARK, { b: 0 }); };
  const windows = (g, x, y, n, step, w, z, h, front, lit) => { for (let i = 0; i < n; i++) front ? g.box(x + i * step, y, w, .03, z, h, lit && i % 3 === 1 ? LIGHT : GLASS, lit && i % 3 === 1 ? glow : glass) : g.box(x, y + i * step, .03, w, z, h, lit && i % 3 === 0 ? LIGHT : GLASS, lit && i % 3 === 0 ? glow : glass); };
  const bags = (g, list) => { for (const [x, y, z] of list) g.ball(x, y, z || 5, .1, "#B49E6C", { sz: .55, seg: 9, k: 3 }); };

  const BUILD = {
    hq(g) {
      pad(g, 4, 4); hazard(g, 1.35, 3.82, 1.2);
      g.box(.3, .3, 3.3, 3.3, 3, 30, WALL, { cut: .3, b: .06 }); g.box(.24, .24, 3.42, 3.42, 3, 7, WALL2, { cut: .32 });
      windows(g, .75, 3.585, 2, .3, .2, 18, 7, true, true); windows(g, 2.65, 3.585, 2, .3, .2, 18, 7, true, true); windows(g, 3.585, .75, 8, .3, .2, 18, 7, false, true);
      g.box(1.42, 3.5, 1.05, .22, 3, 25, WALL2, { b: .04 }); g.box(1.54, 3.66, .8, .08, 3, 19, GUN, metal); g.box(1.93, 3.735, .02, .02, 3, 19, "#17181A", { b: 0 }); g.box(1.5, 3.72, .9, .03, 23.5, 2, LIGHT, glow);
      for (const [x, y] of [[.42, .42], [3.2, .42], [.42, 3.2], [3.2, 3.2]]) g.box(x, y, .28, .28, 33, 5, TEAM, { ...team, b: .04 });
      g.box(.62, .62, 2.1, 2.1, 33, 24, TEAM, { ...team, cut: .28, b: .07, in: .1 }); g.box(.7, .7, 1.94, 1.94, 45, 6, GLASS, { ...glass, cut: .26 }); g.box(.8, .8, 1.74, 1.74, 57, 5, WALL, { cut: .24 }); g.box(1.02, 1.02, .8, .8, 62, 9, WALL2, { cut: .12 });
      g.cyl(3.13, 1.5, .4, 33, 2, "#55564F", { seg: 28 }); g.lathe(3.13, 1.5, [[.34, 35.2], [.3, 35.4]], "#F3EFE3", { seg: 28 }); g.box(3.02, 1.34, .05, .32, 35, .6, "#F3EFE3", { b: 0 }); g.box(3.2, 1.34, .05, .32, 35, .6, "#F3EFE3", { b: 0 }); g.box(3.05, 1.475, .17, .05, 35, .6, "#F3EFE3", { b: 0 });
      vent(g, 1.1, 2.95, .5, .34, 33); vent(g, 1.8, 2.95, .5, .34, 33); fan(g, 3.13, 2.55, .2, 33); g.tube([2.3, 2.3, 57], [2.3, 2.3, 100], .022, STEEL, metal); g.tube([2.3, 2.3, 100], [2.3, 2.3, 116], .01, STEEL, metal); g.ball(2.3, 2.3, 101, .035, "#FF5A4A", { m: MAT.glow }); g.tube([.95, 2.4, 57], [.95, 2.4, 86], .014, STEEL, metal);
    },
    power(g) {
      pad(g, 3, 2); g.box(.18, .18, 2.64, 1.25, 3, 17, WALL, { cut: .12, b: .05 }); g.box(.14, .14, 2.72, 1.33, 3, 5, WALL2, { cut: .13 });
      for (const x of [.86, 2.14]) { const p = []; for (let i = 0; i <= 12; i++) { const t = i / 12; p.push([.52 - .3 * Math.sin(t * 2.2) * .62 + (t > .8 ? (t - .8) * .18 : 0), 18 + t * 46]); } g.lathe(x, .78, p, "#BDB7A8", { seg: 30 }); const top = p[12][0]; g.lathe(x, .78, [[top, 64], [top - .045, 64.6], [top - .06, 56], [0, 50]], "#4A4A46", { seg: 30 }); g.lathe(x, .78, [[p[9][0] + .012, 18 + 46 * .75], [p[10][0] + .012, 18 + 46 * .84]], TEAM, { ...team, seg: 30 }); }
      g.box(.3, 1.5, .95, .32, 3, 13, TEAM, { ...team, b: .04 }); g.box(.36, 1.8, .82, .03, 6, 5, "#7CF0C0", glow); for (let i = 0; i < 3; i++) { g.box(1.5 + i * .4, 1.52, .28, .28, 3, 9, STEEL, metal); g.cyl(1.64 + i * .4, 1.66, .05, 12, 8, "#C9764A", { seg: 10 }); g.ball(1.64 + i * .4, 1.66, 21, .05, "#E9E4D6"); }
      g.tube([1.25, 1.62, 9], [1.5, 1.62, 9], .035, PIPE, metal); g.tube([1.5, .3, 21], [1.5, 1.3, 21], .05, PIPE, metal); windows(g, 2.83, .4, 3, .3, .18, 10, 5, false, true);
    },
    refinery(g) {
      pad(g, 3, 3); g.box(.2, .2, 2.6, 1.35, 3, 28, WALL, { cut: .14, b: .05 }); g.box(.15, .15, 2.7, 1.45, 3, 7, WALL2, { cut: .15 }); g.box(.32, .32, 1.15, 1.05, 31, 15, TEAM, { ...team, cut: .1, b: .06 }); fan(g, .9, .85, .26, 46);
      g.cyl(2.2, .87, .47, 31, 24, AMBER, { ...metal, seg: 28, b: .08 }); g.lathe(2.2, .87, [[.485, 38], [.485, 40]], "#8E6A1C", { seg: 28 }); g.lathe(2.2, .87, [[.485, 47], [.485, 49]], "#8E6A1C", { seg: 28 }); g.cyl(2.2, .87, .1, 54, 4, STEEL, metal);
      g.cyl(1.66, .38, .1, 31, 48, WALL2, { seg: 14, r2: .075 }); g.lathe(1.66, .38, [[.088, 66], [.084, 72]], "#C0453A", { seg: 14 }); g.cyl(1.66, .38, .05, 78, 1.4, DARK, { b: 0 });
      g.tube([1.47, .75, 40], [1.75, .8, 40], .05, PIPE, metal); g.tube([2.75, 1.0, 34], [2.75, 1.0, 10], .055, PIPE, metal); g.tube([2.4, 1.2, 34], [2.75, 1.0, 34], .05, PIPE, metal);
      g.box(.28, 1.72, 2.44, 1.1, 3, 1, "#4C4B47", { b: .01 }); hazard(g, .28, 2.76, 2.44, 3.6); g.box(.28, 1.72, .06, 1.04, 3, 2, AMBER, { b: 0 }); g.box(2.66, 1.72, .06, 1.04, 3, 2, AMBER, { b: 0 });
      g.box(.55, 1.5, 1.9, .16, 3, 21, GUN, metal); for (let i = 0; i < 5; i++) g.box(.6, 1.655, 1.8, .015, 5 + i * 3.4, .8, "#1C1D1F", { b: 0 }); g.box(.5, 1.52, 2, .2, 24, 2.4, LIGHT, glow); windows(g, 2.785, .45, 3, .33, .2, 16, 7, false, true);
    },
    barracks(g) {
      pad(g, 3, 2); g.box(.2, .25, 2.6, 1.4, 3, 15, WALL, { b: .02 }); g.box(.15, .2, 2.7, 1.5, 3, 5, WALL2);
      const n = 12, arc = []; for (let i = 0; i <= n; i++) { const a = Math.PI * i / n; arc.push([.95 - Math.cos(a) * .76, 18 + Math.sin(a) * 19]); }
      for (let i = 0; i < n; i++) g.face([[.14, arc[i][0], arc[i][1]], [2.86, arc[i][0], arc[i][1]], [2.86, arc[i + 1][0], arc[i + 1][1]], [.14, arc[i + 1][0], arc[i + 1][1]]], TEAM, MAT.team);
      for (const x of [.24, 2.76]) g.face(arc.map(([y, z]) => [x, y, z]), WALL); for (let k = 0; k <= 5; k++) for (let i = 0; i < n; i++) { const x = .14 + k * .53; g.face([[x, arc[i][0], arc[i][1] + .9], [x + .07, arc[i][0], arc[i][1] + .9], [x + .07, arc[i + 1][0], arc[i + 1][1] + .9], [x, arc[i + 1][0], arc[i + 1][1] + .9]], TEAM2, MAT.team); }
      g.box(1.12, 1.55, .76, .2, 3, 18, WALL2, { b: .03 }); g.box(1.22, 1.72, .56, .05, 3, 13, GUN, metal); g.box(1.2, 1.74, .6, .03, 17.4, 1.6, LIGHT, glow); windows(g, .36, 1.645, 2, .34, .22, 9, 5, true, true); windows(g, 2.1, 1.645, 2, .34, .22, 9, 5, true, false);
      g.cyl(2.77, .95, .16, 21, 1, GLASS, { seg: 16 }); g.box(2.79, .8, .03, .3, 3, 12, GUN, metal); bags(g, [[.7, 1.86], [.88, 1.86], [.79, 1.86, 10], [2.12, 1.86], [2.3, 1.86], [2.21, 1.86, 10]]); g.tube([.2, 1.85, 3], [.2, 1.85, 52], .018, STEEL, metal);
    },
    factory(g) {
      pad(g, 4, 3); g.box(.2, .2, 3.6, 2.45, 3, 29, WALL, { cut: .1, b: .04 }); g.box(.14, .14, 3.72, 2.57, 3, 7, WALL2, { cut: .11 });
      for (let i = 0; i < 3; i++) { const x = .32 + i * 1.14, w = 1.08; g.slab([[x, 32], [x + w, 32], [x + w, 36], [x + .22, 50], [x, 50]], .32, 2.5, TEAM, { ...team, b: .04 }); g.at(0, 0, 0, 0, () => { for (let k = 0; k < 4; k++) g.face([[x + .3, .45 + k * .52, 49.2], [x + .92, .45 + k * .52, 38.4], [x + .92, .83 + k * .52, 38.4], [x + .3, .83 + k * .52, 49.2]], GLASS, MAT.glass); }); }
      g.box(.8, 2.6, 1.7, .16, 3, 27, WALL2, { b: .03 }); g.box(.94, 2.73, 1.42, .05, 3, 22, "#1F2022", { b: .01 }); for (let i = 0; i < 6; i++) g.box(.96, 2.77, 1.38, .02, 11 + i * 2.4, 1.6, STEEL, { ...metal, b: 0 }); g.box(.9, 2.77, 1.5, .03, 25.6, 2, LIGHT, glow); hazard(g, .9, 2.86, 1.5);
      windows(g, 2.75, 2.645, 3, .3, .2, 16, 8, true, true); windows(g, 3.79, .5, 6, .34, .22, 16, 8, false, true); g.cyl(3.6, .5, .11, 32, 34, WALL2, { seg: 14 }); g.cyl(3.6, .5, .07, 65.4, 1, DARK, { b: 0 }); g.cyl(3.6, .85, .09, 32, 26, WALL2, { seg: 14 }); g.cyl(3.6, .85, .055, 57.4, 1, DARK, { b: 0 });
    },
    turret(g) {
      const o = []; for (let i = 0; i < 8; i++) { const a = (i + .5) * Math.PI / 4; o.push([.5 + Math.cos(a) * .47, .5 + Math.sin(a) * .47]); } g.prism(o, 0, 11, STONE, { b: .06, in: .05 }); g.cyl(.5, .5, .33, 11, 5, GUN, { ...metal, seg: 24 });
      for (let i = 0; i < 11; i++) { const a = i / 11 * 2 * Math.PI; g.ball(.5 + Math.cos(a) * .47, .5 + Math.sin(a) * .47, 3.4, .105, "#B49E6C", { sz: .6, seg: 9, k: 3 }); }
    },
    lab(g) { // opens the best of everything: a glass dome over a ring of machines
      pad(g, 3, 3); g.box(.25, .25, 2.5, 2.5, 3, 16, WALL, { cut: .5, b: .05 }); g.box(.2, .2, 2.6, 2.6, 3, 5, WALL2, { cut: .52 }); g.cyl(1.5, 1.5, .98, 19, 7, TEAM, { ...team, seg: 32, b: .06 }); g.ball(1.5, 1.5, 26, .8, GLASS, { m: MAT.glass, half: true, seg: 28, k: 8, sz: .82 });
      for (let i = 0; i < 8; i++) { const a = i * Math.PI / 4, p = t => [1.5 + Math.cos(a) * Math.cos(t) * .815, 1.5 + Math.sin(a) * Math.cos(t) * .815, 26 + Math.sin(t) * .815 * 32.4]; for (let k = 0; k < 6; k++) g.tube(p(k * .25), p((k + 1) * .25), .022, "#C9C3B4", { ...metal, seg: 6 }); } g.cyl(1.5, 1.5, .16, 51, 5, WALL2, { seg: 16 }); g.tube([1.5, 1.5, 56], [1.5, 1.5, 76], .03, STEEL, metal); g.ball(1.5, 1.5, 78, .09, "#7CE8FF", { m: MAT.glow });
      for (const [x, y] of [[.55, 2.35], [2.35, .55], [2.4, 2.4]]) { g.cyl(x, y, .2, 19, 13, STEEL, { ...metal, seg: 18, b: .06 }); g.lathe(x, y, [[.208, 23], [.208, 27]], "#7CE8FF", { m: MAT.glow, seg: 18 }); } g.box(1.15, 2.66, .7, .14, 3, 14, WALL2, { b: .03 }); g.box(1.25, 2.78, .5, .03, 3, 10, GUN, metal); g.box(1.2, 2.79, .6, .02, 13.5, 1.6, "#7CE8FF", glow); windows(g, 2.735, .95, 4, .3, .2, 9, 5, false, true); hazard(g, 1.1, 2.86, .8);
    },
    tower(g) { // the heavy defence the Lab opens
      const o = []; for (let i = 0; i < 8; i++) { const a = (i + .5) * Math.PI / 4; o.push([1 + Math.cos(a) * .92, 1 + Math.sin(a) * .92]); } g.prism(o, 0, 9, STONE, { b: .07, in: .05 }); const q = o.map(([x, y]) => [1 + (x - 1) * .72, 1 + (y - 1) * .72]); g.prism(q, 9, 22, WALL, { b: .06, in: .08 }); g.cyl(1, 1, .5, 31, 5, TEAM, { ...team, seg: 28 }); for (let i = 0; i < 8; i++) { const a = i * Math.PI / 4; g.box(1 + Math.cos(a) * .76 - .06, 1 + Math.sin(a) * .76 - .06, .12, .12, 8.6, 8, STEEL, metal); }
    },
  };

  // ---------- vehicles: they face +x and stand on their middle
  const wheels = (g, xs, y, r, w) => { for (const x of xs) { g.tube([x, y - w / 2, r * TALL], [x, y + w / 2, r * TALL], r, "#232423", { seg: 14 }); g.tube([x, y - w / 2 - .012, r * TALL], [x, y + w / 2 + .012, r * TALL], r * .5, STEEL, { ...metal, seg: 10 }); } };
  function tracks(g, l, side, w, h, phase = 0) { // a belt with its links, and the wheels inside
    const r = h / TALL / 2, a = l / 2 - r;
    for (const s of [-side, side]) {
      const ring = []; for (let i = 0; i <= 8; i++) { const t = -Math.PI / 2 + Math.PI * i / 8; ring.push([a + Math.cos(t) * r, h / 2 + Math.sin(t) * h / 2]); } for (let i = 0; i <= 8; i++) { const t = Math.PI / 2 + Math.PI * i / 8; ring.push([-a + Math.cos(t) * r, h / 2 + Math.sin(t) * h / 2]); }
      g.slab(ring, s - w / 2, s + w / 2, "#2B2B29"); const n = Math.round(l / .085); for (let i = 0; i < n; i++) { const x = -a + (i + phase) * 2 * a / n; g.box(x, s - w / 2 - .01, .04, w + .02, h - .6, 1.6, "#474642", { b: 0 }); }
      const k = Math.round(l / .24); for (let i = 0; i < k; i++) { const x = -a + i * 2 * a / (k - 1); g.tube([x, s - w / 2 - .015, h * .46], [x, s + w / 2 + .015, h * .46], r * .68, "#55575A", { ...metal, seg: 12 }); g.tube([x, s - w / 2 - .025, h * .46], [x, s + w / 2 + .025, h * .46], r * .25, "#8A8D90", { ...metal, seg: 8 }); }
    }
  }
  const HULL = {
    light(g, f) {
      tracks(g, 1.02, .31, .2, 9.5, f); g.slab([[-.47, 5], [-.42, 14], [.12, 14.5], [.46, 9.5], [.5, 6], [.42, 4]], -.23, .23, TEAM, { ...team, b: .06 }); for (const s of [-.31, .31]) g.box(-.48, s - .115, .92, .23, 9.8, 1.6, TEAM2, { ...team, b: .02 });
      g.box(-.42, -.18, .22, .36, 14, 1.6, GUN, metal); for (let i = 0; i < 3; i++) g.box(-.4 + i * .065, -.16, .025, .32, 15.4, .8, DARK, { b: 0 }); for (const s of [-.17, .17]) g.ball(.46, s, 9.5, .035, LIGHT, { m: MAT.glow }); g.tube([-.5, .2, 9], [-.4, .2, 9], .04, RUST);
    },
    heavy(g, f) {
      tracks(g, 1.26, .38, .25, 11.5, f); g.slab([[-.6, 6], [-.56, 17], [.18, 17.5], [.56, 12], [.6, 8], [.5, 4.5]], -.29, .29, TEAM, { ...team, b: .05 }); for (const s of [-1, 1]) { g.box(-.6, s * .39 - .15, 1.16, .3, 11.8, 2.4, TEAM2, { ...team, b: .03 }); for (let i = 0; i < 4; i++) g.box(-.56 + i * .28, s * .525 - .015, .25, .03, 5.5, 7.5, TEAM2, { ...team, b: .01 }); }
      g.box(-.55, -.24, .3, .48, 17, 2, GUN, metal); for (let i = 0; i < 4; i++) g.box(-.53 + i * .07, -.21, .028, .42, 18.8, .8, DARK, { b: 0 }); for (const s of [-.2, .2]) { g.ball(.57, s, 11.5, .04, LIGHT, { m: MAT.glow }); g.tube([-.66, s, 13], [-.5, s, 13], .05, RUST); } for (let i = 0; i < 3; i++) g.box(.2 + i * .1, .1, .07, .12, 15.4 - i * 1.8, 2, STEEL, metal);
    },
    artillery(g, f) {
      tracks(g, 1.2, .33, .2, 9.5, f); g.slab([[-.58, 5], [-.58, 11], [.18, 11], [.2, 18], [.42, 18], [.56, 10], [.56, 6]], -.25, .25, TEAM, { ...team, b: .04 }); g.box(.3, -.2, .16, .4, 13.4, 3.4, GLASS, glass); for (const s of [-.33, .33]) g.box(-.56, s - .11, 1.08, .22, 9.8, 1.6, TEAM2, { ...team, b: .02 });
      g.box(-.56, -.22, .5, .44, 11, 1.4, GUN, metal); g.slab([[-.74, 1.5], [-.7, 10], [-.62, 10], [-.62, 1.5]], -.24, .24, STEEL, metal); for (const s of [-.2, .2]) g.ball(.55, s, 9, .035, LIGHT, { m: MAT.glow });
    },
    harvester(g, f) {
      wheels(g, [-.52, -.12, .4], -.4, .2, .17); wheels(g, [-.52, -.12, .4], .4, .2, .17); g.box(-.74, -.33, 1.4, .66, 6, 5, GUN, metal);
      g.loft([[-.7, -.34, 11], [.16, -.34, 11], [.16, .34, 11], [-.7, .34, 11]], [[-.8, -.44, 28], [.2, -.44, 28], [.2, .44, 28], [-.8, .44, 28]], AMBER, MAT.metal); g.loft([[-.8, -.44, 28], [.2, -.44, 28], [.2, .44, 28], [-.8, .44, 28]], [[-.74, -.38, 28.4], [.14, -.38, 28.4], [.14, .38, 28.4], [-.74, .38, 28.4]], "#9C7520"); g.loft([[-.74, -.38, 28.4], [.14, -.38, 28.4], [.14, .38, 28.4], [-.74, .38, 28.4]], [[-.7, -.34, 20], [.1, -.34, 20], [.1, .34, 20], [-.7, .34, 20]], "#6B5320"); g.face([[-.72, -.36, 21], [.12, -.36, 21], [.12, .36, 21], [-.72, .36, 21]], "#4E3E1C");
      for (let i = 0; i < 4; i++) g.box(-.68 + i * .24, -.455, .05, .91, 13, 13, "#B5851F", { b: 0 }); g.box(.24, -.36, .42, .72, 11, 15, TEAM, { ...team, cut: .06, b: .05 }); g.box(.5, -.3, .18, .6, 17, 6, GLASS, glass); g.box(.32, -.374, .2, .748, 17, 6, GLASS, glass); g.box(.3, -.26, .06, .52, 26, 2, LIGHT, glow);
      g.slab([[.64, 9], [.92, 5], [.92, 3], [.64, 6]], -.38, .38, STEEL, metal); g.at(.9, 0, 0, 0, () => { g.tube([0, -.42, 5.5], [0, .42, 5.5], .09, GUN, { ...metal, seg: 12 }); for (let i = 0; i < 7; i++) for (let k = 0; k < 3; k++) { const a = (k / 3 + f / 3 + i * .09) * 2 * Math.PI; g.box(Math.cos(a) * .1 - .02, -.38 + i * .125, .04, .04, 5.5 + Math.sin(a) * 4 - 1, 2.2, "#D9D5CB", { b: 0 }); } });
    },
    scout(g) {
      wheels(g, [-.27, .28], -.23, .125, .11); wheels(g, [-.27, .28], .23, .125, .11); g.slab([[-.44, 5], [-.44, 11], [-.05, 12.5], [.2, 12], [.44, 8.5], [.46, 5]], -.18, .18, TEAM, { ...team, b: .06 }); g.slab([[-.12, 12], [-.08, 17], [.1, 17], [.24, 12]], -.15, .15, GLASS, glass); g.box(-.1, -.155, .2, .31, 16.6, 1.4, TEAM2, { ...team, b: .01 }); for (const s of [-.12, .12]) g.ball(.445, s, 8, .03, LIGHT, { m: MAT.glow }); g.tube([-.5, 0, 9], [-.42, 0, 9], .09, "#232423", { seg: 12 });
    },
    barrage(g) {
      wheels(g, [-.52, -.24, .42], -.3, .15, .14); wheels(g, [-.52, -.24, .42], .3, .15, .14); g.box(-.7, -.25, 1.34, .5, 6, 5, GUN, metal); g.box(.26, -.3, .4, .6, 10, 14, TEAM, { ...team, cut: .05, b: .05 }); g.box(.5, -.25, .17, .5, 16, 6, GLASS, glass); g.box(-.7, -.29, .9, .58, 10, 2.4, TEAM2, { ...team, b: .02 }); for (const s of [-.2, .2]) g.ball(.665, s, 11, .035, LIGHT, { m: MAT.glow });
    },
    bastion(g, f) {
      tracks(g, 1.5, .46, .32, 13, f); g.slab([[-.72, 6], [-.68, 19], [.26, 19.5], [.68, 13], [.72, 8], [.6, 4.5]], -.34, .34, TEAM, { ...team, b: .05 }); for (const s of [-1, 1]) { g.box(-.74, s * .47 - .19, 1.42, .38, 13.4, 3, TEAM2, { ...team, b: .03 }); for (let i = 0; i < 5; i++) g.box(-.7 + i * .275, s * .65 - .02, .25, .04, 5, 9.5, STEEL, { ...metal, b: .01 }); } g.box(-.68, -.28, .34, .56, 19, 2.4, GUN, metal); for (const s of [-.24, .24]) { g.ball(.7, s, 12.5, .045, LIGHT, { m: MAT.glow }); g.tube([-.72, s, 20], [-.72, s, 30], .045, RUST); } g.slab([[.66, 3], [.86, 3], [.8, 12], [.66, 12]], -.46, .46, STEEL, metal);
    },
    raider(g) {
      wheels(g, [-.3, .34], -.3, .15, .15); wheels(g, [-.3, .34], .3, .15, .15); g.slab([[-.46, 7], [-.5, 12], [-.1, 10], [.2, 10], [.5, 8], [.5, 6]], -.17, .17, TEAM, { ...team, b: .05 }); for (const s of [-.17, .17]) { g.tube([-.3, s, 11], [-.16, s, 22], .018, GUN, metal); g.tube([-.16, s, 22], [.1, s, 21], .018, GUN, metal); g.tube([.1, s, 21], [.3, s, 10], .018, GUN, metal); } g.tube([-.16, -.17, 22], [-.16, .17, 22], .018, GUN, metal); g.tube([.1, -.17, 21], [.1, .17, 21], .018, GUN, metal); g.ball(.02, -.06, 15, .055, "#D9AE86"); g.box(-.03, -.12, .1, .12, 9, 5, "#8A6B45", { b: .02 }); g.slab([[-.52, 10], [-.62, 19], [-.56, 19], [-.46, 11]], -.24, .24, TEAM2, { ...team, b: .02 }); for (const s of [-.1, .1]) g.ball(.5, s, 8, .035, LIGHT, { m: MAT.glow });
    },
    hunter(g, f) {
      tracks(g, 1.14, .34, .22, 9, f); g.slab([[-.54, 5], [-.54, 13], [-.2, 17], [.1, 17], [.56, 7], [.5, 4]], -.28, .28, TEAM, { ...team, b: .06 }); for (const s of [-.34, .34]) g.box(-.54, s - .12, 1.04, .24, 9.4, 1.6, TEAM2, { ...team, b: .02 }); g.box(.16, -.1, .16, .2, 9, 5.6, GUN, metal); g.tube([.26, 0, 11.6], [1.16, 0, 12.4], .036, GUN, metal); g.tube([1.1, 0, 12.3], [1.28, 0, 12.5], .056, GUN, metal); g.cyl(-.14, .13, .07, 16.6, 2, TEAM2, { ...team, seg: 12 }); const r = random(4); for (let i = 0; i < 22; i++) { const x = -.5 + r() * .62, y = -.28 + r() * .56; g.at(x, y, 13 + (x > -.25 ? 3 : 0), r() * 6, () => { g.box(-.06, -.02, .13, .05, 0, 2 + r() * 2, ["#4E6B35", "#64813F", "#3E5A2E"][i % 3], { b: .01 }); }); }
    },
    arc(g, f) {
      tracks(g, 1.08, .34, .22, 10, f); g.slab([[-.5, 5], [-.46, 14], [.2, 14], [.5, 9], [.5, 5]], -.26, .26, TEAM, { ...team, b: .06 }); for (const s of [-.34, .34]) { g.box(-.5, s - .12, .98, .24, 10.4, 1.6, TEAM2, { ...team, b: .02 }); g.box(-.36, s - .05, .6, .1, 11.8, 1.6, "#7CE8FF", glow); } for (const s of [-.18, .18]) g.ball(.49, s, 9, .035, "#CFF6FF", { m: MAT.glow });
    },
  };
  /** Ore lying in the harvester, over its hull. */
  const LOADED = g => { const r = random(9); for (let i = 0; i < 26; i++) gem(g, -.62 + r() * .64, -.28 + r() * .56, 20 + r() * 2, .06 + r() * .05, 9 + r() * 5, r() * 6); };
  const TOP = { // what turns on top. Its middle is (0, 0), z from the ground
    light(g) { const o = [[-.24, -.12], [-.12, -.21], [.12, -.19], [.25, -.08], [.25, .08], [.12, .19], [-.12, .21], [-.24, .12]]; g.prism(o, 14, 8, TEAM, { ...team, b: .06, in: .03 }); g.cyl(-.06, .06, .075, 21.6, 2, TEAM2, { ...team, seg: 14 }); g.tube([.2, 0, 18.4], [.78, 0, 18.8], .034, GUN, metal); g.tube([.74, 0, 18.8], [.88, 0, 18.9], .05, GUN, metal); g.box(.2, -.07, .1, .14, 15.6, 5.4, GUN, metal); g.tube([-.2, -.1, 21], [-.28, -.1, 42], .007, "#1D1D1C"); },
    heavy(g) { const o = [[-.38, -.16], [-.24, -.27], [.14, -.27], [.32, -.13], [.32, .13], [.14, .27], [-.24, .27], [-.38, .16]]; g.prism(o, 17, 10.5, TEAM, { ...team, b: .07, in: .03 }); g.cyl(-.1, .1, .09, 27, 2.6, TEAM2, { ...team, seg: 14 }); g.box(-.05, -.2, .13, .1, 27, 3, GUN, metal); for (const s of [-.085, .085]) { g.tube([.26, s, 22.4], [.96, s, 22.8], .04, GUN, metal); g.tube([.9, s, 22.8], [1.08, s, 22.9], .058, GUN, metal); } g.box(.26, -.16, .12, .32, 19, 7, GUN, metal); g.box(-.5, -.18, .14, .36, 19, 6, TEAM2, { ...team, b: .03 }); g.tube([-.32, -.16, 27], [-.42, -.16, 52], .007, "#1D1D1C"); },
    artillery(g) { g.cyl(-.22, 0, .2, 12, 4, TEAM2, { ...team, seg: 20 }); g.slab([[-.42, 14], [-.44, 22], [-.2, 25], [-.02, 20], [0, 14]], -.17, .17, TEAM, { ...team, b: .06 }); g.tube([-.36, 0, 17], [.96, 0, 39], .05, GUN, { ...metal, r2: .038 }); g.tube([.9, 0, 38], [1.06, 0, 40.6], .062, GUN, metal); g.tube([-.12, .1, 19], [.4, .05, 28], .025, STEEL, metal); g.tube([-.12, -.1, 19], [.4, -.05, 28], .025, STEEL, metal); },
    turret(g) { const o = [[-.3, -.2], [-.14, -.29], [.16, -.27], [.29, -.13], [.29, .13], [.16, .27], [-.14, .29], [-.3, .2]]; g.prism(o, 16, 13, TEAM, { ...team, b: .08, in: .05 }); g.cyl(-.08, 0, .09, 28.6, 2.4, TEAM2, { ...team, seg: 14 }); for (const s of [-.1, .1]) { g.tube([.22, s, 22.5], [.92, s, 23.4], .038, GUN, metal); g.tube([.86, s, 23.3], [1, s, 23.5], .055, GUN, metal); } g.box(.2, -.17, .14, .34, 18.4, 8.2, GUN, metal); g.ball(.26, .2, 26, .03, "#FF5A4A", { m: MAT.glow }); },
    scout(g) { g.cyl(0, 0, .06, 17.6, 4, GUN, { ...metal, seg: 12 }); g.tube([-.1, 0, 22], [.36, 0, 22.6], .02, GUN, metal); g.box(-.12, -.04, .16, .08, 20.4, 3.6, GUN, metal); g.box(.05, -.1, .02, .2, 19.6, 6, TEAM2, team); },
    barrage(g) { g.cyl(-.28, 0, .2, 12, 3, GUN, { ...metal, seg: 18 }); const c = (y, z) => { g.tube([-.66, y, z], [.2, y, z + 15], .052, "#5C614F", { ...metal, seg: 10, end: "#1A1B19" }); g.tube([.18, y, z + 14.6], [.26, y, z + 16], .036, "#C0452F", { seg: 9, r2: .01 }); }; for (const z of [17, 22, 27]) for (const y of [-.19, -.065, .065, .19]) c(y, z); for (const s of [-.27, .27]) g.slab([[-.62, 14], [-.6, 29], [-.42, 33], [.02, 38], [.04, 24], [-.2, 14]], s - .02, s + .02, TEAM, { ...team, b: .02 }); },
    bastion(g) { const o = [[-.46, -.2], [-.3, -.34], [.2, -.34], [.4, -.18], [.4, .18], [.2, .34], [-.3, .34], [-.46, .2]]; g.prism(o, 19, 13, TEAM, { ...team, b: .08, in: .04 }); for (const s of [-.12, .12]) { g.tube([.34, s, 25.4], [1.12, s, 26], .052, GUN, metal); g.tube([1.04, s, 26], [1.26, s, 26.2], .075, GUN, metal); } g.box(.32, -.23, .16, .46, 21, 9, GUN, metal); for (const s of [-1, 1]) { g.box(-.3, s * .42 - .09, .4, .18, 23, 9, TEAM2, { ...team, b: .03 }); for (const z of [25.4, 29.4]) g.tube([.1, s * .42, z], [.17, s * .42, z + .4], .036, "#C0452F", { seg: 8, r2: .012 }); } g.cyl(-.14, .1, .1, 31.6, 3, TEAM2, { ...team, seg: 14 }); g.box(-.6, -.2, .16, .4, 21, 7, STEEL, { ...metal, b: .02 }); g.tube([-.4, -.2, 31], [-.5, -.2, 60], .007, "#1D1D1C"); },
    raider(g) { g.cyl(-.3, 0, .06, 19, 4, GUN, { ...metal, seg: 12 }); for (const s of [-.085, .085]) { g.box(-.5, s - .06, .46, .12, 22, 6.6, "#5C614F", { ...metal, b: .02 }); g.tube([-.06, s, 25.3], [.04, s, 25.4], .04, "#C0452F", { seg: 9, r2: .012 }); } },
    arc(g) { g.cyl(0, 0, .24, 14, 5, TEAM, { ...team, seg: 24, b: .06 }); g.lathe(0, 0, [[.1, 19], [.08, 34], [.05, 38]], "#54585C", { ...metal, seg: 14 }); for (let i = 0; i < 4; i++) g.lathe(0, 0, [[.09, 21 + i * 4], [.19 - i * .025, 22 + i * 4], [.09, 23 + i * 4]], i % 2 ? "#C9764A" : "#E08A54", { ...metal, seg: 18 }); g.ball(0, 0, 41, .115, "#9FF0FF", { m: MAT.glow, seg: 16 }); for (const s of [-.14, .14]) g.tube([.12, s, 16], [.44, s * .7, 25], .022, "#C9764A", metal); },
    tower(g) { const o = [[-.44, -.28], [-.24, -.42], [.24, -.4], [.42, -.2], [.42, .2], [.24, .4], [-.24, .42], [-.44, .28]]; g.prism(o, 36, 15, TEAM, { ...team, b: .09, in: .06 }); for (const s of [-.15, .15]) { g.tube([.34, s, 43.4], [1.2, s, 45], .055, GUN, metal); g.tube([1.12, s, 44.8], [1.34, s, 45.3], .078, GUN, metal); } g.box(.32, -.26, .18, .52, 38.6, 9.6, GUN, metal); g.cyl(-.12, 0, .12, 50.6, 3, TEAM2, { ...team, seg: 14 }); g.ball(.36, .3, 48, .035, "#FF5A4A", { m: MAT.glow }); },
    hq(g) { g.cyl(0, 0, .07, 0, 8, STEEL, metal); g.at(0, 0, 12, 0, () => { const n = 9, w = .5; for (let i = 0; i < n; i++) { const a = -1.05 + 2.1 * i / n, b = -1.05 + 2.1 * (i + 1) / n, p = t => [Math.cos(t) * .52 - .42, Math.sin(t) * .52]; const [x, y] = p(a), [X, Y] = p(b); g.prism([[x, y], [X, Y], [X - .05, Y], [x - .05, y]], -4, 17, i % 2 ? "#E8E3D6" : "#D6D0C1", { b: 0 }); } g.tube([.08, 0, 4], [.5, 0, 4], .015, STEEL, metal); g.ball(.5, 0, 4, .04, "#FF5A4A", { m: MAT.glow }); g.box(-.3, -.1, .32, .2, -2, 9, WALL2); }); },
  };
  /** A soldier; step 0 to 3 is the walk, 4 stands. */
  function person(g, k, step) {
    const s = 1.22, sw = step < 4 ? Math.sin((step + .5) / 4 * 2 * Math.PI) * .13 : 0, lift = step < 4 ? Math.abs(Math.cos((step + .5) / 4 * 2 * Math.PI)) : 0, eng = k === "engineer", z = v => v * s;
    for (const [y, d] of [[-.052, sw], [.052, -sw]]) { g.tube([d * .5, y, z(5)], [0, y, z(9)], .044 * s, "#4A4C3E", { seg: 8 }); g.tube([d, y, z(1.2)], [d * .5, y, z(5.4)], .036 * s, "#3E4036", { seg: 8 }); g.box(d - .045, y - .04, .13, .08, 0, z(1.9), "#26251F"); }
    const up = lift * .7; g.at(0, 0, up, 0, () => {
      const body = [[-.075, -.095], [.06, -.095], [.085, -.05], [.085, .05], [.06, .095], [-.075, .095]].map(p => p.map(q => q * s)); g.prism(body, z(8.4), z(7.6), eng ? "#E9B22E" : TEAM, eng ? { b: .03 } : { ...team, b: .03 }); g.box(-.15 * s, -.075 * s, .08 * s, .15 * s, z(9.4), z(5.6), eng ? "#7A5A2E" : "#5B5D49", { b: .02 }); if (eng) g.box(-.08 * s, -.1 * s, .17 * s, .2 * s, z(10.6), z(1.5), TEAM, team);
      g.ball(.012, 0, z(18), .058 * s, "#D9AE86"); g.lathe(0, 0, [[.082 * s, z(18)], [.08 * s, z(19.6)], [.055 * s, z(21.4)], [0, z(22)]], eng ? "#F4C63A" : TEAM2, eng ? { seg: 12 } : { ...team, seg: 12 }); if (eng) g.cyl(.03, 0, .1 * s, z(18), z(.7), "#F4C63A", { b: 0 });
      const arms = (c = TEAM2) => { const t = c === TEAM2 ? team : {}; g.tube([0, .1 * s, z(14)], [.15, .05, z(12.2)], .03 * s, c, { ...t, seg: 7 }); g.tube([0, -.1 * s, z(14)], [.2, .0, z(12.4)], .03 * s, c, { ...t, seg: 7 }); };
      const arm = eng ? "#E9B22E" : TEAM2, am = eng ? {} : team;
      if (k === "rifle") { g.tube([0, .1 * s, z(14)], [.15, .05, z(12.2)], .03 * s, arm, { ...am, seg: 7 }); g.tube([0, -.1 * s, z(14)], [.22, .0, z(12.6)], .03 * s, arm, { ...am, seg: 7 }); g.tube([.02, .035, z(12)], [.42, .035, z(13.4)], .017 * s, "#26282A", { ...metal, seg: 7 }); g.box(.1, .02, .05, .03, z(9.6), z(3), "#26282A"); }
      else if (k === "rocket") { g.tube([0, -.1 * s, z(14)], [.16, -.09, z(15.4)], .03 * s, arm, { ...am, seg: 7 }); g.tube([0, .1 * s, z(14)], [.12, .0, z(14)], .03 * s, arm, { ...am, seg: 7 }); g.tube([-.3, -.1, z(16.4)], [.36, -.1, z(17.4)], .042 * s, "#525844", { seg: 9, end: "#191A18" }); g.tube([.3, -.1, z(17.3)], [.44, -.1, z(17.5)], .055 * s, "#B8432F", { seg: 9, r2: .012 }); }
      else if (k === "grenadier") { arms(); g.tube([.04, .03, z(12)], [.3, .03, z(13.4)], .034 * s, "#3B3F36", { ...metal, seg: 9, end: "#121312" }); g.cyl(.1, .03, .055 * s, z(10.2), z(2.6), "#2A2C28", { seg: 10 }); for (let i = 0; i < 4; i++) g.ball(-.07 + i * .05, -.1 * s, z(10.4), .024 * s, "#7C8A4A", { seg: 7, k: 2 }); }
      else if (k === "medic") { arms("#E6E3DA"); g.box(-.17 * s, -.09 * s, .1 * s, .18 * s, z(9), z(7), "#F1EEE6", { b: .02 }); g.box(-.178 * s, -.02 * s, .012, .04 * s, z(10), z(5), "#2FA35A", { b: 0 }); g.box(-.178 * s, -.055 * s, .012, .11 * s, z(11.7), z(1.6), "#2FA35A", { b: 0 }); g.box(.12, .02, .1, .13, z(7), z(5), "#F1EEE6", { b: .01 }); g.box(.223, .066, .008, .035, z(7.6), z(3.8), "#2FA35A", { b: 0 }); }
      else if (k === "burner") { arms(); for (const y of [-.055, .055]) { g.cyl(-.15 * s, y * s, .05 * s, z(8.4), z(8.4), "#B8432F", { ...metal, seg: 10 }); } g.tube([0, .05, z(11)], [.28, .035, z(11.6)], .02 * s, "#26282A", { ...metal, seg: 7 }); g.tube([.26, .035, z(11.6)], [.35, .035, z(11.7)], .034 * s, "#5A5D60", { ...metal, seg: 8 }); g.ball(.38, .035, z(11.8), .03 * s, "#FFB347", { m: MAT.glow, seg: 8 }); }
      else if (k === "sapper") { arms("#C9A871"); g.box(-.18 * s, -.08 * s, .12 * s, .16 * s, z(8.4), z(7.4), "#6A4A2C", { b: .02 }); for (const y of [-.045, 0, .045]) g.tube([-.12 * s, y * s, z(15.6)], [-.12 * s, y * s, z(19)], .02 * s, "#C0452F", { seg: 7 }); g.lathe(0, 0, [[.088 * s, z(16)], [.086 * s, z(19)], [.05 * s, z(22)], [0, z(22.8)]], "#C9A871", { seg: 12 }); g.box(.12, -.02, .1, .12, z(8), z(4), "#33352F", { b: .01 }); g.ball(.18, .04, z(12.6), .018 * s, "#FF5A4A", { m: MAT.glow, seg: 6, k: 2 }); }
      else if (k === "ranger") { arms("#5C7440"); g.lathe(-.02, 0, [[.13 * s, z(6)], [.11 * s, z(12)], [.07 * s, z(16)]], "#546B3A", { seg: 9 }); g.lathe(0, 0, [[.095 * s, z(16.4)], [.09 * s, z(19)], [.05 * s, z(22.4)], [0, z(23)]], "#5F7A42", { seg: 9 }); g.tube([.02, .035, z(12.4)], [.62, .035, z(14.6)], .013 * s, "#26282A", { ...metal, seg: 7 }); g.tube([.12, .035, z(14.2)], [.26, .035, z(14.7)], .02 * s, "#3A3D40", { ...metal, seg: 7 }); g.box(-.05, .015, .14, .035, z(11.2), z(2.4), "#6B4A2C", { b: 0 }); }
      else if (k === "shock") { arms(); g.box(-.17 * s, -.08 * s, .1 * s, .16 * s, z(8.4), z(9), "#3B4148", { ...metal, b: .02 }); for (const y of [-.045, .045]) g.tube([-.12 * s, y * s, z(17)], [-.12 * s, y * s, z(22)], .013 * s, "#C9764A", { ...metal, seg: 6 }); g.ball(-.12 * s, 0, z(22), .028 * s, "#7CE8FF", { m: MAT.glow, seg: 8, k: 3 }); g.tube([.02, .035, z(12)], [.3, .035, z(12.8)], .03 * s, "#4A5057", { ...metal, seg: 8 }); for (let i = 0; i < 3; i++) g.tube([.12 + i * .07, .035, z(12.3 + i * .2)], [.145 + i * .07, .035, z(12.4 + i * .2)], .046 * s, "#C9764A", { ...metal, seg: 9 }); g.ball(.35, .035, z(13), .038 * s, "#9FF0FF", { m: MAT.glow, seg: 9 }); }
      else { g.tube([0, .1 * s, z(14)], [.08, .13, z(9.6)], .03 * s, arm, { seg: 7 }); g.tube([0, -.1 * s, z(14)], [.08, -.13, z(9.6)], .03 * s, arm, { seg: 7 }); g.box(0, .1, .17, .08, z(5.4), z(4), "#B8432F", { b: .02 }); }
    });
  }

  // ---------- the map's own things
  function random(seed) { let s = seed >>> 0; return () => { s = (s + 0x6D2B79F5) >>> 0; let t = Math.imul(s ^ s >>> 15, s | 1); t ^= t + Math.imul(t ^ t >>> 7, t | 61); return ((t ^ t >>> 14) >>> 0) / 4294967296; }; }
  /** An ore crystal: a leaning six-sided spike. */
  function gem(g, x, y, z, r, h, turn, m = MAT.metal) { const ring = [], lean = .3 * r, X = x + Math.cos(turn) * lean * 2, Y = y + Math.sin(turn) * lean * 2; for (let i = 0; i < 5; i++) { const a = turn + i / 5 * 2 * Math.PI; ring.push([Math.cos(a) * r, Math.sin(a) * r]); } const lo = ring.map(p => [x + p[0] * .8, y + p[1] * .8, z]), mid = ring.map(p => [(x + X) / 2 + p[0], (y + Y) / 2 + p[1], z + h * .55]); ring.forEach((_, i) => { const j = (i + 1) % 5; g.face([lo[i], lo[j], mid[j], mid[i]], i % 2 ? "#E9A81F" : "#F7C63C", m); g.face([mid[i], mid[j], [X, Y, z + h]], i % 2 ? "#FFD968" : "#F5BE35", m); }); }
  function ore(g, n, v) { const r = random(v * 31 + n * 7 + 1); for (let i = 0; i < 3 + n * 3; i++) { const big = i < n ? 1 : .55; gem(g, .14 + r() * .72, .14 + r() * .72, 0, (.07 + r() * .05) * (big + .1), (9 + r() * 9) * big + 2, r() * 6.3); } }
  function rock(g, v, c, c2) {
    const r = random(v * 53 + 11); const lump = (x, y, R, h) => { const n = 8, a = [], b = [], t = [], k = r() * 6; for (let i = 0; i < n; i++) { const q = k + i / n * 2 * Math.PI, w = R * (.82 + r() * .36), u = R * (.62 + r() * .3), s = R * (.25 + r() * .22); a.push([x + Math.cos(q) * w, y + Math.sin(q) * w, 0]); b.push([x + Math.cos(q) * u, y + Math.sin(q) * u, h * (.5 + r() * .25)]); t.push([x + Math.cos(q) * s, y + Math.sin(q) * s, h * (.86 + r() * .18)]); } const tri = (p, q, s) => g.face([p, q, s], r() < .5 ? c : c2); for (let i = 0; i < n; i++) { const j = (i + 1) % n; tri(a[i], a[j], b[j]); tri(a[i], b[j], b[i]); tri(b[i], b[j], t[j]); tri(b[i], t[j], t[i]); tri(t[i], t[j], [x, y, h]); } };
    lump(.5, .5, .6, [16, 34, 24, 44, 20, 29][v % 6] + r() * 6); lump(.18 + r() * .2, .8, .26, 9 + r() * 8); lump(.85, .25 + r() * .3, .24, 8 + r() * 9);
  }
  function tree(g, v, snow) {
    const r = random(v * 17 + 3), h = 44 + r() * 20, w = .36 + r() * .1, n = 5; g.tube([.5, .5, 0], [.5, .5, 14], .05, "#5B4030", { seg: 8 });
    for (let k = 0; k < n; k++) { const t = k / n, z = 8 + t * h * .74, R = w * (1 - t * .78), H = h * .36 * (1 - t * .35), m = 11, a0 = r() * 6, tip = [.5, .5, z + H]; const col = ["#2C5B34", "#33683B", "#3B7442", "#447F49", "#4F8C52"][k]; for (let i = 0; i < m; i++) { const p = q => { const a = a0 + q / m * 2 * Math.PI, u = R * (q % 2 ? .72 : 1.06); return [.5 + Math.cos(a) * u, .5 + Math.sin(a) * u, z + (q % 2 ? 3 : -1)]; }, a = p(i % m), b = p((i + 1) % m); g.face([a, b, tip], col); g.face([a, b, [.5, .5, z + 4]], "#1F4026"); if (snow) { const mix = (q, f) => q.map((e, j) => tip[j] + (e - tip[j]) * f); g.face([mix(a, .74), mix(b, .74), [tip[0], tip[1], tip[2] + 1.4]].map((q, j) => j < 2 ? [q[0], q[1], q[2] + 1.6] : q), "#EEF5F9"); } } }
  }
  function cactus(g, v) { const r = random(v * 29 + 5), c = "#5E8A4A", h = 26 + r() * 16; if (v % 3 === 2) { for (let i = 0; i < 9; i++) { const a = i / 9 * 6.28 + r(); g.tube([.5, .5, 0], [.5 + Math.cos(a) * (.2 + r() * .16), .5 + Math.sin(a) * (.2 + r() * .16), 7 + r() * 12], .022, "#8C7448", { r2: .008, seg: 6 }); } return; } const arm = (x, y, z, l, s, k) => { g.tube([x, y, z], [x + s[0] * .2, y + s[1] * .2, z + 1], .055, c); g.ball(x + s[0] * .2, y + s[1] * .2, z + 1, .057, c); g.tube([x + s[0] * .2, y + s[1] * .2, z + 1], [x + s[0] * .2, y + s[1] * .2, z + l], .055, c); g.ball(x + s[0] * .2, y + s[1] * .2, z + l, .055, k); }; g.tube([.5, .5, 0], [.5, .5, h], .085, c, { seg: 12 }); g.ball(.5, .5, h, .085, c); const q = r() * 1.2; arm(.5, .5, h * .42, 11, [Math.cos(q + 2.2), Math.sin(q + 2.2)], c); if (v % 3) arm(.5, .5, h * .55, 9, [Math.cos(q - .9), Math.sin(q - .9)], c); }
  /** One tile of a bridge; rails on the sides that end. */
  function bridge(g, n, s) { for (let i = 0; i < 5; i++) g.box(i * .2, 0, .19, 1, 3, 3, i % 2 ? "#A08A66" : "#95805D", { b: .012 }); g.box(0, .2, 1, .1, -4, 7, "#5E5344", { b: 0 }); g.box(0, .7, 1, .1, -4, 7, "#5E5344", { b: 0 }); for (const [on, y] of [[n, .02], [s, .9]]) if (on) { g.box(0, y, 1, .08, 6, 2, "#6F6250", { b: 0 }); for (const x of [.06, .56]) g.box(x, y, .09, .08, 6, 9, "#6F6250"); g.box(0, y + .015, 1, .05, 13, 2.4, "#8A7B63", { b: .01 }); } }

  // ---------- each picture: its mesh, and how much room it needs round its origin (left, up, right, down), in pixels
  const made = new Map();
  const ROOM = { hq: [134, 126, 200, 134], power: [70, 74, 142, 86], refinery: [102, 88, 160, 102], barracks: [70, 56, 130, 86], factory: [102, 76, 190, 118], turret: [40, 16, 60, 36], lab: [102, 86, 160, 102], tower: [70, 44, 110, 70], tank: [62, 40, 72, 40], big: [66, 56, 76, 44], gun: [62, 72, 62, 46], high: [66, 92, 66, 46], man: [22, 34, 34, 16], long: [34, 40, 42, 24], tile: [44, 62, 76, 44], dish: [44, 44, 44, 32] };
  /** {v, room, floor}: v the mesh, floor the size of the ground that takes its shadow ([x, y, w, d], or null). */
  function get(k, part = "", n = 0) {
    const key = k + part + n; let o = made.get(key); if (o) return o; const g = mesh(); let room, floor = null;
    if (part === "top") { TOP[k](g); room = k === "hq" ? ROOM.dish : k === "tower" || k === "bastion" ? ROOM.high : ROOM.gun; }
    else if (part === "load") { LOADED(g); room = ROOM.big; }
    else if (BUILD[k]) { BUILD[k](g); room = ROOM[k]; floor = [-.4, -2.4, { hq: 7, power: 5.4, refinery: 6, barracks: 5, factory: 7, turret: 2.6, lab: 6, tower: 4 }[k], { hq: 6.8, power: 4.8, refinery: 5.8, barracks: 4.8, factory: 5.8, turret: 3.8, lab: 5.8, tower: 4.8 }[k]]; }
    else if (HULL[k]) { HULL[k](g, n / 3); room = k === "light" || k === "scout" || k === "raider" ? ROOM.tank : ROOM.big; floor = [-1.6, -1.6, 3.2, 3.2]; }
    else if (k === "ore") { ore(g, +part, n); room = ROOM.tile; floor = [-.2, -.5, 1.8, 1.7]; }
    else if (k === "rock") { rock(g, n, ...part.split(",")); room = ROOM.tile; floor = [-.4, -1, 2.8, 2.4]; }
    else if (k === "tree") { tree(g, n, part === "snow"); room = ROOM.tile; floor = [-.2, -1, 2.6, 2.2]; }
    else if (k === "cactus") { cactus(g, n); room = ROOM.tile; floor = [-.2, -1, 2.6, 2.2]; }
    else if (k === "bridge") { bridge(g, n & 1, n & 2); room = ROOM.tile; }
    else { person(g, k, n); room = k === "ranger" ? ROOM.long : ROOM.man; floor = [-.4, -.7, 1.4, 1.3]; }
    o = { v: new Float32Array(g.v), room, floor }; made.set(key, o); return o;
  }
  return { TALL, MAT, get, random, turns: k => !!HULL[k], tops: k => !!TOP[k] };
});
