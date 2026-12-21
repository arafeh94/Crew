// The code editor's keys, in one table: what each key does, where it comes from and where it works. The base is
// PyCharm's default Windows keymap; VS Code's key is a second binding wherever PyCharm (or Crew) doesn't use it;
// Windows' own text keys keep their Windows meaning (Ctrl+Z, Ctrl+Y, Ctrl+A/C/X/V/S/F). editing.js binds the rows,
// Find Action (Ctrl+Shift+A) lists them with their keys, and tests/diffview/keymap.test.mjs checks that no key does two
// things in one place and that every command is in the bundle. Plain data and helpers: no Monaco here.

/**
 * Where a key works, as the places it covers. A place is one of: `file` (the Git tab's open file, its text focused),
 * `fileOther` (the Git tab's Files, focus elsewhere on the page: a viewer), `diffCode` (a diff's side, its text
 * focused), `diffOther` (the Diff view, focus elsewhere), `peek` (a definition shown over the diff).
 */
export const SCOPES = {
  code: ['file', 'diffCode', 'peek'],      // any code editor, its text focused (Monaco: editorTextFocus)
  file: ['file'],                          // the open file's editor only (Monaco: editorTextFocus && crewFile)
  files: ['file', 'fileOther'],            // anywhere in the Git tab's Files (the page's own key handler)
  filesOutsideCode: ['fileOther'],         // Files, but not while the code has the keys
  diff: ['diffCode', 'diffOther', 'peek'], // anywhere in the Diff view
  notFile: ['fileOther', 'diffCode', 'diffOther', 'peek'],
  page: ['file', 'fileOther', 'diffCode', 'diffOther', 'peek'],
};

/**
 * One row per action. `cmd`: Monaco's command, Crew's own (`crew.*`: an action editing.js adds to each code editor, or
 * one main.js has) or one Crew handles (`host:<key>`, sent as { type: 'key', key }). `keys`: [key, from] pairs (`from`:
 * pycharm, vscode, windows, crew or owner; the first key is the one menus show), a third item 'gesture' for a mouse or
 * double-tap gesture. `by`: who binds it: `rule` (editing.js, a keybinding rule), `action` (editing.js, the action's
 * own keys), `host` (editing.js's page key handler, which sends it to Crew), `default` (Monaco's own binding, kept),
 * `browser` (the text box's own cut / copy / paste, which Monaco takes in a browser instead of binding the keys),
 * `main` (main.js: its key handler, its mouse handlers or an action it adds; `where` is text main.js has for it).
 * `edit`: changes the text (off in a read-only editor). `when`: a Monaco condition added to a rule's. `drop`: Monaco
 * defaults taken off this command, as [key, why]; `drops`: off another command, as [command, key, why]. No keys:
 * in Find Action only.
 */
