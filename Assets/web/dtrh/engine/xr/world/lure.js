/* ============================================================================
 * engine/xr/world/lure.js - the warm light at the vanishing point (VR wave 9,
 * lane P, family `lure`). Headset only: loaded by engine/xr/world/index.js,
 * which the desktop app never reaches.
 *
 * A small warm light far ahead on the tube's centreline, the thing to stare
 * into. Three additive halo quads (a bright core, a soft inner glow and a wide
 * faint haze) in ONE instanced draw, billboarded in the vertex shader, no
 * post-processing. It sits on the spine itself (layout.pointAt, no allocation)
 * 40 m down the fall on a straight and closer in a tight bend (the farthest of
 * LURE.aheads whose line of sight stays near the centreline, eased so it glides
 * rather than jumps), so it stays centred down the bore through every bend and
 * never slips behind the wall, and it swells and eases about six times a minute (a 10 s breath,
 * a smooth cosine: far under any flash rule). It is depth tested against the
 * ribs and the wall, so a rib passing in front of it reads as nearer.
 *
 * In and out: it fades in over LURE.inS when the session starts and fades out
 * over LURE.outS during a vein dive or while a junction chamber stands between
 * the player and it, and back in after.
 *
 * Its colour leans the live tunnel line colour (a shared uniform) toward a warm
 * white, so it belongs to whatever biome the chamber wears.
 * ==========================================================================*/

export const LURE = Object.freeze({
  ahead: 40,           // m down the fall on a straight: past the near flow, short of the fog's full haze
  aheads: Object.freeze([40, 36, 32, 28, 24]),   // the distances tried, farthest first, when the tube bends
  maxSag: 4.0,         // m: the farthest distance whose line of sight stays this close to the centreline wins
                       // (the spine sags up to 7 m off a 36 m chord in its tightest bends, about 3 m off a 24 m one)
  aheadEaseS: 1.5,     // s: the light glides between those distances, never jumps
  periodS: 10,         // s per breath: six a minute
  swell: 0.14,         // size swing over a breath
  inS: 1.6,            // s to fade in
  outS: 0.6,           // s to fade out (the comfort floor is 0.3)
  halos: Object.freeze([
    // size (m), alpha, warmth (0 = the line colour, 1 = warm white), breath share
    Object.freeze([0.55, 1.0, 0.9, 0.6]),
    Object.freeze([2.0, 0.42, 0.65, 1.0]),
    Object.freeze([5.0, 0.1, 0.35, 0.8]),
  ]),
});

/** How far the spine bows away from the straight line between depth d and d + a, measured at the middle of the
 *  stretch (layout.pointAt, scratch vectors a, b, c; no allocation). */
export function sagAt(layout, d, a, va, vb, vc) {
  const loop = layout.loopDepth || layout.totalDepth || 1000;
  layout.pointAt(d / loop, va);
  layout.pointAt((d + a) / loop, vb);
  layout.pointAt((d + a / 2) / loop, vc);
  // distance from vc to the line va-vb
  const bx = vb.x - va.x, by = vb.y - va.y, bz = vb.z - va.z;
  const cx = vc.x - va.x, cy = vc.y - va.y, cz = vc.z - va.z;
  const bb = bx * bx + by * by + bz * bz;
  const t = bb > 1e-9 ? (cx * bx + cy * by + cz * bz) / bb : 0;
  return Math.hypot(cx - bx * t, cy - by * t, cz - bz * t);
}

/** The farthest of LURE.aheads whose line of sight from depth d stays within maxSag of the centreline. */
export function aheadFor(layout, d, va, vb, vc) {
  for (const a of LURE.aheads) if (sagAt(layout, d, a, va, vb, vc) <= LURE.maxSag) return a;
  return LURE.aheads[LURE.aheads.length - 1];
}

/** The breath at time t (s): 0 at rest, 1 at the full swell; a smooth cosine, one cycle per periodS. */
export function breathAt(t, periodS = LURE.periodS) {
  return 0.5 - 0.5 * Math.cos((2 * Math.PI * (Number(t) || 0)) / periodS);
}

