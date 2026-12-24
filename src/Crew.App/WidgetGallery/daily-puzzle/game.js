// Daily Puzzle's rules, without the page: the word of a day, a guess's colours, your numbers, and what the team sees.
// Loaded by index.html (window.PuzzleGame) and by the node tests.
//
// The team board: each player keeps one property on the team's game task (Jira issue properties notify nobody and
// don't show in Jira), written only by them:
//   dailypuzzle.p.<account>  {v: 1, id, name, days: {"2026-12-24": "00100.10200"}}
// A day is its guesses' colours (0 not in the word, 1 elsewhere, 2 right place), never the letters or the word.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./words.js"));
  else root.PuzzleGame = make(root.PuzzleWords);
})(typeof self !== "undefined" ? self : this, function (words) {
  const TRIES = 6, LEN = 5, FIRST = "2026-12-01", PREFIX = "dailypuzzle.p.", KEPT = 7, DAY = 86400000;
  const DATE = /^\d{4}-\d{2}-\d{2}$/, ROWS = /^[012]{5}(\.[012]{5}){0,5}$/;
  const pad = n => String(n).padStart(2, "0");

  /** A date as "2026-12-24", on this PC's calendar. */
  const dateOf = d => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
  const dayNumber = date => Math.round((Date.parse(date + "T00:00:00Z") - Date.parse(FIRST + "T00:00:00Z")) / DAY);
  /** The date `n` days after (before, when negative) another. */
  const addDays = (date, n) => new Date(Date.parse(date + "T00:00:00Z") + n * DAY).toISOString().slice(0, 10);

  /** The word of a day: the same on every PC. */
  function answerFor(date) {
    const n = words.answers.length;
    return words.answers[((dayNumber(date) % n) + n) % n];
  }

  const isWord = w => words.guesses.has(String(w).toLowerCase());

  /** A guess's colours, "02110": 2 right place, 1 elsewhere in the word, 0 not (or no more of that letter). */
  function score(guess, answer) {
    const out = [0, 0, 0, 0, 0], left = {};
    for (let i = 0; i < LEN; i++) {
      if (guess[i] === answer[i]) out[i] = 2;
      else left[answer[i]] = (left[answer[i]] || 0) + 1;
    }
    for (let i = 0; i < LEN; i++) {
      if (out[i] === 0 && left[guess[i]] > 0) { out[i] = 1; left[guess[i]]--; }
    }
    return out.join("");
  }

  /** The best colour each letter has had: {a: 2, b: 0}. */
  function letters(guesses, answer) {
    const best = {};
    for (const g of guesses) {
      const s = score(g, answer);
      for (let i = 0; i < LEN; i++) best[g[i]] = Math.max(best[g[i]] || 0, Number(s[i]));
    }
    return best;
  }

  /** "playing", "solved" or "lost". */
  function state(guesses, answer) {
    if (guesses.length && guesses[guesses.length - 1] === answer) return "solved";
    return guesses.length >= TRIES ? "lost" : "playing";
  }

  /** Saved games read back, broken ones dropped: {date: {g: [words], late?}}. */
  function readGames(v) {
    const out = {};
    if (!v || typeof v !== "object") return out;
    for (const [date, game] of Object.entries(v)) {
      if (!DATE.test(date) || !game || !Array.isArray(game.g)) continue;
      const g = game.g.filter(w => typeof w === "string" && /^[a-z]{5}$/.test(w)).slice(0, TRIES);
      if (g.length) out[date] = game.late ? { g, late: true } : { g };
    }
    return out;
  }

  /** Your numbers. A day played later doesn't count, and today breaks the streak only once it's lost. */
  function stats(games, today) {
    let played = 0, solved = 0, tries = 0;
    const won = date => { const x = games[date]; return !!x && !x.late && state(x.g, answerFor(date)) === "solved"; };
    for (const [date, x] of Object.entries(games)) {
      const s = state(x.g, answerFor(date));
      if (x.late || s === "playing" && date >= today) continue;
      played++;
      if (s === "solved") { solved++; tries += x.g.length; }
    }
    let streak = 0, day = today;
    const now = games[today];
    if (!won(today) && !(now && state(now.g, answerFor(today)) === "lost")) day = addDays(today, -1);
    while (won(day)) { streak++; day = addDays(day, -1); }
    return { streak, played, solved: played ? Math.round(100 * solved / played) : 0, average: solved ? tries / solved : 0 };
  }

  // ---------- the team board
  const propertyKey = accountId => PREFIX + String(accountId).replace(/[^A-Za-z0-9_-]/g, "_");
  const isPlayer = key => String(key).startsWith(PREFIX);

  /** What to store on the task: the last days' colours, without letters. Days played later are left out. */
  function property(me, games, today) {
    const days = {};
    for (let i = 0; i < KEPT; i++) {
      const date = addDays(today, -i), x = games[date];
      if (x && !x.late) days[date] = x.g.map(w => score(w, answerFor(date))).join(".");
    }
    return { v: 1, id: me.accountId, name: String(me.name || "").slice(0, 80), days };
  }

  /** A player's day read back from the task, checked: {id, name, rows, state} or null. */
  function readPlayer(v, date) {
    if (!v || typeof v !== "object" || v.v !== 1 || typeof v.id !== "string" || !v.id || !v.days || typeof v.days !== "object") return null;
    const s = v.days[date];
    const rows = typeof s === "string" && ROWS.test(s) ? s.split(".") : [];
    const won = rows.length && rows[rows.length - 1] === "22222";
    return { id: v.id, name: String(v.name || "").trim().slice(0, 80) || "Someone", rows, state: won ? "solved" : rows.length >= TRIES ? "lost" : rows.length ? "playing" : "none" };
  }

  /** The board: who solved it in the fewest tries first, then missed, still playing, and not started. */
  function board(players) {
    const rank = { solved: 0, lost: 1, playing: 2, none: 3 };
    return [...players].sort((a, b) => rank[a.state] - rank[b.state] || (a.state === "solved" ? a.rows.length - b.rows.length : 0) || a.name.localeCompare(b.name));
  }

  return { TRIES, LEN, FIRST, dateOf, addDays, dayNumber, answerFor, isWord, score, letters, state, readGames, stats, propertyKey, isPlayer, property, readPlayer, board };
});
