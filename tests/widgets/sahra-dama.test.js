// Tests for Sahra's Turkish Dama: moves, captures (a must, the most pieces, no turning back), kings, crowning, the
// end of a game, and the bot. Run: node --test tests/widgets/sahra-dama.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const D = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "sahra", "dama.js"));

/** A board from eight rows, top first: . empty, w/W white man/king, b/B black man/king. */
function board(rows) {
  const v = { ".": 0, w: 1, W: 2, b: -1, B: -2 };
  return rows.join("").split("").map(ch => v[ch]);
}
/** "c3"-style names would be confusing with a top-first board: squares are written as row,col from the top-left. */
const sq = (r, c) => D.at(r, c);
const moveSet = ms => ms.map(m => `${m.from}>${m.path.join(">")}`).sort();

/** A game on a given board with `turn` to move (0 white, 1 black). */
function gameAt(rows, turn = 0) {
  const s = D.create();
  s.board = board(rows); s.ids = s.board.map((p, i) => p ? i + 1 : 0); s.turn = turn;
  s.legal = D.moves(s.board, D.sideOf(turn));
  return s;
}

test("the start: 16 men each on their second and third rows, back rows empty, white first", () => {
  const b = D.startBoard();
  assert.equal(b.filter(p => p === 1).length, 16);
  assert.equal(b.filter(p => p === -1).length, 16);
  for (let c = 0; c < 8; c++) { assert.equal(b[sq(0, c)], 0); assert.equal(b[sq(7, c)], 0); assert.equal(b[sq(5, c)], 1); assert.equal(b[sq(1, c)], -1); }
  const s = D.create();
  assert.equal(s.turn, 0);
  assert.equal(s.legal.length, 8, "only the front row can step forward; sideways is blocked");
});

test("a man steps forward or sideways, never back or diagonally", () => {
  const b = board(["........", "........", "........", "...w....", "........", "........", "........", "........"]);
  assert.deepEqual(moveSet(D.moves(b, D.W)), moveSet([{ from: sq(3, 3), path: [sq(2, 3)] }, { from: sq(3, 3), path: [sq(3, 2)] }, { from: sq(3, 3), path: [sq(3, 4)] }]));
  const k = board(["........", "........", "........", "...b....", "........", "........", "........", "........"]);
  assert.ok(D.moves(k, D.B).some(m => m.path[0] === sq(4, 3)), "black's forward is down");
});

test("a king slides any distance along rows and columns", () => {
  const b = board(["........", "........", "........", "...W....", "........", "........", "........", "........"]);
  assert.equal(D.moves(b, D.W).length, 14);
});

test("capturing is a must", () => {
  const b = board(["........", "........", "...b....", "...w....", "........", "......w.", "........", "........"]);
  const ms = D.moves(b, D.W);
  assert.deepEqual(moveSet(ms), [`${sq(3, 3)}>${sq(1, 3)}`]);
  assert.deepEqual(ms[0].caps, [sq(2, 3)]);
});

test("a man can't capture backwards", () => {
  const b = board(["........", "........", "........", "...w....", "...b....", "........", "........", "........"]);
  assert.ok(D.moves(b, D.W).every(m => !m.caps.length));
});

test("of all captures you must take one that captures the most", () => {
  // Left: one piece. Up: two in a row of jumps.
  const b = board(["........", "...b....", "........", "...b....", "..bw....", "........", "........", "........"]);
  const ms = D.moves(b, D.W);
  assert.equal(ms.length, 1);
  assert.deepEqual(ms[0].caps, [sq(3, 3), sq(1, 3)]);
  assert.deepEqual(ms[0].path, [sq(2, 3), sq(0, 3)]);
});

test("a king captures from afar and may land on any empty square beyond", () => {
  const b = board(["........", "........", "........", "W..b....", "........", "........", "........", "........"]);
  const ms = D.moves(b, D.W);
  assert.deepEqual(moveSet(ms), [4, 5, 6, 7].map(c => `${sq(3, 0)}>${sq(3, c)}`).sort());
  assert.ok(ms.every(m => m.caps[0] === sq(3, 3)));
});

test("a king can't jump two pieces in a row, nor turn straight back", () => {
  const b = board(["........", "........", "........", "W..bb...", "........", "........", "........", "........"]);
  assert.ok(D.moves(b, D.W).every(m => !m.caps.length), "two together block the jump");
  // After jumping right over b at col 2, turning back left over the b at col... none: set one behind the start.
  const c = board(["........", "........", "........", ".bW.b...", "........", "........", "........", "........"]);
  const ms = D.moves(c, D.W);
  assert.ok(ms.every(m => m.caps.length === 1), "jumping one way, then straight back over the other, isn't allowed");
});

