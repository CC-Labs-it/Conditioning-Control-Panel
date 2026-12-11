/* ============================================================================
 * dome/shell/backdrop.js - the shell behind the tiles (lane A, point 3; family
 * `backdrop`).
 *
 * One opaque sphere at ROOM.shellRadius round the dome centre, drawn from the
 * inside: one draw call. Its look is the Bambi ending's painted sky rebuilt as
 * a shader (fuzz/ui/unlocks/themes-a/bambi-projection.js atmosphere() and
 * soapFilm()): the same wash from the low plum to the high blush, a few slow
 * glows, and a soap film whose colour runs with its thickness, kept darker than
 * the T&C sky so the pictures are the light in the room. Over it, a faint Loom
 * spiral round the top of the dome (the Loom's own 'log' layer through
 * shared/loomField.js: arms, turns, duty and the style's radius curve), which
 * strengthens with depth and turns at the Loom's own seamless rate. The whole
 * shell follows the Lights Down curve (k = 1): it dims exactly as an unfocused
 * tile does.
 * ==========================================================================*/

import { normalizeParams2, loomLayerRotationRad, loopMs2 } from '../../dtrh/shared/loomField.js';

const LOOM = normalizeParams2({ speed: 1, layer: { style: 'log', arms: 4, turns: 1.25, duty: 0.42, colors: ['#ff9cba', '#e8c9ff'] } });
const f = (v) => (Number.isInteger(v) ? v.toFixed(1) : String(v));

