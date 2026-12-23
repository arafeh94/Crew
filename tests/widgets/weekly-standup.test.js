// Tests for Weekly Standup's logic and slide layout. Run: node --test tests/widgets/weekly-standup.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "weekly-standup");
const W = require(path.join(dir, "week.js"));
const L = require(path.join(dir, "layout.js"));
const R = require(path.join(dir, "render.js"));
const P = require(path.join(dir, "palettes.js"));

const at = (y, mo, d, h = 0, mi = 0) => new Date(y, mo - 1, d, h, mi).getTime();
const issue = (key, f = {}) => ({
  key,
  fields: {
    summary: f.summary || `Summary of ${key}`,
    status: { name: f.status || "In Progress", statusCategory: { key: f.cat || "indeterminate" } },
    issuetype: { name: f.type || "Task" }, priority: { name: f.priority || "Medium" },
    issuelinks: f.links || [], parent: f.parent || null, customfield_flag: f.flagged ? [{ value: "Impediment" }] : null,
  },
});
const META = { blocked: ["Blocked"], critical: ["Highest"], flagged: "customfield_flag" };

// ---- the meeting week

test("the meeting is the next one; a meeting under way still counts; the week is the 7 days before it", () => {
  // Tue 22 Dec 2026 is a Tuesday; meeting on Mondays at 10:00
  const w = W.meeting(at(2026, 12, 22, 12), 1, "10:00");
  assert.equal(w.key, "2026-12-28");
  assert.equal(w.from, at(2026, 12, 21, 10));
  assert.equal(w.prevFrom, at(2026, 12, 14, 10));
  // Monday 11:30, the 10:00 meeting is still this one (3 h grace), at 14:00 it's next week's
  assert.equal(W.meeting(at(2026, 12, 21, 11, 30), 1, "10:00").key, "2026-12-21");
  assert.equal(W.meeting(at(2026, 12, 21, 14), 1, "10:00").key, "2026-12-28");
  // a bad time falls back to 10:00
  assert.equal(W.meeting(at(2026, 12, 22, 12), 1, "noon").at, at(2026, 12, 28, 10));
});

test("dates read the way the slides show them", () => {
  assert.equal(W.range(at(2026, 12, 15), at(2026, 12, 22)), "15 – 22 Dec");
  assert.equal(W.range(at(2026, 12, 29), at(2027, 1, 5)), "29 Dec – 5 Jan");
  assert.equal(W.dayLabel(at(2026, 12, 22), true), "Tue 22 Dec 2026");
  assert.equal(W.shortDate("2026-12-29"), "29 Dec");
  assert.equal(W.shortDate("2026-12-22", at(2026, 12, 22, 9)), "Today");
  assert.equal(W.ago(at(2026, 12, 22, 9, 59, ) + 30e3, at(2026, 12, 22, 10)), "now");
  assert.equal(W.ago(at(2026, 12, 22, 8, 5), at(2026, 12, 22, 10)), "08:05");
  assert.equal(W.ago(at(2026, 12, 19, 18, 40), at(2026, 12, 22, 10)), "Sat 18:40");
  assert.equal(W.ago(0, 1), "—");
});

// ---- Jira

