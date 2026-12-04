// Tests for Connect's AI search (plain words → the search language). Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "connect");
const Ai = require(path.join(dir, "ai.js"));
const L = require(path.join(dir, "logs.js"));

const events = [
  { level: "WARN", fields: { method: "GET", path: "/auth/users/me", status: 401, tenant: 46 }, json: { trace_id: "abc", body: { a: 1 } } },
  { level: "INFO", fields: { method: "GET", path: "/config", status: 200, tenant: 9 } },
];

test("fields come from the loaded events with sample values, objects left out", () => {
  const f = Ai.fieldsOf(events);
  const status = f.find(x => x.name === "status");
  assert.deepEqual(status.values, ["401", "200"]);
  assert.ok(f.find(x => x.name === "trace_id"));
  assert.ok(!f.find(x => x.name === "body"));
});

test("the prompt carries the language, the fields, the zone and the question", () => {
  const p = Ai.prompt({ question: "401s for tenant 46", kind: "Backend", events, now: Date.UTC(2026, 11, 4, 15), zone: "Dubai", offset: "UTC+4", query: "-path:/health" });
  assert.match(p, /status:5xx means 500-599/);
  assert.match(p, /- tenant: 46, 9/);
  assert.match(p, /2026-12-04T15:00:00.000Z/);
  assert.match(p, /Dubai \(UTC\+4\)/);
  assert.match(p, /current search is: -path:\/health/);
  assert.match(p, /Question: 401s for tenant 46$/);
});

test("an answer becomes a search and a range", () => {
  const r = Ai.read({ json: { query: "status:401 tenant:46", range: "1h", summary: "401s for tenant 46" } }, L.compile);
  assert.deepEqual(r, { query: "status:401 tenant:46", range: { preset: "1h" }, summary: "401s for tenant 46" });
  const c = Ai.read({ answer: 'Sure: ```json\n{"query":"level:ERROR","range":"custom","from":"2026-12-04T10:00:00Z","to":"2026-12-04T11:00:00Z","summary":"errors"}\n```' }, L.compile);
  assert.deepEqual(c.range, { from: Date.UTC(2026, 11, 4, 10), to: Date.UTC(2026, 11, 4, 11) });
  assert.equal(Ai.read({ json: { query: "x", range: "keep", summary: "" } }).range, null);
});

test("a bad answer says why", () => {
  assert.throws(() => Ai.read({ error: "Relay is not running" }), /Relay is not running/);
  assert.throws(() => Ai.read({ answer: "no idea" }), /wasn't a search/);
  assert.throws(() => Ai.read({ json: { query: 'path:"/a', range: "keep", summary: "" } }, L.compile), /doesn't work/);
});

test("zones: offsets, labels and wall-clock times, summer time included", () => {
  const t = Date.UTC(2026, 11, 4, 15, 2, 40, 681);
  assert.equal(L.clock(t, "GST", false), "19:02:40");
  assert.equal(L.clock(t, "Asia/Kolkata", false), "20:32:40");
  assert.equal(L.offsetText(t, "Asia/Kolkata"), "UTC+5:30");
  assert.equal(L.offsetText(t, "America/New_York"), "UTC−5");
  assert.equal(L.offsetText(Date.UTC(2026, 6, 1), "America/New_York"), "UTC−4");
  assert.equal(L.zoneLabel(t, "GST"), "Dubai (UTC+4)");
  assert.equal(L.zoneLabel(t, "UTC"), "UTC");
  assert.equal(L.fromZone(Date.UTC(2026, 11, 4, 19, 2), "Asia/Dubai"), Date.UTC(2026, 11, 4, 15, 2));
  assert.equal(L.clock(t, "Not/AZone", false), "15:02:40");
});
