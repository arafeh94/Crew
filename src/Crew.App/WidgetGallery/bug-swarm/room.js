// Bug Swarm team runs, without the page: the shared scheme (crew-room.js: what is stored on the team's Bug Swarm
// task, joining, invites, the lobby) with Bug Swarm's own keys and messages. The host's Crew runs the game;
// guests send where they are and which cards they pick, and draw the snapshots the host sends (net.js).
// Loaded by index.html (window.BugSwarmRoom, after crew-room.js and data.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./crew-room.js"), require("./data.js"));
  else root.BugSwarmRoom = make(root.CrewRoom, root.BugSwarmData);
})(typeof self !== "undefined" ? self : this, function (CrewRoom, D) {
  const { str, num, int, isObj, account, name } = CrewRoom.check;
  const character = v => typeof v === "string" && Object.prototype.hasOwnProperty.call(D.CHARACTERS, v) ? v : "frontend";
  const minutes = v => D.LENGTHS.includes(Number(v)) ? Number(v) : 10;
  const labels = v => (Array.isArray(v) ? v : []).slice(0, 300).map(l => isObj(l) && typeof l.key === "string" ? { key: str(l.key, 20), summary: str(l.summary, 80) } : null).filter(Boolean);

  /** How a run went, checked: the end screen and the leaderboard line. */
  function result(m) {
    return {
      score: int(m.score, 0, 1e9), won: !!m.won, time: int(m.time, 0, 7200), length: int(m.length, 60, 7200), kills: int(m.kills, 0, 1e8), bosses: int(m.bosses, 0, 99),
      players: (Array.isArray(m.players) ? m.players : []).slice(0, CrewRoom.MAX).map(p => isObj(p) && account(p.id)
        ? { id: p.id, name: name(p.name), character: character(p.character), level: int(p.level, 1, 999), kills: int(p.kills, 0, 1e8), damage: int(p.damage, 0, 1e10) } : null).filter(Boolean),
    };
  }

  /**
   * Bug Swarm's own messages (the shared ones are in crew-room.js): setup (the host's run length, sent as it
   * changes) · start (when, the seed, the length and the issue names enemies carry) · input (a guest's position and
   * heading) · pick (a guest takes a level-up card) · snap (the run, 15 a second) · end (how it went).
   */
  const scheme = CrewRoom.make({
    prefix: "bugswarm", game: "Bug Swarm", emoji: "\u{1FAB2}", play: "run",
    profile: v => ({ character: character(v.character), deploy: !!v.deploy }),
    messages: {
      setup: m => ({ minutes: minutes(m.minutes) }),
      start: m => ({ at: num(m.at, 0, 1e15), seed: int(m.seed, 1, 4294967295), minutes: minutes(m.minutes), labels: labels(m.labels) }),
      input: m => ({ x: num(m.x, -1e7, 1e7), y: num(m.y, -1e7, 1e7), dx: num(m.dx, -1, 1), dy: num(m.dy, -1, 1) }),
      pick: m => ({ i: int(m.i, 0, 2) }),
      snap: m => ({ raw: m }),
      end: m => result(m),
    },
  });

  return { ...scheme, result, character, minutes };
});
