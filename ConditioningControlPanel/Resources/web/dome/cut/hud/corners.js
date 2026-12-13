/* ============================================================================
 * dome/cut/hud/corners.js - pass 24, lane CUES: the corner glows that ride
 * with his view (the owner: "Again we need to have more visual cues that
 * something is UP cooldown wise, lets have a blue hue on the bottom left corner
 * and a orange hue on the bottom right when the cooldown for the special
 * abilities are ready, with a little sfx too for when ready").
 *
 * He missed the rails on the picture's edges and the tinted pointers, so these
 * are head-locked like a visor: children of the head itself (xr.head), at
 * CORNERS.distM out (both eyes see them at that depth, never at the lens):
 *   BLUE, lower left    while the slow-mo (the left grip, cut.still) is ready
 *   ORANGE, lower right while the Laser (the right grip, cut.laser) is ready
 * Each is a soft glow with no edge, strongest toward the outer lower corner and
 * gone before the middle of the view. It fades in over CORNERS.riseS with ONE
 * brighter swell at the moment of ready, then breathes slowly once a bar; it
 * fades out when the power-up is used. Low motion: a steady glow (no swell, no
 * breath). Hidden while the house is paused (a card, the Y menu: hush()), on the
 * level card and the end card (the phase is not 'play'), in a theater run, while
 * a take records, with flow=off, and on the flat page (no head to ride with).
 *
 * The moment of ready is the moment the glow begins: a ready that lands while a
 * card is up swells (and chimes, hud/index.js) when play resumes, once per ready.
 * A short grace (CORNERS.graceS of play) keeps the chime off a card that comes in
 * the same instant.
 *
 * THE PERFORMANCE LAW: ONE draw for both corners (two quads of one mesh), plain
 * alpha, no texture, none at rest, compiled with the hud's hidden parts before
 * play. Nothing allocates per frame.
 * ==========================================================================*/

import { aimReady } from '../play/readyAim.js';
import { cueLin } from './cueColours.js';

export const CORNERS = Object.freeze({
  azDeg: 31,            // the glow's middle, degrees to the side of straight ahead (Quest 3: inside the view)
  elDeg: -27,           // ... and below it
  distM: 1.5,           // how far out it hangs (both eyes at that depth)
  sizeDeg: 32,          // the quad's span; the glow fades out inside it (pass 24, director: 18 was a faint patch in the merged stills)
  riseS: 0.4,           // fade in
  fallS: 0.4,           // fade out when the power-up is used
  hushS: 0.3,           // out and back for the house's pause, on real time
  graceS: 0.15,         // of play before the moment counts (a card arriving with it keeps it)
  base: 0.75,           // the settled glow's cover at its brightest point
  swell: 0.95,          // the moment of ready's cover at its top
  swellUpS: 0.45,       // the swell rises this long ...
  swellDownS: 1.1,      // ... and settles this long (nothing faster than 0.3 s)
  breathA: 0.18,        // the breath's depth, a share of the settled glow
  renderOrder: 1002,    // over the room AND its dim sphere (core/boot.js dome-dip, 1001, which darkened them by half), under the cards (1012)
});

const DEG = Math.PI / 180;
const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v === v ? v : 0);
const smooth = (x) => { const t = clamp01(x); return t * t * (3 - 2 * t); };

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
 * The corners' state, pure (no three.js): createCornerState() -> { side[2], step(dt, cut, live, low, breath) -> moments
 * (a 2-bit mask: 1 the slow-mo's moment of ready, 2 the Laser's, this step), hush(dt, on), cover(i), stats() }.
 * live: the corners may show (cornersLive and a head to ride with); breath 0..1 from the song's bar.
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

/** Where a corner's middle sits in the head's own space (x right, y up, -z ahead), metres. side -1 left, +1 right. Pure. */
export function cornerCentre(side, out = { x: 0, y: 0, z: 0 }) {
  const az = side * CORNERS.azDeg * DEG, el = CORNERS.elDeg * DEG, D = CORNERS.distM;
  out.x = D * Math.cos(el) * Math.sin(az); out.y = D * Math.sin(el); out.z = -D * Math.cos(el) * Math.cos(az);
  return out;
}