test("a king's capture turns a corner: up over one piece, then sideways over the next", () => {
  const b = board(["........", ".....b..", "...b....", "........", "...W....", "........", "........", "........"]);
  const ms = D.moves(b, D.W);
  assert.deepEqual(moveSet(ms), [6, 7].map(c => `${sq(4, 3)}>${sq(1, 3)}>${sq(1, c)}`).sort(), "only the landing that can go on counts");
  assert.ok(ms.every(m => m.caps.join() === [sq(2, 3), sq(1, 5)].join()));
});

test("jumped pieces leave at once: a king may cross a square it captured on earlier in the same move", () => {
  // A square ring: the king (5,1) jumps up over (3,1) to (1,1), right over (1,3) to (1,5), down over (3,5) to (5,5), left over
  // (5,3) back towards (5,1) — passing through its own empty start square.
  const b = board(["........", "...b....", "........", ".b...b..", "........", ".W.b....", "........", "........"]);
  const ms = D.moves(b, D.W);
  assert.ok(ms.length >= 1);
  assert.equal(ms[0].caps.length, 4, "all four, the last jump crossing the start square");
});

test("a man reaching the far row is crowned at the end of the move", () => {
  const s = gameAt(["........", "...w....", "........", "........", "........", "........", "......b.", "........"]);
  assert.equal(D.act(s, 0, { type: "move", from: sq(1, 3), path: [sq(0, 3)] }), null);
  assert.equal(s.board[sq(0, 3)], 2);
  assert.ok(s.last.promoted);
});

test("an illegal or out-of-turn move is refused", () => {
  const s = D.create();
  assert.equal(D.act(s, 1, { type: "move", from: sq(2, 0), path: [sq(3, 0)] }), "not now");
  assert.equal(D.act(s, 0, { type: "move", from: sq(5, 0), path: [sq(3, 0)] }), "not a legal move");
  assert.equal(D.act(s, 0, { type: "move", from: sq(5, 0), path: [sq(4, 0)] }), null);
  assert.equal(s.turn, 1);
});

test("taking the last piece, or blocking every move, wins", () => {
  const s = gameAt(["........", "........", "...b....", "...w....", "........", "........", "........", "........"]);
  D.act(s, 0, { type: "move", from: sq(3, 3), path: [sq(1, 3)] });
  assert.equal(s.phase, "over");
  assert.deepEqual(s.winners, [0]);
  assert.equal(s.reason, "blocked");
});

test("one piece each is a draw; resigning hands the game over", () => {
  const s = gameAt([".......b", "........", "........", "W..b....", "........", "........", "........", "........"]);
  assert.ok(s.legal.every(m => m.caps.length === 1), "the king must take the man");
  D.act(s, 0, { type: "move", from: sq(3, 0), path: [sq(3, 5)] });
  assert.equal(s.phase, "over");
  assert.deepEqual(s.winners, [], "a king against one man: a draw");
  assert.equal(s.reason, "draw");
  const r = D.create();
  D.act(r, 1, { type: "resign" });
  assert.deepEqual(r.winners, [0]);
  assert.equal(r.reason, "resigned");
});

test("the view keeps each piece's id as it moves, and names the jumped pieces", () => {
  const s = gameAt(["........", "........", "...b....", "...w....", "........", "......w.", "........", "........"]);
  const id = s.ids[sq(3, 3)], capId = s.ids[sq(2, 3)];
  D.act(s, 0, { type: "move", from: sq(3, 3), path: [sq(1, 3)] });
  const v = D.view(s, 1);
  assert.equal(v.ids[sq(1, 3)], id);
  assert.deepEqual(v.last.capIds, [capId]);
});

test("the bot takes a free piece and avoids giving one away", () => {
  const s = gameAt(["........", "........", "........", "..bw....", "........", "........", "........", "b......."], 0);
  // White must capture (forced), the bot finds the only move.
  const a = D.bot(s, 0, { ms: 50 });
  assert.equal(a.from, sq(3, 3));
  // Stepping up under the black man lets it jump down: the bot steps aside instead.
  const q = gameAt(["........", "........", ".b......", "........", ".w......", "........", "........", "........"], 0);
  for (let i = 0; i < 5; i++) {
    const m = D.bot(q, 0, { ms: 80, rand: () => i / 5 });
    assert.notEqual(m.path[0], sq(3, 1), "not into the jump");
  }
});

test("two bots play whole games to an end with only legal moves", () => {
  for (let g = 0; g < 4; g++) {
    const s = D.create();
    let n = 0;
    while (s.phase === "play" && n < 600) {
      const a = D.bot(s, s.turn, { level: 1, ms: 5, rand: () => ((g * 7919 + n * 104729) % 1000) / 1000 });
      assert.equal(D.act(s, s.turn, a), null);
      n++;
    }
    assert.equal(s.phase, "over", `game ${g} ended after ${n} moves`);
  }
});
