// Tests for Backlog: tickets, turning, hold, shipping rows, the bug rule, the hotfix, tech debt, and the race room's
// messages. Run: node --test tests/widgets/backlog.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "backlog");
const G = require(path.join(dir, "game.js"));
const R = require(path.join(dir, "room.js"));

/** A game with a chosen next ticket and nothing random in the way. */
function game(seed = 7) { return G.start({}, seed); }
/** Fills board row r (0 = top of the whole board) but the given columns. type: the cell letter. */
function fill(s, r, gaps = [], type = "T") { s.board[r] = Array.from({ length: G.COLS }, (_, x) => gaps.includes(x) ? "." : type); }
/** Makes the falling ticket the given one, at the top. */
function give(s, type, bug = -1) { s.piece = { type, bug, rot: 0, x: 3, y: 1 }; s.lock = 0; s.fall = 0; }
const bottom = G.ROWS - 1;

/** The next n tickets dealt (taking them from the queue as the game would). */
function deal(s, n) { const out = []; while (out.length < n) { out.push(s.queue.shift()); G.refill(s); } return out; }

test("every round of seven tickets has each ticket once, and the same seed deals the same tickets", () => {
  const a = deal(game(42), 70).map(t => t.type), b = deal(game(42), 70).map(t => t.type);
  assert.deepEqual(a, b);
  const first = game(42).piece.type; // the first ticket is already falling: the queue starts at the second
  const round1 = [first, ...a.slice(0, 6)];
  assert.equal(new Set(round1).size, 7, "the first round has all seven");
  for (let i = 6; i + 7 <= 70; i += 7) assert.equal(new Set(a.slice(i, i + 7)).size, 7, "round at " + i);
  assert.notDeepEqual(deal(game(43), 70).map(t => t.type), a);
});

test("the first tickets carry no bug; later about one in seven does, the same for every racer", () => {
  const all = deal(game(11), 700);
  assert.ok(all.slice(0, 7).every(t => t.bug === -1));
  const bugs = all.filter(t => t.bug >= 0);
  assert.ok(bugs.length > 60 && bugs.length < 150, `bugs: ${bugs.length}`);
  assert.ok(bugs.every(t => t.bug <= 3));
  assert.deepEqual(deal(game(11), 700).map(t => t.bug), all.map(t => t.bug));
});

test("a ticket moves, stops at the walls, and turns with a kick off the wall", () => {
  const s = game();
  give(s, "T");
  for (let i = 0; i < 10; i++) G.move(s, -1);
  assert.equal(Math.min(...G.cellsOf(s.piece).map(c => c.x)), 0);
  assert.equal(G.move(s, -1), false);
  give(s, "I");
  G.rotate(s, 1); // standing up in column 5
  for (let i = 0; i < 10; i++) G.move(s, 1);
  assert.equal(Math.max(...G.cellsOf(s.piece).map(c => c.x)), 9);
  assert.equal(G.rotate(s, 1), true, "turning flat at the right wall kicks it left");
  assert.ok(G.cellsOf(s.piece).every(c => c.x >= 0 && c.x <= 9));
  give(s, "O");
  const before = JSON.stringify(G.cellsOf(s.piece));
  G.rotate(s, 1);
  assert.equal(JSON.stringify(G.cellsOf(s.piece)), before, "O doesn't move when turned");
});

test("four turns bring every ticket back to where it was", () => {
  for (const t of G.TYPES) {
    const s = game(); s.board = s.board.map(() => Array(G.COLS).fill(".")); give(s, t); s.piece.y = 8;
    const start = JSON.stringify(G.cellsOf(s.piece));
    for (let i = 0; i < 4; i++) assert.ok(G.rotate(s, 1), t);
    assert.equal(JSON.stringify(G.cellsOf(s.piece)), start, t);
  }
});

test("hard drop lands on the stack, scores 2 a row, and the next ticket comes", () => {
  const s = game();
  give(s, "O");
  const next = s.queue[0].type;
  G.hardDrop(s);
  assert.equal(s.board[bottom].filter(c => c === "O").length, 2);
  assert.equal(s.score, 2 * (bottom - 1 - 1));
  assert.equal(s.piece.type, next);
});

