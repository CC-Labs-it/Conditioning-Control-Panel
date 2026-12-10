/* ============================================================================
 * dome/air/bubbles.js - the dome's floating bubbles (lane B, family `bubbles`).
 *
 * Real spheres in ONE instanced draw. The look is the DtRH headset bubble
 * (dtrh/engine/xr/field/bubbleMaterial.js), imported where it sits: its shared
 * low-poly hull, its fragment shader that traces each eye's own ray through an
 * analytic soap film (fresnel rim, one lamp top-left, a slow iridescent drift)
 * and its shared uniforms. That shader is written for one mesh per bubble, so
 * this file hands it per-instance values instead: the four uniforms that differ
 * per bubble (its size unit, opacity, tint and film phase) become varyings fed
 * from instance attributes, through four #defines and the removal of their
 * uniform declarations (bubbleShaderSource() below checks each of those lines
 * is still there, so a change in the DtRH shader fails the node test rather
 * than the headset). Nothing else in the shader changes.
 *
 * The field (pure logic, createBubbleField, no three.js): 12 bubbles at
 * DEPTH_START rising to 40 at depth 1, each drifting slowly round the head
 * between ROOM.bubbleNear and ROOM.bubbleFar, swelling in over 1.4 s. One pops on
 * its own about every 9 s shallow and every 3 s deep (the one nearest the gaze
 * among those in view, so the pop is seen), on a trigger press with the ray on
 * it, and when a hand touches it; a popped bubble swells a little and fades out
 * over 0.36 s. Instances are written back to front each frame (40 at most, no
 * allocation) so the films blend in order. Dims by 1 - 0.4 * dome.dim.
 *
 * Wave 2, the owner's "we need to identify the bubbles": every bubble is dealt
 * its payload when it is born (pickKind, the depth weights of curves.js) and
 * wears the face of the DtRH bubble that does the same thing (kinds.js): the
 * variant's own shipped sprite inside the film, the variant's tint on the film
 * and its glyph from DtRH's label atlas (engine/xr/field/atlas.js, imported),
 * the spiral's face turning slowly as DtRH's spiral veil does. The sprites sit
 * in ONE atlas texture (7 cells of 256 px) and the shader reads each bubble's
 * cell, glyph cell and face turn from instance attributes, through the same
 * kind of checked line swaps as the four uniforms above, so the bubbles stay
 * one instanced draw. A pop hands the payload the bubble showed.
 *
 * Wave 5, the niche presets: each kind's film tint is a tone of the preset's
 * palette (kinds.js names its role, tones.js derives it, the trance tones are
 * the DtRH tints exactly), and so is the film's own colour. The faces are
 * DtRH's shipped pictures, pink and lilac neon with no role of their own: the
 * shader's own hue filter (uHue, the CSS hue-rotate DtRH already carries) turns
 * them by as far as the palette's accent sits from the trance accent, so the
 * drone's faces are green and trance's untouched. All of it eases over about a
 * second on setPalette().
 * ==========================================================================*/

import { HULL, BUBBLE_FRAG, makeSharedUniforms, makeHullGeometry, makeBubbleMaterial } from '../../dtrh/engine/xr/field/bubbleMaterial.js';
import { createGlyphAtlas } from '../../dtrh/engine/xr/field/atlas.js';
import { createImageLoader } from '../../dtrh/engine/xr/fx/tiles.js';
import { ROOM } from '../core/state.js';
import { BUBBLES, bubbleTarget, popInterval, dimFactor, DIM_K, clamp01, motionShare } from './curves.js';
import { KIND_LOOKS, SPRITE_LIST, ATLAS_GRID, cellOf, LABELS } from './kinds.js';
import { toneRgb, toneLinear, hueTurn, easeK, easeTriple } from './tones.js';

