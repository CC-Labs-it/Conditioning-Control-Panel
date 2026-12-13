/* ============================================================================
 * dome/cut/play/bubbleShell.js - pass 23, lane BUBBLE: the bubble as a real
 * ball ("super bad and plain as 2d assets ... the bubbles should be animated").
 *
 * The same instanced draw as before (dome/air/bubbles.js builds the mesh and
 * play/index.js writes its aBub / aLook / aTint every frame), wearing a new
 * material when the knob bubble= is not 'flat'. Each fragment of the hull
 * traces the eye's own ray through an analytic ELLIPSOID (pixel-round, true
 * depth in each eye) and shades both of its walls:
 *   - the front wall: a clear body, a fresnel rim, thin-film colour that swims
 *     over the surface with time and with the view angle, two soft window
 *     highlights from the house's lamp side (up and to the left, the depth
 *     law's one lamp), a faint reflection of the room's tone;
 *   - the back wall, seen through the front: the same film, fainter, its own
 *     mirrored highlight low on the far side, so in stereo the ball reads as
 *     a hollow ball and not a disc; dimmed where the object inside covers it.
 * Alive (all of it scaled by the motion share, none of it in motion 0):
 *   - a slow wobble: three axes breathing out of step (low frequency);
 *   - squash and stretch at birth: a damped bounce on the up axis, volume kept;
 *   - a breath on the beat: the whole ball swells a little and settles;
 *   - the film's colours drifting.
 * The pop: the film tears open from the hit point, its torn edge bright in
 * the kind's tone, while bubbleLook.js throws the droplets and the ring.
 *
 * Per instance, beside the arrays index.js writes, bubbleLook.js fill() writes
 * aAnim (birth time, tear start time, torn 0|1, 0: the look's clock, so the
 * age and the tear run in the shader on uClock and the array changes only at a
 * birth or a hit) and aHit (hit direction xyz,
 * 1 = an object rides inside). The hull is scaled to just hold the widest
 * ellipsoid, smaller than the DtRH hull (less fill for the same ball).
 *
 * PASS 24 (lane BUBBLE), the owner in the headset: "pretty bad on the 3d
 * bubbles, the ring around them is quite big, also the bubbles are quite big".
 *   - the ball he SEES is SHELL.seenK (two thirds) of the ball a shot hits:
 *     bubbleLook.js fill() scales each live slot's size by it, so the hit
 *     rules and sizes in play/index.js are untouched and a near miss of the
 *     seen ball still pops it;
 *   - every ring is fine: the fresnel rim is tight to the edge, the colour
 *     band is under half its pass 23 width (rimBandShare), the lamp crescent
 *     is a thin arc, the dark line outside the rim is a hairline, the dark
 *     refraction line inside the band is nearly gone;
 *   - a soft glow in the kind's tone sits behind the charm and swells with
 *     the breath on the beat (never a ring: a round falloff from the middle);
 *   - a shot ball no longer swells to 1.4 to 1.7 times as it tears: it tears
 *     on the spot (SHELL.popSwell).
 * ==========================================================================*/

import { HULL } from '../../../dtrh/engine/xr/field/bubbleMaterial.js';

export const SHELL = Object.freeze({
  filmR: HULL.filmR,       // the film's radius in size units (the hit ball's radius, index.js writes r / 0.47)
  seenK: 0.66,             // pass 24: the seen ball's radius as a share of the hit ball's (bubbleLook.js fill())
  popSwell: 0.12,          // pass 24: a shot ball grows by this much at most while it tears (index.js asked for 1.38 to 1.68)
  squashA: 0.22,           // birth: the up axis overshoots by this much at most
  squashK: 5.5,            // and settles at this rate (1/s)
  squashW: 17,             // bouncing at this angular rate (rad/s)
  wobbleA: 0.035,          // the slow wobble of each axis
  breathA: 0.045,          // the breath on the beat
  breathS: 0.5,            // its length (s): up and back down, never a jump
  hullK: 1.32,             // the hull holds the film times this (squash and wobble and breath at their widest)
  tearS: 0.34,             // the tear opens over this long (targetLook.js TARGET.flareS)
  tearEdge: 0.16,          // the torn edge's bright band (in cos of the angle from the hit)
  bodyA: 0.12,            // the body's cover in the kind's colour, face on (a face over a white picture)
  rimA: 0.55,              // the fresnel rim's opacity at the edge (pass 24: was 0.78)
  rimPow: 3.2,             // and how tight it sits to the edge (pass 24: was 1.5, a wide milky ring)
  bandFrom: 0.66,          // the rim band (pink, cyan, gold round the rim) starts at this edge value (1 - cos of the view angle)
  bandTo: 0.74,            // and is full here: about 6 percent of the radius (pass 24: was 0.43 to 0.5, about 13)
  bandA: 0.66,             // brighter than pass 23's 0.62 but half as wide: the small ball must still read over a busy picture
  crescentA: 0.85,         // the lamp-side crescent, a thin arc at the edge (pass 24: was 1.0 over the outer 40 percent)
  lineA: 0.16,             // the hairline just outside the rim (pass 24: was 0.5, a heavy outline)
  backK: 0.32,             // the back wall's strength against the front's (pass 24: was 0.45, a second ring inside)
  glowA: 0.13,             // pass 24: the soft glow behind the charm, at the middle
  glowBreath: 0.12,        // and what the breath on the beat adds to it
});

