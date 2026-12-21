// The code editor's suggestions, the plain parts (src/Crew.App/DiffView/src/suggest.js): matching, the list's order,
// where the caret is, a file's names, class members, imported modules, keyword lists. Run: node --test tests/diffview
import test from 'node:test';
import assert from 'node:assert/strict';
import {
  wordsOf, matchClass, rank, syntaxOf, placeAt, scanCode, lineStarts, lineOf, nearest, contextBefore, keywordLists,
  pythonMembers, pythonImports, jsMembers, moduleFiles, GROUP, LIMIT,
} from '../../src/Crew.App/DiffView/src/suggest.js';

const PY = syntaxOf({ comments: { lineComment: '#', blockComment: ["'''", "'''"] }, autoClosingPairs: [{ open: '"', close: '"' }, { open: "'", close: "'" }, { open: '(', close: ')' }] }, 'python');
const JS = syntaxOf({ comments: { lineComment: '//', blockComment: ['/*', '*/'] }, autoClosingPairs: [{ open: '"', close: '"' }, { open: "'", close: "'" }, { open: '`', close: '`' }] }, 'javascript');
const labels = (list) => list.map((c) => c.label);

// ---------------------------------------------------------------- matching

test('a name splits into its words at _ and capitals', () => {
  assert.deepEqual(wordsOf('get_token_usage'), ['get', 'token', 'usage']);
  assert.deepEqual(wordsOf('isMultiPart'), ['is', 'Multi', 'Part']);
  assert.deepEqual(wordsOf('HTMLParser'), ['HTML', 'Parser']);
  assert.deepEqual(wordsOf('value2x'), ['value', '2', 'x']);
  assert.deepEqual(wordsOf('__init__'), ['init']);
});

test('a name matches by its start, then its words, never by scattered letters', () => {
  assert.equal(matchClass('import', 'imp'), 4);
  assert.equal(matchClass('Import', 'imp'), 3);
  assert.equal(matchClass('isMultiPart', 'imp'), 2);
  assert.equal(matchClass('get_token_usage', 'gtu'), 2);
  assert.equal(matchClass('get_token_usage', 'gto'), 2);
  assert.equal(matchClass('get_token_usage', 'tu'), 1); // from a later word
  assert.equal(matchClass('get_token_usage', 'u'), 0); // one letter: only a name's start
  assert.equal(matchClass('item_map', 'imp'), 0); // i…m…p scattered: no
  assert.equal(matchClass('implements', 'ipm'), 0);
  assert.equal(matchClass('ab', 'abc'), 0);
  assert.equal(matchClass('anything', ''), 1);
});

test('the list keeps only what matches, best match then where it is from, nearest first', () => {
  const list = rank([
    { label: 'import', group: GROUP.keyword },
    { label: 'image_path', group: GROUP.here, distance: 12 },
    { label: 'impl', group: GROUP.here, distance: 2 },
    { label: 'item_map', group: GROUP.here, distance: 1 },
    { label: 'ImportError', group: GROUP.builtin },
    { label: 'imports_of', group: GROUP.project, detail: 'app/x.py' },
    { label: 'isMultiPart', group: GROUP.here, distance: 0 },
  ], 'imp');
  // imp: its start (import), then its words' starts (isMultiPart, image_path: im-age p-ath), never item_map.
  assert.deepEqual(labels(list), ['impl', 'import', 'imports_of', 'ImportError', 'isMultiPart', 'image_path']);
  assert.deepEqual(list.map((c) => c.sortText), ['000', '001', '002', '003', '004', '005']);
});

test('a name from several places is listed once, from the best place, with the richest item', () => {
  const list = rank([
    { label: 'build_report', group: GROUP.project, kind: 'function', detail: 'app/report.py', weight: 2 },
    { label: 'build_report', group: GROUP.here, distance: 3, kind: 'variable', weight: 0 },
  ], 'bu');
  assert.equal(list.length, 1);
  assert.equal(list[0].group, GROUP.here);
  assert.equal(list[0].distance, 3);
  assert.equal(list[0].kind, 'function');
  assert.equal(list[0].detail, 'app/report.py');
});

