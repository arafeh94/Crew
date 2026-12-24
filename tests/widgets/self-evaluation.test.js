// Tests for the Self-evaluation widget's logic (form.js). Run: node --test tests/widgets/self-evaluation.test.js
const test = require("node:test");
const assert = require("node:assert");
const path = require("path");
const SE = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "self-evaluation", "form.js"));

const [arafeh, hammoud] = SE.RECIPIENTS;

const answers = over => Object.assign(SE.blank("Aya"), over);

test("every skill has an example, a sentence per point and a unique id; every area and question has a drawing", () => {
  const ids = new Set();
  for (const [role] of SE.ROLES) {
    assert.ok(SE.FORMS[role], role);
    for (const [area, items] of SE.areas(role)) {
      assert.ok(SE.ICONS[SE.AREA_ICON[area]], area);
      for (const [id] of items) {
        assert.ok(SE.EX[id], id);
        assert.strictEqual(SE.LEVELS[id].length, SE.isWork(id) ? 5 : 6, id);
        if (!SE.isWork(id)) { assert.ok(!ids.has(id), id); ids.add(id); }
      }
    }
  }
  for (const [id] of SE.QUESTIONS) assert.ok(SE.ICONS[SE.Q_ICON[id]], id);
});

test("from 3 up a role skill needs a reason, a 5 or 6 a tag, a 6 what was taught; 1, 2 and people skills need nothing", () => {
  const s = answers({ role: "dev", one: { q39: true }, skills: { q08: { c: "2", why: " ", teach: "", tags: [] }, w01: { c: "5", why: "", teach: "", tags: [] } } });
  const q = s.skills.q08;
  assert.deepStrictEqual(SE.unfinished(s), []); // a 2
  q.c = "3";
  assert.deepStrictEqual(SE.unfinished(s), ["q08"]);
  q.why = "Because";
  assert.deepStrictEqual(SE.unfinished(s), []);
  q.c = "5";
  assert.deepStrictEqual(SE.unfinished(s), ["q08"]);
  assert.deepStrictEqual(SE.unfinished(s, false), []); // nobody to tag: it can't be asked for
  q.tags = ["Sam"];
  assert.deepStrictEqual(SE.unfinished(s), []);
  q.c = "6";
  assert.deepStrictEqual(SE.unfinished(s), ["q08"]);
  q.teach = "Taught @Sam";
  assert.deepStrictEqual(SE.unfinished(s), []);
  assert.strictEqual(SE.ratedCount(s), 3);
});

test("an added skill needs its name, rating and reason; an untouched one doesn't count", () => {
  const s = answers({ role: "qa", extra: [{ name: "", c: "", why: "", tags: [] }, { name: "Video editing", c: "", why: "", tags: [] }] });
  assert.deepStrictEqual(SE.unfinished(s), [1]);
  assert.strictEqual(SE.ratedCount(s), 1);
  s.extra[1].c = "2";
  assert.deepStrictEqual(SE.unfinished(s), []);
  s.extra[1].c = "3";
  assert.deepStrictEqual(SE.unfinished(s), [1]);
  Object.assign(s.extra[1], { c: "3", why: "Cut the launch video" });
  assert.deepStrictEqual(SE.unfinished(s), []);
  assert.deepStrictEqual(SE.payload(s, new Date()).otherSkills, [{ skill: "Video editing", confidence: 3, level: "Getting there", means: SE.OWN[3], reason: "Cut the launch video" }]);
});

test("words left from a higher rating aren't sent with a 2", () => {
  const s = answers({ role: "qa", skills: { r04: { c: "2", why: "old", teach: "", tags: ["Sam"] } }, extra: [{ name: "Video", c: "2", why: "old", tags: ["Sam"] }] });
  const p = SE.payload(s, new Date());
  assert.ok(!("reason" in p.skills[0]) && !("tagged" in p.skills[0]));
  assert.ok(!("reason" in p.otherSkills[0]) && !("tagged" in p.otherSkills[0]));
});