test("a ticket locks half a second after landing; moving it restarts the wait, but not forever", () => {
  const s = game();
  give(s, "T");
  s.piece.y = G.ghostY(s);
  G.step(s, 0.3);
  assert.equal(s.pieces, 0);
  G.move(s, 1);
  G.step(s, 0.3);
  assert.equal(s.pieces, 0, "the move restarted the wait");
  for (let i = 0; i < 20; i++) { G.move(s, i % 2 ? 1 : -1); G.step(s, 0.1); }
  assert.equal(s.pieces, 1, "15 restarts at most");
});

test("hold stores the ticket and brings the next; a second hold swaps; only once per ticket", () => {
  const s = game();
  const first = s.piece.type, next = s.queue[0].type;
  assert.equal(G.hold(s), true);
  assert.equal(s.held.type, first);
  assert.equal(s.piece.type, next);
  assert.equal(G.hold(s), false, "once per ticket");
  G.hardDrop(s);
  const now = s.piece.type;
  assert.equal(G.hold(s), true);
  assert.equal(s.piece.type, first);
  assert.equal(s.held.type, now);
});

test("shipping rows scores by how many at once, times the sprint, and 2+ is a release", () => {
  const s = game();
  for (let r = bottom - 3; r <= bottom; r++) fill(s, r, [0]);
  give(s, "I"); G.rotate(s, -1); // standing in column 1
  while (G.move(s, -1)) { }
  s.score = 0; s.events = [];
  G.hardDrop(s);
  const clear = s.events.find(e => e.type === "clear");
  assert.equal(clear.lines, 4);
  assert.equal(clear.release, true);
  assert.equal(clear.points, 800);
  assert.equal(s.lines, 4);
  assert.ok(s.board[bottom].every(c => c === "."));
});

test("a full row with a bug waits, and ships when a row next to it ships, squashing the bug", () => {
  const s = game();
  fill(s, bottom, []); s.board[bottom][4] = "t"; // full, with a bug
  fill(s, bottom - 1, [0]);
  s.events = [];
  assert.equal(G.clearRows(s).lines, 0, "the bug keeps it from shipping");
  assert.equal(G.blockedRows(s), 1);
  give(s, "I"); G.rotate(s, -1); while (G.move(s, -1)) { } // fills column 0 of the row above
  s.score = 0;
  G.hardDrop(s);
  const clear = s.events.find(e => e.type === "clear");
  assert.equal(clear.lines, 2, "both rows ship");
  assert.equal(clear.squashed, 1);
  assert.equal(clear.points, 300 + 250);
  assert.equal(G.blockedRows(s), 0);
});

test("a bug row two rows away doesn't ship; chains of bug rows do", () => {
  const s = game();
  fill(s, bottom, []); s.board[bottom][2] = "s";
  fill(s, bottom - 2, []);
  let r = G.clearRows(s);
  assert.equal(r.lines, 1, "only the clean row");
  const t = game();
  fill(t, bottom, []); t.board[bottom][2] = "s";
  fill(t, bottom - 1, []); t.board[bottom - 1][5] = "z";
  fill(t, bottom - 2, []);
  r = G.clearRows(t);
  assert.equal(r.lines, 3);
  assert.equal(r.squashed, 2);
});

test("the hotfix removes the bottom row once a game", () => {
  const s = game();
  fill(s, bottom, [3]); fill(s, bottom - 1, [3, 4], "L");
  assert.equal(G.hotfix(s), true);
  assert.equal(s.board[bottom].filter(c => c === "L").length, 8);
  assert.equal(G.hotfix(s), false);
});

test("tech debt lands under the stack with one gap, after a ticket that ships nothing", () => {
  const s = game();
  G.receive(s, 3, "Rana");
  assert.equal(G.pending(s), 3);
  give(s, "O");
  s.events = [];
  G.hardDrop(s);
  assert.equal(G.pending(s), 0);
  for (let r = bottom - 2; r <= bottom; r++) {
    assert.equal(s.board[r].filter(c => c === "#").length, 9);
    assert.equal(s.board[r].indexOf("."), s.board[bottom].indexOf("."), "one gap, the same column");
  }
  assert.ok(s.events.some(e => e.type === "debtIn" && e.n === 3));
});

