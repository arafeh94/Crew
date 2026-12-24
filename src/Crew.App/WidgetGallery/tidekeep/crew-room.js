// Crew's game rooms, without the page: what is stored on a team's game task and what players send each other.
// One file shared, byte for byte, by every multiplayer game in the gallery (Bug Hop, Backlog, Bug Swarm): a test
// fails if one copy differs. A game makes its own scheme with CrewRoom.make({...}) (its keys, invite words, the
// player details it sends and its own messages) in its room.js.
//
// A room lives on the task as Jira issue properties, which notify nobody and don't show in Jira:
//   <prefix>.room.<id>             written by the host: who hosts, who is invited, open or playing, and the host's
//                                  answers to joins (WebRTC connection details)
//   <prefix>.join.<id>.<account>   written by a guest who wants in: their name, profile and connection offer
// The invite itself is a comment on the task that @mentions the people invited, so Jira and Crew tell them.
// Once connected, players talk directly (WebRTC data channels): the host is the hub (crew-party.js).
// Loaded by index.html (window.CrewRoom) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.CrewRoom = make();
})(typeof self !== "undefined" ? self : this, function () {
  const MAX = 4;                 // players in a room, the host included
  const STALE = 120000;          // a room its host hasn't refreshed for 2 minutes is gone
  const ID = /^[a-z0-9]{6}$/;
  const STATES = new Set(["open", "playing"]);
  const BASE = new Set(["hello", "ready", "lobby", "ping", "pong", "back", "leave", "close"]);

  const str = (v, n) => typeof v === "string" ? v.slice(0, n) : "";
  const num = (v, lo, hi) => { const x = Number(v); return Number.isFinite(x) ? Math.min(hi, Math.max(lo, x)) : lo; };
  const int = (v, lo, hi) => Math.round(num(v, lo, hi));
  const isObj = v => v !== null && typeof v === "object" && !Array.isArray(v);
  const account = v => typeof v === "string" && /^[A-Za-z0-9:_-]{1,128}$/.test(v) ? v : null;
  const name = v => str(v, 80).trim() || "Someone";
  const sdp = (v, type) => isObj(v) && v.type === type && typeof v.sdp === "string" && v.sdp.length > 10 && v.sdp.length < 20000 ? { type, sdp: v.sdp } : null;
  /** Checks values that came off the network: shared with the games' own message readers. */
  const check = { str, num, int, isObj, account, name };

  /** A new room id (or seed nonce): six lowercase letters or digits. */
  function newId(rand) {
    const r = rand || Math.random;
    let s = "";
    for (let i = 0; i < 6; i++) s += "abcdefghijklmnopqrstuvwxyz0123456789"[Math.floor(r() * 36)];
    return s;
  }

  /** The host's clock minus ours, from a ping sent at `a` (our clock), answered at `h` (theirs), back at `now`. */
  const offset = (a, h, now) => ({ offset: h + (now - a) / 2 - now, rtt: now - a });

  /**
   * A game's room scheme. o: {
   *   prefix:   the property keys' start ("bughop"): lowercase letters
   *   game:     the game's name in the invite and in messages ("Bug Hop")
   *   emoji:    the invite's first character
   *   play:     what a room plays, after "a": "race" (a Bug Hop race), "run" …
   *   profile:  (v) → the player's own details checked ({character}), sent in hello, ready, lobby and the join; optional
   *   messages: {type: (m, check) → fields or null}: the game's own messages (start, snap, out, results …), each
   *             reader keeping only its fields; a type the game doesn't list is dropped
   * }
   */
  function make(o) {
    if (!/^[a-z]{2,16}$/.test(o.prefix || "")) throw new Error("CrewRoom: prefix must be 2-16 lowercase letters");
    const ROOM = o.prefix + ".room.", JOIN = o.prefix + ".join.";
    const ROOM_KEY = new RegExp("^" + o.prefix + "\\.room\\.([a-z0-9]{6})$");
    const profile = v => (o.profile ? o.profile(isObj(v) ? v : {}) : {}) || {};
    const own = o.messages || {};
    for (const t of Object.keys(own)) if (BASE.has(t)) throw new Error("CrewRoom: " + t + " is a shared message");

    const roomKey = id => ROOM + id;
    /** A property key may hold any account id: anything but letters, digits, _ and - becomes _. */
    const joinKey = (id, accountId) => JOIN + id + "." + String(accountId).replace(/[^A-Za-z0-9_-]/g, "_");
    /** The room id in a room property's key, or null. */
    const roomOf = key => { const m = ROOM_KEY.exec(String(key)); return m ? m[1] : null; };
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
        id: v.id, host: { id: v.host.id, name: name(v.host.name) },
        invited: Array.isArray(v.invited) ? v.invited.filter(account).slice(0, 30) : [], state: v.state, at, answers,
      };
    }

    /** A guest's join property: {v, name, ...profile, nonce, offer, at}. */
    const joinDoc = j => ({ v: 1, name: str(j.name, 80), ...profile(j), nonce: j.nonce, offer: j.offer, at: j.at });

    /** A join property read back, checked, or null. */
    function readJoin(v, now) {
      if (!isObj(v) || v.v !== 1 || typeof v.nonce !== "string" || !ID.test(v.nonce)) return null;
      const offer = sdp(v.offer, "offer"), at = Number(v.at);
      if (!offer || !Number.isFinite(at) || (now != null && now - at > STALE)) return null;
      return { name: name(v.name), ...profile(v), nonce: v.nonce, offer, at };
    }

    /** The rooms (read back) that invite `me` and are still open, newest first. */
    function invitesFor(rooms, me) {
      return (rooms || []).filter(r => r && r.state === "open" && r.host.id !== me && r.invited.includes(me)).sort((a, b) => b.at - a.at);
    }

    /** The invite comment (Jira's document format): one line that @mentions everyone invited, so Jira tells them. */
    function inviteComment(hostName, people) {
      const content = [{ type: "text", text: (o.emoji ? o.emoji + " " : "") + (str(hostName, 80) || "Someone") + " invited " }];
      people.forEach((p, i) => {
        if (i) content.push({ type: "text", text: i === people.length - 1 ? " and " : ", " });
        content.push({ type: "mention", attrs: { id: p.accountId, text: "@" + str(p.name, 80) } });
      });
      content.push({ type: "text", text: ` to a ${o.game} ${o.play || "race"}. Open ${o.game} in Crew and press Join room.` });
      return { body: { type: "doc", version: 1, content: [{ type: "paragraph", content }] } };
    }

    /**
     * A message from another player, checked (they come off the network), or null. Each kind keeps only its fields.
     * Shared: hello/ready (who, their profile) · lobby (the room's players, the host's list) · ping/pong (clock
     * checks) · back (to the lobby) · leave / close (a player or the host goes). The rest are the game's own.
     */
    function read(text) {
      if (typeof text !== "string" || text.length > 64000) return null;
      let m;
      try { m = JSON.parse(text); } catch { return null; }
      if (!isObj(m) || typeof m.t !== "string") return null;
      const from = account(m.from);
      const base = from ? { from } : {};
      switch (m.t) {
        case "hello": case "ready": return { ...base, t: m.t, name: name(m.name), ...profile(m), ready: !!m.ready };
        case "lobby": {
          const players = (Array.isArray(m.players) ? m.players : []).slice(0, MAX).map(p => isObj(p) && account(p.id)
            ? { id: p.id, name: name(p.name), ...profile(p), host: !!p.host, ready: !!p.ready, state: p.state === "connecting" ? "connecting" : "open" } : null).filter(Boolean);
          return { ...base, t: "lobby", players };
        }
        case "ping": return { ...base, t: "ping", a: num(m.a, 0, 1e15) };
        case "pong": return { ...base, t: "pong", a: num(m.a, 0, 1e15), h: num(m.h, 0, 1e15) };
        case "back": case "leave": case "close": return { ...base, t: m.t };
      }
      const reader = Object.prototype.hasOwnProperty.call(own, m.t) ? own[m.t] : null;
      if (!reader) return null;
      const fields = reader(m, check);
      return fields ? { ...base, ...fields, t: m.t } : null;
    }

    return { MAX, STALE, prefix: o.prefix, game: o.game, newId, roomKey, joinKey, roomOf, isJoin, roomDoc, readRoom, joinDoc, readJoin, invitesFor, inviteComment, read, offset, profile, check };
  }

  return { MAX, STALE, make, newId, offset, check };
});
