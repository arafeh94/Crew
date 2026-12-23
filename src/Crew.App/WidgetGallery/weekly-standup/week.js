// Weekly Standup's logic without the page: the meeting week, the Jira questions, what an answer means for a slide,
// the one AI call, and checks on slides read back from Jira. Loaded by index.html (window.StandupWeek) and by the
// node tests (module.exports). Times are milliseconds since 1970; days are local.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.StandupWeek = make();
})(typeof self !== "undefined" ? self : this, function () {
  const DAY = 864e5;
  const pad = n => String(n).padStart(2, "0");
  const ymd = d => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;

  // ---------------------------------------------------------------- the meeting week

  /**
   * The meeting this standup is for, and the week it covers. day: 0 (Sunday) to 6; time: "HH:MM". The meeting is the
   * next one at or after now, except that a meeting that started less than `grace` ago is still this one (people
   * open the deck during it). The week runs from the meeting before it to now.
   */
  function meeting(now, day = 1, time = "10:00", grace = 3 * 3.6e6) {
    const [h, m] = (/^(\d{1,2}):(\d{2})$/.exec(time) || [0, 10, 0]).slice(1).map(Number);
    const d = new Date(now);
    d.setHours(h, m, 0, 0);
    d.setDate(d.getDate() + ((day - d.getDay() + 7) % 7));
    if (d.getTime() + grace < now) d.setDate(d.getDate() + 7);
    const from = new Date(d); from.setDate(from.getDate() - 7);
    const prev = new Date(from); prev.setDate(prev.getDate() - 7);
    return { at: d.getTime(), from: from.getTime(), prevFrom: prev.getTime(), key: ymd(d) };
  }

  const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
  const DAYS = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
  /** "15 – 22 Dec", or "29 Dec – 5 Jan" across months. */
  function range(from, to) {
    const a = new Date(from), b = new Date(to);
    return a.getMonth() === b.getMonth()
      ? `${a.getDate()} – ${b.getDate()} ${MONTHS[b.getMonth()]}`
      : `${a.getDate()} ${MONTHS[a.getMonth()]} – ${b.getDate()} ${MONTHS[b.getMonth()]}`;
  }
  /** "Mon 22 Dec", with the year when asked. */
  const dayLabel = (t, year) => { const d = new Date(t); return `${DAYS[d.getDay()]} ${d.getDate()} ${MONTHS[d.getMonth()]}${year ? " " + d.getFullYear() : ""}`; };
  /** "29 Dec" from "2026-12-29"; "Today" for today. */
  function shortDate(iso, now) {
    const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(iso || "");
    if (!m) return "";
    const d = new Date(+m[1], +m[2] - 1, +m[3]);
    if (now && ymd(new Date(now)) === iso) return "Today";
    return `${d.getDate()} ${MONTHS[d.getMonth()]}`;
  }
  /** "10:42", "Sat 18:40" or "12 Dec" for a last edit; "now" within a minute. */
  function ago(t, now) {
    if (!t) return "—";
    if (now - t < 6e4) return "now";
    const d = new Date(t), n = new Date(now);
    const hm = `${pad(d.getHours())}:${pad(d.getMinutes())}`;
    if (ymd(d) === ymd(n)) return hm;
    if (now - t < 6 * DAY) return `${DAYS[d.getDay()]} ${hm}`;
    return `${d.getDate()} ${MONTHS[d.getMonth()]}`;
  }

  // ---------------------------------------------------------------- Jira questions

  /** A JQL date: "2026/12/15 10:00". */
  const jqlDate = t => { const d = new Date(t); return `"${d.getFullYear()}/${pad(d.getMonth() + 1)}/${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}"`; };
  const quote = s => `"${String(s).replace(/["\\]/g, "\\$&")}"`;

  /** The JQL for one person's week. who: an account id. */
  function queries(who, w, now) {
    const me = quote(who);
    return {
      delivered: `assignee = ${me} AND statusCategory = Done AND statusCategoryChangedDate >= ${jqlDate(w.from)} AND statusCategoryChangedDate <= ${jqlDate(now)} ORDER BY statusCategoryChangedDate DESC`,
      lastWeek: `assignee = ${me} AND statusCategory = Done AND statusCategoryChangedDate >= ${jqlDate(w.prevFrom)} AND statusCategoryChangedDate < ${jqlDate(w.from)}`,
      open: `assignee = ${me} AND statusCategory != Done ORDER BY Rank ASC`,
      sprint: `assignee = ${me} AND statusCategory = "To Do" AND sprint in openSprints() ORDER BY Rank ASC`,
      todo: `assignee = ${me} AND statusCategory = "To Do" ORDER BY priority DESC, updated DESC`,
      bugs: `reporter = ${me} AND issuetype = Bug AND created >= ${jqlDate(w.from)}`,
      touched: `issuekey in updatedBy(${me}, ${jqlDate(w.from)}) AND (assignee != ${me} OR assignee is EMPTY) ORDER BY updated DESC`,
    };
  }

  /** The fields each search asks for (summary, status, type, priority, links, parent and the Flagged field). */
  const fields = flagged => ["summary", "status", "issuetype", "priority", "issuelinks", "parent", flagged].filter(Boolean).join(",");

  /** Which status and priority names mean what, from Jira's own lists. */
  function meta(statuses, priorities, allFields) {
    const names = a => (Array.isArray(a) ? a : []).map(x => x && x.name).filter(n => typeof n === "string");
    const flag = (Array.isArray(allFields) ? allFields : []).find(f => f && /^flagged$/i.test(f.name || ""));
    return {
      blocked: [...new Set(names(statuses).filter(n => /block|on hold|waiting|impeded/i.test(n)))],
      critical: [...new Set(names(priorities).filter(n => /highest|critical|blocker|urgent|^p0$|^p1$/i.test(n)))],
      flagged: flag ? flag.id : null,
    };
  }

  const REVIEW = /review|\bqa\b|test|verif|uat|ready for|merge|deploy/i;

  /** One issue as the widget keeps it. */
  function brief(i, m) {
    const f = (i && i.fields) || {};
    const links = Array.isArray(f.issuelinks) ? f.issuelinks : [];
    const by = links.filter(l => l && l.inwardIssue && /block/i.test((l.type && l.type.inward) || "")
      && ((l.inwardIssue.fields && l.inwardIssue.fields.status && l.inwardIssue.fields.status.statusCategory && l.inwardIssue.fields.status.statusCategory.key) !== "done"))
      .map(l => l.inwardIssue.key);
    const status = (f.status && f.status.name) || "";
    const cat = (f.status && f.status.statusCategory && f.status.statusCategory.key) || "";
    const flagged = !!(m && m.flagged && Array.isArray(f[m.flagged]) && f[m.flagged].length);
    return {
      key: i.key, summary: (f.summary || "").trim(), status, cat,
      type: (f.issuetype && f.issuetype.name) || "", priority: (f.priority && f.priority.name) || "",
      parent: f.parent ? { key: f.parent.key, summary: ((f.parent.fields && f.parent.fields.summary) || "").trim() } : null,
      blockedBy: by, flagged,
      blocked: flagged || by.length > 0 || !!(m && m.blocked.includes(status)),
    };
  }

  /**
   * One person's week from Jira's answers ({delivered, lastWeek, open, sprint, bugs, touched}: lists of Jira issues):
   * the four numbers and the candidates, grouped as the slide's cards. In review counts as delivered work.
   */
  function week(answers, m) {
    const list = k => (Array.isArray(answers[k]) ? answers[k] : []).map(i => brief(i, m));
    const delivered = list("delivered"), open = list("open"), sprint = list("sprint"), touched = list("touched");
    const progress = open.filter(i => i.cat === "indeterminate");
    const review = progress.filter(i => REVIEW.test(i.status));
    const working = progress.filter(i => !REVIEW.test(i.status) && !i.blocked);
    const seen = new Set();
    const take = arr => arr.filter(i => !seen.has(i.key) && seen.add(i.key));
    const blocked = take(open.filter(i => i.blocked));
    const done = take([...delivered, ...review]);
    const next = take([...working, ...sprint]).slice(0, 8);
    const also = take(touched).slice(0, 6);
    const critical = open.filter(i => /bug/i.test(i.type) && m.critical.includes(i.priority)).length;
    return {
      tiles: {
        delivered: delivered.length,
        lastWeek: Array.isArray(answers.lastWeek) ? answers.lastWeek.length : null,
        inProgress: progress.length,
        bugs: Array.isArray(answers.bugs) ? answers.bugs.length : 0,
        critical,
      },
      groups: { done, next, block: blocked, also },
    };
  }

  // ---------------------------------------------------------------- the slide

  const SECTIONS = ["done", "next", "block"];
  const MAX_ITEMS = 12, MAX_TEXT = 240;
  const KEY = /^[A-Z][A-Z0-9_]*-\d+$|^\d+$/;
  const DATE = /^\d{4}-\d{2}-\d{2}$/;
  const str = (v, n) => (typeof v === "string" ? v.slice(0, n) : "");
  const person = p => p && typeof p.accountId === "string" && p.accountId ? { accountId: p.accountId.slice(0, 128), name: str(p.name, 80) || "Someone" } : null;

  /** One bullet, cleaned. */
  function item(v) {
    if (!v || typeof v !== "object") return null;
    const text = str(v.text, MAX_TEXT).replace(/\s+/g, " ").trim();
    if (!text) return null;
    const out = { text, keys: (Array.isArray(v.keys) ? v.keys : []).filter(k => typeof k === "string" && KEY.test(k)).slice(0, 8) };
    if (Array.isArray(v.needs)) out.needs = v.needs.map(person).filter(Boolean).slice(0, 6);
    if (v.owner) { const o = person(v.owner); if (o) out.owner = o; }
    if (DATE.test(v.by || "")) out.by = v.by;
    return out;
  }

  /** A slide read back from Jira (or made here), with anything wrong dropped. */
  function clean(v) {
    v = v && typeof v === "object" ? v : {};
    const s = {
      v: 1,
      accountId: str(v.accountId, 128), name: str(v.name, 80), role: str(v.role, 40),
      status: v.status === "At risk" || v.status === "On track" ? v.status : null,
      ready: v.ready === true,
      editedAt: Number.isFinite(v.editedAt) ? v.editedAt : 0,
      editingAt: Number.isFinite(v.editingAt) ? v.editingAt : 0,
      tiles: {},
      off: (Array.isArray(v.off) ? v.off : []).filter(k => typeof k === "string" && KEY.test(k)).slice(0, 60),
    };
    for (const k of ["delivered", "lastWeek", "inProgress", "bugs", "critical"]) {
      const n = v.tiles && v.tiles[k];
      s.tiles[k] = Number.isFinite(n) && n >= 0 ? Math.min(999, Math.round(n)) : (k === "lastWeek" ? null : 0);
    }
    for (const k of SECTIONS) s[k] = (Array.isArray(v[k]) ? v[k] : []).map(item).filter(Boolean).slice(0, MAX_ITEMS);
    return s;
  }

  /** The status a slide shows: the person's choice, else At risk when something blocks them or a critical bug is open. */
  const status = s => s.status || (s.block.length || s.tiles.critical > 0 ? "At risk" : "On track");

  /** A slide straight from Jira, no AI: one bullet per issue, the title as it is. */
  function draft(who, wk) {
    const g = wk.groups;
    const one = i => ({ text: i.summary || i.key, keys: [i.key] });
    return clean({
      accountId: who.accountId, name: who.name, role: who.role || "Dev",
      tiles: wk.tiles,
      done: g.done.slice(0, 6).map(one),
      next: g.next.slice(0, 5).map(one),
      block: g.block.slice(0, 4).map(i => ({ ...one(i), owner: { accountId: who.accountId, name: who.name } })),
    });
  }

  /** Ticking or unticking a candidate: its own bullet comes or goes; a bullet keeps its other keys. */
  function tick(slide, section, issue, on) {
    const s = clean(slide);
    if (on) {
      s.off = s.off.filter(k => k !== issue.key);
      if (!SECTIONS.some(sec => s[sec].some(b => b.keys.includes(issue.key))))
        s[section].push({ text: issue.summary || issue.key, keys: [issue.key] });
    } else {
      if (!s.off.includes(issue.key)) s.off.push(issue.key);
      for (const sec of SECTIONS)
        s[sec] = s[sec].map(b => b.keys.includes(issue.key) ? (b.keys.length > 1 ? { ...b, keys: b.keys.filter(k => k !== issue.key) } : null) : b).filter(Boolean);
    }
    return s;
  }

  /** Whether a candidate is on the slide (some bullet carries its key). */
  const onSlide = (slide, key) => SECTIONS.some(sec => slide[sec].some(b => b.keys.includes(key)));

  /** Moves bullet `from` (section, index) to `to` (section, index), within a card or to another one. */
  function move(slide, from, to) {
    const s = clean(slide);
    const [b] = s[from.section].splice(from.index, 1);
    if (!b) return s;
    const at = Math.max(0, Math.min(to.index, s[to.section].length));
    s[to.section].splice(at, 0, b);
    return s;
  }

  // ---------------------------------------------------------------- the AI call

  const SCHEMA = (() => {
    const bullets = {
      type: "array", maxItems: 5,
      items: { type: "object", properties: { text: { type: "string" }, keys: { type: "array", items: { type: "string" } } }, required: ["text", "keys"] },
    };
    return { type: "object", properties: { done: bullets, next: bullets, block: bullets }, required: ["done", "next", "block"] };
  })();

  /** The prompt: the issues' keys, types, statuses and titles only, nothing else from Jira. */
  function prompt(who, wk, w) {
    const line = i => `${i.key} | ${i.type} | ${i.status} | ${i.summary}${i.parent ? ` | under ${i.parent.key} ${i.parent.summary}` : ""}${i.blockedBy.length ? ` | blocked by ${i.blockedBy.join(", ")}` : ""}`;
    const part = (name, arr) => `${name}:\n${arr.length ? arr.map(line).join("\n") : "(none)"}`;
    const g = wk.groups;
    return [
      `Write ${who.name}'s weekly standup slide (${who.role || "Dev"}) for ${range(w.from, w.at)} from their Jira issues.`,
      "Return JSON {done, next, block}: lists of {text, keys}.",
      "- text: one short plain line (at most 80 characters) saying what the work is or did, in the issue's own words where they're clear; no key in the text.",
      "- Merge issues under the same parent or about the same feature into one bullet that lists all their keys.",
      "- At most 5 bullets per list. Use only the keys given. 'In review' or similar statuses count as done.",
      "- block: only issues from the Blocked list; say what it waits on.",
      part("Done", g.done), part("Next", g.next), part("Blocked", g.block),
    ].join("\n");
  }

  /** The AI's answer as slide bullets: only known keys, each issue once; null when it gave nothing usable. */
  function readAi(json, wk) {
    if (!json || typeof json !== "object") return null;
    const known = new Set([...wk.groups.done, ...wk.groups.next, ...wk.groups.block].map(i => i.key));
    const used = new Set();
    const out = {};
    for (const sec of SECTIONS) {
      out[sec] = (Array.isArray(json[sec]) ? json[sec] : []).map(b => {
        const it = item({ text: b && b.text, keys: (b && Array.isArray(b.keys) ? b.keys : []).filter(k => known.has(k) && !used.has(k)) });
        if (!it) return null;
        it.keys.forEach(k => used.add(k));
        return it;
      }).filter(Boolean).slice(0, 5);
    }
    return out.done.length + out.next.length + out.block.length ? out : null;
  }

  // ---------------------------------------------------------------- where it lives on Jira

  const safe = id => String(id).replace(/[^A-Za-z0-9._-]/g, "_");
  const keys = {
    slide: (weekKey, accountId) => `standup.${weekKey}.${safe(accountId)}`,
    index: weekKey => `standup.${weekKey}.idx`,
    team: "standup.team",
  };

  /** The week's index entry for one slide: what others poll for. */
  const entry = s => ({ rev: s.editedAt, ready: s.ready, editingAt: s.editingAt });

  /** Which slides changed between two index reads (their account ids). */
  function changed(before, after) {
    const out = [];
    for (const [id, e] of Object.entries(after || {}))
      if (!before || !before[id] || before[id].rev !== (e && e.rev)) out.push(id);
    return out;
  }

  /** Editing now: a save from them within the last 40 seconds. */
  const editingNow = (s, now) => !!s && now - (s.editingAt || 0) < 4e4;

  /** The team's shared settings, cleaned. */
  function team(v) {
    v = v && typeof v === "object" ? v : {};
    const ids = a => (Array.isArray(a) ? a : []).filter(x => typeof x === "string" && x.length < 129).slice(0, 80);
    const roles = {};
    if (v.roles && typeof v.roles === "object") for (const [k, r] of Object.entries(v.roles)) if (typeof r === "string" && k.length < 129) roles[k] = r.slice(0, 40);
    return {
      order: ids(v.order), qa: ids(v.qa), roles,
      day: Number.isInteger(v.day) && v.day >= 0 && v.day <= 6 ? v.day : 1,
      time: /^\d{1,2}:\d{2}$/.test(v.time || "") ? v.time : "10:00",
      theme: typeof v.theme === "string" ? v.theme.slice(0, 30) : "Glance",
      chat: v.chat && typeof v.chat.id === "string" ? { id: v.chat.id.slice(0, 300), name: str(v.chat.name, 120) } : null,
      remind: v.remind !== false,
    };
  }

  /** The people in deck order: the saved order first, then anyone new, by name. */
  function ordered(people, order) {
    const pos = new Map(order.map((id, i) => [id, i]));
    return [...people].sort((a, b) => {
      const pa = pos.has(a.accountId) ? pos.get(a.accountId) : 1e6, pb = pos.has(b.accountId) ? pos.get(b.accountId) : 1e6;
      return pa - pb || a.name.localeCompare(b.name);
    });
  }

  /** Everyone's blockers, for the "Blockers & help needed" slide. */
  function blockers(slides) {
    const rows = [];
    for (const s of slides) for (const b of s.block)
      rows.push({ text: b.text, keys: b.keys, raisedBy: { accountId: s.accountId, name: s.name }, needs: b.needs || [], owner: b.owner || null, by: b.by || null });
    return rows;
  }

  /** "AS" from "Aya Shahal", "F" from "Fouad". */
  const initials = name => (String(name || "?").trim().split(/\s+/).filter(Boolean).slice(0, 2).map(w => w[0]).join("") || "?").toUpperCase();
  /** A stable small number from an id, for avatar colours. */
  const hue = id => { let h = 0; for (const c of String(id)) h = (h * 31 + c.charCodeAt(0)) >>> 0; return h; };

  return {
    meeting, range, dayLabel, shortDate, ago, jqlDate, queries, fields, meta, week, brief,
    SECTIONS, clean, item, status, draft, tick, onSlide, move,
    SCHEMA, prompt, readAi, keys, entry, changed, editingNow, team, ordered, blockers, initials, hue,
  };
});
