// The dressing room's pure rules (../rules.js). Run: node --test Assets/web/dressing/room/tests/
import test from 'node:test';
import assert from 'node:assert/strict';
import { putOnPieces, takesOff, takesOffLine, wearKept, masterGain, cheapestOf, lookStep, putSlot, SLOTS_BASIC, SLOTS_PRIME,
  withAppExcludes, putOnWorn, keepWearable } from '../rules.js';

test('round 3 (Mort): saved outfit slots, 3 for Basic and 6 for Prime, kept as the shortest list', () => {
  assert.equal(SLOTS_BASIC, 3);
  assert.equal(SLOTS_PRIME, 6);
  const a = { v: 1, look: 'pinup' }, b = { v: 1, look: 'custom' };
  assert.deepEqual(putSlot([], 2, a), [null, null, a]);
  assert.deepEqual(putSlot([null, null, a], 0, b), [b, null, a]);
  assert.deepEqual(putSlot([b, null, a], 2, null), [b]);       // emptying the last drops the trailing gaps
  assert.deepEqual(putSlot([b], 6, a), [b]);                   // past the sixth slot: nothing changes
  assert.deepEqual(putSlot([b], -1, a), [b]);
});

test('round 3 (SOD): a bookmarked look saves for its cheapest buyable piece, then the next, and ends when all are owned', () => {
  const price = { a: 360, b: 120, c: 120, d: 730 };
  const p = (id) => price[id];
  assert.equal(cheapestOf(['a', 'b', 'c'], p), 'b');                 // ties keep the look's order
  assert.equal(cheapestOf([], p), null);
  const base = { goalMine: false, goalElsewhere: false };
  assert.deepEqual(lookStep({ ...base, missing: ['a', 'b', 'd'], can: ['a', 'b', 'd'] }, p), { save: 'b' });
  assert.equal(lookStep({ ...base, missing: ['a', 'd'], can: ['a', 'd'], goalMine: true }, p), 'wait');
  assert.equal(lookStep({ ...base, missing: ['a'], can: ['a'], goalElsewhere: true }, p), 'wait');   // the player moved it
  assert.equal(lookStep({ ...base, missing: ['d'], can: [] }, p), 'wait');                         // a Prime piece, not Prime
  assert.equal(lookStep({ ...base, missing: [], can: [] }, p), 'done');
});

test('bug 47: the room follows the app master volume, and 0 is silent', () => {
  assert.equal(masterGain(0), 0);
  assert.equal(masterGain(-1), 0);
  assert.equal(masterGain(1), 1);
  assert.ok(Math.abs(masterGain(0.14) - 0.0524) < 0.001);   // Mort's master: the app's one-shot law, 1.5 curve
  assert.equal(masterGain(0.01), 0.05);                      // the 5 percent floor above 0
  assert.equal(masterGain(undefined), 1);                    // a host that sends no master: as before
});

// The wear index entries as her files carry them (build/wear/index.json, trimmed to the rule fields), and the room's
// catalogue built from them the way room.js buildCatalogue does.
const WEAR = [
  { id: 'naomi_jeans', label: 'Jeans and belt', slot: 'bottom', layer: 'main', zones: ['hips', 'thighs', 'calves'], excludes: ['outfit_warrior_belt', 'outfit_warrior_boots', 'shoes_dakota', 'underdress'] },
  { id: 'naomi_top', label: 'Tank top', slot: 'top', layer: 'main', zones: ['chest', 'waist'] },
  { id: 'boots_kiera', label: 'Over-knee boots', slot: 'feet', layer: 'footwear', zones: ['feet'], excludes: ['leather_catsuit', 'naomi_jeans'] },
  { id: 'boots_maddy', label: 'Chunky ankle boots', slot: 'feet', layer: 'footwear', zones: ['feet'] },
  { id: 'leather_catsuit', label: 'Leather catsuit', slot: 'full', layer: 'main', zones: ['neck', 'chest', 'waist', 'hips', 'thighs', 'calves'] },
  { id: 'harness_collar', label: 'Harness collar', slot: 'harness', layer: 'over', zones: ['neck', 'chest'], excludes: ['naomi_top'] },
];
const SLOTS = { bottom: 'bottom', top: 'top', feet: 'shoes', full: 'full' };
const cat = new Map(WEAR.map((w) => ['w:' + w.id, { id: 'w:' + w.id, wid: w.id, src: 'wear', label: w.label, slot: SLOTS[w.slot], clears: [] }]));
cat.set('base_bra', { id: 'base_bra', src: 'builtin', slot: 'utop', base: true });
const rule = (wid) => WEAR.find((w) => w.id === wid) || null;

