// Crew's game rooms in the page: the lobby on the Jira task and the direct connections between players. One file
// shared, byte for byte, by every multiplayer game in the gallery (a test fails if one copy differs); the game's
// scheme (its keys, name, messages) comes from its room.js (CrewRoom.make).
// The host's game is the server: guests connect only to it (WebRTC data channels), and it passes each guest's
// messages on to the others (the types in `relay`). A free public STUN server tells each PC its public address, so
// teammates on different networks can reach each other; it sees only that address, never the game, which goes
// straight from PC to PC.
// window.CrewParty.create(options) → a party; options: {crew, issue (the task key), room (the game's CrewRoom
// scheme), me: {id, name}, relay (message types the host passes on), profile (() => the player's own details now,
// e.g. {character}; optional), fast (message types sent on the channel that doesn't resend: default ["snap"]),
// on (event, data) with events "change" (players or state), "message" ({from, ...}), "error" (text) and
// "closed" (text: why)}.
// window.CrewParty.invites(crew, issue, meId, room) → the open rooms that invite meId.
(function (root) {
  const enc = encodeURIComponent;
  const ICE = { iceServers: [{ urls: ["stun:stun.l.google.com:19302", "stun:stun1.l.google.com:19302"] }] };
  const UNREACHABLE = name => `Couldn't reach ${name}'s PC. A company firewall on one side may be blocking direct connections.`;
  const wait = ms => new Promise(r => setTimeout(r, ms));

  /**
   * Waits for the connection details: the local addresses and the public one from STUN. That is enough soon after
   * the public address arrives; waiting for "complete" often sat out the whole 3 s on a PC with VPN or virtual
   * network adapters that never answer. At most 3 s either way.
   */
  const gathered = pc => new Promise(resolve => {
    if (pc.iceGatheringState === "complete") return resolve();
    let soon = null;
    const done = () => { clearTimeout(t); clearTimeout(soon); resolve(); };
    const t = setTimeout(done, 3000);
    pc.addEventListener("icegatheringstatechange", () => { if (pc.iceGatheringState === "complete") done(); });
    pc.addEventListener("icecandidate", e => { if (!soon && e.candidate && / typ (srflx|relay)/.test(e.candidate.candidate)) soon = setTimeout(done, 250); });
  });

  function create(o) {
    const crew = o.crew, issue = o.issue, me = o.me, R = o.room;
    const RELAY = new Set(["hello", "ready", ...(o.relay || [])]);
    const FASTS = new Set(o.fast || ["snap"]);
    const profile = () => (o.profile ? R.profile(o.profile()) : {});
    const emit = (e, d) => { try { o.on(e, d); } catch (err) { console.error(err); } };
    const P = { role: null, room: null, peers: new Map(), offset: 0, rtt: Infinity, closed: false, timers: [], nonce: null, writes: Promise.resolve() };

    // ---------- the task's properties
    const path = k => `/rest/api/3/issue/${enc(issue)}/properties/${enc(k)}`;
    const fail = (r, what) => {
      const b = r && r.body, m = b && ((b.errorMessages && b.errorMessages[0]) || (b.errors && Object.values(b.errors)[0]));
      return new Error(r && (r.status === 403 || r.status === 401) ? `You can't change ${issue}, where ${R.game} rooms are kept. Ask for Edit rights on it.` : `${what}: ${m || "Jira answered " + (r && r.status)}`);
    };
    async function get(k) {
      const r = await crew.jira("GET", path(k));
      if (r.status === 404) return null;
      if (r.status !== 200) throw fail(r, "Couldn't read the room");
      return r.body && r.body.value;
    }
    async function put(k, v) {
      const r = await crew.jira("PUT", path(k), v);
      if (r.status !== 200 && r.status !== 201) throw fail(r, "Couldn't save the room");
    }
    async function del(k) { try { await crew.jira("DELETE", path(k)); } catch { } }
    async function keys() {
      const r = await crew.jira("GET", `/rest/api/3/issue/${enc(issue)}/properties`);
      if (r.status !== 200) throw fail(r, "Couldn't read the rooms");
      return ((r.body && r.body.keys) || []).map(k => k.key);
    }
    /** The host's room property, written one save at a time (the latest state wins). */
    function saveRoom() {
      P.room.at = Date.now();
      const doc = R.roomDoc(P.room), key = R.roomKey(P.room.id);
      P.writes = P.writes.then(() => P.closed ? null : put(key, doc)).catch(e => emit("error", e.message));
      return P.writes;
    }
    const every = (ms, fn) => { const t = setInterval(() => { if (!P.closed) fn(); }, ms); P.timers.push(t); };

    async function canRace() {
      const r = await crew.jira("GET", `/rest/api/3/mypermissions?issueKey=${enc(issue)}&permissions=BROWSE_PROJECTS,EDIT_ISSUES,ADD_COMMENTS`);
      const can = n => !(r.body && r.body.permissions && r.body.permissions[n]) || r.body.permissions[n].havePermission;
      if (r.status === 404 || (r.status === 200 && !can("BROWSE_PROJECTS"))) throw new Error(`${issue} isn't there, or you can't see it.`);
      if (r.status !== 200) throw fail(r, "Couldn't check the task");
      if (!can("EDIT_ISSUES")) throw new Error(`${R.game} rooms are kept on ${issue}, and you can't edit it. Ask for Edit rights on it.`);
    }

    // ---------- connections
    // Snapshots (snap) go on a second channel that neither waits for a lost message nor resends it: the next one
    // comes a moment later anyway. On the main channel, one lost packet held back every message after it.
    function send(peer, m) {
      const ch = FASTS.has(m.t) && peer.fast && peer.fast.readyState === "open" ? peer.fast : peer.dc;
      if (ch && ch.readyState === "open") { try { ch.send(JSON.stringify(m)); } catch { } }
    }
    const FAST = { ordered: false, maxRetransmits: 0 };
    function wireFast(peer, dc) {
      peer.fast = dc;
      dc.onmessage = e => receive(peer, e.data);
    }
    const open = () => [...P.peers.values()].filter(p => p.state === "open");

    function wire(peer, dc) {
      peer.dc = dc;
      dc.onopen = () => {
        peer.state = "open"; clearTimeout(peer.timeout);
        send(peer, { t: "hello", name: me.name, ...profile() });
        if (P.role === "guest") {
          del(R.joinKey(P.room.id, me.id));
          for (let i = 0; i < 5; i++) setTimeout(() => send(peer, { t: "ping", a: Date.now() }), i * 200);
          every(10000, () => send(peer, { t: "ping", a: Date.now() }));
        } else {
          delete P.room.answers[peer.id];
          saveRoom();
          del(R.joinKey(P.room.id, peer.id));
          lobby();
        }
        emit("change");
      };
      dc.onclose = () => gone(peer, P.role === "guest" ? "The host left the room." : null);
      dc.onmessage = e => receive(peer, e.data);
    }

    function receive(peer, data) {
      const m = R.read(data);
      if (!m || P.closed) return;
      if (P.role === "host") {
        m.from = peer.id; // who sent it is the connection it came on, never what it says
        if (m.t === "ping") return send(peer, { t: "pong", a: m.a, h: Date.now() });
        if (m.t === "leave") return gone(peer, null);
        if (m.t === "hello" || m.t === "ready") { peer.name = m.name; peer.profile = R.profile(m); peer.ready = m.ready; lobby(); emit("change"); }
        if (RELAY.has(m.t)) { const out = m.raw ? { ...m.raw, t: m.t, from: peer.id } : m; for (const p of open()) if (p !== peer) send(p, out); }
      } else {
        if (m.t === "pong") { const x = R.offset(m.a, m.h, Date.now()); if (x.rtt < P.rtt) { P.rtt = x.rtt; P.offset = x.offset; } return; }
        if (m.t === "close") return finish("The host closed the room.");
        if (!m.from) m.from = peer.id;
        if (m.t === "lobby") { P.players = m.players; emit("change"); }
      }
      emit("message", m);
    }

    function gone(peer, why) {
      if (peer.state === "gone") return;
      peer.state = "gone"; clearTimeout(peer.timeout);
      try { peer.pc.close(); } catch { }
      if (P.role === "guest") return finish(why || "The connection to the host dropped.");
      P.peers.delete(peer.id);
      lobby();
      emit("message", { t: "leave", from: peer.id });
      emit("change");
    }

    /** Host: everyone's list to everyone. */
    function lobby() {
      if (P.role !== "host") return;
      const m = { t: "lobby", players: players() };
      for (const p of open()) send(p, m);
    }

    /** The players: the host first, then the guests in the order they joined. */
    function players() {
      if (P.role === "guest") return P.players || [];
      const list = [{ id: me.id, name: me.name, ...profile(), host: true, ready: true, state: "open" }];
      for (const p of P.peers.values()) if (p.state !== "gone") list.push({ id: p.id, name: p.name, ...(p.profile || {}), host: false, ready: !!p.ready, state: p.state });
      return list;
    }

    // ---------- host
    async function host() {
      await canRace();
      P.role = "host";
      P.room = { id: R.newId(), host: { id: me.id, name: me.name }, invited: [], state: "open", at: Date.now(), answers: {} };
      await put(R.roomKey(P.room.id), R.roomDoc(P.room));
      P.handled = new Set();
      every(1000, () => poll().catch(e => emit("error", e.message)));
      every(45000, () => saveRoom()); // still here: a room nobody refreshes for 2 minutes is gone
      emit("change");
    }

    let polling = false;
    async function poll() {
      if (polling) return;
      polling = true;
      try {
        for (const k of await keys()) {
          if (!R.isJoin(k, P.room.id)) continue;
          const j = R.readJoin(await get(k), Date.now());
          if (!j || P.handled.has(k + j.nonce)) continue;
          P.handled.add(k + j.nonce);
          // The account is the key's: a guest can only write their own join (Jira checks who writes it).
          const id = k.slice((R.joinKey(P.room.id, "")).length);
          const who = [...P.room.invited, ...P.peers.keys()].find(a => a.replace(/[^A-Za-z0-9_-]/g, "_") === id) || id;
          const refused = P.room.state !== "open" ? "playing" : players().length >= R.MAX && !P.peers.has(who) ? "full" : null;
          if (refused) { P.room.answers[who] = { nonce: j.nonce, refused }; saveRoom(); continue; }
          accept(who, j).catch(e => emit("error", `Couldn't connect ${j.name}: ${e.message}`));
        }
      } finally { polling = false; }
    }

    async function accept(id, j) {
      const old = P.peers.get(id);
      if (old) { old.state = "gone"; try { old.pc.close(); } catch { } }
      const pc = new RTCPeerConnection(ICE);
      const peer = { id, name: j.name, profile: R.profile(j), ready: false, state: "connecting", pc, dc: null };
      P.peers.set(id, peer);
      emit("change"); lobby();
      pc.ondatachannel = e => (e.channel.label === R.prefix + "-fast" ? wireFast : wire)(peer, e.channel);
      pc.onconnectionstatechange = () => { if (pc.connectionState === "failed") gone(peer); };
      peer.timeout = setTimeout(() => {
        if (peer.state !== "connecting") return;
        emit("error", UNREACHABLE(peer.name));
        gone(peer);
      }, 25000);
      await pc.setRemoteDescription(j.offer);
      await pc.setLocalDescription(await pc.createAnswer());
      await gathered(pc);
      P.room.answers[id] = { nonce: j.nonce, answer: { type: "answer", sdp: pc.localDescription.sdp } };
      await saveRoom();
    }

    /** Host: @mentions teammates in a comment on the task, and lets them in. people: [{accountId, name}]. */
    async function invite(people) {
      const r = await crew.jira("POST", `/rest/api/3/issue/${enc(issue)}/comment`, R.inviteComment(me.name, people));
      if (r.status !== 201 && r.status !== 200) throw fail(r, "Couldn't send the invite");
      for (const p of people) if (!P.room.invited.includes(p.accountId)) P.room.invited.push(p.accountId);
      await saveRoom();
    }

    /** Host: "playing" while a race runs (nobody new joins), "open" back in the lobby. */
    function setState(state) {
      if (P.role !== "host" || P.room.state === state) return;
      P.room.state = state;
      saveRoom();
    }

    // ---------- guest
    async function join(room) {
      await canRace();
      P.role = "guest"; P.room = room;
      const pc = new RTCPeerConnection(ICE);
      const peer = { id: room.host.id, name: room.host.name, profile: {}, state: "connecting", pc, dc: null };
      P.peers.set(peer.id, peer);
      wire(peer, pc.createDataChannel(R.prefix, { ordered: true }));
      wireFast(peer, pc.createDataChannel(R.prefix + "-fast", FAST));
      pc.onconnectionstatechange = () => { if (pc.connectionState === "failed") gone(peer, UNREACHABLE(room.host.name)); };
      await pc.setLocalDescription(await pc.createOffer());
      await gathered(pc);
      P.nonce = R.newId();
      await put(R.joinKey(room.id, me.id), R.joinDoc({ name: me.name, ...profile(), nonce: P.nonce, offer: { type: "offer", sdp: pc.localDescription.sdp }, at: Date.now() }));
      emit("change");
      // The host answers in the room property within a few seconds.
      for (let i = 0; i < 20 && !P.closed && peer.state === "connecting"; i++) {
        await wait(1000);
        const r = R.readRoom(await get(R.roomKey(room.id)), Date.now());
        if (!r) return finish(`${room.host.name} closed the room.`);
        const a = r.answers[me.id];
        if (!a || a.nonce !== P.nonce) continue;
        if (a.refused) return finish(a.refused === "full" ? "That room is full." : "That race already started.");
        if (!pc.currentRemoteDescription) await pc.setRemoteDescription(a.answer);
        break;
      }
      peer.timeout = setTimeout(() => { if (peer.state === "connecting") gone(peer, `${room.host.name} didn't answer. Their ${R.game} may be closed.`); }, 20000);
    }

    // ---------- both
    /** To everyone else: a guest sends to the host, which passes it on; the host sends to every guest. */
    function broadcast(m) {
      const out = P.role === "host" ? { ...m, from: me.id } : m;
      for (const p of open()) send(p, out);
    }

    function finish(why) {
      if (P.closed) return;
      P.closed = true;
      P.timers.forEach(clearInterval);
      for (const p of P.peers.values()) { clearTimeout(p.timeout); try { p.pc.close(); } catch { } }
      emit("closed", why);
    }

    /** Leaves (guest) or closes (host) the room, and tidies the task. */
    async function leave() {
      if (P.closed) return;
      broadcast({ t: P.role === "host" ? "close" : "leave" });
      await wait(150); // let it go out before the connections close
      const room = P.room, role = P.role;
      finish(null);
      if (!room) return;
      if (role === "host") {
        await P.writes;
        await del(R.roomKey(room.id));
        try { for (const k of await keys()) if (R.isJoin(k, room.id)) await del(k); } catch { }
      } else await del(R.joinKey(room.id, me.id));
    }

    return {
      host, join, invite, leave, broadcast, setState, players, refresh: lobby,
      get role() { return P.role; }, get room() { return P.room; }, get closed() { return P.closed; },
      /** Now on the host's clock (a guest's clock may be off by seconds). */
      hostNow: () => Date.now() + (P.role === "guest" ? P.offset : 0),
      /** Guests still connecting (the host's view). */
      connecting: () => [...P.peers.values()].filter(p => p.state === "connecting").length,
    };
  }

  /**
   * The open rooms on the task that invite `meId`: [room], newest first. A broken or stale room isn't read again
   * for a while; a live one is read every time, because the host adds people to it (a cached copy from before
   * the invite hid the invite for up to 20 s).
   */
  const seen = new Map();
  async function invites(crew, issue, meId, R) {
    const r = await crew.jira("GET", `/rest/api/3/issue/${enc(issue)}/properties`);
    if (r.status !== 200) return [];
    const now = Date.now(), rooms = [];
    for (const { key } of (r.body && r.body.keys) || []) {
      if (!R.roomOf(key)) continue;
      const had = seen.get(key);
      if (had && !had.room && now - had.checked < 20000) continue;
      const v = await crew.jira("GET", `/rest/api/3/issue/${enc(issue)}/properties/${enc(key)}`);
      const room = v.status === 200 ? R.readRoom(v.body && v.body.value, now) : null;
      seen.set(key, { checked: now, room });
      if (room) rooms.push(room);
    }
    return R.invitesFor(rooms, meId);
  }

  root.CrewParty = { create, invites };
})(self);
