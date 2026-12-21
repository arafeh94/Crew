// The code editor's text work (src/Crew.App/DiffView/src/textops.js): statements, definitions and the outline, the
// line diff behind formatting the selected lines, tag pairs, paste indentation, Python's Enter and else:, what Rename
// may touch, .editorconfig on save.
// Run: node --test tests/diffview
import test from 'node:test';
import assert from 'node:assert/strict';
import {
  statementEnd, moveStatement, definitions, outline, renameScope, lineDiff, hunksIn, applyHunks, tagPair, pasteIndent,
  dedentFor, saveChanges, PY_INDENT_AFTER, PY_DEDENT_AFTER, PY_DECREASE, toggleCase, bracketDelta,
} from '../../src/Crew.App/DiffView/src/textops.js';

const L = (s) => s.split('\n');

test('a statement spans its block, its open brackets and its decorators', () => {
  const py = L('@cache\ndef f(a,\n      b):\n    x = 1\n\n    return x\ny = 2');
  assert.equal(statementEnd(py, 0), 5);
  assert.equal(statementEnd(py, 6), 6);
  const js = L('if (a) {\n  b();\n} else {\n  c();\n}\nd();');
  assert.equal(statementEnd(js, 0), 4);
  assert.equal(bracketDelta('x = "(" + f(1'), 1);
  assert.equal(bracketDelta("s = ')' # (("), 0);
});

test('Move Statement swaps a whole def with its neighbour, and stops at the block edge', () => {
  const py = L('def a():\n    return 1\n\ndef b():\n    return 2');
  assert.deepEqual(moveStatement(py, 0, +1), { from: 0, to: 4, text: ['def b():', '    return 2', '', 'def a():', '    return 1'], was: [0, 1], at: [3, 4] });
  assert.deepEqual(moveStatement(py, 3, -1), { from: 0, to: 4, text: ['def b():', '    return 2', '', 'def a():', '    return 1'], was: [3, 4], at: [0, 1] });
  assert.equal(moveStatement(L('x = 1\n\n'), 0, +1), null, 'only blank lines below: nothing to pass');
  const body = L('def f():\n    x = 1\n    y = 2\nz = 3');
  assert.deepEqual(moveStatement(body, 2, -1), { from: 1, to: 2, text: ['    y = 2', '    x = 1'], was: [2, 2], at: [1, 1] });
  assert.equal(moveStatement(body, 1, -1), null, 'the first line of a body stays under its def');
  assert.equal(moveStatement(body, 2, +1), null, 'the last line of a body stays in it');
  const js = L('function a() {\n  return 1;\n}\nfunction b() {\n  return 2;\n}');
  assert.deepEqual(moveStatement(js, 3, -1).text, ['function b() {', '  return 2;', '}', 'function a() {', '  return 1;', '}']);
  assert.deepEqual(moveStatement(js, 2, +1).at, [3, 5], 'on a closing brace: the statement it closes');
});

test('definitions: Python, JS/TS, C# methods, not calls or control flow', () => {
  const names = (src, lang) => definitions(L(src), lang).map((d) => `${d.kind}:${d.name}@${d.line}`);
  assert.deepEqual(names('class A:\n    def f(self):\n        pass\nasync def g():\n    pass', 'python'), ['class:A@0', 'function:f@1', 'function:g@3']);
  assert.deepEqual(names("export function a() {}\nconst b = async (x) => x\nclass C {\n  m(x) {\n  }\n}\ndescribe('x', () => {\nif (a) {", 'javascript'),
    ['function:a@0', 'function:b@1', 'class:C@2', 'function:m@3']);
  assert.deepEqual(names('public class Repo\n{\n    public async Task<int> Count(string q)\n    {\n        if (x) {\n        Foo(1);\n    }\n}', 'csharp'),
    ['class:Repo@0', 'function:Count@2']);
});

