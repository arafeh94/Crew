// Overtake's driving, without the page: one car on a track, its laps and times, what it bumps into. Each player's
// Crew drives its own car; the others are only positions to bump into. Loaded by index.html (window.Overtake) and by
// the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./tracks.js"));
  else root.Overtake = make(root.OvertakeTracks);
})(typeof self !== "undefined" ? self : this, function (Tracks) {
  const { W, H, HALF, LINE } = Tracks;
  const STEP = 1 / 120;
  const TOP = 330, REVERSE = -70, PUSH = 300, BRAKE = 430, COAST = 80, TURN = 3.4;
  const LOST = 95, LOST_FOR = 0.8;      // this far from its road for this long: put back on it
  const SPIN = 0.9;                     // seconds an oil slick spins the car
  const LAPS = [3, 5, 10], MAX_CARS = 4;

  /** A car on its place of the grid (slot 0 is in front), waiting for go. */
  function create(track, laps, slot) {
    const s = LINE - 32 - (slot || 0) * 34, p = track.at(s, (slot || 0) % 2 ? 17 : -17);
    return {
      track, laps, mode: "ready", time: 0, left: 0, events: [],
      x: p.x, y: p.y, a: p.a, vx: 0, vy: 0, s: ((s % track.len) + track.len) % track.len, p: s - LINE,
      lap: 1, lapAt: 0, last: 0, best: 0, total: 0,
      spin: 0, slick: -1, lost: 0, wrong: 0, off: false, bumped: 0,
    };
  }

  const start = g => { g.mode = "run"; };
  const speed = g => Math.hypot(g.vx, g.vy);
  /** Shown on screen; not the map's units. */
  const kmh = g => Math.round(speed(g) * 0.8);

  /** Moves the game on by dt seconds in fixed steps. A long gap (a hidden page) passes on the clock only. */
  function advance(g, dt, input, others) {
    if (g.mode !== "run") return;
    if (dt > 0.25) { g.time += dt - 0.05; dt = 0.05; }
    g.left += dt;
    while (g.left >= STEP && g.mode === "run") { g.left -= STEP; step(g, STEP, input || {}, others || []); }
  }

  function step(g, dt, input, others) {
    const T = g.track, map = T.map;
    g.time += dt;
    g.bumped = Math.max(0, g.bumped - dt);

    const at = T.project(g.x, g.y, g.s);
    g.off = at.d > HALF + 6;
    const cos = Math.cos(g.a), sin = Math.sin(g.a);
    let f = g.vx * cos + g.vy * sin, l = -g.vx * sin + g.vy * cos; // along the car, and sideways

    let grip = map.grip;
    const on = T.slicks.findIndex(k => ((g.x - k.x) / (k.rx + 6)) ** 2 + ((g.y - k.y) / (k.ry + 8)) ** 2 < 1);
    if (on >= 0 && T.slicks[on].kind === "ice") grip = 0.7;
    else if (on >= 0 && g.slick !== on && Math.abs(f) > 90) { g.spin = SPIN; f *= 0.55; g.events.push({ type: "spin" }); }
    g.slick = on;

    if (g.spin > 0) { g.spin = Math.max(0, g.spin - dt); f -= f * 0.8 * dt; }
    else {
      if (input.up) f += f < 0 ? BRAKE * dt : PUSH * (1 - f / TOP) * dt;
      else if (input.down) f = f > 0 ? Math.max(0, f - BRAKE * dt) : Math.max(REVERSE, f - 160 * dt);
      else f -= Math.sign(f) * Math.min(Math.abs(f), COAST * dt);
      const turn = (input.right ? 1 : 0) - (input.left ? 1 : 0);
      if (turn) g.a += turn * TURN * Math.min(1, Math.abs(f) / 90) * (f < 0 ? -1 : 1) * dt;
    }
    if (g.off && f > map.grass) f = Math.max(map.grass, f - 520 * dt);
    l *= Math.exp(-grip * dt);
    g.vx = f * cos - l * sin; g.vy = f * sin + l * cos;
    g.x += g.vx * dt; g.y += g.vy * dt;

    hitThings(g);
    hitCars(g, others);
    if (g.x < 8 || g.x > W - 8) { g.x = Math.min(W - 8, Math.max(8, g.x)); g.vx = 0; }
    if (g.y < 8 || g.y > H - 8) { g.y = Math.min(H - 8, Math.max(8, g.y)); g.vy = 0; }

    // Along the lap: the shortest way round from where it was.
    const now = T.project(g.x, g.y, g.s);
    let d = now.s - g.s;
    if (d > T.len / 2) d -= T.len; else if (d < -T.len / 2) d += T.len;
    g.s = now.s; g.p += d;
    g.wrong = d < -0.2 ? g.wrong + dt : d > 0 ? 0 : g.wrong;

    if ((map.water || []).some(w => g.x > w[0] && g.x < w[2] && g.y > w[1] && g.y < w[3])) reset(g, "splash");
    else {
      g.lost = now.d > LOST ? g.lost + dt : 0;
      if (g.lost > LOST_FOR) reset(g, "reset");
    }

    if (g.p >= g.lap * T.len) {
      g.last = g.time - g.lapAt; g.lapAt = g.time;
      const best = !g.best || g.last < g.best;
      if (best) g.best = g.last;
      if (g.lap >= g.laps) { g.mode = "done"; g.total = g.time; g.events.push({ type: "finish", time: g.total }); }
      else { g.lap++; g.events.push({ type: "lap", lap: g.lap, time: g.last, best }); }
    }
  }

  /** Back in the middle of the road where it left it, standing still. */
  function reset(g, why) {
    const p = g.track.at(g.s, 0);
    Object.assign(g, { x: p.x, y: p.y, a: p.a, vx: 0, vy: 0, lost: 0, spin: 0, wrong: 0 });
    g.events.push({ type: why || "reset" });
  }

  /** Pushes the car out along (nx, ny) and stops what drives it in; keeps `back` of that as a bounce. */
  function push(g, nx, ny, depth, back) {
    g.x += nx * depth; g.y += ny * depth;
    const into = g.vx * nx + g.vy * ny;
    if (into < 0) { g.vx -= nx * into * (1 + back); g.vy -= ny * into * (1 + back); }
    return -into;
  }

  function hitThings(g) {
    for (const t of g.track.things) {
      let nx, ny, gap;
      if (t.w) {
        const cx = Math.min(t.x + t.w, Math.max(t.x, g.x)), cy = Math.min(t.y + t.h, Math.max(t.y, g.y));
        const dx = g.x - cx, dy = g.y - cy, d = Math.hypot(dx, dy);
        if (d > 13 || d === 0) continue; // blocks are far enough from the road that a car can't get inside one
        nx = dx / d; ny = dy / d; gap = 13 - d;
      } else {
        const dx = g.x - t.x, dy = g.y - t.y, d = Math.hypot(dx, dy) || 0.01, r = t.r * 0.8 + 11;
        if (d > r) continue;
        nx = dx / d; ny = dy / d; gap = r - d;
      }
      if (push(g, nx, ny, gap, 0.3) > 60) bump(g);
    }
  }

  // A car is two circles, front and back. Each player moves only their own car, by half the overlap: the other half
  // is the other player's, on their PC.
  const ENDS = [11, -11], ROUND = 12;
  function hitCars(g, others) {
    for (const o of others) {
      let deep = null;
      for (const i of ENDS) for (const j of ENDS) {
        const dx = g.x + Math.cos(g.a) * i - o.x - Math.cos(o.a) * j, dy = g.y + Math.sin(g.a) * i - o.y - Math.sin(o.a) * j, d = Math.hypot(dx, dy) || 0.01;
        if (d < 2 * ROUND && (!deep || d < deep.d)) deep = { d, nx: dx / d, ny: dy / d };
      }
      if (!deep) continue;
      const { nx, ny, d } = deep, closing = -((g.vx - (o.vx || 0)) * nx + (g.vy - (o.vy || 0)) * ny);
      g.x += nx * (2 * ROUND - d) / 2; g.y += ny * (2 * ROUND - d) / 2;
      if (closing > 0) { g.vx += nx * closing * 0.6; g.vy += ny * closing * 0.6; if (closing > 60) bump(g); }
    }
  }

  function bump(g) { if (!g.bumped) g.events.push({ type: "bump" }); g.bumped = 0.4; }

  /** 75.21 → "1:15.21" (hundredths; "–" for no time). */
  function clock(t, digits) {
    if (!(t > 0)) return "\u2013";
    const n = digits == null ? 2 : digits, unit = 10 ** n, all = Math.floor(t * unit + 1e-6), m = Math.floor(all / (60 * unit)), s = (all - m * 60 * unit) / unit;
    return `${m}:${s.toFixed(n).padStart(n ? n + 3 : 2, "0")}`;
  }

  return { STEP, TOP, LAPS, MAX_CARS, create, start, advance, step, reset, speed, kmh, clock };
});
