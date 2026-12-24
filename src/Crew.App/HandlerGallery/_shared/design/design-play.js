// Playing a design's prototype in the design viewer: one screen (a top-level frame) at a time, its links followed on a
// click or after a delay, or stepped through in order when it has none. The loaders give each layer its `links`
// ([{ on: "click"|"delay", ms, action: { type: "navigate"|"back"|"url", dest, url }, transition }]) and each page its
// `flows` ([{ name, start }]) and `stage` (the colour behind a playing prototype). What isn't played yet (overlays,
// variables, conditions, hover and key links) the loaders leave out; smart animate plays as a dissolve.
// Loaded by the FigCraft viewer page (window.CrewDesignPlay) and by the node tests (module.exports: the pure part).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./design-core.js"));
  else root.CrewDesignPlay = make(root.CrewDesign);
})(typeof self !== "undefined" ? self : this, function (D) {
  "use strict";

  const SCREENS = new Set(["frame", "component", "instance"]);
  const MAX_MS = 10000, MAX_DELAY = 600000, MAX_BACK = 500;

  // ---------------------------------------------------------------- pure: screens, flows and links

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

  /** The screens a start leads to through navigate links, itself first, nearest first. */
  function reachable(model, start) {
    const out = [], seen = new Set();
    if (!model.nodes.has(start)) return out;
    seen.add(start);
    out.push(start);
    for (let i = 0; i < out.length; i++) {
      for (const n of D.walk(model, out[i])) {
        for (const l of n.links || []) {
          const to = l.action.type === "navigate" ? l.action.dest : null;
          if (to != null && !seen.has(to) && model.nodes.has(to)) { seen.add(to); out.push(to); }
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
      if (screens.length > 1) lists.push({ name: f.name || n.name || "Flow", screens });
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

  const clickOf = (n) => (n.links || []).find((l) => l.on === "click") || null;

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

  /** The click link at a point (page space) of a screen: the front layer's, else the nearest around it. */
  function linkAt(model, id, x, y) {
    const n = model.nodes.get(id);
    if (!n || !n.visible) return null;
    const inBox = inside(model, n, x, y);
    if (inBox || !n.clip) {
      for (let i = n.children.length - 1; i >= 0; i--) {
        const l = linkAt(model, n.children[i], x, y);
        if (l) return l;
      }
    }
    return inBox ? clickOf(n) : null;
  }

  /** The layers of a screen a click does something on. */
  function hotspots(model, id) {
    const out = [];
    const add = (k) => {
      const n = model.nodes.get(k);
      if (!n || !n.visible) return;
      if (clickOf(n)) out.push(k);
      for (const c of n.children) add(c);
    };
    add(id);
    return out;
  }

  /** The screen's own link that runs by itself. One that would open a web page doesn't: that needs a click. */
  function delayOf(model, id) {
    const n = model.nodes.get(id);
    return ((n && n.links) || []).find((l) => l.on === "delay" && l.action.type !== "url") || null;
  }

  /** How far along a move is at t (0…1). */
  function ease(name, t) {
    if (t <= 0) return 0;
    if (t >= 1) return 1;
    if (name === "linear") return t;
    if (name === "easeIn") return t * t * t;
    if (name === "easeInOut") return t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2;
    return 1 - Math.pow(1 - t, 3);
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
    return { from: still, to: { x: 0, y: 0, a: k }, front: "to" };
  }

  /** A transition as a loader reads it, its numbers kept within reason; null is instant. */
  function transition(type, direction, ms, easing) {
    const d = Math.min(MAX_MS, Math.max(0, Number(ms) || 0));
    if (!type || type === "instant" || !d) return null;
    const known = ["push", "slideIn", "slideOut", "moveIn", "moveOut"].includes(type);
    return { type: known ? type : "dissolve", direction: DIRS[direction] ? direction : "left", ms: d, easing: easing || "easeOut" };
  }
  const delay = (ms) => Math.min(MAX_DELAY, Math.max(0, Number(ms) || 0));

  // ---------------------------------------------------------------- the player

  /**
   * The player in a mounted viewer. host: { root, bar, stage, renderer, model(), page(), selected(), colors(), images(id),
   * link(href), leave() }. Returns { on, start(), stop(), refresh(), changed() }.
   */
  function player(host) {
    const doc = document;
    const ico = (g) => `<span class="crew-ico" aria-hidden="true">${g}</span>`;
    const bar = doc.createElement("div");
    bar.className = "crew-bar dv-playbar";
    bar.setAttribute("role", "toolbar");
    bar.setAttribute("aria-label", "Prototype");
    bar.hidden = true;
    bar.innerHTML = `
<div class="dv-playside"><select class="dv-flow" aria-label="Flow"></select></div>
<button type="button" class="crew-btn crew-icon" data-p="prev" aria-label="Previous frame">${ico("\uE76B")}</button>
<span class="dv-pct" aria-live="polite"></span>
<button type="button" class="crew-btn crew-icon" data-p="next" aria-label="Next frame">${ico("\uE76C")}</button>
<div class="dv-playside dv-playend">
  <button type="button" class="crew-btn crew-icon" data-p="restart" aria-label="Restart">${ico("\uE72C")}</button>
  <span class="dv-sep" aria-hidden="true"></span>
  <button type="button" class="crew-btn" data-p="fit">Fit</button>
  <button type="button" class="crew-btn" data-p="one">100%</button>
  <span class="dv-sep" aria-hidden="true"></span>
  <button type="button" class="crew-btn" data-p="stop">${ico("\uE71A")}<span>Stop</span></button>
</div>`;
    host.bar.after(bar);
    const layer = doc.createElement("div");
    layer.className = "dv-play";
    layer.hidden = true;
    const canvas = doc.createElement("canvas");
    canvas.setAttribute("aria-hidden", "true");
    layer.appendChild(canvas);
    host.stage.appendChild(layer);
    const ctx = canvas.getContext("2d");
    const flow = bar.querySelector(".dv-flow"), count = bar.querySelector(".dv-pct");
    const b = (p) => bar.querySelector(`[data-p=${p}]`);

    let on = false, model = null, lists = [], list = 0, at = null;
    let back = []; // [{ id, tr }] screens Back returns to, with the transition that left them
    let fit = true, scroll = [0, 0];
    let W = 1, H = 1, dpr = 1;
    let raf = 0, timer = 0;
    let anim = null; // { from, to, tr, reverse, t0 }
    let flash = 0; // when the hotspots were last flashed
    let shot = null; // { key, canvas }: the screen as drawn, for frames that only fade the hotspots

    const calm = () => self.matchMedia && self.matchMedia("(prefers-reduced-motion:reduce)").matches;
    const screens = () => (lists[list] ? lists[list].screens : []);

    /** Where a screen is on the stage: { z, x, y } from page space, and its box in CSS px. */
    function place(id, off) {
      const box = D.bounds(model, id) || [0, 0, 1, 1];
      const pad = 24;
      const z = fit ? Math.min(2, Math.max(0.02, Math.min((W - 2 * pad) / box[2], (H - 2 * pad) / box[3]))) : 1;
      const w = box[2] * z, h = box[3] * z;
      const o = off || [0, 0];
      const x = w <= W ? (W - w) / 2 : -o[0], y = h <= H ? (H - h) / 2 : -o[1];
      return { z, x: x - box[0] * z, y: y - box[1] * z, box: [x, y, w, h] };
    }

    function render(id, off) {
      const c = doc.createElement("canvas");
      c.width = canvas.width;
      c.height = canvas.height;
      const cx = c.getContext("2d");
      const p = place(id, off);
      cx.beginPath();
      cx.rect(p.box[0] * dpr, p.box[1] * dpr, p.box[2] * dpr, p.box[3] * dpr);
      cx.clip();
      const n = model.nodes.get(id);
      const parent = n.parent != null && model.nodes.has(n.parent) ? D.absolute(model, n.parent) : D.IDENTITY;
      const s = p.z * dpr;
      try { host.renderer.draw(cx, model, id, D.multiply([s, 0, 0, s, p.x * dpr, p.y * dpr], parent), [0, 0, c.width, c.height], null); } catch (err) { console.error(err); }
      return c;
    }

    function current() {
      const key = `${at}|${fit}|${scroll}|${canvas.width}x${canvas.height}`;
      if (!shot || shot.key !== key) shot = { key, canvas: render(at, scroll) };
      return shot.canvas;
    }

    function ask() { if (on && !raf) raf = requestAnimationFrame(draw); }

    function draw(now) {
      raf = 0;
      if (!on) return;
      const p = host.page();
      ctx.setTransform(1, 0, 0, 1, 0, 0);
      ctx.globalAlpha = 1;
      ctx.fillStyle = p && p.stage ? D.rgba(p.stage) : host.colors().page;
      ctx.fillRect(0, 0, canvas.width, canvas.height);
      if (anim) {
        const t = Math.min(1, Math.max(0, now - anim.t0) / anim.tr.ms);
        const e = ease(anim.tr.easing, t);
        const m = mix(anim.tr, anim.reverse ? 1 - e : e);
        // Going back plays the transition the other way: the screen returned to is the one it left.
        const shots = anim.reverse ? { from: anim.to, to: anim.from } : { from: anim.from, to: anim.to };
        const a = shots.from.box, c = shots.to.box;
        const u = D.unionBounds([a, c]);
        ctx.save();
        ctx.beginPath();
        ctx.rect(u[0] * dpr, u[1] * dpr, u[2] * dpr, u[3] * dpr);
        ctx.clip();
        for (const k of m.front === "to" ? ["from", "to"] : ["to", "from"]) {
          ctx.globalAlpha = m[k].a;
          ctx.drawImage(shots[k].canvas, m[k].x * u[2] * dpr, m[k].y * u[3] * dpr);
        }
        ctx.restore();
        if (t >= 1) { anim = null; arrive(); }
        ask();
        return;
      }
      ctx.drawImage(current(), 0, 0);
      const age = now - flash;
      if (flash && age < 700) { drawHotspots(1 - Math.max(0, age - 250) / 450); ask(); } else flash = 0;
    }

    function drawHotspots(alpha) {
      const p = place(at, scroll);
      const color = host.colors().info;
      ctx.save();
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      ctx.beginPath();
      ctx.rect(...p.box);
      ctx.clip();
      for (const id of hotspots(model, at)) {
        const n = model.nodes.get(id);
        let m = D.absolute(model, id), box = [0, 0, n.width, n.height];
        if (n.type === "group" || n.type === "boolean") { m = D.IDENTITY; box = D.bounds(model, id); }
        if (!box) continue;
        const [x, y, w, h] = box;
        ctx.beginPath();
        [[x, y], [x + w, y], [x + w, y + h], [x, y + h]].forEach(([px, py], i) => {
          const [qx, qy] = D.apply(m, px, py);
          ctx[i ? "lineTo" : "moveTo"](qx * p.z + p.x, qy * p.z + p.y);
        });
        ctx.closePath();
        ctx.fillStyle = ctx.strokeStyle = color;
        ctx.lineWidth = 2;
        ctx.globalAlpha = 0.22 * alpha;
        ctx.fill();
        ctx.globalAlpha = alpha;
        ctx.stroke();
      }
      ctx.restore();
    }

    /** The screen is up: its own delay starts counting. */
    function arrive() {
      clearTimeout(timer);
      const l = delayOf(model, at);
      if (l) timer = setTimeout(() => { if (on && !anim) follow(l); }, l.ms);
    }

    function go(id, tr, reverse) {
      if (!model.nodes.has(id)) return;
      clearTimeout(timer);
      flash = 0;
      const was = at, off = scroll;
      const from = tr && was != null && was !== id && !calm() ? { canvas: current(), box: place(was, off).box } : null;
      at = id;
      scroll = [0, 0];
      layer.classList.remove("dv-hand");
      anim = from ? { from, to: { canvas: current(), box: place(id, scroll).box }, tr, reverse: !!reverse, t0: performance.now() } : null;
      mark();
      host.images(id);
      if (!anim) arrive();
      ask();
    }

    function forward(id, tr) {
      if (id === at) return;
      back.push({ id: at, tr });
      if (back.length > MAX_BACK) back.shift();
      go(id, tr);
    }

    function follow(l) {
      const a = l.action;
      if (a.type === "navigate") forward(a.dest, l.transition);
      else if (a.type === "back") { const b0 = back.pop(); if (b0) go(b0.id, b0.tr, true); }
      else if (a.type === "url") host.link(a.url);
    }

    function step(by) {
      const s = screens(), i = s.indexOf(at) + by;
      if (i >= 0 && i < s.length) forward(s[i], null);
    }
    function restart() {
      back = [];
      go(screens()[0], null);
    }

    function mark() {
      const s = screens(), i = s.indexOf(at);
      count.textContent = `${i + 1} / ${s.length}`;
      b("prev").disabled = i <= 0;
      b("next").disabled = i < 0 || i >= s.length - 1;
      b("fit").setAttribute("aria-pressed", String(fit));
      b("one").setAttribute("aria-pressed", String(!fit));
    }

    function size() {
      const r = host.stage.getBoundingClientRect();
      W = Math.max(1, Math.round(r.width));
      H = Math.max(1, Math.round(r.height));
      dpr = Math.max(1, self.devicePixelRatio || 1);
      canvas.width = Math.round(W * dpr);
      canvas.height = Math.round(H * dpr);
      shot = null;
      if (anim) { anim = null; arrive(); }
      pan(0, 0);
      ask();
    }

    function pan(dx, dy) {
      if (at == null || !model) return;
      const [, , w, h] = place(at).box;
      const next = [Math.min(Math.max(0, w - W), Math.max(0, scroll[0] + dx)), Math.min(Math.max(0, h - H), Math.max(0, scroll[1] + dy))];
      if (next[0] !== scroll[0] || next[1] !== scroll[1]) { scroll = next; ask(); }
    }
    function zoom(whole) {
      fit = whole;
      scroll = [0, 0];
      if (anim) { anim = null; arrive(); }
      mark();
      ask();
    }

    function options() {
      flow.textContent = "";
      lists.forEach((l, i) => {
        const o = doc.createElement("option");
        o.value = String(i);
        o.textContent = l.name;
        flow.appendChild(o);
      });
      flow.value = String(list);
    }

    /** Plays the page shown. False when it has no frame to play. */
    function start() {
      const m = host.model();
      const all = listsOf(m, host.page());
      const s = startOf(m, all, host.selected());
      if (!s) return false;
      model = m;
      lists = all;
      list = s.list;
      on = true;
      back = [];
      at = null;
      fit = true;
      shot = null;
      host.bar.hidden = true;
      bar.hidden = false;
      layer.hidden = false;
      host.root.classList.add("dv-playing");
      options();
      size();
      go(s.screen, null);
      host.stage.focus({ preventScroll: true });
      return true;
    }

    function stop() {
      if (!on) return;
      on = false;
      clearTimeout(timer);
      cancelAnimationFrame(raf);
      raf = 0;
      anim = shot = model = null;
      back = [];
      canvas.width = canvas.height = 1;
      bar.hidden = true;
      layer.hidden = true;
      host.bar.hidden = false;
      host.root.classList.remove("dv-playing");
      host.leave();
    }

    /** The file was read again while it plays: goes on at the same screen when it's still there. */
    function changed() {
      if (!on) return;
      const m = host.model();
      const all = listsOf(m, host.page());
      const name = lists[list] ? lists[list].name : "";
      const i = all.findIndex((l) => l.name === name && l.screens.includes(at));
      const j = i >= 0 ? i : all.findIndex((l) => l.screens.includes(at));
      if (j < 0) { stop(); return; }
      model = m;
      lists = all;
      list = j;
      back = back.filter((x) => m.nodes.has(x.id));
      anim = null;
      options();
      mark();
      refresh();
      pan(0, 0);
      arrive();
    }

    /** A picture arrived, or the theme changed. */
    function refresh() {
      shot = null;
      ask();
    }

    bar.addEventListener("click", (e) => {
      const t = e.target.closest("[data-p]");
      if (!t) return;
      const p = t.dataset.p;
      if (p === "stop") stop();
      else if (p === "restart") restart();
      else if (p === "fit" || p === "one") zoom(p === "fit");
      else step(p === "next" ? 1 : -1);
    });
    flow.addEventListener("change", () => {
      list = Number(flow.value) || 0;
      restart();
      host.stage.focus({ preventScroll: true });
    });

    const pointAt = (e) => {
      const r = layer.getBoundingClientRect();
      const p = place(at, scroll);
      const sx = e.clientX - r.left, sy = e.clientY - r.top;
      return D.contains(p.box, sx, sy) ? [(sx - p.x) / p.z, (sy - p.y) / p.z] : null;
    };
    const linkUnder = (e) => { const q = pointAt(e); return q ? linkAt(model, at, q[0], q[1]) : null; };
    layer.addEventListener("click", (e) => {
      if (!on || anim) return;
      const l = linkUnder(e);
      if (l) follow(l);
      else if (hotspots(model, at).length) { flash = performance.now(); ask(); }
    });
    layer.addEventListener("pointermove", (e) => { if (on && !anim) layer.classList.toggle("dv-hand", !!linkUnder(e)); });
    layer.addEventListener("wheel", (e) => {
      e.preventDefault();
      e.stopPropagation(); // the canvas under it doesn't move
      if (!on || anim || e.ctrlKey || e.metaKey) return;
      const k = e.deltaMode === 1 ? 16 : e.deltaMode === 2 ? H : 1;
      if (e.shiftKey && !e.deltaX) pan(e.deltaY * k, 0); else pan(e.deltaX * k, e.deltaY * k);
    }, { passive: false });
    new ResizeObserver(() => { if (on) size(); }).observe(host.stage);

    /** A key while playing; true when it was the player's. */
    function key(e) {
      const k = e.key;
      if (k === "Escape") { stop(); return true; }
      if (e.target === flow) return false; // the picker's own arrows
      if (e.ctrlKey || e.metaKey) { if (k === "0") { zoom(false); return true; } return false; }
      if (e.altKey) return false;
      if (e.shiftKey && e.code === "Digit1") zoom(true);
      else if (e.shiftKey && e.code === "Digit0") zoom(false);
      else if (k === "ArrowRight" || k === "PageDown") step(1);
      else if (k === "ArrowLeft" || k === "PageUp") step(-1);
      else if (k === "ArrowDown") pan(0, 60);
      else if (k === "ArrowUp") pan(0, -60);
      else if (k === "Home" || /^r$/i.test(k)) restart();
      else return false;
      return true;
    }

    return { get on() { return on; }, get screen() { return at; }, start, stop, refresh, changed, key };
  }

  return { screensOf, reachable, listsOf, startOf, linkAt, hotspots, delayOf, ease, mix, transition, delay, player };
});
