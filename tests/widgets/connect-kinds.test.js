// Tests for Connect's log parsers (viewer kinds). Run: node --test tests/widgets/connect-kinds.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const K = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "connect", "kinds.js"));

const IDS = ["celery", "database", "redis", "elastic"];
const END = Date.UTC(2026, 11, 4, 15, 5, 0);
const utc = (h, m, s, ms = 0) => Date.UTC(2026, 11, 4, h, m, s, ms);
const raw = (message, o = {}) => ({ eventId: "e1", timestamp: utc(10, 42, 6, 130), logStreamName: "s1", message, ...o });

/** What the widget does with a page of events: fold continuation lines into the event before them. */
function fold(kind, raws) {
  const out = [];
  for (const r of raws) {
    const prev = out[out.length - 1];
    if (prev && kind.continues && kind.continues(prev, r)) { out[out.length - 1] = kind.append(prev, r); continue; }
    const ev = kind.parse(r);
    if (ev) out.push(ev);
  }
  return out;
}

function assertLogEvent(ev, r) {
  assert.equal(typeof ev.id, "string");
  assert.ok(Number.isFinite(ev.ts), "ts is a number");
  assert.equal(ev.stream, r.logStreamName);
  assert.ok(["INFO", "WARN", "ERROR"].includes(ev.level), ev.level);
  assert.equal(typeof ev.title, "string");
  assert.ok(!/\n/.test(ev.title), "title is one line");
  assert.ok(ev.fields && typeof ev.fields === "object");
  for (const v of Object.values(ev.fields)) assert.ok(v === null || ["string", "number"].includes(typeof v), `field value ${v}`);
  assert.ok(ev.json === null || typeof ev.json === "object");
  assert.ok(Array.isArray(ev.detail.grid));
  for (const row of ev.detail.grid) assert.ok(row.length === 2 && row.every(x => typeof x === "string"), JSON.stringify(row));
  if (ev.detail.code) assert.ok(["sql", "json", "text"].includes(ev.detail.code.lang));
}

// ---------------------------------------------------------------- shape

test("exports the four kinds and their samples, shaped as the contract says", () => {
  for (const id of IDS) {
    const k = K[id];
    assert.equal(k.id, id);
    assert.ok(k.label && k.description && typeof k.match === "function" && typeof k.parse === "function");
    assert.equal(k.columns.filter(c => c.width === "flex").length, 1, `${id}: one flex column`);
    for (const c of k.columns) {
      assert.ok(c.key && c.label && (c.width === "flex" || typeof c.width === "number"));
      assert.ok(!["ts", "time", "level"].includes(c.key), "time and level columns are the widget's");
    }
    assert.ok(k.facets.length >= 2 && k.facets.every(f => f.key && f.title));
    assert.equal(!!k.continues, !!k.append, `${id}: continues and append come together`);
    const s = K.samples[id];
    assert.ok(s.length >= 12 && s.length <= 25, `${id}: ${s.length} samples`);
    for (const r of s) {
      assert.ok(r.timestamp >= END - 15 * 60000 && r.timestamp <= END + 15000, `${id} sample time ${new Date(r.timestamp).toISOString()}`);
      assert.ok(typeof r.eventId === "string" && typeof r.message === "string" && r.logStreamName);
    }
    assert.equal(new Set(s.map(r => r.eventId)).size, s.length, `${id}: unique event ids`);
  }
});

test("every sample parses without throwing, and the folded set has warnings and errors", () => {
  for (const id of IDS) {
    for (const r of K.samples[id]) {
      const ev = K[id].parse(r);
      assert.ok(ev, `${id}: ${r.message.slice(0, 60)}`);
      assertLogEvent(ev, r);
      assert.equal(ev.text, r.message, "text is the raw message");
    }
    const levels = new Set(fold(K[id], K.samples[id]).map(e => e.level));
    assert.ok(levels.has("WARN") && levels.has("ERROR"), `${id}: ${[...levels]}`);
  }
});

