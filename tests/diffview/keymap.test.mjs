// The code editor's key table (src/Crew.App/DiffView/src/keymap.js): no key does two things in one place, every
// command is one that exists (Monaco's in the built bundle, Crew's in editing.js, main.js or the C# that handles the
// page's keys), and the keys the owner asked for stay where they are. Run: node --test tests/diffview
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import {
  FREE, KEYMAP, SCOPES, bindings, clashes, dropped, keyCodeName, keyOfEvent, normKey, parseKey, toMonaco,
} from '../../src/Crew.App/DiffView/src/keymap.js';

const root = fileURLToPath(new URL('../../', import.meta.url));
const read = (rel) => readFileSync(root + rel, 'utf8');
const DIST = 'src/Crew.App/DiffView/dist/';
const bundle = [read(DIST + 'app.js'), ...readdirSync(root + DIST + 'chunks').filter((f) => f.endsWith('.js')).map((f) => read(DIST + 'chunks/' + f))].join('\n');
const editing = read('src/Crew.App/DiffView/src/editing.js');
const main = read('src/Crew.App/DiffView/src/main.js');
const host = ['src/Crew.App/Views/GitPage.FileTabs.cs', 'src/Crew.App/Views/MonacoDiffView.cs', 'src/Crew.App/Views/DiffPage.cs'].map(read).join('\n');

const keysOf = (cmd) => bindings().filter((b) => b.cmd === cmd).map((b) => b.key);
const monacoCmd = (cmd) => !/^(crew\.|host:|mouse:)/.test(cmd);
const inBundle = (cmd) => bundle.includes(`"${cmd}"`) || bundle.includes(`'${cmd}'`) || bundle.includes('`' + cmd + '`');

test('no key does two things where their places meet', () => {
  const found = clashes().map(([a, b]) => `${a.key}: ${a.cmd} (${a.scope}) and ${b.cmd} (${b.scope})`);
  assert.deepEqual(found, []);
});

test('every row has a known place, binder and key source', () => {
  for (const row of KEYMAP) {
    assert.ok(SCOPES[row.scope], `${row.cmd}: scope ${row.scope}`);
    assert.ok(['rule', 'action', 'host', 'default', 'browser', 'main'].includes(row.by), `${row.cmd}: by ${row.by}`);
    assert.ok(row.label, `${row.cmd}: a label`);
    for (const [key, from] of row.keys) assert.ok(['pycharm', 'vscode', 'windows', 'crew', 'owner'].includes(from), `${row.cmd} ${key}: from ${from}`);
  }
});

test('every key a binder presses has a key code', () => {
  for (const b of bindings()) {
    if (b.gesture) continue;
    assert.ok(keyCodeName(parseKey(b.key).key), `${b.cmd}: ${b.key}`);
  }
});

test('Monaco\'s commands are in the built bundle', () => {
  const cmds = new Set([
    ...KEYMAP.filter((r) => ['rule', 'default', 'browser'].includes(r.by) && monacoCmd(r.cmd)).map((r) => r.cmd),
    ...dropped().map(([cmd]) => cmd),
  ]);
  const missing = [...cmds].filter((c) => !inBundle(c));
  assert.deepEqual(missing, [], 'npm run build in src/Crew.App/DiffView/src, or a feature import is missing');
});

test('Crew\'s own commands are where the table says', () => {
  for (const row of KEYMAP) {
    if (row.by === 'action') assert.ok(editing.includes(`'${row.cmd}':`), `${row.cmd}: in editing.js's ACTIONS`);
    if (row.by === 'main') assert.ok(main.includes(row.where), `${row.cmd}: main.js has ${row.where}`);
    const sent = row.by === 'host' ? row.cmd.slice('host:'.length) : /^'(\w+)'$/.exec(row.where ?? '')?.[1];
    if (sent) assert.ok(host.includes(`"${sent}"`), `${row.cmd}: Crew handles the key "${sent}"`);
  }
});

