// Tests for Bug Swarm's team runs: the snapshot on the wire (net.js) and the room messages (room.js).
// Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-swarm");
const G = require(path.join(dir, "game.js"));
const N = require(path.join(dir, "net.js"));
const R = require(path.join(dir, "room.js"));

const ISSUES = { epics: [{ key: "CRW-1", summary: "Payments rewrite" }], tasks: [{ key: "CRW-10", summary: "CSV export" }], bugs: [{ key: "CRW-20", summary: "Crash on save" }] };
const players = [{ id: "acc-a", name: "Ana", character: "qa" }, { id: "acc-b", name: "Bo", character: "devops" }];

function played(seconds) {
  const s = G.create({ seed: 9, length: 120, players, issues: ISSUES, unlocked: { deploy: true } });
  const log = [];
  for (let i = 0; i < seconds * 30; i++) { s.players.forEach(p => { p.hp = p.maxHp; if (p.choices) G.pick(s, p.id, 0); }); G.step(s); log.push(...s.events); s.events = []; }
  return { s, log };
}

test("a snapshot packs into whole numbers and reads back as the same view", () => {
  const { s } = played(64);
  const labels = N.labelsOf(ISSUES);
  s.players[0].pending = 1; G.step(s);
  const v = N.view(s, labels);
  const wire = JSON.stringify(N.pack(v));
  const back = N.unpack(R.read(wire).raw, { "acc-a": "Ana", "acc-b": "Bo" });
  assert.equal(back.players.length, 2);
  assert.equal(back.players[0].name, "Ana");
  assert.equal(back.players[0].level, v.players[0].level);
  assert.deepEqual(back.players[0].weapons, v.players[0].weapons);
  assert.deepEqual(back.players[0].choices.map(c => c.id), v.players[0].choices.map(c => c.id));
  assert.equal(back.bugs.length, v.bugs.length);
  for (let i = 0; i < v.bugs.length; i++) {
    assert.equal(back.bugs[i].id, v.bugs[i].id);
    assert.equal(back.bugs[i].kind, v.bugs[i].kind);
    assert.ok(Math.abs(back.bugs[i].x - v.bugs[i].x) <= 0.5);
  }
  const boss = back.bugs.find(b => b.kind === "boss");
  assert.ok(boss, "the boss came at half time");
  assert.equal(labels[boss.label - 1].key, "CRW-1");
  assert.equal(back.gems.length, v.gems.length);
  assert.ok(Math.abs(back.t - s.t) < 0.06);
});

test("a busy snapshot stays well under the message limit", () => {
  const { s } = played(110);
  const wire = JSON.stringify(N.pack(N.view(s, N.labelsOf(ISSUES))));
  assert.ok(wire.length < 40000, "snapshot is " + wire.length + " characters with " + s.bugs.length + " bugs");
  assert.ok(R.read(wire), "it reads back");
});

test("events travel with the snapshot, hits capped", () => {
  const s = G.create({ seed: 1, length: 300, players, issues: ISSUES });
  s.events = [...Array(50)].map((_, i) => ({ k: "hit", x: i, y: 0, n: 5 })).concat([{ k: "boss", key: "CRW-1", summary: "Payments rewrite", final: true }, { k: "level", id: "acc-a", level: 3 }]);
  const back = N.unpack(N.pack(N.view(s, [])), {});
  assert.equal(back.events.filter(e => e.k === "hit").length, 24);
  assert.deepEqual(back.events.find(e => e.k === "boss"), { k: "boss", key: "CRW-1", summary: "Payments rewrite", final: true });
  assert.deepEqual(back.events.find(e => e.k === "level"), { k: "level", id: "acc-a", level: 3 });
});

test("broken snapshots are cut down, not trusted", () => {
  const back = N.unpack({ s: "x", p: [["acc-a", 1e12, 0, 1, -5, 0, 1, 0, 0, 0, 0, 0, 0, [99], "no", 0, [[7, "nuke", 99]]], [42]], b: [1, 999, 0, 0, 5, 50, 0, 2, 0, 3, 4, 500, 100, 0], x: [99, 0, 0, 0, 0, 0], e: [[99], "x"] }, {});
  assert.equal(back.players.length, 1);
  assert.equal(back.players[0].x, 1e7);
  assert.equal(back.players[0].hp, 0);
  assert.deepEqual(back.players[0].weapons, { linter: 8 });
  assert.equal(back.players[0].choices, null);
  assert.equal(back.bugs.length, 1);
  assert.equal(back.bugs[0].r, 80);
  assert.equal(back.shots.length, 0);
  assert.equal(back.events.length, 0);
  assert.equal(N.unpack(null), null);
});

