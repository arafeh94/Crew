// The notebook viewer's logic, without the page: a Jupyter notebook (.ipynb, nbformat 4, and 3 as older files have it)
// as a list of cells and outputs ready to draw. Output text has its ANSI colour codes removed.
// Loaded by index.html (window.Ipynb) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.Ipynb = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  const text = (s) => (Array.isArray(s) ? s.join("") : s == null ? "" : String(s));

  // CSI sequences (colours, cursor moves), OSC sequences (titles, links) and the remaining two-character escapes.
  const ANSI = /\u001b\[[0-?]*[ -/]*[@-~]|\u001b\][^\u0007\u001b]*(?:\u0007|\u001b\\)|\u001b[@-Z\\-_]/g;
  function stripAnsi(s) {
    return text(s).replace(ANSI, "");
  }

  const B64 = (s) => text(s).replace(/[^A-Za-z0-9+/=]/g, "");

  // nbformat 3 kept an output's data under short keys on the output itself.
  const V3 = { png: "image/png", jpeg: "image/jpeg", svg: "image/svg+xml", html: "text/html", latex: "text/latex", markdown: "text/markdown", json: "application/json", text: "text/plain" };

  /** The richest form of a display bundle this viewer can show. */
  function pick(data) {
    const d = data || {};
    for (const mime of ["image/png", "image/jpeg", "image/gif", "image/webp"]) if (d[mime] != null) return { kind: "image", mime, data: B64(d[mime]) };
    if (d["image/svg+xml"] != null) return { kind: "svg", text: text(d["image/svg+xml"]) };
    if (d["text/html"] != null) return { kind: "html", html: text(d["text/html"]), plain: d["text/plain"] != null ? stripAnsi(d["text/plain"]) : "" };
    if (d["text/markdown"] != null) return { kind: "markdown", text: text(d["text/markdown"]) };
    if (d["text/plain"] != null) return { kind: "text", text: stripAnsi(d["text/plain"]) };
    if (d["text/latex"] != null) return { kind: "text", text: text(d["text/latex"]) };
    if (d["application/json"] != null) {
      const j = d["application/json"];
      return { kind: "text", text: typeof j === "string" ? j : JSON.stringify(j, null, 2) };
    }
    return null;
  }

  /** A cell's outputs, drawn-ready: stream / text / image / svg / html / markdown / error. Streams in a row are joined. */
  function outputs(list) {
    const out = [];
    for (const o of Array.isArray(list) ? list : []) {
      if (!o || typeof o !== "object") continue;
      const type = o.output_type;
      if (type === "stream") {
        const name = o.name || o.stream || "stdout";
        const last = out[out.length - 1];
        const t = stripAnsi(o.text);
        if (last && last.kind === "stream" && last.name === name) last.text += t;
        else out.push({ kind: "stream", name, text: t });
      } else if (type === "error" || type === "pyerr") {
        const tb = Array.isArray(o.traceback) ? o.traceback.map(stripAnsi).join("\n") : "";
        out.push({ kind: "error", ename: text(o.ename), evalue: stripAnsi(o.evalue), text: tb || `${text(o.ename)}: ${stripAnsi(o.evalue)}` });
      } else if (type === "execute_result" || type === "display_data" || type === "pyout" || type === "update_display_data") {
        let data = o.data;
        if (!data) {
          data = {};
          for (const [k, mime] of Object.entries(V3)) if (o[k] != null) data[mime] = o[k];
        }
        const p = pick(data);
        if (p) out.push(p);
      }
    }
    return out;
  }

  /** Markdown with its attachment:name images (pasted into the cell) turned into data URLs. */
  function withAttachments(src, attachments) {
    if (!attachments || typeof attachments !== "object") return src;
    let s = src;
    for (const [name, bundle] of Object.entries(attachments)) {
      const mime = bundle && Object.keys(bundle).find((m) => /^image\//.test(m));
      if (!mime) continue;
      const url = mime === "image/svg+xml"
        ? `data:image/svg+xml;charset=utf-8,${encodeURIComponent(text(bundle[mime]))}`
        : `data:${mime};base64,${B64(bundle[mime])}`;
      for (const n of new Set([name, encodeURI(name)])) s = s.split(`attachment:${n}`).join(url);
    }
    return s;
  }

  /**
   * A parsed notebook → { language, cells: [{ type: "markdown" | "code" | "raw", source, count?, outputs? }] }.
   * Throws when the JSON isn't a notebook.
   */
  function read(nb) {
    if (!nb || typeof nb !== "object" || Array.isArray(nb)) throw new Error("This file isn't a Jupyter notebook.");
    const list = Array.isArray(nb.cells) ? nb.cells
      : Array.isArray(nb.worksheets) && nb.worksheets[0] && Array.isArray(nb.worksheets[0].cells) ? nb.worksheets[0].cells : null;
    if (!list) throw new Error("This file has no notebook cells.");
    const meta = nb.metadata || {};
    const language = String((meta.language_info && meta.language_info.name) || (meta.kernelspec && meta.kernelspec.language) || "python").toLowerCase();
    const cells = [];
    for (const c of list) {
      if (!c || typeof c !== "object") continue;
      if (c.cell_type === "markdown") cells.push({ type: "markdown", source: withAttachments(text(c.source), c.attachments) });
      else if (c.cell_type === "heading") cells.push({ type: "markdown", source: `${"#".repeat(Math.min(6, Math.max(1, c.level || 1)))} ${text(c.source)}` });
      else if (c.cell_type === "code") {
        const n = c.execution_count != null ? c.execution_count : c.prompt_number;
        cells.push({ type: "code", source: text(c.source != null ? c.source : c.input), count: Number.isInteger(n) ? n : null, outputs: outputs(c.outputs) });
      } else cells.push({ type: "raw", source: text(c.source) });
    }
    return { language, cells };
  }

  /** The notebook's text → read() of it. */
  function parse(json) {
    let nb;
    try { nb = JSON.parse(String(json).replace(/^\uFEFF/, "")); } catch (e) { throw new Error(`This notebook's JSON can't be read: ${e.message}`); }
    return read(nb);
  }

  return { parse, read, outputs, pick, stripAnsi, withAttachments };
});
