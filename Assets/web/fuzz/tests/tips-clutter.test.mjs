// The clutter tip (owner 2026-11-30: "lets also add a nudge midgame = too cluttered? you can duck some features to remove
// them from the screen clicking its tab"): the third phone-cockpit tip, when the screen fills up, once per device. When it
// is due, what it points at, when it is marked seen, and that it never shares a minute with the volume tip.
import test from 'node:test';
import assert from 'node:assert/strict';
import { TIP_IDS, TIP_TIMING, CLUTTER_AT, PHONE_GESTURE_TIPS, STRIP_TIPS, createTipSchedule, triggered } from '../ui/tips-schedule.js';
import { TIP_COPY } from '../data/content/tips.js';
import { clutterCount, clutterPill, hidTab, isOut, HIDE_TAP_MS, CLUTTER_KIND_ORDER } from '../ui/tips-gestures.js';
import { PHONE_TIP_TARGETS } from '../ui/cockpit-rules.js';
import { readTipsSeen, writeTipsSeen } from '../ui/tips.js';

const MIN = TIP_TIMING.gestureAtMs;
const base = (o = {}) => ({ blocked: false, hardBlocked: false, fork: false, objects: 0, overlap: false, sounds: 0, clock: 0, fpsvAt: null, guide: false, has: {}, done: [], phone: true, phoneBusy: false, clutter: 0, ...o });
function run(s, from, to, facts, step = 250) {
  const out = [];
  for (let t = from; t <= to; t += step) { const a = s.tick(t, typeof facts === 'function' ? facts(t) : facts); if (a) out.push({ t, ...a }); }
  return out;
}

test('the words are the owner\'s, frozen, and the tip is a phone tip left out of the Guide replay', () => {
  assert.equal(TIP_COPY.clutter, 'Too much on screen? Tap a tab to hide it. Tap again to bring it back.');
  assert.ok(PHONE_GESTURE_TIPS.includes('clutter') && !TIP_IDS.includes('clutter'));
  assert.deepEqual([...STRIP_TIPS], ['volume', 'clutter']);
  assert.ok(PHONE_TIP_TARGETS.clutter);
  assert.equal(CLUTTER_AT, 6);
  const s = createTipSchedule(); s.replay(0);
  assert.ok(!s.queue.includes('clutter'));
  const data = new Map(), storage = { getItem: (k) => data.get(k) ?? null, setItem: (k, v) => data.set(k, v) };
  writeTipsSeen(storage, { clutter: 1, volume: 1 });
  assert.deepEqual(readTipsSeen(storage), { volume: 1, clutter: 1 });
});

test('due on the phone cockpit after the first minute, once the page is full (CLUTTER_AT things out), with a tab to point at', () => {
  const has = { clutter: true };
  assert.ok(triggered('clutter', base({ has, clutter: CLUTTER_AT, clock: MIN })));
  assert.ok(triggered('clutter', base({ has, clutter: CLUTTER_AT + 2, clock: 30 * MIN })), 'whenever it happens in the run');
  assert.ok(!triggered('clutter', base({ has, clutter: CLUTTER_AT - 1, clock: 30 * MIN })), 'one fewer is not full');
  assert.ok(!triggered('clutter', base({ has, clutter: CLUTTER_AT, clock: MIN - 1 })), 'never in the first minute');
  assert.ok(!triggered('clutter', base({ has, clutter: CLUTTER_AT, clock: MIN, phone: false })), 'phone cockpit only');
  assert.ok(!triggered('clutter', base({ has: {}, clutter: CLUTTER_AT, clock: MIN })), 'no tab, no tip');
});

test('it waits behind a queued tip, and never over a card, an opened toy or a big pile card', () => {
  const s = createTipSchedule();
  const f = (o = {}) => base({ has: { clutter: true, sound: true }, sounds: 1, clutter: CLUTTER_AT, clock: 10 * MIN, ...o });
  assert.equal(run(s, 0, 3000, f({ blocked: true })).filter((a) => a.show).length, 0, 'a card is up');
  const shows = run(s, 3250, 30000, (t) => f({ phoneBusy: t < 20000 })).filter((a) => a.show).map((a) => a.show);
  assert.deepEqual(shows, ['sound', 'clutter'], 'the first tip first, the clutter tip once the toy is closed');
  const s2 = createTipSchedule();
  const acts = run(s2, 0, 20000, f({ has: { clutter: true }, sounds: 0 }));
  const up = acts.find((a) => a.show === 'clutter'), down = acts.find((a) => a.hide === 'clutter');
  assert.ok(down.t - up.t >= TIP_TIMING.showMs && down.seen, 'its usual life, then seen');
  assert.equal(run(s2, 20250, 120000, f({ has: { clutter: true }, sounds: 0 })).filter((a) => a.show).length, 0, 'once');
});

