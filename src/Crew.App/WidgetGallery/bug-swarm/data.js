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
    lead: { name: "Tech lead", start: "review", hp: 110, speed: 1, magnet: 1.2, cards: 4, unlock: "quests20", note: "Starts with code review. Picks from four upgrades instead of three." },
  };
  /** What unlocks a developer or weapon. quests: how many finished quests it takes (counted across runs). */
  const UNLOCKS = { survive5: "Survive 5 minutes in a run", boss: "Beat a boss", quests8: "Finish 8 quests", quests20: "Finish 20 quests" };
  const QUEST_UNLOCKS = { quests8: 8, quests20: 20 };

  /**
   * Weapons, levels 1 to 8: each level's numbers are the base times the level's step. kind says how it fights:
   * shot (aimed at the nearest bug), orbit (circles you), aura (hurts what's near), bounce (thrown, bounces between
   * bugs), strike (lands on a spot after a moment), pulse (a ring that grows from you and pushes bugs back), chain
   * (a zap that jumps from bug to bug).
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
    pager: {
      name: "Pager", kind: "chain", note: "A zap hits the nearest bug and jumps on to the next ones.",
      levels: [
        { dmg: 14, cd: 1.5, jumps: 2, range: 320, hop: 120 },
        { jumps: 3 }, { dmg: 18 }, { cd: 1.3 }, { jumps: 4 }, { dmg: 24 }, { hop: 150 }, { jumps: 6, dmg: 30 },
      ],
      unlock: "quests8",
    },
    retry: {
      name: "Retry loop", kind: "boomerang", note: "Thrown out, then comes back, hitting on both trips.",
      levels: [
        { dmg: 14, cd: 1.6, count: 1, range: 230, speed: 430 },
        { dmg: 18 }, { count: 2 }, { range: 270 }, { cd: 1.35 }, { dmg: 24 }, { count: 3 }, { dmg: 32, range: 310 },
      ],
    },
    gc: {
      name: "Garbage collector", kind: "trail", note: "Leaves puddles behind you that hurt bugs standing in them.",
      levels: [
        { dmg: 8, cd: 0.9, radius: 34, last: 2.5, tick: 0.4 },
        { dmg: 10 }, { radius: 40 }, { last: 3.2 }, { cd: 0.7 }, { dmg: 14 }, { radius: 48 }, { dmg: 18, last: 4 },
      ],
    },
    breakpoint: {
      name: "Breakpoint", kind: "snipe", note: "Hits the toughest bug in reach hard and stops it for a moment.",
      levels: [
        { dmg: 60, cd: 2.2, count: 1, range: 420, stun: 0.6 },
        { dmg: 75 }, { stun: 0.8 }, { cd: 1.9 }, { count: 2 }, { dmg: 100 }, { range: 500 }, { dmg: 130, stun: 1.1 },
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
    coverage: { name: "Test coverage", note: "Weapons hit 8% harder.", stat: "might", per: 0.08 },
    health: { name: "Health checks", note: "Heal half a point of health a second.", stat: "regen", per: 0.5 },
    balancer: { name: "Load balancer", note: "Take 7% less damage.", stat: "guard", per: -0.07 },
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
    incident: { name: "Incident bridge", from: "pager", with: "coffee", note: "Zaps jump twice as many times, further." },
    backoff: { name: "Exponential backoff", from: "retry", with: "desk", note: "Twice the loops, flying further out." },
    generational: { name: "Generational GC", from: "gc", with: "health", note: "Puddles twice as wide that last twice as long." },
    debugger: { name: "Debugger", from: "breakpoint", with: "coverage", note: "Stops two more of the toughest bugs, and for longer." },
  };

  /**
   * Bugs. From Jira: an epic is a boss, a task a mini-boss, a bug (and anything else) one of the swarm.
   * hp and dmg grow with the run (game.js); r is the size, speed in pixels a second, xp what it drops.
   * after: the share of the run before it turns up · weight: how often it comes once it does.
   * flaky: blinks out (can't be hit) part of the time · split: becomes two small ones when killed · grow: gets
   * bigger and tougher while it lives · dash: rushes in short bursts · ranged: keeps its distance and shoots ·
   * armor: takes that much less from every hit, and can't be pushed · orbit: circles in on you · spawn: drops more
   * bugs as it goes · teleport: jumps away when hit · charge: winds up, then rushes · rings: shoots rings of shots and
   * calls in bugs.
   */
  const BUGS = {
    swarm: { name: "Bug", hp: 10, dmg: 8, speed: 62, r: 9, xp: 1, weight: 6 },
    race: { name: "Race condition", hp: 9, dmg: 7, speed: 66, r: 8, xp: 2, dash: true, after: 0.08, weight: 2 },
    flaky: { name: "Flaky test", hp: 14, dmg: 8, speed: 70, r: 9, xp: 2, flaky: true, after: 0.12, weight: 2 },
    loop: { name: "Infinite loop", hp: 16, dmg: 8, speed: 82, r: 9, xp: 2, orbit: true, after: 0.18, weight: 2 },
    conflict: { name: "Merge conflict", hp: 26, dmg: 10, speed: 54, r: 12, xp: 3, split: true, after: 0.25, weight: 2 },
    nullptr: { name: "Null pointer", hp: 22, dmg: 6, speed: 58, r: 10, xp: 3, ranged: true, shot: 5, after: 0.3, weight: 1 },
    heisen: { name: "Heisenbug", hp: 24, dmg: 9, speed: 64, r: 10, xp: 3, teleport: true, after: 0.38, weight: 1.4 },
    leak: { name: "Memory leak", hp: 40, dmg: 12, speed: 40, r: 11, xp: 4, grow: true, after: 0.45, weight: 1.4 },
    deadlock: { name: "Deadlock", hp: 90, dmg: 14, speed: 34, r: 15, xp: 6, armor: 4, after: 0.5, weight: 1 },
    creep: { name: "Scope creep", hp: 70, dmg: 10, speed: 36, r: 14, xp: 6, spawn: true, after: 0.58, weight: 0.7 },
    shard: { name: "Conflict half", hp: 9, dmg: 6, speed: 80, r: 7, xp: 1 },
    miniboss: { name: "Task", hp: 320, dmg: 16, speed: 50, r: 22, xp: 25, big: true, charge: true },
    boss: { name: "Epic", hp: 3600, dmg: 28, speed: 44, r: 42, xp: 120, big: true, boss: true, rings: true, shot: 10 },
  };

  /** What the swarm is made of: the kinds come in as the run goes on (after: the share of the run). */
  const SWARM = ["swarm", "race", "flaky", "loop", "conflict", "nullptr", "heisen", "leak", "deadlock", "creep"];

  /**
   * Pickups lying on the map: walk over one to use it. They turn up every half minute or so near someone, and
   * mini-bosses drop one half the time. weight: how often each comes.
   */
  const PICKUPS = {
    pizza: { name: "Pizza", note: "Heals 40% of your health.", weight: 34 },
    sync: { name: "Sync", note: "Pulls every story point on the map to you.", weight: 26 },
    hotfix: { name: "Hotfix", note: "Hits every bug on the screen: the small ones die, the big ones lose a chunk.", weight: 24 },
    freeze: { name: "Code freeze", note: "Every bug stops for 4 seconds and can't hurt you.", weight: 16 },
  };

  /**
   * Upgrades bought between runs with credits (career.js), kept for good. ranks: how many times; cost: the first
   * rank, each next one costs that much more (100, 200, 300...); per: what a rank adds; needs: the priority you must
   * have unlocked first (0: from the start); icon: its icon (art.js); group: its section in the shop, in this order.
   */
  const UPGRADES = {
    // attack
    power: { group: "Attack", name: "Power", note: "Tools hit 5% harder a rank.", ranks: 5, cost: 160, per: 0.05, icon: "coverage" },
    focus: { group: "Attack", name: "Focus", note: "Tools fire 3% faster a rank.", ranks: 3, cost: 180, per: 0.03, icon: "coffee" },
    crit: { group: "Attack", name: "Precision", note: "3% chance a rank that a hit is critical: half again as hard.", ranks: 5, cost: 200, per: 0.03, icon: "crit" },
    brutal: { group: "Attack", name: "Brutality", note: "Critical hits 15% harder a rank.", ranks: 3, cost: 260, per: 0.15, needs: 1, icon: "brutal" },
    execute: { group: "Attack", name: "Finisher", note: "10% more damage a rank to bugs under 30% health.", ranks: 5, cost: 180, per: 0.1, icon: "execute" },
    apex: { group: "Attack", name: "Giant slayer", note: "6% more damage a rank to tasks and epics.", ranks: 5, cost: 220, per: 0.06, icon: "apex" },
    scope: { group: "Attack", name: "Scope", note: "Areas, rings and auras 4% bigger a rank.", ranks: 5, cost: 160, per: 0.04, icon: "scope" },
    knock: { group: "Attack", name: "Knockback", note: "Your hits push small bugs back 5 further a rank.", ranks: 3, cost: 150, per: 5, icon: "knock" },
    affliction: { group: "Attack", name: "Affliction", note: "Slows and stuns last 15% longer a rank.", ranks: 3, cost: 200, per: 0.15, icon: "affliction" },
    pierce: { group: "Attack", name: "Pierce", note: "Linter darts go through one more bug; rubber ducks bounce once more.", ranks: 1, cost: 1200, per: 1, needs: 1, icon: "pierce" },
    ricochet: { group: "Attack", name: "Ricochet", note: "10% chance a rank that a spent dart jumps on to the nearest bug.", ranks: 3, cost: 320, per: 0.1, needs: 1, icon: "ricochet" },
    // defence
    health: { group: "Defence", name: "Health", note: "10 more health a rank.", ranks: 5, cost: 120, per: 10, icon: "owners" },
    armor: { group: "Defence", name: "Armor", note: "Take 4% less damage a rank.", ranks: 3, cost: 200, per: 0.04, icon: "balancer" },
    recovery: { group: "Defence", name: "Recovery", note: "Heal 0.3 health a second a rank.", ranks: 5, cost: 150, per: 0.3, icon: "health" },
    vitalize: { group: "Defence", name: "Second wind", note: "Heal 3 health a rank at every level-up.", ranks: 5, cost: 140, per: 3, icon: "heal" },
    barrier: { group: "Defence", name: "Barrier", note: "A shield takes the first 10 damage a rank; it comes back after 8 seconds unhurt.", ranks: 3, cost: 350, per: 10, icon: "barrier" },
    evasion: { group: "Defence", name: "Evasion", note: "3% chance a rank to dodge a shot a bug fires at you.", ranks: 5, cost: 180, per: 0.03, icon: "evasion" },
    thorns: { group: "Defence", name: "Thorns", note: "Bugs touching you take 15 damage a second a rank.", ranks: 5, cost: 180, per: 15, icon: "thorns" },
    rollback: { group: "Defence", name: "Rollback", note: "Once a run, when you go down, get straight back up at half health.", ranks: 1, cost: 900, per: 1, needs: 2, icon: "retry" },
    mercy: { group: "Defence", name: "Panic button", note: "Once a run a rank, dropping under 20% health pushes the bugs back and keeps you safe for 2 seconds.", ranks: 3, cost: 500, per: 1, needs: 1, icon: "mercy" },
    // movement and pickups
    haste: { group: "Movement and pickups", name: "Speed", note: "Move 3% faster a rank.", ranks: 3, cost: 140, per: 0.03, icon: "desk" },
    impulse: { group: "Movement and pickups", name: "Momentum", note: "Each story point you pick up: 2% faster a rank for 3 seconds.", ranks: 5, cost: 150, per: 0.02, icon: "impulse" },
    reach: { group: "Movement and pickups", name: "Magnet", note: "Pull story points from 15% further a rank.", ranks: 3, cost: 100, per: 0.15, icon: "sync" },
    forage: { group: "Movement and pickups", name: "Forage", note: "15% more pickups lie about the map a rank.", ranks: 3, cost: 200, per: 0.15, icon: "pizza" },
    spoils: { group: "Movement and pickups", name: "Spoils", note: "Tasks and epics drop 20% more story points a rank.", ranks: 5, cost: 220, per: 0.2, icon: "spoils" },
    jackpot: { group: "Movement and pickups", name: "Jackpot", note: "5% chance a rank that a merged PR gives two upgrades.", ranks: 5, cost: 300, per: 0.05, needs: 1, icon: "jackpot" },
    // level-ups
    growth: { group: "Level-ups", name: "Growth", note: "5% more from every story point a rank.", ranks: 5, cost: 150, per: 0.05, icon: "growth" },
    headstart: { group: "Level-ups", name: "Head start", note: "Start each run a level higher a rank, with its card to pick.", ranks: 3, cost: 600, per: 1, needs: 2, icon: "headstart" },
    toolbox: { group: "Level-ups", name: "Toolbox", note: "Start each run with a second tool, picked at random.", ranks: 1, cost: 1000, per: 1, needs: 2, icon: "toolbox" },
    reroll: { group: "Level-ups", name: "Reroll", note: "Swap a level-up's cards for new ones: once a run a rank.", ranks: 3, cost: 300, per: 1, needs: 1, icon: "retry" },
    fourth: { group: "Level-ups", name: "Fourth card", note: "Level-ups offer four cards (a Tech lead already gets four).", ranks: 1, cost: 1500, per: 1, needs: 3, icon: "cards" },
    allround: { group: "Level-ups", name: "All-rounder", note: "3% more health, speed, damage and story points a rank.", ranks: 5, cost: 500, per: 0.03, needs: 3, icon: "allround" },
    // the career
    greed: { group: "Career", name: "Bonus", note: "10% more credits a rank.", ranks: 3, cost: 220, per: 0.1, icon: "coin" },
    quester: { group: "Career", name: "Overachiever", note: "Each finished quest pays 15 more credits a rank.", ranks: 3, cost: 150, per: 15, icon: "quester" },
    crunch: { group: "Career", name: "Crunch", note: "8% more story points and credits a rank, but take 5% more damage.", ranks: 3, cost: 400, per: 0.08, needs: 2, icon: "crunch" },
  };
  const PRIORITIES = [
    { name: "Low", hp: 0, dmg: 0, speed: 0, spawn: 0, score: 0, credits: 0 },
    { name: "Medium", hp: 0.3, dmg: 0.2, speed: 0.04, spawn: 0.15, score: 0.25, credits: 0.35 },
    { name: "High", hp: 0.65, dmg: 0.4, speed: 0.08, spawn: 0.3, score: 0.5, credits: 0.7, quest: 1 },
    { name: "Highest", hp: 1.1, dmg: 0.6, speed: 0.12, spawn: 0.45, score: 0.8, credits: 1.1, quest: 1 },
    { name: "Blocker", hp: 1.7, dmg: 0.85, speed: 0.16, spawn: 0.6, score: 1.2, credits: 1.6, quest: 1, minibosses: 0.6 },
  ];

  /** Ranks by your total score over every run: [from, title]. */
  const RANKS = [[0, "Intern"], [10000, "Junior"], [40000, "Mid-level"], [100000, "Senior"], [250000, "Staff"], [600000, "Principal"], [1200000, "Distinguished"], [2500000, "Fellow"]];

  /** Run lengths the host can pick, in minutes. 0: unlimited, no release; the run lasts until everyone is down. */
  const LENGTHS = [5, 10, 15, 20, 0];

  return { CHARACTERS, UNLOCKS, QUEST_UNLOCKS, WEAPONS, PASSIVES, MAX_WEAPON, MAX_PASSIVE, EVOLUTIONS, BUGS, SWARM, LENGTHS, PICKUPS, UPGRADES, PRIORITIES, RANKS };
});
