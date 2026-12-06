// Tests for Sahra's rooms and table host: what is stored on the task, the messages players send (checked), seats, and
// a whole game run by the table host with a person in one seat and bots in the others.
// Run: node --test tests/widgets/sahra-room.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "sahra");
const R = require(path.join(dir, "room.js"));
const Table = require(path.join(dir, "table.js"));
const T = require(path.join(dir, "tarneeb.js"));
const L = require(path.join(dir, "leekha.js"));
const D = require(path.join(dir, "dama.js"));

test("a room round-trips through its property, with the game it plays; a stale or broken one reads as gone", () => {
  const room = { id: "abc123", game: "trix", host: { id: "acc-1", name: "Rami" }, invited: ["acc-2"], state: "open", at: 1000, answers: {} };
  const back = R.readRoom(JSON.parse(JSON.stringify(R.roomDoc(room))), 2000);
  assert.equal(back.game, "trix");
  assert.deepEqual(back.invited, ["acc-2"]);
  assert.equal(R.readRoom(R.roomDoc(room), 1000 + R.STALE + 1), null);
  assert.equal(R.readRoom({ ...R.roomDoc(room), id: "BAD" }, 2000), null);
  assert.equal(R.readRoom({ ...R.roomDoc(room), game: "poker" }, 2000).game, "tarneeb", "an unknown game reads as the default");
  assert.equal(R.roomOf("sahra.room.abc123"), "abc123");
  assert.equal(R.roomOf("backlog.room.abc123"), null, "other games' rooms on the same task are not ours");
});

test("the invite comment @mentions everyone invited and names the game", () => {
  const c = R.inviteComment("Rami", [{ accountId: "a1", name: "Lina" }, { accountId: "a2", name: "Omar" }], "leekha");
  const para = c.body.content[0].content;
  assert.deepEqual(para.filter(x => x.type === "mention").map(x => x.attrs.id), ["a1", "a2"]);
  assert.ok(para[para.length - 1].text.includes("Leekha"));
});

test("moves from the network keep only their own fields, and bad ones are dropped", () => {
  assert.deepEqual(R.readAct({ type: "play", card: "QS", extra: "x" }), { type: "play", card: "QS" });
  assert.equal(R.readAct({ type: "play", card: "1S" }), null);
  assert.deepEqual(R.readAct({ type: "bid", n: 99 }), { type: "bid", n: 13 });
  assert.equal(R.readAct({ type: "trump", suit: "X" }), null);
  assert.deepEqual(R.readAct({ type: "give", cards: ["2S", "3S", "4S"] }), { type: "give", cards: ["2S", "3S", "4S"] });
  assert.equal(R.readAct({ type: "give", cards: ["2S", "<b>"] }), null);
  assert.deepEqual(R.readAct({ type: "move", from: 40, path: [32, 24] }), { type: "move", from: 40, path: [32, 24] });
  assert.equal(R.readAct({ type: "move", from: 64, path: [1] }), null);
  assert.equal(R.readAct({ type: "move", from: 1, path: [] }), null);
  assert.equal(R.readAct({ type: "steal" }), null);
  assert.equal(R.readAct({ type: "contract", contract: "poker" }), null);
});

test("messages: unknown kinds and broken text are dropped; a view must be an object", () => {
  assert.equal(R.read("not json"), null);
  assert.equal(R.read(JSON.stringify({ t: "hack" })), null);
  assert.equal(R.read(JSON.stringify({ t: "view", v: "x" })), null);
  assert.ok(R.read(JSON.stringify({ t: "view", v: { phase: "play" } })));
  assert.equal(R.read(JSON.stringify({ t: "act", a: { type: "play", card: "ZZ" } })), null);
  const lobby = R.read(JSON.stringify({ t: "lobby", players: [{ id: "a1", name: "Lina" }], setup: { game: "dama", seats: ["a1", "a2", "a3"], opts: { level: 9 } } }));
  assert.deepEqual(lobby.setup.seats, ["a1", "a2"], "dama has two seats");
  assert.equal(lobby.setup.opts.level, 3);
  assert.equal(R.read("x".repeat(70000)), null);
});