test('private names come after public ones unless an underscore is typed', () => {
  const c = [{ label: '__init__', group: 0 }, { label: '_cache', group: 0 }, { label: 'count', group: 0 }];
  assert.deepEqual(labels(rank(c, '')), ['count', '_cache', '__init__']);
  assert.deepEqual(labels(rank(c, '_')), ['__init__', '_cache']);
});

test('no list when all that matches is the word already typed', () => {
  assert.deepEqual(rank([{ label: 'value', group: 0 }], 'value'), []);
  assert.deepEqual(labels(rank([{ label: 'value', group: 0 }, { label: 'values', group: 0 }], 'value')), ['value', 'values']);
});

test('the list is capped', () => {
  const many = Array.from({ length: 100 }, (_, i) => ({ label: `name${i}`, group: 0, distance: i }));
  const list = rank(many, 'na');
  assert.equal(list.length, LIMIT);
  assert.equal(list[0].label, 'name0');
});

test('an item whose range starts before the word matches with its own typed text', () => {
  const list = rank([{ label: 'div', filterText: '<div', typed: '<d', group: 0 }, { label: 'span', filterText: '<span', typed: '<d', group: 0 }], 'd');
  assert.deepEqual(labels(list), ['div']);
});

// ---------------------------------------------------------------- code, comments, strings

test('a position is in code, a comment or a string', () => {
  const py = 'x = 1  # a note\ns = "text here"\nd = """doc\nmore"""\ny = f"{x}"\n';
  assert.equal(placeAt(py, py.indexOf('x ='), PY), 'code');
  assert.equal(placeAt(py, py.indexOf('note'), PY), 'comment');
  assert.equal(placeAt(py, py.indexOf('a note') + 6, PY), 'comment'); // the comment's line end
  assert.equal(placeAt(py, py.indexOf('here'), PY), 'string');
  assert.equal(placeAt(py, py.indexOf('more'), PY), 'string');
  assert.equal(placeAt(py, py.indexOf('y ='), PY), 'code');
  assert.equal(placeAt(py, py.indexOf('= "text') + 1, PY), 'code');
  const open = 'name = "unfinished';
  assert.equal(placeAt(open, open.length, PY), 'string');
  const js = 'const a = `x ${b}`; /* block\n note */ let c = 1; // end';
  assert.equal(placeAt(js, js.indexOf('note'), JS), 'comment');
  assert.equal(placeAt(js, js.indexOf('let'), JS), 'code');
  assert.equal(placeAt(js, js.indexOf('end'), JS), 'comment');
});

test("a file's names are read from its code only, with what each looks like", () => {
  const py = [
    'import os',
    'from app.models import Order',
    '',
    'class Basket(Base):',
    '    """Holds the order lines (not a name: lines_from_doc)."""',
    '    def total(self):  # sums prices_in_comment',
    '        return sum(self.prices)',
    '',
    'basket = Basket()',
    'label = f"{basket}" + r"raw" + "string_word"',
  ].join('\n');
  const { names, members, after } = scanCode(py, PY);
  assert.equal(names.get('os').kind, 'module');
  assert.equal(names.get('Basket').kind, 'class');
  assert.equal(names.get('total').kind, 'function');
  assert.equal(names.get('sum').kind, 'function');
  assert.equal(names.get('basket').kind, 'variable');
  assert.deepEqual(names.get('basket').at, [py.indexOf('basket =')]);
  for (const gone of ['lines_from_doc', 'prices_in_comment', 'string_word', 'raw', 'r', 'f']) assert.equal(names.has(gone), false, gone);
  assert.deepEqual([...members.get('self')], ['prices']);
  assert.equal(names.get('prices').bare, 0); // only ever a member: not a name to suggest on its own
  assert.equal(names.get('basket').bare, 1);
  // `from . import x` and `from .models import y` aren't members; a chain starting a line is.
  const rel = scanCode('from . import utils\nfrom .models import Order\nrows = (query\n    .filter(x)\n    .all())', PY);
  assert.deepEqual([...rel.after], ['filter', 'all']);
  assert.ok(after.has('prices'));
  assert.equal(after.has('total'), false);
});

test('members are read after -> and :: too', () => {
  const cpp = syntaxOf({ comments: { lineComment: '//', blockComment: ['/*', '*/'] }, autoClosingPairs: [{ open: '"', close: '"' }] }, 'cpp');
  const { members } = scanCode('node->next = list::head; a.b().c', cpp);
  assert.deepEqual([...members.get('node')], ['next']);
  assert.deepEqual([...members.get('list')], ['head']);
  assert.deepEqual([...members.get('a')], ['b']);
  assert.equal(members.has('b'), false); // b() is a call: c's object isn't known
});

