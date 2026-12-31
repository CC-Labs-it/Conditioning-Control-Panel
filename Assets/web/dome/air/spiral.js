/* ============================================================================
 * dome/air/spiral.js - the spiral a spiral bubble pours over the view (lane B,
 * family `effects`, options `spiral`, `spiralhold` and `spiraldepth`).
 *
 * The owner, after his first headset session: "i have also noticed some
 * tearing when a spiral comes on, also the spiral should probably be way
 * bigger an closer to the pov". Wave 1 used the DtRH payload layer's spiral
 * hold as it stands (dtrh/game/xrPayload.js, the disc of engine/xr/fx/
 * spiral.js: 40 degrees at 4 m, a 256 px Loom weave redrawn about 30 times a
 * second, riding an anchor that eases after the head). Reading that path for
 * what could tear, four things stood out, and this file answers each:
 *
 *   1. First use pays for everything at once. Here all of it happens at mount,
 *      before anything is on screen: the three spirals are woven once into
 *      their own textures, uploaded (renderer.initTexture), the programs are
 *      compiled (renderer.compile), and the Loom context is let go.
 *   2. The weave redraws a WebGL canvas into a 2D canvas and uploads it about
 *      30 times a second while the spiral shows. Here nothing is redrawn while
 *      a spiral shows: the woven picture turns as a whole at the display's own
 *      rate (a roll about the view axis), at the Loom's own turn rate.
 *   3. The disc rode an anchor that eased after the head with a 0.7 s lag.
 *      Wave 3 made `follow` rigid: the spiral hangs in the rig (which the room
 *      turn never rotates) and every frame it is put on the line of sight from
 *      THIS frame's head pose, read on the session's 'frame' event, with the
 *      head's own orientation and the turn about the view axis on top. No
 *      easing anywhere, so it can neither lag nor tear against the head.
 *      `world` keeps wave 2's hold where it was born.
 *   4. Fill: additive, one texture read a pixel (the soft rim is worked out per
 *      vertex now, so the second read of waves 2 and 3 is gone), and it never
 *      shows together with a full-view wash.
 *
 * Wave 4, the owner after wave 3: "the spirals could use some
 * threedimensionality, having the spiral have some sort of effect where it
 * goes in through the Z axis too (sucking us in)". A headset shows depth only
 * where the two eyes get different pictures, so the depth here is real
 * geometry, option `spiraldepth`:
 *
 *   flat     the disc of waves 2 and 3, unchanged.
 *   funnel   (the default) every point of the disc is pushed away along its own
 *            line of sight, the rim not at all and the centre furthest, so the
 *            woven picture becomes the wall of a funnel: its mouth is where the
 *            disc was (1.5 m), its far point 8 m down the view axis. Seen from
 *            between the eyes the picture is the one he knows; each eye sees
 *            the wall from 3 cm to the side, which is the depth. On top of
 *            that, the weave is squeezed a little toward the far point (the way
 *            a tunnel's rings crowd toward its end), the far end fades into the
 *            dark so there is no back wall and the middle of the view stays
 *            clear, the picture rolls the way that runs its arms INWARD, and a
 *            hundred small motes ride down the wall into the dark, each at its
 *            own depth.
 *   deep     the far point at 16 m, a harder squeeze, twice the motes at a
 *            quicker pace, and a second, smaller woven sheet well inside the
 *            first (5 to 30 m), turning more slowly, seen through the first
 *            one's dark bands: two walls that slide against each other.
 *
 * Comfort, which is the hard part of a stream across the view (it reads to the
 * body as moving):
 *   - the pull BUILDS and LETS GO. A spiral always arrives flat. Over 2.4 s
 *     (3.2 s for deep) one eased value, the pull, takes the centre down, starts
 *     the motes and brings the turn from 0.4 of its rate up to all of it; from
 *     0.7 s before the spiral's end it eases back over 1.5 s, under the fade;
 *   - the speed is modest: the turn is the Loom's own rate, capped at 1 rad/s
 *     and at three quarters of that for funnel; a mote takes 10 s (7.5 s deep)
 *     from the wall's middle to the far end, 9 to 12 degrees of view a second
 *     where it is fastest, about a third of the speed the arms already had;
 *   - the middle stays calm: a roll and a stream toward the view axis are both
 *     still ON the axis, the far end is dark inside about 3 degrees and soft
 *     out to about 18, and every mote has faded out before it gets there;
 *   - the edge of the view is spared: the rim is the old long feather, motes
 *     are born between 27 and 48 degrees out and rise in over a sixth of
 *     their life, and nothing ever comes nearer than the disc did (1.5 m);
 *   - the page's motion level (dtrh/shared/motion.js): `reduced`, which the
 *     dome's low motion setting sets (core/motion.js, wave 6: "the spiral keeps
 *     turning at half speed with no travel in depth"), gives the flat disc
 *     turning at half its full rate (the depth's own direction kept), with no
 *     pull, no motes, no second sheet and no growth toward the eye; `off` gives
 *     the flat spiral, still, as before. A switch under a live spiral eases the
 *     pull away (or in), the turn rate and the growth over about a second.
 *     (Waves 4 and 5 gave `reduced` half the depth at a third of the turn.)
 *
 * Cost: a sheet is 4,900 triangles (38 rings of 64), the motes two triangles
 * each. Every line of sight crosses the funnel once, so funnel is ONE layer of
 * additive fill over the view, as flat is; deep adds its inner sheet, which
 * covers the middle 64 degrees (about 0.2 of a layer more on the Quest's
 * view; overdrawLayers() below works it out). No extra texture, render target
 * or pass.
 *
 * Bigger and closer: option `spiral` `near` (the default: 112 degrees across at
 * 1.5 m, wider than the Quest's view, so the view sits inside it), `mid` (84
 * degrees at 2.4 m), `kit` (the wave 1 DtRH disc, kept to compare on the
 * device; it has no depth) and `off`. Over its life it grows a little toward
 * the eye (0.94 to 1.04), slowly. Every in and out is at least 300 ms
 * (comfort.js easeMs).
 *
 * Wave 5, the niche presets: setSpirals() hands in the same weaves in a new
 * palette's colours (effects.js spiralsFor). A spiral that is up when the pick
 * lands eases out over its usual 900 ms, so nothing stays in the old colours,
 * and the new weaves are woven ONE A FRAME once none is showing (a woven
 * picture is a 1024 px upload: three in one frame would be a hitch), sharing
 * one Loom context that is let go after the last. A spiral bubble popped
 * before its weave is ready weaves it on the spot, as a first use without the
 * warm-up does.
 * ==========================================================================*/

