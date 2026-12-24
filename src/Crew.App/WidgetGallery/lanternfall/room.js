// Lanternfall's live matches, without the page: the shared rooms (crew-room.js) with its own messages. The host collects
// everyone's orders and sends them out every tick; each PC plays the same orders in the same battle (sim.js).
// Loaded by index.html (window.LanternRoom, after crew-room.js, map.js and sim.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./crew-room.js"), require("./map.js"), require("./sim.js"));
  else root.LanternRoom = make(root.CrewRoom, root.LanternMap, root.LanternSim);
})(typeof self !== "undefined" ? self : this, function (CrewRoom, Land, Sim) {
  const LEVELS = ["easy", "medium", "hard"], MOST = 5, SIZES = [1, 2, 3, 5], HEROES = Object.keys(Sim.HEROES), { int, num, isObj, account, name } = CrewRoom.check, hero = v => HEROES.includes(v) ? v : HEROES[0];
  /** The match as the host set it: how many a side, the bots' level, and the people with their side and hero. */
  function setup(m) {
    const seen = new Set(), on = [0, 0], people = (Array.isArray(m.people) ? m.people : []).slice(0, CrewRoom.MAX).map(p => { if (!isObj(p)) return null; const id = account(p.id); if (!id || seen.has(id)) return null; seen.add(id); let side = int(p.side, 0, 1); if (on[side] >= MOST) side = 1 - side; on[side]++; return { id, name: name(p.name), side, hero: hero(p.hero), ready: !!p.ready }; }).filter(Boolean);
    const n = Math.max(int(m.size, 1, MOST), ...on); return { size: SIZES.find(v => v >= n), level: LEVELS.includes(m.level) ? m.level : "medium", mix: int(m.mix, 0, 1e6), people };
  }
  /** Everyone in the battle, Dawn first: the people, then bots in the empty places. `mix` shuffles whom the bots play, so
      matches differ: each side gets someone to stand in front, someone to shoot, then help, and nobody is there twice. */
  const FRONT = ["Guardian", "Brawler", "Fighter"], BACK = ["Mage", "Archer"], HELP = ["Support", "Assassin"], role = h => Sim.HEROES[h].role;
  function slots(s) {
    let r = (s.mix || 0) + 7; const next = n => (r = (Math.imul(r, 48271) >>> 0) % 2147483647, r % n), used = new Set(s.people.map(p => p.hero)), sides = [0, 1].map(side => s.people.filter(p => p.side === side).map(p => ({ ...p, bot: "" })));
    for (let i = 0; i < s.size; i++) for (const mine of sides) {
      if (mine.length >= s.size) continue; const have = l => mine.filter(p => l.includes(role(p.hero))).length, want = [FRONT, BACK, HELP].reduce((a, l) => have(l) < have(a) ? l : a), fresh = HEROES.filter(h => !used.has(h)), best = fresh.filter(h => want.includes(role(h)) && !mine.some(p => role(p.hero) === role(h))), l = best.length ? best : fresh, hero = l[next(l.length)];
      used.add(hero); mine.push({ id: "", name: "Bot", side: sides.indexOf(mine), hero, ready: true, bot: s.level });
    }
    return sides.flat();
  }
  /** The side a newcomer goes to: the one with fewer people. */
  const freeSide = people => people.filter(p => p.side === 0).length <= people.filter(p => p.side === 1).length ? 0 : 1;

  const own = (o, k) => Object.prototype.hasOwnProperty.call(o, k), X = v => num(v, -Land.W / 2, Land.W / 2), Z = v => num(v, -Land.H / 2, Land.H / 2);
  /** An order off the network, checked, or null. Whether it can be done is for the battle to say. */
  function order(c) {
    if (!isObj(c)) return null; if (c.t === "go" || c.t === "amove") return { t: c.t, x: X(c.x), z: Z(c.z) }; if (c.t === "hit" || c.t === "light") return { t: c.t, id: int(c.id, 0, 1e9) }; if (c.t === "stop" || c.t === "home") return { t: c.t };
    if (c.t === "cast") return Sim.KEYS.includes(c.k) ? { t: "cast", k: c.k, x: X(c.x), z: Z(c.z) } : null; if (c.t === "buy") return Sim.ITEMS.some(i => i.id === c.id) ? { t: "buy", id: c.id } : null; return null;
  }
  const scheme = CrewRoom.make({
    prefix: "lanternfall", game: "Lanternfall", emoji: "\u{1F3EE}", play: "match", profile: v => ({ hero: hero(own(v, "hero") ? v.hero : "") }),
    messages: {
      setup, start: m => ({ ...setup(m), seed: int(m.seed, 0, 0xFFFFFFFF) }), side: m => ({ side: int(m.side, 0, 1) }), ended: () => ({}),
      orders: m => { const c = (Array.isArray(m.c) ? m.c : []).slice(0, 20).map(order).filter(Boolean); return c.length ? { c } : null; },
      turn: m => ({ n: int(m.n, 1, 1e7), c: (Array.isArray(m.c) ? m.c : []).slice(0, 80).map(x => { if (!Array.isArray(x)) return null; const c = isObj(x[1]) && x[1].t === "left" ? { t: "left" } : order(x[1]); return c ? [int(x[0], 0, MOST * 2 - 1), c] : null; }).filter(Boolean) }),
      sum: m => ({ n: int(m.n, 0, 1e7), h: int(m.h, 0, 0xFFFFFFFF) }),
    },
  });
  return { ...scheme, LEVELS, MOST, SIZES, setup, slots, freeSide, order };
});
