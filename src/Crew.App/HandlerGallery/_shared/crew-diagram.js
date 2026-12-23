// Diagrams drawn from text (Mermaid, Graphviz, draw.io): the page gives a render(text, colours) that answers an SVG's
// text, and this shows it in the picture viewer (crew-zoom.js: fit, 100 %, zoom, pan), draws it again as the Code view
// is typed in and when the theme changes, says what's wrong when it can't be drawn, and saves it as SVG or PNG. The
// viewers only show: a diagram is changed through its text (Code, or Ask Claude).
// save() is the one export of a drawing as SVG or PNG: the SQL viewer's UML saves through it too.
// Loaded by the pages (window.CrewDiagram, after crew-handler.js and crew-zoom.js) and by the node tests (the pure parts).
(function (root, make) {
  const api = make();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.CrewDiagram = api;
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  /** The longest side of a saved PNG, in pixels (a canvas larger than this fails), and its scale: twice the size. */
  const MAX_PNG = 16000, PNG_SCALE = 2;

  /** An SVG's size from its text: width/height (px, pt or no unit), else its viewBox; null if neither. */
  function svgSize(text) {
    const m = /<svg\b[^>]*>/i.exec(String(text || ""));
    if (!m) return null;
    const attr = (name) => {
      const a = new RegExp(`\\s${name}\\s*=\\s*(["'])([^"']*)\\1`, "i").exec(m[0]);
      return a ? a[2].trim() : null;
    };
    const len = (v) => {
      const n = v && /^([\d.]+)\s*(px|pt)?$/i.exec(v);
      if (!n || !(+n[1] > 0)) return null;
      return n[2] && n[2].toLowerCase() === "pt" ? +n[1] * 4 / 3 : +n[1];
    };
    const w = len(attr("width")), h = len(attr("height"));
    if (w && h) return { w, h };
    const vb = (attr("viewBox") || "").split(/[\s,]+/).map(Number);
    if (vb.length === 4 && vb[2] > 0 && vb[3] > 0) return { w: vb[2], h: vb[3] };
    return null;
  }

  /** The PNG's pixel size for an SVG of w×h: twice as large, the longest side at most MAX_PNG. */
  function pngSize(w, h) {
    const scale = Math.min(PNG_SCALE, MAX_PNG / Math.max(w, h));
    return { w: Math.max(1, Math.round(w * scale)), h: Math.max(1, Math.round(h * scale)) };
  }

  /** The SVG's text as PNG bytes, drawn on a canvas (on `background` when given; else transparent). */
  async function png(svgText, background) {
    const size = svgSize(svgText) || { w: 800, h: 600 };
    const out = pngSize(size.w, size.h);
    const url = URL.createObjectURL(new Blob([svgText], { type: "image/svg+xml" }));
    try {
      const img = new Image();
      await new Promise((ok, no) => { img.onload = ok; img.onerror = () => no(new Error("Couldn't draw the diagram.")); img.src = url; });
      const canvas = document.createElement("canvas");
      canvas.width = out.w;
      canvas.height = out.h;
      const g = canvas.getContext("2d");
      if (background) { g.fillStyle = background; g.fillRect(0, 0, out.w, out.h); }
      g.drawImage(img, 0, 0, out.w, out.h);
      const blob = await new Promise((ok) => canvas.toBlob(ok, "image/png"));
      return new Uint8Array(await blob.arrayBuffer());
    } finally {
      URL.revokeObjectURL(url);
    }
  }

  /** Saves the drawing where the user picks: kind "svg" or "png", `name` without its extension; a toast says how it went. */
  async function save(kind, name, svgText, background) {
    const H = CrewHandler;
    try {
      const bytes = kind === "png" ? await png(svgText, background) : new TextEncoder().encode(svgText);
      const r = await H.saveAs(`${name}.${kind}`, bytes);
      if (r.saved) H.toast(`Saved ${r.name}.`);
    } catch (err) {
      H.toast(err && err.message ? err.message : String(err), true);
    }
  }

  /** The theme's colours a drawing uses, from the page's --crew-* variables (with Crew's dark defaults). */
  function colours() {
    const css = getComputedStyle(document.documentElement);
    const v = (name, d) => (css.getPropertyValue(name) || "").trim() || d;
    return {
      dark: document.documentElement.classList.contains("dark") || !document.documentElement.classList.contains("light"),
      page: v("--crew-page", "#1c1c1c"),
      card: v("--crew-card", "#232323"),
      text1: v("--crew-text1", "#ededed"),
      text2: v("--crew-text2", "#a3a3a3"),
      border: v("--crew-border", "#343434"),
      accent: v("--crew-accent", "#c2410c"),
      font: "Segoe UI, system-ui, sans-serif",
      // For a layout that measures text itself (Graphviz): a font it knows the widths of, drawn as Arial on Windows.
      measured: "Helvetica,Arial,sans-serif",
    };
  }

  /**
   * Builds the page. opts: { render(text, colours, file) → Promise<string> (an SVG's text; throws with what's wrong),
   * background(colours) → the colour a PNG is drawn on (null: transparent), what: "diagram" (for the messages) }.
   */
  function mount(opts) {
    const H = CrewHandler;
    const viewer = CrewZoom.mount(null, { plain: true });
    const tools = document.createElement("span");
    tools.style.display = "contents";
    tools.innerHTML = '<span class="cz-sep" aria-hidden="true"></span>'
      + '<button type="button" class="crew-btn" data-save="svg" data-hint="Save as SVG">Save SVG</button>'
      + '<button type="button" class="crew-btn" data-save="png" data-hint="Save as PNG">Save PNG</button>';
    viewer.bar.insertBefore(tools, viewer.bar.querySelector(".crew-grow"));
    let svg = null, url = null, busy = null, again = null;
    const base = () => {
      const n = H.file && H.file.name ? H.file.name : "diagram";
      return n.replace(/\.[^.]+$/, "") || "diagram";
    };
    tools.addEventListener("click", (e) => {
      const b = e.target.closest("[data-save]");
      if (!b || !svg) return;
      const c = colours();
      save(b.dataset.save, base(), svg, b.dataset.save === "png" && opts.background ? opts.background(c) : null);
    });

    async function draw(text, keep) {
      // One drawing at a time: text typed meanwhile is drawn once this one is done (the newest only).
      if (busy) { again = { text, keep }; return; }
      busy = true;
      const started = performance.now();
      try {
        const out = await opts.render(text, colours(), H.file);
        const next = URL.createObjectURL(new Blob([out], { type: "image/svg+xml" }));
        const ok = await viewer.show(next, { size: svgSize(out), bytes: new Blob([text]).size, keep });
        if (url && url !== next) URL.revokeObjectURL(url);
        url = next;
        if (!ok) throw new Error("The drawing couldn't be shown.");
        svg = out;
        H.clearFail();
        const ms = Math.round(performance.now() - started);
        if (ms > 300) H.timing(`${opts.what || "diagram"} drawn in ${ms} ms`);
      } catch (err) {
        svg = null;
        H.fail(`This ${opts.what || "diagram"} can't be drawn.`, err && err.message ? String(err.message).slice(0, 600) : "");
      } finally {
        busy = null;
        if (again) { const a = again; again = null; draw(a.text, a.keep); }
      }
    }

    H.onFile(async (file, info) => draw(await H.text(), info.same));
    let pending = null;
    H.onText((text) => {
      if (pending == null) setTimeout(() => { const t = pending; pending = null; draw(t, true); }, 250);
      pending = text;
    });
    let themed = false;
    H.onTheme(async () => {
      if (!themed) { themed = true; return; } // the first theme comes with the file, drawn there
      if (H.file) draw(await H.text(), true);
    });
    return { redraw: async () => H.file && draw(await H.text(), true), get svg() { return svg; } };
  }

  return { mount, save, png, svgSize, pngSize, colours };
});
