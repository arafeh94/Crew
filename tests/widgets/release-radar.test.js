// Tests for the Release Radar gallery widget (radar.js). Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const R = require("../../src/Crew.App/WidgetGallery/release-radar/radar.js");

let clock = 1000;
const c = (sha, subject, parents, o = {}) => ({ sha, subject, parents, body: "", applied: false, author: "A", at: new Date(clock-- * 1e6).toISOString(), ...o });

test("the usual branches come in release order; the user's own choice wins, without the ones that are gone", () => {
  assert.deepEqual(R.chain(["main", "fix/x", "app", "uat", "dev"]), ["dev", "uat", "app", "main"]);
  assert.deepEqual(R.chain(["master", "develop"]), ["develop", "master"]);
  assert.deepEqual(R.chain(["main", "dev", "next"], ["next", "gone", "main"]), ["next", "main"]);
  assert.deepEqual(R.chain(["feature"]), []);
});

test("task keys: any case for the projects Jira has, and nothing that only looks like one", () => {
  assert.deepEqual(R.keysIn("feat/ab-12-upload and AB-12, AB-013", ["AB"]), ["AB-12", "AB-13"]);
  assert.deepEqual(R.keysIn("Feat/ab 14 link things (#9)", ["AB"]), ["AB-14"]);
  assert.deepEqual(R.keysIn("UTF-8 sha-256 CVE-2026", ["AB"]), []);
  assert.deepEqual(R.keysIn("utf-8 AB-7", []), ["AB-7"]);
});

test("a merge names the branch it brought in, never the one it went into", () => {
  assert.equal(R.source("Merge pull request #860 from team/feat/ab-1-x"), "feat/ab-1-x");
  assert.equal(R.source("Merge branch 'dev' into feat/ab-1-x"), "dev");
  assert.equal(R.source("Merge remote-tracking branch 'origin/dev' into fix/ab-2"), "dev");
  assert.equal(R.source("Fix the merge"), null);
});

test("commits without a key take their merge's task; a merge of dev into a branch hands dev's work to nobody", () => {
  const list = [
    c("m2", "Merge pull request #2 from t/fix/ab-2-y", ["m1", "b2"]),
    c("b2", "more", ["sync"]),
    c("sync", "Merge branch 'dev' into fix/ab-2-y", ["b1", "m1"]),
    c("b1", "start", ["old"]),
    c("m1", "Merge pull request #1 from t/feature", ["old", "a1"], { body: "AB-1 the title" }),
    c("a1", "work", ["old"]),
  ];
  const k = R.assign(list, ["AB"]);
  assert.deepEqual([k.get("a1"), k.get("b1"), k.get("b2")], [["AB-1"], ["AB-2"], ["AB-2"]]);
});

test("a task is on a branch once none of its commits is missing there; cherry-picks and merges don't count", () => {
  const one = c("1", "AB-1 a", ["2"]), two = c("2", "AB-2 b", ["3"]), none = c("3", "tidy", ["4"]), again = c("4", "AB-1 first part", ["5"]), picked = c("5", "AB-3 hotfix", ["6"], { applied: true });
  const w = R.waiting(["dev", "uat", "main"], { uat: [one], main: [one, two, none, again, picked] }, ["AB"]);
  assert.deepEqual(w.tasks.map(t => [t.key, t.on]), [["AB-1", { dev: true, uat: false, main: false }], ["AB-2", { dev: true, uat: true, main: false }]]);
  assert.equal(w.tasks[0].commits.length, 2);
  assert.deepEqual(w.behind, { uat: { tasks: 1, commits: 1 }, main: { tasks: 2, commits: 4 } });
  assert.deepEqual(w.loose.map(x => [x.sha, x.on.uat, x.on.main]), [["3", true, false]]);
  const s = R.steps(["dev", "uat", "main"], w.tasks);
  assert.deepEqual(s.map(x => [x.to, x.tasks.map(t => t.key)]), [["uat", ["AB-1"]], ["main", ["AB-2"]]]);
  assert.equal(R.notes("app", s, k => k === "AB-1" ? "Upload" : ""), "app, ready for uat\n- AB-1 Upload\n\napp, ready for main\n- AB-2");
});

test("released leaves out a task that still has work waiting", () => {
  const list = [c("1", "AB-1 a", ["2"]), c("2", "AB-2 b", ["3"]), c("3", "AB-2 a", ["4"])];
  assert.deepEqual(R.released(list, ["AB"], [{ key: "AB-1" }]).map(t => [t.key, t.commits.length]), [["AB-2", 2]]);
});
