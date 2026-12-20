// Tests for the viewers' parsers: CSV, .env, Jupyter notebooks, Godot scenes, ZIP directories, JSON and sheets.
// Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const zlib = require("node:zlib");
const G = path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery");
const Csv = require(path.join(G, "csv", "csv.js"));
const Dotenv = require(path.join(G, "env", "dotenv.js"));
const Ipynb = require(path.join(G, "notebook", "ipynb.js"));
const Tscn = require(path.join(G, "godot-scene", "tscn.js"));
const ZipDir = require(path.join(G, "zip", "zipdir.js"));
const JsonTree = require(path.join(G, "json", "jsontree.js"));
const SheetGrid = require(path.join(G, "spreadsheet", "sheet.js"));
const XLSX = require(path.join(G, "spreadsheet", "vendor", "xlsx.full.min.js"));

// ---- CSV

test("csv: fields, quotes, escaped quotes, line breaks inside quotes", () => {
  assert.deepEqual(Csv.parse('a,b,c\n1,"two, too","say ""hi"""\n'), [["a", "b", "c"], ["1", "two, too", 'say "hi"']]);
  assert.deepEqual(Csv.parse('x,"line one\nline two",y'), [["x", "line one\nline two", "y"]]);
  assert.deepEqual(Csv.parse('"a""b",""'), [['a"b', ""]]);
});

test("csv: CRLF, CR and LF line ends; a BOM; no empty last row; empty fields and lines kept", () => {
  assert.deepEqual(Csv.parse("\uFEFFa,b\r\n1,2\r\n"), [["a", "b"], ["1", "2"]]);
  assert.deepEqual(Csv.parse("a,b\r1,2"), [["a", "b"], ["1", "2"]]);
  assert.deepEqual(Csv.parse("a,,\n\n,b"), [["a", "", ""], [""], ["", "b"]]);
  assert.deepEqual(Csv.parse(""), []);
  assert.deepEqual(Csv.parse("a,"), [["a", ""]]);
});

test("csv: text after a closing quote is kept; a quote inside a field is literal", () => {
  assert.deepEqual(Csv.parse('"ab"cd,e'), [["abcd", "e"]]);
  assert.deepEqual(Csv.parse('ab"cd,e'), [['ab"cd', "e"]]);
});

test("csv: the delimiter is detected from the first lines", () => {
  assert.equal(Csv.detect("a,b,c\n1,2,3\n"), ",");
  assert.equal(Csv.detect("name;price\nA;1,5\nB;2,30\n"), ";", "decimal commas don't fool it");
  assert.equal(Csv.detect("a\tb\n1\t2\n"), "\t");
  assert.equal(Csv.detect("a|b|c\n1|2|3\n"), "|");
  assert.equal(Csv.detect('title,notes\n"Hi; there","a; b; c"\n"x","y"\n'), ",", "delimiters inside quotes don't count");
  assert.equal(Csv.detect("single column\nvalue\n"), ",", "nothing found: comma");
  assert.equal(Csv.detect("one\ntwo\n", ".tsv"), "\t", "a .tsv defaults to tab");
});

test("csv: numbers are read with separators, signs, percents and currency", () => {
  assert.equal(Csv.toNumber("1,234.5"), 1234.5);
  assert.equal(Csv.toNumber("-3e2"), -300);
  assert.equal(Csv.toNumber("12%"), 12);
  assert.equal(Csv.toNumber("$4"), 4);
  assert.equal(Csv.toNumber(" 7 "), 7);
  for (const s of ["", "abc", "1,2", "12abc", "1.2.3", "-", "."]) assert.equal(Csv.toNumber(s), null, s);
});

test("csv: sorting is number-aware, natural for text, stable, with empty cells last", () => {
  const rows = [["10"], ["9"], [""], ["item 10"], ["item 2"], ["100"], ["9"]];
  assert.deepEqual(Csv.order(rows, 0, "asc"), [1, 6, 0, 5, 4, 3, 2]);
  assert.deepEqual(Csv.order(rows, 0, "desc"), [3, 4, 5, 0, 1, 6, 2]);
  assert.deepEqual(Csv.order(rows, 0, null), [0, 1, 2, 3, 4, 5, 6]);
  assert.deepEqual(Csv.order([["b"], ["A"], ["a"]], 0, "asc"), [1, 2, 0], "case ignored, then file order");
});

