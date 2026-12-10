// Pass 19, lane COMET: the trail a comet, a third shorter, a sixth finer, densest behind the ball.
// Pass 18, lane TRAIL: the ball a fifth smaller, and a real dense trail of particles behind every shot (play/shotTrail.js,
// shed by play/shotFx.js): dense from the hand to the target, a little off the line and drifting, hot by the ball and
// cooling to a deeper tint, a hue apart from each other, a few glints that hold steady under Gentle Visuals, readable on
// a pale picture (premultiplied, a covering rim, never additive), outliving the ball, one draw, capped, small by the eye.
import test from 'node:test';
import assert from 'node:assert/strict';
import { FEEL, createShots, headRadius, flightTime, hueTurn, trailLife } from '../play/shotFx.js';
import { createTrail, trailColour, cometAt, TRAIL_SHADERS } from '../play/shotTrail.js';
import { stage, mountIt, frames, THREE, HAND } from './stage-harness.mjs';

const C = { accent: [255, 105, 180], hot: [255, 60, 120], gold: [255, 226, 150], white: [255, 250, 244] };
const eye = { x: 0, y: 0, z: 0 };
const sprites = () => ({ dot() {} });
let seed = 7;
const rand = () => { seed = (seed * 16807) % 2147483647; return (seed - 1) / 2147483646; };
const lum = (c) => 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
const sat = (c) => Math.max(...c) - Math.min(...c);

function flyOne({ low = false, p = { x: 0, y: 0.2, z: -5 }, hit = true } = {}) {
  const shots = createShots({ mote: () => {}, rand, C, THREE });
  const o = { x: 0.17, y: -0.3, z: -0.28 };
  const k = shots.fire(o, p, { hit, low });
  return { shots, o, k };
}

test('the ball is a fifth smaller than pass 16 at every distance, still a few centimetres at the hand', () => {
  for (const d of [0.4, 1, 3, 5, 8]) assert.ok(Math.abs(headRadius(d) / (0.022 + 0.02 * d) - 0.8) < 0.005, 'at ' + d + ' m');
  assert.ok(headRadius(0.4) > 0.02, 'at the hand: ' + headRadius(0.4).toFixed(4));
});

test('pass 19: a comet, densest and brightest right behind the ball, thinning, shrinking and fading smoothly behind it', () => {
  const { shots, o, k } = flyOne();
  let n = 0;
  while (k.age < k.flight && n < 200) { shots.draw(sprites(), eye, 1 / 72); n++; }
  shots.draw(sprites(), eye, 1 / 72);
  const head = k.len;
  const all = [];
  shots.trail.each((x, y, z, r, u, gl, a, w) => {
    const s = (x - o.x) * k.d.x + (y - o.y) * k.d.y + (z - o.z) * k.d.z, de = Math.hypot(x, y, z);
    all.push({ s, r, a, w, gl, r0: FEEL.trailR0 + FEEL.trailRPerM * de });
  });
  assert.ok(all.length >= 200, 'particles alive at the landing: ' + all.length);
  // dense right behind the ball: no gap wider than a few of its particles in the first 0.6 m
  const near = all.filter((q) => q.s > head - 0.6).sort((p, q) => p.s - q.s);
  assert.ok(near.length >= 30, 'dense behind the ball: ' + near.length);
  let widest = 0;
  for (let i = 1; i < near.length; i++) widest = Math.max(widest, (near[i].s - near[i - 1].s) / near[i].r0);
  assert.ok(widest < 3, 'the widest gap behind the ball: ' + widest.toFixed(2) + ' radii');
  // along the tail (by its share w): alpha and size fall, no step between neighbouring fifths
  const bins = [0, 1, 2, 3, 4].map((i) => all.filter((q) => !q.gl && q.w >= i * 0.2 && q.w < (i + 1) * 0.2)).filter((l) => l.length >= 5);
  assert.ok(bins.length >= 3, 'the tail spans most of its length at the landing: ' + bins.length + ' fifths');
  const mean = (list, f) => list.reduce((m, q) => m + f(q), 0) / Math.max(1, list.length);
  const al = bins.map((l) => mean(l, (q) => q.a)), sz = bins.map((l) => mean(l, (q) => q.r / q.r0));
  for (let i = 1; i < bins.length; i++) {
    assert.ok(al[i] < al[i - 1] && al[i - 1] - al[i] < 0.35, 'alpha falls smoothly: ' + al.map((v) => v.toFixed(2)));
    assert.ok(sz[i] < sz[i - 1] + 0.05, 'size falls: ' + sz.map((v) => v.toFixed(2)));
  }
  assert.ok(al[0] > 0.8 && sz[0] > 0.8, 'bright and full right behind the ball');
  // a little off the line, never as wide as the ball
  let off = 0;
  shots.trail.each((x, y, z) => {
    const s = (x - o.x) * k.d.x + (y - o.y) * k.d.y + (z - o.z) * k.d.z;
    const px = o.x + k.d.x * s, py = o.y + k.d.y * s, pz = o.z + k.d.z * s;
    off = Math.max(off, Math.hypot(x - px, y - py, z - pz) / headRadius(Math.hypot(px, py, pz)));
  });
  assert.ok(off > 0.1 && off < 1.2, 'off the line by up to ' + off.toFixed(2) + ' ball radii');
});

