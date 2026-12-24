// Tests for Dev Toolbox's tools. Run: node --test tests/widgets/dev-toolbox.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("path");
const nodeCrypto = require("node:crypto");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "dev-toolbox");
const T = require(path.join(dir, "tools.js")), { run } = require(path.join(dir, "regex-worker.js"));

const b64 = v => Buffer.from(typeof v === "string" ? v : JSON.stringify(v)).toString("base64url");
const D = (a, b) => T.diff(JSON.stringify(a), JSON.stringify(b));
const counts = d => [d.changed, d.added, d.removed];
function token(alg, payload, sign) { const s = b64({ alg, typ: "JWT" }) + "." + b64(payload); return s + "." + sign(s).toString("base64url"); }
const hs = secret => s => nodeCrypto.createHmac("sha256", secret).update(s).digest();

test("json diff: key order is ignored, and each side is still valid JSON", () => {
  assert.deepEqual(counts(D({ a: 1, b: { c: 2, d: 3 } }, { b: { d: 3, c: 2 }, a: 1 })), [0, 0, 0]);
  const a = { id: 204, plan: "basic", seats: 120, trial: true, address: { city: "Amman" }, list: [1, 2, 3] };
  const b = { list: [1, 3, 4], id: 204, plan: "plus", seats: 250, sso: true, address: { city: "Amman" } };
  const d = D(a, b);
  assert.deepEqual(counts(d), [2, 2, 2]);
  const side = k => JSON.parse(d.rows.map(r => r[k]).filter(x => x !== null).join("\n"));
  assert.deepEqual(side("l"), a);
  assert.deepEqual(side("r"), b);
});

test("json diff: lists line up around what was added, and different kinds of value are a change", () => {
  assert.deepEqual(counts(D([1, 2, 3], [0, 1, 2, 3])), [0, 1, 0]);
  assert.deepEqual(counts(D([{ id: 1, n: "a" }, { id: 2 }], [{ id: 1, n: "b" }, { id: 2 }])), [1, 0, 0]);
  assert.deepEqual(counts(D([1, 2, 3, 4], [1, 4])), [0, 0, 2]);
  assert.deepEqual(counts(D({ a: [] }, { a: {} })), [1, 0, 0]);
  assert.deepEqual(counts(D([], [1])), [0, 1, 0]);
  assert.deepEqual(counts(D(null, 0)), [1, 0, 0]);
});

test("json: long ids aren't rounded, so a changed last digit is seen", () => {
  const d = T.diff('{"id": 12345678901234567890}', '{"id": 12345678901234567891}');
  assert.deepEqual(counts(d), [1, 0, 0]);
  assert.equal(d.rows[1].l, '  "id": 12345678901234567890');
  assert.equal(T.format('{"a":12345678901234567890,"b":[],"c":{}}'), '{\n  "a": 12345678901234567890,\n  "b": [],\n  "c": {}\n}');
  assert.deepEqual(counts(T.diff("1.0", "1")), [0, 0, 0]);
});

test("json: an error says where it is", () => {
  assert.throws(() => T.parseJson('{\n  "a": 1,\n  oops\n}'), e => e.line === 3 && e.col === 3 && !/position/.test(e.message));
  for (const [s, line, col] of [['{"a":\n oops}', 2, 2], ['{"a": 1', 1, 8], ["", 1, 1], ["[1,]", 1, 4], ['{"a" 1}', 1, 6], ['{"a":1,}', 1, 8], ["[1 2]", 1, 4], ["{} x", 1, 4], ['["a\nb"]', 1, 2], ["[1}", 1, 3], ["01", 1, 2], ['{"a":1}\n]', 2, 1]]) {
    assert.throws(() => T.parseJson(s), e => e.line === line && e.col === col, JSON.stringify(s));
  }
});

