// Playing a prototype in the design viewer: the links, flows and variables both loaders read, and the rules
// (_shared/design/design-play.js). Fixtures made in FigCraft and exported by it to .fig: design-play.* is three frames
// (A's button pushes to B; B moves on to C after 800 ms and its button goes back; C's button opens a web page);
// design-play-full.* has popups, hover, press, key, scroll and component-state links, variables, modes and a condition.
// Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");

const GALLERY = path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery");
const D = require(path.join(GALLERY, "_shared", "design", "design-core.js"));
const P = require(path.join(GALLERY, "_shared", "design", "design-play.js"));
const FC = require(path.join(GALLERY, "figcraft", "figcraft-loader.js"));
const F = require(path.join(GALLERY, "figcraft", "fig-loader.js"));
const read = (n) => new Uint8Array(fs.readFileSync(path.join(__dirname, "fixtures", n)));
const FORMATS = {
  figcraft: async (n) => (await FC.load(read(`${n}.figcraft`))).model,
  fig: (n) => F.load(read(`${n}.fig`), {}),
};
const textSize = (n) => ({ width: n.text.characters.length * 10, height: 20 });
const near = (a, b, eps = 1e-3) => assert.ok(Math.abs(a - b) <= eps, `${a} ≈ ${b}`);

for (const [format, load] of Object.entries(FORMATS)) {
  test(`${format}: links, delays, back, web pages and the flow are read`, async () => {
    const m = await load("design-play");
    const page = m.pages[0];
    const id = (name) => [...m.nodes.values()].find((n) => n.name === name).id;
    const links = (name) => m.nodes.get(id(name)).links;
    const push = links("Btn0")[0];
    assert.equal(push.on, "click");
    assert.equal(push.actions[0].type, "navigate");
    assert.equal(push.actions[0].dest, id("B"));
    const tr = push.actions[0].transition;
    assert.deepEqual([tr.type, tr.direction, Math.round(tr.ms), tr.easing], ["push", "left", 300, "easeOut"]);
    const wait = P.delaysOf(m, id("B"))[0].link;
    assert.equal(Math.round(wait.ms), 800);
    assert.equal(wait.actions[0].dest, id("C"));
    assert.equal(wait.actions[0].transition.type, "dissolve");
    assert.equal(links("Btn1")[0].actions[0].type, "back");
    assert.deepEqual(links("Btn2")[0].actions, [{ type: "url", url: "https://example.com" }]);
    assert.ok(page.stage, "the colour behind a playing prototype");

    const abc = ["A", "B", "C"].map(id);
    assert.deepEqual(P.listsOf(m, page), [{ name: "Flow 1", screens: abc }, { name: "All frames", screens: abc }]);
    assert.deepEqual(P.startOf(m, P.listsOf(m, page), null), { list: 0, screen: id("A") });
    assert.deepEqual(P.startOf(m, P.listsOf(m, page), id("Btn1")), { list: 0, screen: id("B") }, "from the selected layer's frame");
    assert.deepEqual(P.hotspots(m, id("A")), [id("Btn0")]);
    assert.deepEqual(P.under(m, id("A"), 100, 520, ["click"]), [id("Btn0")], "on the button");
    assert.deepEqual(P.under(m, id("A"), 100, 100, ["click"]), [], "beside it");
  });

  test(`${format}: popups, hover, keys, scrolling and component states are read`, async () => {
    const m = await load("design-play-full");
    const node = (name) => [...m.nodes.values()].find((n) => n.name === name);
    const first = (name, i) => node(name).links[i || 0];
    const open = first("Open").actions[0];
    assert.deepEqual([open.type, open.dest, open.place.position, open.place.closeOutside], ["overlay", node("Popup").id, "center", true]);
    near(open.place.background.a, 0.502);
    assert.deepEqual([open.transition.type, open.transition.direction], ["moveIn", "top"]);
    assert.equal(first("Hover").on, "hover");
    assert.equal(first("Hover").actions[0].place.position, "bottomCenter");
    assert.equal(first("Close").actions[0].type, "close");
    assert.deepEqual([first("Swap").actions[0].type, first("Swap").actions[0].dest], ["swap", node("Popup 2").id]);
    assert.deepEqual([first("Badge").on, first("Badge", 1).on], ["enter", "leave"]);
    assert.equal(first("Up").actions[0].type, "scroll");
    assert.equal(first("Smart").actions[0].transition.type, "smartAnimate");
    assert.equal(first("Smart").actions[0].transition.easing, "easeInOut");
    const press = (o) => ({ keyCode: 0, shiftKey: false, ctrlKey: false, altKey: false, metaKey: false, ...o });
    assert.equal(P.keyLinks(m, node("Home").id, "key", press({ keyCode: 13 })).length, 1);
    assert.equal(P.keyLinks(m, node("Home").id, "key", press({ keyCode: 13, shiftKey: true })).length, 0);
    assert.equal(P.keyLinks(m, node("Details").id, "key", press({ keyCode: 75, shiftKey: true })).length, 1);

    const copy = [...m.nodes.values()].find((n) => n.type === "instance");
    const hover = P.linksOf(m, copy).find((l) => l.on === "hover");
    assert.equal(hover.actions[0].type, "state", "a copy has its component's links");
    const to = hover.actions[0].dest;
    assert.equal(P.instanceFor(m, copy.id, to), copy.id);
    const st = P.state();
    st.states.set(copy.id, to);
    const changed = P.live(m, st, textSize);
    assert.deepEqual(changed.nodes.get(copy.id).fills, m.nodes.get(to).fills);
    assert.deepEqual(P.linksOf(changed, changed.nodes.get(copy.id)), [], "the other state has no links");
    assert.notDeepEqual(m.nodes.get(copy.id).fills, m.nodes.get(to).fills, "the file's own model stays");
  });

  test(`${format}: variables, expressions, modes and conditions`, async () => {
    const m = await load("design-play-full");
    const node = (name, from) => [...(from || m).nodes.values()].find((n) => n.name === name);
    const variable = (name) => m.variables.variables.find((v) => v.name === name).id;
    const st = P.state();
    const click = (name) => {
      const n = node(name);
      const go = (list) => {
        for (const a of list) {
          if (a.type === "set") st.vars.set(a.variable, P.settingOf(m, st, a, n.id));
          else if (a.type === "mode") st.modes.set(a.collection, a.mode);
          else if (a.type === "if") return go(P.blockOf(m, st, a, n.id));
          else return a.type;
        }
        return "";
      };
      return go(n.links[0].actions);
    };
    assert.equal(click("If"), "overlay", "count 0: (0 * 2 - 1) / 3 < 0");
    st.vars.set(variable("count"), 3);
    st.vars.set(variable("on"), false);
    assert.equal(click("If"), "", "neither: the else sets it to 5");
    assert.equal(st.vars.get(variable("count")), 5);
    st.vars.delete(variable("on"));
    assert.equal(click("If"), "navigate", "count 5 and on");
    click("Plus");
    assert.equal(st.vars.get(variable("count")), 6);
    assert.equal(st.vars.get(variable("label")), "Items: 6", "a number joins a text without decimals");
    assert.equal(st.vars.get(variable("on")), false);
    let now = P.live(m, st, textSize);
    const text = node("Count", now);
    assert.equal(text.text.characters, "Items: 6");
    assert.equal(text.width, 80, "the box fits the new text");
    assert.equal(node("Badge", now).visible, false);
    assert.deepEqual(node("Smart", now).radii, [6, 6, 6, 6]);
    assert.equal(node("Count").text.characters, "0");
    assert.equal(node("Hover", now), node("Hover"), "a layer nothing changed is the file's own");
    click("Mode");
    now = P.live(m, st, textSize);
    near(node("Themed", now).fills[0].color.r, 0x11 / 255);
    near(P.valueOf(m, st, variable("alias"), null).r, 0x11 / 255);
    st.vars.set(variable("count"), 1);
    assert.equal(click("If"), "overlay", "the second condition");
  });
}

