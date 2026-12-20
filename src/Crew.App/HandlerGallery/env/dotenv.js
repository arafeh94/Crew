// The .env viewer's logic, without the page: a dotenv file read line by line into variables, comments and lines that
// aren't variables. Handles `export`, KEY=value and KEY: value, single, double and backtick quotes (a quoted value may
// run over several lines), escapes in double quotes, and # comments (after a space when the value isn't quoted).
// Loaded by index.html (window.Dotenv) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.Dotenv = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  const LINE = /^\s*(export\s+)?([A-Za-z_][A-Za-z0-9_.-]*)\s*(?:=|:(?=\s|$))[ \t]*(.*)$/;
  const ESCAPES = { n: "\n", r: "\r", t: "\t", '"': '"', "\\": "\\", "`": "`", $: "$" };

  /** Where the quote opened at `from` (index of the quote in s) closes; -1 if it doesn't. */
  function closing(s, from, q) {
    for (let i = from + 1; i < s.length; i++) {
      if (s[i] === "\\" && i + 1 < s.length) { i++; continue; }
      if (s[i] === q) return i;
    }
    return -1;
  }

  function unescape(v, q) {
    if (q === "'") return v.replace(/\\'/g, "'");
    return v.replace(/\\([nrt"\\`$])/g, (_, c) => (q === '"' || c === q || c === "\\" ? ESCAPES[c] : `\\${c}`));
  }

  /**
   * Text → entries, in file order:
   *   { kind: "pair", key, value, line, endLine, exported, quote, comment, empty, duplicate, unclosed }
   *   { kind: "comment", text, line } · { kind: "blank", line } · { kind: "invalid", text, line }
   * Lines are 1-based. `duplicate` is the list of all lines the key is set on when it is set more than once (else null).
   */
  function parse(text) {
    const lines = String(text == null ? "" : text).replace(/^\uFEFF/, "").split(/\r\n|\r|\n/);
    if (lines.length && lines[lines.length - 1] === "") lines.pop();
    const out = [];
    for (let i = 0; i < lines.length; i++) {
      const raw = lines[i];
      const t = raw.trim();
      if (!t) { out.push({ kind: "blank", line: i + 1 }); continue; }
      if (t[0] === "#") { out.push({ kind: "comment", text: t.replace(/^#+\s?/, ""), line: i + 1 }); continue; }
      const m = LINE.exec(raw);
      if (!m) { out.push({ kind: "invalid", text: raw, line: i + 1 }); continue; }
      const entry = { kind: "pair", key: m[2], value: "", line: i + 1, endLine: i + 1, exported: !!m[1], quote: "", comment: "", empty: false, duplicate: null, unclosed: false };
      const rest = m[3];
      const q = rest[0];
      if (q === '"' || q === "'" || q === "`") {
        let s = rest, end = closing(s, 0, q), j = i;
        while (end < 0 && j + 1 < lines.length) {
          j++;
          s += "\n" + lines[j];
          end = closing(s, 0, q);
        }
        if (end < 0) {
          // No closing quote anywhere: read the line as it is, like an unquoted value.
          entry.unclosed = true;
          entry.value = rest.trim();
        } else {
          i = j;
          entry.endLine = j + 1;
          entry.quote = q;
          entry.value = unescape(s.slice(1, end), q);
          const after = /^\s*#\s?(.*)$/.exec(s.slice(end + 1));
          if (after) entry.comment = after[1].trim();
        }
      } else {
        const hash = /(^|\s)#/.exec(rest);
        if (hash) {
          entry.comment = rest.slice(hash.index + hash[0].length).replace(/^\s/, "").trim();
          entry.value = rest.slice(0, hash.index).trim();
        } else entry.value = rest.trim();
      }
      entry.empty = entry.value === "";
      out.push(entry);
    }
    const seen = new Map();
    for (const e of out) if (e.kind === "pair") seen.set(e.key, (seen.get(e.key) || []).concat(e.line));
    for (const e of out) if (e.kind === "pair" && seen.get(e.key).length > 1) e.duplicate = seen.get(e.key);
    return out;
  }

  /** The value a program reading the file gets for each key (the last one set wins). */
  function values(entries) {
    const o = Object.create(null);
    for (const e of entries) if (e.kind === "pair") o[e.key] = e.value;
    return o;
  }

  return { parse, values };
});
