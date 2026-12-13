/* ============================================================================
 * dome/cut/hud/corners.js - pass 24, lane CUES: the corner glows that ride
 * with his view (the owner: "Again we need to have more visual cues that
 * something is UP cooldown wise, lets have a blue hue on the bottom left corner
 * and a orange hue on the bottom right when the cooldown for the special
 * abilities are ready, with a little sfx too for when ready").
 *
 * Pass 25, lane CUES (the owner after pass 24: "the when is ready hint tho might
 * wanna ce a hue around the bottom right corder of our pov , atm i gotta still
 * look up or down to see if they are ready ... and add a little glow around the
 * botto mright of the pov"). Pass 24's glows were brightest about 50 degrees
 * off his line of sight, at the rim of a Quest 3 lens; they are moved in:
 *   BLUE, lower left    while the slow-mo (the left grip, cut.still) is ready
 *   ORANGE, lower right while the Laser (the right grip, cut.laser) is ready
 * each brightest CORNERS.azDeg to its side and -CORNERS.elDeg down (24 and 20:
 * about 31 degrees off the line of sight), a soft wash about 2 x CORNERS.halfDeg
 * across reaching in toward the middle and gone before it (never inside
 * CORNERS.clearDeg of the centre of the view). A dark under-wash sits under each
 * hue (stronger under the orange), so a bright or gold room cannot swallow it.
 * At the moment of ready the glow swells ONCE (bigger and brighter for about a
 * second), then holds a steady glow (no breath since pass 25). Low motion: the
 * steady glow only. Hidden while its power-up runs, while the house is paused (a
 * card, the Y menu: hush()), on the level card and the end card (the phase is
 * not 'play'), in a theater run, while a take records, with flow=off, and on the
 * flat page (no head to ride with).
 *
 * Address knobs (read once at mount, so the director can move them without a
 * rebuild): cornerdeg=<side>,<down> (degrees, e.g. cornerdeg=24,20) and
 * cornergain=<n> (the hue's and the under-wash's cover, 1 = as built).
 *
 * HEAD-LOCK, checked in pass 25: the mesh is a child of xr.head, the
 * PerspectiveCamera the dtrh session (dtrh/engine/xr/session.js afterNav) poses
 * every XR frame with renderer.xr.updateCamera(head); three r169 writes the
 * viewer pose into head.matrix and calls head.updateMatrixWorld(true), so the
 * glow's world matrix follows the pose of the frame it is drawn in, and three's
 * own render() does the same again before drawing. The emulator and the Quest
 * take the same path (both are a WebXR session's viewer pose); the house's own
 * head-locked things (the session's fade and vignette, the help grey) ride the
 * same object.
 *
 * The moment of ready is the moment the glow begins: a ready that lands while a
 * card is up swells (and chimes, hud/index.js) when play resumes, once per ready.
 * A short grace (CORNERS.graceS of play) keeps the chime off a card that comes in
 * the same instant.
 *
 * THE PERFORMANCE LAW: ONE draw for both corners (two small sphere patches of one
 * mesh; with only one side ready the draw range covers that side alone), plain
 * alpha (the hue over its own dark under-wash, composed in the shader), no
 * texture, none at rest, compiled with the hud's hidden parts before play.
 * Nothing allocates per frame.
 * ==========================================================================*/

import { aimReady } from '../play/readyAim.js';
import { cueLin } from './cueColours.js';

