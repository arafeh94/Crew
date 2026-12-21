// The React preview's logic, without the page. A .tsx / .jsx file is drawn as its component:
//   · reading code: where its imports and exports are (comments, strings, templates and regexes skipped)
//   · the module graph: relative imports, tsconfig paths and "@/" read from the repo (https://repo.crew/…), each one
//     compiled (Sucrase, given by the page) and turned into a data: module; CSS becomes a <style>, a CSS module a map of
//     its class names, JSON its value, a picture its address
//   · npm imports: esm.sh, pinned to the nearest package.json, React and react-dom one shared copy (an import map)
//   · what to draw: the default export, else the first exported component, with props sampled from its TypeScript
//     type, inside the providers the project uses (router, React Query, MUI)
//   · the frame: a sandboxed page whose fetch, XMLHttpRequest and sockets answer empty instead of reaching a backend
// Loaded by index.html (window.CrewReact) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.CrewReact = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  // ---------------------------------------------------------------- reading code

  const WORD = /[\w$]/;
  const AFTER_WORD_REGEX = new Set(["return", "typeof", "instanceof", "in", "of", "new", "delete", "void", "throw", "case", "do", "else", "yield", "await"]);

  function regexCanStart(prev) {
    return prev === "" || (prev.length === 1 && "(,=:[!&|?{};+-*%<>~^".includes(prev)) || AFTER_WORD_REGEX.has(prev);
  }

  function unescapeJs(raw) {
    return raw.replace(/\\(u\{[0-9a-fA-F]+\}|u[0-9a-fA-F]{4}|x[0-9a-fA-F]{2}|\r\n|[\s\S])/g, (_, e) => {
      if (e[0] === "u") return String.fromCodePoint(parseInt(e[1] === "{" ? e.slice(2, -1) : e.slice(1), 16));
      if (e[0] === "x") return String.fromCharCode(parseInt(e.slice(1), 16));
      return { n: "\n", r: "\r", t: "\t", b: "\b", f: "\f", v: "\v", 0: "\0" }[e] ?? (/^[\r\n]/.test(e) ? "" : e);
    });
  }

  /**
   * Code read once: `masked` is the same text with comments blanked and the insides of strings, templates and regexes
   * replaced by "_" (same length, line breaks kept), so a regex can look for import / export without being fooled;
   * `strings` are the quoted strings (where their text starts and ends, and its value); `comments` their places.
   */
  function scan(src) {
    const s = String(src == null ? "" : src);
    const n = s.length;
    const out = s.split("");
    const strings = [], comments = [];
    const holes = []; // brace depth at each open "${" of a template
    let depth = 0, prev = "", i = 0;
    const blank = (a, b, ch) => { for (let k = a; k < b && k < n; k++) if (out[k] !== "\n" && out[k] !== "\r") out[k] = ch; };
    const template = (j) => {
      while (j < n) {
        const c = s[j];
        if (c === "\\") { blank(j, j + 2, "_"); j += 2; continue; }
        if (c === "`") return j + 1;
        if (c === "$" && s[j + 1] === "{") { depth++; holes.push(depth); return j + 2; }
        if (c !== "\n" && c !== "\r") out[j] = "_";
        j++;
      }
      return n;
    };
    while (i < n) {
      const c = s[i];
      if (c === "/" && s[i + 1] === "/") {
        let j = i;
        while (j < n && s[j] !== "\n") j++;
        blank(i, j, " ");
        comments.push([i, j]);
        i = j;
        continue;
      }
      if (c === "/" && s[i + 1] === "*") {
        let j = s.indexOf("*/", i + 2);
        j = j < 0 ? n : j + 2;
        blank(i, j, " ");
        comments.push([i, j]);
        i = j;
        continue;
      }
      if (c === "'" || c === '"') {
        let j = i + 1;
        while (j < n && s[j] !== c && s[j] !== "\n") j += s[j] === "\\" ? 2 : 1;
        const end = Math.min(j, n);
        strings.push({ start: i + 1, end, quote: c, value: unescapeJs(s.slice(i + 1, end)) });
        blank(i + 1, end, "_");
        i = end + 1;
        prev = "x";
        continue;
      }
      if (c === "`") { i = template(i + 1); prev = "x"; continue; }
      if (c === "/" && regexCanStart(prev)) {
        let j = i + 1, cls = false;
        while (j < n && s[j] !== "\n") {
          const d = s[j];
          if (d === "\\") { j += 2; continue; }
          if (cls) { if (d === "]") cls = false; } else if (d === "[") cls = true; else if (d === "/") break;
          j++;
        }
        blank(i + 1, j, "_");
        i = j + 1;
        while (i < n && /[a-z]/i.test(s[i])) i++;
        prev = "x";
        continue;
      }
      if (c === "{") { depth++; prev = c; i++; continue; }
      if (c === "}") {
        if (holes.length && holes[holes.length - 1] === depth) {
          holes.pop();
          depth--;
          i = template(i + 1);
          prev = "x";
          continue;
        }
        depth--;
        prev = c;
        i++;
        continue;
      }
      if (WORD.test(c)) {
        let j = i;
        while (j < n && WORD.test(s[j])) j++;
        prev = s.slice(i, j);
        i = j;
        continue;
      }
      if (!/\s/.test(c)) prev = c;
      i++;
    }
    return { masked: out.join(""), strings, comments };
  }

  /** The code without its comments (each blanked to spaces, line breaks kept); strings stay as written. */
  function stripComments(src) {
    const s = String(src == null ? "" : src);
    const { comments } = scan(s);
    if (!comments.length) return s;
    let out = "", at = 0;
    for (const [a, b] of comments) {
      out += s.slice(at, a) + s.slice(a, b).replace(/[^\r\n]/g, " ");
      at = b;
    }
    return out + s.slice(at);
  }

  /**
   * Every module specifier in compiled code: `import … from "x"`, `import "x"`, `export … from "x"`, `import("x")`.
   * Each with where its text sits (start, end: inside the quotes) so it can be replaced in place.
   */
  function findImports(code) {
    const { masked, strings } = scan(code);
    const at = new Map(strings.map((x) => [x.start - 1, x]));
    const found = new Map();
    const take = (quoteAt, kind) => {
      const str = at.get(quoteAt);
      if (str && !found.has(str.start)) found.set(str.start, { spec: str.value, start: str.start, end: str.end, kind });
    };
    const patterns = [
      [/(?<![\w$.])(?:import|export)(?![\w$])[^;'"`()]*?(?<![\w$.])from\s*(['"])/g, "static"],
      [/(?<![\w$.])import\s*(['"])/g, "static"],
      [/(?<![\w$.])import\s*\(\s*(['"])/g, "dynamic"],
    ];
    for (const [re, kind] of patterns) {
      let m;
      while ((m = re.exec(masked))) take(m.index + m[0].length - 1, kind);
    }
    return [...found.values()].sort((a, b) => a.start - b.start);
  }

  /** Code with each import's specifier replaced by what `fn(spec, import)` returns (unchanged when it returns null). */
  function rewriteImports(code, imports, fn) {
    let out = String(code);
    for (const imp of [...imports].sort((a, b) => b.start - a.start)) {
      const next = fn(imp.spec, imp);
      if (next == null || next === imp.spec) continue;
      const safe = String(next).replace(/[\\'"\r\n]/g, (c) => `%${c.charCodeAt(0).toString(16).toUpperCase().padStart(2, "0")}`);
      out = out.slice(0, imp.start) + safe + out.slice(imp.end);
    }
    return out;
  }

  /**
   * `import.meta` → `__crewMeta` and `process.env` → `__crewEnv` (as Vite and CRA build them), with the line that
   * defines them first; the code as it was when it uses neither.
   */
  function rewriteMeta(code, url) {
    const { masked } = scan(code);
    const hits = [];
    const re = /(?<![\w$.])(import\s*\.\s*meta|process\s*\.\s*env)(?![\w$])/g;
    let m;
    while ((m = re.exec(masked))) hits.push([m.index, m.index + m[0].length, m[1].startsWith("import") ? "__crewMeta" : "__crewEnv"]);
    if (!hits.length) return code;
    let out = String(code);
    for (const [a, b, w] of hits.reverse()) out = out.slice(0, a) + w + out.slice(b);
    return `const __crewEnv = globalThis.__crewEnv || {}, __crewMeta = { url: ${JSON.stringify(String(url))}, env: __crewEnv, hot: undefined };` + out;
  }

  /** A module's exported names in the order they're written ("default" for the default export). */
  function exportNames(code) {
    const { masked } = scan(code);
    const names = [];
    const re = /(?<![\w$.])export\s+(?:(default)(?![\w$])|(?:declare\s+)?(?:async\s+)?(?:function\s*\*?|abstract\s+class|class|const|let|var|enum)\s*([\w$]+)|\{([^}]*)\})/g;
    let m;
    while ((m = re.exec(masked))) {
      if (m[1]) names.push("default");
      else if (m[2]) names.push(m[2]);
      else {
        for (const part of m[3].split(",")) {
          const p = part.trim();
          if (!p || /^type\s/.test(p)) continue;
          const bits = p.split(/\s+as\s+/);
          const name = (bits[1] || bits[0]).trim();
          if (/^[\w$]+$/.test(name)) names.push(name);
        }
      }
    }
    return [...new Set(names)];
  }

  /** The local name behind the default export (`export default function Card`, `export default memo(Card)`); null if none. */
  function defaultExportName(src) {
    const { masked } = scan(src);
    let m = /(?<![\w$.])export\s+default\s+(?:async\s+)?(?:function\s*\*?\s*|(?:abstract\s+)?class\s+)([\w$]+)/.exec(masked);
    if (m) return m[1];
    m = /(?<![\w$.])export\s*\{[^}]*?([\w$]+)\s+as\s+default\b/.exec(masked);
    if (m) return m[1];
    m = /(?<![\w$.])export\s+default\s+([^;\n]+)/.exec(masked);
    if (!m || /^\s*(?:\(|async\b|function\b|<)/.test(m[1])) return null;
    const ids = (m[1].match(/[A-Za-z_$][\w$]*/g) || []).filter((x) => !/^(function|class|async|React|new|return)$/.test(x));
    const caps = ids.filter((x) => /^[A-Z]/.test(x));
    return caps.length ? caps[caps.length - 1] : ids.length === 1 ? ids[0] : null;
  }

  // ---------------------------------------------------------------- types and sample props

  const OPEN = { "(": ")", "[": "]", "{": "}", "<": ">" };

  /** Where the bracket opened at s[i] closes (strings skipped; "<" counts angle brackets, "=>" isn't one); -1 if never. */
  function closeOf(s, i) {
    const first = s[i];
    const angle = first === "<";
    const stack = [];
    for (let j = i; j < s.length; j++) {
      const c = s[j];
      if (c === "'" || c === '"' || c === "`") {
        let k = j + 1;
        while (k < s.length && s[k] !== c) k += s[k] === "\\" ? 2 : 1;
        j = k;
        continue;
      }
      if (c === "(" || c === "[" || c === "{" || (angle && c === "<")) stack.push(OPEN[c]);
      else if (c === ")" || c === "]" || c === "}" || (angle && c === ">" && s[j - 1] !== "=")) {
        if (stack[stack.length - 1] === c) stack.pop();
        else if (c === ">") continue;
        else return -1;
        if (!stack.length) return j;
      }
    }
    return -1;
  }

  /** Splits at `sep` where no bracket or string is open ("=>" isn't a ">"). */
  function splitTop(s, sep) {
    const parts = [];
    let depth = 0, from = 0;
    for (let j = 0; j < s.length; j++) {
      const c = s[j];
      if (c === "'" || c === '"' || c === "`") {
        let k = j + 1;
        while (k < s.length && s[k] !== c) k += s[k] === "\\" ? 2 : 1;
        j = k;
        continue;
      }
      if ("([{<".includes(c)) depth++;
      else if (")]}".includes(c) || (c === ">" && s[j - 1] !== "=")) depth = Math.max(0, depth - 1);
      else if (depth === 0 && s.startsWith(sep, j) && !(sep === ">" && s[j - 1] === "=")) {
        parts.push(s.slice(from, j));
        from = j + sep.length;
        j += sep.length - 1;
      }
    }
    parts.push(s.slice(from));
    return parts;
  }

  const hasTop = (s, token) => splitTop(s, token).length > 1;

  /** The text of a generic's arguments after `at` (the index of "<"), split at top-level commas. */
  function genericArgs(s, at) {
    const end = closeOf(s, at);
    return end < 0 ? [] : splitTop(s.slice(at + 1, end), ",").map((x) => x.trim());
  }

  /** Where a `type X = …` alias ends: a ";" or a new statement at the top level. */
  function aliasEnd(s, from) {
    let depth = 0;
    for (let j = from; j < s.length; j++) {
      const c = s[j];
      if (c === "'" || c === '"' || c === "`") {
        let k = j + 1;
        while (k < s.length && s[k] !== c) k += s[k] === "\\" ? 2 : 1;
        j = k;
        continue;
      }
      if ("([{<".includes(c)) depth++;
      else if (")]}".includes(c) || (c === ">" && s[j - 1] !== "=")) depth--;
      else if (depth <= 0 && c === ";") return j;
      else if (depth <= 0 && c === "\n" && /^\s*(export|import|const|let|var|function|interface|type|class|enum|declare|default)\b/.test(s.slice(j + 1, j + 40))) return j;
    }
    return s.length;
  }

  /** A type declared in the file: { kind: "interface", body, extends } or { kind: "alias", text }; null when it isn't. */
  function findType(src, name) {
    const id = name.replace(/[$]/g, "\\$");
    let m = new RegExp(`(?<![\\w$.])interface\\s+${id}\\b\\s*(<)?`).exec(src);
    if (m) {
      let j = m.index + m[0].length;
      if (m[1]) j = closeOf(src, j - 1) + 1;
      const brace = src.indexOf("{", j);
      if (brace < 0) return null;
      const head = src.slice(j, brace);
      const ext = /\bextends\b([\s\S]*)$/.exec(head);
      const end = closeOf(src, brace);
      return { kind: "interface", body: src.slice(brace + 1, end < 0 ? src.length : end), extends: ext ? splitTop(ext[1], ",").map((x) => x.trim()).filter(Boolean) : [] };
    }
    m = new RegExp(`(?<![\\w$.])type\\s+${id}\\b\\s*(<)?`).exec(src);
    if (m) {
      let j = m.index + m[0].length;
      if (m[1]) j = closeOf(src, j - 1) + 1;
      const eq = src.indexOf("=", j);
      if (eq < 0) return null;
      return { kind: "alias", text: src.slice(eq + 1, aliasEnd(src, eq + 1)).trim() };
    }
    return null;
  }

  /** The members of a type literal's body: { name, optional, type }. Methods are functions; index signatures are left out. */
  function literalMembers(body) {
    const out = [];
    const chunks = [];
    for (const a of splitTop(body, ";")) for (const b of splitTop(a, ",")) chunks.push(...b.split(/\n(?=\s*(?:readonly\s+)?["']?[\w$-]+["']?\s*\??\s*[:(])/));
    for (const raw of chunks) {
      const t = raw.trim();
      const m = /^(?:readonly\s+)?(["']?)([\w$-]+)\1\s*(\?)?\s*([:(<])/.exec(t);
      if (!m) continue;
      const type = m[4] === ":" ? t.slice(m[0].length).trim() : "() => void";
      out.push({ name: m[2], optional: !!m[3], type });
    }
    return out;
  }

  const FN = { $crew: "fn" };
  const DATE = { $crew: "date" };

  function unwrapParens(t) {
    let s = t.trim();
    while (s[0] === "(" && closeOf(s, 0) === s.length - 1) s = s.slice(1, -1).trim();
    return s;
  }

  /** The members a props type has: a literal, an interface or alias in the file, an intersection, a wrapper. */
  function membersOf(typeText, ctx, depth) {
    const t = unwrapParens(String(typeText || ""));
    if (!t || depth > 4) return [];
    const parts = splitTop(t, "&").map((x) => x.trim()).filter(Boolean);
    if (parts.length > 1) return parts.flatMap((p) => membersOf(p, ctx, depth + 1));
    const union = splitTop(t, "|").map((x) => x.trim()).filter(Boolean);
    if (union.length > 1) return membersOf(union[0], ctx, depth + 1);
    if (t[0] === "{") {
      const end = closeOf(t, 0);
      return literalMembers(t.slice(1, end < 0 ? t.length : end));
    }
    const g = /^((?:React\.)?[\w$]+)\s*</.exec(t);
    if (g) {
      const args = genericArgs(t, g[0].length - 1);
      const base = g[1].replace(/^React\./, "");
      if (base === "PropsWithChildren") return [...membersOf(args[0], ctx, depth + 1), { name: "children", optional: true, type: "ReactNode" }];
      if (base === "Partial") return membersOf(args[0], ctx, depth + 1).map((x) => ({ ...x, optional: true }));
      if (/^(Readonly|Required|Omit|Pick|NonNullable)$/.test(base)) {
        const all = membersOf(args[0], ctx, depth + 1);
        if (base === "Required") return all.map((x) => ({ ...x, optional: false }));
        if (base === "Omit" || base === "Pick") {
          const keys = new Set((args[1] || "").split("|").map((x) => x.trim().replace(/^['"]|['"]$/g, "")));
          return all.filter((x) => (base === "Omit" ? !keys.has(x.name) : keys.has(x.name)));
        }
        return all;
      }
    }
    const ref = /^([\w$]+)(?:\s*<[\s\S]*>)?$/.exec(t);
    if (ref) {
      const found = findType(ctx.src, ref[1]);
      if (found && found.kind === "interface") return [...found.extends.flatMap((e) => membersOf(e, ctx, depth + 1)), ...literalMembers(found.body)];
      if (found && found.kind === "alias") return membersOf(found.text, ctx, depth + 1);
    }
    return [];
  }

  /** A sample value for a type: string → the prop's name, number → 1, boolean → false, arrays → [], callbacks → a no-op. */
  function sampleType(typeText, name, ctx, depth) {
    const t = unwrapParens(String(typeText || ""));
    if (!t || depth > 4) return undefined;
    const union = splitTop(t, "|").map((x) => x.trim()).filter(Boolean);
    if (union.length > 1) {
      const real = union.filter((x) => !/^(null|undefined|void)$/.test(x));
      return real.length ? sampleType(real[0], name, ctx, depth + 1) : undefined;
    }
    if (hasTop(t, "=>")) return FN;
    if (/^['"]/.test(t)) return unescapeJs(t.slice(1, -1));
    if (/^-?\d/.test(t)) return Number(t);
    if (t === "true") return true;
    if (t === "false") return false;
    if (t === "string") return name;
    if (t === "number") return 1;
    if (t === "boolean") return false;
    if (/\[\]$/.test(t) || /^(?:readonly\s+)?\[/.test(t) || /^(?:Readonly)?Array\s*</.test(t) || /^readonly\s/.test(t)) return [];
    if (/^(?:React\.)?(?:ReactNode|ReactElement|ReactChild|ReactText|ReactFragment)\b|^(?:React\.)?JSX\.Element$/.test(t)) return name;
    if (/^(?:Function|VoidFunction|CallableFunction)$/.test(t) || /^(?:React\.)?(?:\w*EventHandler|Dispatch)\b/.test(t)) return FN;
    if (t === "Date") return DATE;
    if (t[0] === "{" || /^(?:Record|Partial|Required|Readonly|Pick|Omit)\s*</.test(t)) return sampleMembers(membersOf(t, ctx, depth + 1), ctx, depth + 1, name);
    if (/^(?:object|Object|\{\}|Map\b|Set\b|WeakMap\b|React\.CSSProperties|CSSProperties)/.test(t)) return {};
    if (/^(?:any|unknown|never|bigint|symbol|null|undefined|void)$/.test(t)) return undefined;
    const ref = /^([\w$]+)(?:\s*<[\s\S]*>)?$/.exec(t);
    if (ref) {
      const found = findType(ctx.src, ref[1]);
      if (found && found.kind === "alias") return sampleType(found.text, name, ctx, depth + 1);
      if (found && found.kind === "interface") return sampleMembers(membersOf(ref[1], ctx, depth + 1), ctx, depth + 1, name);
      if (/^[A-Z]/.test(ref[1])) return {};
    }
    return undefined;
  }

  function sampleMembers(members, ctx, depth, owner) {
    const o = {};
    for (const m of members) {
      if (m.name === "children" && depth === 0) {
        const v = sampleType(m.type, ctx.component || owner, ctx, depth + 1);
        o.children = v === FN ? FN : ctx.component || owner || "children";
        continue;
      }
      if (m.optional) continue;
      const v = sampleType(m.type, m.name, ctx, depth + 1);
      if (v !== undefined) o[m.name] = v;
    }
    return o;
  }

  /** The first parameter of a parameter list: its type (or null) and the names it destructures. */
  function firstParam(params) {
    const p = splitTop(params, ",")[0].trim();
    if (!p) return { type: null, names: [] };
    let names = [];
    let rest = p;
    if (p[0] === "{") {
      const end = closeOf(p, 0);
      names = splitTop(p.slice(1, end), ",").map((x) => x.trim()).filter((x) => x && !x.startsWith("..."))
        .map((x) => ({ name: /^[\w$]+/.exec(x)?.[0] || "", hasDefault: hasTop(x, "=") })).filter((x) => x.name);
      rest = p.slice(end + 1);
    } else rest = p.replace(/^[\w$]+\s*\??/, "");
    rest = rest.trim();
    const type = rest.startsWith(":") ? splitTop(rest.slice(1), "=")[0].trim() : null;
    return { type, names };
  }

  function paramsAt(s, at) {
    const open = s.indexOf("(", at);
    if (open < 0) return null;
    const end = closeOf(s, open);
    return end < 0 ? null : s.slice(open + 1, end);
  }

  /** How a component's props are declared: { type, names } (type: the props' type text, or null in plain JS). */
  function propsDecl(src, name) {
    const id = name ? name.replace(/[$]/g, "\\$") : null;
    let m = id ? new RegExp(`(?<![\\w$.])function\\s*\\*?\\s*${id}\\s*(<)?`).exec(src)
      : /(?<![\w$.])export\s+default\s+(?:async\s+)?function\s*\*?\s*(<)?(?=\s*\()/.exec(src);
    if (m) {
      let j = m.index + m[0].length;
      if (m[1]) j = closeOf(src, j - 1) + 1;
      const params = paramsAt(src, j);
      return params == null ? null : firstParam(params);
    }
    if (id) {
      m = new RegExp(`(?<![\\w$.])class\\s+${id}\\s+extends\\s+(?:React\\.)?(?:Pure)?Component\\s*<`).exec(src);
      if (m) return { type: genericArgs(src, m.index + m[0].length - 1)[0] || null, names: [] };
      m = new RegExp(`(?<![\\w$.])(?:const|let|var)\\s+${id}\\s*(:)?`).exec(src);
    } else m = /(?<![\w$.])export\s+default\s+/.exec(src);
    if (!m) return null;
    let j = m.index + m[0].length;
    let annotated = null;
    if (m[1]) {
      const eq = splitTop(src.slice(j), "=")[0];
      const fc = /(?:React\.)?(?:FC|FunctionComponent|VFC|VoidFunctionComponent|ComponentType|NamedExoticComponent|ForwardRefExoticComponent|MemoExoticComponent)\s*</.exec(eq);
      if (fc) annotated = genericArgs(eq, fc.index + fc[0].length - 1)[0] || null;
      j += eq.length + 1;
    } else if (id) {
      const eq = /^\s*=/.exec(src.slice(j));
      if (!eq) return null;
      j += eq[0].length;
    }
    let tail = src.slice(j);
    // Wrappers: memo(…), forwardRef<Ref, Props>(…), observer(…)
    for (let k = 0; k < 3; k++) {
      const w = /^\s*(?:React\.)?(memo|forwardRef|observer)\s*(<)?/.exec(tail);
      if (!w) break;
      let at = w[0].length;
      if (w[2]) {
        const args = genericArgs(tail, at - 1);
        if (w[1] === "forwardRef" && args[1] && !annotated) annotated = args[1];
        if (w[1] !== "forwardRef" && args[0] && !annotated) annotated = args[0];
        at = closeOf(tail, at - 1) + 1;
      }
      const open = tail.indexOf("(", at);
      if (open < 0) break;
      tail = tail.slice(open + 1);
    }
    const fn = /^\s*(?:async\s+)?(?:function\s*\*?\s*[\w$]*\s*)?(<)?/.exec(tail);
    let at = fn[0].length;
    if (fn[1]) at = closeOf(tail, at - 1) + 1;
    const rest = tail.slice(at);
    let decl = null;
    if (/^\s*\(/.test(rest)) {
      const params = paramsAt(rest, 0);
      if (params != null) decl = firstParam(params);
    } else {
      const single = /^\s*([\w$]+)\s*=>/.exec(rest);
      if (single) decl = { type: null, names: [] };
    }
    if (!decl) return annotated ? { type: annotated, names: [] } : null;
    if (annotated && !decl.type) decl.type = annotated;
    return decl;
  }

  /**
   * Sample props for the component `name` declared in `src` (null: the anonymous default export), as JSON: functions
   * are { $crew: "fn" } and dates { $crew: "date" } (the frame makes them real). Required props only, and children.
   * Plain JS: on… handlers get a no-op, is/has/show… false, children the component's name.
   */
  function sampleProps(src, name, component) {
    const code = stripComments(src);
    const decl = propsDecl(code, name);
    const ctx = { src: code, component: component || name || "Component" };
    if (!decl) return {};
    const members = decl.type ? membersOf(decl.type, ctx, 0) : [];
    if (members.length) {
      const out = sampleMembers(members, ctx, 0, ctx.component);
      if (!members.some((m) => m.name === "children") && decl.names.some((x) => x.name === "children")) out.children = ctx.component;
      return out;
    }
    // Plain JS, or a type from another file: guessed from the names it destructures.
    const out = {};
    for (const { name: n, hasDefault } of decl.names) {
      if (hasDefault) continue;
      if (n === "children") out.children = ctx.component;
      else if (/^on[A-Z]/.test(n)) out[n] = FN;
      else if (/^(?:is|has|show|can|should)[A-Z]/.test(n)) out[n] = false;
    }
    return out;
  }

  // ---------------------------------------------------------------- files and packages

  const SCRIPT = [".tsx", ".ts", ".jsx", ".js", ".mjs", ".cjs", ".mts", ".cts"];
  const ASSET = /\.(png|jpe?g|gif|webp|avif|svg|ico|bmp|tiff?|mp4|webm|ogg|mp3|wav|flac|aac|m4a|woff2?|ttf|otf|eot|pdf)$/i;
  const STYLE = /\.(css|scss|sass|less|styl|stylus|pcss|postcss)$/i;
  const KNOWN = /\.(tsx|ts|jsx|js|mjs|cjs|mts|cts|json|css|scss|sass|less|styl|stylus|pcss|postcss|png|jpe?g|gif|webp|avif|svg|ico|bmp|tiff?|mp4|webm|ogg|mp3|wav|flac|aac|m4a|woff2?|ttf|otf|eot|pdf|txt|md|html|graphql|gql|glsl|frag|vert|wasm)$/i;

  /** A path's last extension, lower case with its dot; "" when it has none. */
  function extOf(url) {
    const p = String(url || "").replace(/[?#].*$/, "");
    const base = p.slice(p.lastIndexOf("/") + 1);
    const dot = base.lastIndexOf(".");
    return dot > 0 ? base.slice(dot).toLowerCase() : "";
  }

  /** "./x?raw" → { path: "./x", query: "raw" }. */
  function splitQuery(spec) {
    const q = String(spec).indexOf("?");
    return q < 0 ? { path: String(spec), query: "" } : { path: spec.slice(0, q), query: spec.slice(q + 1) };
  }

  /** How a file becomes a module: script, css, style (Sass, Less: not compiled), json, asset (its address) or text. */
  function kindOf(url, query) {
    const q = String(query || "");
    if (/(^|&)raw(=|&|$)/.test(q)) return "text";
    if (/(^|&)url(=|&|$)/.test(q)) return "asset";
    const ext = extOf(url);
    if (SCRIPT.includes(ext)) return "script";
    if (ext === ".css" || ext === ".pcss" || ext === ".postcss") return "css";
    if (STYLE.test(ext)) return "style";
    if (ext === ".json") return "json";
    if (ASSET.test(ext)) return "asset";
    return "text";
  }

  /** Sucrase's transforms for a file: TypeScript for .ts (no JSX: `<T>x` is a cast there), JSX for .jsx and .js. */
  function transformsFor(url) {
    const ext = extOf(url);
    if (ext === ".ts" || ext === ".mts" || ext === ".cts") return ["typescript"];
    if (ext === ".tsx") return ["typescript", "jsx"];
    return ["jsx"];
  }

  const isRelative = (spec) => /^\.\.?(\/|$)/.test(spec);
  const isUrlSpec = (spec) => /^(?:https?|data|blob):/i.test(spec) || spec.startsWith("//");

  /** The npm package a bare specifier names: "@mui/material/Button" → "@mui/material", "lodash/fp" → "lodash". */
  function packageName(spec) {
    const p = splitQuery(String(spec)).path;
    const parts = p.split("/");
    return p.startsWith("@") ? parts.slice(0, 2).join("/") : parts[0];
  }

  /**
   * The addresses to try for an import, in order: the file as written (a TypeScript ".js" import also as .ts / .tsx),
   * else with each script extension, else the folder's index file.
   */
  function candidates(url) {
    const u = String(url);
    const ext = extOf(u);
    if (KNOWN.test(ext)) {
      if (ext === ".js") return [u, u.slice(0, -3) + ".ts", u.slice(0, -3) + ".tsx"];
      if (ext === ".jsx") return [u, u.slice(0, -4) + ".tsx"];
      if (ext === ".mjs") return [u, u.slice(0, -4) + ".mts"];
      return [u];
    }
    const bare = u.replace(/\/+$/, "");
    const exts = [".tsx", ".ts", ".jsx", ".js", ".mjs", ".json"];
    return [...exts.map((e) => bare + e), ...[".tsx", ".ts", ".jsx", ".js"].map((e) => `${bare}/index${e}`)];
  }

  /** JSON as tsconfig writes it: comments and trailing commas allowed. Null when it isn't JSON even so. */
  function parseJsonc(text) {
    const s = String(text == null ? "" : text).replace(/^\uFEFF/, "");
    try { return JSON.parse(s); } catch { /* comments or trailing commas */ }
    let out = "";
    for (let i = 0; i < s.length; i++) {
      const c = s[i];
      if (c === '"') {
        let j = i + 1;
        while (j < s.length && s[j] !== '"') j += s[j] === "\\" ? 2 : 1;
        out += s.slice(i, j + 1);
        i = j;
      } else if (c === "/" && s[i + 1] === "/") {
        while (i < s.length && s[i] !== "\n") i++;
        out += "\n";
      } else if (c === "/" && s[i + 1] === "*") {
        const end = s.indexOf("*/", i + 2);
        i = end < 0 ? s.length : end + 1;
      } else out += c;
    }
    try { return JSON.parse(out.replace(/,(\s*[}\]])/g, "$1")); } catch { return null; }
  }

  /**
   * A dependency's version as esm.sh takes it: "^18.2.0" and "~5.1" as written, "^17 || ^18" its newest part,
   * ">=16.8 <19" its first version as a caret range; "" when it pins nothing (latest, *, workspace:, file:, git…).
   */
  function pinVersion(range) {
    let r = String(range == null ? "" : range).trim();
    const alias = /^npm:(?:@[^@/]+\/)?[^@]+@(.+)$/.exec(r);
    if (alias) r = alias[1];
    if (!r || /^(latest|next|\*|x)$/i.test(r) || /^(workspace|file|link|portal|git|git\+\w+|github|https?):/i.test(r) || r.includes("/")) return "";
    const alts = r.split("||").map((x) => x.trim()).filter(Boolean);
    const last = alts[alts.length - 1] || "";
    const simple = /^[~^]?=?\s*v?(\d+(?:\.(?:\d+|x|\*))?(?:\.(?:\d+|x|\*))?(?:-[\w.]+)?)$/.exec(last);
    if (simple) return last.replace(/^([~^]?)=?\s*v?/, "$1");
    const first = /(\d+(?:\.\d+){0,2}(?:-[\w.]+)?)/.exec(last);
    return first ? `^${first[1]}` : "";
  }

  /** The real package a dependency names (an "npm:other@1" alias → "other"). */
  function aliasTarget(range) {
    const m = /^npm:((?:@[^@/]+\/)?[^@]+)@/.exec(String(range || "").trim());
    return m ? m[1] : null;
  }

  /** package.json's dependencies, dev and peer ones: name → range (dependencies win). */
  function dependencies(pkg) {
    const out = {};
    for (const k of ["peerDependencies", "devDependencies", "dependencies"]) {
      const d = pkg && pkg[k];
      if (d && typeof d === "object") for (const [n, v] of Object.entries(d)) if (typeof v === "string") out[n] = v;
    }
    return out;
  }

  const DEFAULT_REACT = "19";
  const ESM = "https://esm.sh/";

  /** The version a package loads at: package.json's, React's for react-dom (and back); "" for esm.sh's latest. */
  function versionOf(name, deps) {
    const v = (n) => (deps[n] != null ? pinVersion(deps[n]) : null);
    if (name === "react") return v("react") || v("react-dom") || DEFAULT_REACT;
    if (name === "react-dom") return v("react-dom") || v("react") || DEFAULT_REACT;
    return v(name) || "";
  }

  // Packages whose copy must be the one the project imports too (a router's context, MUI's theme).
  const FAMILY = {
    "react-router-dom": ["react-router"],
    "@mui/material": ["@emotion/react", "@emotion/styled", "@mui/system"],
    "@mui/icons-material": ["@mui/material"],
    "@mui/lab": ["@mui/material", "@mui/system", "@emotion/react", "@emotion/styled"],
    "@emotion/styled": ["@emotion/react"],
    "@tanstack/react-query-devtools": ["@tanstack/react-query"],
  };

  /** What a package's esm.sh build leaves to the import map: React and react-dom (one copy), and its family members in use. */
  function externalsFor(name, mapped) {
    const ext = new Set(["react", "react-dom"]);
    for (const f of FAMILY[name] || []) if (mapped.has(f)) ext.add(f);
    ext.delete(name);
    if (name === "react") ext.clear();
    return [...ext].sort();
  }

  /** An esm.sh address with its options in the path, so "/sub/path" can follow it: https://esm.sh/x@1&external=react&dev */
  function esmUrl(name, version, externals, sub) {
    const opts = (externals && externals.length ? `&external=${externals.join(",")}` : "") + "&dev";
    return `${ESM}${name}@${version || "latest"}${opts}${sub ? "/" + String(sub).replace(/^\/+/, "") : ""}`;
  }

  /** A raw file of a package on esm.sh (a stylesheet): https://esm.sh/bootstrap@5/dist/css/bootstrap.css */
  function esmFile(spec, deps) {
    const name = packageName(spec);
    const real = aliasTarget(deps[name]) || name;
    return `${ESM}${real}@${versionOf(name, deps) || "latest"}${spec.slice(name.length)}`;
  }

  /** The import map entries for the packages: "x" and "x/" (its subpaths) → esm.sh, pinned to package.json. */
  function packageMap(names, deps) {
    const mapped = new Set(names);
    const imports = {};
    for (const name of [...mapped].sort()) {
      const real = aliasTarget(deps[name]) || name;
      const url = esmUrl(real, versionOf(name, deps), externalsFor(name, mapped));
      imports[name] = url;
      imports[`${name}/`] = `${url}/`;
    }
    return imports;
  }

  // ---------------------------------------------------------------- modules from files

  /** Relative url(…) and @import in a stylesheet, made absolute from the stylesheet's address. */
  function cssAbsolute(css, cssUrl) {
    const abs = (p) => {
      if (/^(?:data:|https?:|blob:|#|\/\/)/i.test(p)) return p;
      try { return new URL(p, cssUrl).href; } catch { return p; }
    };
    return String(css)
      .replace(/url\(\s*(['"]?)([^'")]+?)\1\s*\)/g, (all, q, p) => `url(${q}${abs(p.trim())}${q})`)
      .replace(/@import\s+(['"])([^'"]+)\1/g, (all, q, p) => `@import ${q}${abs(p)}${q}`);
  }

  /** The class names a stylesheet defines (.card-title → "card-title"). */
  function cssClasses(css) {
    const names = new Set();
    const s = String(css).replace(/\/\*[\s\S]*?\*\//g, "").replace(/url\([^)]*\)/g, "").replace(/"[^"\n]*"|'[^'\n]*'/g, "");
    for (const m of s.matchAll(/\.(-?[_a-zA-Z][\w-]*)/g)) names.add(m[1]);
    return [...names];
  }

  const RESERVED = new Set("break case catch class const continue debugger default delete do else enum export extends false finally for function if import in instanceof new null return super switch this throw true try typeof var void while with yield let static implements interface package private protected public await".split(" "));

  /**
   * A stylesheet as a module: it adds a <style> to the page. A CSS module exports its class names (the names as
   * written, and their camelCase spellings), so `styles.cardTitle` finds `.card-title`.
   */
  function styleModule(css, opts) {
    const o = opts || {};
    const lines = [];
    if (css) {
      lines.push(`const __crewStyle = document.createElement("style");`);
      if (o.path) lines.push(`__crewStyle.setAttribute("data-file", ${JSON.stringify(o.path)});`);
      lines.push(`__crewStyle.textContent = ${JSON.stringify(css)};`, `document.head.appendChild(__crewStyle);`);
    }
    if (o.module) {
      const classes = cssClasses(o.source != null ? o.source : css);
      const map = {};
      for (const c of classes) {
        map[c] = c;
        const camel = c.replace(/-+([a-zA-Z0-9])/g, (_, x) => x.toUpperCase());
        if (!(camel in map)) map[camel] = c;
      }
      lines.push(`const __crewNames = ${JSON.stringify(map)};`);
      lines.push(`export default new Proxy(__crewNames, { get: (t, k) => (typeof k !== "string" ? undefined : k in t ? t[k] : k) });`);
      for (const k of Object.keys(map)) if (/^[A-Za-z_$][\w$]*$/.test(k) && !RESERVED.has(k)) lines.push(`export const ${k} = ${JSON.stringify(map[k])};`);
    } else lines.push(`export default ${JSON.stringify(css || "")};`);
    return lines.join("\n");
  }

  /** Sass / Less aren't compiled here: their plain rules still apply (CSS nests rules too), their // comments dropped. */
  function looseStyle(text) {
    return String(text).replace(/(^|[^:\\])\/\/[^\n]*/g, "$1");
  }

  /** A picture, font or media file as a module: its address (an SVG also as a ReactComponent drawing it). */
  function assetModule(url, opts) {
    const o = opts || {};
    const u = JSON.stringify(String(url));
    if (o.svgComponent) {
      const comp = `function SvgFile(props) { return React.createElement("img", Object.assign({ src: ${u}, alt: "" }, props)); }`;
      return `import * as R from "react";\nconst React = R.default || R;\nexport const ReactComponent = ${comp};\nexport default ${o.svgComponent === "default" ? "ReactComponent" : u};`;
    }
    return `export default ${u};`;
  }

  /** A module that fails with `message` when it runs: the preview's error then says what is missing. */
  function failModule(message) {
    return `throw new Error(${JSON.stringify(String(message))});`;
  }

  /** A module as an address the frame can import without any server: data:text/javascript,… */
  function dataUrl(code) {
    return `data:text/javascript;charset=utf-8,${encodeURIComponent(code)}`;
  }

  /** A path for people: the address without the repo's origin (https://repo.crew/src/A.tsx → src/A.tsx). */
  function shortPath(url, top) {
    const u = String(url || "");
    if (top && u.startsWith(top)) return decodeURIComponentSafe(u.slice(top.length));
    const m = /^[a-z]+:\/\/[^/]+\/(.*)$/i.exec(u);
    return decodeURIComponentSafe(m ? m[1] : u);
  }

  function decodeURIComponentSafe(s) {
    try { return decodeURIComponent(s); } catch { return s; }
  }

  // ---------------------------------------------------------------- the project and its graph

  const parentDir = (dir) => dir.replace(/[^/]+\/$/, "");
  const originOf = (url) => { const m = /^([a-z][a-z0-9+.-]*:\/\/[^/]+)/i.exec(String(url)); return m ? m[1] : ""; };

  /**
   * The project a file is in: the nearest package.json walking up from its folder (`base`, an address ending in "/"),
   * and the tsconfig / jsconfig beside it (baseUrl, paths; one "extends" followed). `load(url)` gives a file's text or null.
   */
  async function findProject(base, load) {
    const top = originOf(base) + "/";
    let dir = String(base || "");
    if (!dir.endsWith("/")) dir = dir.replace(/[^/]*$/, "");
    let root = null, pkg = null;
    for (let i = 0; i < 16 && dir.length >= top.length; i++) {
      const text = await load(dir + "package.json");
      const parsed = text != null ? parseJsonc(text) : null;
      if (parsed && typeof parsed === "object") { root = dir; pkg = parsed; break; }
      if (dir === top) break;
      dir = parentDir(dir);
    }
    const project = { top, root: root || top, pkg, deps: dependencies(pkg), baseUrl: null, paths: [] };
    const seen = new Set();
    const readConfig = async (url, depth) => {
      if (seen.has(url) || depth > 3) return;
      seen.add(url);
      const text = await load(url);
      const cfg = text != null ? parseJsonc(text) : null;
      if (!cfg || typeof cfg !== "object") return;
      const dirOf = url.replace(/[^/]*$/, "");
      const co = cfg.compilerOptions || {};
      const baseDir = typeof co.baseUrl === "string" ? new URL(co.baseUrl.replace(/\/?$/, "/"), dirOf).href : null;
      if (baseDir && !project.baseUrl) project.baseUrl = baseDir;
      if (co.paths && typeof co.paths === "object") {
        for (const [pattern, targets] of Object.entries(co.paths)) {
          if (!Array.isArray(targets) || project.paths.some((p) => p[0] === pattern)) continue;
          project.paths.push([pattern, targets.filter((t) => typeof t === "string"), baseDir || project.baseUrl || dirOf]);
        }
      }
      if (typeof cfg.extends === "string" && /^\.\.?\//.test(cfg.extends)) {
        const next = new URL(cfg.extends.endsWith(".json") ? cfg.extends : cfg.extends + ".json", dirOf).href;
        await readConfig(next, depth + 1);
      }
    };
    for (const name of ["tsconfig.json", "tsconfig.app.json", "jsconfig.json"]) await readConfig(project.root + name, 0);
    const prefix = (p) => (p.includes("*") ? p.indexOf("*") : p.length + 1);
    project.paths.sort((a, b) => prefix(b[0]) - prefix(a[0]));
    return project;
  }

  /** Where an aliased import points: tsconfig "paths" (longest prefix first), else "@/x" and "~/x" as src/x. */
  function aliasTargets(spec, project) {
    const out = [];
    for (const [pattern, targets, dir] of project.paths || []) {
      const star = pattern.indexOf("*");
      let rest = null;
      if (star < 0) { if (spec === pattern) rest = ""; }
      else {
        const pre = pattern.slice(0, star), post = pattern.slice(star + 1);
        if (spec.startsWith(pre) && spec.endsWith(post) && spec.length >= pre.length + post.length) rest = spec.slice(pre.length, spec.length - post.length);
      }
      if (rest == null) continue;
      for (const t of targets) {
        try { out.push(new URL(t.replace("*", rest), dir).href); } catch { /* not a path */ }
      }
      if (out.length) break;
    }
    if (!out.length && /^[@~]\//.test(spec) && project.root) out.push(new URL("src/" + spec.slice(2), project.root).href);
    return out;
  }

  /**
   * The module graph of a file: every local module it imports (and they import), compiled, each as the code its
   * key (its address) maps to; the npm packages they use; and what to draw. Files are read with `load(url)` (text or
   * null), compiled with `compile(code, url, path)` (JS or a throw). Nothing here touches the page.
   */
  async function buildGraph(opts) {
    const { entryUrl, entryText, load, compile, project } = opts;
    const top = project.top || originOf(entryUrl) + "/";
    const deps = project.deps || {};
    const modules = new Map(); // key → { code, url, kind }
    const packages = new Set(["react", "react-dom"]);
    const npmCss = new Map(); // spec → module code
    const sources = new Map(); // url → source text (scripts)
    const problems = [];
    let missing = 0;

    const find = async (base) => {
      for (const c of candidates(base)) if ((await load(c)) != null) return c;
      return null;
    };

    const resolve = async (spec, from) => {
      const { path, query } = splitQuery(spec);
      if (isUrlSpec(path)) return { type: "url" };
      let bases = null, strict = true;
      if (isRelative(path)) bases = [new URL(path, from).href];
      else if (path.startsWith("/")) bases = [new URL("." + path, project.root || top).href];
      else {
        // "@/x" (tsconfig paths, or src/ when there are none) is the project's; a path alias that is also a
        // dependency's name, or baseUrl's "components/Button", falls back to npm when no file answers.
        const aliased = aliasTargets(path, project);
        const dependency = packageName(path) in deps;
        if (aliased.length) { bases = aliased; strict = /^[@~]\//.test(path) || !dependency; }
        else if (project.baseUrl && !dependency) { bases = [new URL(path, project.baseUrl).href]; strict = false; }
      }
      if (bases) {
        for (const b of bases) {
          const hit = await find(b);
          if (hit) return { type: "local", url: hit, query };
        }
        if (strict) return { type: "missing" };
      }
      if (/\.(css|scss|sass|less)$/i.test(path)) return { type: "npmcss", path };
      return { type: "npm", path };
    };

    const visit = async (url, query, text) => {
      const key = query ? `${url}?${query}` : url;
      if (modules.has(key)) return key;
      const kind = kindOf(url, query);
      const entry = { url, kind, code: "" };
      modules.set(key, entry);
      const path = shortPath(url, top);
      const read = async () => (text != null ? text : await load(url));
      if (kind === "script") {
        const src = await read();
        if (src == null) { entry.code = failModule(`Can't read ${path}`); return key; }
        sources.set(url, src);
        let js;
        try { js = compile(src, url, path); }
        catch (e) {
          entry.code = failModule(String((e && e.message) || e));
          problems.push({ path, message: String((e && e.message) || e) });
          return key;
        }
        const imports = findImports(js);
        const targets = await Promise.all(imports.map(async (imp) => ({ imp, to: await resolve(imp.spec, url) })));
        const keys = new Map();
        await Promise.all(targets.map(async ({ imp, to }) => {
          if (to.type === "local") keys.set(imp.start, await visit(to.url, to.query, null));
          else if (to.type === "missing") {
            // The key says what is missing: a named import fails when the modules link, before this one runs.
            const k = `crew:missing/${++missing}?spec=${encodeURIComponent(imp.spec)}&from=${encodeURIComponent(path)}`;
            modules.set(k, { url: k, kind: "missing", code: failModule(`Can't find "${imp.spec}" (imported by ${path})`) });
            keys.set(imp.start, k);
          } else if (to.type === "npmcss") {
            packages.add(packageName(to.path));
            npmCss.set(to.path, styleLink(esmFile(to.path, deps)));
            if (to.path !== imp.spec) keys.set(imp.start, to.path);
          } else if (to.type === "npm") {
            packages.add(packageName(to.path));
            if (to.path !== imp.spec) keys.set(imp.start, to.path); // a query (?url) on a package isn't kept
          }
        }));
        entry.code = rewriteMeta(rewriteImports(js, imports, (spec, imp) => keys.get(imp.start) ?? null), url) + `\n//# sourceURL=${url}`;
        entry.exports = exportNames(js);
        return key;
      }
      if (kind === "asset") {
        const svg = extOf(url) === ".svg";
        entry.code = assetModule(url, { svgComponent: svg ? (/(^|&)react(=|&|$)/.test(query) ? "default" : "named") : null });
        return key;
      }
      const src = await read();
      if (src == null) { entry.code = failModule(`Can't read ${path}`); return key; }
      if (kind === "css") entry.code = styleModule(cssAbsolute(src, url), { module: /\.module\.\w+$/i.test(url), path, source: src });
      else if (kind === "style") entry.code = styleModule(cssAbsolute(looseStyle(src), url), { module: /\.module\.\w+$/i.test(url), path, source: src });
      else if (kind === "json") {
        try { entry.code = `export default ${JSON.stringify(JSON.parse(src))};`; }
        catch (e) { entry.code = failModule(`${path} isn't valid JSON: ${e.message}`); }
      } else entry.code = `export default ${JSON.stringify(src)};`;
      return key;
    };

    const entryKey = await visit(entryUrl, "", entryText);
    return { entryKey, modules, packages, npmCss, sources, problems, project };
  }

  /** A package's stylesheet as a module: a <link> to its file on esm.sh. */
  function styleLink(href) {
    return `const l = document.createElement("link");\nl.rel = "stylesheet";\nl.href = ${JSON.stringify(href)};\ndocument.head.appendChild(l);\nexport default ${JSON.stringify(href)};`;
  }

  // ---------------------------------------------------------------- providers and the plan

  /**
   * The providers to draw the component inside, outermost first, from the packages its graph imports:
   * MUI's ThemeProvider + CssBaseline, React Query's QueryClientProvider, react-router's MemoryRouter. One the file
   * makes itself (a <BrowserRouter> in App.tsx) isn't added again.
   */
  function detectProviders(packages, entrySource) {
    const has = (n) => packages.has(n);
    const src = String(entrySource || "");
    const out = [];
    if (has("@mui/material") && !/\b(ThemeProvider|CssVarsProvider)\b/.test(src)) out.push({ kind: "mui", from: "@mui/material" });
    const query = has("@tanstack/react-query") ? "@tanstack/react-query" : has("react-query") ? "react-query" : null;
    if (query && !/\bQueryClientProvider\b/.test(src)) out.push({ kind: "query", from: query });
    const router = has("react-router-dom") ? "react-router-dom" : has("react-router") ? "react-router" : null;
    if (router && !/<\s*(BrowserRouter|HashRouter|MemoryRouter|StaticRouter|Router)\b|\bRouterProvider\b|\bcreate(Browser|Hash|Memory)Router\b/.test(src)) out.push({ kind: "router", from: router });
    return out;
  }

  /**
   * What the frame needs: the import map (every module but the entry, plus the packages), the entry as its own
   * address (an edit swaps only it), its exports in order, sample props for each component it exports, the providers.
   * `mapKey` is the same for two plans whose import maps match, so an edit that adds no import only swaps the entry.
   */
  function plan(graph) {
    const { modules, entryKey, packages, npmCss, sources, project } = graph;
    const deps = project.deps || {};
    const entry = modules.get(entryKey);
    const src = sources.get(entry.url) || "";
    const providers = detectProviders(packages, src);
    for (const p of providers) packages.add(p.from);
    const imports = packageMap(packages, deps);
    for (const [spec, code] of npmCss) imports[spec] = dataUrl(code);
    for (const [key, m] of modules) if (key !== entryKey) imports[key] = dataUrl(m.code);
    const mapKey = JSON.stringify(imports);
    imports[entryKey] = dataUrl(entry.code);
    const order = entry.exports || [];
    const component = defaultExportName(src);
    const props = {};
    for (const name of order) {
      if (name === "default") props.default = sampleProps(src, component, component || "Component");
      else if (/^[A-Z]/.test(name)) props[name] = sampleProps(src, name, name);
    }
    return { imports, mapKey, entry: dataUrl(entry.code), entryKey, order, props, providers, base: entry.url.replace(/[^/]*$/, ""), component };
  }

  // ---------------------------------------------------------------- the frame

  /** What a stubbed API call answers: a GET of a list ("/users", "/search") [], anything else {}. */
  function emptyAnswer(method, url) {
    if (String(method || "GET").toUpperCase() !== "GET") return "{}";
    const path = String(url || "").replace(/[?#].*$/, "").replace(/\/+$/, "");
    const last = path.slice(path.lastIndexOf("/") + 1).toLowerCase();
    if (/^(\d+|[0-9a-f]{8}-[0-9a-f-]{27,}|[0-9a-f]{24})$/.test(last)) return "{}";
    if (/^(news|list|all|search|items|feed|history|results)$/.test(last)) return "[]";
    if (/^(status|stats|address|access|progress|settings|analytics|details)$/.test(last)) return "{}";
    return /[a-z]s$/.test(last) && !/(ss|us|is)$/.test(last) ? "[]" : "{}";
  }

  /**
   * Runs in the frame before anything else: fetch, XMLHttpRequest, WebSocket, EventSource and sendBeacon never reach
   * a server. fetch and XHR answer `answer(method, url)` (empty JSON) at once; sockets stay connecting.
   * `onCall(method, url)` is told of each call. blob: and data: addresses load as usual. A link the component doesn't
   * handle itself (a plain <a href>) doesn't take the frame away from the preview.
   */
  function installStubs(win, answer, onCall) {
    const realFetch = typeof win.fetch === "function" ? win.fetch.bind(win) : null;
    const local = (url) => /^(blob|data):/i.test(url);
    win.fetch = function (input, init) {
      const url = typeof input === "string" ? input : (input && input.url) || String(input);
      const method = String((init && init.method) || (input && typeof input === "object" && input.method) || "GET").toUpperCase();
      if (local(url) && realFetch) return realFetch(input, init);
      onCall(method, url);
      return Promise.resolve(new win.Response(answer(method, url), { status: 200, statusText: "OK", headers: { "Content-Type": "application/json" } }));
    };

    function FakeXHR() {
      this.readyState = 0;
      this.status = 0;
      this.statusText = "";
      this.responseText = "";
      this.response = "";
      this.responseType = "";
      this.responseURL = "";
      this.responseXML = null;
      this.timeout = 0;
      this.withCredentials = false;
      this.upload = { addEventListener() {}, removeEventListener() {} };
      this._on = {};
      this._method = "GET";
      this._url = "";
    }
    const states = { UNSENT: 0, OPENED: 1, HEADERS_RECEIVED: 2, LOADING: 3, DONE: 4 };
    Object.assign(FakeXHR, states);
    const X = FakeXHR.prototype;
    Object.assign(X, states);
    X._fire = function (type) {
      const e = { type, target: this, currentTarget: this, loaded: 0, total: 0, lengthComputable: false };
      const h = this[`on${type}`];
      if (typeof h === "function") h.call(this, e);
      for (const f of (this._on[type] || []).slice()) f.call(this, e);
    };
    X.open = function (method, url) {
      this._method = String(method || "GET").toUpperCase();
      this._url = String(url);
      this.readyState = 1;
      this._fire("readystatechange");
    };
    X.setRequestHeader = function () {};
    X.overrideMimeType = function () {};
    X.getAllResponseHeaders = function () { return this.readyState === 4 ? "content-type: application/json\r\n" : ""; };
    X.getResponseHeader = function (name) { return this.readyState === 4 && /^content-type$/i.test(String(name)) ? "application/json" : null; };
    X.addEventListener = function (type, fn) { (this._on[type] = this._on[type] || []).push(fn); };
    X.removeEventListener = function (type, fn) {
      const list = this._on[type];
      const i = list ? list.indexOf(fn) : -1;
      if (i >= 0) list.splice(i, 1);
    };
    X.dispatchEvent = function () { return true; };
    X.abort = function () {
      this._aborted = true;
      this.readyState = 0;
      this._fire("abort");
      this._fire("loadend");
    };
    X.send = function () {
      onCall(this._method, this._url);
      setTimeout(() => {
        if (this._aborted) return;
        const text = answer(this._method, this._url);
        this.status = 200;
        this.statusText = "OK";
        this.responseURL = this._url;
        this.responseText = text;
        this.response = this.responseType === "json" ? JSON.parse(text) : text;
        this.readyState = 4;
        this._fire("readystatechange");
        this._fire("load");
        this._fire("loadend");
      }, 0);
    };
    win.XMLHttpRequest = FakeXHR;

    const fakeSocket = (kind) => {
      function Socket(url) {
        this.url = String(url);
        this.readyState = 0;
        this.protocol = "";
        this.extensions = "";
        this.bufferedAmount = 0;
        this.binaryType = "blob";
        this.withCredentials = false;
        onCall(kind, this.url);
      }
      Object.assign(Socket, { CONNECTING: 0, OPEN: 1, CLOSING: 2, CLOSED: 3 });
      Object.assign(Socket.prototype, {
        CONNECTING: 0, OPEN: 1, CLOSING: 2, CLOSED: 3,
        send() {},
        close() { this.readyState = kind === "SOCKET" ? 3 : 2; },
        addEventListener() {},
        removeEventListener() {},
        dispatchEvent() { return true; },
      });
      return Socket;
    };
    win.WebSocket = fakeSocket("SOCKET");
    win.EventSource = fakeSocket("EVENTS");
    if (typeof win.addEventListener === "function") {
      win.addEventListener("click", (e) => {
        const a = !e.defaultPrevented && e.target && e.target.closest ? e.target.closest("a[href]") : null;
        if (a && !/^#/.test(a.getAttribute("href") || "")) e.preventDefault();
      });
    }
    try {
      if (win.navigator) Object.defineProperty(win.navigator, "sendBeacon", { value: (url) => { onCall("BEACON", String(url)); return true; }, configurable: true });
    } catch { /* read-only here */ }
  }

  /**
   * localStorage, sessionStorage and document.cookie for the sandboxed frame: the browser refuses them there ("The
   * document is sandboxed and lacks the 'allow-same-origin' flag"), and a component that reads a saved setting or a
   * token on start then couldn't draw. Each is kept in memory for this preview only (nothing reaches the project's
   * site or another preview).
   */
  function installStorage(win) {
    const memory = () => {
      const items = new Map();
      const store = {
        getItem: (k) => (items.has(String(k)) ? items.get(String(k)) : null),
        setItem: (k, v) => { items.set(String(k), String(v)); },
        removeItem: (k) => { items.delete(String(k)); },
        clear: () => { items.clear(); },
        key: (i) => [...items.keys()][i] ?? null,
      };
      Object.defineProperty(store, "length", { get: () => items.size });
      return store;
    };
    for (const name of ["localStorage", "sessionStorage"]) {
      let works = false;
      try { works = !!win[name]; } catch { /* sandboxed: the getter throws */ }
      if (!works) try { Object.defineProperty(win, name, { value: memory(), configurable: true }); } catch { /* read-only here */ }
    }
    const doc = win.document;
    if (!doc) return;
    let readable = false;
    try { void doc.cookie; readable = true; } catch { /* sandboxed */ }
    if (readable) return;
    const jar = new Map();
    try {
      Object.defineProperty(doc, "cookie", {
        configurable: true,
        get: () => [...jar].map(([k, v]) => `${k}=${v}`).join("; "),
        set: (text) => {
          const [pair, ...attrs] = String(text).split(";");
          const at = pair.indexOf("=");
          const k = (at < 0 ? pair : pair.slice(0, at)).trim();
          if (!k) return;
          const gone = attrs.some((a) => /^\s*max-age\s*=\s*-?0*\s*$|^\s*max-age\s*=\s*-/i.test(a) || (/^\s*expires\s*=/i.test(a) && Date.parse(a.split("=").slice(1).join("=")) < Date.now()));
          if (gone) jar.delete(k); else jar.set(k, at < 0 ? "" : pair.slice(at + 1).trim());
        },
      });
    } catch { /* read-only here */ }
  }

  /** The default export, else the first exported component (a capitalised function, memo or forwardRef); null if none. */
  function pickComponent(ns, order, isComp) {
    if (!ns) return null;
    const ok = (v) => !!v && isComp(v);
    const d = ns.default;
    if (ok(d) && !(typeof d === "function" && /^use[A-Z0-9]/.test(d.name || ""))) return { name: "default", component: d };
    // A Storybook file: its default export names the component; its first story gives the props (and maybe a render).
    if (d && typeof d === "object" && !ok(d) && ok(d.component)) {
      const names = (order || []).filter((k) => k !== "default" && /^[A-Z]/.test(k));
      const story = names.map((k) => ns[k]).find((s) => s && (typeof s === "object" || typeof s === "function"));
      const args = Object.assign({}, d.args, story && story.args);
      const render = (story && typeof story.render === "function" && story.render) || (typeof story === "function" && story)
        || (typeof d.render === "function" && d.render) || null;
      return { name: "default", component: d.component, args, render, story: true };
    }
    const seen = new Set();
    for (const k of [...(order || []), ...Object.keys(ns)]) {
      if (seen.has(k) || k === "default" || !/^[A-Z]/.test(k)) continue;
      seen.add(k);
      if (ok(ns[k])) return { name: k, component: ns[k] };
    }
    return null;
  }

  /**
   * The frame's own script (it runs there, in a sandbox, stringified): loads React, the entry and its providers, draws
   * the component inside an error boundary, and tells the viewer "rendered", "empty" or "error". A "swap" message
   * (an edit) imports the new entry and draws it again, keeping React and the packages loaded.
   */
  function frameMain(cfg) {
    const post = (m) => parent.postMessage(Object.assign({ crewReact: true }, m), "*");
    const errOf = (e, extra) => Object.assign({
      message: String((e && e.message) || e), name: String((e && e.name) || ""), stack: String((e && e.stack) || "").slice(0, 4000),
    }, extra || {});
    const revive = (v) => {
      if (Array.isArray(v)) return v.map(revive);
      if (v && typeof v === "object") {
        if (v.$crew === "fn") return function () {};
        if (v.$crew === "date") return new Date();
        const o = {};
        for (const k of Object.keys(v)) o[k] = revive(v[k]);
        return o;
      }
      return v;
    };
    const isComp = (v) => typeof v === "function" || (!!v && typeof v === "object" && typeof v.$$typeof === "symbol");
    let React = null, root = null, version = 0, mods = {}, Boundary = null, Done = null, legacy = null;

    function wrap(el) {
      const h = React.createElement;
      for (const p of cfg.providers.slice().reverse()) {
        const m = mods[p.kind];
        if (!m) continue;
        if (p.kind === "router" && m.MemoryRouter) el = h(m.MemoryRouter, null, el);
        else if (p.kind === "query" && m.QueryClientProvider && m.QueryClient) {
          if (!mods.client) mods.client = new m.QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
          el = h(m.QueryClientProvider, { client: mods.client }, el);
        } else if (p.kind === "mui" && m.ThemeProvider && m.createTheme) {
          // Crew's mode, and its page colour behind the component (CssBaseline paints the body with it).
          const palette = { mode: cfg.dark ? "dark" : "light" };
          if (/^#[0-9a-f]{3,8}$/i.test(cfg.page || "")) palette.background = { default: cfg.page };
          if (!mods.theme) mods.theme = m.createTheme({ palette });
          el = h(m.ThemeProvider, { theme: mods.theme }, m.CssBaseline ? h(m.CssBaseline) : null, el);
        }
      }
      return el;
    }

    async function show(entry, order, props) {
      const v = ++version;
      let ns;
      try { ns = await import(entry); }
      catch (e) { if (v === version) post({ type: "error", phase: "load", error: errOf(e) }); return; }
      if (v !== version) return;
      const picked = pickComponent(ns, order, isComp);
      if (!picked) {
        // A file that draws itself (main.tsx: createRoot(#root).render(<App />)) has shown something by now.
        setTimeout(() => {
          if (v !== version) return;
          const el = document.getElementById("root");
          if (el && el.childNodes.length && !root) post({ type: "rendered", name: null });
          else post({ type: "empty" });
        }, 300);
        return;
      }
      const h = React.createElement;
      const given = picked.story ? (picked.args || {}) : revive((props && props[picked.name]) || {});
      const render = picked.render;
      const inner = render ? h(function Story() { return render(given, { args: given }); }) : h(picked.component, given);
      const name = picked.name === "default" ? (picked.component.displayName || picked.component.name || cfg.component || "default") : picked.name;
      const el = h(Boundary, { key: v, name }, h(React.Suspense, { fallback: null }, wrap(inner), h(Done, { v, name })));
      if (legacy) legacy(el, document.getElementById("root"));
      else {
        if (!root) root = cfg.createRoot(document.getElementById("root"));
        root.render(el);
      }
    }

    async function start() {
      try {
        const r = await import("react");
        React = r.default && r.default.createElement ? r.default : r;
        try {
          const c = await import("react-dom/client");
          cfg.createRoot = (c.default && c.default.createRoot) || c.createRoot;
        } catch { /* React 17 */ }
        if (!cfg.createRoot) {
          const d = await import("react-dom");
          legacy = (d.default || d).render;
        }
        for (const p of cfg.providers) {
          try { mods[p.kind] = await import(p.from); }
          catch (e) { post({ type: "warn", error: errOf(e, { provider: p.from }) }); }
        }
        Boundary = class extends React.Component {
          constructor(p) { super(p); this.state = { error: null }; }
          static getDerivedStateFromError(error) { return { error }; }
          componentDidCatch(error, info) {
            post({ type: "error", phase: "render", error: errOf(error, { componentStack: String((info && info.componentStack) || "").slice(0, 2000), component: this.props.name }) });
          }
          render() { return this.state.error ? null : this.props.children; }
        };
        Done = function Done(p) {
          React.useEffect(() => { post({ type: "rendered", name: p.name }); }, [p.v]);
          return null;
        };
      } catch (e) {
        post({ type: "error", phase: "react", error: errOf(e) });
        return;
      }
      window.addEventListener("message", (e) => {
        const m = e.data;
        if (e.source !== parent || !m || m.type !== "swap") return;
        show(m.entry, m.order, m.props);
      });
      await show(cfg.entry, cfg.order, cfg.props);
    }
    start();
  }

  const colour = (v, fallback) => (/^[#\w(),.%\s-]{1,64}$/.test(String(v || "").trim()) && String(v).trim() ? String(v).trim() : fallback);
  const escAttr = (s) => String(s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
  const inline = (v) => JSON.stringify(v).replace(/</g, "\\u003c").replace(/\u2028/g, "\\u2028").replace(/\u2029/g, "\\u2029");

  /**
   * The frame's page: the stubs first, then the import map, then the frame's script. `look` is Crew's theme
   * ({ dark, page, text }): the page colour around the component, its text colour where the component sets none.
   */
  function frameHtml(p, look) {
    const l = look || {};
    const dark = !!l.dark;
    const page = colour(l.page, dark ? "#1a1a1a" : "#ffffff");
    const cfg = { entry: p.entry, order: p.order, props: p.props, providers: p.providers, dark, page, component: p.component || null };
    const env = { NODE_ENV: "development", MODE: "development", DEV: true, PROD: false, SSR: false, BASE_URL: "/", PUBLIC_URL: "" };
    const stubs = `(${installStorage})(window);(${installStubs})(window, ${emptyAnswer}, function () { if (!window.__crewTold) { window.__crewTold = true; parent.postMessage({ crewReact: true, type: "api" }, "*"); } });`;
    return "<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\">"
      + (p.base ? `<base href="${escAttr(p.base)}">` : "")
      + `<style>:where(html){color-scheme:${dark ? "dark" : "light"}}`
      + `:where(body){margin:0;padding:16px;background:${page};color:${colour(l.text, dark ? "#ededed" : "#1a1a1a")};`
      + `font:14px/1.5 "Segoe UI Variable Text","Segoe UI",system-ui,sans-serif}</style>`
      + `<script>"use strict";window.__crewEnv=${inline(env)};${stubs}</script>`
      + `<script type="importmap">${inline({ imports: p.imports })}</script>`
      + `<script>"use strict";const pickComponent=${pickComponent};(${frameMain})(${inline(cfg)});</script>`
      + "</head><body><div id=\"root\"></div></body></html>";
  }

  // ---------------------------------------------------------------- errors for people

  /** An address, data: module or esm.sh build in an error, made short: src/Card.tsx, "a module", react-router-dom. */
  function shorten(text, top) {
    return String(text || "")
      .replace(/data:text\/javascript[^\s'")]*/g, "a module")
      .replace(/https:\/\/esm\.sh\/[^\s'")]+/g, (u) => esmPackage(u) || u)
      .replace(/https?:\/\/[^\s'")]+/g, (u) => (top && u.startsWith(top) ? decodeURIComponentSafe(u.slice(top.length)) : u));
  }

  /** The package an esm.sh address loads ("https://esm.sh/@mui/material@5&dev/Button" → "@mui/material"). */
  function esmPackage(url) {
    const m = /^https:\/\/esm\.sh\/(?:v\d+\/)?(?:\*)?((?:@[^/@]+\/)?[^/@&?]+)/.exec(String(url));
    return m ? m[1] : null;
  }

  /** The first place in a stack that is one of the project's files: "src/Card.tsx, line 14". */
  function whereOf(stack, top) {
    if (!top) return "";
    const re = new RegExp(`${top.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}([^\\s:)]+):(\\d+)`);
    const m = re.exec(String(stack || ""));
    return m ? `${decodeURIComponentSafe(m[1])}, line ${m[2]}` : "";
  }

  /**
   * A short, clear message for an error the frame reported: { title, detail, where }. It names the import or provider
   * that's missing when it can tell; otherwise the error's first line.
   */
  function explain(err, ctx) {
    const c = ctx || {};
    const raw = String((err && err.message) || err || "");
    const first = shorten(raw.split("\n")[0], c.top).slice(0, 300);
    const where = whereOf(err && err.stack, c.top);
    const name = c.component || (err && err.component) || "The component";
    let m;
    if ((m = /^Error transforming (.+?): ([^\n]*)/.exec(raw))) {
      const at = /\((\d+):\d+\)\s*$/.exec(m[2]);
      return { title: `${m[1]} doesn't compile`, detail: m[2].replace(/\s*\(\d+:\d+\)\s*$/, ""), where: at ? `${m[1]}, line ${at[1]}` : "" };
    }
    const gone = (spec, from) => ({ title: `Can't find "${spec}"`, detail: `Imported by ${from}: no such file, with or without .tsx, .ts, .jsx or .js, nor an index file in that folder.`, where: "" });
    if ((m = /^Can't find "([^"]+)" \(imported by ([^)]+)\)/.exec(raw))) return gone(m[1], m[2]);
    if ((m = /crew:missing\/\d+\?spec=([^&'"\s]*)&from=([^'"\s]*)/.exec(raw))) return gone(decodeURIComponentSafe(m[1]), decodeURIComponentSafe(m[2]));
    if ((m = /^Can't read (.+)$/.exec(raw))) return { title: `Can't read ${m[1]}`, detail: "The file couldn't be read from the repo.", where: "" };
    if ((m = /Failed to resolve module specifier ["']([^"']+)["']/.exec(raw))) return { title: `Can't load "${m[1]}"`, detail: "It isn't a file the preview found, nor a package it could load.", where };
    if ((m = /does not provide an export named ['"]?([^'"\s]+)['"]?/.exec(raw))) {
      const from = /requested module ['"]([^'"]+)['"]/.exec(raw);
      const mod = from ? shorten(from[1], c.top) : "the module";
      return { title: `"${m[1]}" isn't exported by ${mod}`, detail: first, where };
    }
    if (/Failed to fetch dynamically imported module|error loading dynamically imported module|Importing a module script failed|Failed to load module script/i.test(raw)) {
      const u = /https:\/\/esm\.sh\/[^\s'")]+/.exec(raw);
      if (u) return { title: `Couldn't load ${esmPackage(u[0]) || "a package"}`, detail: "esm.sh didn't send it: check the connection, or the package's name and version in package.json.", where: "" };
      return { title: "A module couldn't be loaded", detail: first, where };
    }
    if (/may be used only in the context of a <Router>|outside a <Router>|useNavigate\(\) may be used|useHref\(\) may be used|useLocation\(\) may be used/i.test(raw)) {
      return { title: "It needs a router", detail: c.router ? first : "It uses react-router, but react-router isn't imported where the preview can see it: open the page that renders it.", where };
    }
    if (/No QueryClient set/i.test(raw)) return { title: "It needs a QueryClientProvider", detail: first, where };
    if (/react-redux context value|could not find "store"|could not find react-redux/i.test(raw)) return { title: "It needs a Redux store", detail: "The preview doesn't make react-redux's <Provider>: open a component that renders it, or its store.", where };
    if (/Invalid hook call/i.test(raw)) return { title: "Two copies of React", detail: first, where };
    if (/Element type is invalid/i.test(raw)) return { title: "It draws a component that's undefined", detail: "A default import that should be named (or the reverse), or an export that doesn't exist.", where };
    if (c.phase === "react") return { title: "React couldn't be loaded", detail: /fetch|load/i.test(raw) ? "esm.sh didn't send it: check the connection." : first, where: "" };
    if (c.phase === "load") return { title: "The file couldn't run", detail: first, where };
    return { title: `${name} threw an error`, detail: first, where };
  }

  return {
    scan, stripComments, findImports, rewriteImports, rewriteMeta, exportNames, defaultExportName,
    closeOf, splitTop, findType, literalMembers, membersOf, sampleType, sampleProps, propsDecl,
    extOf, splitQuery, kindOf, transformsFor, packageName, candidates, parseJsonc, pinVersion, dependencies, versionOf,
    externalsFor, esmUrl, esmFile, packageMap, cssAbsolute, cssClasses, styleModule, assetModule, dataUrl, shortPath,
    findProject, aliasTargets, buildGraph, detectProviders, plan,
    emptyAnswer, installStubs, installStorage, pickComponent, frameMain, frameHtml, shorten, esmPackage, whereOf, explain,
  };
});
