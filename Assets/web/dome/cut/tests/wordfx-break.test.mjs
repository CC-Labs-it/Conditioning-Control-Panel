// Lane WORDFX (round 2) and WORDSHOT (round 4): how a shot word shatters (words/fx/breakGeom.js), the glyph field
// (field.js) and the lift-off and turn (flight.js).
import test from 'node:test';
import assert from 'node:assert/strict';
import { PLAY } from '../core/contract.js';
import { BREAK, projectDir, hitLocal, shatterOf, shatterPieces, makePieceRec, pieceKeeps, burstOf, atmosphereOf, SHAPE } from '../words/fx/breakGeom.js';
import { signedField, fieldDist, inkPoints } from '../words/fx/field.js';
import { flightU, flightShape, liftOff, sideOfKey, meltOf, LIFT, CURVE } from '../words/fx/flight.js';
import { MATERIALS, lookOf } from '../words/fx/materials.js';
import { PATH, wordPose, makePose } from '../words/cursor.js';
import { seeded } from '../words/plan.js';

const P = (x, y, z) => ({ x, y, z });
// a word straight ahead where words hang, facing the eye
const pose = { pos: P(0, 0, -2.5), right: P(1, 0, 0), up: P(0, 1, 0), normal: P(0, 0, 1), hw: 0.4, hh: 0.07 };
const box = { hw: 0.4, hh: 0.07 };
const pieces = () => { const a = []; for (let i = 0; i < BREAK.maxPieces; i++) a.push(makePieceRec()); return a; };

test('the hit point is laid into the word\'s plane and held inside its letters', () => {
  const h = hitLocal(P(0.12, 0.03, -2.4), pose);
  assert.ok(Math.abs(h.x - 0.12) < 1e-9 && Math.abs(h.y - 0.03) < 1e-9);
  const far = hitLocal(P(3, 2, -2.5), pose);
  assert.ok(Math.abs(far.x) <= pose.hw * BREAK.contactFit + 1e-12 && Math.abs(far.y) <= pose.hh * BREAK.contactFit + 1e-12);
  const none = hitLocal(null, pose);
  assert.deepEqual([none.x, none.y], [0, 0]);
  const d = projectDir(P(0, 0, 1), pose);
  assert.deepEqual([d.x, d.y], [1, 0]);
});

test('wedges shatter from the hit point: every point of the word belongs to exactly one piece, and the pieces fly out from the hit', () => {
  const brks = ['shards', 'ring', 'sparks', 'drips', 'flicker', 'bubbles', 'plain'];
  for (const brk of brks) {
    for (const hit of [{ x: 0, y: 0 }, { x: 0.25, y: 0.04 }, { x: -0.3, y: -0.05 }]) {
      const out = pieces();
      const n = shatterPieces(brk, hit, box, false, 1, seeded(3), out);
      assert.equal(n, shatterOf(brk).pieces, brk);
      // a grid of points over the letters, each kept by one piece only (the hit point itself lies on every edge)
      for (let x = -0.39; x <= 0.39; x += 0.037) {
        for (let y = -0.069; y <= 0.069; y += 0.0113) {
          if (Math.hypot(x - hit.x, y - hit.y) < 1e-3) continue;
          let k = 0;
          for (let i = 0; i < n; i++) if (pieceKeeps(out[i], x, y)) k++;
          assert.equal(k, 1, brk + ' point ' + x.toFixed(3) + ',' + y.toFixed(3) + ' in ' + k + ' pieces');
        }
      }
      for (let i = 0; i < n; i++) {
        const p = out[i];
        // its middle lies in its own wedge, and it flies away from the hit and away from the eye
        assert.ok(pieceKeeps(p, p.cx + (p.cx - hit.x) * 1e-3, p.cy + (p.cy - hit.y) * 1e-3), brk + ' middle in its wedge');
        const ox = p.cx - hit.x, oy = p.cy - hit.y;
        if (Math.hypot(ox, oy) > 1e-4) assert.ok(p.vx * ox + p.vy * oy > 0, brk + ' flies outward');
        assert.ok(p.vz < 0, brk + ' flies away from the player');
        // it tumbles outward: the axis lies square to its way out
        assert.ok(Math.abs(p.ax * p.vx + p.ay * p.vy) < 1e-9);
        assert.ok(p.spin > 0);
      }
    }
  }
});

