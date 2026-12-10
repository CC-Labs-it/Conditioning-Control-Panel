// Lane T: the turn's pure maths (dome/core/turn.js): the dead zone, the rate curves, the easing, the flick filter
// and the world group's rotation about its own pole inside the tilt.
import test from 'node:test';
import assert from 'node:assert/strict';
import { ROOM } from '../core/state.js';
import { worldPlacement } from '../core/dip.js';
import {
  DEG, GAZE, STICK, TURN_CHOICES, TURN_DEFAULT, bodyGaze, pitchWeight, gazeRate, stickRate, flickPasses,
  worldEuler, createTurn, wrapAngle,
} from '../core/turn.js';

// the head's forward in the rig for a yaw (+ left) and a pitch (+ up), three.js -Z forward
const fwdOf = (yawDeg, pitchDeg = 0) => {
  const y = yawDeg * DEG, p = pitchDeg * DEG;
  return { x: -Math.sin(y) * Math.cos(p), y: Math.sin(p), z: -Math.cos(y) * Math.cos(p) };
};
const near = (a, b, eps, msg) => assert.ok(Math.abs(a - b) <= eps, `${msg || ''} ${a} vs ${b}`);

test('the option is off, slow, faster with slow the default, and the caps stay slow', () => {
  assert.deepEqual([...TURN_CHOICES], ['off', 'slow', 'faster']);
  assert.equal(TURN_DEFAULT, 'slow');
  assert.ok(GAZE.capDeg.slow >= 20 && GAZE.capDeg.faster <= 30 && GAZE.capDeg.off === 0);
  assert.ok(GAZE.deadDeg >= 20 && GAZE.deadDeg <= 30);
});

test('the body reads the head yaw, positive to the left, and level as the cosine of the pitch', () => {
  const g = bodyGaze(...Object.values(fwdOf(40, 0)));
  near(g.yaw / DEG, 40, 1e-9, 'yaw');
  near(g.level, 1, 1e-9, 'level');
  const r = bodyGaze(...Object.values(fwdOf(-70, 30)));
  near(r.yaw / DEG, -70, 1e-9, 'right is negative');
  near(r.level, Math.cos(30 * DEG), 1e-9, 'level');
});

test('lying down under the tilt, looking up reads as looking ahead and looking up and right as right', () => {
  const tilt = 70 * DEG;
  const up = bodyGaze(0, 1, 0, tilt);
  near(up.yaw, 0, 1e-9, 'straight up is straight ahead of the tipped body');
  near(up.level, Math.cos(20 * DEG), 1e-9, 'twenty degrees over the tipped horizon');
  // the head turned right while lying: its forward leans toward +x
  const f = { x: Math.sin(40 * DEG), y: Math.cos(40 * DEG), z: 0 };
  assert.ok(bodyGaze(f.x, f.y, f.z, tilt).yaw < -30 * DEG);
});

test('nothing turns inside the dead zone, the rate rises smoothly past it and caps slow', () => {
  for (const d of [0, 10, 20, 24.9, -24.9]) assert.equal(gazeRate(d * DEG, 1, 'slow'), 0, `at ${d}`);
  const just = gazeRate(26 * DEG, 1, 'slow') / DEG;
  assert.ok(just > 0 && just < 0.2, `just past the edge it barely moves: ${just}`);
  let last = 0;
  for (let d = 25; d <= 90; d += 1) {
    const r = gazeRate(d * DEG, 1, 'slow') / DEG;
    assert.ok(r >= last - 1e-12, 'faster the further he looks');
    assert.ok(r <= GAZE.capDeg.slow + 1e-9, 'capped');
    last = r;
  }
  near(gazeRate(80 * DEG, 1, 'slow') / DEG, GAZE.capDeg.slow, 1e-9);
  near(gazeRate(80 * DEG, 1, 'faster') / DEG, GAZE.capDeg.faster, 1e-9);
  assert.equal(gazeRate(80 * DEG, 1, 'off'), 0);
  assert.ok(gazeRate(-60 * DEG, 1) < 0 && gazeRate(60 * DEG, 1) > 0, 'the view follows the head');
});

