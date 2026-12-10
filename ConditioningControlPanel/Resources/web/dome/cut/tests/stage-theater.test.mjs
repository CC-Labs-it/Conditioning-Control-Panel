// Lane STAGE (round 9): theater mode 'bubbles' and the gaze (play/theater.js), no browser. The plan thinned to the
// three kinds and the theater's pace, a bubble's way kept out of the rest cone, the dwell and each trap case of the
// proposal (looking at the video pops nothing, a bubble sliding under a still head never arms, the ring reopens when
// the head leaves, no dwell under a covering effect), then the lane mounted on the flat page: the pointer moved onto
// a bubble pops it by gaze, a click pops one at once, one nobody pops goes off softly, nothing is scored.
import test from 'node:test';
import assert from 'node:assert/strict';
import { THEATER, PLAY, makeGrid } from '../core/contract.js';
import { thinPlan, ownTheater, inDrop, gapBeats, placeClear, pathGap, rayDisc, makeGaze, gazeStep, gazeFill, gazeRing, createAim, angleBetween, THEATER_CAP, GAZE } from '../play/theater.js';
import { edgeOf } from '../play/rules.js';
import { stage as harness, mountIt, frames, fakeCanvas } from './stage-harness.mjs';

const grid = makeGrid({ bpm: 120, offset: 0, sections: [{ t: 0, kind: 'intro' }, { t: 40, kind: 'drop' }, { t: 60, kind: 'break' }] });

test('thinPlan: only the three kinds, one every THEATER.everyBeats beats, half that in a drop', () => {
  const plan = [];
  for (let b = 4; b < 160; b++) {
    const popAt = b * 0.5;
    plan.push({ type: b % 5 === 0 ? 'card' : 'bubble', kind: ['subliminal', 'spiral', 'glitch', 'flash'][b % 4], at: popAt - PLAY.leadS, popAt, az: 0, el: 8 });
  }
  const thin = thinPlan(plan, grid);
  assert.ok(thin.length > 4);
  for (const e of thin) { assert.ok(THEATER.kinds.includes(e.kind), e.kind); assert.notEqual(e.type, 'card'); }
  for (let i = 1; i < thin.length; i++) {
    const gap = Math.round((thin[i].popAt - thin[i - 1].popAt) / 0.5);
    assert.ok(gap >= gapBeats(grid, thin[i].popAt), 'beats apart: ' + gap + ' at ' + thin[i].popAt);
  }
  assert.equal(inDrop(grid, 45), true); assert.equal(inDrop(grid, 30), false);
  assert.equal(gapBeats(grid, 45), THEATER.everyBeats / 2);
  const inD = thin.filter((e) => e.popAt >= 41 && e.popAt < 60);
  const before = thin.filter((e) => e.popAt >= 21 && e.popAt < 40);
  assert.ok(inD.length > before.length, 'a drop deals more: ' + inD.length + ' against ' + before.length);
  // the live beat with no plan: the kinds in turn, the same pace
  const a = ownTheater(grid, 8, 0), b = ownTheater(grid, a.next, 1);
  assert.equal(b.popAt - a.popAt, THEATER.everyBeats * 0.5);
  assert.notEqual(a.kind, b.kind);
});

test('the rest cone: a theater bubble\'s whole way stays clear of where the head rests', () => {
  const rest = { az: 0, el: 12 };
  const p = placeClear(0, 14, rest, (az, el) => edgeOf(az, el));
  assert.equal(p.moved, true, 'a bubble on the head\'s line is moved');
  assert.ok(pathGap(p.az, p.el, edgeOf(p.az, p.el), rest) >= THEATER.restConeDeg, 'gap ' + p.gap);
  const q = placeClear(-35, 20, rest, (az, el) => edgeOf(az, el));
  assert.equal(q.moved, false, 'one well away stays where the plan put it');
  // the cone follows the head, not the frame: a head resting to the right clears the right
  const r = placeClear(25, 8, { az: 25, el: 8 }, (az, el) => edgeOf(az, el));
  assert.ok(pathGap(r.az, r.el, edgeOf(r.az, r.el), { az: 25, el: 8 }) >= THEATER.restConeDeg);
});

