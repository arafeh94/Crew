// The SQL package (HandlerGallery/sql): its suggestions, hovers and checks (complete.js), its table edits (grid.js) and
// its diagram's layout (uml.js). Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery", "sql");
const S = require(path.join(dir, "complete.js"));
const G = require(path.join(dir, "grid.js"));
const U = require(path.join(dir, "uml.js"));

const col = (name, type = "", key = false) => ({ name, type, key, nullable: !key });
const schema = {
  engine: "PostgreSql",
  tables: [
    { name: "users", schema: "public", columns: ["id", "email", "name"], detail: [col("id", "integer", true), col("email", "text"), col("name", "text")] },
    { name: "orders", schema: "public", columns: ["id", "user_id", "total"], detail: [col("id", "integer", true), col("user_id", "integer"), col("total", "numeric")] },
    { name: "order_items", schema: "public", columns: ["id", "order_id", "sku"] },
    { name: "audit", schema: "ops", columns: ["at", "what"] },
  ],
  keys: [
    { table: "orders", column: "user_id", refTable: "users", refColumn: "id" },
    { table: "order_items", column: "order_id", refTable: "orders", refColumn: "id" },
  ],
};
/** The suggestions where "|" is. */
const at = (sql, s = schema, engine = "PostgreSql") => S.suggest(sql.replace("|", ""), sql.indexOf("|"), s, engine);
const labels = (r) => r.items.map((i) => i.label);
const top = (r, n = 3) => labels(r).slice(0, n);

// ---------------------------------------------------------------- reading SQL

test("tokens: strings, quoted names, comments and $$ bodies are one token each", () => {
  const t = S.tokenize(`select 'a;b', "x y", -- c;\n $$ ; $$ from t /* ; */`, "postgresql");
  assert.deepEqual(t.map((x) => x.t), ["word", "string", "punct", "ident", "punct", "comment", "string", "word", "word", "comment"]);
  assert.equal(t[3].v, "x y");
  assert.deepEqual(S.tokenize("select `a`", "mysql").map((x) => x.t), ["word", "ident"]);
  assert.deepEqual(S.tokenize("select [a b]", "sqlserver").map((x) => x.v), ["select", "a b"]);
});

test("what the caret is in", () => {
  const place = (sql) => S.analyze(sql.replace("|", ""), sql.indexOf("|"), "postgresql").place.kind;
  assert.equal(place("SELECT * FROM |"), "table");
  assert.equal(place("select * from users u join |"), "join");
  assert.equal(place("select * from users u join orders o |"), "joined");
  assert.equal(place("select * from a join b on |"), "on");
  assert.equal(place("select u.| from users u"), "member");
  assert.equal(place("select * from a where |"), "expression");
  assert.equal(place("select * from a order by x |"), "orderNext");
  assert.equal(place("update t set |"), "set");
  assert.equal(place("insert into t (|"), "insertColumns");
  assert.equal(place("insert into t |"), "afterInsert");
  assert.equal(place("select cast(x as |"), "type");
  assert.equal(place("select 'it|"), "none");
  assert.equal(place("-- from |"), "none");
  assert.equal(place("|"), "start");
});

test("a short alias: initials, never an SQL word nor one used", () => {
  assert.equal(S.aliasFor("order_items", new Set()), "oi");
  assert.equal(S.aliasFor("orders", new Set(["o"])), "o2"); // "or" is an SQL word
  assert.notEqual(S.aliasFor("order_notes", new Set()), "on");
  assert.equal(S.aliasFor("UserRoles", new Set()), "ur");
});

// ---------------------------------------------------------------- suggestions

test("after FROM: the tables, with the views and WITH tables", () => {
  const r = at("SELECT * FROM |");
  for (const t of ["users", "orders", "order_items", "audit"]) assert.ok(labels(r).includes(t), t);
  assert.ok(r.opens, "a space after FROM opens the list");
  assert.ok(labels(at("WITH recent AS (SELECT 1) SELECT * FROM |")).includes("recent"));
});

test("after JOIN: whole joins from the foreign keys, both ways, aliased", () => {
  const r = at("SELECT * FROM orders o JOIN |");
  const joins = r.items.filter((i) => i.kind === "join").map((i) => i.insertText);
  assert.ok(joins.includes("users u ON u.id = o.user_id"), joins.join(" | "));
  assert.ok(joins.includes("order_items oi ON oi.order_id = o.id"), joins.join(" | "));
  assert.equal(r.items.find((i) => i.kind === "join").filterText.length > 0, true);
});

