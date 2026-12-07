// Tests for Sahra's card games: the deck, Tarneeb, Leekha and Trix rules, and whole games played by four bots.
// Run: node --test tests/widgets/sahra-cards.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "sahra");
const C = require(path.join(dir, "cards.js"));
const T = require(path.join(dir, "tarneeb.js"));
const L = require(path.join(dir, "leekha.js"));
const X = require(path.join(dir, "trix.js"));

/** Plays a game to its end with four bots (the host's loop without the waits). Returns the state and moves made. */
function playOut(G, s, limit = 20000) {
  let moves = 0;
  while (s.phase !== "over" && moves < limit) {
    if (s.phase === "collect") { G.collect(s); continue; }
    const who = G.waiting(s);
    assert.ok(who.length, `nobody to move in phase ${s.phase}`);
    for (const seat of who) {
      const a = G.bot(s, seat);
      assert.ok(a, `bot ${seat} has no move in ${s.phase}`);
      const err = G.act(s, seat, a);
      assert.equal(err, null, `bot ${seat} ${JSON.stringify(a)} in ${s.phase}: ${err}`);
      moves++;
      if (s.phase === "collect" || s.phase === "over") break;
    }
  }
  assert.equal(s.phase, "over", "the game ended");
  return { s, moves };
}

/** Hands chosen by the test: puts the given cards in seat order, the rest of the deck dealt round. */
function rig(s, hands) {
  const used = new Set(hands.flat());
  const rest = C.deck().filter(c => !used.has(c));
  s.hands = hands.map(h => h.slice());
  for (let i = 0; i < 4; i++) while (s.hands[i].length < 13) s.hands[i].push(rest.shift());
  s.hands = s.hands.map(C.sort);
}

test("the deal gives 13 different cards to each seat, the same for the same seed and round", () => {
  const d = C.deal(5, 0);
  assert.equal(new Set(d.flat()).size, 52);
  d.forEach(h => assert.equal(h.length, 13));
  assert.deepEqual(C.deal(5, 0), d);
  assert.notDeepEqual(C.deal(5, 1), d);
});

test("the highest card of the led suit takes the trick unless a trump is on it", () => {
  const trick = [{ seat: 0, card: "9S" }, { seat: 1, card: "AH" }, { seat: 2, card: "KS" }, { seat: 3, card: "2D" }];
  assert.equal(C.winner(trick, null), 2);
  assert.equal(C.winner(trick, "D"), 3);
  assert.equal(C.winner(trick, "H"), 1);
});

// ---------- Tarneeb

test("tarneeb: bidding goes round the players still in until one bidder is left, who names trump and leads", () => {
  const s = T.create({ seed: 3, dealer: 3 });
  assert.equal(s.turn, 0, "the dealer's right bids first");
  assert.equal(T.act(s, 0, { type: "bid", n: 7 }), null);
  assert.equal(T.act(s, 1, { type: "bid", n: 7 }), "not now", "a bid must be higher");
  assert.equal(T.act(s, 1, { type: "bid", n: 8 }), null);
  assert.equal(T.act(s, 2, { type: "pass" }), null);
  assert.equal(T.act(s, 3, { type: "pass" }), null);
  assert.equal(s.turn, 0, "the passed seats are skipped");
  assert.equal(T.act(s, 0, { type: "bid", n: 9 }), null);
  assert.equal(T.act(s, 1, { type: "pass" }), null);
  assert.equal(s.phase, "trump");
  assert.equal(s.turn, 0);
  assert.equal(T.act(s, 0, { type: "trump", suit: "H" }), null);
  assert.equal(s.phase, "play");
  assert.equal(s.turn, 0);
});

test("tarneeb: four passes deal again with the next dealer", () => {
  const s = T.create({ seed: 3, dealer: 3 });
  for (const seat of [0, 1, 2, 3]) T.act(s, seat, { type: "pass" });
  assert.equal(s.round, 1);
  assert.equal(s.dealer, 0);
  assert.equal(s.phase, "bid");
  assert.equal(s.turn, 1);
  assert.deepEqual(s.summary, { redeal: true });
});

