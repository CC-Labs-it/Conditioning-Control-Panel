/* ============================================================================
 * dome/air/dust.js - the dust of the dome (lane B, family `dust`), a sibling of
 * the DtRH headset dust (dtrh/engine/xr/world/dust.js) for a room that does not
 * fall.
 *
 * The DtRH dust is a cylinder along the fall axis that wraps as the player
 * falls through it; the dome has no fall, so the cloud here is a slow swirl
 * round the room's vertical axis instead. Everything else is that file's craft,
 * reused where it sits (seedMotes is imported, never copied) or carried over
 * from its shader: one instanced draw of small view-facing motes, all the
 * motion in the vertex shader, a head floor (nothing nearer than
 * ROOM.nearClear, faded away below it plus 0.25 m), even thinning by rank, a
 * slow twinkle, additive and dim, depth tested and never depth written, and
 * hands that push the motes aside.
 *
 *   - about 1,500 motes from ROOM.nearClear out to 5 m from the axis, from just
 *     above the floor to 4.2 m, spread evenly in radius so the near space is
 *     full; each turns round the axis at its own slow rate (slower far out);
 *   - both tracked hands part the motes within 0.34 m by up to 0.16 m;
 *   - with depth the dust thickens (55 % of the motes shown at the start, all of
 *     them at depth 1), warms from a cool pearl to amber pink and swirls a
 *     little faster;
 *   - a pop scatters a dozen extra motes from the bubble's own point (the same
 *     draw: 8 scatters of 12 kept after the dust), rising in over 300 ms and
 *     drifting out over about two seconds;
 *   - dims by 1 - 0.5 * dome.dim through its own brightness.
 *
 * dustAt() is the shader's placement written again in JavaScript for the node
 * tests. Nothing here can say how the dust looks or feels inside a headset.
 *
 * Wave 5: its three colours (the cool pearl, the warm deep tone and a pop's
 * motes) are tones of the preset's palette (tones.js), eased over about a
 * second on setPalette().
 * ==========================================================================*/

import { seedMotes } from '../../dtrh/engine/xr/world/dust.js';
import { DUST_ROOM, dustDensity, dustWarmth, depthShare, dimFactor, DIM_K, smooth, motionShare } from './curves.js';
import { tone, easeK, easeColor } from './tones.js';

export const MOTE = Object.freeze({ size: 0.008, minAngle: 0.0022, alpha: 0.5, alphaDeep: 0.66 });
/** The dust's colours as tones: uniform -> [trance colour, role]. */
export const DUST_TONES = Object.freeze({ uCool: ['#e4e2ff', 'soft'], uWarm: ['#ffb08a', 'accent'], uPop: ['#ff8fd0', 'accent'] });

/** The angle a mote has turned through after `swirl` (the accumulated rate, rad at r = 1 m). */
export function swirlAngle(r, swirl) { return swirl * (1.6 / (0.6 + r)); }

/**
 * The shader's placement in JavaScript (tests). seed = [r share, angle, height share, rank]; p = { swirl, head, near,
 * density }. Returns { x, y, z, alpha } in the world group.
 */
export function dustAt(seed, p) {
  const r = DUST_ROOM.rMin + (DUST_ROOM.rMax - DUST_ROOM.rMin) * seed[0];
  const a = seed[1] + swirlAngle(r, p.swirl || 0);
  let x = r * Math.cos(a), z = r * Math.sin(a);
  let y = DUST_ROOM.yLow + (DUST_ROOM.yHigh - DUST_ROOM.yLow) * seed[2];
  let alpha = 1;
  const h = p.head || { x: 0, y: 1.2, z: 0 };
  const near = p.near == null ? DUST_ROOM.rMin : p.near;
  let dx = x - h.x, dy = y - h.y, dz = z - h.z;
  const L = Math.hypot(dx, dy, dz);
  if (L < near) {
    const k = L > 1e-4 ? near / L : 0;
    if (k) { x = h.x + dx * k; y = h.y + dy * k; z = h.z + dz * k; } else { x = h.x + near; y = h.y; z = h.z; }
  }
  dx = x - h.x; dy = y - h.y; dz = z - h.z;
  alpha *= smooth(near, near + 0.25, Math.hypot(dx, dy, dz));
  if (p.density != null) alpha *= 1 - smooth(p.density - 0.05, p.density, seed[3]);
  return { x, y, z, alpha };
}

