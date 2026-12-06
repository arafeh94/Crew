// Sahra's game rooms, without the page: what is stored on the team's game task and what players send each other.
// The same scheme as Backlog's and Bug Hop's race rooms, with its own keys, so the games can share a task.
//
// A room lives on the task as Jira issue properties, which notify nobody and don't show in Jira:
//   sahra.room.<id>             written by the host: who hosts, which game, who is invited, open or playing, and
//                               the host's answers to joins (WebRTC connection details)
//   sahra.join.<id>.<account>   written by a guest who wants in: their name and connection offer
// The invite itself is a comment on the task that @mentions the people invited, so Jira and Crew tell them.
// Once connected, players talk directly (WebRTC data channel). The host's Sahra runs the game: guests send it the
// moves they make (act), it checks them, and sends each player what their seat may see (view), never the others'
// cards. Empty seats are played by the host's bots.
// Loaded by index.html (window.SahraRoom) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.SahraRoom = make();
})(typeof self !== "undefined" ? self : this, function () {
  const MAX = 4;                 // people in a room, the host included
  const STALE = 120000;          // a room its host hasn't refreshed for 2 minutes is gone
  const ROOM = "sahra.room.", JOIN = "sahra.join.";
  const ID = /^[a-z0-9]{6}$/;
  const STATES = new Set(["open", "playing"]);
  const GAMES = { tarneeb: { name: "Tarneeb", seats: 4 }, leekha: { name: "Leekha", seats: 4 }, trix: { name: "Trix", seats: 4 }, dama: { name: "Dama", seats: 2 } };
  const CARD = /^[2-9TJQKA][SHDC]$/;
  const ACTS = new Set(["bid", "pass", "trump", "play", "give", "double", "contract", "ready", "move", "resign"]);
  const CONTRACTS = new Set(["king", "queens", "diamonds", "ltoosh", "trix"]);

  const str = (v, n) => typeof v === "string" ? v.slice(0, n) : "";
  const num = (v, lo, hi) => { const x = Number(v); return Number.isFinite(x) ? Math.min(hi, Math.max(lo, x)) : lo; };
  const int = (v, lo, hi) => Math.round(num(v, lo, hi));
  const isObj = v => v !== null && typeof v === "object" && !Array.isArray(v);
  const account = v => typeof v === "string" && /^[A-Za-z0-9:_-]{1,128}$/.test(v) ? v : null;
  const sdp = (v, type) => isObj(v) && v.type === type && typeof v.sdp === "string" && v.sdp.length > 10 && v.sdp.length < 20000 ? { type, sdp: v.sdp } : null;
  const game = v => Object.prototype.hasOwnProperty.call(GAMES, v) ? v : "tarneeb";

  /** A new room id: six lowercase letters or digits. */
  function newId(rand) {
    const r = rand || Math.random;
    let s = "";
    for (let i = 0; i < 6; i++) s += "abcdefghijklmnopqrstuvwxyz0123456789"[Math.floor(r() * 36)];
    return s;
  }

  const roomKey = id => ROOM + id;
  /** A property key may hold any account id: anything but letters, digits, _ and - becomes _. */
  const joinKey = (id, accountId) => JOIN + id + "." + String(accountId).replace(/[^A-Za-z0-9_-]/g, "_");
  const roomOf = key => { const m = /^sahra\.room\.([a-z0-9]{6})$/.exec(String(key)); return m ? m[1] : null; };
  const isJoin = (key, id) => String(key).startsWith(JOIN + id + ".");

  /** The room property as stored: {v, id, game, host: {id, name}, invited, state, at, answers}. */
  function roomDoc(room) {
    return {
      v: 1, id: room.id, game: game(room.game), host: { id: room.host.id, name: str(room.host.name, 80) }, invited: (room.invited || []).slice(0, 30),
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
      id: v.id, game: game(v.game), host: { id: v.host.id, name: str(v.host.name, 80).trim() || "Someone" },
      invited: Array.isArray(v.invited) ? v.invited.filter(account).slice(0, 30) : [], state: v.state, at, answers,
    };
  }

  const joinDoc = j => ({ v: 1, name: str(j.name, 80), nonce: j.nonce, offer: j.offer, at: j.at });

  function readJoin(v, now) {
    if (!isObj(v) || v.v !== 1 || typeof v.nonce !== "string" || !ID.test(v.nonce)) return null;
    const offer = sdp(v.offer, "offer"), at = Number(v.at);
    if (!offer || !Number.isFinite(at) || (now != null && now - at > STALE)) return null;
    return { name: str(v.name, 80).trim() || "Someone", nonce: v.nonce, offer, at };
  }

  /** The rooms (read back) that invite `me` and are still open, newest first. */
  function invitesFor(rooms, me) {
    return (rooms || []).filter(r => r && r.state === "open" && r.host.id !== me && r.invited.includes(me)).sort((a, b) => b.at - a.at);
  }

  /** The invite comment (Jira's document format): one line that @mentions everyone invited, so Jira tells them. */
  function inviteComment(hostName, people, g) {
    const content = [{ type: "text", text: "\u{1F0CF} " + (str(hostName, 80) || "Someone") + " invited " }];
    people.forEach((p, i) => {
      if (i) content.push({ type: "text", text: i === people.length - 1 ? " and " : ", " });
      content.push({ type: "mention", attrs: { id: p.accountId, text: "@" + str(p.name, 80) } });
    });
    content.push({ type: "text", text: ` to a game of ${GAMES[game(g)].name}. Open Sahra in Crew and press Join.` });
    return { body: { type: "doc", version: 1, content: [{ type: "paragraph", content }] } };
  }

  // ---------- seats

  /**
   * The seats at the start of a game: everyone in the room keeps the seat the host gave them (`seats`, account ids
   * or null), the others take the free seats in the order they joined, and bots fill the rest (null). In a two-seat
   * game, people past the second watch.
   */
  function seat(players, seats, n) {
    const ids = players.map(p => p.id), out = new Array(n).fill(null), placed = new Set();
    (seats || []).slice(0, n).forEach((id, i) => { if (id && ids.includes(id) && !placed.has(id)) { out[i] = id; placed.add(id); } });
    for (const id of ids) {
      if (placed.has(id)) continue;
      const free = out.indexOf(null);
      if (free < 0) break;
      out[free] = id; placed.add(id);
    }
    return out;
  }

  /** Swaps two seats (host's choice of partners): a seat holds an account id or null (a bot). */
  function swap(seats, a, b) {
    const s = seats.slice();
    [s[a], s[b]] = [s[b], s[a]];
    return s;
  }

  // ---------- what players send each other

  /** A move a guest sent, checked: only the fields its kind needs, or null. */
  function readAct(a) {
    if (!isObj(a) || !ACTS.has(a.type)) return null;
    const out = { type: a.type };
    if (a.type === "bid") out.n = int(a.n, 7, 13);
    if (a.type === "trump") { if (!/^[SHDC]$/.test(a.suit)) return null; out.suit = a.suit; }
    if (a.type === "play") { if (!CARD.test(a.card)) return null; out.card = a.card; }
    if (a.type === "give" || a.type === "double") {
      if (!Array.isArray(a.cards) || a.cards.length > 13 || !a.cards.every(c => CARD.test(c))) return null;
      out.cards = a.cards.slice();
    }
    if (a.type === "contract") { if (!CONTRACTS.has(a.contract)) return null; out.contract = a.contract; }
    if (a.type === "move") {
      if (!Number.isInteger(a.from) || a.from < 0 || a.from > 63 || !Array.isArray(a.path) || !a.path.length || a.path.length > 20) return null;
      if (!a.path.every(x => Number.isInteger(x) && x >= 0 && x < 64)) return null;
      out.from = a.from; out.path = a.path.slice();
    }
    return out;
  }

  /** The game set up in the lobby: {game, opts, seats}. */
  function readSetup(v) {
    if (!isObj(v)) return null;
    const g = game(v.game), n = GAMES[g].seats;
    const o = isObj(v.opts) ? v.opts : {};
    const opts = { target: int(o.target, 0, 999), partners: !!o.partners, level: int(o.level, 1, 3) };
    const seats = (Array.isArray(v.seats) ? v.seats : []).slice(0, n).map(x => account(x));
    while (seats.length < n) seats.push(null);
    return { game: g, opts, seats };
  }

  /**
   * A message from another player, checked (they come off the network), or null. Each kind keeps only its fields.
   * hello/ready: who · lobby: the room's players and the game set up (the host's) · ping/pong: clock checks ·
   * act: a move (guest to host) · view: what your seat sees now (host to guest) · names: who sits where ·
   * say: a short reaction · back: to the lobby · leave / close: a player or the host goes.
   */
  function read(text) {
    if (typeof text !== "string" || text.length > 60000) return null;
    let m;
    try { m = JSON.parse(text); } catch { return null; }
    if (!isObj(m) || typeof m.t !== "string") return null;
    const from = account(m.from);
    const base = from ? { from } : {};
    switch (m.t) {
      case "hello": case "ready": return { ...base, t: m.t, name: str(m.name, 80).trim() || "Someone", ready: !!m.ready };
      case "lobby": {
        const players = (Array.isArray(m.players) ? m.players : []).slice(0, MAX).map(p => isObj(p) && account(p.id) ? { id: p.id, name: str(p.name, 80).trim() || "Someone", host: !!p.host, ready: !!p.ready, state: p.state === "connecting" ? "connecting" : "open" } : null).filter(Boolean);
        return { ...base, t: "lobby", players, setup: readSetup(m.setup) };
      }
      case "ping": return { ...base, t: "ping", a: num(m.a, 0, 1e15) };
      case "pong": return { ...base, t: "pong", a: num(m.a, 0, 1e15), h: num(m.h, 0, 1e15) };
      case "act": { const a = readAct(m.a); return a ? { ...base, t: "act", a, seq: int(m.seq, 0, 1e9) } : null; }
      case "view": return isObj(m.v) ? { ...base, t: "view", v: m.v } : null;
      case "say": return { ...base, t: "say", text: str(m.text, 40).trim(), seat: int(m.seat, -1, 3) };
      case "back": case "leave": case "close": return { ...base, t: m.t };
      default: return null;
    }
  }

  /** The host's clock minus ours, from a ping sent at `a` (our clock), answered at `h` (theirs), back at `now`. */
  const offset = (a, h, now) => ({ offset: h + (now - a) / 2 - now, rtt: now - a });

  return { MAX, STALE, GAMES, newId, roomKey, joinKey, roomOf, isJoin, roomDoc, readRoom, joinDoc, readJoin, invitesFor, inviteComment, seat, swap, readAct, readSetup, read, offset };
});
