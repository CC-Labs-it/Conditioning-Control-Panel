// A head piece's placement by hairstyle (../../viewer/addons/placement.js). Run: node --test Assets/web/dressing/room/tests/
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { placementFor, placementKey, movePoint, OWN_HAIR } from '../../viewer/addons/placement.js';

// The santa hat's row as the fit writes it: built for flat hair, a bigger hat tilted back 14 degrees on the bun styles.
const k = 1.0714286, c = Math.cos((14 * Math.PI) / 180) * k, s = Math.sin((14 * Math.PI) / 180) * k;
const BUN = [k, 0, 0, 0, 0, c, -s, 0, 0, s, c, 0, 0, -0.0399397, 0.4180179, 1];
const hat = { id: 'santa_hat', slot: 'head', byHair: [{ hair: ['own', 'quinn', 'naomi'], matrix: BUN }] };

test('the bun placement goes with the listed hairstyles and her own updo, the built one with every other style', () => {
  assert.equal(placementFor(hat, 'quinn'), BUN);
  assert.equal(placementFor(hat, 'naomi'), BUN);
  assert.equal(placementFor(hat, OWN_HAIR), BUN);
  assert.equal(placementFor(hat, null), BUN, 'no bought hair means her own updo');
  for (const h of ['lyra', 'vera', 'monica', 'rosie', 'lelanie', 'ashley', 'nadia', 'riley', 'annika', 'madeline', 'glinda']) {
    assert.equal(placementFor(hat, h), null, h);
  }
});

test('a piece without byHair, or with a broken row, keeps the placement it was built at', () => {
  assert.equal(placementFor({ id: 'bunny_ears' }, 'quinn'), null);
  assert.equal(placementFor(null, 'quinn'), null);
  assert.equal(placementFor({ byHair: [{ hair: ['quinn'], matrix: [1, 0, 0] }] }, 'quinn'), null);
  assert.equal(placementFor({ byHair: [{ hair: 'quinn', matrix: BUN }] }, 'quinn'), null);
});

test('the key tells a change of placement from a change of hair that keeps it', () => {
  assert.equal(placementKey(null), '');
  assert.equal(placementKey(placementFor(hat, 'lyra')), placementKey(placementFor(hat, 'vera')));
  assert.equal(placementKey(placementFor(hat, 'quinn')), placementKey(placementFor(hat, 'naomi')));
  assert.notEqual(placementKey(placementFor(hat, 'quinn')), placementKey(placementFor(hat, 'lyra')));
});

test('the move lifts the front of the hat and keeps it centred, column-major like three.js', () => {
  const front = [0, 1.76, 0.14], back = [0, 1.69, -0.08];
  const [fx, fy] = movePoint(BUN, front);
  const [bx, by] = movePoint(BUN, back);
  assert.ok(Math.abs(fx) < 1e-9 && Math.abs(bx) < 1e-9);
  assert.ok(fy - front[1] > 0.04, 'the front band rides up over the bun');
  assert.ok(Math.abs(by - back[1]) < 0.02, 'the back stays near the nape');
  assert.deepEqual(movePoint([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0.1, 0.2, 0.3, 1], [1, 2, 3]).map((v) => +v.toFixed(9)), [1.1, 2.2, 3.3]);
});

test('the add-ons place the piece when it loads and on every change of hair, and the tube bake wears the same add-ons', () => {
  const addons = readFileSync(new URL('../../viewer/addons/addons.js', import.meta.url), 'utf8');
  assert.match(addons, /import \{ placementFor, placementKey \} from '\.\/placement\.js';/);
  const applyHair = addons.slice(addons.indexOf('function applyHair()'), addons.indexOf('function applyHair()') + 400);
  assert.match(applyHair, /placeByHair\(w\)/, 'applyHair re-places every loaded piece');
  assert.match(addons, /if \(kind === 'wear'\) placeByHair\(rec\);/, 'a piece put on after the hair is placed at load');
  // a live change of hair moved the hat 5 cm down when this read bindMatrixInverse (it follows her lift in the scene)
  const place = addons.slice(addons.indexOf('function placeByHair('), addons.indexOf('function placeByHair(') + 2000);
  assert.match(place, /copy\(mesh\.bindMatrix\)\.invert\(\)/);
  assert.doesNotMatch(place, /copy\(mesh\.bindMatrixInverse\)/);
  const bake = readFileSync(new URL('../../bake/bake.js', import.meta.url), 'utf8');
  assert.match(bake, /import\('\.\.\/viewer\/addons\/addons\.js'\)/);
});
