/* T&C 1.0.1 (owner 2026-12-02): a retired ending is never a goal. The Renewal Sky draws a retired ending star only once
 * the player has lit it, the Sticker Book's rule; the map's road's end never shows Drop (tests/guide-world.test.mjs). */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { ENDING_STARS, RETIRED_ENDING_STARS, shownEnding } from '../data/prestige.js';
import { OFF_SHELF } from '../sim/economy.js';
import { readFileSync } from 'node:fs';

test('the retired ending stars are exactly the retired endings with a star, Endless aside', () => {
  const stars = ENDING_STARS.map((e) => e.id);
  const want = stars.filter((id) => OFF_SHELF.has(id) && id !== 'onemore');
  assert.deepEqual([...RETIRED_ENDING_STARS].sort(), want.sort());
  assert.ok(RETIRED_ENDING_STARS.includes('drop'));
});

test('a retired star shows only once lit; every other star always shows', () => {
  for (const e of ENDING_STARS) {
    const retired = RETIRED_ENDING_STARS.includes(e.id);
    assert.equal(shownEnding(e.id, {}), !retired, e.id);
    assert.equal(shownEnding(e.id, { [e.id]: 1 }), true, e.id);
  }
  assert.equal(shownEnding('drop', null), false);
  assert.equal(shownEnding('onemore', {}), true, 'Endless still lights from three endings');
});

test('the Sky asks shownEnding before it places an ending star', () => {
  const src = readFileSync(new URL('../ui/prestige-sky.js', import.meta.url), 'utf8');
  assert.match(src, /ENDING_STARS\.forEach\(\(e, i\) => \{[\s\S]{0,400}PD\.shownEnding\(e\.id, p\.lit\)/);
});

test('no ending star sends a player to a route that no longer holds it', () => {
  const goEnd = ENDING_STARS.find((e) => e.id === 'go_end');
  assert.doesNotMatch(goEnd.which, /Goon theme/);
});