test("guests see bugs slide between snapshots, and their own player never slides back", () => {
  const a = { t: 1, bugs: [{ id: 1, x: 0, y: 0 }], players: [{ id: "me", x: 0, y: 0 }, { id: "o", x: 0, y: 0 }] };
  const b = { t: 2, bugs: [{ id: 1, x: 10, y: 20 }, { id: 2, x: 5, y: 5 }], players: [{ id: "me", x: 100, y: 0 }, { id: "o", x: 100, y: 0 }] };
  const v = N.blend(a, b, 0.5, "me");
  assert.deepEqual([v.bugs[0].x, v.bugs[0].y, v.bugs[1].x], [5, 10, 5]);
  assert.equal(v.players.find(p => p.id === "o").x, 50);
  assert.equal(v.players.find(p => p.id === "me").x, 100);
  assert.equal(v.t, 1.5);
});

test("a guest's own position moves them, but no further than a moment's run", () => {
  const s = G.create({ seed: 1, length: 300, players, issues: ISSUES });
  const start = s.players[1].x;
  G.place(s, "acc-b", start + 30, s.players[1].y, 1, 0);
  assert.ok(Math.abs(s.players[1].x - (start + 30)) < 1e-9);
  assert.equal(s.players[1].dx, 1);
  const x0 = s.players[1].x;
  G.place(s, "acc-b", x0 + 5000, 0, 1, 0);
  assert.ok(s.players[1].x - x0 <= G.stats(s.players[1]).speed * 0.6 + 1e-6);
  s.players[1].alive = false;
  const x1 = s.players[1].x;
  G.place(s, "acc-b", x1 + 50, 0, 1, 0);
  assert.equal(s.players[1].x, x1);
});

test("room messages: the host's length, start with the issue names, inputs, picks and the end", () => {
  assert.deepEqual(R.read(JSON.stringify({ t: "setup", minutes: 15 })), { t: "setup", minutes: 15, tier: 0 });
  assert.equal(R.read(JSON.stringify({ t: "setup", minutes: 15, tier: 9 })).tier, 4);
  assert.equal(R.read(JSON.stringify({ t: "setup", minutes: 7 })).minutes, 10);
  const start = R.read(JSON.stringify({ t: "start", at: 5, seed: 77, minutes: 5, labels: [{ key: "CRW-1", summary: "x" }, { nope: 1 }] }));
  assert.deepEqual(start.labels, [{ key: "CRW-1", summary: "x" }]);
  assert.deepEqual(R.read(JSON.stringify({ t: "input", x: 3, y: 4, dx: 9, dy: -0.5 })), { t: "input", x: 3, y: 4, dx: 1, dy: -0.5 });
  assert.equal(R.read(JSON.stringify({ t: "pick", i: 7 })).i, 3, "up to four cards (Tech lead)");
  const end = R.read(JSON.stringify({ t: "end", score: 1234, won: true, time: 300, length: 300, kills: 900, bosses: 2, players: [{ id: "acc-a", name: "Ana", character: "hacker", level: 20 }] }));
  assert.equal(end.players[0].character, "frontend");
  assert.equal(end.won, true);
  assert.equal(R.read(JSON.stringify({ t: "hello", name: "Bo", character: "devops" })).character, "devops");
  assert.equal(R.roomKey("ab12cd"), "bugswarm.room.ab12cd");
});

test("the invite says it's a Bug Swarm run", () => {
  const parts = R.inviteComment("Ana", [{ accountId: "acc-b", name: "Bo" }]).body.content[0].content;
  assert.equal(parts.at(-1).text, " to a Bug Swarm run. Open Bug Swarm in Crew and press Join room.");
});

test("enemy shots, hit flashes, wind-ups, a hurt player and the new events reach guests", () => {
  const s = G.create({ seed: 5, length: 300, players, issues: ISSUES });
  s.t = 10;
  s.bugs.push({ id: 7, kind: "nullptr", x: 100, y: 50, r: 10, hp: 5, maxHp: 10, blink: false, slow: 0, hitAt: 9.95, charge: true, key: null });
  s.foes.push({ id: 8, x: 40.4, y: -12.6, vx: 0, vy: 0, r: 6, dmg: 5, life: 2 });
  s.players[0].hurtAt = 9.9;
  s.events = [{ k: "tp", x: 1, y: 2, x2: 30, y2: 40 }, { k: "wave" }, { k: "summon", x: 5, y: 6 }];
  const back = N.unpack(R.read(JSON.stringify(N.pack(N.view(s, [])))).raw, {});
  assert.deepEqual([back.bugs[0].kind, back.bugs[0].hit, back.bugs[0].charge], ["nullptr", true, true]);
  assert.deepEqual(back.foes, [{ x: 40, y: -13, r: 6 }]);
  assert.deepEqual(back.players.map(p => p.hurt), [true, false]);
  assert.deepEqual(back.events, [{ k: "tp", x: 1, y: 2, x2: 30, y2: 40 }, { k: "wave" }, { k: "summon", x: 5, y: 6 }]);
});

