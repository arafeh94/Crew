// Tests for the notes widget's logic and its storage layer. Run: node --test tests/widgets/quick-notes.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "quick-notes");
const N = require(path.join(dir, "notes.js"));
const Store = require(path.join(dir, "store.js"));

const note = (id, updatedAt, extra = {}) => ({ id, text: "", color: "grey", pinned: false, createdAt: updatedAt, updatedAt, items: [], files: [], ...extra });
const ref = (id, extra = {}) => ({ id, name: `${id}.png`, size: 10, type: "image/png", isImage: true, storageKey: `notes.file.${id}`, ...extra });

// ---- model

test("a new note is empty, grey, unpinned, with no items or files and a unique id", () => {
  const a = N.create(1000), b = N.create(1000);
  assert.deepEqual({ ...a, id: "" }, { id: "", text: "", color: "grey", pinned: false, createdAt: 1000, updatedAt: 1000, items: [], files: [] });
  assert.notEqual(a.id, b.id);
});

test("stored notes are cleaned: junk and duplicates dropped, bad fields reset, items and files checked", () => {
  assert.deepEqual(N.normalize(null), []);
  const list = N.normalize([
    note("a", 5, { color: "teal", pinned: true, text: "hi", items: [{ id: "i", text: "x", done: true }, { id: "i" }, null, { text: "no id" }],
      files: [ref("f"), { id: "g" }, ref("f")] }),
    null, 7, { text: "no id" }, note("a", 9),
    { id: "b", text: 3, color: "pink", pinned: "yes", createdAt: 4 },
  ]);
  assert.deepEqual(list.map(n => n.id), ["a", "b"]);
  assert.equal(list[0].color, "teal");
  assert.deepEqual(list[0].items, [{ id: "i", text: "x", done: true }]);
  assert.deepEqual(list[0].files, [ref("f")]);
  assert.deepEqual(list[1], { id: "b", text: "", color: "grey", pinned: false, createdAt: 4, updatedAt: 4, items: [], files: [] });
});

test("the first widget's notes migrate: text, pinned and times kept, colour mapped to the closest", () => {
  const out = N.migrateLegacy([
    { id: "a", text: "hello", color: "accent", pinned: true, created: 5, updated: 9 },
    { id: "b", text: "x", color: "critical", pinned: false, created: 3 },
    { id: "c", color: "nope" }, "junk",
  ]);
  assert.deepEqual(out[0], { id: "a", text: "hello", color: "orange", pinned: true, createdAt: 5, updatedAt: 9, items: [], files: [] });
  assert.equal(out[1].color, "rose");
  assert.equal(out[1].updatedAt, 3);
  assert.equal(out[2].color, "grey");
  assert.equal(out.length, 3);
  assert.deepEqual(N.migrateLegacy({}), []);
});

test("prefs default to grid and keep a selected note", () => {
  assert.deepEqual(N.normalizePrefs(null), { view: "grid", schemaVersion: 1 });
  assert.deepEqual(N.normalizePrefs({ view: "list", selectedId: "a" }), { view: "list", selectedId: "a", schemaVersion: 1 });
  assert.deepEqual(N.normalizePrefs({ view: "tiles", selectedId: 3 }), { view: "grid", schemaVersion: 1 });
});

test("pinned first, then last changed first", () => {
  const list = [note("old", 1), note("new", 3), note("pin", 2, { pinned: true })];
  assert.deepEqual(N.sorted(list).map(n => n.id), ["pin", "new", "old"]);
  assert.deepEqual(list.map(n => n.id), ["old", "new", "pin"], "sorted doesn't change its input");
});

