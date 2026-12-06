// Tests for Bug Swarm's quests and bounties (quests.js, through game.js), the Tech lead and the Pager.
// Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-swarm");
const Q = require(path.join(dir, "quests.js"));
const G = require(path.join(dir, "game.js"));
const D = require(path.join(dir, "data.js"));

const ISSUES = { epics: [{ key: "CRW-1", summary: "Payments rewrite" }], tasks: [{ key: "CRW-10", summary: "CSV export" }], bugs: [{ key: "CRW-20", summary: "Crash on save" }] };
const solo = (o = {}) => G.create({ seed: o.seed || 5, length: (o.minutes || 10) * 60, issues: o.issues === undefined ? ISSUES : o.issues, daily: o.daily, players: [{ id: "a", character: o.character || "frontend", done: o.done, unlocked: o.unlocked }] });
const quiet = s => { s.spawnDebt = -1e9; s.nextMiniboss = 1e9; s.waves = 9; s.bossesSpawned = 2; s.nextBounty = 1e9; };
const steps = (s, n, keep) => { const log = []; for (let i = 0; i < n; i++) { if (keep) keep(s); G.step(s); log.push(...s.events); s.events = []; } return log; };

test("the day's quests: the same for one date and board, one fight, one skill and one place", () => {
  const a = Q.daily("2026-12-06", "INSTRUCT-1127");
  assert.deepEqual(a, Q.daily("2026-12-06", "INSTRUCT-1127"));
  assert.deepEqual(a.map(id => Q.QUESTS[id].kind), ["fight", "skill", "place"]);
  const days = new Set(); for (let d = 1; d <= 28; d++) days.add(Q.daily(`2026-12-${String(d).padStart(2, "0")}`, "INSTRUCT-1127").join());
  assert.ok(days.size > 5, "they change from day to day");
});

test("three quests a run: the day's next one and two of your own of the other kinds; team quests only in a team run", () => {
  const daily = ["ci", "noreg", "offsite"];
  const s = G.create({ seed: 9, length: 600, issues: ISSUES, daily, players: [{ id: "a", character: "qa", done: ["ci"] }, { id: "b", character: "backend" }] });
  const [a, b] = s.players;
  for (const [p, today] of [[a, "noreg"], [b, "ci"]]) {
    assert.equal(p.quests.length, 3);
    const run = p.quests.filter(e => !e.daily), day = p.quests.filter(e => e.daily);
    assert.deepEqual(day.map(e => e.id), [today], "the first of the day's they haven't done");
    assert.equal(run.length, 2);
    const kinds = run.map(e => Q.QUESTS[e.id].kind);
    assert.ok(!kinds.includes(Q.QUESTS[today].kind), "not the daily's kind");
    assert.equal(new Set(kinds).size, 2);
    assert.ok(run.every(e => !daily.includes(e.id)));
  }
  const all = G.create({ seed: 9, length: 600, issues: ISSUES, daily, players: [{ id: "a", character: "qa", done: daily }] }).players[0];
  assert.deepEqual([all.quests.length, all.quests.filter(e => e.daily).length], [3, 0], "all done today: three of your own");
  for (let seed = 1; seed < 40; seed++) {
    const p = solo({ seed }).players[0];
    assert.ok(p.quests.every(e => Q.QUESTS[e.id].kind !== "team"), "no team quest alone");
    assert.ok(solo({ seed, issues: null }).players[0].quests.every(e => e.id !== "tickets"), "no Jira bugs, no ticket quest");
    assert.ok(solo({ seed, minutes: 5 }).players[0].quests.every(e => e.id !== "early"), "no early combine in a short run");
  }
});

test("a finished quest gives an extra upgrade and heals a quarter, once", () => {
  const s = solo({ daily: ["ci"] }); quiet(s);
  const p = s.players[0], e = p.quests.find(x => x.id === "ci");
  p.hp = 20;
  for (let i = 0; i < e.goal; i++) s.bugs.push({ id: 1000 + i, kind: "flaky", x: 0, y: 0, r: 9, hp: 1, maxHp: 1, dmg: 0, speed: 0, xp: 1, slow: 0, blink: false, born: 0, dead: false, cd: {}, key: null });
  const log = [];
  for (const b of [...s.bugs]) { G.hurt(s, b, 99, "a"); log.push(...s.events); s.events = []; }
  assert.equal(e.state, 1);
  assert.equal(p.pending, 1);
  assert.equal(p.hp, 20 + p.maxHp * 0.25);
  assert.deepEqual(log.filter(x => x.k === "quest"), [{ k: "quest", id: "a", q: "ci", daily: true }]);
});

test("a daily quest already done today never comes back that day", () => {
  const s = solo({ daily: ["noreg", "ci", "summit"], done: ["noreg"] });
  assert.ok(!s.players[0].quests.some(x => x.id === "noreg"));
  quiet(s);
  const log = steps(s, 30 * 70);
  assert.ok(!log.some(x => x.k === "quest" && x.q === "noreg"));
});

