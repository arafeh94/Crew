// Tests for Bug Hop's team leaderboard (scores posted as comments on one task). Run: node --test tests/widgets
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const L = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-hop", "scores.js"));

const run = { score: 253, character: "Python", sprint: 12, bugs: 25, combo: 4, blockedBy: "BUG-207" };

/** A Jira comment as the REST API returns it, posted by `who` at `at`. */
function jira(who, at, body) {
  return { id: String(Math.random()), author: { accountId: who, displayName: who.toUpperCase() + " Name" }, created: at, body };
}

test("finds the issue key in what was typed or pasted", () => {
  assert.equal(L.issueKey("crew-42"), "CREW-42");
  assert.equal(L.issueKey(" INSTRUCT-1076 "), "INSTRUCT-1076");
  assert.equal(L.issueKey("https://x.atlassian.net/browse/INSTRUCT-12?focusedCommentId=3"), "INSTRUCT-12");
  assert.equal(L.issueKey("https://x.atlassian.net/jira/software/projects/I/boards/1?selectedIssue=I-9"), "I-9");
  assert.equal(L.issueKey("hello"), null);
});

test("the posted comment is the marker line, then a friendly line", () => {
  assert.equal(L.line(run), "[[bughop v1]] score=253 character=Python sprint=12 bugs=25 combo=4");
  assert.equal(L.friendly(run), "\u{1F41B} Squashed 25 bugs as Python before BUG-207 got me — 253 pts");
  assert.match(L.friendly({ ...run, blockedBy: null, bugs: 1 }), /1 bug as Python before a merge conflict got me/);
  assert.equal(L.line({ ...run, sprint: null }), "[[bughop v1]] score=253 character=Python sprint=- bugs=25 combo=4");
  const doc = L.comment(run).body;
  assert.equal(doc.type, "doc");
  assert.equal(L.text(doc), L.line(run) + "\n" + L.friendly(run) + "\n");
});

test("reads a run back from a comment, as posted or retyped in Jira", () => {
  assert.deepEqual(L.parse(L.text(L.comment(run).body)), { score: 253, character: "Python", sprint: 12, bugs: 25, combo: 4 });
  assert.deepEqual(L.parse("nice!\n[[bughop v1]] score=9 character=Dev sprint=- bugs=1 combo=1"), { score: 9, character: "Dev", sprint: null, bugs: 1, combo: 1 });
  for (const bad of ["", "great run", "[[bughop v1]] score=abc character=Dev sprint=1 bugs=1 combo=1", "[[bughop v2]] score=9 character=Dev sprint=1 bugs=1 combo=1"]) {
    assert.equal(L.parse(bad), null, bad);
  }
});

test("collects the runs on the task and skips everything else", () => {
  const list = L.entries([
    jira("a", "2026-12-01T10:00:00.000+0000", L.comment(run).body),
    jira("b", "2026-12-01T11:00:00.000+0000", { type: "doc", version: 1, content: [{ type: "paragraph", content: [{ type: "text", text: "who's winning?" }] }] }),
    { author: null, created: "2026-12-01T12:00:00.000+0000", body: L.comment(run).body },
    jira("c", "2026-12-01T12:00:00.000+0000", "[[bughop v1]] score=40 character=Dev sprint=12 bugs=4 combo=1"),
  ]);
  assert.deepEqual(list.map(e => [e.id, e.score, e.character]), [["a", 253, "Python"], ["c", 40, "Dev"]]);
  assert.equal(list[0].name, "A Name");
});

test("the board keeps each person's best; a tie goes to whoever got there first", () => {
  const e = (id, score, at) => ({ id, name: id, score, character: "Dev", at });
  const list = [e("a", 100, "2026-12-01T10:00:00Z"), e("a", 300, "2026-12-02T10:00:00Z"), e("b", 300, "2026-12-01T09:00:00Z"),
    e("c", 50, "2026-12-01T09:00:00Z"), e("a", 120, "2026-12-03T10:00:00Z")];
  assert.deepEqual(L.board(list).map(x => [x.id, x.score]), [["b", 300], ["a", 300], ["c", 50]]);
  assert.deepEqual(L.board([e("a", 9, "2026-12-02T00:00:00Z"), e("a", 9, "2026-12-01T00:00:00Z")])[0].at, "2026-12-01T00:00:00Z");
});

test("the sprint board only counts runs posted during the sprint", () => {
  const e = (id, score, at) => ({ id, name: id, score, character: "Dev", at });
  const list = [e("a", 900, "2026-11-20T10:00:00Z"), e("a", 100, "2026-11-25T10:00:00Z"), e("b", 50, "2026-11-26T10:00:00Z")];
  const range = { from: "2026-11-24T00:00:00Z", to: "2026-12-07T00:00:00Z" };
  assert.deepEqual(L.board(list, range).map(x => [x.id, x.score]), [["a", 100], ["b", 50]]);
  assert.deepEqual(L.board(list).map(x => [x.id, x.score]), [["a", 900], ["b", 50]]);
});