test("search looks in text, checklist items and file names, case ignored", () => {
  const list = [
    note("t", 1, { text: "Deploy INSTRUCT-12 Friday" }),
    note("i", 2, { items: [{ id: "x", text: "Buy milk", done: false }] }),
    note("f", 3, { files: [ref("q", { name: "Report-Q3.pdf" })] }),
  ];
  assert.deepEqual(N.filter(list, "instruct-12").map(n => n.id), ["t"]);
  assert.deepEqual(N.filter(list, "MILK").map(n => n.id), ["i"]);
  assert.deepEqual(N.filter(list, "q3.pdf").map(n => n.id), ["f"]);
  assert.deepEqual(N.filter(list, "  ").map(n => n.id), ["t", "i", "f"]);
  assert.deepEqual(N.filter(list, "nothing"), []);
});

test("issue keys come from text and items, once each, in order", () => {
  const n = note("a", 1, { text: "See INSTRUCT-1011 and AB2-7", items: [{ id: "i", text: "then INSTRUCT-1011 and OPS-3", done: false }] });
  assert.deepEqual(N.issues(n), ["INSTRUCT-1011", "AB2-7", "OPS-3"]);
  assert.deepEqual(N.issues(note("b", 1, { text: "proj-12, P-1, -12" })), []);
});

test("a note is empty with no text, no item text and no files", () => {
  assert.equal(N.isEmpty(note("a", 1, { text: "  ", items: [{ id: "i", text: " ", done: true }] })), true);
  assert.equal(N.isEmpty(note("a", 1, { items: [{ id: "i", text: "x", done: false }] })), false);
  assert.equal(N.isEmpty(note("a", 1, { files: [ref("f")] })), false);
});

test("list rows: title falls back to the first item, file, then 'Empty note'; sub-line counts", () => {
  const now = 10 * 60e3;
  assert.equal(N.title(note("a", 0, { text: "First\nsecond" })), "First");
  assert.equal(N.title(note("a", 0, { items: [{ id: "i", text: "", done: false }, { id: "j", text: "Item", done: false }] })), "Item");
  assert.equal(N.title(note("a", 0, { files: [ref("f", { name: "a.pdf" })] })), "a.pdf");
  assert.equal(N.title(note("a", 0)), "Empty note");
  const n = note("a", now - 5 * 60e3, { items: [{ id: "i", text: "a", done: true }, { id: "j", text: "b", done: false }], files: [ref("f"), ref("g")] });
  assert.equal(N.subline(n, now), "5 min ago · 1/2 done · 2 files");
  assert.equal(N.subline(note("b", now, { files: [ref("f")] }), now), "Just now · 1 file");
});

test("times read as the prototype's: just now, minutes, hours, yesterday, then a date", () => {
  const now = new Date(2026, 11, 2, 15, 0).getTime();
  assert.equal(N.ago(now - 44e3, now), "Just now");
  assert.equal(N.ago(now - 5 * 60e3, now), "5 min ago");
  assert.equal(N.ago(now - 3 * 3600e3, now), "3 h ago");
  assert.equal(N.ago(now - 30 * 3600e3, now), "Yesterday");
  assert.equal(N.ago(now - 3 * 86400e3, now), new Date(now - 3 * 86400e3).toLocaleDateString());
});

test("file sizes, extensions and badge colours", () => {
  assert.equal(N.fmtSize(512), "512 B");
  assert.equal(N.fmtSize(2048), "2.0 KB");
  assert.equal(N.fmtSize(3 * 1048576), "3.0 MB");
  assert.equal(N.ext("report.final.PDF"), "PDF");
  assert.equal(N.ext("noext"), "");
  assert.equal(N.extColor("a.xlsx"), "#15803D");
  assert.equal(N.extColor("a.docx"), "#1D4ED8");
  assert.equal(N.extColor("a.weird"), "#525252");
});

test("a deleted note comes back where it was, once", () => {
  const list = [note("a", 1), note("b", 2), note("c", 3)];
  const r = N.remove(list, "b");
  assert.deepEqual(r.notes.map(n => n.id), ["a", "c"]);
  const back = N.restore(r.notes, r.removed, r.index);
  assert.deepEqual(back.map(n => n.id), ["a", "b", "c"]);
  assert.equal(N.restore(back, r.removed, r.index), back);
});

// ---- notesStore