test('the disc: the head\'s ray meets a bubble\'s own disc, with no forgiving cone', () => {
  const O = { x: 0, y: 0, z: 0 };
  const c = { x: 0, y: 0, z: -4 };
  assert.equal(rayDisc(O, { x: 0, y: 0, z: -1 }, c, 0.3).hit, true);
  const off = 0.35 / 4;
  const L = Math.hypot(off, 1);
  assert.equal(rayDisc(O, { x: off / L, y: 0, z: -1 / L }, c, 0.3).hit, false, 'just past its rim is not on it');
  assert.equal(rayDisc(O, { x: 0, y: 0, z: 1 }, c, 0.3).hit, false, 'behind is not on it');
});

test('the dwell: moved onto it arms and pops after THEATER.gazeDwellS; the ring closes as it fills', () => {
  const g = makeGaze();
  const dt = 1 / 60;
  let popped = -1;
  for (let i = 0; i < 120; i++) if (gazeStep(g, { on: true, moved: THEATER.gazeArmDeg + 1, covered: false, dt }) && popped < 0) popped = i * dt;
  assert.ok(Math.abs(popped - (THEATER.gazeDwellS - dt)) < 2 * dt, 'popped at ' + popped);
  const h = makeGaze();
  for (let i = 0; i < 24; i++) gazeStep(h, { on: true, moved: 5, covered: false, dt });
  assert.ok(gazeFill(h) > 0.45 && gazeFill(h) < 0.55, 'half full: ' + gazeFill(h));
  assert.ok(gazeRing(h) < GAZE.ringOpen && gazeRing(h) > 1, 'the ring half closed');
});

test('trap: a bubble that slides under a still head never arms (looking at the video pops nothing)', () => {
  const g = makeGaze();
  for (let i = 0; i < 300; i++) assert.equal(gazeStep(g, { on: true, moved: 0.4, covered: false, dt: 1 / 60 }), false);
  assert.equal(g.armed, false);
  assert.equal(gazeFill(g), 0);
});

test('trap: the head leaves and the ring reopens; it comes back and the dwell starts from what is left', () => {
  const g = makeGaze();
  for (let i = 0; i < 30; i++) gazeStep(g, { on: true, moved: 5, covered: false, dt: 1 / 60 });
  const half = gazeFill(g);
  for (let i = 0; i < 6; i++) gazeStep(g, { on: false, moved: 5, covered: false, dt: 1 / 60 });
  assert.ok(gazeFill(g) < half, 'reopening');
  for (let i = 0; i < 60; i++) gazeStep(g, { on: false, moved: 0, covered: false, dt: 1 / 60 });
  assert.equal(gazeFill(g), 0, 'open again');
});

test('trap: no dwell counts while an effect covers the view', () => {
  const g = makeGaze();
  for (let i = 0; i < 200; i++) assert.equal(gazeStep(g, { on: true, moved: 5, covered: true, dt: 1 / 60 }), false);
  assert.equal(gazeFill(g), 0);
  let pop = false;
  for (let i = 0; i < 60 && !pop; i++) pop = gazeStep(g, { on: true, moved: 0, covered: false, dt: 1 / 60 });
  assert.equal(pop, true, 'armed when it moved on, it fills once the cover is gone');
});

test('the head\'s history: how far it moved in the last half second, and where it rests', () => {
  const a = createAim();
  for (let i = 0; i < 120; i++) a.push({ az: 0, el: 12 }, i / 60, 1 / 60);
  assert.equal(a.moved(2), 0);
  assert.ok(angleBetween(a.rest, { az: 0, el: 12 }) < 0.01);
  for (let i = 0; i < 10; i++) a.push({ az: i * 1.5, el: 12 }, 2 + i / 60, 1 / 60);
  assert.ok(a.moved(2 + 9 / 60) > THEATER.gazeArmDeg);
  assert.ok(a.rest.az < 4, 'the rest point follows slowly: ' + a.rest.az);
  assert.ok(THEATER_CAP * 0.8 <= THEATER.bandCap + 1e-9);
});

// ---- the lane mounted on the flat page -------------------------------------------------------------------------------
function bubblesPlan() {
  const plan = [];
  for (let b = 0; b < 12; b++) {
    const popAt = 1.5 + b * 0.6;
    plan.push({ type: b % 3 === 2 ? 'card' : 'bubble', kind: ['subliminal', 'spiral', 'glitch', 'flash'][b % 4], at: popAt - PLAY.leadS, popAt, az: (b % 2 ? -1 : 1) * 20, el: 10 });
  }
  return plan;
}

