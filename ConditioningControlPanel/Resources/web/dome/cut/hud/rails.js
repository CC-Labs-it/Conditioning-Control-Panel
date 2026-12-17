/* ============================================================================
 * dome/cut/hud/rails.js - pass 23, lane HUD: the charge rails on the picture's
 * sides (the owner: "we should again, indicate visually even is not looking
 * that those power ups are ready").
 *
 * Pass 25, lane CUES: the thin rails became two real PROGRESS BARS (the owner:
 * "add visible progress bars on the left right of the video that fill up ,
 * those are our power up indicators, so blue and orage, they glow for a moment
 * when ready , and deplete when used up"). Each stands just outside one side
 * edge of the picture, the picture's full height, RAILS.wDeg wide:
 *   always     a dark track with a pale outline (it reads empty too), and at
 *              its foot a square cap with the grip's letter (L on the left for
 *              the slow-mo, R on the right for the Laser), so he learns which
 *              hand
 *   charging   the fill rises from the cap with the charge (blue on the left,
 *              the Stillness / slow-mo, cut.still; orange on the right, the
 *              Laser, cut.laser), a light edge on its top
 *   ready      the moment: a bright pulse runs up the bar (RAILS.climbS) and
 *              blooms at its top (to RAILS.pulseS, about a second), then the
 *              bar stays full with a soft steady glow round it
 *   running    the fill drains from the top as the power-up's time runs out,
 *              the emptied part a faint ghost of the colour, so the drain reads
 * Low motion: the steady states only (no pulse, no bloom).
 *
 * The bars lie on the picture's own sphere (sync/heart.js draws a patch of a
 * sphere round the head), RAILS.gapDeg outside each side edge (to the bar's
 * middle line), RAILS.inM in front of the picture's face, so every target
 * flying nearer covers them. They end at the picture's foot and top edge, so
 * they clear the waveform under the picture and the scoreboard over it (the
 * bloom above the top stays beside the board, never over it). The dome's floor
 * (opaque, ROOM.floorY in the room's world, 1.2 m under the eye) hides the
 * lower part of a tall picture and of anything beside it at 5 m; each bar's
 * foot (its grip letter) is lifted to where its line comes out of the floor
 * (floorCutEl), so the letter and the fill's start are always seen.
 *
 * THE PERFORMANCE LAW: one draw for both bars (one small strip mesh, two
 * columns of RAILS.rows quads), normal blended (an ink backing darkens, the
 * colours are capped at the room's luminance: never added light), no texture
 * (the letters are distance fields in the shader), compiled with the hud's
 * hidden parts before play. Nothing allocates per frame.
 * ==========================================================================*/

import { STILL } from '../core/flow.js';
import { capLum, END_CAP, toLin } from '../sync/tone.js';
import { ramp } from '../sync/room.js';
import { cueLin } from './cueColours.js';   // pass 24 (lane CUES): blue for the slow-mo, orange for the Laser

export const RAILS = Object.freeze({
  gapDeg: 1.4,          // outside the picture's side edge (to the bar's middle line; pass 27: 1.0 before, the wider bar keeps its clearance)
  wDeg: 1.0,            // the bar's width (pass 26, the owner: "the bars on the sides are Huge, makes them waaaay smaller"; pass 25 was 1.6; pass 27: "lets make the bars on the side of the video larger", 0.5 before)
  minAzDeg: 21,         // pass 27 (director): never nearer the middle than this, so the cards flying over a portrait picture's play field do not hide the bars
  lenShare: 0.65,       // pass 26: the bar stands this share of the picture's height, about its middle (pass 27: 0.4 before)
  quadDeg: 2.8,         // the strip drawn round it (backing and the glow)
  footPadDeg: 0.4,      // the strip reaches this far under the picture's foot (the backing's edge) ...
  topPadDeg: 1.0,       // ... and this far over its top edge (the bloom)
  inM: 0.05,            // metres in front of the picture's face
  rows: 20,             // quads up each bar (it bends with the sphere)
  cornerDeg: 0.2,       // the bar's rounded corners
  capDeg: 1.0,          // the square cap at the foot that holds the grip's letter
  inset: 0.13,          // the fill sits this far inside the outline
  backA: 0.55,          // the ink halo behind the bar (reads over any tile of the dome)
  trackA: 0.8,          // the empty track: dark
  outlineA: 0.85,       // the pale outline, always
  ghostA: 0.22,         // the drained part's faint colour while the power-up runs
  glowA: 0.35,          // the steady glow round a full bar
  riseS: 0.3,           // every change eases over this long at least
  climbS: 0.55,         // the moment of ready: the pulse climbs the bar this long ...
  pulseS: 1.05,         // ... and blooms at its top until this long after the moment
  floorClearM: 0.05,    // a bar starts this far over the dome's floor (metres) ...
  floorLiftDeg: 0.6,    // ... plus this much, so the letter clears the floor's rim
});

