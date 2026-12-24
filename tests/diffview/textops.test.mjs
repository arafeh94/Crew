// The code editor's text work (src/Crew.App/DiffView/src/textops.js): a line's code, statements (Allman blocks,
// braceless ifs, else and catch parts), definitions and the outline, the line diff behind formatting the selected
// lines, tag pairs, paste indentation, Python's Enter and else:, what Rename may touch (its scope, attributes, keys,
// members and named arguments), SQL's statements, several carets' moves, .editorconfig on save, Toggle Case's ranges.
// Run: node --test tests/diffview
import test from 'node:test';
import assert from 'node:assert/strict';
import {
  statementEnd, moveStatement, definitions, outline, renameScope, lineDiff, hunksIn, applyHunks, tagPair, pasteIndent,
  dedentFor, saveChanges, PY_INDENT_AFTER, PY_DEDENT_AFTER, PY_DECREASE, toggleCase, bracketDelta, codeOf, maskLines,
  nameUses, renameTargets, mergeRanges, askFormat, formatAnswered, FORMAT_GIVES_UP, moveStatements, statementsKnown, splitPythonString, todoAt,
} from '../../src/Crew.App/DiffView/src/textops.js';

const L = (s) => s.split('\n');

test('TODO and FIXME are found in a comment, a sentence about a todo list is not', () => {
  assert.equal(todoAt('# todo: @someone'), 2);
  assert.equal(todoAt('// TODO tidy'), 3);
  assert.equal(todoAt('# later, FIXME this'), 9);
  assert.equal(todoAt('# see the todo(ali)'), 10);
  assert.equal(todoAt('# the todo list, todo: sort'), 17);
  for (const s of ['# the todo list', '# todos', '# my_todo: x', '# METHODTODO']) assert.equal(todoAt(s), -1, s);
});

/** Enter where | is: the text after it, or 'plain' when the editor's own Enter is left to do it. */
function enter(text) {
  const lines = L(text);
  const i = lines.findIndex((l) => l.includes('|'));
  const col = lines[i].indexOf('|');
  lines[i] = lines[i].replace('|', '');
  const to = splitPythonString(lines, i, col);
  if (!to) return 'plain';
  let l = lines[i];
  if (to.close !== null) l = l.slice(0, to.close) + ')' + l.slice(to.close);
  l = l.slice(0, to.at) + to.before + '\n' + to.after + l.slice(to.at);
  if (to.open !== null) l = l.slice(0, to.open) + '(' + l.slice(to.open);
  lines[i] = l;
  return lines.join('\n');
}

test("Enter inside a Python string closes it and opens it again on the next line", () => {
  assert.equal(enter('def f():\n    return "the plan should include |warmup"'), 'def f():\n    return ("the plan should include "\n            "warmup")');
  assert.equal(enter('f(a="one |two", b=1)'), 'f(a="one "\n    "two", b=1)', 'in brackets: no more of them');
  assert.equal(enter('x = [\n    "one |two",\n]'), 'x = [\n    "one "\n    "two",\n]');
  assert.equal(enter("x = f'a {b} |c'"), "x = (f'a {b} '\n     f'c')", 'the prefix goes with it');
  assert.equal(enter('x = "a" "b|c" % y'), 'x = ("a" "b"\n     "c") % y', 'the string beside it is one with it');
  assert.equal(enter('x = "a|b" \\\n    "c"'), 'x = "a" \\\n    "b" \\\n    "c"', 'the statement goes on with a \\');
  assert.equal(enter('x = "a\\|nb"'), 'x = ("a"\n     "\\nb")', 'an escape stays whole');
  assert.equal(enter('x = f"a{|{b"'), 'x = (f"a"\n     f"{{b")');
  assert.equal(enter('x = "it\'s |ok"  # (note'), 'x = ("it\'s "\n     "ok")  # (note');
});

test('Enter is left alone outside a one-line Python string', () => {
  for (const s of ['x = |"a"', 'x = "a"|', 'x = """a |b"""', 'x = """a\nb "c |d" e\n"""', 'x = f"a {b|c} d"', 'x = "a |b', '# "a |b"', 'def f():|'])
    assert.equal(enter(s), 'plain', s);
});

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

