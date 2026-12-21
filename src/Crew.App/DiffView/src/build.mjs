// Bundles the diff view (main.js + the parts of Monaco it uses) into ../dist, which Crew ships and serves at
// https://diff.crew/. The editor worker (Monaco works out the diff there, off the page) is its own entry, and so are
// the language services' workers the code editor's suggestions ask (services.js): TypeScript, CSS, HTML, JSON.
import { build } from 'esbuild';
import { rmSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const outdir = fileURLToPath(new URL('../dist/', import.meta.url));
rmSync(outdir, { recursive: true, force: true });

await build({
  entryPoints: {
    app: 'main.js',
    'editor.worker': 'monaco-editor/editor/editor.worker.js',
    'ts.worker': 'monaco-editor/languages/features/typescript/ts.worker.js',
    'css.worker': 'monaco-editor/languages/features/css/css.worker.js',
    'html.worker': 'monaco-editor/languages/features/html/html.worker.js',
    'json.worker': 'monaco-editor/languages/features/json/json.worker.js',
  },
  bundle: true,
  format: 'esm',
  splitting: true,
  minify: true,
  target: 'es2022',
  outdir,
  entryNames: '[name]',
  chunkNames: 'chunks/[name]-[hash]',
  assetNames: '[name]',
  loader: { '.ttf': 'file' },
  legalComments: 'none',
  logLevel: 'info',
});
