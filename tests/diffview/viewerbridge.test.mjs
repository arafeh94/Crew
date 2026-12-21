// What a viewer frame may ask of Crew (src/Crew.App/DiffView/src/viewerbridge.js): a write only to a file its own
// handler shows, that Crew let it write, and that isn't read-only (Crew checks the meta.json's "writes" again); bytes
// only as many as one message carries, refused here rather than lost.
// Run: node --test tests/diffview
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { mayWrite, base64, MAX_BYTES } from '../../src/Crew.App/DiffView/src/viewerbridge.js';

const doc = (slug, o = {}) => ({ viewer: { slug }, readOnly: false, file: { write: true }, ...o });

test('a frame writes only a file its own viewer shows', () => {
  assert.equal(mayWrite('figcraft', doc('figcraft')), true);
  assert.equal(mayWrite('markdown', doc('figcraft')), false, "another viewer's file");
  assert.equal(mayWrite('figma', doc('figcraft')), false);
  assert.equal(mayWrite('figcraft', undefined), false, 'no such open file');
  assert.equal(mayWrite('', doc('')), false);
  assert.equal(mayWrite('figcraft', { file: { write: true } }), false, 'a file shown as code');
});

test('nor one that is read-only, or that Crew gave no write', () => {
  assert.equal(mayWrite('figcraft', doc('figcraft', { readOnly: true })), false);
  assert.equal(mayWrite('figcraft', doc('figcraft', { file: { write: false } })), false);
  assert.equal(mayWrite('figcraft', doc('figcraft', { file: null })), false);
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