test('never in the same minute as the volume tip, either way round', () => {
  const s = createTipSchedule();
  const f = base({ has: { volume: true, clutter: true }, clutter: CLUTTER_AT, clock: 10 * MIN });
  const acts = run(s, 0, 3 * MIN, f);
  const shows = acts.filter((a) => a.show);
  assert.deepEqual(shows.map((a) => a.show), ['volume', 'clutter']);
  const volEnd = acts.find((a) => a.hide === 'volume').t;
  assert.ok(shows[1].t - volEnd >= TIP_TIMING.stripGapMs, 'a whole minute after the volume tip left');
});

test('a hide tap before the tip ever shows marks it seen; the volume hold does not', () => {
  const s = createTipSchedule();
  run(s, 0, 1000, base({ clock: 30000, done: ['clutter'] }));
  assert.equal(s.seen.clutter, 1);
  assert.equal(run(s, 1250, 3 * MIN, base({ has: { clutter: true }, clutter: 9, clock: 10 * MIN })).filter((a) => a.show).length, 0);
  // the page's reading: a tap on a lit pill that went dark within the window
  assert.equal(hidTab({ lit: true, at: 0 }, false, 400), true);
  assert.equal(hidTab({ lit: true, at: 0 }, true, 400), false, 'held for its volume: the pill stays lit');
  assert.equal(hidTab({ lit: false, at: 0 }, true, 400), false, 'bringing a thing back is not hiding');
  assert.equal(hidTab({ lit: true, at: 0 }, false, HIDE_TAP_MS + 1), false, 'too late to be that tap');
  assert.equal(hidTab(null, false, 0), false);
  // while the tip is up, the hide tap ends it as done
  const s2 = createTipSchedule();
  const shown = run(s2, 0, 1000, base({ has: { clutter: true }, clutter: CLUTTER_AT, clock: 10 * MIN })).find((a) => a.show);
  assert.equal(shown.show, 'clutter');
  assert.deepEqual(s2.tick(1500, base({ has: { clutter: true }, clutter: 7, clock: 10 * MIN, done: ['clutter'] })), { hide: 'clutter', seen: true, reason: 'done' });
});

/* the page side, over plain stand-ins */
const rectOf = (e) => (e?.box ? { ...e.box, right: e.box.left + e.box.width, bottom: e.box.top + e.box.height } : null);
const win = { innerWidth: 428, innerHeight: 781 };
const pill = (owner, left, on = true) => ({ dataset: { fzOwner: owner }, classList: { contains: (c) => c === 'on' && on }, box: { left, top: 740, width: 70, height: 40 } });

test('what counts as out: not docked, not a round tag', () => {
  assert.equal(isOut('docked'), false);
  assert.equal(isOut('tag'), false);
  for (const s of ['prop', 'small', 'grown', 'free', 'big', 'open']) assert.equal(isOut(s), true, s);
  assert.equal(clutterCount([{ state: 'prop' }, { state: 'docked' }, { state: 'tag' }, { state: 'small' }, { state: 'open' }]), 3);
});

test('it points at a lit tab whose thing is out, a passive one first, whole on screen', () => {
  assert.deepEqual([...CLUTTER_KIND_ORDER], ['passive', 'alive', 'skill', 'timed']);
  const objs = [{ owner: 'radio', state: 'prop', kind: 'alive' }, { owner: 'pics', state: 'prop', kind: 'passive' }, { owner: 'wheel', state: 'tag', kind: 'timed' }, { owner: 'feed', state: 'docked', kind: 'alive' }];
  const radio = pill('radio', 10), pics = pill('pics', 90), wheel = pill('wheel', 170), feed = pill('feed', 250, false);
  assert.equal(clutterPill([radio, pics, wheel, feed], objs, rectOf, win), pics, 'the passive one');
  assert.equal(clutterPill([radio, wheel, feed], objs, rectOf, win), radio, 'a folded tag and a docked thing are not out');
  const farPics = pill('pics', 500);
  assert.equal(clutterPill([radio, farPics], objs, rectOf, win), radio, 'whole on screen');
  assert.equal(clutterPill([radio, farPics], objs, rectOf, win, { anywhere: true }), farPics, 'the tip brings the passive tab in');
  assert.equal(clutterPill([wheel, feed], objs, rectOf, win, { anywhere: true }), null);
});
