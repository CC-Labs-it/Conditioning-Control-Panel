// The Clothes rack's filter row (../room.js). room.js needs a page to run, so this reads its source.
// Run: node --test Assets/web/dressing/room/tests/rack.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const room = readFileSync(new URL('../room.js', import.meta.url), 'utf8');

test('round 3 (Mort): an Owned chip shows what she can keep, only once the shop has answered', () => {
  assert.match(room, /\.\.\.\(shop\.known \? \[\['owned', 'Owned'\]\] : \[\]\)/);
  assert.match(room, /state\.filter === 'owned' \? shop\.isOwned\(it\.id\) :/);
  // the shop going quiet never leaves the rack filtered on a list it cannot read
  assert.match(room, /if \(state\.filter === 'owned' && !shop\.known\) state\.filter = 'all';/);
});
