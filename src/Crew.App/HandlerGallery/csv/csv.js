// The CSV viewer's logic, without the page: the parser (quotes, "" inside quotes, CRLF / LF / CR, line breaks inside
// quotes), delimiter detection (, ; tab |), number-aware sorting and the row filter.
// Loaded by index.html (window.Csv) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.Csv = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  const DELIMITERS = [",", ";", "\t", "|"];

  /** Text → rows of fields. A trailing line break doesn't make an empty last row; a leading BOM is dropped. */
  function parse(text, delim) {
    const s = String(text == null ? "" : text).replace(/^\uFEFF/, "");
    const d = delim || ",";
    const rows = [];
    let row = [], field = "", i = 0, quoted = false, started = false;
    const n = s.length;
    const endField = () => { row.push(field); field = ""; quoted = false; started = false; };
    const endRow = () => { endField(); rows.push(row); row = []; };
    while (i < n) {
      const ch = s[i];
      if (quoted) {
        if (ch === '"') {
          if (s[i + 1] === '"') { field += '"'; i += 2; continue; }
          quoted = false; // the closing quote: anything up to the next delimiter is kept as typed
          i++;
          continue;
        }
        field += ch;
        i++;
        continue;
      }
      if (ch === '"' && !started) { quoted = true; started = true; i++; continue; }
      if (ch === d) { endField(); i++; continue; }
      if (ch === "\r" || ch === "\n") {
        endRow();
        i += ch === "\r" && s[i + 1] === "\n" ? 2 : 1;
        continue;
      }
      field += ch;
      started = true;
      i++;
    }
    if (started || field !== "" || row.length) endRow();
    return rows;
  }

  /**
   * The delimiter a file uses: the one that splits the first lines into the same number (more than one) of fields
   * most consistently; ties go to more fields, then to the order , ; tab | (tab first for a .tsv).
   */
  function detect(text, ext) {
    let sample = String(text == null ? "" : text).slice(0, 65536);
    if (sample.length === 65536) sample = sample.slice(0, Math.max(sample.lastIndexOf("\n"), 1));
    const order = ext === ".tsv" || ext === ".tab" ? ["\t", ",", ";", "|"] : DELIMITERS;
    let best = order[0], bestScore = -1;
    for (const d of order) {
      if (!sample.includes(d)) continue;
      const rows = parse(sample, d).slice(0, 60).filter((r) => !(r.length === 1 && r[0].trim() === ""));
      if (!rows.length) continue;
      const freq = new Map();
      for (const r of rows) freq.set(r.length, (freq.get(r.length) || 0) + 1);
      let mode = 1, count = 0;
      for (const [len, c] of freq) if (c > count || (c === count && len > mode)) { mode = len; count = c; }
      if (mode < 2) continue;
      const score = (count / rows.length) * 1000 + Math.min(mode, 999);
      if (score > bestScore + 1e-9) { best = d; bestScore = score; }
    }
    return best;
  }

  const NUMBER = /^[-+]?[$€£¥]?(?:\d{1,3}(?:,\d{3})+|\d+)?(?:\.\d+)?(?:[eE][-+]?\d+)?%?$/;
  /** A cell's number ("1,234.5", "-3e2", "12%", "$4"), or null when it isn't one. */
  function toNumber(v) {
    const s = String(v == null ? "" : v).trim();
    if (!s || !/\d/.test(s) || !NUMBER.test(s)) return null;
    const n = Number(s.replace(/[,$€£¥%]/g, ""));
    return Number.isFinite(n) ? n : null;
  }

  const collator = typeof Intl !== "undefined" ? new Intl.Collator(undefined, { numeric: true, sensitivity: "base" }) : null;
  /** Numbers by value and before text; text in natural order ("item 2" before "item 10"), case ignored. */
  function compare(a, b) {
    const x = toNumber(a), y = toNumber(b);
    if (x != null && y != null) return x - y;
    if (x != null) return -1;
    if (y != null) return 1;
    const s = String(a == null ? "" : a), t = String(b == null ? "" : b);
    return collator ? collator.compare(s, t) : s < t ? -1 : s > t ? 1 : 0;
  }

  /**
   * The indexes of `rows` in display order: sorted by column `col` ("asc" / "desc"; null keeps the file's order),
   * empty cells last either way. Stable.
   */
  function order(rows, col, dir) {
    const idx = rows.map((_, i) => i);
    if (col == null || col < 0 || !dir) return idx;
    const sign = dir === "desc" ? -1 : 1;
    const cell = (i) => (rows[i][col] == null ? "" : String(rows[i][col]));
    return idx.sort((i, j) => {
      const a = cell(i), b = cell(j);
      const ea = a.trim() === "", eb = b.trim() === "";
      if (ea || eb) return ea === eb ? i - j : ea ? 1 : -1;
      return sign * compare(a, b) || i - j;
    });
  }

  /** The indexes in `idx` whose row has a cell containing `query` (case ignored). An empty query keeps all. */
  function filter(rows, idx, query) {
    const q = String(query || "").trim().toLowerCase();
    if (!q) return idx.slice();
    return idx.filter((i) => rows[i].some((c) => String(c).toLowerCase().includes(q)));
  }

  /** True when most (80 %) of a column's filled cells are numbers: the column is right-aligned. */
  function numericColumn(rows, col) {
    let filled = 0, nums = 0;
    for (const r of rows) {
      const v = r[col];
      if (v == null || String(v).trim() === "") continue;
      filled++;
      if (toNumber(v) != null) nums++;
    }
    return filled > 0 && nums / filled >= 0.8;
  }

  return { parse, detect, toNumber, compare, order, filter, numericColumn, DELIMITERS };
});