test('pass 19: the lives thin the tail out (most die young, a few motes reach its end), a third shorter, a sixth finer', () => {
  const N = 400, L = FEEL.trailLifeS;
  const lives = Array.from({ length: N }, (_, i) => trailLife((i + 0.5) / N));
  const alive = (f) => lives.filter((l) => l > f * L).length / N;
  assert.ok(alive(0.3) > 0.7 && alive(0.6) > 0.15 && alive(0.6) < 0.6 && alive(0.9) < 0.15, [0.3, 0.6, 0.9].map(alive).join(' '));
  for (let i = 1; i <= 20; i++) assert.ok(alive((i - 1) / 20) - alive(i / 20) < 0.15, 'no step in the density at ' + (i / 20));
  for (let i = 0; i < 10; i++) { const g = trailLife(i / 9, 2); assert.ok(g >= 0.6 * L - 1e-9 && g <= L + 1e-9, 'a glint lives long: ' + g); }
  // how long the tail reads: alive share x alpha (with each one's own end fade), down to a quarter of the head
  const vis = (t) => { let v = 0; for (const l of lives) if (t < l) v += cometAt(t / L, t / l, FEEL.trailShrink, FEEL.trailFall).alpha; return v / N; };
  const below = (k) => { for (let t = 0; t < 1; t += 0.0025) if (vis(t) < k) return t; return 1; };
  // at the landing of a 5 m shot, the clearly seen part of the trail (a quarter or more) covers about two thirds of the
  // way; pass 18's particles were whole for 0.3 s and more, so all of the way (its flight is 0.25 s)
  const fl = flightTime(4.75), seen = below(0.25);
  const cover = 1 - Math.pow(Math.max(0, fl - seen) / fl, FEEL.launchEase);
  assert.ok(cover > 0.6 && cover < 0.8, 'a third shorter: ' + cover.toFixed(2) + ' of the way (' + seen.toFixed(3) + ' s)');
  assert.ok(below(0.1) < 0.25 && below(0.5) > 0.06, 'gradual: half at ' + below(0.5).toFixed(3) + ' s, a tenth at ' + below(0.1).toFixed(3));
  for (const [nw, was] of [[FEEL.trailR0, 0.0015], [FEEL.trailRPerM, 0.0055]]) assert.ok(nw / was > 0.78 && nw / was < 0.87, 'a sixth smaller: ' + nw);
  // the shader is the twin of cometAt
  for (const s of ['pow(1.0 - w, uFall)', '1.0 - uShrink * w', 'clamp(age / uTail, 0.0, 1.0)']) assert.ok(TRAIL_SHADERS.VERT.includes(s), s);
  const c = cometAt(0.5, 0.2, 0.7, 1.2);
  assert.ok(Math.abs(c.size - 0.65) < 1e-9 && Math.abs(c.alpha - Math.pow(0.5, 1.2)) < 1e-9);
  assert.equal(cometAt(0.3, 1, 0.7, 1.2).alpha, 0, 'gone at the end of its own life, faded, never popped');
});