test("no regressions counts time without damage, and starts again when hurt", () => {
  const s = solo({ daily: ["noreg"] }); quiet(s);
  const p = s.players[0], e = p.quests.find(x => x.id === "noreg");
  steps(s, 30 * 30);
  assert.ok(e.n >= 29 && e.state === 0);
  p.hurtAt = s.t;
  steps(s, 30 * 10);
  assert.ok(e.n >= 29, "the count never goes back");
  steps(s, 30 * (e.goal - 12));
  assert.equal(e.state, 0, "it needs the full time in one go");
  steps(s, 30 * 3);
  assert.equal(e.state, 1);
});

test("pair programming and on call: only near a teammate", () => {
  const s = G.create({ seed: 3, length: 600, issues: ISSUES, daily: [], players: [{ id: "a", character: "qa" }, { id: "b", character: "backend" }] });
  quiet(s);
  for (const p of s.players) p.quests = [{ id: "pair", n: 0, goal: 5, state: 0, daily: false }, { id: "oncall", n: 0, goal: 1, state: 0, daily: false }];
  const [a, b] = s.players;
  b.x = 1000;
  steps(s, 30 * 6);
  assert.equal(a.quests[0].n, 0);
  b.x = a.x + 30; b.y = a.y;
  steps(s, 30 * 6);
  assert.equal(a.quests[0].state, 1);
  b.hp = 0; b.alive = false; b.revive = 0;
  steps(s, 30 * 3.2, x => { a.hp = a.maxHp; });
  assert.equal(b.alive, true);
  assert.equal(a.quests[1].state, 1, "a was on call");
  assert.equal(b.quests[1].state, 0);
});

test("ship it early fails at half time without a combined weapon", () => {
  const s = solo({ minutes: 10 }); quiet(s);
  const p = s.players[0];
  p.quests = [{ id: "early", n: 0, goal: 1, state: 0, daily: false }];
  s.t = 299; steps(s, 60);
  assert.equal(p.quests[0].state, 2);
});

test("bounties: a marked bug near each player; squashed in time it's an extra upgrade, else it gets away", () => {
  const s = solo(); quiet(s);
  s.players[0].weapons = {};
  s.nextBounty = 0;
  const log = steps(s, 1);
  const p = s.players[0], b = s.bugs.find(x => x.bounty === "a");
  assert.ok(b, "a bounty bug");
  assert.deepEqual(log.find(x => x.k === "bounty"), { k: "bounty", id: "a", state: 0, key: "CRW-20", summary: "Crash on save" });
  assert.ok(Math.hypot(b.x - p.x, b.y - p.y) > 300);
  assert.equal(p.bounty.id, b.id);
  G.hurt(s, b, 1e9, null);
  const done = s.events.filter(x => x.k === "bounty"); s.events = [];
  assert.deepEqual(done, [{ k: "bounty", id: "a", state: 1 }]);
  assert.equal(p.pending, 1);
  assert.equal(p.bounty, null);
  s.nextBounty = 0;
  steps(s, 1);
  const lost = steps(s, 30 * (Q.BOUNTY_TIME + 1), x => { x.players[0].hp = x.players[0].maxHp; });
  assert.ok(lost.some(x => x.k === "bounty" && x.state === 2));
  assert.equal(p.bounty, null);
  assert.ok(!s.bugs.some(x => x.bounty), "the bug stays, unmarked");
});

test("the Tech lead picks from four cards; the Pager waits for its unlock and zaps from bug to bug", () => {
  const s = solo({ character: "lead" }); quiet(s);
  s.players[0].pending = 1; steps(s, 1);
  assert.equal(s.players[0].choices.length, 4);
  const locked = solo().players[0], open = solo({ unlocked: { pager: true } }).players[0];
  assert.ok(!G.options(null, locked).out.some(c => c.id === "pager"));
  assert.ok(G.options(null, open).out.some(c => c.id === "pager"));
  const z = solo(); quiet(z);
  const p = z.players[0]; p.weapons = { pager: 1 };
  for (let i = 0; i < 4; i++) z.bugs.push({ id: 500 + i, kind: "swarm", x: 100 + i * 60, y: 0, r: 9, hp: 999, maxHp: 999, dmg: 0, speed: 0, xp: 1, slow: 0, blink: false, born: 0, dead: false, cd: {}, key: null });
  steps(z, 1);
  const st = G.weaponStats("pager", 1, p);
  assert.equal(z.bugs.filter(b => b.hp < 999).length, st.jumps + 1);
  assert.equal(z.shots.filter(sh => sh.kind === "pager").length, st.jumps + 1);
});

test("the end summary lists each player's quests", () => {
  const s = solo({ daily: ["ci"] });
  const sum = G.summary(s);
  assert.equal(sum.players[0].quests.length, 3);
  assert.ok(sum.players[0].quests.every(e => Q.QUESTS[e.id] && typeof e.goal === "number"));
});
