// Tests for Bug Swarm's leaderboard (scores.js) and its gallery files. Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-swarm");
const S = require(path.join(dir, "scores.js"));

const run = { score: 4210, minutes: 10, won: true, time: 600, kills: 1830, team: 3, character: "qa", level: 24 };
const comment = (id, name, r, at) => ({ author: { accountId: id, displayName: name }, body: S.comment(r, "QA").body, created: at });

test("a posted run reads back from its comment", () => {
  const c = S.comment(run, "QA");
  const t = S.text(c.body);
  assert.match(t, /^\[\[bugswarm v1\]\] score=4210 minutes=10 won=1 time=600 kills=1830 team=3 character=qa level=24\n/);
  assert.match(t, /Shipped the 10-minute release as QA with 2 teammates: 1830 bugs squashed, 4210 points/);
  assert.deepEqual(S.parse(t), { ...run, tier: 0, grade: 0 });
});

test("a lost solo run says how long it lasted", () => {
  assert.match(S.friendly({ ...run, won: false, time: 347, team: 1 }, "Backend dev"), /Held off the swarm for 5:47 of 10 minutes as Backend dev: /);
});

test("odd values are cut to what the marker allows", () => {
  const t = S.line({ score: -5, minutes: 7, won: 0, time: "x", kills: 3.9, team: 9, character: "<b>QA</b>", level: 0 });
  assert.equal(t, "[[bugswarm v1]] score=0 minutes=10 won=0 time=0 kills=3 team=4 character=bb level=1");
  assert.ok(S.parse(t));
  assert.equal(S.parse("[[bugswarm v1]] score=1 minutes=7 won=1 time=1 kills=1 team=1 character=qa level=1"), null);
});

test("each run length has its own board: each person's best, ties to whoever was first", () => {
  const list = S.entries([
    comment("a", "Ana", { ...run, score: 100 }, "2026-12-01T10:00:00Z"),
    comment("a", "Ana", { ...run, score: 300 }, "2026-12-02T10:00:00Z"),
    comment("b", "Bo", { ...run, score: 300 }, "2026-12-01T09:00:00Z"),
    comment("c", "Cy", { ...run, minutes: 5, score: 999 }, "2026-12-01T09:00:00Z"),
    { author: { accountId: "d", displayName: "Di" }, body: "just a comment", created: "2026-12-01T09:00:00Z" },
  ]);
  assert.deepEqual(S.board(list, 10).map(e => [e.id, e.score]), [["b", 300], ["a", 300]]);
  assert.deepEqual(S.board(list, 5).map(e => e.id), ["c"]);
  assert.deepEqual(S.board(list, 20), []);
});

test("the view shows the top rows, or the top, a gap and yours", () => {
  const list = Array.from({ length: 10 }, (_, i) => ({ id: "p" + i, name: "P" + i, score: 100 - i }));
  assert.equal(S.view(list, "p2", 5).length, 5);
  const far = S.view(list, "p8", 5);
  assert.deepEqual(far.map(r => r.gap ? "gap" : r.rank), [1, 2, 3, 4, "gap", 9]);
  assert.ok(far.at(-1).me);
});

test("task keys come from keys or links", () => {
  assert.equal(S.issueKey("crw-42"), "CRW-42");
  assert.equal(S.issueKey("https://x.atlassian.net/browse/CRW-7"), "CRW-7");
  assert.equal(S.issueKey("nope"), null);
});

test("the gallery files: a valid meta, every script the page loads is there", () => {
  const meta = JSON.parse(fs.readFileSync(path.join(dir, "meta.json"), "utf8"));
  assert.ok(meta.name.length <= 24);
  assert.match(meta.version, /^\d+\.\d+$/);
  assert.equal(meta.icon.length, 1);
  const html = fs.readFileSync(path.join(dir, "index.html"), "utf8");
  const scripts = [...html.matchAll(/<script src="([^"]+)"><\/script>/g)].map(m => m[1]);
  assert.deepEqual(scripts, ["data.js", "world.js", "quests.js", "game.js", "net.js", "art.js", "screenfx.js", "crew-room.js", "room.js", "crew-party.js", "scores.js", "career.js"]);
  for (const s of scripts) assert.ok(fs.existsSync(path.join(dir, s)), s);
  const hex = html.replace(/var\(--crew-[a-z0-9-]+, #[0-9a-fA-F]{3,6}\)/g, "").match(/#[0-9a-fA-F]{3,6}\b/g);
  assert.equal(hex, null, "colours come from Crew's theme (a fallback inside var(--crew-…) only)");
});

test("an unlimited run posts as minutes=0, reads back, and has its own board", () => {
  const r = { ...run, minutes: 0, won: false, time: 1834 };
  const l = S.line(r);
  assert.match(l, / minutes=0 won=0 time=1834 /);
  assert.deepEqual(S.parse(l), { ...r, tier: 0, grade: 0 });
  assert.match(S.friendly(r, "QA"), /Held off the swarm for 30:34 in an unlimited run as QA/);
});