test("csv: the filter keeps rows with a matching cell, case ignored", () => {
  const rows = [["Alice", "Paris"], ["Bob", "Rome"], ["Carol", "paris"]];
  assert.deepEqual(Csv.filter(rows, [0, 1, 2], "PARIS"), [0, 2]);
  assert.deepEqual(Csv.filter(rows, [2, 0], "a"), [2, 0], "keeps the given order");
  assert.deepEqual(Csv.filter(rows, [0, 1, 2], "  "), [0, 1, 2]);
  assert.ok(Csv.numericColumn([["1"], ["2.5"], [""], ["3"]], 0));
  assert.ok(!Csv.numericColumn([["1"], ["x"], ["y"]], 0));
});

// ---- .env

test("env: keys, values, export, spaces around =, KEY: value", () => {
  const e = Dotenv.parse("A=1\nexport B = two words \nC: x\n");
  assert.deepEqual(e.map((x) => [x.key, x.value, x.exported]), [["A", "1", false], ["B", "two words", true], ["C", "x", false]]);
});

test("env: quotes, escapes, inline comments", () => {
  const v = Dotenv.values(Dotenv.parse([
    'D="a \\"b\\" \\n c" # note',
    "S='lit \\n $X' # c",
    "U=http://x/#frag # comment",
    "H=abc#def",
    "B=`back`",
    "E=",
    "F= # only a comment",
  ].join("\n")));
  assert.equal(v.D, 'a "b" \n c');
  assert.equal(v.S, "lit \\n $X");
  assert.equal(v.U, "http://x/#frag");
  assert.equal(v.H, "abc#def", "a # without a space before it is part of the value");
  assert.equal(v.B, "back");
  assert.equal(v.E, "");
  assert.equal(v.F, "");
  const d = Dotenv.parse('D="x" # note')[0];
  assert.equal(d.quote, '"');
  assert.equal(d.comment, "note");
});

test("env: a quoted value can run over several lines", () => {
  const e = Dotenv.parse('KEY="-----BEGIN-----\nabc\n-----END-----"\nNEXT=1');
  assert.equal(e[0].value, "-----BEGIN-----\nabc\n-----END-----");
  assert.equal(e[0].line, 1);
  assert.equal(e[0].endLine, 3);
  assert.equal(e[1].key, "NEXT");
  assert.equal(e[1].line, 4);
});

test("env: an unclosed quote reads the line as it is and is flagged", () => {
  const e = Dotenv.parse('A="open\nB=2');
  assert.equal(e[0].unclosed, true);
  assert.equal(e[0].value, '"open');
  assert.equal(e[1].key, "B");
});

test("env: comments, blank and invalid lines; duplicates and empty values flagged", () => {
  const e = Dotenv.parse("# Database\n\nDB=1\nnot a pair\nDB=2\nEMPTY=\r\n");
  assert.deepEqual(e.map((x) => x.kind), ["comment", "blank", "pair", "invalid", "pair", "pair"]);
  assert.equal(e[0].text, "Database");
  assert.deepEqual(e[2].duplicate, [3, 5]);
  assert.deepEqual(e[4].duplicate, [3, 5]);
  assert.equal(e[5].duplicate, null);
  assert.equal(e[5].empty, true);
  assert.equal(Dotenv.values(e).DB, "2", "the last one wins");
});

// ---- notebooks

const nb4 = {
  nbformat: 4,
  metadata: { kernelspec: { language: "python" }, language_info: { name: "python" } },
  cells: [
    { cell_type: "markdown", source: ["# Title\n", "![a](attachment:a.png)"], attachments: { "a.png": { "image/png": "iVBO\nRw0=" } } },
    { cell_type: "code", execution_count: 3, source: "print('hi')\nx", outputs: [
      { output_type: "stream", name: "stdout", text: ["hi\n"] },
      { output_type: "stream", name: "stdout", text: "there\n" },
      { output_type: "stream", name: "stderr", text: "warn\n" },
      { output_type: "execute_result", execution_count: 3, data: { "text/plain": "42", "text/html": "<b>42</b>" } },
      { output_type: "display_data", data: { "image/png": "AAAA\n", "text/plain": "<Figure>" } },
      { output_type: "error", ename: "ValueError", evalue: "bad \u001b[1mvalue\u001b[0m", traceback: ["\u001b[0;31mValueError\u001b[0m: bad", "line 2"] },
    ] },
    { cell_type: "code", execution_count: null, source: [], outputs: [] },
    { cell_type: "raw", source: "raw text" },
  ],
};

