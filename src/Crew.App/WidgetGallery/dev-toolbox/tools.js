// Dev Toolbox's tools, without the page. Loaded by index.html (window.DevTools) and by the node tests.
// Nothing here uses the network or keeps what it is given.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.DevTools = make();
})(typeof self !== "undefined" ? self : this, function () {
  const utf8 = new TextEncoder();
  const isObj = v => v !== null && typeof v === "object" && !Array.isArray(v) && !(v instanceof Num);

  // ---------- JSON, with big numbers kept as they were written
  /** A number JavaScript can't hold exactly (an id of 19 digits): kept as its text. */
  class Num { constructor(raw) { this.raw = raw; } }
  const exact = (v, raw) => !(Number.isInteger(v) && !Number.isSafeInteger(v)) && Number.isFinite(v) || raw === undefined;

  /** Where a text stops being JSON (the browser's own error leaves it out for short texts). */
  function badAt(text) {
    const token = /[ \t\r\n]*(?:([{}[\],:])|("(?:[^"\\\u0000-\u001f]|\\(?:["\\/bfnrt]|u[0-9a-fA-F]{4}))*")|-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?|true|false|null)/y;
    const open = []; // the lists and objects around this spot
    let want = "value", at = 0;
    for (;;) {
      token.lastIndex = at;
      const start = at + /^[ \t\r\n]*/.exec(text.slice(at, at + 1000))[0].length, m = token.exec(text);
      if (!m) return start;
      const c = m[1], isKey = !!m[2], top = open[open.length - 1];
      if ((want === "value" || want === "first") && (c === "{" || c === "[")) { open.push(c); want = c === "{" ? "firstKey" : "first"; }
      else if ((want === "value" || want === "first") && !c) want = "after";
      else if ((want === "key" || want === "firstKey") && isKey) want = ":";
      else if (want === ":" && c === ":") want = "value";
      else if ((want === "after" || want === "first" || want === "firstKey") && (c === "}" && top === "{" || c === "]" && top === "[")) { open.pop(); want = "after"; }
      else if (want === "after" && c === "," && top) want = top === "{" ? "key" : "value";
      else return start;
      at = token.lastIndex;
    }
  }

  /** Parsed JSON; throws an Error with the `line` and `col` where it goes wrong. */
  function parseJson(text) {
    try {
      return JSON.parse(text, (k, v, ctx) => typeof v === "number" && !exact(v, ctx && ctx.source) ? new Num(ctx.source) : v);
    } catch (e) {
      const err = new Error(String(e.message).replace(/ in JSON at position.*$| \(line \d+ column \d+\)$/, "").replace(/, (\.\.\.)?".*$/s, ""));
      const before = text.slice(0, badAt(text)).split("\n");
      err.line = before.length; err.col = before[before.length - 1].length + 1;
      throw err;
    }
  }

  const scalar = v => v instanceof Num ? v.raw : JSON.stringify(v);
  /** A value as indented lines; `pre` goes before the first line (a key), `post` after the last (a comma). */
  function lines(v, depth = 0, pre = "", post = "", out = []) {
    const pad = "  ".repeat(depth);
    if (Array.isArray(v) && v.length) {
      out.push(pad + pre + "[");
      v.forEach((x, i) => lines(x, depth + 1, "", i < v.length - 1 ? "," : "", out));
      out.push(pad + "]" + post);
    } else if (isObj(v) && Object.keys(v).length) {
      out.push(pad + pre + "{");
      const keys = Object.keys(v);
      keys.forEach((k, i) => lines(v[k], depth + 1, JSON.stringify(k) + ": ", i < keys.length - 1 ? "," : "", out));
      out.push(pad + "}" + post);
    } else out.push(pad + pre + (Array.isArray(v) ? "[]" : isObj(v) ? "{}" : scalar(v)) + post);
    return out;
  }
  const format = text => lines(parseJson(text)).join("\n");

  /** One text for equal values, whatever order their keys are in. */
  function canon(v) {
    if (Array.isArray(v)) return "[" + v.map(canon).join(",") + "]";
    if (isObj(v)) return "{" + Object.keys(v).sort().map(k => JSON.stringify(k) + ":" + canon(v[k])).join(",") + "}";
    return scalar(v);
  }

  /** Pairs of items of two lists: equal ones matched (the longest run of them), the rest beside each other. */
  function pairs(a, b) {
    const x = a.map(canon), y = b.map(canon), n = a.length, m = b.length, out = [];
    let s = 0, e = 0;
    while (s < n && s < m && x[s] === y[s]) s++;
    while (e < n - s && e < m - s && x[n - 1 - e] === y[m - 1 - e]) e++;
    for (let i = 0; i < s; i++) out.push([i, i]);
    const N = n - s - e, M = m - s - e, matched = [];
    if (N * M <= 4e6) {
      const w = M + 1, t = new Uint32Array((N + 1) * w);
      for (let i = N - 1; i >= 0; i--) for (let j = M - 1; j >= 0; j--)
        t[i * w + j] = x[s + i] === y[s + j] ? t[(i + 1) * w + j + 1] + 1 : Math.max(t[(i + 1) * w + j], t[i * w + j + 1]);
      for (let i = 0, j = 0; i < N && j < M;) {
        if (x[s + i] === y[s + j]) matched.push([s + i++, s + j++]);
        else if (t[(i + 1) * w + j] >= t[i * w + j + 1]) i++; else j++;
      }
    }
    let i = s, j = s;
    const kind = v => Array.isArray(v) ? "a" : isObj(v) ? "o" : "s";
    for (const [p, q] of [...matched, [n - e, m - e]]) {
      while (i < p && j < q && kind(a[i]) === kind(b[j])) out.push([i++, j++]);
      while (i < p) out.push([i++, -1]);
      while (j < q) out.push([-1, j++]);
      if (p < n - e || q < m - e) { out.push([p, q]); i = p + 1; j = q + 1; }
    }
    for (let k = e; k > 0; k--) out.push([n - k, m - k]);
    return out;
  }

  const SAME = 0, CHANGED = 1, ADDED = 2, REMOVED = 3;
  /**
   * Two JSON texts side by side: {rows: [{l, r, k}], changed, added, removed}. l and r are lines (null: none on that
   * side), k is 0 same, 1 changed, 2 added, 3 removed. The order of keys doesn't matter; the order of a list does.
   */
  function diff(a, b) {
    const rows = [], n = { changed: 0, added: 0, removed: 0 };
    const both = (l, r, k) => { for (let i = 0; i < Math.max(l.length, r.length); i++) rows.push({ l: l[i] ?? null, r: r[i] ?? null, k }); };
    function node(x, y, depth, pre, ca, cb) {
      const pad = "  ".repeat(depth);
      const list = Array.isArray(x) && Array.isArray(y), obj = isObj(x) && isObj(y);
      if (canon(x) === canon(y)) {
        // The same value: both sides show it in the left one's key order, so the lines stay beside each other.
        return both(lines(x, depth, pre, ca), lines(x, depth, pre, cb), SAME);
      }
      if (!list && !obj) { n.changed++; return both(lines(x, depth, pre, ca), lines(y, depth, pre, cb), CHANGED); }
      rows.push({ l: pad + pre + (list ? "[" : "{"), r: pad + pre + (list ? "[" : "{"), k: SAME });
      const own = Object.prototype.hasOwnProperty;
      const items = list
        ? pairs(x, y).map(([i, j]) => ({ inA: i >= 0, inB: j >= 0, a: x[i], b: y[j], pre: "" }))
        : [...Object.keys(x), ...Object.keys(y).filter(k => !own.call(x, k))].map(k => ({ inA: own.call(x, k), inB: own.call(y, k), a: x[k], b: y[k], pre: JSON.stringify(k) + ": " }));
      let lastA = -1, lastB = -1;
      items.forEach((it, i) => { if (it.inA) lastA = i; if (it.inB) lastB = i; });
      items.forEach((it, i) => {
        const c1 = i < lastA ? "," : "", c2 = i < lastB ? "," : "";
        if (it.inA && it.inB) node(it.a, it.b, depth + 1, it.pre, c1, c2);
        else if (it.inA) { n.removed++; both(lines(it.a, depth + 1, it.pre, c1), [], REMOVED); }
        else { n.added++; both([], lines(it.b, depth + 1, it.pre, c2), ADDED); }
      });
      rows.push({ l: pad + (list ? "]" : "}") + ca, r: pad + (list ? "]" : "}") + cb, k: SAME });
    }
    node(parseJson(a), parseJson(b), 0, "", "", "");
    return { rows, ...n };
  }

  // ---------- Base64
  const toBase64 = (bytes, url) => {
    let s = "";
    for (let i = 0; i < bytes.length; i += 8192) s += String.fromCharCode(...bytes.subarray(i, i + 8192));
    const b = btoa(s);
    return url ? b.replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "") : b;
  };
  /** Base64 or Base64URL, spaces and line breaks ignored, as bytes; throws when it is neither. */
  function fromBase64(text) {
    const s = text.replace(/\s+/g, "").replace(/-/g, "+").replace(/_/g, "/").replace(/=+$/, "");
    if (!/^[A-Za-z0-9+/]*$/.test(s) || s.length % 4 === 1) throw new Error("This isn't Base64.");
    return Uint8Array.from(atob(s + "=".repeat((4 - s.length % 4) % 4)), c => c.charCodeAt(0));
  }
  const bytesToText = bytes => new TextDecoder("utf-8", { fatal: true }).decode(bytes);
  const encodeText = (text, url) => toBase64(utf8.encode(text), url);
  /** Base64 as text; `text` is null when the bytes aren't text (a picture, say). */
  function decodeText(b64) {
    const bytes = fromBase64(b64);
    try { return { text: bytesToText(bytes), size: bytes.length }; } catch { return { text: null, size: bytes.length }; }
  }

  // ---------- JWT
  /** A token's parts: {parts: [header, payload, signature], header, payload}; throws in plain words. */
  function jwt(text) {
    const token = text.trim().replace(/^(authorization:\s*)?bearer\s+/i, "").replace(/\s+/g, "");
    const parts = token.split(".");
    if (parts.length === 5) throw new Error("This token is encrypted (JWE), so only its receiver can read it.");
    if (parts.length !== 3) throw new Error("A JWT has three parts with dots between them.");
    const part = (s, name) => {
      let v;
      try { v = parseJson(bytesToText(fromBase64(s))); } catch { throw new Error(`The ${name} can't be read.`); }
      if (!isObj(v)) throw new Error(`The ${name} can't be read.`);
      return v;
    };
    return { token, parts, header: part(parts[0], "header"), payload: part(parts[1], "payload") };
  }

  /** "42 minutes", "3 days": the largest unit that fits. */
  function span(ms) {
    const s = Math.round(Math.abs(ms) / 1000);
    for (const [n, name] of [[31557600, "year"], [2629800, "month"], [86400, "day"], [3600, "hour"], [60, "minute"]]) {
      if (s >= n) { const v = Math.floor(s / n); return `${v} ${name}${v === 1 ? "" : "s"}`; }
    }
    return `${s} second${s === 1 ? "" : "s"}`;
  }

  /** Whether a token's time is right now: {ok, text}; ok is null when it has no expiry. */
  function jwtState(payload, now) {
    const at = k => typeof payload[k] === "number" ? payload[k] * 1000 : null;
    const nbf = at("nbf"), exp = at("exp");
    if (exp !== null && now >= exp) return { ok: false, text: `Expired ${span(now - exp)} ago`, at: exp };
    if (nbf !== null && now < nbf) return { ok: false, text: `Not valid for another ${span(nbf - now)}`, at: nbf };
    return exp === null ? { ok: null, text: "Never expires", at: null } : { ok: true, text: `Valid for ${span(exp - now)} more`, at: exp };
  }

  const ALGS = {
    HS: { name: "HMAC" }, RS: { name: "RSASSA-PKCS1-v1_5" }, PS: { name: "RSA-PSS" }, ES: { name: "ECDSA" },
  };
  /** What a token's algorithm needs to be checked: "secret", "key" (a public key) or null (not supported). */
  function jwtNeeds(alg) {
    if (!/^(HS|RS|PS|ES)(256|384|512)$/.test(String(alg))) return null;
    return alg.startsWith("HS") ? "secret" : "key";
  }

  /** Whether the signature matches the secret (HS…) or the PEM public key (RS…, PS…, ES…). */
  async function jwtVerify(text, key) {
    const { parts, header } = jwt(text), alg = header.alg, needs = jwtNeeds(alg);
    if (!needs) throw new Error(`${alg || "This algorithm"} can't be checked here.`);
    const family = alg.slice(0, 2), bits = Number(alg.slice(2)), hash = "SHA-" + bits;
    const params = { ...ALGS[family], hash };
    if (family === "ES") params.namedCurve = { 256: "P-256", 384: "P-384", 512: "P-521" }[bits];
    if (family === "PS") params.saltLength = bits / 8;
    let k;
    if (needs === "secret") {
      if (!key) throw new Error("Enter the secret first.");
      k = await crypto.subtle.importKey("raw", utf8.encode(key), params, false, ["verify"]);
    } else {
      const pem = /-----BEGIN PUBLIC KEY-----([\s\S]+?)-----END PUBLIC KEY-----/.exec(key);
      if (!pem) throw new Error("Paste the public key, from BEGIN PUBLIC KEY to END PUBLIC KEY.");
      try { k = await crypto.subtle.importKey("spki", fromBase64(pem[1]), params, false, ["verify"]); }
      catch { throw new Error(`This key doesn't fit ${alg}.`); }
    }
    return crypto.subtle.verify(params, k, fromBase64(parts[2]), utf8.encode(parts[0] + "." + parts[1]));
  }

  // ---------- times
  /** A time from what was typed: seconds, milliseconds, micro- or nanoseconds since 1970, or a date; null if neither. */
  function parseTime(text) {
    const s = text.trim();
    if (/^-?\d+(\.\d+)?$/.test(s)) {
      const digits = s.replace(/^-|\..*$/g, "").length, n = Number(s);
      const [ms, unit] = digits <= 11 ? [n * 1000, "seconds"] : digits <= 14 ? [n, "milliseconds"] : digits <= 17 ? [n / 1000, "microseconds"] : [n / 1e6, "nanoseconds"];
      return Math.abs(ms) <= 8.64e15 ? { ms: Math.round(ms), unit } : null;
    }
    if (!/\d/.test(s)) return null;
    const ms = Date.parse(s);
    return Number.isNaN(ms) ? null : { ms, unit: "date" };
  }

  // ---------- UUIDs
  const hex = bytes => Array.from(bytes, b => b.toString(16).padStart(2, "0")).join("");
  const dashed = h => `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
  /** A new UUID: version 4 (random) or 7 (starts with the time, so they sort by it). */
  function uuid(version, now = Date.now()) {
    const b = crypto.getRandomValues(new Uint8Array(16));
    if (version === 7) for (let i = 0; i < 6; i++) b[i] = Math.floor(now / 2 ** (8 * (5 - i))) % 256;
    b[6] = (b[6] & 15) | (version << 4); b[8] = (b[8] & 63) | 128;
    return dashed(hex(b));
  }
  /** What a UUID says: {version, ms} (ms: when it was made, for versions 1 and 7), or null when it isn't one. */
  function uuidInfo(text) {
    const s = text.trim().toLowerCase().replace(/^\{|\}$|^urn:uuid:/g, "");
    if (!/^[0-9a-f]{8}-?([0-9a-f]{4}-?){3}[0-9a-f]{12}$/.test(s)) return null;
    const h = s.replace(/-/g, ""), id = dashed(h);
    if (/^0+$/.test(h)) return { id, version: 0, ms: null };
    if (!/[89ab]/.test(h[16])) return { id, version: null, ms: null };
    const version = parseInt(h[12], 16);
    const ms = version === 7 ? parseInt(h.slice(0, 12), 16)
      : version === 1 ? Number((BigInt("0x" + h.slice(13, 16) + h.slice(8, 12) + h.slice(0, 8)) - 122192928000000000n) / 10000n) : null;
    return { id, version, ms };
  }

  // ---------- hashes
  /** MD5, which browsers leave out: for comparing files and old checksums, never for passwords. */
  function md5(bytes) {
    const S = [7, 12, 17, 22, 5, 9, 14, 20, 4, 11, 16, 23, 6, 10, 15, 21];
    const size = ((bytes.length + 8 >> 6) + 1) * 64, data = new Uint8Array(size), view = new DataView(data.buffer);
    data.set(bytes); data[bytes.length] = 128;
    view.setUint32(size - 8, bytes.length * 8 >>> 0, true); view.setUint32(size - 4, Math.floor(bytes.length / 2 ** 29), true);
    let h = [0x67452301, 0xefcdab89, 0x98badcfe, 0x10325476];
    for (let at = 0; at < size; at += 64) {
      let [a, b, c, d] = h;
      for (let i = 0; i < 64; i++) {
        const r = i >> 4;
        const f = r === 0 ? b & c | ~b & d : r === 1 ? d & b | ~d & c : r === 2 ? b ^ c ^ d : c ^ (b | ~d);
        const g = r === 0 ? i : r === 1 ? (5 * i + 1) % 16 : r === 2 ? (3 * i + 5) % 16 : 7 * i % 16;
        const k = Math.floor(Math.abs(Math.sin(i + 1)) * 2 ** 32), s = S[r * 4 + i % 4];
        const x = (a + f + k + view.getUint32(at + g * 4, true)) | 0;
        [a, d, c, b] = [d, c, b, (b + (x << s | x >>> 32 - s)) | 0];
      }
      h = [h[0] + a | 0, h[1] + b | 0, h[2] + c | 0, h[3] + d | 0];
    }
    const out = new Uint8Array(16), v = new DataView(out.buffer);
    h.forEach((x, i) => v.setUint32(i * 4, x >>> 0, true));
    return hex(out);
  }
  /** Every hash of some bytes: [[name, hex]]. */
  async function hashes(bytes) {
    const out = [["MD5", md5(bytes)]];
    for (const n of ["SHA-1", "SHA-256", "SHA-384", "SHA-512"]) out.push([n, hex(new Uint8Array(await crypto.subtle.digest(n, bytes)))]);
    return out;
  }

  // ---------- colours
  /** A colour from hex, rgb() or hsl(), as {r, g, b, a}, or null. */
  function parseColour(text) {
    const s = text.trim().toLowerCase();
    let m = /^#?([0-9a-f]{3,4}|[0-9a-f]{6}|[0-9a-f]{8})$/.exec(s);
    if (m) {
      const h = m[1].length < 6 ? [...m[1]].map(c => c + c).join("") : m[1];
      const [r, g, b, a = 255] = h.match(/../g).map(x => parseInt(x, 16));
      return { r, g, b, a: Math.round(a / 255 * 100) / 100 };
    }
    m = /^(rgb|hsl)a?\(\s*([\d.]+)(?:deg)?[\s,]+([\d.]+)(%?)[\s,]+([\d.]+)(%?)(?:[\s,/]+([\d.]+)(%?))?\s*\)$/.exec(s);
    if (!m) return null;
    const x = Number(m[2]), y = Number(m[3]), z = Number(m[5]), a = m[7] === undefined ? 1 : Number(m[7]) / (m[8] ? 100 : 1);
    if ([x, y, z, a].some(Number.isNaN) || a > 1) return null;
    if (m[1] === "rgb") return x > 255 || y > 255 || z > 255 || m[4] || m[6] ? null : { r: Math.round(x), g: Math.round(y), b: Math.round(z), a };
    if (y > 100 || z > 100) return null;
    const S = y / 100, L = z / 100, f = n => { const k = (n + x / 30) % 12; return Math.round(255 * (L - S * Math.min(L, 1 - L) * Math.max(-1, Math.min(k - 3, 9 - k, 1)))); };
    return { r: f(0), g: f(8), b: f(4), a };
  }
  /** A colour written each way: {hex, rgb, hsl}. */
  function colourText({ r, g, b, a }) {
    const h2 = n => Math.round(n).toString(16).padStart(2, "0").toUpperCase();
    const R = r / 255, G = g / 255, B = b / 255, max = Math.max(R, G, B), min = Math.min(R, G, B), d = max - min, L = (max + min) / 2;
    const S = d === 0 ? 0 : d / (1 - Math.abs(2 * L - 1));
    const H = d === 0 ? 0 : 60 * (max === R ? ((G - B) / d + 6) % 6 : max === G ? (B - R) / d + 2 : (R - G) / d + 4);
    const tail = a < 1 ? ` / ${a}` : "";
    return { hex: "#" + h2(r) + h2(g) + h2(b) + (a < 1 ? h2(a * 255) : ""), rgb: `rgb(${r} ${g} ${b}${tail})`, hsl: `hsl(${Math.round(H) % 360} ${Math.round(S * 100)}% ${Math.round(L * 100)}%${tail})` };
  }
  /** How well two colours read on each other (WCAG): 1 to 21. */
  function contrast(a, b) {
    const lum = c => [c.r, c.g, c.b].map(v => { v /= 255; return v <= .04045 ? v / 12.92 : ((v + .055) / 1.055) ** 2.4; }).reduce((s, v, i) => s + v * [.2126, .7152, .0722][i], 0);
    const [x, y] = [lum(a), lum(b)].sort((p, q) => q - p);
    return (x + .05) / (y + .05);
  }

  return { Num, parseJson, lines, format, diff, encodeText, decodeText, fromBase64, jwt, jwtState, jwtNeeds, jwtVerify, span, parseTime, uuid, uuidInfo, md5, hashes, parseColour, colourText, contrast };
});
