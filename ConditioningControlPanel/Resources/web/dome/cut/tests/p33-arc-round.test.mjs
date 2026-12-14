// Pass 33 (lane ARC), change 2 "Round, not ribbon": the chain arc is shaded as a glowing tube, tapers from a full
// root at the shot target to a hair at the popped one, has brighter knots at its kinks and two or three thin branches
// that leave it and die out. Light only, never wider than the arc was, one mesh and one draw.
import test from 'node:test';
import assert from 'node:assert/strict';
import { BUFF, chainPath, chainPathNew, chainTaper, chainBranch, chainLife } from '../play/buff.js';
import { createArcs, ARC_KIND, ARC_SHADERS } from '../play/buffFx.js';

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const eye = { x: 0, y: 1.5, z: 0 };
const from = { x: -0.4, y: 1.4, z: -3 }, to = { x: 0.4, y: 1.7, z: -3.1 };
const widthAt = (P, v) => Math.hypot(P[v * 3] - P[(v + 1) * 3], P[v * 3 + 1] - P[(v + 1) * 3 + 1], P[v * 3 + 2] - P[(v + 1) * 3 + 2]);
const midOf = (P, v) => ({ x: (P[v * 3] + P[(v + 1) * 3]) / 2, y: (P[v * 3 + 1] + P[(v + 1) * 3 + 1]) / 2, z: (P[v * 3 + 2] + P[(v + 1) * 3 + 2]) / 2 });
const toEye = (p) => Math.hypot(p.x - eye.x, p.y - eye.y, p.z - eye.z);
const attrs = (arcs) => { const g = arcs.mesh.geometry; return { P: g.getAttribute('position').array, A: g.getAttribute('aA').array, K: g.getAttribute('aK').array, N: g.getAttribute('aN').array, X: g.getAttribute('aX').array }; };

test('p33 arc: light only: the shader adds light and covers nothing, and shades the chain arc as a round tube', () => {
  const f = ARC_SHADERS.frag;
  assert.ok(!f.includes('float cover') && !f.includes('float ink') && !f.includes('smoothstep') && !f.includes('uChain'), 'no dark edge, band or outline, no recolour');
  assert.ok(f.includes('clamp(light, 0.0, 1.0), 0.0);'), 'the alpha it writes is 0: with (one, one minus alpha) that is light added');
  assert.ok(f.includes('1.0 - x * x') && f.includes('sqrt(limb)'), 'a round fall-off across the width, nothing at the edge');
  const arcs = createArcs({ THREE });
  const m = arcs.mesh.material;
  assert.equal(m.blending, THREE.CustomBlending); assert.equal(m.blendSrc, THREE.OneFactor); assert.equal(m.blendDst, THREE.OneMinusSrcAlphaFactor);
  assert.equal(m.depthWrite, false);
  assert.deepEqual(Object.keys(m.uniforms).sort(), ['uCore', 'uGlow'], 'the arc keeps its two colours, white and gold');
});

test('p33 arc: full at the shot target, a hair at the popped one, and never wider than the arc was', () => {
  assert.equal(chainTaper(0), 1); assert.ok(Math.abs(chainTaper(1) - BUFF.chainTipK) < 1e-9 && BUFF.chainTipK <= 0.2);
  for (let s = 0.1; s <= 1; s += 0.1) assert.ok(chainTaper(s) < chainTaper(s - 0.1), 'thinner all the way');
  assert.equal(BUFF.chainW, BUFF.arcW, 'the root is the width the arc had');
  const arcs = createArcs({ THREE });
  arcs.fire(from, to, 5);
  arcs.fire(from, to, 5, false, { inS: 0.2, lifeS: 0.9 });   // the old thin arc beside it
  arcs.step(BUFF.chainRunS + 0.02, eye);
  const { P, K } = attrs(arcs), per = arcs.layout.per, n = BUFF.arcSegs;
  const ang = (v) => widthAt(P, v) / toEye(midOf(P, v));
  const old = ang(per);
  assert.equal(K[0], ARC_KIND.tube); assert.equal(K[per], ARC_KIND.thin);
  assert.ok(Math.abs(ang(0) - 2 * BUFF.chainW) < 1e-4, 'the root: ' + ang(0));
  for (let i = 0; i <= n; i++) assert.ok(ang(i * 2) <= old * 1.001, 'point ' + i + ' is no wider to the eye than the old arc: ' + ang(i * 2) + ' against ' + old);
  for (let i = 1; i <= n; i++) assert.ok(ang(i * 2) < ang(i * 2 - 2), 'thinner toward the tip');
  assert.ok(ang(n * 2) <= old * 0.2, 'a hair at the tip: ' + (ang(n * 2) / old));
});

test('p33 arc: brighter knots at the kinks', () => {
  const arcs = createArcs({ THREE });
  arcs.fire(from, to, 5);
  arcs.step(0.1, eye);
  const { N } = attrs(arcs), n = BUFF.arcSegs;
  const path = chainPath(from, to, eye, 5, 0, chainPathNew());
  let top = 0;
  for (let i = 0; i <= n; i++) { assert.ok(Math.abs(N[i * 2] - path.knot[i]) < 1e-6 && N[i * 2] === N[i * 2 + 1]); top = Math.max(top, N[i * 2]); }
  assert.equal(N[0], 0); assert.equal(N[n * 2], 0);
  assert.ok(top > 0.6, 'a knot the shader makes hotter: ' + top);
  assert.ok(ARC_SHADERS.frag.includes('float kn = vN * vN;') && ARC_SHADERS.frag.includes('0.55 + 0.65 * kn'), 'the knot lifts the light');
});

