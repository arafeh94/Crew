// Tests for Connect's log logic. Run: node --test tests/widgets
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const L = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "connect", "logs.js"));

const raw = (message, extra = {}) => ({ eventId: extra.id || "e" + Math.random(), timestamp: extra.ts || Date.parse("2026-12-04T15:02:40Z"), message, logStreamName: extra.stream || "ecs/backend/8f2c11aa" });

// The API's audit line (app/audit_logger.py): one JSON object per request.
const audit = {
  timestamp: "2026-12-04T19:02:40.681061+04:00", path: "/teacher_students/gradebook/3006", method: "GET", status_code: 200,
  user_id: 207755, actor_user_id: 1, institute_id: 558, tenant_id: 46, feature: null, trace_id: "8db340aa-f61d",
  request_body: null, response_body: "{\"id\": 3006, \"name\": \"AI Literacy\"}", query_params: "{\"term_id\": \"567\"}",
  path_params: null, process_time: 0.084, error_class: null, error_message: null, stack_trace: null, event_type: "audit",
};

test("an audit JSON line becomes a request row", () => {
  const ev = L.backend.parse(raw(JSON.stringify(audit)));
  assert.equal(ev.level, "INFO");
  assert.equal(ev.title, "GET /teacher_students/gradebook/3006?term_id=567");
  assert.equal(ev.ts, Date.parse("2026-12-04T15:02:40.681Z"));
  assert.deepEqual([ev.fields.status, ev.fields.latency, ev.fields.user, ev.fields.actor, ev.fields.tenant, ev.fields.group],
    [200, 84, 207755, 1, 46, "/teacher_students"]);
  assert.ok(ev.detail.grid.some(([k, v]) => k === "user / actor" && v === "207755 ← impersonated by 1"));
  assert.deepEqual(L.requestCell(ev), { lead: "GET", rest: "/teacher_students/gradebook/3006?term_id=567" });
});

test("a 500 with a stack trace is an error with app frames marked", () => {
  const stack = 'Traceback (most recent call last):\n  File "/usr/local/lib/python3.12/site-packages/anyio/x.py", line 9, in run\n    f()\n  File "/app/app/tenancy/guard.py", line 192, in _filter_statements\n    raise KeyError("tenant_id")\nKeyError: \'tenant_id\'';
  const ev = L.backend.parse(raw(JSON.stringify({ ...audit, status_code: 500, error_class: "builtins.KeyError", error_message: "'tenant_id'", stack_trace: stack })));
  assert.equal(ev.level, "ERROR");
  assert.deepEqual(ev.detail.stack.map(f => [f.file, f.line, f.app]), [["anyio/x.py", 9, false], ["app/tenancy/guard.py", 192, true]]);
  assert.equal(ev.fields.source, "app/tenancy/guard.py:192");
});

test("4xx is a warning", () => {
  assert.equal(L.backend.parse(raw(JSON.stringify({ ...audit, status_code: 404 }))).level, "WARN");
});

test("an app event printed as a Python dict after a log prefix is read", () => {
  const ev = L.backend.parse(raw("WARNING:app:{'path': '/auth/users/me', 'method': 'GET', 'status_code': 200, 'tenant_id': 46, 'kind': 'app', 'feature': None, 'ok': True}"));
  assert.equal(ev.level, "WARN");
  assert.equal(ev.fields.tenant, 46);
  assert.equal(ev.fields.kind, "app");
  assert.equal(ev.json.ok, true);
});

test("Python literals: nested, tuples, escapes, calls", () => {
  assert.deepEqual(L.pyLiteral("{'a': [1, 2.5, (3, 'x')], \"b\": None, 'c': 'it\\'s', 'd': False}"), { a: [1, 2.5, [3, "x"]], b: null, c: "it's", d: false });
  assert.equal(L.pyLiteral("{'t': datetime.datetime(2026, 12, 4, 15, 0)}").t, "datetime.datetime(2026, 12, 4, 15, 0)");
  assert.equal(L.pyLiteral("{'a': 1"), undefined);
});