export const CORNERS = Object.freeze({
  azDeg: 24,            // the brightest point, degrees to the side of straight ahead (pass 24: 31, plus the quad's lean out)
  elDeg: -20,           // ... and below it (pass 24: -27)
  distM: 1.5,           // how far out it hangs (both eyes at that depth)
  halfDeg: 22,          // the patch reaches this far round the brightest point: a wash about 44 degrees across
  coreDeg: 11,          // the bright middle's size (gaussian, degrees)
  washDeg: 14,          // the soft wash's size
  washK: 0.45,          // the wash's share of the middle's cover
  inkDeg: 11,           // the dark under-wash's size
  clearDeg: 6,          // never inside this of the view's centre (the middle 12 degrees) ...
  clearSoftDeg: 9,      // ... fading in over this much more
  swellGrow: 0.35,      // the swell: this much bigger at its top
  grid: 8,              // cells a side of each patch (it bends with the sphere)
  riseS: 0.4,           // fade in
  fallS: 0.4,           // fade out when the power-up is used
  hushS: 0.3,           // out and back for the house's pause, on real time
  graceS: 0.15,         // of play before the moment counts (a card arriving with it keeps it)
  base: 0.75,           // the settled glow's cover at its brightest point
  swell: 0.95,          // the moment of ready's cover at its top
  swellUpS: 0.3,        // the swell rises this long ...
  swellDownS: 0.8,      // ... and settles this long (about a second in all; nothing faster than 0.3 s)
  breathA: 0,           // pass 25: a steady glow (pass 24 breathed 0.18 once a bar)
  inkL: 0.4,            // the dark under-wash under the blue ...
  inkR: 0.8,            // ... and the stronger one under the orange (a gold room)
  renderOrder: 1002,    // over the room AND its dim sphere (core/boot.js dome-dip, 1001, which darkened them by half), under the cards (1012)
});

/** The address knobs' limits. */
export const CORNER_KNOBS = Object.freeze({ sideMin: 8, sideMax: 45, downMin: 0, downMax: 45, gainMin: 0.2, gainMax: 2 });

const DEG = Math.PI / 180;
const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v === v ? v : 0);
const clampTo = (v, lo, hi) => (v < lo ? lo : v > hi ? hi : v);
const smooth = (x) => { const t = clamp01(x); return t * t * (3 - 2 * t); };

/**
 * The address knobs: cornerdeg=<side>,<down> and cornergain=<n> -> { azDeg, elDeg, gain } (degrees; elDeg negative,
 * below). Anything missing or unreadable keeps the built value; numbers are held inside CORNER_KNOBS. Pure.
 */
export function cornerKnobs(search) {
  const q = search instanceof URLSearchParams ? search : new URLSearchParams(typeof search === 'string' ? search : '');
  const out = { azDeg: CORNERS.azDeg, elDeg: CORNERS.elDeg, gain: 1 };
  const d = q.get('cornerdeg');
  if (d) {
    const [a, b] = String(d).split(',').map((s) => Number(s));
    if (Number.isFinite(a)) out.azDeg = clampTo(Math.abs(a), CORNER_KNOBS.sideMin, CORNER_KNOBS.sideMax);
    if (Number.isFinite(b)) out.elDeg = -clampTo(Math.abs(b), CORNER_KNOBS.downMin, CORNER_KNOBS.downMax);
  }
  const g = Number(q.get('cornergain'));
  if (q.get('cornergain') != null && Number.isFinite(g)) out.gain = clampTo(g, CORNER_KNOBS.gainMin, CORNER_KNOBS.gainMax);
  return out;
}

/** Whether the corners may show at all for this cut (a level plays, Play's own rules on). Pure. */
export function cornersLive(cut) {
  return !!cut && cut.phase === 'play' && !!cut.flowOn && !cut.theater && !cut.recording;
}

/** The swell's share (0..1) at `age` seconds after the moment of ready (age < 0: none). Pure. */
export function swellAt(age) {
  if (!(age >= 0)) return 0;
  if (age < CORNERS.swellUpS) return smooth(age / CORNERS.swellUpS);
  return 1 - smooth((age - CORNERS.swellUpS) / CORNERS.swellDownS);
}

/** The glow's cover (0..1) for a fade `on`, a swell share, a breath 0..1 (0.5 when steady) and low motion. Pure. */
export function coverOf(on, swell, breath, low) {
  const settle = CORNERS.base * (low ? 1 : 1 + CORNERS.breathA * (2 * clamp01(breath) - 1) * (1 - swell));
  const top = low ? settle : settle + (CORNERS.swell - settle) * swell;
  return clamp01(on) * top;
}

/**
 * The glow's shape at a point of the view (degrees from straight ahead: az right, el up) for side -1 / +1 and a swell
 * share: { hue, ink } covers 0..1 before the fade and the gain (the shader's own sums, for the tests). Pure.
 */
