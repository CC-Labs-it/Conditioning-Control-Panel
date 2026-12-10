/* ============================================================================
 * dome/air/mist.js - the mist where the floor meets the shell (lane B, family
 * `mist`).
 *
 * The Expo dome's rose mist (fuzz/ui/expo/dome-atmosphere.js, domeMist()): soft
 * view-facing sheets, each a curl of veil that sways a few decimetres, in one
 * instanced draw. Its shader is carried over nearly line for line; what changes
 * is where the sheets sit and how big they are. Here about a hundred of them
 * stand in a ring just inside the shell, low, where floor, tiles and shell meet,
 * wider than tall, so the horizon is never a hard line, and they are kept thin
 * on screen (the fill rate is the Quest's limit): each sheet is 1.4 to 2.6 m
 * wide and 0.5 to 1.0 m tall at about 6.5 m.
 *
 * Normal alpha blending (the Expo's), depth tested, never depth written. It
 * thickens a little with depth and dims by 1 - 0.5 * dome.dim through its
 * alpha, never by darkening into a grey sheet.
 *
 * Wave 5: its two tints are tones of the preset's palette (tones.js), eased
 * over about a second on setPalette().
 * ==========================================================================*/

import { ROOM } from '../core/state.js';
import { depthShare, dimFactor, DIM_K, motionShare } from './curves.js';
import { toneLinear, easeK, easeColor } from './tones.js';

export const MIST = Object.freeze({ count: 100, rIn: 6.05, rOut: 6.75, yLow: 0.05, yHigh: 0.95 });
/** The mist's two tints (linear numbers, as three.js holds them) and their roles. */
export const MIST_TONES = Object.freeze({ tintA: [[0.5, 0.1, 0.32], 'deep'], tintB: [[1.0, 0.5, 0.74], 'accent'] });

const VERT = /* glsl */`
attribute vec4 cloud;    // x, y, z (world group), seed
uniform float clock;
varying vec2 sheet;
varying float seed, fade;
void main() {
  seed = cloud.w;
  float sway = clock * 0.085 + seed;
  vec3 p = cloud.xyz + vec3(0.42 * sin(sway), 0.08 * cos(sway * 0.7 + seed), 0.42 * cos(sway));
  vec4 eye = modelViewMatrix * vec4(p, 1.0);
  sheet = uv * 2.0 - 1.0;
  fade = smoothstep(0.5, 2.8, -eye.z);
  float size = 1.2 + fract(seed * 0.73) * 1.0;
  eye.xy += position.xy * size * vec2(1.5, 0.6);
  gl_Position = projectionMatrix * eye;
}`;

const FRAG = /* glsl */`
uniform float density, clock;
uniform vec3 tintA, tintB;
varying vec2 sheet;
varying float seed, fade;
void main() {
  float r = dot(sheet, sheet);
  if (r > 1.0) discard;
  vec2 p = sheet * 3.0;
  float t = clock * 0.13 + seed;
  float curl = sin(p.x * 1.8 + sin(p.y * 1.9 + t) + t) * cos(p.y * 1.5 - t * 0.6);
  // softer than the Expo's sheet (its curl reads as rings at this size): the curl only stirs the edge
  float veil = (1.0 - smoothstep(0.0, 1.0, r + 0.07 * curl)) * fade;
  veil *= veil;
  vec3 tint = mix(tintA, tintB, 0.5 + 0.5 * curl);
  gl_FragColor = vec4(tint, density * veil * (0.2 + 0.05 * curl));
  #include <colorspace_fragment>
}`;

/** The sheets' places: a golden-angle ring between rIn and rOut, low, every height used once. Pure (tests). */
export function mistClouds(count = MIST.count) {
  const out = new Float32Array(count * 4);
  for (let i = 0; i < count; i++) {
    const a = i * 2.39996;
    const r = MIST.rIn + (MIST.rOut - MIST.rIn) * (((i * 37) % count) / count);
    const h = ((i * 73) % count) / count;
    out[i * 4] = r * Math.cos(a);
    out[i * 4 + 1] = ROOM.floorY + MIST.yLow + (MIST.yHigh - MIST.yLow) * h * h;
    out[i * 4 + 2] = r * Math.sin(a);
    out[i * 4 + 3] = i * 1.37;
  }
  return out;
}

export function createMist({ THREE, count = MIST.count, palette = null }) {
  const quad = new THREE.PlaneGeometry(1, 1);
  const geo = new THREE.InstancedBufferGeometry().copy(quad);
  quad.dispose();
  geo.setAttribute('cloud', new THREE.InstancedBufferAttribute(mistClouds(count), 4));
  geo.instanceCount = count;
  const U = { clock: { value: 0 }, density: { value: 0 } };
  const want = {};
  for (const k of Object.keys(MIST_TONES)) {
    const [lin, role] = MIST_TONES[k];
    U[k] = { value: new THREE.Color(...toneLinear(palette, lin, role)) };
    want[k] = U[k].value.clone();
  }
  function setPalette(pal, instant = false) {
    for (const k of Object.keys(MIST_TONES)) {
      const [lin, role] = MIST_TONES[k];
      want[k].setRGB(...toneLinear(pal, lin, role));
      if (instant) U[k].value.copy(want[k]);
    }
  }
  const mat = new THREE.ShaderMaterial({ vertexShader: VERT, fragmentShader: FRAG, uniforms: U,
    transparent: true, depthWrite: false, depthTest: true, side: THREE.FrontSide });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'dome-mist';
  mesh.frustumCulled = false;   // placed in the shader
  mesh.renderOrder = 3;
  let fadeNow = 0;

  function update(dt, s) {
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    U.clock.value = (U.clock.value + step * motionShare(s)) % 4096;   // wave 6: the sway at the motion share
    fadeNow += ((s.fade == null ? 1 : s.fade) - fadeNow) * (1 - Math.exp(-step / 0.5));
    U.density.value = (0.85 + 0.35 * depthShare(s.depth)) * dimFactor(DIM_K.mist, s.dim) * fadeNow;
    mesh.visible = U.density.value > 0.004;
    const kc = easeK(step);
    for (const k of Object.keys(want)) easeColor(U[k].value, want[k], kc);
  }
  function dispose() { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mat.dispose(); }
  return { mesh, update, setPalette, dispose, uniforms: U, count, trianglesPerEye: count * 2 };
}
