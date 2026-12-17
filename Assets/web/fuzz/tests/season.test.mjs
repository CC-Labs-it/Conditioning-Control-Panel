import test from 'node:test';
import assert from 'node:assert/strict';
import { isChristmas } from '../sim/season.js';

const live = { hostname: 'tc.cclabs.app', search: '' };

test('Christmas runs from 15 December 2026 to the end of 6 January 2027 on the player\'s clock', () => {
  assert.equal(isChristmas({ ...live, now: new Date(2026, 11, 14, 23, 59, 59) }), false);
  assert.equal(isChristmas({ ...live, now: new Date(2026, 11, 15, 0, 0, 0) }), true);
  assert.equal(isChristmas({ ...live, now: new Date(2027, 0, 6, 23, 59, 59) }), true);
  assert.equal(isChristmas({ ...live, now: new Date(2027, 0, 7, 0, 0, 0) }), false);
  assert.equal(isChristmas({ ...live, now: new Date(2027, 11, 25) }), false);
});

test('the preview switch works on a local address and never on the live site', () => {
  const july = new Date(2026, 6, 1), xmas = new Date(2026, 11, 25);
  assert.equal(isChristmas({ hostname: 'localhost', search: '?season=christmas', now: july }), true);
  assert.equal(isChristmas({ hostname: 'localhost', search: '?season=off', now: xmas }), false);
  assert.equal(isChristmas({ hostname: 'tc.cclabs.app', search: '?season=christmas', now: july }), false);
  assert.equal(isChristmas({ hostname: 'tc.cclabs.app', search: '?season=off', now: xmas }), true);
});
