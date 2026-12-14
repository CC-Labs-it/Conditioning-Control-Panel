// Pass 27, lane CHAIN: the chain shows its cause (the arc's numbers, its colour, the count at a popped target), the
// room's fire for a Rush (show/rushFire.js, show/tongues.js) and the board's flames (hud/boardFlames.js), against the
// real three.js, no GPU.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createCut, CHAIN as FLOW_CHAIN, RUSH } from '../core/contract.js';
import { BUFF, CHAIN, CHAIN_RGB, chainAlpha, chainHead, chainFront, chainLife, countLook, rushTarget } from '../play/buff.js';
import { createArcs } from '../play/buffFx.js';
import { createChainCount, chainLabel, CHAIN_WORD } from '../play/chainFx.js';
import { TEACH_LINES, TEACH_WORDS } from '../play/teach.js';
import { TOKENS } from '../play/text.js';
import { CUE_RGB } from '../hud/cueColours.js';
import { createTongues, tongueSeed } from '../show/tongues.js';
import { FIRE, createRushFire, rushRoomState, rushRoomStep, fireHeight, lowShare, seamRate, seamBoost } from '../show/rushFire.js';
import { createSeamDraw } from '../show/boltDraw.js';
import { BOARD_FLAMES, createBoardFlames } from '../hud/boardFlames.js';

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');

const hue = (c) => {
  const r = c[0] / 255, g = c[1] / 255, b = c[2] / 255, mx = Math.max(r, g, b), mn = Math.min(r, g, b), d = mx - mn;
  if (!d) return 0;
  const h = mx === r ? ((g - b) / d) % 6 : mx === g ? (b - r) / d + 2 : (r - g) / d + 4;
  return (h * 60 + 360) % 360;
};
const hueGap = (a, b) => { const d = Math.abs(hue(a) - hue(b)) % 360; return d > 180 ? 360 - d : d; };

test('the chain keeps the contract rule and takes a longer beat: cause, then effect', () => {
  assert.equal(CHAIN.hops, FLOW_CHAIN.hops);
  assert.equal(CHAIN.reachM, FLOW_CHAIN.reachM);
  assert.ok(CHAIN.hopS >= 0.3 && CHAIN.hopS <= 0.45, 'a beat the eye can follow: ' + CHAIN.hopS);
  assert.equal(BUFF.chainRunS, CHAIN.hopS, 'the arc arrives as the target pops');
});

test('the chain colour is its own: far from the slow-mo blue and the Laser orange', () => {
  assert.ok(hueGap(CHAIN_RGB.glow, CUE_RGB.slow) >= 50, 'from blue: ' + hueGap(CHAIN_RGB.glow, CUE_RGB.slow));
  assert.ok(hueGap(CHAIN_RGB.glow, CUE_RGB.laser) >= 90, 'from orange: ' + hueGap(CHAIN_RGB.glow, CUE_RGB.laser));
  for (const set of [FIRE.rush, FIRE.chain]) for (const k of ['body', 'tip']) {
    assert.ok(hueGap(set[k], CUE_RGB.slow) >= 50, k + ' from blue: ' + hueGap(set[k], CUE_RGB.slow));
    assert.ok(hueGap(set[k], CUE_RGB.laser) >= 40, k + ' from orange: ' + hueGap(set[k], CUE_RGB.laser));
  }
  for (const k of ['body', 'tip']) assert.ok(hueGap(BOARD_FLAMES.colours[k], CUE_RGB.laser) >= 40 && hueGap(BOARD_FLAMES.colours[k], CUE_RGB.slow) >= 50);
});

