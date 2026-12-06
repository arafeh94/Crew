// Sahra's game rooms in the page (the same connection scheme as Backlog's and Bug Hop's): the lobby on the Jira task
// and the direct connections between players. The host's Sahra is the server: guests connect only to it (WebRTC data
// channel), send it their moves, and get back what their seat may see. A free public STUN server tells each PC its
// public address, so teammates on different networks can reach each other; it sees only that address, never the
// game, which goes straight from PC to PC. What is stored where: see room.js.
// window.SahraParty.create(options) → a party; options: {crew, issue (the task key), me: {id, name}, setup (() => the
// game set up in the lobby, host only), on (event, data) with events "change" (players or setup), "message"
// ({from, ...}), "error" (text) and "closed" (text: why)}.
(function (root) {
  const R = root.SahraRoom;
  const enc = encodeURIComponent;
  const ICE = { iceServers: [{ urls: ["stun:stun.l.google.com:19302", "stun:stun1.l.google.com:19302"] }] };
  const UNREACHABLE = name => `Couldn't reach ${name}'s PC. A company firewall on one side may be blocking direct connections.`;
  const wait = ms => new Promise(r => setTimeout(r, ms));

  /** Waits for the connection details (local addresses and the public one from STUN), at most 3 s. */
  const gathered = pc => new Promise(resolve => {
    if (pc.iceGatheringState === "complete") return resolve();
    let soon = null;
    const done = () => { clearTimeout(t); clearTimeout(soon); resolve(); };
    const t = setTimeout(done, 3000);
    pc.addEventListener("icegatheringstatechange", () => { if (pc.iceGatheringState === "complete") done(); });
    pc.addEventListener("icecandidate", e => { if (!soon && e.candidate && / typ (srflx|relay)/.test(e.candidate.candidate)) soon = setTimeout(done, 250); });
  });

  function create(o) {
    const crew = o.crew, issue = o.issue, me = o.me;
    const emit = (e, d) => { try { o.on(e, d); } catch (err) { console.error(err); } };
    const P = { role: null, room: null, peers: new Map(), offset: 0, rtt: Infinity, closed: false, timers: [], nonce: null, writes: Promise.resolve(), setup: null };

    // ---------- the task's properties
    const path = k => `/rest/api/3/issue/${enc(issue)}/properties/${enc(k)}`;
    const fail = (r, what) => {
      const b = r && r.body, m = b && ((b.errorMessages && b.errorMessages[0]) || (b.errors && Object.values(b.errors)[0]));
      return new Error(r && (r.status === 403 || r.status === 401) ? `You can't change ${issue}, where game rooms are kept. Ask for Edit rights on it.` : `${what}: ${m || "Jira answered " + (r && r.status)}`);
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
    function saveRoom() {
      P.room.at = Date.now();
      const doc = R.roomDoc(P.room), key = R.roomKey(P.room.id);
      P.writes = P.writes.then(() => P.closed ? null : put(key, doc)).catch(e => emit("error", e.message));
      return P.writes;
    }
    const every = (ms, fn) => { const t = setInterval(() => { if (!P.closed) fn(); }, ms); P.timers.push(t); };

    async function canPlay() {
      const r = await crew.jira("GET", `/rest/api/3/mypermissions?issueKey=${enc(issue)}&permissions=BROWSE_PROJECTS,EDIT_ISSUES,ADD_COMMENTS`);
      const can = n => !(r.body && r.body.permissions && r.body.permissions[n]) || r.body.permissions[n].havePermission;
      if (r.status === 404 || (r.status === 200 && !can("BROWSE_PROJECTS"))) throw new Error(`${issue} isn't there, or you can't see it.`);
      if (r.status !== 200) throw fail(r, "Couldn't check the task");
      if (!can("EDIT_ISSUES")) throw new Error(`Game rooms are kept on ${issue}, and you can't edit it. Ask for Edit rights on it.`);
    }

    // ---------- connections
    function send(peer, m) {
      const ch = peer.dc;
      if (ch && ch.readyState === "open") { try { ch.send(JSON.stringify(m)); } catch { } }
    }
    const open = () => [...P.peers.values()].filter(p => p.state === "open");

    function wire(peer, dc) {
      peer.dc = dc;
      dc.onopen = () => {
        peer.state = "open"; clearTimeout(peer.timeout);
        send(peer, { t: "hello", name: me.name });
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
        if (m.t === "hello" || m.t === "ready") { peer.name = m.name; peer.ready = m.ready; lobby(); emit("change"); }
        if (m.t === "say") for (const p of open()) if (p !== peer) send(p, m);
        if (m.t === "view" || m.t === "lobby" || m.t === "back") return; // only the host sends those
      } else {
        if (m.t === "pong") { const x = R.offset(m.a, m.h, Date.now()); if (x.rtt < P.rtt) { P.rtt = x.rtt; P.offset = x.offset; } return; }
        if (m.t === "close") return finish("The host closed the room.");
        if (!m.from) m.from = peer.id;
        if (m.t === "lobby") { P.players = m.players; P.setup = m.setup; emit("change"); }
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

    /** Host: everyone's list and the game set up, to everyone. */
    function lobby() {
      if (P.role !== "host") return;
      const m = { t: "lobby", players: players(), setup: o.setup ? o.setup() : null };
      for (const p of open()) send(p, m);
    }

    function players() {
      if (P.role === "guest") return P.players || [];
      const list = [{ id: me.id, name: me.name, host: true, ready: true, state: "open" }];
      for (const p of P.peers.values()) if (p.state !== "gone") list.push({ id: p.id, name: p.name, host: false, ready: !!p.ready, state: p.state });
      return list;
    }

    // ---------- host
    async function host(game) {
      await canPlay();
      P.role = "host";
      P.room = { id: R.newId(), game, host: { id: me.id, name: me.name }, invited: [], state: "open", at: Date.now(), answers: {} };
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
      const peer = { id, name: j.name, ready: false, state: "connecting", pc, dc: null };
      P.peers.set(id, peer);
      emit("change"); lobby();
      pc.ondatachannel = e => wire(peer, e.channel);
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
      const r = await crew.jira("POST", `/rest/api/3/issue/${enc(issue)}/comment`, R.inviteComment(me.name, people, P.room.game));
      if (r.status !== 201 && r.status !== 200) throw fail(r, "Couldn't send the invite");
      for (const p of people) if (!P.room.invited.includes(p.accountId)) P.room.invited.push(p.accountId);
      await saveRoom();
    }

    /** Host: "playing" while a game runs (nobody new joins), "open" back in the lobby. */
    function setState(state) {
      if (P.role !== "host" || P.room.state === state) return;
      P.room.state = state;
      saveRoom();
    }

    /** Host: the game chosen in the lobby (kept on the room, so the invite names it). */
    function setGame(game) {
      if (P.role !== "host" || P.room.game === game) return;
      P.room.game = game;
      saveRoom();
    }

    // ---------- guest
    async function join(room) {
      await canPlay();
      P.role = "guest"; P.room = room;
      const pc = new RTCPeerConnection(ICE);
      const peer = { id: room.host.id, name: room.host.name, state: "connecting", pc, dc: null };
      P.peers.set(peer.id, peer);
      wire(peer, pc.createDataChannel("sahra", { ordered: true }));
      pc.onconnectionstatechange = () => { if (pc.connectionState === "failed") gone(peer, UNREACHABLE(room.host.name)); };
      await pc.setLocalDescription(await pc.createOffer());
      await gathered(pc);
      P.nonce = R.newId();
      await put(R.joinKey(room.id, me.id), R.joinDoc({ name: me.name, nonce: P.nonce, offer: { type: "offer", sdp: pc.localDescription.sdp }, at: Date.now() }));
      emit("change");
      for (let i = 0; i < 20 && !P.closed && peer.state === "connecting"; i++) {
        await wait(1000);
        const r = R.readRoom(await get(R.roomKey(room.id)), Date.now());
        if (!r) return finish(`${room.host.name} closed the room.`);
        const a = r.answers[me.id];
        if (!a || a.nonce !== P.nonce) continue;
        if (a.refused) return finish(a.refused === "full" ? "That room is full." : "That game already started.");
        if (!pc.currentRemoteDescription) await pc.setRemoteDescription(a.answer);
        break;
      }
      peer.timeout = setTimeout(() => { if (peer.state === "connecting") gone(peer, `${room.host.name} didn't answer. Their Sahra may be closed.`); }, 20000);
    }

    // ---------- both
    /** To everyone else: a guest sends to the host; the host sends to every guest. */
    function broadcast(m) {
      const out = P.role === "host" ? { ...m, from: me.id } : m;
      for (const p of open()) send(p, out);
    }

    /** Host: to one guest only (their own view of the game). */
    function sendTo(id, m) {
      const p = P.peers.get(id);
      if (p && p.state === "open") send(p, { ...m, from: me.id });
    }

    function finish(why) {
      if (P.closed) return;
      P.closed = true;
      P.timers.forEach(clearInterval);
      for (const p of P.peers.values()) { clearTimeout(p.timeout); try { p.pc.close(); } catch { } }
      emit("closed", why);
    }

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
      host, join, invite, leave, broadcast, sendTo, setState, setGame, players, refresh: lobby,
      get role() { return P.role; }, get room() { return P.room; }, get closed() { return P.closed; }, get setup() { return P.setup; },
      connecting: () => [...P.peers.values()].filter(p => p.state === "connecting").length,
    };
  }

  /** The open rooms on the task that invite `meId`: [room], newest first (a broken or stale room is skipped for 20 s). */
  const seen = new Map();
  async function invites(crew, issue, meId) {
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

  root.SahraParty = { create, invites };
})(self);
