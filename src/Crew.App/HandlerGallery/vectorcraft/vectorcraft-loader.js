// VectorCraft documents (.vectorcraft) for the design viewer, drawn by Crew alone (VectorCraft needn't be installed).
// The file is UTF-8 JSON, or that JSON gzip-compressed (magic bytes 1F 8B); from version 4 large entries (images, the
// PDF, profiles) may follow the JSON after a marker ("\n\0VCBLOBS\0"), an entry then saying "blob": [offset, length]
// instead of giving "data". { format: "vectorcraft", version, generator, preview?, pdf?, profiles?, document, images }.
// load() turns it into the viewer's model (_shared/design/design-core.js): one page, each artboard a frame (clipping
// its art, as an export does), the layers inside as groups holding the objects over that artboard (art over no
// artboard stays on the page). Paths, compound paths, live shapes, clip groups, text, images, symbols, gradients,
// glows and shadows draw as VectorCraft draws them; blends are drawn step by step, radial / grid / mirror repeats copy
// by copy, gradient meshes as a picture, warp and mesh envelopes bend their paths. What can't be drawn faithfully is
// drawn plainly and named in model.warnings.
// Loaded by index.html (window.CrewVectorcraft) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("../_shared/design/design-core.js"), (b) => require("zlib").gunzipSync(b));
  else root.CrewVectorcraft = make(root.CrewDesign, null);
})(typeof self !== "undefined" ? self : this, function (D, nodeGunzip) {
  "use strict";

  const { multiply, apply, invert, IDENTITY } = D;

  // ---------------------------------------------------------------- the file

  const MAGIC = [0x0a, 0x00, 0x56, 0x43, 0x42, 0x4c, 0x4f, 0x42, 0x53, 0x00]; // "\n\0VCBLOBS\0"

  const isGzip = (b) => b.length > 2 && b[0] === 0x1f && b[1] === 0x8b;

  async function gunzip(b, opts) {
    if (opts && typeof opts.gunzip === "function") return new Uint8Array(await opts.gunzip(b));
    if (nodeGunzip) return new Uint8Array(nodeGunzip(b));
    if (typeof DecompressionStream === "undefined") throw new Error("This compressed VectorCraft file can't be opened here.");
    const stream = new Blob([b]).stream().pipeThrough(new DecompressionStream("gzip"));
    return new Uint8Array(await new Response(stream).arrayBuffer());
  }

  /** The JSON and the data after it (the bytes past the marker), or the whole file as JSON. */
  function splitTail(b) {
    const zero = b.indexOf(0);
    if (zero >= 1) {
      const at = zero - 1;
      let ok = at + MAGIC.length <= b.length;
      for (let i = 0; ok && i < MAGIC.length; i++) ok = b[at + i] === MAGIC[i];
      if (ok) return { json: b.subarray(0, at), tail: b.subarray(at + MAGIC.length) };
    }
    return { json: b, tail: null };
  }

  const B64 = (() => {
    const t = new Int16Array(128).fill(-1);
    const s = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    for (let i = 0; i < s.length; i++) t[s.charCodeAt(i)] = i;
    t[45] = 62; t[95] = 63; // - _ (URL-safe)
    return t;
  })();

  /** Base64 text → bytes (spaces and padding ignored). */
  function base64(text) {
    const s = String(text || "");
    const out = new Uint8Array(Math.floor((s.length * 3) / 4) + 3);
    let n = 0, acc = 0, bits = 0;
    for (let i = 0; i < s.length; i++) {
      const c = s.charCodeAt(i);
      const v = c < 128 ? B64[c] : -1;
      if (v < 0) continue;
      acc = (acc << 6) | v;
      bits += 6;
      if (bits >= 8) { bits -= 8; out[n++] = (acc >> bits) & 0xff; }
    }
    return out.subarray(0, n);
  }

  /** An entry's bytes ({ mime, data } or { mime, blob: [offset, length] } in the data after the JSON). */
  function entryBytes(e, tail) {
    if (!e || typeof e !== "object") return null;
    if (Array.isArray(e.blob) && tail) {
      const off = Number(e.blob[0]) || 0, len = Number(e.blob[1]) || 0;
      if (off < 0 || len < 0 || off + len > tail.length) return null;
      return tail.subarray(off, off + len);
    }
    return typeof e.data === "string" ? base64(e.data) : null;
  }

  // ---------------------------------------------------------------- values

  const num = (v, d) => (Number.isFinite(Number(v)) && v !== null && v !== "" ? Number(v) : d);
  const pt = (v) => (Array.isArray(v) ? [num(v[0], 0), num(v[1], 0)] : v && typeof v === "object" ? [num(v.x, 0), num(v.y, 0)] : null);
  const affine = (v) => (Array.isArray(v) && v.length === 6 ? v.map((x) => num(x, 0)) : IDENTITY.slice());
  const lower = (s) => String(s || "").replace(/^./, (c) => c.toLowerCase());
  const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

  const BLENDS = new Set(["normal", "multiply", "screen", "overlay", "darken", "lighten", "colorDodge", "colorBurn", "hardLight",
    "softLight", "difference", "exclusion", "hue", "saturation", "color", "luminosity"]);
  const blendOf = (v) => {
    const b = lower(v || "Normal");
    return BLENDS.has(b) ? b : "normal";
  };

  /** CIE L*a*b* (D50) → sRGB 0–1. */
  function labToRgb(L, A, Bv) {
    const fy = (L + 16) / 116, fx = fy + A / 500, fz = fy - Bv / 200;
    const inv = (t) => (t * t * t > 0.008856 ? t * t * t : (t - 16 / 116) / 7.787);
    const X = 0.9642 * inv(fx), Y = inv(fy), Z = 0.8251 * inv(fz);
    // Bradford D50 → D65, then XYZ → linear sRGB.
    const x = 0.9555766 * X - 0.0230393 * Y + 0.0631636 * Z;
    const y = -0.0282895 * X + 1.0099416 * Y + 0.0210077 * Z;
    const z = 0.0122982 * X - 0.020483 * Y + 1.3299098 * Z;
    const lin = [3.2404542 * x - 1.5371385 * y - 0.4985314 * z, -0.969266 * x + 1.8760108 * y + 0.041556 * z, 0.0556434 * x - 0.2040259 * y + 1.0572252 * z];
    return lin.map((c) => clamp01(c <= 0.0031308 ? 12.92 * c : 1.055 * Math.pow(c, 1 / 2.4) - 0.055));
  }

  /** A VectorCraft colour ({ model: rgb | cmyk | gray | lab, … }) as the model's { r, g, b, a } (0–1). */
  function color(c, alpha) {
    const a = alpha == null ? 1 : clamp01(num(alpha, 1));
    if (!c || typeof c !== "object") return { r: 0, g: 0, b: 0, a };
    const m = String(c.model || "rgb").toLowerCase();
    let rgb;
    if (m === "cmyk") {
      const k = num(c.k, 0);
      rgb = [(1 - num(c.c, 0)) * (1 - k), (1 - num(c.m, 0)) * (1 - k), (1 - num(c.y, 0)) * (1 - k)];
    } else if (m === "gray" || m === "grey") rgb = [1 - num(c.k, 0), 1 - num(c.k, 0), 1 - num(c.k, 0)];
    else if (m === "lab") rgb = labToRgb(num(c.l, 0), num(c.a, 0), num(c.b, 0));
    else rgb = [num(c.r, 0), num(c.g, 0), num(c.b, 0)];
    return { r: clamp01(rgb[0]), g: clamp01(rgb[1]), b: clamp01(rgb[2]), a };
  }

  /** "#rrggbb" (an effect's colour) → the model's colour. */
  const hexColor = (s, a) => {
    const c = D.parseHex(String(s || "")) || { r: 0, g: 0, b: 0, a: 1 };
    return { r: c.r, g: c.g, b: c.b, a: a == null ? 1 : clamp01(a) };
  };

  // ---------------------------------------------------------------- paths

  /** A path's subpaths ({ subpaths: [{ anchors: [{ p, in?, out? }], closed }] }) as design-core commands (source space). */
  function pathCmds(pd) {
    const out = [];
    for (const sp of (pd && Array.isArray(pd.subpaths) ? pd.subpaths : [])) {
      const A = (Array.isArray(sp.anchors) ? sp.anchors : []).map((a) => {
        const p = pt(a && a.p) || [0, 0];
        return { p, i: pt(a.in) || p, o: pt(a.out) || p };
      });
      if (!A.length) continue;
      out.push(["M", A[0].p[0], A[0].p[1]]);
      const seg = (a, b) => {
        const straight = a.o[0] === a.p[0] && a.o[1] === a.p[1] && b.i[0] === b.p[0] && b.i[1] === b.p[1];
        out.push(straight ? ["L", b.p[0], b.p[1]] : ["C", a.o[0], a.o[1], b.i[0], b.i[1], b.p[0], b.p[1]]);
      };
      for (let j = 1; j < A.length; j++) seg(A[j - 1], A[j]);
      if (sp.closed) {
        if (A.length > 1) seg(A[A.length - 1], A[0]);
        out.push(["Z"]);
      }
    }
    return out;
  }

  const hasOpen = (cmds) => {
    let open = false;
    for (let i = 0; i < cmds.length; i++) {
      if (cmds[i][0] === "M") {
        if (open) return true;
        open = i + 1 < cmds.length && cmds[i + 1][0] !== "M";
      } else if (cmds[i][0] === "Z") open = false;
    }
    return open;
  };

  /** Where a cubic's coordinate turns (t in 0–1). */
  function extrema(a, b, c, d) {
    const A = -a + 3 * b - 3 * c + d, B = 2 * (a - 2 * b + c), C = b - a;
    const ts = [];
    if (Math.abs(A) < 1e-12) { if (Math.abs(B) > 1e-12) ts.push(-C / B); }
    else {
      const disc = B * B - 4 * A * C;
      if (disc >= 0) { const s = Math.sqrt(disc); ts.push((-B + s) / (2 * A), (-B - s) / (2 * A)); }
    }
    return ts.filter((t) => t > 0 && t < 1);
  }
  const cubicAt = (a, b, c, d, t) => { const u = 1 - t; return u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d; };

  /** The exact box [x0, y0, x1, y1] of a path's curves (null when empty). */
  function cmdsBox(cmds) {
    let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
    const add = (x, y) => { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; };
    let cx = 0, cy = 0, sx = 0, sy = 0;
    for (const c of cmds) {
      if (c[0] === "M") { cx = sx = c[1]; cy = sy = c[2]; add(cx, cy); }
      else if (c[0] === "L") { cx = c[1]; cy = c[2]; add(cx, cy); }
      else if (c[0] === "C") {
        for (const t of extrema(cx, c[1], c[3], c[5])) add(cubicAt(cx, c[1], c[3], c[5], t), cubicAt(cy, c[2], c[4], c[6], t));
        for (const t of extrema(cy, c[2], c[4], c[6])) add(cubicAt(cx, c[1], c[3], c[5], t), cubicAt(cy, c[2], c[4], c[6], t));
        cx = c[5]; cy = c[6]; add(cx, cy);
      } else if (c[0] === "Z") { cx = sx; cy = sy; }
    }
    return x0 === Infinity ? null : [x0, y0, x1, y1];
  }

  const unionBox = (a, b) => (!a ? b : !b ? a : [Math.min(a[0], b[0]), Math.min(a[1], b[1]), Math.max(a[2], b[2]), Math.max(a[3], b[3])]);
  const boxOfPoints = (pts) => pts.reduce((b, p) => unionBox(b, [p[0], p[1], p[0], p[1]]), null);
  const matBox = (m, x0, y0, x1, y1) => boxOfPoints([apply(m, x0, y0), apply(m, x1, y0), apply(m, x1, y1), apply(m, x0, y1)]);

  /** A path's commands through a non-linear map: curves and lines cut into short pieces, each piece's end mapped. */
  function mapCmds(cmds, f) {
    const out = [];
    let cx = 0, cy = 0, sx = 0, sy = 0;
    const pieces = (len) => Math.max(1, Math.min(64, Math.ceil(len / 6)));
    for (const c of cmds) {
      if (c[0] === "M") { cx = sx = c[1]; cy = sy = c[2]; out.push(["M", ...f(cx, cy)]); }
      else if (c[0] === "L" || c[0] === "Z") {
        const [x, y] = c[0] === "L" ? [c[1], c[2]] : [sx, sy];
        const n = pieces(Math.hypot(x - cx, y - cy));
        for (let k = 1; k <= n; k++) out.push(["L", ...f(cx + ((x - cx) * k) / n, cy + ((y - cy) * k) / n)]);
        if (c[0] === "Z") out.push(["Z"]);
        cx = x; cy = y;
      } else if (c[0] === "C") {
        const n = pieces(Math.hypot(c[1] - cx, c[2] - cy) + Math.hypot(c[3] - c[1], c[4] - c[2]) + Math.hypot(c[5] - c[3], c[6] - c[4]));
        for (let k = 1; k <= n; k++) out.push(["L", ...f(cubicAt(cx, c[1], c[3], c[5], k / n), cubicAt(cy, c[2], c[4], c[6], k / n))]);
        cx = c[5]; cy = c[6];
      }
    }
    return out;
  }

  // ---------------------------------------------------------------- where art goes (the map from its space to the page)

  /** The identity map. A map: { A: its matrix (null when it bends), T(x, y) → [x, y] }. */
  const PLAIN = { A: IDENTITY, T: (x, y) => [x, y] };
  const thenAffine = (ctx, R) => ({ ...ctx, A: ctx.A ? multiply(ctx.A, R) : null, T: (x, y) => { const p = apply(R, x, y); return ctx.T(p[0], p[1]); } });
  const thenBend = (ctx, f) => ({ ...ctx, A: null, T: (x, y) => { const p = f(x, y); return ctx.T(p[0], p[1]); } });
  const placeCmds = (cmds, ctx) => (ctx.A ? D.transformPath(cmds, ctx.A) : mapCmds(cmds, ctx.T));
  const scaleOf = (ctx) => (ctx.A ? Math.sqrt(Math.abs(ctx.A[0] * ctx.A[3] - ctx.A[1] * ctx.A[2])) || 1 : 1);

  /** The matrix nearest the map at (x, y) (the map itself when it's a matrix). */
  function nearAffine(ctx, x, y, s) {
    if (ctx.A) return ctx.A;
    const d = s || 10;
    const p = ctx.T(x, y), px = ctx.T(x + d, y), py = ctx.T(x, y + d);
    const a = (px[0] - p[0]) / d, b = (px[1] - p[1]) / d, c = (py[0] - p[0]) / d, e = (py[1] - p[1]) / d;
    return [a, b, c, e, p[0] - a * x - c * y, p[1] - b * x - e * y];
  }

  // ---------------------------------------------------------------- the model

  /**
   * The file's top level (parsed JSON) → the viewer's model. `tail`: the bytes after the JSON (version 4 entries).
   */
  function toModel(file, tail) {
    if (!file || typeof file !== "object" || (file.format !== "vectorcraft" && file.format !== "drawcraft")) {
      throw new Error("This isn't a VectorCraft document (its format isn't \"vectorcraft\").");
    }
    const doc = file.document && typeof file.document === "object" ? file.document : null;
    if (!doc) throw new Error("This VectorCraft file has no document.");
    const notes = new Set();
    const note = (s) => notes.add(s);
    const skippedEffects = new Set();
    if (num(file.version, 0) > 6) note(`VectorCraft file version ${file.version}: newer than Crew knows, some art may look different.`);

    const symbols = new Map((Array.isArray(doc.symbols) ? doc.symbols : []).map((s) => [String(s.name), s]));
    const fileImages = file.images && typeof file.images === "object" ? file.images : {};
    const meshes = new Map(); // picture key → a mesh to draw (page space)
    const fonts = new Map();

    // ---- nodes (with absolute matrices and children objects until the tree is laid out)

    function mk(id, type, name, o) {
      return {
        id: String(id), type, name: name == null ? "" : String(name), parent: null, page: null, children: [],
        visible: true, locked: false, opacity: 1, blend: type === "group" ? "passThrough" : "normal", transform: IDENTITY.slice(),
        width: 0, height: 0, fills: [], strokes: [], stroke: null, radii: null, smoothing: 0, effects: [], clip: false,
        mask: false, maskType: "alpha", shape: null, text: null, layout: null, child: null, constraints: null, component: null,
        instance: null, bound: {}, styleRefs: {}, overrides: [], source: null, description: "",
        _abs: null, _kids: [], ...o,
      };
    }

    /** A raw node's own settings onto a model node: visibility, lock, opacity, blend mode, effects. */
    function common(n, t, ctx) {
      t.visible = n.visible !== false;
      t.locked = !!n.locked;
      t.opacity = clamp01(num(n.opacity, 1));
      if (n.blend && blendOf(n.blend) !== "normal") t.blend = blendOf(n.blend);
      const ap = n.appearance && typeof n.appearance === "object" ? n.appearance : {};
      t.effects = effectsOf(ap.effects, scaleOf(ctx));
      if (n.mask) note("Opacity masks aren't applied: the art under them shows whole.");
      return t;
    }

    function effectsOf(list, k) {
      const out = [];
      for (const e of Array.isArray(list) ? list : []) {
        if (!e || e.visible === false) continue;
        const p = e.params && typeof e.params === "object" ? e.params : {};
        const id = String(e.id || "");
        if (id === "stylize.dropShadow") {
          out.push({ type: "dropShadow", visible: true, color: hexColor(p.color || "#000000", num(p.opacity, 75) / 100), offset: [num(p.x, 7) * k, num(p.y, 7) * k],
            radius: num(p.blur, 5) * k, spread: 0, blend: blendOf(p.mode || "multiply"), showBehind: false });
        } else if (id === "stylize.outerGlow") {
          out.push({ type: "dropShadow", visible: true, color: hexColor(p.color || "#ffff00", num(p.opacity, 75) / 100), offset: [0, 0],
            radius: num(p.blur, 5) * k, spread: 0, blend: blendOf(p.mode || "screen"), showBehind: false });
        } else if (id === "stylize.innerGlow") {
          out.push({ type: "innerShadow", visible: true, color: hexColor(p.color || "#ffffff", num(p.opacity, 75) / 100), offset: [0, 0],
            radius: num(p.blur, 5) * k, spread: 0, blend: blendOf(p.mode || "screen"), showBehind: false });
        } else if (id === "blur.gaussian") {
          out.push({ type: "layerBlur", visible: true, color: { r: 0, g: 0, b: 0, a: 0 }, offset: [0, 0], radius: num(p.radius, 5) * 2 * k, spread: 0, blend: "normal", showBehind: false });
        } else if (id) {
          skippedEffects.add(id.replace(/^[a-z]+\./i, "").replace(/([a-z])([A-Z])/g, "$1 $2").replace(/^./, (c) => c.toUpperCase()));
        }
      }
      return out;
    }

    // ---- paints

    /** Gradient stops as the model's (each stop's opacity its colour's alpha; an off-centre midpoint as a stop between). */
    function stopsOf(list) {
      const s = (Array.isArray(list) ? list : []).map((x) => ({ position: clamp01(num(x.offset, 0)), color: color(x.color, num(x.opacity, 1)), mid: num(x.midpoint, 0.5) }))
        .sort((a, b) => a.position - b.position);
      const out = [];
      for (let i = 0; i < s.length; i++) {
        out.push({ position: s[i].position, color: s[i].color });
        const next = s[i + 1];
        const mid = Math.min(0.99, Math.max(0.01, Number.isFinite(s[i].mid) ? s[i].mid : 0.5));
        if (next && Math.abs(mid - 0.5) > 0.005 && next.position > s[i].position) {
          out.push({ position: s[i].position + (next.position - s[i].position) * mid, color: D.mix(s[i].color, next.color, 0.5) });
        }
      }
      return out;
    }

    /**
     * A paint (solid, gradient, pattern, none) → the model's paint, or null. g: where a gradient goes: { fit: the box
     * [x0, y0, x1, y1] it fits to in its source space, local(x, y): a source point in the node's box space, w, h }.
     */
    function paintOf(p, g, extra) {
      if (!p || typeof p !== "object" || p.type === "none") return null;
      const base = { visible: !(extra && extra.visible === false), opacity: extra ? clamp01(num(extra.opacity, 1)) : 1, blend: extra ? blendOf(extra.blend) : "normal" };
      if (p.type === "solid") return { ...base, type: "solid", color: color(p.color) };
      if (p.type === "gradient") {
        const gr = p.gradient && typeof p.gradient === "object" ? p.gradient : {};
        const kind = String(gr.kind || "Linear").toLowerCase();
        const stops = stopsOf(gr.stops);
        if (gr.spread && String(gr.spread).toLowerCase() !== "pad") note("Repeating and reflected gradients are drawn once, padded at their ends.");
        if (kind === "freeform" || kind === "contour") {
          note("Freeform and contour gradients are drawn as one colour.");
          return { ...base, type: "solid", color: stops.length ? D.stopColorAt(stops, 0.5) : { r: 0.5, g: 0.5, b: 0.5, a: 1 } };
        }
        const fit = g.fit || [0, 0, 1, 1];
        const geom = p.geom && typeof p.geom === "object" ? p.geom : null;
        const ang = (num(p.angle, 0) * Math.PI) / 180;
        const d = [Math.cos(ang), -Math.sin(ang)];
        const cx = (fit[0] + fit[2]) / 2, cy = (fit[1] + fit[3]) / 2, bw = fit[2] - fit[0], bh = fit[3] - fit[1];
        let start, end, aspect = 1;
        if (geom) {
          start = pt(geom.start) || [cx, cy];
          end = pt(geom.end) || [cx + 1, cy];
          aspect = num(geom.aspect, 1);
          if (geom.focal && kind === "radial") note("Off-centre radial gradients are drawn centred.");
        } else if (kind === "radial" || kind === "conic") {
          start = [cx, cy];
          end = [cx + d[0] * (Math.max(bw, bh) / 2), cy + d[1] * (Math.max(bw, bh) / 2)];
        } else if (kind === "diamond") {
          const w = bw / 2, h = bh / 2;
          const level = (x, y) => Math.abs(x * d[0] + y * d[1]) + Math.abs(y * d[0] - x * d[1]);
          const half = Math.max(level(w, h), level(w, -h));
          start = [cx, cy];
          end = [cx + d[0] * half, cy + d[1] * half];
        } else {
          const half = (bw * Math.abs(d[0]) + bh * Math.abs(d[1])) / 2;
          start = [cx - d[0] * half, cy - d[1] * half];
          end = [cx + d[0] * half, cy + d[1] * half];
        }
        const v = [end[0] - start[0], end[1] - start[1]];
        const across = [start[0] - v[1] * aspect, start[1] + v[0] * aspect]; // a quarter turn clockwise on the page
        const w = g.w || 1e-6, h = g.h || 1e-6;
        const box = (q) => { const l = g.local(q[0], q[1]); return [l[0] / w, l[1] / h]; };
        const type = kind === "radial" ? "radial" : kind === "conic" ? "angular" : kind === "diamond" ? "diamond" : "linear";
        return { ...base, type, stops, handles: { from: box(start), to: box(end), width: box(across) } };
      }
      if (p.type === "pattern") {
        note("Pattern fills are drawn as a grey tint.");
        return { ...base, type: "solid", color: { r: 0.5, g: 0.5, b: 0.5, a: 0.35 } };
      }
      return null;
    }

    const CAPS = { butt: "none", round: "round", square: "square" };
    const JOINS = { miter: "miter", round: "round", bevel: "bevel" };

    function strokeOf(s, k) {
      const dash = s.dash && Array.isArray(s.dash.pattern) ? s.dash.pattern.map((v) => num(v, 0) * k) : [];
      const cap = CAPS[String(s.cap || "Butt").toLowerCase()] || "none";
      if (s.start_arrow || s.end_arrow) note("Arrowheads aren't drawn.");
      if (s.profile || s.brush) note("Width profiles and brushes are drawn as plain strokes.");
      return {
        weight: num(s.width, 1) * k, align: String(s.align || "Center").toLowerCase() === "inside" ? "inside" : String(s.align || "").toLowerCase() === "outside" ? "outside" : "center",
        join: JOINS[String(s.join || "Miter").toLowerCase()] || "miter", capStart: cap, capEnd: cap, miterLimit: num(s.miter_limit, 10),
        dashes: dash, sides: null,
      };
    }
    const strokeKey = (s) => JSON.stringify([num(s.width, 1), s.cap || "", s.join || "", s.align || "", s.miter_limit == null ? 10 : s.miter_limit, s.dash || null]);

    // ---- leaves

    /** A vector node (a path, a compound path, a blend's step) from its commands in source space. */
    function shapeNodes(n, srcCmds, rule, ctx, type, defName, sfx) {
      const id = String(n.id) + sfx;
      const name = n.name || defName;
      const cmds = placeCmds(srcCmds, ctx);
      const b = cmdsBox(cmds) || [0, 0, 0, 0];
      const fit = cmdsBox(srcCmds) || [0, 0, 1, 1];
      const w = b[2] - b[0], h = b[3] - b[1];
      const local = D.transformPath(cmds, D.translate(-b[0], -b[1]));
      const winding = /odd/i.test(String(rule || "")) ? "evenodd" : "nonzero";
      const g = { fit, w, h, local: (x, y) => { const p = ctx.T(x, y); return [p[0] - b[0], p[1] - b[1]]; } };
      const items = n.appearance && Array.isArray(n.appearance.items) ? n.appearance.items : [];
      const k = scaleOf(ctx);
      const leaf = (lid, lname, its, effects) => {
        const fills = [], strokes = [];
        let stroke = null;
        for (const it of its) {
          if (it.effects && it.effects.length) note("Effects on a single fill or stroke aren't drawn.");
          const p = paintOf(it.paint, g, it);
          if (it.kind === "stroke") {
            if (p) strokes.push(p);
            if (!stroke && p && p.visible) stroke = strokeOf(it, k);
          } else if (p) fills.push(p);
        }
        if (!stroke && strokes.length) stroke = strokeOf(its.find((x) => x.kind === "stroke"), k);
        const glow = (effects || []).some((e) => e.type === "dropShadow");
        const filled = fills.some((p) => p.visible);
        const area = filled || (!hasOpen(cmds) && !glow) ? [{ path: local, winding }] : [];
        return mk(lid, type, lname, {
          transform: D.translate(b[0], b[1]), _abs: D.translate(b[0], b[1]), width: w, height: h, fills, strokes, stroke,
          shape: { kind: "vector", paths: { fills: area, stroke: local } }, effects: effects || [],
        });
      };
      // One node when the fills are under the strokes and the strokes are alike; else a group with a layer per item.
      const fi = items.map((it, i) => (it.kind === "stroke" ? -1 : i)).filter((i) => i >= 0);
      const si = items.map((it, i) => (it.kind === "stroke" ? i : -1)).filter((i) => i >= 0);
      const simple = (!fi.length || !si.length || Math.max(...fi) < Math.min(...si)) && new Set(si.map((i) => strokeKey(items[i]))).size <= 1;
      if (simple) {
        const t = leaf(id, name, items, null);
        common(n, t, ctx);
        if (t.effects.some((e) => e.type === "dropShadow") && !t.fills.some((p) => p.visible)) t.shape.paths.fills = [];
        return t;
      }
      const grp = common(n, mk(id, "group", name), ctx);
      grp._kids = items.map((it, i) => leaf(`${id}~${i}`, it.kind === "stroke" ? `Stroke ${num(it.width, 1)} pt` : "Fill", [it], null));
      return grp;
    }

    const SHAPE_TYPES = { rectangle: "rectangle", ellipse: "ellipse", polygon: "polygon", star: "star" };
    const SHAPE_NAMES = { rectangle: "<Rectangle>", ellipse: "<Ellipse>", polygon: "<Polygon>", star: "<Star>" };

    function pathNode(n, ctx, sfx) {
      const k = n.kind;
      let cmds = pathCmds(k.path);
      const live = k.live && typeof k.live === "object" ? String(k.live.shape || "").toLowerCase() : "";
      if (!cmds.length && live) cmds = liveCmds(k.live);
      const t = shapeNodes(n, cmds, k.rule, ctx, SHAPE_TYPES[live] || "vector", SHAPE_NAMES[live] || "<Path>", sfx);
      if (k.guide) t.visible = false;
      return t;
    }

    /** A live shape's outline when a file left out its path (rectangles and ellipses; others draw nothing). */
    function liveCmds(L) {
      const w = num(L.w, 0), h = num(L.h, 0), m = affine(L.xf);
      let c = null;
      if (L.shape === "rectangle") c = D.rectPath(w, h, Array.isArray(L.radii) ? L.radii : null);
      else if (L.shape === "ellipse") c = D.ellipsePath(w, h, null);
      return c ? D.transformPath(c, m) : [];
    }

    /** All a compound's (or a clip's) subpaths in source space, and its fill rule. */
    function outlineCmds(n) {
      const k = n.kind || {};
      if (k.type === "path") return pathCmds(k.path).length ? pathCmds(k.path) : (k.live ? liveCmds(k.live) : []);
      if (k.type === "compound" || k.type === "group") return (k.children || []).flatMap(outlineCmds);
      return [];
    }

    /** A text object → a text node. */
    function textNode(n, ctx, sfx) {
      const k = n.kind;
      const runs = Array.isArray(k.runs) ? k.runs : [];
      if (k.vertical) note("Vertical type is drawn horizontally.");
      const tk = k.kind && typeof k.kind === "object" ? k.kind : { kind: "point" };
      const kind = String(tk.kind || "point").toLowerCase();
      const para = k.para && typeof k.para === "object" ? k.para : {};
      const just = String(para.justify || "Left");
      const first = runs.length && runs[0].style ? runs[0].style : {};
      const size0 = num(first.size, 12);
      let chars = "";
      const styled = [];
      for (const r of runs) {
        const text = String(r && r.text != null ? r.text : "");
        const st = textStyle(r && r.style);
        styled.push({ start: chars.length, end: chars.length + text.length, style: st });
        chars += text;
      }
      const style = styled.length ? styled[0].style : textStyle({});
      const lh = style.lineHeight.value || size0 * 1.2;
      const lines = chars.split("\n");
      const estW = Math.max(1, ...lines.map((l) => [...l].length * size0 * 0.55 + Math.max(0, [...l].length - 1) * size0 * (num(first.tracking, 0) / 1000)));
      const estH = lh * lines.length;
      let xf = affine(k.xf);
      let ox = 0, oy = 0, w = estW, h = estH, alignH = "left", autoResize = "widthAndHeight";
      if (kind === "area" && tk.frame) {
        const fb = cmdsBox(pathCmds(tk.frame)) || [0, 0, estW, estH];
        ox = fb[0]; oy = fb[1]; w = fb[2] - fb[0]; h = fb[3] - fb[1];
        autoResize = "none";
        alignH = /^Justify/i.test(just) ? "justified" : /Center/i.test(just) ? "center" : /Right/i.test(just) ? "right" : "left";
      } else {
        if (kind === "onpath") {
          note("Type on a path is drawn on a straight line from the path's start.");
          const pc = tk.path ? pathCmds(tk.path) : [];
          if (pc.length) xf = multiply(xf, D.translate(pc[0][1], pc[0][2]));
        }
        alignH = /Center/i.test(just) ? "center" : /Right/i.test(just) ? "right" : "left";
        // Point type: the anchor is the first baseline's start (its middle or end for centred or right type).
        ox = alignH === "center" ? -w / 2 : alignH === "right" ? -w : 0;
        oy = -(lh / 2 + 0.36 * size0);
      }
      let m;
      if (ctx.A) m = multiply(ctx.A, multiply(xf, D.translate(ox, oy)));
      else {
        // Bent (in an envelope): the matrix taking the box's middle lines where the bend takes them, kept straight.
        const S = (x, y) => { const p = apply(xf, x, y); return ctx.T(p[0], p[1]); };
        const cx = ox + w / 2, cy = oy + h / 2;
        const L = S(ox, cy), R = S(ox + w, cy), T = S(cx, oy), B = S(cx, oy + h), C = S(cx, cy);
        const a = [(R[0] - L[0]) / w, (R[1] - L[1]) / w], c = [(B[0] - T[0]) / h, (B[1] - T[1]) / h];
        m = multiply([a[0], a[1], c[0], c[1], C[0] - a[0] * cx - c[0] * cy, C[1] - a[1] * cx - c[1] * cy], D.translate(ox, oy));
      }
      if (!ctx.A) note("Type inside an envelope is drawn straight, not bent with it.");
      const g = { fit: [ox, oy, ox + w, oy + h], w, h, local: (x, y) => [x - ox, y - oy] };
      // Each run's colour (and the node's: the first run's).
      for (let i = 0; i < styled.length; i++) {
        const st = runs[i] && runs[i].style ? runs[i].style : {};
        const p = paintOf(st.fill, g);
        styled[i].style.fills = p ? [p] : [];
      }
      const fills = styled.length ? styled[0].style.fills.slice() : [];
      let strokes = [], stroke = null;
      const sr = runs.find((r) => r && r.style && r.style.stroke && r.style.stroke.type !== "none" && num(r.style.stroke_width, 0) > 0);
      if (sr) {
        const p = paintOf(sr.style.stroke, g);
        if (p) strokes = [p];
        stroke = { weight: num(sr.style.stroke_width, 1), align: "center", join: "round", capStart: "none", capEnd: "none", miterLimit: 10, dashes: [], sides: null };
      }
      if (runs.some((r) => r && r.style && ((num(r.style.h_scale, 100) !== 100) || num(r.style.v_scale, 100) !== 100 || num(r.style.baseline_shift, 0) || num(r.style.rotation, 0)))) {
        note("Character scaling, baseline shift and rotation aren't drawn.");
      }
      const ap = n.appearance && Array.isArray(n.appearance.items) ? n.appearance.items : [];
      if (ap.some((it) => it.paint && it.paint.type !== "none")) note("Fills and strokes added to a whole type object aren't drawn (its characters' own are).");
      for (const s of styled) fonts.set(`${s.style.family}\u0000${s.style.styleName}`, { family: s.style.family, style: s.style.styleName });
      const t = mk(String(n.id) + sfx, "text", n.name || (chars.trim().slice(0, 40) || "<Type>"), {
        transform: m, _abs: m, width: w, height: h, fills, strokes, stroke,
        text: {
          // The first run's style is the base style: a single run needs no runs entry.
          characters: chars, style, runs: styled.length > 1 ? styled.filter((r) => r.end > r.start) : [], alignH, alignV: "top", autoResize,
          maxLines: null, paragraphSpacing: num(para.space_after, 0),
        },
      });
      return common(n, t, ctx);
    }

    function textStyle(s) {
      const st = s && typeof s === "object" ? s : {};
      const size = num(st.size, 12);
      return {
        family: String(st.font_family || ""), styleName: String(st.font_style || "Regular"), weight: null, size,
        lineHeight: { unit: "px", value: st.leading != null ? num(st.leading, size * 1.2) : size * 1.2 },
        letterSpacing: { unit: "percent", value: num(st.tracking, 0) / 10 },
        decoration: st.underline ? "underline" : st.strikethrough ? "strikethrough" : "none",
        textCase: st.all_caps ? "upper" : st.small_caps ? "smallCaps" : "original",
        fills: null, link: null, styleId: null,
      };
    }

    function imageNode(n, ctx, sfx) {
      const k = n.kind;
      const w = num(k.width, 1), h = num(k.height, 1), xf = affine(k.xf);
      const m = multiply(nearAffine(ctx, xf[4], xf[5], Math.max(w, h)), xf);
      const key = String(k.key || "");
      if (!fileImages[key]) note("A linked or missing image is shown as an empty box.");
      const t = mk(String(n.id) + sfx, "rectangle", n.name || "<Image>", {
        transform: m, _abs: m, width: w, height: h,
        fills: [{ type: "image", visible: true, opacity: 1, blend: "normal", image: { key: `image:${key}`, mode: "stretch", scale: 1, rotation: 0, crop: null, filters: null } }],
      });
      return common(n, t, ctx);
    }

    // ---- gradient meshes (drawn as a picture of their patches)

    function meshNode(n, ctx, sfx) {
      const k = n.kind;
      const rows = Math.max(1, num(k.rows, 1)), cols = Math.max(1, num(k.cols, 1));
      const pts = Array.isArray(k.points) ? k.points : [];
      if (pts.length !== (rows + 1) * (cols + 1)) { note("A gradient mesh with a broken grid isn't drawn."); return null; }
      const P = pts.map((q) => ctx.T(...(pt(q.p) || [0, 0])));
      const H = pts.map((q, i) => {
        const p = pt(q.p) || [0, 0];
        const hs = Array.isArray(q.handles) ? q.handles : [];
        return [0, 1, 2, 3].map((j) => { const hv = pt(hs[j]) || [0, 0]; const m = ctx.T(p[0] + hv[0], p[1] + hv[1]); return [m[0] - P[i][0], m[1] - P[i][1]]; });
      });
      const C = pts.map((q) => color(q.color, num(q.opacity, 1)));
      const grid = { rows, cols, P, H, C };
      const outline = meshOutline(grid);
      const b = cmdsBox(outline) || [0, 0, 1, 1];
      const w = Math.max(1e-6, b[2] - b[0]), h = Math.max(1e-6, b[3] - b[1]);
      const key = `mesh:${n.id}${sfx}`;
      meshes.set(key, { grid, box: [b[0], b[1], w, h] });
      const local = D.transformPath(outline, D.translate(-b[0], -b[1]));
      const t = mk(String(n.id) + sfx, "vector", n.name || "<Mesh>", {
        transform: D.translate(b[0], b[1]), _abs: D.translate(b[0], b[1]), width: w, height: h,
        fills: [{ type: "image", visible: true, opacity: 1, blend: "normal", image: { key, mode: "stretch", scale: 1, rotation: 0, crop: null, filters: null } }],
        shape: { kind: "vector", paths: { fills: [{ path: local, winding: "nonzero" }], stroke: local } },
      });
      return common(n, t, ctx);
    }

    // ---- the containers

    function kidsOf(list, ctx, sfx) {
      return (Array.isArray(list) ? list : []).map((c) => conv(c, ctx, sfx)).filter(Boolean);
    }

    /** A group's children, the first (bottom-most) one made the clip of the others when the group clips. */
    function clipped(t, list, ctx, sfx, clips) {
      const raw = Array.isArray(list) ? list : [];
      if (clips && raw.length) {
        const first = raw[0];
        const fk = first.kind || {};
        let mask;
        if (fk.type === "path" || fk.type === "compound") {
          const cmds = placeCmds(outlineCmds(first), ctx);
          const b = cmdsBox(cmds) || [0, 0, 0, 0];
          const local = D.transformPath(cmds, D.translate(-b[0], -b[1]));
          mask = mk(String(first.id) + sfx, "vector", first.name || "<Clipping Path>", {
            transform: D.translate(b[0], b[1]), _abs: D.translate(b[0], b[1]), width: b[2] - b[0], height: b[3] - b[1],
            shape: { kind: "vector", paths: { fills: [{ path: local, winding: /odd/i.test(String(fk.rule || "")) ? "evenodd" : "nonzero" }], stroke: local } },
            mask: true, maskType: "vector",
          });
        } else {
          mask = conv(first, ctx, sfx);
          if (mask) { mask.mask = true; mask.maskType = "alpha"; }
        }
        t._kids = [mask, ...kidsOf(raw.slice(1), ctx, sfx)].filter(Boolean);
        t.clipGroup = true;
      } else t._kids = kidsOf(raw, ctx, sfx);
      return t;
    }

    function conv(n, ctx, sfx) {
      if (!n || typeof n !== "object" || !n.kind || typeof n.kind !== "object") return null;
      const k = n.kind;
      const type = String(k.type || "").toLowerCase();
      const id = String(n.id) + sfx;
      switch (type) {
        case "layer": {
          const t = common(n, mk(id, "group", n.name || "Layer"), ctx);
          t.isLayer = true;
          if (k.template) t.opacity *= 0.5;
          return clipped(t, k.children, ctx, sfx, !!k.clip);
        }
        case "group": {
          const t = common(n, mk(id, "group", n.name || (k.clip ? "<Clip Group>" : "<Group>")), ctx);
          return clipped(t, k.children, ctx, sfx, !!k.clip || !!(k.children && k.children[0] && k.children[0].kind && k.children[0].kind.clipping));
        }
        case "path": return pathNode(n, ctx, sfx);
        case "compound": return shapeNodes(n, outlineCmds(n), k.rule, ctx, "vector", "<Compound Path>", sfx);
        case "text": return textNode(n, ctx, sfx);
        case "image": return imageNode(n, ctx, sfx);
        case "mesh": return meshNode(n, ctx, sfx);
        case "symbolinstance": {
          const s = symbols.get(String(k.symbol));
          if (!s || !s.art) { note("An instance of a symbol the file doesn't hold isn't drawn."); return null; }
          const t = common(n, mk(id, "group", n.name || String(k.symbol)), ctx);
          const art = conv(s.art, thenAffine(ctx, affine(k.xf)), `${sfx}~${n.id}`);
          t._kids = art ? [art] : [];
          return t;
        }
        case "blend": return blendNode(n, ctx, sfx);
        case "repeat": return repeatNode(n, ctx, sfx);
        case "envelope": return envelopeNode(n, ctx, sfx);
        case "intertwine": {
          note("Intertwined objects are drawn in their stacking order.");
          const t = common(n, mk(id, "group", n.name || "<Intertwine>"), ctx);
          t._kids = kidsOf(k.children, ctx, sfx);
          return t;
        }
        case "placeddocument": note("Placed documents aren't drawn."); return null;
        case "rulerguide": return null;
        default: note(`Objects of kind "${type}" aren't drawn.`); return null;
      }
    }

    // ---- blends: the steps between the key objects

    function blendNode(n, ctx, sfx) {
      const k = n.kind;
      const keys = Array.isArray(k.children) ? k.children : [];
      const spec = k.spec && typeof k.spec === "object" ? k.spec : {};
      if (spec.spine) note("Blends along a curved spine are drawn along a straight one.");
      if (spec.ease || spec.colorShift) note("Blend easing and colour shift aren't drawn.");
      const t = common(n, mk(String(n.id) + sfx, "group", n.name || "<Blend>"), ctx);
      const kids = [];
      for (let i = 0; i < keys.length; i++) {
        const a = conv(keys[i], ctx, sfx);
        if (a) kids.push(a);
        const b = keys[i + 1];
        if (!b) break;
        if (!blendable(keys[i], b)) { note("Some blends between unlike objects show only their key objects."); continue; }
        const count = stepCount(keys[i], b, spec.spacing);
        const steps = mk(`${n.id}${sfx}~steps${i}`, "group", `${count} steps`);
        for (let s = 1; s <= count; s++) {
          const raw = lerpNode(keys[i], b, s / (count + 1));
          raw.id = `${n.id}~${i}.${s}`;
          raw.name = `Step ${s}`;
          const st = conv(raw, ctx, sfx);
          if (st) steps._kids.push(st);
        }
        kids.push(steps);
      }
      t._kids = kids;
      return t;
    }

    const itemsOf = (n) => (n.appearance && Array.isArray(n.appearance.items) ? n.appearance.items : []);
    const shapeSig = (n) => {
      const k = n.kind || {};
      if (k.type === "path") return (k.path && k.path.subpaths || []).map((s) => `${(s.anchors || []).length}${s.closed ? "z" : ""}`).join(",");
      if (k.type === "compound") return `[${(k.children || []).map(shapeSig).join(";")}]`;
      return null;
    };
    const paintSig = (p) => (!p || p.type === "none" ? "none" : p.type === "solid" ? "solid" : p.type === "gradient" && p.gradient ? `g${p.gradient.kind}${(p.gradient.stops || []).length}` : "x");

    function blendable(a, b) {
      const sa = shapeSig(a), sb = shapeSig(b);
      if (sa == null || sa !== sb || (a.kind.type !== b.kind.type)) return false;
      const ia = itemsOf(a), ib = itemsOf(b);
      return ia.length === ib.length && ia.every((x, i) => x.kind === ib[i].kind && paintSig(x.paint) === paintSig(ib[i].paint));
    }

    const lerp = (a, b, t) => a + (b - a) * t;
    const lerpPt = (a, b, t) => (a && b ? [lerp(a[0], b[0], t), lerp(a[1], b[1], t)] : undefined);
    const lerpColor = (a, b, t) => {
      const x = color(a), y = color(b);
      return { model: "rgb", r: lerp(x.r, y.r, t), g: lerp(x.g, y.g, t), b: lerp(x.b, y.b, t) };
    };

    function lerpPaint(a, b, t) {
      if (!a || a.type === "none") return a;
      if (a.type === "solid") return { type: "solid", color: lerpColor(a.color, b.color, t) };
      if (a.type === "gradient") {
        const ga = a.gradient, gb = b.gradient;
        return {
          ...a, angle: lerp(num(a.angle, 0), num(b.angle, 0), t), geom: undefined,
          gradient: { ...ga, stops: ga.stops.map((s, i) => ({ ...s, offset: lerp(num(s.offset, 0), num(gb.stops[i].offset, 0), t), color: lerpColor(s.color, gb.stops[i].color, t), opacity: lerp(num(s.opacity, 1), num(gb.stops[i].opacity, 1), t) })) },
        };
      }
      return a;
    }

    function lerpPath(pa, pb, t) {
      return {
        subpaths: (pa.subpaths || []).map((s, i) => ({
          closed: !!s.closed,
          anchors: (s.anchors || []).map((x, j) => {
            const y = pb.subpaths[i].anchors[j];
            const px = pt(x.p), py = pt(y.p);
            return { p: lerpPt(px, py, t), in: lerpPt(pt(x.in) || px, pt(y.in) || py, t), out: lerpPt(pt(x.out) || px, pt(y.out) || py, t) };
          }),
        })),
      };
    }

    /** The raw node a blend draws at t (0–1) between keys a and b (alike, see blendable). */
    function lerpNode(a, b, t) {
      const ia = itemsOf(a), ib = itemsOf(b);
      const appearance = { items: ia.map((x, i) => ({ ...x, paint: lerpPaint(x.paint, ib[i].paint, t), width: x.width == null ? x.width : lerp(num(x.width, 1), num(ib[i].width, 1), t), opacity: lerp(num(x.opacity, 1), num(ib[i].opacity, 1), t) })) };
      const kind = a.kind.type === "compound"
        ? { type: "compound", rule: a.kind.rule, children: a.kind.children.map((c, i) => lerpNode(c, b.kind.children[i], t)) }
        : { type: "path", rule: a.kind.rule, path: lerpPath(a.kind.path, b.kind.path, t) };
      return { id: a.id, appearance, opacity: lerp(num(a.opacity, 1), num(b.opacity, 1), t), kind };
    }

    /** How many steps VectorCraft draws between two keys (Specified Steps, Specified Distance or Smooth Color). */
    function stepCount(a, b, spacing) {
      const ba = rawBox(a), bb = rawBox(b);
      if (spacing && typeof spacing === "object" && spacing.steps != null) return Math.max(1, Math.min(1000, Math.round(num(spacing.steps, 1))));
      if (spacing && typeof spacing === "object" && spacing.distance != null) {
        const len = ba && bb ? Math.hypot((ba[0] + ba[2] - bb[0] - bb[2]) / 2, (ba[1] + ba[3] - bb[1] - bb[3]) / 2) : 0;
        return Math.max(1, Math.min(1000, Math.round(len / Math.max(0.01, num(spacing.distance, 1))) - 1));
      }
      // Smooth Color: by the largest colour or opacity difference, else by the distance between the keys.
      let d = Math.abs(num(a.opacity, 1) - num(b.opacity, 1)), gradient = false;
      itemsOf(a).forEach((x, i) => {
        const y = itemsOf(b)[i];
        if (x.paint && x.paint.type === "solid") {
          const p = color(x.paint.color), q = color(y.paint.color);
          d = Math.max(d, Math.abs(p.r - q.r), Math.abs(p.g - q.g), Math.abs(p.b - q.b));
        } else if (x.paint && x.paint.type === "gradient") gradient = true;
      });
      if (!ba || !bb) return Math.max(1, Math.min(254, Math.ceil(255 * d - 0.5 - 1e-4)));
      if (d * 255 > 1e-3 && !gradient) {
        const byColor = Math.max(1, Math.min(254, Math.ceil(255 * d - 0.5 - 1e-4)));
        const reach = Math.max(Math.abs((ba[0] + ba[2] - bb[0] - bb[2]) / 2), Math.abs((ba[1] + ba[3] - bb[1] - bb[3]) / 2), ba[2] - ba[0], ba[3] - ba[1], bb[2] - bb[0], bb[3] - bb[1]);
        return Math.min(byColor, Math.max(1, Math.min(254, Math.floor(8 * reach + 0.5))));
      }
      let w = ((ba[2] - ba[0]) + (bb[2] - bb[0])) / 2, h = ((ba[3] - ba[1]) + (bb[3] - bb[1])) / 2;
      w = w > 1e-9 ? w : h > 1e-9 ? h : 1;
      h = h > 1e-9 ? h : w;
      const q = Math.max(Math.max(Math.abs(ba[0] - bb[0]), Math.abs(ba[2] - bb[2])) / w, Math.max(Math.abs(ba[1] - bb[1]), Math.abs(ba[3] - bb[3])) / h);
      return Number.isFinite(q) ? Math.max(1, Math.min(1000, Math.floor(q + 0.5) - 1)) : 1;
    }

    // ---- repeats: copy by copy

    function repeatTransforms(kind, b) {
      const box = b || [0, 0, 1, 1];
      const c0 = [(box[0] + box[2]) / 2, (box[1] + box[3]) / 2];
      const type = String(kind.type || "").toLowerCase();
      if (type === "radial") {
        const n = Math.max(1, Math.min(1000, Math.round(num(kind.instances, 1))));
        const center = pt(kind.center) || [0, 0];
        let d = [c0[0] - center[0], c0[1] - center[1]];
        if (Math.hypot(d[0], d[1]) < 1e-9) d = [0, -1];
        const len = Math.hypot(d[0], d[1]);
        const r = Math.max(0, num(kind.radius, 0));
        const pre = D.translate(center[0] + (d[0] / len) * r - c0[0], center[1] + (d[1] / len) * r - c0[1]);
        const s0 = num(kind.startAngle, 0), sweep = num(kind.endAngle, 360) - s0;
        const full = Math.abs(Math.abs(sweep) - 360) < 1e-9;
        const step = full || n === 1 ? sweep / n : sweep / (n - 1);
        const out = [];
        for (let i = 0; i < n; i++) {
          const index = kind.reverseOverlap ? n - 1 - i : i;
          const a = ((s0 + step * index) * Math.PI) / 180;
          const rot = [Math.cos(a), Math.sin(a), -Math.sin(a), Math.cos(a), 0, 0];
          out.push(multiply(D.translate(center[0], center[1]), multiply(rot, multiply(D.translate(-center[0], -center[1]), pre))));
        }
        return out;
      }
      if (type === "grid") {
        const w = Math.max(1e-3, box[2] - box[0] + num(kind.hSpacing, 0)), h = Math.max(1e-3, box[3] - box[1] + num(kind.vSpacing, 0));
        const cols = Math.max(1, Math.min(500, Math.round(num(kind.cols, 3)))), rows = Math.max(1, Math.min(500, Math.round(num(kind.rows, 3))));
        const tt = kind.gridType && typeof kind.gridType === "object" ? kind.gridType : { type: "grid" };
        const tType = String(tt.type || "grid");
        const off = num(tt.offset, 0.5);
        const frac = (v) => v - Math.floor(v);
        const out = [];
        const total = Math.min(rows * cols, 2000);
        if (rows * cols > 2000) note("Large grid repeats show their first 2000 copies.");
        for (let index = 0; index < total; index++) {
          const i = index % cols, j = Math.floor(index / cols);
          let o;
          if (tType === "brickByRow") o = [i * w + frac(j * off) * w, j * h];
          else if (tType === "brickByColumn") o = [i * w, j * h + frac(i * off) * h];
          else if (tType === "hexByColumn") o = [i * w * 0.75, j * h + (i % 2 === 1 ? h / 2 : 0)];
          else if (tType === "hexByRow") o = [i * w + (j % 2 === 1 ? w / 2 : 0), j * h * 0.75];
          else o = [i * w, j * h];
          let flip = IDENTITY;
          if (kind.flipCols && i % 2 === 1) flip = multiply(reflectAbout(c0, 90), flip);
          if (kind.flipRows && j % 2 === 1) flip = multiply(reflectAbout(c0, 0), flip);
          out.push(multiply(D.translate(o[0], o[1]), flip));
        }
        return out;
      }
      if (type === "mirror") return [IDENTITY, reflectAbout(pt(kind.center) || [0, 0], num(kind.angle, 90))];
      return null;
    }

    function reflectAbout(c, deg) {
      const t = (2 * deg * Math.PI) / 180;
      return multiply(D.translate(c[0], c[1]), multiply([Math.cos(t), Math.sin(t), Math.sin(t), -Math.cos(t), 0, 0], D.translate(-c[0], -c[1])));
    }

    function repeatNode(n, ctx, sfx) {
      const k = n.kind;
      const kind = k.kind && typeof k.kind === "object" ? k.kind : {};
      const source = Array.isArray(k.source) ? k.source : [];
      const label = { radial: "<Radial Repeat>", grid: "<Grid Repeat>", mirror: "<Mirror Repeat>" }[String(kind.type || "").toLowerCase()] || "<Repeat>";
      const t = common(n, mk(String(n.id) + sfx, "group", n.name || label), ctx);
      const box = source.reduce((b, s) => unionBox(b, rawBox(s)), null);
      const xfs = repeatTransforms(kind, box);
      if (!xfs) {
        note("Repeaters that fill a shape show their source art once.");
        t._kids = kidsOf(source, ctx, sfx);
        return t;
      }
      t._kids = xfs.map((m, i) => {
        const cs = thenAffine(ctx, m);
        const csfx = i === 0 ? sfx : `${sfx}~${n.id}.${i}`;
        if (source.length === 1) {
          const c = conv(source[0], cs, csfx);
          if (c && i > 0 && !source[0].name) c.name = `${c.name} ${i + 1}`;
          return c;
        }
        const g = mk(`${n.id}${sfx}~copy${i}`, "group", `Copy ${i + 1}`);
        g._kids = kidsOf(source, cs, csfx);
        return g;
      }).filter(Boolean);
      return t;
    }

    // ---- envelopes: warp and mesh envelopes bend their paths

    function envelopeNode(n, ctx, sfx) {
      const k = n.kind;
      const content = Array.isArray(k.content) ? k.content : [];
      const t = common(n, mk(String(n.id) + sfx, "group", n.name || "<Envelope>"), ctx);
      const src = content.reduce((b, s) => unionBox(b, rawBox(s)), null);
      const f = src ? envelopeMap(k.kind || {}, src) : null;
      if (k.frame && Array.isArray(k.frame) && affine(k.frame).some((v, i) => Math.abs(v - IDENTITY[i]) > 1e-9)) note("A turned envelope is drawn as if it were square to the page.");
      t._kids = kidsOf(content, f ? thenBend(ctx, f) : ctx, sfx);
      return t;
    }

    function envelopeMap(kind, src) {
      const type = String(kind.type || "").toLowerCase();
      const [x0, y0, x1, y1] = src;
      const w = Math.max(1e-9, x1 - x0), h = Math.max(1e-9, y1 - y0);
      if (type === "warp") {
        if (num(kind.version, 0) >= 1) note("Warp envelopes are drawn with VectorCraft's earlier warp curves (close, not exact).");
        const st = String(kind.style || "arc");
        const b = Math.max(-100, Math.min(100, num(kind.bend, 0))) / 100;
        const dh = Math.max(-100, Math.min(100, num(kind.h, 0))) / 100, dv = Math.max(-100, Math.min(100, num(kind.v, 0))) / 100;
        const cx = (x0 + x1) / 2, cy = (y0 + y1) / 2, hw = w / 2, hh = h / 2;
        const horizontal = kind.horizontal !== false;
        return (x, y) => {
          const u = (x - x0) / w, v = (y - y0) / h;
          const X = 2 * u - 1, Y = 2 * v - 1;
          let r;
          if (horizontal) r = warpPoint(st, b, dh, dv, hh / Math.max(hw, 1e-9), X, Y);
          else { const q = warpPoint(st, b, dh, dv, hw / Math.max(hh, 1e-9), Y, X); r = [q[1], q[0]]; }
          return [cx + r[0] * hw, cy + r[1] * hh];
        };
      }
      if (type === "mesh") {
        const rows = Math.max(1, num(kind.rows, 1)), cols = Math.max(1, num(kind.cols, 1));
        const P = (Array.isArray(kind.points) ? kind.points : []).map((q) => pt(q) || [0, 0]);
        if (P.length !== (rows + 1) * (cols + 1)) return null;
        const H = Array.isArray(kind.handles) && kind.handles.length === P.length
          ? kind.handles.map((hs) => [0, 1, 2, 3].map((j) => pt(hs[j]) || [0, 0]))
          : smoothHandles(rows, cols, P);
        const grid = { rows, cols, P, H };
        return (x, y) => {
          const su = ((x - x0) / w) * cols, sv = ((y - y0) / h) * rows;
          const c = Math.max(0, Math.min(cols - 1, Math.floor(su))), r = Math.max(0, Math.min(rows - 1, Math.floor(sv)));
          return coons(grid, r, c, su - c, sv - r);
        };
      }
      note("Envelopes made from a top object are drawn without their distortion.");
      return null;
    }

    // ---- raw boxes (a node's geometry in its own space: repeat sources, envelope content, blend keys)

    function rawBox(n) {
      if (!n || !n.kind) return null;
      const k = n.kind;
      switch (String(k.type || "").toLowerCase()) {
        case "path": case "compound": return cmdsBox(outlineCmds(n));
        case "text": {
          const xf = affine(k.xf);
          const runs = Array.isArray(k.runs) ? k.runs : [];
          const size = runs.length && runs[0].style ? num(runs[0].style.size, 12) : 12;
          const text = runs.map((r) => String(r.text || "")).join("");
          const lines = text.split("\n");
          const tk = k.kind || {};
          if (String(tk.kind || "") === "area" && tk.frame) { const b = cmdsBox(pathCmds(tk.frame)); return b ? matBox(xf, ...b) : null; }
          const w = Math.max(...lines.map((l) => [...l].length)) * size * 0.55;
          return matBox(xf, 0, -size, w, size * 0.25 + (lines.length - 1) * size * 1.2);
        }
        case "image": return matBox(affine(k.xf), 0, 0, num(k.width, 0), num(k.height, 0));
        case "mesh": return boxOfPoints((k.points || []).map((q) => pt(q.p) || [0, 0]));
        case "symbolinstance": {
          const s = symbols.get(String(k.symbol));
          const b = s && rawBox(s.art);
          return b ? matBox(affine(k.xf), ...b) : null;
        }
        case "repeat": {
          const src = (k.source || []).reduce((b, s) => unionBox(b, rawBox(s)), null);
          const xfs = repeatTransforms(k.kind || {}, src);
          if (!src) return null;
          return (xfs || [IDENTITY]).reduce((b, m) => unionBox(b, matBox(m, ...src)), null);
        }
        case "envelope": return (k.content || []).reduce((b, s) => unionBox(b, rawBox(s)), null);
        default: return (k.children || []).reduce((b, s) => unionBox(b, rawBox(s)), null);
      }
    }

    // ---- the page: artboards as frames, the layers' objects in the artboards they're over

    const artboards = (Array.isArray(doc.artboards) ? doc.artboards : []).map((a, i) => {
      const r = a.rect || {};
      const x0 = num(r.x0, 0), y0 = num(r.y0, 0), x1 = num(r.x1, 0), y1 = num(r.y1, 0);
      return { id: a.id != null ? a.id : i + 1, name: String(a.name || `Artboard ${i + 1}`), rect: [Math.min(x0, x1), Math.min(y0, y1), Math.max(x0, x1), Math.max(y0, y1)] };
    });

    const layers = (Array.isArray(doc.layers) ? doc.layers : []).map((l) => conv(l, PLAIN, "")).filter(Boolean);
    if (skippedEffects.size) note(`Some effects aren't drawn: ${[...skippedEffects].sort().join(", ")}.`);

    // Each node's box on the page (for which artboard it's over).
    function boxOf(t) {
      if (t._box !== undefined) return t._box;
      let b = null;
      if (t._abs && !t._kids.length) b = matBox(t._abs, 0, 0, t.width, t.height);
      for (const c of t._kids) b = unionBox(b, boxOf(c));
      t._box = b;
      return b;
    }

    function clone(t, tag) {
      const c = { ...t, id: `${t.id}@${tag}`, _kids: t._kids.map((k) => clone(k, tag)) };
      return c;
    }

    /** Which artboards an object is over, the one it's most over first (none: it stays on the page). */
    function over(b) {
      if (!b) return [];
      const hits = [];
      artboards.forEach((a, i) => {
        const ix = Math.min(b[2], a.rect[2]) - Math.max(b[0], a.rect[0]), iy = Math.min(b[3], a.rect[3]) - Math.max(b[1], a.rect[1]);
        if (ix >= 0 && iy >= 0 && (ix > 0 || iy > 0 || (b[0] === b[2] && b[1] === b[3]))) hits.push({ i, area: Math.max(ix, 1e-6) * Math.max(iy, 1e-6) });
      });
      return hits.sort((x, y) => y.area - x.area).map((h) => h.i);
    }

    /** A layer's objects split by artboard: Map(artboard index or -1 → the layer's copy holding them). */
    function split(layer) {
      const per = new Map();
      const add = (i, t) => { if (!per.has(i)) per.set(i, []); per.get(i).push(t); };
      if (layer.clipGroup) {
        const at = over(boxOf(layer));
        if (!at.length) add(-1, layer);
        at.forEach((i, j) => add(i, j ? clone(layer, artboards[i].id) : layer));
        return new Map([...per.entries()].map(([i, l]) => [i, l[0]]));
      }
      for (const c of layer._kids) {
        if (c.isLayer && !c.clipGroup) { for (const [i, sub] of split(c)) add(i, sub); continue; }
        const at = over(boxOf(c));
        if (!at.length) { add(-1, c); continue; }
        at.forEach((i, j) => add(i, j ? clone(c, artboards[i].id) : c));
      }
      const out = new Map();
      let firstDone = false;
      for (const i of [...per.keys()].sort((a, b) => (a < 0) - (b < 0) || a - b)) {
        out.set(i, { ...layer, id: firstDone ? `${layer.id}@${i < 0 ? "page" : artboards[i].id}` : layer.id, _kids: per.get(i) });
        firstDone = true;
      }
      return out;
    }

    const page = { id: "page", name: String(doc.title || "Artboards") || "Artboards", background: null, children: [], divider: false };
    const nodes = new Map();
    const frameKids = artboards.map(() => []);
    const loose = [];
    for (const l of layers) {
      for (const [i, part] of split(l)) (i < 0 ? loose : frameKids[i]).push(part);
    }

    /** The tree laid out: ids made unique, each node's matrix made relative to its parent, children by id. */
    function place(t, parent, parentAbs) {
      let id = t.id;
      for (let n = 2; nodes.has(id); n++) id = `${t.id}#${n}`;
      const abs = t._abs || parentAbs;
      const node = { ...t, id, parent: parent ? parent.id : null, page: page.id, transform: t._abs ? multiply(invert(parentAbs) || IDENTITY, t._abs) : IDENTITY.slice(), children: [] };
      delete node._abs; delete node._kids; delete node._box; delete node.isLayer; delete node.clipGroup;
      nodes.set(id, node);
      for (const c of t._kids) node.children.push(place(c, node, abs));
      return id;
    }

    artboards.forEach((a, i) => {
      const [x0, y0, x1, y1] = a.rect;
      const frame = mk(`artboard-${a.id}`, "frame", a.name, {
        _abs: D.translate(x0, y0), width: x1 - x0, height: y1 - y0, clip: true,
        fills: [{ type: "solid", visible: true, opacity: 1, blend: "normal", color: { r: 1, g: 1, b: 1, a: 1 } }],
        _kids: frameKids[i],
      });
      page.children.push(place(frame, null, IDENTITY));
    });
    for (const l of loose) page.children.push(place(l, null, IDENTITY));

    // Swatches as colour styles (Assets).
    const styles = [];
    (Array.isArray(doc.swatches) ? doc.swatches : []).forEach((s, i) => {
      if (!s || !s.paint || s.paint.type === "none" || /^\[.*\]$/.test(String(s.name || ""))) return;
      const p = paintOf(s.paint, { fit: [0, 0, 1, 1], w: 1, h: 1, local: (x, y) => [x, y] });
      if (p) styles.push({ id: `swatch-${i}`, name: String(s.name || `Swatch ${i + 1}`), type: "paint", description: "", paints: [p], text: null, effects: [] });
    });

    const imageCache = new Map();
    async function images(key) {
      const k = String(key || "");
      if (imageCache.has(k)) return imageCache.get(k);
      let out = null;
      if (k.startsWith("image:")) out = entryBytes(fileImages[k.slice(6)], tail);
      else if (meshes.has(k)) out = await meshPicture(meshes.get(k));
      imageCache.set(k, out);
      return out;
    }

    return {
      format: "vectorcraft", name: String(doc.title || ""), pages: [page], nodes, styles, variables: { collections: [], variables: [] },
      comments: [], currentPage: page.id, fonts: [...fonts.values()], warnings: [...notes], images, imageList: [],
      thumbnail: file.preview ? async () => entryBytes(file.preview, tail) : null,
    };
  }

  // ---------------------------------------------------------------- warps, meshes

  /** VectorCraft's warp map (version 0) on normalised coordinates (-1…1): bend b, distortions dh, dv. */
  function warpPoint(style, b, dh, dv, aspect, x, y) {
    const t = (y + 1) / 2, par = 1 - x * x, PI = Math.PI;
    let r;
    switch (style) {
      case "arc": {
        if (Math.abs(b) < 1e-6) { r = [x, y]; break; }
        const k = Number.isFinite(aspect) && aspect > 0 ? aspect : 1;
        const r0 = 2 / (Math.abs(b) * PI);
        const yy = (b > 0 ? y : -y) * k;
        const a = x / r0, rr = Math.max(0, r0 - yy);
        const ny = (r0 - rr * Math.cos(a)) / k;
        r = [rr * Math.sin(a), b > 0 ? ny : -ny];
        break;
      }
      case "arcLower": r = [x, y + b * par * t]; break;
      case "arcUpper": r = [x, y - b * par * (1 - t)]; break;
      case "arch": r = [x, y - b * par]; break;
      case "bulge": r = [x, y + b * par * y]; break;
      case "shellLower": r = [x * (1 - 0.5 * b * (1 - t)), y + b * par * t]; break;
      case "shellUpper": r = [x * (1 - 0.5 * b * t), y - b * par * (1 - t)]; break;
      case "flag": r = [x, y + 0.5 * b * Math.sin(PI * x)]; break;
      case "wave": r = [x + 0.1 * b * Math.sin(PI * y), y + 0.3 * b * Math.sin(2 * PI * x) * (0.5 + 0.5 * t)]; break;
      case "fish": r = [x, y * (1 + 0.5 * b * Math.sin(0.75 * PI * (x + 1)))]; break;
      case "rise": r = [x, y - b * Math.pow((x + 1) / 2, 2) * 2 + b]; break;
      case "fisheye": { const r2 = x * x + y * y; const s = r2 < 1 ? 1 + 0.5 * b * (1 - r2) : 1; r = [x * s, y * s]; break; }
      case "inflate": r = [x * (1 + 0.5 * b * (1 - y * y)), y * (1 + 0.5 * b * par)]; break;
      case "squeeze": r = [x * (1 - 0.5 * b * (1 - y * y)), y * (1 + 0.3 * b * par)]; break;
      case "twist": {
        const rad = Math.hypot(x, y);
        const a = -b * PI * 0.5 * Math.max(0, 1 - rad / Math.SQRT2);
        r = [x * Math.cos(a) - y * Math.sin(a), x * Math.sin(a) + y * Math.cos(a)];
        break;
      }
      default: r = [x, y];
    }
    if (dh) r[1] *= Math.max(0, 1 + dh * r[0] * 0.5);
    if (dv) r[0] *= Math.max(0, 1 + dv * r[1] * 0.5);
    return r;
  }

  // Mesh handles: right, left, down, up (offsets from the point).
  const H_RIGHT = 0, H_LEFT = 1, H_DOWN = 2, H_UP = 3;

  /** Catmull-Rom handles for a point grid without its own (as VectorCraft draws such a mesh envelope). */
  function smoothHandles(rows, cols, P) {
    const at = (r, c) => P[r * (cols + 1) + c];
    const tangent = (a, p, b) => (a && b ? [(b[0] - a[0]) / 2, (b[1] - a[1]) / 2] : b ? [b[0] - p[0], b[1] - p[1]] : a ? [p[0] - a[0], p[1] - a[1]] : [0, 0]);
    const out = [];
    for (let r = 0; r <= rows; r++) for (let c = 0; c <= cols; c++) {
      const p = at(r, c);
      const du = tangent(c > 0 ? at(r, c - 1) : null, p, c < cols ? at(r, c + 1) : null).map((v) => v / 3);
      const dv = tangent(r > 0 ? at(r - 1, c) : null, p, r < rows ? at(r + 1, c) : null).map((v) => v / 3);
      const h = [[0, 0], [0, 0], [0, 0], [0, 0]];
      if (c < cols) h[H_RIGHT] = du;
      if (c > 0) h[H_LEFT] = [-du[0], -du[1]];
      if (r < rows) h[H_DOWN] = dv;
      if (r > 0) h[H_UP] = [-dv[0], -dv[1]];
      out.push(h);
    }
    return out;
  }

  const idx = (g, r, c) => r * (g.cols + 1) + c;
  const add = (p, h) => [p[0] + h[0], p[1] + h[1]];
  /** The horizontal edge from (r, c) to (r, c + 1) and the vertical one from (r, c) to (r + 1, c), as cubic points. */
  const edgeU = (g, r, c) => { const a = idx(g, r, c), b = idx(g, r, c + 1); return [g.P[a], add(g.P[a], g.H[a][H_RIGHT]), add(g.P[b], g.H[b][H_LEFT]), g.P[b]]; };
  const edgeV = (g, r, c) => { const a = idx(g, r, c), b = idx(g, r + 1, c); return [g.P[a], add(g.P[a], g.H[a][H_DOWN]), add(g.P[b], g.H[b][H_UP]), g.P[b]]; };
  const bez = (e, t) => [cubicAt(e[0][0], e[1][0], e[2][0], e[3][0], t), cubicAt(e[0][1], e[1][1], e[2][1], e[3][1], t)];

  /** The Coons patch point of patch (r, c) at (u, v). */
  function coons(g, r, c, u, v) {
    const t = bez(edgeU(g, r, c), u), b = bez(edgeU(g, r + 1, c), u), l = bez(edgeV(g, r, c), v), rr = bez(edgeV(g, r, c + 1), v);
    const p00 = g.P[idx(g, r, c)], p10 = g.P[idx(g, r, c + 1)], p01 = g.P[idx(g, r + 1, c)], p11 = g.P[idx(g, r + 1, c + 1)];
    const f = (i) => (1 - v) * t[i] + v * b[i] + (1 - u) * l[i] + u * rr[i]
      - ((1 - u) * (1 - v) * p00[i] + u * (1 - v) * p10[i] + (1 - u) * v * p01[i] + u * v * p11[i]);
    return [f(0), f(1)];
  }

  /** A mesh's outline: its outer edges, clockwise from the top left. */
  function meshOutline(g) {
    const out = [["M", ...g.P[0]]];
    const fwd = (e) => out.push(["C", ...e[1], ...e[2], ...e[3]]);
    const back = (e) => out.push(["C", ...e[2], ...e[1], ...e[0]]);
    for (let c = 0; c < g.cols; c++) fwd(edgeU(g, 0, c));
    for (let r = 0; r < g.rows; r++) fwd(edgeV(g, r, g.cols));
    for (let c = g.cols - 1; c >= 0; c--) back(edgeU(g, g.rows, c));
    for (let r = g.rows - 1; r >= 0; r--) back(edgeV(g, r, 0));
    out.push(["Z"]);
    return out;
  }

  /** The bilinear colour of patch (r, c) at (u, v). */
  function meshColor(g, r, c, u, v) {
    const a = g.C[idx(g, r, c)], b = g.C[idx(g, r, c + 1)], d = g.C[idx(g, r + 1, c)], e = g.C[idx(g, r + 1, c + 1)];
    const m = (k) => (1 - u) * (1 - v) * a[k] + u * (1 - v) * b[k] + (1 - u) * v * d[k] + u * v * e[k];
    return { r: m("r"), g: m("g"), b: m("b"), a: m("a") };
  }

  /** A gradient mesh drawn as a PNG over its box (pages only: node has no canvas). */
  async function meshPicture(m) {
    const [bx, by, bw, bh] = m.box;
    const s = Math.max(0.05, Math.min(3, 2048 / Math.max(bw, bh)));
    const W = Math.max(1, Math.ceil(bw * s)), H = Math.max(1, Math.ceil(bh * s));
    let canvas;
    if (typeof OffscreenCanvas !== "undefined") canvas = new OffscreenCanvas(W, H);
    else if (typeof document !== "undefined") { canvas = document.createElement("canvas"); canvas.width = W; canvas.height = H; }
    else return null;
    const ctx = canvas.getContext("2d");
    const g = m.grid;
    const opaque = g.C.every((c) => c.a >= 0.999);
    ctx.setTransform(s, 0, 0, s, -bx * s, -by * s);
    ctx.lineJoin = "round";
    ctx.lineWidth = 1 / s;
    for (let r = 0; r < g.rows; r++) for (let c = 0; c < g.cols; c++) {
      const corner = [coons(g, r, c, 0, 0), coons(g, r, c, 1, 0), coons(g, r, c, 1, 1), coons(g, r, c, 0, 1)];
      const reach = Math.max(Math.hypot(corner[0][0] - corner[2][0], corner[0][1] - corner[2][1]), Math.hypot(corner[1][0] - corner[3][0], corner[1][1] - corner[3][1])) * s;
      const n = Math.max(4, Math.min(48, Math.ceil(reach / 6)));
      const grid = [];
      for (let j = 0; j <= n; j++) for (let i = 0; i <= n; i++) grid.push(coons(g, r, c, i / n, j / n));
      for (let j = 0; j < n; j++) for (let i = 0; i < n; i++) {
        const q = [grid[j * (n + 1) + i], grid[j * (n + 1) + i + 1], grid[(j + 1) * (n + 1) + i + 1], grid[(j + 1) * (n + 1) + i]];
        const col = D.rgba(meshColor(g, r, c, (i + 0.5) / n, (j + 0.5) / n));
        ctx.beginPath();
        ctx.moveTo(...q[0]); ctx.lineTo(...q[1]); ctx.lineTo(...q[2]); ctx.lineTo(...q[3]); ctx.closePath();
        ctx.fillStyle = col;
        ctx.fill();
        if (opaque) { ctx.strokeStyle = col; ctx.stroke(); }
      }
    }
    const blob = canvas.convertToBlob ? await canvas.convertToBlob({ type: "image/png" }) : await new Promise((res) => canvas.toBlob(res, "image/png"));
    return blob ? new Uint8Array(await blob.arrayBuffer()) : null;
  }

  // ---------------------------------------------------------------- loading

  const decoder = typeof TextDecoder !== "undefined" ? new TextDecoder("utf-8") : null;

  /**
   * A .vectorcraft file's bytes → { model, file (the parsed top level), compressed }. opts.gunzip(bytes): how to unpack
   * a compressed file (the browser's DecompressionStream, or node's zlib, when not given).
   */
  async function load(bytes, opts) {
    let b = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    const compressed = isGzip(b);
    if (compressed) b = await gunzip(b, opts);
    const { json, tail } = splitTail(b);
    let text = decoder.decode(json);
    if (text.charCodeAt(0) === 0xfeff) text = text.slice(1);
    let file;
    try {
      file = JSON.parse(text);
    } catch (err) {
      throw new Error(`This VectorCraft file isn't readable JSON (${err && err.message ? err.message : "a syntax error"}).`);
    }
    return { model: toModel(file, tail), file, compressed };
  }

  return { load, toModel, splitTail, base64, color, warpPoint, pathCmds, cmdsBox };
});
