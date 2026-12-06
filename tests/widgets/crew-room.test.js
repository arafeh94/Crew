// Tests for the game rooms every multiplayer gallery game shares (crew-room.js, crew-party.js): one copy per game,
// byte for byte the same, and the scheme a game makes from it. Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const gallery = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery");
const CrewRoom = require(path.join(gallery, "bug-hop", "crew-room.js"));

const SHARED = ["crew-room.js", "crew-party.js"];
const NOW = Date.UTC(2026, 11, 5, 18);
const SDP = "v=0\r\no=- 1 2 IN IP4 127.0.0.1\r\n";

/** The gallery widgets that carry the shared room files. */
const games = () => fs.readdirSync(gallery).filter(d => SHARED.some(f => fs.existsSync(path.join(gallery, d, f))));
const text = file => fs.readFileSync(file, "utf8").replace(/\r\n/g, "\n");

test("every multiplayer game carries both shared files, and every copy is the same", () => {
  const list = games();
  for (const g of ["bug-hop", "backlog", "bug-swarm"]) assert.ok(list.includes(g), g + " uses the shared room files");
  for (const f of SHARED) {
    const first = text(path.join(gallery, list[0], f));
    for (const g of list) {
      assert.ok(fs.existsSync(path.join(gallery, g, f)), `${g} has ${f}`);
      assert.equal(text(path.join(gallery, g, f)), first, `${g}/${f} differs from ${list[0]}/${f}: change one, copy it to every game`);
    }
  }
});

test("no game keeps its own copy of the old connection code", () => {
  for (const g of games()) assert.ok(!fs.existsSync(path.join(gallery, g, "party.js")), g + "/party.js should be gone (crew-party.js)");
});

const scheme = () => CrewRoom.make({
  prefix: "demo", game: "Demo", emoji: "D", play: "run",
  profile: v => ({ color: /^[a-z]{1,8}$/.test(v.color) ? v.color : "grey" }),
  messages: { snap: m => ({ raw: m }), boom: (m, c) => c.account(m.to) ? { to: m.to, n: c.int(m.n, 1, 5) } : null },
});

test("a game's keys use its prefix, and other games' rooms aren't its own", () => {
  const R = scheme();
  assert.equal(R.roomKey("ab12cd"), "demo.room.ab12cd");
  assert.equal(R.joinKey("ab12cd", "557058:abc-1"), "demo.join.ab12cd.557058_abc-1");
  assert.equal(R.roomOf("demo.room.ab12cd"), "ab12cd");
  assert.equal(R.roomOf("bughop.room.ab12cd"), null);
  assert.ok(R.isJoin("demo.join.ab12cd.x", "ab12cd"));
  assert.throws(() => CrewRoom.make({ prefix: "Bad-Prefix", game: "x" }));
  assert.throws(() => CrewRoom.make({ prefix: "demo", game: "x", messages: { ping: () => ({}) } }), /shared message/);
});

test("rooms read back checked: broken, closed or stale ones are gone", () => {
  const R = scheme();
  const room = { id: "ab12cd", host: { id: "acc-host", name: "Host" }, invited: ["acc-a"], state: "open", at: NOW, answers: { "acc-a": { nonce: "n1", answer: { type: "answer", sdp: SDP } } } };
  const back = R.readRoom(R.roomDoc(room), NOW + 1000);
  assert.equal(back.host.name, "Host");
  assert.deepEqual(back.answers["acc-a"].answer, { type: "answer", sdp: SDP });
  assert.equal(R.readRoom(R.roomDoc(room), NOW + R.STALE + 1), null);
  assert.equal(R.readRoom({ ...R.roomDoc(room), state: "gone" }, NOW), null);
});

test("the player's profile goes into the join, hello and lobby, checked by the game", () => {
  const R = scheme();
  const join = R.readJoin(R.joinDoc({ name: "Rana", color: "teal", nonce: "abc123", offer: { type: "offer", sdp: SDP }, at: NOW }), NOW);
  assert.equal(join.color, "teal");
  assert.equal(R.read(JSON.stringify({ t: "hello", name: "Rana", color: "<b>" })).color, "grey");
  const lobby = R.read(JSON.stringify({ t: "lobby", players: [{ id: "acc-a", name: "A", color: "red", host: true }, { id: "bad id!", name: "x" }] }));
  assert.deepEqual(lobby.players.map(p => [p.id, p.color]), [["acc-a", "red"]]);
});

test("a game's own messages keep only their fields; unknown ones are dropped", () => {
  const R = scheme();
  assert.deepEqual(R.read(JSON.stringify({ t: "boom", to: "acc-a", n: 99, extra: "x" })), { t: "boom", to: "acc-a", n: 5 });
  assert.equal(R.read(JSON.stringify({ t: "boom", to: "no spaces allowed" })), null);
  assert.equal(R.read(JSON.stringify({ t: "drop", item: "bomb" })), null);
  assert.equal(R.read(JSON.stringify({ t: "toString" })), null);
  assert.equal(R.read("not json"), null);
  const snap = R.read(JSON.stringify({ t: "snap", from: "acc-a", x: 1 }));
  assert.equal(snap.from, "acc-a");
  assert.equal(snap.raw.x, 1);
});

test("the invite names the game and what it plays", () => {
  const R = scheme();
  const c = R.inviteComment("Host", [{ accountId: "acc-a", name: "A" }, { accountId: "acc-b", name: "B" }]);
  const parts = c.body.content[0].content;
  assert.equal(parts[0].text, "D Host invited ");
  assert.equal(parts[1].attrs.id, "acc-a");
  assert.equal(parts[2].text, " and ");
  assert.equal(parts.at(-1).text, " to a Demo run. Open Demo in Crew and press Join room.");
});