test("a release pays off waiting debt first and sends the rest", () => {
  const s = game();
  G.receive(s, 1, "Ali");
  for (let r = bottom - 3; r <= bottom; r++) fill(s, r, [0]);
  give(s, "I"); G.rotate(s, -1); while (G.move(s, -1)) { }
  s.events = [];
  G.hardDrop(s);
  assert.equal(G.pending(s), 0);
  assert.deepEqual(s.events.find(e => e.type === "debt"), { type: "debt", n: 3 }, "4 rows send 4, less the 1 paid off");
});

test("a single row sends no debt, and debt that pushes the stack out ends the game", () => {
  const s = game();
  fill(s, bottom, [0]);
  give(s, "I"); G.rotate(s, -1); while (G.move(s, -1)) { }
  s.events = [];
  G.hardDrop(s);
  assert.ok(!s.events.some(e => e.type === "debt"));
  const t = game();
  for (let r = 3; r <= bottom; r++) fill(t, r, [r % 10]);
  t.board[3] = Array(G.COLS).fill("."); t.board[3][0] = "J";
  G.receive(t, 10);
  give(t, "O"); t.piece.x = 6; t.piece.y = 0;
  G.hardDrop(t);
  assert.equal(t.mode, "over");
});

test("a board too full for the next ticket ends the game", () => {
  const s = game();
  for (let r = 2; r <= bottom; r++) fill(s, r, [r % 2 ? 0 : 9]);
  s.events = [];
  give(s, "O"); s.piece.y = 0;
  G.hardDrop(s);
  assert.equal(s.mode, "over");
  assert.ok(s.events.some(e => e.type === "over"));
});

test("sprints go up every 10 rows and tickets fall faster", () => {
  assert.equal(G.gravity(1), 1);
  assert.ok(G.gravity(5) < G.gravity(4));
  const s = game();
  s.lines = 9;
  fill(s, bottom, [0]);
  give(s, "I"); G.rotate(s, -1); while (G.move(s, -1)) { }
  s.events = [];
  G.hardDrop(s);
  assert.equal(s.level, 2);
  assert.ok(s.events.some(e => e.type === "level" && e.level === 2));
});

test("the picture is the visible board with the falling ticket in it", () => {
  const s = game();
  fill(s, bottom, [0]); s.board[bottom][5] = "j";
  give(s, "O"); s.piece.y = 5;
  const p = G.picture(s);
  assert.equal(p.length, 200);
  assert.equal(p.slice(190), ".TTTTjTTTT");
  assert.equal(p.slice((5 - G.HIDDEN) * 10, (5 - G.HIDDEN) * 10 + 10), "....OO....");
});

test("room: messages are checked, boards must be well formed", () => {
  const board = ".".repeat(190) + "#########.";
  assert.deepEqual(R.readSnap(R.snap({ time: 1.5, score: 300, lines: 4, level: 1 }, board, 2)), { tm: 1500, board, score: 300, lines: 4, level: 1, incoming: 2 });
  assert.equal(R.readSnap({ b: "x".repeat(200) }), null);
  assert.equal(R.readSnap({ b: board.slice(1) }), null);
  assert.deepEqual(R.read(JSON.stringify({ t: "debt", to: "acc-1", n: 40, from: "acc-2" })), { from: "acc-2", t: "debt", to: "acc-1", n: 10 });
  assert.equal(R.read(JSON.stringify({ t: "debt", to: "bad id!", n: 2 })), null);
  assert.deepEqual(R.read(JSON.stringify({ t: "start", at: 5, seed: 99 })), { t: "start", at: 5, seed: 99, bugs: true });
  assert.deepEqual(R.read(JSON.stringify({ t: "start", at: 5, seed: 99, bugs: false })), { t: "start", at: 5, seed: 99, bugs: false });
  assert.deepEqual(R.read(JSON.stringify({ t: "out", score: "120", lines: 3, level: 1 })), { t: "out", score: 120, lines: 3, level: 1 });
  assert.equal(R.read(JSON.stringify({ t: "rocket" })), null);
  assert.equal(R.roomOf("backlog.room.abc123"), "abc123");
  assert.equal(R.roomOf("bughop.room.abc123"), null, "Bug Hop's rooms aren't Backlog's");
});

