// Pass 22, lane BLADE: a laser cut parts a card in two along its stroke (targetShatter.js slicePlan), and the beam's
// own maths (laser.js: the restored blade touch, the stroke, the swing ladder).
import test from 'node:test';
import assert from 'node:assert/strict';
import { slicePlan, shardPlan, makePiece, inPiece, seeded, ASPECT } from '../play/targetShatter.js';
import { bladeTouch, cutLine, strokeOf, clipToBox, planeShare, beamPad, createSweep, BLADE } from '../play/laser.js';

const pool = () => { const a = []; for (let i = 0; i < 32; i++) a.push(makePiece()); return a; };

test('slicePlan: two half-turn pieces, each holding one side of the stroke, thrown apart across it', () => {
  for (const ang of [0, 0.6, Math.PI / 2, 2.4, -1]) {
    const out = pool();
    const n = slicePlan(0.1, -0.2, ang, seeded(3), 1, out);
    assert.equal(n, 2, 'two halves at ' + ang);
    for (const p of out.slice(0, 2)) { assert.ok(Math.abs(p.w - Math.PI) < 1e-9); assert.equal(p.r0, 0); assert.ok(p.r1 > 10); }
    // every point of the face lies in exactly one half
    let a = 0, b = 0;
    for (let y = -0.95; y <= 0.95; y += 0.1) for (let x = -0.95; x <= 0.95; x += 0.1) {
      const ia = inPiece(x, y, 0.1, -0.2, out[0]), ib = inPiece(x, y, 0.1, -0.2, out[1]);
      assert.notEqual(ia, ib, 'one half only at ' + x.toFixed(2) + ',' + y.toFixed(2));
      if (ia) a++; else b++;
    }
    assert.ok(a > 20 && b > 20, 'both halves hold a real share');
    // thrown apart: opposite directions, each square to the stroke (in the face's true proportion)
    const d = out[0].dx * out[1].dx + out[0].dy * out[1].dy;
    assert.ok(d < -0.99);
    const lx = Math.cos(ang), ly = Math.sin(ang);
    assert.ok(Math.abs(out[0].dx * lx + out[0].dy * ly) < 1e-9);
    // the boxes cover their halves
    for (const p of out.slice(0, 2)) assert.ok(p.bx0 < p.bx1 && p.by0 < p.by1);
  }
});

test('slicePlan leaves shardPlan as it was (the boxes code is shared)', () => {
  const a = pool(), b = pool();
  const n1 = shardPlan(0.2, 0.3, 6, seeded(11), 1, a);
  const n2 = shardPlan(0.2, 0.3, 6, seeded(11), 1, b);
  assert.equal(n1, n2);
  assert.ok(n1 >= 6);
  for (let i = 0; i < n1; i++) assert.deepEqual({ ...a[i] }, { ...b[i] });
  void ASPECT;
});

const card = (z = -2) => ({ c: { x: 0, y: 0, z }, r: { x: 1, y: 0, z: 0 }, u: { x: 0, y: 1, z: 0 }, n: { x: 0, y: 0, z: 1 }, hw: 0.15, hh: 0.2 });
test('the restored blade touch: a swept beam cuts a card it jumps over in one frame, with a sideways stroke', () => {
  const C = card();
  const b = { x: 0, y: 0, z: -0.3 };
  const t0 = { x: -2, y: 0.05, z: -6 }, t1 = { x: 2, y: 0.05, z: -6 };
  const hit = bladeTouch(C, b, t0, b, t1, 1 / 60, null, BLADE.reachM, true, 0);
  assert.ok(hit, 'a swing past the card in one frame still cuts it');
  assert.ok(Math.abs(hit.lx) > 0.9, 'the stroke runs sideways');
  const line = cutLine(hit, C.hw, C.hh);
  assert.equal(line.length, 3);
  const s = strokeOf(hit, C);
  assert.ok(Math.abs(s.a.z - C.c.z) < 1e-9 && Math.abs(s.b.z - C.c.z) < 1e-9, 'the stroke lies on the face');
  assert.ok(Math.abs(s.b.x - s.a.x) > 0.2);
  assert.equal(bladeTouch(C, b, { x: 2, y: 3, z: -6 }, b, { x: 3, y: 3, z: -6 }, 1 / 60), null, 'a swing far above misses');
  assert.deepEqual(clipToBox(-2, 0, 2, 0, 1, 1), [0.25, 0.75]);
  assert.equal(planeShare({ x: 0, y: 0, z: 0 }, { x: 0, y: 0, z: -4 }, C.c, C.n), 0.5);
  assert.ok(beamPad(4) > beamPad(1));
});

test('the swing ladder resets after half a beat without a cut', () => {
  const sw = createSweep();
  assert.equal(sw.cut(1.0, 0.5), 1);
  assert.equal(sw.cut(1.1, 0.5), 1.5);
  assert.equal(sw.cut(1.3, 0.5), 2);
  assert.equal(sw.cut(1.8, 0.5), 1, 'more than half a beat later: a new swing');
  for (let i = 0; i < 12; i++) sw.cut(2 + i * 0.01, 0.5);
  assert.equal(sw.cut(2.2, 0.5), 4.5, 'the ladder stops at x4.5');
});
