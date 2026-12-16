// EMI's guest tile (Takeover set) reaches the phone Shop sheet: without it the sheet stood empty while she shopped.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { SHOP_GRID_SOURCES, GUEST_KEY } from '../ui/phone-shop.js';

const read = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('the sheet copies EMI\'s guest tile, keyed and tapped through to the tile itself', () => {
  assert.match(SHOP_GRID_SOURCES, /#rows > \.row\.et-guest/);
  assert.equal(GUEST_KEY, 'et-guest');
  const src = read('../ui/phone-shop.js');
  assert.match(src, /el\.classList\.contains\(GUEST_KEY\) \? GUEST_KEY/);
  assert.match(src, /key === 'locked-tile' \|\| key === GUEST_KEY\) \{ now\.click\(\); return; \}/);
  // the swarm still builds the tile with that class and puts it in the shop's rows through the guest door
  const swarm = read('../ui/unlocks/themes-b/emi-swarm.js');
  assert.match(swarm, /el\.className = 'row et-guest/);
  assert.match(swarm, /shopDoor\?\.guest\(el, tile\)/);
});