import { normalizeParams2, loopMs2, createFieldRenderer, composeFrame, loomLayerRotationRad, loomBandAt } from '../../dtrh/shared/loomField.js';
import { comfortParams, spanAt, createChannel, channelAt, channelTo, channelMoving, smooth } from '../../dtrh/engine/xr/fx/index.js';
import { easeMs } from '../../dtrh/engine/xr/comfort.js';

export const SPIRAL_PX = 1024;
export const SPIRAL_LOOKS = Object.freeze({
  near: { sizeDeg: 112, distanceM: 1.5 },
  mid: { sizeDeg: 84, distanceM: 2.4 },
});
export const SPIRAL_CHOICES = Object.freeze(['near', 'mid', 'kit', 'off']);
export const HOLD_CHOICES = Object.freeze(['follow', 'world']);
export const HOLD_DEFAULT = 'follow';

// ---- wave 4: depth ---------------------------------------------------------------
export const DEPTH_CHOICES = Object.freeze(['flat', 'funnel', 'deep']);
export const DEPTH_DEFAULT = 'funnel';
/**
 * Each depth: farM = where the centre ends up (m down the view axis; the rim stays at the look's distance),
 * squeeze = how far the weave is crowded toward the far point (0 none), hole = [dark inside, full outside] as
 * fractions of the radius, turn = share of the Loom's rate, buildMs = how long the pull takes to build, motes and
 * travelS = how many ride down the wall and how long one takes, inner = the second sheet (size = share of the outer
 * disc's width, nearK = its rim's distance as a multiple of the look's distance, farM, turn, opacity, hole).
 */
export const SPIRAL_DEPTHS = Object.freeze({
  flat: Object.freeze({ farM: 0, squeeze: 0, hole: [0, 0], turn: 1, buildMs: 0, motes: 0, travelS: 0, inner: null }),
  funnel: Object.freeze({ farM: 8, squeeze: 0.16, hole: [0.03, 0.22], turn: 0.75, buildMs: 2400, motes: 110, travelS: 10, inner: null }),
  deep: Object.freeze({ farM: 16, squeeze: 0.3, hole: [0.04, 0.28], turn: 1, buildMs: 3200, motes: 220, travelS: 7.5,
    inner: Object.freeze({ size: 0.42, nearK: 10 / 3, farM: 30, turn: 0.6, opacity: 0.7, hole: [0.04, 0.3] }) }),
});
export const PULL = Object.freeze({
  releaseMs: 1500,       // the pull lets go over this long ...
  releaseLeadMs: 700,    // ... starting this long before the spiral's own fade
  turnFloor: 0.4,        // the share of its turn a depth spiral has before the pull has built
  reducedPull: 0,        // wave 6, the dome's low motion (motion `reduced`): no travel in depth at all ...
  reducedTurn: 0.5,      // ... turning at half its full rate ...
  reducedBuild: 2,       // (kept: a pull a later full level builds starts slower; with no pull nothing builds)
  easeS: 0.33,           // wave 6: a level switch under a live spiral eases its turn rate and its growth (about 1 s to settle)
  switchMs: 1000,        // wave 6: and lets its pull go over this long
});
export const MOTES = Object.freeze({
  max: 220,
  birth: [0.34, 0.75],   // where on the radius a mote starts (27 to 48 degrees out on the near look)
  lambda: 3.2,           // it closes on the axis at a constant relative rate: radius * exp(-lambda * u)
  swirlRad: 1.3,         // and winds this far round on the way, most of it near the end
  lift: 0.07,            // each floats up to this share of its distance inside the wall (none until the pull builds)
  size: 0.02,            // m (the first emulator frames at 0.013 showed them as single pixels, lost among the dust)
  minAngle: 0.0032,      // rad, the smallest a far mote is drawn (about a fifth of a degree)
  fadeIn: 0.16,          // shares of its life
  fadeOut: [0.68, 1],
  alpha: 0.85,
});
export const SHEET = Object.freeze({ rings: 34, segments: 64 });

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : (v === v ? v : 0));
const sstep = (a, b, x) => { if (!(b > a)) return x >= b ? 1 : 0; const t = clamp01((x - a) / (b - a)); return t * t * (3 - 2 * t); };

/** The funnel's shape number for a rim at nearM and a centre at farM: e in k = (1 + e) / (s + e). */
export function funnelEps(nearM, farM) { return farM > nearM ? nearM / (farM - nearM) : 1; }

/**
 * How far along its own line of sight a point of the disc is pushed (a multiple of its flat distance): 1 at the rim
 * (s = 1), farM / nearM at the centre (s = 0), in between a funnel whose real radius only ever narrows toward the
 * far point. `pull` (0..1) is how much of it has built; `rimK` is the rim's own push (1 for the outer sheet).
 */