test("notebook: cells, run numbers and language", () => {
  const b = Ipynb.read(nb4);
  assert.equal(b.language, "python");
  assert.deepEqual(b.cells.map((c) => c.type), ["markdown", "code", "code", "raw"]);
  assert.equal(b.cells[1].count, 3);
  assert.equal(b.cells[1].source, "print('hi')\nx");
  assert.equal(b.cells[2].count, null);
  assert.equal(b.cells[2].source, "");
});

test("notebook: outputs, streams joined, the richest form picked, ANSI codes removed", () => {
  const o = Ipynb.read(nb4).cells[1].outputs;
  assert.deepEqual(o[0], { kind: "stream", name: "stdout", text: "hi\nthere\n" });
  assert.deepEqual(o[1], { kind: "stream", name: "stderr", text: "warn\n" });
  assert.deepEqual(o[2], { kind: "html", html: "<b>42</b>", plain: "42" });
  assert.deepEqual(o[3], { kind: "image", mime: "image/png", data: "AAAA" });
  assert.deepEqual(o[4], { kind: "error", ename: "ValueError", evalue: "bad value", text: "ValueError: bad\nline 2" });
  assert.equal(Ipynb.stripAnsi("\u001b[38;5;12mblue\u001b[0m \u001b]8;;http://x\u0007link\u001b]8;;\u0007"), "blue link");
});

test("notebook: pasted images in markdown cells become data URLs", () => {
  assert.equal(Ipynb.read(nb4).cells[0].source, "# Title\n![a](data:image/png;base64,iVBORw0=)");
});

test("notebook: nbformat 3 files (worksheets, input, prompt_number, short output keys) read too", () => {
  const b = Ipynb.read({
    nbformat: 3,
    metadata: {},
    worksheets: [{ cells: [
      { cell_type: "heading", level: 2, source: "Old" },
      { cell_type: "code", input: ["1+1"], prompt_number: 1, outputs: [{ output_type: "pyout", text: ["2"] }, { output_type: "display_data", png: "QUJD" }] },
    ] }],
  });
  assert.equal(b.cells[0].source, "## Old");
  assert.equal(b.cells[1].source, "1+1");
  assert.equal(b.cells[1].count, 1);
  assert.deepEqual(b.cells[1].outputs, [{ kind: "text", text: "2" }, { kind: "image", mime: "image/png", data: "QUJD" }]);
});