test('the outline nests methods in their class, and Markdown headings by level', () => {
  const tree = outline(L('class A:\n    def f(self):\n        pass\n\n    def g(self):\n        pass\ndef h():\n    pass'), 'python');
  assert.deepEqual(tree.map((t) => [t.name, t.line, t.end, t.children.map((c) => [c.name, c.end])]), [['A', 0, 5, [['f', 2], ['g', 5]]], ['h', 6, 7, []]]);
  const cs = outline(L('class R\n{\n    void M()\n    {\n        x();\n    }\n}'), 'csharp');
  assert.deepEqual(cs.map((t) => [t.name, t.end, t.children.map((c) => [c.name, c.line, c.end])]), [['R', 6, [['M', 2, 5]]]]);
  const md = outline(L('# One\ntext\n## Two\n```\n# not a heading\n```\n# Three'), 'markdown');
  assert.deepEqual(md.map((t) => [t.name, t.end, t.children.map((c) => c.name)]), [['One', 5, ['Two']], ['Three', 6, []]]);
});

test("Rename stays in the function for its own names, the whole file for anything else", () => {
  const py = L('total = 0\ndef f(items, n=1):\n    count = 0\n    for it in items:\n        count += it\n    return count\ndef g():\n    global total\n    total = 1');
  assert.deepEqual(renameScope(py, 4, 'count', 'python'), [1, 5], 'assigned in f');
  assert.deepEqual(renameScope(py, 3, 'items', 'python'), [1, 5], 'a parameter');
  assert.deepEqual(renameScope(py, 3, 'it', 'python'), [1, 5], 'a loop variable');
  assert.equal(renameScope(py, 8, 'total', 'python'), null, 'global');
  assert.equal(renameScope(py, 0, 'total', 'python'), null, 'module level');
  assert.equal(renameScope(py, 1, 'f', 'python'), null, "a function's own name");
  const js = L('function a(x) {\n  const y = x + 1;\n  return y;\n}\nconst z = a(1);');
  assert.deepEqual(renameScope(js, 2, 'y', 'javascript'), [0, 3]);
  assert.deepEqual(renameScope(js, 1, 'x', 'javascript'), [0, 3]);
  assert.equal(renameScope(js, 4, 'z', 'javascript'), null);
  assert.equal(renameScope(js, 1, 'a', 'javascript'), null);
});

test('the line diff finds the changed stretches; only the selected ones apply', () => {
  const a = ['a', 'b', 'c', 'd', 'e', 'f'];
  const b = ['a', 'B', 'c', 'd', 'E1', 'E2', 'f'];
  const h = lineDiff(a, b);
  assert.deepEqual(h, [{ aStart: 1, aEnd: 2, bStart: 1, bEnd: 2 }, { aStart: 4, aEnd: 5, bStart: 4, bEnd: 6 }]);
  assert.deepEqual(applyHunks(a, b, h), b);
  assert.deepEqual(applyHunks(a, b, hunksIn(h, 3, 5)), ['a', 'b', 'c', 'd', 'E1', 'E2', 'f']);
  assert.deepEqual(applyHunks(a, b, hunksIn(h, 0, 2)), ['a', 'B', 'c', 'd', 'e', 'f']);
  assert.deepEqual(lineDiff(['x'], ['x']), []);
  const was = ['a=1', 'b=2', 'c=3', 'd=4'], now = ['a = 1', 'b = 2', 'c = 3', 'd = 4']; // every line reformatted
  assert.deepEqual(applyHunks(was, now, hunksIn(lineDiff(was, now), 1, 2)), ['a=1', 'b = 2', 'c = 3', 'd=4']);
  assert.deepEqual(lineDiff([], ['n']), [{ aStart: 0, aEnd: 0, bStart: 0, bEnd: 1 }]);
  // a random check: applying every hunk always gives b
  for (let t = 0; t < 200; t++) {
    const r = () => Array.from({ length: Math.floor(Math.random() * 12) }, () => 'abc'[Math.floor(Math.random() * 3)]);
    const p = r(), q = r();
    assert.deepEqual(applyHunks(p, q, lineDiff(p, q)), q, JSON.stringify([p, q]));
  }
});