test('the chain arc: its light rises over 0.3 s, it runs to its target, holds and fades; steady when low', () => {
  assert.ok(BUFF.chainInS >= 0.3, 'nothing flashes');
  assert.equal(chainAlpha(0), 0);
  assert.ok(chainAlpha(BUFF.chainInS / 2) > 0.4 && chainAlpha(BUFF.chainInS / 2) < 0.6);
  let top = 0, step = 0;
  for (let a = 0; a < chainLife(); a += 1 / 90) { const v = chainAlpha(a); step = Math.max(step, Math.abs(v - top)); top = v; }
  assert.ok(step < 0.08, 'no jump from one frame to the next: ' + step);
  assert.ok(chainAlpha(BUFF.chainRunS + BUFF.chainHoldS * 0.5) > 0.95, 'full while the target pops');
  assert.equal(chainAlpha(chainLife()), 0);
  assert.ok(chainLife() >= 0.9 && chainLife() <= 1.3, 'long enough to read: ' + chainLife());
  assert.ok(chainLife(true) > chainLife(), 'slower at low motion');
  assert.equal(chainHead(0), 0); assert.equal(chainHead(BUFF.chainRunS), 1); assert.equal(chainHead(0.01, true), 1, 'no run at low motion');
  assert.ok(chainHead(BUFF.chainRunS / 2) > 0.5, 'eased out');
  assert.equal(chainFront(0.2, 1), 1);
  assert.equal(chainFront(0.9, 0.3), 0, 'dark ahead of the head');
  assert.equal(chainFront(0.1, 0.5), 1, 'lit behind the head');
  assert.equal(BUFF.chainW, BUFF.arcW, 'pass 28: the old thin arc (the owner: the wide one read as cardboard)');
  assert.ok(BUFF.twitchHz < 3);
});

test('the arcs stay one mesh; a chain arc is the wide kind, a shaped arc the old thin kind', () => {
  const arcs = createArcs({ THREE });
  assert.equal(arcs.mesh.material.blending, THREE.CustomBlending);
  assert.equal(arcs.mesh.material.blendSrc, THREE.OneFactor);
  assert.equal(arcs.mesh.material.blendDst, THREE.OneMinusSrcAlphaFactor);
  assert.equal(arcs.mesh.material.depthWrite, false);
  const eye = { x: 0, y: 0, z: 0 };
  arcs.fire({ x: -0.5, y: 0, z: -3 }, { x: 0.5, y: 0.2, z: -3 }, 5);
  arcs.fire({ x: -0.5, y: 0, z: -3 }, { x: 0.5, y: 0.2, z: -3 }, 5, false, { inS: 0.2, lifeS: 0.9 });
  arcs.step(0.1, eye);
  const K = arcs.mesh.geometry.getAttribute('aK').array, P = arcs.mesh.geometry.getAttribute('position').array, A = arcs.mesh.geometry.getAttribute('aA').array;
  // pass 33 (ARC): each arc owns a block of the mesh (its ribbon, its branches, its landing glow); a chain's ribbon is
  // the tube kind (1), a shaped arc the old thin kind (0), and no kind has a dark edge (the shader's alpha is 0)
  const per = arcs.layout.per;
  assert.equal(K[0], 1, 'pass 33: a chain arc is the round tube kind'); assert.equal(K[per], 0, 'a shaped arc is the old thin kind');
  assert.ok(!arcs.mesh.material.fragmentShader.includes('float cover') && !arcs.mesh.material.fragmentShader.includes('float ink'), 'pass 28 and 33: no dark edge in the shader');
  const width = (base, i) => Math.hypot(P[(base + i * 2) * 3] - P[(base + i * 2 + 1) * 3], P[(base + i * 2) * 3 + 1] - P[(base + i * 2 + 1) * 3 + 1], P[(base + i * 2) * 3 + 2] - P[(base + i * 2 + 1) * 3 + 2]);
  assert.ok(width(0, 1) <= width(per, 1) * 1.02, 'pass 33: the chain arc is never wider than the old thin arc: ' + width(0, 1) + ' against ' + width(per, 1));
  assert.ok(A[0] > 0 && A[(BUFF.arcSegs) * 2] === 0, 'at 0.1 s the head has not reached the far end');
  arcs.step(BUFF.chainRunS, eye);
  assert.ok(A[(BUFF.arcSegs) * 2] >= BUFF.chainTipA - 1e-6, 'there as the target pops (pass 33: the tip is the dimmer end)');
  assert.equal(arcs.stats().chain, 1);
  assert.equal(arcs.mesh.geometry.drawRange.count, 2 * arcs.layout.iper, 'one draw range for both');
  // at low motion the arc does not run: the far end is lit from the start
  arcs.clear();
  arcs.fire({ x: -0.5, y: 0, z: -3 }, { x: 0.5, y: 0.2, z: -3 }, 5, true);
  arcs.step(0.1, eye);
  assert.ok(A[(BUFF.arcSegs) * 2] > 0 && Math.abs(A[(BUFF.arcSegs) * 2] - A[0] * BUFF.chainTipA) < 1e-6, 'whole at once, rising together');
});

