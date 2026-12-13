// node --test dome/cut/tests/bubble-3d.test.mjs   pass 23, lane BUBBLE: the bubble as a real ball (play/bubbleShell.js), the
// object each kind carries inside it and the pop's ring (play/bubbleCore.js), wired in play/bubbleLook.js; bubble=flat keeps
// the pass 22 look. Three.js in node, no browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
class Ctx2D { measureText(s) { return { width: String(s).length * 10 }; } getImageData(x, y, w, h) { return { data: new Uint8ClampedArray(w * h * 4) }; } }
for (const m of ['clearRect', 'fillRect', 'fillText', 'drawImage', 'save', 'restore']) Ctx2D.prototype[m] = function () {};
const canvas = (w, h) => ({ width: w, height: h, getContext: () => new Ctx2D() });
globalThis.OffscreenCanvas = class { constructor(w, h) { this.width = w; this.height = h; } getContext() { return new Ctx2D(); } };

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { createCut } = await import('../core/contract.js');
const Sh = await import('../play/bubbleShell.js');
const Co = await import('../play/bubbleCore.js');
const { createBubbles } = await import('../play/bubbleLook.js');
const { linkOf } = await import('../play/solidLink.js');
const T = await import('../play/targetLook.js');

const V = (x, y, z) => ({ x, y, z });
function kitOf(bubble) {
  const cut = createCut();
  const kit = createBubbles({ THREE, palette: null, createCanvas: canvas, loadImage: (url, cb) => cb(null), cut, bubble });
  const scene = new THREE.Scene(); const field = new THREE.Group(); scene.add(field); field.add(kit.mesh);
  linkOf(THREE).fx = { burst() {} };
  linkOf(THREE).pictures = { justLent: [], isLent: () => false };
  const cards = { flying: new Set(), putInner: () => true, notePop() {} };
  linkOf(THREE).cards = cards;
  return { cut, kit, cards };
}
function write(kit, list, dt) {
  const g = kit.mesh.geometry;
  const bub = g.getAttribute('aBub').array, look = g.getAttribute('aLook').array, tint = g.getAttribute('aTint').array;
  let n = 0;
  for (const b of list) { bub.set([b.x, b.y, b.z, b.w], n * 4); look.set([b.a, b.phase, 0, 0], n * 4); tint.set([1, 0.8, 0.9], n * 3); n++; }
  for (let k = n; k < look.length / 4; k++) look[k * 4] = 0;
  kit.shared.uTime.value += dt;
}
function liveList(cut, list) {
  cut.live.bubbles.n = list.length;
  list.forEach((b, i) => { const L = cut.live.bubbles.list[i]; L.id = 'b' + i; L.kind = T.KINDS[i % 4]; L.pos.x = b.x; L.pos.y = b.y; L.pos.z = b.z; L.r = 0.4; });
}
const four = () => T.KINDS.map((k, i) => ({ x: -1.2 + i * 0.8, y: 0.5, z: -4, w: 0.4 / 0.47, a: 1, phase: 0.1 + i * 0.2 }));

test('the knob: bubble=flat restores the pass 22 look, anything else (or nothing) is the ball', () => {
  assert.equal(Sh.bubbleKnob(new URLSearchParams('bubble=flat')), 'flat');
  assert.equal(Sh.bubbleKnob(new URLSearchParams('bubble=FLAT')), 'flat');
  assert.equal(Sh.bubbleKnob(new URLSearchParams('bubble=3d')), '3d');
  assert.equal(Sh.bubbleKnob(new URLSearchParams('')), '3d');
  assert.equal(Sh.bubbleKnob(null), '3d');
});

test('alive: the birth bounce overshoots and settles, the breath swells and settles, and motion 0 holds both still', () => {
  assert.equal(Sh.squashAt(0, 1), 1);
  let peak = 1;
  for (let a = 0; a < 0.4; a += 0.005) peak = Math.max(peak, Sh.squashAt(a, 1));
  assert.ok(peak > 1.1 && peak <= 1 + Sh.SHELL.squashA, 'an overshoot on the up axis just after birth: ' + peak);
  assert.ok(Math.abs(Sh.squashAt(1.2, 1) - 1) < 0.01, 'settled within about a second');
  assert.equal(Sh.squashAt(0.1, 0), 1, 'no bounce in motion 0');
  assert.ok(Sh.squashAt(0.1, 0.5) - 1 < Sh.squashAt(0.1, 1) - 1, 'half the bounce in low motion');
  assert.equal(Sh.breathAt(-0.1), 0); assert.equal(Sh.breathAt(0), 0); assert.equal(Sh.breathAt(Sh.SHELL.breathS), 0);
  assert.ok(Math.abs(Sh.breathAt(Sh.SHELL.breathS / 2) - 1) < 1e-9);
  assert.ok(Sh.SHELL.breathS >= 0.3, 'a change takes 0.3 s or longer');
  // nothing jumps: the breath's step over a 72 Hz frame is small
  let jump = 0;
  for (let s = 0; s < Sh.SHELL.breathS; s += 1 / 72) jump = Math.max(jump, Math.abs(Sh.breathAt(s + 1 / 72) - Sh.breathAt(s)));
  assert.ok(jump < 0.2, 'largest step ' + jump);
});

