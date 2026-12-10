// The 3D companion's pieces on the counter: the server sends one 'av3d' tab with long shelves; the page shows them as
// two tabs (clothes, hair), nine to a bay, and only for a host that sends init.avatar3d true.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readState, createShop, wearFamily, TAB_ORDER } from '../state/shop.js';
import { pictureOf } from '../sheet/pictures.js';
import { tabKey, itemName, makeT } from '../state/strings.js';

const row = (id) => ({ id, tier: 'M', priceSp: 360, grants: ['cos.' + id], owned: null, sale: 'on' });
const wear = Array.from({ length: 29 }, (_, i) => row(`av3d.wear.piece-${i}`));
const hair = Array.from({ length: 12 }, (_, i) => row(`av3d.hair.style-${i}`));
const body = (shelves) => ({
  ok: true, sp: 500, tier: 1, week: '2026-W50', catalogVersion: 'cv', prizes: { revision: 1, grants: [] },
  tabs: [{ id: 'kart', shelves: [{ rows: [row('kart.body.petal')] }] }, { id: 'av3d', shelves }],
});

test('av3d true: one server tab becomes her clothes and hair tabs, first, nine to a bay, in the server order', () => {
  const st = readState(body([{ rows: wear }, { rows: hair }]), { av3d: true });
  assert.deepEqual(st.tabs.map((t) => t.id), ['av3d', 'av3d-hair', 'kart']);
  const [clothes, hairs] = st.tabs;
  assert.deepEqual(clothes.shelves.map((s) => s.rows.length), [9, 9, 9, 2]);
  assert.deepEqual(hairs.shelves.map((s) => s.rows.length), [9, 3]);
  assert.equal(clothes.shelves[3].rows[1].id, 'av3d.wear.piece-28');
  assert.equal(hairs.shelves[1].rows[2].id, 'av3d.hair.style-11');
});

test('one long shelf with both kinds mixed splits the same way', () => {
  const st = readState(body([{ rows: [...hair.slice(0, 2), ...wear, ...hair.slice(2)] }]), { av3d: true });
  assert.equal(st.tabs[0].shelves.flatMap((s) => s.rows).length, 29);
  assert.equal(st.tabs[1].shelves.flatMap((s) => s.rows).length, 12);
});

test('av3d false, and the default (the website, the phone, WPF): her tabs never show', () => {
  for (const st of [readState(body([{ rows: wear }, { rows: hair }]), { av3d: false }), readState(body([{ rows: wear }]))]) {
    assert.deepEqual(st.tabs.map((t) => t.id), ['kart']);
  }
});

test('a server tab named av3d-hair is never read as hers', () => {
  const b = body([{ rows: wear }]);
  b.tabs.push({ id: 'av3d-hair', shelves: [{ rows: [row('kart.body.trinket')] }] });
  const st = readState(b, { av3d: true });
  assert.deepEqual(st.tabs.map((t) => t.id), ['av3d', 'kart']);
});

test('createShop passes the switch through', async () => {
  const request = async () => body([{ rows: wear }, { rows: hair }]);
  const on = createShop({ request, newIdem: () => 'i', av3d: true, wears: ['av3d'] });
  await on.load();
  assert.deepEqual(on.tabs(), ['av3d', 'av3d-hair', 'kart']);
  const off = createShop({ request, newIdem: () => 'i' });
  await off.load();
  assert.deepEqual(off.tabs(), ['kart']);
});

test('her pieces wear as their own family, have names, pictures from her pack and Rain\'s translated tab names', () => {
  assert.equal(wearFamily('av3d.wear.latex-suit'), 'av3d');
  assert.equal(wearFamily('av3d.hair.lyra'), 'av3d');
  assert.equal(pictureOf('av3d.wear.latex-suit'), '../dressing/build/shop/av3d.wear.latex-suit.webp');
  assert.equal(pictureOf('av3d.wear.../x'), null);
  assert.equal(tabKey('av3d'), 'shop_tab_rain_clothes');
  assert.equal(tabKey('av3d-hair'), 'shop_tab_rain_hair');
  const t = makeT({}, 'Scarlett');
  assert.equal(itemName(t, 'av3d.wear.latex-suit'), 'Latex bodysuit and gloves');   // the room's own label
  assert.equal(itemName(t, 'av3d.hair.lyra'), 'Side sweep');
  assert.equal(t(tabKey('av3d')), 'Scarlett: clothes');
  assert.ok(TAB_ORDER.indexOf('av3d') < TAB_ORDER.indexOf('rain-clothes'));
});
