// Pass 33 (lane ARC), change 3 "Light where it lands": a small soft glow on the target the arc pops, and a few
// sparks that fall from the strike point. The glow is at most 6 degrees across, light only, never a flash (up over
// 0.3 s or more, down over 0.3 s or more); at low motion it is softer and slower and there are no sparks.
import test from 'node:test';
import assert from 'node:assert/strict';
import { BUFF, CHAIN, chainBloom, chainLife, chainHead } from '../play/buff.js';
import { createArcs, ARC_KIND, ARC_SHADERS } from '../play/buffFx.js';

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const eye = { x: 0, y: 1.5, z: 0 };
const from = { x: -0.4, y: 1.4, z: -3 }, to = { x: 0.4, y: 1.7, z: -3.1 };

test('p33 arc: the landing glow rises as the arc runs in, is fullest as it lands, and fades over 300 ms or more', () => {
  assert.equal(chainBloom(0), 0);
  assert.ok(BUFF.chainRunS >= 0.3 && BUFF.chainRunS === CHAIN.hopS, 'its rise is the arc\'s run, 0.3 s or more, and ends on the pop');
  let prev = 0;
  for (let a = 0; a <= BUFF.chainRunS + 1e-9; a += 1 / 90) { const g = chainBloom(a); assert.ok(g >= prev - 1e-9, 'rising'); assert.ok(g - prev < 0.06 * BUFF.chainBloomA / 0.5, 'never a jump in a frame'); prev = g; }
  assert.ok(chainBloom(BUFF.chainRunS / 2) <= BUFF.chainBloomA * 0.5 + 1e-9, 'half way up at half the run');
  assert.ok(Math.abs(chainBloom(BUFF.chainRunS) - BUFF.chainBloomA) < 1e-9, 'fullest as the arc lands');
  assert.equal(chainHead(BUFF.chainRunS), 1);
  assert.ok(BUFF.chainBloomA <= 0.5, 'never whitens: at most half light at its very middle');
  assert.ok(BUFF.chainBloomOutS >= 0.3 && BUFF.chainBloomLowOutS > BUFF.chainBloomOutS);
  const end = BUFF.chainRunS + BUFF.chainBloomHoldS + BUFF.chainBloomOutS;
  assert.ok(chainBloom(end - 0.01) > 0 && chainBloom(end) === 0, 'gone ' + BUFF.chainBloomOutS + ' s after its hold');
  assert.ok(end < chainLife(), 'gone before the arc\'s record is');
  for (let a = BUFF.chainRunS; a < end; a += 1 / 90) assert.ok(Math.abs(chainBloom(a + 1 / 90) - chainBloom(a)) < 0.03, 'no jump on the way down');
  // low motion: softer and slower
  assert.ok(Math.abs(chainBloom(BUFF.chainRunS, true) - BUFF.chainBloomA * BUFF.chainBloomLowK) < 1e-9 && BUFF.chainBloomLowK < 1);
  const endLow = BUFF.chainRunS + BUFF.chainBloomHoldS + BUFF.chainBloomLowOutS;
  assert.ok(chainBloom(end, true) > 0 && chainBloom(endLow, true) === 0 && endLow < chainLife(true));
});

