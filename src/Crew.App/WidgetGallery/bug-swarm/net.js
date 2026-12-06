// Bug Swarm on the wire, without the page. The page draws a "view" of the run (what is where, how hurt, who has
// what); the host makes it from its simulation (view), packs it into whole numbers 15 times a second (pack) and
// guests unpack it to draw the same thing (unpack), sliding bugs between the last two (blend).
// Loaded by index.html (window.BugSwarmNet, after data.js and game.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./data.js"), require("./game.js"));
  else root.BugSwarmNet = make(root.BugSwarmData, root.BugSwarm);
})(typeof self !== "undefined" ? self : this, function (D, G) {
  const KINDS = Object.keys(D.BUGS), WEAPONS = Object.keys(D.WEAPONS), PASSIVES = Object.keys(D.PASSIVES), EVOS = Object.keys(D.EVOLUTIONS), QUESTS = G.Q.IDS, ITEMS = Object.keys(D.PICKUPS);
  const CARD = ["weapon", "passive", "evolve", "heal"];
  const EVENTS = ["kill", "boom", "hit", "boss", "miniboss", "level", "down", "revive", "evolve", "pulse", "chest", "over", "tp", "wave", "summon", "quest", "bounty", "item", "rollback", "mercy", "dodge"];
  // a bug's state on the wire: kind * 32 + these
  const BLINK = 1, SLOW = 2, HIT = 4, CHARGE = 8, BOUNTY = 16, FLAGS = 32;
  const MAX_CARDS = 4;
  const MAX_EVENTS = 60, MAX_HITS = 24;
  const r1 = v => Math.round(v), r10 = v => Math.round(v * 10);
  const int = (v, lo, hi) => { const x = Math.round(Number(v)); return Number.isFinite(x) ? Math.min(hi, Math.max(lo, x)) : lo; };
  const arr = v => Array.isArray(v) ? v : [];

  /** The issue names enemies can carry, numbered from 1 (0: none): the start message sends them once. */
  function labelsOf(issues) {
    const i = G.issuesOf(issues);
    return [...i.epics, ...i.tasks, ...i.bugs].slice(0, 300);
  }

  /** What the page draws, from the host's run. Events are the step's: the caller clears them. */
  function view(s, labels) {
    const index = labelIndex(labels);
    return {
      t: s.t, length: s.length, endless: !!s.endless, frozen: s.t < s.frozenUntil, over: s.over, won: s.won, kills: s.kills,
      players: s.players.map(p => ({
        id: p.id, name: p.name, character: p.character, x: p.x, y: p.y, face: p.face, hp: p.hp, maxHp: p.maxHp, alive: p.alive,
        revive: p.revive, level: p.level, xp: p.xp, xpNeed: G.xpNeeded(p.level), kills: p.kills, pending: p.pending, hurt: s.t - (p.hurtAt ?? -9) < 0.15,
        weapons: p.weapons, passives: p.passives, evolved: p.evolved, choices: p.choices,
        quests: (p.quests || []).map(e => ({ id: e.id, n: e.n, goal: e.goal, state: e.state, daily: e.daily })),
        bounty: p.bounty ? { id: p.bounty.id, left: Math.max(0, p.bounty.until - s.t) } : null, rerolls: p.rerolls || 0, shield: p.shield > 0, safe: s.t < (p.safeUntil || -1), camp: G.camping(p),
      })),
      bugs: s.bugs.map(b => ({ id: b.id, kind: b.kind, x: b.x, y: b.y, r: b.r, hp: Math.max(0, b.hp / b.maxHp), blink: b.blink, slow: b.slow > 0, hit: s.t - (b.hitAt ?? -9) < 0.12, charge: !!b.charge, bounty: !!b.bounty, label: b.key ? index(b.key) : 0, final: !!b.final })),
      foes: (s.foes || []).map(f => ({ x: f.x, y: f.y, r: f.r })),
      shots: s.shots.map(sh => ({ kind: sh.kind, x: sh.x, y: sh.y, r: sh.r, a: Math.atan2(sh.vy, sh.vx), delay: sh.delay || 0 })),
      gems: s.gems.map(g => ({ x: g.x, y: g.y, xp: g.xp, chest: g.chest, item: g.item || null })),
      events: s.events.slice(),
    };
  }

  function labelIndex(labels) {
    const map = new Map();
    (labels || []).forEach((l, i) => { const k = l.key || l.summary; if (!map.has(k)) map.set(k, i + 1); });
    return key => map.get(key) || 0;
  }

  const lv = (o, ids) => ids.map(id => o && o[id] || 0);
  const fromLv = (list, ids) => { const o = {}; ids.forEach((id, i) => { const n = int(list[i], 0, 8); if (n) o[id] = n; }); return o; };

  /** A view as the snapshot message: whole numbers, positions in pixels, health in percent. */
  function pack(v) {
    const events = [];
    let hits = 0;
    for (const e of v.events) {
      if (events.length >= MAX_EVENTS) break;
      const k = EVENTS.indexOf(e.k);
      if (k < 0) continue;
      if (e.k === "hit") { if (++hits > MAX_HITS) continue; events.push(e.c ? [k, r1(e.x), r1(e.y), int(e.n, 0, 99999), 1] : [k, r1(e.x), r1(e.y), int(e.n, 0, 99999)]); }
      else if (e.k === "kill") events.push([k, r1(e.x), r1(e.y), KINDS.indexOf(e.kind)]);
      else if (e.k === "boom") events.push([k, r1(e.x), r1(e.y), r1(e.r)]);
      else if (e.k === "boss" || e.k === "miniboss") events.push([k, String(e.key || ""), String(e.summary || "").slice(0, 80), e.final ? 1 : 0]);
      else if (e.k === "evolve") events.push([k, e.id, String(e.name || "")]);
      else if (e.k === "over") events.push([k, e.won ? 1 : 0]);
      else if (e.k === "tp") events.push([k, r1(e.x), r1(e.y), r1(e.x2), r1(e.y2)]);
      else if (e.k === "wave") events.push([k]);
      else if (e.k === "summon") events.push([k, r1(e.x), r1(e.y)]);
      else if (e.k === "item") events.push([k, e.id, ITEMS.indexOf(e.item), r1(e.x), r1(e.y)]);
      else if (e.k === "quest") events.push([k, e.id, QUESTS.indexOf(e.q), e.daily ? 1 : 0]);
      else if (e.k === "bounty") events.push([k, e.id, int(e.state, 0, 2), String(e.key || ""), String(e.summary || "").slice(0, 80)]);
      else events.push([k, e.id, e.level || 0]);
    }
    return {
      t: "snap", s: r10(v.t), l: v.length, u: v.endless ? 1 : 0, z: v.frozen ? 1 : 0, o: v.over ? (v.won ? 2 : 1) : 0, k: v.kills,
      p: v.players.map(p => [p.id, r1(p.x), r1(p.y), p.face < 0 ? -1 : 1, r1(p.hp), r1(p.maxHp), p.alive ? 1 : 0, r10(p.revive), p.level, r1(p.xp), p.xpNeed, p.kills, p.pending,
        lv(p.weapons, WEAPONS), lv(p.passives, PASSIVES), EVOS.map(id => p.evolved[id] ? 1 : 0),
        p.choices ? p.choices.map(c => [CARD.indexOf(c.type), c.id, c.level]) : 0, p.hurt ? 1 : 0,
        (p.quests || []).map(e => [QUESTS.indexOf(e.id), r1(e.n), e.goal, e.state + (e.daily ? 4 : 0)]), p.bounty ? [p.bounty.id, r10(p.bounty.left)] : 0, p.rerolls || 0, p.shield ? 1 : 0, p.safe ? 1 : 0, Math.round((p.camp || 0) * 9)]),
      b: v.bugs.flatMap(b => [b.id, KINDS.indexOf(b.kind) * FLAGS + (b.blink ? BLINK : 0) + (b.slow ? SLOW : 0) + (b.hit ? HIT : 0) + (b.charge ? CHARGE : 0) + (b.bounty ? BOUNTY : 0), r1(b.x), r1(b.y), r1(b.r), Math.ceil(b.hp * 100), b.label + (b.final ? 1000 : 0)]),
      f: (v.foes || []).flatMap(f => [r1(f.x), r1(f.y)]),
      x: v.shots.flatMap(sh => [WEAPONS.indexOf(sh.kind), r1(sh.x), r1(sh.y), r1(sh.r), Math.round(sh.a * 100), Math.round(sh.delay * 100)]),
      g: v.gems.flatMap(g => [r1(g.x), r1(g.y), g.item ? 4 + ITEMS.indexOf(g.item) : g.chest ? 3 : g.xp >= 5 ? 2 : g.xp >= 2 ? 1 : 0]),
      e: events,
    };
  }

  /**
   * A snapshot read back into a view, checked (it came off the network), or null. people: id → {name, character}
   * from the lobby (or just the name).
   */
  function unpack(m, people) {
    const who = id => { const p = people && Object.prototype.hasOwnProperty.call(people, id) ? people[id] : null; return typeof p === "string" ? { name: p } : p || {}; };
    if (!m || typeof m !== "object") return null;
    const players = arr(m.p).slice(0, 4).map(p => {
      if (!Array.isArray(p) || typeof p[0] !== "string") return null;
      const weapons = fromLv(arr(p[13]), WEAPONS), passives = fromLv(arr(p[14]), PASSIVES), evolved = {};
      EVOS.forEach((id, i) => { if (arr(p[15])[i]) evolved[id] = true; });
      const choices = Array.isArray(p[16]) ? p[16].slice(0, MAX_CARDS).map(c => Array.isArray(c) && CARD[c[0]] ? { type: CARD[c[0]], id: String(c[1]), level: int(c[2], 1, 8) } : null).filter(c => c && (c.type === "heal" || D.WEAPONS[c.id] || D.PASSIVES[c.id] || D.EVOLUTIONS[c.id])) : null;
      const quests = arr(p[18]).slice(0, 8).map(e => Array.isArray(e) && QUESTS[e[0]]
        ? { id: QUESTS[e[0]], n: int(e[1], 0, 1e6), goal: int(e[2], 1, 1e6), state: int(e[3], 0, 7) & 3, daily: !!(int(e[3], 0, 7) & 4) } : null).filter(Boolean);
      const bounty = Array.isArray(p[19]) ? { id: int(p[19][0], 0, 1e9), left: int(p[19][1], 0, 9999) / 10 } : null;
      return {
        id: p[0], name: who(p[0]).name || "Player", character: D.CHARACTERS[who(p[0]).character] ? who(p[0]).character : "frontend", x: int(p[1], -1e7, 1e7), y: int(p[2], -1e7, 1e7), face: p[3] < 0 ? -1 : 1,
        hp: int(p[4], 0, 9999), maxHp: int(p[5], 1, 9999), alive: !!p[6], revive: int(p[7], 0, 100) / 10, level: int(p[8], 1, 999), xp: int(p[9], 0, 1e7),
        xpNeed: int(p[10], 1, 1e7), kills: int(p[11], 0, 1e7), pending: int(p[12], 0, 99), weapons, passives, evolved, choices: choices && choices.length ? choices : null, hurt: !!p[17], quests, bounty, rerolls: int(p[20], 0, 9), shield: !!p[21], safe: !!p[22], camp: int(p[23], 0, 9) / 9,
      };
    }).filter(Boolean);
    const bugs = [], b = arr(m.b);
    for (let i = 0; i + 6 < b.length && bugs.length < 400; i += 7) {
      const kind = KINDS[Math.floor(b[i + 1] / FLAGS)];
      if (!kind) continue;
      const label = int(b[i + 6], 0, 2000);
      bugs.push({ id: b[i], kind, blink: !!(b[i + 1] & BLINK), slow: !!(b[i + 1] & SLOW), hit: !!(b[i + 1] & HIT), charge: !!(b[i + 1] & CHARGE), bounty: !!(b[i + 1] & BOUNTY), x: int(b[i + 2], -1e7, 1e7), y: int(b[i + 3], -1e7, 1e7), r: int(b[i + 4], 1, 80), hp: int(b[i + 5], 0, 100) / 100, label: label % 1000, final: label >= 1000 });
    }
    const shots = [], x = arr(m.x);
    for (let i = 0; i + 5 < x.length && shots.length < 400; i += 6) {
      const kind = WEAPONS[x[i]];
      if (kind) shots.push({ kind, x: int(x[i + 1], -1e7, 1e7), y: int(x[i + 2], -1e7, 1e7), r: int(x[i + 3], 0, 2000), a: int(x[i + 4], -400, 400) / 100, delay: int(x[i + 5], 0, 1000) / 100 });
    }
    const foes = [], fl = arr(m.f);
    for (let i = 0; i + 1 < fl.length && foes.length < 300; i += 2) foes.push({ x: int(fl[i], -1e7, 1e7), y: int(fl[i + 1], -1e7, 1e7), r: 6 });
    const gems = [], g = arr(m.g);
    for (let i = 0; i + 2 < g.length && gems.length < 400; i += 3) gems.push({ x: int(g[i], -1e7, 1e7), y: int(g[i + 1], -1e7, 1e7), xp: [1, 2, 5, 0][g[i + 2]] || (g[i + 2] >= 3 ? 0 : 1), chest: g[i + 2] === 3, item: ITEMS[g[i + 2] - 4] || null });
    const events = arr(m.e).slice(0, MAX_EVENTS).map(e => {
      if (!Array.isArray(e)) return null;
      const k = EVENTS[e[0]];
      if (k === "hit") return { k, x: int(e[1], -1e7, 1e7), y: int(e[2], -1e7, 1e7), n: int(e[3], 0, 99999), c: e[4] === 1 ? 1 : 0 };
      if (k === "kill") return { k, x: int(e[1], -1e7, 1e7), y: int(e[2], -1e7, 1e7), kind: KINDS[e[3]] || "swarm" };
      if (k === "boom") return { k, x: int(e[1], -1e7, 1e7), y: int(e[2], -1e7, 1e7), r: int(e[3], 0, 2000) };
      if (k === "boss" || k === "miniboss") return { k, key: String(e[1]).slice(0, 20), summary: String(e[2]).slice(0, 80), final: !!e[3] };
      if (k === "evolve") return { k, id: String(e[1]), name: String(e[2]).slice(0, 40) };
      if (k === "over") return { k, won: !!e[1] };
      if (k === "tp") return { k, x: int(e[1], -1e7, 1e7), y: int(e[2], -1e7, 1e7), x2: int(e[3], -1e7, 1e7), y2: int(e[4], -1e7, 1e7) };
      if (k === "wave") return { k };
      if (k === "summon") return { k, x: int(e[1], -1e7, 1e7), y: int(e[2], -1e7, 1e7) };
      if (k === "item") return ITEMS[e[2]] ? { k, id: String(e[1]), item: ITEMS[e[2]], x: int(e[3], -1e7, 1e7), y: int(e[4], -1e7, 1e7) } : null;
      if (k === "quest") return QUESTS[e[2]] ? { k, id: String(e[1]), q: QUESTS[e[2]], daily: !!e[3] } : null;
      if (k === "bounty") return { k, id: String(e[1]), state: int(e[2], 0, 2), key: String(e[3] || "").slice(0, 20), summary: String(e[4] || "").slice(0, 80) };
      if (k) return { k, id: String(e[1]), level: int(e[2], 0, 999) };
      return null;
    }).filter(Boolean);
    const o = int(m.o, 0, 2);
    return { t: int(m.s, 0, 1e7) / 10, length: int(m.l, 60, 7200), endless: m.u === 1, frozen: m.z === 1, over: o > 0, won: o === 2, kills: int(m.k, 0, 1e8), players, bugs, shots, foes, gems, events };
  }

  /** The view between snapshot a (older) and b at f (0..1): bugs and players slide; everything else is b's. */
  function blend(a, b, f, skip) {
    if (!a) return b;
    f = Math.max(0, Math.min(1, f));
    const was = new Map(a.bugs.map(x => [x.id, x]));
    const lerp = (p, q) => p + (q - p) * f;
    const bugs = b.bugs.map(x => { const o = was.get(x.id); return o ? { ...x, x: lerp(o.x, x.x), y: lerp(o.y, x.y) } : x; });
    const before = new Map(a.players.map(p => [p.id, p]));
    const players = b.players.map(p => { const o = before.get(p.id); return o && p.id !== skip ? { ...p, x: lerp(o.x, p.x), y: lerp(o.y, p.y) } : p; });
    return { ...b, t: lerp(a.t, b.t), bugs, players };
  }

  return { labelsOf, view, pack, unpack, blend, KINDS, WEAPONS };
});
