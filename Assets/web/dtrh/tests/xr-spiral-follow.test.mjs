import test from 'node:test';
import assert from 'node:assert/strict';

/* The spirals' gaze follow (VR wave 10, lane Y; the owner: "the spirals should follow the pov, atm they stay stuck"):
 * engine/xr/fx/spiral.js dampStep (a critically damped ease) and createGazeAnchor (yaw and pitch after the head, no
 * roll). Pure maths over a fake Group; nothing here can say how it feels inside a headset. */

const { dampStep, createGazeAnchor, GAZE_FOLLOW } = await import('../engine/xr/fx/spiral.js');

class V3 { constructor() { this.x = 0; this.y = 0; this.z = 0; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
const THREE = { Group: class { constructor() { this.position = new V3(); this.rotation = new Euler(); this.children = []; this.name = ''; } } };

function quatYXZ(pitchDeg, yawDeg, rollDeg = 0) {
  const h = Math.PI / 360;
  const c1 = Math.cos(pitchDeg * h), c2 = Math.cos(yawDeg * h), c3 = Math.cos(rollDeg * h);
  const s1 = Math.sin(pitchDeg * h), s2 = Math.sin(yawDeg * h), s3 = Math.sin(rollDeg * h);
  return { x: s1 * c2 * c3 + c1 * s2 * s3, y: c1 * s2 * c3 - s1 * c2 * s3, z: c1 * c2 * s3 - s1 * s2 * c3, w: c1 * c2 * c3 + s1 * s2 * s3 };
}
const deg = (r) => (r * 180) / Math.PI;
const head = (pitch, yaw, roll = 0) => ({ quaternion: quatYXZ(pitch, yaw, roll), position: new V3() });

test('the ease is critically damped at about a third of a second: no overshoot, never a hard lock, under the comfort floor never done', () => {
  assert.equal(GAZE_FOLLOW.smoothSec, 0.33);
  for (const hz of [72, 90, 30]) {
    const s = { v: 0, vel: 0 };
    const dt = 1 / hz;
    let t = 0, peak = 0, at300 = null, at330 = null, at500 = null, at780 = null;
    while (t < 3) {
      dampStep(s, 1, GAZE_FOLLOW.smoothSec, dt);
      t += dt;
      peak = Math.max(peak, s.v);
      if (at300 === null && t >= 0.3) at300 = s.v;
      if (at330 === null && t >= 0.33) at330 = s.v;
      if (at500 === null && t >= 0.5) at500 = s.v;
      if (at780 === null && t >= 0.78) at780 = s.v;
    }
    assert.ok(peak <= 1 + 1e-9, `${hz} Hz: no overshoot (${peak})`);
    assert.ok(at300 < 0.7, `${hz} Hz: not done within the 300 ms comfort floor (${at300.toFixed(2)})`);
    assert.ok(at330 > 0.5 && at330 < 0.7, `${hz} Hz: about 59 % after a third of a second (${at330.toFixed(2)})`);
    assert.ok(at500 > 0.74 && at500 < 0.86, `${hz} Hz: about 80 % after half a second (${at500.toFixed(2)})`);
    assert.ok(at780 > 0.92, `${hz} Hz: about 95 % after 0.78 s (${at780.toFixed(2)})`);
    assert.ok(Math.abs(s.v - 1) < 1e-3, `${hz} Hz: settles`);
  }
});

test('the anchor sits on the gaze at once when asked, eases after it otherwise, and never rolls', () => {
  const a = createGazeAnchor({ THREE });
  a.follow(head(0, 30, 25), 1 / 72);   // the first call always lands on the gaze
  assert.ok(Math.abs(deg(a.group.rotation.y) - 30) < 1e-6);
  assert.equal(a.group.rotation.z, 0, 'a rolled head gives no roll');
  assert.equal(a.group.rotation.order, 'YXZ');
  a.follow(head(-15, -20, -30), 1 / 72);
  assert.ok(deg(a.group.rotation.y) > 28, 'one frame later it has barely moved');
  a.follow(head(-15, -20, -30), 1 / 72, true);
  assert.ok(Math.abs(deg(a.group.rotation.y) + 20) < 1e-6 && Math.abs(deg(a.group.rotation.x) + 15) < 1e-6, 'snap: on the gaze at once');
  assert.equal(a.group.rotation.z, 0);
});

test('a turn across the back goes the short way round, and pitch stays off the poles', () => {
  const a = createGazeAnchor({ THREE });
  a.follow(head(0, 170), 1 / 72, true);
  let least = 180;
  for (let i = 0; i < 200; i++) {
    a.follow(head(0, -170), 1 / 72);
    least = Math.min(least, Math.abs(deg(a.group.rotation.y)));
  }
  assert.ok(least > 165, `never through dead ahead (closest ${least.toFixed(1)})`);
  assert.ok(Math.abs(Math.abs(deg(a.group.rotation.y)) - 170) < 0.2, 'lands on -170');
  a.follow(head(88, 0), 1 / 72, true);
  assert.ok(deg(a.group.rotation.x) <= GAZE_FOLLOW.maxPitchDeg + 1e-9, 'looking straight up holds at the pitch limit');
  a.follow(null, 1 / 72);   // no head: nothing moves, nothing throws
});