test('tag pairs: the partner of an HTML or JSX tag name, not void or self-closing tags', () => {
  const html = '<div class="a"><div>x</div><br><img src="a"/></div>';
  assert.deepEqual(tagPair(html, 2), { open: [1, 4], close: [47, 50] });
  assert.deepEqual(tagPair(html, 17), { open: [16, 19], close: [23, 26] });
  assert.deepEqual(tagPair(html, 48), { open: [1, 4], close: [47, 50] });
  assert.equal(tagPair(html, 29), null, '<br> has no partner');
  assert.equal(tagPair(html, 34), null, 'self-closing <img/>');
  const jsx = 'return <Box onClick={() => go(a > b)}><Box/></Box>;';
  const close = jsx.lastIndexOf('</Box>') + 2;
  assert.deepEqual(tagPair(jsx, 9), { open: [8, 11], close: [close, close + 3] });
  assert.equal(tagPair('a < b', 2), null);
  assert.equal(tagPair('const a: Array<string> = []', 16), null, 'a generic has no partner');
});

test('a pasted block lands at the caret with its own shape', () => {
  const o = { tabSize: 4, indentSize: 4, insertSpaces: true };
  // whole lines copied with their indent (8), pasted at an indent of 4
  assert.deepEqual(pasteIndent(['        a = 1', '        if a:', '            b()', ''], '    ', o), ['a = 1', '    if a:', '        b()', '']);
  // copied from the header's first character: the body says where the header was
  assert.deepEqual(pasteIndent(['if x:', '            y()', '            z()'], '    ', o), ['if x:', '        y()', '        z()']);
  // a brace block copied from its first character to its closing brace
  assert.deepEqual(pasteIndent(['if (a) {', '      go();', '    }'], '  ', { ...o, indentSize: 2 }), ['if (a) {', '    go();', '  }']);
  assert.equal(pasteIndent(['one line'], '    ', o), null);
  assert.equal(pasteIndent(['a', '  b'], '', o), null, 'at the margin: as copied');
  assert.equal(pasteIndent(['a', '  b'], 'x = ', o), null, 'after code: as copied');
  assert.equal(pasteIndent(['a', 'b'], '    ', o)?.[1], '    b');
});

test("Python's Enter: indent after a header, dedent after return; else: lines up with its if", () => {
  for (const s of ['def f(x):', '    if a and b:  # c', 'class A(B):', 'async def g():', '    else:', '    try:']) assert.ok(PY_INDENT_AFTER.test(s), s);
  for (const s of ['x = {"a": 1}', 'lambda: 1', 'd = {']) assert.ok(!PY_INDENT_AFTER.test(s), s);
  for (const s of ['    return x', '        pass', '    raise ValueError("x")', '    break']) assert.ok(PY_DEDENT_AFTER.test(s), s);
  for (const s of ['    return (', '    return_value = 1', 'return x', '    return f(a,']) assert.ok(!PY_DEDENT_AFTER.test(s), s);
  for (const s of ['    else:', '  elif x > 1:', 'except ValueError as e:', 'finally:']) assert.ok(PY_DECREASE.test(s), s);
  assert.ok(!PY_DECREASE.test('    elsewhere = 1'));
  assert.equal(dedentFor(L('if a:\n    x = 1\n    else:'), 2), '');
  assert.equal(dedentFor(L('def f():\n    if a:\n        if b:\n            x\n            else:'), 4), '        ', 'the nearest if');
  assert.equal(dedentFor(L('def f():\n    if a:\n        if b:\n            x\n        else:'), 4), null, 'already lined up');
  assert.equal(dedentFor(L('try:\n    with f:\n        z\n        except E:'), 3), '', 'past the with to its try');
  assert.equal(dedentFor(L('def f():\n    x = 1\n    else:'), 2), null, 'no if to belong to');
});

test('.editorconfig on save: trims only when asked, never the cursor lines, adds the final line end', () => {
  const lines = ['a  ', 'b\t', 'c', ''];
  assert.deepEqual(saveChanges(lines, {}), { trim: [], finalNewline: false });
  assert.deepEqual(saveChanges(lines, { trimTrailingWhitespace: true }, new Set([1])), { trim: [{ line: 0, from: 1 }], finalNewline: false });
  assert.equal(saveChanges(['x'], { insertFinalNewline: true }).finalNewline, true);
  assert.equal(saveChanges(['x', ''], { insertFinalNewline: true }).finalNewline, false);
  assert.equal(saveChanges([''], { insertFinalNewline: true }).finalNewline, false, 'an empty file stays empty');
});

test('Toggle Case', () => {
  assert.equal(toggleCase('fooBar'), 'FOOBAR');
  assert.equal(toggleCase('FOO_BAR'), 'foo_bar');
});
