// Tests for Bug Swarm's simulation (game.js, data.js). Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-swarm");
const G = require(path.join(dir, "game.js"));
const D = require(path.join(dir, "data.js"));

const ISSUES = {
  epics: [{ key: "CRW-1", summary: "Payments rewrite" }, { key: "CRW-2", summary: "New onboarding" }],
  tasks: [{ key: "CRW-10", summary: "Add CSV export" }],
  bugs: [{ key: "CRW-20", summary: "Login button does nothing" }, { key: "CRW-21", summary: "Crash on save" }],
};
const run = (o = {}) => G.create({ seed: 42, length: 300, players: [{ id: "a", name: "Ana", character: "frontend" }], issues: ISSUES, ...o });
/** Plays `seconds`; each(s) runs before every step, and the events every step raised are collected into s.log. */
const steps = (s, seconds, each) => {
  s.log = s.log || [];
  for (let i = 0; i < seconds * 30 && !s.over; i++) { if (each) each(s, i); G.step(s); s.log.push(...s.events); s.events = []; }
};

/** A simple bot: runs away from the nearest bugs and takes the first card. */
function bot(s) {
  for (const p of s.players) {
    if (!p.alive) continue;
    let fx = 0, fy = 0;
    for (const b of s.bugs) { const dx = p.x - b.x, dy = p.y - b.y, d2 = dx * dx + dy * dy + 1; if (d2 < 250 * 250) { fx += dx / d2; fy += dy / d2; } }
    const len = Math.hypot(fx, fy);
    G.input(s, p.id, len ? fx / len : 0, len ? fy / len : 0);
    if (p.choices) G.pick(s, p.id, 0);
  }
}

test("the same seed and inputs play the same run", () => {
  const a = run(), b = run();
  steps(a, 40, bot); steps(b, 40, bot);
  assert.equal(a.kills, b.kills);
  assert.equal(a.bugs.length, b.bugs.length);
  assert.deepEqual(a.players[0].weapons, b.players[0].weapons);
  assert.ok(Math.abs(a.players[0].x - b.players[0].x) < 1e-9);
});

test("each developer starts with their own weapon and health", () => {
  for (const [id, c] of Object.entries(D.CHARACTERS)) {
    const s = run({ players: [{ id: "a", character: id }] });
    assert.deepEqual(s.players[0].weapons, { [c.start]: 1 }, id);
    assert.equal(s.players[0].hp, c.hp, id);
  }
  assert.equal(run({ players: [{ id: "a", character: "hacker" }] }).players[0].character, "frontend");
});

test("weapons fire by themselves and bugs die, dropping story points", () => {
  const s = run();
  steps(s, 30, bot);
  assert.ok(s.kills > 5, "kills: " + s.kills);
  assert.ok(s.gems.length > 0 || s.players[0].xp > 0 || s.players[0].level > 1, "kills drop story points");
});

test("levelling up offers three cards without pausing, and a pick applies", () => {
  const s = run();
  const p = s.players[0];
  p.pending = 1;
  G.step(s);
  assert.equal(p.choices.length, 3);
  const t = s.t;
  G.step(s);
  assert.ok(s.t > t, "the game carries on while cards are open");
  const card = p.choices[0];
  assert.ok(G.pick(s, "a", 0));
  if (card.type === "weapon") assert.equal(p.weapons[card.id], card.level);
  if (card.type === "passive") assert.equal(p.passives[card.id], card.level);
  assert.equal(p.choices, null);
  assert.equal(G.pick(s, "a", 0), false);
});

test("deploy strikes stay locked until unlocked, unless you play DevOps", () => {
  const offered = s => { const { out } = G.options(s, s.players[0]); return out.some(c => c.id === "deploy"); };
  assert.equal(offered(run()), false);
  assert.equal(offered(run({ unlocked: { deploy: true } })), true);
  assert.equal(run({ players: [{ id: "a", character: "devops" }] }).players[0].weapons.deploy, 1);
});

test("a level 8 weapon with its upgrade combines into its evolution", () => {
  const s = run();
  const p = s.players[0];
  p.weapons.linter = D.MAX_WEAPON;
  p.passives.monitor = 1;
  const { evolve } = G.options(s, p);
  assert.deepEqual(evolve.map(e => e.id), ["analysis"]);
  p.pending = 1; G.step(s);
  assert.equal(p.choices[0].type, "evolve");
  G.pick(s, "a", 0);
  assert.ok(p.evolved.analysis);
  assert.equal(G.weaponStats("linter", 8, p).pierce, 99);
});

test("epics come as bosses at half time and the end, tasks as mini-bosses, bugs carry real keys", () => {
  const s = run({ length: 120 });
  steps(s, 121, st => { bot(st); st.players.forEach(p => p.hp = p.maxHp); });
  const bosses = s.log.filter(e => e.k === "boss");
  assert.deepEqual(bosses.map(e => [e.key, e.final]), [["CRW-1", false], ["CRW-2", true]]);
  assert.equal(s.log.find(e => e.k === "miniboss").key, "CRW-10");
  assert.ok(s.log.some(e => e.k === "kill" && (e.key === "CRW-20" || e.key === "CRW-21")) || s.bugs.some(b => b.key === "CRW-20" || b.key === "CRW-21"));
});

