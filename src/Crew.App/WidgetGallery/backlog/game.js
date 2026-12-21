// Backlog: tickets fall into the sprint board; fill a row to ship it. The game without the page: the board, the
// falling ticket, hold, the bug rule, the hotfix and tech debt from other racers. Loaded by index.html
// (window.Backlog) and by the node tests (module.exports).
//
// The board is ROWS strings' worth of cells, top first; the top HIDDEN rows are above the visible board. A cell is
// "." (empty), a ticket's letter (I O T S Z J L), the same letter in lower case when that cell carries a bug, or "#"
// (tech debt another racer sent).
//
// The rules that aren't the usual ones:
//   bugs      some tickets carry a bug on one cell. A full row with a bug in it doesn't ship: it waits until a row
//             next to it ships, which squashes the bug, and then it ships with it (worth extra points). A game can
//             be played without them (start's `bugs` false): the same seed then deals the same tickets, bug-free.
//   hotfix    once a game, removes the bottom row.
//   releases  shipping 2 or more rows at once is a release; in a race it sends rows of tech debt to the leader.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.Backlog = make();
})(typeof self !== "undefined" ? self : this, function () {
  const COLS = 10, ROWS = 22, HIDDEN = 2;
  const TYPES = "IOTSZJL";
  const C = {
    LOCK: 0.5,          // seconds a landed ticket waits before it locks
    RESETS: 15,         // moves that may restart that wait, per row reached
    SOFT: 0.05,         // seconds a row while soft dropping
    BUG_FROM: 8,        // the first tickets never carry a bug
    BUG_ODDS: 1 / 7,    // then about one ticket in seven does
    LINES_PER_SPRINT: 10,
    MAX_SPRINT: 20,
    POINTS: [0, 100, 300, 500, 800], // rows shipped at once, times the sprint
    COMBO: 50,          // per ticket in a row that ships something, times the sprint
    SQUASH: 250,        // per bug squashed, times the sprint
    DEBT: [0, 0, 1, 2, 4], // rows of tech debt a release sends
    MAX_DEBT: 10,       // rows of debt that land at once
  };

  // Each ticket's cells in its first position, in a 4×4 box (I and O) or 3×3 (the rest).
  const SHAPES = {
    I: [[0, 1], [1, 1], [2, 1], [3, 1]], O: [[1, 0], [2, 0], [1, 1], [2, 1]], T: [[1, 0], [0, 1], [1, 1], [2, 1]],
    S: [[1, 0], [2, 0], [0, 1], [1, 1]], Z: [[0, 0], [1, 0], [1, 1], [2, 1]], J: [[0, 0], [0, 1], [1, 1], [2, 1]],
    L: [[2, 0], [0, 1], [1, 1], [2, 1]],
  };
  /** CELLS[type][rot]: the cells turned clockwise rot times, in the same order (so a bug stays on its cell). */
  const CELLS = {};
  for (const t of TYPES) {
    const n = t === "I" || t === "O" ? 4 : 3;
    let c = SHAPES[t];
    CELLS[t] = [];
    for (let r = 0; r < 4; r++) { CELLS[t].push(c); if (t !== "O") c = c.map(([x, y]) => [n - 1 - y, x]); }
  }
  // Where to try a turned ticket when it doesn't fit where it is (the usual wall kicks), x right and y down.
  const flip = list => list.map(([x, y]) => [x, -y]);
  const KICKS = {
    "01": [[0, 0], [-1, 0], [-1, 1], [0, -2], [-1, -2]], "10": [[0, 0], [1, 0], [1, -1], [0, 2], [1, 2]],
    "12": [[0, 0], [1, 0], [1, -1], [0, 2], [1, 2]], "21": [[0, 0], [-1, 0], [-1, 1], [0, -2], [-1, -2]],
    "23": [[0, 0], [1, 0], [1, 1], [0, -2], [1, -2]], "32": [[0, 0], [-1, 0], [-1, -1], [0, 2], [-1, 2]],
    "30": [[0, 0], [-1, 0], [-1, -1], [0, 2], [-1, 2]], "03": [[0, 0], [1, 0], [1, 1], [0, -2], [1, -2]],
  };
  const KICKS_I = {
    "01": [[0, 0], [-2, 0], [1, 0], [-2, -1], [1, 2]], "10": [[0, 0], [2, 0], [-1, 0], [2, 1], [-1, -2]],
    "12": [[0, 0], [-1, 0], [2, 0], [-1, 2], [2, -1]], "21": [[0, 0], [1, 0], [-2, 0], [1, -2], [-2, 1]],
    "23": [[0, 0], [2, 0], [-1, 0], [2, 1], [-1, -2]], "32": [[0, 0], [-2, 0], [1, 0], [-2, -1], [1, 2]],
    "30": [[0, 0], [1, 0], [-2, 0], [1, -2], [-2, 1]], "03": [[0, 0], [-1, 0], [2, 0], [-1, 2], [2, -1]],
  };
  for (const k of Object.keys(KICKS)) { KICKS[k] = flip(KICKS[k]); KICKS_I[k] = flip(KICKS_I[k]); } // the tables have y up

  /** A seeded random number generator (mulberry32): the same seed deals the same tickets to every racer. */
  function rngOf(seed) {
    let a = seed >>> 0;
    return () => {
      a = (a + 0x6D2B79F5) >>> 0;
      let t = a;
      t = Math.imul(t ^ (t >>> 15), t | 1);
      t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }

  const emptyRow = () => Array(COLS).fill(".");
  const isBug = c => c >= "a" && c <= "z";

  /** The cells a ticket covers on the board: [{x, y, i}], i its cell (0..3). */
  function cellsOf(p) { return CELLS[p.type][p.rot].map(([x, y], i) => ({ x: p.x + x, y: p.y + y, i })); }

  function fits(s, p) {
    for (const c of cellsOf(p)) {
      if (c.x < 0 || c.x >= COLS || c.y >= ROWS) return false;
      if (c.y >= 0 && s.board[c.y][c.x] !== ".") return false;
    }
    return true;
  }

  /** Seconds a row at a sprint (the usual curve: 1 s at the first, quicker each sprint). */
  const gravity = level => Math.pow(0.8 - (Math.min(level, C.MAX_SPRINT) - 1) * 0.007, Math.min(level, C.MAX_SPRINT) - 1);

  function create(o = {}) {
    const s = { cols: COLS, rows: ROWS, hidden: HIDDEN };
    start(s, o.seed == null ? 1 : o.seed, o.bugs);
    s.mode = "ready";
    return s;
  }

  /** A new game; the seed decides the tickets and the bugs on them. `bugs` false: no ticket carries one. */
  function start(s, seed, bugs = true) {
    seed = (seed >>> 0) || 1;
    Object.assign(s, {
      seed, bugs: bugs !== false, rng: rngOf(seed), debtRng: rngOf(seed ^ 0x9E3779B9),
      board: Array.from({ length: ROWS }, emptyRow), queue: [], dealt: 0, piece: null, held: null, canHold: true,
      score: 0, lines: 0, level: 1, combo: -1, squashed: 0, hotfix: 1, incoming: [], sent: 0, pieces: 0,
      fall: 0, lock: 0, resets: 0, lowest: 0, time: 0, mode: "run", events: [],
    });
    refill(s);
    spawn(s, s.queue.shift());
    return s;
  }

  /** Keeps at least 7 tickets coming: each round of 7 has every ticket once, shuffled. */
  function refill(s) {
    while (s.queue.length < 7) {
      const bag = TYPES.split("");
      for (let i = bag.length - 1; i > 0; i--) { const j = Math.floor(s.rng() * (i + 1)); [bag[i], bag[j]] = [bag[j], bag[i]]; }
      for (const type of bag) {
        const odds = s.rng(), cell = Math.floor(s.rng() * 4);
        // drawn either way, so a game without bugs deals the same tickets as one with them
        s.queue.push({ type, bug: s.bugs && s.dealt >= C.BUG_FROM && odds < C.BUG_ODDS ? cell : -1 });
        s.dealt++;
      }
    }
  }

  /** Puts a ticket at the top; when it can't fit there, the board is full and the game is over. */
  function spawn(s, t) {
    refill(s);
    const p = { type: t.type, bug: t.bug, rot: 0, x: 3, y: 0 };
    if (!fits(s, p)) { s.piece = null; over(s); return false; }
    const down = { ...p, y: 1 };
    s.piece = fits(s, down) ? down : p;
    s.fall = 0; s.lock = 0; s.resets = 0; s.lowest = s.piece.y;
    return true;
  }

  function over(s) {
    if (s.mode === "over") return;
    s.mode = "over";
    s.events.push({ type: "over" });
  }

  const grounded = s => !fits(s, { ...s.piece, y: s.piece.y + 1 });

  /** A move or turn that worked: on the ground it restarts the lock wait, a limited number of times. */
  function touched(s) {
    if (grounded(s) && s.resets < C.RESETS) { s.lock = 0; s.resets++; }
  }

  /** Moves the ticket a column left (-1) or right (1). */
  function move(s, dx) {
    if (s.mode !== "run" || !s.piece) return false;
    const q = { ...s.piece, x: s.piece.x + dx };
    if (!fits(s, q)) return false;
    s.piece = q;
    touched(s);
    return true;
  }

  /** Turns the ticket clockwise (1) or back (-1), kicking it off a wall or the stack when it has to. */
  function rotate(s, dir) {
    if (s.mode !== "run" || !s.piece) return false;
    const p = s.piece;
    if (p.type === "O") return true;
    const to = (p.rot + (dir < 0 ? 3 : 1)) % 4;
    for (const [dx, dy] of (p.type === "I" ? KICKS_I : KICKS)[`${p.rot}${to}`]) {
      const q = { ...p, rot: to, x: p.x + dx, y: p.y + dy };
      if (fits(s, q)) { s.piece = q; touched(s); s.events.push({ type: "turn" }); return true; }
    }
    return false;
  }

  /** Where the ticket would land: its y. */
  function ghostY(s) {
    if (!s.piece) return 0;
    let y = s.piece.y;
    while (fits(s, { ...s.piece, y: y + 1 })) y++;
    return y;
  }

  /** Drops the ticket straight down and locks it: 2 points a row. */
  function hardDrop(s) {
    if (s.mode !== "run" || !s.piece) return false;
    const y = ghostY(s), n = y - s.piece.y;
    s.piece = { ...s.piece, y };
    s.score += 2 * n;
    s.events.push({ type: "drop", n });
    lockPiece(s);
    return true;
  }

  /** Stores the ticket for later, or swaps it with the stored one: once per ticket. */
  function hold(s) {
    if (s.mode !== "run" || !s.piece || !s.canHold) return false;
    const cur = { type: s.piece.type, bug: s.piece.bug };
    const next = s.held || s.queue.shift();
    s.held = cur;
    s.canHold = false;
    s.events.push({ type: "hold" });
    spawn(s, next);
    return true;
  }

  /** The hotfix: once a game, the bottom row goes. */
  function hotfix(s) {
    if (s.mode !== "run" || s.hotfix < 1) return false;
    s.hotfix--;
    s.board.pop();
    s.board.unshift(emptyRow());
    if (s.piece && !fits(s, s.piece)) { const q = { ...s.piece, y: s.piece.y + 1 }; if (fits(s, q)) s.piece = q; }
    s.events.push({ type: "hotfix" });
    return true;
  }

  /**
   * Ships the full rows. A full row with a bug ships only next to a row that ships (squashing its bugs), which can
   * chain. Returns {lines, squashed, rows (board rows shipped)}.
   */
  function clearRows(s) {
    const full = r => r >= 0 && r < ROWS && s.board[r].every(c => c !== ".");
    const buggy = r => s.board[r].some(isBug);
    const ship = new Set();
    for (let r = 0; r < ROWS; r++) if (full(r) && !buggy(r)) ship.add(r);
    for (let grew = ship.size > 0; grew;) {
      grew = false;
      for (let r = 0; r < ROWS; r++) if (!ship.has(r) && full(r) && (ship.has(r - 1) || ship.has(r + 1))) { ship.add(r); grew = true; }
    }
    let squashed = 0;
    for (const r of ship) squashed += s.board[r].filter(isBug).length;
    if (ship.size) {
      s.board = s.board.filter((_, r) => !ship.has(r));
      while (s.board.length < ROWS) s.board.unshift(emptyRow());
    }
    return { lines: ship.size, squashed, rows: [...ship].sort((a, b) => a - b) };
  }

  /** Full rows a bug keeps from shipping. */
  function blockedRows(s) {
    let n = 0;
    for (const row of s.board) if (row.every(c => c !== ".") && row.some(isBug)) n++;
    return n;
  }

  function lockPiece(s) {
    const p = s.piece;
    const before = blockedRows(s);
    let above = true;
    for (const c of cellsOf(p)) {
      if (c.y >= 0) s.board[c.y][c.x] = c.i === p.bug ? p.type.toLowerCase() : p.type;
      if (c.y >= HIDDEN) above = false;
    }
    s.piece = null; s.canHold = true; s.pieces++;
    s.events.push({ type: "lock", bug: p.bug >= 0 });
    if (above) { over(s); return; } // locked wholly above the board
    const r = clearRows(s);
    if (r.lines) {
      s.combo++;
      const points = (C.POINTS[Math.min(r.lines, 4)] + (s.combo > 0 ? C.COMBO * s.combo : 0) + r.squashed * C.SQUASH) * s.level;
      s.score += points; s.lines += r.lines; s.squashed += r.squashed;
      // A release first pays off the tech debt waiting to land here; the rest goes to the leader.
      let debt = C.DEBT[Math.min(r.lines, 4)];
      while (debt > 0 && s.incoming.length) {
        const take = Math.min(debt, s.incoming[0].n);
        s.incoming[0].n -= take; debt -= take;
        if (!s.incoming[0].n) s.incoming.shift();
      }
      s.events.push({ type: "clear", lines: r.lines, squashed: r.squashed, combo: s.combo, points, release: r.lines >= 2, rows: r.rows });
      if (debt) { s.sent += debt; s.events.push({ type: "debt", n: debt }); }
      const level = Math.min(C.MAX_SPRINT, 1 + Math.floor(s.lines / C.LINES_PER_SPRINT));
      if (level > s.level) { s.level = level; s.events.push({ type: "level", level }); }
    } else {
      s.combo = -1;
      landDebt(s);
      if (s.mode !== "run") return;
    }
    if (blockedRows(s) > before) s.events.push({ type: "blocked" });
    spawn(s, s.queue.shift());
  }

  /** Tech debt another racer sent: it lands under the stack when a ticket locks without shipping anything. */
  function receive(s, n, by) {
    if (s.mode !== "run") return false;
    n = Math.max(1, Math.min(C.MAX_DEBT, Math.floor(n) || 1));
    s.incoming.push({ n, by: by || "" });
    return true;
  }

  /** Raises the stack by the waiting debt (at most MAX_DEBT rows), each batch with one gap to dig through. */
  function landDebt(s) {
    let left = C.MAX_DEBT, landed = 0;
    while (s.incoming.length && left > 0) {
      const batch = s.incoming[0], n = Math.min(batch.n, left);
      const hole = Math.floor(s.debtRng() * COLS);
      for (let i = 0; i < n; i++) {
        const gone = s.board.shift();
        if (gone.some(c => c !== ".")) { over(s); }
        const row = Array(COLS).fill("#");
        row[hole] = ".";
        s.board.push(row);
      }
      batch.n -= n; left -= n; landed += n;
      if (!batch.n) s.incoming.shift();
    }
    if (landed) s.events.push({ type: "debtIn", n: landed });
  }

  /** Waiting rows of tech debt. */
  const pending = s => s.incoming.reduce((a, b) => a + b.n, 0);

  /** Time passing: the ticket falls (faster with soft), and locks after resting on something for a moment. */
  function step(s, dt, input = {}) {
    if (s.mode !== "run" || !s.piece) return;
    s.time += dt;
    const g = gravity(s.level), per = input.soft ? Math.min(g, C.SOFT) : g;
    s.fall += dt;
    while (s.fall >= per) {
      if (grounded(s)) { s.fall = 0; break; }
      s.fall -= per;
      s.piece = { ...s.piece, y: s.piece.y + 1 };
      if (input.soft) s.score += 1;
      if (s.piece.y > s.lowest) { s.lowest = s.piece.y; s.resets = 0; }
      s.lock = 0;
    }
    if (grounded(s)) {
      s.lock += dt;
      if (s.lock >= C.LOCK) lockPiece(s);
    } else s.lock = 0;
  }

  /** The visible board with the falling ticket in it: 200 characters, top row first (what other racers draw). */
  function picture(s) {
    const rows = s.board.slice(HIDDEN).map(r => r.slice());
    if (s.piece) for (const c of cellsOf(s.piece)) {
      if (c.y >= HIDDEN) rows[c.y - HIDDEN][c.x] = c.i === s.piece.bug ? s.piece.type.toLowerCase() : s.piece.type;
    }
    return rows.map(r => r.join("")).join("");
  }

  return {
    COLS, ROWS, HIDDEN, TYPES, C, CELLS, rngOf, cellsOf, fits, gravity, create, start, move, rotate, ghostY, hardDrop,
    hold, hotfix, receive, pending, step, picture, clearRows, blockedRows, isBug, refill,
  };
});