function memoryKv(initial = {}) {
  const data = new Map(Object.entries(initial));
  const kv = {
    data, writes: [], fail: null,
    get: async k => data.has(k) ? structuredClone(data.get(k)) : null,
    set: async (k, v) => { kv.writes.push(k); if (kv.fail) throw kv.fail; data.set(k, structuredClone(v)); },
    remove: async k => data.delete(k),
  };
  return kv;
}
function memoryBlobs() {
  const data = new Map();
  return { data, put: async (k, b) => { data.set(k, b); }, get: async k => data.get(k) ?? null, remove: async k => { data.delete(k); }, keys: async () => [...data.keys()] };
}
function fakeTimers() {
  let t = 0, seq = 0; const due = new Map();
  return {
    setTimeout: (fn, ms) => { const id = ++seq; due.set(id, { at: t + ms, fn }); return id; },
    clearTimeout: id => due.delete(id),
    advance(ms) { t += ms; for (const [id, x] of [...due]) if (x.at <= t) { due.delete(id); x.fn(); } },
  };
}
const settle = () => new Promise(r => setImmediate(r));
function makeStore(kv, notes, extra = {}) {
  const statuses = [], timers = fakeTimers();
  const store = Store.createNotesStore({ kv, blobs: extra.blobs || memoryBlobs(), snapshot: () => notes.list, onStatus: s => statuses.push(s), timers });
  return { store, statuses, timers };
}

test("load: nothing stored gives no notes and default prefs; nothing is written", async () => {
  const kv = memoryKv();
  const { store } = makeStore(kv, { list: [] });
  assert.deepEqual(await store.load(), { notes: [], prefs: { view: "grid", schemaVersion: 1 }, migrated: false });
  assert.deepEqual(kv.writes, []);
});

test("load: old notes migrate once to notes.v1 and the old key goes; a second load doesn't duplicate", async () => {
  const kv = memoryKv({ notes: [{ id: "a", text: "old", color: "info", pinned: true, created: 1, updated: 2 }] });
  const { store } = makeStore(kv, { list: [] });
  const first = await store.load();
  assert.equal(first.migrated, true);
  assert.deepEqual(first.notes.map(n => [n.id, n.text, n.color, n.pinned]), [["a", "old", "teal", true]]);
  assert.equal(kv.data.has("notes"), false);
  assert.equal(kv.data.get("notes.v1").length, 1);
  const second = await store.load();
  assert.equal(second.migrated, false);
  assert.equal(second.notes.length, 1);
});

test("load: if both keys exist (a crash mid-migration), notes.v1 wins and the old key is removed", async () => {
  const kv = memoryKv({ "notes.v1": [note("new", 1)], notes: [{ id: "old", text: "x" }], "notes.prefs": { view: "list", selectedId: "new" } });
  const { store } = makeStore(kv, { list: [] });
  const r = await store.load();
  assert.deepEqual(r.notes.map(n => n.id), ["new"]);
  assert.deepEqual(r.prefs, { view: "list", selectedId: "new", schemaVersion: 1 });
  assert.equal(kv.data.has("notes"), false);
});

test("typing: Saving… at once, one write 400 ms after the last keystroke, then Saved", async () => {
  const kv = memoryKv(), notes = { list: [note("a", 1, { text: "h" })] };
  const { store, statuses, timers } = makeStore(kv, notes);
  store.saveSoon(); timers.advance(300);
  notes.list[0].text = "hello"; store.saveSoon(); timers.advance(300);
  assert.deepEqual(kv.writes, [], "no write while typing");
  assert.equal(store.status, "saving");
  timers.advance(100); await settle();
  assert.deepEqual(kv.writes, ["notes.v1"]);
  assert.equal(kv.data.get("notes.v1")[0].text, "hello");
  assert.deepEqual(statuses, ["saving", "saved"]);
});

test("flush writes pending typing now; with nothing pending it writes nothing", async () => {
  const kv = memoryKv(), notes = { list: [note("a", 1)] };
  const { store } = makeStore(kv, notes);
  await store.flush();
  assert.deepEqual(kv.writes, []);
  store.saveSoon(); await store.flush();
  assert.deepEqual(kv.writes, ["notes.v1"]);
  assert.equal(store.status, "saved");
});