const node = (id, o) => ({ id, type: "frame", name: id, parent: null, children: [], visible: true, clip: false, transform: [1, 0, 0, 1, 0, 0], width: 100, height: 100, fills: [], strokes: [], effects: [], links: [], ...o });
const modelOf = (nodes, o) => ({ nodes: new Map(nodes.map((n) => [n.id, n])), ...o });
const at = (x, y) => ({ transform: [1, 0, 0, 1, x, y] });

test("frames play in reading order; labels and hidden frames don't, a section's do", () => {
  const m = modelOf([node("d", at(0, 300)), node("b", at(200, 10)), node("a", at(0, 0)), node("t", { type: "text", ...at(0, -50) }),
    node("h", { visible: false }), node("s", { type: "section", children: ["c"], ...at(400, 0) }), node("c", { parent: "s" })]);
  const page = { children: ["d", "b", "a", "t", "h", "s"], flows: [{ name: "Alone", start: "a" }] };
  assert.deepEqual(P.screensOf(m, page), ["a", "b", "c", "d"]);
  assert.deepEqual(P.listsOf(m, page).map((l) => l.name), ["All frames"], "a flow that does nothing isn't offered");
  assert.equal(P.startOf(modelOf([]), P.listsOf(modelOf([]), { children: [] }), null), null, "an empty page has nothing to play");
});

