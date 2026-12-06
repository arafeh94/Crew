// Chess games with the team, without the page: the shared scheme (crew-room.js: what is stored on the team's game
// task, joining, invites, the lobby) with chess's own keys and messages. The host is always one of the two players;
// whoever else joins (up to four in a room) watches. Both players check every move with rules.js; the host's word
// settles what the rules can't see (clocks running out, someone leaving).
// Loaded by index.html (window.ChessRoom, after crew-room.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./crew-room.js"));
  else root.ChessRoom = make(root.CrewRoom);
})(typeof self !== "undefined" ? self : this, function (CrewRoom) {
  const { str, int, isObj, account } = CrewRoom.check;
  /** The time controls: minutes each and seconds added per move. "none": no clock. */
  const CLOCKS = ["none", "1+0", "3+2", "5+0", "10+0", "15+10", "30+0"];
  const SIDES = ["w", "random", "b"];
  const RESULTS = ["1-0", "0-1", "1/2-1/2"];
  const REASONS = ["mate", "resign", "time", "abandon", "stalemate", "repetition", "fifty", "material", "agreed"];
  const UCI = /^[a-h][1-8][a-h][1-8][qrbn]?$/;
  const GID = /^[a-z0-9]{6}-\d{1,4}$/;

  const clock = v => CLOCKS.includes(v) ? v : "10+0";
  const side = v => SIDES.includes(v) ? v : "random";
  const gid = v => typeof v === "string" && GID.test(v) ? v : null;
  const uci = v => typeof v === "string" && UCI.test(v) ? v : null;
  /** A time control in milliseconds: {base, inc}, or null for none. */
  const ms = c => { const m = /^(\d+)\+(\d+)$/.exec(clock(c)); return m ? { base: +m[1] * 60000, inc: +m[2] * 1000 } : null; };
  const left = v => v == null ? null : int(v, 0, 4 * 3600000);

  /**
   * Chess's own messages (the shared ones are in crew-room.js):
   *   setup   the host's lobby choices: time control, which side the host takes, and who plays them
   *   start   a game begins: its id, who plays white and black, the time control
   *   move    a player's move: the game, how many half-moves came before it (n), the move, their clock after it
   *   resign  a player gives up · draw: offer, accept or decline · need: "send me the whole game" (out of step)
   *   sync    the host's whole game: for someone joining while it runs, or a player out of step
   *   end     the host's verdict on what the board can't show (time, someone left)
   *   posted  someone put the game on the team's task, so nobody posts it twice · react: a quick emoji, 0..5
   */
  const scheme = CrewRoom.make({
    prefix: "chess", game: "Chess", emoji: "♟️", play: "game",
    profile: () => ({}),
    messages: {
      setup: m => ({ clock: clock(m.clock), side: side(m.side), opponent: account(m.opponent) }),
      start: m => gid(m.gid) && account(m.white) && account(m.black) && m.white !== m.black
        ? { gid: m.gid, white: m.white, black: m.black, clock: clock(m.clock) } : null,
      move: m => gid(m.gid) && uci(m.uci) ? { gid: m.gid, n: int(m.n, 0, 3000), uci: m.uci, left: left(m.left) } : null,
      resign: m => gid(m.gid) ? { gid: m.gid } : null,
      draw: m => gid(m.gid) && ["offer", "accept", "decline"].includes(m.act) ? { gid: m.gid, act: m.act } : null,
      need: m => gid(m.gid) ? { gid: m.gid } : null,
      sync: m => {
        if (!gid(m.gid) || !account(m.white) || !account(m.black)) return null;
        const moves = Array.isArray(m.moves) ? m.moves.slice(0, 3000) : [];
        if (!moves.every(uci)) return null;
        const clocks = Array.isArray(m.clocks) && m.clocks.length === 2 ? m.clocks.map(left) : null;
        const end = isObj(m.end) && RESULTS.includes(m.end.result) && REASONS.includes(m.end.reason) ? { result: m.end.result, reason: m.end.reason } : null;
        return { gid: m.gid, white: m.white, black: m.black, clock: clock(m.clock), moves, clocks, end };
      },
      end: m => gid(m.gid) && RESULTS.includes(m.result) && REASONS.includes(m.reason) ? { gid: m.gid, result: m.result, reason: m.reason } : null,
      posted: m => gid(m.gid) ? { gid: m.gid } : null,
      react: m => ({ e: int(m.e, 0, 5) }),
    },
  });

  /** The quick reactions, in the order react sends them. */
  const REACTS = ["\u{1F44B}", "\u{1F44D}", "\u{1F605}", "\u{1F525}", "\u{1F914}", "GG"];

  /** The players' seats for a new game: the host's side choice ("w", "b", "random") against one opponent. */
  function seats(hostId, opponentId, choice, rand) {
    const hostWhite = choice === "w" ? true : choice === "b" ? false : (rand || Math.random)() < 0.5;
    return hostWhite ? { white: hostId, black: opponentId } : { white: opponentId, black: hostId };
  }

  /** The id of a room's n-th game: "ab12cd-3". */
  const gameId = (roomId, n) => `${roomId}-${Math.max(1, n | 0)}`;

  return { ...scheme, CLOCKS, SIDES, RESULTS, REASONS, REACTS, clock, side, ms, seats, gameId, str };
});