export const SLOTS = BUBBLES.max + 8;   // the live ones plus a few still popping
const DEG = Math.PI / 180;
// the variant colours the DtRH bubbles wear (pink, lilac, cyan, peach), as linear-ish triples for the film tint
export const TINTS = Object.freeze([[1.0, 0.41, 0.71], [0.74, 0.55, 1.0], [0.45, 0.9, 1.0], [1.0, 0.72, 0.55]]);
const TINT_ROLES = Object.freeze(['accent', 'second', 'soft', 'pale']);
/** The film's own colour (linear, as the material holds it) and its role. */
export const FILM_TONE = Object.freeze([[1, 0.86, 0.95], 'pale']);

/** Every film tint for a palette: { kinds: { payload: [r, g, b] }, spare: [[r, g, b] x4], film: [r, g, b] linear, hue }. */
export function bubbleTones(pal) {
  const kinds = {};
  for (const k of Object.keys(KIND_LOOKS)) kinds[k] = toneRgb(pal, KIND_LOOKS[k].tint, KIND_LOOKS[k].role);
  return { kinds, spare: TINTS.map((t, i) => toneRgb(pal, t, TINT_ROLES[i])), film: toneLinear(pal, FILM_TONE[0], FILM_TONE[1]), hue: hueTurn(pal) };
}

// ---------------------------------------------------------------- the shader
const SWAPS = [
  ['uniform float uHasMap, uFace, uGrad, uPx, uOpacity;', 'uniform float uHasMap, uFace, uGrad, uPx;\nvarying float vOpacity;\n#define uOpacity vOpacity'],
  ['uniform vec3 uTint, uFilmCol;', 'uniform vec3 uFilmCol;\nvarying vec3 vTint;\n#define uTint vTint'],
  ['uniform float uUnit, uMode, uFilm, uYaw, uPhase;', 'uniform float uMode, uFilm, uYaw;\nvarying float vUnit;\nvarying float vPhase;\n#define uUnit vUnit\n#define uPhase vPhase'],
  // wave 2: each bubble's glyph (atlas.js cell) and whether it has one
  ['uniform vec4 uLabel; uniform vec3 uLabelCol; uniform float uLabelA, uLabelSize;',
    'uniform vec3 uLabelCol; uniform float uLabelSize;\nvarying vec4 vLabel;\nvarying float vLabelA;\n#define uLabel vLabel\n#define uLabelA vLabelA'],
];
// wave 2: the face is a cell of the sprite atlas, turned by the bubble's own angle (the spiral's slow spin)
const FACE_FROM = 'texture2D(uMap, ';
const FACE_SAMPLES = 3;   // facePic, faceAlphaSoft and the sprite highlight
const FACE_DECL = ['uniform sampler2D uMap;', `uniform sampler2D uMap;
varying vec4 vCell;
varying float vFaceRot;
vec4 faceTex(vec2 u) {
  vec2 d = u - 0.5;
  float c = cos(vFaceRot), s = sin(vFaceRot);
  vec2 w = clamp(vec2(c * d.x - s * d.y, s * d.x + c * d.y) + 0.5, 0.0, 1.0);
  return texture2D(uMap, vCell.xy + w * vCell.zw);
}`];

/** The DtRH bubble fragment shader with its per-bubble uniforms turned into per-instance varyings. Throws if a line moved. */
export function bubbleShaderSource(frag = BUBBLE_FRAG) {
  let s = frag;
  for (const [from, to] of SWAPS) {
    if (s.split(from).length !== 2) throw new Error('dome bubbles: the DtRH bubble shader changed (' + from + ')');
    s = s.replace(from, to);
  }
  if (s.split(FACE_FROM).length !== FACE_SAMPLES + 1) throw new Error('dome bubbles: the DtRH bubble shader changed (face samples)');
  s = s.split(FACE_FROM).join('faceTex(');
  if (s.split(FACE_DECL[0]).length !== 2) throw new Error('dome bubbles: the DtRH bubble shader changed (' + FACE_DECL[0] + ')');
  return s.replace(FACE_DECL[0], FACE_DECL[1]);
}

