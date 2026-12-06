// Tests for Bug Swarm's career (career.js): credits, the upgrade shop, rank and priority unlocks; and how the game
// uses them (game.js). Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-swarm");
const C = require(path.join(dir, "career.js"));
const D = require(path.join(dir, "data.js"));
const G = require(path.join(dir, "game.js"));
const S = require(path.join(dir, "scores.js"));
const R = require(path.join(dir, "room.js"));

const ISSUES = { epics: [{ key: "CRW-1", summary: "x" }], tasks: [{ key: "CRW-2", summary: "y" }], bugs: [] };
const make = (o = {}, p = {}) => G.create({ seed: 7, length: 600, players: [{ id: "a", name: "Ana", character: "frontend", ...p }], issues: ISSUES, ...o });
const sum = (o = {}, me = {}) => ({ score: 5000, won: false, time: 300, length: 600, endless: false, tier: 0, bosses: 0, players: [{ id: "a", points: 1000, quests: [], ...me }], ...o });

test("every run pays credits, even a bad one; more for shipping, epics, quests and a higher priority", () => {
  const short = C.earn(sum({ time: 60 }, { points: 50 }), sum().players[0], 0, C.empty()).total;
  assert.ok(short > 0);
  const plain = C.earn(sum(), sum().players[0], 0, C.empty()).total;
  const good = C.earn(sum({ won: true, bosses: 2, time: 600 }, {}), { points: 1000, quests: [{ state: 1 }, { state: 1 }] }, 0, C.empty()).total;
  assert.ok(good > plain * 2, `${good} vs ${plain}`);
  const high = C.earn(sum(), sum().players[0], 2, C.empty());
  assert.equal(high.total, Math.round(plain * 1.7));
  assert.ok(high.parts.some(([what]) => /High priority/.test(what)));
  const greedy = C.earn(sum(), sum().players[0], 0, { ...C.empty(), upgrades: { greed: 3 } }).total;
  assert.equal(greedy, Math.round(plain * 1.3));
});

test("the shop: each rank costs more, some need a priority first, refunds give everything back", () => {
  let c = { ...C.empty(), credits: 1000 };
  assert.equal(C.cost("health", 0), 120);
  assert.equal(C.cost("health", 2), 360);
  c = C.buy(c, "health"); c = C.buy(c, "health");
  assert.equal(c.upgrades.health, 2);
  assert.equal(c.credits, 1000 - 120 - 240);
  assert.deepEqual(C.canBuy(c, "reroll"), { ok: false, why: "locked" });
  assert.deepEqual(C.canBuy({ ...c, credits: 0 }, "power"), { ok: false, why: "credits" });
  assert.deepEqual(C.canBuy({ ...c, upgrades: { reach: 3 } }, "reach"), { ok: false, why: "max" });
  assert.equal(C.buy({ ...c, credits: 0 }, "power").credits, 0);
  const back = C.refund(c);
  assert.equal(back.credits, 1000);
  assert.deepEqual(back.upgrades, {});
});

test("a stored career is checked, not trusted", () => {
  const c = C.load({ credits: -5, total: "x", unlocked: 99, upgrades: { health: 99, nope: 3, power: 2.7 } });
  assert.equal(c.credits, 0);
  assert.equal(c.total, 0);
  assert.equal(c.unlocked, C.TOP);
  assert.deepEqual(c.upgrades, { health: 5, power: 2 });
  assert.deepEqual(C.load(null), C.empty());
});

test("rank grows with the total score, Intern to Fellow", () => {
  assert.equal(C.grade(0).title, "Intern");
  assert.equal(C.grade(9999).title, "Intern");
  assert.equal(C.grade(10000).title, "Junior");
  assert.equal(C.grade(25000).k, 0.5);
  const top = C.grade(9e9);
  assert.equal(top.title, "Fellow"); assert.equal(top.next, null); assert.equal(top.k, 1);
  assert.equal(C.title(3), "Senior");
});

test("a shipped release of 10 minutes or more unlocks the next priority; so does holding 20 minutes unlimited", () => {
  const c = C.empty();
  assert.equal(C.finish(c, sum({ won: true, length: 300 }), "a", 0).unlocked, null, "5 minutes isn't enough");
  const r = C.finish(c, sum({ won: true, length: 600 }), "a", 0);
  assert.equal(r.unlocked, 1);
  assert.equal(r.career.unlocked, 1);
  assert.equal(r.career.runs, 1);
  assert.equal(r.career.total, 5000);
  assert.ok(r.career.credits > 0);
  assert.equal(C.finish(r.career, sum({ won: true, length: 600 }), "a", 0).unlocked, null, "Low again unlocks nothing new");
  assert.equal(C.finish(c, sum({ endless: true, time: 1250 }), "a", 0).unlocked, 1);
  assert.equal(C.finish({ ...c, unlocked: 4 }, sum({ won: true }), "a", 4).unlocked, null, "Blocker is the top");
  assert.equal(C.finish({ ...c, total: 9000 }, sum({ score: 2000 }), "a", 0).rankUp, "Junior");
});

