// A draw.io (diagrams.net) file drawn with draw.io's own offline viewer (vendor/viewer-static.min.js): each page of the
// .drawio as an SVG on white paper (as draw.io shows it: its colours are chosen for a white page), in the picture
// viewer, with ‹ › for a file of several pages. Pages packed by draw.io (deflated, base64) are read too. Only shown: a
// diagram is changed through its text (Code, or Ask Claude).
(function () {
  "use strict";
  const PAPER = "#ffffff"; // not a theme colour: draw.io's page, which the diagram's own colours are made for
  let pages = [], at = 0, lastText = null;

  /** The file's pages: [{name, model}] (model: its mxGraphModel element). Throws when it isn't draw.io's XML. */
  function pagesOf(text) {
    const doc = mxUtils.parseXml(String(text));
    const root = doc && doc.documentElement;
    if (!root || doc.getElementsByTagName("parsererror").length) throw new Error("Its XML can't be read: check it for a tag left open.");
    if (root.nodeName === "mxGraphModel") return [{ name: "Page 1", model: root }];
    if (root.nodeName !== "mxfile") throw new Error(`It starts with <${root.nodeName}>, not <mxfile> or <mxGraphModel>.`);
    const list = Array.from(root.getElementsByTagName("diagram")).map((d, i) => {
      const model = Editor.parseDiagramNode(d);
      if (!model) throw new Error(`Page ${i + 1} (${d.getAttribute("name") || "unnamed"}) can't be read.`);
      return { name: d.getAttribute("name") || `Page ${i + 1}`, model };
    });
    if (!list.length) throw new Error("It has no pages (no <diagram> in it).");
    return list;
  }

  /** One page as an SVG's text, drawn by draw.io's Graph off screen. */
  function svgOf(model) {
    const host = document.createElement("div");
    host.style.cssText = "position:absolute;left:-20000px;top:0;width:10px;height:10px;overflow:hidden";
    document.body.appendChild(host);
    const graph = new Graph(host);
    try {
      graph.setEnabled(false);
      new mxCodec(model.ownerDocument).decode(model, graph.getModel());
      if (graph.getModel().getChildCount(graph.getModel().getRoot()) === 0) throw new Error("This page is empty.");
      return mxUtils.getXml(graph.getSvg(PAPER, 1, 16, null, null, true));
    } finally {
      graph.destroy();
      host.remove();
    }
  }

  // ‹ Page name 2/3 › in the toolbar, only for a file of several pages.
  const nav = document.createElement("span");
  nav.style.cssText = "display:none;align-items:center;gap:4px";
  nav.innerHTML = '<span class="cz-sep" aria-hidden="true"></span>'
    + '<button type="button" class="crew-btn crew-icon" data-page="-1" aria-label="Previous page" data-hint="Previous page"><span class="crew-ico" aria-hidden="true">\uE76B</span></button>'
    + '<span class="crew-count" data-page-name></span>'
    + '<button type="button" class="crew-btn crew-icon" data-page="1" aria-label="Next page" data-hint="Next page"><span class="crew-ico" aria-hidden="true">\uE76C</span></button>';
  const label = nav.querySelector("[data-page-name]");
  function showNav() {
    nav.style.display = pages.length > 1 ? "inline-flex" : "none";
    label.textContent = pages.length > 1 ? `${pages[at].name} · ${at + 1}/${pages.length}` : "";
    nav.querySelector('[data-page="-1"]').disabled = at === 0;
    nav.querySelector('[data-page="1"]').disabled = at >= pages.length - 1;
  }

  const view = CrewDiagram.mount({
    what: "diagram",
    background: () => PAPER,
    render: async (text) => {
      // The same text: the page picked stays (and a new page list keeps the place it can).
      if (text !== lastText) {
        const name = pages[at] && pages[at].name;
        pages = pagesOf(text);
        const same = pages.findIndex((p) => p.name === name);
        at = same >= 0 ? same : Math.min(at, pages.length - 1);
        lastText = text;
      }
      showNav();
      return svgOf(pages[at].model);
    },
  });
  const bar = document.querySelector(".cz .crew-bar");
  bar.insertBefore(nav, bar.querySelector(".crew-grow"));
  nav.addEventListener("click", (e) => {
    const b = e.target.closest("[data-page]");
    if (!b || b.disabled) return;
    at = Math.max(0, Math.min(pages.length - 1, at + Number(b.dataset.page)));
    view.redraw();
  });
})();
