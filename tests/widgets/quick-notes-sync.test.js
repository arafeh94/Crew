// Tests for the notes widget's OneDrive copy (sync.js). Run: node --test tests/widgets/quick-notes-sync.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "quick-notes");
const Sync = require(path.join(dir, "sync.js"));

const note = (id, updatedAt, extra = {}) => ({ id, text: id, color: "grey", pinned: false, createdAt: 1, updatedAt, items: [], files: [], ...extra });
const ref = id => ({ id, name: `${id}.png`, size: 3, type: "image/png", isImage: true, storageKey: `notes.file.${id}` });

/** crew.cloud in memory: files with an ETag that changes on every save, and save({etag}) refusing an old one. */
function fakeCloud({ ready = true } = {}) {
  const files = new Map();
  let n = 0;
  const cloud = {
    files, saves: [], reads: 0,
    status: async () => ({ ready }),
    get: async name => (files.has(name) ? { name, etag: files.get(name).etag } : null),
    read: async (name, as) => { cloud.reads++; if (!files.has(name)) return null; const d = files.get(name).data; return as === "json" ? structuredClone(d) : d; },
    save: async (name, data, options) => {
      if (options && options.etag && files.has(name) && files.get(name).etag !== options.etag)
        throw new Error("It changed in OneDrive since it was read (on another PC?). Read it again, then save.");
      const etag = `"e${++n}"`;
      files.set(name, { data: structuredClone(data), etag });
      cloud.saves.push(name);
      return { name, etag };
    },
    remove: async name => files.delete(name),
  };
  return cloud;
}
function memoryKv() {
  const data = new Map();
  return { data, get: async k => (data.has(k) ? structuredClone(data.get(k)) : null), set: async (k, v) => { data.set(k, structuredClone(v)); }, remove: async k => data.delete(k) };
}
function memoryBlobs(init = {}) {
  const data = new Map(Object.entries(init));
  return { data, put: async (k, b) => { data.set(k, b); }, get: async k => data.get(k) ?? null, remove: async k => { data.delete(k); }, keys: async () => [...data.keys()] };
}
const noTimers = { setTimeout: () => 0, clearTimeout: () => {} };

/** One PC: its notes, its own crew.storage and attachments, the shared cloud. */
function pc(cloud, notes, extra = {}) {
  const me = { notes, applied: 0, statuses: [], kv: memoryKv(), blobs: extra.blobs || memoryBlobs() };
  me.sync = Sync.createNotesSync({
    cloud, kv: me.kv, blobs: me.blobs, snapshot: () => me.notes, apply: list => { me.notes = list; me.applied++; },
    onStatus: s => me.statuses.push(s), timers: noTimers, now: extra.now || (() => 1000),
  });
  return me;
}
const ids = list => list.map(n => n.id).sort();

// ---- merge

test("merge: a note changed on both sides keeps the later change; the local object stays when it wins", () => {
  const a = note("a", 5), b = note("b", 9);
  const out = Sync.merge([a, b], { notes: [note("a", 7, { text: "there" }), note("b", 3)], deleted: {} }, {}, 100);
  assert.equal(out.notes.find(n => n.id === "a").text, "there");
  assert.equal(out.notes.find(n => n.id === "b"), b);
});

test("merge: notes new on either side are both kept", () => {
  const out = Sync.merge([note("here", 1)], { notes: [note("there", 1)], deleted: {} }, {}, 100);
  assert.deepEqual(ids(out.notes), ["here", "there"]);
});

test("merge: a note deleted here since the last sync is recorded and left out", () => {
  const out = Sync.merge([], { notes: [note("a", 5)], deleted: {} }, { known: ["a"], at: 10 }, 100);
  assert.deepEqual(out.notes, []);
  assert.equal(out.deleted.a, 100);
});

test("merge: a note deleted on another PC goes here too, unless it was changed here after", () => {
  const gone = Sync.merge([note("a", 5)], { notes: [], deleted: { a: 50 } }, { known: ["a"], at: 10 }, 100);
  assert.deepEqual(gone.notes, []);
  const edited = Sync.merge([note("a", 60)], { notes: [], deleted: { a: 50 } }, { known: ["a"], at: 10 }, 100);
  assert.deepEqual(ids(edited.notes), ["a"]);
});

