// The code editor's suggestions (the Git tab's Files), the parts that are plain logic: how a name matches what's typed,
// the order the list shows in, where the caret is (code, a comment, a string; after a member's dot), the names a file
// has in its code, a Python or JS class's members, the project module an import names, and a language's keywords from
// its Monarch grammar. main.js asks Monaco and Crew for the rest. Tested with `node --test tests/diffview`.

/** The most names the list shows at once: typing on narrows it, and asks again. */
/**
 * Python's built-ins the colouring's list (main.js PY_BUILTINS) leaves out: the rest of its exceptions and warnings,
 * and a few names every module has. Suggested as built-ins, not coloured as them.
 */
export const PYTHON_MORE_BUILTINS = ['ArithmeticError', 'AssertionError', 'BaseExceptionGroup', 'BlockingIOError',
  'BrokenPipeError', 'BufferError', 'BytesWarning', 'ChildProcessError', 'ConnectionAbortedError', 'ConnectionError',
  'ConnectionRefusedError', 'ConnectionResetError', 'DeprecationWarning', 'EncodingWarning', 'EOFError',
  'ExceptionGroup', 'FileExistsError', 'FileNotFoundError', 'FloatingPointError', 'FutureWarning', 'GeneratorExit',
  'ImportError', 'ImportWarning', 'IndentationError', 'InterruptedError', 'IsADirectoryError', 'KeyboardInterrupt',
  'LookupError', 'MemoryError', 'ModuleNotFoundError', 'NameError', 'NotADirectoryError', 'OverflowError',
  'PendingDeprecationWarning', 'PermissionError', 'ProcessLookupError', 'RecursionError', 'ReferenceError',
  'ResourceWarning', 'RuntimeWarning', 'StopAsyncIteration', 'SyntaxError', 'SyntaxWarning', 'SystemError',
  'SystemExit', 'TabError', 'TimeoutError', 'UnboundLocalError', 'UnicodeDecodeError', 'UnicodeEncodeError',
  'UnicodeError', 'UnicodeTranslateError', 'UnicodeWarning', 'UserWarning', 'Warning', 'ZeroDivisionError',
  '__import__', '__name__', '__file__', '__doc__', '__package__', '__spec__', '__builtins__', 'exit', 'quit'];

export const LIMIT = 30;

/** Where a name is from, best first: the file itself (or the member asked for), the language's keywords, its built-ins, the project. */
export const GROUP = { here: 0, keyword: 1, builtin: 2, project: 3 };

// ---------------------------------------------------------------- matching

/** A name's words: split at _ - . $ and spaces, before a capital after a small letter (and before the last capital of a run), and between letters and digits. */
export function wordsOf(name) {
  const words = [];
  let start = -1;
  const upper = (c) => c >= 'A' && c <= 'Z';
  const lower = (c) => c >= 'a' && c <= 'z';
  const digit = (c) => c >= '0' && c <= '9';
  for (let i = 0; i <= name.length; i++) {
    const c = i < name.length ? name[i] : '_';
    const cut = c === '_' || c === '-' || c === '.' || c === '$' || c === ' ';
    const boundary = !cut && start >= 0 && i > start && (
      (upper(c) && lower(name[i - 1]))
      || (upper(c) && i + 1 < name.length && lower(name[i + 1]) && upper(name[i - 1]))
      || (digit(c) !== digit(name[i - 1])));
    if ((cut || boundary) && start >= 0) {
      words.push(name.slice(start, i));
      start = -1;
    }
    if (!cut && start < 0) start = i;
  }
  return words;
}

/** The typed letters read as the starts of words, from word `w` on: a letter goes on in the word or starts a later one. */
function humps(words, w, inWord, q, qi) {
  if (qi === q.length) return true;
  const c = q[qi];
  const word = words[w];
  if (inWord === 0) return word[0] === c && humps(words, w, 1, q, qi + 1);
  if (inWord < word.length && word[inWord] === c && humps(words, w, inWord + 1, q, qi + 1)) return true;
  for (let next = w + 1; next < words.length; next++) if (words[next][0] === c && humps(words, next, 1, q, qi + 1)) return true;
  return false;
}