export const KEYMAP = [
  // ---------------------------------------------------------------- lines
  { cmd: 'editor.action.insertLineAfter', label: 'New line below', scope: 'code', by: 'rule', edit: true, when: '!suggestWidgetVisible',
    keys: [['Ctrl+Enter', 'owner'], ['Shift+Enter', 'pycharm']] },
  { cmd: 'editor.action.insertLineBefore', label: 'New line above', scope: 'code', by: 'rule', edit: true,
    keys: [['Ctrl+Alt+Enter', 'pycharm'], ['Ctrl+Shift+Enter', 'vscode']] },
  { cmd: 'editor.action.duplicateSelection', label: 'Duplicate line or selection', scope: 'code', by: 'rule', edit: true,
    keys: [['Ctrl+D', 'pycharm']], drops: [['editor.action.addSelectionToNextFindMatch', 'Ctrl+D', 'PyCharm: duplicate (Alt+J adds the next occurrence)']] },
  { cmd: 'editor.action.deleteLines', label: 'Delete line', scope: 'code', by: 'default', edit: true, keys: [['Ctrl+Shift+K', 'vscode']] },
  { cmd: 'editor.action.moveLinesUpAction', label: 'Move line up', scope: 'code', by: 'rule', edit: true,
    keys: [['Shift+Alt+Up', 'pycharm']], drop: [['Alt+Up', 'PyCharm: previous method']] },
  { cmd: 'editor.action.moveLinesDownAction', label: 'Move line down', scope: 'code', by: 'rule', edit: true,
    keys: [['Shift+Alt+Down', 'pycharm']], drop: [['Alt+Down', 'PyCharm: next method']] },
  { cmd: 'editor.action.copyLinesUpAction', label: 'Copy line up', scope: 'code', by: 'default', edit: true,
    keys: [], drop: [['Shift+Alt+Up', 'PyCharm: move line up (Ctrl+D duplicates)']] },
  { cmd: 'editor.action.copyLinesDownAction', label: 'Copy line down', scope: 'code', by: 'default', edit: true,
    keys: [], drop: [['Shift+Alt+Down', 'PyCharm: move line down (Ctrl+D duplicates)']] },
  { cmd: 'crew.moveStatementUp', label: 'Move Statement Up', scope: 'code', by: 'action', edit: true, keys: [['Ctrl+Shift+Up', 'pycharm']] },
  { cmd: 'crew.moveStatementDown', label: 'Move Statement Down', scope: 'code', by: 'action', edit: true, keys: [['Ctrl+Shift+Down', 'pycharm']] },
  { cmd: 'editor.action.joinLines', label: 'Join lines', scope: 'code', by: 'rule', edit: true, keys: [['Ctrl+Shift+J', 'pycharm']] },
  { cmd: 'crew.toggleCase', label: 'Toggle Case', scope: 'code', by: 'action', edit: true, keys: [['Ctrl+Shift+U', 'pycharm']] },
  { cmd: 'editor.action.transposeLetters', label: 'Transpose letters', scope: 'code', by: 'default', edit: true, keys: [] },
  { cmd: 'editor.action.sortLinesAscending', label: 'Sort lines ascending', scope: 'code', by: 'default', edit: true, keys: [] },
  { cmd: 'editor.action.sortLinesDescending', label: 'Sort lines descending', scope: 'code', by: 'default', edit: true, keys: [] },
  { cmd: 'editor.action.clipboardCutAction', label: 'Cut (the line, when nothing is selected)', scope: 'code', by: 'browser', edit: true,
    keys: [['Ctrl+X', 'windows'], ['Shift+Delete', 'windows']] },
  { cmd: 'editor.action.clipboardCopyAction', label: 'Copy (the line, when nothing is selected)', scope: 'code', by: 'browser',
    keys: [['Ctrl+C', 'windows'], ['Ctrl+Insert', 'windows']] },
  { cmd: 'editor.action.clipboardPasteAction', label: 'Paste (at the caret’s indent)', scope: 'code', by: 'browser', edit: true,
    keys: [['Ctrl+V', 'windows'], ['Shift+Insert', 'windows']] },
  { cmd: 'undo', label: 'Undo', scope: 'code', by: 'default', edit: true, keys: [['Ctrl+Z', 'windows']] },
  { cmd: 'redo', label: 'Redo', scope: 'code', by: 'default', edit: true, keys: [['Ctrl+Y', 'windows'], ['Ctrl+Shift+Z', 'pycharm']] },
  { cmd: 'deleteWordLeft', label: 'Delete to word start', scope: 'code', by: 'default', edit: true, keys: [['Ctrl+Backspace', 'windows']] },
  { cmd: 'deleteWordRight', label: 'Delete to word end', scope: 'code', by: 'default', edit: true, keys: [['Ctrl+Delete', 'windows']] },
  { cmd: 'cursorWordLeft', label: 'Word left', scope: 'code', by: 'default', keys: [['Ctrl+Left', 'windows']] },
  { cmd: 'cursorWordEndRight', label: 'Word right (to its end, as Windows does)', scope: 'code', by: 'default', keys: [['Ctrl+Right', 'windows']] },
  { cmd: 'cursorHome', label: 'Line start (the code first, then the margin)', scope: 'code', by: 'default', keys: [['Home', 'windows']] },

  // ---------------------------------------------------------------- selection and cursors
  { cmd: 'editor.action.selectAll', label: 'Select all', scope: 'code', by: 'default', keys: [['Ctrl+A', 'windows']] },
  { cmd: 'editor.action.smartSelect.expand', label: 'Extend selection', scope: 'code', by: 'rule',
    keys: [['Ctrl+W', 'pycharm'], ['Shift+Alt+Right', 'vscode']] },
  { cmd: 'editor.action.smartSelect.shrink', label: 'Shrink selection', scope: 'code', by: 'rule',
    keys: [['Ctrl+Shift+W', 'pycharm'], ['Shift+Alt+Left', 'vscode']] },
  { cmd: 'expandLineSelection', label: 'Select line', scope: 'code', by: 'default', keys: [['Ctrl+L', 'vscode']] },
  { cmd: 'editor.action.addSelectionToNextFindMatch', label: 'Add next occurrence', scope: 'code', by: 'rule', keys: [['Alt+J', 'pycharm']] },
  { cmd: 'cursorUndo', label: 'Unselect occurrence (undo the last cursor)', scope: 'code', by: 'rule',
    keys: [['Shift+Alt+J', 'pycharm'], ['Ctrl+U', 'vscode']] },
  { cmd: 'editor.action.selectHighlights', label: 'Select all occurrences', scope: 'code', by: 'rule',
    keys: [['Ctrl+Shift+Alt+J', 'pycharm'], ['Ctrl+Shift+L', 'vscode']] },
  { cmd: 'editor.action.changeAll', label: 'Select all occurrences of the word', scope: 'code', by: 'default', edit: true, keys: [['Ctrl+F2', 'vscode']] },
  { cmd: 'editor.action.insertCursorAbove', label: 'Add cursor above', scope: 'code', by: 'default',
    keys: [['Ctrl+Alt+Up', 'vscode'], ['Ctrl, Ctrl+Up (hold the second Ctrl)', 'pycharm', 'gesture']] },
  { cmd: 'editor.action.insertCursorBelow', label: 'Add cursor below', scope: 'code', by: 'default',
    keys: [['Ctrl+Alt+Down', 'vscode'], ['Ctrl, Ctrl+Down (hold the second Ctrl)', 'pycharm', 'gesture']] },
  { cmd: 'editor.action.insertCursorAtEndOfEachLineSelected', label: 'Cursors at the selected lines’ ends', scope: 'code', by: 'rule',
    keys: [['Shift+Alt+G', 'pycharm'], ['Shift+Alt+I', 'vscode']] },
  { cmd: 'mouse:addCursor', label: 'Add a cursor', scope: 'code', by: 'default', keys: [['Alt+Click', 'vscode', 'gesture']] },
  { cmd: 'mouse:columnSelect', label: 'Column selection', scope: 'code', by: 'default', keys: [['Shift+Alt+Drag', 'vscode', 'gesture']] },

  // ---------------------------------------------------------------- typing
  { cmd: 'tab', label: 'Indent (or a tab)', scope: 'code', by: 'default', edit: true, keys: [['Tab', 'windows']] },
  { cmd: 'outdent', label: 'Outdent', scope: 'code', by: 'default', edit: true, keys: [['Shift+Tab', 'windows']] },
  { cmd: 'editor.action.indentLines', label: 'Indent lines', scope: 'code', by: 'default', edit: true, keys: [['Ctrl+]', 'vscode']] },
  { cmd: 'editor.action.outdentLines', label: 'Outdent lines', scope: 'code', by: 'default', edit: true, keys: [['Ctrl+[', 'vscode']] },
  { cmd: 'editor.action.commentLine', label: 'Comment line', scope: 'code', by: 'default', edit: true, keys: [['Ctrl+/', 'pycharm']] },
  { cmd: 'editor.action.blockComment', label: 'Block comment', scope: 'code', by: 'rule', edit: true,
    keys: [['Ctrl+Shift+/', 'pycharm'], ['Shift+Alt+A', 'vscode']] },
  { cmd: 'editor.action.triggerSuggest', label: 'Suggestions', scope: 'code', by: 'default', keys: [['Ctrl+Space', 'pycharm']] },
  { cmd: 'crew.fixes', label: 'Show fixes (imports, spelling)', scope: 'file', by: 'main', where: 'codeFixes(one)', keys: [['Alt+Enter', 'pycharm']] },
  { cmd: 'editor.action.jumpToBracket', label: 'Matching bracket', scope: 'code', by: 'rule',
    keys: [['Ctrl+Shift+M', 'pycharm'], ['Ctrl+Shift+\\', 'vscode']] },

  // ---------------------------------------------------------------- folding (the open file)
  { cmd: 'editor.fold', label: 'Fold', scope: 'file', by: 'rule',
    keys: [['Ctrl+-', 'pycharm'], ['Ctrl+NumPad-', 'pycharm'], ['Ctrl+Shift+[', 'vscode']] },
  { cmd: 'editor.unfold', label: 'Unfold', scope: 'file', by: 'rule',
    keys: [['Ctrl+=', 'pycharm'], ['Ctrl+NumPad+', 'pycharm'], ['Ctrl+Shift+]', 'vscode']] },
  { cmd: 'editor.foldAll', label: 'Fold all', scope: 'file', by: 'rule', keys: [['Ctrl+Shift+-', 'pycharm'], ['Ctrl+Shift+NumPad-', 'pycharm']] },
  { cmd: 'editor.unfoldAll', label: 'Unfold all', scope: 'file', by: 'rule', keys: [['Ctrl+Shift+=', 'pycharm'], ['Ctrl+Shift+NumPad+', 'pycharm']] },
  { cmd: 'editor.foldRecursively', label: 'Fold recursively', scope: 'file', by: 'rule', keys: [['Ctrl+Alt+NumPad-', 'pycharm']] },
  { cmd: 'editor.unfoldRecursively', label: 'Unfold recursively', scope: 'file', by: 'rule', keys: [['Ctrl+Alt+NumPad+', 'pycharm']] },
  { cmd: 'editor.createFoldingRangeFromSelection', label: 'Fold selection', scope: 'file', by: 'rule', keys: [['Ctrl+.', 'pycharm']] },

  // ---------------------------------------------------------------- navigation
  { cmd: 'editor.action.gotoLine', label: 'Go to line', scope: 'code', by: 'default', keys: [['Ctrl+G', 'pycharm']] },
  { cmd: 'editor.action.revealDefinition', label: 'Go to definition', scope: 'code', by: 'rule',
    keys: [['Ctrl+B', 'pycharm'], ['F12', 'vscode'], ['Ctrl+Click', 'pycharm', 'gesture'], ['Middle-click', 'crew', 'gesture']],
    drop: [['Ctrl+F12', 'PyCharm: file structure']] },
  { cmd: 'editor.action.goToImplementation', label: 'Go to implementation', scope: 'code', by: 'default',
    keys: [], drop: [['Ctrl+F12', 'PyCharm: file structure']] },
  { cmd: 'editor.action.goToReferences', label: 'Find usages', scope: 'code', by: 'rule', keys: [['Alt+F7', 'pycharm'], ['Shift+F12', 'vscode']] },
  { cmd: 'editor.action.peekDefinition', label: 'Quick definition', scope: 'code', by: 'rule', keys: [['Ctrl+Shift+I', 'pycharm'], ['Alt+F12', 'vscode']] },
  { cmd: 'editor.action.showHover', label: 'Quick documentation', scope: 'code', by: 'rule', keys: [['Ctrl+Q', 'pycharm']] },
  { cmd: 'editor.action.quickOutline', label: 'File structure', scope: 'code', by: 'rule', keys: [['Ctrl+F12', 'pycharm'], ['Ctrl+Shift+O', 'vscode']] },
  { cmd: 'crew.previousMethod', label: 'Previous Method', scope: 'code', by: 'action', keys: [['Alt+Up', 'pycharm']] },
  { cmd: 'crew.nextMethod', label: 'Next Method', scope: 'code', by: 'action', keys: [['Alt+Down', 'pycharm']] },
  { cmd: 'editor.action.marker.nextInFiles', label: 'Next problem', scope: 'code', by: 'default', keys: [['F8', 'vscode']] },
  { cmd: 'editor.action.marker.prevInFiles', label: 'Previous problem', scope: 'code', by: 'default', keys: [['Shift+F8', 'vscode']] },
  { cmd: 'crew.lastEdit', label: 'Last Edit Location', scope: 'code', by: 'action', keys: [['Ctrl+Shift+Backspace', 'pycharm']] },
  { cmd: 'crew.back', label: 'Back', scope: 'page', by: 'main', where: 'goBack()',
    keys: [['Ctrl+Alt+Left', 'pycharm'], ['Mouse back button', 'crew', 'gesture']] },
  { cmd: 'crew.forward', label: 'Forward', scope: 'page', by: 'main', where: 'goForward()',
    keys: [['Ctrl+Alt+Right', 'pycharm'], ['Mouse forward button', 'crew', 'gesture']] },

  // ---------------------------------------------------------------- find
  { cmd: 'actions.find', label: 'Find', scope: 'code', by: 'default', keys: [['Ctrl+F', 'windows']] },
  { cmd: 'editor.action.startFindReplaceAction', label: 'Replace', scope: 'code', by: 'rule', keys: [['Ctrl+R', 'pycharm'], ['Ctrl+H', 'vscode']] },
  { cmd: 'editor.action.nextMatchFindAction', label: 'Find next', scope: 'code', by: 'default', keys: [['F3', 'pycharm']] },
  { cmd: 'editor.action.previousMatchFindAction', label: 'Find previous', scope: 'code', by: 'default', keys: [['Shift+F3', 'pycharm']] },
  { cmd: 'editor.action.nextSelectionMatchFindAction', label: 'Find the word at the caret', scope: 'code', by: 'default', keys: [['Ctrl+F3', 'pycharm']] },

  // ---------------------------------------------------------------- code
  { cmd: 'crew.format', label: 'Format (the selected lines, or the file)', scope: 'file', by: 'main', where: "id: 'crew.format'",
    keys: [['Ctrl+Alt+L', 'pycharm'], ['Shift+Alt+F', 'vscode']] },
  { cmd: 'crew.optimizeImports', label: 'Optimize Imports', scope: 'file', by: 'action', edit: true,
    keys: [['Ctrl+Alt+O', 'pycharm'], ['Shift+Alt+O', 'vscode']] },
  { cmd: 'editor.action.rename', label: 'Rename', scope: 'code', by: 'rule', edit: true, keys: [['Shift+F6', 'pycharm'], ['F2', 'vscode']] },
  { cmd: 'editor.action.quickCommand', label: 'Find Action (every command, with its keys)', scope: 'code', by: 'rule',
    keys: [['Ctrl+Shift+A', 'pycharm'], ['F1', 'vscode'], ['Ctrl+Shift+P', 'vscode']] },
  { cmd: 'crew.run', label: 'Run / Run Tests', scope: 'file', by: 'main', where: "id: 'crew.run'", keys: [['Ctrl+Shift+F10', 'pycharm']] },
  { cmd: 'crew.blame', label: 'Git Blame', scope: 'file', by: 'main', where: "id: 'crew.blame'", keys: [['F10', 'crew']] },

  // ---------------------------------------------------------------- Crew's keys (the page's own handlers)
  { cmd: 'host:save', label: 'Save', scope: 'files', by: 'main', where: 'saveKey(docOn)', keys: [['Ctrl+S', 'windows']] },
  { cmd: 'host:find', label: 'Find in files', scope: 'files', by: 'main', where: "type: 'find'", keys: [['Ctrl+Shift+F', 'pycharm']] },
  { cmd: 'host:bookmark', label: 'Bookmark the line', scope: 'files', by: 'main', where: 'toggleBookmark()', keys: [['F11', 'pycharm']] },
  { cmd: 'host:bookmarks', label: 'Bookmarks', scope: 'files', by: 'main', where: "'bookmarks'", keys: [['Ctrl+F11', 'crew']] },
  { cmd: 'host:newFile', label: 'New file', scope: 'page', by: 'main', where: "'newFile'", keys: [['Ctrl+N', 'crew']] },
  { cmd: 'host:closeTab', label: 'Close tab', scope: 'files', by: 'host', keys: [['Ctrl+F4', 'pycharm']] },
  { cmd: 'host:closeTab', label: 'Close tab (outside the code)', scope: 'filesOutsideCode', by: 'main', where: "'closeTab'", keys: [['Ctrl+W', 'windows']] },
  { cmd: 'host:nextTab', label: 'Next tab', scope: 'files', by: 'main', where: "'nextTab'",
    keys: [['Alt+Right', 'pycharm'], ['Ctrl+Tab', 'windows'], ['Ctrl+PageDown', 'vscode']] },
  { cmd: 'host:prevTab', label: 'Previous tab', scope: 'files', by: 'main', where: "'prevTab'",
    keys: [['Alt+Left', 'pycharm'], ['Ctrl+Shift+Tab', 'windows'], ['Ctrl+PageUp', 'vscode']] },
  { cmd: 'host:nextFile', label: 'Next file', scope: 'diff', by: 'main', where: "'nextFile'", keys: [['Alt+Right', 'pycharm']] },
  { cmd: 'host:prevFile', label: 'Previous file', scope: 'diff', by: 'main', where: "'prevFile'", keys: [['Alt+Left', 'pycharm']] },
  { cmd: 'crew.nextChange', label: 'Next change', scope: 'page', by: 'main', where: 'jump(e.shiftKey ? -1 : 1)', keys: [['F7', 'pycharm']] },
  { cmd: 'crew.previousChange', label: 'Previous change', scope: 'page', by: 'main', where: 'jump(e.shiftKey ? -1 : 1)', keys: [['Shift+F7', 'pycharm']] },
  { cmd: 'host:goToFile', label: 'Go to file', scope: 'files', by: 'host',
    keys: [['Ctrl+Shift+N', 'pycharm'], ['Ctrl+E', 'vscode']] },
  { cmd: 'host:switcher', label: 'Go to a repository or branch', scope: 'page', by: 'main', where: "'switcher'", keys: [['Ctrl+P', 'crew']] },
  { cmd: 'host:goToClass', label: 'Go to class', scope: 'files', by: 'host', keys: [['Ctrl+T', 'crew']] },
  { cmd: 'host:goToSymbol', label: 'Go to symbol', scope: 'files', by: 'host', keys: [['Ctrl+Shift+Alt+N', 'pycharm']] },
  { cmd: 'host:searchEverywhere', label: 'Search everywhere', scope: 'files', by: 'main', where: "'searchEverywhere'",
    keys: [['Shift, Shift', 'pycharm', 'gesture']] },
  { cmd: 'host:zoomIn', label: 'Larger text', scope: 'notFile', by: 'main', where: "'zoomIn'",
    keys: [['Ctrl+=', 'crew'], ['Ctrl+NumPad+', 'crew'], ['Ctrl+Wheel up', 'crew', 'gesture']] },
  { cmd: 'host:zoomOut', label: 'Smaller text', scope: 'notFile', by: 'main', where: "'zoomOut'",
    keys: [['Ctrl+-', 'crew'], ['Ctrl+NumPad-', 'crew'], ['Ctrl+Wheel down', 'crew', 'gesture']] },
  { cmd: 'host:zoomIn', label: 'Larger text (in the code too)', scope: 'page', by: 'host', keys: [['Shift+Alt+.', 'crew']] },
  { cmd: 'host:zoomOut', label: 'Smaller text (in the code too)', scope: 'page', by: 'host', keys: [['Shift+Alt+,', 'crew']] },
];