test('the nearest other place of a name, in lines', () => {
  const text = 'alpha\nbeta\n\nalpha beta\n\n\nalp';
  const starts = lineStarts(text);
  assert.equal(lineOf(starts, text.indexOf('beta')), 1);
  const { names } = scanCode(text, PY);
  const at = text.length;
  assert.equal(nearest(names.get('alpha').at, at, at - 3, starts), 3);
  assert.equal(nearest(names.get('alp').at, at, at - 3, starts), Infinity); // only the word being typed
});

// ---------------------------------------------------------------- the caret

test('before the caret: a member after its dot, or a word', () => {
  assert.deepEqual(contextBefore('        self.', 'python'), { member: true, object: 'self', op: '.' });
  assert.deepEqual(contextBefore('x = self.repo.li', 'python'), { member: true, object: 'self.repo', op: '.' });
  assert.deepEqual(contextBefore('foo().', 'python'), { member: true, object: '', op: '.' });
  assert.deepEqual(contextBefore('    .then', 'javascript'), { member: true, object: '', op: '.' });
  assert.deepEqual(contextBefore('p->ne', 'cpp'), { member: true, object: 'p', op: '->' });
  assert.deepEqual(contextBefore('std::', 'cpp'), { member: true, object: 'std', op: '::' });
  assert.deepEqual(contextBefore('x = imp', 'python'), { member: false });
  assert.deepEqual(contextBefore('def f():', 'python'), { member: false });
  assert.equal(contextBefore('x = 1.', 'python'), null);
  assert.equal(contextBefore('x = 0x1F.', 'python'), null);
  assert.equal(contextBefore('[...', 'javascript'), null);
  assert.equal(contextBefore('from .', 'python'), null);
  assert.deepEqual(contextBefore('a1.', 'python'), { member: true, object: 'a1', op: '.' });
});

// ---------------------------------------------------------------- keywords

test("a grammar's keywords and built-ins come from its word lists", () => {
  const { keywords, builtins } = keywordLists({
    keywords: ['if', 'else', 'return'], typeKeywords: ['int', 'bool'], builtins: ['len', 'print', 'if'], constants: ['true'],
    operators: ['+', '==', 'and'], symbols: /[=><!~?:&|+\-*/^%]+/, brackets: [{ open: '{', close: '}', token: 'x' }],
    invalidKeywords: ['bad'], tokenizer: { root: [] }, flow: ['break'],
  });
  assert.deepEqual(keywords.sort(), ['bool', 'break', 'else', 'if', 'int', 'return']);
  assert.deepEqual(builtins.sort(), ['and', 'len', 'print', 'true']);
  assert.deepEqual(keywordLists(undefined), { keywords: [], builtins: [] });
});

// ---------------------------------------------------------------- Python classes

const SHOP = [
  'class Base:',
  '    kind = "base"',
  '    def describe(self):',
  '        return self.kind',
  '',
  'class Basket(Base):',
  '    """A basket.',
  '    Args:',
  '        owner: who',
  '    """',
  '    limit: int = 10',
  '',
  '    def __init__(self, owner):',
  '        self.owner = owner',
  '        self.items, self._total = [], 0',
  '        if self.limit == 3:',
  '            pass',
  '',
  '    @property',
  '    def total(self):',
  '        return self._total',
  '',
  '    async def add(self, item):',
  '        self.count += 1',
  '        self.',
  '',
  '    class Line:',
  '        def price(self):',
  '            self.amount = 1',
  '',
  'basket = Basket("me")',
].join('\n');

test("self. lists the class's methods, attributes and what it sets, then what its base adds", () => {
  const line = SHOP.split('\n').indexOf('        self.');
  const found = pythonMembers(SHOP, line, 'self');
  const byName = Object.fromEntries(found.map((m) => [m.name, m]));
  assert.deepEqual(found.map((m) => m.name), ['limit', '__init__', 'owner', 'items', '_total', 'total', 'add', 'count', 'Line', 'kind', 'describe']);
  assert.equal(byName.total.kind, 'property');
  assert.equal(byName.add.kind, 'method');
  assert.equal(byName.limit.kind, 'field');
  assert.equal(byName.Line.kind, 'class');
  assert.equal(byName.kind.inherited, true);
  assert.equal(byName.describe.owner, 'Base');
  assert.equal(byName.amount, undefined); // the nested class's own
  assert.equal(byName.Args, undefined); // a docstring's line
});

