// The SQL package's diagram of a database: each table a box with its columns (key first marked), each foreign key a
// line from its column to the column it points at. Tables that link are laid out together, in columns by how far they
// are from the most linked one, so a line mostly runs left to right; tables with no links fill a grid after them.
// Plain logic, no DOM: the page draws the boxes and lines it returns (tested with `node --test tests/handlers`).
(function (root, make) {
  const api = make();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.CrewSqlUml = api;
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  const HEAD = 34;     // a box's title row
  const ROW = 22;      // a column's row
  const PAD = 8;       // under the last row
  const MAX_ROWS = 24; // columns shown in a box; the rest say "… n more"
  const GAP_X = 96;    // between columns of boxes (room for the lines)
  const GAP_Y = 36;
  const CHAR = 7.2;    // a character's width at the diagram's 12px

  const low = (s) => String(s).toLowerCase();

  /** A table's columns as {name, type, key, nullable}, from its detail or its plain column names. */
  function columnsOf(t) {
    if (Array.isArray(t.detail) && t.detail.length) return t.detail.map((c) => ({ name: c.name, type: c.type || "", key: !!c.key, nullable: c.nullable !== false }));
    return (t.columns || []).map((c) => ({ name: c, type: "", key: false, nullable: true }));
  }

  /** A box's size for a table: wide enough for its name and its longest column with its type. */
  function sizeOf(t, cols) {
    const shown = cols.slice(0, MAX_ROWS);
    const longest = shown.reduce((m, c) => Math.max(m, c.name.length + (c.type ? c.type.length + 2 : 0)), 0);
    const w = Math.round(Math.min(360, Math.max(170, longest * CHAR + 56, String(t.name).length * (CHAR + 1) + 48)));
    const rows = shown.length + (cols.length > MAX_ROWS ? 1 : 0);
    return { w, h: HEAD + rows * ROW + PAD };
  }

  /** The row (0-based) a column is drawn on in its box, or -1 (not shown: past MAX_ROWS). */
  function rowOf(box, column) {
    const i = box.cols.findIndex((c) => low(c.name) === low(column));
    return i >= 0 && i < MAX_ROWS ? i : -1;
  }

  /**
   * The boxes and lines for a database's tables and foreign keys: {boxes: [{name, schema, view, cols, more, x, y, w,
   * h}], edges: [{from, column, to, refColumn}] (box indexes), width, height}. `only`: the table names to draw (a
   * filter); null for all.
   */
  function layout(tables, keys, only) {
    const wanted = only ? new Set([...only].map(low)) : null;
    const boxes = [];
    const byName = new Map();
    for (const t of tables || []) {
      if (wanted && !wanted.has(low(t.name))) continue;
      if (byName.has(low(t.name))) continue; // the same name in two schemas: the first
      const cols = columnsOf(t).sort((a, b) => (b.key - a.key));
      const { w, h } = sizeOf(t, cols);
      byName.set(low(t.name), boxes.length);
      boxes.push({ name: t.name, schema: t.schema || "", view: !!t.view, cols, more: Math.max(0, cols.length - MAX_ROWS), x: 0, y: 0, w, h });
    }
    const edges = [];
    const seen = new Set();
    for (const k of keys || []) {
      const from = byName.get(low(k.table));
      const to = byName.get(low(k.refTable));
      if (from === undefined || to === undefined) continue;
      const id = `${from}.${low(k.column)}>${to}.${low(k.refColumn)}`;
      if (seen.has(id)) continue;
      seen.add(id);
      edges.push({ from, column: k.column, to, refColumn: k.refColumn });
    }
    const near = boxes.map(() => new Set());
    for (const e of edges) if (e.from !== e.to) { near[e.from].add(e.to); near[e.to].add(e.from); }

    // The groups of tables that link, the biggest first; each in columns by distance from its most linked table.
    const group = new Array(boxes.length).fill(-1);
    const groups = [];
    for (let i = 0; i < boxes.length; i++) {
      if (group[i] >= 0 || near[i].size === 0) continue;
      const members = [];
      const stack = [i];
      group[i] = groups.length;
      while (stack.length) {
        const n = stack.pop();
        members.push(n);
        for (const m of near[n]) if (group[m] < 0) { group[m] = groups.length; stack.push(m); }
      }
      groups.push(members);
    }
    groups.sort((a, b) => b.length - a.length);

    let y0 = 0;
    let width = 0;
    const SHELF = 2600; // groups side by side until this wide, then a new shelf below
    let shelfX = 0, shelfH = 0;
    for (const members of groups) {
      const root = members.reduce((best, n) => (near[n].size > near[best].size || (near[n].size === near[best].size && n < best) ? n : best), members[0]);
      const level = new Map([[root, 0]]);
      const order = [root];
      for (let k = 0; k < order.length; k++) {
        const n = order[k];
        for (const m of [...near[n]].sort((a, b) => near[b].size - near[a].size || a - b)) {
          if (!level.has(m)) { level.set(m, level.get(n) + 1); order.push(m); }
        }
      }
      const columns = [];
      for (const n of order) (columns[level.get(n)] ||= []).push(n);
      // Each column in the order of the boxes they link to in the column before (fewer crossing lines).
      for (let c = 1; c < columns.length; c++) {
        const pos = new Map(columns[c - 1].map((n, i) => [n, i]));
        const bary = (n) => {
          const ps = [...near[n]].filter((m) => pos.has(m)).map((m) => pos.get(m));
          return ps.length ? ps.reduce((a, b) => a + b, 0) / ps.length : 1e9;
        };
        columns[c].sort((a, b) => bary(a) - bary(b) || a - b);
      }
      // Very tall columns wrap into two, so a star (one table many link to) isn't one long line of boxes.
      const placed = [];
      for (const col of columns) {
        let h = 0;
        let part = [];
        for (const n of col) {
          if (part.length && h + boxes[n].h > 1800) { placed.push(part); part = []; h = 0; }
          part.push(n);
          h += boxes[n].h + GAP_Y;
        }
        if (part.length) placed.push(part);
      }
      const gw = placed.reduce((s, col) => s + Math.max(...col.map((n) => boxes[n].w)) + GAP_X, -GAP_X);
      const gh = Math.max(...placed.map((col) => col.reduce((s, n) => s + boxes[n].h + GAP_Y, -GAP_Y)));
      if (shelfX > 0 && shelfX + gw > SHELF) { y0 += shelfH + GAP_Y * 3; shelfX = 0; shelfH = 0; }
      let x = shelfX;
      for (const col of placed) {
        const cw = Math.max(...col.map((n) => boxes[n].w));
        const ch = col.reduce((s, n) => s + boxes[n].h + GAP_Y, -GAP_Y);
        let y = y0 + Math.round((gh - ch) / 2);
        for (const n of col) { boxes[n].x = x; boxes[n].y = y; y += boxes[n].h + GAP_Y; }
        x += cw + GAP_X;
      }
      shelfX += gw + GAP_X * 2;
      shelfH = Math.max(shelfH, gh);
      width = Math.max(width, shelfX - GAP_X * 2);
    }
    if (groups.length) y0 += shelfH + GAP_Y * 3;

    // Tables with no links: a grid, as many across as the groups are wide (at least a few).
    const alone = boxes.map((b, i) => i).filter((i) => group[i] < 0);
    if (alone.length) {
      const cellW = Math.max(...alone.map((i) => boxes[i].w)) + GAP_X / 2;
      const across = Math.max(3, Math.min(alone.length, Math.floor(Math.max(width, Math.sqrt(alone.length) * cellW * 1.6) / cellW)));
      for (let r = 0; r * across < alone.length; r++) {
        const row = alone.slice(r * across, (r + 1) * across);
        const rh = Math.max(...row.map((i) => boxes[i].h));
        row.forEach((i, c) => { boxes[i].x = c * cellW; boxes[i].y = y0; });
        y0 += rh + GAP_Y;
      }
      width = Math.max(width, across * cellW);
    }
    const height = boxes.reduce((m, b) => Math.max(m, b.y + b.h), 0);
    return { boxes, edges, width, height };
  }

  /**
   * A line's path between two boxes, from the column's row of one to the column's row of the other: out of the sides
   * that face each other (both right sides when they're one above the other), as a smooth curve. Also where its ends
   * are ({a, b}: points) and which way each leaves (+1 right, -1 left), for the ends' marks.
   */
  function route(boxes, e) {
    const A = boxes[e.from], B = boxes[e.to];
    const ra = rowOf(A, e.column), rb = rowOf(B, e.refColumn);
    const ya = A.y + (ra >= 0 ? HEAD + ra * ROW + ROW / 2 : HEAD / 2);
    const yb = B.y + (rb >= 0 ? HEAD + rb * ROW + ROW / 2 : HEAD / 2);
    if (e.from === e.to) {
      // A table that points at itself (a parent id): a loop out of its right side.
      const x = A.x + A.w;
      const out = 46;
      return { d: `M${x},${ya} C${x + out},${ya} ${x + out},${yb} ${x},${yb}`, a: { x, y: ya }, b: { x, y: yb }, da: 1, db: 1 };
    }
    let xa, xb, da, db;
    if (A.x + A.w < B.x) { xa = A.x + A.w; da = 1; xb = B.x; db = -1; }
    else if (B.x + B.w < A.x) { xa = A.x; da = -1; xb = B.x + B.w; db = 1; }
    else { xa = A.x + A.w; da = 1; xb = B.x + B.w; db = 1; }
    const bend = Math.max(40, Math.min(160, Math.abs(xb - xa) / 2));
    return { d: `M${xa},${ya} C${xa + da * bend},${ya} ${xb + db * bend},${yb} ${xb},${yb}`, a: { x: xa, y: ya }, b: { x: xb, y: yb }, da, db };
  }

  /** The zoom and offset that fit a w×h diagram in a view (with a margin), never past 100%. */
  function fit(w, h, viewW, viewH, margin = 32) {
    if (!(w > 0 && h > 0)) return { scale: 1, x: margin, y: margin };
    const scale = Math.min(1, (viewW - margin * 2) / w, (viewH - margin * 2) / h);
    const s = Math.max(0.05, scale);
    return { scale: s, x: Math.round((viewW - w * s) / 2), y: Math.round((viewH - h * s) / 2) };
  }

  /** A zoom by `factor` that keeps the point under the pointer (px, py: in the view) where it is. */
  function zoomAt(view, factor, px, py) {
    const scale = Math.min(4, Math.max(0.05, view.scale * factor));
    const k = scale / view.scale;
    return { scale, x: px - (px - view.x) * k, y: py - (py - view.y) * k };
  }

  return { layout, route, fit, zoomAt, rowOf, HEAD, ROW, MAX_ROWS };
});
