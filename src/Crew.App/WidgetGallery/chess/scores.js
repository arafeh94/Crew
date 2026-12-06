// Chess team ratings, without the page. A finished team game is posted (only when a player presses Post to Jira)
// as a comment on the team's game task, never on a work ticket. Its first line is a marker Crew reads back:
//   [[chess v1]] game=ab12cd-1 result=1-0 reason=mate plies=67 clock=5+0 white=<account> black=<account> wn=Sam%20Astor bn=Lee%20Ray
// then a friendly line for people reading the task in Jira, then the moves. Ratings are Elo, replayed over every
// posted game in the order they were posted (each game counted once, and only when one of its players posted it).
// Loaded by index.html (window.ChessScores) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.ChessScores = make();
})(typeof self !== "undefined" ? self : this, function () {
  const MARKER = "[[chess v1]]";
  const KEY = /^[A-Za-z][A-Za-z0-9_]*-\d+$/;
  const ACCOUNT = /^[A-Za-z0-9:_-]{1,128}$/;
  const RESULTS = new Set(["1-0", "0-1", "1/2-1/2"]);
  const REASONS = ["mate", "resign", "time", "abandon", "stalemate", "repetition", "fifty", "material", "agreed"];
  const CLOCK = /^(none|\d{1,2}\+\d{1,2})$/;
  const START = 1200, K = 32;

  /** The issue key in what was typed or pasted: "crew-42", "CREW-42" or a Jira link to the issue. Null if none. */
  function issueKey(text) {
    const s = String(text || "").trim();
    if (KEY.test(s)) return s.toUpperCase();
    const m = s.match(/(?:\/browse\/|[?&]selectedIssue=)([A-Za-z][A-Za-z0-9_]*-\d+)/);
    return m ? m[1].toUpperCase() : null;
  }

  const cleanName = v => String(v || "").replace(/\s+/g, " ").trim().slice(0, 80) || "Someone";

  /**
   * The marker line. g: {gid, result, reason, plies, clock, white: {id, name}, black: {id, name}}.
   */
  function line(g) {
    return `${MARKER} game=${g.gid} result=${g.result} reason=${g.reason} plies=${Math.max(0, g.plies | 0)} clock=${CLOCK.test(g.clock) ? g.clock : "none"}`
      + ` white=${g.white.id} black=${g.black.id} wn=${encodeURIComponent(cleanName(g.white.name))} bn=${encodeURIComponent(cleanName(g.black.name))}`;
  }

  const WORDS = {
    mate: "by checkmate", resign: "by resignation", time: "on time", abandon: "after the other player left",
    stalemate: "by stalemate", repetition: "by threefold repetition", fifty: "by the fifty-move rule",
    material: "with too little material to mate", agreed: "by agreement",
  };

  /** "Sam Astor beat Lee Ray by checkmate in 34 moves · 5+0" */
  function friendly(g) {
    const moves = Math.ceil(Math.max(0, g.plies | 0) / 2), clock = g.clock && g.clock !== "none" ? ` · ${g.clock}` : "";
    const w = cleanName(g.white.name), b = cleanName(g.black.name);
    const how = `${WORDS[g.reason] || ""} in ${moves} move${moves === 1 ? "" : "s"}${clock}`;
    if (g.result === "1/2-1/2") return `♟️ ${w} (white) and ${b} drew ${how}`;
    const [win, lose] = g.result === "1-0" ? [`${w} (white)`, `${b} (black)`] : [`${b} (black)`, `${w} (white)`];
    return `♟️ ${win} beat ${lose} ${how}`;
  }

  /** The comment to post (Jira's document format): the marker line, the friendly one, then the moves. */
  function comment(g, movetext) {
    const para = text => ({ type: "paragraph", content: [{ type: "text", text }] });
    const content = [para(line(g)), para(friendly(g))];
    if (movetext) content.push({ type: "codeBlock", attrs: { language: "text" }, content: [{ type: "text", text: String(movetext).slice(0, 6000) }] });
    return { body: { type: "doc", version: 1, content } };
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
      if (node.type === "paragraph" || node.type === "heading" || node.type === "codeBlock") out.push("\n");
    };
    walk(body);
    return out.join("");
  }

  /** The game in a comment's text, or null when it has no proper marker line. */
  function parse(t) {
    const s = String(t || "");
    const i = s.indexOf(MARKER);
    if (i < 0) return null;
    const fields = {};
    for (const w of s.slice(i + MARKER.length).split("\n")[0].trim().split(/[ \t]+/)) {
      const eq = w.indexOf("=");
      if (eq > 0) fields[w.slice(0, eq)] = w.slice(eq + 1);
    }
    let wn, bn;
    try { wn = decodeURIComponent(fields.wn || ""); bn = decodeURIComponent(fields.bn || ""); } catch { return null; }
    if (!/^[a-z0-9]{6}-\d{1,4}$/.test(fields.game || "") || !RESULTS.has(fields.result) || !REASONS.includes(fields.reason)) return null;
    if (!ACCOUNT.test(fields.white || "") || !ACCOUNT.test(fields.black || "") || fields.white === fields.black) return null;
    const plies = parseInt(fields.plies, 10);
    return {
      gid: fields.game, result: fields.result, reason: fields.reason, plies: Number.isFinite(plies) ? Math.max(0, Math.min(9999, plies)) : 0,
      clock: CLOCK.test(fields.clock || "") ? fields.clock : "none",
      white: { id: fields.white, name: cleanName(wn) }, black: { id: fields.black, name: cleanName(bn) },
    };
  }

  /**
   * Every posted game on the task, from Jira's comments, oldest first: [{...game, by, at}]. A game counts once
   * (its first post), and only when one of its own players posted it.
   */
  function entries(comments) {
    const list = [], seen = new Set();
    const sorted = (comments || []).slice().sort((a, b) => time(a && a.created) - time(b && b.created));
    for (const c of sorted) {
      const a = c && c.author;
      if (!a || typeof a.accountId !== "string") continue;
      const g = parse(text(c.body));
      if (!g || seen.has(g.gid) || (a.accountId !== g.white.id && a.accountId !== g.black.id)) continue;
      seen.add(g.gid);
      list.push({ ...g, by: a.accountId, at: String(c.created || "") });
    }
    return list;
  }

  const time = at => { const t = Date.parse(at); return Number.isNaN(t) ? 0 : t; };

  /** What a new result does to two ratings: {white, black} after. score: 1, 0.5 or 0 for white. */
  function elo(white, black, score) {
    const expect = 1 / (1 + Math.pow(10, (black - white) / 400));
    const d = K * (score - expect);
    return { white: white + d, black: black - d };
  }

  /**
   * The team's ratings from the games: [{id, name, rating (whole number), games, won, drawn, lost, at (last game)}],
   * highest first; among equal ratings, more games first.
   */
  function ratings(list) {
    const people = new Map();
    const person = p => {
      let x = people.get(p.id);
      if (!x) { x = { id: p.id, name: p.name, r: START, games: 0, won: 0, drawn: 0, lost: 0, at: "" }; people.set(p.id, x); }
      x.name = p.name || x.name;
      return x;
    };
    for (const g of list || []) {
      const w = person(g.white), b = person(g.black);
      const score = g.result === "1-0" ? 1 : g.result === "0-1" ? 0 : 0.5;
      const after = elo(w.r, b.r, score);
      w.r = after.white; b.r = after.black;
      w.games++; b.games++;
      if (score === 1) { w.won++; b.lost++; } else if (score === 0) { b.won++; w.lost++; } else { w.drawn++; b.drawn++; }
      w.at = b.at = g.at;
    }
    return [...people.values()]
      .map(x => ({ id: x.id, name: x.name, rating: Math.round(x.r), games: x.games, won: x.won, drawn: x.drawn, lost: x.lost, at: x.at }))
      .sort((a, b) => b.rating - a.rating || b.games - a.games || a.name.localeCompare(b.name));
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

  return { MARKER, START, issueKey, line, friendly, comment, text, parse, entries, elo, ratings, view, initials };
});
