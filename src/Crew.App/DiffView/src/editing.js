// The code editor's editing, as a real IDE's: the keys (keymap.js: PyCharm's, VS Code's where free) and what comes with
// them. Lines (new line below / above without splitting, duplicate, move, move statement, join), cursors (next
// occurrence, all occurrences, above / below, double Ctrl), folding, Find Action, File Structure, Rename, linked HTML /
// JSX tags, a paste that lands at the caret's indent, Python's Enter and else:, and the file's own rules from
// .editorconfig (indent, line ends, trailing spaces, the final line end, the ruler). main.js calls setupEditing once,
// editFile for the open file's editor, beforeSave before a save, and takes editingColours into its theme.
import * as monaco from 'monaco-editor/editor';
import 'monaco-editor/features/linesOperations/register'; // duplicate, move, join, delete, new line above / below, sort
import 'monaco-editor/features/multicursor/register'; // Alt+J, all occurrences, cursors above / below
import 'monaco-editor/features/caretOperations/register'; // transpose letters (Find Action)
import 'monaco-editor/features/folding/register'; // Ctrl+- / Ctrl+=, the gutter's fold marks
import 'monaco-editor/features/indentation/register'; // indentation to spaces / tabs (Find Action)
import 'monaco-editor/features/linkedEditing/register'; // an HTML / JSX tag's partner changes with it
import 'monaco-editor/features/quickCommand/register'; // Find Action
import 'monaco-editor/features/quickOutline/register'; // File Structure
import 'monaco-editor/features/documentSymbols/register'; // the outline File Structure and sticky scroll read
import 'monaco-editor/features/stickyScroll/register'; // the def / class you're in, pinned at the top
import 'monaco-editor/features/gotoError/register'; // F8: the next problem
import 'monaco-editor/features/rename/register'; // Shift+F6
import { StandaloneServices } from 'monaco-editor/editor/standalone/browser/standaloneServices';
import { ILanguageConfigurationService } from 'monaco-editor/editor/common/languages/languageConfigurationRegistry';
import { ILanguageFeaturesService } from 'monaco-editor/editor/common/services/languageFeatures';
import { IKeybindingService } from 'monaco-editor/platform/keybinding/common/keybinding';
import { FREE, KEYMAP, SCOPES, bindings, dropped, keyOfEvent, normKey, toMonaco } from './keymap.js';
import * as ops from './textops.js';

/** main.js's: the open files (docs), the open file's editor (one()), filesShown(), send, askUsages(model, name). */
let ctx = null;

export function setupEditing(c) {
  ctx = c;
}

const docOf = (model) => {
  if (!model || !ctx) return null;
  for (const d of ctx.docs.values()) if (d.model === model) return d;
  return null;
};

// ---------------------------------------------------------------- the keys

const WHEN = { code: 'editorTextFocus', file: 'editorTextFocus && crewFile' };
const whenOf = (row) => [WHEN[row.scope], row.edit && '!editorReadonly', row.when].filter(Boolean).join(' && ');
const realKeys = (row) => row.keys.filter(([, , kind]) => kind !== 'gesture').map(([key]) => key);

{
  const rules = [];
  for (const row of KEYMAP) {
    if (row.by !== 'rule') continue;
    // The last one bound is the one menus and Find Action show: the row's first key (PyCharm's) goes last.
    for (const key of realKeys(row).reverse()) rules.push({ keybinding: toMonaco(key, monaco), command: row.cmd, when: whenOf(row) });
  }
  // Monaco's own keys that PyCharm gives to something else: taken off (the table says what each one does now).
  for (const [cmd, key] of dropped()) rules.push({ keybinding: toMonaco(key, monaco), command: '-' + cmd });
  monaco.editor.addKeybindingRules(rules);
}

// Crew's own commands, on every code editor (the open file, the diff's sides, a definition shown over the diff): Find
// Action lists them with their keys. Added once the editor is set up (the event comes while it's being made).
const ACTIONS = {
  'crew.moveStatementUp': (ed) => moveStatementBy(ed, -1),
  'crew.moveStatementDown': (ed) => moveStatementBy(ed, +1),
  'crew.toggleCase': toggleCaseAt,
  'crew.previousMethod': (ed) => methodBy(ed, -1),
  'crew.nextMethod': (ed) => methodBy(ed, +1),
  'crew.lastEdit': lastEdit,
  'crew.optimizeImports': optimizeImports,
};

