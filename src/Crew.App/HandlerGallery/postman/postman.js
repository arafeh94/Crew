// Postman collections (v2.0, v2.1) read and run as Postman does: the tree of folders and requests, variables
// ({{name}}, nearest scope first), auth passed down from folders, every body kind Crew can send, and the
// pre-request and test scripts with the parts of `pm` collections use most. Pure logic: the page (index.html) sends
// what this builds through Crew (CrewHandler.http) and shows what comes back. Tested by tests/handlers/postman.test.js.
(function (root, make) {
  const api = make();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.CrewPostman = api;
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  const METHODS = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

  // ---------------------------------------------------------------- reading a collection

  /** Variables as Postman writes them ([{key, value, disabled}]): a Map of the enabled ones. */
  function varMap(list) {
    const m = new Map();
    for (const v of Array.isArray(list) ? list : []) {
      if (!v || typeof v !== "object" || v.disabled) continue;
      const key = v.key != null ? String(v.key) : v.id != null ? String(v.id) : "";
      if (key) m.set(key, v.value == null ? "" : typeof v.value === "string" ? v.value : JSON.stringify(v.value));
    }
    return m;
  }

  /** A script ("exec": a string or lines) of an item's events: "prerequest" or "test". */
  function scriptOf(events, listen) {
    for (const e of Array.isArray(events) ? events : []) {
      if (!e || e.listen !== listen || !e.script || e.disabled) continue;
      const exec = e.script.exec;
      const code = Array.isArray(exec) ? exec.join("\n") : typeof exec === "string" ? exec : "";
      if (code.trim()) return code;
    }
    return "";
  }

  /**
   * The collection in a file's text: {name, description, variables (Map), auth, prerequest, test, items}, each item a
   * folder {id, name, folder: true, items, auth, prerequest, test, parent} or a request {id, name, request, prerequest,
   * test, parent, raw}; ids are their place ("0", "0/2"), so they stay the same when the text is read again. `raw` is
   * the item's own object in `doc` (edits change it, then `serialize` gives the file's new text). Throws with why when
   * it isn't a Postman collection Crew reads.
   */
  function parse(text) {
    let doc;
    try { doc = JSON.parse(String(text)); }
    catch (e) { throw new Error(`It isn't JSON: ${e.message}`); }
    if (!doc || typeof doc !== "object") throw new Error("It isn't a Postman collection.");
    if (doc.collection && typeof doc.collection === "object" && doc.collection.info) doc = doc.collection; // the API's export
    if (Array.isArray(doc.requests) && !doc.item) throw new Error("It's a Postman v1 collection: export it again from Postman as v2.1.");
    if (!doc.info || !Array.isArray(doc.item)) {
      if (doc.values && Array.isArray(doc.values)) throw new Error("It's a Postman environment, not a collection: open the collection; its environments are offered there.");
      throw new Error("It isn't a Postman collection: there's no \"info\" and \"item\".");
    }
    const top = {
      doc,
      name: str(doc.info.name) || "Collection",
      description: describe(doc.info.description),
      variables: varMap(doc.variable),
      auth: doc.auth || null,
      prerequest: scriptOf(doc.event, "prerequest"),
      test: scriptOf(doc.event, "test"),
      items: [],
    };
    function walk(list, parent, into, at) {
      list.forEach((it, i) => {
        if (!it || typeof it !== "object") return;
        const base = { id: at + i, name: str(it.name) || (it.request ? "Request" : "Folder"), description: describe(it.description),
          prerequest: scriptOf(it.event, "prerequest"), test: scriptOf(it.event, "test"), parent, raw: it };
        if (Array.isArray(it.item)) {
          const folder = { ...base, folder: true, auth: it.auth || null, items: [] };
          into.push(folder);
          walk(it.item, folder, folder.items, `${at}${i}/`);
        } else {
          if (typeof it.request === "string") it.request = { method: "GET", url: it.request };
          if (!it.request || typeof it.request !== "object") it.request = { method: "GET", url: "" };
          into.push({ ...base, request: it.request });
        }
      });
    }
    walk(doc.item, null, top.items, "");
    return top;
  }

  function str(v) { return v == null ? "" : String(v); }
  function describe(d) { return typeof d === "string" ? d : d && typeof d.content === "string" ? d.content : ""; }

  /** Every request under a folder (or the whole collection), in order, as Postman's runner takes them. */
  function requests(items) {
    const out = [];
    (function go(list) { for (const it of list) it.folder ? go(it.items) : out.push(it); })(items || []);
    return out;
  }

  /** The folders from the top down to an item (not the item itself). */
  function chain(item) {
    const up = [];
    for (let p = item && item.parent; p; p = p.parent) up.unshift(p);
    return up;
  }

  /** The request's method, upper case (GET when it has none). */
  function methodOf(request) {
    const m = str(request && request.method).trim().toUpperCase();
    return m || "GET";
  }

  // ---------------------------------------------------------------- variables

  /**
   * A place to look names up, nearest first (Postman's order): the script's own (pm.variables), the data row, the
   * environment, the collection's, the globals. Each a Map; `set` writes the nearest one, local.
   */
  function scopes(parts) {
    const s = {
      local: parts.local || new Map(),
      data: parts.data || new Map(),
      environment: parts.environment || new Map(),
      collection: parts.collection || new Map(),
      globals: parts.globals || new Map(),
    };
    s.get = (name) => {
      for (const k of ["local", "data", "environment", "collection", "globals"]) if (s[k].has(name)) return s[k].get(name);
      return undefined;
    };
    return s;
  }

  let counter = 0;
  /** Postman's dynamic variables ({{$guid}}…): a fresh value each time. */
  function dynamic(name) {
    const r = (n) => Math.floor(Math.random() * n);
    switch (name) {
      case "$guid": case "$randomUUID": return uuid();
      case "$timestamp": return String(Math.floor(Date.now() / 1000));
      case "$isoTimestamp": return new Date().toISOString();
      case "$randomInt": return String(r(1001));
      case "$randomBoolean": return String(r(2) === 1);
      case "$randomAlphaNumeric": return "abcdefghijklmnopqrstuvwxyz0123456789"[r(36)];
      case "$randomEmail": return `user${Date.now() % 100000}${++counter}@example.com`;
      case "$randomFirstName": return ["Ali", "Sara", "Omar", "Lina", "Sam", "Maya"][r(6)];
      case "$randomLastName": return ["Haddad", "Khoury", "Nasser", "Saleh", "Ward", "Fares"][r(6)];
      case "$randomFullName": return `${dynamic("$randomFirstName")} ${dynamic("$randomLastName")}`;
      case "$randomColor": return ["red", "green", "blue", "orange", "purple"][r(5)];
      case "$randomPrice": return (r(100000) / 100).toFixed(2);
      default: return undefined;
    }
  }

  function uuid() {
    if (typeof crypto !== "undefined" && crypto.randomUUID) return crypto.randomUUID();
    return "xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx".replace(/[xy]/g, (c) => {
      const v = Math.floor(Math.random() * 16);
      return (c === "x" ? v : (v & 3) | 8).toString(16);
    });
  }

  /**
   * {{name}} replaced from the scopes (several rounds, for a value that names another); a name nobody has stays as
   * written, and is listed in `missing` when given.
   */
  function resolve(text, s, missing) {
    let out = str(text);
    for (let round = 0; round < 5 && out.includes("{{"); round++) {
      const next = out.replace(/\{\{\s*([^{}]+?)\s*\}\}/g, (whole, name) => {
        const v = name.startsWith("$") ? dynamic(name) : s.get(name);
        if (v === undefined) {
          if (missing && round === 0 && !missing.includes(name)) missing.push(name);
          return whole;
        }
        return str(v);
      });
      if (next === out) break;
      out = next;
    }
    return out;
  }

  /** The {{names}} a text uses (not $dynamic ones). */
  function usedNames(text) {
    const names = [];
    for (const m of str(text).matchAll(/\{\{\s*([^{}$][^{}]*?)\s*\}\}/g)) if (!names.includes(m[1])) names.push(m[1]);
    return names;
  }

  // ---------------------------------------------------------------- the request to send

  /** The URL as written (its "raw", else put together from its parts), with enabled query parameters. */
  function rawUrl(url) {
    if (typeof url === "string") return url;
    if (!url || typeof url !== "object") return "";
    if (typeof url.raw === "string" && url.raw) {
      // Postman keeps "raw" and the parts in step; a disabled parameter is only in the parts, so take it out of raw.
      const off = (Array.isArray(url.query) ? url.query : []).filter((q) => q && q.disabled && q.key);
      if (!off.length) return url.raw;
      const [base, query = ""] = url.raw.split(/\?(.*)/s);
      const kept = query.split("&").filter((p) => p && !off.some((q) => p === `${q.key}=${q.value ?? ""}` || p === q.key));
      return kept.length ? `${base}?${kept.join("&")}` : base;
    }
    const host = Array.isArray(url.host) ? url.host.join(".") : str(url.host);
    const path = Array.isArray(url.path) ? url.path.map((p) => (typeof p === "string" ? p : str(p && p.value))).join("/") : str(url.path);
    const query = (Array.isArray(url.query) ? url.query : []).filter((q) => q && !q.disabled && q.key != null)
      .map((q) => (q.value == null ? q.key : `${q.key}=${q.value}`)).join("&");
    const port = url.port ? `:${url.port}` : "";
    const scheme = url.protocol ? `${url.protocol}://` : "";
    return `${scheme}${host}${port}${path ? "/" + path : ""}${query ? "?" + query : ""}`;
  }

  /** Path variables (:id) filled from the URL's "variable" list. */
  function pathVars(url, text, s) {
    const vars = url && typeof url === "object" && Array.isArray(url.variable) ? url.variable : [];
    if (!vars.length) return text;
    const [base, rest] = text.split(/(\?.*)/s);
    const filled = base.replace(/(^|\/):([A-Za-z_][\w-]*)/g, (whole, slash, name) => {
      const v = vars.find((x) => x && x.key === name);
      return v && v.value != null ? slash + encodeURIComponent(resolve(v.value, s)) : whole;
    });
    return filled + (rest || "");
  }

  /** The address to send: variables filled, a scheme added when it has none (Postman sends http://). */
  function urlOf(request, s, missing) {
    let u = resolve(rawUrl(request.url), s, missing).trim();
    u = pathVars(request.url, u, s);
    if (u && !/^[a-z][a-z0-9+.-]*:\/\//i.test(u)) u = "http://" + u;
    // Spaces and the like as a browser would send them; what's already %-escaped stays, and so does a {{name}} nobody set.
    return u.replace(/[ "<>\\^`|]/g, (c) => encodeURIComponent(c));
  }

  /** The auth that applies: the request's own, else its folders' (nearest), else the collection's; "noauth" stops. */
  function authOf(item, collection) {
    const own = item.request && item.request.auth;
    if (own && own.type !== "inherit") return own.type === "noauth" ? null : own;
    const folders = chain(item).reverse();
    for (const f of folders) if (f.auth && f.auth.type !== "inherit") return f.auth.type === "noauth" ? null : f.auth;
    const c = collection && collection.auth;
    return c && c.type !== "noauth" && c.type !== "inherit" ? c : null;
  }

  /** An auth's settings ({key, value} list, or the v2.0 object) as a plain lookup. */
  function authValues(auth) {
    const list = auth && auth[auth.type];
    if (Array.isArray(list)) return Object.fromEntries(list.filter((x) => x && x.key).map((x) => [x.key, x.value]));
    return list && typeof list === "object" ? list : {};
  }

  function base64(text) {
    const bytes = new TextEncoder().encode(text);
    let s = "";
    for (const b of bytes) s += String.fromCharCode(b);
    return btoa(s);
  }

  const RAW_TYPES = { json: "application/json", xml: "application/xml", html: "text/html", javascript: "application/javascript", text: "text/plain" };

  /**
   * What to send for an item: {method, url, headers: [{key, value}], body (text) or body64, warnings, missing (names
   * no scope has)}. Headers: the request's enabled ones, then what its auth and body add unless it set them itself.
   */
  function build(item, collection, s) {
    const r = item.request;
    const missing = [];
    const warnings = [];
    const headers = [];
    for (const h of Array.isArray(r.header) ? r.header : []) {
      if (!h || h.disabled || !h.key) continue;
      headers.push({ key: resolve(h.key, s, missing), value: resolve(h.value, s, missing) });
    }
    const has = (name) => headers.some((h) => h.key.toLowerCase() === name.toLowerCase());
    let url = urlOf(r, s, missing);

    const auth = authOf(item, collection);
    if (auth) {
      const a = authValues(auth);
      const v = (k) => resolve(a[k] == null ? "" : a[k], s, missing);
      if (auth.type === "bearer") { if (!has("Authorization")) headers.push({ key: "Authorization", value: `Bearer ${v("token")}` }); }
      else if (auth.type === "basic") { if (!has("Authorization")) headers.push({ key: "Authorization", value: "Basic " + base64(`${v("username")}:${v("password")}`) }); }
      else if (auth.type === "apikey") {
        const key = v("key") || "x-api-key", value = v("value");
        if (a.in === "query") url += (url.includes("?") ? "&" : "?") + `${encodeURIComponent(key)}=${encodeURIComponent(value)}`;
        else if (!has(key)) headers.push({ key, value });
      } else warnings.push(`Its auth (${auth.type}) isn't one Crew adds: set the header yourself.`);
    }

    const out = { method: methodOf(r), url, headers, warnings, missing };
    const body = r.body;
    if (body && !body.disabled && body.mode) {
      switch (body.mode) {
        case "raw": {
          out.body = resolve(body.raw, s, missing);
          const lang = body.options && body.options.raw && body.options.raw.language;
          if (!has("Content-Type") && out.body) headers.push({ key: "Content-Type", value: RAW_TYPES[lang] || (lang ? "text/plain" : guessType(out.body)) });
          break;
        }
        case "urlencoded": {
          out.body = (body.urlencoded || []).filter((p) => p && !p.disabled && p.key)
            .map((p) => `${encodeURIComponent(resolve(p.key, s, missing))}=${encodeURIComponent(resolve(p.value, s, missing))}`).join("&");
          if (!has("Content-Type")) headers.push({ key: "Content-Type", value: "application/x-www-form-urlencoded" });
          break;
        }
        case "formdata": {
          const boundary = "----CrewFormBoundary" + Math.random().toString(16).slice(2);
          let text = "";
          for (const p of body.formdata || []) {
            if (!p || p.disabled || !p.key) continue;
            if (p.type === "file") { warnings.push(`The file field "${p.key}" isn't sent: Crew sends text fields only.`); continue; }
            text += `--${boundary}\r\nContent-Disposition: form-data; name="${resolve(p.key, s, missing).replace(/"/g, "%22")}"\r\n`;
            if (p.contentType) text += `Content-Type: ${p.contentType}\r\n`;
            text += `\r\n${resolve(p.value, s, missing)}\r\n`;
          }
          out.body = text + `--${boundary}--\r\n`;
          headers.push({ key: "Content-Type", value: `multipart/form-data; boundary=${boundary}` });
          break;
        }
        case "graphql": {
          const g = body.graphql || {};
          let variables = {};
          try { variables = g.variables ? JSON.parse(resolve(g.variables, s, missing)) : {}; }
          catch { warnings.push("The GraphQL variables aren't JSON: sent without them."); }
          out.body = JSON.stringify({ query: resolve(g.query, s, missing), variables });
          if (!has("Content-Type")) headers.push({ key: "Content-Type", value: "application/json" });
          break;
        }
        case "file": warnings.push("A file as the body isn't sent: Crew sends text bodies only."); break;
        default: warnings.push(`A "${body.mode}" body isn't one Crew sends.`);
      }
    }
    return out;
  }

  function guessType(text) {
    const t = text.trim();
    if ((t.startsWith("{") && t.endsWith("}")) || (t.startsWith("[") && t.endsWith("]"))) return "application/json";
    if (t.startsWith("<")) return "application/xml";
    return "text/plain";
  }

  // ---------------------------------------------------------------- scripts (pm)

  function typeOf(v) {
    if (v === null) return "null";
    if (Array.isArray(v)) return "array";
    return typeof v;
  }

  function same(a, b) {
    if (a === b) return true;
    if (typeof a !== "object" || typeof b !== "object" || !a || !b) return Number.isNaN(a) && Number.isNaN(b);
    if (Array.isArray(a) !== Array.isArray(b)) return false;
    const ka = Object.keys(a), kb = Object.keys(b);
    return ka.length === kb.length && ka.every((k) => same(a[k], b[k]));
  }

  function show(v) {
    try { return typeof v === "string" ? JSON.stringify(v) : JSON.stringify(v) ?? String(v); } catch { return String(v); }
  }

  /** chai's expect, the parts Postman's tests use: to.equal, eql, include, property, have.status… with .not. */
  function expect(actual, label) {
    let negate = false, deep = false;
    const check = (ok, said) => {
      if (negate ? ok : !ok) throw new Error(`${label ? label + ": " : ""}expected ${show(actual)} ${negate ? "not " : ""}${said}`);
      return chainer;
    };
    const chainer = {};
    for (const word of ["to", "be", "been", "is", "that", "which", "and", "has", "have", "with", "at", "of", "same", "does", "still", "also"])
      Object.defineProperty(chainer, word, { get: () => chainer });
    Object.defineProperty(chainer, "not", { get: () => { negate = !negate; return chainer; } });
    Object.defineProperty(chainer, "deep", { get: () => { deep = true; return chainer; } });
    const equal = (v) => check(deep ? same(actual, v) : actual === v || (Number.isNaN(actual) && Number.isNaN(v)), `to ${deep ? "deeply " : ""}equal ${show(v)}`);
    Object.assign(chainer, {
      equal, equals: equal, eq: equal,
      eql: (v) => check(same(actual, v), `to deeply equal ${show(v)}`),
      a: (t) => check(typeOf(actual) === String(t).toLowerCase(), `to be a ${t}`),
      an: (t) => check(typeOf(actual) === String(t).toLowerCase(), `to be an ${t}`),
      include: (v) => check(includes(actual, v), `to include ${show(v)}`),
      includes: (v) => check(includes(actual, v), `to include ${show(v)}`),
      contain: (v) => check(includes(actual, v), `to contain ${show(v)}`),
      contains: (v) => check(includes(actual, v), `to contain ${show(v)}`),
      property: (name, ...value) => {
        const has = actual != null && Object(actual)[name] !== undefined;
        check(has && (!value.length || same(Object(actual)[name], value[0])), `to have property ${show(name)}${value.length ? " of " + show(value[0]) : ""}`);
        return value.length ? chainer : expect(has ? Object(actual)[name] : undefined, label);
      },
      lengthOf: (n) => check(actual != null && actual.length === n, `to have length ${n}`),
      length: (n) => check(actual != null && actual.length === n, `to have length ${n}`),
      above: (n) => check(actual > n, `to be above ${n}`),
      gt: (n) => check(actual > n, `to be above ${n}`),
      below: (n) => check(actual < n, `to be below ${n}`),
      lt: (n) => check(actual < n, `to be below ${n}`),
      least: (n) => check(actual >= n, `to be at least ${n}`),
      gte: (n) => check(actual >= n, `to be at least ${n}`),
      most: (n) => check(actual <= n, `to be at most ${n}`),
      lte: (n) => check(actual <= n, `to be at most ${n}`),
      within: (a, b) => check(actual >= a && actual <= b, `to be within ${a}..${b}`),
      match: (re) => check(re instanceof RegExp && re.test(String(actual)), `to match ${re}`),
      oneOf: (list) => check(Array.isArray(list) && list.some((x) => same(x, actual)), `to be one of ${show(list)}`),
      keys: (...k) => {
        const want = k.flat();
        check(actual && typeof actual === "object" && want.every((x) => x in actual), `to have keys ${show(want)}`);
        return chainer;
      },
      instanceOf: (t) => check(actual instanceof t, `to be an instance of ${t && t.name}`),
    });
    for (const [word, test, said] of [
      ["true", (v) => v === true, "to be true"], ["false", (v) => v === false, "to be false"], ["ok", (v) => !!v, "to be truthy"],
      ["null", (v) => v === null, "to be null"], ["undefined", (v) => v === undefined, "to be undefined"],
      ["exist", (v) => v != null, "to exist"], ["NaN", (v) => Number.isNaN(v), "to be NaN"],
      ["empty", (v) => v != null && (typeof v === "object" && !Array.isArray(v) ? Object.keys(v).length === 0 : v.length === 0), "to be empty"],
    ]) Object.defineProperty(chainer, word, { get: () => check(test(actual), said) });
    return chainer;
  }

  function includes(hay, needle) {
    if (typeof hay === "string") return hay.includes(String(needle));
    if (Array.isArray(hay)) return hay.some((x) => same(x, needle));
    if (hay && typeof hay === "object" && needle && typeof needle === "object") return Object.keys(needle).every((k) => same(hay[k], needle[k]));
    return false;
  }

  /** A scope's face in scripts (pm.environment…): get, set, unset, has, clear, toObject, replaceIn. */
  function face(map, s, onSet) {
    return {
      get: (k) => map.get(String(k)),
      set: (k, v) => { map.set(String(k), v == null ? "" : typeof v === "string" ? v : typeof v === "object" ? JSON.stringify(v) : String(v)); onSet && onSet(); },
      unset: (k) => { map.delete(String(k)); onSet && onSet(); },
      has: (k) => map.has(String(k)),
      clear: () => { map.clear(); onSet && onSet(); },
      toObject: () => Object.fromEntries(map),
      replaceIn: (t) => resolve(t, s),
    };
  }

  /** A header list's face (pm.request.headers, pm.response.headers): get, has, add, upsert, remove, all. */
  function headerFace(list) {
    const find = (k) => list.findIndex((h) => h.key.toLowerCase() === String(k).toLowerCase());
    return {
      get: (k) => (find(k) >= 0 ? list[find(k)].value : undefined),
      has: (k) => find(k) >= 0,
      add: (h) => { if (h && h.key) list.push({ key: String(h.key), value: str(h.value) }); },
      upsert: (h) => { if (!h || !h.key) return; const i = find(h.key); if (i >= 0) list[i].value = str(h.value); else list.push({ key: String(h.key), value: str(h.value) }); },
      remove: (k) => { const i = find(k); if (i >= 0) list.splice(i, 1); },
      all: () => list.map((h) => ({ ...h })),
      toObject: () => Object.fromEntries(list.map((h) => [h.key, h.value])),
      each: (fn) => list.forEach((h) => fn(h)),
    };
  }

  /**
   * Runs one script with `pm`: ctx {s (scopes), name, event ("prerequest" | "test"), call (the request being sent,
   * changed in place by a pre-request script), response ({status, reason, headers, text, ms, size})}. Returns
   * {tests: [{name, ok, error}], logs: [text], error}: a script that throws stops there, its error kept.
   */
  function run(code, ctx) {
    const tests = [], logs = [];
    const s = ctx.s;
    const call = ctx.call || { method: "GET", url: "", headers: [] };
    const out = (level) => (...a) => logs.push((level ? level + ": " : "") + a.map((x) => (typeof x === "string" ? x : show(x))).join(" "));
    const consoleFace = { log: out(""), info: out(""), warn: out("warn"), error: out("error"), debug: out("") };
    const pmRequest = {
      get url() { return call.url; },
      set url(v) { call.url = str(v); },
      get method() { return call.method; },
      set method(v) { call.method = str(v).toUpperCase(); },
      headers: headerFace(call.headers),
      get body() { return { raw: call.body, mode: "raw", toString: () => str(call.body) }; },
      addHeader: (h) => headerFace(call.headers).add(h),
      removeHeader: (k) => headerFace(call.headers).remove(k),
    };
    const resp = ctx.response;
    let json;
    const pmResponse = resp && {
      code: resp.status,
      status: resp.reason,
      responseTime: resp.ms,
      responseSize: resp.size,
      headers: headerFace(resp.headers.map((h) => ({ ...h }))),
      text: () => resp.text,
      json: () => {
        if (json === undefined) {
          try { json = JSON.parse(resp.text); } catch (e) { throw new Error(`The response isn't JSON: ${e.message}`); }
        }
        return json;
      },
      get to() {
        return {
          have: {
            status: (want) => {
              if (typeof want === "number" ? resp.status !== want : resp.reason.toLowerCase() !== String(want).toLowerCase())
                throw new Error(`expected response to have status ${want} but got ${resp.status}`);
            },
            header: (k, v) => {
              const got = pmResponse.headers.get(k);
              if (got === undefined || (v !== undefined && got !== v)) throw new Error(`expected response to have header ${k}${v !== undefined ? ` = ${v}` : ""}`);
            },
            jsonBody: (path) => { const j = pmResponse.json(); if (path && j?.[path] === undefined) throw new Error(`expected JSON body to have ${path}`); },
            body: (b) => { if (b !== undefined && resp.text !== b) throw new Error("expected the body to match"); },
          },
          get be() {
            const range = (lo, hi, said) => { if (resp.status < lo || resp.status > hi) throw new Error(`expected response to be ${said} but got ${resp.status}`); };
            return {
              get ok() { return range(200, 299, "ok"); },
              get success() { return range(200, 299, "a success"); },
              get clientError() { return range(400, 499, "a client error"); },
              get serverError() { return range(500, 599, "a server error"); },
              get notFound() { return range(404, 404, "not found"); },
              get json() { pmResponse.json(); return true; },
            };
          },
          get not() { return { be: { get error() { if (resp.status >= 400) throw new Error(`expected no error but got ${resp.status}`); } } }; },
        };
      },
    };
    const vars = face(s.local, s);
    vars.get = (k) => s.get(String(k));
    const pm = {
      info: { requestName: ctx.name || "", eventName: ctx.event, iteration: 0, iterationCount: 1, requestId: ctx.id || "" },
      environment: face(s.environment, s, ctx.onChange),
      collectionVariables: face(s.collection, s, ctx.onChange),
      globals: face(s.globals, s, ctx.onChange),
      variables: vars,
      iterationData: face(s.data, s),
      request: pmRequest,
      response: pmResponse,
      test: (name, fn) => {
        try {
          if (typeof fn === "function") fn();
          tests.push({ name: str(name), ok: true });
        } catch (e) {
          tests.push({ name: str(name), ok: false, error: e && e.message ? e.message : String(e) });
        }
      },
      expect,
      sendRequest: () => { throw new Error("pm.sendRequest isn't supported in Crew yet."); },
      setNextRequest: (name) => { ctx.next = name; },
      execution: { setNextRequest: (name) => { ctx.next = name; }, skipRequest: () => { ctx.skip = true; } },
    };
    pm.test.skip = (name) => tests.push({ name: str(name), ok: true, skipped: true });
    const legacyTests = {};
    const postman = {
      setEnvironmentVariable: (k, v) => pm.environment.set(k, v), getEnvironmentVariable: (k) => pm.environment.get(k),
      clearEnvironmentVariable: (k) => pm.environment.unset(k), setGlobalVariable: (k, v) => pm.globals.set(k, v),
      getGlobalVariable: (k) => pm.globals.get(k), setNextRequest: pm.setNextRequest,
    };
    const requireFace = (name) => {
      if (name === "chai") return { expect };
      throw new Error(`require("${name}") isn't available in Crew's scripts.`);
    };
    let error = null;
    try {
      // eslint-disable-next-line no-new-func
      const fn = new Function("pm", "console", "postman", "tests", "responseBody", "responseCode", "responseTime", "responseHeaders", "require", "request",
        `"use strict";\n${code}`);
      fn(pm, consoleFace, postman, legacyTests, resp ? resp.text : undefined, resp ? { code: resp.status, name: resp.reason } : undefined,
        resp ? resp.ms : undefined, resp ? Object.fromEntries(resp.headers.map((h) => [h.key, h.value])) : undefined, requireFace,
        { url: call.url, method: call.method, headers: Object.fromEntries(call.headers.map((h) => [h.key, h.value])) });
    } catch (e) {
      error = e && e.message ? e.message : String(e);
    }
    for (const [name, ok] of Object.entries(legacyTests)) tests.push({ name, ok: !!ok, error: ok ? undefined : "false" });
    return { tests, logs, error };
  }

  /** The pre-request scripts that run before an item (collection's, its folders', its own), or its test scripts. */
  function scripts(item, collection, event) {
    return [collection[event], ...chain(item).map((f) => f[event]), item[event]].filter((c) => c && c.trim());
  }

  // ---------------------------------------------------------------- environments

  /** A Postman environment (or globals) file: {name, values (Map), path} or null when it isn't one. */
  function environment(text, path) {
    try {
      const d = JSON.parse(text);
      if (!d || !Array.isArray(d.values)) return null;
      const name = str(d.name) || str(path).split("/").pop().replace(/\.postman_(environment|globals)\.json$/i, "");
      return { name, values: varMap(d.values.map((v) => (v && v.enabled === false ? { ...v, disabled: true } : v))), path, globals: /\.postman_globals\.json$/i.test(str(path)) };
    } catch {
      return null;
    }
  }

  // ---------------------------------------------------------------- showing a response

  /** A response body's kind for showing it: json, xml, html, image, text or binary. */
  function kindOf(contentType, bytes) {
    const t = str(contentType).toLowerCase();
    if (t.includes("json")) return "json";
    if (t.startsWith("image/")) return "image";
    if (t.includes("html")) return "html";
    if (t.includes("xml")) return "xml";
    if (t.startsWith("text/") || t.includes("javascript") || t.includes("x-www-form-urlencoded")) return "text";
    if (bytes) {
      const n = Math.min(bytes.length, 512);
      let odd = 0;
      for (let i = 0; i < n; i++) if (bytes[i] === 0 || (bytes[i] < 9)) odd++;
      if (odd === 0) {
        const head = new TextDecoder().decode(bytes.subarray(0, 64)).trim();
        return head.startsWith("{") || head.startsWith("[") ? "json" : head.startsWith("<") ? "xml" : "text";
      }
    }
    return "binary";
  }

  /** "1.2 KB", "340 B". */
  function size(n) {
    if (!(n >= 0)) return "";
    if (n < 1024) return `${n} B`;
    if (n < 1024 * 1024) return `${(n / 1024).toFixed(n < 10240 ? 1 : 0)} KB`;
    return `${(n / 1048576).toFixed(1)} MB`;
  }

  /** "245 ms", "1.4 s". */
  function time(ms) {
    if (!(ms >= 0)) return "";
    return ms < 1000 ? `${Math.round(ms)} ms` : `${(ms / 1000).toFixed(ms < 10000 ? 2 : 1)} s`;
  }

  // ---------------------------------------------------------------- editing (the page's fields, written back to the file)

  /** The file's indent ("\t", 2 or 4 spaces), so an edit keeps how it was written. */
  function indentOf(text) {
    const m = /\n([ \t]+)"/.exec(str(text));
    return !m ? 2 : m[1].startsWith("\t") ? "\t" : Math.min(m[1].length, 8);
  }

  /** The collection's text after an edit, written as the file was (its indent, its line ends, a last line end or not). */
  function serialize(collection, text) {
    text = str(text);
    const out = JSON.stringify(collection.doc, null, indentOf(text));
    const end = /\r?\n\s*$/.test(text) ? "\n" : "";
    return /\r\n/.test(text) ? (out + end).replace(/\n/g, "\r\n") : out + end;
  }

  /**
   * A URL object as Postman writes it from the address typed ({raw, protocol, host, port, path, query, variable}):
   * disabled parameters and path variables' values kept from the old one.
   */
  function urlObject(raw, old) {
    raw = str(raw);
    const o = { raw };
    const oldQuery = old && typeof old === "object" && Array.isArray(old.query) ? old.query : [];
    const oldVars = old && typeof old === "object" && Array.isArray(old.variable) ? old.variable : [];
    const [base, query] = raw.split(/\?(.*)/s);
    let rest = base;
    const scheme = /^([a-z][a-z0-9+.-]*):\/\//i.exec(rest);
    if (scheme) { o.protocol = scheme[1]; rest = rest.slice(scheme[0].length); }
    const slash = rest.indexOf("/");
    let host = slash < 0 ? rest : rest.slice(0, slash);
    const path = slash < 0 ? "" : rest.slice(slash + 1);
    const port = /:(\d+|\{\{[^}]+\}\})$/.exec(host);
    if (port) { o.port = port[1]; host = host.slice(0, -port[0].length); }
    o.host = host ? (/^\{\{[^}]+\}\}$/.test(host) ? [host] : host.split(".")) : [];
    o.path = path ? path.split("/") : [];
    const q = query === undefined ? [] : query.split("&").filter((p) => p !== "").map((p) => {
      const eq = p.indexOf("=");
      return eq < 0 ? { key: p, value: null } : { key: p.slice(0, eq), value: p.slice(eq + 1) };
    });
    o.query = [...q, ...oldQuery.filter((x) => x && x.disabled)];
    if (!o.query.length) delete o.query;
    const names = o.path.filter((p) => p.startsWith(":")).map((p) => p.slice(1));
    if (names.length) o.variable = names.map((key) => oldVars.find((v) => v && v.key === key) || { key, value: "" });
    return o;
  }

  /** The query parameters an item's URL has (disabled ones too): [{key, value, disabled}]. */
  function queryOf(url) {
    if (url && typeof url === "object" && Array.isArray(url.query)) return url.query.filter((q) => q && q.key != null).map((q) => ({ key: str(q.key), value: str(q.value), disabled: !!q.disabled }));
    const query = rawUrl(url).split(/\?(.*)/s)[1];
    return query ? query.split("&").filter(Boolean).map((p) => { const eq = p.indexOf("="); return eq < 0 ? { key: p, value: "" } : { key: p.slice(0, eq), value: p.slice(eq + 1) }; }) : [];
  }

  /** The URL with these query parameters (the Params table edited): raw rebuilt from them. */
  function withQuery(url, params) {
    const raw = rawUrl(url).split("?")[0];
    const on = params.filter((p) => p.key && !p.disabled).map((p) => (p.value === "" ? p.key : `${p.key}=${p.value}`)).join("&");
    const o = urlObject(on ? `${raw}?${on}` : raw, url);
    const off = params.filter((p) => p.key && p.disabled).map((p) => ({ key: p.key, value: p.value, disabled: true }));
    o.query = [...(o.query || []).filter((x) => !x.disabled), ...off];
    if (!o.query.length) delete o.query;
    return o;
  }

  // ---------------------------------------------------------------- cURL

  function shellQuote(s) { return "'" + str(s).replace(/'/g, "'\\''") + "'"; }

  /** A built request (build's output) as a cURL command, one option a line. */
  function curl(b) {
    const lines = [`curl --location${b.method === "GET" && b.body == null ? "" : ` --request ${b.method}`} ${shellQuote(b.url)}`];
    for (const h of b.headers) lines.push(`--header ${shellQuote(`${h.key}: ${h.value}`)}`);
    if (b.body != null && b.body !== "") lines.push(`--data-raw ${shellQuote(b.body)}`);
    return lines.join(" \\\n  ");
  }

  // ---------------------------------------------------------------- one request, start to end

  /**
   * Sends an item as Postman does: the pre-request scripts (collection's, folders', its own) with pm.request open to
   * change, its variables filled, `send(built)` (Crew's http), then the test scripts. Returns {built, response, tests,
   * logs, errors, next, skipped}. `s` keeps what the scripts set, for the next request.
   */
  async function execute(item, collection, s, send, opts) {
    const r = item.request;
    const logs = [], tests = [], errors = [];
    const enabled = (Array.isArray(r.header) ? r.header : []).filter((h) => h && !h.disabled && h.key).map((h) => ({ key: str(h.key), value: str(h.value) }));
    const original = rawUrl(r.url);
    const draft = { method: methodOf(r), url: original, headers: enabled.map((h) => ({ ...h })), body: r.body && r.body.mode === "raw" ? r.body.raw : undefined };
    const ctx = { s, name: item.name, id: item.id, event: "prerequest", call: draft, onChange: opts && opts.onChange };
    for (const code of scripts(item, collection, "prerequest")) {
      const o = run(code, ctx);
      logs.push(...o.logs);
      tests.push(...o.tests);
      if (o.error) errors.push(`Pre-request script: ${o.error}`);
    }
    if (ctx.skip) return { built: null, response: null, tests, logs, errors, skipped: true, next: ctx.next };
    const changed = { ...r, method: draft.method, header: draft.headers, url: draft.url === original ? r.url : draft.url };
    if (draft.body !== undefined && r.body && r.body.mode === "raw" && draft.body !== r.body.raw) changed.body = { ...r.body, raw: str(draft.body) };
    const built = build({ ...item, request: changed }, collection, s);
    let response = null;
    try {
      response = await send(built);
    } catch (e) {
      errors.push(e && e.message ? e.message : String(e));
    }
    if (response && response.error) { errors.push(response.error); response = null; }
    if (response) {
      ctx.event = "test";
      ctx.response = response;
      ctx.call = { method: built.method, url: built.url, headers: built.headers.map((h) => ({ ...h })), body: built.body };
      for (const code of scripts(item, collection, "test")) {
        const o = run(code, ctx);
        logs.push(...o.logs);
        tests.push(...o.tests);
        if (o.error) errors.push(`Test script: ${o.error}`);
      }
    }
    return { built, response, tests, logs, errors, next: ctx.next };
  }

  // ---------------------------------------------------------------- the tree's edits (on the collection's JSON)

  /** The list an id's item sits in ("" the collection's), and its place there. Ids are places: "0/2" is folder 0's item 2. */
  function placeOf(id) {
    const k = id.lastIndexOf("/");
    return { parent: k < 0 ? "" : id.slice(0, k), index: Number(id.slice(k + 1)) };
  }

  function listAt(doc, parent) {
    let list = doc.item;
    if (parent === "") return list;
    for (const i of parent.split("/")) {
      const f = list[Number(i)];
      if (!f || !Array.isArray(f.item)) throw new Error("No such folder.");
      list = f.item;
    }
    return list;
  }

  /** Where an item of the collection is now (its id), or null. */
  function idOf(doc, item) {
    let found = null;
    (function go(list, at) {
      list.forEach((it, i) => {
        if (found !== null) return;
        if (it === item) found = at + i;
        else if (it && Array.isArray(it.item)) go(it.item, `${at}${i}/`);
      });
    })(doc.item, "");
    return found;
  }

  /** Renames an item ("" renames the collection). */
  function rename(doc, id, name) {
    if (id === "") { doc.info.name = name; return; }
    const { parent, index } = placeOf(id);
    listAt(doc, parent)[index].name = name;
  }

  /** Takes an item out; returns it. */
  function removeItem(doc, id) {
    const { parent, index } = placeOf(id);
    return listAt(doc, parent).splice(index, 1)[0];
  }

  /** Postman's own ids out of a copy, so the copy is a new item to Postman too. */
  function withoutIds(o) {
    if (Array.isArray(o)) o.forEach(withoutIds);
    else if (o && typeof o === "object") {
      delete o.id; delete o.uid; delete o._postman_id;
      for (const v of Object.values(o)) withoutIds(v);
    }
    return o;
  }

  /** A copy of an item right after it, named "… Copy"; returns the copy's id. */
  function duplicate(doc, id) {
    const { parent, index } = placeOf(id);
    const list = listAt(doc, parent);
    const copy = withoutIds(JSON.parse(JSON.stringify(list[index])));
    copy.name = `${str(list[index].name) || (Array.isArray(list[index].item) ? "Folder" : "Request")} Copy`;
    list.splice(index + 1, 0, copy);
    return parent ? `${parent}/${index + 1}` : String(index + 1);
  }

  /** Moves an item to the end of a folder ("" the collection); returns its new id. A folder can't go into itself. */
  function move(doc, id, to) {
    if (to === id || to.startsWith(id + "/")) throw new Error("A folder can't go into itself.");
    if (placeOf(id).parent === to) return id;
    const target = listAt(doc, to); // the list itself: removing the item doesn't move it
    const item = removeItem(doc, id);
    target.push(item);
    return idOf(doc, item);
  }

  /** Sorts a folder's items ("" the collection's) by name, A to Z or Z to A; numbers in names in their order. */
  function sortItems(doc, id, descending) {
    const list = listAt(doc, id);
    list.sort((a, b) => str(a?.name).localeCompare(str(b?.name), undefined, { numeric: true, sensitivity: "base" }) * (descending ? -1 : 1));
  }

  /** The folders an item can move to: the collection ("") and every folder not inside it, with their depth. */
  function foldersFor(doc, id) {
    const out = [{ id: "", name: str(doc.info?.name) || "Collection", depth: 0 }];
    (function go(list, at, depth) {
      list.forEach((it, i) => {
        if (!it || !Array.isArray(it.item)) return;
        const fid = at + i;
        if (fid === id || fid.startsWith(id + "/")) return;
        out.push({ id: fid, name: str(it.name) || "Folder", depth });
        go(it.item, `${fid}/`, depth + 1);
      });
    })(doc.item, "", 1);
    return out;
  }

  /** Where a {{name}} gets its value: "local" (a script set it), "environment", "collection", "globals", "dynamic", or null. */
  function sourceOf(s, name) {
    if (name.startsWith("$")) return "dynamic";
    for (const k of ["local", "data", "environment", "collection", "globals"]) if (s[k] && s[k].has(name)) return k === "data" ? "local" : k;
    return null;
  }

  /** Sets a collection variable in the collection's JSON (added at the end when it isn't there). */
  function setCollectionVar(doc, name, value) {
    if (!Array.isArray(doc.variable)) doc.variable = [];
    const v = doc.variable.find((x) => x && x.key === name);
    if (v) v.value = value;
    else doc.variable.push({ key: name, value });
  }

  return { METHODS, parse, requests, chain, methodOf, indentOf, serialize, urlObject, queryOf, withQuery, curl, execute, scopes, resolve, usedNames, rawUrl, urlOf, authOf, build, run, scripts, expect,
    environment, kindOf, size, time, varMap, placeOf, idOf, rename, removeItem, duplicate, move, sortItems, foldersFor, sourceOf, setCollectionVar };
});
