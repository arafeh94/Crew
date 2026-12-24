// Tawla's rules, without the page: Mahbusa and Sheshbesh. Two players, 0 and 1. Each counts the points from their own
// side: 24 is where they come from, 1 to 6 their home, 25 the bar, 0 off the board. My point r is the other's 25 - r.
// A state is plain data: {game, c: [counts, counts], pin: [r|0 per point, …]}, never changed in place.
// Loaded by index.html (window.TawlaRules) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.TawlaRules = make();
})(typeof self !== "undefined" ? self : this, function () {
  const BAR = 25, OFF = 0, START = 24, ALL = 15;
  const GAMES = { mahbusa: { name: "Mahbusa", start: { 24: 15 } }, sheshbesh: { name: "Sheshbesh", start: { 24: 2, 13: 5, 8: 3, 6: 5 } } };

  function create(game) {
    const side = () => { const a = new Array(26).fill(0); for (const [r, n] of Object.entries(GAMES[game].start)) a[r] = n; return a; };
    return { game, c: [side(), side()], pin: [new Array(26).fill(0), new Array(26).fill(0)] };
  }
  const copy = s => ({ game: s.game, c: [s.c[0].slice(), s.c[1].slice()], pin: [s.pin[0].slice(), s.pin[1].slice()] });
  const key = s => s.c[0].join() + "|" + s.c[1].join() + "|" + s.pin[0].join("") + "|" + s.pin[1].join("");
  const pips = (s, p) => s.c[p].reduce((t, n, r) => t + n * r, 0);

  /** Whether p may put a checker on their point r. */
  function open(s, p, r) {
    const q = 1 - p, there = s.c[q][BAR - r];
    if (!there) return true;
    if (s.game === "sheshbesh") return there === 1;
    if (s.pin[p][r]) return false;                  // mine is locked under theirs: the point is theirs
    return there === 1;                             // a single one to lock, or one I hold already
  }

  const allHome = (s, p) => { for (let r = 7; r <= BAR; r++) if (s.c[p][r]) return false; return true; };

  /** Where one checker of p goes from `from` with one die: the point, 0 for off, or -1 when it can't. */
  function target(s, p, from, die) {
    if (from < 1 || !s.c[p][from] || s.pin[p][from] || (s.c[p][BAR] && from !== BAR)) return -1;
    const to = from - die;
    if (to > 0) return open(s, p, to) ? to : -1;
    if (!allHome(s, p)) return -1;
    if (to < 0) for (let r = from + 1; r <= 6; r++) if (s.c[p][r]) return -1; // a bigger die only takes the furthest one
    return OFF;
  }

  /** The state after that move (target() said it can be made). */
  function move(s, p, from, die) {
    const to = target(s, p, from, die), n = copy(s), q = 1 - p;
    n.c[p][from]--;
    if (from < BAR && !n.c[p][from]) n.pin[q][BAR - from] = 0;   // the one held there is free again
    n.c[p][to]++;
    if (to > 0 && n.c[q][BAR - to]) {
      if (s.game === "sheshbesh") { n.c[q][BAR - to] = 0; n.c[q][BAR]++; } else n.pin[q][BAR - to] = 1;
    }
    return n;
  }

  /** The first moves of `dice` that lead to using as many dice as can be used: [{from, die, to}]. */
  function steps(s, p, dice) {
    const deep = memo(), all = first(s, p, dice).map(x => ({ ...x, n: 1 + deep(move(s, p, x.from, x.die), p, without(dice, x.die)) }));
    const most = Math.max(0, ...all.map(x => x.n));
    let best = all.filter(x => x.n === most);
    if (most === 1 && dice.length > 1) { const big = Math.max(...best.map(x => x.die)); best = best.filter(x => x.die === big); } // only one can be played: the bigger
    return best.map(({ from, die, to }) => ({ from, die, to }));
  }
  function first(s, p, dice) {
    const out = [];
    for (const die of new Set(dice)) for (let from = BAR; from > 0; from--) { const to = target(s, p, from, die); if (to >= 0) out.push({ from, die, to }); }
    return out;
  }
  const without = (dice, die) => { const i = dice.indexOf(die); return dice.filter((_, j) => j !== i); };
  /** How many of the dice can still be played, remembered for positions met again. */
  function memo() {
    const seen = new Map();
    const deep = (s, p, dice) => {
      if (!dice.length || result(s)) return dice.length ? 0 : 0;
      const k = key(s) + dice.join(), had = seen.get(k);
      if (had != null) return had;
      let most = 0;
      for (const x of first(s, p, dice)) { most = Math.max(most, 1 + deep(move(s, p, x.from, x.die), p, without(dice, x.die))); if (most === dice.length) break; }
      seen.set(k, most);
      return most;
    };
    return deep;
  }

  /** Every different position the dice can lead to: [{steps: [[from, die]], s}]. One with no steps when nothing can move. */
  function plays(s, p, dice) {
    let layer = new Map([[key(s) + dice.join(), { steps: [], s, dice }]]), last = layer;
    while (true) {
      const next = new Map();
      for (const x of layer.values()) {
        if (result(x.s)) continue;
        for (const m of first(x.s, p, x.dice)) {
          const n = move(x.s, p, m.from, m.die), left = without(x.dice, m.die), k = key(n) + left.slice().sort().join();
          if (!next.has(k)) next.set(k, { steps: [...x.steps, [m.from, m.die]], s: n, dice: left });
        }
      }
      if (!next.size) break;
      last = layer = next;
    }
    let out = [...last.values()];
    if (dice.length === 2 && dice[0] !== dice[1] && out.length && out[0].steps.length === 1) { const big = Math.max(...out.map(x => x.steps[0][1])); out = out.filter(x => x.steps[0][1] === big); }
    const seen = new Map(); for (const x of out) if (!seen.has(key(x.s))) seen.set(key(x.s), x);
    return [...seen.values()];
  }

  /**
   * The game's end, or null: {winner, points, why}. Two points when the other took nothing off. In Mahbusa the last
   * checker on its starting point is the mother: locked there, that player loses two points at once, unless the
   * other's mother hasn't left either (then play goes on; both locked is a draw: winner -1).
   */
  function result(s) {
    for (const p of [0, 1]) if (s.c[p][OFF] === ALL) return { winner: p, points: s.c[1 - p][OFF] ? 1 : 2, why: s.c[1 - p][OFF] ? "home" : "mars" };
    if (s.game === "mahbusa") for (const p of [0, 1]) {
      const q = 1 - p;
      if (!s.pin[q][START]) continue;
      if (s.pin[p][START]) return { winner: -1, points: 0, why: "mothers" };
      if (!s.c[p][START]) return { winner: p, points: 2, why: "mother" };
    }
    return null;
  }

  /** The dice of turn n of game g, the same for everyone who has the seed. A double is played four times. */
  function dice(seed, g, n) {
    let x = (seed ^ Math.imul(g + 1, 0x9E3779B1) ^ Math.imul(n + 1, 0x85EBCA6B)) >>> 0;
    const next = () => { x = (x + 0x6D2B79F5) >>> 0; let t = Math.imul(x ^ x >>> 15, x | 1); t ^= t + Math.imul(t ^ t >>> 7, t | 61); return ((t ^ t >>> 14) >>> 0) / 4294967296; };
    return [1 + Math.floor(next() * 6), 1 + Math.floor(next() * 6)];
  }
  /** Who starts a match and with what: one die each, thrown again while equal; the bigger starts with both. */
  function opening(seed) { for (let n = 1000; ; n++) { const d = dice(seed, 0, n); if (d[0] !== d[1]) return { first: d[0] > d[1] ? 0 : 1, dice: d }; } }
  const spread = d => d[0] === d[1] ? [d[0], d[0], d[0], d[0]] : d.slice();

  return { BAR, OFF, START, ALL, GAMES, create, copy, key, pips, target, move, steps, plays, result, dice, opening, spread, allHome };
});
