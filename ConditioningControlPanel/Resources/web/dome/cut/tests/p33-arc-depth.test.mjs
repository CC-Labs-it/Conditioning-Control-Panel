// Pass 33 (lane ARC), change 1 "Off the wall": the chain arc's path has real depth. It bows toward the eye between
// its two ends and its kinks sit nearer and farther than the bow, turn about; its ends still meet the two targets.
import test from 'node:test';
import assert from 'node:assert/strict';
import { BUFF, chainPath, chainPathNew } from '../play/buff.js';
import { createArcs } from '../play/buffFx.js';

const eye = { x: 0, y: 1.5, z: 0 };
const from = { x: -0.4, y: 1.4, z: -3 }, to = { x: 0.4, y: 1.7, z: -3.1 };
const toEye = (p) => Math.hypot(p.x - eye.x, p.y - eye.y, p.z - eye.z);

test('p33 arc: the two ends meet the two targets, whatever the seed or the twitch', () => {
  const path = chainPathNew();
  for (const [seed, tw] of [[5, 0], [7919, 1], [-3, 2]]) {
    chainPath(from, to, eye, seed, tw, path);
    const n = path.segs;
    assert.ok(Math.abs(path.x[0] - from.x) < 1e-6 && Math.abs(path.y[0] - from.y) < 1e-6 && Math.abs(path.z[0] - from.z) < 1e-6, 'the root is on the shot target');
    assert.ok(Math.abs(path.x[n] - to.x) < 1e-6 && Math.abs(path.y[n] - to.y) < 1e-6 && Math.abs(path.z[n] - to.z) < 1e-6, 'the tip is on the popped target');
    assert.equal(path.deep[0], 0); assert.equal(path.deep[n], 0); assert.equal(path.side[0], 0); assert.equal(path.side[n], 0);
  }
});

test('p33 arc: the arc bows toward the eye: its middle is nearer than the straight line by the bow', () => {
  const path = chainPathNew();
  chainPath(from, to, eye, 5, 0, path);
  const len = Math.hypot(to.x - from.x, to.y - from.y, to.z - from.z);
  assert.ok(Math.abs(path.len - len) < 1e-6);
  assert.ok(Math.abs(path.bow - BUFF.chainBowK * len) < 1e-6, 'the bow is a share of the length: ' + path.bow);
  assert.ok(path.bow >= 0.2, 'a bow the two eyes can tell: ' + (path.bow * 100).toFixed(1) + ' cm on a ' + (len * 100).toFixed(0) + ' cm arc');
  // v points from the line toward the eye
  const mid = { x: (from.x + to.x) / 2, y: (from.y + to.y) / 2, z: (from.z + to.z) / 2 };
  const step = { x: mid.x + path.vx * 0.1, y: mid.y + path.vy * 0.1, z: mid.z + path.vz * 0.1 };
  assert.ok(toEye(step) < toEye(mid) - 0.09, 'v is toward the eye');
  // every inner point sits on the eye's side of the straight line, the middle by about the bow
  const n = path.segs;
  for (let i = 1; i < n; i++) assert.ok(path.deep[i] > 0, 'point ' + i + ' is in front of the line: ' + path.deep[i]);
  const m = n / 2, line = { x: from.x + (to.x - from.x) / 2, y: from.y + (to.y - from.y) / 2, z: from.z + (to.z - from.z) / 2 };
  const p = { x: path.x[m], y: path.y[m], z: path.z[m] };
  assert.ok(toEye(line) - toEye(p) > path.bow * 0.6, 'the middle hangs nearer the eye: ' + (toEye(line) - toEye(p)));
});

test('p33 arc: the kinks sit at different depths, nearer and farther turn about', () => {
  const path = chainPathNew();
  chainPath(from, to, eye, 5, 0, path);
  const n = path.segs, D = BUFF.chainDeepK * path.len;
  let near = 0, far = 0;
  for (let i = 1; i < n; i++) {
    const env = Math.sin(Math.PI * i / n), off = path.deep[i] - path.bow * env;
    assert.ok(Math.abs(off) >= 0.5 * D * env - 1e-6 && Math.abs(off) <= D * env + 1e-6, 'kink ' + i + ' sits ' + off + ' from the bow');
    assert.equal(off > 0, i % 2 === 1, 'kink ' + i + ' takes its turn');
    if (off > 0) near++; else far++;
  }
  assert.ok(near >= 5 && far >= 5, 'both ways');
  // the knots: none at the ends, a real one somewhere, never over 1
  assert.equal(path.knot[0], 0); assert.equal(path.knot[n], 0);
  let top = 0; for (let i = 1; i < n; i++) { assert.ok(path.knot[i] >= 0 && path.knot[i] <= 1); top = Math.max(top, path.knot[i]); }
  assert.ok(top > 0.6, 'a bright knot at the sharpest kink: ' + top);
});

test('p33 arc: the view across is the zigzag it was (the stray across the view is unchanged), and depth never reaches the player', () => {
  const path = chainPathNew();
  chainPath(from, to, eye, 5, 0, path);
  for (let i = 0; i <= path.segs; i++) assert.ok(Math.abs(path.side[i]) <= BUFF.chainJag * path.len + 1e-6, 'no wider a zigzag than before');
  // a long arc close to the eye: the bow is held to a share of the way to the eye
  const a = { x: -0.7, y: 1.5, z: -0.6 }, b = { x: 0.7, y: 1.5, z: -0.6 };
  chainPath(a, b, eye, 5, 0, path);
  assert.ok(path.bow <= BUFF.chainNearK * path.dist + 1e-6 && path.bow < BUFF.chainBowK * path.len, 'held: ' + path.bow);
  for (let i = 0; i <= path.segs; i++) assert.ok(toEye({ x: path.x[i], y: path.y[i], z: path.z[i] }) > 0.3, 'never at the face');
  // a line that points at the eye has no across or toward: it stays a line, with no NaN
  chainPath({ x: 0, y: 1.5, z: -2 }, { x: 0, y: 1.5, z: -3 }, eye, 5, 0, path);
  for (let i = 0; i <= path.segs; i++) assert.ok(Number.isFinite(path.x[i]) && Number.isFinite(path.y[i]) && Number.isFinite(path.z[i]));
});

test('p33 arc: the arcs carry the depth and report it in centimetres', () => {
  const arcs = createArcs({});
  arcs.fire(from, to, 5);
  arcs.step(0.2, eye);
  const d = arcs.stats().depth;
  assert.ok(d.bowCm > 20 && d.bowCm < 40, 'the bow: ' + d.bowCm + ' cm');
  assert.ok(d.kinkNearCm > 3 && d.kinkFarCm < -3, 'kinks ' + d.kinkNearCm + ' cm nearer and ' + d.kinkFarCm + ' cm farther than the bow');
  assert.ok(Math.abs(d.lenCm - 86) < 2 && d.eyeCm > 290);
});
