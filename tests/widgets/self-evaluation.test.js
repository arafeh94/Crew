// Tests for the Self-evaluation widget's logic (form.js). Run: node --test tests/widgets/self-evaluation.test.js
const test = require("node:test");
const assert = require("node:assert");
const path = require("path");
const SE = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "self-evaluation", "form.js"));

const [arafeh, hammoud] = SE.RECIPIENTS;

test("every skill has an example and a unique id", () => {
  const ids = [];
  for (const role of Object.keys(SE.FORMS)) for (const [, items] of SE.areas(role)) for (const [id] of items) { ids.push(role + id); assert.ok(SE.EX[id], id); }
  assert.strictEqual(new Set(ids).size, ids.length);
});

test("a ticked skill needs a rating, a technical one a reason, and a 6 what was taught", () => {
  const s = { role: "dev", skills: { q08: { c: "", why: "" } }, reflect: {} };
  assert.strictEqual(SE.missing(s), 1);
  s.skills.q08 = { c: "4", why: "" };
  assert.strictEqual(SE.missing(s), 1);
  s.skills.q08 = { c: "6", why: "Because", teach: "" };
  assert.strictEqual(SE.missing(s), 1);
  s.skills.q08.teach = "Taught @Sam";
  s.skills.w01 = { c: "3" }; // work and people: a rating is enough
  assert.strictEqual(SE.missing(s), 0);
  assert.strictEqual(SE.tickedCount(s), 2);
});

test("the answers as JSON: ticked skills with their words, every reflection question", () => {
  const s = { role: "qa", name: "Aya", skills: { r04: { c: "6", why: " Ran them ", teach: "Showed Sam", tags: ["Sam"] }, w08: { c: "5", why: "ignored" }, q08: { c: "1" } }, reflect: { proud: " The release " } };
  const p = SE.payload(s, new Date("2026-12-23T10:00:00Z"));
  assert.strictEqual(p.role, "QA");
  assert.strictEqual(p.submittedAt, "2026-12-23T10:00:00.000Z");
  assert.deepStrictEqual(p.skills.map(x => x.id), ["r04", "w08"]); // q08 isn't a QA skill
  assert.deepStrictEqual(p.skills[0], { id: "r04", area: "Testing", kind: "technical", skill: "Executes test cases accurately", confidence: 6, couldTeach: true, reason: "Ran them", taught: "Showed Sam", tagged: ["Sam"] });
  assert.deepStrictEqual(p.skills[1], { id: "w08", area: "Punctuality and meetings", kind: "work", skill: "Joins meetings on time", confidence: 5 });
  assert.strictEqual(p.reflection.length, SE.QUESTIONS.length);
  assert.strictEqual(p.reflection.find(r => r.id === "proud").answer, "The release");
});

test("the recipients are found by first and last name, not by a shared surname", () => {
  const people = [
    { id: "1", displayName: "Mohamad Hammoud", givenName: "Mohamad", surname: "Hammoud" },
    { id: "2", displayName: "Layla Hammoud", givenName: "Layla", surname: "Hammoud" },
    { id: "3", displayName: "Dr. Ahmad Hammoud", givenName: "Ahmad", surname: "Hammoud" },
    { id: "4", displayName: "Dr. Mohamad Arafeh" },
    { id: "5", displayName: "Mohamad Ahmad" },
  ];
  assert.strictEqual(SE.pick(hammoud, people).people[0].id, "3");
  assert.strictEqual(SE.pick(arafeh, people).people[0].id, "4");
  assert.match(SE.pick(arafeh, [people[0]]).error, /isn't in/);
  const two = [{ id: "a", displayName: "Ahmad Hammoud" }, { id: "b", displayName: "Ahmad Ali Hammoud" }];
  const ids = list => SE.pick(hammoud, list).people.map(p => p.id);
  assert.deepStrictEqual(ids(two), ["a"]); // the exact name wins
  assert.deepStrictEqual(ids([...two, { id: "d", displayName: "Ahmad Hammoud" }, two[0]]), ["a", "d"]); // the same name twice: both, once each
  assert.deepStrictEqual(ids([two[1], { id: "c", displayName: "Ahmad Hammoud Jr" }]), ["b", "c"]);
});

test("the messages carry the JSON in a code block, escaped, split into parts when long", () => {
  const data = { name: "A <b>", role: "QA", reflection: [{ answer: "x".repeat(50) }] };
  const [one] = SE.messages(data);
  assert.match(one, /^<p><b>Self-evaluation<\/b> · A &lt;b&gt; · QA<\/p><codeblock class="Json"><code>\{/);
  assert.ok(one.includes("&quot;name&quot;: &quot;A &lt;b&gt;&quot;"));
  const many = SE.messages({ name: "A", rows: Array.from({ length: 40 }, (_, i) => "row " + i) }, 200);
  assert.ok(many.length > 1);
  assert.ok(many.every((m, i) => m.includes(`part ${i + 1} of ${many.length}`)));
  const back = many.map(m => m.replace(/^.*<code>/s, "").replace(/<\/code>.*$/s, "").replace(/&quot;/g, '"').replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&amp;/g, "&")).join("\n");
  assert.deepStrictEqual(JSON.parse(back), { name: "A", rows: Array.from({ length: 40 }, (_, i) => "row " + i) });
});