export const BACKDROP_VERT = /* glsl */`
varying vec3 vLocal;
void main() {
  vLocal = position;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;

export const BACKDROP_FRAG = /* glsl */`
uniform float uTime, uBright, uSpiral, uRot, uFog, uIri;
uniform vec3 uThreadA, uThreadB, uFogTint;
uniform vec3 uLow, uMid, uHigh, uTop, uGlow, uContour, uIriA, uIriB;
varying vec3 vLocal;
float hash(vec3 p) { return fract(sin(dot(p, vec3(127.1, 311.7, 74.7))) * 43758.5453); }
float vnoise(vec3 p) {
  vec3 i = floor(p), q = fract(p);
  vec3 u = q * q * (3.0 - 2.0 * q);
  float a = mix(mix(hash(i), hash(i + vec3(1, 0, 0)), u.x), mix(hash(i + vec3(0, 1, 0)), hash(i + vec3(1, 1, 0)), u.x), u.y);
  float b = mix(mix(hash(i + vec3(0, 0, 1)), hash(i + vec3(1, 0, 1)), u.x), mix(hash(i + vec3(0, 1, 1)), hash(i + vec3(1, 1, 1)), u.x), u.y);
  return mix(a, b, u.z);
}
float band(float p, float duty) {
  float d = abs(fract(p - duty * 0.5 + 0.5) - 0.5) - duty * 0.5;
  float aa = clamp(fwidth(p) * 0.62, 0.00035, 0.18);
  return 1.0 - smoothstep(-aa, aa, d);
}
vec3 lin(vec3 c) { return pow(c, vec3(2.2)); }
void main() {
  vec3 d = normalize(vLocal);
  float h = d.y * 0.5 + 0.5;
  // the Bambi wash, low plum to high blush, held well under the pictures (wave 5: the preset palette's tones, raw
  // sRGB in the uniforms as the literals were, theme.js sites low, mid, high, top)
  vec3 low = lin(uLow), mid = lin(uMid), high = lin(uHigh), top = lin(uTop);
  vec3 col = mix(low, mid, smoothstep(0.30, 0.55, h));
  col = mix(col, high, smoothstep(0.55, 0.80, h));
  col = mix(col, top, smoothstep(0.82, 1.0, h));
  col *= 0.42;
  // slow glows drifting round the dome (the sky's four radial glows)
  float g = vnoise(d * 1.7 + vec3(uTime * 0.012, 0.0, -uTime * 0.009));
  col += lin(uGlow) * 0.10 * smoothstep(0.55, 0.85, g);
  // the soap film: its colour runs with a slowly moving thickness, with bright contours; wave 5: the rainbow in the
  // trance palette (uIri 1), the palette's own two tones in any other, so no other hue is left in it
  float th = vnoise(d * 2.3 + vec3(0.0, uTime * 0.015, uTime * 0.01)) + 0.5 * vnoise(d * 5.1 - vec3(uTime * 0.02));
  vec3 iri = 0.5 + 0.5 * cos(6.2831853 * (vec3(0.0, 0.33, 0.67) + th * 1.6 + 0.2));
  vec3 film = mix(mix(uIriA, uIriB, 0.5 + 0.5 * cos(6.2831853 * (th * 1.6 + 0.2))), lin(iri), uIri);
  col = mix(col, col * 0.6 + film * 0.22, 0.35);
  float contour = 1.0 - smoothstep(0.0, 0.06, abs(fract(th * 3.0) - 0.5));
  col += lin(uContour) * contour * 0.05;
  // the Loom spiral round the top of the dome: radius 0 at the top, 1 at the horizon
  float rr = clamp(acos(clamp(d.y, -1.0, 1.0)) / 1.5707963, 0.0, 1.0);
  float ang = atan(d.z, d.x);
  float t = pow(rr, 0.5714286);   // the 'log' style's radius curve (loomStyleT)
  float pos = (ang / 6.2831853 - uRot / 6.2831853 - ${f(LOOM.layer.turns)} * t) * ${f(LOOM.layer.arms)};
  float cov = band(pos, ${f(LOOM.layer.duty)});
  vec3 thread = mix(uThreadA, uThreadB, mod(floor(pos), 2.0));
  float fadeLow = 1.0 - smoothstep(0.75, 1.05, rr);
  col = mix(col, col * 0.7 + thread * 0.35, cov * uSpiral * fadeLow);
  // wave 3, the fog (shell/fog.js): over the band the tiles stand in, the shell lifts to a slow pink glow, so
  // what shows between two pictures is mist and not a dark gap
  if (uFog > 0.001) {
    float fz = 0.35 + 0.65 * vnoise(d * 2.2 + vec3(uTime * 0.02, -uTime * 0.015, uTime * 0.011));
    fz *= smoothstep(-0.4, -0.08, d.y) * (1.0 - smoothstep(0.82, 0.98, d.y));
    col = mix(col, uFogTint * (0.45 + 0.25 * fz), clamp(uFog * fz * 0.75, 0.0, 0.72));
  }
  gl_FragColor = vec4(col * uBright, 1.0);
  #include <colorspace_fragment>
}`;

/**
 * createBackdrop({ THREE, parent, room, shared }) -> { mesh, frame(dt, dim, depthN, time), dispose() }
 * depthN is depth normalised from DEPTH_START (0) to 1.
 */
export function createBackdrop({ THREE, parent, room, tones = null }) {
  // wave 5: the colours are the shell's tone objects (shell/index.js makeTones), shared by reference, so a preset's
  // ease reaches the shader with no copy; without them (a test), today's trance values
  const t = tones || {};
  const col = (o, hex) => (o && o.isColor ? o : new THREE.Color(hex));
  const raw = (o, v) => (o && o.isVector3 ? o : new THREE.Vector3(v[0], v[1], v[2]));
  const u = {
    uTime: { value: 0 }, uBright: { value: 1 }, uSpiral: { value: 0.1 }, uRot: { value: 0 },
    uThreadA: { value: col(t.threadA, LOOM.layer.colors[0]) }, uThreadB: { value: col(t.threadB, LOOM.layer.colors[1]) },
    uFog: { value: 0 }, uFogTint: { value: col(t.sky, '#c85a92') },
    uLow: { value: raw(t.low, [0.596, 0.310, 0.514]) }, uMid: { value: raw(t.mid, [0.667, 0.408, 0.620]) },
    uHigh: { value: raw(t.high, [0.745, 0.592, 0.765]) }, uTop: { value: raw(t.top, [0.961, 0.788, 0.890]) },
    uGlow: { value: raw(t.glow, [1.0, 0.79, 0.73]) }, uContour: { value: raw(t.contour, [1.0, 0.95, 0.86]) },
    uIriA: { value: col(t.iriA, '#e8c9ff') }, uIriB: { value: col(t.iriB, '#ff1493') },
    uIri: t.iri || { value: 1 },
  };
  const mat = new THREE.ShaderMaterial({ uniforms: u, vertexShader: BACKDROP_VERT, fragmentShader: BACKDROP_FRAG, side: THREE.BackSide, depthWrite: true });
  const geo = new THREE.SphereGeometry(room.shellRadius, 48, 32);
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'backdrop';
  mesh.position.set(0, room.centreY, 0);
  mesh.frustumCulled = false;
  parent.add(mesh);
  const loopS = loopMs2(LOOM) / 1000 * 6;   // six of the Loom's own loops per turn round the dome: a slow, seamless turn
  return {
    mesh,
    /** Wave 3: the shell's pink lift behind the steam, 0..1 (shell/fog.js FOG_AMOUNTS sky, eased). */
    setFog(v) { u.uFog.value = v; },
    frame(dt, dim, depthN, time) {
      u.uTime.value = time;
      u.uBright.value = Math.pow(1 - dim, 2.2);   // sRGB-matched, as the tiles
      u.uSpiral.value = 0.1 + 0.42 * depthN;
      u.uRot.value = loomLayerRotationRad(LOOM.layer, (time / loopS) % 1);
    },
    dispose() { parent.remove(mesh); geo.dispose(); mat.dispose(); },
  };
}
