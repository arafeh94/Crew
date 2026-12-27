// The opponent when you play alone: looks at the match and holds buttons, like a person would. It sees what you do only after
// a moment (`late`), so easy can be tricked and hard rarely. Loaded by index.html (window.MaskBot) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(require("./fighters.js"), require("./sim.js")); else root.MaskBot = make(root.MaskFighters, root.MaskSim); })(typeof self !== "undefined" ? self : this, function (D, S) {
  const { F, ST, G, PH } = S, LEVELS = { easy: { late: 26, block: .28, act: .06, combo: .15, special: .1, antiair: .15 }, medium: { late: 17, block: .55, act: .14, combo: .55, special: .28, antiair: .45 }, hard: { late: 11, block: .84, act: .24, combo: .9, special: .42, antiair: .8 } };
  /** → think(s): the buttons to hold this frame. */
  function create(me, level, random) {
    const C = LEVELS[level] || LEVELS.medium, rnd = random || Math.random, seen = []; let plan = [], hold = 0, left = 0, guard = 0, told = -1, chained = -1;
    const taps = { bf: ["b", "", "f"], db: ["d", "", "b"], df: ["d", "", "f"] };
    return function think(s) {
      const a = S.at(me), o = S.at(1 - me), get = (b, k) => s[b + F[k]], face = get(a, "face"), key = c => c === "f" ? (face > 0 ? S.R : S.L) : c === "b" ? (face > 0 ? S.L : S.R) : c === "d" ? S.D : c === "u" ? S.U : 0;
      seen.push([get(o, "st"), get(o, "mv"), get(o, "sf"), get(o, "y")]); if (seen.length > C.late) seen.shift(); const [ost, omv] = seen[0];
      if (s[G.phase] !== PH.fight) { plan = []; hold = 0; return 0; }
      const f = S.fighter(s, me), foe = S.fighter(s, 1 - me), gap = Math.abs(get(o, "x") - get(a, "x")), st = get(a, "st"), mine = st <= ST.back, can = n => plan.push(...n);
      const special = m => { if (m.cmd === "all") can([[S.P | S.K, 3], [0, 4]]); else { for (const c of taps[m.cmd]) can([[key(c), c ? 2 : 1]]); can([[S[m.btn], 3], [0, 3]]); } };
      // a blow on its way: hold block, low or standing
      const threat = ost === ST.attack && omv >= 0 && foe.moves[omv].hits.length && gap < foe.moves[omv].hits[0].r + 5000, id = threat ? s[G.frame] - seen[0][2] : -1;
      if (threat && Math.abs(id - told) > 3 && mine) { told = id; if (rnd() < C.block) { const lv = foe.moves[omv].hits[0].lv; guard = foe.moves[omv].all - 4; hold = lv === D.LOW ? S.B | S.D : S.B; plan = []; } }
      if (guard > 0) { guard--; if (!threat && guard > 6) guard = 6; return hold; }
      if (plan.length) { const p = plan[0]; if (--p[1] <= 0) plan.shift(); return p[0]; }
      // a blow of mine landed: carry on
      if (st === ST.attack && get(a, "touch")) { const mv = get(a, "mv"), m = f.moves[mv], tag = mv * 1000 + get(a, "combo"); if (chained !== tag) { chained = tag; if (m.id === "upper" && rnd() < C.combo) can([[S.U, 3], [0, 5], [S.P, 3], [0, 5], [S.K, 3], [0, 3]]); else if (rnd() < C.combo) { const ks = Object.keys(m.next); if (ks.length && rnd() < .75) can([[S[ks[Math.floor(rnd() * ks.length)]], 3], [0, 2]]); else if (!m.name) { const sp = f.specials.filter(x => x.hits.length && x.cmd !== "all"); if (get(a, "power") >= S.POWER) special(f.moves[f.at.super]); else if (sp.length) special(sp[Math.floor(rnd() * sp.length)]); } } } return 0; }
      if (!mine) { chained = -1; return 0; }
      if (seen[0][3] > 5000 && gap < 9500 && rnd() < C.antiair * .2) { can([[S.D | S.H, 4], [0, 8]]); return S.D; }
      if (left > 0 && rnd() > C.act) { left--; return hold; }
      // what next, by distance
      const r = rnd(); left = 5 + Math.floor(rnd() * 15); hold = 0;
      if (gap > 15500) { const far = f.specials.filter(m => m.shot || m.leap); if (r < C.special && far.length) special(far[Math.floor(rnd() * far.length)]); else if (r < .62) hold = key("f"); else if (r < .78) can([[key("f"), 2], [0, 2], [key("f"), 2], [0, 10]]); else if (r < .88) can([[S.U | key("f"), 3], [0, 18], [S.K, 3], [0, 10]]); else hold = key("f"); }
      else if (gap > 9800) { if (r < C.special) special(f.specials[Math.floor(rnd() * (f.specials.length - (get(a, "power") >= S.POWER ? 0 : 1)))]); else if (r < .5) hold = key("f"); else if (r < .62) can([[S.K, 3], [0, 6]]); else if (r < .72) can([[S.U | key("f"), 3], [0, 17], [rnd() < .5 ? S.K : S.P, 3], [0, 10]]); else if (r < .78) hold = key("b"); else can([[key("f"), 2], [0, 2], [key("f"), 2], [0, 5], [S.P, 3], [0, 2]]); }
      else { if (get(a, "power") >= S.POWER && r < C.special) special(f.moves[f.at.super]); else if (r < .34) can([[S.P, 3], [0, 3]]); else if (r < .46) can([[S.D, 2], [S.D | S.K, 3], [0, 6]]); else if (r < .56) can([[S.H, 3], [0, 6]]); else if (r < .64) can([[key("f"), 1], [key("f") | S.H, 3], [0, 6]]); else if (r < .74 && C.act > .05) can([[S.P | S.B, 3], [0, 8]]); else if (r < .82) can([[key("f") | S.K, 3], [0, 4]]); else if (r < .9) hold = key("b"); else special(f.specials[Math.floor(rnd() * (f.specials.length - 1))]); }
      return hold;
    };
  }
  return { create, LEVELS: Object.keys(LEVELS) };
});
