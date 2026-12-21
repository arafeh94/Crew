// The board on screen, without the page: where a square is drawn, which square a point is on, how long a piece slides,
// and what a clock shows and when it next changes (so the page redraws a clock only then, not every frame). Squares
// are 0..63 (a1 = 0); col and row count from the board's top-left corner on screen. Loaded by index.html
// (window.ChessView) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.ChessView = make();
})(typeof self !== "undefined" ? self : this, function () {
  /** Where square s is drawn: [col, row], white at the bottom when orient is "w". */
  const colRow = (s, orient) => orient === "b" ? [7 - (s & 7), s >> 3] : [s & 7, 7 - (s >> 3)];
  /** The square drawn at [col, row]. */
  const fromColRow = (col, row, orient) => orient === "b" ? row * 8 + (7 - col) : (7 - row) * 8 + col;
  /** The square under a point (x, y from the board's top-left corner, size its width), or -1 off the board. */
  function squareAt(x, y, size, orient) {
    const col = Math.floor((x / size) * 8), row = Math.floor((y / size) * 8);
    return col < 0 || col > 7 || row < 0 || row > 7 ? -1 : fromColRow(col, row, orient);
  }

  /**
   * How long a piece slides over `dist` squares, in ms: 150 to 240 for a move, a short settle (70 to 140) for a
   * piece dropped by hand, which only has the last bit of its square to cover.
   */
  function moveMs(dist, dropped) {
    const ms = dropped ? 70 + 60 * dist : 150 + 22 * dist;
    return Math.round(Math.min(dropped ? 140 : 240, Math.max(dropped ? 70 : 150, ms)));
  }

  // ---------- clocks
  const LOW = 20000; // under 20 s a clock shows tenths and turns red
  const clockLow = ms => ms < LOW;
  /** What a clock shows: "9:58", "1:02:03", and tenths under 20 s ("12.3"). */
  function clockText(ms) {
    ms = Math.max(0, ms);
    if (ms < LOW) { const t = Math.floor(ms / 100); return `${Math.floor(t / 10)}.${t % 10}`; }
    const s = Math.ceil(ms / 1000), h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), r = s % 60;
    return h ? `${h}:${String(m).padStart(2, "0")}:${String(r).padStart(2, "0")}` : `${m}:${String(r).padStart(2, "0")}`;
  }
  /** How long until a running clock with `ms` left shows something else (its text, its colour, or zero). */
  function clockDelay(ms) {
    if (ms <= 0) return 250; // at zero: only the verdict is still to come
    const next = ms < LOW ? Math.floor(ms / 100) * 100 : Math.max((Math.ceil(ms / 1000) - 1) * 1000, LOW - 1);
    return Math.max(16, Math.min(1000, ms - next + 1));
  }

  return { colRow, fromColRow, squareAt, moveMs, clockLow, clockText, clockDelay };
});
