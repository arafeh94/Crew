// Bug Swarm's numbers, without the page: the developers you play, their weapons and upgrades, what two of them
// combine into, and the bugs. Everything here is plain data the simulation (game.js) reads; no Jira, no drawing.
// Loaded by index.html (window.BugSwarmData) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.BugSwarmData = make();
})(typeof self !== "undefined" ? self : this, function () {
  /** The developers. start: the weapon they begin with. unlock: null (from the start) or what unlocks them. */
  const CHARACTERS = {
    frontend: { name: "Frontend dev", start: "linter", hp: 100, speed: 1.15, magnet: 1, unlock: null, note: "Starts with the linter. Moves faster." },
    backend: { name: "Backend dev", start: "migration", hp: 130, speed: 1, magnet: 1, unlock: null, note: "Starts with the migration wave. More health." },
    qa: { name: "QA", start: "tests", hp: 100, speed: 1, magnet: 1, unlock: "survive5", note: "Starts with unit tests. Sees bugs coming from off screen." },
    devops: { name: "DevOps", start: "deploy", hp: 100, speed: 1, magnet: 1.6, unlock: "boss", note: "Starts with deploy strikes. Pulls story points from further away." },
  };
  const UNLOCKS = { survive5: "Survive 5 minutes in a run", boss: "Beat a boss" };

  /**
   * Weapons, levels 1 to 8: each level's numbers are the base times the level's step. kind says how it fights:
   * shot (aimed at the nearest bug), orbit (circles you), aura (hurts what's near), bounce (thrown, bounces between
   * bugs), strike (lands on a spot after a moment), pulse (a ring that grows from you and pushes bugs back).
   */
  const WEAPONS = {
    linter: {
      name: "Linter", kind: "shot", note: "Fires at the nearest bug.",
      levels: [
        { dmg: 12, cd: 0.6, count: 1, pierce: 2, speed: 460 },
        { count: 2 }, { dmg: 16 }, { cd: 0.5 }, { count: 3 }, { pierce: 3 }, { dmg: 22 }, { count: 4, cd: 0.42 },
      ],
    },
    tests: {
      name: "Unit tests", kind: "orbit", note: "Tests circle you and hit whatever they touch.",
      levels: [
        { dmg: 11, count: 3, radius: 85, spin: 3.4, size: 11 },
        { count: 4 }, { dmg: 15 }, { radius: 100 }, { count: 5 }, { spin: 4.2 }, { dmg: 20 }, { count: 6, radius: 115 },
      ],
    },
    review: {
      name: "Code review", kind: "aura", note: "Hurts every bug near you, all the time.",
      levels: [
        { dmg: 7, radius: 80, tick: 0.45 },
        { radius: 80 }, { dmg: 7 }, { radius: 92 }, { tick: 0.42 }, { dmg: 10 }, { radius: 108 }, { dmg: 13, tick: 0.35 },
      ],
    },
    duck: {
      name: "Rubber duck", kind: "bounce", note: "Thrown at a bug; bounces on to the next ones.",
      levels: [
        { dmg: 16, cd: 1.2, count: 1, bounces: 3, speed: 380 },
        { bounces: 4 }, { dmg: 18 }, { count: 2 }, { cd: 1.35 }, { bounces: 6 }, { dmg: 24 }, { count: 3, bounces: 7 },
      ],
    },
    deploy: {
      name: "Deploy strike", kind: "strike", note: "Lands on a bug near you after a moment and hits all around it.",
      levels: [
        { dmg: 24, cd: 2.6, count: 1, radius: 50, delay: 0.6 },
        { dmg: 30 }, { count: 2 }, { radius: 58 }, { cd: 2.2 }, { dmg: 40 }, { count: 3 }, { dmg: 52, radius: 66 },
      ],
      unlock: "boss",
    },
    migration: {
      name: "Migration wave", kind: "pulse", note: "A ring grows from you, hurting bugs and pushing them back.",
      levels: [
        { dmg: 11, cd: 2.4, radius: 130, push: 50, speed: 280 },
        { dmg: 15 }, { radius: 150 }, { cd: 2.1 }, { push: 80 }, { dmg: 20 }, { radius: 170 }, { dmg: 27, cd: 1.8 },
      ],
    },
  };

  /** Upgrades you carry, levels 1 to 5: each level adds `per` to the stat. */
  const PASSIVES = {
    coffee: { name: "Coffee", note: "Weapons fire 8% faster.", stat: "cooldown", per: -0.08 },
    desk: { name: "Standing desk", note: "Move 8% faster.", stat: "speed", per: 0.08 },
    monitor: { name: "Second monitor", note: "Weapons reach 10% further.", stat: "area", per: 0.1 },
    docs: { name: "Documentation", note: "Pull story points from 25% further; 5% more from each.", stat: "magnet", per: 0.25 },
    owners: { name: "Code owners", note: "20 more health.", stat: "hp", per: 20 },
  };
  const MAX_WEAPON = 8, MAX_PASSIVE = 5;

  /** A weapon at level 8 with this upgrade (any level) combines into a stronger one, offered as a level-up card. */
  const EVOLUTIONS = {
    analysis: { name: "Static analysis", from: "linter", with: "monitor", note: "The linter pierces everything and fires twice as many." },
    pipeline: { name: "Test pipeline", from: "tests", with: "coffee", note: "Twice the tests, spinning faster." },
    pairing: { name: "Pair review", from: "review", with: "docs", note: "A wider review that also slows bugs down." },
    army: { name: "Duck army", from: "duck", with: "desk", note: "Ducks that never stop bouncing." },
    bluegreen: { name: "Blue-green deploy", from: "deploy", with: "owners", note: "Strikes land in pairs, twice as wide." },
    bigbang: { name: "Big-bang migration", from: "migration", with: "monitor", note: "A ring that fills the screen." },
  };

  /**
   * Bugs. From Jira: an epic is a boss, a task a mini-boss, a bug (and anything else) one of the swarm.
   * hp and dmg grow with the run (game.js); r is the size, speed in pixels a second, xp what it drops.
   * flaky: blinks out (can't be hit) part of the time · split: becomes two small ones when killed · grow: gets
   * bigger and tougher while it lives.
   */
  const BUGS = {
    swarm: { name: "Bug", hp: 10, dmg: 8, speed: 62, r: 9, xp: 1 },
    flaky: { name: "Flaky test", hp: 14, dmg: 8, speed: 70, r: 9, xp: 2, flaky: true, after: 0.12 },
    conflict: { name: "Merge conflict", hp: 26, dmg: 10, speed: 54, r: 12, xp: 3, split: true, after: 0.25 },
    leak: { name: "Memory leak", hp: 40, dmg: 12, speed: 40, r: 11, xp: 4, grow: true, after: 0.45 },
    shard: { name: "Conflict half", hp: 9, dmg: 6, speed: 80, r: 7, xp: 1 },
    miniboss: { name: "Task", hp: 320, dmg: 16, speed: 50, r: 22, xp: 25, big: true },
    boss: { name: "Epic", hp: 3600, dmg: 28, speed: 44, r: 42, xp: 120, big: true, boss: true },
  };

  /** What the swarm is made of: the kinds come in as the run goes on (after: the share of the run). */
  const SWARM = ["swarm", "flaky", "conflict", "leak"];

  /** Run lengths the host can pick, in minutes. */
  const LENGTHS = [5, 10, 15, 20];

  return { CHARACTERS, UNLOCKS, WEAPONS, PASSIVES, MAX_WEAPON, MAX_PASSIVE, EVOLUTIONS, BUGS, SWARM, LENGTHS };
});
