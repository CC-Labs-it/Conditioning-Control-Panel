// Pass 23, lane FLAIR: the laser's flair inside the performance law. The trail is continuous (every column is a pose
// the beam really held, left in place, so nothing is looked up by time and nothing can wander on uneven frames); the
// beam ends on the picture, the wall or the floor by closed form; its colours run hand to tip, hot with the swing, an
// ember with a slow beat in the last bar, white gold in a Rush; the fizz rides the sprite layer; motion low is steady.
import test from 'node:test';
import assert from 'node:assert/strict';
import { beamEnd, sphereExit, ROOM_END } from '../play/laser.js';
import { createLaserFx, TRAIL, SPIRAL, ENDING, FIZZ, BEAM_FRAG, BEAM_FRAG_PARS } from '../play/laserFx.js';
import { THREE } from './stage-harness.mjs';
import { sparkDot, SPARK } from '../play/shotFx.js';

const DEG = Math.PI / 180;
const HEART = { el: 10 * DEG, halfAz: 30 * DEG, halfEl: 17 * DEG, r: 5 };
const HAND = { x: 0.17, y: -0.3, z: -0.28 };
const C = { second: [158, 92, 255], accent: [255, 105, 180], hot: [255, 60, 120], soft: [120, 70, 160], white: [255, 250, 244], gold: [255, 226, 150] };
const unit = (v) => { const L = Math.hypot(v.x, v.y, v.z); return { x: v.x / L, y: v.y / L, z: v.z / L }; };

test('the beam ends on the picture, the floor or the wall, found by closed form', () => {
  const e = beamEnd(HAND, unit({ x: 0, y: 0.25, z: -1 }), HEART, null);
  assert.equal(e.kind, 'video');
  assert.ok(Math.abs(Math.hypot(e.p.x, e.p.y, e.p.z) - HEART.r) < 1e-6, 'on the picture\'s sphere');
  assert.ok(e.n.z > 0.9, 'its normal faces the seat');
  const f = beamEnd(HAND, unit({ x: 0.2, y: -0.6, z: -1 }), HEART, null);
  assert.equal(f.kind, 'floor');
  assert.ok(Math.abs(f.p.y - ROOM_END.floorY) < 1e-6 && f.n.y === 1);
  const w = beamEnd(HAND, unit({ x: 1, y: 0.3, z: -0.2 }), HEART, null);
  assert.equal(w.kind, 'wall');
  assert.ok(Math.abs(Math.hypot(w.p.x, w.p.y, w.p.z) - ROOM_END.wallR) < 1e-6, 'on the tiles\' sphere');
  assert.ok(w.s <= ROOM_END.maxM, 'a hand in the seat always reaches the wall within the drawn length');
  // beside the picture the beam goes on to the wall behind it
  const b = beamEnd(HAND, unit({ x: 0.9, y: 0.25, z: -1 }), HEART, null);
  assert.equal(b.kind, 'wall');
  assert.equal(sphereExit({ x: 0, y: 0, z: 0 }, { x: 0, y: 0, z: -1 }, 5), 5);
  assert.equal(beamEnd(HAND, unit({ x: 0, y: 0.25, z: -1 }), null, null).kind, 'wall', 'no picture known: the wall');
});