test("a plain log line gives its level and logger", () => {
  const ev = L.backend.parse(raw("2026-12-04 15:02:39,480 WARNING app.tenancy.guard: nothing narrows the statement on user to tenant 46"));
  assert.equal(ev.level, "WARN");
  assert.equal(ev.fields.logger, "app.tenancy.guard");
  assert.equal(ev.title, "nothing narrows the statement on user to tenant 46");
  assert.deepEqual(L.requestCell(ev), { lead: "guard", rest: ev.title });
});

test("uvicorn access lines are parsed and paired with their request", () => {
  const a = L.backend.parse(raw('INFO:     94.187.23.128:0 - "GET /teacher_students/gradebook/3006?term_id=567 HTTP/1.1" 200 OK', { ts: Date.parse("2026-12-04T15:02:40.700Z") }));
  assert.ok(a.access);
  assert.deepEqual([a.fields.method, a.fields.route, a.fields.status, a.fields.client], ["GET", "/teacher_students/gradebook/3006", 200, "94.187.23.128"]);
  const r = L.backend.parse(raw(JSON.stringify(audit)));
  const p = L.Pairer();
  assert.equal(p.add(r), null);
  const done = p.add(a);
  assert.equal(done.pair[0], r);
  assert.equal(done.pair[1], a);
  const other = L.backend.parse(raw('INFO:     1.1.1.1:0 - "GET /x HTTP/1.1" 200 OK'));
  assert.equal(p.add(other), null);
});

test("a traceback printed line by line joins its first line", () => {
  const first = L.backend.parse(raw("ERROR:app:Exception in ASGI application", { ts: 1000 }));
  const next = raw('  File "/app/app/main.py", line 3, in f', { ts: 1001 });
  assert.ok(L.backend.continues(first, next));
  const joined = L.backend.append(first, next);
  assert.equal(joined.detail.stack[0].file, "app/main.py");
  assert.match(joined.text, /\n  File/);
});

test("queries: AND by space, OR binds tighter, negation, wildcards, ranges, status classes", () => {
  const evs = [
    { level: "INFO", title: "GET /teacher", text: "", fields: { tenant: 46, status: 200, path: "/teacher", latency: 80 } },
    { level: "INFO", title: "GET /health", text: "", fields: { tenant: 9, status: 200, path: "/health", latency: 3 } },
    { level: "ERROR", title: "POST /v1/public/tamm/x", text: "boom", fields: { tenant: 9, status: 502, path: "/v1/public/tamm/x", latency: 900 } },
    { level: "INFO", title: "worker", text: "", fields: { tenant: 7 } },
  ];
  const run = q => evs.filter(L.compile(q)).map(e => e.title);
  assert.deepEqual(run("tenant_id:46 OR tenant_id:9  status:*  -path:/health"), ["GET /teacher", "POST /v1/public/tamm/x"]);
  assert.deepEqual(run("-path:/v1/public/tamm/*"), ["GET /teacher", "GET /health", "worker"]);
  assert.deepEqual(run("latency:>500"), ["POST /v1/public/tamm/x"]);
  assert.deepEqual(run("status:5xx"), ["POST /v1/public/tamm/x"]);
  assert.deepEqual(run("level:error"), ["POST /v1/public/tamm/x"]);
  assert.deepEqual(run("boom"), ["POST /v1/public/tamm/x"]);
  assert.deepEqual(run("(tenant:7 OR tenant:46) -worker"), ["GET /teacher"]);
  assert.deepEqual(run(""), evs.map(e => e.title));
  assert.throws(() => L.parseQuery('"open'), /quote/);
});