test('the shell reads no texture, keeps the instanced arrays index.js writes, and clears empty slots off the view', () => {
  for (const a of ['aBub', 'aLook', 'aTint', 'aAnim', 'aHit']) assert.ok(Sh.SHELL_VERT.includes('attribute vec') && Sh.SHELL_VERT.includes(a), a);
  assert.ok(!Sh.SHELL_FRAG.includes('texture2D'), 'no texture read in the film');
  assert.ok(!/\bhalf\b/.test(Sh.SHELL_FRAG), 'no reserved word');
  assert.ok(Sh.SHELL_VERT.includes('vec4(2.0, 2.0, 2.0, 1.0)'));
  assert.ok(!Co.CORE_FRAG.includes('texture2D'), 'no texture read in the objects');
});

test('the objects: five parts built from geometry, a small budget of triangles each, one buffer', () => {
  const parts = Co.coreParts(THREE);
  const merged = Co.mergeParts(parts);
  for (const p of Object.values(Co.PART)) assert.ok(merged.perPart[p] > 0, 'part ' + p);
  assert.ok(merged.triangles <= 1000, 'the merged objects: ' + merged.triangles + ' triangles an instance');
  // each fits a ball of radius about 1 (the shell's film holds it at CORE.sizeK)
  let rMax = 0;
  for (let i = 0; i < merged.count; i++) {
    if (merged.part[i] === Co.PART.ring) continue;
    rMax = Math.max(rMax, Math.hypot(merged.position[i * 3], merged.position[i * 3 + 1], merged.position[i * 3 + 2]));
  }
  assert.ok(rMax <= 1.2, 'largest reach ' + rMax);
  for (const { geo } of parts) geo.dispose();
});

test('the pop ring swells and fades out, smaller in low motion', () => {
  const a = Co.ringLook(0.05, 1), b = Co.ringLook(0.6, 1), c = Co.ringLook(1, 1);
  assert.ok(a.scale < b.scale && b.scale <= c.scale);
  assert.equal(c.alpha, 0);
  assert.ok(Co.ringLook(0.6, 0.5).scale < b.scale);
});

test('3d: the bubbles wear the shell, carry one object each in their kind, and the objects are one draw', () => {
  const { cut, kit, cards } = kitOf('3d');
  assert.equal(kit.bubbleMode, '3d');
  assert.equal(kit.mesh.material.name, 'cut-bubble-shell');
  assert.ok(kit.cores && kit.mesh.children.includes(kit.cores.mesh), 'the objects ride with the bubbles mesh');
  const list = four();
  liveList(cut, list);
  write(kit, list, 0.016); kit.solid.fill(cards);
  const geo = kit.cores.mesh.geometry;
  assert.equal(geo.instanceCount, 4, 'one object for each live bubble');
  const B = geo.getAttribute('aCoreB').array;
  const parts = new Set(); for (let i = 0; i < 4; i++) parts.add(B[i * 4]);
  assert.equal(parts.size, 4, 'four kinds, four parts');
  // the birth clock runs in the shader (uClock less the birth time the array holds), the array stays put
  const an = kit.mesh.geometry.getAttribute('aAnim').array;
  const born = an[0];
  write(kit, list, 0.08); kit.solid.fill(cards);
  const U = kit.mesh.material.uniforms;
  assert.equal(an[0], born, 'the birth time is written once');
  assert.ok(U.uClock.value - an[0] > 0.06 && U.uClock.value - an[0] < 0.1, 'its age ' + (U.uClock.value - an[0]));
  assert.equal(an[2], 0, 'no tear before a hit');
  // the turn moves through the shader's clock, the phase in the array stays put
  const before = B[2], spin0 = kit.cores.spin;
  write(kit, list, 0.1); kit.solid.fill(cards);
  assert.equal(geo.getAttribute('aCoreB').array[2], before);
  assert.ok(kit.cores.spin > spin0);
  kit.dispose();
});

