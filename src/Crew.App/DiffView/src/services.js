// Monaco's own language services, for the code editor's suggestions only (the suggestions section of main.js):
// TypeScript / JavaScript (the TypeScript worker: real members after a dot, the names in scope), CSS / SCSS / LESS,
// HTML and JSON, each in its worker, started the first time a file of its language opens. Nothing here registers
// with Monaco: they add no red squiggles (they can't see node_modules or the project's config), no hovers and no
// go-to-definition, so Crew's own Ctrl+click and hover stay as they are, and their names go through the same
// filtering and order as everything else in the list.
import * as monaco from 'monaco-editor/editor';
import { CompletionAdapter } from 'monaco-editor/languages/features/common/lspLanguageFeatures';

const K = monaco.languages.CompletionItemKind;
const TS_LANGS = new Set(['typescript', 'javascript']);
const CSS_LANGS = new Set(['css', 'scss', 'less']);

/** Whether a language has a service here. */
export const hasService = (lang) => TS_LANGS.has(lang) || CSS_LANGS.has(lang) || lang === 'html' || lang === 'json';

/** A worker of Monaco's (ts, css, html, json), as its own language features start one, minus everything but completion. */
function startWorker(file, label, createData) {
  const worker = new Worker(new URL(file, import.meta.url), { type: 'module', name: label });
  worker.postMessage('ignore');
  worker.postMessage(createData);
  return monaco.editor.createWebWorker({ worker, keepIdleModels: false });
}

// ---------------------------------------------------------------- TypeScript and JavaScript

const TS_OPTIONS = {
  allowNonTsExtensions: true, allowJs: true, checkJs: false, target: 99, module: 99, moduleResolution: 2, jsx: 1,
  esModuleInterop: true, allowSyntheticDefaultImports: true, experimentalDecorators: true, noEmit: true,
};
let tsWorker = null;
const ts = () => (tsWorker ??= startWorker('./ts.worker.js', 'typescript', { compilerOptions: TS_OPTIONS, extraLibs: {}, inlayHintsOptions: {} }));

/**
 * The TypeScript worker reads a file's kind from its name (.ts, .tsx, .js, .jsx), which an open file's model doesn't
 * have: each open JS or TS file has a copy under its path from the repo's top (file:///src/app.tsx), kept in step with
 * every edit. Open files that import each other see each other's names.
 */
const copies = new Map(); // the file's model → { model, path, subs }

function copyOf(model, path) {
  const was = copies.get(model);
  if (was && was.path === path && !was.model.isDisposed()) return was.model;
  if (was) dropCopy(model);
  const clean = path.replace(/\\/g, '/').replace(/^\/+/, '');
  const ext = /\.(?:tsx?|jsx?)$/i.test(clean) ? '' : model.getLanguageId() === 'typescript' ? '.ts' : '.js';
  const uri = monaco.Uri.from({ scheme: 'file', path: '/' + clean + ext });
  monaco.editor.getModel(uri)?.dispose(); // a file reopened, or renamed to this
  const copy = monaco.editor.createModel(model.getValue(), 'plaintext', uri);
  const subs = [
    model.onDidChangeContent((e) => {
      if (copy.isDisposed()) return;
      if (e.isFlush || copy.getEOL() !== model.getEOL()) copy.setValue(model.getValue());
      else copy.applyEdits(e.changes.map((c) => ({ range: c.range, text: c.text })));
    }),
    model.onWillDispose(() => dropCopy(model)),
  ];
  copies.set(model, { model: copy, path, subs });
  return copy;
}

function dropCopy(model) {
  const c = copies.get(model);
  if (!c) return;
  copies.delete(model);
  for (const s of c.subs) s.dispose();
  c.model.dispose();
}

/** TypeScript's kinds as Monaco's. */
const TS_KINDS = {
  keyword: K.Keyword, 'primitive type': K.Keyword, var: K.Variable, 'local var': K.Variable, let: K.Variable,
  const: K.Constant, parameter: K.Variable, property: K.Field, getter: K.Property, setter: K.Property,
  function: K.Function, 'local function': K.Function, method: K.Method, constructor: K.Constructor,
  construct: K.Constructor, call: K.Function, index: K.Function, enum: K.Enum, 'enum member': K.EnumMember,
  module: K.Module, 'external module name': K.Module, class: K.Class, 'local class': K.Class, interface: K.Interface,
  type: K.Interface, 'type parameter': K.TypeParameter, alias: K.Reference, string: K.Text, label: K.Text,
};