test('the keys the owner and Windows set stay put', () => {
  const at = (key, place = 'file') => bindings().filter((b) => b.key === key && SCOPES[b.scope].includes(place)).map((b) => b.cmd);
  assert.deepEqual(at('Ctrl+Enter'), ['editor.action.insertLineAfter']);
  assert.deepEqual(at('Ctrl+N'), ['host:newFile']);
  assert.deepEqual(at('Ctrl+N', 'diffOther'), ['host:newFile']);
  assert.deepEqual(at('Ctrl+D'), ['editor.action.duplicateSelection']);
  assert.deepEqual(at('Ctrl+Z'), ['undo']);
  assert.deepEqual(at('Ctrl+Y'), ['redo']);
  assert.deepEqual(at('Ctrl+Shift+Z'), ['redo']);
  assert.deepEqual(at('Ctrl+S'), ['host:save']);
  assert.deepEqual(at('Ctrl+/'), ['editor.action.commentLine']);
  assert.deepEqual(at('Ctrl+Shift+/'), ['editor.action.blockComment']);
  assert.deepEqual(at('Ctrl+W'), ['editor.action.smartSelect.expand']);
  assert.deepEqual(at('Ctrl+W', 'fileOther'), ['host:closeTab']);
  assert.deepEqual(at('Ctrl+-'), ['editor.fold']);
  assert.deepEqual(at('Ctrl+-', 'diffCode'), ['host:zoomOut']);
  assert.deepEqual(at('Alt+Right'), ['host:nextTab']);
  assert.deepEqual(at('Alt+Right', 'diffCode'), ['host:nextFile']);
});

test("keys Crew's panes have stay free in the code", () => {
  for (const [key] of FREE) assert.deepEqual(bindings().filter((b) => b.key === normKey(key)).map((b) => b.cmd), [], key);
  assert.ok(FREE.some(([key]) => key === 'Ctrl+Alt+Z'), 'Rollback');
});

test('a Monaco key taken off its command does something else in the code', () => {
  for (const [cmd, key] of dropped()) {
    const now = bindings().filter((b) => b.key === key && b.cmd !== cmd && SCOPES[b.scope].includes('file'));
    assert.ok(now.length, `${key} (was ${cmd}) is bound again`);
    assert.ok(!keysOf(cmd).includes(key), `${cmd} doesn't list ${key} it drops`);
  }
});

test('rules and actions bind only real keys, never a page-only key', () => {
  for (const row of KEYMAP) {
    if (!['rule', 'action'].includes(row.by)) continue;
    assert.ok(['code', 'file'].includes(row.scope), `${row.cmd}: Monaco binds it in a code editor`);
  }
});

test('keys are written one way and read from where the key is', () => {
  assert.equal(normKey('Alt+Shift+Up'), 'Shift+Alt+Up');
  assert.equal(normKey('Shift+Ctrl+Alt+J'), 'Ctrl+Shift+Alt+J');
  assert.deepEqual(parseKey('Ctrl+NumPad+'), { ctrl: true, shift: false, alt: false, key: 'NumPad+' });
  assert.deepEqual(parseKey('Ctrl+-'), { ctrl: true, shift: false, alt: false, key: '-' });
  const ev = (code, mods = {}) => ({ code, ctrlKey: false, shiftKey: false, altKey: false, ...mods });
  assert.equal(keyOfEvent(ev('KeyN', { ctrlKey: true, shiftKey: true })), 'Ctrl+Shift+N');
  assert.equal(keyOfEvent(ev('F4', { ctrlKey: true })), 'Ctrl+F4');
  assert.equal(keyOfEvent(ev('Period', { shiftKey: true, altKey: true })), 'Shift+Alt+.');
  assert.equal(keyOfEvent(ev('NumpadSubtract', { ctrlKey: true })), 'Ctrl+NumPad-');
  assert.equal(keyOfEvent(ev('ArrowUp', { altKey: true })), 'Alt+Up');
  assert.equal(keyOfEvent(ev('ControlLeft', { ctrlKey: true })), null);
});

test('keys become Monaco\'s numbers', () => {
  const KeyMod = { CtrlCmd: 2048, Shift: 1024, Alt: 512 };
  const KeyCode = { Enter: 3, KeyD: 33, F6: 64, Minus: 88, NumpadAdd: 109, UpArrow: 16 };
  assert.equal(toMonaco('Ctrl+Enter', { KeyMod, KeyCode }), 2048 | 3);
  assert.equal(toMonaco('Shift+F6', { KeyMod, KeyCode }), 1024 | 64);
  assert.equal(toMonaco('Ctrl+Shift+Alt+Up', { KeyMod, KeyCode }), 2048 | 1024 | 512 | 16);
  assert.equal(toMonaco('Ctrl+NumPad+', { KeyMod, KeyCode }), 2048 | 109);
  assert.throws(() => toMonaco('Ctrl+Wheel up', { KeyMod, KeyCode }));
});
