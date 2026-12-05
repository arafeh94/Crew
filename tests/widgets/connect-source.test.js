// Tests for Connect's stream: range loading, live polling, joining and pairing, caps and errors. Run: node --test tests/widgets
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "connect");
const L = require(path.join(dir, "logs.js"));
const { Source, Queue, slot } = require(path.join(dir, "source.js"));

const T0 = Date.parse("2026-12-04T15:00:00Z");
let n = 0;
const ev = (sec, message, stream = "ecs/backend/a") => ({ eventId: "e" + n++, timestamp: T0 + sec * 1000, message, logStreamName: stream });
const req = (sec, path, status = 200) => ev(sec, JSON.stringify({ timestamp: new Date(T0 + sec * 1000).toISOString(), method: "GET", path, status_code: status, tenant_id: 46 }));
const acc = (sec, path, status = 200) => ev(sec, `INFO:     1.2.3.4:0 - "GET ${path} HTTP/1.1" ${status} OK`);

/** A fake CloudWatch: answers FilterLogEvents from `store` (by start/end time), `limit` events a page. */
function fakeAws(store, { pageSize = 3, fail } = {}) {
  const calls = [];
  const call = async (action, p) => {
    calls.push(p);
    if (fail) { const e = fail(calls.length, p); if (e) throw e; }
    const all = store.filter(e => e.timestamp >= p.startTime && (p.endTime == null || e.timestamp <= p.endTime)).sort((a, b) => a.timestamp - b.timestamp);
    const at = p.nextToken ? +p.nextToken : 0;
    const page = all.slice(at, at + pageSize);
    return { events: page, ...(at + pageSize < all.length ? { nextToken: String(at + pageSize) } : {}) };
  };
  return { call, calls };
}

const manual = () => {
  const waits = [];
  return { sleep: ms => new Promise(r => waits.push({ ms, r })), waits, tick: async () => { await new Promise(r => setImmediate(r)); const w = waits.shift(); if (w) w.r(); await new Promise(r => setImmediate(r)); await new Promise(r => setImmediate(r)); } };
};

test("slot keeps a list newest first", () => {
  const list = [{ ts: 9 }, { ts: 5 }, { ts: 1 }];
  assert.equal(slot(list, 10), 0);
  assert.equal(slot(list, 5), 2);
  assert.equal(slot(list, 0), 3);
});