test("quests, bounties and four cards reach guests; the profile and start carry the day's quests", () => {
  const s = G.create({ seed: 5, length: 600, players: [{ id: "acc-a", name: "Ana", character: "lead" }, { id: "acc-b", name: "Bo", character: "qa" }], issues: ISSUES, daily: ["ci", "noreg", "summit"] });
  s.t = 120;
  const a = s.players[0];
  a.quests[0].n = 2; a.quests[1].state = 1;
  a.choices = [{ type: "weapon", id: "linter", level: 2 }, { type: "passive", id: "coffee", level: 1 }, { type: "passive", id: "desk", level: 1 }, { type: "weapon", id: "pager", level: 1 }];
  s.bugs.push({ id: 77, kind: "flaky", x: 1, y: 2, r: 13, hp: 50, maxHp: 50, blink: false, slow: 0, key: "CRW-20", bounty: "acc-a" });
  a.bounty = { id: 77, until: 150.5 };
  s.events = [{ k: "quest", id: "acc-a", q: "ci", daily: true }, { k: "bounty", id: "acc-a", state: 0, key: "CRW-20", summary: "Crash on save" }];
  const back = N.unpack(R.read(JSON.stringify(N.pack(N.view(s, N.labelsOf(ISSUES))))).raw, {});
  const p = back.players[0];
  assert.deepEqual(p.quests, a.quests.map(e => ({ id: e.id, n: e.n, goal: e.goal, state: e.state, daily: e.daily })));
  assert.deepEqual(p.bounty, { id: 77, left: 30.5 });
  assert.equal(p.choices.length, 4);
  assert.equal(back.players[1].bounty, null);
  assert.deepEqual([back.bugs[0].kind, back.bugs[0].bounty], ["flaky", true]);
  assert.deepEqual(back.events, s.events);
  const hello = R.read(JSON.stringify({ t: "hello", name: "Bo", character: "lead", pager: true, done: ["ci", "DROP TABLE", 5] }));
  assert.deepEqual([hello.character, hello.pager, hello.done], ["lead", true, ["ci"]]);
  assert.deepEqual(R.read(JSON.stringify({ t: "start", at: 1, seed: 2, minutes: 5, labels: [], daily: ["ci", "noreg", "summit", "extra"] })).daily, ["ci", "noreg", "summit"]);
  const end = R.read(JSON.stringify({ t: "end", score: 1, players: [{ id: "acc-a", name: "Ana", quests: [{ id: "ci", n: 30, goal: 30, state: 1, daily: true }, { id: 9 }] }] }));
  assert.deepEqual(end.players[0].quests, [{ id: "ci", n: 30, goal: 30, state: 1, daily: true }]);
});

test("pickups, a freeze and an unlimited run reach the guests", () => {
  const s = G.create({ seed: 3, length: 0, endless: true, pickups: false, players: [{ id: "acc-a", name: "Ana", character: "frontend" }], issues: ISSUES });
  s.gems.push({ id: 1, x: 10, y: 20, xp: 0, chest: false, item: "sync", until: Infinity });
  s.frozenUntil = 3;
  s.events.push({ k: "item", id: "acc-a", item: "hotfix", x: 5, y: 6 });
  const back = N.unpack(R.read(JSON.stringify(N.pack(N.view(s, [])))).raw, {});
  assert.equal(back.endless, true);
  assert.equal(back.frozen, true);
  assert.deepEqual(back.gems.find(g => g.item), { x: 10, y: 20, xp: 0, chest: false, item: "sync" });
  assert.deepEqual(back.events.find(e => e.k === "item"), { k: "item", id: "acc-a", item: "hotfix", x: 5, y: 6 });
  const plain = N.unpack(N.pack(N.view(G.create({ seed: 3, length: 300, players: [{ id: "a", name: "A", character: "qa" }], issues: ISSUES }), [])), {});
  assert.equal(plain.endless, false);
  assert.equal(plain.frozen, false);
});