test('the trail outlives the ball, shrinks and fades, then is gone and hidden', () => {
  const { shots, k } = flyOne();
  let n = 0;
  while (shots.live() && n < 400) { shots.draw(sprites(), eye, 1 / 72); n++; }
  const after = shots.trail.live();
  assert.ok(after > 50, 'still hanging when the shot is over: ' + after);
  assert.ok(shots.trailMesh.visible);
  let us = 0;
  shots.trail.each((x, y, z, r, u) => { us = Math.max(us, u); });
  assert.ok(us > 0.3, 'the oldest well into their lives: ' + us.toFixed(2));
  const hangS = FEEL.trailLifeS;   // pass 19: the longest life (pass 18: 1.25 x 1.25 of its mean)
  for (let t = 0; t < hangS + 0.05; t += 1 / 72) shots.draw(sprites(), eye, 1 / 72);
  assert.equal(shots.trail.live(), 0, 'all gone ' + hangS.toFixed(2) + ' s after the landing at most');
  assert.equal(shots.trailMesh.visible, false);
  assert.ok(k.flight + FEEL.trailLifeS * 0.75 > FEEL.headMaxS, 'the path hangs after the hit');
});

test('the colour: white-pink hot by the ball, the shot colour, then a deeper tint; a hue apart; glints whiter', () => {
  const base = C.accent.map((v) => v / 255);
  const hot = trailColour(base, 0, FEEL.trailHot), mid = trailColour(base, FEEL.trailHot, FEEL.trailHot), end = trailColour(base, 1, FEEL.trailHot);
  assert.ok(hot.every((v) => v > 0.75) && hot[0] > hot[2] && hot[2] > hot[1], 'white-pink at birth: ' + hot.map((v) => v.toFixed(2)));
  assert.deepEqual(mid.map((v) => v.toFixed(4)), base.map((v) => v.toFixed(4)));
  assert.ok(lum(end) < lum(base) && sat(end) / Math.max(...end) > sat(base) / Math.max(...base), 'deeper and more saturated at the end');
  assert.ok(lum(trailColour(base, 0.5, FEEL.trailHot, 1)) > lum(trailColour(base, 0.5, FEEL.trailHot, 0)), 'a glint is brighter');
  // the shader is the twin of trailColour
  for (const s of ['vec3(1.0, 0.9, 0.96), 0.78', 'base * base * 0.82', 'vec3(1.0, 0.97, 0.93), 0.55']) assert.ok(TRAIL_SHADERS.VERT.includes(s), s);
  // hue shimmer: a turn keeps the grey axis and moves the colour a little
  assert.deepEqual(hueTurn([120, 120, 120], 0.3, [0, 0, 0]).map(Math.round), [120, 120, 120]);
  const t = hueTurn(C.accent, FEEL.trailHue, [0, 0, 0]);
  const dist = Math.hypot(t[0] - C.accent[0], t[1] - C.accent[1], t[2] - C.accent[2]);
  assert.ok(dist > 10 && dist < 90, 'a light shimmer: ' + dist.toFixed(1));
});

test('readable on a pale picture: premultiplied with a covering darker rim, not additive; one draw for all', () => {
  const { shots } = flyOne();
  const m = shots.trailMesh;
  assert.equal(m.name, 'cut-shot-trail');
  assert.equal(m.material.blending, THREE.NormalBlending);
  assert.equal(m.material.premultipliedAlpha, true);
  assert.equal(m.material.depthWrite, false);
  assert.ok(FEEL.trailGlow < 1 && TRAIL_SHADERS.FRAG.includes('1.0 - vRim * rim'), 'the rim darkens and covers');
  assert.ok(m.geometry.isInstancedBufferGeometry && m.geometry.instanceCount === FEEL.trailCap, 'one instanced draw');
  // only the slots written in a frame are uploaded
  shots.draw(sprites(), eye, 1 / 72);
  shots.draw(sprites(), eye, 1 / 72);
  const a = m.geometry.getAttribute('aP');
  assert.ok(a.updateRanges.length === 1 && a.updateRanges[0].count < FEEL.trailCap * 4, 'a partial upload: ' + JSON.stringify(a.updateRanges));
});