test('the count: chain 2 at the first target the arc pops, chain 3 at the second, none without a pop', () => {
  assert.equal(chainLabel(1), 'chain 2'); assert.equal(chainLabel(2), 'chain 3');
  assert.equal(chainLabel(1), chainLabel(1).toLowerCase());
  assert.ok(TEACH_WORDS.includes(CHAIN_WORD), 'the word is in the text layer atlas (a teach word)');
  assert.ok(TOKENS.includes('2') && TOKENS.includes('3'));
  assert.equal(TEACH_LINES.chain.join(' '), 'a chain shot jumps to the nearest target');
  const cut = createCut();
  const c = createChainCount({ cut });
  const glyphs = [];
  const text = { widthOf: (t, n, h) => h * 0.6 * t[0].length, glyph: (t, x, y, z, h, r, g, b, a) => glyphs.push({ t, x, y, z, h, a }) };
  const eye = { x: 0, y: 1.2, z: 0 };
  cut.emit('pop', { id: 'b1', by: 'shot', point: { x: 0, y: 1, z: -3 } });
  assert.equal(c.draw(text, eye, 0.016), 0, 'the target the player shot shows no count');
  cut.emit('chain', { id: 'b2', hop: 1, from: { x: 0, y: 1, z: -3 }, to: { x: 0.6, y: 1.2, z: -3 } });
  assert.equal(c.draw(text, eye, 0.016), 0, 'nothing until the arc pops its target');
  cut.emit('pop', { id: 'b2', by: 'chain', point: { x: 0.6, y: 1.2, z: -3.1 } });
  cut.emit('chain', { id: 'c7', hop: 2, from: { x: 0.6, y: 1.2, z: -3.1 }, to: { x: 1.2, y: 1.2, z: -3 } });
  cut.emit('cut', { id: 'c7', by: 'chain', point: { x: 1.2, y: 1.2, z: -3 } });
  cut.emit('pop', { id: 'zz', by: 'chain', point: { x: 5, y: 5, z: -3 } });   // no arc was on its way to this one
  assert.equal(c.draw(text, eye, 0.2), 2);
  assert.deepEqual(glyphs.map((g) => g.t), ['chain', '2', 'chain', '3']);
  assert.ok(glyphs[0].y > 1.2 && glyphs[0].x < glyphs[1].x, 'over the popped target, the number to the right of the word');
  assert.ok(glyphs[0].a > 0 && glyphs[0].a < 1, 'rising, not a jump');
  const L = countLook(BUFF.countInS / 2);
  assert.ok(BUFF.countInS >= 0.3 && L.alpha > 0.3 && L.alpha < 0.7);
  for (let i = 0; i < 80; i++) c.draw(text, eye, 1 / 60);
  assert.equal(c.live(), 0, 'gone in about a second');
  assert.equal(c.stats().shown, 2);
  cut.emit('chain', { id: 'b9', hop: 1 });
  cut.emit('phase', 'done');
  assert.equal(c.stats().waiting, 0, 'cleared when play ends');
  c.dispose();
});

