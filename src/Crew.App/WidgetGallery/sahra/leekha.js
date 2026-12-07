// Leekha, without the page: four players, each for themself, counter-clockwise, no trump.
// Each round everyone passes three cards: to the right in even rounds, to the left in odd ones. Then whoever holds
// the queen of spades or the ten of diamonds (the leekhas) may show it to double it. The player on the dealer's
// right leads. You must follow suit; when you can't and you hold a leekha, you must play one (either, when you
// hold both).
// Points are bad: each heart 1, the queen of spades 13 (26 doubled), the ten of diamonds 10 (20 doubled), 36 a
// round without doubles. Everyone keeps their own score. When someone reaches the end (101 by default) at the end of
// a round, whoever has the fewest points wins (a tie for the fewest plays on).
// Loaded by index.html (window.SahraLeekha) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./cards.js"));
  else root.SahraLeekha = make(root.SahraCards);
})(typeof self !== "undefined" ? self : this, function (C) {
  const TARGETS = [51, 101, 151];
  const LEEKHAS = ["QS", "TD"];
  const VALUE = { QS: 13, TD: 10 };

  /** What a card costs whoever takes it. */
  const points = (card, doubled) => VALUE[card] ? VALUE[card] * (doubled && doubled[card] != null ? 2 : 1) : C.suit(card) === "H" ? 1 : 0;

  function create(o = {}) {
    const s = {
      game: "leekha", seed: (o.seed >>> 0) || 1, target: TARGETS.includes(o.target) ? o.target : 101, round: -1,
      dealer: Number.isInteger(o.dealer) ? o.dealer % 4 : 3, scores: [0, 0, 0, 0], over: false, winners: null, seq: 0,
      hands: [[], [], [], []], trick: [], last: null, tricks: [0, 0, 0, 0], ready: [false, false, false, false], summary: null,
    };
    newRound(s, true);
    return s;
  }

  function newRound(s, first) {
    s.round++;
    if (!first) s.dealer = C.next(s.dealer);
    s.hands = C.deal(s.seed, s.round);
    s.phase = "pass"; s.turn = -1; s.dir = s.round % 2 === 0 ? 1 : -1; // 1: to the right (the next seat)
    s.given = [null, null, null, null]; s.got = [null, null, null, null];
    s.doubled = {}; s.asked = {}; // card → seat that doubled it; card → seat still to decide
    s.trick = []; s.last = null; s.tricks = [0, 0, 0, 0]; s.taken = [[], [], [], []]; s.played = []; s.pts = [0, 0, 0, 0];
    s.ready = [false, false, false, false]; s.summary = null;
    s.seq++;
  }

  const to = (s, seat) => s.dir === 1 ? C.next(seat) : C.prev(seat);

  /** The cards seat may play now. */
  function playable(s, seat) {
    const hand = s.hands[seat];
    if (!s.trick.length) return hand.slice();
    const led = C.suit(s.trick[0].card), same = C.ofSuit(hand, led);
    if (same.length) return same;
    const lk = hand.filter(c => LEEKHAS.includes(c));
    return lk.length ? lk : hand.slice();
  }

  function legal(s, seat) {
    if (s.phase === "end") return s.ready[seat] ? [] : [{ type: "ready" }];
    if (s.phase === "pass") return s.given[seat] ? [] : [{ type: "give", pick: 3 }];
    if (s.phase === "double") return s.asked[seat] ? [{ type: "double", cards: s.asked[seat] }] : [];
    if (s.phase === "play" && seat === s.turn) return playable(s, seat).map(card => ({ type: "play", card }));
    return [];
  }

  function waiting(s) {
    if (s.phase === "end") return [0, 1, 2, 3].filter(i => !s.ready[i]);
    if (s.phase === "pass") return [0, 1, 2, 3].filter(i => !s.given[i]);
    if (s.phase === "double") return Object.keys(s.asked).map(Number);
    if (s.phase === "play") return [s.turn];
    return [];
  }

  function act(s, seat, a) {
    if (!a || typeof a.type !== "string") return "not now";
    if (a.type === "ready") {
      if (s.phase !== "end" || s.ready[seat]) return "not now";
      s.ready[seat] = true;
      if (s.ready.every(Boolean)) { if (s.over) s.phase = "over"; else newRound(s, false); }
    } else if (a.type === "give") {
      if (s.phase !== "pass" || s.given[seat]) return "not now";
      const cards = Array.isArray(a.cards) ? [...new Set(a.cards)] : [];
      if (cards.length !== 3 || !cards.every(c => C.has(s.hands[seat], c))) return "pick three of your cards";
      s.given[seat] = cards;
      if (s.given.every(Boolean)) {
        for (let i = 0; i < 4; i++) for (const c of s.given[i]) C.remove(s.hands[i], c);
        for (let i = 0; i < 4; i++) { const t = to(s, i); s.hands[t].push(...s.given[i]); s.hands[t] = C.sort(s.hands[t]); s.got[t] = s.given[i].slice(); }
        s.phase = "double";
        for (let i = 0; i < 4; i++) { const lk = LEEKHAS.filter(c => C.has(s.hands[i], c)); if (lk.length) s.asked[i] = lk; }
        if (!Object.keys(s.asked).length) startPlay(s);
      }
    } else if (a.type === "double") {
      if (s.phase !== "double" || !s.asked[seat]) return "not now";
      const want = Array.isArray(a.cards) ? a.cards.filter(c => s.asked[seat].includes(c)) : [];
      for (const c of want) s.doubled[c] = seat;
      delete s.asked[seat];
      if (!Object.keys(s.asked).length) startPlay(s);
    } else if (a.type === "play") {
      if (s.phase !== "play" || seat !== s.turn || !playable(s, seat).includes(a.card)) return "not now";
      C.remove(s.hands[seat], a.card);
      s.trick.push({ seat, card: a.card }); s.played.push(a.card);
      if (s.trick.length === 4) { s.phase = "collect"; s.turn = C.winner(s.trick, null); }
      else s.turn = C.next(seat);
    } else return "not now";
    s.seq++;
    return null;
  }

  function startPlay(s) { s.phase = "play"; s.turn = C.next(s.dealer); }

  function collect(s) {
    if (s.phase !== "collect") return;
    const w = C.winner(s.trick, null);
    s.tricks[w]++;
    for (const t of s.trick) { s.taken[w].push(t.card); s.pts[w] += points(t.card, s.doubled); }
    s.last = { cards: s.trick, winner: w };
    s.trick = []; s.turn = w; s.phase = "play";
    if (s.hands.every(h => !h.length)) score(s);
    s.seq++;
  }

  function score(s) {
    const delta = s.pts.slice();
    for (let i = 0; i < 4; i++) s.scores[i] += delta[i];
    s.summary = { pts: s.pts.slice(), delta, doubled: { ...s.doubled }, leekhas: LEEKHAS.map(c => ({ card: c, seat: [0, 1, 2, 3].find(i => s.taken[i].includes(c)) })) };
    const low = Math.min(...s.scores), lowest = [0, 1, 2, 3].filter(i => s.scores[i] === low);
    if (Math.max(...s.scores) >= s.target && lowest.length === 1) { s.over = true; s.winners = lowest; }
    s.phase = "end"; s.ready = [false, false, false, false];
  }

  function view(s, seat) {
    const v = C.baseView(s, seat);
    v.target = s.target; v.teams = false; v.dir = s.dir; v.doubled = { ...s.doubled }; v.pts = s.pts.slice();
    v.passed = s.given.map(Boolean);
    v.given = seat >= 0 && s.given[seat] ? s.given[seat].slice() : null;
    v.got = seat >= 0 && s.phase !== "pass" && s.got[seat] ? s.got[seat].slice() : null;
    // Only your own seat, if you're asked: who is asked to double would tell everyone who holds a leekha.
    v.asking = seat >= 0 && s.asked[seat] ? [seat] : [];
    v.legal = seat >= 0 ? legal(s, seat) : [];
    return v;
  }

  // ---------- the bot

  /** How much a bot wants to be rid of a card. */
  function danger(s, seat, c) {
    if (c === "QS") return 100;
    if (c === "TD") return 90;
    const su = C.suit(c), r = C.rank(c), mine = C.ofSuit(s.hands[seat], su).length;
    if (su === "S" && r > 10 && !C.has(s.hands[seat], "QS") && !s.played.includes("QS")) return 60 + r; // A/K of spades catch the queen
    if (su === "D" && r > 8 && !C.has(s.hands[seat], "TD") && !s.played.includes("TD")) return 40 + r;
    if (su === "H") return 30 + r;
    return r + (mine <= 2 ? 8 : 0);
  }

  function bot(s, seat) {
    const options = legal(s, seat);
    if (!options.length) return null;
    const hand = s.hands[seat];
    if (s.phase === "end") return { type: "ready" };
    if (s.phase === "pass") {
      // Keep a leekha you can hide behind many low cards of its suit; pass the dangerous high cards.
      const keep = c => (c === "QS" && C.ofSuit(hand, "S").length >= 5) || (c === "TD" && C.ofSuit(hand, "D").length >= 5);
      const cards = hand.filter(c => !keep(c)).sort((a, b) => danger(s, seat, b) - danger(s, seat, a));
      return { type: "give", cards: cards.slice(0, 3) };
    }
    if (s.phase === "double") {
      // Double only a leekha that is well hidden: many cards of its suit, mostly low.
      const cards = s.asked[seat].filter(c => { const su = C.ofSuit(hand, C.suit(c)); return su.length >= 5 && su.filter(x => C.rank(x) < C.rank(c)).length >= 3; });
      return { type: "double", cards };
    }
    const cards = playable(s, seat);
    if (cards.length === 1) return { type: "play", card: cards[0] };
    if (!s.trick.length) {
      // Lead low from a suit that isn't dangerous to win.
      const safe = cards.filter(c => !(C.suit(c) === "H" && C.rank(c) > 8) && c !== "QS" && c !== "TD" && !(C.suit(c) === "S" && C.rank(c) > 9 && !s.played.includes("QS")));
      const pool = safe.length ? safe : cards;
      return { type: "play", card: pool.slice().sort((a, b) => C.rank(a) - C.rank(b) || C.ofSuit(hand, C.suit(a)).length - C.ofSuit(hand, C.suit(b)).length)[0] };
    }
    const led = C.suit(s.trick[0].card), b = C.best(s.trick, null);
    if (cards.every(c => C.suit(c) !== led) && b.seat !== seat) {
      // Void and someone else takes the trick: everyone plays for themself, so give them the worst card.
      const load = cards.slice().sort((x, y) => points(y, s.doubled) - points(x, s.doubled) || C.rank(y) - C.rank(x));
      return { type: "play", card: load[0] };
    }
    return { type: "play", card: C.duck(cards, s.trick, null, c => danger(s, seat, c)) };
  }

  return { TARGETS, LEEKHAS, points, create, legal, act, collect, waiting, view, bot, playable };
});
