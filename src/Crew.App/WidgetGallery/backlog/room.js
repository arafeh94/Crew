// Backlog race rooms, without the page: the shared scheme (crew-room.js: what is stored on the team's game task,
// joining, invites, the lobby) with Backlog's own keys and messages, so it can share a task with Bug Hop.
// Everyone plays the same tickets (the host's seed) on their own board and sends a picture of it ten times a
// second. Loaded by index.html (window.BacklogRoom, after crew-room.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./crew-room.js"));
  else root.BacklogRoom = make(root.CrewRoom);
})(typeof self !== "undefined" ? self : this, function (CrewRoom) {
  const { num, int, isObj } = CrewRoom.check;
  const BOARD = /^[.#IOTSZJLiotszjl]{200}$/;

  /** A board to send: tm (the game's own clock, ms, to drop late ones), the picture, score, rows, sprint, debt waiting. */
  function snap(s, picture, pending) {
    return { t: "snap", tm: Math.round(s.time * 1000), b: picture, s: s.score, l: s.lines, v: s.level, i: pending };
  }

  /** A board sent by another player, checked, or null. */
  function readSnap(m) {
    if (!isObj(m) || typeof m.b !== "string" || !BOARD.test(m.b)) return null;
    return { tm: num(m.tm, 0, 1e10), board: m.b, score: int(m.s, 0, 99999999), lines: int(m.l, 0, 99999), level: int(m.v, 1, 99), incoming: int(m.i, 0, 99) };
  }

  /** A game's end: {score, lines, level}. */
  const result = r => ({ score: int(r.score, 0, 99999999), lines: int(r.lines, 0, 99999), level: int(r.level, 1, 99) });

  /**
   * The race's ranking: whoever is still standing first (highest score first), then the others, the last to fill
   * up their board first (out: the order they went out in, 1 first). Players who left come last.
   * list: [{id, name, score, lines, level, out (0 = still standing), left}].
   */
  function ranking(list) {
    return (list || []).slice()
      .sort((a, b) => (!!a.left - !!b.left) || (!!a.out - !!b.out) || ((b.out || 0) - (a.out || 0)) || b.score - a.score)
      .map((r, i) => ({ id: r.id, name: r.name, score: r.score, lines: r.lines, level: r.level, won: i === 0 && !r.left, left: !!r.left }));
  }

  /** The player tech debt goes to: the other racer still standing with the most points (null when there's none). */
  function target(players) {
    let best = null;
    for (const p of players || []) if (!p.out && (!best || p.score > best.score)) best = p;
    return best ? best.id : null;
  }

  /**
   * Backlog's own messages (the shared ones are in crew-room.js): start (the host's clock time to start at, the
   * tickets' seed and whether they carry bugs) · snap (a board) · debt (rows of tech debt for player `to`) · out (a board filled up) · results
   * (the ranking).
   */
  const scheme = CrewRoom.make({
    prefix: "backlog", game: "Backlog", emoji: "\u{1F9F1}", play: "race",
    messages: {
      start: m => ({ at: num(m.at, 0, 1e15), seed: int(m.seed, 1, 4294967295), bugs: m.bugs !== false }),
      snap: m => ({ raw: m }),
      debt: (m, c) => { const to = c.account(m.to); return to ? { to, n: int(m.n, 1, 10) } : null; },
      out: m => result(m),
      results: (m, c) => ({
        ranking: (Array.isArray(m.ranking) ? m.ranking : []).slice(0, CrewRoom.MAX)
          .map(r => c.isObj(r) && c.account(r.id) ? { id: r.id, name: c.name(r.name), ...result(r), won: !!r.won, left: !!r.left } : null).filter(Boolean),
      }),
    },
  });

  return { ...scheme, snap, readSnap, result, ranking, target };
});
