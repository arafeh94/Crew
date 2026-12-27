// Maskbreaker's match, one frame at a time, 60 a second. The whole match is one list of whole numbers: two PCs that feed it
// the same buttons get the same fight, and a copy of the list is enough to go back in time (match.js does, when the
// other player's buttons arrive late). So no clock, no Math.random and no fractions here.
// Loaded by index.html (window.MaskSim, after fighters.js) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(require("./fighters.js")); else root.MaskSim = make(root.MaskFighters); })(typeof self !== "undefined" ? self : this, function (D) {
  const L = 1, R = 2, U = 4, DN = 8, P = 16, H = 32, K = 64, B = 128, BTN = P | H | K | B;
  const HP = 1000, POWER = 1000, WALL = 30000, FAR = 33000, HALF = 2500, GRAV = 34, CLOCK = 60 * 60, TAP = 22;
  // the match: G; each fighter: F + i * FS; what flies: S + i * SS
  const G = { frame: 0, phase: 1, pf: 2, clock: 3, round: 4, stop: 5, won: 6, need: 7, star: 8, starFor: 9, slow: 10 }, F0 = 12, FS = 52, SHOTS = 6, SS = 10, S0 = F0 + 2 * FS, SIZE = S0 + SHOTS * SS;
  const F = ["ch", "x", "y", "vx", "vy", "face", "hp", "mask", "power", "st", "sf", "mv", "hit", "stun", "wins", "broken", "combo", "cdmg", "inp", "was", "t0", "t1", "t2", "a0", "a1", "a2", "btn", "bage", "heat", "bleed", "juggle", "touch", "inv", "held", "lost", "grow", "landed", "cd", "pull", "turned", "lastdir", "first", "taken", "blocks", "best", "supers", "lit"].reduce((o, k, i) => (o[k] = i, o), {});
  const ST = ["stand", "crouch", "fwd", "back", "squat", "air", "attack", "block", "hurt", "fall", "down", "up", "thrown", "dash", "hop", "reel", "win", "lose"].reduce((o, k, i) => (o[k] = i, o), {}), PH = { intro: 0, fight: 1, ko: 2, over: 3 };
  const free = st => st <= ST.back, INTRO = 110, KO = 170;
  const at = i => F0 + i * FS, get = (s, i, k) => s[at(i) + F[k]], fighter = (s, i) => D.F[s[at(i)]];

  /** o: {a, b: fighter numbers, need: rounds to win} */
  function create(o) { const s = new Int32Array(SIZE); s[G.need] = o.need || 2; s[G.won] = -1; [o.a, o.b].forEach((ch, i) => { s[at(i)] = Math.max(0, Math.min(D.F.length - 1, ch | 0)); }); fresh(s); return s; }
  function fresh(s) {
    s[G.phase] = PH.intro; s[G.pf] = 0; s[G.clock] = CLOCK; s[G.stop] = 0; s[G.star] = -1; s[G.starFor] = 0; s[G.won] = -1; s[G.round]++;
    for (let i = 0; i < 2; i++) { const a = at(i), keep = [s[a], s[a + F.wins], s[a + F.power], s[a + F.best], s[a + F.supers], s[a + F.inp]]; s.fill(0, a, a + FS); [s[a], s[a + F.wins], s[a + F.power], s[a + F.best], s[a + F.supers], s[a + F.inp]] = keep; s[a + F.x] = i ? 6000 : -6000; s[a + F.face] = i ? -1 : 1; s[a + F.hp] = s[a + F.lost] = HP; s[a + F.mask] = D.F[s[a]].maskMax; s[a + F.mv] = -1; }
    s.fill(0, S0);
  }
  const say = (ev, s, k, who, o) => { if (ev) ev.push({ k, who, f: s[G.frame], ...o }); };
  const go = (s, a, st) => { s[a + F.st] = st; s[a + F.sf] = 0; if (st !== ST.attack) s[a + F.mv] = -1; };

  // ---------- buttons
  function listen(s, i, inp) {
    const a = at(i), was = s[a + F.inp]; s[a + F.was] = was; s[a + F.inp] = inp; const down = inp & ~was, f = s[a + F.face];
    const still = s[G.stop] > 0 || s[G.starFor] > 0; if (!still) for (const k of ["a0", "a1", "a2"]) if (s[a + F[k]] < 999) s[a + F[k]]++;   // what is pressed while a blow holds the picture still counts after it
    const d = down & DN ? 3 : down & (f > 0 ? R : L) ? 1 : down & (f > 0 ? L : R) ? 2 : down & U ? 4 : 0;   // the last three taps: 1 ahead, 2 back, 3 down, 4 up
    if (d) { s[a + F.t2] = s[a + F.t1]; s[a + F.a2] = s[a + F.a1]; s[a + F.t1] = s[a + F.t0]; s[a + F.a1] = s[a + F.a0]; s[a + F.t0] = d; s[a + F.a0] = 0; }
    if (down & BTN) { s[a + F.btn] = (s[a + F.bage] < 4 ? s[a + F.btn] : 0) | down & BTN; s[a + F.bage] = 0; } else if (!still && s[a + F.bage] < 99) s[a + F.bage]++;
  }
  const CMD = { bf: [2, 1], db: [3, 2], df: [3, 1] }, BIT = { P, H, K, B };
  const tapped = (s, a, c) => s[a + F.t1] === c[0] && s[a + F.t0] === c[1] && s[a + F.a0] < TAP && s[a + F.a1] < TAP * 2;
  /** The special the last taps and buttons ask for, or -1. */
  function special(s, i) {
    const a = at(i), f = fighter(s, i), b = s[a + F.btn]; if (s[a + F.bage] > 9) return -1;
    if ((b & (P | K)) === (P | K) && s[a + F.power] >= POWER) return f.at.super;
    for (const m of f.specials) if (m.cmd !== "all" && b & BIT[m.btn] && tapped(s, a, CMD[m.cmd])) return m.n;
    return -1;
  }
  function start(s, i, n, ev) {
    const a = at(i), m = fighter(s, i).moves[n]; go(s, a, ST.attack); s[a + F.mv] = n; s[a + F.hit] = 0; s[a + F.touch] = 0; s[a + F.btn] = 0; s[a + F.bage] = 99;
    if (m.name) s[a + F.t0] = 0;
    if (m.cmd === "all") { s[a + F.power] = 0; s[a + F.supers]++; s[G.star] = i; s[G.starFor] = 46; say(ev, s, "super", i); } else say(ev, s, "move", i, { n });
  }
  /** Which blow a button gives, standing, crouching or in the air. */
  function normal(s, i, air) {
    const a = at(i), f = fighter(s, i), b = s[a + F.btn], inp = s[a + F.inp], ahead = inp & (s[a + F.face] > 0 ? R : L), low = inp & DN, near = Math.abs(s[at(1 - i) + F.x] - s[a + F.x]) < 6500; if (s[a + F.bage] > 9 || !(b & (P | H | K))) return -1;
    if (air) return b & K ? f.at.akick : f.at.apunch;
    if ((b & (P | B)) === (P | B)) return f.at.throw;
    if (low) return b & H ? f.at.upper : b & K ? f.at.sweep : f.at.cjab;
    return b & H ? (ahead ? f.at.over : f.at.heavy) : b & K ? (ahead && near ? f.at.knee : f.at.round) : f.at.jab;
  }

  /** Speeds up or slows down towards v, so nobody starts or stops from one frame to the next. */
  const glide = (s, a, v, step) => { const d = v - s[a + F.vx]; s[a + F.vx] += Math.max(-step, Math.min(step, d)); };
  // ---------- one fighter's frame
  function think(s, i, ev) {
    const a = at(i), f = fighter(s, i), o = at(1 - i), st = s[a + F.st], inp = s[a + F.inp], fwd = s[a + F.face] > 0 ? R : L, bck = fwd === R ? L : R, sf = ++s[a + F.sf], quick = f.mend && s[a + F.broken] ? 118 : 100;
    if (s[a + F.inv] > 0) s[a + F.inv]--; if (s[a + F.cd] > 0) s[a + F.cd]--;
    if (free(st)) {
      const side = s[o + F.x] - s[a + F.x]; if (side && Math.sign(side) !== s[a + F.face]) { s[a + F.face] = Math.sign(side); s[a + F.turned] = 8; }
      if (s[a + F.turned] > 0) s[a + F.turned]--;
      const ran = s[a + F.vx]; glide(s, a, 0, 75); if (s[G.phase] !== PH.fight) return go2(s, a, ST.stand);
      const sp = special(s, i); if (sp >= 0) return start(s, i, sp, ev); const n = normal(s, i, false); if (n >= 0) return start(s, i, n, ev);
      if (inp & B) return go2(s, a, inp & DN ? ST.crouch : ST.stand);
      if (inp & U) { go(s, a, ST.squat); s[a + F.lastdir] = inp & fwd ? 1 : inp & bck ? -1 : 0; return; }
      if (inp & DN) return go2(s, a, ST.crouch);
      if (s[a + F.t0] && s[a + F.t0] === s[a + F.t1] && s[a + F.a0] < 2 && s[a + F.a1] < 14 && s[a + F.t0] < 3) { const ahead = s[a + F.t0] === 1; s[a + F.t0] = 0; go(s, a, ahead ? ST.dash : ST.hop); say(ev, s, "dash", i); return; }
      if (inp & fwd) { go2(s, a, ST.fwd); s[a + F.vx] = ran; glide(s, a, Math.trunc(s[a + F.face] * f.walk * quick * 11 / 500), 85); return; }
      if (inp & bck) { go2(s, a, ST.back); s[a + F.vx] = ran; glide(s, a, Math.trunc(-s[a + F.face] * f.back * quick * 23 / 1000), 85); return; }
      return go2(s, a, ST.stand);
    }
    if (st === ST.squat) { s[a + F.vx] = 0; if (sf >= 4) { go(s, a, ST.air); s[a + F.vy] = 850; s[a + F.vx] = s[a + F.lastdir] * s[a + F.face] * 400; say(ev, s, "jump", i); } return; }
    if (st === ST.air) { const n = normal(s, i, true); if (n >= 0 && s[a + F.sf] > 3) { const vx = s[a + F.vx]; start(s, i, n, ev); s[a + F.vx] = vx; } return; }
    if (st === ST.dash || st === ST.hop) {
      const k = st === ST.dash; s[a + F.vx] = s[a + F.face] * (k ? 1 : -1) * Math.trunc((k ? 1400 : 1150) * (sf < 9 ? 100 : Math.max(18, 100 - (sf - 8) * 14)) / 100 * quick / 100); if (sf < 5 && !k) s[a + F.inv] = Math.max(s[a + F.inv], 1);
      if (k && sf > 4) { const sp = special(s, i), n = sp >= 0 ? sp : normal(s, i, false); if (n >= 0) return start(s, i, n, ev); } if (sf >= (k ? 15 : 19)) go(s, a, ST.stand); return;
    }
    if (st === ST.attack) return attack(s, i, ev);
    if (st === ST.block || st === ST.hurt || st === ST.reel) { s[a + F.vx] = Math.trunc(s[a + F.vx] * 86 / 100); if (s[a + F.pull] > 0) { s[a + F.pull]--; const gap = Math.abs(s[o + F.x] - s[a + F.x]); s[a + F.vx] = gap > 6200 ? s[a + F.face] * 1100 : 0; } if (--s[a + F.stun] <= 0) { s[a + F.stun] = 0; s[a + F.pull] = 0; if (st !== ST.block) s[a + F.combo] = s[a + F.cdmg] = 0; go(s, a, s[a + F.inp] & DN ? ST.crouch : ST.stand); } return; }
    if (st === ST.fall) return;
    if (st === ST.down) { s[a + F.vx] = Math.trunc(s[a + F.vx] * 80 / 100); if (sf > 26 && s[a + F.hp] > 0) { go(s, a, ST.up); s[a + F.inv] = 30; } return; }
    if (st === ST.up) { s[a + F.vx] = 0; s[a + F.combo] = s[a + F.cdmg] = 0; if (sf >= 20) { go(s, a, ST.stand); s[a + F.inv] = 8; } return; }
    if (st === ST.thrown) {
      s[a + F.vx] = s[a + F.vy] = 0; const by = fighter(s, 1 - i), h = by.moves[s[a + F.held]].hits[0], ox = s[o + F.x] + s[o + F.face] * 3600; s[a + F.x] += Math.trunc((ox - s[a + F.x]) / 3); s[a + F.y] = sf > 8 ? Math.min(4200, (sf - 8) * 320) : 0;
      if (sf >= h.held) { hurt(s, i, h, h.dmg, ev); launch(s, a, h.vx * s[o + F.face], h.vy); say(ev, s, "slam", i); }
    }
  }
  /** Stays in a state, or enters it. */
  function go2(s, a, st) { if (s[a + F.st] !== st) go(s, a, st); }
  function attack(s, i, ev) {
    const a = at(i), f = fighter(s, i), m = f.moves[s[a + F.mv]], sf = s[a + F.sf], face = s[a + F.face], o = at(1 - i);
    if (!m.air) { let want = 0; for (const [p, q, v] of m.go) if (sf >= p && sf < q && Math.abs(s[o + F.x] - s[a + F.x]) >= 5300) want = face * v; glide(s, a, want, 70); }
    if (m.inv && sf >= m.inv[0] && sf < m.inv[1]) s[a + F.inv] = Math.max(s[a + F.inv], 1);
    if (m.leap && sf === m.leap[0]) { s[a + F.vy] = m.leap[2]; s[a + F.y] = 1; } if (m.leap && s[a + F.y] > 0) s[a + F.vx] = face * m.leap[1];
    if (m.tele && sf === m.tele) { const side = s[o + F.face], x = s[o + F.x] - Math.sign(s[o + F.x] - s[a + F.x] || side) * -5600; say(ev, s, "vanish", i, { x: s[a + F.x] }); s[a + F.x] = Math.max(-WALL, Math.min(WALL, x)); if (Math.abs(s[a + F.x] - s[o + F.x]) < 4800) s[a + F.x] = s[o + F.x] + Math.sign(s[a + F.x] - s[o + F.x] || 1) * -5600; s[a + F.face] = Math.sign(s[o + F.x] - s[a + F.x]) || 1; s[a + F.first] = 90; say(ev, s, "appear", i); }
    if (m.heal && sf === m.heal[0] && !s[a + F.broken]) { s[a + F.mask] = Math.min(f.maskMax, s[a + F.mask] + m.heal[1]); say(ev, s, "heal", i); }
    if (m.shot && sf === m.shot.at) shoot(s, i, m.shot.kind, ev);
    // a blow that landed can go straight into the next one, or into a special; after the uppercut, up jumps after them
    if (s[a + F.touch] && s[G.phase] === PH.fight) {
      if (m.id === "upper" && s[a + F.inp] & U && s[o + F.st] === ST.fall) { go(s, a, ST.air); s[a + F.y] = 1; s[a + F.vy] = 780; s[a + F.vx] = face * 230; say(ev, s, "jump", i); return; }
      if (m.air && s[a + F.bage] < 14) for (const k of ["H", "K", "P"]) if (m.next[k] != null && s[a + F.btn] & BIT[k]) { const vx = s[a + F.vx]; start(s, i, m.next[k], ev); s[a + F.vx] = vx; s[a + F.vy] = Math.max(s[a + F.vy], 160); return; }
    }
    if (s[a + F.touch] && !m.name && !m.air && s[G.phase] === PH.fight) { const sp = special(s, i); if (sp >= 0) return start(s, i, sp, ev); if (s[a + F.bage] < 14) for (const k of ["H", "K", "P"]) if (m.next[k] != null && s[a + F.btn] & BIT[k]) return start(s, i, m.next[k], ev); }
    if (m.air ? false : sf >= m.all && s[a + F.y] <= 0) go(s, a, m.crouch && s[a + F.inp] & DN ? ST.crouch : ST.stand);
  }

  // ---------- blows
  const height = (s, a) => { const st = s[a + F.st], mv = s[a + F.mv]; return st === ST.crouch || st === ST.block && s[a + F.landed] || st === ST.attack && D.F[s[a]].moves[mv].crouch ? 10500 : st === ST.down ? 2500 : st === ST.fall ? 7000 : 16000; };
  const launch = (s, a, vx, vy) => { go(s, a, ST.fall); s[a + F.vx] = vx; s[a + F.vy] = Math.max(vy, -400); s[a + F.y] = Math.max(1, s[a + F.y]); };
  function hurt(s, i, h, dmg, ev, by = 1 - i) {
    const a = at(i), b = at(by), f = fighter(s, i), n = s[a + F.combo], att = fighter(s, by); let d = Math.trunc(dmg * Math.max(35, 100 - Math.max(0, n - 1) * 9) / 100); d = Math.trunc(d * f.takes / 100);
    if (s[a + F.broken]) d = Math.trunc(d * 122 / 100); if (att.mend && s[b + F.broken]) d = Math.trunc(d * 118 / 100); if (h.burn && s[b + F.heat] >= 3) { d = Math.trunc(d * 135 / 100); s[b + F.heat] = 0; s[a + F.lit] = 60; say(ev, s, "burn", i); }
    s[a + F.combo]++; s[a + F.cdmg] += d; s[a + F.hp] = Math.max(0, s[a + F.hp] - d); s[a + F.power] = Math.min(POWER, s[a + F.power] + (d >> 1)); s[b + F.power] = Math.min(POWER, s[b + F.power] + (s[b + F.mv] === att.at.super ? 0 : d - (d >> 2))); if (s[a + F.cdmg] > s[b + F.best]) s[b + F.best] = s[a + F.cdmg]; if (h.bleed) s[a + F.bleed] = Math.max(s[a + F.bleed], h.bleed);
    chip(s, i, s[b + F.first] > 0 ? h.mask * 3 : h.mask, ev); s[b + F.first] = 0; return d;
  }
  function chip(s, i, n, ev) { const a = at(i); if (s[a + F.broken] || n <= 0) return; s[a + F.mask] -= n; if (s[a + F.mask] <= 0) { s[a + F.mask] = 0; s[a + F.broken] = 1; s[G.stop] = Math.max(s[G.stop], 10); s[G.slow] = 44; say(ev, s, "break", i); } }
  /** A blow reaches fighter i. x, y: where. Returns what became of it: hit, block, parry, soak or miss. */
  function land(s, i, h, x, y, ev, shot) {
    const a = at(i), b = at(1 - i), f = fighter(s, i), st = s[a + F.st], sf = s[a + F.sf], inp = s[a + F.inp], m = st === ST.attack ? f.moves[s[a + F.mv]] : null, dir = shot || s[b + F.face], air = s[a + F.y] > 0;
    if (s[a + F.inv] > 0 || st === ST.thrown || st === ST.up || (st === ST.down && h.lv !== D.LOW)) return "miss"; if (st === ST.down) return "miss";
    if (h.lv === D.GRAB) { if (air || st === ST.hurt || st === ST.block || st === ST.reel || st === ST.squat) return "miss"; go(s, a, ST.thrown); s[a + F.held] = s[b + F.mv]; s[a + F.combo] = 0; say(ev, s, "grab", i, { x, y }); return "hit"; }
    if (m && m.parry && sf >= m.parry[0] && sf < m.parry[1]) { s[a + F.heat] = Math.min(3, s[a + F.heat] + 2); s[a + F.inv] = 12; say(ev, s, "parry", i, { x, y }); s[G.stop] = 12; start(s, i, f.at.riposte, null); return "parry"; }
    const low = inp & DN, holds = inp & B && (free(st) || st === ST.block) && !air, right = h.lv === D.LOW ? low : h.lv === D.OVER ? !low : true;
    if (holds && right) {
      go(s, a, ST.block); s[a + F.stun] = h.bstun; s[a + F.landed] = low ? 1 : 0; s[a + F.vx] = dir * Math.trunc(h.push * 8 / 10); s[a + F.hp] = Math.max(1, s[a + F.hp] - (h.dmg >> 4)); s[a + F.power] = Math.min(POWER, s[a + F.power] + 12); s[a + F.blocks]++; if (f.id === "tamba" && s[a + F.heat] < 3) s[a + F.heat]++;
      chip(s, i, h.mask * 2 / 5 | 0, ev); s[G.stop] = Math.max(s[G.stop], 2); say(ev, s, "block", i, { x, y, d: h.dmg }); return "block";
    }
    const armoured = m && m.armor && sf >= m.armor[0] && sf < m.armor[1] || f.tough && !s[a + F.broken] && m && h.dmg < 40 && !air;
    if (armoured && !h.pull) { const d = h.dmg >> 1; s[a + F.hp] = Math.max(1, s[a + F.hp] - d); chip(s, i, h.mask, ev); s[G.stop] = Math.max(s[G.stop], 6); say(ev, s, "soak", i, { x, y, d }); return "soak"; }
    if (st === ST.fall && ++s[a + F.juggle] > 5) return "miss";
    const had = s[a + F.broken], d = hurt(s, i, h, h.dmg, ev); s[G.stop] = Math.max(s[G.stop], h.dmg >= 90 ? 8 : h.dmg >= 60 ? 6 : 3); s[a + F.taken]++;
    say(ev, s, "hit", i, { x, y, d: h.dmg, n: s[a + F.combo], hard: h.dmg >= 60 || !!h.vy });
    if (h.vy || air || s[a + F.hp] <= 0) launch(s, a, dir * (h.vx || (air ? 140 : 180)), h.vy || (air ? 300 : 340));
    else { go(s, a, s[a + F.broken] && !had ? ST.reel : ST.hurt); s[a + F.stun] = h.stun + (s[a + F.broken] && !had ? 30 : 0); s[a + F.vx] = dir * h.push; s[a + F.landed] = y > 10500 ? 0 : 1; if (h.pull) s[a + F.pull] = 26; }
    if (s[a + F.x] * dir >= WALL - 200 && !shot && !s[b + F.y]) s[b + F.x] -= dir * Math.trunc(h.push * 2);   // at the wall, the one who hits is pushed off instead
    return "hit";
  }
  function strike(s, ev) {
    const found = [];
    for (let i = 0; i < 2; i++) {
      const a = at(i); if (s[a + F.st] !== ST.attack) continue; const o = at(1 - i), m = fighter(s, i).moves[s[a + F.mv]], sf = s[a + F.sf], face = s[a + F.face];
      m.hits.forEach((h, k) => { if (sf < h.at || sf >= h.at + h.len || s[a + F.hit] >> k & 1) return; const gap = (s[o + F.x] - s[a + F.x]) * face; if (gap > h.r + HALF || gap < -HALF) return; const y0 = s[a + F.y] + h.y0, y1 = s[a + F.y] + h.y1, t = s[o + F.y] + height(s, o); if (y1 < s[o + F.y] || y0 > t) return; found.push([i, k, h, s[a + F.x] + face * Math.min(h.r, Math.max(1500, gap - 1200)), Math.max(s[o + F.y] + 1500, Math.min(t - 1500, (y0 + y1) >> 1))]); });
    }
    // two grabs at once break apart; a grab loses to a plain blow on the same frame
    if (found.length > 1 && found.every(q => q[2].lv === D.GRAB)) { for (let i = 0; i < 2; i++) { const a = at(i); go(s, a, ST.hurt); s[a + F.stun] = 16; s[a + F.vx] = -s[a + F.face] * 500; } say(ev, s, "tech", -1, { x: found[0][3], y: found[0][4] }); return; }
    found.sort((p, q) => (p[2].lv === D.GRAB) - (q[2].lv === D.GRAB));
    for (const [i, k, h, x, y] of found) { const a = at(i); if (h.lv === D.GRAB && s[a + F.st] !== ST.attack) continue; s[a + F.hit] |= 1 << k; const r = land(s, 1 - i, h, x, y, ev); if (r === "hit" || r === "block") s[a + F.touch] = 1; if (r === "block" && !s[a + F.y]) s[a + F.vx] = -s[a + F.face] * 120; if (r === "parry") { go(s, a, ST.hurt); s[a + F.stun] = 34; s[a + F.vx] = -s[a + F.face] * 100; } }
  }

  // ---------- what flies
  function shoot(s, i, kind, ev) {
    const a = at(i), k = D.KINDS.indexOf(kind), p = D.SHOTS[kind]; for (let n = 0; n < SHOTS; n++) if (s[S0 + n * SS] === i + 1 && s[S0 + n * SS + 1] === k) { if (kind !== "thorn") return; s[S0 + n * SS] = 0; }
    for (let n = 0; n < SHOTS; n++) { const q = S0 + n * SS; if (s[q]) continue; s[q] = i + 1; s[q + 1] = k; s[q + 2] = p.seek ? s[at(1 - i) + F.x] : s[a + F.x] + s[a + F.face] * (p.ahead || 3200); s[q + 2] = Math.max(-WALL, Math.min(WALL, s[q + 2])); s[q + 3] = p.y; s[q + 4] = s[a + F.face]; s[q + 5] = p.life; s[q + 6] = 0; s[q + 7] = p.wait || 0; say(ev, s, "shot", i, { kind }); return; }
  }
  function fly(s, ev) {
    for (let n = 0; n < SHOTS; n++) {
      const q = S0 + n * SS; if (!s[q]) continue; const i = s[q] - 1, k = D.KINDS[s[q + 1]], p = D.SHOTS[k], o = at(1 - i); s[q + 6]++; if (s[q + 7] > 0) { s[q + 7]--; continue; }
      s[q + 2] += p.v * s[q + 4]; if (--s[q + 5] <= 0 || Math.abs(s[q + 2]) > WALL + 6000) { s[q] = 0; continue; }
      if (p.tether && (s[at(i) + F.st] !== ST.attack)) { s[q] = 0; continue; }
      let gone = false; for (let j = 0; j < SHOTS && !gone; j++) { const r = S0 + j * SS; if (s[r] && s[r] !== s[q] && !s[r + 7] && p.v && D.SHOTS[D.KINDS[s[r + 1]]].v && Math.abs(s[r + 2] - s[q + 2]) < 1800) { say(ev, s, "clash", i, { x: s[q + 2], y: p.y }); s[r] = 0; gone = true; } } if (gone) { s[q] = 0; continue; }
      if (Math.abs(s[o + F.x] - s[q + 2]) < p.w + HALF && p.y + p.h > s[o + F.y] && p.y - p.h < s[o + F.y] + height(s, o)) { const r = land(s, 1 - i, p.hit, s[q + 2], p.seek || p.ahead ? 6000 : p.y, ev, s[q + 4]); if (r !== "miss") s[q] = 0; }
    }
  }

  // ---------- the ground, the walls, each other
  function settle(s, ev) {
    for (let i = 0; i < 2; i++) {
      const a = at(i); s[a + F.x] += s[a + F.vx];
      if (s[a + F.y] > 0 || s[a + F.vy] > 0) { s[a + F.y] += s[a + F.vy]; s[a + F.vy] -= GRAV;
        if (s[a + F.y] <= 0) { s[a + F.y] = 0; s[a + F.vy] = 0; const st = s[a + F.st]; if (st === ST.fall) { go(s, a, ST.down); s[a + F.juggle] = 0; say(ev, s, "thud", i); } else if (st === ST.air || st === ST.attack && fighter(s, i).moves[s[a + F.mv]].air) { go(s, a, ST.stand); s[a + F.vx] = 0; say(ev, s, "land", i); } else if (st === ST.attack) { s[a + F.vx] = 0; say(ev, s, "land", i); } } }
      if (s[a + F.x] < -WALL) s[a + F.x] = -WALL; if (s[a + F.x] > WALL) s[a + F.x] = WALL;
    }
    const a = at(0), b = at(1), far = Math.abs(s[a + F.y] - s[b + F.y]), gap = s[b + F.x] - s[a + F.x], over = HALF * 2 - Math.abs(gap), lying = x => s[x + F.st] === ST.down || s[x + F.st] === ST.thrown || s[x + F.st] === ST.fall;
    if (over > 0 && far < 9000 && !lying(a) && !lying(b)) { const d = gap < 0 || gap === 0 && s[a + F.face] < 0 ? -1 : 1, p = (over + 1) >> 1; s[a + F.x] -= d * p; s[b + F.x] += d * p; for (const [x, y] of [[a, b], [b, a]]) if (Math.abs(s[x + F.x]) > WALL) { const e = s[x + F.x] - Math.sign(s[x + F.x]) * WALL; s[x + F.x] -= e; s[y + F.x] -= e; } }
    const wide = Math.abs(s[b + F.x] - s[a + F.x]) - FAR; if (wide > 0) for (const x of [a, b]) { const d = Math.sign(s[x + F.x] - s[(x === a ? b : a) + F.x]); if (s[x + F.vx] * d > 0) s[x + F.x] -= d * Math.min(wide, Math.abs(s[x + F.vx])); }
  }
  function slowly(s, ev) {   // what works on a fighter over time
    for (let i = 0; i < 2; i++) { const a = at(i), f = fighter(s, i); if (s[a + F.first] > 0) s[a + F.first]--; if (s[a + F.lit] > 0) s[a + F.lit]--;
      if (s[a + F.bleed] > 0) { s[a + F.bleed]--; if (s[a + F.bleed] % 6 === 0 && s[a + F.hp] > 1) { s[a + F.hp]--; if (s[a + F.bleed] % 30 === 0) say(ev, s, "bleed", i); } }
      if (f.grows && !s[a + F.broken] && s[G.frame] % 8 === 0 && s[a + F.mask] < f.maskMax) s[a + F.mask]++;
      if (!(s[a + F.st] === ST.hurt || s[a + F.st] === ST.fall || s[a + F.st] === ST.thrown || s[a + F.st] === ST.reel) && s[a + F.lost] > s[a + F.hp]) s[a + F.lost] = Math.max(s[a + F.hp], s[a + F.lost] - 9); }
  }
  /** One frame. a, b: the buttons held. ev: a list that gets what happened, for sparks and sound. */
  function tick(s, ia, ib, ev) {
    s[G.frame]++; if (s[G.phase] === PH.over) return s; listen(s, 0, ia); listen(s, 1, ib);
    if (s[G.starFor] > 0) { s[G.starFor]--; return s; } s[G.star] = -1; if (s[G.stop] > 0) { s[G.stop]--; return s; } if (s[G.slow] > 0) s[G.slow]--;
    s[G.pf]++; const ph = s[G.phase]; think(s, 0, ev); think(s, 1, ev); strike(s, ev); fly(s, ev); settle(s, ev); slowly(s, ev);
    if (ph === PH.intro) { if (s[G.pf] === 1) say(ev, s, "round", -1, { n: s[G.round] }); if (s[G.pf] >= INTRO) { s[G.phase] = PH.fight; s[G.pf] = 0; say(ev, s, "fight", -1); } return s; }
    if (ph === PH.fight) {
      const h0 = get(s, 0, "hp"), h1 = get(s, 1, "hp"), out = --s[G.clock] <= 0; if (h0 > 0 && h1 > 0 && !out) return s;
      const w = h0 === h1 ? -1 : h0 > h1 ? 0 : 1; s[G.phase] = PH.ko; s[G.pf] = 0; s[G.won] = w; if (!out) s[G.stop] = 20;
      for (let i = 0; i < 2; i++) { const a = at(i); if (w === i) s[a + F.wins]++; if (s[a + F.hp] <= 0 && !s[a + F.broken]) { s[a + F.mask] = 0; s[a + F.broken] = 1; say(ev, s, "break", i, { last: 1 }); } } say(ev, s, out ? "time" : "ko", w); return s;
    }
    if (ph === PH.ko) {
      if (s[G.pf] > 60) for (let i = 0; i < 2; i++) { const a = at(i), won = s[G.won] === i; if (free(s[a + F.st])) go(s, a, won ? ST.win : ST.lose); }
      if (s[G.pf] >= KO) { const need = s[G.need], a = get(s, 0, "wins"), b = get(s, 1, "wins"); if (a >= need || b >= need || s[G.round] >= need * 2 + 1) { s[G.phase] = PH.over; s[G.won] = a === b ? -1 : a > b ? 0 : 1; say(ev, s, "over", s[G.won]); } else fresh(s); }
    }
    return s;
  }
  /** One number for a whole match, to compare PCs. */
  function hash(s) { let h = 2166136261; for (let i = 0; i < s.length; i++) { h ^= s[i]; h = Math.imul(h, 16777619); } return h >>> 0; }
  return { L, R, U, D: DN, P, H, K, B, HP, POWER, WALL, HALF, G, F, ST, PH, S0, SS, SHOTS, CLOCK, INTRO, KO, at, get, fighter, create, tick, hash };
});
