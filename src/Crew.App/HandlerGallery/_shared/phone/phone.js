"use strict";
// Word documents and spreadsheets for the phone (DocumentShots.cs): read by the libraries of Crew's own viewers and laid
// out for a page as wide as a phone, which Crew then prints to a PDF. Each call answers with what the document says, or
// {error: "locked" | "empty" | "broken"}.
const paper = document.getElementById("paper");

// A page nobody sees gets its timers once a second, and mammoth waits for one hundreds of times: "right after this" goes
// by message instead.
{
  const later = window.setTimeout.bind(window), never = window.clearTimeout.bind(window);
  const waiting = new Map(), { port1, port2 } = new MessageChannel();
  let last = 0;
  port1.onmessage = (e) => { const run = waiting.get(e.data); waiting.delete(e.data); if (run) run(); };
  window.setTimeout = (run, wait, ...with_) => {
    if (typeof run !== "function" || wait > 10) return later(run, wait, ...with_);
    waiting.set(--last, () => run(...with_));
    port2.postMessage(last);
    return last;
  };
  window.clearTimeout = (id) => (id < 0 ? void waiting.delete(id) : never(id));
}

const load = (src) => new Promise((done, fail) => {
  const s = document.createElement("script");
  s.src = src;
  s.onload = done;
  s.onerror = () => fail(new Error("no " + src));
  document.head.append(s);
});

const bytesOf = (base64) => Uint8Array.from(atob(base64), (c) => c.charCodeAt(0));

function sizeOf(width, height, margin) {
  const s = document.createElement("style");
  s.textContent = `@page{size:${width}px ${height}px;margin:${margin}}`;
  document.head.append(s);
}

/** @param most The characters of text to lay out: more than the pages that are sent can hold. */
async function word(base64, most) {
  await load("../vendor/purify.min.js");
  await load("../../word/vendor/mammoth.browser.min.js");
  let html;
  try {
    html = (await mammoth.convertToHtml({ arrayBuffer: bytesOf(base64).buffer }, { includeDefaultStyleMap: true, externalFileAccess: false })).value || "";
  } catch { return { error: "broken" }; }
  html = DOMPurify.sanitize(html, { FORBID_TAGS: ["style", "form", "input", "iframe", "video", "audio", "svg"], FORBID_ATTR: ["style", "srcset"] });
  if (!html.trim()) return { error: "empty" };
  paper.className = "word";
  paper.innerHTML = html;
  let said = 0;
  for (const e of [...paper.children]) if (said > most) e.remove(); else said += e.textContent.length;
  for (const i of paper.querySelectorAll("img")) {
    // Not decode(): that waits for a frame, and a page nobody sees has none.
    if (!i.complete) await new Promise((done) => { i.onload = i.onerror = done; });
    if (i.naturalWidth > 0) continue;
    const gone = document.createElement("span");
    gone.className = "gone";
    gone.textContent = "This picture is on your PC";
    i.replaceWith(gone);
  }
  // A table with more columns than fit gets smaller, not cut.
  for (const t of paper.querySelectorAll("table")) if (t.scrollWidth > paper.clientWidth) t.style.zoom = Math.max(0.3, paper.clientWidth / t.scrollWidth);
  sizeOf(400, 620, "24px 20px");
  return { text: paper.innerText, cut: said > most };
}

