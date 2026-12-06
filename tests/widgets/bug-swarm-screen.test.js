// Tests for Bug Swarm's screen effects (screenfx.js): what goes to the GPU, and the fallback without WebGL.
// The WebGL part runs only in a browser (the render checks); here, the numbers behind it.
// Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const S = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-swarm", "screenfx.js"));

test("shock waves: the strongest first, at most the shader's room, four numbers each", () => {
  const waves = Array.from({ length: 10 }, (_, i) => [i, i * 2, 100, i / 10]);
  const p = S.pack(waves, S.MAX_WAVES);
  assert.equal(p.n, S.MAX_WAVES);
  assert.equal(p.data.length, S.MAX_WAVES * 4);
  assert.deepEqual([...p.data.slice(0, 4)], [9, 18, 100, Math.fround(0.9)]);
  const few = S.pack([[1, 2, 3, 0.5]], S.MAX_WAVES);
  assert.equal(few.n, 1);
  assert.deepEqual([...few.data.slice(4)], new Array(S.MAX_WAVES * 4 - 4).fill(0));
});

test("no WebGL: create gives null, so the page keeps its 2D canvas", () => {
  assert.equal(S.create({ getContext: () => null, addEventListener() { } }), null);
  assert.equal(S.create({ getContext: () => { throw new Error("blocked"); }, addEventListener() { } }), null);
});
