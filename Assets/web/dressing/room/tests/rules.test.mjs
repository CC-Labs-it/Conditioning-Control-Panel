// The dressing room's pure rules (../rules.js). Run: node --test Assets/web/dressing/room/tests/
import test from 'node:test';
import assert from 'node:assert/strict';
import { SLOT, putOnPieces, takesOff, takesOffLine, wearKept, masterGain, cheapestOf, lookStep, putSlot, SLOTS_BASIC, SLOTS_PRIME,
  withAppExcludes, putOnWorn, keptPieces, removeWorn, keepWearable, setWearable, shouldRunLoop, canTakeThumbnails, PHOTO_CHUNK_CHARS, photoFrames } from '../rules.js';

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

test('a partial purchase keeps the new boots and restores compatible clothes when a Prime suit comes off', () => {
  const previous = ['w:naomi_top', 'w:boots_kiera'];
  const trial = ['w:leather_catsuit', 'w:boots_maddy'];
  const owned = new Set(previous);
  const save = () => keptPieces(trial, previous, (id) => owned.has(id), cat, rule);
  assert.deepEqual(save(), previous);
  owned.add('w:boots_maddy');
  assert.deepEqual(save(), ['w:naomi_top', 'w:boots_maddy']);
  owned.add('w:leather_catsuit');
  assert.deepEqual(save(), trial);
});

test('a partial purchase becomes the fallback for a second locked preview before close', () => {
  const owned = new Set(['w:naomi_top']);
  let previous = [...owned];
  const note = (boots) => {
    previous = keptPieces(['w:leather_catsuit', boots], previous, (id) => owned.has(id), cat, rule);
  };
  note('w:boots_maddy');
  owned.add('w:boots_maddy');
  note('w:boots_maddy');
  note('w:boots_shay');
  assert.deepEqual(previous, ['w:naomi_top', 'w:boots_maddy']);
});

test('taking off owned boots during an unrelated trial does not restore them on close', () => {
  const look = { pieces: ['w:leather_catsuit', 'w:boots_maddy'] };
  const saved = { pieces: ['w:naomi_top', 'w:boots_maddy'] };
  removeWorn(look, saved, (id) => id === 'w:boots_maddy');
  assert.deepEqual(look.pieces, ['w:leather_catsuit']);
  assert.deepEqual(keptPieces(look.pieces, saved.pieces, (id) => id !== 'w:leather_catsuit', cat, rule), ['w:naomi_top']);
});

test('a partial purchase respects wear exclusions and rechecks ownership of the previous outfit', () => {
  const previous = ['w:naomi_top', 'w:naomi_jeans', 'w:boots_maddy'];
  const trial = ['w:boots_kiera', 'w:harness_collar'];
  const keep = (id) => id !== 'w:harness_collar' && id !== 'w:naomi_top';
  assert.deepEqual(keptPieces(trial, previous, keep, cat, rule), ['w:boots_kiera']);
  assert.deepEqual(keptPieces(trial, null, keep, cat, rule), ['w:boots_kiera']);
  assert.deepEqual(keptPieces([], previous, keep, cat, rule), []);
});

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

// avfix-1215: the built-in pieces take part in the wear index's rules through its `builtIn` entries, as the room's
// rule reads them (room.js wearRule), so the card and the pick agree with what the add-ons show.
const BUILTIN = { outfit_warrior_gloves: { layer: 'main', zones: ['hands'] }, outfit_warrior_boots: { layer: 'footwear', zones: ['feet'] },
  outfit_warrior_pants: { layer: 'main', zones: ['hips', 'thighs', 'calves'] } };
const WEAR2 = [...WEAR,
  { id: 'kiera_jumper', label: 'High neck jumper', slot: 'top', layer: 'main', zones: ['chest', 'waist', 'neck'], excludes: ['outfit_warrior_gloves'] },
  { id: 'catsuit2', label: 'Leather catsuit', slot: 'full', layer: 'main', zones: ['neck', 'chest', 'waist', 'hips', 'thighs', 'calves'], excludes: ['outfit_warrior_boots'] },
  { id: 'boots_shay', label: 'Ankle boots', slot: 'feet', layer: 'footwear', zones: ['feet'] },
];
const cat2 = new Map(cat);
for (const w of WEAR2.slice(WEAR.length)) cat2.set('w:' + w.id, { id: 'w:' + w.id, wid: w.id, src: 'wear', label: w.label, slot: SLOTS[w.slot], clears: [] });
for (const [id, slot] of [['outfit_warrior_gloves', 'hands'], ['outfit_warrior_boots', 'shoes'], ['outfit_warrior_pants', 'bottom']]) cat2.set(id, { id, src: 'builtin', slot });
const rule2 = (id) => withAppExcludes(WEAR2.find((w) => w.id === id) || (BUILTIN[id] ? { id, ...BUILTIN[id] } : null));