test('pitch never turns anything: the rate fades out toward the pole', () => {
  assert.equal(pitchWeight(1), 1);
  assert.equal(pitchWeight(Math.cos(GAZE.pitchFullDeg * DEG)), 1);
  near(pitchWeight(Math.cos(GAZE.pitchZeroDeg * DEG)), 0, 1e-9);
  assert.equal(pitchWeight(0), 0);
  // straight up with any yaw reading wants nothing, and pitch alone (yaw 0) never does
  const g = bodyGaze(...Object.values(fwdOf(60, 85)));
  assert.equal(gazeRate(g.yaw, g.level), 0);
  for (const p of [-60, -20, 20, 60]) { const h = bodyGaze(...Object.values(fwdOf(0, p))); assert.equal(gazeRate(h.yaw, h.level), 0); }
});

test('the left stick turns at a rate that follows the push, and an up or down push never turns', () => {
  assert.equal(stickRate(0.15, 0), 0, 'inside the slack');
  assert.ok(stickRate(1, 0) < 0, 'pushed right turns the view right');
  assert.ok(stickRate(-1, 0) > 0, 'pushed left turns it left');
  near(Math.abs(stickRate(1, 0)) / DEG, STICK.capDeg, 1e-9, 'a full push is the cap');
  assert.ok(Math.abs(stickRate(0.5, 0)) < Math.abs(stickRate(0.8, 0)), 'a firmer push turns faster');
  assert.equal(stickRate(0.4, -0.9), 0, 'a page push with a little sideways in it');
  assert.equal(stickRate(0.7, 0.7), 0, 'a true diagonal');
  assert.ok(Math.abs(stickRate(0.9, 0.3)) > 0, 'mostly sideways still turns');
});

test('the left stick left and right never reach the swap unless the left hand holds the menu', () => {
  assert.equal(flickPasses({ hand: 'left', dir: 'left' }, null), false);
  assert.equal(flickPasses({ hand: 'left', dir: 'right' }, 'right'), false);
  assert.equal(flickPasses({ hand: 'left', dir: 'right' }, 'left'), true, 'the menu hand drives the menu');
  assert.equal(flickPasses({ hand: 'left', dir: 'up' }, null), true, 'up and down still turn the page');
  assert.equal(flickPasses({ hand: 'left', dir: 'down' }, null), true);
  for (const dir of ['left', 'right', 'up', 'down']) assert.equal(flickPasses({ hand: 'right', dir }, null), true, 'the right stick keeps all it had');
  assert.equal(flickPasses(null, null), false);
});

test('the gaze turn eases in and out with no jolt and stops once the head comes back inside the dead zone', () => {
  const t = createTurn();
  const dt = 1 / 90;
  const away = fwdOf(-70), ahead = fwdOf(0);
  let prev = 0, maxJump = 0, maxAcc = 0, prevRate = 0;
  for (let i = 0; i < 90 * 6; i++) {
    t.step(dt, { fwd: away, gazeOk: true, stickOk: false, mode: 'slow' });
    maxJump = Math.max(maxJump, Math.abs(t.rate - prevRate));
    maxAcc = Math.max(maxAcc, Math.abs(t.rate - prevRate) / dt);
    prevRate = t.rate;
    prev = t.yaw;
  }
  near(t.rate / DEG, -GAZE.capDeg.slow, 0.2, 'reaches its cap after a few seconds');
  assert.ok(maxAcc / DEG < 60, `eased in: the steepest change of rate is ${(maxAcc / DEG).toFixed(1)} deg/s each second`);
  assert.ok(prev < -80 * DEG, `six seconds looking right turned the view right: ${(prev / DEG).toFixed(1)}`);
  // the head comes back: the rate eases down and stops within about two seconds
  let steps = 0;
  prevRate = t.rate;
  maxAcc = 0;
  while (t.rate !== 0 && steps < 90 * 4) {
    t.step(dt, { fwd: ahead, gazeOk: true, stickOk: false, mode: 'slow' });
    maxAcc = Math.max(maxAcc, Math.abs(t.rate - prevRate) / dt);
    prevRate = t.rate;
    steps++;
  }
  assert.equal(t.rate, 0, 'stopped');
  assert.ok(steps / 90 < 3, `stopped in ${(steps / 90).toFixed(2)} s`);
  assert.ok(maxAcc / DEG < 60, 'eased out');
  const held = t.yaw;
  for (let i = 0; i < 90; i++) t.step(dt, { fwd: fwdOf(20), gazeOk: true, stickOk: false });
  assert.equal(t.yaw, held, 'inside the dead zone nothing moves');
});