test('the room in a Rush: eased in, thinned through the last two bars, out at the end; more for Chain', () => {
  const cut = createCut();
  const st = rushRoomState();
  rushRoomStep(st, cut, 0.1);
  assert.equal(st.k, 0);
  cut.buff.on = true; cut.buff.kind = 'chain'; cut.buff.left = 1;
  rushRoomStep(st, cut, 0.1);
  assert.ok(st.k > 0 && st.k < 0.4, 'never a jump: ' + st.k);
  for (let i = 0; i < 60; i++) rushRoomStep(st, cut, 1 / 60);
  assert.equal(st.k, 1); assert.equal(st.chain, 1); assert.equal(st.thin, 0);
  cut.buff.left = 0.5 * BUFF.thinBars / RUSH.bars;   // half way through the last two bars
  for (let i = 0; i < 120; i++) rushRoomStep(st, cut, 1 / 60);
  assert.ok(Math.abs(st.k - rushTarget(true, cut.buff.left)) < 1e-6 && st.k < 1 && st.k > BUFF.thinTo);
  assert.ok(st.thin > 0.3 && st.thin < 0.7, 'thinning: ' + st.thin);
  cut.buff.on = false;
  for (let i = 0; i < 120; i++) rushRoomStep(st, cut, 1 / 60);
  assert.equal(st.k, 0); assert.equal(st.chain, 1, 'the fire goes out in the colour it burned');
  cut.buff.on = true; cut.buff.kind = 'pierce'; cut.buff.left = 1;
  for (let i = 0; i < 120; i++) rushRoomStep(st, cut, 1 / 60);
  assert.equal(st.chain, 0);
  assert.ok(fireHeight(1, 1) > fireHeight(1, 0) * 1.4, 'stronger for Chain');
  assert.equal(fireHeight(0, 1), 0);
  assert.ok(seamRate(1, 1) > seamRate(1, 0) * 2 && seamRate(1, 1) < 3, 'forks under 3 Hz: ' + seamRate(1, 1));
  assert.equal(seamRate(0, 1), 0);
  // the seams' bolts: brighter and wider in a Rush, more for Chain, as they were at rest
  assert.deepEqual(seamBoost(0, 1), { gain: 1, wide: 1, ink: 0 });
  // pass 28 (the owner: the lightning "perfect before"): a bolt keeps its rest look in a Rush, Chain or not
  assert.deepEqual(seamBoost(1, 1), { gain: 1, wide: 1, ink: 0 }); assert.deepEqual(seamBoost(1, 0), { gain: 1, wide: 1, ink: 0 });
  const sd = createSeamDraw({ THREE, parent: new THREE.Group(), max: 8 });
  assert.equal(sd.uniforms.uWide.value, 1); assert.equal(sd.uniforms.uGain.value, 1); assert.equal(sd.uniforms.uInk.value, 0, 'at rest a bolt is light only');
  sd.dispose();
  // not in a take or the theater
  const st2 = rushRoomState(); cut.theater = true;
  for (let i = 0; i < 60; i++) rushRoomStep(st2, cut, 1 / 60);
  assert.equal(st2.k, 0);
});

