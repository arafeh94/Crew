// Format (Ctrl+Alt+L) on a selection and Optimize Imports (Ctrl+Alt+O) share one answer, docFormatted. Which lines an
// answer may change travels with its request and comes back with the answer: nothing is kept on the page, so a selection
// Format that got no answer (already formatted, a formatter error, none for the file) can't cut a later Optimize
// Imports down to that old selection. The page and Crew are read as text here (main.js needs Monaco).
// Run: node --test tests/diffview
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../', import.meta.url));
const read = (rel) => readFileSync(root + rel, 'utf8');
const main = read('src/Crew.App/DiffView/src/main.js');
const editing = read('src/Crew.App/DiffView/src/editing.js');
const view = read('src/Crew.App/Views/MonacoDiffView.cs');
const tabs = read('src/Crew.App/Views/GitPage.FileTabs.cs');

/** The body of a JavaScript function in `src`, from its name to its closing brace at the margin. */
const fn = (src, name) => {
  const at = src.indexOf(`function ${name}(`);
  assert.ok(at >= 0, `${name} is there`);
  return src.slice(at, src.indexOf('\n}', at) + 2);
};

test("a selection Format's lines go with its request and come back with its answer", () => {
  assert.match(fn(main, 'formatDoc'), /send\(\{ type: 'docFormat',[^}]*\blines\b/);
  assert.match(fn(main, 'formatDoc'), /const lines = !save && /, 'Format on save takes the whole file');
  assert.match(main, /case 'docFormatted': formatted\(m\.path, m\.text, m\.version, m\.lines, !!m\.save\)/);
  assert.match(fn(main, 'formatted'), /^function formatted\(path, text, version, lines, save\)/);
  assert.match(view, /case "docFormat":[\s\S]*?DocFormat\?\.Invoke\(S\("path"\), S\("text"\), I\("version"\), lines, B\("save"\)\)/);
  assert.match(view, /public void Formatted\(string path, string text, int version, int\[\]\? lines = null, bool save = false\) =>\s*Post\(Json\(new \{ type = "docFormatted", path, text, version, lines, save \}\)\)/);
  assert.match(tabs, /_fileCode\.DocFormat \+= \(key, text, version, lines, save\) => _ = FormatAsync\(key, text, version, lines, save\)/);
});

test('Optimize Imports never answers with a selection, and the page keeps no lines between answers', () => {
  assert.match(fn(editing, 'optimizeImports'), /ctx\.send\(\{ type: 'docImports', path: d\.path, text: model\.getValue\(\), version: [^}]*\}\)/);
  assert.doesNotMatch(fn(editing, 'optimizeImports'), /\blines\b/);
  assert.match(tabs, /_fileCode\.DocImports \+= \(key, text, version\) => _ = FormatAsync\(key, text, version, lines: null, imports: true\)/);
  assert.match(tabs, /_fileCode\.Formatted\(key, done, version, imports \? null : lines\)/);
  assert.doesNotMatch(main, /formatLines/, 'no selection kept on the page: an answer that never came leaves nothing behind');
});
