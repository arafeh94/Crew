// Playing a prototype in the design viewer: the links and flows both loaders read, and the player's pure part
// (_shared/design/design-play.js). The fixtures (design-play.*) are three frames made in FigCraft: A's button pushes to
// B; B moves on to C after 800 ms and its button goes back; C's button opens a web page. Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");

const GALLERY = path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery");
const P = require(path.join(GALLERY, "_shared", "design", "design-play.js"));
const FC = require(path.join(GALLERY, "figcraft", "figcraft-loader.js"));
const F = require(path.join(GALLERY, "figcraft", "fig-loader.js"));
const read = (n) => new Uint8Array(fs.readFileSync(path.join(__dirname, "fixtures", n)));

const FORMATS = {
  figcraft: async () => (await FC.load(read("design-play.figcraft"))).model,
  fig: () => F.load(read("design-play.fig"), {}),
};

for (const [format, load] of Object.entries(FORMATS)) {
  test(`${format}: links, delays, back, web pages and the flow are read`, async () => {
    const m = await load();
    const page = m.pages[0];
    const id = (name) => [...m.nodes.values()].find((n) => n.name === name).id;
    const links = (name) => m.nodes.get(id(name)).links;
    const push = links("Btn0")[0];
    assert.equal(push.on, "click");
    assert.deepEqual(push.action, { type: "navigate", dest: id("B") });
    assert.equal(push.transition.type, "push");
    assert.equal(push.transition.direction, "left");
    assert.equal(Math.round(push.transition.ms), 300);
    assert.equal(push.transition.easing, "easeOut");
    const wait = P.delayOf(m, id("B"));
    assert.equal(Math.round(wait.ms), 800);
    assert.equal(wait.action.dest, id("C"));
    assert.equal(wait.transition.type, "dissolve");
    assert.deepEqual(links("Btn1")[0].action, { type: "back" });
    assert.equal(links("Btn1")[0].transition, null);
    assert.deepEqual(links("Btn2")[0].action, { type: "url", url: "https://example.com" });
    assert.ok(page.stage, "the colour behind a playing prototype");

    const abc = ["A", "B", "C"].map(id);
    assert.deepEqual(P.listsOf(m, page), [{ name: "Flow 1", screens: abc }, { name: "All frames", screens: abc }]);
    assert.deepEqual(P.startOf(m, P.listsOf(m, page), null), { list: 0, screen: id("A") });
    assert.deepEqual(P.startOf(m, P.listsOf(m, page), id("Btn1")), { list: 0, screen: id("B") }, "from the selected layer's frame");
    assert.deepEqual(P.hotspots(m, id("A")), [id("Btn0")]);
    assert.equal(P.linkAt(m, id("A"), 100, 520), push, "on the button");
    assert.equal(P.linkAt(m, id("A"), 100, 100), null, "beside it");
  });
}

const node = (id, o) => ({ id, type: "frame", name: id, parent: null, children: [], visible: true, clip: false, transform: [1, 0, 0, 1, 0, 0], width: 100, height: 100, links: [], ...o });
const modelOf = (nodes) => ({ nodes: new Map(nodes.map((n) => [n.id, n])) });

test("frames play in reading order; labels and hidden frames don't, a section's do", () => {
  const at = (x, y) => ({ transform: [1, 0, 0, 1, x, y] });
  const m = modelOf([node("d", at(0, 300)), node("b", at(200, 10)), node("a", at(0, 0)), node("t", { type: "text", ...at(0, -50) }),
    node("h", { visible: false }), node("s", { type: "section", children: ["c"], ...at(400, 0) }), node("c", { parent: "s" })]);
  const page = { children: ["d", "b", "a", "t", "h", "s"], flows: [{ name: "Alone", start: "a" }] };
  assert.deepEqual(P.screensOf(m, page), ["a", "b", "c", "d"]);
  assert.deepEqual(P.listsOf(m, page).map((l) => l.name), ["All frames"], "a flow that leads nowhere isn't offered");
  assert.equal(P.startOf(modelOf([]), P.listsOf(modelOf([]), { children: [] }), null), null, "an empty page has nothing to play");
});

test("links that lead in a circle end", () => {
  const to = (dest) => [{ on: "click", action: { type: "navigate", dest } }];
  const m = modelOf([node("a", { links: to("b") }), node("b", { links: to("a") }), node("x", { links: to("gone") })]);
  assert.deepEqual(P.reachable(m, "a"), ["a", "b"]);
  assert.deepEqual(P.reachable(m, "x"), ["x"], "a link to a frame that's gone");
});

test("a clipped-out layer's link isn't clickable; the front link wins", () => {
  const link = (n) => [{ on: "click", action: { type: "url", url: n } }];
  const m = modelOf([node("f", { clip: true, children: ["low", "top", "out"], links: link("frame") }),
    node("low", { parent: "f", links: link("low") }), node("top", { parent: "f", width: 50, links: link("top") }),
    node("out", { parent: "f", transform: [1, 0, 0, 1, 150, 0], links: link("out") })]);
  assert.equal(P.linkAt(m, "f", 20, 20).action.url, "top");
  assert.equal(P.linkAt(m, "f", 70, 20).action.url, "low");
  assert.equal(P.linkAt(m, "f", 170, 20), null);
});

test("a delay never opens a web page by itself", () => {
  const m = modelOf([node("a", { links: [{ on: "delay", ms: 1, action: { type: "url", url: "https://example.com" } }] })]);
  assert.equal(P.delayOf(m, "a"), null);
});

test("transitions start at the old screen and end at the new one, their numbers kept in reason", () => {
  for (const type of ["push", "slideIn", "slideOut", "moveIn", "moveOut", "dissolve"]) {
    const end = P.mix({ type, direction: "left" }, 1);
    assert.deepEqual(end.to, { x: 0, y: 0, a: 1 }, type);
  }
  assert.deepEqual(P.mix({ type: "push", direction: "left" }, 0), { from: { x: 0, y: 0, a: 1 }, to: { x: 1, y: 0, a: 1 }, front: "to" });
  assert.equal(P.transition("instant", null, 300), null);
  assert.equal(P.transition("smartAnimate", null, 300).type, "dissolve");
  assert.equal(P.transition("push", "left", 1e9).ms, 10000);
  assert.equal(P.delay("x"), 0);
  for (const e of ["linear", "easeIn", "easeOut", "easeInOut", "bouncy"]) { assert.equal(P.ease(e, 0), 0); assert.equal(P.ease(e, 1), 1); }
});
