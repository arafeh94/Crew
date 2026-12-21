// Planning marks, as chess.com has them: a right-click on a square colours it, a right-drag from one square to another
// draws an arrow (a knight's move as an L), Shift, Ctrl and Alt give other colours, and the same mark again takes it
// away. They stay on this page (never sent to a room's opponent). Marks are {squares: [{s, color}], arrows: [{from, to,
// color}]}; every change returns a new object. Loaded by index.html (window.ChessMarks) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.ChessMarks = make();
})(typeof self !== "undefined" ? self : this, function () {
  const COLORS = ["red", "green", "orange", "blue"];

  /** The colour for a mark ("square" or "arrow") from the keys held: as on chess.com, squares red and arrows orange. */
  function colorFor(kind, mods) {
    const m = mods || {};
    if (m.alt) return "blue";
    if (m.ctrl) return kind === "arrow" ? "red" : "orange";
    if (m.shift) return "green";
    return kind === "arrow" ? "orange" : "red";
  }

  const empty = () => ({ squares: [], arrows: [] });
  const any = m => !!m && (m.squares.length > 0 || m.arrows.length > 0);

  /** Square s coloured `color`; taken away when it already has that colour, recoloured when it has another. */
  function toggleSquare(m, s, color) {
    const had = m.squares.find(x => x.s === s), rest = m.squares.filter(x => x.s !== s);
    return { squares: had && had.color === color ? rest : rest.concat({ s, color }), arrows: m.arrows };
  }

  /** The arrow from → to in `color`; the same arrow again takes it away, in another colour recolours it. */
  function toggleArrow(m, from, to, color) {
    if (from === to || from < 0 || to < 0) return m;
    const same = a => a.from === from && a.to === to;
    const had = m.arrows.find(same), rest = m.arrows.filter(a => !same(a));
    return { squares: m.squares, arrows: had && had.color === color ? rest : rest.concat({ from, to, color }) };
  }

  /** Whether from → to is a knight's jump (squares 0..63, a1 = 0). */
  function isKnight(from, to) {
    const df = Math.abs((to & 7) - (from & 7)), dr = Math.abs((to >> 3) - (from >> 3));
    return (df === 1 && dr === 2) || (df === 2 && dr === 1);
  }

  /** A square's centre on screen, in squares from the board's top-left corner: white at the bottom when orient is "w". */
  const centre = (s, orient) => orient === "b" ? [7 - (s & 7) + 0.5, (s >> 3) + 0.5] : [(s & 7) + 0.5, 7 - (s >> 3) + 0.5];

  // The arrow's shape, in squares: the shaft's and the head's half widths, the head's length, and how far the tip
  // reaches past the target's centre.
  const SHAPE = { shaft: 0.115, head: 0.28, headLen: 0.42, tip: 0.1 };

  /**
   * The arrow from → to as one outline: a polygon of [x, y] points in squares from the board's top-left corner, so a
   * see-through colour has no darker overlaps. It starts at the first square's centre; a knight's move bends once,
   * going along its long side first.
   */
  function arrow(from, to, orient) {
    const [ax, ay] = centre(from, orient), [bx, by] = centre(to, orient);
    const unit = (x, y) => { const l = Math.hypot(x, y) || 1; return [x / l, y / l]; };
    const left = ([x, y]) => [-y, x];
    const add = (p, v, k) => [p[0] + v[0] * k, p[1] + v[1] * k];
    const { shaft: w, head: hw, headLen, tip: past } = SHAPE;
    // the last leg: straight from the start, or from the knight's corner
    let corner = null;
    if (isKnight(from, to)) corner = Math.abs(by - ay) > Math.abs(bx - ax) ? [ax, by] : [bx, ay];
    const legStart = corner || [ax, ay];
    const u = unit(bx - legStart[0], by - legStart[1]), n = left(u);
    const tip = add([bx, by], u, past), base = add(tip, u, -headLen);
    const head = [add(base, n, w), add(base, n, hw), tip, add(base, n, -hw), add(base, n, -w)];
    if (!corner) return [add([ax, ay], n, w), ...head, add([ax, ay], n, -w)];
    const u1 = unit(corner[0] - ax, corner[1] - ay), n1 = left(u1);
    const bend = k => [corner[0] + (n1[0] + n[0]) * w * k, corner[1] + (n1[1] + n[1]) * w * k];
    return [add([ax, ay], n1, w), bend(1), ...head, bend(-1), add([ax, ay], n1, -w)];
  }

  /** An SVG path for a polygon, its points scaled (squares → the overlay's units) and rounded to 0.1. */
  const pathD = (points, scale) => "M" + points.map(([x, y]) => `${Math.round(x * scale * 10) / 10} ${Math.round(y * scale * 10) / 10}`).join("L") + "Z";

  return { COLORS, SHAPE, colorFor, empty, any, toggleSquare, toggleArrow, isKnight, centre, arrow, pathD };
});