test("the queries name the person and the week, quoted", () => {
  const w = W.meeting(at(2026, 12, 22, 12), 1, "10:00");
  const q = W.queries('5b10:a"c', w, at(2026, 12, 22, 12));
  assert.match(q.delivered, /assignee = "5b10:a\\"c" AND statusCategory = Done AND statusCategoryChangedDate >= "2026\/12\/21 10:00"/);
  assert.match(q.lastWeek, /statusCategoryChangedDate >= "2026\/12\/14 10:00" AND statusCategoryChangedDate < "2026\/12\/21 10:00"/);
  assert.match(q.bugs, /^reporter = .* AND issuetype = Bug AND created >= "2026\/12\/21 10:00"$/);
  assert.match(q.touched, /updatedBy\("5b10:a\\"c", "2026\/12\/21 10:00"\)/);
  assert.equal(W.fields(null), "summary,status,issuetype,priority,issuelinks,parent");
});

test("Jira's lists tell which statuses block, which priorities are critical, and the Flagged field", () => {
  const m = W.meta(
    [{ name: "Blocked" }, { name: "On Hold" }, { name: "In Progress" }, { name: "Blocked" }],
    [{ name: "Highest" }, { name: "Medium" }, { name: "Critical" }],
    [{ id: "summary", name: "Summary" }, { id: "customfield_10021", name: "Flagged" }]);
  assert.deepEqual(m, { blocked: ["Blocked", "On Hold"], critical: ["Highest", "Critical"], flagged: "customfield_10021" });
  assert.deepEqual(W.meta(null, undefined, "x"), { blocked: [], critical: [], flagged: null });
});

test("a week from Jira: in review counts as done, blocked issues leave Next, each issue shows once", () => {
  const blockedBy = [{ type: { inward: "is blocked by" }, inwardIssue: { key: "X-9", fields: { status: { statusCategory: { key: "new" } } } } }];
  const doneBlocker = [{ type: { inward: "is blocked by" }, inwardIssue: { key: "X-8", fields: { status: { statusCategory: { key: "done" } } } } }];
  const wk = W.week({
    delivered: [issue("A-1", { cat: "done", status: "Done" }), issue("A-2", { cat: "done", status: "Done" })],
    lastWeek: [issue("Z-1"), issue("Z-2"), issue("Z-3")],
    open: [
      issue("A-3"), issue("A-4", { status: "In Review" }), issue("A-5", { links: blockedBy }),
      issue("A-6", { flagged: true }), issue("A-7", { status: "Blocked" }), issue("A-8", { links: doneBlocker }),
      issue("A-9", { type: "Bug", priority: "Highest", cat: "new", status: "To Do" }),
    ],
    sprint: [issue("A-9", { cat: "new", status: "To Do" }), issue("A-3")],
    bugs: [issue("B-1")],
    touched: [issue("A-1"), issue("C-1")],
  }, META);
  assert.deepEqual(wk.tiles, { delivered: 2, lastWeek: 3, inProgress: 6, bugs: 1, critical: 1 });
  assert.deepEqual(wk.groups.done.map(i => i.key), ["A-1", "A-2", "A-4"]);
  assert.deepEqual(wk.groups.block.map(i => i.key), ["A-5", "A-6", "A-7"]);
  assert.deepEqual(wk.groups.next.map(i => i.key), ["A-3", "A-8", "A-9"]);
  assert.deepEqual(wk.groups.also.map(i => i.key), ["C-1"]);
  assert.deepEqual(wk.groups.block[0].blockedBy, ["X-9"]);
});

// ---- the slide

test("a slide read back from Jira is cleaned: bad bullets, keys, people and dates dropped", () => {
  const s = W.clean({
    accountId: "a1", name: "Aya", status: "Whatever", ready: "yes", editedAt: 5, tiles: { delivered: -3, bugs: 2.6, lastWeek: "x" },
    done: [{ text: "  Shipped   it ", keys: ["A-1", "bad key", 3, "1301"] }, { text: "" }, null, "x"],
    block: [{ text: "Waits", needs: [{ accountId: "b", name: "Bo" }, { name: "no id" }], owner: { accountId: "a1" }, by: "29 Dec" }],
    off: ["A-2", "nope"],
  });
  assert.equal(s.status, null);
  assert.equal(s.ready, false);
  assert.deepEqual(s.tiles, { delivered: 0, lastWeek: null, inProgress: 0, bugs: 3, critical: 0 });
  assert.deepEqual(s.done, [{ text: "Shipped it", keys: ["A-1", "1301"] }]);
  assert.deepEqual(s.block, [{ text: "Waits", keys: [], needs: [{ accountId: "b", name: "Bo" }], owner: { accountId: "a1", name: "Someone" } }]);
  assert.deepEqual(s.off, ["A-2"]);
  assert.deepEqual(s.next, []);
});

test("the status is the person's choice, else At risk when blocked or a critical bug is open", () => {
  assert.equal(W.status(W.clean({})), "On track");
  assert.equal(W.status(W.clean({ block: [{ text: "x" }] })), "At risk");
  assert.equal(W.status(W.clean({ tiles: { critical: 1 } })), "At risk");
  assert.equal(W.status(W.clean({ status: "On track", tiles: { critical: 1 } })), "On track");
});

test("ticks: unticking drops the issue's bullet or just its key; ticking adds it back once", () => {
  let s = W.clean({ done: [{ text: "Both", keys: ["A-1", "A-2"] }, { text: "Alone", keys: ["A-3"] }] });
  s = W.tick(s, "done", { key: "A-3", summary: "Alone" }, false);
  assert.deepEqual(s.done.map(b => b.text), ["Both"]);
  assert.deepEqual(s.off, ["A-3"]);
  s = W.tick(s, "done", { key: "A-1" }, false);
  assert.deepEqual(s.done, [{ text: "Both", keys: ["A-2"] }]);
  s = W.tick(s, "next", { key: "A-3", summary: "Alone again" }, true);
  assert.deepEqual(s.next, [{ text: "Alone again", keys: ["A-3"] }]);
  assert.deepEqual(s.off, ["A-1"]);
  s = W.tick(s, "next", { key: "A-2", summary: "dup" }, true);
  assert.equal(s.next.length, 1, "A-2 is already on the slide");
  assert.equal(W.onSlide(s, "A-2"), true);
  assert.equal(W.onSlide(s, "A-1"), false);
});

test("moving a bullet within a card and to another card", () => {
  const s = W.clean({ done: [{ text: "a" }, { text: "b" }, { text: "c" }], next: [{ text: "x" }] });
  assert.deepEqual(W.move(s, { section: "done", index: 0 }, { section: "done", index: 2 }).done.map(b => b.text), ["b", "c", "a"]);
  const t = W.move(s, { section: "done", index: 1 }, { section: "next", index: 0 });
  assert.deepEqual([t.done.map(b => b.text), t.next.map(b => b.text)], [["a", "c"], ["b", "x"]]);
  assert.deepEqual(W.move(s, { section: "next", index: 5 }, { section: "done", index: 0 }).done.length, 3, "no such bullet: nothing moves");
});

test("a draft from Jira alone puts one bullet per issue and makes the person own their blockers", () => {
  const wk = W.week({ delivered: [issue("A-1", { cat: "done" })], open: [issue("A-2"), issue("A-3", { status: "Blocked" })] }, META);
  const s = W.draft({ accountId: "me", name: "Tarek", role: "Dev" }, wk);
  assert.deepEqual(s.done, [{ text: "Summary of A-1", keys: ["A-1"] }]);
  assert.deepEqual(s.next, [{ text: "Summary of A-2", keys: ["A-2"] }]);
  assert.deepEqual(s.block[0].owner, { accountId: "me", name: "Tarek" });
});

// ---- AI

test("the AI prompt holds keys, types, statuses and titles only", () => {
  const wk = W.week({ delivered: [issue("A-1", { cat: "done", status: "Done", parent: { key: "E-1", fields: { summary: "Epic" } } })] }, META);
  const p = W.prompt({ name: "Tarek", role: "Dev" }, wk, W.meeting(at(2026, 12, 22, 12), 1, "10:00"));
  assert.match(p, /A-1 \| Task \| Done \| Summary of A-1 \| under E-1 Epic/);
  assert.match(p, /Blocked:\n\(none\)/);
  assert.ok(p.length < 2000, `prompt stays small (${p.length})`);
});

test("the AI's answer keeps only known keys, each once, and nothing usable gives null", () => {
  const wk = W.week({ delivered: [issue("A-1", { cat: "done" }), issue("A-2", { cat: "done" })], open: [issue("A-3")] }, META);
  const r = W.readAi({
    done: [{ text: "Both shipped", keys: ["A-1", "A-2", "Z-9"] }, { text: "Again", keys: ["A-1"] }, { text: "" }],
    next: [{ text: "Working", keys: ["A-3"] }], block: "nope",
  }, wk);
  assert.deepEqual(r, { done: [{ text: "Both shipped", keys: ["A-1", "A-2"] }, { text: "Again", keys: [] }], next: [{ text: "Working", keys: ["A-3"] }], block: [] });
  assert.equal(W.readAi({ done: [], next: [], block: [] }, wk), null);
  assert.equal(W.readAi("text", wk), null);
});

// ---- sharing on Jira

test("property keys are safe; the index tells which slides changed", () => {
  assert.equal(W.keys.slide("2026-12-28", "712020:ab/c d"), "standup.2026-12-28.712020_ab_c_d");
  assert.equal(W.keys.index("2026-12-28"), "standup.2026-12-28.idx");
  assert.deepEqual(W.changed({ a: { rev: 1 }, b: { rev: 2 } }, { a: { rev: 1 }, b: { rev: 3 }, c: { rev: 1 } }), ["b", "c"]);
  assert.deepEqual(W.changed(null, { a: { rev: 1 } }), ["a"]);
  assert.equal(W.editingNow({ editingAt: 1000 }, 30000), true);
  assert.equal(W.editingNow({ editingAt: 1000 }, 60000), false);
});

test("team settings are cleaned and people follow the saved order, new ones by name", () => {
  const t = W.team({ order: ["c", 5, "a"], day: 9, time: "25", roles: { a: "QA", b: 3 }, chat: { id: 1 }, remind: false });
  assert.deepEqual(t, { order: ["c", "a"], qa: [], roles: { a: "QA" }, day: 1, time: "10:00", theme: "Glance", chat: null, remind: false });
  const people = [{ accountId: "a", name: "Aya" }, { accountId: "z", name: "Zed" }, { accountId: "c", name: "Cy" }, { accountId: "b", name: "Bo" }];
  assert.deepEqual(W.ordered(people, t.order).map(p => p.accountId), ["c", "a", "b", "z"]);
});

test("everyone's blockers make the help table; initials and colours are stable", () => {
  const rows = W.blockers([W.clean({ accountId: "a", name: "Aya", block: [{ text: "Waits", keys: ["A-1"], by: "2026-12-29" }] }), W.clean({ accountId: "b", name: "Bo" })]);
  assert.deepEqual(rows, [{ text: "Waits", keys: ["A-1"], raisedBy: { accountId: "a", name: "Aya" }, needs: [], owner: null, by: "2026-12-29" }]);
  assert.equal(W.initials("aya shahal"), "AS");
  assert.equal(W.initials("Fouad"), "F");
  assert.equal(W.initials(""), "?");
  assert.equal(W.hue("abc"), W.hue("abc"));
});

// ---- layout

const slideOf = (n, words) => W.clean({
  accountId: "a", name: "Aya Shahal", role: "Dev", tiles: { delivered: 6, lastWeek: 5, inProgress: 2 },
  done: Array.from({ length: n }, (_, i) => ({ text: `Item ${i} ` + "word ".repeat(words), keys: [`INSTRUCT-${1000 + i}`] })),
});
const texts = items => items.filter(i => i.t === "text");

test("every slide's shapes stay on the slide, in every theme", () => {
  for (const name of P.names) {
    const t = P.get(name);
    const all = [
      L.person(slideOf(6, 14), t, { week: "15 – 22 Dec", page: 2, total: 9 }),
      L.person(slideOf(3, 3), t, { week: "15 – 22 Dec", edit: true }),
      L.cover({ date: "Mon 28 Dec 2026", week: "21 – 28 Dec", total: 9, people: [{ accountId: "a", name: "Aya" }], ready: 1, delivered: 47, lastWeek: 38, inProgress: 26, blockers: 4 }, t, {}),
      L.blockers(W.blockers([W.clean({ accountId: "a", name: "Aya", block: [{ text: "Waits on the API", keys: ["A-1"], by: "2026-12-28", needs: [{ accountId: "b", name: "Bo" }] }] })]), t, { now: at(2026, 12, 28) }),
      L.qa([slideOf(4, 6), slideOf(2, 2)], t, {}),
    ];
    for (const items of all) for (const it of items) {
      if (it.t === "rect") assert.ok(it.x >= 0 && it.y >= 0 && it.x + it.w <= L.WIDTH + 0.5 && it.y + it.h <= L.HEIGHT + 0.5, `${name}: rect inside ${JSON.stringify(it)}`);
      if (it.t === "text") assert.ok(it.y + it.lines.length * it.lh <= L.HEIGHT, `${name}: text inside ${it.lines[0]}`);
      if (it.fill) assert.match(it.fill, /^#[0-9A-F]{6}$/i, `${name}: a colour from the palette`);
    }
  }
});

test("a long card fits: text shrinks, then keys go in front of the text, then the rest is '+N more'", () => {
  const short = L.fit(slideOf(2, 3).done, 380, 380, L.estimate);
  assert.equal(short.size, 19);
  assert.equal(short.compact, false);
  const long = L.fit(slideOf(6, 12).done, 380, 380, L.estimate);
  assert.ok(long.compact && long.size >= 12 && long.need <= 380, `compact at ${long.size}`);
  assert.match(long.rows[0].lines.join(" "), /^INSTRUCT-1000 /);
  const huge = L.fit(slideOf(12, 40).done, 380, 380, L.estimate);
  assert.ok(huge.more > 0, "some are left out");
});

test("the person slide's bullet text ends inside its card", () => {
  const items = L.person(slideOf(5, 9), P.get("Light"), { week: "x" });
  const cw3 = (L.WIDTH - 144 - 40) / 3;
  for (const it of texts(items)) if (it.y > 400 && it.x < 72 + cw3)
    for (const l of it.lines) assert.ok(it.x + L.estimate(l, it.size, it.weight) <= 72 + cw3 + 1, `fits: ${l}`);
});

test("the editor gets a hit box per bullet, card, + Add and the status", () => {
  const hits = L.person(slideOf(3, 2), P.get("Glance"), { edit: true }).filter(i => i.t === "hit");
  assert.equal(hits.filter(h => h.kind === "bullet").length, 3);
  assert.deepEqual(hits.filter(h => h.kind === "card").map(h => h.section), ["done", "next", "block"]);
  assert.equal(hits.filter(h => h.kind === "add").length, 3);
  assert.equal(hits.filter(h => h.kind === "status").length, 1);
  assert.equal(L.person(slideOf(3, 2), P.get("Glance"), {}).filter(i => i.t === "hit").length, 0);
});

test("SVG escapes text and draws hit boxes only when asked", () => {
  const items = L.person(W.clean({ accountId: "a", name: "A <b> & \"c\"", done: [{ text: "x" }] }), P.get("Light"), { edit: true });
  const plain = R.svg(items), withHits = R.svg(items, { hits: true });
  assert.match(plain, /A &lt;b&gt; &amp; &quot;c&quot;/);
  assert.doesNotMatch(plain, /class="hit/);
  assert.match(withHits, /data-kind="bullet" data-section="done" data-index="0"/);
  assert.equal(R.pdfText("a − b “c” ✓"), 'a - b "c" ?');
});

// ---- palettes

test("the palettes match Crew's Theme.cs", () => {
  const cs = fs.readFileSync(path.join(__dirname, "..", "..", "src", "Crew.App", "Services", "Theme.cs"), "utf8");
  const blocks = [...cs.matchAll(/Name = "(\w+)", Dark = (true|false),([\s\S]*?)\n\s*\}/g)];
  assert.ok(blocks.length >= 6);
  assert.deepEqual(P.names, blocks.map(b => b[1]));
  for (const [, name, dark, body] of blocks) {
    const t = P.get(name);
    assert.equal(t.dark, dark === "true", name);
    for (const [, k, v] of body.matchAll(/(\w+) = "(#[0-9A-Fa-f]{6})"/g)) if (k in t) assert.equal(t[k], v, `${name}.${k}`);
  }
  const list = n => [...cs.match(new RegExp(`${n} = \\[(.*?)\\]`))[1].matchAll(/"(#\w+)"/g)].map(m => m[1]);
  assert.deepEqual(P.projDark, list("ProjectDarkText"));
  assert.deepEqual(P.projLight, list("ProjectLightText"));
});