test('bubbles, mounted: only the three kinds, thinned, two in the air at most; one nobody pops goes off softly; nothing scored', async () => {
  const s = harness('auto=1', { canvas: fakeCanvas() });
  s.cut.setMode('bubbles');
  s.cut.setPlan(bubblesPlan());
  const h = await mountIt(s);
  let most = 0;
  await frames(s, h, 22, () => { most = Math.max(most, h.api.targets().bubbles.length); });
  const st = h.api.stats();
  assert.ok(st.theater.dealt >= 1, 'dealt ' + st.theater.dealt);
  assert.ok(most <= THEATER.maxInAir);
  for (const e of s.events.spawn) { assert.equal(e.type, 'bubble'); assert.ok(THEATER.kinds.includes(e.kind), e.kind); }
  const edge = s.events.pop.filter((p) => p.by === 'edge');
  assert.ok(edge.length >= 1, 'one went off by itself');
  for (const p of edge) assert.equal(p.power, THEATER.softPower);
  for (const p of s.events.payload) assert.equal(p.power, THEATER.softPower, 'softly');
  assert.equal(s.events.shot.length, 0, 'the ghost does not play theater');
  assert.equal(s.cut.score.score, 0); assert.equal(s.events.score, 0); assert.equal(s.events.miss.length, 0);
  h.dispose();
});

test('bubbles, mounted: the pointer moved onto a bubble pops it by gaze after the dwell; a click pops one at once', async () => {
  const canvas = fakeCanvas();
  const s = harness('', { canvas });
  s.cut.setMode('bubbles');
  s.cut.setPlan([{ type: 'bubble', kind: 'subliminal', at: 1, popAt: 1.42, az: -25, el: 12 }, { type: 'bubble', kind: 'spiral', at: 12, popAt: 12.42, az: 25, el: 12 }]);
  const h = await mountIt(s);
  canvas.fire('pointermove', { clientX: 1200, clientY: 700 });
  await frames(s, h, 1.6);
  const b = h.api.targets().bubbles[0];
  assert.ok(b, 'a bubble is up');
  // move onto it over a few frames, then rest there
  const from = { x: b.sx + 160, y: b.sy + 90 };
  let landed = null, popped = null;
  for (let i = 0; i <= 8; i++) {
    const u = i / 8;
    canvas.fire('pointermove', { clientX: from.x + (b.sx - from.x) * u, clientY: from.y + (b.sy - from.y) * u });
    await frames(s, h, 1 / 60);
  }
  await frames(s, h, 1.6, (t) => {
    const cur = h.api.targets().bubbles[0];
    if (cur) canvas.fire('pointermove', { clientX: cur.sx, clientY: cur.sy });
    if (landed == null) landed = t;
    const g = s.events.pop.find((p) => p.by === 'gaze');
    if (g && popped == null) popped = g.t;
  });
  assert.ok(popped != null, 'popped by gaze');
  assert.ok(popped - landed >= THEATER.gazeDwellS - 0.1 && popped - landed < THEATER.gazeDwellS + 0.3, 'after the dwell: ' + (popped - landed));
  assert.ok(h.api.stats().theater.armed >= 1);
  // the second: a click pops it at once
  await frames(s, h, 10.6);
  const c = h.api.targets().bubbles[0];
  assert.ok(c, 'the second is up');
  canvas.fire('pointerdown', { clientX: c.sx, clientY: c.sy, button: 0 });
  await frames(s, h, 2 / 60 + 0.3);   // pass 16: when its shot lands (FEEL.headMaxS at most)
  assert.ok(s.events.pop.some((p) => p.by === 'shot'), 'a click pops when its shot lands');
  assert.equal(s.cut.score.score, 0, 'nothing scored');
  h.dispose();
});

test('bubbles, mounted: a bubble that slides under a parked pointer never pops by gaze', async () => {
  const canvas = fakeCanvas();
  const s = harness('', { canvas });
  s.cut.setMode('bubbles');
  s.cut.setPlan([{ type: 'bubble', kind: 'glitch', at: 1, popAt: 1.42, az: -25, el: 12 }]);
  const h = await mountIt(s);
  await frames(s, h, 1.2);
  const b = h.api.targets().bubbles[0];
  canvas.fire('pointermove', { clientX: b.sx, clientY: b.sy });
  await frames(s, h, 3, () => {});
  assert.equal(s.events.pop.filter((p) => p.by === 'gaze').length, 0);
  assert.ok(h.api.stats().theater.slidUnder >= 1, 'it slid under a still pointer');
  h.dispose();
});
