// Tests for Time & Balance's hour math. Run: node --test tests/widgets
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const H = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "time-balance", "hours.js"));

const at = (h, m = 0) => new Date(2026, 11, 3, h, m).getTime();   // Thursday 3 Dec 2026, local time

test("today is Crew's whole-day total, counting on while clocked in", () => {
  assert.equal(H.today({ state: "in", todayHours: 4 }, at(14), at(15)), 5);
  assert.equal(H.today({ state: "break", todayHours: 4 }, at(14), at(15)), 4);
});

test("clocking out keeps the day's hours instead of dropping to zero", () => {
  assert.equal(H.today({ state: "out", todayHours: 7.5 }, at(17), at(20)), 7.5);
});

test("never less than what the widget counted itself", () => {
  assert.equal(H.today({ state: "out", todayHours: 1 }, at(17), at(18), 180), 3);
});

test("a read from before midnight counts only today's part", () => {
  const lateRead = new Date(2026, 11, 2, 23, 50).getTime();
  assert.equal(H.today({ state: "in", todayHours: 9 }, lateRead, at(1)), 1);
  assert.equal(H.today({ state: "out", todayHours: 9 }, lateRead, at(1)), 0);
});

test("a day in progress is never behind: it owes only what's worked, up to the target", () => {
  assert.equal(H.dueToday(8, true, 3), 3);
  assert.equal(H.dueToday(8, true, 9.5), 8);
  assert.equal(H.dueToday(8, false, 0), 0, "not started yet");
  assert.equal(H.dueToday(8, false, 6), 8, "clocked out: the day is done");
});

test("the target for a period: full past workdays, today's share, nothing for days off or the future", () => {
  const days = ["2026-11-30", "2026-12-01", "2026-12-02", "2026-12-03", "2026-12-04", "2026-12-05"];
  const isWorkday = k => !k.endsWith("-05");
  const due = o => H.due(days, { today: "2026-12-03", target: 8, isWorkday, ...o });
  assert.equal(due({ open: true, hoursToday: 2 }), 3 * 8 + 2);
  assert.equal(due({ open: false, hoursToday: 7 }), 4 * 8);
});
