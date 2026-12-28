// The Diff tab's line view: Monaco's side-by-side diff editor, with the review threads under their lines.
// Crew (DiffPage + MonacoDiffView) sends the file, the threads, the theme and the toolbar's commands as web messages;
// this page answers with the change position, replies, resolves, @ lookups and the keys Crew handles (next file,
// text size). Comment text from GitHub is always set as text, never as HTML.
import * as monaco from 'monaco-editor/editor';
import 'monaco-editor/features/codeEditor/register';
import 'monaco-editor/features/diffEditor/register';
import 'monaco-editor/features/codicon/register';
import 'monaco-editor/features/tokenization/register';
import 'monaco-editor/features/find/register';
import 'monaco-editor/features/clipboard/register';
import 'monaco-editor/features/contextmenu/register';
import 'monaco-editor/features/wordOperations/register';
import 'monaco-editor/features/lineSelection/register';
import 'monaco-editor/features/bracketMatching/register';
import 'monaco-editor/features/wordHighlighter/register';
import 'monaco-editor/features/gotoLine/register'; // Ctrl+G: go to a line
import 'monaco-editor/editor/contrib/suggest/browser/suggestController'; // Ctrl+Space: the suggestions list
import 'monaco-editor/features/smartSelect/register';
import 'monaco-editor/features/cursorUndo/register';
import 'monaco-editor/features/readOnlyMessage/register';
import 'monaco-editor/features/comment/register'; // Ctrl+/ comments lines out and back in, Shift+Alt+A a block
import 'monaco-editor/features/gotoSymbol/register'; // Ctrl+click: go to a definition
import 'monaco-editor/features/referenceSearch/register'; // Ctrl+click on a definition: the list of its usages
import 'monaco-editor/features/hover/register'; // Ctrl+hover: the definition's first lines
import 'monaco-editor/languages/definitions/register.all';
import * as Suggest from './suggest.js'; // the code editor's suggestions: matching, order, a file's names, members
import { hasService, serviceSuggestions, warmService } from './services.js'; // Monaco's TS, CSS, HTML, JSON services
// The standard editing keys and behaviours (PyCharm's keymap, VS Code's where free): see editing.js and keymap.js.
import { setupEditing, editFile, beforeSave, setRules, formatScope, onlyLines, editingColours, indentOutAfter } from './editing.js';
import { mayWrite, base64, writeSent, writeAnswered, followRename } from './viewerbridge.js'; // which file a viewer frame may write; bytes for Crew
import { askFormat, formatAnswered } from './textops.js'; // Format: one at a time per file
import { panEditor } from './pan.js'; // the middle button drags the code, as the designer's canvas

self.MonacoEnvironment = {
  getWorker: () => new Worker(new URL('./editor.worker.js', import.meta.url), { type: 'module' }),
};

// JSON has no colouring among Monaco's basic languages (it comes with the JSON language service, left out here).
monaco.languages.register({ id: 'json', extensions: ['.json', '.jsonc', '.json5', '.har', '.webmanifest'], filenames: ['.babelrc', '.eslintrc'] });
monaco.languages.setMonarchTokensProvider('json', {
  tokenizer: {
    root: [
      [/"(?:[^"\\]|\\.)*"(?=\s*:)/, 'type'],
      [/"(?:[^"\\]|\\.)*"/, 'string'],
      [/-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?/, 'number'],
      [/\b(?:true|false|null)\b/, 'keyword'],
      [/\/\/.*$/, 'comment'],
      [/\/\*/, 'comment', '@comment'],
    ],
    comment: [[/\*\//, 'comment', '@pop'], [/./, 'comment']],
  },
});

// Ctrl+/ needs a language's comment marks. Monaco's own Dockerfile and Julia come without them, and the JSON above has
// no configuration at all (Crew's .json are often JSONC: tsconfig, VS Code's settings).
monaco.languages.setLanguageConfiguration('json', { comments: { lineComment: '//', blockComment: ['/*', '*/'] }, brackets: [['{', '}'], ['[', ']']] });
monaco.languages.setLanguageConfiguration('dockerfile', { comments: { lineComment: '#' } });
monaco.languages.setLanguageConfiguration('julia', { comments: { lineComment: '#', blockComment: ['#=', '=#'] } });

// Python coloured as PyCharm does. Monaco's own Python colouring knows only keywords, strings, numbers and comments at
// a line's start (and counts built-ins as keywords): here def/class names, self, built-ins, keyword arguments,
// docstrings, __dunder__ names, decorators, f-string braces and comments after code get their own colours.
const PY_KEYWORDS = ['False', 'None', 'True', 'and', 'as', 'assert', 'async', 'await', 'break', 'class', 'continue', 'def',
  'del', 'elif', 'else', 'except', 'finally', 'for', 'from', 'global', 'if', 'import', 'in', 'is', 'lambda', 'nonlocal',
  'not', 'or', 'pass', 'raise', 'return', 'try', 'while', 'with', 'yield'];
const PY_BUILTINS = ['abs', 'aiter', 'all', 'anext', 'any', 'ascii', 'bin', 'bool', 'breakpoint', 'bytearray', 'bytes',
  'callable', 'chr', 'classmethod', 'compile', 'complex', 'delattr', 'dict', 'dir', 'divmod', 'enumerate', 'eval', 'exec',
  'filter', 'float', 'format', 'frozenset', 'getattr', 'globals', 'hasattr', 'hash', 'help', 'hex', 'id', 'input', 'int',
  'isinstance', 'issubclass', 'iter', 'len', 'list', 'locals', 'map', 'max', 'memoryview', 'min', 'next', 'object', 'oct',
  'open', 'ord', 'pow', 'print', 'property', 'range', 'repr', 'reversed', 'round', 'set', 'setattr', 'slice', 'sorted',
  'staticmethod', 'str', 'sum', 'super', 'tuple', 'type', 'vars', 'zip', 'Exception', 'BaseException', 'ValueError',
  'TypeError', 'KeyError', 'IndexError', 'RuntimeError', 'AttributeError', 'NotImplementedError', 'StopIteration',
  'OSError', 'NotImplemented', 'Ellipsis'];