test("facet toggles rewrite the search and counts ignore the toggles", () => {
  let q = "tenant_id:46 OR tenant_id:9";
  q = L.toggleFacet(q, "group", "/v1/public/tamm", false);
  assert.equal(q, "tenant_id:46 OR tenant_id:9 -group:/v1/public/tamm");
  const evs = [
    { level: "INFO", title: "a", text: "", fields: { tenant: 46, status: 200, group: "/teacher" } },
    { level: "WARN", title: "b", text: "", fields: { tenant: 9, status: 404, group: "/v1/public/tamm" } },
  ];
  const groups = L.facets(evs, L.backend, q);
  const g = groups.find(x => x.key === "group");
  assert.deepEqual(g.items.map(i => [i.value, i.count, i.on]), [["/teacher", 1, true], ["/v1/public/tamm", 1, false]]);
  const level = groups.find(x => x.key === "level");
  assert.deepEqual(level.items.map(i => [i.label, i.count]), [["Info", 1], ["Warning", 1], ["Error", 0]]);
  assert.deepEqual(groups.find(x => x.key === "status").items.map(i => i.value), ["2xx", "4xx"]);
  assert.equal(L.toggleFacet(q, "group", "/v1/public/tamm", true), "tenant_id:46 OR tenant_id:9");
  assert.equal(L.toggleFacet("", "group", "a b", false), '-group:"a b"');
});

test("a facet group's All and None tick or untick the whole group, leaving the rest of the search", () => {
  const values = ["/chat", "/auth", "a b"];
  const none = L.toggleGroup("tenant_id:46 -level:INFO -group:/chat", "group", values, false);
  assert.equal(none, 'tenant_id:46 -level:INFO -group:/chat -group:/auth -group:"a b"');
  assert.deepEqual([...L.excluded(none).group], ["/chat", "/auth", "a b"]);
  const all = L.toggleGroup(none, "group", values, true);
  assert.equal(all, "tenant_id:46 -level:INFO");
  assert.equal(L.toggleGroup("-group:/old", "group", ["/chat"], true), ""); // ticks one no longer listed too
});

test("facet groups list every item, and a long one shows its busiest until Show more", () => {
  const evs = Array.from({ length: 20 }, (_, i) => ({ level: "INFO", title: "t", text: "", fields: { group: `/g${i}`, tenant: i } }));
  for (let i = 0; i < 5; i++) evs.push({ level: "INFO", title: "t", text: "", fields: { group: "/g19", tenant: 19 } });
  const group = L.facets(evs, L.backend, "-group:/g15").find(g => g.key === "group");
  assert.equal(group.items.length, 20); // no longer cut at 12
  assert.equal(group.items[0].value, "/g19"); // busiest first
  const { shown, hidden } = L.shownFacets(group.items, false);
  assert.equal(shown.length, L.FACETS_SHOWN + 1); // the first 8, and /g15 (past them) because it's unticked
  assert.ok(shown.some(it => it.value === "/g15" && !it.on));
  assert.equal(hidden, 20 - shown.length);
  assert.deepEqual(L.shownFacets(group.items, true), { shown: group.items, hidden: 0 });
  // After None (all unticked): the busiest 8 and Show more, plus the one ticked again past them.
  const none = group.items.map(it => ({ ...it, on: it.value === "/g15" }));
  const afterNone = L.shownFacets(none, false);
  assert.deepEqual(afterNone.shown.map(it => it.value), [...none.slice(0, L.FACETS_SHOWN).map(it => it.value), "/g15"]);
  assert.equal(afterNone.hidden, 20 - L.FACETS_SHOWN - 1);
  const short = group.items.slice(0, 3);
  assert.deepEqual(L.shownFacets(short, false), { shown: short, hidden: 0 });
});

test("endpoint groups keep version and public parts together", () => {
  assert.equal(L.endpointGroup("/v1/public/tamm/t4k-ahmad"), "/v1/public/tamm");
  assert.equal(L.endpointGroup("/teacher_students/gradebook/3006?x=1"), "/teacher_students");
  assert.equal(L.endpointGroup("/"), "/");
});

test("the cursor overlaps, drops lines already seen and keeps late ones", () => {
  const c = L.Cursor(1000, 100);
  assert.equal(c.from(), 1000);
  assert.deepEqual(c.take([{ eventId: "a", timestamp: 1500 }, { eventId: "b", timestamp: 1200 }]).map(e => e.eventId), ["b", "a"]);
  assert.equal(c.from(), 1400);
  assert.deepEqual(c.take([{ eventId: "a", timestamp: 1500 }, { eventId: "c", timestamp: 1450 }]).map(e => e.eventId), ["c"]);
});

