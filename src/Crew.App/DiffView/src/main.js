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
import 'monaco-editor/features/gotoLine/register';
import 'monaco-editor/features/smartSelect/register';
import 'monaco-editor/features/cursorUndo/register';
import 'monaco-editor/features/readOnlyMessage/register';
import 'monaco-editor/languages/definitions/register.all';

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

const host = window.chrome?.webview;
const send = (m) => host?.postMessage(m);

const $ = (id) => document.getElementById(id);
const PAD = 16; // a thread zone's padding above and below its card (see .zone in diff.css)

let fontSize = 13;
let changeAt = -1;
let firstJump = false;
let themeData = null;

const diff = monaco.editor.createDiffEditor($('editor'), {
  readOnly: true,
  originalEditable: false,
  automaticLayout: true,
  renderSideBySide: true,
  useInlineViewWhenSpaceIsLimited: false,
  enableSplitViewResizing: false,
  ignoreTrimWhitespace: false,
  renderIndicators: false,
  renderMarginRevertIcon: false,
  renderGutterMenu: false,
  renderOverviewRuler: true,
  diffAlgorithm: 'advanced',
  maxComputationTime: 10000,
  maxFileSize: 100,
  hideUnchangedRegions: { enabled: true, contextLineCount: 3, minimumLineCount: 3, revealLineCount: 20 },
  wordWrap: 'on',
  diffWordWrap: 'inherit',
  minimap: { enabled: false },
  scrollBeyondLastLine: false,
  glyphMargin: true,
  folding: false,
  lineNumbersMinChars: 4,
  lineDecorationsWidth: 6,
  fontFamily: "'Cascadia Mono', Consolas, monospace",
  fontSize,
  renderLineHighlight: 'none',
  occurrencesHighlight: 'off',
  selectionHighlight: true,
  stickyScroll: { enabled: false },
  scrollbar: { verticalScrollbarSize: 12, horizontalScrollbarSize: 12, useShadows: false, alwaysConsumeMouseWheel: false },
  fixedOverflowWidgets: true,
  domReadOnly: true,
  readOnlyMessage: { value: 'This is a diff: edit the file in your editor.' },
});
const sides = () => [diff.getOriginalEditor(), diff.getModifiedEditor()];

// ---------------------------------------------------------------- the file

/** Monaco's language for a path: by file name first (Dockerfile), then extension. */
function languageOf(path) {
  const name = path.slice(path.lastIndexOf('/') + 1).toLowerCase();
  const dot = name.lastIndexOf('.');
  const ext = dot >= 0 ? name.slice(dot) : '';
  const langs = monaco.languages.getLanguages();
  for (const l of langs) if (l.filenames?.some((f) => f.toLowerCase() === name)) return l.id;
  if (ext) for (const l of langs) if (l.extensions?.some((e) => e.toLowerCase() === ext)) return l.id;
  return 'plaintext';
}

function showFile(m) {
  clearZones();
  const lang = languageOf(m.path);
  const was = diff.getModel();
  const original = monaco.editor.createModel(m.old ?? '', lang);
  const modified = monaco.editor.createModel(m.new ?? '', lang);
  firstJump = true;
  changeAt = -1;
  diff.setModel({ original, modified });
  was?.original.dispose();
  was?.modified.dispose();
  setWhole(m.whole);
  if (m.fontSize) setFont(m.fontSize);
  $('left').textContent = m.left ?? '';
  $('right').textContent = m.right ?? '';
  pendingThreads = m.threads ?? [];
  setThreads(pendingThreads);
}

function setWhole(on) {
  diff.updateOptions({ hideUnchangedRegions: { enabled: !on, contextLineCount: 3, minimumLineCount: 3, revealLineCount: 20 } });
}

function setFont(px) {
  fontSize = px;
  diff.updateOptions({ fontSize: px });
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
  if (firstJump) {
    firstJump = false;
    if (changes().length > 0) { jump(1); return; }
  }
  position();
});

// The side headers line up with each side's text.
function alignHeaders() {
  const [o, m] = sides();
  $('left').style.paddingLeft = o.getLayoutInfo().contentLeft + 'px';
  $('right').style.paddingLeft = m.getLayoutInfo().contentLeft + 'px';
}
for (const ed of sides()) ed.onDidLayoutChange(alignHeaders);

