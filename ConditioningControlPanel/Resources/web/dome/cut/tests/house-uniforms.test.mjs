// Lane HOUSE (round 9): the shaders the room's cues touch, built with the real three.js in node and run for frames with
// the steam linked (haze/bus.js), so a uniform set in a frame or named in the GLSL but missing from the uniforms object
// fails here and never again only on the served page (the director's catch at 4a78b87d60: the light shell's uPink and
// uGlow). Every ShaderMaterial of the light shell, the picture, the steam, the shafts and the seams is checked: each
// uniform its GLSL declares is in its uniforms object.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { createLights } = await import('../sync/lights.js');
const { createHeart } = await import('../sync/heart.js');
const { createSteam } = await import('../haze/steam.js');
const { createShafts } = await import('../haze/shafts.js');
const { createSeamDraw } = await import('../show/boltDraw.js');
const { puffHomes } = await import('../haze/field.js');
const { createLightPlay } = await import('../haze/light.js');
const { hazeBus, heartPoint } = await import('../haze/bus.js');

/** The uniform names a GLSL source declares (uniform <type> a, b[3], c;), less three.js's own built-ins. */
const BUILT_IN = new Set(['modelMatrix', 'modelViewMatrix', 'projectionMatrix', 'viewMatrix', 'normalMatrix', 'cameraPosition', 'isOrthographic']);
function declared(src) {
  const out = new Set();
  for (const m of String(src).matchAll(/uniform\s+\w+\s+([^;]+);/g)) {
    for (const part of m[1].split(',')) { const name = part.trim().replace(/\[.*$/, ''); if (name && !BUILT_IN.has(name)) out.add(name); }
  }
  return out;
}
function checkMaterials(root, label) {
  let n = 0;
  root.traverse((o) => {
    const m = o.material;
    if (!m || !m.isShaderMaterial) return;
    n++;
    for (const name of declared(m.vertexShader + '\n' + m.fragmentShader)) {
      assert.ok(m.uniforms[name] && 'value' in m.uniforms[name], `${label} ${o.name}: uniform ${name} is in the GLSL but not in its uniforms object`);
    }
  });
  return n;
}

const drive = { k: 1, amb: 0.5, shimmer: 0.3, flow: 0.2, waveR: 0.4, waveA: 0.3, beat: 0.5, heat: 0.5, ringR: 0.4, ringA: 0.5, glow: 0.6, swell: 0.2, fog: 0.8, puffs: 1 };

test('the light shell runs its frames with the steam linked and the cues on, and every uniform it names exists', () => {
  const field = new THREE.Group(), world = new THREE.Group();
  const lights = createLights({ THREE, field, world, room: { floorRadius: 6, floorY: -1.2 } });
  const play = createLightPlay();
  play.room({ pink: 1, swell: 1, glow: 1 });
  for (let i = 0; i < 30; i++) {
    play.step(1 / 60, { bass: 0.5, level: 0.5 }, { playing: true });
    hazeBus.light = play.L; hazeBus.tick++;
    lights.frame(1 / 60, drive, 1);
  }
  assert.ok(lights.uniforms.uPink.value > 0.1 && lights.uniforms.uGlow.value > 0.1, 'the cues reach the shell');
  assert.equal(lights.meshes[0].visible, true, 'a pink or glow alone lights the shell');
  assert.ok(checkMaterials(field, 'lights') + checkMaterials(world, 'lights') >= 2);
  hazeBus.light = null;
  lights.dispose();
});

test('the picture with its drain and melt, the steam and the shafts with the cues, and the seams: every uniform exists', () => {
  const field = new THREE.Group();
  const heart = createHeart({ THREE, parent: field });
  heart.setCue(0.45, 0.8);
  heart.frame(1 / 60, drive, 1);
  assert.deepEqual(heart.cue, { soften: 0.45, melt: 0.8 });
  const steam = createSteam({ THREE, parent: field, homes: puffHomes(60) });
  const shafts = createShafts({ THREE, parent: field });
  const play = createLightPlay();
  play.room({ pink: 1, swell: 1, glow: 1 });
  const heartP = heartPoint(hazeBus.heart, { x: 0, y: 0, z: 0 });
  for (let i = 0; i < 30; i++) {
    const L = play.step(1 / 60, { bass: 0.4 }, { playing: true });
    const s = { time: i / 60, motion: 1, light: L, heart: hazeBus.heart, heartP, video: hazeBus.video, parts: new Float32Array(11 * 4), on: 1 };
    steam.frame(1 / 60, s);
    shafts.frame(1 / 60, s);
  }
  assert.ok(steam.uniforms.uPink.value > 0.5 && steam.uniforms.uSwell.value > 0.5 && steam.uniforms.uGlow.value > 0.5);
  const seams = createSeamDraw({ THREE, parent: field });
  assert.ok(checkMaterials(field, 'field') >= 5, 'the picture, its steam, the steam field, the shafts and the seams');
  heart.dispose(); steam.dispose(); shafts.dispose(); seams.dispose();
});