test("a write takes a snapshot: later edits don't change what is being written", async () => {
  const kv = memoryKv(), notes = { list: [note("a", 1, { text: "one" })] };
  const { store } = makeStore(kv, notes);
  const p = store.saveNow();
  notes.list[0].text = "two";
  await p;
  assert.equal(kv.data.get("notes.v1")[0].text, "one");
});

test("a failed write shows the error and keeps the data dirty; retry writes it", async () => {
  const kv = memoryKv(), notes = { list: [note("a", 1, { text: "keep me" })] };
  const { store, statuses } = makeStore(kv, notes);
  kv.fail = new Error("disk unplugged");
  await store.saveNow();
  assert.equal(store.status, "error");
  assert.equal(store.error.message, "disk unplugged");
  kv.fail = null;
  await store.retry();
  assert.equal(store.status, "saved");
  assert.equal(kv.data.get("notes.v1")[0].text, "keep me");
  assert.deepEqual(statuses, ["saving", "error", "saving", "saved"]);
});

test("a quota failure is marked as such", async () => {
  const kv = memoryKv(), notes = { list: [] };
  const { store } = makeStore(kv, notes);
  kv.fail = Object.assign(new Error("The quota has been exceeded."), { name: "QuotaExceededError" });
  await store.saveNow();
  assert.equal(store.error.quota, true);
});

test("prefs are written on their own key, normalized", async () => {
  const kv = memoryKv();
  const { store } = makeStore(kv, { list: [] });
  await store.savePrefs({ view: "list", selectedId: "x", extra: 1 });
  assert.deepEqual(kv.data.get("notes.prefs"), { view: "list", selectedId: "x", schemaVersion: 1 });
});

test("files: bytes go to the blob store under notes.file.<id>; deleteFiles and cleanOrphans remove them", async () => {
  const blobs = memoryBlobs();
  const { store } = makeStore(memoryKv(), { list: [] }, { blobs });
  const r1 = await store.putFile({ size: 3, type: "image/png", name: "a.png" });
  const r2 = await store.putFile({ size: 5, type: "application/pdf" }, "b.pdf");
  assert.match(r1.storageKey, /^notes\.file\./);
  assert.deepEqual({ ...r2, id: "", storageKey: "" }, { id: "", name: "b.pdf", size: 5, type: "application/pdf", isImage: false, storageKey: "" });
  assert.equal(r1.isImage, true);
  assert.equal(blobs.data.size, 2);
  await store.deleteFiles([r1]);
  assert.deepEqual([...blobs.data.keys()], [r2.storageKey]);
  blobs.data.set("notes.file.orphan", {});
  blobs.data.set("other", {});
  await store.cleanOrphans([note("n", 1, { files: [r2] })]);
  assert.deepEqual([...blobs.data.keys()].sort(), [r2.storageKey, "other"].sort());
});

test("files: a full blob store throws a quota error", async () => {
  const blobs = memoryBlobs();
  blobs.put = async () => { throw Object.assign(new Error("full"), { name: "QuotaExceededError" }); };
  const { store } = makeStore(memoryKv(), { list: [] }, { blobs });
  await assert.rejects(store.putFile({ size: 1, type: "" }, "x"), e => e.quota === true);
});

test("tokens split text into plain runs, issue chips and known teammates", () => {
  const h = N.handles([{ accountId: "1", name: "Aya Nour" }]);
  assert.deepEqual(N.tokens("Ask @aya about INSTRUCT-1011, not @bob", h), [
    { text: "Ask " }, { person: "aya", member: { accountId: "1", name: "Aya Nour" } }, { text: " about " },
    { issue: "INSTRUCT-1011" }, { text: ", not @bob" },
  ]);
  assert.deepEqual(N.tokens("", h), []);
  assert.deepEqual(N.tokens("plain", null), [{ text: "plain" }]);
});