const GF = (n) => n.toFixed(1);
export const BUBBLE_VERT_INSTANCED = /* glsl */`
attribute vec4 aBub;     // centre (world group), size unit (m)
attribute vec4 aLook;    // opacity, film phase, sprite cell, face turn (rad)
attribute vec3 aTint;
attribute vec4 aLabel;   // the glyph's atlas cell (u0, v0, du, dv); du 0 = no glyph
uniform float uGlobal;
uniform float uLabelOn;
varying vec3 vWorld;
varying vec3 vCentre;
varying float vOpacity;
varying float vUnit;
varying float vPhase;
varying vec3 vTint;
varying vec4 vCell;
varying float vFaceRot;
varying vec4 vLabel;
varying float vLabelA;
void main() {
  vec3 local = aBub.xyz + position * (${HULL.radius.toFixed(5)} * aBub.w);
  vec4 wp = modelMatrix * vec4(local, 1.0);
  vWorld = wp.xyz;
  vCentre = (modelMatrix * vec4(aBub.xyz, 1.0)).xyz;
  vOpacity = aLook.x * uGlobal;
  vUnit = aBub.w;
  vPhase = aLook.y;
  vTint = aTint;
  float col = mod(aLook.z, ${GF(ATLAS_GRID.cols)});
  float row = floor(aLook.z / ${GF(ATLAS_GRID.cols)} + 0.001);
  vCell = vec4(col / ${GF(ATLAS_GRID.cols)}, 1.0 - (row + 1.0) / ${GF(ATLAS_GRID.rows)}, 1.0 / ${GF(ATLAS_GRID.cols)}, 1.0 / ${GF(ATLAS_GRID.rows)});
  vFaceRot = aLook.w;
  vLabel = aLabel;
  vLabelA = aLabel.z > 0.0 ? uLabelOn : 0.0;
  gl_Position = projectionMatrix * viewMatrix * wp;
  if (vOpacity <= 0.002) gl_Position = vec4(2.0, 2.0, 2.0, 1.0);   // an empty slot costs no fill
}`;

/** The face turn of a kind at a time (s): the spiral's face turns once in 14 s, as the DOM spins its overlay. */
export const FACE_SPIN_S = 14;
export function faceTurn(payload, tSec, phase = 0) {
  const k = KIND_LOOKS[payload];
  if (!k || !k.spin) return 0;
  const turns = ((Number(tSec) || 0) / FACE_SPIN_S + (Number(phase) || 0)) % 1;
  return -turns * Math.PI * 2;
}

/** A canvas atlas of the kinds' sprites (ATLAS_GRID, one cell each, padded), drawn as each picture loads. */
export function drawSpriteCell(ctx, img, i, grid = ATLAS_GRID) {
  const c = i % grid.cols, r = Math.floor(i / grid.cols);
  const x = c * grid.cellPx, y = r * grid.cellPx, s = grid.cellPx - 2 * grid.padPx;
  ctx.clearRect(x, y, grid.cellPx, grid.cellPx);
  ctx.drawImage(img, x + grid.padPx, y + grid.padPx, s, s);
}

// ---------------------------------------------------------------- the field (pure)
/**
 * createBubbleField({ rand }) -> { list, step(dt, s, onPop), popAt(i, by, hand, onPop), nearestToRay(o, d),
 *   touching(p), stats() }. Positions are in the world group; s = { depth, head:{x,y,z}, gaze:{x,y,z} (unit,
 *   world group), quiet (the surfacing: no new bubbles, none pops on its own) }. onPop(bubble, by, hand) is
 *   called once per pop.
 */
