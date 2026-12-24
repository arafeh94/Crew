// Figma files (.fig) for the design viewer: the document fig-kiwi.js decodes (Figma's nodeChanges) turned into the
// viewer's model (_shared/design/design-core.js). Pages are the canvases; an instance's layers are its main
// component's, with the instance's overrides and the sizes Figma worked out for it (derivedSymbolData), as Figma draws
// them; shapes take Figma's own geometry (fillGeometry, strokeGeometry), vectors their network; text is laid out again
// from its characters and styles, or drawn from Figma's own glyph outlines when the file has them. Styles and
// variables come from the file's internal canvas.
// A .fig has no room for Crew's comments: they live beside it, in "<name>.fig.comments.json" (format "crew-comments",
// version 1), which changeSidecar() writes (only the change it's asked for: other threads and fields stay as written).
// Loaded by the FigCraft viewer page for .fig files (window.CrewFigLoader) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./fig-kiwi.js"), require("../_shared/design/design-core.js"), require("../_shared/design/design-play.js"));
  else root.CrewFigLoader = make(root.CrewFigKiwi, root.CrewDesign, root.CrewDesignPlay);
})(typeof self !== "undefined" ? self : this, function (K, D, Play) {
  "use strict";

  // ---------------------------------------------------------------- values

  const lower = (s) => String(s == null ? "" : s).toLowerCase();
  /** "SPACE_BETWEEN" → "spaceBetween". */
  const camel = (s) => lower(s).replace(/_+([a-z0-9])/g, (m, c) => c.toUpperCase());
  const guid = (g) => (g && typeof g === "object" && g.sessionID != null ? `${g.sessionID}:${g.localID}` : null);
  const num = (v, d) => (Number.isFinite(Number(v)) && v != null ? Number(v) : d);

  const color = (c) => (c && typeof c === "object" ? { r: num(c.r, 0), g: num(c.g, 0), b: num(c.b, 0), a: num(c.a, 1) } : null);

  const BLENDS = new Set(["normal", "passThrough", "multiply", "screen", "overlay", "darken", "lighten", "colorDodge", "colorBurn",
    "hardLight", "softLight", "difference", "exclusion", "hue", "saturation", "color", "luminosity", "linearBurn", "linearDodge"]);
  const blend = (v, d) => {
    const b = camel(v || d || "NORMAL");
    return BLENDS.has(b) ? b : d ? camel(d) : "normal";
  };

  /** Figma's matrix (m00 m01 m02 / m10 m11 m12) as the model's [a, b, c, d, e, f]. */
  const matrix = (t) => (t && typeof t === "object"
    ? [num(t.m00, 1), num(t.m10, 0), num(t.m01, 0), num(t.m11, 1), num(t.m02, 0), num(t.m12, 0)]
    : [1, 0, 0, 1, 0, 0]);

  // ---------------------------------------------------------------- the prototype (design-play.js says what it takes)

  const EASINGS = {
    LINEAR: "linear", IN_CUBIC: "easeIn", OUT_CUBIC: "easeOut", INOUT_CUBIC: "easeInOut", IN_BACK_CUBIC: "easeInBack",
    OUT_BACK_CUBIC: "easeOutBack", INOUT_BACK_CUBIC: "easeInOutBack", GENTLE_SPRING: "gentle",
  };
  const TRIGGERS = {
    ON_CLICK: "click", MOUSE_DOWN: "down", MOUSE_UP: "up", ON_PRESS: "press", ON_HOVER: "hover", MOUSE_IN: "enter", MOUSE_ENTER: "enter",
    MOUSE_OUT: "leave", MOUSE_LEAVE: "leave", DRAG: "drag", AFTER_TIMEOUT: "delay", ON_KEY_DOWN: "key",
  };
  const FUNCTIONS = {
    ADDITION: "add", SUBTRACTION: "subtract", MULTIPLY: "multiply", DIVIDE: "divide", NEGATE: "negate", EQUALS: "equals", NOT_EQUAL: "notEqual",
    LESS_THAN: "less", LESS_THAN_OR_EQUAL: "lessOrEqual", GREATER_THAN: "greater", GREATER_THAN_OR_EQUAL: "greaterOrEqual", AND: "and", OR: "or", NOT: "not",
  };
  const BINDS = {
    VISIBLE: "visible", TEXT_DATA: "characters", OPACITY: "opacity", WIDTH: "width", HEIGHT: "height", CORNER_RADIUS: "cornerRadius",
    RECTANGLE_TOP_LEFT_CORNER_RADIUS: "radii/0", RECTANGLE_TOP_RIGHT_CORNER_RADIUS: "radii/1", RECTANGLE_BOTTOM_RIGHT_CORNER_RADIUS: "radii/2",
    RECTANGLE_BOTTOM_LEFT_CORNER_RADIUS: "radii/3", STROKE_WEIGHT: "strokeWeight", FONT_SIZE: "fontSize", STACK_SPACING: "gap",
    STACK_PADDING_TOP: "padding/0", STACK_PADDING_RIGHT: "padding/1", STACK_PADDING_BOTTOM: "padding/2", STACK_PADDING_LEFT: "padding/3",
  };
  const aliasOf = (v) => (v && v.alias && v.alias.guid ? guid(v.alias.guid) : null);

  /** The variables a layer's fields and colours follow, by the names design-play.js uses. */
  function binds(r) {
    const out = {};
    for (const e of (r.variableConsumptionMap && r.variableConsumptionMap.entries) || []) {
      const id = e && e.variableData && aliasOf(e.variableData.value);
      if (id && BINDS[e.variableField]) out[BINDS[e.variableField]] = id;
    }
    for (const [list, name] of [[r.fillPaints, "fills"], [r.strokePaints, "strokes"]]) {
      (list || []).forEach((p, i) => { const id = p && p.colorVar && aliasOf(p.colorVar.value); if (id) out[`${name}/${i}`] = id; });
    }
    return out;
  }

  function modes(r) {
    const list = (r.variableModeBySetMap && r.variableModeBySetMap.entries) || [];
    if (!list.length) return null;
    const out = {};
    for (const e of list) if (e.variableSetID && guid(e.variableSetID.guid)) out[guid(e.variableSetID.guid)] = guid(e.variableModeID);
    return out;
  }

  /** A variable's data or an expression over them. */
  function expression(d, depth) {
    const v = d && d.value;
    if (!v || depth > 32) return null;
    if (aliasOf(v)) return { variable: aliasOf(v) };
    if (v.expressionValue) {
      const e = v.expressionValue, args = e.expressionArguments || [];
      if (e.expressionFunction === "VAR_MODE_LOOKUP") return { variable: args[0] && aliasOf(args[0].value), mode: args[1] && args[1].value ? args[1].value.textValue : null };
      return { op: FUNCTIONS[e.expressionFunction] || "", args: args.map((x) => expression(x, depth + 1)) };
    }
    if (v.colorValue) return { value: color(v.colorValue) };
    if (v.textValue != null) return { value: String(v.textValue) };
    if (v.textDataValue) return { value: String(v.textDataValue.characters || "") };
    // A zero or false may be left out of the file: the data's type says which it is.
    if (d.dataType === "BOOLEAN" || v.boolValue != null) return { value: !!v.boolValue };
    if (d.dataType === "FLOAT" || v.floatValue != null) return { value: num(v.floatValue, 0) };
    return null;
  }

  /** Figma's transition ("PUSH_FROM_RIGHT", "MOVE_OUT_TO_LEFT", "DISSOLVE") with the way things move ("left"). */
  function transitionOf(a) {
    const type = String(a.transitionType || "");
    const m = /^(PUSH|MOVE|SLIDE)_(FROM|OUT_TO)_(LEFT|RIGHT|TOP|BOTTOM)$/.exec(type);
    const ms = num(a.transitionDuration, 0) * 1000, easing = (a.easingType === "CUSTOM_CUBIC" && Play.curve("bezier", a.easingFunction)) || EASINGS[a.easingType] || "easeOut";
    if (!m) return Play.transition(!type || type === "INSTANT_TRANSITION" ? null : type === "SMART_ANIMATE" ? "smartAnimate" : "dissolve", null, ms, easing);
    const other = { LEFT: "right", RIGHT: "left", TOP: "bottom", BOTTOM: "top" };
    const kind = m[1] === "PUSH" ? "push" : lower(m[1]) + (m[2] === "FROM" ? "In" : "Out");
    return Play.transition(kind, m[2] === "FROM" ? other[m[3]] : lower(m[3]), ms, easing);
  }

  /** place(id): how a frame opens as a popup (Figma keeps that on the frame). */
  function actions(list, place, depth) {
    const out = [];
    for (const a of Array.isArray(list) ? list : []) {
      if (!a) continue;
      const dest = guid(a.transitionNodeID), how = a.connectionType, nav = a.navigationType || "NAVIGATE";
      if (how === "INTERNAL_NODE" && dest) {
        const transition = transitionOf(a);
        if (nav === "NAVIGATE") out.push({ type: "navigate", dest, keepScroll: !!a.transitionPreserveScroll, transition });
        else if (nav === "OVERLAY" || nav === "SWAP") {
          const p = place(dest), at = a.overlayRelativePosition;
          out.push({ type: nav === "SWAP" ? "swap" : "overlay", dest, transition, place: { ...p, offset: p.position === "manual" && at ? [num(at.x, 0), num(at.y, 0)] : null } });
        } else if (nav === "SCROLL_TO") out.push({ type: "scroll", dest, offset: [0, 0], transition });
        else if (nav === "SWAP_STATE") out.push({ type: "state", dest, transition });
      } else if (how === "BACK") out.push({ type: "back", transition: transitionOf(a) });
      else if (how === "CLOSE") out.push({ type: "close" });
      else if (how === "URL" && a.connectionURL) out.push({ type: "url", url: String(a.connectionURL) });
      else if (how === "SET_VARIABLE" && a.targetVariable && a.targetVariable.id) out.push({ type: "set", variable: guid(a.targetVariable.id.guid), expr: expression(a.targetVariableData, 0) });
      else if (how === "SET_VARIABLE_MODE" && a.targetVariableSetID) out.push({ type: "mode", collection: guid(a.targetVariableSetID.guid), mode: guid(a.targetVariableModeID) });
      else if (how === "CONDITIONAL" && depth < 32) {
        out.push({ type: "if", blocks: (a.conditionalActions || []).map((b) => ({ when: b.condition ? expression(b.condition, 0) || { value: false } : null, actions: actions(b.actions, place, depth + 1) })) });
      }
    }
    return out;
  }

  /** A layer's prototypeInteractions → the links Crew plays. */
  function links(list, place) {
    const out = [];
    for (const i of Array.isArray(list) ? list : []) {
      if (!i || i.isDeleted) continue;
      const e = i.event || {}, on = TRIGGERS[e.interactionType || "ON_CLICK"], k = e.keyTrigger;
      const key = on === "key" && k && (k.triggerDevice == null || k.triggerDevice === "KEYBOARD") ? Play.keyCoded(k.keyCodes) : null;
      if (!on || (on === "key" && !key)) continue;
      const todo = actions(i.actions, place, 0);
      if (todo.length) out.push({ on, ms: Play.delay(num(e.transitionTimeout, 0) * 1000), key, actions: todo });
    }
    return out;
  }

  const hexOf = (bytes) => Array.from(bytes || [], (b) => b.toString(16).padStart(2, "0")).join("");

  // ---------------------------------------------------------------- paints and effects

  const GRADIENTS = { GRADIENT_LINEAR: "linear", GRADIENT_RADIAL: "radial", GRADIENT_ANGULAR: "angular", GRADIENT_DIAMOND: "diamond" };
  const SCALE_MODES = { FILL: "fill", FIT: "fit", TILE: "tile", STRETCH: "stretch" };

  function paint(p) {
    if (!p || typeof p !== "object") return null;
    const base = { visible: p.visible !== false, opacity: num(p.opacity, 1), blend: blend(p.blendMode) };
    if (p.type === "SOLID") return { ...base, type: "solid", color: color(p.color) || { r: 0, g: 0, b: 0, a: 1 } };
    if (GRADIENTS[p.type]) {
      // The paint's transform takes the layer's 0–1 box into the gradient's own space, where a linear gradient runs
      // from (0, 0.5) to (1, 0.5) and the others sit on the circle around (0.5, 0.5): its handles are those points
      // taken back into the box.
      const m = matrix(p.transform);
      const inv = D.invert(m) || [1, 0, 0, 1, 0, 0];
      const at = (x, y) => D.apply(inv, x, y);
      const linear = p.type === "GRADIENT_LINEAR";
      return {
        ...base,
        type: GRADIENTS[p.type],
        stops: (p.stops || []).map((s) => ({ position: num(s.position, 0), color: color(s.color) || { r: 0, g: 0, b: 0, a: 1 } })).sort((a, b) => a.position - b.position),
        handles: linear ? { from: at(0, 0.5), to: at(1, 0.5), width: at(0, 1) } : { from: at(0.5, 0.5), to: at(1, 0.5), width: at(0.5, 1) },
      };
    }
    if (p.type === "IMAGE") {
      const mode = SCALE_MODES[p.imageScaleMode] || "fill";
      const t = matrix(p.transform);
      const crop = mode === "stretch" && p.transform && !(t[0] === 1 && t[1] === 0 && t[2] === 0 && t[3] === 1 && t[4] === 0 && t[5] === 0);
      const f = p.paintFilter && typeof p.paintFilter === "object" ? p.paintFilter : null;
      return {
        ...base, type: "image",
        image: {
          key: p.image && p.image.hash ? hexOf(p.image.hash) : "",
          mode: crop ? "crop" : mode,
          transform: crop ? t : null,
          scale: num(p.scale, 1),
          rotation: num(p.rotation, 0),
          filters: f ? { exposure: num(f.exposure, 0), contrast: num(f.contrast, 0), saturation: num(f.saturation, 0) } : null,
        },
      };
    }
    return { ...base, type: "other", raw: p.type };
  }
  const paints = (list) => (Array.isArray(list) ? list.map(paint).filter(Boolean) : []);

  const EFFECTS = { DROP_SHADOW: "dropShadow", INNER_SHADOW: "innerShadow", FOREGROUND_BLUR: "layerBlur", BACKGROUND_BLUR: "backgroundBlur" };
  function effect(e) {
    if (!e || typeof e !== "object" || !EFFECTS[e.type]) return null;
    return {
      type: EFFECTS[e.type],
      visible: e.visible !== false,
      color: color(e.color) || { r: 0, g: 0, b: 0, a: 0.25 },
      offset: e.offset ? [num(e.offset.x, 0), num(e.offset.y, 0)] : [0, 0],
      radius: num(e.radius, 0),
      spread: num(e.spread, 0),
      blend: blend(e.blendMode),
      showBehind: !!e.showShadowBehindNode,
    };
  }

  /** A list of numbers as decoded (a typed array, fig-kiwi.js) or as anything else: plain numbers, [] when it isn't one. */
  const numbers = (x) => (Array.isArray(x) || ArrayBuffer.isView(x) ? Array.from(x, Number) : []);
  const JOINS = new Set(["miter", "round", "bevel"]);
  const CAPS = { NONE: "none", ROUND: "round", SQUARE: "square", ARROW_LINES: "arrowLines", ARROW_EQUILATERAL: "arrowEquilateral" };
  function stroke(n) {
    const sides = n.borderStrokeWeightsIndependent
      ? [num(n.borderTopWeight, 0), num(n.borderRightWeight, 0), num(n.borderBottomWeight, 0), num(n.borderLeftWeight, 0)]
      : null;
    return {
      weight: num(n.strokeWeight, 1),
      align: ({ INSIDE: "inside", OUTSIDE: "outside" })[n.strokeAlign] || "center",
      join: JOINS.has(camel(n.strokeJoin || "MITER")) ? camel(n.strokeJoin || "MITER") : "miter",
      capStart: CAPS[n.strokeCap] || "none",
      capEnd: CAPS[n.strokeCap] || "none",
      miterLimit: num(n.miterLimit, 4),
      dashes: numbers(n.dashPattern),
      sides,
    };
  }

  // ---------------------------------------------------------------- text

  const LETTER_UNITS = { PIXELS: "px", PERCENT: "percent", RAW: "percent" };

  /** A NodeChange's type fields (or a style override's, on top of `base`) as the model's text style. */
  function textStyle(n, base) {
    const b = base || {};
    const lh = n.lineHeight;
    let lineHeight = b.lineHeight || { unit: "auto", value: null };
    if (lh && typeof lh === "object") {
      const v = num(lh.value, 0);
      if (lh.units === "PIXELS") lineHeight = { unit: "px", value: v };
      else if (lh.units === "RAW") lineHeight = { unit: "percent", value: v * 100 };
      else lineHeight = v === 100 || !v ? { unit: "auto", value: null } : { unit: "percent", value: v };
    }
    const ls = n.letterSpacing;
    const letterSpacing = ls && typeof ls === "object"
      ? { unit: LETTER_UNITS[ls.units] || "percent", value: ls.units === "RAW" ? num(ls.value, 0) * 100 : num(ls.value, 0) }
      : b.letterSpacing || { unit: "percent", value: 0 };
    return {
      family: n.fontName && n.fontName.family != null ? String(n.fontName.family) : b.family || "",
      styleName: n.fontName && n.fontName.style != null ? String(n.fontName.style) : b.styleName || "Regular",
      weight: null,
      size: n.fontSize != null ? num(n.fontSize, 12) : b.size || 12,
      lineHeight,
      letterSpacing,
      decoration: n.textDecoration ? lower(n.textDecoration) : b.decoration || "none",
      textCase: n.textCase ? camel(n.textCase) : b.textCase || "original",
      fills: Array.isArray(n.fillPaints) && base ? paints(n.fillPaints) : b.fills || null,
      link: null,
      styleId: b.styleId || null,
    };
  }

  /** Commands from a Figma path blob: [cmd u8][float32 LE …]: 0 close, 1 move, 2 line, 3 quadratic, 4 cubic. */
  function commands(blob, map) {
    const out = [];
    if (!blob || !blob.length) return out;
    const dv = new DataView(blob.buffer, blob.byteOffset, blob.byteLength);
    const f = (at) => dv.getFloat32(at, true);
    const pt = (at) => (map ? map(f(at), f(at + 4)) : [f(at), f(at + 4)]);
    let i = 0;
    while (i < blob.length) {
      const c = blob[i++];
      if (c === 0) out.push(["Z"]);
      else if (c === 1 && i + 8 <= blob.length) { out.push(["M", ...pt(i)]); i += 8; }
      else if (c === 2 && i + 8 <= blob.length) { out.push(["L", ...pt(i)]); i += 8; }
      else if (c === 3 && i + 16 <= blob.length) { out.push(["Q", ...pt(i), ...pt(i + 8)]); i += 16; }
      else if (c === 4 && i + 24 <= blob.length) { out.push(["C", ...pt(i), ...pt(i + 8), ...pt(i + 16)]); i += 24; }
      else break; // not a path command: what came before is kept
    }
    return out;
  }

  /**
   * Figma's own glyph outlines for a text layer (derivedTextData): [{ path }] in the layer's space, or null when the
   * file has none or they don't land inside the layer (the text is then laid out again instead). A glyph is drawn at
   * its position and font size; its outline is per em, y up, as font outlines are (checked on the glyphs themselves).
   */
  function glyphsOf(d, blobs, w, h) {
    const list = d && Array.isArray(d.glyphs) ? d.glyphs : null;
    if (!list || !list.length) return null;
    const raw = [];
    for (const g of list) {
      const blob = blobs[g.commandsBlob];
      if (!blob || !g.position) continue;
      const cmds = commands(blob.bytes || blob);
      if (cmds.length) raw.push({ g, cmds, box: D.pathBounds(cmds) });
    }
    if (!raw.length) return null;
    const boxes = raw.map((x) => x.box).filter(Boolean);
    if (!boxes.length) return null;
    const heights = boxes.map((b) => b[3]).sort((a, b) => a - b);
    const em = heights[heights.length >> 1] < 2; // per em (0–1), else already in pixels
    const centre = boxes.reduce((s, b) => s + b[1] + b[3] / 2, 0) / boxes.length;
    const up = em ? centre > 0 : centre < 0; // most of a glyph sits above its baseline
    const out = [];
    for (const { g, cmds } of raw) {
      const size = em ? num(g.fontSize, 1) : 1;
      const px = num(g.position.x, 0), py = num(g.position.y, 0);
      const map = (x, y) => [px + x * size, py + (up ? -y : y) * size];
      out.push({ path: cmds.map((c) => (c[0] === "Z" ? c : [c[0], ...pairs(c.slice(1)).flatMap(([x, y]) => map(x, y))])) });
    }
    const all = D.unionBounds(out.map((x) => D.pathBounds(x.path)).filter(Boolean));
    if (!all || all[0] < -w * 0.5 - 4 || all[1] < -h * 0.5 - 4 || all[0] + all[2] > w * 1.5 + 4 || all[1] + all[3] > h * 1.5 + 4) return null;
    return out;
  }

  const pairs = (a) => {
    const out = [];
    for (let i = 0; i + 1 < a.length; i += 2) out.push([a[i], a[i + 1]]);
    return out;
  };

  /** A vector network blob → the model's network ({ vertices, segments, regions }); null when it can't be read. */
  function network(blob) {
    if (!blob || blob.length < 12) return null;
    try {
      const dv = new DataView(blob.buffer, blob.byteOffset, blob.byteLength);
      let i = 0;
      const u = () => { const v = dv.getUint32(i, true); i += 4; return v; };
      const f = () => { const v = dv.getFloat32(i, true); i += 4; return v; };
      const nv = u(), ns = u(), nr = u();
      if (nv > 1e6 || ns > 1e6 || nr > 1e5) return null;
      const vertices = [];
      for (let k = 0; k < nv; k++) { u(); vertices.push({ x: f(), y: f() }); }
      const segments = [];
      for (let k = 0; k < ns; k++) {
        u();
        const a = u(), ta = [f(), f()], b = u(), tb = [f(), f()];
        segments.push({ a, b, ta, tb });
      }
      const regions = [];
      for (let k = 0; k < nr; k++) {
        const winding = u() & 1 ? "nonzero" : "evenodd"; // the style's id, shifted left, over the winding bit
        const nl = u();
        const loops = [];
        for (let l = 0; l < nl; l++) {
          const n = u();
          const loop = [];
          for (let s = 0; s < n; s++) loop.push(u());
          loops.push(loop);
        }
        regions.push({ winding, loops });
      }
      return { vertices, segments, regions };
    } catch {
      return null;
    }
  }

  // ---------------------------------------------------------------- layout

  const ALIGN = { MIN: "min", CENTER: "center", MAX: "max", SPACE_BETWEEN: "spaceBetween", SPACE_EVENLY: "spaceEvenly", BASELINE: "baseline", STRETCH: "stretch" };
  function layout(n) {
    if (!n.stackMode || n.stackMode === "NONE") return null;
    return {
      mode: camel(n.stackMode),
      wrap: n.stackWrap === "WRAP",
      gap: num(n.stackSpacing, 0),
      crossGap: num(n.stackCounterSpacing, 0),
      padding: [num(n.stackVerticalPadding, 0), num(n.stackPaddingRight, num(n.stackHorizontalPadding, 0)), num(n.stackPaddingBottom, num(n.stackVerticalPadding, 0)), num(n.stackHorizontalPadding, 0)],
      mainAlign: ALIGN[n.stackPrimaryAlignItems] || "min",
      crossAlign: ALIGN[n.stackCounterAlignItems] || "min",
      strokesIncluded: !!n.bordersTakeSpace,
      reverseZ: !!n.stackReverseZIndex,
    };
  }

  function childLayout(n, parent) {
    const own = layout(n);
    const hugMain = own && n.stackPrimarySizing && n.stackPrimarySizing !== "FIXED";
    const hugCross = own && n.stackCounterSizing && n.stackCounterSizing !== "FIXED";
    let h = "fixed", v = "fixed";
    if (own) {
      if (own.mode === "horizontal") { if (hugMain) h = "hug"; if (hugCross) v = "hug"; } else { if (hugMain) v = "hug"; if (hugCross) h = "hug"; }
    }
    if (n.type === "TEXT") {
      if (n.textAutoResize === "WIDTH_AND_HEIGHT") { h = "hug"; v = "hug"; } else if (n.textAutoResize === "HEIGHT") v = "hug";
    }
    const pl = parent ? layout(parent) : null;
    if (pl) {
      const grow = num(n.stackChildPrimaryGrow, 0) > 0;
      const stretch = n.stackChildAlignSelf === "STRETCH";
      if (pl.mode === "horizontal") { if (grow) h = "fill"; if (stretch) v = "fill"; } else { if (grow) v = "fill"; if (stretch) h = "fill"; }
    }
    if (!own && !pl && n.type !== "TEXT") return null;
    return { sizingH: h, sizingV: v, absolute: n.stackPositioning === "ABSOLUTE" };
  }

  const H_CONSTRAINTS = { MIN: "left", CENTER: "center", MAX: "right", STRETCH: "leftRight", SCALE: "scale" };
  const V_CONSTRAINTS = { MIN: "top", CENTER: "center", MAX: "bottom", STRETCH: "topBottom", SCALE: "scale" };

  // ---------------------------------------------------------------- the model

  const TYPES = {
    FRAME: "frame", GROUP: "group", SYMBOL: "component", INSTANCE: "instance", RECTANGLE: "rectangle", ROUNDED_RECTANGLE: "rectangle",
    ELLIPSE: "ellipse", STAR: "star", REGULAR_POLYGON: "polygon", LINE: "line", VECTOR: "vector", BOOLEAN_OPERATION: "boolean",
    TEXT: "text", SECTION: "section", SLICE: "slice",
  };
  const SKIP = new Set(["DOCUMENT", "CANVAS", "VARIABLE", "VARIABLE_SET", "VARIABLE_OVERRIDE", "MODULE", "CODE_LIBRARY", "CODE_FILE", "CODE_COMPONENT"]);

  /** What an override changed, in the model's words (Inspect lists them on the instance). */
  const OVERRIDE_FIELDS = {
    textData: "characters", fillPaints: "fills", strokePaints: "strokes", effects: "effects", visible: "visible", opacity: "opacity",
    fontName: "style", fontSize: "style", lineHeight: "style", letterSpacing: "style", textCase: "style", textDecoration: "style",
    styleIdForText: "style", cornerRadius: "corners", rectangleTopLeftCornerRadius: "corners", strokeWeight: "stroke", name: "name",
    stackMode: "layout", stackSpacing: "layout", stackHorizontalPadding: "layout", stackVerticalPadding: "layout",
    overriddenSymbolID: "Component", styleIdForFill: "fills", styleIdForEffect: "effects", blendMode: "Blend",
  };
  function overridden(o) {
    if (!o) return [];
    const out = new Set();
    for (const k of Object.keys(o)) if (OVERRIDE_FIELDS[k]) out.add(OVERRIDE_FIELDS[k]);
    return [...out];
  }

  /** Figma adds "#12:3" to a property's name to tell it apart; people read the name without it. */
  const propName = (s) => String(s || "").replace(/#\d+:\d+$/, "");

  /**
   * The decoded file (fig-kiwi's open()) → the model. `threads`: the comments from the file beside it. `images`: a
   * picture's bytes by its key (the file's images/<sha1>).
   */
  function toModel(file, threads, images) {
    const msg = file.message || {};
    const blobs = Array.isArray(msg.blobs) ? msg.blobs.map((b) => (b && b.bytes ? b.bytes : b)) : [];
    const warnings = [];
    const raws = new Map(); // guid → NodeChange
    const kids = new Map(); // guid → [guid] in order
    for (const nc of msg.nodeChanges || []) {
      const id = guid(nc.guid);
      if (!id || nc.phase === "REMOVED") continue;
      raws.set(id, nc);
    }
    for (const [id, nc] of raws) {
      const p = nc.parentIndex && guid(nc.parentIndex.guid);
      if (!p) continue;
      if (!kids.has(p)) kids.set(p, []);
      kids.get(p).push(id);
    }
    const position = (id) => String((raws.get(id).parentIndex || {}).position || "");
    for (const list of kids.values()) list.sort((a, b) => (position(a) < position(b) ? -1 : position(a) > position(b) ? 1 : 0));
    const keyOf = (nc) => guid(nc.overrideKey) || guid(nc.guid);

    // Component property definitions by id, with the one a variant's points back to (parentPropDefId).
    const defs = new Map();
    for (const nc of raws.values()) for (const d of nc.componentPropDefs || []) { const id = guid(d.id); if (id) defs.set(id, d); }
    const rootDef = (id) => {
      let at = id, d = defs.get(at), guard = 0;
      while (d && d.parentPropDefId && guard++ < 8) { at = guid(d.parentPropDefId); d = defs.get(at); }
      return at;
    };
    const defOf = (id) => defs.get(rootDef(id)) || defs.get(id);
    const valueOf = (v) => {
      if (!v || typeof v !== "object") return v;
      if (v.textValue && typeof v.textValue === "object") return String(v.textValue.characters || "");
      if (v.boolValue != null) return !!v.boolValue;
      if (v.guidValue) return guid(v.guidValue);
      return null;
    };

    const nodes = new Map();
    let unknown = 0;

    /** How a frame opens as a popup: where, over what, and whether a click outside closes it. */
    function placeOf(id) {
      const r = raws.get(id) || {}, bg = r.overlayBackgroundAppearance || {};
      return {
        position: camel(r.overlayPositionType || "CENTER"), offset: null, anchor: "screen",
        closeOutside: r.overlayBackgroundInteraction === "CLOSE_ON_CLICK_OUTSIDE",
        background: bg.backgroundType === "SOLID_COLOR" ? color(bg.backgroundColor) : null,
      };
    }

    function convert(nc, id, parentId, pageId, ctx) {
      // ctx: the instance being drawn ({ top, path, over, derived, assign }) or null for the file's own layers.
      let r = nc;
      if (ctx) {
        const key = ctx.path.concat(keyOf(nc)).join(";");
        const over = ctx.over.get(key);
        const derived = ctx.derived.get(key);
        if (over || derived) r = { ...nc, ...(over || {}), ...(derived || {}) };
        r = applyProps(r, ctx.assign);
      }
      const type = r.isStateGroup ? "componentSet" : r.type === "FRAME" && r.resizeToFit ? "group" : TYPES[r.type] || "frame";
      if (!TYPES[r.type] && !r.isStateGroup) unknown++;
      const w = r.size ? num(r.size.x, 0) : 0, h = r.size ? num(r.size.y, 0) : 0;
      const container = type === "frame" || type === "component" || type === "componentSet" || type === "instance";
      const n = {
        id,
        type,
        name: r.name == null ? "" : String(r.name),
        parent: parentId,
        page: pageId,
        children: [],
        visible: r.visible !== false,
        locked: !!r.locked,
        opacity: num(r.opacity, 1),
        blend: blend(r.blendMode, type === "group" || container ? "PASS_THROUGH" : "NORMAL"),
        transform: matrix(r.transform),
        width: w,
        height: h,
        fills: paints(r.fillPaints),
        strokes: paints(r.strokePaints),
        stroke: stroke(r),
        radii: r.rectangleCornerRadiiIndependent
          ? [num(r.rectangleTopLeftCornerRadius, 0), num(r.rectangleTopRightCornerRadius, 0), num(r.rectangleBottomRightCornerRadius, 0), num(r.rectangleBottomLeftCornerRadius, 0)]
          : r.cornerRadius ? [num(r.cornerRadius, 0), num(r.cornerRadius, 0), num(r.cornerRadius, 0), num(r.cornerRadius, 0)] : null,
        smoothing: num(r.cornerSmoothing, 0),
        effects: Array.isArray(r.effects) ? r.effects.map(effect).filter(Boolean) : [],
        clip: container && r.frameMaskDisabled !== true,
        mask: !!r.mask,
        maskType: r.maskType === "OUTLINE" ? "vector" : r.maskType === "LUMINANCE" ? "luminance" : "alpha",
        shape: null,
        geometry: null,
        text: null,
        layout: container ? layout(r) : null,
        child: null,
        constraints: r.horizontalConstraint || r.verticalConstraint
          ? { horizontal: H_CONSTRAINTS[r.horizontalConstraint] || "left", vertical: V_CONSTRAINTS[r.verticalConstraint] || "top" } : null,
        component: null,
        instance: null,
        bound: {},
        styleRefs: {},
        overrides: ctx ? overridden(ctx.over.get(ctx.path.concat(keyOf(nc)).join(";"))) : [],
        source: ctx ? guid(nc.guid) : null,
        links: links(r.prototypeInteractions, placeOf),
        binds: binds(r),
        modes: modes(r),
        description: typeof r.description === "string" ? r.description : "",
      };
      const parentRaw = ctx ? null : parentId && raws.get(parentId);
      n.child = childLayout(r, parentRaw || (ctx && ctx.parentRaw) || null);

      // Bound variables and styles.
      const fv = (r.fillPaints || []).find((p) => p && p.colorVar && p.colorVar.value && p.colorVar.value.alias);
      if (fv) n.bound.fill = guid(fv.colorVar.value.alias.guid);
      const sv = (r.strokePaints || []).find((p) => p && p.colorVar && p.colorVar.value && p.colorVar.value.alias);
      if (sv) n.bound.stroke = guid(sv.colorVar.value.alias.guid);
      const styleRef = (s) => (s && s.guid ? guid(s.guid) : s && s.assetRef ? `asset:${s.assetRef.key || ""}` : null);
      for (const [field, key] of [["styleIdForFill", "fill"], ["styleIdForStrokeFill", "stroke"], ["styleIdForText", "text"], ["styleIdForEffect", "effect"]]) {
        const ref = styleRef(r[field]);
        if (ref) n.styleRefs[key] = ref;
      }

      // Geometry Figma worked out (paths in the layer's space).
      const geo = (list) => (Array.isArray(list) ? list.map((g) => ({
        path: commands(blobs[g.commandsBlob]),
        winding: g.windingRule === "ODD" ? "evenodd" : "nonzero",
      })).filter((g) => g.path.length) : []);
      const fillGeo = geo(r.fillGeometry), strokeGeo = geo(r.strokeGeometry);
      // A frame's box is its own (radii, clipping): only its stroke comes from the file; text draws its own way.
      const ownFill = fillGeo.length && type !== "text" && !container ? fillGeo : null;
      if (ownFill || strokeGeo.length) n.geometry = { fill: ownFill, stroke: strokeGeo.length ? strokeGeo : null };

      if (type === "ellipse") {
        const a = r.arcData || {};
        const start = num(a.startingAngle, 0), end = num(a.endingAngle, Math.PI * 2);
        n.shape = { kind: "ellipse", start, sweep: end - start, inner: num(a.innerRadius, 0) };
      } else if (type === "star") n.shape = { kind: "star", count: num(r.count, 5), inner: num(r.starInnerScale, 0.382) };
      else if (type === "polygon") n.shape = { kind: "polygon", count: num(r.count, 3) };
      else if (type === "line") n.shape = { kind: "line" };
      else if (type === "boolean") n.shape = { kind: "boolean", op: r.booleanOperation === "XOR" ? "exclude" : camel(r.booleanOperation || "UNION") };
      else if (type === "group") n.shape = { kind: "group" };
      else if (type === "vector") {
        const vd = r.vectorData || {};
        const net = vd.vectorNetworkBlob != null ? network(blobs[vd.vectorNetworkBlob]) : null;
        const ns = vd.normalizedSize;
        const sx = ns && num(ns.x, 0) ? w / num(ns.x, 1) : 1, sy = ns && num(ns.y, 0) ? h / num(ns.y, 1) : 1;
        n.shape = { kind: "vector", paths: net ? D.networkPaths(net, sx, sy) : { fills: fillGeo, stroke: [] } };
        if (n.geometry) n.geometry.fill = fillGeo.length ? fillGeo : null;
      } else if (type === "text") {
        const style = textStyle(r);
        const td = r.textData || {};
        const chars = String(td.characters == null ? "" : td.characters);
        const ids = numbers(td.characterStyleIDs);
        const table = new Map((td.styleOverrideTable || []).map((o) => [num(o.styleID, 0), o]));
        const runs = [];
        for (let i = 0; i < ids.length && i < chars.length;) {
          const sid = ids[i];
          let j = i + 1;
          while (j < ids.length && j < chars.length && ids[j] === sid) j++;
          if (sid && table.has(sid)) runs.push({ start: i, end: j, style: textStyle(table.get(sid), style) });
          i = j;
        }
        n.text = {
          characters: chars,
          style,
          runs,
          alignH: lower(r.textAlignHorizontal || "LEFT"),
          alignV: lower(r.textAlignVertical || "TOP"),
          autoResize: r.textTruncation === "ENDING" ? "truncate" : camel(r.textAutoResize || "NONE"),
          maxLines: r.maxLines != null ? num(r.maxLines, null) : null,
          paragraphSpacing: num(r.paragraphSpacing, 0),
        };
        const glyphs = glyphsOf(r.derivedTextData, blobs, w, h);
        if (glyphs) n.text.glyphs = glyphs;
        if (n.styleRefs.text) style.styleId = n.styleRefs.text;
      }

      if (type === "component" || type === "componentSet") {
        const props = {}, order = [];
        const own = type === "componentSet" ? r.componentPropDefs || [] : (r.componentPropDefs || []).map((d) => defOf(guid(d.id)) || d);
        for (const d of own) {
          if (!d || !d.name || d.type === "VARIANT") continue;
          const name = propName(d.name);
          props[name] = { type: camel(d.type || ""), default: valueOf(d.initialValue) };
          order.push(name);
        }
        n.component = { props, order, variant: null };
      }
      nodes.set(id, n);

      if (r.type === "INSTANCE" && r.symbolData) {
        expand(n, r, pageId, ctx);
      } else {
        for (const c of kids.get(guid(nc.guid)) || []) {
          const craw = raws.get(c);
          const cid = ctx ? `I${ctx.path.length ? ctx.top + ";" + ctx.path.join(";") : ctx.top};${keyOf(craw)}` : c;
          const child = convert(craw, ctx ? cid : c, id, pageId, ctx ? { ...ctx, parentRaw: r } : null);
          if (child) n.children.push(child.id);
        }
      }
      return n;
    }

    /** Component properties given to the instance drawn: text, visibility and swapped components. */
    function applyProps(r, assign) {
      if (!assign || !assign.size || !Array.isArray(r.componentPropRefs)) return r;
      let out = r;
      for (const ref of r.componentPropRefs) {
        const v = assign.get(rootDef(guid(ref.defID)));
        if (v === undefined) continue;
        if (ref.componentPropNodeField === "TEXT_DATA" && v && v.textValue) out = { ...out, textData: { ...(out.textData || {}), characters: String(v.textValue.characters || "") } };
        else if (ref.componentPropNodeField === "VISIBLE" && v && v.boolValue != null) out = { ...out, visible: !!v.boolValue };
        else if (ref.componentPropNodeField === "OVERRIDDEN_SYMBOL_ID" && v && v.guidValue) out = { ...out, symbolData: { ...(out.symbolData || {}), symbolID: v.guidValue } };
      }
      return out;
    }

    /** An instance's layers: its main component's, with its overrides (the outer instance's win). */
    function expand(n, r, pageId, outer) {
      const sd = r.symbolData || {};
      const mainId = guid(r.overriddenSymbolID) || guid(sd.overriddenSymbolID) || guid(sd.symbolID);
      const main = mainId && raws.get(mainId);
      n.instance = { main: mainId, props: {} };
      if (!main) { warnings.push(`"${n.name}" is a copy of a component that isn't in this file (a library's): its layers can't be shown.`); return; }
      const top = outer ? outer.top : n.id;
      const path = outer ? outer.path.concat(keyOf(raws.get(guid(r.guid)) || r)) : [];
      const over = outer ? outer.over : new Map();
      const derived = outer ? outer.derived : new Map();
      const add = (map, list) => {
        for (const o of list || []) {
          const g = o && o.guidPath && Array.isArray(o.guidPath.guids) ? o.guidPath.guids.map(guid) : null;
          if (!g || !g.length) continue;
          const key = path.concat(g).join(";");
          const fields = { ...o };
          delete fields.guidPath;
          map.set(key, { ...fields, ...(map.get(key) || {}) }); // what's there already (an outer instance's) wins
        }
      };
      add(over, sd.symbolOverrides);
      add(derived, r.derivedSymbolData);
      // Property values: the instance's own, over the outer one's, over the defaults.
      const assign = new Map(outer ? outer.assign : []);
      for (const a of r.componentPropAssignments || []) {
        const id = rootDef(guid(a.defID));
        if (!outer || !outer.assign.has(id)) assign.set(id, a.value);
      }
      for (const a of r.componentPropAssignments || []) {
        const d = defOf(guid(a.defID));
        if (d && d.name && d.type !== "VARIANT") n.instance.props[propName(d.name)] = valueOf(a.value);
      }
      const ctx = { top, path, over, derived, assign, parentRaw: r };
      for (const c of kids.get(mainId) || []) {
        const craw = raws.get(c);
        const cid = `I${[top, ...path, keyOf(craw)].join(";")}`;
        const child = convert(craw, cid, n.id, pageId, ctx);
        if (child) n.children.push(child.id);
      }
    }

    // Pages: the canvases people see (Figma keeps styles and variables on an internal one).
    const doc = [...raws.values()].find((nc) => nc.type === "DOCUMENT");
    const docId = doc ? guid(doc.guid) : null;
    const canvases = (docId ? kids.get(docId) || [] : [...raws.keys()].filter((id) => raws.get(id).type === "CANVAS")).map((id) => raws.get(id)).filter((nc) => nc.type === "CANVAS");
    const pages = [];
    for (const cv of canvases) {
      if (cv.internalOnly) continue;
      const id = guid(cv.guid);
      const page = {
        id,
        name: cv.name == null ? "Page" : String(cv.name),
        background: cv.backgroundEnabled === false ? null : color(cv.backgroundColor),
        stage: color(cv.prototypeBackgroundColor),
        flows: [],
        children: [],
        divider: /^-+$/.test(String(cv.name || "").trim()) && !(kids.get(id) || []).length,
      };
      for (const c of kids.get(id) || []) {
        const craw = raws.get(c);
        if (SKIP.has(craw.type)) continue;
        const n = convert(craw, c, null, id, null);
        if (n) page.children.push(n.id);
      }
      // Flows start at frames of the page (a section's too), in the order Figma lists them.
      const starts = [];
      const lookIn = (ids) => {
        for (const c of ids) {
          const s = raws.get(c).prototypeStartingPoint;
          if (s && nodes.has(c)) starts.push({ name: String(s.name || ""), start: c, at: String(s.position || "") });
          if (nodes.has(c) && nodes.get(c).type === "section") lookIn(kids.get(c) || []);
        }
      };
      lookIn(kids.get(id) || []);
      page.flows = starts.sort((a, b) => (a.at < b.at ? -1 : a.at > b.at ? 1 : 0)).map((s) => ({ name: s.name, start: s.start }));
      pages.push(page);
    }
    // A copy may change to a component kept off the pages (a library's): converted too, for playing only.
    const extra = new Map(), onPages = new Set(nodes.keys());
    for (let more = true, left = 1000; more && left > 0;) {
      more = false;
      for (const n of [...nodes.values()]) {
        const main = n.type === "instance" && n.instance ? raws.get(n.instance.main) : null;
        const all = main && !nodes.has(n.instance.main) ? n.links.concat(links(main.prototypeInteractions, placeOf)) : n.links;
        const wanted = main && all !== n.links && all.length ? [n.instance.main] : [];
        for (const l of all) for (const a of Play.actionsIn(l.actions)) if (a.type === "state") wanted.push(a.dest);
        for (const id of wanted) if (!nodes.has(id) && raws.has(id) && left-- > 0) { convert(raws.get(id), id, null, null, null); more = true; }
      }
    }
    for (const [id, n] of [...nodes]) if (!onPages.has(id)) { extra.set(id, n); nodes.delete(id); }

    if (unknown) warnings.push(`${unknown} layer${unknown === 1 ? " is" : "s are"} of a kind this viewer draws as a box (FigJam or newer Figma layers).`);

    // Variants and instances' names.
    for (const n of nodes.values()) {
      if (n.type === "component" && n.parent != null && nodes.get(n.parent) && nodes.get(n.parent).type === "componentSet") n.component.variant = D.variantProps(n.name);
      if (n.instance && n.instance.main && raws.has(n.instance.main)) n.instance.mainName = String(raws.get(n.instance.main).name || "");
    }

    // Styles: the layers with a styleType, wherever they are.
    const STYLE_TYPES = { FILL: "paint", TEXT: "text", EFFECT: "effect", GRID: "grid" };
    const styles = [];
    for (const nc of raws.values()) {
      if (!nc.styleType || !STYLE_TYPES[nc.styleType]) continue;
      styles.push({
        id: guid(nc.guid),
        name: String(nc.name || ""),
        type: STYLE_TYPES[nc.styleType],
        description: typeof nc.description === "string" ? nc.description : "",
        paints: nc.styleType === "FILL" ? paints(nc.fillPaints) : [],
        text: nc.styleType === "TEXT" ? textStyle(nc) : null,
        effects: nc.styleType === "EFFECT" && Array.isArray(nc.effects) ? nc.effects.map(effect).filter(Boolean) : [],
        sort: String(nc.sortPosition || ""),
      });
    }
    styles.sort((a, b) => (a.sort < b.sort ? -1 : a.sort > b.sort ? 1 : a.name.localeCompare(b.name)));

    // Variables: collections (VARIABLE_SET) and their variables, a value per mode.
    const VTYPES = { COLOR: "color", FLOAT: "number", STRING: "string", BOOLEAN: "boolean" };
    const collections = [], variables = [];
    for (const nc of raws.values()) {
      if (nc.type === "VARIABLE_SET") {
        collections.push({ id: guid(nc.guid), name: String(nc.name || ""), modes: (nc.variableSetModes || []).map((m) => ({ id: guid(m.id), name: String(m.name || "") })), sort: String(nc.sortPosition || "") });
      } else if (nc.type === "VARIABLE") {
        const values = {};
        for (const e of (nc.variableDataValues && nc.variableDataValues.entries) || []) {
          const v = e.variableData && e.variableData.value;
          if (!v) continue;
          values[guid(e.modeID)] = v.alias ? { alias: guid(v.alias.guid) } : v.colorValue ? color(v.colorValue)
            : v.floatValue != null ? num(v.floatValue, 0) : v.boolValue != null ? !!v.boolValue : v.textValue != null ? String(v.textValue) : null;
        }
        variables.push({ id: guid(nc.guid), name: String(nc.name || ""), collection: guid(nc.variableSetID && nc.variableSetID.guid), type: VTYPES[nc.variableResolvedType] || camel(nc.variableResolvedType || ""), values, sort: String(nc.sortPosition || "") });
      }
    }
    const bySort = (a, b) => (a.sort < b.sort ? -1 : a.sort > b.sort ? 1 : 0);
    collections.sort(bySort);
    variables.sort(bySort);

    const name = (file.meta && file.meta.file_name) || (doc && doc.name) || "";
    return {
      format: "figma", name: String(name), pages, nodes, extra, styles, variables: { collections, variables },
      comments: Array.isArray(threads) ? threads : [], currentPage: (pages.find((p) => !p.divider) || pages[0] || {}).id || null,
      fonts: [], warnings, images: typeof images === "function" ? images : () => Promise.resolve(null), imageList: [],
    };
  }

  /** A .fig file's bytes → the model. opts.sidecar: the comments file's text (null when there's none). */
  async function load(bytes, opts) {
    const file = await K.open(bytes);
    const side = readSidecar(opts && opts.sidecar);
    const images = async (key) => (/^[0-9a-f]{8,64}$/.test(String(key)) ? file.read(`images/${key}`, D.MAX_IMAGE) : null);
    const model = toModel(file, side.threads, images);
    if (side.error) model.warnings.push(side.error);
    return model;
  }

  // ---------------------------------------------------------------- comments, beside the file

  const SIDECAR = { format: "crew-comments", version: 1 };

  function threadOf(c) {
    return {
      id: num(c.id, 0),
      page: c.page == null ? null : String(c.page),
      x: num(c.x, 0),
      y: num(c.y, 0),
      anchor: c.anchor == null ? null : String(c.anchor),
      area: null,
      author: String(c.author || ""),
      text: String(c.text || ""),
      created: num(c.created, 0),
      edited: num(c.edited, 0),
      resolved: !!c.resolved,
      reactions: [],
      replies: (Array.isArray(c.replies) ? c.replies : []).map((r) => ({ author: String(r.author || ""), text: String(r.text || ""), created: num(r.created, 0), edited: num(r.edited, 0) })),
    };
  }

  /** The comments file's text → { doc, threads, error }: no file is no comments; one that can't be read says why. */
  function readSidecar(text) {
    if (text == null || !String(text).trim()) return { doc: null, threads: [], error: null };
    let doc;
    try { doc = JSON.parse(String(text)); } catch { return { doc: null, threads: [], error: "The comments file beside this design isn't valid JSON: its comments can't be shown or added." }; }
    if (!doc || typeof doc !== "object" || doc.format !== SIDECAR.format || !Array.isArray(doc.comments)) {
      return { doc: null, threads: [], error: "The comments file beside this design isn't one Crew wrote: its comments can't be shown or added." };
    }
    return { doc, threads: doc.comments.filter((c) => c && typeof c === "object").map(threadOf), error: null };
  }

  /**
   * The comments file's text with one change (`op`, as FigCraft's: add · reply (reopens) · resolve · delete), every
   * other thread and field as it was. `text` null: the file is new. Returns { text, id, threads }.
   */
  function changeSidecar(text, op, fileName) {
    const read = readSidecar(text);
    if (read.error) throw new Error(read.error);
    const doc = read.doc || { format: SIDECAR.format, version: SIDECAR.version, file: String(fileName || ""), comments: [] };
    const list = doc.comments;
    const find = () => {
      const t = list.find((c) => c && Number(c.id) === Number(op.id));
      if (!t) throw new Error("That comment isn't in the file any more.");
      return t;
    };
    let id = op.id;
    if (op.type === "add") {
      id = list.reduce((m, c) => Math.max(m, num(c && c.id, 0)), 0) + 1;
      const t = op.thread || {};
      list.push({
        id, page: t.page == null ? null : String(t.page), x: num(t.x, 0), y: num(t.y, 0), anchor: t.anchor == null ? null : String(t.anchor),
        author: String(t.author || ""), text: String(t.text || ""), created: Math.round(num(t.created, 0)), resolved: false, replies: [],
      });
    } else if (op.type === "reply") {
      const t = find();
      if (!Array.isArray(t.replies)) t.replies = [];
      t.replies.push({ author: String(op.author || ""), text: String(op.text || ""), created: Math.round(num(op.created, 0)) });
      t.resolved = false;
    } else if (op.type === "resolve") {
      find().resolved = op.resolved !== false;
    } else if (op.type === "delete") {
      list.splice(list.indexOf(find()), 1);
    } else throw new Error(`Unknown comment change: ${op.type}`);
    return { text: `${JSON.stringify(doc, null, 2)}\n`, id, threads: list.map(threadOf) };
  }

  return { load, toModel, commands, network, glyphsOf, textStyle, paint, readSidecar, changeSidecar, SIDECAR };
});