test("a range loads every page, newest first, and pairs access lines", async () => {
  const store = [req(1, "/a"), acc(1, "/a"), req(2, "/b"), ev(3, "WARNING app.guard: careful"), acc(4, "/orphan"), req(5, "/c", 500)];
  const aws = fakeAws(store);
  const changes = [];
  const src = Source({ group: "/g", kind: L.backend, call: aws.call, onChange: c => changes.push(c) });
  await src.start({ from: T0, to: T0 + 10000, live: false });
  assert.equal(src.state, "idle");
  assert.deepEqual(src.events.map(e => e.title), ["GET /c", "GET /orphan", "careful", "GET /b", "GET /a"]);
  assert.match(src.events.find(e => e.title === "GET /a").accessLine, /"GET \/a HTTP/);
  assert.equal(changes.reduce((n, c) => n + c.added.length - c.removed.length, 0), 5); // shown page by page
  assert.ok(aws.calls.some(c => c.nextToken));
});

test("a busy range stops at the cap and keeps the newest", async () => {
  const store = Array.from({ length: 50 }, (_, i) => ev(i, "line " + i));
  const aws = fakeAws(store, { pageSize: 100 });
  const src = Source({ group: "/g", kind: L.backend, call: aws.call, caps: { range: 10 } });
  await src.start({ from: T0, to: T0 + 50000, live: false });
  assert.equal(src.events.length, 10);
  assert.equal(src.events[0].title, "line 49");
  assert.equal(src.truncated, true);
});

test("a traceback printed line by line becomes one row", async () => {
  const store = [ev(1, "ERROR:app:Exception in ASGI application"), ev(1, "Traceback (most recent call last):"), ev(1, '  File "/app/app/main.py", line 3, in f'), ev(1, "KeyError: 'x'")];
  const src = Source({ group: "/g", kind: L.backend, call: fakeAws(store, { pageSize: 10 }).call });
  await src.start({ from: T0, to: T0 + 5000, live: false });
  assert.equal(src.events.length, 1);
  assert.equal(src.events[0].detail.stack[0].file, "app/main.py");
});

test("live follows new lines, slows down while hidden, and stops", async () => {
  const store = [req(1, "/a")];
  const aws = fakeAws(store, { pageSize: 10 });
  const m = manual();
  const changes = [];
  const src = Source({ group: "/g", kind: L.backend, call: aws.call, sleep: m.sleep, onChange: c => changes.push(c) });
  await src.start({ from: T0, to: T0 + 2000, live: true });
  assert.equal(src.state, "live");
  await m.tick();                       // first poll: nothing new
  store.push(req(3, "/new"));
  await m.tick();
  assert.equal(src.events[0].title, "GET /new");
  assert.deepEqual(changes[changes.length - 1].added.map(e => e.title), ["GET /new"]);
  assert.equal(m.waits[0].ms, 3000);
  src.setHidden(true);
  await m.tick();
  assert.equal(m.waits[0].ms, 15000);
  src.stop();
  assert.equal(src.state, "idle");
});

test("live keeps at most the live cap, dropping the oldest", async () => {
  const store = [ev(1, "a"), ev(2, "b")];
  const m = manual();
  const changes = [];
  const src = Source({ group: "/g", kind: L.backend, call: fakeAws(store, { pageSize: 10 }).call, sleep: m.sleep, caps: { live: 2 }, onChange: c => changes.push(c) });
  await src.start({ from: T0, to: T0 + 3000, live: true });
  store.push(ev(4, "c"));
  await m.tick();
  await m.tick();
  assert.deepEqual(src.events.map(e => e.title), ["c", "b"]);
  assert.ok(changes.some(c => c.removed.length === 1));
  src.stop();
});

test("throttling backs off; a revoked key stops the stream with a reason", async () => {
  const m = manual();
  const states = [];
  let mode = "ok";
  const aws = fakeAws([ev(1, "a")], { pageSize: 10, fail: (i) => (mode === "throttle" ? Object.assign(new Error("slow"), { type: "ThrottlingException" }) : mode === "denied" ? Object.assign(new Error("no"), { type: "AccessDeniedException" }) : null) });
  const src = Source({ group: "/g", kind: L.backend, call: aws.call, sleep: m.sleep, onState: s => states.push(s) });
  await src.start({ from: T0, to: T0 + 2000, live: true });
  mode = "throttle";
  await m.tick();
  assert.equal(m.waits[0].ms, 3000);
  assert.equal(states[states.length - 1].state, "live"); // busy, not broken
  await m.tick();
  assert.equal(m.waits[0].ms, 6000);
  mode = "denied";
  await m.tick();
  const last = states[states.length - 1];
  assert.equal(last.state, "error");
  assert.equal(last.fatal, true);
  assert.match(last.message, /can't read \/g/);
});

test("the queue spaces calls out", async () => {
  let t = 0;
  const slept = [];
  const q = Queue(350, () => t, async ms => { slept.push(ms); t += ms; });
  await Promise.all([q.run(async () => 1), q.run(async () => 2), q.run(async () => 3)]);
  assert.deepEqual(slept, [350, 350]);
});

test("a range shows its rows page by page, before the window is done", async () => {
  const store = Array.from({ length: 9 }, (_, i) => ev(i, "line " + i));
  const aws = fakeAws(store, { pageSize: 3 });
  const sizes = [];
  const src = Source({ group: "/g", kind: L.backend, call: aws.call, every: 0, onChange: () => sizes.push(src.events.length) });
  await src.start({ from: T0, to: T0 + 9000, live: false });
  assert.deepEqual(sizes.filter(Boolean).slice(0, 2), [3, 6]);
  assert.equal(src.events.length, 9);
});

test("a range call that times out is tried again", async () => {
  const store = [ev(1, "one"), ev(2, "two")];
  const aws = fakeAws(store, { pageSize: 10, fail: n => (n === 1 ? Object.assign(new Error("slow"), { type: "Timeout" }) : null) });
  const src = Source({ group: "/g", kind: L.backend, call: aws.call, sleep: async () => {} });
  await src.start({ from: T0, to: T0 + 5000, live: false });
  assert.equal(src.state, "idle");
  assert.equal(src.events.length, 2);
});
