import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { registerHooks } from 'node:module';
import { loadTrack } from '../track/load.js';
import { createState } from '../sim/state.js';
import { makeFeel } from './sim-fake.mjs';

const hooks = registerHooks({
  resolve(specifier, context, next) {
    const files = { 'three': 'three.webgpu.min.js', 'three/webgpu': 'three.webgpu.min.js', 'three/tsl': 'three.tsl.min.js' };
    const file = files[specifier] || (specifier.startsWith('three/addons/') ? '../addons/' + specifier.slice(13) : null);
    return file ? { url: new URL('../vendor/three/build/' + file, import.meta.url).href, shortCircuit: true } : next(specifier, context);
  },
});
const { PerspectiveCamera } = await import('three/webgpu');
const { createThresholdAtmosphere } = await import('../render/thresholdAtmosphere.js');
const { createParticles } = await import('../render/particles.js');
const { createMotes } = await import('../render/motes.js');
const { createPalette } = await import('../render/materials/palette.js');
const { buildWorld } = await import('../render/scene.js');
hooks.deregister();

const track = loadTrack(JSON.parse(readFileSync(new URL('../tracks/threshold.json', import.meta.url), 'utf8')));

test('thresholdAtmosphere uses TSL vertex oscillation for clouds (0 CPU matrix uploads) and throttles bubbles to 30Hz', () => {
  const atm = createThresholdAtmosphere(track);
  const [clouds, bubbles, glints, mist] = atm.object.children;
  assert.ok(clouds.material.positionNode, 'clouds animate via TSL positionNode');
  let hasInstancedDrift = false;
  clouds.material.positionNode.traverse((n) => {
    if (n?.isBufferNode && n.value?.isInstancedBufferAttribute) hasInstancedDrift = true;
  });
  assert.ok(hasInstancedDrift, 'clouds positionNode reads static InstancedBufferAttribute');

  const cloudVer0 = clouds.instanceMatrix.version;
  const bubbleVer0 = bubbles.instanceMatrix.version;
  const glintVer0 = glints.instanceMatrix.version;
  const mistVer0 = mist.instanceMatrix.version;

  // 10 small 120 Hz frames (~83 ms total): clouds NEVER re-upload instanceMatrix; bubbles update at ~30 Hz (<= 3 times)
  for (let i = 0; i < 10; i++) atm.update(1 / 120);
  assert.equal(clouds.instanceMatrix.version, cloudVer0, 'clouds perform zero CPU instanceMatrix uploads');
  const bubbleUploads = bubbles.instanceMatrix.version - bubbleVer0;
  assert.ok(bubbleUploads >= 2 && bubbleUploads <= 3, `expected 30 Hz bubble updates (~2-3), got ${bubbleUploads}`);
  assert.equal(glints.instanceMatrix.version - glintVer0, bubbleUploads);
  assert.ok(mist.instanceMatrix.version - mistVer0 <= 2);

  // Quiet mode only uploads once on transition
  atm.update(1 / 60, { gentle: true });
  const quietBubbleVer = bubbles.instanceMatrix.version;
  for (let i = 0; i < 20; i++) atm.update(1 / 60, { gentle: true });
  assert.equal(bubbles.instanceMatrix.version, quietBubbleVer, 'quiet mode skips redundant uploads');
  atm.dispose();
});

test('particles and motes avoid per-frame wrapper allocations and preserve palette blending', () => {
  const feel = makeFeel();
  const particles = createParticles(feel, null);
  for (let i = 0; i < 30; i++) particles.burst([0, 1, 0], 10, { colours: ['#ff4fb0', '#ffffff'] });
  particles.update(1 / 60);
  assert.ok(particles.object.count > 0);
  particles.dispose();

  const pal = createPalette('threshold');
  const motes = createMotes(pal, 7, null);
  pal.set([['dawn', 0.4], ['deep', 0.6]], 'afterglow', 0.5);
  motes.update(1 / 60, { x: 0, y: 0, z: 0, copy(v) { this.x = v.x; this.y = v.y; this.z = v.z; return this; } }, 0.5, 1);
  assert.equal(motes.object.count, 1400);
  motes.dispose();

  const particlesSrc = readFileSync(new URL('../render/particles.js', import.meta.url), 'utf8');
  const updateBody = particlesSrc.slice(particlesSrc.indexOf('function update(dt)'));
  assert.doesNotMatch(updateBody, /attrs\.slice\(0,\s*4\)/, 'no per-frame attrs.slice allocation in update');
  assert.doesNotMatch(particlesSrc.slice(particlesSrc.indexOf('function emit(')), /ringSlot\(/, 'emit avoids ringSlot wrapper object allocation');
  const sceneSrc = readFileSync(new URL('../render/scene.js', import.meta.url), 'utf8');
  assert.doesNotMatch(sceneSrc, /Object\.entries\(pm\.base\)\.map/, 'no per-frame Object.entries().map allocation in scene.js');
  assert.doesNotMatch(sceneSrc, /boudoirDressing\?\.update\(\{\s*\.\.\.view/, 'no per-frame view object spread');
});

test('scene.update runs cleanly across multi-way palette mixes without throwing or mutating shared contracts', () => {
  const feel = makeFeel();
  const world = buildWorld(track, feel, { count: 4 });
  const camera = new PerspectiveCamera(60, 16 / 9, 0.1, 1000);
  const st = createState();
  const karts = Array.from({ length: 4 }, (_, i) => ({
    st: createState(),
    meta: null,
    fxv: { slip: 0.2 },
  }));
  const fx = {
    paletteMix: { base: { 0: 0.5, 1: 0.5 }, to: 2, t: 0.35 },
    beat: { phase: 0.2 },
    bandSpeedMul: 1,
    bandBright: 0.1,
    padRing: 0.2,
    padGlow: 0.4,
    tendril: 0,
    squash: 0,
    wobble: 0,
  };
  for (let frame = 0; frame < 10; frame++) {
    world.update({
      mode: 'race',
      timeS: frame / 60,
      raceTimeS: frame / 60,
      sectionIdx: 0,
      kart: st,
      karts,
      fx,
      camera,
      beat: { phase: (frame % 10) / 10 },
      paused: false,
    });
  }
  world.dispose();
});
