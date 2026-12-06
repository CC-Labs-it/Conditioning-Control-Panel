// The phone gesture tips (owner 2026-11-29): pinch to resize and keep pressed on a tab for its volume.
import test from 'node:test';
import assert from 'node:assert/strict';
import { TIP_IDS, TIP_TIMING, PHONE_GESTURE_TIPS, ALL_TIP_IDS, createTipSchedule, triggered } from '../ui/tips-schedule.js';
import { readTipsSeen, writeTipsSeen } from '../ui/tips.js';
import { TIP_COPY } from '../data/content/tips.js';
import { gestureObject, soundPill, stripShift, PINCH_STATES } from '../ui/tips-gestures.js';
import { PHONE_TIP_TARGETS } from '../ui/cockpit-rules.js';
import { pinchFound } from '../ui/tips-gestures.js';

test('only two fingers on the same object count as finding the pinch', () => {
  const on = (el) => ({ target: { closest: () => el } });
  const a = { name: 'a' }, b = { name: 'b' };
  assert.equal(pinchFound([on(a), on(a)]), true);
  assert.equal(pinchFound([on(a), on(b)]), false, 'one finger on each of two things');
  assert.equal(pinchFound([on(null), on(null)]), false, 'two thumbs on the main button');
  assert.equal(pinchFound([on(a)]), false);
  assert.equal(pinchFound(null), false);
});

const MIN = TIP_TIMING.gestureAtMs;
const base = (o = {}) => ({ blocked: false, hardBlocked: false, fork: false, objects: 0, overlap: false, sounds: 0, clock: 0, fpsvAt: null, guide: false, has: {}, done: [], phone: true, phoneBusy: false, ...o });
function run(s, from, to, facts, step = 250) {
  const out = [];
  for (let t = from; t <= to; t += step) { const a = s.tick(t, typeof facts === 'function' ? facts(t) : facts); if (a) out.push({ t, ...a }); }
  return out;
}

test('the gesture tips are phone tips, remembered like the rest, and left out of the Guide replay', () => {
  assert.deepEqual([...PHONE_GESTURE_TIPS], ['pinch', 'volume', 'clutter']);   // the clutter tip joined 2026-11-30 (tests/tips-clutter.test.mjs)
  for (const id of PHONE_GESTURE_TIPS) { assert.ok(ALL_TIP_IDS.includes(id)); assert.ok(!TIP_IDS.includes(id)); assert.ok(PHONE_TIP_TARGETS[id]); assert.ok(TIP_COPY[id]); assert.doesNotMatch(TIP_COPY[id], /[–—!]/); }
  const data = new Map(), storage = { getItem: (k) => data.get(k) ?? null, setItem: (k, v) => data.set(k, v) };
  writeTipsSeen(storage, { pinch: 1, volume: 1 });
  assert.deepEqual(readTipsSeen(storage), { pinch: 1, volume: 1 });
  const s = createTipSchedule();
  s.replay(0);
  assert.ok(!s.queue.includes('pinch') && !s.queue.includes('volume'));
});

test('due only on the phone cockpit, after the first minute, with its target on screen', () => {
  for (const id of PHONE_GESTURE_TIPS) {
    const has = { [id]: true }, clutter = TIP_TIMING.clutterObjects;   // a full screen, which only the clutter tip reads
    assert.ok(!triggered(id, base({ has, clutter, clock: MIN - 1 })), id + ' waits out the first minute');
    assert.ok(triggered(id, base({ has, clutter, clock: MIN })), id);
    assert.ok(!triggered(id, base({ has, clutter, clock: MIN, phone: false })), id + ' never off the phone');
    assert.ok(!triggered(id, base({ has: {}, clutter, clock: MIN })), id + ' needs its target');
  }
});

