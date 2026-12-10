/* ============================================================================
 * dome/air/floor.js - the floor of the dome (lane B, family `floor`, option
 * `floor`: weave | well | rings).
 *
 * The Expo dome weaves the Loom spiral into its floor through onBeforeCompile
 * on a GLB (fuzz/ui/expo/dome-effects.js, weave()). That cannot be reused as it
 * stands (it is hard-wired to the Expo model), so this is the same idea rebuilt
 * on a disc of our own: one opaque draw, the Loom's own radius curves
 * (dtrh/shared/loomField.js loomStyleT, written in the shader as styleGlsl()
 * below, where the Expo bakes a table), its arms, turns and duty, the Expo's band() edge,
 * its slow twist with depth, and its parallax "well": inside a radius that grows
 * with depth the floor is no longer a surface but the mouth of a shaft, and each
 * eye's own ray is traced down the shaft walls, so the well has true depth in
 * stereo and is never a picture of a hole.
 *
 *   weave  the field spiral (log style, 4 arms) across the floor, the well opens
 *          late and small;
 *   well   the same field, but the well opens early and wide;
 *   rings  the tunnel style's rings (5 arms, a helix) across the floor, slowly
 *          drawn in toward the centre, with a small late well.
 *
 * A look change eases over about a second (three weights in one uniform), the
 * arms strengthen with depth (armStrength), and the floor dims by 1 - 0.5 *
 * dome.dim. Turning is slow (one turn in two minutes or more), never a jolt.
 *
 * Wave 5: the floor's five colours are tones of the preset's palette
 * (tones.js: the ink it is woven on, the field's two threads, the rings' two),
 * eased over about a second on setPalette(); `trance` gives the colours below
 * exactly.
 * ==========================================================================*/

import { normalizeParams2, loomHelix, LOOM_STYLES, LOOM_GOLDEN_K } from '../../dtrh/shared/loomField.js';
import { ROOM } from '../core/state.js';
import { FLOOR_LOOKS, wellRadius, armStrength, floorTurnSeconds, depthShare, dimFactor, DIM_K, motionShare } from './curves.js';
import { tone, easeK, easeColor } from './tones.js';

export const FIELD = normalizeParams2({ layer: { style: 'log', arms: 4, turns: 1.25, duty: 0.42, colors: ['#ff69b4', '#d9c2f0'] } });
export const TUNNEL = normalizeParams2({ layer: { style: 'tunnel', arms: 5, turns: 2.75, duty: 0.39, colors: ['#ff8fc8', '#9d7cff'] } });
// A polar grid, never a fan: a fan's shared centre sits straight below the eye, where a level gaze puts it on the
// camera plane (clip w near 0), and its long thin triangles then carried the centre's coordinates across the whole
// floor (seen in the emulator as flat sectors whenever the gaze was level). Short triangles keep that to a hand's
// breadth under the feet.
export const FLOOR_SEGMENTS = 96;
export const FLOOR_RINGS = 24;
/** The floor's colours as tones: uniform -> [trance colour, role]. */
export const FLOOR_TONES = Object.freeze({
  uInk: ['#0b0612', 'ink'],
  uThreadA: [FIELD.layer.colors[0], 'accent'], uThreadB: [FIELD.layer.colors[1], 'soft'],
  uRingA: [TUNNEL.layer.colors[0], 'accent'], uRingB: [TUNNEL.layer.colors[1], 'second'],
});

const VERT = /* glsl */`
varying vec3 vLocal;
varying vec3 vEye;
void main() {
  vLocal = position;
  vEye = (inverse(modelMatrix) * vec4(cameraPosition, 1.0)).xyz;
  gl_Position = projectionMatrix * viewMatrix * modelMatrix * vec4(position, 1.0);
}`;

/*
 * The cut game's seam (dome/cut, lane COLLAGE: "the spiral on the floor morphing and changing with the music"):
 * floorFrag(true) is the same floor with the field spiral's arms, turns and thickness as uniforms (two arm counts
 * cross-faded, so a change of count never shows the angle's cut), a turn added on top of uRot (uSpin), a swell
 * of the threads (uSwell) and a bloom (uBloom, a bright ring running out to uBloomR, a share of the radius).
 * floorFrag(false), which createFloor builds unless asked for the morph, is the Hypnodrome's floor exactly,
 * character for character (the cut game's tests/show-floor.test.mjs pins its hash).
 */
