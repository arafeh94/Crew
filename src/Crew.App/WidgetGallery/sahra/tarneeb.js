// Tarneeb, without the page: four players in two teams (seats 0 and 2 against 1 and 3), counter-clockwise.
// Bidding starts on the dealer's right: each bid (7 to 13 tricks) must be higher than the last, and a pass is out of
// the bidding for the round; it goes on until one bidder is left. All four passing deals again. The highest bidder
// names the trump suit (the tarneeb) and leads.
// Scoring: a team that makes its bid scores the tricks it took (all 13: 16, or 26 when it bid 13); the other team
// scores nothing. A team that falls short loses its bid (16 for a failed 13) and the other team scores its tricks.
// The first team to reach the target (41 by default) at the end of a round wins.
// Every game here has the same shape: create, legal, act, collect, waiting, view, bot. Loaded by index.html
// (window.SahraTarneeb) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./cards.js"));
  else root.SahraTarneeb = make(root.SahraCards);
})(typeof self !== "undefined" ? self : this, function (C) {
  const TARGETS = [31, 41, 61];

  function create(o = {}) {
    const s = {
      game: "tarneeb", seed: (o.seed >>> 0) || 1, target: TARGETS.includes(o.target) ? o.target : 41, round: -1,
      dealer: Number.isInteger(o.dealer) ? o.dealer % 4 : 3, scores: [0, 0], over: false, winners: null, seq: 0,
      hands: [[], [], [], []], trick: [], last: null, tricks: [0, 0, 0, 0], ready: [false, false, false, false], summary: null,
    };
    newRound(s, true);
    return s;
  }

  function newRound(s, first) {
    s.round++;
    if (!first) s.dealer = C.next(s.dealer);
    s.hands = C.deal(s.seed, s.round);
    s.phase = "bid"; s.turn = C.next(s.dealer);
    s.bid = null; s.bids = [null, null, null, null]; s.passed = [false, false, false, false]; s.trump = null;
    s.trick = []; s.last = null; s.tricks = [0, 0, 0, 0]; s.played = []; s.ready = [false, false, false, false]; s.summary = null;
    s.seq++;
  }

  /** The actions seat may take now. */
  function legal(s, seat) {
    if (s.phase === "end") return s.ready[seat] ? [] : [{ type: "ready" }];
    if (seat !== s.turn) return [];
    if (s.phase === "bid") {
      const out = [{ type: "pass" }];
      for (let n = s.bid ? s.bid.n + 1 : 7; n <= 13; n++) out.push({ type: "bid", n });
      return out;
    }
    if (s.phase === "trump") return C.SUITS.split("").map(suit => ({ type: "trump", suit }));
    if (s.phase === "play") return C.follow(s.hands[seat], s.trick).map(card => ({ type: "play", card }));
    return [];
  }

  /** The seats that may act now (more than one only between rounds). */
  function waiting(s) {
    if (s.phase === "end") return [0, 1, 2, 3].filter(i => !s.ready[i]);
    if (s.phase === "bid" || s.phase === "trump" || s.phase === "play") return [s.turn];
    return [];
  }

  const same = (a, b) => a.type === b.type && a.n === b.n && a.suit === b.suit && a.card === b.card;

  /** Does `a` for `seat`. Returns null, or why it can't. */
  function act(s, seat, a) {
    if (!a || !legal(s, seat).some(x => same(x, a))) return "not now";
    if (a.type === "ready") { s.ready[seat] = true; if (s.ready.every(Boolean)) { if (s.over) s.phase = "over"; else newRound(s, false); } s.seq++; return null; }
    if (s.phase === "bid") {
      if (a.type === "pass") { s.passed[seat] = true; s.bids[seat] = "pass"; }
      else { s.bid = { seat, n: a.n }; s.bids[seat] = a.n; }
      const left = [0, 1, 2, 3].filter(i => !s.passed[i]);
      if (!s.bid && !left.length) { newRound(s, false); s.summary = { redeal: true }; return null; }
      if (s.bid && (s.bid.n === 13 || (left.length === 1 && left[0] === s.bid.seat))) { s.phase = "trump"; s.turn = s.bid.seat; }
      else { let t = C.next(seat); while (s.passed[t]) t = C.next(t); s.turn = t; }
    } else if (s.phase === "trump") {
      s.trump = a.suit; s.phase = "play"; s.turn = s.bid.seat; s.summary = null;
    } else if (s.phase === "play") {
      C.remove(s.hands[seat], a.card);
      s.trick.push({ seat, card: a.card }); s.played.push(a.card);
      if (s.trick.length === 4) { s.phase = "collect"; s.turn = C.winner(s.trick, s.trump); }
      else s.turn = C.next(seat);
    }
    s.seq++;
    return null;
  }

  /** After a full trick has been shown: the winner takes it and leads; after the 13th, the round is scored. */
  function collect(s) {
    if (s.phase !== "collect") return;
    const w = C.winner(s.trick, s.trump);
    s.tricks[w]++;
    s.last = { cards: s.trick, winner: w };
    s.trick = []; s.turn = w; s.phase = "play";
    if (s.hands.every(h => !h.length)) score(s);
    s.seq++;
  }

  function score(s) {
    const bt = C.team(s.bid.seat), ot = 1 - bt, n = s.bid.n;
    const took = [s.tricks[0] + s.tricks[2], s.tricks[1] + s.tricks[3]];
    const delta = [0, 0];
    const made = took[bt] >= n;
    if (made) delta[bt] = took[bt] === 13 ? (n === 13 ? 26 : 16) : took[bt];
    else { delta[bt] = -(n === 13 ? 16 : n); delta[ot] = took[ot]; }
    s.scores[0] += delta[0]; s.scores[1] += delta[1];
    s.summary = { bid: { seat: s.bid.seat, n }, trump: s.trump, took, delta, made };
    const top = Math.max(...s.scores);
    if (top >= s.target && s.scores[0] !== s.scores[1]) { s.over = true; s.winners = s.scores[0] > s.scores[1] ? [0, 2] : [1, 3]; }
    s.phase = "end"; s.ready = [false, false, false, false];
  }

  function view(s, seat) {
    const v = C.baseView(s, seat);
    v.target = s.target; v.bid = s.bid; v.bids = s.bids.slice(); v.trump = s.trump; v.teams = true;
    v.legal = seat >= 0 ? legal(s, seat) : [];
    return v;
  }

  // ---------- the bot

  /** About how many tricks a hand takes with suit `trump` (null: just its high cards). */
  function strength(hand, trump) {
    let t = 0;
    for (const su of C.SUITS) {
      const cards = C.ofSuit(hand, su), len = cards.length, r = new Set(cards.map(c => c[0]));
      if (r.has("A")) t += 1;
      if (r.has("K")) t += len >= 2 ? 0.8 : 0.3;
      if (r.has("Q")) t += len >= 3 ? 0.45 : 0.1;
      if (su === trump) { t += Math.max(0, len - 3) * 0.9; if (r.has("J")) t += 0.3; }
      else if (trump && len <= 1 && C.ofSuit(hand, trump).length >= 3) t += len === 0 ? 0.8 : 0.4; // ruffing
    }
    return t;
  }

  /** The suit that makes the hand strongest. */
  function bestTrump(hand) {
    let best = "S", sc = -1;
    for (const su of C.SUITS) { const x = strength(hand, su) + C.ofSuit(hand, su).length * 0.05; if (x > sc) { sc = x; best = su; } }
    return best;
  }

  function bot(s, seat) {
    const options = legal(s, seat);
    if (!options.length) return null;
    if (s.phase === "end") return { type: "ready" };
    const hand = s.hands[seat];
    if (s.phase === "bid") {
      const mine = strength(hand, bestTrump(hand));
      // The partner's bid says they are strong; a raise over the partner needs more.
      const pb = s.bids[C.partner(seat)], partnerHelps = typeof pb === "number" ? 3.4 : 2.6;
      const can = Math.floor(mine + partnerHelps);
      const want = s.bid ? s.bid.n + 1 : 7;
      if (s.bid && C.team(s.bid.seat) === C.team(seat) && s.bid.n >= can - 1) return { type: "pass" };
      return can >= want && want <= 13 ? { type: "bid", n: want } : { type: "pass" };
    }
    if (s.phase === "trump") return { type: "trump", suit: bestTrump(hand) };
    return { type: "play", card: playCard(s, seat) };
  }

  /** The highest card still out in a suit (not played and not in this hand). */
  function topOut(s, seat, su) {
    const gone = new Set([...s.played, ...s.hands[seat]]);
    for (let r = 12; r >= 0; r--) { const c = C.RANKS[r] + su; if (!gone.has(c)) return c; }
    return null;
  }

  function playCard(s, seat) {
    const hand = s.hands[seat], legalCards = C.follow(hand, s.trick), trump = s.trump;
    const nonTrump = legalCards.filter(c => C.suit(c) !== trump);
    if (!s.trick.length) {
      // Lead a winner when there is one, draw trumps when our team bid and we hold many, else a low card from a long suit.
      const ours = C.team(s.bid.seat) === C.team(seat);
      const trumps = C.ofSuit(hand, trump);
      if (ours && trumps.length >= 4 && topOut(s, seat, trump) && C.rank(C.highest(trumps)) > C.rank(topOut(s, seat, trump))) return C.highest(trumps);
      for (const c of nonTrump) { const t = topOut(s, seat, C.suit(c)); if (C.suit(c) !== trump && (!t || C.rank(c) > C.rank(t)) && C.ofSuit(hand, C.suit(c)).length <= 5 && c[0] !== "2") { if (C.highest(C.ofSuit(hand, C.suit(c))) === c) return c; } }
      const pool = nonTrump.length ? nonTrump : legalCards;
      const bySuit = {}; for (const c of pool) (bySuit[C.suit(c)] = bySuit[C.suit(c)] || []).push(c);
      const longest = Object.values(bySuit).sort((a, b) => b.length - a.length)[0];
      return C.lowest(longest);
    }
    const led = C.suit(s.trick[0].card), b = C.best(s.trick, trump);
    const partnerWins = b.seat === C.partner(seat);
    const winners = legalCards.filter(c => C.beats(c, b.card, led, trump));
    const last = s.trick.length === 3;
    // A partner's trick that will hold: keep the good cards.
    const partnerSafe = partnerWins && (last || (C.suit(b.card) === led && (!topOut(s, seat, led) || C.rank(b.card) > C.rank(topOut(s, seat, led)))) || (partnerWins && C.suit(b.card) === trump && led !== trump));
    if (partnerSafe || !winners.length) return discard(legalCards, trump, led);
    // Win as cheaply as possible; in second seat only with a card that is likely to hold.
    const cheapest = winners.slice().sort((x, y) => (C.suit(x) === trump) - (C.suit(y) === trump) || C.rank(x) - C.rank(y))[0];
    if (!last && C.suit(cheapest) === led) {
      // Not the last to play: a card that a higher one still out can beat is worth playing only if we hold the top.
      const t = topOut(s, seat, led), top = C.highest(winners.filter(c => C.suit(c) === led));
      if (t && C.rank(t) > C.rank(cheapest) && C.rank(top) > C.rank(t)) return top;
    }
    return cheapest;
  }

  /** The least useful card: low, not a trump if it can help it, not breaking a winner. */
  function discard(cards, trump, led) {
    const sameLed = cards.filter(c => C.suit(c) === led);
    if (sameLed.length) return C.lowest(sameLed);
    const plain = cards.filter(c => C.suit(c) !== trump);
    return C.lowest(plain.length ? plain : cards);
  }

  return { TARGETS, create, legal, act, collect, waiting, view, bot, strength };
});
