// The VectorCraft viewer's loader (vectorcraft/vectorcraft-loader.js): a .vectorcraft file (JSON, gzip-compressed or
// not, with or without its version 4 blobs) turned into the design viewer's model. The fixtures are two of
// VectorCraft's own sample files, written without spaces (tests/handlers/fixtures/feature-sheet.vectorcraft: four
// artboards with pathfinder shapes, gradient meshes, radial repeats and a warp envelope; ribbons.vectorcraft: a clip
// group of three 70-step blends). Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const zlib = require("node:zlib");

const GALLERY = path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery");
const VC = require(path.join(GALLERY, "vectorcraft", "vectorcraft-loader.js"));

const SHEET = fs.readFileSync(path.join(__dirname, "fixtures", "feature-sheet.vectorcraft"));
const RIBBONS = fs.readFileSync(path.join(__dirname, "fixtures", "ribbons.vectorcraft"));
const near = (a, b, eps = 1e-6) => assert.ok(Math.abs(a - b) <= eps, `${a} ≈ ${b}`);
const nodes = (model) => [...model.nodes.values()];
const byName = (model, name) => nodes(model).find((n) => n.name === name);
const kids = (model, id) => model.nodes.get(id).children.map((c) => model.nodes.get(c));
const bytesOf = (s) => new TextEncoder().encode(s);

/** A small document: one artboard, one layer holding `children`. */
function doc(children, extra) {
  return {
    format: "vectorcraft", version: 5, generator: "test",
    document: {
      version: 5, title: "Test", units: "Points", color_mode: "Rgb",
      artboards: [{ id: 1, name: "Board", rect: { x0: 0, y0: 0, x1: 200, y1: 100 } }],
      layers: [{ id: 1, name: "Layer 1", kind: { type: "layer", color: { Preset: 0 }, template: false, printable: true, children } }],
      swatches: [], symbols: [], images: {}, next_id: 100,
    },
    images: {},
    ...extra,
  };
}
const rect = (id, x0, y0, x1, y1, appearance, extra) => ({
  id, appearance, ...extra,
  kind: { type: "path", path: { subpaths: [{ closed: true, anchors: [{ p: [x0, y0] }, { p: [x1, y0] }, { p: [x1, y1] }, { p: [x0, y1] }] }] } },
});
const solid = (r, g, b) => ({ type: "solid", color: { model: "rgb", r, g, b } });
const fill = (paint) => ({ items: [{ kind: "fill", paint }, { kind: "stroke", paint: { type: "none" }, width: 1 }] });

// ---------------------------------------------------------------- a real file

test("feature sheet: each artboard is a clipping frame on one page, its layer inside", async () => {
  const { model, compressed } = await VC.load(SHEET);
  assert.equal(compressed, false);
  assert.equal(model.format, "vectorcraft");
  assert.equal(model.name, "Feature Sheet");
  assert.equal(model.pages.length, 1);
  const frames = model.pages[0].children.map((id) => model.nodes.get(id));
  assert.deepEqual(frames.map((f) => f.name), ["Pathfinder", "Gradient Mesh", "Repeat", "Envelope"]);
  assert.deepEqual(frames.map((f) => f.transform.slice(4)), [[0, 0], [760, 0], [0, 760], [760, 760]]);
  for (const f of frames) {
    assert.equal(f.type, "frame");
    assert.equal(f.clip, true);
    assert.equal(f.width, 700);
    assert.equal(f.height, 700);
    // Its one layer, as in VectorCraft's Layers panel (the same layer under each artboard it has art over).
    const [layer] = kids(model, f.id);
    assert.equal(layer.type, "group");
    assert.equal(layer.name, "Layer 1");
    assert.deepEqual(layer.transform, [1, 0, 0, 1, 0, 0]);
  }
  // Every object is in the artboard it's over: the meshes in Gradient Mesh, the repeats in Repeat.
  const parentFrame = (n) => { let p = n; while (p.parent) p = model.nodes.get(p.parent); return p.name; };
  assert.equal(parentFrame(model.nodes.get("11")), "Gradient Mesh");
  assert.equal(parentFrame(byName(model, "<Radial Repeat>")), "Repeat");
  assert.equal(parentFrame(byName(model, "WARP")), "Envelope");
  // Ids are unique, and each child's parent is the node listing it.
  for (const n of nodes(model)) for (const c of n.children) assert.equal(model.nodes.get(c).parent, n.id);
});