monaco.editor.onDidCreateEditor((ed) => queueMicrotask(() => {
  if (typeof ed.addAction !== 'function') return; // an editor inside a widget (the usages list's preview)
  for (const row of KEYMAP) {
    if (row.by !== 'action') continue;
    ed.addAction({
      id: row.cmd,
      label: row.label,
      precondition: [row.scope === 'file' && 'crewFile', row.edit && '!editorReadonly'].filter(Boolean).join(' && ') || undefined,
      keybindingContext: 'editorTextFocus',
      keybindings: realKeys(row).reverse().map((key) => toMonaco(key, monaco)), // the first key last: the one shown
      run: (e) => ACTIONS[row.cmd](e),
    });
  }
}));

// Keys the page handles for Crew (Go to file, Close tab …), and PyCharm's double Ctrl: press Ctrl twice, hold it, and
// Up / Down add cursors. Before main.js's own key handler (this module loads first).
const HOST = new Map();
for (const row of KEYMAP) if (row.by === 'host') for (const key of realKeys(row)) HOST.set(normKey(key), row);

let ctrlTapAt = -1e9;
let ctrlAlone = false;
let ctrlTwice = false;

window.addEventListener('keydown', (e) => {
  if (e.key === 'Control') {
    if (!e.repeat) {
      ctrlTwice = e.timeStamp - ctrlTapAt < 400;
      ctrlAlone = true;
    }
    return;
  }
  ctrlAlone = false;
  if (ctrlTwice && e.ctrlKey && !e.shiftKey && !e.altKey && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) {
    const ed = monaco.editor.getEditors().find((x) => x.hasTextFocus());
    if (!ed) return;
    e.preventDefault();
    e.stopPropagation();
    ed.trigger('keyboard', e.key === 'ArrowUp' ? 'editor.action.insertCursorAbove' : 'editor.action.insertCursorBelow', null);
    return;
  }
  const row = ctx && HOST.get(keyOfEvent(e));
  if (!row) return;
  if (!SCOPES[row.scope].includes('diffOther') && !ctx.filesShown()) return; // a Files key, and Files isn't on screen
  e.preventDefault();
  e.stopPropagation();
  ctx.send({ type: 'key', key: row.cmd.slice('host:'.length) });
}, true);

window.addEventListener('keyup', (e) => {
  if (e.key !== 'Control') return;
  ctrlTapAt = ctrlAlone && !ctrlTwice ? e.timeStamp : -1e9;
  ctrlAlone = ctrlTwice = false;
}, true);

// ---------------------------------------------------------------- the open file's editor

/** The open file's editor: its options, paste, Python's else:, the edits Ctrl+Shift+Backspace goes back to, the ruler. */
export function editFile(ed) {
  ed.createContextKey('crewFile', true);
  ed.updateOptions({
    autoClosingDelete: 'always', // Backspace between an empty pair takes both
    autoIndentOnPaste: false, // ours, below: the block at the caret's indent
    bracketPairColorization: { enabled: true, independentColorPoolPerBracketType: false },
    guides: { indentation: true, highlightActiveIndentation: true, bracketPairs: 'active', bracketPairsHorizontal: false },
    matchBrackets: 'always',
    renderWhitespace: 'selection',
    linkedEditing: true,
    stickyScroll: { enabled: true, maxLineCount: 4, defaultModel: 'outlineModel' },
    showFoldingControls: 'mouseover',
  });
  ed.onDidPaste((e) => indentPaste(ed, e.range));
  ed.onKeyDown((e) => splitString(ed, e));
  ed.onDidChangeModelContent((e) => {
    noteEdit(ed, e);
    pythonElse(ed, e);
  });
  ed.onDidChangeModel(() => showRuler(ed));
  markTodos(ed);
}

/**
 * TODO and FIXME comments stand out, from the word to the comment's end, as in PyCharm. Only the lines on screen are
 * read, and what is a comment comes from the colouring, so a "todo" in a string or a name isn't one.
 */