test("links that lead in a circle end, and a popup's links lead on", () => {
  const to = (dest, type) => [{ on: "click", actions: [{ type: type || "navigate", dest }] }];
  const m = modelOf([node("a", { links: to("b") }), node("b", { links: to("a") }), node("x", { links: to("gone") }), node("p", { links: to("b") }), node("o", { links: to("p", "overlay") })]);
  assert.deepEqual(P.reachable(m, "a"), ["a", "b"]);
  assert.deepEqual(P.reachable(m, "x"), ["x"], "a link to a frame that's gone");
  assert.deepEqual(P.reachable(m, "o"), ["o", "b", "a"]);
});

test("a clipped-out layer's link isn't clickable; the front link comes first, then those around it", () => {
  const link = [{ on: "click", actions: [] }];
  const m = modelOf([node("f", { clip: true, children: ["low", "top", "out"], links: link }), node("low", { parent: "f", links: link }),
    node("top", { parent: "f", width: 50, links: link }), node("out", { parent: "f", links: link, ...at(150, 0) })]);
  assert.deepEqual(P.under(m, "f", 20, 20, ["click"]), ["top", "f"]);
  assert.deepEqual(P.under(m, "f", 70, 20, ["click"]), ["low", "f"]);
  assert.deepEqual(P.under(m, "f", 170, 20, ["click"]), []);
  assert.deepEqual(P.under(m, "f", 20, 20, ["hover"]), []);
});

test("transitions start at the old screen and end at the new one, their numbers kept in reason", () => {
  for (const type of ["push", "slideIn", "slideOut", "moveIn", "moveOut", "dissolve"]) assert.deepEqual(P.mix({ type, direction: "left" }, 1).to, { x: 0, y: 0, a: 1 }, type);
  assert.deepEqual(P.mix({ type: "push", direction: "left" }, 0), { from: { x: 0, y: 0, a: 1 }, to: { x: 1, y: 0, a: 1 }, front: "to" });
  assert.equal(P.transition("instant", null, 300), null);
  assert.equal(P.transition("smartAnimate", null, 300).type, "smartAnimate");
  assert.equal(P.transition("push", "left", 1e9).ms, 10000);
  assert.equal(P.delay("x"), 0);
  const curves = ["linear", "easeIn", "easeOut", "easeInOut", "easeOutBack", "bouncy", P.curve("bezier", [0.1, 0.2, 0.3, 0.4]), P.curve("spring", [1, 100, 15])];
  for (const e of curves) { assert.equal(P.ease(e, 0), 0); assert.equal(P.ease(e, 1), 1); assert.ok(Number.isFinite(P.ease(e, 0.5))); near(P.ease(e, 0.9999), 1, 0.01); }
  assert.equal(P.curve("spring", [0, 1, 1]), null);
});

test("keys are read as FigCraft and Figma write them", () => {
  assert.deepEqual(P.keyNamed("Ctrl+Alt+Delete"), { code: 46, shift: false, ctrl: true, alt: true, meta: false });
  assert.deepEqual(P.keyCoded([16, 75]), P.keyNamed("Shift+K"));
  assert.equal(P.keyNamed("ArrowDown").code, 40);
  assert.equal(P.keyNamed("F2").code, 113);
  assert.equal(P.keyNamed("Gamepad A"), null);
});

