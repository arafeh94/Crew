// Jira Chat's buttons on Crew's own components (crew.buttons): "Jira Chat" on comment notifications in the Inbox,
// and one in every issue's Comments card. A click opens that issue's comments here.
// Used by index.html; tested by tests/widgets/crew-buttons.test.mjs.
(function (root) {
  const ID = "jira-chat";
  const ICON = String.fromCharCode(0xE8BD); // a chat bubble: only if Crew can't draw PATH
  // A Jira-style mark (a diamond of nested chevrons) with a chat bubble tucked under it, in a 16x16 box: tells it
  // apart from Crew's own "write a comment" bubble next to it.
  const PATH = "M3.81,5.6 L2.1,3.9 L0.4,5.6 L0.4,5.6 L0.4,5.6 L2.1,7.3 Z M6.93,5.6 L3.66,2.34 L2.44,3.56 L4.48,5.6 L2.44,7.64 L3.66,8.86 Z M10.8,5.6 L5.6,0.4 L4,2 L7.6,5.6 L4,9.2 L5.6,10.8 Z M12.56,5.4 L13.3,5.4 L13.9,5.48 L14.45,5.71 L14.93,6.07 L15.29,6.55 L15.52,7.1 L15.6,7.7 L15.6,11.5 L15.52,12.1 L15.29,12.65 L14.93,13.13 L14.45,13.49 L13.9,13.72 L13.3,13.8 L7.3,13.8 L6.7,13.72 L6.15,13.49 L5.67,13.13 L5.31,12.65 L5.31,12.65 Z M11.36,6.6 L13.3,6.6 L13.58,6.64 L13.85,6.75 L14.08,6.92 L14.25,7.15 L14.36,7.42 L14.4,7.7 L14.4,11.5 L14.36,11.78 L14.25,12.05 L14.08,12.28 L13.85,12.45 L13.58,12.56 L13.3,12.6 L7.3,12.6 L7.02,12.56 L6.75,12.45 L6.52,12.28 L6.35,12.05 L6.24,11.78 L6.23,11.73 Z M11.4,13.5 L14,13.5 L14.8,16 Z M9.86,8.1 L13.1,8.1 L13.1,9.1 L8.86,9.1 Z M7.5,10.46 L7.86,10.1 L11.4,10.1 L11.4,11.1 L7.5,11.1 Z";

  // The list to pass to crew.buttons.
  function chatButtons() {
    return [
      { id: ID, place: "inbox", kinds: ["comment"], icon: ICON, path: PATH, label: "Jira Chat" },
      { id: ID, place: "comments", icon: ICON, path: PATH, label: "Open in Jira Chat" },
    ];
  }

  // The issue key a button event asks to open, or null when the event isn't one of ours.
  function chatKey(event) {
    if (!event || event.id !== ID) return null;
    const p = event.payload || {};
    return (p.issue && p.issue.key) || (p.notification && p.notification.issueKey) || null;
  }

  // Who an Inbox notification is from, among people ({id, name}): its title starts with their name ("Layla Hammoud
  // replied on INSTRUCT-1126"). The longest name wins, so "Mohamad Hammoud" beats "Mohamad". Null from a Comments
  // card, or when nobody in the list matches.
  function chatPerson(event, people) {
    const title = ((event && event.payload && event.payload.notification && event.payload.notification.title) || "").toLowerCase();
    if (!title) return null;
    let best = null;
    for (const p of people || []) {
      const name = ((p && p.name) || "").trim().toLowerCase();
      if (name && title.startsWith(name) && /^(\s|$)/.test(title.slice(name.length)) && (!best || name.length > best.name.trim().length)) best = p;
    }
    return best;
  }
  if (typeof module !== "undefined" && module.exports) module.exports = { chatButtons, chatKey, chatPerson };
  else Object.assign(root, { chatButtons, chatKey, chatPerson });
})(typeof window !== "undefined" ? window : globalThis);