test('Move Statement keeps a block whose { is on the next line (Allman) with its header', () => {
  // The review's: b() moved up over an Allman if stays out of it (it became the if's body, and a() always ran).
  const allman = ['    if (x)', '    {', '        a();', '    }', '    b();'];
  assert.equal(statementEnd(allman, 0, 'csharp'), 3);
  assert.deepEqual(moveStatement(allman, 4, -1, 'csharp').text, ['    b();', '    if (x)', '    {', '        a();', '    }']);
  assert.deepEqual(moveStatement(allman, 0, +1, 'csharp').text, ['    b();', '    if (x)', '    {', '        a();', '    }']);
  // The review's: a method moved up over another one keeps its own body (each body stayed where it was).
  const methods = ['void A()', '{', '  a();', '}', 'void B()', '{', '  b();', '}'];
  const swapped = ['void B()', '{', '  b();', '}', 'void A()', '{', '  a();', '}'];
  assert.deepEqual(moveStatement(methods, 4, -1, 'csharp'), { from: 0, to: 7, text: swapped, was: [4, 7], at: [0, 3] });
  assert.deepEqual(moveStatement(methods, 0, +1, 'csharp').text, swapped);
  assert.deepEqual(moveStatement(methods, 1, +1, 'csharp').was, [0, 3], 'on the lone {: the method it opens');
  assert.deepEqual(moveStatement(methods, 7, -1, 'csharp').was, [4, 7], 'on the closing }: the method it closes');
  // The same without a language (a file Crew has no language for): brace rules.
  assert.deepEqual(moveStatement(methods, 4, -1).text, swapped);
  // if / else, try / catch / finally and do / while move whole.
  const ifElse = ['if (a)', '{', '    x();', '}', 'else if (b)', '{', '    y();', '}', 'else', '{', '    z();', '}', 'done();'];
  assert.equal(statementEnd(ifElse, 0, 'csharp'), 11);
  assert.deepEqual(moveStatement(ifElse, 12, -1, 'csharp').text, ['done();', ...ifElse.slice(0, 12)]);
  assert.deepEqual(moveStatement(ifElse, 8, +1, 'csharp').was, [0, 11], 'on the else: the whole if');
  const tryCatch = ['try', '{', '    Go();', '}', 'catch (IOException)', '{', '}', 'finally', '{', '    Done();', '}', 'Next();'];
  assert.equal(statementEnd(tryCatch, 0, 'csharp'), 10);
  const kr = ['if (a) {', '    x();', '}', 'else {', '    y();', '}', 'z();'];
  assert.equal(statementEnd(kr, 0, 'javascript'), 5, 'K&R with the else on its own line');
  assert.equal(statementEnd(['do', '{', '    x();', '}', 'while (more);', 'y();'], 0, 'csharp'), 4);
  // A constructor's : base(…), a where clause, an attribute and a call chain go with their statement.
  const cs = ['[Fact]', 'public Foo(int x)', '    : base(x)', '{', '}', 'public T Get<T>()', '    where T : class', '{', '    return items', '        .OfType<T>()', '        .First();', '}'];
  assert.equal(statementEnd(cs, 0, 'csharp'), 4);
  assert.equal(statementEnd(cs, 5, 'csharp'), 11);
  assert.equal(statementEnd(cs, 8, 'csharp'), 10);
  assert.deepEqual(moveStatement(cs, 5, -1, 'csharp').text, [...cs.slice(5), ...cs.slice(0, 5)], 'the attribute moves with its constructor');
});

test('Move Statement takes a braceless if, for or else with the one statement under it', () => {
  // The review's: moving the if down left log() behind it, and made save() the conditional one.
  const js = ['if (debug)', '  log();', 'save();'];
  assert.equal(statementEnd(js, 0, 'javascript'), 1);
  assert.deepEqual(moveStatement(js, 0, +1, 'javascript'), { from: 0, to: 2, text: ['save();', 'if (debug)', '  log();'], was: [0, 1], at: [1, 2] });
  assert.deepEqual(moveStatement(js, 2, -1, 'javascript').text, ['save();', 'if (debug)', '  log();']);
  assert.equal(moveStatement(js, 1, -1, 'javascript'), null, 'the body stays under its if');
  assert.equal(moveStatement(js, 1, +1, 'javascript'), null);
  // Nested braceless statements, an else, a body over several lines.
  const cs = ['foreach (var i in all)', '    if (i > 1)', '        Log(i,', '            "x");', '    else', '        Skip();', 'Done();'];
  assert.equal(statementEnd(cs, 0, 'csharp'), 5);
  assert.equal(statementEnd(cs, 1, 'csharp'), 5);
  assert.deepEqual(moveStatement(cs, 6, -1, 'csharp').text, ['Done();', ...cs.slice(0, 6)]);
  assert.equal(statementEnd(['if (a &&', '    b)', '    go();', 'stop();'], 0, 'java'), 2, 'a condition over two lines');
  assert.equal(statementEnd(['while (x) step();', 'after();'], 0, 'java'), 0, 'its body on its own line');
  assert.equal(statementEnd(['if (a) go(x)', 'after()'], 0, 'javascript'), 0, 'its body on its line, no semicolon');
  assert.equal(statementEnd(['if (a) {', '  x();', '} else if (b)', '  y();', 'z();'], 0, 'javascript'), 3, 'a braceless else if after a block');
  assert.equal(statementEnd(['if (all.Any(x => { return x; }))', '    Go();', 'Next();'], 0, 'csharp'), 1, 'a lambda in the condition');
});

test('Move Statement keeps Python if / else and try / except together', () => {
  const py = L('if a:\n    x = 1\n# why\nelse:\n    x = 2\ny = 3');
  assert.equal(statementEnd(py, 0, 'python'), 4);
  assert.deepEqual(moveStatement(py, 5, -1, 'python').text, ['y = 3', 'if a:', '    x = 1', '# why', 'else:', '    x = 2']);
  assert.equal(statementEnd(L('try:\n    go()\nexcept E:\n    pass\nfinally:\n    end()\nz()'), 0, 'python'), 5);
  assert.equal(statementEnd(L('@app.route("/x",\n           methods=["GET"])\ndef f():\n    pass\ng()'), 0, 'python'), 3, 'a decorator over two lines');
});

