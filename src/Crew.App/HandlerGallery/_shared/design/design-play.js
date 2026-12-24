// Playing a design's prototype: the rules, without a page (design-player.js shows them). Which screens play, what a
// layer's links do, variables and expressions, the design as it is after variables and component states changed it
// (live), and the in-between pictures of a smart animate (tween). The file's own model is never changed.
// The loaders give each layer
//   links: [{ on, ms, key, actions }], on: click · down · up · press (while pressed) · hover (while hovering) · enter ·
//     leave · drag · delay · key · keyup; key: { code, shift, ctrl, alt, meta } (code: the browser's keyCode)
//   binds: { field: variable id } (visible, characters, opacity, width, height, cornerRadius, radii/<i>, strokeWeight,
//     fontSize, gap, padding/<i>, fills/<i>, strokes/<i>) and modes: { collection id: mode id }
// each page flows: [{ name, start }] and stage (the colour behind a playing prototype), and actions of these types:
//   navigate { dest, keepScroll } · back · url { url } · overlay { dest, place } · swap { dest, place } · close ·
//   scroll { dest, offset } · state { dest } · set { variable, expr } · mode { collection, mode } ·
//   if { blocks: [{ when, actions }] } — with `transition` (null: at once) where it moves something.
// Loaded by the FigCraft viewer page (window.CrewDesignPlay) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./design-core.js"));
  else root.CrewDesignPlay = make(root.CrewDesign);
})(typeof self !== "undefined" ? self : this, function (D) {
  "use strict";

  const SCREENS = new Set(["frame", "component", "instance"]);
  const CONTAINERS = new Set(["frame", "component", "instance", "group", "section", "componentSet"]);
  const MAX_MS = 10000, MAX_DELAY = 600000, MAX_DEPTH = 32, MAX_TEXT = 20000;

  // ---------------------------------------------------------------- links

  /** Every action in a list, those inside conditions too. */
  function* actionsIn(list, depth) {
    for (const a of list || []) {
      yield a;
      if (a.type === "if" && (depth || 0) < MAX_DEPTH) for (const b of a.blocks) yield* actionsIn(b.actions, (depth || 0) + 1);
    }
  }

  /** A layer's links: its own, and for a copy its component's for what it has none of its own. */
  function linksOf(model, n) {
    const own = n.links || [];
    if (n.type !== "instance" || !n.instance) return own;
    const main = model.nodes.get(n.instance.main);
    if (!main || !main.links || !main.links.length) return own;
    return own.length ? own.concat(main.links.filter((l) => !own.some((o) => o.on === l.on))) : main.links;
  }

  /** The page's screens: its visible top-level frames (a section's too), in reading order: rows down, then across. */
  function screensOf(model, page) {
    const list = [];
    const add = (id) => {
      const n = model.nodes.get(id);
      if (!n || !n.visible) return;
      if (n.type === "section") { for (const c of n.children) add(c); return; }
      const b = SCREENS.has(n.type) ? D.bounds(model, id) : null;
      if (b && b[2] > 0 && b[3] > 0) list.push({ id, b });
    };
    for (const id of page ? page.children : []) add(id);
    list.sort((p, q) => p.b[1] - q.b[1] || p.b[0] - q.b[0]);
    const out = [];
    while (list.length) {
      const top = list[0].b;
      const row = list.filter((s) => s.b[1] < top[1] + top[3] / 2);
      for (const s of row) list.splice(list.indexOf(s), 1);
      out.push(...row.sort((p, q) => p.b[0] - q.b[0]).map((s) => s.id));
    }
    return out;
  }

  /** The screens a start leads to, itself first, nearest first; through its popups and component states too. */
  function reachable(model, start) {
    if (!model.nodes.has(start)) return [];
    const out = [start], queue = [start], seen = new Set([start]);
    for (let i = 0; i < queue.length; i++) {
      for (const n of D.walk(model, queue[i])) {
        for (const l of linksOf(model, n)) {
          for (const a of actionsIn(l.actions)) {
            if (a.dest == null || a.type === "scroll" || !model.nodes.has(a.dest)) continue;
            if (a.type === "navigate" && !out.includes(a.dest)) out.push(a.dest);
            if (!seen.has(a.dest)) { seen.add(a.dest); queue.push(a.dest); }
          }
        }
      }
    }
    return out;
  }

  /** What can be played on a page: each flow whose links lead somewhere, then all its frames. [{ name, screens }] */
  function listsOf(model, page) {
    const all = screensOf(model, page);
    const lists = [];
    for (const f of (page && page.flows) || []) {
      const n = model.nodes.get(f.start);
      if (!n || !n.visible) continue;
      const screens = reachable(model, f.start);
      if (screens.length > 1 || hotspots(model, f.start).length) lists.push({ name: f.name || n.name || "Flow", screens });
    }
    // A link may lead to a frame that isn't at the top of the page: it plays too.
    const full = all.slice();
    for (const id of all) for (const to of reachable(model, id)) if (!full.includes(to)) full.push(to);
    if (full.length) lists.push({ name: "All frames", screens: full });
    return lists;
  }

  /** Where Play starts: the selected layer's screen (in its flow when it has one), else the first flow, else the first frame. */
  function startOf(model, lists, selected) {
    for (let id = selected; id != null && model.nodes.has(id); id = model.nodes.get(id).parent) {
      const first = lists.findIndex((l) => l.screens[0] === id);
      const list = first >= 0 ? first : lists.findIndex((l) => l.screens.includes(id));
      if (list >= 0) return { list, screen: id };
    }
    return lists.length ? { list: 0, screen: lists[0].screens[0] } : null;
  }

  /** Whether a point (page space) is in a layer's box. */
  function inside(model, n, x, y) {
    if (n.type === "group" || n.type === "boolean") {
      const b = D.bounds(model, n.id);
      return !!b && D.contains(b, x, y);
    }
    const inv = D.invert(D.absolute(model, n.id));
    if (!inv) return false;
    const [lx, ly] = D.apply(inv, x, y);
    return lx >= 0 && ly >= 0 && lx <= n.width && ly <= n.height;
  }

  /** The layers with one of these links under a point (page space): the front one first, then those around it. */
  function under(model, id, x, y, kinds) {
    const n = model.nodes.get(id);
    if (!n || !n.visible) return [];
    const inBox = inside(model, n, x, y);
    const mine = inBox && linksOf(model, n).some((l) => kinds.includes(l.on)) ? [id] : [];
    if (inBox || !n.clip) {
      for (let i = n.children.length - 1; i >= 0; i--) {
        const c = under(model, n.children[i], x, y, kinds);
        if (c.length) return c.concat(mine);
      }
    }
    return mine;
  }

  const PRESSES = ["click", "down", "up", "press", "drag"];

  /** The layers of a screen a press does something on. */
  function hotspots(model, id) {
    const out = [];
    const add = (k) => {
      const n = model.nodes.get(k);
      if (!n || !n.visible) return;
      if (linksOf(model, n).some((l) => PRESSES.includes(l.on))) out.push(k);
      for (const c of n.children) add(c);
    };
    add(id);
    return out;
  }

  /** The links of a screen that run by themselves: its own and its component copies'. [{ node, state, index, link }] */
  function delaysOf(model, id) {
    const out = [];
    const add = (k) => {
      const n = model.nodes.get(k);
      if (!n || !n.visible) return;
      if (k === id || n.type === "instance") {
        linksOf(model, n).forEach((link, index) => { if (link.on === "delay") out.push({ node: k, state: n.instance ? n.instance.main : null, index, link }); });
      }
      for (const c of n.children) add(c);
    };
    add(id);
    return out;
  }

  /** The copy a "change to" link changes: the nearest around the layer whose component is in the same set, else the nearest. */
  function instanceFor(model, id, dest) {
    const set = (model.nodes.get(dest) || {}).parent;
    let first = null;
    for (let n = model.nodes.get(id); n; n = n.parent != null ? model.nodes.get(n.parent) : null) {
      if (n.type !== "instance" || !n.instance) continue;
      if (first == null) first = n.id;
      const main = model.nodes.get(n.instance.main);
      if (set != null && main && main.parent === set) return n.id;
    }
    return first;
  }

  // ---------------------------------------------------------------- keys

  const CODES = {
    backspace: 8, tab: 9, enter: 13, return: 13, escape: 27, esc: 27, space: 32, spacebar: 32, " ": 32, pageup: 33, pagedown: 34,
    end: 35, home: 36, left: 37, arrowleft: 37, up: 38, arrowup: 38, right: 39, arrowright: 39, down: 40, arrowdown: 40,
    insert: 45, delete: 46, del: 46, ";": 186, "=": 187, plus: 187, "+": 187, ",": 188, "-": 189, minus: 189, ".": 190, "/": 191,
    "`": 192, "[": 219, "\\": 220, "]": 221, "'": 222,
  };
  const MODS = { shift: "shift", ctrl: "ctrl", control: "ctrl", alt: "alt", option: "alt", cmd: "meta", command: "meta", meta: "meta", win: "meta" };
  const MOD_CODES = { 16: "shift", 17: "ctrl", 18: "alt", 91: "meta", 92: "meta", 93: "meta" };

  /** A key as FigCraft writes it ("Shift+K", "Escape") → { code, shift, ctrl, alt, meta }; null for a controller's. */
  function keyNamed(text) {
    const s = String(text || "");
    if (!s || /^gamepad\b/i.test(s)) return null;
    const out = { code: 0, shift: false, ctrl: false, alt: false, meta: false };
    const parts = s === "+" ? ["+"] : s.replace(/\+\+$/, "+plus").split("+");
    for (const p of parts) {
      const k = p.length > 1 ? p.trim().toLowerCase() : p.toLowerCase();
      const f = /^f(\d{1,2})$/.exec(k);
      if (MODS[k] && parts.length > 1) out[MODS[k]] = true;
      else if (/^[a-z0-9]$/.test(k)) out.code = k.toUpperCase().charCodeAt(0);
      else if (f && f[1] >= 1 && f[1] <= 12) out.code = 111 + Number(f[1]);
      else if (CODES[k]) out.code = CODES[k];
    }
    return out.code ? out : null;
  }

  /** Figma's list of key codes ([16, 75]) → the same. */
  function keyCoded(codes) {
    const out = { code: 0, shift: false, ctrl: false, alt: false, meta: false };
    for (const c of codes || []) if (MOD_CODES[c]) out[MOD_CODES[c]] = true; else out.code = Number(c) || 0;
    return out.code ? out : null;
  }

  const keyIs = (k, e) => !!k && e.keyCode === k.code && !!e.shiftKey === k.shift && !!e.ctrlKey === k.ctrl && !!e.altKey === k.alt && !!e.metaKey === k.meta;

  /** The links a key press runs on a screen, with their layers: [{ node, link }]. */
  function keyLinks(model, id, on, e) {
    const out = [];
    const add = (k) => {
      const n = model.nodes.get(k);
      if (!n || !n.visible) return;
      for (const link of linksOf(model, n)) if (link.on === on && keyIs(link.key, e)) out.push({ node: k, link });
      for (const c of n.children) add(c);
    };
    add(id);
    return out;
  }

  // ---------------------------------------------------------------- transitions

  /** A cubic Bézier's y at x = t (CSS's cubic-bezier). */
  function bezier([x1, y1, x2, y2], t) {
    const at = (a, b, s) => 3 * a * s * (1 - s) * (1 - s) + 3 * b * s * s * (1 - s) + s * s * s;
    let lo = 0, hi = 1, s = t;
    for (let i = 0; i < 24; i++) { if (at(x1, x2, s) < t) lo = s; else hi = s; s = (lo + hi) / 2; }
    return at(y1, y2, s);
  }

  /** A spring's way from 0 to 1, its settling time stretched over t = 0…1. */
  function spring([mass, stiffness, damping], t) {
    const w = Math.sqrt(stiffness / mass), z = damping / (2 * Math.sqrt(stiffness * mass));
    const s = t * (6 / (Math.min(z, 1) * w));
    if (z >= 1) return 1 - Math.exp(-w * s) * (1 + w * s);
    const wd = w * Math.sqrt(1 - z * z);
    return 1 - Math.exp(-z * w * s) * (Math.cos(wd * s) + ((z * w) / wd) * Math.sin(wd * s));
  }

  const CURVES = { easeInBack: [0.3, -0.05, 0.7, -0.5], easeOutBack: [0.45, 1.45, 0.8, 1], easeInOutBack: [0.7, -0.4, 0.4, 1.4] };
  const SPRINGS = { gentle: [1, 100, 15], quick: [1, 300, 20], bouncy: [1, 600, 15], slow: [1, 80, 20] };

  /** How far along a move is at t (0…1). A back curve or a spring goes past 1 on its way. */
  function ease(name, t) {
    if (t <= 0) return 0;
    if (t >= 1) return 1;
    if (name && typeof name === "object") return name.spring ? spring(name.spring, t) : bezier(name.bezier, t);
    if (name === "linear") return t;
    if (name === "easeIn") return t * t * t;
    if (name === "easeInOut") return t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2;
    if (CURVES[name]) return bezier(CURVES[name], t);
    if (SPRINGS[name]) return spring(SPRINGS[name], t);
    return 1 - Math.pow(1 - t, 3);
  }

  const between = (v, lo, hi) => Math.min(hi, Math.max(lo, v));

  /** An easing from numbers: { bezier: [x1, y1, x2, y2] } or { spring: [mass, stiffness, damping] }; null when they aren't. */
  function curve(kind, list) {
    const v = Array.from(list || [], Number);
    if (kind === "bezier" && v.length === 4 && v.every(Number.isFinite)) return { bezier: [between(v[0], 0, 1), between(v[1], -5, 5), between(v[2], 0, 1), between(v[3], -5, 5)] };
    if (kind === "spring" && v.length === 3 && v.every((x) => Number.isFinite(x) && x > 0)) return { spring: v };
    return null;
  }

  const DIRS = { left: [-1, 0], right: [1, 0], top: [0, -1], bottom: [0, 1] };

  /**
   * Both screens part-way through a transition (k: 0…1, eased): each one's offset as a share of the screen's size, its
   * opacity, and which is in front. A direction is the way things move ("left": the new screen comes from the right).
   */
  function mix(tr, k) {
    const [dx, dy] = DIRS[tr.direction] || DIRS.left;
    const still = { x: 0, y: 0, a: 1 };
    const coming = { x: -dx * (1 - k) || 0, y: -dy * (1 - k) || 0, a: 1 };
    const going = (far) => ({ x: dx * k * far || 0, y: dy * k * far || 0, a: 1 });
    if (tr.type === "push") return { from: going(1), to: coming, front: "to" };
    if (tr.type === "slideIn") return { from: going(0.3), to: coming, front: "to" };
    if (tr.type === "moveIn") return { from: still, to: coming, front: "to" };
    if (tr.type === "slideOut" || tr.type === "moveOut") return { from: going(1), to: still, front: "from" };
    return { from: still, to: { x: 0, y: 0, a: between(k, 0, 1) }, front: "to" };
  }

  /** A transition as a loader reads it, its numbers kept within reason; null is instant. */
  function transition(type, direction, ms, easing) {
    const d = between(Number(ms) || 0, 0, MAX_MS);
    if (!type || type === "instant" || !d) return null;
    const known = ["push", "slideIn", "slideOut", "moveIn", "moveOut", "smartAnimate"].includes(type);
    return { type: known ? type : "dissolve", direction: DIRS[direction] ? direction : "left", ms: d, easing: easing || "easeOut" };
  }
  const delay = (ms) => between(Number(ms) || 0, 0, MAX_DELAY);

  // ---------------------------------------------------------------- variables and expressions

  /** What playing changed: variables' values, collections' modes, and which component each copy shows. */
  const state = () => ({ vars: new Map(), modes: new Map(), states: new Map() });

  function table(model) {
    if (!model._vars) {
      const v = model.variables || {};
      model._vars = {
        byId: new Map((v.variables || []).map((x) => [x.id, x])),
        sets: new Map((v.collections || []).map((c) => [c.id, c])),
      };
    }
    return model._vars;
  }

  /** The mode a collection is in for a layer: the layer's own or one around it, then the one played, then the screen's. */
  function modeOf(model, st, nodeId, collection) {
    let screen;
    for (let n = model.nodes.get(nodeId), i = 0; n && i < 1000; i++) {
      const m = n.modes && n.modes[collection];
      const up = n.parent != null ? model.nodes.get(n.parent) : null;
      if (m != null) { if (up) return m; screen = m; }
      n = up;
    }
    if (st.modes.has(collection)) return st.modes.get(collection);
    if (screen != null) return screen;
    const set = table(model).sets.get(collection);
    return set && set.modes[0] ? set.modes[0].id : null;
  }

  /** A variable's value for a layer. mode: a given one. undefined when there is none. */
  function valueOf(model, st, id, nodeId, mode, depth) {
    const v = table(model).byId.get(id);
    if (!v || (depth || 0) > MAX_DEPTH) return undefined;
    if (mode == null && st.vars.has(id)) return st.vars.get(id);
    const m = mode != null ? mode : modeOf(model, st, nodeId, v.collection);
    const values = v.values || {};
    const val = m in values ? values[m] : Object.values(values)[0];
    if (val && typeof val === "object" && "alias" in val) return valueOf(model, st, val.alias, nodeId, null, (depth || 0) + 1);
    return val === null ? undefined : val;
  }

  const wordOf = (v) => (typeof v === "number" ? String(Number(v.toFixed(6))) : String(v));
  const same = (a, b) => (a && b && typeof a === "object" && typeof b === "object" ? ["r", "g", "b", "a"].every((k) => Math.abs((a[k] == null ? 1 : a[k]) - (b[k] == null ? 1 : b[k])) < 1e-4) : a === b);

  /** An expression's value for a layer: { value } · { variable, mode? } · { modeOf } · { op, args }. undefined when it has none. */
  function evaluate(model, st, e, nodeId, depth) {
    if (!e || (depth || 0) > MAX_DEPTH) return undefined;
    if ("value" in e) return e.value;
    if (e.variable != null) return valueOf(model, st, e.variable, nodeId, e.mode);
    if (e.modeOf != null) {
      const set = table(model).sets.get(e.modeOf), id = modeOf(model, st, nodeId, e.modeOf);
      const m = set && set.modes.find((x) => x.id === id);
      return m ? m.name : undefined;
    }
    const v = (e.args || []).map((x) => evaluate(model, st, x, nodeId, (depth || 0) + 1));
    if (!v.length || v.some((x) => x === undefined)) return undefined;
    const [a, b] = v;
    const numbers = v.every((x) => typeof x === "number");
    const n = (x) => (numbers && Number.isFinite(x) ? x : undefined);
    switch (e.op) {
      case "add": return numbers ? n(v.reduce((x, y) => x + y)) : v.every((x) => typeof x !== "object") ? v.map(wordOf).join("").slice(0, MAX_TEXT) : undefined;
      case "subtract": return n(a - b);
      case "multiply": return n(v.reduce((x, y) => x * y));
      case "divide": return n(a / b);
      case "negate": return n(-a);
      case "equals": return same(a, b);
      case "notEqual": return !same(a, b);
      case "less": return numbers ? a < b : undefined;
      case "lessOrEqual": return numbers ? a <= b : undefined;
      case "greater": return numbers ? a > b : undefined;
      case "greaterOrEqual": return numbers ? a >= b : undefined;
      case "and": return v.every((x) => x === true);
      case "or": return v.some((x) => x === true);
      case "not": return typeof a === "boolean" ? !a : undefined;
      default: return undefined;
    }
  }

  /** What a "set variable" action sets it to, or undefined when that isn't a value of the variable's type. */
  function settingOf(model, st, a, nodeId) {
    const v = table(model).byId.get(a.variable);
    if (!v) return undefined;
    let x = evaluate(model, st, a.expr, nodeId);
    if (v.type === "color") {
      if (typeof x === "string") x = D.parseHex(x) || undefined;
      return x && typeof x === "object" && Number.isFinite(x.r) ? x : undefined;
    }
    if (v.type === "string") return x === undefined || typeof x === "object" ? undefined : wordOf(x);
    if (v.type === "number") return typeof x === "number" ? x : undefined;
    if (v.type === "boolean") return typeof x === "boolean" ? x : undefined;
    return undefined;
  }

  /** The actions a condition runs: those of the first block that holds (one without a condition always does). */
  function blockOf(model, st, a, nodeId) {
    for (const b of a.blocks) if (!b.when || evaluate(model, st, b.when, nodeId) === true) return b.actions;
    return [];
  }

  // ---------------------------------------------------------------- the design as played

  /**
   * The model with what playing changed: copies showing another component, and layers bound to changed variables. Layers
   * that change are new objects; the rest are the file's own. textSize(layer) → { width, height } of its text laid out.
   */
  function live(model, st, textSize) {
    const nodes = new Map(model.nodes);
    for (const [id, n] of model.extra || []) if (!nodes.has(id)) nodes.set(id, n);
    const out = { nodes, variables: model.variables, _vars: table(model) };
    if (!st.states.size && !st.vars.size && !st.modes.size) return out;
    const mine = new Set(); // the layers already copied here
    const dirty = new Set(); // auto-layout frames to lay out again
    const edit = (id) => {
      const n = nodes.get(id);
      if (!n || mine.has(id)) return n;
      const c = { ...n, transform: n.transform.slice() };
      if (n.text) c.text = { ...n.text, _layout: null };
      nodes.set(id, c);
      mine.add(id);
      return c;
    };
    const touch = (id) => { if (id != null) dirty.add(id); };

    for (const [id, to] of st.states) showState(id, to);

    if (st.vars.size || st.modes.size) {
      const known = new Map();
      const changed = (id, depth) => {
        if (known.has(id)) return known.get(id);
        const v = out._vars.byId.get(id);
        if (!v || depth > MAX_DEPTH) return false;
        const yes = st.vars.has(id) || st.modes.has(v.collection)
          || Object.values(v.values || {}).some((x) => x && typeof x === "object" && "alias" in x && changed(x.alias, depth + 1));
        known.set(id, yes);
        return yes;
      };
      for (const n of [...nodes.values()]) {
        for (const field in n.binds || {}) {
          if (!changed(n.binds[field], 0)) continue;
          const v = valueOf(out, st, n.binds[field], n.id);
          if (v !== undefined) setField(edit(n.id), field, v);
        }
      }
    }
    layOut();
    return out;

    /** A text layer's box around its new text; the side it's aligned to stays put. */
    function fitText(n) {
      const kind = n.text.autoResize;
      if (kind !== "widthAndHeight" && kind !== "height") return;
      const s = textSize(n);
      if (kind === "widthAndHeight") {
        const share = n.text.alignH === "center" ? 0.5 : n.text.alignH === "right" ? 1 : 0;
        n.transform[4] += (n.width - s.width) * share;
        n.width = s.width;
      }
      n.height = s.height;
      touch(n.parent);
    }

    function setText(n, characters) {
      const first = (n.text.runs || []).find((r) => r.start === 0);
      n.text = { ...n.text, characters, runs: [], glyphs: null, _layout: null, style: first ? { ...n.text.style, ...first.style } : n.text.style };
      fitText(n);
    }

    function setField(n, field, v) {
      const [name, at] = field.split("/");
      const num = typeof v === "number" && Number.isFinite(v) ? v : null;
      const i = Number(at) || 0;
      const resized = () => { n.geometry = null; touch(n.parent); if (n.layout) touch(n.id); };
      if (name === "visible") { if (typeof v === "boolean") { n.visible = v; touch(n.parent); } }
      else if (name === "characters") { if (n.text && typeof v !== "object") setText(n, wordOf(v)); }
      else if (name === "fills" || name === "strokes") {
        if (!v || typeof v !== "object" || !Number.isFinite(v.r)) return;
        n[name] = n[name].map((p, k) => (k === i && p.type === "solid" ? { ...p, color: { r: v.r, g: v.g, b: v.b, a: v.a == null ? 1 : v.a } } : p));
      } else if (num == null) return;
      else if (name === "opacity") n.opacity = between(num / 100, 0, 1);
      else if (name === "cornerRadius") { n.radii = [num, num, num, num].map((r) => Math.max(0, r)); n.geometry = null; }
      else if (name === "radii") { n.radii = (n.radii || [0, 0, 0, 0]).map((r, k) => (k === i ? Math.max(0, num) : r)); n.geometry = null; }
      else if (name === "width" || name === "height") { n[name] = between(num, 0, 1e5); resized(); }
      else if (name === "strokeWeight") { if (n.stroke) { n.stroke = { ...n.stroke, weight: Math.max(0, num) }; n.geometry = null; } }
      else if (name === "fontSize") {
        if (!n.text || num <= 0) return;
        n.text = { ...n.text, glyphs: null, _layout: null, style: { ...n.text.style, size: num }, runs: (n.text.runs || []).map((r) => ({ ...r, style: { ...r.style, size: num } })) };
        fitText(n);
      } else if (n.layout && name === "gap") { n.layout = { ...n.layout, gap: num }; touch(n.id); }
      else if (n.layout && name === "padding") { n.layout = { ...n.layout, padding: n.layout.padding.map((p, k) => (k === i ? num : p)) }; touch(n.id); }
    }

    /** Layers by their names' path under a layer ("Row/Label", the second of a name "Row/Label#1"). */
    function named(id, path, into) {
      const n = nodes.get(id), count = {};
      for (const c of n ? n.children : []) {
        const k = nodes.get(c);
        if (!k) continue;
        const i = (count[k.name] = (count[k.name] || 0) + 1) - 1;
        const p = `${path}/${k.name}${i ? `#${i}` : ""}`;
        into.set(p, k);
        named(c, p, into);
      }
      return into;
    }

    /** A copy shows another component: that one's layers, with what this copy had changed (texts, colours, hidden layers). */
    function showState(id, to) {
      const n = nodes.get(id), comp = nodes.get(to);
      if (!n || !comp || !n.instance || n.instance.main === to) return;
      const main = nodes.get(n.instance.main);
      const had = named(id, "", new Map()), was = main ? named(main.id, "", new Map()) : new Map();
      const differs = (a, b, k) => JSON.stringify(a[k]) !== JSON.stringify(b[k]);
      const copy = (src, parent, path, depth) => {
        const s = nodes.get(src);
        const cid = `${id}~${to}~${src}`;
        const c = { ...s, id: cid, parent, children: [], transform: s.transform.slice() };
        if (s.text) c.text = { ...s.text, _layout: null };
        nodes.set(cid, c);
        mine.add(cid);
        const mineWas = had.get(path), mainWas = was.get(path);
        if (mineWas && mainWas && mineWas.type === c.type) {
          if (differs(mineWas, mainWas, "fills")) c.fills = mineWas.fills;
          if (mineWas.visible !== mainWas.visible) { c.visible = mineWas.visible; touch(parent); }
          if (c.text && mineWas.text && mainWas.text && mineWas.text.characters !== mainWas.text.characters) setText(c, mineWas.text.characters);
        }
        if (depth < MAX_DEPTH) c.children = kidsOf(s, cid, path, depth + 1);
        return cid;
      };
      const kidsOf = (s, parent, path, depth) => {
        const count = {};
        return s.children.filter((k) => nodes.has(k)).map((k) => {
          const name = nodes.get(k).name;
          const i = (count[name] = (count[name] || 0) + 1) - 1;
          return copy(k, parent, `${path}/${name}${i ? `#${i}` : ""}`, depth);
        });
      };
      const c = edit(id);
      const kept = (k) => main && differs(n, main, k);
      for (const k of ["fills", "strokes", "stroke", "radii", "effects", "opacity"]) if (!kept(k)) c[k] = comp[k];
      for (const k of ["smoothing", "clip", "layout", "binds", "geometry"]) c[k] = comp[k];
      if (!main || (main.width === n.width && main.height === n.height)) {
        if (c.width !== comp.width || c.height !== comp.height) touch(c.parent);
        c.width = comp.width;
        c.height = comp.height;
      } else { c.geometry = null; if (c.layout) touch(id); }
      c.instance = { ...n.instance, main: to };
      c.children = kidsOf(comp, id, "", 1);
    }

    // Auto layout, where a layer in it changed: rows and columns (a wrapping or grid frame stays as it was).
    function layOut() {
      const depth = (id) => { let d = 0; for (let n = nodes.get(id); n && n.parent != null && d < 1000; n = nodes.get(n.parent)) d++; return d; };
      for (let left = 5000; dirty.size && left > 0; left--) {
        let id = null, deep = -1;
        for (const k of dirty) { const d = depth(k); if (d > deep) { deep = d; id = k; } }
        dirty.delete(id);
        const f = nodes.get(id);
        if (!f) continue;
        if (f.type === "group") { touch(f.parent); continue; }
        if (f.layout && !f.layout.wrap && (f.layout.mode === "horizontal" || f.layout.mode === "vertical")) arrange(id);
      }
    }

    function arrange(id) {
      const f = edit(id), L = f.layout, row = L.mode === "horizontal";
      const M = row ? "width" : "height", C = row ? "height" : "width";
      const sm = row ? "sizingH" : "sizingV", sc = row ? "sizingV" : "sizingH";
      const kids = f.children.map((c) => nodes.get(c)).filter((c) => c && c.visible && !(c.child && c.child.absolute));
      const line = L.strokesIncluded && f.stroke && f.stroke.align === "inside" && f.strokes.some((p) => p.visible) ? f.stroke.weight : 0;
      const [pt, pr, pb, pl] = L.padding.map((p) => (p || 0) + line);
      const m0 = row ? pl : pt, m1 = row ? pr : pb, c0 = row ? pt : pl, c1 = row ? pb : pr;
      const hugM = !!f.child && f.child[sm] === "hug", hugC = !!f.child && f.child[sc] === "hug";
      const size = (k, dim, v) => {
        if (Math.abs(k[dim] - v) < 0.01) return;
        const n = edit(k.id);
        n[dim] = Math.max(0, v);
        n.geometry = null;
        if (n.text && dim === "width" && n.text.autoResize === "height") { n.text._layout = null; n.height = textSize(n).height; }
        if (n.layout) dirty.add(n.id);
      };
      const now = (k) => nodes.get(k.id);
      if (!hugC) for (const k of kids) if (k.child && k.child[sc] === "fill") size(k, C, f[C] - c0 - c1);
      const gaps = L.gap * Math.max(0, kids.length - 1);
      if (!hugM) {
        const fill = kids.filter((k) => k.child && k.child[sm] === "fill");
        const rest = f[M] - m0 - m1 - gaps - kids.filter((k) => !fill.includes(k)).reduce((s, k) => s + now(k)[M], 0);
        for (const k of fill) size(k, M, rest / fill.length);
      }
      const used = kids.reduce((s, k) => s + now(k)[M], 0);
      const was = [f.width, f.height];
      if (hugM) f[M] = used + gaps + m0 + m1;
      if (hugC && kids.length) f[C] = Math.max(...kids.map((k) => now(k)[C])) + c0 + c1;
      const spread = L.mainAlign === "spaceBetween" && kids.length > 1 && !hugM;
      const gap = spread ? (f[M] - m0 - m1 - used) / (kids.length - 1) : L.gap;
      const free = f[M] - m0 - m1 - used - gap * Math.max(0, kids.length - 1);
      let at = m0 + (L.mainAlign === "center" ? free / 2 : L.mainAlign === "max" ? free : 0);
      for (const k0 of kids) {
        const k = edit(k0.id);
        const room = f[C] - c0 - c1 - k[C];
        const across = c0 + (L.crossAlign === "center" ? room / 2 : L.crossAlign === "max" ? room : 0);
        k.transform[row ? 4 : 5] = at;
        k.transform[row ? 5 : 4] = across;
        at += k[M] + gap;
      }
      if (was[0] !== f.width || was[1] !== f.height) { f.geometry = null; touch(f.parent); }
    }
  }

  // ---------------------------------------------------------------- smart animate

  const mid = (a, b, k) => a + (b - a) * k;
  const mids = (a, b, k) => a.map((v, i) => mid(v, b[i], k));
  const equal = (a, b) => a === b || JSON.stringify(a) === JSON.stringify(b);

  function midColor(a, b, k) {
    const c = {};
    for (const x of ["r", "g", "b", "a"]) c[x] = between(mid(a[x] == null ? 1 : a[x], b[x] == null ? 1 : b[x], k), 0, 1);
    return c;
  }

  /** Paints part-way: solid colours go from one to the other; others are laid over, coming in. */
  function midPaints(a, b, k) {
    const x = (a || []).filter((p) => p.visible !== false), y = (b || []).filter((p) => p.visible !== false);
    if (equal(x, y)) return b || [];
    const op = (p) => (p.opacity == null ? 1 : p.opacity);
    if (x.length === y.length && x.every((p, i) => p.type === "solid" && y[i].type === "solid")) {
      return y.map((p, i) => ({ ...p, color: midColor(x[i].color, p.color, k), opacity: between(mid(op(x[i]), op(p), k), 0, 1) }));
    }
    const t = between(k, 0, 1);
    return [...x.map((p) => (y.length ? p : { ...p, opacity: op(p) * (1 - t) })), ...y.map((p) => ({ ...p, opacity: op(p) * t }))];
  }

  const plainStyle = (s) => ({ ...s, fills: null, size: 0 });

  /** Whether one layer can become the other by moving and resizing; otherwise one fades into the other. */
  function morphs(a, b) {
    if (a.text || b.text) {
      return !!a.text && !!b.text && a.text.characters === b.text.characters && equal(plainStyle(a.text.style), plainStyle(b.text.style))
        && equal(a.text.runs, b.text.runs) && (a.text.style.size === b.text.style.size || !(a.text.glyphs || b.text.glyphs));
    }
    if (b.type === "vector" || b.type === "boolean") return a.width === b.width && a.height === b.height && equal(a.shape, b.shape) && a.children.length === b.children.length;
    return true;
  }

  /**
   * A smart animate from one screen (or the same one before a change) to another: layers with the same name in the same
   * place of the tree move, resize and recolour; the others fade. Returns at(k) → { nodes, root }: the model to draw at
   * k (0…1, eased), its root at the origin.
   */
  function tween(from, rootA, to, rootB) {
    const A = from.nodes, B = to.nodes;
    const fixed = new Map(); // layers the same all the way: under one that fades, or unchanged
    const memo = new Map();
    const still = (id) => {
      if (memo.has(id)) return memo.get(id);
      const n = A.get(id);
      const yes = !!n && n === B.get(id) && n.children.every(still);
      memo.set(id, yes);
      return yes;
    };
    const keep = (N, id, prefix, parent) => {
      const n = N.get(id);
      const c = prefix || n.parent !== parent ? { ...n, id: prefix + id, parent, children: n.children.filter((k) => N.has(k)).map((k) => prefix + k) } : n;
      fixed.set(c.id, c);
      for (const k of n.children) if (N.has(k)) keep(N, k, prefix, c.id);
      return c;
    };
    const kind = (n) => (CONTAINERS.has(n.type) ? "container" : n.type);
    const seen = (N, n) => n.children.map((c) => N.get(c)).filter((c) => c && c.visible);

    function pair(a, b, parent) {
      if (a === b && still(b.id)) { keep(B, b.id, "", parent); return { id: b.id }; }
      if (!morphs(a, b)) return { id: b.id, fadeOut: keep(A, a.id, "a:", parent), fadeIn: keep(B, b.id, "", parent), a, b };
      const p = { id: b.id, a, b, parent, kids: [] };
      const olds = seen(A, a), used = new Set(), at = new Map();
      for (const c of seen(B, b)) {
        const o = olds.find((x) => !used.has(x) && x.id === c.id) || olds.find((x) => !used.has(x) && x.name === c.name && kind(x) === kind(c));
        if (o) { used.add(o); const q = pair(o, c, b.id); at.set(o, q); p.kids.push(q); } else p.kids.push({ id: c.id, fadeIn: keep(B, c.id, "", b.id) });
      }
      // What goes away keeps its place: just above the layer it was above.
      olds.forEach((o, i) => {
        if (used.has(o)) return;
        const q = { id: `a:${o.id}`, fadeOut: keep(A, o.id, "a:", b.id) };
        const below = i ? p.kids.indexOf(at.get(olds[i - 1])) : -1;
        p.kids.splice(below + 1, 0, q);
        at.set(o, q);
      });
      return p;
    }
    const plan = pair({ ...A.get(rootA), visible: true }, { ...B.get(rootB), visible: true }, null);

    return (k) => {
      const nodes = new Map(fixed);
      const t = between(k, 0, 1);
      const faded = (n, share, tr) => { nodes.set(n.id, { ...n, opacity: (n.opacity == null ? 1 : n.opacity) * share, transform: tr || n.transform }); return n.id; };
      const put = (p) => {
        if (!p.a) {
          if (p.fadeOut) return [faded(p.fadeOut, 1 - t)];
          if (p.fadeIn) return [faded(p.fadeIn, t)];
          return [p.id];
        }
        const { a, b } = p;
        const transform = p.parent === null ? [1, 0, 0, 1, 0, 0] : mids(a.transform, b.transform, k);
        if (p.fadeOut) return [faded(p.fadeOut, 1 - t, transform), faded(p.fadeIn, t, transform)];
        const width = Math.max(0, mid(a.width, b.width, k)), height = Math.max(0, mid(a.height, b.height, k));
        const none = [0, 0, 0, 0];
        const n = {
          ...b, parent: p.parent, transform, width, height, visible: true,
          opacity: between(mid(a.opacity == null ? 1 : a.opacity, b.opacity == null ? 1 : b.opacity, k), 0, 1),
          radii: a.radii || b.radii ? mids(a.radii || none, b.radii || none, k).map((r) => Math.max(0, r)) : null,
          fills: midPaints(a.fills, b.fills, k), strokes: midPaints(a.strokes, b.strokes, k),
          stroke: a.stroke && b.stroke ? { ...b.stroke, weight: Math.max(0, mid(a.stroke.weight, b.stroke.weight, k)) } : b.stroke || a.stroke,
          effects: midEffects(a.effects || [], b.effects || [], k),
          geometry: a.width === b.width && a.height === b.height && equal(a.radii, b.radii) && equal(a.stroke, b.stroke) ? b.geometry : null,
        };
        if (b.text) n.text = a.text.style.size === b.text.style.size ? { ...b.text, _layout: null } : { ...b.text, _layout: null, style: { ...b.text.style, size: Math.max(0.5, mid(a.text.style.size, b.text.style.size, k)) } };
        n.children = p.kids.flatMap(put);
        nodes.set(n.id, n);
        return [n.id];
      };
      const root = put(plan)[0];
      return { nodes, root };
    };
  }

  function midEffects(a, b, k) {
    if (equal(a, b)) return b;
    const clear = (e) => ({ ...e, color: e.color ? { ...e.color, a: 0 } : e.color, radius: /blur/i.test(e.type) ? 0 : e.radius });
    const out = [];
    for (let i = 0; i < Math.max(a.length, b.length); i++) {
      const fits = a[i] && b[i] && a[i].type === b[i].type;
      const pairs = fits ? [[a[i], b[i]]] : [a[i] && [a[i], clear(a[i])], b[i] && [clear(b[i]), b[i]]].filter(Boolean);
      for (const [x, y] of pairs) {
        out.push({
          ...y, visible: x.visible !== false || y.visible !== false,
          color: x.color && y.color ? midColor(x.color, y.color, k) : y.color,
          offset: x.offset && y.offset ? mids(x.offset, y.offset, k) : y.offset,
          radius: Math.max(0, mid(x.radius || 0, y.radius || 0, k)), spread: mid(x.spread || 0, y.spread || 0, k),
        });
      }
    }
    return out;
  }

  // ---------------------------------------------------------------- popups

  const PLACES = {
    center: [0.5, 0.5], topLeft: [0, 0], topCenter: [0.5, 0], topRight: [1, 0],
    bottomLeft: [0, 1], bottomCenter: [0.5, 1], bottomRight: [1, 1],
  };

  /**
   * Where a popup of w × h goes, in the screen's units. place: { position, offset, anchor }; view: the part of the screen
   * on show; trigger: the box of the layer that opened it.
   */
  function popupAt(place, w, h, view, trigger) {
    const t = trigger || view;
    if (place.position === "manual") return place.offset ? [t[0] + place.offset[0], t[1] + place.offset[1]] : [t[0], t[1] + t[3]];
    const [fx, fy] = PLACES[place.position] || PLACES.center;
    const box = place.anchor === "triggerInside" || place.anchor === "triggerOutside" ? t : view;
    const x = box[0] + (box[2] - w) * fx;
    if (place.anchor === "triggerOutside" && fy !== 0.5) return [x, fy ? box[1] + box[3] : box[1] - h];
    return [x, box[1] + (box[3] - h) * fy];
  }

  return {
    screensOf, reachable, listsOf, startOf, linksOf, actionsIn, under, inside, hotspots, delaysOf, instanceFor, keyNamed, keyCoded, keyLinks,
    ease, curve, mix, transition, delay, state, valueOf, evaluate, settingOf, blockOf, live, tween, popupAt,
  };
});
