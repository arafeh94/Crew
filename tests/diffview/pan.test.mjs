import { test } from 'node:test';
import assert from 'node:assert/strict';
import { panned } from '../../src/Crew.App/DiffView/src/pan.js';

test('the code follows the pointer: dragged up and left, it scrolls down and right', () => {
  const start = { left: 40, top: 300 };
  assert.deepEqual(panned(start, { x: 500, y: 500 }, { x: 470, y: 380 }), { left: 70, top: 420 });
});

test('dragged down and right past the start, it stops at the top and the left edge', () => {
  assert.deepEqual(panned({ left: 10, top: 20 }, { x: 0, y: 0 }, { x: 50, y: 90 }), { left: 0, top: 0 });
});
