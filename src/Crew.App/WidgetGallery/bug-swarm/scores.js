// Bug Swarm's team leaderboard, without the page. A run is posted (only when the player presses Post to Jira) as a
// comment on the team's Bug Swarm task, never on a work ticket. Its first line is a marker Crew reads back:
//   [[bugswarm v1]] score=4210 minutes=10 won=1 time=600 kills=1830 team=3 character=qa level=24
// followed by a friendly line for people reading the task in Jira. Each run length (5, 10, 15, 20 minutes) has its
// own board: each person's best score on it. Loaded by index.html (window.BugSwarmScores) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.BugSwarmScores = make();
})(typeof self !== "undefined" ? self : this, function () {
  const MARKER = "[[bugswarm v1]]";
  const LINE = /\[\[bugswarm v1\]\][ \t]+score=(\d{1,9})[ \t]+minutes=(0|5|10|15|20)[ \t]+won=([01])[ \t]+time=(\d{1,5})[ \t]+kills=(\d{1,8})[ \t]+team=([1-4])[ \t]+character=([a-z]{1,12})[ \t]+level=(\d{1,3})(?:[ \t]+tier=([0-4]))?(?:[ \t]+grade=([0-7]))?/;
  const KEY = /^[A-Za-z][A-Za-z0-9_]*-\d+$/;
  const n = v => Math.max(0, Math.floor(Number(v) || 0));

  /** The issue key in what was typed or pasted: "crew-42", "CREW-42" or a Jira link to the issue. Null if none. */
  function issueKey(text) {
    const s = String(text || "").trim();
    if (KEY.test(s)) return s.toUpperCase();
    const m = s.match(/(?:\/browse\/|[?&]selectedIssue=)([A-Za-z][A-Za-z0-9_]*-\d+)/);
    return m ? m[1].toUpperCase() : null;
  }

  const clock = sec => `${Math.floor(n(sec) / 60)}:${String(n(sec) % 60).padStart(2, "0")}`;

  // priorities, by number, for the line people read (data.js PRIORITIES has the rest)
  const PRIORITY = ["Low", "Medium", "High", "Highest", "Blocker"];

  /**
   * The marker line: run {score, minutes, won, time, kills, team (players), character, level, tier (the priority),
   * grade (the poster's rank)}. tier and grade come only when above 0, so older lines read the same.
   */
  function line(r) {
    const minutes = [0, 5, 10, 15, 20].includes(Number(r.minutes)) ? Number(r.minutes) : 10;
    const character = String(r.character || "frontend").replace(/[^a-z]/g, "").slice(0, 12) || "frontend";
    return `${MARKER} score=${n(r.score)} minutes=${minutes} won=${r.won ? 1 : 0} time=${n(r.time)} kills=${n(r.kills)} team=${Math.min(4, Math.max(1, n(r.team)))} character=${character} level=${Math.min(999, Math.max(1, n(r.level)))}`
      + (n(r.tier) > 0 ? ` tier=${Math.min(4, n(r.tier))}` : "") + (n(r.grade) > 0 ? ` grade=${Math.min(7, n(r.grade))}` : "");
  }

  /** The friendly line under it. name: the developer's name ("QA"). */
  function friendly(r, name) {
    const team = n(r.team) > 1 ? ` with ${n(r.team) - 1} teammate${n(r.team) === 2 ? "" : "s"}` : "";
    const how = r.won ? `Shipped the ${r.minutes}-minute release` : Number(r.minutes) === 0 ? `Held off the swarm for ${clock(r.time)} in an unlimited run`
      : `Held off the swarm for ${clock(r.time)} of ${r.minutes} minutes`;
    const at = n(r.tier) > 0 ? ` at ${PRIORITY[Math.min(4, n(r.tier))]} priority` : "";
    return `\u{1FAB2} ${how}${at} as ${name || r.character}${team}: ${n(r.kills)} bugs squashed, ${n(r.score)} points`;
  }

  /** The comment to post (Jira's document format): the marker line, then the friendly one. */
  function comment(r, name) {
    const para = text => ({ type: "paragraph", content: [{ type: "text", text }] });
    return { body: { type: "doc", version: 1, content: [para(line(r)), para(friendly(r, name))] } };
  }

  /** The plain text of a comment body: a string, or a Jira document (its text, a line per paragraph). */
  function text(body) {
    if (body == null) return "";
    if (typeof body === "string") return body;
    const out = [];
    const walk = node => {
      if (!node || typeof node !== "object") return;
      if (node.type === "text" && typeof node.text === "string") out.push(node.text);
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
    return { score: +m[1], minutes: +m[2], won: m[3] === "1", time: +m[4], kills: +m[5], team: +m[6], character: m[7], level: +m[8], tier: +(m[9] || 0), grade: +(m[10] || 0) };
  }

  /** Every posted run on the task, from Jira's comments: [{id, name, at, ...run}]. */
  function entries(comments) {
    const list = [];
    for (const c of comments || []) {
      const a = c && c.author;
      if (!a || typeof a.accountId !== "string" || !a.accountId) continue;
      const r = parse(text(c.body));
      if (r) list.push({ id: a.accountId, name: String(a.displayName || "").trim().slice(0, 80) || "Someone", ...r, at: String(c.created || "") });
    }
    return list;
  }

  const time = at => { const t = Date.parse(at); return Number.isNaN(t) ? 0 : t; };

  /** One run length's board: each person once with their best score, highest first; a tie goes to whoever was first. */
  function board(list, minutes) {
    const best = new Map(), grade = new Map();
    // a person's rank: the highest any of their lines shows (it only grows)
    for (const e of list || []) grade.set(e.id, Math.max(grade.get(e.id) || 0, e.grade || 0));
    for (const e of list || []) {
      if (e.minutes !== minutes) continue;
      const had = best.get(e.id);
      if (!had || e.score > had.score || (e.score === had.score && time(e.at) < time(had.at))) best.set(e.id, e);
    }
    return [...best.values()].map(e => ({ ...e, grade: grade.get(e.id) || 0 })).sort((a, b) => b.score - a.score || time(a.at) - time(b.at));
  }

  /** The top n rows, ranked, yours marked; when you're further down, the top n-1, a gap, then your row. */
  function view(list, myId, rows) {
    const ranked = (list || []).map((e, i) => ({ ...e, rank: i + 1, me: !!myId && e.id === myId }));
    const mine = ranked.findIndex(r => r.me);
    if (mine < rows) return ranked.slice(0, rows);
    return [...ranked.slice(0, rows - 1), { gap: true }, ranked[mine]];
  }

  /** Initials for an avatar: "Rana Khalil" → "RK". */
  function initials(name) {
    const w = String(name || "").trim().split(/\s+/).filter(Boolean);
    return ((w[0] || "?")[0] + (w.length > 1 ? w[w.length - 1][0] : "")).toUpperCase();
  }

  return { MARKER, issueKey, line, friendly, comment, text, parse, entries, board, view, initials, clock };
});
