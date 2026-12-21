// Chess rules, without the page: positions (FEN), legal moves, check, mate, draws, notation (SAN, UCI, PGN).
// A square is a number 0..63: rank * 8 + file, a1 = 0, h1 = 7, a8 = 56. A piece is one letter, upper case for white
// (PNBRQK), lower case for black. Positions are never changed in place: apply() returns a new one.
// Loaded by index.html (window.ChessRules), by bot.js (also inside its worker) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) { module.exports = make(); return; }
  root.ChessRules = make();
  (root.ChessCode = root.ChessCode || {}).rules = make; // bot.js builds its worker from this code
})(typeof self !== "undefined" ? self : this, function () {
  const FILES = "abcdefgh";
  const START = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1";
  const KNIGHT = [[1, 2], [2, 1], [2, -1], [1, -2], [-1, -2], [-2, -1], [-2, 1], [-1, 2]];
  const KING = [[1, 0], [1, 1], [0, 1], [-1, 1], [-1, 0], [-1, -1], [0, -1], [1, -1]];
  const DIAG = [[1, 1], [1, -1], [-1, 1], [-1, -1]], ORTHO = [[1, 0], [-1, 0], [0, 1], [0, -1]];
  const VALUE = { P: 1, N: 3, B: 3, R: 5, Q: 9, K: 0 };

  const at = (f, r) => r * 8 + f;
  const fileOf = s => s & 7, rankOf = s => s >> 3;
  const name = s => FILES[s & 7] + ((s >> 3) + 1);
  const square = t => typeof t === "number" ? (t >= 0 && t < 64 ? t : -1) : /^[a-h][1-8]$/.test(String(t)) ? at(FILES.indexOf(t[0]), +t[1] - 1) : -1;
  const colorOf = p => p ? (p === p.toUpperCase() ? "w" : "b") : null;
  const typeOf = p => p ? p.toUpperCase() : null;
  const other = c => c === "w" ? "b" : "w";
  const piece = (c, t) => c === "w" ? t.toUpperCase() : t.toLowerCase();
  /** Whether a square is a light one (a1 is dark). */
  const light = s => ((s & 7) + (s >> 3)) % 2 === 1;

  // ---------- FEN
  /** A position from FEN, or null when the text isn't a playable position. */
  function fromFen(fen) {
    const parts = String(fen || "").trim().split(/\s+/);
    if (parts.length < 4) return null;
    const rows = parts[0].split("/");
    if (rows.length !== 8) return null;
    const board = new Array(64).fill(null);
    for (let i = 0; i < 8; i++) {
      let f = 0;
      for (const ch of rows[i]) {
        if (/[1-8]/.test(ch)) f += +ch;
        else if (/[pnbrqkPNBRQK]/.test(ch)) { if (f > 7) return null; board[at(f, 7 - i)] = ch; f++; }
        else return null;
      }
      if (f !== 8) return null;
    }
    if (board.filter(p => p === "K").length !== 1 || board.filter(p => p === "k").length !== 1) return null;
    const turn = parts[1];
    if (turn !== "w" && turn !== "b") return null;
    if (!/^(-|K?Q?k?q?)$/.test(parts[2]) || !parts[2]) return null;
    const castle = { K: parts[2].includes("K"), Q: parts[2].includes("Q"), k: parts[2].includes("k"), q: parts[2].includes("q") };
    const ep = parts[3] === "-" ? -1 : square(parts[3]);
    if (parts[3] !== "-" && (ep < 0 || (rankOf(ep) !== 2 && rankOf(ep) !== 5))) return null;
    const half = Math.max(0, parseInt(parts[4], 10) || 0), full = Math.max(1, parseInt(parts[5], 10) || 1);
    return { board, turn, castle, ep, half, full };
  }

  function toFen(pos) {
    const rows = [];
    for (let r = 7; r >= 0; r--) {
      let row = "", empty = 0;
      for (let f = 0; f < 8; f++) {
        const p = pos.board[at(f, r)];
        if (!p) empty++;
        else { if (empty) row += empty; empty = 0; row += p; }
      }
      if (empty) row += empty;
      rows.push(row);
    }
    const c = pos.castle, rights = (c.K ? "K" : "") + (c.Q ? "Q" : "") + (c.k ? "k" : "") + (c.q ? "q" : "");
    return `${rows.join("/")} ${pos.turn} ${rights || "-"} ${pos.ep >= 0 ? name(pos.ep) : "-"} ${pos.half} ${pos.full}`;
  }

  // ---------- attacks
  /** Whether colour `by` attacks square s. */
  function attacked(board, s, by) {
    const f = fileOf(s), r = rankOf(s);
    const pr = by === "w" ? r - 1 : r + 1, pawn = piece(by, "P");
    if (pr >= 0 && pr < 8) {
      if (f > 0 && board[at(f - 1, pr)] === pawn) return true;
      if (f < 7 && board[at(f + 1, pr)] === pawn) return true;
    }
    const knight = piece(by, "N"), king = piece(by, "K");
    for (const [df, dr] of KNIGHT) {
      const x = f + df, y = r + dr;
      if (x >= 0 && x < 8 && y >= 0 && y < 8 && board[at(x, y)] === knight) return true;
    }
    for (const [df, dr] of KING) {
      const x = f + df, y = r + dr;
      if (x >= 0 && x < 8 && y >= 0 && y < 8 && board[at(x, y)] === king) return true;
    }
    const bishop = piece(by, "B"), rook = piece(by, "R"), queen = piece(by, "Q");
    for (const [df, dr] of DIAG) {
      for (let x = f + df, y = r + dr; x >= 0 && x < 8 && y >= 0 && y < 8; x += df, y += dr) {
        const p = board[at(x, y)];
        if (p) { if (p === bishop || p === queen) return true; break; }
      }
    }
    for (const [df, dr] of ORTHO) {
      for (let x = f + df, y = r + dr; x >= 0 && x < 8 && y >= 0 && y < 8; x += df, y += dr) {
        const p = board[at(x, y)];
        if (p) { if (p === rook || p === queen) return true; break; }
      }
    }
    return false;
  }

  const kingOf = (board, c) => board.indexOf(piece(c, "K"));
  /** Whether the side `c` (default: the side to move) is in check. */
  const inCheck = (pos, c) => { const side = c || pos.turn; return attacked(pos.board, kingOf(pos.board, side), other(side)); };

  // ---------- moves
  // A move: {from, to, piece, captured (letter or null), promo (letter or null, the side's case), flag}
  // flag: "" normal · "d" double pawn push · "e" en passant · "k" castles king side · "q" castles queen side
  function pseudo(pos) {
    const out = [], b = pos.board, c = pos.turn, them = other(c);
    const add = (from, to, flag) => out.push({ from, to, piece: b[from], captured: flag === "e" ? piece(them, "P") : b[to], promo: null, flag: flag || "" });
    for (let s = 0; s < 64; s++) {
      const p = b[s];
      if (!p || colorOf(p) !== c) continue;
      const t = typeOf(p), f = fileOf(s), r = rankOf(s);
      if (t === "P") {
        const dir = c === "w" ? 1 : -1, home = c === "w" ? 1 : 6, last = c === "w" ? 7 : 0;
        const one = at(f, r + dir);
        const pushPromo = (from, to) => { for (const q of "QRBN") out.push({ from, to, piece: p, captured: b[to], promo: piece(c, q), flag: "" }); };
        if (!b[one]) {
          if (r + dir === last) pushPromo(s, one); else add(s, one);
          if (r === home && !b[at(f, r + 2 * dir)]) add(s, at(f, r + 2 * dir), "d");
        }
        for (const df of [-1, 1]) {
          const x = f + df;
          if (x < 0 || x > 7) continue;
          const to = at(x, r + dir), q = b[to];
          if (q && colorOf(q) === them) { if (r + dir === last) pushPromo(s, to); else add(s, to); }
          else if (to === pos.ep && !q) add(s, to, "e");
        }
      } else if (t === "N" || t === "K") {
        for (const [df, dr] of t === "N" ? KNIGHT : KING) {
          const x = f + df, y = r + dr;
          if (x < 0 || x > 7 || y < 0 || y > 7) continue;
          const to = at(x, y), q = b[to];
          if (!q || colorOf(q) === them) add(s, to);
        }
        if (t === "K") castles(pos, s, out);
      } else {
        const dirs = t === "B" ? DIAG : t === "R" ? ORTHO : DIAG.concat(ORTHO);
        for (const [df, dr] of dirs) {
          for (let x = f + df, y = r + dr; x >= 0 && x < 8 && y >= 0 && y < 8; x += df, y += dr) {
            const to = at(x, y), q = b[to];
            if (!q) { add(s, to); continue; }
            if (colorOf(q) === them) add(s, to);
            break;
          }
        }
      }
    }
    return out;
  }

  function castles(pos, s, out) {
    const b = pos.board, c = pos.turn, them = other(c), home = c === "w" ? 4 : 60;
    if (s !== home || attacked(b, s, them)) return;
    const k = c === "w" ? pos.castle.K : pos.castle.k, q = c === "w" ? pos.castle.Q : pos.castle.q, rook = piece(c, "R");
    if (k && b[s + 3] === rook && !b[s + 1] && !b[s + 2] && !attacked(b, s + 1, them) && !attacked(b, s + 2, them))
      out.push({ from: s, to: s + 2, piece: b[s], captured: null, promo: null, flag: "k" });
    if (q && b[s - 4] === rook && !b[s - 1] && !b[s - 2] && !b[s - 3] && !attacked(b, s - 1, them) && !attacked(b, s - 2, them))
      out.push({ from: s, to: s - 2, piece: b[s], captured: null, promo: null, flag: "q" });
  }

  /** The position after a move (one of moves(pos)). */
  function apply(pos, m) {
    const b = pos.board.slice(), c = pos.turn;
    b[m.to] = m.promo || m.piece;
    b[m.from] = null;
    if (m.flag === "e") b[at(fileOf(m.to), rankOf(m.from))] = null;
    if (m.flag === "k") { b[m.to - 1] = b[m.to + 1]; b[m.to + 1] = null; }
    if (m.flag === "q") { b[m.to + 1] = b[m.to - 2]; b[m.to - 2] = null; }
    const castle = { ...pos.castle };
    const touch = s => {
      if (s === 4) castle.K = castle.Q = false;
      if (s === 60) castle.k = castle.q = false;
      if (s === 7) castle.K = false;
      if (s === 0) castle.Q = false;
      if (s === 63) castle.k = false;
      if (s === 56) castle.q = false;
    };
    touch(m.from); touch(m.to);
    const pawn = typeOf(m.piece) === "P";
    return {
      board: b, turn: other(c), castle,
      ep: m.flag === "d" ? (m.from + m.to) / 2 : -1,
      half: pawn || m.captured ? 0 : pos.half + 1,
      full: c === "b" ? pos.full + 1 : pos.full,
    };
  }

  /** The legal moves of the side to move. */
  function moves(pos) {
    const c = pos.turn;
    return pseudo(pos).filter(m => !inCheck(apply(pos, m), c));
  }

  // ---------- notation
  const uci = m => name(m.from) + name(m.to) + (m.promo ? m.promo.toLowerCase() : "");

  /** The legal move a request names: "e2e4", "e7e8q", or {from, to, promo} with squares as names or numbers. */
  function find(pos, want, legal) {
    let from, to, promo = null;
    if (typeof want === "string") {
      const m = /^([a-h][1-8])([a-h][1-8])([qrbn])?$/.exec(want.trim().toLowerCase());
      if (!m) return null;
      from = square(m[1]); to = square(m[2]); promo = m[3] || null;
    } else if (want && typeof want === "object") {
      from = square(want.from); to = square(want.to); promo = want.promo ? String(want.promo).toLowerCase() : null;
    } else return null;
    const list = (legal || moves(pos)).filter(m => m.from === from && m.to === to);
    if (!list.length) return null;
    if (!list[0].promo) return list[0];
    return promo ? list.find(m => m.promo.toLowerCase() === promo) || null : null;
  }

  /** Standard algebraic notation of a legal move in pos: "Nf3", "exd5", "O-O", "e8=Q#". */
  function san(pos, m, legal) {
    let s;
    if (m.flag === "k") s = "O-O";
    else if (m.flag === "q") s = "O-O-O";
    else {
      const t = typeOf(m.piece), cap = !!m.captured;
      if (t === "P") s = (cap ? FILES[fileOf(m.from)] + "x" : "") + name(m.to) + (m.promo ? "=" + m.promo.toUpperCase() : "");
      else {
        const rivals = (legal || moves(pos)).filter(o => o !== m && o.to === m.to && o.piece === m.piece && o.from !== m.from);
        let dis = "";
        if (rivals.length) {
          if (!rivals.some(o => fileOf(o.from) === fileOf(m.from))) dis = FILES[fileOf(m.from)];
          else if (!rivals.some(o => rankOf(o.from) === rankOf(m.from))) dis = String(rankOf(m.from) + 1);
          else dis = name(m.from);
        }
        s = t + dis + (cap ? "x" : "") + name(m.to);
      }
    }
    const next = apply(pos, m);
    if (inCheck(next)) s += moves(next).length ? "+" : "#";
    return s;
  }

  /** The repetition key: the pieces, the side to move, castling, and en passant only when a capture could use it. */
  function key(pos) {
    let ep = "-";
    if (pos.ep >= 0) {
      const pawn = piece(pos.turn, "P"), r = rankOf(pos.ep) + (pos.turn === "w" ? -1 : 1), f = fileOf(pos.ep);
      if ((f > 0 && pos.board[at(f - 1, r)] === pawn) || (f < 7 && pos.board[at(f + 1, r)] === pawn)) ep = name(pos.ep);
    }
    return toFen(pos).split(" ").slice(0, 3).join(" ") + " " + ep;
  }

  /** Whether neither side can ever mate: K v K, K+minor v K, or only bishops all on one colour of square. */
  function insufficient(pos) {
    const rest = [];
    for (let s = 0; s < 64; s++) { const p = pos.board[s]; if (p && typeOf(p) !== "K") rest.push({ t: typeOf(p), s }); }
    if (!rest.length) return true;
    if (rest.some(x => x.t === "P" || x.t === "R" || x.t === "Q")) return false;
    if (rest.length === 1) return true;
    return rest.every(x => x.t === "B") && new Set(rest.map(x => light(x.s))).size === 1;
  }

  /** Whether colour c has anything that could still mate (a lone king, or king and one minor piece, can't). */
  function canMate(pos, c) {
    const mine = pos.board.filter(p => p && colorOf(p) === c && typeOf(p) !== "K").map(typeOf);
    if (mine.some(t => t === "P" || t === "R" || t === "Q")) return true;
    return mine.length >= 2;
  }

  // ---------- a game: the start, the moves played, every position since
  /** A new game from FEN (the normal start when left out). */
  function game(fen) {
    const pos = fromFen(fen || START);
    if (!pos) throw new Error("Not a chess position: " + fen);
    return { start: fen || START, pos, history: [], positions: [pos], keys: [key(pos)] };
  }

  /**
   * Plays a move if it is legal: "e2e4", or {from, to, promo}. Returns what was played ({...move, san, uci, ply,
   * check, mate}) or null. A promotion without its piece is not played (the page asks which piece first).
   */
  function play(g, want) {
    const legal = moves(g.pos), m = find(g.pos, want, legal);
    if (!m) return null;
    const rec = { ...m, san: san(g.pos, m, legal), uci: uci(m), ply: g.history.length };
    g.pos = apply(g.pos, m);
    rec.check = inCheck(g.pos);
    rec.mate = rec.san.endsWith("#");
    g.history.push(rec);
    g.positions.push(g.pos);
    g.keys.push(key(g.pos));
    return rec;
  }

  /** Takes the last move back. Returns it, or null at the start. */
  function undo(g) {
    if (!g.history.length) return null;
    const rec = g.history.pop();
    g.positions.pop(); g.keys.pop();
    g.pos = g.positions[g.positions.length - 1];
    return rec;
  }

  /** A game from a list of UCI moves; null if one of them isn't legal. */
  function replay(list, fen) {
    const g = game(fen);
    for (const u of list || []) if (!play(g, u)) return null;
    return g;
  }

  /** Whether the move from → to needs a promotion piece (a pawn reaching the last rank, legally). */
  function needsPromo(pos, from, to) {
    const f = square(from), t = square(to);
    return moves(pos).some(m => m.from === f && m.to === t && m.promo);
  }

  /**
   * How the game stands: {over, result ("1-0" | "0-1" | "1/2-1/2" | null), reason, check, turn}. reason:
   * "mate" · "stalemate" · "repetition" (the same position a third time) · "fifty" (fifty moves each without a
   * capture or pawn move) · "material" (nobody can mate).
   */
  function status(g) {
    const pos = g.pos, check = inCheck(pos), any = moves(pos).length > 0;
    const done = (result, reason) => ({ over: true, result, reason, check, turn: pos.turn });
    if (!any) return check ? done(pos.turn === "w" ? "0-1" : "1-0", "mate") : done("1/2-1/2", "stalemate");
    if (insufficient(pos)) return done("1/2-1/2", "material");
    if (pos.half >= 100) return done("1/2-1/2", "fifty");
    const k = g.keys[g.keys.length - 1];
    if (g.keys.filter(x => x === k).length >= 3) return done("1/2-1/2", "repetition");
    return { over: false, result: null, reason: null, check, turn: pos.turn };
  }

  /** Pieces off the board, by colour of their owner, most valuable first, and white's material lead in points. */
  function captured(pos) {
    const full = { P: 8, N: 2, B: 2, R: 2, Q: 1 };
    const count = c => { const n = { P: 0, N: 0, B: 0, R: 0, Q: 0 }; for (const p of pos.board) if (p && colorOf(p) === c && typeOf(p) !== "K") n[typeOf(p)]++; return n; };
    const w = count("w"), b = count("b");
    const gone = n => {
      // a promoted pawn stands in for a missing pawn: count missing pawns after what promotions used up
      const extra = Math.max(0, n.N - 2) + Math.max(0, n.B - 2) + Math.max(0, n.R - 2) + Math.max(0, n.Q - 1);
      const out = [];
      for (const t of ["Q", "R", "B", "N"]) for (let i = n[t]; i < full[t]; i++) out.push(t);
      for (let i = n.P + extra; i < 8; i++) out.push("P");
      return out;
    };
    const points = n => n.P + 3 * n.N + 3 * n.B + 5 * n.R + 9 * n.Q;
    return { w: gone(w), b: gone(b), lead: points(w) - points(b) };
  }

  const REASONS = new Set(["mate", "resign", "time", "abandon", "stalemate", "repetition", "fifty", "material", "agreed"]);

  /** The game as PGN text. tags: {White, Black, Date, Event, ...}; result: "1-0" | "0-1" | "1/2-1/2" | "*". */
  function pgn(g, tags, result) {
    const res = result || "*";
    const head = { Event: "Crew chess", Site: "Crew", Date: new Date().toISOString().slice(0, 10).replace(/-/g, "."), White: "?", Black: "?", ...(tags || {}), Result: res };
    const lines = Object.entries(head).map(([k, v]) => `[${k} "${String(v).replace(/["\\]/g, "")}"]`);
    if (g.start !== START) lines.push(`[FEN "${g.start}"]`);
    return lines.join("\n") + "\n\n" + movetext(g, res);
  }

  /** "1. e4 e5 2. Nf3 …" with the result at the end, wrapped at 80 characters. */
  function movetext(g, result) {
    const first = fromFen(g.start), words = [];
    let n = first.full, white = first.turn === "w";
    g.history.forEach((m, i) => {
      if (white) words.push(n + ".");
      else if (i === 0) words.push(n + "...");
      words.push(m.san);
      if (!white) n++;
      white = !white;
    });
    if (result) words.push(result);
    const lines = [];
    let line = "";
    for (const w of words) { if (line && line.length + w.length + 1 > 80) { lines.push(line); line = w; } else line = line ? line + " " + w : w; }
    if (line) lines.push(line);
    return lines.join("\n");
  }

  /** Counts the move tree to a depth: the standard check that move generation is right. */
  function perft(pos, depth) {
    if (depth === 0) return 1;
    const list = moves(pos);
    if (depth === 1) return list.length;
    let n = 0;
    for (const m of list) n += perft(apply(pos, m), depth - 1);
    return n;
  }

  return {
    START, FILES, VALUE, REASONS, at, fileOf, rankOf, name, square, colorOf, typeOf, other, piece, light,
    fromFen, toFen, attacked, inCheck, moves, apply, uci, find, san, key, insufficient, canMate,
    game, play, undo, replay, needsPromo, status, captured, pgn, movetext, perft,
  };
});