test("expressions that don't work out give nothing", () => {
  const e = (op, ...v) => P.evaluate(modelOf([]), P.state(), { op, args: v.map((value) => ({ value })) }, null);
  assert.equal(e("divide", 1, 0), undefined);
  assert.equal(e("subtract", "a", 1), undefined);
  assert.equal(e("less", "a", 1), undefined);
  assert.equal(e("add", 0.1, 0.2) > 0.3, true);
  assert.equal(e("add", "n", 0.30000000000000004), "n0.3");
  assert.equal(P.evaluate(modelOf([]), P.state(), { variable: "gone" }, null), undefined);
});

test("aliases that go in a circle end", () => {
  const variables = { collections: [{ id: "c", modes: [{ id: "1", name: "One" }] }], variables: [{ id: "a", collection: "c", type: "number", values: { 1: { alias: "b" } } }, { id: "b", collection: "c", type: "number", values: { 1: { alias: "a" } } }] };
  assert.equal(P.valueOf(modelOf([], { variables }), P.state(), "a", null), undefined);
});

test("auto layout closes up when a layer in it hides", () => {
  const variables = { collections: [], variables: [{ id: "v", collection: "c", type: "boolean", values: { 1: true } }] };
  const layout = { mode: "vertical", gap: 10, padding: [5, 5, 5, 5], mainAlign: "min", crossAlign: "min" };
  const m = modelOf([node("f", { layout, child: { sizingV: "hug", sizingH: "fixed" }, height: 90, children: ["a", "b", "c"] }),
    ...["a", "b", "c"].map((id, i) => node(id, { parent: "f", height: 20, ...at(5, 5 + i * 30), binds: id === "b" ? { visible: "v" } : {} }))], { variables });
  const st = P.state();
  st.vars.set("v", false);
  const now = P.live(m, st, textSize);
  assert.equal(now.nodes.get("c").transform[5], 35);
  assert.equal(now.nodes.get("f").height, 60);
  assert.equal(m.nodes.get("f").height, 90);
});

test("smart animate moves what matches and fades the rest", () => {
  const solid = (r) => [{ type: "solid", visible: true, opacity: 1, color: { r, g: 0, b: 0, a: 1 } }];
  const m = modelOf([node("A", { children: ["a1", "a2"] }), node("a1", { type: "rectangle", name: "box", parent: "A", fills: solid(0) }), node("a2", { type: "rectangle", name: "old", parent: "A" }),
    node("B", { children: ["b1", "b2"], ...at(500, 0) }), node("b1", { type: "rectangle", name: "box", parent: "B", width: 200, fills: solid(1), ...at(40, 0) }), node("b2", { type: "rectangle", name: "new", parent: "B" })]);
  const step = P.tween(m, "A", m, "B");
  const f = step(0.5);
  assert.deepEqual(f.nodes.get(f.root).transform, [1, 0, 0, 1, 0, 0]);
  assert.deepEqual(f.nodes.get(f.root).children, ["b1", "a:a2", "b2"]);
  const box = f.nodes.get("b1");
  assert.deepEqual([box.transform[4], box.width, box.fills[0].color.r], [20, 150, 0.5]);
  assert.equal(f.nodes.get("a:a2").opacity, 0.5);
  assert.equal(step(1).nodes.get("b2").opacity, 1);
  assert.equal(step(1).nodes.get("a:a2").opacity, 0);
  assert.deepEqual(D.bounds({ nodes: f.nodes }, "b1"), [20, 0, 150, 100]);
});

test("popups go where the design says", () => {
  const view = [0, 0, 300, 600], t = [20, 200, 80, 30];
  assert.deepEqual(P.popupAt({ position: "center" }, 200, 100, view, t), [50, 250]);
  assert.deepEqual(P.popupAt({ position: "bottomRight" }, 200, 100, view, t), [100, 500]);
  assert.deepEqual(P.popupAt({ position: "manual", offset: [0, 30] }, 200, 100, view, t), [20, 230]);
  assert.deepEqual(P.popupAt({ position: "manual", offset: null }, 200, 100, view, t), [20, 230], "right below it");
  assert.deepEqual(P.popupAt({ position: "topLeft", anchor: "triggerOutside" }, 200, 100, view, t), [20, 100]);
});