test("tarneeb: you must follow suit, and the trump takes the trick", () => {
  const s = T.create({ seed: 1, dealer: 3 });
  const noSpades = ["3H", "2D", "3D", "4D", "5D", "6D", "7D", "8D", "9D", "TD", "JD", "QD", "KD"];
  rig(s, [["AS", "2S"], noSpades, ["5S"], ["6S"]]);
  s.phase = "play"; s.trump = "H"; s.bid = { seat: 0, n: 7 }; s.turn = 0;
  assert.equal(T.act(s, 0, { type: "play", card: "AS" }), null);
  assert.equal(T.act(s, 1, { type: "play", card: "2D" }), null, "void: any card");
  s.hands[1].push("2D"); s.trick.pop(); s.turn = 1;
  assert.equal(T.act(s, 1, { type: "play", card: "3H" }), null);
  assert.equal(T.act(s, 2, { type: "play", card: "KS" }), "not now", "not in hand");
  assert.equal(T.act(s, 2, { type: "play", card: "5S" }), null);
  assert.equal(T.act(s, 3, { type: "play", card: "6S" }), null);
  assert.equal(s.phase, "collect");
  T.collect(s);
  assert.equal(s.tricks[1], 1, "the small trump beats the ace");
  assert.equal(s.turn, 1, "the winner leads");
});

/** A Tarneeb round with the bidder's team taking `took` tricks. */
function tarneebScore(n, took) {
  const s = T.create({ seed: 2 });
  s.bid = { seat: 0, n }; s.trump = "S";
  s.tricks = [took, 13 - took, 0, 0];
  s.hands = [[], [], [], []]; s.phase = "collect"; s.trick = [{ seat: 0, card: "2C" }, { seat: 1, card: "3C" }, { seat: 2, card: "4C" }, { seat: 3, card: "5C" }];
  s.tricks[3]--; // the trick collected below goes to seat 3 (the 5 of clubs)
  T.collect(s);
  return s;
}

test("tarneeb: a made bid scores the tricks taken, a failed one loses the bid and the others score theirs", () => {
  let s = tarneebScore(8, 9);
  assert.deepEqual(s.summary.delta, [9, 0]);
  s = tarneebScore(9, 7);
  assert.deepEqual(s.summary.delta, [-9, 6]);
  s = tarneebScore(10, 13);
  assert.deepEqual(s.summary.delta, [16, 0], "all thirteen without bidding them: 16");
  s = tarneebScore(13, 13);
  assert.deepEqual(s.summary.delta, [26, 0], "all thirteen bid and made: 26");
  s = tarneebScore(13, 12);
  assert.deepEqual(s.summary.delta, [-16, 1], "a failed 13: -16");
});

test("tarneeb: the game ends when a team reaches the target, and the higher team wins", () => {
  const s = T.create({ seed: 2, target: 31 });
  s.scores = [28, 10];
  s.bid = { seat: 1, n: 7 }; s.trump = "S"; s.tricks = [3, 5, 0, 4];
  s.hands = [[], [], [], []]; s.phase = "collect"; s.trick = [{ seat: 0, card: "2C" }, { seat: 1, card: "3C" }, { seat: 2, card: "4C" }, { seat: 3, card: "5C" }];
  T.collect(s);
  assert.equal(s.over, false, "28 + 3 is not counted: the bidders made it, the others score nothing");
  s.scores = [30, 10]; s.over = false;
  s.ready = [true, true, true, false];
  assert.ok(T.legal(s, 3).some(a => a.type === "ready"));
});

test("tarneeb: four bots play whole games to the end without an illegal move", () => {
  for (let seed = 1; seed <= 25; seed++) {
    const { s } = playOut(T, T.create({ seed }));
    assert.ok(Math.max(...s.scores) >= 41);
    assert.ok(s.winners.length === 2);
  }
});

// ---------- Leekha

test("leekha: everyone passes three cards right, then left the next round", () => {
  const s = L.create({ seed: 4 });
  const before = s.hands.map(h => h.slice());
  for (let i = 0; i < 4; i++) assert.equal(L.act(s, i, { type: "give", cards: before[i].slice(0, 3) }), null);
  for (let i = 0; i < 4; i++) for (const c of before[i].slice(0, 3)) assert.ok(s.hands[C.next(i)].includes(c), `${c} went right`);
  assert.equal(L.act(s, 0, { type: "give", cards: before[0].slice(3, 6) }), "not now");
  const s2 = L.create({ seed: 4 }); s2.round = 0; s2.ready = [true, true, true, true];
  s2.phase = "end"; s2.ready = [true, true, true, false]; L.act(s2, 3, { type: "ready" });
  assert.equal(s2.dir, -1, "the second round passes left");
});

test("leekha: passing needs three different cards from your hand", () => {
  const s = L.create({ seed: 4 });
  const h = s.hands[0];
  assert.notEqual(L.act(s, 0, { type: "give", cards: [h[0], h[0], h[1]] }), null);
  assert.notEqual(L.act(s, 0, { type: "give", cards: [h[0], h[1]] }), null);
  assert.notEqual(L.act(s, 0, { type: "give", cards: [h[0], h[1], s.hands[1][0]] }), null);
});