/**
 * How a name matches what's typed, strictly (no typos forgiven): 4 its start as typed, 3 its start in another case,
 * 2 its words' starts from the first word (gtu: get_token_usage, iMP: isMultiPart), 1 from a later word (two letters
 * typed at least: tu finds get_token_usage), 0 not at all. Nothing typed: 1, everything.
 */
export function matchClass(label, typed) {
  if (!typed) return 1;
  if (label.length < typed.length) return 0;
  if (label.startsWith(typed)) return 4;
  const low = label.toLowerCase();
  const q = typed.toLowerCase();
  if (low.startsWith(q)) return 3;
  if (label.length > 80) return 0;
  const letters = q.replace(/[_\-$.]/g, '');
  if (!letters) return 0;
  const words = wordsOf(label).map((w) => w.toLowerCase());
  if (!words.length) return 0;
  if (humps(words, 0, 0, letters, 0)) return 2;
  if (typed.length >= 2) for (let w = 1; w < words.length; w++) if (humps(words, w, 0, letters, 0)) return 1;
  return 0;
}

/** _private after public names, __dunder__ last, unless an underscore is typed. */
function privacy(label, typed) {
  if (typed.startsWith('_')) return 0;
  return label.startsWith('__') ? 2 : label.startsWith('_') ? 1 : 0;
}

/**
 * The list: only the candidates matching what's typed, one per name (the best place it's from, the richest item),
 * best match first, then by where it's from (GROUP), public before _private, nearest first (`distance`, in lines),
 * then alphabetically; at most `limit`. Nothing when all that matches is what's already typed (no list for a word
 * written out). A candidate is { label, group, distance?, weight?, typed?, filterText?, ... }: `typed` when its own
 * range starts elsewhere than the word (an HTML tag after its <), `weight` picks whose fields a name keeps (a
 * language service's item over a word read from the file).
 */
export function rank(candidates, typed, limit = LIMIT) {
  const best = new Map();
  for (const c of candidates) {
    const t = c.typed ?? typed;
    const cls = matchClass(c.filterText ?? c.label, t);
    if (!cls) continue;
    const was = best.get(c.label);
    if (!was) { best.set(c.label, { ...c, cls, t }); continue; }
    const rich = (c.weight ?? 0) > (was.weight ?? 0) ? { ...was, ...c } : { ...c, ...was };
    rich.cls = Math.max(cls, was.cls);
    rich.t = rich.typed ?? typed;
    rich.group = Math.min(c.group, was.group);
    rich.distance = Math.min(c.distance ?? Infinity, was.distance ?? Infinity);
    best.set(c.label, rich);
  }
  const list = [...best.values()];
  if (list.length && list.every((c) => (c.filterText ?? c.label) === c.t && c.t)) return [];
  const far = (c) => (c.distance === undefined || c.distance === Infinity ? 1e9 : c.distance);
  list.sort((a, b) => b.cls - a.cls || a.group - b.group || privacy(a.label, a.t) - privacy(b.label, b.t)
    || far(a) - far(b) || a.label.toLowerCase().localeCompare(b.label.toLowerCase()) || (a.label < b.label ? -1 : a.label > b.label ? 1 : 0));
  return list.slice(0, limit).map((c, i) => {
    const { cls, t, weight, ...item } = c;
    return { ...item, sortText: String(i).padStart(3, '0') };
  });
}

// ---------------------------------------------------------------- a file's code: names, comments, strings

const DOLLAR = new Set(['javascript', 'typescript', 'php', 'shell', 'powershell', 'perl']);
const DASH = new Set(['css', 'scss', 'less', 'html', 'handlebars', 'razor', 'xml']);

/**
 * How to read a language's code, from its language configuration (Monaco's `conf`, a pack's `configuration`): its
 * line and block comments and its string quotes; `$` in names (JS, PHP), `-` in names (CSS). Unknown: # and //
 * comments, " and ' strings.
 */
export function syntaxOf(conf, lang) {
  const c = conf?.comments ?? {};
  const line = typeof c.lineComment === 'string' ? [c.lineComment] : typeof c.lineComment?.comment === 'string' ? [c.lineComment.comment] : [];
  const block = Array.isArray(c.blockComment) && c.blockComment.length === 2 ? [c.blockComment] : [];
  const pairs = conf?.autoClosingPairs ?? [];
  let quotes = [...new Set(pairs.map((p) => (Array.isArray(p) ? p[0] : p?.open)).filter((q) => q === '"' || q === "'" || q === '`'))];
  if (!conf) {
    line.push('#', '//');
    block.push(['/*', '*/']);
    quotes = ['"', "'"];
  }
  return { line: line.filter(Boolean), block, quotes, dollar: DOLLAR.has(lang), dash: DASH.has(lang) };
}