/**
 * Where TypeScript's name is from, as the list orders them (suggest.js GROUP): its locals, class members and
 * the file's own words (sort text 10-14, 18) are here; keywords; globals (lib.d.ts: document, Math…) are built-ins.
 */
function tsGroup(entry, member) {
  if (member) return 0;
  const s = entry.sortText ?? '';
  if (s.startsWith('1') && s < '15') return 0;
  if (s.startsWith('18')) return 0;
  return entry.kind === 'keyword' ? 1 : 2;
}

async function tsSuggestions(model, position, path) {
  const copy = copyOf(model, path);
  const offset = model.getOffsetAt(position);
  const uris = [...copies.values()].filter((c) => !c.model.isDisposed()).map((c) => c.model.uri);
  const proxy = await ts().withSyncedResources(uris);
  if (model.isDisposed() || copy.isDisposed()) return null;
  const info = await proxy.getCompletionsAtPosition(copy.uri.toString(), offset);
  if (!info || model.isDisposed()) return null;
  const member = !!info.isMemberCompletion;
  return {
    member,
    items: info.entries.map((e) => {
      let range;
      if (e.replacementSpan) {
        const a = model.getPositionAt(e.replacementSpan.start);
        const b = model.getPositionAt(e.replacementSpan.start + e.replacementSpan.length);
        range = new monaco.Range(a.lineNumber, a.column, b.lineNumber, b.column);
      }
      return {
        label: e.name,
        kind: TS_KINDS[e.kind] ?? K.Property,
        insertText: e.insertText ?? e.name,
        range,
        group: tsGroup(e, member),
        tags: e.kindModifiers?.includes('deprecated') ? [monaco.languages.CompletionItemTag.Deprecated] : undefined,
      };
    }),
  };
}

// ---------------------------------------------------------------- CSS, HTML, JSON (vscode's language services)

const lsp = new Map(); // language → CompletionAdapter (its worker inside)

function lspFor(lang) {
  let adapter = lsp.get(lang);
  if (adapter) return adapter;
  let worker;
  if (CSS_LANGS.has(lang)) {
    worker = startWorker('./css.worker.js', lang, {
      languageId: lang,
      options: { validate: false, data: { useDefaultDataProvider: true }, completion: { triggerPropertyValueCompletion: true, completePropertyWithSemicolon: true } },
    });
  } else if (lang === 'html') {
    worker = startWorker('./html.worker.js', lang, { languageId: lang, languageSettings: { format: {}, suggest: {}, data: { useDefaultDataProvider: true } } });
  } else {
    // No schemas (they'd be fetched): the JSON service offers the keys the file's other objects have, and values.
    worker = startWorker('./json.worker.js', lang, {
      languageId: lang, enableSchemaRequest: false,
      languageSettings: { validate: false, allowComments: true, schemas: [], enableSchemaRequest: false },
    });
  }
  adapter = new CompletionAdapter((...uris) => worker.withSyncedResources(uris), []);
  lsp.set(lang, adapter);
  return adapter;
}

async function lspSuggestions(model, position, context, token) {
  const list = await lspFor(model.getLanguageId()).provideCompletionItems(model, position, context, token);
  if (!list) return null;
  return { member: false, items: list.suggestions.map((s) => ({ ...s, group: 0 })) };
}

// ---------------------------------------------------------------- asked by main.js

/**
 * The language service's names at a position of an open file (its path from the repo's top): { member, items }, an
 * item as Monaco takes it (label, kind, insertText, range…) with the place in the list it comes from (group), or
 * null when the language has none.
 */
export async function serviceSuggestions(model, position, path, context, token) {
  const lang = model.getLanguageId();
  try {
    if (TS_LANGS.has(lang)) return await tsSuggestions(model, position, path);
    if (hasService(lang)) return await lspSuggestions(model, position, context, token);
  } catch (err) {
    console.warn('suggestions', lang, err);
  }
  return null;
}

/** Starts a file's language service ahead of the first keystroke (the TypeScript worker reads its libraries first). */
export function warmService(model, path) {
  if (!hasService(model.getLanguageId())) return;
  const context = { triggerKind: monaco.languages.CompletionTriggerKind.Invoke };
  void serviceSuggestions(model, { lineNumber: 1, column: 1 }, path, context, new monaco.CancellationTokenSource().token);
}
