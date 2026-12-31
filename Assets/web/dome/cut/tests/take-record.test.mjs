// Lane TAKE (round 5): the record page's pure rules (take/record.js): where a press aimed, what a tap records, the
// counts, the take the page posts, the both-grips stop, and the "play it" and "again" addresses.
import test from 'node:test';
import assert from 'node:assert/strict';
import { makeGrid, createCut } from '../core/contract.js';
import { RECORD, aimOf, faceButton, makeTap, countTaps, buildTake, createGripStop, playItSearch, againSearch } from '../take/record.js';
import { mount } from '../take/index.js';

const close = (a, b, eps = 1e-6) => Math.abs(a - b) < eps;

test('aim: where a ray meets the sphere round the seated eye, in degrees about straight ahead', () => {
  const a = aimOf({ x: 0, y: 0, z: 0 }, { x: 0, y: 0, z: -1 });
  assert.ok(close(a.az, 0) && close(a.el, 0) && close(a.point.z, -RECORD.aimR));
  const r = aimOf({ x: 0, y: 0, z: 0 }, { x: Math.sin(Math.PI / 6), y: 0, z: -Math.cos(Math.PI / 6) });
  assert.ok(close(r.az, 30, 1e-6));
  const u = aimOf({ x: 0, y: 0, z: 0 }, { x: 0, y: 1, z: -1 });
  assert.ok(close(u.el, 45, 1e-6));
  // a hand low and to the right, pointing at the eye's straight-ahead point 4.2 m out, reads as straight ahead
  const hand = { x: 0.25, y: -0.35, z: -0.2 };
  const tgt = { x: 0, y: 0, z: -RECORD.aimR };
  const h = aimOf(hand, { x: tgt.x - hand.x, y: tgt.y - hand.y, z: tgt.z - hand.z });
  assert.ok(Math.abs(h.az) < 0.01 && Math.abs(h.el) < 0.01, `${h.az} ${h.el}`);
  // behind or to the side is still an angle (the level keeps it out of the aim when outside the window)
  assert.ok(close(aimOf({ x: 0, y: 0, z: 0 }, { x: 1, y: 0, z: 0 }).az, 90));
  assert.equal(aimOf({ x: 0, y: 0, z: 9 }, { x: 0, y: 0, z: 1 }), null);
});

test('a tap: the clock time, the hand, the button and the aim; the left face buttons are X and Y', () => {
  assert.equal(faceButton('left', 'a'), 'x');
  assert.equal(faceButton('left', 'b'), 'y');
  assert.equal(faceButton('right', 'a'), 'a');
  assert.equal(faceButton('right', 'grip'), null);
  assert.deepEqual(makeTap(12.34567, 'right', 'trigger', { az: 10.123, el: -3.456 }), { t: 12.346, hand: 'right', button: 'trigger', az: 10.12, el: -3.46 });
  assert.deepEqual(makeTap(1, 'mouse', 'space', null), { t: 1, hand: 'mouse', button: 'space', az: null, el: null });
  assert.equal(makeTap(1, 'left', 'grip', null), null);
  const taps = [makeTap(1, 'right', 'trigger'), makeTap(2, 'left', 'trigger'), makeTap(3, 'left', 'x'), makeTap(4, 'mouse', 'click'), makeTap(5, 'mouse', 'rightclick')];
  assert.deepEqual(countTaps(taps), { bubble: 2, card: 2, word: 1 });
});

test('the take the page posts: cut-take/1 with the grid\'s first beat as its offset (serve-cut.test.mjs checks the server keeps it whole)', () => {
  const grid = makeGrid({ bpm: 128, beats: [0.31, 0.78, 1.25, 1.72], sections: [] });
  const taps = [makeTap(1.2, 'right', 'trigger', { az: 3, el: 9 }), makeTap(2.5, 'mouse', 'space', null)];
  const take = buildTake({ video: 113466, length: 64.25, taps, grid });
  assert.deepEqual(take, { format: 'cut-take/1', video: '113466', length: 64.25, taps, grid: { bpm: 128, offset: 0.31 } });
  assert.equal(buildTake({ video: '9', length: 1, taps: [], grid: makeGrid({ bpm: 100, offset: 0.5 }) }).grid.offset, 0.5);
});

test('both grips held a second stop the take, once; letting go re-arms', () => {
  const g = createGripStop();
  let fired = 0;
  for (let i = 0; i < 50; i++) if (g.step(0.016, true, false)) fired++;
  assert.equal(fired, 0, 'one grip is not a stop');
  for (let i = 0; i < 59; i++) if (g.step(1 / 60, true, true)) fired++;
  assert.equal(fired, 0, 'not before the second');
  for (let i = 0; i < 120; i++) if (g.step(1 / 60, true, true)) fired++;
  assert.equal(fired, 1, 'once');
  g.step(0.016, false, true);
  assert.equal(g.held, 0);
});

test('"play it" opens the same video with hand=1, "again" records another take', () => {
  assert.equal(playItSearch('?record=1&v=113466&len=full', '113466', null), '?v=113466&len=full&hand=1');
  assert.equal(playItSearch('?record=1', '113466', 300), '?hand=1&v=113466&len=300');
  assert.equal(playItSearch('?record=1&lanes=stream,sync,play,take', '42', null), '?lanes=stream%2Csync%2Cplay%2Ctake&hand=1&v=42&len=full');
  assert.equal(againSearch('?v=113466&len=full&hand=1', '113466', null), '?v=113466&len=full&record=1');
  assert.equal(againSearch('?record=1', '7', null), '?record=1&v=7&len=full');
  for (const s of [playItSearch('?record=1', '1', null), againSearch('', '1', null)]) assert.ok(!/[^?&=%\w.,]/.test(s), s);
});

test('the lane does nothing when the page is not recording', async () => {
  const cut = createCut();
  const lane = await mount({ cut });
  assert.deepEqual(lane.api.state(), { recording: false });
  lane.frame(0.016);
  lane.dispose();
});