test("feature sheet: text keeps its font, size, tracking and colour, at its baseline", async () => {
  const { model } = await VC.load(SHEET);
  const t = byName(model, "Pathfinder · exact booleans");
  assert.equal(t.type, "text");
  assert.equal(t.text.characters, "Pathfinder · exact booleans");
  assert.equal(t.text.style.family, "Source Sans 3");
  assert.equal(t.text.style.styleName, "Semibold");
  assert.equal(t.text.style.size, 30);
  assert.deepEqual(t.text.style.letterSpacing, { unit: "percent", value: 4 }); // tracking 40 / 1000 em
  assert.equal(t.text.autoResize, "widthAndHeight");
  near(t.fills[0].color.r, 0.22745098);
  near(t.fills[0].color.b, 0.6392157);
  assert.ok(model.fonts.some((f) => f.family === "Source Sans 3" && f.style === "Bold"));
});

test("feature sheet: gradients fit their object, at their angle", async () => {
  const { model } = await VC.load(SHEET);
  const bg = model.nodes.get("2"); // a linear gradient at 90°: bottom to top
  assert.equal(bg.fills[0].type, "linear");
  assert.deepEqual(bg.fills[0].handles.from, [0.5, 1]);
  assert.deepEqual(bg.fills[0].handles.to, [0.5, 0]);
  const radial = model.nodes.get("10");
  assert.equal(radial.fills[0].type, "radial");
  assert.deepEqual(radial.fills[0].handles, { from: [0.5, 0.5], to: [1, 0.5], width: [0.5, 1] });
  assert.equal(radial.fills[0].stops.length, 2);
});

test("feature sheet: radial repeats copy their source around the centre", async () => {
  const { model } = await VC.load(SHEET);
  const petals = byName(model, "<Radial Repeat>");
  assert.equal(petals.children.length, 12);
  // Each copy is the source turned 30° more about (350, 1090): its box's centre stays 135 + the source's offset away.
  const centre = (n) => [n.transform[4] + n.width / 2, n.transform[5] + n.height / 2];
  const first = model.nodes.get(petals.children[0]), fourth = model.nodes.get(petals.children[3]);
  const [ax, ay] = centre(first), [bx, by] = centre(fourth);
  // (in the repeat's frame, shifted by the artboard (0, 760)): a quarter turn apart, same distance from the centre.
  const c = [350, 1090 - 760];
  near(Math.hypot(ax - c[0], ay - c[1]), Math.hypot(bx - c[0], by - c[1]), 0.5);
  near(((ax - c[0]) * (bx - c[0]) + (ay - c[1]) * (by - c[1])), 0, 1);
  assert.equal(new Set(petals.children).size, 12, "each copy has its own id");
});

test("feature sheet: meshes are drawn as a picture, envelopes bend their paths", async () => {
  const { model } = await VC.load(SHEET);
  const mesh = model.nodes.get("11");
  assert.equal(mesh.fills[0].type, "image");
  assert.equal(mesh.fills[0].image.key, "mesh:11");
  assert.equal(await model.images("mesh:11"), null, "no canvas in node: no picture");
  // The flag warp: a straight stripe comes out as a wave (its top edge's points don't lie on one line).
  const stripes = kids(model, byName(model, "<Envelope>").children[0]).filter((n) => n.type !== "text");
  assert.ok(stripes.length >= 10);
  const ys = stripes[0].shape.paths.stroke.filter((c) => c[0] === "L").map((c) => c[2]);
  assert.ok(Math.max(...ys) - Math.min(...ys) > 40, "the stripe waves");
  assert.ok(model.warnings.some((w) => /Type inside an envelope/.test(w)));
});

// ---------------------------------------------------------------- blends and clip groups

test("ribbons: a clip group clips with its first path; blends draw their steps (70, 70, 55) between the keys", async () => {
  const { model } = await VC.load(RIBBONS);
  const clip = byName(model, "<Clip Group>");
  const [mask, ...rest] = kids(model, clip.id);
  assert.equal(mask.mask, true);
  assert.equal(mask.maskType, "vector");
  assert.deepEqual(mask.fills, []);
  assert.equal(rest.length, 3);
  rest.forEach((blend, i) => {
    const n = [70, 70, 55][i];
    assert.equal(blend.name, "<Blend>");
    const [a, steps, b] = kids(model, blend.id);
    assert.equal(steps.name, `${n} steps`);
    assert.equal(steps.children.length, n);
    // A step's stroke colour is between the keys'.
    const mid = model.nodes.get(steps.children[20]);
    const ca = a.strokes[0].color, cb = b.strokes[0].color, cm = mid.strokes[0].color;
    for (const k of ["r", "g", "b"]) near(cm[k], ca[k] + (cb[k] - ca[k]) * (21 / (n + 1)), 1e-6);
    assert.equal(mid.stroke.weight, a.stroke.weight);
  });
  assert.deepEqual(model.warnings, []);
});