test("self. in a nested class lists that class's members; a class's name lists its own", () => {
  const line = SHOP.split('\n').indexOf('            self.amount = 1');
  assert.deepEqual(pythonMembers(SHOP, line, 'self').map((m) => m.name), ['price', 'amount']);
  assert.deepEqual(pythonMembers(SHOP, 0, 'Base').map((m) => m.name), ['kind', 'describe']);
  assert.deepEqual(pythonMembers(SHOP, SHOP.split('\n').length - 1, 'self'), []); // not in a class
});

test("Python's imports: the name used → the module", () => {
  const m = pythonImports([
    'import os, numpy as np',
    'import app.core.db',
    'from . import utils',
    'from ..shared import config as cfg',
    'from app.services import (',
    '    billing,',
    '    mail as mailer,',
    ')',
  ].join('\n'));
  assert.equal(m.get('np'), 'numpy');
  assert.equal(m.get('app.core'), 'app.core');
  assert.equal(m.get('app.core.db'), 'app.core.db');
  assert.equal(m.get('utils'), '.utils');
  assert.equal(m.get('cfg'), '..shared.config');
  assert.equal(m.get('billing'), 'app.services.billing');
  assert.equal(m.get('mailer'), 'app.services.mail');
});

test("an imported module's files, for its top-level names", () => {
  const py = 'from . import utils\nfrom ..shared import config as cfg\nimport app.core.db as db\n';
  assert.deepEqual(moduleFiles(py, 'utils', 'python', 'app/api/routes.py'), ['app/api/utils.py', 'app/api/utils/__init__.py']);
  assert.deepEqual(moduleFiles(py, 'cfg', 'python', 'app/api/routes.py'), ['app/shared/config.py', 'app/shared/config/__init__.py']);
  assert.deepEqual(moduleFiles(py, 'db', 'python', 'app/api/routes.py'), ['app/core/db.py', 'app/core/db/__init__.py']);
  assert.equal(moduleFiles(py, 'os', 'python', 'app/api/routes.py'), null);
  const js = "import * as api from '../lib/api';\nconst util = require('./util.js');\nimport React from 'react';\n";
  assert.deepEqual(moduleFiles(js, 'api', 'typescript', 'web/src/app.ts').slice(0, 2), ['web/lib/api.ts', 'web/lib/api.tsx']);
  assert.ok(moduleFiles(js, 'api', 'typescript', 'web/src/app.ts').includes('web/lib/api/index.ts'));
  assert.deepEqual(moduleFiles(js, 'util', 'javascript', 'web/src/app.js').slice(0, 2), ['web/src/util.js', 'web/src/util.ts']);
  assert.equal(moduleFiles(js, 'React', 'javascript', 'web/src/app.js'), null);
});

// ---------------------------------------------------------------- JS classes

test("this. lists the JS class's methods, fields, accessors and what it sets", () => {
  const js = [
    'class Cart extends Base {',
    '  static count = 0;',
    '  #secret = 1',
    '  items = []',
    '  @Input() label: string;',
    '  constructor(owner) { super(); this.owner = owner; this.ready = false; }',
    '  get total() { return this.items.length; }',
    '  async add(item) {',
    '    if (this.items == null) return;',
    '    this.',
    '  }',
    '  remove = (item) => { this.items = this.items.filter((x) => x !== item); };',
    '}',
    'const other = { a() {} };',
  ].join('\n');
  const found = jsMembers(js, js.indexOf('    this.') + 9, JS);
  assert.deepEqual(found.map((m) => m.name).sort(), ['add', 'count', 'items', 'label', 'owner', 'ready', 'remove', 'secret', 'total'].sort());
  assert.equal(found.find((m) => m.name === 'total').kind, 'property');
  assert.equal(found.find((m) => m.name === 'add').kind, 'method');
  assert.deepEqual(jsMembers(js, js.indexOf('const other'), JS), []);
});