const VERT = `
  attribute vec4 aHalo;   // size, alpha, warmth, breath share
  uniform vec3 uCenter;
  uniform float uBreath, uFade, uSwell;
  varying vec2 vUv;
  varying float vA;
  varying float vWarm;
  void main() {
    vec4 mv = viewMatrix * vec4(uCenter, 1.0);
    float b = uBreath * aHalo.w;
    float size = aHalo.x * (1.0 + uSwell * (b - 0.5) * 2.0);
    mv.xy += position.xy * size;
    vUv = position.xy;
    vA = aHalo.y * uFade * uFade * (3.0 - 2.0 * uFade) * (0.82 + 0.18 * b);
    vWarm = aHalo.z;
    gl_Position = projectionMatrix * mv;
  }`;

const FRAG = `
  uniform vec3 uLineColor;
  varying vec2 vUv;
  varying float vA;
  varying float vWarm;
  void main() {
    float r = length(vUv);
    float a = vA * pow(max(0.0, 1.0 - r), 2.4);
    vec3 col = mix(uLineColor, vec3(1.0, 0.86, 0.68), vWarm);
    gl_FragColor = vec4(col, a);
  }`;

/**
 * Build the lure. layout = the live tube layout; uniforms = the tunnel material's (the line colour is shared).
 * Returns { mesh, update(depth, dt, t, hidden), dispose, stats }.
 */
export function createLure({ THREE, layout, uniforms }) {
  const geo = new THREE.InstancedBufferGeometry();
  geo.setAttribute('position', new THREE.Float32BufferAttribute([-1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0], 3));
  geo.setIndex([0, 1, 2, 0, 2, 3]);
  const halo = new Float32Array(LURE.halos.length * 4);
  LURE.halos.forEach((h, i) => halo.set(h, i * 4));
  geo.setAttribute('aHalo', new THREE.InstancedBufferAttribute(halo, 4));
  geo.instanceCount = LURE.halos.length;
  const u = uniforms || {};
  const U = {
    uCenter: { value: new THREE.Vector3() },
    uBreath: { value: 0 },
    uFade: { value: 0 },
    uSwell: { value: LURE.swell },
    uLineColor: u.uLineColor || { value: new THREE.Color(0xff69b4) },
  };
  const mat = new THREE.ShaderMaterial({
    uniforms: U, vertexShader: VERT, fragmentShader: FRAG,
    transparent: true, depthTest: true, depthWrite: false, blending: THREE.AdditiveBlending,
  });
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'xr-lure';
  mesh.frustumCulled = false;
  mesh.renderOrder = 3;

  const va = new THREE.Vector3(), vb = new THREE.Vector3(), vc = new THREE.Vector3();
  let aheadNow = null;

  /** depth = the fall depth; hidden = fade it out (a vein dive, a junction chamber ahead). */
  function update(depth, dt, t, hidden) {
    const loop = layout.loopDepth || layout.totalDepth || 1000;
    const d = Number(depth) || 0;
    const want = aheadFor(layout, d, va, vb, vc);
    aheadNow = aheadNow == null ? want : aheadNow + (want - aheadNow) * Math.min(1, dt / (LURE.aheadEaseS / 3));
    layout.pointAt((d + aheadNow) / loop, U.uCenter.value);
    U.uBreath.value = breathAt(t);
    const f = U.uFade.value;
    U.uFade.value = hidden ? Math.max(0, f - dt / LURE.outS) : Math.min(1, f + dt / LURE.inS);
  }

  function dispose() {
    if (mesh.parent) mesh.parent.remove(mesh);
    geo.dispose();
    mat.dispose();
  }

  return {
    mesh, update, dispose,
    trianglesPerEye: LURE.halos.length * 2,
    uniforms: U,
    ahead: () => aheadNow,
    stats: () => ({ fade: Math.round(U.uFade.value * 100) / 100, breath: Math.round(U.uBreath.value * 100) / 100,
      ahead: aheadNow == null ? null : Math.round(aheadNow * 10) / 10 }),
  };
}
