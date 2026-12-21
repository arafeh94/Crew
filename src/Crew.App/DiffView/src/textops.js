// The code editor's text work that needs no Monaco: a line's code without strings and comments, which lines a
// statement spans (Move Statement), the file's definitions (Alt+Up / Alt+Down, File Structure, sticky scroll), a line
// diff (Format on the selected lines only), a tag's partner (linked editing), how a paste is indented, Python's Enter
// and else:, what Rename may touch, the file's own rules on save, and Toggle Case's ranges. Lines are 0-based here;
// editing.js turns them into Monaco's ranges. Tested by tests/diffview/textops.test.mjs.

const indentOf = (s) => s.length - s.trimStart().length;
const blank = (s) => s.trim() === '';
const leading = (s) => s.match(/^[ \t]*/)[0];

// ---------------------------------------------------------------- the code of a line: no strings, no comments

// Where a line comment starts, by language: # only (Python, shell, YAML, TOML …), # and // (PHP, HCL, and '' when the
// language isn't known: a guess), // only everywhere else. So CSS's colours, C#'s #region and Rust's #[attributes] are
// code, and Python's // is a division.
const HASH = new Set(['python', 'shell', 'powershell', 'yaml', 'toml', 'ruby', 'perl', 'r', 'dockerfile', 'ini', 'coffee',
  'elixir', 'julia', 'tcl', 'graphql', 'makefile', 'cmake', 'dotenv', 'env', 'gdscript', 'nginx', 'ignore', 'properties']);
const HASH_AND_SLASH = new Set(['', 'php', 'hcl']);
// Template literals: ` … ${ code } … `, over lines.
const TEMPLATES = new Set(['javascript', 'typescript']);
// A Rust char literal ('x', '\n', '\u{1F600}', '😀'). Any other ' in Rust is a lifetime ('a) or a label ('outer).
const RUST_CHAR = /'(?:\\(?:u\{[0-9a-fA-F]{1,6}\}|x[0-9a-fA-F]{2}|.)|[\uD800-\uDBFF][\uDC00-\uDFFF]|[^'\\])'/y;

/**
 * Where a string going on over lines closes in `line` from `from` (the index after its closing quotes), or -1. `long`:
 * { close, escapes (a backslash escapes the next character), doubled (a "" inside is a quote: C#'s @"…") }.
 */
function closeLong(line, from, long) {
  for (let j = from; j < line.length; j++) {
    if (long.escapes && line[j] === '\\') { j++; continue; }
    if (!line.startsWith(long.close, j)) continue;
    if (long.doubled && line[j + 1] === '"') { j++; continue; }
    return j + long.close.length;
  }
  return -1;
}