test('a pinned tile, the open menu or the off option hold the gaze turn and the rate eases down, never a jolt', () => {
  const t = createTurn();
  for (let i = 0; i < 300; i++) t.step(1 / 90, { fwd: fwdOf(70), gazeOk: true });
  assert.ok(t.rate > 0);
  const r0 = t.rate;
  t.step(1 / 90, { fwd: fwdOf(70), gazeOk: false });
  assert.ok(t.rate > 0.9 * r0, 'one frame after the hold it is still nearly at speed');
  for (let i = 0; i < 300; i++) t.step(1 / 90, { fwd: fwdOf(70), gazeOk: false });
  assert.equal(t.rate, 0);
  const m = createTurn();
  for (let i = 0; i < 300; i++) m.step(1 / 90, { fwd: fwdOf(70), gazeOk: true, mode: 'off' });
  assert.equal(m.yaw, 0, 'the off option never turns');
});

test('a held stick takes over from the gaze and turns about 90 degrees in a few seconds at full push', () => {
  const t = createTurn();
  let s = 0;
  while (t.yaw > -Math.PI / 2 + 1e-3 && s < 90 * 10) { t.step(1 / 90, { fwd: fwdOf(70), gazeOk: true, stick: { x: 1, y: 0 }, stickOk: true }); s++; }
  assert.equal(t.state.by, 'stick');
  const secs = s / 90;
  assert.ok(secs > 2 && secs < 3.5, `90 degrees in ${secs.toFixed(2)} s`);
  // the stick let go with the head ahead: it eases down quickly
  let n = 0;
  while (t.rate !== 0 && n < 90 * 3) { t.step(1 / 90, { fwd: fwdOf(0), gazeOk: true, stick: { x: 0, y: 0 }, stickOk: true }); n++; }
  assert.ok(n / 90 < 1.5, `the stick turn stops in ${(n / 90).toFixed(2)} s`);
});

test('the yaw wraps and a reset faces ahead again', () => {
  near(wrapAngle(3 * Math.PI / 2), -Math.PI / 2, 1e-12);
  const t = createTurn();
  for (let i = 0; i < 90 * 20; i++) t.step(1 / 90, { stick: { x: -1, y: 0 }, stickOk: true });
  assert.ok(t.yaw <= Math.PI && t.yaw > -Math.PI);
  t.reset();
  assert.equal(t.yaw, 0); assert.equal(t.rate, 0);
});

// ---- the world group: Rx(tilt) * Ry(-yaw), position from the tilt alone ----
const rotX = (a, v) => [v[0], v[1] * Math.cos(a) - v[2] * Math.sin(a), v[1] * Math.sin(a) + v[2] * Math.cos(a)];
const rotY = (a, v) => [v[0] * Math.cos(a) + v[2] * Math.sin(a), v[1], -v[0] * Math.sin(a) + v[2] * Math.cos(a)];
const worldOf = (tilt, yaw, v) => { const e = worldEuler(tilt, yaw); const p = worldPlacement(tilt); const r = rotX(e.x, rotY(e.y, v)); return [r[0], r[1] + p.y, r[2] + p.z]; };

test('the head stays at the dome centre for any tilt and turn', () => {
  for (const tilt of [0, 14 * DEG, 42 * DEG, 70 * DEG]) {
    for (const yaw of [0, 0.7, -Math.PI / 2, 2.5]) {
      const c = worldOf(tilt, yaw, [0, ROOM.centreY, 0]);
      for (const k of c) near(k, 0, 1e-9, `centre at tilt ${tilt} yaw ${yaw}`);
    }
  }
});

test('a turn of -90 degrees brings what was on the right in front, and the tilt still tips the front up', () => {
  // a point on the dome's right at eye height (world group: +x)
  const right = worldOf(0, -Math.PI / 2, [5, ROOM.centreY, 0]);
  near(right[0], 0, 1e-9); near(right[2], -5, 1e-9, 'now straight ahead');
  // after the turn, the tilt tips whatever is ahead up over the head, about the body's left-right axis: no roll
  const tilt = 70 * DEG;
  const ahead = worldOf(tilt, -Math.PI / 2, [5, ROOM.centreY, 0]);
  near(ahead[0], 0, 1e-9, 'no sideways lean');
  near(Math.atan2(ahead[1], -ahead[2]) / DEG, 70, 1e-9, 'tipped up by the tilt');
  // the dome's pole stays in the body's own sagittal plane for any turn
  for (const yaw of [0, 1, -2]) {
    const pole = worldOf(tilt, yaw, [0, ROOM.centreY + 1, 0]);
    near(pole[0], 0, 1e-9, 'the pole never leans sideways');
  }
});