/** Keys Crew's own panes have, which the code editor leaves alone: [key, what it does there]. */
export const FREE = [
  ['Ctrl+Alt+Z', 'Rollback, in the Files tree and the Changes pane'],
];

// ---------------------------------------------------------------- keys as text

const MODS = ['Ctrl', 'Shift', 'Alt'];

/** "Alt+Shift+Up" → { ctrl, shift, alt, key: 'Up' }; the key part as written (A, F2, Enter, -, NumPad+ …). */
export function parseKey(text) {
  const parts = [];
  let rest = text;
  for (;;) {
    const m = /^(Ctrl|Shift|Alt)\+(.+)$/.exec(rest);
    if (!m) break;
    parts.push(m[1]);
    rest = m[2];
  }
  return { ctrl: parts.includes('Ctrl'), shift: parts.includes('Shift'), alt: parts.includes('Alt'), key: rest };
}

/** The same key written one way: modifiers in Ctrl, Shift, Alt order ("Alt+Shift+Up" → "Shift+Alt+Up"). */
export function normKey(text) {
  const k = parseKey(text);
  return [...MODS.filter((m) => k[m.toLowerCase()]), k.key].join('+');
}

const NAMED = {
  Enter: 'Enter', Escape: 'Escape', Backspace: 'Backspace', Delete: 'Delete', Insert: 'Insert', Tab: 'Tab', Space: 'Space',
  Up: 'UpArrow', Down: 'DownArrow', Left: 'LeftArrow', Right: 'RightArrow', Home: 'Home', End: 'End',
  PageUp: 'PageUp', PageDown: 'PageDown', '-': 'Minus', '=': 'Equal', '[': 'BracketLeft', ']': 'BracketRight',
  '\\': 'Backslash', '/': 'Slash', '.': 'Period', ',': 'Comma', ';': 'Semicolon', "'": 'Quote', '`': 'Backquote',
  'NumPad+': 'NumpadAdd', 'NumPad-': 'NumpadSubtract',
};

