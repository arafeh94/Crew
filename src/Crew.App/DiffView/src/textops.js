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
const HASH_AND_SLASH = new Set(['', 'php', 'hcl', 'mysql']);
// Template literals: ` … ${ code } … `, over lines.
const TEMPLATES = new Set(['javascript', 'typescript']);
// SQL: -- comments, '' inside a string is a quote (a backslash isn't an escape, but in MySQL), $$ … $$ bodies.
const SQL = new Set(['sql', 'mysql', 'pgsql', 'redshift']);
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
 * (@"…") strings, JavaScript's template literals, SQL's $$ bodies and C-style block comments run over lines. The holes
 * of a template (`${ }`), a Python f-string and a C# $"…" are code, their format (`{x:>10}`, `{d:N2}`) isn't.
 * JavaScript's regular expressions are blanked as strings are; SQL's -- starts a comment.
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
  const sql = SQL.has(language);
  const backslash = !sql || language === 'mysql'; // a backslash escapes the next character in a string
  const prefix = (o) => (python ? o.replace(/(?<![\p{L}\p{N}_])[rRbBuUfF]{1,2}$/u, (m) => ' '.repeat(m.length)) : o);
  const code = [];
  const open = [];
  let long = null; // a string still open over lines (see closeLong): Python's triple quotes, C#'s raw or verbatim
  let block = false; // inside a /* comment */
  // Inside a template, a Python f-string or a C# $"…": its text ({ end, escapes, doubled, hole: '${' or '{', spec: a
  // hole's : starts its format, line: it ends with its line }), and a number inside one of its holes (the brackets open
  // there).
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
        else if (line.startsWith(top.end, i)) { o += top.end; i += top.end.length; stack.pop(); }
        else if (top.hole === '${' && c === '$' && line[i + 1] === '{') { o += '${'; i += 2; stack.push(0); }
        else if (top.hole === '{' && (c === '{' || c === '}') && line[i + 1] === c) { o += '  '; i += 2; } // {{ }}: text
        else if (top.hole === '{' && c === '{') { o += c; i++; stack.push(0); }
        else { o += ' '; i++; }
        continue;
      }
      if (typeof top === 'number') { // inside a hole: its own brackets; the } that closes it at none
        const text = stack.at(-2);
        if (top === 0 && c === '}') { stack.pop(); o += c; i++; continue; }
        if (top === 0 && text.spec && c === '!' && /^[rsa][:}]/.test(line.slice(i + 1, i + 3))) { o += '  '; i += 2; continue; } // !r
        if (top === 0 && text.spec && c === ':' && line[i + 1] !== ':') { // its format, up to the }: text (with holes)
          stack[stack.length - 1] = { end: '}', escapes: false, hole: '{', line: text.line };
          o += c;
          i++;
          continue;
        }
        if (c === '(' || c === '[' || c === '{') stack[stack.length - 1]++;
        else if ((c === ')' || c === ']' || c === '}') && top > 0) stack[stack.length - 1]--;
      }
      if (templates && c === '`') { o += c; i++; stack.push({ end: '`', escapes: true, hole: '${' }); continue; }
      if (sql && c === '$' && language !== 'mysql') { // $$ … $$ or $tag$ … $tag$: a body, over lines
        const m = /\$(?:[A-Za-z_]\w*)?\$/y;
        m.lastIndex = i;
        const tag = m.exec(line)?.[0];
        if (tag) {
          const end = line.indexOf(tag, i + tag.length);
          if (end < 0) { o += tag + ' '.repeat(n - i - tag.length); long = { close: tag, escapes: false }; break; }
          o += tag + ' '.repeat(end - i - tag.length) + tag;
          i = end + tag.length;
          continue;
        }
      }
      const fString = python && (c === '"' || c === "'") && /(?<![\p{L}\p{N}_])(?:[rR]?[fF]|[fF][rR])$/u.exec(o)?.[0];
      if (fString) { // its holes are code, over lines when it's triple-quoted
        const q = line.startsWith(c.repeat(3), i) ? c.repeat(3) : c;
        o = prefix(o) + q;
        i += q.length;
        stack.push({ end: q, escapes: !/[rR]/.test(fString), hole: '{', spec: true, line: q.length === 1 });
        continue;
      }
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
            stack.push({ end: '"', escapes: !verbatim, doubled: verbatim, hole: '{', spec: true, line: !verbatim });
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
        while (j < n && line[j] !== c) j += backslash && line[j] === '\\' ? 2 : 1;
        o = prefix(o) + c + ' '.repeat(Math.min(j, n) - i - 1) + (j < n ? c : '');
        i = j < n ? j + 1 : n;
        continue;
      }
      const after = i === 0 || /\s/.test(line[i - 1]);
      if ((hash && c === '#' && (python || after)) || (slash && c === '/' && line[i + 1] === '/' && after)
        || (sql && c === '-' && line[i + 1] === '-')) {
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

/** Line `k` has no code of its own: only a comment, or it starts inside a string or comment going on from above. */
const noCode = (s, k) => s.code[k].trim() === '' || (k > 0 && s.open[k - 1]);

/** The first line at or after `k` with code on it: past blank lines and comments (a block comment to its end). */
function nextCode(s, k) {
  k = nextFilled(s.lines, k);
  while (k < s.lines.length && s.code[k].trim() === '') k = nextFilled(s.lines, closeOf(s, k) + 1);
  return k;
}

/** Past the decorators from line `i`: the line of the definition they decorate (the decorators' brackets too). */
function afterDecorators(s, i) {
  let j = i;
  while (j < s.lines.length - 1 && isDecorator(s, j)) j = nextFilled(s.lines, closeOf(s, j) + 1);
  return Math.min(j, s.lines.length - 1);
}

/**
 * The last line of one part of a statement (an if, its else, a method …) whose first line is `h`: its brackets until
 * they close; a block's header (`:`) with the lines indented under it (a comment at the margin, or a string's lines,
 * don't end it); and in brace languages the block opening on the next line (Allman), a braceless if / for / else's one
 * statement (past the comments before it), and the lines that carry it on.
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
        if (s.open[k - 1]) { end = k; continue; } // a string or comment going on in the block
        if (indentOf(lines[k]) <= base) {
          if (s.code[k].trim() === '') { k = closeOf(s, k); continue; } // a comment at the margin: the block may go on
          break;
        }
        end = k;
      }
      return end;
    }
    if (!braces || code === '') return j;
    const k = nextCode(s, j + 1);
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
  if (SQL.has(s.language)) return s.code[i].trim() === '' ? closeOf(s, i) : sqlEnd(s, i, lines.length - 1);
  const h = afterDecorators(s, i);
  const base = indentOf(lines[i]);
  const first = s.code[h].trim();
  let end = partEnd(s, h);
  if (!HAS_PARTS.test(first)) return end;
  for (;;) {
    const k = nextCode(s, end + 1); // comments between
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
 * statement, and the parts after it at its indent (else, elif, catch, except, finally; do's while). In SQL: to the ;
 * that ends it, or the line before a GO.
 */
export function statementEnd(lines, i, language = '') {
  return endOf(scan(lines, language), i);
}

// ---------------------------------------------------------------- SQL's statements

/**
 * What makes SQL's structure, in order: brackets, the ;s, GO lines, and the blocks' openers and closers, matched: BEGIN
 * … END (not BEGIN TRANSACTION), CASE … END, and in a procedure's body IF … THEN … END IF, LOOP … END LOOP, WHILE … DO
 * … END WHILE, REPEAT … END REPEAT. As { line, t: '(' | ')' | ';' | 'GO' | 'open' | 'close', begin (a BEGIN's) }; an
 * opener never closed doesn't count. `at[line]` is the first one on or after a line. Read once per scan.
 */
function sqlTokens(s) {
  if (s.sql) return s.sql;
  const words = [];
  s.code.forEach((code, line) => {
    if (/^\s*GO\b(?:\s+\d+)?\s*;?\s*$/i.test(code)) { words.push({ line, t: 'GO' }); return; }
    for (const m of code.matchAll(/[A-Za-z_][\w$#@]*|[()[\];]/g)) words.push({ line, t: m[0].length === 1 ? m[0] : m[0].toUpperCase() });
  });
  // Whether `want` comes after word k before any of `stop`.
  const until = (k, want, stop) => {
    for (let j = k + 1; j < words.length; j++) {
      if (words[j].t === want) return true;
      if (stop.includes(words[j].t)) return false;
    }
    return false;
  };
  const out = [];
  const stack = []; // the openers not closed yet: { kind, at (their place in out) }
  for (let k = 0; k < words.length; k++) {
    const { line, t } = words[k];
    const next = words[k + 1]?.t;
    const after = words[k - 1]?.t !== 'END';
    let open = null;
    if (t === '(' || t === '[') out.push({ line, t: '(' });
    else if (t === ')' || t === ']') out.push({ line, t: ')' });
    else if (t === ';' || t === 'GO') out.push({ line, t });
    else if (t === 'END') {
      const kind = ['IF', 'LOOP', 'WHILE', 'REPEAT', 'CASE', 'TRY', 'CATCH'].includes(next) ? next : null;
      if (kind) k++;
      const top = stack.at(-1);
      if (top && (!kind || top.kind === kind || (['TRY', 'CATCH'].includes(kind) && top.kind === 'BEGIN'))) {
        stack.pop();
        out[top.at].t = 'open';
        out.push({ line, t: 'close' });
      }
    } else if (t === 'BEGIN' && next && !['TRAN', 'TRANSACTION', 'WORK', 'DISTRIBUTED', ';'].includes(next)) open = 'BEGIN';
    else if (t === 'CASE' && after) open = 'CASE';
    else if (t === 'IF' && after && until(k, 'THEN', [';', 'CASE', 'WHEN', 'BEGIN', 'GO'])) open = 'IF';
    else if ((t === 'LOOP' || t === 'REPEAT') && after) open = t;
    else if (t === 'WHILE' && after && until(k, 'DO', [';', 'LOOP', 'BEGIN', 'GO'])) open = 'WHILE';
    if (open) {
      out.push({ line, t: 'opener', begin: open === 'BEGIN' });
      stack.push({ kind: open, at: out.length - 1 });
    }
  }
  const tokens = out.filter((x) => x.t !== 'opener');
  const at = new Array(s.lines.length + 1).fill(tokens.length);
  for (let k = tokens.length - 1; k >= 0; k--) at[tokens[k].line] = k;
  for (let line = s.lines.length - 1; line >= 0; line--) at[line] = Math.min(at[line], at[line + 1]);
  return (s.sql = { tokens, at });
}

/** The last line with something on it in `from`..`to` (`from` when there's none). */
function lastFilled(lines, from, to) {
  while (to > from && blank(lines[to])) to--;
  return to;
}

/**
 * The last line of the SQL statement starting at line `p`, within `to`: the line of the ; that ends it outside brackets
 * and blocks (with nothing after it on its line), or the line before a GO.
 */
function sqlEnd(s, p, to) {
  const { tokens, at } = sqlTokens(s);
  let depth = 0;
  for (let k = at[p]; k < tokens.length && tokens[k].line <= to; k++) {
    const { line, t } = tokens[k];
    if (t === 'GO') return line > p ? lastFilled(s.lines, p, line - 1) : p;
    if (t === '(' || t === 'open') depth++;
    else if (t === ')' || t === 'close') depth = Math.max(0, depth - 1);
    else if (t === ';' && depth === 0 && s.code[line].slice(s.code[line].lastIndexOf(';') + 1).trim() === '') return line;
  }
  return lastFilled(s.lines, p, to);
}

/** The lines inside the innermost BEGIN … END whose body holds `first`..`last` ([from, to]), or the whole file. */
function sqlBlock(s, first, last) {
  const { tokens } = sqlTokens(s);
  const stack = [];
  let best = [0, s.lines.length - 1];
  for (const { line, t, begin } of tokens) {
    if (t === 'open') stack.push({ line, begin });
    else if (t === 'close') {
      const o = stack.pop();
      if (o?.begin && o.line < first && last < line && line - o.line - 2 < best[1] - best[0]) best = [o.line + 1, line - 1];
    }
  }
  return best;
}

/** SQL's statements in lines `from`..`to`, [start, end] each; a comment line is one of its own. */
function sqlParts(s, from, to) {
  const parts = [];
  for (let p = nextFilled(s.lines, from); p <= to; p = nextFilled(s.lines, p)) {
    const e = Math.min(to, Math.max(p, s.code[p].trim() === '' ? closeOf(s, p) : sqlEnd(s, p, to)));
    parts.push([p, e]);
    p = e + 1;
  }
  return parts;
}

/**
 * Whether Move Statement can tell this file's statements apart. Not in SQL with no ; and no GO at all (statements one
 * after the other with nothing between): Move Statement moves lines there.
 */
export function statementsKnown(lines, language = '') {
  if (!SQL.has(language)) return true;
  const { tokens } = sqlTokens(scan(lines, language));
  return tokens.some((t) => t.t === ';' || t.t === 'GO');
}

// ---------------------------------------------------------------- Move Statement

/** Whether a line at the margin with no code (a comment, a string's line) is inside a block of indent `base`. */
function inside(s, p, base) {
  let q = p + 1;
  while (q < s.lines.length && (blank(s.lines[q]) || noCode(s, q))) q++;
  return q < s.lines.length && indentOf(s.lines[q]) >= base && !closes(s.lines[q]);
}

/**
 * The statements of the block that holds lines `first`..`last`, from its first one down to the one after `last`'s, and
 * the ones that hold `first` (a) and `last` (b): { parts: [[start, end], …], a, b }. The block is the one the span's
 * least indented line of code is in (in SQL: the BEGIN … END around it, or the file).
 */
function blockParts(s, first, last) {
  const { lines } = s;
  const holding = (parts, k) => parts.findIndex(([p, e]) => p <= k && k <= e);
  if (SQL.has(s.language)) {
    const [from, to] = sqlBlock(s, first, last);
    const parts = sqlParts(s, from, to);
    return { parts, a: holding(parts, first), b: holding(parts, last) };
  }
  let i = -1;
  for (let k = first; k <= last; k++) if (!blank(lines[k]) && !noCode(s, k) && (i < 0 || indentOf(lines[k]) < indentOf(lines[i]))) i = k;
  if (i < 0) i = first;
  const base = indentOf(lines[i]);
  // The block's first line: below the nearest line above that is indented less (its header, or its {).
  let top = i;
  for (let k = i - 1; k >= 0; k--) {
    if (blank(lines[k])) continue;
    if (indentOf(lines[k]) < base) {
      if (noCode(s, k)) continue; // a comment or a string's line at the margin, inside the block
      break;
    }
    top = k;
  }
  // The block's statements from its top, down to the one after the span's last.
  const parts = [];
  let a = -1;
  let b = -1;
  for (let p = nextFilled(lines, top); p < lines.length; p = nextFilled(lines, p)) {
    if (p > first && closes(lines[p])) break; // the block's end
    if (indentOf(lines[p]) < base && !(noCode(s, p) && inside(s, p, base))) break;
    const e = Math.max(p, endOf(s, p));
    parts.push([p, e]);
    if (p <= first && first <= e) a = parts.length - 1;
    if (p <= last && last <= e) b = parts.length - 1;
    if (b >= 0 && parts.length > b + 1) break;
    p = e + 1;
  }
  return { parts, a, b };
}

/**
 * Moves the statement at line `i` over its neighbour above (dir -1) or below (+1), at the same indent: a whole def with
 * its body, an if with its block and its else, one line; with `last`, the statements from `i`'s to `last`'s (a
 * selection's lines) as one. The blank lines between the two stay between them. Null at a block's edge (nothing to swap
 * with there: PyCharm doesn't move a statement out of its block either). Gives the lines it rewrites (`from`..`to`,
 * inclusive), their new text, where the moved statements were (`was`) and where they land (`at`). On a line inside a
 * statement at its indent (a closing }, a lone {, an else) it moves that statement.
 */
export function moveStatement(lines, i, dir, language = '', last = i) {
  const r = moveSpan(lines, i, dir, language, last);
  return r && { from: r.from, to: r.to, text: r.text, was: r.was, at: r.at };
}

/** {@link moveStatement}, with the statement passed (`passed`) and `dir` too: where the other lines go. */
function moveSpan(lines, i, dir, language, last) {
  let first = i;
  while (first <= last && first < lines.length && blank(lines[first])) first++;
  while (last >= first && blank(lines[last] ?? '')) last--;
  if (first < 0 || last >= lines.length || first > last) return null;
  const s = scan(lines, language);
  const { parts, a, b } = blockParts(s, first, last);
  const other = parts[dir < 0 ? a - 1 : b + 1];
  if (a < 0 || b < 0 || !other) return null;
  const me = [parts[a][0], parts[b][1]];
  if (closes(lines[me[0]]) || closes(lines[other[0]])) return null; // a stray closing line stays put
  const moved = lines.slice(me[0], me[1] + 1);
  const passed = lines.slice(other[0], other[1] + 1);
  if (dir < 0) {
    const gap = lines.slice(other[1] + 1, me[0]);
    return { from: other[0], to: me[1], text: [...moved, ...gap, ...passed], was: me, at: [other[0], other[0] + moved.length - 1], passed: other, dir };
  }
  const gap = lines.slice(me[1] + 1, other[0]);
  return { from: me[0], to: other[1], text: [...passed, ...gap, ...moved], was: me, at: [other[1] - moved.length + 1, other[1]], passed: other, dir };
}

/** Where line `x` is after the move `r` (one {@link moveSpan} gave). */
function shiftLine(r, x) {
  const [m0, m1] = r.was;
  const [p0, p1] = r.passed;
  const M = m1 - m0 + 1;
  const P = p1 - p0 + 1;
  if (r.dir < 0) {
    if (x >= m0 && x <= m1) return x - (m0 - p0);
    if (x >= p0 && x <= p1) return x + (m0 - p1 - 1) + M;
    if (x > p1 && x < m0) return x + M - P;
    return x;
  }
  if (x >= m0 && x <= m1) return x + (p1 - m1);
  if (x >= p0 && x <= p1) return x - (p0 - m1 - 1) - M;
  if (x > m1 && x < p0) return x + P - M;
  return x;
}

/**
 * Move Statement with several carets or selections: `spans` are their lines ([first, last] each). The statements they
 * are in move together, each one once (two carets in one statement move it once), the lowest first going down, the
 * highest first going up. Null when one of them can't move (nothing moves then). Gives the new lines and `map`, where
 * an old line is now.
 */
export function moveStatements(lines, spans, dir, language = '') {
  const s = scan(lines, language);
  const found = [];
  for (const [f, l] of spans) {
    let first = f;
    let last = l;
    while (first <= last && blank(lines[first] ?? '')) first++;
    while (last >= first && blank(lines[last] ?? '')) last--;
    if (first > last) continue;
    const { parts, a, b } = blockParts(s, first, last);
    if (a < 0 || b < 0) return null;
    found.push([parts[a][0], parts[b][1]]);
  }
  if (!found.length) return null;
  found.sort((x, y) => x[0] - y[0]);
  const merged = [];
  for (const e of found) {
    const prev = merged.at(-1);
    if (prev && e[0] <= prev[1]) prev[1] = Math.max(prev[1], e[1]);
    else merged.push([...e]);
  }
  if (dir > 0) merged.reverse();
  let now = lines;
  const moves = [];
  for (const [first, last] of merged) {
    const r = moveSpan(now, first, dir, language, last);
    if (!r) return null;
    moves.push(r);
    now = [...now.slice(0, r.from), ...r.text, ...now.slice(r.to + 1)];
  }
  return { lines: now, map: (x) => moves.reduce((y, r) => shiftLine(r, y), x) };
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
const NOT_METHODS = new Set(['if', 'for', 'foreach', 'while', 'switch', 'catch', 'return', 'new', 'else', 'do', 'using', 'lock', 'fixed', 'sizeof', 'typeof', 'nameof', 'await', 'throw', 'yield', 'super', 'this', 'function', 'with', 'elif', 'print', 'synchronized', 'when', 'guard']);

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
        const body = /\{\s*(?:\/\/.*)?$/.test(rest) || /^\s*\{/.test(lines[i + 1] ?? '') || /^\([^)]*\)\s*(?::[^=]*)?=>/.test(rest)
          || /^\([^)]*\)\s*(?::[^{=]*)?\{.*\}\s*[,;]?\s*$/.test(rest); // a method on one line: set(v) { this.v = v; }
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

// Languages whose strings maskLines knows whole, holes and all (Python's f-strings, JavaScript's ${ }). In the others a
// string can hold code the mask doesn't keep (Kotlin's "$name"): the editor's tokens tell.
const MASKED = new Set(['python', 'javascript', 'typescript']);
// Named arguments: f(size: x) in C#, Swift and Dart; f(size = x) in Python and Kotlin.
const COLON_ARGS = new Set(['csharp', 'swift', 'dart']);
const EQUALS_ARGS = new Set(['python', 'kotlin']);
// Languages where a bare name in a method can be the class's own field (no this. needed).
const IMPLICIT_THIS = new Set(['csharp', 'java', 'kotlin', 'swift', 'cpp', 'dart', 'scala', 'objective-c']);
const NAME_AT_END = /(?:^|[^\p{L}\p{N}_$])([\p{L}_$][\p{L}\p{N}_$]*)\s*$/u;
const NOT_CALLS = new Set(['if', 'for', 'while', 'switch', 'catch', 'return', 'and', 'or', 'not', 'in', 'is', 'elif',
  'with', 'lambda', 'await', 'yield', 'typeof', 'new', 'foreach', 'using', 'lock', 'when', 'match', 'case']);

/**
 * What a bracket opened after `before` (its line's code up to it; `above`, the code line before, when that's empty) is:
 * { ch, params (a definition's parameter list), callee (the name a call's ( follows, null when it isn't one), cls (a
 * class's body), imp / exp (an import's or export's { }), obj (an object literal's or a pattern's { }) }.
 */
function bracketKind(c, before, above) {
  const head = before.trim() === '' ? `${above} ${before}` : before;
  if (c === '(') {
    if (/\b(?:def|fun|func|function\*?|init|constructor)\s*(?:<[^>]*>\s*)?(?:[\p{L}_$][\p{L}\p{N}_$]*(?:\.[\p{L}_$][\p{L}\p{N}_$]*)?)?\s*(?:<[^>]*>|\[[^\]]*\])?\s*$/u.test(head)) {
      return { ch: c, params: true };
    }
    const callee = NAME_AT_END.exec(before)?.[1];
    return { ch: c, callee: callee && !NOT_CALLS.has(callee) ? callee : null };
  }
  if (c === '{') {
    if (/\b(?:class|struct|record|interface|enum|object|trait|protocol|extension)\b[^;{}=]*$/.test(head)) return { ch: c, cls: true };
    if (/^\s*import\b/.test(head)) return { ch: c, imp: true };
    if (/^\s*export\s*(?:type\s*)?$/.test(head)) return { ch: c, exp: true };
    // Blocks, not objects: a case's (case 1: {), and JSX's expressions (<A name={name}>).
    if (/(?:\bcase\b[^:]*|\bdefault\s*):\s*$/.test(head) || /<[\p{L}_$][\p{L}\p{N}_$.:-]*(?:\s[^<>]*)?\s[\p{L}_$][\p{L}\p{N}_$:-]*\s*=\s*$/u.test(head)) return { ch: c };
    return { ch: c, obj: /(?:[=(,:[?!&|<]|\breturn|\byield|\bawait|\bconst|\blet|\bvar|\.\.\.)\s*$/.test(head) };
  }
  return { ch: c };
}

/** The first code character after column `col` of line `line`, over the lines below when the line ends there. */
function nextChar(code, line, col) {
  let rest = code[line].slice(col).trim();
  for (let k = line + 1; !rest && k < code.length; k++) rest = code[k].trim();
  return rest[0] ?? '';
}

/**
 * Every place `name` stands, in order: { line, col, kind }. kind is 'name'; 'attribute' (after a `.`); 'keyword', a
 * named argument (Python's and Kotlin's f(name=…), C#'s, Swift's and Dart's f(name: …)), which is the called function's
 * parameter and not this name, with `call`, the called function's name (null when it can't be told); in JavaScript and
 * TypeScript 'key' (an object's key { name: … }, an import's or export's other name) and 'shorthand' ({ name }, with
 * `as`: 'object', 'import' or 'export'); and 'member', a class member's declaration (a field, a property, a method). A
 * def's own parameters are names. Strings and comments are left out in Python, JavaScript and TypeScript; in other
 * languages the caller leaves them out (the editor, by Monaco's tokens).
 */
export function nameUses(lines, name, language = '') {
  const python = language === 'python';
  const js = TEMPLATES.has(language);
  const members = js || IMPLICIT_THIS.has(language);
  const mask = maskLines(lines, language);
  const any = new RegExp(nameRx(name, true), 'gu');
  const bare = new RegExp(nameRx(name), 'uy');
  const out = [];
  let open = []; // the brackets open here (see bracketKind)
  let prev = ''; // the last code character before here, over the lines
  let above = ''; // the last line with code before this one
  (MASKED.has(language) ? mask : lines).forEach((text, line) => {
    const code = mask[line];
    if (python && /^\s*(?:async\s+)?(?:def|class)\b/.test(code)) open = []; // never inside brackets
    let p = 0;
    const to = (end) => {
      for (; p < end; p++) {
        const c = code[p];
        if (c === ' ' || c === '\t') continue;
        if (c === '(' || c === '[' || c === '{') open.push(bracketKind(c, code.slice(0, p), above));
        else if (c === ')' || c === ']' || c === '}') open.pop();
        prev = c;
      }
    };
    for (const m of text.matchAll(any)) {
      to(m.index);
      bare.lastIndex = m.index;
      const use = { line, col: m.index, kind: bare.test(text) ? 'name' : 'attribute' };
      out.push(use);
      if (use.kind !== 'name') continue;
      const top = open.at(-1);
      const lead = code.slice(0, m.index);
      const rest = code.slice(m.index + name.length);
      const opener = prev === '(' || prev === ',';
      if (top?.ch === '(' && !top.params && opener
        && ((EQUALS_ARGS.has(language) && /^\s*=(?!=)/.test(rest)) || (COLON_ARGS.has(language) && /^\s*:(?!:)/.test(rest)))) {
        use.kind = 'keyword';
        use.call = top.callee ?? null;
      } else if (js && top?.imp) {
        if (/^\s+as\b/.test(rest)) use.kind = 'key'; // import { name as other }: the module's name
        else if (!/\bas\s*$/.test(lead)) { use.kind = 'shorthand'; use.as = 'import'; }
      } else if (js && top?.exp) {
        if (/\bas\s*$/.test(lead) || /^[^}]*\}\s*from\b/.test(rest)) use.kind = 'key'; // export { x as name }, … from
        else if (!/^\s+as\b/.test(rest)) { use.kind = 'shorthand'; use.as = 'export'; }
      } else if (js && /^\s*=(?!=)/.test(rest) && /<[\p{L}_$][\p{L}\p{N}_$.:-]*(?:\s[^<>]*)?\s$/u.test(lead)) {
        use.kind = 'key'; // a JSX attribute: <A name={…}>
      } else if (js && top?.obj && (prev === '{' || prev === ',' || prev === ';')) {
        const next = nextChar(mask, line, m.index + name.length);
        if (/^\s*\??:(?!:)/.test(rest) || (next === '(' && prev !== ';')) use.kind = 'key'; // { name: 1 }, { name() {} }
        else if (prev !== ';' && (next === ',' || next === '}' || (next === '=' && !/^\s*=[=>]/.test(rest)))) {
          use.kind = 'shorthand';
          use.as = 'object';
        }
      } else if (members && top?.cls && !/[=(:?]/.test(lead) && /^\s*(?:[;=:({?!<,]|$)/.test(rest)) use.kind = 'member';
      else if (js && top?.params && /\b(?:public|private|protected|readonly)\s+$/.test(lead)) use.kind = 'member'; // constructor(private name)
    }
    to(code.length);
    if (code.trim()) above = code;
  });
  return out;
}

/** A definition's parameter list (the text inside its brackets), from its signature's code; `x` in x => …. */
function paramsOf(signature, fnName) {
  const at = signature.indexOf(fnName);
  const rest = at >= 0 ? signature.slice(at + fnName.length) : signature;
  const arrow = /^\s*(?::[^=]*)?=\s*(?:async\s+)?([\p{L}_$][\p{L}\p{N}_$]*)\s*=>/u.exec(rest);
  if (arrow) return arrow[1];
  const from = rest.indexOf('(');
  if (from < 0) return '';
  for (let k = from, depth = 0; k < rest.length; k++) {
    if (rest[k] === '(') depth++;
    else if (rest[k] === ')' && --depth === 0) return rest.slice(from + 1, k);
  }
  return rest.slice(from + 1);
}

/**
 * Whether the function `fn` (an outline item) owns `name`: 'param' when it's one of its parameters, true when it's
 * assigned in its own body (not in a function or class inside it), 'global' when its body says global name (Python),
 * else false (nonlocal too).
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
  const params = paramsOf(code.slice(fn.line, sigEnd + 1).join('\n'), fn.name);
  const n = escapeRx(name);
  // A parameter's own name: first, or after a , a destructuring bracket, ... or * (a default's names aren't it).
  if (new RegExp(`(?:^|[,{[]|\\.\\.\\.|\\*)\\s*(?:(?:public|private|protected|readonly|override)\\s+)*\\**\\s*${n}\\s*(?=[:=,)}\\]?]|$)`, 'mu').test(params)) return 'param';
  // Its own body: the lines of what's defined inside it are left out (their first line, the def, stays).
  const inner = new Set();
  for (const c of fn.children) for (let k = c.line + 1; k <= c.end; k++) inner.add(k);
  const body = [];
  for (let k = sigEnd + 1; k <= fn.end; k++) if (!inner.has(k)) body.push(code[k]);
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

/** The nearest function around line `line` that owns `name`, and how ({ fn, own }); null for the whole file. */
function scopeOf(lines, line, name, language) {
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
    if (own) return { fn, own };
  }
  return null;
}

/**
 * The lines a rename of `name` (at line `line`) stays within, as [first, last]: the nearest function around it that owns
 * the name (a parameter, or assigned there and not global), walking out from the innermost; null for the whole file
 * when none does. Python, JavaScript and TypeScript; any other language renames in the whole file.
 */
export function renameScope(lines, line, name, language) {
  const found = scopeOf(lines, line, name, language);
  return found ? [found.fn.line, found.fn.end] : null;
}

/**
 * What Rename changes for `name` at line / col: { scope ([first, last], or null for the whole file), uses: [{ line, col,
 * as? }] (the places to rename; `as` for a shorthand, see nameUses), left (named arguments it couldn't match to the
 * function: their call isn't by name) }, or { reject: 'keyword' } on a named argument (it names the called function's
 * parameter). A rename that starts on an attribute, an object's key or a class member's declaration renames the member:
 * the whole file, attributes and keys too; so does one of a name the class declares, where a bare name can be the
 * class's own (C#, Java, Kotlin …). Any other one leaves attributes, keys, members and named arguments alone, except a
 * Python function's own parameter: the keyword arguments of the calls to it by name (f(name=…), self.f(name=…)) go
 * with it.
 */
export function renameTargets(lines, line, col, name, language) {
  const uses = nameUses(lines, name, language);
  const here = uses.find((u) => u.line === line && u.col === col);
  if (here?.kind === 'keyword') return { reject: 'keyword' };
  const member = ['attribute', 'key', 'member'].includes(here?.kind) || (IMPLICIT_THIS.has(language) && uses.some((u) => u.kind === 'member'));
  const found = member ? null : scopeOf(lines, line, name, language);
  const scope = found ? [found.fn.line, found.fn.end] : null;
  const [first, last] = scope ?? [0, lines.length - 1];
  const fn = found?.own === 'param' && EQUALS_ARGS.has(language) ? found.fn.name : null;
  const take = (u) => {
    if (u.kind === 'keyword') return fn !== null && u.call === fn;
    if (u.line < first || u.line > last) return false;
    return u.kind === 'name' || u.kind === 'shorthand' || (member && u.kind !== 'keyword');
  };
  return {
    scope,
    uses: uses.filter(take).map((u) => (u.kind === 'shorthand' && !member ? { line: u.line, col: u.col, as: u.as } : { line: u.line, col: u.col })),
    left: fn === null ? 0 : uses.filter((u) => u.kind === 'keyword' && u.call === null).length,
  };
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

// ---------------------------------------------------------------- TODO and FIXME in comments

/**
 * Where a TODO or FIXME starts in a comment's text, or -1: in capitals anywhere, in any case at the comment's start or
 * before a : or ( ("todo: …", "todo(ali)"), so a sentence about a todo list isn't one.
 */
export function todoAt(comment) {
  const m = /(?<![\p{L}\p{N}_])(?:todo|fixme)(?![\p{L}\p{N}_])/iu;
  for (let from = 0; ;) {
    const hit = m.exec(comment.slice(from));
    if (!hit) return -1;
    const at = from + hit.index;
    const word = hit[0];
    const after = comment.slice(at + word.length);
    if (word === word.toUpperCase() || /^\s*[:(]/.test(after) || !/[\p{L}\p{N}_]/u.test(comment.slice(0, at))) return at;
    from = at + word.length;
  }
}

// ---------------------------------------------------------------- Python: Enter inside a string splits it in two

/** The length of the escape at text[i] (\n, \x41, \u00e9, \N{…}), or 1. A raw string's backslash only holds the next character. */
function escapeAt(text, i, raw) {
  if (text[i] !== '\\') return 1;
  const m = raw ? null : /^\\(?:x[\da-fA-F]{2}|u[\da-fA-F]{4}|U[\da-fA-F]{8}|N\{[^}]*\}|[0-7]{1,3})/.exec(text.slice(i, i + 80));
  return m ? m[0].length : 2;
}

/**
 * Enter at `col` of line `i`, inside a one-line Python string: the string closes there and opens again on the next line
 * (its prefix and quote kept), lined up under its start, so the two halves are the same text. Outside brackets that
 * needs parentheses, put around it (and the strings right beside it, which are one with it), or a \ when the statement
 * already goes on with one. A caret inside an escape or a {{ splits before it. Null where a plain Enter is right:
 * outside a string, in a triple-quoted one, in an f-string's {…}, in a string not closed yet.
 * Gives { at: the column split, open, close: the columns the ( and ) go at (or null), before, after: what goes at the
 * end of this line and the start of the next }.
 */
export function splitPythonString(lines, i, col) {
  const text = lines[i] ?? '';
  let depth = 0;
  let triple = null; // { quote, raw }: a triple-quoted string open over lines
  let goesOn = false; // the line before ended with a \
  for (let n = 0; n <= i; n++) {
    const line = lines[n];
    const here = [];
    let found = null;
    let j = 0;
    const from = depth;
    let depthAt = from;
    while (j < line.length) {
      if (triple) {
        if (line[j] === '\\') { j += 2; continue; }
        if (!line.startsWith(triple, j)) { j++; continue; }
        j += 3;
        triple = null;
        continue;
      }
      const c = line[j];
      if (c === '#') break;
      if ('([{'.includes(c)) { depth++; j++; continue; }
      if (')]}'.includes(c)) { depth = Math.max(0, depth - 1); j++; continue; }
      if (c !== '"' && c !== "'") { j++; continue; }
      const prefix = /(?<![\p{L}\p{N}_])[rRbBuUfFtT]{1,2}$/u.exec(line.slice(0, j))?.[0] ?? '';
      if (line.startsWith(c.repeat(3), j)) { triple = c.repeat(3); j += 3; continue; }
      const raw = /r/i.test(prefix);
      const holes = /[ft]/i.test(prefix);
      const s = { start: j - prefix.length, quote: j, end: -1, at: -1, prefix, q: c };
      let hole = 0;
      let k = j + 1;
      while (k < line.length) {
        if (line[k] === c) { s.end = k + 1; break; }
        if (hole > 0) {
          if (line[k] === '"' || line[k] === "'") { // a string inside the hole
            const to = line.indexOf(line[k], k + 1);
            if (to < 0) { k = line.length; break; }
            k = to + 1;
            continue;
          }
          if (line[k] === '{') hole++;
          else if (line[k] === '}') hole--;
          k++;
          continue;
        }
        if (n === i && k <= col) s.at = k;
        if (holes && (line[k] === '{' || line[k] === '}') && line[k + 1] === line[k]) { k += 2; continue; }
        if (holes && line[k] === '{') { hole = 1; k++; continue; }
        k += escapeAt(line, k, raw);
      }
      if (s.end < 0) { // not closed on its line
        if (n === i && col > j) return null;
        break;
      }
      if (n === i && s.end - 1 <= col && s.end - 1 > j) s.at = s.end - 1;
      here.push(s);
      if (n === i && col > j && col < s.end) { found = s; depthAt = depth; }
      j = s.end;
    }
    if (n < i) {
      goesOn = !triple && /\\$/.test(line);
      continue;
    }
    if (!found) return null;
    if (found.at < 0) found.at = found.quote + 1; // right after the opening quote
    if (inHole(text, found, col)) return null;
    const pad = (to) => text.slice(0, to).replace(/[^\t]/g, ' ');
    const again = found.prefix + found.q;
    if (depthAt > 0) return { at: found.at, open: null, close: null, before: found.q, after: pad(found.start) + again };
    if (goesOn || /\\$/.test(text)) return { at: found.at, open: null, close: null, before: found.q + ' \\', after: pad(found.start) + again };
    let a = here.indexOf(found);
    let b = a;
    while (a > 0 && !text.slice(here[a - 1].end, here[a].start).trim()) a--;
    while (b < here.length - 1 && !text.slice(here[b].end, here[b + 1].start).trim()) b++;
    return { at: found.at, open: here[a].start, close: here[b].end, before: found.q, after: pad(here[a].start) + ' ' + again };
  }
  return null;
}

/** Whether `col` is inside one of an f-string's holes ({name}): right before the { or after the } isn't. */
function inHole(text, s, col) {
  if (!/[ft]/i.test(s.prefix)) return false;
  const raw = /r/i.test(s.prefix);
  let hole = 0;
  for (let k = s.quote + 1; k < col;) {
    if (hole === 0 && (text[k] === '{' || text[k] === '}') && text[k + 1] === text[k]) { k += 2; continue; }
    if (hole === 0) {
      if (text[k] === '{') { hole = 1; k++; } else k += escapeAt(text, k, raw);
      continue;
    }
    if (text[k] === '{') hole++;
    else if (text[k] === '}') hole--;
    k++;
  }
  return hole > 0;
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
 * becomes the whole file's; d.formatting.saves counts them, so the page says so once) and anything else null: its
 * `again` ({ kind, run }: the press, to make once more) waits, one per kind ('format', 'imports'; a kind pressed again
 * keeps its place), and {@link formatAnswered} hands them back when the answer comes.
 */
export function askFormat(d, version, save = false, again = null, now = Date.now()) {
  if (d.formatting && now - d.formatting.at < FORMAT_GIVES_UP) {
    if (save) {
      d.formatting.saves = (d.formatting.saves ?? 0) + 1;
      return 'save';
    }
    if (again) (d.formatting.again ??= new Map()).set(again.kind, again.run);
    return null;
  }
  d.formatting = { version, at: now };
  return 'send';
}

/**
 * Crew answered a format of `version`: { again } (the presses made meanwhile, in the order first pressed, to make now:
 * the first goes, the next waits for its answer), and the file is free to format again; null when no format of that
 * version is out (a late answer, to apply nowhere).
 */
export function formatAnswered(d, version) {
  if (!d.formatting || d.formatting.version !== version) return null;
  const again = [...(d.formatting.again?.values() ?? [])];
  d.formatting = null;
  return { again };
}