const isDigit = (ch) => ch >= 48 && ch <= 57;
const isLetter = (ch) => (ch >= 65 && ch <= 90) || (ch >= 97 && ch <= 122) || ch === 95 || ch > 127;
const STRING_PREFIX = /^(?:[rRbBuUfF]|[rR][bBfF]|[bBfF][rR])$/;

/**
 * Reads code the way a reader skips comments and strings: `onName(name, start, end)` for each name in the code,
 * `onMark(char, start, end)` for each other character there, and for each string (its quote) and number ('0'). Stops at `stopAt` and says what that offset is in: 'code',
 * 'comment' or 'string' (a string runs to its line's end unless it's a ` or triple-quoted one).
 */
export function lex(text, syntax, onName, onMark, stopAt = -1) {
  const end = stopAt >= 0 ? Math.min(stopAt, text.length) : text.length;
  const openers = new Set([...syntax.line.map((s) => s[0]), ...syntax.block.map((b) => b[0][0]), ...syntax.quotes]);
  const nameChar = (ch) => isLetter(ch) || isDigit(ch) || (syntax.dollar && ch === 36) || (syntax.dash && ch === 45);
  const nameStart = (ch) => isLetter(ch) || (syntax.dollar && ch === 36);
  let i = 0;
  outer: while (i < end) {
    const ch = text.charCodeAt(i);
    const s = text[i];
    if (openers.has(s)) {
      for (const [open, close] of syntax.block) {
        if (!text.startsWith(open, i)) continue;
        const e = text.indexOf(close, i + open.length);
        const to = e < 0 ? text.length : e + close.length;
        if (stopAt >= 0 && (e < 0 ? end <= to : end < to)) return 'comment';
        i = to;
        continue outer;
      }
      for (const lc of syntax.line) {
        if (!text.startsWith(lc, i)) continue;
        const e = text.indexOf('\n', i);
        const to = e < 0 ? text.length : e;
        if (end <= to && stopAt >= 0) return 'comment';
        i = to;
        continue outer;
      }
      if (syntax.quotes.includes(s)) {
        const triple = s !== '`' && text.startsWith(s + s + s, i);
        let j = i + (triple ? 3 : 1);
        let closed = false;
        for (;;) {
          if (j >= text.length) break;
          const c = text[j];
          if (c === '\\') { j += 2; continue; }
          if (triple ? text.startsWith(s + s + s, j) : c === s) { j += triple ? 3 : 1; closed = true; break; }
          if (c === '\n' && !triple && s !== '`') break;
          j++;
        }
        j = Math.min(j, text.length);
        // A string not closed runs to its line's end, the caret there included.
        if (stopAt >= 0 && (closed ? end < j : end <= j)) return 'string';
        onMark?.(s, i, j);
        i = j;
        continue;
      }
    }
    if (isDigit(ch)) {
      const from = i++;
      while (i < text.length && (nameChar(text.charCodeAt(i)) || text[i] === '.')) i++;
      onMark?.('0', from, i);
      continue;
    }
    if (nameStart(ch)) {
      let j = i + 1;
      while (j < text.length && nameChar(text.charCodeAt(j))) j++;
      if (syntax.dash) while (j > i + 1 && text[j - 1] === '-') j--;
      const name = text.slice(i, j);
      // A string's prefix (r"…", f'…', b"…") isn't a name.
      if (!(syntax.quotes.includes(text[j]) && STRING_PREFIX.test(name))) onName?.(name, i, j);
      i = j;
      continue;
    }
    if (s !== ' ' && s !== '\t' && s !== '\n' && s !== '\r') onMark?.(s, i, i + 1);
    i++;
  }
  return 'code';
}

/** What an offset is in: 'code', 'comment' or 'string' (read from the text's start). */
export function placeAt(text, offset, syntax) {
  return lex(text, syntax, null, null, offset);
}