/**
 * Where a bar's middle line comes out of the floor: the lowest elevation (degrees, lo..hi) whose point of the bar
 * stands at least `clear` metres over the floor plane y = floorY of the room's world. m: the 16 elements (column
 * major, as THREE.Matrix4.elements) taking the bar's parent space to the room's world space; side -1 left, +1 right;
 * azDeg the bar's middle line, r its distance. lo when nothing hides it (or no matrix), hi when all of it is under. Pure.
 */
export function floorCutEl(m, side, azDeg, lo, hi, r, floorY = 0, clear = 0.05) {
  if (!m || !(hi > lo)) return lo;
  const az = -side * azDeg * DEG;
  const sa = Math.sin(az), ca = Math.cos(az);
  const yOf = (elDeg) => {
    const el = elDeg * DEG, c = Math.cos(el);
    const x = -sa * c * r, y = Math.sin(el) * r, z = -ca * c * r;
    return m[1] * x + m[5] * y + m[9] * z + m[13] - floorY - clear;
  };
  if (yOf(lo) >= 0) return lo;
  if (yOf(hi) < 0) return hi;
  let a = lo, b = hi;
  for (let i = 0; i < 18; i++) { const c = (a + b) / 2; if (yOf(c) >= 0) b = c; else a = c; }
  return b;
}

/** The picture's face before the light shell has said (haze/bus.js HEART_DEFAULT at SHRINK, in degrees). */
const FACE_FALLBACK = Object.freeze({ halfAz: 15.3, halfEl: 27, el: 18, lo: -9, hi: 45 });

/**
 * Where the bars hang for a picture face (degrees, as heartFaceDeg) at r metres: { az (each bar's middle line from
 * the picture's middle, degrees), lo, hi (degrees), dist (m), len (degrees) }. Pure.
 */
export function railPlace(face, r, out = { az: 0, lo: 0, hi: 0, dist: 0, len: 0 }, R = RAILS) {
  const f = face && Number.isFinite(face.halfAz) && Number.isFinite(face.lo) && Number.isFinite(face.hi) ? face : FACE_FALLBACK;
  out.az = Math.max(f.halfAz + R.gapDeg, Number.isFinite(R.minAzDeg) ? R.minAzDeg : 0);
  const share = Number.isFinite(R.lenShare) && R.lenShare > 0 && R.lenShare <= 1 ? R.lenShare : 1;
  const mid = (f.lo + f.hi) / 2, half = (f.hi - f.lo) * share / 2;
  out.lo = mid - half;
  out.hi = mid + half;
  out.len = out.hi - out.lo;
  out.dist = (Number(r) > 1 ? Number(r) : 5) - R.inM;
  return out;
}

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v === v ? v : 0);

/**
 * What one bar shows: side 'left' (the Stillness, cut.still) or 'right' (the Laser, cut.laser, read behind a guard)
 * at song time t -> out { show (0/1), fill 0..1, ready (bool), run (bool) }. Pure.
 *   charging: fill = the charge; ready: fill 1; running: fill = the time left (draining); the Stillness's catch-up
 *   after a hold: empty (the charge starts again from nothing).
 */
export function railLevel(side, cut, t, out = { show: 0, fill: 0, ready: false, run: false }) {
  out.show = 0; out.fill = 0; out.ready = false; out.run = false;
  if (!cut) return out;
  if (side === 'left') {
    const S = cut.still;
    if (!S) return out;
    out.show = 1;
    if (S.on) { out.run = true; out.fill = clamp01((Number(S.left) || 0) / STILL.beats); }
    else if (S.catching) out.fill = 0;
    else { out.ready = !!S.ready; out.fill = out.ready ? 1 : clamp01(Number(S.charge) || 0); }
    return out;
  }
  const L = cut.laser;
  if (!L) return out;
  out.show = 1;
  if (L.on) {
    out.run = true;
    const span = (Number(L.until) || 0) - (Number(L.since) || 0);
    out.fill = span > 0 && Number.isFinite(t) ? clamp01(((Number(L.until) || 0) - t) / span) : 0;
  } else { out.ready = !!L.ready; out.fill = out.ready ? 1 : clamp01(Number(L.charge) || 0); }
  return out;
}

