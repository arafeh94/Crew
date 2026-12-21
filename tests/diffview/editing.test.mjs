// The code editor's Move Statement and Rename as the editor runs them (src/Crew.App/DiffView/src/editing.js, which needs
// Monaco, so it's read as text here): every caret and selection goes to textops' moveStatements and comes back moved
// with its text, and Rename writes a shorthand with its key and says when keyword arguments were left.
// Run: node --test tests/diffview
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../', import.meta.url));
const editing = readFileSync(root + 'src/Crew.App/DiffView/src/editing.js', 'utf8');

/** The body of a function in editing.js, from its name to its closing brace at the margin. */
const fn = (name) => {
  const at = editing.indexOf(`function ${name}(`);
  assert.ok(at >= 0, `${name} is there`);
  return editing.slice(at, editing.indexOf('\n}', at) + 2);
};

test('Move Statement takes every caret and selection, and keeps them all', () => {
  const move = fn('moveStatementBy');
  assert.match(move, /ed\.getSelections\(\)/);
  assert.doesNotMatch(move, /ed\.getSelection\(\)/, 'not only the first caret');
  assert.match(move, /ops\.moveStatements\(lines, sels\.map\(/);
  assert.match(move, /const moved = sels\.map\(/, 'every selection comes back');
  assert.match(move, /executeEdits\('crew-move', \[[^\]]*\], moved\)/);
  assert.match(move, /!ops\.statementsKnown\(lines, lang\)/, "SQL with no ; or GO moves lines");
});

test("Rename writes a shorthand with its key and tells about keyword arguments it left", () => {
  const plan = fn('renamePlan');
  assert.match(plan, /object: \(n\) => `\$\{w\.word\}: \$\{n\}`/);
  assert.match(plan, /import: \(n\) => `\$\{w\.word\} as \$\{n\}`/);
  assert.match(plan, /export: \(n\) => `\$\{n\} as \$\{w\.word\}`/);
  assert.match(plan, /left: plan\.left/);
  assert.match(editing, /textEdit: \{ range: e\.range, text: e\.text\(newName\) \}/);
  assert.match(editing, /if \(plan\.left\) \{[\s\S]*?type: 'toast'/);
});