export function glowAt(side, az, el, swell = 0, place = CORNERS) {
  const pa = side * place.azDeg, pe = place.elDeg;
  const grow = 1 + CORNERS.swellGrow * clamp01(swell);
  const d2 = (az - pa) * (az - pa) + (el - pe) * (el - pe);
  const core = Math.exp(-d2 / ((CORNERS.coreDeg * grow) ** 2));
  const wash = Math.exp(-d2 / ((CORNERS.washDeg * grow) ** 2));
  const inkG = Math.exp(-d2 / ((CORNERS.inkDeg * grow) ** 2));
  const r = Math.hypot(az, el);
  const clear = smooth((r - CORNERS.clearDeg) / CORNERS.clearSoftDeg);
  const m = Math.max(Math.abs(az - pa), Math.abs(el - pe));
  const edge = 1 - smooth((m - (CORNERS.halfDeg - 7)) / 7);
  return { hue: clamp01((core + CORNERS.washK * wash) / (1 + CORNERS.washK)) * clear * edge, ink: inkG * clear * edge };
}

/**
 * The corners' state, pure (no three.js): createCornerState() -> { side[2], step(dt, cut, live, low, breath) -> moments
 * (a 2-bit mask: 1 the slow-mo's moment of ready, 2 the Laser's, this step), hush(dt, on), cover(i), stats() }.
 * live: the corners may show (cornersLive and a head to ride with); breath 0..1 from the song's bar (unused since
 * pass 25: breathA is 0).
 */
export function createCornerState() {
  const side = [0, 1].map(() => ({ on: 0, ready: false, held: 0, done: false, age: -1, cover: 0, moments: 0 }));
  const H = { k: 0, on: false };   // the pause: 1 = fully hushed
  return {
    side,
    get hushK() { return H.k; },
    step(dt, cut, live, low = false, breath = 0.5) {
      const d = dt > 0 ? dt : 0;
      let moments = 0;
      for (let i = 0; i < 2; i++) {
        const s = side[i];
        const r = aimReady(i === 0 ? 'left' : 'right', cut);
        if (!r) { s.ready = false; s.done = false; s.held = 0; s.age = -1; }
        else s.ready = true;
        const want = r && live && !H.on;
        if (want) s.held += d; else s.held = 0;
        if (want && !s.done && s.held >= CORNERS.graceS) { s.done = true; s.age = 0; s.moments++; moments |= 1 << i; }
        const show = want && s.done;
        s.on = show ? Math.min(1, s.on + d / CORNERS.riseS) : Math.max(0, s.on - d / CORNERS.fallS);
        if (s.age >= 0) { s.age += d; if (s.age > CORNERS.swellUpS + CORNERS.swellDownS) s.age = -1; }
        s.cover = coverOf(s.on, low ? 0 : swellAt(s.age), breath, low);
      }
      return moments;
    },
    /** The house's pause, every frame on real time (also while the lanes' frames are held). True on the frame it begins. */
    hush(dt, on) {
      const d = dt > 0 ? dt : 0;
      const began = !!on && !H.on;
      H.on = !!on;
      H.k = on ? Math.min(1, H.k + d / CORNERS.hushS) : Math.max(0, H.k - d / CORNERS.hushS);
      if (on) for (const s of side) s.held = 0;
      return began;
    },
    cover(i) { return side[i].cover * (1 - H.k); },
    stats: () => ({ left: { on: +side[0].on.toFixed(2), cover: +(side[0].cover * (1 - H.k)).toFixed(3), moments: side[0].moments },
      right: { on: +side[1].on.toFixed(2), cover: +(side[1].cover * (1 - H.k)).toFixed(3), moments: side[1].moments }, hush: +H.k.toFixed(2) }),
  };
}

/** A point of the view (degrees: az right, el up) at the corners' distance, in the head's own space (x right, y up, -z ahead). Pure. */
export function headPoint(azDeg, elDeg, out = { x: 0, y: 0, z: 0 }) {
  const az = azDeg * DEG, el = elDeg * DEG, D = CORNERS.distM;
  out.x = D * Math.cos(el) * Math.sin(az); out.y = D * Math.sin(el); out.z = -D * Math.cos(el) * Math.cos(az);
  return out;
}

/** Where a corner's brightest point sits in the head's own space, metres. side -1 left, +1 right. Pure. */
export function cornerCentre(side, out = { x: 0, y: 0, z: 0 }, place = CORNERS) {
  return headPoint(side * place.azDeg, place.elDeg, out);
}