/** The knob bubble= from the lane's params, else the page's own address: 'flat' restores the pass 22 look. */
export function bubbleKnob(params) {
  const read = (p) => (p && typeof p.get === 'function' ? String(p.get('bubble') || '').toLowerCase() : '');
  let v = params && typeof params.has === 'function' && params.has('bubble') ? read(params) : '';
  if (!v && typeof location !== 'undefined' && location && location.search != null) {
    try { v = read(new URLSearchParams(location.search)); } catch (e) { v = ''; }
  }
  return v === 'flat' ? 'flat' : '3d';
}

/** The birth bounce of the up axis at age s, motion share m: 1 at rest, a damped overshoot just after birth. Pure. */
export function squashAt(age, m = 1) {
  const a = Number(age);
  if (!(a >= 0) || !(m > 0)) return 1;
  return 1 + SHELL.squashA * Math.min(1, m) * Math.exp(-a * SHELL.squashK) * Math.sin(a * SHELL.squashW);
}

/** The breath at s seconds after a beat: 0 before and after, a smooth swell between (never a step). Pure. */
export function breathAt(s) {
  const u = Number(s) / SHELL.breathS;
  if (!(u > 0) || u >= 1) return 0;
  return Math.sin(Math.PI * u) * Math.sin(Math.PI * u);
}

/** The seen ball's radius for a hit ball of radius r (pass 24). Pure. */
export function seenRadius(r) { return Number(r) * SHELL.seenK; }

/** The share of the ball's radius the rim's colour band covers, for a band that starts at edge value e0. Pure. */
export function rimBandShare(e0 = (SHELL.bandFrom + SHELL.bandTo) / 2) {
  const c = Math.min(1, Math.max(0, 1 - e0));          // cos of the view angle where the band starts
  return 1 - Math.sqrt(1 - c * c);
}

/** A shot ball's size while it tears, as a share of its size at rest, u = 0..1 of the tear. Pure. */
export function popSwellAt(u) { const x = u < 0 ? 0 : u > 1 ? 1 : u; return 1 + SHELL.popSwell * (1 - (1 - x) * (1 - x)); }

const F = (n) => Number(n).toFixed(4);

