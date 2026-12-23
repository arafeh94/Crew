// The Postman viewer's logic (HandlerGallery/postman/postman.js): reading a collection, variables in Postman's order,
// auth passed down, bodies, the pm scripts, editing written back as the file was, cURL and a whole send.
// Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const P = require(path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery", "postman", "postman.js"));

const COLLECTION = {
  info: { name: "Shop", schema: "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
  auth: { type: "bearer", bearer: [{ key: "token", value: "{{token}}", type: "string" }] },
  variable: [{ key: "baseUrl", value: "https://api.example.com" }, { key: "off", value: "x", disabled: true }],
  event: [{ listen: "prerequest", script: { exec: ["pm.variables.set('stamp', 'S1');"] } }],
  item: [
    {
      name: "Users",
      auth: { type: "apikey", apikey: [{ key: "key", value: "X-Key" }, { key: "value", value: "k-1" }, { key: "in", value: "header" }] },
      item: [
        {
          name: "Get user",
          request: {
            method: "get",
            header: [{ key: "Accept", value: "application/json" }, { key: "X-Off", value: "1", disabled: true }],
            url: { raw: "{{baseUrl}}/users/:id?page=2&skip=1", host: ["{{baseUrl}}"], path: ["users", ":id"],
              query: [{ key: "page", value: "2" }, { key: "skip", value: "1", disabled: true }], variable: [{ key: "id", value: "42" }] },
          },
          event: [{ listen: "test", script: { exec: ["pm.test('ok', () => pm.response.to.have.status(200));",
            "pm.test('name', () => pm.expect(pm.response.json().name).to.eql('Ann'));",
            "pm.environment.set('userId', pm.response.json().id);"] } }],
        },
        { name: "Open", request: { method: "GET", url: "{{baseUrl}}/open", auth: { type: "noauth" } } },
      ],
    },
    {
      name: "Create order",
      request: { method: "POST", url: "{{baseUrl}}/orders", body: { mode: "raw", raw: "{\"at\":\"{{stamp}}\"}", options: { raw: { language: "json" } } } },
    },
  ],
};

const read = () => P.parse(JSON.stringify(COLLECTION, null, 2));

test("a collection's tree, with ids that are their place", () => {
  const c = read();
  assert.equal(c.name, "Shop");
  assert.deepEqual(c.items.map((i) => [i.id, i.name, !!i.folder]), [["0", "Users", true], ["1", "Create order", false]]);
  assert.deepEqual(P.requests(c.items).map((i) => i.id), ["0/0", "0/1", "1"]);
  assert.equal(c.variables.get("baseUrl"), "https://api.example.com");
  assert.equal(c.variables.has("off"), false);
  assert.throws(() => P.parse("{\"values\":[]}"), /environment/);
  assert.throws(() => P.parse("{\"requests\":[]}"), /v1/);
  assert.throws(() => P.parse("nope"), /isn't JSON/);
});

test("variables: nearest scope first, dynamic ones, the names nobody has", () => {
  const s = P.scopes({ environment: new Map([["host", "env.local"], ["a", "{{b}}"]]), collection: new Map([["host", "coll"], ["b", "deep"]]) });
  assert.equal(P.resolve("{{host}}/{{a}}", s), "env.local/deep");
  const missing = [];
  assert.equal(P.resolve("{{nope}}", s, missing), "{{nope}}");
  assert.deepEqual(missing, ["nope"]);
  assert.match(P.resolve("{{$guid}}", s), /^[0-9a-f-]{36}$/);
  assert.deepEqual(P.usedNames("{{a}} {{ b }} {{$guid}} {{a}}"), ["a", "b"]);
});

test("a request built: path variables, disabled parts left out, auth from the folder, noauth stops it", () => {
  const c = read();
  const s = P.scopes({ collection: c.variables, environment: new Map([["token", "T"]]) });
  const [get, open, order] = P.requests(c.items);
  const b = P.build(get, c, s);
  assert.equal(b.method, "GET");
  assert.equal(b.url, "https://api.example.com/users/42?page=2");
  assert.deepEqual(b.headers, [{ key: "Accept", value: "application/json" }, { key: "X-Key", value: "k-1" }]);
  assert.deepEqual(P.build(open, c, s).headers, []);
  const o = P.build(order, c, s);
  assert.deepEqual(o.headers, [{ key: "Authorization", value: "Bearer T" }, { key: "Content-Type", value: "application/json" }]);
  assert.deepEqual(o.missing, ["stamp"]); // set by the pre-request script, not here
});

test("bodies: urlencoded, form data and GraphQL", () => {
  const c = P.parse(JSON.stringify({ info: { name: "B" }, item: [
    { name: "u", request: { method: "POST", url: "http://h/x", body: { mode: "urlencoded", urlencoded: [{ key: "a b", value: "1&2" }, { key: "z", value: "0", disabled: true }] } } },
    { name: "f", request: { method: "POST", url: "http://h/x", body: { mode: "formdata", formdata: [{ key: "n", value: "v" }, { key: "file", type: "file", src: "a.png" }] } } },
    { name: "g", request: { method: "POST", url: "http://h/x", body: { mode: "graphql", graphql: { query: "{ me { id } }", variables: "{\"a\":1}" } } } },
  ] }));
  const s = P.scopes({});
  const [u, f, g] = P.requests(c.items).map((i) => P.build(i, c, s));
  assert.equal(u.body, "a%20b=1%262");
  assert.match(f.body, /name="n"\r\n\r\nv\r\n/);
  assert.match(f.headers[0].value, /^multipart\/form-data; boundary=/);
  assert.equal(f.warnings.length, 1);
  assert.deepEqual(JSON.parse(g.body), { query: "{ me { id } }", variables: { a: 1 } });
});

test("pm scripts: tests, expect, variables, legacy tests[], a thrown error kept", () => {
  const s = P.scopes({});
  const response = { status: 201, reason: "Created", headers: [{ key: "Content-Type", value: "application/json" }], text: "{\"id\":7,\"tags\":[\"a\"]}", ms: 12, size: 21 };
  const o = P.run(`
    pm.test("created", () => pm.response.to.have.status(201));
    pm.test("is json", () => pm.expect(pm.response.headers.get("content-type")).to.include("json"));
    pm.test("tags", () => { pm.expect(pm.response.json().tags).to.be.an("array").that.includes("a"); });
    pm.test("fails", () => pm.expect(pm.response.json().id).to.equal(8));
    pm.test("not", () => pm.expect(1).to.not.equal(2));
    pm.collectionVariables.set("id", pm.response.json().id);
    tests["legacy"] = responseCode.code === 201;
    console.log("done", { id: 7 });
    throw new Error("stop");
  `, { s, event: "test", response });
  assert.deepEqual(o.tests.map((t) => [t.name, t.ok]), [["created", true], ["is json", true], ["tags", true], ["fails", false], ["not", true], ["legacy", true]]);
  assert.match(o.tests[3].error, /expected 7 to equal 8/);
  assert.equal(s.collection.get("id"), "7");
  assert.deepEqual(o.logs, ["done {\"id\":7}"]);
  assert.equal(o.error, "stop");
});

test("editing: the URL typed becomes Postman's URL object; the file keeps its indent and line ends", () => {
  const u = P.urlObject("{{baseUrl}}:8080/users/:id?page=3", { query: [{ key: "skip", value: "1", disabled: true }], variable: [{ key: "id", value: "42" }] });
  assert.deepEqual(u, { raw: "{{baseUrl}}:8080/users/:id?page=3", port: "8080", host: ["{{baseUrl}}"], path: ["users", ":id"],
    query: [{ key: "page", value: "3" }, { key: "skip", value: "1", disabled: true }], variable: [{ key: "id", value: "42" }] });
  assert.deepEqual(P.queryOf(u), [{ key: "page", value: "3", disabled: false }, { key: "skip", value: "1", disabled: true }]);
  const w = P.withQuery(u, [{ key: "page", value: "4" }, { key: "q", value: "" }, { key: "skip", value: "1", disabled: true }]);
  assert.equal(w.raw, "{{baseUrl}}:8080/users/:id?page=4&q");

  const text = JSON.stringify(COLLECTION, null, "\t").replace(/\n/g, "\r\n") + "\r\n";
  const c = P.parse(text);
  P.requests(c.items)[0].request.method = "PUT";
  const out = P.serialize(c, text);
  assert.ok(out.includes('\r\n\t"info"'));
  assert.equal(JSON.parse(out).item[0].item[0].request.method, "PUT");
  assert.ok(out.endsWith("}\r\n"));
  assert.equal(P.serialize(P.parse(JSON.stringify(COLLECTION)), JSON.stringify(COLLECTION, null, 2)), JSON.stringify(COLLECTION, null, 2)); // no line end added
  assert.equal(P.indentOf(JSON.stringify({ a: 1 }, null, 4)), 4);
});

test("cURL of a built request", () => {
  const b = { method: "POST", url: "https://h/x?a=1", headers: [{ key: "Content-Type", value: "application/json" }], body: "{\"it's\":1}" };
  assert.equal(P.curl(b), "curl --location --request POST 'https://h/x?a=1' \\\n  --header 'Content-Type: application/json' \\\n  --data-raw '{\"it'\\''s\":1}'");
  assert.equal(P.curl({ method: "GET", url: "http://h", headers: [] }), "curl --location 'http://h'");
});

test("a whole send: the pre-request script's variable is used, the tests run, what they set is kept", async () => {
  const c = read();
  const s = P.scopes({ collection: new Map(c.variables), environment: new Map([["token", "T"]]) });
  const order = P.requests(c.items)[2];
  let sent;
  const r = await P.execute(order, c, s, async (b) => { sent = b; return { status: 200, reason: "OK", headers: [], text: "{}", ms: 3, size: 2 }; });
  assert.equal(sent.body, "{\"at\":\"S1\"}");
  assert.deepEqual(r.errors, []);

  const get = P.requests(c.items)[0];
  const g = await P.execute(get, c, s, async () => ({ status: 200, reason: "OK", headers: [], text: "{\"id\":42,\"name\":\"Ann\"}", ms: 3, size: 20 }));
  assert.deepEqual(g.tests.map((t) => t.ok), [true, true]);
  assert.equal(s.environment.get("userId"), "42");

  const failed = await P.execute(get, c, s, async () => { throw new Error("No answer in 30 s."); });
  assert.deepEqual(failed.errors, ["No answer in 30 s."]);
  assert.equal(failed.response, null);
});

test("environments, response kinds, sizes and times", () => {
  const e = P.environment(JSON.stringify({ name: "Dev", values: [{ key: "a", value: "1", enabled: true }, { key: "b", value: "2", enabled: false }] }), "api/dev.postman_environment.json");
  assert.equal(e.name, "Dev");
  assert.deepEqual([...e.values], [["a", "1"]]);
  assert.equal(P.environment("{}", "x"), null);
  assert.equal(P.kindOf("application/json; charset=utf-8"), "json");
  assert.equal(P.kindOf("image/png"), "image");
  assert.equal(P.kindOf("", new TextEncoder().encode("[1,2]")), "json");
  assert.equal(P.kindOf("application/octet-stream", new Uint8Array([0, 1, 2])), "binary");
  assert.equal(P.size(1536), "1.5 KB");
  assert.equal(P.time(1234), "1.23 s");
});

test("the tree's edits: rename, duplicate, move, sort and delete, by place", () => {
  const doc = {
    info: { name: "API" },
    item: [
      { name: "Auth", id: "f1", item: [{ name: "Log in", id: "r1", request: { method: "POST", url: "{{baseUrl}}/login" } }] },
      { name: "Users", item: [{ name: "b list", request: { method: "GET", url: "/u" } }, { name: "a get", request: { method: "GET", url: "/u/1" } }] },
      { name: "Health", request: { method: "GET", url: "/health" } },
    ],
  };
  P.rename(doc, "", "API v2");
  P.rename(doc, "0/0", "Sign in");
  assert.equal(doc.info.name, "API v2");
  assert.equal(doc.item[0].item[0].name, "Sign in");

  const copy = P.duplicate(doc, "0");
  assert.equal(copy, "1");
  assert.equal(doc.item[1].name, "Auth Copy");
  assert.equal(doc.item[1].id, undefined); // a new item to Postman: its ids go
  assert.equal(doc.item[1].item[0].id, undefined);
  assert.equal(doc.item[0].id, "f1"); // the original keeps them
  doc.item[1].item[0].name = "changed";
  assert.equal(doc.item[0].item[0].name, "Sign in"); // a copy, not the same object

  assert.equal(P.duplicate(doc, "0/0"), "0/1");
  assert.equal(doc.item[0].item[1].name, "Sign in Copy");

  const health = doc.item[3];
  assert.equal(P.move(doc, "3", "2"), "2/2"); // Health into Users
  assert.equal(doc.item[2].item[2], health);
  assert.throws(() => P.move(doc, "2", "2"), /itself/);
  assert.throws(() => P.move(doc, "0", "0/1"), /itself/);
  assert.equal(P.move(doc, "2/2", ""), "3"); // back to the top

  P.sortItems(doc, "2", false);
  assert.deepEqual(doc.item[2].item.map((x) => x.name), ["a get", "b list"]);
  P.sortItems(doc, "", true);
  assert.deepEqual(doc.item.map((x) => x.name), ["Users", "Health", "Auth Copy", "Auth"]);

  assert.equal(P.removeItem(doc, "1"), health);
  assert.equal(P.idOf(doc, doc.item[2].item[1]), "2/1");
  assert.equal(P.idOf(doc, health), null);
  assert.deepEqual(P.foldersFor(doc, "2").map((f) => [f.id, f.depth]), [["", 0], ["0", 1], ["1", 1]]); // not into itself
  assert.deepEqual(P.placeOf("2/1"), { parent: "2", index: 1 });
  assert.deepEqual(P.placeOf("3"), { parent: "", index: 3 });
});

test("a variable's source is the first scope that has it; a typed one goes into the collection", () => {
  const s = P.scopes({ environment: new Map([["baseUrl", "https://dev"]]), collection: new Map([["baseUrl", "https://c"], ["accessKey", "k"]]), globals: new Map([["g", "1"]]) });
  assert.equal(P.sourceOf(s, "baseUrl"), "environment");
  assert.equal(P.sourceOf(s, "accessKey"), "collection");
  assert.equal(P.sourceOf(s, "g"), "globals");
  assert.equal(P.sourceOf(s, "$guid"), "dynamic");
  assert.equal(P.sourceOf(s, "nope"), null);
  s.local.set("accessKey", "from a script");
  assert.equal(P.sourceOf(s, "accessKey"), "local");

  const doc = { info: { name: "x" }, item: [], variable: [{ key: "accessKey", value: "old" }] };
  P.setCollectionVar(doc, "accessKey", "new");
  P.setCollectionVar(doc, "accessCode", "c");
  assert.deepEqual(doc.variable, [{ key: "accessKey", value: "new" }, { key: "accessCode", value: "c" }]);
  const bare = { info: { name: "x" }, item: [] };
  P.setCollectionVar(bare, "a", "1");
  assert.deepEqual(bare.variable, [{ key: "a", value: "1" }]);
});
