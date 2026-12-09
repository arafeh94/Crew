// The notes widget's logic, without the page or storage: the note model, migration, order, search, issue keys,
// times, file badges, #task / @teammate tags and reminders.
// Loaded by index.html (window.NotesLib) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.NotesLib = make();
})(typeof self !== "undefined" ? self : this, function () {
  // Note colours: card background, border, dot. Fixed per note, like the prototype.
  const COLORS = {
    grey:   { bg: "#212121", bd: "#2E2E2E", dot: "#8A8A8A" },
    orange: { bg: "#2E1C12", bd: "#4F2A14", dot: "#FB8A3C" },
    amber:  { bg: "#2C2414", bd: "#4A3B17", dot: "#F5B942" },
    rose:   { bg: "#2D1A20", bd: "#4A2530", dot: "#F47A9B" },
    violet: { bg: "#231E35", bd: "#3A3158", dot: "#A78BFA" },
    teal:   { bg: "#132828", bd: "#1F4545", dot: "#5EEAD4" },
  };
  const COLOR_NAMES = Object.keys(COLORS);
  // The first widget's colours (theme variable names) → the closest new colour.
  const LEGACY_COLORS = { "": "grey", accent: "orange", warning: "amber", critical: "rose", review: "violet", info: "teal", success: "teal" };
  const ISSUE_RE = /\b([A-Z][A-Z0-9]+-\d+)\b/g;
  const EXT_COL = { PDF: "#B91C1C", XLSX: "#15803D", XLS: "#15803D", CSV: "#15803D", DOCX: "#1D4ED8", DOC: "#1D4ED8", ZIP: "#6D28D9", CSS: "#0E7490", JSON: "#A16207", TXT: "#525252" };
  const MAX_FILE = 10 * 1024 * 1024;

  let seq = 0;
  const uid = () => `${Date.now().toString(36)}${(seq++).toString(36)}${Math.random().toString(36).slice(2, 6)}`;

  function create(now) {
    return { id: uid(), text: "", color: "grey", pinned: false, createdAt: now, updatedAt: now, items: [], files: [] };
  }

  const str = v => typeof v === "string" ? v : "";
  const num = (v, d) => Number.isFinite(v) ? v : d;

  function item(i) {
    return i && typeof i === "object" && typeof i.id === "string" && i.id ? { id: i.id, text: str(i.text), done: i.done === true } : null;
  }
  function fileRef(f) {
    if (!f || typeof f !== "object" || typeof f.id !== "string" || !f.id || typeof f.storageKey !== "string" || !f.storageKey) return null;
    const type = str(f.type);
    return { id: f.id, name: str(f.name) || "file", size: Math.max(0, num(f.size, 0)), type, isImage: f.isImage === true || type.startsWith("image/"), storageKey: f.storageKey };
  }
  const uniq = list => { const seen = new Set(); return list.filter(x => x && !seen.has(x.id) && seen.add(x.id)); };

  /** Whatever `notes.v1` held, as valid notes: junk dropped, duplicates dropped, missing fields filled in. */
  function normalize(stored) {
    if (!Array.isArray(stored)) return [];
    return uniq(stored.filter(n => n && typeof n === "object" && typeof n.id === "string" && n.id)).map(n => {
      const createdAt = num(n.createdAt, 0);
      return {
        id: n.id,
        text: str(n.text),
        color: COLOR_NAMES.includes(n.color) ? n.color : "grey",
        pinned: n.pinned === true,
        createdAt,
        updatedAt: num(n.updatedAt, createdAt),
        items: uniq((Array.isArray(n.items) ? n.items : []).map(item)),
        files: uniq((Array.isArray(n.files) ? n.files : []).map(fileRef)),
        // When Crew notifies about the note (ms); only on notes that have a reminder.
        ...(Number.isFinite(n.remindAt) && n.remindAt > 0 ? { remindAt: n.remindAt } : {}),
      };
    });
  }

  /** The first widget's notes ({id, text, color, pinned, created, updated}) in the new shape. */
  function migrateLegacy(stored) {
    if (!Array.isArray(stored)) return [];
    return normalize(stored.filter(n => n && typeof n === "object").map(n => ({
      id: n.id, text: n.text, pinned: n.pinned,
      color: LEGACY_COLORS[typeof n.color === "string" ? n.color : ""] || "grey",
      createdAt: num(n.created, 0), updatedAt: num(n.updated, num(n.created, 0)),
      items: [], files: [],
    })));
  }

  function normalizePrefs(p) {
    const o = p && typeof p === "object" ? p : {};
    return { view: o.view === "list" ? "list" : "grid", ...(typeof o.selectedId === "string" && o.selectedId ? { selectedId: o.selectedId } : {}), schemaVersion: 1 };
  }

  /** Pinned first, then last changed first. */
  function sorted(notes) {
    return [...notes].sort((a, b) => (b.pinned - a.pinned) || (b.updatedAt - a.updatedAt));
  }

  /** Notes whose text, checklist items or file names hold the query, case ignored. */
  function filter(notes, query) {
    const q = (query || "").trim().toLowerCase();
    if (!q) return notes;
    return notes.filter(n => [n.text, ...n.items.map(i => i.text), ...n.files.map(f => f.name)].join("\n").toLowerCase().includes(q));
  }

  /** Issue keys in the text and the checklist, each once, in order. */
  function issues(n) {
    return [...new Set((n.text + " " + n.items.map(i => i.text).join(" ")).match(ISSUE_RE) || [])];
  }

  /** Nothing written, no item with text, no file. */
  const isEmpty = n => !n.text.trim() && !n.items.some(i => i.text.trim()) && !n.files.length;

  /** The list row's title: the first line, else the first item, else the first file, else "Empty note". */
  function title(n) {
    return n.text.split("\n")[0].trim() || n.items.find(i => i.text.trim())?.text || n.files[0]?.name || "Empty note";
  }

  /** The list row's second line: "3 min ago · 2/4 done · 1 file". */
  function subline(n, now) {
    const done = n.items.filter(i => i.done).length;
    return [ago(n.updatedAt, now), n.items.length ? `${done}/${n.items.length} done` : "",
      n.files.length ? `${n.files.length} file${n.files.length > 1 ? "s" : ""}` : ""].filter(Boolean).join(" · ");
  }

  /** "Just now" (under 45 s), "N min ago", "N h ago", "Yesterday", then the date. */
  function ago(ts, now) {
    const s = (now - ts) / 1000;
    if (s < 45) return "Just now";
    if (s < 3600) return Math.round(s / 60) + " min ago";
    if (s < 86400) return Math.round(s / 3600) + " h ago";
    if (s < 172800) return "Yesterday";
    return new Date(ts).toLocaleDateString();
  }

  const fmtSize = b => b < 1024 ? b + " B" : b < 1048576 ? (b / 1024).toFixed(1) + " KB" : (b / 1048576).toFixed(1) + " MB";
  const ext = name => (name.includes(".") ? name.split(".").pop() : "").slice(0, 4).toUpperCase();
  const extColor = name => EXT_COL[ext(name)] || "#525252";

  /** Removes a note; keeps what Undo needs. */
  function remove(notes, id) {
    const index = notes.findIndex(n => n.id === id);
    if (index < 0) return { notes, removed: null, index: -1 };
    return { notes: notes.filter(n => n.id !== id), removed: notes[index], index };
  }

  /** Puts a removed note back where it was (or at the end), once. */
  function restore(notes, removed, index) {
    if (!removed || notes.some(n => n.id === removed.id)) return notes;
    const list = [...notes];
    list.splice(Math.max(0, Math.min(index, list.length)), 0, removed);
    return list;
  }

  /** Every attachment storage key the notes use. */
  const fileKeys = notes => new Set(notes.flatMap(n => n.files.map(f => f.storageKey)));

  // ---- Tags: @teammate and #task. They live only in the note's text; nobody is told.

  /** Letters and digits, lower case, accents dropped: Crew's own handle rule (Handles.Normalize). */
  function normalizeName(s) {
    return (s || "").normalize("NFD").replace(/[̀-ͯ]/g, "").toLowerCase().replace(/[^\p{L}\p{N}]/gu, "");
  }

  /**
   * Handle → member, the way Crew tags people in comments: the first name when no one else on the team shares it,
   * else the full name; a clash left over gets a number ("sam", "samastor", "samastor2").
   */
  function handles(team) {
    const list = (Array.isArray(team) ? team : []).filter(m => m && typeof m.name === "string" && m.name.trim());
    const first = m => normalizeName(m.name.trim().split(/[\s._\-]+/)[0]);
    const count = new Map();
    for (const m of list) count.set(first(m), (count.get(first(m)) || 0) + 1);
    const out = new Map();
    for (const m of list) {
      const base = count.get(first(m)) === 1 && first(m) ? first(m) : normalizeName(m.name);
      if (!base) continue;
      let h = base;
      for (let n = 2; out.has(h); n++) h = base + n;
      out.set(h, m);
    }
    return out;
  }

  const MENTION_RE = /(^|[^\p{L}\p{N}_@])@([\p{L}\p{N}]+)/gu;

  /** Teammates tagged in the text, each once, in the order they appear: [{handle, member}]. */
  function mentions(text, byHandle) {
    const found = new Map();
    for (const m of (text || "").matchAll(MENTION_RE)) {
      const h = m[2].toLowerCase();
      if (!found.has(h) && byHandle.has(h)) found.set(h, byHandle.get(h));
    }
    return [...found].map(([handle, member]) => ({ handle, member }));
  }

  /**
   * Splits text into plain runs, issue keys and teammate tags, for drawing chips:
   * [{text}, {issue: "PROJ-1"}, {person: "sam", member}, …]. Unknown @words stay plain text.
   */
  function tokens(text, byHandle) {
    const out = [];
    const re = new RegExp(`${ISSUE_RE.source}|${MENTION_RE.source}`, "gu");
    let last = 0;
    for (const m of (text || "").matchAll(re)) {
      if (m[1]) { push(m.index, m[1].length, { issue: m[1] }); continue; }
      const h = m[3].toLowerCase();
      if (!byHandle || !byHandle.has(h)) continue;
      push(m.index + m[2].length, m[3].length + 1, { person: h, member: byHandle.get(h) });
    }
    if (last < (text || "").length) out.push({ text: text.slice(last) });
    return out;
    function push(at, len, tok) {
      if (at > last) out.push({ text: text.slice(last, at) });
      out.push(tok);
      last = at + len;
    }
  }

  /**
   * The tag being typed just before the caret: "@sa" → {kind: "person", query: "sa", start}, "#login" → {kind: "task", …}.
   * Only at the start of a word, so emails and "C#" don't open a list. Null when there is none.
   */
  function trigger(text, caret) {
    const before = (text || "").slice(0, caret);
    const m = before.match(/(^|[\s(\[,;])([@#])([^\s@#]{0,40})$/u);
    if (!m) return null;
    return { kind: m[2] === "@" ? "person" : "task", query: m[3], start: before.length - m[3].length - 1 };
  }

  /** Teammates for "@query": handle or any word of the name starting with it, then names containing it. At most `limit`. */
  function matchPeople(byHandle, query, limit = 6) {
    const q = normalizeName(query);
    const scored = [];
    for (const [handle, member] of byHandle) {
      const words = member.name.split(/[\s._\-]+/).map(normalizeName);
      const score = !q ? 1 : handle.startsWith(q) ? 0 : words.some(w => w.startsWith(q)) ? 1 : normalizeName(member.name).includes(q) ? 2 : -1;
      if (score >= 0) scored.push({ score, handle, member });
    }
    return scored.sort((a, b) => a.score - b.score || a.member.name.localeCompare(b.member.name))
      .slice(0, limit).map(({ handle, member }) => ({ handle, member }));
  }

  /**
   * Tasks for "#query" from the ones Crew already knows ([{key, summary}]): key starting with it first, then summaries
   * holding every word. Each key once, at most `limit`.
   */
  function matchTasks(tasks, query, limit = 6) {
    const q = (query || "").trim().toLowerCase();
    const words = q.split(/\s+/).filter(Boolean);
    const seen = new Set(), keyHits = [], textHits = [];
    for (const t of Array.isArray(tasks) ? tasks : []) {
      if (!t || typeof t.key !== "string" || seen.has(t.key)) continue;
      seen.add(t.key);
      const key = t.key.toLowerCase(), summary = (t.summary || "").toLowerCase();
      if (!q || key.startsWith(q)) keyHits.push(t);
      else if (words.every(w => summary.includes(w) || key.includes(w))) textHits.push(t);
    }
    return [...keyHits, ...textHits].slice(0, limit);
  }

  /** Puts `value` in place of the tag being typed, with one space after it. Returns the new text and caret. */
  function insertTag(text, tag, caret, value) {
    const after = text.slice(caret);
    const glue = /^\s/.test(after) ? "" : " ";
    return { text: text.slice(0, tag.start) + value + glue + after, caret: tag.start + value.length + 1 };
  }

  // ---- Reminders: Crew notifies about a note at its remindAt (crew.reminders), also while the widget sleeps.

  const MIN = 60000, HOUR = 60 * MIN, DAY = 24 * HOUR;
  const UNITS = { m: MIN, min: MIN, mins: MIN, minute: MIN, minutes: MIN, h: HOUR, hr: HOUR, hrs: HOUR, hour: HOUR, hours: HOUR, d: DAY, day: DAY, days: DAY };
  const toMinute = ms => Math.round(ms / MIN) * MIN;

  /** "at 3", "at 3:30pm", "at 15:00" on the day of `base`: [hour, minute] choices, or null when it isn't a time. */
  function clockOf(m) {
    let h = Number(m[1]);
    const min = Number(m[2] || 0), ap = (m[3] || "").toLowerCase();
    if (min > 59 || h > 23 || (ap && (h < 1 || h > 12))) return null;
    if (ap) return [[(h % 12) + (ap === "pm" ? 12 : 0), min]];
    return h >= 1 && h <= 11 ? [[h, min], [h + 12, min]] : [[h, min]];   // "at 3": 3:00 or 15:00, whichever comes first
  }
  function at(base, hour, minute) { const d = new Date(base); d.setHours(hour, minute, 0, 0); return d.getTime(); }

  /**
   * A reminder the text asks for, when it says "remind": "remind me in 10 min", "after 2 hours", "in half an hour",
   * "at 3pm", "tomorrow", "tomorrow at 9:30". Returns {at, phrase} (at in ms, to the minute) or null.
   */
  function parseReminder(text, now) {
    const t = text || "";
    if (!/\bremind/i.test(t)) return null;
    const rel = t.match(/\b(?:in|after)\s+(half\s+an?|an?|one|\d+(?:\.\d+)?)\s*(minutes?|mins?|m|hours?|hrs?|h|days?|d)\b/i);
    if (rel) {
      const q = rel[1].toLowerCase();
      const amount = q.startsWith("half") ? 0.5 : /^(an?|one)$/.test(q) ? 1 : parseFloat(q);
      if (amount > 0) return { at: toMinute(now + amount * UNITS[rel[2].toLowerCase()]), phrase: rel[0] };
    }
    const clock = t.match(/\bat\s+(\d{1,2})(?::(\d{2}))?\s*(am|pm)?\b/i);
    const choices = clock && clockOf(clock);
    if (/\btomorrow\b/i.test(t)) {
      const day = now + DAY;
      return { at: choices ? at(day, ...choices[choices.length > 1 && choices[0][0] < 7 ? 1 : 0]) : at(day, 9, 0), phrase: "tomorrow" };
    }
    if (choices) {
      for (const offset of [0, DAY]) for (const [h, m] of choices) { const when = at(now + offset, h, m); if (when > now) return { at: when, phrase: clock[0] }; }
    }
    return null;
  }

  /** "Today 14:30", "Tomorrow 09:00", else "Mon, 15 Dec 09:00". */
  function reminderLabel(when, now) {
    const d = new Date(when);
    const time = d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
    const days = Math.round((at(when, 0, 0) - at(now, 0, 0)) / DAY);
    if (days === 0) return `Today ${time}`;
    if (days === 1) return `Tomorrow ${time}`;
    return `${d.toLocaleDateString([], { weekday: "short", day: "numeric", month: "short" })} ${time}`;
  }

  /** The quick picks: in 10 minutes, in an hour, this evening at 18:00 (before 17:00), tomorrow at 9:00. */
  function reminderChoices(now) {
    const list = [{ label: "In 10 minutes", at: toMinute(now + 10 * MIN) }, { label: "In 1 hour", at: toMinute(now + HOUR) }];
    if (new Date(now).getHours() < 17) list.push({ label: "This evening", at: at(now, 18, 0) });
    list.push({ label: "Tomorrow morning", at: at(now + DAY, 9, 0) });
    return list;
  }

  return {
    COLORS, COLOR_NAMES, ISSUE_RE, MAX_FILE, uid, create, normalize, migrateLegacy, normalizePrefs, sorted, filter,
    issues, isEmpty, title, subline, ago, fmtSize, ext, extColor, remove, restore, fileKeys,
    normalizeName, handles, mentions, tokens, trigger, matchPeople, matchTasks, insertTag,
    parseReminder, reminderLabel, reminderChoices,
  };
});