test('uploads: an instance array is flagged only when a value in it changed (PERF finding)', () => {
  const { cut, kit, cards } = kitOf('3d');
  const list = four();
  liveList(cut, list);
  write(kit, list, 0.016); kit.solid.fill(cards);
  write(kit, list, 0.016); kit.solid.fill(cards);
  const g = kit.mesh.geometry;
  const names = ['aLook', 'aTint', 'aLabel', 'aAnim', 'aHit'];
  const v0 = names.map((n) => g.getAttribute(n).version);
  const c0 = ['aCoreA', 'aCoreB', 'aCoreC'].map((n) => kit.cores.mesh.geometry.getAttribute(n).version);
  for (let i = 0; i < 5; i++) { write(kit, list, 0.016); kit.solid.fill(cards); }
  assert.deepEqual(names.map((n) => g.getAttribute(n).version), v0, 'still bubbles: no look, tint, label or anim upload');
  assert.deepEqual(['aCoreA', 'aCoreB', 'aCoreC'].map((n) => kit.cores.mesh.geometry.getAttribute(n).version), c0, 'still charms: no upload');
  assert.equal(kit.solid.ownsFlags, true, 'index.js leaves these flags to the look');
  // one bubble moves: its charm's place uploads, nothing else
  list[0].x += 0.05;
  write(kit, list, 0.016); kit.solid.fill(cards);
  assert.ok(kit.cores.mesh.geometry.getAttribute('aCoreA').version > c0[0]);
  assert.equal(kit.cores.mesh.geometry.getAttribute('aCoreB').version, c0[1]);
  kit.dispose();
});

test('3d: a hit tears the film from the hit point, lets a ring go (two on a PERFECT) and keeps the droplets', () => {
  const { cut, kit, cards } = kitOf('3d');
  const list = four();
  liveList(cut, list);
  write(kit, list, 0.016); kit.solid.fill(cards);
  const b = list[1];
  cut.emit('pop', { id: 'b1', kind: 'spiral', onBeat: true, point: V(b.x + 0.3, b.y, b.z) });
  write(kit, list, 0.05); kit.solid.fill(cards);
  const g = kit.mesh.geometry;
  const an = g.getAttribute('aAnim').array, hi = g.getAttribute('aHit').array;
  assert.equal(an[1 * 4 + 2], 1, 'the shot bubble tears'); assert.ok(kit.mesh.material.uniforms.uClock.value - an[1 * 4 + 1] >= 0, 'from the hit on');
  assert.ok(hi[1 * 4] > 0.9, 'from the side it was hit on (+x)');
  assert.equal(hi[1 * 4 + 3], 0, 'its object no longer covers the far wall');
  const st = kit.solid.stats();
  assert.equal(st.rings, 2, 'a ring and a gold one on a PERFECT');
  assert.ok(st.dropsLive > 0, 'the droplets fly as before');
  // rings ride the objects' draw: 4 objects (the shot one fading) + the first ring (the gold one starts a moment later)
  assert.ok(kit.cores.mesh.geometry.instanceCount >= 4);
  // the shot bubble's object is gone soon after
  for (let i = 0; i < 6; i++) { write(kit, list, 0.05); kit.solid.fill(cards); }
  assert.equal(kit.solid.stats().cores, 3, 'three objects left');
  // and everything settles: no ring after its life
  for (let i = 0; i < 12; i++) { write(kit, list, 0.05); kit.solid.fill(cards); }
  assert.equal(kit.cores.mesh.geometry.instanceCount, 3);
  kit.dispose();
});

test('flat: no shell, no objects, the pass 22 material as it was', () => {
  const { cut, kit, cards } = kitOf('flat');
  assert.equal(kit.bubbleMode, 'flat');
  assert.notEqual(kit.mesh.material.name, 'cut-bubble-shell');
  assert.equal(kit.cores, undefined);
  assert.equal(kit.mesh.children.length, 0);
  assert.equal(kit.mesh.geometry.getAttribute('aAnim'), undefined);
  const list = four(); liveList(cut, list);
  write(kit, list, 0.016); kit.solid.fill(cards);
  cut.emit('pop', { id: 'b0', kind: 'subliminal', onBeat: false, point: V(list[0].x, list[0].y, list[0].z + 0.4) });
  write(kit, list, 0.05); kit.solid.fill(cards);
  assert.equal(kit.solid.stats().rings, undefined);
  kit.dispose();
});
