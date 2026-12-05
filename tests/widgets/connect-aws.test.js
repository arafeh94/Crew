// Tests for Connect's AWS request signing and calls. Run: node --test tests/widgets
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const A = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "connect", "aws.js"));

// AWS's published Signature Version 4 test suite ("get-vanilla" and "post-vanilla").
const example = {
  host: "example.amazonaws.com", region: "us-east-1", service: "service",
  accessKeyId: "AKIDEXAMPLE", secretAccessKey: "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY",
  date: new Date("2015-08-30T12:36:00Z"),
};

test("signs AWS's get-vanilla example", async () => {
  const h = await A.sign({ ...example, method: "GET" });
  assert.equal(h.authorization,
    "AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20150830/us-east-1/service/aws4_request, SignedHeaders=host;x-amz-date, " +
    "Signature=5fa00fa31553b73ebf1942676e86291e8372ff2a2260956d9b8aae1d763fbf31");
  assert.equal(h["x-amz-date"], "20150830T123600Z");
});

test("signs AWS's post-vanilla example", async () => {
  const h = await A.sign({ ...example, method: "POST" });
  assert.match(h.authorization, /Signature=5da7c1a2acd57cee7505fc6676e4e544621c30862966e37dddb68e92efbe5d6b$/);
});

test("a temporary login's session token is sent and signed", async () => {
  const h = await A.sign({ ...example, method: "GET", sessionToken: "tok" });
  assert.equal(h["x-amz-security-token"], "tok");
  assert.match(h.authorization, /SignedHeaders=host;x-amz-date;x-amz-security-token,/);
});

const login = { accessKeyId: "AKIA1", secretAccessKey: "s" };
const reply = (status, body, headers = {}) => async () => ({
  ok: status < 300, status, text: async () => JSON.stringify(body), headers: { get: n => headers[n.toLowerCase()] ?? null },
});

test("a CloudWatch call posts JSON to the region's endpoint with the action as target", async () => {
  let seen;
  const fetch = async (url, init) => { seen = { url, init }; return reply(200, { events: [] })(); };
  const r = await A.logs(login, "FilterLogEvents", { logGroupName: "/g" }, { region: "eu-central-1", fetch });
  assert.deepEqual(r, { events: [] });
  assert.equal(seen.url, "https://logs.eu-central-1.amazonaws.com/");
  assert.equal(seen.init.headers["x-amz-target"], "Logs_20140328.FilterLogEvents");
  assert.equal(seen.init.headers.host, undefined);
  assert.match(seen.init.headers.authorization, /^AWS4-HMAC-SHA256 Credential=AKIA1\/\d{8}\/eu-central-1\/logs\/aws4_request/);
  assert.equal(seen.init.body, '{"logGroupName":"/g"}');
});

test("AWS errors come back with their short type", async () => {
  const fetch = reply(400, { __type: "com.amazonaws.logs#AccessDeniedException", message: "no" });
  await assert.rejects(A.logs(login, "FilterLogEvents", {}, { region: "eu-central-1", fetch }),
    e => e.type === "AccessDeniedException" && e.message === "no" && e.status === 400);
  const header = reply(403, {}, { "x-amzn-errortype": "UnrecognizedClientException:http://internal" });
  await assert.rejects(A.logs(login, "FilterLogEvents", {}, { region: "eu-central-1", fetch: header }),
    e => e.type === "UnrecognizedClientException");
});

test("identity reads STS's JSON answer and its errors", async () => {
  let seen;
  const ok = async (url, init) => { seen = { url, init }; return reply(200, { GetCallerIdentityResponse: { GetCallerIdentityResult: { Account: "412654396288", Arn: "arn:aws:iam::412654396288:user/instructwin-uat-log-reader" } } })(); };
  const who = await A.identity(login, { region: "eu-central-1", fetch: ok });
  assert.deepEqual(who, { account: "412654396288", arn: "arn:aws:iam::412654396288:user/instructwin-uat-log-reader", login: "instructwin-uat-log-reader" });
  assert.equal(seen.url, "https://sts.eu-central-1.amazonaws.com/");
  assert.equal(seen.init.body, "Action=GetCallerIdentity&Version=2011-06-15");
  assert.equal(seen.init.headers.accept, "application/json");
  const bad = reply(403, { Error: { Code: "InvalidClientTokenId", Message: "The security token included in the request is invalid." } });
  await assert.rejects(A.identity(login, { region: "eu-central-1", fetch: bad }), e => e.type === "InvalidClientTokenId");
});

test("log groups are listed over every page; canRead says no on AccessDenied", async () => {
  const pages = [{ logGroups: [{ logGroupName: "/a" }], nextToken: "t" }, { logGroups: [{ logGroupName: "/b" }] }];
  const fetch = async () => reply(200, pages.shift())();
  assert.deepEqual(await A.logGroups(login, { region: "eu-central-1", fetch }), ["/a", "/b"]);
  const denied = reply(400, { __type: "AccessDeniedException", message: "no" });
  assert.equal(await A.canRead(login, "/a", { region: "eu-central-1", fetch: denied }), false);
  assert.equal(await A.canRead(login, "/a", { region: "eu-central-1", fetch: reply(200, { events: [] }) }), true);
  await assert.rejects(A.canRead(login, "/a", { region: "eu-central-1", fetch: reply(400, { __type: "ThrottlingException" }) }));
});

test("no connection is a NetworkError", async () => {
  const fetch = async () => { throw new TypeError("Failed to fetch"); };
  await assert.rejects(A.logs(login, "FilterLogEvents", {}, { region: "eu-central-1", fetch }), e => e.type === "NetworkError");
});

test("a call AWS never answers gives up as a Timeout", async () => {
  const hang = (url, init) => new Promise((_, no) => init.signal.addEventListener("abort", () => no(Object.assign(new Error("aborted"), { name: "AbortError" }))));
  await assert.rejects(A.logs(login, "FilterLogEvents", {}, { region: "eu-central-1", fetch: hang, timeoutMs: 20 }), e => e.type === "Timeout");
  const stop = new AbortController();
  const p = A.logs(login, "FilterLogEvents", {}, { region: "eu-central-1", fetch: hang, signal: stop.signal });
  stop.abort();
  await assert.rejects(p, e => e.type === "AbortError");
});
