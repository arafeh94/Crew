// What a viewer frame may ask of Crew (src/Crew.App/DiffView/src/viewerbridge.js): a write only to a file its own
// handler shows, that Crew let it write, and that isn't read-only. Crew checks the meta.json's "writes" again.
// Run: node --test tests/diffview
import test from 'node:test';
import assert from 'node:assert/strict';
import { mayWrite } from '../../src/Crew.App/DiffView/src/viewerbridge.js';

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