test("the screenshot's case: INNER JOIN after `user` offers the join to content, not the file's words", () => {
  const s2 = {
    tables: [{ name: "user", schema: "", columns: ["id", "name"] }, { name: "content", schema: "", columns: ["id", "user_id", "body"] }],
    keys: [{ table: "content", column: "user_id", refTable: "user", refColumn: "id" }],
  };
  const r = at("select * from user INNER JOIN |", s2, "MySql");
  assert.equal(r.items[0].kind, "join");
  assert.match(r.items[0].insertText, /^content c ON c\.user_id = user\.id$/i);
  // PostgreSQL reads a bare `user` as the current user: written quoted there.
  assert.match(at("select * from user INNER JOIN |", s2, "PostgreSql").items[0].insertText, /"user"\.id/);
});

test("joins guessed by name when the database has no foreign keys", () => {
  const plain = { tables: schema.tables, keys: [] };
  const r = at("select * from users u join |", plain);
  const j = r.items.find((i) => i.kind === "join");
  assert.equal(j.insertText, "orders o on o.user_id = u.id"); // the file writes lower case
  assert.equal(j.detail, "by name");
});

test("right after a joined table: the ON that links it, and USING", () => {
  const r = at("select * from users u join orders o |");
  assert.equal(r.items[0].insertText, "on o.user_id = u.id");
  assert.equal(at("select * from users u join orders o on |").items[0].label, "o.user_id = u.id");
});

test("after an alias's dot: that table's columns, typed and keyed", () => {
  const r = at("SELECT u.| FROM users u");
  assert.deepEqual(top(r, 3), ["id", "email", "name"]);
  assert.match(r.items[0].detail, /integer · PK/);
  assert.deepEqual(top(at("select x.| from (select id as k, name from users) x"), 2), ["k", "name"]);
  assert.deepEqual(top(at("with t as (select id, email from users) select t.| from t"), 2), ["id", "email"]);
  assert.deepEqual(top(at("select * from public.|"), 3), ["users", "orders", "order_items"]);
});

test("in SELECT: columns qualified only when two tables share a name; every column at once", () => {
  const r = at("select | from users u join orders o on o.user_id = u.id");
  assert.ok(labels(r).includes("u.id") && labels(r).includes("o.id"), "id is in both: qualified");
  assert.ok(labels(r).includes("email"), "email only in users: bare");
  assert.ok(r.items.some((i) => i.label === "u: every column" && i.insertText === "u.id, u.email, u.name"));
});

test("SELECT before FROM: a column of any table, and picking it writes its FROM", () => {
  const r = at("select em|");
  const email = r.items.find((i) => i.label === "users.email");
  assert.equal(email.insertText, "email");
  assert.deepEqual(email.edits, [{ from: 9, to: 9, text: "\nfrom users" }]);
});

test("GROUP BY offers the select's plain items together", () => {
  const r = at("select name, email, count(*) from users group by |");
  assert.equal(r.items.find((i) => i.kind === "snippet").insertText, "name, email");
});

test("INSERT: the columns but the generated key, then one value per column", () => {
  const r = at("insert into orders |");
  assert.equal(r.items[0].insertText, "(user_id, total) values (${1:user_id}, ${2:total})");
  assert.equal(at("insert into orders (|").items[0].insertText, "user_id, total");
  assert.deepEqual(top(at("insert into orders (user_id, |"), 2).includes("user_id"), false);
  assert.equal(at("insert into orders (total) values (|").items[0].insertText, "${1:total numeric}");
});

test("UPDATE … SET: the columns not set yet, each with its =", () => {
  const r = at("update orders set total = 1, |");
  assert.deepEqual(labels(r).filter((l) => /total|user_id/.test(l)), ["user_id"]);
  assert.equal(r.items.find((i) => i.label === "user_id").insertText, "user_id = ");
});

test("keywords in the file's own case; functions of the engine", () => {
  const lower = at("select * from users |");
  assert.ok(labels(lower).includes("where"));
  const upper = at("SELECT * FROM users |");
  assert.ok(labels(upper).includes("WHERE"));
  assert.ok(labels(at("select * from users where |", schema, "SqlServer")).includes("getdate"));
  assert.ok(!labels(at("select * from users where |", schema, "PostgreSql")).includes("getdate"));
});

test("tables a script makes itself count, with their keys", () => {
  const text = "create table team (id int primary key, name text);\ncreate table member (id int primary key, team_id int references team(id));\nselect * from member m join ";
  const r = S.suggest(text, text.length, null, "Sqlite");
  assert.equal(r.items[0].insertText, "team t on t.id = m.team_id");
});

test("a space opens the list only where it helps", () => {
  assert.equal(at("select * from |").opens, true);
  assert.equal(at("select * from users where name = |").opens, false);
  assert.equal(at("select * from users u join orders o on |").opens, true);
});

