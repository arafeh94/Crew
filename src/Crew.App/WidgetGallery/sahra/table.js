// Sahra's table host: runs one game for everyone at the table, without the page. It holds the game's full state,
// takes moves from the people seated (checked by the game's rules), lets the bots play the empty seats, and hands
// each seat its own view (only its own cards) after every change.
// Timing is the table's, so everyone sees the same pace: a bot "thinks" a moment before playing, a full trick stays
// on the table a moment before it is taken, and between rounds the table waits for everyone's Continue (30 s at
// most, so one person away doesn't hold everyone up).
// window.SahraTable.create(o) → a table; o: {engine, seed, opts, seats ([account id or null for a bot]),
// players ({id: name}), botNames, show (seat, view) (deliver a view; seat -1 = watchers), timer (setTimeout-like,
// for the tests), pace (1 = normal; 0 in tests)}.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.SahraTable = make();
})(typeof self !== "undefined" ? self : this, function () {
  const BOT_NAMES = ["Sami", "Rana", "Karim", "Lina", "Omar", "Dana"];

  function create(o) {
    const E = o.engine, pace = o.pace == null ? 1 : o.pace;
    const timer = o.timer || ((fn, ms) => setTimeout(fn, ms));
    const clear = o.clear || (t => clearTimeout(t));
    const opts = o.opts || {};
    const s = E.create({ seed: o.seed, target: opts.target, partners: opts.partners, dealer: o.dealer });
    const seats = o.seats.slice();
    // Bots take names nobody at the table has (a bot "Lina" beside Lina Saleh would confuse everyone).
    const taken = new Set(seats.filter(Boolean).map(id => String(o.players[id] || "").split(" ")[0].toLowerCase()));
    const spare = (o.botNames || BOT_NAMES).filter(n => !taken.has(n.toLowerCase()));
    let nextBot = 0;
    const names = seats.map(id => id ? (o.players[id] || "Someone") : spare[nextBot++ % spare.length]);
    let pending = null, endTimer = null, closed = false, watchers = o.watchers || [];

    const isBot = i => !seats[i];
    const roster = () => seats.map((id, i) => ({ id: id || null, name: names[i], bot: isBot(i) }));

    function viewFor(seat) {
      const v = E.view(s, seat);
      v.players = roster();
      v.opts = opts;
      v.table = s.seed; // which game this is: a new game at the same table starts over on screen
      v.room = !!o.room;
      return v;
    }

    function publish() {
      if (closed) return;
      for (let i = 0; i < seats.length; i++) if (seats[i]) o.show(i, viewFor(i));
      if (watchers.length) o.show(-1, viewFor(-1));
    }

    /** What happens next on its own: a trick taken, a bot's move, or the wait between rounds. */
    function pump() {
      if (closed || pending || s.phase === "over") return;
      if (s.phase === "collect") { later(() => { E.collect(s); }, 1150); return; }
      const who = E.waiting(s);
      if (s.phase === "end") {
        for (const i of who) if (isBot(i)) E.act(s, i, { type: "ready" });
        if (s.phase === "end" && !endTimer) endTimer = timer(() => { endTimer = null; if (s.phase === "end") { for (const i of E.waiting(s)) E.act(s, i, { type: "ready" }); publish(); pump(); } }, 30000 * pace || 0);
        if (s.phase !== "end") { clearEnd(); publish(); pump(); }
        return;
      }
      const bot = who.find(isBot);
      if (bot == null) return;
      const ms = s.game === "dama" ? 450 : s.phase === "play" || s.phase === "trix" ? 700 + (s.seq * 37) % 300 : 600;
      later(() => {
        if (E.waiting(s).includes(bot) && isBot(bot)) {
          const a = E.bot(s, bot, { level: opts.level || 2 });
          if (a) E.act(s, bot, a);
        }
      }, ms);
    }

    function later(fn, ms) {
      pending = timer(() => { pending = null; if (closed) return; fn(); publish(); pump(); }, ms * pace);
    }

    function clearEnd() { if (endTimer) { clear(endTimer); endTimer = null; } }

    /** A move from the person in `seat` (the host's own, or a guest's sent over the network). */
    function act(seat, a) {
      if (closed || seat < 0 || isBot(seat)) return "not now";
      const err = E.act(s, seat, a);
      if (err) { o.show(seat, viewFor(seat)); return err; } // send the view again: theirs was out of date
      if (s.phase !== "end") clearEnd();
      publish();
      pump();
      return null;
    }

    /** Someone left: a bot plays their seat from now on. */
    function leave(id) {
      const i = seats.indexOf(id);
      if (i < 0) { watchers = watchers.filter(w => w !== id); return; }
      seats[i] = null; names[i] = names[i] + " (bot)";
      publish();
      pump();
    }

    function start() { publish(); pump(); }
    function close() { closed = true; if (pending) clear(pending); clearEnd(); }

    return { start, act, leave, close, state: s, seats, view: viewFor, seatOf: id => seats.indexOf(id) };
  }

  return { create, BOT_NAMES };
});