test("notebook: JSON that isn't a notebook is refused with a reason", () => {
  assert.throws(() => Ipynb.parse("{"), /can't be read/);
  assert.throws(() => Ipynb.parse("[]"), /isn't a Jupyter notebook/);
  assert.throws(() => Ipynb.parse('{"a":1}'), /no notebook cells/);
  assert.equal(Ipynb.parse(JSON.stringify(nb4)).cells.length, 4);
});

// ---- Godot scenes

const scene4 = `[gd_scene load_steps=4 format=3 uid="uid://abc"]

[ext_resource type="Script" path="res://player.gd" id="1_a"]
[ext_resource type="PackedScene" uid="uid://e" path="res://enemies/enemy.tscn" id="2_b"]

[sub_resource type="RectangleShape2D" id="Rect_1"]
size = Vector2(32, 32)

[node name="Main" type="Node2D"]

[node name="Player" type="CharacterBody2D" parent="." groups=["players", "saved"]]
script = ExtResource("1_a")
position = Vector2(10, 20)
metadata/notes = "a ] tricky
two-line value"

[node name="Shape" type="CollisionShape2D" parent="Player"]
shape = SubResource("Rect_1")

[node name="Enemy" parent="." instance=ExtResource("2_b")]

[node name="Glow" type="Sprite2D" parent="Enemy/Body"]

[connection signal="body_entered" from="Player" to="." method="_on_body_entered"]
`;

test("godot: header, external and sub-resources, connections", () => {
  const s = Tscn.parse(scene4);
  assert.equal(s.kind, "scene");
  assert.equal(s.header.format, "3");
  assert.equal(s.header.uid, "uid://abc");
  assert.deepEqual(s.ext.map((e) => [e.id, e.type, e.path]), [["1_a", "Script", "res://player.gd"], ["2_b", "PackedScene", "res://enemies/enemy.tscn"]]);
  assert.deepEqual(s.sub.map((x) => [x.id, x.type, x.props]), [["Rect_1", "RectangleShape2D", [["size", "Vector2(32, 32)"]]]]);
  assert.deepEqual(s.connections, [{ signal: "body_entered", from: "Player", to: ".", method: "_on_body_entered" }]);
});

test("godot: the node tree, with scripts, groups, instanced scenes and nodes under them", () => {
  const s = Tscn.parse(scene4);
  assert.equal(s.root.name, "Main");
  assert.deepEqual(s.root.children.map((n) => n.name), ["Player", "Enemy"]);
  const player = s.root.children[0];
  assert.equal(player.type, "CharacterBody2D");
  assert.equal(player.script, "res://player.gd");
  assert.deepEqual(player.groups, ["players", "saved"]);
  assert.deepEqual(player.children.map((n) => n.path), ["Player/Shape"]);
  assert.deepEqual(player.props.find(([k]) => k === "metadata/notes"), ["metadata/notes", '"a ] tricky\ntwo-line value"'], "a value can run over lines");
  const enemy = s.root.children[1];
  assert.equal(enemy.instance, "2_b");
  assert.equal(enemy.instancePath, "res://enemies/enemy.tscn");
  assert.equal(enemy.children[0].name, "Body");
  assert.equal(enemy.children[0].placeholder, true, "a node from the instanced scene, shown on the way");
  assert.equal(enemy.children[0].children[0].name, "Glow");
  assert.equal(Tscn.count(s.root), 5);
});

test("godot: Godot 3 files (format=2, numeric ids, ExtResource( 1 ))", () => {
  const s = Tscn.parse(`[gd_scene load_steps=2 format=2]

[ext_resource path="res://ball.tscn" type="PackedScene" id=1]

[node name="World" type="Spatial"]

[node name="Ball" parent="." instance=ExtResource( 1 )]
`);
  assert.equal(s.ext[0].id, "1");
  assert.equal(s.root.children[0].instancePath, "res://ball.tscn");
});

test("godot: a resource file shows its properties", () => {
  const s = Tscn.parse(`[gd_resource type="Theme" load_steps=2 format=3]

[ext_resource type="FontFile" path="res://fonts/a.ttf" id="1"]

[resource]
default_font = ExtResource("1")
default_font_size = 18
`);
  assert.equal(s.kind, "resource");
  assert.equal(s.header.type, "Theme");
  assert.deepEqual(s.resource.props, [["default_font", 'ExtResource("1")'], ["default_font_size", "18"]]);
  assert.equal(s.root, null);
});

test("godot: helpers for headings, refs and res:// paths", () => {
  assert.deepEqual(Tscn.attrs('name="A b" type=Node2D groups=["x", "y z"] flag'), { name: "A b", type: "Node2D", groups: '["x", "y z"]', flag: true });
  assert.equal(Tscn.refId('ExtResource("3_x")'), "3_x");
  assert.equal(Tscn.refId("ExtResource( 12 )"), "12");
  assert.equal(Tscn.refId('SubResource("a")', "SubResource"), "a");
  assert.equal(Tscn.refId("Vector2(1, 2)"), null);
  assert.equal(Tscn.resPath("res://a/b.gd", "game"), "game/a/b.gd");
  assert.equal(Tscn.resPath("res://a/b.gd", ""), "a/b.gd");
  assert.equal(Tscn.resPath("uid://x", ""), null);
  assert.deepEqual(Tscn.list('["a", "b\\"c"]'), ["a", 'b"c']);
});

// ---- ZIP

/** A ZIP file built by hand: entries [{name, data, dir, utf8, method}], optional bytes before it and a comment. */
function makeZip(entries, opts) {
  const o = opts || {};
  const locals = [], centrals = [];
  let offset = (o.prefix || Buffer.alloc(0)).length;
  for (const e of entries) {
    const name = Buffer.from(e.name, e.utf8 === false ? "latin1" : "utf8");
    const raw = Buffer.from(e.data || "");
    const data = e.method === 8 ? zlib.deflateRawSync(raw) : raw;
    const flags = e.utf8 === false ? 0 : 0x800;
    const local = Buffer.alloc(30);
    local.writeUInt32LE(0x04034b50, 0);
    local.writeUInt16LE(20, 4);
    local.writeUInt16LE(flags, 6);
    local.writeUInt16LE(e.method || 0, 8);
    local.writeUInt32LE(data.length, 18);
    local.writeUInt32LE(raw.length, 22);
    local.writeUInt16LE(name.length, 26);
    const cen = Buffer.alloc(46);
    cen.writeUInt32LE(0x02014b50, 0);
    cen.writeUInt16LE(e.madeBy == null ? 0x0314 : e.madeBy, 4);
    cen.writeUInt16LE(20, 6);
    cen.writeUInt16LE(flags | (e.encrypted ? 1 : 0), 8);
    cen.writeUInt16LE(e.method || 0, 10);
    cen.writeUInt16LE((13 << 11) | (45 << 5), 12);
    cen.writeUInt16LE(((2024 - 1980) << 9) | (5 << 5) | 17, 14);
    cen.writeUInt32LE(data.length, 20);
    cen.writeUInt32LE(raw.length, 24);
    cen.writeUInt16LE(name.length, 28);
    cen.writeUInt32LE(e.dir ? (0o040755 << 16) >>> 0 : (0o100644 << 16) >>> 0, 38);
    cen.writeUInt32LE(offset, 42);
    locals.push(local, name, data);
    centrals.push(cen, name);
    offset += 30 + name.length + data.length;
  }
  const cd = Buffer.concat(centrals);
  const comment = Buffer.from(o.comment || "");
  const end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0);
  end.writeUInt16LE(entries.length, 8);
  end.writeUInt16LE(entries.length, 10);
  end.writeUInt32LE(cd.length, 12);
  end.writeUInt32LE(o.shiftedOffsets ? offset - (o.prefix || Buffer.alloc(0)).length : offset, 16);
  end.writeUInt16LE(comment.length, 20);
  return Buffer.concat([o.prefix || Buffer.alloc(0), ...locals, cd, end, comment]);
}

test("zip: entries with sizes, dates, folders and UTF-8 names", () => {
  const z = ZipDir.read(makeZip([
    { name: "src/", dir: true },
    { name: "src/main.js", data: "console.log(1)\n".repeat(20), method: 8 },
    { name: "docs/日本語.md", data: "# hi" },
    { name: "README.md", data: "hello" },
  ], { comment: "built by a test" }));
  assert.equal(z.comment, "built by a test");
  assert.equal(z.truncated, false);
  assert.deepEqual(z.entries.map((e) => [e.name, e.dir, e.size]), [["src/", true, 0], ["src/main.js", false, 300], ["docs/日本語.md", false, 4], ["README.md", false, 5]]);
  assert.ok(z.entries[1].csize < 300, "the packed size is the deflated one");
  assert.equal(z.entries[1].modified, "2024-05-17 13:45");
});

test("zip: a folder tree with totals, folders first, names in natural order", () => {
  const t = ZipDir.tree(ZipDir.read(makeZip([
    { name: "b.txt", data: "12" },
    { name: "a/file10.txt", data: "x" },
    { name: "a/file2.txt", data: "yy" },
    { name: "a/deep/z.bin", data: "zzzz" },
    { name: "./c.txt", data: "" },
  ])).entries);
  assert.equal(t.files, 5);
  assert.equal(t.size, 9);
  assert.deepEqual(t.children.map((c) => c.name), ["a", "b.txt", "c.txt"]);
  const a = t.children[0];
  assert.deepEqual(a.children.map((c) => c.name), ["deep", "file2.txt", "file10.txt"]);
  assert.equal(a.files, 3);
  assert.equal(a.size, 7);
});

test("zip: data before the archive (a self-extracting stub) and names that aren't UTF-8", () => {
  // "caf" + byte 0x82: é in code page 437.
  const z = ZipDir.read(makeZip([{ name: "caf\u0082.txt", data: "x", utf8: false }], { prefix: Buffer.from("MZ stub".repeat(10)), shiftedOffsets: true }));
  assert.equal(z.entries.length, 1);
  assert.equal(z.entries[0].name, "café.txt");
});

test("zip: CP437 has 128 characters and reads names that aren't UTF-8", () => {
  assert.equal([...ZipDir.CP437].length, 128);
  assert.equal(ZipDir.decodeName(new Uint8Array([0x63, 0x61, 0x66, 0x82]), false), "café");
  assert.equal(ZipDir.decodeName(new Uint8Array([0xe6, 0x97, 0xa5]), false), "日", "valid UTF-8 is read as UTF-8");
});

test("zip: encrypted entries are flagged; a file that isn't a ZIP is refused", () => {
  assert.equal(ZipDir.read(makeZip([{ name: "secret.txt", data: "x", encrypted: true }])).entries[0].encrypted, true);
  assert.throws(() => ZipDir.read(Buffer.from("just some text, not an archive at all")), /isn't a ZIP archive/);
  assert.deepEqual(ZipDir.read(makeZip([])).entries, []);
  assert.equal(ZipDir.dosTime(0, 0), "");
});

test("zip: ZIP64 sizes in the extra field", () => {
  const buf = makeZip([{ name: "big.bin", data: "abc" }]);
  // Rewrite the entry's sizes as ZIP64 markers with the real sizes in a 0x0001 extra field.
  const cen = buf.indexOf(Buffer.from([0x50, 0x4b, 0x01, 0x02]));
  const nameLen = buf.readUInt16LE(cen + 28);
  const extra = Buffer.alloc(20);
  extra.writeUInt16LE(0x0001, 0);
  extra.writeUInt16LE(16, 2);
  extra.writeUInt32LE(0, 4);
  extra.writeUInt32LE(2, 8); // 2^33 + 0 → 8 GiB
  extra.writeUInt32LE(3, 12);
  const head = Buffer.from(buf.subarray(0, cen + 46 + nameLen));
  head.writeUInt32LE(0xffffffff, cen + 20);
  head.writeUInt32LE(0xffffffff, cen + 24);
  head.writeUInt16LE(20, cen + 30);
  const end = Buffer.from(buf.subarray(cen + 46 + nameLen));
  end.writeUInt32LE(end.readUInt32LE(12) + 20, 12);
  const z = ZipDir.read(Buffer.concat([head, extra, end]));
  assert.equal(z.entries[0].size, 2 * 4294967296);
  assert.equal(z.entries[0].csize, 3);
});

// ---- JSON

test("json: strict JSON parses; comments and trailing commas are read too, and said so", () => {
  assert.deepEqual(JsonTree.parse('{"a":[1,2,{"b":null}]}'), { ok: true, value: { a: [1, 2, { b: null }] }, loose: false });
  const r = JsonTree.parse('// settings\n{\n  "a": 1, /* why */\n  "b": [1, 2,],\n}\n');
  assert.deepEqual(r, { ok: true, value: { a: 1, b: [1, 2] }, loose: true });
});

test("json: a mistake is reported with its line and column", () => {
  const r = JsonTree.parse('{\n  "a": 1\n  "b": 2\n}');
  assert.equal(r.ok, false);
  assert.equal(r.line, 3);
  assert.equal(r.column, 3);
  assert.match(r.message, /Expected , or \}/);
  assert.match(JsonTree.parse('{"a": tru}').message, /Unexpected "t"/);
  assert.match(JsonTree.parse("{'a': 1}").message, /double quotes/);
  assert.match(JsonTree.parse('{"a": "x\ny"}').message, /line break/);
  assert.match(JsonTree.parse('{"a": [1, 2}').message, /Expected , or \]/);
  assert.match(JsonTree.parse("[1] 2").message, /after the end/);
  assert.match(JsonTree.parse('{"a": 1').message, /\} is missing/);
  assert.match(JsonTree.parse('"\\x"').message, /valid escape/);
  assert.match(JsonTree.parse("/* open").message, /comment isn't closed/);
  assert.equal(JsonTree.parse("  ").message, "The file is empty.");
});

