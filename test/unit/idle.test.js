import test from 'node:test';
import assert from 'node:assert/strict';
import { Idle } from '../../src/idle.js';

test('a window gets a minute to appear', () => {
  const i = new Idle(0);
  assert.equal(i.done(50000, 0, false), false);
  assert.equal(i.done(69000, 0, false), true);
});
test('once a window has been seen, closing it ends the engine within seconds', () => {
  const i = new Idle(0);
  i.done(3000, 1, false);
  assert.equal(i.done(8000, 0, false), false, 'a page reload must survive');
  assert.equal(i.done(12000, 0, false), true);
});
test('background watching keeps it running', () => {
  const i = new Idle(0);
  i.done(3000, 1, true);
  assert.equal(i.done(9e6, 0, true), false);
});
test('opening again gives a new minute', () => {
  const i = new Idle(0);
  i.done(3000, 1, true); i.expect(100000);
  assert.equal(i.done(150000, 0, false), false);
});
