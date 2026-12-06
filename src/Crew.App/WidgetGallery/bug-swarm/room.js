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
  const tier = v => int(v, 0, D.PRIORITIES.length - 1);
  const grade = v => int(v, 0, D.RANKS.length - 1);
  // upgrades bought between runs: known ones only, each within its ranks
  const upgrades = v => { const out = {}; if (!isObj(v)) return out; for (const [id, u] of Object.entries(D.UPGRADES)) { const n = int(v[id], 0, u.ranks); if (n) out[id] = n; } return out; };
  const labels = v => (Array.isArray(v) ? v : []).slice(0, 300).map(l => isObj(l) && typeof l.key === "string" ? { key: str(l.key, 20), summary: str(l.summary, 80) } : null).filter(Boolean);
  // quest ids: short words (game.js checks them against its list)
  const questIds = v => (Array.isArray(v) ? v : []).filter(id => typeof id === "string" && /^[a-z]{2,16}$/.test(id)).slice(0, 8);
  const quests = v => (Array.isArray(v) ? v : []).slice(0, 8).map(e => isObj(e) && questIds([e.id]).length
    ? { id: e.id, n: int(e.n, 0, 1e6), goal: int(e.goal, 1, 1e6), state: int(e.state, 0, 2), daily: !!e.daily } : null).filter(Boolean);

  /** How a run went, checked: the end screen and the leaderboard line. */
  function result(m) {
    return {
      score: int(m.score, 0, 1e9), won: !!m.won, time: int(m.time, 0, 1e6), length: int(m.length, 60, 7200), endless: !!m.endless, tier: tier(m.tier), kills: int(m.kills, 0, 1e8), bosses: int(m.bosses, 0, 999),
      players: (Array.isArray(m.players) ? m.players : []).slice(0, CrewRoom.MAX).map(p => isObj(p) && account(p.id)
        ? { id: p.id, name: name(p.name), character: character(p.character), level: int(p.level, 1, 999), kills: int(p.kills, 0, 1e8), damage: int(p.damage, 0, 1e10), points: int(p.points, 0, 1e9), quests: quests(p.quests) } : null).filter(Boolean),
    };
  }

  /**
   * Bug Swarm's own messages (the shared ones are in crew-room.js): setup (the host's run length, sent as it
   * changes, with the priority) · start (when, the seed, the length and priority, the issue names enemies carry and
   * the day's quests) · input (a guest's position and heading) · pick (a guest takes a level-up card: up to four) ·
   * reroll (a guest swaps their cards) · snap (the run, 15 a second) · end (how it went). A player's profile: their
   * developer, what they unlocked, the day's quests they already finished, the upgrades they bought and their rank.
   */
  const scheme = CrewRoom.make({
    prefix: "bugswarm", game: "Bug Swarm", emoji: "\u{1FAB2}", play: "run",
    profile: v => ({ character: character(v.character), deploy: !!v.deploy, pager: !!v.pager, done: questIds(v.done), meta: upgrades(v.meta), grade: grade(v.grade) }),
    messages: {
      setup: m => ({ minutes: minutes(m.minutes), tier: tier(m.tier) }),
      start: m => ({ at: num(m.at, 0, 1e15), seed: int(m.seed, 1, 4294967295), minutes: minutes(m.minutes), tier: tier(m.tier), labels: labels(m.labels), daily: questIds(m.daily).slice(0, 3) }),
      input: m => ({ x: num(m.x, -1e7, 1e7), y: num(m.y, -1e7, 1e7), dx: num(m.dx, -1, 1), dy: num(m.dy, -1, 1) }),
      pick: m => ({ i: int(m.i, 0, 3) }),
      reroll: () => ({}),
      snap: m => ({ raw: m }),
      end: m => result(m),
    },
  });

  return { ...scheme, result, character, minutes, tier, grade, upgrades, questIds };
});
