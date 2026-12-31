// Pass 15, lane JUICE: the shot you can see (play/shotFx.js), the feel table the rules read, and the play lane wired to
// it: the head lands fast, the trail pours in and sheds, the muzzle flashes, a miss is quieter, the streak and the beat
// are bigger, the jolt is millimetres and moves the video screen more, never at low motion, and nothing grows.
import test from 'node:test';
import assert from 'node:assert/strict';
import { FEEL, createShots, streakK, flightTime, popScale, shotLook, shotLife } from '../play/shotFx.js';
import { SHAKE, HAPTICS, hapticsFor, shakeAmp, sparkCount, shakeAt } from '../play/rules.js';
import { stage, mountIt, frames, THREE, HAND } from './stage-harness.mjs';

const C = { accent: [255, 105, 180], hot: [255, 60, 120], gold: [255, 226, 150], white: [255, 250, 244] };
function fakeSprites() {
  const s = { dots: [], dot(x, y, z, r, cr, cg, cb, a) { s.dots.push({ x, y, z, r, c: [cr, cg, cb], a }); } };
  return s;
}
function moteLog() { const list = []; return { list, mote: (x, y, z, vx, vy, vz, size, c, a, life) => list.push({ x, y, z, size, c: c.slice(), a, life }) }; }

test('the feel table is what the rules play: jolt, hand, sparks', () => {
  assert.equal(SHAKE.popM, FEEL.joltPopM); assert.equal(SHAKE.cutM, FEEL.joltCardM); assert.equal(SHAKE.lifeS, FEEL.joltS);
  assert.equal(HAPTICS.cut.intensity, FEEL.buzzCut); assert.equal(HAPTICS.echo.afterMs, FEEL.buzzEchoAfterMs);
  assert.equal(sparkCount('pop', false, 0), FEEL.sparksPop);
  // a few millimetres, bigger on the beat, settled inside about 140 ms, nothing at low motion
  const card = shakeAmp('cut', false), beat = shakeAmp('cut', true);
  assert.ok(card >= 0.002 && beat <= 0.0051 && beat > card, card + ' ' + beat);
  assert.equal(shakeAmp('pop', true, 'strong', true), 0);
  assert.ok(FEEL.joltS <= 0.15 && shakeAt(FEEL.joltS) === 0);
  // the video screen at 5 m moves about a fifth of a degree on a beat hit, never a whole degree
  const deg = Math.atan2(beat * (1 + FEEL.screenK), 5) * 180 / Math.PI;
  assert.ok(deg > 0.1 && deg < 0.5, 'screen ' + deg.toFixed(3) + ' degrees');
});

test('the hand: a streak firms the tick, the beat ticks twice, a shot is lighter than a hit, never above 1', () => {
  const plain = hapticsFor('cut', false, 'firm', 0)[0].intensity, full = hapticsFor('cut', false, 'firm', 1)[0].intensity;
  assert.ok(full > plain && full <= 1);
  assert.equal(hapticsFor('pop', true, 'firm', 1).length, 2);
  assert.ok(hapticsFor('shot', false)[0].intensity < plain);
  assert.deepEqual(hapticsFor('cut', true, 'off', 1), []);
  assert.equal(streakK(0), 0); assert.equal(streakK(FEEL.streakFull * 3), 1);
});

test('the shot: the head lands within its time however far, the beat is bigger, the streak brighter, a miss quieter', () => {
  assert.ok(flightTime(12) <= FEEL.headMaxS + 1e-9 && flightTime(0.3) >= FEEL.headMinS - 1e-9);
  const hit = shotLook(true, false, 0, {}), beat = shotLook(true, true, 0, {}), hot = shotLook(true, false, 1, {}), miss = shotLook(false, false, 1, {});
  assert.ok(beat.size > hit.size && hot.size > hit.size && hot.alpha > hit.alpha && hot.shed > hit.shed);
  assert.ok(miss.alpha < hit.alpha && miss.size < hit.size && miss.shed === 0);
  assert.ok(shotLife(40) <= FEEL.headMaxS + FEEL.trailS + 1e-9);
  assert.ok(popScale(0) === 1 && popScale(FEEL.textPopS) === 1 && popScale(FEEL.textPopS / 2) > 1.2);
  assert.ok(popScale(FEEL.textPopS / 2, true) > popScale(FEEL.textPopS / 2));
});

test('a shot in flight: a solid head, a trail of single dots, motes shed along the way, gone after its life', () => {
  const m = moteLog();
  const shots = createShots({ mote: m.mote, rand: () => 0.5, C, THREE });
  const o = { x: 0.17, y: -0.3, z: -0.28 }, p = { x: 0, y: 0.4, z: -3 };
  shots.fire(o, p, { hit: true, beat: false, streak: 0.5 });
  const muzzle = m.list.length;
  assert.equal(muzzle, FEEL.muzzleSparks, 'sparks out of the hand');
  const eye = { x: 0, y: 0, z: 0 };
  let s = fakeSprites();
  shots.draw(s, eye, 0.1);   // in flight
  assert.equal(shots.mesh.count, 1, 'a solid head');
  assert.ok(s.dots.length <= 3, 'pass 18: no trail dots in the sprite layer, only a halo and the muzzle: ' + s.dots.length);
  for (let i = 0; i < 60; i++) { s = fakeSprites(); shots.draw(s, eye, 1 / 72); }
  assert.equal(m.list.length - muzzle, shotLook(true, false, 0.5, {}).shed, 'every mote shed along the way');
  assert.equal(shots.live(), 0, 'gone after ' + shotLife(3.1).toFixed(3) + ' s');
  assert.equal(shots.mesh.count, 0, 'no head left');
  // a miss sheds nothing
  const m2 = moteLog();
  const s2 = createShots({ mote: m2.mote, rand: () => 0.5, C });
  s2.fire(o, { x: 0, y: 0, z: -12 }, { hit: false });
  for (let i = 0; i < 60; i++) s2.draw(fakeSprites(), eye, 1 / 72);
  assert.equal(m2.list.length, FEEL.muzzleSparks);
});

