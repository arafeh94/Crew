// PowerPoint files (.pptx) for the DeckCraft viewer: a ZIP of XML parts, read here into DeckCraft's own model (the
// presentation.json of a .deckcraft file: slides, masters with their layouts and theme, shapes in points), so one
// path (deck-loader.js) draws both formats. Pure JavaScript with its own small XML reader (no DOMParser), so it runs in
// the page (WebView2) and in the node tests alike. Nothing here runs PowerPoint, DeckCraft or any other program.
// Loaded by index.html (window.CrewDeckPptx) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("../_shared/design/design-zip.js"));
  else root.CrewDeckPptx = make(root.CrewZip);
})(typeof self !== "undefined" ? self : this, function (Zip) {
  "use strict";

  // ---------------------------------------------------------------- XML

  const ENTITIES = { lt: "<", gt: ">", amp: "&", quot: '"', apos: "'" };

  function decode(s) {
    if (s.indexOf("&") < 0) return s;
    return s.replace(/&(#x[0-9a-f]+|#\d+|[a-z]+);/gi, (m, e) => {
      if (e[0] === "#") {
        const cp = e[1] === "x" || e[1] === "X" ? parseInt(e.slice(2), 16) : parseInt(e.slice(1), 10);
        return Number.isFinite(cp) && cp >= 0 && cp <= 0x10ffff ? String.fromCodePoint(cp) : "";
      }
      return ENTITIES[e] != null ? ENTITIES[e] : m;
    });
  }

  const local = (q) => {
    const i = q.indexOf(":");
    return i < 0 ? q : q.slice(i + 1);
  };

  /**
   * XML text → its root element: { n (local name), q (qualified name), a: { qualified attribute name → value },
   * c: [child elements], t (the element's own text) }. Comments, processing instructions and the doctype are skipped.
   */
  function parseXml(s) {
    const root = { n: "#document", q: "#document", a: {}, c: [], t: "" };
    const stack = [root];
    let i = s.charCodeAt(0) === 0xfeff ? 1 : 0;
    const n = s.length;
    const fail = (what) => { throw new Error(`The XML is damaged (${what}).`); };
    while (i < n) {
      const lt = s.indexOf("<", i);
      const top = stack[stack.length - 1];
      if (lt < 0) { top.t += decode(s.slice(i)); break; }
      if (lt > i) top.t += decode(s.slice(i, lt));
      const c1 = s.charCodeAt(lt + 1);
      if (c1 === 33 /* ! */) {
        if (s.startsWith("<!--", lt)) {
          const e = s.indexOf("-->", lt + 4);
          if (e < 0) fail("a comment isn't closed");
          i = e + 3;
        } else if (s.startsWith("<![CDATA[", lt)) {
          const e = s.indexOf("]]>", lt + 9);
          if (e < 0) fail("a CDATA section isn't closed");
          top.t += s.slice(lt + 9, e);
          i = e + 3;
        } else {
          let depth = 0, j = lt + 2;
          for (; j < n; j++) {
            const ch = s[j];
            if (ch === "[") depth++;
            else if (ch === "]") depth--;
            else if (ch === ">" && depth <= 0) break;
          }
          i = j + 1;
        }
        continue;
      }
      if (c1 === 63 /* ? */) {
        const e = s.indexOf("?>", lt + 2);
        if (e < 0) fail("a processing instruction isn't closed");
        i = e + 2;
        continue;
      }
      if (c1 === 47 /* / */) {
        const e = s.indexOf(">", lt + 2);
        if (e < 0) fail("an end tag isn't closed");
        const q = s.slice(lt + 2, e).trim();
        // Close up to the matching element (a stray end tag closes nothing).
        let k = stack.length - 1;
        while (k > 0 && stack[k].q !== q) k--;
        if (k > 0) stack.length = k;
        i = e + 1;
        continue;
      }
      // A start tag.
      let j = lt + 1;
      while (j < n && !/[\s/>]/.test(s[j])) j++;
      const q = s.slice(lt + 1, j);
      if (!q) fail("a tag has no name");
      const el = { n: local(q), q, a: {}, c: [], t: "" };
      let closed = false;
      for (;;) {
        while (j < n && /\s/.test(s[j])) j++;
        if (j >= n) fail(`<${q}> isn't closed`);
        if (s[j] === ">") { j++; break; }
        if (s[j] === "/" && s[j + 1] === ">") { j += 2; closed = true; break; }
        let k = j;
        while (k < n && !/[\s=/>]/.test(s[k])) k++;
        const name = s.slice(j, k);
        while (k < n && /\s/.test(s[k])) k++;
        if (s[k] !== "=") { if (!name) fail(`a bad attribute in <${q}>`); el.a[name] = ""; j = k; continue; }
        k++;
        while (k < n && /\s/.test(s[k])) k++;
        const quote = s[k];
        if (quote !== '"' && quote !== "'") fail(`an attribute of <${q}> isn't quoted`);
        const e = s.indexOf(quote, k + 1);
        if (e < 0) fail(`an attribute of <${q}> isn't closed`);
        el.a[name] = decode(s.slice(k + 1, e));
        j = e + 1;
      }
      top.c.push(el);
      if (!closed) {
        if (stack.length > 512) fail("too deep");
        stack.push(el);
      }
      i = j;
    }
    const first = root.c[0];
    if (!first) fail("no root element");
    if (stack.length > 1) fail(`<${stack[stack.length - 1].q}> isn't closed: the part ends early`);
    return first;
  }

  /** The first child named `name` (local name), or null; with more names, the path down. */
  function kid(el, ...names) {
    let at = el;
    for (const name of names) {
      if (!at) return null;
      at = at.c.find((c) => c.n === name) || null;
    }
    return at;
  }
  const kids = (el, name) => (el ? el.c.filter((c) => c.n === name) : []);
  const attr = (el, name) => (el && el.a[name] != null ? el.a[name] : null);
  const num = (el, name, d) => {
    const v = attr(el, name);
    const x = v == null ? NaN : Number(v);
    return Number.isFinite(x) ? x : d;
  };
  const bool = (el, name, d) => {
    const v = attr(el, name);
    return v == null ? d : v === "1" || v === "true" || v === "on";
  };

  // ---------------------------------------------------------------- units

  const EMU_PER_PT = 12700;
  const pt = (emu) => emu / EMU_PER_PT;
  const emuPt = (el, name, d) => {
    const v = num(el, name, null);
    return v == null ? d : pt(v);
  };

  // ---------------------------------------------------------------- the package

  /** The directory of a part ("ppt/slides/slide1.xml" → "ppt/slides/"). */
  const dirOf = (part) => part.slice(0, part.lastIndexOf("/") + 1);

  /** A relationship's target as a part name, from the part that names it. */
  function resolveTarget(from, target) {
    if (!target) return null;
    let t = target.replace(/\\/g, "/");
    const parts = (t.startsWith("/") ? t.slice(1) : dirOf(from) + t).split("/");
    const out = [];
    for (const p of parts) {
      if (p === "..") out.pop();
      else if (p !== "." && p !== "") out.push(p);
    }
    try { return decodeURIComponent(out.join("/")); } catch { return out.join("/"); }
  }

  const relsName = (part) => `${dirOf(part)}_rels/${part.slice(part.lastIndexOf("/") + 1)}.rels`;

  const decoder = typeof TextDecoder !== "undefined" ? new TextDecoder("utf-8") : null;

  function Package(bytes) {
    const dir = Zip.directory(bytes);
    const names = new Map(dir.entries.map((e) => [e.name, e]));
    const xmlCache = new Map();
    const relCache = new Map();
    return {
      bytes, dir,
      has: (name) => names.has(name),
      entry: (name) => names.get(name) || null,
      async xml(name) {
        if (xmlCache.has(name)) return xmlCache.get(name);
        const e = names.get(name);
        let doc = null;
        if (e) {
          const data = await Zip.read(bytes, e, dir);
          try {
            doc = data ? parseXml(decoder.decode(data)) : null;
          } catch (err) {
            const what = /\((.*)\)\.$/.exec(err.message);
            throw new Error(`This presentation is damaged: ${name} isn't valid XML${what ? ` (${what[1]})` : ""}.`);
          }
        }
        xmlCache.set(name, doc);
        return doc;
      },
      /** A part's relationships: Map(id → { target (part name, or the URL when external), type, external }). */
      async rels(part) {
        if (relCache.has(part)) return relCache.get(part);
        const out = new Map();
        const doc = await this.xml(relsName(part));
        for (const r of kids(doc, "Relationship")) {
          const external = attr(r, "TargetMode") === "External";
          out.set(attr(r, "Id"), { target: external ? attr(r, "Target") : resolveTarget(part, attr(r, "Target")), type: attr(r, "Type") || "", external });
        }
        relCache.set(part, out);
        return out;
      },
    };
  }

  const relOfType = (rels, suffix) => [...rels.values()].find((r) => r.type.endsWith(suffix) && !r.external) || null;

  // ---------------------------------------------------------------- colours, fills, lines, effects

  const COLOR_OPS = new Set(["tint", "shade", "lumMod", "lumOff", "satMod", "satOff", "hueMod", "hueOff", "alpha", "alphaMod", "alphaOff",
    "comp", "inv", "gray", "redMod", "greenMod", "blueMod"]);

  const hexRgba = (h) => {
    const m = /^([0-9a-f]{6})$/i.exec(String(h || "").trim());
    if (!m) return { r: 0, g: 0, b: 0, a: 255 };
    const v = parseInt(m[1], 16);
    return { r: (v >> 16) & 255, g: (v >> 8) & 255, b: v & 255, a: 255 };
  };

  /** A colour element (srgbClr, schemeClr, sysClr, prstClr, scrgbClr, hslClr) → DeckCraft's ColorRef. */
  function colorOf(el) {
    if (!el) return null;
    let base;
    switch (el.n) {
      case "srgbClr": base = { kind: "rgb", rgb: hexRgba(attr(el, "val")) }; break;
      case "schemeClr": base = { kind: "scheme", slot: attr(el, "val") || "tx1" }; break;
      case "sysClr": base = { kind: "system", name: attr(el, "val") || "", last: hexRgba(attr(el, "lastClr") || (attr(el, "val") === "window" ? "FFFFFF" : "000000")) }; break;
      case "prstClr": base = { kind: "preset", name: attr(el, "val") || "black" }; break;
      case "scrgbClr": {
        const c = (k) => {
          const lin = Math.max(0, Math.min(1, num(el, k, 0) / 100000));
          return Math.round(255 * (lin <= 0.0031308 ? lin * 12.92 : 1.055 * Math.pow(lin, 1 / 2.4) - 0.055));
        };
        base = { kind: "rgb", rgb: { r: c("r"), g: c("g"), b: c("b"), a: 255 } };
        break;
      }
      case "hslClr": base = { kind: "hsl", h: num(el, "hue", 0) / 60000, s: num(el, "sat", 0) / 100000, l: num(el, "lum", 0) / 100000 }; break;
      default: return null;
    }
    const mods = [];
    for (const m of el.c) if (COLOR_OPS.has(m.n)) mods.push(m.a.val != null ? { op: m.n, val: num(m, "val", 0) } : { op: m.n });
    return mods.length ? { base, mods } : { base };
  }

  const COLOR_ELEMENTS = new Set(["srgbClr", "schemeClr", "sysClr", "prstClr", "scrgbClr", "hslClr"]);
  const colorIn = (el) => (el ? colorOf(el.c.find((c) => COLOR_ELEMENTS.has(c.n))) : null);

  const FILL_ELEMENTS = new Set(["noFill", "solidFill", "gradFill", "blipFill", "pattFill", "grpFill"]);

  /** A fill element → DeckCraft's Fill (pictures name their part through `media`). */
  function fillOf(el, ctx) {
    if (!el) return null;
    switch (el.n) {
      case "noFill": return { kind: "none" };
      case "solidFill": return { kind: "solid", color: colorIn(el) || { base: { kind: "rgb", rgb: { r: 0, g: 0, b: 0, a: 255 } } } };
      case "gradFill": {
        const stops = kids(kid(el, "gsLst"), "gs").map((g) => ({ pos: num(g, "pos", 0) / 100000, color: colorIn(g) })).filter((s) => s.color).sort((a, b) => a.pos - b.pos);
        const lin = kid(el, "lin");
        const path = kid(el, "path");
        let shape;
        if (path) {
          const r = kid(path, "fillToRect");
          shape = { kind: "path", path: attr(path, "path") || "circle", focus: [num(r, "l", 0), num(r, "t", 0), num(r, "r", 0), num(r, "b", 0)].map((v) => v / 100000) };
        } else shape = { kind: "linear", angle: num(lin, "ang", 0) / 60000, scaled: bool(lin, "scaled", false) };
        return { kind: "gradient", stops, shape, rotateWithShape: bool(el, "rotWithShape", true) };
      }
      case "blipFill": return pictureFill(el, ctx);
      case "pattFill": return { kind: "pattern", preset: attr(el, "prst") || "pct50", fg: colorIn(kid(el, "fgClr")), bg: colorIn(kid(el, "bgClr")) };
      case "grpFill": return { kind: "group" };
      default: return null;
    }
  }
  const fillIn = (el, ctx) => (el ? fillOf(el.c.find((c) => FILL_ELEMENTS.has(c.n)), ctx) : null);

  function pictureFill(el, ctx) {
    const blip = kid(el, "blip");
    const id = attr(blip, "r:embed") || attr(blip, "r:link");
    const rel = id && ctx && ctx.rels ? ctx.rels.get(id) : null;
    const src = kid(el, "srcRect");
    const crop = [num(src, "l", 0), num(src, "t", 0), num(src, "r", 0), num(src, "b", 0)].map((v) => v / 100000);
    const tile = kid(el, "tile");
    const mode = tile
      ? { kind: "tile", tx: emuPt(tile, "tx", 0), ty: emuPt(tile, "ty", 0), sx: num(tile, "sx", 100000) / 100000, sy: num(tile, "sy", 100000) / 100000 }
      : { kind: "stretch" };
    let alpha = null;
    const am = blip && kid(blip, "alphaModFix");
    if (am) alpha = num(am, "amt", 100000) / 100000;
    return { kind: "picture", media: rel && !rel.external ? rel.target : null, external: !!(rel && rel.external), crop, mode, alpha };
  }

  const CAPS = { rnd: "round", sq: "square", flat: "flat" };

  /** An a:ln → DeckCraft's Line. */
  function lineOf(el, ctx) {
    if (!el) return null;
    const out = {};
    if (el.a.w != null) out.width = pt(num(el, "w", 0));
    if (el.a.cap) out.cap = CAPS[el.a.cap] || "flat";
    const fill = fillIn(el, ctx);
    if (fill) out.fill = fill;
    const dash = kid(el, "prstDash");
    if (dash) out.dash = { kind: "preset", name: attr(dash, "val") || "solid" };
    const cust = kid(el, "custDash");
    if (cust) out.dash = { kind: "custom", pattern: kids(cust, "ds").map((d) => [num(d, "d", 100000) / 100000, num(d, "sp", 100000) / 100000]) };
    if (kid(el, "round")) out.join = "round";
    else if (kid(el, "bevel")) out.join = "bevel";
    else if (kid(el, "miter")) out.join = "miter";
    for (const [k, n] of [["head", "headEnd"], ["tail", "tailEnd"]]) {
      const e = kid(el, n);
      if (e && attr(e, "type") && attr(e, "type") !== "none") out[k] = { kind: attr(e, "type"), w: attr(e, "w") || "med", len: attr(e, "len") || "med" };
    }
    return out;
  }

  function shadowOf(el, inner) {
    if (!el) return null;
    return { color: colorIn(el) || { base: { kind: "rgb", rgb: { r: 0, g: 0, b: 0, a: 255 } } }, blur: emuPt(el, "blurRad", 0), dist: emuPt(el, "dist", 0), dir: num(el, "dir", 0) / 60000, inner };
  }

  /** An a:effectLst → DeckCraft's Effects (an empty list: explicitly none). */
  function effectsOf(el) {
    if (!el) return null;
    const out = {};
    const outer = kid(el, "outerShdw");
    if (outer) out.outerShadow = shadowOf(outer, false);
    const inner = kid(el, "innerShdw");
    if (inner) out.innerShadow = shadowOf(inner, true);
    const glow = kid(el, "glow");
    if (glow) out.glow = { color: colorIn(glow), radius: emuPt(glow, "rad", 0) };
    const soft = kid(el, "softEdge");
    if (soft) out.softEdge = emuPt(soft, "rad", 0);
    if (kid(el, "reflection")) out.reflection = {};
    return out;
  }

  // ---------------------------------------------------------------- text

  const ALIGNS = { l: "left", ctr: "center", r: "right", just: "justify", justLow: "justify", dist: "distributed", thaiDist: "distributed" };
  const ANCHORS = { t: "top", ctr: "middle", b: "bottom", just: "justified", dist: "distributed" };

  const spacingOf = (el) => {
    if (!el) return null;
    const p = kid(el, "spcPct");
    if (p) return { kind: "pct", v: num(p, "val", 100000) / 100000 };
    const s = kid(el, "spcPts");
    if (s) return { kind: "pts", v: num(s, "val", 0) / 100 };
    return null;
  };

  /** An a:rPr / a:defRPr / a:endParaRPr → DeckCraft's RunProps. */
  function runPropsOf(el, ctx) {
    const r = {};
    if (!el) return r;
    if (el.a.sz != null) r.size = num(el, "sz", 1800) / 100;
    if (el.a.b != null) r.bold = bool(el, "b", false);
    if (el.a.i != null) r.italic = bool(el, "i", false);
    if (el.a.u != null) r.underline = el.a.u;
    if (el.a.strike != null) r.strike = el.a.strike === "sngStrike" ? "single" : el.a.strike === "dblStrike" ? "double" : "none";
    if (el.a.cap != null) r.caps = el.a.cap === "all" ? "all" : el.a.cap === "small" ? "small" : "none";
    if (el.a.spc != null) r.spacing = num(el, "spc", 0) / 100;
    if (el.a.baseline != null) r.baseline = num(el, "baseline", 0) / 100000;
    const latin = kid(el, "latin");
    if (latin && attr(latin, "typeface")) r.font = attr(latin, "typeface");
    const fill = fillIn(el, ctx);
    if (fill) r.fill = fill;
    const hl = kid(el, "highlight");
    if (hl) r.highlight = colorIn(hl);
    const link = kid(el, "hlinkClick");
    if (link) r.link = { action: { kind: "url", url: "" } };
    return r;
  }

  /** An a:pPr / a:lvlNpPr → DeckCraft's ParaProps (its a:defRPr apart: { para, run }). */
  function paraPropsOf(el, ctx) {
    const p = {};
    if (!el) return { para: p, run: {} };
    if (el.a.algn) p.align = ALIGNS[el.a.algn] || "left";
    if (el.a.marL != null) p.marginLeft = emuPt(el, "marL", 0);
    if (el.a.marR != null) p.marginRight = emuPt(el, "marR", 0);
    if (el.a.indent != null) p.indent = emuPt(el, "indent", 0);
    if (el.a.rtl != null) p.rtl = bool(el, "rtl", false);
    const ls = spacingOf(kid(el, "lnSpc"));
    if (ls) p.lineSpacing = ls;
    const sb = spacingOf(kid(el, "spcBef"));
    if (sb) p.spaceBefore = sb;
    const sa = spacingOf(kid(el, "spcAft"));
    if (sa) p.spaceAfter = sa;
    if (kid(el, "buNone")) p.bullet = { kind: "none" };
    const ch = kid(el, "buChar");
    if (ch) p.bullet = { kind: "char", char: attr(ch, "char") || "•" };
    const an = kid(el, "buAutoNum");
    if (an) p.bullet = { kind: "autoNum", scheme: attr(an, "type") || "arabicPeriod", startAt: num(an, "startAt", 1) };
    if (kid(el, "buBlip")) p.bullet = { kind: "char", char: "•" };
    const bf = kid(el, "buFont");
    if (bf && attr(bf, "typeface")) p.bulletFont = attr(bf, "typeface");
    const bc = kid(el, "buClr");
    if (bc) p.bulletColor = colorIn(bc);
    const bs = kid(el, "buSzPct");
    if (bs) p.bulletSize = num(bs, "val", 100000) / 100000;
    return { para: p, run: runPropsOf(kid(el, "defRPr"), ctx) };
  }

  /** An a:lstStyle (or p:titleStyle …) → DeckCraft's ListStyle. */
  function listStyleOf(el, ctx) {
    const levels = [];
    if (!el) return { levels };
    for (let i = 0; i < 9; i++) {
      const l = kid(el, `lvl${i + 1}pPr`);
      levels.push(l ? paraPropsOf(l, ctx) : null);
    }
    while (levels.length && !levels[levels.length - 1]) levels.pop();
    return { levels };
  }

  const VERTS = { horz: "horizontal", vert: "vertical", vert270: "vertical270", wordArtVert: "stacked", eaVert: "eaVertical", mongolianVert: "mongolianVertical", wordArtVertRtl: "stackedRtl" };

  function bodyPropsOf(el) {
    const b = {};
    if (!el) return b;
    if (el.a.lIns != null) b.insetL = emuPt(el, "lIns", 7.2);
    if (el.a.tIns != null) b.insetT = emuPt(el, "tIns", 3.6);
    if (el.a.rIns != null) b.insetR = emuPt(el, "rIns", 7.2);
    if (el.a.bIns != null) b.insetB = emuPt(el, "bIns", 3.6);
    if (el.a.anchor) b.anchor = ANCHORS[el.a.anchor] || "top";
    if (el.a.anchorCtr != null) b.anchorCtr = bool(el, "anchorCtr", false);
    if (el.a.wrap) b.wrap = el.a.wrap !== "none";
    if (el.a.vert) b.vert = VERTS[el.a.vert] || "horizontal";
    if (el.a.rot != null) b.rot = num(el, "rot", 0) / 60000;
    if (el.a.numCol != null) b.columns = num(el, "numCol", 1);
    const norm = kid(el, "normAutofit");
    if (norm) b.autofit = { kind: "shrink", font_scale: num(norm, "fontScale", 100000) / 100000, line_reduction: num(norm, "lnSpcReduction", 0) / 100000 };
    else if (kid(el, "spAutoFit")) b.autofit = { kind: "shape" };
    else if (kid(el, "noAutofit")) b.autofit = { kind: "none" };
    return b;
  }

  /** A p:txBody / a:txBody → DeckCraft's TextBody. */
  function textBodyOf(el, ctx) {
    if (!el) return null;
    const paragraphs = kids(el, "p").map((p) => {
      const pPr = kid(p, "pPr");
      const props = paraPropsOf(pPr, ctx);
      const runs = [];
      for (const r of p.c) {
        if (r.n === "r") runs.push({ text: kid(r, "t") ? kid(r, "t").t : "", props: runPropsOf(kid(r, "rPr"), ctx), kind: { kind: "text" } });
        else if (r.n === "br") runs.push({ text: "", props: runPropsOf(kid(r, "rPr"), ctx), kind: { kind: "break" } });
        else if (r.n === "fld") runs.push({ text: kid(r, "t") ? kid(r, "t").t : "", props: runPropsOf(kid(r, "rPr"), ctx), kind: { kind: "field", field: attr(r, "type") || "" } });
        else if (r.n === "AlternateContent") {
          // Equations (a14:m) carry their text as a fallback run.
          const fb = kid(r, "Fallback") || kid(r, "Choice");
          for (const x of fb ? fb.c : []) if (x.n === "r") runs.push({ text: kid(x, "t") ? kid(x, "t").t : "", props: runPropsOf(kid(x, "rPr"), ctx), kind: { kind: "text" } });
        }
      }
      return { level: Math.max(0, Math.min(8, num(pPr, "lvl", 0))), props: props.para, defProps: props.run, endProps: runPropsOf(kid(p, "endParaRPr"), ctx), runs };
    });
    return { body: bodyPropsOf(kid(el, "bodyPr")), listStyle: listStyleOf(kid(el, "lstStyle"), ctx), paragraphs };
  }

  // ---------------------------------------------------------------- shapes

  const PH_KINDS = {
    title: "title", ctrTitle: "ctrTitle", subTitle: "subTitle", body: "body", obj: "obj", chart: "chart", tbl: "table", clipArt: "clipArt",
    dgm: "diagram", media: "media", pic: "picture", dt: "date", ftr: "footer", sldNum: "slideNum", hdr: "header", sldImg: "slideImage",
  };

  function xfrmOf(el) {
    if (!el) return null;
    const off = kid(el, "off"), ext = kid(el, "ext");
    if (!off && !ext) return null;
    const x = { x: emuPt(off, "x", 0), y: emuPt(off, "y", 0), w: emuPt(ext, "cx", 0), h: emuPt(ext, "cy", 0) };
    const rot = num(el, "rot", 0) / 60000;
    if (rot) x.rot = rot;
    if (bool(el, "flipH", false)) x.flipH = true;
    if (bool(el, "flipV", false)) x.flipV = true;
    return x;
  }

  function geomOf(spPr) {
    const prst = kid(spPr, "prstGeom");
    if (prst) {
      const adj = {};
      for (const gd of kids(kid(prst, "avLst"), "gd")) {
        const m = /^val\s+(-?[\d.]+)/.exec(attr(gd, "fmla") || "");
        if (m) adj[attr(gd, "name")] = Number(m[1]);
      }
      const names = Object.keys(adj);
      return { kind: "preset", name: attr(prst, "prst") || "rect", adj: names.length ? names.sort().map((k) => adj[k]) : [], adjNamed: adj };
    }
    const cust = kid(spPr, "custGeom");
    if (cust) {
      const paths = kids(kid(cust, "pathLst"), "path").map((p) => ({
        w: pt(num(p, "w", 0)), h: pt(num(p, "h", 0)), fill: attr(p, "fill") || "norm", stroke: bool(p, "stroke", true), d: "", cmds: pathCommands(p),
      }));
      return { kind: "custom", paths };
    }
    return { kind: "preset", name: "rect", adj: [] };
  }

  /** An a:path's commands, in points of its own w×h space: ["M", x, y] … ["A", wR, hR, stAng, swAng] … ["Z"]. */
  function pathCommands(p) {
    const out = [];
    const P = (el) => [emuPt(el, "x", 0), emuPt(el, "y", 0)];
    for (const c of p.c) {
      const pts = kids(c, "pt");
      if (c.n === "moveTo" && pts[0]) out.push(["M", ...P(pts[0])]);
      else if (c.n === "lnTo" && pts[0]) out.push(["L", ...P(pts[0])]);
      else if (c.n === "cubicBezTo" && pts.length >= 3) out.push(["C", ...P(pts[0]), ...P(pts[1]), ...P(pts[2])]);
      else if (c.n === "quadBezTo" && pts.length >= 2) out.push(["Q", ...P(pts[0]), ...P(pts[1])]);
      else if (c.n === "arcTo") out.push(["A", emuPt(c, "wR", 0), emuPt(c, "hR", 0), num(c, "stAng", 0) / 60000, num(c, "swAng", 0) / 60000]);
      else if (c.n === "close") out.push(["Z"]);
    }
    return out;
  }

  function styleRefOf(el) {
    if (!el) return null;
    const r = (n) => {
      const e = kid(el, n);
      return [num(e, "idx", 0), colorIn(e) || { base: { kind: "scheme", slot: "accent1" } }];
    };
    const font = kid(el, "fontRef");
    return { lineRef: r("lnRef"), fillRef: r("fillRef"), effectRef: r("effectRef"), fontRef: [attr(font, "idx") || "none", colorIn(font)] };
  }

  /** The common parts of a shape: its id, name, hidden, placeholder. */
  function baseOf(nv) {
    const c = kid(nv, "cNvPr");
    const nvPr = kid(nv, "nvPr");
    const ph = kid(nvPr, "ph");
    return {
      id: num(c, "id", 0),
      name: attr(c, "name") || "",
      descr: attr(c, "descr") || "",
      hidden: bool(c, "hidden", false),
      ph: ph ? { kind: PH_KINDS[attr(ph, "type") || "obj"] || "body", idx: num(ph, "idx", 0), vertical: attr(ph, "orient") === "vert" } : null,
    };
  }

  /** The shapes of an spTree or a group, in drawing order. */
  async function shapesOf(tree, ctx) {
    const out = [];
    for (const el of tree ? tree.c : []) {
      const s = await shapeOf(el, ctx);
      if (Array.isArray(s)) out.push(...s);
      else if (s) out.push(s);
    }
    return out;
  }

  async function shapeOf(el, ctx) {
    switch (el.n) {
      case "sp": case "cxnSp": {
        const nv = kid(el, el.n === "sp" ? "nvSpPr" : "nvCxnSpPr");
        const spPr = kid(el, "spPr");
        return {
          ...baseOf(nv),
          textBox: bool(kid(nv, "cNvSpPr"), "txBox", false),
          xfrm: xfrmOf(kid(spPr, "xfrm")),
          kind: el.n === "sp" ? { type: "shape" } : { type: "connector" },
          geom: geomOf(spPr),
          fill: fillIn(spPr, ctx),
          line: lineOf(kid(spPr, "ln"), ctx),
          effects: effectsOf(kid(spPr, "effectLst")),
          style: styleRefOf(kid(el, "style")),
          text: textBodyOf(kid(el, "txBody"), ctx),
        };
      }
      case "pic": {
        const nv = kid(el, "nvPicPr");
        const spPr = kid(el, "spPr");
        const fill = pictureFill(kid(el, "blipFill"), ctx);
        const media = kid(kid(nv, "nvPr"), "videoFile") || kid(kid(nv, "nvPr"), "audioFile");
        return {
          ...baseOf(nv),
          xfrm: xfrmOf(kid(spPr, "xfrm")),
          kind: media ? { type: "media", poster: fill } : { type: "picture", fill },
          geom: geomOf(spPr),
          fill: null,
          line: lineOf(kid(spPr, "ln"), ctx),
          effects: effectsOf(kid(spPr, "effectLst")),
          style: styleRefOf(kid(el, "style")),
          text: null,
        };
      }
      case "grpSp": {
        const nv = kid(el, "nvGrpSpPr");
        const pr = kid(el, "grpSpPr");
        const x = kid(pr, "xfrm");
        const xf = xfrmOf(x);
        const chOff = kid(x, "chOff"), chExt = kid(x, "chExt");
        const child = chOff || chExt ? { x: emuPt(chOff, "x", 0), y: emuPt(chOff, "y", 0), w: emuPt(chExt, "cx", 0), h: emuPt(chExt, "cy", 0) } : null;
        return {
          ...baseOf(nv),
          xfrm: xf,
          kind: { type: "group", children: await shapesOf(el, ctx), child: child || (xf ? { x: xf.x, y: xf.y, w: xf.w, h: xf.h } : null) },
          geom: { kind: "preset", name: "rect", adj: [] },
          fill: fillIn(pr, ctx),
          line: null, effects: effectsOf(kid(pr, "effectLst")), style: null, text: null,
        };
      }
      case "graphicFrame": {
        const nv = kid(el, "nvGraphicFramePr");
        const data = kid(el, "graphic", "graphicData");
        const uri = attr(data, "uri") || "";
        const base = { ...baseOf(nv), xfrm: xfrmOf(kid(el, "xfrm")), geom: { kind: "preset", name: "rect", adj: [] }, fill: null, line: null, effects: null, style: null, text: null };
        const tbl = kid(data, "tbl");
        if (tbl) return { ...base, kind: { type: "table", ...tableOf(tbl, ctx) } };
        if (/chart/i.test(uri)) return { ...base, kind: { type: "chart", kind: await chartKind(data, ctx) } };
        if (/diagram/i.test(uri)) return { ...base, kind: { type: "opaque", label: "SmartArt" } };
        return { ...base, kind: { type: "opaque", label: /ole/i.test(uri) ? "Embedded object" : "Object" } };
      }
      case "AlternateContent": {
        // Newer features (ink, 3D models, equations) with a fallback older readers draw.
        const fb = kid(el, "Fallback");
        if (fb) return shapesOf(fb, ctx);
        const ch = kid(el, "Choice");
        return ch ? shapesOf(ch, ctx) : null;
      }
      case "contentPart":
        return { ...{ id: 0, name: "Ink", descr: "", hidden: false, ph: null }, xfrm: null, kind: { type: "ink" }, geom: { kind: "preset", name: "rect", adj: [] }, fill: null, line: null, effects: null, style: null, text: null };
      default:
        return null;
    }
  }

  async function chartKind(data, ctx) {
    const c = kid(data, "chart");
    const id = attr(c, "r:id");
    const rel = id && ctx.rels ? ctx.rels.get(id) : null;
    if (!rel || rel.external) return "chart";
    try {
      const doc = await ctx.pkg.xml(rel.target);
      const plot = kid(doc, "chart", "plotArea");
      const first = plot && plot.c.find((x) => /Chart$/.test(x.n));
      return first ? first.n.replace(/(3D)?Chart$/, "") : "chart";
    } catch {
      return "chart";
    }
  }

  function tableOf(tbl, ctx) {
    const pr = kid(tbl, "tblPr");
    const sid = kid(pr, "tableStyleId");
    const cols = kids(kid(tbl, "tblGrid"), "gridCol").map((c) => emuPt(c, "w", 0));
    const rows = kids(tbl, "tr").map((tr) => ({
      height: emuPt(tr, "h", 0),
      cells: kids(tr, "tc").map((tc) => {
        const tcPr = kid(tc, "tcPr");
        const border = (n) => {
          const l = kid(tcPr, n);
          return l ? lineOf(l, ctx) : null;
        };
        return {
          text: textBodyOf(kid(tc, "txBody"), ctx),
          fill: fillIn(tcPr, ctx),
          borders: [border("lnL"), border("lnR"), border("lnT"), border("lnB")],
          margins: [emuPt(tcPr, "marL", 7.2), emuPt(tcPr, "marR", 7.2), emuPt(tcPr, "marT", 3.6), emuPt(tcPr, "marB", 3.6)],
          anchor: tcPr && tcPr.a.anchor ? ANCHORS[tcPr.a.anchor] || "top" : null,
          gridSpan: num(tc, "gridSpan", 1),
          rowSpan: num(tc, "rowSpan", 1),
          hMerge: bool(tc, "hMerge", false),
          vMerge: bool(tc, "vMerge", false),
        };
      }),
    }));
    return {
      cols, rows, style: sid ? sid.t.trim() : "",
      firstRow: bool(pr, "firstRow", false), firstCol: bool(pr, "firstCol", false), lastRow: bool(pr, "lastRow", false),
      lastCol: bool(pr, "lastCol", false), bandRow: bool(pr, "bandRow", false), bandCol: bool(pr, "bandCol", false),
      background: fillIn(kid(pr, "tblBg") || pr, ctx),
    };
  }

  function backgroundOf(cSld, ctx) {
    const bg = kid(cSld, "bg");
    if (!bg) return null;
    const pr = kid(bg, "bgPr");
    if (pr) {
      const fill = fillIn(pr, ctx);
      return fill ? { kind: "fill", fill } : null;
    }
    const ref = kid(bg, "bgRef");
    if (ref) return { kind: "ref", idx: num(ref, "idx", 1001), color: colorIn(ref) || { base: { kind: "scheme", slot: "bg1" } } };
    return null;
  }

  function colorMapOf(el) {
    if (!el) return null;
    if (el.n === "clrMapOvr") {
      const o = kid(el, "overrideClrMapping");
      return o ? colorMapOf(o) : null;
    }
    const out = [];
    for (const k of ["bg1", "tx1", "bg2", "tx2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink"]) {
      if (el.a[k]) out.push([k, el.a[k]]);
    }
    return out;
  }

  // ---------------------------------------------------------------- theme

  const SLOTS = ["dk1", "lt1", "dk2", "lt2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink"];
  const OFFICE = ["000000", "FFFFFF", "44546A", "E7E6E6", "4472C4", "ED7D31", "A5A5A5", "FFC000", "5B9BD5", "70AD47", "0563C1", "954F72"];

  function themeOf(doc) {
    const el = kid(doc, "themeElements");
    const scheme = kid(el, "clrScheme");
    const colors = SLOTS.map((s, i) => {
      const c = kid(scheme, s);
      const x = c && c.c[0];
      if (x && x.n === "srgbClr") return hexRgba(attr(x, "val"));
      if (x && x.n === "sysClr") return hexRgba(attr(x, "lastClr") || (attr(x, "val") === "window" ? "FFFFFF" : "000000"));
      return hexRgba(OFFICE[i]);
    });
    const fonts = kid(el, "fontScheme");
    const face = (n) => attr(kid(kid(fonts, n), "latin"), "typeface") || "Calibri";
    const fmt = kid(el, "fmtScheme");
    const list = (n) => {
      const l = kid(fmt, n);
      return l ? l.c.map((f) => fillOf(f, null)).filter(Boolean) : [];
    };
    return {
      name: attr(doc, "name") || "",
      colors: { name: attr(scheme, "name") || "", colors },
      fonts: { major: { latin: face("majorFont") }, minor: { latin: face("minorFont") } },
      format: {
        fills: list("fillStyleLst"),
        bgFills: list("bgFillStyleLst"),
        lines: kids(kid(fmt, "lnStyleLst"), "ln").map((l) => lineOf(l, null)),
        effects: kids(kid(fmt, "effectStyleLst"), "effectStyle").map((e) => effectsOf(kid(e, "effectLst")) || {}),
      },
    };
  }

  const defaultTheme = () => ({
    name: "Office", colors: { name: "Office", colors: OFFICE.map(hexRgba) }, fonts: { major: { latin: "Calibri Light" }, minor: { latin: "Calibri" } },
    format: { fills: [], bgFills: [], lines: [], effects: [] },
  });

  // ---------------------------------------------------------------- the presentation

  /**
   * A .pptx file's bytes → DeckCraft's presentation model ({ format: "pptx", presentation }), the pictures named by their
   * part (ppt/media/image1.png) in `fill.media`.
   */
  async function read(bytes) {
    const b = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    const pkg = Package(b);
    const PRES = "ppt/presentation.xml";
    let presName = PRES;
    if (!pkg.has(PRES)) {
      // The main part may live elsewhere: the package's own relationships name it.
      const root = await pkg.rels("");
      const main = relOfType(root, "/officeDocument");
      if (!main || !pkg.has(main.target)) throw new Error("This archive has no ppt/presentation.xml: it isn't a PowerPoint presentation.");
      presName = main.target;
    }
    const pres = await pkg.xml(presName);
    if (!pres || pres.n !== "presentation") throw new Error("ppt/presentation.xml isn't a presentation.");
    const presRels = await pkg.rels(presName);
    const sz = kid(pres, "sldSz");
    const slideSize = { width: emuPt(sz, "cx", 720), height: emuPt(sz, "cy", 540) };
    const nsz = kid(pres, "notesSz");

    const masters = [];
    const masterByPart = new Map();
    const layoutMaster = new Map();
    async function master(part) {
      if (masterByPart.has(part)) return masterByPart.get(part);
      const doc = await pkg.xml(part);
      if (!doc) return null;
      const rels = await pkg.rels(part);
      const ctx = { pkg, rels, part };
      const themeRel = relOfType(rels, "/theme");
      const themeDoc = themeRel ? await pkg.xml(themeRel.target) : null;
      const cSld = kid(doc, "cSld");
      const tx = kid(doc, "txStyles");
      const m = {
        id: part,
        name: attr(cSld, "name") || "",
        theme: themeDoc ? themeOf(themeDoc) : defaultTheme(),
        shapes: await shapesOf(kid(cSld, "spTree"), ctx),
        background: backgroundOf(cSld, ctx),
        titleStyle: listStyleOf(kid(tx, "titleStyle"), ctx),
        bodyStyle: listStyleOf(kid(tx, "bodyStyle"), ctx),
        otherStyle: listStyleOf(kid(tx, "otherStyle"), ctx),
        colorMap: colorMapOf(kid(doc, "clrMap")) || [],
        layouts: [],
      };
      masterByPart.set(part, m);
      masters.push(m);
      return m;
    }
    async function layout(part) {
      if (layoutMaster.has(part)) return layoutMaster.get(part);
      const doc = await pkg.xml(part);
      if (!doc) return null;
      const rels = await pkg.rels(part);
      const mRel = relOfType(rels, "/slideMaster");
      const m = mRel ? await master(mRel.target) : null;
      if (!m) return null;
      const cSld = kid(doc, "cSld");
      const l = {
        id: part,
        name: attr(cSld, "name") || "",
        kind: attr(doc, "type") || "cust",
        shapes: await shapesOf(kid(cSld, "spTree"), { pkg, rels, part }),
        background: backgroundOf(cSld, { pkg, rels, part }),
        showMasterShapes: bool(doc, "showMasterSp", true),
        colorMap: colorMapOf(kid(doc, "clrMapOvr")),
      };
      m.layouts.push(l);
      layoutMaster.set(part, l);
      return l;
    }

    // Masters in the order the presentation lists them (their layouts follow as slides use them).
    for (const m of kids(kid(pres, "sldMasterIdLst"), "sldMasterId")) {
      const rel = presRels.get(attr(m, "r:id"));
      if (rel && !rel.external) await master(rel.target);
    }

    const slides = [];
    for (const s of kids(kid(pres, "sldIdLst"), "sldId")) {
      const rel = presRels.get(attr(s, "r:id"));
      if (!rel || rel.external) continue;
      const part = rel.target;
      const doc = await pkg.xml(part);
      if (!doc) continue;
      const rels = await pkg.rels(part);
      const ctx = { pkg, rels, part };
      const lRel = relOfType(rels, "/slideLayout");
      const l = lRel ? await layout(lRel.target) : null;
      const cSld = kid(doc, "cSld");
      let notes = null;
      const nRel = relOfType(rels, "/notesSlide");
      if (nRel) {
        const nDoc = await pkg.xml(nRel.target);
        const nCtx = { pkg, rels: await pkg.rels(nRel.target), part: nRel.target };
        const body = (await shapesOf(kid(nDoc, "cSld", "spTree"), nCtx)).find((x) => x.ph && x.ph.kind === "body" && x.text);
        notes = body ? body.text : null;
      }
      slides.push({
        id: num(s, "id", slides.length + 256),
        part,
        layout: l ? l.id : null,
        name: attr(cSld, "name") || "",
        shapes: await shapesOf(kid(cSld, "spTree"), ctx),
        background: backgroundOf(cSld, ctx),
        hidden: attr(doc, "show") === "0",
        showMasterShapes: bool(doc, "showMasterSp", true),
        colorMap: colorMapOf(kid(doc, "clrMapOvr")),
        notes,
      });
    }

    return {
      format: "pptx",
      presentation: {
        slideSize,
        notesSize: { width: emuPt(nsz, "cx", 540), height: emuPt(nsz, "cy", 720) },
        slides,
        masters,
        defaultTextStyle: listStyleOf(kid(pres, "defaultTextStyle"), { pkg, rels: presRels, part: presName }),
        firstSlideNumber: num(pres, "firstSlideNum", 1),
      },
    };
  }

  return { read, parseXml, kid, kids, attr, colorOf, resolveTarget, EMU_PER_PT };
});
