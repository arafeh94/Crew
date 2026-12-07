// Doubling in Sahra's Leekha and Trix: whoever holds the cards is asked, and nobody else learns who that is (the
// view shows only your own seat as asked). Run: node --test tests/widgets/sahra-doubles.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "sahra");
const L = require(path.join(dir, "leekha.js"));
const T = require(path.join(dir, "trix.js"));

/** The seats a view says are deciding, for each of the four players. */
const asked = (E, s) => [0, 1, 2, 3].map(i => E.view(s, i).asking);

test("leekha: each holder sees only themself asked, the others see nobody", () => {
  const s = L.create({ seed: 7 });
  for (let i = 0; i < 4; i++) L.act(s, i, { type: "give", cards: s.hands[i].slice(0, 3) });
  assert.equal(s.phase, "double");
  const holders = Object.keys(s.asked).map(Number);
  assert.ok(holders.length > 0);
  asked(L, s).forEach((a, i) => assert.deepEqual(a, holders.includes(i) ? [i] : []));
  assert.deepEqual(L.view(s, -1).asking, []); // a watcher
});

test("trix: in King, only the K♥'s holder sees themself asked", () => {
  const s = T.create({ seed: 11 });
  T.act(s, s.owner, { type: "contract", contract: "king" });
  assert.equal(s.phase, "double");
  const holder = [0, 1, 2, 3].find(i => s.hands[i].includes("KH"));
  asked(T, s).forEach((a, i) => assert.deepEqual(a, i === holder ? [i] : []));
});
