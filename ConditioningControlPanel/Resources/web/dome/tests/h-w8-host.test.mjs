import test from 'node:test';
import assert from 'node:assert/strict';
import { createHostWatch, HOST } from '../core/host.js';
import { createMixer, awayFactor, AWAY_CHOICES, AWAY_DEFAULT, AWAY_DIP_DB, dbToGain, MIX } from '../sound/mixer.js';
import { fakeCtx, fakeStorage } from './c-fakes.mjs';

/* Wave 8, the dome as a host for Quest windows: the visibility log, the 'away' it tells, and the mix under a window.
 * Proven against a fake session and a recording fake AudioContext; nothing here says what a Quest really reports. */

function fakeSession(state = 'visible') {
  const ls = new Set();
  return {
    visibilityState: state,
    addEventListener(n, fn) { if (n === 'visibilitychange') ls.add(fn); },
    removeEventListener(n, fn) { if (n === 'visibilitychange') ls.delete(fn); },
    set(s) { this.visibilityState = s; for (const fn of [...ls]) fn({}); },
    get listeners() { return ls.size; },
  };
}

test('attach, a window over the dome and back: the changes are logged and told as away', () => {
  let t = 0;
  const told = [];
  const h = createHostWatch({ now: () => t, onChange: (c) => told.push(c) });
  const s = fakeSession();
  h.attach(s);
  assert.equal(h.state, 'visible');
  assert.equal(h.away, false);
  for (let i = 0; i < 72; i++) { t += 1000 / 72; h.frame(1 / 72); }
  s.set('visible-blurred');
  assert.equal(h.away, true);
  for (let i = 0; i < 30; i++) { t += 1000 / 30; h.frame(1 / 30); }
  s.set('visible');
  const st = h.stats();
  assert.deepEqual(told.map((c) => [c.state, c.away]), [['visible', false], ['visible-blurred', true], ['visible', false]]);
  assert.equal(st.per['visible-blurred'].frames, 30);
  assert.equal(st.per['visible-blurred'].fps, 30);
  assert.equal(st.per['visible-blurred'].meanMs, 33.3);
  assert.equal(st.per.visible.frames, 72);
  assert.deepEqual(st.log.map((e) => e.state), ['visible', 'visible-blurred', 'visible']);
  assert.equal(st.events, 2);
});

test('a missed event is caught by the frame poll, and the end of the session is not away', () => {
  const h = createHostWatch({ now: () => 0 });
  const s = fakeSession();
  h.attach(s);
  s.visibilityState = 'hidden';   // no event
  h.frame(0.02);
  assert.equal(h.state, 'hidden');
  assert.equal(h.stats().polled, 1);
  h.detach();
  assert.equal(h.state, 'none');
  assert.equal(h.away, false);
  assert.equal(s.listeners, 0);
});

test('the log keeps the last 40 changes', () => {
  const h = createHostWatch({ now: () => 0 });
  const s = fakeSession();
  h.attach(s);
  for (let i = 0; i < 60; i++) s.set(i % 2 ? 'visible' : 'visible-blurred');
  assert.equal(h.stats().log.length, HOST.logMax);
});

test('the window option: dip is 12 dB, keep is full, mute is silence, and nothing moves while not away', () => {
  assert.deepEqual([...AWAY_CHOICES], ['dip', 'keep', 'mute']);
  assert.equal(AWAY_DEFAULT, 'dip');
  assert.equal(awayFactor('dip', true), dbToGain(AWAY_DIP_DB));
  assert.equal(awayFactor('keep', true), 1);
  assert.equal(awayFactor('mute', true), 0);
  for (const m of AWAY_CHOICES) assert.equal(awayFactor(m, false), 1);
});

test('the mixer eases its master to the away factor over a second and back', () => {
  const ctx = fakeCtx();
  const mx = createMixer({ ctx, storage: fakeStorage() });
  assert.equal(mx.away, 1);
  mx.setAway(awayFactor('dip', true));
  const r = mx.master.gain.lastRamp(0);
  assert.ok(r, 'the master ramps');
  assert.ok(Math.abs(r[0] - dbToGain(-12)) < 1e-9);
  assert.equal(MIX.awayEaseS, 1);
  mx.setAway(1);
  assert.equal(mx.master.gain.lastRamp(0)[0], 1);
  assert.equal(mx.stats().aways, 2);
});
