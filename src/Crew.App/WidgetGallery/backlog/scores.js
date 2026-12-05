// Backlog's team leaderboard, without the page. A score is posted (only when the player presses Post to Jira) as a
// comment on the team's game task (the one races are kept on; Bug Hop's leaderboard can share it). Its first line is
// a marker Crew reads back:
//   [[backlog v1]] score=15440 lines=30 sprint=4 bugs=7
// followed by a friendly line for people reading the task in Jira. The leaderboard is every such comment on the
// task: each person's highest score. Loaded by index.html (window.BacklogScores) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.BacklogScores = make();
})(typeof self !== "undefined" ? self : this, function () {
  const MARKER = "[[backlog v1]]";
  const LINE = /\[\[backlog v1\]\][ \t]+score=(\d{1,8})[ \t]+lines=(\d{1,6})[ \t]+sprint=(\d{1,3})[ \t]+bugs=(\d{1,6})/;
  const n = v => Math.max(0, Math.floor(Number(v) || 0));

  /** The marker line for a game: {score, lines, level, bugs}. */
  function line(g) {
    return `${MARKER} score=${Math.min(99999999, n(g.score))} lines=${Math.min(999999, n(g.lines))} sprint=${Math.min(999, Math.max(1, n(g.level)))} bugs=${Math.min(999999, n(g.bugs))}`;
  }

  /** The line under it, for people. */
  function friendly(g) {
    const lines = n(g.lines), bugs = n(g.bugs);
    const parts = [`Shipped ${lines} row${lines === 1 ? "" : "s"}`];
    if (bugs) parts.push(`squashed ${bugs} bug${bugs === 1 ? "" : "s"}`);
    return `\u{1F9F1} ${parts.join(" and ")}, reaching sprint ${Math.max(1, n(g.level))} — ${n(g.score).toLocaleString("en-US")} pts`;
  }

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

  /** The game in a comment's text, or null when it has no proper marker line. */
  function parse(t) {
    const m = LINE.exec(String(t || ""));
    return m ? { score: Number(m[1]), lines: Number(m[2]), level: Number(m[3]), bugs: Number(m[4]) } : null;
  }

  /** Every posted game on the task, from Jira's comments: [{id, name, score, lines, level, bugs, at}]. */
  function entries(comments) {
    const list = [];
    for (const c of comments || []) {
      const a = c && c.author;
      if (!a || typeof a.accountId !== "string" || !a.accountId) continue;
      const g = parse(text(c.body));
      if (!g) continue;
      list.push({ id: a.accountId, name: String(a.displayName || "").trim().slice(0, 80) || "Someone", ...g, at: String(c.created || "") });
    }
    return list;
  }

  const time = at => { const t = Date.parse(at); return Number.isNaN(t) ? 0 : t; };

  /** The leaderboard: each person once, with their highest score, highest first; a tie goes to who got there first. */
  function board(list) {
    const best = new Map();
    for (const e of list || []) {
      const had = best.get(e.id);
      if (!had || e.score > had.score || (e.score === had.score && time(e.at) < time(had.at))) best.set(e.id, e);
    }
    return [...best.values()].sort((a, b) => b.score - a.score || time(a.at) - time(b.at));
  }

  /** What a board shows in `n` rows: the top n with yours marked; when you're further down, the top n-1, a gap, you. */
  function view(list, myId, n) {
    const ranked = (list || []).map((e, i) => ({ ...e, rank: i + 1, me: !!myId && e.id === myId }));
    const mine = ranked.findIndex(r => r.me);
    if (mine < n) return ranked.slice(0, n);
    return [...ranked.slice(0, n - 1), { gap: true }, ranked[mine]];
  }

  /** Your place on the board now (null if you're not on it) and where this game would put you. */
  function places(list, game) {
    const before = board(list).findIndex(e => e.id === game.id);
    const after = board([...(list || []), game]).findIndex(e => e.id === game.id);
    return { before: before < 0 ? null : before + 1, after: after + 1 };
  }

  return { MARKER, line, friendly, comment, text, parse, entries, board, view, places };
});
