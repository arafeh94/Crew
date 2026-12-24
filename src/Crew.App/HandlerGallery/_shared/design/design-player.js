// Plays a design's prototype in the design viewer, by the rules of design-play.js: one screen at a time in the canvas's
// place, popups over it, its links followed (clicks, presses, hovering, keys, delays), its own bar while it plays.
// Loaded by the FigCraft viewer page (window.CrewDesignPlayer), after design-play.js.
(function (root) {
  "use strict";
  const D = root.CrewDesign, P = root.CrewDesignPlay;
  const MAX_BACK = 500, MIN_WAIT = 16, MAX_POPUPS = 20;

  /**
   * The player in a mounted viewer. host: { root, bar, stage, renderer, model(), page(), selected(), colors(), images(id),
   * link(href), leave() }. Returns { on, start(), stop(), refresh(), changed(), key(event), keyUp(event) }.
   */
  root.CrewDesignPlayer = function player(host) {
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
    let st = P.state(); // what playing changed: variables, modes, component states
    let now = null; // the design as played (P.live), made again after a change
    let popups = []; // [{ id, key, place, trigger, transition, hover }], the front one last
    let back = []; // [{ id, scroll, transition }]: the screens Back returns to, with the transition that left them
    let fit = true, scroll = [0, 0];
    let W = 1, H = 1, dpr = 1;
    let visit = 0; // counts screens and popups shown, so a delay runs once each time
    let raf = 0;
    let anim = null; // { t0, tr, paint(k), done }
    let flash = 0; // when the hotspots were last flashed
    let shot = null; // the scene as last drawn
    let timers = new Map(); // delays: key → timer id, or null once it ran
    let waits = new Set(); // delays on hover, press and key links
    let hovers = []; // layers the pointer is on: [{ node, surface, zone, undo }]
    let hovering = null; // the hover (or press) whose actions run now, so what they do doesn't end it
    let press = null; // { x, y, id, undo, dragged }
    const held = new Map(); // keys down: keyCode → when

    const calm = () => root.matchMedia && root.matchMedia("(prefers-reduced-motion:reduce)").matches;
    const screens = () => (lists[list] ? lists[list].screens : []);
    const textSize = (n) => { const l = host.renderer.textLayout(n); return { width: Math.ceil(l.width), height: l.height }; };
    const live = () => now || (now = P.live(model, st, textSize));
    const has = (id) => live().nodes.has(id);

    // ---------------------------------------------------------------- where things are

    /** Where a screen is on the stage: { z, x, y } from page space, and its box in CSS px. */
    function place(m, id, off) {
      const box = D.bounds(m, id) || [0, 0, 1, 1];
      const pad = 24;
      const z = fit ? Math.min(2, Math.max(0.02, Math.min((W - 2 * pad) / Math.max(1, box[2]), (H - 2 * pad) / Math.max(1, box[3])))) : 1;
      const w = box[2] * z, h = box[3] * z;
      const o = off || [0, 0];
      const x = w <= W ? (W - w) / 2 : -o[0], y = h <= H ? (H - h) / 2 : -o[1];
      return { z, x: x - box[0] * z, y: y - box[1] * z, box: [x, y, w, h] };
    }
    const base = () => place(live(), at, scroll);
    /** The part of the stage the screen shows in. */
    const viewOf = (p) => {
      const x = Math.max(0, p.box[0]), y = Math.max(0, p.box[1]);
      return [x, y, Math.min(W, p.box[0] + p.box[2]) - x, Math.min(H, p.box[1] + p.box[3]) - y];
    };

    function placePopup(o, p) {
      const m = live(), box = D.bounds(m, o.id) || [0, 0, 1, 1], z = p.z, v = viewOf(p);
      const view = [(v[0] - p.box[0]) / z, (v[1] - p.box[1]) / z, v[2] / z, v[3] / z];
      const [ux, uy] = P.popupAt(o.place, box[2], box[3], view, o.trigger);
      const x = p.box[0] + ux * z, y = p.box[1] + uy * z;
      return { z, x: x - box[0] * z, y: y - box[1] * z, box: [x, y, box[2] * z, box[3] * z] };
    }

    /** What's on show, back to front: [{ id, p, popup }]. */
    function surfaces() {
      const p = base();
      return [{ id: at, p, popup: null }, ...popups.map((o) => ({ id: o.id, p: placePopup(o, p), popup: o }))];
    }

    /** The surface a point is on; null when a popup that takes the clicks is in the way. blocked: that popup. */
    function surfaceAt(x, y) {
      const s = surfaces(), view = viewOf(s[0].p);
      if (!D.contains(view, x, y)) return { surface: null, blocked: null };
      for (let i = s.length - 1; i > 0; i--) {
        if (D.contains(s[i].p.box, x, y)) return { surface: s[i], blocked: null };
        const o = s[i].popup;
        if (!o.hover && (o.place.closeOutside || o.place.background)) return { surface: null, blocked: o };
      }
      return { surface: s[0], blocked: null };
    }
    const toPage = (s, x, y) => [(x - s.p.x) / s.p.z, (y - s.p.y) / s.p.z];

    // ---------------------------------------------------------------- drawing

    const blank = () => {
      const c = doc.createElement("canvas");
      c.width = canvas.width;
      c.height = canvas.height;
      return c;
    };
    const clipTo = (cx, r) => { cx.beginPath(); cx.rect(r[0] * dpr, r[1] * dpr, Math.max(0, r[2]) * dpr, Math.max(0, r[3]) * dpr); cx.clip(); };

    function paint(cx, m, id, p) {
      cx.save();
      cx.setTransform(1, 0, 0, 1, 0, 0);
      clipTo(cx, p.box);
      const n = m.nodes.get(id);
      const parent = n && n.parent != null && m.nodes.has(n.parent) ? D.absolute(m, n.parent) : D.IDENTITY;
      const s = p.z * dpr;
      try { host.renderer.draw(cx, m, id, D.multiply([s, 0, 0, s, p.x * dpr, p.y * dpr], parent), [0, 0, cx.canvas.width, cx.canvas.height], null); } catch (err) { console.error(err); }
      cx.restore();
    }

    function shade(cx, o, v, k) {
      const c = o.place.background;
      if (!c) return;
      cx.save();
      cx.setTransform(1, 0, 0, 1, 0, 0);
      cx.globalAlpha = Math.min(1, Math.max(0, k == null ? 1 : k));
      cx.fillStyle = D.rgba(c);
      cx.fillRect(v[0] * dpr, v[1] * dpr, v[2] * dpr, v[3] * dpr);
      cx.restore();
    }

    /** The scene (the screen and its popups) in a new canvas. without: a popup left out. */
    function scene(without) {
      const c = blank(), cx = c.getContext("2d"), s = surfaces(), v = viewOf(s[0].p);
      paint(cx, live(), at, s[0].p);
      cx.save();
      clipTo(cx, v);
      for (const x of s.slice(1)) if (x.popup !== without) { shade(cx, x.popup, v); paint(cx, live(), x.id, x.p); }
      cx.restore();
      return c;
    }
    const current = () => shot || (shot = scene());

    function ask() { if (on && !raf) raf = requestAnimationFrame(draw); }

    function draw(time) {
      raf = 0;
      if (!on) return;
      const p = host.page();
      ctx.setTransform(1, 0, 0, 1, 0, 0);
      ctx.globalAlpha = 1;
      ctx.fillStyle = p && p.stage ? D.rgba(p.stage) : host.colors().page;
      ctx.fillRect(0, 0, canvas.width, canvas.height);
      if (anim) {
        const t = Math.min(1, Math.max(0, time - anim.t0) / anim.tr.ms);
        if (t < 1) {
          ctx.save();
          anim.paint(P.ease(anim.tr.easing, t));
          ctx.restore();
          ask();
          return;
        }
        anim = null;
        arm();
      }
      ctx.drawImage(current(), 0, 0);
      const age = time - flash;
      if (flash && age < 700) { drawHotspots(1 - Math.max(0, age - 250) / 450); ask(); } else flash = 0;
    }

    function animate(tr, painter) {
      anim = { t0: performance.now(), tr, paint: painter };
      ask();
    }
    /** Ends a move where it's going, so what comes next starts from there. */
    function settle() { anim = null; }

    function drawHotspots(alpha) {
      const s = surfaces(), top = s[s.length - 1], m = live(), p = top.p;
      ctx.save();
      clipTo(ctx, viewOf(s[0].p));
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      for (const id of P.hotspots(m, top.id)) {
        const n = m.nodes.get(id);
        let mm = D.absolute(m, id), box = [0, 0, n.width, n.height];
        if (n.type === "group" || n.type === "boolean") { mm = D.IDENTITY; box = D.bounds(m, id); }
        if (!box) continue;
        const [x, y, w, h] = box;
        ctx.beginPath();
        [[x, y], [x + w, y], [x + w, y + h], [x, y + h]].forEach(([px, py], i) => {
          const [qx, qy] = D.apply(mm, px, py);
          ctx[i ? "lineTo" : "moveTo"](qx * p.z + p.x, qy * p.z + p.y);
        });
        ctx.closePath();
        ctx.fillStyle = ctx.strokeStyle = host.colors().info;
        ctx.lineWidth = 2;
        ctx.globalAlpha = 0.22 * alpha;
        ctx.fill();
        ctx.globalAlpha = alpha;
        ctx.stroke();
      }
      ctx.restore();
    }

    /** A smart animate between two of a screen's or popup's looks: each { m, id, p }. under: what's drawn below it. */
    function smart(from, to, under, over) {
      const step = P.tween(from.m, from.id, to.m, to.id);
      const mid = (a, c, k) => a + (c - a) * k;
      return (k) => {
        if (under) ctx.drawImage(under, 0, 0);
        const f = step(k), n = f.nodes.get(f.root);
        const z = Math.max(0.001, mid(from.p.z, to.p.z, k));
        const x = mid(from.p.box[0], to.p.box[0], k), y = mid(from.p.box[1], to.p.box[1], k);
        paint(ctx, { nodes: f.nodes }, f.root, { z, x, y, box: [x, y, n.width * z, n.height * z] });
        if (over) over();
      };
    }

    // ---------------------------------------------------------------- delays

    /** Starts the delays of what's on show; those of what's gone stop. */
    function arm(only) {
      const want = new Map();
      if (on && at != null) {
        for (const s of surfaces()) {
          const key = s.popup ? s.popup.key : `s${visit}`;
          for (const d of P.delaysOf(live(), s.id)) want.set(`${key}|${d.node}|${d.state}|${d.index}`, { d, surface: s.id });
        }
      }
      for (const [k, t] of timers) if (!want.has(k)) { clearTimeout(t); timers.delete(k); }
      if (only === "stop") return;
      for (const [k, w] of want) {
        if (timers.has(k)) continue;
        timers.set(k, setTimeout(() => {
          timers.set(k, null);
          if (on && has(w.d.node)) run(w.d.link, w.d.node, w.surface, null, true);
        }, Math.max(MIN_WAIT, w.d.link.ms)));
      }
    }
    function disarm() {
      for (const t of timers.values()) clearTimeout(t);
      timers.clear();
      for (const t of waits) clearTimeout(t);
      waits.clear();
    }
    /** Runs fn after a link's own delay, unless `still` says it's no longer wanted. */
    function after(ms, still, fn) {
      if (!ms) { fn(); return; }
      const t = setTimeout(() => { waits.delete(t); if (on && still()) fn(); }, ms);
      waits.add(t);
    }

    // ---------------------------------------------------------------- moving

    /** After any change: what was drawn and the delays of what's gone are out of date. */
    function moved() {
      shot = null;
      mark();
      arm(anim ? "stop" : undefined);
      ask();
    }

    function go(id, tr, o) {
      const opt = o || {};
      if (!has(id)) return;
      settle();
      const move = tr && at != null && at !== id && !calm() ? tr : null;
      const from = move ? { canvas: current(), m: live(), id: at, p: base() } : null;
      flash = 0;
      visit++;
      at = id;
      popups = [];
      hovers = hovers.filter((h) => h === hovering);
      if (press && press !== hovering) press.undo = [];
      scroll = opt.scroll || (opt.keepScroll ? scroll : [0, 0]);
      pan(0, 0);
      shot = null;
      host.images(id);
      if (from) {
        const to = { m: live(), id, p: base() };
        if (move.type === "smartAnimate") animate(move, smart(from, to));
        else {
          const next = current(), u = D.unionBounds([from.p.box, to.p.box]);
          // Going back plays the transition the other way: the screen returned to is the one it left.
          const shots = opt.reverse ? { from: next, to: from.canvas } : { from: from.canvas, to: next };
          animate(move, (k) => {
            const m = P.mix(move, opt.reverse ? 1 - k : k);
            clipTo(ctx, u);
            for (const x of m.front === "to" ? ["from", "to"] : ["to", "from"]) {
              ctx.globalAlpha = m[x].a;
              ctx.drawImage(shots[x], m[x].x * u[2] * dpr, m[x].y * u[3] * dpr);
            }
          });
        }
      }
      moved();
    }

    function forward(id, tr, keepScroll) {
      if (id === at || !has(id)) return;
      back.push({ id: at, scroll, transition: tr });
      if (back.length > MAX_BACK) back.shift();
      go(id, tr, { keepScroll });
    }
    function goBack() {
      const x = back.pop();
      if (x) go(x.id, x.transition, { reverse: true, scroll: x.scroll });
      else if (popups.length) closePopup(popups[popups.length - 1]);
    }

    /** A popup coming in or going out, over the scene without it. */
    function movePopup(o, tr, leaving, below, box) {
      if (!tr || calm()) return;
      const c = blank(), v = viewOf(base());
      paint(c.getContext("2d"), live(), o.id, box);
      const kind = tr.type === "push" || tr.type === "slideIn" || tr.type === "slideOut" || tr.type === "moveOut" ? "moveIn" : tr.type;
      const t = { ...tr, type: kind };
      animate(tr, (k) => {
        const m = P.mix(t, leaving ? 1 - k : k).to;
        ctx.drawImage(below, 0, 0);
        clipTo(ctx, v);
        shade(ctx, o, v, leaving ? 1 - k : k);
        ctx.globalAlpha = m.a;
        ctx.drawImage(c, m.x * v[2] * dpr, m.y * v[3] * dpr);
      });
    }

    function openPopup(a, trigger, tr) {
      if (!has(a.dest) || popups.length >= MAX_POPUPS || popups.some((o) => o.id === a.dest)) return null;
      settle();
      const below = tr && !calm() ? current() : null;
      const o = { id: a.dest, key: `p${++visit}`, place: a.place, trigger, transition: tr, hover: false };
      popups.push(o);
      host.images(o.id);
      if (below) movePopup(o, tr, false, below, placePopup(o, base()));
      moved();
      return o;
    }

    function closePopup(o) {
      if (!popups.includes(o)) return;
      settle();
      const tr = o.transition && !calm() ? o.transition : null;
      const box = placePopup(o, base());
      popups = popups.filter((x) => x !== o);
      shot = null;
      if (tr) movePopup(o, tr, true, current(), box);
      moved();
    }

    function swapPopup(o, a, tr) {
      if (!has(a.dest) || o.id === a.dest) return;
      settle();
      const move = tr && !calm() ? tr : null;
      const from = move ? { canvas: current(), m: live(), id: o.id, p: placePopup(o, base()) } : null;
      const next = { ...o, id: a.dest, key: `p${++visit}`, place: a.place ? { ...a.place, offset: a.place.offset || o.place.offset } : o.place };
      popups = popups.map((x) => (x === o ? next : x));
      shot = null;
      host.images(next.id);
      if (from) {
        const to = { m: live(), id: next.id, p: placePopup(next, base()) };
        if (move.type === "smartAnimate") {
          const below = scene(next), v = viewOf(base()), sc = blank();
          const cx = sc.getContext("2d");
          cx.drawImage(below, 0, 0);
          shade(cx, next, v);
          animate(move, smart(from, to, sc));
        } else fade(move, from.canvas);
      }
      moved();
    }

    /** The scene as it was fading into the one now. */
    function fade(tr, was) {
      const next = current();
      animate(tr, (k) => {
        ctx.globalAlpha = 1 - Math.min(1, Math.max(0, k));
        ctx.drawImage(was, 0, 0);
        ctx.globalAlpha = 1;
        ctx.globalAlpha = Math.min(1, Math.max(0, k));
        ctx.drawImage(next, 0, 0);
      });
    }

    /** Changes what's played (fn: variables, modes or states) and shows it; tr: how a component's state moves. */
    function change(fn, tr, surface) {
      settle();
      const i = Math.max(0, surfaces().findIndex((s) => s.id === surface));
      const move = tr && !calm() ? tr : null;
      const from = move ? { canvas: current(), m: live(), id: surfaces()[i].id, p: surfaces()[i].p } : null;
      fn();
      now = null;
      shot = null;
      if (from) {
        const s = surfaces(), top = i === s.length - 1;
        if (move.type === "smartAnimate" && top) {
          let below = null;
          if (i) {
            below = scene(s[i].popup);
            shade(below.getContext("2d"), s[i].popup, viewOf(s[0].p));
          }
          animate(move, smart(from, { m: live(), id: s[i].id, p: s[i].p }, below));
        } else fade(move, from.canvas);
      }
      moved();
    }

    // ---------------------------------------------------------------- what links do

    /**
     * Runs a link of a layer. undo: a list to put into how to take back what it did (a hover's or a press's), or null.
     * alone: it runs by itself (a delay), so it may not open a web page.
     */
    function run(link, node, surface, undo, alone) {
      const m = live(), s = surfaces().find((x) => x.id === surface);
      let trigger = null;
      const n = m.nodes.get(node);
      if (n && s) {
        const box = D.bounds(m, node), p = base();
        if (box) trigger = [(box[0] * s.p.z + s.p.x - p.box[0]) / p.z, (box[1] * s.p.z + s.p.y - p.box[1]) / p.z, (box[2] * s.p.z) / p.z, (box[3] * s.p.z) / p.z];
      }
      const c = { node, surface, undo, alone, trigger, left: 200, gone: false };
      act(link.actions, c);
    }

    function act(list, c) {
      for (const a of list) {
        if (!on || c.left-- <= 0) return;
        const mine = popups.find((o) => o.id === c.surface) || null;
        if (a.type === "if") act(P.blockOf(live(), st, a, c.node), c);
        else if (a.type === "set") {
          const v = P.settingOf(live(), st, a, c.node);
          if (v === undefined) continue;
          const had = st.vars.has(a.variable), was = st.vars.get(a.variable);
          change(() => st.vars.set(a.variable, v));
          if (c.undo) c.undo.push(() => { if (st.vars.get(a.variable) === v) change(() => (had ? st.vars.set(a.variable, was) : st.vars.delete(a.variable))); });
        } else if (a.type === "mode") {
          const had = st.modes.has(a.collection), was = st.modes.get(a.collection);
          change(() => st.modes.set(a.collection, a.mode));
          if (c.undo) c.undo.push(() => { if (st.modes.get(a.collection) === a.mode) change(() => (had ? st.modes.set(a.collection, was) : st.modes.delete(a.collection))); });
        } else if (a.type === "state") {
          const id = has(a.dest) ? P.instanceFor(live(), c.node, a.dest) : null;
          if (id == null || live().nodes.get(id).instance.main === a.dest) continue;
          const was = live().nodes.get(id).instance.main;
          change(() => st.states.set(id, a.dest), a.transition, c.surface);
          if (c.undo) c.undo.push(() => { if (st.states.get(id) === a.dest) change(() => st.states.set(id, was), a.transition, c.surface); });
        } else if (a.type === "overlay") {
          const o = openPopup(a, c.trigger, a.transition);
          if (o && c.undo) { o.hover = true; c.undo.popup = o; c.undo.push(() => closePopup(o)); }
        } else if (a.type === "swap") {
          if (mine) swapPopup(mine, a, a.transition);
          else if (!c.gone) { c.gone = true; if (a.dest !== at) go(a.dest, a.transition); }
        } else if (a.type === "close") { const o = mine || popups[popups.length - 1]; if (o) closePopup(o); }
        else if (a.type === "scroll") scrollTo(a);
        else if (c.gone) continue; // one move to another screen a link
        else if (a.type === "navigate") {
          c.gone = true;
          forward(a.dest, a.transition, a.keepScroll);
          const seen = visit;
          if (c.undo && at === a.dest) c.undo.push(() => { if (visit === seen) goBack(); });
        } else if (a.type === "back") { c.gone = true; goBack(); }
        else if (a.type === "url" && !c.alone) { c.gone = true; host.link(a.url); }
      }
    }

    function scrollTo(a) {
      const m = live(), box = D.bounds(m, a.dest), p = base();
      if (!box || !m.nodes.has(a.dest)) return;
      settle();
      const from = scroll.slice();
      pan(box[0] * p.z + p.x - a.offset[0] * p.z, box[1] * p.z + p.y - a.offset[1] * p.z);
      const to = scroll;
      if (!a.transition || calm() || (from[0] === to[0] && from[1] === to[1])) return;
      animate(a.transition, (k) => {
        const real = scroll;
        scroll = [from[0] + (to[0] - from[0]) * k, from[1] + (to[1] - from[1]) * k];
        const c = scene();
        scroll = real;
        ctx.drawImage(c, 0, 0);
      });
    }

    const linkOf = (node, kind) => { const n = live().nodes.get(node); return n ? P.linksOf(live(), n).filter((l) => l.on === kind) : []; };

    // ---------------------------------------------------------------- the pointer

    const point = (e) => { const r = layer.getBoundingClientRect(); return [e.clientX - r.left, e.clientY - r.top]; };

    /** Whether the pointer is still on what a hover began on (or on the popup it opened). */
    function stillOn(h, x, y) {
      const s = surfaces();
      const o = h.undo.popup && s.find((k) => k.popup === h.undo.popup);
      if (o && D.contains(o.p.box, x, y)) return true;
      const mine = s.find((k) => k.id === h.surface), n = mine && live().nodes.get(h.node);
      if (n) { const [px, py] = toPage(mine, x, y); return P.inside(live(), n, px, py); }
      return D.contains(h.zone, x, y); // its screen is gone: the place it was in
    }

    function leaveHover(h) {
      hovers = hovers.filter((x) => x !== h);
      for (const f of h.undo.splice(0).reverse()) f();
      if (surfaces().some((s) => s.id === h.surface)) for (const l of linkOf(h.node, "leave")) after(l.ms, () => has(h.node), () => run(l, h.node, h.surface, null));
    }

    function hoverAt(x, y) {
      for (const h of hovers.slice().reverse()) if (hovers.includes(h) && !stillOn(h, x, y)) leaveHover(h);
      const { surface: s } = surfaceAt(x, y);
      if (!s) return;
      const [px, py] = toPage(s, x, y);
      for (const id of P.under(live(), s.id, px, py, ["enter", "leave", "hover"])) {
        if (hovers.some((h) => h.node === id)) continue;
        const box = D.bounds(live(), id);
        const h = { node: id, surface: s.id, zone: [box[0] * s.p.z + s.p.x, box[1] * s.p.z + s.p.y, box[2] * s.p.z, box[3] * s.p.z], undo: [] };
        hovers.push(h);
        const seen = visit;
        const still = () => hovers.includes(h);
        for (const kind of ["enter", "hover"]) {
          for (const l of linkOf(id, kind)) {
            after(l.ms, still, () => {
              hovering = h;
              run(l, id, h.surface, kind === "hover" ? h.undo : null);
              hovering = null;
            });
          }
        }
        if (visit !== seen) return; // something else is under the pointer now
      }
    }
    function leaveAll() { for (const h of hovers.slice().reverse()) if (hovers.includes(h)) leaveHover(h); }

    const PRESSES = ["click", "down", "up", "press", "drag"];
    function hand(x, y) {
      const { surface: s } = surfaceAt(x, y);
      layer.classList.toggle("dv-hand", !!s && P.under(live(), s.id, ...toPage(s, x, y), PRESSES).length > 0);
    }

    /** Runs the front layer's links of a kind at a point. True when there was one. */
    function hit(kind, x, y, undo) {
      const { surface: s } = surfaceAt(x, y);
      const id = s ? P.under(live(), s.id, ...toPage(s, x, y), [kind])[0] : null;
      if (id == null) return false;
      const token = press;
      for (const l of linkOf(id, kind)) after(l.ms, () => has(id) && (kind !== "press" || (token && press === token)), () => {
        if (undo) hovering = token;
        run(l, id, s.id, undo || null);
        if (undo) hovering = null;
      });
      return true;
    }

    layer.addEventListener("pointerdown", (e) => {
      if (!on || e.button !== 0) return;
      e.preventDefault();
      e.stopPropagation();
      host.stage.focus({ preventScroll: true });
      if (press) endPress();
      const [x, y] = point(e);
      const { surface, blocked } = surfaceAt(x, y);
      press = { id: e.pointerId, x, y, undo: [], dragged: false, any: false, blocked };
      try { layer.setPointerCapture(e.pointerId); } catch { /* a pointer already gone */ }
      if (!surface) return;
      press.any = hit("down", x, y);
      if (press && hit("press", x, y, press.undo)) press.any = true;
    });

    function endPress() {
      const p = press;
      if (!p) return;
      press = null;
      for (const f of p.undo.splice(0).reverse()) f();
    }

    layer.addEventListener("pointerup", (e) => {
      if (!on || !press || e.pointerId !== press.id) return;
      const p = press, [x, y] = point(e), seen = visit;
      const near = Math.hypot(x - p.x, y - p.y) < 8;
      let any = p.any || p.dragged;
      endPress();
      if (p.blocked) { if (near && p.blocked.place.closeOutside) closePopup(p.blocked); return; }
      if (hit("up", x, y)) any = true;
      // A press that already moved to another screen isn't also a click there.
      if (near && visit === seen && hit("click", x, y)) any = true;
      if (!any && near) {
        const s = surfaces();
        if (P.hotspots(live(), s[s.length - 1].id).length) { flash = performance.now(); ask(); }
      }
      if (on) hand(x, y);
    });
    layer.addEventListener("pointercancel", () => { if (on) endPress(); });
    layer.addEventListener("pointermove", (e) => {
      if (!on) return;
      const [x, y] = point(e);
      if (press && !press.dragged && Math.hypot(x - press.x, y - press.y) > 10) { press.dragged = true; hit("drag", press.x, press.y); }
      if (!on) return;
      if (e.pointerType !== "touch") hoverAt(x, y);
      if (on) hand(x, y);
    });
    layer.addEventListener("pointerleave", () => { if (on && !press) leaveAll(); });
    layer.addEventListener("wheel", (e) => {
      e.preventDefault();
      e.stopPropagation(); // the canvas under it doesn't move
      if (!on || anim || e.ctrlKey || e.metaKey) return;
      const k = e.deltaMode === 1 ? 16 : e.deltaMode === 2 ? H : 1;
      if (e.shiftKey && !e.deltaX) pan(e.deltaY * k, 0); else pan(e.deltaX * k, e.deltaY * k);
    }, { passive: false });
    new ResizeObserver(() => { if (on) size(); }).observe(host.stage);

    // ---------------------------------------------------------------- the bar

    function step(by) {
      const s = screens(), i = s.indexOf(at) + by;
      if (i >= 0 && i < s.length) forward(s[i], null);
    }
    /** From the start of the flow, everything playing changed put back. */
    function restart(id) {
      disarm();
      settle();
      hovers = [];
      press = null;
      st = P.state();
      now = null;
      back = [];
      go(id != null ? id : screens()[0], null);
    }

    function mark() {
      const s = screens(), i = s.indexOf(at);
      count.textContent = `${i >= 0 ? i + 1 : "–"} / ${s.length}`;
      b("prev").disabled = i <= 0;
      b("next").disabled = i < 0 || i >= s.length - 1;
      b("fit").setAttribute("aria-pressed", String(fit));
      b("one").setAttribute("aria-pressed", String(!fit));
    }

    function size() {
      const r = host.stage.getBoundingClientRect();
      W = Math.max(1, Math.round(r.width));
      H = Math.max(1, Math.round(r.height));
      dpr = Math.max(1, root.devicePixelRatio || 1);
      canvas.width = Math.round(W * dpr);
      canvas.height = Math.round(H * dpr);
      if (at == null) return;
      settle();
      pan(0, 0);
      moved();
    }

    function pan(dx, dy) {
      if (at == null || !model) return;
      const [, , w, h] = base().box;
      const next = [Math.min(Math.max(0, w - W), Math.max(0, scroll[0] + dx)), Math.min(Math.max(0, h - H), Math.max(0, scroll[1] + dy))];
      if (next[0] !== scroll[0] || next[1] !== scroll[1]) { scroll = next; shot = null; ask(); }
    }
    function zoom(whole) {
      fit = whole;
      scroll = [0, 0];
      settle();
      moved();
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
      const all = P.listsOf(P.live(m, P.state(), textSize), host.page());
      const s = P.startOf(m, all, host.selected());
      if (!s) return false;
      model = m;
      lists = all;
      list = s.list;
      on = true;
      at = null;
      fit = true;
      popups = [];
      held.clear();
      host.bar.hidden = true;
      bar.hidden = false;
      layer.hidden = false;
      host.root.classList.add("dv-playing");
      options();
      size();
      restart(s.screen);
      host.stage.focus({ preventScroll: true });
      return true;
    }

    function stop() {
      if (!on) return;
      on = false;
      disarm();
      cancelAnimationFrame(raf);
      raf = 0;
      settle();
      model = now = shot = press = null;
      at = null;
      popups = [];
      hovers = [];
      back = [];
      canvas.width = canvas.height = 1;
      layer.classList.remove("dv-hand");
      bar.hidden = true;
      layer.hidden = true;
      host.bar.hidden = false;
      host.root.classList.remove("dv-playing");
      host.leave();
    }

    /** The file was read again while it plays: starts again at the same screen when it's still there. */
    function changed() {
      if (!on) return;
      const m = host.model();
      const all = P.listsOf(P.live(m, P.state(), textSize), host.page());
      const name = lists[list] ? lists[list].name : "";
      const i = all.findIndex((l) => l.name === name && l.screens.includes(at));
      const j = i >= 0 ? i : all.findIndex((l) => l.screens.includes(at));
      if (j < 0) { stop(); return; }
      model = m;
      lists = all;
      list = j;
      options();
      restart(at);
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
      if (p === "stop") { stop(); return; }
      if (p === "restart") restart();
      else if (p === "fit" || p === "one") zoom(p === "fit");
      else step(p === "next" ? 1 : -1);
      if (e.detail) host.stage.focus({ preventScroll: true }); // clicked: the design's keys work again
    });
    flow.addEventListener("change", () => {
      list = Number(flow.value) || 0;
      restart();
      host.stage.focus({ preventScroll: true });
    });

    // ---------------------------------------------------------------- keys

    /** Runs the design's links on a key, the front surface's first. True when there was one. */
    function runKeys(kind, e, heldFor) {
      for (const s of surfaces().reverse()) {
        const found = P.keyLinks(live(), s.id, kind, e);
        if (!found.length) continue;
        for (const { node, link } of found) {
          if (kind === "keyup") { if (heldFor >= link.ms) run(link, node, s.id, null); }
          else after(link.ms, () => held.has(e.keyCode) && has(node), () => run(link, node, s.id, null));
          if (!on) break;
        }
        return true;
      }
      return false;
    }

    /** A key while playing; true when it was the design's or the player's. The design's own links come first. */
    function key(e) {
      const k = e.key;
      const inBar = bar.contains(e.target);
      if (inBar && k !== "Escape" && (e.target === flow || k === "Enter" || k === " " || k === "Tab")) return false; // the bar's own
      if (e.repeat && held.has(e.keyCode) && held.get(e.keyCode).used) return true;
      if (!e.repeat) {
        const h = { t: performance.now(), used: false };
        held.set(e.keyCode, h);
        if (runKeys("key", e)) { h.used = true; return true; }
      }
      if (k === "Escape") { stop(); return true; }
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
    function keyUp(e) {
      const h = held.get(e.keyCode);
      held.delete(e.keyCode);
      if (h) runKeys("keyup", e, performance.now() - h.t);
    }
    root.addEventListener("blur", () => held.clear());

    return {
      get on() { return on; }, get screen() { return at; }, get popups() { return popups.map((o) => o.id); }, get live() { return on ? live() : null; },
      get boxes() { return on ? surfaces().map((s) => ({ id: s.id, z: s.p.z, x: s.p.x, y: s.p.y, box: s.p.box })) : []; },
      start, stop, refresh, changed, key, keyUp,
    };
  };
})(self);
