// Plans: step blocks of pseudocode or code, posted as one Jira comment.
// The comment body (Atlassian document format) is the source of truth, written with plain-text markers so it reads
// fine in Jira and survives edits made there:
//   [[crew:plan v1]] <title>
//   [[step N | <lang> | @owner]] <step title>      (owner is a real mention node; "| @owner" left out when unassigned)
//   codeBlock (language = lang, "text" for pseudocode)
//   ...
//   [[/crew:plan]]
// Also here: language detection and the syntax highlighter used by the editor and the plan bubble.
// Used by index.html; tested by tests/widgets/plan.test.mjs.
(function (root) {
  const VERSION = "1";
  const LANGS = ["pseudocode", "python", "javascript", "json", "sql"];
  const MAX = 32767;   // Jira's limit on a comment

  // ---------- writing ----------
  const text = t => ({ type: "text", text: t });
  const para = (...nodes) => ({ type: "paragraph", content: nodes.filter(n => n.type !== "text" || n.text) });

  // plan: { title, steps: [{ title, lang, owner: { accountId, name } | null, code, notes: [string] }], intro, after: [string] }
  function toAdf(plan) {
    const content = [para(text(`[[crew:plan v${VERSION}]]` + (plan.title ? " " + plan.title : "")))];
    for (const t of plan.intro || []) if (t.trim()) content.push(para(text(t)));   // text added in Jira before the first step
    (plan.steps || []).forEach((s, n) => {
      const lang = LANGS.includes(s.lang) ? s.lang : "pseudocode";
      const head = `[[step ${n + 1} | ${lang}`;
      const title = "]]" + (s.title ? " " + s.title : "");
      content.push(s.owner?.accountId
        ? para(text(head + " | "), { type: "mention", attrs: { id: s.owner.accountId, text: "@" + (s.owner.name || "") } }, text(title))
        : para(text(head + title)));
      content.push({ type: "codeBlock", attrs: { language: lang === "pseudocode" ? "text" : lang }, content: s.code ? [text(s.code)] : [] });
      for (const note of s.notes || []) if (note.trim()) content.push(para(text(note)));
    });
    content.push(para(text("[[/crew:plan]]")));
    for (const extra of plan.after || []) if (extra.trim()) content.push(para(text(extra)));
    return { type: "doc", version: 1, content };
  }

  // Characters Jira counts for the comment: what a reader sees, markers included.
  function length(plan) {
    let n = `[[crew:plan v${VERSION}]] `.length + (plan.title || "").length + "[[/crew:plan]]".length;
    (plan.steps || []).forEach((s, i) => {
      n += `[[step ${i + 1} | ${s.lang || "pseudocode"} | @${s.owner?.name || ""}]] `.length + (s.title || "").length + (s.code || "").length + 2;
      for (const note of s.notes || []) n += note.length + 1;
    });
    return n;
  }

  // ---------- reading (tolerant of edits made in Jira) ----------
  function inline(node) {
    if (!node) return "";
    if (node.type === "text") return node.text || "";
    if (node.type === "mention") return node.attrs?.text || "@someone";
    if (node.type === "emoji") return node.attrs?.text || node.attrs?.shortName || "";
    if (node.type === "hardBreak") return "\n";
    if (node.type === "inlineCard") return node.attrs?.url || "";
    return (node.content || []).map(inline).join("");
  }
  const blockText = b => b.type === "paragraph" || b.type === "heading" ? inline(b) : (b.content || []).map(c => c.type === "paragraph" ? inline(c) : blockText(c)).filter(Boolean).join("\n");

  // The plan in a comment body, or null when it isn't one (or can't be read: then it shows as a normal comment).
  function parse(doc) {
    try {
      const blocks = Array.isArray(doc?.content) ? doc.content : null;
      if (!blocks?.length || blocks[0].type !== "paragraph") return null;
      const head = /^\[\[crew:plan v([^\]\s]+)\]\]\s*([\s\S]*)$/.exec(inline(blocks[0]));
      if (!head || head[1] !== VERSION) return null;
      const plan = { version: VERSION, title: head[2].trim(), steps: [], intro: [], after: [] };
      let cur = null, closed = false, lastCode = -1;
      const tail = [];   // blocks after the last code block, when the closing marker is missing
      for (let i = 1; i < blocks.length; i++) {
        const b = blocks[i];
        if (closed) { const t = blockText(b); if (t.trim()) plan.after.push(t); continue; }
        if (b.type === "paragraph") {
          const t = inline(b);
          if (t.startsWith("[[/crew:plan]]")) { closed = true; const rest = t.slice(14).trim(); if (rest) plan.after.push(rest); continue; }
          if (t.startsWith("[[step")) { cur = stepFrom(b); plan.steps.push(cur); tail.length = 0; continue; }
        }
        if (b.type === "codeBlock") {
          const code = (b.content || []).map(inline).join("");
          if (!cur) { cur = { title: "", lang: lang(b.attrs?.language), owner: null, code, notes: [] }; plan.steps.push(cur); }
          else if (cur.hasCode) cur.notes.push(code);
          else { cur.code = code; if (!cur.lang) cur.lang = lang(b.attrs?.language); }
          cur.hasCode = true; lastCode = i; tail.length = 0;
          continue;
        }
        const t = blockText(b);
        if (!t.trim()) continue;
        if (cur) { cur.notes.push(t); tail.push(cur); } else plan.intro.push(t);
      }
      // No closing marker: the plan ends at its last code block; what follows is ordinary text after it.
      if (!closed && lastCode >= 0) for (const s of new Set(tail)) {
        const keep = [];
        for (const note of s.notes) (s === plan.steps[plan.steps.length - 1] ? plan.after : keep).push(note);
        if (s === plan.steps[plan.steps.length - 1]) s.notes = keep;
      }
      for (const s of plan.steps) { if (!s.lang) s.lang = detect(s.code); delete s.hasCode; }
      return plan;
    } catch { return null; }
  }
  const lang = l => { l = (l || "").toLowerCase(); return l === "text" || l === "plain" || l === "pseudo" ? "pseudocode" : l === "js" ? "javascript" : l === "py" ? "python" : LANGS.includes(l) ? l : ""; };
  function stepFrom(p) {
    // The marker runs to the first "]]"; a mention inside it is the owner.
    let marker = "", title = "", owner = null, open = true;
    for (const n of p.content || []) {
      if (!open) { title += inline(n); continue; }
      if (n.type === "mention") { owner = { accountId: n.attrs?.id, name: (n.attrs?.text || "").replace(/^@/, "") }; marker += "@"; continue; }
      const t = inline(n), end = t.indexOf("]]");
      if (end < 0) { marker += t; continue; }
      marker += t.slice(0, end); title += t.slice(end + 2); open = false;
    }
    const parts = marker.replace(/^\[\[step/, "").split("|").map(x => x.trim());
    return { title: title.trim(), lang: lang(parts[1]), owner: owner?.accountId ? owner : null, code: "", notes: [], hasCode: false };
  }

  // ---------- language detection ----------
  function detect(code) {
    const t = (code || "").trim();
    if (!t) return "pseudocode";
    if (/^[\[{]/.test(t)) { try { const v = JSON.parse(t); if (v && typeof v === "object") return "json"; } catch { } }
    if (/^\s*(def\s+\w+\s*\(|import\s+\w|from\s+[\w.]+\s+import\b|class\s+\w+.*:\s*$)/m.test(t) || (/:\s*$/m.test(t) && !/[{};]\s*$/m.test(t) && !/\bthen\b/i.test(t))) return "python";
    if ((/\bselect\b/i.test(t) && /\bfrom\b/i.test(t)) || /^\s*(insert\s+into|update\s+\w+\s+set|delete\s+from|create\s+table|alter\s+table)\b/im.test(t)) return "sql";
    if (/\b(const|let)\s+[\w{[]/.test(t) || /=>/.test(t) || /;\s*$/m.test(t)) return "javascript";
    return "pseudocode";
  }

  // ---------- highlighting ----------
  const KEYWORDS = {
    pseudocode: "function end if then else for each in while return set call append to and or not is empty try catch repeat until begin",
    python: "def class import from as return if elif else for in while with try except finally raise lambda yield async await pass break continue and or not is",
    javascript: "function const let var return if else for of in while new class extends import export default async await try catch finally throw typeof instanceof switch case",
    json: "",
    sql: "and or not in select from where join left right inner outer on group by order having limit offset insert into values update set delete create table alter drop distinct union all asc desc like between exists is null returning with",
  };
  const SETS = Object.fromEntries(Object.entries(KEYWORDS).map(([k, v]) => [k, new Set(v.split(" ").filter(Boolean))]));
  const LITERALS = new Set(["true", "false", "null", "none", "undefined"]);
  const esc = s => s.replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);

  // Tokens: [kind, text]. Kinds: kw fn var cls str num com men task punc ws.
  function tokens(code, language) {
    const l = LANGS.includes(language) ? language : "pseudocode", kw = SETS[l], out = [];
    const re = new RegExp([
      String.raw`(\/\*[\s\S]*?(?:\*\/|$))`,                                     // 1 block comment
      String.raw`(\/\/[^\n]*|#(?=[ \t])[^\n]*|--[^\n]*)`,                       // 2 line comment ("#" only before a space)
      String.raw`("(?:[^"\\\n]|\\.)*"?|'(?:[^'\\\n]|\\.)*'?|\x60(?:[^\x60\\]|\\.)*\x60?)`, // 3 string
      String.raw`(#[A-Za-z][A-Za-z0-9_]*-\d+)`,                                 // 4 task link
      String.raw`(@[\w.]+)`,                                                    // 5 mention
      String.raw`(\d+(?:\.\d+)?)`,                                              // 6 number
      String.raw`([A-Za-z_$][\w$]*)`,                                           // 7 word
      String.raw`(\s+)`,                                                        // 8 space
      String.raw`([^\s\w])`,                                                    // 9 punctuation
    ].join("|"), "g");
    let m, prevWord = "";
    while ((m = re.exec(code))) {
      if (m[1] !== undefined || m[2] !== undefined) {
        if (m[2] && m[2].startsWith("--") && l === "javascript") { out.push(["punc", "-"]); re.lastIndex = m.index + 1; continue; }
        out.push(["com", m[0]]); continue;
      }
      if (m[3] !== undefined) {
        // A JSON key (a string followed by ":") reads as a name.
        const isKey = l === "json" && /^\s*:/.test(code.slice(re.lastIndex));
        out.push([isKey ? "var" : "str", m[0]]); continue;
      }
      if (m[4] !== undefined) { out.push(["task", m[0]]); continue; }
      if (m[5] !== undefined) { out.push(["men", m[0]]); continue; }
      if (m[6] !== undefined) { out.push(["num", m[0]]); continue; }
      if (m[7] !== undefined) {
        const w = m[0], lw = w.toLowerCase();
        let kind;
        if (LITERALS.has(lw)) kind = "num";
        else if (kw.has(lw)) kind = "kw";
        else if (prevWord === "class" || prevWord === "new" || prevWord === "extends") kind = "cls";
        else if (prevWord === "def" || prevWord === "function" || /^\s*\(/.test(code.slice(re.lastIndex))) kind = "fn";
        else if (/^[A-Z](?:[a-z0-9]|$)/.test(w)) kind = "cls";
        else kind = "var";
        out.push([kind, w]);
        prevWord = lw;
        continue;
      }
      out.push([m[8] !== undefined ? "ws" : "punc", m[0]]);
    }
    return out;
  }

  // HTML for a block of code. links: task keys become links (data-issue) in the chat; the editor can't click them.
  function highlight(code, language, links) {
    return tokens(code || "", language).map(([k, t]) => {
      if (k === "ws") return esc(t);
      if (k === "task") return links ? `<a href="#" class="hl-task" data-issue="${esc(t.slice(1).toUpperCase())}">${esc(t)}</a>` : `<span class="hl-task">${esc(t)}</span>`;
      if (k === "com" && links) return `<span class="hl-com">${esc(t).replace(/#([A-Za-z][A-Za-z0-9_]*-\d+)/g, (_, key) => `<a href="#" class="hl-task" data-issue="${key.toUpperCase()}">#${key}</a>`)}</span>`;
      return `<span class="hl-${k}">${esc(t)}</span>`;
    }).join("");
  }

  const api = { VERSION, LANGS, MAX, toAdf, parse, length, detect, tokens, highlight, inline };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.Plan = api;
})(typeof window !== "undefined" ? window : globalThis);