test("a very big file is read around the caret", () => {
  const filler = "-- x\n".repeat(40000);
  const text = filler + "select * from users u join |" + "\n" + filler;
  const r = S.suggest(text.replace("|", ""), text.indexOf("|"), schema, "PostgreSql");
  assert.equal(r.items[0].kind, "join");
  assert.equal(r.from, text.indexOf("|"));
});

test("no database and nothing made in the file: keywords only, no tables", () => {
  const r = at("select * from |", null);
  assert.equal(r.items.filter((i) => i.kind === "table").length, 0);
});

// ---------------------------------------------------------------- hover and checks

test("hover: a table's columns and links; a column's type", () => {
  const sql = "select u.email from users u";
  assert.match(S.hover(sql, sql.indexOf("users") + 1, schema, "PostgreSql").markdown, /\*\*users\*\*[\s\S]*`id` integer · \*\*PK\*\*[\s\S]*orders\.user_id → users\.id/);
  assert.equal(S.hover(sql, sql.indexOf("email") + 1, schema, "PostgreSql").markdown, "`users.email` text");
});

test("checks: an unknown table, a column its table hasn't; WITH tables and other schemas are fine", () => {
  const found = S.check("select u.nope from users u join missing m on 1 = 1; with x as (select 1) select * from x; select * from other.t", schema, "PostgreSql");
  assert.deepEqual(found.map((f) => f.message), ["Unknown table missing", "users has no column nope"]);
  assert.deepEqual(S.check("select * from missing", null, "PostgreSql"), [], "no database: no checks");
});

// ---------------------------------------------------------------- table edits

test("edits: changed cells, deleted rows and new rows become updates, deletes and inserts by key", () => {
  const g = G.create(["id", "name", "note"], [["1", "Ann", null], ["2", "Bo", "x"]], ["id"]);
  assert.ok(g.editable);
  g.set(0, 1, "Anne");
  g.set(0, 2, null); // was null: no change
  g.set(1, 2, "y");
  g.set(1, 2, "x"); // back: no change
  g.toggleDelete(1);
  const id = g.add();
  g.setNew(id, 1, "Cy");
  assert.equal(g.count(), 3);
  assert.deepEqual(g.list(), [
    { kind: "delete", key: { id: "2" }, values: {} },
    { kind: "update", key: { id: "1" }, values: { name: "Anne" } },
    { kind: "insert", key: {}, values: { name: "Cy" } },
  ]);
  assert.equal(g.value(0, 1), "Anne");
  assert.ok(g.isChanged(0, 1) && !g.isChanged(0, 2));
  g.clear();
  assert.equal(g.count(), 0);
});

test("edits: a table without a key takes no changes to its rows", () => {
  const g = G.create(["a"], [["1"]], []);
  assert.equal(g.editable, false);
  assert.equal(g.set(0, 0, "2"), false);
  assert.equal(g.toggleDelete(0), false);
});

test("a foreign key's link is a WHERE in the engine's quotes; a column's kind from its type", () => {
  assert.equal(G.whereEquals("PostgreSql", "user_id", "7"), `"user_id" = '7'`);
  assert.equal(G.whereEquals("MySql", "o'k", "it's"), "`o'k` = 'it''s'");
  assert.equal(G.whereEquals("SqlServer", "id", null), "[id] IS NULL");
  assert.deepEqual(["bigint", "numeric(10,2)", "boolean", "timestamptz", "jsonb", "varchar(20)"].map(G.kindOf), ["number", "number", "bool", "date", "json", "text"]);
});

// ---------------------------------------------------------------- the diagram

test("diagram: linked tables in columns, the most linked first; lines from column to column", () => {
  const d = U.layout(schema.tables, schema.keys, null);
  assert.equal(d.boxes.length, 4);
  assert.equal(d.edges.length, 2);
  const box = (n) => d.boxes.find((b) => b.name === n);
  assert.ok(box("orders").x < box("users").x && box("orders").x < box("order_items").x, "orders links both: it leads");
  assert.ok(box("audit").y >= Math.max(box("users").y + box("users").h, box("orders").y + box("orders").h), "a table with no links goes below");
  for (const a of d.boxes) for (const b of d.boxes) {
    if (a === b) continue;
    const apart = a.x + a.w <= b.x || b.x + b.w <= a.x || a.y + a.h <= b.y || b.y + b.h <= a.y;
    assert.ok(apart, `${a.name} and ${b.name} don't overlap`);
  }
  const line = U.route(d.boxes, d.edges[0]);
  assert.match(line.d, /^M[\d.-]+,[\d.-]+ C/);
  assert.equal(d.boxes[0].cols[0].key, true, "the key's column comes first");
});

