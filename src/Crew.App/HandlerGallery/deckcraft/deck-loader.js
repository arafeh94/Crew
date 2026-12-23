// Presentations for the design viewer: DeckCraft's own files (.deckcraft: a ZIP with mimetype, presentation.json,
// media/<id> and chart-parts/<n>) and PowerPoint's (.pptx, read into the same model by deck-pptx.js). load() turns
// either into the viewer's model (_shared/design/design-core.js): one page with every slide as a frame named
// "1 · <title>", stacked top to bottom, holding the slide's background, the master's and layout's own shapes, and the
// slide's shapes, text, pictures, groups and tables. Placeholders take their place, text style and colours from the
// slide's layout and master (slide → layout → master → theme), as PowerPoint and DeckCraft draw them. Charts, SmartArt,
// media and other objects show as labelled boxes, counted in the file's notes. Nothing is written back: read-only.
// Loaded by index.html (window.CrewDeck) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) {
    module.exports = make(require("../_shared/design/design-zip.js"), require("../_shared/design/design-core.js"), require("./deck-pptx.js"));
  } else root.CrewDeck = make(root.CrewZip, root.CrewDesign, root.CrewDeckPptx);
})(typeof self !== "undefined" ? self : this, function (Zip, D, Pptx) {
  "use strict";

  /** Pixels per point (96 dpi): DeckCraft keeps points, the viewer shows pixels (1 px = 9525 EMU). */
  const PX = 96 / 72;

  // ---------------------------------------------------------------- colours

  const SLOTS = ["dk1", "lt1", "dk2", "lt2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink"];
  const DEFAULT_MAP = { bg1: "lt1", tx1: "dk1", bg2: "lt2", tx2: "dk2" };
  const PRESETS = {
    black: "000000", white: "FFFFFF", red: "FF0000", green: "008000", lime: "00FF00", blue: "0000FF", yellow: "FFFF00", cyan: "00FFFF",
    magenta: "FF00FF", gray: "808080", grey: "808080", silver: "C0C0C0", maroon: "800000", navy: "000080", olive: "808000", purple: "800080",
    teal: "008080", orange: "FFA500", pink: "FFC0CB", brown: "A52A2A", gold: "FFD700", ltGray: "D3D3D3", dkGray: "A9A9A9",
  };

  const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
  const rgb255 = (c) => ({ r: (Number(c && c.r) || 0) / 255, g: (Number(c && c.g) || 0) / 255, b: (Number(c && c.b) || 0) / 255, a: c && c.a != null ? (Number(c.a) || 0) / 255 : 1 });

  function toHsl(c) {
    const { r, g, b } = c;
    const max = Math.max(r, g, b), min = Math.min(r, g, b);
    const l = (max + min) / 2;
    if (max === min) return [0, 0, l];
    const d = max - min;
    const s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
    let h;
    if (max === r) h = (g - b) / d + (g < b ? 6 : 0);
    else if (max === g) h = (b - r) / d + 2;
    else h = (r - g) / d + 4;
    return [h * 60, s, l];
  }

  function fromHsl(h, s, l, a) {
    h = ((h % 360) + 360) % 360 / 360;
    s = clamp01(s);
    l = clamp01(l);
    if (!s) return { r: l, g: l, b: l, a };
    const q = l < 0.5 ? l * (1 + s) : l + s - l * s;
    const p = 2 * l - q;
    const f = (t) => {
      t = ((t % 1) + 1) % 1;
      if (t < 1 / 6) return p + (q - p) * 6 * t;
      if (t < 1 / 2) return q;
      if (t < 2 / 3) return p + (q - p) * (2 / 3 - t) * 6;
      return p;
    };
    return { r: f(h + 1 / 3), g: f(h), b: f(h - 1 / 3), a };
  }

  const toLin = (v) => (v <= 0.04045 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4));
  const fromLin = (v) => {
    const x = clamp01(v);
    return x <= 0.0031308 ? x * 12.92 : 1.055 * Math.pow(x, 1 / 2.4) - 0.055;
  };
  const linear = (c, f) => ({ r: fromLin(f(toLin(c.r))), g: fromLin(f(toLin(c.g))), b: fromLin(f(toLin(c.b))), a: c.a });

  /** One DrawingML colour transform (file units: percentages × 1000), as DeckCraft applies it. */
  function applyMod(c, m) {
    const v = Number(m.val) || 0;
    const pct = v / 100000;
    switch (m.op) {
      case "tint": { const k = clamp01(pct); return linear(c, (x) => x * k + (1 - k)); }
      case "shade": { const k = clamp01(pct); return linear(c, (x) => x * k); }
      case "lumMod": { const [h, s, l] = toHsl(c); return fromHsl(h, s, l * pct, c.a); }
      case "lumOff": { const [h, s, l] = toHsl(c); return fromHsl(h, s, l + pct, c.a); }
      case "satMod": { const [h, s, l] = toHsl(c); return fromHsl(h, s * pct, l, c.a); }
      case "satOff": { const [h, s, l] = toHsl(c); return fromHsl(h, s + pct, l, c.a); }
      case "hueMod": { const [h, s, l] = toHsl(c); return fromHsl(h * pct, s, l, c.a); }
      case "hueOff": { const [h, s, l] = toHsl(c); return fromHsl(h + v / 60000, s, l, c.a); }
      case "alpha": return { ...c, a: clamp01(pct) };
      case "alphaMod": return { ...c, a: clamp01(c.a * pct) };
      case "alphaOff": return { ...c, a: clamp01(c.a + pct) };
      case "comp": { const [h, s, l] = toHsl(c); return fromHsl(h + 180, s, l, c.a); }
      case "inv": return { r: 1 - c.r, g: 1 - c.g, b: 1 - c.b, a: c.a };
      case "gray": { const y = 0.299 * c.r + 0.587 * c.g + 0.114 * c.b; return { r: y, g: y, b: y, a: c.a }; }
      case "redMod": return { ...c, r: clamp01(c.r * pct) };
      case "greenMod": return { ...c, g: clamp01(c.g * pct) };
      case "blueMod": return { ...c, b: clamp01(c.b * pct) };
      default: return c;
    }
  }

  /** A ColorRef ({ base, mods }) → { r, g, b, a } (0–1), scheme slots through the colour map, phClr as `ph`. */
  function colorOf(ref, ctx, ph) {
    if (!ref || !ref.base) return { r: 0, g: 0, b: 0, a: 1 };
    const b = ref.base;
    let c;
    if (b.kind === "rgb") c = rgb255(b.rgb);
    else if (b.kind === "scheme") {
      let slot = String(b.slot || "tx1");
      if (slot === "phClr") c = ph ? { ...ph } : { r: 0, g: 0, b: 0, a: 1 };
      else {
        if (slot in DEFAULT_MAP) slot = mapSlot(ctx, slot);
        const i = SLOTS.indexOf(slot);
        const colors = ctx && ctx.theme && ctx.theme.colors && ctx.theme.colors.colors;
        c = i >= 0 && colors && colors[i] ? rgb255(colors[i]) : { r: 0, g: 0, b: 0, a: 1 };
      }
    } else if (b.kind === "system") c = rgb255(b.last);
    else if (b.kind === "preset") c = D.parseHex(PRESETS[b.name] || "000000");
    else if (b.kind === "hsl") c = fromHsl(Number(b.h) || 0, Number(b.s) || 0, Number(b.l) || 0, 1);
    else c = { r: 0, g: 0, b: 0, a: 1 };
    for (const m of Array.isArray(ref.mods) ? ref.mods : []) c = applyMod(c, m);
    return { r: clamp01(c.r), g: clamp01(c.g), b: clamp01(c.b), a: clamp01(c.a == null ? 1 : c.a) };
  }

  function mapSlot(ctx, slot) {
    const map = (ctx && ctx.colorMap) || [];
    for (const pair of map) if (Array.isArray(pair) && pair[0] === slot && pair[1]) return pair[1];
    return DEFAULT_MAP[slot] || slot;
  }

  // ---------------------------------------------------------------- inheritance (slide → layout → master → theme)

  const isTitle = (k) => k === "title" || k === "ctrTitle";
  const FOOTERS = new Set(["date", "footer", "slideNum", "header"]);

  function compatible(slide, other) {
    if (isTitle(slide)) return isTitle(other);
    if (["subTitle", "body", "obj", "chart", "table", "clipArt", "diagram", "media", "picture"].includes(slide)) return !isTitle(other) && !FOOTERS.has(other);
    return slide === other;
  }

  const phOf = (s) => (s && s.ph ? s.ph : null);

  function findPh(shapes, shape, byIdx) {
    const ph = shape.ph;
    const list = (shapes || []).filter((s) => phOf(s));
    if (byIdx && ph.idx) {
      const s = list.find((x) => x.ph.idx === ph.idx && compatible(ph.kind, x.ph.kind));
      if (s) return s;
    }
    return list.find((x) => x.ph.kind === ph.kind && (!byIdx || !ph.idx || x.ph.idx === ph.idx || isTitle(ph.kind)))
      || list.find((x) => x.ph.kind === ph.kind)
      || list.find((x) => compatible(ph.kind, x.ph.kind))
      || null;
  }

  function masterPh(master, kind) {
    const want = isTitle(kind) ? "title" : FOOTERS.has(kind) ? kind : "body";
    return (master.shapes || []).find((s) => phOf(s) && s.ph.kind === want) || null;
  }

  /** The layout and master placeholders a shape inherits from: [layout's, master's]. */
  function parents(ctx, shape) {
    if (!shape || !shape.ph) return [null, null];
    const cache = ctx.parents || (ctx.parents = new Map());
    if (cache.has(shape)) return cache.get(shape);
    let out = [null, null];
    if (ctx.owner === "slide") {
      const lp = ctx.layout ? findPh(ctx.layout.shapes, shape, true) : null;
      out = [lp, masterPh(ctx.master, lp ? lp.ph.kind : shape.ph.kind)];
    } else if (ctx.owner === "layout") out = [null, masterPh(ctx.master, shape.ph.kind)];
    cache.set(shape, out);
    return out;
  }

  /** a's missing (null / undefined) fields from b, a copy. */
  function inherit(a, b) {
    const out = { ...(a || {}) };
    for (const [k, v] of Object.entries(b || {})) if (out[k] == null && v != null) out[k] = v;
    return out;
  }

  function xfrmOf(ctx, shape) {
    if (shape.xfrm) return shape.xfrm;
    const [lp, mp] = parents(ctx, shape);
    if (lp && lp.xfrm) return lp.xfrm;
    if (mp && mp.xfrm) return mp.xfrm;
    const sz = ctx.pres.slideSize;
    return { x: sz.width * 0.1, y: sz.height * 0.1, w: sz.width * 0.8, h: sz.height * 0.2 };
  }

  const fmt = (ctx) => (ctx.theme && ctx.theme.format) || {};

  /** The fill a shape draws with and the style colour (phClr) for it: { fill, ph }. */
  function fillOf(ctx, shape) {
    const [lp, mp] = parents(ctx, shape);
    const styleFill = (s) => {
      if (!s.style || !Array.isArray(s.style.fillRef)) return null;
      const [idx, col] = s.style.fillRef;
      const ph = colorOf(col, ctx);
      let f = null;
      if (idx === 0) f = { kind: "none" };
      else if (idx >= 1001) f = (fmt(ctx).bgFills || [])[idx - 1001] || null;
      else f = (fmt(ctx).fills || [])[idx - 1] || null;
      return { fill: f || { kind: "solid", color: { base: { kind: "scheme", slot: "phClr" } } }, ph };
    };
    for (const s of [shape, lp, mp]) {
      if (!s) continue;
      if (s.fill) {
        if (s.fill.kind === "gradient" && !(s.fill.stops && s.fill.stops.length)) {
          const st = styleFill(s);
          if (st && st.fill && st.fill.kind === "gradient") return { fill: { ...s.fill, stops: st.fill.stops }, ph: st.ph };
        }
        return { fill: s.fill, ph: null };
      }
      const st = styleFill(s);
      if (st) return st;
    }
    return { fill: null, ph: null };
  }

  /** The outline: explicit values merged up to the first styled shape, whose theme line fills the rest: { line, ph }. */
  function lineOf(ctx, shape) {
    const [lp, mp] = parents(ctx, shape);
    let out = {};
    let ph = null;
    for (const s of [shape, lp, mp]) {
      if (!s) continue;
      if (s.line) out = inherit(out, s.line);
      if (s.style && Array.isArray(s.style.lineRef)) {
        const [idx, col] = s.style.lineRef;
        ph = colorOf(col, ctx);
        if (idx === 0) out = inherit(out, { fill: { kind: "none" } });
        else if ((fmt(ctx).lines || [])[idx - 1]) out = inherit(out, fmt(ctx).lines[idx - 1]);
        break;
      }
    }
    return { line: out, ph };
  }

  function effectsOf(ctx, shape) {
    const [lp, mp] = parents(ctx, shape);
    for (const s of [shape, lp, mp]) {
      if (!s) continue;
      if (s.effects) return { effects: s.effects, ph: null };
      if (s.style && Array.isArray(s.style.effectRef)) {
        const [idx, col] = s.style.effectRef;
        if (!idx) return { effects: null, ph: null };
        return { effects: (fmt(ctx).effects || [])[idx - 1] || null, ph: colorOf(col, ctx) };
      }
    }
    return { effects: null, ph: null };
  }

  const isTable = (shape) => !!(shape && shape.kind && shape.kind.type === "table");

  function bodyOf(ctx, shape) {
    const [lp, mp] = parents(ctx, shape);
    let b = { ...((shape.text && shape.text.body) || {}) };
    for (const s of [lp, mp]) if (s && s.text) b = inherit(b, s.text.body);
    return inherit(b, {
      insetL: 7.2, insetT: 3.6, insetR: 7.2, insetB: 3.6,
      anchor: !shape.ph && !shape.textBox && !isTable(shape) ? "middle" : "top",
      wrap: true, autofit: shape.textBox ? { kind: "shape" } : { kind: "none" }, vert: "horizontal", rot: 0,
    });
  }

  const levelOf = (list, level) => {
    const levels = list && Array.isArray(list.levels) ? list.levels : [];
    return levels[level] || null;
  };

  function masterListStyle(ctx, shape) {
    if (isTable(shape)) return ctx.master.otherStyle;
    const k = shape.ph ? shape.ph.kind : null;
    if (k == null) return ctx.pres.defaultTextStyle;
    if (isTitle(k)) return ctx.master.titleStyle;
    if (["body", "obj", "subTitle", "table", "chart", "diagram", "media", "picture", "clipArt"].includes(k)) return ctx.master.bodyStyle;
    return ctx.master.otherStyle;
  }

  /** The merged level style ({ para, run }) for paragraphs at `level` of a shape. */
  function levelStyle(ctx, shape, level) {
    const key = `${level}`;
    const cache = ctx.levels || (ctx.levels = new Map());
    let per = cache.get(shape);
    if (!per) { per = new Map(); cache.set(shape, per); }
    if (per.has(key)) return per.get(key);
    const [lp, mp] = isTable(shape) ? [null, null] : parents(ctx, shape);
    let out = { para: {}, run: {} };
    const add = (l) => { if (l) out = { para: inherit(out.para, l.para), run: inherit(out.run, l.run) }; };
    if (shape.text) add(levelOf(shape.text.listStyle, level));
    for (const s of [lp, mp]) if (s && s.text) add(levelOf(s.text.listStyle, level));
    const st = shape.style || (lp && lp.style);
    if (st && Array.isArray(st.fontRef)) {
      const font = st.fontRef[0] === "major" ? "+mj-lt" : st.fontRef[0] === "minor" ? "+mn-lt" : null;
      out.run = inherit(out.run, { font, fill: st.fontRef[1] ? { kind: "solid", color: st.fontRef[1] } : null });
    }
    add(levelOf(masterListStyle(ctx, shape), level));
    if (isTable(shape)) add(levelOf(ctx.pres.defaultTextStyle, level));
    out.run = inherit(out.run, { size: 18, font: "+mn-lt", bold: false, italic: false });
    out.para = inherit(out.para, { marginLeft: 0, indent: 0, align: "left" });
    per.set(key, out);
    return out;
  }

  /** A run's properties, resolved: its own, the paragraph's defaults, `extra` (a table style's), the level style. */
  function runOf(ctx, shape, para, run, extra) {
    let r = inherit(run || {}, para.defProps);
    if (extra) r = inherit(r, extra);
    r = inherit(r, levelStyle(ctx, shape, para.level || 0).run);
    if (run && run.link) {
      if (!run.fill) r.fill = { kind: "solid", color: { base: { kind: "scheme", slot: "hlink" } } };
      if (!run.underline) r.underline = "sng";
    }
    return r;
  }

  const paraOf = (ctx, shape, para) => inherit(para.props, levelStyle(ctx, shape, para.level || 0).para);

  function fontFamily(ctx, name) {
    const f = name || "+mn-lt";
    const fonts = (ctx.theme && ctx.theme.fonts) || {};
    if (/^\+mj/.test(f)) return (fonts.major && fonts.major.latin) || (fonts.minor && fonts.minor.latin) || "Calibri";
    if (/^\+mn/.test(f)) return (fonts.minor && fonts.minor.latin) || "Calibri";
    return f;
  }

  // ---------------------------------------------------------------- paints

  const solid = (color, opacity) => ({ type: "solid", visible: true, opacity: opacity == null ? 1 : opacity, blend: "normal", color });

  /** A DeckCraft Fill → the viewer's paints, placed in a w×h box (px). */
  function paintsOf(fill, ctx, ph, w, h, out) {
    if (!fill) return [];
    switch (fill.kind) {
      case "none": return [];
      case "solid": return [solid(colorOf(fill.color, ctx, ph))];
      case "gradient": {
        const stops = (fill.stops || []).map((s) => ({ position: clamp01(Number(s.pos) || 0), color: colorOf(s.color, ctx, ph) })).sort((a, b) => a.position - b.position);
        if (!stops.length) return [];
        const shape = fill.shape || { kind: "linear", angle: 0 };
        const W = w > 0 ? w : 1, H = h > 0 ? h : 1;
        if (shape.kind === "path") {
          const f = Array.isArray(shape.focus) ? shape.focus.map(Number) : [0.5, 0.5, 0.5, 0.5];
          const cx = (f[0] + (1 - f[2])) / 2, cy = (f[1] + (1 - f[3])) / 2;
          const R = Math.max(...[[0, 0], [W, 0], [0, H], [W, H]].map(([x, y]) => Math.hypot(x - cx * W, y - cy * H))) || 1;
          return [{ type: "radial", visible: true, opacity: 1, blend: "normal", stops, handles: { from: [cx, cy], to: [cx + R / W, cy], width: [cx, cy + R / H] } }];
        }
        const rad = ((Number(shape.angle) || 0) * Math.PI) / 180;
        const dx = Math.cos(rad), dy = Math.sin(rad);
        const bw = shape.scaled ? 1 : W, bh = shape.scaled ? 1 : H;
        const half = (Math.abs(bw * dx) + Math.abs(bh * dy)) / 2;
        const from = [(bw / 2 - dx * half) / bw, (bh / 2 - dy * half) / bh];
        const to = [(bw / 2 + dx * half) / bw, (bh / 2 + dy * half) / bh];
        return [{ type: "linear", visible: true, opacity: 1, blend: "normal", stops, handles: { from, to, width: [0, 0] } }];
      }
      case "picture": {
        const key = mediaKey(ctx, fill.media);
        if (!key) {
          if (out) out.missing++;
          return [solid({ ...colorOf({ base: { kind: "scheme", slot: "tx1" } }, ctx), a: 0.08 })];
        }
        const crop = Array.isArray(fill.crop) ? fill.crop.map((v) => Number(v) || 0) : [0, 0, 0, 0];
        const mode = fill.mode || { kind: "stretch" };
        const image = { key, mode: "stretch", scale: 1, rotation: 0 };
        if (mode.kind === "tile") { image.mode = "tile"; image.scale = (Number(mode.sx) || 1) * PX * 0.75; }
        else if (crop.some((v) => v)) {
          image.mode = "crop";
          image.transform = [1 - crop[0] - crop[2] || 1, 0, 0, 1 - crop[1] - crop[3] || 1, crop[0], crop[1]];
        }
        if (out && /\.(emf|wmf|tiff?)$/i.test(key)) out.unsupportedImages++;
        if (out) out.imageKeys.add(key);
        return [{ type: "image", visible: true, opacity: fill.alpha == null ? 1 : clamp01(Number(fill.alpha)), blend: "normal", image }];
      }
      case "pattern": {
        const fg = colorOf(fill.fg, ctx, ph), bg = colorOf(fill.bg || { base: { kind: "scheme", slot: "bg1" } }, ctx, ph);
        const m = /pct(\d+)/.exec(String(fill.preset || ""));
        return [solid(D.mix(bg, fg, m ? Number(m[1]) / 100 : 0.5))];
      }
      case "group": return ctx.groupFill ? paintsOf(ctx.groupFill.fill, ctx, ctx.groupFill.ph, w, h, out) : [];
      default: return [];
    }
  }

  /** The ZIP entry holding a picture: a .pptx names its part; a .deckcraft its media id (media/<id>). */
  function mediaKey(ctx, media) {
    if (media == null || media === "") return null;
    const key = typeof media === "number" || /^\d+$/.test(String(media)) ? `media/${media}` : String(media);
    return ctx.hasEntry(key) ? key : null;
  }

  const DASHES = {
    solid: null, dot: [1, 1], sysDot: [1, 1], dash: [4, 3], sysDash: [3, 1], lgDash: [8, 3], dashDot: [4, 3, 1, 3], sysDashDot: [3, 1, 1, 1],
    lgDashDot: [8, 3, 1, 3], lgDashDotDot: [8, 3, 1, 3, 1, 3], sysDashDotDot: [3, 1, 1, 1, 1, 1],
  };

  /** A resolved Line → { strokes, stroke } (none when it has no visible fill). */
  function strokeOf(line, ph, ctx, w, h, out) {
    if (!line || !line.fill || line.fill.kind === "none") return { strokes: [], stroke: null };
    const strokes = paintsOf(line.fill, ctx, ph, w, h, out);
    if (!strokes.length) return { strokes: [], stroke: null };
    const weight = Math.max(0.25, (line.width == null ? 0.75 : Number(line.width) || 0) * PX);
    let dashes = [];
    if (line.dash && line.dash.kind === "preset" && DASHES[line.dash.name]) dashes = DASHES[line.dash.name].map((d) => d * weight);
    else if (line.dash && line.dash.kind === "custom" && Array.isArray(line.dash.pattern)) dashes = line.dash.pattern.flatMap((p) => [Number(p[0]) * weight, Number(p[1]) * weight]);
    const cap = line.cap === "round" ? "round" : line.cap === "square" ? "square" : "none";
    return {
      strokes,
      stroke: { weight, align: "center", join: line.join === "bevel" ? "bevel" : line.join === "miter" ? "miter" : "round", capStart: cap, capEnd: cap, miterLimit: 4, dashes, sides: null },
    };
  }

  function effectList(effects, ph, ctx) {
    const out = [];
    if (!effects) return out;
    for (const [k, type] of [["outerShadow", "dropShadow"], ["innerShadow", "innerShadow"]]) {
      const s = effects[k];
      if (!s) continue;
      const dir = ((Number(s.dir) || 0) * Math.PI) / 180;
      const dist = (Number(s.dist) || 0) * PX;
      out.push({ type, visible: true, color: colorOf(s.color, ctx, ph), offset: [dist * Math.cos(dir), dist * Math.sin(dir)], radius: (Number(s.blur) || 0) * PX, spread: 0, blend: "normal", showBehind: false });
    }
    return out;
  }

  // ---------------------------------------------------------------- geometry

  const LINES = new Set(["line", "straightConnector1", "bentConnector2", "bentConnector3", "bentConnector4", "bentConnector5",
    "curvedConnector2", "curvedConnector3", "curvedConnector4", "curvedConnector5", "arc"]);
  const RECTS = new Set(["rect", "flowChartProcess", "flowChartPredefinedProcess", "flowChartInternalStorage", "textNoShape", "actionButtonBlank"]);

  const poly = (pts) => [...pts.map((p, i) => [i ? "L" : "M", p[0], p[1]]), ["Z"]];

  /**
   * A preset shape in a w×h box: { kind: "rect", radii } · { kind: "ellipse", arc } · { kind: "path", fill, stroke, open }
   * (stroke open for lines) · null when it isn't one drawn here (a rectangle then, counted).
   */
  function preset(name, w, h, adjList) {
    const adj = (i, d) => {
      const v = Array.isArray(adjList) ? Number(adjList[i]) : NaN;
      return Number.isFinite(v) ? v : d;
    };
    const ss = Math.min(w, h);
    if (RECTS.has(name)) return { kind: "rect", radii: null };
    switch (name) {
      case "roundRect": case "flowChartAlternateProcess": {
        const r = (ss * adj(0, 16667)) / 100000;
        return { kind: "rect", radii: [r, r, r, r] };
      }
      case "round2SameRect": {
        const r = (ss * adj(0, 16667)) / 100000, r2 = (ss * adj(1, 0)) / 100000;
        return { kind: "rect", radii: [r, r, r2, r2] };
      }
      case "round1Rect": { const r = (ss * adj(0, 16667)) / 100000; return { kind: "rect", radii: [0, r, 0, 0] }; }
      case "round2DiagRect": { const r = (ss * adj(0, 16667)) / 100000, r2 = (ss * adj(1, 0)) / 100000; return { kind: "rect", radii: [r, r2, r, r2] }; }
      case "flowChartTerminator": return { kind: "rect", radii: [ss / 2, ss / 2, ss / 2, ss / 2] };
      case "ellipse": case "flowChartConnector": case "circle": return { kind: "ellipse" };
      case "donut": {
        const t = (ss * adj(0, 25000)) / 100000;
        return { kind: "ellipse", arc: { start: 0, sweep: Math.PI * 2, inner: Math.max(0, 1 - (2 * t) / (ss || 1)) } };
      }
      case "pie": {
        const a1 = (adj(0, 0) / 60000) * (Math.PI / 180), a2 = (adj(1, 16200000) / 60000) * (Math.PI / 180);
        let sweep = a2 - a1;
        if (sweep <= 0) sweep += Math.PI * 2;
        return { kind: "ellipse", arc: { start: a1, sweep, inner: 0 } };
      }
      case "triangle": case "flowChartExtract": { const x = (w * adj(0, 50000)) / 100000; return { kind: "path", fill: poly([[x, 0], [w, h], [0, h]]) }; }
      case "flowChartMerge": return { kind: "path", fill: poly([[0, 0], [w, 0], [w / 2, h]]) };
      case "rtTriangle": return { kind: "path", fill: poly([[0, 0], [0, h], [w, h]]) };
      case "diamond": case "flowChartDecision": return { kind: "path", fill: poly([[w / 2, 0], [w, h / 2], [w / 2, h], [0, h / 2]]) };
      case "parallelogram": case "flowChartInputOutput": {
        const x = name === "parallelogram" ? (ss * adj(0, 25000)) / 100000 : w / 5;
        return { kind: "path", fill: poly([[x, 0], [w, 0], [w - x, h], [0, h]]) };
      }
      case "trapezoid": { const x = (ss * adj(0, 25000)) / 100000; return { kind: "path", fill: poly([[0, h], [x, 0], [w - x, 0], [w, h]]) }; }
      case "pentagon": return { kind: "path", fill: poly([[w / 2, 0], [w, h * 0.382], [w * 0.809, h], [w * 0.191, h], [0, h * 0.382]]) };
      case "hexagon": { const x = (ss * adj(0, 25000)) / 100000; return { kind: "path", fill: poly([[x, 0], [w - x, 0], [w, h / 2], [w - x, h], [x, h], [0, h / 2]]) }; }
      case "octagon": { const x = (ss * adj(0, 29289)) / 100000; return { kind: "path", fill: poly([[x, 0], [w - x, 0], [w, x], [w, h - x], [w - x, h], [x, h], [0, h - x], [0, x]]) }; }
      case "homePlate": { const x = w - (ss * adj(0, 50000)) / 100000; return { kind: "path", fill: poly([[0, 0], [x, 0], [w, h / 2], [x, h], [0, h]]) }; }
      case "chevron": { const x = (ss * adj(0, 50000)) / 100000; return { kind: "path", fill: poly([[0, 0], [w - x, 0], [w, h / 2], [w - x, h], [0, h], [x, h / 2]]) }; }
      case "plus": case "flowChartSummingJunction": {
        if (name !== "plus") return { kind: "ellipse" };
        const x = (ss * adj(0, 25000)) / 100000;
        return { kind: "path", fill: poly([[x, 0], [w - x, 0], [w - x, x], [w, x], [w, h - x], [w - x, h - x], [w - x, h], [x, h], [x, h - x], [0, h - x], [0, x], [x, x]]) };
      }
      case "frame": {
        const t = (ss * adj(0, 12500)) / 100000;
        return { kind: "path", fill: [...poly([[0, 0], [w, 0], [w, h], [0, h]]), ...poly([[t, t], [t, h - t], [w - t, h - t], [w - t, t]])], winding: "evenodd" };
      }
      case "rightArrow": case "leftArrow": case "upArrow": case "downArrow": return { kind: "path", fill: arrow(name, w, h, adj(0, 50000), adj(1, 50000)) };
      case "leftRightArrow": {
        const a1 = adj(0, 50000), x = (ss * adj(1, 50000)) / 100000;
        const y1 = h / 2 - (h * a1) / 200000, y2 = h / 2 + (h * a1) / 200000;
        return { kind: "path", fill: poly([[0, h / 2], [x, 0], [x, y1], [w - x, y1], [w - x, 0], [w, h / 2], [w - x, h], [w - x, y2], [x, y2], [x, h]]) };
      }
      case "star4": case "star5": case "star6": case "star7": case "star8": case "star10": case "star12": case "star16": case "star24": case "star32": {
        const count = Number(name.slice(4));
        const DEF = { 4: 12500, 5: 19098, 6: 28868, 7: 34601, 8: 37500, 10: 42533, 12: 37500, 16: 37500, 24: 37500, 32: 37500 };
        return { kind: "path", fill: D.starPath(w, h, count, adj(0, DEF[count]) / 50000) };
      }
      case "line": case "straightConnector1": return { kind: "path", stroke: [["M", 0, 0], ["L", w, h]], open: true };
      case "bentConnector2": return { kind: "path", stroke: [["M", 0, 0], ["L", w, 0], ["L", w, h]], open: true };
      case "bentConnector3": case "bentConnector4": case "bentConnector5": {
        const x = (w * adj(0, 50000)) / 100000;
        return { kind: "path", stroke: [["M", 0, 0], ["L", x, 0], ["L", x, h], ["L", w, h]], open: true };
      }
      case "curvedConnector2": return { kind: "path", stroke: [["M", 0, 0], ["C", w / 2, 0, w, h / 2, w, h]], open: true };
      case "curvedConnector3": case "curvedConnector4": case "curvedConnector5": {
        const x = (w * adj(0, 50000)) / 100000;
        return { kind: "path", stroke: [["M", 0, 0], ["C", x, 0, x, h / 2, x, h / 2], ["C", x, h / 2, x, h, w, h]], open: true };
      }
      case "arc": {
        const a1 = (adj(0, 16200000) / 60000) * (Math.PI / 180), a2 = (adj(1, 0) / 60000) * (Math.PI / 180);
        let sweep = a2 - a1;
        if (sweep <= 0) sweep += Math.PI * 2;
        const cx = w / 2, cy = h / 2;
        return { kind: "path", stroke: [["M", cx + (w / 2) * Math.cos(a1), cy + (h / 2) * Math.sin(a1)], ...D.ellipsePath(w, h, { start: a1, sweep, inner: 0 }).slice(1, -2)], open: true };
      }
      default: return null;
    }
  }

  function arrow(name, w, h, a1, a2) {
    // Drawn pointing right in a box of the arrow's length × width, then turned.
    const horizontal = name === "rightArrow" || name === "leftArrow";
    const L = horizontal ? w : h, T = horizontal ? h : w;
    const ss = Math.min(w, h);
    const x = L - (ss * a2) / 100000;
    const y1 = T / 2 - (T * a1) / 200000, y2 = T / 2 + (T * a1) / 200000;
    const pts = [[0, y1], [x, y1], [x, 0], [L, T / 2], [x, T], [x, y2], [0, y2]];
    const map = {
      rightArrow: ([u, v]) => [u, v], leftArrow: ([u, v]) => [w - u, v],
      downArrow: ([u, v]) => [v, u], upArrow: ([u, v]) => [v, h - u],
    }[name];
    return poly(pts.map(map));
  }

  /** A custom geometry (DeckCraft's paths with SVG data, or the .pptx's commands) in a w×h box: { fills, stroke }. */
  function customPaths(geom, w, h) {
    const fills = [];
    const stroke = [];
    for (const p of geom.paths || []) {
      const pw = Number(p.w) || 0, ph = Number(p.h) || 0;
      const sx = pw > 0 ? w / pw : 1, sy = ph > 0 ? h / ph : 1;
      let cmds;
      if (Array.isArray(p.cmds)) cmds = pathOfCommands(p.cmds, sx, sy);
      else cmds = D.transformPath(D.parseSvgPath(p.d || ""), [sx, 0, 0, sy, 0, 0]);
      if (!cmds.length) continue;
      if (p.fill !== "none") fills.push({ path: cmds, winding: "evenodd" });
      if (p.stroke !== false) stroke.push(...cmds);
    }
    return { fills, stroke };
  }

  /** The .pptx's path commands (arcTo included) scaled into the box. */
  function pathOfCommands(cmds, sx, sy) {
    const out = [];
    let x = 0, y = 0, sx0 = 0, sy0 = 0;
    for (const c of cmds) {
      if (c[0] === "M") { x = c[1] * sx; y = c[2] * sy; sx0 = x; sy0 = y; out.push(["M", x, y]); }
      else if (c[0] === "L") { x = c[1] * sx; y = c[2] * sy; out.push(["L", x, y]); }
      else if (c[0] === "C") { out.push(["C", c[1] * sx, c[2] * sy, c[3] * sx, c[4] * sy, c[5] * sx, c[6] * sy]); x = c[5] * sx; y = c[6] * sy; }
      else if (c[0] === "Q") { out.push(["Q", c[1] * sx, c[2] * sy, c[3] * sx, c[4] * sy]); x = c[3] * sx; y = c[4] * sy; }
      else if (c[0] === "A") {
        const rx = c[1] * sx, ry = c[2] * sy;
        const st = (c[3] * Math.PI) / 180, sw = (c[4] * Math.PI) / 180;
        const cx = x - rx * Math.cos(st), cy = y - ry * Math.sin(st);
        if (!out.length) out.push(["M", x, y]);
        out.push(...arcCurves(cx, cy, rx, ry, st, st + sw));
        x = cx + rx * Math.cos(st + sw); y = cy + ry * Math.sin(st + sw);
      } else if (c[0] === "Z") { out.push(["Z"]); x = sx0; y = sy0; }
    }
    return out;
  }

  /** An elliptical arc as cubic segments, angles in radians clockwise from +x (design-core keeps its own private). */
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

  const ARROW_SIZE = { sm: 2, med: 3, lg: 5 };

  /** Arrowheads at a line's ends, as filled triangles (and circles, diamonds) in its own space. */
  function arrowheads(path, line, weight) {
    const out = [];
    if (!path.length || !line) return out;
    const pts = [];
    for (const c of path) if (c[0] !== "Z") pts.push([c[c.length - 2], c[c.length - 1], c]);
    if (pts.length < 2) return out;
    const end = (tip, from, spec) => {
      if (!spec || !spec.kind || spec.kind === "none") return;
      const len = Math.max(2, ARROW_SIZE[spec.len] || 3) * weight, wid = Math.max(2, ARROW_SIZE[spec.w] || 3) * weight;
      let dx = tip[0] - from[0], dy = tip[1] - from[1];
      const d = Math.hypot(dx, dy) || 1;
      dx /= d; dy /= d;
      const nx = -dy, ny = dx;
      const bx = tip[0] - dx * len, by = tip[1] - dy * len;
      if (spec.kind === "oval") out.push({ path: D.transformPath(D.ellipsePath(len, wid), [dx, dy, nx, ny, tip[0] - dx * len - nx * wid / 2, tip[1] - dy * len - ny * wid / 2]), winding: "nonzero" });
      else if (spec.kind === "diamond") out.push({ path: poly([[tip[0], tip[1]], [bx + dx * len / 2 + nx * wid / 2, by + dy * len / 2 + ny * wid / 2], [bx, by], [bx + dx * len / 2 - nx * wid / 2, by + dy * len / 2 - ny * wid / 2]]), winding: "nonzero" });
      else out.push({ path: poly([[tip[0], tip[1]], [bx + nx * wid / 2, by + ny * wid / 2], [spec.kind === "stealth" ? bx + dx * len * 0.3 : bx, spec.kind === "stealth" ? by + dy * len * 0.3 : by], [bx - nx * wid / 2, by - ny * wid / 2]]), winding: "nonzero" });
    };
    // The direction at each end: towards the nearest different point (a curve's control point).
    const first = pts[0], second = path[1] && path[1][0] === "C" ? [path[1][1], path[1][2]] : pts[1];
    const last = pts[pts.length - 1];
    const lc = last[2];
    const before = lc[0] === "C" ? [lc[3], lc[4]] : pts[pts.length - 2];
    end([first[0], first[1]], second, line.head);
    end([last[0], last[1]], before, line.tail);
    return out;
  }

  // ---------------------------------------------------------------- building the model

  function Builder(pres, hasEntry) {
    const nodes = new Map();
    const out = { missing: 0, unknownShapes: new Set(), placeholders: new Map(), unsupportedImages: 0, imageKeys: new Set(), vertical: 0, approxTables: 0 };
    let seq = 0;
    const nextId = () => `n${++seq}`;

    function node(o) {
      const n = {
        id: o.id || nextId(), type: o.type || "rectangle", name: o.name == null ? "" : String(o.name), parent: o.parent == null ? null : o.parent,
        page: "slides", children: [], visible: o.visible !== false, locked: false, opacity: o.opacity == null ? 1 : o.opacity, blend: o.blend || "normal",
        transform: o.transform || [1, 0, 0, 1, 0, 0], width: Math.max(0, o.width || 0), height: Math.max(0, o.height || 0),
        fills: o.fills || [], strokes: o.strokes || [], stroke: o.stroke || null, radii: o.radii || null, smoothing: 0, effects: o.effects || [],
        clip: !!o.clip, mask: false, maskType: "alpha", shape: o.shape || null, geometry: null, text: o.text || null, layout: null, child: null,
        constraints: null, component: null, instance: null, bound: {}, styleRefs: {}, overrides: [], source: null, description: o.description || "",
      };
      nodes.set(n.id, n);
      if (n.parent != null && nodes.has(n.parent)) nodes.get(n.parent).children.push(n.id);
      return n;
    }

    /** SVG's matrix of a box placed at (x, y), w×h, turned `rot` degrees clockwise about its centre, flipped. */
    function placement(x, y, w, h, rot, flipH, flipV) {
      const r = ((Number(rot) || 0) * Math.PI) / 180;
      const c = Math.cos(r), s = Math.sin(r);
      const fx = flipH ? -1 : 1, fy = flipV ? -1 : 1;
      let m = D.translate(x + w / 2, y + h / 2);
      m = D.multiply(m, [c, s, -s, c, 0, 0]);
      m = D.multiply(m, D.scale(fx, fy));
      return D.multiply(m, D.translate(-w / 2, -h / 2));
    }

    // ------------------------------------------------ text

    /** One line, at most 40 characters, for a text layer's name. */
    const short = (s) => {
      const t = String(s || "").replace(/\s+/g, " ").trim();
      return Array.from(t).length > 40 ? Array.from(t).slice(0, 39).join("") + "…" : t;
    };

    const ROMAN = [[1000, "m"], [900, "cm"], [500, "d"], [400, "cd"], [100, "c"], [90, "xc"], [50, "l"], [40, "xl"], [10, "x"], [9, "ix"], [5, "v"], [4, "iv"], [1, "i"]];
    function autoNumber(scheme, n) {
      const s = String(scheme || "arabicPeriod");
      let v;
      if (/^alphaL/.test(s)) v = String.fromCharCode(97 + ((n - 1) % 26));
      else if (/^alphaU/.test(s)) v = String.fromCharCode(65 + ((n - 1) % 26));
      else if (/^roman/.test(s)) {
        let k = n; v = "";
        for (const [x, r] of ROMAN) while (k >= x) { v += r; k -= x; }
        if (/^romanU/.test(s)) v = v.toUpperCase();
      } else v = String(n);
      if (/ParenBoth$/.test(s)) return `(${v})`;
      if (/ParenR$/.test(s)) return `${v})`;
      if (/Plain$/.test(s)) return v;
      return `${v}.`;
    }

    /**
     * A text body → the viewer's text ({ characters, style, runs, … }) and the name of its layer; null when it has no
     * text. `extra`: run defaults a table style adds; `fit`: the body's autofit scale.
     */
    function textOf(ctx, shape, tb, body, opts) {
      const paras = (tb && Array.isArray(tb.paragraphs)) ? tb.paragraphs : [];
      if (!paras.some((p) => (p.runs || []).some((r) => (r.text || "").trim() || (r.kind && r.kind.kind === "field")))) return null;
      const fit = body.autofit && body.autofit.kind === "shrink" ? body.autofit : null;
      const scale = fit && Number(fit.font_scale ?? fit.fontScale) > 0 ? Number(fit.font_scale ?? fit.fontScale) : 1;
      const reduce = fit ? Number(fit.line_reduction ?? fit.lineReduction) || 0 : 0;
      let chars = "";
      const runs = [];
      let first = null, firstPara = null, firstAlign = null;
      const counters = [];
      let spacing = null;

      const styleOf = (r, P) => {
        const size = Math.max(1, (Number(r.size) || 18) * scale) * PX;
        const bold = !!r.bold, italic = !!r.italic;
        let lineHeight = { unit: "auto", value: null };
        const ls = P.lineSpacing;
        if (ls && ls.kind === "pct") lineHeight = { unit: "percent", value: Math.max(0.1, (Number(ls.v) || 1) - reduce) * 120 };
        else if (ls && ls.kind === "pts") lineHeight = { unit: "px", value: (Number(ls.v) || 0) * PX };
        else if (reduce) lineHeight = { unit: "percent", value: (1 - reduce) * 120 };
        let fills = [];
        let color = null;
        if (r.fill) {
          const p = paintsOf(r.fill, ctx, null, 1, 1, out);
          const s = p.find((x) => x.type === "solid") || (p[0] && p[0].stops ? solid(p[0].stops[0].color) : null);
          color = s ? s.color : { r: 0, g: 0, b: 0, a: 0 };
        } else color = colorOf({ base: { kind: "scheme", slot: "tx1" } }, ctx);
        fills = [solid(color)];
        const styleName = bold && italic ? "Bold Italic" : bold ? "Bold" : italic ? "Italic" : "Regular";
        return {
          family: fontFamily(ctx, r.font), styleName, weight: null, size,
          lineHeight, letterSpacing: { unit: "px", value: (Number(r.spacing) || 0) * PX },
          decoration: r.strike === "single" || r.strike === "double" ? "strikethrough" : r.underline && r.underline !== "none" ? "underline" : "none",
          textCase: r.caps === "all" ? "upper" : r.caps === "small" ? "smallCaps" : "original",
          fills, link: null, styleId: null,
        };
      };
      const add = (text, style) => {
        if (!text) return;
        const start = chars.length;
        chars += text;
        const last = runs[runs.length - 1];
        if (last && last.style === style && last.end === start) last.end = chars.length;
        else runs.push({ start, end: chars.length, style });
      };
      const pad = (ptAmount, size) => (ptAmount > 0 ? "\u00a0".repeat(Math.max(0, Math.round((ptAmount * PX) / (size * 0.26)))) : "");

      paras.forEach((p, pi) => {
        const P = paraOf(ctx, shape, p);
        const R = (run) => runOf(ctx, shape, p, run, opts && opts.extra);
        const endStyle = styleOf(R(p.endProps || {}), P);
        const visible = (p.runs || []).filter((r) => (r.kind && r.kind.kind === "break") || r.text || (r.kind && r.kind.kind === "field"));
        const lvl = Math.max(0, Math.min(8, p.level || 0));
        // Bullets and indents, as text: spaces to the bullet's place, the bullet, spaces to the text.
        if (visible.length) {
          const firstStyle = styleOf(R(visible[0].props || {}), P);
          const marL = Number(P.marginLeft) || 0, ind = Number(P.indent) || 0;
          const b = P.bullet;
          if (b && (b.kind === "char" || b.kind === "autoNum")) {
            for (let k = lvl + 1; k < counters.length; k++) counters[k] = 0;
            counters[lvl] = b.kind === "autoNum" ? (counters[lvl] || (Number(b.startAt) || 1) - 1) + 1 : 0;
            const mark = b.kind === "char" ? b.char || "•" : autoNumber(b.scheme, counters[lvl]);
            let bstyle = firstStyle;
            if (P.bulletColor) bstyle = { ...bstyle, fills: [solid(colorOf(P.bulletColor, ctx))] };
            if (P.bulletSize) bstyle = { ...bstyle, size: firstStyle.size * Number(P.bulletSize) };
            add(pad(marL + ind, firstStyle.size), firstStyle);
            add(mark, bstyle);
            add(pad(Math.max(0, -ind), firstStyle.size) || "\u00a0", firstStyle);
          } else {
            counters.length = 0;
            add(pad(marL + ind, firstStyle.size), firstStyle);
          }
        }
        for (const run of p.runs || []) {
          const kind = run.kind && run.kind.kind;
          const st = styleOf(R(run.props || {}), P);
          if (!first && (run.text || "").trim()) { first = st; firstPara = P; }
          if (kind === "break") add("\n", st);
          else if (kind === "field" && /slidenum/i.test(run.kind.field || "")) add(String(opts && opts.slideNo != null ? opts.slideNo : run.text || ""), st);
          else add(String(run.text || "").replace(/[\r\n\v]+/g, "\n"), st);
        }
        if (visible.length && firstAlign == null) firstAlign = P.align;
        if (pi > 0 && spacing == null && visible.length) {
          const prev = paraOf(ctx, shape, paras[pi - 1]);
          const sz = (endStyle.size / PX) || 18;
          const v = (s) => (!s ? 0 : s.kind === "pts" ? Number(s.v) || 0 : (Number(s.v) || 0) * sz * 1.2);
          spacing = (v(prev.spaceAfter) + v(P.spaceBefore)) * PX;
        }
        if (pi < paras.length - 1) add("\n", endStyle);
        else if (!runs.length) add(" ", endStyle);
      });
      if (!chars.trim()) return null;
      const base = first || runs[0].style;
      const ALIGN = { left: "left", center: "center", right: "right", justify: "justified", distributed: "justified" };
      const VALIGN = { top: "top", middle: "center", bottom: "bottom", justified: "center", distributed: "center" };
      return {
        name: short(chars),
        fills: base.fills,
        text: {
          characters: chars,
          style: { ...base },
          runs: runs.map((r) => ({ start: r.start, end: r.end, style: r.style })),
          alignH: ALIGN[firstAlign || (firstPara && firstPara.align)] || "left",
          alignV: VALIGN[opts && opts.anchor ? opts.anchor : body.anchor] || "top",
          autoResize: body.wrap === false ? "widthAndHeight" : "height",
          maxLines: null,
          paragraphSpacing: Math.max(0, spacing || 0),
        },
      };
    }

    /** A text layer in a box (px, in the parent's space): the box's place and turn, its insets inside. */
    function textNode(parent, t, box, ins, vert, rot) {
      const w = Math.max(1, box.w - ins[0] - ins[1]), h = Math.max(1, box.h - ins[2] - ins[3]);
      let m = placement(box.x, box.y, box.w, box.h, rot, false, false);
      let tw = w, th = h;
      const turn = vert === "vertical" || vert === "eaVertical" ? 90 : vert === "vertical270" ? 270 : 0;
      if (turn) {
        out.vertical++;
        tw = h; th = w;
        const a = (turn * Math.PI) / 180;
        m = D.multiply(m, D.translate(ins[0] + w / 2, ins[2] + h / 2));
        m = D.multiply(m, [Math.cos(a), Math.sin(a), -Math.sin(a), Math.cos(a), 0, 0]);
        m = D.multiply(m, D.translate(-tw / 2, -th / 2));
      } else m = D.multiply(m, D.translate(ins[0], ins[2]));
      return node({ type: "text", name: t.name, parent, transform: m, width: tw, height: th, fills: t.fills, text: t.text });
    }

    // ------------------------------------------------ shapes

    /** The box (px, in the parent's space) of a shape's xfrm (points, in the parent's child space). */
    const boxOf = (xf, map) => ({ x: ((Number(xf.x) || 0) - map.ox) * map.kx, y: ((Number(xf.y) || 0) - map.oy) * map.ky, w: (Number(xf.w) || 0) * map.kx, h: (Number(xf.h) || 0) * map.ky });

    function placeholderBox(parent, label, box, xf, ctx, shapeName) {
      const tx1 = colorOf({ base: { kind: "scheme", slot: "tx1" } }, ctx);
      const n = node({
        type: "rectangle", name: shapeName || label, parent, transform: placement(box.x, box.y, box.w, box.h, xf.rot, false, false), width: box.w, height: box.h,
        fills: [solid({ ...tx1, a: 0.05 })], strokes: [solid({ ...tx1, a: 0.35 })],
        stroke: { weight: 1, align: "inside", join: "miter", capStart: "none", capEnd: "none", miterLimit: 4, dashes: [6, 4], sides: null },
        shape: { kind: "rect" },
      });
      out.placeholders.set(label, (out.placeholders.get(label) || 0) + 1);
      const size = Math.max(10, Math.min(24, box.h / 6));
      const st = { family: "Inter", styleName: "Medium", weight: 500, size, lineHeight: { unit: "auto", value: null }, letterSpacing: { unit: "px", value: 0 }, decoration: "none", textCase: "original", fills: null, link: null, styleId: null };
      node({
        type: "text", name: label, parent, transform: placement(box.x, box.y, box.w, box.h, xf.rot, false, false), width: box.w, height: box.h,
        fills: [solid({ ...tx1, a: 0.6 })],
        text: { characters: label, style: st, runs: [], alignH: "center", alignV: "center", autoResize: "height", maxLines: null, paragraphSpacing: 0 },
      });
      return n;
    }

    const LABELS = { chart: "Chart", opaque: "Object", media: "Media", ink: "Ink", model3d: "3D model" };

    /** One shape (and what it holds) under `parent`, its xfrm read through `map` (child space → parent px). */
    function emit(shape, ctx, parent, map) {
      if (!shape || typeof shape !== "object") return;
      const kind = (shape.kind && shape.kind.type) || "shape";
      const xf = xfrmOf(ctx, shape);
      const box = boxOf(xf, map);
      const visible = !shape.hidden;
      const name = shape.name || "";

      if (kind === "group") {
        const g = node({ type: "group", name: name || "Group", parent, visible, transform: placement(box.x, box.y, box.w, box.h, xf.rot, xf.flipH, xf.flipV), width: box.w, height: box.h });
        const ch = shape.kind.child || { x: xf.x, y: xf.y, w: xf.w, h: xf.h };
        const kx = Number(ch.w) > 0 ? box.w / Number(ch.w) : map.kx, ky = Number(ch.h) > 0 ? box.h / Number(ch.h) : map.ky;
        const sub = { ...ctx, groupFill: shape.fill ? { fill: shape.fill, ph: null } : ctx.groupFill };
        for (const c of shape.kind.children || []) emit(c, sub, g.id, { ox: Number(ch.x) || 0, oy: Number(ch.y) || 0, kx, ky });
        if (!g.children.length) nodes.delete(g.id), nodes.get(parent).children.pop();
        return;
      }

      if (kind === "table") return table(shape, ctx, parent, box, xf, visible);

      if (kind === "picture" || (kind === "media" && shape.kind.poster) || (kind === "model3d" && shape.kind.poster != null)) {
        const pf = kind === "picture" ? shape.kind.fill : typeof shape.kind.poster === "object" ? shape.kind.poster : { kind: "picture", media: shape.kind.poster, crop: [0, 0, 0, 0], mode: { kind: "stretch" } };
        const fills = paintsOf({ ...pf, kind: "picture" }, ctx, null, box.w, box.h, out);
        const { line, ph } = lineOf(ctx, shape);
        const st = strokeOf(line, ph, ctx, box.w, box.h, out);
        const g = geometry(shape, box.w, box.h);
        const n = node({ ...g, name: name || (kind === "picture" ? "Picture" : LABELS[kind]), parent, visible, transform: placement(box.x, box.y, box.w, box.h, xf.rot, xf.flipH, xf.flipV), width: box.w, height: box.h, fills, strokes: st.strokes, stroke: st.stroke, description: shape.descr || "" });
        if (n.type === "vector" && n.shape.kind === "vector" && !n.shape.paths.fills.length) n.shape = { kind: "rect" }, n.type = "rectangle";
        const ef = effectsOf(ctx, shape);
        n.effects = effectList(ef.effects, ef.ph, ctx);
        if (kind !== "picture") out.placeholders.set(LABELS[kind], (out.placeholders.get(LABELS[kind]) || 0) + 1);
        return;
      }

      if (LABELS[kind]) {
        let label = LABELS[kind];
        if (kind === "chart") {
          const k = shape.kind.kind && shape.kind.kind !== "chart" ? String(shape.kind.kind) : "";
          label = k ? `${k[0].toUpperCase()}${k.slice(1)} chart` : "Chart";
        } else if (kind === "opaque" && shape.kind.label) label = String(shape.kind.label);
        const n = placeholderBox(parent, label, box, xf, ctx, name);
        n.visible = visible;
        return;
      }

      // A shape, a connector, a text box or a placeholder.
      const g = geometry(shape, box.w, box.h);
      const { fill, ph: fph } = fillOf(ctx, shape);
      const fills = g.type === "vector" && g.shape.paths && !g.shape.paths.fills.length ? [] : paintsOf(fill, ctx, fph, box.w, box.h, out);
      const { line, ph: lph } = lineOf(ctx, shape);
      const st = strokeOf(line, lph, ctx, box.w, box.h, out);
      const ef = effectsOf(ctx, shape);
      const effects = effectList(ef.effects, ef.ph, ctx);
      const tb = shape.text;
      const body = tb ? bodyOf(ctx, shape) : null;
      const t = tb ? textOf(ctx, shape, tb, body, { slideNo: ctx.slideNo }) : null;
      const drawsShape = fills.length || st.strokes.length;
      const m = placement(box.x, box.y, box.w, box.h, xf.rot, xf.flipH, xf.flipV);
      if (!drawsShape && !t) return; // an empty placeholder or an invisible shape: nothing to see
      if (drawsShape) {
        // Arrowheads on lines: filled with the line's paint, in the same layer.
        if (g.type === "vector" && g.open && st.stroke && (line.head || line.tail)) {
          const heads = arrowheads(g.shape.paths.stroke, line, st.stroke.weight);
          if (heads.length) { g.shape.paths.fills.push(...heads); fills.push(...st.strokes); }
        }
        node({ type: g.type, shape: g.shape, radii: g.radii, name: name || defaultName(shape), parent, visible, transform: m, width: box.w, height: box.h, fills, strokes: st.strokes, stroke: st.stroke, effects });
      }
      if (t) {
        const ins = [body.insetL, body.insetR, body.insetT, body.insetB].map((v) => (Number(v) || 0) * PX);
        const n = textNode(parent, t, box, ins, body.vert, (Number(xf.rot) || 0) + (Number(body.rot) || 0));
        n.visible = visible;
        if (!drawsShape && effects.length) n.effects = effects;
      }
    }

    function defaultName(shape) {
      if (shape.ph) return shape.ph.kind;
      const g = shape.geom || {};
      return g.kind === "preset" ? g.name || "Shape" : "Shape";
    }

    /** A shape's outline for the viewer: { type, shape, radii, open }. */
    function geometry(shape, w, h) {
      const g = shape.geom || { kind: "preset", name: "rect" };
      if (g.kind === "custom") {
        const p = customPaths(g, w, h);
        const open = !p.fills.length;
        return { type: "vector", shape: { kind: "vector", paths: p }, radii: null, open };
      }
      const name = g.name || "rect";
      const kind = shape.kind && shape.kind.type;
      const pr = preset(kind === "connector" && !LINES.has(name) ? "line" : name, w, h, g.adj);
      if (!pr) {
        out.unknownShapes.add(name);
        return { type: "rectangle", shape: { kind: "rect" }, radii: null };
      }
      if (pr.kind === "rect") return { type: "rectangle", shape: { kind: "rect" }, radii: pr.radii };
      if (pr.kind === "ellipse") {
        const a = pr.arc || {};
        return { type: "ellipse", shape: { kind: "ellipse", start: a.start || 0, sweep: a.sweep == null ? Math.PI * 2 : a.sweep, inner: a.inner || 0 }, radii: null };
      }
      if (pr.open) return { type: "vector", shape: { kind: "vector", paths: { fills: [], stroke: pr.stroke } }, radii: null, open: true };
      return { type: "vector", shape: { kind: "vector", paths: { fills: [{ path: pr.fill, winding: pr.winding || "nonzero" }], stroke: pr.fill } }, radii: null };
    }

    // ------------------------------------------------ tables

    const NO_STYLE = new Set(["{2D5ABB26-0587-4C30-8999-92F81FD0307C}"]);
    const GRID_STYLE = new Set(["{5940675A-B579-460E-94D1-54222C63F5DA}"]);

    function table(shape, ctx, parent, box, xf, visible) {
      const T = shape.kind;
      const g = node({ type: "group", name: shape.name || "Table", parent, visible, transform: placement(box.x, box.y, box.w, box.h, xf.rot, false, false), width: box.w, height: box.h });
      const cols = (T.cols || []).map((c) => (Number(c) || 0) * (box.w / Math.max(1e-9, (T.cols || []).reduce((s, c2) => s + (Number(c2) || 0), 0) || 1)));
      const rows = T.rows || [];
      const rowH = rows.map((r) => (Number(r.height) || 0) * (box.h / Math.max(1e-9, rows.reduce((s, r2) => s + (Number(r2.height) || 0), 0) || 1)));
      const style = String(T.style || "");
      const styled = !NO_STYLE.has(style) && !GRID_STYLE.has(style) && (style || T.firstRow || T.bandRow);
      if (styled && style && style !== "{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}") out.approxTables++;
      const accent = (tint) => ({ kind: "solid", color: tint ? { base: { kind: "scheme", slot: "accent1" }, mods: [{ op: "tint", val: tint }] } : { base: { kind: "scheme", slot: "accent1" } } });
      const lt1 = { base: { kind: "scheme", slot: "lt1" } };
      const nRows = rows.length;
      const sum = (arr, a, b) => arr.slice(a, b).reduce((s, v) => s + v, 0);
      rows.forEach((row, r) => {
        (row.cells || []).forEach((cell, c) => {
          if (cell.hMerge || cell.vMerge) return;
          const span = Math.max(1, Number(cell.gridSpan) || 1), rspan = Math.max(1, Number(cell.rowSpan) || 1);
          const cb = { x: sum(cols, 0, c), y: sum(rowH, 0, r), w: sum(cols, c, c + span), h: sum(rowH, r, r + rspan) };
          const header = T.firstRow && r === 0;
          const footer = T.lastRow && r === nRows - 1 && nRows > 1;
          const sideCol = (T.firstCol && c === 0) || (T.lastCol && c + span >= cols.length);
          let fill = cell.fill || null;
          let extra = null;
          if (!fill && styled) {
            if (header || footer) fill = accent(0);
            else if (sideCol) fill = accent(0);
            else {
              const k = r - (T.firstRow ? 1 : 0);
              fill = T.bandRow && k % 2 === 0 ? accent(40000) : accent(20000);
            }
          }
          if (styled && (header || footer || sideCol)) extra = { bold: true, fill: { kind: "solid", color: lt1 } };
          const fills = fill ? paintsOf(fill, ctx, null, cb.w, cb.h, out) : (T.background ? paintsOf(T.background, ctx, null, cb.w, cb.h, out) : []);
          // Borders: the cell's own, else the style's (white lines between cells; a grid style's dark ones).
          const borders = Array.isArray(cell.borders) ? cell.borders : [];
          let paint = null;
          const sides = [0, 0, 0, 0]; // top, right, bottom, left
          const order = [3, 1, 0, 2]; // DeckCraft's l, r, t, b → the viewer's t, r, b, l
          borders.forEach((ln, i) => {
            if (!ln || !ln.fill || ln.fill.kind === "none") return;
            const st = strokeOf(ln, null, ctx, cb.w, cb.h, out);
            if (!st.stroke) return;
            paint = paint || st.strokes[0];
            sides[order[i]] = st.stroke.weight;
          });
          if (!paint && (styled || GRID_STYLE.has(style))) {
            paint = solid(colorOf(GRID_STYLE.has(style) ? { base: { kind: "scheme", slot: "tx1" } } : lt1, ctx));
            sides.fill(PX);
          }
          const rect = node({
            type: "rectangle", shape: { kind: "rect" }, name: `Cell ${r + 1}, ${c + 1}`, parent: g.id, transform: D.translate(cb.x, cb.y), width: cb.w, height: cb.h, fills,
            strokes: paint ? [paint] : [], stroke: paint ? { weight: Math.max(...sides), align: "center", join: "miter", capStart: "none", capEnd: "none", miterLimit: 4, dashes: [], sides } : null,
          });
          const body = { insetL: 7.2, insetR: 7.2, insetT: 3.6, insetB: 3.6, anchor: cell.anchor || "top", wrap: true };
          const mg = Array.isArray(cell.margins) ? cell.margins.map((v) => Number(v)) : [7.2, 7.2, 3.6, 3.6];
          const t = cell.text ? textOf(ctx, shape, cell.text, body, { extra, anchor: cell.anchor || "top", slideNo: ctx.slideNo }) : null;
          if (t) {
            const tn = textNode(g.id, t, cb, mg.map((v) => (Number.isFinite(v) ? v : 0) * PX), "horizontal", 0);
            tn.name = t.name;
          }
          void rect;
        });
      });
    }

    // ------------------------------------------------ slides

    function backgroundPaints(ctx, slide, w, h) {
      for (const src of [slide, ctx.layout, ctx.master]) {
        const bg = src && src.background;
        if (!bg) continue;
        if (bg.kind === "fill" && bg.fill) return paintsOf(bg.fill, ctx, null, w, h, out);
        if (bg.kind === "ref") {
          const idx = Number(bg.idx) || 0;
          const ph = colorOf(bg.color, ctx);
          const f = idx >= 1001 ? (fmt(ctx).bgFills || [])[idx - 1001] : (fmt(ctx).fills || [])[idx - 1];
          return paintsOf(f || { kind: "solid", color: { base: { kind: "scheme", slot: "phClr" } } }, ctx, ph, w, h, out);
        }
      }
      return [solid(colorOf({ base: { kind: "scheme", slot: "bg1" } }, ctx))];
    }

    const textOfBody = (tb) => (tb && Array.isArray(tb.paragraphs) ? tb.paragraphs.map((p) => (p.runs || []).map((r) => (r.kind && r.kind.kind === "break" ? " " : r.text || "")).join("")).join("\n") : "");

    function slideTitle(slide) {
      const shapes = slide.shapes || [];
      const title = shapes.find((s) => s.ph && isTitle(s.ph.kind) && textOfBody(s.text).trim());
      if (title) return short(textOfBody(title.text));
      if (slide.name) return short(slide.name);
      const any = shapes.find((s) => textOfBody(s.text).trim());
      return any ? short(textOfBody(any.text)) : "";
    }

    return { nodes, out, node, emit, placement, backgroundPaints, slideTitle, textOf, textNode, textOfBody, bodyOf: (ctx, s) => bodyOf(ctx, s) };
  }

  /**
   * DeckCraft's presentation (a .deckcraft's presentation.json, or a .pptx read by deck-pptx.js) → the viewer's model.
   * hasEntry(key): whether the file holds a picture; images(key): its bytes.
   */
  function toModel(deck, hasEntry, images, opts) {
    const pres = deck && deck.presentation;
    if (!pres || typeof pres !== "object" || !Array.isArray(pres.slides)) throw new Error("This file has no slides to show: its presentation is missing or damaged.");
    const size = pres.slideSize || {};
    const SW = Number(size.width) > 0 ? Number(size.width) : 720, SH = Number(size.height) > 0 ? Number(size.height) : 540;
    pres.slideSize = { width: SW, height: SH };
    pres.defaultTextStyle = pres.defaultTextStyle || { levels: [] };
    const W = SW * PX, H = SH * PX;
    const GAP = Math.round(Math.max(64, H * 0.2));
    const masters = Array.isArray(pres.masters) ? pres.masters : [];
    const layouts = new Map();
    for (const m of masters) for (const l of m.layouts || []) layouts.set(String(l.id), { layout: l, master: m });
    const fallbackMaster = masters[0] || { shapes: [], layouts: [], theme: null, titleStyle: { levels: [] }, bodyStyle: { levels: [] }, otherStyle: { levels: [] }, colorMap: [] };
    const B = Builder(pres, hasEntry);
    const page = { id: "slides", name: "Slides", background: null, children: [], divider: false };
    const first = Number(pres.firstSlideNumber) || 1;

    pres.slides.forEach((slide, i) => {
      if (!slide || typeof slide !== "object") return;
      const found = layouts.get(String(slide.layout));
      const master = found ? found.master : fallbackMaster;
      const layout = found ? found.layout : (master.layouts || [])[0] || null;
      const colorMap = (slide.colorMap && slide.colorMap.length ? slide.colorMap : null) || (layout && layout.colorMap && layout.colorMap.length ? layout.colorMap : null) || master.colorMap || [];
      const base = { pres, master: { titleStyle: { levels: [] }, bodyStyle: { levels: [] }, otherStyle: { levels: [] }, shapes: [], ...master }, theme: themeOf(master), colorMap, hasEntry, slideNo: first + i };
      const title = B.slideTitle(slide);
      const frame = B.node({
        id: `slide-${i + 1}`, type: "frame", name: `${i + 1} · ${title || "Slide"}${slide.hidden ? " (hidden)" : ""}`, parent: null,
        transform: D.translate(0, i * (H + GAP)), width: W, height: H, clip: true,
        fills: B.backgroundPaints({ ...base, layout, owner: "slide" }, slide, W, H),
      });
      page.children.push(frame.id);
      const top = { ox: 0, oy: 0, kx: PX, ky: PX };
      const showMaster = slide.showMasterShapes !== false;
      if (showMaster && (!layout || layout.showMasterShapes !== false)) {
        const ctx = { ...base, layout: null, owner: "master" };
        const own = (master.shapes || []).filter((s) => !s.ph);
        if (own.length) {
          const g = B.node({ type: "group", name: "Master", parent: frame.id, width: W, height: H });
          for (const s of own) B.emit(s, ctx, g.id, top);
          if (!g.children.length) { B.nodes.delete(g.id); frame.children.pop(); }
        }
      }
      if (showMaster && layout) {
        const ctx = { ...base, layout, owner: "layout" };
        const own = (layout.shapes || []).filter((s) => !s.ph);
        if (own.length) {
          const g = B.node({ type: "group", name: "Layout", parent: frame.id, width: W, height: H });
          for (const s of own) B.emit(s, ctx, g.id, top);
          if (!g.children.length) { B.nodes.delete(g.id); frame.children.pop(); }
        }
      }
      const ctx = { ...base, layout, owner: "slide" };
      for (const s of slide.shapes || []) B.emit(s, ctx, frame.id, top);
      // Speaker notes: a hidden text layer, so the Layers panel shows them.
      const notes = B.textOfBody(slide.notes).trim();
      if (notes) {
        const st = { family: "Inter", styleName: "Regular", weight: null, size: 16, lineHeight: { unit: "auto", value: null }, letterSpacing: { unit: "px", value: 0 }, decoration: "none", textCase: "original", fills: null, link: null, styleId: null };
        B.node({
          type: "text", name: `Notes: ${notes.replace(/\s+/g, " ").slice(0, 60)}`, parent: frame.id, visible: false, transform: D.translate(0, H + 8), width: W, height: GAP,
          fills: [solid({ r: 0.4, g: 0.4, b: 0.4, a: 1 })],
          text: { characters: notes, style: st, runs: [], alignH: "left", alignV: "top", autoResize: "height", maxLines: null, paragraphSpacing: 0 },
        });
      }
    });

    // The Layers panel lists a page's top layer first: the last slide is drawn last so the first one leads the list.
    page.children.reverse();
    const o = B.out;
    const warnings = [...((opts && opts.warnings) || [])];
    const plural = (n, one, many) => `${n} ${n === 1 ? one : many}`;
    for (const [label, n] of o.placeholders) warnings.push(`${plural(n, `${label.toLowerCase()} is`, `${label.toLowerCase()}s are`)} shown as a labelled box (Crew draws only its frame).`.replace(/^(\d+) /, "$1 "));
    if (o.unknownShapes.size) warnings.push(`Shapes drawn as rectangles (not drawn here yet): ${[...o.unknownShapes].sort().join(", ")}.`);
    if (o.missing) warnings.push(`${plural(o.missing, "picture is", "pictures are")} missing from the file (linked or damaged): shown as grey boxes.`);
    if (o.unsupportedImages) warnings.push(`${plural(o.unsupportedImages, "picture is", "pictures are")} EMF, WMF or TIFF, which this viewer can't draw.`);
    if (o.vertical) warnings.push("Vertical text is turned, not stacked.");
    if (o.approxTables) warnings.push("Table styles are drawn as PowerPoint's default (Medium Style 2).");
    return {
      format: "deckcraft", name: String((opts && opts.name) || ""), pages: [page], nodes: B.nodes, styles: [],
      variables: { collections: [], variables: [] }, comments: [], currentPage: page.id, fonts: [], warnings,
      images: typeof images === "function" ? images : () => Promise.resolve(null), imageList: [...o.imageKeys].map((key) => ({ key })),
      slides: page.children.slice().reverse(),
    };
  }

  /** DeckCraft's own theme (its colours and Inter), for a deck whose master brings none (DeckCraft adds it on load). */
  const DEFAULT_THEME = {
    name: "DeckCraft",
    colors: {
      name: "DeckCraft",
      colors: ["000000", "FFFFFF", "1E2B3C", "EDEBE7", "2E6FD8", "F26B1D", "2EA36F", "8A5CD8", "D83F6B", "E3B21C", "2E6FD8", "7A5BA6"]
        .map((h) => ({ r: parseInt(h.slice(0, 2), 16), g: parseInt(h.slice(2, 4), 16), b: parseInt(h.slice(4, 6), 16), a: 255 })),
    },
    fonts: { major: { latin: "Inter" }, minor: { latin: "Inter" } },
    format: { fills: [], bgFills: [], lines: [], effects: [] },
  };

  /** A master's theme with what it leaves out from DeckCraft's own. */
  function themeOf(master) {
    const t = master && master.theme && typeof master.theme === "object" ? master.theme : {};
    const colors = t.colors && Array.isArray(t.colors.colors) && t.colors.colors.length >= 12 ? t.colors : DEFAULT_THEME.colors;
    const fonts = t.fonts && typeof t.fonts === "object" ? t.fonts : DEFAULT_THEME.fonts;
    return { ...DEFAULT_THEME, ...t, colors, fonts, format: { ...DEFAULT_THEME.format, ...(t.format || {}) } };
  }

  // ---------------------------------------------------------------- the file

  const decoder = typeof TextDecoder !== "undefined" ? new TextDecoder("utf-8") : null;
  const MIMETYPES = ["application/vnd.storyteller.deckcraft+zip", "application/vnd.storyteller.slidecraft+zip"];

  /** A .pptx or .deckcraft file's bytes → { model, kind: "pptx" | "deckcraft" }. */
  async function load(bytes) {
    const b = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    if (!Zip.isZip(b)) throw new Error("This file isn't a presentation: a .pptx or .deckcraft file is a ZIP archive, and this one isn't.");
    let dir;
    try {
      dir = Zip.directory(b);
    } catch (err) {
      throw new Error(`This presentation is damaged: its ZIP directory can't be read (${err && err.message ? err.message : err}).`);
    }
    const entries = new Map(dir.entries.map((e) => [e.name, e]));
    const hasEntry = (key) => entries.has(key);
    const images = async (key) => {
      const e = entries.get(key);
      return e ? Zip.read(b, e, dir, D.MAX_IMAGE) : null;
    };
    if (entries.has("presentation.json")) {
      const warnings = [];
      if (entries.has("mimetype")) {
        const mt = decoder.decode(await Zip.read(b, entries.get("mimetype"), dir)).trim();
        if (!MIMETYPES.includes(mt)) warnings.push(`Its mimetype is "${mt.slice(0, 80)}", not DeckCraft's: some things may look different.`);
      }
      let doc;
      try {
        doc = JSON.parse(decoder.decode(await Zip.read(b, entries.get("presentation.json"), dir)));
      } catch (err) {
        throw new Error(`This DeckCraft file is damaged: presentation.json isn't valid JSON (${err && err.message ? err.message : err}).`);
      }
      if (!doc || typeof doc !== "object" || !doc.presentation) throw new Error("This isn't a DeckCraft presentation: presentation.json has no \"presentation\".");
      if (doc.format && !/^(deck|slide)craft$/i.test(String(doc.format))) warnings.push(`Its format is "${String(doc.format).slice(0, 40)}", not "deckcraft".`);
      if (doc.version != null && Number(doc.version) > 1) warnings.push(`DeckCraft format version ${doc.version}: some things may look different.`);
      return { model: toModel(doc, hasEntry, images, { warnings, name: doc.presentation.props && doc.presentation.props.title }), kind: "deckcraft" };
    }
    if (entries.has("ppt/presentation.xml") || entries.has("[Content_Types].xml")) {
      const deck = await Pptx.read(b);
      return { model: toModel(deck, hasEntry, images, {}), kind: "pptx" };
    }
    throw new Error("This archive isn't a presentation: it has neither presentation.json (DeckCraft) nor ppt/presentation.xml (PowerPoint).");
  }

  return { load, toModel, colorOf, applyMod, preset, PX };
});
