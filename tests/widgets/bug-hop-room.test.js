// Tests for Bug Hop's race rooms (what goes on the Jira task and what players send). Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "bug-hop");
const R = require(path.join(dir, "room.js"));
const G = require(path.join(dir, "game.js"));

const NOW = Date.UTC(2026, 11, 4, 18);
const SDP = "v=0\r\no=- 1 2 IN IP4 127.0.0.1\r\n";
const room = { id: "ab12cd", host: { id: "acc-host", name: "Mohamad Arafeh" }, invited: ["acc-rana"], state: "open", at: NOW, answers: {} };

test("room ids and property keys", () => {
  assert.match(R.newId(), /^[a-z0-9]{6}$/);
  assert.equal(R.roomKey("ab12cd"), "bughop.room.ab12cd");
  assert.equal(R.joinKey("ab12cd", "712020:5f1e-aa"), "bughop.join.ab12cd.712020_5f1e-aa");
  assert.equal(R.roomOf("bughop.room.ab12cd"), "ab12cd");
  assert.equal(R.roomOf("bughop.join.ab12cd.x"), null);
  assert.ok(R.isJoin("bughop.join.ab12cd.acc", "ab12cd"));
  assert.ok(!R.isJoin("bughop.join.zz12cd.acc", "ab12cd"));
});

test("a room goes onto the task and comes back the same", () => {
  const back = R.readRoom(JSON.parse(JSON.stringify(R.roomDoc({ ...room, answers: { "acc-rana": { nonce: "n1n1n1", answer: { type: "answer", sdp: SDP } } } }))), NOW + 1000);
  assert.equal(back.id, "ab12cd");
  assert.equal(back.host.name, "Mohamad Arafeh");
  assert.deepEqual(back.invited, ["acc-rana"]);
  assert.equal(back.answers["acc-rana"].answer.sdp, SDP);
});

test("a stale, closed or broken room is no room", () => {
  const doc = R.roomDoc(room);
  assert.equal(R.readRoom(doc, NOW + R.STALE + 1), null);
  assert.equal(R.readRoom({ ...doc, state: "closed" }, NOW), null);
  assert.equal(R.readRoom({ ...doc, id: "../../x" }, NOW), null);
  assert.equal(R.readRoom({ ...doc, host: { id: "bad id!", name: "x" } }, NOW), null);
  assert.equal(R.readRoom("nope", NOW), null);
  // A bad answer is dropped, the room kept.
  const r = R.readRoom({ ...doc, answers: { "acc-rana": { nonce: "n", answer: { type: "offer", sdp: SDP } }, "acc-ali": { nonce: "n", refused: "full" } } }, NOW);
  assert.deepEqual(Object.keys(r.answers), ["acc-ali"]);
});

test("joins: checked, hopper names only from the list's shape", () => {
  const j = R.readJoin(R.joinDoc({ name: "Rana", character: "python", nonce: "q1w2e3", offer: { type: "offer", sdp: SDP }, at: NOW }), NOW);
  assert.deepEqual([j.name, j.character, j.nonce], ["Rana", "python", "q1w2e3"]);
  assert.equal(R.readJoin({ ...R.joinDoc({ name: "x", character: "<img>", nonce: "q1w2e3", offer: { type: "offer", sdp: SDP }, at: NOW }) }, NOW).character, "ducky");
  assert.equal(R.readJoin({ v: 1, nonce: "q1w2e3", offer: { type: "offer", sdp: "x" }, at: NOW }, NOW), null);
});

test("invites: open rooms that name me, newest first, never my own", () => {
  const a = R.readRoom(R.roomDoc(room), NOW), b = R.readRoom(R.roomDoc({ ...room, id: "zz99zz", at: NOW + 5 }), NOW);
  const mine = R.readRoom(R.roomDoc({ ...room, id: "mm11mm", host: { id: "acc-rana", name: "Rana" } }), NOW);
  const playing = R.readRoom(R.roomDoc({ ...room, id: "pp11pp", state: "playing" }), NOW);
  assert.deepEqual(R.invitesFor([a, b, mine, playing, null], "acc-rana").map(r => r.id), ["zz99zz", "ab12cd"]);
  assert.deepEqual(R.invitesFor([a], "acc-ali"), []);
});

