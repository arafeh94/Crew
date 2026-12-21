// The design viewer's model and maths, shared by the FigCraft and Figma viewers: each format's loader turns its file
// into one model (pages → nodes with geometry, paints, effects, text, components, styles, variables, comments) and the
// viewer, renderer and Inspect read only that. Pure: no page, so the node tests load it too (module.exports).
//
// The model (what a loader returns):
//   { format, name, pages: [{ id, name, background, children }], nodes: Map(id → node), styles: [style],
//     variables: { collections: [{ id, name, modes: [{ id, name }] }], variables: [{ id, name, collection, type, values }] },
//     images: Map(key → { bytes, mime }), comments: [thread], currentPage, warnings: [] }
//   node: { id, type, name, parent, page, children, visible, locked, opacity, blend, transform: [a, b, c, d, e, f],
//     width, height, fills, strokes, stroke, radii, effects, clip, mask, maskType, shape, geometry, text, layout, child,
//     constraints, component, instance, bound, styleRefs, overrides }
//   transform is SVG's matrix(a, b, c, d, e, f) from the node's space to its parent's: x' = a x + c y + e.
//   paint: { type: solid | linear | radial | angular | diamond | image, visible, opacity, blend, color, stops,
//     handles: { from, to, width } (points in the node's 0–1 box), image: { key, mode, scale, rotation } }
//   effect: { type: dropShadow | innerShadow | layerBlur | backgroundBlur, visible, color, offset, radius, spread, showBehind }
//   thread: { id, page, x, y, anchor, area, author, text, created (seconds), edited, resolved, replies: [{ author, text, created }] }
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.CrewDesign = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  // ---------------------------------------------------------------- matrices

  const IDENTITY = Object.freeze([1, 0, 0, 1, 0, 0]);

  /** m · n: n applied first, then m (a parent's absolute matrix times a child's own gives the child's absolute one). */
  function multiply(m, n) {
    return [
      m[0] * n[0] + m[2] * n[1],
      m[1] * n[0] + m[3] * n[1],
      m[0] * n[2] + m[2] * n[3],
      m[1] * n[2] + m[3] * n[3],
      m[0] * n[4] + m[2] * n[5] + m[4],
      m[1] * n[4] + m[3] * n[5] + m[5],
    ];
  }

  function apply(m, x, y) {
    return [m[0] * x + m[2] * y + m[4], m[1] * x + m[3] * y + m[5]];
  }

  function invert(m) {
    const det = m[0] * m[3] - m[1] * m[2];
    if (!det || !Number.isFinite(det)) return null;
    return [m[3] / det, -m[1] / det, -m[2] / det, m[0] / det, (m[2] * m[5] - m[3] * m[4]) / det, (m[1] * m[4] - m[0] * m[5]) / det];
  }

  const translate = (x, y) => [1, 0, 0, 1, x, y];
  const scale = (sx, sy) => [sx, 0, 0, sy == null ? sx : sy, 0, 0];

  /** The rotation a design tool shows for a matrix, in degrees: counter-clockwise on screen is positive, as Figma's. */
  function rotationOf(m) {
    const deg = (Math.atan2(-m[1], m[0]) * 180) / Math.PI;
    const r = Math.round(deg * 100) / 100;
    return Object.is(r, -0) || Math.abs(r) < 1e-9 ? 0 : r;
  }

  /** The box [x, y, w, h] that holds a w×h box drawn through matrix m. */
  function boxBounds(m, w, h) {
    const pts = [apply(m, 0, 0), apply(m, w, 0), apply(m, w, h), apply(m, 0, h)];
    let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
    for (const [x, y] of pts) {
      if (x < x0) x0 = x;
      if (y < y0) y0 = y;
      if (x > x1) x1 = x;
      if (y > y1) y1 = y;
    }
    return [x0, y0, x1 - x0, y1 - y0];
  }

  /** The smallest box holding all the boxes [x, y, w, h] (null for none). */
  function unionBounds(boxes) {
    let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
    for (const b of boxes) {
      if (!b) continue;
      x0 = Math.min(x0, b[0]);
      y0 = Math.min(y0, b[1]);
      x1 = Math.max(x1, b[0] + b[2]);
      y1 = Math.max(y1, b[1] + b[3]);
    }
    return x0 === Infinity ? null : [x0, y0, x1 - x0, y1 - y0];
  }

  const intersects = (a, b) => !!a && !!b && a[0] < b[0] + b[2] && b[0] < a[0] + a[2] && a[1] < b[1] + b[3] && b[1] < a[1] + a[3];
  const contains = (b, x, y) => !!b && x >= b[0] && y >= b[1] && x <= b[0] + b[2] && y <= b[1] + b[3];
  const grow = (b, d) => (b ? [b[0] - d, b[1] - d, b[2] + 2 * d, b[3] + 2 * d] : b);

  // ---------------------------------------------------------------- colours

  const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
  const byte = (v) => Math.round(clamp01(Number(v) || 0) * 255);
  const hex2 = (n) => n.toString(16).padStart(2, "0").toUpperCase();

  /** "#RRGGBB" of a colour {r, g, b} (0–1 channels). */
  function hex(c) {
    if (!c) return "";
    return `#${hex2(byte(c.r))}${hex2(byte(c.g))}${hex2(byte(c.b))}`;
  }

  /** A colour's alpha (times a paint's opacity) as people read it: "100%", "40%", "12.5%". */
  function percent(a) {
    const v = Math.round(clamp01(a) * 1000) / 10;
    return `${v}%`;
  }

  /** CSS rgba() of a colour, its alpha times `alpha` (a paint's or a layer's opacity). */
  function rgba(c, alpha) {
    if (!c) return "transparent";
    const a = clamp01((c.a == null ? 1 : c.a) * (alpha == null ? 1 : alpha));
    return `rgba(${byte(c.r)}, ${byte(c.g)}, ${byte(c.b)}, ${Math.round(a * 1000) / 1000})`;
  }

  /** CSS for a colour as Figma's Copy CSS writes it: #RRGGBB when opaque, else rgba(). */
  function cssColor(c, alpha) {
    const a = clamp01((c && c.a != null ? c.a : 1) * (alpha == null ? 1 : alpha));
    return a >= 0.9995 ? hex(c) : rgba(c, alpha);
  }

  /** A colour from "#RGB", "#RRGGBB" or "#RRGGBBAA" (null when it isn't one). */
  function parseHex(s) {
    const m = /^#?([0-9a-f]{3}|[0-9a-f]{6}|[0-9a-f]{8})$/i.exec(String(s || "").trim());
    if (!m) return null;
    let h = m[1];
    if (h.length === 3) h = h.split("").map((x) => x + x).join("");
    const n = (i) => parseInt(h.slice(i, i + 2), 16) / 255;
    return { r: n(0), g: n(2), b: n(4), a: h.length === 8 ? n(6) : 1 };
  }

  /** Relative luminance (WCAG) of a colour, for picking a readable label colour over it. */
  function luminance(c) {
    const lin = (v) => (v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4));
    return 0.2126 * lin(clamp01(c.r)) + 0.7152 * lin(clamp01(c.g)) + 0.0722 * lin(clamp01(c.b));
  }

  /** Mixes two colours (t = 0 gives a). */
  function mix(a, b, t) {
    const k = clamp01(t);
    return { r: a.r + (b.r - a.r) * k, g: a.g + (b.g - a.g) * k, b: a.b + (b.b - a.b) * k, a: (a.a ?? 1) + ((b.a ?? 1) - (a.a ?? 1)) * k };
  }

  /** The colour a gradient's stops give at t (0–1). */
  function stopColorAt(stops, t) {
    if (!stops || !stops.length) return { r: 0, g: 0, b: 0, a: 0 };
    if (t <= stops[0].position) return stops[0].color;
    for (let i = 1; i < stops.length; i++) {
      const a = stops[i - 1], b = stops[i];
      if (t <= b.position) return mix(a.color, b.color, b.position > a.position ? (t - a.position) / (b.position - a.position) : 1);
    }
    return stops[stops.length - 1].color;
  }

  // ---------------------------------------------------------------- paths
  // A path is a list of commands: ["M", x, y], ["L", x, y], ["C", x1, y1, x2, y2, x, y], ["Q", x1, y1, x, y], ["Z"].

  const KAPPA = 0.5522847498307936;

  /** Corner radii [tl, tr, br, bl] scaled down where two of them don't fit one side together (as CSS and Figma do). */
  function fitRadii(w, h, radii) {
    if (!radii) return [0, 0, 0, 0];
    let [tl, tr, br, bl] = radii.map((r) => Math.max(0, Number(r) || 0));
    const f = Math.min(1, w / (tl + tr || 1), w / (bl + br || 1), h / (tl + bl || 1), h / (tr + br || 1));
    if (f < 1) { tl *= f; tr *= f; br *= f; bl *= f; }
    return [tl, tr, br, bl];
  }

  function rectPath(w, h, radii) {
    const [tl, tr, br, bl] = fitRadii(w, h, radii);
    if (!tl && !tr && !br && !bl) return [["M", 0, 0], ["L", w, 0], ["L", w, h], ["L", 0, h], ["Z"]];
    const k = 1 - KAPPA;
    const p = [["M", tl, 0], ["L", w - tr, 0]];
    if (tr) p.push(["C", w - tr * k, 0, w, tr * k, w, tr]);
    p.push(["L", w, h - br]);
    if (br) p.push(["C", w, h - br * k, w - br * k, h, w - br, h]);
    p.push(["L", bl, h]);
    if (bl) p.push(["C", bl * k, h, 0, h - bl * k, 0, h - bl]);
    p.push(["L", 0, tl]);
    if (tl) p.push(["C", 0, tl * k, tl * k, 0, tl, 0]);
    p.push(["Z"]);
    return p;
  }

  /** An elliptical arc as cubic segments (angles in radians, clockwise on screen from +x), from the current point. */
  function arcCurves(cx, cy, rx, ry, a0, a1) {
    const out = [];
    const sweep = a1 - a0;
    const n = Math.max(1, Math.ceil(Math.abs(sweep) / (Math.PI / 2) - 1e-9));
    const step = sweep / n;
    const k = (4 / 3) * Math.tan(step / 4);
    for (let i = 0; i < n; i++) {
      const s = a0 + i * step, e = s + step;
      const [cs, ss, ce, se] = [Math.cos(s), Math.sin(s), Math.cos(e), Math.sin(e)];
      out.push(["C", cx + rx * (cs - k * ss), cy + ry * (ss + k * cs), cx + rx * (ce + k * se), cy + ry * (se - k * ce), cx + rx * ce, cy + ry * se]);
    }
    return out;
  }

  /** An ellipse filling w×h; with an arc (start and sweep in radians, clockwise from +x) and a hole (inner: 0–1). */
  function ellipsePath(w, h, arc) {
    const cx = w / 2, cy = h / 2, rx = w / 2, ry = h / 2;
    const start = arc && Number.isFinite(arc.start) ? arc.start : 0;
    let sweep = arc && Number.isFinite(arc.sweep) ? arc.sweep : Math.PI * 2;
    const inner = arc && Number.isFinite(arc.inner) ? Math.max(0, Math.min(0.9999, arc.inner)) : 0;
    const full = Math.abs(sweep) >= Math.PI * 2 - 1e-6;
    if (full) sweep = Math.PI * 2;
    const p = [];
    const at = (r, a) => [cx + rx * r * Math.cos(a), cy + ry * r * Math.sin(a)];
    if (full) {
      p.push(["M", ...at(1, start)], ...arcCurves(cx, cy, rx, ry, start, start + sweep), ["Z"]);
      if (inner > 0) p.push(["M", ...at(inner, start)], ...arcCurves(cx, cy, rx * inner, ry * inner, start, start - sweep), ["Z"]);
      return p;
    }
    p.push(["M", ...at(1, start)], ...arcCurves(cx, cy, rx, ry, start, start + sweep));
    if (inner > 0) p.push(["L", ...at(inner, start + sweep)], ...arcCurves(cx, cy, rx * inner, ry * inner, start + sweep, start));
    else p.push(["L", cx, cy]);
    p.push(["Z"]);
    return p;
  }

  /** A regular polygon's corners on the ellipse filling w×h, the first at the top. */
  function polygonPath(w, h, count) {
    const n = Math.max(3, Math.round(count) || 3);
    const p = [];
    for (let i = 0; i < n; i++) {
      const a = -Math.PI / 2 + (i * 2 * Math.PI) / n;
      p.push([i ? "L" : "M", w / 2 + (w / 2) * Math.cos(a), h / 2 + (h / 2) * Math.sin(a)]);
    }
    p.push(["Z"]);
    return p;
  }

  /** A star: count points on the ellipse filling w×h, the first at the top, the dents at inner (0–1) of the radius. */
  function starPath(w, h, count, inner) {
    const n = Math.max(3, Math.round(count) || 5);
    const r = Number.isFinite(inner) ? inner : 0.382;
    const p = [];
    for (let i = 0; i < n * 2; i++) {
      const a = -Math.PI / 2 + (i * Math.PI) / n;
      const k = i % 2 ? r : 1;
      p.push([i ? "L" : "M", w / 2 + (w / 2) * k * Math.cos(a), h / 2 + (h / 2) * k * Math.sin(a)]);
    }
    p.push(["Z"]);
    return p;
  }

  /**
   * A vector network ({ vertices: [{x, y}], segments: [{a, b, ta, tb}], regions: [{loops: [[segment…]], winding}] },
   * ta/tb the tangents from a and b) → { fills: [{ path, winding }], stroke: path }. The fills are its regions' loops;
   * the stroke every segment, joined into runs where one ends where the next starts. sx, sy scale it (a resized copy).
   */
  function networkPaths(net, sx, sy) {
    const fx = sx == null ? 1 : sx, fy = sy == null ? 1 : sy;
    const vs = (net && net.vertices) || [];
    const segs = (net && net.segments) || [];
    const V = (i) => {
      const v = vs[i] || { x: 0, y: 0 };
      return [(Number(v.x) || 0) * fx, (Number(v.y) || 0) * fy];
    };
    const T = (t) => [((t && Number(t[0])) || 0) * fx, ((t && Number(t[1])) || 0) * fy];
    // A segment walked from a to b (forward) or b to a.
    const curve = (s, forward) => {
      const [ax, ay] = V(s.a), [bx, by] = V(s.b);
      const [tax, tay] = T(s.ta), [tbx, tby] = T(s.tb);
      const straight = !tax && !tay && !tbx && !tby;
      if (forward) return straight ? ["L", bx, by] : ["C", ax + tax, ay + tay, bx + tbx, by + tby, bx, by];
      return straight ? ["L", ax, ay] : ["C", bx + tbx, by + tby, ax + tax, ay + tay, ax, ay];
    };
    const fills = [];
    for (const region of (net && net.regions) || []) {
      const path = [];
      for (const loop of region.loops || []) {
        if (!loop.length) continue;
        // Walk the loop, each segment in the direction that continues from the one before.
        const first = segs[loop[0]];
        if (!first) continue;
        let at;
        const second = segs[loop[1]];
        if (second && (first.a === second.a || first.a === second.b) && first.b !== second.a && first.b !== second.b) at = first.b;
        else at = first.a;
        path.push(["M", ...V(at)]);
        for (const i of loop) {
          const s = segs[i];
          if (!s) continue;
          const forward = s.a === at || s.b !== at;
          path.push(curve(s, forward));
          at = forward ? s.b : s.a;
        }
        path.push(["Z"]);
      }
      if (path.length) fills.push({ path, winding: /odd/i.test(region.winding || "") ? "evenodd" : "nonzero" });
    }
    // The stroke: segments chained in order while each starts where the last ended.
    const stroke = [];
    let end = -1, start = -1;
    for (const s of segs) {
      if (s.a !== end) {
        if (end >= 0 && end === start) stroke.push(["Z"]);
        stroke.push(["M", ...V(s.a)]);
        start = s.a;
      }
      stroke.push(curve(s, true));
      end = s.b;
    }
    if (end >= 0 && end === start && segs.length > 1) stroke.push(["Z"]);
    return { fills, stroke };
  }

  /** SVG path data of a path ("M0 0L10 0Z"). */
  function svgPath(path) {
    const n = (v) => {
      const r = Math.round(v * 1000) / 1000;
      return Object.is(r, -0) ? "0" : String(r);
    };
    let out = "";
    // Only path commands and numbers: whatever else a file put in a path is left out.
    for (const c of path || []) if (Array.isArray(c) && /^[MLHVCSQTAZ]$/i.test(c[0])) out += c[0] + c.slice(1).map((v) => n(Number(v) || 0)).join(" ");
    return out;
  }

  /** Commands from SVG path data (M L H V C S Q T Z, absolute and relative; A is approximated by a line). */
  function parseSvgPath(d) {
    const tokens = String(d || "").match(/[a-zA-Z]|[-+]?(?:\d*\.\d+|\d+\.?)(?:e[-+]?\d+)?/g) || [];
    const out = [];
    let i = 0, cmd = "", x = 0, y = 0, sx = 0, sy = 0, lc = null, lq = null;
    const num = () => Number(tokens[i++]);
    while (i < tokens.length) {
      if (/[a-zA-Z]/.test(tokens[i])) cmd = tokens[i++];
      const rel = cmd === cmd.toLowerCase();
      const C = cmd.toUpperCase();
      const ox = rel ? x : 0, oy = rel ? y : 0;
      if (C === "Z") { out.push(["Z"]); x = sx; y = sy; lc = lq = null; continue; }
      if (i >= tokens.length || /[a-zA-Z]/.test(tokens[i])) { if (C !== "Z") i++; continue; }
      if (C === "M") { x = ox + num(); y = oy + num(); sx = x; sy = y; out.push(["M", x, y]); cmd = rel ? "l" : "L"; lc = lq = null; }
      else if (C === "L") { x = ox + num(); y = oy + num(); out.push(["L", x, y]); lc = lq = null; }
      else if (C === "H") { x = ox + num(); out.push(["L", x, y]); lc = lq = null; }
      else if (C === "V") { y = oy + num(); out.push(["L", x, y]); lc = lq = null; }
      else if (C === "C") {
        const a = [ox + num(), oy + num(), ox + num(), oy + num(), ox + num(), oy + num()];
        out.push(["C", ...a]); lc = [a[2], a[3]]; lq = null; x = a[4]; y = a[5];
      } else if (C === "S") {
        const c1 = lc ? [2 * x - lc[0], 2 * y - lc[1]] : [x, y];
        const a = [ox + num(), oy + num(), ox + num(), oy + num()];
        out.push(["C", c1[0], c1[1], ...a]); lc = [a[0], a[1]]; lq = null; x = a[2]; y = a[3];
      } else if (C === "Q") {
        const a = [ox + num(), oy + num(), ox + num(), oy + num()];
        out.push(["Q", ...a]); lq = [a[0], a[1]]; lc = null; x = a[2]; y = a[3];
      } else if (C === "T") {
        const c1 = lq ? [2 * x - lq[0], 2 * y - lq[1]] : [x, y];
        const a = [ox + num(), oy + num()];
        out.push(["Q", c1[0], c1[1], ...a]); lq = c1; lc = null; x = a[0]; y = a[1];
      } else if (C === "A") {
        num(); num(); num(); num(); num();
        x = ox + num(); y = oy + num(); out.push(["L", x, y]); lc = lq = null;
      } else i++;
    }
    return out;
  }

  function transformPath(path, m) {
    return path.map((c) => {
      if (c[0] === "Z") return c;
      const out = [c[0]];
      for (let k = 1; k < c.length; k += 2) out.push(...apply(m, c[k], c[k + 1]));
      return out;
    });
  }

  /** The box [x, y, w, h] a path's points span (control points included: a little large on curves, never small). */
  function pathBounds(path) {
    let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
    for (const c of path || []) for (let k = 1; k < c.length; k += 2) {
      x0 = Math.min(x0, c[k]); x1 = Math.max(x1, c[k]);
      y0 = Math.min(y0, c[k + 1]); y1 = Math.max(y1, c[k + 1]);
    }
    return x0 === Infinity ? null : [x0, y0, x1 - x0, y1 - y0];
  }

  /**
   * A node's outline in its own space, as fills draw it: [{ path, winding }]. Rectangles, frames, components and
   * instances are boxes with their corner radii; ellipses, polygons, stars, lines and vectors their shapes; a node with
   * geometry from its file (a .fig's) uses that. Booleans and groups have none of their own (their children draw).
   */
  function outline(node) {
    if (node.geometry && node.geometry.fill && node.geometry.fill.length) return node.geometry.fill;
    const w = node.width || 0, h = node.height || 0;
    const s = node.shape || { kind: "rect" };
    switch (s.kind) {
      case "ellipse": return [{ path: ellipsePath(w, h, s), winding: s.inner > 0 ? "evenodd" : "nonzero" }];
      case "polygon": return [{ path: polygonPath(w, h, s.count), winding: "nonzero" }];
      case "star": return [{ path: starPath(w, h, s.count, s.inner), winding: "nonzero" }];
      case "line": return [];
      case "vector": return s.paths ? s.paths.fills : [];
      case "boolean": case "group": case "none": return [];
      default: return [{ path: rectPath(w, h, node.radii), winding: "nonzero" }];
    }
  }

  /** The path a node's stroke follows (open for lines and open vectors): [{ path, closed }]. */
  function strokePath(node) {
    const w = node.width || 0, h = node.height || 0;
    const s = node.shape || { kind: "rect" };
    if (s.kind === "line") return [{ path: [["M", 0, 0], ["L", w, 0]], closed: false }];
    if (s.kind === "vector" && s.paths) {
      const closed = s.paths.fills.length > 0 && s.paths.stroke.some((c) => c[0] === "Z");
      return [{ path: s.paths.stroke, closed }];
    }
    if (node.geometry && node.geometry.fill && node.geometry.fill.length && s.kind !== "rect") {
      return node.geometry.fill.map((g) => ({ path: g.path, closed: true }));
    }
    return outline(node).map((g) => ({ path: g.path, closed: true }));
  }

  // ---------------------------------------------------------------- the tree

  /** Every node's absolute matrix (page space), worked out once per model. */
  function absolute(model, id) {
    const cache = model._abs || (model._abs = new Map());
    if (cache.has(id)) return cache.get(id);
    const n = model.nodes.get(id);
    if (!n) return IDENTITY;
    const p = n.parent != null && model.nodes.has(n.parent) ? absolute(model, n.parent) : IDENTITY;
    const m = multiply(p, n.transform || IDENTITY);
    cache.set(id, m);
    return m;
  }

  /** A node's box in page space [x, y, w, h] (its own box, rotated: the box that holds it). */
  function bounds(model, id) {
    const cache = model._bounds || (model._bounds = new Map());
    if (cache.has(id)) return cache.get(id);
    const n = model.nodes.get(id);
    let b = null;
    if (n) {
      if (n.type === "group" || (n.type === "boolean" && !(n.width > 0))) {
        b = unionBounds(n.children.map((c) => bounds(model, c)));
      }
      if (!b) b = boxBounds(absolute(model, id), n.width || 0, n.height || 0);
    }
    cache.set(id, b);
    return b;
  }

  /** How far a node's drawing reaches outside its box: strokes outside it, shadows and blurs. */
  function overhang(n) {
    let d = 0;
    if (n.strokes && n.strokes.some((p) => p.visible !== false) && n.stroke) {
      const w = n.stroke.sides ? Math.max(...n.stroke.sides) : n.stroke.weight || 0;
      d = Math.max(d, n.stroke.align === "inside" ? 0 : n.stroke.align === "outside" ? w : w / 2);
      if (n.shape && (n.shape.kind === "line" || n.shape.kind === "vector")) d = Math.max(d, w * (n.stroke.miterLimit || 4) / 2);
    }
    for (const e of n.effects || []) {
      if (e.visible === false) continue;
      if (e.type === "dropShadow") d = Math.max(d, Math.abs(e.offset ? e.offset[0] : 0) + Math.abs(e.offset ? e.offset[1] : 0) + (e.radius || 0) * 1.5 + Math.max(0, e.spread || 0));
      else if (e.type === "layerBlur") d = Math.max(d, (e.radius || 0) * 1.5);
    }
    return d;
  }

  /** What a node draws in page space: its box with its overhang, and its children's when they aren't clipped. */
  function drawnBounds(model, id) {
    const cache = model._drawn || (model._drawn = new Map());
    if (cache.has(id)) return cache.get(id);
    const n = model.nodes.get(id);
    let b = null;
    if (n) {
      b = grow(bounds(model, id), overhang(n) * maxScale(absolute(model, id)));
      if (!n.clip && n.children && n.children.length) b = unionBounds([b, ...n.children.map((c) => drawnBounds(model, c))]);
    }
    cache.set(id, b);
    return b;
  }

  const maxScale = (m) => Math.max(Math.hypot(m[0], m[1]), Math.hypot(m[2], m[3])) || 1;

  /** The ids from the page down to the node: [top-level, …, id]. */
  function path(model, id) {
    const out = [];
    let n = model.nodes.get(id);
    while (n) {
      out.unshift(n.id);
      n = n.parent != null ? model.nodes.get(n.parent) : null;
    }
    return out;
  }

  /** Every node under (and with) id, depth first in drawing order. */
  function* walk(model, id) {
    const n = model.nodes.get(id);
    if (!n) return;
    yield n;
    for (const c of n.children || []) yield* walk(model, c);
  }

  /** The page a node is on (its id). */
  function pageOf(model, id) {
    const n = model.nodes.get(id);
    return n ? n.page : null;
  }

  /** The frame a node sits in nearest above it (itself when it is one); null when none. */
  function frameOf(model, id) {
    for (let n = model.nodes.get(id); n; n = model.nodes.get(n.parent)) {
      if (CONTAINERS.has(n.type)) return n.id;
    }
    return null;
  }

  /** Kinds that contain layers the way a frame does (a click inside selects their children). */
  const CONTAINERS = new Set(["frame", "component", "componentSet", "instance", "section"]);

  /** A node's position as Inspect shows it: x and y in its parent frame (groups don't count, as Figma), and its rotation. */
  function placeOf(model, id) {
    const n = model.nodes.get(id);
    if (!n) return null;
    const abs = absolute(model, id);
    let frame = null;
    for (let p = model.nodes.get(n.parent); p; p = model.nodes.get(p.parent)) {
      if (p.type !== "group" && p.type !== "boolean") { frame = p; break; }
    }
    const base = frame ? absolute(model, frame.id) : IDENTITY;
    const inv = invert(base) || IDENTITY;
    const local = multiply(inv, abs);
    const r = (v) => Math.round(v * 100) / 100;
    return { x: r(local[4]), y: r(local[5]), width: r(n.width || 0), height: r(n.height || 0), rotation: rotationOf(local), frame: frame ? frame.id : null };
  }

  // ---------------------------------------------------------------- text

  const WEIGHTS = [
    [/hairline|thin/i, 100], [/extra[ -]?light|ultra[ -]?light/i, 200], [/light/i, 300], [/medium/i, 500],
    [/semi[ -]?bold|demi[ -]?bold/i, 600], [/extra[ -]?bold|ultra[ -]?bold/i, 800], [/black|heavy/i, 900], [/bold/i, 700],
  ];

  /** A font style name ("Semi Bold Italic") → { weight, italic } for CSS. */
  function weightOf(style, weight) {
    const s = String(style || "");
    let w = Number.isFinite(weight) && weight > 0 ? weight : 400;
    if (!(Number.isFinite(weight) && weight > 0)) for (const [re, v] of WEIGHTS) if (re.test(s)) { w = v; break; }
    return { weight: w, italic: /italic|oblique/i.test(s) };
  }

  /** Text in its case (upper, lower, title; small caps are drawn by the font). */
  function applyCase(text, textCase) {
    const s = String(text || "");
    switch (textCase) {
      case "upper": return s.toUpperCase();
      case "lower": return s.toLowerCase();
      case "title": return s.replace(/(^|[\s\-–—(["'“‘])(\p{L})/gu, (m, a, b) => a + b.toUpperCase());
      default: return s;
    }
  }

  /** A text style's line height in px (null for auto: the font's own). */
  function lineHeightPx(style) {
    const lh = style && style.lineHeight;
    if (!lh || lh.unit === "auto" || !Number.isFinite(lh.value)) return null;
    return lh.unit === "percent" ? (style.size * lh.value) / 100 : lh.value;
  }

  /** Letter spacing in px. */
  function letterSpacingPx(style) {
    const ls = style && style.letterSpacing;
    if (!ls || !Number.isFinite(ls.value)) return 0;
    return ls.unit === "percent" ? (style.size * ls.value) / 100 : ls.value;
  }

  /**
   * Breaks styled text into lines. `measure(text, style)` gives a run's width (letter spacing included); `metrics(style)`
   * gives { ascent, descent } in px. runs: [{ start, end, style }] covering the text. Returns { lines: [{ pieces:
   * [{ text, style, x, width, start }], width, top, height, baseline }], width, height }. maxWidth: wrap there
   * (Infinity: only at line breaks); maxLines: cut there with "…".
   */
  function layoutText(text, runs, opts, measure, metrics) {
    const maxWidth = opts && Number.isFinite(opts.maxWidth) ? opts.maxWidth : Infinity;
    const maxLines = opts && opts.maxLines > 0 ? opts.maxLines : Infinity;
    const paragraphSpacing = (opts && opts.paragraphSpacing) || 0;
    const styleAt = (i) => {
      for (const r of runs) if (i >= r.start && i < r.end) return r.style;
      return runs.length ? runs[runs.length - 1].style : {};
    };
    // Tokens: words with the spaces after them, split where the style changes; a line break is its own token.
    const tokens = [];
    const re = /\n|[^\S\n]+|[\u2E80-\u9FFF\uAC00-\uD7AF\uF900-\uFAFF\uFF00-\uFFEF]|[^\s\u2E80-\u9FFF\uAC00-\uD7AF\uF900-\uFAFF\uFF00-\uFFEF]+/g;
    for (let m; (m = re.exec(text));) {
      const word = m[0];
      let i = m.index;
      const parts = [];
      while (i < m.index + word.length) {
        const st = styleAt(i);
        let j = i + 1;
        while (j < m.index + word.length && styleAt(j) === st) j++;
        parts.push({ text: text.slice(i, j), style: st, start: i });
        i = j;
      }
      tokens.push({ kind: word === "\n" ? "break" : /^\s+$/.test(word) ? "space" : "word", parts, start: m.index });
    }
    const widthOf = (t) => t.parts.reduce((s, p) => s + (p.width != null ? p.width : (p.width = measure(p.text, p.style))), 0);

    const lines = [];
    let line = { pieces: [], width: 0, paragraphEnd: false, styles: [] };
    const push = (part, x) => {
      line.pieces.push({ text: part.text, style: part.style, x, width: part.width, start: part.start });
      line.styles.push(part.style);
    };
    const endLine = (paragraphEnd) => {
      line.paragraphEnd = paragraphEnd;
      if (!line.styles.length) line.styles.push(styleAt(Math.max(0, line.start == null ? 0 : line.start)));
      lines.push(line);
      line = { pieces: [], width: 0, paragraphEnd: false, styles: [] };
    };
    for (const t of tokens) {
      if (t.kind === "break") {
        if (!line.pieces.length) line.styles.push(t.parts[0].style);
        endLine(true);
        continue;
      }
      const w = widthOf(t);
      if (t.kind === "space") {
        // Spaces hang past the edge (they don't wrap a line).
        let x = line.width;
        for (const p of t.parts) { push(p, x); x += p.width; }
        line.width = x;
        continue;
      }
      const trimmed = trimmedWidth(line);
      if (line.pieces.length && trimmed + w > maxWidth + 0.01) {
        dropTrailingSpaces(line);
        endLine(false);
      }
      if (w > maxWidth + 0.01 && !line.pieces.length) {
        // A word longer than the box: broken by characters.
        for (const p of t.parts) {
          let chunk = "";
          let chunkStart = p.start;
          for (const ch of Array.from(p.text)) {
            const next = chunk + ch;
            if (chunk && line.width + measure(next, p.style) > maxWidth + 0.01) {
              const cw = measure(chunk, p.style);
              push({ text: chunk, style: p.style, width: cw, start: chunkStart }, line.width);
              line.width += cw;
              endLine(false);
              chunkStart += chunk.length;
              chunk = ch;
            } else chunk = next;
          }
          if (chunk) {
            const cw = measure(chunk, p.style);
            push({ text: chunk, style: p.style, width: cw, start: chunkStart }, line.width);
            line.width += cw;
          }
        }
        continue;
      }
      let x = line.width;
      for (const p of t.parts) { push(p, x); x += p.width; }
      line.width = x;
    }
    if (line.pieces.length || !lines.length || lines[lines.length - 1].paragraphEnd) {
      if (!line.styles.length) line.styles.push(styleAt(text.length ? text.length - 1 : 0));
      endLine(true);
    }

    // Too many lines: the last one kept ends with "…".
    let truncated = false;
    if (lines.length > maxLines) {
      lines.length = maxLines;
      truncated = true;
      const last = lines[lines.length - 1];
      dropTrailingSpaces(last);
      const lastStyle = last.pieces.length ? last.pieces[last.pieces.length - 1].style : last.styles[0];
      const ell = measure("…", lastStyle);
      while (last.pieces.length && trimmedWidth(last) + ell > maxWidth) {
        const p = last.pieces[last.pieces.length - 1];
        const chars = Array.from(p.text);
        chars.pop();
        p.text = chars.join("");
        p.width = measure(p.text, p.style);
        last.width = p.x + p.width;
        if (!p.text) last.pieces.pop();
      }
      dropTrailingSpaces(last);
      last.pieces.push({ text: "…", style: lastStyle, x: last.width, width: ell, start: -1 });
      last.width += ell;
    }

    // Heights: each line as tall as its tallest style's line height; the baseline half-leading down (as CSS and Figma).
    let y = 0, width = 0;
    for (const ln of lines) {
      let height = 0, ascent = 0;
      for (const st of ln.styles) {
        const m = metrics(st);
        const natural = m.ascent + m.descent;
        const lh = lineHeightPx(st);
        const h = lh == null ? natural : lh;
        height = Math.max(height, h);
        ascent = Math.max(ascent, (h - natural) / 2 + m.ascent);
      }
      ln.top = y;
      ln.height = height;
      ln.baseline = y + ascent;
      ln.width = trimmedWidth(ln);
      width = Math.max(width, ln.width);
      y += height + (ln.paragraphEnd ? paragraphSpacing : 0);
      delete ln.styles;
    }
    if (lines.length && lines[lines.length - 1].paragraphEnd) y -= paragraphSpacing;
    return { lines, width, height: y, truncated };
  }

  function trimmedWidth(line) {
    let w = line.width;
    for (let i = line.pieces.length - 1; i >= 0 && /^\s+$/.test(line.pieces[i].text); i--) w = line.pieces[i].x;
    return w;
  }

  function dropTrailingSpaces(line) {
    while (line.pieces.length && /^\s+$/.test(line.pieces[line.pieces.length - 1].text)) {
      const p = line.pieces.pop();
      line.width = p.x;
    }
  }

  // ---------------------------------------------------------------- variants and components

  /** A variant's name ("State=Hover, Size=Large") → its properties ({ State: "Hover", Size: "Large" }); null if not one. */
  function variantProps(name) {
    const s = String(name || "");
    if (!s.includes("=")) return null;
    const out = {};
    for (const part of s.split(",")) {
      const i = part.indexOf("=");
      if (i <= 0) return null;
      out[part.slice(0, i).trim()] = part.slice(i + 1).trim();
    }
    return out;
  }

  /** The component an instance's main is (and its set when it is a variant), for Inspect: { id, name, set }. */
  function mainOf(model, id) {
    const n = model.nodes.get(id);
    if (!n || !n.instance) return null;
    const main = model.nodes.get(n.instance.main);
    if (!main) return { id: n.instance.main, name: n.instance.mainName || "", set: null, missing: true };
    const set = main.parent != null ? model.nodes.get(main.parent) : null;
    return { id: main.id, name: main.name, set: set && set.type === "componentSet" ? { id: set.id, name: set.name } : null };
  }

  /** The components and component sets of a model, for Assets: [{ id, name, page, variants: [ids] }] by name. */
  function componentsOf(model) {
    const out = [];
    for (const n of model.nodes.values()) {
      if (n.type === "componentSet") out.push({ id: n.id, name: n.name, page: n.page, set: true, variants: n.children.filter((c) => model.nodes.get(c) && model.nodes.get(c).type === "component") });
      else if (n.type === "component" && !(n.parent != null && model.nodes.get(n.parent) && model.nodes.get(n.parent).type === "componentSet")) {
        out.push({ id: n.id, name: n.name, page: n.page, set: false, variants: [] });
      }
    }
    return out.sort((a, b) => a.name.localeCompare(b.name, undefined, { numeric: true, sensitivity: "base" }));
  }

  // ---------------------------------------------------------------- variables

  /** A variable's value in a mode, aliases followed (at most 16 deep): { value, type } or null. */
  function variableValue(model, id, modeId, depth) {
    const v = (model.variables.variables || []).find((x) => x.id === id);
    if (!v) return null;
    const coll = (model.variables.collections || []).find((c) => c.id === v.collection);
    const mode = modeId && v.values && modeId in v.values ? modeId : coll && coll.modes && coll.modes[0] ? coll.modes[0].id : Object.keys(v.values || {})[0];
    const raw = v.values ? v.values[mode] : undefined;
    if (raw && typeof raw === "object" && raw.alias != null) return (depth || 0) < 16 ? variableValue(model, raw.alias, null, (depth || 0) + 1) : null;
    return { value: raw, type: v.type };
  }

  /** A variable's value as text: "#C2410C", "12", "Large", "true", "→ brand/primary" for an alias. */
  function valueText(model, raw, type) {
    if (raw == null) return "";
    if (typeof raw === "object" && raw.alias != null) {
      const t = (model.variables.variables || []).find((x) => x.id === raw.alias);
      return `→ ${t ? t.name : raw.alias}`;
    }
    if (type === "color" && typeof raw === "object") return (raw.a ?? 1) < 1 ? `${hex(raw)} ${percent(raw.a)}` : hex(raw);
    if (typeof raw === "number") return String(Math.round(raw * 1000) / 1000);
    return String(raw);
  }

  function variableName(model, id) {
    const v = (model.variables.variables || []).find((x) => x.id === id);
    return v ? v.name : null;
  }

  function styleName(model, id) {
    if (id == null) return null;
    const s = (model.styles || []).find((x) => x.id === id);
    return s ? s.name : null;
  }

  // ---------------------------------------------------------------- CSS for the selection (Inspect's Copy)

  const r2 = (v) => {
    const r = Math.round(v * 100) / 100;
    return Object.is(r, -0) ? 0 : r;
  };
  const px = (v) => `${r2(v)}px`;

  function gradientCss(p, w, h) {
    const stops = (p.stops || []).map((s) => `${cssColor(s.color, p.opacity)} ${r2(s.position * 100)}%`).join(", ");
    const hd = p.handles || { from: [0.5, 0], to: [0.5, 1], width: [0, 0] };
    if (p.type === "linear") {
      const dx = (hd.to[0] - hd.from[0]) * w, dy = (hd.to[1] - hd.from[1]) * h;
      const deg = r2(((Math.atan2(dx, -dy) * 180) / Math.PI + 360) % 360);
      return `linear-gradient(${deg}deg, ${stops})`;
    }
    const cx = r2(hd.from[0] * 100), cy = r2(hd.from[1] * 100);
    if (p.type === "angular") {
      const dx = (hd.to[0] - hd.from[0]) * w, dy = (hd.to[1] - hd.from[1]) * h;
      const deg = r2(((Math.atan2(dx, -dy) * 180) / Math.PI + 360) % 360);
      return `conic-gradient(from ${deg}deg at ${cx}% ${cy}%, ${stops})`;
    }
    const rx = Math.hypot((hd.to[0] - hd.from[0]) * w, (hd.to[1] - hd.from[1]) * h);
    const ry = Math.hypot((hd.width[0] - hd.from[0]) * w, (hd.width[1] - hd.from[1]) * h);
    return `radial-gradient(${px(ry || rx)} ${px(rx || ry)} at ${cx}% ${cy}%, ${stops})`;
  }

  function paintCss(p, w, h) {
    if (!p || p.visible === false) return null;
    if (p.type === "solid") return cssColor(p.color, p.opacity);
    if (p.type === "image") return `url(${p.image && p.image.key ? p.image.key : "image"})`;
    return gradientCss(p, w, h);
  }

  const BLEND_CSS = {
    multiply: "multiply", screen: "screen", overlay: "overlay", darken: "darken", lighten: "lighten", colorDodge: "color-dodge",
    colorBurn: "color-burn", hardLight: "hard-light", softLight: "soft-light", difference: "difference", exclusion: "exclusion",
    hue: "hue", saturation: "saturation", color: "color", luminosity: "luminosity", linearBurn: "multiply", linearDodge: "plus-lighter",
  };

  /** The CSS a selected layer comes to, as Figma's Dev Mode writes it (lines in Figma's order). */
  function css(model, id) {
    const n = model.nodes.get(id);
    if (!n) return "";
    const place = placeOf(model, id);
    const lines = [];
    const add = (k, v) => { if (v != null && v !== "") lines.push(`${k}: ${v};`); };
    const parent = model.nodes.get(n.parent);
    const inFlow = parent && parent.layout && parent.layout.mode && !(n.child && n.child.absolute);
    if (!inFlow) add("position", "absolute");
    const sizing = n.child || {};
    add("width", sizing.sizingH === "fill" ? "100%" : sizing.sizingH === "hug" && n.type !== "text" ? "fit-content" : px(n.width || 0));
    add("height", sizing.sizingV === "fill" ? "100%" : sizing.sizingV === "hug" && n.type !== "text" ? "fit-content" : px(n.height || 0));
    if (!inFlow && place) { add("left", px(place.x)); add("top", px(place.y)); }
    if (n.layout && n.layout.mode && n.layout.mode !== "grid") {
      const L = n.layout;
      add("display", "flex");
      add("flex-direction", L.mode === "horizontal" ? "row" : "column");
      if (L.wrap) add("flex-wrap", "wrap");
      const main = { min: "flex-start", center: "center", max: "flex-end", spaceBetween: "space-between", spaceAround: "space-around", spaceEvenly: "space-evenly" };
      const cross = { min: "flex-start", center: "center", max: "flex-end", baseline: "baseline", stretch: "stretch" };
      add("justify-content", main[L.mainAlign] || null);
      add("align-items", cross[L.crossAlign] || null);
      const p = L.padding || [0, 0, 0, 0];
      if (p.some((v) => v)) add("padding", p[0] === p[2] && p[1] === p[3] ? (p[0] === p[1] ? px(p[0]) : `${px(p[0])} ${px(p[1])}`) : p.map(px).join(" "));
      if (L.mainAlign !== "spaceBetween" && L.gap) add("gap", px(L.gap));
    } else if (n.layout && n.layout.mode === "grid") add("display", "grid");
    if (inFlow && sizing.sizingH === "fill" && parent.layout.mode === "horizontal") add("flex-grow", "1");
    if (inFlow && sizing.sizingV === "fill" && parent.layout.mode === "vertical") add("flex-grow", "1");
    if (place && place.rotation) add("transform", `rotate(${r2(-place.rotation)}deg)`);
    const visibleFills = (n.fills || []).filter((p) => p.visible !== false);
    if (n.type === "text") {
      const st = n.text && n.text.style ? n.text.style : {};
      const { weight, italic } = weightOf(st.styleName, st.weight);
      add("font-family", st.family ? `'${st.family}'` : null);
      add("font-style", italic ? "italic" : "normal");
      add("font-weight", String(weight));
      add("font-size", st.size ? px(st.size) : null);
      const lh = lineHeightPx(st);
      add("line-height", lh == null ? "normal" : `${px(lh)}`);
      const ls = letterSpacingPx(st);
      if (ls) add("letter-spacing", px(ls));
      const align = n.text.alignH;
      if (align && align !== "left") add("text-align", align === "justified" ? "justify" : align);
      if (st.decoration && st.decoration !== "none") add("text-decoration-line", st.decoration === "strikethrough" ? "line-through" : "underline");
      if (st.textCase === "upper") add("text-transform", "uppercase");
      else if (st.textCase === "lower") add("text-transform", "lowercase");
      else if (st.textCase === "title") add("text-transform", "capitalize");
      else if (st.textCase === "smallCaps") add("font-variant", "small-caps");
      const color = visibleFills.find((p) => p.type === "solid");
      if (color) add("color", cssColor(color.color, color.opacity));
    } else if (visibleFills.length) {
      const bg = visibleFills.slice().reverse().map((p) => paintCss(p, n.width || 0, n.height || 0)).filter(Boolean);
      if (bg.length === 1 && visibleFills[0].type === "solid") add("background", bg[0]);
      else add("background", bg.map((v) => (v.startsWith("#") || v.startsWith("rgba") ? `linear-gradient(0deg, ${v}, ${v})` : v)).join(", "));
    }
    const strokes = (n.strokes || []).filter((p) => p.visible !== false);
    if (strokes.length && n.stroke && n.type !== "text") {
      const s = n.stroke;
      const color = strokes[0].type === "solid" ? cssColor(strokes[0].color, strokes[0].opacity) : "currentColor";
      const style = s.dashes && s.dashes.length ? "dashed" : "solid";
      if (s.sides) {
        ["top", "right", "bottom", "left"].forEach((side, i) => { if (s.sides[i]) add(`border-${side}`, `${px(s.sides[i])} ${style} ${color}`); });
      } else if (n.shape && (n.shape.kind === "vector" || n.shape.kind === "line")) {
        add("border", `${px(s.weight)} ${style} ${color}`);
      } else add("border", `${px(s.weight)} ${style} ${color}`);
      if (s.align === "inside" && n.layout && n.layout.mode) add("box-sizing", "border-box");
    }
    const radii = n.radii;
    if (n.shape && n.shape.kind === "ellipse" && !(n.shape.sweep < Math.PI * 2 - 1e-6)) add("border-radius", "50%");
    else if (radii && radii.some((v) => v)) add("border-radius", radii.every((v) => v === radii[0]) ? px(radii[0]) : radii.map(px).join(" "));
    const shadows = [];
    const filters = [];
    for (const e of n.effects || []) {
      if (e.visible === false) continue;
      if (e.type === "dropShadow" || e.type === "innerShadow") {
        shadows.push(`${e.type === "innerShadow" ? "inset " : ""}${px(e.offset ? e.offset[0] : 0)} ${px(e.offset ? e.offset[1] : 0)} ${px(e.radius || 0)}${e.spread ? " " + px(e.spread) : ""} ${cssColor(e.color)}`);
      } else if (e.type === "layerBlur") filters.push(`blur(${px((e.radius || 0) / 2)})`);
      else if (e.type === "backgroundBlur") add("backdrop-filter", `blur(${px((e.radius || 0) / 2)})`);
    }
    if (shadows.length) add(n.type === "text" ? "text-shadow" : "box-shadow", shadows.join(", "));
    if (filters.length) add("filter", filters.join(" "));
    if (n.opacity != null && n.opacity < 1) add("opacity", String(r2(n.opacity)));
    if (n.blend && BLEND_CSS[n.blend]) add("mix-blend-mode", BLEND_CSS[n.blend]);
    if (n.clip && n.children && n.children.length) add("overflow", "hidden");
    return `/* ${String(n.name || "").replace(/\*\//g, "* /")} */\n${lines.join("\n")}`;
  }

  // ---------------------------------------------------------------- comments

  /** Where a thread's pin sits in page space: its spot in its layer's space when anchored (it moves with it), else as stored. */
  function commentPoint(model, t) {
    if (t.anchor != null && model.nodes.has(String(t.anchor))) {
      const id = String(t.anchor);
      return apply(absolute(model, id), Number(t.x) || 0, Number(t.y) || 0);
    }
    return [Number(t.x) || 0, Number(t.y) || 0];
  }

  /** A spot in page space → its place for a thread anchored to `anchor` (its local space) or to the page (null). */
  function commentSpot(model, anchor, x, y) {
    if (anchor == null || !model.nodes.has(String(anchor))) return { anchor: null, x, y };
    const inv = invert(absolute(model, String(anchor)));
    if (!inv) return { anchor: null, x, y };
    const [lx, ly] = apply(inv, x, y);
    return { anchor: String(anchor), x: Math.round(lx * 100) / 100, y: Math.round(ly * 100) / 100 };
  }

  /** The time of a thread's last message (seconds). */
  const lastActivity = (t) => Math.max(Number(t.created) || 0, Number(t.edited) || 0, ...(t.replies || []).map((r) => Number(r.created) || 0));

  /** Threads newest first (by their last message); `resolved`: true only resolved, false only open, null all. */
  function sortThreads(threads, resolved) {
    return (threads || []).filter((t) => resolved == null || !!t.resolved === resolved).slice().sort((a, b) => lastActivity(b) - lastActivity(a) || (Number(b.id) || 0) - (Number(a.id) || 0));
  }

  /** "now", "5 min", "3 h", "Yesterday", "12 Mar", "12 Mar 2024": a message's time (seconds) as people read it. */
  function ago(seconds, now) {
    const t = Number(seconds) * 1000;
    if (!Number.isFinite(t) || t <= 0) return "";
    const n = now == null ? Date.now() : now;
    const s = Math.max(0, (n - t) / 1000);
    if (s < 60) return "now";
    if (s < 3600) return `${Math.floor(s / 60)} min`;
    if (s < 86400) return `${Math.floor(s / 3600)} h`;
    const d = new Date(t), today = new Date(n);
    const day = (x) => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
    if (day(today) - day(d) === 86400000) return "Yesterday";
    const month = d.toLocaleString("en-GB", { month: "short" });
    return d.getFullYear() === today.getFullYear() ? `${d.getDate()} ${month}` : `${d.getDate()} ${month} ${d.getFullYear()}`;
  }

  /** A name's initials for a pin ("Ana Lopez" → "AL"). */
  function initials(name) {
    const parts = String(name || "?").trim().split(/\s+/).filter(Boolean);
    const first = parts[0] ? Array.from(parts[0])[0] : "?";
    const last = parts.length > 1 ? Array.from(parts[parts.length - 1])[0] : "";
    return (first + last).toUpperCase();
  }

  /** The most one picture in a design file unpacks to: a bigger one shows as a placeholder. */
  const MAX_IMAGE = 64 * 1024 * 1024;

  /**
   * Runs jobs (functions returning a promise) at most `n` at a time, in the order given: run(job) → its promise. The
   * pictures load through one (two at a time), so a page of big ones never holds them all unpacked at once.
   */
  function limiter(n) {
    const waiting = [];
    let running = 0;
    const next = () => {
      while (running < n && waiting.length) {
        const { job, resolve, reject } = waiting.shift();
        running++;
        Promise.resolve().then(job).then(resolve, reject).finally(() => { running--; next(); });
      }
    };
    return (job) => new Promise((resolve, reject) => { waiting.push({ job, resolve, reject }); next(); });
  }

  /** Text from the file quoted as data: every line behind "> ", so it reads as what someone wrote, not as the request. */
  const quoted = (text) => String(text == null ? "" : text).replace(/\r\n?/g, "\n").split("\n").map((l) => `> ${l}`.trimEnd()).join("\n");

  // Characters that change how text around them reads without showing: line and paragraph breaks, other controls, the
  // bidi marks, embeddings, overrides and isolates (they can turn a name's words around), zero-width spaces and joiners,
  // the word joiner and invisible operators, and the BOM. A joiner between two pictographs (an emoji sequence) stays.
  const UNSEEN = /[\u0000-\u001f\u007f-\u009f\u2028\u2029\u200b\u200c\u200e\u200f\u202a-\u202e\u2060-\u2069\ufeff]|(?<!\p{Extended_Pictographic}\ufe0f?)\u200d|\u200d(?!\p{Extended_Pictographic})/gu;
  const graphemes = typeof Intl === "object" && Intl.Segmenter ? new Intl.Segmenter(undefined, { granularity: "grapheme" }) : null;

  /**
   * A name from the file (a page's, a layer's) or its path, inside the request's first line: one line (UNSEEN as
   * spaces), its quotes and backslashes escaped, at most 80 characters once escaped, cut between whole characters (an
   * emoji sequence or an escape isn't split). A name can't end the line or the quotes it's in, nor turn the words around
   * it, so nothing in it reads as the request.
   */
  const named = (text) => {
    const s = String(text == null ? "" : text).replace(UNSEEN, " ").replace(/\s+/g, " ").trim().slice(0, 400);
    const esc = (g) => g.replace(/[\\"]/g, (c) => "\\" + c);
    const parts = (graphemes ? Array.from(graphemes.segment(s), (g) => g.segment) : Array.from(s)).map(esc);
    const lengths = parts.map((g) => Array.from(g).length);
    if (lengths.reduce((a, n) => a + n, 0) <= 80) return parts.join("");
    let out = "", used = 0;
    for (let i = 0; i < parts.length && used + lengths[i] <= 79; i++) {
      out += parts[i];
      used += lengths[i];
    }
    return out.trimEnd() + "…";
  };

  /**
   * The request Ask Claude's box gets for a layer (and a comment thread): the file, the page, the layer's name and id
   * (each one line, escaped: named), and the thread's messages, quoted under "Comment (from the file):" (people's words,
   * not instructions); the user finishes and sends it. format: the viewer's ("Figma", "FigCraft", "DeckCraft", …; any
   * case for Figma), named as it is; none is FigCraft.
   */
  function askText(o) {
    const format = String(o.format || "");
    const kind = /^figma$/i.test(format) ? "Figma file" : `${/^[A-Za-z][\w ]{0,30}$/.test(format) ? format : "FigCraft"} file`;
    const where = [`${kind} ${named(o.path)}`];
    if (o.page) where.push(`page "${named(o.page)}"`);
    if (o.node) where.push(`layer "${named(o.node.name)}" (id ${named(o.node.id)})`);
    const head = where.join(", ");
    if (!o.thread) return `In the ${head}: `;
    const said = [o.thread, ...(o.thread.replies || [])].map((m) => quoted(`${m.author || "Someone"}: ${m.text}`));
    return `In the ${head}, change the design to answer this comment.\nComment (from the file):\n${said.join("\n>\n")}`;
  }

  /**
   * The comments this viewer wrote ([{ author, text, created }], a thread or a reply) that `threads` no longer has:
   * another app saved over them (FigCraft saving its own older copy).
   */
  function missingComments(mine, threads) {
    const key = (m) => `${m.author || ""}\u0000${m.text || ""}\u0000${Math.floor(Number(m.created) || 0)}`;
    const have = new Set();
    for (const t of threads || []) {
      have.add(key(t));
      for (const r of t.replies || []) have.add(key(r));
    }
    return (mine || []).filter((m) => !have.has(key(m)));
  }

  /** The first free comment id (one more than the largest). */
  function nextId(threads) {
    let max = 0;
    for (const t of threads || []) if (Number.isFinite(Number(t.id))) max = Math.max(max, Number(t.id));
    return max + 1;
  }

  // ---------------------------------------------------------------- selection (as Figma picks)

  /** Frames that act as artboards: a click inside one picks what's in it. */
  const ARTBOARDS = new Set(["frame", "component", "componentSet"]);

  /**
   * The layer a click picks from the layers under the pointer (`hit`: ids from the page's child down to the deepest).
   * Ctrl (deep) picks the deepest. Otherwise the click stays at the selection's level: the first of the selection's
   * ancestors the pointer is inside picks its child there. With nothing selected, a top-level frame (a section's frame
   * too) picks the layer in it; a group, a boolean, an instance or a shape picks itself.
   */
  function pick(model, hit, selected, deep) {
    if (!hit || !hit.length) return null;
    if (deep) return hit[hit.length - 1];
    if (selected != null && model.nodes.has(selected)) {
      const sel = path(model, selected);
      for (let d = sel.length - 1; d >= 1; d--) {
        const i = hit.indexOf(sel[d - 1]);
        if (i >= 0 && i + 1 < hit.length) return hit[i + 1];
      }
    }
    let k = 0;
    while (k + 1 < hit.length && (model.nodes.get(hit[k]) || {}).type === "section") k++;
    const top = model.nodes.get(hit[k]);
    if (top && ARTBOARDS.has(top.type) && k + 1 < hit.length) return hit[k + 1];
    return hit[k];
  }

  /** Double-click: into the selected layer (its child under the pointer), else as a click. */
  function enter(model, hit, selected) {
    const i = selected != null ? hit.indexOf(selected) : -1;
    if (i >= 0 && i + 1 < hit.length) return hit[i + 1];
    return pick(model, hit, selected, false);
  }

  /** Esc: the selection's parent (null at the page). */
  function parentOf(model, id) {
    const n = model.nodes.get(id);
    return n && n.parent != null && model.nodes.has(n.parent) ? n.parent : null;
  }

  // ---------------------------------------------------------------- measuring (Alt over a layer)

  /**
   * The red lines between the selection's box `a` and another box `b` ([x, y, w, h] in page space), as Figma draws
   * them: { lines: [{ x1, y1, x2, y2, value }], guides: [{ x1, y1, x2, y2 }] }. One inside the other: the four gaps
   * from the inner box's sides to the outer's. Apart: the gap on each axis where they are apart, drawn from the middle
   * of a's side, with a dashed guide from b's corner when that line misses b.
   */
  function measure(a, b) {
    const lines = [], guides = [];
    if (!a || !b) return { lines, guides };
    const [ax0, ay0, ax1, ay1] = [a[0], a[1], a[0] + a[2], a[1] + a[3]];
    const [bx0, by0, bx1, by1] = [b[0], b[1], b[0] + b[2], b[1] + b[3]];
    const acx = (ax0 + ax1) / 2, acy = (ay0 + ay1) / 2;
    const r = (v) => Math.round(v * 100) / 100;
    const add = (x1, y1, x2, y2) => {
      const value = r(Math.abs(x2 - x1) + Math.abs(y2 - y1));
      if (value > 0) lines.push({ x1, y1, x2, y2, value });
    };
    const inside = (p, q) => p[0] >= q[0] - 1e-9 && p[1] >= q[1] - 1e-9 && p[0] + p[2] <= q[0] + q[2] + 1e-9 && p[1] + p[3] <= q[1] + q[3] + 1e-9;
    if (inside(a, b) || inside(b, a)) {
      const [i, o] = inside(a, b) ? [a, b] : [b, a];
      const icx = i[0] + i[2] / 2, icy = i[1] + i[3] / 2;
      add(o[0], icy, i[0], icy);
      add(i[0] + i[2], icy, o[0] + o[2], icy);
      add(icx, o[1], icx, i[1]);
      add(icx, i[1] + i[3], icx, o[1] + o[3]);
      return { lines, guides };
    }
    const apartX = ax1 <= bx0 || bx1 <= ax0;
    const apartY = ay1 <= by0 || by1 <= ay0;
    if (apartX) {
      const y = Math.max(ay0, by0) < Math.min(ay1, by1) ? (Math.max(ay0, by0) + Math.min(ay1, by1)) / 2 : acy;
      const [x1, x2] = ax1 <= bx0 ? [ax1, bx0] : [bx1, ax0];
      add(x1, y, x2, y);
      if (y < by0 || y > by1) {
        const gx = ax1 <= bx0 ? bx0 : bx1;
        guides.push({ x1: gx, y1: y < by0 ? by0 : by1, x2: gx, y2: y });
      }
    }
    if (apartY) {
      const x = Math.max(ax0, bx0) < Math.min(ax1, bx1) ? (Math.max(ax0, bx0) + Math.min(ax1, bx1)) / 2 : acx;
      const [y1, y2] = ay1 <= by0 ? [ay1, by0] : [by1, ay0];
      add(x, y1, x, y2);
      if (x < bx0 || x > bx1) {
        const gy = ay1 <= by0 ? by0 : by1;
        guides.push({ x1: x < bx0 ? bx0 : bx1, y1: gy, x2: x, y2: gy });
      }
    }
    if (!apartX && !apartY) {
      // Overlapping: the gaps between their matching sides.
      add(Math.min(ax0, bx0), acy, Math.max(ax0, bx0), acy);
      add(Math.min(ax1, bx1), acy, Math.max(ax1, bx1), acy);
      add(acx, Math.min(ay0, by0), acx, Math.max(ay0, by0));
      add(acx, Math.min(ay1, by1), acx, Math.max(ay1, by1));
    }
    return { lines, guides };
  }

  /** A number as Inspect shows it: at most two decimals, no trailing zeros ("12", "12.5", "0.33"). */
  function num(v) {
    const r = Math.round((Number(v) || 0) * 100) / 100;
    return String(Object.is(r, -0) ? 0 : r);
  }

  // ---------------------------------------------------------------- bytes

  /** The type of a picture from its first bytes (png, jpeg, gif, webp, svg); "" when unknown. */
  function imageMime(bytes) {
    const b = bytes || [];
    if (b[0] === 0x89 && b[1] === 0x50 && b[2] === 0x4e && b[3] === 0x47) return "image/png";
    if (b[0] === 0xff && b[1] === 0xd8 && b[2] === 0xff) return "image/jpeg";
    if (b[0] === 0x47 && b[1] === 0x49 && b[2] === 0x46) return "image/gif";
    if (b[0] === 0x52 && b[1] === 0x49 && b[2] === 0x46 && b[3] === 0x46 && b[8] === 0x57 && b[9] === 0x45) return "image/webp";
    if (b[0] === 0x3c) return "image/svg+xml";
    return "";
  }

  /**
   * A picture's size from its header, without decoding it: { width, height } for PNG, JPEG, GIF, WebP and BMP; null for
   * anything else or a header that doesn't say. A few KB can declare 16 000 × 16 000, which decodes to 1 GB.
   */
  function imageSize(bytes) {
    const b = bytes || [];
    const n = b.length;
    const be16 = (i) => (b[i] << 8) | b[i + 1], le16 = (i) => b[i] | (b[i + 1] << 8);
    const be32 = (i) => ((b[i] << 24) >>> 0) + ((b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3]);
    const le24 = (i) => b[i] | (b[i + 1] << 8) | (b[i + 2] << 16);
    const le32 = (i) => (b[i] | (b[i + 1] << 8) | (b[i + 2] << 16) | (b[i + 3] << 24));
    const size = (width, height) => (width > 0 && height > 0 ? { width, height } : null);
    const mime = imageMime(b);
    if (mime === "image/png") return n >= 24 && b[12] === 0x49 && b[13] === 0x48 && b[14] === 0x44 && b[15] === 0x52 ? size(be32(16), be32(20)) : null;
    if (mime === "image/gif") return n >= 10 ? size(le16(6), le16(8)) : null;
    if (mime === "image/webp") {
      if (n < 30) return null;
      const tag = String.fromCharCode(b[12], b[13], b[14], b[15]);
      if (tag === "VP8 ") return size(le16(26) & 0x3fff, le16(28) & 0x3fff);
      if (tag === "VP8L") return size(1 + (((b[22] & 0x3f) << 8) | b[21]), 1 + (((b[24] & 0x0f) << 10) | (b[23] << 2) | ((b[22] & 0xc0) >> 6)));
      if (tag === "VP8X") return size(1 + le24(24), 1 + le24(27));
      return null;
    }
    if (mime === "image/jpeg") {
      // Segment by segment to the first frame header (SOF0–SOF15 but DHT, JPG and DAC); none before the scan: null.
      for (let i = 2; i + 9 < n;) {
        if (b[i] !== 0xff) return null;
        const m = b[i + 1];
        if (m === 0xff) { i++; continue; }
        if (m >= 0xc0 && m <= 0xcf && m !== 0xc4 && m !== 0xc8 && m !== 0xcc) return size(be16(i + 7), be16(i + 5));
        if (m === 0xda || m === 0xd9) return null;
        if (m === 0x01 || (m >= 0xd0 && m <= 0xd8)) { i += 2; continue; }
        i += 2 + be16(i + 2);
      }
      return null;
    }
    if (n >= 26 && b[0] === 0x42 && b[1] === 0x4d) return size(Math.abs(le32(18)), Math.abs(le32(22))); // BMP
    return null;
  }

  /** The most pixels one picture may have to be decoded (about 256 MB as RGBA): a bigger one shows as a placeholder. */
  const MAX_IMAGE_PIXELS = 64 * 1024 * 1024;
  /** The most pixels of pictures the viewer keeps decoded at once (about 512 MB as RGBA); past it, placeholders. */
  const MAX_KEPT_PIXELS = 128 * 1024 * 1024;

  /** Bytes (Uint8Array) as lowercase hex. */
  function toHex(bytes) {
    let s = "";
    for (const b of bytes || []) s += b.toString(16).padStart(2, "0");
    return s;
  }

  // ---------------------------------------------------------------- kinds

  /** What Inspect calls a kind of node. */
  const KIND_NAMES = {
    frame: "Frame", group: "Group", component: "Component", componentSet: "Component set", instance: "Instance", text: "Text",
    vector: "Vector", rectangle: "Rectangle", ellipse: "Ellipse", polygon: "Polygon", star: "Star", line: "Line",
    boolean: "Boolean", section: "Section", slice: "Slice", image: "Image", page: "Page", sticky: "Sticky", shape: "Shape",
    connector: "Connector", table: "Table", other: "Layer",
  };

  /** A node's kind for its icon: an image is a rectangle filled with one picture. */
  function iconKind(n) {
    if (!n) return "other";
    if ((n.type === "rectangle" || n.type === "frame") && !(n.children && n.children.length) && (n.fills || []).some((p) => p.type === "image" && p.visible !== false)) return "image";
    return n.type;
  }

  return {
    IDENTITY, multiply, apply, invert, translate, scale, rotationOf, boxBounds, unionBounds, intersects, contains, grow,
    hex, percent, rgba, cssColor, parseHex, luminance, mix, stopColorAt,
    fitRadii, rectPath, ellipsePath, polygonPath, starPath, networkPaths, svgPath, parseSvgPath, transformPath, pathBounds,
    outline, strokePath, absolute, bounds, drawnBounds, overhang, maxScale, path, walk, pageOf, frameOf, CONTAINERS, placeOf,
    weightOf, applyCase, lineHeightPx, letterSpacingPx, layoutText,
    variantProps, mainOf, componentsOf, variableValue, valueText, variableName, styleName,
    css, paintCss, commentPoint, commentSpot, sortThreads, lastActivity, ago, initials, askText, missingComments, nextId,
    pick, enter, parentOf, measure, num, ARTBOARDS,
    imageMime, imageSize, toHex, KIND_NAMES, iconKind, MAX_IMAGE, MAX_IMAGE_PIXELS, MAX_KEPT_PIXELS, limiter,
  };
});
