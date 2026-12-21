// The pieces, drawn as SVG symbols (100 × 100) for each look: "classic" (Staunton-style pieces) and "bugs" (Jira-style
// issue chips: the king is an Epic, the queen a Story, rooks Tasks, bishops Sub-tasks, knights Hotfixes, pawns Bugs).
// The page puts defs() in once and each piece shows <use href="#<theme>-<w|b><K|Q|R|B|N|P>">, so changing the look only
// changes each piece's href. Every piece stands on the same baseline with its own soft shadow drawn in (an ellipse with
// a gradient: no CSS filter to redraw when a piece moves). Loaded by index.html (window.ChessArt) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.ChessArt = make();
})(typeof self !== "undefined" ? self : this, function () {
  const THEMES = [
    { id: "classic", name: "Classic" },
    { id: "bugs", name: "Bugs & tasks" },
  ];
  /** What each piece is called in each look. */
  const NAMES = {
    classic: { K: "King", Q: "Queen", R: "Rook", B: "Bishop", N: "Knight", P: "Pawn" },
    bugs: { K: "Epic", Q: "Story", R: "Task", B: "Sub-task", N: "Hotfix", P: "Bug" },
  };
  const TYPES = ["K", "Q", "R", "B", "N", "P"];

  // ---------- classic: a foot and a ring at the bottom (y 75 to 88 for all), a body, a collar and the piece's own top.
  // Parts are drawn back to front, each filled and outlined, so a collar sits over the body it covers.
  const FOOT = [["rect", 20, 81, 60, 7, 3], ["rect", 25, 75, 50, 7, 2.5]];
  const SMALL_FOOT = [["rect", 25, 81, 50, 7, 3], ["rect", 29, 75, 42, 7, 2.5]];
  const STEM = "M41 57C41 65 35.5 71.5 30 75.5H70C64.5 71.5 59 65 59 57Z"; // the queen's and the king's body
  const CLASSIC = {
    P: [...SMALL_FOOT, ["path", "M42.5 57C42.5 66 37.5 72 32.5 75.5H67.5C62.5 72 57.5 66 57.5 57Z"], ["rect", 35, 51.5, 30, 6.5, 3.25],
      ["circle", 50, 39, 13]],
    R: [...FOOT, ["path", "M35.5 75.5L37.5 47H62.5L64.5 75.5Z"], ["rect", 32, 42.5, 36, 6.5, 2],
      ["path", "M31 44V21.5H39.5V28H45.5V21.5H54.5V28H60.5V21.5H69V44Z"], ["detail", "M34 35H66"]],
    B: [...FOOT, ["path", "M42.5 57.5C42.5 66 37.5 72 33 75.5H67C62.5 72 57.5 66 57.5 57.5Z"], ["rect", 35, 51.5, 30, 6.5, 3.25],
      ["path", "M50 16.5C59.5 23.5 66 32.5 64 42.5C62.5 49.5 57 53 50 53C43 53 37.5 49.5 36 42.5C34 32.5 40.5 23.5 50 16.5Z"],
      ["circle", 50, 12.5, 4.5], ["detail", "M55.5 26.5L46 38"]],
    N: [...FOOT, ["path", "M33 75C33.5 66 39.5 60 44 52.5C40 54.5 35.5 56.5 30.5 55.5C25.5 54.5 22.5 50.5 23.8 46.2C25.2 41.8 30 37.5 34.5 32.5C38.5 28 42 22.5 46.5 19L50.5 10.5L55.5 18C65.5 21.5 71.5 32 71.5 45C71.5 57 69 66.5 68 75Z"],
      ["rect", 31, 69, 38, 6.5, 3.25], ["detail", "M60 23C66 30.5 67.8 42 65 55.5"], ["dot", 41.5, 30, 2.7], ["dot", 28.2, 47.6, 1.6]],
    Q: [...FOOT, ["path", STEM], ["rect", 34, 51, 32, 6.5, 3.25],
      ["path", "M35 52L27 26L35.5 39L39 21L45 36L50 18L55 36L61 21L64.5 39L73 26L65 52Z"],
      ["circle", 27, 25, 3.8], ["circle", 39, 19.5, 3.8], ["circle", 50, 16, 3.8], ["circle", 61, 19.5, 3.8], ["circle", 73, 25, 3.8],
      ["detail", "M35 46H65"]],
    K: [...FOOT, ["path", STEM], ["rect", 34, 51, 32, 6.5, 3.25],
      ["path", "M46.5 6H53.5V11.5H59V18H53.5V25H46.5V18H41V11.5H46.5Z"], ["path", "M39.5 32C39.5 26.5 44 22.5 50 22.5C56 22.5 60.5 26.5 60.5 32Z"],
      ["path", "M36.5 52L32 35Q31.5 31 35.5 31H64.5Q68.5 31 68 35L63.5 52Z"], ["detail", "M34.5 39H65.5"]],
  };
  // white: warm off-white with a dark outline; black: deep charcoal with a faint light edge, so it holds on dark squares
  const INK = {
    w: { fill: "url(#chess-cw)", line: "#28221E", detail: "#28221E", edge: null },
    b: { fill: "url(#chess-cb)", line: "#0E0C0B", detail: "#CFC6BA", edge: "rgba(255,255,255,.2)" },
  };
  const SHADOW = (rx, ry) => `<ellipse cx="50" cy="88.5" rx="${rx}" ry="${ry}" fill="url(#chess-shadow)"/>`;

  function classic(c, t) {
    const ink = INK[c];
    const solid = CLASSIC[t].filter(([k]) => k !== "dot" && k !== "detail"), marks = CLASSIC[t].filter(([k]) => k === "dot" || k === "detail");
    const shape = ([kind, ...a]) => {
      if (kind === "path") return `<path d="${a[0]}"/>`;
      if (kind === "circle") return `<circle cx="${a[0]}" cy="${a[1]}" r="${a[2]}"/>`;
      if (kind === "rect") return `<rect x="${a[0]}" y="${a[1]}" width="${a[2]}" height="${a[3]}" rx="${a[4]}"/>`;
      if (kind === "dot") return `<circle cx="${a[0]}" cy="${a[1]}" r="${a[2]}" fill="${ink.detail}"/>`;
      if (kind === "detail") return `<path d="${a[0]}" fill="none" stroke="${ink.detail}" stroke-width="2.5" stroke-linecap="round"/>`;
      return "";
    };
    const body = solid.map(shape).join("");
    // the light edge: the same outline drawn wider underneath; the fills on top keep only its outer half. The page can
    // make it stronger where a black piece sits on a dark background (--piece-edge, e.g. the captured pieces' row).
    const edge = ink.edge ? `<g fill="none" style="stroke:var(--piece-edge, ${ink.edge})" stroke-width="6.5" stroke-linejoin="round">${body}</g>` : "";
    return SHADOW(t === "P" ? 26 : 31, 5) + edge
      + `<g fill="${ink.fill}" stroke="${ink.line}" stroke-width="3" stroke-linejoin="round">${body}</g>` + marks.map(shape).join("");
  }

  // ---------- bugs: a chip in the side's colour holding the issue type's tile
  const TILE = { K: "#904EE2", Q: "#36B37E", R: "#2684FF", B: "#00A3BF", N: "#FF8B00", P: "#E5493A" };
  const GLYPH = {
    K: `<path d="M54 39L40 57H49L45 69L60 50H51Z" fill="#fff"/>`,
    Q: `<path d="M41 41H59V67L50 60L41 67Z" fill="#fff"/>`,
    R: `<path d="M40 54L47 61L61 46" fill="none" stroke="#fff" stroke-width="5.5" stroke-linecap="round" stroke-linejoin="round"/>`,
    B: `<rect x="39" y="43" width="13" height="13" rx="2.5" fill="none" stroke="#fff" stroke-width="3.5"/><rect x="48" y="52" width="13" height="13" rx="2.5" fill="#fff"/>`,
    N: `<path d="M50 40C58 48 62 53 60 60C58 67 42 67 40 60C39 54 43 50 46 46C47 52 50 54 52 52C54 48 52 43 50 40Z" fill="#fff"/>`,
    P: `<circle cx="50" cy="54" r="8.5" fill="#fff"/><path d="M50 45.5V41M44 47L40.5 43.5M56 47L59.5 43.5" stroke="#fff" stroke-width="3" stroke-linecap="round"/>`,
  };
  const CHIP = {
    w: { fill: "url(#chess-bw)", line: "#42526E", ring: "rgba(9,30,66,.12)", edge: null },
    b: { fill: "url(#chess-bb)", line: "#071023", ring: "rgba(255,255,255,.12)", edge: "rgba(255,255,255,.2)" },
  };

  function bugs(c, t) {
    const chip = CHIP[c];
    const crown = t === "K" ? `<path d="M33 25L37 10L44.5 18L50 6.5L55.5 18L63 10L67 25Z" fill="#FFC400" stroke="#8A5700" stroke-width="2.5" stroke-linejoin="round"/>` : "";
    return SHADOW(28, 4.5)
      + (chip.edge ? `<circle cx="50" cy="54" r="33" fill="none" style="stroke:var(--piece-edge, ${chip.edge})" stroke-width="6.5"/>` : "")
      + `<circle cx="50" cy="54" r="33" fill="${chip.fill}" stroke="${chip.line}" stroke-width="3"/>`
      + `<circle cx="50" cy="54" r="27" fill="none" stroke="${chip.ring}" stroke-width="2"/>`
      + `<rect x="32" y="36" width="36" height="36" rx="8.5" fill="${TILE[t]}"/><rect x="32" y="36" width="36" height="36" rx="8.5" fill="url(#chess-sheen)" stroke="rgba(0,0,0,.16)" stroke-width="1.5"/>`
      + GLYPH[t] + crown;
  }

  /** Every piece of every look as one hidden <svg> of symbols, plus the gradients they use. */
  function defs() {
    const lin = (id, stops) => `<linearGradient id="${id}" x1="0" y1="0" x2="0" y2="1">${stops.map(([o, c, a]) => `<stop offset="${o}" stop-color="${c}"${a != null ? ` stop-opacity="${a}"` : ""}/>`).join("")}</linearGradient>`;
    const grads = lin("chess-cw", [[0, "#FFFDF8"], [0.55, "#F2EADB"], [1, "#D9CBB5"]])
      + lin("chess-cb", [[0, "#5A534D"], [0.5, "#37312D"], [1, "#1C1917"]])
      + lin("chess-bw", [[0, "#FFFFFF"], [1, "#DDE3EB"]])
      + lin("chess-bb", [[0, "#34486F"], [1, "#152038"]])
      + lin("chess-sheen", [[0, "#FFFFFF", 0.26], [0.55, "#FFFFFF", 0], [1, "#000000", 0.08]])
      + `<radialGradient id="chess-shadow"><stop offset="0" stop-color="#000" stop-opacity=".36"/><stop offset=".55" stop-color="#000" stop-opacity=".16"/><stop offset="1" stop-color="#000" stop-opacity="0"/></radialGradient>`;
    let symbols = "";
    for (const c of ["w", "b"]) for (const t of TYPES) {
      symbols += `<symbol id="classic-${c}${t}" viewBox="0 0 100 100">${classic(c, t)}</symbol>`;
      symbols += `<symbol id="bugs-${c}${t}" viewBox="0 0 100 100">${bugs(c, t)}</symbol>`;
    }
    return `<svg xmlns="http://www.w3.org/2000/svg" width="0" height="0" style="position:absolute" aria-hidden="true" focusable="false"><defs>${grads}${symbols}</defs></svg>`;
  }

  /** The symbol id for a piece letter ("N" white knight, "q" black queen) in a look. */
  const symbol = (theme, p) => `${THEMES.some(x => x.id === theme) ? theme : "classic"}-${p === p.toUpperCase() ? "w" : "b"}${p.toUpperCase()}`;
  /** The piece's name in a look: "Knight", or "Hotfix" among the bugs. */
  const label = (theme, p) => (NAMES[theme] || NAMES.classic)[String(p).toUpperCase()] || "";

  return { THEMES, NAMES, TYPES, TILE, defs, symbol, label };
});