test("without Jira issues, bosses still come with made-up names", () => {
  const s = run({ issues: null, length: 60 });
  steps(s, 31, st => { for (const p of st.players) p.hp = p.maxHp; });
  assert.equal(s.log.find(e => e.k === "boss").summary, "Legacy monolith");
});

test("killing the final boss wins the run", () => {
  const s = run({ length: 60 });
  steps(s, 61, st => { for (const p of st.players) p.hp = p.maxHp; });
  const final = s.bugs.find(b => b.final);
  assert.ok(final, "the final boss is out");
  final.hp = 1;
  final.x = s.players[0].x + 80; final.y = s.players[0].y;
  steps(s, 5, st => { st.bugs = st.bugs.filter(b => b === final); st.spawnDebt = 0; st.players.forEach(p => p.hp = p.maxHp); });
  assert.ok(s.over && s.won);
  assert.ok(G.summary(s).score >= 3000);
});

test("a downed player gets back up when a teammate stands beside them for 3 seconds", () => {
  const s = run({ players: [{ id: "a", character: "frontend" }, { id: "b", character: "backend" }] });
  const [a, b] = s.players;
  a.alive = false; a.hp = 0;
  b.x = a.x + 20; b.y = a.y;
  s.bugs = [];
  steps(s, 2, st => { st.bugs = []; });
  assert.equal(a.alive, false);
  steps(s, 1.2, st => { st.bugs = []; });
  assert.equal(a.alive, true);
  assert.equal(a.hp, a.maxHp / 2);
});

test("the run ends when everyone is down", () => {
  const s = run();
  s.players[0].hp = 0.01;
  steps(s, 60);
  assert.ok(s.over);
  assert.equal(s.won, false);
});

test("more players means more bugs and tougher bosses", () => {
  const solo = run(), team = run({ players: ["a", "b", "c", "d"].map(id => ({ id, character: "frontend" })) });
  steps(solo, 20, st => st.players.forEach(p => p.hp = p.maxHp));
  steps(team, 20, st => st.players.forEach(p => p.hp = p.maxHp));
  assert.ok(team.bugs.length + team.kills > (solo.bugs.length + solo.kills) * 1.8);
});

test("story points go to whoever is closest", () => {
  const s = run({ players: [{ id: "a", character: "frontend" }, { id: "b", character: "frontend" }] });
  s.players[0].x = 0; s.players[1].x = 400;
  s.players[0].y = s.players[1].y = 0;
  s.players.forEach(p => p.weapons = {});
  s.gems.push({ id: 999, x: 405, y: 0, xp: 3, chest: false });
  steps(s, 0.5, st => { st.bugs = []; st.spawnDebt = 0; });
  assert.equal(s.players[1].xp, 3);
  assert.equal(s.players[0].xp, 0);
});

test("a bot survives the opening minutes with every developer", () => {
  for (const character of Object.keys(D.CHARACTERS)) {
    const s = run({ players: [{ id: "a", character }], length: 600 });
    steps(s, 120, bot);
    assert.ok(!s.over, character + " went down in the first two minutes");
  }
});

test("bugs never pile past the cap, and a long run stays quick", () => {
  const s = run({ length: 300 });
  const t0 = Date.now();
  steps(s, 300, st => { bot(st); st.players.forEach(p => p.hp = p.maxHp); assert.ok(st.bugs.length <= 390); });
  assert.ok(Date.now() - t0 < 15000, "5 minutes of play took " + (Date.now() - t0) + " ms");
});

test("an unlimited run: no release, an epic every 10 minutes that never ends it, and it keeps getting harder", () => {
  assert.ok(D.LENGTHS.includes(0));
  const s = run({ endless: true, length: 0 });
  assert.equal(s.endless, true);
  const keep = x => { const p = x.players[0]; p.hp = p.maxHp; p.alive = true; bot(x); };
  steps(s, 1260, keep);
  assert.equal(s.over, false);
  const bosses = s.log.filter(e => e.k === "boss");
  assert.equal(bosses.length, 2);
  assert.ok(bosses.every(e => !e.final));
  assert.ok(s.log.filter(e => e.k === "wave").length >= 2, "sprint reviews keep coming");
  // killing the bosses doesn't end it
  for (const b of s.bugs) if (b.kind === "boss") b.hp = 0;
  steps(s, 5, keep);
  assert.equal(s.over, false);
  // the same new bug, at 20 minutes and at 40: tougher later (a 20-minute run would stop climbing)
  const swarmAt = t => { const x = run({ endless: true }); x.t = t; steps(x, 2, keep); return Math.max(...x.bugs.filter(q => q.kind === "swarm").map(q => q.maxHp)); };
  assert.ok(swarmAt(2400) > swarmAt(1200) * 1.3, "bugs are tougher at 40 minutes than at 20");
  const sum = G.summary(s);
  assert.equal(sum.endless, true);
  assert.equal(sum.won, false);
});