test('p33 arc: the glow is a small patch on the popped target, square to the eye, 6 degrees across at most, in the arcs\' own mesh', () => {
  assert.ok(BUFF.chainBloomDeg <= 6);
  const arcs = createArcs({ THREE });
  const k = arcs.fire(from, to, 5);
  arcs.step(BUFF.chainRunS, eye);
  const g = arcs.mesh.geometry, P = g.getAttribute('position').array, A = g.getAttribute('aA').array, K = g.getAttribute('aK').array, N = g.getAttribute('aN').array, X = g.getAttribute('aX').array;
  const q = arcs.layout.bloomAt, pt = (v) => ({ x: P[v * 3], y: P[v * 3 + 1], z: P[v * 3 + 2] });
  const c = [pt(q), pt(q + 1), pt(q + 2), pt(q + 3)];
  const mid = { x: (c[0].x + c[3].x) / 2, y: (c[0].y + c[3].y) / 2, z: (c[0].z + c[3].z) / 2 };
  assert.ok(Math.hypot(mid.x - to.x, mid.y - to.y, mid.z - to.z) < 1e-5, 'on the target the arc pops');
  const dist = Math.hypot(to.x - eye.x, to.y - eye.y, to.z - eye.z);
  const across = Math.hypot(c[1].x - c[0].x, c[1].y - c[0].y, c[1].z - c[0].z), up = Math.hypot(c[2].x - c[0].x, c[2].y - c[0].y, c[2].z - c[0].z);
  const deg = (w) => 2 * Math.atan(w / 2 / dist) * 180 / Math.PI;
  assert.ok(Math.abs(deg(across) - BUFF.chainBloomDeg) < 0.01 && Math.abs(deg(up) - BUFF.chainBloomDeg) < 0.01, deg(across) + ' by ' + deg(up) + ' degrees');
  assert.ok(deg(across) <= 6 && deg(up) <= 6);
  // square to the eye: both edges are square to the way from the eye to the target
  const t = { x: to.x - eye.x, y: to.y - eye.y, z: to.z - eye.z };
  const dot = (a, b) => a.x * b.x + a.y * b.y + a.z * b.z, sub = (a, b) => ({ x: a.x - b.x, y: a.y - b.y, z: a.z - b.z });
  assert.ok(Math.abs(dot(sub(c[1], c[0]), t)) < 1e-5 && Math.abs(dot(sub(c[2], c[0]), t)) < 1e-5 && Math.abs(dot(sub(c[1], c[0]), sub(c[2], c[0]))) < 1e-6);
  for (let i = 0; i < 4; i++) { assert.equal(K[q + i], ARC_KIND.bloom); assert.ok(Math.abs(A[q + i] - BUFF.chainBloomA) < 1e-6); assert.equal(Math.abs(X[q + i]), 1); assert.equal(Math.abs(N[q + i]), 1); }
  assert.deepEqual([X[q], N[q], X[q + 3], N[q + 3]], [-1, -1, 1, 1], 'its corners run -1..1 across and up, for the round fall-off');
  assert.ok(ARC_SHADERS.frag.includes('max(0.0, 1.0 - r2)'), 'nothing at its rim: a soft round patch, not a square');
  // it follows the target while the target flies
  arcs.aim(k, 0.5, 1.8, -3.2);
  arcs.step(0.01, eye);
  assert.ok(Math.abs((P[q * 3] + P[(q + 3) * 3]) / 2 - 0.5) < 1e-5 && Math.abs((P[q * 3 + 1] + P[(q + 3) * 3 + 1]) / 2 - 1.8) < 1e-5);
  assert.equal(arcs.mesh.geometry.drawRange.count, arcs.layout.iper, 'the same one draw as the arc');
  // at low motion: softer
  arcs.clear();
  arcs.fire(from, to, 5, true);
  arcs.step(BUFF.chainRunS, eye);
  assert.ok(Math.abs(A[q] - BUFF.chainBloomA * BUFF.chainBloomLowK) < 1e-6);
});

test('p33 arc: the arc says once when it lands (the play lane\'s sparks), and never at low motion', () => {
  const calls = [];
  const arcs = createArcs({ onLand: (p, seed) => calls.push({ x: p.x, y: p.y, z: p.z, seed }) });
  arcs.fire(from, to, 41);
  for (let i = 0; i < 20; i++) arcs.step(1 / 72, eye);
  assert.equal(calls.length, 0, 'not before it arrives (' + (20 / 72).toFixed(2) + ' s)');
  for (let i = 0; i < 6; i++) arcs.step(1 / 72, eye);
  assert.deepEqual(calls, [{ x: to.x, y: to.y, z: to.z, seed: 41 }], 'once, at the strike point, as the target pops');
  for (let i = 0; i < 90; i++) arcs.step(1 / 72, eye);
  assert.equal(calls.length, 1); assert.equal(arcs.stats().landed, 1);
  arcs.fire(from, to, 42, true);
  for (let i = 0; i < 120; i++) arcs.step(1 / 72, eye);
  assert.equal(calls.length, 1, 'low motion: no sparks');
  assert.equal(arcs.stats().landed, 2);
  // a shaped (ready) arc is not a chain's: it lands nothing
  arcs.fire(from, to, 43, false, { inS: 0.2, lifeS: 0.9 });
  for (let i = 0; i < 80; i++) arcs.step(1 / 72, eye);
  assert.equal(calls.length, 1); assert.equal(arcs.stats().landed, 2);
  assert.equal(BUFF.chainSparks, 4, 'a few');
});