const VERT = /* glsl */`
attribute vec4 aSeed;    // radius share, angle, height share, rank
attribute vec2 aJit;     // size jitter, twinkle phase
attribute vec4 aBurst;   // a scatter mote: origin (world group) and birth time (s); a dust mote ignores it
attribute float aKind;   // 0 dust, 1 scatter
uniform vec2 uR, uY;
uniform float uSwirl, uDensity, uSize, uMinAng, uAlpha, uNear, uTime, uPushM, uBurstLife, uWob;
uniform vec3 uHead;
uniform vec4 uHandL, uHandR;
varying vec2 vUv;
varying float vA;
varying float vKind;

vec3 pushAside(vec3 p, vec4 hand) {
  if (hand.w <= 0.0) return p;
  vec3 d = p - hand.xyz;
  float l = length(d);
  if (l >= hand.w || l < 1e-4) return p;
  float k = 1.0 - l / hand.w;
  return p + d / l * uPushM * k * k;
}

void main() {
  vec3 p;
  float a = 1.0;
  vKind = aKind;
  if (aKind < 0.5) {
    float r = mix(uR.x, uR.y, aSeed.x);
    float ang = aSeed.y + uSwirl * (1.6 / (0.6 + r));
    float wob = 0.03 * uWob * sin(uTime * 0.31 + aJit.y * 3.0);
    p = vec3((r + wob) * cos(ang), mix(uY.x, uY.y, aSeed.z) + 0.04 * uWob * sin(uTime * 0.23 + aJit.y), (r + wob) * sin(ang));
    a *= 1.0 - smoothstep(uDensity - 0.05, uDensity, aSeed.w);
  } else {
    float age = uTime - aBurst.w;
    if (age < 0.0 || age > uBurstLife) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); vA = 0.0; vUv = vec2(0.0); return; }
    float h = aSeed.z * 2.0 - 1.0;
    float s = sqrt(max(0.0, 1.0 - h * h));
    vec3 dir = vec3(cos(aSeed.y) * s, h, sin(aSeed.y) * s);
    p = aBurst.xyz + dir * (0.14 + 0.4 * aSeed.x) * (1.0 - exp(-age * 2.0)) + vec3(0.0, 0.025 * age, 0.0);
    // in over 300 ms, out over the rest of its life
    a = smoothstep(0.0, 0.3, age) * (1.0 - smoothstep(uBurstLife * 0.35, uBurstLife, age)) * 2.2;
  }
  p = pushAside(p, uHandL);
  p = pushAside(p, uHandR);
  // the head floor: never nearer than uNear, faded away below uNear + 0.25
  vec3 dh = p - uHead;
  float lh = length(dh);
  if (lh < uNear) p = uHead + (lh > 1e-4 ? dh / lh : vec3(1.0, 0.0, 0.0)) * uNear;
  a *= smoothstep(uNear, uNear + 0.25, length(p - uHead));
  a *= 0.78 + 0.22 * sin(uTime * 0.8 + aJit.y);
  vA = a * uAlpha;
  vUv = position.xy;
  if (vA < 0.003) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); return; }   // shown nowhere, costs no fill
  vec4 mv = modelViewMatrix * vec4(p, 1.0);
  float dist = length(mv.xyz);
  float size = max(uSize * aJit.x, dist * uMinAng) * (1.0 + 1.6 * aKind);   // a pop's motes stand out a little
  mv.xy += position.xy * size;
  gl_Position = projectionMatrix * mv;
}`;

const FRAG = /* glsl */`
uniform vec3 uCool, uWarm, uPop;
uniform float uWarmth;
varying vec2 vUv;
varying float vA;
varying float vKind;
void main() {
  float r2 = dot(vUv, vUv);
  float a = exp(-r2 * 3.2) * vA;
  vec3 col = mix(mix(uCool, uWarm, uWarmth), uPop, vKind * 0.7);
  gl_FragColor = vec4(col * a, a);
  #include <colorspace_fragment>
}`;

/**
 * createDust({ THREE, count, rand }) -> { mesh, update(dt, s), scatter(point, nowS), setHands(left, right), dispose, stats }
 * s = { depth, dim, fade, head (Vector3, world group), t (s) }.
 */
