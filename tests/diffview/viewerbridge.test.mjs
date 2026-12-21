// What a viewer frame may ask of Crew (src/Crew.App/DiffView/src/viewerbridge.js): a write only to a file its own
// handler shows, that Crew let it write, and that isn't read-only (Crew checks the meta.json's "writes" again); bytes
// only as many as one message carries, refused here rather than lost.
// Run: node --test tests/diffview
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { mayWrite, base64, MAX_BYTES, writeSent, writeAnswered, followRename } from '../../src/Crew.App/DiffView/src/viewerbridge.js';

const doc = (slug, o = {}) => ({ viewer: { slug }, readOnly: false, file: { write: true }, ...o });
const frame = (slug, shows = null) => ({ slug, doc: shows, inflight: new Map() });

test('a frame writes only a file its own viewer shows', () => {
  assert.equal(mayWrite(frame('figcraft', 'a.figcraft'), 'a.figcraft', doc('figcraft')), true);
  assert.equal(mayWrite(frame('markdown', 'a.figcraft'), 'a.figcraft', doc('figcraft')), false, "another viewer's file");
  assert.equal(mayWrite(frame('postman', 'a.figcraft'), 'a.figcraft', doc('figcraft')), false);
  assert.equal(mayWrite(frame('figcraft', 'a.figcraft'), 'a.figcraft', undefined), false, 'no such open file (closed)');
  assert.equal(mayWrite(frame('', 'a'), 'a', doc('')), false);
  assert.equal(mayWrite(frame('figcraft', 'a.figcraft'), 'a.figcraft', { file: { write: true } }), false, 'a file shown as code');
  assert.equal(mayWrite(undefined, 'a.figcraft', doc('figcraft')), false);
});

test('only the file it shows now, or one with a write still on its way from when it showed it (T14, T18)', () => {
  const f = frame('figcraft', 'a.figcraft');
  assert.equal(mayWrite(f, 'b.figcraft', doc('figcraft')), false, 'open in Crew, not shown in this frame');
  const key = writeSent(f, 'a.figcraft'); // a write sent while it shows a
  assert.equal(key, 'a.figcraft');
  f.doc = 'b.figcraft'; // then it shows b
  assert.equal(mayWrite(f, 'a.figcraft', doc('figcraft')), true, 'the write on its way for a goes on');
  assert.equal(mayWrite(f, 'b.figcraft', doc('figcraft')), true);
  assert.equal(writeSent(f, 'a.figcraft'), null, 'no new write for a file it no longer shows');
  writeAnswered(f, key);
  assert.equal(mayWrite(f, 'a.figcraft', doc('figcraft')), false, 'answered: a is no longer its');
  assert.equal(mayWrite({ slug: 'figcraft' }, 'a.figcraft', doc('figcraft')), false, 'a frame that shows nothing');
});

test('a renamed file takes its frame and its writes on their way with it', () => {
  const f = frame('figcraft', 'a.figcraft');
  writeSent(f, 'a.figcraft');
  assert.equal(followRename(f, 'a.figcraft', 'c.figcraft'), true);
  assert.equal(f.doc, 'c.figcraft');
  assert.equal(f.inflight.get('c.figcraft'), 1);
  assert.equal(mayWrite(f, 'a.figcraft', doc('figcraft')), false);
  assert.equal(followRename(f, 'x', 'y'), false, 'a file it doesn\'t show');
});

test('main.js keeps each frame\'s file and writes, and asks mayWrite before a write', () => {
  const main = readFileSync(new URL('../../src/Crew.App/DiffView/src/main.js', import.meta.url), 'utf8');
  assert.match(main, /inflight: new Map\(\)/);
  assert.match(main, /f\.doc = d\.path/);
  assert.match(main, /writeSent\(f, doc\)/);
  assert.match(main, /writeAnswered\(w\.f, w\.key\)/);
  assert.match(main, /function renameDoc[\s\S]{0,600}followRename\(f, from, to\)/);
  assert.match(main, /!mayWrite\(f, m\.doc, docs\.get\(m\.doc\)\)/);
  assert.doesNotMatch(main, /f\.shown/, 'no frame keeps the old list of every file it was shown');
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
