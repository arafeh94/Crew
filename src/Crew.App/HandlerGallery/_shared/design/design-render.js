// Draws the design viewer's model (design-core.js) on a 2D canvas, and writes a layer as SVG for export.
// Fills (solid, linear, radial, angular and diamond gradients, pictures), strokes (inside, centre, outside, per side,
// dashed), corner radii, drop and inner shadows, layer and background blur, text (runs, line height, letter spacing,
// case, decoration, alignment, truncation), vectors, booleans, clipping, masks, opacity and blend modes. A layer that
// needs it (opacity over children, a blend mode, a blur, a mask, a boolean) is drawn in its own bitmap first.
// Loaded by the pages (window.CrewDesignRender) and by the node tests (module.exports: the pure parts).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./design-core.js"));
  else root.CrewDesignRender = make(root.CrewDesign);
})(typeof self !== "undefined" ? self : this, function (D) {
  "use strict";

  const { multiply, apply, invert, IDENTITY } = D;

  const COMPOSITE = {
    normal: "source-over", passThrough: "source-over", multiply: "multiply", screen: "screen", overlay: "overlay",
    darken: "darken", lighten: "lighten", colorDodge: "color-dodge", colorBurn: "color-burn", hardLight: "hard-light",
    softLight: "soft-light", difference: "difference", exclusion: "exclusion", hue: "hue", saturation: "saturation",
    color: "color", luminosity: "luminosity", linearBurn: "multiply", linearDodge: "lighter", plusLighter: "lighter", plusDarker: "multiply",
  };
  const compositeOf = (b) => COMPOSITE[b] || "source-over";

  /** The device box [x, y, w, h] of a node-space box drawn through m. */
  const deviceBox = (m, b) => D.boxBounds(multiply(m, D.translate(b[0], b[1])), b[2], b[3]);

  function intersect(a, b) {
    if (!a) return b;
    if (!b) return a;
    const x0 = Math.max(a[0], b[0]), y0 = Math.max(a[1], b[1]);
    const x1 = Math.min(a[0] + a[2], b[0] + b[2]), y1 = Math.min(a[1] + a[3], b[1] + b[3]);
    return x1 > x0 && y1 > y0 ? [x0, y0, x1 - x0, y1 - y0] : null;
  }

  const roundOut = (r) => {
    const x0 = Math.floor(r[0]), y0 = Math.floor(r[1]);
    return [x0, y0, Math.ceil(r[0] + r[2]) - x0, Math.ceil(r[1] + r[3]) - y0];
  };

  /** A path (design-core commands) as a Path2D. */
  function path2d(cmds, P) {
    const p = new P();
    for (const c of cmds || []) {
      switch (c[0]) {
        case "M": p.moveTo(c[1], c[2]); break;
        case "L": p.lineTo(c[1], c[2]); break;
        case "C": p.bezierCurveTo(c[1], c[2], c[3], c[4], c[5], c[6]); break;
        case "Q": p.quadraticCurveTo(c[1], c[2], c[3], c[4]); break;
        case "Z": p.closePath(); break;
      }
    }
    return p;
  }

  /** The text a node draws, laid out (cached on the node until fonts change). */
  function textLayoutOf(n, env) {
    const t = n.text;
    const key = env.fontsVersion();
    if (t._layout && t._layoutKey === key && t._layoutW === n.width) return t._layout;
    const runs = [];
    const base = t.style;
    const chars = t.characters;
    let at = 0;
    for (const r of (t.runs || []).slice().sort((a, b) => a.start - b.start)) {
      if (r.start > at) runs.push({ start: at, end: r.start, style: base });
      runs.push({ start: r.start, end: r.end, style: { ...base, ...r.style } });
      at = Math.max(at, r.end);
    }
    if (at < chars.length || !runs.length) runs.push({ start: at, end: Math.max(at, chars.length), style: base });
    const text = D.applyCase(chars, base.textCase);
    const wrap = t.autoResize !== "widthAndHeight";
    const maxLines = t.autoResize === "truncate" ? Math.max(1, t.maxLines || 1) : t.maxLines || null;
    const layout = D.layoutText(text, runs, { maxWidth: wrap ? n.width : Infinity, maxLines, paragraphSpacing: t.paragraphSpacing }, (s, st) => env.measure(s, st), (st) => env.metrics(st));
    t._layout = layout;
    t._layoutKey = key;
    t._layoutW = n.width;
    return layout;
  }

  // ---------------------------------------------------------------- paints

  /** Sets a gradient's stops (each colour's alpha times the paint's opacity). */
  function addStops(g, stops, alpha) {
    if (!stops || !stops.length) { g.addColorStop(0, "rgba(0,0,0,0)"); return; }
    for (const s of stops) g.addColorStop(Math.max(0, Math.min(1, s.position)), D.rgba(s.color, alpha));
  }

  /** The matrix from the unit circle to a radial / angular / diamond gradient's ellipse, in node space. */
  function gradientFrame(p, w, h) {
    const hd = p.handles || { from: [0.5, 0.5], to: [0.5, 1], width: [1, 0.5] };
    const cx = hd.from[0] * w, cy = hd.from[1] * h;
    return [(hd.to[0] - hd.from[0]) * w, (hd.to[1] - hd.from[1]) * h, (hd.width[0] - hd.from[0]) * w, (hd.width[1] - hd.from[1]) * h, cx, cy];
  }

  /**
   * Fills `area` (a Path2D in node space, its winding) with a paint, the canvas's transform set to m (node → device).
   * w, h: the node's size (gradients and pictures are placed in its box).
   */
  function fillWith(ctx, env, m, area, winding, p, w, h, alpha) {
    if (!p || p.visible === false) return;
    const a = (p.opacity == null ? 1 : p.opacity) * (alpha == null ? 1 : alpha);
    if (a <= 0) return;
    ctx.save();
    ctx.globalCompositeOperation = p.blend && p.blend !== "normal" ? compositeOf(p.blend) : ctx.globalCompositeOperation;
    ctx.setTransform(...m);
    if (p.type === "solid") {
      ctx.fillStyle = D.rgba(p.color, a);
      ctx.fill(area, winding);
    } else if (p.type === "linear") {
      const hd = p.handles || { from: [0.5, 0], to: [0.5, 1] };
      const g = ctx.createLinearGradient(hd.from[0] * w, hd.from[1] * h, hd.to[0] * w, hd.to[1] * h);
      addStops(g, p.stops, a);
      ctx.fillStyle = g;
      ctx.fill(area, winding);
    } else if (p.type === "radial" || p.type === "angular" || p.type === "diamond") {
      const f = gradientFrame(p, w, h);
      if (!invert(f)) { ctx.restore(); return; }
      ctx.clip(area, winding);
      ctx.setTransform(...multiply(m, f));
      const inv = invert(f);
      // The node's box in gradient space, so the fill covers it whatever the ellipse.
      const box = D.boxBounds(inv, w, h);
      const B = [box[0] - 1, box[1] - 1, box[2] + 2, box[3] + 2];
      if (p.type === "radial") {
        const g = ctx.createRadialGradient(0, 0, 0, 0, 0, 1);
        addStops(g, p.stops, a);
        ctx.fillStyle = g;
        ctx.fillRect(...B);
      } else if (p.type === "angular") {
        const g = ctx.createConicGradient ? ctx.createConicGradient(0, 0, 0) : null;
        if (g) {
          addStops(g, p.stops, a);
          ctx.fillStyle = g;
        } else ctx.fillStyle = D.rgba(D.stopColorAt(p.stops, 0.5), a);
        ctx.fillRect(...B);
      } else {
        // Diamond: |u| + |v|, a linear gradient in each quadrant.
        for (const [sx, sy] of [[1, 1], [-1, 1], [-1, -1], [1, -1]]) {
          ctx.save();
          const q = new env.Path2D();
          const far = Math.max(Math.abs(B[0]), Math.abs(B[1]), Math.abs(B[0] + B[2]), Math.abs(B[1] + B[3])) + 1;
          q.rect(sx > 0 ? 0 : -far, sy > 0 ? 0 : -far, far, far);
          ctx.clip(q);
          const g = ctx.createLinearGradient(0, 0, sx * 0.5, sy * 0.5);
          addStops(g, p.stops, a);
          ctx.fillStyle = g;
          ctx.fillRect(...B);
          ctx.restore();
        }
      }
    } else if (p.type === "image") {
      const img = p.image && env.image(p.image.key);
      ctx.clip(area, winding);
      if (!img) {
        ctx.fillStyle = env.placeholder || "rgba(128,128,128,0.25)";
        ctx.fillRect(0, 0, w, h);
      } else {
        ctx.globalAlpha = a;
        drawPicture(ctx, img, p.image, w, h);
      }
    }
    ctx.restore();
  }

  /** A picture in a w×h box as its scale mode says: fill (cover), fit (contain), tile, crop (its own transform), stretch. */
  function drawPicture(ctx, img, o, w, h) {
    const iw = img.width || img.naturalWidth || 1, ih = img.height || img.naturalHeight || 1;
    const mode = o.mode || "fill";
    ctx.imageSmoothingEnabled = true;
    ctx.imageSmoothingQuality = "high";
    if (o.filters) {
      const f = o.filters;
      const parts = [];
      if (f.exposure) parts.push(`brightness(${Math.max(0, 1 + f.exposure)})`);
      if (f.contrast) parts.push(`contrast(${Math.max(0, 1 + f.contrast)})`);
      if (f.saturation) parts.push(`saturate(${Math.max(0, 1 + f.saturation)})`);
      if (parts.length) ctx.filter = parts.join(" ");
    }
    if (mode === "tile") {
      const s = o.scale || 1;
      const pat = ctx.createPattern(img, "repeat");
      if (pat) {
        if (pat.setTransform && typeof DOMMatrix !== "undefined") pat.setTransform(new DOMMatrix([s, 0, 0, s, 0, 0]));
        ctx.fillStyle = pat;
        ctx.fillRect(0, 0, w, h);
      }
      return;
    }
    if (mode === "crop" && o.transform) {
      // The picture's own matrix (from the box's 0–1 space into the picture's): drawn through its inverse.
      const inv = invert(o.transform);
      if (inv) {
        ctx.transform(w, 0, 0, h, 0, 0);
        ctx.transform(...inv);
        ctx.drawImage(img, 0, 0, 1, 1);
        return;
      }
    }
    if (mode === "stretch" || mode === "crop") { ctx.drawImage(img, 0, 0, w, h); return; }
    const k = mode === "fit" ? Math.min(w / iw, h / ih) : Math.max(w / iw, h / ih);
    const dw = iw * k, dh = ih * k;
    const rot = ((o.rotation || 0) % 360 + 360) % 360;
    if (rot) {
      ctx.translate(w / 2, h / 2);
      ctx.rotate((rot * Math.PI) / 180);
      const swap = rot === 90 || rot === 270;
      const k2 = mode === "fit" ? Math.min(w / (swap ? ih : iw), h / (swap ? iw : ih)) : Math.max(w / (swap ? ih : iw), h / (swap ? iw : ih));
      ctx.drawImage(img, (-iw * k2) / 2, (-ih * k2) / 2, iw * k2, ih * k2);
      return;
    }
    ctx.drawImage(img, (w - dw) / 2, (h - dh) / 2, dw, dh);
  }

  /** A paint as a stroke or text style (gradients in node space; pictures as their middle colour's grey). */
  function styleOf(ctx, p, w, h, alpha) {
    const a = (p.opacity == null ? 1 : p.opacity) * (alpha == null ? 1 : alpha);
    if (p.type === "solid") return D.rgba(p.color, a);
    if (p.type === "linear") {
      const hd = p.handles || { from: [0.5, 0], to: [0.5, 1] };
      const g = ctx.createLinearGradient(hd.from[0] * w, hd.from[1] * h, hd.to[0] * w, hd.to[1] * h);
      addStops(g, p.stops, a);
      return g;
    }
    if (p.type === "radial" || p.type === "diamond" || p.type === "angular") {
      const f = gradientFrame(p, w, h);
      const r = Math.max(Math.hypot(f[0], f[1]), Math.hypot(f[2], f[3])) || 1;
      if (p.type === "angular" && ctx.createConicGradient) {
        const g = ctx.createConicGradient(Math.atan2(f[1], f[0]), f[4], f[5]);
        addStops(g, p.stops, a);
        return g;
      }
      const g = ctx.createRadialGradient(f[4], f[5], 0, f[4], f[5], r);
      addStops(g, p.stops, a);
      return g;
    }
    return `rgba(128,128,128,${a})`;
  }

  // ---------------------------------------------------------------- the renderer

  /**
   * env: { Path2D, canvas(w, h) → a canvas (offscreen), image(key) → a drawable or null (null asks for it),
   *   measure(text, style) → px, metrics(style) → { ascent, descent }, font(style) → CSS font, fontsVersion() }.
   */
  function Renderer(env) {
    const P = env.Path2D;
    const paths = new WeakMap(); // node → its Path2Ds

    function shapes(n) {
      let s = paths.get(n);
      if (s && s.w === n.width && s.h === n.height) return s;
      const fills = D.outline(n).map((g) => ({ p: path2d(g.path, P), winding: g.winding || "nonzero", cmds: g.path }));
      const strokes = n.geometry && n.geometry.stroke && n.geometry.stroke.length
        ? null
        : D.strokePath(n).map((g) => ({ p: path2d(g.path, P), closed: g.closed, cmds: g.path }));
      const strokeFill = n.geometry && n.geometry.stroke ? n.geometry.stroke.map((g) => ({ p: path2d(g.path, P), winding: g.winding || "nonzero" })) : null;
      s = { w: n.width, h: n.height, fills, strokes, strokeFill };
      paths.set(n, s);
      return s;
    }

    const visiblePaints = (list) => (list || []).filter((p) => p.visible !== false && (p.opacity == null || p.opacity > 0));

    /** Does the node need its own bitmap (drawn, then put down with its opacity, blend or blur)? */
    function needsLayer(n, model) {
      const blur = (n.effects || []).some((e) => e.visible !== false && e.type === "layerBlur" && e.radius > 0);
      if (blur) return true;
      const kids = n.children && n.children.length;
      const blend = n.blend && n.blend !== "normal" && n.blend !== "passThrough";
      if (blend && kids) return true;
      if (n.opacity < 1) {
        if (kids) return true;
        const count = visiblePaints(n.fills).length + visiblePaints(n.strokes).length;
        if (count > 1 || n.type === "text" || n.type === "boolean") return true;
      }
      return false;
    }

    /**
     * Draws node `id` on ctx. view: the matrix from the node's parent's space to the canvas's pixels. clip: the
     * canvas box that shows (nodes outside it are skipped). backdrop: what background blurs read ({ canvas, dx, dy }).
     */
    function draw(ctx, model, id, view, clip, backdrop) {
      const n = model.nodes.get(id);
      if (!n || !n.visible) return;
      const m = multiply(view, n.transform || IDENTITY);
      const reach = deviceBox(view, localDrawn(model, n));
      if (clip && !intersect(reach, clip)) return;
      if (needsLayer(n, model)) return layered(ctx, model, n, m, reach, clip, backdrop);
      // Not layered: its own opacity goes on its one paint (a layer with children or several paints is layered above).
      body(ctx, model, n, m, clip, backdrop, n.opacity == null ? 1 : n.opacity);
    }

    /** What a node draws, in its parent's space (its drawn bounds brought back from the page). */
    function localDrawn(model, n) {
      const parentAbs = n.parent != null && model.nodes.has(n.parent) ? D.absolute(model, n.parent) : IDENTITY;
      const inv = invert(parentAbs) || IDENTITY;
      const b = D.drawnBounds(model, n.id) || [0, 0, 0, 0];
      return D.boxBounds(multiply(inv, D.translate(b[0], b[1])), b[2], b[3]);
    }

    function layered(ctx, model, n, m, reach, clip, backdrop) {
      const area = intersect(roundOut(D.grow(reach, 2)), clip ? roundOut(D.grow(clip, 64)) : null);
      if (!area || area[2] <= 0 || area[3] <= 0 || area[2] * area[3] > 64e6) {
        if (area) body(ctx, model, n, m, clip, backdrop, n.opacity);
        return;
      }
      const layer = env.canvas(area[2], area[3]);
      const lc = layer.getContext("2d");
      const shift = D.translate(-area[0], -area[1]);
      const lclip = clip ? intersect([clip[0] - area[0], clip[1] - area[1], clip[2], clip[3]], [0, 0, area[2], area[3]]) : [0, 0, area[2], area[3]];
      const lback = backdrop ? { canvas: backdrop.canvas, dx: backdrop.dx + area[0], dy: backdrop.dy + area[1] } : { canvas: ctx.canvas, dx: area[0], dy: area[1] };
      body(lc, model, n, multiply(shift, m), lclip, lback, 1);
      ctx.save();
      ctx.setTransform(1, 0, 0, 1, 0, 0);
      ctx.globalAlpha *= n.opacity == null ? 1 : n.opacity;
      ctx.globalCompositeOperation = compositeOf(n.blend);
      const blur = (n.effects || []).find((e) => e.visible !== false && e.type === "layerBlur" && e.radius > 0);
      if (blur) ctx.filter = `blur(${((blur.radius / 2) * D.maxScale(m)).toFixed(2)}px)`;
      ctx.drawImage(layer, area[0], area[1]);
      ctx.restore();
      env.release(layer);
    }

    /** The node itself: shadows, fills, inner shadows, its children (clipped), strokes. alpha: its opacity when not layered. */
    function body(ctx, model, n, m, clip, backdrop, alpha) {
      const s = shapes(n);
      const fills = visiblePaints(n.fills);
      const effects = (n.effects || []).filter((e) => e.visible !== false);
      const own = n.type !== "group" && n.type !== "boolean";
      const a = alpha == null ? 1 : alpha;

      // Shadows behind.
      for (const e of effects) if (e.type === "dropShadow") dropShadow(ctx, model, n, m, s, e, fills, clip, a);
      // Background blur: what's behind, blurred, inside the shape.
      for (const e of effects) if (e.type === "backgroundBlur" && e.radius > 0 && own && s.fills.length) backgroundBlur(ctx, n, m, s, e, backdrop);

      if (n.type === "boolean") booleanFill(ctx, model, n, m, fills, a);
      else if (n.type === "text") drawText(ctx, n, m, fills, a);
      else if (own && fills.length) for (const p of fills) for (const f of s.fills) fillWith(ctx, env, m, f.p, f.winding, p, n.width, n.height, a);

      for (const e of effects) if (e.type === "innerShadow" && own) innerShadow(ctx, n, m, s, e, a);

      if (n.children && n.children.length && n.type !== "boolean") {
        ctx.save();
        let cclip = clip;
        if (n.clip && s.fills.length) {
          ctx.setTransform(...m);
          for (const f of s.fills) ctx.clip(f.p, f.winding);
          ctx.setTransform(1, 0, 0, 1, 0, 0);
          cclip = intersect(clip, deviceBox(m, [0, 0, n.width, n.height]));
        }
        if (a < 1) ctx.globalAlpha *= a;
        if (cclip !== null || !n.clip) children(ctx, model, n, m, cclip, backdrop);
        ctx.restore();
      }

      strokeNode(ctx, model, n, m, s, a);
    }

    function children(ctx, model, n, m, clip, backdrop) {
      const kids = n.layout && n.layout.reverseZ ? n.children.slice().reverse() : n.children;
      for (let i = 0; i < kids.length; i++) {
        const c = model.nodes.get(kids[i]);
        if (!c) continue;
        if (c.mask && c.visible) {
          // A mask hides what comes after it (until the next mask) outside its shape.
          let j = i + 1;
          while (j < kids.length && !(model.nodes.get(kids[j]) || {}).mask) j++;
          masked(ctx, model, c, kids.slice(i + 1, j), m, clip, backdrop);
          i = j - 1;
          continue;
        }
        draw(ctx, model, kids[i], m, clip, backdrop);
      }
    }

    function masked(ctx, model, mask, ids, m, clip, backdrop) {
      const boxes = ids.map((id) => model.nodes.get(id)).filter((c) => c && c.visible).map((c) => deviceBox(m, localDrawn(model, c)));
      const all = D.unionBounds(boxes);
      const mb = deviceBox(m, localDrawn(model, mask));
      const area = intersect(intersect(all && roundOut(all), roundOut(mb)), clip ? roundOut(D.grow(clip, 2)) : null);
      if (!area) return;
      const content = env.canvas(area[2], area[3]);
      const cc = content.getContext("2d");
      const shift = multiply(D.translate(-area[0], -area[1]), m);
      for (const id of ids) draw(cc, model, id, shift, [0, 0, area[2], area[3]], backdrop);
      const alpha = env.canvas(area[2], area[3]);
      const ac = alpha.getContext("2d");
      const mm = multiply(shift, mask.transform || IDENTITY);
      if (mask.maskType === "vector" || mask.maskType === "outline") {
        const s = shapes(mask);
        ac.setTransform(...mm);
        ac.fillStyle = "#000";
        for (const f of s.fills) ac.fill(f.p, f.winding);
      } else {
        const was = mask.mask;
        body(ac, model, mask, mm, [0, 0, area[2], area[3]], backdrop, 1);
        mask.mask = was;
        if (mask.maskType === "luminance") luminanceToAlpha(ac, area[2], area[3]);
      }
      cc.save();
      cc.setTransform(1, 0, 0, 1, 0, 0);
      cc.globalCompositeOperation = "destination-in";
      cc.drawImage(alpha, 0, 0);
      cc.restore();
      ctx.save();
      ctx.setTransform(1, 0, 0, 1, 0, 0);
      ctx.drawImage(content, area[0], area[1]);
      ctx.restore();
      env.release(content);
      env.release(alpha);
    }

    function luminanceToAlpha(c, w, h) {
      const img = c.getImageData(0, 0, w, h);
      const d = img.data;
      for (let i = 0; i < d.length; i += 4) {
        const l = (0.2126 * d[i] + 0.7152 * d[i + 1] + 0.0722 * d[i + 2]) / 255;
        d[i + 3] = Math.round(l * d[i + 3]);
      }
      c.putImageData(img, 0, 0);
    }

    /** A boolean's result as alpha (each operand's outline combined by the operation), then filled with its paints. */
    function booleanFill(ctx, model, n, m, fills, a) {
      if (!fills.length) return;
      if (n.geometry && n.geometry.fill && n.geometry.fill.length) {
        const s = shapes(n);
        for (const p of fills) for (const f of s.fills) fillWith(ctx, env, m, f.p, f.winding, p, n.width, n.height, a);
        return;
      }
      const reach = roundOut(deviceBox(m, [0, 0, n.width, n.height]));
      if (!reach[2] || !reach[3] || reach[2] * reach[3] > 64e6) return;
      const area = reach;
      const shift = multiply(D.translate(-area[0], -area[1]), m);
      const maskCanvas = env.canvas(area[2], area[3]);
      const mc = maskCanvas.getContext("2d");
      operandAlpha(mc, model, n, shift);
      const paint = env.canvas(area[2], area[3]);
      const pc = paint.getContext("2d");
      const box = new P();
      box.rect(-1, -1, n.width + 2, n.height + 2);
      for (const p of fills) fillWith(pc, env, shift, box, "nonzero", p, n.width, n.height, a);
      pc.setTransform(1, 0, 0, 1, 0, 0);
      pc.globalCompositeOperation = "destination-in";
      pc.drawImage(maskCanvas, 0, 0);
      ctx.save();
      ctx.setTransform(1, 0, 0, 1, 0, 0);
      ctx.drawImage(paint, area[0], area[1]);
      ctx.restore();
      env.release(maskCanvas);
      env.release(paint);
    }

    /** Draws a node's shape as opaque alpha (booleans combine their operands). m: node space → canvas. */
    function operandAlpha(c, model, n, m) {
      if (!n.visible) return;
      if (n.type === "boolean" || n.type === "group") {
        const op = n.type === "group" ? "union" : (n.shape && n.shape.op) || "union";
        const kids = n.children.map((id) => model.nodes.get(id)).filter((k) => k && k.visible);
        kids.forEach((k, i) => {
          const km = multiply(m, k.transform || IDENTITY);
          if (i === 0 || op === "union") { c.globalCompositeOperation = "source-over"; operandAlpha(c, model, k, km); return; }
          // Each later operand: drawn alone, then combined.
          const tmp = env.canvas(c.canvas.width, c.canvas.height);
          const tc = tmp.getContext("2d");
          operandAlpha(tc, model, k, km);
          c.save();
          c.setTransform(1, 0, 0, 1, 0, 0);
          c.globalCompositeOperation = op === "subtract" ? "destination-out" : op === "intersect" ? "destination-in" : "xor";
          c.drawImage(tmp, 0, 0);
          c.restore();
          env.release(tmp);
        });
        c.globalCompositeOperation = "source-over";
        return;
      }
      const s = shapes(n);
      c.save();
      c.setTransform(...m);
      c.fillStyle = "#000";
      if (n.type === "text") drawText(c, n, m, [{ type: "solid", color: { r: 0, g: 0, b: 0, a: 1 }, opacity: 1 }], 1);
      else for (const f of s.fills) c.fill(f.p, f.winding);
      if (n.shape && (n.shape.kind === "line" || (n.shape.kind === "vector" && !s.fills.length)) && n.stroke) {
        c.lineWidth = n.stroke.weight;
        c.strokeStyle = "#000";
        for (const st of s.strokes || []) c.stroke(st.p);
      }
      c.restore();
    }

    // ---------------------------------------------------------------- effects

    function shadowSource(n, s) {
      if (n.type === "text" || n.type === "group" || n.type === "boolean") return null;
      if (!s.fills.length) return null;
      return s.fills;
    }

    function dropShadow(ctx, model, n, m, s, e, fills, clip, a) {
      const src = shadowSource(n, s);
      const k = D.maxScale(m);
      const [ox, oy] = [m[0] * e.offset[0] + m[2] * e.offset[1], m[1] * e.offset[0] + m[3] * e.offset[1]];
      if (!src || (!fills.length && n.children && n.children.length)) {
        contentShadow(ctx, model, n, m, e, ox, oy, k, clip, a);
        return;
      }
      const FAR = 100000;
      ctx.save();
      // Not behind the shape itself (unless asked): the shadow is cut out where the shape is.
      if (!e.showBehind) {
        const cut = new P();
        cut.rect(-FAR, -FAR, FAR * 2, FAR * 2);
        ctx.setTransform(...m);
        const inv = invert(m);
        if (inv) {
          const big = D.boxBounds(inv, ctx.canvas.width, ctx.canvas.height);
          const bp = new P();
          bp.rect(big[0] - 10, big[1] - 10, big[2] + 20, big[3] + 20);
          for (const f of src) bp.addPath(f.p);
          ctx.clip(bp, "evenodd");
        }
      }
      ctx.setTransform(m[0], m[1], m[2], m[3], m[4] - FAR, m[5]);
      ctx.shadowColor = D.rgba(e.color, a);
      ctx.shadowBlur = e.radius * k;
      ctx.shadowOffsetX = ox + FAR;
      ctx.shadowOffsetY = oy;
      ctx.fillStyle = "#000";
      ctx.globalCompositeOperation = compositeOf(e.blend);
      for (const f of src) ctx.fill(f.p, f.winding);
      if (e.spread > 0) {
        ctx.lineWidth = e.spread * 2;
        ctx.lineJoin = "round";
        ctx.strokeStyle = "#000";
        for (const f of src) ctx.stroke(f.p);
      }
      ctx.restore();
    }

    /** A shadow of whatever a node draws (a frame without fills, a group, text): drawn alone, then put down shadowed. */
    function contentShadow(ctx, model, n, m, e, ox, oy, k, clip, a) {
      const reach = deviceBox(m, [0, 0, n.width, n.height]);
      const r = D.unionBounds([reach, ...(n.children || []).map((c) => model.nodes.get(c)).filter(Boolean).map((c) => deviceBox(m, localDrawnChild(model, n, c)))]);
      if (!r) return;
      const area = intersect(roundOut(D.grow(r, 2)), clip ? roundOut(D.grow(clip, e.radius * k * 2 + Math.abs(ox) + Math.abs(oy) + 4)) : null);
      if (!area || area[2] * area[3] > 32e6) return;
      const layer = env.canvas(area[2], area[3]);
      const lc = layer.getContext("2d");
      const noShadow = { ...n, effects: (n.effects || []).filter((x) => x.type !== "dropShadow") };
      body(lc, model, noShadow, multiply(D.translate(-area[0], -area[1]), m), [0, 0, area[2], area[3]], null, 1);
      const sh = env.canvas(area[2], area[3]);
      const sc = sh.getContext("2d");
      const FAR = 100000;
      sc.shadowColor = D.rgba(e.color, a);
      sc.shadowBlur = e.radius * k;
      sc.shadowOffsetX = ox + FAR;
      sc.shadowOffsetY = oy;
      sc.drawImage(layer, -FAR, 0);
      if (!e.showBehind) {
        sc.shadowColor = "transparent";
        sc.globalCompositeOperation = "destination-out";
        sc.drawImage(layer, 0, 0);
      }
      ctx.save();
      ctx.setTransform(1, 0, 0, 1, 0, 0);
      ctx.drawImage(sh, area[0], area[1]);
      ctx.restore();
      env.release(layer);
      env.release(sh);
    }

    function localDrawnChild(model, parent, c) {
      const b = D.drawnBounds(model, c.id) || [0, 0, 0, 0];
      const inv = invert(D.absolute(model, parent.id)) || IDENTITY;
      return D.boxBounds(multiply(inv, D.translate(b[0], b[1])), b[2], b[3]);
    }

    function innerShadow(ctx, n, m, s, e, a) {
      if (!s.fills.length) return;
      const k = D.maxScale(m);
      const [ox, oy] = [m[0] * e.offset[0] + m[2] * e.offset[1], m[1] * e.offset[0] + m[3] * e.offset[1]];
      const FAR = 100000;
      ctx.save();
      ctx.setTransform(...m);
      for (const f of s.fills) ctx.clip(f.p, f.winding);
      // Everything outside the shape, far away, its shadow falling back inside.
      const ring = new P();
      const B = Math.max(n.width, n.height) * 4 + 100 + (e.radius + Math.abs(e.offset[0]) + Math.abs(e.offset[1]) + Math.abs(e.spread)) * 4;
      ring.rect(-B, -B, n.width + B * 2, n.height + B * 2);
      for (const f of s.fills) ring.addPath(f.p);
      ctx.setTransform(m[0], m[1], m[2], m[3], m[4] - FAR, m[5]);
      ctx.shadowColor = D.rgba(e.color, a);
      ctx.shadowBlur = e.radius * k;
      ctx.shadowOffsetX = ox + FAR;
      ctx.shadowOffsetY = oy;
      ctx.fillStyle = "#000";
      ctx.globalCompositeOperation = compositeOf(e.blend);
      ctx.fill(ring, "evenodd");
      if (e.spread > 0) {
        ctx.lineWidth = e.spread * 2;
        ctx.strokeStyle = "#000";
        for (const f of s.fills) ctx.stroke(f.p);
      }
      ctx.restore();
    }

    function backgroundBlur(ctx, n, m, s, e, backdrop) {
      const k = D.maxScale(m);
      const src = backdrop ? backdrop.canvas : ctx.canvas;
      const dx = backdrop ? backdrop.dx : 0, dy = backdrop ? backdrop.dy : 0;
      if (!src || !src.width) return;
      ctx.save();
      ctx.setTransform(...m);
      for (const f of s.fills) ctx.clip(f.p, f.winding);
      ctx.setTransform(1, 0, 0, 1, 0, 0);
      ctx.filter = `blur(${((e.radius / 2) * k).toFixed(2)}px)`;
      try { ctx.drawImage(src, -dx, -dy); } catch { /* a canvas it can't read */ }
      ctx.restore();
    }

    // ---------------------------------------------------------------- strokes

    function strokeNode(ctx, model, n, m, s, a) {
      const strokes = visiblePaints(n.strokes);
      if (!strokes.length || !n.stroke || n.type === "group") return;
      const st = n.stroke;
      if (s.strokeFill && s.strokeFill.length) {
        // The file's own outline of the stroke (a .fig's): filled.
        for (const p of strokes) for (const f of s.strokeFill) fillWith(ctx, env, m, f.p, f.winding, p, n.width, n.height, a);
        return;
      }
      if (n.type === "text") return textStroke(ctx, n, m, strokes, a);
      if (st.sides && (!n.shape || n.shape.kind === "rect") && n.type !== "boolean") return sideStrokes(ctx, n, m, strokes, a);
      const weight = st.weight;
      if (!(weight > 0)) return;
      const list = n.type === "boolean" ? booleanStrokePaths(model, n) : s.strokes;
      for (const p of strokes) {
        for (const sp of list) {
          ctx.save();
          ctx.setTransform(...m);
          ctx.globalCompositeOperation = p.blend && p.blend !== "normal" ? compositeOf(p.blend) : ctx.globalCompositeOperation;
          const align = sp.closed ? st.align : "center";
          let w = weight;
          if (align === "inside") {
            ctx.clip(sp.p, "nonzero");
            w = weight * 2;
          } else if (align === "outside") {
            const inv = invert(m);
            const big = inv ? D.boxBounds(inv, ctx.canvas.width, ctx.canvas.height) : [-1e5, -1e5, 2e5, 2e5];
            const out = new P();
            out.rect(big[0] - weight * 4, big[1] - weight * 4, big[2] + weight * 8, big[3] + weight * 8);
            out.addPath(sp.p);
            ctx.clip(out, "evenodd");
            w = weight * 2;
          }
          ctx.lineWidth = w;
          ctx.lineJoin = st.join === "round" ? "round" : st.join === "bevel" ? "bevel" : "miter";
          ctx.miterLimit = st.miterLimit || 4;
          const cap = st.capStart && st.capStart !== "none" ? st.capStart : st.capEnd;
          ctx.lineCap = cap === "round" ? "round" : cap === "square" ? "square" : "butt";
          if (st.dashes && st.dashes.length) ctx.setLineDash(st.dashes.map((d) => (align === "center" ? d : d)));
          ctx.strokeStyle = styleOf(ctx, p, n.width, n.height, a);
          ctx.stroke(sp.p);
          ctx.restore();
        }
      }
    }

    function booleanStrokePaths(model, n) {
      const out = [];
      const walk = (node, mm) => {
        for (const id of node.children || []) {
          const c = model.nodes.get(id);
          if (!c || !c.visible) continue;
          const cm = multiply(mm, c.transform || IDENTITY);
          if (c.type === "boolean" || c.type === "group") walk(c, cm);
          else for (const g of D.outline(c)) out.push({ p: path2d(D.transformPath(g.path, cm), P), closed: true });
        }
      };
      walk(n, IDENTITY);
      return out;
    }

    /** Strokes with a weight per side (a frame's top border only): each side a band, inside, centred or outside. */
    function sideStrokes(ctx, n, m, strokes, a) {
      const [t, r, b, l] = n.stroke.sides;
      const w = n.width, h = n.height;
      const off = (k) => (n.stroke.align === "inside" ? 0 : n.stroke.align === "outside" ? k : k / 2);
      const bands = new P();
      if (t > 0) bands.rect(-off(l) * 0, -off(t), w, t);
      if (b > 0) bands.rect(0, h - b + off(b), w, b);
      if (l > 0) bands.rect(-off(l), 0, l, h);
      if (r > 0) bands.rect(w - r + off(r), 0, r, h);
      ctx.save();
      if (n.radii && n.radii.some((v) => v) && n.stroke.align === "inside") {
        ctx.setTransform(...m);
        ctx.clip(path2d(D.rectPath(w, h, n.radii), P));
      }
      for (const p of strokes) fillWith(ctx, env, m, bands, "nonzero", p, w, h, a);
      ctx.restore();
    }

    // ---------------------------------------------------------------- text

    function drawText(ctx, n, m, fills, a) {
      const t = n.text;
      if (!t) return;
      if (t.glyphs && t.glyphs.length) return drawGlyphs(ctx, n, m, fills, a);
      const L = textLayoutOf(n, env);
      const w = n.width, h = n.height;
      const dy = t.alignV === "center" ? (h - L.height) / 2 : t.alignV === "bottom" ? h - L.height : 0;
      ctx.save();
      ctx.setTransform(...m);
      ctx.textBaseline = "alphabetic";
      for (let li = 0; li < L.lines.length; li++) {
        const line = L.lines[li];
        let dx = t.alignH === "center" ? (w - line.width) / 2 : t.alignH === "right" ? w - line.width : 0;
        if (t.autoResize === "widthAndHeight" && t.alignH !== "left") dx = t.alignH === "center" ? (w - line.width) / 2 : w - line.width;
        let extra = 0, spaces = 0;
        if (t.alignH === "justified" && !line.paragraphEnd && li < L.lines.length - 1) {
          spaces = line.pieces.filter((pc) => /^\s+$/.test(pc.text) && pc.x + pc.width < line.width).length;
          extra = spaces ? (w - line.width) / spaces : 0;
          dx = 0;
        }
        let shift = 0;
        for (const pc of line.pieces) {
          if (pc.x >= line.width && /^\s+$/.test(pc.text)) continue;
          const st = pc.style;
          ctx.font = env.font(st);
          if ("letterSpacing" in ctx) ctx.letterSpacing = `${D.letterSpacingPx(st)}px`;
          if ("fontVariantCaps" in ctx) ctx.fontVariantCaps = st.textCase === "smallCaps" ? "small-caps" : "normal";
          const paints = st.fills && st.fills.length ? visiblePaints(st.fills) : fills;
          const x = dx + pc.x + shift, y = dy + line.baseline;
          for (const p of paints) {
            ctx.fillStyle = styleOf(ctx, p, w, h, a);
            ctx.fillText(pc.text, x, y);
            if (st.decoration === "underline" || st.decoration === "strikethrough") {
              const th = Math.max(1 / D.maxScale(m), st.size / 14);
              const ly = st.decoration === "underline" ? y + st.size * 0.12 : y - st.size * 0.3;
              ctx.fillRect(x, ly, pc.width, th);
            }
          }
          if (extra && /^\s+$/.test(pc.text)) shift += extra;
        }
      }
      ctx.restore();
    }

    function textStroke(ctx, n, m, strokes, a) {
      const t = n.text;
      if (!t || t.glyphs) return;
      const L = textLayoutOf(n, env);
      const dy = t.alignV === "center" ? (n.height - L.height) / 2 : t.alignV === "bottom" ? n.height - L.height : 0;
      ctx.save();
      ctx.setTransform(...m);
      ctx.lineWidth = n.stroke.weight * (n.stroke.align === "center" ? 1 : 2);
      ctx.lineJoin = "round";
      for (const line of L.lines) {
        const dx = t.alignH === "center" ? (n.width - line.width) / 2 : t.alignH === "right" ? n.width - line.width : 0;
        for (const pc of line.pieces) {
          ctx.font = env.font(pc.style);
          if ("letterSpacing" in ctx) ctx.letterSpacing = `${D.letterSpacingPx(pc.style)}px`;
          for (const p of strokes) {
            ctx.strokeStyle = styleOf(ctx, p, n.width, n.height, a);
            ctx.strokeText(pc.text, dx + pc.x, dy + line.baseline);
          }
        }
      }
      ctx.restore();
    }

    /** A .fig's text drawn from its own glyph outlines (as Figma laid it out). */
    function drawGlyphs(ctx, n, m, fills, a) {
      const t = n.text;
      let cache = paths.get(t);
      if (!cache) {
        cache = t.glyphs.map((g) => ({ p: path2d(g.path, P), style: g.style }));
        paths.set(t, cache);
      }
      for (const g of cache) {
        const paints = g.style && g.style.fills && g.style.fills.length ? visiblePaints(g.style.fills) : fills;
        for (const p of paints) fillWith(ctx, env, m, g.p, "nonzero", p, n.width, n.height, a);
      }
      for (const d of t.decorations || []) {
        const p = new P();
        for (const r of d.rects) p.rect(r[0], r[1], r[2], r[3]);
        for (const pt of fills) fillWith(ctx, env, m, p, "nonzero", pt, n.width, n.height, a);
      }
    }

    // ---------------------------------------------------------------- hit testing

    /** Is the page point (x, y) on node n's own drawing? (its outline; its box for text, frames and images) */
    function hits(ctx, model, n, x, y, slop) {
      const m = D.absolute(model, n.id);
      const inv = invert(m);
      if (!inv) return false;
      const [lx, ly] = apply(inv, x, y);
      const k = (slop || 0) / D.maxScale(m);
      if (n.type === "text" || D.CONTAINERS.has(n.type) || n.type === "image") return lx >= -k && ly >= -k && lx <= n.width + k && ly <= n.height + k;
      const s = shapes(n);
      ctx.save();
      ctx.setTransform(1, 0, 0, 1, 0, 0);
      let hit = false;
      for (const f of s.fills) if (ctx.isPointInPath(f.p, lx, ly, f.winding)) { hit = true; break; }
      if (!hit && n.stroke && visiblePaints(n.strokes).length) {
        ctx.lineWidth = Math.max(n.stroke.weight || 1, 0) + k * 2;
        for (const sp of s.strokes || []) if (ctx.isPointInStroke(sp.p, lx, ly)) { hit = true; break; }
      }
      if (!hit && !s.fills.length && (n.shape && (n.shape.kind === "line" || n.shape.kind === "vector"))) {
        ctx.lineWidth = Math.max(4, (n.stroke && n.stroke.weight) || 1) + k * 2;
        for (const sp of s.strokes || []) if (ctx.isPointInStroke(sp.p, lx, ly)) { hit = true; break; }
      }
      ctx.restore();
      return hit;
    }

    return { draw, hits, shapes, textLayout: (n) => textLayoutOf(n, env), operandAlpha };
  }

  // ---------------------------------------------------------------- SVG export

  const esc = (s) => String(s == null ? "" : s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
  // Everything written into the SVG's attributes is a real number, a word from a fixed list, or escaped: the file's own
  // values (a stroke's join, a picture's address) never end an attribute, so an exported .svg carries no markup of theirs.
  const num = (v) => {
    const r = Math.round(Number(v) * 1000) / 1000;
    return !Number.isFinite(r) || Object.is(r, -0) ? "0" : String(r);
  };
  const JOINS = new Set(["miter", "round", "bevel"]);
  const blendOf = (b) => (typeof b === "string" && Object.prototype.hasOwnProperty.call(SVG_BLEND, b) ? SVG_BLEND[b] : null);
  const mat = (m) => `matrix(${m.map(num).join(" ")})`;

  const SVG_BLEND = { multiply: "multiply", screen: "screen", overlay: "overlay", darken: "darken", lighten: "lighten", colorDodge: "color-dodge", colorBurn: "color-burn", hardLight: "hard-light", softLight: "soft-light", difference: "difference", exclusion: "exclusion", hue: "hue", saturation: "saturation", color: "color", luminosity: "luminosity" };

  /**
   * A layer as an SVG document: its drawn box in page space at 1×. opts: { images: Map(key → data URL), font(style) →
   * family list, layout(n) → the text layout (the canvas renderer's) }. Text stays text (with its fonts).
   */
  function toSvg(model, id, opts) {
    const o = opts || {};
    const root = model.nodes.get(id);
    if (!root) return "";
    const box = D.drawnBounds(model, id) || [0, 0, 1, 1];
    const defs = [];
    let uid = 0;
    const nid = (p) => `${p}${++uid}`;
    const parentAbs = root.parent != null && model.nodes.has(root.parent) ? D.absolute(model, root.parent) : IDENTITY;
    const view = multiply(D.translate(-box[0], -box[1]), parentAbs);

    function paintRef(p, w, h) {
      const a = p.opacity == null ? 1 : p.opacity;
      if (p.type === "solid") return { fill: D.hex(p.color), opacity: (p.color.a == null ? 1 : p.color.a) * a };
      const stops = (p.stops || []).map((s) => `<stop offset="${num(s.position)}" stop-color="${D.hex(s.color)}" stop-opacity="${num((s.color.a == null ? 1 : s.color.a) * a)}"/>`).join("");
      const gid = nid("g");
      if (p.type === "linear") {
        const hd = p.handles || { from: [0.5, 0], to: [0.5, 1] };
        defs.push(`<linearGradient id="${esc(gid)}" gradientUnits="userSpaceOnUse" x1="${num(hd.from[0] * w)}" y1="${num(hd.from[1] * h)}" x2="${num(hd.to[0] * w)}" y2="${num(hd.to[1] * h)}">${stops}</linearGradient>`);
        return { fill: `url(#${gid})`, opacity: 1 };
      }
      if (p.type === "radial" || p.type === "diamond" || p.type === "angular") {
        const f = gradientFrame(p, w, h);
        defs.push(`<radialGradient id="${esc(gid)}" gradientUnits="userSpaceOnUse" cx="0" cy="0" r="1" gradientTransform="${mat(f)}">${stops}</radialGradient>`);
        return { fill: `url(#${gid})`, opacity: 1 };
      }
      if (p.type === "image" && p.image && o.images && o.images.get(p.image.key)) {
        const pid = nid("p");
        const ar = p.image.mode === "fit" ? "xMidYMid meet" : p.image.mode === "stretch" ? "none" : "xMidYMid slice";
        defs.push(`<pattern id="${esc(pid)}" patternUnits="userSpaceOnUse" width="${num(w)}" height="${num(h)}"><image href="${esc(o.images.get(p.image.key))}" width="${num(w)}" height="${num(h)}" preserveAspectRatio="${esc(ar)}"/></pattern>`);
        return { fill: `url(#${pid})`, opacity: a };
      }
      return { fill: "#808080", opacity: 0.25 * a };
    }

    function effectsFilter(n) {
      const fx = (n.effects || []).filter((e) => e.visible !== false);
      if (!fx.length) return "";
      const parts = [];
      let last = "SourceGraphic";
      const merges = [];
      for (const e of fx) {
        if (e.type === "dropShadow") {
          const r = nid("s");
          parts.push(`<feDropShadow dx="${num(e.offset[0])}" dy="${num(e.offset[1])}" stdDeviation="${num(e.radius / 2)}" flood-color="${D.hex(e.color)}" flood-opacity="${num(e.color.a == null ? 1 : e.color.a)}" result="${r}" in="SourceAlpha"/>`);
          merges.push(r);
        } else if (e.type === "layerBlur") {
          parts.push(`<feGaussianBlur in="${last}" stdDeviation="${num(e.radius / 2)}" result="blur"/>`);
          last = "blur";
        }
      }
      if (!parts.length) return "";
      const fid = nid("f");
      // Shadows go under the layer (each a drop shadow of its alpha alone: the layer is merged on top).
      const shadowOnly = merges.map((r) => `<feMergeNode in="${r}"/>`).join("");
      defs.push(`<filter id="${fid}" x="-50%" y="-50%" width="200%" height="200%" color-interpolation-filters="sRGB">${parts.join("")}<feMerge>${shadowOnly}<feMergeNode in="${last}"/></feMerge></filter>`);
      return ` filter="url(#${fid})"`;
    }

    function shapeSvg(n) {
      const out = [];
      const w = n.width, h = n.height;
      const outline = D.outline(n);
      const fills = (n.fills || []).filter((p) => p.visible !== false);
      if (n.type === "text") out.push(textSvg(n, fills));
      else if (n.type !== "group" && n.type !== "boolean") {
        for (const p of fills) {
          const r = paintRef(p, w, h);
          for (const g of outline) out.push(`<path d="${esc(D.svgPath(g.path))}" fill="${esc(r.fill)}"${r.opacity < 1 ? ` fill-opacity="${num(r.opacity)}"` : ""}${g.winding === "evenodd" ? ' fill-rule="evenodd"' : ""}/>`);
        }
      } else if (n.type === "boolean" && fills.length) {
        // Booleans: the operands' union (exact for union; the others are cut from the first with an even-odd fill).
        const all = [];
        const walk = (node, m) => {
          for (const cid of node.children || []) {
            const c = model.nodes.get(cid);
            if (!c || !c.visible) continue;
            const cm = multiply(m, c.transform || IDENTITY);
            if (c.type === "boolean" || c.type === "group") walk(c, cm);
            else for (const g of D.outline(c)) all.push(D.svgPath(D.transformPath(g.path, cm)));
          }
        };
        if (n.geometry && n.geometry.fill) for (const g of n.geometry.fill) all.push(D.svgPath(g.path));
        else walk(n, IDENTITY);
        const rule = n.shape && n.shape.op !== "union" ? ' fill-rule="evenodd"' : "";
        for (const p of fills) {
          const r = paintRef(p, w, h);
          out.push(`<path d="${esc(all.join(""))}" fill="${esc(r.fill)}"${r.opacity < 1 ? ` fill-opacity="${num(r.opacity)}"` : ""}${rule}/>`);
        }
      }
      return out.join("");
    }

    function strokeSvg(n) {
      const strokes = (n.strokes || []).filter((p) => p.visible !== false);
      if (!strokes.length || !n.stroke || n.type === "group" || n.type === "text") return "";
      const st = n.stroke;
      const out = [];
      for (const p of strokes) {
        const r = paintRef(p, n.width, n.height);
        for (const sp of D.strokePath(n)) {
          const d = esc(D.svgPath(sp.path));
          const align = sp.closed ? st.align : "center";
          const w = align === "center" ? st.weight : st.weight * 2;
          let clip = "";
          if (align !== "center") {
            const cid = nid("c");
            if (align === "inside") defs.push(`<clipPath id="${cid}"><path d="${d}"/></clipPath>`);
            else defs.push(`<mask id="${cid}" maskUnits="userSpaceOnUse" x="-100000" y="-100000" width="200000" height="200000"><rect x="-100000" y="-100000" width="200000" height="200000" fill="#fff"/><path d="${d}" fill="#000"/></mask>`);
            clip = align === "inside" ? ` clip-path="url(#${cid})"` : ` mask="url(#${cid})"`;
          }
          const cap = st.capStart && st.capStart !== "none" ? st.capStart : st.capEnd;
          const join = JOINS.has(st.join) ? st.join : "miter";
          out.push(`<path d="${d}" fill="none" stroke="${esc(r.fill)}"${r.opacity < 1 ? ` stroke-opacity="${num(r.opacity)}"` : ""} stroke-width="${num(w)}"`
            + `${join !== "miter" ? ` stroke-linejoin="${join}"` : ""}${cap === "round" || cap === "square" ? ` stroke-linecap="${cap}"` : ""}`
            + `${Array.isArray(st.dashes) && st.dashes.length ? ` stroke-dasharray="${st.dashes.map(num).join(" ")}"` : ""}${clip}/>`);
        }
      }
      return out.join("");
    }

    function textSvg(n, fills) {
      const t = n.text;
      const L = o.layout ? o.layout(n) : null;
      if (!L) return "";
      const fill = fills[0] && fills[0].type === "solid" ? fills[0] : null;
      const dy = t.alignV === "center" ? (n.height - L.height) / 2 : t.alignV === "bottom" ? n.height - L.height : 0;
      const out = [];
      for (const line of L.lines) {
        const dx = t.alignH === "center" ? (n.width - line.width) / 2 : t.alignH === "right" ? n.width - line.width : 0;
        for (const pc of line.pieces) {
          if (/^\s+$/.test(pc.text)) continue;
          const st = pc.style;
          const { weight, italic } = D.weightOf(st.styleName, st.weight);
          const pf = st.fills && st.fills[0] && st.fills[0].type === "solid" ? st.fills[0] : fill;
          const color = pf ? D.hex(pf.color) : "#000000";
          const op = pf ? (pf.color.a == null ? 1 : pf.color.a) * (pf.opacity == null ? 1 : pf.opacity) : 1;
          const ls = D.letterSpacingPx(st);
          const fam = o.font ? o.font(st) : `'${st.family}'`;
          out.push(`<text x="${num(dx + pc.x)}" y="${num(dy + line.baseline)}" font-family="${esc(fam)}" font-size="${num(st.size)}" font-weight="${num(weight) === "0" ? 400 : num(weight)}"`
            + `${italic ? ' font-style="italic"' : ""}${ls ? ` letter-spacing="${num(ls)}"` : ""} fill="${esc(color)}"${op < 1 ? ` fill-opacity="${num(op)}"` : ""}`
            + `${st.decoration === "underline" ? ' text-decoration="underline"' : st.decoration === "strikethrough" ? ' text-decoration="line-through"' : ""} xml:space="preserve">${esc(pc.text)}</text>`);
        }
      }
      return out.join("");
    }

    function nodeSvg(id2, top) {
      const n = model.nodes.get(id2);
      if (!n || !n.visible || n.mask) return "";
      const attrs = [`transform="${mat(top ? multiply(view, n.transform || IDENTITY) : n.transform || IDENTITY)}"`];
      if (n.opacity < 1) attrs.push(`opacity="${num(n.opacity)}"`);
      if (blendOf(n.blend)) attrs.push(`style="mix-blend-mode:${blendOf(n.blend)}"`);
      const filter = effectsFilter(n);
      let kids = "";
      if (n.children && n.children.length && n.type !== "boolean") {
        kids = n.children.map((c) => nodeSvg(c, false)).join("");
        if (n.clip) {
          const cid = nid("c");
          defs.push(`<clipPath id="${cid}">${D.outline(n).map((g) => `<path d="${esc(D.svgPath(g.path))}"/>`).join("")}</clipPath>`);
          kids = `<g clip-path="url(#${cid})">${kids}</g>`;
        }
      }
      return `<g ${attrs.join(" ")}${filter}>${shapeSvg(n)}${kids}${strokeSvg(n)}</g>`;
    }

    const body = nodeSvg(id, true);
    const w = Math.max(1, Math.ceil(box[2])), h = Math.max(1, Math.ceil(box[3]));
    return `<svg xmlns="http://www.w3.org/2000/svg" width="${w}" height="${h}" viewBox="0 0 ${w} ${h}" fill="none">`
      + `${defs.length ? `<defs>${defs.join("")}</defs>` : ""}${body}</svg>`;
  }

  return { Renderer, toSvg, path2d, intersect, roundOut, deviceBox, compositeOf, gradientFrame };
});
