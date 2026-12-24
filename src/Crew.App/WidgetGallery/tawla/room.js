// Tawla's live matches, without the page: the shared rooms (crew-room.js) with Tawla's own messages. Both players
// throw the same dice (from the match's seed) and check every move they are sent against the rules.
// Loaded by index.html (window.TawlaRoom, after crew-room.js and rules.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./crew-room.js"), require("./rules.js"));
  else root.TawlaRoom = make(root.CrewRoom, root.TawlaRules);
})(typeof self !== "undefined" ? self : this, function (CrewRoom, T) {
  const TO = [1, 3, 5, 7], CLOCK = [0, 30, 60];
  const setup = m => ({ game: T.GAMES[m.game] ? m.game : "mahbusa", to: TO.includes(m.to) ? m.to : 5, clock: CLOCK.includes(m.clock) ? m.clock : 60 });
  const scheme = CrewRoom.make({
    prefix: "tawla", game: "Tawla", emoji: "\u{1F3B2}", play: "game",
    messages: {
      start: (m, c) => ({ ...setup(m), seed: c.int(m.seed, 0, 0xFFFFFFFF) }),
      turn: (m, c) => Array.isArray(m.steps) && m.steps.length <= 4 && m.steps.every(x => Array.isArray(x) && x.length === 2)
        ? { g: c.int(m.g, 0, 1e4), n: c.int(m.n, 0, 1e5), steps: m.steps.map(x => [c.int(x[0], 1, 25), c.int(x[1], 1, 6)]) } : null,
      resign: () => ({}),
    },
  });
  return { ...scheme, TO, CLOCK, setup };
});
