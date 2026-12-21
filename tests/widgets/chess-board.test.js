// Tests for Chess's board on screen (view.js), its planning marks (marks.js), the bot's worker built from code
// (bot.js workerSource) and the pieces' drawings (pieces.js). Run: node --test tests/widgets/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "chess");
const C = require(path.join(dir, "rules.js"));
const V = require(path.join(dir, "view.js"));
const M = require(path.join(dir, "marks.js"));
const ART = require(path.join(dir, "pieces.js"));
const sq = C.square;

test("squares on screen: white at the bottom, turned for black, and the square under a point", () => {
  assert.deepEqual(V.colRow(sq("a1"), "w"), [0, 7]);
  assert.deepEqual(V.colRow(sq("h8"), "w"), [7, 0]);
  assert.deepEqual(V.colRow(sq("a1"), "b"), [7, 0]);
  for (const o of ["w", "b"]) for (let s = 0; s < 64; s++) assert.equal(V.fromColRow(...V.colRow(s, o), o), s);
  assert.equal(V.squareAt(5, 395, 400, "w"), sq("a1"));
  assert.equal(V.squareAt(395, 5, 400, "w"), sq("h8"));
  assert.equal(V.squareAt(5, 395, 400, "b"), sq("h8"));
  assert.equal(V.squareAt(-1, 10, 400, "w"), -1);
  assert.equal(V.squareAt(10, 400, 400, "w"), -1, "the far edge is off the board");
});

test("a move slides for 150 to 240 ms by its length; a dropped piece only settles", () => {
  assert.equal(V.moveMs(0), 150);
  assert.ok(V.moveMs(1) > 150 && V.moveMs(1) < V.moveMs(3));
  assert.equal(V.moveMs(9.9), 240);
  assert.equal(V.moveMs(0, true), 70);
  assert.ok(V.moveMs(0.5, true) < V.moveMs(1));
  assert.equal(V.moveMs(5, true), 140);
});

test("clocks: what they show, and when they next change", () => {
  assert.equal(V.clockText(600000), "10:00");
  assert.equal(V.clockText(59001), "1:00");
  assert.equal(V.clockText(3723000), "1:02:03");
  assert.equal(V.clockText(19950), "19.9");
  assert.equal(V.clockText(-5), "0.0");
  assert.ok(V.clockLow(19999) && !V.clockLow(20000));
  // the next change: a second boundary above 20 s, a tenth below, and the switch to tenths at 20 s
  assert.equal(V.clockText(25432), "0:26");
  assert.equal(V.clockText(25432 - V.clockDelay(25432)), "0:25");
  assert.equal(V.clockText(15432 - V.clockDelay(15432)), "15.3");
  assert.equal(V.clockText(20000 - V.clockDelay(20000)), "19.9");
  assert.ok(V.clockDelay(600000) <= 1000 && V.clockDelay(50) >= 16);
  // never a tight loop, even at zero
  assert.ok(V.clockDelay(0) >= 100);
  // walking a clock down by its own delays shows every text in order, none skipped
  let ms = 21500, last = V.clockText(ms), seen = 0;
  while (ms > 0) {
    ms -= V.clockDelay(ms);
    const t = V.clockText(ms);
    if (t !== last) { seen++; last = t; }
  }
  assert.ok(seen >= 200 && seen <= 202, `saw ${seen} changes`);
});

