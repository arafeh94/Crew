// Tests for the notes widget's reminders (notes.js). Run: node --test tests/widgets/quick-notes-reminders.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const N = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "quick-notes", "notes.js"));

const now = new Date(2026, 11, 9, 14, 0, 30).getTime();   // Wed 9 Dec 2026, 14:00:30 local
const local = (d, h, m) => new Date(2026, 11, d, h, m).getTime();
const MIN = 60000;

test("reminders: 'remind me in/after N minutes, hours, days' counts from now, to the minute", () => {
  assert.equal(N.parseReminder("remind me after 10 min", now).at, local(9, 14, 11));
  assert.equal(N.parseReminder("Remind me in 2 hours to call", now).at, local(9, 16, 1));
  assert.equal(N.parseReminder("remind in 1.5h", now).at, local(9, 15, 31));
  assert.equal(N.parseReminder("remind me in half an hour", now).at, local(9, 14, 31));
  assert.equal(N.parseReminder("remind me in an hour", now).at, local(9, 15, 1));
  assert.equal(N.parseReminder("remind me in 3 days", now).at, local(12, 14, 1));
});

test("reminders: 'at' a time is today, or tomorrow once it has passed; 'at 3' is the next 3 o'clock", () => {
  assert.equal(N.parseReminder("remind me at 16:30", now).at, local(9, 16, 30));
  assert.equal(N.parseReminder("remind me at 9am", now).at, local(10, 9, 0));
  assert.equal(N.parseReminder("remind me at 3", now).at, local(9, 15, 0));
  assert.equal(N.parseReminder("remind me at 3:15 pm", now).at, local(9, 15, 15));
});

test("reminders: 'tomorrow' is 9:00 tomorrow, or the time given", () => {
  assert.equal(N.parseReminder("remind me tomorrow", now).at, local(10, 9, 0));
  assert.equal(N.parseReminder("remind me tomorrow at 10:30", now).at, local(10, 10, 30));
  assert.equal(N.parseReminder("remind me tomorrow at 2", now).at, local(10, 14, 0));
});

test("reminders: only text that says remind, with a time it can read", () => {
  assert.equal(N.parseReminder("meeting at 3 in 10 minutes", now), null);
  assert.equal(N.parseReminder("remind me about the vendor", now), null);
  assert.equal(N.parseReminder("remind me at 25:00", now), null);
  assert.equal(N.parseReminder("", now), null);
});

test("reminders: labels say today, tomorrow, else the date", () => {
  assert.match(N.reminderLabel(local(9, 16, 30), now), /^Today /);
  assert.match(N.reminderLabel(local(10, 9, 0), now), /^Tomorrow /);
  assert.doesNotMatch(N.reminderLabel(local(14, 9, 0), now), /^(Today|Tomorrow)/);
});

test("reminders: quick picks are in the future; this evening only before 17:00", () => {
  const picks = N.reminderChoices(now);
  assert.deepEqual(picks.map(p => p.label), ["In 10 minutes", "In 1 hour", "This evening", "Tomorrow morning"]);
  assert.ok(picks.every(p => p.at > now));
  assert.equal(picks[0].at, local(9, 14, 11));
  const late = N.reminderChoices(new Date(2026, 11, 9, 18, 0).getTime());
  assert.deepEqual(late.map(p => p.label), ["In 10 minutes", "In 1 hour", "Tomorrow morning"]);
});

test("reminders: a note keeps its reminder time through normalize; a note without one has no field", () => {
  const [a, b] = N.normalize([
    { id: "a", text: "x", createdAt: 1, updatedAt: 1, remindAt: now + 10 * MIN },
    { id: "b", text: "y", createdAt: 1, updatedAt: 1, remindAt: "soon" },
  ]);
  assert.equal(a.remindAt, now + 10 * MIN);
  assert.equal("remindAt" in b, false);
});
