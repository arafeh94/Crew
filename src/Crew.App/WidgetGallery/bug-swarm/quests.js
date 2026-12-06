// Bug Swarm's quests, without the page. Each player gets three a run: the first of the day's three they haven't
// finished today (daily(date, board): the same for everyone on the team that day), and two of their own rolled from
// the run's seed (a fight, a skill, a place or team quest: not the daily's kind). Done all three today: three of their
// own. Bounties: every few minutes a marked bug turns up near each player, to squash within 45 seconds. A finished
// quest or bounty gives a merged PR (an extra upgrade); a quest also heals a quarter. The page counts finished
// quests for unlocks.
// game.js calls setup, onKill, onRevive and tick. Loaded by index.html (window.BugSwarmQuests) and the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./data.js"));
  else root.BugSwarmQuests = make(root.BugSwarmData);
})(typeof self !== "undefined" ? self : this, function (D) {
  const BOUNTY_FIRST = 100, BOUNTY_EVERY = 180, BOUNTY_TIME = 45;
  const BOUNTY_NAMES = ["Hotfix needed", "Customer escalation", "Sev-2 in prod", "Broken build"];
  const PAIR_RANGE = 160, REVIVE_RANGE = 48;

  /**
   * The quests. kind: fight | skill | place | team (team ones only in team runs). goal(m): how many, for a run of m
   * minutes. text(n): what to do. secs: the goal is seconds. needs(s): only when the run allows it.
   */
  const QUESTS = {
    tickets: { name: "Close the tickets", kind: "fight", goal: m => Math.max(3, Math.round(m * 0.4)), text: n => `Squash ${n} bugs that carry a Jira key`, needs: s => s.issues.bugs.length > 0 },
    ci: { name: "Stabilise CI", kind: "fight", goal: m => m * 3, text: n => `Squash ${n} flaky tests` },
    unblock: { name: "Unblock the team", kind: "fight", goal: m => Math.max(3, Math.round(m * 0.6)), text: n => `Break ${n} deadlocks` },
    scope: { name: "Scope control", kind: "fight", goal: () => 1, text: () => "Kill a scope creep before its second batch of bugs" },
    dod: { name: "Definition of done", kind: "skill", goal: () => 1, text: () => "Beat a task within 30 seconds of it arriving" },
    noreg: { name: "No regressions", kind: "skill", secs: true, goal: m => m <= 5 ? 45 : 60, text: n => `Go ${n} seconds without taking damage` },
    nullsafe: { name: "Null-safe", kind: "skill", secs: true, goal: m => m <= 5 ? 60 : 120, text: n => `Take no enemy shot for ${n} seconds once they start shooting` },
    early: { name: "Ship it early", kind: "skill", goal: () => 1, text: () => "Combine a weapon before half time", needs: s => !s.endless && s.length >= 600 },
    review: { name: "Survive the review", kind: "skill", goal: () => 1, text: () => "Get through a Sprint review ring without going down" },
    fullstack: { name: "Full stack", kind: "skill", goal: m => m <= 5 ? 3 : 4, text: n => `Hold ${n} different weapons` },
    offsite: { name: "Offsite", kind: "place", goal: () => 3, text: () => "Visit a forest, a meadow and a rocky area" },
    summit: { name: "Summit", kind: "place", goal: () => 1, text: () => "Reach the foot of a mountain" },
    pair: { name: "Pair programming", kind: "team", secs: true, goal: m => m <= 5 ? 60 : 90, text: n => `Stay near a teammate for ${n} seconds`, needs: s => s.players.length > 1 },
    oncall: { name: "On call", kind: "team", goal: () => 1, text: () => "Revive a teammate", needs: s => s.players.length > 1 },
  };
  const IDS = Object.keys(QUESTS);
  // the day's quests work in any run, alone or in a team
  const DAILY = { fight: ["ci", "unblock", "scope"], skill: ["dod", "noreg", "nullsafe", "review", "fullstack"], place: ["offsite", "summit"] };

  const hashOf = str => { let h = 2166136261; for (const ch of String(str)) { h ^= ch.charCodeAt(0); h = Math.imul(h, 16777619) >>> 0; } return h >>> 0; };
  function rng(seed) {
    let s = seed >>> 0 || 1;
    return () => { s = (s + 0x6d2b79f5) >>> 0; let t = s; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  }
  const pickFrom = (r, list) => list.length ? list[Math.floor(r() * list.length)] : null;

  /** The day's three quests (date "2026-12-06", board: the team's Bug Swarm task): one each of fight, skill, place. */
  function daily(date, board) {
    const r = rng(hashOf(`${date}|${board || ""}`));
    return [pickFrom(r, DAILY.fight), pickFrom(r, DAILY.skill), pickFrom(r, DAILY.place)];
  }

  const minutesOf = s => Math.round(s.length / 60);
  const entry = (s, id, isDaily) => ({ id, n: 0, goal: QUESTS[id].goal(minutesOf(s)), state: 0, daily: !!isDaily });
  const usable = (s, id) => !QUESTS[id].needs || QUESTS[id].needs(s);

  /** A player's three for the run, none of them one of the day's. */
  /** A player's own quests: one of each kind but avoid (the daily's), at most count. */
  function roll(s, index, skip, count, avoid) {
    const r = rng((s.seed ^ Math.imul(index + 1, 0x9e3779b9)) >>> 0);
    const of = kinds => IDS.filter(id => kinds.includes(QUESTS[id].kind) && usable(s, id) && !skip.includes(id));
    const out = [];
    for (const kinds of [["fight"], ["skill"], s.players.length > 1 ? ["place", "team"] : ["place"]]) {
      if (out.length >= count || (avoid && kinds.includes(avoid))) continue;
      const id = pickFrom(r, of(kinds).filter(x => !out.includes(x)));
      if (id) out.push(id);
    }
    // more than one of each kind (a higher priority asks for more): the rest from any kind
    while (out.length < count) {
      const id = pickFrom(r, IDS.filter(x => usable(s, x) && !skip.includes(x) && !out.includes(x) && !(avoid && QUESTS[x].kind === avoid)));
      if (!id) break;
      out.push(id);
    }
    return out;
  }

  /**
   * Gives every player their quests. o.daily: the day's ids (from the host) · o.players[i].done: the day's ids that
   * player already finished today.
   */
  function setup(s, o) {
    s.daily = (Array.isArray(o.daily) ? o.daily : []).filter(id => QUESTS[id] && usable(s, id)).slice(0, 3);
    s.nextBounty = BOUNTY_FIRST; s.bounties = 0; s.ticks = 0;
    s.players.forEach((p, i) => {
      const done = new Set((o.players && o.players[i] && Array.isArray(o.players[i].done) ? o.players[i].done : []).map(String));
      const today = s.daily.find(id => !done.has(id));
      // from High priority, one more of your own
      const more = (D.PRIORITIES[s.tier || 0] || {}).quest || 0;
      p.quests = roll(s, i, s.daily, (today ? 2 : 3) + more, today && QUESTS[today].kind).map(id => entry(s, id, false));
      if (today) p.quests.push(entry(s, today, true));
      p.q = { biomes: new Set(), pair: 0, reviewed: null };
      p.bounty = null;
    });
  }

  function finish(s, p, e) {
    e.state = 1; e.n = e.goal;
    p.pending++;
    p.hp = Math.min(p.maxHp, p.hp + p.maxHp * 0.25);
    s.events.push({ k: "quest", id: p.id, q: e.id, daily: e.daily });
  }
  /** Adds to a quest's count. */
  function bump(s, p, id, by) {
    for (const e of p.quests || []) if (e.id === id && e.state === 0) { e.n = Math.min(e.goal, e.n + (by || 1)); if (e.n >= e.goal) finish(s, p, e); }
  }
  /** Sets a quest's count (seconds and "how many now" quests); it never goes back. */
  function reach(s, p, id, v) {
    for (const e of p.quests || []) if (e.id === id && e.state === 0) { e.n = Math.max(e.n, Math.min(e.goal, Math.floor(v))); if (e.n >= e.goal) finish(s, p, e); }
  }
  function fail(p, id) { for (const e of p.quests || []) if (e.id === id && e.state === 0) e.state = 2; }
  const has = (p, id) => (p.quests || []).some(e => e.id === id && e.state === 0);

  /** Bug b was killed (by player p, or nothing). */
  function onKill(s, b, p) {
    if (b.bounty) {
      const o = s.players.find(x => x.id === b.bounty);
      if (o && o.bounty && o.bounty.id === b.id) { o.bounty = null; o.pending++; s.events.push({ k: "bounty", id: o.id, state: 1 }); }
    }
    if (!p) return;
    const k = D.BUGS[b.kind];
    if (b.key && !k.big && !b.bounty) bump(s, p, "tickets");
    if (b.kind === "flaky") bump(s, p, "ci");
    if (b.kind === "deadlock") bump(s, p, "unblock");
    if (b.kind === "creep" && (b.batches || 0) < 2) bump(s, p, "scope");
    if (b.kind === "miniboss" && s.t - b.born <= 30) bump(s, p, "dod");
  }

  /** Player p got back up: whoever stood beside them was on call. */
  function onRevive(s, p) {
    for (const o of s.players) if (o !== p && o.alive && (o.x - p.x) ** 2 + (o.y - p.y) ** 2 <= REVIVE_RANGE ** 2) bump(s, o, "oncall");
  }

  /** Every step: the time and place quests, and bounties. h: {spawn(s, kind, at, label), DT}. */
  function tick(s, h) {
    s.ticks++;
    const slow = s.ticks % 15 === 0, half = s.t / s.length > 0.5;
    for (const p of s.players) {
      if (!p.quests) continue;
      if (s.lastWave != null && s.t - s.lastWave >= 25 && p.q.reviewed !== s.lastWave) {
        p.q.reviewed = s.lastWave;
        if (p.alive && (p.downAt ?? -9) < s.lastWave) bump(s, p, "review");
      }
      if (has(p, "early")) { if (Object.keys(p.evolved).length) bump(s, p, "early"); else if (half) fail(p, "early"); }
      if (!p.alive) continue;
      reach(s, p, "noreg", s.t - Math.max(p.hurtAt ?? -9, 0));
      if (s.firstFoe != null) reach(s, p, "nullsafe", s.t - Math.max(p.shotAt ?? -9, s.firstFoe));
      reach(s, p, "fullstack", Object.keys(p.weapons).length);
      if (has(p, "pair") && s.players.some(o => o !== p && o.alive && (o.x - p.x) ** 2 + (o.y - p.y) ** 2 <= PAIR_RANGE ** 2)) { p.q.pair += h.DT; reach(s, p, "pair", p.q.pair); }
      if (slow && s.world) {
        if (has(p, "offsite")) { p.q.biomes.add(s.world.biome(p.x, p.y)); reach(s, p, "offsite", p.q.biomes.size); }
        if (has(p, "summit") && s.world.near(p.x, p.y, 60).some(o => o.type === "mountain")) bump(s, p, "summit");
      }
    }
    bounties(s, h);
  }

  function bounties(s, h) {
    for (const p of s.players) {
      if (!p.bounty || s.t <= p.bounty.until) continue;
      const b = s.bugs.find(x => x.id === p.bounty.id);
      if (b) b.bounty = null;
      p.bounty = null;
      s.events.push({ k: "bounty", id: p.id, state: 2 });
    }
    if (s.t < s.nextBounty || s.t >= s.length) return;
    s.nextBounty += BOUNTY_EVERY;
    const f = Math.min(1, s.t / s.length), kinds = D.SWARM.filter(k => (D.BUGS[k].after || 0) <= f && !D.BUGS[k].spawn);
    for (const p of s.players) {
      if (!p.alive || p.bounty || !p.quests) continue;
      const r = rng((s.seed ^ hashOf(p.id) ^ Math.imul(s.bounties + 1, 0x85ebca6b)) >>> 0);
      const a = r() * Math.PI * 2, at = { x: p.x + Math.cos(a) * 460, y: p.y + Math.sin(a) * 460 };
      const bugs = s.issues.bugs, label = bugs.length ? bugs[s.bounties % bugs.length] : { key: "", summary: BOUNTY_NAMES[s.bounties % BOUNTY_NAMES.length] };
      s.bounties++;
      const b = h.spawn(s, pickFrom(r, kinds) || "swarm", at, label);
      b.hp = b.maxHp = b.maxHp * 8; b.r += 4; b.xp *= 4; b.bounty = p.id;
      p.bounty = { id: b.id, until: s.t + BOUNTY_TIME };
      s.events.push({ k: "bounty", id: p.id, state: 0, key: label.key, summary: label.summary });
    }
  }

  /** How a quest reads: "Squash 30 flaky tests". */
  const describe = e => QUESTS[e.id] ? QUESTS[e.id].text(e.goal) : "";

  return { QUESTS, IDS, BOUNTY_TIME, daily, setup, onKill, onRevive, tick, describe };
});
