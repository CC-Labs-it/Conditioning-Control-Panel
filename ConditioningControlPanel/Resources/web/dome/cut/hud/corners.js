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
 *
 * Pass 33, lane GLOW (the owner: "the ready burst is not even visible, lets make
 * that a glow that comes from the bottom right/left color coded, till the power
 * up is used and while is used"). The burst at the hand is retired
 * (play/readyFx.js); the moment of ready is this glow now:
 *   - ANCHORED AT THE CORNER: the light comes from the lens's lower corner
 *     (CORNERS.azDeg, CORNERS.elDeg: 40 to the side and 32 down, about 50
 *     degrees off the line of sight, the rim). It is brightest AT that corner,
 *     with a hot centre lifted toward white, and falls off smoothly in every
 *     direction (one gaussian of CORNERS.coreDeg, no plateau), dying away toward
 *     the rim over CORNERS.outDeg and toward the middle by CORNERS.inDeg, over a
 *     light, wide under-wash. Pass 25's place (24 to the side, 20 down) keeps
 *     about 0.55 of the corner's light (the director's call). Two earlier tries
 *     read as paint in the stills (a box, then a 16 degree plateau with a strong
 *     under-wash): the director set this shape.
 *   - THE RISE: at the moment of ready the light comes up out of the corner and
 *     reaches inward over CORNERS.riseS (0.6 s): its reach grows from
 *     CORNERS.reachMin of its size to all of it while it brightens (low motion:
 *     a plain fade, the full reach at once)
 *   - READY: a steady glow at CORNERS.base
 *   - IN USE (the slow-mo running or catching up, the Laser out): the same
 *     corner stays lit, CORNERS.use strong, with one slow breath every
 *     CORNERS.breathS (2 s: half a hertz, under the once a second the owner
 *     allows) that dips it by CORNERS.breathA; low motion holds it steady
 *   - when the power-up ends it fades out over CORNERS.fallS (0.5 s)
 * Each patch is CORNERS.outDeg + CORNERS.inDeg (54) degrees a side, head-locked,
 * its outer 16 degrees past the lens's rim; the light is half bright about 22
 * degrees from the corner and gone by CORNERS.inDeg; nothing inside
 * CORNERS.clearDeg of the centre. Still one
 * draw for both corners, no texture, none at rest.
 * ==========================================================================*/

import { aimReady } from '../play/readyAim.js';
import { cueLin } from './cueColours.js';

