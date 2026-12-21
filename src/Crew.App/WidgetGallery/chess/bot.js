// Crew's chess bot, without the page: picks a move for a position at one of four levels. Alpha-beta search with
// iterative deepening, captures searched to the end (quiescence), and a material plus piece-square evaluation.
// The page runs it in a worker so the board keeps moving while it thinks. That worker is built from the rules' and the
// bot's own code (workerSource, a blob), not loaded from a file, so it starts wherever the page runs, Crew's widget host
// included; new Worker("bot.js") works too. Loaded by index.html (window.ChessBot), inside that worker, and by the node
// tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) { module.exports = make(require("./rules.js")); return; }
  const worker = typeof window === "undefined" && typeof importScripts === "function";
  if (worker && !root.ChessRules) importScripts("rules.js");
  root.ChessBot = make(root.ChessRules);
  (root.ChessCode = root.ChessCode || {}).bot = make;
  if (worker) root.ChessBot.serve(root);
})(typeof self !== "undefined" ? self : this, function (C) {
  // The levels: how deep it looks, how long it may think, and how much noise blurs its judgement (centipawns).
  const LEVELS = [
    { name: "Intern", depth: 1, ms: 300, noise: 140 },
    { name: "Junior", depth: 2, ms: 600, noise: 45 },
    { name: "Senior", depth: 3, ms: 1200, noise: 8 },
    { name: "Staff", depth: 6, ms: 1800, noise: 0 },
  ];
  const WORTH = { P: 100, N: 320, B: 330, R: 500, Q: 900, K: 0 };
  const MATE = 100000;

  // Piece-square tables from white's side, a8 first (row 0 is the 8th rank), the usual simple ones.
  const T = {
    P: [0, 0, 0, 0, 0, 0, 0, 0, 50, 50, 50, 50, 50, 50, 50, 50, 10, 10, 20, 30, 30, 20, 10, 10, 5, 5, 10, 25, 25, 10, 5, 5,
      0, 0, 0, 20, 20, 0, 0, 0, 5, -5, -10, 0, 0, -10, -5, 5, 5, 10, 10, -20, -20, 10, 10, 5, 0, 0, 0, 0, 0, 0, 0, 0],
    N: [-50, -40, -30, -30, -30, -30, -40, -50, -40, -20, 0, 0, 0, 0, -20, -40, -30, 0, 10, 15, 15, 10, 0, -30, -30, 5, 15, 20, 20, 15, 5, -30,
      -30, 0, 15, 20, 20, 15, 0, -30, -30, 5, 10, 15, 15, 10, 5, -30, -40, -20, 0, 5, 5, 0, -20, -40, -50, -40, -30, -30, -30, -30, -40, -50],
    B: [-20, -10, -10, -10, -10, -10, -10, -20, -10, 0, 0, 0, 0, 0, 0, -10, -10, 0, 5, 10, 10, 5, 0, -10, -10, 5, 5, 10, 10, 5, 5, -10,
      -10, 0, 10, 10, 10, 10, 0, -10, -10, 10, 10, 10, 10, 10, 10, -10, -10, 5, 0, 0, 0, 0, 5, -10, -20, -10, -10, -10, -10, -10, -10, -20],
    R: [0, 0, 0, 0, 0, 0, 0, 0, 5, 10, 10, 10, 10, 10, 10, 5, -5, 0, 0, 0, 0, 0, 0, -5, -5, 0, 0, 0, 0, 0, 0, -5,
      -5, 0, 0, 0, 0, 0, 0, -5, -5, 0, 0, 0, 0, 0, 0, -5, -5, 0, 0, 0, 0, 0, 0, -5, 0, 0, 0, 5, 5, 0, 0, 0],
    Q: [-20, -10, -10, -5, -5, -10, -10, -20, -10, 0, 0, 0, 0, 0, 0, -10, -10, 0, 5, 5, 5, 5, 0, -10, -5, 0, 5, 5, 5, 5, 0, -5,
      0, 0, 5, 5, 5, 5, 0, -5, -10, 5, 5, 5, 5, 5, 0, -10, -10, 0, 5, 0, 0, 0, 0, -10, -20, -10, -10, -5, -5, -10, -10, -20],
    K: [-30, -40, -40, -50, -50, -40, -40, -30, -30, -40, -40, -50, -50, -40, -40, -30, -30, -40, -40, -50, -50, -40, -40, -30, -30, -40, -40, -50, -50, -40, -40, -30,
      -20, -30, -30, -40, -40, -30, -30, -20, -10, -20, -20, -20, -20, -20, -20, -10, 20, 20, 0, 0, 0, 0, 20, 20, 20, 30, 10, 0, 0, 10, 30, 20],
    E: [-50, -40, -30, -20, -20, -30, -40, -50, -30, -20, -10, 0, 0, -10, -20, -30, -30, -10, 20, 30, 30, 20, -10, -30, -30, -10, 30, 40, 40, 30, -10, -30,
      -30, -10, 30, 40, 40, 30, -10, -30, -30, -10, 20, 30, 30, 20, -10, -30, -30, -30, 0, 0, 0, 0, -30, -30, -50, -30, -30, -30, -30, -30, -30, -50],
  };
  // index into a table: white reads square s from the 8th rank down; black mirrors
  const idx = (s, white) => white ? (7 - (s >> 3)) * 8 + (s & 7) : (s >> 3) * 8 + (s & 7);

  /** The position's score in centipawns, for the side to move. */
  function evaluate(pos) {
    let score = 0, heavy = 0;
    for (const p of pos.board) if (p && (p === "Q" || p === "q")) heavy += 2; else if (p && "RrBbNn".includes(p)) heavy += 1;
    const endgame = heavy <= 6;
    for (let s = 0; s < 64; s++) {
      const p = pos.board[s];
      if (!p) continue;
      const white = p === p.toUpperCase(), t = p.toUpperCase();
      const v = WORTH[t] + T[t === "K" && endgame ? "E" : t][idx(s, white)];
      score += white ? v : -v;
    }
    return pos.turn === "w" ? score : -score;
  }

  // captures first (most valuable victim, least valuable attacker), then promotions
  const order = m => (m.captured ? 10 * WORTH[m.captured.toUpperCase()] - WORTH[m.piece.toUpperCase()] + 10000 : 0) + (m.promo ? 9000 : 0);

  class Stop extends Error { }

  function search(pos, level, history, deadline) {
    let nodes = 0;
    const seen = new Map(); // positions on the way here and in the game, for repetitions
    for (const k of history || []) seen.set(k, (seen.get(k) || 0) + 1);
    const tick = () => { if ((++nodes & 1023) === 0 && Date.now() > deadline) throw new Stop(); };

    function quiet(p, alpha, beta, qd) {
      tick();
      const stand = evaluate(p);
      if (stand >= beta) return beta;
      if (stand > alpha) alpha = stand;
      if (qd <= 0) return alpha;
      const caps = C.moves(p).filter(m => m.captured || m.promo).sort((a, b) => order(b) - order(a));
      for (const m of caps) {
        const v = -quiet(C.apply(p, m), -beta, -alpha, qd - 1);
        if (v >= beta) return beta;
        if (v > alpha) alpha = v;
      }
      return alpha;
    }

    function nega(p, depth, alpha, beta, ply) {
      tick();
      const list = C.moves(p);
      if (!list.length) return C.inCheck(p) ? -MATE + ply : 0;
      if (p.half >= 100) return 0;
      const k = C.key(p);
      if (ply > 0 && (seen.get(k) || 0) >= 1) return 0; // heading back into a position already seen: call it a draw
      if (depth <= 0) return quiet(p, alpha, beta, 6);
      list.sort((a, b) => order(b) - order(a));
      seen.set(k, (seen.get(k) || 0) + 1);
      try {
        for (const m of list) {
          const v = -nega(C.apply(p, m), depth - 1, -beta, -alpha, ply + 1);
          if (v >= beta) return beta;
          if (v > alpha) alpha = v;
        }
      } finally { seen.set(k, seen.get(k) - 1); }
      return alpha;
    }

    const root = C.moves(pos);
    if (!root.length) return null;
    let scored = root.map(m => ({ m, v: 0 })), best = scored;
    for (let depth = 1; depth <= level.depth; depth++) {
      try {
        const out = [];
        // the best of the last round first: it cuts the rest short. Levels with noise need every move's true score
        // to blur; the top level only needs the best, so it searches the rest with a narrowing window.
        let alpha = -MATE - 1;
        for (const { m } of scored) {
          const v = -nega(C.apply(pos, m), depth - 1, -MATE - 1, level.noise ? MATE + 1 : -alpha, 1);
          out.push({ m, v });
          if (v > alpha) alpha = v;
        }
        out.sort((a, b) => b.v - a.v);
        scored = best = out;
        if (out[0].v > MATE - 1000) break; // a mate found: no need to look further
      } catch (e) {
        if (e instanceof Stop) break;
        throw e;
      }
    }
    return best;
  }

  /**
   * The bot's move for a position (FEN), as UCI ("e2e4", "e7e8q"), or null when there is none. level: 0..3.
   * o.history: repetition keys of the positions already played (C.key), so it steers away from (or into) draws.
   * o.random: a random source for the noise (tests pass a fixed one). o.ms: a shorter time to think (the page's own
   * thread, when no worker runs, keeps the board moving).
   */
  function best(fen, level, o) {
    const pos = typeof fen === "string" ? C.fromFen(fen) : fen;
    if (!pos) return null;
    const L = LEVELS[Math.max(0, Math.min(LEVELS.length - 1, level | 0))];
    const rand = (o && o.random) || Math.random;
    const ms = o && o.ms > 0 ? Math.min(o.ms, L.ms) : L.ms;
    const list = search(pos, L, o && o.history, Date.now() + ms);
    if (!list || !list.length) return null;
    // a little noise for the lower levels: they sometimes miss the best move, never a mate in one
    if (list[0].v > MATE - 1000) return C.uci(list[0].m);
    const blurred = list.map(x => ({ m: x.m, v: x.v + (L.noise ? (rand() - 0.5) * 2 * L.noise : 0) })).sort((a, b) => b.v - a.v);
    return C.uci(blurred[0].m);
  }

  /** Answers the page in a worker: {id, fen, level, history} in, {id, move} out. */
  function serve(scope) {
    scope.onmessage = e => {
      const d = e.data || {};
      let move = null;
      try { move = best(d.fen, d.level, { history: d.history }); } catch { }
      scope.postMessage({ id: d.id, move });
    };
  }

  /**
   * The text of a worker that runs the bot: the rules' and the bot's own factories (code.rules, code.bot: what the
   * scripts left in window.ChessCode), so the page starts it from a blob and nothing has to be fetched.
   */
  const workerSource = code => `self.ChessRules = (${code.rules})();\nself.ChessBot = (${code.bot})(self.ChessRules);\nself.ChessBot.serve(self);\n`;

  return { LEVELS, best, evaluate, serve, workerSource };
});