test("the invite comment @mentions everyone invited", () => {
  const c = R.inviteComment("Mohamad", [{ accountId: "a1", name: "Rana" }, { accountId: "a2", name: "Ali" }, { accountId: "a3", name: "Sara" }]);
  const parts = c.body.content[0].content;
  assert.deepEqual(parts.filter(p => p.type === "mention").map(p => p.attrs), [{ id: "a1", text: "@Rana" }, { id: "a2", text: "@Ali" }, { id: "a3", text: "@Sara" }]);
  assert.equal(parts.filter(p => p.type === "text").map(p => p.text).join("|"), "\u{1F41B} Mohamad invited |, | and | to a Bug Hop race. Open Bug Hop in Crew and press Join room.");
});

test("a lane goes over the network and comes back drawable", () => {
  const s = G.create({ seed: 7, character: "java" });
  G.start(s);
  for (let i = 0; i < 400; i++) G.step(s, 1 / 60, { jump: i % 50 === 0, pressed: i % 50 === 0 });
  const back = R.readSnap(JSON.parse(JSON.stringify(R.snap(s, "java"))), G.KINDS);
  assert.equal(back.character, "java");
  assert.equal(back.score, s.score);
  assert.equal(back.obs.length, Math.min(10, s.obs.length));
  for (const [i, o] of back.obs.entries()) {
    assert.equal(o.kind, s.obs[i].kind);
    assert.equal(o.h, G.KINDS[o.kind].h);
    assert.ok(Math.abs(o.x - s.obs[i].x) <= 0.5);
  }
});

test("a lane from someone else can't break the page", () => {
  const v = R.readSnap({ c: "../x", s: -5, l: 99, y: "high", o: [[9, 0], "x", [1, 1e12, "<b>KEY-1</b>".repeat(9), 7, 2, 50]] }, G.KINDS);
  assert.equal(v.character, "ducky");
  assert.equal(v.score, 0);
  assert.equal(v.lives, 9);
  assert.equal(v.p.y, 0);
  assert.equal(v.obs.length, 1);
  assert.equal(v.obs[0].kind, "blocker");
  assert.equal(v.obs[0].x, 6000);
  assert.equal(v.obs[0].key.length, 24);
});

test("messages: known kinds only, each with its own fields", () => {
  assert.equal(R.read("not json"), null);
  assert.equal(R.read(JSON.stringify({ t: "hack" })), null);
  assert.equal(R.read("x".repeat(20000)), null);
  assert.deepEqual(R.read(JSON.stringify({ t: "ready", name: "Rana", character: "pointer", ready: 1, extra: 1 })), { t: "ready", name: "Rana", character: "pointer", ready: true });
  assert.deepEqual(R.read(JSON.stringify({ t: "out", from: "acc-1", score: "12", bugs: 2, dist: 4000.4, character: "dev" })), { from: "acc-1", t: "out", score: 12, bugs: 2, dist: 4000, character: "dev" });
  const lobby = R.read(JSON.stringify({ t: "lobby", players: [{ id: "a", name: "A", host: true }, { id: "bad id", name: "B" }, 5] }));
  assert.deepEqual(lobby.players.map(p => p.id), ["a"]);
});

test("ranking: score, then distance; players who left come last", () => {
  const r = R.ranking([
    { id: "a", score: 120, dist: 9000 }, { id: "b", score: 300, dist: 100 }, { id: "c", score: 120, dist: 12000 }, { id: "d", score: 999, dist: 1, left: true },
  ]);
  assert.deepEqual(r.map(x => x.id), ["b", "c", "a", "d"]);
});

test("the host's clock from a ping", () => {
  // Sent at 1000 (ours), answered at 5050 (theirs), back at 1100: they're ~4000 ms ahead.
  assert.deepEqual(R.offset(1000, 5050, 1100), { offset: 4000, rtt: 100 });
});

test("lanes: yours across the top half, the others share the bottom", () => {
  assert.deepEqual(R.lanes(1, 1280, 720), [{ x: 0, y: 0, w: 1280, h: 720 }]);
  assert.deepEqual(R.lanes(2, 1280, 720), [{ x: 0, y: 0, w: 1280, h: 360 }, { x: 0, y: 360, w: 1280, h: 360 }]);
  const four = R.lanes(4, 1280, 721);
  assert.equal(four[0].h, 361);
  assert.equal(four.slice(1).reduce((n, l) => n + l.h, 0), 360);
  assert.equal(four[3].y + four[3].h, 721);
});
