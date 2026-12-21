// The code editor's text work that needs no Monaco: which lines a statement spans (Move Statement), the file's
// definitions (Alt+Up / Alt+Down, File Structure, sticky scroll), a line diff (Format on the selected lines only), a
// tag's partner (linked editing), how a paste is indented, Python's Enter and else:, what Rename may touch, and the
// file's own rules on save. Lines are 0-based here; editing.js turns them into Monaco's ranges. Tested by
// tests/diffview/textops.test.mjs.

const indentOf = (s) => s.length - s.trimStart().length;
const blank = (s) => s.trim() === '';
const leading = (s) => s.match(/^[ \t]*/)[0];

/** A line's code without its strings and its comment (# or //), so brackets and colons in them don't count. */
export function codeOf(line) {
  let out = '';
  for (let i = 0; i < line.length; i++) {
    const c = line[i];
    if (c === '"' || c === "'" || c === '`') {
      let j = i + 1;
      while (j < line.length && line[j] !== c) j += line[j] === '\\' ? 2 : 1;
      out += c + c; // the string, emptied (one still open at the line's end goes to the end)
      i = j;
    } else if ((c === '#' || (c === '/' && line[i + 1] === '/')) && (i === 0 || /\s/.test(line[i - 1]))) break;
    else out += c;
  }
  return out;
}

/** Opening minus closing brackets on a line (strings and comments left out). */
export function bracketDelta(line) {
  let d = 0;
  for (const c of codeOf(line)) {
    if (c === '(' || c === '[' || c === '{') d++;
    else if (c === ')' || c === ']' || c === '}') d--;
  }
  return d;
}

/** A Python block's header: ends with a colon once strings and the comment are left out. */
const opensBlock = (line) => /:\s*$/.test(codeOf(line));
const closes = (line) => /^\s*[}\])]/.test(line);

// ---------------------------------------------------------------- statements (Move Statement Up / Down)

/** The first line of the statement whose own first line is `i`: decorators above a def or class come with it. */
export function statementStart(lines, i) {
  let s = i;
  while (s > 0 && /^\s*@/.test(lines[s - 1]) && indentOf(lines[s - 1]) === indentOf(lines[i])) s--;
  return s;
}

/**
 * The last line of the statement starting at `i`: its decorators' def, brackets left open until they close (a call over
 * several lines, a brace block with its closing line), and a block header's (`:`) lines indented under it.
 */
export function statementEnd(lines, i) {
  let j = i;
  while (j + 1 < lines.length && /^\s*@/.test(lines[j])) j++;
  const base = indentOf(lines[i]);
  let depth = 0;
  for (; j < lines.length; j++) {
    depth += bracketDelta(lines[j]);
    if (depth <= 0) break;
  }
  if (j >= lines.length) return lines.length - 1;
  if (!opensBlock(lines[j])) return j;
  let end = j;
  for (let k = j + 1; k < lines.length; k++) {
    if (blank(lines[k])) continue;
    if (indentOf(lines[k]) <= base) break;
    end = k;
  }
  return end;
}

/**
 * Moves the statement at line `i` over its neighbour above (dir -1) or below (+1), at the same indent: a whole def with
 * its body, an if with its block, one line. The blank lines between the two stay between them. Null at a block's edge
 * (nothing to swap with there: PyCharm doesn't move a statement out of its block either). Gives the lines it rewrites
 * (`from`..`to`, inclusive), their new text, where the moved statement was (`was`) and where it lands (`at`).
 */