export const SHELL_VERT = /* glsl */`
attribute vec4 aBub;     // centre (field), size unit (m)
attribute vec4 aLook;    // opacity, film phase, (face cell, face turn: unused here)
attribute vec3 aTint;
attribute vec4 aAnim;    // birth time, tear start time (the look's clock), torn 0|1
attribute vec4 aHit;     // the hit's direction from the centre (field), 1 = an object rides inside
uniform float uGlobal;
uniform float uTime;
uniform float uMotion;
uniform float uBreath;
uniform float uClock;
varying vec3 vWorld;
varying vec3 vCentre;
varying vec3 vAxes;
varying vec3 vTint;
varying vec3 vHit;
varying float vOpacity;
varying float vPhase;
varying float vTear;
varying float vCore;
void main() {
  float m = clamp(uMotion, 0.0, 1.0);
  float age = max(0.0, uClock - aAnim.x);
  float sq = 1.0 + ${F(SHELL.squashA)} * m * exp(-age * ${F(SHELL.squashK)}) * sin(age * ${F(SHELL.squashW)});
  float t = uTime * m;
  float ph = aLook.y * 6.2831853;
  vec3 wob = 1.0 + ${F(SHELL.wobbleA)} * m * vec3(sin(t * 1.31 + ph), sin(t * 1.07 + ph * 1.7 + 2.0), sin(t * 1.19 + ph * 2.3 + 4.0));
  float br = 1.0 + ${F(SHELL.breathA)} * m * uBreath;
  float side = inversesqrt(max(sq, 0.2));
  vec3 ax = wob * vec3(side, sq, side) * br;
  float R = ${F(SHELL.filmR)} * aBub.w;
  vAxes = ax * R;
  vec3 local = aBub.xyz + position * (R * ${F(SHELL.hullK)} * max(ax.x, max(ax.y, ax.z)));
  vec4 wp = modelMatrix * vec4(local, 1.0);
  vWorld = wp.xyz;
  vCentre = (modelMatrix * vec4(aBub.xyz, 1.0)).xyz;
  vTint = aTint;
  vec3 hw = (modelMatrix * vec4(aHit.xyz, 0.0)).xyz;
  vHit = dot(hw, hw) > 1e-8 ? normalize(hw) : vec3(0.0, 0.0, 1.0);
  vCore = aHit.w;
  vOpacity = aLook.x * uGlobal;
  vPhase = aLook.y;
  vTear = aAnim.z > 0.5 ? clamp((uClock - aAnim.y) / ${F(SHELL.tearS)}, 0.001, 1.0) : 0.0;
  gl_Position = projectionMatrix * viewMatrix * wp;
  if (vOpacity <= 0.002) gl_Position = vec4(2.0, 2.0, 2.0, 1.0);   // an empty slot costs no fill
}`;