function markTodos(ed) {
  const marks = ed.createDecorationsCollection();
  let timer = 0;
  const draw = () => {
    timer = 0;
    const model = ed.getModel();
    if (!model) return;
    const found = [];
    for (const r of ed.getVisibleRanges()) {
      for (let n = r.startLineNumber; n <= r.endLineNumber; n++) {
        const text = model.getLineContent(n);
        if (text.length > 5000 || !/todo|fixme/i.test(text)) continue;
        model.tokenization.tokenizeIfCheap(n);
        const tokens = model.tokenization.getLineTokens(n);
        for (let i = 0; i < tokens.getCount(); i++) {
          if (tokens.getStandardTokenType(i) !== 1) continue; // 1: a comment
          const from = tokens.getStartOffset(i);
          while (i + 1 < tokens.getCount() && tokens.getStandardTokenType(i + 1) === 1) i++;
          const comment = text.slice(from, tokens.getEndOffset(i)).replace(/\s*(?:\*\/|-->)?\s*$/, '');
          const at = ops.todoAt(comment);
          if (at >= 0) found.push({ range: new monaco.Range(n, from + at + 1, n, from + comment.length + 1), options: { description: 'crew-todo', inlineClassName: 'todo' } });
        }
      }
    }
    if (found.length || marks.length) marks.set(found);
  };
  const soon = () => { timer ||= requestAnimationFrame(draw); };
  let tokens = null;
  const watch = () => {
    tokens?.dispose();
    tokens = ed.getModel()?.onDidChangeTokens(soon) ?? null; // coloured later than shown (a long file, a language just loaded)
    soon();
  };
  ed.onDidChangeModel(watch);
  ed.onDidChangeModelContent(soon);
  ed.onDidScrollChange(soon);
  ed.onDidLayoutChange(soon);
  watch();
}

/** A paste of several lines at an indented caret: the block keeps its shape, its first line at the caret. */
function indentPaste(ed, range) {
  const model = ed.getModel();
  if (!model || ed.getSelections()?.length !== 1 || range.startLineNumber === range.endLineNumber) return;
  if (['plaintext', 'markdown'].includes(model.getLanguageId())) return;
  const before = model.getLineContent(range.startLineNumber).slice(0, range.startColumn - 1);
  const o = model.getOptions();
  const out = ops.pasteIndent(model.getValueInRange(range).split(/\r\n|\r|\n/), before,
    { tabSize: o.tabSize, indentSize: o.indentSize, insertSpaces: o.insertSpaces });
  if (!out) return;
  const line = range.startLineNumber + out.length - 1;
  const col = (out.length === 1 ? range.startColumn : 1) + out.at(-1).length;
  ed.executeEdits('crew-paste', [{ range, text: out.join(model.getEOL()) }], [new monaco.Selection(line, col, line, col)]);
}

/**
 * The indent of a line typed under `above` when that ends its block (Python's return, pass, raise, break, continue): a
 * level out from it. Null for any other line. Enter goes there (the onEnterRules below); main.js's typing on a blank
 * line asks here too, so it doesn't put the indent back.
 */
export function indentOutAfter(model, above) {
  if (model.getLanguageId() !== 'python' || !ops.PY_DEDENT_AFTER.test(above)) return null;
  const has = above.match(/^[ \t]*/)[0];
  const o = model.getOptions();
  const unit = o.insertSpaces ? ' '.repeat(o.indentSize || o.tabSize) : '\t';
  if (has.endsWith(unit)) return has.slice(0, -unit.length);
  return has.endsWith('\t') ? has.slice(0, -1) : has.replace(/ +$/, (s) => s.slice(0, Math.max(0, s.length - unit.length)));
}

/**
 * Enter inside a Python string: it closes there and opens again on the next line (ops.splitPythonString), as in
 * PyCharm, instead of a line break that breaks the code. One Ctrl+Z takes it back. Anywhere else Enter is Monaco's.
 */
export function splitString(ed, e) {
  const k = e.browserEvent;
  if (k.key !== 'Enter' || k.ctrlKey || k.shiftKey || k.altKey || k.metaKey || k.isComposing) return;
  const model = ed.getModel();
  const sel = ed.getSelections();
  if (model?.getLanguageId() !== 'python' || ed.getOption(monaco.editor.EditorOption.readOnly) || sel?.length !== 1 || !sel[0].isEmpty()) return;
  if (ed.getContribution('editor.contrib.suggestController')?.model?.state) return; // the list is open: Enter picks from it
  const line = sel[0].positionLineNumber;
  const to = ops.splitPythonString(model.getLinesContent(), line - 1, sel[0].positionColumn - 1);
  if (!to) return;
  e.preventDefault();
  e.stopPropagation();
  const put = (col, text) => ({ range: new monaco.Range(line, col + 1, line, col + 1), text, forceMoveMarkers: true });
  const edits = [put(to.at, to.before + model.getEOL() + to.after)];
  if (to.open !== null) edits.unshift(put(to.open, '('));
  if (to.close !== null) edits.push(put(to.close, ')'));
  ed.pushUndoStop();
  const at = new monaco.Selection(line + 1, to.after.length + 1, line + 1, to.after.length + 1);
  ed.executeEdits('crew-split-string', edits, [at]);
  ed.pushUndoStop();
  ed.revealPosition(at.getPosition());
}