test("json: a key named __proto__ is only a key", () => {
  assert.deepEqual(counts(T.diff('{"__proto__": 1}', '{"__proto__": 2}')), [1, 0, 0]);
  assert.equal({}.polluted, undefined);
});

test("jwt: read, with Bearer or line breaks around it, and refused in plain words", () => {
  const t = token("HS256", { name: "Zoë", exp: 100 }, hs("s"));
  assert.equal(T.jwt("Bearer " + t).payload.name, "Zoë");
  assert.equal(T.jwt("  " + t.slice(0, 20) + "\n" + t.slice(20)).header.alg, "HS256");
  assert.throws(() => T.jwt("a.b"), /three parts/);
  assert.throws(() => T.jwt("a.b.c.d.e"), /encrypted/);
  assert.throws(() => T.jwt("%%.%%.x"), /header can't be read/);
});

test("jwt: whether it is valid now", () => {
  const now = 1000000;
  assert.deepEqual(T.jwtState({ exp: 1000 + 42 * 60 }, now), { ok: true, text: "Valid for 42 minutes more", at: 1000000 + 42 * 60000 });
  assert.equal(T.jwtState({ exp: 1000 }, now).ok, false);
  assert.match(T.jwtState({ exp: 1000 - 7200 }, now).text, /Expired 2 hours ago/);
  assert.match(T.jwtState({ nbf: 1060 }, now).text, /another 1 minute$/);
  assert.equal(T.jwtState({}, now).ok, null);
});

test("jwt: signatures checked with a secret or a public key", async () => {
  const t = token("HS256", { a: 1 }, hs("secret"));
  assert.equal(await T.jwtVerify(t, "secret"), true);
  assert.equal(await T.jwtVerify(t, "Secret"), false);
  await assert.rejects(T.jwtVerify(t, ""), /secret first/);
  const rsa = nodeCrypto.generateKeyPairSync("rsa", { modulusLength: 2048 }), pem = k => k.publicKey.export({ type: "spki", format: "pem" });
  const r = token("RS256", { a: 1 }, s => nodeCrypto.sign("sha256", Buffer.from(s), rsa.privateKey));
  assert.equal(await T.jwtVerify(r, pem(rsa)), true);
  const ps = token("PS256", { a: 1 }, s => nodeCrypto.sign("sha256", Buffer.from(s), { key: rsa.privateKey, padding: nodeCrypto.constants.RSA_PKCS1_PSS_PADDING, saltLength: 32 }));
  assert.equal(await T.jwtVerify(ps, pem(rsa)), true);
  const ec = nodeCrypto.generateKeyPairSync("ec", { namedCurve: "P-256" });
  const e = token("ES256", { a: 1 }, s => nodeCrypto.sign("sha256", Buffer.from(s), { key: ec.privateKey, dsaEncoding: "ieee-p1363" }));
  assert.equal(await T.jwtVerify(e, pem(ec)), true);
  await assert.rejects(T.jwtVerify(r, pem(ec)), /doesn't fit RS256/);
  await assert.rejects(T.jwtVerify(r, "hello"), /public key/);
  await assert.rejects(T.jwtVerify(token("none", {}, () => Buffer.alloc(0)), "x"), /can't be checked/);
});

test("base64: any text there and back, the URL kind, and bytes that aren't text", () => {
  for (const s of ["", "a", "ab", "abc", "مرحبا 👋", "x".repeat(20000)]) for (const url of [false, true]) assert.equal(T.decodeText(T.encodeText(s, url)).text, s);
  assert.equal(T.encodeText("??>>", true), "Pz8-Pg");
  assert.equal(T.decodeText("aGVs\nbG8=").text, "hello");
  assert.deepEqual(T.decodeText("/////w=="), { text: null, size: 4 });
  assert.throws(() => T.decodeText("a*b"), /isn't Base64/);
  assert.throws(() => T.decodeText("abcde"), /isn't Base64/);
});

test("times: seconds to nanoseconds by their length, and dates", () => {
  const ms = 1798099200000;
  for (const [s, unit] of [["1798099200", "seconds"], ["1798099200000", "milliseconds"], ["1798099200000000", "microseconds"], ["1798099200000000000", "nanoseconds"], ["2026-12-24T08:00:00Z", "date"], ["2026-12-24T11:00:00+03:00", "date"]]) assert.deepEqual(T.parseTime(s), { ms, unit });
  assert.equal(T.parseTime("0").ms, 0);
  assert.equal(T.parseTime("-86400").ms, -86400000);
  for (const s of ["", "tomorrow", "2026-99-99"]) assert.equal(T.parseTime(s), null);
});

test("uuids: made and read back", () => {
  assert.equal(T.uuidInfo(T.uuid(4)).version, 4);
  const at = 1798099200123, id = T.uuid(7, at);
  assert.deepEqual(T.uuidInfo(id), { id, version: 7, ms: at });
  assert.ok(T.uuid(7, at) < T.uuid(7, at + 1));
  assert.equal(new Date(T.uuidInfo("C232AB00-9414-11EC-B3C8-9F6BDECED846").ms).toISOString(), "2022-02-22T19:22:22.000Z"); // RFC 9562's example
  assert.equal(T.uuidInfo("{00000000-0000-0000-0000-000000000000}").version, 0);
  assert.equal(T.uuidInfo("not-one"), null);
});

test("hashes match Node's", async () => {
  for (const s of ["", "abc", "x".repeat(55), "x".repeat(56), "x".repeat(64), "مرحبا".repeat(999)]) {
    const bytes = new Uint8Array(Buffer.from(s));
    for (const [name, hex] of await T.hashes(bytes)) assert.equal(hex, nodeCrypto.createHash(name.replace("-", "").toLowerCase()).update(bytes).digest("hex"), name);
  }
});

test("colours: each way of writing them, and contrast", () => {
  const orange = { hex: "#C2410C", rgb: "rgb(194 65 12)", hsl: "hsl(17 88% 40%)" };
  assert.deepEqual(T.colourText(T.parseColour("#c2410c")), orange);
  assert.equal(T.colourText(T.parseColour("rgb(194, 65, 12)")).hex, "#C2410C");
  assert.deepEqual(T.parseColour("fff"), { r: 255, g: 255, b: 255, a: 1 });
  assert.deepEqual(T.parseColour("hsl(120 100% 50%)"), { r: 0, g: 255, b: 0, a: 1 });
  assert.equal(T.colourText(T.parseColour("rgba(0,0,0,.5)")).hex, "#00000080");
  for (const s of ["", "#12345", "rgb(300 0 0)", "red-ish"]) assert.equal(T.parseColour(s), null);
  const c = s => T.parseColour(s);
  assert.equal(T.contrast(c("#000"), c("#fff")), 21);
  assert.equal(T.contrast(c("#777"), c("#fff")).toFixed(2), "4.48");
});

test("regex: matches with their groups, empty matches move on, and errors in plain words", () => {
  const r = run({ pattern: "(?<y>\\d{4})-(\\d\\d)", flags: "g", text: "2026-12 and 2027-01" });
  assert.deepEqual(r.matches.map(m => [m.at, m.end]), [[0, 7], [12, 19]]);
  assert.deepEqual(r.matches[0].groups, [["1", "2026"], ["2", "12"], ["y", "2026"]]);
  assert.equal(run({ pattern: "x*", flags: "g", text: "ab" }).matches.length, 3);
  assert.equal(run({ pattern: "", flags: "gu", text: "👋" }).matches.length, 2);
  assert.equal(run({ pattern: "a", flags: "", text: "aaa" }).matches.length, 1);
  assert.equal(run({ pattern: ".", flags: "g", text: "a".repeat(1500) }).more, true);
  assert.match(run({ pattern: "(", flags: "", text: "" }).error, /Unterminated group/);
});