test("the answers as JSON: rated skills with their words and meaning, then every other part", () => {
  const s = answers({
    role: "qa", one: { r07: true }, na: { r02: true },
    skills: { r04: { c: "6", why: " Ran them ", teach: "Showed Sam", tags: ["Sam"] }, w08: { c: "5", why: "", teach: "", tags: [] }, q08: { c: "2", why: "x", teach: "", tags: [] } },
    top: [{ s: "Testing", why: " Fun " }, { s: "", why: "" }, { s: "", why: "" }], work: { now: "3", want: "harder", why: "" }, style: { v: "4", why: "" }, reflect: { proud: " The release " },
  });
  const p = SE.payload(s, new Date("2026-12-23T10:00:00Z"));
  assert.strictEqual(p.role, "QA");
  assert.strictEqual(p.submittedAt, "2026-12-23T10:00:00.000Z");
  assert.deepStrictEqual(p.skills.map(x => x.id).sort(), ["r04", "r07", "w08"]); // q08 isn't a QA skill
  assert.deepStrictEqual(p.skills.find(x => x.id === "r04"), { id: "r04", area: "Testing", kind: "technical", skill: "Executes test cases accurately", confidence: 6, level: "Could teach it", means: SE.LEVELS.r04[5], couldTeach: true, reason: "Ran them", taught: "Showed Sam", tagged: ["Sam"] });
  assert.deepStrictEqual(p.skills.find(x => x.id === "w08"), { id: "w08", area: "Punctuality and meetings", kind: "work", skill: "Joins meetings on time", confidence: 5, level: "Almost always", means: SE.LEVELS.w08[4] });
  assert.strictEqual(p.skills.find(x => x.id === "r07").confidence, 1);
  assert.deepStrictEqual(p.notApplicable.map(x => x.id), ["r02"]);
  assert.deepStrictEqual(p.topSkills, [{ skill: "Testing", why: "Fun" }]);
  assert.deepStrictEqual(p.tasks, { complexity: "Right for me", next: "Harder", why: "" });
  assert.strictEqual(p.workStyle.point, 4);
  assert.strictEqual(p.reflection.length, SE.QUESTIONS.length);
  assert.strictEqual(p.reflection.find(r => r.id === "proud").answer, "The release");
  assert.deepStrictEqual(SE.openParts(s), ["top 3 skills"]);
});

test("a draft comes back as it was, and one from the first form keeps its ratings and words", () => {
  const s = answers({ role: "pm", one: { p01: true }, na: { p03: true }, skills: { p05: { c: "4", why: "w", teach: "", tags: ["Sam"] } }, extra: [{ name: "A", c: "2", why: "b", tags: [] }], style: { v: "2", why: "" }, sentTo: ["u1"] });
  assert.deepStrictEqual(SE.load(JSON.parse(JSON.stringify(s)), "Aya"), s);
  const old = SE.load({ role: "dev", skills: { q08: { c: "4", why: "a", teach: "", tags: [] }, q39: { c: "1", why: "b" }, q31: { c: "", why: "c" }, w01: { c: "" }, q21: { c: "3", why: "gone" } }, reflect: { proud: "x" }, sentTo: [] }, "Aya");
  assert.deepStrictEqual(old.skills, { q08: { c: "4", why: "a", teach: "", tags: [] } }); // q21 left the form
  assert.deepStrictEqual(old.one, { q39: true });
  assert.deepStrictEqual(old.kept, { q39: { why: "b", teach: "" }, q31: { why: "c", teach: "" } });
  assert.strictEqual(old.reflect.proud, "x");
  assert.deepStrictEqual(SE.load(null, "Aya"), SE.blank("Aya"));
  assert.deepStrictEqual(SE.load({ role: "constructor", skills: 3, top: [null], extra: [null], work: null }), { ...SE.blank(), extra: [{ name: "", c: "", why: "", tags: [] }] });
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

test("the form's own page carries the answers, and nothing in them can end its script", () => {
  const page = require("node:fs").readFileSync(require("node:path").join(__dirname, "../../src/Crew.App/WidgetGallery/self-evaluation/form-copy.html"), "utf8");
  const s = answers({ role: "dev", name: "Aya / Example", one: { q39: true },
    skills: { q08: { c: "5", why: "</script><b> $& @Sam", teach: "", tags: ["Sam"] }, q17: { c: "2", why: "old", teach: "", tags: ["Lee"] } } });
  const out = SE.copy(page, s, ["Kim"], new Date("2026-12-24T10:00:00Z"));
  const saved = JSON.parse(/id="saved-answers">(.*?)<\/script>/s.exec(out)[1]);
  assert.strictEqual(saved.skills.q08.why, "</script><b> $& @Sam");
  assert.strictEqual(saved.skills.q17.why, "");
  assert.deepStrictEqual(saved.people, ["Kim", "Sam"]);
  assert.strictEqual(saved.savedAt, "2026-12-24T10:00:00.000Z");
  assert.strictEqual(out.length - page.length, /id="saved-answers">(.*?)<\/script>/s.exec(out)[1].length - "null".length);
  assert.strictEqual(SE.copyName(s), "Self-evaluation - Aya  Example.html");
  assert.match(page, /const PEOPLE=\[\];/); // the repository is public: no colleague's name in the page
  assert.throws(() => SE.copy("<html></html>", s, [], new Date()));
  // The same skills in both: an answer the page doesn't know would be lost.
  for (const role of Object.keys(SE.FORMS)) for (const [, items] of SE.areas(role)) for (const [key, text] of items) assert.ok(page.replaceAll('", "', '","').includes(`["${key}",${JSON.stringify(text)}`), key);
  for (const [id] of SE.QUESTIONS) assert.ok(page.includes(`["${id}",`), id);
});
