// Run: node --test tests/widgets/delayed-loading.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";

const require = createRequire(import.meta.url);
const { delayedLoading } = require("../../src/Crew.App/WidgetGallery/jira-chat/delayed-loading.js");

// A fake clock: timers fire only when the test advances time.
function clock() {
  let now = 0, next = 1;
  const timers = new Map();
  return {
    now: () => now,
    setTimeout: (fn, ms) => { const id = next++; timers.set(id, { at: now + ms, fn }); return id; },
    clearTimeout: id => timers.delete(id),
    advance(ms) {
      const end = now + ms;
      for (;;) {
        const due = [...timers.entries()].filter(([, t]) => t.at <= end).sort((a, b) => a[1].at - b[1].at)[0];
        if (!due) break;
        timers.delete(due[0]); now = due[1].at; due[1].fn();
      }
      now = end;
    },
  };
}

function setup() {
  const c = clock();
  const changes = [];
  const loader = delayedLoading({ delay: 300, minShow: 600, onChange: v => changes.push([c.now(), v]), ...c });
  return { c, changes, loader };
}

test("a fast load never shows the loader", () => {
  const { c, changes, loader } = setup();
  let done = null;
  loader.start();
  c.advance(250);
  loader.finish(shown => { done = [c.now(), shown]; });
  c.advance(1000);
  assert.deepEqual(changes, []);
  assert.deepEqual(done, [250, false]);
  assert.equal(loader.shown, false);
});

test("a slow load shows the loader after the delay and hides it when done", () => {
  const { c, changes, loader } = setup();
  let done = null;
  loader.start();
  c.advance(299);
  assert.equal(loader.shown, false);
  c.advance(1);
  assert.equal(loader.shown, true);
  c.advance(2000);            // still loading: stays up
  assert.equal(loader.shown, true);
  loader.finish(shown => { done = [c.now(), shown]; });
  c.advance(0);
  assert.deepEqual(changes, [[300, true], [2300, false]]);
  assert.deepEqual(done, [2300, true]);
});

test("a load ending just after the loader shows keeps it up for minShow", () => {
  const { c, changes, loader } = setup();
  let done = null;
  loader.start();
  c.advance(350);             // shown at 300
  loader.finish(shown => { done = [c.now(), shown]; });
  c.advance(100);
  assert.equal(loader.shown, true, "still held at 450");
  c.advance(1000);
  assert.deepEqual(changes, [[300, true], [900, false]]);
  assert.deepEqual(done, [900, true]);
});

test("a new start cancels the previous load's timers", () => {
  const { c, changes, loader } = setup();
  let first = false;
  loader.start();
  c.advance(400);             // shown
  loader.finish(() => { first = true; });
  loader.start();             // switched tickets before the hold ended
  c.advance(1000);
  assert.equal(first, false, "the old load's callback never runs");
  assert.deepEqual(changes, [[300, true], [400, false], [700, true]]);
});

test("dispose clears timers and never calls back", () => {
  const { c, changes, loader } = setup();
  let called = false;
  loader.start();
  c.advance(400);
  loader.finish(() => { called = true; });
  loader.dispose();
  c.advance(2000);
  assert.equal(called, false);
  assert.equal(loader.shown, false);
  assert.deepEqual(changes, [[300, true], [400, false]]);
});

test("timers are called unbound, as browsers require", () => {
  // window.setTimeout throws "Illegal invocation" when called as a method of another object.
  const c = clock();
  const strict = fn => function (...a) { if (this !== undefined && this !== globalThis) throw new TypeError("Illegal invocation"); return fn(...a); };
  const loader = delayedLoading({ setTimeout: strict(c.setTimeout), clearTimeout: strict(c.clearTimeout), now: c.now });
  assert.doesNotThrow(() => { loader.start(); c.advance(400); loader.finish(() => {}); c.advance(1000); });
});