/** else: / elif …: / except …: / finally: in Python: the colon typed, the line lines up with its if, try or loop. */
function pythonElse(ed, e) {
  const model = ed.getModel();
  if (!model || e.isUndoing || e.isRedoing || e.isFlush || e.changes.length !== 1 || e.changes[0].text !== ':') return;
  if (model.getLanguageId() !== 'python') return;
  const line = e.changes[0].range.startLineNumber;
  const text = model.getLineContent(line);
  if (!ops.PY_DECREASE.test(text)) return;
  const version = model.getVersionId();
  queueMicrotask(() => { // not while Monaco is still telling about the change
    if (model.isDisposed() || model.getVersionId() !== version) return;
    const to = ops.dedentFor(model.getLinesContent(), line - 1);
    const has = text.match(/^[ \t]*/)[0];
    if (to === null || to === has) return;
    ed.executeEdits('crew-dedent', [{ range: new monaco.Range(line, 1, line, has.length + 1), text: to }]);
  });
}

// Where the file was last edited (Ctrl+Shift+Backspace goes back through them): marks that move with the text.
const editSpots = new WeakMap(); // model → { ids: [decoration], at }

function noteEdit(ed, e) {
  const model = ed.getModel();
  const c = e.changes[0];
  if (!model || !c || e.isFlush) return;
  const segs = c.text.split(/\r\n|\r|\n/);
  const line = c.range.startLineNumber + segs.length - 1;
  const col = (segs.length === 1 ? c.range.startColumn : 1) + segs.at(-1).length;
  const s = editSpots.get(model) ?? { ids: [], at: 0 };
  const lastId = s.ids.at(-1);
  const same = lastId && model.getDecorationRange(lastId)?.startLineNumber === line;
  const mark = [{ range: new monaco.Range(line, col, line, col), options: { description: 'crew-edit', stickiness: monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges } }];
  if (same) s.ids[s.ids.length - 1] = model.deltaDecorations([lastId], mark)[0];
  else s.ids.push(model.deltaDecorations([], mark)[0]);
  if (s.ids.length > 50) model.deltaDecorations([s.ids.shift()], []);
  s.at = s.ids.length;
  editSpots.set(model, s);
}

function lastEdit(ed) {
  const model = ed.getModel();
  const s = model && editSpots.get(model);
  if (!s) return;
  const here = ed.getPosition()?.lineNumber;
  for (let i = s.at - 1; i >= 0; i--) {
    const r = model.getDecorationRange(s.ids[i]);
    if (!r || r.startLineNumber === here) continue;
    s.at = i;
    const p = r.getStartPosition();
    ed.setPosition(p);
    ed.revealPositionInCenterIfOutsideViewport(p);
    return;
  }
}

// ---------------------------------------------------------------- Crew's commands

/**
 * Move Statement: the whole statement (a def with its body, an if with its block) over its neighbour. Each caret's
 * statement moves (once, however many carets it holds); a selection over several lines moves its statements as one.
 * Every caret and selection moves with its text. Where statements can't be told apart (plain text, Markdown, SQL with no
 * ; or GO), lines move.
 */
function moveStatementBy(ed, dir) {
  const model = ed.getModel();
  const sels = ed.getSelections();
  if (!model || !sels?.length) return;
  const lang = model.getLanguageId();
  const lines = model.getLinesContent();
  if (['plaintext', 'markdown'].includes(lang) || !ops.statementsKnown(lines, lang)) {
    ed.trigger('keyboard', dir < 0 ? 'editor.action.moveLinesUpAction' : 'editor.action.moveLinesDownAction', null);
    return;
  }
  // A selection's lines: a last line it only reaches the start of isn't one of them.
  const lastOf = (s) => (s.endLineNumber > s.startLineNumber && s.endColumn === 1 ? s.endLineNumber - 1 : s.endLineNumber) - 1;
  const r = ops.moveStatements(lines, sels.map((s) => [s.startLineNumber - 1, lastOf(s)]), dir, lang);
  if (!r) return; // the edge of its block: it stays in it
  let a = 0;
  while (a < lines.length && lines[a] === r.lines[a]) a++;
  if (a === lines.length) return;
  let b = lines.length - 1;
  while (b > a && lines[b] === r.lines[b]) b--;
  const range = new monaco.Range(a + 1, 1, b + 1, model.getLineMaxColumn(b + 1));
  const moved = sels.map((s) => {
    const last = lastOf(s);
    // A position at the start of the line after the selection's last one stays just after it.
    const line = (l, c) => (l - 1 === last + 1 && c === 1 ? r.map(last) + 2 : r.map(l - 1) + 1);
    return new monaco.Selection(line(s.selectionStartLineNumber, s.selectionStartColumn), s.selectionStartColumn, line(s.positionLineNumber, s.positionColumn), s.positionColumn);
  });
  ed.pushUndoStop();
  ed.executeEdits('crew-move', [{ range, text: r.lines.slice(a, b + 1).join(model.getEOL()) }], moved);
  ed.pushUndoStop();
  ed.revealRangeInCenterIfOutsideViewport(moved[0]);
}