test('the trail stays where the beam was: uneven frames move no column, and its strength only falls', () => {
  const fx = createLaserFx({ THREE });
  const pos = fx.mesh.geometry.getAttribute('position').array, aK = fx.mesh.geometry.getAttribute('aK').array;
  const per = TRAIL.rows + 1, P = 1 / 72;
  let t = 0;
  const tipOf = (c) => [pos[(c * per + TRAIL.rows) * 3], pos[(c * per + TRAIL.rows) * 3 + 1], pos[(c * per + TRAIL.rows) * 3 + 2]];
  let prevTips = null, prevK = null, moved = 0, rose = 0, seen = 0;
  for (let i = 0; i < 90; i++) {
    const dt = (i % 2 ? 3 : 2) * P; t += dt;   // his frame log: two and three refresh periods, in turn
    const a = 180 * DEG * t;
    fx.note(t, HAND, { x: HAND.x + Math.sin(a) * 6, y: HAND.y, z: HAND.z - Math.cos(a) * 6 }, dt, null, 1);
    fx.trail(t, 1, false);
    if (i > 0) assert.equal(fx.mesh.visible, true, 'a swing leaves a trail');
    const tips = [], ks = [];
    for (let c = 0; c < TRAIL.cols; c++) { tips.push(tipOf(c)); ks.push(aK[c * per + TRAIL.rows]); }
    assert.equal(ks[0], 1, 'the newest column is the beam itself');
    if (prevTips) {
      // column c + 1 now is column c of the frame before: the same place, never stronger
      for (let c = 0; c + 1 < TRAIL.cols; c++) {
        if (!(ks[c + 1] > 0)) break;
        seen++;
        const d = Math.hypot(tips[c + 1][0] - prevTips[c][0], tips[c + 1][1] - prevTips[c][1], tips[c + 1][2] - prevTips[c][2]);
        if (d > 1e-5) moved++;
        if (ks[c + 1] > prevK[c] + 1e-6) rose++;
      }
    }
    for (let c = 1; c < TRAIL.cols; c++) assert.ok(ks[c] <= ks[c - 1] + 1e-6, 'the strength only falls along the trail');
    prevTips = tips; prevK = ks;
  }
  assert.ok(seen > 100, 'columns were compared: ' + seen);
  assert.equal(moved, 0, 'no column of the trail moved after it was laid');
  assert.equal(rose, 0, 'no column grew stronger');
  const s = fx.stats();
  assert.ok(s.peakCols >= 4 && s.peakCols <= TRAIL.cols, 'several columns: ' + s.peakCols);
  assert.equal(s.tris, (TRAIL.cols - 1) * TRAIL.rows * 2 + 2, 'the ribbon and the hot spot\'s quad');
  assert.ok(TRAIL.lifeS >= 0.2 && TRAIL.maxDeg <= 40, 'a short trail: its fill stays small');
  fx.trail(t, 1, true);
  assert.equal(fx.mesh.visible, false, 'motion low: none');
  fx.dispose();
});

test('the beam changes colour: hand to tip, hot with the swing, an ember beating in the last bar, white gold in a Rush', () => {
  const fx = createLaserFx({ THREE: null });
  const dots = [];
  const sprites = { ring() {}, dot(...a) { dots.push(a); } };
  const aim = (i) => ({ x: HAND.x + Math.sin(i * 0.002) * 6, y: 0.4, z: -6 });
  let t = 0;
  for (let i = 0; i < 40; i++) { t += 1 / 72; fx.note(t, HAND, aim(i), 1 / 72, HEART, 1); fx.look(sprites, 1 / 72, t, 1, C, 0, 6, 0.5, false); }
  const calm = { col: fx.beam.col.slice(), tip: fx.beam.tip.slice() };
  assert.ok(Math.abs(calm.col[2] - C.second[2]) < 12 && Math.abs(calm.tip[0] - C.accent[0]) < 12, 'at rest: the second colour at the hand, the accent at the tip');
  assert.notDeepEqual(calm.col.map(Math.round), calm.tip.map(Math.round), 'two colours along its length');
  assert.equal(fx.beam.fx[2], 0, 'no beat dip before the last bar');
  assert.ok(fx.beam.fx[1] > 0.5 && fx.beam.fx[3] === SPIRAL.turns, 'the spiral is on');
  // a fast swing runs hot, eased over 0.3 s or more
  let step = 0, prevHeat = fx.stats().heat;
  for (let i = 0; i < 72; i++) {
    t += 1 / 72;
    fx.note(t, HAND, { x: HAND.x + Math.sin(i * 0.07) * 6, y: 0.4, z: -6 }, 1 / 72, HEART, 1); fx.look(sprites, 1 / 72, t, 1, C, 0, 6, 0.5, false);
    step = Math.max(step, Math.abs(fx.stats().heat - prevHeat)); prevHeat = fx.stats().heat;
  }
  assert.ok(fx.stats().heat > 0.3, 'a swing heats the beam: ' + fx.stats().heat);
  assert.ok(step < 0.06, 'the heat eases (no jump in a frame): ' + step);
  assert.ok(fx.beam.col[0] > calm.col[0] + 10, 'hotter at the hand');
  // the last bar: toward the ember, a beat no faster than 3 Hz, the spiral fading
  const a = fx.beam.fx[0];
  fx.look(sprites, 1 / 72, t, 1, C, 0, 0.75, 0.5, false);
  assert.ok(fx.beam.fx[2] > 0 && fx.beam.fx[2] <= ENDING.dip, 'the beat dips the beam in its last bar');
  assert.ok(fx.beam.fx[1] < SPIRAL.a, 'the spiral fades as the time runs out');
  assert.ok(fx.beam.fx[0] > a, 'the spiral scrolls toward the tip');
  assert.ok(1 / Math.max(0.5, ENDING.minBeatS) <= 3, 'never faster than 3 Hz');
  // a Rush: deep gold at the hand, gold at the tip, a warm core (not plain white)
  fx.look(sprites, 1 / 72, t, 1, C, 1, 6, 0.5, false);
  assert.deepEqual(fx.beam.tip.map(Math.round), C.gold);
  assert.ok(fx.beam.col[0] === 255 && fx.beam.col[2] < 100, 'deep gold at the hand: ' + fx.beam.col);
  assert.ok(fx.beam.core[2] < C.white[2] - 15, 'a warm core');
  // motion low: nothing scrolls, nothing beats
  const p0 = fx.beam.fx[0];
  fx.look(sprites, 1 / 72, t, 1, C, 0, 0.75, 0.5, true);
  assert.equal(fx.beam.fx[0], p0);
  assert.equal(fx.beam.fx[2], 0);
});

