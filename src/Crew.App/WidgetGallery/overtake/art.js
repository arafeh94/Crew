// Overtake's drawing: the maps (ground, road, kerbs, what stands beside it) and the cars, on a canvas in the map's
// own units (1280 × 720). The colours are the scenery's, the same in every Crew theme. Loaded by index.html
// (window.OvertakeArt, after tracks.js).
(function (root) {
  const { W, H, HALF, LINE } = root.OvertakeTracks;
  const LOOK = {
    "cedar-loop": { a: "#7CC35B", b: "#73B953" },
    "dune-run": { a: "#E9C98F", b: "#E3C184", road: "#6B655F", kerb: ["#D9772B", "#FFF6E3"], dash: "#C4B8A6", edge: "#FFF6E3" },
    "snow-pass": { a: "#E9F1F7", b: "#E0EAF2", road: "#66717F", kerb: ["#3B82F6", "#FFFFFF"], dash: "#C3CDD8", edge: "#B9C9D8" },
    "harbour": { a: "#7CC35B", b: "#73B953" },
    "autumn-park": { a: "#B9B45C", b: "#B1AB54" },
    "downtown": { a: "#C9CED6", b: "#C9CED6" },
  };
  const BASE = { road: "#5A616B", kerb: ["#E5484D", "#FFFFFF"], dash: "#A9AFB8", edge: "#FFFFFF" };
  const lookOf = map => ({ ...BASE, ...LOOK[map.id] });

  const disc = (c, x, y, r, f) => { c.fillStyle = f; c.beginPath(); c.arc(x, y, r, 0, 7); c.fill(); };
  const oval = (c, x, y, rx, ry, f, a) => { c.fillStyle = f; c.beginPath(); c.ellipse(x, y, rx, ry, a || 0, 0, 7); c.fill(); };
  const box = (c, x, y, w, h, f, r) => { c.fillStyle = f; if (!r) return c.fillRect(x, y, w, h); c.beginPath(); c.roundRect(x, y, w, h, r); c.fill(); };
  const poly = (c, pts, f) => { c.fillStyle = f; c.beginPath(); pts.forEach((p, i) => i ? c.lineTo(p[0], p[1]) : c.moveTo(p[0], p[1])); c.closePath(); c.fill(); };
  const soft = (c, a, fn) => { c.save(); c.globalAlpha *= a; fn(); c.restore(); };
  const ring = (x, y, n, rx, ry, turn) => Array.from({ length: n }, (_, i) => { const a = i * 2 * Math.PI / n + (turn || 0); return [x + Math.cos(a) * rx, y + Math.sin(a) * ry]; });

  function leafy(c, x, y, r, dark, light, shade) {
    soft(c, 0.5, () => disc(c, x + 3, y + 4, r, shade));
    disc(c, x, y, r, dark); disc(c, x - r * 0.25, y - r * 0.25, r * 0.6, light);
  }
  const THINGS = {
    tree: (c, t) => leafy(c, t.x, t.y, t.r, "#3C8F3F", "#57AA50", "#3F7F33"),
    autumn: (c, t) => { const [d, l] = [["#D9772B", "#F09A4A"], ["#C4482F", "#DE6B4C"], ["#D9A322", "#F0C34C"]][Math.floor(t.v * 3)]; leafy(c, t.x, t.y, t.r, d, l, "#8A7A35"); },
    pine(c, { x, y, r }) {
      const star = (k, f, dx) => poly(c, Array.from({ length: 16 }, (_, i) => { const a = i * Math.PI / 8, q = r * k * (i % 2 ? 0.68 : 1); return [x + dx + Math.cos(a) * q, y + dx * 1.3 + Math.sin(a) * q]; }), f);
      soft(c, 0.6, () => star(1.1, "#9DB4C6", 3)); star(1.1, "#2F6B55", 0); star(0.75, "#4D8A72", 0); star(0.4, "#FFFFFF", 0);
    },
    desert(c, { x, y, r, v }) {
      if (v < 0.45) {
        soft(c, 0.5, () => poly(c, ring(x + 3, y + 4, 6, r * 0.8, r * 0.65), "#A97F45"));
        poly(c, ring(x, y, 6, r * 0.8, r * 0.65), "#B98B5A"); poly(c, ring(x - 2, y - 3, 6, r * 0.45, r * 0.35), "#D0A878");
        return;
      }
      const cactus = (dx, dy, f) => {
        box(c, x - 4 + dx, y - r + dy, 8, 2 * r, f, 4); box(c, x - r * 0.75 + dx, y - 3 + dy, r * 1.5, 6, f, 3);
        box(c, x - r * 0.75 + dx, y - r * 0.5 + dy, 6, r * 0.5 + 3, f, 3); box(c, x + r * 0.75 - 6 + dx, y - r * 0.65 + dy, 6, r * 0.65 + 3, f, 3);
      };
      soft(c, 0.5, () => cactus(3, 4, "#A97F45")); cactus(0, 0, "#3E8E5A");
    },
    palm(c, { x, y, r }) {
      const leaves = (dx, dy, f) => { for (let i = 0; i < 7; i++) { const a = i * 2 * Math.PI / 7 + 0.3, u = Math.cos(a), w = Math.sin(a), l = r * 1.25; poly(c, [[x + dx, y + dy], [x + dx + u * l / 2 - w * 5, y + dy + w * l / 2 + u * 5], [x + dx + u * l, y + dy + w * l], [x + dx + u * l / 2 + w * 5, y + dy + w * l / 2 - u * 5]], f); } };
      soft(c, 0.5, () => leaves(3, 4, "#3F7F33")); leaves(0, 0, "#2F9160"); disc(c, x, y, 3.5, "#8A5A2B");
    },
    block(c, { x, y, w, h, v }) {
      const [f, g] = [["#B5654A", "#C97B5F"], ["#7F8C9D", "#97A3B3"], ["#D9B382", "#E6C79D"], ["#5E7F8C", "#7597A4"], ["#69A85C", "#80BC72"]][Math.floor(v * 5)];
      soft(c, 0.55, () => box(c, x + 4, y + 5, w, h, "#8D949E", 3));
      box(c, x, y, w, h, f, 3); box(c, x + 5, y + 5, w - 10, h - 10, g, 2);
      if (v >= 0.8) for (let i = 0; i < Math.floor(w / 24); i++) leafy(c, x + 14 + i * 24, y + h / 2, 9, "#3C8F3F", "#57AA50", "#3F7F33");
      else soft(c, 0.55, () => box(c, x + 12, y + 12, 12, 9, "#FFFFFF", 1));
    },
  };

  function boat(c, x, y, f, s) {
    const hull = k => [[-34 * k, -11 * k], [14 * k, -11 * k], [38 * k, 0], [14 * k, 11 * k], [-34 * k, 11 * k]].map(p => [x + p[0], y + p[1]]);
    poly(c, hull(s), "#FFFFFF"); poly(c, hull(s * 0.72), f); box(c, x - 14 * s, y - 5 * s, 18 * s, 10 * s, "#FFFFFF", 2);
  }

  /** What lies on the ground of one map: water, sand ripples, a pond. The water runs on past the map's edge. */
  function ground(c, T) {
    const m = T.map, far = 3000;
    if (m.id === "harbour") {
      box(c, 816, -far, far, far + 244, "#F0DCA8", 40); box(c, 832, -far, far, far + 228, "#4BA9DB", 32);
      box(c, -far, 496, far + 364, far, "#F0DCA8", 40); box(c, -far, 512, far + 348, far, "#4BA9DB", 32);
      for (const [x, y] of [[900, 50], [1050, 190], [1200, 60], [60, 560], [250, 690], [90, 690], [980, 110]]) { box(c, x, y, 34, 3, "#9AD2EE", 1.5); box(c, x + 14, y + 8, 34, 3, "#9AD2EE", 1.5); }
      box(c, 1180, 150, far, 12, "#A9783F"); box(c, 1180, 162, 8, 66, "#A9783F");
      boat(c, 1130, 100, "#E5484D", 1.2); boat(c, 930, 165, "#F2C94C", 1); boat(c, 170, 610, "#8B5CF6", 1.2);
    }
    if (m.id === "dune-run") for (const [x, y] of [[600, 200], [250, 365], [870, 480], [1100, 230], [560, 560]]) for (let i = 0; i < 3; i++) box(c, x - 50 + i * 12, y + i * 11, 90, 3, "#D3AC6B", 1.5);
    if (m.pond) { const [x, y, rx, ry] = m.pond; oval(c, x, y, rx + 8, ry + 7, "#E4D7A0"); oval(c, x, y, rx, ry, "#5FB0D6"); oval(c, x - 18, y - 12, 20, 5, "#A8DAEF"); }
  }

  /** A strip of the road from s0 to s1 along the lap, between two distances from its middle. */
  function strip(c, T, s0, s1, o0, o1, f) {
    const n = 4, at = (i, o) => { const p = T.at(s0 + (s1 - s0) * i / n, o); return [p.x, p.y]; }, pts = [];
    for (let i = 0; i <= n; i++) pts.push(at(i, o0));
    for (let i = n; i >= 0; i--) pts.push(at(i, o1));
    poly(c, pts, f);
  }

  /** The whole map. The ground also fills (x0, y0)-(x1, y1), so a window of another shape has no bars. */
  function map(c, T, x0, y0, x1, y1) {
    const l = lookOf(T.map);
    box(c, x0, y0, x1 - x0, y1 - y0, l.a);
    if (l.a !== l.b) for (let x = Math.floor(x0 / 160) * 160; x < x1; x += 160) box(c, x, y0, 80, y1 - y0, l.b);
    ground(c, T);
    c.lineJoin = "round";
    c.beginPath(); T.P.forEach((p, i) => i ? c.lineTo(p.x, p.y) : c.moveTo(p.x, p.y)); c.closePath();
    c.strokeStyle = l.edge; c.lineWidth = 2 * HALF + 8; c.stroke();
    c.strokeStyle = l.road; c.lineWidth = 2 * HALF; c.stroke();
    const kerbs = Math.round(T.len / 26) * 2, k = T.len / kerbs;
    for (let i = 0; i < kerbs; i++) if (T.at((i + 0.5) * k).bend) for (const e of [-HALF - 6, HALF - 1]) strip(c, T, i * k, (i + 1) * k, e, e + 7, l.kerb[i % 2]);
    const dashes = Math.round(T.len / 36), d = T.len / dashes;
    for (let i = 0; i < dashes; i++) strip(c, T, i * d, i * d + 18, -1.25, 1.25, l.dash);
    for (let i = 0; i < 3; i++) for (let j = 0; j < 12; j++) strip(c, T, LINE + i * 7, LINE + (i + 1) * 7, -HALF + j * 2 * HALF / 12, -HALF + (j + 1) * 2 * HALF / 12, (i + j) % 2 ? "#FFFFFF" : "#15181C");
    for (let i = 0; i < 3; i++) { // which way to go
      const p = T.at(LINE + 48 + i * 16, 0);
      c.save(); c.translate(p.x, p.y); c.rotate(p.a); soft(c, 0.75, () => poly(c, [[-5, -9], [1, -9], [8, 0], [1, 9], [-5, 9], [2, 0]], "#FFFFFF")); c.restore();
    }
    for (const s of T.slicks) {
      if (s.kind === "ice") { oval(c, s.x, s.y, s.rx, s.ry, "#BFE3F5"); oval(c, s.x - 10, s.y - 6, 14, 4, "#FFFFFF"); }
      else { oval(c, s.x, s.y, s.rx, s.ry, "#23272D"); oval(c, s.x - 8, s.y - 4, 8, 2.5, "#7B86A8"); }
    }
    for (const t of T.things) THINGS[T.map.item](c, t);
  }

  /** A car from above, facing `a`. */
  function car(c, x, y, a, color, scale) {
    const k = scale || 0.44, trim = "#FFFFFF", dark = "#15181C";
    c.save();
    c.translate(x + 2, y + 4); c.rotate(a); c.scale(k, k); soft(c, 0.22, () => box(c, -54, -26, 110, 52, "#000000", 8)); c.restore();
    c.save();
    c.translate(x, y); c.rotate(a); c.scale(k, k);
    for (const [u, v, w, h] of [[-39, -29, 24, 12], [-39, 17, 24, 12], [18, -26, 19, 10], [18, 16, 19, 10]]) box(c, u, v, w, h, dark, 3);
    box(c, -30, -20, 5, 40, "#3A3F47"); box(c, 25, -18, 4, 36, "#3A3F47");
    box(c, -56, -21, 12, 42, color, 2); box(c, 48, -22, 10, 44, color, 2);
    poly(c, [[-47, -9], [-32, -16], [6, -16], [20, -8], [54, -5], [54, 5], [20, 8], [6, 16], [-32, 16], [-47, 9]], color);
    box(c, -45, -3, 26, 6, trim); box(c, 16, -2, 34, 4, trim);
    disc(c, -2, 0, 9, dark); disc(c, -4, 0, 5, trim);
    c.restore();
  }

  root.OvertakeArt = { map, car, box, disc };
})(window);