test("json: a __proto__ key is kept as a key", () => {
  const r = JsonTree.parse('// c\n{"__proto__": {"x": 1}}');
  assert.equal(r.ok, true);
  assert.deepEqual(Object.keys(r.value), ["__proto__"]);
  assert.equal(Object.getPrototypeOf(r.value), Object.prototype);
});

test("json: summaries, counts and entries", () => {
  assert.equal(JsonTree.summary({ a: 1 }), "1 key");
  assert.equal(JsonTree.summary([1, 2]), "2 items");
  assert.equal(JsonTree.summary([]), "empty");
  assert.equal(JsonTree.count({ a: [1, 2], b: { c: 3 } }), 6);
  assert.equal(JsonTree.count({ a: [1, 2, 3, 4] }, 3), 3);
  assert.deepEqual(JsonTree.entries(["x"]), [["0", "x", true]]);
  assert.equal(JsonTree.lineCol("ab\ncd", 4).column, 2);
});

test("json: the key filter keeps matches and the way down to them", () => {
  const data = { name: "x", deps: { lodash: "1", "@types/node": "2" }, scripts: { test: "t", lint: "l" }, list: [{ name: "a" }, { other: 1 }] };
  const m = JsonTree.match(data, "NAME");
  assert.equal(m.hits, 2);
  assert.deepEqual(m.list.map((e) => [e.key, e.hit]), [["name", true], ["list", false]]);
  assert.deepEqual(m.list[1].sub.map((e) => [e.key, e.isIndex, e.hit]), [["0", true, false]]);
  assert.deepEqual(m.list[1].sub[0].sub.map((e) => [e.key, e.hit, e.sub]), [["name", true, null]]);
  assert.equal(JsonTree.match(data, "zzz"), null);
  assert.equal(JsonTree.match(data, ""), null);
  assert.equal(JsonTree.match(data, "0"), null, "array indexes aren't keys");
  assert.equal(JsonTree.match({ a: 1, ab: 2, abc: 3 }, "a", 2).hits, 2, "stops at the limit");
});