export function depthScale(s, nearM, farM, pull = 1, rimK = 1) {
  if (!(farM > nearM) || !(pull > 0)) return 1;
  const e = funnelEps(nearM, farM);
  return 1 + ((rimK * (1 + e)) / (clamp01(s) + e) - 1) * Math.min(1, pull);
}
/** The weave's radius shown at disc radius s once it is squeezed toward the far point (s itself with no pull). */
export function squeezeAt(s, squeeze, pull = 1) { return Math.pow(Math.max(1e-5, clamp01(s)), 1 - squeeze * clamp01(pull)); }
/** The far end's fade into the dark: 0 inside hole[0], 1 outside hole[1], and 1 everywhere with no pull. */
export function holeAt(s, hole, pull = 1) { return 1 + (sstep(hole[0], hole[1], s) - 1) * clamp01(pull); }

/**
 * What a depth choice does under a motion level: the depth it really shows, how far the pull goes, the share of the
 * Loom's turn, the build time, the motes, whether the second sheet shows and whether it grows toward the eye.
 */
export function depthPlan(name, motion = 'full') {
  const D = SPIRAL_DEPTHS[name];
  if (motion === 'off') return { name: 'flat', pull: 0, turn: 1, buildMs: 0, motes: 0, inner: false, grow: false };
  // wave 6: the dome's low motion keeps every spiral turning, each at half its full rate, with nothing in depth: no
  // pull, no motes, no second sheet and no growth toward the eye (the name stays, so it turns the same way it would)
  if (!D || name === 'flat') return { name: 'flat', pull: 0, turn: motion === 'full' ? 1 : PULL.reducedTurn, buildMs: 0, motes: 0, inner: false, grow: motion === 'full' };
  if (motion !== 'full') {
    return { name, pull: PULL.reducedPull, turn: D.turn * PULL.reducedTurn, buildMs: D.buildMs * PULL.reducedBuild, motes: 0, inner: false, grow: false };
  }
  return { name, pull: 1, turn: D.turn, buildMs: D.buildMs, motes: Math.min(MOTES.max, D.motes), inner: !!D.inner, grow: true };
}

/**
 * Wave 6: the share of the Loom's rate a spiral turns at under a plan and its pull now: a flat one at its plan's turn;
 * a depth spiral from PULL.turnFloor of its turn up to all of it as its pull builds; one whose plan has no pull (the
 * low motion setting) at its plan's turn, which is half its full rate. Pure.
 */
export function turnShare(plan, pull = 0) {
  if (!plan) return 1;
  if (plan.name === 'flat' || !(plan.pull > 0)) return plan.turn;
  const built = Math.min(1, Math.max(0, pull) / plan.pull);
  return plan.turn * (PULL.turnFloor + (1 - PULL.turnFloor) * built);
}

/**
 * Which way the woven picture must roll for its arms to run toward the centre: +1 is counter-clockwise as the
 * viewer sees it, -1 clockwise. The Loom measures its angle clockwise on screen (its field has a top-left origin),
 * so a picture rolled counter-clockwise by `a` shows, on a fixed ray, what the weave holds at angle + a; this finds
 * a band edge on one ray, rolls a little each way and sees which roll brings the edge in. Works for any Loom style.
 */
export function inwardRoll(params) {
  const L = normalizeParams2(params).layer;
  const TH = 0.7, STEP = 0.0005, D = 0.03;
  const edge = (roll) => {
    let was = loomBandAt(L, 0.3, TH + roll).cov;
    for (let r = 0.3 + STEP; r < 0.95; r += STEP) {
      const c = loomBandAt(L, r, TH + roll).cov;
      if (c !== was) return r;
      was = c;
    }
    return -1;
  };
  const e0 = edge(0), ep = edge(D), em = edge(-D);
  const ok = (e) => e > 0 && e0 > 0 && Math.abs(e - e0) < 0.02;   // an edge that jumped is another band's
  if (ok(ep) && ep !== e0) return ep < e0 ? 1 : -1;
  if (ok(em) && em !== e0) return em < e0 ? -1 : 1;
  return -1;   // the spiral styles all wind this way
}

/**
 * A mote's place at share u (0..1) of its ride, as the shader works it out (the node tests check this one).
 * seed = [phase, angle, birth radius, jitter]; o = { nearM, farM, pull, swirl (+1 | -1) }. Returns the disc radius
 * fraction s, the angle th, the push k along its line of sight and its alpha (before the spiral's own strength).
 */
export function moteAt(seed, u, o = {}) {
  const x = u - Math.floor(u);
  const s = seed[2] * Math.exp(-MOTES.lambda * x);
  const th = seed[1] + (o.swirl || 1) * MOTES.swirlRad * x * x;
  const pull = o.pull == null ? 1 : o.pull;
  const k = depthScale(s, o.nearM || 1.5, o.farM || 8, pull) * (1 - MOTES.lift * seed[3] * clamp01(pull));
  const alpha = sstep(0, MOTES.fadeIn, x) * (1 - sstep(MOTES.fadeOut[0], MOTES.fadeOut[1], x)) * clamp01(pull);
  return { s, th, k, alpha };
}

/**
 * The share of a view a centred disc `sizeDeg` across covers, the view being a rectangle of half-angles hDeg by
 * vDeg (the Quest 3's eye is about 52 by 48). 1 means the disc covers all of it.
 */
export function viewCover(sizeDeg, hDeg = 52, vDeg = 48) {
  const R = Math.tan((sizeDeg * Math.PI) / 360), hx = Math.tan((hDeg * Math.PI) / 180), hy = Math.tan((vDeg * Math.PI) / 180);
  const N = 96;
  let inside = 0;
  for (let j = 0; j < N; j++) for (let i = 0; i < N; i++) {
    const x = ((i + 0.5) / N * 2 - 1) * hx, y = ((j + 0.5) / N * 2 - 1) * hy;
    if (x * x + y * y <= R * R) inside++;
  }
  return inside / (N * N);
}
/** How many layers of see-through fill a depth choice lays over the view (the motes are not counted: under 0.01). */
export function overdrawLayers(depth, look = 'near', hDeg = 52, vDeg = 48) {
  const L = SPIRAL_LOOKS[look] || SPIRAL_LOOKS.near, D = SPIRAL_DEPTHS[depth] || SPIRAL_DEPTHS.flat;
  let n = viewCover(L.sizeDeg, hDeg, vDeg);
  if (D.inner) n += viewCover((2 * Math.atan(D.inner.size * Math.tan((L.sizeDeg * Math.PI) / 360)) * 180) / Math.PI, hDeg, vDeg);
  return n;
}

