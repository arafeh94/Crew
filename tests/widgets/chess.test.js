// Tests for Chess's rules (rules.js) and bot (bot.js). Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "chess");
const C = require(path.join(dir, "rules.js"));
const BOT = require(path.join(dir, "bot.js"));
const ART = require(path.join(dir, "pieces.js"));

const KIWIPETE = "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";

test("move generation matches the standard perft counts (castling, en passant, promotions, pins)", () => {
  assert.equal(C.perft(C.fromFen(C.START), 3), 8902);
  assert.equal(C.perft(C.fromFen(KIWIPETE), 2), 2039);
  assert.equal(C.perft(C.fromFen("8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1"), 3), 2812);
  assert.equal(C.perft(C.fromFen("r3k2r/Pppp1ppp/1b3nbN/nP6/BBP1P3/q4N2/Pp1P2PP/R2Q1RK1 w kq - 0 1"), 3), 9467);
  assert.equal(C.perft(C.fromFen("rnbq1k1r/pp1Pbppp/2p5/8/2B5/8/PPP1NnPP/RNBQK2R w KQ - 1 8"), 2), 1486);
});

test("FEN goes in and out unchanged, and broken positions are refused", () => {
  for (const f of [C.START, KIWIPETE, "8/8/8/8/8/8/8/K6k b - - 12 40"]) assert.equal(C.toFen(C.fromFen(f)), f);
  assert.equal(C.fromFen("not a fen"), null);
  assert.equal(C.fromFen("8/8/8/8/8/8/8/8 w - - 0 1"), null, "no kings");
  assert.equal(C.fromFen("rnbqkbnr/pppppppp/9/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1"), null);
});

test("notation: SAN with captures, checks, mates, castling, promotion and disambiguation", () => {
  const g = C.game();
  for (const u of ["e2e4", "e7e5", "d1h5", "b8c6", "f1c4", "g8f6"]) assert.ok(C.play(g, u), u);
  const mate = C.play(g, "h5f7");
  assert.equal(mate.san, "Qxf7#");
  assert.ok(mate.mate && mate.check);
  assert.deepEqual(C.status(g), { over: true, result: "1-0", reason: "mate", check: true, turn: "b" });

  const castle = C.game("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1");
  assert.equal(C.play(castle, "e1g1").san, "O-O");
  assert.equal(C.play(castle, "e8c8").san, "O-O-O");
  assert.equal(castle.pos.board[C.square("d8")], "r", "the rook comes across");

  const two = C.game("4k3/8/8/8/8/8/4K3/R6R w - - 0 1");
  assert.equal(C.play(two, "a1d1").san, "Rad1");
  const promo = C.game("8/P7/8/8/8/8/8/k6K w - - 0 1");
  assert.equal(C.play(promo, "a7a8"), null, "a promotion needs its piece");
  assert.ok(C.needsPromo(promo.pos, "a7", "a8"));
  assert.equal(C.play(promo, { from: "a7", to: "a8", promo: "n" }).san, "a8=N");
});

test("en passant is only there right after the double step", () => {
  const g = C.replay(["e2e4", "a7a6", "e4e5", "d7d5"]);
  const ep = C.play(g, "e5d6");
  assert.equal(ep.san, "exd6");
  assert.equal(ep.flag, "e");
  assert.equal(g.pos.board[C.square("d5")], null, "the passed pawn is taken");
  assert.equal(C.replay(["e2e4", "a7a6", "e4e5", "d7d5", "a2a3", "a6a5", "e5d6"]), null, "too late");
});

test("draws: stalemate, too little material, threefold repetition and fifty moves", () => {
  assert.equal(C.status(C.game("7k/5Q2/6K1/8/8/8/8/8 b - - 0 1")).reason, "stalemate");
  assert.equal(C.status(C.game("8/8/4k3/8/8/2B5/4K3/8 w - - 0 1")).reason, "material");
  assert.equal(C.status(C.game("8/8/4k3/8/8/2N5/4K3/2b5 w - - 0 1")).over, false, "knight and bishop on opposite sides can still mate in theory");
  const rep = C.replay(["g1f3", "g8f6", "f3g1", "f6g8", "g1f3", "g8f6", "f3g1", "f6g8"]);
  assert.deepEqual([C.status(rep).result, C.status(rep).reason], ["1/2-1/2", "repetition"]);
  assert.equal(C.status(C.game("4k3/8/8/8/8/8/8/R3K3 w - - 100 80")).reason, "fifty");
  assert.equal(C.canMate(C.fromFen("4k3/8/8/8/8/8/8/2N1K3 w - - 0 1"), "w"), false);
  assert.equal(C.canMate(C.fromFen("4k3/8/8/8/8/8/P7/4K3 w - - 0 1"), "w"), true);
});

test("undo goes back one move at a time, and captured pieces count promotions right", () => {
  const g = C.replay(["e2e4", "d7d5", "e4d5"]);
  assert.equal(C.captured(g.pos).b.join(""), "P");
  assert.equal(C.captured(g.pos).lead, 1);
  assert.equal(C.undo(g).san, "exd5");
  assert.equal(g.history.length, 2);
  assert.equal(C.toFen(g.pos), C.toFen(g.positions[2]));
  const promoted = C.fromFen("Q3k3/8/8/8/8/8/1PPPPPPP/RNBQKBNR w - - 0 1");
  assert.equal(C.captured(promoted).w.join(""), "", "the second queen stands in for the missing a-pawn");
});

test("PGN carries the tags, the moves and the result", () => {
  const g = C.replay(["e2e4", "e7e5", "g1f3"]);
  const text = C.pgn(g, { White: "Sam \"Q\" Astor", Black: "Lee" }, "*");
  assert.match(text, /\[White "Sam Q Astor"\]/);
  assert.match(text, /\n\n1\. e4 e5 2\. Nf3 \*$/);
  assert.equal(C.movetext(C.replay(["e2e4"], "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1"), "1-0"), "1. e4 1-0");
});

test("the bot always answers with a legal move, and takes a mate in one at every level", () => {
  const mateIn1 = "r1bqkb1r/pppp1ppp/2n2n2/4p2Q/2B1P3/8/PPPP1PPP/RNB1K1NR w KQkq - 4 4";
  for (let level = 0; level < BOT.LEVELS.length; level++) {
    assert.equal(BOT.best(mateIn1, level, { random: () => 0.9 }), "h5f7", "level " + level);
  }
  const pos = C.fromFen(KIWIPETE);
  const legal = new Set(C.moves(pos).map(C.uci));
  for (let level = 0; level < 3; level++) assert.ok(legal.has(BOT.best(KIWIPETE, level, { random: () => 0.3 })));
  assert.equal(BOT.best("7k/5Q2/6K1/8/8/8/8/8 b - - 0 1", 2), null, "no moves in stalemate");
  assert.equal(BOT.best("4k3/8/8/8/3q4/8/8/3RK3 w - - 0 1", 2), "d1d4", "takes a free queen");
});

test("every piece has a symbol in both looks, and the bug look names them", () => {
  const defs = ART.defs();
  for (const theme of ["classic", "bugs"]) for (const c of ["w", "b"]) for (const t of ART.TYPES) assert.ok(defs.includes(`id="${theme}-${c}${t}"`), theme + c + t);
  assert.equal(ART.symbol("bugs", "n"), "bugs-bN");
  assert.equal(ART.symbol("nope", "K"), "classic-wK");
  assert.equal(ART.label("bugs", "p"), "Bug");
  assert.equal(ART.label("bugs", "K"), "Epic");
  assert.equal(ART.label("classic", "N"), "Knight");
});