test("shows the top six, or the top five, a gap and your row when you're further down", () => {
  const list = Array.from({ length: 9 }, (_, i) => ({ id: "p" + i, name: "P" + i, score: 100 - i, at: "" }));
  assert.deepEqual(L.view(list, "p2", 6).map(r => r.rank), [1, 2, 3, 4, 5, 6]);
  assert.equal(L.view(list, "p2", 6)[2].me, true);
  const far = L.view(list, "p8", 6);
  assert.deepEqual(far.map(r => r.gap ? "…" : r.rank), [1, 2, 3, 4, 5, "…", 9]);
  assert.equal(far[6].me, true);
  assert.deepEqual(L.view(list, null, 6).map(r => r.rank), [1, 2, 3, 4, 5, 6]);
  assert.deepEqual(L.view([], "x", 6), []);
});

test("works out the places a run would gain", () => {
  const e = (id, score) => ({ id, name: id, score, character: "Dev", at: "2026-12-01T00:00:00Z" });
  const list = L.board([e("a", 500), e("b", 400), e("me", 100), e("c", 50)]);
  assert.deepEqual(L.places(list, { ...e("me", 450), at: "2026-12-03T00:00:00Z" }), { before: 3, after: 2 });
  assert.deepEqual(L.places(list, { ...e("me", 20), at: "2026-12-03T00:00:00Z" }), { before: 3, after: 3 });
  assert.deepEqual(L.places(list, { ...e("new", 600), at: "2026-12-03T00:00:00Z" }), { before: null, after: 1 });
});

test("initials for avatars", () => {
  assert.equal(L.initials("Rana Khalil"), "RK");
  assert.equal(L.initials("mohamad.hammoud"), "M");
  assert.equal(L.initials("Ana María de la Cruz"), "AC");
  assert.equal(L.initials(""), "?");
});

test("picks the active sprint most of your issues are in", () => {
  const s12 = { id: 12, name: "INSTRUCT Sprint 12", state: "active", startDate: "2026-11-24T08:00:00.000Z", endDate: "2026-12-08T08:00:00.000Z" };
  const s3 = { id: 3, name: "Ops board 3", state: "active" };
  const old = { id: 11, name: "INSTRUCT Sprint 11", state: "closed" };
  assert.deepEqual(L.sprint([[old, s12], [s12], [s3], null]), { id: 12, name: "INSTRUCT Sprint 12", number: 12, start: s12.startDate, end: s12.endDate });
  assert.equal(L.sprint([[{ id: 5, name: "Hardening", state: "active" }]]).number, null);
  assert.equal(L.sprint([[old]]), null);
  assert.equal(L.sprint([]), null);
});

test("the ladder: each teammate's best and your own, lowest first, ranked as the board ranks them", () => {
  const list = L.board([
    { id: "sam", name: "Sam Astor", score: 1480, character: "Python", at: "2026-12-01T10:00:00Z" },
    { id: "lina", name: "Lina Karam", score: 2300, at: "2026-12-01T11:00:00Z" },
    { id: "me", name: "Me", score: 900, at: "2026-12-01T12:00:00Z" },
    { id: "omar", name: "Omar", score: 0, at: "2026-12-01T12:00:00Z" },
  ]);
  const steps = L.ladder(list, "me", 1200);
  assert.deepEqual(steps.map(s => [s.name, s.score, s.rank, s.me]), [
    ["Your best", 1200, 3, true], ["Sam Astor", 1480, 2, false], ["Lina Karam", 2300, 1, false],
  ]);
  assert.equal(steps[1].character, "Python");
  // Your row on the board counts when it beats the best kept on this PC.
  assert.equal(L.ladder(list, "me", 100)[0].score, 900);
  // Nothing to climb: no board and no best.
  assert.deepEqual(L.ladder(null, "me", 0), []);
});

test("climbing: the next score to beat, the one just passed, your place, and the top", () => {
  const steps = L.ladder([{ id: "sam", name: "Sam", score: 1480 }, { id: "lina", name: "Lina", score: 2300 }], "me", 1200);
  let c = L.climb(steps, 0);
  assert.equal(c.next.name, "Your best");
  assert.equal(c.passed, null);
  assert.equal(c.place, 3);
  c = L.climb(steps, 1480); // equal isn't past it yet
  assert.equal(c.next.name, "Sam");
  assert.equal(c.passed.name, "Your best");
  c = L.climb(steps, 1490);
  assert.deepEqual([c.next.name, c.passed.name, c.place, c.top], ["Lina", "Sam", 2, false]);
  c = L.climb(steps, 2500);
  assert.deepEqual([c.next, c.passed.name, c.place, c.top], [null, "Lina", 1, true]);
  assert.equal(L.climb([], 50).top, false);
});
