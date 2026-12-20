// The JSON viewer's logic, without the page: parsing (strict JSON first, then JSON with comments and trailing commas,
// as tsconfig.json and VS Code settings have them), the exact place of a mistake, and the key filter.
// Loaded by index.html (window.JsonTree) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.JsonTree = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  /** 1-based line and column of a character index. */
  function lineCol(text, index) {
    const before = String(text).slice(0, Math.max(0, index));
    const nl = before.lastIndexOf("\n");
    return { line: (before.match(/\n/g) || []).length + 1, column: index - nl };
  }

  const what = (c) => (c === undefined ? "the end of the file" : c === "\n" || c === "\r" ? "a line break"
    : c === '"' ? "a string" : c === "'" ? "a single quote" : `"${c}"`);

  /**
   * A JSON reader that says where a mistake is. With loose: // and /* *\/ comments and trailing commas are allowed.
   * Returns the value; throws { message, index } for the first mistake.
   */
  function scan(text, loose) {
    const s = String(text);
    let i = 0;
    const fail = (message, at) => { throw { message, index: at == null ? i : at }; };
    const set = (o, k, v) => Object.defineProperty(o, k, { value: v, enumerable: true, writable: true, configurable: true });

    function ws() {
      for (;;) {
        const c = s[i];
        if (c === " " || c === "\t" || c === "\n" || c === "\r" || c === "\uFEFF") { i++; continue; }
        if (loose && c === "/" && s[i + 1] === "/") {
          while (i < s.length && s[i] !== "\n") i++;
          continue;
        }
        if (loose && c === "/" && s[i + 1] === "*") {
          const end = s.indexOf("*/", i + 2);
          if (end < 0) fail("A comment isn't closed with */.");
          i = end + 2;
          continue;
        }
        return;
      }
    }
    function str() {
      const start = i++;
      for (;;) {
        const c = s[i];
        if (c === undefined) fail("The file ends inside a string.", start);
        if (c === '"') { i++; break; }
        if (c < " ") fail("A string can't hold a line break or tab as typed: write \\n or \\t.");
        if (c === "\\") {
          const e = s[i + 1];
          if (e === "u") {
            if (!/^[0-9a-fA-F]{4}$/.test(s.slice(i + 2, i + 6))) fail("\\u needs four hex digits.");
            i += 6;
          } else if ('"\\/bfnrt'.includes(e) && e !== undefined) i += 2;
          else fail(`${e === undefined ? "\\" : "\\" + e} isn't a valid escape.`);
          continue;
        }
        i++;
      }
      return JSON.parse(s.slice(start, i));
    }
    const NUM = /-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?/y;
    function num() {
      NUM.lastIndex = i;
      const m = NUM.exec(s);
      if (!m || !m[0] || m[0] === "-") fail("This isn't a valid number.");
      i += m[0].length;
      return Number(m[0]);
    }
    function word(w, v) {
      if (s.startsWith(w, i)) { i += w.length; return v; }
      return fail(`Unexpected ${what(s[i])}.`);
    }
    function value() {
      ws();
      const c = s[i];
      if (c === "{") return obj();
      if (c === "[") return arr();
      if (c === '"') return str();
      if (c === "t") return word("true", true);
      if (c === "f") return word("false", false);
      if (c === "n") return word("null", null);
      if (c === "-" || (c >= "0" && c <= "9")) return num();
      if (c === "'") return fail('Strings need double quotes (").');
      if (c === undefined) return fail("The file ends where a value should be.");
      return fail(`Unexpected ${what(c)}.`);
    }
    function obj() {
      i++;
      const o = {};
      ws();
      if (s[i] === "}") { i++; return o; }
      for (;;) {
        ws();
        if (s[i] !== '"') {
          if (s[i] === "}" && loose) { i++; return o; }
          fail(s[i] === undefined ? "The file ends inside an object: a } is missing." : s[i] === "}" ? "A comma before } isn't allowed in JSON." : `Expected a key in double quotes, found ${what(s[i])}.`);
        }
        const k = str();
        ws();
        if (s[i] !== ":") fail(`Expected : after the key, found ${what(s[i])}.`);
        i++;
        set(o, k, value());
        ws();
        if (s[i] === ",") { i++; continue; }
        if (s[i] === "}") { i++; return o; }
        fail(s[i] === undefined ? "The file ends inside an object: a } is missing." : `Expected , or } after a value, found ${what(s[i])}.`);
      }
    }
    function arr() {
      i++;
      const a = [];
      ws();
      if (s[i] === "]") { i++; return a; }
      for (;;) {
        ws();
        if (s[i] === "]") {
          if (loose) { i++; return a; }
          fail("A comma before ] isn't allowed in JSON.");
        }
        a.push(value());
        ws();
        if (s[i] === ",") { i++; continue; }
        if (s[i] === "]") { i++; return a; }
        fail(s[i] === undefined ? "The file ends inside an array: a ] is missing." : `Expected , or ] after a value, found ${what(s[i])}.`);
      }
    }
    const v = value();
    ws();
    if (i < s.length) fail(`Unexpected ${what(s[i])} after the end of the JSON.`);
    return v;
  }

  /**
   * Text → { ok: true, value, loose } (loose: it needed comments or trailing commas allowed), or
   * { ok: false, message, index, line, column }.
   */
  function parse(text) {
    const s = String(text == null ? "" : text).replace(/^\uFEFF/, "");
    if (!s.trim()) return { ok: false, message: "The file is empty.", index: 0, line: 1, column: 1 };
    try {
      return { ok: true, value: JSON.parse(s), loose: false };
    } catch { /* find where, below */ }
    try {
      return { ok: true, value: scan(s, true), loose: true };
    } catch (e) {
      // The loose reading accepts all strict JSON, so its first mistake is the real one.
      if (!e || typeof e.index !== "number") throw e;
      return { ok: false, message: e.message, index: e.index, ...lineCol(s, e.index) };
    }
  }

  const isBox = (v) => v !== null && typeof v === "object";
  /** A container's entries: [key, value, isIndex]. */
  function entries(v) {
    if (Array.isArray(v)) return v.map((x, i) => [String(i), x, true]);
    return isBox(v) ? Object.keys(v).map((k) => [k, v[k], false]) : [];
  }

  /** "3 keys", "1 key", "12 items", "empty". */
  function summary(v) {
    const n = Array.isArray(v) ? v.length : Object.keys(v).length;
    if (!n) return "empty";
    return Array.isArray(v) ? `${n} ${n === 1 ? "item" : "items"}` : `${n} ${n === 1 ? "key" : "keys"}`;
  }

  /** How many values a JSON value holds, itself included (stops counting at `cap`). */
  function count(v, cap) {
    const limit = cap || Infinity;
    let n = 0;
    const stack = [v];
    while (stack.length && n < limit) {
      const x = stack.pop();
      n++;
      if (isBox(x)) for (const k of Object.keys(x)) stack.push(x[k]);
    }
    return n;
  }

  /**
   * The parts of `v` whose key contains `query` (case ignored), with the way down to them:
   * { hits, list: [{ key, value, isIndex, hit, sub }] } where `sub` is the same shape for a container on the way to a
   * hit (null for a hit itself, which shows whole). Null when nothing matches. Stops after `max` hits.
   */
  function match(v, query, max) {
    const q = String(query || "").trim().toLowerCase();
    if (!q) return null;
    const state = { hits: 0, max: max || 2000 };
    function walk(x) {
      const list = [];
      for (const [key, value, isIndex] of entries(x)) {
        if (state.hits >= state.max) break;
        const hit = !isIndex && key.toLowerCase().includes(q);
        if (hit) {
          state.hits++;
          list.push({ key, value, isIndex, hit: true, sub: null });
          continue;
        }
        if (isBox(value)) {
          const sub = walk(value);
          if (sub) list.push({ key, value, isIndex, hit: false, sub });
        }
      }
      return list.length ? list : null;
    }
    const list = walk(v);
    return list ? { hits: state.hits, list } : null;
  }

  return { parse, scan, lineCol, entries, summary, count, match, isBox };
});