const DEFINES_FUNCTION = new Set(['def', 'function', 'fn', 'func', 'fun', 'sub', 'proc', 'method']);
const DEFINES_CLASS = new Set(['class', 'interface', 'struct', 'enum', 'trait', 'record', 'protocol', 'object', 'type']);

/**
 * The names in a file's code (none from its comments or strings): each with where it is (offsets, in order), how
 * often it's written on its own (`bare`: not as a member after a dot) and what it looks like (a function when
 * def/function names it or a ( follows, a class after class/interface…, a module after import, else a variable), and
 * the names written after a member's dot (. -> ::), by the name before it.
 */
export function scanCode(text, syntax) {
  const names = new Map();
  const members = new Map(); // object name → the names used on it
  const after = new Set(); // every name written after a dot
  let prev = ''; // the name just before (none after a mark)
  let pending = null; // the last name, waiting to see whether a ( follows
  let dotAt = -1; // where the name after a member's dot would start
  let dotObject = '';
  let lastName = '';
  let lastNameEnd = -1;
  const note = (n, kind, strong) => {
    if (!n.kind || n.kind === 'variable' || (strong && n.weak)) { n.kind = kind; n.weak = !strong; }
  };
  const objectBefore = (at) => (lastNameEnd >= 0 && /^\s*$/.test(text.slice(lastNameEnd, at)) ? lastName : '');
  // A member's op follows a name, a closing bracket or a quote, or starts a line (a chain: `\n    .filter(…)`); not
  // a space on its line (Python's `from . import x`).
  const memberOp = (at) => {
    let b = at - 1;
    while (b >= 0 && (text[b] === ' ' || text[b] === '\t')) b--;
    return b >= 0 && (b === at - 1 ? /[\w$)\]}'"`]/.test(text[b]) : text[b] === '\n');
  };
  lex(text, syntax, (name, start, end) => {
    let n = names.get(name);
    if (!n) names.set(name, (n = { at: [], bare: 0, kind: '', weak: true }));
    n.at.push(start);
    if (DEFINES_FUNCTION.has(prev)) note(n, 'function', true);
    else if (DEFINES_CLASS.has(prev) && prev !== 'type') note(n, 'class', true);
    else if (prev === 'import') note(n, 'module', true);
    else if (!n.kind) n.kind = 'variable';
    // Right after a member's dot: a member, of the name before the dot when there is one.
    if (dotAt === start) {
      after.add(name);
      if (dotObject) {
        let set = members.get(dotObject);
        if (!set) members.set(dotObject, (set = new Set()));
        set.add(name);
      }
    } else n.bare++;
    dotAt = -1;
    pending = n;
    prev = name;
    lastName = name;
    lastNameEnd = end;
  }, (ch, at) => {
    if (ch === '(' && pending?.kind === 'variable') note(pending, 'function', false);
    pending = null;
    if ((ch === '-' && text[at + 1] === '>') || (ch === ':' && text[at + 1] === ':')) return; // the op's second character decides
    if (ch === '.' && text[at - 1] !== '.' && text[at + 1] !== '.' && memberOp(at)) {
      dotAt = at + 1;
      dotObject = objectBefore(at);
    } else if (((ch === '>' && text[at - 1] === '-') || (ch === ':' && text[at - 1] === ':')) && memberOp(at - 1)) {
      dotAt = at + 1;
      dotObject = objectBefore(at - 1);
    } else dotAt = -1;
    prev = '';
    lastNameEnd = -1;
  });
  for (const n of names.values()) delete n.weak;
  return { names, members, after };
}

/** Where each line starts (offsets), to tell an offset's line. */
export function lineStarts(text) {
  const starts = [0];
  for (let i = text.indexOf('\n'); i >= 0; i = text.indexOf('\n', i + 1)) starts.push(i + 1);
  return starts;
}

/** The 0-based line of an offset. */
export function lineOf(starts, offset) {
  let lo = 0;
  let hi = starts.length - 1;
  while (lo < hi) {
    const mid = (lo + hi + 1) >> 1;
    if (starts[mid] <= offset) lo = mid; else hi = mid - 1;
  }
  return lo;
}

/**
 * How many lines from `offset` a name's nearest other place is (its places `at`, in order), leaving out one that
 * starts within `skip` characters of `wordStart` (the word being typed). Infinity when it has no other place.
 */