test("merge: a synced note missing from the cloud without a record was deleted elsewhere long ago", () => {
  const out = Sync.merge([note("a", 5)], { notes: [], deleted: {} }, { known: ["a"], at: 10 }, 100);
  assert.deepEqual(out.notes, []);
});

test("merge: deleted ids older than 60 days are forgotten", () => {
  const day = 86400000;
  const out = Sync.merge([], { notes: [], deleted: { old: 0, recent: 70 * day } }, {}, 70 * day + 1);
  assert.deepEqual(Object.keys(out.deleted), ["recent"]);
});

// ---- sync

test("sync: without OneDrive storage it stays off and writes nothing", async () => {
  const cloud = fakeCloud({ ready: false });
  const me = pc(cloud, [note("a", 1)]);
  assert.equal(await me.sync.start(), false);
  assert.equal(me.sync.status, "off");
  assert.deepEqual(cloud.saves, []);
  const none = pc(null, [note("a", 1)]);
  assert.equal(await none.sync.start(), false);
});

test("sync: the first sync puts this PC's notes in the cloud", async () => {
  const cloud = fakeCloud();
  const me = pc(cloud, [note("a", 1), note("b", 2)]);
  assert.equal(await me.sync.start(), true);
  assert.equal(me.sync.status, "synced");
  assert.deepEqual(cloud.files.get("notes.json").data.notes.map(n => n.id), ["a", "b"]);
  assert.equal(me.applied, 0);
});

test("sync: two PCs end with each other's notes, and a delete on one reaches the other", async () => {
  const cloud = fakeCloud();
  const one = pc(cloud, [note("a", 1)]);
  const two = pc(cloud, [note("b", 1)]);
  await one.sync.start();
  await two.sync.start();
  await one.sync.sync();
  assert.deepEqual(ids(one.notes), ["a", "b"]);
  assert.deepEqual(ids(two.notes), ["a", "b"]);

  two.notes = two.notes.filter(n => n.id !== "a");
  await two.sync.sync();
  await one.sync.sync();
  assert.deepEqual(ids(one.notes), ["b"]);
});

test("sync: nothing changed anywhere: one small request, no download, no write", async () => {
  const cloud = fakeCloud();
  const me = pc(cloud, [note("a", 1)]);
  await me.sync.start();
  const saves = cloud.saves.length, reads = cloud.reads;
  await me.sync.sync();
  assert.equal(cloud.saves.length, saves);
  assert.equal(cloud.reads, reads);
});

test("sync: a cloud file changed between reading and writing is read and merged again", async () => {
  const cloud = fakeCloud();
  const other = pc(cloud, [note("x", 1)]);
  await other.sync.start();
  const me = pc(cloud, [note("a", 1)]);
  const realRead = cloud.read;
  let once = true;
  cloud.read = async (...args) => {
    const got = await realRead(...args);
    if (once) { once = false; await cloud.save("notes.json", { version: 1, notes: [note("x", 1), note("y", 1)], deleted: {} }); }
    return got;
  };
  await me.sync.start();
  assert.equal(me.sync.status, "synced");
  assert.deepEqual(ids(cloud.files.get("notes.json").data.notes), ["a", "x", "y"]);
});

test("sync: attachments go up once, come down where missing, and go when deleted", async () => {
  const cloud = fakeCloud();
  const f = ref("f");
  const one = pc(cloud, [note("a", 1, { files: [f] })], { blobs: memoryBlobs({ [f.storageKey]: "bytes" }) });
  await one.sync.start();
  assert.equal(cloud.files.get("files/" + f.storageKey).data, "bytes");
  await one.sync.sync();
  assert.equal(cloud.saves.filter(s => s.startsWith("files/")).length, 1);

  const two = pc(cloud, []);
  await two.sync.start();
  assert.equal(await two.sync.download(f), "bytes");
  assert.equal(two.blobs.data.get(f.storageKey), "bytes");

  await one.sync.removeFiles([f]);
  assert.equal(cloud.files.has("files/" + f.storageKey), false);
});

test("sync: a failure says so and leaves the notes here as they are", async () => {
  const cloud = fakeCloud();
  cloud.get = async () => { throw new Error("Allow OneDrive storage in Crew's Settings → Microsoft first."); };
  const me = pc(cloud, [note("a", 1)]);
  await me.sync.start();
  assert.equal(me.sync.status, "error");
  assert.match(String(me.sync.error.message), /Allow OneDrive storage/);
  assert.deepEqual(ids(me.notes), ["a"]);
});
