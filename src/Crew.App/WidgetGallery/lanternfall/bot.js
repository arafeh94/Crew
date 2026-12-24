// Lanternfall's computer players. They give the same orders a person can, and see only what their side sees.
// Loaded by index.html (window.LanternBot, after sim.js) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(require("./map.js"), require("./sim.js")); else root.LanternBot = make(root.LanternMap, root.LanternSim); })(typeof self !== "undefined" ? self : this, function (M, S) {
  const PACE = { easy: 14, medium: 7, hard: 4 }, NERVE = { easy: 1.1, medium: .85, hard: .72 }, FLEE = { easy: .16, medium: .2, hard: .2 }, WANTS = { warden: ["shield", "mace", "lamp", "hammer", "estoc", "dagger"], horn: ["mace", "dagger", "shield", "estoc", "hammer", "lamp"] };
  function think(w, h) {
    if (h.dead || (w.tick + h.id * 3) % PACE[h.bot]) return null; const out = [], along = e => { const s = M.near(e.x, e.z).s; return h.p ? M.LEN - s : s; }, seen = e => S.sees(w, h.p, e.x, e.z), live = e => !e.dead && e.k !== "post", me = along(h), share = h.hp / h.max;
    if (S.atHome(h)) { const next = WANTS[h.hero].map(id => S.ITEMS.findIndex(i => i.id === id)).find(i => !h.items.includes(i)); if (next != null && next >= 0 && h.gold >= S.ITEMS[next].cost) out.push({ t: "buy", id: S.ITEMS[next].id }); if (share < .9) { out.push({ t: "stop" }); return out; } }
    if (h.act) return out; const near = w.list.filter(e => live(e) && e.p !== h.p && S.far(e, h) < 11 && seen(e)), foe = near.filter(e => e.k === "hero").sort((a, b) => S.far(a, h) - S.far(b, h))[0], guards = near.filter(e => e.k === "guard"), mates = w.list.filter(e => e.k === "guard" && !e.dead && e.p === h.p), shrine = w.list.find(e => (e.k === "shrine" || e.k === "keep") && !e.dead && e.p !== h.p && S.far(e, h) < 11.5), cover = shrine && mates.filter(e => S.far(e, shrine) < 9).length, back = s => { const [x, z] = M.at(h.p ? M.LEN - s : s); return { t: "go", x, z }; }, spell = (k, e) => out.push({ t: "cast", k, x: e.x, z: e.z }), can = k => S.rank(h, k) > 0 && h.cds[k] <= w.tick && h.mana >= h.K.skills[k].mana;
    const kill = foe && foe.hp < h.atk * 2.6 && foe.hp < h.hp * 1.3 && S.far(foe, h) < 6; if (share < FLEE[h.bot] && !kill && !(h.rage > w.tick)) { if (foe && h.hero === "warden" && can("r") && share < .25) spell("r", h); else if (foe && S.far(foe, h) < 3.4 && can("e")) spell("e", foe); out.push(near.length ? back(Math.max(8, me - 14)) : me < 16 ? back(9) : { t: "home" }); return out; }
    if (shrine && shrine.k === "shrine" && !cover && S.far(shrine, h) < 11) { out.push(back(me - 8)); return out; }
    if (foe) {
      const d = S.far(foe, h), up = share * h.max * (h.lvl + 4) / (foe.hp * (foe.lvl + 4)), brave = up > NERVE[h.bot] || kill || foe.hp / foe.max < .4 && share > .3;
      if (h.hero === "horn") { if (brave && d > 3 && d < 7.5 && can("w")) spell("w", foe); else if (d < 4 && can("q")) spell("q", foe); else if (d < 4.6 && can("e")) spell("e", foe); else if (brave && d < 4 && can("r") && foe.hp / foe.max < .75) spell("r", h); }
      else { if (d < 3.3 && can("e")) spell("e", foe); else if (d < 4.6 && can("q")) spell("q", foe); else if (d < 5 && share < .8 && can("w")) spell("w", h); }
      if (brave && d < 9) { out.push({ t: "hit", id: foe.id }); return out; } if (!brave && d < 4.5 && share < .55) { out.push(back(me - 7)); return out; }
    }
    if (guards.length >= 3 && h.mana > h.maxMana * .55 && guards.filter(e => S.far(e, h) < 4).length >= 3 && can("q")) spell("q", guards[0]);
    const low = guards.filter(e => S.far(e, h) < 7).sort((a, b) => a.hp - b.hp)[0]; if (low && (low.hp < h.atk * 1.15 || h.bot !== "hard" || low.hp < low.max * .6)) { out.push({ t: "hit", id: low.id }); return out; }
    if (shrine && cover && !S.safe(w, shrine)) { out.push({ t: "hit", id: shrine.id }); return out; }
    const post = w.list.find(e => e.k === "post" && e.p !== h.p && S.far(e, h) < 9 && !(shrine && shrine.k === "shrine")); if (post && !foe && !guards.length) { if (!h.order || h.order.t !== "light") out.push({ t: "light", id: post.id }); return out; }
    if (h.order && h.order.t === "light") return out; const front = mates.reduce((a, e) => Math.max(a, along(e)), 20); if (Math.abs(front - 2 - me) > 1.5) out.push(back(Math.min(front - 2, M.LEN - 6))); return out;
  }
  return { think };
});
