// Trix, without the page: four players (or two teams of partners sitting opposite, scores added), counter-clockwise.
// Four kingdoms. Whoever holds the seven of hearts in the first deal owns the first kingdom; then it passes right.
// In their kingdom the owner chooses, deal by deal, each of the five contracts once:
//   king      the king of hearts costs whoever takes it 75. Hearts can't be led while you hold another suit, and
//             you must play the king when you can't follow suit. Ends when the king is taken.
//   queens    each queen taken costs 25. Ends when all four are taken.
//   diamonds  each diamond taken costs 10. Ends when all thirteen are taken.
//   ltoosh    each trick taken costs 15.
//   trix      no tricks: the jacks start four rows that grow down to the 2 and up to the ace, one card next to a
//             card already there. You must play when you can, else pass. 200, 150, 100, 50 for going out
//             first, second, third, last.
// Doubles: in king and queens, whoever holds the king of hearts or a queen may show it to double it. Whoever then
// takes it loses double (150, 50) and the one who doubled gains its value (75, 25); taking your own doubled card
// just loses double. The owner leads every trick contract and starts the trix rows. Highest total wins.
// Loaded by index.html (window.SahraTrix) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./cards.js"));
  else root.SahraTrix = make(root.SahraCards);
})(typeof self !== "undefined" ? self : this, function (C) {
  const CONTRACTS = ["king", "queens", "diamonds", "ltoosh", "trix"];
  const QUEENS = ["QS", "QH", "QD", "QC"];
  const PLACES = [200, 150, 100, 50];
  const J = C.rank("J0");

  function create(o = {}) {
    const s = {
      game: "trix", seed: (o.seed >>> 0) || 1, partners: !!o.partners, round: -1, kingdom: 0, owner: -1, done: [],
      dealer: -1, scores: [0, 0, 0, 0], over: false, winners: null, seq: 0,
      hands: [[], [], [], []], trick: [], last: null, tricks: [0, 0, 0, 0], ready: [false, false, false, false], summary: null,
    };
    newRound(s);
    return s;
  }

  function newRound(s) {
    s.round++;
    s.hands = C.deal(s.seed, s.round);
    if (s.owner < 0) s.owner = s.hands.findIndex(h => h.includes("7H"));
    s.dealer = C.prev(s.owner);
    s.phase = "contract"; s.turn = s.owner; s.contract = null;
    s.doubled = {}; s.asked = {};
    s.trick = []; s.last = null; s.tricks = [0, 0, 0, 0]; s.taken = [[], [], [], []]; s.played = [];
    s.layout = { S: null, H: null, D: null, C: null }; s.finish = []; s.passes = 0;
    s.ready = [false, false, false, false]; s.summary = null;
    s.seq++;
  }

  // ---------- what may be played

  function playable(s, seat) {
    const hand = s.hands[seat];
    if (s.phase === "trix") return hand.filter(c => fits(s.layout, c));
    if (!s.trick.length) {
      if (s.contract === "king") { const other = hand.filter(c => C.suit(c) !== "H"); if (other.length) return other; }
      return hand.slice();
    }
    const led = C.suit(s.trick[0].card), same = C.ofSuit(hand, led);
    if (same.length) return same;
    if (s.contract === "king" && C.has(hand, "KH")) return ["KH"];
    return hand.slice();
  }

  /** Whether a card can go on the trix rows: a jack, or next to the end of its suit's row. */
  function fits(layout, c) {
    const row = layout[C.suit(c)], r = C.rank(c);
    if (!row) return r === J;
    return r === row[0] - 1 || r === row[1] + 1;
  }

  function legal(s, seat) {
    if (s.phase === "end") return s.ready[seat] ? [] : [{ type: "ready" }];
    if (s.phase === "contract") return seat === s.owner ? CONTRACTS.filter(c => !s.done.includes(c)).map(c => ({ type: "contract", contract: c })) : [];
    if (s.phase === "double") return s.asked[seat] ? [{ type: "double", cards: s.asked[seat] }] : [];
    if ((s.phase === "play" || s.phase === "trix") && seat === s.turn) {
      const cards = playable(s, seat).map(card => ({ type: "play", card }));
      return cards.length || s.phase !== "trix" ? cards : [{ type: "pass" }];
    }
    return [];
  }

  function waiting(s) {
    if (s.phase === "end") return [0, 1, 2, 3].filter(i => !s.ready[i]);
    if (s.phase === "double") return Object.keys(s.asked).map(Number);
    if (s.phase === "contract") return [s.owner];
    if (s.phase === "play" || s.phase === "trix") return [s.turn];
    return [];
  }

  function act(s, seat, a) {
    if (!a || typeof a.type !== "string") return "not now";
    if (a.type === "ready") {
      if (s.phase !== "end" || s.ready[seat]) return "not now";
      s.ready[seat] = true;
      if (s.ready.every(Boolean)) {
        if (s.over) s.phase = "over";
        else newRound(s);
      }
    } else if (a.type === "contract") {
      if (s.phase !== "contract" || seat !== s.owner || !CONTRACTS.includes(a.contract) || s.done.includes(a.contract)) return "not now";
      s.contract = a.contract;
      if (a.contract === "king" || a.contract === "queens") {
        const eligible = a.contract === "king" ? ["KH"] : QUEENS;
        for (let i = 0; i < 4; i++) { const cs = eligible.filter(c => C.has(s.hands[i], c)); if (cs.length) s.asked[i] = cs; }
        s.phase = "double";
      } else begin(s);
    } else if (a.type === "double") {
      if (s.phase !== "double" || !s.asked[seat]) return "not now";
      for (const c of Array.isArray(a.cards) ? a.cards : []) if (s.asked[seat].includes(c)) s.doubled[c] = seat;
      delete s.asked[seat];
      if (!Object.keys(s.asked).length) begin(s);
    } else if (a.type === "pass") {
      if (s.phase !== "trix" || seat !== s.turn || playable(s, seat).length) return "not now";
      s.passes++;
      nextTrix(s, seat);
    } else if (a.type === "play") {
      if ((s.phase !== "play" && s.phase !== "trix") || seat !== s.turn || !playable(s, seat).includes(a.card)) return "not now";
      C.remove(s.hands[seat], a.card); s.played.push(a.card);
      if (s.phase === "trix") {
        const su = C.suit(a.card), r = C.rank(a.card), row = s.layout[su];
        s.layout[su] = row ? [Math.min(row[0], r), Math.max(row[1], r)] : [r, r];
        s.last = { cards: [{ seat, card: a.card }], winner: -1 };
        if (!s.hands[seat].length) s.finish.push(seat);
        if (s.finish.length >= 3) { const rest = [0, 1, 2, 3].find(i => !s.finish.includes(i)); if (rest != null) s.finish.push(rest); score(s); }
        else nextTrix(s, seat);
      } else {
        s.trick.push({ seat, card: a.card });
        if (s.trick.length === 4) { s.phase = "collect"; s.turn = C.winner(s.trick, null); }
        else s.turn = C.next(seat);
      }
    } else return "not now";
    s.seq++;
    return null;
  }

  function begin(s) {
    s.asked = {};
    s.phase = s.contract === "trix" ? "trix" : "play";
    s.turn = s.owner;
  }

  function nextTrix(s, seat) {
    let t = C.next(seat);
    while (!s.hands[t].length) t = C.next(t);
    s.turn = t;
  }

  /** Whether the bad cards of this contract are all taken (the deal stops early). */
  function finished(s) {
    if (s.contract === "king") return s.taken.some(t => t.includes("KH"));
    if (s.contract === "queens") return QUEENS.every(q => s.taken.some(t => t.includes(q)));
    if (s.contract === "diamonds") return s.taken.reduce((n, t) => n + C.ofSuit(t, "D").length, 0) === 13;
    return s.hands.every(h => !h.length);
  }

  function collect(s) {
    if (s.phase !== "collect") return;
    const w = C.winner(s.trick, null);
    s.tricks[w]++;
    for (const t of s.trick) s.taken[w].push(t.card);
    s.last = { cards: s.trick, winner: w };
    s.trick = []; s.turn = w; s.phase = "play";
    if (finished(s)) score(s);
    s.seq++;
  }

  /** What each seat scores for the deal so far (also shown while it is played). */
  function points(s) {
    const d = [0, 0, 0, 0];
    const bad = (card, base) => {
      const taker = [0, 1, 2, 3].find(i => s.taken[i].includes(card));
      if (taker == null) return;
      const by = s.doubled[card];
      if (by == null) { d[taker] -= base; return; }
      d[taker] -= base * 2;
      if (by !== taker) d[by] += base;
    };
    if (s.contract === "king") bad("KH", 75);
    else if (s.contract === "queens") QUEENS.forEach(q => bad(q, 25));
    else if (s.contract === "diamonds") for (let i = 0; i < 4; i++) d[i] -= 10 * C.ofSuit(s.taken[i], "D").length;
    else if (s.contract === "ltoosh") for (let i = 0; i < 4; i++) d[i] -= 15 * s.tricks[i];
    else if (s.contract === "trix") s.finish.forEach((seat, i) => { d[seat] += PLACES[i]; });
    return d;
  }

  function score(s) {
    const d = points(s);
    for (let i = 0; i < 4; i++) s.scores[i] += d[i];
    s.done.push(s.contract);
    s.summary = { contract: s.contract, owner: s.owner, kingdom: s.kingdom, delta: d, doubled: { ...s.doubled }, finish: s.finish.slice() };
    if (s.done.length === CONTRACTS.length) {
      s.done = []; s.kingdom++; s.owner = C.next(s.owner);
      if (s.kingdom === 4) {
        s.over = true;
        if (s.partners) { const t = teamScores(s); s.winners = t[0] === t[1] ? [0, 1, 2, 3] : t[0] > t[1] ? [0, 2] : [1, 3]; }
        else { const top = Math.max(...s.scores); s.winners = [0, 1, 2, 3].filter(i => s.scores[i] === top); }
      }
    }
    s.phase = "end"; s.turn = -1; s.ready = [false, false, false, false];
  }

  const teamScores = s => [s.scores[0] + s.scores[2], s.scores[1] + s.scores[3]];

  function view(s, seat) {
    const v = C.baseView(s, seat);
    v.teams = s.partners; v.teamScores = teamScores(s);
    v.owner = s.owner; v.kingdom = s.kingdom; v.contract = s.contract;
    v.done = s.phase === "end" && s.summary && !s.done.length ? CONTRACTS.slice() : s.done.slice();
    // Only your own seat, if you're asked: who is asked to double would tell everyone who holds the K♥ or a queen.
    v.doubled = { ...s.doubled }; v.asking = seat >= 0 && s.asked[seat] ? [seat] : [];
    v.layout = { ...s.layout }; v.finish = s.finish.slice(); v.pts = points(s);
    v.takenBad = s.taken.map(t => t.filter(c => c === "KH" || QUEENS.includes(c) || C.suit(c) === "D"));
    v.legal = seat >= 0 ? legal(s, seat) : [];
    return v;
  }

  // ---------- the bot

  /** How bad a contract looks for this hand (expected points lost; trix is a gain, so negative). */
  function risk(hand, contract) {
    const suits = {}; for (const su of C.SUITS) suits[su] = C.ofSuit(hand, su);
    const high = cs => cs.filter(c => C.rank(c) >= 9).length;
    if (contract === "king") {
      if (!C.has(hand, "KH")) return 12 + high(suits.H) * 3;
      const h = suits.H.length;
      return h >= 5 ? 22 : h >= 3 ? 45 : 70;
    }
    if (contract === "queens") {
      let r = 12;
      for (const q of QUEENS) if (C.has(hand, q)) r += suits[C.suit(q)].length >= 4 ? 8 : 20;
      for (const su of C.SUITS) if (!C.has(hand, "Q" + su) && suits[su].some(c => c[0] === "K" || c[0] === "A") && suits[su].length <= 2) r += 8;
      return r;
    }
    if (contract === "diamonds") return 18 + high(suits.D) * 9 + Math.max(0, suits.D.length - 3) * 4;
    if (contract === "ltoosh") return 20 + hand.filter(c => C.rank(c) >= 10).length * 7;
    // trix: the more jacks and runs from them, the sooner you go out.
    const jacks = hand.filter(c => c[0] === "J").length;
    return -(90 + jacks * 35);
  }

  function danger(s, seat, c) {
    const su = C.suit(c), r = C.rank(c);
    if (s.contract === "king") { if (c === "KH") return 200; if (su === "H") return 50 + r; return r; }
    if (s.contract === "queens") {
      if (QUEENS.includes(c)) return 150;
      if ((c[0] === "K" || c[0] === "A") && !s.played.includes("Q" + su) && !C.has(s.hands[seat], "Q" + su)) return 80 + r;
      return r;
    }
    if (s.contract === "diamonds") return su === "D" ? 60 + r : r;
    return r;
  }

  function bot(s, seat) {
    const options = legal(s, seat);
    if (!options.length) return null;
    const hand = s.hands[seat];
    if (s.phase === "end") return { type: "ready" };
    if (s.phase === "contract") {
      const left = options.map(o => o.contract);
      return { type: "contract", contract: left.sort((a, b) => risk(hand, a) - risk(hand, b))[0] };
    }
    if (s.phase === "double") {
      const cards = s.asked[seat].filter(c => {
        const n = C.ofSuit(hand, C.suit(c)).length, lower = C.ofSuit(hand, C.suit(c)).filter(x => C.rank(x) < C.rank(c)).length;
        return c === "KH" ? n >= 5 && lower >= 3 : n >= 4 && lower >= 2;
      });
      return { type: "double", cards };
    }
    if (options[0].type === "pass") return { type: "pass" };
    const cards = options.map(o => o.card);
    if (cards.length === 1) return { type: "play", card: cards[0] };
    if (s.phase === "trix") return { type: "play", card: trixCard(s, seat, cards) };
    if (!s.trick.length) {
      // Lead the lowest card of a suit where the bad cards are not ours to lose.
      const scoreLead = c => danger(s, seat, c) * 2 + C.rank(c) - C.ofSuit(hand, C.suit(c)).length;
      return { type: "play", card: cards.slice().sort((a, b) => scoreLead(a) - scoreLead(b))[0] };
    }
    return { type: "play", card: C.duck(cards, s.trick, null, c => danger(s, seat, c)) };
  }

  /** In trix: the card that opens the most of our own next cards; a jack we can follow up beats one we can't. */
  function trixCard(s, seat, cards) {
    const hand = s.hands[seat];
    const value = c => {
      const su = C.suit(c), r = C.rank(c), mine = C.ofSuit(hand, su).map(C.rank);
      let v = 0;
      if (mine.includes(r - 1) || mine.includes(r + 1)) v += 3;
      v += mine.filter(x => (r <= J ? x < r : x > r)).length * 0.5; // more to come in that direction
      if (r === J && mine.length <= 1) v -= 2;                      // opening a suit only for the others
      return v;
    };
    return cards.slice().sort((a, b) => value(b) - value(a))[0];
  }

  return { CONTRACTS, QUEENS, PLACES, create, legal, act, collect, waiting, view, bot, playable, points, risk };
});
