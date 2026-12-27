// A sheet for the phone, without the page: which columns and rows go on one picture, what stands where in it, and the
// sheet's cells as data. Loaded by index.html (window.PhoneParts) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.PhoneParts = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  /** A picture's width and height, and the row numbers' column, in CSS pixels: 13 px letters are still read at a phone's width. */
  const WIDE = 420, TALL = 640, NUMBERS = 36, HEAD = 24;
  /** The first column stands on every picture of a wide sheet when it's no wider than this, the first row when no taller. */
  const LABEL = 150, TITLE = 80;
  const LONGEST = 2000;

  /** The sheet up to its last row and column with something in it: [rows, columns]. */
  function used(grid) {
    let rows = 0, cols = 0;
    grid.rows.forEach((r, i) => r.cells.forEach((c) => { if (c.text !== "") { rows = i + 1; cols = Math.max(cols, c.c + 1); } }));
    return [rows, cols];
  }

  /** The columns of each picture: as many as fit, one at least, the first again on all of them when it's narrow. */
  function columns(widths) {
    const room = WIDE - NUMBERS, again = widths.length > 1 && widths[0] <= LABEL;
    const groups = [];
    let now = [], wide = 0;
    widths.forEach((w, c) => {
      if (now.some((x) => x !== 0 || !groups.length) && wide + w > room) {
        groups.push(now);
        now = again ? [0] : [];
        wide = again ? widths[0] : 0;
      }
      now.push(c);
      wide += w;
    });
    if (now.length) groups.push(now);
    return groups;
  }

  /** The rows of each picture, the first again on all of them when it isn't tall. */
  function slices(heights) {
    const again = heights.length > 1 && heights[0] <= TITLE;
    const all = [];
    let now = [], tall = HEAD;
    heights.forEach((h, r) => {
      if (now.some((x) => x !== 0 || !all.length) && tall + h > TALL) {
        all.push(now);
        now = again ? [0] : [];
        tall = HEAD + (again ? heights[0] : 0);
      }
      now.push(r);
      tall += h;
    });
    if (now.length) all.push(now);
    return all;
  }

  /** What stands in a picture's rows: [{r, cells: [{cell, colspan, rowspan}]}]. A merged cell cut by its edge keeps its place, and its text only where it begins. */
  function layout(grid, rows, cols) {
    const taken = new Set();
    const spans = [];
    for (const r of grid.rows) for (const c of r.cells) if (c.colspan > 1 || c.rowspan > 1) spans.push({ r: r.n - 1, c: c.c, er: r.n - 2 + c.rowspan, ec: c.c - 1 + c.colspan, cell: c });
    return rows.map((r, i) => {
      const at = new Map(grid.rows[r].cells.map((c) => [c.c, c]));
      const cells = [];
      cols.forEach((c, k) => {
        if (taken.has(`${i},${k}`)) return;
        const m = spans.find((s) => r >= s.r && r <= s.er && c >= s.c && c <= s.ec);
        if (!m) { cells.push({ cell: at.get(c) || null, colspan: 1, rowspan: 1 }); return; }
        let across = 1, down = 1;
        while (k + across < cols.length && cols[k + across] <= m.ec) across++;
        while (i + down < rows.length && rows[i + down] <= m.er) down++;
        for (let y = 0; y < down; y++) for (let x = 0; x < across; x++) taken.add(`${i + y},${k + x}`);
        cells.push({ cell: m.r === r && m.c === c ? m.cell : null, colspan: across, rowspan: down });
      });
      return { r, cells };
    });
  }

  /** "Fees / D–F, rows 21–40": what a picture after the sheet's first one shows. */
  function nameOf(sheet, grid, cols, rows, wide, tall) {
    const own = (list, first) => (list.length > 1 && list[0] === 0 && !first ? list.slice(1) : list);
    const span = (a, b) => (a === b ? a : `${a}–${b}`);
    const c = own(cols, cols[1] === 1), r = own(rows, rows[1] === 1);
    const says = [];
    if (wide) says.push(span(grid.cols[c[0]].name, grid.cols[c[c.length - 1]].name));
    if (tall) says.push((r.length > 1 ? "rows " : "row ") + span(r[0] + 1, r[r.length - 1] + 1));
    return `${sheet} / ${says.join(", ")}`;
  }

  /** "r", "c", "e" (an error), "f" (a formula nobody calculated), or "". */
  const markOf = (cell) => (cell.kind === "e" ? "e" : cell.kind === "f" ? "f" : cell.align === "right" ? "r" : cell.align === "center" ? "c" : "");

  /** The cells as docs/phone-protocol.md has them; empty ones are left out. */
  function data(grid, widths, rows, totals, cut) {
    return {
      cols: widths.map((w, c) => ({ name: grid.cols[c].name, w: Math.round(w) })),
      rows: grid.rows.slice(0, rows).map((r) => ({
        n: r.n,
        cells: r.cells.filter((c) => c.c < widths.length && (c.text !== "" || c.colspan > 1 || c.rowspan > 1)).map((c) => {
          const text = c.text.length > LONGEST ? c.text.slice(0, LONGEST - 1) + "…" : c.text;
          const cell = [c.c, text, markOf(c), c.colspan, c.rowspan];
          while (cell.length > 2 && (cell[cell.length - 1] === 1 || cell[cell.length - 1] === "")) cell.pop();
          return cell;
        }),
      })).filter((r) => r.cells.length),
      rowCount: totals[0], colCount: totals[1], ...(cut ? { cut: true } : {}),
    };
  }

  return { WIDE, TALL, NUMBERS, HEAD, used, columns, slices, layout, nameOf, markOf, data };
});