/**
 * Toggle Case: the selection, or the word at the caret, upper case (lower when it is already). Two carets in one word
 * (or a caret in a selected word) change it once.
 */
function toggleCaseAt(ed) {
  const model = ed.getModel();
  if (!model) return;
  const sels = ed.getSelections();
  const ranges = [];
  for (const s of sels) {
    if (!s.isEmpty()) { ranges.push(s); continue; }
    const w = model.getWordAtPosition(s.getPosition());
    if (w) ranges.push(new monaco.Range(s.startLineNumber, w.startColumn, s.startLineNumber, w.endColumn));
  }
  const edits = [];
  for (const range of ops.mergeRanges(ranges)) {
    const text = model.getValueInRange(range);
    if (ops.toggleCase(text) !== text) edits.push({ range, text: ops.toggleCase(text) });
  }
  if (!edits.length) return;
  ed.pushUndoStop();
  ed.executeEdits('crew-case', edits, sels);
  ed.pushUndoStop();
}

/** The structure, flat: definitions (or a Markdown file's headings) in order. */
function flatOutline(model) {
  const out = [];
  const walk = (items) => items.forEach((it) => { out.push(it); walk(it.children); });
  walk(ops.outline(model.getLinesContent(), model.getLanguageId()));
  return out;
}

/** Alt+Up / Alt+Down: the caret to the previous / next def, class or method (or Markdown heading). */
function methodBy(ed, dir) {
  const model = ed.getModel();
  const pos = ed.getPosition();
  if (!model || !pos) return;
  const cur = pos.lineNumber - 1;
  const all = flatOutline(model);
  const d = dir < 0 ? all.filter((x) => x.line < cur || (x.line === cur && pos.column - 1 > x.col)).at(-1) : all.find((x) => x.line > cur);
  if (!d) return;
  const p = { lineNumber: d.line + 1, column: d.col + 1 };
  ed.setPosition(p);
  ed.revealPositionInCenterIfOutsideViewport(p);
}

/** Ctrl+Alt+O: Crew sorts the imports and drops the unused ones (ruff, or isort), applied as Format's text is. */
function optimizeImports(ed) {
  const model = ed.getModel();
  const d = docOf(model);
  if (!d || d.readOnly) return;
  if (model.getLanguageId() !== 'python') {
    ctx.send({ type: 'toast', text: 'Optimize Imports works on Python files' });
    return;
  }
  const version = model.getAlternativeVersionId();
  // One format at a time: pressed while one is out, it goes when the answer comes (if this editor still shows the file).
  if (ops.askFormat(d, version, false, { kind: 'imports', run: () => { if (ed.getModel() === model) optimizeImports(ed); } }) !== 'send') return;
  ctx.send({ type: 'docImports', path: d.path, text: model.getValue(), version });
}

// ---------------------------------------------------------------- Format on the selected lines only

/** The lines Format works on: the selection's (0-based, inclusive), or null for the whole file. */
export function formatScope(ed) {
  const sels = ed?.getSelections() ?? [];
  if (sels.length !== 1 || sels[0].isEmpty()) return null;
  const s = sels[0];
  const last = s.endColumn === 1 && s.endLineNumber > s.startLineNumber ? s.endLineNumber - 1 : s.endLineNumber;
  return [s.startLineNumber - 1, last - 1];
}

/** The formatted text with only the changes that touch these lines made (null when they have none). */
export function onlyLines(model, text, [first, last]) {
  const was = model.getLinesContent();
  const now = text.split(/\r\n|\r|\n/);
  const hunks = ops.hunksIn(ops.lineDiff(was, now), first, last);
  return hunks.length ? ops.applyHunks(was, now, hunks).join(model.getEOL()) : null;
}

// ---------------------------------------------------------------- the file's own rules (.editorconfig)

