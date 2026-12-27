// The design viewer page the FigCraft and Figma viewers share: Figma's view-only and Dev Mode layout in Crew's palette.
// Left: pages, the layers tree (search, fold) and Assets (components with their variants, colour, text and effect
// styles, variables by collection). Middle: the canvas (frames with their names, drawn by design-render.js; pan, zoom,
// select, measure with Alt). Right: Inspect (size, layout, fills, strokes, effects, type, component, CSS, export) and
// Comments (pins on the canvas, threads, replies, resolve, Ask Claude). Nothing in the design can be changed here.
// A handler page loads crew-handler.js, crew-zoom.js, design-core.js, design-render.js, design-zip.js, its loader and
// this file, then calls CrewDesignViewer.mount({ format, load, comments }).
(function (root, make) {
  root.CrewDesignViewer = make(root.CrewDesign, root.CrewDesignRender, root.CrewZoom, root.CrewZip);
})(self, function (D, R, Z, Zip) {
  "use strict";

  const H = () => self.CrewHandler;
  const esc = (s) => String(s == null ? "" : s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
  const num = D.num;

  // Layer kinds as small line drawings (Segoe Fluent Icons has no frame or component marks).
  const SVG = (body, fill) => `<svg viewBox="0 0 16 16" fill="${fill ? "currentColor" : "none"}" stroke="${fill ? "none" : "currentColor"}" stroke-width="1.3" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${body}</svg>`;
  const KIND_ICONS = {
    frame: SVG('<path d="M5.5 2v12M10.5 2v12M2 5.5h12M2 10.5h12"/>'),
    section: SVG('<rect x="2" y="4.5" width="12" height="9" rx="1.5"/><path d="M2 6V3.5c0-.6.4-1 1-1h3.5l1 2"/>'),
    group: SVG('<rect x="2.5" y="2.5" width="11" height="11" rx="1.5" stroke-dasharray="2.2 2"/>'),
    component: SVG('<path d="M8 1.6l2.1 2.1L8 5.8 5.9 3.7zM8 10.2l2.1 2.1L8 14.4l-2.1-2.1zM3.7 5.9l2.1 2.1-2.1 2.1L1.6 8zM12.3 5.9L14.4 8l-2.1 2.1L10.2 8z"/>', true),
    componentSet: SVG('<rect x="1.2" y="1.2" width="13.6" height="13.6" rx="2.5" stroke-dasharray="2 1.6"/><path d="M8 4.2l1.5 1.5L8 7.2 6.5 5.7zM8 8.8l1.5 1.5L8 11.8l-1.5-1.5zM5.7 6.5L7.2 8 5.7 9.5 4.2 8zM10.3 6.5L11.8 8l-1.5 1.5L8.8 8z" fill="currentColor" stroke="none"/>'),
    instance: SVG('<path d="M8 2l6 6-6 6-6-6z"/>'),
    text: SVG('<path d="M3 3.5h10M8 3.5v9.5M6 13h4"/>'),
    vector: SVG('<path d="M3 13C4.5 6 9 4 13 3"/><circle cx="3" cy="13" r="1.4"/><circle cx="13" cy="3" r="1.4"/>'),
    image: SVG('<rect x="2" y="3" width="12" height="10" rx="1.5"/><path d="M2.5 11.5l3.5-3.5 3 3 2-2 2.5 2.5"/><circle cx="10.5" cy="6" r="1"/>'),
    rectangle: SVG('<rect x="2.5" y="2.5" width="11" height="11" rx="1.2"/>'),
    ellipse: SVG('<circle cx="8" cy="8" r="5.6"/>'),
    polygon: SVG('<path d="M8 2.5l6 10.5H2z"/>'),
    star: SVG('<path d="M8 2l1.8 3.9 4.2.5-3.1 2.9.8 4.2L8 11.4l-3.7 2.1.8-4.2L2 6.4l4.2-.5z"/>'),
    line: SVG('<path d="M3 13L13 3"/>'),
    boolean: SVG('<rect x="2" y="2" width="8" height="8" rx="1.2"/><rect x="6" y="6" width="8" height="8" rx="1.2"/>'),
    slice: SVG('<path d="M3 13L13 3M9 3h4v4"/>'),
    page: SVG('<path d="M4 2h5l3 3v9H4z"/>'),
    effect: SVG('<rect x="2.5" y="2.5" width="8.5" height="8.5" rx="1.2"/><path d="M13.5 6v6.3c0 .7-.5 1.2-1.2 1.2H6" opacity=".6"/>'),
    other: SVG('<rect x="2.5" y="2.5" width="11" height="11" rx="1.2"/>'),
  };
  const iconOf = (n) => KIND_ICONS[D.iconKind(n)] || KIND_ICONS.other;
  const isComp = (n) => !!n && (n.type === "component" || n.type === "componentSet" || n.type === "instance");

  const G = {
    left: "\uE90C", right: "\uE90D", comment: "\uE90A", check: "\uE73E", close: "\uE711", ask: "\uE8BD", copy: "\uE8C8",
    save: "\uE74E", search: "\uE721", chevron: "\uE70D", add: "\uE710", out: "\uE71F", in: "\uE8A3", hidden: "\uED1A",
    lock: "\uE72E", reopen: "\uE72C", play: "\uE768",
  };
  const ico = (g) => `<span class="crew-ico" aria-hidden="true">${g}</span>`;

  /** Fingerprint of bytes: the same file again doesn't reload. */
  const fingerprint = (b) => (b ? `${b.length}:${Zip.crc32(b)}` : "");

  /** The contrast of two colours (WCAG ratio). */
  const contrast = (a, b) => {
    const la = D.luminance(a), lb = D.luminance(b);
    return (Math.max(la, lb) + 0.05) / (Math.min(la, lb) + 0.05);
  };

  // ---------------------------------------------------------------- the page

  function mount(opts) {
    const format = opts.format;
    const doc = document;
    const root = doc.createElement("div");
    root.className = "dv";
    root.innerHTML = `
<div class="crew-bar" role="toolbar" aria-label="Design">
  <button type="button" class="crew-btn crew-icon" data-a="left" aria-label="Layers" data-hint="Layers">${ico(G.left)}</button>
  <span class="dv-title"></span>
  <span class="crew-grow"></span>
  <button type="button" class="crew-btn" data-a="play" hidden>${ico(G.play)}<span>Play</span></button>
  <button type="button" class="crew-btn" data-a="comment" aria-pressed="false" data-hint="Comments (C)">${ico(G.comment)}<span>Comment</span></button>
  <span class="dv-sep" aria-hidden="true"></span>
  <button type="button" class="crew-btn" data-a="fit" data-hint="Shift+1">Fit</button>
  <button type="button" class="crew-btn" data-a="one" data-hint="Shift+0">100%</button>
  <span class="dv-sep" aria-hidden="true"></span>
  <button type="button" class="crew-btn crew-icon" data-a="out" aria-label="Zoom out">${ico(G.out)}</button>
  <span class="dv-pct" aria-live="polite"></span>
  <button type="button" class="crew-btn crew-icon" data-a="in" aria-label="Zoom in">${ico(G.in)}</button>
  <span class="dv-sep" aria-hidden="true"></span>
  <button type="button" class="crew-btn crew-icon" data-a="right" aria-label="Inspect" data-hint="Inspect">${ico(G.right)}</button>
</div>
<div class="dv-main">
  <aside class="dv-side dv-left" aria-label="Layers">
    <div class="dv-tabs" role="tablist">
      <button type="button" class="dv-tab" role="tab" data-tab="layers" aria-selected="true">Layers</button>
      <button type="button" class="dv-tab" role="tab" data-tab="assets" aria-selected="false">Assets</button>
    </div>
    <div class="dv-pane" data-pane="layers">
      <button type="button" class="dv-head" data-fold="pages" aria-expanded="true"><span class="dv-chev" aria-hidden="true">${G.chevron}</span>Pages</button>
      <div class="dv-pages" role="list"></div>
      <div class="dv-find"><label class="crew-search">${ico(G.search)}<input type="search" data-find="layers" placeholder="Find layer" aria-label="Find layer"></label></div>
      <div class="dv-tree" role="tree" aria-label="Layers"></div>
    </div>
    <div class="dv-pane" data-pane="assets" hidden>
      <div class="dv-find"><label class="crew-search">${ico(G.search)}<input type="search" data-find="assets" placeholder="Find asset" aria-label="Find asset"></label></div>
      <div class="dv-assets"></div>
    </div>
  </aside>
  <div class="dv-stage" tabindex="0" aria-label="Canvas">
    <canvas class="dv-canvas" aria-hidden="true"></canvas>
    <canvas class="dv-over" aria-hidden="true"></canvas>
    <div class="dv-pins"></div>
  </div>
  <aside class="dv-side dv-right" aria-label="Inspect">
    <div class="dv-tabs" role="tablist">
      <button type="button" class="dv-tab" role="tab" data-tab="inspect" aria-selected="true">Inspect</button>
      <button type="button" class="dv-tab" role="tab" data-tab="comments" aria-selected="false">Comments <span class="crew-count" data-count></span></button>
    </div>
    <div class="dv-pane" data-pane="inspect"><div class="dv-insp"></div></div>
    <div class="dv-pane" data-pane="comments" hidden>
      <div class="dv-filter">
        <button type="button" class="dv-seg" data-f="open" aria-pressed="true">Open</button>
        <button type="button" class="dv-seg" data-f="resolved" aria-pressed="false">Resolved</button>
        <span class="crew-grow"></span>
        <button type="button" class="crew-ibtn" data-a="add" aria-label="Add comment" data-hint="Add (C)">${ico(G.add)}</button>
      </div>
      <div class="dv-threads"></div>
    </div>
  </aside>
</div>`;
    doc.body.appendChild(root);

    const q = (s) => root.querySelector(s);
    const stage = q(".dv-stage");
    const canvas = q(".dv-canvas");
    const over = q(".dv-over");
    const pins = q(".dv-pins");
    const ctx = canvas.getContext("2d");
    const octx = over.getContext("2d");
    const left = q(".dv-left"), right = q(".dv-right");
    const tree = q(".dv-tree"), pagesEl = q(".dv-pages"), assetsEl = q(".dv-assets");
    const insp = q(".dv-insp"), threadsEl = q(".dv-threads");
    const titleEl = q(".dv-title"), pct = q(".dv-pct");
    const btn = (a) => q(`.crew-bar [data-a=${a}]`);

    // ---------------------------------------------------------------- state

    let model = null;
    let file = null;
    let loadedKey = "";
    let written = []; // the comments and replies written here ({ author, text, created }), to tell when a save drops them
    let pageId = null;
    const views = new Map(); // page id → { z, x, y }
    let view = { z: 1, x: 0, y: 0 };
    let selected = null, hover = null;
    let commentMode = false, showResolved = false;
    let altDown = false, spaceDown = false;
    let openThread = null; // the id of the thread whose card is open
    let composer = null; // { page, x, y, anchor, el, pin } while a new comment is typed
    let posting = false;
    const expanded = new Set();
    let dpr = Math.max(1, self.devicePixelRatio || 1);
    let W = 0, Hh = 0; // the stage in CSS px
    let fontsVersion = 0;
    let missingFonts = new Set();
    const cache = new Map(); // top-level id → { scale, canvas, box }
    const images = new Map(); // key → { bmp, wait, px }
    const loadImage = D.limiter(2); // pictures unpack and decode two at a time
    let keptPixels = 0; // of the decoded pictures kept (and those decoding): at most D.MAX_KEPT_PIXELS
    let toldTooBig = false;

    /** Forgets the decoded pictures (another file, or the file read again), closing each so its memory goes now. */
    function clearImages() {
      for (const e of images.values()) if (e.bmp && e.bmp.close) e.bmp.close();
      images.clear();
      keptPixels = 0;
      toldTooBig = false;
    }

    /** A picture left as a placeholder: too many pixels, or past what's kept. Said once a file. */
    function pictureTooBig() {
      if (toldTooBig) return;
      toldTooBig = true;
      toast("Some pictures are too big to show here.");
    }
    let lastMove = 0, refineTimer = 0;
    let firstDraw = true;
    let titles = []; // [{ id, x, y, w, h }] frame names on screen
    let colors = {};

    // A format without comments shows no Comment button and no Comments tab, rather than ones that only say no.
    if (!opts.comments) {
      for (const el of [q('[data-a="comment"]'), q('[data-tab="comments"]')]) if (el) el.hidden = true;
    }
    const canWrite = () => !!(opts.comments && opts.comments.canWrite && opts.comments.canWrite());
    const userName = () => (H() && H().user) || "";

    // ---------------------------------------------------------------- theme colours (for the canvas overlay)

    function readColors() {
      const cs = getComputedStyle(doc.documentElement);
      const v = (name, fb) => cs.getPropertyValue(name).trim() || fb;
      colors = {
        info: v("--crew-info", "#3b82f6"), review: v("--crew-review", "#a78bfa"), critical: v("--crew-critical", "#ef4444"),
        onAccent: v("--crew-on-accent", "#ffffff"), page: v("--crew-page", "#1a1a1a"), text1: v("--crew-text1", "#ededed"),
        text2: v("--crew-text2", "#a3a3a3"),
      };
      const t2 = D.parseHex(colors.text2);
      env.placeholder = t2 ? D.rgba(t2, 0.25) : colors.text2;
    }

    // ---------------------------------------------------------------- drawing

    const measureCtx = doc.createElement("canvas").getContext("2d");
    const hitCtx = doc.createElement("canvas").getContext("2d");
    const metricsCache = new Map();

    function fontOf(st) {
      const { weight, italic } = D.weightOf(st.styleName, st.weight);
      const fam = st.family ? `"${String(st.family).replace(/["\\]/g, "")}", ` : "";
      return `${italic ? "italic " : ""}${weight} ${Math.max(0.5, Number(st.size) || 12)}px ${fam}Inter, "Segoe UI", sans-serif`;
    }

    const pool = [];
    const env = {
      Path2D: self.Path2D,
      canvas(w, h) {
        const c = pool.pop() || doc.createElement("canvas");
        c.width = Math.max(1, Math.ceil(w));
        c.height = Math.max(1, Math.ceil(h));
        return c;
      },
      release(c) {
        if (pool.length < 8 && c.width * c.height < 4e6) { c.width = 1; c.height = 1; pool.push(c); }
        else { c.width = 0; c.height = 0; }
      },
      image(key) {
        let e = images.get(key);
        if (e) return e.bmp || null;
        e = { bmp: null, wait: null };
        images.set(key, e);
        const from = model;
        // Two at a time (each up to D.MAX_IMAGE unpacked); one asked for by a file since closed is skipped. Decoded only
        // when its header gives a size within D.MAX_IMAGE_PIXELS and the pictures kept stay within D.MAX_KEPT_PIXELS.
        e.wait = loadImage(async () => {
          if (images.get(key) !== e || !from || !from.images) return null;
          const bytes = await from.images(key);
          if (!bytes || images.get(key) !== e) return null;
          const size = D.imageSize(bytes);
          const px = size ? size.width * size.height : Infinity;
          if (px > D.MAX_IMAGE_PIXELS || keptPixels + px > D.MAX_KEPT_PIXELS) {
            if (size) pictureTooBig(); // one whose header says nothing (SVG, another format) just stays a placeholder
            return null;
          }
          keptPixels += px;
          e.px = px;
          try {
            return await createImageBitmap(new Blob([bytes], { type: D.imageMime(bytes) || "image/png" }));
          } catch (err) {
            keptPixels -= px;
            e.px = 0;
            throw err;
          }
        })
          .then((bmp) => {
            if (!bmp) return;
            if (images.get(key) === e) { e.bmp = bmp; imagesChanged(); }
            else if (bmp.close) bmp.close(); // its file closed while it decoded
          })
          .catch(() => {});
        return null;
      },
      measure(text, st) {
        measureCtx.font = fontOf(st);
        if ("letterSpacing" in measureCtx) measureCtx.letterSpacing = `${D.letterSpacingPx(st)}px`;
        return measureCtx.measureText(text).width;
      },
      metrics(st) {
        const f = fontOf(st);
        let m = metricsCache.get(f);
        if (!m) {
          measureCtx.font = f;
          if ("letterSpacing" in measureCtx) measureCtx.letterSpacing = "0px";
          const t = measureCtx.measureText("Hg");
          const size = Number(st.size) || 12;
          m = { ascent: t.fontBoundingBoxAscent || size * 0.97, descent: t.fontBoundingBoxDescent || size * 0.24 };
          metricsCache.set(f, m);
        }
        return m;
      },
      font: fontOf,
      fontsVersion: () => fontsVersion,
      placeholder: "",
    };
    readColors();
    const renderer = R.Renderer(env);

    let imagesTimer = 0;
    function imagesChanged() {
      clearTimeout(imagesTimer);
      imagesTimer = setTimeout(() => { cache.clear(); redraw(); if (player) player.refresh(); }, 30);
    }

    const page = () => (model ? model.pages.find((p) => p.id === pageId) : null);
    const pageBg = () => {
      const p = page();
      return p && p.background ? D.rgba(p.background) : colors.page;
    };
    const viewMatrix = () => [view.z * dpr, 0, 0, view.z * dpr, view.x * dpr, view.y * dpr];
    const toScreen = (x, y) => [x * view.z + view.x, y * view.z + view.y];
    const toPage = (sx, sy) => [(sx - view.x) / view.z, (sy - view.y) / view.z];

    let drawQueued = false, overQueued = false, rafId = 0;
    function schedule() { if (!rafId) rafId = requestAnimationFrame(frame); }
    function redraw() { drawQueued = true; schedule(); }
    function reoverlay() { overQueued = true; schedule(); }
    function frame() {
      rafId = 0;
      const main = drawQueued, ov = overQueued;
      drawQueued = overQueued = false;
      if (!model) return;
      if (main) drawMain();
      if (main || ov) drawOverlay();
      placePins();
    }

    function resize() {
      const r = stage.getBoundingClientRect();
      W = Math.max(1, Math.round(r.width));
      Hh = Math.max(1, Math.round(r.height));
      dpr = Math.max(1, self.devicePixelRatio || 1);
      for (const c of [canvas, over]) {
        c.width = Math.round(W * dpr);
        c.height = Math.round(Hh * dpr);
      }
      redraw();
    }

    const MAX_CACHE = 16e6, MAX_SIDE = 8192;

    function drawMain() {
      const t0 = performance.now();
      const p = page();
      ctx.setTransform(1, 0, 0, 1, 0, 0);
      ctx.globalAlpha = 1;
      ctx.globalCompositeOperation = "source-over";
      ctx.filter = "none";
      ctx.fillStyle = pageBg();
      ctx.fillRect(0, 0, canvas.width, canvas.height);
      if (!p) return;
      const vm = viewMatrix();
      const clip = [0, 0, canvas.width, canvas.height];
      const need = view.z * dpr;
      const bucket = Math.pow(2, Math.ceil(Math.log2(need) - 1e-9));
      const moving = performance.now() - lastMove < 140;
      let drawn = 0, stale = false;
      for (const id of p.children) {
        const n = model.nodes.get(id);
        if (!n || !n.visible) continue;
        const db = D.drawnBounds(model, id);
        if (!db || db[2] <= 0 || db[3] <= 0) continue;
        const sb = R.deviceBox(vm, db);
        if (!R.intersect(sb, clip)) continue;
        drawn++;
        const fits = db[2] * bucket <= MAX_SIDE && db[3] * bucket <= MAX_SIDE && db[2] * db[3] * bucket * bucket <= MAX_CACHE;
        let c = cache.get(id);
        if (fits && (!c || c.scale !== bucket)) {
          if (c && moving) stale = true;
          else c = renderTop(id, db, bucket);
        }
        if (c && (fits || c.scale <= bucket)) {
          ctx.setTransform(1, 0, 0, 1, 0, 0);
          ctx.imageSmoothingEnabled = true;
          ctx.imageSmoothingQuality = "high";
          ctx.drawImage(c.canvas, sb[0], sb[1], db[2] * view.z * dpr, db[3] * view.z * dpr);
          if (!fits) stale = true;
        } else {
          // Too big to keep as one picture at this zoom: drawn straight, only what's on screen.
          ctx.save();
          renderer.draw(ctx, model, id, vm, clip, null);
          ctx.restore();
        }
      }
      if (stale) {
        clearTimeout(refineTimer);
        refineTimer = setTimeout(redraw, 160);
      }
      if (firstDraw && drawn) {
        firstDraw = false;
        timing(`design draw ${file ? file.name : ""}: ${Math.round(performance.now() - t0)} ms, ${drawn} frames, ${model.nodes.size} layers`);
      }
    }

    function renderTop(id, db, scale) {
      const w = Math.ceil(db[2] * scale), h = Math.ceil(db[3] * scale);
      const old = cache.get(id);
      const c = old ? old.canvas : doc.createElement("canvas");
      c.width = w;
      c.height = h;
      const cx = c.getContext("2d");
      cx.clearRect(0, 0, w, h);
      const vm = [scale, 0, 0, scale, -db[0] * scale, -db[1] * scale];
      try { renderer.draw(cx, model, id, vm, [0, 0, w, h], null); } catch (err) { console.error(err); }
      const entry = { scale, canvas: c, box: db };
      cache.set(id, entry);
      return entry;
    }

    // ---------------------------------------------------------------- overlay: names, hover, selection, measuring

    /** A layer's outline on screen: its box's four corners (rotated with it); a group's is its children's box. */
    function quadOf(id) {
      const n = model.nodes.get(id);
      if (!n) return null;
      if (n.type === "group" || (n.type === "boolean" && !(n.width > 0))) {
        const b = D.bounds(model, id);
        if (!b) return null;
        return [[b[0], b[1]], [b[0] + b[2], b[1]], [b[0] + b[2], b[1] + b[3]], [b[0], b[1] + b[3]]].map(([x, y]) => toScreen(x, y));
      }
      const m = D.absolute(model, id);
      return [[0, 0], [n.width, 0], [n.width, n.height], [0, n.height]].map(([x, y]) => toScreen(...D.apply(m, x, y)));
    }

    function strokeQuad(qd, color, width) {
      if (!qd) return;
      octx.beginPath();
      octx.moveTo(qd[0][0], qd[0][1]);
      for (let i = 1; i < 4; i++) octx.lineTo(qd[i][0], qd[i][1]);
      octx.closePath();
      octx.lineWidth = width;
      octx.strokeStyle = color;
      octx.stroke();
    }

    function pill(text, x, y, bg, fg, anchor) {
      octx.font = '600 11px "Segoe UI Variable Text", "Segoe UI", sans-serif';
      const w = octx.measureText(text).width + 10, h = 18;
      let px = anchor === "center" ? x - w / 2 : x;
      px = Math.max(2, Math.min(W - w - 2, px));
      const py = Math.max(2, Math.min(Hh - h - 2, y));
      octx.fillStyle = bg;
      octx.beginPath();
      if (octx.roundRect) octx.roundRect(px, py, w, h, 4); else octx.rect(px, py, w, h);
      octx.fill();
      octx.fillStyle = fg;
      octx.textBaseline = "middle";
      octx.fillText(text, px + 5, py + h / 2 + 0.5);
    }

    const TITLED = new Set(["frame", "component", "componentSet", "section", "instance"]);

    function titleNodes() {
      const p = page();
      const out = [];
      for (const id of p ? p.children : []) {
        const n = model.nodes.get(id);
        if (!n || !n.visible) continue;
        if (TITLED.has(n.type)) out.push(n);
        if (n.type === "section") for (const c of n.children) { const k = model.nodes.get(c); if (k && k.visible && TITLED.has(k.type)) out.push(k); }
      }
      return out;
    }

    /** The theme colour frame names take over the design's own page colour: the one of the two that reads best on it. */
    function nameColor(bg) {
      const a = D.parseHex(colors.text2), b = D.parseHex(colors.page);
      if (!a || !b || !bg) return colors.text2;
      return contrast(a, bg) >= contrast(b, bg) ? colors.text2 : colors.page;
    }

    function drawOverlay() {
      octx.setTransform(1, 0, 0, 1, 0, 0);
      octx.clearRect(0, 0, over.width, over.height);
      octx.setTransform(dpr, 0, 0, dpr, 0, 0);
      const p = page();
      if (!p) return;
      const names = nameColor(p.background || D.parseHex(colors.page));
      titles = [];
      octx.font = '11px "Segoe UI Variable Text", "Segoe UI", sans-serif';
      octx.textBaseline = "alphabetic";
      for (const n of titleNodes()) {
        const b = D.bounds(model, n.id);
        if (!b) continue;
        const [sx, sy] = toScreen(b[0], b[1]);
        const sw = b[2] * view.z;
        if (sw < 24 || sy < -4 || sy > Hh + 20 || sx > W || sx + sw < 0) continue;
        let text = n.name || D.KIND_NAMES[n.type] || "";
        if (octx.measureText(text).width > sw) {
          while (text.length > 1 && octx.measureText(`${text}…`).width > sw) text = text.slice(0, -1);
          text += "…";
        }
        const on = n.id === selected || n.id === hover;
        octx.fillStyle = isComp(n) ? colors.review : on ? colors.info : names;
        octx.fillText(text, sx, sy - 5);
        titles.push({ id: n.id, x: sx, y: sy - 18, w: Math.min(sw, octx.measureText(text).width + 4), h: 16 });
      }
      const colorOf = (id) => (isComp(model.nodes.get(id)) ? colors.review : colors.info);
      if (commentMode) return; // comments show their pins, not the selection
      if (hover && hover !== selected && model.nodes.has(hover)) strokeQuad(quadOf(hover), colorOf(hover), 1);
      if (selected && model.nodes.has(selected) && D.pageOf(model, selected) === pageId) {
        const qd = quadOf(selected);
        strokeQuad(qd, colorOf(selected), 1.5);
        if (qd) {
          const n = model.nodes.get(selected);
          const ys = qd.map((pt) => pt[1]), xs = qd.map((pt) => pt[0]);
          const size = n.type === "group" ? D.bounds(model, selected) : [0, 0, n.width, n.height];
          pill(`${num(size[2])} × ${num(size[3])}`, (Math.min(...xs) + Math.max(...xs)) / 2, Math.max(...ys) + 6, colorOf(selected), colors.onAccent, "center");
        }
        if (altDown) drawMeasure();
      }
    }

    function drawMeasure() {
      const a = D.bounds(model, selected);
      let target = hover && hover !== selected && model.nodes.has(hover) ? hover : null;
      if (!target) {
        const n = model.nodes.get(selected);
        target = n && n.parent != null ? D.frameOf(model, n.parent) : null;
      }
      if (!target || !a) return;
      const b = D.bounds(model, target);
      strokeQuad(quadOf(target), colors.critical, 1);
      const { lines, guides } = D.measure(a, b);
      octx.save();
      octx.strokeStyle = colors.critical;
      octx.lineWidth = 1;
      octx.setLineDash([3, 3]);
      for (const g of guides) {
        const [x1, y1] = toScreen(g.x1, g.y1), [x2, y2] = toScreen(g.x2, g.y2);
        octx.beginPath(); octx.moveTo(x1, y1); octx.lineTo(x2, y2); octx.stroke();
      }
      octx.setLineDash([]);
      for (const l of lines) {
        const [x1, y1] = toScreen(l.x1, l.y1), [x2, y2] = toScreen(l.x2, l.y2);
        octx.beginPath(); octx.moveTo(x1, y1); octx.lineTo(x2, y2); octx.stroke();
        const vertical = Math.abs(x2 - x1) < Math.abs(y2 - y1);
        octx.beginPath();
        for (const [ex, ey] of [[x1, y1], [x2, y2]]) {
          if (vertical) { octx.moveTo(ex - 3, ey); octx.lineTo(ex + 3, ey); } else { octx.moveTo(ex, ey - 3); octx.lineTo(ex, ey + 3); }
        }
        octx.stroke();
        pill(num(l.value), (x1 + x2) / 2 + (vertical ? 6 : 0), (y1 + y2) / 2 + (vertical ? -9 : 6), colors.critical, colors.onAccent, vertical ? "left" : "center");
      }
      octx.restore();
    }

    // ---------------------------------------------------------------- view

    let moved = false; // the view was moved by hand (a resize then keeps it)
    function setView(v, byHand) {
      if (byHand) moved = true;
      view = { z: Math.min(Z.MAX, Math.max(Z.MIN, v.z)), x: v.x, y: v.y };
      if (pageId) views.set(pageId, view);
      lastMove = performance.now();
      pct.textContent = Z.percent(view.z);
      btn("in").disabled = view.z >= Z.MAX;
      btn("out").disabled = view.z <= Z.MIN;
      redraw();
    }

    function zoomTo(z, px, py) {
      moved = true;
      setView(Z.zoomAt(view, z, px == null ? W / 2 : px, py == null ? Hh / 2 : py));
    }

    /** The view that shows box b (page space) whole, centred, with a margin; never above `max`. */
    function fitBox(b, max, pad) {
      if (!b || b[2] <= 0 || b[3] <= 0) return { z: 1, x: W / 2 - (b ? b[0] : 0), y: Hh / 2 - (b ? b[1] : 0) };
      const p = pad == null ? 48 : pad;
      const z = Math.min(max == null ? Z.MAX : max, Math.max(Z.MIN, Math.min((W - 2 * p) / b[2], (Hh - 2 * p) / b[3])));
      return { z, x: (W - b[2] * z) / 2 - b[0] * z, y: (Hh - b[3] * z) / 2 - b[1] * z };
    }

    function pageBounds() {
      const p = page();
      return p ? D.unionBounds(p.children.map((id) => ((model.nodes.get(id) || {}).visible ? D.bounds(model, id) : null))) : null;
    }
    function fitAll() { setView(fitBox(pageBounds(), 1)); }
    function zoomToSelection() {
      if (!selected) { fitAll(); return; }
      setView(fitBox(D.bounds(model, selected), Z.MAX, 64));
    }
    /** Brings a layer into view when it's off screen (keeping the zoom when it fits). */
    function reveal(id) {
      const b = D.bounds(model, id);
      if (!b) return;
      const [x0, y0] = toScreen(b[0], b[1]), [x1, y1] = toScreen(b[0] + b[2], b[1] + b[3]);
      if (x1 > 0 && y1 > 0 && x0 < W && y0 < Hh) return;
      if (b[2] * view.z > W - 40 || b[3] * view.z > Hh - 40) { setView(fitBox(b, Z.MAX, 64)); return; }
      setView({ z: view.z, x: W / 2 - (b[0] + b[2] / 2) * view.z, y: Hh / 2 - (b[1] + b[3] / 2) * view.z });
    }

    // ---------------------------------------------------------------- hit testing

    function hitNode(id, x, y, slop) {
      const n = model.nodes.get(id);
      if (!n || !n.visible) return null;
      const db = D.drawnBounds(model, id);
      if (!db || !D.contains(D.grow(db, slop), x, y)) return null;
      const inBox = () => {
        const inv = D.invert(D.absolute(model, id));
        if (!inv) return false;
        const [lx, ly] = D.apply(inv, x, y);
        return lx >= 0 && ly >= 0 && lx <= n.width && ly <= n.height;
      };
      if (n.children && n.children.length && !(n.clip && !inBox())) {
        for (let i = n.children.length - 1; i >= 0; i--) {
          const c = model.nodes.get(n.children[i]);
          if (!c || c.mask) continue;
          const p = hitNode(n.children[i], x, y, slop);
          if (p) return [id, ...p];
        }
      }
      if (n.type === "group" || n.type === "boolean") return null;
      return renderer.hits(hitCtx, model, n, x, y, slop) ? [id] : null;
    }

    function hitPath(x, y) {
      const p = page();
      if (!p) return [];
      const slop = 3 / view.z;
      for (let i = p.children.length - 1; i >= 0; i--) {
        const path = hitNode(p.children[i], x, y, slop);
        if (path) return path;
      }
      return [];
    }

    const titleAt = (sx, sy) => {
      for (let i = titles.length - 1; i >= 0; i--) {
        const t = titles[i];
        if (sx >= t.x && sx <= t.x + t.w && sy >= t.y && sy <= t.y + t.h) return t.id;
      }
      return null;
    };

    // ---------------------------------------------------------------- selection

    function select(id, o) {
      const opt = o || {};
      const next = id != null && model.nodes.has(id) ? id : null;
      if (next && D.pageOf(model, next) !== pageId) showPage(D.pageOf(model, next));
      if (next === selected) { if (next && opt.reveal) reveal(next); return; }
      const was = selected;
      selected = next;
      markRow(was, false);
      if (selected) {
        revealRow(selected);
        markRow(selected, true);
        if (opt.reveal) reveal(selected);
      }
      markThumb();
      renderInspect();
      reoverlay();
    }

    function setHover(id) {
      if (id === hover) return;
      const was = hover;
      hover = id;
      const a = rows.get(was), b = rows.get(hover);
      if (a) a.row.classList.remove("dv-hot");
      if (b) b.row.classList.add("dv-hot");
      reoverlay();
    }

    // ---------------------------------------------------------------- pages

    const pageRows = new Map();
    function buildPages() {
      pagesEl.textContent = "";
      pageRows.clear();
      for (const p of model.pages) {
        const r = doc.createElement("div");
        r.setAttribute("role", "listitem");
        if (p.divider) r.className = "dv-page dv-divider";
        else {
          r.className = "dv-page";
          r.tabIndex = 0;
          r.textContent = p.name;
          r.dataset.page = p.id;
        }
        pagesEl.appendChild(r);
        pageRows.set(p.id, r);
      }
      markPage();
    }
    function markPage() {
      for (const [id, r] of pageRows) r.setAttribute("aria-current", String(id === pageId));
      const p = page();
      titleEl.innerHTML = `<b>${esc(file ? file.name : model.name || "")}</b>${p ? `<span class="crew-muted"> · ${esc(p.name)}</span>` : ""}`;
    }
    pagesEl.addEventListener("click", (e) => {
      const r = e.target.closest("[data-page]");
      if (r) showPage(r.dataset.page);
    });
    pagesEl.addEventListener("keydown", (e) => {
      const r = e.target.closest("[data-page]");
      if (r && (e.key === "Enter" || e.key === " ")) { e.preventDefault(); showPage(r.dataset.page); }
    });

    function showPage(id) {
      if (!model || !model.pages.some((p) => p.id === id)) return;
      if (pageId) views.set(pageId, view);
      const changed = id !== pageId;
      pageId = id;
      if (changed) {
        cache.clear();
        if (selected && D.pageOf(model, selected) !== pageId) selected = null;
        if (!selected) renderInspect(); // the page's own details (background, frames) follow the page shown
        hover = null;
        buildTree();
        markPage();
        renderPins();
        renderList();
        if (findQuery) findLayers(q('[data-find="layers"]').value);
      }
      const v = views.get(id);
      if (v) setView(v);
      else { moved = false; fitAll(); }
    }

    // ---------------------------------------------------------------- the layers tree

    const rows = new Map(); // id → { wrap, row, kids, depth }
    function rowFor(id, depth) {
      const n = model.nodes.get(id);
      const wrap = doc.createElement("div");
      wrap.setAttribute("role", "none");
      const row = doc.createElement("div");
      row.className = "dv-row";
      row.setAttribute("role", "treeitem");
      row.dataset.id = id;
      row.style.paddingLeft = `${4 + depth * 14}px`;
      const has = n.children && n.children.length > 0;
      if (has) row.classList.add("dv-kids");
      if (isComp(n)) row.classList.add("dv-comp");
      if (!n.visible) row.classList.add("dv-off");
      row.innerHTML = `<span class="dv-chev" data-fold aria-hidden="true">${G.chevron}</span><span class="dv-ico">${iconOf(n)}</span>`
        + `<span class="dv-name">${esc(n.name || D.KIND_NAMES[n.type] || "Layer")}</span>`
        + `${n.visible ? "" : `<span class="dv-flag" aria-label="Hidden">${G.hidden}</span>`}${n.locked ? `<span class="dv-flag" aria-label="Locked">${G.lock}</span>` : ""}`;
      wrap.appendChild(row);
      const entry = { wrap, row, kids: null, depth };
      rows.set(id, entry);
      if (has) {
        row.setAttribute("aria-expanded", String(expanded.has(id)));
        if (expanded.has(id)) fillKids(id, entry);
      }
      if (id === selected) row.classList.add("dv-sel");
      return wrap;
    }

    function fillKids(id, entry) {
      if (!entry.kids) {
        entry.kids = doc.createElement("div");
        entry.kids.setAttribute("role", "group");
        const n = model.nodes.get(id);
        // The top of the list is the front, as in the design tools.
        for (let i = n.children.length - 1; i >= 0; i--) if (model.nodes.has(n.children[i])) entry.kids.appendChild(rowFor(n.children[i], entry.depth + 1));
        entry.wrap.appendChild(entry.kids);
      }
      entry.kids.hidden = false;
    }

    function fold(id, open) {
      const entry = rows.get(id);
      if (!entry || !entry.row.classList.contains("dv-kids")) return;
      if (open) { expanded.add(id); fillKids(id, entry); }
      else { expanded.delete(id); if (entry.kids) entry.kids.hidden = true; }
      entry.row.setAttribute("aria-expanded", String(open));
    }

    function buildTree() {
      const t0 = performance.now();
      tree.textContent = "";
      rows.clear();
      found.clear();
      foundList = null;
      const p = page();
      if (!p) return;
      const frag = doc.createDocumentFragment();
      for (let i = p.children.length - 1; i >= 0; i--) if (model.nodes.has(p.children[i])) frag.appendChild(rowFor(p.children[i], 0));
      if (!p.children.length) frag.appendChild(Object.assign(doc.createElement("div"), { className: "dv-empty-line", textContent: "No layers" }));
      tree.appendChild(frag);
      if (selected) revealRow(selected);
      const ms = performance.now() - t0;
      if (ms > 30) timing(`design layers ${p.name}: ${Math.round(ms)} ms, ${rows.size} rows`);
    }

    function revealRow(id) {
      if (!rows.size) return;
      const path = D.path(model, id);
      for (const a of path.slice(0, -1)) fold(a, true);
      const entry = rows.get(id);
      if (entry && !findQuery) entry.row.scrollIntoView({ block: "nearest" });
    }

    function markRow(id, on) {
      const entry = id != null ? rows.get(id) : null;
      if (entry) entry.row.classList.toggle("dv-sel", on);
      const hit = id != null ? found.get(id) : null;
      if (hit) hit.classList.toggle("dv-sel", on);
    }

    tree.addEventListener("click", (e) => {
      const row = e.target.closest(".dv-row");
      if (!row) return;
      const id = row.dataset.id;
      if (e.target.closest("[data-fold]") && !findQuery) {
        fold(id, row.getAttribute("aria-expanded") !== "true");
        return;
      }
      if (commentMode) { startComposerOn(id); return; }
      select(id, { reveal: true });
    });
    tree.addEventListener("dblclick", (e) => {
      const row = e.target.closest(".dv-row");
      if (row && !e.target.closest("[data-fold]") && !commentMode) { select(row.dataset.id); zoomToSelection(); }
    });
    tree.addEventListener("pointerover", (e) => {
      const row = e.target.closest(".dv-row");
      setHover(row ? row.dataset.id : null);
    });
    tree.addEventListener("pointerleave", () => setHover(null));

    // Find layer: the layers whose names match, each with its frame's name, in the tree's place.
    let findQuery = "";
    const found = new Map(); // id → row (kept while the page is shown)
    let foundList = null;
    function findLayers(text) {
      findQuery = text.trim().toLowerCase();
      if (!findQuery) {
        if (foundList) foundList.hidden = true;
        for (const c of tree.children) if (c !== foundList) c.hidden = false;
        if (selected) revealRow(selected);
        return;
      }
      for (const c of tree.children) if (c !== foundList) c.hidden = true;
      if (!foundList) {
        foundList = doc.createElement("div");
        foundList.setAttribute("role", "group");
      }
      tree.appendChild(foundList);
      foundList.hidden = false;
      const p = page();
      const hits = [];
      outer: for (const id of p ? p.children : []) for (const n of D.walk(model, id)) {
        if (String(n.name || "").toLowerCase().includes(findQuery)) hits.push(n);
        if (hits.length >= 500) break outer;
      }
      const frag = doc.createDocumentFragment();
      for (const n of hits) {
        let r = found.get(n.id);
        if (!r) {
          r = doc.createElement("div");
          r.className = `dv-row${isComp(n) ? " dv-comp" : ""}${n.visible ? "" : " dv-off"}`;
          r.dataset.id = n.id;
          r.setAttribute("role", "treeitem");
          r.style.paddingLeft = "8px";
          const frameId = n.parent != null ? D.frameOf(model, n.parent) : null;
          const parent = frameId ? model.nodes.get(frameId) : null;
          r.innerHTML = `<span class="dv-ico">${iconOf(n)}</span><span class="dv-name">${esc(n.name || D.KIND_NAMES[n.type])}</span>`
            + (parent ? `<span class="dv-path">${esc(parent.name)}</span>` : "");
          found.set(n.id, r);
        }
        r.classList.toggle("dv-sel", n.id === selected);
        frag.appendChild(r);
      }
      foundList.textContent = "";
      if (!hits.length) frag.appendChild(Object.assign(doc.createElement("div"), { className: "dv-empty-line", textContent: "No matches" }));
      foundList.appendChild(frag);
    }
    q('[data-find="layers"]').addEventListener("input", (e) => findLayers(e.target.value));

    // ---------------------------------------------------------------- assets

    let thumbsObserver = null;
    const thumbs = new Map(); // component id → button
    function buildAssets() {
      assetsEl.textContent = "";
      thumbs.clear();
      if (thumbsObserver) thumbsObserver.disconnect();
      thumbsObserver = new IntersectionObserver((entries) => {
        for (const e of entries) if (e.isIntersecting) { drawThumb(e.target); thumbsObserver.unobserve(e.target); }
      }, { root: assetsEl.parentElement });
      const parts = [];
      const comps = D.componentsOf(model);
      if (comps.length) {
        let h = "";
        for (const c of comps) {
          const ids = c.set ? c.variants : [c.id];
          if (c.set) h += `<div class="dv-sub">${esc(c.name)} <span class="crew-muted">· ${ids.length} variants</span></div>`;
          h += `<div class="dv-thumbs">${ids.map((id) => {
            const n = model.nodes.get(id);
            return `<button type="button" class="dv-thumb" data-comp="${esc(id)}" data-name="${esc(`${c.name} ${n ? n.name : ""}`.toLowerCase())}" aria-label="${esc(n ? n.name : "")}"><canvas width="1" height="1"></canvas><span>${esc(n ? n.name : "")}</span></button>`;
          }).join("")}</div>`;
        }
        parts.push(group("Components", comps.length, h));
      }
      const styles = model.styles || [];
      const of = (t) => styles.filter((s) => s.type === t);
      const paintStyles = of("paint"), textStyles = of("text"), effectStyles = of("effect");
      if (paintStyles.length) parts.push(group("Colours", paintStyles.length, paintStyles.map((s) => {
        const p = (s.paints || [])[0];
        return `<div class="dv-item" data-name="${esc(s.name.toLowerCase())}">${swatch(p)}<span class="dv-name">${esc(s.name)}</span><span class="dv-val">${esc(paintText(p))}</span></div>`;
      }).join("")));
      if (textStyles.length) parts.push(group("Text", textStyles.length, textStyles.map((s) => {
        const t = s.text || {};
        const lh = D.lineHeightPx(t);
        return `<div class="dv-item" data-name="${esc(s.name.toLowerCase())}"><span class="dv-aa">Ag</span><span class="dv-name">${esc(s.name)}</span><span class="dv-val">${esc(`${t.family || ""} ${t.styleName || ""} · ${num(t.size)}${lh == null ? "" : `/${num(lh)}`}`)}</span></div>`;
      }).join("")));
      if (effectStyles.length) parts.push(group("Effects", effectStyles.length, effectStyles.map((s) => `<div class="dv-item" data-name="${esc(s.name.toLowerCase())}"><span class="dv-ico">${KIND_ICONS.effect}</span><span class="dv-name">${esc(s.name)}</span><span class="dv-val">${esc((s.effects || []).map(effectName).join(", "))}</span></div>`).join("")));
      const V = model.variables || { collections: [], variables: [] };
      if ((V.variables || []).length) {
        let h = "";
        for (const c of V.collections) {
          const vars = V.variables.filter((v) => v.collection === c.id);
          if (!vars.length) continue;
          h += `<div class="dv-sub">${esc(c.name)}</div><table class="dv-vars"><thead><tr><th>Name</th>${c.modes.map((m) => `<th>${esc(m.name)}</th>`).join("")}</tr></thead><tbody>`;
          for (const v of vars) {
            h += `<tr data-name="${esc(v.name.toLowerCase())}"><td>${esc(v.name)}</td>${c.modes.map((m) => {
              const raw = v.values ? v.values[m.id] : undefined;
              const color = v.type === "color" && raw && typeof raw === "object" && raw.alias == null;
              return `<td>${color ? `<span class="dv-sw dv-sw-inline"><i style="background:${D.rgba(raw)}"></i></span>` : ""}${esc(D.valueText(model, raw, v.type))}</td>`;
            }).join("")}</tr>`;
          }
          h += "</tbody></table>";
        }
        parts.push(group("Variables", V.variables.length, h));
      }
      assetsEl.innerHTML = parts.join("") || `<div class="dv-empty-line">No components, styles or variables</div>`;
      for (const b of assetsEl.querySelectorAll("[data-comp]")) {
        thumbs.set(b.dataset.comp, b);
        thumbsObserver.observe(b);
      }
      markThumb();
      findAssets(q('[data-find="assets"]').value);
    }

    function group(name, count, body) {
      return `<div class="dv-group"><button type="button" class="dv-head" data-fold="asset" aria-expanded="true"><span class="dv-chev" aria-hidden="true">${G.chevron}</span>${esc(name)}<span class="crew-grow"></span><span class="crew-count">${count}</span></button><div class="dv-group-body">${body}</div></div>`;
    }

    function drawThumb(b) {
      const id = b.dataset.comp;
      const n = model.nodes.get(id);
      const c = b.querySelector("canvas");
      if (!n || !c) return;
      const cw = c.clientWidth || 60, ch = c.clientHeight || 52;
      c.width = Math.round(cw * dpr);
      c.height = Math.round(ch * dpr);
      const cx = c.getContext("2d");
      cx.fillStyle = pageBg();
      cx.fillRect(0, 0, c.width, c.height);
      const db = D.drawnBounds(model, id);
      if (!db || !db[2] || !db[3]) return;
      const k = Math.min((c.width - 8 * dpr) / db[2], (c.height - 8 * dpr) / db[3], 2 * dpr);
      const ox = (c.width - db[2] * k) / 2 - db[0] * k, oy = (c.height - db[3] * k) / 2 - db[1] * k;
      const parent = n.parent != null && model.nodes.has(n.parent) ? D.absolute(model, n.parent) : D.IDENTITY;
      try { renderer.draw(cx, model, id, D.multiply([k, 0, 0, k, ox, oy], parent), [0, 0, c.width, c.height], null); } catch (err) { console.error(err); }
    }

    function markThumb() {
      for (const [id, b] of thumbs) b.classList.toggle("dv-sel", id === selected);
    }

    function findAssets(text) {
      const t = String(text || "").trim().toLowerCase();
      for (const el of assetsEl.querySelectorAll("[data-name]")) el.hidden = !!t && !el.dataset.name.includes(t);
      for (const el of assetsEl.querySelectorAll(".dv-thumbs, .dv-vars")) {
        const any = Array.from(el.querySelectorAll("[data-name]")).some((x) => !x.hidden);
        el.hidden = !any;
        const sub = el.previousElementSibling;
        if (sub && sub.classList.contains("dv-sub")) sub.hidden = !any;
      }
      for (const g of assetsEl.querySelectorAll(".dv-group")) g.hidden = !!t && !g.querySelector(".dv-group-body [data-name]:not([hidden])");
    }
    q('[data-find="assets"]').addEventListener("input", (e) => findAssets(e.target.value));
    assetsEl.addEventListener("click", (e) => {
      const b = e.target.closest("[data-comp]");
      if (b) { select(b.dataset.comp); zoomToSelection(); }
    });

    // Folding headers (pages, asset groups, Inspect sections).
    const closedSections = new Set();
    root.addEventListener("click", (e) => {
      const h = e.target.closest(".dv-head");
      if (!h) return;
      const open = h.getAttribute("aria-expanded") !== "true";
      h.setAttribute("aria-expanded", String(open));
      const body = h.dataset.fold === "pages" ? pagesEl : h.nextElementSibling;
      if (body) body.hidden = !open;
      if (h.dataset.sec) closedSections[open ? "delete" : "add"](h.dataset.sec);
    });

    // ---------------------------------------------------------------- Inspect

    function swatch(p, round) {
      if (!p) return `<span class="dv-sw${round ? " dv-round" : ""}"></span>`;
      let bg = "transparent";
      if (p.type === "solid") bg = D.rgba(p.color, p.opacity);
      else if (p.type === "image") bg = colors.text2;
      else bg = D.paintCss({ ...p, type: p.type === "diamond" ? "radial" : p.type }, 16, 16) || "transparent";
      return `<span class="dv-sw${round ? " dv-round" : ""}"><i style="background:${esc(bg)}"></i></span>`;
    }

    const PAINT_NAMES = { linear: "Linear", radial: "Radial", angular: "Angular", diamond: "Diamond", image: "Image" };
    function paintText(p) {
      if (!p) return "";
      if (p.type === "solid") {
        const a = (p.color.a == null ? 1 : p.color.a) * (p.opacity == null ? 1 : p.opacity);
        return `${D.hex(p.color)}${a < 0.9995 ? ` ${D.percent(a)}` : ""}`;
      }
      return `${PAINT_NAMES[p.type] || "Paint"}${p.opacity != null && p.opacity < 1 ? ` ${D.percent(p.opacity)}` : ""}`;
    }

    const BLEND_NAMES = { passThrough: "Pass through", normal: "Normal", multiply: "Multiply", screen: "Screen", overlay: "Overlay", darken: "Darken",
      lighten: "Lighten", colorDodge: "Color dodge", colorBurn: "Color burn", hardLight: "Hard light", softLight: "Soft light", difference: "Difference",
      exclusion: "Exclusion", hue: "Hue", saturation: "Saturation", color: "Color", luminosity: "Luminosity", linearBurn: "Linear burn", linearDodge: "Linear dodge" };
    const EFFECT_NAMES = { dropShadow: "Drop shadow", innerShadow: "Inner shadow", layerBlur: "Layer blur", backgroundBlur: "Background blur" };
    const effectName = (e) => EFFECT_NAMES[e.type] || "Effect";
    const cap = (s) => (s ? String(s).charAt(0).toUpperCase() + String(s).slice(1).replace(/([a-z])([A-Z])/g, "$1 $2").toLowerCase() : "");

    function paintRows(list, binding, style) {
      let h = "";
      (list || []).forEach((p, i) => {
        const name = (i === 0 && (binding || style)) || null;
        h += `<div class="dv-paint${p.visible === false ? " crew-muted" : ""}">${swatch(p)}<span class="dv-name${name ? " dv-bind" : ""}">${esc(name || paintText(p))}</span>`
          + `${name ? `<span class="dv-val">${esc(paintText(p))}</span>` : ""}${p.blend && p.blend !== "normal" ? `<span class="dv-val">${esc(BLEND_NAMES[p.blend] || p.blend)}</span>` : ""}</div>`;
        if (p.stops && p.stops.length) {
          h += `<div class="dv-stops">${p.stops.map((s) => `<div class="dv-paint">${swatch({ type: "solid", color: s.color, opacity: p.opacity })}<span class="dv-name">${esc(paintText({ type: "solid", color: s.color, opacity: p.opacity }))}</span><span class="dv-val">${num(s.position * 100)}%</span></div>`).join("")}</div>`;
        }
        if (p.type === "image" && p.image) h += `<div class="dv-kv"><span>Fit</span><span>${esc(cap(p.image.mode))}</span></div>`;
      });
      return h;
    }

    function kv(pairs) {
      const html = pairs.filter((p) => p && p[1] != null && p[1] !== "").map(([k, v]) => `<span>${esc(k)}</span><span>${v}</span>`).join("");
      return html ? `<div class="dv-kv">${html}</div>` : "";
    }

    function section(id, name, body) {
      if (!body) return "";
      const open = !closedSections.has(id);
      return `<div class="dv-sec"><button type="button" class="dv-head" data-sec="${id}" aria-expanded="${open}"><span class="dv-chev" aria-hidden="true">${G.chevron}</span>${esc(name)}</button><div${open ? "" : " hidden"}>${body}</div></div>`;
    }

    let exportFormat = "png2";
    const canAsk = () => !!(H() && typeof H().ask === "function" && H().canAsk);

    function renderInspect() {
      if (!model) { insp.innerHTML = ""; return; }
      const scroll = insp.parentElement.scrollTop;
      const n = selected ? model.nodes.get(selected) : null;
      if (!n) { insp.innerHTML = pageInspect(); return; }
      const parts = [];
      const kind = D.KIND_NAMES[D.iconKind(n)] || "Layer";
      const flags = [n.visible ? "" : "Hidden", n.locked ? "Locked" : ""].filter(Boolean).join(" · ");
      parts.push(`<div class="dv-hero"><span class="dv-ico${isComp(n) ? " dv-comp-ico" : ""}">${iconOf(n)}</span><b>${esc(n.name || kind)}</b>`
        + `${canAsk() ? `<button type="button" class="crew-ibtn" data-act="ask" aria-label="Ask Claude" data-hint="Ask Claude">${ico(G.ask)}</button>` : ""}</div>`
        + `<div class="dv-kind">${esc(kind)}${flags ? ` · ${esc(flags)}` : ""}</div>`);

      // Component
      if (n.instance) {
        const main = D.mainOf(model, n.id);
        const mainNode = main && model.nodes.get(main.id);
        const variant = mainNode && mainNode.component ? mainNode.component.variant : null;
        const list = [["Main", main ? (main.missing ? `${esc(main.name || "Missing")} <span class="crew-muted">(not in this file)</span>` : `<button type="button" class="dv-link" data-act="main">${esc(main.set ? `${main.set.name} › ${main.name}` : main.name)}</button>`) : ""]];
        if (variant) for (const [k, v] of Object.entries(variant)) list.push([k, esc(v)]);
        for (const [k, v] of Object.entries(n.instance.props || {})) list.push([k, esc(typeof v === "object" ? JSON.stringify(v) : v)]);
        const ov = overridesOf(n);
        if (ov.length) list.push(["Overrides", esc(ov.join(", "))]);
        parts.push(section("component", "Component", kv(list)));
      } else if (n.component) {
        const list = [];
        if (n.component.variant) for (const [k, v] of Object.entries(n.component.variant)) list.push([k, esc(v)]);
        for (const k of n.component.order || []) {
          const p = n.component.props[k];
          if (p) list.push([k, esc(`${cap(p.type || "")}${p.default != null ? ` · ${typeof p.default === "object" ? JSON.stringify(p.default) : p.default}` : ""}`)]);
        }
        if (n.type === "componentSet") {
          const variants = n.children.map((c) => model.nodes.get(c)).filter((c) => c && c.component && c.component.variant);
          const props = {};
          for (const v of variants) for (const [k, val] of Object.entries(v.component.variant)) (props[k] = props[k] || new Set()).add(val);
          list.unshift(["Variants", String(variants.length)]);
          for (const [k, set] of Object.entries(props)) list.push([k, esc([...set].join(", "))]);
        }
        if (n.description) list.push(["Description", esc(n.description)]);
        parts.push(section("component", n.type === "componentSet" ? "Component set" : "Component", kv(list)));
      }

      // Layout
      const place = D.placeOf(model, n.id);
      let lay = "";
      if (place) {
        lay += `<div class="dv-grid4"><span class="dv-box"><i>W</i>${num(place.width)}</span><span class="dv-box"><i>H</i>${num(place.height)}</span>`
          + `<span class="dv-box"><i>X</i>${num(place.x)}</span><span class="dv-box"><i>Y</i>${num(place.y)}</span></div>`;
      }
      const L = n.layout;
      const parentNode = model.nodes.get(n.parent);
      const inFlow = parentNode && parentNode.layout && !(n.child && n.child.absolute);
      const sizing = (v) => ({ fill: "Fill", hug: "Hug", fixed: "Fixed" })[v] || cap(v);
      lay += kv([
        place && place.rotation ? ["Rotation", `${num(place.rotation)}°`] : null,
        n.constraints && !inFlow ? ["Constraints", esc(`${cap(n.constraints.horizontal)}, ${cap(n.constraints.vertical)}`)] : null,
        inFlow && n.child ? ["Sizing", esc(`${sizing(n.child.sizingH)} × ${sizing(n.child.sizingV)}`)] : null,
        n.child && n.child.absolute ? ["Position", "Absolute"] : null,
        L ? ["Auto layout", esc(L.mode === "horizontal" ? "Horizontal" : L.mode === "vertical" ? "Vertical" : "Grid") + (L.wrap ? " · Wrap" : "")] : null,
        L ? ["Gap", L.mainAlign === "spaceBetween" ? "Auto" : num(L.gap)] : null,
        L && L.wrap ? ["Row gap", num(L.crossGap)] : null,
        L ? ["Padding", esc(L.padding.map(num).join(", "))] : null,
        L ? ["Align", esc(`${cap(L.mainAlign)}, ${cap(L.crossAlign)}`)] : null,
        n.type !== "group" && n.clip ? ["Clip", "Content"] : null,
      ]);
      parts.push(section("layout", "Layout", lay));

      // Typography
      if (n.text) {
        const st = n.text.style || {};
        const lh = D.lineHeightPx(st);
        const ls = st.letterSpacing || {};
        const missing = st.family && missingFonts.has(st.family);
        const styleRef = n.styleRefs && n.styleRefs.text ? D.styleName(model, n.styleRefs.text) : null;
        let ty = kv([
          styleRef ? ["Style", `<span class="dv-bind">${esc(styleRef)}</span>`] : null,
          ["Font", esc(st.family || "")],
          ["Weight", esc(st.styleName || "")],
          ["Size", num(st.size)],
          ["Line height", lh == null ? "Auto" : `${num(lh)}${st.lineHeight && st.lineHeight.unit === "percent" ? ` (${num(st.lineHeight.value)}%)` : ""}`],
          ["Letter spacing", ls.value ? `${num(ls.value)}${ls.unit === "percent" ? "%" : ""}` : "0"],
          n.text.alignH && n.text.alignH !== "left" ? ["Align", esc(cap(n.text.alignH))] : null,
          n.text.alignV && n.text.alignV !== "top" ? ["Vertical", esc(cap(n.text.alignV))] : null,
          st.textCase && st.textCase !== "original" ? ["Case", esc(cap(st.textCase))] : null,
          st.decoration && st.decoration !== "none" ? ["Decoration", esc(cap(st.decoration))] : null,
          n.text.runs && n.text.runs.length ? ["Runs", `${n.text.runs.length + 1} styles`] : null,
        ]);
        if (missing) ty += `<div class="dv-note">${esc(st.family)} isn't on this PC: shown in Inter.</div>`;
        ty += `<div class="dv-text">${esc(n.text.characters)}</div><div class="dv-actions"><button type="button" class="crew-btn" data-act="copytext">${ico(G.copy)}Copy text</button></div>`;
        parts.push(section("type", "Typography", ty));
      }

      // Fills, strokes, effects
      const fillBind = n.bound && n.bound.fill ? D.variableName(model, n.bound.fill) : null;
      const fillStyle = n.styleRefs && n.styleRefs.fill ? D.styleName(model, n.styleRefs.fill) : null;
      if (n.type !== "group") parts.push(section("fill", "Fill", paintRows(n.fills, fillBind, fillStyle)));
      if (n.strokes && n.strokes.length && n.stroke) {
        const s = n.stroke;
        const strokeBind = n.bound && n.bound.stroke ? D.variableName(model, n.bound.stroke) : null;
        const strokeStyle = n.styleRefs && n.styleRefs.stroke ? D.styleName(model, n.styleRefs.stroke) : null;
        parts.push(section("stroke", "Stroke", paintRows(n.strokes, strokeBind, strokeStyle) + kv([
          ["Weight", s.sides ? esc(s.sides.map(num).join(", ")) : num(s.weight)],
          ["Position", esc(cap(s.align))],
          s.dashes && s.dashes.length ? ["Dashes", esc(s.dashes.map(num).join(", "))] : null,
          (n.shape && (n.shape.kind === "line" || n.shape.kind === "vector")) && s.capEnd !== "none" ? ["Cap", esc(cap(s.capEnd))] : null,
          s.join && s.join !== "miter" ? ["Join", esc(cap(s.join))] : null,
        ])));
      }
      if (n.effects && n.effects.length) {
        const effStyle = n.styleRefs && n.styleRefs.effect ? D.styleName(model, n.styleRefs.effect) : null;
        let eh = effStyle ? kv([["Style", `<span class="dv-bind">${esc(effStyle)}</span>`]]) : "";
        for (const e of n.effects) {
          const shadow = e.type.endsWith("Shadow");
          eh += `<div class="dv-paint${e.visible === false ? " crew-muted" : ""}">${shadow ? swatch({ type: "solid", color: e.color }) : `<span class="dv-ico">${KIND_ICONS.effect}</span>`}<span class="dv-name">${esc(effectName(e))}</span>${shadow ? `<span class="dv-val">${esc(paintText({ type: "solid", color: e.color }))}</span>` : ""}</div>`;
          eh += shadow ? kv([["X", num(e.offset[0])], ["Y", num(e.offset[1])], ["Blur", num(e.radius)], ["Spread", num(e.spread)]]) : kv([["Blur", num(e.radius)]]);
        }
        parts.push(section("effects", "Effects", eh));
      }

      // Appearance
      const radii = n.radii && n.radii.some((v) => v) ? (n.radii.every((v) => v === n.radii[0]) ? num(n.radii[0]) : n.radii.map(num).join(", ")) : null;
      parts.push(section("look", "Appearance", kv([
        ["Opacity", D.percent(n.opacity == null ? 1 : n.opacity)],
        n.blend && n.blend !== "normal" && n.blend !== "passThrough" ? ["Blend", esc(BLEND_NAMES[n.blend] || n.blend)] : null,
        radii ? ["Radius", esc(radii)] : null,
        n.mask ? ["Mask", esc(cap(n.maskType || "alpha"))] : null,
        n.shape && n.shape.kind === "boolean" ? ["Operation", esc(cap(n.shape.op))] : null,
      ])));

      // Code
      const code = D.css(model, n.id);
      parts.push(section("code", "CSS", `<div class="dv-code">${highlightCss(code)}</div><div class="dv-actions"><button type="button" class="crew-btn" data-act="copycss">${ico(G.copy)}Copy</button></div>`));

      // Export
      const fmts = [["png1", "PNG 1x"], ["png2", "PNG 2x"], ["svg", "SVG"]];
      parts.push(section("export", "Export", `<div class="dv-actions"><span class="dv-chips">${fmts.map(([k, label]) => `<button type="button" class="dv-chip" data-fmt="${k}" aria-pressed="${k === exportFormat}">${label}</button>`).join("")}</span></div>`
        + `<div class="dv-actions"><button type="button" class="crew-btn" data-act="copyexport">${ico(G.copy)}Copy</button>`
        + `${H() && typeof H().saveAs === "function" ? `<button type="button" class="crew-btn" data-act="saveexport">${ico(G.save)}Save</button>` : ""}</div>`));

      insp.innerHTML = parts.join("");
      insp.parentElement.scrollTop = scroll;
    }

    function overridesOf(n) {
      const NAMES = { characters: "Text", fills: "Fill", strokes: "Stroke", effects: "Effects", visible: "Visibility", opacity: "Opacity", style: "Text style",
        width: "Width", height: "Height", name: "Name", corners: "Radius", stroke: "Stroke weight", layout: "Auto layout", runs: "Text style" };
      const out = new Set();
      for (const x of D.walk(model, n.id)) {
        for (const k of x.overrides || []) if (!(x.id === n.id && (k === "width" || k === "height" || k === "name" || k === "transform"))) out.add(NAMES[k] || cap(k));
      }
      return [...out];
    }

    function highlightCss(code) {
      return code.split("\n").map((line) => {
        if (/^\/\*/.test(line)) return `<span class="c">${esc(line)}</span>`;
        const m = /^([a-z-]+)(:)(.*)$/.exec(line);
        return m ? `<span class="k">${esc(m[1])}</span>${esc(m[2] + m[3])}` : esc(line);
      }).join("\n");
    }

    function pageInspect() {
      const p = page();
      if (!p) return "";
      const frames = p.children.filter((id) => TITLED.has((model.nodes.get(id) || {}).type)).length;
      let layers = 0;
      for (const id of p.children) for (const x of D.walk(model, id)) layers += x ? 1 : 0;
      let h = `<div class="dv-hero"><span class="dv-ico">${KIND_ICONS.page}</span><b>${esc(p.name)}</b></div><div class="dv-kind">Page</div>`;
      const bgSw = p.background ? `<span class="dv-sw dv-sw-inline"><i style="background:${D.rgba(p.background)}"></i></span>${esc(paintText({ type: "solid", color: p.background }))}` : "Default";
      h += section("page", "Page", kv([["Background", bgSw], ["Frames", String(frames)], ["Layers", String(layers)]]));
      const notes = [...(model.warnings || [])];
      if (missingFonts.size) notes.push(`Not on this PC, shown in Inter: ${[...missingFonts].join(", ")}.`);
      if (notes.length) h += section("file", "File", notes.map((t) => `<div class="dv-note">${esc(t)}</div>`).join(""));
      return h;
    }

    insp.addEventListener("click", async (e) => {
      const chip = e.target.closest("[data-fmt]");
      if (chip) {
        exportFormat = chip.dataset.fmt;
        for (const c of insp.querySelectorAll("[data-fmt]")) c.setAttribute("aria-pressed", String(c === chip));
        return;
      }
      const a = e.target.closest("[data-act]");
      if (!a) return;
      const n = selected ? model.nodes.get(selected) : null;
      const act = a.dataset.act;
      try {
        if (act === "main" && n && n.instance) { select(n.instance.main, { reveal: true }); zoomToSelection(); }
        else if (act === "copycss" && n) { await navigator.clipboard.writeText(D.css(model, n.id)); toast("CSS copied"); }
        else if (act === "copytext" && n && n.text) { await navigator.clipboard.writeText(n.text.characters); toast("Text copied"); }
        else if (act === "copyexport" && n) await copyExport(n, exportFormat);
        else if (act === "saveexport" && n) {
          a.disabled = true;
          try { await saveExport(n); } finally { a.disabled = false; }
        } else if (act === "ask" && n) ask(null, n);
      } catch (err) {
        toast(err && err.message ? err.message : "That didn't work.", true);
      }
    });

    // ---------------------------------------------------------------- export

    function imageKeysIn(id) {
      const keys = new Set();
      for (const n of D.walk(model, id)) for (const p of [...(n.fills || []), ...(n.strokes || [])]) if (p.type === "image" && p.image && p.image.key) keys.add(p.image.key);
      return [...keys];
    }

    async function imagesReady(id) {
      const keys = imageKeysIn(id);
      for (const k of keys) env.image(k);
      await Promise.all(keys.map((k) => (images.get(k) || {}).wait));
    }

    async function pngOf(n, scale) {
      await imagesReady(n.id);
      const b = D.drawnBounds(model, n.id);
      if (!b || b[2] <= 0 || b[3] <= 0) throw new Error("This layer draws nothing to export.");
      let s = scale;
      const limit = 16384;
      if (b[2] * s > limit || b[3] * s > limit || b[2] * b[3] * s * s > 128e6) s = Math.min(limit / b[2], limit / b[3], Math.sqrt(128e6 / (b[2] * b[3])));
      const w = Math.max(1, Math.ceil(b[2] * s)), h = Math.max(1, Math.ceil(b[3] * s));
      const c = doc.createElement("canvas");
      c.width = w;
      c.height = h;
      const parent = n.parent != null && model.nodes.has(n.parent) ? D.absolute(model, n.parent) : D.IDENTITY;
      renderer.draw(c.getContext("2d"), model, n.id, D.multiply([s, 0, 0, s, -b[0] * s, -b[1] * s], parent), [0, 0, w, h], null);
      return new Promise((resolve, reject) => c.toBlob((blob) => (blob ? resolve(blob) : reject(new Error("The picture couldn't be made."))), "image/png"));
    }

    async function svgOf(n) {
      const urls = new Map();
      for (const k of imageKeysIn(n.id)) {
        const bytes = await model.images(k);
        if (!bytes) continue;
        let bin = "";
        for (let i = 0; i < bytes.length; i += 0x8000) bin += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
        urls.set(k, `data:${D.imageMime(bytes) || "image/png"};base64,${btoa(bin)}`);
      }
      return R.toSvg(model, n.id, { images: urls, layout: (x) => renderer.textLayout(x), font: (st) => `'${st.family}', Inter, sans-serif` });
    }

    async function copyExport(n, fmt) {
      if (fmt === "svg") {
        await navigator.clipboard.writeText(await svgOf(n));
        toast("SVG copied");
      } else {
        const blob = pngOf(n, fmt === "png1" ? 1 : 2);
        await navigator.clipboard.write([new ClipboardItem({ "image/png": blob })]);
        toast("PNG copied");
      }
    }

    const safeName = (s) => String(s || "layer").replace(/[\\/:*?"<>|\u0000-\u001f]+/g, "-").replace(/\s+/g, " ").trim().slice(0, 80) || "layer";

    async function saveExport(n) {
      let name, bytes;
      if (exportFormat === "svg") {
        name = `${safeName(n.name)}.svg`;
        bytes = new TextEncoder().encode(await svgOf(n));
      } else {
        const s = exportFormat === "png1" ? 1 : 2;
        name = `${safeName(n.name)}${s === 2 ? "@2x" : ""}.png`;
        bytes = new Uint8Array(await (await pngOf(n, s)).arrayBuffer());
      }
      const r = await H().saveAs(name, bytes);
      if (r && r.saved) toast(`Saved ${r.name || name}`);
    }

    // ---------------------------------------------------------------- comments

    const threads = () => (model ? model.comments || [] : []);
    const threadById = (id) => threads().find((t) => String(t.id) === String(id));
    const pinEls = new Map(); // thread id → pin
    const listEls = new Map(); // thread id → row in the list

    function pageName(id) {
      const p = model.pages.find((x) => x.id === String(id));
      return p ? p.name : "";
    }

    function renderComments() {
      const open = threads().filter((t) => !t.resolved).length;
      q("[data-count]").textContent = open ? String(open) : "";
      renderList();
      renderPins();
      if (openThread != null && !threadById(openThread)) closeCard();
      else if (openThread != null) fillCard();
    }

    function renderList() {
      if (!model) return;
      const list = D.sortThreads(threads(), showResolved);
      const live = new Set(threads().map((t) => String(t.id)));
      const frag = doc.createDocumentFragment();
      for (const t of list) {
        const key = String(t.id);
        let el = listEls.get(key);
        const sig = JSON.stringify([t.text, t.author, t.created, t.resolved, (t.replies || []).length, t.page, pageId]);
        if (!el) {
          el = doc.createElement("div");
          el.className = "dv-thread";
          el.dataset.thread = key;
          el.tabIndex = 0;
          listEls.set(key, el);
        }
        if (el.dataset.sig !== sig) {
          el.dataset.sig = sig;
          const replies = (t.replies || []).length;
          const other = t.page != null && String(t.page) !== String(pageId) ? pageName(t.page) : "";
          el.innerHTML = `<span class="dv-av" aria-hidden="true">${esc(D.initials(t.author))}</span><div class="dv-msg-body">`
            + `<div class="dv-msg-head"><b>${esc(t.author || "Someone")}</b><span>${esc(D.ago(D.lastActivity(t)))}</span></div>`
            + `<div class="dv-msg-text">${esc(t.text)}</div>`
            + `<div class="dv-thread-foot">${replies ? `<span>${replies} ${replies === 1 ? "reply" : "replies"}</span>` : ""}${other ? `<span>${esc(other)}</span>` : ""}${t.resolved ? `<span>${ico(G.check)}Resolved</span>` : ""}</div></div>`;
        }
        el.classList.toggle("dv-sel", String(openThread) === key);
        frag.appendChild(el);
      }
      for (const k of [...listEls.keys()]) if (!live.has(k)) listEls.delete(k);
      threadsEl.textContent = "";
      if (!list.length) {
        const empty = doc.createElement("div");
        empty.className = "crew-empty crew-inline";
        empty.innerHTML = `<span class="crew-ico crew-empty-icon" aria-hidden="true">${G.comment}</span><p class="crew-empty-title">${showResolved ? "No resolved comments" : "No comments"}</p>`
          + `${!showResolved && canWrite() ? `<p class="crew-empty-detail">Click the canvas to add one.</p>` : ""}`;
        frag.appendChild(empty);
      }
      threadsEl.appendChild(frag);
    }

    function renderPins() {
      const want = new Set();
      if (commentMode && model) for (const t of threads()) {
        if (String(t.page) !== String(pageId)) continue;
        if (!!t.resolved !== showResolved && String(t.id) !== String(openThread)) continue;
        want.add(String(t.id));
      }
      for (const [k, el] of pinEls) if (!want.has(k)) { el.remove(); pinEls.delete(k); }
      for (const k of want) {
        const t = threadById(k);
        let el = pinEls.get(k);
        if (!el) {
          el = doc.createElement("button");
          el.type = "button";
          el.className = "dv-pin";
          el.dataset.thread = k;
          pins.appendChild(el);
          pinEls.set(k, el);
        }
        el.textContent = D.initials(t.author);
        el.setAttribute("aria-label", `Comment by ${t.author || "someone"}`);
        el.classList.toggle("dv-resolved", !!t.resolved);
        el.classList.toggle("dv-open", String(openThread) === k);
      }
      placePins();
    }

    function placePins() {
      if (!model) return;
      for (const [k, el] of pinEls) {
        const t = threadById(k);
        if (!t) continue;
        const [x, y] = toScreen(...D.commentPoint(model, t));
        el.style.transform = `translate(${Math.round(x)}px, ${Math.round(y)}px)`;
        el.hidden = x < -40 || y < -40 || x > W + 40 || y > Hh + 40;
      }
      if (composer) {
        const [x, y] = toScreen(...D.commentPoint(model, composer));
        composer.pin.style.transform = `translate(${Math.round(x)}px, ${Math.round(y)}px)`;
        composer.pin.hidden = String(composer.page) !== String(pageId);
        composer.el.hidden = composer.pin.hidden;
        placePop(composer.el, x, y);
      }
      if (card && openThread != null) {
        const t = threadById(openThread);
        if (t && String(t.page) === String(pageId)) {
          const [x, y] = toScreen(...D.commentPoint(model, t));
          placePop(card, x, y);
        }
      }
    }

    function placePop(el, x, y) {
      const w = el.offsetWidth || 300, h = el.offsetHeight || 160;
      let lx = x + 36;
      if (lx + w > W - 8) lx = x - w - 8;
      lx = Math.max(8, Math.min(W - w - 8, lx));
      const ty = Math.max(8, Math.min(Hh - h - 8, y - 28));
      el.style.left = `${Math.round(lx)}px`;
      el.style.top = `${Math.round(ty)}px`;
    }

    // A thread's card beside its pin: its messages, a reply box, Resolve and Ask Claude.
    let card = null;
    function openCard(id, focusReply) {
      const t = threadById(id);
      if (!t) return;
      if (t.page != null && String(t.page) !== String(pageId)) showPage(String(t.page));
      if (!commentMode) setCommentMode(true);
      cancelComposer();
      openThread = String(t.id);
      if (!!t.resolved !== showResolved) setFilter(!!t.resolved);
      const [x, y] = toScreen(...D.commentPoint(model, t));
      if (x < 40 || y < 40 || x > W - 340 || y > Hh - 40) {
        const [px, py] = D.commentPoint(model, t);
        setView({ z: view.z, x: W / 2 - 150 - px * view.z, y: Hh / 2 - py * view.z });
      }
      if (!card) {
        card = doc.createElement("div");
        card.className = "dv-pop";
        card.setAttribute("role", "dialog");
        card.setAttribute("aria-label", "Comment");
        stage.appendChild(card);
        card.addEventListener("pointerdown", (e) => e.stopPropagation());
        card.addEventListener("wheel", (e) => e.stopPropagation());
        card.addEventListener("click", cardClick);
        card.addEventListener("keydown", cardKey);
        card.addEventListener("input", (e) => { if (e.target.matches("textarea")) { growBox(e.target); syncPost(card); } });
      }
      card.dataset.sig = "";
      fillCard();
      renderPins();
      renderList();
      if (focusReply) { const box = card.querySelector("textarea"); if (box) box.focus(); }
    }

    function fillCard() {
      const t = threadById(openThread);
      if (!t || !card) return;
      const sig = JSON.stringify([t.id, t.text, t.resolved, (t.replies || []).map((r) => [r.author, r.text, r.created]), canWrite(), canAsk()]);
      if (card.dataset.sig === sig) return;
      card.dataset.sig = sig;
      const old = card.querySelector("textarea");
      const draft = old && card.dataset.thread === String(t.id) ? old.value : "";
      card.dataset.thread = String(t.id);
      const msg = (m) => `<div class="dv-msg"><span class="dv-av" aria-hidden="true">${esc(D.initials(m.author))}</span><div class="dv-msg-body"><div class="dv-msg-head"><b>${esc(m.author || "Someone")}</b><span>${esc(D.ago(m.created))}</span></div><div class="dv-msg-text">${esc(m.text)}</div></div></div>`;
      const writable = canWrite();
      const where = t.anchor != null && model.nodes.has(String(t.anchor)) ? model.nodes.get(String(t.anchor)).name : pageName(t.page);
      card.innerHTML = `<div class="dv-pop-bar"><span class="dv-pop-title">${esc(where || "Comment")}</span>`
        + `${canAsk() ? `<button type="button" class="crew-ibtn" data-act="ask" aria-label="Ask Claude" data-hint="Ask Claude">${ico(G.ask)}</button>` : ""}`
        + `${writable ? `<button type="button" class="crew-ibtn" data-act="resolve" aria-label="${t.resolved ? "Reopen" : "Resolve"}" data-hint="${t.resolved ? "Reopen" : "Resolve"}">${ico(t.resolved ? G.reopen : G.check)}</button>` : ""}`
        + `<button type="button" class="crew-ibtn" data-act="close" aria-label="Close">${ico(G.close)}</button></div>`
        + `${t.resolved ? `<div class="dv-banner">${ico(G.check)}Resolved</div>` : ""}`
        + `<div class="dv-msgs">${msg(t)}${(t.replies || []).map(msg).join("")}</div>`
        + (writable ? `<div class="dv-compose"><textarea rows="1" placeholder="Reply" aria-label="Reply"></textarea><div class="dv-compose-row"><span class="crew-grow"></span><button type="button" class="crew-btn dv-primary" data-act="post" disabled>Reply</button></div></div>` : "");
      const box = card.querySelector("textarea");
      if (box && draft) { box.value = draft; growBox(box); }
      syncPost(card);
      const msgs = card.querySelector(".dv-msgs");
      msgs.scrollTop = msgs.scrollHeight;
      placePins();
    }

    function closeCard() {
      if (card) { card.remove(); card = null; }
      openThread = null;
      renderPins();
      renderList();
    }

    async function cardClick(e) {
      const a = e.target.closest("[data-act]");
      if (!a) return;
      const t = threadById(openThread);
      if (!t) return;
      const act = a.dataset.act;
      if (act === "close") closeCard();
      else if (act === "ask") ask(t, t.anchor != null ? model.nodes.get(String(t.anchor)) : null);
      else if (act === "resolve") await write({ type: "resolve", id: t.id, resolved: !t.resolved }, t.resolved ? "Reopened" : "Resolved");
      else if (act === "post") {
        const box = card.querySelector("textarea");
        const text = box ? box.value.trim() : "";
        if (!text) return;
        const ok = await write({ type: "reply", id: t.id, author: userName(), text, created: Math.floor(Date.now() / 1000) });
        if (ok && card) { const b = card.querySelector("textarea"); if (b) { b.value = ""; growBox(b); syncPost(card); } }
      }
    }

    function cardKey(e) {
      if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); closeCard(); stage.focus({ preventScroll: true }); return; }
      if (e.key === "Enter" && !e.shiftKey && e.target.matches("textarea")) {
        e.preventDefault();
        const post = card.querySelector('[data-act="post"]');
        if (post && !post.disabled) post.click();
      }
    }

    const growBox = (box) => { box.style.height = "auto"; box.style.height = `${Math.min(140, box.scrollHeight + 2)}px`; };
    const syncPost = (el) => {
      const box = el.querySelector("textarea"), post = el.querySelector('[data-act="post"]');
      if (box && post) post.disabled = posting || !box.value.trim();
    };

    // A new comment: a pin at the spot and a box beside it. Its layer is the frame under the spot (it moves with it).
    function startComposer(px, py) {
      if (!canWrite()) { toast(opts.readOnlyComments || "Comments can't be saved here.", true); return; }
      if (card) closeCard();
      const hit = hitPath(px, py);
      const deepest = hit.length ? hit[hit.length - 1] : null;
      const anchor = deepest ? D.frameOf(model, deepest) || hit[0] : null;
      openComposer(D.commentSpot(model, anchor, px, py));
    }

    function startComposerOn(id) {
      if (!canWrite()) { toast(opts.readOnlyComments || "Comments can't be saved here.", true); return; }
      const n = model.nodes.get(id);
      if (!n) return;
      if (card) closeCard();
      select(id, { reveal: true });
      const [px, py] = D.apply(D.absolute(model, id), n.width || 0, 0);
      openComposer(D.commentSpot(model, id, px, py));
    }

    function openComposer(spot) {
      const keep = composer ? composer.el.querySelector("textarea").value : "";
      cancelComposer();
      const pin = doc.createElement("div");
      pin.className = "dv-pin dv-new";
      pin.textContent = D.initials(userName() || "You");
      pins.appendChild(pin);
      const el = doc.createElement("div");
      el.className = "dv-pop";
      el.setAttribute("role", "dialog");
      el.setAttribute("aria-label", "New comment");
      el.innerHTML = `<div class="dv-compose"><textarea rows="2" placeholder="Add a comment" aria-label="Comment"></textarea>`
        + `<div class="dv-compose-row"><span class="crew-grow"></span><button type="button" class="crew-btn" data-act="cancel">Cancel</button><button type="button" class="crew-btn dv-primary" data-act="post" disabled>Post</button></div></div>`;
      stage.appendChild(el);
      composer = { page: pageId, x: spot.x, y: spot.y, anchor: spot.anchor, el, pin };
      const box = el.querySelector("textarea");
      box.value = keep;
      el.addEventListener("pointerdown", (e) => e.stopPropagation());
      el.addEventListener("wheel", (e) => e.stopPropagation());
      el.addEventListener("input", () => { growBox(box); syncPost(el); });
      el.addEventListener("keydown", (e) => {
        if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); cancelComposer(); stage.focus({ preventScroll: true }); }
        else if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); postComposer(); }
      });
      el.addEventListener("click", (e) => {
        const a = e.target.closest("[data-act]");
        if (!a) return;
        if (a.dataset.act === "cancel") cancelComposer();
        else postComposer();
      });
      syncPost(el);
      placePins();
      box.focus();
    }

    function cancelComposer() {
      if (!composer) return;
      composer.el.remove();
      composer.pin.remove();
      composer = null;
    }

    async function postComposer() {
      if (!composer || posting) return;
      const text = composer.el.querySelector("textarea").value.trim();
      if (!text) return;
      const c = composer;
      const r = await write({ type: "add", thread: { page: c.page, x: c.x, y: c.y, anchor: c.anchor, author: userName(), text, created: Math.floor(Date.now() / 1000) } });
      if (r && composer === c) {
        cancelComposer();
        if (r.id != null) openCard(r.id);
      }
    }

    /** Sends a change to the handler (it writes the file or the comments file) and shows the threads it gives back. */
    async function write(op, done) {
      if (posting) return null;
      posting = true;
      for (const el of [composer && composer.el, card].filter(Boolean)) syncPost(el);
      try {
        const r = (await opts.comments.write(op)) || {};
        if (op.type === "add" && op.thread) written.push({ author: op.thread.author, text: op.thread.text, created: op.thread.created });
        else if (op.type === "reply") written.push({ author: op.author, text: op.text, created: op.created });
        if (r.bytes && r.base && fingerprint(r.base) !== loadedKey) {
          // The file changed on disk before the comment went in: show it as it is now.
          await apply(await opts.load(r.bytes, file), fingerprint(r.bytes), true);
        } else {
          if (r.bytes) loadedKey = fingerprint(r.bytes);
          if (r.threads) model.comments = r.threads;
        }
        if (done) toast(done);
        renderComments();
        return r;
      } catch (err) {
        toast(err && err.message ? err.message : "The comment couldn't be saved.", true);
        return null;
      } finally {
        posting = false;
        for (const el of [composer && composer.el, card].filter(Boolean)) syncPost(el);
      }
    }

    function setFilter(resolved) {
      showResolved = resolved;
      for (const b of root.querySelectorAll("[data-f]")) b.setAttribute("aria-pressed", String((b.dataset.f === "resolved") === resolved));
      renderList();
      renderPins();
    }
    q(".dv-filter").addEventListener("click", (e) => {
      const f = e.target.closest("[data-f]");
      if (f) setFilter(f.dataset.f === "resolved");
      if (e.target.closest('[data-a="add"]')) {
        if (!canWrite()) { toast(opts.readOnlyComments || "Comments can't be saved here.", true); return; }
        setCommentMode(true);
        toast("Click where the comment goes");
      }
    });
    threadsEl.addEventListener("click", (e) => {
      const t = e.target.closest("[data-thread]");
      if (t) openCard(t.dataset.thread);
    });
    threadsEl.addEventListener("keydown", (e) => {
      const t = e.target.closest("[data-thread]");
      if (t && (e.key === "Enter" || e.key === " ")) { e.preventDefault(); openCard(t.dataset.thread); }
    });
    pins.addEventListener("click", (e) => {
      const p = e.target.closest("[data-thread]");
      if (p) openCard(p.dataset.thread, true);
    });
    pins.addEventListener("pointerdown", (e) => { if (e.target.closest("[data-thread]")) e.stopPropagation(); });

    function setCommentMode(on) {
      if (on && !opts.comments) return; // a format without comments (VectorCraft, DeckCraft): no comment mode
      commentMode = on;
      btn("comment").setAttribute("aria-pressed", String(on));
      stage.classList.toggle("dv-commenting", on);
      if (!on) bubble.hidden = true;
      if (on) { setTab("right", "comments"); if (right.hidden) showPanel("right", true); }
      else {
        cancelComposer();
        if (card) closeCard();
        setTab("right", "inspect");
      }
      setHover(null);
      renderPins();
      reoverlay(); // the selection hides while commenting
    }

    function ask(thread, node) {
      const p = thread && thread.page != null ? model.pages.find((x) => x.id === String(thread.page)) : page();
      const text = D.askText({ format, path: file ? file.path : "", page: p ? p.name : "", node: node ? { id: node.id, name: node.name } : null, thread });
      const ok = canAsk() ? H().ask(text) : false;
      if (!ok) toast("Ask Claude isn't available here.", true);
    }

    // ---------------------------------------------------------------- panels and tabs

    function setTab(side, name) {
      const panel = side === "left" ? left : right;
      for (const t of panel.querySelectorAll(".dv-tab")) t.setAttribute("aria-selected", String(t.dataset.tab === name));
      for (const p of panel.querySelectorAll(".dv-pane")) p.hidden = p.dataset.pane !== name;
    }
    root.addEventListener("click", (e) => {
      const t = e.target.closest(".dv-tab");
      if (!t) return;
      if (t.closest(".dv-right")) setCommentMode(t.dataset.tab === "comments");
      else setTab("left", t.dataset.tab);
    });

    const PANELS = "crew-design-panels";
    const panelState = (() => { try { return JSON.parse(localStorage.getItem(PANELS) || "{}") || {}; } catch { return {}; } })();
    function showPanel(side, on, remember) {
      const el = side === "left" ? left : right;
      el.hidden = !on;
      btn(side).setAttribute("aria-pressed", String(on));
      if (remember) {
        panelState[side] = on;
        try { localStorage.setItem(PANELS, JSON.stringify(panelState)); } catch { /* storage off */ }
      }
    }
    const startWidth = self.innerWidth;
    showPanel("left", panelState.left != null ? panelState.left : startWidth >= 960);
    showPanel("right", panelState.right != null ? panelState.right : startWidth >= 720);

    q(".crew-bar").addEventListener("click", (e) => {
      const a = e.target.closest("[data-a]");
      if (!a) return;
      const act = a.dataset.a;
      if (act === "left" || act === "right") { showPanel(act, (act === "left" ? left : right).hidden, true); return; }
      if (!model) return;
      if (act === "play") play();
      else if (act === "comment") setCommentMode(!commentMode);
      else if (act === "fit") fitAll();
      else if (act === "one") zoomTo(1);
      else if (act === "in" || act === "out") zoomTo(Z.step(view.z, act === "in" ? 1 : -1));
    });

    // ---------------------------------------------------------------- playing (design-player.js; a format that has it)

    const player = opts.play && self.CrewDesignPlayer ? self.CrewDesignPlayer({
      root, stage, renderer, bar: q(".crew-bar"),
      model: () => model, page, selected: () => selected, colors: () => colors,
      images: (id) => { imagesReady(id); },
      link: (href) => { if (H() && typeof H().link === "function") H().link(href); },
      leave: () => btn("play").focus({ preventScroll: true }),
    }) : null;
    if (player) btn("play").hidden = false;
    function play() {
      if (!player || player.on) return;
      if (commentMode) setCommentMode(false);
      else if (card) closeCard();
      setHover(null);
      if (!player.start()) toast("This page has no frames to play.");
    }

    // ---------------------------------------------------------------- pointer and keys on the canvas

    let press = null; // { id, sx, sy, x0, y0, pan, moved, ctrl }
    const touches = new Map();
    let pinch = null;

    const local = (e) => {
      const r = stage.getBoundingClientRect();
      return [e.clientX - r.left, e.clientY - r.top];
    };
    const onCanvas = (t) => t === canvas || t === over || t === stage || t === pins;

    stage.addEventListener("pointerdown", (e) => {
      if (!model || !onCanvas(e.target)) return;
      stage.focus({ preventScroll: true });
      if (e.pointerType === "touch") {
        touches.set(e.pointerId, local(e));
        if (touches.size === 2) {
          const [a, b] = [...touches.values()];
          pinch = { d: Math.hypot(a[0] - b[0], a[1] - b[1]), m: [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2], v: view };
          press = null;
          return;
        }
      }
      if (e.button !== 0 && e.button !== 1) return;
      const [sx, sy] = local(e);
      press = { id: e.pointerId, sx, sy, x0: view.x, y0: view.y, pan: e.button === 1 || spaceDown, moved: false, ctrl: e.ctrlKey || e.metaKey };
      stage.setPointerCapture(e.pointerId);
      if (press.pan) stage.classList.add("dv-panning");
      e.preventDefault();
    });

    let hoverRaf = 0, hoverAt = null;
    stage.addEventListener("pointermove", (e) => {
      if (!model) return;
      const [sx, sy] = local(e);
      if (e.pointerType === "touch" && touches.has(e.pointerId)) {
        touches.set(e.pointerId, [sx, sy]);
        if (pinch && touches.size === 2) {
          const [a, b] = [...touches.values()];
          const d = Math.hypot(a[0] - b[0], a[1] - b[1]);
          const m = [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2];
          const v = Z.zoomAt(pinch.v, pinch.v.z * (d / (pinch.d || 1)), pinch.m[0], pinch.m[1]);
          setView({ z: v.z, x: v.x + m[0] - pinch.m[0], y: v.y + m[1] - pinch.m[1] }, true);
          return;
        }
      }
      if (press && e.pointerId === press.id) {
        const dx = sx - press.sx, dy = sy - press.sy;
        if (!press.moved && Math.hypot(dx, dy) > 4) {
          press.moved = true;
          press.pan = true;
          stage.classList.add("dv-panning");
          setHover(null);
        }
        if (press.moved) setView({ z: view.z, x: press.x0 + dx, y: press.y0 + dy }, true);
        return;
      }
      if (commentMode || !onCanvas(e.target)) return;
      if (altDown !== e.altKey) { altDown = e.altKey; reoverlay(); }
      hoverAt = { sx, sy, deep: e.ctrlKey || e.metaKey };
      if (!hoverRaf) hoverRaf = requestAnimationFrame(() => {
        hoverRaf = 0;
        if (!hoverAt || !model) return;
        const [px, py] = toPage(hoverAt.sx, hoverAt.sy);
        setHover(titleAt(hoverAt.sx, hoverAt.sy) || D.pick(model, hitPath(px, py), selected, hoverAt.deep));
      });
    });

    const endPress = (e) => {
      if (e.pointerType === "touch") {
        touches.delete(e.pointerId);
        if (touches.size < 2) pinch = null;
      }
      if (!press || e.pointerId !== press.id) return;
      const p = press;
      press = null;
      stage.classList.remove("dv-panning");
      if (p.moved || p.pan || e.type === "pointercancel") return;
      const [px, py] = toPage(p.sx, p.sy);
      if (commentMode) { startComposer(px, py); return; }
      select(titleAt(p.sx, p.sy) || D.pick(model, hitPath(px, py), selected, p.ctrl));
    };
    stage.addEventListener("pointerup", endPress);
    stage.addEventListener("pointercancel", endPress);
    stage.addEventListener("pointerleave", () => { hoverAt = null; if (!press) setHover(null); });

    // Comment mode's cursor: a speech bubble drawn by the page at the pointer. Crew's browser (WebView2 in WinUI)
    // shows only the system's own cursors, so a CSS image cursor came out as the plain arrow there.
    const bubble = doc.createElement("div");
    bubble.className = "dv-bubble";
    bubble.setAttribute("aria-hidden", "true");
    bubble.hidden = true;
    stage.appendChild(bubble);
    const moveBubble = (e) => {
      const r = stage.getBoundingClientRect();
      const onPin = e.target.closest && e.target.closest(".dv-pin, .dv-pop");
      bubble.hidden = !commentMode || !!onPin || e.pointerType === "touch";
      if (!bubble.hidden) bubble.style.transform = `translate(${e.clientX - r.left - 2}px,${e.clientY - r.top - 24}px)`;
    };
    stage.addEventListener("pointermove", moveBubble);
    stage.addEventListener("pointerover", moveBubble);
    stage.addEventListener("pointerleave", () => { bubble.hidden = true; });

    stage.addEventListener("dblclick", (e) => {
      if (!model || commentMode || !onCanvas(e.target)) return;
      const [sx, sy] = local(e);
      if (titleAt(sx, sy)) { zoomToSelection(); return; }
      const [px, py] = toPage(sx, sy);
      select(D.enter(model, hitPath(px, py), selected));
    });

    stage.addEventListener("wheel", (e) => {
      if (!model) return;
      e.preventDefault();
      const [sx, sy] = local(e);
      const k = e.deltaMode === 1 ? 16 : e.deltaMode === 2 ? Hh : 1;
      moved = true;
      if (e.ctrlKey || e.metaKey) zoomTo(view.z * Math.exp(-e.deltaY * k * 0.0025), sx, sy);
      else {
        const dx = e.shiftKey && !e.deltaX ? e.deltaY : e.deltaX;
        const dy = e.shiftKey && !e.deltaX ? 0 : e.deltaY;
        setView({ z: view.z, x: view.x - dx * k, y: view.y - dy * k });
      }
    }, { passive: false });

    const typing = (t) => !!t && (t.isContentEditable || /^(?:INPUT|TEXTAREA|SELECT)$/.test(t.tagName || ""));

    self.addEventListener("keydown", (e) => {
      if (!model || e.defaultPrevented) return;
      if (player && player.on) { if (player.key(e)) e.preventDefault(); return; }
      if (e.key === "Alt") { e.preventDefault(); if (!altDown) { altDown = true; reoverlay(); } return; }
      if (typing(e.target)) return;
      const k = e.key;
      if (e.ctrlKey || e.metaKey) {
        if (k === "0") { e.preventDefault(); zoomTo(1); }
        else if (k === "=" || k === "+") { e.preventDefault(); zoomTo(Z.step(view.z, 1)); }
        else if (k === "-" || k === "_") { e.preventDefault(); zoomTo(Z.step(view.z, -1)); }
        else if (e.shiftKey && /^c$/i.test(k) && selected) {
          e.preventDefault();
          copyExport(model.nodes.get(selected), "png2").catch((err) => toast(err && err.message ? err.message : "That didn't work.", true));
        }
        return;
      }
      if (e.altKey) return;
      if (e.shiftKey && e.code === "Digit1") { e.preventDefault(); fitAll(); return; }
      if (e.shiftKey && e.code === "Digit2") { e.preventDefault(); zoomToSelection(); return; }
      if (e.shiftKey && e.code === "Digit0") { e.preventDefault(); zoomTo(1); return; }
      if (k === "+" || k === "=") { e.preventDefault(); zoomTo(Z.step(view.z, 1)); return; }
      if (k === "-" || k === "_") { e.preventDefault(); zoomTo(Z.step(view.z, -1)); return; }
      if (/^c$/i.test(k) && !e.shiftKey) { e.preventDefault(); setCommentMode(!commentMode); return; }
      if (k === " ") { e.preventDefault(); if (!spaceDown) { spaceDown = true; stage.classList.add("dv-pan"); } return; }
      if (k === "Escape") {
        e.preventDefault();
        if (composer) cancelComposer();
        else if (card) closeCard();
        else if (commentMode) setCommentMode(false);
        else if (selected) select(D.parentOf(model, selected));
        return;
      }
      if (k === "Enter" && selected) {
        e.preventDefault();
        const n = model.nodes.get(selected);
        if (e.shiftKey) select(D.parentOf(model, selected));
        else if (n && n.children && n.children.length) select(n.children[n.children.length - 1]);
        return;
      }
      if (k === "Tab" && selected) {
        e.preventDefault();
        const parent = model.nodes.get(D.parentOf(model, selected));
        const sibs = parent ? parent.children : page().children;
        const i = sibs.indexOf(selected);
        // Tab goes down the layers list (towards the back), as in the design tools.
        select(sibs[(i + (e.shiftKey ? 1 : -1) + sibs.length) % sibs.length], { reveal: true });
        return;
      }
      const step = e.shiftKey ? 200 : 40;
      const pan = { ArrowLeft: [step, 0], ArrowRight: [-step, 0], ArrowUp: [0, step], ArrowDown: [0, -step] }[k];
      if (pan) { e.preventDefault(); setView({ z: view.z, x: view.x + pan[0], y: view.y + pan[1] }, true); }
    });
    self.addEventListener("keyup", (e) => {
      if (player && player.on) player.keyUp(e);
      if (e.key === "Alt") { altDown = false; reoverlay(); }
      if (e.key === " ") { spaceDown = false; stage.classList.remove("dv-pan"); }
    });
    self.addEventListener("blur", () => { altDown = false; spaceDown = false; stage.classList.remove("dv-pan"); reoverlay(); });

    // The first fit waits for the stage's real size; until the view is moved by hand, a new size fits again.
    new ResizeObserver(() => {
      const was = [W, Hh];
      resize();
      if (model && !moved && (was[0] !== W || was[1] !== Hh)) fitAll();
    }).observe(stage);
    resize();

    // ---------------------------------------------------------------- fonts

    async function loadFonts() {
      const seen = new Map(); // family → CSS styles used
      const note = (st) => {
        if (!st || !st.family) return;
        const { weight, italic } = D.weightOf(st.styleName, st.weight);
        if (!seen.has(st.family)) seen.set(st.family, new Set());
        seen.get(st.family).add(`${italic ? "italic " : ""}${weight}`);
      };
      for (const n of [...model.nodes.values(), ...(model.extra ? model.extra.values() : [])]) {
        if (!n.text) continue;
        note(n.text.style);
        for (const r of n.text.runs || []) note({ ...n.text.style, ...r.style });
      }
      for (const s of model.styles || []) note(s.text);
      const missing = new Set();
      const loads = [doc.fonts.load('400 16px "Inter"').catch(() => {})];
      for (const [family, styles] of seen) {
        if (/^inter$/i.test(family)) {
          for (const s of styles) loads.push(doc.fonts.load(`${s} 16px "Inter"`).catch(() => {}));
          continue;
        }
        if (!fontInstalled(family)) missing.add(family);
      }
      await Promise.all(loads);
      missingFonts = missing;
      fontsVersion++;
      metricsCache.clear();
    }

    /** A local font is there when text in it measures differently from the generic fallbacks. */
    function fontInstalled(family) {
      const c = measureCtx;
      if ("letterSpacing" in c) c.letterSpacing = "0px";
      const sample = "mmmmmmmmmmlli1WQ@#&";
      const fam = `"${String(family).replace(/["\\]/g, "")}"`;
      for (const base of ["monospace", "serif", "sans-serif"]) {
        c.font = `72px ${base}`;
        const a = c.measureText(sample).width;
        c.font = `72px ${fam}, ${base}`;
        if (Math.abs(c.measureText(sample).width - a) > 0.5) return true;
      }
      return false;
    }

    // ---------------------------------------------------------------- loading

    function timing(text) {
      if (H() && typeof H().timing === "function") H().timing(text);
    }
    function toast(text, error) {
      if (H()) H().toast(text, error);
    }

    let loading = null;
    function showLoading(on) {
      if (on && !loading) {
        loading = doc.createElement("div");
        loading.className = "dv-loading";
        loading.textContent = "Opening…";
        stage.appendChild(loading);
      } else if (!on && loading) { loading.remove(); loading = null; }
    }

    async function apply(next, key, keep) {
      const t0 = performance.now();
      const was = pageId;
      if (keep) savedOver(next.comments);
      else written = [];
      model = next;
      loadedKey = key;
      cache.clear();
      clearImages();
      await loadFonts();
      const keepPage = keep && model.pages.some((p) => p.id === was);
      if (!keepPage) {
        views.clear();
        selected = null;
        expanded.clear();
        firstDraw = true;
      } else if (selected && !model.nodes.has(selected)) selected = null;
      hover = null;
      for (const id of [...expanded]) if (!model.nodes.has(id)) expanded.delete(id);
      const want = keepPage ? was : model.currentPage || (model.pages.find((p) => !p.divider) || model.pages[0] || {}).id;
      buildPages();
      buildAssets();
      pageId = null;
      if (composer && composer.anchor != null && !model.nodes.has(String(composer.anchor))) composer.anchor = null;
      showPage(want);
      renderInspect();
      renderComments();
      if (player) { if (keepPage) player.changed(); else player.stop(); }
      timing(`design open ${file ? file.name : ""}: ${Math.round(performance.now() - t0)} ms, ${model.pages.length} pages, ${model.nodes.size} layers`);
    }

    let token = 0;
    /**
     * The same file, read again: comments written here that it no longer has were saved over (FigCraft saving the copy
     * it had before them). Said once, then forgotten.
     */
    function savedOver(threads) {
      const gone = D.missingComments(written, threads);
      if (!gone.length) return;
      written = written.filter((w) => !gone.includes(w));
      const n = gone.length === 1 ? "1 comment" : `${gone.length} comments`;
      toast(opts.savedOverBy ? `${opts.savedOverBy} saved over ${n}` : `${n} written here aren't in the file any more`, true);
    }

    async function show(f, info) {
      file = f;
      const mine = ++token;
      if (!model) showLoading(true);
      try {
        const bytes = new Uint8Array(await H().bytes({ fresh: true }));
        if (mine !== token) return;
        const key = fingerprint(bytes);
        const same = !!(info && info.same) && !!model;
        if (same && key === loadedKey) {
          // The same design: only a .fig's comments file may have moved on.
          if (opts.comments && opts.comments.read) {
            const t = await opts.comments.read();
            if (t && mine === token) { savedOver(t); model.comments = t; renderComments(); }
          }
          return;
        }
        const next = await opts.load(bytes, f);
        if (mine !== token) return;
        await apply(next, key, same);
      } finally {
        if (mine === token) showLoading(false);
      }
    }

    if (H()) {
      H().onFile(show);
      H().onTheme(() => { readColors(); if (model) { cache.clear(); redraw(); renderInspect(); if (player) player.refresh(); } });
    }

    async function openUnseen(bytes) {
      model = await opts.load(Uint8Array.from(atob(bytes), (c) => c.charCodeAt(0)), null);
      clearImages();
      await loadFonts();
    }

    const PAD = 24;
    const boundsOf = (ids) => {
      const b = D.unionBounds(ids.map((id) => D.drawnBounds(model, id)));
      return b && b[2] > 0 && b[3] > 0 ? b : null;
    };
    const scaleOf = (b, side) => Math.min(2, side / (Math.max(b[2], b[3]) + 2 * PAD));

    /** These layers of a page on a canvas of their own, its longest side at most `side`; null when they show nothing. */
    async function paint(ids, p, side) {
      const b = boundsOf(ids);
      if (!b) return null;
      const s = scaleOf(b, side);
      for (const id of ids) await imagesReady(id);
      const c = doc.createElement("canvas");
      c.width = Math.max(1, Math.round((b[2] + 2 * PAD) * s));
      c.height = Math.max(1, Math.round((b[3] + 2 * PAD) * s));
      c.scale = s;
      const ctx = c.getContext("2d");
      ctx.fillStyle = p.background ? D.rgba(p.background) : "#ffffff";
      ctx.fillRect(0, 0, c.width, c.height);
      for (const id of ids) renderer.draw(ctx, model, id, [s, 0, 0, s, (PAD - b[0]) * s, (PAD - b[1]) * s], [0, 0, c.width, c.height], null);
      return c;
    }

    /**
     * One page of a design as a PNG, for Crew on the phone, with the list of them all: each page that shows something, and
     * after one too big to read as a whole, its frames one by one. n: which of the list, from 1.
     */
    async function onePage(bytes, n, side, most) {
      await openUnseen(bytes);
      const list = [];
      for (const p of model.pages) {
        const ids = p.children.filter((id) => (model.nodes.get(id) || {}).visible);
        const b = boundsOf(ids);
        if (!b) continue;
        list.push({ name: p.name || "Page", ids, p, b });
        if (scaleOf(b, side) >= 0.6 || ids.length < 2) continue;
        for (const id of ids) {
          const one = boundsOf([id]);
          if (one && Math.min(one[2], one[3]) >= 64) list.push({ name: `${p.name || "Page"} / ${model.nodes.get(id).name || "Frame"}`, ids: [id], p, b: one }); // the screens, not their labels
        }
      }
      if (!list.length) throw new Error("The design is empty: no page has a visible layer.");
      list.length = Math.min(list.length, most);
      const at = list[n - 1];
      const pages = list.map((x) => ({ name: x.name, w: Math.round(x.b[2]), h: Math.round(x.b[3]) }));
      if (!at) return { pages };
      const c = await paint(at.ids, at.p, side);
      return { pages, data: c.toDataURL("image/png") };
    }
    self.CrewDesignPage = onePage;

    /**
     * What a design looks like, for Crew to show the agent that made it: PNGs as data URLs. Each page whole; one so big
     * that it would be too small to read also frame by frame. bytes: the file, as base64. Nothing shows on this page.
     */
    async function pictures(bytes, side, most) {
      await openUnseen(bytes);
      const out = [];
      const shoot = async (name, ids, p) => {
        const c = await paint(ids, p, side);
        if (!c) return 1;
        out.push({ name, data: c.toDataURL("image/png") });
        return c.scale;
      };
      for (const p of model.pages) {
        const ids = p.children.filter((id) => (model.nodes.get(id) || {}).visible);
        if (!ids.length || out.length >= most) continue;
        const s = await shoot(p.name || "Page", ids, p);
        const area = (id) => { const b = D.bounds(model, id) || [0, 0, 0, 0]; return b[2] * b[3]; };
        const big = [...ids].sort((x, y) => area(y) - area(x)).slice(0, most - out.length); // the screens, not their labels
        if (s < 0.6 && ids.length > 1) for (const id of ids.filter((x) => big.includes(x))) await shoot(`${p.name || "Page"} / ${model.nodes.get(id).name || "Frame"}`, [id], p);
      }
      if (!out.length) throw new Error("The design is empty: no page has a visible layer.");
      return out;
    }
    self.CrewDesignPictures = pictures;

    return {
      get model() { return model; },
      get view() { return view; },
      get selected() { return selected; },
      get player() { return player; },
      play, select, fitAll, zoomTo, setView, setCommentMode, showPage, openCard,
      setAlt(on) { altDown = !!on; reoverlay(); },
      hover(id) { setHover(id); },
      pngOf: (id, s) => pngOf(model.nodes.get(id), s),
      svgOf: (id) => svgOf(model.nodes.get(id)),
    };
  }

  return { mount };
});