// ---------------------------------------------------------------- review threads

/** Thread key → its zone: the card under its line, on the base's side (left) or the branch's. */
const zones = new Map();
let pendingThreads = [];
const lineMarks = new Map(); // editor → decorations collection

function clearZones() {
  for (const key of [...zones.keys()]) removeZone(key);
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

// Claude's spark, as WindowHelpers.ClaudeIcon draws it: ten rays from the middle, alternately long and short.
const SPARK = (() => {
  const f = (v) => +v.toFixed(3);
  let d = '';
  for (let i = 0; i < 10; i++) {
    const a = ((i * 36 + (i % 2 === 0 ? 0 : 8) - 90) * Math.PI) / 180;
    const len = i % 2 === 0 ? 7.6 : 6.0;
    const cx = Math.cos(a), cy = Math.sin(a), px = -cy, py = cx;
    const [bw, tw] = [0.35, 0.8];
    d += `M${f(8 + px * bw)},${f(8 + py * bw)} L${f(8 + cx * len + px * tw)},${f(8 + cy * len + py * tw)} ` +
         `L${f(8 + cx * len - px * tw)},${f(8 + cy * len - py * tw)} L${f(8 - px * bw)},${f(8 - py * bw)} Z `;
  }
  return `<svg viewBox="0 0 16 16" aria-hidden="true"><path fill="currentColor" d="${d}"/></svg>`;
})();

function avatar(n, size) {
  const a = el('div', 'avatar');
  a.style.width = a.style.height = size + 'px';
  if (n.claude) {
    a.classList.add('claude');
    a.innerHTML = SPARK; // a constant, not comment text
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
  return hex + (themeData?.dark === false ? '1A' : '1C');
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

function note(n, first) {
  const row = el('div', 'note');
  row.appendChild(avatar(n, 26));
  const text = el('div', 'text');
  const head = el('div', 'head');
  head.appendChild(el('span', 'who', n.claude ? 'Claude' : n.author));
  head.appendChild(el('span', 'when', n.when));
  if (first && n.claude && n.severity) head.appendChild(chip(n.severity.label, n.severity.color));
  text.appendChild(head);
  text.appendChild(body(n.text));
  row.appendChild(text);
  return row;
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
  card.setAttribute('aria-label', `${first.claude ? 'Claude' : first.author}, line ${t.line}${t.resolved ? ', resolved' : ''}`);
  const notes = el('div', 'notes');
  t.notes.forEach((n, i) => notes.appendChild(note(n, i === 0)));

  if (t.resolved) {
    const line = el('button', 'fold');
    line.appendChild(avatar(first, 20));
    line.appendChild(el('span', 'who dim', first.claude ? 'Claude' : first.author));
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

  const actions = el('div', 'actions');
  const reply = button('Reply', 'reply');
  const resolve = button('Resolve', 'check');
  actions.append(reply, resolve);
  card.appendChild(actions);

  resolve.onclick = () => {
    reply.disabled = resolve.disabled = true;
    failed.set(t.key, () => { reply.disabled = resolve.disabled = false; });
    send({ type: 'resolve', thread: t.key });
  };

  reply.onclick = () => {
    const editor = el('div', 'reply');
    const box = el('textarea');
    box.placeholder = t.local ? 'Reply (kept in Crew: no pull request)' : 'Reply on the pull request';
    box.setAttribute('aria-label', 'Reply');
    const people = el('div', 'people');
    people.setAttribute('role', 'listbox');
    people.hidden = true;
    const row = el('div', 'buttons');
    const comment = button('Comment', 'send', true);
    const cancel = button('Cancel');
    comment.disabled = true;
    row.append(comment, cancel);
    editor.append(box, people, row);
    card.replaceChild(editor, actions);
    box.focus();

    const close = () => card.replaceChild(actions, editor);
    const post = () => {
      const text = box.value.trim();
      if (!text) return;
      comment.disabled = box.disabled = true;
      failed.set(t.key, () => { comment.disabled = box.disabled = false; box.focus(); });
      send({ type: 'reply', thread: t.key, text });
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
    mentionReplies.set(t.key, (req, list) => {
      if (req !== asked) return;
      picks = list;
      picked = 0;
      showPeople();
    });

    box.oninput = () => {
      comment.disabled = box.value.trim().length === 0;
      grow();
      const m = mentionAt();
      if (m) send({ type: 'mention', thread: t.key, partial: m[2], req: ++asked });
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
      }
    };
    box.onblur = () => setTimeout(() => { picks = []; showPeople(); }, 150);
    comment.onclick = post;
    cancel.onclick = close;
  };
  return card;
}

/** A reply or resolve that GitHub refused: its buttons work again (Crew shows the error). */
const failed = new Map();
/** @ suggestions coming back from Crew, by thread. */
const mentionReplies = new Map();

// ---------------------------------------------------------------- theme

function setTheme(t) {
  themeData = t;
  const css = document.documentElement.style;
  for (const [k, v] of Object.entries(t)) if (typeof v === 'string') css.setProperty('--' + k, v);
  css.setProperty('--info-soft', tint(t.info));
  const s = t.syntax;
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
      'diffEditor.insertedLineBackground': tint(t.success),
      'diffEditor.removedLineBackground': tint(t.critical),
      'diffEditor.insertedTextBackground': t.success + (t.dark ? '33' : '2E'),
      'diffEditor.removedTextBackground': t.critical + (t.dark ? '33' : '2E'),
      'diffEditorGutter.insertedLineBackground': tint(t.success),
      'diffEditorGutter.removedLineBackground': tint(t.critical),
      'diffEditor.diagonalFill': t.text3 + '24',
      'diffEditor.border': t.border,
      'diffEditor.unchangedRegionBackground': t.card2,
      'diffEditor.unchangedRegionForeground': t.text2,
      'diffEditor.unchangedCodeBackground': t.card2 + '80',
      'diffEditorOverview.insertedForeground': t.success + '99',
      'diffEditorOverview.removedForeground': t.critical + '99',
      'editorOverviewRuler.border': '#00000000',
      'editorWidget.background': t.card2,
      'editorWidget.foreground': t.text1,
      'editorWidget.border': t.border,
      'input.background': t.page,
      'input.foreground': t.text1,
      'input.border': t.border,
      'inputOption.activeBorder': t.accent,
      'focusBorder': t.accent,
      'scrollbarSlider.background': t.text3 + '40',
      'scrollbarSlider.hoverBackground': t.text3 + '66',
      'scrollbarSlider.activeBackground': t.text3 + '88',
      'menu.background': t.card2,
      'menu.foreground': t.text1,
      'menu.selectionBackground': t.accent,
      'menu.selectionForeground': t.onAccent,
      'menu.border': t.border,
    },
  });
  monaco.editor.setTheme('crew');
}

// ---------------------------------------------------------------- Crew's messages and keys

host?.addEventListener('message', (e) => {
  const m = e.data;
  switch (m.type) {
    case 'theme': setTheme(m.theme); break;
    case 'file': showFile(m); break;
    case 'threads': pendingThreads = m.threads; setThreads(m.threads); break;
    case 'jump': jump(m.by); break;
    case 'whole': setWhole(m.on); break;
    case 'fontSize': setFont(m.px); break;
    case 'mentions': mentionReplies.get(m.thread)?.(m.req, m.list); break;
    case 'failed': failed.get(m.thread)?.(); break;
  }
});

// IntelliJ's keys work while the diff has focus too: F7 / Shift+F7 move between changes (Monaco's own F7 opens
// its accessible viewer), Alt+Right / Alt+Left change file, Ctrl + / Ctrl − size the text (not the page).
window.addEventListener('keydown', (e) => {
  const typing = e.target instanceof HTMLTextAreaElement && e.target.closest('.zone');
  let key = null;
  if (e.key === 'F7' && !e.ctrlKey && !e.altKey) { jump(e.shiftKey ? -1 : 1); key = 'handled'; }
  else if (!typing && e.altKey && e.key === 'ArrowRight') key = 'nextFile';
  else if (!typing && e.altKey && e.key === 'ArrowLeft') key = 'prevFile';
  else if (e.ctrlKey && (e.key === '=' || e.key === '+' || e.code === 'NumpadAdd')) key = 'zoomIn';
  else if (e.ctrlKey && (e.key === '-' || e.code === 'NumpadSubtract')) key = 'zoomOut';
  if (!key) return;
  e.preventDefault();
  e.stopPropagation();
  if (key !== 'handled') send({ type: 'key', key });
}, true);

send({ type: 'ready' });
