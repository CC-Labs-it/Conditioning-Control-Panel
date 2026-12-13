// Pass 22, lane BLADE: the Laser's look inside the performance law. The beam grows over 0.35 s, thins over the last bar
// and draws back over 0.5 s (nothing jumps); the pilot breathes at 0.5 Hz; at rest the laser adds no draw (the ring and
// the pilot ride the sprite layer, the beam the aim lines), and while it runs only the trail's one mesh, compiled at
// mount; motion low drops the trail and the motes. Pass 23 (lane FLAIR): the three afterimages became one trail.
import test from 'node:test';
import assert from 'node:assert/strict';
import { beamLook, pilotBreath, BEAM } from '../play/laser.js';
import { createLaserFx, LASER_RING } from '../play/laserFx.js';
import { stage, mountIt, frames, HAND, THREE } from './stage-harness.mjs';

test('the beam rises over at least 0.3 s, thins over the last bar, draws back over 0.5 s', () => {
  const o = {};
  beamLook(0, 0, 8, 0.5, o); assert.equal(o.grow, 0);
  beamLook(0.1, 0, 8, 0.5, o); assert.ok(o.grow > 0 && o.grow < 1);
  beamLook(0.35, 0, 8, 0.5, o); assert.equal(o.grow, 1); assert.equal(o.width, 1);
  beamLook(5.0, 0, 8, 0.5, o); assert.equal(o.width, 1, 'full width until the last bar');
  beamLook(7.0, 0, 8, 0.5, o); assert.ok(o.width < 1 && o.width > BEAM.thinTo, 'thinning in the last bar');
  beamLook(8.25, 0, 8, 0.5, o); assert.ok(o.on && o.grow < 1 && o.alpha < 1, 'drawing back');
  beamLook(8.6, 0, 8, 0.5, o); assert.equal(o.on, false, 'gone 0.5 s after the end');
  let prev = 0, worst = 0;
  for (let t = 0; t <= 8.6; t += 1 / 72) { beamLook(t, 0, 8, 0.5, o); worst = Math.max(worst, Math.abs(o.alpha - prev)); prev = o.alpha; }
  assert.ok(worst < 0.09, 'no step jumps in one frame (an ease over 0.35 s peaks near 2/0.35/72): ' + worst);
  assert.ok(BEAM.growS >= 0.3 && BEAM.backS >= 0.3);
});

test('the pilot breathes slowly and the ring has ten ticks', () => {
  assert.equal(BEAM.pilotHz, 0.5);
  const a = pilotBreath(0), b = pilotBreath(0.5);
  assert.ok(b > a && b <= 1 && pilotBreath(1.5) >= 0.09);
  assert.equal(LASER_RING.ticks, 10);
  const dots = [];
  const sprites = { ring() {}, dot(...a) { dots.push(a); } };
  const fx = createLaserFx({ THREE: null });
  fx.ring(sprites, { x: 0, y: 0, z: -0.5 }, { x: 0, y: 0, z: 0 }, 0.02, 0.5, 0, { tick: [255, 0, 0], ready: [255, 0, 0], track: [0, 0, 0] }, 1);
  // second pass: ten ticks, and a white heart in each lit one (the half-filled ring reads at the hand)
  const ticks = dots.filter((d) => d[4] === 255 && d[5] === 0);
  assert.equal(ticks.length, 10);
  assert.equal(ticks.filter((d) => d[7] > 0.5).length, 5, 'half the ring lit');
  assert.equal(dots.length - ticks.length, 5, 'a white heart in each lit tick');
});

test('the trail: one mesh, hidden at rest, shown only behind a swing, never with motion low', () => {
  const fx = createLaserFx({ THREE });
  assert.ok(fx.mesh && fx.mesh.visible === false);
  const b = { x: 0, y: 0, z: 0 };
  for (let i = 0; i < 30; i++) fx.note(i / 60, b, { x: 0, y: 0, z: -6 });
  fx.trail(0.5, 1, false);
  assert.equal(fx.mesh.visible, false, 'a still beam leaves no trail');
  for (let i = 0; i < 30; i++) fx.note(0.5 + i / 60, b, { x: Math.sin(i / 6) * 4, y: 0, z: -6 });
  fx.trail(1.0, 1, false);
  assert.equal(fx.mesh.visible, true, 'a swing leaves a trail');
  fx.trail(1.0, 1, true);
  assert.equal(fx.mesh.visible, false, 'motion low: none');
  fx.dispose();
});

test('in the lane: at rest the laser adds nothing that draws; while it runs the beam is the right aim line and the trail swings behind', async () => {
  const s = stage('');
  s.cut.setPlan([{ type: 'card', at: 3.0, popAt: 3.4, az: 0, el: 4 }]);
  const h = await mountIt(s);
  const ghosts = s.field.children.find((m) => m.name === 'cut-laser-trail');
  assert.ok(ghosts, 'the trail mesh is in the field from mount');
  await frames(s, h, 0.5);
  assert.equal(ghosts.visible, false, 'at rest: hidden');
  s.cut.flowDev({ laser: true });
  await frames(s, h, 0.3);
  assert.equal(ghosts.visible, false, 'ready: still hidden (the pilot and the ring ride the sprites)');
  assert.equal(h.api.stats().lines.beam, 0);
  s.cut.flowDev({ laseron: true });
  for (let i = 0; i < 40; i++) { h.api.beam(HAND, { x: Math.sin(i / 5) * 2, y: 0.3, z: -4 }); await frames(s, h, 1 / 60); }
  const L = h.api.stats().laser;
  assert.equal(L.on, true);
  assert.equal(h.api.stats().lines.beam, 1, 'the right line is the beam');
  assert.ok(L.grow > 0.99);
  assert.ok(L.fx.peakCols >= 2, 'the trail drew behind the swing');
  assert.ok(L.fx.end === 'video' || L.fx.end === 'wall' || L.fx.end === 'floor', 'the beam ends on a surface of the room: ' + L.fx.end);
  h.dispose();
});
