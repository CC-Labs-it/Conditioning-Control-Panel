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

const css = readFileSync(new URL('../room.css', import.meta.url), 'utf8');

test('avfix-1215 (owner pick B): clothes sort by slot, in this order, each piece once, sets only in Looks', () => {
  assert.match(room, /const GROUPS = \[\['top', 'Tops', 'Top'\], \['bottom', 'Bottoms', 'Bottom'\], \['dress', 'Dresses', 'Dress'\], \['legs', 'Legs', 'Legs'\], \['shoes', 'Shoes', 'Shoes'\],\s*\['extra', 'Extras', 'Extras'\], \['under', 'Underwear', 'Under'\]\];/);
  const body = room.slice(room.indexOf('function rackClothes('), room.indexOf('// Any colour (owner 2026-12-10)'));
  assert.match(body, /const all = items\('piece'\)\.filter\(show\);/, 'every piece of her catalogue once');
  assert.doesNotMatch(body, /sets\./, 'no set groups on the Clothes rack');
  assert.doesNotMatch(body, /Put on all/);
});

test('avfix-1215 (owner pick B): no rotating set colours and no "Takes off" line on a card', () => {
  assert.doesNotMatch(room, /FAMS/);
  assert.doesNotMatch(room, /el\('span', 'off'/);
  assert.doesNotMatch(css, /--cubby, #2d1a45\)|var\(--fam, #b99cff\)/, 'card cubbies and planks take no section colour');
});

test('avfix-1215 (owner pick B): a cross on a row of the On her list takes that one piece off through the same pick as its card', () => {
  assert.match(room, /x\.addEventListener\('click', \(\) => \{ focusCross = \[\.\.\.wl\.querySelectorAll\('\.x'\)\]\.indexOf\(x\); pick\(id, r\); \}\);/);
  assert.match(room, /function paintDock\(\) \{ \$\('undo'\)\.disabled = !dirty\(\); noteKept\(\); paintOnHer\(\);/);
});
