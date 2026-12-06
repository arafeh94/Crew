// Turkish Dama, without the page: two players on an 8×8 board, 16 men each on their second and third rows.
// Seat 0 plays white from the bottom and moves first; seat 1 plays black from the top.
// Men step one square forwards or sideways (never back or diagonally) and capture the same way, jumping an
// adjacent enemy onto the empty square behind it. A man that ends its move on the far row becomes a king. Kings
// fly any distance along a row or column and capture by jumping a single piece any distance away, landing on any
// empty square beyond it.
// Capturing is a must, and of all the ways to capture you must take one that captures the most pieces. Each piece
// leaves the board as soon as it is jumped, and a piece never turns straight back between two jumps.
// You lose when you can't move (no pieces, or all blocked). It is a draw when each side has one piece left, or after
// 60 moves in a row without a capture or a man moving.
// Loaded by index.html (window.SahraDama) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.SahraDama = make();
})(typeof self !== "undefined" ? self : this, function () {
  // A board is 64 numbers, row by row from the top: 0 empty, 1 white man, 2 white king, -1 black man, -2 black king.
  const W = 1, B = -1, QUIET = 60;
  const sideOf = seat => seat === 0 ? W : B;
  const seatOf = side => side === W ? 0 : 1;
  const row = sq => sq >> 3, col = sq => sq & 7;
  const at = (r, c) => r * 8 + c;
  const inside = (r, c) => r >= 0 && r < 8 && c >= 0 && c < 8;
  const KING_DIRS = [[-1, 0], [1, 0], [0, -1], [0, 1]];
  const MAN_DIRS = { [W]: [[-1, 0], [0, -1], [0, 1]], [B]: [[1, 0], [0, -1], [0, 1]] };
  const lastRow = side => side === W ? 0 : 7;

  function startBoard() {
    const b = new Array(64).fill(0);
    for (let c = 0; c < 8; c++) { b[at(1, c)] = B; b[at(2, c)] = B; b[at(5, c)] = W; b[at(6, c)] = W; }
    return b;
  }

  /** Every capture sequence of the piece on `from`: [{from, path (landing squares), caps (jumped squares)}]. */
  function capturesFrom(b, from, side) {
    const king = Math.abs(b[from]) === 2, out = [], piece = b[from];
    b[from] = 0; // the moving piece's own square is free to pass through again
    const dirs = king ? KING_DIRS : MAN_DIRS[side];
    (function dfs(sq, path, caps, last) {
      let more = false;
      const r0 = row(sq), c0 = col(sq);
      for (const [dr, dc] of dirs) {
        if (last && dr === -last[0] && dc === -last[1]) continue; // no turning straight back
        let r = r0 + dr, c = c0 + dc;
        if (king) while (inside(r, c) && b[at(r, c)] === 0) { r += dr; c += dc; }
        if (!inside(r, c) || Math.sign(b[at(r, c)]) !== -side) continue;
        const e = at(r, c);
        let lr = r + dr, lc = c + dc;
        const taken = b[e];
        while (inside(lr, lc) && b[at(lr, lc)] === 0) {
          const l = at(lr, lc);
          more = true;
          b[e] = 0;
          dfs(l, path.concat(l), caps.concat(e), [dr, dc]);
          b[e] = taken;
          if (!king) break; // a man lands right behind
          lr += dr; lc += dc;
        }
      }
      if (!more && caps.length) out.push({ from, path, caps });
    })(from, [], [], null);
    b[from] = piece;
    return out;
  }

  /** Every legal move for `side`: the longest captures when there is any capture, else the steps and slides. */
  function moves(b, side) {
    let caps = [], best = 0;
    for (let sq = 0; sq < 64; sq++) {
      if (Math.sign(b[sq]) !== side) continue;
      for (const m of capturesFrom(b, sq, side)) {
        if (m.caps.length > best) { best = m.caps.length; caps = [m]; }
        else if (m.caps.length === best) caps.push(m);
      }
    }
    if (best) return caps;
    const out = [];
    for (let sq = 0; sq < 64; sq++) {
      if (Math.sign(b[sq]) !== side) continue;
      const king = Math.abs(b[sq]) === 2;
      for (const [dr, dc] of king ? KING_DIRS : MAN_DIRS[side]) {
        let r = row(sq) + dr, c = col(sq) + dc;
        while (inside(r, c) && b[at(r, c)] === 0) {
          out.push({ from: sq, path: [at(r, c)], caps: [] });
          if (!king) break;
          r += dr; c += dc;
        }
      }
    }
    return out;
  }

  /** Plays a move on a board; returns what undo needs. */
  function apply(b, m) {
    const piece = b[m.from], to = m.path[m.path.length - 1], taken = m.caps.map(sq => b[sq]);
    b[m.from] = 0;
    for (const sq of m.caps) b[sq] = 0;
    const side = Math.sign(piece);
    const promoted = Math.abs(piece) === 1 && row(to) === lastRow(side);
    b[to] = promoted ? 2 * side : piece;
    return { piece, to, taken };
  }

  function undo(b, m, u) {
    b[u.to] = 0;
    m.caps.forEach((sq, i) => { b[sq] = u.taken[i]; });
    b[m.from] = u.piece;
  }

  const count = (b, side) => b.reduce((n, p) => n + (Math.sign(p) === side ? 1 : 0), 0);

  // ---------- the game (the same shape as the card games)

  function create(o = {}) {
    const board = startBoard(), ids = board.map((p, i) => p ? i + 1 : 0);
    const s = { game: "dama", seed: (o.seed >>> 0) || 1, board, ids, turn: 0, phase: "play", over: false, winners: null, reason: null, quiet: 0, plies: 0, last: null, seq: 1, history: [] };
    s.legal = moves(board, W);
    return s;
  }

  const sameMove = (m, a) => m.from === a.from && Array.isArray(a.path) && m.path.length === a.path.length && m.path.every((x, i) => x === a.path[i]);

  function legal(s, seat) {
    if (s.phase !== "play") return [];
    const mine = seat === s.turn ? s.legal.map(m => ({ type: "move", from: m.from, path: m.path.slice(), caps: m.caps.slice() })) : [];
    return seat === 0 || seat === 1 ? mine.concat([{ type: "resign" }]) : [];
  }

  const waiting = s => s.phase === "play" ? [s.turn] : [];

  function act(s, seat, a) {
    if (!a || s.phase !== "play" || (seat !== 0 && seat !== 1)) return "not now";
    if (a.type === "resign") { end(s, [1 - seat], "resigned"); s.seq++; return null; }
    if (a.type !== "move" || seat !== s.turn) return "not now";
    const m = s.legal.find(x => sameMove(x, a));
    if (!m) return "not a legal move";
    const id = s.ids[m.from], capIds = m.caps.map(sq => s.ids[sq]);
    const man = Math.abs(s.board[m.from]) === 1;
    const u = apply(s.board, m);
    s.ids[m.from] = 0; for (const sq of m.caps) s.ids[sq] = 0; s.ids[u.to] = id;
    s.last = { seat, from: m.from, path: m.path.slice(), caps: m.caps.slice(), id, capIds, promoted: man && Math.abs(s.board[u.to]) === 2 };
    s.quiet = m.caps.length || man ? 0 : s.quiet + 1;
    s.plies++;
    s.turn = 1 - seat;
    const side = sideOf(s.turn);
    s.legal = moves(s.board, side);
    if (!s.legal.length) end(s, [seat], "blocked");
    else if (count(s.board, W) === 1 && count(s.board, B) === 1) end(s, [], "draw");
    else if (s.quiet >= QUIET) end(s, [], "draw");
    s.seq++;
    return null;
  }

  function end(s, winners, reason) { s.phase = "over"; s.over = true; s.winners = winners; s.reason = reason; s.legal = []; }

  function collect() { }

  function view(s, seat) {
    return {
      game: "dama", seat, seq: s.seq, phase: s.phase, turn: s.turn, board: s.board.slice(), ids: s.ids.slice(), last: s.last,
      over: s.over, winners: s.winners, reason: s.reason, quiet: s.quiet, plies: s.plies,
      counts: [count(s.board, W), count(s.board, B)], legal: legal(s, seat),
    };
  }

  // ---------- the bot: alpha-beta search on a copy of the board, as deep as the time allows

  /** The board's worth for `side`: material, men nearer to crowning, kings that can move. */
  function evaluate(b, side) {
    let v = 0;
    for (let sq = 0; sq < 64; sq++) {
      const p = b[sq];
      if (!p) continue;
      const s = Math.sign(p), r = row(sq), c = col(sq);
      let x;
      if (Math.abs(p) === 2) x = 330;
      else {
        const adv = s === W ? 6 - r : r - 1; // rows forward from the start (0-6)
        x = 100 + adv * adv * 1.6 + (c > 1 && c < 6 ? 3 : 0);
        if ((s === W && r === 7) || (s === B && r === 0)) x += 4; // a defended back row
      }
      v += s === side ? x : -x;
    }
    return v;
  }

  function search(b, side, depth, alpha, beta, stop) {
    const ms = moves(b, side);
    if (!ms.length) return -100000 - depth; // no move: lost (sooner is worse)
    if (depth <= 0 && !ms[0].caps.length) return evaluate(b, side);
    if (depth <= -6) return evaluate(b, side); // captures are followed a little further, then stop
    if (stop()) return evaluate(b, side);
    order(ms);
    for (const m of ms) {
      const u = apply(b, m);
      const v = -search(b, -side, depth - 1, -beta, -alpha, stop);
      undo(b, m, u);
      if (v > alpha) alpha = v;
      if (alpha >= beta) break;
    }
    return alpha;
  }

  /** Captures and crowning moves first: they cut the search sooner. */
  function order(ms) {
    ms.sort((a, b) => b.caps.length - a.caps.length || row(b.path[b.path.length - 1]) - row(a.path[a.path.length - 1]));
  }

  /** The bot's move for seat, thinking for about `ms` milliseconds (level: 1 easy · 2 normal · 3 hard). */
  function bot(s, seat, o = {}) {
    if (s.phase !== "play" || seat !== s.turn) return null;
    const side = sideOf(seat), level = o.level || 2;
    const ms = s.legal.slice();
    if (ms.length === 1) return { type: "move", from: ms[0].from, path: ms[0].path.slice() };
    const b = s.board.slice(), budget = o.ms || [0, 120, 350, 900][level], start = Date.now();
    const rand = o.rand || Math.random;
    const stop = () => Date.now() - start > budget;
    // Among moves about as good as the best, one is picked at random so games differ. The window is widened by
    // that slack so those moves' scores are exact, and every worse move scores below it.
    const slack = level === 1 ? 60 : level === 2 ? 4 : 0;
    let best = ms[0], scores = null;
    for (let depth = 1; depth <= (level === 1 ? 2 : 10); depth++) {
      const sc = [];
      let alpha = -Infinity;
      order(ms);
      for (const m of ms) {
        const u = apply(b, m);
        const v = -search(b, -side, depth - 1, -Infinity, -(alpha - slack - 1), stop);
        undo(b, m, u);
        sc.push([m, v]);
        if (v > alpha) alpha = v;
      }
      if (stop() && scores) break;
      scores = sc;
      if (stop()) break;
    }
    scores.sort((x, y) => y[1] - x[1]);
    const top = scores[0][1];
    const near = scores.filter(x => x[1] >= top - slack);
    best = near[Math.floor(rand() * near.length)][0];
    return { type: "move", from: best.from, path: best.path.slice() };
  }

  return { W, B, QUIET, startBoard, moves, capturesFrom, apply, undo, evaluate, create, legal, waiting, act, collect, view, bot, at, row, col, sideOf, seatOf };
});
