// Tests for Bug Swarm's screen effects (screenfx.js): how night falls, and what goes to the GPU.
// The WebGL part runs only in a browser (the render checks); here, the numbers behind it.
// Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const S = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-swarm", "screenfx.js"));

test("night falls as the release gets close: full day early, darkest past the end; only a dusk in the light theme", () => {
  for (const dark of [true, false]) {
    const at = k => S.ambient(600 * k, 600, dark);
    assert.equal(at(0), at(0.1), "the first minutes stay light");
    for (let k = 0.15; k < 1; k += 0.05) assert.ok(at(k + 0.05) <= at(k) + 1e-9, "it only gets darker");
    assert.ok(S.ambient(700, 600, dark) < at(1), "darkest during the last epic");
  }
  assert.ok(S.ambient(600, 600, true) < 0.65 &&S.ambient(600, 600, false) > 0.8, "a real night only in the dark theme");
  assert.equal(S.ambient(0, 0, true), S.ambient(0, 600, true));
});

test("lights and waves: the strongest first, at most the shader's room, four numbers each", () => {
  const lights = Array.from({ length: 30 }, (_, i) => [i, i * 2, 100, i / 30]);
  const p = S.pack(lights, S.MAX_LIGHTS);
  assert.equal(p.n, S.MAX_LIGHTS);
  assert.equal(p.data.length, S.MAX_LIGHTS * 4);
  assert.deepEqual([...p.data.slice(0, 4)], [29, 58, 100, Math.fround(29 / 30)]);
  const few = S.pack([[1, 2, 3, 0.5]], S.MAX_WAVES);
  assert.equal(few.n, 1);
  assert.deepEqual([...few.data.slice(4)], new Array(S.MAX_WAVES * 4 - 4).fill(0));
});

test("no WebGL: create gives null, so the page keeps its 2D canvas", () => {
  assert.equal(S.create({ getContext: () => null, addEventListener() { } }), null);
  assert.equal(S.create({ getContext: () => { throw new Error("blocked"); }, addEventListener() { } }), null);
});
