// The pieces, drawn as SVG symbols (100 × 100) for each look: "classic" (carved pieces) and "bugs" (Jira-style
// issue chips: the king is an Epic, the queen a Story, rooks Tasks, bishops Sub-tasks, knights Hotfixes, pawns
// Bugs). The page puts defs() in once and each piece shows <use href="#<theme>-<w|b><K|Q|R|B|N|P>">, so changing the
// look only changes each piece's href. Loaded by index.html (window.ChessArt) and by the node tests.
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

  // ---------- classic: a plinth, a body, a collar and the piece's own top
  const PLINTH = "M24 86C24 80.5 28 78 34 78H66C72 78 76 80.5 76 86V89.5C76 90.6 75.1 91.5 74 91.5H26C24.9 91.5 24 90.6 24 89.5Z";
  const CLASSIC = {
    P: [["path", "M33 78C35 68 41 62 43 57H57C59 62 65 68 67 78Z"], ["circle", 50, 38, 14], ["rect", 35, 51, 30, 7, 3.5]],
    R: [["path", "M30 44V22H39V29H45.5V22H54.5V29H61V22H70V44Z"], ["path", "M33 78L36 50H64L67 78Z"], ["rect", 31, 44, 38, 7, 2]],
    B: [["circle", 50, 12, 4.5], ["path", "M50 16C61 25 66 34 63 44C61 50 39 50 37 44C34 34 39 25 50 16Z"], ["path", "M34 78C36 69 41 63 43 58H57C59 63 64 69 66 78Z"],
      ["rect", 35, 52, 30, 7, 3.5], ["detail", "M55.5 25.5L45.5 36.5"]],
    N: [["path", "M32 78H68C70.5 66 72 54 70 40C68 26 59 16.5 47 15L45 7.5L39 15C31 19 24 30 20 42C18 48 22 53.5 28 52.5C32 51.5 35 48.5 39 46.5C41.5 45.5 44 47.5 43 51.5C41 59.5 34 66 32 78Z"],
      ["dot", 39.5, 29, 3], ["dot", 25.5, 45.5, 1.8], ["detail", "M61 22C66 30 67.5 44 65 57"]],
    Q: [["path", "M35 48L22 24L35 35L37 16L45 33L50 12L55 33L63 16L65 35L78 24L65 48Z"], ["circle", 22, 22, 4], ["circle", 37, 14, 4], ["circle", 50, 10, 4.5],
      ["circle", 63, 14, 4], ["circle", 78, 22, 4], ["path", "M31 78C35 68 40 61 41 54H59C60 61 65 68 69 78Z"], ["rect", 34, 48, 32, 7, 3.5]],
    K: [["path", "M46.5 5H53.5V11H59.5V18H53.5V27H46.5V18H40.5V11H46.5Z"], ["path", "M35 48C30 38 33 27 50 27C67 27 70 38 65 48Z"],
      ["path", "M31 78C35 68 40 61 41 54H59C60 61 65 68 69 78Z"], ["rect", 34, 48, 32, 7, 3.5], ["detail", "M50 31V44"]],
  };
  const INK = {
    w: { fill: "url(#chess-cw)", line: "#2A2421", detail: "#2A2421" },
    b: { fill: "url(#chess-cb)", line: "#0C0A09", detail: "#D8CFC2" },
  };

  function classic(c, t) {
    const ink = INK[c];
    const shape = ([kind, ...a]) => {
      if (kind === "path") return `<path d="${a[0]}"/>`;
      if (kind === "circle") return `<circle cx="${a[0]}" cy="${a[1]}" r="${a[2]}"/>`;
      if (kind === "rect") return `<rect x="${a[0]}" y="${a[1]}" width="${a[2]}" height="${a[3]}" rx="${a[4]}"/>`;
      if (kind === "dot") return `<circle cx="${a[0]}" cy="${a[1]}" r="${a[2]}" fill="${ink.detail}" stroke="none"/>`;
      if (kind === "detail") return `<path d="${a[0]}" fill="none" stroke="${ink.detail}" stroke-width="3" stroke-linecap="round"/>`;
      return "";
    };
    return `<g fill="${ink.fill}" stroke="${ink.line}" stroke-width="3" stroke-linejoin="round">${CLASSIC[t].map(shape).join("")}<path d="${PLINTH}"/></g>`;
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
    w: { fill: "url(#chess-bw)", line: "#97A0AF", ring: "rgba(9,30,66,.10)" },
    b: { fill: "url(#chess-bb)", line: "#08101F", ring: "rgba(255,255,255,.10)" },
  };

  function bugs(c, t) {
    const chip = CHIP[c];
    const crown = t === "K" ? `<path d="M33 24L37 9L44.5 17L50 5.5L55.5 17L63 9L67 24Z" fill="#FFC400" stroke="#A86B00" stroke-width="2.5" stroke-linejoin="round"/>` : "";
    return `<circle cx="50" cy="55" r="35" fill="${chip.fill}" stroke="${chip.line}" stroke-width="3"/>`
      + `<circle cx="50" cy="55" r="28.5" fill="none" stroke="${chip.ring}" stroke-width="2"/>`
      + `<rect x="31" y="35" width="38" height="38" rx="9" fill="${TILE[t]}"/>${GLYPH[t]}${crown}`;
  }

  /** Every piece of every look as one hidden <svg> of symbols, plus the gradients they use. */
  function defs() {
    const grads = `<linearGradient id="chess-cw" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#FFFFFF"/><stop offset="1" stop-color="#D9CFC1"/></linearGradient>`
      + `<linearGradient id="chess-cb" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#5C544E"/><stop offset="1" stop-color="#1A1614"/></linearGradient>`
      + `<linearGradient id="chess-bw" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#FFFFFF"/><stop offset="1" stop-color="#E2E6EC"/></linearGradient>`
      + `<linearGradient id="chess-bb" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#31446A"/><stop offset="1" stop-color="#16213A"/></linearGradient>`;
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
