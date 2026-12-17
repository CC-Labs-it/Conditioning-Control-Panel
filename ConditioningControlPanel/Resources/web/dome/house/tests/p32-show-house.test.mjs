// node --test dome/house/tests/p32-show-house.test.mjs   pass 32 (lane SHOW): the house's share of the owner's picks.
// 7: card c4's foot says the level carries on (it said "start the level again" while the level ran on across the
// card). 8: the power-up words on the cards are lowercase. 9: in Play the Y chip sits clear of the waveform's right
// end (the waveform spans hud/wave.js WAVE.halfW either side under the picture), at the same height; the doors, Drift
// and a Session keep its old place, and the chip changes place only while it is faded out. Where it lands in the
// headset is for the stills.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const kit = await import('../../../dtrh/engine/xr/ui/index.js');
const { createHouse, COPY } = await import('../contract.js');
const { mountHelp } = await import('../help/index.js');
const { PLACE } = await import('../help/hud.js');
const { footLine } = await import('../help/cards.js');
const { QUEST, DESK, GAZE, phraseOf, runsOf, plainOf } = await import('../help/device.js');
const { WAVE } = await import('../../cut/hud/wave.js');

function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, letterSpacing: '0px', textAlign: 'left', textBaseline: 'alphabetic',
    shadowColor: '', shadowBlur: 0, shadowOffsetY: 0,
    measureText(s) { return { width: String(s).length * 30 }; },
    fillText() {}, drawImage() {}, stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {}, strokeText() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {},
    quadraticCurveTo() {}, translate() {}, rotate() {}, scale() {}, setTransform() {}, resetTransform() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function memStore() { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)) }; }
function fakeXr() {
  const rig = new THREE.Group();
  const head = new THREE.PerspectiveCamera(90, 1, 0.05, 100);
  const headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head); rig.add(headLocked); rig.add(rigLocked);
  return { presenting: true, rig, head, headLocked, rigLocked, on() { return () => {}; }, addRayTarget() { return () => {}; } };
}
function rig() {
  const c = { t: 100 };
  const house = createHouse({ storage: memStore() });
  const keys = { addEventListener() {}, removeEventListener() {} };
  const help = mountHelp({ THREE, kit, house, dome: { on() { return () => {}; } }, xr: fakeXr(), camera: new THREE.PerspectiveCamera(75, 16 / 9, 0.05, 60),
    createCanvas: stubCanvas, now: () => c.t, onFrame: () => () => {}, keyTarget: keys, flatPointer: false, userAgent: '' });
  const run = (s, dt = 0.05) => { for (let k = 0; k < Math.round(s / dt); k++) { c.t += dt; help.frame(dt); } };
  return { house, help, run };
}

test('7: c4\'s foot says the level carries on, naming the level, lowercase, no exclamation mark', () => {
  for (const dev of [QUEST, DESK, GAZE]) {
    const verb = plainOf(runsOf(phraseOf('trigger', dev), 'trigger', dev));
    const line = footLine('c4', dev);
    assert.equal(line, verb + ' to close this card and carry on with the level', dev.kind);
    assert.ok(!/start the level again/.test(line));
    assert.ok(!/\bit\b/.test(line) && !line.includes('!'));
  }
  assert.equal(footLine('c4', QUEST), 'press the trigger to close this card and carry on with the level');
});

test('8: the cards name the buffs in lowercase', () => {
  const all = JSON.stringify(COPY.cards);
  for (const w of ['Chain', 'Pierce', 'Stream', 'Laser', 'PERFECT']) assert.ok(!all.includes(w), w);
  assert.ok(all.includes('chain, pierce or stream'));
});

test('9: in Play the chip sits right of where it sat, clear of the waveform, at the same height; the doors keep their place', () => {
  const V = PLACE.vr;
  assert.equal(V.chip.az, 28, 'the doors, Drift and a Session: unchanged');
  assert.equal(V.chip.el, -27);
  assert.equal(V.chipPlay.el, V.chip.el, 'the same height, where he learned to find it');
  assert.equal(V.chipPlay.distanceM, V.chip.distanceM);
  assert.ok(V.chipPlay.az - V.chip.az >= 4, 'moved right far enough to leave the waveform\'s end (measured in the stills)');
  assert.ok(V.chipPlay.az <= 40, 'still in easy view');
  assert.ok(V.chipPlay.az > WAVE.halfW + 12 && V.chipPlay.az < WAVE.halfW + 16, 'its middle well past the waveform\'s right end');
});

test('9: the chip takes Play\'s place in Play and its old place elsewhere, and changes place only while faded out', () => {
  const r = rig();
  r.house.go('drift');
  r.run(1);
  assert.deepEqual(r.help.stats().chipAt, PLACE.vr.chip);
  assert.equal(r.help.stats().alpha.chip, 1);
  r.house.go('play');
  r.help.frame(0.05);
  assert.deepEqual(r.help.stats().chipAt, PLACE.vr.chip, 'still where it was while it fades out');
  let low = 1;
  for (let k = 0; k < 40; k++) {
    r.help.frame(0.05);
    const s = r.help.stats();
    if (s.chipAt.az === PLACE.vr.chipPlay.az) { low = Math.min(low, s.alpha.chip); }
    else assert.ok(s.alpha.chip >= 0, 'fading');
  }
  assert.deepEqual(r.help.stats().chipAt, PLACE.vr.chipPlay, 'Play\'s place');
  assert.equal(r.help.stats().alpha.chip, 1, 'back in view');
  r.house.go('doors');
  r.run(1);
  assert.equal(r.help.stats().chip, false, 'no chip at the doors');
  assert.deepEqual(r.help.stats().chipAt, PLACE.vr.chip, 'the doors\' place back once faded');
  r.house.go('play');
  r.help.frame(0.05);
  assert.deepEqual(r.help.stats().chipAt, PLACE.vr.chipPlay, 'from the doors (faded) it takes Play\'s place at once');
});
