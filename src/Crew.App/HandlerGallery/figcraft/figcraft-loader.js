// FigCraft files (.figcraft) for the design viewer: a ZIP with document.json (format "figcraft", version 1: pages,
// nodes by id, vectors, styles, variables, comments …), images/<hash> and thumbnail.png. load() turns it into the
// viewer's model (_shared/design/design-core.js). Comments are FigCraft's own: a new thread, a reply, a resolve or a
// delete rewrites only the "comments" entry of document.json (every other byte of it stays, and every other entry of
// the archive is copied as it was), so FigCraft shows them too.
// Loaded by index.html (window.CrewFigcraft) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("../_shared/design/design-zip.js"), require("../_shared/design/design-core.js"), require("../_shared/design/design-play.js"));
  else root.CrewFigcraft = make(root.CrewZip, root.CrewDesign, root.CrewDesignPlay);
})(typeof self !== "undefined" ? self : this, function (Zip, D, Play) {
  "use strict";

  const DOC = "document.json";

  // ---------------------------------------------------------------- values

  /** snake_case or kebab-case → camelCase ("space_between" → "spaceBetween"). */
  const camel = (s) => String(s == null ? "" : s).replace(/[_-]+([a-z0-9])/gi, (m, c) => c.toUpperCase());

  const BLENDS = new Set(["normal", "passThrough", "multiply", "screen", "overlay", "darken", "lighten", "colorDodge", "colorBurn",
    "hardLight", "softLight", "difference", "exclusion", "hue", "saturation", "color", "luminosity", "linearBurn", "linearDodge", "plusDarker", "plusLighter"]);
  function blend(v) {
    const b = camel(v || "normal");
    return BLENDS.has(b) ? b : "normal";
  }

  const color = (c) => (c && typeof c === "object" ? { r: +c.r || 0, g: +c.g || 0, b: +c.b || 0, a: c.a == null ? 1 : +c.a } : null);
  const pair = (v, d) => (Array.isArray(v) && v.length >= 2 ? [+v[0] || 0, +v[1] || 0] : d);

  function paint(p) {
    if (!p || typeof p !== "object") return null;
    const base = { visible: p.visible !== false, opacity: p.opacity == null ? 1 : +p.opacity, blend: blend(p.blend) };
    if (p.type === "solid") return { ...base, type: "solid", color: color(p.color) || { r: 0, g: 0, b: 0, a: 1 } };
    if (p.type === "gradient") {
      const kind = camel(p.kind || "linear");
      return {
        ...base,
        type: ["linear", "radial", "angular", "diamond"].includes(kind) ? kind : "linear",
        stops: (p.stops || []).map((s) => ({ position: +s.position || 0, color: color(s.color) || { r: 0, g: 0, b: 0, a: 1 } })).sort((a, b) => a.position - b.position),
        handles: { from: pair(p.from, [0.5, 0]), to: pair(p.to, [0.5, 1]), width: pair(p.width, [0, 0]) },
      };
    }
    if (p.type === "image") {
      return {
        ...base, type: "image",
        image: { key: String(p.image || ""), mode: camel(p.scale_mode || "fill"), scale: p.scale == null ? 1 : +p.scale, rotation: +p.rotation || 0, crop: p.crop || null, filters: p.filters || null },
      };
    }
    return { ...base, type: "other", raw: p.type };
  }
  const paints = (list) => (Array.isArray(list) ? list.map(paint).filter(Boolean) : []);

  function effect(e) {
    if (!e || typeof e !== "object") return null;
    return {
      type: camel(e.type || ""),
      visible: e.visible !== false,
      color: color(e.color) || { r: 0, g: 0, b: 0, a: 0.25 },
      offset: pair(e.offset, [0, 0]),
      radius: +e.radius || 0,
      spread: +e.spread || 0,
      blend: blend(e.blend),
      showBehind: !!e.show_behind,
    };
  }

  // A stroke's words from a fixed list (they reach the canvas and an exported SVG), anything else as the default.
  const JOINS = new Set(["miter", "round", "bevel"]);
  const CAPS = new Set(["none", "round", "square", "arrowLines", "arrowEquilateral", "triangleFilled", "circleFilled", "diamondFilled"]);
  const ALIGNS = new Set(["center", "inside", "outside"]);
  const oneOf = (v, set, d) => (set.has(v) ? v : d);

  function stroke(s) {
    if (!s || typeof s !== "object") return null;
    return {
      weight: s.weight == null ? 1 : Number(s.weight) || 0,
      align: oneOf(camel(s.align || "center"), ALIGNS, "center"),
      join: oneOf(camel(s.join || "miter"), JOINS, "miter"),
      capStart: oneOf(camel(s.cap_start || "none"), CAPS, "none"),
      capEnd: oneOf(camel(s.cap_end || "none"), CAPS, "none"),
      miterLimit: +s.miter_limit || 4,
      dashes: Array.isArray(s.dashes) ? s.dashes.map(Number) : [],
      sides: Array.isArray(s.sides) && s.sides.length === 4 ? s.sides.map(Number) : null,
    };
  }

  const UNITS = { auto: "auto", pixels: "px", px: "px", percent: "percent" };

  /** A FigCraft text style → the model's (fills stay null when the layer's own fills draw it). */
  function textStyle(s) {
    if (!s || typeof s !== "object") return null;
    const lh = s.line_height || {};
    const ls = s.letter_spacing || {};
    return {
      family: s.font_family || "",
      styleName: s.font_style || "Regular",
      weight: Number.isFinite(s.font_weight) ? s.font_weight : null,
      size: s.font_size == null ? 12 : +s.font_size,
      lineHeight: { unit: UNITS[lh.unit] || "auto", value: lh.value == null ? null : +lh.value },
      letterSpacing: { unit: UNITS[ls.unit] === "px" ? "px" : "percent", value: +ls.value || 0 },
      decoration: s.decoration || "none",
      textCase: camel(s.case || "original"),
      fills: Array.isArray(s.fills) ? paints(s.fills) : null,
      link: s.link || null,
      styleId: s.style_id || null,
    };
  }

  function layout(L) {
    if (!L || typeof L !== "object" || !L.mode || L.mode === "none") return null;
    return {
      mode: camel(L.mode),
      wrap: !!L.wrap,
      gap: +L.gap || 0,
      crossGap: +L.cross_gap || 0,
      padding: Array.isArray(L.padding) ? L.padding.map(Number) : [0, 0, 0, 0],
      mainAlign: camel(L.main_align || "min"),
      crossAlign: camel(L.cross_align || "min"),
      strokesIncluded: !!L.strokes_included,
      reverseZ: !!L.reverse_z,
      columns: L.grid_columns, rows: L.grid_rows,
    };
  }

  function childLayout(c) {
    if (!c || typeof c !== "object") return null;
    return {
      sizingH: camel(c.sizing_h || "fixed"), sizingV: camel(c.sizing_v || "fixed"), absolute: !!c.absolute,
      minW: c.min_w, maxW: c.max_w, minH: c.min_h, maxH: c.max_h,
    };
  }

  // ---------------------------------------------------------------- the prototype (design-play.js says what it takes)

  const TRIGGERS = {
    onClick: "click", mouseDown: "down", mouseUp: "up", onPress: "press", onHover: "hover", mouseEnter: "enter", mouseLeave: "leave",
    onDrag: "drag", afterDelay: "delay", keyPress: "key", keyRelease: "keyup",
  };
  const idOf = (v) => (v == null ? null : String(v));

  function easingOf(e) {
    if (typeof e === "string") return camel(e);
    const b = e && e.customBezier, s = e && e.customSpring;
    return (b && Play.curve("bezier", [b.x1, b.y1, b.x2, b.y2])) || (s && Play.curve("spring", [s.mass, s.stiffness, s.damping])) || null;
  }

  function expression(e, depth) {
    if (!e || typeof e !== "object" || depth > 32) return null;
    if (e.inMode) return { variable: idOf(e.inMode.variable), mode: idOf(e.inMode.mode) };
    if (e.mode) return { modeOf: idOf(e.mode.collection) };
    if (e.op && typeof e.op === "object") return { op: String(e.op.op), args: (Array.isArray(e.op.args) ? e.op.args : []).map((x) => expression(x, depth + 1)) };
    if (e.value && typeof e.value === "object") return e.value.type === "alias" ? { variable: idOf(e.value.value) } : { value: e.value.type === "color" ? color(e.value.value) : e.value.value };
    return null;
  }

  function actions(list, tr, depth) {
    const out = [];
    for (const a of Array.isArray(list) ? list : []) {
      const type = camel((a && a.type) || "");
      const dest = a ? idOf(a.dest) : null;
      if (type === "navigate" && dest) out.push({ type, dest, keepScroll: !!(a.preserve_scroll || a.preserveScroll), transition: tr });
      else if (type === "back") out.push({ type, transition: tr });
      else if (type === "closeOverlay") out.push({ type: "close" });
      else if (type === "openUrl" && a.url) out.push({ type: "url", url: String(a.url) });
      else if ((type === "openOverlay" || type === "swapOverlay") && dest) {
        out.push({
          type: type === "openOverlay" ? "overlay" : "swap", dest, transition: tr,
          place: type === "swapOverlay" && a.position == null ? null : {
            position: camel(a.position || "center"), offset: pair(a.offset, null), anchor: camel(a.anchor || "screen"),
            closeOutside: a.close_on_outside !== false, background: color(a.background),
          },
        });
      } else if (type === "scrollTo" && dest) out.push({ type: "scroll", dest, offset: pair(a.offset, [0, 0]), transition: tr });
      else if (type === "changeTo" && dest) out.push({ type: "state", dest, transition: tr });
      else if (type === "setVariable" && a.variable != null) {
        const v = a.value;
        const alias = v && typeof v === "object" && (v.alias != null ? v.alias : v.type === "alias" ? v.value : null);
        const plain = v && typeof v === "object" ? (v.type === "color" ? color(v.value) : "value" in v ? v.value : color(v)) : v;
        const expr = a.expr ? expression(a.expr, 0) : alias != null && alias !== false ? { variable: String(alias) } : { value: plain };
        out.push({ type: "set", variable: String(a.variable), expr });
      } else if (type === "setVariableMode" && a.collection != null && a.mode != null) out.push({ type: "mode", collection: String(a.collection), mode: String(a.mode) });
      else if (type === "conditional" && depth < 32) {
        out.push({ type: "if", blocks: (Array.isArray(a.blocks) ? a.blocks : []).map((b) => ({ when: b.condition ? expression(b.condition, 0) || { value: false } : null, actions: actions(b.actions, tr, depth + 1) })) });
      }
    }
    return out;
  }

  /** A layer's interactions → the links Crew plays. */
  function links(list) {
    const out = [];
    for (const i of Array.isArray(list) ? list : []) {
      const t = i && i.trigger && typeof i.trigger === "object" ? i.trigger : {};
      const on = TRIGGERS[camel(t.type || "")];
      const key = on === "key" || on === "keyup" ? Play.keyNamed(t.key) : null;
      if (!on || ((on === "key" || on === "keyup") && !key)) continue;
      const tr = i.transition && typeof i.transition === "object" ? i.transition : {};
      const todo = actions(i.actions, Play.transition(camel(tr.type || ""), tr.direction, i.duration_ms, easingOf(i.easing)), 0);
      if (todo.length) out.push({ on, ms: Play.delay(on === "delay" ? t.ms : i.delay_ms), key, actions: todo });
    }
    return out;
  }

  const FIELDS = { fill: "fills/0", stroke: "strokes/0", paddingTop: "padding/0", paddingRight: "padding/1", paddingBottom: "padding/2", paddingLeft: "padding/3" };
  const PLAIN = new Set(["visible", "characters", "opacity", "width", "height", "cornerRadius", "strokeWeight", "fontSize", "gap"]);

  /** The variables a layer's fields follow, by the names design-play.js uses. */
  function binds(bound) {
    const out = {};
    for (const [k, v] of Object.entries(bound && typeof bound === "object" ? bound : {})) {
      const m = /^(fills|strokes)\/(\d+)\/color$/.exec(k);
      const f = camel(k.replace(/\//g, "_"));
      if (m) out[`${m[1]}/${m[2]}`] = String(v);
      else if (FIELDS[f]) out[FIELDS[f]] = String(v);
      else if (PLAIN.has(f)) out[f] = String(v);
      else if (f === "paddingHorizontal") out["padding/1"] = out["padding/3"] = String(v);
      else if (f === "paddingVertical") out["padding/0"] = out["padding/2"] = String(v);
    }
    return out;
  }

  const TYPES = { booleanOp: "boolean", boolean_op: "boolean", component_set: "componentSet" };

  // ---------------------------------------------------------------- the model

  /**
   * document.json (parsed) → the viewer's model. `images`: a function giving a picture's bytes by its hash (async).
   */
  function toModel(doc, images) {
    if (!doc || typeof doc !== "object" || doc.format !== "figcraft") throw new Error("This isn't a FigCraft document (its format isn't \"figcraft\").");
    const raws = doc.nodes && typeof doc.nodes === "object" ? doc.nodes : {};
    const vectors = Array.isArray(doc.vectors) ? doc.vectors : [];
    const warnings = [];
    if (doc.version !== 1) warnings.push(`FigCraft format version ${doc.version}: some layers may look different.`);

    // A copy layer ("mirror": an instance and the layers inside it) is its source's fields with its own on top.
    const resolved = new Map();
    const STRUCT = new Set(["mirror", "source", "kind", "id", "guid", "parent", "children"]);
    function resolve(id, depth) {
      const key = String(id);
      if (resolved.has(key)) return resolved.get(key);
      const r = raws[key];
      if (!r) return null;
      if (!r.mirror) { resolved.set(key, { raw: r, overrides: Array.isArray(r.overrides) ? r.overrides.slice() : [] }); return resolved.get(key); }
      const base = (depth || 0) < 64 && r.source != null ? resolve(r.source, (depth || 0) + 1) : null;
      const merged = base ? { ...base.raw } : {};
      delete merged.props; delete merged.prop_order; delete merged.description; delete merged.overrides; delete merged.prop_refs;
      const overrides = [];
      for (const [k, v] of Object.entries(r)) {
        if (STRUCT.has(k) || k === "prop_refs") continue;
        if (base && JSON.stringify(base.raw[k]) !== JSON.stringify(v) && k !== "transform") overrides.push(k);
        merged[k] = v;
      }
      const kind = r.kind && typeof r.kind === "object" ? r.kind : {};
      if (kind.type === "instance") {
        merged.type = "instance";
        merged.instance_of = kind.component != null ? kind.component : r.source;
        merged.instance_props = kind.props || {};
      } else if (kind.type) {
        merged.type = kind.type;
        for (const [k, v] of Object.entries(kind)) {
          if (k === "type") continue;
          if (base && JSON.stringify(base.raw[k]) !== JSON.stringify(v)) overrides.push(k);
          merged[k] = v;
        }
      }
      merged.id = r.id;
      merged.parent = r.parent;
      merged.children = r.children || [];
      merged.source_id = r.source;
      // A copy resized from its source: its vector drawn at its own size.
      if (base && (merged.network || merged.vectorRef != null)) {
        const bw = +base.raw.width || 0, bh = +base.raw.height || 0;
        merged.network_scale = [bw ? (+merged.width || 0) / bw : 1, bh ? (+merged.height || 0) / bh : 1];
      }
      const out = { raw: merged, overrides };
      resolved.set(key, out);
      return out;
    }

    /** A copy's own interactions (not its component's, which follow the component it shows); inside a copy, its source's. */
    function ownInteractions(id) {
      for (let r = raws[String(id)], i = 0; r && i < 64; r = raws[String(r.source)], i++) {
        if (Array.isArray(r.interactions) && r.interactions.length) return r.interactions;
        const up = raws[String(r.source)];
        if (!up || !up.mirror || !up.kind || up.kind.type !== "instance") return [];
      }
      return [];
    }

    const nodes = new Map();
    const pages = [];
    const pageIds = Array.isArray(doc.pages) ? doc.pages.map(String) : Object.values(raws).filter((n) => n.type === "page").map((n) => String(n.id));

    function convert(id, pageId) {
      const res = resolve(id);
      if (!res) return null;
      const r = res.raw;
      const type = TYPES[r.type] || camel(r.type || "frame");
      const n = {
        id: String(r.id),
        type,
        name: r.name == null ? "" : String(r.name),
        parent: r.parent == null ? null : String(r.parent),
        page: pageId,
        children: [],
        visible: r.visible !== false,
        locked: !!r.locked,
        opacity: r.opacity == null ? 1 : +r.opacity,
        blend: blend(r.blend || (type === "group" ? "passThrough" : "normal")),
        transform: Array.isArray(r.transform) && r.transform.length === 6 ? r.transform.map(Number) : [1, 0, 0, 1, 0, 0],
        width: +r.width || 0,
        height: +r.height || 0,
        fills: paints(r.fills),
        strokes: paints(r.strokes),
        stroke: stroke(r.stroke),
        radii: r.corners && Array.isArray(r.corners.radii) ? r.corners.radii.map(Number) : null,
        smoothing: r.corners ? +r.corners.smoothing || 0 : 0,
        effects: Array.isArray(r.effects) ? r.effects.map(effect).filter(Boolean) : [],
        clip: !!r.clip,
        mask: !!(r.is_mask || r.mask),
        maskType: camel(r.mask_type || "alpha"),
        shape: null,
        text: null,
        layout: layout(r.layout),
        child: childLayout(r.child_layout),
        constraints: r.constraints && typeof r.constraints === "object" ? { horizontal: r.constraints.horizontal, vertical: r.constraints.vertical } : null,
        component: null,
        instance: null,
        bound: r.bound && typeof r.bound === "object" ? { ...r.bound } : {},
        styleRefs: r.styles && typeof r.styles === "object" ? { ...r.styles } : {},
        overrides: res.overrides,
        links: links(type === "instance" ? ownInteractions(id) : r.interactions),
        binds: binds(r.bound),
        modes: r.var_modes && typeof r.var_modes === "object" ? { ...r.var_modes } : null,
        source: r.source_id != null ? String(r.source_id) : null,
        description: typeof r.description === "string" ? r.description : "",
      };
      if (type === "ellipse") n.shape = { kind: "ellipse", start: +r.start || 0, sweep: r.sweep == null ? Math.PI * 2 : +r.sweep, inner: +r.inner || 0 };
      else if (type === "star") n.shape = { kind: "star", count: +r.count || 5, inner: r.inner_ratio == null ? 0.382 : +r.inner_ratio };
      else if (type === "polygon") n.shape = { kind: "polygon", count: +r.count || 3 };
      else if (type === "line") n.shape = { kind: "line" };
      else if (type === "boolean") n.shape = { kind: "boolean", op: camel(r.op || "union") };
      else if (type === "group") n.shape = { kind: "group" };
      else if (type === "vector") {
        const net = r.network || (r.vectorRef != null ? vectors[r.vectorRef] : null);
        const sc = r.network_scale || [1, 1];
        n.shape = { kind: "vector", paths: D.networkPaths(net || {}, sc[0], sc[1]) };
      } else if (type === "text") {
        const style = textStyle(r.style) || textStyle({});
        n.text = {
          characters: String(r.characters == null ? "" : r.characters),
          style,
          runs: (Array.isArray(r.runs) ? r.runs : []).map((x) => ({ start: +x.start || 0, end: +x.end || 0, style: textStyle(x.style) })).filter((x) => x.style && x.end > x.start),
          alignH: camel(r.align_h || "left"),
          alignV: camel(r.align_v || "top") === "middle" ? "center" : camel(r.align_v || "top"),
          autoResize: camel(r.auto_resize || "widthAndHeight"),
          maxLines: r.max_lines == null ? null : +r.max_lines,
          paragraphSpacing: +r.paragraph_spacing || 0,
        };
        if (style.styleId && n.styleRefs.text == null) n.styleRefs.text = style.styleId;
      }
      if (type === "component" || type === "componentSet") {
        n.component = {
          props: r.props && typeof r.props === "object" ? r.props : {},
          order: Array.isArray(r.prop_order) ? r.prop_order : Object.keys(r.props || {}),
          variant: null,
        };
      }
      if (type === "instance") n.instance = { main: r.instance_of != null ? String(r.instance_of) : null, props: r.instance_props || {} };
      nodes.set(n.id, n);
      for (const c of Array.isArray(r.children) ? r.children : []) {
        const child = convert(c, pageId);
        if (child) n.children.push(child.id);
      }
      return n;
    }

    for (const pid of pageIds) {
      const p = raws[pid];
      if (!p) continue;
      const page = {
        id: String(p.id),
        name: p.name == null ? "Page" : String(p.name),
        background: color(p.background),
        stage: color(p.prototype && p.prototype.background),
        flows: (Array.isArray(p.flows) ? p.flows : []).filter((f) => f && f.start != null).map((f) => ({ name: String(f.name || ""), start: String(f.start) })),
        children: [],
        divider: /^-/.test(String(p.name || "")) && !(p.children && p.children.length),
      };
      for (const c of Array.isArray(p.children) ? p.children : []) {
        const n = convert(c, page.id);
        if (n) { n.parent = null; page.children.push(n.id); }
      }
      pages.push(page);
    }

    // Variants: a component inside a set has properties from its name ("State=Hover").
    for (const n of nodes.values()) {
      if (n.type !== "component" || n.parent == null) continue;
      const set = nodes.get(n.parent);
      if (set && set.type === "componentSet") n.component.variant = D.variantProps(n.name);
    }
    for (const n of nodes.values()) if (n.instance && n.instance.main && nodes.has(n.instance.main)) n.instance.mainName = nodes.get(n.instance.main).name;

    const styles = (Array.isArray(doc.styles) ? doc.styles : []).map((s) => ({
      id: String(s.id),
      name: String(s.name || ""),
      type: camel(s.type || "paint"),
      description: s.description || "",
      paints: paints(s.paints),
      text: s.style ? textStyle(s.style) : null,
      effects: Array.isArray(s.effects) ? s.effects.map(effect).filter(Boolean) : [],
    }));

    const V = doc.variables && typeof doc.variables === "object" ? doc.variables : {};
    const variables = {
      collections: (V.collections || []).map((c) => ({ id: String(c.id), name: String(c.name || ""), modes: (c.modes || []).map((m) => ({ id: String(m.id), name: String(m.name || "") })) })),
      variables: (V.variables || []).map((v) => {
        const values = {};
        for (const [mode, val] of Object.entries(v.values || {})) values[mode] = variableValueOf(val);
        return { id: String(v.id), name: String(v.name || ""), collection: String(v.collection || ""), type: camel(v.resolvedType || v.type || ""), values, description: v.description || "" };
      }),
    };

    const comments = threadsOf(doc);
    const current = doc.current_page != null && pages.some((p) => p.id === String(doc.current_page)) ? String(doc.current_page) : pages.find((p) => !p.divider)?.id ?? null;
    const fonts = (Array.isArray(doc.fonts) ? doc.fonts : []).map((f) => ({ family: f.family, style: f.style }));
    return {
      format: "figcraft", name: String(doc.name || ""), pages, nodes, styles, variables, comments, currentPage: current,
      fonts, warnings, images: typeof images === "function" ? images : () => Promise.resolve(null),
      imageList: (Array.isArray(doc.imageIndex) ? doc.imageIndex : []).map((i) => ({ key: i.hash, width: i.width, height: i.height })),
    };
  }

  function variableValueOf(val) {
    if (val == null || typeof val !== "object") return val;
    const t = String(val.type || "");
    if (/alias/i.test(t)) {
      const target = val.value && typeof val.value === "object" ? val.value.id ?? val.value.variable : val.value ?? val.id ?? val.variable;
      return { alias: String(target) };
    }
    if (t === "color") return color(val.value);
    return "value" in val ? val.value : val;
  }

  // ---------------------------------------------------------------- comments

  /** FigCraft's threads (document.json's "comments") as the viewer's threads. */
  function threadsOf(doc) {
    return (Array.isArray(doc.comments) ? doc.comments : []).map(threadOf);
  }

  function threadOf(c) {
    return {
      id: Number(c.id),
      page: c.page == null ? null : String(c.page),
      x: +c.x || 0,
      y: +c.y || 0,
      anchor: c.anchor == null ? null : String(c.anchor),
      area: Array.isArray(c.area) ? c.area.map(Number) : null,
      author: String(c.author || ""),
      text: String(c.text || ""),
      created: +c.created || 0,
      edited: +c.edited || 0,
      resolved: !!c.resolved,
      reactions: Array.isArray(c.reactions) ? c.reactions : [],
      replies: (Array.isArray(c.replies) ? c.replies : []).map((r) => ({ author: String(r.author || ""), text: String(r.text || ""), created: +r.created || 0, edited: +r.edited || 0 })),
    };
  }

  // A small JSON scanner: the spans of an object's members, so a change rewrites one value and leaves the rest as typed.

  function skipWs(s, i) {
    while (i < s.length && (s[i] === " " || s[i] === "\n" || s[i] === "\r" || s[i] === "\t")) i++;
    return i;
  }

  function skipString(s, i) {
    // s[i] is the opening quote.
    for (i++; i < s.length; i++) {
      if (s[i] === "\\") i++;
      else if (s[i] === '"') return i + 1;
    }
    throw new Error("A string in document.json isn't closed.");
  }

  /** The end (exclusive) of the JSON value starting at i. */
  function skipValue(s, i) {
    i = skipWs(s, i);
    const c = s[i];
    if (c === '"') return skipString(s, i);
    if (c === "{" || c === "[") {
      let depth = 0;
      for (; i < s.length; i++) {
        const ch = s[i];
        if (ch === '"') { i = skipString(s, i) - 1; continue; }
        if (ch === "{" || ch === "[") depth++;
        else if (ch === "}" || ch === "]") { depth--; if (depth === 0) return i + 1; }
      }
      throw new Error("document.json ends inside an object.");
    }
    while (i < s.length && !/[,}\]\s]/.test(s[i])) i++;
    return i;
  }

  /** The members of the object starting at i: { members: [{ key, keyStart, start, end }], end }. */
  function members(s, i) {
    i = skipWs(s, i);
    if (s[i] !== "{") throw new Error("Expected an object in document.json.");
    const out = [];
    i = skipWs(s, i + 1);
    if (s[i] === "}") return { members: out, open: i - 1, end: i + 1 };
    for (;;) {
      i = skipWs(s, i);
      const keyStart = i;
      const keyEnd = skipString(s, i);
      const key = JSON.parse(s.slice(keyStart, keyEnd));
      i = skipWs(s, keyEnd);
      if (s[i] !== ":") throw new Error("Expected ':' in document.json.");
      const start = skipWs(s, i + 1);
      const end = skipValue(s, start);
      out.push({ key, keyStart, start, end });
      i = skipWs(s, end);
      if (s[i] === ",") { i++; continue; }
      if (s[i] === "}") return { members: out, end: i + 1 };
      throw new Error("Expected ',' or '}' in document.json.");
    }
  }

  /** The elements of the array starting at i: [{ start, end }]. */
  function elements(s, i) {
    i = skipWs(s, i);
    if (s[i] !== "[") throw new Error("Expected a list in document.json.");
    const out = [];
    i = skipWs(s, i + 1);
    if (s[i] === "]") return out;
    for (;;) {
      const start = skipWs(s, i);
      const end = skipValue(s, start);
      out.push({ start, end });
      i = skipWs(s, end);
      if (s[i] === ",") { i++; continue; }
      if (s[i] === "]") return out;
      throw new Error("Expected ',' or ']' in document.json.");
    }
  }

  /** A whole number as serde writes an f64 ("10.0"); others as JS does. */
  const f64 = (v) => {
    const n = Number(v) || 0;
    return Number.isInteger(n) ? `${n}.0` : String(n);
  };
  const int = (v) => String(Math.round(Number(v) || 0));
  const str = (v) => JSON.stringify(String(v == null ? "" : v));

  /** A new thread, written as FigCraft writes one (its fields in FigCraft's order). */
  function newThreadJson(t) {
    return `{"id":${int(t.id)},"page":${t.page == null ? "null" : int(t.page)},"x":${f64(t.x)},"y":${f64(t.y)},"anchor":${t.anchor == null ? "null" : int(t.anchor)},`
      + `"author":${str(t.author)},"text":${str(t.text)},"created":${int(t.created)},"resolved":false,"replies":[],"read_by":[${str(t.author)}]}`;
  }

  const replyJson = (r) => `{"author":${str(r.author)},"text":${str(r.text)},"created":${int(r.created)}}`;

  /** A thread's text with one member's value replaced (or added after `after`, or at its end). */
  function setMember(text, key, value, after) {
    const m = members(text, 0);
    const at = m.members.find((x) => x.key === key);
    if (at) return text.slice(0, at.start) + value + text.slice(at.end);
    const prev = after && m.members.find((x) => x.key === after);
    if (prev) return `${text.slice(0, prev.end)},${str(key)}:${value}${text.slice(prev.end)}`;
    const close = m.end - 1;
    return `${text.slice(0, close)}${m.members.length ? "," : ""}${str(key)}:${value}${text.slice(close)}`;
  }

  /**
   * document.json's text with one change to its comments (`op`), every other byte as it was: { type: "add", thread:
   * { page, x, y, anchor, author, text, created } } · { type: "reply", id, author, text, created } (it reopens the
   * thread, as in FigCraft) · { type: "resolve", id, resolved } · { type: "delete", id }. Returns { text, id }.
   */
  function changeComments(docText, op) {
    const top = members(docText, 0);
    const entry = top.members.find((m) => m.key === "comments");
    let list = entry ? elements(docText, entry.start) : [];
    const items = list.map((e) => docText.slice(e.start, e.end));
    const ids = items.map((t) => { try { return Number(JSON.parse(t).id); } catch { return NaN; } });
    let id = op.id;
    const find = () => {
      const i = ids.findIndex((x) => x === Number(op.id));
      if (i < 0) throw new Error("That comment isn't in the file any more.");
      return i;
    };
    if (op.type === "add") {
      id = ids.reduce((m, x) => (Number.isFinite(x) ? Math.max(m, x) : m), 0) + 1;
      items.push(newThreadJson({ ...op.thread, id }));
    } else if (op.type === "reply") {
      const i = find();
      const t = JSON.parse(items[i]);
      const replies = Array.isArray(t.replies) ? t.replies : [];
      const m = members(items[i], 0);
      const old = m.members.find((x) => x.key === "replies");
      const kept = old ? elements(items[i], old.start).map((e) => items[i].slice(e.start, e.end)) : replies.map(replyJson);
      let text = setMember(items[i], "replies", `[${[...kept, replyJson(op)].join(",")}]`, "resolved");
      text = setMember(text, "resolved", "false", "edited");
      text = setMember(text, "read_by", `[${str(op.author)}]`, "replies");
      items[i] = text;
    } else if (op.type === "resolve") {
      const i = find();
      items[i] = setMember(items[i], "resolved", op.resolved === false ? "false" : "true", "created");
    } else if (op.type === "delete") {
      items.splice(find(), 1);
    } else throw new Error(`Unknown comment change: ${op.type}`);

    const value = `[${items.join(",")}]`;
    if (entry) return { text: docText.slice(0, entry.start) + value + docText.slice(entry.end), id };
    // No comments yet: the entry goes after document_colors, as FigCraft orders it (else at the end).
    const after = top.members.find((m) => m.key === "document_colors") || top.members[top.members.length - 1];
    if (after) return { text: `${docText.slice(0, after.end)},"comments":${value}${docText.slice(after.end)}`, id };
    const close = top.end - 1;
    return { text: `${docText.slice(0, close)}"comments":${value}${docText.slice(close)}`, id };
  }

  // ---------------------------------------------------------------- the file

  const decoder = typeof TextDecoder !== "undefined" ? new TextDecoder("utf-8") : null;
  const encoder = typeof TextEncoder !== "undefined" ? new TextEncoder() : null;

  /** A .figcraft file's bytes → { model, docText }. */
  async function load(bytes) {
    const b = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    if (!Zip.isZip(b)) throw new Error("This file isn't a FigCraft document (it isn't a ZIP archive).");
    const dir = Zip.directory(b);
    const data = await Zip.read(b, DOC, dir);
    if (!data) throw new Error("This archive has no document.json: it isn't a FigCraft document.");
    const docText = decoder.decode(data);
    const doc = JSON.parse(docText);
    const entries = new Map(dir.entries.map((e) => [e.name, e]));
    const images = async (key) => {
      const e = entries.get(`images/${key}`);
      return e ? Zip.read(b, e, dir, D.MAX_IMAGE) : null;
    };
    const model = toModel(doc, images);
    model.thumbnail = entries.has("thumbnail.png") ? () => Zip.read(b, entries.get("thumbnail.png"), dir, D.MAX_IMAGE) : null;
    return { model, docText };
  }

  /**
   * The file with one change to its comments (see changeComments), made on `bytes` as they are now (read again just
   * before, so a design saved meanwhile is kept): only document.json's "comments" changes, every other entry is copied
   * as it was. Returns { bytes, id, threads }.
   */
  async function writeComment(bytes, op, opts) {
    const b = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    const data = await Zip.read(b, DOC);
    if (!data) throw new Error("This archive has no document.json.");
    const text = decoder.decode(data);
    const changed = changeComments(text, op);
    const out = await Zip.replace(b, DOC, encoder.encode(changed.text), opts);
    return { bytes: out, id: changed.id, threads: threadsOf(JSON.parse(changed.text)) };
  }

  return { load, toModel, threadsOf, changeComments, writeComment, members, elements, textStyle, paint };
});