export function nearest(at, offset, wordStart, starts, skip = 0) {
  let lo = 0;
  let hi = at.length;
  while (lo < hi) {
    const mid = (lo + hi) >> 1;
    if (at[mid] < offset) lo = mid + 1; else hi = mid;
  }
  const line = lineOf(starts, offset);
  let best = Infinity;
  for (const i of [lo - 2, lo - 1, lo, lo + 1]) {
    if (i < 0 || i >= at.length || Math.abs(at[i] - wordStart) <= skip) continue;
    best = Math.min(best, Math.abs(lineOf(starts, at[i]) - line));
  }
  return best;
}

// ---------------------------------------------------------------- the caret: a word, or a member after its dot

const OPS = {
  c: ['->', '.'], cpp: ['->', '::', '.'], 'objective-c': ['->', '.'], php: ['->', '::', '.'], rust: ['::', '.'],
  ruby: ['::', '.'], perl: ['->', '::'], csharp: ['.'], css: [], scss: [], less: [], html: [], markdown: [], plaintext: [],
};

/**
 * What's before the caret on its line asks for: a member ({ member: true, object, op }: `self.repo.` gives object
 * 'self.repo'; '' when it's a call or an index, `foo().`) or a word ({ member: false }); null for nothing to suggest
 * (a number's dot, `..`).
 */
export function contextBefore(before, lang) {
  const word = /[A-Za-z_$][\w$]*$/.exec(before);
  const head = word ? before.slice(0, word.index) : before;
  const ops = OPS[lang] ?? ['.'];
  for (const op of ops) {
    if (!head.endsWith(op)) continue;
    const left = head.slice(0, -op.length);
    if (op === '.' && left.endsWith('.')) return null; // .. and ... (a range, a spread)
    if (!left.trim()) return { member: true, object: '', op }; // a chain going on from the line above
    if (/\s$/.test(left)) return null; // nothing right before it: `from . import`, `= .5`
    if (op === '.' && /(?:^|[^\w$.])\d[\w]*$/.test(left)) return null; // a number: 1. 0x1F.
    const chain = /((?:[A-Za-z_$][\w$]*(?:\.|->|::))*[A-Za-z_$][\w$]*)$/.exec(left);
    return { member: true, object: chain ? chain[1] : '', op };
  }
  return { member: false };
}

// ---------------------------------------------------------------- a language's keywords, from its grammar

const SKIP_LIST = /^invalid|Follows$/i; // qsharp's invalidKeywords; C#'s namespaceFollows (keywords again)
const KEYWORD_LIST = /keyword|^(flow|blocks|commands|declarations|linedecls|modifiers|softModifiers|accessmodifiers|specialForms|tagwords|directiveLocations)$/i;
const WORD = /^[A-Za-z_][\w-]*$/;

/**
 * A Monarch grammar's word lists: its keywords (keywords, typeKeywords, flow…) and its built-ins (builtins,
 * constants, types, functions…), each name once, a keyword before a built-in.
 */
export function keywordLists(grammar) {
  const keywords = new Set();
  const builtins = new Set();
  for (const [key, value] of Object.entries(grammar ?? {})) {
    if (!Array.isArray(value) || !value.length || !value.every((v) => typeof v === 'string') || SKIP_LIST.test(key)) continue;
    const into = KEYWORD_LIST.test(key) ? keywords : builtins;
    for (const v of value) if (WORD.test(v)) into.add(v);
  }
  for (const k of keywords) builtins.delete(k);
  return { keywords: [...keywords], builtins: [...builtins] };
}

// ---------------------------------------------------------------- Python: a class's members

const indentOf = (s) => s.length - s.trimStart().length;

/** The file's classes: name, bases, the class line and the last line of its body (0-based), its indent. */
export function pythonClasses(lines) {
  const inString = stringLines(lines);
  const classes = [];
  for (let i = 0; i < lines.length; i++) {
    if (inString[i]) continue;
    const m = /^(\s*)class\s+([A-Za-z_]\w*)\s*(?:\(([^)]*)\))?\s*:/.exec(lines[i]);
    if (!m) continue;
    const indent = m[1].length;
    let end = i;
    for (let j = i + 1; j < lines.length; j++) {
      const t = lines[j];
      if (inString[j]) { end = j; continue; }
      if (t.trim() === '' || t.trimStart().startsWith('#')) continue;
      if (indentOf(t) <= indent) break;
      end = j;
    }
    const bases = (m[3] ?? '').split(',').map((b) => b.trim()).filter((b) => b && !b.includes('=')).map((b) => b.split('.').pop());
    classes.push({ name: m[2], bases, line: i, end, indent });
  }
  return classes;
}

