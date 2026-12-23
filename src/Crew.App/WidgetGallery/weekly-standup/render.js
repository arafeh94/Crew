// Weekly Standup's shapes (layout.js) drawn three ways: SVG for the widget, PowerPoint shapes (pptxgenjs) and PDF
// (jsPDF) for the export. Loaded by index.html (window.StandupRender) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./layout.js"));
  else root.StandupRender = make(root.StandupLayout);
})(typeof self !== "undefined" ? self : this, function (L) {
  const esc = s => String(s).replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);
  const ASCENT = 0.8; // where the first baseline sits under a text's top, as a share of its size

  /** The icon strokes as line segments ([x1, y1, x2, y2]) and rings ([cx, cy, r]). */
  function iconParts(kind, cx, cy, k) {
    if (kind === "check") return { segs: [[cx - 6 * k, cy, cx - 1.5 * k, cy + 4.5 * k], [cx - 1.5 * k, cy + 4.5 * k, cx + 6.5 * k, cy - 4.5 * k]], rings: [] };
    if (kind === "arrow") return { segs: [[cx - 6 * k, cy, cx + 6 * k, cy], [cx + 1 * k, cy - 5 * k, cx + 6 * k, cy], [cx + 1 * k, cy + 5 * k, cx + 6 * k, cy]], rings: [] };
    if (kind === "block") return { segs: [[cx - 4.9 * k, cy + 4.9 * k, cx + 4.9 * k, cy - 4.9 * k]], rings: [[cx, cy, 7 * k]] };
    return { segs: [], rings: [] };
  }

  // ---------------------------------------------------------------- SVG

  /** One slide as an SVG string. */
  function svg(items, o = {}) {
    const p = [];
    for (const it of items) {
      if (it.t === "rect") {
        const s = it.stroke ? ` stroke="${it.stroke}" stroke-width="1"` : "";
        p.push(`<rect x="${n(it.x)}" y="${n(it.y)}" width="${n(it.w)}" height="${n(it.h)}" rx="${n(it.r || 0)}" fill="${it.fill || "none"}"${s}/>`);
      } else if (it.t === "circle") {
        const s = it.stroke ? ` stroke="${it.stroke}" stroke-width="${n(it.sw)}"` : "";
        p.push(`<circle cx="${n(it.cx)}" cy="${n(it.cy)}" r="${n(it.r)}" fill="${it.fill || "none"}"${s}/>`);
      } else if (it.t === "icon") {
        const { segs, rings } = iconParts(it.kind, it.cx, it.cy, it.k);
        const w = n(2.4 * it.k);
        const d = segs.map(s => `M${n(s[0])} ${n(s[1])}L${n(s[2])} ${n(s[3])}`).join("");
        if (d) p.push(`<path d="${d}" fill="none" stroke="${it.color}" stroke-width="${w}" stroke-linecap="round" stroke-linejoin="round"/>`);
        for (const r of rings) p.push(`<circle cx="${n(r[0])}" cy="${n(r[1])}" r="${n(r[2])}" fill="none" stroke="${it.color}" stroke-width="${w}"/>`);
      } else if (it.t === "text") {
        const lines = it.lines.map((l, i) => `<tspan x="${n(it.x)}" y="${n(it.y + it.size * ASCENT + i * it.lh)}">${esc(l)}</tspan>`).join("");
        p.push(`<text font-family="${L.FONT}, sans-serif" font-size="${n(it.size)}" font-weight="${it.weight}" fill="${it.color}" xml:space="preserve">${lines}</text>`);
      } else if (it.t === "hit" && o.hits) {
        p.push(`<rect class="hit hit-${it.kind}" data-kind="${it.kind}" data-section="${it.section || ""}" data-index="${it.index}" x="${n(it.x)}" y="${n(it.y)}" width="${n(it.w)}" height="${n(it.h)}" rx="8" fill="transparent"/>`);
      }
    }
    return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${L.WIDTH} ${L.HEIGHT}" preserveAspectRatio="xMidYMid meet">${p.join("")}</svg>`;
  }
  const n = v => Math.round(v * 10) / 10;

  // ---------------------------------------------------------------- PowerPoint

  const IN = 13.333 / 1600;   // inches per unit (LAYOUT_WIDE is 13.333 x 7.5 in)
  const PT = IN * 72;         // points per unit
  const hex = c => String(c || "#000000").replace("#", "").toUpperCase();

  /** Adds one slide's shapes to a pptxgenjs slide. */
  function pptxSlide(pres, slide, items) {
    const S = pres.ShapeType || pres.shapes;
    const seg = (x1, y1, x2, y2, color, w) => slide.addShape(S.line, {
      x: Math.min(x1, x2) * IN, y: Math.min(y1, y2) * IN, w: Math.max(0.001, Math.abs(x2 - x1) * IN), h: Math.max(0.001, Math.abs(y2 - y1) * IN),
      flipH: (x2 < x1) !== (y2 < y1) ? true : false, line: { color: hex(color), width: w * PT, cap: "round" },
    });
    for (const it of items) {
      if (it.t === "rect") {
        if (!it.fill && !it.stroke) continue;
        const r = Math.min(it.r || 0, it.w / 2, it.h / 2);
        slide.addShape(r > 0.5 ? S.roundRect : S.rect, {
          x: it.x * IN, y: it.y * IN, w: Math.max(0.001, it.w * IN), h: Math.max(0.001, it.h * IN),
          fill: it.fill && it.fill !== "none" ? { color: hex(it.fill) } : { type: "none" },
          line: it.stroke ? { color: hex(it.stroke), width: 0.75 } : { type: "none" },
          rectRadius: r > 0.5 ? r * IN : undefined,
        });
      } else if (it.t === "circle") {
        slide.addShape(S.ellipse, {
          x: (it.cx - it.r) * IN, y: (it.cy - it.r) * IN, w: 2 * it.r * IN, h: 2 * it.r * IN,
          fill: it.fill && it.fill !== "none" ? { color: hex(it.fill) } : { type: "none" },
          line: it.stroke ? { color: hex(it.stroke), width: it.sw * PT } : { type: "none" },
        });
      } else if (it.t === "icon") {
        const { segs, rings } = iconParts(it.kind, it.cx, it.cy, it.k);
        for (const s of segs) seg(s[0], s[1], s[2], s[3], it.color, 2.4 * it.k);
        for (const r of rings) slide.addShape(S.ellipse, { x: (r[0] - r[2]) * IN, y: (r[1] - r[2]) * IN, w: 2 * r[2] * IN, h: 2 * r[2] * IN, fill: { type: "none" }, line: { color: hex(it.color), width: 2.4 * it.k * PT } });
      } else if (it.t === "text") {
        // Our own line breaks, no wrapping by PowerPoint, so lines match the widget's.
        const runs = it.lines.map((l, i) => ({ text: l, options: { breakLine: i < it.lines.length - 1 } }));
        // Room to spare on the side the text grows to, in case PowerPoint's font runs a little wider.
        const top = it.y - (it.lh - it.size) / 2, slack = it.size * 2;
        const x = it.align === "center" ? it.x - slack / 2 : it.align === "right" ? it.x - slack : it.x;
        slide.addText(runs, {
          x: x * IN, y: top * IN, w: (it.w + slack) * IN, h: it.lines.length * it.lh * IN,
          fontFace: L.FONT, fontSize: Math.max(1, it.size * PT), bold: it.weight >= 600, color: hex(it.color),
          align: it.align === "center" ? "center" : it.align === "right" ? "right" : "left",
          valign: "top", margin: 0, lineSpacing: it.lh * PT, wrap: false, fit: "none",
        });
      }
    }
  }

  // ---------------------------------------------------------------- PDF

  // jsPDF's own fonts cover Windows-1252 only: other characters become their nearest plain ones, or "?".
  const pdfText = s => String(s).replace(/[−‒]/g, "-").replace(/[“”]/g, '"').replace(/[‘’]/g, "'")
    .replace(/[^\x00-\xFF–—•…€·]/g, "?");

  /** A measure function for layout.js that uses jsPDF's Helvetica metrics, so the PDF's lines fit. */
  function pdfMeasure(doc) {
    return (s, size, weight) => {
      doc.setFont("helvetica", weight >= 600 ? "bold" : "normal");
      return doc.getStringUnitWidth(pdfText(s)) * size;
    };
  }

  /** Draws one slide's shapes on the PDF's current page (units are slide units). */
  function pdfSlide(doc, items) {
    for (const it of items) {
      if (it.t === "rect") {
        const has = it.fill && it.fill !== "none";
        if (has) doc.setFillColor(it.fill);
        if (it.stroke) { doc.setDrawColor(it.stroke); doc.setLineWidth(1); }
        const style = has && it.stroke ? "FD" : has ? "F" : "S";
        if (!has && !it.stroke) continue;
        const r = Math.min(it.r || 0, it.w / 2, it.h / 2);
        if (r > 0.5) doc.roundedRect(it.x, it.y, it.w, it.h, r, r, style); else doc.rect(it.x, it.y, it.w, it.h, style);
      } else if (it.t === "circle") {
        const has = it.fill && it.fill !== "none";
        if (has) doc.setFillColor(it.fill);
        if (it.stroke) { doc.setDrawColor(it.stroke); doc.setLineWidth(it.sw); }
        doc.circle(it.cx, it.cy, it.r, has && it.stroke ? "FD" : has ? "F" : "S");
      } else if (it.t === "icon") {
        const { segs, rings } = iconParts(it.kind, it.cx, it.cy, it.k);
        doc.setDrawColor(it.color); doc.setLineWidth(2.4 * it.k); doc.setLineCap("round");
        for (const s of segs) doc.line(s[0], s[1], s[2], s[3]);
        for (const r of rings) doc.circle(r[0], r[1], r[2], "S");
      } else if (it.t === "text") {
        doc.setFont("helvetica", it.weight >= 600 ? "bold" : "normal");
        doc.setFontSize(it.size);
        doc.setTextColor(it.color);
        it.lines.forEach((l, i) => doc.text(pdfText(l), it.x, it.y + it.size * ASCENT + i * it.lh, { baseline: "alphabetic" }));
      }
    }
  }

  return { svg, pptxSlide, pdfSlide, pdfMeasure, pdfText, iconParts };
});