test('glints twinkle at full motion and hold steady under Gentle Visuals', () => {
  for (const low of [false, true]) {
    const { shots, k } = flyOne({ low });
    let n = 0;
    while (k.age < k.flight && n < 200) { shots.draw(sprites(), eye, 1 / 72); n++; }
    const g = { 0: 0, 1: 0, 2: 0 };
    shots.trail.each((x, y, z, r, u, glint) => { g[glint]++; });
    const all = g[0] + g[1] + g[2];
    assert.ok((g[1] + g[2]) / all > 0.03 && (g[1] + g[2]) / all < 0.2, 'a few glints: ' + JSON.stringify(g));
    if (low) assert.equal(g[1], 0, 'none twinkles at low motion'); else assert.equal(g[2], 0);
  }
  assert.ok(TRAIL_SHADERS.VERT.includes('if (aK.x < 1.5) a *='), 'only a twinkling glint changes brightness');
});

test('a miss leaves a fainter trail; a burst never passes the cap; small near the eye; cleared with the shots', () => {
  const miss = flyOne({ hit: false, p: { x: 0, y: 0, z: -20 } });
  for (let i = 0; i < 10; i++) miss.shots.draw(sprites(), eye, 1 / 72);
  let ma = 0;
  miss.shots.trail.each((x, y, z, r, u, gl, a) => { ma = Math.max(ma, a); });
  assert.ok(ma > 0 && ma <= FEEL.missA + 1e-6, 'fainter: ' + ma);
  const shots = createShots({ mote: () => {}, rand, C, THREE });
  const o = { x: 0.17, y: -0.3, z: -0.28 };
  for (let i = 0; i < 40; i++) {
    if (i % 3 === 0) shots.fire(o, { x: (i % 5) - 2, y: 0.3, z: -6 }, { hit: true, beat: true, streak: 1 });
    shots.draw(sprites(), eye, 1 / 72);
    assert.ok(shots.trail.live() <= FEEL.trailCap);
    shots.trail.each((x, y, z, r) => { const de = Math.hypot(x, y, z); if (de < 1) assert.ok(r / de < 0.03, 'small near the eye: ' + (r / de).toFixed(4) + ' rad'); });
  }
  assert.ok(shots.trail.stats().peak > 300, 'a burst is dense: ' + shots.trail.stats().peak);
  shots.clear();
  assert.equal(shots.trail.live(), 0);
  assert.equal(shots.trailMesh.visible, false);
  // a bare layer keeps its ring with no mesh
  const bare = createTrail({ cap: 8 });
  for (let i = 0; i < 20; i++) bare.emit(0, 0, -1, 0, 0, 0, 1, 255, 0, 0, 0.01, 0, 1, 0.5);
  bare.flush();
  assert.equal(bare.live(), 8);
  assert.equal(bare.mesh, null);
  assert.ok(flightTime(5) < FEEL.trailLifeS, 'a particle shed at the hand is still there when the shot lands');
});

test('in the play lane: the trail is one more object in the field, it hangs after the hit, and the run end clears it', async () => {
  const s = stage('', { presenting: true });
  const h = await mountIt(s);
  const trails = [];
  s.field.traverse((o) => { if (o.name === 'cut-shot-trail') trails.push(o); });
  assert.equal(trails.length, 1, 'one trail layer');
  let fired = false;
  await frames(s, h, 4, () => {
    const T = h.api.targets(), c = T.cards[0] || T.bubbles[0];
    if (c && !fired) { h.api.fireAt(c, 'right', HAND); fired = true; }
  });
  assert.ok(fired);
  const T = h.api.targets(), c = T.cards[0] || T.bubbles[0];
  h.api.fireAt(c, 'right', HAND);
  for (let i = 0; i < 40; i++) { s.cut.tick(1 / 60); h.frame(1 / 60); if (h.api.stats().flights === 0) break; }
  s.cut.tick(1 / 60); h.frame(1 / 60);
  assert.ok(h.api.stats().shotFx.trail.live > 20, 'hanging after the hit: ' + JSON.stringify(h.api.stats().shotFx.trail));
  assert.ok(trails[0].visible);
  s.cut.setPhase('done');
  s.cut.tick(1 / 60); h.frame(1 / 60);
  assert.equal(h.api.stats().shotFx.trail.live, 0, 'nothing over the results card');
  assert.equal(trails[0].visible, false);
  h.dispose();
  assert.equal(trails[0].parent, null, 'taken out on dispose');
});