/** Crew's reading of the file's .editorconfig ({ indentStyle, indentSize, tabWidth, endOfLine, … } or null). */
export function setRules(path, rules) {
  const d = ctx?.docs.get(path);
  if (!d) return;
  d.rules = rules ?? null;
  const r = d.rules;
  const model = d.model;
  if (!r || !model) return;
  const o = {};
  if (r.indentStyle === 'space' || r.indentStyle === 'tab') o.insertSpaces = r.indentStyle === 'space';
  if (r.tabWidth > 0) o.tabSize = r.tabWidth;
  if (r.indentSize > 0) o.indentSize = r.indentSize;
  if (Object.keys(o).length) model.updateOptions(o); // over what Monaco found in the text
  // A file with no line yet takes the line ends asked for; one with lines keeps its own.
  if (model.getValueLength() === 0 && (r.endOfLine === 'lf' || r.endOfLine === 'crlf')) {
    model.setEOL(r.endOfLine === 'crlf' ? monaco.editor.EndOfLineSequence.CRLF : monaco.editor.EndOfLineSequence.LF);
  }
  const one = ctx.one();
  if (one?.getModel() === model) showRuler(one);
}

/** max_line_length: a line down the code at that column. */
function showRuler(ed) {
  const max = docOf(ed.getModel())?.rules?.maxLineLength;
  ed.updateOptions({ rulers: max > 0 ? [max] : [] });
}

/**
 * Before a save: trailing spaces off and the last line ended, when .editorconfig asks (and only then). The lines the
 * cursors are on keep theirs (what's being typed), and the cursors stay where they are.
 */
export function beforeSave(d) {
  const r = d?.rules;
  const model = d?.model;
  if (!model || !r || (!r.trimTrailingWhitespace && !r.insertFinalNewline)) return;
  const one = ctx.one();
  const shown = one?.getModel() === model;
  const sels = shown ? one.getSelections() : [];
  const lines = model.getLinesContent();
  const { trim, finalNewline } = ops.saveChanges(lines, r, new Set(sels.map((s) => s.positionLineNumber - 1)));
  const edits = trim.map(({ line, from }) => ({ range: new monaco.Range(line + 1, from + 1, line + 1, lines[line].length + 1), text: '' }));
  if (finalNewline) {
    const n = lines.length;
    const end = lines[n - 1].length + 1;
    edits.push({ range: new monaco.Range(n, end, n, end), text: model.getEOL() });
  }
  if (!edits.length) return;
  if (shown) one.executeEdits('crew-save', edits, sels);
  else model.pushEditOperations([], edits, () => null);
}

// ---------------------------------------------------------------- languages

const languageConfig = StandaloneServices.get(ILanguageConfigurationService);