test("planning marks: colours by key, squares and arrows toggle, a second colour recolours", () => {
  assert.equal(M.colorFor("square"), "red");
  assert.equal(M.colorFor("arrow"), "orange");
  assert.equal(M.colorFor("square", { shift: true }), "green");
  assert.equal(M.colorFor("arrow", { ctrl: true }), "red");
  assert.equal(M.colorFor("square", { alt: true, shift: true }), "blue");
  for (const k of ["square", "arrow"]) for (const m of [{}, { shift: true }, { ctrl: true }, { alt: true }]) assert.ok(M.COLORS.includes(M.colorFor(k, m)));

  let m = M.empty();
  assert.equal(M.any(m), false);
  m = M.toggleSquare(m, sq("e4"), "red");
  assert.deepEqual(m.squares, [{ s: sq("e4"), color: "red" }]);
  assert.ok(M.any(m));
  m = M.toggleSquare(m, sq("e4"), "green");
  assert.deepEqual(m.squares, [{ s: sq("e4"), color: "green" }], "another colour recolours");
  m = M.toggleSquare(m, sq("e4"), "green");
  assert.deepEqual(m.squares, [], "the same mark again takes it away");

  const before = M.empty();
  m = M.toggleArrow(before, sq("e2"), sq("e4"), "orange");
  assert.deepEqual(before.arrows, [], "a new object; the old marks are left alone");
  m = M.toggleArrow(m, sq("g1"), sq("f3"), "orange");
  assert.equal(m.arrows.length, 2);
  m = M.toggleArrow(m, sq("e2"), sq("e4"), "blue");
  assert.deepEqual(m.arrows.map(a => a.color), ["orange", "blue"]);
  m = M.toggleArrow(m, sq("e2"), sq("e4"), "blue");
  assert.deepEqual(m.arrows, [{ from: sq("g1"), to: sq("f3"), color: "orange" }]);
  assert.equal(M.toggleArrow(m, sq("e2"), sq("e2"), "red"), m, "no arrow onto its own square");
  assert.equal(M.toggleArrow(m, sq("e4"), sq("f3"), "red").arrows.length, 2, "the other way round is another arrow");
});

test("arrows: one outline, straight or a knight's L along its long side first, turned with the board", () => {
  assert.ok(M.isKnight(sq("g1"), sq("f3")) && M.isKnight(sq("b1"), sq("d2")) && !M.isKnight(sq("e2"), sq("e4")) && !M.isKnight(sq("a1"), sq("c3")));
  const near = (a, b) => Math.abs(a[0] - b[0]) < 1e-9 && Math.abs(a[1] - b[1]) < 1e-9;
  const { shaft: w, head: hw, headLen, tip } = M.SHAPE;

  // e2 → e4 with white at the bottom: e2's centre is (4.5, 6.5), e4's (4.5, 4.5); the arrow points up
  const up = M.arrow(sq("e2"), sq("e4"), "w");
  assert.equal(up.length, 7);
  assert.ok(near(up[3], [4.5, 4.5 - tip]), "the tip just past e4's centre");
  assert.ok(near(up[0], [4.5 + w, 6.5]) && near(up[6], [4.5 - w, 6.5]), "the shaft starts at e2's centre");
  assert.ok(near(up[2], [4.5 + hw, 4.5 - tip + headLen]));
  // the same arrow with black at the bottom points down
  const down = M.arrow(sq("e2"), sq("e4"), "b");
  assert.ok(near(down[3], [3.5, 3.5 + tip]));

  // g1 → f3: two squares up first (its long side), then one left
  const l = M.arrow(sq("g1"), sq("f3"), "w");
  assert.equal(l.length, 9);
  assert.ok(near(l[4], [5.5 - tip, 5.5]), "the tip just past f3's centre, pointing left");
  const corners = [l[1], l[7]].sort((a, b) => a[0] - b[0]);
  assert.ok(near(corners[0], [6.5 - w, 5.5 + w]) && near(corners[1], [6.5 + w, 5.5 - w]), "it bends on g3's centre");
  // b1 → d2: two squares right first, then one up
  const r = M.arrow(sq("b1"), sq("d2"), "w");
  assert.ok(near(r[4], [3.5, 6.5 - tip]));
  assert.ok([r[1], r[7]].some(p => near(p, [3.5 + w, 7.5 + w])) && [r[1], r[7]].some(p => near(p, [3.5 - w, 7.5 - w])), "it bends on d1's centre");

  // every outline is a simple polygon: no two edges cross
  const cross = (a, b, c, d) => {
    const o = (p, q, r2) => Math.sign((q[0] - p[0]) * (r2[1] - p[1]) - (q[1] - p[1]) * (r2[0] - p[0]));
    return o(a, b, c) * o(a, b, d) < 0 && o(c, d, a) * o(c, d, b) < 0;
  };
  for (const pts of [up, down, l, r, M.arrow(sq("a1"), sq("h8"), "w"), M.arrow(sq("e5"), sq("d7"), "b")]) {
    const e = pts.map((p, i) => [p, pts[(i + 1) % pts.length]]);
    for (let i = 0; i < e.length; i++) for (let j = i + 2; j < e.length; j++) if (!(i === 0 && j === e.length - 1)) assert.ok(!cross(...e[i], ...e[j]), `edges ${i} and ${j} cross`);
  }
  assert.equal(M.pathD([[0, 0], [1.234, 2], [3, 4.05]], 100), "M0 0L123.4 200L300 405Z");
});

