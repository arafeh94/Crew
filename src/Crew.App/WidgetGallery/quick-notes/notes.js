// The quick notes widget's logic, without the page: notes, their order, search, issue keys and times.
// Loaded by index.html (window.NotesLib) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.NotesLib = make();
})(typeof self !== "undefined" ? self : this, function () {
  // Note colours, by the theme variable they use. "" is the plain card.
  const COLORS = ["", "accent", "success", "warning", "info", "review", "critical"];
  const KEY = /\b[A-Z][A-Z0-9_]+-\d+\b/g;

  let seq = 0;
  const newId = now => `${now.toString(36)}${(seq++).toString(36)}${Math.random().toString(36).slice(2, 6)}`;

  function create(now, text = "") {
    return { id: newId(now), text, color: "", pinned: false, created: now, updated: now };
  }

  /** Whatever storage held, as a list of valid notes: junk entries dropped, missing fields filled in. */
  function normalize(stored) {
    if (!Array.isArray(stored)) return [];
    const seen = new Set();
    return stored
      .filter(n => n && typeof n === "object" && typeof n.id === "string" && n.id && !seen.has(n.id) && seen.add(n.id))
      .map(n => ({
        id: n.id,
        text: typeof n.text === "string" ? n.text : "",
        color: COLORS.includes(n.color) ? n.color : "",
        pinned: n.pinned === true,
        created: Number.isFinite(n.created) ? n.created : 0,
        updated: Number.isFinite(n.updated) ? n.updated : (Number.isFinite(n.created) ? n.created : 0),
      }));
  }

  /** Pinned first, then newest first. Editing a note doesn't move it. */
  function sorted(notes) {
    return [...notes].sort((a, b) => (b.pinned - a.pinned) || (b.created - a.created));
  }

  /** Notes whose text holds every word of the query, case ignored. */
  function filter(notes, query) {
    const words = (query || "").toLowerCase().split(/\s+/).filter(Boolean);
    if (!words.length) return notes;
    return notes.filter(n => { const t = n.text.toLowerCase(); return words.every(w => t.includes(w)); });
  }

  /** Jira issue keys in the text, each once, in the order they appear. */
  function issueKeys(text) {
    return [...new Set((text || "").match(KEY) || [])];
  }

  function update(notes, id, changes, now) {
    return notes.map(n => n.id === id ? { ...n, ...changes, updated: now } : n);
  }

  /** Removes a note; keeps what Undo needs. */
  function remove(notes, id) {
    const index = notes.findIndex(n => n.id === id);
    if (index < 0) return { notes, removed: null, index: -1 };
    return { notes: notes.filter(n => n.id !== id), removed: notes[index], index };
  }

  function restore(notes, removed, index) {
    if (!removed || notes.some(n => n.id === removed.id)) return notes;
    const list = [...notes];
    list.splice(Math.max(0, Math.min(index, list.length)), 0, removed);
    return list;
  }

  /** "Just now", "5 min ago", "3 h ago", "Yesterday", then the date. */
  function ago(ts, now) {
    const s = Math.max(0, (now - ts) / 1000);
    if (s < 60) return "Just now";
    if (s < 3600) return `${Math.floor(s / 60)} min ago`;
    const d = new Date(ts), today = new Date(now);
    const days = Math.round((new Date(today.getFullYear(), today.getMonth(), today.getDate())
      - new Date(d.getFullYear(), d.getMonth(), d.getDate())) / 86400000);
    if (days === 0) return `${Math.floor(s / 3600)} h ago`;
    if (days === 1) return "Yesterday";
    return d.toLocaleDateString(undefined, { day: "numeric", month: "short", ...(d.getFullYear() !== today.getFullYear() ? { year: "numeric" } : {}) });
  }

  return { COLORS, create, normalize, sorted, filter, issueKeys, update, remove, restore, ago };
});
