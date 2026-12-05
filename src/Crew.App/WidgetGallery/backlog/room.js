// Backlog race rooms, without the page: what is stored on the team's game task and what players send each other.
// The same scheme as Bug Hop's rooms, with its own keys, so the two games can share a task.
//
// A room lives on the task as Jira issue properties, which notify nobody and don't show in Jira:
//   backlog.room.<id>             written by the host: who hosts, who is invited, open or playing, and the host's
//                                 answers to joins (WebRTC connection details)
//   backlog.join.<id>.<account>   written by a guest who wants in: their name and connection offer
// The invite itself is a comment on the task that @mentions the people invited, so Jira and Crew tell them.
// Once connected, players talk directly (WebRTC data channels): the host is the hub and passes each player's
// messages on to the others. Everyone plays the same tickets (the host's seed) on their own board and sends a
// picture of it ten times a second.
// Loaded by index.html (window.BacklogRoom) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.BacklogRoom = make();
})(typeof self !== "undefined" ? self : this, function () {
  const MAX = 4;                 // players in a room, the host included
  const STALE = 120000;          // a room its host hasn't refreshed for 2 minutes is gone
  const ROOM = "backlog.room.", JOIN = "backlog.join.";
  const ID = /^[a-z0-9]{6}$/;
  const STATES = new Set(["open", "playing"]);
  const BOARD = /^[.#IOTSZJLiotszjl]{200}$/;

  const str = (v, n) => typeof v === "string" ? v.slice(0, n) : "";
  const num = (v, lo, hi) => { const x = Number(v); return Number.isFinite(x) ? Math.min(hi, Math.max(lo, x)) : lo; };
  const int = (v, lo, hi) => Math.round(num(v, lo, hi));
  const isObj = v => v !== null && typeof v === "object" && !Array.isArray(v);
  const account = v => typeof v === "string" && /^[A-Za-z0-9:_-]{1,128}$/.test(v) ? v : null;
  const sdp = (v, type) => isObj(v) && v.type === type && typeof v.sdp === "string" && v.sdp.length > 10 && v.sdp.length < 20000 ? { type, sdp: v.sdp } : null;

  /** A new room id (or seed nonce): six lowercase letters or digits. */
  function newId(rand) {
    const r = rand || Math.random;
    let s = "";
    for (let i = 0; i < 6; i++) s += "abcdefghijklmnopqrstuvwxyz0123456789"[Math.floor(r() * 36)];
    return s;
  }

  const roomKey = id => ROOM + id;
  /** A property key may hold any account id: anything but letters, digits, _ and - becomes _. */
  const joinKey = (id, accountId) => JOIN + id + "." + String(accountId).replace(/[^A-Za-z0-9_-]/g, "_");
  /** The room id in a room property's key, or null. */
  const roomOf = key => { const m = /^backlog\.room\.([a-z0-9]{6})$/.exec(String(key)); return m ? m[1] : null; };
  /** Whether a property key is a join for this room. */
  const isJoin = (key, id) => String(key).startsWith(JOIN + id + ".");

  /** The room property as stored: {v, id, host: {id, name}, invited, state, at, answers}. */
  function roomDoc(room) {
    return {
      v: 1, id: room.id, host: { id: room.host.id, name: str(room.host.name, 80) }, invited: (room.invited || []).slice(0, 30),
      state: room.state, at: room.at, answers: room.answers || {},
    };
  }

  /** A room property read back, checked, or null when it is broken, closed or stale. */
  function readRoom(v, now) {
    if (!isObj(v) || v.v !== 1 || !ID.test(v.id) || !isObj(v.host) || !account(v.host.id) || !STATES.has(v.state)) return null;
    const at = Number(v.at);
    if (!Number.isFinite(at) || (now != null && now - at > STALE)) return null;
    const answers = {};
    if (isObj(v.answers)) {
      for (const [who, a] of Object.entries(v.answers)) {
        if (!account(who) || !isObj(a) || typeof a.nonce !== "string") continue;
        if (a.refused === "full" || a.refused === "playing") answers[who] = { nonce: a.nonce.slice(0, 12), refused: a.refused };
        else { const ans = sdp(a.answer, "answer"); if (ans) answers[who] = { nonce: a.nonce.slice(0, 12), answer: ans }; }
      }
    }
    return {
      id: v.id, host: { id: v.host.id, name: str(v.host.name, 80).trim() || "Someone" },
      invited: Array.isArray(v.invited) ? v.invited.filter(account).slice(0, 30) : [], state: v.state, at, answers,
    };
  }

  /** A guest's join property: {v, name, nonce, offer, at}. */
  const joinDoc = j => ({ v: 1, name: str(j.name, 80), nonce: j.nonce, offer: j.offer, at: j.at });

  /** A join property read back, checked, or null. */
  function readJoin(v, now) {
    if (!isObj(v) || v.v !== 1 || typeof v.nonce !== "string" || !/^[a-z0-9]{6}$/.test(v.nonce)) return null;
    const offer = sdp(v.offer, "offer"), at = Number(v.at);
    if (!offer || !Number.isFinite(at) || (now != null && now - at > STALE)) return null;
    return { name: str(v.name, 80).trim() || "Someone", nonce: v.nonce, offer, at };
  }

  /** The rooms (read back) that invite `me` and are still open, newest first. */
  function invitesFor(rooms, me) {
    return (rooms || []).filter(r => r && r.state === "open" && r.host.id !== me && r.invited.includes(me)).sort((a, b) => b.at - a.at);
  }

  /** The invite comment (Jira's document format): one line that @mentions everyone invited, so Jira tells them. */
  function inviteComment(hostName, people) {
    const content = [{ type: "text", text: "\u{1F9F1} " + (str(hostName, 80) || "Someone") + " invited " }];
    people.forEach((p, i) => {
      if (i) content.push({ type: "text", text: i === people.length - 1 ? " and " : ", " });
      content.push({ type: "mention", attrs: { id: p.accountId, text: "@" + str(p.name, 80) } });
    });
    content.push({ type: "text", text: " to a Backlog race. Open Backlog in Crew and press Join room." });
    return { body: { type: "doc", version: 1, content: [{ type: "paragraph", content }] } };
  }

  // ---------- what players send each other

  /** A board to send: tm (the game's own clock, ms, to drop late ones), the picture, score, rows, sprint, debt waiting. */
  function snap(s, picture, pending) {
    return { t: "snap", tm: Math.round(s.time * 1000), b: picture, s: s.score, l: s.lines, v: s.level, i: pending };
  }

  /** A board sent by another player, checked, or null. */
  function readSnap(m) {
    if (!isObj(m) || typeof m.b !== "string" || !BOARD.test(m.b)) return null;
    return { tm: num(m.tm, 0, 1e10), board: m.b, score: int(m.s, 0, 99999999), lines: int(m.l, 0, 99999), level: int(m.v, 1, 99), incoming: int(m.i, 0, 99) };
  }

  /** A game's end: {score, lines, level}. */
  const result = r => ({ score: int(r.score, 0, 99999999), lines: int(r.lines, 0, 99999), level: int(r.level, 1, 99) });

  /**
   * A message from another player, checked (they come off the network), or null. Each kind keeps only its fields.
   * hello/ready: who · lobby: the room's players (the host's list) · ping/pong: clock checks · start: the host's
   * clock time to start at and the tickets' seed · snap: a board · debt: rows of tech debt for player `to` · out: a
   * board filled up · results: the ranking · back: to the lobby · leave / close: a player or the host goes.
   */
  function read(text) {
    if (typeof text !== "string" || text.length > 16000) return null;
    let m;
    try { m = JSON.parse(text); } catch { return null; }
    if (!isObj(m) || typeof m.t !== "string") return null;
    const from = account(m.from);
    const base = from ? { from } : {};
    switch (m.t) {
      case "hello": case "ready": return { ...base, t: m.t, name: str(m.name, 80).trim() || "Someone", ready: !!m.ready };
      case "lobby": {
        const players = (Array.isArray(m.players) ? m.players : []).slice(0, MAX).map(p => isObj(p) && account(p.id) ? { id: p.id, name: str(p.name, 80).trim() || "Someone", host: !!p.host, ready: !!p.ready, state: p.state === "connecting" ? "connecting" : "open" } : null).filter(Boolean);
        return { ...base, t: "lobby", players };
      }
      case "ping": return { ...base, t: "ping", a: num(m.a, 0, 1e15) };
      case "pong": return { ...base, t: "pong", a: num(m.a, 0, 1e15), h: num(m.h, 0, 1e15) };
      case "start": return { ...base, t: "start", at: num(m.at, 0, 1e15), seed: int(m.seed, 1, 4294967295) };
      case "snap": return { ...base, t: "snap", raw: m };
      case "debt": { const to = account(m.to); return to ? { ...base, t: "debt", to, n: int(m.n, 1, 10) } : null; }
      case "out": return { ...base, t: "out", ...result(m) };
      case "results": {
        const ranking = (Array.isArray(m.ranking) ? m.ranking : []).slice(0, MAX).map(r => isObj(r) && account(r.id) ? { id: r.id, name: str(r.name, 80).trim() || "Someone", ...result(r), won: !!r.won, left: !!r.left } : null).filter(Boolean);
        return { ...base, t: "results", ranking };
      }
      case "back": case "leave": case "close": return { ...base, t: m.t };
      default: return null;
    }
  }

  /**
   * The race's ranking: whoever is still standing first (highest score first), then the others, the last to fill
   * up their board first (out: the order they went out in, 1 first). Players who left come last.
   * list: [{id, name, score, lines, level, out (0 = still standing), left}].
   */
  function ranking(list) {
    return (list || []).slice()
      .sort((a, b) => (!!a.left - !!b.left) || (!!a.out - !!b.out) || ((b.out || 0) - (a.out || 0)) || b.score - a.score)
      .map((r, i) => ({ id: r.id, name: r.name, score: r.score, lines: r.lines, level: r.level, won: i === 0 && !r.left, left: !!r.left }));
  }

  /** The player tech debt goes to: the other racer still standing with the most points (null when there's none). */
  function target(players) {
    let best = null;
    for (const p of players || []) if (!p.out && (!best || p.score > best.score)) best = p;
    return best ? best.id : null;
  }

  /** The host's clock minus ours, from a ping sent at `a` (our clock), answered at `h` (theirs), back at `now`. */
  const offset = (a, h, now) => ({ offset: h + (now - a) / 2 - now, rtt: now - a });

  return { MAX, STALE, newId, roomKey, joinKey, roomOf, isJoin, roomDoc, readRoom, joinDoc, readJoin, invitesFor, inviteComment, snap, readSnap, result, read, ranking, target, offset };
});
