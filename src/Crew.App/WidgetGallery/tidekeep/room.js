// Tidekeep's live rooms, without the page: the shared rooms (crew-room.js) with its own messages, and who sits where.
// Everything here comes off the network, so it is checked before the match sees it.
// Loaded by index.html (window.TideRoom, after crew-room.js, maps.js and sim.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./crew-room.js"), require("./maps.js"), require("./sim.js"));
  else root.TideRoom = make(root.CrewRoom, root.TideMaps, root.TideSim);
})(typeof self !== "undefined" ? self : this, function (CrewRoom, Maps, Sim) {
  const COLOURS = ["#2FA39A", "#B0578F", "#D39A35", "#7FA653"], MODES = ["conquest", "hold"], GOODS = ["few", "normal", "plenty"], TIDES = ["slow", "normal", "fast"], PEACE = [0, 3000, 6000], LEVELS = ["easy", "medium", "hard"], SEATS = 4;
  const { int, num, isObj, account, name } = CrewRoom.check, one = (v, list, d) => list.includes(v) ? v : d;
  const freeColour = slots => [0, 1, 2, 3].find(c => !slots.some(s => s.colour === c)) || 0;

  /** The match as the host set it: the rules and who plays (a person has an account id, a bot a level). No two share a colour. */
  function setup(m) {
    const seen = new Set(), slots = [], mode = one(m.mode, MODES, "conquest");
    for (const s of (Array.isArray(m.slots) ? m.slots : []).slice(0, SEATS)) {
      if (!isObj(s)) continue; const id = account(s.id); if (id ? seen.has(id) : !LEVELS.includes(s.bot)) continue; if (id) seen.add(id);
      let colour = int(s.colour, 0, 3); if (slots.some(x => x.colour === colour)) colour = freeColour(slots);
      slots.push({ id: id || "", name: id ? name(s.name) : "Bot", bot: id ? "" : s.bot, colour, team: mode === "hold" ? 1 : int(s.team, 1, SEATS) });
    }
    return { mode, map: Maps.byId(m.map) ? m.map : Maps.LIST[0].id, goods: one(m.goods, GOODS, "normal"), tides: one(m.tides, TIDES, "normal"), peace: one(m.peace, PEACE, 3000), slots };
  }
  /** Why the match can't start yet, or "". */
  const problem = s => s.mode === "hold" ? "" : s.slots.length < 2 ? "Add a bot or invite someone to play against." : new Set(s.slots.map(x => x.team)).size < 2 ? "Everyone is on the same team." : "";
  /** The seats after people came or went: those who left are out, newcomers take a free seat, or a bot's when it is full. */
  function seat(slots, here) {
    const ids = new Set(here.map(p => p.id)), out = slots.filter(s => s.bot || ids.has(s.id));
    for (const p of here) {
      if (out.some(s => s.id === p.id)) continue;
      if (out.length >= SEATS) { const i = out.findIndex(s => s.bot); if (i < 0) continue; out.splice(i, 1); }
      out.push({ id: p.id, name: p.name, bot: "", colour: freeColour(out), team: out.some(s => s.team === 1) && !out.some(s => s.team === 2) ? 2 : 1 });
    }
    return out;
  }

  const own = (o, k) => typeof k === "string" && Object.prototype.hasOwnProperty.call(o, k), tile = v => int(v, 0, Maps.N - 1), at = v => num(v, 0, Maps.N - .01);
  const IDS = new Set(["raze", "repair", "hold", "attack", "man", "move", "amove"]), MOST = 250;
  /** An order off the network, checked, or null. Whether it can be done is for the match to say. */
  function order(c) {
    if (!isObj(c)) return null;
    if (c.t === "build") return own(Sim.KINDS, c.k) && Sim.KINDS[c.k].b && Sim.KINDS[c.k].tab ? { t: "build", k: c.k, x: tile(c.x), y: tile(c.y) } : null;
    if (c.t === "wall") return { t: "wall", x: tile(c.x), y: tile(c.y), X: tile(c.X), Y: tile(c.Y) };
    if (c.t === "train" || c.t === "cancel") return own(Sim.KINDS, c.k) && !Sim.KINDS[c.k].b ? { t: c.t, k: c.k } : null;
    if (c.t === "food" || c.t === "tax") return { t: c.t, n: int(c.n, 0, 3) };
    if (c.t === "rally") return { t: "rally", x: at(c.x), y: at(c.y) };
    if (!IDS.has(c.t) || !Array.isArray(c.ids) || !c.ids.length || c.ids.length > MOST || !c.ids.every(i => Number.isInteger(i) && i > 0 && i < 1e9)) return null;
    const ids = [...new Set(c.ids)];   // one named twice would act twice
    if (c.t === "attack") return { t: "attack", ids, id: int(c.id, 0, 1e9) };
    return c.t === "raze" || c.t === "repair" || c.t === "hold" ? { t: c.t, ids } : { t: c.t, ids, x: at(c.x), y: at(c.y) };
  }

  const scheme = CrewRoom.make({
    prefix: "tidekeep", game: "Tidekeep", emoji: "\u{1F30A}", play: "siege",
    messages: {
      setup: m => setup(m),
      start: m => ({ ...setup(m), seed: int(m.seed, 0, 0xFFFFFFFF) }),
      team: m => ({ team: int(m.team, 1, SEATS) }),                                  // a guest picks their own side
      orders: m => { const c = (Array.isArray(m.c) ? m.c : []).slice(0, 20).map(order).filter(Boolean); return c.length ? { c } : null; },
      turn: m => ({ n: int(m.n, 1, 1e7), c: (Array.isArray(m.c) ? m.c : []).slice(0, 80).map(x => { if (!Array.isArray(x)) return null; const c = isObj(x[1]) && x[1].t === "left" ? { t: "left" } : order(x[1]); return c ? [int(x[0], 0, SEATS - 1), c] : null; }).filter(Boolean) }),
      sum: m => ({ n: int(m.n, 0, 1e7), h: int(m.h, 0, 0xFFFFFFFF) }),
      ended: () => ({}),
    },
  });
  return { ...scheme, COLOURS, MODES, GOODS, TIDES, PEACE, LEVELS, SEATS, MOST, freeColour, setup, problem, seat, order };
});