const ORIG_WEAVE = `  // the field spiral (the Expo floor's own maths: arms, turns, duty, a slow twist with depth)
  float pos = (ang / TAU - uRot / TAU - ${FIELD.layer.turns.toFixed(3)} * radii.r) * ${FIELD.layer.arms}.0;
  pos += twist * (0.32 * sin(ang * 3.0 + uClock * 0.21 + r * 6.0) + 0.19 * sin(uClock * 0.13 - r * 12.0));
  float angAlt = angB(q);
  float posAlt = pos + (angAlt - ang) * ${FIELD.layer.arms}.0 / TAU;
  float cov = band(pos, posAlt, ${FIELD.layer.duty.toFixed(3)});
  float relief = 0.5 + 0.5 * cos(TAU * (pos - ${FIELD.layer.duty.toFixed(3)} * 0.48));
  vec3 thread = mix(uThreadA, uThreadB, mod(floor(pos), 2.0));
  vec3 weave = mix(uInk * (0.8 + 0.4 * relief), thread * (0.21 + 0.17 * relief) * (0.92 + 0.08 * uPulse), cov * uArms);`;
const MORPH_DECL = `
uniform float uArmA, uArmB, uArmMix, uTurns, uDuty, uSpin, uSwell, uBloom, uBloomR;`;
const MORPH_FN = `
vec3 weaveOf(float arms, float ang, float angAlt, float rr0, float r, float twist) {
  float pos = (ang / TAU - (uRot + uSpin) / TAU - uTurns * rr0) * arms;
  pos += twist * (0.32 * sin(ang * 3.0 + uClock * 0.21 + r * 6.0) + 0.19 * sin(uClock * 0.13 - r * 12.0));
  float posAlt = pos + (angAlt - ang) * arms / TAU;
  float duty = clamp(uDuty, 0.08, 0.8);
  float cov = band(pos, posAlt, duty);
  float relief = 0.5 + 0.5 * cos(TAU * (pos - duty * 0.48));
  vec3 thread = mix(uThreadA, uThreadB, mod(floor(pos), 2.0));
  float lit = (0.92 + 0.08 * uPulse) * (1.0 + uSwell + 1.3 * uBloom);
  return mix(uInk * (0.8 + 0.4 * relief), thread * (0.21 + 0.17 * relief) * lit, cov * uArms);
}`;
const MORPH_WEAVE = `  // the field spiral, morphing (the cut game): two arm counts cross-faded, then the bloom's ring
  float angAlt = angB(q);
  vec3 weave = mix(weaveOf(uArmA, ang, angAlt, radii.r, r, twist), weaveOf(uArmB, ang, angAlt, radii.r, r, twist), clamp(uArmMix, 0.0, 1.0));
  float bloomD = (r - uBloomR) / 0.07;
  weave += uThreadA * uBloom * 0.6 * exp(-bloomD * bloomD) * max(uArms, 0.6);`;