test('avfix-1215 fault 4: a bought jumper that crosses the built-in gloves takes them off, and the card says so', () => {
  const warrior = ['outfit_warrior_pants', 'outfit_warrior_boots', 'outfit_warrior_gloves'];
  assert.deepEqual(takesOff(warrior, 'w:kiera_jumper', cat2, rule2), ['outfit_warrior_gloves']);
  assert.deepEqual(putOnWorn(warrior, 'w:kiera_jumper', cat2, rule2), ['outfit_warrior_pants', 'outfit_warrior_boots', 'w:kiera_jumper']);
  // and the other way round: the gloves put back on take the jumper off (the later stays)
  assert.deepEqual(putOnWorn(['outfit_warrior_pants', 'w:kiera_jumper'], 'outfit_warrior_gloves', cat2, rule2), ['outfit_warrior_pants', 'outfit_warrior_gloves']);
  // a built-in piece the rule does not know passes as before
  assert.deepEqual(keepWearable(['base_bra', 'outfit_unknown', 'w:boots_maddy'], new Map([...cat2, ['outfit_unknown', { id: 'outfit_unknown', src: 'builtin', slot: 'belt' }]]), rule2), ['base_bra', 'outfit_unknown', 'w:boots_maddy']);
});

test('avfix-1215 fault 6: the catsuit over the built-in boots takes the boots off instead of hiding itself', () => {
  assert.deepEqual(takesOff(['outfit_warrior_boots', 'outfit_warrior_gloves'], 'w:catsuit2', cat2, rule2), ['outfit_warrior_boots']);
});

test('avfix-1215 fault 6: a ready-made look keeps its biggest piece when two of its own pieces are never worn together', () => {
  const app = (id) => withAppExcludes(rule(id));
  // the Catsuit look: suit, harness collar, boots. The app keeps the collar off the suit (bug 28), and the suit stays.
  assert.deepEqual(setWearable(['w:leather_catsuit', 'w:harness_collar', 'w:boots_maddy'], cat, app), ['w:leather_catsuit', 'w:boots_maddy']);
  assert.deepEqual(setWearable(['w:harness_collar', 'w:leather_catsuit', 'w:boots_maddy'], cat, app), ['w:leather_catsuit', 'w:boots_maddy']);
  // a look whose pieces all go together is put on whole, in its own order
  assert.deepEqual(setWearable(['w:naomi_top', 'w:naomi_jeans', 'w:boots_maddy'], cat, app), ['w:naomi_top', 'w:naomi_jeans', 'w:boots_maddy']);
  // a tie keeps the later piece, as a pick does
  assert.deepEqual(setWearable(['w:boots_maddy', 'w:boots_kiera'], cat, app), ['w:boots_kiera']);
});

test('2026-12-15 slot head: one hat, head band or pair of ears at a time, worn with any outfit', () => {
  assert.equal(SLOT.head, 'head');
  const head = [
    { id: 'santa_hat', label: 'Santa hat', slot: 'head', layer: 'accessory', zones: ['head'] },
    { id: 'antlers', label: 'Reindeer antlers', slot: 'head', layer: 'accessory', zones: ['head'] },
    { id: 'santa_dress', label: 'Santa dress', slot: 'dress', layer: 'main', zones: ['chest', 'waist', 'hips', 'thighs'] },
    { id: 'choker_evie', label: 'Choker', slot: 'neck', layer: 'accessory', zones: ['neck'] },
  ];
  const c = new Map(head.map((w) => ['w:' + w.id, { id: 'w:' + w.id, wid: w.id, src: 'wear', label: w.label, slot: SLOT[w.slot], clears: [] }]));
  const r = (id) => head.find((w) => w.id === id) || null;
  // a second head piece takes the first off, by the room's slot rule and by the wear index's layer and zone rule
  assert.deepEqual(putOnPieces(['w:santa_dress', 'w:santa_hat'], 'w:antlers', c), ['w:santa_dress', 'w:antlers']);
  assert.deepEqual(putOnWorn(['w:santa_dress', 'w:santa_hat', 'w:choker_evie'], 'w:antlers', c, r), ['w:santa_dress', 'w:choker_evie', 'w:antlers']);
  assert.deepEqual(wearKept(['santa_hat', 'choker_evie', 'antlers'], r), ['choker_evie', 'antlers']);
  // a head piece takes nothing else off, and nothing else takes it off
  assert.deepEqual(takesOff(['w:santa_dress', 'w:choker_evie'], 'w:santa_hat', c, r), []);
  assert.deepEqual(takesOff(['w:santa_hat'], 'w:santa_dress', c, r), []);
});

