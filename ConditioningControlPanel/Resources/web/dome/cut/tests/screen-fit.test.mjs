// Lane DOME (2026-12-11, tester report: the Deeper Session screen "feels like front row at a cinema, no way to move,
// tilt or resize it"): the Session screen's distance, size and tilt from the options menu, remembered on the headset,
// worn only in a Session (never in Play), and the reset row.
import { test } from 'node:test';
import assert from 'node:assert/strict';

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const F = await import('../sync/screenFit.js');
const { pictureSpans, createHeart } = await import('../sync/heart.js');

const DEG = Math.PI / 180;
const memory = () => { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), m }; };

test('the standard fit gives back the very spans of the screen choice', () => {
  const s = pictureSpans(16 / 9, 'far');
  assert.equal(F.fitSpans(s, { distance: 'standard', size: 'standard', tilt: 'standard' }), s);
  assert.equal(F.fitSpans(s, null), s);
  assert.equal(F.fitSpans(s, { distance: 'nonsense' }), s, 'an unknown step is the usual one');
});

test('further and smaller shrink the screen in view, nearer and bigger grow it, the foot stays put', () => {
  const s = pictureSpans(16 / 9, 'far');
  const foot = s.el - s.halfEl;
  const w = (f) => F.fitSpans(s, f).halfAz;
  assert.ok(w({ distance: 'near' }) > s.halfAz && w({ distance: 'back' }) < s.halfAz && w({ distance: 'far' }) < w({ distance: 'back' }));
  assert.ok(w({ size: 'bigger' }) > s.halfAz && w({ size: 'small' }) < s.halfAz && w({ size: 'smaller' }) < w({ size: 'small' }));
  for (const f of [{ distance: 'near' }, { distance: 'far' }, { size: 'smaller' }, { size: 'bigger' }]) {
    const o = F.fitSpans(s, f);
    assert.ok(Math.abs((o.el - o.halfEl) - foot) < 1e-9, `${JSON.stringify(f)} keeps the foot`);
  }
  // the patch never goes behind the dome's tiles (5.5 m) nor into the face
  for (const d of F.FIT.distance) { const r = F.fitSpans(s, { distance: d.id }).r; assert.ok(r >= F.R_MIN && r <= F.R_MAX, d.id); }
  assert.ok(F.fitSpans(s, { distance: 'near' }).r < s.r);
});

test('tilt turns the whole screen up or down round the head, and its top never passes overhead', () => {
  const s = pictureSpans(16 / 9, 'far');
  assert.ok(F.fitSpans(s, { tilt: 'lower' }).el < s.el);
  assert.ok(F.fitSpans(s, { tilt: 'higher' }).el > s.el);
  const lying = F.fitSpans(s, { tilt: 'lying', size: 'bigger', distance: 'near' });
  assert.ok(lying.el + lying.halfEl <= F.MAX_TOP_EL * DEG + 1e-9);
  assert.equal(F.fitSpans(s, { tilt: 'higher' }).halfAz, s.halfAz, 'tilt alone keeps the size');
});

test('the rows show only in a Session, every step offered, the reset row last; words have no dashes', () => {
  assert.deepEqual(F.fitRows('play', F.FIT_DEFAULT), []);
  assert.deepEqual(F.fitRows('doors', F.FIT_DEFAULT), []);
  const rows = F.fitRows('session', { size: 'small' });
  assert.deepEqual(rows.map((r) => r.key), ['screenDistance', 'screenSize', 'screenTilt', 'screenReset']);
  assert.equal(rows[1].value, 'small');
  assert.equal(rows[3].kind, 'action');
  for (const r of rows.slice(0, 3)) assert.equal(r.choices.length, 4);
  const words = JSON.stringify(F.FIT_COPY);
  assert.ok(!/[–—!]/.test(words), 'no en or em dash, no exclamation mark');
});

test('a pick is remembered on the headset and read again on the next visit; reset puts all three back', () => {
  const storage = memory();
  const a = F.createFitStore({ storage });
  let told = 0;
  a.on(() => told++);
  assert.equal(a.pick('screenDistance', 'far'), true);
  assert.equal(a.pick('screenTilt', 'lying'), true);
  assert.equal(a.pick('screenSize', 'nope'), false);
  assert.equal(told, 2);
  const b = F.createFitStore({ storage });     // the next visit
  assert.deepEqual(b.get(), { distance: 'far', size: 'standard', tilt: 'lying' });
  assert.equal(b.pick('screenReset'), true);
  assert.deepEqual(F.createFitStore({ storage }).get(), F.FIT_DEFAULT);
  assert.deepEqual(F.createFitStore({ storage: { getItem: () => '{bad json' } }).get(), F.FIT_DEFAULT, 'a broken record is the usual screen');
});

test('the options menu provider puts the screen rows after the pictures and words rows and routes each pick', () => {
  const picks = [];
  const base = { rows: () => [{ key: 'words', kind: 'choice', value: 'preset', choices: [{ id: 'preset', on: true }] }], pick: (k, id) => { picks.push([k, id]); return true; }, stats: () => ({ words: 'preset' }) };
  const store = F.createFitStore({ storage: memory() });
  const p = F.withFitRows(base, store);
  assert.deepEqual(p.rows({ where: 'session' }).map((r) => r.key), ['words', 'screenDistance', 'screenSize', 'screenTilt', 'screenReset']);
  assert.deepEqual(p.rows({ where: 'drift' }).map((r) => r.key), ['words']);
  p.pick('words', 'mine');
  p.pick('screenSize', 'bigger');
  assert.deepEqual(picks, [['words', 'mine']]);
  assert.equal(store.get().size, 'bigger');
  assert.equal(p.stats().screen.size, 'bigger');
});

test('the picture wears a fit when handed one and drops it for null (Play), working the spans out only on a change', () => {
  const heart = createHeart({ THREE, parent: new THREE.Group() });
  const std = { ...heart.spans };
  heart.setFit({ distance: 'far', size: 'standard', tilt: 'higher' });
  assert.ok(heart.spans.halfAz < std.halfAz && heart.spans.el !== std.el);
  assert.equal(heart.stats().fit, 'far|standard|higher');
  const same = heart.spans;
  heart.setFit({ distance: 'far', size: 'standard', tilt: 'higher' });
  assert.equal(heart.spans, same, 'the same fit again changes nothing');
  heart.setFit(null);
  assert.deepEqual({ ...heart.spans }, std);
  heart.setFit({ distance: 'standard', size: 'standard', tilt: 'standard' });
  assert.equal(heart.stats().fit, 'standard');
  heart.setFit(F.FIT_DEFAULT);
  assert.equal(heart.stats().fit, 'standard|standard|lower', 'pass 22: the seated default is a fit of its own');
  heart.dispose();
});