// ---------------------------------------------------------------- the file's forms

test("a gzip-compressed file opens the same", async () => {
  const plain = await VC.load(RIBBONS);
  const packed = await VC.load(zlib.gzipSync(RIBBONS));
  assert.equal(packed.compressed, true);
  assert.equal(packed.model.nodes.size, plain.model.nodes.size);
  assert.deepEqual([...packed.model.nodes.keys()], [...plain.model.nodes.keys()]);
});

test("version 4 blobs: an image's bytes after the marker, and inline ones", async () => {
  const png = Uint8Array.from([0x89, 0x50, 0x4e, 0x47, 1, 2, 3, 4, 5]);
  const thumb = Uint8Array.from([9, 8, 7]);
  const file = doc([{ id: 2, name: "Photo", kind: { type: "image", key: "pic", width: 40, height: 20, xf: [2, 0, 0, 2, 10, 10] } }], {
    version: 4,
    preview: { mime: "image/png", data: Buffer.from(thumb).toString("base64") },
    images: { pic: { mime: "image/png", blob: [3, png.length] } },
  });
  const json = bytesOf(JSON.stringify(file));
  const marker = Uint8Array.from([0x0a, 0, 0x56, 0x43, 0x42, 0x4c, 0x4f, 0x42, 0x53, 0]);
  const all = new Uint8Array(json.length + marker.length + 3 + png.length);
  all.set(json, 0);
  all.set(marker, json.length);
  all.set([0xaa, 0xbb, 0xcc], json.length + marker.length);
  all.set(png, json.length + marker.length + 3);
  const { model } = await VC.load(all);
  const photo = byName(model, "Photo");
  assert.equal(photo.fills[0].type, "image");
  assert.deepEqual([...(await model.images(photo.fills[0].image.key))], [...png]);
  assert.deepEqual([...(await model.thumbnail())], [...thumb]);
  assert.deepEqual(photo.transform, [2, 0, 0, 2, 10, 10]);
  assert.equal(photo.width, 40);
});

