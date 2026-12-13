// Pass 16, lane SHOT2: the shot is a ball you can follow from the hand, slower (about a quarter of a second to the
// video); the hit is decided at the press and plays in the frame the shot lands (its event, score, tick in the hand and
// burst together); the target is claimed and held for its shot; a seek drops the shots in flight with nothing booked;
// the impact is about half of pass 15; and the soft sprites near the eye stay small (the headset's fill).
import test from 'node:test';
import assert from 'node:assert/strict';
import { FEEL, createShots, flightTime, headRadius } from '../play/shotFx.js';
import { sparkCount } from '../play/rules.js';
import { stage, mountIt, frames, THREE, HAND } from './stage-harness.mjs';

const C = { accent: [255, 105, 180], hot: [255, 60, 120], gold: [255, 226, 150], white: [255, 250, 244] };
const dots = () => { const s = { list: [], dot(x, y, z, r, cr, cg, cb, a) { s.list.push({ x, y, z, r, a }); } }; return s; };
const dist = (a, b) => Math.hypot(a.x - b.x, a.y - b.y, a.z - b.z);

test('the flight: about a quarter of a second to the video, never a blink up close, never long far out', () => {
  assert.ok(flightTime(5) >= 0.2 && flightTime(5) <= 0.3, 'to the video at 5 m: ' + flightTime(5));
  assert.equal(flightTime(0.5), FEEL.headMinS);
  assert.equal(flightTime(40), FEEL.headMaxS);
  // the head is a few centimetres at the hand; pass 18 (TRAIL): a fifth smaller than pass 16 at every distance
  assert.ok(headRadius(0.35) >= 0.02 && headRadius(0.35) <= 0.05, 'at the hand: ' + headRadius(0.35));
  for (const d of [0.35, 1, 2, 5, 10]) { const k = headRadius(d) / (0.022 + 0.02 * d); assert.ok(k > 0.79 && k < 0.81, 'a fifth smaller at ' + d + ' m: ' + k.toFixed(3)); }
});

test('from the first frame the ball is at the hand, the trail starts there, and nothing soft is big near the eye', () => {
  const shots = createShots({ mote: () => {}, rand: () => 0.5, C, THREE });
  const eye = { x: 0, y: 0, z: 0 }, o = { x: 0.17, y: -0.3, z: -0.28 }, p = { x: 0, y: 0.2, z: -4 };
  shots.fire(o, p, { hit: true, beat: true, streak: 1 });
  const m = new THREE.Matrix4(), at = new THREE.Vector3(), q = new THREE.Quaternion(), sc = new THREE.Vector3();
  let first = true, frames = 0, most = 0;
  while (shots.live() && frames < 200) {
    const s = dots();
    shots.draw(s, eye, 1 / 72);
    frames++;
    most = Math.max(most, s.list.length);
    if (frames === 2) { let near = 0; shots.trail.each((x, y, z) => { if (dist({ x, y, z }, o) < 0.03) near++; }); assert.ok(near >= 1, 'the trail starts at the hand: ' + near); }
    shots.trail.each((x, y, z, r) => { const de = Math.hypot(x, y, z); if (de < 1) assert.ok(r <= 0.045 && r / de < 0.03, 'a trail particle near the eye stays small: ' + r.toFixed(4) + ' m at ' + de.toFixed(2)); });
    for (const d of s.list) if (dist(d, eye) < 1) assert.ok(d.r <= 0.045, 'a soft sprite near the eye stays small: ' + d.r.toFixed(3) + ' m at ' + dist(d, eye).toFixed(2));
    if (frames === 2) { shots.mesh.getMatrixAt(0, m); m.decompose(at, q, sc); assert.ok(dist(at, o) < 0.1, 'still by the hand a frame later: ' + dist(at, o).toFixed(3)); }
    if (first) {
      first = false;
      assert.equal(shots.mesh.count, 1, 'the ball is drawn in the first frame');
      shots.mesh.getMatrixAt(0, m); m.decompose(at, q, sc);
      assert.ok(dist(at, o) < 1e-6, 'at the hand: ' + dist(at, o).toFixed(3));
      assert.ok(sc.x >= 0.02, 'a few centimetres: ' + sc.x.toFixed(3));
    }
  }
  assert.ok(most <= 3, 'pass 18: no trail dots in the sprite layer, a halo and the muzzle: ' + most);
  assert.ok(frames / 72 >= flightTime(4), 'it flew for ' + (frames / 72).toFixed(3) + ' s');
});

test('the shot is steered onto where its target is drawn', () => {
  const shots = createShots({ mote: () => {}, rand: () => 0.5, C, THREE });
  const k = shots.fire({ x: 0, y: 0, z: 0 }, { x: 0, y: 0, z: -3 }, { hit: true });
  shots.step(0.05, { x: 0, y: 0, z: 0 });
  shots.aim(k, 1, 0, -3);
  assert.ok(Math.abs(k.d.x - 1 / Math.hypot(1, 3)) < 1e-9, 'it now heads for the moved target');
});

