// Tests for a sheet's pictures on the phone: _shared/phone/parts.js, over the Spreadsheet viewer's own grid. Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery");
const P = require(path.join(dir, "_shared", "phone", "parts.js"));
const G = require(path.join(dir, "spreadsheet", "sheet.js"));
const XLSX = require(path.join(dir, "spreadsheet", "vendor", "xlsx.full.min.js"));

const gridOf = (rows, merges) => {
  const ws = XLSX.utils.aoa_to_sheet(rows);
  if (merges) ws["!merges"] = merges.map((m) => XLSX.utils.decode_range(m));
  return G.grid(ws, XLSX);
};

test("a wide sheet's columns are split, the first one on every picture", () => {
  assert.deepEqual(P.columns([100, 100, 100, 100, 100]), [[0, 1, 2], [0, 3, 4]]);
  assert.deepEqual(P.columns([60, 60]), [[0, 1]]);
  assert.deepEqual(P.columns([300, 100, 100]), [[0], [1, 2]], "a wide first column stands only once");
  assert.deepEqual(P.columns([100, 384, 384]), [[0], [0, 1], [0, 2]], "one that fills a picture still gets one");
});

test("every row and column is in a picture, and none of them is without its own", () => {
  const widths = Array.from({ length: 40 }, (_, i) => 48 + ((i * 53) % 330));
  const seen = new Set(P.columns(widths).flat());
  assert.equal(seen.size, 40);
  const heights = Array.from({ length: 90 }, (_, i) => 26 + ((i * 31) % 270));
  const cuts = P.slices(heights);
  assert.equal(new Set(cuts.flat()).size, 90);
  for (const s of cuts.slice(1)) assert.ok(s.some((r) => r > 0));
});

test("rows are split by their height, the first one on every picture", () => {
  assert.deepEqual(P.slices([26, 300, 280, 300]), [[0, 1, 2], [0, 3]]);
  assert.deepEqual(P.slices([200, 300, 300]), [[0, 1], [2]]);
});

test("a merged cell cut by a picture's edge keeps its place, its text only where it begins", () => {
  const g = gridOf([["a", "Title", "", ""], ["b", 1, 2, 3]], ["B1:D1"]);
  const first = P.layout(g, [0, 1], [0, 1, 2]);
  assert.deepEqual(first[0].cells.map((c) => [c.cell && c.cell.text, c.colspan]), [["a", 1], ["Title", 2]]);
  const second = P.layout(g, [0, 1], [0, 3]);
  assert.deepEqual(second[0].cells.map((c) => [c.cell && c.cell.text, c.colspan]), [["a", 1], [null, 1]]);
  assert.deepEqual(second[1].cells.map((c) => c.cell.text), ["b", "3"]);
});

test("a picture's name says its own columns and rows, not the repeated ones", () => {
  const g = gridOf([["a", "b", "c", "d"]]);
  assert.equal(P.nameOf("Fees", g, [0, 2, 3], [0, 20, 21], true, true), "Fees / C–D, rows 21–22");
  assert.equal(P.nameOf("Fees", g, [0, 3], [0, 1], true, false), "Fees / D");
  assert.equal(P.nameOf("Fees", g, [0, 1], [0, 1, 2], false, true), "Fees / rows 1–3");
});

test("cells as data: formats applied, empty ones left out", () => {
  const ws = XLSX.utils.aoa_to_sheet([["Name", "Fee"], ["North", 1250.5], [], ["x".repeat(3000), true]]);
  ws.B2.z = "#,##0.00";
  const g = G.grid(ws, XLSX);
  const [rows, cols] = P.used(g);
  assert.deepEqual([rows, cols], [4, 2]);
  const d = P.data(g, [60.4, 50], rows, [9, 2], true);
  assert.deepEqual(d.cols, [{ name: "A", w: 60 }, { name: "B", w: 50 }]);
  assert.deepEqual(d.rows.map((r) => r.n), [1, 2, 4]);
  assert.deepEqual(d.rows[1].cells, [[0, "North"], [1, "1,250.50", "r"]]);
  assert.equal(d.rows[2].cells[0][1].length, 2000);
  assert.deepEqual(d.rows[2].cells[1], [1, "TRUE", "c"]);
  assert.deepEqual([d.rowCount, d.colCount, d.cut], [9, 2, true]);
  assert.deepEqual(P.data(gridOf([["T", ""], ["a", "b"]], ["A1:B1"]), [50, 50], 2, [2, 2]).rows[0].cells, [[0, "T", "", 2]]);
});