test("histogram and summary", () => {
  const evs = [{ ts: 0, level: "INFO", fields: { tenant: 1 } }, { ts: 50, level: "WARN", fields: { tenant: 2 } }, { ts: 99, level: "ERROR", fields: {} }];
  const h = L.histogram(evs, 0, 100, 2);
  assert.deepEqual(h.map(b => [b.INFO, b.WARN, b.ERROR]), [[1, 0, 0], [0, 1, 1]]);
  assert.deepEqual(L.summary(evs), { total: 3, warn: 1, error: 1, tenants: 2 });
});

test("AWS errors in plain words; which ones stop a tail", () => {
  assert.match(L.explain({ type: "UnrecognizedClientException" }), /doesn't know this access key/);
  assert.match(L.explain({ type: "InvalidSignatureException", message: "Signature expired: 20261204T100000Z is now earlier than" }), /clock/);
  assert.match(L.explain({ type: "AccessDeniedException" }, "/ecs/x/backend"), /can't read \/ecs\/x\/backend/);
  assert.equal(L.fatal({ type: "AccessDeniedException" }), true);
  assert.equal(L.fatal({ type: "ThrottlingException" }), false);
});

test("profiles: initials, live names, kind guessing", () => {
  assert.equal(L.initials("Production", "Backend"), "PB");
  assert.equal(L.initials("dev"), "DE");
  assert.equal(L.isLive("Production"), true);
  assert.equal(L.isLive("UAT"), false);
  assert.equal(L.colorSlot("LIVE"), 0);
  const k = [L.backend, { id: "celery", match: g => (/celery/.test(g) ? 1 : 0) }];
  assert.equal(L.guessKind("/ecs/instructwin-uat/celery-worker", k).id, "celery");
  assert.equal(L.guessKind("/ecs/instructwin-uat/backend", k).id, "backend");
});

test("clock in UTC and GST", () => {
  const t = Date.parse("2026-12-04T15:02:40.681Z");
  assert.equal(L.clock(t), "15:02:40.681");
  assert.equal(L.clock(t, "GST", false), "19:02:40");
  assert.equal(L.day(t), "Dec 4");
});

test("JSON lines unpack embedded JSON and note truncated bodies", () => {
  const { lines, truncated } = L.jsonLines({ a: 1, response_body: "{\"id\": 3}", request_body: "{\"x\": \"abc...(truncated)" });
  const text = lines.map(l => l.map(t => t[1]).join("")).join("\n");
  assert.match(text, /"response_body": \{\n    "id": 3\n  \}/);
  assert.deepEqual(truncated, ["request_body"]);
  assert.ok(lines[1].some(([c, t]) => c === "key" && t === '"a"'));
});

test("CSV export quotes what needs it", () => {
  const ev = L.backend.parse(raw(JSON.stringify(audit)));
  const out = L.csv([ev], L.backend).split("\r\n");
  assert.equal(out[0], "time,level,message,Status,Latency,User,Tenant");
  assert.match(out[1], /^2026-12-04T15:02:40\.681Z,INFO,GET \/teacher_students\/gradebook\/3006\?term_id=567,200,84,207755,46$/);
});

test("stack frames keep the source line Python prints under them", () => {
  const tb = L.traceback('Traceback (most recent call last):\n  File "/app/tenancy/guard.py", line 192, in _filter_statements\n    raise TenantLeak(stmt)\n  File "/usr/lib/python3.12/threading.py", line 1075, in _bootstrap_inner\n  File "/app/auth/auth.py", line 1191, in switch_member_scope\n    user = svc.get_user_by_id(uid)\nTenantLeak: user');
  assert.deepEqual(tb.frames.map(f => f.code), ["raise TenantLeak(stmt)", "", "user = svc.get_user_by_id(uid)"]);
  assert.equal(tb.frames[0].path, "/app/tenancy/guard.py");
});
