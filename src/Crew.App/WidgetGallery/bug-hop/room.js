// Bug Hop race rooms, without the page: the shared scheme (crew-room.js: what is stored on the team's Bug Hop task,
// joining, invites, the lobby) with Bug Hop's own keys and messages, and what a lane looks like on the wire.
// Every player runs their own course and sends what their lane looks like ~20 times a second; the page draws the
// others' lanes from that. Loaded by index.html (window.BugHopRoom, after crew-room.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./crew-room.js"));
  else root.BugHopRoom = make(root.CrewRoom);
})(typeof self !== "undefined" ? self : this, function (CrewRoom) {
  const { str, num, int } = CrewRoom.check;
  const KIND = ["bug", "blocker", "conflict", "box", "bomb", "peel"], PRIO = ["MEDIUM", "HIGH", "BLOCKER"];
  const DROPS = new Set(["bomb", "peel"]);
  const hopper = v => typeof v === "string" && /^[a-z]{1,12}$/.test(v) ? v : "ducky";

  // ---------- what players send each other

  /**
   * What a lane looks like now, to send: the hopper, the obstacles on screen, score and lives, and tm, the run's own
   * clock (ms), so the others can play it back smoothly whenever it arrives.
   */
  function snap(s, character) {
    return {
      t: "snap", tm: Math.round(s.time * 1000), sl: s.slip > 0 ? 1 : 0, c: character, s: s.score, b: s.bugs, l: s.lives, m: s.maxLives, sh: s.shield, y: Math.round(s.p.y),
      d: Math.round(s.p.duck * 100), v: s.invuln > 0 ? 1 : 0, sc: Math.round(s.scroll), sp: Math.round(s.speed), ds: Math.round(s.dist),
      o: s.obs.filter(o => (!o.hit || o.x > -60) && !(o.kind === "box" && o.hit)).slice(0, 10).map(o => [KIND.indexOf(o.kind), Math.round(o.x), o.key || "", o.keys ? o.keys[1] : "", Math.max(0, PRIO.indexOf(o.prio)), Math.round((o.seed || 0) * 100)]),
    };
  }

  /** A lane sent by another player, checked: what the page draws. kinds: the game's obstacle sizes (BugHop.KINDS). */
  function readSnap(m, kinds) {
    const obs = [];
    for (const a of Array.isArray(m.o) ? m.o.slice(0, 10) : []) {
      if (!Array.isArray(a)) continue;
      const kind = Number.isInteger(a[0]) ? KIND[a[0]] : undefined; // an unknown kind is dropped, not guessed
      if (!kind) continue;
      const k = kinds[kind], key = str(a[2], 24), o = { kind, x: num(a[1], -400, 6000), w: k.w, h: k.h, bottom: k.bottom, key: key || "BUG", prio: PRIO[int(a[4], 0, 2)], seed: int(a[5], 0, 99) / 100 };
      if (kind === "blocker") { o.keys = [key || "BUG", str(a[3], 24) || "BUG"]; o.prio = "BLOCKER"; }
      obs.push(o);
    }
    const lives = int(m.l, 0, 9);
    return {
      tm: num(m.tm, 0, 1e10), slip: m.sl ? 1 : 0, character: hopper(m.c), score: int(m.s, 0, 9999999), bugs: int(m.b, 0, 999999), lives, maxLives: Math.max(lives, int(m.m, 1, 9)), shield: int(m.sh, 0, 9),
      p: { y: num(m.y, 0, 1000), duck: num(m.d, 0, 100) / 100 }, invuln: m.v ? 1 : 0, scroll: num(m.sc, 0, 1e9), speed: num(m.sp, 0, 5000), dist: num(m.ds, 0, 1e9), obs,
    };
  }

  /** A run's end: {score, bugs, dist, character}. */
  const result = r => ({ score: int(r.score, 0, 9999999), bugs: int(r.bugs, 0, 999999), dist: int(r.dist, 0, 1e9), character: hopper(r.character) });

  /** The race's ranking: highest score first; a tie goes to whoever ran further. Players who left come last. */
  function ranking(list) {
    return (list || []).slice().sort((a, b) => (!!a.left - !!b.left) || b.score - a.score || b.dist - a.dist);
  }

  /**
   * Where each lane goes on a w×h screen: yours across the top half, the others sharing the bottom half in rows
   * (one lane each: the full screen when you race alone).
   */
  function lanes(n, w, h) {
    if (n <= 1) return [{ x: 0, y: 0, w, h }];
    const half = Math.round(h / 2), row = (h - half) / (n - 1);
    const out = [{ x: 0, y: 0, w, h: half }];
    for (let i = 0; i < n - 1; i++) out.push({ x: 0, y: Math.round(half + i * row), w, h: Math.round(half + (i + 1) * row) - Math.round(half + i * row) });
    return out;
  }

  /**
   * Bug Hop's own messages (the shared ones are in crew-room.js): start (the host's clock time to start at) · snap
   * (a lane) · drop (a bomb or peel for the players behind, at distance d, fewer points than score) · out (a run
   * ended) · results (the ranking).
   */
  const scheme = CrewRoom.make({
    prefix: "bughop", game: "Bug Hop", emoji: "\u{1F41B}", play: "race",
    profile: v => ({ character: hopper(v.character) }),
    messages: {
      start: m => ({ at: num(m.at, 0, 1e15) }),
      drop: m => DROPS.has(m.item) ? { item: m.item, d: num(m.d, 0, 1e9), score: int(m.score, 0, 9999999) } : null,
      snap: m => ({ raw: m }),
      out: m => result(m),
      results: (m, c) => ({
        ranking: (Array.isArray(m.ranking) ? m.ranking : []).slice(0, CrewRoom.MAX)
          .map(r => c.isObj(r) && c.account(r.id) ? { id: r.id, name: c.name(r.name), ...result(r), left: !!r.left } : null).filter(Boolean),
      }),
    },
  });

  return { ...scheme, snap, readSnap, result, ranking, lanes };
});
