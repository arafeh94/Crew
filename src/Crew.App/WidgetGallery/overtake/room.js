// Overtake's race rooms, without the page: the shared scheme (crew-room.js: what is stored on the team's game task,
// joining, invites, the lobby) with Overtake's own keys and messages, so it can share a task with the other games.
// Everyone drives their own car and sends where it is twenty times a second. Loaded by index.html
// (window.OvertakeRoom, after crew-room.js and tracks.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./crew-room.js"), require("./tracks.js"));
  else root.OvertakeRoom = make(root.CrewRoom, root.OvertakeTracks);
})(typeof self !== "undefined" ? self : this, function (CrewRoom, Tracks) {
  const { num, int, isObj } = CrewRoom.check;
  const COLORS = ["#3B82F6", "#F97316", "#22A06B", "#8B5CF6", "#E5484D", "#EAB308", "#14B8A6", "#EC4899"];
  const LAPS = [3, 5, 10];
  const round = (v, n) => Math.round(v * n) / n;
  const color = v => int(v, 0, COLORS.length - 1);
  const map = v => Tracks.byId(v) ? v : Tracks.MAPS[0].id;
  const laps = v => LAPS.includes(v) ? v : 5;
  const time = v => num(v, 0, 36000);

  /** Your car to send: tm (the race's clock, ms, to drop late ones), where, which way, how fast, how far along. */
  function snap(g) {
    return { t: "snap", tm: Math.round(g.time * 1000), x: round(g.x, 10), y: round(g.y, 10), a: round(g.a, 1000), vx: Math.round(g.vx), vy: Math.round(g.vy), p: Math.round(g.p), l: g.lap, sp: g.spin > 0 ? 1 : 0 };
  }

  /** A car sent by another player, checked, or null. */
  function readSnap(m) {
    if (!isObj(m) || !["tm", "x", "y", "a", "p"].every(k => Number.isFinite(m[k]))) return null;
    return { tm: num(m.tm, 0, 1e9), x: num(m.x, 0, Tracks.W), y: num(m.y, 0, Tracks.H), a: num(m.a, -1e5, 1e5), vx: num(m.vx, -600, 600), vy: num(m.vy, -600, 600), p: num(m.p, -1e6, 1e6), lap: int(m.l, 1, 10), spin: !!m.sp };
  }

  /** The starting grid from the room's players: each keeps their colour unless someone in front already has it. */
  function grid(players) {
    const used = new Set();
    return (players || []).slice(0, CrewRoom.MAX).map(p => {
      let c = color(p.color);
      while (used.has(c)) c = (c + 1) % COLORS.length;
      used.add(c);
      return { id: p.id, color: c };
    });
  }

  /** Who is in front: finished first (the fastest first), then the furthest along; players who left come last. */
  function order(list) {
    return (list || []).slice().sort((a, b) => (!!a.left - !!b.left) || (!!b.time - !!a.time) || (a.time && b.time ? a.time - b.time : b.p - a.p));
  }

  /** The result everyone gets: order()'s list with only what is shown. time 0: didn't finish. */
  const ranking = list => order(list).map(r => ({ id: r.id, name: r.name, color: color(r.color), time: time(r.time), best: time(r.best), left: !!r.left }));

  /**
   * Overtake's own messages (the shared ones are in crew-room.js): setup (the host's map and laps, shown in the
   * room) · start (the host's clock time to start at, the map, the laps and the grid) · snap (a car) · done (someone
   * finished: their time and best lap) · results (the ranking).
   */
  const scheme = CrewRoom.make({
    prefix: "overtake", game: "Overtake", emoji: "\u{1F3CE}\u{FE0F}", play: "race",
    profile: v => ({ color: color(v.color) }),
    messages: {
      setup: m => ({ map: map(m.map), laps: laps(m.laps) }),
      start: (m, c) => ({
        at: num(m.at, 0, 1e15), map: map(m.map), laps: laps(m.laps),
        grid: (Array.isArray(m.grid) ? m.grid : []).slice(0, CrewRoom.MAX).map(p => c.isObj(p) && c.account(p.id) ? { id: p.id, color: color(p.color) } : null).filter(Boolean),
      }),
      snap: m => ({ raw: m }),
      done: m => time(m.time) > 0 ? { time: time(m.time), best: time(m.best) } : null,
      results: (m, c) => ({
        ranking: (Array.isArray(m.ranking) ? m.ranking : []).slice(0, CrewRoom.MAX)
          .map(r => c.isObj(r) && c.account(r.id) ? { id: r.id, name: c.name(r.name), color: color(r.color), time: time(r.time), best: time(r.best), left: !!r.left } : null).filter(Boolean),
      }),
    },
  });

  return { ...scheme, COLORS, LAPS, snap, readSnap, grid, order, ranking };
});