/** Which lines are inside a triple-quoted string (a docstring's lines), roughly: the quotes counted line by line. */
function stringLines(lines) {
  const out = new Array(lines.length).fill(false);
  let open = null;
  for (let i = 0; i < lines.length; i++) {
    if (open) out[i] = true;
    const rx = /"""|'''/g;
    let m;
    while ((m = rx.exec(lines[i]))) {
      if (!open) open = m[0];
      else if (m[0] === open) open = null;
    }
  }
  return out;
}

/**
 * The members `object.` has in this Python file at a 0-based line: for self / cls, the class the line is in; for a
 * class's name, that class. Its methods (properties when @property-like), class attributes, the `self.x = …` it sets
 * anywhere in its body, its nested classes, then what its bases defined in this file add (inherited: true).
 * [{ name, kind: 'method' | 'property' | 'field' | 'class', inherited, owner }]
 */
export function pythonMembers(text, line, object) {
  const lines = text.split(/\r?\n/);
  const inString = stringLines(lines);
  const classes = pythonClasses(lines);
  let target = null;
  if (object === 'self' || object === 'cls') {
    for (const c of classes) if (c.line < line && line <= c.end && (!target || c.line > target.line)) target = c;
  } else {
    target = classes.find((c) => c.name === object && c.indent === 0) ?? classes.find((c) => c.name === object);
  }
  if (!target) return [];
  const out = [];
  const seen = new Set();
  const visit = (c, inherited, depth) => {
    if (!c || depth > 5) return;
    for (const m of classMembers(lines, inString, c, classes)) {
      if (seen.has(m.name)) continue;
      seen.add(m.name);
      out.push({ ...m, inherited, owner: c.name });
    }
    for (const b of c.bases) visit(classes.find((x) => x.name === b && x !== c), true, depth + 1);
  };
  visit(target, false, 0);
  return out;
}

const PY_STATEMENTS = new Set(['pass', 'return', 'break', 'continue', 'raise', 'yield', 'del', 'global', 'nonlocal', 'assert',
  'import', 'from', 'if', 'elif', 'else', 'for', 'while', 'try', 'except', 'finally', 'with', 'lambda', 'match', 'case', 'async', 'await']);

function classMembers(lines, inString, c, classes) {
  const out = [];
  const add = (name, kind) => { if (!out.some((m) => m.name === name)) out.push({ name, kind }); };
  const nested = classes.filter((x) => x.line > c.line && x.end <= c.end && x.indent > c.indent);
  let body = -1;
  let decorators = [];
  for (let i = c.line + 1; i <= c.end; i++) {
    const t = lines[i];
    if (inString[i] || t.trim() === '' || t.trimStart().startsWith('#')) continue;
    const indent = indentOf(t);
    if (body < 0) body = indent;
    const inNested = nested.some((x) => x.line < i && i <= x.end);
    if (indent === body && !inNested) {
      const s = t.trim();
      let m;
      if (s.startsWith('@')) { decorators.push(s); continue; }
      if ((m = /^(?:async\s+)?def\s+([A-Za-z_]\w*)/.exec(s))) {
        add(m[1], decorators.some((d) => /^@(?:\w+\.)*(?:cached_)?property\b|^@\w+\.(?:setter|getter)\b/.test(d)) ? 'property' : 'method');
      } else if ((m = /^class\s+([A-Za-z_]\w*)/.exec(s))) add(m[1], 'class');
      else if ((m = /^([A-Za-z_]\w*)\s*(?::\s*[^\s=].*|=(?!=).*)$/.exec(s)) && !PY_STATEMENTS.has(m[1])) add(m[1], 'field');
      decorators = [];
    }
    if (inNested) continue;
    const lhs = assignedPart(t);
    if (lhs) for (const m of lhs.matchAll(/\b(?:self|cls)\.([A-Za-z_]\w*)/g)) add(m[1], 'field');
  }
  return out;
}

/** The part of a line an assignment sets (before its =, += …), or '' when it isn't one. */
function assignedPart(line) {
  const code = line.replace(/#.*$/, '');
  const m = /^([^=]*?)(?:[-+*/%&|^@]|\/\/|\*\*|>>|<<)?=(?!=)/.exec(code);
  if (!m || /[<>!]$/.test(m[1])) return '';
  return m[1];
}

// ---------------------------------------------------------------- JS and TS: a class's members, for this.

/**
 * The members `this.` has at an offset of a JS or TS file: the class around it, its methods (get / set: properties),
 * fields and the `this.x = …` it sets anywhere in its body. [{ name, kind: 'method' | 'property' | 'field' }]
 */
export function jsMembers(text, offset, syntax) {
  const tokens = [];
  lex(text, syntax, (v, at, end) => tokens.push({ v, at, end, name: true }), (v, at, end) => tokens.push({ v, at, end, name: false }));
  // The classes' bodies: from a class's { to its }.
  const bodies = [];
  const stack = [];
  let classNext = false;
  for (let i = 0; i < tokens.length; i++) {
    const t = tokens[i];
    if (t.name && t.v === 'class' && tokens[i - 1]?.v !== '.') classNext = true;
    else if (t.v === '{') { stack.push({ at: i, cls: classNext }); classNext = false; }
    else if (t.v === '}') {
      const open = stack.pop();
      if (open?.cls) bodies.push({ from: open.at, to: i });
    } else if (t.v === ';' && stack.length === 0) classNext = false;
  }
  let body = null;
  for (const b of bodies) if (tokens[b.from].at < offset && tokens[b.to].at >= offset && (!body || b.from > body.from)) body = b;
  // A class still being written (its } not typed yet): the last one opened before the caret.
  if (!body) for (const open of stack) if (open.cls && tokens[open.at].at < offset) body = { from: open.at, to: tokens.length };
  if (!body) return [];
  const out = [];
  const add = (name, kind) => { if (!out.some((m) => m.name === name) && name !== 'constructor') out.push({ name, kind }); };
  const MODIFIERS = new Set(['static', 'async', 'public', 'private', 'protected', 'readonly', 'override', 'abstract', 'declare', 'accessor']);
  let depth = 0;
  let start = true; // at the start of a member (directly in the class body)
  let decorator = false;
  for (let i = body.from + 1; i < body.to; i++) {
    const t = tokens[i];
    const before = tokens[i - 1];
    if (t.v === '{' || t.v === '(' || t.v === '[') { depth++; continue; }
    if (t.v === '}' || t.v === ')' || t.v === ']') { depth--; if (depth === 0 && t.v === '}') start = true; continue; }
    if (t.name && t.v === 'this' && tokens[i + 1]?.v === '.' && tokens[i + 2]?.name && tokens[i + 3]?.v === '='
      && tokens[i + 4]?.v !== '=' && tokens[i + 4]?.v !== '>') add(tokens[i + 2].v, 'field');
    if (depth !== 0) continue;
    if (t.v === ';' || t.v === ',') { start = true; continue; }
    // A member on its own line, with no ; after the one before.
    if (t.name && (before.name || ')]};0"\'`'.includes(before.v)) && text.slice(before.end, t.at).includes('\n')) start = true;
    if (t.v === '@') { decorator = true; start = true; continue; }
    if (decorator) {
      // @Input() or @a.b(…): its name and dots (its arguments are a nested ( ), skipped)
      if (t.name && tokens[i + 1]?.v !== '.') decorator = false;
      continue;
    }
    if (!start) continue;
    if (t.v === '#' || t.v === '*') continue;
    if (!t.name) { start = false; continue; }
    if (MODIFIERS.has(t.v) && tokens[i + 1]?.name) continue;
    if ((t.v === 'get' || t.v === 'set') && tokens[i + 1]?.name) { add(tokens[i + 1].v, 'property'); start = false; i++; continue; }
    const next = tokens[i + 1]?.v;
    if (next === '(' || next === '<') add(t.v, 'method');
    else if (next === '=' || next === ';' || next === ':' || next === '?' || next === '!' || next === undefined || next === '}') add(t.v, 'field');
    start = false;
  }
  return out;
}

// ---------------------------------------------------------------- a project module named by an import

/** A path from the repo's top with . and .. worked out. */
function joinPath(dir, rel) {
  const parts = dir ? dir.split('/') : [];
  for (const p of rel.split('/')) {
    if (p === '' || p === '.') continue;
    if (p === '..') parts.pop(); else parts.push(p);
  }
  return parts.join('/');
}

const JS_EXTS = ['.ts', '.tsx', '.js', '.jsx', '.mjs', '.cjs'];

/**
 * The files an imported module `object` (as the code writes it before its dot) may be, for its top-level names:
 * Python's `import a.b as m`, `from . import m`, `from pkg import m`; JS and TS's `import * as m from './m'` and
 * `const m = require('./m')`. Paths from the repo's top for a relative import, the end of one (pkg/m.py) for an
 * absolute one; null when the file doesn't import it that way.
 */
export function moduleFiles(text, object, lang, fromPath) {
  if (!object) return null;
  const dir = fromPath.includes('/') ? fromPath.slice(0, fromPath.lastIndexOf('/')) : '';
  if (lang === 'python') {
    const modules = pythonImports(text);
    const mod = modules.get(object);
    if (!mod) return null;
    const dots = /^\.*/.exec(mod)[0].length;
    const rest = mod.slice(dots).replace(/\./g, '/');
    let base = rest;
    if (dots) {
      let d = dir;
      for (let i = 1; i < dots; i++) d = d.includes('/') ? d.slice(0, d.lastIndexOf('/')) : '';
      base = joinPath(d, rest);
    }
    return base ? [base + '.py', base + '/__init__.py'] : null;
  }
  if (lang === 'javascript' || lang === 'typescript') {
    const esc = object.replace(/[$]/g, '\\$');
    const m = new RegExp(`import\\s*\\*\\s*as\\s+${esc}\\s+from\\s*['"]([^'"]+)['"]`).exec(text)
      ?? new RegExp(`(?:const|let|var)\\s+${esc}\\s*=\\s*require\\(\\s*['"]([^'"]+)['"]\\s*\\)`).exec(text);
    if (!m || !m[1].startsWith('.')) return null;
    const p = joinPath(dir, m[1]);
    const ext = /\.[cm]?[jt]sx?$/.exec(p)?.[0];
    if (ext) {
      const stem = p.slice(0, -ext.length);
      return [p, ...JS_EXTS.filter((x) => x !== ext).map((x) => stem + x)];
    }
    return [...JS_EXTS.map((x) => p + x), ...JS_EXTS.map((x) => `${p}/index${x}`)];
  }
  return null;
}

/** Python's imports: the name the code uses → the module (dotted, with its leading dots when relative). */
export function pythonImports(text) {
  const out = new Map();
  const lines = text.split(/\r?\n/);
  for (let i = 0; i < lines.length; i++) {
    let line = lines[i].replace(/#.*$/, '');
    let m;
    if ((m = /^\s*import\s+(.+)$/.exec(line))) {
      for (const part of m[1].split(',')) {
        const p = /^\s*([\w.]+)(?:\s+as\s+(\w+))?\s*$/.exec(part);
        if (!p) continue;
        if (p[2]) out.set(p[2], p[1]);
        else {
          const segs = p[1].split('.');
          for (let k = 1; k <= segs.length; k++) out.set(segs.slice(0, k).join('.'), segs.slice(0, k).join('.'));
        }
      }
    } else if ((m = /^\s*from\s+(\.*[\w.]*)\s+import\s+(.+)$/.exec(line))) {
      let names = m[2];
      // from x import (a, b,\n c)
      if (names.includes('(') && !names.includes(')')) {
        while (++i < lines.length && !lines[i].includes(')')) names += ' ' + lines[i].replace(/#.*$/, '');
        if (i < lines.length) names += ' ' + lines[i];
      }
      for (const part of names.replace(/[()\\]/g, ' ').split(',')) {
        const p = /^\s*(\w+)(?:\s+as\s+(\w+))?\s*$/.exec(part);
        if (!p || p[1] === '*') continue;
        const from = m[1];
        out.set(p[2] ?? p[1], from.endsWith('.') ? from + p[1] : `${from}.${p[1]}`);
      }
    }
  }
  return out;
}
