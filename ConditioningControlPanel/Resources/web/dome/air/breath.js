/* ============================================================================
 * dome/air/breath.js - the breathing light at the top of the dome (lane B,
 * family `breath`).
 *
 * Three soft additive halos just inside the top of the shell, one wide one at
 * the crown and two smaller ones a little lower to either side, swelling six
 * times a minute (curves.js breathAt, a 10 s sine): brighter and a little wider
 * on the in-breath, never off, never a flash. The side halos lag the crown by
 * under a second, so the swell seems to spread. No post effect: three view-facing
 * quads in one instanced draw with a radial falloff. Brighter with depth, dimmed
 * by 1 - 0.45 * dome.dim, faded out on 'surface'.
 *
 * Wave 5: its core and edge are tones of the preset's palette (tones.js),
 * eased over about a second on setPalette().
 * ==========================================================================*/

import { ROOM } from '../core/state.js';
import { breathAt, depthShare, dimFactor, DIM_K } from './curves.js';
import { tone, easeK, easeColor } from './tones.js';

/** The halos' colours as tones: uniform -> [trance colour, role]. */
export const BREATH_TONES = Object.freeze({ uCore: ['#fff1e6', 'pale'], uEdge: ['#ff8fc8', 'accent'] });

// x, y above the room centre, z, size (m), lag (s)
export const HALOS = Object.freeze([
  [0, 6.35, 0, 3.4, 0],
  [-1.9, 6.0, 0.6, 2.1, 0.6],
  [1.7, 6.05, -0.8, 2.0, 0.9],
]);

/** One halo's brightness and size at time t (s) and depth (pure, tests). */
export function haloAt(t, lag, depth) {
  const b = breathAt(t - lag);
  const d = depthShare(depth);
  return { glow: (0.22 + 0.78 * b) * (0.55 + 0.45 * d), size: 0.86 + 0.22 * b };
}

const VERT = /* glsl */`
attribute vec4 aHalo;    // centre (world group), size
attribute float aGlow;
varying vec2 vUv;
varying float vGlow;
void main() {
  vUv = position.xy;
  vGlow = aGlow;
  vec4 mv = modelViewMatrix * vec4(aHalo.xyz, 1.0);
  mv.xy += position.xy * aHalo.w * 0.5;
  gl_Position = projectionMatrix * mv;
}`;
const FRAG = /* glsl */`
uniform vec3 uCore, uEdge;
uniform float uK;
varying vec2 vUv;
varying float vGlow;
void main() {
  float r2 = dot(vUv, vUv);
  if (r2 > 1.0) discard;
  float core = exp(-r2 * 9.0), wide = exp(-r2 * 2.6) * (1.0 - r2);
  vec3 col = uCore * core * 0.9 + uEdge * wide * 0.45;
  float a = vGlow * uK;
  gl_FragColor = vec4(col * a, a * (core + wide) * 0.5);
  #include <colorspace_fragment>
}`;

export function createBreath({ THREE, palette = null }) {
  const n = HALOS.length;
  const geo = new THREE.InstancedBufferGeometry();
  geo.setAttribute('position', new THREE.Float32BufferAttribute([-1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0], 3));
  geo.setIndex([0, 1, 2, 0, 2, 3]);
  const halo = new Float32Array(n * 4), glow = new Float32Array(n);
  for (let i = 0; i < n; i++) {
    halo[i * 4] = HALOS[i][0]; halo[i * 4 + 1] = ROOM.centreY + HALOS[i][1]; halo[i * 4 + 2] = HALOS[i][2]; halo[i * 4 + 3] = HALOS[i][3];
  }
  const aHalo = new THREE.InstancedBufferAttribute(halo, 4).setUsage(THREE.DynamicDrawUsage);
  const aGlow = new THREE.InstancedBufferAttribute(glow, 1).setUsage(THREE.DynamicDrawUsage);
  geo.setAttribute('aHalo', aHalo);
  geo.setAttribute('aGlow', aGlow);
  geo.instanceCount = n;
  const U = { uK: { value: 0 } };
  const want = {};
  for (const k of Object.keys(BREATH_TONES)) {
    U[k] = { value: new THREE.Color(tone(palette, BREATH_TONES[k][0], BREATH_TONES[k][1])) };
    want[k] = U[k].value.clone();
  }
  function setPalette(pal, instant = false) {
    for (const k of Object.keys(BREATH_TONES)) {
      want[k].set(tone(pal, BREATH_TONES[k][0], BREATH_TONES[k][1]));
      if (instant) U[k].value.copy(want[k]);
    }
  }
  const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true,
    depthTest: true, depthWrite: false, blending: THREE.CustomBlending, blendSrc: THREE.OneFactor, blendDst: THREE.OneFactor });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'dome-breath';
  mesh.frustumCulled = false;
  mesh.renderOrder = 2;
  let fadeNow = 0;

  function update(dt, s) {
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    fadeNow += ((s.fade == null ? 1 : s.fade) - fadeNow) * (1 - Math.exp(-step / 0.6));
    U.uK.value = dimFactor(DIM_K.breath, s.dim) * fadeNow;
    for (let i = 0; i < n; i++) {
      const h = haloAt(s.t, HALOS[i][4], s.depth);
      glow[i] = h.glow;
      halo[i * 4 + 3] = HALOS[i][3] * h.size;
    }
    aHalo.needsUpdate = true;
    aGlow.needsUpdate = true;
    const kc = easeK(step);
    for (const k of Object.keys(want)) easeColor(U[k].value, want[k], kc);
  }
  function dispose() { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mat.dispose(); }
  return { mesh, update, setPalette, uniforms: U, dispose, trianglesPerEye: n * 2, stats: () => ({ glow: Math.round(glow[0] * 100) / 100 }) };
}