export function floorFrag(morph = false) { return /* glsl */`
float fieldT(float x) { x = clamp(x, 0.0, 1.0); return ${styleGlsl(FIELD.layer.style)}; }
float tunnelT(float x) { x = clamp(x, 0.0, 1.0); return ${styleGlsl(TUNNEL.layer.style)}; }
uniform vec3 uMix;            // weave, well, rings weights (sum 1)
uniform float uRot, uTunnelRot, uDepth, uArms, uWellR, uDim, uClock, uPulse, uFade;
uniform vec3 uInk, uThreadA, uThreadB, uRingA, uRingB;${morph ? MORPH_DECL : ''}
varying vec3 vLocal;
varying vec3 vEye;
const float TAU = 6.2831853;
const float FLOOR_R = ${ROOM.floorRadius.toFixed(3)};
// band() is the Expo's; its edge width comes from the smaller of two derivatives, one measured with the angle cut
// at -x and one with it cut at +x, so the jump of atan() never shows as a seam
float band(float p, float pAlt, float duty) {
  float d = abs(fract(p - duty * 0.5 + 0.5) - 0.5) - duty * 0.5;
  float aa = clamp(min(fwidth(p), fwidth(pAlt)) * 0.62, 0.00035, 0.18);
  return 1.0 - smoothstep(-aa, aa, d);
}
// the same angle with its cut on the other side (0..2pi instead of -pi..pi)
float angB(vec2 v) { return atan(-v.y, -v.x) + 3.14159265; }${morph ? MORPH_FN : ''}
void main() {
  vec2 q = vLocal.xy;
  float rr = length(q);
  float r = rr / FLOOR_R;
  float ang = atan(q.y, q.x);
  vec2 radii = vec2(fieldT(r), tunnelT(r));
  float twist = smoothstep(0.28, 0.85, uDepth);

${morph ? MORPH_WEAVE : ORIG_WEAVE}

  // the tunnel rings, drawn in toward the centre
  float ring = radii.g * ${TUNNEL.layer.arms}.0 * 2.0 - uTunnelRot * ${TUNNEL.layer.arms}.0 / TAU + ${loomHelix(TUNNEL.layer)}.0 * ang / TAU;
  ring += twist * 0.2 * sin(ang * 3.0 - uClock * 0.17 + r * 9.0);
  float rc = band(ring, ring + ${loomHelix(TUNNEL.layer)}.0 * (angAlt - ang) / TAU, ${TUNNEL.layer.duty.toFixed(3)});
  float rmid = 0.5 + 0.5 * cos(TAU * (ring - ${TUNNEL.layer.duty.toFixed(3)} * 0.46));
  vec3 rthread = mix(uRingA, uRingB, mod(floor(ring), 2.0));
  vec3 rings = mix(uInk * (0.75 + 0.5 * rmid), rthread * (0.2 + 0.16 * rmid) * (0.92 + 0.08 * uPulse), rc * uArms);
  // the weave carries a faint ghost of the rings, the rings a faint ghost of the arms
  vec3 surface = uMix.x * mix(weave, rings, 0.12) + uMix.y * mix(weave, rings, 0.22) + uMix.z * mix(rings, weave, 0.1);

  // the well: inside uWellR the floor is the mouth of a shaft, traced per eye
  vec3 col = surface;
  if (uWellR > 0.01 && rr < uWellR + 0.002) {
    vec3 ray = normalize(vLocal - vEye);
    float a = max(dot(ray.xy, ray.xy), 0.00001);
    float b = dot(q, ray.xy);
    float c = dot(q, q) - uWellR * uWellR;
    float t = (-b + sqrt(max(0.0, b * b - a * c))) / a;
    vec3 wp = vLocal + ray * t;
    float below = max(0.0, -wp.z);
    float level = clamp(below / 26.0, 0.0, 1.0);
    float shaftT = tunnelT(level);
    float wa = atan(wp.y, wp.x);
    float shaft = shaftT * ${TUNNEL.layer.arms}.0 * 3.0 - uTunnelRot * ${TUNNEL.layer.arms}.0 / TAU + ${loomHelix(TUNNEL.layer)}.0 * wa / TAU;
    float shaftAlt = shaft + ${loomHelix(TUNNEL.layer)}.0 * (angB(wp.xy) - wa) / TAU;
    float bevel = 0.45 + 0.55 * cos(TAU * (shaft - ${TUNNEL.layer.duty.toFixed(3)} * 0.46));
    vec3 cavity = mix(uInk * (0.9 + 0.3 * bevel), mix(uRingA, uThreadB, 0.5) * (0.17 + 0.24 * bevel), band(shaft, shaftAlt, ${TUNNEL.layer.duty.toFixed(3)}) * uArms);
    cavity *= 1.0 - smoothstep(2.0, 18.0, below);
    // nested rings far down, seen when looking straight into it
    float ra = atan(ray.y, ray.x);
    float throat = log(1.0 + length(ray.xy) * 9.0) * 3.3 + ra / 3.14159265 - uTunnelRot;
    cavity += mix(uInk, uThreadA * 0.6, band(throat, throat + (angB(ray.xy) - ra) / 3.14159265, 0.21)) * (1.0 - smoothstep(0.08, 0.6, length(ray.xy))) * (0.5 + 0.5 * uArms);
    float lip = smoothstep(uWellR - 0.16, uWellR, rr);
    col = mix(cavity, surface, lip);
    // a thin bright edge round the mouth
    col += uThreadB * 0.10 * (1.0 - abs(lip * 2.0 - 1.0)) * step(rr, uWellR);
  }
  // the rim fades toward the mist where the floor meets the shell
  col *= mix(1.0, 0.55, smoothstep(0.86, 1.0, r));
  gl_FragColor = vec4(col * uDim * uFade, 1.0);
  #include <colorspace_fragment>
}`; }
const FRAG = floorFrag(false);
/** The morph uniforms at rest: the Hypnodrome's own field spiral (4 arms, 1.25 turns, duty 0.42), nothing added. */
export const MORPH_REST = Object.freeze({ uArmA: FIELD.layer.arms, uArmB: FIELD.layer.arms, uArmMix: 0, uTurns: FIELD.layer.turns,
  uDuty: FIELD.layer.duty, uSpin: 0, uSwell: 0, uBloom: 0, uBloomR: 0 });

/**
 * loomStyleT (dtrh/shared/loomField.js) for one style as a GLSL expression in x (0..1). The Expo bakes the same
 * curves into a half-float table; written out here the floor needs no texture (b-pure.test.mjs checks each
 * expression against loomStyleT itself).
 */
export function styleGlsl(style) {
  const s = LOOM_STYLES.indexOf(style);
  if (s <= 0) return 'pow(x, 0.5714286)';
  if (s === 1) return 'x';
  if (s === 2) return '0.5 - sin(asin(1.0 - 2.0 * x) / 3.0)';
  return 'log(1.0 + x * 6.0) / ' + LOOM_GOLDEN_K.toFixed(7);
}

