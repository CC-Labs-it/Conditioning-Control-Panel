/* ============================================================================
 * dome/cut/hud/rails.js - pass 23, lane HUD: the charge rails on the picture's
 * sides (the owner: "we should again, indicate visually even is not looking
 * that those power ups are ready").
 *
 * He looks at the video and the targets, never at his hands or the board. So
 * the two charges hang where his eyes already are: a thin rail along the
 * picture's LEFT edge (the Stillness, the left grip, blue since pass 24) and one along its
 * RIGHT edge (the Laser, the right grip, orange since pass 24, shown once lane
 * BLADE's cut.laser is there). Each:
 *   charging   fills from the foot with the charge
 *   ready      full, brighter toward pale, a little wider; one soft pulse
 *              travels up it once a bar (the song's own bar, readyFx.js barAt)
 *   running    drains from the top as the power-up's time runs out
 * Low motion: steady states only (no pulse, nothing travels).
 *
 * The rails lie on the picture's own sphere (sync/heart.js draws a patch of a
 * sphere round the head), RAILS.gapDeg outside each side edge, RAILS.inM in
 * front of the picture's face, so every target flying nearer covers them.
 *
 * THE PERFORMANCE LAW: one draw for both rails (one small strip mesh, two
 * columns of RAILS.rows quads), normal blended (an ink backing darkens, the fill
 * is the colour capped at the room's luminance: never added light), no texture,
 * compiled with the hud's hidden parts before play. Nothing allocates per frame.
 * ==========================================================================*/

import { STILL } from '../core/flow.js';
import { capLum, END_CAP, toLin } from '../sync/tone.js';
import { ramp } from '../sync/room.js';
import { barAt } from '../play/readyFx.js';
import { cueLin } from './cueColours.js';   // pass 24 (lane CUES): blue for the slow-mo, orange for the Laser

export const RAILS = Object.freeze({
  gapDeg: 1.3,          // outside the picture's side edge (to the rail's middle line)
  wDeg: 0.22,           // the rail's width (0.42 read as a plain pole in the first stills)
  quadDeg: 1.2,         // the strip drawn round it (backing and the ready glow)
  footK: 0,             // the rail runs from the picture's foot ...
  topK: 0,              // ... to the picture's top edge (rounded ends sit inside)
  inM: 0.05,            // metres in front of the picture's face
  rows: 20,             // quads up each rail (it bends with the sphere)
  backA: 0.6,           // the ink backing's cover
  trackA: 0.5,          // the empty track: dark, so the fill level reads while charging
  riseS: 0.3,           // every change eases over this long at least
  pulseW: 0.06,         // the travelling pulse's half length, a share of the rail
  readyWide: 0.5,       // ready: the rail this much wider
});

/** The picture's face before the light shell has said (haze/bus.js HEART_DEFAULT at SHRINK, in degrees). */
const FACE_FALLBACK = Object.freeze({ halfAz: 15.3, halfEl: 27, el: 18, lo: -9, hi: 45 });

/**
 * Where the rails hang for a picture face (degrees, as heartFaceDeg) at r metres: { az (each rail's middle line from
 * the picture's middle, degrees), lo, hi (degrees), dist (m), len (degrees) }. Pure.
 */
export function railPlace(face, r, out = { az: 0, lo: 0, hi: 0, dist: 0, len: 0 }, R = RAILS) {
  const f = face && Number.isFinite(face.halfAz) && Number.isFinite(face.lo) && Number.isFinite(face.hi) ? face : FACE_FALLBACK;
  const h = f.hi - f.lo;
  out.az = f.halfAz + R.gapDeg;
  out.lo = f.lo + h * R.footK;
  out.hi = f.hi - h * R.topK;
  out.len = out.hi - out.lo;
  out.dist = (Number(r) > 1 ? Number(r) : 5) - R.inM;
  return out;
}

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v === v ? v : 0);