test('the fizz: a hot spot and sparks at the beam\'s end, on the sprite layer, from a fixed pool; motion low keeps the hot spot only', () => {
  const fx = createLaserFx({ THREE: null });
  let dots = [];
  const sprites = { ring() {}, dot(...a) { dots.push(a); } };
  let t = 0, peak = 0;
  for (let i = 0; i < 144; i++) {
    t += 1 / 72; dots = [];
    fx.note(t, HAND, { x: HAND.x + Math.sin(i * 0.03) * 2, y: 1.2, z: -6 }, 1 / 72, HEART, 1);
    fx.look(sprites, 1 / 72, t, 1, C, 0, 6, 0.5, false);
    peak = Math.max(peak, dots.length);
  }
  const s = fx.stats();
  assert.equal(s.end, 'video');
  assert.ok(s.sparks > 20 && s.liveSparks > 3 && s.liveSparks <= FIZZ.sparks, 'sparks fly: ' + s.liveSparks);
  assert.ok(peak <= 2 + FIZZ.sparks * 2, 'never more sprites than the pool: ' + peak);
  // the hot spot sits on the picture, sparks leave it into the room
  const spot = dots[0];
  assert.ok(Math.abs(Math.hypot(spot[0], spot[1], spot[2]) - HEART.r) < 0.05, 'the hot spot is on the picture');
  assert.ok(dots.slice(2).some((d) => Math.hypot(d[0], d[1], d[2]) < HEART.r - 0.05), 'sparks fly into the room');
  // the beam gone: the sparks finish their fall, then nothing
  for (let i = 0; i < 60; i++) { dots = []; fx.rest(sprites, 1 / 72, C.white, false); }
  assert.equal(dots.length, 0, 'all gone 0.8 s after the beam');
  // motion low: the hot spot only
  for (let i = 0; i < 30; i++) { t += 1 / 72; dots = []; fx.note(t, HAND, { x: HAND.x, y: 1.2, z: -6 }, 1 / 72, HEART, 1); fx.look(sprites, 1 / 72, t, 1, C, 0, 6, 0.5, true); }
  assert.equal(dots.length, 2, 'steady: a glow and a core');
});