/** The look weights a choice eases toward. */
export function lookWeights(look) {
  const i = Math.max(0, FLOOR_LOOKS.indexOf(look));
  return [i === 0 ? 1 : 0, i === 1 ? 1 : 0, i === 2 ? 1 : 0];
}

/**
 * createFloor({ THREE, look }) -> { mesh, update(dt, { depth, dim, pulse, fade }), setLook(name), dispose(), stats() }
 * The mesh lies flat at ROOM.floorY; hang it under the world group.
 * `morph` (the cut game's seam, optional): build floorFrag(true) and add the MORPH_REST uniforms, which the caller
 * writes in uniforms; left out, the floor is built exactly as before.
 */
export function createFloor({ THREE, look = 'weave', palette = null, morph = false }) {
  const col = (hex) => new THREE.Color(hex);
  let name = FLOOR_LOOKS.includes(look) ? look : 'weave';
  const w = lookWeights(name);
  const U = {
    uMix: { value: new THREE.Vector3(w[0], w[1], w[2]) },
    uRot: { value: 0 }, uTunnelRot: { value: 0 }, uDepth: { value: 0 }, uArms: { value: armStrength(0) },
    uWellR: { value: 0 }, uDim: { value: 1 }, uClock: { value: 0 }, uPulse: { value: 0 }, uFade: { value: 0 },
  };
  // the colours, each a tone of the palette; `want` is where each eases to
  const want = {};
  for (const k of Object.keys(FLOOR_TONES)) {
    const [hex, role] = FLOOR_TONES[k];
    U[k] = { value: col(tone(palette, hex, role)) };
    want[k] = U[k].value.clone();
  }
  /** Repaint for a palette: eased over about a second, or at once (`instant`). */
  function setPalette(pal, instant = false) {
    for (const k of Object.keys(FLOOR_TONES)) {
      const [hex, role] = FLOOR_TONES[k];
      want[k].set(tone(pal, hex, role));
      if (instant) U[k].value.copy(want[k]);
    }
  }
  const geo = new THREE.RingGeometry(0, ROOM.floorRadius, FLOOR_SEGMENTS, FLOOR_RINGS);
  if (morph) for (const k of Object.keys(MORPH_REST)) U[k] = { value: MORPH_REST[k] };
  const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: morph ? floorFrag(true) : FRAG });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'dome-floor';
  mesh.rotation.x = -Math.PI / 2;
  mesh.position.y = ROOM.floorY;
  mesh.renderOrder = -2;
  mesh.frustumCulled = false;

  let wellNow = 0, fadeNow = 0;
  const wantMix = [w[0], w[1], w[2]];

  function update(dt, s) {
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    const k = 1 - Math.exp(-step / 0.35);              // about a second to settle a look change
    const depth = s.depth;
    U.uDepth.value = depth;
    U.uArms.value += (armStrength(depth) - U.uArms.value) * k;
    wellNow += (wellRadius(name, depth) - wellNow) * (1 - Math.exp(-step / 1.2));
    U.uWellR.value = wellNow;
    const m = U.uMix.value;
    m.x += (wantMix[0] - m.x) * k; m.y += (wantMix[1] - m.y) * k; m.z += (wantMix[2] - m.z) * k;
    // wave 6: the arcs turn, the rings draw in and the twist stirs at the motion share (half in low motion)
    const ms = step * motionShare(s);
    const turn = (2 * Math.PI) / floorTurnSeconds(depth);
    U.uRot.value = (U.uRot.value + ms * turn) % (2 * Math.PI * 64);
    U.uTunnelRot.value = (U.uTunnelRot.value + ms * turn * (0.8 + 0.6 * depthShare(depth))) % (2 * Math.PI * 64);
    U.uClock.value = (U.uClock.value + ms) % 4096;
    U.uPulse.value = s.pulse || 0;
    U.uDim.value = dimFactor(DIM_K.floor, s.dim);
    fadeNow += ((s.fade == null ? 1 : s.fade) - fadeNow) * (1 - Math.exp(-step / 0.5));
    U.uFade.value = fadeNow;
    const kc = easeK(step);
    for (const c of Object.keys(want)) easeColor(U[c].value, want[c], kc);
  }

  function setLook(next) {
    if (!FLOOR_LOOKS.includes(next)) return name;
    name = next;
    const nw = lookWeights(name);
    wantMix[0] = nw[0]; wantMix[1] = nw[1]; wantMix[2] = nw[2];
    return name;
  }

  function dispose() {
    if (mesh.parent) mesh.parent.remove(mesh);
    geo.dispose(); mat.dispose();
  }

  return {
    mesh, update, setLook, setPalette, dispose, uniforms: U,
    look: () => name,
    trianglesPerEye: FLOOR_SEGMENTS * FLOOR_RINGS * 2,
    stats: () => ({ look: name, wellR: Math.round(wellNow * 100) / 100, arms: Math.round(U.uArms.value * 100) / 100 }),
  };
}