export function createBubbleField({ rand = Math.random, pickKind = null } = {}) {
  const list = [];
  for (let i = 0; i < SLOTS; i++) {
    list.push({ i, state: 'dead', x: 0, y: 0, z: 0, r: 0.1, az: 0, el: 0, dist: 2, azVel: 0, bob: 0, born: 0, popT: 0,
      phase: 0, tint: 0, scale: 0, alpha: 0, by: null, payload: 'subword' });
  }
  let depthNow = 0;
  let clock = 0, nextPop = null, spawnWait = 0, leaveWait = 0, pops = 0, selfPops = 0;
  // wave 6: the clock the drift, the bob, the breathing and the face's spin run on, which runs at the motion share
  // (half in the low motion setting), so a switch slows them with no jump; births, pops and timing keep `clock`
  let mclock = 0;
  const C = { x: 0, y: ROOM.centreY, z: 0 };

  function place(b) {
    const ce = Math.cos(b.el * DEG);
    const breathe = 0.12 * Math.sin(mclock * 0.21 + b.phase * 7);
    const d = b.dist + breathe;
    b.x = C.x + d * ce * Math.sin(b.az);
    b.y = C.y + d * Math.sin((b.el + 2.5 * Math.sin(mclock * 0.37 + b.bob)) * DEG);
    b.z = C.z - d * ce * Math.cos(b.az);
  }
  function spawn() {
    const b = list.find((x) => x.state === 'dead');
    if (!b) return null;
    b.state = 'grow';
    b.born = clock;
    b.az = rand() * Math.PI * 2;
    b.el = BUBBLES.elMinDeg + (BUBBLES.elMaxDeg - BUBBLES.elMinDeg) * Math.pow(rand(), 1.3);
    b.dist = ROOM.bubbleNear + (ROOM.bubbleFar - ROOM.bubbleNear) * rand();
    b.azVel = (rand() < 0.5 ? -1 : 1) * (0.025 + 0.05 * rand());
    b.bob = rand() * Math.PI * 2;
    b.r = BUBBLES.rMin + (BUBBLES.rMax - BUBBLES.rMin) * rand();
    b.phase = rand();
    b.tint = Math.floor(rand() * TINTS.length);
    b.scale = 0.3; b.alpha = 0; b.by = null;
    // the payload it carries and shows, dealt at birth (the pop fires this very kind)
    if (pickKind) { const k = pickKind(depthNow); if (KIND_LOOKS[k]) b.payload = k; }
    place(b);
    return b;
  }
  const liveCount = () => list.reduce((n, b) => n + (b.state === 'grow' || b.state === 'live' ? 1 : 0), 0);
  const poppable = (b) => b.state === 'grow' || b.state === 'live';

  function popAt(i, by, hand, onPop) {
    const b = list[i];
    if (!b || !poppable(b)) return null;
    b.state = 'pop'; b.popT = 0; b.by = by;
    pops++;
    if (by === 'self') selfPops++;
    if (onPop) onPop(b, by, hand || null);
    return b;
  }

  /** The mature bubble nearest the gaze inside 50 degrees of it, else the oldest mature one. */
  function pickSelfPop(s) {
    let best = -1, bestDot = Math.cos(50 * DEG), oldest = -1, oldestAge = -1;
    for (const b of list) {
      if (b.state !== 'live' || clock - b.born < BUBBLES.matureS) continue;
      const age = clock - b.born;
      if (age > oldestAge) { oldestAge = age; oldest = b.i; }
      if (s.gaze && s.head) {
        const dx = b.x - s.head.x, dy = b.y - s.head.y, dz = b.z - s.head.z;
        const L = Math.hypot(dx, dy, dz) || 1;
        const dot = (dx * s.gaze.x + dy * s.gaze.y + dz * s.gaze.z) / L;
        if (dot > bestDot) { bestDot = dot; best = b.i; }
      }
    }
    return best >= 0 ? best : oldest;
  }

  function step(dt, s, onPop) {
    const st = Math.max(0, Math.min(0.1, Number(dt) || 0));
    clock += st;
    const mst = st * motionShare(s);   // wave 6: the drift's own step
    mclock += mst;
    depthNow = s.depth;
    const want = bubbleTarget(s.depth);
    spawnWait -= st;
    const live = liveCount();
    if (!s.quiet && live < want && spawnWait <= 0) { spawn(); spawnWait = 0.35; }
    if (nextPop === null) nextPop = clock + popInterval(s.depth) * (0.6 + 0.8 * rand());
    if (clock >= nextPop) {
      const i = s.quiet ? -1 : pickSelfPop(s);
      if (i >= 0) popAt(i, 'self', null, onPop);
      nextPop = clock + popInterval(s.depth) * (0.7 + 0.6 * rand());
    }
    // too many after the depth dial came down: the oldest leave one at a time, fading out without a payload
    leaveWait -= st;
    if (live > want + 1 && leaveWait <= 0) {
      let old = null;
      for (const b of list) if (b.state === 'live' && (!old || b.born < old.born)) old = b;
      if (old) { old.state = 'pop'; old.popT = 0; old.by = 'leave'; }
      leaveWait = 1.5;
    }
    for (const b of list) {
      if (b.state === 'dead') continue;
      b.az += b.azVel * mst * (1 / Math.max(0.6, b.dist));
      place(b);
      if (b.state === 'grow') {
        const u = clamp01((clock - b.born) / BUBBLES.growS);
        const e = u * u * (3 - 2 * u);
        b.scale = 0.3 + 0.7 * e; b.alpha = e;
        if (u >= 1) b.state = 'live';
      } else if (b.state === 'live') {
        b.scale = 1 + 0.025 * Math.sin(mclock * 0.9 + b.phase * 9); b.alpha = 1;
      } else if (b.state === 'pop') {
        b.popT += st;
        const u = clamp01(b.popT / BUBBLES.popS);
        b.scale = 1 + 0.3 * (1 - (1 - u) * (1 - u));
        b.alpha = (1 - u) * (1 - u);
        if (u >= 1) { b.state = 'dead'; b.alpha = 0; }
      }
    }
    return want;
  }

  /**
   * The poppable bubble a ray (origin o, unit direction d, world group) is on, or null: { bubble, t, near, gapDeg }.
   * A ray that enters a film (its real ball) wins, the nearest entry first. Failing that, a ray passing within
   * marginDeg of a film's edge, as seen from the ray's start, is on that bubble (near: true; the smallest angular gap
   * wins; t is where the ray comes level with the bubble's front): the wrist dips on the trigger pull, and the beam
   * shortening onto the bubble is the only feedback there is. accept(b, t, near), when given, can turn a bubble down
   * (lane CLICK: one a flash picture is drawn over, as the eye sees it).
   */
  function nearestToRay(o, d, accept = null, marginDeg = BUBBLES.aimMarginDeg) {
    let best = null, bt = Infinity, near = null, ng = Infinity, nt = 0;
    const m = Math.max(0, marginDeg || 0) * DEG;
    for (const b of list) {
      if (!poppable(b)) continue;
      const R = b.r * Math.max(0.6, b.scale);
      const ox = o.x - b.x, oy = o.y - b.y, oz = o.z - b.z;
      const bb = ox * d.x + oy * d.y + oz * d.z;
      const c = ox * ox + oy * oy + oz * oz - R * R;
      const disc = bb * bb - c;
      if (disc >= 0) {
        const t = -bb - Math.sqrt(disc);
        const tt = t > 0 ? t : (-bb + Math.sqrt(disc) > 0 ? 0 : -1);
        if (tt >= 0 && tt < bt && (!accept || accept(b, tt, false))) { bt = tt; best = b; }
        continue;
      }
      if (best || !(m > 0)) continue;   // a real entry already beats every near miss
      const along = -bb;                // how far ahead the bubble's middle comes level with the ray
      if (!(along > 0)) continue;
      const cx = oy * d.z - oz * d.y, cy = oz * d.x - ox * d.z, cz = ox * d.y - oy * d.x;
      const L = Math.hypot(ox, oy, oz);
      const gap = Math.atan2(Math.hypot(cx, cy, cz), along) - Math.asin(Math.min(1, R / L));
      if (gap > m || gap >= ng) continue;
      const tn = Math.max(0, along - R);
      if (!accept || accept(b, tn, true)) { ng = gap; near = b; nt = tn; }
    }
    if (best) return { bubble: best, t: bt, near: false, gapDeg: 0 };
    return near ? { bubble: near, t: nt, near: true, gapDeg: ng / DEG } : null;
  }

  /** The poppable bubble a point touches (a hand), or null. */
  function touching(p) {
    for (const b of list) {
      if (!poppable(b) || b.state === 'grow') continue;
      const d = Math.hypot(p.x - b.x, p.y - b.y, p.z - b.z);
      if (d < b.r * b.scale + BUBBLES.touchM) return b;
    }
    return null;
  }

  /** The poppable bubble nearest a point (a ray's hit point), or null. */
  function nearestTo(p) {
    let best = null, bd = Infinity;
    for (const b of list) {
      if (!poppable(b)) continue;
      const d = Math.hypot(p.x - b.x, p.y - b.y, p.z - b.z);
      if (d < bd) { bd = d; best = b; }
    }
    return best;
  }

  return {
    list, step, popAt, nearestToRay, touching, nearestTo,
    get clock() { return clock; },
    /** Wave 6: the drift's clock (runs at the motion share). */
    get motionClock() { return mclock; },
    stats: () => {
      const kinds = {};
      for (const b of list) if (poppable(b)) kinds[b.payload] = (kinds[b.payload] || 0) + 1;
      return { live: liveCount(), popping: list.filter((b) => b.state === 'pop').length, pops, selfPops,
        nextPopIn: nextPop === null ? null : Math.round((nextPop - clock) * 10) / 10, kinds };
    },
  };
}

