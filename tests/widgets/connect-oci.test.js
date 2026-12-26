// Tests for OCI logs in Connect: connect's helper as a log source. Run: node --test tests/widgets
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "connect");
const L = require(path.join(dir, "logs.js"));
const { Source } = require(path.join(dir, "source.js"));
const { Client, Helper, sinceFor, SERVICES } = require(path.join(dir, "oci.js"));

const T0 = Date.parse("2026-12-26T14:00:00Z");
const at = s => new Date(T0 + s * 1000).toISOString().slice(0, 19) + "Z";
const line = (s, text, pod = "backend-a") => `${at(s)}  ${pod}  ${text}`;
const OPENING = "→ ai-tutor · backend pods, straight from Kubernetes  (last 15m, then live — Ctrl-C to stop)";
const LIVE = "  ── live: 4 pod(s), new lines ~1 s after they happen. Ctrl-C to stop ──";

/** A fake helper: each start takes the next script (its lines), and tests push more. */
function fake(scripts) {
  const runs = [], starts = [], stops = [];
  return {
    runs, starts, stops,
    async start(b) { starts.push(b); const s = scripts[starts.length - 1] || scripts[scripts.length - 1]; const r = { id: `${b.code}-${starts.length}`, code: b.code, status: s.status || "running", rc: s.rc ?? null, all: [...s.lines] }; runs.push(r); return { id: r.id }; },
    async poll(c) { return { runs: runs.map(r => ({ id: r.id, started: 1, code: r.code, status: r.status, rc: r.rc, from: c[r.id] || 0, lines: r.all.slice(c[r.id] || 0), next: r.all.length })) }; },
    async stop(id) { stops.push(id); const r = runs.find(x => x.id === id); if (r) r.status = "stopped"; return {}; },
  };
}
const make = (helper, over = {}) => { const modes = []; const c = Client({ code: "s3", helper, follow: () => true, now: () => T0, sleep: async () => {}, onMode: m => modes.push(m), idleMs: 1e6, ...over }); return { c, modes }; };
const RANGE = { startTime: T0 - 900e3, endTime: T0 - 1 };

test("since covers the range and the tunnel's minute, and stays live up to 3 hours", () => {
  assert.equal(sinceFor(T0 - 900e3, T0), "1020s");
  assert.equal(sinceFor(T0 - 10800e3, T0), "10800s");
  assert.equal(sinceFor(T0 - 6 * 3600e3, T0), "362m");
  assert.equal(sinceFor(T0 - 14 * 864e5, T0), "20160m");
  assert.equal(sinceFor(T0 - 30 * 864e5, T0), null);
});

test("a live range loads, then new lines follow once each", async () => {
  const h = fake([{ lines: [OPENING, line(-60, "one"), line(-60, "two"), LIVE] }]);
  const { c, modes } = make(h);
  const r = await c.call("FilterLogEvents", RANGE);
  assert.deepEqual(r.events.map(e => e.message), ["one", "two"]);
  assert.ok(r.events[0].timestamp < r.events[1].timestamp); // the order inside one second is kept
  assert.equal(new Date(r.events[1].timestamp).getUTCMilliseconds(), 0); // and no made-up milliseconds show
  assert.deepEqual(modes, ["opening", "live"]);
  assert.deepEqual(h.starts, [{ code: "s3", since: "1020s", follow: true }]);
  h.runs[0].all.push(line(1, "three"));
  assert.deepEqual((await c.call("FilterLogEvents", { startTime: T0 })).events.map(e => e.message), ["three"]);
  assert.equal((await c.call("FilterLogEvents", { startTime: T0 })).events.length, 0);
  h.runs[0].all.push(line(-200, "late")); // OCI Logging brings old lines late
  assert.deepEqual((await c.call("FilterLogEvents", { startTime: T0 })).events.map(e => e.message), ["late"]);
});

test("a shorter range uses the lines already here", async () => {
  const h = fake([{ lines: [line(-600, "old"), line(-60, "new"), LIVE] }]);
  const { c } = make(h);
  await c.call("FilterLogEvents", RANGE);
  const r = await c.call("FilterLogEvents", { startTime: T0 - 300e3, endTime: T0 });
  assert.deepEqual(r.events.map(e => e.message), ["new"]);
  assert.equal(h.starts.length, 1);
  await c.call("FilterLogEvents", { startTime: T0 - 3600e3, endTime: T0 }); // longer: a new tail, the old one stopped
  assert.equal(h.starts.length, 2);
  assert.deepEqual(h.stops, ["s3-1"]);
});

test("a long range, asked for in pieces, opens one tail", async () => {
  const h = fake([{ lines: [line(-3000, "old"), line(-5, "new"), LIVE] }]);
  const { c } = make(h, { from: () => T0 - 3600e3 });
  assert.deepEqual((await c.call("FilterLogEvents", { startTime: T0 - 10e3, endTime: T0 })).events.map(e => e.message), ["new"]);
  assert.deepEqual((await c.call("FilterLogEvents", { startTime: T0 - 3600e3, endTime: T0 - 10e3 - 1 })).events.map(e => e.message), ["old"]);
  assert.deepEqual(h.starts.map(s => s.since), ["3720s"]);
});

test("history lines that come just after the live note are in the range", async () => {
  const h = fake([{ lines: [LIVE] }]);
  let n = 0;
  const { c } = make(h, { sleep: async () => { if (n++ < 2) h.runs[0].all.push(line(-30 + n, "h" + n)); } });
  assert.deepEqual((await c.call("FilterLogEvents", RANGE)).events.map(e => e.message), ["h1", "h2"]);
});