test('the fire on the floor rim: one mesh all the way round, hidden at rest, held under the picture foot', () => {
  const parent = new THREE.Group();
  const fire = createRushFire({ THREE, parent });
  assert.equal(parent.children.length, 1);
  const m = fire.mesh;
  assert.equal(m.material.depthWrite, false);
  assert.equal(m.material.blending, THREE.CustomBlending);
  assert.equal(Object.values(m.material.uniforms).some((u) => u.value && u.value.isTexture), false, 'no texture');
  // all the way round: a tongue in every 5 degrees
  const P = m.geometry.getAttribute('position').array, per = (FIRE.segs + 1) * 3, seen = new Set();
  for (let i = 0; i < FIRE.n; i++) { const x = P[i * per * 3], z = P[i * per * 3 + 2]; seen.add(Math.floor(((Math.atan2(x, -z) * 180 / Math.PI + 360) % 360) / 5)); assert.ok(Math.abs(Math.hypot(x, z) - FIRE.r) < 0.2); }
  assert.equal(seen.size, 72);
  assert.ok(m.geometry.index.count / 3 <= 6000, 'triangles: ' + m.geometry.index.count / 3);
  // slender: a middling tongue is several times as tall as it is wide
  assert.ok(FIRE.hM * (FIRE.hVar[0] + FIRE.hVar[1]) / 2 * 0.75 > 3 * (FIRE.wM[0] + FIRE.wM[1]), 'slender');
  assert.ok(FIRE.wM[0] * 2 > (2 * Math.PI * FIRE.r) / FIRE.n, 'the roots meet');
  // at rest: in the scene only until it was drawn once (the warm-up)
  fire.set({ k: 0, chain: 0, thin: 0, dt: 0.016 });
  assert.equal(m.visible, true, 'shown until warmed');
  m.onAfterRender();
  fire.set({ k: 0, chain: 0, thin: 0, dt: 0.016 });
  assert.equal(m.visible, false, 'no draw at rest');
  fire.set({ k: 1, chain: 1, thin: 0, dt: 0.016, dirX: 0, dirZ: -1, halfAzDeg: 31, loDeg: -9, eyeY: 1.2 });
  assert.equal(m.visible, true);
  const U = fire.uniforms;
  assert.equal(U.uK.value, 1);
  assert.ok(U.uLow.value < 0.3, 'low on the picture side: ' + U.uLow.value);
  assert.ok(Math.abs(U.uGap.value.z - Math.cos((31 + FIRE.gapPadDeg[0]) * Math.PI / 180)) < 1e-6);
  assert.ok(U.uGap.value.w < U.uGap.value.z, 'a soft shoulder');
  assert.ok(U.uFill.value > 1, 'every tongue stands');
  const t0 = U.uTime.value;
  fire.set({ k: 1, chain: 1, thin: 1, dt: 0 });
  assert.equal(U.uTime.value, t0, 'the clock holds at low motion');
  assert.ok(Math.abs(U.uFill.value - FIRE.thinFill) < 1e-6, 'thinned: some tongues drop out');
  // a tip on the picture side stays under the picture foot
  const lowM = lowShare(1.2, -9) * FIRE.hM * FIRE.hVar[1];
  const tipEl = Math.atan2(FIRE.y + lowM - 1.2, FIRE.r) * 180 / Math.PI;
  assert.ok(tipEl <= -9 - FIRE.footClearDeg + 0.6, 'tip at ' + tipEl + ' degrees');
  assert.ok(lowShare(1.2, 5) === 1 || lowShare(1.2, 5) > 0.9, 'a high foot leaves the fire its height');
  assert.equal(lowShare(1.2, -15.3), 0, 'a foot under the rim: nothing on the picture side');
  fire.dispose();
  assert.equal(parent.children.length, 0);
});

test('tongues: a strip a tongue, seeds that differ, the gap off by default', () => {
  const T = createTongues({ THREE, count: 3, segs: 4 });
  assert.equal(T.mesh.geometry.index.count, 3 * 4 * 12, 'four triangles a row: a middle line up the tongue');
  assert.equal(T.mesh.geometry.getAttribute('position').count, 3 * 5 * 3);
  assert.ok(T.U.uGap.value.w < T.U.uGap.value.z && T.U.uGap.value.w > 1, 'no direction can be inside the gap');
  const s = new Set(); for (let i = 0; i < 100; i++) { const v = tongueSeed(i, 3); assert.ok(v >= 0 && v < 1); s.add(Math.round(v * 1000)); }
  assert.ok(s.size > 80);
  assert.equal(tongueSeed(4, 3), tongueSeed(4, 3));
  T.dispose();
});

test('the board flames: tongues over the plate top, one mesh, hidden with no flame', () => {
  const parent = new THREE.Group();
  let v = { flame: 0, time: 0, alpha: 1 };
  const bf = createBoardFlames({ THREE, parent, read: () => v });
  assert.equal(parent.children.length, 1);
  bf.mesh.onAfterRender();
  bf.frame();
  assert.equal(bf.mesh.visible, false, 'no draw with no flame');
  v = { flame: 4.8, time: 3, alpha: 1 };
  bf.frame();
  assert.equal(bf.mesh.visible, true);
  assert.ok(bf.uniforms.uK.value > 0.9, 'x8 and a Rush: full height');
  assert.ok(BOARD_FLAMES.tallDeg >= 6, 'well over the plate: ' + BOARD_FLAMES.tallDeg);
  v = { flame: 3.4, time: 3, alpha: 0.5 };
  bf.frame();
  assert.ok(bf.uniforms.uK.value > 0.55 && bf.uniforms.uK.value < 0.85, 'x6-7: lower');
  assert.ok(bf.uniforms.uA.value <= 0.5);
  bf.dispose();
});