test("seats: the host's choice is kept, newcomers take free seats, bots fill the rest", () => {
  const players = [{ id: "h" }, { id: "g1" }, { id: "g2" }];
  assert.deepEqual(R.seat(players, [], 4), ["h", "g1", "g2", null]);
  assert.deepEqual(R.seat(players, [null, null, "g1", null], 4), ["h", "g2", "g1", null], "g1 sits opposite (partner) as chosen");
  assert.deepEqual(R.seat(players, ["gone", "h"], 4), ["g1", "h", "g2", null], "someone who left loses their seat");
  assert.deepEqual(R.seat(players, [], 2), ["h", "g1"], "two seats: the third watches");
  assert.deepEqual(R.swap(["h", null, "g1", null], 1, 2), ["h", "g1", null, null]);
});

/** A timer queue the test runs by hand (the table host's waits, without waiting). */
function clock() {
  const q = [];
  return {
    timer: (fn) => { q.push(fn); return q.length; },
    clear: () => { },
    run(max = 100000) { let n = 0; while (q.length && n++ < max) q.shift()(); return n; },
    get size() { return q.length; },
  };
}

test("the table host plays a whole Tarneeb game: the person gets only their own cards, bots play the rest", () => {
  const c = clock(), shown = [];
  let latest = null;
  const t = Table.create({
    engine: T, seed: 21, opts: { target: 31 }, seats: ["me", null, null, null], players: { me: "Rami" }, pace: 0, timer: c.timer, clear: c.clear,
    show: (seat, v) => { shown.push(seat); if (seat === 0) latest = v; },
  });
  t.start();
  let guard = 0;
  while (t.state.phase !== "over" && guard++ < 5000) {
    c.run();
    if (t.state.phase === "over") break;
    const v = latest;
    assert.ok(v, "a view arrived");
    assert.equal(v.seat, 0);
    assert.equal(v.players[0].name, "Rami");
    assert.ok(v.players[1].bot);
    assert.equal(v.hand.length, v.counts[0]);
    assert.ok(!v.hand.some(x => t.state.hands[1].includes(x)), "never another seat's card");
    if (v.legal.length) {
      // play like a bot would, through the table as a person
      const a = T.bot(t.state, 0);
      assert.equal(t.act(0, a), null);
    }
  }
  assert.equal(t.state.phase, "over");
  assert.ok(shown.every(seat => seat === 0), "only the person's seat is sent anything");
});

test("bots take names nobody at the table has", () => {
  const t = Table.create({ engine: L, seed: 1, seats: ["a", "b", null, null], players: { a: "Rami Haddad", b: "Lina Saleh" }, pace: 0, timer: () => 0, clear: () => { }, show: () => { } });
  const names = t.view(0).players.map(p => p.name);
  assert.deepEqual(names.slice(0, 2), ["Rami Haddad", "Lina Saleh"]);
  assert.ok(!names.slice(2).includes("Lina"));
  assert.equal(new Set(names).size, 4);
});

test("a move out of turn is refused and the person's view is sent again", () => {
  const c = clock(), got = [];
  const t = Table.create({ engine: L, seed: 3, seats: ["a", "b", null, null], players: { a: "A", b: "B" }, pace: 0, timer: c.timer, clear: c.clear, show: (seat) => got.push(seat) });
  t.start();
  got.length = 0;
  assert.notEqual(t.act(1, { type: "play", card: "2S" }), null);
  assert.deepEqual(got, [1]);
  assert.equal(t.act(2, { type: "give", cards: [] }), "not now", "a bot's seat takes no moves from the network");
});

test("when someone leaves, a bot takes their seat and the game goes on", () => {
  const c = clock();
  const t = Table.create({ engine: D, seed: 1, opts: { level: 1 }, seats: ["a", "b"], players: { a: "A", b: "B" }, pace: 0, timer: c.timer, clear: c.clear, show: () => { } });
  t.start();
  const m = D.bot(t.state, 0, { level: 1, ms: 5 });
  assert.equal(t.act(0, m), null);
  t.leave("b");
  assert.equal(t.seats[1], null);
  c.run(1);
  assert.equal(t.state.turn, 0, "the bot answered for black");
});