test("odd input never throws: nothing → null, unreadable → a keyword-levelled event with no fields", () => {
  for (const id of IDS) {
    const k = K[id];
    for (const bad of [null, undefined, 42, {}, { message: "" }, { message: "   " }]) assert.equal(k.parse(bad), null);
    const ev = k.parse(raw("something odd ERROR happened\nsecond line"));
    assert.equal(ev.level, "ERROR");
    assert.equal(ev.title, "something odd ERROR happened");
    assert.deepEqual(ev.fields, {});
    assert.equal(k.parse(raw("a WARNING line")).level, "WARN");
    assert.equal(k.parse(raw("just text")).level, "INFO");
    for (const weird of ["{", "[", "{'a': datetime(2026)}", "# Time:", "[2026-12-04T10:42:01,1][", ",,,,,,,", "\u0000￿"]) {
      assert.doesNotThrow(() => k.parse(raw(weird)), `${id}: ${weird}`);
      if (k.continues) {
        const prev = k.parse(raw("x"));
        assert.doesNotThrow(() => k.continues(prev, raw(weird)));
        assert.doesNotThrow(() => k.append(prev, raw(weird)));
      }
    }
  }
});

test("match() picks the kind from the log group name", () => {
  const best = g => IDS.map(id => [id, K[id].match(g)]).sort((a, b) => b[1] - a[1])[0];
  assert.equal(K.celery.match("/ecs/instructwin-uat/celery-worker"), 1);
  assert.equal(K.database.match("/aws/rds/instance/x/slowquery"), 1);
  assert.equal(K.database.match("/aws/rds/instance/schools-uat-db/error"), 1);
  assert.equal(K.redis.match("/aws/elasticache/schools-uat-redis/slow-log"), 1);
  assert.equal(K.elastic.match("/aws/OpenSearchService/domains/logs/search-logs"), 1);
  assert.equal(K.elastic.match("/aws/elasticache/x"), 0, "elasticache is not elastic");
  assert.deepEqual(best("/ecs/instructwin-uat/celery-worker"), ["celery", 1]);
  assert.equal(best("redis-slowlog")[0], "redis");
  assert.equal(best("/es/app-logs")[0], "elastic");
  assert.equal(best("my-opensearch-errors")[0], "elastic");
  for (const id of IDS) {
    const v = K[id].match("/aws/lambda/thing");
    assert.ok(v >= 0 && v <= 1);
  }
});

test("a log group that names no kind opens with Backend, not Celery", () => {
  const L = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "connect", "logs.js"));
  const KINDS = [L.backend, K.celery, K.database, K.redis, K.elastic]; // the widget's order
  const guess = g => L.guessKind(g, KINDS).id;
  assert.equal(guess("/ecs/instructwin-assessments-dev/logging"), "backend");
  assert.equal(guess("/ecs/instructwin-assessments-dev/backend"), "backend");
  assert.equal(guess("/ecs/instructwin-uat/celery-worker"), "celery");
  assert.equal(guess("/ecs/instructwin-uat/worker"), "celery");
  assert.equal(guess("/aws/rds/instance/x/slowquery"), "database");
});

// ---------------------------------------------------------------- celery

