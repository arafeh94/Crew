// Tawla's bot: it scores every position its dice can reach. Easy often takes a poorer one, Medium now and then; Hard also looks at the
// other player's 21 possible answers. Loaded by index.html (window.TawlaBot) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./rules.js"));
  else root.TawlaBot = make(root.TawlaRules);
})(typeof self !== "undefined" ? self : this, function (T) {
  const ROLLS = []; for (let a = 1; a <= 6; a++) for (let b = a; b <= 6; b++) ROLLS.push({ d: [a, b], w: a === b ? 1 : 2 });
  /** Of 36 rolls, about how many reach a checker `d` points away. */
  const REACH = [0, 11, 12, 14, 15, 15, 17, 6, 6, 5, 3, 2, 3];

  /** How good s is for p, in pips. `next` moves next: single checkers of the other one are what can be hit. */
  function score(s, p, next = 1 - p) {
    const end = T.result(s);
    if (end) return end.winner === p ? 500 * end.points : end.winner < 0 ? 0 : -500 * end.points;
    return side(s, p, next === p ? 0.25 : 1) - side(s, 1 - p, next === p ? 1 : 0.25);
  }
  function side(s, p, danger) {
    const q = 1 - p, c = s.c[p], o = s.c[q], lock = s.game === "mahbusa";
    let v = c[0] * 4 - T.pips(s, p), run = 0;
    for (let r = 1; r <= 24; r++) {
      const mine = c[r] && !s.pin[p][r] ? c[r] : 0, holds = s.pin[q][25 - r];
      if (holds) v += 14 + (25 - r) * 0.7 + (25 - r === 24 ? 60 : 0);          // theirs is locked: worse the further it has to go
      if (mine >= 2 || holds) { v += r <= 12 ? 3.5 : 2; run++; v += run * 1.2; if (r >= 4 && r <= 8) v += 2; } else run = 0;
      if (mine === 1 && !holds) {                                               // a single one: what can land on it?
        let hits = 0;
        for (let d = 1; d <= 12; d++) { const from = 25 - r + d; if (from <= 25 && o[from] && !(from < 25 && s.pin[q][from])) hits += REACH[d]; }
        const cost = lock ? 12 + r * 0.8 + (r === 24 ? 90 : 0) : 6 + (25 - r) * 0.9;
        v -= Math.min(1, hits / 36) * cost * danger;
      }
      if (mine > 4 && r < 24) v -= (mine - 4) * 1.2;                            // piled up
    }
    if (!lock && c[25]) { let shut = 0; for (let r = 1; r <= 6; r++) if (o[r] >= 2) shut++; v -= c[25] * (6 + shut * 5); }
    return v;
  }

  /** The bot's play: [[from, die], …]. */
  function choose(s, p, dice, level, rand) {
    const r = rand || Math.random, all = T.plays(s, p, dice).map(x => ({ steps: x.steps, s: x.s, v: score(x.s, p) })).sort((a, b) => b.v - a.v);
    if (all.length < 2) return all.length ? all[0].steps : [];
    if (level === "easy") { const some = all.slice(0, Math.max(2, Math.ceil(all.length / 3))); return some[Math.floor(r() * some.length)].steps; }
    if (level !== "hard") return all[r() < 0.7 ? 0 : Math.floor(r() * Math.min(3, all.length))].steps; // now and then only a good one
    let best = null;
    for (const x of all.slice(0, 14)) {
      if (T.result(x.s)) { if (x.v > 0) return x.steps; continue; }
      let v = x.v * 0.5;
      for (const { d, w } of ROLLS) {
        let worst = Infinity;
        for (const y of T.plays(x.s, 1 - p, T.spread(d))) worst = Math.min(worst, score(y.s, p, p));
        v += worst * w / 36;
      }
      if (!best || v > best.v) best = { v, steps: x.steps };
    }
    return (best || all[0]).steps;
  }
  return { score, choose };
});