test("diagram: only the filtered tables; a table that points at itself loops", () => {
  const d = U.layout(schema.tables, schema.keys, ["users", "orders"]);
  assert.deepEqual(d.boxes.map((b) => b.name).sort(), ["orders", "users"]);
  assert.equal(d.edges.length, 1);
  const self = U.layout([{ name: "node", columns: ["id", "parent_id"] }], [{ table: "node", column: "parent_id", refTable: "node", refColumn: "id" }]);
  const loop = U.route(self.boxes, self.edges[0]);
  assert.equal(loop.a.x, self.boxes[0].x + self.boxes[0].w);
});

test("diagram: fit never zooms past 100%, zoom keeps the point under the pointer", () => {
  assert.equal(U.fit(100, 100, 1000, 800).scale, 1);
  assert.ok(U.fit(4000, 2000, 1000, 800).scale < 0.25);
  const v = U.zoomAt({ scale: 1, x: 0, y: 0 }, 2, 100, 50);
  assert.deepEqual(v, { scale: 2, x: -100, y: -50 });
});

test("in Crew's code page the engine hands itself over by its own URL", () => {
  const vm = require("node:vm");
  const src = require("node:fs").readFileSync(path.join(dir, "complete.js"), "utf8");
  const got = [];
  const url = "https://handlers.crew/sql/complete.js?v=1.1";
  const page = { document: { currentScript: { src: url } }, crewCompletion: (u, api) => got.push([u, api]) };
  page.window = page;
  vm.runInNewContext(src, page);
  assert.equal(got.length, 1);
  assert.equal(got[0][0], url);
  assert.equal(typeof got[0][1].suggest, "function");
});

test("keywords, tables and joins take the space after them; columns in a select list don't", () => {
  const at = (t) => { const i = t.indexOf("|"); return S.suggest(t.replace("|", ""), i, schema, "postgresql").items; };
  assert.ok(at("select * fr|").find((x) => /^from$/i.test(x.label)).space);
  assert.ok(at("select * from |").every((x) => x.kind !== "table" || x.space));
  assert.ok(!at("select | from users").some((x) => x.kind === "column" && x.space));
});

test("what the grammar allows next comes first, the common word before the rare one", () => {
  const top = (t, eng = "mysql") => {
    const i = t.indexOf("|");
    const r = S.suggest(t.replace("|", ""), i, schema, eng);
    const typed = r.typed.toLowerCase();
    return r.items.filter((x) => (x.filterText || x.label).toLowerCase().startsWith(typed))
      .sort((a, b) => a.group - b.group || (a.distance ?? 1e9) - (b.distance ?? 1e9))[0]?.label.toLowerCase();
  };
  assert.equal(top("update users set name = 1 wh|"), "where");
  assert.equal(top("select * from users w|"), "where");
  assert.equal(top("select * from users inn|"), "inner join");
  assert.equal(top("select * from users inner j|"), "join");
  assert.equal(top("select * from users group b|"), "by");
  assert.equal(top("select count(*) from orders group by user_id h|"), "having");
  assert.equal(top("insert into users (name) v|"), "values");
  assert.equal(top("select * from users where id in (s|"), "select");
  assert.equal(top("select * from users union all s|"), "select");
  assert.equal(top("select case when id > 1 th|"), "then");
  assert.equal(top("delete f|"), "from");
  assert.equal(top("upda|"), "update");
  // WHEN only inside a CASE.
  assert.ok(!S.suggest("update users set name = 1 w", 27, schema, "mysql").items.some((x) => /^when$/i.test(x.label)));
});

test("format lays SQL out by clause and changes nothing but whitespace and keyword case", () => {
  assert.equal(S.format("select id, name, email, total from users u join orders o on o.user_id = u.id where u.id > 1 and o.total between 1 and 9 order by u.id;", "postgresql"),
    "select\n    id,\n    name,\n    email,\n    total\nfrom users u\njoin orders o on o.user_id = u.id\nwhere u.id > 1\n  and o.total between 1 and 9\norder by u.id;\n");
  assert.equal(S.format("delete from orders where user_id in (select id from users);", "mysql"),
    "delete from orders\nwhere user_id in (\n    select id\n    from users\n);\n");
  assert.equal(S.format("CREATE TABLE t (id INT PRIMARY KEY, name TEXT);"), "CREATE TABLE t (\n    id INT PRIMARY KEY,\n    name TEXT\n);\n");
  // Two statements, a comment kept on its line; a function body left as written.
  assert.equal(S.format("select 1; -- one\nselect 2;"), "select 1; -- one\n\nselect 2;\n");
  const body = "create function f() returns int as $$ begin return 1; end $$ language plpgsql;";
  assert.ok(S.format(body, "postgresql").includes("$$ begin return 1;"));
});