test("celery: Celery's worker lines become task fields, with levels from the state", () => {
  const c = K.celery;
  let ev = c.parse(raw("[2026-12-04 10:42:06,123: INFO/MainProcess] Task app.tasks.grade_submission[8f2c3b1e-4d5a-4c6b-9e7f-1a2b3c4d5e6f] received"));
  assert.equal(ev.ts, utc(10, 42, 6, 123), "no zone: UTC");
  assert.equal(ev.level, "INFO");
  assert.deepEqual(ev.fields, { task: "app.tasks.grade_submission", task_id: "8f2c3b1e-4d5a-4c6b-9e7f-1a2b3c4d5e6f",
    state: "received", runtime: null, retries: null, worker: "MainProcess" });

  ev = c.parse(raw("[2026-12-04 10:42:07,500: INFO/ForkPoolWorker-2] Task app.tasks.grade_submission[8f2c] succeeded in 1.23s: None"));
  assert.equal(ev.fields.state, "succeeded");
  assert.equal(ev.fields.runtime, 1.23);
  assert.equal(ev.fields.worker, "ForkPoolWorker-2");
  assert.ok(ev.detail.grid.some(([k, v]) => k === "runtime" && v === "1.23 s"));

  ev = c.parse(raw("[2026-12-04 10:42:07,500: INFO/ForkPoolWorker-2] Task app.tasks.x[8f2c] retry: Retry in 60s: ConnectionError('boom')"));
  assert.equal(ev.fields.state, "retry");
  assert.equal(ev.level, "WARN", "retry → WARN even on an INFO line");
  assert.ok(ev.detail.grid.some(([k, v]) => k === "retry in" && v === "1 m 00 s"));

  ev = c.parse(raw("[2026-12-04 10:42:07,500: ERROR/ForkPoolWorker-2] Task app.tasks.x[8f2c] raised unexpected: KeyError('tenant_id')"));
  assert.equal(ev.fields.state, "failed");
  assert.equal(ev.level, "ERROR");
  assert.ok(ev.detail.grid.some(([k, v]) => k === "exception" && v === "KeyError('tenant_id')"));

  ev = c.parse(raw("[2026-12-04 10:42:07,500: INFO/ForkPoolWorker-2] Task app.tasks.x[8f2c] raised expected: Ignore()"));
  assert.equal(ev.level, "ERROR", "failed → ERROR");

  ev = c.parse(raw("[2026-12-04 10:42:07,500: WARNING/ForkPoolWorker-1] app.tasks.x[8f2c3b1e-4d5a-4c6b-9e7f-1a2b3c4d5e6f]: almost out of quota"));
  assert.equal(ev.fields.task, "app.tasks.x", "worker_task_log_format");
  assert.equal(ev.level, "WARN");
});

test("celery: the app's plain and JSON lines, with their time zones", () => {
  const c = K.celery;
  let ev = c.parse(raw("2026-12-04 10:42:06,123 WARNING ChatAgent: fell back to the fast tier"));
  assert.equal(ev.level, "WARN");
  assert.equal(ev.fields.logger, "ChatAgent");
  assert.equal(ev.title, "fell back to the fast tier");
  assert.equal(ev.ts, utc(10, 42, 6, 123));

  ev = c.parse(raw('{"timestamp": "2026-12-04T14:42:06.120000+04:00", "event_type": "prohibited_topic_screen", "verdict": "blocked"}'));
  assert.equal(ev.ts, utc(10, 42, 6, 120), "+04:00 (Asia/Dubai) → UTC");
  assert.equal(ev.json.verdict, "blocked");
  assert.equal(ev.fields.verdict, "blocked", "scalars are query terms");
  assert.equal(ev.title, "prohibited_topic_screen · blocked");

  ev = c.parse(raw('{"asctime": "2026-12-04 10:42:06,123", "levelname": "ERROR", "task_name": "a.b", "task_id": "t1", "state": "FAILURE", "message": "boom"}'));
  assert.equal(ev.level, "ERROR");
  assert.equal(ev.fields.task, "a.b");
  assert.equal(ev.fields.state, "failed");
  assert.equal(ev.title, "boom");

  // The telemetry payload log_event() prints: a Python dict repr.
  ev = c.parse(raw("[2026-12-04 10:42:06,123: INFO/ForkPoolWorker-1] {'kind': 'ai_usage', 'feature': 'chat', 'status': 'error', 'error_class': 'RateLimitError', 'reasoning_tokens': None, 'ok': True, 'created_at': '2026-12-04T14:42:06.100000+04:00'}"));
  assert.equal(ev.json.kind, "ai_usage");
  assert.equal(ev.json.reasoning_tokens, null);
  assert.equal(ev.json.ok, true);
  assert.equal(ev.level, "ERROR", "status error");
  assert.equal(ev.ts, utc(10, 42, 6, 100), "the payload's own time wins");
  assert.equal(ev.fields.worker, "ForkPoolWorker-1");
});

test("celery: a zoneless time is moved by whole quarter hours when CloudWatch's clock says it's local", () => {
  const ev = K.celery.parse(raw("[2026-12-04 14:42:06,123: INFO/MainProcess] hello", { timestamp: utc(10, 42, 6, 125) }));
  assert.equal(ev.ts, utc(10, 42, 6, 123));
  const near = K.celery.parse(raw("[2026-12-04 10:41:59,000: INFO/MainProcess] hello", { timestamp: utc(10, 42, 6, 125) }));
  assert.equal(near.ts, utc(10, 41, 59), "seconds of lag are not a zone");
});