const pyCode = [
  [/#.*$/, 'comment'],
  [/^(\s*)(@)([A-Za-z_][\w.]*)/, ['white', 'annotation', 'annotation']],
  [/\b(def|class)(\s+)([A-Za-z_]\w*)/, ['keyword', 'white', 'function.def']],
  [/(?:[rR]?[fF]|[fF][rR])("""|'''|"|')/, { token: 'string', next: '@fstr.$1' }],
  [/(?:[rRbBuU]|[rR][bB]|[bB][rR])?("""|'''|"|')/, { token: 'string', next: '@str.$1' }],
  [/\b0[xX][0-9a-fA-F_]+\b|\b0[bB][01_]+\b|\b0[oO][0-7_]+\b/, 'number'],
  [/\b\d[\d_]*(?:\.[\d_]*)?(?:[eE][+-]?\d+)?[jJ]?\b|\.\d[\d_]*(?:[eE][+-]?\d+)?[jJ]?\b/, 'number'],
  [/\b(?:self|cls)\b/, 'variable.predefined'],
  [/__\w+__/, 'identifier.dunder'],
  [/[A-Za-z_]\w*/, { cases: { '@keywords': 'keyword', '@builtins': 'predefined', '@default': 'identifier' } }],
  [/[{}[\]]/, '@brackets'],
  [/[,:;.]/, 'delimiter'],
  [/[-+*/%&|^~<>!=@]+/, 'operator'],
  [/\s+/, 'white'],
];
// A string body: $S2 is its quote. A one-line string still open at the line's end closes there.
const pyString = (token, braces) => [
  ...(braces ? [[/\{\{|\}\}/, token], [/\{/, { token: 'string.escape', next: '@fexpr' }]] : []),
  [braces ? /[^'"\\{}]+$/ : /[^'"\\]+$/, { cases: { '$S2=="': { token, next: '@pop' }, "$S2=='": { token, next: '@pop' }, '@default': token } }],
  [braces ? /[^'"\\{}]+/ : /[^'"\\]+/, token],
  [/\\./, token === 'string.doc' ? token : 'string.escape'],
  [/\\$/, token],
  [/"""|'''|"|'/, { cases: { '$#==$S2': { token, next: '@pop' }, '@default': token } }],
];
monaco.languages.setMonarchTokensProvider('python', {
  defaultToken: '',
  tokenPostfix: '.python',
  keywords: PY_KEYWORDS,
  builtins: PY_BUILTINS,
  brackets: [
    { open: '{', close: '}', token: 'delimiter.curly' },
    { open: '[', close: ']', token: 'delimiter.bracket' },
    { open: '(', close: ')', token: 'delimiter.parenthesis' },
  ],
  tokenizer: {
    root: [
      // A string alone at a line's start is a docstring (in PyCharm's colour, not a string's).
      [/^(\s*)([rRuU]?)("""|''')/, ['white', 'string.doc', { token: 'string.doc', next: '@doc.$3' }]],
      [/\(/, 'delimiter.parenthesis', '@call'],
      [/\)/, 'delimiter.parenthesis'],
      ...pyCode,
    ],
    // Inside ( ): name= is a keyword argument.
    call: [
      [/\(/, 'delimiter.parenthesis', '@call'],
      [/\)/, 'delimiter.parenthesis', '@pop'],
      [/[A-Za-z_]\w*(?==(?!=))/, { cases: { '@keywords': 'keyword', '@default': 'identifier.kwarg' } }],
      ...pyCode,
    ],
    doc: pyString('string.doc', false),
    str: pyString('string', false),
    fstr: pyString('string', true),
    fexpr: [
      [/\}/, { token: 'string.escape', next: '@pop' }],
      [/![rsa](?=[:}])/, 'string'],
      ...pyCode,
    ],
  },
});

const host = window.chrome?.webview;
const send = (m) => host?.postMessage(m);

const $ = (id) => document.getElementById(id);
const PAD = 16; // a thread zone's padding above and below its card (see .zone in diff.css)

let fontSize = 13;
let changeAt = -1;
let firstJump = false;
let themeData = null;

/** Where the line between the two sides was left (the left side's share), for every diff. */
function keptSplit() {
  const r = Number(localStorage.getItem('split'));
  return r >= 0.05 && r <= 0.95 ? r : 0.5;
}

// The code font: JetBrains Mono, IntelliJ's, when it's installed (as itself or a Nerd Font build), else Cascadia Mono.
const CODE_FONT = "'JetBrains Mono', 'JetBrainsMono Nerd Font Mono', 'JetBrainsMono NFM', 'Cascadia Mono', Consolas, monospace";

const diff = monaco.editor.createDiffEditor($('editor'), {
  readOnly: true,
  originalEditable: false,
  automaticLayout: true,
  renderSideBySide: true,
  useInlineViewWhenSpaceIsLimited: false,
  enableSplitViewResizing: true, // drag the line between the two sides; a double-click evens them
  splitViewDefaultRatio: keptSplit(),
  ignoreTrimWhitespace: false,
  renderIndicators: false,
  renderMarginRevertIcon: false,
  renderGutterMenu: false,
  renderOverviewRuler: true,
  diffAlgorithm: 'advanced',
  maxComputationTime: 10000,
  maxFileSize: 100,
  hideUnchangedRegions: { enabled: true, contextLineCount: 3, minimumLineCount: 3, revealLineCount: 20 },
  wordWrap: 'off', // long lines scroll sideways; the toolbar's Wrap lines wraps them (setDiffWrap)
  diffWordWrap: 'inherit',
  minimap: { enabled: false },
  scrollBeyondLastLine: false,
  glyphMargin: true,
  folding: false,
  lineNumbersMinChars: 4,
  lineDecorationsWidth: 6,
  fontFamily: CODE_FONT, disableLayerHinting: true,
  fontSize,
  renderLineHighlight: 'none',
  occurrencesHighlight: 'off',
  selectionHighlight: false, // ours lights up both sides (see highlightOccurrences)
  stickyScroll: { enabled: false },
  scrollbar: { verticalScrollbarSize: 12, horizontalScrollbarSize: 12, useShadows: false, alwaysConsumeMouseWheel: false },
  fixedOverflowWidgets: true,
  domReadOnly: true,
  readOnlyMessage: { value: 'This is a diff: edit the file in your editor.' },
});
panEditor($('editor'), diff.getModifiedEditor());
/** Every option change goes through here: Monaco evens the sides again on one that doesn't say where they split. */
const setOptions = (o) => diff.updateOptions({ splitViewDefaultRatio: keptSplit(), ...o });

/** Long lines wrap (the toolbar's Wrap lines), or scroll sideways (the default: a diff reads line against line). */
let diffWrap = false;
function setDiffWrap(on) {
  if (!!on === diffWrap) return;
  diffWrap = !!on;
  keepLine();
  setOptions({ wordWrap: diffWrap ? 'on' : 'off' });
}

/** Before a change that moves every line (wrapping, the text size): the line you're on stays where it is (see below). */
let keepLine = () => {};
const sides = () => [diff.getOriginalEditor(), diff.getModifiedEditor()];

// ---------------------------------------------------------------- the file

/** Monaco's language for a path: by file name first (Dockerfile), then extension. */
function languageOf(path) {
  const name = path.slice(path.lastIndexOf('/') + 1).toLowerCase();
  const dot = name.lastIndexOf('.');
  const ext = dot >= 0 ? name.slice(dot) : '';
  // Installed language packs first: by name, then name prefix (.env.local), then extension.
  const packed = packs.names.get(name) ?? packs.prefixes.find(([p]) => name.startsWith(p))?.[1] ?? (ext ? packs.exts.get(ext) : undefined);
  if (packed) return packed;
  const langs = monaco.languages.getLanguages();
  for (const l of langs) if (l.filenames?.some((f) => f.toLowerCase() === name)) return l.id;
  if (ext) for (const l of langs) if (l.extensions?.some((e) => e.toLowerCase() === ext)) return l.id;
  return 'plaintext';
}

function showFile(m) {
  clearZones();
  closePeek();
  forgetDefinitions();
  for (const c of occurrences.values()) c.clear();
  currentPath = m.path;
  pendingReveal = null;
  const lang = languageOf(m.path);
  showPane('diff');
  const was = diff.getModel();
  const original = monaco.editor.createModel(m.old ?? '', lang);
  const modified = monaco.editor.createModel(m.new ?? '', lang);
  firstJump = true;
  changeAt = -1;
  if (m.wrap !== undefined) setDiffWrap(m.wrap);
  diff.setModel({ original, modified });
  was?.original.dispose();
  was?.modified.dispose();
  setWhole(m.whole);
  if (m.fontSize) setFont(m.fontSize);
  $('left').textContent = m.left ?? '';
  $('right').textContent = m.right ?? '';
  pendingThreads = m.threads ?? [];
  setThreads(pendingThreads);
  setConflict(m.conflict ?? null);
}

/** What fills the page: the diff (with its sides' names), one open file's code, or a viewer. */
function showPane(which) {
  if (which !== 'diff' && review) setReview(null); // a file of Files in front: no hunks to drop (the diff comes back with its own)
  $('sides').style.display = $('editor').style.display = which === 'diff' ? '' : 'none';
  $('one').style.display = which === 'one' ? '' : 'none';
  $('frames').style.display = which === 'frame' ? '' : 'none';
}

const filesShown = () => $('one').style.display !== 'none' || $('frames').style.display !== 'none';

// ---------------------------------------------------------------- the Git tab's Files: open files, viewers, languages

/**
 * The open files by path: the text being edited (a model; null for a file only a viewer shows), where it was scrolled,
 * the version last saved, and its viewer (a Marketplace file handler) with the file's address for it.
 */
const docs = new Map();
let docOn = null;
let one = null;
let wrap = true;
/** The scroll timing's drag step (set at the end of the page), for the file editor made later. */
let scrollTimed = null;
setupEditing({ docs, one: () => one, filesShown, send, askUsages: (model, name) => askCrew(model, { type: 'usages', name, owner: '' }) });

function oneEditor() {
  if (one) return one;
  one = monaco.editor.create($('one'), {
    automaticLayout: true,
    wordWrap: wrap ? 'on' : 'off',
    minimap: { enabled: false },
    scrollBeyondLastLine: false,
    glyphMargin: true, // bookmarks (F11)
    // A language's indentationRules too (pseudocode's THEN … END, Ruby's): the standalone default, advanced, skips them.
    autoIndent: 'full',
    folding: true,
    lineNumbersMinChars: 4,
    lineDecorationsWidth: 10,
    fontFamily: CODE_FONT, disableLayerHinting: true,
    fontSize,
    renderLineHighlight: 'line',
    occurrencesHighlight: 'singleFile',
    stickyScroll: { enabled: false },
    scrollbar: { verticalScrollbarSize: 12, horizontalScrollbarSize: 12, useShadows: false, alwaysConsumeMouseWheel: false },
    fixedOverflowWidgets: true,
    readOnlyMessage: { value: 'Read only.' },
    // Suggestions as PyCharm's (see "suggestions while typing"): the list shows by itself while typing code, after a
    // short pause (not in comments or strings: Monaco reads that from the colouring; not in prose, addSuggest), and
    // after a member's dot; Ctrl+Space shows it anywhere. Our provider gives only names that fit what's typed, in its
    // order, so Monaco's typo-tolerant matching, locality bonus and word list (it read every word, comments too) are
    // off: the file's own names come from the provider. Enter or Tab puts one in, Enter only when it changes the text
    // (after a word written out Enter is a new line); nothing goes in by itself, with a commit character or alone.
    quickSuggestions: QUICK_SUGGESTIONS,
    quickSuggestionsDelay: 60,
    suggestOnTriggerCharacters: true,
    acceptSuggestionOnEnter: 'smart',
    acceptSuggestionOnCommitCharacter: false,
    tabCompletion: 'off',
    snippetSuggestions: 'none',
    wordBasedSuggestions: 'off',
    suggest: { showSnippets: false, preview: false, filterGraceful: false, localityBonus: false, matchOnWordStartOnly: true },
  });
  editFile(one);
  one.onDidChangeModelContent(markDirty);
  one.onDidChangeCursorPosition(cursorSoon);
  one.onKeyDown(indentBlankLine);
  one.onDidChangeModelContent(shiftBlame);
  one.onMouseDown(blameClick);
  one.onDidScrollChange(closeBlameCard);
  one.onDidScrollChange((e) => scrollTimed?.(e));
  one.onDidScrollChange(() => closeFixes());
  one.onDidChangeModel(() => closeFixes());
  one.addCommand(monaco.KeyMod.Alt | monaco.KeyCode.Enter, () => codeFixes(one)); // what can be done here (PyCharm's key)
  one.onDidFocusEditorText(() => { navEd = one; });
  addFileActions(one);
  addAssist(one);
  addSuggest(one);
  panEditor($('one'), one);
  return one;
}

/**
 * The right-click menu's Run / Run Tests and Format Document, at its top, for a file Crew can run or format (Crew says
 * which, per file: docTools). Their keys are handled before Monaco sees them (the keydown handler): listed here so the
 * menu shows them.
 */
let runKey = null;
let formatKey = null;
function addFileActions(ed) {
  fileEditor = ed;
  runKey = ed.createContextKey('crewRun', '');
  formatKey = ed.createContextKey('crewFormat', false);
  roomForSuggestions(ed);
  const { KeyMod, KeyCode } = monaco;
  const run = { contextMenuGroupId: '0_crew', keybindings: [KeyMod.CtrlCmd | KeyMod.Shift | KeyCode.F10], run: () => send({ type: 'key', key: 'runFile' }) };
  ed.addAction({ ...run, id: 'crew.run', label: 'Run', precondition: "crewRun == 'run' || crewRun == 'query'", contextMenuOrder: 1 });
  ed.addAction({ ...run, id: 'crew.runTests', label: 'Run Tests', precondition: "crewRun == 'test'", contextMenuOrder: 1 });
  ed.addAction({
    id: 'crew.format', label: 'Format Document', precondition: 'crewFormat', contextMenuGroupId: '1_crew', contextMenuOrder: 2,
    keybindings: [KeyMod.Shift | KeyMod.Alt | KeyCode.KeyF, KeyMod.CtrlCmd | KeyMod.Alt | KeyCode.KeyL], run: () => formatDoc(docOn), // the last is shown
  });
  ed.addAction({ id: 'crew.blame', label: 'Git Blame', precondition: "crewRun != 'query'", contextMenuGroupId: '1_crew', contextMenuOrder: 3, keybindings: [KeyCode.F10], run: toggleBlame });
  addRunWith(ed);
}

// ---------------------------------------------------------------- git blame (F10): who last changed each line
//
// As PyCharm's Annotate with Git Blame: the date and the author's last name beside each line's number (nothing for a
// line not committed yet). Crew reads git blame (docBlame); a click on a line's annotation shows its commit, with Show
// commit and Copy hash. Typing moves the annotations with their lines (an edited line has none) until the file is
// saved, when Crew reads them again. F10 again turns them off.

function toggleBlame() {
  const d = docs.get(docOn);
  if (!d?.model) return;
  closeBlameCard();
  if (d.blame) {
    d.blame = null;
    applyBlame(d);
    send({ type: 'blameOff', path: d.path });
  } else send({ type: 'blame', path: d.path });
}

/** Crew's blame for a file (null: off). */
function setBlame(path, blame) {
  const d = docs.get(path);
  if (!d) return;
  if (blame) {
    const commits = {};
    let width = 0;
    for (const [hash, c] of Object.entries(blame.commits ?? {})) {
      const when = new Date(c.time);
      const name = (c.author.trim().split(/\s+/).pop() || c.author).slice(0, 14);
      const label = `${when.toLocaleDateString()} ${name}`;
      commits[hash] = { ...c, hash, when, label };
      width = Math.max(width, label.length);
    }
    d.blame = { lines: [...(blame.lines ?? [])], commits, width };
  } else d.blame = null;
  if (docOn === path) applyBlame(d);
}

/** The line numbers with the annotations before them, or plain. */
function applyBlame(d) {
  const ed = oneEditor();
  const b = d?.blame;
  if (!b) { ed.updateOptions({ lineNumbers: 'on', lineNumbersMinChars: 4 }); return; }
  const pad = (s, n, left) => (left ? s.padStart(n) : s.padEnd(n)).replace(/ /g, '\u00a0'); // spaces collapse in HTML
  const digits = Math.max(3, String(d.model.getLineCount()).length);
  ed.updateOptions({
    lineNumbers: (n) => pad(b.commits[b.lines[n - 1]]?.label ?? '', b.width, false) + '\u00a0\u00a0' + pad(String(n), digits, true),
    lineNumbersMinChars: b.width + 2 + digits,
  });
}

/** Typing moves the annotations with their lines; a line edited or added has none until Crew reads them again. */
function shiftBlame(e) {
  const d = docs.get(docOn);
  if (!d?.blame || one.getModel() !== d.model) return;
  const lines = d.blame.lines;
  const one1 = e.changes.length === 1;
  for (const c of [...e.changes].sort((a, b) => b.range.startLineNumber - a.range.startLineNumber)) {
    const { startLineNumber: start, endLineNumber: end, startColumn, endColumn } = c.range;
    const removed = end - start;
    const segs = c.text.split('\n');
    const added = segs.length - 1;
    const nulls = (n) => new Array(n).fill(null);
    if (one1 && c.rangeLength === 0 && added > 0 && d.model.getLineContent(start + added).length === segs[added].length) {
      lines.splice(start, 0, ...nulls(added)); // Enter at a line's end: new lines below it, the line as it was
    } else if (one1 && c.rangeLength === 0 && added > 0 && startColumn === 1 && c.text.endsWith('\n')) {
      lines.splice(start - 1, 0, ...nulls(added)); // new lines above: the line itself moves down as it was
    } else if (c.text === '' && startColumn === 1 && endColumn === 1 && removed > 0) {
      lines.splice(start - 1, removed); // whole lines deleted: the ones after keep theirs
    } else {
      lines.splice(start - 1, removed + 1, ...nulls(added + 1)); // the lines edited have none until it's read again
    }
  }
  applyBlame(d);
}

let blameCard = null;

function blameClick(e) {
  const d = docs.get(docOn);
  if (!d?.blame || e.target.type !== monaco.editor.MouseTargetType.GUTTER_LINE_NUMBERS) { closeBlameCard(); return; }
  const line = e.target.position?.lineNumber ?? 0;
  const c = d.blame.commits[d.blame.lines[line - 1]];
  showBlameCard(d, c, e.event.browserEvent.clientX, e.event.browserEvent.clientY, line);
}

function showBlameCard(d, c, x, y, line) {
  closeBlameCard();
  const card = el('div', 'blame-card');
  card.id = 'blameCard';
  if (!c) card.append(el('div', 'blame-who', 'Not committed yet'));
  else {
    const who = el('div', 'blame-who');
    who.append(el('b', '', c.author), el('span', 'blame-when', ` · ${ago(c.when)} · ${c.when.toLocaleString()}`));
    const what = el('div', 'blame-what');
    what.append(el('span', 'blame-hash', c.hash.slice(0, 8)), el('span', '', ' ' + c.summary));
    const acts = el('div', 'blame-acts');
    const show = el('button', 'btn', 'Show commit');
    show.onclick = () => { closeBlameCard(); send({ type: 'blameCommit', path: d.path, hash: c.hash, action: 'show' }); };
    const copy = el('button', 'btn', 'Copy hash');
    copy.onclick = () => { closeBlameCard(); send({ type: 'blameCommit', path: d.path, hash: c.hash, action: 'copy' }); };
    // To Ask AI's thread: the commit, its message and issue, and this line.
    const why = el('button', 'btn', 'Why this change?');
    why.onclick = () => { closeBlameCard(); send({ type: 'blameCommit', path: d.path, hash: c.hash, action: 'why', line }); };
    acts.append(why, show, copy);
    card.append(who, what, acts);
  }
  for (const type of ['pointerdown', 'mousedown']) card.addEventListener(type, (ev) => ev.stopPropagation());
  document.body.append(card);
  const r = card.getBoundingClientRect();
  card.style.left = `${Math.max(8, Math.min(x + 8, innerWidth - r.width - 8))}px`;
  card.style.top = `${y + 14 + r.height > innerHeight ? Math.max(8, y - r.height - 8) : y + 14}px`;
  blameCard = card;
}

function closeBlameCard() {
  blameCard?.remove();
  blameCard = null;
}

/** "3 days ago", as Crew says it. */
function ago(when) {
  const s = (Date.now() - when.getTime()) / 1000;
  const n = (v, u) => `${Math.floor(v)} ${u}${Math.floor(v) === 1 ? '' : 's'} ago`;
  if (s < 60) return 'just now';
  if (s < 3600) return n(s / 60, 'minute');
  if (s < 86400) return n(s / 3600, 'hour');
  if (s < 86400 * 30) return n(s / 86400, 'day');
  if (s < 86400 * 365) return n(s / 86400 / 30, 'month');
  return n(s / 86400 / 365, 'year');
}

/**
 * Whether the file runs ('run', 'test', 'query': the Database panel's box, or '') and formats, as Crew found when its tab loaded; formatOnSave: Ctrl+S
 * formats it first (the project's Format on save).
 */
function setTools(path, run, format, formatOnSave) {
  const d = docs.get(path);
  if (!d) return;
  d.run = run || '';
  d.format = !!format;
  d.formatOnSave = !!formatOnSave;
  if (docOn === path) showTools(d);
}

/** The Database panel's box is only a few lines high: Crew makes the page taller while the suggestions show, so the list isn't cut off. */
function roomForSuggestions(ed) {
  const suggest = ed.getContribution('editor.contrib.suggestController');
  if (!suggest?.model) return;
  let open = false;
  const tell = (on) => {
    if (open === on || (on && docs.get(docOn)?.run !== 'query')) return;
    open = on;
    send({ type: 'suggesting', on });
  };
  suggest.model.onDidSuggest((e) => tell(e.completionModel.items.length > 0));
  suggest.model.onDidCancel((e) => { if (!e.retrigger) tell(false); });
  window.addEventListener('resize', () => { if (open) suggest.widget.value._layout(); }); // the list takes the new room
}

function showTools(d) {
  runKey?.set(d?.run ?? '');
  if (d?.run === 'query') one?.updateOptions({ lineNumbers: 'off', glyphMargin: false, folding: false, renderLineHighlight: 'none', lineDecorationsWidth: 4, overviewRulerLanes: 0, hideCursorInOverviewRuler: true, padding: { top: 8, bottom: 8 } });
  formatKey?.set(!!d?.format);
  showViewerCommands(d);
}

// A viewer's commands on its files (meta.json "commands": the SQL package's Show UML) at the top of the code's menu:
// one action per command, shown for the files whose viewer has it. Crew shows the file in Preview and tells the page.
let fileEditor = null;
const commandKeys = new Map(); // a command's id -> its context key
function showViewerCommands(d) {
  const list = Array.isArray(d?.viewer?.commands) ? d.viewer.commands : [];
  for (const c of list) {
    if (!fileEditor || commandKeys.has(c.id) || !/^[a-z][a-z0-9-]{0,31}$/.test(c.id ?? '')) continue;
    const key = 'crewCommand_' + c.id.replace(/-/g, '_');
    commandKeys.set(c.id, fileEditor.createContextKey(key, false));
    fileEditor.addAction({
      id: 'crew.command.' + c.id, label: String(c.label ?? c.id), precondition: key, contextMenuGroupId: '0_crew', contextMenuOrder: 0.5,
      run: () => { if (docOn) send({ type: 'viewerCommandPicked', path: docOn, id: c.id }); },
    });
  }
  for (const [id, key] of commandKeys) key.set(list.some((c) => c.id === id));
}

/**
 * Typing on an empty line (a blank one clicked into, or the line Enter made under one) starts at the indent the code
 * there has, as in PyCharm, not at the margin: the line gets that indent first, then the character.
 */
function indentBlankLine(e) {
  const k = e.browserEvent;
  if (k.ctrlKey || k.altKey || k.metaKey || k.isComposing || k.key.length !== 1 || k.key === ' ') return;
  const model = one.getModel();
  const sel = one.getSelections();
  if (!model || !docOf(model) || one.getOption(monaco.editor.EditorOption.readOnly) || sel?.length !== 1 || !sel[0].isEmpty()) return;
  const line = sel[0].positionLineNumber;
  if (model.getLineLength(line) !== 0 || ['markdown', 'plaintext'].includes(model.getLanguageId())) return;
  const indent = blankIndent(model, line, k.key);
  if (!indent) return;
  const at = new monaco.Selection(line, indent.length + 1, line, indent.length + 1);
  one.executeEdits('crew-indent', [{ range: new monaco.Range(line, 1, line, 1), text: indent }], [at]);
}

/**
 * An empty line's indent: a level more than the line above (the nearest with text) when that one opens a block (ends
 * with : { [ or (), else the smaller of the lines above's and below's (a blank line between two functions is at the
 * margin, one inside a body at the body's).
 */
function blankIndent(model, line, typed) {
  const near = (step) => {
    for (let n = line + step; n >= 1 && n <= model.getLineCount(); n += step) {
      const text = model.getLineContent(n);
      if (text.trim() !== '') return text;
    }
    return null;
  };
  const above = near(-1);
  if (above === null) return '';
  const indentOf = (text) => text.match(/^\s*/)[0];
  const code = above.replace(/\s+(#|\/\/).*$/, '').trimEnd(); // a comment after it doesn't count
  if (/[:{[(]$/.test(code) && !/[}\])]/.test(typed)) {
    const o = model.getOptions();
    return indentOf(above) + (o.insertSpaces ? ' '.repeat(o.indentSize || o.tabSize) : '\t');
  }
  const below = near(+1);
  const a = indentOutAfter(model, above) ?? indentOf(above); // Python: after return / pass / raise …, a level out
  return below !== null && indentOf(below).length < a.length ? indentOf(below) : a;
}

/** A file opened (or read again from the folder): its text, viewer and how to show it. */
function openDoc(m) {
  const t0 = performance.now();
  let modelMs = 0;
  let d = docs.get(m.path);
  if (!d) {
    d = { path: m.path, model: null, view: null, saved: 0, dirty: false, saving: null, hold: false, autoTimer: null };
    docs.set(m.path, d);
  }
  d.viewer = m.viewer ?? null;
  d.file = m.file ?? null;
  d.readOnly = !!m.readOnly;
  docGen++; // the folder may have changed: Ctrl+click asks Crew again
  if (typeof m.text === 'string') {
    if (!d.model) {
      d.model = monaco.editor.createModel(m.text, languageOf(m.path));
      modelMs = performance.now() - t0;
      d.saved = d.model.getAlternativeVersionId();
      d.sentBooks = (m.bookmarks ?? []).slice();
      setBookmarks(d, d.sentBooks);
    } else if (!d.dirty && d.model.getValue() !== m.text) {
      // Changed in the folder (another editor, Claude): taken in where it's scrolled; unsaved edits are never replaced.
      const view = one && one.getModel() === d.model ? one.saveViewState() : null;
      const marks = bookLines(d);
      d.model.setValue(m.text);
      d.saved = d.model.getAlternativeVersionId();
      setBookmarks(d, marks);
      if (view) one.restoreViewState(view);
    }
  } else if (d.model && !m.viewer) {
    d.model.dispose();
    d.model = null;
  }
  if (m.fontSize && m.fontSize !== fontSize) setFont(m.fontSize);
  showDoc(m.path, m.view, m.reveal);
  // The page's side of a file showing, for crew.log: building its model, and until its first frame is on screen.
  const shownMs = performance.now() - t0;
  requestAnimationFrame(() => requestAnimationFrame(() => {
    const frame = performance.now() - t0;
    if (frame < 50) return;
    const lines = d.model?.getLineCount() ?? 0;
    send({ type: 'docTiming', text: `${m.path.slice(m.path.lastIndexOf('/') + 1)} ${lines} lines: model ${modelMs.toFixed(0)} ms, shown ${shownMs.toFixed(0)} ms, first frame ${frame.toFixed(0)} ms` });
  }));
  setTimeout(() => reportColouring(m.path, d.model), 1500);
}

/**
 * For crew.log, once per file a Marketplace language pack colours: the language it got, and its first lines' colouring
 * as shown (code, comment or string) beside the same text coloured afresh. They differ when the colouring went wrong.
 */
function reportColouring(path, model) {
  try {
    if (!model || model.isDisposed()) return;
    const lang = model.getLanguageId();
    const ext = path.slice(path.lastIndexOf('.')).toLowerCase();
    if (!packLanguages.has(lang) && !packs.exts.has(ext)) return;
    const kinds = ['code', 'comment', 'string', 'regex'];
    const out = [];
    for (let n = 1; n <= model.getLineCount() && out.length < 4; n++) {
      const text = model.getLineContent(n);
      if (!text.trim()) continue;
      model.tokenization.forceTokenization(n);
      const live = model.tokenization.getLineTokens(n);
      const fresh = monaco.editor.tokenize(text, lang)[0] ?? [];
      out.push(`L${n} "${text.trim().slice(0, 16)}" shown ${kinds[live.getStandardTokenType(0)] ?? '?'}, afresh ${fresh[0]?.type || '(none)'}`);
    }
    send({ type: 'docTiming', text: `${path.slice(path.lastIndexOf('/') + 1)} coloured as ${lang} (pack for ${ext}: ${packs.exts.get(ext) ?? 'none'}): ${out.join('; ')}` });
  } catch (err) {
    send({ type: 'docTiming', text: `${path.slice(path.lastIndexOf('/') + 1)} colouring not read: ${err?.message ?? err}` });
  }
}

function showDoc(path, view, at) {
  const d = docs.get(path);
  if (!d) return;
  if (one && docOn && docOn !== path) {
    const was = docs.get(docOn);
    if (was?.model && one.getModel() === was.model) was.view = one.saveViewState();
    if (was) autoSave(was); // left with edits: written now
  }
  docOn = path;
  if ((view === 'preview' || view === 'editor' || !d.model) && d.viewer) {
    showPane('frame');
    showViewer(d, view);
  } else if (d.model) {
    showPane('one');
    const ed = oneEditor();
    // A file opened at a line (a search result, a definition): where you were is kept for Back.
    if (at && at.focus !== false && ed.getModel() !== d.model) remember(ed);
    if (ed.getModel() !== d.model) {
      ed.setModel(d.model);
      if (d.view) ed.restoreViewState(d.view);
    }
    ed.updateOptions({ readOnly: d.readOnly });
    applyBlame(d);
    if (!landPending('doc', path) && at) { revealDoc(at); flashPending(ed, d.file?.path ?? path); }
  }
  closeBlameCard();
  showTools(d);
  sendCursor();
}

function markDirty() {
  const d = docs.get(docOn);
  if (!d?.model || one.getModel() !== d.model) return;
  checkDirty(d);
}

/** Tells Crew when a file gets unsaved edits or loses them (saved, or undone back); an edited one is saved soon. */
function checkDirty(d) {
  const dirty = d.model.getAlternativeVersionId() !== d.saved;
  if (dirty !== d.dirty) {
    d.dirty = dirty;
    send({ type: 'docDirty', path: d.path, dirty });
  }
  if (dirty) autoSaveSoon(d);
}

/** Auto-save: an edited file is written a second after the last change (and at once when the editor is left). */
const AUTOSAVE_MS = 1000;

function autoSaveSoon(d) {
  clearTimeout(d.autoTimer);
  d.autoTimer = setTimeout(() => autoSave(d), AUTOSAVE_MS);
}

/**
 * Writes a file with unsaved edits, unless one of its saves is on its way or auto-save is held for it (a save failed,
 * or the user kept the folder's version of a file changed outside Crew): then only Ctrl+S saves it.
 */
function autoSave(d) {
  clearTimeout(d.autoTimer);
  d.autoTimer = null;
  if (!d.model || d.readOnly || !d.dirty || d.saving !== null || d.hold) return;
  saveDoc(d.path, true);
}

/** Every file with unsaved edits written (the editor lost focus, the page was hidden). */
function autoSaveAll() {
  for (const d of docs.values()) autoSave(d);
}

window.addEventListener('blur', autoSaveAll);
document.addEventListener('visibilitychange', () => { if (document.hidden) autoSaveAll(); });

/** Sends the text to Crew to write. A save the user asked for (Ctrl+S, Save) lifts an auto-save hold. */
function saveDoc(path, auto = false) {
  const d = docs.get(path);
  if (!d?.model || d.readOnly) return;
  if (!auto) d.hold = false;
  beforeSave(d); // .editorconfig's trailing spaces and final line end, when it asks
  clearTimeout(d.autoTimer);
  d.saving = d.model.getAlternativeVersionId();
  send({ type: 'docSave', path, text: d.model.getValue() });
}

/**
 * Ctrl+S, and Crew's Save (the ⋯ menu, Ctrl+S outside the page): saves, or with Format on save formats first
 * ({@link formatted} then saves it). Auto-save and the saves before a run or a close never format, so the text isn't
 * moved under the cursor while typing.
 */
function saveKey(path) {
  const d = docs.get(path);
  if (!d?.model || d.readOnly || !d.format || !d.formatOnSave) { saveDoc(path); return; }
  d.hold = false;
  clearTimeout(d.autoTimer);
  formatDoc(path, true);
}

/**
 * Ctrl+Alt+L: Crew formats the file with its language's standard tool (black or ruff, Prettier, rustfmt …) and sends
 * the text back to {@link formatted}. The version says whether it was typed on in between; save: it's Ctrl+S's. `lines`
 * (a selection's, [first, last]) come back with the answer, so nothing is kept here that a later answer (Optimize
 * Imports) could take.
 */
function formatDoc(path, save = false) {
  const d = docs.get(path);
  if (!d?.model || d.readOnly) return;
  const version = d.model.getAlternativeVersionId();
  // One at a time: Ctrl+S while one is out saves as it is (that one's answer still goes to its own lines), and says so
  // once; another Ctrl+Alt+L waits and goes when the answer comes, if the file is still the one on screen.
  const ask = askFormat(d, version, save, save ? null : { kind: 'format', run: () => { if (docOn === path) formatDoc(path); } });
  if (ask === 'save') {
    saveDoc(path);
    if (d.formatting?.saves === 1) send({ type: 'toast', text: `Saved ${path.split(/[\\/]/).pop()} unformatted · still formatting` });
  }
  if (ask !== 'send') return;
  // A selection: its lines only. Format on save: the whole file.
  const lines = !save && one?.getModel() === d.model ? formatScope(one) : null;
  // A package's own formatter (the SQL package): here, at once, in its database's dialect.
  const engine = engineOf(d.model.getLanguageId());
  if (engine?.format) {
    const text = d.model.getValue();
    let done = null;
    try { done = engine.format(text, schemas.get(d.path)?.engineName ?? null); } catch (err) { console.warn('completion engine', err); }
    if (done != null && done === text && !save) send({ type: 'toast', text: `${path.split(/[\\/]/).pop()} is already formatted` });
    formatted(path, done != null && done !== text ? done : null, version, lines, save);
    return;
  }
  send({ type: 'docFormat', path, text: d.model.getValue(), version, lines, save });
}

/**
 * The formatted text, as one edit that Ctrl+Z takes back: only the stretch between the first and the last character
 * that differ is replaced, so the cursor, folds and bookmarks outside it stay. Dropped when typed on meanwhile. `lines`:
 * the selection the format was asked for (its request's, echoed), null for the whole file. save: Ctrl+S's (Format on
 * save), so the file is saved after it either way. text null: nothing to apply (it failed, or there was nothing to
 * change); Crew answers every format, so the next one can go.
 */
function formatted(path, text, version, lines, save) {
  const d = docs.get(path);
  if (!d?.model) return;
  const answered = formatAnswered(d, version); // the file is free to format again (a press made meanwhile goes below)
  if (answered && text != null && d.model.getAlternativeVersionId() === version) {
    const only = Array.isArray(lines) && lines.length === 2 ? onlyLines(d.model, text, lines) : text;
    if (only === null) send({ type: 'toast', text: 'The selected lines are formatted already' });
    else if (putText(d.model, only)) textToViewer(d); // formatted while its editor shows (Ctrl+Alt+L there): it shows the new text
  }
  if (save) saveDoc(path); // Format on save: saved either way, tidied as .editorconfig says
  for (const run of answered?.again ?? []) run(); // the first goes; the next waits for its answer
}

/**
 * Puts a file's new text in its model as one edit that Ctrl+Z takes back: only the stretch between the first and the
 * last character that differ is replaced, so the cursor, folds and bookmarks outside it stay. False: no change.
 */
function putText(model, text) {
  const old = model.getValue();
  const want = text.replace(/\r\n|\r|\n/g, model.getEOL());
  if (old === want) return false;
  const most = Math.min(old.length, want.length);
  let head = 0;
  while (head < most && old[head] === want[head]) head++;
  if (head > 0 && old[head - 1] === '\r') head--; // never between \r and \n
  let tail = 0;
  while (tail < most - head && old[old.length - 1 - tail] === want[want.length - 1 - tail]) tail++;
  if (tail > 0 && old[old.length - tail] === '\n' && old[old.length - tail - 1] === '\r') tail--;
  const range = monaco.Range.fromPositions(model.getPositionAt(head), model.getPositionAt(old.length - tail));
  const shown = one && one.getModel() === model;
  model.pushStackElement();
  model.pushEditOperations(shown ? one.getSelections() : [], [{ range, text: want.slice(head, want.length - tail) }], () => null);
  model.pushStackElement();
  return true;
}

/** Crew didn't write it (an error, or the user kept the folder's version): auto-save waits for Ctrl+S. */
function saveFailed(path) {
  const d = docs.get(path);
  if (!d) return;
  d.saving = null;
  d.hold = true;
}

/** Crew wrote the file: the version sent is the saved one (an edit made meanwhile stays unsaved). */
function savedDoc(path) {
  const d = docs.get(path);
  if (!d?.model) return;
  d.saved = d.saving ?? d.model.getAlternativeVersionId();
  d.saving = null;
  docGen++;
  const dirty = d.model.getAlternativeVersionId() !== d.saved;
  if (dirty !== d.dirty || !dirty) { d.dirty = dirty; send({ type: 'docDirty', path, dirty }); }
  if (dirty) autoSaveSoon(d); // typed on while it was being written
  sendBookmarks(d); // lines above them may have come or gone
}

function closeDoc(path) {
  const d = docs.get(path);
  if (!d) return;
  clearTimeout(d.autoTimer);
  if (one && one.getModel() === d.model) one.setModel(null);
  d.model?.dispose();
  docs.delete(path);
  if (docOn === path) docOn = null;
}

/** A file renamed or moved while open (file: its new place from Crew, for a viewer): its viewer saves under the new name. */
function renameDoc(from, to, file) {
  const d = docs.get(from);
  if (!d || docs.has(to)) return;
  docs.delete(from);
  d.path = to;
  if (file && typeof file === 'object') d.file = file;
  docs.set(to, d);
  if (d.model) monaco.editor.setModelLanguage(d.model, languageOf(to));
  if (docOn === from) docOn = to;
  for (const w of viewerAsks.values()) if (w.key === from) w.key = to;
  for (const f of frames.values()) if (followRename(f, from, to)) sendFile(f, d);
}

/** A search result: the match selected and in the middle of the screen (focus: false for the search's preview). */
function revealDoc(at) {
  const ed = oneEditor();
  const line = Math.max(1, at.line | 0);
  const col = Math.max(1, at.col | 0);
  ed.setSelection(new monaco.Selection(line, col, line, col + Math.max(0, at.len | 0)));
  ed.revealLineInCenter(line, monaco.editor.ScrollType.Immediate);
  if (at.focus !== false) ed.focus();
}

// ---------------------------------------------------------------- bookmarks (F11 marks the line, Ctrl+F11 lists them)

/** The doc a model is the text of (null: a diff's side, or a definition's file). */
function docOf(model) {
  for (const d of docs.values()) if (d.model === model) return d;
  return null;
}

/** A doc's bookmarks drawn: a mark in the gutter and the scroll bar; they move with the lines as they're edited. */
function setBookmarks(d, lines) {
  if (!d.model) return;
  const n = d.model.getLineCount();
  const decorations = [...new Set(lines.filter((l) => l >= 1 && l <= n))].map((l) => ({
    range: new monaco.Range(l, 1, l, 1),
    options: {
      isWholeLine: true,
      glyphMarginClassName: 'bookmark codicon codicon-bookmark',
      glyphMarginHoverMessage: { value: 'Bookmark · F11' },
      overviewRuler: { color: themeData?.accent ?? '#3574F0', position: monaco.editor.OverviewRulerLane.Left },
      stickiness: monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges,
    },
  }));
  d.books = d.model.deltaDecorations(d.books ?? [], decorations);
}

/** A doc's bookmarked lines now (after its edits), in order. */
function bookLines(d) {
  if (!d.model) return [];
  const lines = (d.books ?? []).map((id) => d.model.getDecorationRange(id)?.startLineNumber).filter((l) => l > 0);
  return [...new Set(lines)].sort((a, b) => a - b);
}

/** Crew keeps the lines (per repo and file): sent when they change. */
function sendBookmarks(d) {
  const lines = bookLines(d);
  if (JSON.stringify(lines) === JSON.stringify(d.sentBooks ?? [])) return;
  d.sentBooks = lines;
  send({ type: 'bookmarks', path: d.path, lines });
}

/** F11: the cursor's line gets a bookmark, or loses it. */
function toggleBookmark() {
  const d = docs.get(docOn);
  if (!d?.model || !one || one.getModel() !== d.model || $('one').style.display === 'none') return;
  const line = one.getPosition()?.lineNumber ?? 1;
  const lines = bookLines(d);
  const at = lines.indexOf(line);
  if (at >= 0) lines.splice(at, 1);
  else lines.push(line);
  setBookmarks(d, lines);
  sendBookmarks(d);
}

let cursorQueued = false;
function cursorSoon() {
  if (cursorQueued) return;
  cursorQueued = true;
  requestAnimationFrame(() => { cursorQueued = false; sendCursor(); });
}

/** The foot of Crew's file view: line and column, language, line endings (none for a viewer). */
function sendCursor() {
  const d = docs.get(docOn);
  if (!d) return;
  if (!d.model || $('one').style.display === 'none') { send({ type: 'docCursor', line: 0, col: 0, lang: '', eol: '' }); return; }
  const p = one.getPosition();
  const id = d.model.getLanguageId();
  const lang = monaco.languages.getLanguages().find((l) => l.id === id)?.aliases?.[0] ?? id;
  send({ type: 'docCursor', line: p?.lineNumber ?? 1, col: p?.column ?? 1, lang, eol: d.model.getEOL() === '\r\n' ? 'CRLF' : 'LF' });
}

// Viewers: a Marketplace file handler's page in a frame (one per page of a handler, kept), told which file to show and
// in which view: "preview" (its index.html) or "editor" (the page its meta.json names as its editor, which may be
// index.html too: then one frame serves both). An editor's edits come back as the file's new text (crew:edit) and go
// into the same model the Code view edits: unsaved the same way, saved by the same Ctrl+S, and Code's Undo takes them back.
const frames = new Map();

function viewerTheme() {
  return { css: themeData?.css ?? '', dark: !!themeData?.dark, syntax: themeData?.syntax ?? {} };
}

function showViewer(d, view) {
  const slug = d.viewer.slug;
  const editor = view === 'editor' && typeof d.viewer.editor === 'string' && d.viewer.editor ? d.viewer.editor : null;
  const page = editor ?? 'index.html';
  const id = `${slug}/${page}`;
  for (const [s, f] of frames) f.el.style.display = s === id ? '' : 'none';
  let f = frames.get(id);
  if (!f) {
    const el = document.createElement('iframe');
    el.className = 'viewer';
    el.setAttribute('allow', 'fullscreen; autoplay; clipboard-write');
    el.src = `https://handlers.crew/${encodeURIComponent(slug)}/${encodeURIComponent(page)}`;
    // doc: the file it shows; inflight: writes sent for a file while it showed it (viewerbridge.js: what it may write).
    // after: what's said once the file was (a command picked in a menu while the page loads).
    f = { el, ready: false, pending: null, after: [], doc: null, view: 'preview', slug, inflight: new Map() };
    frames.set(id, f);
    $('frames').append(el);
  }
  f.doc = d.path;
  f.view = editor ? 'editor' : 'preview';
  sendFile(f, d);
}

/** The file a frame shows (crew:file): sent now, or when the page says it's ready. */
function sendFile(f, d) {
  const name = d.path.slice(d.path.lastIndexOf('/') + 1);
  const dot = name.lastIndexOf('.');
  const message = {
    type: 'crew:file',
    // The viewer reads links from the file's place in the repo (file.path), not from the page's own key for it (doc,
    // which its edits name).
    file: { path: d.file?.path ?? d.path, name, ext: dot >= 0 ? name.slice(dot).toLowerCase() : '', url: d.file?.url ?? '', base: d.file?.base ?? '', text: d.model ? d.model.getValue() : null, size: d.file?.size ?? 0 },
    doc: d.path,
    view: f.view,
    readOnly: !d.model || !!d.readOnly,
    theme: viewerTheme(),
    fontSize,
    // Crew's user (a comment's author), whether the viewer may write its file or one beside it, and Ask AI here.
    user: d.file?.user ?? '',
    write: !!d.file?.write && !d.readOnly,
    ask: !!d.file?.ask,
  };
  if (f.ready) f.el.contentWindow.postMessage(message, '*');
  else f.pending = message;
}

/** The frame showing a file now, or null. */
function frameOf(d) {
  if (docOn !== d.path || $('frames').style.display === 'none') return null;
  for (const f of frames.values()) if (f.doc === d.path && f.el.style.display !== 'none') return f;
  return null;
}

/** A file's text changed under its editor (an undo, a format): the page shows the text it has now. */
function textToViewer(d) {
  const f = frameOf(d);
  if (f?.ready && f.view === 'editor') f.el.contentWindow.postMessage({ type: 'crew:text', text: d.model.getValue() }, '*');
}

/** An editor's edit: the file's whole new text, into its model as one undo step (dropped for a read-only file). */
function viewerEdit(path, text) {
  const d = docs.get(path);
  if (!d?.model || d.readOnly || typeof text !== 'string') return;
  if (putText(d.model, text)) checkDirty(d);
}

/**
 * A key pressed in a viewer: in an editor Ctrl+Z / Ctrl+Y (Ctrl+Shift+Z) undo and redo the file, as in Code; any other
 * goes through the page's own keys (Ctrl+S, Ctrl+W, Ctrl+Tab …) as if pressed here.
 */
function viewerKey(f, m) {
  const key = String(m.key ?? '');
  const d = docs.get(f.doc);
  const z = /^z$/i.test(key), y = /^y$/i.test(key);
  if (f.view === 'editor' && m.ctrlKey && !m.altKey && (z || y) && d?.model && !d.readOnly) {
    const back = z && !m.shiftKey;
    if (back ? !d.model.canUndo() : !d.model.canRedo()) return;
    Promise.resolve(back ? d.model.undo() : d.model.redo()).then(() => {
      checkDirty(d);
      textToViewer(d);
    });
    return;
  }
  window.dispatchEvent(new KeyboardEvent('keydown', {
    key, code: String(m.code ?? ''), ctrlKey: !!m.ctrlKey, shiftKey: !!m.shiftKey, altKey: !!m.altKey, metaKey: !!m.metaKey, cancelable: true,
  }));
}

window.addEventListener('message', (e) => {
  for (const f of frames.values()) {
    if (e.source !== f.el.contentWindow) continue;
    const m = e.data ?? {};
    if (m.type === 'crew:ready') {
      f.ready = true;
      if (f.pending) { f.el.contentWindow.postMessage(f.pending, '*'); f.pending = null; }
      for (const later of f.after.splice(0)) f.el.contentWindow.postMessage(later, '*');
    } else if (m.type === 'crew:open' && typeof m.path === 'string') send({ type: 'viewerOpen', path: m.path, line: m.line | 0 });
    else if (m.type === 'crew:link' && typeof m.href === 'string') send({ type: 'link', href: m.href });
    else if (m.type === 'crew:edit' && typeof m.doc === 'string') viewerEdit(m.doc, m.text);
    else if (m.type === 'crew:toast' && typeof m.text === 'string' && m.text) send({ type: 'toast', text: m.text.slice(0, 300), error: !!m.error });
    else if (m.type === 'crew:key' && typeof m.key === 'string') viewerKey(f, m);
    else if ((m.type === 'crew:saveBytes' || m.type === 'crew:sidecar') && !mayWrite(f, m.doc, docs.get(m.doc))) viewerRefuse(f, m, "This viewer can't change that file.");
    else if (m.type === 'crew:saveBytes' && typeof m.doc === 'string' && m.bytes instanceof Uint8Array) viewerBytes(f, m, { type: 'viewerSaveBytes', path: m.doc, base: typeof m.base === 'string' ? m.base : '' }, m.doc);
    else if (m.type === 'crew:sidecar' && typeof m.doc === 'string' && typeof m.suffix === 'string' && typeof m.text === 'string') viewerAsk(f, m, { type: 'viewerSidecar', path: m.doc, suffix: m.suffix, text: m.text, base: typeof m.base === 'string' ? m.base : '' }, m.doc);
    else if (m.type === 'crew:saveAs' && typeof m.name === 'string' && m.bytes instanceof Uint8Array) viewerBytes(f, m, { type: 'viewerSaveAs', name: m.name });
    else if (m.type === 'crew:ask' && typeof m.text === 'string' && m.text) send({ type: 'viewerAsk', text: m.text.slice(0, 20000) });
    else if (m.type === 'crew:timing' && typeof m.text === 'string' && m.text) send({ type: 'viewerTiming', text: m.text.slice(0, 300) });
    else if (m.type === 'crew:sql' && typeof m.op === 'string') {
      // A database viewer's request (its file's database: tables, rows, edits): only for the file it shows.
      if (typeof m.doc !== 'string' || f.doc !== m.doc || !docs.has(m.doc)) viewerRefuse(f, m, "That file isn't open here.");
      else viewerAsk(f, m, { type: 'viewerSql', path: m.doc, op: m.op.slice(0, 40), args: m.args && typeof m.args === 'object' ? m.args : {} });
    }
    else if (m.type === 'crew:http' && typeof m.op === 'string') {
      // An HTTP viewer's request (Postman: send one, its environments): only for the file it shows. Crew sends it.
      if (typeof m.doc !== 'string' || f.doc !== m.doc || !docs.has(m.doc)) viewerRefuse(f, m, "That file isn't open here.");
      else viewerAsk(f, m, { type: 'viewerHttp', path: m.doc, op: m.op.slice(0, 40), args: m.args && typeof m.args === 'object' ? m.args : {} });
    }
    else if (m.type === 'crew:component' && typeof m.op === 'string') {
      // The component viewer's request (its project's server, Claude's example): only for the file it shows.
      if (typeof m.doc !== 'string' || f.doc !== m.doc || !docs.has(m.doc)) viewerRefuse(f, m, "That file isn't open here.");
      else viewerAsk(f, m, { type: 'viewerComponent', path: m.doc, op: m.op.slice(0, 40), args: m.args && typeof m.args === 'object' ? m.args : {} });
    }
  }
});

/** A viewer's command picked in a menu (Show UML): the frame showing that file hears it, once it has the file. */
function viewerCommand(path, id) {
  for (const f of frames.values()) {
    // "connection" (the file's database changed) is for the page behind the tab where it was changed, too.
    if (f.doc !== path || (f.el.style.display === 'none' && id !== 'connection')) continue;
    const message = { type: 'crew:command', id };
    if (f.ready && !f.pending) f.el.contentWindow.postMessage(message, '*');
    else f.after.push(message);
    return;
  }
}

// A viewer's request Crew answers (write its file, a file beside it, an export): Crew's answer goes back to that frame.
const viewerAsks = new Map();
let viewerAskId = 0;

/** A request passed on to Crew; `doc` for a write to that file (counted in flight while the frame shows it). */
function viewerAsk(f, m, out, doc = null) {
  const req = ++viewerAskId;
  viewerAsks.set(req, { f, id: m.id, key: doc === null ? null : writeSent(f, doc) });
  send({ ...out, req });
}

/** A request refused here (not the frame's own file, a read-only one, too big): the frame hears why, Crew nothing. */
function viewerRefuse(f, m, error, code = '') {
  f.el.contentWindow?.postMessage({ type: 'crew:reply', id: m.id, ok: false, error, saved: false, name: '', code }, '*');
}

/** A request with bytes: sent as base64, or refused here when there are too many to send. */
function viewerBytes(f, m, out, doc = null) {
  const data = base64(m.bytes);
  if (data === null) viewerRefuse(f, m, "That's too big to save here.", 'tooBig');
  else viewerAsk(f, m, { ...out, data }, doc);
}

function viewerReply(m) {
  const w = viewerAsks.get(m.req);
  if (!w) return;
  viewerAsks.delete(m.req);
  if (w.key !== null) writeAnswered(w.f, w.key);
  w.f.el.contentWindow?.postMessage({ type: 'crew:reply', id: w.id, ok: !!m.ok, error: m.error ?? '', saved: !!m.saved, name: m.name ?? '', code: m.code ?? '', data: m.data ?? null }, '*');
}

// Language packs from the Marketplace: grammars Monaco doesn't have (GDScript, TOML…) and more names for its own.
let packs = { names: new Map(), prefixes: [], exts: new Map() };
const registered = new Set();

function languageConfig(c) {
  const out = { ...c };
  if (typeof c.wordPattern === 'string') out.wordPattern = new RegExp(c.wordPattern);
  if (c.indentationRules) {
    out.indentationRules = Object.fromEntries(Object.entries(c.indentationRules).map(([k, v]) => [k, typeof v === 'string' ? new RegExp(v) : v]));
  }
  delete out.onEnterRules; // its patterns would need RegExps too: Monaco's defaults do
  return out;
}

// A package's suggestions engine (the SQL package's complete.js): a script of its folder, loaded into this page, that
// suggests, describes on hover and checks its language's files. It calls crewCompletion(its own URL, its API) when it
// loads. Its API: suggest(text, offset, schema, engine) → {items, typed, from, opens}; hover(…) → {from, to, markdown};
// check(text, schema, engine) → [{from, to, message}].
const engines = new Map(); // language id -> { url, api }
window.crewCompletion = (src, api) => {
  if (!api || typeof api.suggest !== 'function') return;
  for (const e of engines.values()) if (e.url === src) e.api = api;
  for (const d of docs.values()) if (d.model) checkSoon(d.model, 50);
};

function setEngines(list) {
  const wanted = new Map((list ?? []).filter((p) => typeof p.completion === 'string' && p.completion.startsWith('https://handlers.crew/')).map((p) => [p.id, p.completion]));
  for (const id of [...engines.keys()]) if (engines.get(id).url !== wanted.get(id)) engines.delete(id);
  for (const [id, url] of wanted) {
    if (engines.has(id)) continue;
    engines.set(id, { url, api: null });
    const script = document.createElement('script');
    script.src = url;
    script.onerror = () => console.warn('completion engine', url);
    script.onload = () => { if (!engines.get(id)?.api) console.warn('completion engine: it never called crewCompletion', url); };
    document.head.append(script);
  }
}

/** The engine for a model's language, once loaded (null: none, or still loading). */
const engineOf = (lang) => engines.get(lang)?.api ?? null;

/**
 * A pack's grammar: Crew sends it as text (WebView2's message parser sorts an object's keys, and a Monarch grammar's
 * order matters: its first state is where it starts, its "cases" are tried in order).
 */
const grammarOf = (p) => {
  if (typeof p.grammar !== 'string') return p.grammar ?? null;
  try { return JSON.parse(p.grammar); } catch (err) { console.warn('language pack grammar', p.id, err); return null; }
};

function setLanguages(list) {
  for (const p of list ?? []) p.grammar = grammarOf(p);
  setEngines(list);
  const next = { names: new Map(), prefixes: [], exts: new Map() };
  for (const p of list ?? []) {
    try {
      if (!p.existing) {
        if (!registered.has(p.id)) {
          monaco.languages.register({ id: p.id, aliases: p.aliases?.length ? p.aliases : [p.id] });
          registered.add(p.id);
        }
        if (p.grammar) monaco.languages.setMonarchTokensProvider(p.id, p.grammar);
        if (p.configuration) monaco.languages.setLanguageConfiguration(p.id, languageConfig(p.configuration));
      }
      for (const n of p.filenames ?? []) next.names.set(n.toLowerCase(), p.id);
      for (const x of p.prefixes ?? []) next.prefixes.push([x.toLowerCase(), p.id]);
      for (const x of p.extensions ?? []) next.exts.set(x.toLowerCase(), p.id);
    } catch (err) {
      console.warn('language pack', p.id, err);
    }
  }
  next.prefixes.sort((a, b) => b[0].length - a[0].length);
  packs = next;
  forgetLanguageWords(list); // their keywords, for the suggestions
  // Files open now take their language again (a pack installed or removed while they're open).
  const again = (model, path) => {
    const id = languageOf(path);
    if (model && model.getLanguageId() !== id) monaco.editor.setModelLanguage(model, id);
  };
  for (const d of docs.values()) again(d.model, d.path);
  const dm = diff.getModel();
  if (dm && currentPath) { again(dm.original, currentPath); again(dm.modified, currentPath); }
}

function setWhole(on) {
  setOptions({ hideUnchangedRegions: { enabled: !on, contextLineCount: 3, minimumLineCount: 3, revealLineCount: 20 } });
}

function setFont(px) {
  fontSize = px;
  keepLine();
  setOptions({ fontSize: px });
  peekEditor?.updateOptions({ fontSize: px });
  one?.updateOptions({ fontSize: px });
  for (const f of frames.values()) if (f.ready) f.el.contentWindow.postMessage({ type: 'crew:font', px }, '*');
  if (conflict) setConflict(conflict); // the lines before are in the code's size
}

// ---------------------------------------------------------------- changes (F7)

const changes = () => diff.getLineChanges() ?? [];

function position() {
  send({ type: 'position', at: changeAt, count: changes().length });
}

function jump(by) {
  const all = changes();
  if (all.length === 0) { changeAt = -1; position(); return; }
  changeAt = Math.max(0, Math.min(all.length - 1, changeAt + by));
  const c = all[changeAt];
  // A change with lines on the branch's side is shown there; a pure deletion on the base's side.
  const [ed, line] = c.modifiedEndLineNumber > 0
    ? [diff.getModifiedEditor(), c.modifiedStartLineNumber]
    : [diff.getOriginalEditor(), Math.max(1, c.originalStartLineNumber)];
  ed.revealLineNearTop(line, monaco.editor.ScrollType.Immediate);
  ed.setPosition({ lineNumber: line, column: 1 });
  position();
}

diff.onDidUpdateDiff(() => {
  drawHunks(); // a change under review: Keep · Drop over each hunk
  if (firstJump) {
    firstJump = false;
    if (pendingReveal) { const r = pendingReveal; pendingReveal = null; reveal(r.line, r.left); position(); return; }
    if (changes().length > 0) { jump(1); return; }
  }
  position();
});

/** A line shown and the cursor put on it (a definition opened from another file); once the diff is worked out. */
let pendingReveal = null;
function reveal(line, left) {
  if (firstJump) { pendingReveal = { line, left }; return; }
  if (landPending('diff', currentPath)) return; // Back to a spot in this file: exactly where it was
  const ed = left ? diff.getOriginalEditor() : diff.getModifiedEditor();
  const n = Math.min(Math.max(1, line), ed.getModel()?.getLineCount() ?? 1);
  ed.setPosition({ lineNumber: n, column: 1 }); // unfolds the line if it sat in a folded stretch
  ed.revealLineInCenter(n, monaco.editor.ScrollType.Immediate);
  ed.focus();
  flashPending(ed, currentPath);
}

// The side headers line up with each side's text.
function alignHeaders() {
  const [o, m] = sides();
  $('left').style.paddingLeft = o.getLayoutInfo().contentLeft + 'px';
  $('right').style.paddingLeft = m.getLayoutInfo().contentLeft + 'px';
  $('left').style.flex = `0 0 ${o.getLayoutInfo().width}px`;
}
for (const ed of sides()) ed.onDidLayoutChange(alignHeaders);

// Resizing keeps the line you're on where it was. Lines wrap, so a wider or narrower diff changes the height of every
// line above the view, while Monaco keeps each side's top line on its own, one side after the other, and the scroll they
// share follows whichever moved last: the view landed hundreds of lines away. The cursor's line (when it's on screen,
// on the side last clicked; else the top line) stays at its place in the view while the new size settles.
(() => {
  let anchor = null; // { ed, line, y, size }: the line, how far below the view's top it sat, and the sizes then
  let lastSide = null;
  let settleUntil = 0;
  let frame = 0;
  const settling = () => performance.now() < settleUntil;
  // Both sides' widths and the page's size: a scroll while they differ from the anchor's is the resize's, not the user's.
  // The page's size comes from a ResizeObserver: reading clientWidth here, on every scroll step, made the browser lay
  // the page out again then and there, each step of a scrollbar drag.
  let box = '';
  new ResizeObserver(([e]) => { box = `${Math.round(e.contentRect.width)}x${Math.round(e.contentRect.height)}`; }).observe($('editor'));
  const size = () => {
    const [o, m] = sides();
    return `${o.getLayoutInfo().width}:${m.getLayoutInfo().width}:${box}`;
  };

  function settle() {
    settleUntil = performance.now() + 400;
    if (!frame) frame = requestAnimationFrame(hold);
  }

  function capture(force = false) {
    if (!force && anchor && (settling() || anchor.size !== size())) { settle(); return; }
    const ed = lastSide ?? diff.getModifiedEditor();
    const ranges = ed.getModel() ? ed.getVisibleRanges() : [];
    if (ranges.length === 0) { anchor = null; return; }
    const first = ranges[0].startLineNumber;
    const last = ranges[ranges.length - 1].endLineNumber;
    const at = ed.getPosition()?.lineNumber;
    const line = at && at >= first && at <= last ? at : first;
    anchor = { ed, line, y: ed.getTopForLineNumber(line) - ed.getScrollTop(), size: size() };
  }

  // Every frame until it settles: the sides line up again a moment after the resize (Monaco's alignment runs on a timer).
  function hold() {
    if (anchor) anchor.ed.setScrollTop(Math.max(0, anchor.ed.getTopForLineNumber(anchor.line) - anchor.y));
    if (settling()) { frame = requestAnimationFrame(hold); return; }
    frame = 0;
    if (anchor) capture(true); // settled: the new size is the one to compare with
  }

  for (const ed of sides()) {
    ed.onDidFocusEditorText(() => { lastSide = ed; capture(); });
    ed.onDidChangeCursorPosition(() => capture());
    ed.onDidScrollChange((e) => { if (e.scrollTopChanged) capture(); });
    ed.onDidLayoutChange(() => { if (anchor) settle(); });
  }
  diff.onDidChangeModel(() => { anchor = null; settleUntil = 0; }); // another file: nothing to keep
  keepLine = () => { if (anchor) settle(); };
})();

// The line between the sides: where it's dropped is kept; a double-click puts it back in the middle.
const onSplit = (e) => e.target instanceof Element && e.target.closest('#editor .monaco-diff-editor > .monaco-sash.vertical');
$('editor').addEventListener('pointerdown', (e) => {
  if (!onSplit(e)) return;
  const was = diff.getOriginalEditor().getLayoutInfo().width;
  window.addEventListener('pointerup', () => setTimeout(() => {
    const [left, right] = sides().map((ed) => ed.getLayoutInfo().width);
    if (left !== was) localStorage.setItem('split', (left / (left + right)).toFixed(4));
  }), { once: true, capture: true });
}, true);
$('editor').addEventListener('dblclick', (e) => {
  if (!onSplit(e)) return;
  localStorage.removeItem('split');
  setOptions({});
}, true);

// ---------------------------------------------------------------- the selection, lit up on both sides

/** Editor → its match marks. */
const occurrences = new Map();

/**
 * Selected text (a double-click selects a word) lights up everywhere it appears, on both sides, with a tick in each
 * side's scroll bar. A word matches whole words only; a longer selection matches that exact text.
 */
function highlightOccurrences(from) {
  const model = from.getModel();
  const sel = from.getSelection();
  let text = model && sel && !sel.isEmpty() && sel.startLineNumber === sel.endLineNumber ? model.getValueInRange(sel) : '';
  if (text.trim().length === 0 || text.length > 200) text = '';
  const word = /^\w+$/.test(text);
  for (const ed of sides()) {
    if (!occurrences.has(ed)) occurrences.set(ed, ed.createDecorationsCollection());
    const marks = occurrences.get(ed);
    const m = ed.getModel();
    if (!text || !m) { marks.clear(); continue; }
    const separators = word ? ed.getOption(monaco.editor.EditorOption.wordSeparators) : null;
    const found = m.findMatches(text, false, false, true, separators, false, 5000);
    marks.set(found.map((f) => ({
      range: f.range,
      options: {
        className: ed === from && f.range.equalsRange(sel) ? 'occurrence on' : 'occurrence',
        // Grey, not the accent: an orange or green tick in the scroll bar reads as a change.
        overviewRuler: { color: themeData?.text3 ?? '#8C8C8C', position: monaco.editor.OverviewRulerLane.Center },
        stickiness: monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges,
      },
    })));
  }
}
for (const ed of sides()) ed.onDidChangeCursorSelection(() => highlightOccurrences(ed));

// ---------------------------------------------------------------- Ctrl+click: go to a definition, or from it to its usages
let currentPath = '';
const NAME = /^[A-Za-z_]\w*$/;
const NOT_NAMES = new Set([...PY_KEYWORDS, 'self', 'cls', 'this', 'function', 'return', 'const', 'let', 'var', 'new']);

/** The line in this file that defines the name (def, class, function…), as a range on the name. */
function localDefinition(model, name) {
  const rx = new RegExp(`^\\s*(?:export\\s+)?(?:default\\s+)?(?:async\\s+)?(?:def|class|function|interface|enum|struct|record|type)\\s+(${name})\\b`);
  const n = model.getLineCount();
  for (let i = 1; i <= n; i++) {
    const m = rx.exec(model.getLineContent(i));
    if (m) {
      const col = m[0].length - m[1].length + 1;
      return new monaco.Range(i, col, i, col + name.length);
    }
  }
  return null;
}

/**
 * The line in this file that sets the name: on self or cls, in the class around `at` (a member, else self.name = …); on
 * its own, at the file's top level (NAME = …, const name = …). Null when neither does.
 */
function localValue(model, name, at, onSelf) {
  const indentOf = (s) => s.length - s.trimStart().length;
  const range = (i) => {
    const col = model.getLineContent(i).search(new RegExp(`\\b${name}\\b`)) + 1;
    return new monaco.Range(i, col, i, col + name.length);
  };
  const n = model.getLineCount();
  if (!onSelf) {
    const rx = new RegExp(`^(?:(?:export\\s+)?(?:const|let|var)\\s+${name}\\b|${name}\\s*(?::[^=]+)?=(?!=))`);
    for (let i = 1; i <= n; i++) if (rx.test(model.getLineContent(i))) return range(i);
    return null;
  }
  let start = 0, outer = indentOf(model.getLineContent(at));
  for (let i = at; i > 0 && !start; i--) {
    const t = model.getLineContent(i);
    if (t.trim() === '' || indentOf(t) >= outer) continue;
    outer = indentOf(t);
    if (/^\s*(?:export\s+)?(?:default\s+)?class\s/.test(t)) start = i;
  }
  if (!start) return null;
  const member = new RegExp(`^\\s*(?:(?:public|private|protected|static|readonly)\\s+)*${name}\\s*(?::[^=]+)?(?:=(?!=)|;|$)`);
  const set = new RegExp(`^\\s*(?:self|cls|this)\\.${name}\\s*(?::[^=]+)?=(?!=)`);
  let inner = -1, inSelf = 0;
  for (let i = start + 1; i <= n; i++) {
    const t = model.getLineContent(i);
    if (t.trim() === '') continue;
    const d = indentOf(t);
    if (d <= outer) break;
    if (inner < 0) inner = d;
    if (d === inner && member.test(t)) return range(i);
    if (!inSelf && set.test(t)) inSelf = i;
  }
  return inSelf ? range(inSelf) : null;
}

/**
 * A definition as Monaco wants it: the block from its line through the lines indented under it (what Ctrl+hover
 * previews, at most 12 lines), and the name (where Ctrl+click puts the cursor).
 */
function definitionAt(model, name) {
  const indent = (s) => s.length - s.trimStart().length;
  const line = name.startLineNumber;
  const base = indent(model.getLineContent(line));
  let end = line;
  for (let i = line + 1; i <= model.getLineCount() && i < line + 12; i++) {
    const t = model.getLineContent(i);
    if (t.trim() === '') continue;
    if (indent(t) <= base) break;
    end = i;
  }
  return { uri: model.uri, range: new monaco.Range(line, 1, end, model.getLineMaxColumn(end)), targetSelectionRange: name };
}

/** The file's import lines (with their parenthesised continuations): how Crew tells which module a name comes from. */
function importsOf(model) {
  const out = [];
  let open = false;
  const n = Math.min(model.getLineCount(), 2000);
  for (let i = 1; i <= n && out.length < 300; i++) {
    const line = model.getLineContent(i);
    if (open || /^\s*(from|import)\s/.test(line)) {
      out.push(line);
      open = (open || line.includes('(')) && !line.includes(')');
    }
  }
  return out.join('\n');
}

/** Definitions found by Crew in other files, by their model's address: where they are, and how to show them. */
const defInfo = new Map();
/** Lookups asked of Crew, by file and name, so hovering again doesn't ask again. */
const asked = new Map();
const defWaiting = new Map();
let defReq = 0;
/** Bumped when an open file is read or saved: lookups from open files then ask Crew again (the folder changed). */
let docGen = 0;

function forgetDefinitions() {
  asked.clear();
  for (const r of defWaiting.values()) r(null);
  defWaiting.clear();
  defInfo.clear();
  peekEditor?.setModel(null);
  for (const m of monaco.editor.getModels()) if (m.uri.scheme === 'crewdef') m.dispose();
}

/**
 * Crew looks the name up in the repo (git grep at the side's commit; for a file open in the Git tab's Files, the folder
 * as it is) and answers with the file, or the usages' files.
 */
function askCrew(model, question) {
  const pair = diff.getModel();
  const info = defInfo.get(model.uri.toString());
  const doc = docOf(model);
  let left, from;
  if (pair && model === pair.original) [left, from] = [true, currentPath];
  else if (pair && model === pair.modified) [left, from] = [false, currentPath];
  else if (doc) [left, from] = [false, doc.file?.path ?? doc.path];
  else if (info) [left, from] = [info.left, info.path];
  else return Promise.resolve(null);
  // A Rust file is read whole, as it's on screen: an edit asks again (a Go to of the old text would be off).
  const rust = model.getLanguageId() === 'rust';
  const key = `${model.uri}|${doc || info?.doc ? docGen : ''}|${rust ? model.getAlternativeVersionId() : ''}|${JSON.stringify(question)}`;
  if (!asked.has(key)) {
    asked.set(key, new Promise((resolve) => {
      const req = ++defReq;
      defWaiting.set(req, resolve);
      send({ ...question, req, left, from, ...(rust ? { text: model.getValue(monaco.editor.EndOfLinePreference.LF) } : question.type === 'define' ? { imports: importsOf(model) } : {}) });
      setTimeout(() => { if (defWaiting.delete(req)) resolve(null); }, 15000);
    }).then((found) => found && { ...found, left, from }));
  }
  return asked.get(key);
}

/** A file Crew answered with, as a model to show (made once). */
function foreignModel(found, left, name, kind) {
  const uri = monaco.Uri.from({ scheme: 'crewdef', path: '/' + found.path, query: found.where });
  let m = monaco.editor.getModel(uri);
  if (!m) m = monaco.editor.createModel(found.text, languageOf(found.path), uri);
  else if (m.getValue() !== found.text) m.setValue(found.text); // the folder's file changed since
  defInfo.set(uri.toString(), { ...found, left, name, kind });
  return m;
}

const LOOKED_UP = ['python', 'javascript', 'typescript'];
monaco.languages.registerDefinitionProvider(LOOKED_UP, {
  async provideDefinition(model, position) {
    const w = model.getWordAtPosition(position);
    if (!w || !NAME.test(w.word) || NOT_NAMES.has(w.word)) return null;
    const local = localDefinition(model, w.word);
    // Called on something else (repository.list_all()): this file's own list_all may not be the one, so Crew is asked
    // first. A name on its own, or on self: this file's is it.
    const before = model.getLineContent(position.lineNumber).slice(0, w.startColumn - 1);
    const onOther = /\.\s*$/.test(before) && !/(^|[^.\w])(self|cls|this)\s*\??\.\s*$/.test(before);
    if (local && !onOther) return definitionAt(model, local);
    const mine = onOther ? null : localValue(model, w.word, position.lineNumber, /\.\s*$/.test(before));
    if (mine) return definitionAt(model, mine);
    const found = await askCrew(model, { type: 'define', name: w.word, before });
    if (!found) return local ? definitionAt(model, local) : null;
    if (found.path === found.from) {
      if (local) return definitionAt(model, local);
      // A value this file sets (its own Settings.NAME): the line as the file is on screen, when it's still there.
      const t = found.line <= model.getLineCount() ? model.getLineContent(found.line) : '';
      const c = t.search(new RegExp(`\\b${w.word}\\b`)) + 1;
      return c ? definitionAt(model, new monaco.Range(found.line, c, found.line, c + w.word.length)) : null;
    }
    const m = foreignModel(found, found.left, w.word, 'Definition');
    const line = Math.min(Math.max(1, found.line), m.getLineCount());
    const at = m.getLineContent(line).search(new RegExp(`\\b${w.word}\\b`));
    const col = at >= 0 ? at + 1 : 1;
    return definitionAt(m, new monaco.Range(line, col, line, col + (at >= 0 ? w.word.length : 0)));
  },
});

/*
 * Rust: what a name means depends on where it is (each type has its own new), so Crew reads it at its line and column
 * (CodeLookup.Rust.cs): a variable, a path through the modules and `use` lines, a method or a field of its type.
 */
const RUST_NOT_NAMES = new Set(['self', 'super', 'crate', 'fn', 'let', 'mut', 'pub', 'use', 'mod', 'impl', 'struct', 'enum', 'trait', 'type',
  'const', 'static', 'match', 'if', 'else', 'for', 'while', 'loop', 'return', 'as', 'in', 'move', 'ref', 'where', 'async', 'await', 'dyn', 'unsafe',
  'break', 'continue', 'true', 'false']);
monaco.languages.registerDefinitionProvider('rust', {
  async provideDefinition(model, position) {
    const w = model.getWordAtPosition(position);
    if (!w || !NAME.test(w.word) || RUST_NOT_NAMES.has(w.word)) return null;
    const found = await askCrew(model, { type: 'define', name: w.word, before: '', line: position.lineNumber, column: w.startColumn });
    if (!found || model.isDisposed()) return null;
    const m = found.path === found.from ? model : foreignModel(found, found.left, w.word, 'Definition');
    const line = Math.min(Math.max(1, found.line), m.getLineCount());
    const at = m.getLineContent(line).search(new RegExp(`\\b${w.word}\\b`));
    return definitionAt(m, new monaco.Range(line, at + 1 || 1, line, (at + 1 || 1) + (at >= 0 ? w.word.length : 0)));
  },
});

/** The class a method's definition on this line belongs to ('' for a function, or any other line). */
function classAround(model, line) {
  const text = model.getLineContent(line);
  const indent = text.length - text.trimStart().length;
  if (!indent || !/^\s*(async\s+)?def\s/.test(text)) return '';
  for (let i = line - 1; i > 0; i--) {
    const t = model.getLineContent(i);
    if (t.trim() === '' || t.length - t.trimStart().length >= indent) continue;
    return /^\s*class\s+(\w+)/.exec(t)?.[1] ?? '';
  }
  return '';
}

// Ctrl+click on a definition itself (Monaco goes to its references then): the one place it's used opens; several are
// listed in Monaco's own list, under the line.
monaco.languages.registerReferenceProvider([...LOOKED_UP, 'rust'], {
  async provideReferences(model, position) {
    const w = model.getWordAtPosition(position);
    const rust = model.getLanguageId() === 'rust';
    if (!w || !NAME.test(w.word) || (rust ? RUST_NOT_NAMES : NOT_NAMES).has(w.word)) return null;
    const found = await askCrew(model, { type: 'usages', name: w.word, owner: rust ? '' : classAround(model, position.lineNumber), ...(rust ? { line: position.lineNumber, column: w.startColumn } : {}) });
    const out = [];
    for (const f of found?.files ?? []) {
      const m = f.path === found.from ? model : foreignModel(f, found.left, w.word, 'Usage');
      for (const line of f.lines) {
        if (line > m.getLineCount()) continue;
        const at = m.getLineContent(line).search(new RegExp(`\\b${w.word}\\b`));
        if (at >= 0) out.push({ uri: m.uri, range: new monaco.Range(line, at + 1, line, at + 1 + w.word.length) });
      }
    }
    return out;
  },
});

// A definition in this file Monaco opens itself (it moves the cursor there). One in a file of this diff opens that
// file in Crew; any other shows read-only over the diff, with Back.
monaco.editor.registerEditorOpener({
  openCodeEditor(source, resource, selection) {
    // Every Ctrl+click jump comes here first (this file's own too): where it left from is kept for Back. Not for a
    // definition shown over the diff: Back closes that.
    if (resource.scheme !== 'crewdef') {
      if (source !== peekEditor) remember(source);
      // Monaco moves the cursor there itself, after this: the name is lit once it has.
      if (selection && source?.getModel()?.uri.toString() === resource.toString()) setTimeout(() => flash(source, selection), 0);
      return false;
    }
    const info = defInfo.get(resource.toString());
    if (!info) return false;
    const line = selection?.startLineNumber ?? selection?.lineNumber ?? info.line;
    if (info.inDiff && !info.left && source !== peekEditor) {
      remember(source);
      pendingFlash = { path: info.path, range: selection ?? { startLineNumber: line, startColumn: 1, endLineNumber: line, endColumn: 1 }, name: info.name, at: Date.now() };
      send({ type: 'openFile', path: info.path, line });
    } else showPeek(resource, line, info);
    return true;
  },
});

// ---------------------------------------------------------------- suggestions while typing (the Git tab's Files)

/*
 * As PyCharm's completion. The list shows by itself while typing code (after a short pause; never in a comment or a
 * string, on a blank line or right after a space) and after a member's dot (-> and :: where the language has them);
 * Ctrl+Space shows it anywhere. It holds only names that fit what's typed: their start, or their words' starts (gtu
 * finds get_token_usage, iMP isMultiPart), no typo forgiven, at most Suggest.LIMIT. Best match first, then by where a
 * name is from: this file's code (nearest first), the language's keywords, its built-ins, the project's classes,
 * functions and variables (Crew's RepoSymbols, with their file). After a dot only members: for JS and TS the
 * TypeScript worker's (services.js), else for self. / cls. / this. the class's members read from this file, for an
 * imported project module its top-level names (Crew reads them), else the names this file writes after a dot (those
 * after the same name first). Keywords and built-ins come from each language's grammar (Monaco's own, or a
 * Marketplace pack's); CSS, HTML and JSON add their language services' names. Enter or Tab puts the picked one in,
 * Escape closes it; nothing goes in by itself, and nothing shows while Alt+Enter's menu or a box over the code is open.
 * The plain logic is in suggest.js (tested: node --test tests/diffview).
 */
const QUICK_SUGGESTIONS = { other: 'on', comments: 'off', strings: 'off' };
const NONE = { suggestions: [] };
const SCRIPT_LANGS = new Set(['javascript', 'typescript']);
/** Languages whose project names (RepoSymbols reads their definitions) are worth listing. */
const PROJECT_LANGS = new Set(['python', 'javascript', 'typescript', 'csharp', 'java', 'kotlin', 'scala', 'go', 'rust',
  'swift', 'dart', 'ruby', 'php', 'lua', 'cpp', 'c', 'objective-c', 'gdscript']);
/** A trigger character that means something to a language service when it isn't a member's dot: HTML's tags, CSS's values. */
const SERVICE_TRIGGERS = { html: '</', css: ':', scss: ':', less: ':' };
const SuggestKind = monaco.languages.CompletionItemKind;
const KINDS = {
  function: SuggestKind.Function, method: SuggestKind.Method, class: SuggestKind.Class, variable: SuggestKind.Variable,
  field: SuggestKind.Field, property: SuggestKind.Property, module: SuggestKind.Module, keyword: SuggestKind.Keyword,
  builtin: SuggestKind.Value, constant: SuggestKind.Constant,
};

/** The editor's suggestions follow the file: none by themselves in prose (Markdown, text: Ctrl+Space still works). */
function addSuggest(ed) {
  const follow = () => {
    const model = ed.getModel();
    const lang = model?.getLanguageId() ?? '';
    ed.updateOptions({ quickSuggestions: PROSE.has(lang) ? false : QUICK_SUGGESTIONS });
    const d = model && docOf(model);
    if (!d) return;
    void wordsOfLanguage(lang); // its keywords, ready for the first keystroke
    if (hasService(lang) && !d.readOnly) warmService(model, d.file?.path ?? d.path);
  };
  ed.onDidChangeModel(follow);
  ed.onDidChangeModelLanguage(follow);
  follow();
}

/** Alt+Enter's menu, the blame card, or focus in a box over the code (not the code itself): no list then. */
function inlineOpen() {
  if (fixMenu || blameCard) return true;
  const a = document.activeElement;
  return !!a && a !== document.body && !$('one').contains(a);
}

// A language's keywords, built-ins and how to read its comments and strings, from its grammar: Monaco's own (loaded
// as it colours a file) or a Marketplace pack's (setLanguages). Python's are the lists its colouring above uses.
const languageWords = new Map(); // language → Promise<{ keywords: Set, builtins: [], syntax }>
const packLanguages = new Map(); // a pack's language → { grammar, configuration }

/** Packs installed or removed: their languages' words are read again (a pack adding to Monaco's language: Monaco's). */
function forgetLanguageWords(list) {
  const ids = new Set();
  for (const p of list ?? []) {
    ids.add(p.id);
    if (p.grammar && !p.existing) packLanguages.set(p.id, { grammar: p.grammar, configuration: p.configuration ?? null });
    else packLanguages.delete(p.id);
    languageWords.delete(p.id);
  }
  for (const id of [...packLanguages.keys()]) if (!ids.has(id)) { packLanguages.delete(id); languageWords.delete(id); }
}

function wordsOfLanguage(lang) {
  let words = languageWords.get(lang);
  if (words) return words;
  words = (async () => {
    let grammar = null;
    let conf = null;
    const pack = packLanguages.get(lang);
    if (pack) [grammar, conf] = [pack.grammar, pack.configuration];
    else {
      try {
        const mod = await monaco.languages.getLanguages().find((l) => l.id === lang)?.loader?.();
        [grammar, conf] = [mod?.language ?? null, mod?.conf ?? null];
      } catch { /* a language with no grammar: no keywords */ }
    }
    const lists = Suggest.keywordLists(grammar);
    if (lang === 'python') [lists.keywords, lists.builtins] = [[...PY_KEYWORDS, 'match', 'case'], [...PY_BUILTINS, ...Suggest.PYTHON_MORE_BUILTINS]];
    if (lang === 'json') lists.keywords = ['true', 'false', 'null'];
    return { keywords: new Set(lists.keywords), builtins: lists.builtins, syntax: Suggest.syntaxOf(conf, lang) };
  })();
  languageWords.set(lang, words);
  return words;
}

/** What the caret is in: 'code', 'comment' or 'string', as the colouring says (read from the text when it can't). */
function placeOf(model, position, syntax) {
  try {
    model.tokenization.tokenizeIfCheap(position.lineNumber);
    const tokens = model.tokenization.getLineTokens(position.lineNumber);
    const type = tokens.getStandardTokenType(tokens.findTokenIndexAtOffset(Math.max(position.column - 2, 0)));
    return type === 0 ? 'code' : type === 1 ? 'comment' : 'string';
  } catch {
    return Suggest.placeAt(model.getValue(), model.getOffsetAt(position), syntax);
  }
}

/** The file's names, read again when it changed, at most every 400 ms while typing (a name typed meanwhile can wait). */
const scans = new WeakMap();
function scanOf(model, syntax) {
  const version = model.getAlternativeVersionId();
  const was = scans.get(model);
  if (was && was.syntax === syntax && (was.version === version || performance.now() - was.at < 400)) return was;
  const text = model.getValueLength() < 3_000_000 ? model.getValue() : '';
  const scan = { version, syntax, at: performance.now(), starts: Suggest.lineStarts(text), ...Suggest.scanCode(text, syntax) };
  scans.set(model, scan);
  return scan;
}

const within = (promise, ms, otherwise) => Promise.race([promise, new Promise((r) => setTimeout(() => r(otherwise), ms))]);

const namesWaiting = new Map();
let namesReq = 0;

const schemaWaiting = new Map();
const schemas = new Map(); // path -> { at, answer }: a .sql file's database, asked again after a minute

/** A .sql file's database (its run configuration's): tables with their columns, and foreign keys; null when none. */
function sqlSchemaOf(path) {
  const was = schemas.get(path);
  if (was && performance.now() - was.at < 60000) return was.answer;
  const answer = new Promise((resolve) => {
    const req = ++namesReq;
    schemaWaiting.set(req, resolve);
    send({ type: 'sqlSchema', req, path });
    setTimeout(() => { if (schemaWaiting.delete(req)) resolve(null); }, 15000);
  });
  const kept = { at: performance.now(), answer, engineName: null };
  schemas.set(path, kept);
  answer.then((s) => { if (!s) schemas.delete(path); else kept.engineName = s.engine ?? null; }); // no answer: ask again next time
  return answer;
}
/** Offsets in a model as a range. */
function rangeOf(model, from, to) {
  const a = model.getPositionAt(from), b = model.getPositionAt(to);
  return new monaco.Range(a.lineNumber, a.column, b.lineNumber, b.column);
}

// An engine's kinds as Monaco's icons: a table as a structure, a column as a field, a join as a reference …
const ENGINE_KINDS = {
  table: SuggestKind.Struct, view: SuggestKind.Interface, cte: SuggestKind.Module, schema: SuggestKind.Folder, column: SuggestKind.Field,
  alias: SuggestKind.Variable, join: SuggestKind.Reference, function: SuggestKind.Function, keyword: SuggestKind.Keyword,
  // Not Monaco's Snippet kind: the editor hides those (showSnippets off), and a package's are its statements and lists.
  type: SuggestKind.TypeParameter, snippet: SuggestKind.Value,
};

/** A package engine's suggestions at the caret, as Monaco takes them (null: the engine failed, the page's own go). */
async function engineSuggestions(engine, model, position, context, path, token) {
  const schema = await within(sqlSchemaOf(path), 2500, null);
  if (token.isCancellationRequested || model.isDisposed()) return NONE;
  let r;
  try { r = engine.suggest(model.getValue(), model.getOffsetAt(position), schema, schema?.engine); }
  catch (err) { console.warn('completion engine', err); return null; }
  if (context.triggerCharacter === ' ' && !r.opens) return NONE;
  if (!r.items.length) return NONE;
  const start = model.getPositionAt(Math.min(r.from, model.getOffsetAt(position)));
  const range = start.lineNumber === position.lineNumber
    ? new monaco.Range(start.lineNumber, start.column, position.lineNumber, position.column)
    : new monaco.Range(position.lineNumber, model.getWordUntilPosition(position).startColumn, position.lineNumber, position.column);
  // A quoted name being typed ("us): Monaco matches what's in the range, its quote too.
  const quote = /^["`\[]/.test(model.getValueInRange(range)) ? model.getValueInRange(range)[0] : '';
  const ranked = Suggest.rank(r.items.map((i) => ({ ...i, weight: 3 })), r.typed, 200);
  const snippet = monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet;
  const rest = model.getLineContent(position.lineNumber).slice(position.column - 1);
  return {
    incomplete: true,
    suggestions: ranked.map((c) => suggestionOf({
      ...withSpace({ ...c, kind: c.kind === 'keyword' ? 'keyword' : undefined }, rest),
      where: c.description || undefined,
      kind: ENGINE_KINDS[c.kind] ?? SuggestKind.Text,
      filterText: quote + (c.filterText ?? c.label),
      insertTextRules: c.snippet ? snippet : undefined,
      documentation: c.documentation ? { value: c.documentation } : undefined,
      additionalTextEdits: c.edits?.map((e) => ({ range: rangeOf(model, e.from, e.to), text: e.text })),
      command: c.retrigger ? { id: 'editor.action.triggerSuggest', title: '' } : undefined,
    }, range)),
  };
}

// A package engine's description of a name under the pointer (a table's columns and links, a column's type).
monaco.languages.registerHoverProvider('*', {
  async provideHover(model, position, token) {
    const d = docOf(model);
    const engine = d && engineOf(model.getLanguageId());
    if (!engine?.hover) return null;
    const schema = await within(sqlSchemaOf(d.path), 1500, null);
    if (token.isCancellationRequested || model.isDisposed()) return null;
    try {
      const h = engine.hover(model.getValue(), model.getOffsetAt(position), schema, schema?.engine);
      return h ? { range: rangeOf(model, h.from, h.to), contents: [{ value: h.markdown }] } : null;
    } catch (err) { console.warn('completion engine', err); return null; }
  },
});

// A package engine's checks, as warnings under the words (a table the database hasn't, a column its table hasn't):
// half a second after typing stops.
const checkTimers = new WeakMap();
function checkSoon(model, ms = 500) {
  clearTimeout(checkTimers.get(model));
  checkTimers.set(model, setTimeout(() => checkNow(model), ms));
}
async function checkNow(model) {
  if (model.isDisposed()) return;
  const d = docOf(model);
  const engine = d && engineOf(model.getLanguageId());
  if (!engine?.check || model.getValueLength() > 400000) { monaco.editor.setModelMarkers(model, 'crew-engine', []); return; }
  const version = model.getVersionId();
  const schema = await within(sqlSchemaOf(d.path), 5000, null);
  if (model.isDisposed() || model.getVersionId() !== version) return;
  let found = [];
  try { found = engine.check(model.getValue(), schema, schema?.engine) ?? []; }
  catch (err) { console.warn('completion engine', err); }
  monaco.editor.setModelMarkers(model, 'crew-engine', found.slice(0, 300).map((x) => {
    const r = rangeOf(model, x.from, x.to);
    return { startLineNumber: r.startLineNumber, startColumn: r.startColumn, endLineNumber: r.endLineNumber, endColumn: r.endColumn, message: x.message, severity: monaco.MarkerSeverity.Warning, source: 'database' };
  }));
}
monaco.editor.onDidCreateModel((model) => {
  checkSoon(model, 800);
  model.onDidChangeContent(() => checkSoon(model));
  model.onDidChangeLanguage(() => checkSoon(model, 50));
});

/** The repo's classes and functions whose names match what's typed (Crew ranks them as its search does). */
function askNames(prefix) {
  return new Promise((resolve) => {
    const req = ++namesReq;
    namesWaiting.set(req, resolve);
    send({ type: 'names', req, prefix });
    setTimeout(() => { if (namesWaiting.delete(req)) resolve([]); }, 4000);
  });
}

/** Crew's answers kept a while, by what was asked: typing back and forth doesn't ask again. */
function remembered(cache, key, ask, ms) {
  const was = cache.get(key);
  if (was && performance.now() - was.at < ms) return was.answer;
  const answer = ask();
  cache.set(key, { at: performance.now(), answer });
  if (cache.size > 300) cache.delete(cache.keys().next().value);
  return answer;
}
const namesAsked = new Map();
const projectNames = (prefix) => remembered(namesAsked, prefix, () => askNames(prefix), 15000);

const modulesWaiting = new Map();
let modulesReq = 0;
const modulesAsked = new Map();

/** An imported project module's top-level names: Crew reads them from the first of these files the repo has. */
function moduleNames(files) {
  return remembered(modulesAsked, files.join('|'), () => new Promise((resolve) => {
    const req = ++modulesReq;
    modulesWaiting.set(req, resolve);
    send({ type: 'moduleNames', req, files });
    setTimeout(() => { if (modulesWaiting.delete(req)) resolve([]); }, 4000);
  }), 30000);
}

// A keyword picked at the end of a line takes the space that follows it (`return `, `import `, `SELECT `), as typing it
// would; not one that's mostly followed by something else (`else:`, `this.`, `true)`), nor mid-line.
const NO_SPACE = new Set(['else', 'try', 'finally', 'pass', 'break', 'continue', 'this', 'self', 'super', 'true', 'false', 'null', 'none',
  'undefined', 'nil', 'nan', 'default', 'end', 'begin', 'then']);
function withSpace(c, rest) {
  const keyword = c.kind === 'keyword' || c.kind === SuggestKind.Keyword;
  const text = c.insertText ?? c.label;
  if (!(keyword || c.space) || c.insertTextRules || c.snippet || rest.trim() !== '' || typeof text !== 'string' || / $/.test(text)) return c;
  // A package's own (c.space: a SQL keyword, table or join) knows; the rest are told by their words.
  if (keyword && !c.space && (!/^[A-Za-z_][\w ]*$/.test(text) || NO_SPACE.has(text.toLowerCase()))) return c;
  return { ...c, insertText: text + ' ' };
}

/** A ranked candidate as Monaco takes it: its file or class beside the name, in the list's order. */
function suggestionOf(c, range) {
  return {
    label: c.where ? { label: c.label, description: c.where } : c.label,
    kind: typeof c.kind === 'number' ? c.kind : KINDS[c.kind] ?? SuggestKind.Text,
    insertText: c.insertText ?? c.label,
    range: c.range ?? range,
    sortText: c.sortText,
    filterText: c.filterText,
    insertTextRules: c.insertTextRules,
    command: c.command,
    detail: c.detail,
    documentation: c.documentation,
    additionalTextEdits: c.additionalTextEdits,
    tags: c.tags,
  };
}

monaco.languages.registerCompletionItemProvider('*', {
  triggerCharacters: ['.', '>', ':', '<', '/', ' '],
  async provideCompletionItems(model, position, context, token) {
    const d = docOf(model);
    if (!d || inlineOpen()) return NONE;
    const lang = model.getLanguageId();
    // A space opens the list only where a package's engine says it should (after FROM, JOIN, ON …: below).
    const engine = engineOf(lang);
    if (context.triggerCharacter === ' ' && !engine) return NONE;
    const words = await wordsOfLanguage(lang);
    if (token.isCancellationRequested) return NONE;
    const line = model.getLineContent(position.lineNumber);
    const before = line.slice(0, position.column - 1);
    const byChar = context.triggerKind === monaco.languages.CompletionTriggerKind.TriggerCharacter;
    if (byChar && placeOf(model, position, words.syntax) !== 'code') return NONE;
    if (engine) {
      // The package's own suggestions only (a .sql file's tables, joins, columns, keywords): the file's words would
      // be noise beside them. Crew finds the file's tab by the page's key for it (its full path), not its repo path.
      const own = await engineSuggestions(engine, model, position, context, d.path, token);
      if (own) return own;
    }
    const at = Suggest.contextBefore(before, lang);
    if (!at) return NONE;
    // A trigger character asks for members (. -> ::), or a language service's names (HTML after <, CSS after :).
    if (byChar && !at.member && !(SERVICE_TRIGGERS[lang] ?? '').includes(context.triggerCharacter)) return NONE;
    const w = model.getWordUntilPosition(position);
    const typed = w.word;
    const range = new monaco.Range(position.lineNumber, w.startColumn, position.lineNumber, position.column);
    const offset = model.getOffsetAt(position);
    const path = (d.file?.path ?? d.path).replace(/\\/g, '/');

    const asking = [
      hasService(lang) ? within(serviceSuggestions(model, position, path, context, token), 1200, null) : null,
      !at.member && typed && PROJECT_LANGS.has(lang) ? within(projectNames(typed), 300, []) : null,
    ];
    const files = at.member && at.object ? Suggest.moduleFiles(model.getValue(), at.object, lang, path) : null;
    asking.push(files ? within(moduleNames(files), 600, []) : null);
    const [service, project, module] = await Promise.all(asking);
    if (token.isCancellationRequested || model.isDisposed()) return NONE;

    const scan = scanOf(model, words.syntax);
    const skip = scan.version === model.getAlternativeVersionId() ? 0 : 3; // an older read: the word typed may sit a little off
    const distance = (name) => {
      const n = scan.names.get(name);
      return n ? Suggest.nearest(n.at, offset, offset - typed.length, scan.starts, skip) : Infinity;
    };
    const candidates = [];
    for (const item of service?.items ?? []) {
      // An item replacing more than the word (HTML's <div, CSS's -webkit-) matches with what's typed from its start.
      const r = item.range?.insert ?? item.range;
      const own = r && r.startLineNumber === position.lineNumber && r.startColumn < w.startColumn ? before.slice(r.startColumn - 1) : undefined;
      candidates.push({ ...item, typed: own, weight: 3, distance: item.group === 0 ? distance(item.label) : undefined });
    }
    if (at.member) {
      if (!(service?.member && service.items.length)) {
        let own = [];
        if (lang === 'python' && /^[A-Za-z_]\w*$/.test(at.object)) own = Suggest.pythonMembers(model.getValue(), position.lineNumber - 1, at.object);
        else if (SCRIPT_LANGS.has(lang) && at.object === 'this') own = Suggest.jsMembers(model.getValue(), offset, words.syntax);
        for (const m of own) candidates.push({ label: m.name, kind: m.kind, group: m.inherited ? 1 : 0, where: m.owner, weight: 2 });
        for (const n of module ?? []) candidates.push({ label: n.name, kind: n.kind, group: 0, where: n.path, weight: 2 });
        if (!own.length && !module?.length) {
          // Nothing known about it: the names this file writes after the same name's dot, then after any dot.
          const used = scan.members.get(at.object.split(/\.|->|::/).pop());
          for (const name of used ?? []) candidates.push({ label: name, kind: scan.names.get(name)?.kind, group: 0, distance: distance(name) });
          for (const name of scan.after) if (!used?.has(name)) candidates.push({ label: name, kind: scan.names.get(name)?.kind, group: 1, distance: distance(name) });
        }
      }
    } else {
      for (const [name, n] of scan.names) {
        if (!n.bare || words.keywords.has(name) || !Suggest.matchClass(name, typed)) continue;
        const far = distance(name);
        if (far !== Infinity) candidates.push({ label: name, kind: n.kind, group: Suggest.GROUP.here, distance: far });
      }
      // Nothing typed (Ctrl+Space on its own): this file's names only, not every keyword and built-in there is.
      const importLine = lang === 'python' && /^\s*(?:from|import)\s/.test(line);
      if (typed && !importLine) {
        for (const k of words.keywords) candidates.push({ label: k, kind: 'keyword', group: Suggest.GROUP.keyword, weight: 1 });
        for (const b of words.builtins) {
          const kind = lang === 'python' ? (/^[A-Z]/.test(b) ? 'class' : 'function') : 'builtin';
          candidates.push({ label: b, kind, group: Suggest.GROUP.builtin, weight: 1 });
        }
      }
      for (const n of project ?? []) candidates.push({ label: n.name, kind: n.kind, group: Suggest.GROUP.project, where: n.path, weight: 2 });
    }
    const rest = line.slice(position.column - 1);
    const suggestions = Suggest.rank(candidates, typed).map((c) => suggestionOf(withSpace(c, rest), range));
    // Typing on asks again: the list narrows by our matching, and Crew's names depend on what's typed.
    return { suggestions, incomplete: true };
  },
});

// ---------------------------------------------------------------- where a Ctrl+click lands, lit

/*
 * The line a jump lands on (Ctrl+click to a definition or a usage) is lit, and the name on it, for a moment, so the eye
 * finds it: at once in the same file, once Crew has opened the other file for one there (reveal / the doc shown).
 */
const flashMarks = new Map(); // editor → its decorations
let flashTimer = 0;
let flashLine = null; // { ed, line }: the cursor leaving it puts the light out
let pendingFlash = null; // { path, range, at }: a jump to another file, lit when it shows

function flash(ed, range, name = null) {
  const model = ed?.getModel();
  if (!model || !range) return;
  const line = Math.min(Math.max(1, range.startLineNumber), model.getLineCount());
  const marks = [{ range: new monaco.Range(line, 1, line, 1), options: { isWholeLine: true, className: 'jump-line' } }];
  // Monaco hands the jump over as a point at the name's start: the name is the word there. One looked up in another
  // file is lit where the line has it (not at all when it doesn't: the line alone then).
  const at = name ? model.getLineContent(line).search(new RegExp(`\\b${name.replace(/[^\w$]/g, '')}\\b`)) : -1;
  const word = name ? (at >= 0 ? { startColumn: at + 1, endColumn: at + 1 + name.length } : null)
    : range.endLineNumber === range.startLineNumber && range.endColumn > range.startColumn
      ? { startColumn: range.startColumn, endColumn: range.endColumn }
      : model.getWordAtPosition({ lineNumber: line, column: Math.max(1, range.startColumn) });
  if (word) marks.push({ range: new monaco.Range(line, word.startColumn, line, word.endColumn), options: { inlineClassName: 'jump-word' } });
  for (const c of flashMarks.values()) c.clear();
  if (!flashMarks.has(ed)) {
    flashMarks.set(ed, ed.createDecorationsCollection());
    ed.onDidChangeCursorPosition((e) => { if (flashLine?.ed === ed && e.position.lineNumber !== flashLine.line) unflash(); });
    ed.onDidChangeModel(() => { if (flashLine?.ed === ed) unflash(); });
  }
  flashMarks.get(ed).set(marks);
  flashLine = { ed, line };
  clearTimeout(flashTimer);
  flashTimer = setTimeout(unflash, 2500);
}

function unflash() {
  clearTimeout(flashTimer);
  flashLine = null;
  for (const c of flashMarks.values()) c.clear();
}

/** The jump to another file waited for this one: it's lit now. */
function flashPending(ed, path) {
  const f = pendingFlash;
  if (!f || Date.now() - f.at > 8000) { pendingFlash = null; return; }
  if (f.path !== path) return;
  pendingFlash = null;
  flash(ed, f.range, f.name);
}

// ---------------------------------------------------------------- the AI group in the code editors' right-click menu

/*
 * Selected code: Optimize (in place, when the file can be changed), Validate and Explain (answered in a card under the
 * selection). Selected words (a Markdown or text file): Correct, Improve, Summarize. Crew runs them (TextAssistUi, the
 * Grammar and Git models in Settings → Models) and sends a new text back here, put in place as one undo step.
 */
const PROSE = new Set(['markdown', 'plaintext', 'restructuredtext']);
const ASSIST = [
  { id: 'correct', label: 'Correct', prose: true, replaces: true },
  { id: 'improve', label: 'Improve', prose: true, replaces: true },
  { id: 'summarize', label: 'Summarize', prose: true, replaces: true },
  { id: 'optimize', label: 'Optimize', prose: false, replaces: true },
  { id: 'validate', label: 'Validate', prose: false, replaces: false },
  { id: 'explain', label: 'Explain', prose: false, replaces: false },
];
// Above them, the ones that go to Ask AI's thread (spec 4): the selection as a chip in its box. Ask AI leaves
// the box to finish; Fix this and Write a test send at once. Named apart from the inline ones (Explain answers here).
const TO_THREAD = [
  { id: 'ask', label: 'Ask AI' },
  { id: 'fix', label: 'Fix this' },
  { id: 'test', label: 'Write a test' },
];
let assistReq = 0;
const assisting = new Map(); // req → { ed, model, range, text }: where a new text goes

function addAssist(ed) {
  const prose = ed.createContextKey('crewProse', false);
  const set = () => prose.set(PROSE.has(ed.getModel()?.getLanguageId() ?? ''));
  set();
  ed.onDidChangeModel(set);
  ed.onDidChangeModelLanguage(set);
  TO_THREAD.forEach((a, i) => ed.addAction({
    id: `crew.thread.${a.id}`,
    label: a.label,
    contextMenuGroupId: '0_ai',
    contextMenuOrder: i,
    precondition: 'editorHasSelection',
    run: () => askSelection(ed, a.id),
  }));
  ASSIST.forEach((a, i) => ed.addAction({
    id: `crew.assist.${a.id}`,
    label: a.label,
    contextMenuGroupId: '0_ai', // its own section, after Go to Definition, above Git Blame and Cut/Copy
    contextMenuOrder: TO_THREAD.length + i,
    precondition: `editorHasSelection && ${a.prose ? '' : '!'}crewProse${a.replaces ? ' && !editorReadonly' : ''}`,
    run: () => assist(ed, a),
  }));
}

function assist(ed, a) {
  const model = ed.getModel();
  const range = ed.getSelection();
  if (!model || !range || range.isEmpty()) return;
  const text = model.getValueInRange(range);
  // The card shows under the selection's end, in the page's coordinates.
  const end = ed.getScrolledVisiblePosition(range.getEndPosition());
  const box = ed.getDomNode().getBoundingClientRect();
  const x = Math.round(Math.min(Math.max(0, box.left + (end?.left ?? 0)), innerWidth - 40));
  const y = Math.round(Math.min(Math.max(0, box.top + (end ? end.top + end.height : 0) + 4), innerHeight - 40));
  const req = ++assistReq;
  if (a.replaces) assisting.set(req, { ed, model, range, text });
  send({ type: 'assist', req, action: a.id, text, language: model.getLanguageId(), x, y });
}

/** The selection to Ask AI's thread: its file (a diff's, or the open file's key), its lines and text. */
function askSelection(ed, action) {
  const model = ed.getModel();
  const range = ed.getSelection();
  if (!model || !range || range.isEmpty()) return;
  const own = docOf(model);
  const path = own ? own.path : currentPath;
  if (!path) return;
  // A selection ending at a line's start doesn't take that line.
  const to = range.endColumn === 1 && range.endLineNumber > range.startLineNumber ? range.endLineNumber - 1 : range.endLineNumber;
  send({
    type: 'askSelection', action, path, file: !!own, from: range.startLineNumber, to,
    text: model.getValueInRange(range), language: model.getLanguageId(),
  });
}

function assistPut(m) {
  const p = assisting.get(m.req);
  assisting.delete(m.req);
  if (!p) return;
  const { ed, model, range, text } = p;
  if (ed.getModel() !== model || model.getValueInRange(range) !== text) {
    send({ type: 'toast', text: 'The text changed meanwhile: select it again.', error: true });
    return;
  }
  const put = String(m.text).replace(/\r?\n/g, model.getEOL());
  ed.pushUndoStop();
  ed.executeEdits('crew-assist', [{ range, text: put, forceMoveMarkers: true }]);
  ed.pushUndoStop();
  const start = range.getStartPosition();
  ed.setSelection(monaco.Range.fromPositions(start, model.getPositionAt(model.getOffsetAt(start) + put.length))); // what changed
  ed.revealRangeInCenterIfOutsideViewport(ed.getSelection());
  ed.focus();
}
for (const ed of sides()) addAssist(ed);

// ---------------------------------------------------------------- Back and Forward (the mouse's thumb buttons)

/*
 * Where you were before a jump (Ctrl+click to a definition or a usage, a search result opened): the mouse's Back
 * button, or Ctrl+Alt+←, takes you back there, Forward (Ctrl+Alt+→) to where you jumped again, as in PyCharm. A spot is
 * the file, the side, the cursor and the scroll. One in another file opens that file again (Crew does: openFile), then
 * lands exactly where you were. A definition shown over the diff closes first.
 */
const backSpots = [];
const forwardSpots = [];
const MAX_SPOTS = 60;
let navEd = null;        // the editor last typed or clicked in
let pendingSpot = null;  // a spot in another file, gone back to once that file shows
let navReq = 0;

function docKey(model) {
  for (const [key, d] of docs) if (d.model === model) return key;
  return null;
}

/** Where the cursor and the scroll are in an editor now (null when it shows nothing to come back to). */
function spotOf(ed) {
  const model = ed?.getModel();
  const pos = ed?.getPosition();
  if (!model || !pos) return null;
  const at = { line: pos.lineNumber, col: pos.column, top: ed.getScrollTop() };
  if (ed === one) {
    const key = docKey(model);
    return key ? { ...at, view: 'doc', key, path: docs.get(key).file?.path ?? key } : null;
  }
  const left = ed === diff.getOriginalEditor();
  if (!left && ed !== diff.getModifiedEditor()) return null;
  return currentPath ? { ...at, view: 'diff', path: currentPath, left } : null;
}

const sameSpot = (a, b) => a && b && a.view === b.view && (a.key ?? a.path) === (b.key ?? b.path) && a.left === b.left && a.line === b.line;

/** Keeps where an editor is, before a jump from it. */
function remember(ed) {
  if (pendingSpot) return; // going Back or Forward: not a jump of its own
  const spot = spotOf(ed);
  if (!spot || sameSpot(spot, backSpots.at(-1))) return;
  backSpots.push(spot);
  if (backSpots.length > MAX_SPOTS) backSpots.shift();
  forwardSpots.length = 0;
}

function spotNow() {
  const shown = filesShown() ? one : navEd && navEd !== one ? navEd : diff.getModifiedEditor();
  return spotOf(shown);
}

/** The cursor and the scroll put back, in the editor the spot is in (it shows the spot's file). */
function land(spot) {
  const ed = spot.view === 'doc' ? one : spot.left ? diff.getOriginalEditor() : diff.getModifiedEditor();
  const model = ed?.getModel();
  if (!model) return;
  const line = Math.min(Math.max(1, spot.line), model.getLineCount());
  ed.setPosition({ lineNumber: line, column: Math.min(spot.col, model.getLineMaxColumn(line)) });
  ed.setScrollTop(spot.top, monaco.editor.ScrollType.Immediate);
  ed.focus();
}

/** Whether the spot's file is the one on screen. */
function showing(spot) {
  if (spot.view === 'doc') return !!one && docOn === spot.key && one.getModel() === docs.get(spot.key)?.model;
  return spot.path === currentPath;
}

function goTo(spot) {
  if (showing(spot)) { land(spot); return; }
  // Another file: Crew opens it (as Ctrl+click does), and the spot is taken once it shows (reveal / showDoc).
  pendingSpot = { ...spot, req: ++navReq };
  const req = navReq;
  send({ type: 'openFile', path: spot.path, line: spot.line });
  setTimeout(() => { if (pendingSpot?.req === req) pendingSpot = null; }, 8000); // the file couldn't open
}

/** The file the spot waited for is on screen: it lands there. True when it did. */
function landPending(view, key) {
  const spot = pendingSpot;
  if (!spot || spot.view !== view || (spot.key ?? spot.path) !== key) return false;
  pendingSpot = null;
  land(spot);
  return true;
}

function goBack() {
  if (closePeek()) return;
  const to = backSpots.pop();
  if (!to) return;
  const here = spotNow();
  if (here && !sameSpot(here, to)) forwardSpots.push(here);
  goTo(to);
}

function goForward() {
  const to = forwardSpots.pop();
  if (!to) return;
  const here = spotNow();
  if (here && !sameSpot(here, to)) backSpots.push(here);
  goTo(to);
}

for (const ed of sides()) ed.onDidFocusEditorText(() => { navEd = ed; });

// The mouse's thumb buttons: Back and Forward here, never the browser's own (it would leave the page).
window.addEventListener('mousedown', (e) => { if (e.button === 3 || e.button === 4) e.preventDefault(); }, true);
window.addEventListener('mouseup', (e) => {
  if (e.button !== 3 && e.button !== 4) return;
  e.preventDefault();
  e.stopPropagation();
  if (e.button === 3) goBack(); else goForward();
}, true);

let peekEditor = null;
const peekMarks = [];

function showPeek(uri, line, info) {
  const model = monaco.editor.getModel(uri);
  if (!model) return;
  if (!peekEditor) {
    peekEditor = monaco.editor.create($('peekEditor'), {
      readOnly: true, domReadOnly: true, automaticLayout: true, minimap: { enabled: false }, scrollBeyondLastLine: false,
      glyphMargin: false, folding: false, lineNumbersMinChars: 4, lineDecorationsWidth: 6, renderLineHighlight: 'none',
      fontFamily: CODE_FONT, disableLayerHinting: true, fontSize, occurrencesHighlight: 'off', selectionHighlight: true,
      stickyScroll: { enabled: false }, fixedOverflowWidgets: true, wordWrap: 'on',
      scrollbar: { verticalScrollbarSize: 12, horizontalScrollbarSize: 12, useShadows: false },
      readOnlyMessage: { value: 'Read-only: the file as the branch has it.' },
    });
    peekMarks.push(peekEditor.createDecorationsCollection());
  }
  peekEditor.updateOptions({ fontSize });
  peekEditor.setModel(model);
  peekMarks[0].set([{ range: new monaco.Range(line, 1, line, 1), options: { isWholeLine: true, className: 'def-line' } }]);
  $('peekFrom').textContent = currentPath.slice(currentPath.lastIndexOf('/') + 1);
  $('peekTitle').textContent = `${info.kind} of ${info.name}`;
  $('peekChip').textContent = info.inDiff ? 'base version' : 'not in this diff';
  $('peekWhere').textContent = info.where + ' · read-only';
  $('peekPath').textContent = info.path;
  $('peek').hidden = false;
  peekEditor.layout();
  peekEditor.revealLineInCenter(line, monaco.editor.ScrollType.Immediate);
  peekEditor.setPosition({ lineNumber: line, column: 1 });
  peekEditor.focus();
}

function closePeek() {
  if ($('peek').hidden) return false;
  $('peek').hidden = true;
  diff.getModifiedEditor().focus();
  return true;
}
$('peekBack').onclick = closePeek;

// ---------------------------------------------------------------- review threads

/** Thread key → its zone: the card under its line, on the base's side (left) or the branch's. */
const zones = new Map();
let pendingThreads = [];
const lineMarks = new Map(); // editor → decorations collection

// A card under a line (a thread, a comment being written, a conflict's lines before) stays where it is when the code
// scrolls sideways, as wide as the view: Monaco moves a zone with the code, as wide as the longest line.
const pinned = new Map(); // editor → the cards' zone nodes
function pin(ed, node) {
  if (!pinned.has(ed)) pinned.set(ed, new Set());
  pinned.get(ed).add(node);
  place(ed, node);
}
function place(ed, node) {
  const info = ed.getLayoutInfo();
  node.style.width = Math.max(200, info.contentWidth - info.verticalScrollbarWidth) + 'px';
  node.style.transform = `translateX(${ed.getScrollLeft()}px)`;
}
for (const ed of sides()) {
  const all = () => {
    for (const node of pinned.get(ed) ?? []) {
      if (node.isConnected) place(ed, node);
      else pinned.get(ed).delete(node); // its zone was removed
    }
  };
  ed.onDidScrollChange((e) => { if (e.scrollLeftChanged) all(); });
  ed.onDidLayoutChange(all);
}

function clearZones() {
  for (const key of [...zones.keys()]) removeZone(key);
  for (const key of [...drafts.keys()]) removeDraft(key);
  for (const c of lineMarks.values()) c.clear();
}

function removeZone(key) {
  const z = zones.get(key);
  if (!z) return;
  z.observer.disconnect();
  z.ed.changeViewZones((a) => a.removeZone(z.id));
  zones.delete(key);
}

/** Shows these threads: new and changed ones get a card, gone ones lose theirs; others (and replies being typed) stay. */
function setThreads(list) {
  const keep = new Set();
  for (const t of list) {
    keep.add(t.key);
    const z = zones.get(t.key);
    if (z && z.sig === t.sig) continue;
    removeZone(t.key);
    addZone(t);
  }
  for (const key of [...zones.keys()]) if (!keep.has(key)) removeZone(key);
  markLines(list);
}

function addZone(t) {
  const ed = t.left ? diff.getOriginalEditor() : diff.getModifiedEditor();
  const lines = ed.getModel()?.getLineCount() ?? 0;
  if (lines === 0) return;
  const node = document.createElement('div');
  node.className = 'zone';
  // Monaco captures the pointer on a mouse down (to select code), and the card's buttons would never get their
  // click: its presses stay in the card. Scrolling with the wheel still reaches the editor.
  for (const type of ['pointerdown', 'mousedown', 'contextmenu']) node.addEventListener(type, (e) => e.stopPropagation());
  const card = threadCard(t);
  node.appendChild(card);
  // Measured at the text's width before it goes in, so the lines below don't jump when it first shows.
  const probe = $('probe');
  const info = ed.getLayoutInfo();
  probe.style.width = Math.max(200, info.contentWidth - info.verticalScrollbarWidth) + 'px';
  probe.appendChild(node);
  const zone = { afterLineNumber: Math.min(Math.max(1, t.line), lines), heightInPx: card.offsetHeight + PAD, domNode: node, suppressMouseDown: true };
  probe.removeChild(node);
  const z = { key: t.key, sig: t.sig, ed, zone, id: null, observer: null };
  ed.changeViewZones((a) => { z.id = a.addZone(zone); });
  pin(ed, node);
  // Its height follows the card: a reply box opening, a resolved thread unfolding, the window's width.
  z.observer = new ResizeObserver(() => {
    const h = card.offsetHeight;
    if (h === 0 || Math.abs(h + PAD - zone.heightInPx) < 0.5) return;
    zone.heightInPx = h + PAD;
    ed.changeViewZones((a) => a.layoutZone(z.id));
  });
  z.observer.observe(card);
  zones.set(t.key, z);
}

/** A line with a thread is framed (blue while open), with a comment mark in the margin. */
function markLines(list) {
  for (const ed of sides()) {
    const left = ed === diff.getOriginalEditor();
    const lines = ed.getModel()?.getLineCount() ?? 0;
    const marks = list.filter((t) => t.left === left && lines > 0).map((t) => {
      const line = Math.min(Math.max(1, t.line), lines);
      return {
        range: new monaco.Range(line, 1, line, 1),
        options: {
          isWholeLine: true,
          className: t.resolved ? 'thread-line' : 'thread-line open',
          glyphMarginClassName: 'thread-mark codicon codicon-comment' + (t.resolved ? '' : ' open'),
        },
      };
    });
    if (!lineMarks.has(ed)) lineMarks.set(ed, ed.createDecorationsCollection());
    lineMarks.get(ed).set(marks);
  }
}

function el(tag, cls, text) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text != null) e.textContent = text;
  return e;
}

// Crew AI's swirl, as WindowHelpers.AiIcon draws it: seven round-ended arms bending the same way out of the middle.
const SWIRL = (() => {
  const f = (v) => +v.toFixed(3);
  let d = '';
  for (let i = 0; i < 7; i++) {
    const a = (i * 2 * Math.PI) / 7 - Math.PI / 2;
    const at = (r, turn) => `${f(8 + Math.cos(a + turn) * r)},${f(8 + Math.sin(a + turn) * r)}`;
    d += `M${at(1.467, 0)} Q${at(4.333, -0.1)} ${at(6.4, 0.55)} `;
  }
  return `<svg viewBox="0 0 16 16" aria-hidden="true"><path fill="none" stroke="currentColor" stroke-width="1.667" stroke-linecap="round" d="${d}"/></svg>`;
})();

function avatar(n, size) {
  const a = el('div', 'avatar');
  a.style.width = a.style.height = size + 'px';
  if (n.claude) {
    a.classList.add('claude');
    a.innerHTML = SWIRL; // a constant, not comment text
  } else {
    a.style.background = n.color;
    a.style.fontSize = size * 0.48 + 'px';
    a.textContent = (n.author || '?')[0].toUpperCase();
  }
  return a;
}

function chip(text, color) {
  const c = el('span', 'chip', text);
  c.style.color = color;
  c.style.background = tint(color);
  return c;
}

/** A status colour as a soft fill (Theme.Soft): more see-through on light themes. */
function tint(hex) {
  // Faint, so the code on a changed line stays readable: the changed text's own tint adds to it (a new line gets both).
  // ~8% dark, ~7% light: with the changed text's tint on top a whole new block stays near 20%, not 30%.
  return hex + (themeData?.dark === false ? '12' : '14');
}

/** Comment text with `code` in the code font. */
function body(text) {
  const b = el('div', 'body');
  text.split('`').forEach((part, i) => {
    if (part.length === 0) return;
    b.appendChild(i % 2 === 1 ? el('code', null, part) : document.createTextNode(part));
  });
  return b;
}

/**
 * What to do about one of Claude's review comments (or the question it asks), on a line of its own under the
 * explanation, with its icon and label: the part a reader acts on stands out.
 */
function advice(words, label) {
  const question = label === 'Question';
  const box = el('div', 'advice' + (question ? ' ask' : ''));
  box.appendChild(el('span', 'codicon codicon-' + (question ? 'question' : 'lightbulb')));
  const text = el('div', 'advice-text');
  text.append(el('div', 'advice-label', label), body(words));
  box.appendChild(text);
  return box;
}

/** A comment in a thread; <c>onEdit</c> (for one of your own) gets an Edit button at the end of its line. */
function note(n, first, onEdit) {
  const row = el('div', 'note');
  row.appendChild(avatar(n, 26));
  const text = el('div', 'text');
  const head = el('div', 'head');
  head.appendChild(el('span', 'who', n.claude ? 'Crew AI' : n.author));
  head.appendChild(el('span', 'when', n.when));
  if (first && n.claude && n.severity) head.appendChild(chip(n.severity.label, n.severity.color));
  text.appendChild(head);
  const shown = body(n.text);
  text.appendChild(shown);
  if (n.advice) text.appendChild(advice(n.advice, n.adviceLabel));
  if (onEdit) {
    const edit = button('Edit', 'edit');
    edit.classList.add('edit');
    edit.setAttribute('aria-label', 'Edit your comment');
    edit.onclick = () => onEdit({ text, shown, edit });
    head.appendChild(edit);
  }
  row.appendChild(text);
  return row;
}

/**
 * Edit on one of your own comments: its text in the comment box, in place of the comment. Save (or Ctrl+Enter) sends
 * it to Crew, which saves it on the pull request (or in Crew) and draws the card again; Cancel or Escape puts it back.
 */
function editNote(t, index, n, { text, shown, edit }) {
  const c = composeBox({
    key: t.key,
    placeholder: 'Your comment',
    label: 'Edit your comment',
    primary: button('Save', 'check', true),
    initial: n.text,
    onSend: (value) => (value === n.text.trim() ? close() : send({ type: 'edit', thread: t.key, note: index, text: value })),
    onClose: () => close(),
  });
  const close = () => {
    if (c.editor.parentNode === text) text.replaceChild(shown, c.editor);
    edit.hidden = false;
  };
  edit.hidden = true;
  text.replaceChild(c.editor, shown);
  c.grow();
  c.box.focus();
  c.box.setSelectionRange(c.box.value.length, c.box.value.length);
}

function button(label, icon, primary) {
  const b = el('button', primary ? 'btn primary' : 'btn');
  if (icon) b.appendChild(el('span', 'codicon codicon-' + icon));
  b.appendChild(el('span', null, label));
  return b;
}

/**
 * A thread as in IntelliJ: the comments, then Reply and Resolve. Resolved, it folds to one line ("Resolved by …")
 * that opens on click. Claude's comments still being posted are dimmed, without actions.
 */
function threadCard(t) {
  const card = el('div', 'thread' + (t.resolved ? ' resolved' : '') + (t.pending ? ' pending' : ''));
  const first = t.notes[0];
  card.setAttribute('role', 'group');
  card.setAttribute('aria-label', `${first.claude ? 'Crew AI' : first.author}, line ${t.line}${t.resolved ? ', resolved' : ''}`);
  const notes = el('div', 'notes');
  const editable = !t.pending && !t.thinking;
  t.notes.forEach((n, i) => notes.appendChild(note(n, i === 0, n.mine && editable ? (at) => editNote(t, i, n, at) : null)));

  if (t.resolved) {
    const line = el('button', 'fold');
    line.appendChild(avatar(first, 20));
    line.appendChild(el('span', 'who dim', first.claude ? 'Crew AI' : first.author));
    if (first.claude && first.severity) line.appendChild(chip(first.severity.label, first.severity.color));
    line.appendChild(chip(t.resolvedBy ? `Resolved by ${t.resolvedBy}` : 'Resolved', themeData?.success ?? '#6AAB73'));
    const chevron = el('span', 'codicon codicon-chevron-down chevron');
    line.appendChild(chevron);
    line.setAttribute('aria-expanded', 'false');
    notes.hidden = true;
    line.onclick = () => {
      notes.hidden = !notes.hidden;
      chevron.className = 'codicon chevron codicon-chevron-' + (notes.hidden ? 'down' : 'up');
      line.setAttribute('aria-expanded', String(!notes.hidden));
    };
    card.appendChild(line);
    card.appendChild(notes);
    return card;
  }

  card.appendChild(notes);
  if (t.pending) return card;

  // Claude answering (Discuss): a placeholder note until its answer is in the thread.
  if (t.thinking) {
    const row = el('div', 'note thinking');
    row.appendChild(avatar({ claude: true }, 26));
    const text = el('div', 'text');
    const head = el('div', 'head');
    head.append(el('span', 'who', 'Crew AI'), el('span', 'when', t.thinking));
    text.appendChild(head);
    for (const w of [90, 75, 50]) { const b = el('div', 'bone'); b.style.width = w + '%'; text.appendChild(b); }
    row.appendChild(text);
    notes.appendChild(row);
    return card;
  }

  const actions = el('div', 'actions');
  const discuss = button('Discuss', 'sparkle');
  const reply = button('Reply', 'reply');
  const resolve = button('Resolve', 'check');
  actions.append(discuss, reply, resolve);
  card.appendChild(actions);

  resolve.onclick = () => {
    discuss.disabled = reply.disabled = resolve.disabled = true;
    failed.set(t.key, () => { discuss.disabled = reply.disabled = resolve.disabled = false; });
    send({ type: 'resolve', thread: t.key });
  };

  // Reply posts a comment; Discuss posts it, then Crew AI answers in the thread.
  reply.onclick = () => compose(false);
  discuss.onclick = () => compose(true);
  const compose = (withClaude) => {
    const c = composeBox({
      key: t.key,
      placeholder: withClaude
        ? 'Answer Crew AI, or ask it about this code'
        : t.local ? 'Reply (kept in Crew: no pull request)' : 'Reply on the pull request',
      label: withClaude ? 'Message to Crew AI' : 'Reply',
      primary: withClaude ? button('Send to Crew AI', 'sparkle', true) : button('Comment', 'send', true),
      hint: withClaude ? (t.local ? 'Kept in Crew; Crew AI answers here' : 'Posts your reply, then Crew AI answers') : null,
      onSend: (text) => send({ type: withClaude ? 'discuss' : 'reply', thread: t.key, text }),
      onClose: () => card.replaceChild(actions, c.editor),
    });
    card.replaceChild(c.editor, actions);
    c.box.focus();
  };
  return card;
}

/**
 * The box a comment is written in: Reply, Discuss, Edit (with the comment's text, <c>initial</c>) and a new comment on
 * lines. It grows with the text, @ suggests people (asked of Crew by key), Ctrl+Enter sends, Escape closes. A send Crew
 * refuses gives the box back (failed).
 */
function composeBox({ key, placeholder, label, primary, hint, initial, onSend, onClose }) {
  const editor = el('div', 'reply');
  const box = el('textarea');
  box.placeholder = placeholder;
  box.setAttribute('aria-label', label);
  box.value = initial ?? '';
  const people = el('div', 'people');
  people.setAttribute('role', 'listbox');
  people.hidden = true;
  const row = el('div', 'buttons');
  const comment = primary;
  const cancel = button('Cancel');
  comment.disabled = box.value.trim().length === 0;
  row.append(comment, cancel);
  if (hint) row.appendChild(el('span', 'hint', hint));
  editor.append(box, people, row);

  const close = () => onClose();
  const post = () => {
    const text = box.value.trim();
    if (!text) return;
    comment.disabled = box.disabled = true;
    failed.set(key, () => { comment.disabled = box.disabled = false; box.focus(); });
    onSend(text);
  };
  const grow = () => { box.style.height = 'auto'; box.style.height = Math.min(220, Math.max(64, box.scrollHeight)) + 'px'; };
  // @ suggests the thread's people, then the repo's on GitHub (asked of Crew: PrComments.Suggest).
  let picks = [], picked = 0, asked = 0;
  const mentionAt = () => /(^|\s)@([\w-]*)$/.exec(box.value.slice(0, box.selectionStart));
  const showPeople = () => {
    people.replaceChildren(...picks.map((login, i) => {
      const p = el('div', 'person' + (i === picked ? ' on' : ''), '@' + login);
      p.setAttribute('role', 'option');
      p.onmousedown = (e) => { e.preventDefault(); choose(i); };
      return p;
    }));
    people.hidden = picks.length === 0;
  };
  const choose = (i) => {
    const m = mentionAt();
    if (!m) return;
    const end = box.selectionStart, start = end - m[2].length - 1;
    box.setRangeText('@' + picks[i] + ' ', start, end, 'end');
    picks = [];
    showPeople();
    box.dispatchEvent(new Event('input'));
  };
  mentionReplies.set(key, (req, list) => {
    if (req !== asked) return;
    picks = list;
    picked = 0;
    showPeople();
  });

  box.oninput = () => {
    comment.disabled = box.value.trim().length === 0;
    grow();
    const m = mentionAt();
    if (m) send({ type: 'mention', thread: key, partial: m[2], req: ++asked });
    else if (picks.length) { picks = []; showPeople(); }
  };
  box.onkeydown = (e) => {
    e.stopPropagation(); // typing here never reaches the editor or the page's keys
    if (picks.length && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) {
      picked = (picked + (e.key === 'ArrowDown' ? 1 : picks.length - 1)) % picks.length;
      showPeople();
      e.preventDefault();
    } else if (picks.length && (e.key === 'Enter' || e.key === 'Tab') && !e.ctrlKey) {
      choose(picked);
      e.preventDefault();
    } else if (e.key === 'Escape') {
      if (picks.length) { picks = []; showPeople(); } else close();
      e.preventDefault();
    } else if (e.key === 'Enter' && e.ctrlKey) {
      post(); // Ctrl+Enter sends, as on GitHub
      e.preventDefault();
    } else if (e.key === 'Enter' && e.altKey) {
      textFixes(box); // Alt+Enter: spelling fixes for the word at the caret
      e.preventDefault();
    }
  };
  box.onblur = () => setTimeout(() => { picks = []; showPeople(); }, 150);
  comment.onclick = post;
  cancel.onclick = close;
  return { editor, box, grow };
}

// ---------------------------------------------------------------- your own comments (design C1-C3)

/** Crew can post on this diff's pull request: a + shows in the gutter of the line under the pointer. */
let commentable = false;
/** Comments being written, by key ("new:L:12"): their zones, kept apart from the threads' (a threads update leaves them). */
const drafts = new Map();
const addMarks = new Map(); // editor → the + (and a dragged range)
let drag = null; // { ed, start, line } while the + is held and dragged down the gutter

function setCommentable(on) {
  commentable = !!on;
  if (!commentable) for (const c of addMarks.values()) c.clear();
}

function hasThread(ed, line) {
  const left = ed === diff.getOriginalEditor();
  return pendingThreads.some((t) => t.left === left && t.line === line);
}

function showAdd(ed, line, from) {
  if (!addMarks.has(ed)) addMarks.set(ed, ed.createDecorationsCollection());
  for (const [other, c] of addMarks) if (other !== ed) c.clear();
  const marks = [];
  const [a, b] = from ? [Math.min(from, line), Math.max(from, line)] : [line, line];
  if (from) marks.push({ range: new monaco.Range(a, 1, b, 1), options: { isWholeLine: true, className: 'comment-range' } });
  if (!hasThread(ed, line) || from) marks.push({ range: new monaco.Range(line, 1, line, 1), options: { glyphMarginClassName: 'add-comment codicon codicon-add' } });
  addMarks.get(ed).set(marks);
}

for (const ed of sides()) {
  const lineOf = (e) => e.target?.position?.lineNumber ?? 0;
  ed.onMouseMove((e) => {
    if (!commentable) return;
    const line = lineOf(e);
    if (drag && drag.ed === ed) { if (line) { drag.line = line; showAdd(ed, line, drag.start); } return; }
    if (line) showAdd(ed, line, 0);
  });
  ed.onMouseLeave(() => { if (!drag) addMarks.get(ed)?.clear(); });
  ed.onMouseDown((e) => {
    if (!commentable || e.target.type !== monaco.editor.MouseTargetType.GUTTER_GLYPH_MARGIN) return;
    if (!e.target.element?.classList.contains('add-comment')) return;
    const line = lineOf(e);
    if (line) drag = { ed, start: line, line };
  });
}
window.addEventListener('mouseup', () => {
  if (!drag) return;
  const { ed, start, line } = drag;
  drag = null;
  addMarks.get(ed)?.clear();
  newComment(ed, Math.min(start, line), Math.max(start, line));
});

/** The box for a comment on lines start..end, under the last one (design C2). */
function newComment(ed, start, end) {
  const left = ed === diff.getOriginalEditor();
  const key = `new:${left ? 'L' : 'R'}:${end}`;
  if (drafts.has(key)) { drafts.get(key).box.focus(); return; }
  const lines = ed.getModel()?.getLineCount() ?? 0;
  if (lines === 0) return;
  const node = el('div', 'zone');
  for (const type of ['pointerdown', 'mousedown', 'contextmenu']) node.addEventListener(type, (e) => e.stopPropagation());
  const card = el('div', 'thread draft');
  const head = el('div', 'head');
  head.append(avatar({ author: 'You', color: themeData?.accent ?? '#c2410c' }, 26), el('span', 'who', 'Your comment'),
    el('span', 'when', start === end ? `on line ${end}` : `on lines ${start}\u2013${end}`));
  const c = composeBox({
    key,
    placeholder: toThread ? 'What should AI change here?' : 'Comment on the pull request',
    label: 'Comment',
    primary: toThread ? button('Comment', 'sparkle', true) : button('Comment', 'send', true),
    hint: toThread ? 'Waits in the thread until you send it \u00b7 Ctrl+Enter' : 'Posts on the pull request \u00b7 @ to mention \u00b7 Ctrl+Enter',
    onSend: (text) => send({ type: 'comment', key, left, start, line: end, text }),
    onClose: () => removeDraft(key),
  });
  card.append(head, c.editor);
  node.appendChild(card);
  const zone = { afterLineNumber: Math.min(Math.max(1, end), lines), heightInPx: 190, domNode: node, suppressMouseDown: true };
  const d = { ed, zone, id: null, observer: null, box: c.box };
  ed.changeViewZones((a) => { d.id = a.addZone(zone); });
  pin(ed, node);
  d.observer = new ResizeObserver(() => {
    const h = card.offsetHeight;
    if (h === 0 || Math.abs(h + PAD - zone.heightInPx) < 0.5) return;
    zone.heightInPx = h + PAD;
    ed.changeViewZones((a) => a.layoutZone(d.id));
  });
  d.observer.observe(card);
  drafts.set(key, d);
  c.box.focus();
}

function removeDraft(key) {
  const d = drafts.get(key);
  if (!d) return;
  d.observer.disconnect();
  d.ed.changeViewZones((a) => a.removeZone(d.id));
  drafts.delete(key);
}

/** A reply or resolve that GitHub refused: its buttons work again (Crew shows the error). */
const failed = new Map();

// ---------------------------------------------------------------- reviewing Claude's change: Keep or Drop each hunk

/**
 * A change Ask AI made, shown for review (Crew's message), or null: the hunks of this file marked to drop (their
 * keys), and how many are marked in all the change's files. Each hunk gets a bar over it, Keep · Drop; nothing changes
 * until Drop N hunks at the foot, which Crew makes into one new commit taking those back.
 */
let review = null;
/** Comments here go to Ask AI's thread (the Git tab), not to a pull request. */
let toThread = false;
const hunkZones = []; // { id, node }
let hunkDim = null; // the dropped hunks' lines, dimmed
const hunkKey = (c) => [c.originalStartLineNumber, c.originalEndLineNumber, c.modifiedStartLineNumber, c.modifiedEndLineNumber].join(',');

function setReview(r) {
  review = r ? { dropped: new Set(r.dropped ?? []), count: r.count | 0 } : null;
  clearHunks();
  showDropBar();
}

function clearHunks() {
  const ed = diff.getModifiedEditor();
  if (hunkZones.length) ed.changeViewZones((a) => { for (const z of hunkZones) a.removeZone(z.id); });
  hunkZones.length = 0;
  hunkDim?.clear();
}

/** A bar over each change of the file, once Monaco has worked the changes out (and again when it does it over). */
function drawHunks() {
  clearHunks();
  if (!review) return;
  const ed = diff.getModifiedEditor();
  const all = changes();
  ed.changeViewZones((a) => {
    all.forEach((c, i) => {
      const node = hunkBar(c, i, all.length);
      // Over the hunk's first line; lines that went have none on this side: over the line after where they were.
      const after = c.modifiedEndLineNumber === 0 ? c.modifiedStartLineNumber : c.modifiedStartLineNumber - 1;
      hunkZones.push({ id: a.addZone({ afterLineNumber: after, heightInPx: 34, domNode: node, suppressMouseDown: true }), node });
    });
  });
  for (const z of hunkZones) pin(ed, z.node);
  dimDropped();
}

function dimDropped() {
  const ed = diff.getModifiedEditor();
  hunkDim ??= ed.createDecorationsCollection();
  hunkDim.set(changes().filter((c) => c.modifiedEndLineNumber > 0 && review?.dropped.has(hunkKey(c))).map((c) => ({
    range: new monaco.Range(c.modifiedStartLineNumber, 1, c.modifiedEndLineNumber, 1),
    options: { isWholeLine: true, inlineClassName: 'hunk-dropped' },
  })));
}

function hunkBar(c, i, n) {
  const key = hunkKey(c);
  const node = el('div', 'zone hunk-zone');
  for (const type of ['pointerdown', 'mousedown', 'contextmenu']) node.addEventListener(type, (e) => e.stopPropagation());
  const bar = el('div', 'hunk-bar');
  const [a, b] = [c.modifiedStartLineNumber, c.modifiedEndLineNumber];
  const lines = b === 0 ? `Lines removed after ${a}` : a === b ? `Line ${a}` : `Lines ${a}\u2013${b}`;
  const state = el('span', 'hunk-state', 'To drop');
  bar.append(el('span', 'hunk-count', `${i + 1} of ${n}`), el('span', 'hunk-lines', lines), state);
  const seg = el('div', 'seg');
  seg.setAttribute('role', 'radiogroup');
  seg.setAttribute('aria-label', `Hunk ${i + 1}, ${lines}`);
  const keep = el('button', 'seg-b', 'Keep');
  const drop = el('button', 'seg-b', 'Drop');
  for (const x of [keep, drop]) x.setAttribute('role', 'radio');
  const paint = () => {
    const d = review?.dropped.has(key) ?? false;
    bar.classList.toggle('dropped', d);
    state.hidden = !d;
    keep.classList.toggle('on', !d);
    drop.classList.toggle('on', d);
    keep.setAttribute('aria-checked', String(!d));
    drop.setAttribute('aria-checked', String(d));
  };
  const pick = (d) => {
    if (!review || review.dropped.has(key) === d) return;
    if (d) review.dropped.add(key); else review.dropped.delete(key);
    paint();
    dimDropped();
    send({ type: 'hunk', path: currentPath, hunk: [c.originalStartLineNumber, c.originalEndLineNumber, a, b], drop: d });
  };
  keep.onclick = () => pick(false);
  drop.onclick = () => pick(true);
  seg.append(keep, drop);
  bar.appendChild(seg);
  node.appendChild(bar);
  paint();
  return node;
}

/** The foot of the diff while hunks are marked: how many, and Drop, which Crew turns into one commit. */
function showDropBar() {
  const n = review?.count ?? 0;
  $('dropBar').hidden = n === 0;
  if (n === 0) return;
  const s = n === 1 ? '' : 's';
  $('dropText').textContent = `${n} hunk${s} to drop \u00b7 lands as one revert commit`;
  $('dropGo').lastChild.textContent = `Drop ${n} hunk${s}`;
  $('dropGo').disabled = false;
}
$('dropGo').onclick = () => {
  $('dropGo').disabled = true; // until Crew answers: done (the file again) or failed (the count again)
  send({ type: 'dropHunks' });
};

// ---------------------------------------------------------------- a pull request's conflicts: the lines before

/** The conflict shown (Crew's message), or null for an ordinary diff. */
let conflict = null;
/** Each conflict's two "before" blocks: { ed, id, zone, card }. */
const beforeZones = [];
const newMarks = new Map(); // editor → decorations collection: a side's own new lines

function clearConflict() {
  for (const z of beforeZones) {
    z.observer?.disconnect();
    z.ed.changeViewZones((a) => a.removeZone(z.id));
  }
  beforeZones.length = 0;
  for (const c of newMarks.values()) c.clear();
}

/**
 * A pull request's conflicts (Crew sends each one's place on both sides, the lines there when the branch left the
 * base branch, and what each side did to them). Two sides alone can't say who did what: a line only dev has may be
 * dev's addition or the branch's deletion. So above each conflict, on both sides, the lines as they were then, crossed
 * out where that side took them out, with what the side did ("dev added 2 lines"); a side's own new lines get a bar in
 * the margin. The sides' differences take one conflict colour: red and green would say "removed" and "added".
 */
function setConflict(c) {
  clearConflict();
  const was = conflict !== null;
  conflict = c;
  if (was !== (c !== null) && themeData) setTheme(themeData);
  if (!c) return;
  const [o, m] = sides();
  c.spots.forEach((spot, i) => {
    if (spot.hasBefore !== false) {
      levelled([
        beforeZone(o, spot.left, c.leftName, spot.before, c),
        beforeZone(m, spot.right, c.rightName, spot.before, c),
      ]);
    }
    // A local resolve: under the conflict, Crew AI's resolution and the decision; a spacer keeps the other side level.
    if (spot.decide) levelled([decideZone(m, spot, i, c.spots.length), spacerZone(o, spot.left)]);
  });
  for (const [ed, side] of [[o, 'left'], [m, 'right']]) {
    const lines = ed.getModel()?.getLineCount() ?? 0;
    const marks = c.spots.flatMap((s) => s[side].added)
      .filter((n) => n >= 1 && n <= lines)
      .map((n) => ({ range: new monaco.Range(n, 1, n, 1), options: { isWholeLine: true, linesDecorationsClassName: 'conflict-new' } }));
    if (!newMarks.has(ed)) newMarks.set(ed, ed.createDecorationsCollection());
    newMarks.get(ed).set(marks);
  }
}

/** Blocks on both sides as tall as the tallest (a narrower side wraps more), so the two sides stay level. */
function levelled(pair) {
  pair = pair.filter(Boolean);
  const level = () => {
    const h = Math.max(...pair.map((z) => z.card.offsetHeight));
    if (h === 0) return;
    for (const z of pair) {
      if (Math.abs(z.zone.heightInPx - (h + BEFORE_PAD)) < 0.5) continue;
      z.zone.heightInPx = h + BEFORE_PAD;
      z.ed.changeViewZones((a) => a.layoutZone(z.id));
    }
  };
  level();
  for (const z of pair) {
    z.observer = new ResizeObserver(level);
    z.observer.observe(z.card);
    beforeZones.push(z);
  }
}

const BEFORE_PAD = 8; // a block's room above and below (see .before-zone in diff.css)

/** A zone of <node> under line <after> of <ed>, measured at the text's width before it goes in. */
function measuredZone(ed, node, card, after, ordinal = 0) {
  const lines = ed.getModel()?.getLineCount() ?? 0;
  if (lines === 0) return null;
  const probe = $('probe');
  const info = ed.getLayoutInfo();
  probe.style.width = Math.max(200, info.contentWidth - info.verticalScrollbarWidth) + 'px';
  probe.appendChild(node);
  const zone = { afterLineNumber: Math.min(Math.max(0, after), lines), ordinal, heightInPx: card.offsetHeight + BEFORE_PAD, domNode: node, suppressMouseDown: true };
  probe.removeChild(node);
  const z = { ed, zone, card, id: null, observer: null };
  ed.changeViewZones((a) => { z.id = a.addZone(zone); });
  pin(ed, node);
  return z;
}

/** The other side's room under a conflict, as tall as the decision bar beside it. */
function spacerZone(ed, side) {
  const node = el('div', 'before-zone');
  const card = el('div', 'decide-spacer');
  node.appendChild(card);
  return measuredZone(ed, node, card, side.line - 1 + side.count, 1);
}

const DECIDE = [['claude', 'Accept'], ['ours', 'Ours'], ['theirs', 'Theirs'], ['edit', 'Edit']];

/**
 * Under a local conflict (Resolve): what Claude made of it and why, then Accept · Ours · Theirs · Edit. The chosen text
 * shows under the bar; Edit turns it into a box with Save. Each decision goes to Crew, which counts them for Finish.
 */
function decideZone(ed, spot, i, n) {
  const d = spot.decide;
  const node = el('div', 'before-zone decide-zone');
  for (const type of ['pointerdown', 'mousedown', 'contextmenu', 'keydown']) node.addEventListener(type, (e) => e.stopPropagation());
  const card = el('div', 'decide');
  const bar = el('div', 'hunk-bar decide-bar');
  const state = el('span', 'hunk-state');
  const why = d.claude == null ? 'Crew AI left this one to you' : d.why ? `Crew AI: ${d.why}` : "Crew AI's resolution";
  const whyEl = el('span', 'hunk-lines', why);
  whyEl.title = why;
  bar.append(el('span', 'hunk-count', `${i + 1} of ${n}`), whyEl, state);
  const seg = el('div', 'seg');
  seg.setAttribute('role', 'radiogroup');
  seg.setAttribute('aria-label', `Conflict ${i + 1}`);
  const buttons = {};
  for (const [key, label] of DECIDE) {
    const b = el('button', 'seg-b', label);
    b.setAttribute('role', 'radio');
    if (key === 'claude' && d.claude == null) b.disabled = true;
    b.onclick = () => pick(key);
    buttons[key] = b;
    seg.appendChild(b);
  }
  bar.appendChild(seg);
  const code = el('div', 'before-lines decide-code');
  code.style.fontSize = fontSize + 'px';
  const box = el('textarea', 'decide-edit');
  box.spellcheck = false;
  box.style.fontSize = fontSize + 'px';
  const save = el('button', 'btn', 'Save');
  const editRow = el('div', 'decide-edit-row');
  editRow.append(box, save);
  card.append(bar, code, editRow);
  node.appendChild(card);
  let editing = false;
  const textOf = (key) => key === 'claude' ? d.claude ?? '' : key === 'ours' ? d.ours : key === 'theirs' ? d.theirs : d.text ?? '';
  const paint = () => {
    for (const [key, b] of Object.entries(buttons)) {
      const on = editing ? key === 'edit' : d.choice === key;
      b.classList.toggle('on', on);
      b.setAttribute('aria-checked', String(on));
    }
    bar.classList.toggle('decided', !!d.choice && !editing);
    state.hidden = !d.choice || editing;
    state.textContent = 'Decided';
    const shown = editing ? null : textOf(d.choice ?? (d.claude != null ? 'claude' : 'ours'));
    code.hidden = editing;
    code.textContent = shown === '' ? '(no lines)' : shown;
    code.classList.toggle('pending', !d.choice);
    editRow.hidden = !editing;
  };
  function pick(key) {
    if (key === 'edit') {
      editing = true;
      box.value = textOf(d.choice ?? (d.claude != null ? 'claude' : 'ours'));
      paint();
      box.focus();
      return;
    }
    editing = false;
    d.choice = key;
    paint();
    send({ type: 'conflictDecide', path: currentPath, spot: i, choice: key });
  }
  save.onclick = () => {
    editing = false;
    d.choice = 'edit';
    d.text = box.value;
    paint();
    send({ type: 'conflictDecide', path: currentPath, spot: i, choice: 'edit', text: box.value });
  };
  paint();
  return measuredZone(ed, node, card, spot.right.line - 1 + spot.right.count, 1);
}

/** What a side did to the lines before: "dev added 2 lines", "this pull request removed 1 line". */
function didText(name, added, removed) {
  const n = (k) => `${k} line${k === 1 ? '' : 's'}`;
  if (added > 0 && removed > 0) return `${name} added ${n(added)} and removed ${n(removed)}`;
  if (added > 0) return `${name} added ${n(added)}`;
  if (removed > 0) return `${name} removed ${n(removed)}`;
  return `${name} kept these lines`;
}

/** One side's block above a conflict: the lines when the branch left, this side's removals crossed out. */
function beforeZone(ed, side, name, before, c) {
  const lines = ed.getModel()?.getLineCount() ?? 0;
  if (lines === 0) return null;
  const node = el('div', 'before-zone');
  for (const type of ['pointerdown', 'mousedown', 'contextmenu']) node.addEventListener(type, (e) => e.stopPropagation());
  const card = el('div', 'before');
  card.setAttribute('role', 'group');
  const head = el('div', 'before-head');
  head.appendChild(el('span', 'codicon codicon-history'));
  head.appendChild(el('span', null, `When the branch left ${c.baseName}`));
  if (c.ancestor) head.appendChild(el('span', 'before-ref', c.ancestor));
  const did = didText(name, side.added.length, side.removed.length);
  head.appendChild(el('span', 'before-did', did));
  card.setAttribute('aria-label', `When the branch left ${c.baseName}: ${did}`);
  card.appendChild(head);
  const code = el('div', 'before-lines');
  const lineHeight = ed.getOption(monaco.editor.EditorOption.lineHeight);
  code.style.fontSize = fontSize + 'px';
  code.style.lineHeight = lineHeight + 'px';
  const removed = new Set(side.removed);
  if (before.length === 0) code.appendChild(el('div', 'before-none', 'Nothing here: both sides added lines.'));
  before.forEach((text, i) => {
    const line = el('div', removed.has(i) ? 'bl removed' : 'bl', text.length > 0 ? text : ' ');
    if (removed.has(i)) line.setAttribute('aria-label', `removed: ${text}`);
    code.appendChild(line);
  });
  card.appendChild(code);
  node.appendChild(card);
  // Measured at the text's width before it goes in, so the lines below don't jump when it first shows.
  const probe = $('probe');
  const info = ed.getLayoutInfo();
  probe.style.width = Math.max(200, info.contentWidth - info.verticalScrollbarWidth) + 'px';
  probe.appendChild(node);
  const zone = {
    afterLineNumber: Math.min(Math.max(0, side.line - 1), lines),
    ordinal: 0, // above the diff's own filler on a side with no lines here, so both blocks start level
    heightInPx: card.offsetHeight + BEFORE_PAD,
    domNode: node,
    suppressMouseDown: true,
  };
  probe.removeChild(node);
  const z = { ed, zone, card, id: null, observer: null };
  ed.changeViewZones((a) => { z.id = a.addZone(zone); });
  pin(ed, node);
  return z;
}
/** @ suggestions coming back from Crew, by thread. */
const mentionReplies = new Map();

// ---------------------------------------------------------------- theme

function setTheme(t) {
  themeData = t;
  const css = document.documentElement.style;
  for (const [k, v] of Object.entries(t)) if (typeof v === 'string') css.setProperty('--' + k, v);
  css.setProperty('--info-soft', tint(t.info));
  css.setProperty('--critical-soft', tint(t.critical));
  css.setProperty('--warning-soft', tint(t.warning));
  css.setProperty('--occ', t.accent + (t.dark ? '55' : '40'));
  css.setProperty('--occ-on', t.accent + (t.dark ? '99' : '73'));
  // The item under the pointer (or the arrow keys) in every menu and list here: Monaco's right-click menu, its lists
  // (Ctrl+Space, Ctrl+G, Find Action) and the page's own (Alt+Enter, @): the accent's soft fill (Theme.Soft), text as is.
  const menuHover = t.accent + (t.dark ? '2E' : '22');
  css.setProperty('--menu-hover', menuHover);
  const s = t.syntax;
  // A conflict's two sides differ in one colour: red and green would say one side removed what the other added.
  const added = conflict ? t.warning : t.success;
  const removed = conflict ? t.warning : t.critical;
  const rule = (token, color, fontStyle) => ({ token, foreground: color.replace('#', ''), ...(fontStyle ? { fontStyle } : {}) });
  monaco.editor.defineTheme('crew', {
    base: t.dark ? 'vs-dark' : 'vs',
    inherit: true,
    rules: [
      rule('', s.plain),
      rule('keyword', s.keyword), rule('keyword.flow', s.keyword), rule('storage', s.keyword),
      rule('string', s.str), rule('string.escape', s.keyword), rule('regexp', s.str),
      rule('number', s.number), rule('comment', s.comment, 'italic'), rule('comment.doc', s.comment, 'italic'),
      rule('type', s.constant), rule('type.identifier', s.constant), rule('constant', s.constant),
      rule('predefined', s.builtin), rule('variable.predefined', s.self), rule('variable', s.plain),
      rule('annotation', s.decorator), rule('metatag', s.decorator), rule('tag', s.tag),
      rule('attribute.name', s.constant), rule('attribute.value', s.str), rule('key', s.constant),
      rule('delimiter', s.plain), rule('operator', s.plain), rule('identifier', s.plain),
      rule('function', s.function), rule('identifier.kwarg', s.kwarg), rule('identifier.dunder', s.dunder),
      rule('string.doc', s.doc, 'italic'),
    ],
    colors: {
      'editor.background': t.card,
      'editor.foreground': s.plain,
      'editorGutter.background': t.card,
      'editorLineNumber.foreground': t.text3,
      'editorLineNumber.activeForeground': t.text2,
      'editorCursor.foreground': t.accentText,
      'editor.selectionBackground': t.accent + '66',
      'editor.inactiveSelectionBackground': t.accent + '40',
      'editor.selectionHighlightBackground': t.accent + '26',
      'editor.wordHighlightBackground': t.accent + '26',
      'editor.findMatchBackground': t.warning + '80',
      'editor.findMatchHighlightBackground': t.warning + '40',
      'diffEditor.insertedLineBackground': tint(added),
      'diffEditor.removedLineBackground': tint(removed),
      'diffEditor.insertedTextBackground': added + (t.dark ? '24' : '20'),
      'diffEditor.removedTextBackground': removed + (t.dark ? '24' : '20'),
      'diffEditorGutter.insertedLineBackground': tint(added),
      'diffEditorGutter.removedLineBackground': tint(removed),
      'diffEditor.diagonalFill': t.text3 + '24',
      'diffEditor.border': t.border,
      'diffEditor.unchangedRegionBackground': t.card2,
      'diffEditor.unchangedRegionForeground': t.text2,
      'diffEditor.unchangedCodeBackground': t.card2 + '80',
      'diffEditorOverview.insertedForeground': added + '99',
      'diffEditorOverview.removedForeground': removed + '99',
      'editorOverviewRuler.border': '#00000000',
      'editorWidget.background': t.card2,
      'editorWidget.foreground': t.text1,
      'editorWidget.border': t.border,
      'input.background': t.page,
      'input.foreground': t.text1,
      'input.border': t.border,
      'inputOption.activeBorder': t.accent,
      'focusBorder': t.accent,
      'sash.hoverBorder': t.accent,
      'peekView.border': t.accent,
      'peekViewTitle.background': t.card2,
      'peekViewTitleLabel.foreground': t.text1,
      'peekViewTitleDescription.foreground': t.text2,
      'peekViewEditor.background': t.page,
      'peekViewEditorGutter.background': t.page,
      'peekViewEditor.matchHighlightBackground': t.accent + '55',
      'peekViewResult.background': t.card,
      'peekViewResult.fileForeground': t.text1,
      'peekViewResult.lineForeground': t.text2,
      'peekViewResult.matchHighlightBackground': t.accent + '55',
      'peekViewResult.selectionBackground': t.accent + '40',
      'peekViewResult.selectionForeground': t.text1,
      // Monaco 0.58 paints a menu's hovered item with the lists' hover colours, not menu.selection*: as card2 (the
      // menu's own background) the item under the pointer didn't show.
      'list.hoverBackground': menuHover,
      'list.hoverForeground': t.text1,
      'list.activeSelectionBackground': t.accent + '40',
      'list.activeSelectionForeground': t.text1,
      'scrollbarSlider.background': t.text3 + '40',
      'scrollbarSlider.hoverBackground': t.text3 + '66',
      'scrollbarSlider.activeBackground': t.text3 + '88',
      'menu.background': t.card2,
      'menu.foreground': t.text1,
      'menu.selectionBackground': menuHover,
      'menu.selectionForeground': t.text1,
      'menu.border': t.border,
      // Ctrl+Space's list and Ctrl+G's box
      'editorSuggestWidget.background': t.card2,
      'editorSuggestWidget.border': t.border,
      'editorSuggestWidget.foreground': t.text1,
      'editorSuggestWidget.selectedBackground': t.accent + '40',
      'editorSuggestWidget.selectedForeground': t.text1,
      'editorSuggestWidget.highlightForeground': t.accentText,
      'editorSuggestWidget.focusHighlightForeground': t.accentText,
      'quickInput.background': t.card2,
      'quickInput.foreground': t.text1,
      'quickInputList.focusBackground': t.accent + '40',
      'quickInputList.focusForeground': t.text1,
      'pickerGroup.foreground': t.text2,
      'widget.shadow': '#00000059',
      'editorGlyphMargin.background': t.card,
      ...editingColours(t),
    },
  });
  monaco.editor.setTheme('crew');
  shareThemeColours(t);
}

/**
 * The right-click menu lives in a shadow root, where the page's theme rule (the --vscode-* colours, declared on
 * .monaco-component) doesn't reach: it drew with no background, its items over the code. The theme's colours are
 * copied onto the page itself, from where they inherit into the shadow root. Monaco 0.58's "frosted glass" menu
 * (Windows with transparency effects on) paints from two more colours only VS Code sets: the menu's, here.
 */
function shareThemeColours(t) {
  const root = document.documentElement.style;
  for (const sheet of document.styleSheets) {
    let rules;
    try { rules = sheet.cssRules; } catch { continue; }
    for (const rule of rules) {
      if (!(rule instanceof CSSStyleRule) || !rule.selectorText?.includes('.monaco-component')) continue;
      for (const name of rule.style) {
        if (name.startsWith('--vscode-')) root.setProperty(name, rule.style.getPropertyValue(name));
      }
    }
  }
  root.setProperty('--modern-ui-solid-menu-background', t.card2);
  root.setProperty('--modern-ui-glass-menu-background', t.card2);
}

// ---------------------------------------------------------------- Alt+Enter: what can be done at the caret

/*
 * Alt+Enter in a comment box, or in a file being edited in the Git tab's Files, opens a small menu at the caret with
 * what can be done there, as in PyCharm. Crew answers (MonacoDiffView.AnswerFixes): in code, the imports that bring in
 * the name under the caret from where the repo defines it; for a word people write (not code), Windows' spelling
 * fixes and Add to dictionary. ↑ ↓ choose, Enter or a click applies, Escape or typing on closes it.
 */
const fixWaiting = new Map();
let fixReq = 0;
let fixMenu = null;

function askFixes(question) {
  return new Promise((resolve) => {
    const req = ++fixReq;
    fixWaiting.set(req, resolve);
    send({ type: 'fixes', req, ...question });
    setTimeout(() => { if (fixWaiting.delete(req)) resolve(null); }, 10000);
  });
}

function closeFixes() {
  if (!fixMenu) return;
  fixMenu.el.remove();
  window.removeEventListener('keydown', fixMenu.keys, true);
  window.removeEventListener('mousedown', fixMenu.away, true);
  fixMenu = null;
}

/** Crew's answer as menu rows: <c>replace</c> puts a word in place of the one at the caret, <c>addImport</c> adds an import. */
function fixRows(found, replace, addImport) {
  const w = found.word;
  return (found.items ?? []).flatMap((it) => {
    if (it.kind === 'import' && addImport) return [{ label: it.label, icon: 'package', apply: () => addImport(it) }];
    if (it.kind === 'spell' && w) return [{ label: it.label, icon: 'whole-word', apply: () => replace(w.start, w.length, it.with) }];
    if (it.kind === 'learn') return [{ label: it.label, icon: 'book', apply: () => send({ type: 'learn', word: it.word }) }];
    return [];
  });
}

/** The menu under the caret's line, at (x, y) on the page; above it when there's no room below. */
function showFixes(rows, x, y, lineHeight) {
  closeFixes();
  one?.trigger('fixes', 'hideSuggestWidget', null); // one list at a time
  const menu = el('div', 'fixes');
  menu.setAttribute('role', 'listbox');
  menu.setAttribute('aria-label', 'Fixes');
  let on = 0;
  const items = rows.map((r, i) => {
    const item = el('div', 'fix');
    item.setAttribute('role', 'option');
    item.append(el('span', 'codicon codicon-' + r.icon), el('span', 'fix-label', r.label));
    item.onmousedown = (e) => { e.preventDefault(); pick(i); };
    item.onmousemove = () => { if (on !== i) { on = i; mark(); } };
    return item;
  });
  if (items.length) menu.append(...items);
  else menu.appendChild(el('div', 'fix none', 'Nothing to fix here'));
  const mark = () => items.forEach((item, i) => { item.classList.toggle('on', i === on); item.setAttribute('aria-selected', String(i === on)); });
  const pick = (i) => { closeFixes(); rows[i]?.apply(); };
  const keys = (e) => {
    if (e.key === 'Escape') closeFixes();
    else if (items.length && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) { on = (on + (e.key === 'ArrowDown' ? 1 : items.length - 1)) % items.length; mark(); }
    else if (items.length && (e.key === 'Enter' || e.key === 'Tab')) pick(on);
    else { if (!['Alt', 'Shift', 'Control'].includes(e.key)) closeFixes(); return; } // typing on: the menu goes, the key types
    e.preventDefault();
    e.stopPropagation();
  };
  const away = (e) => { if (!menu.contains(e.target)) closeFixes(); };
  window.addEventListener('keydown', keys, true);
  window.addEventListener('mousedown', away, true);
  document.body.appendChild(menu);
  mark();
  const r = menu.getBoundingClientRect();
  const below = y + lineHeight + 2;
  menu.style.top = (below + r.height > innerHeight - 4 ? Math.max(4, y - r.height - 2) : below) + 'px';
  menu.style.left = Math.max(4, Math.min(x, innerWidth - r.width - 4)) + 'px';
  fixMenu = { el: menu, keys, away };
}

/** Where a text box's caret is on the page: its line's top-left and the line's height (a hidden copy of the box measures it). */
function caretPoint(box) {
  const s = getComputedStyle(box);
  const copy = el('div');
  for (const p of ['boxSizing', 'width', 'paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft', 'borderTopWidth', 'borderRightWidth',
    'borderBottomWidth', 'borderLeftWidth', 'fontFamily', 'fontSize', 'fontWeight', 'fontStyle', 'letterSpacing', 'lineHeight', 'wordSpacing', 'tabSize'])
    copy.style[p] = s[p];
  Object.assign(copy.style, { position: 'absolute', visibility: 'hidden', whiteSpace: 'pre-wrap', overflowWrap: 'break-word', top: '0', left: '-9999px' });
  copy.textContent = box.value.slice(0, box.selectionStart);
  const mark = el('span', null, '\u200b');
  copy.appendChild(mark);
  document.body.appendChild(copy);
  const r = box.getBoundingClientRect();
  const point = { x: r.left + mark.offsetLeft - box.scrollLeft, y: r.top + mark.offsetTop - box.scrollTop, h: mark.offsetHeight || parseFloat(s.lineHeight) || 18 };
  copy.remove();
  return point;
}

/** Alt+Enter in a comment box: spelling fixes for the word at the caret. */
async function textFixes(box) {
  const value = box.value;
  const found = await askFixes({ line: value, caret: box.selectionStart });
  if (!found || box.value !== value || document.activeElement !== box) return; // typed on, or left, meanwhile
  const p = caretPoint(box);
  showFixes(fixRows(found, (start, length, text) => {
    box.setRangeText(text, start, start + length, 'end');
    box.dispatchEvent(new Event('input'));
    box.focus();
  }, null), p.x, p.y, p.h);
}

/** Alt+Enter in a file being edited: imports for the name under the cursor, spelling fixes for the word. */
async function codeFixes(ed) {
  const model = ed.getModel();
  const pos = ed.getPosition();
  const d = model && docOf(model);
  if (!model || !pos || !d || d.readOnly) return;
  const version = model.getAlternativeVersionId();
  const w = model.getWordAtPosition(pos);
  // A name this file doesn't define: Crew looks for where the repo does.
  const name = w && NAME.test(w.word) && !NOT_NAMES.has(w.word) && !localDefinition(model, w.word) ? w.word : '';
  const found = await askFixes({
    line: model.getLineContent(pos.lineNumber), caret: pos.column - 1,
    name, left: false, from: d.file?.path ?? d.path, text: name ? model.getValue() : '',
  });
  if (!found || ed.getModel() !== model || model.getAlternativeVersionId() !== version) return;
  const at = ed.getScrolledVisiblePosition(pos);
  const box = ed.getDomNode().getBoundingClientRect();
  const edit = (edits) => { ed.pushUndoStop(); ed.executeEdits('crew-fix', edits); ed.pushUndoStop(); ed.focus(); };
  showFixes(fixRows(found,
    (start, length, text) => edit([{ range: new monaco.Range(pos.lineNumber, start + 1, pos.lineNumber, start + length + 1), text, forceMoveMarkers: true }]),
    (fix) => {
      const n = model.getLineCount();
      const eol = model.getEOL();
      if (fix.replace) edit([{ range: new monaco.Range(fix.line, 1, fix.line, model.getLineMaxColumn(fix.line)), text: fix.text }]);
      else if (fix.line > n) edit([{ range: new monaco.Range(n, model.getLineMaxColumn(n), n, model.getLineMaxColumn(n)), text: eol + fix.text }]);
      else edit([{ range: new monaco.Range(fix.line, 1, fix.line, 1), text: fix.text + eol }]);
    }), box.left + at.left, box.top + at.top, at.height);
}

// ---------------------------------------------------------------- run configurations: Run with…, a .sql file's run
//
// Run with… (under Run in the right-click menu) lists the file's run configurations: Crew shows them as its own menu
// where the page was right-clicked, the same items as the Files tree's and the tab's menus. A .sql file runs the
// selection, else the statement at the cursor: Crew asks for the text, the selection and the cursor (docSel).

let runMenuAt = null;

function addRunWith(ed) {
  ed.onContextMenu((e) => {
    const b = e.event?.browserEvent;
    runMenuAt = b ? { x: Math.round(b.clientX), y: Math.round(b.clientY) } : null;
  });
  ed.addAction({
    id: 'crew.runWith', label: 'Run with…', precondition: "crewRun != '' && crewRun != 'query'", contextMenuGroupId: '0_crew', contextMenuOrder: 1.5,
    run: () => {
      let at = runMenuAt;
      if (!at) {
        // The menu opened from the keyboard: under the cursor.
        const p = ed.getScrolledVisiblePosition(ed.getPosition());
        const box = ed.getDomNode().getBoundingClientRect();
        at = { x: Math.round(box.left + (p?.left ?? 0)), y: Math.round(box.top + (p ? p.top + p.height : 0)) };
      }
      runMenuAt = null;
      send({ type: 'runWith', x: at.x, y: at.y });
    },
  });
}

/** An open file's text, selection and cursor (offsets in that text; -1 when it isn't the one on screen). */
function sendSelection(m) {
  const model = docs.get(m.path)?.model;
  if (!model) { send({ type: 'docSel', req: m.req, found: false }); return; }
  const sel = one && one.getModel() === model ? one.getSelection() : null;
  const at = (p) => (sel ? model.getOffsetAt(p) : -1);
  send({
    type: 'docSel', req: m.req, found: true, text: model.getValue(),
    start: at(sel?.getStartPosition()), end: at(sel?.getEndPosition()), cursor: at(sel?.getPosition()),
  });
}

// ---------------------------------------------------------------- Crew's messages and keys

host?.addEventListener('message', (e) => {
  const m = e.data;
  switch (m.type) {
    case 'theme': setTheme(m.theme); break;
    case 'file': setCommentable(m.commentable); toThread = !!m.toThread; showFile(m); setReview(m.review ?? null); break;
    case 'reviewCount': if (review) { review.count = m.count | 0; showDropBar(); } break;
    case 'threads': setCommentable(m.commentable); pendingThreads = m.threads; setThreads(m.threads); break;
    case 'posted': removeDraft(m.key); break;
    case 'jump': jump(m.by); break;
    case 'whole': setWhole(m.on); break;
    case 'wrap': setDiffWrap(m.on); break;
    case 'fontSize': setFont(m.px); break;
    case 'mentions': mentionReplies.get(m.thread)?.(m.req, m.list); break;
    case 'failed': failed.get(m.thread)?.(); break;
    case 'definition': defWaiting.get(m.req)?.(m.found ?? null); defWaiting.delete(m.req); break;
    case 'reveal': reveal(m.line, !!m.left); break;
    case 'doc': openDoc(m); break;
    case 'docShow': showDoc(m.path, m.view, m.reveal); break;
    case 'docClose': closeDoc(m.path); break;
    case 'docRename': renameDoc(m.from, m.to, m.file); break;
    case 'docSaveNow': saveDoc(m.path); break; // Crew saves before a run or a close: never formatted
    case 'docSaveKey': saveKey(m.path); break; // the user's Save outside the page: as Ctrl+S
    case 'docSaved': savedDoc(m.path); break;
    case 'docSaveFailed': saveFailed(m.path); break;
    case 'docFormatted': formatted(m.path, m.text, m.version, m.lines, !!m.save); break;
    case 'docFormatNow': formatDoc(m.path); break;
    case 'viewerReply': viewerReply(m); break;
    case 'viewerCommand': viewerCommand(m.path, m.id); break;
    case 'docTools': setTools(m.path, m.run, m.format, m.formatOnSave); break;
    case 'docSel': sendSelection(m); break;
    case 'docRules': setRules(m.path, m.rules); break;
    case 'docBlame': setBlame(m.path, m.blame); break;
    case 'docWrap': wrap = !!m.on; one?.updateOptions({ wordWrap: wrap ? 'on' : 'off' }); break;
    case 'languages': setLanguages(m.packs); break;
    case 'sqlSchema': schemaWaiting.get(m.req)?.(m.schema ?? null); schemaWaiting.delete(m.req); break;
    case 'names': namesWaiting.get(m.req)?.(m.list ?? []); namesWaiting.delete(m.req); break;
    case 'moduleNames': modulesWaiting.get(m.req)?.(m.list ?? []); modulesWaiting.delete(m.req); break;
    case 'fixes': fixWaiting.get(m.req)?.(m); fixWaiting.delete(m.req); break;
    case 'assistPut': assistPut(m); break;
  }
});

/** The open file's code has the keys: Ctrl+W, Ctrl+- and Ctrl+= are its own there (extend selection, fold, unfold). */
const codeKeys = () => !!one?.hasTextFocus();

/** The open file's selected text (one line), for Ctrl+Shift+F to search. */
function selectedText() {
  const sel = one?.getSelection();
  const model = one?.getModel();
  if (!sel || !model || sel.isEmpty() || sel.startLineNumber !== sel.endLineNumber || $('one').style.display === 'none') return '';
  const text = model.getValueInRange(sel);
  return text.length <= 200 ? text : '';
}

// IntelliJ's keys work while the diff has focus too: F7 / Shift+F7 move between changes (Monaco's own F7 opens
// its accessible viewer), Alt+Right / Alt+Left change file, Ctrl + / Ctrl − size the text (not the page). In the Git
// tab's Files also PyCharm's: Ctrl+Shift+F searches (Crew's popup, with the selected text), F11 marks the line with a
// bookmark and Ctrl+F11 lists them; Ctrl+Space (suggestions) and Ctrl+G (go to line) are Monaco's own.
window.addEventListener('keydown', (e) => {
  const typing = e.target instanceof HTMLTextAreaElement && e.target.closest('.zone');
  let key = null;
  const tabs = filesShown(); // the Git tab's Files: its keys for the open files
  if (tabs && e.ctrlKey && e.shiftKey && !e.altKey && (e.key === 'f' || e.key === 'F')) { send({ type: 'find', text: selectedText() }); key = 'handled'; }
  else if (tabs && e.key === 'F11' && !e.altKey && !e.shiftKey) { if (e.ctrlKey) key = 'bookmarks'; else { toggleBookmark(); key = 'handled'; } }
  else if (tabs && e.ctrlKey && !e.altKey && (e.key === 's' || e.key === 'S')) { saveKey(docOn); key = 'handled'; }
  else if (tabs && e.ctrlKey && e.altKey && !e.shiftKey && e.code === 'KeyL') { formatDoc(docOn); key = 'handled'; }
  else if (tabs && e.ctrlKey && e.shiftKey && !e.altKey && e.key === 'F10') key = 'runFile';
  else if (tabs && e.ctrlKey && !e.shiftKey && !e.altKey && e.key === 'Enter' && docs.get(docOn)?.run === 'query') { fileEditor?.trigger('crew', 'hideSuggestWidget'); key = 'runFile'; } // the Database panel's box
  else if (tabs && e.ctrlKey && !e.altKey && (e.key === 'w' || e.key === 'W') && !codeKeys()) key = 'closeTab';
  else if (tabs && e.ctrlKey && (e.key === 'Tab' || e.key === 'PageDown' || e.key === 'PageUp')) key = e.shiftKey || e.key === 'PageUp' ? 'prevTab' : 'nextTab';
  else if (e.ctrlKey && !e.shiftKey && !e.altKey && (e.key === 'p' || e.key === 'P')) key = 'switcher'; // every code view: Crew's palette, never the browser's print
  else if (e.ctrlKey && !e.shiftKey && !e.altKey && (e.key === 'n' || e.key === 'N')) key = 'newFile'; // Files: a new file (Crew knows if Files shows), never a browser window
  else if (e.key === 'Escape' && blameCard) { closeBlameCard(); key = 'handled'; }
  else if (e.key === 'Escape' && !typing && closePeek()) key = 'handled';
  else if (e.key === 'F7' && !e.ctrlKey && !e.altKey) { jump(e.shiftKey ? -1 : 1); key = 'handled'; }
  else if (!typing && e.ctrlKey && e.altKey && !e.shiftKey && (e.key === 'ArrowLeft' || e.key === 'ArrowRight')) {
    if (e.key === 'ArrowLeft') goBack(); else goForward(); // PyCharm's Back and Forward, as the mouse's thumb buttons
    key = 'handled';
  }
  else if (!typing && e.altKey && !e.ctrlKey && !e.shiftKey && e.key === 'ArrowRight') key = tabs ? 'nextTab' : 'nextFile'; // Files: PyCharm's next tab
  else if (!typing && e.altKey && !e.ctrlKey && !e.shiftKey && e.key === 'ArrowLeft') key = tabs ? 'prevTab' : 'prevFile';
  else if (e.ctrlKey && (e.key === '=' || e.key === '+' || e.code === 'NumpadAdd') && !codeKeys()) key = 'zoomIn';
  else if (e.ctrlKey && (e.key === '-' || e.code === 'NumpadSubtract') && !codeKeys()) key = 'zoomOut';
  if (!key) return;
  e.preventDefault();
  e.stopPropagation();
  if (key !== 'handled') send({ type: 'key', key });
}, true);

// A double Shift (two taps of Shift alone, close together) opens the Files search, as PyCharm's Search Everywhere.
let shiftAlone = false;
let shiftTapAt = -1e9;
window.addEventListener('keydown', (e) => {
  if (e.key === 'Shift') { if (!e.repeat) shiftAlone = true; return; }
  shiftAlone = false;
  shiftTapAt = -1e9;
}, true);
window.addEventListener('keyup', (e) => {
  if (e.key !== 'Shift' || !shiftAlone) return;
  shiftAlone = false;
  if (!filesShown()) return;
  if (e.timeStamp - shiftTapAt < 400) { shiftTapAt = -1e9; send({ type: 'key', key: 'searchEverywhere' }); }
  else shiftTapAt = e.timeStamp;
}, true);

// A middle click on a name does what Ctrl+click does: to its definition (or its usages, from the definition itself).
window.addEventListener('mousedown', (e) => {
  shiftAlone = false;
  if (blameCard && !blameCard.contains(e.target)) closeBlameCard();
  if (e.button !== 1) return;
  const ed = [one, ...sides()].find((x) => x?.getDomNode()?.contains(e.target));
  const at = ed?.getTargetAtClientPoint(e.clientX, e.clientY)?.position;
  if (!at || !ed.getModel()) return;
  e.preventDefault(); // no autoscroll
  e.stopPropagation();
  ed.setPosition(at);
  ed.focus();
  ed.trigger('mouse', 'editor.action.revealDefinition', null); // a command in 0.58, not an editor action
}, true);
window.addEventListener('auxclick', (e) => { if (e.button === 1) e.preventDefault(); }, true);

// Ctrl + wheel sizes the code, as in a browser: one step a notch. A touchpad sends many small moves, added up.
let wheeled = 0;
let wheeledAt = 0;
window.addEventListener('wheel', (e) => {
  if (!e.ctrlKey || !e.deltaY) return;
  e.preventDefault();
  e.stopPropagation();
  if (e.timeStamp - wheeledAt > 400 || Math.sign(e.deltaY) !== Math.sign(wheeled)) wheeled = 0;
  wheeledAt = e.timeStamp;
  wheeled += e.deltaY;
  if (Math.abs(wheeled) < 50) return;
  send({ type: 'key', key: wheeled < 0 ? 'zoomIn' : 'zoomOut' });
  wheeled = 0;
}, { capture: true, passive: false });

// Scroll timing, to find where scrolling lags in Crew (the page alone scrolls smoothly). Each burst of wheel events over
// the code (until 400 ms without one) is measured: the gaps between the events as the page takes them, how long each
// waited for the page, the frames drawn meanwhile and the long tasks. Crew logs it beside the gaps WinUI saw (one
// "timing: diff scroll" line in crew.log): even in WinUI but bunched here is the forwarding, slow frames the drawing,
// neither the compositor. A passive listener that only stores numbers: it changes nothing about scrolling.
(() => {
  const QUIET = 400;    // ms without a wheel event: the burst is over
  const TAIL = 50;      // frames this soon after the last wheel event still count (the one that draws it)
  const MIN_WHEELS = 10;
  const EVERY = 10000;  // at most one message in this many ms
  let b = null;         // the burst being measured
  let sentAt = -Infinity;
  const longTasks = PerformanceObserver.supportedEntryTypes?.includes('longtask')
    ? new PerformanceObserver((l) => takeLong(l.getEntries())) : null;
  longTasks?.observe({ type: 'longtask' });

  function takeLong(entries) {
    if (!b) return;
    for (const t of entries) if (t.startTime + t.duration > b.start) b.long += t.duration;
  }

  function wheel(e) {
    if (e.ctrlKey) return; // Ctrl + wheel sizes the code
    step('wheel', e.timeStamp);
  }

  // A drag (the scrollbar's thumb, a selection past the edge): each scroll step while a button is held counts as a
  // wheel event does, its "delay" from the pointer's last move.
  let held = false, movedAt = 0;
  window.addEventListener('pointerdown', () => { held = true; }, { capture: true, passive: true });
  window.addEventListener('pointerup', () => { held = false; }, { capture: true, passive: true });
  window.addEventListener('pointercancel', () => { held = false; }, { capture: true, passive: true });
  window.addEventListener('pointermove', (e) => { movedAt = e.timeStamp; }, { capture: true, passive: true });
  scrollTimed = (e) => { if (held && e.scrollTopChanged) step('drag', movedAt || performance.now()); };
  for (const ed of sides()) ed.onDidScrollChange((e) => scrollTimed(e));

  function step(kind, at) {
    const now = performance.now();
    if (b && (now - b.last > QUIET || b.kind !== kind)) end(); // its frames stopped (a hidden page), or another kind
    if (!b) {
      b = { kind, start: now, last: now, wheels: 0, gaps: [], delays: [], frames: [], frameAt: 0, long: 0, raf: 0 };
      b.raf = requestAnimationFrame(frame);
    }
    if (b.wheels++) b.gaps.push(now - b.last);
    b.delays.push(Math.max(0, now - at));
    b.last = now;
  }

  // Every frame while the burst lasts: the gap since the last one, until a little after the last wheel event.
  function frame(t) {
    if (b.frameAt && b.frameAt <= b.last + TAIL) b.frames.push(t - b.frameAt);
    b.frameAt = t;
    if (t - b.last > QUIET) end();
    else b.raf = requestAnimationFrame(frame);
  }

  const r = (ms) => Math.round(ms * 10) / 10;
  /** [p50, p95, max] of a list of ms, to 0.1 ms. */
  function spread(list) {
    if (list.length === 0) return [0, 0, 0];
    const s = list.slice().sort((x, y) => x - y);
    const q = (p) => r(s[Math.min(s.length - 1, Math.floor(p * s.length))]);
    return [q(0.5), q(0.95), r(s[s.length - 1])];
  }

  function end() {
    cancelAnimationFrame(b.raf);
    if (longTasks) takeLong(longTasks.takeRecords());
    const x = b;
    b = null;
    if (x.wheels < MIN_WHEELS || x.last - sentAt < EVERY) return;
    sentAt = x.last;
    send({
      type: 'scrollTiming', kind: x.kind, wheels: x.wheels, ms: r(x.last - x.start),
      gaps: spread(x.gaps), delay: spread(x.delays),
      frames: spread(x.frames), frameCount: x.frames.length, slowFrames: x.frames.filter((g) => g > 33).length,
      longTasks: r(x.long),
    });
  }

  for (const id of ['editor', 'one']) $(id).addEventListener('wheel', wheel, { capture: true, passive: true });
})();

send({ type: 'ready' });
