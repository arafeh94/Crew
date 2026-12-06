// Tests for Chess's team games (room.js: its messages on top of crew-room.js) and ratings (scores.js).
// Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "chess");
const R = require(path.join(dir, "room.js"));
const L = require(path.join(dir, "scores.js"));

const send = m => R.read(JSON.stringify(m));

test("chess rooms have their own keys", () => {
  assert.equal(R.roomKey("ab12cd"), "chess.room.ab12cd");
  assert.equal(R.roomOf("bughop.room.ab12cd"), null);
  assert.equal(R.gameId("ab12cd", 3), "ab12cd-3");
});

test("moves, games and verdicts read back checked; anything off is dropped", () => {
  assert.deepEqual(send({ t: "move", gid: "ab12cd-1", n: 4, uci: "e7e8q", left: 61234, from: "acc-1" }), { from: "acc-1", gid: "ab12cd-1", n: 4, uci: "e7e8q", left: 61234, t: "move" });
  assert.equal(send({ t: "move", gid: "ab12cd-1", n: 4, uci: "e7e9" }), null);
  assert.equal(send({ t: "move", gid: "nope", n: 4, uci: "e2e4" }), null);
  assert.equal(send({ t: "move", gid: "ab12cd-1", n: 4, uci: "e2e4" }).left, null, "no clock");
  assert.equal(send({ t: "start", gid: "ab12cd-1", white: "acc-1", black: "acc-1", clock: "5+0" }), null, "one person can't play both sides");
  assert.equal(send({ t: "start", gid: "ab12cd-1", white: "acc-1", black: "acc-2", clock: "2+1" }).clock, "10+0", "unknown clocks fall back");
  assert.equal(send({ t: "end", gid: "ab12cd-1", result: "1-0", reason: "time" }).reason, "time");
  assert.equal(send({ t: "end", gid: "ab12cd-1", result: "2-0", reason: "time" }), null);
  assert.equal(send({ t: "draw", gid: "ab12cd-1", act: "maybe" }), null);
  const sync = send({ t: "sync", gid: "ab12cd-2", white: "acc-1", black: "acc-2", clock: "3+2", moves: ["e2e4", "e7e5"], clocks: [1000, 2000], end: { result: "0-1", reason: "resign" } });
  assert.deepEqual(sync.moves, ["e2e4", "e7e5"]);
  assert.deepEqual(sync.end, { result: "0-1", reason: "resign" });
  assert.equal(send({ t: "sync", gid: "ab12cd-2", white: "acc-1", black: "acc-2", moves: ["e2e4", "<script>"] }), null);
  assert.equal(send({ t: "react", e: 99 }).e, 5);
});

test("time controls and seats", () => {
  assert.deepEqual(R.ms("3+2"), { base: 180000, inc: 2000 });
  assert.equal(R.ms("none"), null);
  assert.deepEqual(R.seats("host", "guest", "w"), { white: "host", black: "guest" });
  assert.deepEqual(R.seats("host", "guest", "b"), { white: "guest", black: "host" });
  assert.deepEqual(R.seats("host", "guest", "random", () => 0.9), { white: "guest", black: "host" });
});

const game = (over) => ({ gid: "ab12cd-1", result: "1-0", reason: "mate", plies: 67, clock: "5+0", white: { id: "acc-w", name: "Sam Astor" }, black: { id: "acc-b", name: "Lee Ray" }, ...over });
const posted = (g, by, at) => ({ author: { accountId: by, displayName: "x" }, created: at, body: L.comment(g, "1. e4 e5").body });

test("a posted game reads back from its comment, names and all", () => {
  const back = L.parse(L.text(L.comment(game(), "1. e4").body));
  assert.deepEqual(back, game());
  assert.match(L.friendly(game()), /Sam Astor \(white\) beat Lee Ray \(black\) by checkmate in 34 moves · 5\+0/);
  assert.match(L.friendly(game({ result: "1/2-1/2", reason: "agreed", clock: "none" })), /drew by agreement in 34 moves$/);
  assert.equal(L.parse("[[chess v1]] game=ab12cd-1 result=1-0 reason=nope white=a black=b"), null);
  assert.equal(L.issueKey("https://x.atlassian.net/browse/inst-1127"), "INST-1127");
});

test("each game counts once, only when one of its players posted it", () => {
  const list = L.entries([
    posted(game(), "acc-w", "2026-12-01T10:00:00Z"),
    posted(game(), "acc-b", "2026-12-01T10:01:00Z"), // the same game again
    posted(game({ gid: "zz99zz-1" }), "acc-other", "2026-12-01T11:00:00Z"), // not a player in it
    { author: { accountId: "acc-w" }, created: "2026-12-01T12:00:00Z", body: "just chatting" },
  ]);
  assert.equal(list.length, 1);
  assert.equal(list[0].by, "acc-w");
});

test("ratings are Elo, replayed in the order games were posted", () => {
  const list = L.entries([
    posted(game({ gid: "aaaaaa-1" }), "acc-w", "2026-12-01T10:00:00Z"),
    posted(game({ gid: "aaaaaa-2", result: "1/2-1/2", reason: "agreed" }), "acc-b", "2026-12-01T11:00:00Z"),
  ]);
  const r = L.ratings(list);
  assert.deepEqual(r.map(x => [x.name, x.rating, `${x.won}-${x.drawn}-${x.lost}`]), [["Sam Astor", 1215, "1-1-0"], ["Lee Ray", 1185, "0-1-1"]]);
  const e = L.elo(1200, 1200, 1);
  assert.equal(e.white, 1216);
  assert.equal(e.black, 1184);
  assert.deepEqual(L.view(r, "acc-b", 1).map(x => x.gap ? "…" : x.name), ["…", "Lee Ray"]);
});
