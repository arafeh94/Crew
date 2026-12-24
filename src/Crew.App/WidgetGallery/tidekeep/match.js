// A running match and the room around it, without the page. The host collects everyone's orders and sends them out ten
// times a second; every PC plays the same orders in the same world, and they compare a number every ten seconds.
// The page calls pump(now) often (from a worker, so a hidden tab keeps time), draws `w`, and gives orders with say().
// Loaded by index.html (window.TideMatch, after room.js and bot.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./room.js"), require("./sim.js"), require("./bot.js"));
  else root.TideMatch = make(root.TideRoom, root.TideSim, root.TideBot);
})(typeof self !== "undefined" ? self : this, function (R, Sim, Bot) {
  const MS = 1000 / Sim.TICKS, CHECK = 100, TURN = 80, NAMED = 3000, WAITING = 200;

  /**
   * o: {start: the start message, me: my account id ("" solo), role: "solo" | "host" | "guest", send(message), now,
   *     on(event, data)}: "tick" (what happened), "drift" (the PCs no longer show the same match), "left" (seat).
   */
  function create(o) {
    const s = o.start, ids = s.slots.map(x => x.id), guest = o.role === "guest", live = o.role !== "solo", sums = new Map();
    const w = Sim.create({ map: s.map, mode: s.mode, seed: s.seed, goods: s.goods, tides: s.tides, peace: s.peace, players: s.slots.map(x => ({ name: x.name, team: x.team, bot: x.bot })) });
    const M = { w, setup: s, me: ids.indexOf(o.me), role: o.role, live, paused: false, over: false, last: o.now, next: o.now + 400, pending: [], turns: [] };
    const on = o.on || (() => {}), send = m => { if (live) o.send(m); };

    /** As many waiting orders as fit in one message: at most 80, naming 3,000 troops between them. */
    function take() { let n = 0, named = 0; while (n < M.pending.length && n < TURN) { named += (M.pending[n][1].ids || []).length; if (n && named > NAMED) break; n++; } return M.pending.splice(0, n); }
    function drift() { if (M.over) return; M.over = true; if (o.role === "host") send({ t: "ended" }); on("drift"); }
    function advance(orders, due) {
      const ev = Sim.tick(w, orders, Bot.think); M.last = due;
      if (live && w.tick % CHECK === 0) { const h = Sim.hash(w); if (guest) send({ t: "sum", n: w.tick, h }); else { sums.set(w.tick, h); sums.delete(w.tick - 30 * CHECK); } }
      if (w.over) M.over = true; on("tick", ev);
    }
    /** Runs the ticks that are due. Each counts from when it was due, not from when it ran, so nobody's walk waits for one. */
    M.pump = now => {
      if (M.over || M.paused) return;
      if (!guest) {
        if (now - M.next > 3000) M.next = now;                                    // the PC slept: go on from here
        for (let i = 0; i < 6 && now >= M.next && !M.over; i++) { const c = take(); send({ t: "turn", n: w.tick + 1, c }); const due = M.next; M.next += MS; advance(c, due); }
        return;
      }
      for (let i = 0; i < 12 && M.turns.length && !M.over && (M.turns.length > 3 || now >= M.next); i++) {   // behind: catch up
        const t = M.turns.shift(); if (t.n <= w.tick) continue; if (t.n !== w.tick + 1) return drift();      // one is missing: it can't be the same match
        const due = Math.max(M.next, now - MS); M.next = due + MS * (M.turns.length > 1 ? .9 : 1); advance(t.c, due);
      }
    };
    /** My order. It takes effect when it comes back in a turn, on every PC at the same tick. */
    M.say = c => {
      if (M.over || M.me < 0 || !w.players[M.me].alive) return false; const x = R.order(c && c.ids ? { ...c, ids: c.ids.slice(0, R.MOST) } : c); if (!x) return false;
      if (guest) send({ t: "orders", c: [x] }); else M.pending.push([M.me, x]); return true;
    };
    M.pause = on_ => { if (live) return false; M.paused = on_; M.next = Math.max(M.next, M.last); return true; };
    M.heard = m => {
      if (M.over) { if (!guest && m.t === "sum") { const had = sums.get(m.n); if (had != null && had !== m.h) on("drift"); } return; }
      const i = ids.indexOf(m.from);
      if (guest) { if (m.t === "turn") M.turns.push(m); else if (m.t === "ended") drift(); }
      else if (i < 0) return;
      else if (m.t === "orders") { for (const c of m.c) if (M.pending.reduce((n, x) => n + (x[0] === i), 0) < WAITING) M.pending.push([i, c]); }
      else if (m.t === "leave") { M.pending.push([i, { t: "left" }]); on("left", i); }           // a bot plays on for them
      else if (m.t === "sum") { const had = sums.get(m.n); if (had != null && had !== m.h) drift(); }
    };
    return M;
  }

  /**
   * The room: who is in it, the rules, and the match. o: {party(on) → a CrewParty, me: {id, name}, setup, now(), seed(),
   * on(event, data)}: "change" (seats, rules or who is ready), "begin" (the match), "match" ([event, data] of it),
   * "back" (to the lobby), "error" (text), "closed" (why).
   */
  function room(o) {
    const L = { setup: R.setup(o.setup || {}), match: null, closed: false }, on = o.on || (() => {}), guest = () => net.role === "guest", players = () => net.players();
    const net = L.net = o.party((e, d) => {
      if (e === "change") { if (net.role === "host" && !L.match) gather(); on("change"); }
      else if (e === "message") heard(d); else if (e === "error") on("error", d);
      else if (e === "closed") { L.closed = true; if (L.match) L.match.over = true; on("closed", L.leaving ? null : d); }   // no reason to give someone who left
    });
    function tell() { net.broadcast({ t: "setup", ...L.setup }); }
    function gather() { L.setup = R.setup({ ...L.setup, slots: R.seat(L.setup.slots, players().filter(p => p.host || p.state === "open")) }); tell(); }
    function begin(start) { L.setup = R.setup(start); const m = L.match = create({ start, me: o.me.id, role: net.role, now: o.now(), send: x => net.broadcast(x), on: (e, d) => on("match", [e, d]) }); on("begin", m); }
    function heard(m) {
      if (m.t === "setup" && guest() && !L.match) { L.setup = R.setup(m); on("change"); }
      else if (m.t === "team" && !guest() && !L.match) L.team(m.from, m.team);
      else if (m.t === "start" && guest() && !L.match) begin({ ...R.setup(m), seed: m.seed });
      else if (m.t === "back" && guest()) { L.match = null; on("back"); }
      else if (L.match) L.match.heard(m);
    }
    /** Host: changes the rules or the seats. */
    L.change = part => { if (guest() || L.match) return; L.setup = R.setup({ ...L.setup, ...part }); tell(); on("change"); };
    /** The side someone plays on: the host sets anyone's, a guest their own. */
    L.team = (id, team) => { if (guest()) return id === o.me.id && net.broadcast({ t: "team", team }); L.change({ slots: L.setup.slots.map(s => s.id === id && id ? { ...s, team } : s) }); };
    L.ready = yes => { if (guest()) net.broadcast({ t: "ready", name: o.me.name, ready: !!yes }); };
    /** Why the host can't start yet, or "". */
    L.problem = () => { if (net.connecting()) return "Someone is still joining."; const p = players().find(x => !x.host && !x.ready); return p ? `Waiting for ${p.name}.` : R.problem(L.setup); };
    L.start = () => { if (guest() || L.match || L.problem()) return false; const m = { ...R.setup(L.setup), seed: o.seed() }; net.setState("playing"); net.broadcast({ t: "start", ...m }); begin(m); return true; };
    /** Host: everyone back to the lobby, for another match. */
    L.back = () => { if (guest() || !L.match) return; L.match = null; net.broadcast({ t: "back" }); net.setState("open"); gather(); on("back"); };
    L.leave = () => { L.leaving = true; return net.leave(); };
    return L;
  }
  return { MS, create, room };
});