test("a line's code: # is a comment only where the language says so, a Rust lifetime isn't a string", () => {
  // The review's: a # colour ended the line, so Move Statement in CSS ran to the file's end or did nothing.
  const css = ['.z { margin: 0; }', '.a { color: #fff; }', '.b {', '  x: 1;', '}', '.c { y: 2; }'];
  assert.equal(statementEnd(css, 0, 'css'), 0);
  assert.equal(statementEnd(css, 1, 'css'), 1);
  assert.deepEqual(moveStatement(css, 0, +1, 'css').text, ['.a { color: #fff; }', '.z { margin: 0; }']);
  assert.deepEqual(moveStatement(css, 1, +1, 'css').text, ['.b {', '  x: 1;', '}', '.a { color: #fff; }']);
  assert.equal(statementEnd(['#main {', '  color: red;', '}'], 0, 'scss'), 2, 'an id selector');
  assert.equal(statementEnd(['.a,', '.b {', '  x: 1;', '}', '.c {}'], 0, 'css'), 3, 'a list of selectors');
  assert.equal(bracketDelta('a { color: #fff; }', 'less'), 0);
  // The review's: fn f<'a>(…) ended on its own line, so moving the fn moved only its signature.
  const rs = ["fn f<'a>(x: &'a str) -> &'a str {", '    x', '}', 'fn g() {}'];
  assert.equal(statementEnd(rs, 0, 'rust'), 2);
  assert.deepEqual(moveStatement(rs, 3, -1, 'rust').text, ['fn g() {}', ...rs.slice(0, 3)]);
  assert.equal(bracketDelta("let c = '{';", 'rust'), 0, 'a char is still one');
  assert.equal(bracketDelta("let q = '\\'' ; 'outer: loop {", 'rust'), 1, 'an escaped quote, then a label');
  assert.equal(statementEnd(['#[derive(Debug)]', 'struct A {', '    x: i32,', '}'], 0, 'rust'), 3, 'an attribute');
  // Where # is a comment (and Python's // is a division).
  assert.equal(bracketDelta("s = ')' # ((", 'python'), 0);
  assert.equal(bracketDelta('x = f(a // 2)', 'python'), 0);
  assert.equal(bracketDelta('x = f(a) // (', 'javascript'), 0);
  assert.equal(codeOf("x = f'{a}' + rb'(' # (", 'python').trimEnd(), "x =  '{a}' +   ' '", "a string's prefix goes with it; an f-string's holes are code");
  assert.equal(codeOf('const s = `a ${b(1)} c`;', 'typescript'), 'const s = `  ${b(1)}  `;');
  assert.deepEqual(maskLines(['x = """(', 'still (', '""" + y'], 'python'), ['x = """ ', '       ', '""" + y']);
  assert.deepEqual(maskLines(['const t = `a', '${b} (`;'], 'javascript'), ['const t = ` ', '${b}  `;']);
  assert.deepEqual(maskLines(['a(/* x (', ' * it\'s )', ' */ b);'], 'javascript'), ['a(      ', '         ', '    b);']);
  assert.deepEqual(maskLines(['var s = @"C:\\";', 'var r = """', '  { "a": 1 }', '  """;'], 'csharp'),
    ['var s = @"   ";', 'var r = """', '            ', '  """;']);
  assert.deepEqual(maskLines(['const rx = /[(/]"/g, n = a / b;'], 'javascript'), ['const rx = /     /g, n = a / b;']);
  // C#: an interpolated string's holes are code, strings in them too; @"…" with "" right after its quote; {{ is text.
  assert.deepEqual(maskLines(['Log($"a {(t is null ? "no" : T(t))}{(c ? "" : " (x")}");'], 'csharp'),
    ['Log($"  {(t is null ? "  " : T(t))}{(c ? "" : "   ")}");']);
  assert.deepEqual(maskLines(['[R(@"""([^""]*)""|\\S+")]', 'x();'], 'csharp'), ['[R(@"                ")]', 'x();']);
  assert.deepEqual(maskLines(['var a = $"{{x}} {y:0.0} (";', 'var v = $@"{d}"" (', '  {go(1)} )";'], 'csharp'),
    ['var a = $"      {y:   }  ";', 'var v = $@"{d}    ', '  {go(1)}  ";']);
  assert.deepEqual(maskLines(['var u = $"open {', 'x();'], 'csharp'), ['var u = $"     {', 'x();']);
});