// ---------------------------------------------------------------- the mesh
/**
 * createBubbles({ THREE, rand }) -> { mesh, field, update(dt, s, onPop), raycastInto(...), dispose, stats }
 * s = { depth, dim, fade, head (Vector3), gaze (Vector3), originWorld (Vector3), upWorld (Vector3) }.
 */
export const LABEL = Object.freeze({ alpha: 0.92, size: 0.17 });   // .cf-bubble-label white at 0.92; a cell 0.17 of the bubble

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('dome bubbles: no canvas available');
}

/** The kinds' sprites in one texture: uploaded once, when every sprite has loaded (or failed). */
function createSpriteAtlas({ THREE, createCanvas, loadImage }) {
  const W = ATLAS_GRID.cols * ATLAS_GRID.cellPx, H = ATLAS_GRID.rows * ATLAS_GRID.cellPx;
  const canvas = createCanvas(W, H);
  const ctx = canvas.getContext('2d');
  const texture = new THREE.CanvasTexture(canvas);
  if ('colorSpace' in texture && THREE.SRGBColorSpace) texture.colorSpace = THREE.SRGBColorSpace;
  let settled = 0, drawn = 0, ready = false, disposed = false;
  const onReady = [];
  SPRITE_LIST.forEach((url, i) => {
    loadImage(url, (img) => {
      if (disposed) return;
      if (img) { try { drawSpriteCell(ctx, img, i); drawn++; } catch (e) { /* a sprite that will not draw leaves its cell clear */ } }
      settled++;
      if (settled === SPRITE_LIST.length) {
        texture.needsUpdate = true;
        ready = drawn > 0;
        for (const f of onReady) f(ready);
      }
    });
  });
  return {
    texture, canvas,
    get ready() { return ready; }, get drawn() { return drawn; },
    whenReady(f) { if (settled === SPRITE_LIST.length) f(ready); else onReady.push(f); },
    dispose() { disposed = true; texture.dispose(); },
  };
}