export function createDust({ THREE, count = DUST_ROOM.count, rand = Math.random, palette = null }) {
  const n = Math.max(1, count | 0);
  const nb = DUST_ROOM.bursts * DUST_ROOM.perBurst;
  const total = n + nb;
  const geo = new THREE.InstancedBufferGeometry();
  geo.setAttribute('position', new THREE.Float32BufferAttribute([-1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0], 3));
  geo.setIndex([0, 1, 2, 0, 2, 3]);
  const { seeds, jit } = seedMotes(total, rand);
  const kind = new Float32Array(total);
  for (let i = n; i < total; i++) kind[i] = 1;
  const burst = new Float32Array(total * 4);
  for (let i = 0; i < total; i++) burst[i * 4 + 3] = -1e6;   // long dead
  const burstAttr = new THREE.InstancedBufferAttribute(burst, 4);
  burstAttr.setUsage(THREE.DynamicDrawUsage);
  geo.setAttribute('aSeed', new THREE.InstancedBufferAttribute(seeds, 4));
  geo.setAttribute('aJit', new THREE.InstancedBufferAttribute(jit, 2));
  geo.setAttribute('aKind', new THREE.InstancedBufferAttribute(kind, 1));
  geo.setAttribute('aBurst', burstAttr);
  geo.instanceCount = total;
  const U = {
    uR: { value: new THREE.Vector2(DUST_ROOM.rMin, DUST_ROOM.rMax) },
    uY: { value: new THREE.Vector2(DUST_ROOM.yLow, DUST_ROOM.yHigh) },
    uSwirl: { value: 0 }, uDensity: { value: dustDensity(0) }, uSize: { value: MOTE.size }, uMinAng: { value: MOTE.minAngle },
    uAlpha: { value: 0 }, uNear: { value: DUST_ROOM.rMin }, uTime: { value: 0 }, uPushM: { value: DUST_ROOM.pushM },
    uBurstLife: { value: DUST_ROOM.burstLifeS },
    uHead: { value: new THREE.Vector3(0, 1.2, 0) },
    uHandL: { value: new THREE.Vector4(0, 0, 0, 0) }, uHandR: { value: new THREE.Vector4(0, 0, 0, 0) },
    uWarmth: { value: 0 },
    uWob: { value: 1 },
  };
  const want = {};
  for (const k of Object.keys(DUST_TONES)) {
    U[k] = { value: new THREE.Color(tone(palette, DUST_TONES[k][0], DUST_TONES[k][1])) };
    want[k] = U[k].value.clone();
  }
  function setPalette(pal, instant = false) {
    for (const k of Object.keys(DUST_TONES)) {
      want[k].set(tone(pal, DUST_TONES[k][0], DUST_TONES[k][1]));
      if (instant) U[k].value.copy(want[k]);
    }
  }
  const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG,
    transparent: true, depthTest: true, depthWrite: false, blending: THREE.CustomBlending,
    blendSrc: THREE.OneFactor, blendDst: THREE.OneFactor });   // additive, premultiplied
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'dome-dust';
  mesh.frustumCulled = false;   // placed in the shader
  mesh.renderOrder = 4;

  let swirl = 0, alphaNow = 0, cursor = 0, scatters = 0;

  function update(dt, s) {
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    const k = 1 - Math.exp(-step / 0.5);
    const d = depthShare(s.depth);
    // wave 6: the swirl turns, and the motes wobble, at the motion share (half in low motion); a pop's motes stay
    const mk = motionShare(s);
    swirl += step * mk * (0.045 + 0.02 * d);
    U.uWob.value = mk;
    U.uSwirl.value = swirl % 4096;
    U.uTime.value = s.t;
    U.uDensity.value += (dustDensity(s.depth) - U.uDensity.value) * k;
    U.uWarmth.value += (dustWarmth(s.depth) - U.uWarmth.value) * k;
    const fade = s.fade == null ? 1 : s.fade;
    const aim = (MOTE.alpha + (MOTE.alphaDeep - MOTE.alpha) * d) * dimFactor(DIM_K.dust, s.dim) * fade;
    alphaNow += (aim - alphaNow) * k;
    U.uAlpha.value = alphaNow;
    if (s.head) U.uHead.value.copy(s.head);
    const kc = easeK(step);
    for (const c of Object.keys(want)) easeColor(U[c].value, want[c], kc);
  }

  /** A pop's dozen motes from `point` (world group), born at nowS (the same clock as update's s.t). */
  function scatter(point, nowS) {
    const b = cursor++ % DUST_ROOM.bursts;
    const start = n + b * DUST_ROOM.perBurst;
    for (let j = 0; j < DUST_ROOM.perBurst; j++) {
      const i = (start + j) * 4;
      burst[i] = point.x; burst[i + 1] = point.y; burst[i + 2] = point.z; burst[i + 3] = nowS;
    }
    burstAttr.clearUpdateRanges();
    burstAttr.addUpdateRange(start * 4, DUST_ROOM.perBurst * 4);
    burstAttr.needsUpdate = true;
    scatters++;
  }

  /** Hand points in the world group (Vector3 or null when untracked). */
  function setHands(left, right) {
    const put = (u4, p) => { if (p) u4.set(p.x, p.y, p.z, DUST_ROOM.handR); else u4.w = 0; };
    put(U.uHandL.value, left);
    put(U.uHandR.value, right);
  }

  function dispose() {
    if (mesh.parent) mesh.parent.remove(mesh);
    geo.dispose();
    mat.dispose();
  }

  return {
    mesh, update, scatter, setHands, setPalette, dispose, uniforms: U,
    count: n, total, trianglesPerEye: total * 2,
    stats: () => ({ motes: n, shown: Math.round(n * U.uDensity.value), warmth: Math.round(U.uWarmth.value * 100) / 100, scatters,
      handL: U.uHandL.value.w > 0, handR: U.uHandR.value.w > 0 }),
  };
}
