// Overtake's team leaderboard, without the page: the best lap on each map. A lap is posted (only when the player
// presses Post to Jira) as a comment on the team's game task (the one races are kept on, shared with the other
// games). Its first line is a marker Crew reads back:
//   [[overtake v1]] map=cedar-loop lap=14320 laps=5
// (lap in milliseconds) followed by a friendly line for people reading the task in Jira. Loaded by index.html
// (window.OvertakeScores) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./tracks.js"), require("./game.js"));
  else root.OvertakeScores = make(root.OvertakeTracks, root.Overtake);
})(typeof self !== "undefined" ? self : this, function (Tracks, Game) {
  const MARKER = "[[overtake v1]]";
  const LINE = /\[\[overtake v1\]\][ \t]+map=([a-z-]{2,30})[ \t]+lap=(\d{4,7})[ \t]+laps=(\d{1,2})/;

  /** The marker line for a race: {map, lap (ms), laps}. */
  const line = g => `${MARKER} map=${g.map} lap=${Math.round(g.lap)} laps=${g.laps}`;
  /** The line under it, for people. */
  const friendly = g => `\u{1F3CE}\u{FE0F} Best lap on ${Tracks.byId(g.map).name}: ${Game.clock(g.lap / 1000)}`;

  /** The comment to post (Jira's document format): the marker line, then the friendly one. */
  function comment(g) {
    const para = text => ({ type: "paragraph", content: [{ type: "text", text }] });
    return { body: { type: "doc", version: 1, content: [para(line(g)), para(friendly(g))] } };
  }

  /** The plain text of a comment body: a string, or a Jira document (its text, a line per paragraph). */
  function text(body) {
    if (body == null) return "";
    if (typeof body === "string") return body;
    const out = [];
    const walk = node => {
      if (!node || typeof node !== "object") return;
      if (node.type === "text" && typeof node.text === "string") out.push(node.text);
      if (node.type === "hardBreak") out.push("\n");
      if (Array.isArray(node.content)) node.content.forEach(walk);
      if (node.type === "paragraph" || node.type === "heading") out.push("\n");
    };
    walk(body);
    return out.join("");
  }

  /** The lap in a comment's text, or null: no marker line, or a map this version doesn't have. */
  function parse(t) {
    const m = LINE.exec(String(t || ""));
    return m && Tracks.byId(m[1]) ? { map: m[1], lap: Number(m[2]), laps: Number(m[3]) } : null;
  }

  /** Every posted lap on the task, from Jira's comments: [{id, name, map, lap, laps, at}]. */
  function entries(comments) {
    const list = [];
    for (const c of comments || []) {
      const a = c && c.author;
      if (!a || typeof a.accountId !== "string" || !a.accountId) continue;
      const g = parse(text(c.body));
      if (g) list.push({ id: a.accountId, name: String(a.displayName || "").trim().slice(0, 80) || "Someone", ...g, at: String(c.created || "") });
    }
    return list;
  }

  const when = at => { const t = Date.parse(at); return Number.isNaN(t) ? 0 : t; };

  /** One map's leaderboard: each person once, with their fastest lap, fastest first; a tie goes to who was first. */
  function board(list, map) {
    const best = new Map(), before = (a, b) => a.lap - b.lap || when(a.at) - when(b.at);
    for (const e of list || []) if (e.map === map && (!best.has(e.id) || before(e, best.get(e.id)) < 0)) best.set(e.id, e);
    return [...best.values()].sort(before);
  }

  /** What a board shows in `n` rows: the top n with yours marked; when you're further down, the top n-1, a gap, you. */
  function view(list, myId, n) {
    const ranked = (list || []).map((e, i) => ({ ...e, rank: i + 1, me: !!myId && e.id === myId }));
    const mine = ranked.findIndex(r => r.me);
    if (mine < n) return ranked.slice(0, n);
    return [...ranked.slice(0, n - 1), { gap: true }, ranked[mine]];
  }

  /** Your place on the lap's map now (null if you're not on it) and where this lap would put you. */
  function places(list, game) {
    const before = board(list, game.map).findIndex(e => e.id === game.id);
    const after = board([...(list || []), game], game.map).findIndex(e => e.id === game.id);
    return { before: before < 0 ? null : before + 1, after: after + 1 };
  }

  return { MARKER, line, friendly, comment, text, parse, entries, board, view, places };
});