export function createBubbles({ THREE, rand = Math.random, pickKind = null, createCanvas = defaultCanvas, loadImage = createImageLoader(), palette = null }) {
  const field = createBubbleField({ rand, pickKind });
  const hull = makeHullGeometry(THREE);
  const geo = new THREE.InstancedBufferGeometry();
  geo.index = hull.index;
  geo.setAttribute('position', hull.getAttribute('position'));
  const bub = new Float32Array(SLOTS * 4), look = new Float32Array(SLOTS * 4), tint = new Float32Array(SLOTS * 3);
  const lab = new Float32Array(SLOTS * 4);
  const aBub = new THREE.InstancedBufferAttribute(bub, 4).setUsage(THREE.DynamicDrawUsage);
  const aLook = new THREE.InstancedBufferAttribute(look, 4).setUsage(THREE.DynamicDrawUsage);
  const aTint = new THREE.InstancedBufferAttribute(tint, 3).setUsage(THREE.DynamicDrawUsage);
  const aLabel = new THREE.InstancedBufferAttribute(lab, 4).setUsage(THREE.DynamicDrawUsage);
  geo.setAttribute('aBub', aBub);
  geo.setAttribute('aLook', aLook);
  geo.setAttribute('aTint', aTint);
  geo.setAttribute('aLabel', aLabel);
  geo.instanceCount = SLOTS;
  const shared = makeSharedUniforms(THREE);
  const base = makeBubbleMaterial(THREE, shared);     // the DtRH material's own uniform set, reused as is
  const uniforms = { ...base.uniforms, uGlobal: { value: 0 }, uLabelOn: { value: LABEL.alpha } };
  base.dispose();
  uniforms.uPx.value = 0.012;
  uniforms.uFilm.value = 1;
  // the palette's tints: `cur` is what is drawn, `want` what it eases to
  const cur = bubbleTones(palette);
  let want = bubbleTones(palette);
  uniforms.uFilmCol.value.setRGB(cur.film[0], cur.film[1], cur.film[2]);
  uniforms.uHue.value = cur.hue;
  function setPalette(pal, instant = false) {
    want = bubbleTones(pal);
    if (instant) {
      for (const k of Object.keys(cur.kinds)) cur.kinds[k] = want.kinds[k].slice();
      cur.spare = want.spare.map((t) => t.slice());
      cur.film = want.film.slice();
      cur.hue = want.hue;
      uniforms.uFilmCol.value.setRGB(cur.film[0], cur.film[1], cur.film[2]);
      uniforms.uHue.value = cur.hue;
    }
  }
  // the faces: the kinds' sprites in one atlas, shown once they have all loaded
  const sprites = createSpriteAtlas({ THREE, createCanvas, loadImage });
  uniforms.uMap.value = sprites.texture;
  uniforms.uHasMap.value = 0;
  sprites.whenReady((ok) => { uniforms.uHasMap.value = ok ? 1 : 0; });
  // the glyphs: DtRH's own label atlas, each glyph drawn once
  const glyphs = createGlyphAtlas({ THREE, createCanvas });
  const labelCell = {};
  for (const g of LABELS) labelCell[g] = glyphs.cellFor(g);
  glyphs.flush();
  shared.uAtlas.value = glyphs.texture;
  uniforms.uLabelSize.value = LABEL.size;
  uniforms.uLabelCol.value.setRGB(1, 1, 1);
  const NO_LABEL = [0, 0, 0, 0];
  const cellIndex = {}, labelOf = {};
  for (const k of Object.keys(KIND_LOOKS)) {
    cellIndex[k] = Math.max(0, cellOf(k));
    labelOf[k] = (KIND_LOOKS[k].label && labelCell[KIND_LOOKS[k].label]) || NO_LABEL;
  }
  const mat = new THREE.ShaderMaterial({ uniforms, vertexShader: BUBBLE_VERT_INSTANCED, fragmentShader: bubbleShaderSource(),
    transparent: true, depthTest: true, depthWrite: false, side: THREE.FrontSide });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'dome-bubbles';
  mesh.frustumCulled = false;
  mesh.renderOrder = 6;
  hull.index = null;   // the index now belongs to geo
  hull.dispose();

  const order = new Int32Array(SLOTS);
  const far = new Float32Array(SLOTS);
  let fadeNow = 0;

  function update(dt, s, onPop) {
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    field.step(step, s, onPop);
    shared.uTime.value = (shared.uTime.value + step) % 4096;
    if (s.originWorld) shared.uOrigin.value.copy(s.originWorld);
    if (s.upWorld) shared.uUpW.value.copy(s.upWorld);
    shared.uField.value.set(1, dimFactor(DIM_K.bubbles, s.dim));
    fadeNow += ((s.fade == null ? 1 : s.fade) - fadeNow) * (1 - Math.exp(-step / 0.5));
    uniforms.uGlobal.value = fadeNow;
    // the palette's ease (nothing moves once it is there)
    const kc = easeK(step);
    for (const k of Object.keys(cur.kinds)) easeTriple(cur.kinds[k], want.kinds[k], kc);
    for (let i = 0; i < cur.spare.length; i++) easeTriple(cur.spare[i], want.spare[i], kc);
    easeTriple(cur.film, want.film, kc);
    uniforms.uFilmCol.value.setRGB(cur.film[0], cur.film[1], cur.film[2]);
    // the hue turn takes the short way round, and lands exactly
    let dh = want.hue - cur.hue;
    dh = Math.atan2(Math.sin(dh), Math.cos(dh));
    const hs = Math.max(Math.abs(dh) * kc, 0.6 * step);   // at least 0.6 rad a second, so the tail lands by about 1.2 s
    cur.hue = Math.abs(dh) <= hs ? want.hue : cur.hue + Math.sign(dh) * hs;
    uniforms.uHue.value = cur.hue;
    // back to front from the head (insertion sort over at most SLOTS entries, no allocation)
    const h = s.head;
    const L = field.list;
    for (let i = 0; i < SLOTS; i++) {
      const b = L[i];
      order[i] = i;
      far[i] = b.state === 'dead' ? -1 : (b.x - h.x) * (b.x - h.x) + (b.y - h.y) * (b.y - h.y) + (b.z - h.z) * (b.z - h.z);
    }
    for (let i = 1; i < SLOTS; i++) {
      const k = order[i], kd = far[k];
      let j = i - 1;
      while (j >= 0 && far[order[j]] < kd) { order[j + 1] = order[j]; j--; }
      order[j + 1] = k;
    }
    for (let slot = 0; slot < SLOTS; slot++) {
      const b = L[order[slot]];
      const o4 = slot * 4, o3 = slot * 3;
      if (b.state === 'dead') { look[o4] = 0; continue; }
      bub[o4] = b.x; bub[o4 + 1] = b.y; bub[o4 + 2] = b.z;
      bub[o4 + 3] = (b.r / 0.47) * b.scale;         // the film radius is 0.47 size units (HULL.filmR)
      look[o4] = b.alpha; look[o4 + 1] = b.phase;
      look[o4 + 2] = cellIndex[b.payload] || 0;
      look[o4 + 3] = faceTurn(b.payload, field.motionClock, b.phase);
      const t = cur.kinds[b.payload] || cur.spare[b.tint] || cur.spare[0];
      tint[o3] = t[0]; tint[o3 + 1] = t[1]; tint[o3 + 2] = t[2];
      const lc = labelOf[b.payload] || NO_LABEL;
      lab[o4] = lc[0]; lab[o4 + 1] = lc[1]; lab[o4 + 2] = lc[2]; lab[o4 + 3] = lc[3];
    }
    aBub.needsUpdate = true; aLook.needsUpdate = true; aTint.needsUpdate = true; aLabel.needsUpdate = true;
  }

  function dispose() {
    if (mesh.parent) mesh.parent.remove(mesh);
    geo.dispose();
    mat.dispose();
    sprites.dispose();
    glyphs.dispose();
  }

  return {
    mesh, field, update, setPalette, dispose, uniforms, shared, sprites, glyphs,
    tones: () => ({ kinds: { ...cur.kinds }, film: cur.film.slice(), hue: cur.hue }),
    trianglesPerEye: () => field.stats().live * (HULL.widthSegments * (HULL.heightSegments - 1) * 2),
    stats: () => ({ ...field.stats(), faces: sprites.ready ? sprites.drawn : 0, glyphs: glyphs.count }),
  };
}
