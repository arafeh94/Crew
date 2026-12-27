// A running match and the room around it, without the page. Every PC plays the same frames from the same buttons. A player's
// own buttons count after a tiny delay; the other's are guessed (still holding what they held) until they arrive, and when
// the guess was wrong the match goes back and plays those frames again, so nobody waits for the network.
// The page calls pump(now) often (from a worker too, so a hidden tab keeps time) and draws `s`.
// Loaded by index.html (window.MaskMatch, after sim.js, bot.js and room.js) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(require("./sim.js"), require("./bot.js"), require("./room.js")); else root.MaskMatch = make(root.MaskSim, root.MaskBot, root.MaskRoom); })(typeof self !== "undefined" ? self : this, function (Sim, Bot, R) {
  const MS = 1000 / 60, BACK = 10, DELAY = 2, SENT = 24, CHECK = 120, RING = 16;
  /**
   * o: {g: bout number, need, seats: [{kind: "local" | "bot" | "far", f, name, id, level, input()}, …], now, send(message), on(event, data), random}.
   * Events: "seen" (what happened, for sparks and sound), "over" (0, 1 or -1), "drift" (the PCs no longer agree).
   */
  function create(o) {
    const far = o.seats.map(p => p.kind === "far"), live = far.some(Boolean), mine = far.findIndex(x => !x), watch = far.every(Boolean), delay = live && !watch ? DELAY : 0, on = o.on || (() => {}), send = o.send || (() => {});
    const s = Sim.create({ a: o.seats[0].f, b: o.seats[1].f, need: o.need }), bots = o.seats.map((p, i) => p.kind === "bot" ? Bot.create(i, p.level, o.random) : null);
    const M = { s, seats: o.seats, mine: watch ? -1 : mine, watch, live, over: false, paused: false, waiting: 0, g: o.g || 0, rolled: 0, back: 0, last: o.now };
    const inputs = [[0], [0]], known = [0, 0], ring = Array.from({ length: RING }, () => new Int32Array(s.length)), told = new Map(), sums = new Map(), asked = [0, 0]; let span = MS, next = o.now + MS, ahead = 0, theirs = 0, dirty = 0;
    for (let i = 0; i < 2; i++) if (!far[i]) for (let n = 1; n <= delay; n++) { inputs[i][n] = 0; known[i] = n; }
    const keep = () => ring[s[0] % RING].set(s), at = (i, n) => n <= known[i] ? inputs[i][n] : inputs[i][known[i]] || 0, sure = () => Math.min(known[0], known[1]);
    keep();
    function play(again) {
      const n = s[0] + 1, ev = []; Sim.tick(s, at(0, n), at(1, n), ev); keep();
      // a frame played again shows only what was not shown the first time
      let had = told.get(n); if (!had) told.set(n, had = new Set()); told.delete(n - 40); const fresh = ev.filter(e => { const k = e.k + e.who + (e.n || "") + (e.kind || ""); for (let d = -3; d <= 3; d++) if ((again || d === 0) && told.get(n + d) && told.get(n + d).has(k)) return false; had.add(k); return true; }); if (fresh.length) on("seen", fresh);
    }
    /** Goes back to the first wrong guess and plays from there. */
    function mend() { if (!dirty || dirty > s[0]) { dirty = 0; return; } const to = s[0], from = dirty - 1; dirty = 0; M.back = to - from; M.rolled++; s.set(ring[from % RING]); while (s[0] < to) play(true); }
    function check() { const n = Math.floor(Math.min(sure(), s[0]) / CHECK) * CHECK; if (!live || !n || sums.has(n) || n < s[0] - RING + 2) return; const h = Sim.hash(ring[n % RING]); sums.set(n, h); if (!watch) send({ t: "sum", g: M.g, n, h }); }
    M.pump = now => {
      if (M.over || M.paused) return; if (now - next > 1500) next = now; mend();
      for (let k = 0; k < (watch ? 12 : 5) && now >= next; k++) {
        const f = s[0] + 1; if (watch ? f > sure() : f > sure() + BACK) { M.waiting += now - M.last; next = now + 4; break; }     // too far ahead of the other PC
        M.waiting = 0; for (let i = 0; i < 2; i++) if (!far[i]) { inputs[i][f + delay] = (bots[i] ? bots[i](s) : o.seats[i].input()) & 255; known[i] = f + delay; }
        play(false); if (live && !watch) { const n = known[mine]; send({ t: "in", g: M.g, n, s: inputs[mine].slice(Math.max(1, n - SENT + 1), n + 1), v: Math.max(-999, Math.min(999, f - known[1 - mine])) }); }
        const lead = watch ? (sure() - s[0] > 6 ? -3 : 0) : live ? (ahead = f - known[1 - mine], ahead - theirs) : 0;                 // the PC that runs ahead slows a little
        span = MS * (s[Sim.G.slow] > 0 && !s[Sim.G.stop] ? 2 : 1) * (lead > 2 ? 1.12 : lead < -2 ? .94 : 1); next += span;
      }
      M.last = now; check(); const sureNow = live ? Math.min(sure(), s[0]) : s[0];
      if (s[Sim.G.phase] === Sim.PH.over && (!live || sureNow >= s[0] || ring[Math.max(0, sureNow) % RING][Sim.G.phase] === Sim.PH.over)) { M.over = true; on("over", s[Sim.G.won]); }
      for (let i = 0; i < 2; i++) if (far[i] && asked[i] && now - asked[i] > 250) { asked[i] = now; send({ t: "need", g: M.g, p: i, n: known[i] + 1 }); }
    };
    /** For drawing between two frames: the one before, and how far the clock is from it to this one (0 to 1). Screens draw more often than 60 times a second. */
    M.before = () => { const p = ring[(s[0] + RING - 1) % RING]; return s[0] && p[0] === s[0] - 1 ? p : s; };
    M.part = now => M.paused || M.over ? 1 : Math.min(1, Math.max(0, 1 - (next - now) / span));
    /** Buttons of the player in seat i, up to frame n. */
    function fill(i, n, list) {
      const first = n - list.length + 1; if (n <= known[i]) return; if (first > known[i] + 1) { if (!asked[i]) { asked[i] = M.last || 1; send({ t: "need", g: M.g, p: i, n: known[i] + 1 }); } return; }
      asked[i] = 0; for (let f = known[i] + 1; f <= n; f++) { const v = list[f - first], guess = inputs[i][known[i]] || 0; if (f <= s[0] && v !== guess && !dirty) dirty = f; inputs[i][f] = v; }
      // the guess was "still holding what they held at the last known frame"
      known[i] = n;
    }
    M.heard = m => {
      if (m.g !== M.g) return; const i = o.seats.findIndex(p => p.id === m.from);
      if (m.t === "need") { if (!far[m.p] && known[m.p] >= m.n) send({ t: "more", g: M.g, n: Math.min(known[m.p], m.n + R.MOST - 1), s: inputs[m.p].slice(m.n, m.n + R.MOST) }); return; }
      if (i < 0 || !far[i]) return;
      if (m.t === "in") { theirs = m.v; fill(i, m.n, m.s); } else if (m.t === "more") fill(i, m.n, m.s);
      else if (m.t === "sum" && !M.over) { const h = sums.get(m.n); if (h != null && h !== m.h) { if (!watch) send({ t: "ended", g: M.g, p: -1 }); M.drift(); } }
    };
    M.pause = v => { if (live) return false; M.paused = v; next = 0; return true; };
    M.drift = () => { if (!M.over) { M.over = true; on("drift"); } };
    M.leave = i => { if (!M.over) { M.over = true; on("left", i); } };
    return M;
  }

  /**
   * The room: who is in it, the rules, and the matches one after another. o: {party(on) → a CrewParty, me: {id, name}, fighter() → my
   * fighter's number, input(), now(), on(event, data)}: "change", "begin" (the match), "match" ([event, data] of it), "result" ({won, lost, setup}), "back", "error", "closed".
   */
  function room(o) {
    const L = { setup: R.setup({}), match: null, start: null, closed: false, bout: 0 }, on = o.on || (() => {}), guest = () => net.role === "guest", players = () => net.players().filter(p => p.host || p.state === "open");
    const net = L.net = o.party((e, d) => {
      if (e === "change") { if (net.role === "host") gather(); on("change"); } else if (e === "message") heard(d); else if (e === "error") on("error", d);
      else if (e === "closed") { L.closed = true; if (L.match) L.match.over = true; on("closed", L.leaving ? null : d); }
    });
    const isHost = id => net.players().some(p => p.host && p.id === id), tell = () => net.broadcast({ t: "setup", ...L.setup });
    function gather() { L.setup = R.gather(L.setup, players().map(p => p.id)); tell(); }
    function begin(m) {
      L.started = m; L.bout = m.g; const seat = p => ({ kind: p.id === o.me.id ? "local" : "far", id: p.id, name: p.name, f: p.f, input: o.input }), M = L.match = create({ g: m.g, need: m.need, seats: [seat(m.a), seat(m.b)], now: o.now(), send: x => net.broadcast(x), on: (e, d) => { if (L.match !== M && M) return; if (e === "drift") { if (!guest()) net.setState("open"); } if (e === "over") finish(d); else if (e === "left") finish(1 - d, true); on("match", [e, d]); } });
      on("begin", M);
    }
    function finish(w, walked) {   // everyone sees the same end; the host writes it down
      const a = L.started.a, b = L.started.b, won = w < 0 ? null : w ? b : a, lost = w < 0 ? null : w ? a : b; if (!guest()) { L.setup = R.gather(R.after(L.setup, won && won.id, lost && lost.id), players().map(p => p.id)); tell(); net.setState("open"); } on("result", { won, lost, walked: !!walked });
    }
    function heard(m) {
      if (m.t === "setup" && guest()) { L.setup = R.setup(m); on("change"); } else if (m.t === "start" && guest() && isHost(m.from)) begin(m);
      else if (m.t === "back" && guest()) { L.match = null; on("back"); }
      else if (m.t === "leave") { if (L.match && !guest()) { const i = L.match.seats.findIndex(p => p.id === m.from); if (i >= 0 && !L.match.over) { net.broadcast({ t: "ended", g: L.match.g, p: i }); L.match.leave(i); } } }
      else if (m.t === "ended") { if (L.match && m.g === L.match.g) { if (m.p >= 0 && guest() && isHost(m.from)) L.match.leave(m.p); else if (m.p < 0 && (isHost(m.from) || L.match.seats.some(p => p.id === m.from))) { if (!guest()) net.broadcast(m); L.match.drift(); } } }
      else if (L.match) L.match.heard(m);
    }
    L.change = part => { if (guest() || L.match && !L.match.over) return; L.setup = R.setup({ ...L.setup, ...part, ...(part.mode ? { out: [], champion: "" } : {}) }); tell(); on("change"); };
    /** Tells the room which fighter I took, and whether I am ready. */
    L.ready = yes => { L.isReady = !!yes; if (guest()) net.broadcast({ t: "ready", name: o.me.name, f: o.fighter(), ready: !!yes }); else { net.refresh(); on("change"); } };
    /** Why the host can't start yet, or "". */
    L.problem = () => { if (net.connecting()) return "Someone is still joining."; const two = R.next(L.setup); if (!two) return "Invite someone to fight."; const p = players().find(x => two.includes(x.id) && !x.host && !x.ready); return p ? `Waiting for ${p.name}.` : ""; };
    L.begin = () => { if (guest() || L.match && !L.match.over || L.problem()) return false; const two = R.next(L.setup).map(id => { const p = players().find(x => x.id === id); return { id, name: p.name, f: id === o.me.id ? o.fighter() : p.f || 0 }; }), m = { g: L.bout + 1, need: L.setup.need, a: two[0], b: two[1] }; net.setState("playing"); net.broadcast({ t: "start", ...m }); begin(m); return true; };
    L.back = () => { if (guest()) return; L.match = null; net.broadcast({ t: "back" }); net.setState("open"); gather(); on("back"); };
    L.leave = () => { L.leaving = true; return net.leave(); };
    return L;
  }
  return { MS, create, room };
});
