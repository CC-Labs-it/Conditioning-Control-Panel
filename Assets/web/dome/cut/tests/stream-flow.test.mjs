// Lane STREAM: the pure rules of the flow (stream/flow.js) and the track clock (stream/clock.js). No browser, no
// address: the pool here is made up.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readLen, readAsk, capFor, lengthsOffered, lengthInForce, recallLen, storeLen, rollCards, playable, clockLabel,
  cardLine, lenLabel, LEN_KEY, DEFAULT_LEN } from '../stream/flow.js';
import { createTrackClock, SNAP_S } from '../stream/clock.js';
import { LENGTHS } from '../core/contract.js';

test('the address: ?v= and ?len= skip the picker; lengths read as seconds, minutes or full', () => {
  assert.deepEqual(readAsk('?v=113466&len=full'), { v: '113466', len: null, debug: false });
  assert.deepEqual(readAsk('?v=https%3A%2F%2Fhypnotube.com%2Fvideo%2Fa-1.html&len=600&streamdebug=1'), { v: 'https://hypnotube.com/video/a-1.html', len: 600, debug: true });
  assert.equal(readAsk('').v, null);
  assert.equal(readAsk('?len=7').len, undefined, 'a length that is not offered is ignored');
  assert.equal(readLen('5'), 300);
  assert.equal(readLen('20'), 1200);
  assert.equal(readLen('1200'), 1200);
  assert.equal(readLen('full'), null);
  assert.equal(readLen(null), undefined);
  for (const len of LENGTHS) assert.equal(readLen(len == null ? 'full' : String(len)), len);
  assert.deepEqual(LENGTHS.map(lenLabel), ['5 min', '10 min', '20 min', 'full']);
});

test('the cap: the length when the video is longer, else the whole video', () => {
  assert.equal(capFor(300, 600), 300);
  assert.equal(capFor(300, 135), null);
  assert.equal(capFor(300, 303), null, 'a few seconds over plays whole');
  assert.equal(capFor(null, 9999), null);
  assert.equal(capFor(600, null), 600, 'unknown length: the cap stands and the end comes first if shorter');
});

test('the length row offers only what a shown video reaches, and remembers the last choice', () => {
  assert.deepEqual(lengthsOffered([135, 142, 170]), [null]);
  assert.deepEqual(lengthsOffered([135, 652, 170]), [300, 600, null]);
  assert.deepEqual(lengthsOffered([3905]), [300, 600, 1200, null]);
  assert.deepEqual(lengthsOffered([null, 100]), [300, 600, 1200, null], 'an unknown length counts as long');
  assert.equal(lengthInForce(undefined, [300, 600, null]), DEFAULT_LEN, 'first default 5 min');
  assert.equal(lengthInForce(undefined, [null]), null, 'or full for short videos');
  assert.equal(lengthInForce(600, [300, 600, null]), 600);
  assert.equal(lengthInForce(1200, [300, 600, null]), 300, 'a remembered length not offered falls back');
  const mem = new Map();
  const storage = { getItem: (k) => (mem.has(k) ? mem.get(k) : null), setItem: (k, v) => mem.set(k, String(v)) };
  assert.equal(recallLen(storage), undefined);
  storeLen(storage, 600); assert.equal(mem.get(LEN_KEY), '600'); assert.equal(recallLen(storage), 600);
  storeLen(storage, null); assert.equal(recallLen(storage), null);
  assert.equal(recallLen({ getItem() { throw new Error('private'); } }), undefined);
});

const pool = [
  { id: '1', mark: 'strong', picked: true, duration: 200 }, { id: '2', mark: 'strong', picked: false, duration: 300 },
  { id: '3', mark: 'some', picked: false, duration: 400 }, { id: '4', mark: 'none', picked: false, duration: 500 },
  { id: '5', mark: 'none', picked: true, duration: 600 }, { id: '6', mark: 'some', picked: false, duration: 700 },
  { id: '7', mark: 'none', picked: false, duration: 800 },
];
const seeded = (seed) => () => { seed = (seed * 16807) % 2147483647; return (seed - 1) / 2147483646; };

test('a roll gives three distinct playable videos and avoids the last roll while it can', () => {
  assert.equal(playable(pool[3]), false);
  assert.equal(playable(pool[4]), true, 'hand-picked counts even without a measured beat');
  const rng = seeded(7);
  for (let k = 0; k < 50; k++) {
    const a = rollCards(pool, [], rng);
    assert.equal(a.length, 3);
    assert.equal(new Set(a.map((v) => v.id)).size, 3);
    for (const v of a) assert.ok(playable(v));
  }
  const first = rollCards(pool, [], seeded(3)).map((v) => v.id);
  const second = rollCards(pool, first, seeded(5)).map((v) => v.id);
  assert.equal(second.filter((id) => first.includes(id)).length, 1, 'five playable videos: only one can repeat');
  assert.deepEqual(rollCards([], []), []);
  assert.equal(rollCards(pool.slice(0, 2), []).length, 2, 'a short pool gives what it has');
});

test('card lines: the length and what it plays to', () => {
  assert.equal(clockLabel(135), '2:15');
  assert.equal(clockLabel(3905), '1:05:05');
  assert.equal(clockLabel(NaN), '');
  assert.equal(cardLine({ duration: 135 }, 300), '2:15  ·  plays whole');
  assert.equal(cardLine({ duration: 652 }, 300), '10:52  ·  plays 5 min');
});

// ---- the track clock ----
function fakeVideo() { return { currentTime: 0, paused: true, seeking: false, ended: false, readyState: 4, playbackRate: 1 }; }

test('the clock holds on currentTime while paused and runs smooth between its steps', () => {
  const v = fakeVideo();
  let ms = 0;
  const c = createTrackClock({ video: v, now: () => ms });
  v.currentTime = 2; assert.equal(c.time(), 2, 'paused: currentTime as it is');
  v.paused = false;
  // the element reports in coarse 0.25 s steps while frames come every 1/72 s: the clock moves every frame,
  // never backwards, and stays near the element
  let last = c.time(), real = 2, maxOff = 0;
  for (let f = 0; f < 72 * 20; f++) {
    ms += 1000 / 72; real += 1 / 72;
    if (f % 18 === 0) v.currentTime = Math.floor(real * 4) / 4;
    const t = c.time();
    assert.ok(t >= last, 'never backwards while it plays');
    if (f > 0) assert.ok(t > last, 'it moves every frame');
    maxOff = Math.max(maxOff, Math.abs(t - real));
    last = t;
  }
  assert.ok(maxOff < 0.3, 'within the element\'s own step of the real time: ' + maxOff);
  assert.equal(c.time(), c.time(), 'the same answer within one frame');
  const s = c.stats();
  assert.ok(s.maxAbsMs < 300 && s.samples > 10);
});

test('the clock takes a seek at once and holds while the element waits for data', () => {
  const v = fakeVideo();
  let ms = 0;
  const c = createTrackClock({ video: v, now: () => ms });
  v.paused = false;
  for (let f = 0; f < 60; f++) { ms += 16; v.currentTime += 0.016; c.time(); }
  v.currentTime = 95; ms += 16;
  assert.ok(Math.abs(c.time() - 95) < 0.02, 'a jump past ' + SNAP_S + ' s is taken whole');
  assert.equal(c.stats().snaps, 1);
  v.readyState = 2; ms += 500;
  assert.equal(c.time(), 95, 'stalled: holds');
  v.readyState = 4; v.seeking = true; v.currentTime = 10; ms += 16;
  assert.equal(c.time(), 10, 'seeking: currentTime');
});