/**
 * The rigid follow: the disc's pose in the head's own space (the rig) for this frame's head pose. Writes outPos
 * (head position plus distanceM down the view axis) and outQuat (the head's orientation, then `spin` about the view
 * axis). THREE-free maths on {x,y,z} / {x,y,z,w}, so the node tests check it bare. No allocation.
 */
export function followPose(headPos, headQuat, distanceM, spin, outPos, outQuat) {
  const { x: qx, y: qy, z: qz, w: qw } = headQuat;
  // the view axis: (0, 0, -1) turned by the head quaternion
  const fx = -2 * (qx * qz + qw * qy), fy = -2 * (qy * qz - qw * qx), fz = -(1 - 2 * (qx * qx + qy * qy));
  outPos.x = headPos.x + fx * distanceM; outPos.y = headPos.y + fy * distanceM; outPos.z = headPos.z + fz * distanceM;
  // headQuat * (rotation of `spin` about +Z)
  const s = Math.sin(spin / 2), c = Math.cos(spin / 2);
  outQuat.x = qx * c + qy * s; outQuat.y = qy * c - qx * s; outQuat.z = qz * c + qw * s; outQuat.w = qw * c - qz * s;
  return outPos;
}
/** The rim: opaque to 0.26 of the radius, then a long feather to nothing at the edge (radius fractions, alpha). */
export const FEATHER = Object.freeze([[0, 1], [0.26, 1], [0.46, 0.86], [0.64, 0.55], [0.8, 0.24], [0.92, 0.06], [1, 0]]);
export const SPIN_CAP = 1.0;            // rad/s at most, whatever the Loom asks
export const GROW = Object.freeze({ from: 0.94, to: 1.04 });
export const OUT_MS = 900;

/** The feather's alpha at a radius fraction (linear between the stops). */
export function featherAt(r) {
  const x = r < 0 ? 0 : r;
  for (let i = 1; i < FEATHER.length; i++) {
    const [r1, a1] = FEATHER[i], [r0, a0] = FEATHER[i - 1];
    if (x <= r1) return a0 + (a1 - a0) * ((x - r0) / (r1 - r0));
  }
  return 0;
}

/** The turn rate (rad/s, signed) a woven spiral's first layer has: its symmetry span per loop, capped. */
export function spinRate(params) {
  const q = normalizeParams2(params);
  const perLoop = loomLayerRotationRad(q.layer, 1);
  const s = perLoop / Math.max(0.4, loopMs2(q) / 1000);
  return Math.max(-SPIN_CAP, Math.min(SPIN_CAP, s));
}

/** The disc's side (m) for a look. */
export function sideFor(look) {
  const L = SPIRAL_LOOKS[look] || SPIRAL_LOOKS.near;
  return spanAt(L.sizeDeg, L.distanceM);
}

/** The ring radii of a sheet (fractions of the radius, rising, the last one 1): finer toward the centre, where the
 * depth changes fastest, and with a ring on every stop of the feather so the per-vertex rim is the feather exactly. */
export function sheetRings(n = SHEET.rings) {
  const set = new Set();
  for (let i = 1; i <= n; i++) set.add(Math.round(Math.pow(i / n, 1.6) * 1e5) / 1e5);
  for (const [r] of FEATHER) if (r > 0) set.add(r);
  return [...set].sort((a, b) => a - b);
}

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('dome spiral: no canvas available');
}

// The sheet: a disc of rings whose every vertex is pushed along its own line of sight by the pull (see depthScale).
const SHEET_VERT = /* glsl */`
attribute float aFeather;
uniform float uPull, uDist, uEps, uRimK, uSqueeze;
uniform vec2 uHole;
varying vec2 vUv;
varying float vGlow;
void main() {
  float s = clamp(length(position.xy) * 2.0, 0.0, 1.0);
  vec2 dir = s > 1e-5 ? position.xy / (0.5 * s) : vec2(0.0);
  vUv = vec2(0.5) + 0.5 * pow(max(s, 1e-5), 1.0 - uSqueeze * uPull) * dir;
  float k = 1.0 + (uRimK * (1.0 + uEps) / (s + uEps) - 1.0) * uPull;
  vGlow = aFeather * mix(1.0, smoothstep(uHole.x, uHole.y, s), uPull);
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position.xy * k, -uDist * (k - 1.0), 1.0);
}`;
const SHEET_FRAG = /* glsl */`
uniform sampler2D uMap;
uniform float uOpacity;
varying vec2 vUv;
varying float vGlow;
void main() {
  vec4 t = texture2D(uMap, vUv);
  gl_FragColor = vec4(t.rgb, t.a * vGlow * uOpacity);
  #include <colorspace_fragment>
}`;
// The motes: one instanced draw of small view-facing dots, placed in the shader (moteAt above is its twin).
const MOTE_VERT = /* glsl */`
attribute vec4 aSeed;    // phase, angle, birth radius, jitter
uniform float uFlow, uPull, uDist, uEps, uSwirl, uLambda, uSwirlRad, uLift, uSize, uMinAng, uAlpha, uFadeIn;
uniform vec2 uFadeOut;
varying vec2 vUv;
varying float vA;
void main() {
  float u = fract(aSeed.x + uFlow);
  float a = smoothstep(0.0, uFadeIn, u) * (1.0 - smoothstep(uFadeOut.x, uFadeOut.y, u)) * uAlpha * (0.6 + 0.4 * aSeed.w);
  vA = a;
  vUv = position.xy;
  if (a < 0.003) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); return; }   // shown nowhere, costs no fill
  float s = aSeed.z * exp(-uLambda * u);
  float th = aSeed.y + uSwirl * uSwirlRad * u * u;
  float k = (1.0 + ((1.0 + uEps) / (s + uEps) - 1.0) * uPull) * (1.0 - uLift * aSeed.w * uPull);
  vec4 mv = modelViewMatrix * vec4(0.5 * s * cos(th) * k, 0.5 * s * sin(th) * k, -uDist * (k - 1.0), 1.0);
  float size = max(uSize * (0.7 + 0.6 * aSeed.w), length(mv.xyz) * uMinAng);
  mv.xy += position.xy * size;
  gl_Position = projectionMatrix * mv;
}`;
const MOTE_FRAG = /* glsl */`
uniform vec3 uTint;
varying vec2 vUv;
varying float vA;
void main() {
  float a = exp(-dot(vUv, vUv) * 3.2) * vA;
  gl_FragColor = vec4(uTint * a, a);
  #include <colorspace_fragment>
}`;