/**
 * The moment of ready's look at `age` seconds (age < 0: none) -> { front 0..1 (the pulse's place up the fill),
 * band 0..1 (the pulse's strength), bloom 0..1 (the top's bloom) }. Pure.
 */
export function pulseAt(age, out = { front: 0, band: 0, bloom: 0 }) {
  out.front = 0; out.band = 0; out.bloom = 0;
  if (!(age >= 0) || age > RAILS.pulseS) return out;
  const u = clamp01(age / RAILS.climbS);
  out.front = u * u * (3 - 2 * u);
  out.band = 1 - clamp01((age - RAILS.climbS) / 0.15);
  const up = clamp01((age - (RAILS.climbS - 0.1)) / 0.2), down = clamp01((age - (RAILS.climbS + 0.1)) / (RAILS.pulseS - RAILS.climbS - 0.1));
  out.bloom = up * (1 - down * down * (3 - 2 * down));
  return out;
}

const VERT = /* glsl */`
attribute float aSide;
attribute float aV;
attribute float aU;
uniform float uAz, uHalfW, uLo, uHi, uR, uPadF, uPadT;   // radians and metres
varying float vSide; varying float vY; varying float vX;
void main() {
  vSide = aSide;
  // the picture's own sphere (sync/heart.js PIC_VERT): az to the left is positive there, so the left bar is +uAz
  float az = -aSide * uAz + aU * uHalfW;
  float el = (uLo - uPadF) + aV * ((uHi + uPadT) - (uLo - uPadF));
  vX = -aU * ${(RAILS.quadDeg / 2).toFixed(3)};   // +aU is to the LEFT on this sphere: vX grows to the right, or the letters read mirrored
  vY = (el - uLo) * ${(180 / Math.PI).toFixed(6)};   // degrees up from the picture's foot
  float c = cos(el);
  vec3 p = vec3(-sin(az) * c, sin(el), -cos(az) * c) * uR;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`;