// Python's Enter: a level in after a block's header, a level out after return / pass / raise / break / continue; regions
// fold as PyCharm writes them (# region …). Over Monaco's own (a higher priority than setLanguageConfiguration's).
languageConfig.register('python', {
  onEnterRules: [
    { beforeText: ops.PY_INDENT_AFTER, action: { indentAction: monaco.languages.IndentAction.Indent } },
    { beforeText: ops.PY_DEDENT_AFTER, action: { indentAction: monaco.languages.IndentAction.Outdent } },
  ],
  folding: { offSide: true, markers: { start: /^\s*#\s*region\b/, end: /^\s*#\s*endregion\b/ } },
}, 101);

// JSON's quotes close and wrap a selection as its brackets do.
const JSON_PAIRS = [{ open: '{', close: '}' }, { open: '[', close: ']' }, { open: '"', close: '"' }];
languageConfig.register('json', { autoClosingPairs: JSON_PAIRS.map((p) => ({ ...p, notIn: ['string'] })), surroundingPairs: JSON_PAIRS }, 101);

// A tag's name and its partner's change together (HTML, XML, JSX / TSX).
monaco.languages.registerLinkedEditingRangeProvider(['html', 'xml', 'javascript', 'typescript'], {
  provideLinkedEditingRanges(model, position) {
    const p = ops.tagPair(model.getValue(), model.getOffsetAt(position));
    if (!p) return null;
    const range = ([a, b]) => monaco.Range.fromPositions(model.getPositionAt(a), model.getPositionAt(b));
    return { ranges: [range(p.open), range(p.close)], wordPattern: /[A-Za-z][\w:.-]*/ };
  },
});

// The file's structure (File Structure, sticky scroll, Alt+Up / Alt+Down) from its definitions, for a language that
// has nothing better (none here has a language service).
const features = StandaloneServices.get(ILanguageFeaturesService);
monaco.languages.registerDocumentSymbolProvider('*', {
  displayName: 'Crew',
  provideDocumentSymbols(model) {
    if (features.documentSymbolProvider.all(model).length > 1 || model.getLineCount() > 50000) return [];
    const lang = model.getLanguageId();
    if (lang === 'plaintext') return [];
    const SK = monaco.languages.SymbolKind;
    const symbol = (it, inClass) => ({
      name: it.name,
      detail: '',
      tags: [],
      kind: it.kind === 'class' ? SK.Class : it.kind === 'heading' ? SK.String : inClass ? SK.Method : SK.Function,
      range: new monaco.Range(it.line + 1, 1, it.end + 1, model.getLineMaxColumn(it.end + 1)),
      selectionRange: new monaco.Range(it.line + 1, it.col + 1, it.line + 1, it.col + 1 + it.name.length),
      children: it.children.map((c) => symbol(c, it.kind === 'class')),
    });
    return ops.outline(model.getLinesContent(), lang).map((it) => symbol(it, false));
  },
});

// Rename (Shift+F6): a function's own name (a parameter, a local) in the nearest function that owns it; anything else
// in the whole file, by name, never inside strings or comments (an f-string's holes are code), never an attribute
// (obj.name), an object's key, a class member or a named argument (f(name=…), G(name: …)) unless the rename starts on
// an attribute, a key or a member's declaration. A Python parameter takes the keyword arguments of the calls to its
// function; a shorthand { name } keeps its key ({ name: renamed }). A name other files use too is left alone: renaming
// it here only would break them (Crew asks the folder, as Find Usages does).
const NAME = /^[\p{L}_$][\p{L}\p{N}_$]*$/u;

function renamePlan(model, position) {
  const lang = model.getLanguageId();
  if (lang === 'plaintext' || lang === 'markdown') return { reject: 'Rename works in code' };
  const w = model.getWordAtPosition(position);
  if (!w || !NAME.test(w.word)) return { reject: 'Put the cursor on a name' };
  const range = new monaco.Range(position.lineNumber, w.startColumn, position.lineNumber, w.endColumn);
  const tokens = monaco.editor.tokenize(model.getValue(), lang);
  const inCode = (line, col) => {
    let type = '';
    for (const t of tokens[line] ?? []) { if (t.offset > col) break; type = t.type; }
    return !/string|comment/.test(type);
  };
  if (!inCode(position.lineNumber - 1, w.startColumn - 1)) return { reject: 'Not a name in the code', word: w.word, range };
  const plan = ops.renameTargets(model.getLinesContent(), position.lineNumber - 1, w.startColumn - 1, w.word, lang);
  if (plan.reject) {
    const what = lang === 'python' ? 'A keyword argument' : 'A named argument';
    return { reject: `${what}: rename the parameter in its function`, word: w.word, range };
  }
  // Each place, and its new text for a name: a shorthand keeps its key ({ name: new }, import { name as new }).
  const SHORTHAND = { object: (n) => `${w.word}: ${n}`, import: (n) => `${w.word} as ${n}`, export: (n) => `${n} as ${w.word}` };
  const edits = plan.uses
    .filter((u) => inCode(u.line, u.col))
    .map((u) => ({ range: new monaco.Range(u.line + 1, u.col + 1, u.line + 1, u.col + 1 + w.word.length), text: SHORTHAND[u.as] ?? ((n) => n) }));
  return { word: w.word, range, scope: plan.scope, edits, left: plan.left };
}

monaco.languages.registerRenameProvider('*', {
  async resolveRenameLocation(model, position) {
    const plan = renamePlan(model, position);
    const at = plan.range ?? new monaco.Range(position.lineNumber, position.column, position.lineNumber, position.column);
    if (plan.reject) return { range: at, text: plan.word ?? '', rejectReason: plan.reject };
    if (!plan.scope && ctx?.askUsages && docOf(model)) {
      const found = await ctx.askUsages(model, plan.word);
      const others = new Set((found?.files ?? []).map((f) => f.path).filter((p) => p !== found.from));
      if (others.size) {
        return { range: at, text: plan.word, rejectReason: `${plan.word} is used in ${others.size} other file${others.size === 1 ? '' : 's'}: Crew renames within one file` };
      }
    }
    return { range: at, text: plan.word };
  },
  provideRenameEdits(model, position, newName) {
    const plan = renamePlan(model, position);
    if (plan.reject) return { edits: [], rejectReason: plan.reject };
    if (!NAME.test(newName)) return { edits: [], rejectReason: `${newName} isn't a name` };
    if (plan.left) { // keyword arguments in calls it can't tell are to this function (handlers[0](name=…))
      ctx?.send({ type: 'toast', text: `Left ${plan.word}= in ${plan.left} call${plan.left === 1 ? '' : 's'} Crew can't match to the function` });
    }
    return { edits: plan.edits.map((e) => ({ resource: model.uri, versionId: model.getVersionId(), textEdit: { range: e.range, text: e.text(newName) } })) };
  },
});

// ---------------------------------------------------------------- the theme's colours for all this

/** Indent guides, bracket pairs, whitespace, the ruler, sticky scroll, folds, Find Action's keys: from the theme. */
export function editingColours(t) {
  const s = t.syntax ?? {};
  const soft = (c, alpha) => (/^#[0-9a-f]{6}$/i.test(c ?? '') ? c + alpha : t.text2);
  const pair = [s.keyword, s.function, s.constant];
  const colours = {
    'editorIndentGuide.background1': t.border,
    'editorIndentGuide.activeBackground1': t.text3,
    'editorBracketHighlight.unexpectedBracket.foreground': t.critical,
    'editorBracketMatch.background': t.accent + '30',
    'editorBracketMatch.border': t.accent + '80',
    'editorWhitespace.foreground': t.text3 + '99',
    'editorRuler.foreground': t.border,
    'editorStickyScroll.background': t.card,
    'editorStickyScrollHover.background': t.card2,
    'editorStickyScroll.border': t.border,
    'editorStickyScroll.shadow': '#00000040',
    'editor.foldBackground': t.accent + '14',
    'editor.foldPlaceholderForeground': t.text3,
    'editorGutter.foldingControlForeground': t.text2,
    'editor.linkedEditingBackground': t.accent + '1F',
    'editor.rangeHighlightBackground': t.accent + '14', // File Structure's item under the cursor in the list
    'editorOverviewRuler.rangeHighlightForeground': t.accent + '99',
    'keybindingLabel.background': t.page,
    'keybindingLabel.foreground': t.text2,
    'keybindingLabel.border': t.border,
    'keybindingLabel.bottomBorder': t.border,
    'list.highlightForeground': t.accentText,
    'list.focusHighlightForeground': t.accentText,
    'quickInputTitle.background': t.card2,
    'pickerGroup.border': t.border,
    'descriptionForeground': t.text2,
    'editorMarkerNavigation.background': t.card2,
    'inputValidation.infoBackground': t.card2,
    'inputValidation.infoBorder': t.accent,
    'inputValidation.errorBackground': t.card2,
    'inputValidation.errorBorder': t.critical,
  };
  for (let i = 1; i <= 6; i++) {
    colours[`editorBracketHighlight.foreground${i}`] = soft(pair[(i - 1) % 3], 'CC'); // the code's own colours, softer
    colours[`editorBracketPairGuide.activeBackground${i}`] = soft(pair[(i - 1) % 3], '66');
  }
  return colours;
}

// ---------------------------------------------------------------- a check of the table against Monaco

/**
 * Every key of the table that Monaco binds, pressed in the focused editor as it is now: the ones that wouldn't run
 * their command ({ key, want, got }). Empty when the table and Monaco agree. For tests and the console
 * (window.crewKeymap.check()).
 */
function check() {
  const ed = monaco.editor.getEditors().find((x) => x.hasTextFocus());
  if (!ed) return [{ error: 'no code editor has focus' }];
  const place = ed === ctx?.one() ? 'file' : 'diffCode';
  const readOnly = ed.getOption(monaco.editor.EditorOption.readOnly);
  const keys = StandaloneServices.get(IKeybindingService);
  const out = [];
  for (const b of bindings()) {
    if (b.gesture || !['rule', 'default', 'action'].includes(b.row.by) || !SCOPES[b.scope].includes(place) || (b.row.edit && readOnly)) continue;
    const n = toMonaco(b.key, monaco); // the key as pressed: what Monaco would run for it here, nothing run
    const press = { ctrlKey: !!(n & monaco.KeyMod.CtrlCmd), shiftKey: !!(n & monaco.KeyMod.Shift), altKey: !!(n & monaco.KeyMod.Alt), metaKey: false, keyCode: n & 0xff };
    const got = keys.softDispatch(press, document.activeElement)?.commandId ?? null;
    if (got !== b.cmd && !got?.endsWith(':' + b.cmd)) out.push({ key: b.key, want: b.cmd, got });
  }
  for (const [key] of FREE) { // keys Crew's own panes have: nothing in the code takes them
    const n = toMonaco(key, monaco);
    const press = { ctrlKey: !!(n & monaco.KeyMod.CtrlCmd), shiftKey: !!(n & monaco.KeyMod.Shift), altKey: !!(n & monaco.KeyMod.Alt), metaKey: false, keyCode: n & 0xff };
    const got = keys.softDispatch(press, document.activeElement)?.commandId ?? null;
    if (got) out.push({ key, want: null, got });
  }
  return out;
}

window.crewKeymap = { table: KEYMAP, check };
