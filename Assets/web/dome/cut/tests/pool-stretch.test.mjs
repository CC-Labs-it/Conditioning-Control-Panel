// Lane POOL-B (round 14): a level that is one stretch of a longer video. The pure rules (stream/stretch.js), the clock
// on a stretch (stream/clock.js startS), and the level files themselves: every stretch written in a levels/<id>.json is
// in the stream's table and the other way round, the file's own clock runs from 0 for the stretch's length, and the 26
// catalogue levels (and every level with no stretch) play their whole video as before.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { STRETCHES, readStretch, stretchOf, runOf, aheadOf, stopOf, stretchFits, cardOf, SAME_S } from '../stream/stretch.js';
import { createTrackClock } from '../stream/clock.js';
import { capFor, cardLine } from '../stream/flow.js';
import { checkLevel } from '../sync/level.js';

const LEVELS = fileURLToPath(new URL('../levels/', import.meta.url));
const levelIds = () => readdirSync(LEVELS).map((f) => /^(\d{1,9})\.json$/.exec(f)).filter(Boolean).map((m) => m[1]);
const readLevel = (id) => JSON.parse(readFileSync(LEVELS + id + '.json', 'utf8'));
const TABLE = { 7: { startS: 600, endS: 1080, videoS: 2400 } };

test('a stretch is read only when it is a real span inside the video', () => {
  assert.deepEqual(readStretch({ startS: 600, endS: 1080, videoS: 2400 }), { startS: 600, endS: 1080, videoS: 2400 });
  assert.deepEqual(readStretch({ startS: 0, endS: 300 }), { startS: 0, endS: 300 });
  for (const bad of [null, 'x', {}, { startS: -1, endS: 10 }, { startS: 10, endS: 10 }, { startS: 20, endS: 10 }, { startS: 'a', endS: 9 }]) assert.equal(readStretch(bad), null);
  assert.equal(stretchOf(7, TABLE).startS, 600);
  assert.equal(stretchOf('7', TABLE).endS, 1080);
  assert.equal(stretchOf(8, TABLE), null);
  assert.equal(stretchOf(null, TABLE), null);
});

test('a run of a stretch starts at its start, is as long as the stretch, and carries where it sits', () => {
  const r = runOf(7, 2400.2, TABLE);
  assert.equal(r.startS, 600);
  assert.equal(r.lenS, 480);
  assert.deepEqual(r.stretch, { startS: 600, endS: 1080, videoS: 2400.2 });
  // a whole video: from 0, its own length, no stretch
  assert.deepEqual(runOf(8, 135, TABLE), { startS: 0, lenS: 135, stretch: null });
  assert.deepEqual(runOf(8, NaN, TABLE), { startS: 0, lenS: null, stretch: null });
  // a stretch past the video's real end is cut there; one that starts past the end plays the whole video
  assert.equal(runOf(7, 900, TABLE).lenS, 300);
  assert.deepEqual(runOf(7, 500, TABLE), { startS: 0, lenS: 500, stretch: null });
  // the length pills read the stretch's length: 5 min caps a 480 s stretch, full plays it whole
  assert.equal(capFor(300, r.lenS), 300);
  assert.equal(capFor(null, r.lenS), null);
  assert.equal(capFor(600, r.lenS), null, 'a stretch under the pill plays whole');
});

test('a stretch\'s picker card shows the stretch\'s length; any other card is left as it is', () => {
  const pool = { id: '7', title: 't', duration: 2400, mark: 'strong' };
  const card = cardOf(pool, TABLE);
  assert.deepEqual(card, { id: '7', title: 't', duration: 480, mark: 'strong', part: { startS: 600, endS: 1080 } });
  assert.equal(cardLine(card, null), '8:00  ·  plays 10:00 to 18:00', 'full: the minutes of the video it plays');
  assert.equal(cardLine(card, 300), '8:00  ·  plays 5 min from 10:00');
  assert.equal(cardLine({ duration: 135 }, 300), '2:15  ·  plays whole', 'a whole video as before');
  const other = { id: '8', duration: 135 };
  assert.equal(cardOf(other, TABLE), other);
  assert.equal(cardOf(null, TABLE), null);
});

test('a run stops at the cap, else at a stretch\'s end, else at the video\'s end', () => {
  const r = runOf(7, 2400, TABLE);
  assert.deepEqual(stopOf(300, r), { stopS: 300, by: 'cap' });
  assert.deepEqual(stopOf(null, r), { stopS: 480, by: 'end' });
  assert.equal(stopOf(null, runOf(8, 135, TABLE)), null, 'a whole video ends by itself');
  assert.equal(stopOf(null, null), null);
});