const f3 = (v) => Number(v).toFixed(3);
const FRAG = /* glsl */`
uniform vec4 uL, uRt;     // per bar: fill 0..1, ready 0..1 (eased), the moment's front 0..1, run 0..1
uniform vec4 uML, uMR;    // per bar: the moment's band, bloom (0..1), unused, unused
uniform vec2 uOn;         // per bar shown 0..1
uniform vec3 uColL, uColR, uInk, uPale;
uniform float uAlpha, uLen;
uniform vec2 uFoot;       // per bar: where it comes out of the floor, degrees over the picture's foot
varying float vSide; varying float vY; varying float vX;
vec3 C = vec3(0.0);
float A = 0.0;
void over(vec3 c, float k) { k = clamp(k, 0.0, 1.0); C = C * (1.0 - k) + c * k; A = A * (1.0 - k) + k; }
float inside(float d, float soft) { return 1.0 - smoothstep(-soft, soft, d); }
float box(vec2 p, vec2 h, float r) { vec2 q = abs(p) - h + r; return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r; }
float seg(vec2 p, vec2 a, vec2 b) { vec2 pa = p - a, ba = b - a; float h = clamp(dot(pa, ba) / dot(ba, ba), 0.0, 1.0); return length(pa - ba * h); }
float glyphL(vec2 p) { return min(seg(p, vec2(-0.2, -0.42), vec2(-0.2, 0.42)), seg(p, vec2(-0.2, -0.42), vec2(0.26, -0.42))); }
float glyphR(vec2 p) {
  float d = seg(p, vec2(-0.24, -0.42), vec2(-0.24, 0.42));
  d = min(d, seg(p, vec2(-0.24, 0.42), vec2(0.02, 0.42)));
  d = min(d, seg(p, vec2(-0.24, 0.0), vec2(0.02, 0.0)));
  vec2 c = p - vec2(0.02, 0.21);
  if (c.x > 0.0) d = min(d, abs(length(c) - 0.21));
  d = min(d, seg(p, vec2(-0.02, 0.0), vec2(0.27, -0.42)));
  return d;
}
void main() {
  bool left = vSide < 0.0;
  vec4 s = left ? uL : uRt;
  vec4 mo = left ? uML : uMR;
  float on = left ? uOn.x : uOn.y;
  if (on < 0.003) discard;
  vec3 col = left ? uColL : uColR;
  float hw = ${f3(RAILS.wDeg / 2)};
  float foot = left ? uFoot.x : uFoot.y;
  float d = box(vec2(vX, vY - (uLen + foot) * 0.5), vec2(hw, max(uLen - foot, 0.1) * 0.5), ${f3(RAILS.cornerDeg)});
  over(uInk, inside(d - 0.22, 0.2) * ${f3(RAILS.backA)});      // the ink halo: reads over any tile of the dome
  over(uInk, inside(d, 0.03) * ${f3(RAILS.trackA)});           // the dark track
  // the fill, from the cap to the top, inside the outline
  float y0 = foot + ${f3(RAILS.capDeg + 0.12)}, y1 = uLen - ${f3(RAILS.inset)};
  float fy = y0 + s.x * (y1 - y0);
  float inX = 1.0 - smoothstep(hw - ${f3(RAILS.inset + 0.04)}, hw - ${f3(RAILS.inset)}, abs(vX));
  float above0 = smoothstep(y0 - 0.03, y0 + 0.03, vY);
  float fill = inX * above0 * (1.0 - smoothstep(fy - 0.04, fy + 0.04, vY)) * step(0.002, s.x);
  float ax = abs(vX) / (hw - ${f3(RAILS.inset)});
  over(mix(col, uPale, 0.18 * (1.0 - ax * ax) + 0.22 * s.y), fill * 0.95);
  // the drained part while the power-up runs: a faint ghost of the colour, so the drain reads
  float ghost = inX * smoothstep(fy - 0.04, fy + 0.04, vY) * (1.0 - smoothstep(y1 - 0.03, y1 + 0.03, vY)) * above0;
  over(col, ghost * ${f3(RAILS.ghostA)} * s.w);
  // the fill's light top edge while it charges or drains
  over(mix(col, uPale, 0.6), inX * exp(-pow((vY - fy) / 0.1, 2.0)) * step(0.01, s.x) * (1.0 - s.y) * 0.8);
  // the pale outline, always
  over(uPale, (1.0 - smoothstep(0.03, 0.075, abs(d))) * ${f3(RAILS.outlineA)});
  // the cap: a pale line over it and the grip's letter (L the left hand, R the right)
  over(uPale, inX * exp(-pow((vY - foot - ${f3(RAILS.capDeg)}) / 0.05, 2.0)) * 0.55);
  vec2 gp = vec2(vX, vY - foot - ${f3(RAILS.capDeg * 0.5 + 0.03)}) / ${f3(RAILS.capDeg * 0.64)};
  float gd = left ? glyphL(gp) : glyphR(gp);
  over(mix(col, uPale, 0.6), 1.0 - smoothstep(0.07, 0.12, gd));
  // ready: a soft steady glow round the full bar
  float outside = 1.0 - inside(d, 0.03);
  over(col, inside(d - 0.55, 0.45) * outside * ${f3(RAILS.glowA)} * s.y);
  // the moment of ready: a bright band runs up the fill, then the top blooms
  if (mo.x > 0.003 || mo.y > 0.003) {
    float front = y0 + s.z * (y1 - y0);
    float band = exp(-pow((vY - front) / 1.1, 2.0)) * mo.x;
    over(col, band * inside(d - 0.6, 0.4) * outside * 0.7);
    over(uPale, band * inX * 0.85);
    float r = length(vec2(vX, vY - y1));
    over(col, exp(-pow(r / 1.5, 2.0)) * mo.y * 0.8);
    over(uPale, exp(-pow(r / 0.6, 2.0)) * mo.y * 0.9);
  }
  float a = A * uAlpha * on;
  if (a < 0.003) discard;
  gl_FragColor = vec4(C / max(A, 1e-4), a);
  #include <colorspace_fragment>
}`;

const hexLin = (hex) => { const n = parseInt(String(hex).replace('#', ''), 16); return { r: toLin(((n >> 16) & 255) / 255), g: toLin(((n >> 8) & 255) / 255), b: toLin((n & 255) / 255) }; };
/** Pass 24 (lane CUES): the slow-mo's blue and the Laser's orange (hud/cueColours.js), capped as the board's sockets. */
export const RAIL_BLUE = Object.freeze(capLum(cueLin('slow'), END_CAP * 1.6));
export const RAIL_ORANGE = Object.freeze(capLum(cueLin('laser'), END_CAP * 1.6));
const PALE_LIN = Object.freeze(capLum(hexLin('#ffe8f4'), END_CAP * 1.6));
const INK_LIN = Object.freeze(hexLin('#0e0614'));
const DEG = Math.PI / 180;