test('a hologram breaks into level bands that slide apart sideways, still one piece for every point', () => {
  const out = pieces();
  const n = shatterPieces('scan', { x: 0.1, y: 0 }, box, false, 1, seeded(9), out);
  assert.equal(shatterOf('scan').pattern, 'band');
  for (let y = -0.069; y <= 0.069; y += 0.007) {
    let k = 0;
    for (let i = 0; i < n; i++) if (pieceKeeps(out[i], 0.2, y)) k++;
    assert.equal(k, 1, 'y ' + y);
  }
  const sides = new Set(); for (let i = 0; i < n; i++) { sides.add(Math.sign(out[i].vx)); assert.ok(out[i].vz < 0); }
  assert.equal(sides.size, 2, 'the bands slide both ways');
});

test('each material breaks its own way; a perfect hit breaks into more pieces that fly faster; low motion halves it', () => {
  const seen = new Set();
  for (const m of MATERIALS) {
    const brk = lookOf(m).brk;
    const s = shatterOf(brk);
    seen.add([s.pattern, s.pieces, s.speed, s.gravity, s.drip, s.flicker, s.heat].join(':'));
    const a = pieces(), b = pieces(), c = pieces();
    const na = shatterPieces(brk, { x: 0, y: 0 }, box, false, 1, seeded(5), a);
    const nb = shatterPieces(brk, { x: 0, y: 0 }, box, true, 1, seeded(5), b);
    shatterPieces(brk, { x: 0, y: 0 }, box, false, 0.5, seeded(5), c);
    assert.equal(nb, Math.min(BREAK.maxPieces, na + BREAK.beatPieces), m);
    const sp = (p) => Math.hypot(p.vx, p.vy, p.vz);
    const mean = (arr, n) => arr.slice(0, n).reduce((x, p) => x + sp(p), 0) / n;
    assert.ok(mean(b, nb) > mean(a, na) * 1.1, m + ' perfect flies faster');
    assert.ok(Math.abs(sp(c[0]) - sp(a[0]) / 2) < 1e-9, m + ' low motion halves it');
  }
  assert.equal(seen.size, MATERIALS.length, 'every material breaks its own way');
  assert.ok(shatterOf('shards').pieces > shatterOf('ring').pieces, 'glass shatters finer than chrome');
  assert.ok(shatterOf('drips').drip > 0, 'gel drips');
  assert.ok(shatterOf('flicker').flicker > 0, 'neon flickers out');
  assert.ok(shatterOf('sparks').heat > 0.5 && shatterOf('sparks').gravity < 0, 'ember burns and rises');
  assert.ok(shatterOf('ring').gravity > shatterOf('shards').gravity, 'chrome is heavy');
});

test('each material sheds its own debris, richer on the beat, less at low motion, none at amount 0', () => {
  const shapes = new Set();
  for (const m of MATERIALS) {
    const brk = lookOf(m).brk;
    const off = burstOf(brk, false), on = burstOf(brk, true);
    assert.ok(on.count > off.count, m);
    assert.ok(burstOf(brk, false, 1, 0.5).count < off.count, m + ' low');
    assert.equal(burstOf(brk, true, 0).count, 0);
    assert.ok(off.life > 0.3 && off.life < 2, m + ' is gone within two seconds');
    shapes.add(off.shape + ':' + off.gravity + ':' + off.ring + ':' + off.flicker);
    assert.ok(atmosphereOf(m).rate > 0);
  }
  assert.equal(shapes.size, MATERIALS.length);
  assert.equal(burstOf('shards').shape, SHAPE.shard);
  assert.ok(burstOf('ring').ring, 'chrome rings off');
});

