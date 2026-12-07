// Bug Hop's team leaderboard, without the page. A score is posted (only when the player presses Post to Jira) as a
// comment on one dedicated Jira task the team shares, e.g. "Bug Hop leaderboard", never on a work ticket. Its first
// line is a marker Crew reads back:
//   [[bughop v1]] score=253 character=Python sprint=12 bugs=25 combo=4
// followed by a friendly line for people reading the task in Jira. The leaderboard is every such comment on the
// task: each person's highest score, for the current sprint or all time. Loaded by index.html (window.BugHopScores)
// and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.BugHopScores = make();
})(typeof self !== "undefined" ? self : this, function () {
  const MARKER = "[[bughop v1]]";
  const LINE = /\[\[bughop v1\]\][ \t]+score=(\d{1,7})[ \t]+character=([A-Za-z][A-Za-z-]{0,19})[ \t]+sprint=(\d{1,6}|-)[ \t]+bugs=(\d{1,6})[ \t]+combo=(\d{1,2})/;
  const KEY = /^[A-Za-z][A-Za-z0-9_]*-\d+$/;
  const BUG = "\u{1F41B}", DASH = "—";

  /** The issue key in what was typed or pasted: "crew-42", "CREW-42" or a Jira link to the issue. Null if none. */
  function issueKey(text) {
    const s = String(text || "").trim();
    if (KEY.test(s)) return s.toUpperCase();
    const m = s.match(/(?:\/browse\/|[?&]selectedIssue=)([A-Za-z][A-Za-z0-9_]*-\d+)/);
    return m ? m[1].toUpperCase() : null;
  }

  /** The marker line for a run: {score, character (its name), sprint (a number or null), bugs, combo}. */
  function line(run) {
    const n = v => Math.max(0, Math.floor(Number(v) || 0));
    const name = String(run.character || "Ducky").replace(/[^A-Za-z-]/g, "").slice(0, 20) || "Ducky";
    return `${MARKER} score=${n(run.score)} character=${name} sprint=${run.sprint == null ? "-" : n(run.sprint)} bugs=${n(run.bugs)} combo=${Math.min(99, n(run.combo))}`;
  }

  /** The friendly line under it. blockedBy: the key of the ticket that ended the run, or null for a merge conflict. */
  function friendly(run) {
    const bugs = Math.max(0, Math.floor(run.bugs || 0));
    const by = run.blockedBy ? run.blockedBy : "a merge conflict";
    return `${BUG} Squashed ${bugs} bug${bugs === 1 ? "" : "s"} as ${run.character} before ${by} got me ${DASH} ${run.score} pts`;
  }

  /** The comment to post (Jira's document format): the marker line, then the friendly one. */
  function comment(run) {
    const para = text => ({ type: "paragraph", content: [{ type: "text", text }] });
    return { body: { type: "doc", version: 1, content: [para(line(run)), para(friendly(run))] } };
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

  /** The run in a comment's text, or null when it has no proper marker line. */
  function parse(t) {
    const m = LINE.exec(String(t || ""));
    if (!m) return null;
    return { score: Number(m[1]), character: m[2], sprint: m[3] === "-" ? null : Number(m[3]), bugs: Number(m[4]), combo: Number(m[5]) };
  }

  /** Every posted run on the task, from Jira's comments: [{id, name, score, character, sprint, bugs, combo, at}]. */
  function entries(comments) {
    const list = [];
    for (const c of comments || []) {
      const a = c && c.author;
      if (!a || typeof a.accountId !== "string" || !a.accountId) continue;
      const r = parse(text(c.body));
      if (!r) continue;
      list.push({ id: a.accountId, name: String(a.displayName || "").trim().slice(0, 80) || "Someone", ...r, at: String(c.created || "") });
    }
    return list;
  }

  const time = at => { const t = Date.parse(at); return Number.isNaN(t) ? 0 : t; };

  /**
   * The leaderboard: each person once, with their highest score (an equal score keeps the earlier one), highest
   * first; a tie goes to whoever got there first. range: {from, to} (dates or ISO strings) keeps only runs posted
   * in it, e.g. the current sprint.
   */
  function board(list, range) {
    const from = range && range.from ? time(range.from) : -Infinity, to = range && range.to ? time(range.to) : Infinity;
    const best = new Map();
    for (const e of list || []) {
      const t = time(e.at);
      if (t < from || t > to) continue;
      const had = best.get(e.id);
      if (!had || e.score > had.score || (e.score === had.score && t < time(had.at))) best.set(e.id, e);
    }
    return [...best.values()].sort((a, b) => b.score - a.score || time(a.at) - time(b.at));
  }

  /**
   * What a leaderboard shows in `n` rows: the top n, ranked 1, 2, 3 … with yours marked. When you're further down,
   * the top n-1, a gap, then your row.
   */
  function view(list, myId, n) {
    const ranked = (list || []).map((e, i) => ({ ...e, rank: i + 1, me: !!myId && e.id === myId }));
    const mine = ranked.findIndex(r => r.me);
    if (mine < n) return ranked.slice(0, n);
    return [...ranked.slice(0, n - 1), { gap: true }, ranked[mine]];
  }

  /** Your place on a board now (null if you're not on it) and where this run would put you. */
  function places(list, run) {
    const before = (list || []).findIndex(e => e.id === run.id);
    const after = board([...(list || []), run]).findIndex(e => e.id === run.id);
    return { before: before < 0 ? null : before + 1, after: after + 1 };
  }

  /**
   * The scores a run climbs past, lowest first: each teammate's best on `list` (a board) and your own best (the
   * higher of `myBest` and your row on it). Each step: {id, name, character, score, me, rank}, rank being its place
   * on the board (an equal score shares it). Scores of 0 aren't steps.
   */
  function ladder(list, myId, myBest) {
    const rows = list || [];
    const mine = Math.max(Number(myBest) || 0, ...rows.filter(e => myId && e.id === myId).map(e => Number(e.score) || 0));
    const steps = rows
      .filter(e => !(myId && e.id === myId) && Number(e.score) > 0)
      .map(e => ({ id: e.id, name: e.name, character: e.character || null, score: Number(e.score), me: false }));
    if (mine > 0) steps.push({ id: myId || "me", name: "Your best", character: null, score: mine, me: true });
    for (const st of steps) st.rank = 1 + steps.filter(o => o.score > st.score).length;
    return steps.sort((a, b) => a.score - b.score || (a.me ? -1 : b.me ? 1 : 0));
  }

  /**
   * Where `score` stands on a ladder: the next step to beat (the lowest one it hasn't gone past; an equal score
   * isn't past it yet), the last one it went past, the place it holds among the others (1 = ahead of everyone), and
   * top: it went past every step.
   */
  function climb(steps, score) {
    const list = steps || [], n = Number(score) || 0;
    const next = list.find(st => st.score >= n) || null;
    let passed = null;
    for (const st of list) if (st.score < n) passed = st;
    const place = 1 + list.filter(st => !st.me && st.score >= n).length;
    return { next, passed, place, top: !next && list.length > 0 };
  }

  /** Initials for an avatar: "Rana Khalil" → "RK". */
  function initials(name) {
    const w = String(name || "").trim().split(/\s+/).filter(Boolean);
    if (!w.length) return "?";
    return (w[0][0] + (w.length > 1 ? w[w.length - 1][0] : "")).toUpperCase();
  }

  /**
   * The sprint the player is in, from the sprint field of their issues in open sprints: the active sprint most of
   * them are in. {name, number (the last number in its name, or null), start, end}, or null.
   */
  function sprint(values) {
    const count = new Map();
    for (const v of values || []) {
      for (const sp of Array.isArray(v) ? v : [v]) {
        if (!sp || sp.state !== "active" || sp.id == null) continue;
        const had = count.get(sp.id);
        count.set(sp.id, { sp, n: had ? had.n + 1 : 1 });
      }
    }
    let top = null;
    for (const c of count.values()) if (!top || c.n > top.n) top = c;
    if (!top) return null;
    const name = String(top.sp.name || "Sprint");
    const nums = name.match(/\d+/g);
    return { id: top.sp.id, name, number: nums ? Number(nums[nums.length - 1]) : null, start: top.sp.startDate || null, end: top.sp.endDate || null };
  }

  return { MARKER, issueKey, line, friendly, comment, text, parse, entries, board, view, places, ladder, climb, initials, sprint };
});