export function moveStatement(lines, i, dir) {
  if (i < 0 || i >= lines.length) return null;
  let s = i;
  // On a closing line (a lone } or ) ): the statement it closes.
  if (closes(lines[i])) {
    for (let k = i - 1; k >= 0; k--) {
      if (!blank(lines[k]) && indentOf(lines[k]) === indentOf(lines[i]) && statementEnd(lines, k) >= i) { s = k; break; }
      if (!blank(lines[k]) && indentOf(lines[k]) < indentOf(lines[i])) break;
    }
  }
  if (blank(lines[s])) return null;
  s = statementStart(lines, s);
  const e = statementEnd(lines, s);
  const base = indentOf(lines[s]);
  let other;
  if (dir < 0) {
    let last = s - 1; // the neighbour's last line, over the blank ones
    while (last >= 0 && blank(lines[last])) last--;
    if (last < 0) return null;
    for (let k = last; k >= 0; k--) {
      if (blank(lines[k])) continue;
      if (indentOf(lines[k]) < base) return null; // the block's header: the top of the block
      if (indentOf(lines[k]) > base || closes(lines[k])) continue; // inside the one above, or its closing line
      if (statementEnd(lines, statementStart(lines, k)) === last) { other = [statementStart(lines, k), last]; break; }
    }
    if (!other) return null;
  } else {
    let first = e + 1; // the neighbour's first line, past the blank ones
    while (first < lines.length && blank(lines[first])) first++;
    if (first >= lines.length) return null;
    if (indentOf(lines[first]) < base || closes(lines[first])) return null; // the block's end
    other = [first, statementEnd(lines, first)];
  }
  const moved = lines.slice(s, e + 1);
  const passed = lines.slice(other[0], other[1] + 1);
  if (dir < 0) {
    const gap = lines.slice(other[1] + 1, s);
    return { from: other[0], to: e, text: [...moved, ...gap, ...passed], was: [s, e], at: [other[0], other[0] + moved.length - 1] };
  }
  const gap = lines.slice(e + 1, other[0]);
  return { from: s, to: other[1], text: [...passed, ...gap, ...moved], was: [s, e], at: [other[1] - moved.length + 1, other[1]] };
}

// ---------------------------------------------------------------- definitions (Alt+Up / Alt+Down, File Structure)

