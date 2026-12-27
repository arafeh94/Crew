/* The games' assets: the pack script (build/widget-assets.py) and what each meta.json says about its pack. */
const test = require("node:test"), assert = require("node:assert"), fs = require("node:fs"), os = require("node:os"), path = require("node:path");
const { spawnSync } = require("node:child_process"), { createHash } = require("node:crypto");
const ROOT = path.join(__dirname, "../.."), GALLERY = path.join(ROOT, "src/Crew.App/WidgetGallery"), SCRIPT = path.join(ROOT, "build/widget-assets.py");
const GAMES = ["greenhollow", "lanternfall", "maskbreaker", "tidekeep"], BASE = "https://ocivm0.tail663633.ts.net:10000/crew/";
const PYTHON = ["python", "python3"].find(p => spawnSync(p, ["-c", "import sys; sys.exit(sys.version_info < (3, 11))"]).status === 0);
const NO_PYTHON = !PYTHON && "needs Python 3.11 or later", meta = slug => JSON.parse(fs.readFileSync(path.join(GALLERY, slug, "meta.json"), "utf8"));
const right = (slug, a) => { assert.match(a.sha256, /^[0-9a-f]{64}$/); assert.equal(a.url, `${BASE}${slug}-${a.sha256.slice(0, 16)}.zip`); assert.ok(Number.isInteger(a.size) && a.size > 0); assert.deepEqual(Object.keys(a), ["url", "sha256", "size"]); };

/** A gallery of its own with one small game, and a way to run the script on it. */
function gallery(t, text) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "crew-assets-")), game = path.join(dir, "gallery/toy"), packs = path.join(dir, "packs");
  t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  fs.mkdirSync(path.join(game, "assets/items"), { recursive: true });
  fs.writeFileSync(path.join(game, "assets/b.webp"), "picture"); fs.writeFileSync(path.join(game, "assets/items/a.bin"), "model"); fs.writeFileSync(path.join(game, "meta.json"), text);
  return { game, packs, read: () => fs.readFileSync(path.join(game, "meta.json"), "utf8"), run: (...args) => spawnSync(PYTHON, [SCRIPT, "--gallery", path.join(dir, "gallery"), "--packs", packs, ...args], { encoding: "utf8" }) };
}

test("each game's meta.json names its pack in the agreed form", () => { for (const g of GAMES) right(g, meta(g).assets); });

for (const g of GAMES) test(`${g}: the assets on this disk are the pack meta.json names`, { skip: !fs.existsSync(path.join(GALLERY, g, "assets")) ? `no assets/ here: run python build/widget-assets.py pull ${g}` : NO_PYTHON }, t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "crew-assets-")); t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  fs.mkdirSync(path.join(dir, g)); fs.copyFileSync(path.join(GALLERY, g, "meta.json"), path.join(dir, g, "meta.json")); fs.cpSync(path.join(GALLERY, g, "assets"), path.join(dir, g, "assets"), { recursive: true });
  const r = spawnSync(PYTHON, [SCRIPT, "--gallery", dir, "--packs", path.join(dir, "packs"), "pack", g], { encoding: "utf8" });
  assert.equal(r.status, 0, r.stderr); assert.match(r.stdout, /unchanged/, "assets/ changed: run python build/widget-assets.py pack, then push");
});

test("packing twice gives the same file, and meta.json keeps its escapes and line endings", { skip: NO_PYTHON }, t => {
  const before = '{\r\n  "name": "Toy",\r\n  "icon": "\\uE7FC",\r\n  "description": "Plain"\r\n}\r\n', g = gallery(t, before);
  assert.equal(g.run("pack").status, 0); const first = g.read(), a = JSON.parse(first).assets, zip = path.join(g.packs, path.basename(a.url));
  right("toy", a); assert.equal(createHash("sha256").update(fs.readFileSync(zip)).digest("hex"), a.sha256); assert.equal(fs.statSync(zip).size, a.size);
  assert.ok(first.startsWith(before.slice(0, before.indexOf("\r\n}")) + ",\r\n")); assert.ok(first.includes('"\\uE7FC"')); assert.doesNotMatch(first, /[^\r]\n/);
  const later = new Date(Date.now() + 9e6); fs.utimesSync(path.join(g.game, "assets/b.webp"), later, later); fs.rmSync(g.packs, { recursive: true });
  assert.match(g.run("pack").stdout, /unchanged/); assert.equal(g.read(), first);
  fs.writeFileSync(path.join(g.game, "assets/b.webp"), "another"); assert.equal(g.run("pack").status, 0);
  const b = JSON.parse(g.read()).assets; right("toy", b); assert.notEqual(b.sha256, a.sha256); assert.equal(g.read().match(/"assets"/g).length, 1);
});

test("pull leaves changed assets alone unless forced", { skip: NO_PYTHON }, t => {
  const g = gallery(t, '{ "name": "Toy" }\n'); assert.equal(g.run("pack").status, 0); assert.match(g.run("pull").stdout, /already there/);
  fs.writeFileSync(path.join(g.game, "assets/b.webp"), "my own"); const r = g.run("pull");
  assert.equal(r.status, 1); assert.match(r.stderr, /--force/); assert.equal(fs.readFileSync(path.join(g.game, "assets/b.webp"), "utf8"), "my own");
});

test("a pack may only hold plain files under assets/", { skip: NO_PYTHON }, t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "crew-assets-")); t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
  const code = `
import importlib.util, pathlib, sys, zipfile
s = importlib.util.spec_from_file_location("wa", sys.argv[1]); wa = importlib.util.module_from_spec(s); s.loader.exec_module(wa)
d = pathlib.Path(sys.argv[2])
def tried(name, attr=0o100644):
    e = zipfile.ZipInfo("x"); e.filename = e.orig_filename = name; e.create_system = 3; e.external_attr = attr << 16
    with zipfile.ZipFile(d / "p.zip", "w") as z: z.writestr(e, "x")
    try: wa.unpack(d / "p.zip", d / "out"); return True
    except SystemExit: return False
bad = ["../x", "assets/../../x", "app.js", "/assets/x", "assets/a\\\\..\\\\..\\\\x", "assets/c:x", "assets//x", "C:/x"]
assert not [n for n in bad if tried(n)], [n for n in bad if tried(n)]
assert not tried("assets/link", 0o120777)
assert not (d / "out").exists()
assert tried("assets/items/x.webp") and (d / "out/assets/items/x.webp").is_file()
`;
  const r = spawnSync(PYTHON, ["-B", "-c", code, SCRIPT, dir], { encoding: "utf8" }); assert.equal(r.status, 0, r.stderr);
});
