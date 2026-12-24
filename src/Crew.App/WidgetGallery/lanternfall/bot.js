// Lanternfall's computer players. They give the same orders a person can, and see only what their side sees.
// Loaded by index.html (window.LanternBot, after sim.js) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(require("./map.js"), require("./sim.js")); else root.LanternBot = make(root.LanternMap, root.LanternSim); })(typeof self !== "undefined" ? self : this, function (M, S) {
  const PACE = { easy: 14, medium: 7, hard: 4 }, NERVE = { easy: 1.1, medium: .85, hard: .72 }, FLEE = { easy: .16, medium: .2, hard: .2 }, WANTS = { Guardian: ["shield", "mace", "lamp", "hammer", "estoc", "dagger"], Brawler: ["mace", "dagger", "shield", "estoc", "hammer", "lamp"], Fighter: ["mace", "shield", "dagger", "estoc", "hammer", "lamp"], Mage: ["lamp", "shield", "mace", "hammer", "estoc", "dagger"], Support: ["lamp", "shield", "mace", "dagger", "hammer", "estoc"], Archer: ["dagger", "mace", "estoc", "hammer", "shield", "lamp"], Assassin: ["mace", "dagger", "estoc", "shield", "hammer", "lamp"] };
  const SPLIT = [[1], [1, 1], [0, 1, 2], [0, 1, 2, 2], [0, 0, 1, 2, 2]];
  /** The lane a bot plays in. It starts with its share, goes where a shrine needs help, and later the side pushes together. */
  function choose(w, h) {
    const team = w.heroes.filter(q => q.p === h.p); const first = SPLIT[team.length - 1][h.p ? team.length - 1 - team.indexOf(h) : team.indexOf(h)]; if (h.lane < 0) h.lane = first; if (w.tick < h.plan || w.tick < S.sec(90)) return h.lane; h.plan = w.tick + S.sec(5); if (team.length < 3) return h.lane = first;
    const late = w.tick > S.sec(660), with_ = [0, 0, 0], val = [.1, .25, .1], order = M.near(h.x, h.z); for (const q of team) if (q !== h && !q.dead) with_[q.bot ? Math.max(0, q.lane) : M.near(q.x, q.z).lane]++;
    for (let l = 0; l < 3; l++) { val[l] += with_[l] * (late ? .45 : -.7); if (l === h.lane) val[l] += 1.1; if (order.lane !== l && order.d < 7) val[l] -= .25; const mine = w.walls.filter(e => e.lane === l && !e.dead && e.p === h.p), theirs = w.walls.filter(e => e.lane === l && !e.dead && e.p !== h.p), gate = mine.sort((a, b) => b.s - a.s)[0]; val[l] += (2 - theirs.length) * (late ? .5 : .15); const at = gate || w.walls.find(e => e.k === "keep" && e.p === h.p), rush = w.list.filter(e => !e.dead && e.p !== h.p && (e.k === "guard" || e.k === "hero") && S.far(e, at) < 13).length; if (rush > 2 && !with_[l]) val[l] += gate ? .8 : 1.6; }
    let best = 0; for (let l = 1; l < 3; l++) if (val[l] > val[best]) best = l; h.lane = best; return best;
  }
  /** How far off an ability still lands well. */
  const reachOf = q => q.as === "ring" ? q.r * .85 : q.as === "cone" ? q.r * .85 : q.as === "bolt" ? Math.min(q.r * .85, 11) : q.as === "zone" ? q.follow ? q.r * .8 : Math.min(q.far, 12) + q.r * .3 : q.as === "chain" ? q.far * .95 : q.as === "finish" ? q.r * .95 : q.as === "swap" ? q.far * .95 : q.as === "dash" || q.as === "blink" ? Math.max(q.r, q.far || 0) * .95 : 7;
  /** Hurt and leaving: whatever helps get away. */
  function escape(w, h, foe, share, can, spell, back) {
    if (w.tick - (h.fled || -9999) < S.sec({ easy: 14, medium: 9, hard: 5 }[h.bot] || 9)) return; h.fled = w.tick;
    for (const k of ["w", "e", "q", "r"]) { const q = h.K.skills[k], g = q.give || {}; if (!can(k)) continue; if (k === "r" && !g.nodie && !g.hide) continue; if (g.heal || g.regen || q.mend) return spell(k, h); if (!foe) continue; if (q.as === "rewind" && h.was4[0] && h.was4[0][2] > h.hp + h.max * .15) return spell(k, h);
      if ((q.as === "dash" || q.as === "blink") && !q.stop) return spell(k, q.away ? foe : back); if (g.hide || g.shield || g.armour || g.nodie && share < .25 || g.swift) return spell(k, h); const u = q.hurt || {}; if ((u.stun || u.root || u.slow || u.push > 0 || u.weak) && S.far(foe, h) < reachOf(q) && !u.taunt) return spell(k, foe); }
  }
  /** One ability against the hero in front, or for those beside you. */
  function attack(w, h, foe, d, share, brave, near, can, spell, back) {
    const pinned = foe.stun > w.tick || foe.root > w.tick || foe.slow > w.tick, weak = foe.hp / foe.max, many = near.filter(e => e.k === "hero").length, mates = w.heroes.filter(q => q.p === h.p && q !== h && !q.dead && S.far(q, h) < 6), reach = h.K.reach + 1.4, ranged = h.K.reach > 5;
    for (const k of ["r", "e", "q", "w"]) {
      if (!can(k)) continue; const q = h.K.skills[k], u = q.hurt || {}, g = q.give || {}, big = k === "r", dist = reachOf(q); if (big && !(weak < .65 || pinned || many > 1) || big && !brave && !(g.nodie || g.heal)) continue;
      if (q.as === "give" || q.as === "ring" && !u.dmg && !u.weak && !u.taunt) {
        const crew = q.to === "allies" ? [h, ...mates] : [h], low = Math.min(...crew.map(e => e.hp / e.max)); if (g.nodie) { if (low < .35) return spell(k, h); continue; } if (g.heal || g.regen && !g.quick) { if (low < .72) return spell(k, h); continue; } if (g.shield || g.armour && !g.rage) { if (d < 5.5 && low < .85) return spell(k, h); continue; }
        if (g.hide) { if (brave && (big ? weak < .7 : d > 2 && d < 9) && !(h.hide > w.tick)) return spell(k, h); continue; } if (brave && d < reach + 1.5 && (!big || weak < .8)) return spell(k, h); continue;
      }
      if (q.as === "rewind") continue; if (q.mend) { const e = [h, ...mates].sort((a, b) => a.hp / a.max - b.hp / b.max)[0]; if (e.hp / e.max < .72) return spell(k, e); continue; } if (q.as === "call") { if (d < 8) return spell(k, foe); continue; }
      if (q.as === "finish") { if (d < dist && weak < .5) return spell(k, foe); continue; } if (q.as === "swap") { if (brave && d > 4 && d < dist && mates.length) return spell(k, foe); continue; } if (q.only) { if (weak < .5 || many > 1) return spell(k, foe); continue; }
      if (q.as === "dash" || q.as === "blink") { if (ranged || q.away) { if (d < 3.2) return spell(k, q.away ? foe : { x: back[0], z: back[1] }); } else if (brave && d > 2.6 && d < dist) return spell(k, foe); continue; }
      if (q.trap) { if (d < 7) return spell(k, d < 4 ? h : { x: (foe.x + h.x) / 2, z: (foe.z + h.z) / 2 }); continue; } if (u.taunt && share < .45) continue; if (q.delay > .6 && !pinned && d > 5 && h.bot === "hard" && foe.moving) continue; if (d < dist) return spell(k, foe);
    }
  }
  function think(w, h) {
    if (h.dead || (w.tick + h.id * 3) % PACE[h.bot]) return null; const out = [], L = choose(w, h), LEN = M.len(L), along = e => { const s = M.near(e.x, e.z, L).s; return h.p ? LEN - s : s; }, place = s => M.at(L, h.p ? LEN - Math.max(9, s) : Math.max(9, s)), seen = e => S.spots(w, h.p, e), live = e => !e.dead && e.k !== "post", me = along(h), share = h.hp / h.max;
    if (S.atHome(h)) { const next = WANTS[h.K.role].map(id => S.ITEMS.findIndex(i => i.id === id)).find(i => !h.items.includes(i)); if (next != null && next >= 0 && h.gold >= S.ITEMS[next].cost) out.push({ t: "buy", id: S.ITEMS[next].id }); if (share < .9) { out.push({ t: "stop" }); return out; } }
    if (h.act) return out; const near = w.list.filter(e => live(e) && e.p !== h.p && S.far(e, h) < 11 && seen(e)), foe = near.filter(e => e.k === "hero").sort((a, b) => S.far(a, h) - S.far(b, h))[0], guards = near.filter(e => e.k === "guard"), mates = w.list.filter(e => e.k === "guard" && !e.dead && e.p === h.p && e.lane === L), shrine = w.list.find(e => (e.k === "shrine" || e.k === "keep") && !e.dead && e.p !== h.p && S.far(e, h) < 11.5), cover = shrine && mates.filter(e => S.far(e, shrine) < 9).length, back = s => { const [x, z] = place(s); return { t: "go", x, z }; }, spell = (k, e) => out.push({ t: "cast", k, x: e.x, z: e.z }), can = k => S.rank(h, k) > 0 && h.cds[k] <= w.tick && h.mana >= h.K.skills[k].mana;
    const [hx, hz] = M.home(h.p), home = { t: "go", x: hx, z: hz }, kill = foe && foe.hp < h.atk * 4.2 && foe.hp < h.hp * 1.4 && S.far(foe, h) < Math.max(8, h.K.reach + 2); if (share < FLEE[h.bot] && !kill && !(h.rage > w.tick)) { const [x, z] = place(me - 12); escape(w, h, foe, share, can, spell, { x, z }); out.push(near.length ? back(me - 14) : M.yard(h.x, h.z) < 16 ? home : { t: "home" }); return out; }
    if (shrine && shrine.k === "shrine" && !cover && S.far(shrine, h) < 11) { out.push(back(me - 8)); return out; }
    if (foe) {
      const d = S.far(foe, h), up = share * h.max * (h.lvl + 4) / (foe.hp * (foe.lvl + 4)), brave = up > NERVE[h.bot] || kill || foe.hp / foe.max < .4 && share > .3;
      attack(w, h, foe, d, share, brave, near, can, spell, place(me - 6));
      if (brave && d < (kill ? 11 : 9)) { out.push({ t: "hit", id: foe.id }); return out; } if (!brave && d < 4.5 && share < .55) { out.push(back(me - 7)); return out; }
    }
    if (guards.length >= 3 && h.mana > h.maxMana * .55) for (const k of ["q", "e", "w"]) { const q = h.K.skills[k], far = reachOf(q); if (!q.hurt || !q.hurt.dmg || q.as === "dash" || q.as === "blink" || q.first || q.only || !can(k)) continue; const l = guards.filter(e => S.far(e, h) < far); if (l.length >= 3) { spell(k, l[1]); break; } }
    const low = guards.filter(e => S.far(e, h) < h.K.reach + 4.8).sort((a, b) => a.hp - b.hp)[0]; if (low && (low.hp < h.atk * 1.15 || h.bot !== "hard" || low.hp < low.max * .6)) { out.push({ t: "hit", id: low.id }); return out; }
    if (shrine && cover && !S.safe(w, shrine)) { out.push({ t: "hit", id: shrine.id }); return out; }
    const post = w.list.find(e => e.k === "post" && e.p !== h.p && S.far(e, h) < 9 && !(shrine && shrine.k === "shrine")); if (post && !foe && !guards.length) { if (!h.order || h.order.t !== "light") out.push({ t: "light", id: post.id }); return out; }
    if (h.order && h.order.t === "light") return out; const front = Math.min(mates.reduce((a, e) => Math.max(a, along(e)), 26) - 2, LEN - 7), [x, z] = place(front); if (S.far({ x, z }, h) > 2) out.push({ t: "go", x, z }); return out;
  }
  return { think };
});
