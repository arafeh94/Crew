// Tests for Daily Puzzle's rules and words. Run: node --test tests/widgets/daily-puzzle.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "daily-puzzle");
const W = require(path.join(dir, "words.js")), G = require(path.join(dir, "game.js"));

const TODAY = "2026-12-24";
const wrong = (date, n) => [...W.guesses].filter(w => w !== G.answerFor(date)).slice(0, n);
const won = (date, tries = 3) => ({ g: [...wrong(date, tries - 1), G.answerFor(date)] });

test("the words are five letters, answers are unique and can be typed", () => {
  assert.ok(W.answers.length > 500);
  assert.equal(new Set(W.answers).size, W.answers.length);
  for (const w of W.guesses) assert.match(w, /^[a-z]{5}$/);
  for (const w of W.answers) assert.ok(G.isWord(w), w);
  assert.ok(G.isWord("CLOUD"));
  assert.ok(!G.isWord("zzzzz"));
});

test("the order of the answers is fixed: changing it gives teammates different words", () => {
  assert.deepEqual(W.answers.slice(0, 5), ["plain", "spark", "cause", "court", "crawl"]);
});

test("each day has its own word, in order, across months and before the first day", () => {
  assert.equal(G.answerFor("2026-12-01"), W.answers[0]);
  assert.equal(G.answerFor("2027-01-01"), W.answers[31]);
  assert.equal(G.answerFor("2026-11-30"), W.answers.at(-1));
  assert.equal(G.addDays("2027-03-01", -1), "2027-02-28");
  assert.equal(G.dateOf(new Date(2026, 11, 4, 23, 59)), "2026-12-04");
});

test("colours: right place first, and a letter is never marked more often than the word has it", () => {
  assert.equal(G.score("cloud", "build"), "01012");
  assert.equal(G.score("guild", "build"), "02222");
  assert.equal(G.score("allow", "llama"), "12100");
  assert.equal(G.score("geese", "those"), "00022");
  assert.equal(G.score("eerie", "steel"), "11000");
  assert.deepEqual(G.letters(["cloud", "guild"], "build"), { c: 0, l: 2, o: 0, u: 2, d: 2, g: 0, i: 2 });
});

test("a game ends when solved or after six tries", () => {
  assert.equal(G.state([], "build"), "playing");
  assert.equal(G.state(["cloud", "build"], "build"), "solved");
  assert.equal(G.state(Array(6).fill("cloud"), "build"), "lost");
  assert.equal(G.state([...Array(5).fill("cloud"), "build"], "build"), "solved");
});

test("the streak survives an unfinished today, not a lost one or a missed day", () => {
  const y = G.addDays(TODAY, -1), y2 = G.addDays(TODAY, -2), y4 = G.addDays(TODAY, -4);
  const games = { [y]: won(y, 3), [y2]: won(y2, 5), [y4]: won(y4) };
  assert.equal(G.stats(games, TODAY).streak, 2);
  assert.equal(G.stats({ ...games, [TODAY]: { g: wrong(TODAY, 2) } }, TODAY).streak, 2);
  assert.equal(G.stats({ ...games, [TODAY]: won(TODAY) }, TODAY).streak, 3);
  assert.equal(G.stats({ ...games, [TODAY]: { g: wrong(TODAY, 6) } }, TODAY).streak, 0);
  assert.equal(G.stats({ [y]: { ...won(y), late: true } }, TODAY).streak, 0);
});

test("the numbers count finished days, and days left unfinished as missed", () => {
  const y = G.addDays(TODAY, -1), y2 = G.addDays(TODAY, -2);
  const s = G.stats({ [y]: won(y, 4), [y2]: { g: wrong(y2, 2) }, [TODAY]: { g: wrong(TODAY, 1) } }, TODAY);
  assert.deepEqual(s, { streak: 1, played: 2, solved: 50, average: 4 });
  assert.deepEqual(G.stats({}, TODAY), { streak: 0, played: 0, solved: 0, average: 0 });
});

test("the team gets colours, never letters, and not days played later", () => {
  const y = G.addDays(TODAY, -1), old = G.addDays(TODAY, -20);
  const p = G.property({ accountId: "712:ab", name: "Sam" }, { [TODAY]: won(TODAY, 2), [y]: { ...won(y), late: true }, [old]: won(old) }, TODAY);
  assert.deepEqual(Object.keys(p.days), [TODAY]);
  assert.match(p.days[TODAY], /^[012]{5}\.22222$/);
  assert.ok(!JSON.stringify(p).includes(G.answerFor(TODAY)));
  assert.equal(G.readPlayer(p, TODAY).state, "solved");
  assert.equal(G.readPlayer(p, y).state, "none");
  assert.ok(G.isPlayer(G.propertyKey("712:ab")));
  assert.equal(G.propertyKey("712:ab"), "dailypuzzle.p.712_ab");
});

test("a broken property or saved game is ignored", () => {
  for (const v of [null, "x", {}, { v: 2, id: "a", days: {} }, { v: 1, id: 5, days: {} }, { v: 1, id: "a" }]) assert.equal(G.readPlayer(v, TODAY), null);
  assert.deepEqual(G.readPlayer({ v: 1, id: "a", days: { [TODAY]: "<b>" } }, TODAY).rows, []);
  assert.deepEqual(G.readGames({ [TODAY]: { g: ["cloud", 5, "toolong"] }, bad: { g: ["cloud"] }, "2026-12-23": null }), { [TODAY]: { g: ["cloud"] } });
});

test("the board: fewest tries first, then missed, playing, not started", () => {
  const p = (name, state, n) => ({ id: name, name, state, rows: Array(n).fill("00000") });
  const list = [p("Zed", "none", 0), p("Kim", "playing", 2), p("Lee", "lost", 6), p("Ann", "solved", 5), p("Bo", "solved", 3)];
  assert.deepEqual(G.board(list).map(x => x.name), ["Bo", "Ann", "Lee", "Kim", "Zed"]);
});