test('the impact is about half of pass 15: half the sparks, no white flash, smaller points', () => {
  assert.equal(sparkCount('pop', false, 0), Math.round(16 / 2));
  assert.equal(sparkCount('cut', false, 0), Math.round(16 / 2));
  assert.ok(sparkCount('cut', true, 12) > sparkCount('cut', false, 12) && sparkCount('cut', false, 12) > sparkCount('cut', false, 0), 'the beat and the streak still escalate');
  assert.ok(FEEL.sparkSize <= 0.7 && FEEL.ringA <= 0.6 && FEEL.pointsK <= 0.75 && FEEL.textPop < 0.4);
  assert.ok(FEEL.impactGlow * 1.25 < 0.03 * 2.6, 'the hit swell is smaller than pass 15 colour swell');
});

test('in the play lane: the hit, its tick and its points wait for the shot and all come in the frame it lands', async () => {
  const s = stage('', { presenting: true });
  s.cut.setPlan([{ type: 'card', at: 1.0, popAt: 1.42, az: 6, el: 8 }]);
  const h = await mountIt(s);
  await frames(s, h, 1.6);
  const c = h.api.targets().cards[0];
  assert.ok(c, 'a card is up');
  const pressT = s.cut.time() + 1 / 60;
  h.api.fireAt(c, 'right', HAND);
  s.cut.tick(1 / 60); h.frame(1 / 60);
  assert.equal(s.events.shot.length, 1, 'the shot is fired at the press');
  assert.equal(s.events.cut.length, 0, 'no hit yet');
  assert.equal(s.cut.score.cuts, 0);
  const ticks = s.xr.haptics.length;
  assert.equal(ticks, 1, 'only the muzzle tick at the press');
  assert.equal(h.api.targets().cards[0].claimed, true, 'the card is claimed');
  // a second shot at the same card goes past it
  h.api.fireAt(h.api.targets().cards[0], 'left', HAND);
  s.cut.tick(1 / 60); h.frame(1 / 60);
  assert.equal(s.events.shot[1].hit, null, 'a claimed card is not taken twice');
  let landedAt = -1, frame = 0;
  for (; frame < 40 && landedAt < 0; frame++) {
    const before = s.xr.haptics.length;
    s.cut.tick(1 / 60); h.frame(1 / 60);
    if (s.events.cut.length) {
      landedAt = s.cut.time();
      assert.ok(s.xr.haptics.length > before, 'the hit tick in the landing frame');
      assert.equal(s.cut.score.cuts, 1, 'scored in the landing frame');
      assert.ok(h.api.stats().floats >= 1, 'its points in the landing frame');
    }
  }
  assert.ok(landedAt > 0, 'it landed');
  const flew = landedAt - pressT;
  assert.ok(flew >= FEEL.headMinS - 1e-6 && flew <= FEEL.headMaxS + 2 / 60, 'flew ' + flew.toFixed(3) + ' s');
  assert.ok(Math.abs(s.events.cut[0].t - pressT) < 1e-6, 'judged at the press');
  h.dispose();
});

test('a bubble a shot flies at waits at its edge for it, and a seek drops what is in flight with nothing booked', async () => {
  const s = stage('', { presenting: true });
  s.cut.setPlan([{ type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: -8, el: 8 }, { type: 'card', at: 11.6, popAt: 12.02, az: 6, el: 8 }]);
  const h = await mountIt(s);
  let fired = false;
  await frames(s, h, 11, (t) => {   // pass 27: the bubble flies about 40 % longer (and the card comes later)
    const b = h.api.targets().bubbles[0];
    if (b && !fired && t >= b.edgeAt - 0.03) { fired = true; h.api.fireAt(b, 'right', HAND); }
  });
  assert.ok(fired);
  const pops = s.events.pop.filter((e) => e.kind === 'subliminal');
  assert.equal(pops.length, 1);
  assert.equal(pops[0].by, 'shot', 'popped by its shot, not at its edge');
  // the card: fired at, then a seek before it lands
  await frames(s, h, 2.6);
  const c = h.api.targets().cards[0];
  assert.ok(c, 'the card is up');
  h.api.fireAt(c, 'right', HAND);
  s.cut.tick(1 / 60); h.frame(1 / 60);
  assert.equal(h.api.stats().flights, 1);
  s.cut.tick(3); h.frame(1 / 60);
  assert.equal(h.api.stats().flights, 0, 'dropped');
  await frames(s, h, 0.5);
  assert.equal(s.events.cut.length, 0, 'nothing booked');
  h.dispose();
});