// ---------------------------------------------------------------- the table list's menu (tables.js)

const TB = require(path.join(dir, "tables.js"));

test("tables: a click picks one, Ctrl adds or takes away, Shift picks the run from the last click", () => {
  const order = ["a", "b", "c", "d", "e"];
  let p = TB.pick(null, "b", {}, order);
  assert.deepEqual([...p.keys], ["b"]);
  p = TB.pick(p, "d", { ctrl: true }, order);
  assert.deepEqual([...p.keys].sort(), ["b", "d"]);
  p = TB.pick(p, "b", { ctrl: true }, order);
  assert.deepEqual([...p.keys], ["d"]);
  // Shift runs from the last row clicked, as Explorer does: b, taken away just now.
  p = TB.pick(p, "a", { shift: true }, order);
  assert.deepEqual([...p.keys], ["a", "b"]);
  assert.equal(p.anchor, "b");
  assert.deepEqual([...TB.pick(TB.pick(null, "b", {}, order), "d", { shift: true }, order).keys], ["b", "c", "d"]);
  p = TB.pick(TB.pick(null, "a", {}, order), "e", { ctrl: true }, order);
  assert.deepEqual([...TB.pick(p, "c", { ctrl: true, shift: true }, order).keys].sort(), ["a", "c", "d", "e"]);
});

test("tables: a copy's name is free, quoted names and a first SELECT are written for the engine", () => {
  assert.equal(TB.freeName(["users", "users_copy", "Users_Copy_2"], "users"), "users_copy_3");
  assert.equal(TB.selectSql("MySql", { schema: "shop", name: "course group" }), "SELECT * FROM `course group` LIMIT 100;");
  assert.equal(TB.selectSql("SqlServer", { schema: "dbo", name: "Users" }), "SELECT TOP 100 * FROM dbo.[Users];");
  assert.equal(TB.selectSql("PostgreSql", { schema: "public", name: "users" }), "SELECT * FROM users LIMIT 100;");
  assert.equal(TB.selectSql("PostgreSql", { schema: "ops", name: "audit" }), "SELECT * FROM ops.audit LIMIT 100;");
});

test("tables: the menu turns off changes on a read-only database and copies of views; several drop the one-table items", () => {
  const ids = (items, on) => items.filter((i) => i !== "-" && (on === undefined || !i.disabled === on)).map((i) => i.id);
  const t = { name: "users" }, v = { name: "adults", view: true };
  assert.deepEqual(ids(TB.menu([t], {})), ["data", "structure", "copyName", "copySelect", "export", "duplicate", "duplicate-empty", "rename", "truncate", "drop"]);
  assert.deepEqual(ids(TB.menu([t], { readOnly: true }), false), ["duplicate", "duplicate-empty", "rename", "truncate", "drop"]);
  assert.deepEqual(ids(TB.menu([t, v], {}), false), ["duplicate", "duplicate-empty", "truncate"]);
  assert.deepEqual(ids(TB.menu([t, v], {})).includes("rename"), false);
  assert.equal(TB.menu([t, v], {}).find((i) => i.id === "copyName").label, "Copy names");
});

test("tables: truncate and drop always confirm, every change confirms on Prod, the toast says what happened", () => {
  const two = [{ name: "a" }, { name: "b" }];
  assert.equal(TB.confirmOf("drop", two, {}).text, "Drop 2 tables? It can't be undone.");
  assert.equal(TB.confirmOf("truncate", [{ name: "users" }], {}).button, "Truncate");
  assert.equal(TB.confirmOf("duplicate", two, {}), null);
  assert.equal(TB.confirmOf("duplicate", two, { prod: true, name: "RDS" }).note, "Runs on Prod · RDS");
  assert.equal(TB.confirmOf("rename", [{ name: "a" }], { prod: true, name: "RDS" }).button, "Rename");
  assert.deepEqual(TB.summary("drop", two, { done: 2, failed: [] }), { text: "Dropped 2 tables.", error: false });
  assert.deepEqual(TB.summary("rename", [{ name: "a", to: "b" }], { done: 1, failed: [] }), { text: "Renamed to b.", error: false });
  assert.deepEqual(TB.summary("truncate", two, { done: 1, failed: [{ table: "b", error: "held by a key" }] }),
    { text: "Emptied 1 table; 1 failed. b: held by a key", error: true });
});
