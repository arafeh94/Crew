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

// a bug for the tests: where you put it, as tough and as hard-hitting as you say
const bugAt = (s, x, y, o = {}) => { const b = { id: s.nextId++, kind: "swarm", x, y, r: 8, hp: 1e6, maxHp: 1e6, dmg: 0, speed: 0, xp: 1, slow: 0, blink: false, born: 0, dead: false, cd: {}, hitAt: -9, timer: 99, timer2: 99, ...o }; s.bugs.push(b); return b; };

test("at least 30 lasting upgrades, each in a section, with a note, ranks, a cost and its own icon colour", () => {
  const ids = Object.keys(D.UPGRADES), groups = ["Attack", "Defence", "Movement and pickups", "Level-ups", "Career"];
  assert.ok(ids.length >= 30, `${ids.length} upgrades`);
  for (const id of ids) {
    const u = D.UPGRADES[id];
    assert.ok(groups.includes(u.group), id);
    assert.ok(u.name && u.note && u.ranks >= 1 && u.cost > 0 && u.per > 0 && u.icon, id);
    assert.ok(!u.needs || u.needs <= C.TOP, id);
  }
  // the shop lists each section once, in order
  const order = ids.map(id => D.UPGRADES[id].group).filter((g, i, a) => g !== a[i - 1]);
  assert.deepEqual(order, groups);
});

test("Precision and Brutality: some hits are critical, and they hit harder", () => {
  const s = make({}, { meta: { crit: 5, brutal: 3 } }), b = bugAt(s, 400, 0);
  for (let i = 0; i < 400; i++) G.hurt(s, b, 10, "a");
  const crits = s.events.filter(e => e.k === "hit" && e.c);
  assert.ok(crits.length > 30 && crits.length < 95, `${crits.length} crits`);
  assert.equal(crits[0].n, Math.round(10 * (1.5 + 0.45)));
  const plain = make(), b2 = bugAt(plain, 400, 0);
  for (let i = 0; i < 50; i++) G.hurt(plain, b2, 10, "a");
  assert.equal(plain.events.filter(e => e.c).length, 0);
});

test("Finisher hurts weak bugs more; Giant slayer hurts tasks and epics more", () => {
  const s = make({}, { meta: { execute: 5, apex: 5 } }), p = s.players[0];
  const weak = bugAt(s, 400, 0, { hp: 100, maxHp: 1000 });
  G.hurt(s, weak, 10, "a");
  assert.equal(weak.hp, 85);
  const task = bugAt(s, 400, 80, { kind: "miniboss", hp: 1000, maxHp: 1000 });
  G.hurt(s, task, 10, "a");
  assert.equal(task.hp, 987);
  assert.equal(p.damage, 15 + 13);
});

test("Pierce: darts go through one more bug, ducks bounce once more; Scope makes areas bigger", () => {
  const plain = make().players[0], up = make({}, { meta: { pierce: 1, scope: 5 } }).players[0];
  assert.equal(G.weaponStats("linter", 1, up).pierce, G.weaponStats("linter", 1, plain).pierce + 1);
  assert.equal(G.weaponStats("duck", 1, up).bounces, G.weaponStats("duck", 1, plain).bounces + 1);
  assert.ok(Math.abs(G.stats(up).area - G.stats(plain).area * 1.2) < 1e-9);
});

test("Barrier soaks damage first and comes back; Thorns hurt what touches you", () => {
  const s = make({}, { meta: { barrier: 3, thorns: 5 } }), p = s.players[0];
  assert.equal(p.shield, 30);
  const b = bugAt(s, p.x, p.y, { dmg: 60 });
  G.step(s);
  assert.equal(p.hp, p.maxHp, "the shield took it");
  assert.ok(p.shield < 30);
  assert.equal(b.maxHp - b.hp, 75 * 0.5, "one thorns beat");
  b.dead = true; s.bugs = s.bugs.filter(x => !x.dead);
  for (let i = 0; i < 9 * 30; i++) G.step(s);
  assert.equal(p.shield, 30, "back after 8 seconds unhurt");
});

test("Panic button: under 20% health, the bugs are pushed back and you're safe for 2 seconds, once a rank", () => {
  const s = make({}, { meta: { mercy: 1 } }), p = s.players[0];
  p.hp = p.maxHp * 0.205;
  const b = bugAt(s, p.x, p.y, { dmg: 60 });
  G.step(s);
  assert.equal(p.mercy, 0);
  assert.ok(s.events.some(e => e.k === "mercy"));
  assert.ok(Math.hypot(b.x - p.x, b.y - p.y) > 100, "pushed back");
  const hp = p.hp;
  b.x = p.x; b.y = p.y; b.stun = 0;
  G.step(s);
  assert.equal(p.hp, hp, "safe for now");
});

test("Head start and Toolbox: a run starts levels up, with a second tool", () => {
  const p = make({}, { meta: { headstart: 2, toolbox: 1 } }).players[0];
  assert.equal(p.level, 3);
  assert.equal(p.pending, 2);
  assert.equal(Object.keys(p.weapons).length, 2);
  for (const id of Object.keys(p.weapons)) assert.ok(!D.WEAPONS[id].unlock || id === "linter", id);
});

test("Jackpot: some merged PRs give two upgrades; Spoils: tasks drop story points too", () => {
  const s = make({}, { meta: { jackpot: 5 } }), p = s.players[0];
  for (let i = 0; i < 200; i++) s.gems.push({ id: s.nextId++, x: p.x, y: p.y, xp: 0, chest: true, pull: false });
  G.step(s);
  assert.ok(p.pending > 225 && p.pending < 290, `${p.pending} upgrades from 200 PRs`);
  const t = make({}, { meta: { spoils: 5 } }), task = bugAt(t, 500, 0, { kind: "miniboss", hp: 1, maxHp: 320 });
  G.hurt(t, task, 999, "a");
  assert.ok(t.gems.some(g => !g.chest && !g.item && g.xp === D.BUGS.miniboss.xp));
});

test("Momentum after a story point; Second wind heals at a level-up", () => {
  const s = make({}, { meta: { impulse: 5, vitalize: 5 } }), p = s.players[0];
  p.hp = 10;
  s.gems.push({ id: s.nextId++, x: p.x, y: p.y, xp: 50, chest: false, pull: false });
  G.step(s);
  assert.ok(p.rushUntil > s.t);
  assert.ok(p.hp >= 10 + 15, `${p.hp}`);
});

test("All-rounder, Recovery and Crunch change the stats; Overachiever and Crunch pay more credits", () => {
  const plain = make().players[0], up = make({}, { meta: { allround: 5, recovery: 5, crunch: 3 } }).players[0];
  const a = G.stats(plain), b = G.stats(up);
  assert.ok(Math.abs(b.maxHp - a.maxHp * 1.15) < 1e-9);
  assert.ok(Math.abs(b.regen - (a.regen + 1.5)) < 1e-9);
  assert.ok(Math.abs(b.xp - a.xp * 1.15 * 1.24) < 1e-9);
  assert.ok(Math.abs(b.guard - a.guard * 1.15) < 1e-9);
  const me = { points: 0, quests: [{ state: 1 }, { state: 1 }] }, run = sum({ time: 0 }, me);
  assert.equal(C.earn(run, me, 0, { ...C.empty(), upgrades: { quester: 3 } }).total, 2 * (25 + 45));
  assert.equal(C.earn(run, me, 0, { ...C.empty(), upgrades: { crunch: 3 } }).total, Math.round(50 * 1.24));
});