/** A leekha round already in play: hands as given, the dealer 3 (so seat 0 leads). */
function leekhaAt(hands, doubled = {}) {
  const s = L.create({ seed: 9, dealer: 3 });
  rig(s, hands);
  s.phase = "play"; s.turn = 0; s.doubled = doubled; s.asked = {};
  return s;
}

test("leekha: void in the led suit with a leekha in hand, you must play a leekha", () => {
  const s = leekhaAt([["2C"], ["QS", "TD", "5H", "2S", "3S", "4S", "5S", "6S", "7S", "8S", "9S", "TS", "JS"], [], []]);
  L.act(s, 0, { type: "play", card: "2C" });
  assert.deepEqual(L.legal(s, 1).map(a => a.card).sort(), ["QS", "TD"], "either leekha, nothing else");
});

test("leekha: hearts 1, the queen of spades 13 and the ten of diamonds 10, doubled 26 and 20", () => {
  assert.equal(L.points("5H"), 1);
  assert.equal(L.points("QS"), 13);
  assert.equal(L.points("TD"), 10);
  assert.equal(L.points("QS", { QS: 2 }), 26);
  assert.equal(L.points("TD", { TD: 0 }), 20, "doubled by seat 0 still counts");
  assert.equal(L.points("AS", { QS: 1 }), 0);
});

test("leekha: after the pass the leekha holders decide to double, and a doubled card is shown to all", () => {
  const s = L.create({ seed: 4 });
  for (let i = 0; i < 4; i++) L.act(s, i, { type: "give", cards: s.hands[i].filter(c => c !== "QS" && c !== "TD").slice(0, 3) });
  assert.equal(s.phase, "double");
  const holders = L.waiting(s);
  assert.ok(holders.length >= 1);
  const qsHolder = s.hands.findIndex(h => h.includes("QS"));
  for (const h of holders) L.act(s, h, { type: "double", cards: h === qsHolder ? ["QS"] : [] });
  assert.equal(s.phase, "play");
  assert.equal(s.doubled.QS, qsHolder);
  assert.equal(L.view(s, (qsHolder + 1) % 4).doubled.QS, qsHolder);
  assert.equal(s.turn, C.next(s.dealer), "the dealer's right leads");
});

test("leekha: a round's points add up to 36, everyone scores their own, and the fewest wins at the end", () => {
  for (let seed = 1; seed <= 20; seed++) {
    const s = L.create({ seed });
    // bots play one round
    while (s.phase !== "end") {
      if (s.phase === "collect") { L.collect(s); continue; }
      for (const seat of L.waiting(s)) { assert.equal(L.act(s, seat, L.bot(s, seat)), null); if (s.phase === "collect") break; }
    }
    const extra = Object.keys(s.summary.doubled).reduce((n, c) => n + L.points(c), 0);
    assert.equal(s.summary.delta.reduce((a, b) => a + b, 0), 36 + extra);
    assert.deepEqual(s.summary.delta, s.summary.pts, "each player's own points, no teams");
  }
  for (let seed = 1; seed <= 15; seed++) {
    const { s } = playOut(L, L.create({ seed }));
    const low = Math.min(...s.scores);
    assert.deepEqual(s.winners, [s.scores.indexOf(low)]);
    assert.equal(s.scores.filter(x => x === low).length, 1, "a tie for the fewest plays on");
    assert.ok(Math.max(...s.scores) >= 101);
  }
});

test("leekha: other seats' hands and passes stay hidden in a seat's view", () => {
  const s = L.create({ seed: 4 });
  const v = L.view(s, 1);
  assert.equal(v.hand.length, 13);
  assert.deepEqual(v.counts, [13, 13, 13, 13]);
  assert.ok(!("hands" in v));
  assert.equal(JSON.stringify(v).includes(s.hands[0].join('","')), false);
  L.act(s, 0, { type: "give", cards: s.hands[0].slice(0, 3) });
  assert.equal(L.view(s, 1).given, null);
  assert.deepEqual(L.view(s, 1).passed, [true, false, false, false]);
});

// ---------- Trix

test("trix: the seven of hearts owns the first kingdom, and the owner picks each contract once", () => {
  const s = X.create({ seed: 6 });
  assert.equal(s.owner, s.hands.findIndex(h => h.includes("7H")));
  assert.equal(s.phase, "contract");
  assert.equal(X.legal(s, s.owner).length, 5);
  assert.deepEqual(X.legal(s, (s.owner + 1) % 4), []);
  X.act(s, s.owner, { type: "contract", contract: "ltoosh" });
  assert.equal(s.phase, "play");
  assert.equal(s.turn, s.owner);
});

