// Sahra's playing cards, without the page: the deck, a seeded shuffle, tricks, and what every card game shares.
// A card is two letters, rank then suit: "AS" (ace of spades), "TD" (ten of diamonds), "2C". Seats are 0-3; play
// goes counter-clockwise, as at an Arab table, so the next seat (seat + 1) sits on your right.
// Loaded by index.html (window.SahraCards) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.SahraCards = make();
})(typeof self !== "undefined" ? self : this, function () {
  const RANKS = "23456789TJQKA", SUITS = "SHDC";
  const NAMES = { S: "spades", H: "hearts", D: "diamonds", C: "clubs" };
  const rank = c => RANKS.indexOf(c[0]);
  const suit = c => c[1];
  const isCard = c => typeof c === "string" && c.length === 2 && RANKS.includes(c[0]) && SUITS.includes(c[1]);
  const next = (seat, n = 4) => (seat + 1) % n;
  const prev = (seat, n = 4) => (seat + n - 1) % n;
  const partner = seat => (seat + 2) % 4;
  const team = seat => seat % 2;

  function deck() {
    const d = [];
    for (const s of SUITS) for (const r of RANKS) d.push(r + s);
    return d;
  }

  /** A seeded random source (mulberry32): the same seed always deals the same cards. */
  function rng(seed) {
    let a = (seed >>> 0) || 1;
    return () => {
      a = (a + 0x6D2B79F5) >>> 0;
      let t = a;
      t = Math.imul(t ^ (t >>> 15), t | 1);
      t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }

  function shuffle(list, rand) {
    const a = list.slice();
    for (let i = a.length - 1; i > 0; i--) { const j = Math.floor(rand() * (i + 1)); [a[i], a[j]] = [a[j], a[i]]; }
    return a;
  }

  /** Spades, hearts, clubs, diamonds (black and red take turns), low to high within a suit. */
  const ORDER = { S: 0, H: 1, C: 2, D: 3 };
  const sort = hand => hand.slice().sort((a, b) => ORDER[suit(a)] - ORDER[suit(b)] || rank(a) - rank(b));

  /** Thirteen cards for each seat, sorted. The deal for game `seed`, round `round`. */
  function deal(seed, round) {
    const d = shuffle(deck(), rng((seed >>> 0) + Math.imul(round + 1, 0x9E3779B1)));
    return [0, 1, 2, 3].map(i => sort(d.slice(i * 13, i * 13 + 13)));
  }

  /** Whether card a beats the trick's best card b so far (led suit `led`, trump `trump` or null). */
  function beats(a, b, led, trump) {
    if (suit(a) === suit(b)) return rank(a) > rank(b);
    if (trump && suit(a) === trump) return true;
    return false;
  }

  /** The seat that takes the trick: [{seat, card}], led by the first. */
  function winner(trick, trump) {
    const led = suit(trick[0].card);
    let best = trick[0];
    for (const t of trick) if (beats(t.card, best.card, led, trump)) best = t;
    return best.seat;
  }

  /** The cards that may go on the trick: the led suit when you have it, else any. */
  function follow(hand, trick) {
    if (!trick.length) return hand.slice();
    const led = suit(trick[0].card), same = hand.filter(c => suit(c) === led);
    return same.length ? same : hand.slice();
  }

  const remove = (hand, card) => { const i = hand.indexOf(card); if (i >= 0) hand.splice(i, 1); return i >= 0; };
  const has = (hand, card) => hand.includes(card);
  const ofSuit = (hand, s) => hand.filter(c => suit(c) === s);

  /** The card in the trick winning so far ({seat, card}), or null. */
  function best(trick, trump) {
    if (!trick.length) return null;
    const seat = winner(trick, trump);
    return trick.find(t => t.seat === seat);
  }

  // ---------- the bots' common moves (they only use their own hand and what's on the table)

  /** The lowest card of a list (by rank; ties by the order given). */
  const lowest = cards => cards.reduce((m, c) => rank(c) < rank(m) ? c : m);
  const highest = cards => cards.reduce((m, c) => rank(c) > rank(m) ? c : m);

  /**
   * For games where taking tricks hurts: the card to play from `legal` so the trick is lost if possible, giving up
   * the highest card that still loses; when every card wins, the highest (it is taken anyway). `danger(c)` rates how
   * bad a card is to keep (higher = get rid of it first) and picks the discard when void.
   */
  function duck(legal, trick, trump, danger) {
    if (!trick.length) return null;
    const led = suit(trick[0].card), b = best(trick, trump);
    const losers = legal.filter(c => !beats(c, b.card, led, trump));
    const offSuit = legal.every(c => suit(c) !== led);
    if (offSuit) return legal.slice().sort((x, y) => danger(y) - danger(x) || rank(y) - rank(x))[0];
    if (losers.length) return highest(losers);
    return trick.length === 3 ? highest(legal) : lowest(legal);
  }

  /** The base of every card game's view for one seat: what anyone at the table may see. */
  function baseView(s, seat) {
    return {
      game: s.game, seat, round: s.round, phase: s.phase, turn: s.turn, dealer: s.dealer, seq: s.seq,
      hand: seat >= 0 ? sort(s.hands[seat]) : [], counts: s.hands.map(h => h.length),
      trick: s.trick.map(t => ({ seat: t.seat, card: t.card })), last: s.last, taken: s.tricks.slice(),
      scores: s.scores.slice(), summary: s.summary, over: s.over, winners: s.winners, ready: s.ready.slice(),
    };
  }

  return {
    RANKS, SUITS, NAMES, rank, suit, isCard, next, prev, partner, team, deck, rng, shuffle, sort, deal, beats, winner,
    follow, remove, has, ofSuit, best, lowest, highest, duck, baseView,
  };
});
