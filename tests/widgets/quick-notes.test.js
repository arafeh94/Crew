// Tests for the quick notes widget's logic. Run: node --test tests/widgets
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const N = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "quick-notes", "notes.js"));

const note = (id, created, extra = {}) => ({ id, text: "", color: "", pinned: false, created, updated: created, ...extra });

test("a new note is empty, plain, unpinned and has a unique id", () => {
  const a = N.create(1000), b = N.create(1000);
  assert.deepEqual({ ...a, id: "" }, { id: "", text: "", color: "", pinned: false, created: 1000, updated: 1000 });
  assert.notEqual(a.id, b.id);
});

test("stored notes are cleaned: junk dropped, duplicates dropped, bad fields reset", () => {
  assert.deepEqual(N.normalize(null), []);
  assert.deepEqual(N.normalize({ id: "x" }), []);
  const list = N.normalize([
    note("a", 5, { color: "accent", pinned: true, text: "hi" }),
    null, 7, { text: "no id" },
    note("a", 9),
    { id: "b", text: 3, color: "pink", pinned: "yes", created: 4 },
  ]);
  assert.deepEqual(list.map(n => n.id), ["a", "b"]);
  assert.equal(list[0].color, "accent");
  assert.deepEqual(list[1], { id: "b", text: "", color: "", pinned: false, created: 4, updated: 4 });
});

test("pinned notes come first, then newest first; editing doesn't reorder", () => {
  const list = [note("old", 1, { updated: 99 }), note("new", 3), note("pin", 2, { pinned: true })];
  assert.deepEqual(N.sorted(list).map(n => n.id), ["pin", "new", "old"]);
  assert.deepEqual(list.map(n => n.id), ["old", "new", "pin"], "sorted doesn't change its input");
});

test("search needs every word, in any order, case ignored", () => {
  const list = [note("a", 1, { text: "Deploy PROJ-12 on Friday" }), note("b", 2, { text: "friday lunch" })];
  assert.deepEqual(N.filter(list, "friday").map(n => n.id), ["a", "b"]);
  assert.deepEqual(N.filter(list, "proj-12 FRIDAY").map(n => n.id), ["a"]);
  assert.deepEqual(N.filter(list, "  ").map(n => n.id), ["a", "b"]);
  assert.deepEqual(N.filter(list, "monday"), []);
});

test("issue keys are found once each, in order; lower case and lone words are not keys", () => {
  assert.deepEqual(N.issueKeys("See PROJ-12 and AB2-7, then PROJ-12 again"), ["PROJ-12", "AB2-7"]);
  assert.deepEqual(N.issueKeys("proj-12, COVID-19x, -12, PROJ-, P-1"), []);
  assert.deepEqual(N.issueKeys(""), []);
});

test("update changes one note and stamps it", () => {
  const list = [note("a", 1), note("b", 1)];
  const out = N.update(list, "b", { text: "x" }, 50);
  assert.deepEqual(out[1], { ...list[1], text: "x", updated: 50 });
  assert.equal(out[0], list[0]);
});

test("a deleted note comes back where it was with Undo, once", () => {
  const list = [note("a", 1), note("b", 2), note("c", 3)];
  const r = N.remove(list, "b");
  assert.deepEqual(r.notes.map(n => n.id), ["a", "c"]);
  const back = N.restore(r.notes, r.removed, r.index);
  assert.deepEqual(back.map(n => n.id), ["a", "b", "c"]);
  assert.equal(N.restore(back, r.removed, r.index), back);
  assert.deepEqual(N.remove(list, "zz"), { notes: list, removed: null, index: -1 });
});

test("times read as just now, minutes, hours, yesterday, then a date", () => {
  const now = new Date(2026, 11, 2, 15, 0).getTime();
  assert.equal(N.ago(now - 20e3, now), "Just now");
  assert.equal(N.ago(now - 5 * 60e3, now), "5 min ago");
  assert.equal(N.ago(now - 3 * 3600e3, now), "3 h ago");
  assert.equal(N.ago(new Date(2026, 11, 1, 23, 0).getTime(), now), "Yesterday");
  assert.match(N.ago(new Date(2026, 10, 20).getTime(), now), /20/);
  assert.match(N.ago(new Date(2025, 10, 20).getTime(), now), /2025/);
});
