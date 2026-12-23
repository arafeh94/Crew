// The picture viewer the image and SVG handlers share: fit to the window, 100 %, zoom in and out (buttons, Ctrl+wheel
// at the cursor), drag or wheel to pan, a checkerboard behind transparency and a slim info line.
// Loaded by the pages (window.CrewZoom; mount() builds the viewer) and by the node tests (module.exports: the maths).
(function (root, make) {
  const api = make(typeof document !== "undefined" ? document : null);
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.CrewZoom = api;
})(typeof self !== "undefined" ? self : this, function (doc) {
  "use strict";

  const MIN = 0.02, MAX = 64;
  const STEPS = [0.02, 0.05, 0.1, 0.125, 0.25, 0.33, 0.5, 0.67, 0.75, 1, 1.25, 1.5, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64];
  const clamp = (z) => Math.min(MAX, Math.max(MIN, z));

  /** The view that shows a w×h picture whole and centred in a W×H stage (never above 100 %), with a margin. */
  function fit(w, h, W, H, pad) {
    const p = pad == null ? 16 : pad;
    const z = clamp(Math.min(1, (W - 2 * p) / w, (H - 2 * p) / h));
    return { z, x: (W - w * z) / 2, y: (H - h * z) / 2 };
  }

  /** Keeps the picture in view: centred along an axis where it is smaller than the stage, edge to edge where larger. */
  function constrain(v, w, h, W, H) {
    const pw = w * v.z, ph = h * v.z;
    const x = pw <= W ? (W - pw) / 2 : Math.min(0, Math.max(W - pw, v.x));
    const y = ph <= H ? (H - ph) / 2 : Math.min(0, Math.max(H - ph, v.y));
    return { z: v.z, x, y };
  }

  /** The view zoomed to `z`, keeping the picture's point under (px, py) where it is. */
  function zoomAt(v, z, px, py) {
    const nz = clamp(z);
    const k = nz / v.z;
    return { z: nz, x: px - (px - v.x) * k, y: py - (py - v.y) * k };
  }

  /** The next zoom step above (dir > 0) or below the current zoom. */
  function step(z, dir) {
    if (dir > 0) return STEPS.find((s) => s > z * 1.001) || MAX;
    for (let i = STEPS.length - 1; i >= 0; i--) if (STEPS[i] < z / 1.001) return STEPS[i];
    return MIN;
  }

  /** "37%", "100%", "1,600%". */
  const percent = (z) => `${Math.round(z * 100).toLocaleString("en-US")}%`;

  /** An SVG's own size from its text: width/height in px (or unitless), else its viewBox; null if neither. */
  function svgSize(text) {
    const m = /<svg\b[^>]*>/i.exec(String(text || ""));
    if (!m) return null;
    const tag = m[0];
    const attr = (name) => {
      const a = new RegExp(`\\s${name}\\s*=\\s*(["'])([^"']*)\\1`, "i").exec(tag);
      return a ? a[2].trim() : null;
    };
    const px = (v) => {
      const n = v && /^([\d.]+)(px)?$/i.exec(v);
      return n && +n[1] > 0 ? +n[1] : null;
    };
    const vb = (attr("viewBox") || "").split(/[\s,]+/).map(Number);
    const vw = vb.length === 4 && vb[2] > 0 ? vb[2] : null, vh = vb.length === 4 && vb[3] > 0 ? vb[3] : null;
    let w = px(attr("width")), h = px(attr("height"));
    if (w && !h && vw && vh) h = (w * vh) / vw;
    if (h && !w && vw && vh) w = (h * vw) / vh;
    if (!w || !h) { w = vw; h = vh; }
    return w && h ? { w, h } : null;
  }

  const api = { fit, constrain, zoomAt, step, percent, svgSize, MIN, MAX };
  if (!doc) return api;

  const CSS = `
.cz{position:fixed;inset:0;display:flex;flex-direction:column}
.cz .crew-bar{gap:4px;position:static}
.cz-pct{min-width:52px;text-align:center;font-size:12px;color:var(--crew-text2,#a3a3a3);font-variant-numeric:tabular-nums}
.cz-sep{width:1px;height:18px;margin:0 6px;background:var(--crew-border,#343434)}
.cz-stage{position:relative;flex:1;min-height:0;overflow:hidden;cursor:grab;touch-action:none;user-select:none}
.cz-stage.drag{cursor:grabbing}
.cz-frame{position:absolute;left:0;top:0;transform-origin:0 0;
  background:repeating-conic-gradient(var(--crew-card2,#2b2b2b) 0 25%,var(--crew-card,#222) 0 50%) 0 0/16px 16px;
  box-shadow:0 0 0 1px var(--crew-border,#343434)}
.cz-frame img{display:block;width:100%;height:100%;-webkit-user-drag:none}
.cz-frame.px img{image-rendering:pixelated}
.cz-frame.hide{visibility:hidden}
.cz.plain .cz-frame{background:none;box-shadow:none}
.cz.plain .cz-frame.px img{image-rendering:auto}
`;

  /**
   * Builds the viewer in `host` (default: the body). show(src, size?) puts a picture in it; `bar` is its toolbar, for a
   * page's own buttons (the diagrams' Save SVG / Save PNG go before its info line). opts.plain: no checkerboard behind
   * the picture (a diagram drawn in the theme's colours, not a picture with transparency).
   */
  function mount(host, opts) {
    const root = host || doc.body;
    const style = doc.createElement("style");
    style.textContent = CSS;
    doc.head.appendChild(style);
    const el = doc.createElement("div");
    el.className = opts && opts.plain ? "cz plain" : "cz";
    el.innerHTML = `
<div class="crew-bar" role="toolbar" aria-label="Zoom">
  <button type="button" class="crew-btn" data-a="fit" aria-pressed="false">Fit</button>
  <button type="button" class="crew-btn" data-a="one" aria-pressed="false">100%</button>
  <span class="cz-sep" aria-hidden="true"></span>
  <button type="button" class="crew-btn crew-icon" data-a="out" aria-label="Zoom out"><span class="crew-ico" aria-hidden="true">\uE71F</span></button>
  <span class="cz-pct" aria-live="polite"></span>
  <button type="button" class="crew-btn crew-icon" data-a="in" aria-label="Zoom in"><span class="crew-ico" aria-hidden="true">\uE8A3</span></button>
  <span class="crew-grow"></span>
  <span class="cz-info crew-count"></span>
</div>
<div class="cz-stage"><div class="cz-frame hide"><img alt=""></div></div>`;
    root.appendChild(el);
    const stage = el.querySelector(".cz-stage");
    const frame = el.querySelector(".cz-frame");
    const img = frame.querySelector("img");
    const pct = el.querySelector(".cz-pct");
    const info = el.querySelector(".cz-info");
    const btn = (a) => el.querySelector(`[data-a=${a}]`);

    let w = 0, h = 0, bytes = null, view = { z: 1, x: 0, y: 0 }, fitted = true, token = 0;

    const box = () => ({ W: stage.clientWidth, H: stage.clientHeight });
    function draw() {
      frame.style.width = `${w * view.z}px`;
      frame.style.height = `${h * view.z}px`;
      frame.style.transform = `translate(${Math.round(view.x)}px,${Math.round(view.y)}px)`;
      frame.classList.toggle("px", view.z > 1.5);
      pct.textContent = percent(view.z);
      btn("fit").setAttribute("aria-pressed", String(fitted));
      btn("one").setAttribute("aria-pressed", String(Math.abs(view.z - 1) < 1e-6));
      btn("in").disabled = view.z >= MAX;
      btn("out").disabled = view.z <= MIN;
    }
    function set(v, keepFit) {
      const { W, H } = box();
      view = constrain(v, w, h, W, H);
      fitted = !!keepFit;
      draw();
    }
    function toFit() {
      const { W, H } = box();
      set(fit(w, h, W, H), true);
    }
    function zoomTo(z, px, py) {
      const { W, H } = box();
      set(zoomAt(view, z, px == null ? W / 2 : px, py == null ? H / 2 : py));
    }

    el.querySelector(".crew-bar").addEventListener("click", (e) => {
      const a = e.target.closest("[data-a]");
      if (!a || !w) return;
      const act = a.dataset.a;
      if (act === "fit") toFit();
      else if (act === "one") zoomTo(1);
      else zoomTo(step(view.z, act === "in" ? 1 : -1));
    });

    stage.addEventListener("wheel", (e) => {
      if (!w) return;
      e.preventDefault();
      const r = stage.getBoundingClientRect();
      if (e.ctrlKey || e.metaKey) {
        const dy = e.deltaMode === 1 ? e.deltaY * 16 : e.deltaY;
        zoomTo(view.z * Math.exp(-dy * 0.0025), e.clientX - r.left, e.clientY - r.top);
      } else {
        const k = e.deltaMode === 1 ? 16 : 1;
        const dx = e.shiftKey && !e.deltaX ? e.deltaY : e.deltaX;
        const dy = e.shiftKey && !e.deltaX ? 0 : e.deltaY;
        set({ z: view.z, x: view.x - dx * k, y: view.y - dy * k }, fitted);
      }
    }, { passive: false });

    let drag = null;
    stage.addEventListener("pointerdown", (e) => {
      if (e.button !== 0 || !w) return;
      drag = { id: e.pointerId, x: e.clientX - view.x, y: e.clientY - view.y };
      stage.setPointerCapture(e.pointerId);
      stage.classList.add("drag");
    });
    stage.addEventListener("pointermove", (e) => {
      if (!drag || e.pointerId !== drag.id) return;
      set({ z: view.z, x: e.clientX - drag.x, y: e.clientY - drag.y }, fitted);
    });
    const end = (e) => {
      if (!drag || e.pointerId !== drag.id) return;
      drag = null;
      stage.classList.remove("drag");
    };
    stage.addEventListener("pointerup", end);
    stage.addEventListener("pointercancel", end);
    stage.addEventListener("dblclick", (e) => {
      if (!w) return;
      const r = stage.getBoundingClientRect();
      if (fitted && Math.abs(view.z - 1) > 1e-6) zoomTo(1, e.clientX - r.left, e.clientY - r.top);
      else toFit();
    });

    new ResizeObserver(() => { if (w) (fitted ? toFit() : set(view)); }).observe(stage);

    function describe() {
      const dims = `${Math.round(w).toLocaleString("en-US")} × ${Math.round(h).toLocaleString("en-US")} px`;
      const sz = bytes != null && typeof CrewHandler !== "undefined" ? CrewHandler.size(bytes) : "";
      info.textContent = sz ? `${dims} · ${sz}` : dims;
    }

    /**
     * Shows the picture at `src`. opts: { size: {w, h} when the picture has no pixel size of its own (an SVG),
     * bytes, keep: true to keep the zoom and position (the same file again) }. Resolves false when it can't load.
     */
    function show(src, opts) {
      const o = opts || {};
      const mine = ++token;
      return new Promise((resolve) => {
        const probe = new Image();
        probe.decoding = "async";
        probe.onload = () => {
          if (mine !== token) return resolve(false);
          const nw = probe.naturalWidth, nh = probe.naturalHeight;
          const sized = o.size && o.size.w > 0 && o.size.h > 0;
          const keep = !!o.keep && w > 0;
          w = sized ? o.size.w : nw || 300;
          h = sized ? o.size.h : nh || 150;
          bytes = o.bytes == null ? null : o.bytes;
          img.src = src;
          frame.classList.remove("hide");
          describe();
          if (keep && !fitted) set(view);
          else toFit();
          resolve(true);
        };
        probe.onerror = () => resolve(false);
        probe.src = src;
      });
    }

    return { show, bar: el.querySelector(".crew-bar"), get view() { return view; } };
  }

  return Object.assign(api, { mount });
});
