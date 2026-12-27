// Maskbreaker's fighters and every move they have, as plain numbers. Lengths are in thousandths of a unit (a fighter is
// about 17,000 tall), times in frames, 60 a second. Loaded by index.html (window.MaskFighters) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(); else root.MaskFighters = make(); })(typeof self !== "undefined" ? self : this, function () {
  // How a blow must be blocked: MID either way, HIGH goes over a crouching fighter, LOW only crouching, OVER only standing, GRAB not at all.
  const MID = 0, HIGH = 1, LOW = 2, OVER = 3, GRAB = 4;
  /** One blow of a move: from frame `at` for `len` frames, reaching `r` ahead, between heights y0 and y1. */
  const hit = (at, len, dmg, r, y0, y1, o) => ({ at, len, dmg, r, y0, y1, lv: MID, stun: 16, bstun: 11, push: 260, vx: 0, vy: 0, mask: dmg >> 1, ...o });
  const move = (id, all, hits, o) => ({ id, all, hits: [].concat(hits), go: [], next: {}, ...o });
  const DOWN = { vx: 190, vy: 420 };

  /** The blows everyone has. s: how slow (in frames), d: how hard (percent), r: reach added. */
  function basics(s, d, r) {
    const D = n => Math.round(n * d / 100), g = n => n + r;
    return [
      move("jab", 17 + s, hit(5 + (s >> 1), 3, D(26), g(7200), 11000, 15500, { lv: HIGH, stun: 15, push: 200, mask: 8 }), { next: { P: "cross", H: "heavy", K: "round" } }),
      move("cross", 20 + s, hit(6 + (s >> 1), 3, D(32), g(7600), 10500, 15500, { stun: 17, push: 220, mask: 12 }), { go: [[2, 8, 180]], next: { P: "hook", H: "upper", K: "round" } }),
      move("hook", 30 + s, hit(9 + s, 4, D(56), g(7400), 10000, 16000, { stun: 24, push: 420, mask: 40 }), { go: [[3, 10, 200]], next: { K: "round" } }),
      move("heavy", 32 + s, hit(12 + s, 4, D(72), g(8600), 10500, 16000, { stun: 22, bstun: 15, push: 460, mask: 58 }), { go: [[4, 13, 260]] }),
      move("round", 32 + s, hit(11 + s, 5, D(66), g(9400), 7000, 15000, { stun: 21, bstun: 14, push: 480, mask: 40 }), { go: [[4, 12, 140]] }),
      move("knee", 24 + s, hit(8, 4, D(44), g(5600), 6000, 12000, { stun: 20, push: 180, mask: 14 }), { go: [[2, 10, 260]], next: { P: "hook", H: "upper" } }),
      move("cjab", 17 + s, hit(5, 3, D(22), g(6800), 5000, 9000, { stun: 14, push: 180, mask: 4 }), { crouch: 1, next: { K: "sweep", H: "upper" } }),
      move("upper", 38 + s, hit(8 + (s >> 1), 6, D(96), g(6400), 7000, 21000, { vx: 120, vy: 780, stun: 30, mask: 80, push: 380 }), { crouch: 1 }),
      move("sweep", 31 + s, hit(9 + (s >> 1), 4, D(50), g(9200), 0, 4000, { lv: LOW, vx: 90, vy: 230, mask: 0, push: 300 }), { crouch: 1 }),
      move("over", 34 + s, hit(19 + (s >> 1), 4, D(64), g(7800), 6000, 17500, { lv: OVER, stun: 26, push: 300, mask: 64 }), { go: [[6, 18, 180]] }),
      move("apunch", 40, hit(5, 12, D(48), g(6200), -3000, 10000, { lv: OVER, stun: 20, mask: 26 }), { air: 1, next: { P: "akick", K: "akick", H: "akick" } }),
      move("akick", 40, hit(7, 14, D(60), g(7600), -4000, 8000, { lv: OVER, stun: 22, push: 380, mask: 30 }), { air: 1 }),
      move("throw", 30, hit(5, 3, D(110), g(5200), 3000, 16000, { lv: GRAB, vx: 260, vy: 380, mask: 30, held: 26 })),
    ];
  }
  // Special moves: two taps and a button. bf = back, forward; db = down, back; df = down, forward. all3 = punch and kick together with full power.
  const F = [
    { id: "tamba", takes: 94, name: "Tamba", mask: "Mask of gold", walk: 165, back: 130, bars: [4, 2, 3, 5], maskMax: 460, style: "Heavy fists. Every blow he blocks warms the gold; a hot mask makes his next special burn.", moves: [...basics(2, 112, 200),
      move("sunstrike", 52, hit(17, 5, 104, 9800, 9500, 16500, { stun: 30, bstun: 18, push: 620, mask: 100, vx: 330, vy: 330, burn: 1 }), { name: "Sunstrike", cmd: "bf", btn: "P", go: [[6, 20, 560]], armor: [4, 16] }),
      move("guard", 44, [], { name: "Gilded Guard", cmd: "db", btn: "B", parry: [3, 26] }),
      move("riposte", 34, hit(6, 5, 90, 8600, 6000, 17000, { stun: 30, push: 700, mask: 90, vx: 380, vy: 300, burn: 1 }), { go: [[1, 8, 500]] }),
      move("noonfall", 50, hit(20, 8, 92, 8000, 0, 15000, { lv: OVER, stun: 26, push: 420, mask: 90, vx: 160, vy: -300, burn: 1 }), { name: "Noonfall", cmd: "df", btn: "K", leap: [6, 300, 560] }),
      move("super", 100, [hit(12, 5, 70, 11500, 5000, 18000, { stun: 40, push: 60, mask: 120 }), hit(32, 5, 70, 11500, 5000, 18000, { stun: 40, push: 60, mask: 120 }), hit(56, 6, 150, 13000, 3000, 22000, { stun: 40, push: 700, mask: 240, vx: 460, vy: 560, burn: 1 })], { name: "Second Sun", cmd: "all", go: [[4, 14, 700], [28, 36, 200], [50, 58, 300]], inv: [0, 16] })] },
    { id: "varrok", takes: 84, name: "Varrok", mask: "Mask of iron", walk: 150, back: 115, bars: [5, 1, 4, 5], maskMax: 520, style: "He walks through small blows, drags you in with his chains, and does not let go.", tough: 1, moves: [...basics(3, 122, 500),
      move("chain", 58, [], { name: "Iron Drag", cmd: "bf", btn: "P", shot: { at: 16, kind: "chain" } }),
      move("anvil", 60, hit(24, 6, 86, 16000, 0, 2600, { lv: LOW, stun: 28, push: 200, mask: 20, vx: 40, vy: 420 }), { name: "Anvil", cmd: "db", btn: "K" }),
      move("shackle", 56, hit(9, 4, 150, 6000, 3000, 17000, { lv: GRAB, vx: 200, vy: 560, mask: 130, held: 34 }), { name: "Shackle", cmd: "df", btn: "P", go: [[2, 9, 260]] }),
      move("super", 112, [hit(14, 6, 60, 12500, 2000, 18000, { stun: 46, push: 0, mask: 130 }), hit(40, 6, 90, 12500, 2000, 18000, { stun: 46, push: 0, mask: 160 }), hit(70, 6, 150, 13000, 0, 20000, { stun: 40, push: 500, mask: 260, vx: 300, vy: 620 })], { name: "Foundry", cmd: "all", go: [[4, 16, 640]], inv: [0, 18] })] },
    { id: "ilse", takes: 116, name: "Ilse", mask: "Mask of porcelain", walk: 215, back: 175, bars: [2, 5, 4, 2], maskMax: 300, style: "Quick and thin-masked. When her porcelain breaks she gets faster and hits harder.", mend: 1, moves: [...basics(-1, 88, 700),
      move("shard", 44, [], { name: "Shard", cmd: "bf", btn: "P", shot: { at: 13, kind: "shard" } }),
      move("redstep", 46, hit(12, 7, 82, 9200, 5000, 15500, { stun: 24, push: 340, mask: 70 }), { name: "Red Step", cmd: "df", btn: "K", go: [[5, 18, 900]], inv: [3, 8] }),
      move("lotus", 50, [hit(5, 4, 40, 7000, 5000, 20000, { stun: 24, push: 80, mask: 40, vx: 40, vy: 420 }), hit(14, 6, 56, 7600, 5000, 23000, { stun: 24, push: 300, mask: 50, vx: 190, vy: 480 })], { name: "Glass Lotus", cmd: "db", btn: "H", inv: [0, 7] }),
      move("super", 104, [hit(10, 4, 45, 13000, 3000, 18000, { stun: 40, push: 20, mask: 70 }), hit(24, 4, 45, 13000, 3000, 18000, { stun: 40, push: 20, mask: 70 }), hit(38, 4, 45, 13000, 3000, 18000, { stun: 40, push: 20, mask: 70 }), hit(62, 6, 150, 14000, 2000, 20000, { stun: 40, push: 500, mask: 220, vx: 340, vy: 520 })], { name: "A Thousand Pieces", cmd: "all", go: [[3, 12, 1000]], inv: [0, 14] })] },
    { id: "rusk", takes: 122, name: "Rusk", mask: "Mask of bone", walk: 205, back: 150, bars: [3, 4, 2, 3], maskMax: 360, style: "Always on top of you. His claws leave wounds that keep bleeding.", moves: [...basics(0, 96, 100).map(m => ["heavy", "hook", "over"].includes(m.id) ? { ...m, hits: m.hits.map(h => ({ ...h, bleed: 90 })) } : m),
      move("pounce", 54, hit(12, 14, 84, 7000, 0, 13000, { lv: OVER, stun: 24, push: 260, mask: 60, vx: 180, vy: 260, bleed: 120 }), { name: "Pounce", cmd: "bf", btn: "K", leap: [7, 620, 430] }),
      move("rake", 48, [hit(8, 3, 28, 7600, 6000, 15500, { stun: 20, push: 60, mask: 24 }), hit(16, 3, 28, 7600, 6000, 15500, { stun: 20, push: 60, mask: 24 }), hit(25, 4, 44, 8200, 5000, 15500, { stun: 24, push: 420, mask: 40, bleed: 150 })], { name: "Rake", cmd: "df", btn: "P", go: [[4, 26, 200]] }),
      move("gore", 46, hit(9, 6, 88, 7200, 5000, 20000, { stun: 28, push: 280, mask: 70, vx: 90, vy: 660 }), { name: "Gore", cmd: "db", btn: "H", go: [[4, 12, 360]], inv: [0, 9] }),
      move("super", 108, [hit(10, 5, 50, 11000, 0, 18000, { stun: 44, push: 0, mask: 70 }), hit(24, 4, 40, 11000, 0, 18000, { stun: 44, push: 0, mask: 60 }), hit(36, 4, 40, 11000, 0, 18000, { stun: 44, push: 0, mask: 60 }), hit(48, 4, 40, 11000, 0, 18000, { stun: 44, push: 0, mask: 60 }), hit(72, 6, 120, 12000, 0, 21000, { stun: 40, push: 460, mask: 200, vx: 300, vy: 560, bleed: 240 })], { name: "The Hunt", cmd: "all", go: [[3, 13, 820]], inv: [0, 14] })] },
    { id: "nyra", takes: 94, name: "Nyra", mask: "Mask of obsidian", walk: 200, back: 170, bars: [3, 4, 3, 3], maskMax: 340, style: "She is behind you. Her first blow after a Blackstep goes straight for the mask.", moves: [...basics(-1, 92, 300),
      move("splinter", 44, [], { name: "Splinter", cmd: "bf", btn: "P", shot: { at: 13, kind: "splinter" } }),
      move("blackstep", 32, [], { name: "Blackstep", cmd: "db", btn: "K", tele: 14, inv: [6, 20] }),
      move("nighthook", 48, hit(9, 7, 90, 7000, 5000, 21500, { stun: 28, push: 260, mask: 80, vx: 100, vy: 640 }), { name: "Night Hook", cmd: "df", btn: "H", go: [[4, 14, 420]], inv: [0, 6] }),
      move("super", 106, [hit(12, 4, 55, 13000, 2000, 18000, { stun: 44, push: 0, mask: 100 }), hit(28, 4, 55, 13000, 2000, 18000, { stun: 44, push: 0, mask: 100 }), hit(44, 4, 55, 13000, 2000, 18000, { stun: 44, push: 0, mask: 100 }), hit(70, 6, 130, 14000, 2000, 20000, { stun: 40, push: 480, mask: 220, vx: 320, vy: 540 })], { name: "No Moon", cmd: "all", go: [[4, 14, 860]], inv: [0, 18] })] },
    { id: "hollin", takes: 72, name: "Hollin", mask: "Mask of wood", walk: 170, back: 150, bars: [2, 2, 5, 4], maskMax: 420, style: "Keeps you away with roots and thorns while his mask slowly grows back.", grows: 1, moves: [...basics(1, 96, 600),
      move("root", 56, [], { name: "Rootrise", cmd: "df", btn: "K", shot: { at: 18, kind: "root" } }),
      move("thorn", 48, [], { name: "Thornwall", cmd: "bf", btn: "P", shot: { at: 14, kind: "thorn" } }),
      move("growth", 60, [], { name: "Old Growth", cmd: "db", btn: "B", heal: [24, 90] }),
      move("super", 108, [hit(16, 6, 60, 15000, 0, 17000, { stun: 48, push: 0, mask: 110 }), hit(42, 6, 70, 15000, 0, 17000, { stun: 48, push: 0, mask: 110 }), hit(72, 6, 150, 15500, 0, 22000, { stun: 40, push: 420, mask: 240, vx: 280, vy: 600 })], { name: "The Forest Stands Up", cmd: "all", go: [[4, 14, 520]], inv: [0, 18] })] },
  ];
  // What flies or waits: speed, half width, heights, how long it lasts, the blow it lands.
  const SHOTS = {
    chain: { v: 1150, w: 900, y: 11500, h: 1300, life: 17, tether: 1, hit: hit(0, 1, 60, 0, 0, 0, { stun: 34, bstun: 16, push: 0, mask: 40, pull: 1 }) },
    shard: { v: 720, w: 700, y: 11800, h: 900, life: 80, hit: hit(0, 1, 58, 0, 0, 0, { stun: 20, bstun: 14, push: 300, mask: 56 }) },
    splinter: { v: 560, w: 900, y: 9800, h: 1100, life: 95, hit: hit(0, 1, 62, 0, 0, 0, { stun: 20, bstun: 15, push: 300, mask: 70 }) },
    root: { v: 0, w: 1900, y: 3500, h: 6500, life: 26, wait: 12, seek: 1, hit: hit(0, 1, 74, 0, 0, 0, { lv: LOW, stun: 26, push: 60, mask: 20, vx: 20, vy: 460 }) },
    thorn: { v: 0, w: 1500, y: 5500, h: 6000, life: 200, wait: 16, ahead: 9500, hit: hit(0, 1, 64, 0, 0, 0, { stun: 26, bstun: 16, push: 420, mask: 40 }) },
  }, KINDS = Object.keys(SHOTS);
  for (const f of F) { f.at = {}; f.moves.forEach((m, i) => { m.n = i; f.at[m.id] = i; }); f.specials = f.moves.filter(m => m.name); for (const m of f.moves) for (const k in m.next) m.next[k] = f.at[m.next[k]]; }
  const index = id => Math.max(0, F.findIndex(f => f.id === id));
  return { F, SHOTS, KINDS, MID, HIGH, LOW, OVER, GRAB, DOWN, index };
});