/** @param most Pictures in all; every sheet has one at least. */
async function sheets(base64, most) {
  await load("../../spreadsheet/vendor/xlsx.full.min.js");
  await load("../../spreadsheet/sheet.js");
  const P = PhoneParts;
  let wb;
  try { wb = XLSX.read(bytesOf(base64), { type: "array", dense: true, cellStyles: true, sheetRows: SheetGrid.MAX_ROWS + 1, bookVBA: false }); }
  catch (err) { return { error: /password|encrypt/i.test(String(err && err.message)) ? "locked" : "broken" }; }
  const all = SheetGrid.visibleSheets(wb), shown = all.slice(0, most);
  if (!shown.length) return { error: "empty" };
  const each = Math.min(60, Math.max(1, Math.floor(most / shown.length)));
  const pen = document.createElement("canvas").getContext("2d");
  pen.font = '13px Aptos, Calibri, "Segoe UI", sans-serif';
  let left = 600000; // cells in all: a sheet can say that it's a million rows of nothing
  const text = [], made = [];
  paper.className = "sheets";
  for (const { name } of shown) {
    const ws = wb.Sheets[name];
    const maxCols = 200, across = ws["!ref"] ? Math.min(maxCols, XLSX.utils.decode_range(ws["!ref"]).e.c + 1) : 1;
    const maxRows = Math.max(20, Math.min(SheetGrid.MAX_ROWS, Math.floor(left / across)));
    const grid = SheetGrid.grid(ws, XLSX, { maxRows, maxCols });
    left -= grid.shownRows * across;
    const full = ws["!fullref"] || ws["!ref"];
    const end = full ? XLSX.utils.decode_range(full).e : null;
    text.push(name);
    for (const r of grid.rows) for (const c of r.cells) if (c.text !== "") text.push(c.text);
    const [rows, cols] = P.used(grid);
    if (!rows) {
      made.push({ name, parts: [part(empty(), 280, 80)] });
      continue;
    }
    const widths = grid.cols.slice(0, cols).map((c) => ({ given: c.width, number: 0, text: 0 }));
    for (const r of grid.rows.slice(0, 500)) for (const c of r.cells) {
      if (c.c >= cols || c.colspan > 1 || c.text === "") continue;
      const wide = Math.max(...c.text.slice(0, 400).split("\n").map((l) => pen.measureText(l).width)) + 18;
      const w = widths[c.c], kind = c.align === "left" ? "text" : "number";
      w[kind] = Math.max(w[kind], wide);
    }
    const px = widths.map((w) => Math.ceil(Math.min(P.WIDE - P.NUMBERS, Math.max(48, w.number, w.given || Math.min(240, w.text)))));
    const groups = P.columns(px);
    // As tall as each row is in the picture where it's tallest. Only the rows that can be sent are drawn to be measured.
    const heights = new Array(Math.min(rows, Math.ceil(each / groups.length) * 25 + 1)).fill(0);
    for (const g of groups.slice(0, each)) {
      const t = tableOf(grid, heights.map((_, r) => r), g, px), { box } = part(t, 0, 0);
      [...t.tBodies[0].rows].forEach((tr, r) => { heights[r] = Math.max(heights[r], tr.getBoundingClientRect().height); });
      box.remove();
    }
    const cuts = P.slices(heights), parts = [];
    const more = !!end && (end.r + 1 > grid.shownRows || end.c + 1 > maxCols), rest = more || heights.length < rows || cuts.length * groups.length > each;
    for (const s of cuts) for (const g of groups) {
      if (parts.length === each) break;
      const t = tableOf(grid, s, g, px, heights);
      const tall = P.HEAD + s.reduce((n, r) => n + heights[r], 0);
      parts.push({ ...part(t, P.NUMBERS + g.reduce((n, c) => n + px[c], 0), tall), name: parts.length ? P.nameOf(name, grid, g, s, groups.length > 1, cuts.length > 1) : name });
    }
    if (rest) {
      const last = parts[parts.length - 1], p = document.createElement("p");
      p.textContent = "The rest of this sheet is on your PC";
      last.box.append(p);
      last.h += 36;
      last.w = Math.max(last.w, 260);
    }
    made.push({ name, parts, grid: P.data(grid, px, rows, end ? [end.r + 1, end.c + 1] : [rows, cols], more) });
  }
  // Every sheet's first picture comes before the others, so the sheets aren't lost behind a big one. A picture says which sheet (from 1) it goes on with.
  const parts = [...made.map((s) => s.parts[0]), ...made.flatMap((s, i) => s.parts.slice(1).map((p) => Object.assign(p, { of: i + 1 })))];
  paper.append(...parts.map((p) => p.box));
  const [width, height] = [Math.max(...parts.map((p) => p.w)), Math.max(...parts.map((p) => p.h))].map(Math.ceil);
  for (const p of parts) { p.box.style.width = Math.ceil(p.w) + "px"; p.box.style.height = Math.ceil(p.h) + "px"; }
  // A hair taller than the tallest: a part that fills its page to the last pixel would be followed by an empty one.
  sizeOf(width, height + 2, "0");
  return {
    text: text.join("\n"),
    cut: all.length > shown.length,
    pages: parts.map((p, i) => ({ name: p.name || made[i].name, w: Math.ceil(p.w), h: Math.ceil(p.h), of: p.of })),
    grids: made.map((s) => s.grid || null),
  };
}

function part(content, w, h) {
  const box = document.createElement("div");
  box.className = "part";
  box.append(content);
  paper.append(box);
  return { box, w, h };
}

function empty() {
  const p = document.createElement("p");
  p.style.paddingTop = "30px";
  p.textContent = "This sheet is empty";
  return p;
}

function tableOf(grid, rows, cols, px, heights) {
  const t = document.createElement("table");
  t.style.width = PhoneParts.NUMBERS + cols.reduce((n, c) => n + px[c], 0) + "px";
  const add = (to, tag, text) => { const e = document.createElement(tag); if (text !== undefined) e.textContent = text; to.append(e); return e; };
  const widths = add(t, "colgroup");
  for (const w of [PhoneParts.NUMBERS, ...cols.map((c) => px[c])]) add(widths, "col").style.width = w + "px";
  const head = add(add(t, "thead"), "tr");
  add(head, "th", "");
  for (const c of cols) add(head, "th", grid.cols[c].name);
  const body = add(t, "tbody");
  for (const { r, cells } of PhoneParts.layout(grid, rows, cols)) {
    const tr = add(body, "tr");
    if (heights) tr.style.height = heights[r] + "px";
    add(tr, "th", r + 1);
    for (const { cell, colspan, rowspan } of cells) {
      const td = add(tr, "td");
      if (colspan > 1) td.colSpan = colspan;
      if (rowspan > 1) td.rowSpan = rowspan;
      if (!cell) continue;
      td.className = PhoneParts.markOf(cell);
      add(td, "div", cell.text.slice(0, 2000));
    }
  }
  return t;
}