test('the signed field is negative inside the letters, positive outside, about zero on the edge', () => {
  const w = 40, h = 20, cov = new Uint8Array(w * h);
  for (let y = 5; y < 15; y++) for (let x = 10; x < 30; x++) cov[y * w + x] = 255;   // a bar
  const out = new Uint8Array(w * h);
  signedField(cov, w, h, 6, out, [new Float32Array(w * h), new Float32Array(w * h)]);
  const at = (x, y) => fieldDist(out[y * w + x], 6);
  assert.ok(at(20, 10) < -3, 'deep inside');
  assert.ok(at(2, 2) > 3, 'far outside');
  assert.ok(Math.abs(at(10, 10)) <= 1.01 && Math.abs(at(9, 10)) <= 1.01, 'the edge');
  assert.ok(at(12, 10) < at(11, 10) && at(11, 10) < at(10, 10), 'it falls going in');
  const rgba = new Uint8Array(w * h * 4);
  for (let i = 0; i < w * h; i++) rgba[i * 4 + 3] = cov[i];
  const out2 = new Uint8Array(w * h);
  signedField(rgba, w, h, 6, out2, null, 4);
  assert.deepEqual(out2, out);
  const big = new Uint8Array(w * h * 5); big.set(cov);
  const out3 = new Uint8Array(w * h);
  signedField(big, w, h, 6, out3);
  assert.deepEqual(out3, out);
  const pts = new Float32Array(32);
  const n = inkPoints(out, w, h, { x0: 0, y0: 0, x1: w, y1: h }, 6, 16, pts);
  assert.ok(n > 4 && n <= 16);
  for (let i = 0; i < n; i++) { assert.ok(Math.abs(pts[i * 2]) <= 0.5 && Math.abs(pts[i * 2 + 1]) <= 0.5); }
});

test('the drawing only turns a word: its middle never leaves the target box, and the turn stays small', () => {
  const s = {};
  for (let u = 0; u <= 1; u += 0.05) {
    flightShape(u, 1, 1, s);
    assert.equal(s.side, 0); assert.equal(s.up, 0);
    assert.ok(Math.abs(s.yaw) <= CURVE.yawRad + CURVE.arriveYawRad + 1e-9);
  }
  flightShape(1, 1, 1, s);
  assert.ok(Math.abs(s.yaw - CURVE.arriveYawRad) < 1e-9, 'a small settled lean shows the depth');
  assert.ok(s.pitch > 0, 'the top leans toward the eye');
  flightShape(0.5, 1, 0.5, s);
  const half = s.yaw; flightShape(0.5, 1, 1, s);
  assert.ok(Math.abs(half - s.yaw / 2) < 1e-12, 'low motion halves the turn');
  assert.equal(flightU(PATH.screenDist + 1, PATH.screenDist, PATH.hangDist), 0);
  assert.equal(flightU(0.1, PATH.screenDist, PATH.hangDist), 1);
  assert.equal(Math.abs(sideOfKey('w12')), 1);
  assert.equal(sideOfKey('w12'), sideOfKey('w12'));
  // the widest word's corners, turned by the largest yaw, stay inside its box's width
  const w = { id: 'w1', text: 'SLEEP', showAt: 1, flyAt: 2, cutAt: 4.5, az: 14, el: 5, strong: false };
  const p = wordPose(w, 3.2, null, makePose());
  const letters = p.hw - (PATH.pad + PATH.padK * p.h);
  assert.ok(letters * Math.cos(CURVE.yawRad) <= p.hw);
});

test('the lift-off lasts exactly the lead: the word is whole on its kick, and the peel has settled', () => {
  assert.equal(LIFT.s, PLAY.leadS);
  const o = {};
  liftOff(0, 1, o); assert.deepEqual([o.thick, o.print, o.peel], [0, 1, 0]);
  liftOff(LIFT.s / 2, 1, o); assert.ok(o.thick > 0.3 && o.thick < 0.7 && o.peel > 0.2);
  liftOff(LIFT.s, 1, o); assert.deepEqual([o.thick, o.print], [1, 0]); assert.ok(Math.abs(o.peel) < 1e-9);
  liftOff(LIFT.s * 2, 1, o); assert.deepEqual([o.thick, o.print], [1, 0]); assert.ok(Math.abs(o.peel) < 1e-9);
  assert.equal(meltOf(1), 0); assert.equal(meltOf(0.25), 0.75); assert.equal(meltOf(-1), 1);
});

test('a word shot on the video throws nothing behind the screen; a hanging word throws its pieces fully back', async () => {
  const { roomBehind } = await import('../words/fx/breakGeom.js');
  assert.ok(roomBehind(PATH.screenDist) < 0.05, 'at most a few centimetres before the screen');
  assert.equal(roomBehind(4.5), 0);
  assert.equal(roomBehind(PATH.hangDist), 1);
  assert.ok(roomBehind(3.6) > 0 && roomBehind(3.6) < 1);
  assert.ok(BREAK.burstK > 1 && BREAK.dragPerS > 0 && BREAK.gapK > 0);
});