const DEFS = [
  { rx: /^(\s*)(?:async\s+)?(def)\s+([A-Za-z_]\w*)/, kind: 'function', python: true },
  { rx: /^(\s*)(class)\s+([A-Za-z_]\w*)/, kind: 'class', python: true },
  { rx: /^(\s*)(?:export\s+)?(?:default\s+)?(?:declare\s+)?(?:async\s+)?(function\*?)\s+([A-Za-z_$][\w$]*)/, kind: 'function' },
  { rx: /^(\s*)(?:export\s+)?(?:default\s+)?(?:declare\s+)?(?:abstract\s+)?(?:(?:public|private|protected|internal|static|sealed|partial|final|open|data|pub(?:\([^)]*\))?)\s+)*(class|interface|enum|struct|record|trait|object|impl|namespace|module)\s+([A-Za-z_$][\w$]*)/, kind: 'class' },
  { rx: /^(\s*)(?:export\s+)?(?:const|let|var)\s+()([A-Za-z_$][\w$]*)\s*(?::[^=]+)?=\s*(?:async\s*)?(?:function\b|\([^)]*\)\s*(?::[^=]*)?=>|[A-Za-z_$][\w$]*\s*=>)/, kind: 'function' },
  { rx: /^(\s*)(?:pub(?:\([^)]*\))?\s+)?(?:const\s+)?(?:async\s+)?(?:unsafe\s+)?(?:extern\s+"[^"]*"\s+)?(fn)\s+([A-Za-z_]\w*)/, kind: 'function' },
  { rx: /^(\s*)(func)\s+(?:\([^)]*\)\s*)?([A-Za-z_]\w*)/, kind: 'function' },
  { rx: /^(\s*)(?:(?:public|private|protected|internal|override|suspend|inline|open)\s+)*(fun)\s+(?:<[^>]*>\s*)?(?:[\w.]+\.)?([A-Za-z_]\w*)/, kind: 'function' },
];
// A method in a C-like class body: modifiers / a return type, a name, ( … ) and a body brace (here or on the next line).
const METHOD = /^(\s*)(?:(?:public|private|protected|internal|static|async|override|virtual|abstract|sealed|final|extern|unsafe|readonly|get|set|synchronized|native|constexpr|inline)\s+)*(?:[\w<>[\],.?*&:]+\s+)*?([A-Za-z_$][\w$]*)\s*(?:<[^>]*>)?\s*\([^;]*\)\s*(?::\s*[^{;]+)?(?:\s*(?:throws|where)\s+[^{;]+)?\s*(?:=>.*|\{.*)?$/;
const NOT_METHODS = new Set(['if', 'for', 'foreach', 'while', 'switch', 'catch', 'return', 'new', 'else', 'do', 'using', 'lock', 'fixed', 'sizeof', 'typeof', 'nameof', 'await', 'throw', 'yield', 'super', 'this', 'function', 'with', 'elif', 'print']);

/** The file's definitions, in order: { line, col (the name's), name, kind ('class' or 'function'), indent }. */
export function definitions(lines, language = '') {
  const out = [];
  const python = language === 'python';
  for (let i = 0; i < lines.length; i++) {
    const text = lines[i];
    if (text.length > 400 || blank(text)) continue;
    let hit = null;
    for (const d of DEFS) {
      if (python && !d.python) continue;
      const m = d.rx.exec(text);
      if (m) { hit = { indent: m[1].length, name: m[3], kind: d.kind }; break; }
    }
    if (!hit && !python) {
      const m = METHOD.exec(text);
      if (m && !NOT_METHODS.has(m[2]) && !/;\s*$/.test(text)) {
        const rest = text.slice(text.indexOf('(', m[1].length));
        const body = /\{\s*(?:\/\/.*)?$/.test(rest) || /^\s*\{/.test(lines[i + 1] ?? '') || /^\([^)]*\)\s*(?::[^=]*)?=>/.test(rest);
        if (body && !/^\([^)]*["'`]/.test(rest)) hit = { indent: m[1].length, name: m[2], kind: 'function' }; // not a call: foo('x', () => {
      }
    }
    if (hit) out.push({ line: i, col: text.indexOf(hit.name, hit.indent), ...hit });
  }
  return out;
}

/** The last line of a definition: its block, or the braces opening on the line below its signature. */
function definitionEnd(lines, i) {
  const e = statementEnd(lines, i);
  if (e !== i || /[{:]\s*$/.test(codeOf(lines[i]))) return e;
  let k = i + 1;
  while (k < lines.length && blank(lines[k])) k++;
  return k < lines.length && /^\s*\{/.test(lines[k]) ? statementEnd(lines, k) : e;
}

/** Markdown's headings, outside fenced code: { line, col, name, kind: 'heading', level }. */
function headings(lines) {
  const out = [];
  let fence = null;
  lines.forEach((text, i) => {
    const f = /^\s*(```+|~~~+)/.exec(text);
    if (f) { if (!fence) fence = f[1][0]; else if (f[1][0] === fence) fence = null; return; }
    if (fence) return;
    const m = /^(#{1,6})\s+(.+?)\s*#*\s*$/.exec(text);
    if (m) out.push({ line: i, col: m[1].length + 1, name: m[2], kind: 'heading', level: m[1].length });
  });
  return out;
}

/**
 * The file's structure as a tree: each definition (or Markdown heading) with the line it ends on and what's defined
 * inside it ({ …definition, end, children }). File Structure (Ctrl+F12) lists it; sticky scroll pins its headers.
 */
export function outline(lines, language = '') {
  let items;
  if (language === 'markdown') {
    const hs = headings(lines);
    items = hs.map((h, n) => {
      const next = hs.slice(n + 1).find((x) => x.level <= h.level);
      return { ...h, end: next ? next.line - 1 : lines.length - 1 };
    });
  } else items = definitions(lines, language).map((d) => ({ ...d, end: definitionEnd(lines, d.line) }));
  const roots = [];
  const stack = [];
  for (const it of items) {
    it.children = [];
    while (stack.length && stack.at(-1).end < it.line) stack.pop();
    (stack.length ? stack.at(-1).children : roots).push(it);
    stack.push(it);
  }
  return roots;
}

// ---------------------------------------------------------------- Rename (Shift+F6): what it may touch

const escapeRx = (s) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/**
 * The lines a rename of `name` (at line `line`) stays within: the function around it when the name is one of its own
 * (a parameter, or assigned there, and not global), as [first, last]; null for the whole file. Python, JavaScript and
 * TypeScript; any other language renames in the whole file.
 */
export function renameScope(lines, line, name, language) {
  if (!['python', 'javascript', 'typescript'].includes(language)) return null;
  let fn = null;
  const walk = (items) => {
    for (const it of items) {
      if (it.line > line || line > it.end) continue;
      if (it.kind === 'function') fn = it;
      walk(it.children);
    }
  };
  walk(outline(lines, language));
  if (!fn || fn.name === name) return null; // a function's own name belongs to the code around it
  const n = escapeRx(name);
  const word = `(?<![\\w$.])${n}(?![\\w$])`;
  // The signature: from the def to the line its parameters close on.
  let sigEnd = fn.line;
  for (let depth = 0, k = fn.line; k <= fn.end; k++) {
    for (const c of codeOf(lines[k])) depth += c === '(' ? 1 : c === ')' ? -1 : 0; // its parameters' brackets only
    sigEnd = k;
    if (depth <= 0) break;
  }
  const signature = lines.slice(fn.line, sigEnd + 1).join('\n');
  const afterName = signature.slice(signature.indexOf(fn.name) + fn.name.length);
  const inParams = new RegExp(word).test(codeOf(afterName.split('=>')[0]));
  const body = lines.slice(sigEnd + 1, fn.end + 1).map(codeOf);
  let assigned;
  if (language === 'python') {
    if (body.some((l) => new RegExp(`^\\s*(?:global|nonlocal)\\b.*\\b${n}\\b`).test(l))) return null;
    assigned = body.some((l) => new RegExp(
      `^\\s*(?:\\(?\\s*(?:[\\w$.]+\\s*,\\s*)*${word}\\s*(?:,[^=]*)?\\)?\\s*(?:[-+*/%&|^@]|//|\\*\\*|<<|>>)?=(?!=)` +
      `|for\\s+[^:]*${word}[^:]*\\s+in\\b|.*\\bas\\s+${word}|(?:async\\s+)?def\\s+${word}|class\\s+${word}` +
      `|(?:from\\s+\\S+\\s+)?import\\s+.*${word})`).test(l));
  } else {
    assigned = body.some((l) => new RegExp(
      `(?:\\b(?:let|const|var)\\s+(?:${word}|[{[][^=]*${word})|\\bfunction\\s+${word}|\\bcatch\\s*\\(\\s*${word}|\\b(?:class)\\s+${word})`).test(l));
  }
  return inParams || assigned ? [fn.line, fn.end] : null;
}

// ---------------------------------------------------------------- a line diff (Format on the selected lines only)

/**
 * The stretches where `b` differs from `a` (arrays of lines), as hunks { aStart, aEnd, bStart, bEnd } (end exclusive),
 * from Myers' diff. Past `maxD` changes it gives up and calls all of the middle one hunk.
 */
export function lineDiff(a, b, maxD = 4000) {
  let s = 0;
  while (s < a.length && s < b.length && a[s] === b[s]) s++;
  let ea = a.length, eb = b.length;
  while (ea > s && eb > s && a[ea - 1] === b[eb - 1]) { ea--; eb--; }
  const n = ea - s, m = eb - s;
  if (n === 0 && m === 0) return [];
  const whole = [{ aStart: s, aEnd: ea, bStart: s, bEnd: eb }];
  if (n === 0 || m === 0) return whole;
  const off = n + m + 1;
  const v = new Int32Array(2 * off + 2);
  const snaps = []; // snaps[d]: v for diagonals -d..d after step d
  let last = -1;
  outer: for (let d = 0; d <= Math.min(n + m, maxD); d++) {
    for (let k = -d; k <= d; k += 2) {
      let x = k === -d || (k !== d && v[off + k - 1] < v[off + k + 1]) ? v[off + k + 1] : v[off + k - 1] + 1;
      let y = x - k;
      while (x < n && y < m && a[s + x] === b[s + y]) { x++; y++; }
      v[off + k] = x;
      if (x >= n && y >= m) { snaps.push(v.slice(off - d, off + d + 1)); last = d; break outer; }
    }
    snaps.push(v.slice(off - d, off + d + 1));
  }
  if (last < 0) return whole;
  const ops = [];
  let x = n, y = m;
  for (let d = last; d > 0; d--) {
    const prev = snaps[d - 1];
    const at = (k) => prev[k + d - 1];
    const k = x - y;
    const down = k === -d || (k !== d && at(k - 1) < at(k + 1));
    const pk = down ? k + 1 : k - 1;
    const px = at(pk), py = px - pk;
    ops.push(down ? ['ins', px, py] : ['del', px, py]);
    x = px; y = py;
  }
  ops.reverse();
  const hunks = [];
  for (const [op, ax, by] of ops) {
    const h = hunks.at(-1);
    const [a0, b0] = [s + ax, s + by];
    if (h && h.aEnd === a0 && h.bEnd === b0) {
      if (op === 'del') h.aEnd++; else h.bEnd++;
    } else hunks.push({ aStart: a0, aEnd: a0 + (op === 'del' ? 1 : 0), bStart: b0, bEnd: b0 + (op === 'ins' ? 1 : 0) });
  }
  return hunks;
}

/**
 * The hunks that touch lines first..last of `a` (0-based, inclusive); new lines count when they go in between them. A
 * stretch changed line for line (a formatter's spacing) splits into its lines, so only the selected ones change.
 */
export function hunksIn(hunks, first, last) {
  const fine = hunks.flatMap((h) => (h.aEnd - h.aStart > 1 && h.aEnd - h.aStart === h.bEnd - h.bStart
    ? Array.from({ length: h.aEnd - h.aStart }, (_, i) => ({ aStart: h.aStart + i, aEnd: h.aStart + i + 1, bStart: h.bStart + i, bEnd: h.bStart + i + 1 }))
    : [h]));
  return fine.filter((h) => (h.aEnd > h.aStart ? h.aStart <= last && h.aEnd - 1 >= first : h.aStart > first && h.aStart <= last));
}

/** `a` with only these hunks of the change to `b` made. */
export function applyHunks(a, b, hunks) {
  const out = a.slice();
  for (const h of [...hunks].sort((p, q) => q.aStart - p.aStart)) out.splice(h.aStart, h.aEnd - h.aStart, ...b.slice(h.bStart, h.bEnd));
  return out;
}

// ---------------------------------------------------------------- HTML / JSX tag pairs (linked editing)

const VOID_TAGS = new Set(['area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input', 'link', 'meta', 'source', 'track', 'wbr', 'param', 'keygen']);

/** Whether the tag starting at `from` (just after its name) closes itself (`/>`), skipping quoted attribute values. */
function selfClosing(text, from) {
  let q = null;
  let braces = 0;
  for (let i = from; i < text.length && i < from + 5000; i++) {
    const c = text[i];
    if (q) { if (c === q) q = null; continue; }
    if (c === '"' || c === "'") q = c;
    else if (c === '{') braces++;
    else if (c === '}') braces--;
    else if (c === '>' && braces <= 0) return text[i - 1] === '/';
  }
  return false;
}

/**
 * The tag name at `offset` and its partner: { open: [start, end], close: [start, end] } (offsets of the two names), or
 * null when the caret isn't on a tag's name or the tag has no partner (a void or self-closing one).
 */
export function tagPair(text, offset) {
  if (text.length > 400_000) return null;
  const word = /[\w:.-]/;
  let s = offset, e = offset;
  while (s > 0 && word.test(text[s - 1])) s--;
  while (e < text.length && word.test(text[e])) e++;
  const name = text.slice(s, e);
  if (!/^[A-Za-z][\w:.-]*$/.test(name)) return null;
  const closing = text[s - 1] === '/' && text[s - 2] === '<';
  if (!closing && text[s - 1] !== '<') return null;
  if (!closing && (VOID_TAGS.has(name.toLowerCase()) || selfClosing(text, e))) return null;
  const rx = /<(\/?)([A-Za-z][\w:.-]*)/g;
  const tags = [];
  for (let m; (m = rx.exec(text));) {
    if (m[2] !== name) continue;
    const at = m.index + 1 + m[1].length;
    tags.push({ at, end: at + m[2].length, closing: m[1] === '/', self: m[1] !== '/' && selfClosing(text, at + m[2].length) });
  }
  const me = tags.findIndex((t) => t.at === s);
  if (me < 0) return null;
  let depth = 0;
  if (!closing) {
    for (let i = me + 1; i < tags.length; i++) {
      const t = tags[i];
      if (t.self) continue;
      if (!t.closing) depth++;
      else if (depth === 0) return { open: [s, e], close: [t.at, t.end] };
      else depth--;
    }
  } else {
    for (let i = me - 1; i >= 0; i--) {
      const t = tags[i];
      if (t.self) continue;
      if (t.closing) depth++;
      else if (depth === 0) return { open: [t.at, t.end], close: [s, e] };
      else depth--;
    }
  }
  return null;
}

// ---------------------------------------------------------------- paste: the block at the caret's indent

/**
 * A paste of several lines at a caret that has only indent before it (`before`, not empty): the block keeps its own
 * shape, moved so its first line starts at the caret, as PyCharm's "indent block" paste. A first line copied without
 * its indent (selected from its first character) is placed by the lines after it. The new lines (the first one without
 * indent: it follows `before`), or null to leave the paste as it is (one line, a caret after code or at the margin).
 */
export function pasteIndent(lines, before, { tabSize = 4, indentSize = tabSize, insertSpaces = true } = {}) {
  if (lines.length < 2 || before === '' || /\S/.test(before)) return null;
  const width = (ws) => [...ws].reduce((n, c) => (c === '\t' ? n + tabSize - (n % tabSize) : n + 1), 0);
  const rest = lines.slice(1).filter((l) => !blank(l));
  if (!rest.length) return null;
  const w0 = leading(lines[0]);
  let orig;
  if (w0.length) orig = width(w0);
  else {
    const minRest = Math.min(...rest.map((l) => width(leading(l))));
    const last = rest.at(-1);
    if (closes(last)) orig = width(leading(last)); // a block copied from its header to its closing brace
    else if (/[:{([]\s*$/.test(codeOf(lines[0]))) orig = Math.max(0, minRest - indentSize);
    else orig = minRest;
  }
  const target = width(before);
  const make = (n) => (insertSpaces ? ' '.repeat(n) : '\t'.repeat(Math.floor(n / tabSize)) + ' '.repeat(n % tabSize));
  const out = [lines[0].slice(w0.length)];
  for (let i = 1; i < lines.length; i++) {
    const l = lines[i];
    if (blank(l)) { out.push(''); continue; }
    out.push(make(Math.max(0, target + width(leading(l)) - orig)) + l.slice(leading(l).length));
  }
  return out.every((l, i) => l === lines[i]) ? null : out;
}

// ---------------------------------------------------------------- Python: Enter indents after a header, dedents after return

export const PY_INDENT_AFTER = /^\s*(?:async\s+)?(?:def|class|for|if|elif|else|while|try|with|finally|except|match|case)\b.*:\s*(?:#.*)?$/;
export const PY_DEDENT_AFTER = /^\s+(?:pass|break|continue|raise|return)\b(?!.*[([{,\\]\s*(?:#.*)?$).*$/;
export const PY_DECREASE = /^\s*(?:else|finally|(?:elif|except)\b.*?)\s*:\s*(?:#.*)?$/;

const PARTNERS = { else: ['if', 'elif', 'for', 'while', 'try', 'except'], elif: ['if', 'elif'], except: ['try', 'except'], finally: ['try', 'except', 'else'] };

/**
 * The indent an else: / elif …: / except …: / finally: just typed takes: the one of the if, try or loop it belongs to,
 * the nearest one up at a smaller indent (PyCharm's dedent as the colon is typed). Null to leave it (already lined up
 * with one, or no such statement above).
 */
export function dedentFor(lines, i) {
  const m = /^([ \t]*)(else|elif|except|finally)\b/.exec(lines[i] ?? '');
  if (!m) return null;
  const cur = m[1].length;
  const ok = PARTNERS[m[2]];
  let ceiling = cur + 1; // only lines indented less than this count
  for (let k = i - 1; k >= 0; k--) {
    const t = lines[k];
    if (blank(t)) continue;
    const ind = indentOf(t);
    if (ind >= ceiling) continue;
    const kw = /^\s*(?:async\s+)?(\w+)/.exec(t)?.[1];
    if (ok.includes(kw)) return ind === cur ? null : leading(t);
    if (ind === cur) continue; // a statement of the same body: its header is further up
    if (ind === 0) return null;
    ceiling = ind; // an outer statement: only further out from here
  }
  return null;
}

// ---------------------------------------------------------------- the file's own rules (.editorconfig) on save

/**
 * What saving changes, when .editorconfig asks for it (and only then): trailing spaces and tabs taken off every line
 * but the ones in `keep` (the lines the cursors are on: what's being typed stays), and a line end added at the very
 * end. { trim: [{ line, from }] (0-based line, the column the whitespace starts at), finalNewline }.
 */
export function saveChanges(lines, rules, keep = new Set()) {
  const trim = [];
  if (rules?.trimTrailingWhitespace) {
    lines.forEach((text, i) => {
      if (keep.has(i)) return;
      const from = text.trimEnd().length;
      if (from < text.length) trim.push({ line: i, from });
    });
  }
  const lastLine = lines.at(-1) ?? '';
  const finalNewline = !!rules?.insertFinalNewline && lines.length > 0 && lastLine !== '';
  return { trim, finalNewline };
}

/** Toggle Case: upper case unless the text is upper case already (then lower). */
export const toggleCase = (text) => (text !== text.toUpperCase() ? text.toUpperCase() : text.toLowerCase());
