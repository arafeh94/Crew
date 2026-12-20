// The spreadsheet viewer's logic, without the page: column letters and a sheet (SheetJS) as rows of display cells,
// with merged cells and the row limit. Loaded by index.html (window.SheetGrid) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.SheetGrid = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  const MAX_ROWS = 5000;
  const MAX_COLS = 1000;

  /** 0 → A, 25 → Z, 26 → AA, 701 → ZZ, 702 → AAA. */
  function colName(i) {
    let n = Math.floor(i) + 1, s = "";
    while (n > 0) {
      const m = (n - 1) % 26;
      s = String.fromCharCode(65 + m) + s;
      n = Math.floor((n - 1) / 26);
    }
    return s;
  }

  /** "left" | "right" | "center" for a SheetJS cell type. */
  function alignOf(cell) {
    if (!cell) return "left";
    if (cell.t === "n" || cell.t === "d") return "right";
    if (cell.t === "b" || cell.t === "e") return "center";
    return "left";
  }

  /**
   * A worksheet as what the page draws, from A1 to the sheet's last used cell:
   * { cols: [{name, width}], rows: [{n, cells: [{text, align, kind, colspan, rowspan}] }], totalRows, totalCols, shownRows }.
   * Cells hidden under a merge are left out of their row; the merge's first cell carries colspan / rowspan.
   */
  function grid(ws, XLSX, opts) {
    const o = opts || {};
    const maxRows = o.maxRows || MAX_ROWS, maxCols = o.maxCols || MAX_COLS;
    const ref = ws && ws["!ref"];
    if (!ref) return { cols: [], rows: [], totalRows: 0, totalCols: 0, shownRows: 0 };
    const range = XLSX.utils.decode_range(ref);
    const totalRows = range.e.r + 1, totalCols = range.e.c + 1;
    const nRows = Math.min(totalRows, maxRows), nCols = Math.min(totalCols, maxCols);
    const dense = ws["!data"];
    const at = (r, c) => (dense ? (dense[r] && dense[r][c]) : ws[XLSX.utils.encode_cell({ r, c })]);

    const spans = new Map(), hidden = new Set();
    for (const m of ws["!merges"] || []) {
      if (m.s.r >= nRows || m.s.c >= nCols) continue;
      const er = Math.min(m.e.r, nRows - 1), ec = Math.min(m.e.c, nCols - 1);
      spans.set(`${m.s.r},${m.s.c}`, { rowspan: er - m.s.r + 1, colspan: ec - m.s.c + 1 });
      for (let r = m.s.r; r <= er; r++) for (let c = m.s.c; c <= ec; c++) if (r !== m.s.r || c !== m.s.c) hidden.add(`${r},${c}`);
    }

    const widths = ws["!cols"] || [];
    const cols = [];
    for (let c = 0; c < nCols; c++) {
      const w = widths[c];
      const px = w && (w.wpx || (w.wch ? Math.round(w.wch * 7 + 5) : w.width ? Math.round(w.width * 7) : 0));
      cols.push({ name: colName(c), width: px && !w.hidden ? Math.max(40, Math.min(px, 480)) : 0 });
    }

    const rows = [];
    for (let r = 0; r < nRows; r++) {
      const cells = [];
      for (let c = 0; c < nCols; c++) {
        const key = `${r},${c}`;
        if (hidden.has(key)) continue;
        const cell = at(r, c);
        let text = "";
        let kind = cell ? cell.t : "";
        if (cell && cell.t !== "z") {
          try { text = XLSX.utils.format_cell(cell); } catch { text = cell.v == null ? "" : String(cell.v); }
        } else if (cell && cell.f) {
          // A formula the saving app never calculated (no cached value): show the formula itself.
          text = `=${cell.f}`;
          kind = "f";
        }
        const span = spans.get(key);
        cells.push({ text, align: kind === "f" ? "left" : alignOf(cell), kind, colspan: span ? span.colspan : 1, rowspan: span ? span.rowspan : 1, c });
      }
      rows.push({ n: r + 1, cells });
    }
    return { cols, rows, totalRows, totalCols, shownRows: nRows };
  }

  /** The workbook's visible sheets: [{name, index}] (very hidden and hidden sheets left out). */
  function visibleSheets(wb) {
    const meta = (wb.Workbook && wb.Workbook.Sheets) || [];
    return wb.SheetNames.map((name, index) => ({ name, index })).filter((s) => !(meta[s.index] && meta[s.index].Hidden));
  }

  return { colName, grid, alignOf, visibleSheets, MAX_ROWS };
});
