// The .env viewer's logic, without the page: a dotenv file read line by line into variables, comments and lines that
// aren't variables, and the edits the Editor view makes. Handles `export`, KEY=value and KEY: value, single, double and
// backtick quotes (a quoted value may run over several lines), escapes in double quotes, and # comments (after a space
// when the value isn't quoted). A comment that is a variable ("# KEY=value") is read as a variable taken out.
// An edit rewrites only its own lines: every other byte of the file (order, `export`, spacing, quotes, comments, blank
// lines, line endings) stays as it was.
// Loaded by index.html (window.Dotenv) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.Dotenv = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  // indent · export · the name (read loosely: an empty or odd one is still a variable, flagged) · = or ": " · the rest
  const LINE = /^(\s*)(export\s+)?([^\s=:#"'`]*)(\s*(?:=|:(?=\s|$))[ \t]*)(.*)$/;
  const NAME = /^[A-Za-z_][A-Za-z0-9_.-]*$/;
  // A variable taken out: "# KEY=value" (only with "=" and a proper name: "# Note: read this" stays a comment).
  const COMMENTED = /^(\s*#+)(?=[ \t]*(?:export\s+)?[A-Za-z_][A-Za-z0-9_.-]*\s*=)/;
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
   * The variable on line i (0-based), read from character `skip` (after a comment's "# "); a quoted value may run on
   * over the next lines when `multi`. Null when the line isn't one. Besides what it means, the entry keeps where its
   * parts are (keyAt, valueAt on its first line; tail, what follows the value on its last), for the edits.
   */
  function pairAt(lines, i, skip, multi) {
    const m = LINE.exec(lines[i].slice(skip));
    if (!m) return null;
    const keyAt = skip + m[1].length + (m[2] || "").length;
    const e = {
      kind: "pair", key: m[3], value: "", line: i + 1, endLine: i + 1, exported: !!m[2], quote: "", comment: "", empty: false,
      duplicate: null, unclosed: false, noKey: m[3] === "", badKey: m[3] !== "" && !NAME.test(m[3]), commented: false,
      keyAt, valueAt: keyAt + m[3].length + m[4].length, tail: "",
    };
    const rest = m[5];
    const q = rest[0];
    let last = i;
    if (q === '"' || q === "'" || q === "`") {
      let s = rest, end = closing(s, 0, q), j = i;
      while (end < 0 && multi && j + 1 < lines.length) {
        j++;
        s += "\n" + lines[j];
        end = closing(s, 0, q);
      }
      if (end < 0) {
        // No closing quote anywhere: read the line as it is, like an unquoted value.
        e.unclosed = true;
        e.value = rest.trim();
        e.tail = rest.slice(rest.trimEnd().length);
      } else {
        last = j;
        e.endLine = j + 1;
        e.quote = q;
        e.value = unescape(s.slice(1, end), q);
        e.tail = s.slice(end + 1);
        const after = /^\s*#\s?(.*)$/.exec(e.tail);
        if (after) e.comment = after[1].trim();
      }
    } else {
      const hash = /(^|\s)#/.exec(rest);
      const body = hash ? rest.slice(0, hash.index) : rest;
      if (hash) e.comment = rest.slice(hash.index + hash[0].length).replace(/^\s/, "").trim();
      e.value = body.trim();
      e.tail = rest.slice(body.trimEnd().length);
    }
    e.empty = e.value === "";
    return { entry: e, last };
  }

  /**
   * Text → entries, in file order:
   *   { kind: "pair", key, value, line, endLine, exported, quote, comment, empty, duplicate, unclosed, noKey, badKey }
   *   { kind: "comment", text, line, pair } · { kind: "blank", line } · { kind: "invalid", text, line }
   * Lines are 1-based. `duplicate` is the list of all lines the key is set on when it is set more than once (else null).
   * `noKey`: nothing before the "="; `badKey`: a name a shell wouldn't take. A comment's `pair` is the variable it takes
   * out ("# KEY=value", commented: true), else null.
   */
  function parse(text) {
    const lines = String(text == null ? "" : text).replace(/^\uFEFF/, "").split(/\r\n|\r|\n/);
    if (lines.length && lines[lines.length - 1] === "") lines.pop();
    const out = [];
    for (let i = 0; i < lines.length; i++) {
      const raw = lines[i];
      const t = raw.trim();
      if (!t) { out.push({ kind: "blank", line: i + 1 }); continue; }
      if (t[0] === "#") {
        const c = { kind: "comment", text: t.replace(/^#+\s?/, ""), line: i + 1, pair: null };
        const m = COMMENTED.exec(raw);
        const p = m && pairAt(lines, i, m[1].length, false);
        if (p) {
          p.entry.commented = true;
          c.pair = p.entry;
        }
        out.push(c);
        continue;
      }
      const p = pairAt(lines, i, 0, true);
      if (!p) { out.push({ kind: "invalid", text: raw, line: i + 1 }); continue; }
      i = p.last;
      out.push(p.entry);
    }
    const seen = new Map();
    for (const e of out) if (e.kind === "pair" && !e.noKey) seen.set(e.key, (seen.get(e.key) || []).concat(e.line));
    for (const e of out) if (e.kind === "pair" && !e.noKey && seen.get(e.key).length > 1) e.duplicate = seen.get(e.key);
    return out;
  }

  /** The value a program reading the file gets for each key (the last one set wins). */
  function values(entries) {
    const o = Object.create(null);
    for (const e of entries) if (e.kind === "pair" && !e.noKey) o[e.key] = e.value;
    return o;
  }

  // ---------------------------------------------------------------- edits: each returns the file's new text

  /** Text → its lines, each with its own line ending ("" for a last line without one), and a byte-order mark if any. */
  function split(text) {
    let s = String(text == null ? "" : text);
    let bom = "";
    if (s.charCodeAt(0) === 0xfeff) {
      bom = s[0];
      s = s.slice(1);
    }
    const lines = [];
    const re = /([^\r\n]*)(\r\n|\r|\n)/g;
    let m, at = 0;
    while ((m = re.exec(s))) {
      lines.push({ text: m[1], eol: m[2] });
      at = re.lastIndex;
    }
    if (at < s.length) lines.push({ text: s.slice(at), eol: "" });
    return { bom, lines };
  }

  const join = (doc) => doc.bom + doc.lines.map((l) => l.text + l.eol).join("");

  /**
   * Lines from..to (1-based, inclusive; to = from - 1 puts `add` before line `from`) replaced by `add` (strings, which
   * may hold line breaks). The lines around keep their bytes; a new line ends as the file's lines do, and the file keeps
   * ending with a line ending, or without one, as it did.
   */
  function replaceLines(text, from, to, add) {
    const doc = split(text);
    const n = doc.lines.length;
    const eol = (doc.lines.find((l) => l.eol) || { eol: "\n" }).eol;
    from = Math.max(1, Math.min(from, n + 1));
    to = Math.max(from - 1, Math.min(to, n));
    const removed = doc.lines.slice(from - 1, to);
    const put = add.flatMap((s) => String(s).split(/\r\n|\r|\n/)).map((t) => ({ text: t, eol }));
    if (put.length && removed.length) put[put.length - 1].eol = removed[removed.length - 1].eol;
    else if (put.length && from > n && n > 0 && !doc.lines[n - 1].eol) {
      // After a last line with no line ending: it takes one, and the new last line goes without.
      doc.lines[n - 1].eol = eol;
      put[put.length - 1].eol = "";
    } else if (!put.length && removed.length && to === n && from > 1 && !removed[removed.length - 1].eol) {
      doc.lines[from - 2].eol = "";
    }
    doc.lines.splice(from - 1, removed.length, ...put);
    return join(doc);
  }

  const lineText = (text, n) => (split(text).lines[n - 1] || { text: "" }).text;

  /** The variable an entry holds: itself, or the one a commented-out line holds; null for anything else. */
  const varOf = (e) => (!e ? null : e.kind === "pair" ? e : e.kind === "comment" ? e.pair : null);

  /**
   * A value as the file writes it, in its quotes (quote "" = none). One without quotes gets double quotes when it needs
   * them: a space, a #, a quote at its start, a line break. `multiline`: line breaks are written as they are (the value
   * already ran over several lines), else as \n in double quotes. Reading it back gives the value.
   */
  function encode(value, quote, multiline) {
    const v = String(value == null ? "" : value);
    let q = quote || "";
    if (!q && (/[\s#]/.test(v) || /^["'`]/.test(v))) q = '"';
    if (/[\r\n]/.test(v) && !multiline) q = '"';
    if (q === "'" && /\\$|\\'/.test(v)) q = '"'; // a backslash before the quote would escape it
    if (!q) return v;
    if (q === "'") return `'${v.replace(/'/g, "\\'")}'`;
    let s = v.replace(/\\/g, "\\\\").split(q).join(`\\${q}`);
    if (!multiline) s = s.replace(/\r\n|\r|\n/g, (b) => (b === "\n" ? "\\n" : b === "\r" ? "\\r" : "\\r\\n"));
    return q + s + q;
  }

  /** A variable renamed: only its name changes on its line. */
  function setKey(text, entry, key) {
    const v = varOf(entry);
    if (!v || key === v.key) return text;
    const raw = lineText(text, v.line);
    return replaceLines(text, v.line, v.line, [raw.slice(0, v.keyAt) + key + raw.slice(v.keyAt + v.key.length)]);
  }

  /** A variable's new value, in the quotes it had (see encode); what comes before and after it on its lines stays. */
  function setValue(text, entry, value) {
    const v = varOf(entry);
    if (!v || value === v.value) return text;
    const first = lineText(text, v.line);
    const quote = v.unclosed ? "" : v.quote;
    return replaceLines(text, v.line, v.endLine, [first.slice(0, v.valueAt) + encode(value, quote, v.endLine > v.line) + v.tail]);
  }

  /** A line written anew as it's typed (a comment, a line that isn't a variable). */
  function setLine(text, line, raw) {
    return lineText(text, line) === raw ? text : replaceLines(text, line, line, [raw]);
  }

  /** A new variable after line `after` (0: at the top). */
  function add(text, after, key, value) {
    return replaceLines(text, after + 1, after, [`${key}=${encode(value, "")}`]);
  }

  /** The entries' lines taken out (every line of a value that runs over several). */
  function remove(text, entries) {
    const rows = entries.filter((e) => e && e.kind !== "blank").sort((a, b) => b.line - a.line);
    for (const e of rows) text = replaceLines(text, e.line, e.endLine || e.line, []);
    return text;
  }

  /**
   * Ctrl+/ on rows: when they're all comments, each loses its "#" (and the space after it); otherwise each row that isn't
   * a comment gets "# " after its indent, every line of it.
   */
  function toggleComment(text, entries) {
    const rows = entries.filter((e) => e && e.kind !== "blank");
    if (!rows.length) return text;
    const out = rows.every((e) => e.kind === "comment");
    const doc = split(text);
    for (const e of rows) {
      if (!out && e.kind === "comment") continue;
      for (let n = e.line; n <= (e.endLine || e.line); n++) {
        const l = doc.lines[n - 1];
        if (l) l.text = out ? l.text.replace(/^(\s*)#[ \t]?/, "$1") : l.text.replace(/^(\s*)/, "$1# ");
      }
    }
    return join(doc);
  }

  /** The file's own lines of the entries that start on these lines, in file order (a value over several lines whole). */
  function linesOf(text, starts) {
    const doc = text.replace(/^\uFEFF/, "").split(/\r\n|\n|\r/);
    const picked = new Set(starts);
    return parse(text).filter((e) => picked.has(e.line)).flatMap((e) => doc.slice(e.line - 1, e.endLine || e.line));
  }

  return { parse, values, linesOf, encode, setKey, setValue, setLine, add, remove, toggleComment, replaceLines, varOf, isName: (k) => NAME.test(k) };
});