// Where a JavaScript / starts a regular expression: at the line's start, after an operator or a bracket, or a keyword.
const REGEX_AFTER = /(?:^|[(,=:[!&|?{};+\-*%<>~^]|\b(?:return|typeof|case|do|else|in|of|void|yield|await|delete|throw|new))\s*$/;

/**
 * The lines' code, column for column, with what isn't code blanked out: the inside of strings (their quotes stay) and
 * comments become spaces, so brackets, colons and names in them don't count. A string still open at a line's end runs
 * to it. `#` is a comment only where the language says so, `'` in Rust opens only a char ('x', not the lifetime 'a), a
 * Python string's prefix (f, r, b) goes with it, and Python's triple-quoted strings, C#'s raw ("""…""") and verbatim
 * (@"…") strings, JavaScript's template literals (their `${ }` is code) and C-style block comments run over lines.
 * JavaScript's regular expressions are blanked as strings are.
 */
export function maskLines(lines, language = '') {
  return scanCode(lines, language).code;
}

/** {@link maskLines}'s code, and for each line whether it ends inside a string or comment that goes on (`open`). */
function scanCode(lines, language) {
  const python = language === 'python';
  const csharp = language === 'csharp';
  const rust = language === 'rust';
  const hash = HASH.has(language) || HASH_AND_SLASH.has(language);
  const slash = !HASH.has(language);
  const templates = TEMPLATES.has(language);
  const prefix = (o) => (python ? o.replace(/(?<![\p{L}\p{N}_])[rRbBuUfF]{1,2}$/u, (m) => ' '.repeat(m.length)) : o);
  const code = [];
  const open = [];
  let long = null; // a string still open over lines (see closeLong): Python's triple quotes, C#'s raw or verbatim
  let block = false; // inside a /* comment */
  // Inside a JavaScript template or a C# interpolated string: its text ({ end, escapes, doubled, hole: '${' or '{',
  // line: it ends with its line}), and a number inside one of its holes (the braces open there).
  const stack = [];
  for (const line of lines) {
    const n = line.length;
    let o = '';
    let i = 0;
    if (long) {
      const end = closeLong(line, 0, long);
      if (end < 0) i = n;
      else { o = ' '.repeat(end - long.close.length) + long.close; i = end; long = null; }
    }
    while (i < n) {
      const c = line[i];
      const top = stack.at(-1);
      if (block) {
        const end = line.indexOf('*/', i);
        const to = end < 0 ? n : end + 2;
        o += ' '.repeat(to - i);
        i = to;
        if (end >= 0) block = false;
        continue;
      }
      if (typeof top === 'object') {
        if (top.escapes && c === '\\') { o += ' '.repeat(Math.min(2, n - i)); i += 2; }
        else if (c === top.end && top.doubled && line[i + 1] === c) { o += '  '; i += 2; }
        else if (c === top.end) { o += c; i++; stack.pop(); }
        else if (top.hole === '${' && c === '$' && line[i + 1] === '{') { o += '${'; i += 2; stack.push(0); }
        else if (top.hole === '{' && (c === '{' || c === '}') && line[i + 1] === c) { o += '  '; i += 2; } // {{ }}: text
        else if (top.hole === '{' && c === '{') { o += c; i++; stack.push(0); }
        else { o += ' '; i++; }
        continue;
      }
      if (typeof top === 'number' && c === '{') stack[stack.length - 1]++;
      if (typeof top === 'number' && c === '}') {
        if (top === 0) { stack.pop(); o += c; i++; continue; }
        stack[stack.length - 1]--;
      }
      if (templates && c === '`') { o += c; i++; stack.push({ end: '`', escapes: true, hole: '${' }); continue; }
      if (c === '"' || c === "'" || c === '`') {
        if (rust && c === "'") {
          RUST_CHAR.lastIndex = i;
          const m = RUST_CHAR.exec(line);
          if (!m) { o += c; i++; continue; } // a lifetime
          o += "'" + ' '.repeat(m[0].length - 2) + "'";
          i += m[0].length;
          continue;
        }
        let multi = null; // a string that may go on over lines: { open (its opening quotes), close, escapes, doubled }
        if (python && c !== '`' && line.startsWith(c.repeat(3), i)) multi = { open: 3, close: c.repeat(3), escapes: true };
        else if (csharp && c === '"') {
          const run = /"{3,}/y;
          run.lastIndex = i;
          const raw = run.exec(line)?.[0];
          const verbatim = line[i - 1] === '@' || (line[i - 1] === '$' && line[i - 2] === '@');
          const interpolated = line[i - 1] === '$' || (line[i - 1] === '@' && line[i - 2] === '$');
          if (interpolated && !(raw && !verbatim)) { // $"…{x}…" and $@"…": their holes are code ($""" raw ones stay whole)
            o += c;
            i++;
            stack.push({ end: '"', escapes: !verbatim, doubled: verbatim, hole: '{', line: !verbatim });
            continue;
          }
          // @"…": verbatim, a "" inside is a quote, even right after the opening one (@"""a"" is "a")
          if (verbatim) multi = { open: 1, close: '"', escapes: false, doubled: true };
          else if (raw) multi = { open: raw.length, close: raw, escapes: false };
        }
        if (multi) {
          const end = closeLong(line, i + multi.open, multi);
          const opening = line.slice(i, i + multi.open);
          if (end < 0) { o = prefix(o) + opening + ' '.repeat(n - i - multi.open); long = multi; break; }
          o = prefix(o) + opening + ' '.repeat(end - multi.close.length - i - multi.open) + multi.close;
          i = end;
          continue;
        }
        let j = i + 1;
        while (j < n && line[j] !== c) j += line[j] === '\\' ? 2 : 1;
        o = prefix(o) + c + ' '.repeat(Math.min(j, n) - i - 1) + (j < n ? c : '');
        i = j < n ? j + 1 : n;
        continue;
      }
      const after = i === 0 || /\s/.test(line[i - 1]);
      if ((hash && c === '#' && (python || after)) || (slash && c === '/' && line[i + 1] === '/' && after)) {
        o += ' '.repeat(n - i);
        break;
      }
      if (slash && c === '/' && line[i + 1] === '*') { o += '  '; i += 2; block = true; continue; }
      if (templates && c === '/' && REGEX_AFTER.test(o)) {
        let j = i + 1;
        for (let cls = false; j < n; j++) { // to its closing /, past escapes and [classes]
          if (line[j] === '\\') j++;
          else if (cls) cls = line[j] !== ']';
          else if (line[j] === '[') cls = true;
          else if (line[j] === '/') break;
        }
        if (j < n) { o += '/' + ' '.repeat(j - i - 1) + '/'; i = j + 1; continue; }
      }
      o += c;
      i++;
    }
    const ends = stack.findIndex((e) => e?.line); // a $"…" string doesn't go on to the next line
    if (ends >= 0) stack.length = ends;
    code.push(o.padEnd(n));
    open.push(!!long || block || stack.length > 0);
  }
  return { code, open };
}

/** A line's code without its strings and its comment, so brackets and colons in them don't count (see {@link maskLines}). */
export function codeOf(line, language = '') {
  return maskLines([line], language)[0];
}

/** Opening minus closing brackets in a line's code. */
function bracketsIn(code) {
  let d = 0;
  for (const c of code) {
    if (c === '(' || c === '[' || c === '{') d++;
    else if (c === ')' || c === ']' || c === '}') d--;
  }
  return d;
}

/** Opening minus closing brackets on a line (strings and comments left out). */
export function bracketDelta(line, language = '') {
  return bracketsIn(codeOf(line, language));
}

const closes = (line) => /^\s*[}\])]/.test(line);