// ---- sheets

test("sheet: column letters", () => {
  assert.deepEqual([0, 1, 25, 26, 27, 51, 52, 701, 702, 16383].map(SheetGrid.colName), ["A", "B", "Z", "AA", "AB", "AZ", "BA", "ZZ", "AAA", "XFD"]);
});

function book(rows, setup) {
  const ws = XLSX.utils.aoa_to_sheet(rows);
  if (setup) setup(ws);
  const wb = XLSX.utils.book_new();
  XLSX.utils.book_append_sheet(wb, ws, "One");
  XLSX.utils.book_append_sheet(wb, XLSX.utils.aoa_to_sheet([["x"]]), "Hidden");
  wb.Workbook = { Sheets: [{}, { Hidden: 1 }] };
  // cellStyles: column widths are read only with it.
  return XLSX.read(XLSX.write(wb, { type: "array", bookType: "xlsx" }), { type: "array", dense: true, cellStyles: true });
}

test("sheet: cells as text, numbers right, booleans centred, merged cells spanned", () => {
  const wb = book([["Name", "Qty", null], ["a", 1.5, true], ["b", 2, "x"]], (ws) => {
    ws["!merges"] = [{ s: { r: 0, c: 1 }, e: { r: 0, c: 2 } }];
    ws["!cols"] = [{ wch: 20 }];
  });
  const g = SheetGrid.grid(wb.Sheets.One, XLSX);
  assert.equal(g.totalRows, 3);
  assert.equal(g.shownRows, 3);
  assert.deepEqual(g.cols.map((c) => c.name), ["A", "B", "C"]);
  assert.ok(g.cols[0].width > 100);
  assert.deepEqual(g.rows[0].cells.map((c) => [c.text, c.colspan]), [["Name", 1], ["Qty", 2]], "the merged-over cell is left out");
  assert.deepEqual(g.rows[1].cells.map((c) => [c.text, c.align]), [["a", "left"], ["1.5", "right"], ["TRUE", "center"]]);
  assert.deepEqual(SheetGrid.visibleSheets(wb).map((s) => s.name), ["One"]);
});

