// Maskbreaker's live rooms, without the page: the shared rooms (crew-room.js) with its own messages, and who fights whom.
// Everything here comes off the network, so it is checked before a match sees it.
// Loaded by index.html (window.MaskRoom, after crew-room.js and fighters.js) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(require("./crew-room.js"), require("./fighters.js")); else root.MaskRoom = make(root.CrewRoom, root.MaskFighters); })(typeof self !== "undefined" ? self : this, function (CrewRoom, D) {
  const { int, isObj, account, name } = CrewRoom.check, KINDS = D.F.length, MOST = 240;
  const list = (v, n) => (Array.isArray(v) ? v : []).slice(0, n), pick = v => int(v, 0, KINDS - 1);
  /** The rules, who fights in which order, and how many matches each has won. mode: "stay" (the winner stays on) or "cup". */
  function setup(m) {
    const order = [...new Set(list(m.order, 4).filter(account))], wins = {}; if (isObj(m.wins)) for (const id of order) if (Object.prototype.hasOwnProperty.call(m.wins, id)) wins[id] = int(m.wins[id], 0, 999);
    return { mode: m.mode === "cup" ? "cup" : "stay", need: m.need === 3 ? 3 : 2, order, wins, out: [...new Set(list(m.out, 4).filter(account))].filter(id => order.includes(id)), champion: account(m.champion) || "" };
  }
  const side = v => isObj(v) && account(v.id) ? { id: v.id, name: name(v.name), f: pick(v.f) } : null;
  const held = v => list(v, MOST).map(x => int(x, 0, 255)), seat = v => v === 1 ? 1 : 0, bout = m => int(m.g, 0, 1e6);
  const scheme = CrewRoom.make({
    prefix: "maskbreaker", game: "Maskbreaker", emoji: "\u{1F3AD}", play: "fight", profile: v => ({ f: pick(v.f) }),
    messages: {
      setup, start: m => { const a = side(m.a), b = side(m.b); return a && b && a.id !== b.id ? { g: bout(m), need: m.need === 3 ? 3 : 2, a, b } : null; },
      in: m => ({ g: bout(m), n: int(m.n, 0, 1e7), s: held(m.s), v: int(m.v, -999, 999) }),            // the buttons held up to frame n, and how far ahead this PC is
      need: m => ({ g: bout(m), p: seat(m.p), n: int(m.n, 0, 1e7) }), more: m => ({ g: bout(m), n: int(m.n, 0, 1e7), s: held(m.s) }),   // buttons that got lost on the way
      sum: m => ({ g: bout(m), n: int(m.n, 0, 1e7), h: int(m.h, 0, 0xFFFFFFFF) }), ended: m => ({ g: bout(m), p: int(m.p, -1, 1) }),
    },
  });
  /** The order after people came or went. */
  function gather(s, ids) { const order = [...s.order.filter(x => ids.includes(x)), ...ids.filter(x => !s.order.includes(x))].slice(0, 4); return setup({ ...s, order }); }
  /** Who fights next: two ids, or null. In a cup of four the two halves play first. */
  function next(s) { const left = s.order.filter(id => !s.out.includes(id)); if (left.length < 2) return null; if (s.mode === "cup" && s.order.length === 4 && s.out.length === 1) { const late = s.order.slice(2).filter(id => !s.out.includes(id)); if (late.length === 2) return late; } return left.slice(0, 2); }
  /** The rules after a match. A draw sends nobody out. */
  function after(s, winner, loser) {
    const wins = { ...s.wins }; if (winner) wins[winner] = (wins[winner] || 0) + 1; if (!winner) return setup({ ...s, wins, champion: "" });
    if (s.mode === "stay") return setup({ ...s, wins, champion: "", order: [winner, ...s.order.filter(x => x !== winner && x !== loser), loser] });
    const out = [...s.out, loser], left = s.order.filter(x => !out.includes(x)); return left.length === 1 ? setup({ ...s, wins, out: [], champion: left[0] }) : setup({ ...s, wins, out, champion: "" });
  }
  return { ...scheme, MOST, setup, gather, next, after };
});
