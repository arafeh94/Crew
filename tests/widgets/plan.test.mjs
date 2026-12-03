// Run: node --test tests/widgets/plan.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";

const require = createRequire(import.meta.url);
const Plan = require("../../src/Crew.App/WidgetGallery/jira-chat/plan.js");

const sample = {
  title: "Voice note waveform",
  steps: [
    { title: "Find notes", lang: "pseudocode", owner: { accountId: "acc-1", name: "Mohamad" }, code: "for each note in notes\n  call build(note)", notes: [] },
    { title: "Normalize", lang: "python", owner: null, code: "def f(x):\n    return x", notes: [] },
  ],
};
const p = (...content) => ({ type: "paragraph", content });
const t = text => ({ type: "text", text });
const code = (text, language = "text") => ({ type: "codeBlock", attrs: { language }, content: text ? [t(text)] : [] });

test("writes the markers in order, with a mention node as the owner", () => {
  const doc = Plan.toAdf(sample);
  const kinds = doc.content.map(b => b.type);
  assert.deepEqual(kinds, ["paragraph", "paragraph", "codeBlock", "paragraph", "codeBlock", "paragraph"]);
  assert.equal(Plan.inline(doc.content[0]), "[[crew:plan v1]] Voice note waveform");
  assert.equal(doc.content[1].content[1].type, "mention");
  assert.equal(doc.content[1].content[1].attrs.id, "acc-1");
  assert.equal(Plan.inline(doc.content[1]), "[[step 1 | pseudocode | @Mohamad]] Find notes");
  assert.equal(Plan.inline(doc.content[3]), "[[step 2 | python]] Normalize");
  assert.equal(doc.content[2].attrs.language, "text");
  assert.equal(doc.content[4].attrs.language, "python");
  assert.equal(Plan.inline(doc.content[5]), "[[/crew:plan]]");
});

test("reads back what it writes", () => {
  const back = Plan.parse(Plan.toAdf(sample));
  assert.equal(back.title, "Voice note waveform");
  assert.deepEqual(back.steps.map(s => [s.title, s.lang, s.owner?.accountId ?? null, s.code]),
    sample.steps.map(s => [s.title, s.lang, s.owner?.accountId ?? null, s.code]));
});

test("not a plan, or an unknown version: null (shown as a normal comment)", () => {
  assert.equal(Plan.parse({ type: "doc", content: [p(t("hello"))] }), null);
  assert.equal(Plan.parse({ type: "doc", content: [p(t("[[crew:plan v2]] Later")), code("x")] }), null);
  assert.equal(Plan.parse(null), null);
  assert.equal(Plan.parse({ content: "garbage" }), null);
});

test("markers inside code blocks are never read as markers", () => {
  const doc = { type: "doc", content: [p(t("[[crew:plan v1]] T")), p(t("[[step 1 | python]] A")), code("x = '[[/crew:plan]]'\n[[step 9 | sql]]", "python"), p(t("[[/crew:plan]]"))] };
  const plan = Plan.parse(doc);
  assert.equal(plan.steps.length, 1);
  assert.match(plan.steps[0].code, /\[\[step 9/);
});

test("edits made in Jira: notes between steps, no closing marker, a step without code, renumbering", () => {
  const doc = { type: "doc", content: [
    p(t("[[crew:plan v1]] T")),
    p(t("[[step 7 | python]] First")), code("a = 1", "python"), p(t("Remember the edge case")),
    p(t("[[step 3 | sql]] No code yet")),
    p(t("[[step 1]] Last")), code("select 1 from t", "sql"),
    p(t("Text someone wrote after the plan")),
  ] };
  const plan = Plan.parse(doc);
  assert.deepEqual(plan.steps.map(s => s.title), ["First", "No code yet", "Last"]);
  assert.deepEqual(plan.steps[0].notes, ["Remember the edge case"]);
  assert.equal(plan.steps[1].code, "");
  assert.equal(plan.steps[2].lang, "sql");
  assert.deepEqual(plan.after, ["Text someone wrote after the plan"]);
});

test("the length counts what Jira counts, near the limit", () => {
  const big = { title: "x", steps: [{ title: "", lang: "pseudocode", owner: null, code: "a".repeat(30000), notes: [] }] };
  assert.ok(Plan.length(big) > 30000 && Plan.length(big) < Plan.MAX);
});

test("detects the language", () => {
  assert.equal(Plan.detect("def f(x):\n    return x"), "python");
  assert.equal(Plan.detect("import os"), "python");
  assert.equal(Plan.detect("SELECT id FROM t WHERE x = 1"), "sql");
  assert.equal(Plan.detect("const a = 1;"), "javascript");
  assert.equal(Plan.detect("items.map(x => x * 2)"), "javascript");
  assert.equal(Plan.detect('{"a": 1, "b": [true]}'), "json");
  assert.equal(Plan.detect("for each note in notes\n  if empty then call build(note)"), "pseudocode");
  assert.equal(Plan.detect(""), "pseudocode");
});

const kinds = (code, lang) => Plan.tokens(code, lang).filter(([k]) => k !== "ws" && k !== "punc");

test("keywords are case-insensitive", () => {
  for (const line of ["for each note in notes", "FOR EACH note IN notes", "For Each note In notes"])
    assert.deepEqual(kinds(line, "pseudocode").map(([k]) => k), ["kw", "kw", "var", "kw", "var"]);
  assert.deepEqual(kinds("SELECT id from T where X is NULL", "sql").map(([k]) => k), ["kw", "var", "kw", "cls", "kw", "cls", "kw", "num"]);
});

test("functions, classes, strings, numbers, comments, mentions and task links", () => {
  const k = code => Object.fromEntries(kinds(code, "javascript").map(([kind, text]) => [text, kind]));
  const js = k('const res = await fetch(`/api/${id}`, { method: "PUT" }); new Waveform(2) // @Lamia #INSTRUCT-1109');
  assert.equal(js.const, "kw");
  assert.equal(js.fetch, "fn");
  assert.equal(js["`/api/${id}`"], "str");
  assert.equal(js['"PUT"'], "str");
  assert.equal(js.Waveform, "cls");
  assert.equal(js["2"], "num");
  assert.equal(js["// @Lamia #INSTRUCT-1109"], "com");
  const py = Object.fromEntries(kinds("def normalize(levels):\n    # lift quiet speech\n    return None", "python").map(([kind, text]) => [text, kind]));
  assert.equal(py.normalize, "fn");
  assert.equal(py["# lift quiet speech"], "com");
  assert.equal(py.None, "num");
  const pseudo = kinds("assign @Mohamad, see #INSTRUCT-1109", "pseudocode");
  assert.deepEqual(pseudo.filter(([kind]) => kind === "men" || kind === "task").map(([kind]) => kind), ["men", "task"]);
});

test('"#" starts a comment only before a space; JSON keys read as names', () => {
  assert.deepEqual(kinds("#INSTRUCT-1109", "python").map(([k]) => k), ["task"]);
  assert.deepEqual(kinds("# note", "python").map(([k]) => k), ["com"]);
  assert.deepEqual(kinds('{"levels": [1, 2], "ok": true}', "json").map(([k]) => k), ["var", "num", "num", "var", "num"]);
});

test("highlighted HTML is escaped, and task links are clickable only in the chat", () => {
  assert.match(Plan.highlight('x = "<b>"', "python"), /&lt;b&gt;/);
  assert.match(Plan.highlight("see #ABC-12", "pseudocode", true), /<a href="#" class="hl-task" data-issue="ABC-12">/);
  assert.doesNotMatch(Plan.highlight("see #ABC-12", "pseudocode", false), /<a /);
});