test('2026-12-16 join: a hat and the ruffle harness are worn together', () => {
  const w = [
    { id: 'santa_hat', label: 'Santa hat', slot: 'head', layer: 'accessory', zones: ['head'] },
    { id: 'harness_ruffle', label: 'Ruffle harness', slot: 'harness', layer: 'over', zones: ['chest'] },
  ];
  const c = new Map(w.map((x) => ['w:' + x.id, { id: 'w:' + x.id, wid: x.id, src: 'wear', label: x.label, slot: SLOT[x.slot] || 'other', clears: [] }]));
  const r = (id) => w.find((x) => x.id === id) || null;
  assert.deepEqual(putOnPieces(['w:santa_hat'], 'w:harness_ruffle', c), ['w:santa_hat', 'w:harness_ruffle']);
  assert.deepEqual(putOnPieces(['w:harness_ruffle'], 'w:santa_hat', c), ['w:harness_ruffle', 'w:santa_hat']);
  assert.deepEqual(takesOff(['w:santa_hat'], 'w:harness_ruffle', c, r), []);
  assert.deepEqual(takesOff(['w:harness_ruffle'], 'w:santa_hat', c, r), []);
  assert.deepEqual(wearKept(['santa_hat', 'harness_ruffle'], r), ['santa_hat', 'harness_ruffle']);
});

test('video playback pauses the 3D render loop and background thumbnails, and resumes cleanly when cleared', () => {
  assert.equal(shouldRunLoop({ open: true, revealed: true, hostPaused: false, hidden: false }), true);
  assert.equal(shouldRunLoop({ open: true, revealed: true, hostPaused: true, hidden: false }), false);
  assert.equal(shouldRunLoop({ open: true, revealed: true, hostPaused: false, hidden: true }), false);
  assert.equal(shouldRunLoop({ open: false, revealed: true, hostPaused: false, hidden: false }), false);
  assert.equal(shouldRunLoop({ open: true, revealed: false, hostPaused: false, hidden: false }), false);
  assert.equal(shouldRunLoop({ open: true, revealed: false, revealing: true, hostPaused: false, hidden: false }), true);
  assert.equal(shouldRunLoop({ open: true, revealed: false, revealing: true, hostPaused: false, hidden: true }), false);
  assert.equal(shouldRunLoop({ open: true, revealed: false, revealing: true, hostPaused: true, hidden: false }), false);
  assert.equal(shouldRunLoop({ open: false, revealed: false, revealing: true, hostPaused: false, hidden: false }), false);

  assert.equal(canTakeThumbnails({ hostPaused: false, hidden: false, width: 640, height: 480 }), true);
  assert.equal(canTakeThumbnails({ hostPaused: true, hidden: false, width: 640, height: 480 }), false);
  assert.equal(canTakeThumbnails({ hostPaused: false, hidden: true, width: 640, height: 480 }), false);
  assert.equal(canTakeThumbnails({ hostPaused: false, hidden: false, width: 0, height: 480 }), false);
  assert.equal(canTakeThumbnails({ hostPaused: false, hidden: false, width: 640, height: 0 }), false);
});

test('photoFrames keeps small PNGs as one photo frame and chunks large PNGs well under 64 KB pipe lines', () => {
  const MAX_PIPE_LINE = 64 * 1024;
  assert.deepEqual(photoFrames(''), []);
  assert.deepEqual(photoFrames(null), []);

  const small = 'data:image/png;base64,iVBORw0KGgo=';
  assert.deepEqual(photoFrames(small, { id: 'p1' }), [{ type: 'photo', png: small }]);

  // 200 KB base64 PNG data URL must split into bounded ~32 KB photo-chunk frames.
  const large = 'data:image/png;base64,' + 'A'.repeat(200 * 1024);
  const frames = photoFrames(large, { id: 'p2' });
  assert.equal(frames.length, Math.ceil(large.length / PHOTO_CHUNK_CHARS));
  assert.ok(frames.length >= 6);
  for (let i = 0; i < frames.length; i++) {
    const f = frames[i];
    assert.equal(f.type, 'photo-chunk');
    assert.equal(f.id, 'p2');
    assert.equal(f.index, i);
    assert.equal(f.total, frames.length);
    assert.ok(f.data.length > 0 && f.data.length <= PHOTO_CHUNK_CHARS);
    assert.ok(JSON.stringify(f).length < MAX_PIPE_LINE, 'each JSON line stays safely under 64 KB');
  }
  assert.equal(frames.map((f) => f.data).join(''), large, 'reassembled chunks match original data URL');
});
