// Command Room's live battles, without the page: the shared rooms (crew-room.js) with its own messages. The host
// collects everyone's orders and sends them out ten times a second; each PC plays the same orders in the same battle.
// Loaded by index.html (window.CommandNet, after crew-room.js, maps.js and sim.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./crew-room.js"), require("./maps.js"), require("./sim.js"));
  else root.CommandNet = make(root.CrewRoom, root.CommandMaps, root.CommandSim);
})(typeof self !== "undefined" ? self : this, function (CrewRoom, Maps, Sim) {
  const COLOURS = ["#3F7FD9", "#D2453C", "#3FA66A", "#D9A92E"], ORE = [2000, 5000, 10000], SPEEDS = { slow: 140, normal: 100, fast: 65 }, LEVELS = ["easy", "medium", "hard"];
  const { int, num, isObj, account, name } = CrewRoom.check, one = (v, list, d) => list.includes(v) ? v : d;
  /** The match as the host set it: the rules and who plays (a person has an account id, a bot a level). */
  function setup(m) {
    const seen = new Set();
    const slots = (Array.isArray(m.slots) ? m.slots : []).slice(0, 4).map(s => {
      if (!isObj(s)) return null; const id = account(s.id); if (!id && !LEVELS.includes(s.bot)) return null; if (id) { if (seen.has(id)) return null; seen.add(id); }
      return { id: id || "", name: id ? name(s.name) : "Bot", bot: id ? "" : s.bot, colour: int(s.colour, 0, 3), team: int(s.team, 1, 4), nation: one(s.nation, Object.keys(Sim.NATIONS), "north") };
    }).filter(Boolean);
    return { map: Maps.byId(m.map) ? m.map : "river", ore: one(m.ore, ORE, 5000), speed: SPEEDS[m.speed] ? m.speed : "normal", fog: m.fog !== false, win: m.win === "all" ? "all" : "hq", slots };
  }
  /** Why the match can't start yet, or "". */
  function problem(s) { return s.slots.length < 2 ? "Add a bot or invite someone to play against." : new Set(s.slots.map(x => x.team)).size < 2 ? "Everyone is on the same team." : ""; }

  const PLAIN = new Set(["stop", "guard", "fix", "sell"]), PLACE = new Set(["move", "amove", "harvest", "rally"]), MOST = 250;
  /** An order off the network, checked, or null. Whether it can be done is for the battle to say. */
  function order(c) {
    if (!isObj(c) || typeof c.t !== "string") return null;
    if (c.t === "make" || c.t === "cancel") return Object.prototype.hasOwnProperty.call(Sim.KINDS, c.k) ? { t: c.t, k: c.k } : null;
    if (c.t === "place") return { t: "place", x: int(c.x, 0, Maps.N - 1), y: int(c.y, 0, Maps.N - 1) };
    if (!Array.isArray(c.ids) || !c.ids.length || c.ids.length > MOST || !c.ids.every(i => Number.isInteger(i) && i > 0)) return null;
    if (PLAIN.has(c.t)) return { t: c.t, ids: c.ids };
    if (c.t === "attack") return { t: "attack", ids: c.ids, id: int(c.id, 0, 1e9) };
    return PLACE.has(c.t) ? { t: c.t, ids: c.ids, x: num(c.x, 0, Maps.N - .01), y: num(c.y, 0, Maps.N - .01) } : null;
  }
  const scheme = CrewRoom.make({
    prefix: "commandroom", game: "Command Room", emoji: "\u{1F3F0}", play: "battle",
    messages: {
      setup: m => setup(m),
      start: m => ({ ...setup(m), seed: int(m.seed, 0, 0xFFFFFFFF) }),
      orders: m => { const c = (Array.isArray(m.c) ? m.c : []).slice(0, 20).map(order).filter(Boolean); return c.length ? { c } : null; },
      turn: m => ({ n: int(m.n, 1, 1e7), c: (Array.isArray(m.c) ? m.c : []).slice(0, 80).map(x => { if (!Array.isArray(x)) return null; const c = isObj(x[1]) && x[1].t === "left" ? { t: "left" } : order(x[1]); return c ? [int(x[0], 0, 3), c] : null; }).filter(Boolean) }),
      sum: m => ({ n: int(m.n, 0, 1e7), h: int(m.h, 0, 0xFFFFFFFF) }),
      nation: m => Object.keys(Sim.NATIONS).includes(m.nation) ? { nation: m.nation } : null,   // a guest picks their own
      ended: () => ({}),
    },
  });
  return { ...scheme, COLOURS, ORE, SPEEDS, LEVELS, setup, problem, order };
});