/** Monaco's KeyCode name for a key part, or null for one it has no code for. */
export function keyCodeName(key) {
  if (/^[A-Z]$/.test(key)) return 'Key' + key;
  if (/^[0-9]$/.test(key)) return 'Digit' + key;
  if (/^F([1-9]|1[0-9])$/.test(key)) return key;
  return NAMED[key] ?? null;
}

/** A key as Monaco's keybinding number (KeyMod | KeyCode), from Monaco's own enums. */
export function toMonaco(text, { KeyMod, KeyCode }) {
  const k = parseKey(text);
  const name = keyCodeName(k.key);
  if (!name || KeyCode[name] === undefined) throw new Error(`No key code for ${text}`);
  return (k.ctrl ? KeyMod.CtrlCmd : 0) | (k.shift ? KeyMod.Shift : 0) | (k.alt ? KeyMod.Alt : 0) | KeyCode[name];
}

// The browser's KeyboardEvent.code for a key part (the key's place, whatever the layout prints on it).
const CODES = {
  ArrowUp: 'Up', ArrowDown: 'Down', ArrowLeft: 'Left', ArrowRight: 'Right', Minus: '-', Equal: '=', BracketLeft: '[',
  BracketRight: ']', Backslash: '\\', Slash: '/', Period: '.', Comma: ',', Semicolon: ';', Quote: "'", Backquote: '`',
  NumpadAdd: 'NumPad+', NumpadSubtract: 'NumPad-', NumpadEnter: 'Enter',
};