test('one at a time: the second waits for the first and the gap, and neither shows over a card or an open toy', () => {
  const s = createTipSchedule();
  const has = { pinch: true, volume: true };
  assert.equal(run(s, 0, MIN - 250, base({ has, clock: 0 })).length, 0, 'not in the first minute');
  assert.equal(run(s, MIN, MIN + 5000, base({ has, clock: MIN, blocked: true })).length, 0, 'a card is up');
  assert.equal(run(s, MIN + 5250, MIN + 9000, base({ has, clock: MIN, phoneBusy: true })).length, 0, 'a toy is open on the glass');
  const acts = run(s, MIN + 9250, MIN + 40000, base({ has, clock: MIN }));
  const shows = acts.filter((a) => a.show);
  assert.deepEqual(shows.map((a) => a.show), ['pinch', 'volume']);
  const firstHide = acts.find((a) => a.hide === 'pinch');
  assert.ok(shows[1].t - firstHide.t >= TIP_TIMING.gapMs, 'never both at once');
  assert.ok(firstHide.t - shows[0].t >= TIP_TIMING.showMs, 'its usual life');
  assert.deepEqual(s.seen, { pinch: 1, volume: 1 });
  assert.equal(run(s, MIN + 40250, MIN + 90000, base({ has, clock: MIN })).length, 0, 'once');
});

test('the tip goes when the gesture is used, and a gesture used before its tip means it never shows', () => {
  const s = createTipSchedule();
  const has = { pinch: true, volume: true };
  // the player held a pill in the first minute: the volume tip is never needed
  run(s, 0, 1000, base({ has, clock: 1000, done: ['volume'] }));
  assert.equal(s.seen.volume, 1);
  const shown = run(s, 1250, 2000, base({ has, clock: MIN })).find((a) => a.show);
  assert.equal(shown.show, 'pinch');
  const gone = s.tick(3000, base({ has, clock: MIN, done: ['pinch'] }));
  assert.deepEqual(gone, { hide: 'pinch', seen: true, reason: 'done' });
  assert.equal(run(s, 3250, 60000, base({ has, clock: MIN })).filter((a) => a.show).length, 0);
});

test('the first tips go first: a gesture tip waits behind one already queued', () => {
  const s = createTipSchedule();
  const has = { sound: true, pinch: true };
  const shows = run(s, 0, 30000, (t) => base({ has, clock: MIN + t, sounds: 1 })).filter((a) => a.show).map((a) => a.show);
  assert.deepEqual(shows, ['sound', 'pinch']);
});

/* the page side, over plain stand-ins */
const el = (state, box, extra = {}) => ({ dataset: { phoneState: state, ...(extra.dataset || {}) }, classList: { contains: (c) => (extra.cls || []).includes(c) }, box });
const rectOf = (e) => e?.box ? { ...e.box, right: e.box.left + e.box.width, bottom: e.box.top + e.box.height } : null;
const win = { innerWidth: 428, innerHeight: 781 };

test('the pinch tip points at the first object resting in a slot, whole on screen', () => {
  const box = { left: 20, top: 200, width: 120, height: 90 };
  assert.equal(gestureObject([el('docked', box), el('tag', box), el('open', box), el('big', box)], rectOf, win), null);
  const prop = el('prop', box);
  assert.equal(gestureObject([el('prop', box, { cls: ['min'] }), el('prop', { ...box, left: 400 }), prop], rectOf, win), prop);
  assert.deepEqual([...PINCH_STATES], ['prop', 'small', 'free']);
});

test('the volume tip points at the first pill whose feature has made a sound, whole on screen', () => {
  const pill = (owner, left) => ({ dataset: { fzOwner: owner }, box: { left, top: 740, width: 60, height: 36 } });
  const loud = new Set(['radio', 'quiz']);
  const list = [pill('guide', 10), pill('radio', 400), pill('quiz', 80)];
  assert.equal(soundPill(list, rectOf, win, (o) => loud.has(o)), list[2], 'the radio pill is scrolled past the edge');
  assert.equal(soundPill([pill('guide', 10)], rectOf, win, (o) => loud.has(o)), null);
});

test('a sounding pill scrolled out along the strip still counts, and the strip is moved just enough to show it', () => {
  const pill = (owner, left) => ({ dataset: { fzOwner: owner }, box: { left, top: 740, width: 60, height: 36 } });
  const list = [pill('guide', 10), pill('radio', 500), pill('quiz', 640)];
  const loud = (o) => o !== 'guide';
  assert.equal(soundPill(list, rectOf, win, loud), null);
  assert.equal(soundPill(list, rectOf, win, loud, { anywhere: true }), list[1]);
  const strip = { left: 0, right: 428 };
  assert.equal(stripShift({ left: 500, right: 560 }, strip), 560 - 428 + 12);
  assert.equal(stripShift({ left: -30, right: 30 }, strip), -42);
  assert.equal(stripShift({ left: 100, right: 160 }, strip), 0);
});