export const SHELL_FRAG = /* glsl */`
uniform vec3 uFilmCol;
uniform vec3 uOrigin, uUpW;
uniform vec2 uField;
uniform float uTime;
uniform float uMotion;
uniform float uBreath;
varying vec3 vWorld;
varying vec3 vCentre;
varying vec3 vAxes;
varying vec3 vTint;
varying vec3 vHit;
varying float vOpacity;
varying float vPhase;
varying float vTear;
varying float vCore;

const float TAU = 6.28318530718;
const vec3 LUM = vec3(0.2126, 0.7152, 0.0722);

vec4 overP(vec4 acc, vec3 c, float a) { return vec4(c * a + acc.rgb * (1.0 - a), a + acc.a * (1.0 - a)); }

// a soft rounded window with a cross bar, at w (the reflected ray on the lamp's tangent plane)
float windowAt(vec2 w, vec2 half_, float soft) {
  vec2 q = abs(w) - half_ + soft;
  float d = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - soft;
  float box = 1.0 - smoothstep(-soft, soft * 0.6, d);
  float bar = smoothstep(0.010, 0.028, abs(w.x)) * smoothstep(0.010, 0.028, abs(w.y - half_.y * 0.18));
  return box * mix(0.72, 1.0, bar);
}

// one wall of the film: N its normal (toward the eye), Nl the ball's own direction (for the film's flow), k its strength
// the film's three band colours (pink, cyan, gold), round a loop by f
vec3 bands(float f) {
  vec3 P = vec3(1.0, 0.14, 0.5), Cy = vec3(0.1, 0.78, 1.0), G = vec3(1.0, 0.6, 0.1);   // linear: pink, cyan, gold
  float x = fract(f) * 3.0;
  return x < 1.0 ? mix(P, Cy, smoothstep(0.0, 1.0, x)) : x < 2.0 ? mix(Cy, G, smoothstep(1.0, 2.0, x)) : mix(G, P, smoothstep(2.0, 3.0, x));
}
vec4 wall(vec4 acc, vec3 N, vec3 Nl, vec3 V, vec3 L, vec3 lr, vec3 lu, vec3 upW, float k, float m, float front) {
  float ndv = clamp(dot(N, V), 0.0, 1.0);
  float edge = 1.0 - ndv;
  float fres = pow(edge, ${F(SHELL.rimPow)});                              // pass 24: a tight rim, clear nearly to the edge
  // the film's thickness flows over the ball (thin at the top, swirling), its bands swim with it and with the angle
  float tm = uTime * (0.15 + 0.85 * m);
  float sw = sin(Nl.x * 3.1 + tm * 0.33 + vPhase * 6.3) + sin(Nl.y * 4.3 - tm * 0.26 + Nl.z * 2.0)
           + 0.5 * sin((Nl.x + Nl.z) * 7.0 + tm * 0.55 + vPhase * 3.0);
  float th = 0.85 - 0.45 * Nl.y + 0.22 * sw + vPhase + 0.35 * edge;
  vec3 band = bands(th * 1.6);
  vec3 tint = min(vTint, vec3(1.0));   // a flare never turns the film to light
  vec3 film = mix(band, tint * 0.7 + 0.25, 0.3);
  // the room's tone in the reflection: the pale of the preset above, the kind's own tone below
  vec3 Rf = reflect(-V, N);
  vec3 env = mix(tint * 0.22, uFilmCol * 0.8, smoothstep(-0.35, 0.65, dot(Rf, upW)));
  vec3 col = film * (0.75 + 0.35 * fres) + env * 0.25;
  // a faint body in the kind's colour (about a tenth cover), so the ball has a face even over a white picture,
  // the film's bands swirling in it
  float swirl = 0.5 + 0.5 * sin(th * 9.0);
  float aBody = ${F(SHELL.bodyA)} + 0.04 * swirl * smoothstep(0.1, 0.6, edge);
  acc = overP(acc, mix(tint, col, 0.35), clamp(aBody * k, 0.0, 1.0));
  acc = overP(acc, col, clamp(${F(SHELL.rimA)} * fres * k, 0.0, 1.0));
  // the rim band, about 6 percent of the radius (front wall): pink to cyan to gold round the rim, drifting
  float ang = atan(dot(N, lu), dot(N, lr)) / 6.28318530718;
  float rimBand = smoothstep(${F(SHELL.bandFrom)}, ${F(SHELL.bandTo)}, edge) * front;
  acc = overP(acc, bands(ang + tm * 0.04 + vPhase), clamp(rimBand * ${F(SHELL.bandA)} * k, 0.0, 1.0));
  // a darker refraction line just inside the band (the film bends the room behind it)
  float ring = exp(-(edge - 0.62) * (edge - 0.62) / 0.0010) * front;
  acc = overP(acc, tint * 0.1, clamp(ring * 0.12 * k, 0.0, 1.0));
  // a bright crescent along the rim on the lamp's side
  float cres = smoothstep(0.68, 0.93, edge) * smoothstep(0.15, 0.8, dot(N, L)) * front;
  acc = overP(acc, mix(vec3(1.0, 0.97, 0.92), band, 0.2), clamp(cres * ${F(SHELL.crescentA)} * k, 0.0, 1.0));
  // two soft windows from the lamp's side: a tall one, and a small round one below and beside it
  float rl = dot(Rf, L);
  if (rl > 0.2) {
    vec2 w = vec2(dot(Rf, lr), dot(Rf, lu)) / rl;
    float win = windowAt(w, vec2(0.17, 0.22), 0.08);
    vec2 w2 = w - vec2(0.36, -0.34);
    float dot2 = exp(-dot(w2, w2) / 0.006);
    acc = overP(acc, vec3(1.0, 0.98, 0.95), clamp((win * 0.74 + dot2 * 0.55) * k, 0.0, 1.0));
  }
  return acc;
}

void main() {
  vec3 ro = cameraPosition;
  vec3 rd = normalize(vWorld - ro);
  vec3 oc = (ro - vCentre) / vAxes;
  vec3 d = rd / vAxes;
  float A = dot(d, d), B = dot(oc, d), Cq = dot(oc, oc) - 1.0;
  float disc = B * B - A * Cq;
  float e = disc / (A * A);                                   // 0 on the silhouette, growing inward, negative outside
  float fw = max(fwidth(e), 1e-6);
  if (disc <= 0.0) {
    // a hairline just outside the rim, so the edge holds against a bright picture (pass 24: a pixel, faint)
    if (-e > fw * 1.5 || vOpacity <= 0.002 || vTear > 0.0) discard;
    float ln = 1.0 - smoothstep(fw * 0.4, fw * 1.5, -e);
    float la = ln * ${F(SHELL.lineA)} * vOpacity;
    if (la < 0.002) discard;
    gl_FragColor = vec4(min(vTint, vec3(1.0)) * 0.05, la);
    #include <colorspace_fragment>
    return;
  }
  float sq = sqrt(disc);
  float t0 = (-B - sq) / A, t1 = (-B + sq) / A;
  if (t1 <= 0.0) discard;
  float soft = clamp(e / (fw * 1.5), 0.0, 1.0);
  float m = clamp(uMotion, 0.0, 1.0);
  vec3 V = -rd;
  vec3 upW = normalize(uUpW);
  vec3 toOrg = normalize(uOrigin - vCentre);
  vec3 sideO = normalize(cross(upW, toOrg));
  vec3 L = normalize(upW * 0.75 - sideO * 0.55 + toOrg * 0.45);   // one lamp, up and to the left
  vec3 lr = normalize(cross(upW, L));
  vec3 lu = cross(L, lr);
  vec3 ax2 = vAxes * vAxes;
  // the tear: open where the ball faces the hit, growing from it, a ragged edge
  float thr = 1.0 - 2.3 * vTear;
  vec4 acc = vec4(0.0);
  // the back wall (its inside faces the eye), dimmed where the object inside covers it
  vec3 P1 = ro + rd * t1;
  vec3 Nl1 = normalize(P1 - vCentre);
  vec3 N1 = -normalize((P1 - vCentre) / ax2);
  float hd = length(cross(rd, vCentre - ro)) / max(vAxes.y, 1e-5);
  float occ = vCore * (1.0 - smoothstep(0.2, 0.42, hd));
  float kb = ${F(SHELL.backK)} * (1.0 - 0.8 * occ);
  float h1 = dot(Nl1, vHit) + 0.07 * sin(Nl1.x * 17.0 + Nl1.y * 13.0);
  float open1 = vTear > 0.0 ? smoothstep(thr - 0.03, thr + 0.03, h1) : 0.0;
  acc = wall(acc, N1, Nl1, V, L, lr, lu, upW, kb * (1.0 - open1), m, 0.0);
  // pass 24: a soft glow in the kind's tone behind the charm, swelling with the breath on the beat (a round falloff)
  float glow = vCore * exp(-hd * hd / 0.11) * (${F(SHELL.glowA)} + ${F(SHELL.glowBreath)} * uBreath * m);
  acc = overP(acc, min(vTint, vec3(1.0)) * 0.55 + 0.45, clamp(glow, 0.0, 1.0));
  // the front wall
  if (t0 > 0.0) {
    vec3 P0 = ro + rd * t0;
    vec3 Nl0 = normalize(P0 - vCentre);
    vec3 N0 = normalize((P0 - vCentre) / ax2);
    float h0 = dot(Nl0, vHit) + 0.07 * sin(Nl0.x * 17.0 + Nl0.y * 13.0);
    float open0 = vTear > 0.0 ? smoothstep(thr - 0.03, thr + 0.03, h0) : 0.0;
    acc = wall(acc, N0, Nl0, V, L, lr, lu, upW, 1.0 - open0, m, 1.0);
    if (vTear > 0.0) {
      float edge = smoothstep(thr - ${F(SHELL.tearEdge)}, thr - 0.02, h0) * (1.0 - open0);
      acc = overP(acc, min(vTint, vec3(1.0)) * 0.5 + 0.55, clamp(edge * 0.8, 0.0, 1.0));
    }
  }
  float a = acc.a * soft * vOpacity;
  if (a < 0.002) discard;
  vec3 col = acc.rgb / max(acc.a, 0.0001);
  col = max(mix(vec3(dot(col, LUM)), col, uField.x), 0.0) * uField.y;
  gl_FragColor = vec4(col, a);
  #include <colorspace_fragment>
}`;

/**
 * The shell's material on the kit's own uniforms (the same value objects, so index.js's writes to uTime, uOrigin,
 * uUpW, uField, uGlobal and the palette's uFilmCol reach it), plus uMotion and uBreath (bubbleLook.js fill()).
 */
export function createShellMaterial(THREE, kitUniforms) {
  const U = kitUniforms;
  const uniforms = {
    uGlobal: U.uGlobal, uTime: U.uTime, uOrigin: U.uOrigin, uUpW: U.uUpW, uField: U.uField, uFilmCol: U.uFilmCol,
    uMotion: { value: 1 }, uBreath: { value: 0 }, uClock: { value: 0 },
  };
  const mat = new THREE.ShaderMaterial({ uniforms, vertexShader: SHELL_VERT, fragmentShader: SHELL_FRAG,
    transparent: true, depthTest: true, depthWrite: false, side: THREE.FrontSide });
  mat.toneMapped = false;
  mat.name = 'cut-bubble-shell';
  return mat;
}