/**
 * What one rail shows: side 'left' (the Stillness, cut.still) or 'right' (the Laser, lane BLADE's cut.laser, read
 * behind a guard) at song time t -> out { show (0/1), fill 0..1, ready (bool), run (bool) }. Pure.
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

const VERT = /* glsl */`
attribute float aSide;
attribute float aV;
attribute float aU;
uniform float uAz, uHalfW, uLo, uHi, uR;   // radians and metres
varying float vSide; varying float vV; varying float vU;
void main() {
  vSide = aSide; vV = aV; vU = aU;
  // the picture's own sphere (sync/heart.js PIC_VERT): az to the left is positive there, so the left rail is +uAz
  float az = -aSide * uAz + aU * uHalfW;
  float el = uLo + aV * (uHi - uLo);
  float c = cos(el);
  vec3 p = vec3(-sin(az) * c, sin(el), -cos(az) * c) * uR;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`;

const f3 = (v) => Number(v).toFixed(3);
const FRAG = /* glsl */`
uniform vec4 uL, uRt;     // per rail: fill 0..1, ready 0..1 (eased), the pulse's place 0..1 (negative: none), run 0..1
uniform vec2 uOn;         // per rail shown 0..1
uniform vec3 uColL, uColR, uInk, uPale;
uniform float uAlpha, uLen;
varying float vSide; varying float vV; varying float vU;
vec3 C = vec3(0.0);
float A = 0.0;
void over(vec3 c, float k) { k = clamp(k, 0.0, 1.0); C = C * (1.0 - k) + c * k; A = A * (1.0 - k) + k; }
float inside(float d, float soft) { return 1.0 - smoothstep(-soft, soft, d); }
void main() {
  bool left = vSide < 0.0;
  vec4 s = left ? uL : uRt;
  float on = left ? uOn.x : uOn.y;
  if (on < 0.003) discard;
  vec3 col = left ? uColL : uColR;
  // the rail as a capsule in degrees: x across, y along (0 at the foot)
  float x = vU * ${f3(RAILS.quadDeg / 2)}, y = vV * uLen;
  float r = ${f3(RAILS.wDeg / 2)} * (1.0 + ${f3(RAILS.readyWide)} * s.y);
  float yy = clamp(y, r, uLen - r);
  float d = length(vec2(x, y - yy)) - r;
  over(uInk, inside(d - 0.16, 0.12) * ${f3(RAILS.backA)});            // the ink backing: reads over any tile of the dome
  over(uInk * 0.5, inside(d, 0.02) * ${f3(RAILS.trackA)});           // the empty track: darker than the backing
  float fill = 1.0 - smoothstep(s.x - 0.006, s.x + 0.006, vV);
  // the fill: a bright core with a soft falloff to the rail's edge (a lit filament, not a pole)
  float ax = abs(x) / r;
  float body = inside(d, 0.025) * (0.55 + 0.45 * exp(-ax * ax * 2.5));
  float core = exp(-ax * ax * 9.0);
  vec3 fc = mix(col, uPale, 0.25 * s.y);
  over(fc, body * fill * (0.8 + 0.2 * s.y));
  over(mix(col, uPale, 0.7), core * fill * inside(d, 0.025) * (0.5 + 0.35 * s.y));
  // ready: a soft glow round the full rail, and the pulse climbing it once a bar as a brighter, wider band
  over(col, inside(d - 0.28, 0.24) * s.y * 0.3 * (1.0 - inside(d, 0.025)));
  if (s.z >= 0.0) {
    float k = exp(-pow((vV - s.z) / ${f3(RAILS.pulseW)}, 2.0));
    over(col, inside(d - 0.22, 0.14) * k * 0.55 * s.y);
    over(uPale, inside(d - 0.04, 0.04) * k * 0.95 * s.y);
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
 * { show 0..1, face (degrees, as heartFaceDeg), r, cut, t, low 0..1, tone (cut.tone, for the laser's colour) }.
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
    uL: { value: new THREE.Vector4(0, 0, -1, 0) }, uRt: { value: new THREE.Vector4(0, 0, -1, 0) }, uOn: { value: new THREE.Vector2() },
    uColL: { value: new THREE.Color(RAIL_BLUE.r, RAIL_BLUE.g, RAIL_BLUE.b) }, uColR: { value: new THREE.Color(RAIL_ORANGE.r, RAIL_ORANGE.g, RAIL_ORANGE.b) },
    uInk: { value: new THREE.Color(INK_LIN.r, INK_LIN.g, INK_LIN.b) }, uPale: { value: new THREE.Color(PALE_LIN.r, PALE_LIN.g, PALE_LIN.b) },
    uAlpha: { value: 0 }, uLen: { value: 30 },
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
  const bar = { bar: 0, phase: 0 };
  const st = { alpha: 0, onL: 0, onR: 0, fillL: 0, fillR: 0, readyL: 0, readyR: 0, wasL: false, wasR: false, wasRunL: false, wasRunR: false, readies: 0, pulse: -1 };
  // a fill eases toward its level, but a ready snaps full (it was already nearly full) and a new run's drain starts full
  const easeFill = (cur, want, dt) => ramp(cur, want, dt, RAILS.riseS, RAILS.riseS);

  function frame(dt, v) {
    const d = dt > 0 ? dt : 0;
    const show = Math.max(0, Math.min(1, Number(v.show) || 0));
    st.alpha = ramp(st.alpha, show, d, RAILS.riseS, RAILS.riseS);
    U.uAlpha.value = st.alpha;
    mesh.visible = st.alpha > 0.003;
    if (!mesh.visible) return;
    const cut = v.cut || {};
    const t = Number.isFinite(v.t) ? v.t : 0;
    const low = (Number(v.low) || 0) > 0.5;
    railPlace(v.face, v.r, place);
    U.uAz.value = place.az * DEG; U.uLo.value = place.lo * DEG; U.uHi.value = place.hi * DEG; U.uR.value = place.dist; U.uLen.value = place.len;
    const anyReady = !!(cut.still && cut.still.ready) || !!(cut.laser && cut.laser.ready);
    const phase = anyReady && !low && cut.grid ? barAt(cut.grid, t, bar).phase : -1;
    st.pulse = phase;
    // the Stillness (left)
    railLevel('left', cut, t, lv);
    st.onL = ramp(st.onL, lv.show, d, RAILS.riseS, RAILS.riseS);
    st.fillL = lv.run && !st.wasRunL ? 1 : easeFill(st.fillL, lv.fill, d);
    st.wasRunL = lv.run;
    st.readyL = ramp(st.readyL, lv.ready ? 1 : 0, d, RAILS.riseS, RAILS.riseS);
    if (lv.ready && !st.wasL) st.readies++;
    st.wasL = lv.ready;
    U.uL.value.set(st.fillL, st.readyL, lv.ready ? phase : -1, lv.run ? 1 : 0);
    // the Laser (right), only once lane BLADE's cut.laser is there
    railLevel('right', cut, t, lv);
    st.onR = ramp(st.onR, lv.show, d, RAILS.riseS, RAILS.riseS);
    st.fillR = lv.run && !st.wasRunR ? 1 : easeFill(st.fillR, lv.fill, d);
    st.wasRunR = lv.run;
    st.readyR = ramp(st.readyR, lv.ready ? 1 : 0, d, RAILS.riseS, RAILS.riseS);
    if (lv.ready && !st.wasR) st.readies++;
    st.wasR = lv.ready;
    U.uRt.value.set(st.fillR, st.readyR, lv.ready ? phase : -1, lv.run ? 1 : 0);
    U.uOn.value.set(st.onL, st.onR);
    // pass 24 (lane CUES): the Laser's rail is orange (fixed), no longer the preset's second colour
  }

  const r2 = (x) => Math.round(x * 100) / 100;
  return {
    mesh, frame,
    stats: () => ({
      visible: mesh.visible, draws: mesh.visible ? 1 : 0, alpha: r2(st.alpha), tris: index.length / 3,
      left: { on: r2(st.onL), fill: r2(st.fillL), ready: r2(st.readyL) }, right: { on: r2(st.onR), fill: r2(st.fillR), ready: r2(st.readyR) },
      pulse: r2(st.pulse), readies: st.readies,
      place: { az: r2(place.az), lo: r2(place.lo), hi: r2(place.hi), dist: r2(place.dist) },
    }),
    dispose() { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mat.dispose(); },
  };
}