test('Move Statement takes a string or comment over several lines whole', () => {
  // A docstring, a template, a C# raw string and a block comment with brackets and quotes in them.
  const py = L('def f():\n    """Steps:\n    1) go\n    """\n    x = 1');
  assert.equal(statementEnd(py, 1, 'python'), 3);
  assert.deepEqual(moveStatement(py, 4, -1, 'python').text, ['    x = 1', '    """Steps:', '    1) go', '    """']);
  const js = ['const html = `', '  <a href="${url}">{</a>', '`;', 'go();'];
  assert.equal(statementEnd(js, 0, 'javascript'), 2);
  const cs = ['var schema = """', '    { "a": [', '    """;', 'Use(schema);'];
  assert.equal(statementEnd(cs, 0, 'csharp'), 2);
  const doc = ['/**', " * It's (one", ' */', 'function a() {}', 'b();'];
  assert.equal(statementEnd(doc, 0, 'javascript'), 2);
  assert.deepEqual(moveStatement(doc, 4, -1, 'javascript').text, ['b();', 'function a() {}']);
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

test('Rename from inside a nested function stays in the function that owns the name', () => {
  // The review's: items inside inner() belongs to outer(); other()'s own items was renamed too (the whole file).
  const py = L('def outer(items):\n    def inner():\n        return len(items)\n    return inner()\n\ndef other(items):\n    return items');
  assert.deepEqual(renameScope(py, 2, 'items', 'python'), [0, 3]);
  assert.deepEqual(renameScope(py, 6, 'items', 'python'), [5, 6]);
  const own = L('def outer():\n    x = 1\n    def inner():\n        x = 2\n        return x\n    return x');
  assert.deepEqual(renameScope(own, 4, 'x', 'python'), [2, 4], "inner's own x");
  assert.deepEqual(renameScope(own, 5, 'x', 'python'), [0, 5], "outer's x (inner's assignment isn't outer's)");
  const nonlocal = L('def outer():\n    x = 1\n    def inner():\n        nonlocal x\n        x = 2\n    return x');
  assert.deepEqual(renameScope(nonlocal, 4, 'x', 'python'), [0, 5], 'nonlocal: the outer one');
  assert.equal(renameScope(L('def f():\n    def g():\n        global x\n        x = 1\n    x = 2'), 3, 'x', 'python'), null, 'global: the whole file');
  assert.deepEqual(renameScope(py, 1, 'inner', 'python'), [0, 3], "a nested function's name belongs to the one around it");
  const js = L('function a(x) {\n  const f = () => x + 1;\n  return f();\n}\nfunction b(x) {\n  return x;\n}');
  assert.deepEqual(renameScope(js, 1, 'x', 'javascript'), [0, 3]);
  assert.equal(renameScope(L('def f():\n    def g():\n        return n\n    return g'), 2, 'n', 'python'), null, 'nobody owns it: the whole file');
});

test('Rename leaves attributes and keyword arguments alone, unless it starts on an attribute', () => {
  const at = (r) => r.uses.map((u) => `${u.line}:${u.col}`);
  // The review's: renaming the parameter to n gave user.n + g(n=n) (g's keyword is g's parameter).
  const py = L('def f(name):\n    return user.name + g(name=name)');
  assert.deepEqual(nameUses(py, 'name', 'python').map((u) => `${u.line}:${u.col}:${u.kind}`), ['0:6:name', '1:16:attribute', '1:25:keyword', '1:30:name']);
  assert.deepEqual(at(renameTargets(py, 0, 6, 'name', 'python')), ['0:6', '1:30']);
  // A whole-file rename skips self.name and obj.name; one started on an attribute takes them.
  const file = L('name = 1\nprint(obj.name, self . name, name)\nclass A:\n    name = 2');
  assert.deepEqual(at(renameTargets(file, 0, 0, 'name', 'python')), ['0:0', '1:29', '3:4']);
  assert.deepEqual(at(renameTargets(file, 1, 10, 'name', 'python')), ['0:0', '1:10', '1:23', '1:29', '3:4']);
  assert.deepEqual(renameTargets(py, 1, 25, 'name', 'python'), { reject: 'keyword' }, 'started on a keyword argument');
  // Keyword arguments over several lines; not a def's own defaults, a comparison, a tuple, a dict or a lambda.
  const more = L('def g(name=None, *, other=name):\n    a, name = 1, 2\n    h(\n        name=name,\n        x=name == 1,\n    )\n    return {"name": name}, (lambda name=1: name)');
  const kinds = nameUses(more, 'name', 'python').map((u) => `${u.line}:${u.col}:${u.kind}`);
  assert.deepEqual(kinds, ['0:6:name', '0:26:name', '1:7:name', '3:8:keyword', '3:13:name', '4:10:name', '6:20:name', '6:35:name', '6:43:name']);
  assert.deepEqual(nameUses(L('def f[T](name=1): pass'), 'name', 'python').map((u) => u.kind), ['name'], 'a generic def');
  assert.deepEqual(nameUses(L('@dataclass(name=x)\nclass B(Base, name=1): pass'), 'name', 'python').map((u) => u.kind), ['keyword', 'keyword']);
  // Not in strings or comments, but in an f-string's holes; JavaScript's ${ } is code, a spread and a range aren't
  // attributes.
  assert.deepEqual(nameUses(L('x = "name" # name\ny = f"{name}"'), 'name', 'python').map((u) => `${u.line}:${u.col}`), ['1:7']);
  const js = L('const s = `${name}.`; f(...name, a.name, 0..name); // name');
  assert.deepEqual(nameUses(js, 'name', 'javascript').map((u) => `${u.col}:${u.kind}`), ['13:name', '27:name', '35:attribute', '44:name']);
  // C#'s $"{name}" is code: there the editor's tokens leave strings out, not the mask.
  assert.deepEqual(nameUses(['var s = $"{name}" + o.name;'], 'name', 'csharp').map((u) => `${u.col}:${u.kind}`), ['11:name', '22:attribute']);
});

/** The lines after Move Statement at line i (null when nothing moves), joined with " / ". */
const moved = (src, i, dir, lang, last = i) => {
  const lines = L(src);
  const r = moveStatement(lines, i, dir, lang, last);
  return r && [...lines.slice(0, r.from), ...r.text, ...lines.slice(r.to + 1)].join(' / ');
};

test('Move Statement in SQL: a statement runs to the ; that ends it or to a GO; BEGIN … END and CASE … END hold theirs', () => {
  // The review's S1, S2, S3 (a CTE stays with its query), S5 and S6 (a ; in a string).
  assert.equal(moved('SELECT a\nFROM t\nWHERE x = 1;\n\nUPDATE t SET a = 1;', 4, -1, 'sql'), 'UPDATE t SET a = 1; /  / SELECT a / FROM t / WHERE x = 1;');
  assert.equal(moved('CREATE PROCEDURE p AS\nBEGIN\n  SELECT 1;\nEND;\nSELECT 2;', 4, -1, 'sql'), 'SELECT 2; / CREATE PROCEDURE p AS / BEGIN /   SELECT 1; / END;');
  assert.equal(moved('WITH c AS (\n  SELECT 1\n)\nSELECT * FROM c;\nSELECT 2;', 4, -1, 'sql'), 'SELECT 2; / WITH c AS ( /   SELECT 1 / ) / SELECT * FROM c;');
  assert.equal(moved('SELECT a,\n       b\n  FROM t;\nSELECT 2;', 3, -1, 'sql'), 'SELECT 2; / SELECT a, /        b /   FROM t;');
  assert.equal(moved("SELECT 'a;b'\nFROM t;\nSELECT 2;", 2, -1, 'sql'), "SELECT 2; / SELECT 'a;b' / FROM t;");
  // From any line of a statement; in a procedure's body its statements move among themselves (a CASE … END inside).
  assert.equal(moved('SELECT a\n  FROM t;\nSELECT 2;', 1, 1, 'sql'), 'SELECT 2; / SELECT a /   FROM t;');
  const proc = 'CREATE PROCEDURE p AS\nBEGIN\n  SELECT 1;\n  UPDATE t\n    SET a = CASE WHEN b THEN 1\n      ELSE 2 END;\nEND;';
  assert.equal(moved(proc, 4, -1, 'sql'), 'CREATE PROCEDURE p AS / BEGIN /   UPDATE t /     SET a = CASE WHEN b THEN 1 /       ELSE 2 END; /   SELECT 1; / END;');
  assert.equal(moved(proc, 2, -1, 'sql'), null, "the body's first statement stays in it");
  // IF … THEN … END IF in a body; BEGIN TRANSACTION isn't a block; TRY / CATCH is one; GO ends a batch.
  assert.equal(moved('CREATE PROCEDURE p()\nBEGIN\n  IF a THEN\n    SELECT 1;\n  END IF;\n  SELECT 2;\nEND;', 5, -1, 'mysql'),
    'CREATE PROCEDURE p() / BEGIN /   SELECT 2; /   IF a THEN /     SELECT 1; /   END IF; / END;');
  assert.equal(moved('BEGIN TRANSACTION;\nUPDATE t SET a = 1;\nCOMMIT;', 2, -1, 'sql'), 'BEGIN TRANSACTION; / COMMIT; / UPDATE t SET a = 1;');
  assert.equal(statementEnd(L('BEGIN TRY\n  SELECT 1;\nEND TRY\nBEGIN CATCH\n  SELECT 2;\nEND CATCH;\nSELECT 3;'), 0, 'sql'), 5);
  assert.equal(statementEnd(L('SELECT 1\nFROM a\nGO\nSELECT 2'), 0, 'sql'), 1);
  // -- comments, $$ bodies and '' quotes are read; a file with no ; and no GO moves lines.
  assert.equal(statementEnd(L("SELECT 'it''s' -- ;\nFROM t;"), 0, 'sql'), 1);
  assert.equal(statementEnd(L('CREATE FUNCTION f() AS $$\nBEGIN\n  RETURN 1;\nEND;\n$$ LANGUAGE plpgsql;\nSELECT f();'), 0, 'pgsql'), 4);
  assert.equal(statementsKnown(L('SELECT 1\nSELECT 2'), 'sql'), false);
  assert.equal(statementsKnown(L('SELECT 1;\nSELECT 2;'), 'sql'), true);
  assert.equal(statementsKnown(L('x = 1'), 'python'), true);
});

test("Move Statement takes a braceless if's statement past the comment lines before it", () => {
  // The review's C14 and C21: the if kept its comment and lost its statement.
  assert.equal(moved('if (a)\n    // why\n    x();\nw();', 0, 1, 'csharp'), 'w(); / if (a) /     // why /     x();');
  assert.equal(moved('if (a)\n    /* why */\n    x();\nw();', 0, 1, 'csharp'), 'w(); / if (a) /     /* why */ /     x();');
  assert.equal(moved('if (a)\n  /* one\n     two */\n  x();\nw();', 0, 1, 'typescript'), 'w(); / if (a) /   /* one /      two */ /   x();');
  assert.equal(statementEnd(L('if (a)\n    // why\n    x();\nw();'), 0, 'javascript'), 2);
});

test("Python: a comment at the margin or a string's lines don't end a block", () => {
  // The review's P14 (commented-out code), P13 (SQL in a string) and P4 (a docstring's line at the margin).
  assert.equal(moved('def a():\n    x = 1\n# y = 2\n    return x\n\ndef b():\n    pass', 5, -1, 'python'),
    'def b(): /     pass /  / def a(): /     x = 1 / # y = 2 /     return x');
  assert.equal(moved('def q():\n    sql = """\nSELECT 1\n"""\n    return sql\n\ndef r():\n    pass', 6, -1, 'python'),
    'def r(): /     pass /  / def q(): /     sql = """ / SELECT 1 / """ /     return sql');
  assert.equal(moved('def a():\n    """doc\nstill\n    """\n    pass\nx = 1', 5, -1, 'python'), 'x = 1 / def a(): /     """doc / still /     """ /     pass');
  // A comment at the margin after a block stays out of it; inside a body the lines around it still move.
  assert.equal(statementEnd(L('def a():\n    x = 1\n# about b\ndef b(): pass'), 0, 'python'), 1);
  assert.equal(moved('def q():\n    sql = """\nSELECT 1\n"""\n    return sql', 4, -1, 'python'), 'def q(): /     return sql /     sql = """ / SELECT 1 / """');
});

test('Move Statement with several carets moves each statement once; a selection moves its statements as one', () => {
  const apply = (src, spans, dir, lang) => moveStatements(L(src), spans, dir, lang)?.lines.join(' / ') ?? null;
  // Two carets in one statement move it once; carets in two statements move both, keeping their order.
  assert.equal(apply('def a():\n    pass\nx = 1', [[0, 0], [1, 1]], 1, 'python'), 'x = 1 / def a(): /     pass');
  assert.equal(apply('a();\nb();\nc();\nd();', [[0, 0], [1, 1]], 1, 'javascript'), 'c(); / a(); / b(); / d();');
  assert.equal(apply('a();\nb();\nc();\nd();', [[2, 2], [3, 3]], -1, 'javascript'), 'a(); / c(); / d(); / b();');
  assert.equal(apply('a();\nb();', [[0, 0], [1, 1]], 1, 'javascript'), null, "one can't move: nothing does");
  // A selection from one statement to another: from the first's start to the last's end, as one.
  assert.equal(moved('a();\nif (x)\n{\n    y();\n}\nb();', 0, 1, 'csharp', 3), 'b(); / a(); / if (x) / { /     y(); / }');
  // Where each caret's line goes: with the statement it's in, or past the one moved over it.
  const r = moveStatements(L('a();\nb();\nc();'), [[0, 0]], 1, 'javascript');
  assert.deepEqual([0, 1, 2].map(r.map), [1, 0, 2]);
  const nested = moveStatements(L('a();\nfunction f() {\n  x();\n  y();\n}'), [[0, 0], [3, 3]], 1, 'javascript');
  assert.equal(nested, null, 'y() is last in its block');
  const two = moveStatements(L('a();\nfunction f() {\n  x();\n  y();\n}'), [[0, 0], [2, 2]], 1, 'javascript');
  assert.equal(two.lines.join(' / '), 'function f() { /   y(); /   x(); / } / a();');
  assert.deepEqual([0, 2].map(two.map), [4, 2], 'x() moved down in f, then f moved up over a()');
});

test('Rename: a Python parameter takes the keyword arguments of the calls to its function', () => {
  const apply = (src, line, word, lang, nth = 0) => {
    const lines = L(src);
    let col = -1;
    for (let k = 0; k <= nth; k++) col = lines[line].indexOf(word, col + 1);
    const r = renameTargets(lines, line, col, word, lang);
    if (r.reject) return `reject ${r.reject}`;
    const out = lines.map((text, i) => r.uses.filter((u) => u.line === i).sort((a, b) => b.col - a.col).reduce((s, u) => {
      const as = { object: `${word}: NEW`, import: `${word} as NEW`, export: `NEW as ${word}` }[u.as] ?? 'NEW';
      return s.slice(0, u.col) + as + s.slice(u.col + word.length);
    }, text));
    return out.join(' / ') + (r.left ? ` (left ${r.left})` : '');
  };
  // The review's R2 (a recursive call) and R3 (a caller after the def), a method called through self, and a call that
  // can't be told (counted, left).
  assert.equal(apply('def f(name, n):\n    return f(name=name, n=n - 1)', 0, 'name', 'python'), 'def f(NEW, n): /     return f(NEW=NEW, n=n - 1)');
  assert.equal(apply('def greet(name):\n    print(name)\n\ngreet(name="x")\nobj.greet(name=1)\nhandlers[0](name=2)\nother(name=3)', 0, 'name', 'python'),
    'def greet(NEW): /     print(NEW) /  / greet(NEW="x") / obj.greet(NEW=1) / handlers[0](name=2) / other(name=3) (left 1)');
  assert.equal(apply('class A:\n    def set(self, name):\n        self.v = name\n    def go(self):\n        self.set(name=1)', 1, 'name', 'python'),
    'class A: /     def set(self, NEW): /         self.v = NEW /     def go(self): /         self.set(NEW=1)');
  // A local that isn't a parameter leaves keyword arguments alone.
  assert.equal(apply('def f():\n    name = 1\n    return g(name=name)', 1, 'name', 'python'), 'def f(): /     NEW = 1 /     return g(name=NEW)');
  // f-strings: their holes are renamed (R9), not their format or !r.
  assert.equal(apply('def f(name):\n    return f"hi {name!r} {name:>{w}} {{name}}"', 0, 'name', 'python'), 'def f(NEW): /     return f"hi {NEW!r} {NEW:>{w}} {{name}}"');

  // JavaScript and TypeScript: a key stays, a shorthand keeps its key (R15, R16), import and export keep their names.
  assert.equal(apply('function f(name) {\n  const o = { name, other: name };\n  const p = { name: name };\n  return o;\n}', 0, 'name', 'javascript'),
    'function f(NEW) { /   const o = { name: NEW, other: NEW }; /   const p = { name: NEW }; /   return o; / }');
  assert.equal(apply('function f(user) {\n  const { name } = user;\n  return name;\n}', 1, 'name', 'javascript'), 'function f(user) { /   const { name: NEW } = user; /   return NEW; / }');
  assert.equal(apply('function f({ name = 1, b }) {\n  return name;\n}', 1, 'name', 'javascript'), 'function f({ name: NEW = 1, b }) { /   return NEW; / }');
  assert.equal(apply("import { name, other as name2 } from './m';\nexport { name };\nexport { name as alias };\nuse(name);", 0, 'name', 'typescript'),
    "import { name as NEW, other as name2 } from './m'; / export { NEW as name }; / export { NEW as alias }; / use(NEW);");
  assert.equal(apply('let name = 1;\nconst o = {\n  name,\n  x: name ? name : 2,\n  name() {},\n};\nif (x) { name = 2; }', 0, 'name', 'javascript'),
    'let NEW = 1; / const o = { /   name: NEW, /   x: NEW ? NEW : 2, /   name() {}, / }; / if (x) { NEW = 2; }');
  assert.equal(apply('let name = 1;\ntype T = { name: string; b: number };\nfunction g(o: { name?: string }) { return name; }', 0, 'name', 'typescript'),
    'let NEW = 1; / type T = { name: string; b: number }; / function g(o: { name?: string }) { return NEW; }');
  // JSX's {name} is an expression and its name= an attribute; a case's { } is a block.
  assert.equal(apply('function C({ name }) {\n  return <A name={name}>{name}</A>;\n}', 0, 'name', 'javascript'),
    'function C({ name: NEW }) { /   return <A name={NEW}>{NEW}</A>; / }');
  assert.equal(apply('let name = 1;\nswitch (x) {\n  case 1: { name = 2; break; }\n  default: { name }\n}', 0, 'name', 'javascript'),
    'let NEW = 1; / switch (x) { /   case 1: { NEW = 2; break; } /   default: { NEW } / }');

  // A class member renamed from its declaration takes this.name (R17, TS; R19, C#, from a bare use too).
  assert.equal(apply('class A {\n  name: string;\n  greet() { return this.name; }\n}', 1, 'name', 'typescript'), 'class A { /   NEW: string; /   greet() { return this.NEW; } / }');
  assert.equal(apply('class A {\n  int count;\n  void Set(int v) { this.count = v; }\n  int Get() => count;\n}', 1, 'count', 'csharp'),
    'class A { /   int NEW; /   void Set(int v) { this.NEW = v; } /   int Get() => NEW; / }');
  assert.equal(apply('class A {\n  int count;\n  int Get() => count;\n}', 2, 'count', 'csharp'), 'class A { /   int NEW; /   int Get() => NEW; / }');
  assert.equal(apply('class A {\n  constructor(private name: string) {}\n}\nlet name = 2;', 3, 'name', 'typescript'), 'class A { /   constructor(private name: string) {} / } / let NEW = 2;');

  // Named arguments: C#'s, Swift's and Dart's name:, Kotlin's name = (R20); starting on one is refused.
  assert.equal(apply('void F(int size) {\n  G(size: size);\n  H(a ? size : 0);\n}', 0, 'size', 'csharp'), 'void F(int NEW) { /   G(size: NEW); /   H(a ? NEW : 0); / }');
  assert.equal(apply('func f(size: Int) {\n  g(size: size)\n}', 0, 'size', 'swift'), 'func f(NEW: Int) { /   g(size: NEW) / }');
  assert.equal(apply('fun f(size: Int) {\n  g(size = size)\n}', 0, 'size', 'kotlin'), 'fun f(NEW: Int) { /   g(size = NEW) / }');
  assert.equal(apply('void F(int size) {\n  G(size: size);\n}', 1, 'size', 'csharp'), 'reject keyword');

  // One-line methods and an object's methods have their own scope (R26, R27).
  assert.equal(apply('class A {\n  set(value: number) { this.v = value; }\n  add(value: number) { this.v += value; }\n}', 1, 'value', 'typescript'),
    'class A { /   set(NEW: number) { this.v = NEW; } /   add(value: number) { this.v += value; } / }');
  assert.equal(apply('const o = {\n  set(value) { return value; },\n  add(value) { return value; },\n};', 1, 'value', 'javascript'),
    'const o = { /   set(NEW) { return NEW; }, /   add(value) { return value; }, / };');
  const shape = outline(L('class A {\n  set(value: number) { this.v = value; }\n}'), 'typescript');
  assert.deepEqual(shape[0].children.map((c) => `${c.name}@${c.line}-${c.end}`), ['set@1-1']);
});

test("Toggle Case: two carets in one word make one edit", () => {
  const r = (a, b, c, d) => ({ startLineNumber: a, startColumn: b, endLineNumber: c, endColumn: d });
  assert.deepEqual(mergeRanges([r(1, 1, 1, 7), r(1, 1, 1, 7)]), [r(1, 1, 1, 7)], 'the same word twice');
  assert.deepEqual(mergeRanges([r(2, 5, 2, 9), r(1, 3, 1, 8), r(1, 1, 1, 5)]), [r(1, 1, 1, 8), r(2, 5, 2, 9)], 'overlapping, in order');
  assert.deepEqual(mergeRanges([r(1, 1, 1, 4), r(1, 4, 1, 6)]), [r(1, 1, 1, 4), r(1, 4, 1, 6)], 'touching stay apart');
  assert.deepEqual(mergeRanges([r(1, 1, 3, 2), r(2, 1, 2, 4)]), [r(1, 1, 3, 2)], 'one inside another');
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

test("formats go one at a time: a Ctrl+S while a selection's is out saves as it is, and nothing of the selection is kept", () => {
  const d = {};
  assert.equal(askFormat(d, 7, false, null, 1000), 'send', 'Ctrl+Alt+L on the selected lines');
  assert.deepEqual(Object.keys(d.formatting).sort(), ['at', 'version'], 'only that one is out: its lines go with the request');
  assert.equal(askFormat(d, 7, true, null, 1001), 'save', 'Ctrl+S with Format on save meanwhile: saved as it is, no whole-file format');
  assert.equal(formatAnswered(d, 6), null, 'an answer for another version applies nowhere');
  assert.deepEqual(formatAnswered(d, 7), { again: [] }, 'answered: the file is free again');
  assert.equal(formatAnswered(d, 7), null, 'answered once');
  assert.equal(askFormat(d, 8, true, null, 2000), 'send', 'free again: Format on save goes');
  assert.deepEqual(formatAnswered(d, 8), { again: [] });
  askFormat(d, 9, false, null, 3000);
  assert.equal(askFormat(d, 9, false, null, 3000 + FORMAT_GIVES_UP), 'send', 'one never answered stops blocking after a while');
});

test('a Ctrl+Alt+L and a Ctrl+Alt+O pressed while a format is out each wait, one per kind, and go with the answer', () => {
  const d = {};
  const format = { kind: 'format', run: () => 'format' };
  const imports = { kind: 'imports', run: () => 'imports' };
  const format2 = { kind: 'format', run: () => 'format again' };
  assert.equal(askFormat(d, 3, false, format, 1000), 'send');
  assert.equal(askFormat(d, 3, false, format, 1001), null, 'Ctrl+Alt+L again meanwhile: waits');
  assert.equal(askFormat(d, 3, false, imports, 1002), null, 'then Ctrl+Alt+O: waits too, beside it');
  assert.equal(askFormat(d, 3, false, format2, 1003), null, 'Ctrl+Alt+L once more: still one format waiting, in its place');
  assert.equal(askFormat(d, 3, true, null, 1004), 'save', 'Ctrl+S meanwhile saves as it is and keeps the presses waiting');
  assert.equal(d.formatting.saves, 1, 'the page says so for the first save only');
  assert.equal(askFormat(d, 3, true, null, 1005), 'save');
  assert.equal(d.formatting.saves, 2);
  assert.equal(formatAnswered(d, 2), null, 'a late answer of another version: nothing goes');
  assert.deepEqual(formatAnswered(d, 3).again, [format2.run, imports.run], 'the answer hands both back, in the order first pressed');
  assert.equal(d.formatting, null, 'and the file is free for them');
  // The page runs them in turn: the first goes, the second waits for its answer.
  assert.equal(askFormat(d, 4, false, format2, 1006), 'send');
  assert.equal(askFormat(d, 4, false, imports, 1007), null);
  assert.deepEqual(formatAnswered(d, 4).again, [imports.run]);
  assert.equal(askFormat(d, 5, false, imports, 1008), 'send');
  assert.deepEqual(formatAnswered(d, 5), { again: [] }, 'nothing pressed meanwhile: nothing more');
});