/** A keydown as the table writes keys ("Ctrl+Shift+N"), from where the key is (its code); null for a modifier alone. */
export function keyOfEvent(e) {
  const code = e.code ?? '';
  let key;
  if (/^Key[A-Z]$/.test(code)) key = code.slice(3);
  else if (/^Digit[0-9]$/.test(code)) key = code.slice(5);
  else if (/^F([1-9]|1[0-9])$/.test(code)) key = code;
  else if (CODES[code]) key = CODES[code];
  else if (['Enter', 'Escape', 'Backspace', 'Delete', 'Insert', 'Tab', 'Space', 'Home', 'End', 'PageUp', 'PageDown'].includes(code)) key = code;
  else return null;
  return [e.ctrlKey && 'Ctrl', e.shiftKey && 'Shift', e.altKey && 'Alt', key].filter(Boolean).join('+');
}

// ---------------------------------------------------------------- checks (the test runs them; Find Action reads labels)

/** Every key binding in the table, one per key: { key (normalized), cmd, scope, from, gesture, row }. */
export function bindings(table = KEYMAP) {
  return table.flatMap((row) => row.keys.map(([key, from, kind]) => ({
    key: kind === 'gesture' ? key : normKey(key), cmd: row.cmd, scope: row.scope, from, gesture: kind === 'gesture', row,
  })));
}

/** Pairs of bindings that put one key on two commands (or twice on one) where their places meet. */
export function clashes(table = KEYMAP) {
  const all = bindings(table);
  const out = [];
  for (let i = 0; i < all.length; i++) {
    for (let j = i + 1; j < all.length; j++) {
      const a = all[i], b = all[j];
      if (a.key !== b.key) continue;
      if (SCOPES[a.scope].some((p) => SCOPES[b.scope].includes(p))) out.push([a, b]);
    }
  }
  return out;
}

/** The Monaco defaults taken off: [command, key, why], from each row's drop (its own command) and drops (another's). */
export function dropped(table = KEYMAP) {
  return table.flatMap((row) => [
    ...(row.drop ?? []).map(([key, why]) => [row.cmd, normKey(key), why]),
    ...(row.drops ?? []).map(([cmd, key, why]) => [cmd, normKey(key), why]),
  ]);
}