export const CORNERS = Object.freeze({
  azDeg: 40,            // pass 33: the corner the light comes from, degrees to the side of straight ahead (pass 25: 24, a floating blob) ...
  elDeg: -32,           // ... and below it (pass 25: -20); about 50 degrees off the line of sight, the lens's rim
  distM: 1.5,           // how far out it hangs (both eyes at that depth)
  outDeg: 16,           // pass 33: the patch reaches this far past the corner (beyond the rim) ...
  inDeg: 38,            // ... and this far in toward the middle (54 degrees a side); the rings are gone by this far
  fullDeg: 0,           // director, pass 33: no plateau (16 read as paint in the stills) ...
  coreDeg: 26,          // ... one plain gaussian from the corner (degrees): pass 25's place (24, -20), 20 away, keeps about 0.55
  edgeDeg: 14,          // the fade to nothing runs from inDeg - edgeDeg (24) to inDeg (38) degrees from the corner
  inkDeg: 18,           // the dark under-wash's fall-off from the corner: light and wide, only a support for the colour
  hotDeg: 10,           // a hot centre right at the corner: the hue lifted toward white by hotK over this gaussian
  hotK: 0.3,
  clearDeg: 6,          // never inside this of the view's centre (the middle 12 degrees) ...
  clearSoftDeg: 9,      // ... fading in over this much more
  reachMin: 0.2,        // pass 33: the rise starts with the light this share of its reach, at the corner
  grid: 8,              // cells a side of each patch (it bends with the sphere)
  riseS: 0.6,           // pass 33: the rise out of the corner (the comfort floor is 0.3 s)
  fallS: 0.5,           // fade out when the power-up has ended
  hushS: 0.3,           // out and back for the house's pause, on real time
  graceS: 0.15,         // of play before the moment counts (a card arriving with it keeps it)
  base: 0.75,           // the ready glow's cover at the corner
  use: 0.92,            // pass 33: in use, a little stronger ...
  breathA: 0.12,        // ... breathing down by this share ...
  breathS: 2,           // ... once every this many seconds (never faster than once a second)
  useS: 0.4,            // ready to in use, eased over this long
  inkL: 0.15,           // the dark under-wash under the blue (pass 25: 0.4) ...
  inkR: 0.35,           // ... and the stronger one under the orange, a gold room (pass 25: 0.8)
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

/** Pass 33: whether the power-up on side i (0 the slow-mo, 1 the Laser) is in use now: the slow-mo holding or catching
 *  up (flow.js still.on / still.catching), the Laser out (laser.on). Pure. */
export function cornerInUse(i, cut) {
  if (!cut) return false;
  if (i === 0) { const S = cut.still; return !!(S && (S.on || S.catching)); }
  const L = cut.laser; return !!(L && L.on);
}

/** Pass 33: the in-use breath 0..1 at `t` seconds into the use: 0 at its start and every CORNERS.breathS, 1 halfway. Pure. */
export function breathAt(t) {
  if (!(t > 0)) return 0;
  return 0.5 - 0.5 * Math.cos((Math.PI * 2 * t) / CORNERS.breathS);
}

/**
 * Pass 33: the glow's cover (0..1) for a fade `on` (0..1, eased here), the in-use share `use` (0 ready, 1 in use), the
 * breath 0..1 (breathAt) and low motion (no breath). Pure.
 */
export function coverOf(on, use = 0, breath = 0, low = false) {
  const u = clamp01(use);
  const inUse = CORNERS.use * (1 - CORNERS.breathA * (low ? 0 : clamp01(breath)));
  return smooth(on) * (CORNERS.base + (inUse - CORNERS.base) * u);
}

/**
 * The glow's shape at a point of the view (degrees from straight ahead: az right, el up) for side -1 / +1 and the rise's
 * reach (0..1: 0 the light just out of the corner, 1 all of it): { hue, ink } covers 0..1 before the fade and the gain
 * (the shader's own sums, for the tests). Pass 33: full within fullDeg of the corner, then rings falling off toward the
 * middle. Pure.
 */
export function glowAt(side, az, el, reach = 1, place = CORNERS) {
  const pa = side * place.azDeg, pe = place.elDeg;
  const d = Math.hypot(az - pa, el - pe);
  const g = CORNERS.reachMin + (1 - CORNERS.reachMin) * clamp01(reach);
  const e = Math.max(0, d - CORNERS.fullDeg * g);
  const core = Math.exp(-((e / (CORNERS.coreDeg * g)) ** 2));
  const inkG = Math.exp(-((e / (CORNERS.inkDeg * g)) ** 2));
  const r = Math.hypot(az, el);
  const clear = smooth((r - CORNERS.clearDeg) / CORNERS.clearSoftDeg);
  const out1 = Math.max(side * (az - pa), pe - el);   // how far past the corner, toward the side rim or down
  const edge = (1 - smooth((d - (CORNERS.inDeg - CORNERS.edgeDeg)) / CORNERS.edgeDeg)) * (1 - smooth(out1 / CORNERS.outDeg));
  const hot = CORNERS.hotK * Math.exp(-((d / (CORNERS.hotDeg * g)) ** 2));
  return { hue: core * clear * edge, ink: inkG * clear * edge, hot };
}

/**
 * The corners' state, pure (no three.js): createCornerState() -> { side[2], step(dt, cut, live, low) -> moments (a 2-bit
 * mask: 1 the slow-mo's moment of ready, 2 the Laser's, this step), hush(dt, on), cover(i), reach(i), stats() }.
 * live: the corners may show (cornersLive and a head to ride with). Pass 33: lit while ready (after its moment) AND
 * while in use; the rise's reach grows with the fade in (low motion: full at once); the breath runs only in use.
 */
export function createCornerState() {
  const side = [0, 1].map(() => ({ on: 0, ready: false, held: 0, done: false, cover: 0, moments: 0, reach: 0, use: 0, using: false, bt: 0 }));
  const H = { k: 0, on: false };   // the pause: 1 = fully hushed
  return {
    side,
    get hushK() { return H.k; },
    step(dt, cut, live, low = false) {
      const d = dt > 0 ? dt : 0;
      let moments = 0;
      for (let i = 0; i < 2; i++) {
        const s = side[i];
        const r = aimReady(i === 0 ? 'left' : 'right', cut);
        if (!r) { s.ready = false; s.done = false; s.held = 0; }
        else s.ready = true;
        s.using = cornerInUse(i, cut);
        const want = r && live && !H.on;
        if (want) s.held += d; else s.held = 0;
        if (want && !s.done && s.held >= CORNERS.graceS) { s.done = true; s.moments++; moments |= 1 << i; }
        const show = live && !H.on && ((want && s.done) || s.using);
        s.on = show ? Math.min(1, s.on + d / CORNERS.riseS) : Math.max(0, s.on - d / CORNERS.fallS);
        // the rise's reach grows with the fade in and stays while it fades out; gone, it starts at the corner again
        if (low) s.reach = 1;
        else if (s.on <= 0) s.reach = 0;
        else if (show) s.reach = Math.min(1, s.reach + d / CORNERS.riseS);
        s.use = s.using && show ? Math.min(1, s.use + d / CORNERS.useS) : s.on <= 0 ? 0 : s.using ? s.use : Math.max(0, s.use - d / CORNERS.useS);
        s.bt = s.using && show ? s.bt + d : s.use > 0 ? s.bt : 0;
        s.cover = coverOf(s.on, s.use, breathAt(s.bt), low);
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
    reach(i) { return side[i].reach; },
    stats: () => ({ left: { on: +side[0].on.toFixed(2), cover: +(side[0].cover * (1 - H.k)).toFixed(3), moments: side[0].moments, reach: +side[0].reach.toFixed(2), use: +side[0].use.toFixed(2), using: side[0].using },
      right: { on: +side[1].on.toFixed(2), cover: +(side[1].cover * (1 - H.k)).toFixed(3), moments: side[1].moments, reach: +side[1].reach.toFixed(2), use: +side[1].use.toFixed(2), using: side[1].using }, hush: +H.k.toFixed(2) }),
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
 * One corner's patch: (grid + 1)^2 points of the sphere round the head, from CORNERS.inDeg inside its corner to
 * CORNERS.outDeg past it (pass 33; pass 25 was halfDeg round a brightest point), as { pts: [[x, y, z], ...] (head space),
 * ang: [[az, el], ...] (degrees) }, row by row. Pure.
 */
export function cornerPatch(side, place = CORNERS) {
  const N = CORNERS.grid, A = CORNERS.inDeg, B = CORNERS.outDeg, pts = [], ang = [];
  const p = { x: 0, y: 0, z: 0 };
  for (let j = 0; j <= N; j++) {
    for (let i = 0; i <= N; i++) {
      const az = side * (place.azDeg - A + (i / N) * (A + B));
      const el = Math.max(-80, Math.min(80, place.elDeg + A - (j / N) * (A + B)));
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
uniform vec2 uK, uR, uInk;
uniform vec4 uP;            // the corner (az, el) of the left and the right, degrees
uniform vec3 uColL, uColR, uInkC;
varying vec2 vAng;
varying float vSide;
void main() {
  float left = step(vSide, 0.0);
  float k = mix(uK.y, uK.x, left);
  if (k < 0.003) discard;
  // pass 33: the rise's reach (the light comes out of the corner and reaches inward)
  float g = ${f3(CORNERS.reachMin)} + ${f3(1 - CORNERS.reachMin)} * mix(uR.y, uR.x, left);
  vec2 p = mix(uP.zw, uP.xy, left);
  // full near the corner, then rings falling off toward the middle
  float d = length(vAng - p);
  float e = max(d - ${f3(CORNERS.fullDeg)} * g, 0.0);
  float core = exp(-pow(e / (${f3(CORNERS.coreDeg)} * g), 2.0));
  float inkG = exp(-pow(e / (${f3(CORNERS.inkDeg)} * g), 2.0));
  // never over the middle of the view, and nothing at the patch's own edge (no shape to read)
  float clear = smoothstep(${f3(CORNERS.clearDeg)}, ${f3(CORNERS.clearDeg + CORNERS.clearSoftDeg)}, length(vAng));
  float sd = mix(1.0, -1.0, left);
  float out1 = max(sd * (vAng.x - p.x), p.y - vAng.y);   // how far past the corner, toward the side rim or down
  float edge = (1.0 - smoothstep(${f3(CORNERS.inDeg - CORNERS.edgeDeg)}, ${f3(CORNERS.inDeg)}, d)) * (1.0 - smoothstep(0.0, ${f3(CORNERS.outDeg)}, out1));
  float hue = core * clear * edge;
  float ai = clamp(inkG * clear * edge * mix(uInk.y, uInk.x, left) * min(k / ${f3(CORNERS.base)}, 1.0), 0.0, 0.95);
  float ac = clamp(hue * k, 0.0, 1.0);
  // the hue over its own dark under-wash, as one plain-alpha colour (the ink first, the hue over it)
  float a = 1.0 - (1.0 - ai) * (1.0 - ac);
  if (a < 0.003) discard;
  // a hot centre right at the corner, so it reads as a light source
  vec3 col = mix(mix(uColR, uColL, left), vec3(1.0), ${f3(CORNERS.hotK)} * exp(-pow(d / (${f3(CORNERS.hotDeg)} * g), 2.0)));
  vec3 c = (col * ac + uInkC * ai * (1.0 - ac)) / a;
  gl_FragColor = vec4(c, a);
  #include <colorspace_fragment>
}`;

/**
 * createCorners({ THREE, parent, place }) -> { mesh, state, frame(dt, cut, live, low) -> moments, hush(dt, on) -> began,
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
      uK: { value: new THREE.Vector2() }, uR: { value: new THREE.Vector2() },
      uInk: { value: new THREE.Vector2(Math.min(0.95, CORNERS.inkL * gain), Math.min(0.95, CORNERS.inkR * gain)) },
      uP: { value: new THREE.Vector4(-P.azDeg, P.elDeg, P.azDeg, P.elDeg) },
      uColL: { value: new THREE.Color(bl.r, bl.g, bl.b) }, uColR: { value: new THREE.Color(or.r, or.g, or.b) },
      uInkC: { value: new THREE.Color(0.012, 0.006, 0.02) },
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
    U.uR.value.set(state.reach(0), state.reach(1));
    const l = a > 0.003, r = b > 0.003;
    mesh.visible = l || r;
    // only the side that shows is drawn (still one draw): the other patch costs no fragments
    if (l && r) geo.setDrawRange(0, perSide * 2); else if (l) geo.setDrawRange(0, perSide); else if (r) geo.setDrawRange(perSide, perSide);
    if (mesh.visible) shown++;
  }
  return {
    mesh, state,
    frame(dt, cut, live, low) { const m = state.step(dt, cut, live, low); paint(); return m; },
    hush(dt, on) { const began = state.hush(dt, on); paint(); return began; },
    stats: () => ({ ...state.stats(), visible: !!(mesh && mesh.visible), draws: mesh && mesh.visible ? 1 : 0, mounted: !!mesh, shownFrames: shown,
      range: geo ? { start: geo.drawRange.start, count: geo.drawRange.count } : null,
      place: { azDeg: P.azDeg, elDeg: P.elDeg, distM: CORNERS.distM, outDeg: CORNERS.outDeg, inDeg: CORNERS.inDeg, sizeDeg: CORNERS.outDeg + CORNERS.inDeg, gain } }),
    dispose() { if (mesh && mesh.parent) mesh.parent.remove(mesh); if (geo) geo.dispose(); if (mat) mat.dispose(); },
  };
}