test('p33 arc: two or three thin branches leave the arc at a kink and die out, along themselves and in time', () => {
  let two = 0, three = 0;
  for (let seed = 1; seed <= 24; seed++) {
    const arcs = createArcs({ THREE });
    arcs.fire(from, to, seed);
    arcs.step(BUFF.chainRunS + 0.02, eye);   // the head is through, every branch that will show is out
    const { P, A, K, N } = attrs(arcs), L = arcs.layout, bs = BUFF.chainBranchSegs;
    let shown = 0;
    for (let b = 0; b < L.branches; b++) {
      const v0 = L.main + b * L.bper;
      if (!(A[v0] > 0)) { for (let m = 0; m <= bs; m++) assert.equal(widthAt(P, v0 + m * 2), 0, 'a branch not shown has no area'); continue; }
      shown++;
      assert.equal(K[v0], ARC_KIND.tube); assert.equal(N[v0], 0);
      assert.equal(A[v0 + bs * 2], 0, 'no light at its end');
      for (let m = 1; m <= bs; m++) { assert.ok(A[v0 + m * 2] < A[v0 + m * 2 - 2], 'dimmer along'); assert.ok(widthAt(P, v0 + m * 2) < widthAt(P, v0 + m * 2 - 2), 'thinner along'); }
      // it starts on the arc, at one of its kinks, at most half the arc's width there
      const root = midOf(P, v0);
      let best = Infinity, at = -1;
      for (let i = 0; i <= BUFF.arcSegs; i++) { const q = midOf(P, i * 2), d = Math.hypot(q.x - root.x, q.y - root.y, q.z - root.z); if (d < best) { best = d; at = i; } }
      assert.ok(best < 1e-5 && at > 0 && at < BUFF.arcSegs, 'on a kink of the arc: ' + at);
      assert.ok(widthAt(P, v0) <= widthAt(P, at * 2) * BUFF.chainBranchW * 1.02, 'thin: ' + widthAt(P, v0) + ' against the arc ' + widthAt(P, at * 2));
      const tip = midOf(P, v0 + bs * 2), len = Math.hypot(tip.x - root.x, tip.y - root.y, tip.z - root.z);
      assert.ok(len > 0.08 * 0.86 && len < 0.3 * 0.86, 'a short branch: ' + len);
    }
    assert.equal(shown, arcs.stats().branches);
    assert.ok(shown === 2 || shown === 3, 'seed ' + seed + ': ' + shown);
    if (shown === 2) two++; else three++;
    // in time: gone while the arc itself still shows
    arcs.step(BUFF.chainBranchHoldS + BUFF.chainBranchOutS, eye);
    assert.ok(arcs.live() === 1 && A[0] > 0, 'the arc is still there');
    for (let b = 0; b < L.branches; b++) assert.equal(A[L.main + b * L.bper], 0, 'the branches have died out');
  }
  assert.ok(two > 0 && three > 0, 'some arcs have two, some three: ' + two + ' / ' + three);
  // a branch never jumps in or out: it holds, then falls over at least 0.3 s
  assert.ok(BUFF.chainBranchOutS >= 0.3);
  assert.equal(chainBranch(0, 0.25), 1); assert.equal(chainBranch(chainLife(), 0.25), 0);
});

test('p33 arc: one mesh and one draw range for every arc with its branches and its glow; nothing drawn at rest', () => {
  const arcs = createArcs({ THREE });
  const L = arcs.layout;
  assert.equal(L.per, (BUFF.arcSegs + 1) * 2 + BUFF.chainBranches * (BUFF.chainBranchSegs + 1) * 2 + 4);
  assert.equal(arcs.mesh.geometry.getIndex().count, BUFF.arcs * L.iper);
  assert.equal(arcs.mesh.geometry.drawRange.count, 0);
  arcs.mesh.onAfterRender();
  arcs.step(0.016, eye);
  assert.equal(arcs.mesh.visible, false, 'no arc: hidden, no draw call');
  arcs.fire(from, to, 5); arcs.fire(to, from, 6);
  arcs.step(0.016, eye);
  assert.equal(arcs.mesh.visible, true);
  assert.equal(arcs.mesh.geometry.drawRange.count, 2 * L.iper, 'two arcs, one range, one draw');
  for (let i = 0; i < Math.ceil(chainLife() * 60) + 2; i++) arcs.step(1 / 60, eye);
  assert.equal(arcs.mesh.visible, false); assert.equal(arcs.mesh.geometry.drawRange.count, 0);
});

test('p33 arc: a shaped (ready) arc keeps the old flat thin look: one width, no knots, no branches, no landing glow', () => {
  const arcs = createArcs({ THREE });
  arcs.fire(from, to, 5, false, { inS: 0.2, lifeS: 0.9 });
  arcs.step(0.3, eye);
  const { P, A, K, N } = attrs(arcs), L = arcs.layout, n = BUFF.arcSegs;
  for (let i = 0; i <= n; i++) {
    assert.equal(K[i * 2], ARC_KIND.thin); assert.equal(N[i * 2], 0);
    const m = midOf(P, i * 2);
    assert.ok(Math.abs(widthAt(P, i * 2) / toEye(m) - 2 * BUFF.arcW) < 1e-4, 'one width to the eye');
    // flat: within the old stray of the straight line, in depth too (no bow)
    const s = i / n, lx = from.x + (to.x - from.x) * s, ly = from.y + (to.y - from.y) * s, lz = from.z + (to.z - from.z) * s;
    assert.ok(Math.hypot(m.x - lx, m.y - ly, m.z - lz) <= BUFF.jag * 0.86 * 1.2, 'no bow');
  }
  for (let v = L.main; v < L.per; v++) assert.equal(A[v], 0, 'nothing else lit');
});