test("sheet: at most the row limit is drawn; empty sheets have no rows", () => {
  const rows = Array.from({ length: 30 }, (_, i) => [i]);
  const g = SheetGrid.grid(book(rows).Sheets.One, XLSX, { maxRows: 10 });
  assert.equal(g.totalRows, 30);
  assert.equal(g.shownRows, 10);
  assert.equal(g.rows.length, 10);
  assert.equal(g.rows[9].n, 10);
  assert.deepEqual(SheetGrid.grid({}, XLSX), { cols: [], rows: [], totalRows: 0, totalCols: 0, shownRows: 0 });
  assert.equal(SheetGrid.MAX_ROWS, 5000);
});

// ---- fonts

const FontInfo = require(path.join(G, "font", "fontinfo.js"));

/** A font file with just a table directory, a name table and maxp. names: [[platform, encoding, language, id, text]]. */
function makeFont(sig, names, glyphs) {
  const enc = (p, t) => (p === 1 ? Buffer.from(t, "latin1") : Buffer.from(t, "utf16le").swap16());
  const strs = names.map(([p, , , , t]) => enc(p, t));
  const name = Buffer.alloc(6 + names.length * 12);
  name.writeUInt16BE(0, 0);
  name.writeUInt16BE(names.length, 2);
  name.writeUInt16BE(name.length, 4);
  let off = 0;
  names.forEach(([p, e, l, id], i) => {
    const r = 6 + i * 12;
    name.writeUInt16BE(p, r); name.writeUInt16BE(e, r + 2); name.writeUInt16BE(l, r + 4); name.writeUInt16BE(id, r + 6);
    name.writeUInt16BE(strs[i].length, r + 8); name.writeUInt16BE(off, r + 10);
    off += strs[i].length;
  });
  const nameTable = Buffer.concat([name, ...strs]);
  const maxp = Buffer.alloc(6);
  maxp.writeUInt32BE(0x00005000, 0);
  maxp.writeUInt16BE(glyphs, 4);
  const head = Buffer.alloc(12 + 2 * 16);
  head.write(sig, 0, "latin1");
  head.writeUInt16BE(2, 4);
  head.write("maxp", 12, "latin1");
  head.writeUInt32BE(head.length, 20);
  head.writeUInt32BE(6, 24);
  head.write("name", 28, "latin1");
  head.writeUInt32BE(head.length + 6, 36);
  head.writeUInt32BE(nameTable.length, 40);
  return Buffer.concat([head, maxp, nameTable]);
}