test("pods out of reach: OCI Logging, marked as behind", async () => {
  const h = fake([{ lines: [OPENING, "  → Using OCI Logging instead: complete, but lines show 3-5 min after they happen.", line(-400, "x"), "  ── following: new batches checked every 5 s ──"] }]);
  const { c, modes } = make(h);
  await c.call("FilterLogEvents", RANGE);
  assert.deepEqual(modes, ["opening", "fallback"]);
});

test("connect's own error is shown", async () => {
  const h = fake([{ status: "failed", rc: 1, lines: [OPENING, "ERROR: none of your OCI profiles can reach it"] }]);
  const { c } = make(h);
  await assert.rejects(c.call("FilterLogEvents", RANGE), e => e.plain && /^Connect said: none of your OCI profiles/.test(e.message));
});

test("a tail that dies starts again without repeating lines, and gives up after 3 tries", async () => {
  const h = fake([{ lines: [line(-60, "a"), LIVE] }, { lines: [line(-60, "a"), line(5, "b"), LIVE] }, { status: "failed", lines: ["ERROR: no tunnel"] }]);
  const { c } = make(h);
  await c.call("FilterLogEvents", RANGE);
  await c.call("FilterLogEvents", { startTime: T0 });
  h.runs[0].status = "failed";
  await assert.rejects(c.call("FilterLogEvents", { startTime: T0 }));
  assert.deepEqual((await c.call("FilterLogEvents", { startTime: T0 })).events.map(e => e.message), ["b"]);
  h.runs[1].status = "failed";
  let last;
  for (let i = 0; i < 8 && !(last && last.giveUp); i++) last = await c.call("FilterLogEvents", { startTime: T0 }).then(() => null, e => e);
  assert.ok(last.giveUp);
  assert.ok(h.starts.length <= 5);
});

test("logs open in Connect's own page are left alone", async () => {
  const h = fake([{ lines: [] }]);
  h.runs.push({ id: "s3-9", code: "s3", status: "running", all: [] });
  const { c } = make(h);
  await assert.rejects(c.call("FilterLogEvents", RANGE), /already showing/);
  assert.equal(h.starts.length + h.stops.length, 0);
});

test("a tail this widget left behind is closed, then a new one opens", async () => {
  const h = fake([{ lines: [LIVE] }]);
  const kv = {}, memory = { get: async () => kv.t, set: async t => { kv.t = t; } };
  await make(h, { memory }).c.call("FilterLogEvents", RANGE);
  await make(h, { memory }).c.call("FilterLogEvents", RANGE); // the page was loaded again
  assert.deepEqual(h.stops, ["s3-1"]);
  assert.equal(h.starts.length, 2);
});

test("stop closes the tail; so does nobody reading", async () => {
  const h = fake([{ lines: [LIVE] }]);
  const { c } = make(h);
  await c.call("FilterLogEvents", RANGE);
  await c.stop();
  assert.deepEqual(h.stops, ["s3-1"]);
  const g = fake([{ lines: [LIVE] }]);
  const { c: d } = make(g, { idleMs: 5 });
  await d.call("FilterLogEvents", RANGE);
  await new Promise(r => setTimeout(r, 40));
  assert.deepEqual(g.stops, ["s3-1"]);
});

test("stopping while the tail is being opened leaves none behind", async () => {
  const h = fake([{ lines: [OPENING] }]);
  const start = h.start; let go;
  h.start = async b => { await new Promise(r => { go = r; }); return start(b); };
  const { c } = make(h);
  const ctl = new AbortController();
  const p = c.call("FilterLogEvents", RANGE, { signal: ctl.signal });
  while (!go) await new Promise(r => setImmediate(r));
  const s = c.stop(); ctl.abort(); go();
  await assert.rejects(p, e => e.type === "AbortError");
  await s;
  assert.deepEqual(h.stops, ["s3-1"]);
});

test("the stream shows OCI rows live, with a request and its access line as one", async () => {
  const req = JSON.stringify({ timestamp: at(-60), method: "GET", path: "/a", status_code: 200 });
  const h = fake([{ lines: [line(-60, req), line(-60, 'INFO:     1.2.3.4:0 - "GET /a HTTP/1.1" 200 OK'), LIVE] }]);
  const { c } = make(h);
  const waits = [];
  const src = Source({ group: "oci", kind: L.backend, call: c.call, now: () => T0, sleep: () => new Promise(r => waits.push(r)) });
  await src.start({ from: T0 - 900e3, to: T0, live: true });
  assert.equal(src.state, "live");
  assert.equal(src.events.length, 1);
  assert.match(src.events[0].accessLine, /GET \/a/);
  h.runs[0].all.push(line(2, "WARNING app: careful"));
  waits.shift()();
  for (let i = 0; i < 10; i++) await new Promise(r => setImmediate(r));
  assert.equal(src.events.length, 2);
  src.stop();
});

test("the helper: token sent, and down, blocked and old told apart", async () => {
  const readState = async () => ({ port: 9000, token: "tok" });
  const seen = [];
  const ok = Helper({ readState, fetch: async (u, i) => { seen.push([u, i.headers["X-Connect-Token"]]); return new Response(JSON.stringify({ services: SERVICES })); } });
  await ok.check();
  assert.deepEqual(seen, [["http://127.0.0.1:9000/api/catalog", "tok"]]);
  const type = async h => h.check().then(() => "ok", e => e.type);
  assert.equal(await type(Helper({ readState: async () => null })), "HelperDown");
  assert.equal(await type(Helper({ readState, fetch: async () => { throw new TypeError(); } })), "HelperDown");
  assert.equal(await type(Helper({ readState, fetch: async (u, i) => { if (i.mode === "no-cors") return new Response(); throw new TypeError(); } })), "HelperBlocked");
  assert.equal(await type(Helper({ readState, fetch: async () => new Response('{"services":[]}') })), "ConnectError");
});