/**
 * createNearSpiral({ THREE, renderer, xr, anchor, spirals, createCanvas?, fieldFactory?, motion?, now?, rand? })
 * spirals = Loom param sets; `anchor` is accepted and no longer used (wave 3: both holds hang in the rig). Returns
 * { mesh, inner, motes, warm(scene), fire(i, { durMs, rampMs, opacity, look, hold, depth }), end(), tick(dt, mul),
 *   live(), stats(), dispose() }. `mesh` is the outer sheet (the whole spiral when the depth is flat).
 */
export function createNearSpiral({ THREE, renderer, xr, anchor, spirals, createCanvas = defaultCanvas, fieldFactory = createFieldRenderer,
  motion = () => 'full', now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()), rand = Math.random }) {
  const params = spirals.map((p) => comfortParams(normalizeParams2(p)));
  const rates = spirals.map((p) => spinRate(p));
  const inward = spirals.map((p) => inwardRoll(p));
  const tintOf = (p, out) => {
    const c = normalizeParams2(p).layer.colors[0] || '#ff69b4';
    return out.set(c).lerp(new THREE.Color('#ffffff'), 0.55);   // the spiral's own colour, lifted toward white
  };
  const tints = spirals.map((p) => tintOf(p, new THREE.Color()));
  const maps = params.map(() => {
    const canvas = createCanvas(SPIRAL_PX, SPIRAL_PX);
    const tex = new THREE.CanvasTexture(canvas);
    if ('colorSpace' in tex && THREE.SRGBColorSpace) tex.colorSpace = THREE.SRGBColorSpace;
    tex.generateMipmaps = false;                 // seen magnified across most of the view, squeezed or not: no mip chain needed
    tex.minFilter = THREE.LinearFilter;
    return { canvas, tex, woven: false };
  });

  // ---- the sheet's geometry: a centre and rings of SHEET.segments, each vertex carrying the rim's feather ----
  const rings = sheetRings();
  const SEG = SHEET.segments;
  const pos = new Float32Array((1 + rings.length * SEG) * 3), fea = new Float32Array(1 + rings.length * SEG);
  fea[0] = featherAt(0);
  for (let r = 0; r < rings.length; r++) for (let j = 0; j < SEG; j++) {
    const v = 1 + r * SEG + j, a = (j / SEG) * Math.PI * 2;
    pos[v * 3] = 0.5 * rings[r] * Math.cos(a); pos[v * 3 + 1] = 0.5 * rings[r] * Math.sin(a);
    fea[v] = featherAt(rings[r]);
  }
  const idx = [];
  for (let j = 0; j < SEG; j++) idx.push(0, 1 + j, 1 + (j + 1) % SEG);
  for (let r = 1; r < rings.length; r++) for (let j = 0; j < SEG; j++) {
    const a = 1 + (r - 1) * SEG + j, b = 1 + (r - 1) * SEG + (j + 1) % SEG, c = 1 + r * SEG + j, d = 1 + r * SEG + (j + 1) % SEG;
    idx.push(a, c, d, a, d, b);
  }
  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.BufferAttribute(pos, 3));
  geo.setAttribute('aFeather', new THREE.BufferAttribute(fea, 1));
  geo.setIndex(idx);
  const sheetTriangles = idx.length / 3;

  function makeSheet(name) {
    const uniforms = {
      uMap: { value: maps[0].tex }, uOpacity: { value: 0 }, uPull: { value: 0 }, uDist: { value: SPIRAL_LOOKS.near.distanceM },
      uEps: { value: 1 }, uRimK: { value: 1 }, uSqueeze: { value: 0 }, uHole: { value: new THREE.Vector2(0, 0) },
    };
    const material = new THREE.ShaderMaterial({ uniforms, vertexShader: SHEET_VERT, fragmentShader: SHEET_FRAG,
      transparent: true, depthWrite: false, depthTest: false, blending: THREE.AdditiveBlending, opacity: 0 });
    material.toneMapped = false;
    const m = new THREE.Mesh(geo, material);
    m.name = name;
    m.renderOrder = 8;                           // xrPayload ORDER.spiral: under the washes, tiles and words
    m.frustumCulled = false;                     // placed in the shader
    m.visible = false;
    return m;
  }
  const mesh = makeSheet('dome-spiral');
  const inner = makeSheet('dome-spiral-inner');
  const material = mesh.material, U = material.uniforms, UI = inner.material.uniforms;

  // ---- the motes ----
  const moteGeo = new THREE.InstancedBufferGeometry();
  moteGeo.setAttribute('position', new THREE.Float32BufferAttribute([-1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0], 3));
  moteGeo.setIndex([0, 1, 2, 0, 2, 3]);
  const seeds = new Float32Array(MOTES.max * 4);
  for (let i = 0; i < MOTES.max; i++) {
    seeds[i * 4] = rand();
    seeds[i * 4 + 1] = rand() * Math.PI * 2;
    seeds[i * 4 + 2] = MOTES.birth[0] + (MOTES.birth[1] - MOTES.birth[0]) * Math.sqrt(rand());   // even over the wall's area
    seeds[i * 4 + 3] = rand();
  }
  moteGeo.setAttribute('aSeed', new THREE.InstancedBufferAttribute(seeds, 4));
  moteGeo.instanceCount = 0;
  const UM = {
    uFlow: { value: 0 }, uPull: { value: 0 }, uDist: { value: SPIRAL_LOOKS.near.distanceM }, uEps: { value: 1 }, uSwirl: { value: 1 },
    uLambda: { value: MOTES.lambda }, uSwirlRad: { value: MOTES.swirlRad }, uLift: { value: MOTES.lift }, uSize: { value: MOTES.size },
    uMinAng: { value: MOTES.minAngle }, uAlpha: { value: 0 }, uFadeIn: { value: MOTES.fadeIn },
    uFadeOut: { value: new THREE.Vector2(MOTES.fadeOut[0], MOTES.fadeOut[1]) }, uTint: { value: new THREE.Color('#ffd0ea') },
  };
  const moteMat = new THREE.ShaderMaterial({ uniforms: UM, vertexShader: MOTE_VERT, fragmentShader: MOTE_FRAG,
    transparent: true, depthTest: false, depthWrite: false, blending: THREE.CustomBlending, blendSrc: THREE.OneFactor, blendDst: THREE.OneFactor });
  moteMat.toneMapped = false;
  const motes = new THREE.Mesh(moteGeo, moteMat);
  motes.name = 'dome-spiral-motes';
  motes.renderOrder = 8;
  motes.frustumCulled = false;
  motes.visible = false;

  const ch = createChannel(0);      // the spiral's strength
  const pullCh = createChannel(0);  // the pull: 0 flat, up to the plan's pull
  const st = { index: 0, look: 'near', hold: HOLD_DEFAULT, depth: 'flat', plan: depthPlan('flat'), motion: 'full', born: 0, life: 1,
    deadline: Infinity, releaseAt: Infinity, spin: 0, spin2: 0, flow: 0, peak: 0.8, fired: 0, warmMs: -1, woven: 0, yaw: 0, pitch: 0, follows: 0, repaints: 0,
    turnK: 1, turnGap: 0, growK: 1 };
  const _p = new (THREE.Vector3)(), _f = new (THREE.Vector3)();
  const parts = [mesh, inner, motes];

  /** A Loom field to weave with (field null when none can be had), and letting its GL context go. */
  function openField() {
    try { const glc = createCanvas(SPIRAL_PX, SPIRAL_PX); return { field: fieldFactory(glc) }; } catch (e) { return { field: null }; }
  }
  function closeField(f) {
    try {
      const gl = f && f.field && f.field.gl;
      const ext = gl && gl.getExtension ? gl.getExtension('WEBGL_lose_context') : null;
      if (ext && ext.loseContext) ext.loseContext();
    } catch (e) { /* ignore */ }
  }
  /** Weave spiral i into its map with a field and upload it. */
  function weaveOne(i, field) {
    const m = maps[i];
    try {
      const ctx = m.canvas.getContext('2d');
      if (field) { composeFrame(ctx, field, params[i], 0, SPIRAL_PX); m.woven = true; st.woven++; }
    } catch (e) { /* this spiral stays dark; the others still show */ }
    m.tex.needsUpdate = true;
    try { if (renderer && renderer.initTexture) renderer.initTexture(m.tex); } catch (e) { /* uploaded on first use instead */ }
  }
  /** Weave the spirals not yet woven (all, or only `only`), upload them, then let the Loom's GL context go. */
  function weave(only = -1) {
    const f = openField();
    for (let i = 0; i < maps.length; i++) {
      if (maps[i].woven || (only >= 0 && i !== only)) continue;
      weaveOne(i, f.field);
    }
    closeField(f);
  }

  // wave 5: a new palette's weaves, woven one a frame once no spiral is showing
  const queue = [];
  let spare = null;
  /** The same weaves in other colours (same count; a missing one keeps its old weave). The live spiral eases out. */
  function setSpirals(next) {
    if (!Array.isArray(next)) return 0;
    let n = 0;
    for (let i = 0; i < maps.length && i < next.length; i++) {
      if (!next[i]) continue;
      params[i] = comfortParams(normalizeParams2(next[i]));
      rates[i] = spinRate(next[i]);
      inward[i] = inwardRoll(next[i]);
      tintOf(next[i], tints[i]);
      maps[i].woven = false;
      if (!queue.includes(i)) queue.push(i);
      n++;
    }
    if (n && (ch.to > 0 || channelMoving(ch, now()))) end();
    st.repaints++;
    return n;
  }
  /** One weave of the queue, when no spiral shows (called from tick). */
  function weaveStep() {
    if (!queue.length) return;
    if (ch.to > 0 || channelMoving(ch, now()) || channelAt(ch, now()) > 0.002) return;
    if (!spare) spare = openField();
    const i = queue.shift();
    if (!maps[i].woven) weaveOne(i, spare.field);
    if (!queue.length) { closeField(spare); spare = null; }
  }

  /** Weave every spiral once, upload it, compile the sheet's and the motes' programs. Before any frame. */
  function warm(scene) {
    const t0 = now();
    weave();
    for (const o of [mesh, motes]) {             // the inner sheet shares the outer one's program
      try { if (renderer && renderer.compile && scene && xr.head) renderer.compile(o, xr.head, scene); } catch (e) { /* compiled on first use */ }
    }
    st.warmMs = Math.round(now() - t0);
    return st.warmMs;
  }

  const lookOf = () => SPIRAL_LOOKS[st.look] || SPIRAL_LOOKS.near;

  /** The rigid follow, from the head pose of this frame (rig space; the rig never turns with the room). */
  function follow() {
    const d = lookOf().distanceM;
    followPose(xr.head.position, xr.head.quaternion, d, st.spin, mesh.position, mesh.quaternion);
    if (inner.visible) followPose(xr.head.position, xr.head.quaternion, d, st.spin2, inner.position, inner.quaternion);
    if (motes.visible) followPose(xr.head.position, xr.head.quaternion, d, 0, motes.position, motes.quaternion);
    st.follows++;
  }

  function place() {
    for (const o of parts) if (o.parent !== xr.rig) xr.rig.add(o);
    if (st.hold === 'follow') {
      st.yaw = 0; st.pitch = 0;
      follow();
    } else {
      // where the head looks now, in the rig, never its roll; then held there
      _f.set(0, 0, -1).applyQuaternion(xr.head.quaternion);
      st.yaw = Math.atan2(-_f.x, -_f.z);
      st.pitch = Math.asin(Math.max(-1, Math.min(1, _f.y)));
      _p.copy(xr.head.position).addScaledVector(_f, lookOf().distanceM);
      for (const o of parts) o.position.copy(_p);
    }
  }

  /** Aim the pull at what the motion level allows now (an ease from wherever it is, never a jump). */
  function aimPull(t, ms) {
    st.plan = depthPlan(st.depth, st.motion);
    channelTo(pullCh, st.plan.pull, t, easeMs(ms == null ? st.plan.buildMs : ms));
    moteGeo.instanceCount = st.plan.motes;
  }

  function fire(i, { durMs = 6000, rampMs = 1100, opacity = 0.8, look = 'near', hold = HOLD_DEFAULT, depth = 'flat' } = {}) {
    const t = now();
    st.index = ((i | 0) % maps.length + maps.length) % maps.length;
    if (!maps[st.index].woven) weave(st.index);   // never warmed (the bench's warm=0): woven now, the cost warm() saves
    U.uMap.value = maps[st.index].tex;            // same program for every map (each has the same settings)
    UI.uMap.value = maps[st.index].tex;
    st.look = SPIRAL_LOOKS[look] ? look : 'near';
    st.hold = hold === 'world' ? 'world' : 'follow';
    st.depth = SPIRAL_DEPTHS[depth] ? depth : 'flat';
    st.motion = motion();
    st.peak = Math.max(0, Math.min(1, Number(opacity) || 0));
    st.born = t;
    st.life = Math.max(1, Number(durMs) || 1);
    st.deadline = t + st.life;
    st.spin = rand() * Math.PI * 2;
    st.spin2 = rand() * Math.PI * 2;
    st.flow = rand();
    st.follows = 0;
    // the funnel's numbers for this look and depth; the pull itself starts from wherever it is (0 for a fresh spiral)
    const D = SPIRAL_DEPTHS[st.depth], d = lookOf().distanceM;
    U.uDist.value = d; UI.uDist.value = d; UM.uDist.value = d;
    U.uEps.value = funnelEps(d, D.farM); UM.uEps.value = U.uEps.value;
    U.uSqueeze.value = D.squeeze;
    U.uHole.value.set(D.hole[0], D.hole[1]);
    if (D.inner) {
      UI.uRimK.value = D.inner.nearK;
      UI.uEps.value = funnelEps(d * D.inner.nearK, D.inner.farM);
      UI.uSqueeze.value = D.squeeze;
      UI.uHole.value.set(D.inner.hole[0], D.inner.hole[1]);
    }
    UM.uSwirl.value = inward[st.index];
    UM.uTint.value.copy(tints[st.index]);
    if (ch.to === 0 && !channelMoving(ch, t)) { pullCh.from = 0; pullCh.to = 0; pullCh.dur = 0; }   // nothing on screen: start flat
    aimPull(t);
    st.releaseAt = st.plan.pull > 0 ? Math.max(t + st.plan.buildMs * 0.6, st.deadline - PULL.releaseLeadMs) : Infinity;
    // wave 6: a fresh spiral starts at its plan's growth with no switch left to ease (the ease is for a live one)
    if (ch.to === 0 && !channelMoving(ch, t) && channelAt(ch, t) <= 0.002) { st.turnGap = 0; st.growK = st.plan.grow ? 1 : 0; }
    place();
    channelTo(ch, 1, t, easeMs(rampMs));
    st.fired++;
    return st.index;
  }

  function end() {
    const t = now();
    if (ch.to !== 0) channelTo(ch, 0, t, easeMs(OUT_MS));
    if (pullCh.to !== 0) channelTo(pullCh, 0, t, easeMs(OUT_MS));
    st.deadline = Infinity; st.releaseAt = Infinity;
  }

  /** One frame: deadline, pull, turn, growth, placement and strength (mul = the payload layer's cap). No allocation. */
  function tick(dt, mul = 1) {
    weaveStep();
    const t = now(), step = Number(dt) || 0;
    if (t >= st.releaseAt) { channelTo(pullCh, 0, t, easeMs(PULL.releaseMs)); st.releaseAt = Infinity; }
    if (t >= st.deadline) { channelTo(ch, 0, t, easeMs(OUT_MS)); st.deadline = Infinity; }
    const m = motion();
    if (m !== st.motion) {                        // the motion level changed under a live spiral: ease to what it allows
      const was = turnShare(st.plan, channelAt(pullCh, t));
      st.motion = m;
      const next = depthPlan(st.depth, m);
      if (next.pull > 0 && ch.to > 0 && st.deadline !== Infinity) {
        // wave 6: back to full under a showing spiral: its pull builds as a fresh one's would, and lets go as before
        aimPull(t, next.buildMs);
        st.releaseAt = Math.max(t + next.buildMs * 0.6, st.deadline - PULL.releaseLeadMs);
      } else if (pullCh.to !== 0 || st.releaseAt !== Infinity) {
        // to less depth: the pull eases away over about a second (wave 6; it was the slower build time)
        aimPull(t, next.pull > 0 ? Math.max(PULL.releaseMs, next.buildMs) : PULL.switchMs);
        if (!(next.pull > 0)) st.releaseAt = Infinity;
      } else st.plan = next;
      st.turnGap += was - turnShare(st.plan, channelAt(pullCh, t));   // wave 6: eased away below, so the rate never jumps
    }
    const plan = st.plan;
    const v = channelAt(ch, t);
    const pull = channelAt(pullCh, t);
    const still = m === 'off';
    const built = plan.pull > 0 ? Math.min(1, pull / plan.pull) : 0;
    // wave 6: the share of the Loom's rate it turns at: a depth spiral gently until its pull has built, one with no
    // pull (low motion) at its plan's share; after a level switch the gap between the old share and the new eases away
    // (about a second), and the growth toward the eye eases in or out with it
    const ek = 1 - Math.exp(-Math.max(0, step) / PULL.easeS);
    st.turnGap -= st.turnGap * ek;
    if (Math.abs(st.turnGap) < 1e-6) st.turnGap = 0;
    st.turnK = turnShare(plan, pull) + st.turnGap;
    st.growK += ((plan.grow ? 1 : 0) - st.growK) * ek;
    if (!still) {
      if (plan.name === 'flat') st.spin = (st.spin + rates[st.index] * st.turnK * step) % (Math.PI * 2);   // waves 2 and 3: the Loom's own sign
      else {
        // a depth spiral rolls the way that runs its arms inward, gently until the pull has built
        const w = inward[st.index] * Math.abs(rates[st.index]) * st.turnK;
        st.spin = (st.spin + w * step) % (Math.PI * 2);
        const D = SPIRAL_DEPTHS[st.depth];
        if (D.inner) st.spin2 = (st.spin2 + inward[st.index] * Math.abs(rates[st.index]) * D.inner.turn * step) % (Math.PI * 2);
        if (D.travelS > 0) st.flow = (st.flow + (step * built) / D.travelS) % 1;
      }
    }
    const u = Math.max(0, Math.min(1, (t - st.born) / st.life));
    const L = lookOf();
    const grow = 1 + (GROW.from + (GROW.to - GROW.from) * smooth(u) - 1) * st.growK;
    const side = spanAt(L.sizeDeg, L.distanceM) * grow;
    const o = v * st.peak * (mul > 0 ? (mul < 1 ? mul : 1) : 0);
    material.opacity = o;
    U.uOpacity.value = o;
    U.uPull.value = pull;
    mesh.scale.set(side, side, 1);
    mesh.visible = o > 0.002;
    const D = SPIRAL_DEPTHS[st.depth];
    const oi = D.inner && plan.inner ? o * D.inner.opacity * smooth(built) : 0;
    UI.uOpacity.value = oi; inner.material.opacity = oi;
    UI.uPull.value = built;                       // the inner sheet is only ever seen at its depth: it fades in with the pull
    inner.visible = oi > 0.002;
    if (inner.visible) inner.scale.set(side * D.inner.size, side * D.inner.size, 1);
    const om = plan.motes > 0 ? o * MOTES.alpha * smooth(built) : 0;
    UM.uAlpha.value = om;
    UM.uPull.value = pull;
    UM.uFlow.value = st.flow;
    motes.visible = om > 0.002;
    if (motes.visible) motes.scale.set(side, side, 1);
    if (st.hold === 'follow') { if (mesh.visible) follow(); }
    else {
      mesh.rotation.set(st.pitch, st.yaw, st.spin, 'YXZ');
      if (inner.visible) inner.rotation.set(st.pitch, st.yaw, st.spin2, 'YXZ');
      if (motes.visible) motes.rotation.set(st.pitch, st.yaw, 0, 'YXZ');
    }
  }

  return {
    mesh, inner, motes, material, maps, warm, fire, end, tick, setSpirals,
    get params() { return params; },
    trianglesPerEye: (depth) => { const D = SPIRAL_DEPTHS[depth] || SPIRAL_DEPTHS.flat; return sheetTriangles * (D.inner ? 2 : 1) + D.motes * 2; },
    live: () => ch.to > 0 || channelMoving(ch, now()) || channelAt(ch, now()) > 0.002,
    stats: () => ({ warmMs: st.warmMs, woven: st.woven, fired: st.fired, look: st.look, hold: st.hold, index: st.index, follows: st.follows,
      opacity: Math.round(material.opacity * 100) / 100, side: Math.round(mesh.scale.x * 100) / 100,
      rate: Math.round(rates[st.index] * 100) / 100,
      depth: st.depth, shown: st.plan.name, pull: Math.round(U.uPull.value * 100) / 100, inward: inward[st.index],
      layers: 1 + (inner.visible ? 1 : 0), motes: motes.visible ? moteGeo.instanceCount : 0, sheetTriangles,
      repaints: st.repaints, weaving: queue.length }),
    dispose() {
      queue.length = 0;
      if (spare) { closeField(spare); spare = null; }
      for (const o of parts) if (o.parent) o.parent.remove(o);
      for (const m of maps) { try { m.tex.dispose(); } catch (e) { /* ignore */ } }
      for (const x of [material, inner.material, moteMat, geo, moteGeo]) { try { x.dispose(); } catch (e) { /* ignore */ } }
    },
  };
}