test("font: family, style, version and glyph count from the name table, Windows English first", () => {
  const ttf = makeFont("\0\x01\0\0", [
    [1, 0, 0, 1, "Mac Family"],
    [3, 1, 0x40c, 1, "Famille"],
    [3, 1, 0x409, 1, "Crew Sans"],
    [3, 1, 0x409, 2, "Bold"],
    [3, 1, 0x409, 5, "Version 2.010; build 7"],
    [3, 1, 0x409, 9, "A. Designer"],
  ], 512);
  assert.deepEqual(FontInfo.read(ttf), { format: "TrueType", family: "Crew Sans", style: "Bold", version: "2.010; build 7", designer: "A. Designer", glyphs: 512 });
});

test("font: the typographic family wins; Mac names are used when nothing else is there", () => {
  assert.equal(FontInfo.read(makeFont("OTTO", [[3, 1, 0x409, 1, "Crew Sans Light"], [3, 1, 0x409, 16, "Crew Sans"]], 3)).family, "Crew Sans");
  assert.equal(FontInfo.read(makeFont("OTTO", [[1, 0, 0, 1, "Caf\u00e9"]], 3)).family, "Café");
  assert.equal(FontInfo.read(makeFont("OTTO", [], 3)).format, "OpenType");
});

test("font: collections read their first font; WOFF, WOFF2 and other data give only a format", () => {
  const one = makeFont("\0\x01\0\0", [[3, 1, 0x409, 1, "First"]], 9);
  const ttc = Buffer.alloc(16);
  ttc.write("ttcf", 0, "latin1");
  ttc.writeUInt32BE(0x00010000, 4);
  ttc.writeUInt32BE(2, 8);
  ttc.writeUInt32BE(16, 12);
  // Offsets in a collection count from the start of the file: move the tables along by 16.
  const shifted = Buffer.from(one);
  for (let i = 0; i < 2; i++) shifted.writeUInt32BE(shifted.readUInt32BE(12 + i * 16 + 8) + 16, 12 + i * 16 + 8);
  assert.deepEqual(FontInfo.read(Buffer.concat([ttc, shifted])), { format: "Font collection", fonts: 2, family: "First", glyphs: 9 });
  assert.deepEqual(FontInfo.read(Buffer.from("wOF2rest of the file")), { format: "WOFF2" });
  assert.deepEqual(FontInfo.read(Buffer.from("wOFFrest of the file")), { format: "WOFF" });
  assert.deepEqual(FontInfo.read(Buffer.from("not a font at all")), { format: "" });
  assert.deepEqual(FontInfo.read(Buffer.alloc(3)), { format: "" });
});
