// Tests for the Test Runs gallery widget (runs.js). Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const R = require("../../src/Crew.App/WidgetGallery/test-runs/runs.js");

const make = (id, at, o = {}) => ({ ...R.create({ key: "AB-1", env: "uat", by: { id: "u1", name: "Sam" }, list: ["one", "two", "three"], now: at, id }), ...o });
const mark = (run, s) => { run.steps.forEach((x, i) => { x.r = +s[i]; }); return run; };

test("steps come one from each line, without list marks", () => {
  assert.deepEqual(R.steps("1. Open it\n\n- Save it\r\n  * Close it  \n3 items show"), ["Open it", "Save it", "Close it", "3 items show"]);
  assert.equal(R.steps("x\n".repeat(200)).length, R.STEPS);
});

test("a run goes from not started to passed or failed", () => {
  const run = make("aaaaaaaa", 1);
  assert.deepEqual([R.state(run), R.canFinish(run)], ["new", false]);
  assert.deepEqual([R.state(mark(run, "110")), R.canFinish(run)], ["running", false]);
  assert.equal(R.canFinish(mark(run, "120")), true);
  run.done = true;
  assert.equal(R.state(run), "failed");
  assert.equal(R.state(mark(run, "111")), "passed");
  assert.equal(R.canFinish(run), false);
});

test("writing a run keeps the others on the task, and deleting takes out only its own", () => {
  const theirs = make("bbbbbbbb", 5), mine = make("aaaaaaaa", 9);
  let v = R.put(R.put(null, theirs), mine);
  assert.deepEqual(v.runs.map(r => r.id), ["aaaaaaaa", "bbbbbbbb"]);
  v = R.put(v, mark(make("aaaaaaaa", 10), "100"));
  assert.deepEqual([v.runs.length, v.runs[0].steps[0].r], [2, 1]);
  assert.deepEqual(R.put(v, mine, true).runs.map(r => r.id), ["bbbbbbbb"]);
  assert.deepEqual(R.read(JSON.parse(JSON.stringify(v)), "AB-1")[0].key, "AB-1");
});

test("the property never passes Jira's limit, and the run just written always stays", () => {
  let v = null;
  for (let i = 0; i < 8; i++) { const r = make("aaaaaaa" + i, i); r.steps = Array.from({ length: 10 }, () => ({ t: "s".repeat(200), r: 2, note: "n".repeat(500), title: "", bug: "" })); v = R.put(v, r); }
  assert.ok(JSON.stringify(v).length < 32768);
  assert.equal(v.runs[0].id, "aaaaaaa7");
  assert.ok(v.runs.length > 1);
});

test("a broken run read from Jira is dropped, odd values are put right", () => {
  const good = { id: "aaaaaaaa", env: "uat", by: { id: "u" }, at: 1, steps: [{ t: "one", r: 7, bug: "<x>" }] };
  const [r, ...rest] = R.read({ v: 1, runs: [good, null, { id: "x" }, { ...good, steps: [] }] }, "AB-1");
  assert.equal(rest.length, 0);
  assert.deepEqual([r.by.name, r.steps[0].r, r.steps[0].bug], ["Someone", 0, ""]);
  assert.deepEqual(R.read("junk", "AB-1"), []);
});

test("the bug says what was done, what happened, where, and for which task", () => {
  const run = mark(make("aaaaaaaa", 1), "120"); run.steps[1].note = "It said 08:00.";
  const b = R.bug(run, 1, "Late arrivals");
  assert.equal(b.project, "AB"); assert.equal(b.summary, "two: fails on uat");
  assert.equal(b.description, "Found while testing AB-1 (Late arrivals) on uat.\n\nSteps:\n- one\n- two\n\nWhat happened:\n\nIt said 08:00.");
  run.steps[1].title = "Wrong time"; assert.equal(R.bug(run, 1).summary, "Wrong time");
});

test("running runs come first, then new ones, then finished", () => {
  const l = [make("aaaaaaa1", 9, { done: true }), make("aaaaaaa2", 1), mark(make("aaaaaaa3", 2), "100")];
  assert.deepEqual(R.sort(l).map(r => r.id), ["aaaaaaa3", "aaaaaaa2", "aaaaaaa1"]);
});