test("the bot's worker, built from the scripts' code, answers with a legal move", () => {
  // load rules.js and bot.js as the page does (no module system): they leave their factories in ChessCode
  const page = { console };
  page.self = page;
  vm.createContext(page);
  for (const f of ["rules.js", "bot.js"]) vm.runInContext(fs.readFileSync(path.join(dir, f), "utf8"), page, { filename: f });
  assert.equal(typeof page.ChessCode.rules, "function");
  assert.equal(typeof page.ChessCode.bot, "function");
  const src = page.ChessBot.workerSource(page.ChessCode);
  assert.ok(!/importScripts|fetch\(/.test(src.split("\n").slice(-3).join("\n")), "nothing to load");

  // run that text as a worker would, with nothing else around it
  const replies = [];
  const worker = { postMessage: m => replies.push(m), console };
  worker.self = worker;
  vm.createContext(worker);
  vm.runInContext(src, worker, { filename: "worker" });
  worker.onmessage({ data: { id: 7, fen: C.START, level: 0, history: [] } });
  assert.equal(replies.length, 1);
  assert.equal(replies[0].id, 7);
  assert.ok(C.moves(C.fromFen(C.START)).some(m => C.uci(m) === replies[0].move), replies[0].move);
});

test("the bot thinks for less when asked to (the page's own thread)", () => {
  const BOT = require(path.join(dir, "bot.js"));
  const kiwi = "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";
  const t = Date.now();
  const u = BOT.best(kiwi, 3, { ms: 150 });
  assert.ok(Date.now() - t < 900, `took ${Date.now() - t} ms`);
  assert.ok(C.moves(C.fromFen(kiwi)).some(m => C.uci(m) === u));
});

test("pieces: both looks draw a soft shadow under each piece and need no CSS filter", () => {
  const defs = ART.defs();
  for (const theme of ["classic", "bugs"]) for (const c of ["w", "b"]) for (const t of ART.TYPES) {
    const id = ART.symbol(theme, c === "w" ? t : t.toLowerCase());
    const m = defs.match(new RegExp(`<symbol id="${id}" viewBox="0 0 100 100">(.*?)</symbol>`));
    assert.ok(m, id);
    assert.ok(m[1].startsWith(`<ellipse`) && m[1].includes(`fill="url(#chess-shadow)"`), `${id} starts with its shadow`);
    assert.ok(!/filter/.test(m[1]), `${id} has no filter`);
  }
  for (const g of ["chess-shadow", "chess-cw", "chess-cb", "chess-bw", "chess-bb"]) assert.ok(defs.includes(`id="${g}"`), g);
  // balanced markup: every symbol closes, no stray quotes
  assert.equal((defs.match(/<symbol /g) || []).length, 24);
  assert.equal((defs.match(/<\/symbol>/g) || []).length, 24);
  assert.equal((defs.match(/"/g) || []).length % 2, 0);
});
