// Run: node --test tests/widgets/crew-buttons.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";

const require = createRequire(import.meta.url);
const { chatButtons, chatKey, chatPerson } = require("../../src/Crew.App/WidgetGallery/jira-chat/crew-buttons.js");

test("asks for Jira Chat on comment notifications and in Comments cards", () => {
  const list = chatButtons();
  const inbox = list.find(b => b.place === "inbox");
  assert.equal(inbox.label, "Jira Chat");
  assert.deepEqual(inbox.kinds, ["comment"]);
  assert.ok(list.some(b => b.place === "comments"));
  for (const b of list) {
    assert.equal(b.icon.length, 1);
    assert.match(b.path, /^[MLZ0-9., -]+$/); // Crew takes plain SVG path data
    assert.ok(b.path.length <= 4000);
  }
});

test("a click opens the issue it came from", () => {
  const id = chatButtons()[0].id;
  assert.equal(chatKey({ id, place: "comments", payload: { issue: { key: "AB-1" }, view: "tab" } }), "AB-1");
  assert.equal(chatKey({ id, place: "inbox", payload: { notification: { issueKey: "AB-2" }, issue: { key: "AB-2" } } }), "AB-2");
  assert.equal(chatKey({ id, place: "inbox", payload: { notification: { issueKey: "AB-3" }, issue: null } }), "AB-3");
});

test("ignores other buttons and notifications without an issue", () => {
  assert.equal(chatKey({ id: "other", payload: { issue: { key: "AB-1" } } }), null);
  assert.equal(chatKey({ id: chatButtons()[0].id, payload: { notification: { issueKey: null }, issue: null } }), null);
  assert.equal(chatKey(null), null);
});

test("a notification picks the person it's from, the longest name first", () => {
  const people = [{ id: "a", name: "Mohamad" }, { id: "b", name: "Mohamad Hammoud" }, { id: "c", name: "Layla Hammoud" }];
  const from = title => chatPerson({ id: "jira-chat", place: "inbox", payload: { notification: { title, issueKey: "X-1" } } }, people)?.id ?? null;
  assert.equal(from("Layla Hammoud replied on INSTRUCT-1126"), "c");
  assert.equal(from("Mohamad Hammoud replied on X-1"), "b");
  assert.equal(from("Mohamad replied on X-1"), "a");
  assert.equal(from("Mohamadx replied on X-1"), null);
  assert.equal(from("Someone else replied on X-1"), null);
  assert.equal(chatPerson({ id: "jira-chat", place: "comments", payload: { issue: { key: "X-1" } } }, people), null);
});