// ---- Tags

const team = [
  { accountId: "1", name: "Sam Astor" },
  { accountId: "2", name: "Sam Bell" },
  { accountId: "3", name: "Léa Martin" },
  { accountId: "4", name: "Omar" },
];

test("handles follow Crew's rule: unique first name, else full name; accents dropped", () => {
  const h = N.handles(team);
  assert.deepEqual([...h.keys()], ["samastor", "sambell", "lea", "omar"]);
  assert.equal(h.get("lea").accountId, "3");
  assert.deepEqual([...N.handles([{ name: "Al" }, { name: "al" }, null, { name: " " }]).keys()], ["al", "al2"]);
  assert.deepEqual([...N.handles(undefined).keys()], []);
});

test("mentions are teammates tagged in the text, once each, in order; unknown and email-like ones ignored", () => {
  const h = N.handles(team);
  const m = N.mentions("Ask @Omar and @lea, then @omar again. mail sam@samastor.com, @nobody", h);
  assert.deepEqual(m.map(x => x.handle), ["omar", "lea"]);
  assert.equal(m[1].member.name, "Léa Martin");
  assert.deepEqual(N.mentions("", h), []);
});

test("a tag being typed is found only at the start of a word", () => {
  assert.deepEqual(N.trigger("hi @sa", 6), { kind: "person", query: "sa", start: 3 });
  assert.deepEqual(N.trigger("#log", 4), { kind: "task", query: "log", start: 0 });
  assert.deepEqual(N.trigger("see (#", 6), { kind: "task", query: "", start: 5 });
  assert.equal(N.trigger("mail a@b", 8), null);
  assert.equal(N.trigger("C#", 2), null);
  assert.equal(N.trigger("@sam done", 9), null, "a space ends the tag");
  assert.deepEqual(N.trigger("@sam done", 4), { kind: "person", query: "sam", start: 0 }, "the caret decides");
});

test("people match by handle first, then a word of the name, then anywhere in it", () => {
  const h = N.handles(team);
  assert.deepEqual(N.matchPeople(h, "sam").map(x => x.handle), ["samastor", "sambell"]);
  assert.deepEqual(N.matchPeople(h, "bell").map(x => x.handle), ["sambell"]);
  assert.deepEqual(N.matchPeople(h, "MART").map(x => x.handle), ["lea"]);
  assert.deepEqual(N.matchPeople(h, "tor").map(x => x.handle), ["samastor"]);
  assert.equal(N.matchPeople(h, "").length, 4);
  assert.equal(N.matchPeople(h, "", 2).length, 2);
  assert.deepEqual(N.matchPeople(h, "zz"), []);
});

test("tasks match by key first, then every word of the summary; each key once", () => {
  const tasks = [
    { key: "PROJ-12", summary: "Login page crash" },
    { key: "PROJ-120", summary: "Billing export" },
    { key: "OPS-3", summary: "Fix proj-12 login redirect" },
    { key: "PROJ-12", summary: "dup" },
    null,
  ];
  assert.deepEqual(N.matchTasks(tasks, "proj-12").map(t => t.key), ["PROJ-12", "PROJ-120", "OPS-3"]);
  assert.deepEqual(N.matchTasks(tasks, "login crash").map(t => t.key), ["PROJ-12"]);
  assert.deepEqual(N.matchTasks(tasks, "").map(t => t.key), ["PROJ-12", "PROJ-120", "OPS-3"]);
  assert.deepEqual(N.matchTasks(tasks, "nothing"), []);
});

test("picking a suggestion replaces the typed tag and leaves the caret after one space", () => {
  const text = "call #log today";
  const tag = N.trigger(text, 9);
  assert.deepEqual(N.insertTag(text, tag, 9, "PROJ-12"), { text: "call PROJ-12 today", caret: 13 });
  const end = "hi @sa";
  assert.deepEqual(N.insertTag(end, N.trigger(end, 6), 6, "@samastor"), { text: "hi @samastor ", caret: 13 });
});