test('the spiral lives in the beam\'s own shader: no draw, no texture, a pitch that grows with the width', () => {
  assert.match(BEAM_FRAG, /uBeamFx/);
  assert.match(BEAM_FRAG, /log\(1\.0 \+ 11\.0 \* vS\)/);
  assert.doesNotMatch(BEAM_FRAG + BEAM_FRAG_PARS, /texture2D|sampler2D|texture\(/);
  assert.ok(SPIRAL.perS * 2 <= 3, 'two strands pass a point under 3 times a second');
});

test('a spark has shape and life: big and pale when born, small and cooled when it dies, a tail while young and fast', () => {
  const dots = [];
  const sprites = { count: 0, cap: 1200, dot(...a) { dots.push(a); this.count++; } };
  const pale = [255, 214, 234];
  const p = { x: 0, y: 0, z: -3, vx: 1, vy: 0.5, vz: 0, size: 0.01, cr: 255, cg: 60, cb: 120, drag: 2.5, age: 0.02, life: 0.5 };
  sparkDot(sprites, p, 0.8, pale);
  assert.equal(dots.length, 2, 'a head and a tail');
  assert.ok(dots[0][3] > p.size && dots[0][5] > p.cg, 'born a little big and pale');
  assert.ok(dots[1][0] < p.x && dots[1][3] < dots[0][3] && dots[1][7] < dots[0][7], 'the tail trails behind, smaller and fainter');
  dots.length = 0; p.age = 0.45;
  sparkDot(sprites, p, 0.8, pale);
  assert.equal(dots.length, 1, 'no tail late in its life');
  assert.ok(dots[0][3] < p.size * 0.7 && dots[0][4] < p.cr && dots[0][5] <= p.cg, 'small and cooled: ' + dots[0]);
  dots.length = 0; p.age = 0.02; p.vx = 0.05; p.vy = 0;
  sparkDot(sprites, p, 0.8, pale);
  assert.equal(dots.length, 1, 'a slow spark has no tail');
  dots.length = 0; p.vx = 1; sprites.count = 1100;
  sparkDot(sprites, p, 0.8, pale);
  assert.equal(dots.length, 1, 'no tail when the sprite layer is nearly full (the rings drawn after keep their room)');
  // a glow that swells in place is drawn as it was
  dots.length = 0; sprites.count = 0;
  const g = { x: 0, y: 0, z: -3, vx: 0, vy: 0, vz: 0, size: 0.2, cr: 255, cg: 226, cb: 150, drag: 0, age: 0.1, life: 0.2 };
  sparkDot(sprites, g, 0.2, pale);
  assert.deepEqual(dots, [[0, 0, -3, 0.2, 255, 226, 150, 0.2]]);
  assert.ok(SPARK.pale < 1, 'never white');
});

test('the hot spot: one quad of the trail\'s own draw, lying on the surface the beam meets, with a scorch under its light', () => {
  const fx = createLaserFx({ THREE });
  const sprites = { ring() {}, dot() {} };
  const pos = fx.mesh.geometry.getAttribute('position').array, aK = fx.mesh.geometry.getAttribute('aK').array;
  const n0 = TRAIL.cols * (TRAIL.rows + 1);
  const mat = fx.mesh.material;
  assert.equal(mat.blending, THREE.CustomBlending);
  assert.equal(mat.blendSrc, THREE.OneFactor);
  assert.equal(mat.blendDst, THREE.OneMinusSrcAlphaFactor, 'premultiplied: the trail adds light, the scorch takes some away, in one draw');
  assert.equal(mat.depthWrite, false);
  let t = 0;
  // a beam held still on the picture: no trail, yet the hot spot shows
  for (let i = 0; i < 20; i++) { t += 1 / 72; fx.note(t, HAND, { x: HAND.x, y: 1.2, z: -6 }, 1 / 72, HEART, 1); fx.look(sprites, 1 / 72, t, 1, C, 0, 6, 0.5, false); fx.trail(t, 1, false); }
  assert.equal(fx.mesh.visible, true, 'the hot spot shows on a still beam');
  assert.equal(fx.stats().cols, 0, 'with no trail behind it');
  assert.equal(fx.stats().end, 'video');
  for (let q = 0; q < 4; q++) {
    const v = n0 + q, r = Math.hypot(pos[v * 3], pos[v * 3 + 1], pos[v * 3 + 2]);
    assert.ok(r < HEART.r + 0.01 && r > HEART.r - 0.2, 'a corner of the quad lies on the picture, a little toward the seat: ' + r);
    assert.equal(aK[v], 1);
  }
  const w = Math.hypot(pos[(n0 + 1) * 3] - pos[n0 * 3], pos[(n0 + 1) * 3 + 1] - pos[n0 * 3 + 1], pos[(n0 + 1) * 3 + 2] - pos[n0 * 3 + 2]);
  assert.ok(Math.abs(w - 2 * FIZZ.spotM * HEART.r) < 0.03 && w <= 2 * FIZZ.spotMax && FIZZ.spotMax <= 0.5, 'a small quad, one size to the eye: ' + w);
  // every column of the ribbon lies on the beam: no area to fill
  for (let c = 1; c < TRAIL.cols; c++) { const v = c * (TRAIL.rows + 1) + TRAIL.rows; assert.ok(Math.hypot(pos[v * 3] - pos[TRAIL.rows * 3], pos[v * 3 + 1] - pos[TRAIL.rows * 3 + 1], pos[v * 3 + 2] - pos[TRAIL.rows * 3 + 2]) < 1e-6); }
  // motion low keeps the hot spot (steady), drops the trail
  t += 1 / 72; fx.note(t, HAND, { x: HAND.x + 1, y: 1.2, z: -6 }, 1 / 72, HEART, 1); fx.look(sprites, 1 / 72, t, 1, C, 0, 6, 0.5, true); fx.trail(t, 1, true);
  assert.equal(fx.mesh.visible, true);
  assert.equal(fx.stats().cols, 0);
  // the beam gone: no draw
  fx.rest(sprites, 1 / 72, C.white, false);
  assert.equal(fx.mesh.visible, false);
  fx.dispose();
});
