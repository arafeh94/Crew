// Command Room's maps: 64 by 64 tiles, a start in every corner. Made from formulas, so every PC has the same one.
// Loaded by index.html (window.CommandMaps) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.CommandMaps = make();
})(typeof self !== "undefined" ? self : this, function () {
  const N = 64, GROUND = 0, WATER = 1, ROCK = 2, BRIDGE = 3, TREE = 4;
  const STARTS = [[7, 7], [53, 53], [53, 7], [7, 53]]; // the HQ's corner tile; two players start across from each other
  const LIST = [
    { id: "river", name: "River Crossing", about: "Two bridges, ore in every corner", ground: "#6F9250", spots: ["#769A56", "#688A4A", "#7BA05A"], water: "#3E7FA6", shore: "#C8B27C", rock: "#8C8A80" },
    { id: "valley", name: "Dry Valley", about: "Open sand, a ridge with three gaps", ground: "#C9A96B", spots: ["#D1B277", "#BF9E60", "#CDAE72"], water: "#5B8FA8", shore: "#B79457", rock: "#9A7444" },
    { id: "frozen", name: "Frozen Pass", about: "An icy lake in the middle, narrow ways round", ground: "#D3DEE5", spots: ["#DCE6EC", "#C8D5DE", "#E3EBF0"], water: "#8FB4CC", shore: "#B4CAD8", rock: "#8D9BA6" },
  ];
  const byId = id => LIST.find(m => m.id === id) || null;

  function random(seed) { let s = seed >>> 0; return () => { s = (s + 0x6D2B79F5) >>> 0; let t = Math.imul(s ^ s >>> 15, s | 1); t ^= t + Math.imul(t ^ t >>> 7, t | 61); return ((t ^ t >>> 14) >>> 0) / 4294967296; }; }

  /** {land: Uint8Array, ore: Uint16Array}, both N × N, row by row. */
  function build(id) {
    const land = new Uint8Array(N * N), ore = new Uint16Array(N * N), rand = random(id.length * 977 + id.charCodeAt(0)), at = (x, y) => y * N + x;
    const each = f => { for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) f(x, y); };
    if (id === "river") each((x, y) => { const d = x - (30 + 3 * Math.sin(y / 7)); if (d >= 0 && d <= 4) land[at(x, y)] = (y >= 16 && y <= 19) || (y >= 44 && y <= 47) ? BRIDGE : WATER; });
    if (id === "valley") each((x, y) => { const d = Math.abs(y - (31.5 + 4 * Math.sin(x / 9))), gap = (x > 9 && x < 16) || (x > 28 && x < 35) || (x > 47 && x < 54); if (d < 1.6 && !gap) land[at(x, y)] = ROCK; });
    if (id === "frozen") each((x, y) => { const dx = (x - 31.5) / 13, dy = (y - 31.5) / 11, a = dx * dx + dy * dy; if (a < 1) land[at(x, y)] = WATER; const e = Math.abs(x - 31.5), f = Math.abs(y - 31.5); if ((e < 2 && f > 20 && f < 26) || (f < 2 && e > 21 && e < 26)) land[at(x, y)] = ROCK; });
    const patch = (cx, cy, r, rich) => each((x, y) => { const d = (x - cx) ** 2 + (y - cy) ** 2; if (d <= r * r + rand() * 3 - 1.5 && land[at(x, y)] === GROUND) ore[at(x, y)] = Math.round(rich * (0.7 + rand() * 0.6)); });
    for (const [sx, sy] of STARTS) { const ix = sx < N / 2 ? 1 : -1, iy = sy < N / 2 ? 1 : -1, cx = sx + 2, cy = sy + 2; patch(cx - ix * 1, cy + iy * 12, 3.2, 700); patch(cx + ix * 14, cy - iy * 3, 2.4, 700); }
    if (id === "river") { patch(22, 31, 3, 1000); patch(42, 31, 3, 1000); } else if (id === "valley") { patch(31, 18, 3, 1000); patch(31, 45, 3, 1000); } else { patch(12, 31, 2.6, 1000); patch(51, 31, 2.6, 1000); }
    // Trees stand in small groups, away from the starts, the ore and the ways through.
    for (let i = 0; i < 46; i++) {
      const cx = 1 + Math.floor(rand() * (N - 2)), cy = 1 + Math.floor(rand() * (N - 2));
      for (let j = 0; j < 4; j++) { const x = cx + Math.floor(rand() * 3) - 1, y = cy + Math.floor(rand() * 3) - 1; if (x < 0 || y < 0 || x >= N || y >= N || land[at(x, y)] || !free(x, y)) continue; land[at(x, y)] = TREE; }
    }
    function free(x, y) {
      for (const [sx, sy] of STARTS) if (Math.abs(x - sx - 2) < 11 && Math.abs(y - sy - 2) < 11) return false;
      for (let b = -2; b <= 2; b++) for (let a = -2; a <= 2; a++) { const X = x + a, Y = y + b; if (X >= 0 && Y >= 0 && X < N && Y < N && (ore[at(X, Y)] || (land[at(X, Y)] && land[at(X, Y)] !== TREE))) return false; }
      return id !== "valley" || Math.abs(y - 31.5) > 9;
    }
    return { land, ore };
  }
  return { N, GROUND, WATER, ROCK, BRIDGE, TREE, STARTS, LIST, byId, build, random };
});