test("upgrades bought between runs make the player stronger from the start", () => {
  const plain = make().players[0];
  const up = make({}, { meta: { health: 3, power: 2, haste: 1, reroll: 2, rollback: 1, fourth: 1, nope: 5, armor: 99 } }).players[0];
  assert.equal(up.maxHp, plain.maxHp + 30);
  assert.equal(up.hp, up.maxHp);
  assert.ok(G.weaponStats("linter", 1, up).dmg > G.weaponStats("linter", 1, plain).dmg * 1.09);
  assert.ok(G.stats(up).speed > G.stats(plain).speed);
  assert.equal(up.meta.armor, 3, "capped at its ranks");
  assert.equal(up.meta.nope, undefined);
  assert.equal(up.rerolls, 2);
  assert.equal(up.lives, 1);
});

test("reroll swaps the cards; the fourth card adds one; rollback gets you up once", () => {
  const s = make({}, { meta: { reroll: 1, fourth: 1, rollback: 1 } }), p = s.players[0];
  p.pending = 1;
  for (let i = 0; i < 3 && !p.choices; i++) G.step(s);
  assert.equal(p.choices.length, 4);
  assert.equal(G.reroll(s, "a"), true);
  assert.equal(p.rerolls, 0);
  assert.equal(p.choices.length, 4);
  assert.equal(G.reroll(s, "a"), false, "no rerolls left");
  // rollback: down once, straight back up at half health
  p.hp = 1; s.bugs.push({ id: 99, kind: "swarm", x: p.x, y: p.y, r: 8, hp: 1e6, maxHp: 1e6, dmg: 1e4, speed: 0, xp: 1, slow: 0, blink: false, born: 0, dead: false, cd: {}, hitAt: -9, timer: 99, timer2: 99 });
  G.step(s);
  assert.equal(p.alive, true);
  assert.equal(p.lives, 0);
  assert.ok(s.events.some(e => e.k === "rollback"));
  for (let i = 0; i < 30 && p.alive; i++) G.step(s);
  assert.equal(p.alive, false, "only once");
});

test("a higher priority: tougher, harder-hitting bugs, a better score and one more quest", () => {
  const low = make(), high = make({ tier: 2 });
  for (let i = 0; i < 90; i++) { G.step(low); G.step(high); }
  const hp = s => Math.max(...s.bugs.filter(b => b.kind === "swarm").map(b => b.maxHp));
  assert.ok(hp(high) > hp(low) * 1.5);
  assert.equal(high.tier, 2);
  assert.equal(high.players[0].quests.length, low.players[0].quests.length + 1);
  low.t = high.t = 100; low.kills = high.kills = 0;
  assert.equal(G.score(high), Math.floor(G.score(low) * 1.5));
  assert.equal(make({ tier: 99 }).tier, 4);
  assert.equal(G.summary(high).tier, 2);
});

test("story points picked up are counted, for credits", () => {
  const s = make(), p = s.players[0];
  s.gems.push({ id: 500, x: p.x, y: p.y, xp: 5, chest: false, pull: false });
  G.step(s);
  assert.equal(p.points, 5);
  assert.equal(G.summary(s).players[0].points, 5);
});

test("the score line carries priority and rank when above zero, and older lines still read", () => {
  const r = { score: 9000, minutes: 10, won: true, time: 600, kills: 100, team: 1, character: "qa", level: 20, tier: 3, grade: 2 };
  const l = S.line(r);
  assert.match(l, / level=20 tier=3 grade=2$/);
  assert.deepEqual(S.parse(l), r);
  assert.match(S.friendly(r, "QA"), /at Highest priority as QA/);
  assert.doesNotMatch(S.line({ ...r, tier: 0, grade: 0 }), /tier|grade/);
});

test("rooms carry the priority, each player's upgrades and rank, rerolls, and the run's result", () => {
  const start = R.read(JSON.stringify({ t: "start", at: 5, seed: 77, minutes: 10, tier: 3, labels: [], daily: [] }));
  assert.equal(start.tier, 3);
  assert.deepEqual(R.read(JSON.stringify({ t: "reroll" })), { t: "reroll" });
  const end = R.read(JSON.stringify({ t: "end", score: 5, won: false, time: 1300, length: 1200, endless: true, tier: 2, kills: 1, bosses: 0, players: [{ id: "acc-a", name: "A", character: "qa", level: 3, kills: 1, damage: 2, points: 77, quests: [] }] }));
  assert.equal(end.endless, true);
  assert.equal(end.tier, 2);
  assert.equal(end.players[0].points, 77);
  assert.deepEqual(R.upgrades({ health: 9, nope: 1, reroll: 2 }), { health: 5, reroll: 2 });
  assert.equal(R.grade(99), 7);
});

test("the leaderboard shows each person's latest rank, even from a line on another length", () => {
  const list = [
    { id: "a", name: "Ana", score: 900, minutes: 10, grade: 1, at: "2026-01-01" },
    { id: "a", name: "Ana", score: 300, minutes: 5, grade: 4, at: "2026-02-01" },
  ];
  assert.equal(S.board(list, 10)[0].grade, 4);
  assert.equal(S.board(list, 10)[0].score, 900);
});