test('the pool never grows and Gentle Visuals draws no white core at the hand', () => {
  const m = moteLog();
  const shots = createShots({ mote: m.mote, rand: () => 0.3, C });
  const o = { x: 0.17, y: -0.3, z: -0.28 };
  for (let i = 0; i < 40; i++) shots.fire(o, { x: 0, y: 0, z: -2 }, { hit: true });
  assert.equal(shots.live(), FEEL.shots);
  const one = (low) => {
    const sh = createShots({ mote: () => {}, rand: () => 0.3, C });
    sh.fire(o, { x: 0, y: 0, z: -2 }, { hit: true, low });
    const s = fakeSprites();
    sh.draw(fakeSprites(), { x: 0, y: 0, z: 0 }, 0.01);   // pass 16: its press frame draws it at age 0
    sh.draw(s, { x: 0, y: 0, z: 0 }, 0.01);
    return s.dots.filter((d) => d.x === o.x && d.y === o.y && d.z === o.z && d.a > 0.01 && d.r >= FEEL.muzzleCore * 0.6 - 1e-9);   // the trail starts here too, smaller
  };
  assert.equal(one(false).length, 2, 'glow and core at the hand');
  const low = one(true);
  assert.equal(low.length, 1, 'only the glow at low motion');
  assert.notDeepEqual(low[0].c, C.white);
});

test('in the play lane: a hit fires a shot you can see, the video screen jolts and comes back, nothing at low motion', async () => {
  for (const level of ['full', 'low']) {
    const s = stage('', { presenting: true });
    s.boot.motion.level = level;
    const pic = new THREE.Mesh(); pic.name = 'cut-heart'; s.field.add(pic);
    const h = await mountIt(s);
    let fired = 0, top = 0, topField = 0;
    await frames(s, h, 4, () => {
      const c = h.api.targets().cards[0] || h.api.targets().bubbles[0];
      if (c && !fired) { h.api.fireAt(c, 'right', HAND); fired = 1; }
      top = Math.max(top, pic.position.length());
      topField = Math.max(topField, s.field.position.length());
    });
    const st = h.api.stats();
    assert.ok(st.shotFx.fired >= 1 && st.shots >= 1, JSON.stringify(st.shotFx));
    if (level === 'full') {
      assert.ok(topField > 0.0015 && topField <= SHAKE.maxM + 1e-9, 'the field jolts millimetres: ' + topField);
      assert.ok(top > topField * 2, 'the screen moves more than the field: ' + top);
      assert.ok(s.xr.haptics.includes('right'));
    } else {
      assert.equal(top, 0, 'no screen push at low motion'); assert.equal(topField, 0);
    }
    assert.equal(pic.position.length(), 0, 'the screen is back at the origin');
    h.dispose();
  }
});

test('the run ends: nothing of Play is left to draw over the results card, and the effect in flight is hushed', async () => {
  const s = stage('', { presenting: true });
  const pic = new THREE.Mesh(); pic.name = 'cut-heart'; s.field.add(pic);
  const h = await mountIt(s);
  let shotAt = -1;
  await frames(s, h, 4, () => {
    const T = h.api.targets(), c = T.bubbles[0] || T.cards[0];
    if (c && shotAt < 0) { h.api.fireAt(c, 'right', HAND); shotAt = s.cut.time(); }
  });
  // a second shot, and the run ends in the frame right after it lands, mid jolt, sparks and points in the air
  const T = h.api.targets(), c = T.bubbles[0] || T.cards[0];
  assert.ok(c, 'a target to shoot');
  h.api.fireAt(c, 'right', HAND);
  // pass 16: the hit plays when its shot lands (FEEL.headMaxS at most)
  for (let i = 0; i < 40; i++) { s.cut.tick(1 / 60); h.frame(1 / 60); if (h.api.stats().flights === 0) break; }
  s.cut.tick(1 / 60); h.frame(1 / 60);
  const mid = h.api.stats();
  assert.ok(mid.sparks > 0 && mid.floats > 0 && mid.shotFx.live > 0, 'juice in the air: ' + mid.sparks + ' sparks');
  s.cut.setPhase('done');
  s.cut.tick(1 / 60); h.frame(1 / 60);
  const end = h.api.stats();
  assert.equal(end.sparks, 0, 'no sprite drawn');
  assert.equal(end.floats, 0, 'no points text');
  assert.equal(end.shotFx.live, 0, 'no shot');
  assert.ok(end.payload.hushed >= 1, 'the bubble effect hushed');
  assert.equal(end.liveBubbles + end.liveCards, 0);
  assert.equal(s.field.position.length(), 0, 'the field at rest');
  assert.equal(pic.position.length(), 0, 'the screen at rest');
  assert.equal(end.runEnds, 1);
  h.dispose();
});