/**
 * One corner's patch: (grid + 1)^2 points of the sphere round the head, halfDeg round its brightest point, as
 * { pts: [[x, y, z], ...] (head space), ang: [[az, el], ...] (degrees) }, row by row. Pure.
 */
export function cornerPatch(side, place = CORNERS) {
  const N = CORNERS.grid, H = CORNERS.halfDeg, pts = [], ang = [];
  const p = { x: 0, y: 0, z: 0 };
  for (let j = 0; j <= N; j++) {
    for (let i = 0; i <= N; i++) {
      const az = side * place.azDeg + (i / N * 2 - 1) * H;
      const el = Math.max(-80, Math.min(80, place.elDeg + (j / N * 2 - 1) * H));
      headPoint(az, el, p);
      pts.push([p.x, p.y, p.z]); ang.push([az, el]);
    }
  }
  return { pts, ang };
}

const f3 = (v) => Number(v).toFixed(3);
const VERT = /* glsl */`
attribute vec2 aAng;
attribute float aSide;
varying vec2 vAng;
varying float vSide;
void main() {
  vAng = aAng; vSide = aSide;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;

const FRAG = /* glsl */`
uniform vec2 uK, uSw, uInk;
uniform vec4 uP;            // the brightest point (az, el) of the left and the right, degrees
uniform vec3 uColL, uColR, uInkC, uPale;
varying vec2 vAng;
varying float vSide;
void main() {
  float left = step(vSide, 0.0);
  float k = mix(uK.y, uK.x, left);
  if (k < 0.003) discard;
  float sw = mix(uSw.y, uSw.x, left);
  float grow = 1.0 + ${f3(CORNERS.swellGrow)} * sw;
  vec2 p = mix(uP.zw, uP.xy, left);
  vec2 d = vAng - p;
  float d2 = dot(d, d);
  float core = exp(-d2 / pow(${f3(CORNERS.coreDeg)} * grow, 2.0));
  float wash = exp(-d2 / pow(${f3(CORNERS.washDeg)} * grow, 2.0));
  float inkG = exp(-d2 / pow(${f3(CORNERS.inkDeg)} * grow, 2.0));
  // never over the middle of the view, and nothing at the patch's own edge (no shape to read)
  float clear = smoothstep(${f3(CORNERS.clearDeg)}, ${f3(CORNERS.clearDeg + CORNERS.clearSoftDeg)}, length(vAng));
  float m = max(abs(d.x), abs(d.y));
  float edge = 1.0 - smoothstep(${f3(CORNERS.halfDeg - 7)}, ${f3(CORNERS.halfDeg)}, m);
  float hue = clamp((core + ${f3(CORNERS.washK)} * wash) / ${f3(1 + CORNERS.washK)}, 0.0, 1.0) * clear * edge;
  float ai = clamp(inkG * clear * edge * mix(uInk.y, uInk.x, left) * min(k / ${f3(CORNERS.base)}, 1.0), 0.0, 0.95);
  float ac = clamp(hue * k, 0.0, 1.0);
  // the hue over its own dark under-wash, as one plain-alpha colour (the ink first, the hue over it)
  float a = 1.0 - (1.0 - ai) * (1.0 - ac);
  if (a < 0.003) discard;
  vec3 col = mix(mix(uColR, uColL, left), uPale, 0.3 * sw * core);
  vec3 c = (col * ac + uInkC * ai * (1.0 - ac)) / a;
  gl_FragColor = vec4(c, a);
  #include <colorspace_fragment>
}`;

/**
 * createCorners({ THREE, parent, place }) -> { mesh, state, frame(dt, cut, live, low, breath) -> moments, hush(dt, on) -> began,
 * stats(), dispose() }. parent: the head (xr.head); none = no mesh, the state still runs (node tests). place: cornerKnobs().
 */
export function createCorners({ THREE, parent = null, place = null }) {
  const P = place && Number.isFinite(place.azDeg) && Number.isFinite(place.elDeg) ? place : { azDeg: CORNERS.azDeg, elDeg: CORNERS.elDeg, gain: 1 };
  const gain = Number.isFinite(P.gain) ? P.gain : 1;
  const state = createCornerState();
  let mesh = null, geo = null, mat = null, U = null, perSide = 0;
  if (THREE && parent) {
    const N = CORNERS.grid, nv = (N + 1) * (N + 1);
    const pos = new Float32Array(2 * nv * 3), ang = new Float32Array(2 * nv * 2), sd = new Float32Array(2 * nv);
    const index = [];
    for (let s = 0; s < 2; s++) {
      const { pts, ang: a } = cornerPatch(s === 0 ? -1 : 1, P);
      for (let v = 0; v < nv; v++) {
        const o = s * nv + v;
        pos.set(pts[v], o * 3); ang[o * 2] = a[v][0]; ang[o * 2 + 1] = a[v][1]; sd[o] = s === 0 ? -1 : 1;
      }
      for (let j = 0; j < N; j++) for (let i = 0; i < N; i++) {
        const v0 = s * nv + j * (N + 1) + i, v1 = v0 + 1, v2 = v0 + N + 1, v3 = v2 + 1;
        index.push(v0, v1, v2, v2, v1, v3);
      }
    }
    perSide = N * N * 6;
    geo = new THREE.BufferGeometry();
    geo.setAttribute('position', new THREE.BufferAttribute(pos, 3));
    geo.setAttribute('aAng', new THREE.BufferAttribute(ang, 2));
    geo.setAttribute('aSide', new THREE.BufferAttribute(sd, 1));
    geo.setIndex(index);
    const bl = cueLin('slow'), or = cueLin('laser');
    U = {
      uK: { value: new THREE.Vector2() }, uSw: { value: new THREE.Vector2() },
      uInk: { value: new THREE.Vector2(Math.min(0.95, CORNERS.inkL * gain), Math.min(0.95, CORNERS.inkR * gain)) },
      uP: { value: new THREE.Vector4(-P.azDeg, P.elDeg, P.azDeg, P.elDeg) },
      uColL: { value: new THREE.Color(bl.r, bl.g, bl.b) }, uColR: { value: new THREE.Color(or.r, or.g, or.b) },
      uInkC: { value: new THREE.Color(0.012, 0.006, 0.02) },
      uPale: { value: new THREE.Color(0.95, 0.95, 1) },
    };
    mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthWrite: false, depthTest: false, side: THREE.DoubleSide });
    mat.toneMapped = false;
    mesh = new THREE.Mesh(geo, mat);
    mesh.name = 'cut-hud-corners';
    mesh.renderOrder = CORNERS.renderOrder;
    mesh.frustumCulled = false;
    mesh.visible = false;
    parent.add(mesh);
  }
  let shown = 0;
  function paint() {
    if (!mesh) return;
    const a = Math.min(1, state.cover(0) * gain), b = Math.min(1, state.cover(1) * gain);
    U.uK.value.set(a, b);
    U.uSw.value.set(state.side[0].age >= 0 ? swellAt(state.side[0].age) : 0, state.side[1].age >= 0 ? swellAt(state.side[1].age) : 0);
    const l = a > 0.003, r = b > 0.003;
    mesh.visible = l || r;
    // only the side that shows is drawn (still one draw): the other patch costs no fragments
    if (l && r) geo.setDrawRange(0, perSide * 2); else if (l) geo.setDrawRange(0, perSide); else if (r) geo.setDrawRange(perSide, perSide);
    if (mesh.visible) shown++;
  }
  return {
    mesh, state,
    frame(dt, cut, live, low, breath) { const m = state.step(dt, cut, live, low, breath); paint(); return m; },
    hush(dt, on) { const began = state.hush(dt, on); paint(); return began; },
    stats: () => ({ ...state.stats(), visible: !!(mesh && mesh.visible), draws: mesh && mesh.visible ? 1 : 0, mounted: !!mesh, shownFrames: shown,
      range: geo ? { start: geo.drawRange.start, count: geo.drawRange.count } : null,
      place: { azDeg: P.azDeg, elDeg: P.elDeg, distM: CORNERS.distM, halfDeg: CORNERS.halfDeg, gain } }),
    dispose() { if (mesh && mesh.parent) mesh.parent.remove(mesh); if (geo) geo.dispose(); if (mat) mat.dispose(); },
  };
}
