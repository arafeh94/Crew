// Bug Hop's game logic, without the page: the hopper's jump and duck, the perks, obstacles, speed, hits, lives,
// combos, score and the sprint days. Loaded by index.html (window.BugHop) and by the node tests (module.exports).
// Units are the design's pixels (a 1280×720 scene, ground at y=580), with heights measured up from the ground and
// seconds for time.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.BugHop = make();
})(typeof self !== "undefined" ? self : this, function () {
  const C = {
    H: 720, GROUND: 580,     // the scene's height and where the ground line is
    PX: 170,                 // left edge of the hopper's drawing (126×110)
    HIT_X: 30, HIT_W: 66,    // the hopper's hitbox inside its drawing
    STAND: 80, DUCK: 44,     // hitbox height standing and fully ducked
    INSET: 5,                // hitboxes shrink by this much, so a graze doesn't count
    G: 4760,                 // gravity
    JUMP: 1309,              // take-off speed: a held jump is 0.55 s long and 180 high
    CUT: 950,                // letting go early caps the rise at this speed: a hop about 95 high
    BUFFER: 0.12,            // a press this long before landing still jumps on landing
    FAST_FALL: 2,            // extra gravity (× G) while ↓ is held in the air
    DUCK_TIME: 0.09,         // seconds to get all the way down
    DOUBLE: 0.85,            // a mid-air jump's speed, as a share of JUMP
    SPEED: 640,              // starting run speed
    ACCEL: 9,                // speed gained per second
    MAX_SPEED: 1500,
    IDLE_SPEED: 213,         // how fast the ground scrolls on the start screen
    COMBO_WINDOW: 1.2,       // clears this close together build a combo
    MAX_COMBO: 4,
    INVULN: 1,               // seconds you can't be hit after a hit
    LIVES: 3,
    DAY: 6000,               // distance per sprint day: Mon … Fri, then release day
    FIRST: 420,              // distance before the first obstacle shows up
    BOX_FIRST: 1800,         // races: distance before the first item box
    BOX_EVERY: 2400,         // races: then one every 2400 to 4800 further on
    SLIP: 0.4,               // seconds a banana peel stops you jumping
    SLIP_COST: 50,           // points a slip costs
  };

  // The obstacles. bottom: how high above the ground the box starts (the merge conflict flies). from: the score
  // that unlocks it. bugs: how many bug tickets it counts as.
  const KINDS = {
    bug: { w: 96, h: 68, bottom: 0, points: 10, bugs: 1, from: 0 },
    blocker: { w: 96, h: 136, bottom: 0, points: 25, bugs: 2, from: 50 },
    conflict: { w: 52, h: 52, bottom: 62, points: 15, bugs: 0, from: 100 },
    // Races only, never spawned like the others (special). box: an item box above the road, reached with a hop.
    // bomb and peel: dropped on the road of the players behind by whoever took the item.
    box: { w: 52, h: 52, bottom: 96, points: 0, bugs: 0, from: Infinity, special: true },
    bomb: { w: 56, h: 50, bottom: 0, points: 0, bugs: 0, from: Infinity, special: true },
    peel: { w: 64, h: 22, bottom: 0, points: 0, bugs: 0, from: Infinity, special: true },
  };

  // What an item box gives: a life (only when one is missing), or a bomb or a banana peel for the players behind.
  const ITEMS = ["life", "bomb", "peel"];

  // Each hopper's perk, kept small. air: jump airtime multiplier (same height, slower arc). shield: hits absorbed at
  // the start. duckTime / fastFall: how fast it ducks and drops. lives: lives at the start. airJumps: mid-air jumps
  // per jump. hotfix: bugs squashed per life restored.
  const PERKS = {
    ducky: { air: 1.15 },
    java: { shield: 1 },
    python: { duckTime: 0, fastFall: 2 },
    dev: { lives: 4 },
    pointer: { airJumps: 1 },
    patch: { hotfix: 10 },
  };

  const DAYS = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "release day"];
  const DAY_LABELS = ["MON", "TUE", "WED", "THU", "FRI", "RELEASE"];

  // A small seeded random number generator (mulberry32), so a seed replays the same run.
  function rng(seed) {
    let a = seed >>> 0;
    return () => {
      a = (a + 0x6d2b79f5) >>> 0;
      let t = a;
      t = Math.imul(t ^ (t >>> 15), t | 1);
      t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }

  /** The jump physics for a hopper: Ducky's floaty jump goes as high but takes 15% longer. */
  function physics(perks) {
    const a = perks.air || 1;
    return { g: C.G / (a * a), jump: C.JUMP / a, cut: C.CUT / a };
  }

  /**
   * A fresh game on the start screen. options: seed, W (the visible width), character (a hopper id) and ticket
   * (kind => {key, prio}: the Jira keys shown on bug cards; random BUG-### keys without it).
   */
  function create(options) {
    const o = options || {};
    const s = { mode: "ready", W: o.W || 1280, scroll: 0, rand: rng(o.seed == null ? Date.now() : o.seed), ticket: o.ticket || null, events: [] };
    setCharacter(s, o.character || "ducky");
    reset(s);
    return s;
  }

  function setCharacter(s, id) {
    s.character = id;
    s.perks = PERKS[id] || {};
    s.phys = physics(s.perks);
  }

  function reset(s) {
    const lives = s.perks.lives || C.LIVES;
    Object.assign(s, {
      speed: C.SPEED, dist: 0, time: 0, score: 0, bugs: 0, conflicts: 0, combo: 0, bestCombo: 0, lastClear: -1e9,
      lives, maxLives: lives, shield: s.perks.shield || 0, invuln: 0, day: 0, obs: [], untilNext: C.FIRST,
      last: null, repeats: 0, killer: null, untilBox: C.BOX_FIRST, slip: 0,
    });
    s.p = { y: 0, vy: 0, ground: true, buffer: 0, duck: 0, airJumps: 0 };
    s.events.length = 0;
  }

  /**
   * Starts a run (from the start screen or after game over), with the given hopper if one is passed. options.items:
   * item boxes on the road (races).
   */
  function start(s, character, options) {
    if (character) setCharacter(s, character);
    s.items = !!(options && options.items);
    reset(s);
    s.mode = "run";
    return s;
  }

  /** The start screen: only the ground moves. */
  function idle(s, dt) {
    s.scroll += C.IDLE_SPEED * Math.min(dt, 0.05);
  }

  /** The hopper's hitbox height now: lower while ducking on the ground. */
  const height = p => C.STAND - (C.STAND - C.DUCK) * p.duck;

  /** Whether a hopper at height y with hitbox height h touches obstacle o. */
  function hits(y, h, o) {
    const i = C.INSET, oi = o.kind === "conflict" ? i + 3 : i;
    const px1 = C.PX + C.HIT_X + i, px2 = C.PX + C.HIT_X + C.HIT_W - i;
    return px2 > o.x + oi && px1 < o.x + o.w - oi && y < o.bottom + o.h - oi && y + h - i > o.bottom + oi;
  }

  /**
   * Distance from one obstacle's back to the next one's front. Always room to land and jump again, and a little
   * extra after a merge conflict (stand up) or a blocker stack (the long jump). In time it shrinks as speed rises.
   */
  function gap(s, kind) {
    const extra = kind === "conflict" ? s.speed * 0.15 : kind === "blocker" ? s.speed * 0.1 : 0;
    return s.speed * 0.62 + 240 + extra + s.rand() * (s.speed * 0.45 + 300);
  }

  function fallbackTicket(s) {
    return { key: "BUG-" + (100 + Math.floor(s.rand() * 900)), prio: s.rand() < 0.5 ? "HIGH" : "MEDIUM" };
  }

  function ticketFor(s, kind) {
    const t = s.ticket && s.ticket(kind);
    return t && t.key ? t : fallbackTicket(s);
  }

  /** Room left free before and after something dropped on the road, so it can always be jumped. */
  const room = s => s.speed * 0.7 + 240;

  function spawn(s) {
    let open = Object.keys(KINDS).filter(k => s.score >= KINDS[k].from);
    // Never three of a kind in a row (as in the Chrome dino), once there's a choice.
    if (open.length > 1 && s.repeats >= 2) open = open.filter(k => k !== s.last);
    const kind = open[Math.floor(s.rand() * open.length)];
    const k = KINDS[kind];
    // Something dropped on the road further on keeps its room: this one goes after it.
    let x = s.W + 20;
    for (const d of s.obs) if (KINDS[d.kind].special && d.kind !== "box" && x < d.x + d.w + room(s)) x = Math.max(x, d.x + d.w + room(s));
    const o = { kind, x, w: k.w, h: k.h, bottom: k.bottom, hit: false, done: false, seed: s.rand() };
    if (kind === "bug") Object.assign(o, ticketFor(s, kind));
    if (kind === "blocker") {
      const a = ticketFor(s, kind), b = ticketFor(s, kind);
      Object.assign(o, { key: a.key, keys: [a.key, b.key], prio: "BLOCKER" });
    }
    s.obs.push(o);
    s.repeats = kind === s.last ? s.repeats + 1 : 1;
    s.last = kind;
    s.untilNext = gap(s, kind) + k.w + (x - (s.W + 20));
    // Races: now and then an item box, in the middle of the gap after this obstacle.
    if (s.items && s.untilBox <= 0 && kind !== "conflict") {
      const b = KINDS.box;
      s.obs.push({ kind: "box", x: o.x + (o.w + s.untilNext) / 2 - b.w / 2, w: b.w, h: b.h, bottom: b.bottom, hit: false, done: false, seed: s.rand() });
      s.untilBox = C.BOX_EVERY * (1 + s.rand());
    }
  }

  /** An item box taken: a life now, or a bomb or peel for the players behind (a "throw" event the page sends on). */
  function take(s, o) {
    o.hit = true;
    const choice = s.lives < s.maxLives ? ITEMS : ITEMS.slice(1);
    const item = choice[Math.floor(s.rand() * choice.length)];
    s.events.push({ type: "item", item, o });
    if (item === "life") { s.lives++; s.events.push({ type: "life", item: true }); }
    else s.events.push({ type: "throw", item, d: s.dist, score: s.score });
  }

  /** A banana peel: no life lost, but no jumping for a moment, no combo, and a few points gone. */
  function slip(s, o) {
    o.hit = true;
    if (s.invuln > 0) return;
    const lost = Math.min(s.score, C.SLIP_COST);
    s.score -= lost;
    s.combo = 0;
    s.slip = C.SLIP;
    s.p.buffer = 0;
    s.events.push({ type: "slip", o, lost });
  }

  /**
   * Another racer took an item at their distance d with `score` points: a bomb or peel lands on this road if this run
   * is behind them, that is has fewer points (everyone runs at the same speed, so the race is the score). It lands at
   * their spot, coming in from the right edge at the earliest, and keeps clear of what's on the road, so there's
   * always room to jump it. Returns the obstacle, or null when this run isn't behind.
   */
  function drop(s, kind, d, by, score) {
    if (s.mode !== "run" || (kind !== "bomb" && kind !== "peel") || !(s.score < score)) return null;
    const k = KINDS[kind], gapRoom = room(s);
    let x = Math.max(C.PX + (d - s.dist), s.W + 20);
    for (let moved = true, n = 0; moved && n < 30; n++) {
      moved = false;
      for (const o of s.obs) if (x < o.x + o.w + gapRoom && x + k.w + gapRoom > o.x) { x = o.x + o.w + gapRoom; moved = true; }
    }
    const o = { kind, x, w: k.w, h: k.h, bottom: k.bottom, hit: false, done: false, seed: s.rand(), by: by || "" };
    s.obs.push(o);
    // The next obstacle keeps its room after this one too.
    s.untilNext = Math.max(s.untilNext, x + k.w + gapRoom - (s.W + 20));
    return o;
  }

  function clear(s, o) {
    const k = KINDS[o.kind];
    s.combo = s.time - s.lastClear <= C.COMBO_WINDOW ? Math.min(C.MAX_COMBO, s.combo + 1) : 1;
    s.lastClear = s.time;
    s.bestCombo = Math.max(s.bestCombo, s.combo);
    const gain = k.points * s.combo;
    s.score += gain;
    const before = s.bugs;
    s.bugs += k.bugs;
    if (o.kind === "conflict") s.conflicts++;
    s.events.push({ type: "clear", o, gain, combo: s.combo });
    // Patch's hotfix: every 10 bugs squashed brings back a lost life.
    const every = s.perks.hotfix;
    if (every && Math.floor(s.bugs / every) > Math.floor(before / every) && s.lives < s.maxLives) {
      s.lives++;
      s.events.push({ type: "life" });
    }
  }

  function hit(s, o) {
    o.hit = true;
    if (s.invuln > 0) return;
    s.invuln = C.INVULN;
    s.combo = 0;
    if (s.shield > 0) { s.shield--; s.events.push({ type: "shield", o }); return; }
    s.lives--;
    s.events.push({ type: "hit", o });
    if (s.lives <= 0) {
      s.mode = "over";
      s.killer = o;
      s.events.push({ type: "over", o });
    }
  }

  /**
   * Advances a running game by dt seconds. input: {jump: the jump key is down, pressed: it went down since the last
   * step, duck: ↓ is down}. Fills s.events with what happened (jump, doubleJump, land, clear, hit, shield, life,
   * day, over; in races also item, throw and slip) and returns "over" on the step the last life goes.
   */
  function step(s, dt, input) {
    s.events.length = 0;
    if (s.mode !== "run") return;
    const inp = input || {};
    dt = Math.min(dt, 0.05);
    s.time += dt;
    s.speed = Math.min(C.MAX_SPEED, s.speed + C.ACCEL * dt);
    const move = s.speed * dt;
    s.dist += move;
    s.scroll += move;
    const day = Math.floor(s.dist / C.DAY);
    if (day !== s.day) { s.day = day; s.events.push({ type: "day", day }); }

    const p = s.p, ph = s.phys;
    s.slip = Math.max(0, s.slip - dt);
    if (inp.pressed && s.slip <= 0) {
      if (!p.ground && p.airJumps > 0) {
        p.airJumps--;
        p.vy = ph.jump * C.DOUBLE;
        s.events.push({ type: "doubleJump" });
      } else p.buffer = C.BUFFER;
    }
    if (p.ground && p.buffer > 0) {
      p.vy = ph.jump; p.ground = false; p.buffer = 0; p.duck = 0;
      p.airJumps = s.perks.airJumps || 0;
      s.events.push({ type: "jump" });
    }
    p.buffer = Math.max(0, p.buffer - dt);
    if (p.ground) {
      const t = s.perks.duckTime != null ? s.perks.duckTime : C.DUCK_TIME;
      p.duck = !inp.duck ? 0 : t <= 0 ? 1 : Math.min(1, p.duck + dt / t);
    } else {
      if (!inp.jump && p.vy > ph.cut) p.vy = ph.cut;
      const fall = inp.duck ? ph.g * C.FAST_FALL * (s.perks.fastFall || 1) : 0;
      p.vy -= (ph.g + fall) * dt;
      p.y += p.vy * dt;
      if (p.y <= 0) {
        p.y = 0; p.vy = 0; p.ground = true;
        if (inp.duck) p.duck = s.perks.duckTime === 0 ? 1 : 0;
        s.events.push({ type: "land" });
      }
    }
    s.invuln = Math.max(0, s.invuln - dt);

    for (const o of s.obs) o.x -= move;
    const h = height(p), back = C.PX + C.HIT_X + C.INSET;
    for (const o of s.obs) {
      if (!o.hit && hits(p.y, h, o)) {
        if (o.kind === "box") take(s, o);
        else if (o.kind === "peel") slip(s, o);
        else { hit(s, o); if (s.mode === "over") return "over"; }
      }
      if (!o.done && o.x + o.w < back) { o.done = true; if (!o.hit && !KINDS[o.kind].special) clear(s, o); }
    }
    s.obs = s.obs.filter(o => o.x + o.w > -60);
    s.untilNext -= move;
    if (s.items) s.untilBox -= move;
    if (s.untilNext <= 0) spawn(s);
  }

  /** Where a run is in the sprint: the sprint (counting on from `sprint` after each release day) and its day. */
  function when(dist, sprint) {
    const d = Math.floor(Math.max(0, dist) / C.DAY), i = d % 6;
    return { sprint: sprint == null ? null : sprint + Math.floor(d / 6), day: i + 1, name: DAYS[i], label: DAY_LABELS[i] };
  }

  const pad = n => String(Math.max(0, Math.floor(n))).padStart(5, "0");

  return { C, KINDS, ITEMS, PERKS, DAYS, DAY_LABELS, rng, physics, create, start, idle, step, drop, hits, height, gap, when, pad };
});