test('bug 28 (owner pick): the harness collar and the leather catsuit are never worn together, and the card says so first', () => {
  const app = (wid) => withAppExcludes(rule(wid));
  assert.deepEqual(app('harness_collar').excludes, ['naomi_top', 'leather_catsuit']);   // her own pairs kept, one added
  assert.equal(app('boots_maddy'), rule('boots_maddy'));                                 // every other entry as it came
  assert.equal(app('nope'), null);
  // the card before the pick, both ways round
  assert.deepEqual(takesOff(['w:leather_catsuit', 'w:boots_maddy'], 'w:harness_collar', cat, app), ['w:leather_catsuit']);
  assert.deepEqual(takesOff(['w:harness_collar'], 'w:leather_catsuit', cat, app), ['w:harness_collar']);
  // what the pick does is what the card said
  assert.deepEqual(putOnWorn(['w:leather_catsuit', 'w:boots_maddy'], 'w:harness_collar', cat, app), ['w:boots_maddy', 'w:harness_collar']);
  assert.deepEqual(putOnWorn(['w:harness_collar'], 'w:leather_catsuit', cat, app), ['w:leather_catsuit']);
  // her own files alone keep them together (the fault the owner saw), so the app rule is what parts them
  assert.deepEqual(takesOff(['w:leather_catsuit'], 'w:harness_collar', cat, rule), []);
  // a saved look or outfit slot holding both comes back with the later piece only
  assert.deepEqual(keepWearable(['w:leather_catsuit', 'w:boots_maddy', 'w:harness_collar'], cat, app), ['w:boots_maddy', 'w:harness_collar']);
  assert.deepEqual(keepWearable(['base_bra', 'w:boots_maddy'], cat, app), ['base_bra', 'w:boots_maddy']);
});

test('bug 16: the over-knee boots name the jeans and belt before the pick', () => {
  const worn = ['w:naomi_top', 'w:naomi_jeans'];
  assert.deepEqual(takesOff(worn, 'w:boots_kiera', cat, rule), ['w:naomi_jeans']);
  assert.equal(takesOffLine(['Jeans and belt']), 'Takes off: Jeans and belt');
});

test('a piece that sits beside everything takes nothing off', () => {
  assert.deepEqual(takesOff(['w:naomi_top', 'w:naomi_jeans'], 'w:boots_maddy', cat, rule), []);
  assert.equal(takesOffLine([]), null);
});

test('the same slot replaces, and a catsuit takes the top and the jeans', () => {
  assert.deepEqual(takesOff(['w:boots_maddy'], 'w:boots_kiera', cat, rule), ['w:boots_maddy']);
  assert.deepEqual(takesOff(['w:naomi_top', 'w:naomi_jeans', 'w:boots_maddy'], 'w:leather_catsuit', cat, rule), ['w:naomi_top', 'w:naomi_jeans']);
});

test('a piece already worn or a base piece says nothing', () => {
  assert.deepEqual(takesOff(['w:boots_kiera'], 'w:boots_kiera', cat, rule), []);
  assert.deepEqual(takesOff(['w:naomi_top'], 'base_bra', cat, rule), []);
});

test('what the card says is what the pick does: the add-ons keep exactly the rest', () => {
  const worn = ['w:naomi_top', 'w:naomi_jeans'];
  const after = putOnPieces(worn, 'w:boots_kiera', cat);
  const kept = wearKept(after.map((id) => cat.get(id).wid), rule).map((w) => 'w:' + w);
  const off = takesOff(worn, 'w:boots_kiera', cat, rule);
  assert.deepEqual(worn.filter((id) => !kept.includes(id)), off);
});