test("not a VectorCraft file: a plain message", async () => {
  await assert.rejects(VC.load(bytesOf("{\"format\":\"figcraft\"}")), /isn't a VectorCraft document/);
  await assert.rejects(VC.load(bytesOf("not json")), /isn't readable JSON/);
});

// ---------------------------------------------------------------- objects

test("objects over two artboards show in both; art off every artboard stays on the page", async () => {
  const file = doc([
    rect(2, 150, 10, 250, 50, fill(solid(1, 0, 0)), { name: "Across" }),
    rect(3, 500, 500, 520, 520, fill(solid(0, 1, 0)), { name: "Away" }),
  ]);
  file.document.artboards.push({ id: 2, name: "Second", rect: { x0: 210, y0: 0, x1: 400, y1: 100 } });
  const { model } = await VC.load(bytesOf(JSON.stringify(file)));
  const page = model.pages[0].children.map((id) => model.nodes.get(id));
  assert.deepEqual(page.map((n) => n.name), ["Board", "Second", "Layer 1"]);
  const across = nodes(model).filter((n) => n.name === "Across");
  assert.deepEqual(across.map((n) => n.id).sort(), ["2", "2@2"]);
  // In the second frame, at its own place: page x 150 is frame x -60.
  const inSecond = model.nodes.get("2@2");
  assert.deepEqual(inSecond.transform.slice(4), [150 - 210, 10]);
  assert.equal(byName(model, "Away").parent, page[2].id);
});

test("fills and strokes, opacity, blend modes, dashes, colours by model", async () => {
  const appearance = {
    items: [
      { kind: "fill", paint: { type: "solid", color: { model: "cmyk", c: 0, m: 1, y: 1, k: 0 } } },
      { kind: "stroke", paint: { type: "solid", color: { model: "gray", k: 0.25 } }, width: 3, cap: "Round", join: "Bevel", align: "Inside", dash: { pattern: [4, 2] } },
    ],
  };
  const { model } = await VC.load(bytesOf(JSON.stringify(doc([rect(2, 10, 10, 60, 40, appearance, { name: "Box", opacity: 0.5, blend: "Multiply" })]))));
  const box = byName(model, "Box");
  assert.equal(box.type, "vector");
  assert.equal(box.width, 50);
  assert.equal(box.height, 30);
  assert.deepEqual(box.fills[0].color, { r: 1, g: 0, b: 0, a: 1 });
  assert.deepEqual(box.strokes[0].color, { r: 0.75, g: 0.75, b: 0.75, a: 1 });
  assert.deepEqual(box.stroke, { weight: 3, align: "inside", join: "bevel", capStart: "round", capEnd: "round", miterLimit: 10, dashes: [4, 2], sides: null });
  assert.equal(box.opacity, 0.5);
  assert.equal(box.blend, "multiply");
  assert.deepEqual(box.shape.paths.fills[0].path[0], ["M", 0, 0]);
});

test("a stroke under a fill: one layer per appearance item", async () => {
  const appearance = { items: [
    { kind: "stroke", paint: solid(0, 0, 1), width: 8 },
    { kind: "fill", paint: solid(1, 1, 0) },
  ] };
  const { model } = await VC.load(bytesOf(JSON.stringify(doc([rect(2, 10, 10, 60, 40, appearance, { name: "Under" })]))));
  const g = byName(model, "Under");
  assert.equal(g.type, "group");
  assert.deepEqual(kids(model, g.id).map((n) => n.name), ["Stroke 8 pt", "Fill"]);
});

test("effects: drop shadow, outer glow and blur; others are named", async () => {
  const appearance = { ...fill(solid(1, 1, 1)), effects: [
    { id: "stylize.dropShadow", params: { x: 3, y: 4, blur: 5, opacity: 50, color: "#102030" }, visible: true },
    { id: "stylize.outerGlow", params: { blur: 9, opacity: 80, color: "#ff0000" }, visible: true },
    { id: "blur.gaussian", params: { radius: 2 }, visible: true },
    { id: "distort.roughen", params: {}, visible: true },
  ] };
  const { model } = await VC.load(bytesOf(JSON.stringify(doc([rect(2, 10, 10, 60, 40, appearance, { name: "Fx" })]))));
  const fx = byName(model, "Fx").effects;
  assert.deepEqual(fx.map((e) => e.type), ["dropShadow", "dropShadow", "layerBlur"]);
  assert.deepEqual(fx[0].offset, [3, 4]);
  near(fx[0].color.a, 0.5);
  assert.equal(fx[1].radius, 9);
  assert.equal(fx[2].radius, 4);
  assert.ok(model.warnings.some((w) => /Some effects aren't drawn: Roughen/.test(w)));
});

test("symbols: each instance draws the symbol's art where its matrix puts it", async () => {
  const file = doc([{ id: 2, name: "Star 1", kind: { type: "symbolinstance", symbol: "Dot", xf: [1, 0, 0, 1, 100, 50] } }]);
  file.document.symbols = [{ name: "Dot", art: rect(50, 0, 0, 10, 10, fill(solid(0, 0, 0))) }];
  const { model } = await VC.load(bytesOf(JSON.stringify(file)));
  const inst = byName(model, "Star 1");
  assert.equal(inst.type, "group");
  const [art] = kids(model, inst.id);
  assert.deepEqual(art.transform.slice(4), [100, 50]);
});

test("warp maths: the flag waves the middle line by half the bend", () => {
  assert.deepEqual(VC.warpPoint("flag", 0.5, 0, 0, 1, 0, 0), [0, 0]);
  near(VC.warpPoint("flag", 0.5, 0, 0, 1, 0.5, 0)[1], 0.25);
  near(VC.warpPoint("arch", 1, 0, 0, 1, 0, 0.2)[1], -0.8);
});

// ---------------------------------------------------------------- the skill

test("skill.md's whole example file opens", async () => {
  const text = fs.readFileSync(path.join(GALLERY, "vectorcraft", "skill.md"), "utf8");
  const blocks = [...text.matchAll(/```json\r?\n([\s\S]*?)```/g)].map((m) => m[1]);
  const whole = blocks.find((b) => /"format": "vectorcraft"/.test(b) && /"next_id"/.test(b) && !b.includes("..."));
  assert.ok(whole, "the example is there");
  const { model } = await VC.load(bytesOf(whole));
  assert.equal(model.name, "Badge");
  const frame = model.nodes.get(model.pages[0].children[0]);
  assert.equal(frame.name, "Badge");
  assert.equal(frame.width, 400);
  const bg = byName(model, "Background");
  assert.equal(bg.fills[0].type, "linear");
  assert.deepEqual(bg.fills[0].handles.from.map((v) => Math.round(v * 1000) / 1000), [0.5, 0]);
  assert.deepEqual(bg.fills[0].handles.to.map((v) => Math.round(v * 1000) / 1000), [0.5, 1]);
  const sun = byName(model, "Sun");
  near(sun.width, 160, 0.5);
  assert.equal(sun.opacity, 0.9);
  assert.equal(sun.stroke.weight, 4);
  const hello = byName(model, "Hello");
  assert.equal(hello.text.characters, "Hello");
  assert.equal(hello.text.alignH, "center");
  assert.equal(hello.text.style.family, "Segoe UI");
  assert.deepEqual(model.warnings, []);
});
