// What a viewer frame may ask of Crew (src/Crew.App/DiffView/src/viewerbridge.js): a write only to a file its own
// handler shows, that Crew let it write, and that isn't read-only (Crew checks the meta.json's "writes" again); bytes
// only as many as one message carries, refused here rather than lost.
// Run: node --test tests/diffview
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { mayWrite, base64, MAX_BYTES } from '../../src/Crew.App/DiffView/src/viewerbridge.js';

const doc = (slug, o = {}) => ({ viewer: { slug }, readOnly: false, file: { write: true }, ...o });
const frame = (slug, ...shown) => ({ slug, shown: new Set(shown) });

test('a frame writes only a file its own viewer shows', () => {
  assert.equal(mayWrite(frame('figcraft', 'a.figcraft'), 'a.figcraft', doc('figcraft')), true);
  assert.equal(mayWrite(frame('markdown', 'a.figcraft'), 'a.figcraft', doc('figcraft')), false, "another viewer's file");
  assert.equal(mayWrite(frame('figma', 'a.figcraft'), 'a.figcraft', doc('figcraft')), false);
  assert.equal(mayWrite(frame('figcraft', 'a.figcraft'), 'a.figcraft', undefined), false, 'no such open file');
  assert.equal(mayWrite(frame('', 'a'), 'a', doc('')), false);
  assert.equal(mayWrite(frame('figcraft', 'a.figcraft'), 'a.figcraft', { file: { write: true } }), false, 'a file shown as code');
  assert.equal(mayWrite(undefined, 'a.figcraft', doc('figcraft')), false);
});

test('and only one it was shown: not another open file of the same viewer (T14)', () => {
  const f = frame('figcraft', 'a.figcraft');
  assert.equal(mayWrite(f, 'b.figcraft', doc('figcraft')), false, 'open in Crew, never shown in this frame');
  f.shown.add('b.figcraft'); // shown next: a write still on its way for the first one goes on
  assert.equal(mayWrite(f, 'a.figcraft', doc('figcraft')), true);
  assert.equal(mayWrite(f, 'b.figcraft', doc('figcraft')), true);
  f.shown.delete('a.figcraft'); // closed
  assert.equal(mayWrite(f, 'a.figcraft', doc('figcraft')), false);
  assert.equal(mayWrite({ slug: 'figcraft' }, 'a.figcraft', doc('figcraft')), false, 'a frame without its list');
});

test('main.js keeps each frame\'s list: added when shown, taken out when the file closes or is renamed', () => {
  const main = readFileSync(new URL('../../src/Crew.App/DiffView/src/main.js', import.meta.url), 'utf8');
  assert.match(main, /shown: new Set\(\)/);
  assert.match(main, /f\.shown\.add\(d\.path\)/);
  assert.match(main, /function closeDoc[\s\S]{0,400}f\.shown\.delete\(path\)/);
  assert.match(main, /function renameDoc[\s\S]{0,300}f\.shown\.delete\(from\)/);
  assert.match(main, /!mayWrite\(f, m\.doc, docs\.get\(m\.doc\)\)/);
});

test('nor one that is read-only, or that Crew gave no write', () => {
  const f = frame('figcraft', 'a.figcraft');
  assert.equal(mayWrite(f, 'a.figcraft', doc('figcraft', { readOnly: true })), false);
  assert.equal(mayWrite(f, 'a.figcraft', doc('figcraft', { file: { write: false } })), false);
  assert.equal(mayWrite(f, 'a.figcraft', doc('figcraft', { file: null })), false);
});

test('bytes go as base64, up to what one message carries', () => {
  const b = new Uint8Array([0, 1, 2, 250, 255]);
  assert.equal(base64(b), Buffer.from(b).toString('base64'));
  assert.equal(base64(new Uint8Array(0)), '');
  assert.equal(base64(new Uint8Array(11), 10), null, 'over the limit: refused, not thrown');
  assert.equal(base64('not bytes'), null);
});

test('the limit is the same in the page, the bridge and Crew', () => {
  assert.equal(MAX_BYTES, 256 * 1024 * 1024);
  const cs = readFileSync(new URL('../../src/Crew.Core/Handlers/ViewerWrites.cs', import.meta.url), 'utf8');
  assert.match(cs, /public const long MaxBytes = 256L \* 1024 \* 1024;/);
  const page = readFileSync(new URL('../../src/Crew.App/HandlerGallery/_shared/crew-handler.js', import.meta.url), 'utf8');
  assert.match(page, /const MAX_BYTES = 256 \* 1024 \* 1024;/);
});
