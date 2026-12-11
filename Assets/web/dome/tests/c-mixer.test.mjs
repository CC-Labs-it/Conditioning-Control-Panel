import test from 'node:test';
import assert from 'node:assert/strict';
import { createMixer, MIX, DEFAULTS, SAVE_KEY, dbToGain, duckFactor, busTarget, easeFor, loadState, LAYERS, BUSES } from '../sound/mixer.js';
import { fakeCtx, fakeStorage, madeOf } from './c-fakes.mjs';

/* The dome's mixer (lane C point 1): levels, on/off, the clip duck, the surface fade and the per-device save,
 * proven against a recording fake AudioContext. Nothing here can say how it sounds. */

test('the duck is 12 dB, solo is silence, and only the three layers duck', () => {
  assert.ok(Math.abs(dbToGain(-12) - 0.2512) < 1e-3);
  assert.equal(duckFactor('duck'), dbToGain(-12));
  assert.equal(duckFactor('solo'), 0);
  assert.equal(duckFactor('none'), 1);
  for (const n of LAYERS) assert.ok(Math.abs(busTarget(n, { on: true, level: 0.8 }, { duck: 'duck' }) - 0.8 * dbToGain(-12)) < 1e-9);
  assert.equal(busTarget('clip', { on: true, level: 0.8 }, { duck: 'solo' }), 0.8);
  assert.equal(busTarget('fx', { on: true, level: 0.5 }, { duck: 'duck' }), 0.5);
  assert.equal(busTarget('lofi', { on: false, level: 0.8 }), 0);
  assert.equal(busTarget('clip', { on: true, level: 0.8 }, { surfacing: true }), 0);
});

test('no ease is shorter than 300 ms; binaural fades over 2 s, the duck over 400 ms, surfacing over 3 s', () => {
  for (const n of BUSES) for (const why of ['mount', 'level', 'on', 'duck', 'surface']) assert.ok(easeFor(n, why) >= MIX.easeS, n + ' ' + why);
  assert.equal(easeFor('binaural', 'on'), 2);
  assert.equal(easeFor('lofi', 'duck'), 0.4);
  assert.equal(easeFor('speech', 'surface'), 3);
});

test('the graph: five buses into a master, the master through the limiter to the destination', () => {
  const ctx = fakeCtx();
  const mx = createMixer({ ctx, storage: fakeStorage() });
  assert.ok(mx.master.out.has(mx.limiter));
  assert.ok(mx.limiter.out.has(ctx.destination));
  for (const n of BUSES) assert.ok(mx.bus(n).out.has(mx.master), n);
  assert.equal(mx.limiter.threshold.value, -6);
  assert.equal(mx.limiter.ratio.value, 12);
  // every bus comes up from silence with an ease, never a jump
  for (const n of BUSES) {
    const r = mx.bus(n).gain.lastRamp(0);
    assert.ok(r, n + ' ramps');
    assert.ok(Math.abs(r[0] - busTarget(n, DEFAULTS[n])) < 1e-9, n + ' to its default');
    assert.ok(r[1] >= 0.3, n + ' at least 300 ms');
  }
});

test('the clip duck takes the layers 12 dB down in 400 ms and back up; solo silences them; clip and fx stay', () => {
  const ctx = fakeCtx();
  const mx = createMixer({ ctx, storage: fakeStorage() });
  mx.setOn('binaural', true);
  ctx.currentTime = 10;
  mx.setDuck('duck');
  for (const n of LAYERS) {
    const [to, s] = mx.bus(n).gain.lastRamp(10);
    assert.ok(Math.abs(to - mx.levelOf(n) * dbToGain(-12)) < 1e-9, n);
    assert.equal(s, 0.4);
  }
  const clipCalls = mx.bus('clip').gain.calls.length;
  ctx.currentTime = 20;
  mx.setDuck('none');
  for (const n of LAYERS) assert.deepEqual(mx.bus(n).gain.lastRamp(20), [mx.levelOf(n), 0.4]);
  mx.setDuck('solo');
  for (const n of LAYERS) assert.equal(mx.bus(n).gain.lastRamp(20)[0], 0);
  assert.equal(mx.bus('clip').gain.calls.length, clipCalls, 'the clip bus never ducks');
  assert.equal(mx.setDuck('solo'), 'solo');
});

test('levels and on/off ease, save per device and come back on the next mount', () => {
  const ctx = fakeCtx();
  const storage = fakeStorage();
  const mx = createMixer({ ctx, storage });
  ctx.currentTime = 5;
  mx.setLevel('lofi', 0.3);
  assert.deepEqual(mx.bus('lofi').gain.lastRamp(5), [0.3, 0.3]);
  mx.toggle('speech');
  assert.deepEqual(mx.bus('speech').gain.lastRamp(5), [0, 0.3]);
  mx.setOn('binaural', true);
  assert.deepEqual(mx.bus('binaural').gain.lastRamp(5), [DEFAULTS.binaural.level, 2]);
  mx.pick('lofi', 'ten-to-one');
  mx.setLevel('fx', 7);
  assert.equal(mx.levelOf('fx'), 1);
  const saved = JSON.parse(storage.getItem(SAVE_KEY));
  assert.equal(saved.lofi.level, 0.3);
  assert.equal(saved.speech.on, false);
  assert.equal(saved.lofi.pick, 'ten-to-one');
  const again = createMixer({ ctx: fakeCtx(), storage });
  assert.equal(again.levelOf('lofi'), 0.3);
  assert.equal(again.isOn('speech'), false);
  assert.equal(again.isOn('binaural'), true);
  assert.equal(again.pick('lofi'), 'ten-to-one');
});

test('a fresh device: lofi and speech on, the binaural bed off; junk in storage falls back to the defaults', () => {
  const st = loadState(fakeStorage());
  assert.equal(st.lofi.on, true); assert.equal(st.speech.on, true); assert.equal(st.binaural.on, false);
  const bad = fakeStorage();
  bad.setItem(SAVE_KEY, '{"lofi":{"on":"yes","level":"loud"},"speech":7}');
  const st2 = loadState(bad);
  assert.equal(st2.lofi.on, true);
  assert.equal(st2.lofi.level, DEFAULTS.lofi.level);
  assert.equal(st2.speech.level, DEFAULTS.speech.level);
  const broken = fakeStorage();
  broken.setItem(SAVE_KEY, 'not json');
  assert.equal(loadState(broken).fx.level, DEFAULTS.fx.level);
});

test('surface() fades every bus to silence over 3 s, once', () => {
  const ctx = fakeCtx();
  const mx = createMixer({ ctx, storage: fakeStorage() });
  ctx.currentTime = 42;
  mx.surface();
  for (const n of BUSES) assert.deepEqual(mx.bus(n).gain.lastRamp(42), [0, 3], n);
  const eases = mx.stats().eases;
  mx.surface();
  assert.equal(mx.stats().eases, eases);
  assert.equal(mx.gainOf('fx'), 0);
  mx.dispose();
  assert.equal(madeOf(ctx, 'gain').filter((g) => g.out.size).length, 0);
});