/**
 * The file read once for its structure: its lines, their code (see {@link maskLines}), whether each ends inside a
 * string or comment that goes on (a docstring, a template, a block comment), and each one's brackets.
 */
function scan(lines, language) {
  const { code, open } = scanCode(lines, language);
  return { lines, code, open, delta: code.map(bracketsIn), language };
}

// ---------------------------------------------------------------- statements (Move Statement Up / Down)

// Languages without brace blocks: a statement there ends with its line (or its brackets, or the block under its colon).
const NO_BRACES = new Set(['python', 'yaml', 'toml', 'ini', 'shell', 'makefile', 'dockerfile', 'dotenv', 'env', 'ignore',
  'properties', 'sql', 'markdown', 'plaintext', 'gdscript', 'coffee', 'ruby', 'elixir']);
// Languages whose statements end with a ;: a line without one goes on to the lines indented under it.
const SEMI = new Set(['csharp', 'java', 'c', 'cpp', 'objective-c', 'php', 'dart', 'css', 'scss', 'less']);
const CSS = new Set(['css', 'scss', 'less']);
// A control header with no brace (its condition's brackets closing at its end): the one statement under it is its body.
const CONTROL = /^(?:else\s+)?(?:if|for(?:\s+await)?|foreach|while|using|lock|fixed|with|synchronized)\s*\(/;
// A statement with more parts (if … else, try … catch … finally), and the lines that start one.
const HAS_PARTS = /^(?:if|elif|else|try|catch|except|finally|for|foreach|while|do)\b/;
const NEXT_PART = /^(?:else|elif|catch|except|finally)\b/;
// A line that carries on the one above (indented under it): a call chain, a constructor's : base(…), a where clause …
const LEADS_ON = /^(?:\??\.(?!\.)|=>|->|:(?!:)|\?\??|&&|\|\||[+*%&|^]|-(?!-)|\/(?![/*])|(?:where|throws|extends|implements)\b)/;
// … or a line that can't end there (an operator at its end).
const TRAILS_ON = /(?:=>|->|&&|\|\||\?\?|(?<!\+)\+|(?<!-)-|(?<![*/])\/|(?<!\/)\*|[=%&|^?]|(?<!\.)\.)$/;

/** Whether a header's code (`} else if (x)` after a K&R block too) is a control header with its body on the next line. */
function isControl(head) {
  const tail = head.slice(head.lastIndexOf('}') + 1).trim(); // after a K&R block: } else if (b)
  return [head, tail].some((h) => {
    if (/^(?:else|do)$/.test(h)) return true;
    const m = CONTROL.exec(h);
    if (!m) return false;
    for (let i = m[0].length - 1, depth = 0; i < h.length; i++) {
      if (h[i] === '(') depth++;
      else if (h[i] === ')' && --depth === 0) return i === h.length - 1;
    }
    return false;
  });
}

/** Line `j` of the scan is a decorator, annotation or attribute: it belongs to the definition under it. */
function isDecorator(s, j) {
  if (CSS.has(s.language)) return false; // @media, @import: rules of their own
  if (/^\s*@/.test(s.code[j])) return true; // Python, Java, TypeScript, Kotlin
  if (s.language === 'csharp') return /^\s*\[.*\]\s*$/.test(s.code[j]);
  if (s.language === 'rust') return /^\s*#\[.*\]\s*$/.test(s.code[j]);
  return false;
}

/** The first line at or after `k` with something on it. */
const nextFilled = (lines, k) => {
  while (k < lines.length && blank(lines[k])) k++;
  return k;
};

/** The line where what opens from line `i` on closes: its brackets, and a string or comment going on over lines. */
function closeOf(s, i) {
  let depth = 0;
  for (let j = i; j < s.lines.length; j++) {
    depth += s.delta[j];
    if (depth <= 0 && !s.open[j]) return j;
  }
  return s.lines.length - 1;
}

/** Past the decorators from line `i`: the line of the definition they decorate (the decorators' brackets too). */
function afterDecorators(s, i) {
  let j = i;
  while (j < s.lines.length - 1 && isDecorator(s, j)) j = nextFilled(s.lines, closeOf(s, j) + 1);
  return Math.min(j, s.lines.length - 1);
}

/**
 * The last line of one part of a statement (an if, its else, a method …) whose first line is `h`: its brackets until
 * they close; a block's header (`:`) with the lines indented under it; and in brace languages the block opening on the
 * next line (Allman), a braceless if / for / else's one statement, and the lines that carry it on.
 */
function partEnd(s, h) {
  const { lines, language } = s;
  const base = indentOf(lines[h]);
  const braces = !NO_BRACES.has(language);
  let j = closeOf(s, h);
  for (;;) {
    const code = s.code[j].trim();
    if (j + 1 >= lines.length) return j;
    if (code.endsWith('\\')) { j = closeOf(s, j + 1); continue; } // a backslash: the line goes on
    if (code.endsWith(':')) { // a block's header (Python's) or a case: the lines indented under it
      let end = j;
      for (let k = j + 1; k < lines.length; k++) {
        if (blank(lines[k])) continue;
        if (indentOf(lines[k]) <= base) break;
        end = k;
      }
      return end;
    }
    if (!braces || code === '') return j;
    const k = nextFilled(lines, j + 1);
    if (k >= lines.length) return j;
    if (CSS.has(language) && code.endsWith(',')) { j = closeOf(s, k); continue; } // a list of selectors
    if (/[;,{}]$/.test(code)) return j;
    const next = s.code[k].trim();
    if (next.startsWith('{') && indentOf(lines[k]) >= base) { j = closeOf(s, k); continue; } // Allman
    const head = s.code.slice(h, j + 1).map((l) => l.trim()).join(' ');
    if (isControl(head)) return closes(lines[k]) ? j : endOf(s, k); // its one statement
    if (indentOf(lines[k]) > base && (SEMI.has(language) || LEADS_ON.test(next) || TRAILS_ON.test(code))) {
      j = closeOf(s, k);
      continue;
    }
    return j;
  }
}

/** {@link statementEnd} on a scan. */
function endOf(s, i) {
  const { lines } = s;
  if (i >= lines.length) return lines.length - 1;
  const h = afterDecorators(s, i);
  const base = indentOf(lines[i]);
  const first = s.code[h].trim();
  let end = partEnd(s, h);
  if (!HAS_PARTS.test(first)) return end;
  for (;;) {
    let k = nextFilled(lines, end + 1);
    while (k < lines.length && s.code[k].trim() === '') k = nextFilled(lines, closeOf(s, k) + 1); // comments between
    if (k >= lines.length || indentOf(lines[k]) !== base) return end;
    const code = s.code[k].trim();
    if (!NEXT_PART.test(code) && !(/^do\b/.test(first) && /^while\b/.test(code))) return end;
    end = partEnd(s, k);
  }
}

/**
 * The last line of the statement starting at `i`: its decorators' def, brackets left open until they close (a call over
 * several lines, a brace block with its closing line) and strings or comments going on over lines, a block header's
 * (`:`) lines indented under it, in brace languages a block opening on the next line (Allman) or a braceless if's one
 * statement, and the parts after it at its indent (else, elif, catch, except, finally; do's while).
 */
export function statementEnd(lines, i, language = '') {
  return endOf(scan(lines, language), i);
}

/**
 * Moves the statement at line `i` over its neighbour above (dir -1) or below (+1), at the same indent: a whole def with
 * its body, an if with its block and its else, one line. The blank lines between the two stay between them. Null at a
 * block's edge (nothing to swap with there: PyCharm doesn't move a statement out of its block either). Gives the lines
 * it rewrites (`from`..`to`, inclusive), their new text, where the moved statement was (`was`) and where it lands
 * (`at`). On a line inside a statement at its indent (a closing }, a lone {, an else) it moves that statement.
 */
export function moveStatement(lines, i, dir, language = '') {
  if (i < 0 || i >= lines.length || blank(lines[i])) return null;
  const s = scan(lines, language);
  const base = indentOf(lines[i]);
  // The block's first line: below the nearest line above that is indented less (its header, or its {).
  let top = i;
  for (let k = i - 1; k >= 0; k--) {
    if (blank(lines[k])) continue;
    if (indentOf(lines[k]) < base) break;
    top = k;
  }
  // The block's statements from its top, down to the one after line i's.
  const parts = [];
  let cur = -1;
  for (let p = nextFilled(lines, top); p < lines.length; p = nextFilled(lines, p)) {
    if (indentOf(lines[p]) < base || (p > i && closes(lines[p]))) break; // the block's end
    const e = Math.max(p, endOf(s, p));
    parts.push([p, e]);
    if (p <= i && i <= e) cur = parts.length - 1;
    if (cur >= 0 && parts.length > cur + 1) break;
    p = e + 1;
  }
  const me = parts[cur];
  const other = parts[cur + dir];
  if (!me || !other || closes(lines[me[0]]) || closes(lines[other[0]])) return null; // a stray closing line stays put
  const moved = lines.slice(me[0], me[1] + 1);
  const passed = lines.slice(other[0], other[1] + 1);
  if (dir < 0) {
    const gap = lines.slice(other[1] + 1, me[0]);
    return { from: other[0], to: me[1], text: [...moved, ...gap, ...passed], was: me, at: [other[0], other[0] + moved.length - 1] };
  }
  const gap = lines.slice(me[1] + 1, other[0]);
  return { from: me[0], to: other[1], text: [...passed, ...gap, ...moved], was: me, at: [other[1] - moved.length + 1, other[1]] };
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
function definitionEnd(s, i) {
  const e = endOf(s, i);
  if (e !== i || /[{:]\s*$/.test(s.code[i])) return e;
  const k = nextFilled(s.lines, i + 1);
  return k < s.lines.length && /^\s*\{/.test(s.lines[k]) ? endOf(s, k) : e;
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
  return outlineOf(language === 'markdown' ? null : scan(lines, language), lines, language);
}

/** {@link outline}, on a scan of the lines (none for Markdown). */
function outlineOf(s, lines, language) {
  let items;
  if (language === 'markdown') {
    const hs = headings(lines);
    items = hs.map((h, n) => {
      const next = hs.slice(n + 1).find((x) => x.level <= h.level);
      return { ...h, end: next ? next.line - 1 : lines.length - 1 };
    });
  } else items = definitions(lines, language).map((d) => ({ ...d, end: definitionEnd(s, d.line) }));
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
 * The pattern (for a RegExp with the u flag) of `name` standing as a name: not part of a longer one, and not an
 * attribute (after a `.`: user.name, obj .name) unless `attribute`. A spread (...name) and a range (0..name) aren't
 * attributes. Rename's scope and its edits both go by it.
 */
export function nameRx(name, attribute = false) {
  return `(?<![\\p{L}\\p{N}_$])${attribute ? '' : '(?<!(?<!\\.)\\.\\s*)'}${escapeRx(name)}(?![\\p{L}\\p{N}_$])`;
}

// Languages whose strings maskLines knows whole (Python's f-strings are strings to Monaco too; JavaScript's ${ } is
// code). In the others a string can hold code (C#'s $"{name}", Kotlin's "$name"): the editor's tokens tell.
const MASKED = new Set(['python', 'javascript', 'typescript']);

/**
 * Every place `name` stands, in order: { line, col, kind }. kind is 'name', 'attribute' (after a `.`) or, in Python,
 * 'keyword': a keyword argument's name, f(name=…), which is the called function's parameter and not this name (a def's
 * own parameter with a default, def f(name=1), is a name). Strings and comments are left out in Python, JavaScript and
 * TypeScript; in other languages the caller leaves them out (the editor, by Monaco's tokens).
 */
export function nameUses(lines, name, language = '') {
  const python = language === 'python';
  const any = new RegExp(nameRx(name, true), 'gu');
  const bare = new RegExp(nameRx(name), 'uy');
  const out = [];
  let open = []; // Python: the brackets open here, { ch, params } (params: a def's parameter list)
  let prev = ''; // the last code character before here, over the lines
  (MASKED.has(language) ? maskLines(lines, language) : lines).forEach((code, line) => {
    if (python && /^\s*(?:async\s+)?(?:def|class)\b/.test(code)) open = []; // never inside brackets
    let p = 0;
    const to = (end) => {
      for (; p < end; p++) {
        const c = code[p];
        if (c === ' ' || c === '\t') continue;
        if (python && (c === '(' || c === '[' || c === '{')) {
          open.push({ ch: c, params: c === '(' && /\bdef\s+[\p{L}_][\p{L}\p{N}_]*\s*(?:\[[^\]]*\])?\s*$/u.test(code.slice(0, p)) });
        } else if (python && (c === ')' || c === ']' || c === '}')) open.pop();
        prev = c;
      }
    };
    for (const m of code.matchAll(any)) {
      to(m.index);
      bare.lastIndex = m.index;
      let kind = bare.test(code) ? 'name' : 'attribute';
      const call = open.at(-1);
      if (kind === 'name' && python && call?.ch === '(' && !call.params && (prev === '(' || prev === ',')
        && /^\s*=(?!=)/.test(code.slice(m.index + name.length))) kind = 'keyword';
      out.push({ line, col: m.index, kind });
    }
    to(code.length);
  });
  return out;
}

/**
 * Whether the function `fn` (an outline item) owns `name`: true when it's a parameter or assigned in its own body (not
 * in a function or class inside it), 'global' when its body says global name (Python), else false (nonlocal too).
 */
function owns(s, fn, name) {
  const { code, language } = s;
  const word = nameRx(name);
  const rx = (src) => new RegExp(src, 'u');
  // The signature: from the def to the line its parameters close on.
  let sigEnd = fn.line;
  for (let depth = 0, k = fn.line; k <= fn.end; k++) {
    for (const c of code[k]) depth += c === '(' ? 1 : c === ')' ? -1 : 0; // its parameters' brackets only
    sigEnd = k;
    if (depth <= 0) break;
  }
  const signature = code.slice(fn.line, sigEnd + 1).join('\n');
  const afterName = signature.slice(signature.indexOf(fn.name) + fn.name.length);
  if (rx(word).test(afterName.split('=>')[0])) return true;
  // Its own body: the lines of what's defined inside it are left out (their first line, the def, stays).
  const inner = new Set();
  for (const c of fn.children) for (let k = c.line + 1; k <= c.end; k++) inner.add(k);
  const body = [];
  for (let k = sigEnd + 1; k <= fn.end; k++) if (!inner.has(k)) body.push(code[k]);
  const n = escapeRx(name);
  if (language === 'python') {
    if (body.some((l) => rx(`^\\s*global\\b.*\\b${n}\\b`).test(l))) return 'global';
    if (body.some((l) => rx(`^\\s*nonlocal\\b.*\\b${n}\\b`).test(l))) return false;
    return body.some((l) => rx(
      `^\\s*(?:\\(?\\s*(?:[\\w$.]+\\s*,\\s*)*${word}\\s*(?:,[^=]*)?\\)?\\s*(?:[-+*/%&|^@]|//|\\*\\*|<<|>>)?=(?!=)` +
      `|for\\s+[^:]*${word}[^:]*\\s+in\\b|.*\\bas\\s+${word}|(?:async\\s+)?def\\s+${word}|class\\s+${word}` +
      `|(?:from\\s+\\S+\\s+)?import\\s+.*${word})`).test(l));
  }
  return body.some((l) => rx(
    `(?:\\b(?:let|const|var)\\s+(?:${word}|[{[][^=]*${word})|\\bfunction\\s+${word}|\\bcatch\\s*\\(\\s*${word}|\\b(?:class)\\s+${word})`).test(l));
}

/**
 * The lines a rename of `name` (at line `line`) stays within, as [first, last]: the nearest function around it that owns
 * the name (a parameter, or assigned there and not global), walking out from the innermost; null for the whole file
 * when none does. Python, JavaScript and TypeScript; any other language renames in the whole file.
 */
export function renameScope(lines, line, name, language) {
  if (!['python', 'javascript', 'typescript'].includes(language)) return null;
  const around = []; // the functions around the line, the outermost first
  const walk = (items) => {
    for (const it of items) {
      if (it.line > line || line > it.end) continue;
      if (it.kind === 'function') around.push(it);
      walk(it.children);
    }
  };
  const s = scan(lines, language);
  walk(outlineOf(s, lines, language));
  for (const fn of around.reverse()) {
    if (fn.name === name) continue; // a function's own name belongs to the code around it
    const own = owns(s, fn, name);
    if (own === 'global') return null;
    if (own) return [fn.line, fn.end];
  }
  return null;
}

/**
 * What Rename changes for `name` at line / col: { scope ([first, last], or null for the whole file), uses: [{ line, col }]
 * (the places to rename) }, or { reject } for a keyword argument (it names the called function's parameter). A rename
 * that starts on an attribute (user.name) goes over the whole file and takes the attributes too; any other one leaves
 * attributes and keyword arguments alone.
 */
export function renameTargets(lines, line, col, name, language) {
  const uses = nameUses(lines, name, language);
  const here = uses.find((u) => u.line === line && u.col === col);
  if (here?.kind === 'keyword') return { reject: 'keyword' };
  const attribute = here?.kind === 'attribute';
  const scope = attribute ? null : renameScope(lines, line, name, language);
  const [first, last] = scope ?? [0, lines.length - 1];
  const take = (u) => u.kind === 'name' || (attribute && u.kind === 'attribute');
  return { scope, uses: uses.filter((u) => u.line >= first && u.line <= last && take(u)).map(({ line: l, col: c }) => ({ line: l, col: c })) };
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

/**
 * Ranges ({ startLineNumber, startColumn, endLineNumber, endColumn }, Monaco's) in order, with the ones that overlap or
 * repeat made one: two carets in one word make one edit (Monaco refuses overlapping edits). Ranges that only touch stay
 * apart.
 */
export function mergeRanges(ranges) {
  const cmp = (l1, c1, l2, c2) => l1 - l2 || c1 - c2;
  const sorted = [...ranges].sort((a, b) => cmp(a.startLineNumber, a.startColumn, b.startLineNumber, b.startColumn));
  const out = [];
  for (const r of sorted) {
    const last = out.at(-1);
    if (last && (cmp(r.startLineNumber, r.startColumn, last.endLineNumber, last.endColumn) < 0
      || cmp(r.startLineNumber, r.startColumn, last.startLineNumber, last.startColumn) === 0)) {
      if (cmp(r.endLineNumber, r.endColumn, last.endLineNumber, last.endColumn) > 0) {
        last.endLineNumber = r.endLineNumber;
        last.endColumn = r.endColumn;
      }
    } else out.push({ startLineNumber: r.startLineNumber, startColumn: r.startColumn, endLineNumber: r.endLineNumber, endColumn: r.endColumn });
  }
  return out;
}

// ---------------------------------------------------------------- Format: one at a time per file

/** How long a format may stay out before the file can be formatted again anyway (the slowest formatter, fetched, gives up at 3 min). */
export const FORMAT_GIVES_UP = 5 * 60 * 1000;

/**
 * Asks to format the file `d` (Ctrl+Alt+L, Ctrl+S with Format on save, Optimize Imports): one at a time, so each answer
 * is the one asked for. 'send': asked, and d.formatting holds only that one is out (its version, when); the lines a
 * selection's format may change go with its request and come back with its answer, never kept here. While one is out,
 * a save gives 'save' (save as it is: the answer still goes to the lines it was asked for, and a selection's never
 * becomes the whole file's) and anything else null: its `again` (the press, to make once more) waits, the latest one
 * only, and {@link formatAnswered} hands it back when the answer comes.
 */
export function askFormat(d, version, save = false, again = null, now = Date.now()) {
  if (d.formatting && now - d.formatting.at < FORMAT_GIVES_UP) {
    if (save) return 'save';
    if (again) d.formatting.again = again;
    return null;
  }
  d.formatting = { version, at: now };
  return 'send';
}

/**
 * Crew answered a format of `version`: { again } (the press made meanwhile, to make now; null when none), and the file
 * is free to format again; null when no format of that version is out (a late answer, to apply nowhere).
 */
export function formatAnswered(d, version) {
  if (!d.formatting || d.formatting.version !== version) return null;
  const again = d.formatting.again ?? null;
  d.formatting = null;
  return { again };
}