/** The corner's four corners (head space) as [x, y, z] x 4 in the order (-1,-1) (1,-1) (-1,1) (1,1) of its uv. Pure. */
export function cornerQuad(side) {
  const c = cornerCentre(side);
  const L = Math.hypot(c.x, c.y, c.z);
  const f = { x: c.x / L, y: c.y / L, z: c.z / L };
  // right = f x up, up' = right x f (the quad faces the eye)
  let rx = -f.z, ry = 0, rz = f.x;
  const rl = Math.hypot(rx, ry, rz) || 1; rx /= rl; ry /= rl; rz /= rl;
  const ux = ry * f.z - rz * f.y, uy = rz * f.x - rx * f.z, uz = rx * f.y - ry * f.x;
  const h = L * Math.tan((CORNERS.sizeDeg / 2) * DEG);
  const out = [];
  for (const [u, v] of [[-1, -1], [1, -1], [-1, 1], [1, 1]]) out.push([c.x + (rx * u + ux * v) * h, c.y + (ry * u + uy * v) * h, c.z + (rz * u + uz * v) * h]);
  return out;
}

const VERT = /* glsl */`
attribute vec2 aUv;
attribute float aSide;
varying vec2 vUv;
varying float vSide;
void main() {
  vUv = aUv; vSide = aSide;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;

const FRAG = /* glsl */`
uniform vec2 uK, uSw;
uniform vec3 uColL, uColR, uPale;
varying vec2 vUv;
varying float vSide;
void main() {
  float left = step(vSide, 0.0);
  float k = mix(uK.y, uK.x, left);
  if (k < 0.003) discard;
  // strongest toward the outer lower corner of the view, gone well before the quad's edge (no shape to read)
  vec2 d = vUv - vec2(vSide * 0.42, -0.42);
  float g = exp(-dot(d, d) * 2.6);
  float edge = (1.0 - smoothstep(0.45, 1.0, abs(vUv.x))) * (1.0 - smoothstep(0.45, 1.0, abs(vUv.y)));
  float a = g * edge * k;
  if (a < 0.003) discard;
  vec3 col = mix(uColR, uColL, left);
  gl_FragColor = vec4(mix(col, uPale, 0.3 * mix(uSw.y, uSw.x, left)), a);
  #include <colorspace_fragment>
}`;

/**
 * createCorners({ THREE, parent }) -> { mesh, state, frame(dt, cut, live, low, breath) -> moments, hush(dt, on) -> began,
 * stats(), dispose() }. parent: the head (xr.head); none = no mesh, the state still runs (node tests).
 */
export function createCorners({ THREE, parent = null }) {
  const state = createCornerState();
  let mesh = null, geo = null, mat = null, U = null;
  if (THREE && parent) {
    const pos = new Float32Array(8 * 3), uv = new Float32Array(8 * 2), sd = new Float32Array(8);
    const UVS = [[-1, -1], [1, -1], [-1, 1], [1, 1]];
    for (let s = 0; s < 2; s++) {
      const q = cornerQuad(s === 0 ? -1 : 1);
      for (let j = 0; j < 4; j++) {
        const v = s * 4 + j;
        pos.set(q[j], v * 3); uv[v * 2] = UVS[j][0]; uv[v * 2 + 1] = UVS[j][1]; sd[v] = s === 0 ? -1 : 1;
      }
    }
    geo = new THREE.BufferGeometry();
    geo.setAttribute('position', new THREE.BufferAttribute(pos, 3));
    geo.setAttribute('aUv', new THREE.BufferAttribute(uv, 2));
    geo.setAttribute('aSide', new THREE.BufferAttribute(sd, 1));
    geo.setIndex([0, 1, 2, 2, 1, 3, 4, 5, 6, 6, 5, 7]);
    const bl = cueLin('slow'), or = cueLin('laser');
    U = {
      uK: { value: new THREE.Vector2() }, uSw: { value: new THREE.Vector2() },
      uColL: { value: new THREE.Color(bl.r, bl.g, bl.b) }, uColR: { value: new THREE.Color(or.r, or.g, or.b) },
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
    const a = state.cover(0), b = state.cover(1);
    U.uK.value.set(a, b);
    U.uSw.value.set(state.side[0].age >= 0 ? swellAt(state.side[0].age) : 0, state.side[1].age >= 0 ? swellAt(state.side[1].age) : 0);
    mesh.visible = a > 0.003 || b > 0.003;
    if (mesh.visible) shown++;
  }
  return {
    mesh, state,
    frame(dt, cut, live, low, breath) { const m = state.step(dt, cut, live, low, breath); paint(); return m; },
    hush(dt, on) { const began = state.hush(dt, on); paint(); return began; },
    stats: () => ({ ...state.stats(), visible: !!(mesh && mesh.visible), draws: mesh && mesh.visible ? 1 : 0, mounted: !!mesh, shownFrames: shown,
      place: { azDeg: CORNERS.azDeg, elDeg: CORNERS.elDeg, distM: CORNERS.distM, sizeDeg: CORNERS.sizeDeg } }),
    dispose() { if (mesh && mesh.parent) mesh.parent.remove(mesh); if (geo) geo.dispose(); if (mat) mat.dispose(); },
  };
}