test("room: the ranking puts whoever is standing first, then the last out, and tech debt goes to the leader", () => {
  const r = R.ranking([
    { id: "a", name: "A", score: 900, lines: 9, level: 1, out: 1 },
    { id: "b", name: "B", score: 100, lines: 1, level: 1, out: 0 },
    { id: "c", name: "C", score: 500, lines: 5, level: 1, out: 2 },
    { id: "d", name: "D", score: 999, lines: 9, level: 1, out: 0, left: true },
  ]);
  assert.deepEqual(r.map(x => x.id), ["b", "c", "a", "d"]);
  assert.equal(r[0].won, true);
  assert.equal(R.target([{ id: "a", score: 50 }, { id: "b", score: 80, out: 1 }, { id: "c", score: 70 }]), "c");
  assert.equal(R.target([{ id: "a", score: 50, out: 2 }]), null);
});

test("room: the invite @mentions everyone invited", () => {
  const c = R.inviteComment("Mohamad", [{ accountId: "a1", name: "Rana" }, { accountId: "a2", name: "Ali" }]);
  const parts = c.body.content[0].content;
  assert.equal(parts.filter(p => p.type === "mention").length, 2);
  assert.match(parts[parts.length - 1].text, /Backlog race/);
});

const SC = require(path.join(dir, "scores.js"));

test("scores: a posted game reads back, and Bug Hop's lines don't count", () => {
  const c = SC.comment({ score: 15440, lines: 30, level: 4, bugs: 7 });
  const text = SC.text(c.body);
  assert.match(text, /^\[\[backlog v1\]\] score=15440 lines=30 sprint=4 bugs=7\n/);
  assert.match(text, /Shipped 30 rows and squashed 7 bugs, reaching sprint 4 — 15,440 pts/);
  assert.deepEqual(SC.parse(text), { score: 15440, lines: 30, level: 4, bugs: 7 });
  assert.equal(SC.parse("[[bughop v1]] score=253 character=Python sprint=12 bugs=25 combo=4"), null);
  const list = SC.entries([
    { author: { accountId: "a", displayName: "Rana" }, body: c.body, created: "2026-12-04T10:00:00Z" },
    { author: { accountId: "b", displayName: "Ali" }, body: "[[backlog v1]] score=900 lines=9 sprint=1 bugs=0", created: "2026-12-04T11:00:00Z" },
    { author: { accountId: "a", displayName: "Rana" }, body: "[[backlog v1]] score=100 lines=1 sprint=1 bugs=0", created: "2026-12-04T12:00:00Z" },
    { author: { accountId: "c", displayName: "Sam" }, body: "nice game!", created: "2026-12-04T12:00:00Z" },
  ]);
  assert.equal(list.length, 3);
  const board = SC.board(list);
  assert.deepEqual(board.map(e => [e.name, e.score]), [["Rana", 15440], ["Ali", 900]], "each person's best, highest first");
  assert.deepEqual(SC.places(list, { id: "b", score: 20000, at: "2026-12-05T00:00:00Z" }), { before: 2, after: 1 });
  assert.deepEqual(SC.places(list, { id: "c", score: 10, at: "2026-12-05T00:00:00Z" }), { before: null, after: 3 });
  assert.deepEqual(SC.view(board, "b", 5).map(r => [r.rank, r.me]), [[1, false], [2, true]]);
});

test("bugs can be turned off: the same seed deals the same tickets, none carrying a bug", () => {
  const deal = (bugs) => {
    const s = G.start({}, 42, bugs);
    const tickets = [];
    for (let i = 0; i < 60; i++) { tickets.push(s.queue[0]); s.queue.shift(); G.refill(s); }
    return { s, tickets };
  };
  const on = deal(true), off = deal(false);
  assert.equal(on.s.bugs, true);
  assert.equal(off.s.bugs, false);
  assert.ok(on.tickets.some(t => t.bug >= 0), "with bugs, some tickets carry one");
  assert.ok(off.tickets.every(t => t.bug === -1), "without, none does");
  assert.deepEqual(off.tickets.map(t => t.type), on.tickets.map(t => t.type));
  assert.equal(G.create({ seed: 3, bugs: false }).bugs, false);
  assert.equal(G.create({ seed: 3 }).bugs, true);
});