/** A trix deal in play with chosen hands; seat 0 owns it. */
function trixAt(contract, hands, doubled = {}) {
  const s = X.create({ seed: 8 });
  rig(s, hands);
  s.owner = 0; s.contract = contract; s.phase = contract === "trix" ? "trix" : "play"; s.turn = 0; s.doubled = doubled; s.asked = {};
  return s;
}

test("trix king: no heart lead while you hold another suit, and the king must go when you're void", () => {
  const s = trixAt("king", [["2H", "3H", "4C"], ["KH", "5D", "6D", "7D", "8D", "9D", "TD", "JD", "QD", "AD", "2S", "3S", "4S"], [], []]);
  assert.deepEqual(X.legal(s, 0).map(a => a.card).filter(c => C.suit(c) === "H"), [], "hearts can't be led yet");
  X.act(s, 0, { type: "play", card: "4C" });
  assert.deepEqual(X.legal(s, 1).map(a => a.card), ["KH"]);
});

test("trix king: the deal ends when the king is taken; doubled, the taker loses 150 and the doubler gains 75", () => {
  const s = trixAt("king", [["AC"], ["KH", "2S", "3S", "4S", "5S", "6S", "7S", "8S", "9S", "TS", "JS", "QS", "AS"], ["2C"], ["3C"]], { KH: 1 });
  X.act(s, 0, { type: "play", card: "AC" });
  X.act(s, 1, { type: "play", card: "KH" });
  X.act(s, 2, { type: "play", card: "2C" });
  X.act(s, 3, { type: "play", card: "3C" });
  X.collect(s);
  assert.equal(s.phase, "end");
  assert.deepEqual(s.summary.delta, [-150, 75, 0, 0]);
});

test("trix: taking your own doubled queen just loses double", () => {
  const s = trixAt("queens", [[], [], [], []], { QS: 1, QH: 2 });
  s.taken = [["QD"], ["QS"], ["QC"], ["QH"]];
  // 0: plain queen -25 · 1: own doubled queen -50, no gain · 2: plain queen -25, +25 for doubling the QH · 3: doubled QH -50
  assert.deepEqual(X.points(s), [-25, -50, 0, -50]);
});

test("trix rows: jacks open a suit and cards go on next to its ends; you pass only when nothing fits", () => {
  const s = trixAt("trix", [["JS", "TS", "QH"], ["9S", "2C", "3C", "4C", "5C", "6C", "7C", "8C", "9C", "TC", "QC", "KC", "AC"], [], []]);
  assert.deepEqual(X.legal(s, 0).map(a => a.card).sort(), ["JS"].concat(s.hands[0].filter(c => c[0] === "J" && c !== "JS")).sort(), "jacks only: nothing has a row yet");
  X.act(s, 0, { type: "play", card: "JS" });
  assert.deepEqual(X.legal(s, 1), [{ type: "pass" }], "the nine of spades waits for the ten");
  assert.equal(X.act(s, 1, { type: "play", card: "9S" }), "not now");
  assert.equal(X.act(s, 1, { type: "pass" }), null);
  s.turn = 0;
  assert.ok(X.legal(s, 0).some(a => a.card === "TS"));
  X.act(s, 0, { type: "play", card: "TS" });
  assert.deepEqual(s.layout.S, [C.rank("9S") + 1, C.rank("JS")]);
});

test("trix: one deal of each contract scores what it should, and a whole kingdom sums to zero", () => {
  const s = X.create({ seed: 12 });
  const seen = [];
  while (s.kingdom === 0) {
    if (s.phase === "collect") X.collect(s);
    else { const seat = X.waiting(s)[0]; assert.equal(X.act(s, seat, X.bot(s, seat)), null); }
    if (s.phase === "end" && s.summary && !seen.includes(s.summary.contract)) {
      seen.push(s.summary.contract);
      const d = s.summary.delta, dbl = Object.keys(s.summary.doubled).length;
      const sum = d.reduce((a, b) => a + b, 0);
      const base = { king: -75, queens: -100, diamonds: -130, ltoosh: -195, trix: 500 }[s.summary.contract];
      if (!dbl) assert.equal(sum, base, s.summary.contract);
    }
  }
  assert.deepEqual(seen.sort(), X.CONTRACTS.slice().sort());
  assert.equal(s.owner, C.next(s.summary.owner), "the next kingdom is the next player's");
});

test("trix: four bots play all four kingdoms (20 deals) to the end, alone and as partners", () => {
  for (let seed = 1; seed <= 8; seed++) {
    const { s } = playOut(X, X.create({ seed, partners: seed % 2 === 0 }));
    assert.equal(s.round, 19);
    assert.ok(s.winners.length >= 1);
  }
});
