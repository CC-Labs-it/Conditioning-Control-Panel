// Pass 22, lane CARDS: the pause cards c5 c6 c7 now hold the power-ups' rules, so the hand holds only the press
// (play/teach.js). Prompt 1 rises TEACH.readyAfterS after the Stillness is ready (the card comes first), the hold's
// two lines step back once the Stillness card was seen (cut.taught.still), and the Laser gets its own three prompts
// at the right hand: ready (until 3 lasers), running (until the Laser card was seen), and the right ring filling.
// The Laser is lane BLADE's (cut.laser and its 'laser' event); here it is a test double.
import test from 'node:test';
import assert from 'node:assert/strict';
import { TEACH, TEACH_LINES, RIGHT_HAND, createTeach, teachWordsOf } from '../play/teach.js';
import { createCut } from '../core/contract.js';

function memStore(init = {}) {
  const m = new Map(Object.entries(init));
  return { m, getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => { m.set(k, String(v)); }, removeItem: (k) => { m.delete(k); } };
}
const V = (o = {}) => ({ allowed: true, ready: false, on: false, charge: 0, flat: false, taughtStill: false, taughtLaser: false,
  laserReady: false, laserOn: false, laserCharge: 0, ...o });
function run(t, v, s) { let id = null; for (let i = 0; i < Math.round(s * 60); i++) id = t.step(1 / 60, v); return id; }

test('prompt 1 waits TEACH.readyAfterS after the charge is ready, so the card c5 (0.8 s) comes first', () => {
  assert.ok(TEACH.readyAfterS >= 1.5);
  const t = createTeach({ store: memStore() });
  assert.equal(run(t, V({ ready: true }), TEACH.readyAfterS - 0.1), null, 'nothing before');
  assert.equal(run(t, V({ ready: true }), 0.5), 'ready');
  // used and ready again: the wait starts over
  t.onStill({ on: true }); run(t, V({ on: true }), 0.5); t.onStill({ on: false });
  run(t, V(), 0.5);
  assert.equal(run(t, V({ ready: true }), 1), null, 'the wait starts again from the new ready');
});

test('the hold prompt shows only while the Stillness card has not been seen (cut.taught.still)', () => {
  const t = createTeach({ store: memStore() });
  t.onStill({ on: true });
  assert.equal(run(t, V({ on: true, taughtStill: true }), 1), null, 'taught: no hold words');
  t.onStill({ on: false });
  const u = createTeach({ store: memStore() });
  u.onStill({ on: true });
  assert.equal(run(u, V({ on: true }), 1), 'hold', 'not taught: the hold words as before');
});

test('the Laser ready prompt: the same words at the right hand, the f key on the flat page, until 3 lasers were drawn', () => {
  assert.deepEqual([...RIGHT_HAND].sort(), ['laser', 'laserReady', 'laserReadyFlat', 'laserRing']);
  assert.equal(TEACH_LINES.laserReady.join(' '), TEACH_LINES.ready.join(' '));
  const st = memStore();
  const t = createTeach({ store: st });
  assert.equal(run(t, V({ laserReady: true }), TEACH.readyAfterS - 0.1), null, 'waits for the card c7 first');
  assert.equal(run(t, V({ laserReady: true }), 0.5), 'laserReady');
  assert.equal(run(t, V({ laserReady: true, flat: true }), 1), 'laserReadyFlat');
  assert.deepEqual(teachWordsOf('laserReadyFlat'), [['press', 'the', 'f', 'key']]);
  for (let i = 0; i < 3; i++) { t.onLaser({ on: true }); t.onLaser({ on: false }); }
  assert.equal(run(t, V({ laserReady: true }), 2), null, 'three lasers: never again');
  assert.equal(JSON.parse(st.getItem(TEACH.key)).lasers, 3, 'kept on the device');
});

test('while the laser runs, its swing words show until the Laser card was seen (cut.taught.laser)', () => {
  const t = createTeach({ store: memStore() });
  assert.equal(run(t, V({ laserOn: true }), 1), 'laser');
  run(t, V(), 1);
  assert.equal(run(t, V({ laserOn: true, taughtLaser: true }), 1), null);
  // the hold beats the laser's words, the laser's words beat the Stillness ready prompt
  const u = createTeach({ store: memStore() });
  u.onStill({ on: true });
  assert.equal(run(u, V({ on: true, laserOn: true }), 1), 'hold');
  u.onStill({ on: false });
  assert.equal(run(u, V({ ready: true, laserOn: true }), 3), 'laser');
});

test('the right ring prompt: the first 2 times the laser charge starts to fill, about 4 s', () => {
  const t = createTeach({ store: memStore() });
  run(t, V({ laserCharge: 0 }), 0.2);
  assert.equal(run(t, V({ laserCharge: 0.1 }), 1), 'laserRing');
  run(t, V({ laserCharge: 0.3 }), 3.2);
  assert.equal(t.shown, null, 'gone after about 4 s');
  run(t, V({ laserCharge: 0 }), 0.2);
  assert.equal(run(t, V({ laserCharge: 0.1 }), 1), 'laserRing', 'the second fill');
  run(t, V({ laserCharge: 0.3 }), 4);
  run(t, V({ laserCharge: 0 }), 0.2);
  assert.equal(run(t, V({ laserCharge: 0.1 }), 1), null, 'a third fill: nothing');
  assert.equal(t.counts.laserRing, 2);
});

test('without a laser (no cut.laser before lane BLADE merges) no laser prompt ever shows', () => {
  const t = createTeach({ store: memStore() });
  for (const id of [run(t, V({ laserReady: undefined, laserOn: undefined, laserCharge: undefined }), 3)]) assert.equal(id, null);
});

test('round 13: cut.taught starts false and setTaught copies only the named fields, as booleans', () => {
  const cut = createCut();
  assert.deepEqual(cut.taught, { still: false, rush: false, laser: false });
  cut.setTaught({ still: 1 });
  assert.deepEqual(cut.taught, { still: true, rush: false, laser: false });
  cut.setTaught({ rush: true, laser: 'yes', other: true });
  assert.deepEqual(cut.taught, { still: true, rush: true, laser: true });
  cut.setTaught({ still: false });
  assert.equal(cut.taught.still, false);
  cut.setTaught(null);
  assert.equal(cut.taught.rush, true, 'nothing changes on nothing');
  assert.ok(!('other' in cut.taught));
});