test("celery: a traceback shipped one line per event folds into the failure, with its stack", () => {
  const evs = fold(K.celery, K.samples.celery);
  const fail = evs.find(e => e.fields.state === "failed" && e.fields.task === "graded_quiz.grade_ai_question_batch");
  assert.ok(fail);
  assert.equal(evs.filter(e => /^\s*File "/.test(e.title) || e.title.startsWith("Traceback")).length, 0, "no stray traceback rows");
  const parts = K.samples.celery.filter(r => r.logStreamName === fail.stream && r.timestamp >= fail.ts && r.timestamp <= fail.ts + 10);
  assert.equal(fail.text, parts.map(r => r.message).join("\n"), "text is the raw messages joined");
  assert.equal(fail.id, parts[0].eventId);
  assert.deepEqual(fail.detail.stack, [
    { file: "celery/app/trace.py", line: 453, fn: "trace_task", app: false },
    { file: "app/tenancy/context.py", line: 188, fn: "wrapper", app: true },
  ]);
  assert.equal(fail.detail.code.lang, "text");
  assert.ok(fail.detail.code.text.startsWith("Traceback (most recent call last):"));
  assert.ok(fail.detail.code.text.endsWith("KeyError: 'tenant_id'"));
  assert.ok(fail.detail.grid.some(([k, v]) => k === "exception" && v === "KeyError: 'tenant_id'"));
  assert.equal(fail.title.split("\n").length, 1);
  assert.equal(fail.level, "ERROR");
});

test("celery: continues() only takes lines of the same stream that belong to the line before", () => {
  const c = K.celery;
  const prev = c.parse(raw("[2026-12-04 10:42:06,123: ERROR/ForkPoolWorker-2] oops"));
  assert.equal(c.continues(prev, raw("Traceback (most recent call last):")), true);
  assert.equal(c.continues(prev, raw("Traceback (most recent call last):", { logStreamName: "other" })), false);
  assert.equal(c.continues(prev, raw("[2026-12-04 10:42:06,200: INFO/MainProcess] next")), false);
  assert.equal(c.continues(prev, raw("    indented detail")), true);
  assert.equal(c.continues(prev, raw("plain words")), false);
  assert.equal(c.continues(prev, raw("Traceback (most recent call last):", { timestamp: utc(10, 50, 0) })), false, "too late");
  const joined = c.append(prev, raw("Traceback (most recent call last):"));
  assert.equal(joined.text, "[2026-12-04 10:42:06,123: ERROR/ForkPoolWorker-2] oops\nTraceback (most recent call last):");
  assert.equal(c.continues(joined, raw("ValueError: x")), true, "inside a traceback everything up to the next log line");
});

test("celery: state tones, runtime format, short task id", () => {
  const col = key => K.celery.columns.find(c => c.key === key);
  assert.equal(col("state").tone("succeeded"), "ok");
  assert.equal(col("state").tone("failed"), "error");
  assert.equal(col("state").tone("retry"), "warn");
  assert.equal(col("runtime").format(38.9412), "38.9 s");
  assert.equal(col("runtime").format(0.2205), "221 ms");
  assert.equal(col("runtime").format(null), "");
  assert.equal(col("task_id").format("8f2c3b1e-4d5a"), "8f2c3b1e");
  const ev = K.celery.parse(raw("[2026-12-04 10:42:06,123: INFO/MainProcess] Task a.b[x] received"));
  assert.equal(K.celery.columns.find(c => c.width === "flex").format(undefined, ev), ev.title);
});

// ---------------------------------------------------------------- database

const SLOW = [
  "# Time: 2026-12-04T10:42:01.123456Z",
  "# User@Host: schools_app[schools_app] @  [10.0.12.41]  Id: 48213",
  "# Query_time: 12.418734  Lock_time: 0.000012 Rows_sent: 25  Rows_examined: 412880",
  "use schools;",
  "SET timestamp=1796380909;",
  "SELECT id",
  "  FROM users",
  " WHERE tenant_id = 7;",
];

test("database: an RDS slow-query entry (one event) → fields, SQL, level", () => {
  const ev = K.database.parse(raw(SLOW.join("\n")));
  assert.equal(ev.ts, utc(10, 42, 1, 123), "# Time with Z");
  assert.deepEqual(ev.fields, { kind: "slow", db: "schools", user: "schools_app", host: "10.0.12.41", query_time: 12.418734,
    lock_time: 0.000012, rows_sent: 25, rows_examined: 412880, code: null });
  assert.equal(ev.level, "ERROR", "≥ 10 s");
  assert.equal(ev.title, "SELECT id FROM users WHERE tenant_id = 7;");
  assert.deepEqual(ev.detail.code, { lang: "sql", text: "SELECT id\n  FROM users\n WHERE tenant_id = 7;" });
  assert.ok(ev.detail.grid.some(([k, v]) => k === "rows examined" && v === "412,880"));
  const quick = K.database.parse(raw(SLOW.join("\n").replace("12.418734", "2.418734")));
  assert.equal(quick.level, "WARN");
});

test("database: a slow entry shipped one line per event is joined back into one", () => {
  const lines = SLOW.map((m, i) => raw(m, { eventId: "e" + i, timestamp: utc(10, 42, 1, 200 + i) }));
  const next = raw("# Time: 2026-12-04T10:43:00.000000Z", { eventId: "n" });
  const evs = fold(K.database, lines.concat([next]));
  assert.equal(evs.length, 2);
  const whole = K.database.parse(raw(SLOW.join("\n")));
  assert.deepEqual(evs[0].fields, whole.fields);
  assert.equal(evs[0].text, SLOW.join("\n"));
  assert.equal(evs[0].id, "e0");
  assert.deepEqual(evs[0].detail.code, whole.detail.code);
  // A whole entry doesn't swallow the next one.
  assert.equal(K.database.continues(whole, raw(SLOW.join("\n"))), false);
  assert.equal(K.database.continues(whole, raw("SELECT 1;")), false, "statement already closed");
});

test("database: MySQL 8 and 5.7 error log lines, general log, audit log", () => {
  let ev = K.database.parse(raw("2026-12-04T10:42:01.123456Z 12 [Warning] [MY-010055] [Server] IP address '10.0.7.19' could not be resolved: Name or service not known"));
  assert.equal(ev.level, "WARN");
  assert.equal(ev.fields.kind, "error");
  assert.equal(ev.fields.code, "MY-010055");
  assert.equal(ev.fields.host, "10.0.7.19");
  assert.equal(ev.title, "IP address '10.0.7.19' could not be resolved: Name or service not known");
  assert.equal(ev.ts, utc(10, 42, 1, 123));
  ev = K.database.parse(raw("2026-12-04T10:42:01.123456Z 0 [ERROR] InnoDB: Unable to lock ./ibdata1"));
  assert.equal(ev.level, "ERROR");
  assert.equal(ev.fields.code, null);
  ev = K.database.parse(raw("2026-12-04T10:42:01.123456Z 3 [Note] [MY-010914] [Server] Aborted connection 3 to db: 'schools' user: 'app' host: '10.0.1.2' (Got an error reading communication packets)."));
  assert.equal(ev.level, "INFO");
  assert.equal(ev.fields.db, "schools");
  ev = K.database.parse(raw("2026-12-04T10:42:01.123456Z\t   15 Query\tSELECT 1"));
  assert.equal(ev.fields.kind, "general");
  assert.equal(ev.title, "SELECT 1");
  assert.equal(ev.detail.code.lang, "sql");
  ev = K.database.parse(raw("20261204 10:42:01,ip-10-0-1-5,report_ro,10.0.9.3,26,301,QUERY,schools,'SELECT * FROM t',1142"));
  assert.equal(ev.fields.kind, "audit");
  assert.equal(ev.level, "WARN");
  assert.equal(ev.title, "SELECT * FROM t");
  assert.equal(ev.ts, utc(10, 42, 1));
});

test("database: MySQL 5.6 '# Time: YYMMDD' and duration facet / tone", () => {
  const ev = K.database.parse(raw("# Time: 261204 10:42:01\n# User@Host: a[a] @ localhost []\n# Query_time: 0.5  Lock_time: 0 Rows_sent: 1  Rows_examined: 1\nSELECT 1;"));
  assert.equal(ev.ts, utc(10, 42, 1));
  assert.equal(ev.fields.user, "a");
  assert.equal(ev.fields.host, "localhost");
  const bucket = K.database.facets.find(f => f.key === "query_time").bucket;
  assert.equal(bucket(0.4), "< 1 s");
  assert.equal(bucket(2.4), "1–5 s");
  assert.equal(bucket(6), "5–10 s");
  assert.equal(bucket(12.7), "≥ 10 s");
  assert.equal(bucket(null), "");
  const tone = K.database.columns.find(c => c.key === "query_time").tone;
  assert.equal(tone(12), "error");
  assert.equal(tone(2), "warn");
  assert.equal(tone(0.3), "");
});

// ---------------------------------------------------------------- redis

test("redis: ElastiCache slow log, JSON and TEXT", () => {
  let ev = K.redis.parse(raw('{"CacheClusterId":"logslowxxxxmsxj","CacheNodeId":"0001","Id":296,"Timestamp":1605631822,"Duration (us)":12450,"Command":"GET ... (1 more arguments)","ClientAddress":"192.168.12.104:55452","ClientName":"logslowxxxxmsxj##"}'));
  assert.deepEqual(ev.fields, { kind: "slow", command: "GET", duration_ms: 12.45, client: "192.168.12.104:55452", node: "logslowxxxxmsxj/0001" });
  assert.equal(ev.ts, 1605631822000, "Timestamp is seconds");
  assert.equal(ev.level, "WARN");
  assert.equal(ev.title, "GET ... (1 more arguments)");
  assert.equal(ev.json.Id, 296);

  ev = K.redis.parse(raw("logslowxxxxmsxj,0001,1605631822,182340,KEYS ... (1 more arguments),192.168.12.104:55452,logslowxxxxmsxj## "));
  assert.equal(ev.fields.command, "KEYS");
  assert.equal(ev.fields.duration_ms, 182.34);
  assert.equal(ev.fields.client, "192.168.12.104:55452");
  assert.equal(ev.level, "ERROR", "≥ 100 ms");
  assert.equal(ev.ts, 1605631822000);
});

test("redis: engine log, JSON, TEXT and redis-server's own line", () => {
  let ev = K.redis.parse(raw('{"CacheClusterId":"c1","CacheNodeId":"0001","LogLevel":"WARNING","Role":"M","Time":"12 Nov 2020 01:28:57.994 UTC","Message":"Client closed for overcoming of output buffer limits."}'));
  assert.equal(ev.fields.kind, "engine");
  assert.equal(ev.fields.role, "primary");
  assert.equal(ev.level, "WARN");
  assert.equal(ev.ts, Date.UTC(2020, 10, 12, 1, 28, 57, 994));
  ev = K.redis.parse(raw("xxxxxxxxxxxzy-engine-log-test/0001:M 29 Oct 2020 20:12:20.499 UTC * A slow-running Lua script detected that is still in execution after 1000 microseconds."));
  assert.equal(ev.level, "INFO");
  assert.equal(ev.fields.node, "xxxxxxxxxxxzy-engine-log-test/0001");
  assert.equal(ev.ts, Date.UTC(2020, 9, 29, 20, 12, 20, 499));
  ev = K.redis.parse(raw("1:M 04 Dec 2026 10:42:01.123 # Background saving error"));
  assert.equal(ev.level, "ERROR", "a warning that reports a failure");
  assert.equal(ev.ts, utc(10, 42, 1, 123));
  assert.equal(ev.title, "Background saving error");
});

test("redis: duration facet and tone", () => {
  const bucket = K.redis.facets.find(f => f.key === "duration_ms").bucket;
  assert.equal(bucket(4), "< 10 ms");
  assert.equal(bucket(48.9), "10–100 ms");
  assert.equal(bucket(182), "≥ 100 ms");
  const col = K.redis.columns.find(c => c.key === "duration_ms");
  assert.equal(col.tone(182), "error");
  assert.equal(col.format(12.45), "12.5 ms");
});

// ---------------------------------------------------------------- elastic

test("elastic: search slow log → index, shard, took, the query as JSON", () => {
  const ev = K.elastic.parse(raw('[2026-12-04T10:42:01,123][WARN ][index.search.slowlog.query] [node-1] [app-logs][0] took[1.2s], took_millis[1234], total_hits[42 hits], types[], stats[], search_type[QUERY_THEN_FETCH], total_shards[5], source[{"query":{"terms":{"tags":["a","b"]}}}], id[], '));
  assert.deepEqual(ev.fields, { kind: "search_slow", index: "app-logs", shard: 0, took_ms: 1234, node: "node-1", logger: "index.search.slowlog.query" });
  assert.equal(ev.level, "WARN");
  assert.equal(ev.ts, utc(10, 42, 1, 123));
  assert.equal(ev.title, '{"query":{"terms":{"tags":["a","b"]}}}');
  assert.equal(ev.detail.code.lang, "json");
  assert.deepEqual(JSON.parse(ev.detail.code.text), { query: { terms: { tags: ["a", "b"] } } });
  assert.equal(ev.json.total_hits, "42 hits");
});

test("elastic: index slow log, error log with its stack trace, gc lines are not an index", () => {
  let ev = K.elastic.parse(raw('[2026-12-04T10:42:01,123][INFO ][index.indexing.slowlog.index] [n1] [audit_events/Xq2mVt8bS3Kc] took[812.4ms], took_millis[812], type[_doc], id[abc], routing[], source[{"a":1'));
  assert.equal(ev.fields.kind, "index_slow");
  assert.equal(ev.fields.index, "audit_events");
  assert.equal(ev.fields.shard, null);
  assert.equal(ev.fields.took_ms, 812);
  assert.equal(ev.level, "WARN", "slow logs are WARN whatever their tier");
  assert.equal(ev.detail.code.lang, "text", "truncated source isn't JSON");

  ev = K.elastic.parse(raw("[2026-12-04T10:42:01,123][WARN ][o.o.m.j.JvmGcMonitorService] [n1] [gc][1834201] overhead, spent [1.1s] collecting in the last [1.6s]"));
  assert.equal(ev.fields.kind, "app");
  assert.equal(ev.fields.index, null);
  assert.equal(ev.level, "WARN");

  const head = raw("[2026-12-04T10:42:01,123][ERROR][o.o.i.e.Engine] [n1] [app-logs][4] failed engine [refresh failed]");
  const evs = fold(K.elastic, [head,
    raw("java.io.IOException: No space left on device", { eventId: "e2" }),
    raw("\tat sun.nio.ch.FileDispatcherImpl.write0(Native Method) ~[?:?]", { eventId: "e3" }),
    raw("[2026-12-04T10:42:02,000][WARN ][o.o.c.r.a.DiskThresholdMonitor] [n1] high disk watermark [90%] exceeded", { eventId: "e4" })]);
  assert.equal(evs.length, 2);
  assert.equal(evs[0].level, "ERROR");
  assert.equal(evs[0].fields.kind, "error");
  assert.equal(evs[0].fields.index, "app-logs");
  assert.equal(evs[0].fields.shard, 4);
  assert.equal(evs[0].title, "failed engine [refresh failed]");
  assert.equal(evs[0].detail.code.text, "java.io.IOException: No space left on device\n\tat sun.nio.ch.FileDispatcherImpl.write0(Native Method) ~[?:?]");
  assert.ok(evs[0].detail.grid.some(([k, v]) => k === "exception" && v.startsWith("java.io.IOException")));
  assert.equal(evs[1].fields.kind, "app");
});

test("elastic: audit log JSON, kind facet labels, took tone", () => {
  const ev = K.elastic.parse(raw('{"audit_category":"FAILED_LOGIN","audit_rest_request_method":"GET","audit_rest_request_path":"/_search","audit_request_effective_user":"bob","@timestamp":"2026-12-04T14:42:01.123+04:00"}'));
  assert.equal(ev.fields.kind, "audit");
  assert.equal(ev.level, "WARN");
  assert.equal(ev.title, "FAILED_LOGIN bob GET /_search");
  assert.equal(ev.ts, utc(10, 42, 1, 123));
  const kindFacet = K.elastic.facets.find(f => f.key === "kind");
  assert.equal(kindFacet.bucket("search_slow"), "Search slow log");
  assert.ok(K.elastic.facets.some(f => f.key === "level"));
  const took = K.elastic.columns.find(c => c.key === "took_ms");
  assert.equal(took.tone(12310), "error");
  assert.equal(took.tone(1432), "warn");
  assert.equal(took.format(1432), "1.43 s");
});
