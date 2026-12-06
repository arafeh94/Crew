// Bug Swarm's simulation, without the page: developers move, their weapons fire by themselves, bugs swarm in from
// all sides and get tougher as the run goes on. A fixed step (30 a second) and a seeded random, so a run can be
// replayed in the node tests. In a team run only the host's Crew runs it (guests send where they're heading and
// draw what the host sends: net.js). Your team's Jira issues are the enemies: an epic is a boss, a task a
// mini-boss, a bug (or anything else) one of the swarm. Nothing here writes to Jira.
// The map (world.js) has trees, rocks and mountains that players and most bugs go round; bosses walk through.
// Loaded by index.html (window.BugSwarm, after data.js and world.js) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./data.js"), require("./world.js"), require("./quests.js"));
  else root.BugSwarm = make(root.BugSwarmData, root.BugSwarmWorld, root.BugSwarmQuests);
})(typeof self !== "undefined" ? self : this, function (D, W, Q) {
  const DT = 1 / 30;
  const BASE_SPEED = 140, BASE_MAGNET = 60, PICKUP = 18, TOUCH = 14;
  const SPAWN_MIN = 620, SPAWN_MAX = 720, FAR = 1150, MAX_BUGS = 320, MAX_GEMS = 260, CELL = 80;
  const REVIVE_TIME = 3, REVIVE_RANGE = 48, MINIBOSS_EVERY = 60, MINIBOSS_FIRST = 45, PLAYER_R = 12;
  const MAX_FOES = 220, WAVES = [0.3, 0.75];
  // unlimited runs: they ramp like a 20-minute run and keep getting harder up to three times that (an hour);
  // an epic every 10 minutes, a sprint review every 9 after the first
  // pickups lie about the map: the map is cut into squares of PICKUP_SQUARE, and each holds one with PICKUP_CHANCE (the
  // seed decides, so a square always holds the same), none within PICKUP_CLEAR of the start; a square is laid out when a
  // player comes within PICKUP_SIGHT of it. They stay until someone walks over them.
  const PICKUP_SQUARE = 900, PICKUP_CHANCE = 0.33, PICKUP_CLEAR = 320, PICKUP_SIGHT = 1100;
  const PICKUP_REACH = 30, HOTFIX_RANGE = 760, FREEZE = 4;
  // a level-up: at most one from one pickup, and what's left over is at most this share of the next level
  const XP_CARRY = 0.5;
  // lasting upgrades: a critical hit's damage, the barrier's wait, Panic button (under this share of health: safe
  // this long, bugs this close pushed this far), Thorns' beat, Momentum's length, Finisher's line
  // standing still: staying within CAMP_RANGE for more than CAMP_AFTER seconds builds up over CAMP_RAMP; at full, the
  // swarm comes CAMP_SPAWN more often (most of it for you) and bites CAMP_BITE harder
  const CAMP_RANGE = 180, CAMP_AFTER = 6, CAMP_RAMP = 12, CAMP_SPAWN = 1.5, CAMP_BITE = 0.8;
  const CRIT = 1.5, BARRIER_WAIT = 8, MERCY_AT = 0.2, MERCY_SAFE = 2, MERCY_RANGE = 170, MERCY_PUSH = 130, THORNS_TICK = 0.5, RUSH = 3, LOW = 0.3;
  const ENDLESS_RAMP = 1200, ENDLESS_TOP = 3, ENDLESS_BOSS = 600, ENDLESS_WAVE = 540;
  // Without Jira (or no open epics/tasks), the bosses still come, with made-up names and no key.
  const FALLBACK = { epics: [{ key: "", summary: "Legacy monolith" }, { key: "", summary: "Big rewrite" }], tasks: [{ key: "", summary: "Prod incident" }], bugs: [] };

  /** A seeded random in [0, 1) (mulberry32): the run's state holds its seed, so a run replays the same. */
  function rand(s) {
    s.rng = (s.rng + 0x6d2b79f5) >>> 0;
    let t = s.rng;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  }
  const pickOf = (s, list) => list[Math.floor(rand(s) * list.length)];
  const dist2 = (a, b) => (a.x - b.x) ** 2 + (a.y - b.y) ** 2;

  /** The issues the enemies come from, checked: {epics, tasks, bugs}: [{key, summary}]. */
  function issuesOf(v) {
    const clean = list => (Array.isArray(list) ? list : []).filter(i => i && typeof i.key === "string" && i.key)
      .map(i => ({ key: i.key.slice(0, 20), summary: String(i.summary || "").slice(0, 80) })).slice(0, 200);
    const out = { epics: clean(v && v.epics), tasks: clean(v && v.tasks), bugs: clean(v && v.bugs) };
    if (!out.epics.length) out.epics = FALLBACK.epics;
    if (!out.tasks.length) out.tasks = FALLBACK.tasks;
    return out;
  }

  /**
   * A new run. o: {seed, length (seconds), players: [{id, name, character, unlocked: {deploy, pager}, done: the
   * day's quests they already finished}], issues: {epics, tasks, bugs}, unlocked: {deploy} (for everyone), daily:
   * the day's quest ids (quests.js), tier: the priority (data.js PRIORITIES)}. A player may bring meta: the upgrades
   * they bought between runs ({id: rank}, data.js UPGRADES). The players stand around the middle.
   */
  function create(o) {
    const s = {
      // endless: no release; length is then only the pace (it ramps like a run of that length, then keeps going)
      t: 0, rng: (o.seed >>> 0) || 1, seed: (o.seed >>> 0) || 1, length: o.endless ? ENDLESS_RAMP : Math.max(60, Number(o.length) || 600), endless: !!o.endless, nextId: 1,
      tier: Math.max(0, Math.min(D.PRIORITIES.length - 1, Math.floor(Number(o.tier)) || 0)),
      players: [], bugs: [], shots: [], foes: [], gems: [], events: [], issues: issuesOf(o.issues), waves: 0, squares: o.pickups === false ? null : new Set(), frozenUntil: -1,
      unlocked: { deploy: !!(o.unlocked && o.unlocked.deploy) }, world: null,
      spawnDebt: 0, nextMiniboss: MINIBOSS_FIRST, bossesSpawned: 0, named: 0,
      kills: 0, bossKills: 0, minibossKills: 0, over: false, won: false, grid: null,
    };
    (o.players || []).slice(0, 4).forEach((p, i, all) => {
      const c = D.CHARACTERS[p.character] || D.CHARACTERS.frontend;
      const a = (i / Math.max(1, all.length)) * Math.PI * 2;
      const player = {
        id: p.id, name: String(p.name || "Player").slice(0, 40), character: D.CHARACTERS[p.character] ? p.character : "frontend",
        x: all.length > 1 ? Math.cos(a) * 40 : 0, y: all.length > 1 ? Math.sin(a) * 40 : 0, dx: 0, dy: 0, face: 1,
        hp: c.hp, maxHp: c.hp, alive: true, revive: 0, hurtAt: -9, xp: 0, level: 1, pending: 0, choices: null,
        weapons: { [c.start]: 1 }, passives: {}, evolved: {}, timers: {}, kills: 0, damage: 0, points: 0, meta: metaOf(p.meta),
        unlocked: { deploy: s.unlocked.deploy || !!(p.unlocked && p.unlocked.deploy), pager: !!(p.unlocked && p.unlocked.pager) },
      };
      const m = player.meta;
      if (m.toolbox) {
        const tools = Object.keys(D.WEAPONS).filter(id => id !== c.start && (!D.WEAPONS[id].unlock || player.unlocked[id]));
        if (tools.length) player.weapons[tools[Math.floor(rand(s) * tools.length)]] = 1;
      }
      if (m.headstart) { player.level += m.headstart; player.pending += m.headstart; }
      player.hp = player.maxHp = stats(player).maxHp;
      player.rerolls = m.reroll || 0; player.lives = m.rollback || 0; player.mercy = m.mercy || 0;
      player.shieldMax = player.shield = (m.barrier || 0) * D.UPGRADES.barrier.per;
      s.players.push(player);
    });
    s.world = W.make(s.seed);
    mapPickups(s);
    Q.setup(s, o);
    return s;
  }

  const playerCount = s => Math.max(1, s.players.length);
  /** How far into the run, 0..1; an unlimited run keeps climbing after its ramp, up to ENDLESS_TOP. */
  const progress = s => Math.min(s.endless ? ENDLESS_TOP : 1, s.t / s.length);
  const xpNeeded = level => 4 + (level - 1) * 6 + Math.floor(level ** 1.65);

  /** Upgrades bought between runs, checked: {id: rank} within each one's ranks. */
  function metaOf(raw) {
    const out = {};
    if (!raw || typeof raw !== "object") return out;
    for (const [id, u] of Object.entries(D.UPGRADES)) { const n = Math.max(0, Math.min(u.ranks, Math.floor(Number(raw[id])) || 0)); if (n) out[id] = n; }
    return out;
  }

  /** What player p's lasting upgrade id adds: its ranks × its per (0 without it). */
  const meta = (p, id) => ((p && p.meta && p.meta[id]) || 0) * D.UPGRADES[id].per;

  /** A player's stats with their upgrades: this run's perks, and what they bought between runs. */
  function stats(p) {
    const c = D.CHARACTERS[p.character], lv = id => p.passives[id] || 0, m = id => meta(p, id), all = 1 + m("allround");
    return {
      speed: BASE_SPEED * c.speed * (1 + lv("desk") * D.PASSIVES.desk.per) * (1 + m("haste")) * all,
      magnet: BASE_MAGNET * c.magnet * (1 + lv("docs") * D.PASSIVES.docs.per) * (1 + m("reach")),
      xp: (1 + lv("docs") * 0.05) * (1 + m("growth")) * all * (1 + m("crunch")),
      cooldown: Math.max(0.4, (1 + lv("coffee") * D.PASSIVES.coffee.per) * (1 - m("focus"))),
      area: (1 + lv("monitor") * D.PASSIVES.monitor.per) * (1 + m("scope")),
      maxHp: (c.hp + lv("owners") * D.PASSIVES.owners.per + m("health")) * all,
      might: (1 + lv("coverage") * D.PASSIVES.coverage.per) * (1 + m("power")) * all,
      regen: lv("health") * D.PASSIVES.health.per + m("recovery"),
      guard: Math.max(0.4, (1 + lv("balancer") * D.PASSIVES.balancer.per) * (1 - m("armor"))) * (1 + (p.meta && p.meta.crunch || 0) * 0.05),
      crit: m("crit"), critDmg: CRIT + m("brutal"),
    };
  }

  /** A weapon's numbers at a level, with the player's upgrades and its combined form when they have it. */
  function weaponStats(id, level, p) {
    const w = D.WEAPONS[id], out = {};
    for (let i = 0; i < Math.min(level, w.levels.length); i++) Object.assign(out, w.levels[i]);
    const st = p ? stats(p) : { cooldown: 1, area: 1, might: 1 };
    if (out.dmg) out.dmg *= st.might;
    if (out.cd) out.cd *= st.cooldown;
    if (out.tick) out.tick *= st.cooldown;
    if (out.radius) out.radius *= st.area;
    if (out.size) out.size *= st.area;
    if (p && p.meta && p.meta.pierce) { if (out.pierce) out.pierce += p.meta.pierce; if (out.bounces) out.bounces += p.meta.pierce; }
    if (out.stun) out.stun *= 1 + meta(p, "affliction");
    const ev = p ? p.evolved : {};
    if (id === "linter" && ev.analysis) { out.pierce = 99; out.count *= 2; }
    if (id === "tests" && ev.pipeline) { out.count *= 2; out.spin *= 1.5; }
    if (id === "review" && ev.pairing) { out.radius *= 1.3; out.slow = true; }
    if (id === "duck" && ev.army) { out.bounces = 30; out.count += 1; }
    if (id === "deploy" && ev.bluegreen) { out.count *= 2; out.radius *= 2; }
    if (id === "migration" && ev.bigbang) { out.radius *= 2.5; }
    if (id === "pager" && ev.incident) { out.jumps *= 2; out.hop *= 1.4; }
    if (id === "retry" && ev.backoff) { out.count *= 2; out.range *= 1.5; }
    if (id === "gc" && ev.generational) { out.radius *= 2; out.last *= 2; }
    if (id === "breakpoint" && ev.debugger) { out.count += 2; out.stun *= 1.5; }
    return out;
  }

  // ---------- the grid: which bugs are near a point, without checking every bug

  function buildGrid(s) {
    const g = new Map();
    for (const b of s.bugs) {
      if (b.dead) continue;
      const k = Math.floor(b.x / CELL) + "," + Math.floor(b.y / CELL);
      let cell = g.get(k);
      if (!cell) g.set(k, cell = []);
      cell.push(b);
    }
    s.grid = g;
  }

  function near(s, x, y, r, fn) {
    const x0 = Math.floor((x - r) / CELL), x1 = Math.floor((x + r) / CELL), y0 = Math.floor((y - r) / CELL), y1 = Math.floor((y + r) / CELL);
    for (let cx = x0; cx <= x1; cx++) for (let cy = y0; cy <= y1; cy++) {
      const cell = s.grid.get(cx + "," + cy);
      if (cell) for (const b of cell) if (!b.dead && (b.x - x) ** 2 + (b.y - y) ** 2 <= (r + b.r) ** 2) fn(b);
    }
  }

  function nearestBug(s, x, y, range, skip) {
    let best = null, bd = Infinity;
    near(s, x, y, range, b => {
      if (skip && skip.has(b.id) || b.blink) return;
      const d = (b.x - x) ** 2 + (b.y - y) ** 2;
      if (d < bd) { bd = d; best = b; }
    });
    return best;
  }

  // ---------- bugs

  function spawn(s, kind, at, label) {
    const k = D.BUGS[kind], f = progress(s), n = playerCount(s);
    const T = D.PRIORITIES[s.tier] || D.PRIORITIES[0];
    const scale = (k.boss ? (1 + 0.4 * (n - 1)) * (1 + f) : k.big ? (1 + 0.3 * (n - 1)) * (1 + 2.4 * f) : 1 + 2.8 * f ** 1.25) * (1 + T.hp);
    const b = {
      id: s.nextId++, kind, x: at.x, y: at.y, r: k.r, hp: k.hp * scale, maxHp: k.hp * scale, dmg: k.dmg * (1 + 1.4 * f) * (1 + T.dmg),
      speed: k.speed * (k.big ? 1 : 0.9 + rand(s) * 0.25) * (1 + T.speed), xp: k.xp, slow: 0, blink: false, born: s.t, dead: false, cd: {},
      key: label ? label.key || label.summary : null, summary: label ? label.summary : null,
      timer: (k.charge ? 3 : k.rings ? 2.5 : 0.5) + rand(s) * 2, timer2: 6, hitAt: -9, tpAt: -9, charge: false, dashing: 0, dir: null, spin: rand(s) < 0.5 ? 1 : -1, ring: 0,
    };
    if (!k.boss) s.world.push(b, b.r);
    s.bugs.push(b);
    return b;
  }

  /** A spot just off screen around a living player (or the middle). */
  /** How long player p has stood still, 0 (moving) to 1 (long enough for the swarm to gather). */
  const camping = p => Math.max(0, Math.min(1, (p.campFor || 0) / CAMP_RAMP));

  function edge(s) {
    const alive = s.players.filter(p => p.alive), still = alive.filter(p => camping(p) > 0);
    // the swarm heads mostly for whoever stands still
    const p = still.length && rand(s) < 0.6 ? pickOf(s, still) : alive.length ? pickOf(s, alive) : { x: 0, y: 0 };
    const a = rand(s) * Math.PI * 2, d = SPAWN_MIN + rand(s) * (SPAWN_MAX - SPAWN_MIN);
    return { x: p.x + Math.cos(a) * d, y: p.y + Math.sin(a) * d };
  }

  function spawnSwarm(s) {
    const f = progress(s), n = playerCount(s);
    const final = !s.endless && s.length - s.t <= 60 && s.t < s.length;
    const T = D.PRIORITIES[s.tier] || D.PRIORITIES[0];
    const camp = Math.max(0, ...s.players.filter(p => p.alive).map(camping));
    const rate = (2 + 17 * f ** 1.35) * (1 + 0.6 * (n - 1)) * (final ? 2 : 1) * (1 + T.spawn) * (1 + CAMP_SPAWN * camp);
    s.spawnDebt += rate * DT;
    const kinds = D.SWARM.filter(k => (D.BUGS[k].after || 0) <= f + 0.08 * s.tier);
    const total = kinds.reduce((t, k) => t + (D.BUGS[k].weight || 1), 0);
    const pickKind = () => { let r = rand(s) * total; for (const k of kinds) { r -= D.BUGS[k].weight || 1; if (r < 0) return k; } return kinds[0]; };
    while (s.spawnDebt >= 1) {
      s.spawnDebt -= 1;
      if (s.bugs.length >= MAX_BUGS) { s.spawnDebt = 0; break; }
      // Every 12th bug carries one of the team's real bug keys.
      const named = s.issues.bugs.length && ++s.named % 12 === 0 ? s.issues.bugs[(s.named / 12) % s.issues.bugs.length] : null;
      spawn(s, pickKind(), edge(s), named);
    }
  }

  function spawnBosses(s) {
    if (s.t >= s.nextMiniboss && (s.endless || s.t < s.length)) {
      s.nextMiniboss += MINIBOSS_EVERY * ((D.PRIORITIES[s.tier] || {}).minibosses || 1);
      const task = s.issues.tasks[s.minibossKills % s.issues.tasks.length];
      spawn(s, "miniboss", edge(s), task);
      s.events.push({ k: "miniboss", key: task.key, summary: task.summary });
    }
    if (s.endless) {
      while (s.t >= (s.bossesSpawned + 1) * ENDLESS_BOSS) {
        const epic = s.issues.epics[s.bossesSpawned % s.issues.epics.length];
        spawn(s, "boss", edge(s), epic);
        s.bossesSpawned++;
        s.events.push({ k: "boss", key: epic.key, summary: epic.summary, final: false });
      }
      return;
    }
    const due = [s.length / 2, s.length];
    while (s.bossesSpawned < 2 && s.t >= due[s.bossesSpawned]) {
      const epic = s.issues.epics[s.bossesSpawned % s.issues.epics.length];
      const b = spawn(s, "boss", edge(s), epic);
      b.final = s.bossesSpawned === 1;
      s.bossesSpawned++;
      s.events.push({ k: "boss", key: epic.key, summary: epic.summary, final: b.final });
    }
  }

  /** Sprint review: twice a run, a ring of bugs closes in round every player. */
  function spawnWaves(s) {
    if (s.endless ? s.t < WAVES[0] * ENDLESS_RAMP + s.waves * ENDLESS_WAVE : s.waves >= WAVES.length || progress(s) < WAVES[s.waves] || s.t >= s.length) return;
    s.waves++;
    s.lastWave = s.t;
    const n = playerCount(s);
    for (const p of s.players.filter(q => q.alive)) {
      const count = Math.min(30 + 6 * (n - 1), MAX_BUGS + 60 - s.bugs.length);
      for (let i = 0; i < count; i++) {
        const a = (i / count) * Math.PI * 2;
        spawn(s, i % 6 === 0 && progress(s) > 0.5 ? "deadlock" : "swarm", { x: p.x + Math.cos(a) * 540, y: p.y + Math.sin(a) * 540 });
      }
    }
    s.events.push({ k: "wave" });
  }

  /** An enemy shot from bug b toward angle a. */
  function foe(s, b, a, speed, dmg) {
    if (s.foes.length >= MAX_FOES) return;
    if (s.firstFoe == null) s.firstFoe = s.t;
    s.foes.push({ id: s.nextId++, x: b.x + Math.cos(a) * b.r, y: b.y + Math.sin(a) * b.r, vx: Math.cos(a) * speed, vy: Math.sin(a) * speed, r: 6, dmg, life: 4.5 });
  }

  function moveBugs(s) {
    const alive = s.players.filter(p => p.alive), frozen = s.t < s.frozenUntil;
    for (const b of s.bugs) {
      if (b.dead || frozen) continue;
      if (b.stun > 0) { b.stun -= DT; continue; }
      const k = D.BUGS[b.kind];
      if (k.flaky) b.blink = Math.floor((s.t - b.born) * 1.2) % 3 === 2;
      if (k.grow && b.r < 18) { b.r += 0.6 * DT; b.maxHp += 3 * DT; b.hp += 3 * DT; }
      let target = null, bd = Infinity;
      for (const p of alive) { const d = dist2(b, p); if (d < bd) { bd = d; target = p; } }
      if (!target) continue;
      // Far behind everyone: comes back in from the edge instead of walking all the way.
      if (bd > FAR * FAR && !k.big) { Object.assign(b, edge(s)); continue; }
      const d = Math.sqrt(bd) || 1, f = progress(s);
      let vx = (target.x - b.x) / d, vy = (target.y - b.y) / d, sp = b.speed * (b.slow > 0 ? 0.5 : 1);
      if (k.dash) {
        // a race condition waits a beat, then rushes
        b.timer -= DT;
        if (b.dashing > 0) { b.dashing -= DT; sp *= 3.2; }
        else if (b.timer <= 0) { b.dashing = 0.45; b.timer = 1.8 + rand(s) * 1.2; }
        b.charge = b.dashing <= 0 && b.timer < 0.35;
        if (b.charge) sp *= 0.25;
      }
      if (k.orbit) {
        // an infinite loop circles in
        const tx = -vy * b.spin, ty = vx * b.spin;
        vx = tx * 0.9 + vx * 0.45; vy = ty * 0.9 + vy * 0.45;
        const l = Math.hypot(vx, vy) || 1; vx /= l; vy /= l;
      }
      if (k.ranged) {
        // a null pointer keeps its distance and shoots
        if (d < 230) { vx = -vx; vy = -vy; } else if (d < 320) sp *= 0.1;
        b.timer -= DT;
        if (b.timer <= 0 && d < 560) { b.timer = 3.4 + rand(s) * 1.2; foe(s, b, Math.atan2(target.y - b.y, target.x - b.x), 170, k.shot * (1 + f)); b.charge = false; }
        else b.charge = b.timer < 0.4;
      }
      if (k.spawn) {
        // scope creep keeps adding more
        b.timer -= DT;
        if (b.timer <= 0) {
          b.timer = 4;
          b.batches = (b.batches || 0) + 1;
          for (let i = 0; i < 2 && s.bugs.length < MAX_BUGS + 40; i++) spawn(s, "swarm", { x: b.x + (rand(s) - 0.5) * 40, y: b.y + (rand(s) - 0.5) * 40 });
        }
      }
      if (k.charge) {
        // a task winds up for a moment, then rushes in a straight line
        b.timer -= DT;
        if (b.dashing > 0) { b.dashing -= DT; sp *= 3.4; vx = b.dir.x; vy = b.dir.y; }
        else if (b.timer <= 0) { b.dashing = 0.7; b.dir = { x: vx, y: vy }; b.timer = 5; b.charge = false; }
        else if (b.timer < 0.8) { b.charge = true; sp = 0; }
      }
      if (k.rings) {
        // an epic shoots rings of shots and calls in bugs
        b.timer -= DT; b.timer2 -= DT;
        if (b.timer <= 0) {
          b.timer = b.final ? 3.2 : 4.5;
          const count = b.final ? 18 : 12;
          b.ring += 0.26;
          for (let i = 0; i < count; i++) foe(s, b, b.ring + (i / count) * Math.PI * 2, 150, k.shot * (1 + f));
        }
        if (b.timer2 <= 0) {
          b.timer2 = b.final ? 7 : 9;
          for (let i = 0; i < 6 && s.bugs.length < MAX_BUGS + 60; i++) { const a = (i / 6) * Math.PI * 2; spawn(s, "swarm", { x: b.x + Math.cos(a) * 70, y: b.y + Math.sin(a) * 70 }); }
          s.events.push({ k: "summon", x: b.x, y: b.y });
        }
        b.charge = b.timer < 0.6;
      }
      b.x += vx * sp * DT;
      b.y += vy * sp * DT;
      if (b.slow > 0) b.slow -= DT;
    }
    // Bugs push each other apart a little, so the swarm spreads out instead of piling into one dot.
    buildGrid(s);
    for (const b of s.bugs) {
      if (b.dead || D.BUGS[b.kind].big) continue;
      near(s, b.x, b.y, b.r, o => {
        if (o === b || o.dead) return;
        const dx = b.x - o.x, dy = b.y - o.y, d = Math.sqrt(dx * dx + dy * dy) || 0.01, overlap = b.r + o.r - d;
        if (overlap > 0) { b.x += dx / d * overlap * 0.25; b.y += dy / d * overlap * 0.25; }
      });
      // round trees, rocks and mountains (only bosses walk through)
      s.world.push(b, b.r);
    }
  }

  function moveFoes(s) {
    for (const f of s.foes) {
      f.x += f.vx * DT; f.y += f.vy * DT; f.life -= DT;
      if (f.life <= 0) continue;
      for (const p of s.players) {
        if (!p.alive || (p.x - f.x) ** 2 + (p.y - f.y) ** 2 > (f.r + PLAYER_R) ** 2) continue;
        f.life = 0;
        if (s.t - (p.shotAt || -9) < 0.3) break; // one shot at a time: a ring doesn't land all at once
        p.shotAt = s.t;
        damage(s, p, f.dmg, true);
        break;
      }
    }
    s.foes = s.foes.filter(f => f.life > 0);
  }

  function hurt(s, b, dmg, owner) {
    if (b.dead || b.blink) return false;
    const k = D.BUGS[b.kind], p = s.players.find(x => x.id === owner);
    let crit = false;
    if (p && p.meta) {
      if (k.big) dmg *= 1 + meta(p, "apex");
      if (b.hp < b.maxHp * LOW) dmg *= 1 + meta(p, "execute");
      const st = p.meta.crit ? stats(p) : null;
      if (st && rand(s) < st.crit) { dmg *= st.critDmg; crit = true; }
    }
    if (k.armor) dmg = Math.max(1, dmg - k.armor);
    b.hp -= dmg;
    b.hitAt = s.t;
    if (p) p.damage += dmg;
    s.events.push(crit ? { k: "hit", x: b.x, y: b.y, n: Math.round(dmg), c: 1 } : { k: "hit", x: b.x, y: b.y, n: Math.round(dmg) });
    if (b.hp > 0 && p && p.meta && p.meta.knock && !k.big && !k.armor) {
      const d = Math.sqrt(dist2(b, p)) || 1, push = meta(p, "knock");
      b.x += (b.x - p.x) / d * push; b.y += (b.y - p.y) / d * push;
    }
    if (b.hp <= 0) kill(s, b, p);
    else if (k.teleport && s.t - b.tpAt > 1.5) {
      // a Heisenbug isn't where you looked
      b.tpAt = s.t;
      const a = rand(s) * Math.PI * 2, d = 90 + rand(s) * 60, from = { x: b.x, y: b.y };
      b.x += Math.cos(a) * d; b.y += Math.sin(a) * d;
      s.world.push(b, b.r);
      s.events.push({ k: "tp", x: from.x, y: from.y, x2: b.x, y2: b.y });
    }
    return true;
  }

  function kill(s, b, p) {
    b.dead = true;
    s.kills++;
    if (p) p.kills++;
    const k = D.BUGS[b.kind];
    s.events.push({ k: "kill", x: b.x, y: b.y, kind: b.kind, key: b.key });
    Q.onKill(s, b, p);
    if (k.split) for (let i = 0; i < 2; i++) spawn(s, "shard", { x: b.x + (i ? 8 : -8), y: b.y + (i ? -6 : 6) });
    if (b.kind === "miniboss") { s.minibossKills++; drop(s, b.x, b.y, 0, true); if (rand(s) < 0.5) placePickup(s, b.x + 26, b.y, rand(s)); }
    else drop(s, b.x, b.y, k.xp, false);
    if (k.big && meta(p, "spoils")) drop(s, b.x - 14, b.y + 10, Math.round(k.xp * meta(p, "spoils")), false);
    if (b.kind === "boss") {
      s.bossKills++;
      if (b.final) { s.over = true; s.won = true; s.events.push({ k: "over", won: true }); }
    }
  }

  function drop(s, x, y, xp, chest) {
    if (!chest && s.gems.length >= MAX_GEMS && s.gems.filter(g => !g.item).length >= MAX_GEMS) {
      // Too many on the ground: this one's points go to the nearest.
      let best = null, bd = Infinity;
      for (const g of s.gems) if (!g.chest && !g.item) { const d = (g.x - x) ** 2 + (g.y - y) ** 2; if (d < bd) { bd = d; best = g; } }
      if (best) { best.xp += xp; return; }
    }
    const g = { id: s.nextId++, x, y, xp, chest, pull: false };
    s.world.push(g, 6);
    s.gems.push(g);
  }

  // ---------- pickups
  const PICKUP_IDS = Object.keys(D.PICKUPS);
  /** A pickup at (x, y); roll in [0, 1) picks which, by their weights. */
  function placePickup(s, x, y, roll) {
    const total = PICKUP_IDS.reduce((t, id) => t + D.PICKUPS[id].weight, 0);
    let r = roll * total, item = PICKUP_IDS[0];
    for (const id of PICKUP_IDS) { r -= D.PICKUPS[id].weight; if (r < 0) { item = id; break; } }
    const g = { id: s.nextId++, x, y, xp: 0, chest: false, item, until: Infinity };
    s.world.push(g, 12);
    s.gems.push(g);
  }
  /** Four numbers in [0, 1) for square (i, j) of this run's map: the same every time. */
  function squareRolls(s, i, j) {
    const r = { rng: (s.seed ^ Math.imul(i, 0x27d4eb2d) ^ Math.imul(j, 0x165667b1)) >>> 0 };
    return [rand(r), rand(r), rand(r), rand(r)];
  }
  /** Lays out the pickups of the squares players are coming near (each square once). */
  function mapPickups(s) {
    if (!s.squares) return;
    const more = 1 + Math.max(0, ...s.players.map(p => meta(p, "forage")));
    const around = s.players.length ? s.players : [{ x: 0, y: 0 }];
    for (const p of around) {
      const i0 = Math.floor((p.x - PICKUP_SIGHT) / PICKUP_SQUARE), i1 = Math.floor((p.x + PICKUP_SIGHT) / PICKUP_SQUARE);
      const j0 = Math.floor((p.y - PICKUP_SIGHT) / PICKUP_SQUARE), j1 = Math.floor((p.y + PICKUP_SIGHT) / PICKUP_SQUARE);
      for (let i = i0; i <= i1; i++) for (let j = j0; j <= j1; j++) {
        const key = i + "," + j;
        if (s.squares.has(key)) continue;
        s.squares.add(key);
        const [has, fx, fy, which] = squareRolls(s, i, j);
        if (has >= PICKUP_CHANCE * more) continue;
        const x = (i + 0.15 + fx * 0.7) * PICKUP_SQUARE, y = (j + 0.15 + fy * 0.7) * PICKUP_SQUARE;
        if (x * x + y * y < PICKUP_CLEAR * PICKUP_CLEAR) continue;
        placePickup(s, x, y, which);
      }
    }
  }
  /** Player p walked over pickup g. */
  function usePickup(s, p, g) {
    if (g.item === "pizza") p.hp = Math.min(p.maxHp, p.hp + p.maxHp * 0.4);
    else if (g.item === "sync") { for (const o of s.gems) if (!o.item) o.to = p.id; }
    else if (g.item === "freeze") s.frozenUntil = s.t + FREEZE;
    else if (g.item === "hotfix") {
      for (const b of s.bugs) {
        if (b.dead || dist2(b, p) > HOTFIX_RANGE ** 2) continue;
        hurt(s, b, D.BUGS[b.kind].big ? b.maxHp * 0.15 : b.hp + 40, p.id);
      }
    }
    s.events.push({ k: "item", id: p.id, item: g.item, x: g.x, y: g.y });
  }

  // ---------- weapons

  function fire(s, p) {
    for (const [id, level] of Object.entries(p.weapons)) {
      const w = D.WEAPONS[id], st = weaponStats(id, level, p);
      if (w.kind === "orbit") { orbit(s, p, id, st); continue; }
      if (w.kind === "aura") {
        p.timers[id] = (p.timers[id] || 0) - DT;
        if (p.timers[id] > 0) continue;
        p.timers[id] = st.tick;
        near(s, p.x, p.y, st.radius, b => { if (hurt(s, b, st.dmg, p.id) && st.slow) b.slow = 0.6 * (1 + meta(p, "affliction")); });
        continue;
      }
      p.timers[id] = (p.timers[id] || 0) - DT;
      if (p.timers[id] > 0) continue;
      p.timers[id] = st.cd;
      if (w.kind === "shot") {
        const target = nearestBug(s, p.x, p.y, 520);
        const base = target ? Math.atan2(target.y - p.y, target.x - p.x) : (p.face >= 0 ? 0 : Math.PI);
        for (let i = 0; i < st.count; i++) {
          const a = base + (i - (st.count - 1) / 2) * 0.16;
          s.shots.push({ id: s.nextId++, kind: id, owner: p.id, x: p.x, y: p.y, vx: Math.cos(a) * st.speed, vy: Math.sin(a) * st.speed, dmg: st.dmg, pierce: st.pierce, life: 1.5, r: 5, hits: new Set() });
        }
      } else if (w.kind === "bounce") {
        for (let i = 0; i < st.count; i++) {
          const target = nearestBug(s, p.x, p.y, 420);
          const a = target ? Math.atan2(target.y - p.y, target.x - p.x) + i * 0.5 : rand(s) * Math.PI * 2;
          s.shots.push({ id: s.nextId++, kind: id, owner: p.id, x: p.x, y: p.y, vx: Math.cos(a) * st.speed, vy: Math.sin(a) * st.speed, dmg: st.dmg, bounces: st.bounces, life: 2.4, r: 8, hits: new Set() });
        }
      } else if (w.kind === "strike") {
        for (let i = 0; i < st.count; i++) {
          let at = null;
          near(s, p.x, p.y, 380, b => { if (!at || rand(s) < 0.15) at = b; });
          const a = rand(s) * Math.PI * 2;
          const x = at ? at.x : p.x + Math.cos(a) * 160, y = at ? at.y : p.y + Math.sin(a) * 160;
          s.shots.push({ id: s.nextId++, kind: id, owner: p.id, x, y, vx: 0, vy: 0, dmg: st.dmg, radius: st.radius, delay: st.delay, life: st.delay + 0.05, r: st.radius, hits: new Set() });
        }
      } else if (w.kind === "chain") {
        // the pager: a zap hits the nearest bug, then jumps to the next nearest it hasn't hit
        let from = { x: p.x, y: p.y }, target = nearestBug(s, p.x, p.y, st.range);
        const hit = new Set();
        for (let j = 0; target && j <= st.jumps; j++) {
          hit.add(target.id);
          const a = Math.atan2(target.y - from.y, target.x - from.x), len = Math.hypot(target.x - from.x, target.y - from.y);
          s.shots.push({ id: s.nextId++, kind: id, owner: p.id, x: from.x, y: from.y, vx: Math.cos(a), vy: Math.sin(a), r: len, life: 0.18, zap: true });
          hurt(s, target, st.dmg, p.id);
          from = { x: target.x, y: target.y };
          target = nearestBug(s, from.x, from.y, st.hop, hit);
        }
      } else if (w.kind === "boomerang") {
        // the retry loop: out towards the nearest bug, then back to whoever threw it
        const target = nearestBug(s, p.x, p.y, st.range * 1.3);
        const base = target ? Math.atan2(target.y - p.y, target.x - p.x) : (p.face >= 0 ? 0 : Math.PI);
        for (let i = 0; i < st.count; i++) {
          const a = base + (i - (st.count - 1) / 2) * (st.count > 3 ? 1.1 : 0.6);
          s.shots.push({ id: s.nextId++, kind: id, owner: p.id, x: p.x, y: p.y, vx: Math.cos(a) * st.speed, vy: Math.sin(a) * st.speed, dmg: st.dmg, pierce: 1e9, out: st.range / st.speed, age: 0, back: false, life: st.range / st.speed * 2 + 1.5, r: 11, hits: new Set() });
        }
      } else if (w.kind === "trail") {
        // the garbage collector: a puddle where you stand
        s.shots.push({ id: s.nextId++, kind: id, owner: p.id, x: p.x, y: p.y, vx: 0, vy: 0, dmg: st.dmg, r: st.radius, tick: st.tick, life: st.last, puddle: true });
      } else if (w.kind === "snipe") {
        // a breakpoint: the toughest bugs in reach, hit hard and stopped
        const list = [];
        near(s, p.x, p.y, st.range, b => { if (!b.blink) list.push(b); });
        list.sort((a, b) => b.hp - a.hp);
        for (const b of list.slice(0, st.count)) {
          const a = Math.atan2(b.y - p.y, b.x - p.x), len = Math.hypot(b.x - p.x, b.y - p.y);
          s.shots.push({ id: s.nextId++, kind: id, owner: p.id, x: p.x, y: p.y, vx: Math.cos(a), vy: Math.sin(a), r: len, life: 0.22, zap: true });
          if (hurt(s, b, st.dmg, p.id) && !b.dead) b.stun = Math.max(b.stun || 0, st.stun);
        }
      } else if (w.kind === "pulse") {
        s.shots.push({ id: s.nextId++, kind: id, owner: p.id, x: p.x, y: p.y, vx: 0, vy: 0, dmg: st.dmg, radius: st.radius, push: st.push, grow: st.speed, r: 10, life: st.radius / st.speed + 0.1, hits: new Set() });
        s.events.push({ k: "pulse", id: p.id });
      }
    }
  }

  /** Where a player's orbiting tests are now: [{x, y}]. Also used by the page to draw them. */
  function orbiters(p, t) {
    if (!p.weapons.tests || !p.alive) return [];
    const st = weaponStats("tests", p.weapons.tests, p), out = [];
    for (let i = 0; i < st.count; i++) {
      const a = t * st.spin + (i / st.count) * Math.PI * 2;
      out.push({ x: p.x + Math.cos(a) * st.radius, y: p.y + Math.sin(a) * st.radius, size: st.size });
    }
    return out;
  }

  function orbit(s, p, id, st) {
    for (const o of orbiters(p, s.t)) {
      near(s, o.x, o.y, st.size, b => {
        const key = p.id + id;
        if ((b.cd[key] || 0) > s.t) return;
        if (hurt(s, b, st.dmg, p.id)) b.cd[key] = s.t + 0.35;
      });
    }
  }

  function moveShots(s) {
    for (const sh of s.shots) {
      sh.life -= DT;
      if (sh.zap) continue; // the pager's zap already hit: it's only drawn for a moment
      if (sh.kind === "deploy") {
        sh.delay -= DT;
        if (sh.delay <= 0 && !sh.done) {
          sh.done = true;
          near(s, sh.x, sh.y, sh.radius, b => hurt(s, b, sh.dmg, sh.owner));
          s.events.push({ k: "boom", x: sh.x, y: sh.y, r: sh.radius });
          sh.life = 0;
        }
        continue;
      }
      if (sh.puddle) {
        const key = "gc" + sh.owner;
        near(s, sh.x, sh.y, sh.r, b => {
          if ((b.cd[key] || 0) > s.t) return;
          if (hurt(s, b, sh.dmg, sh.owner)) b.cd[key] = s.t + sh.tick;
        });
        continue;
      }
      if (sh.kind === "retry") {
        sh.age += DT;
        const owner = s.players.find(p => p.id === sh.owner);
        if (!sh.back && sh.age >= sh.out) { sh.back = true; sh.hits.clear(); }
        if (sh.back) {
          if (!owner) { sh.life = 0; continue; }
          const dx = owner.x - sh.x, dy = owner.y - sh.y, d = Math.hypot(dx, dy) || 1, v = Math.hypot(sh.vx, sh.vy);
          if (d < 18) { sh.life = 0; continue; }
          sh.vx = dx / d * v; sh.vy = dy / d * v;
        }
      }
      if (sh.kind === "migration") {
        sh.r = Math.min(sh.radius, sh.r + sh.grow * DT);
        const owner = s.players.find(p => p.id === sh.owner);
        if (owner) { sh.x = owner.x; sh.y = owner.y; }
        near(s, sh.x, sh.y, sh.r, b => {
          if (sh.hits.has(b.id)) return;
          const d = Math.sqrt((b.x - sh.x) ** 2 + (b.y - sh.y) ** 2) || 1;
          if (d < sh.r - 24) return; // only the ring's edge hits
          sh.hits.add(b.id);
          hurt(s, b, sh.dmg, sh.owner);
          if (!D.BUGS[b.kind].big && !D.BUGS[b.kind].armor) { b.x += (b.x - sh.x) / d * sh.push; b.y += (b.y - sh.y) / d * sh.push; }
        });
        continue;
      }
      sh.x += sh.vx * DT;
      sh.y += sh.vy * DT;
      near(s, sh.x, sh.y, sh.r, b => {
        if (sh.life <= 0 || sh.hits.has(b.id) || b.blink) return;
        sh.hits.add(b.id);
        hurt(s, b, sh.dmg, sh.owner);
        if (sh.kind === "duck") {
          if (sh.bounces-- <= 0) { sh.life = 0; return; }
          const next = nearestBug(s, sh.x, sh.y, 240, sh.hits);
          if (next) { const a = Math.atan2(next.y - sh.y, next.x - sh.x), v = Math.hypot(sh.vx, sh.vy); sh.vx = Math.cos(a) * v; sh.vy = Math.sin(a) * v; sh.life = Math.max(sh.life, 0.8); }
        } else if (--sh.pierce <= 0) {
          // Ricochet: now and then a spent dart jumps on to the nearest bug
          const owner = sh.kind === "linter" && s.players.find(p => p.id === sh.owner), next = owner && owner.meta.ricochet && rand(s) < meta(owner, "ricochet") && nearestBug(s, sh.x, sh.y, 220, sh.hits);
          if (next) { const a = Math.atan2(next.y - sh.y, next.x - sh.x), v = Math.hypot(sh.vx, sh.vy); sh.vx = Math.cos(a) * v; sh.vy = Math.sin(a) * v; sh.pierce = 1; sh.life = Math.max(sh.life, 0.6); }
          else sh.life = 0;
        }
      });
    }
    s.shots = s.shots.filter(sh => sh.life > 0);
  }

  // ---------- players

  function movePlayers(s) {
    for (const p of s.players) {
      const st = stats(p);
      p.maxHp = st.maxHp;
      if (!p.alive) continue;
      if (st.regen > 0 && p.hp < p.maxHp) p.hp = Math.min(p.maxHp, p.hp + st.regen * DT);
      if (p.shieldMax && p.shield < p.shieldMax && s.t - p.hurtAt >= BARRIER_WAIT) p.shield = p.shieldMax;
      const len = Math.hypot(p.dx, p.dy);
      if (len > 0) {
        const speed = st.speed * (p.rushUntil > s.t ? 1 + meta(p, "impulse") : 1);
        p.x += p.dx / len * speed * DT;
        p.y += p.dy / len * speed * DT;
        if (Math.abs(p.dx) > 0.01) p.face = Math.sign(p.dx);
        s.world.push(p, PLAYER_R);
      }
      // standing still (or pacing on the spot) builds up after CAMP_AFTER seconds
      if (!p.anchor || dist2(p, p.anchor) > CAMP_RANGE * CAMP_RANGE) { p.anchor = { x: p.x, y: p.y, t: s.t }; p.campFor = 0; }
      else p.campFor = Math.max(0, s.t - p.anchor.t - CAMP_AFTER);
    }
  }

  function down(s, p) {
    if (!p.alive) return;
    if (p.lives > 0) {
      p.lives--; p.hp = stats(p).maxHp / 2; p.hurtAt = s.t;
      s.events.push({ k: "rollback", id: p.id });
      return;
    }
    p.hp = 0; p.alive = false; p.revive = 0; p.choices = null; p.downAt = s.t;
    s.events.push({ k: "down", id: p.id });
  }

  /**
   * Player p takes dmg (before armor). shot: a bug's shot, which Evasion can dodge. The barrier takes it first; Panic
   * button fires when health drops under MERCY_AT.
   */
  function damage(s, p, dmg, shot) {
    if (!p.alive || s.t < (p.safeUntil || -1)) return;
    if (shot && p.meta.evasion && rand(s) < meta(p, "evasion")) { s.events.push({ k: "dodge", id: p.id }); return; }
    dmg *= stats(p).guard;
    p.hurtAt = s.t;
    if (p.shield > 0) { const took = Math.min(p.shield, dmg); p.shield -= took; dmg -= took; }
    if (dmg <= 0) return;
    p.hp -= dmg;
    if (p.hp > 0 && p.mercy > 0 && p.hp < p.maxHp * MERCY_AT) {
      p.mercy--; p.safeUntil = s.t + MERCY_SAFE;
      near(s, p.x, p.y, MERCY_RANGE, b => {
        if (D.BUGS[b.kind].big) return;
        const a = dist2(b, p) > 0.25 ? Math.atan2(b.y - p.y, b.x - p.x) : rand(s) * Math.PI * 2;
        b.x += Math.cos(a) * MERCY_PUSH; b.y += Math.sin(a) * MERCY_PUSH; b.stun = Math.max(b.stun || 0, 0.5);
      });
      s.events.push({ k: "mercy", id: p.id });
    }
    if (p.hp <= 0) down(s, p);
  }

  function touchPlayers(s) {
    for (const p of s.players) {
      if (!p.alive || s.t < s.frozenUntil) continue;
      let dmg = 0;
      const thorns = meta(p, "thorns"), key = "th" + p.id;
      near(s, p.x, p.y, TOUCH, b => {
        if (b.blink) return;
        dmg += b.dmg;
        // Thorns: a touching bug gets hurt back, on a beat
        if (thorns && (b.cd[key] || 0) <= s.t) { b.cd[key] = s.t + THORNS_TICK; hurt(s, b, thorns * THORNS_TICK, p.id); }
      });
      if (dmg > 0) damage(s, p, dmg * DT * (1 + CAMP_BITE * camping(p)), false);
    }
    // A downed player gets back up after a teammate stands beside them for 3 seconds.
    for (const p of s.players) {
      if (p.alive) continue;
      const helper = s.players.some(o => o.alive && dist2(o, p) <= REVIVE_RANGE ** 2);
      p.revive = helper ? p.revive + DT : Math.max(0, p.revive - DT / 2);
      if (p.revive >= REVIVE_TIME) {
        p.alive = true; p.hp = p.maxHp / 2; p.revive = 0;
        s.events.push({ k: "revive", id: p.id });
        Q.onRevive(s, p);
      }
    }
    if (!s.over && s.players.length && s.players.every(p => !p.alive)) { s.over = true; s.won = false; s.events.push({ k: "over", won: false }); }
  }

  function collect(s) {
    for (const g of s.gems) {
      if (g.taken) continue;
      if (g.item) {
        if (s.t >= g.until) { g.taken = true; continue; }
        const p = s.players.find(o => o.alive && dist2(g, o) <= PICKUP_REACH ** 2);
        if (p) { g.taken = true; usePickup(s, p, g); }
        continue;
      }
      const to = g.to && s.players.find(o => o.id === g.to && o.alive);
      if (to) {
        const d = Math.sqrt(dist2(g, to)) || 1;
        if (d <= PICKUP) { g.taken = true; take(s, to, g); continue; }
        const v = Math.min(d, 1100 * DT);
        g.x += (to.x - g.x) / d * v; g.y += (to.y - g.y) / d * v;
        continue;
      }
      let best = null, bd = Infinity;
      for (const p of s.players) {
        if (!p.alive) continue;
        const d = dist2(g, p), m = stats(p).magnet;
        if (d <= m * m && d < bd) { bd = d; best = p; }
      }
      if (!best) continue;
      const d = Math.sqrt(bd) || 1;
      if (d <= PICKUP) {
        g.taken = true;
        take(s, best, g);
        continue;
      }
      const v = Math.min(d, 380 * DT);
      g.x += (best.x - g.x) / d * v;
      g.y += (best.y - g.y) / d * v;
    }
    s.gems = s.gems.filter(g => !g.taken);
  }

  /** Player p picks up story point or merged PR g. */
  function take(s, p, g) {
    if (g.chest) {
      // Jackpot: now and then a merged PR is worth two
      const two = p.meta.jackpot && rand(s) < meta(p, "jackpot");
      p.pending += two ? 2 : 1;
      s.events.push({ k: "chest", id: p.id, level: two ? 2 : 1 });
      return;
    }
    p.points += g.xp;
    if (p.meta.impulse) p.rushUntil = s.t + RUSH;
    gainXp(s, p, g.xp * stats(p).xp);
  }

  function gainXp(s, p, xp) {
    p.xp += xp;
    if (p.xp >= xpNeeded(p.level)) {
      p.xp -= xpNeeded(p.level);
      p.level++;
      p.pending++;
      // one level at a time: a big pile doesn't bring a run of cards
      p.xp = Math.min(p.xp, xpNeeded(p.level) * XP_CARRY);
      if (p.meta.vitalize) p.hp = Math.min(stats(p).maxHp, p.hp + meta(p, "vitalize"));
      s.events.push({ k: "level", id: p.id, level: p.level });
    }
  }

  // ---------- level-ups: three cards, picked while the game carries on

  /** What a player can take now: [{type: "evolve"|"weapon"|"passive"|"heal", id, level}]. */
  function options(s, p) {
    const out = [], evolve = [];
    for (const [id, e] of Object.entries(D.EVOLUTIONS))
      if (!p.evolved[id] && p.weapons[e.from] === D.MAX_WEAPON && p.passives[e.with]) evolve.push({ type: "evolve", id, level: 1 });
    for (const id of Object.keys(D.WEAPONS)) {
      const lv = p.weapons[id] || 0;
      if (lv >= D.MAX_WEAPON) continue;
      if (!lv && D.WEAPONS[id].unlock && !(p.unlocked && p.unlocked[id]) && D.CHARACTERS[p.character].start !== id) continue;
      out.push({ type: "weapon", id, level: lv + 1 });
    }
    for (const id of Object.keys(D.PASSIVES)) {
      const lv = p.passives[id] || 0;
      if (lv < D.MAX_PASSIVE) out.push({ type: "passive", id, level: lv + 1 });
    }
    return { evolve, out };
  }

  function offer(s, p) {
    const { evolve, out } = options(s, p);
    const cards = evolve.slice(0, 1), count = Math.min(4, (D.CHARACTERS[p.character].cards || 3) + ((p.meta && p.meta.fourth) || 0));
    while (cards.length < count && out.length) cards.push(out.splice(Math.floor(rand(s) * out.length), 1)[0]);
    if (!cards.length) cards.push({ type: "heal", id: "heal", level: 1 });
    p.choices = cards;
  }

  /** The player takes card `index` of their offer. True when it was taken. */
  function pick(s, id, index) {
    const p = s.players.find(x => x.id === id);
    if (!p || !p.alive || !p.choices || !p.choices[index]) return false;
    const c = p.choices[index];
    if (c.type === "weapon") p.weapons[c.id] = c.level;
    else if (c.type === "passive") {
      p.passives[c.id] = c.level;
      if (c.id === "owners") p.hp += D.PASSIVES.owners.per;
    } else if (c.type === "evolve") { p.evolved[c.id] = true; s.events.push({ k: "evolve", id: p.id, name: D.EVOLUTIONS[c.id].name }); }
    else p.hp = Math.min(stats(p).maxHp, p.hp + 30);
    p.pending = Math.max(0, p.pending - 1);
    p.choices = null;
    return true;
  }

  /** Player id swaps their level-up cards for new ones, if they have a reroll left. True when it happened. */
  function reroll(s, id) {
    const p = s.players.find(x => x.id === id);
    if (!p || !p.alive || !p.choices || !(p.rerolls > 0)) return false;
    p.rerolls--;
    p.choices = null;
    offer(s, p);
    return true;
  }

  /** Where a player is heading: dx, dy in -1..1 (the keys held). */
  function input(s, id, dx, dy) {
    const p = s.players.find(x => x.id === id);
    if (!p) return;
    p.dx = Math.max(-1, Math.min(1, Number(dx) || 0));
    p.dy = Math.max(-1, Math.min(1, Number(dy) || 0));
  }

  /**
   * A guest's own position, as their Crew moved it (a team run: each player moves themselves, so their own
   * movement never jumps back). A jump further than a moment's run is cut short; a downed player stays put.
   */
  function place(s, id, x, y, dx, dy) {
    const p = s.players.find(q => q.id === id);
    if (!p) return;
    input(s, id, dx, dy);
    if (!p.alive || !Number.isFinite(x) || !Number.isFinite(y)) return;
    const ddx = x - p.x, ddy = y - p.y, d = Math.hypot(ddx, ddy), max = stats(p).speed * 0.6;
    const k = d > max ? max / d : 1;
    p.x += ddx * k; p.y += ddy * k;
    s.world.push(p, PLAYER_R);
  }

  /** One step (1/30 s). The events it raised are added to s.events: the caller takes them (s.events = []). */
  function step(s) {
    if (s.over) return;
    s.t += DT;
    spawnSwarm(s);
    spawnBosses(s);
    spawnWaves(s);
    mapPickups(s);
    movePlayers(s);
    moveBugs(s);
    for (const p of s.players) if (p.alive) fire(s, p);
    moveShots(s);
    moveFoes(s);
    s.bugs = s.bugs.filter(b => !b.dead);
    buildGrid(s);
    touchPlayers(s);
    collect(s);
    Q.tick(s, { spawn, DT });
    for (const p of s.players) if (p.alive && p.pending > 0 && !p.choices) offer(s, p);
  }

  /** The team's score: time, kills, bosses and the win. */
  function score(s) {
    const base = Math.floor(s.t) * 5 + s.kills + s.minibossKills * 50 + s.bossKills * 500 + (s.won ? 3000 : 0);
    return Math.floor(base * (1 + ((D.PRIORITIES[s.tier] || {}).score || 0)));
  }

  /** How the run went, for the end screen and the leaderboard. */
  function summary(s) {
    return {
      score: score(s), won: s.won, time: Math.floor(s.t), length: s.length, endless: s.endless, tier: s.tier, kills: s.kills, bosses: s.bossKills,
      players: s.players.map(p => ({ id: p.id, name: p.name, character: p.character, level: p.level, kills: p.kills, damage: Math.round(p.damage), points: Math.round(p.points),
        quests: (p.quests || []).map(e => ({ id: e.id, n: e.n, goal: e.goal, state: e.state, daily: e.daily })) })),
    };
  }

  return { DT, PLAYER_R, Q, hurt, create, step, input, place, pick, options, weaponStats, stats, orbiters, xpNeeded, score, summary, issuesOf, rand, reroll, camping };
});