/**
 * createRails({ THREE, parent, renderOrder }) -> { mesh, frame(dt, v), stats(), dispose() }. v (read, never kept):
 * { show 0..1, face (degrees, as heartFaceDeg), r, cut, t, low 0..1, tone }.
 */
export function createRails({ THREE, parent, renderOrder = 60 }) {
  const N = RAILS.rows, per = (N + 1) * 2, n = per * 2;
  const aSide = new Float32Array(n), aV = new Float32Array(n), aU = new Float32Array(n);
  const index = [];
  for (let s = 0; s < 2; s++) {
    for (let i = 0; i <= N; i++) {
      const v = s * per + i * 2;
      aSide[v] = aSide[v + 1] = s === 0 ? -1 : 1;
      aV[v] = aV[v + 1] = i / N;
      aU[v] = -1; aU[v + 1] = 1;
      if (i < N) index.push(v, v + 2, v + 1, v + 1, v + 2, v + 3);
    }
  }
  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.BufferAttribute(new Float32Array(n * 3), 3));
  geo.setAttribute('aSide', new THREE.BufferAttribute(aSide, 1));
  geo.setAttribute('aV', new THREE.BufferAttribute(aV, 1));
  geo.setAttribute('aU', new THREE.BufferAttribute(aU, 1));
  geo.setIndex(index);
  const U = {
    uAz: { value: 16 * DEG }, uHalfW: { value: (RAILS.quadDeg / 2) * DEG }, uLo: { value: 0 }, uHi: { value: 0.5 }, uR: { value: 4.95 },
    uPadF: { value: RAILS.footPadDeg * DEG }, uPadT: { value: RAILS.topPadDeg * DEG },
    uL: { value: new THREE.Vector4(0, 0, 0, 0) }, uRt: { value: new THREE.Vector4(0, 0, 0, 0) },
    uML: { value: new THREE.Vector4(0, 0, 0, 0) }, uMR: { value: new THREE.Vector4(0, 0, 0, 0) }, uOn: { value: new THREE.Vector2() },
    uColL: { value: new THREE.Color(RAIL_BLUE.r, RAIL_BLUE.g, RAIL_BLUE.b) }, uColR: { value: new THREE.Color(RAIL_ORANGE.r, RAIL_ORANGE.g, RAIL_ORANGE.b) },
    uInk: { value: new THREE.Color(INK_LIN.r, INK_LIN.g, INK_LIN.b) }, uPale: { value: new THREE.Color(PALE_LIN.r, PALE_LIN.g, PALE_LIN.b) },
    uAlpha: { value: 0 }, uLen: { value: 30 }, uFoot: { value: new THREE.Vector2() },
  };
  const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthWrite: false, depthTest: true, side: THREE.DoubleSide });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'cut-hud-rails';
  mesh.renderOrder = renderOrder;
  mesh.frustumCulled = false;
  mesh.visible = false;
  parent.add(mesh);

  const place = { az: 0, lo: 0, hi: 0, dist: 0, len: 0 };
  const lv = { show: 0, fill: 0, ready: false, run: false };
  const pm = { front: 0, band: 0, bloom: 0 };
  const st = { alpha: 0, onL: 0, onR: 0, fillL: 0, fillR: 0, readyL: 0, readyR: 0, wasL: false, wasR: false, wasRunL: false, wasRunR: false,
    ageL: -1, ageR: -1, readies: 0, moments: 0, footL: 0, footR: 0 };
  const M = new THREE.Matrix4();
  // a fill eases toward its level, but a new run's drain starts full
  const easeFill = (cur, want, dt) => ramp(cur, want, dt, RAILS.riseS, RAILS.riseS);
  const aged = (a, d) => (a >= 0 ? (a + d > RAILS.pulseS ? -1 : a + d) : -1);

  function frame(dt, v) {
    const d = dt > 0 ? dt : 0;
    const show = Math.max(0, Math.min(1, Number(v.show) || 0));
    st.alpha = ramp(st.alpha, show, d, RAILS.riseS, RAILS.riseS);
    U.uAlpha.value = st.alpha;
    mesh.visible = st.alpha > 0.003;
    if (!mesh.visible) { st.ageL = st.ageR = -1; return; }
    const cut = v.cut || {};
    const t = Number.isFinite(v.t) ? v.t : 0;
    const low = (Number(v.low) || 0) > 0.5;
    railPlace(v.face, v.r, place);
    // the floor's cut (pass 25): the room's world from the bar's parent, no allocation
    let cutL = place.lo, cutR = place.lo;
    if (v.world && v.world.matrixWorld && parent.matrixWorld) {
      M.copy(v.world.matrixWorld).invert().multiply(parent.matrixWorld);
      const lim = place.lo + place.len * 0.6, fy = Number(v.floorY) || 0;
      const kL = floorCutEl(M.elements, -1, place.az, place.lo, place.hi, place.dist, fy, RAILS.floorClearM);
      const kR = floorCutEl(M.elements, 1, place.az, place.lo, place.hi, place.dist, fy, RAILS.floorClearM);
      cutL = Math.min(lim, kL > place.lo ? kL + RAILS.floorLiftDeg : kL);
      cutR = Math.min(lim, kR > place.lo ? kR + RAILS.floorLiftDeg : kR);
    }
    st.footL = cutL - place.lo; st.footR = cutR - place.lo;
    U.uFoot.value.set(st.footL, st.footR);
    U.uAz.value = place.az * DEG; U.uLo.value = place.lo * DEG; U.uHi.value = place.hi * DEG; U.uR.value = place.dist; U.uLen.value = place.len;
    // the Stillness (left)
    railLevel('left', cut, t, lv);
    st.onL = ramp(st.onL, lv.show, d, RAILS.riseS, RAILS.riseS);
    st.fillL = lv.run && !st.wasRunL ? 1 : easeFill(st.fillL, lv.fill, d);
    st.wasRunL = lv.run;
    st.readyL = ramp(st.readyL, lv.ready ? 1 : 0, d, RAILS.riseS, RAILS.riseS);
    st.ageL = lv.ready ? aged(st.ageL, d) : -1;
    if (lv.ready && !st.wasL) { st.readies++; if (!low) { st.ageL = 0; st.moments++; } }
    st.wasL = lv.ready;
    pulseAt(st.ageL, pm);
    U.uL.value.set(st.fillL, st.readyL, pm.front, lv.run ? 1 : 0);
    U.uML.value.set(pm.band, pm.bloom, 0, 0);
    // the Laser (right), only once cut.laser is there
    railLevel('right', cut, t, lv);
    st.onR = ramp(st.onR, lv.show, d, RAILS.riseS, RAILS.riseS);
    st.fillR = lv.run && !st.wasRunR ? 1 : easeFill(st.fillR, lv.fill, d);
    st.wasRunR = lv.run;
    st.readyR = ramp(st.readyR, lv.ready ? 1 : 0, d, RAILS.riseS, RAILS.riseS);
    st.ageR = lv.ready ? aged(st.ageR, d) : -1;
    if (lv.ready && !st.wasR) { st.readies++; if (!low) { st.ageR = 0; st.moments++; } }
    st.wasR = lv.ready;
    pulseAt(st.ageR, pm);
    U.uRt.value.set(st.fillR, st.readyR, pm.front, lv.run ? 1 : 0);
    U.uMR.value.set(pm.band, pm.bloom, 0, 0);
    U.uOn.value.set(st.onL, st.onR);
  }

  const r2 = (x) => Math.round(x * 100) / 100;
  return {
    mesh, frame,
    stats: () => ({
      visible: mesh.visible, draws: mesh.visible ? 1 : 0, alpha: r2(st.alpha), tris: index.length / 3,
      left: { on: r2(st.onL), fill: r2(st.fillL), ready: r2(st.readyL), moment: r2(st.ageL), run: U.uL.value.w },
      right: { on: r2(st.onR), fill: r2(st.fillR), ready: r2(st.readyR), moment: r2(st.ageR), run: U.uRt.value.w },
      readies: st.readies, moments: st.moments,
      place: { az: r2(place.az), lo: r2(place.lo), hi: r2(place.hi), dist: r2(place.dist), wDeg: RAILS.wDeg, footL: r2(st.footL), footR: r2(st.footR) },
    }),
    dispose() { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mat.dispose(); },
  };
}
