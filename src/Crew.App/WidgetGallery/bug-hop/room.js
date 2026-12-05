// Bug Hop race rooms, without the page: what is stored on the team's Bug Hop task and what players send each other.
//
// A room lives on the leaderboard task as Jira issue properties, which notify nobody and don't show in Jira:
//   bughop.room.<id>             written by the host: who hosts, who is invited, open or playing, and the host's
//                                answers to joins (WebRTC connection details)
//   bughop.join.<id>.<account>   written by a guest who wants in: their name, hopper and connection offer
// The invite itself is a comment on the task that @mentions the people invited, so Jira and Crew tell them.
// Once connected, players talk directly (WebRTC data channel): the host is the hub and passes each player's
// messages on to the others. Every player runs their own course and sends what their lane looks like ~20 times a
// second; the page draws the others' lanes from that.
// Loaded by index.html (window.BugHopRoom) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.BugHopRoom = make();
})(typeof self !== "undefined" ? self : this, function () {
  const MAX = 4;                 // players in a room, the host included
  const STALE = 120000;          // a room its host hasn't refreshed for 2 minutes is gone
  const ROOM = "bughop.room.", JOIN = "bughop.join.";
  const ID = /^[a-z0-9]{6}$/;
  const STATES = new Set(["open", "playing"]);
  const KIND = ["bug", "blocker", "conflict", "box", "bomb", "peel"], PRIO = ["MEDIUM", "HIGH", "BLOCKER"];
  const DROPS = new Set(["bomb", "peel"]);

  const str = (v, n) => typeof v === "string" ? v.slice(0, n) : "";
  const num = (v, lo, hi) => { const x = Number(v); return Number.isFinite(x) ? Math.min(hi, Math.max(lo, x)) : lo; };
  const int = (v, lo, hi) => Math.round(num(v, lo, hi));
  const isObj = v => v !== null && typeof v === "object" && !Array.isArray(v);
  const account = v => typeof v === "string" && /^[A-Za-z0-9:_-]{1,128}$/.test(v) ? v : null;
  const hopper = v => typeof v === "string" && /^[a-z]{1,12}$/.test(v) ? v : "ducky";
  const sdp = (v, type) => isObj(v) && v.type === type && typeof v.sdp === "string" && v.sdp.length > 10 && v.sdp.length < 20000 ? { type, sdp: v.sdp } : null;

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
  /** The room id in a room property's key, or null. */
  const roomOf = key => { const m = /^bughop\.room\.([a-z0-9]{6})$/.exec(String(key)); return m ? m[1] : null; };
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

  /** A guest's join property: {v, name, character, nonce, offer, at}. */
  const joinDoc = j => ({ v: 1, name: str(j.name, 80), character: hopper(j.character), nonce: j.nonce, offer: j.offer, at: j.at });

  /** A join property read back, checked, or null. */
  function readJoin(v, now) {
    if (!isObj(v) || v.v !== 1 || typeof v.nonce !== "string" || !/^[a-z0-9]{6}$/.test(v.nonce)) return null;
    const offer = sdp(v.offer, "offer"), at = Number(v.at);
    if (!offer || !Number.isFinite(at) || (now != null && now - at > STALE)) return null;
    return { name: str(v.name, 80).trim() || "Someone", character: hopper(v.character), nonce: v.nonce, offer, at };
  }

  /** The rooms (read back) that invite `me` and are still open, newest first. */
  function invitesFor(rooms, me) {
    return (rooms || []).filter(r => r && r.state === "open" && r.host.id !== me && r.invited.includes(me)).sort((a, b) => b.at - a.at);
  }

  /** The invite comment (Jira's document format): one line that @mentions everyone invited, so Jira tells them. */
  function inviteComment(hostName, people) {
    const content = [{ type: "text", text: "\u{1F41B} " + (str(hostName, 80) || "Someone") + " invited " }];
    people.forEach((p, i) => {
      if (i) content.push({ type: "text", text: i === people.length - 1 ? " and " : ", " });
      content.push({ type: "mention", attrs: { id: p.accountId, text: "@" + str(p.name, 80) } });
    });
    content.push({ type: "text", text: " to a Bug Hop race. Open Bug Hop in Crew and press Join room." });
    return { body: { type: "doc", version: 1, content: [{ type: "paragraph", content }] } };
  }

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

  /**
   * A message from another player, checked (they come off the network), or null. Each kind keeps only its fields.
   * hello/ready: who and which hopper · lobby: the room's players (the host's list) · ping/pong: clock checks ·
   * start: the host's clock time to start at · snap: a lane · drop: a bomb or peel for the players behind (fewer
   * points than score), at distance d · out: a run ended · results: the ranking · back: to
   * the lobby · leave / close: a player or the host goes.
   */
  function read(text) {
    if (typeof text !== "string" || text.length > 16000) return null;
    let m;
    try { m = JSON.parse(text); } catch { return null; }
    if (!isObj(m) || typeof m.t !== "string") return null;
    const from = account(m.from);
    const base = from ? { from } : {};
    switch (m.t) {
      case "hello": case "ready": return { ...base, t: m.t, name: str(m.name, 80).trim() || "Someone", character: hopper(m.character), ready: !!m.ready };
      case "lobby": {
        const players = (Array.isArray(m.players) ? m.players : []).slice(0, MAX).map(p => isObj(p) && account(p.id) ? { id: p.id, name: str(p.name, 80).trim() || "Someone", character: hopper(p.character), host: !!p.host, ready: !!p.ready, state: p.state === "connecting" ? "connecting" : "open" } : null).filter(Boolean);
        return { ...base, t: "lobby", players };
      }
      case "ping": return { ...base, t: "ping", a: num(m.a, 0, 1e15) };
      case "pong": return { ...base, t: "pong", a: num(m.a, 0, 1e15), h: num(m.h, 0, 1e15) };
      case "start": return { ...base, t: "start", at: num(m.at, 0, 1e15) };
      case "drop": return DROPS.has(m.item) ? { ...base, t: "drop", item: m.item, d: num(m.d, 0, 1e9), score: int(m.score, 0, 9999999) } : null;
      case "snap": return { ...base, t: "snap", raw: m };
      case "out": return { ...base, t: "out", ...result(m) };
      case "results": {
        const ranking = (Array.isArray(m.ranking) ? m.ranking : []).slice(0, MAX).map(r => isObj(r) && account(r.id) ? { id: r.id, name: str(r.name, 80).trim() || "Someone", ...result(r), left: !!r.left } : null).filter(Boolean);
        return { ...base, t: "results", ranking };
      }
      case "back": case "leave": case "close": return { ...base, t: m.t };
      default: return null;
    }
  }

  /** The race's ranking: highest score first; a tie goes to whoever ran further. Players who left come last. */
  function ranking(list) {
    return (list || []).slice().sort((a, b) => (!!a.left - !!b.left) || b.score - a.score || b.dist - a.dist);
  }

  /** The host's clock minus ours, from a ping sent at `a` (our clock), answered at `h` (theirs), back at `now`. */
  const offset = (a, h, now) => ({ offset: h + (now - a) / 2 - now, rtt: now - a });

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

  return { MAX, STALE, newId, roomKey, joinKey, roomOf, isJoin, roomDoc, readRoom, joinDoc, readJoin, invitesFor, inviteComment, snap, readSnap, result, read, ranking, offset, lanes };
});