test('the buffer is counted from the stretch\'s start', () => {
  assert.equal(aheadOf([[0, 12]], 0), 12);
  assert.equal(aheadOf([[0, 12]], 600), 0, 'the start of the video is not the stretch');
  assert.equal(aheadOf([[0, 3], [599.98, 604.5]], 600), 4.5);
  assert.equal(aheadOf([[600.5, 610]], 600), 0, 'a range that starts after the stretch\'s start does not count');
  const tr = { length: 1, start: () => 598, end: () => 605 };
  assert.equal(aheadOf(tr, 600), 5, 'a TimeRanges');
  assert.equal(aheadOf(null, 0), 0);
});

test('the clock of a stretch reads seconds from its start and keeps the video\'s own smoothing', () => {
  const v = { currentTime: 600, paused: true, seeking: false, ended: false, readyState: 4, playbackRate: 1 };
  let ms = 0;
  const c = createTrackClock({ video: v, now: () => ms, startS: 600 });
  assert.equal(c.time(), 0, 'put at the start: 0');
  v.paused = false;
  let real = 600;
  for (let f = 0; f < 72 * 10; f++) { ms += 1000 / 72; real += 1 / 72; if (f % 18 === 0) v.currentTime = Math.floor(real * 4) / 4; c.time(); }
  assert.ok(Math.abs(c.time() - (real - 600)) < 0.3, 'ten seconds in: ' + c.time());
  const whole = createTrackClock({ video: { currentTime: 42, paused: true, seeking: false, ended: false, readyState: 4 }, now: () => 0 });
  assert.equal(whole.time(), 42, 'no startS: the video\'s own time, as before');
  assert.equal(createTrackClock({ video: { currentTime: 5, paused: true }, now: () => 0, startS: -3 }).time(), 5, 'a start under 0 is none');
});

test('a level that is a stretch is used only by a run of that stretch; any other level fits any run', () => {
  const lv = { stretch: { startS: 600, endS: 1080, videoS: 2400 } };
  assert.equal(stretchFits(lv, { stretch: { startS: 600, endS: 1080 } }), true);
  assert.equal(stretchFits(lv, { stretch: { startS: 600, endS: 900 } }), true, 'cut short at the video\'s end');
  assert.equal(stretchFits(lv, { stretch: { startS: 600 + 2 * SAME_S, endS: 1080 } }), false);
  assert.equal(stretchFits(lv, { stretch: null }), false, 'a whole run never lays a stretch\'s grid');
  assert.equal(stretchFits(lv, null), false);
  assert.equal(stretchFits({}, { stretch: { startS: 600, endS: 1080 } }), true, 'a level with no stretch (his takes) fits');
  assert.equal(stretchFits({}, {}), true);
  assert.equal(stretchFits(null, {}), true);
});

test('every stretch written in a level file is in the stream\'s table, and the other way round', () => {
  const written = {};
  for (const id of levelIds()) { const lv = readLevel(id); if (lv.stretch) written[id] = lv.stretch; }
  assert.deepEqual(Object.keys(written).sort(), Object.keys(STRETCHES).sort());
  for (const [id, s] of Object.entries(written)) assert.deepEqual(readStretch(s), readStretch(STRETCHES[id]), 'video ' + id);
});

test('a stretch level runs on its own clock: 5 to 10 minutes from 0, inside the video, and the page reads it', () => {
  for (const id of Object.keys(STRETCHES)) {
    const lv = readLevel(id), s = readStretch(lv.stretch);
    const len = s.endS - s.startS;
    assert.ok(len >= 299 && len <= 601, `video ${id}: ${len} s`);
    assert.ok(s.startS >= 0 && s.endS <= s.videoS + SAME_S, 'video ' + id + ' inside');
    assert.ok(Math.abs(lv.duration - len) < 0.5, `video ${id}: duration ${lv.duration} is the stretch's ${len}`);
    assert.ok(lv.grid.beats[0] >= 0 && lv.grid.beats[lv.grid.beats.length - 1] <= lv.duration + 0.5, 'video ' + id + ' beats on the stretch\'s clock');
    for (const e of lv.plan) assert.ok(e.popAt >= 0 && e.popAt <= lv.duration, 'video ' + id + ' plan inside');
    const chk = checkLevel(lv);
    assert.ok(chk.ok, 'video ' + id + ': ' + chk.why);
    assert.equal(runOf(id, s.videoS).lenS, len);
  }
});

test('the levels with no stretch (the 26 catalogue levels among them) play their whole video as before', () => {
  const ids = levelIds().filter((id) => !readLevel(id).stretch);
  assert.ok(ids.length >= 26);
  for (const id of ['113466', '109749', '42488', '115970', '68081']) assert.ok(ids.includes(id), id);
  for (const id of ids) {
    assert.equal(stretchOf(id), null, 'video ' + id);
    const r = runOf(id, 135);
    assert.deepEqual(r, { startS: 0, lenS: 135, stretch: null });
    assert.equal(stopOf(null, r), null);
  }
});
