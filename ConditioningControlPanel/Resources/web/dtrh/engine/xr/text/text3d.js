/* ============================================================================
 * engine/xr/text/text3d.js - bouncing text with a body, in the headset only
 * (VR wave 9b, lane T, "text with a body").
 *
 * The owner, after wearing wave 9: "we might wanna make the bouncing text
 * actually 3d like we did for the cards". Two kinds of text bounce in this
 * game: the payload's bouncing phrase (game/payloadFx.js bouncingText, drawn in
 * the headset by game/xrPayload.js) and the play field's bouncing logos (the
 * Porn DVD toy and the Intrusive Thoughts words, game/chaosField.js dvds, drawn
 * by game/xrField.js). Both were one flat picture of words. Here each gets a
 * body built in code, no font or model file, in one of three looks the owner
 * cycles in the headset (option `text`):
 *
 *   plaque  the words sit on a thick slab with rounded corners, lit sides and
 *           a plain back: the shared card body (engine/xr/cards/slab.js
 *           slabArrays, solid mode, the one lamp top left baked in);
 *   stack   the letters themselves are given depth: a few alpha-tested copies
 *           of the words stepped back along their normal, darker toward the
 *           back, so a word looks cut from thick material;
 *   flat    today's look and motion, untouched, for comparison.
 *
 * And it moves like an object: it drifts nearer and farther inside a shallow
 * depth of its own (never nearer than TEXT3D.nearestM), it is turned half way
 * from facing the player toward facing straight down the tube, so text off to
 * one side shows that side, and it tumbles a few degrees into its own motion on
 * a damped spring (engine/xr/cards/heldCard.js springAxis), so a bounce turns
 * it over gently in more than 300 ms and it settles, never spins, never snaps.
 *
 * Cost: one draw per text, the same one draw the flat picture cost, because the
 * body and the words are one mesh with one material: the solid parts (the slab,
 * the stacked copies) are alpha tested with alpha 1 and drawn first, the words'
 * face with its soft glow is blended last over them, all in index order, so no
 * depth buffer is touched (depthTest and depthWrite off, as every overlay of the
 * payload and the field already is). A plaque is convex and drawn with back
 * faces culled, so its faces never overlap; a stack's copies are parallel and
 * drawn far to near. One shared geometry per look for every text (anchored, so
 * any box size reuses it), one small material per text, nothing allocated in
 * the frame loop.
 *
 * Family `text3d`: with ?off=text3d nothing here is used and today's flat text
 * is drawn exactly as before. Headset tier only: imported by game/xrPayload.js
 * and game/xrField.js, which the desktop app never loads (bridge.isHosted).
 * ==========================================================================*/

import { familyOff, option, onOption } from '../switches.js';
import { slabArrays } from '../cards/slab.js';
import { springAxis } from '../cards/heldCard.js';
import { fitText, fontOf } from '../ui/draw.js';

const DEG = Math.PI / 180;

export const TEXT_CHOICES = Object.freeze(['plaque', 'stack', 'flat']);
/**
 * The look a player who never touched the picker starts with, chosen after both were seen in the emulator: the
 * plaque reads as a solid thing at a glance, even head on, where the stack's depth shows only from the side.
 */
export const TEXT_FALLBACK = 'plaque';

/**
 * Every number of the body and its motion. Lengths of the body are in em: one em is the font size of the text
 * (for a picture logo, EM_OF_PICTURE of its height), so a body keeps its proportions at any size.
 */
export const TEXT3D = Object.freeze({
  plaque: Object.freeze({
    depth: 0.42,         // front to back: a chunky slab, like the cards' toy block
    corner: 0.2,         // corner radius, face on
    edgeR: 0.05,         // the front and back edges eased by this ...
    edgeSegs: 2,         // ... in two facets
    padX: 0.34,          // the slab past the words, each side
    padY: 0.26,
    faceZ: 0.012,        // the words float this far in front of the slab's face
  }),
  stack: Object.freeze({
    depth: 0.36,         // the front face to the last copy
    layers: 6,           // copies behind the face
    front: 0.66,         // the first copy's brightness against the face ...
    back: 0.22,          // ... falling to this at the back
    cut: 0.5,            // the alpha test of the copies (the glow round the letters is cut away)
    pad: 0.5,            // the quads past the words (room for the face's glow) ...
    feather: 0.3,        // ... which fades out over this much of their edge, so the glow never ends in a straight line
  }),
  nearestM: 1.2,         // nothing here is ever drawn nearer than this
  payload: Object.freeze({ midM: 2.2, ampM: 0.4, periodS: 11 }),     // the payload phrase (today a flat sheet at 2.2 m)
  logo: Object.freeze({ ampM: 0.35, periodS: 13 }),                  // the DVD picture logo, round its 2.8 m
  thought: Object.freeze({ ampM: 0.3, periodS: 10 }),                // a word thought, round its 2.0 m
  tumble: Object.freeze({
    yawDeg: 12,          // the turn into its sideways motion (approached, never passed)
    pitchDeg: 8,         // and into its up and down motion
    hz: 0.8, zeta: 0.78, // the spring: a bounce turns it over in about 0.8 s, one small overshoot
    swayYawDeg: 2, swayYawHz: 0.11,       // a slow breath on top, so it is never quite still
    swayPitchDeg: 1.2, swayPitchHz: 0.083,
    faceForward: 0.5,    // 0 faces the player, 1 faces straight down the tube; half way shows the side toward the centre
  }),
});
export const EM_OF_PICTURE = 0.7;   // a picture's em, as a part of its height (an upper-case word's letters are about 0.72 em)

const LAYER_BODY = -1;   // aLayer: the slab; 0 = the face (the words, blended); (0, 1] = a stacked copy, its depth part

// ---- the switch and the option ---------------------------------------------------------------

let kindNow = null;
let offKind = null;

/** True unless ?off=text3d. */
export function text3dOn() { return !familyOff('text3d'); }

/** The look now chosen: 'plaque', 'stack' or 'flat' (registers option `text` on first use; 'flat' when the family is off). */
export function textBodyKind() {
  if (kindNow) return kindNow;
  if (!text3dOn()) { kindNow = 'flat'; return kindNow; }   // ?off=text3d: never registered, never anything but today's
  kindNow = option('text', TEXT_CHOICES, TEXT_FALLBACK) || TEXT_FALLBACK;
  offKind = onOption('text', (v) => { if (TEXT_CHOICES.includes(v)) kindNow = v; });
  return kindNow;
}

/** Tests only: forget the cached choice (after switches._reset). */
export function _resetText3d() {
  if (offKind) { try { offKind(); } catch (e) { /* ignore */ } }
  offKind = null; kindNow = null;
}

// ---- the geometry, in plain arrays first (pure; the tests read these) --------------------------

/**
 * The body of one look as plain arrays, in em round the text's centre: { position, anchor, layer, shade, index,
 * tris }. A vertex sits at anchor * uHalf + position.xy (uHalf = the box's half size in em), so one geometry
 * serves every box. The solid parts come first in the index and the face last.
 */
export function bodyArrays(kind) {
  const P = [], A = [], L = [], S = [], I = [];
  if (kind === 'plaque') {
    const c = TEXT3D.plaque;
    const s = slabArrays({ border: 0, depth: c.depth, recess: 0, corner: c.corner, edgeR: c.edgeR, edgeSegs: c.edgeSegs,
      edgeTint: [1, 1, 1] }, 'solid');
    for (let i = 0; i < s.position.length; i++) P.push(s.position[i]);
    for (let i = 0; i < s.anchor.length; i++) A.push(s.anchor[i]);
    for (let i = 0; i < s.color.length; i += 3) { L.push(LAYER_BODY); S.push(s.color[i]); }
    for (let i = 0; i < s.index.length; i++) I.push(s.index[i]);
    quad(P, A, L, S, I, c.faceZ, 0, 1);
  } else if (kind === 'stack') {
    const c = TEXT3D.stack;
    const n = Math.max(1, c.layers | 0);
    // far to near: the back copy first, so each nearer one lands over it with no depth test
    for (let k = n; k >= 1; k--) {
      const f = k / n;
      quad(P, A, L, S, I, -c.depth * f, f, c.front + (c.back - c.front) * (n > 1 ? (k - 1) / (n - 1) : 0));
    }
    quad(P, A, L, S, I, 0, 0, 1);
  } else {
    throw new Error(`text3d: no body for '${kind}'`);
  }
  return { position: P, anchor: A, layer: L, shade: S, index: I, tris: I.length / 3 };
}

/** One quad over the whole box at depth z, facing +z. */
function quad(P, A, L, S, I, z, layer, shade) {
  const b = P.length / 3;
  const corners = [[-1, -1], [1, -1], [1, 1], [-1, 1]];
  for (const [ax, ay] of corners) { P.push(0, 0, z); A.push(ax, ay); L.push(layer); S.push(shade); }
  I.push(b, b + 1, b + 2, b, b + 2, b + 3);
}

// ---- the depth and the tumble (pure numbers) ---------------------------------------------------

/**
 * Where a text sits in depth at time tS (seconds): a slow drift round midM by ampM, period periodS, its own phase
 * (0..1), times the motion level m (0 = still at midM). Never nearer than TEXT3D.nearestM.
 */
export function driftDepth(tS, phase, midM, ampM, periodS, m = 1) {
  const k = Math.max(0, Math.min(1, Number(m) || 0));
  const d = midM + ampM * k * Math.sin(2 * Math.PI * (tS / Math.max(0.5, periodS) + phase));
  return Math.max(TEXT3D.nearestM, d);
}

/**
 * The tumble of one text: yaw and pitch (radians) on a damped spring whose target follows the text's motion.
 * step(dt, vxN, vyN, m, tS, phase): vxN, vyN = its velocity over a reference speed (x right, y DOWN, the DOM's
 * axes); m = the motion level (0 settles it flat and still). Returns itself; allocates nothing.
 */
export function createTumble() {
  const T = TEXT3D.tumble;
  const P = { hz: T.hz, zeta: T.zeta };
  const o = { x: 0, v: 0 };
  const s = { yaw: 0, yawV: 0, pitch: 0, pitchV: 0, tYaw: 0, tPitch: 0 };
  s.reset = () => { s.yaw = 0; s.yawV = 0; s.pitch = 0; s.pitchV = 0; s.tYaw = 0; s.tPitch = 0; return s; };
  s.step = (dt, vxN, vyN, m, tS, phase = 0) => {
    const k = Math.max(0, Math.min(1, Number(m) || 0));
    const vx = Number.isFinite(vxN) ? vxN : 0, vy = Number.isFinite(vyN) ? vyN : 0;
    // into its motion: moving right the face turns right, moving down it turns down (a held card's rule)
    s.tYaw = k * (T.yawDeg * DEG * Math.tanh(vx) + T.swayYawDeg * DEG * Math.sin(2 * Math.PI * (tS * T.swayYawHz + phase)));
    s.tPitch = k * (T.pitchDeg * DEG * Math.tanh(vy) + T.swayPitchDeg * DEG * Math.sin(2 * Math.PI * (tS * T.swayPitchHz + phase) + 1.1));
    springAxis(s.yaw, s.yawV, s.tYaw, dt, P, o); s.yaw = o.x; s.yawV = o.v;
    springAxis(s.pitch, s.pitchV, s.tPitch, dt, P, o); s.pitch = o.x; s.pitchV = o.v;
    return s;
  };
  return s;
}

/** The most a tumble can ever turn a text (radians), the overshoot of the spring included. */
export function tumbleCapRad() {
  const T = TEXT3D.tumble;
  return (Math.max(T.yawDeg + T.swayYawDeg, T.pitchDeg + T.swayPitchDeg) * 1.1) * DEG;
}

/**
 * Turn an object already placed (its position round its parent's origin) to face the origin, then half way back
 * toward facing straight down -z (TEXT3D.tumble.faceForward), plus the tumble. Writes rotation in place.
 */
export function poseBody(obj, yaw, pitch) {
  const p = obj.position;
  const len = Math.hypot(p.x, p.y, p.z) || 1;
  const ff = TEXT3D.tumble.faceForward;
  const yaw0 = Math.atan2(-p.x, -p.z);           // facing the origin: placeFacing's -az
  const pitch0 = Math.asin(Math.max(-1, Math.min(1, p.y / len)));
  obj.rotation.order = 'YXZ';
  obj.rotation.set(pitch0 * (1 - ff) + pitch, yaw0 * (1 - ff) + yaw, 0);
  return obj;
}

// ---- measuring what was drawn ------------------------------------------------------------------

/** A measured line's box in canvas px (textAlign center, textBaseline middle at cx, cy). */
export function boxOfMetrics(m, cx, cy, px, out = {}) {
  const w = Math.max(1, Number(m && m.width) || 0);
  const left = Number.isFinite(m && m.actualBoundingBoxLeft) ? m.actualBoundingBoxLeft : w / 2;
  const right = Number.isFinite(m && m.actualBoundingBoxRight) ? m.actualBoundingBoxRight : w / 2;
  const up = Number.isFinite(m && m.actualBoundingBoxAscent) ? m.actualBoundingBoxAscent : 0.36 * px;
  const down = Number.isFinite(m && m.actualBoundingBoxDescent) ? m.actualBoundingBoxDescent : 0.36 * px;
  out.x0 = cx - left; out.x1 = cx + right; out.y0 = cy - up; out.y1 = cy + down; out.em = px;
  return out;
}

/**
 * The box the kit's text widget (engine/xr/ui/widgets.js text, drawText) draws one line in, measured with the same
 * fit and font: { x0, y0, x1, y1, em } in canvas px.
 */
export function measureTextBox(ctx, { text, px, weight = 700, maxW = 0, letterSpacing = 0, cx, cy }, out = {}) {
  ctx.save();
  const fit = fitText(ctx, text, px, weight, maxW);
  ctx.font = fontOf(fit.px, weight);
  ctx.textAlign = 'center';
  ctx.textBaseline = 'middle';
  if (letterSpacing && 'letterSpacing' in ctx) ctx.letterSpacing = `${Math.round(letterSpacing * fit.px)}px`;
  const m = ctx.measureText(fit.text);
  ctx.restore();
  return boxOfMetrics(m, cx, cy, fit.px, out);
}

// ---- the kit: one geometry per look, shared by every text --------------------------------------

export const TEXT_VERT = /* glsl */`
attribute vec2 aAnchor;
attribute float aLayer;
attribute float aShade;
uniform vec2 uHalf;
varying vec2 vLocal;
varying float vLayer;
varying float vShade;
void main() {
  vec3 p = vec3(aAnchor * uHalf + position.xy, position.z);
  vLocal = p.xy;
  vLayer = aLayer;
  vShade = aShade;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`;

export const TEXT_FRAG = /* glsl */`
uniform sampler2D uMap;
uniform vec2 uUvC, uUvS, uHalf, uField;
uniform vec3 uInk, uBody;
uniform float uOpacity, uCut, uPlaque, uCorner, uFeather;
varying vec2 vLocal;
varying float vLayer;
varying float vShade;
const vec3 LUM = vec3(0.2126, 0.7152, 0.0722);
vec4 pic(vec2 uv) {
  if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) return vec4(0.0);
  return texture2D(uMap, uv);
}
void main() {
  vec4 o;
  if (vLayer < -0.5) {
    // the slab: its colour times the lamp baked into the vertex
    o = vec4(uBody * vShade, 1.0);
  } else {
    vec4 tx = pic(uUvC + vLocal * uUvS);
    if (vLayer > 0.001) {
      // a stacked copy: solid where the letters are, cut away elsewhere, darker toward the back
      if (tx.a < uCut) discard;
      o = vec4(tx.rgb * uInk * vShade, 1.0);
    } else if (uPlaque > 0.5) {
      // the face on a plaque: crisp letters inside its rounded front (the glow would wash the slab out)
      vec2 q = abs(vLocal) - uHalf + uCorner;
      if (length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - uCorner > 0.0) discard;
      o = vec4(tx.rgb * uInk, smoothstep(0.3, 0.65, tx.a));
    } else {
      // the face of a stack: the words as drawn, glow and all, the glow fading out before the quad's edge
      vec2 e = (uHalf - abs(vLocal)) / uFeather;
      o = vec4(tx.rgb * uInk, tx.a * clamp(min(e.x, e.y), 0.0, 1.0));
    }
    if (vLayer < 0.001 && o.a < 0.004) discard;
  }
  o.a *= uOpacity;
  if (o.a < 0.002) discard;
  float l = dot(o.rgb, LUM);
  gl_FragColor = vec4(max(mix(vec3(l), o.rgb, uField.x), 0.0) * uField.y, o.a);
  #include <colorspace_fragment>
}`;

const kits = new Map();   // THREE namespace -> kit

function getKit(THREE) {
  let kit = kits.get(THREE);
  if (kit) return kit;
  const geos = new Map();
  kit = {
    live: new Set(),
    geometry(kind) {
      let g = geos.get(kind);
      if (g) return g;
      const a = bodyArrays(kind);
      g = new THREE.BufferGeometry();
      g.setAttribute('position', new THREE.Float32BufferAttribute(a.position, 3));
      g.setAttribute('aAnchor', new THREE.Float32BufferAttribute(a.anchor, 2));
      g.setAttribute('aLayer', new THREE.Float32BufferAttribute(a.layer, 1));
      g.setAttribute('aShade', new THREE.Float32BufferAttribute(a.shade, 1));
      g.setIndex(a.index);
      // the shader moves every vertex out by the box's half size: bounds big enough for the widest box (in em)
      g.boundingSphere = new THREE.Sphere(new THREE.Vector3(0, 0, 0), 12);
      g.boundingBox = new THREE.Box3(new THREE.Vector3(-12, -12, -1), new THREE.Vector3(12, 12, 0.1));
      geos.set(kind, g);
      return g;
    },
    free() {
      for (const g of geos.values()) g.dispose();
      geos.clear();
      kits.delete(THREE);
    },
  };
  kits.set(THREE, kit);
  return kit;
}

/**
 * Give one text a body. THREE injected; map = the texture its words are drawn in (canvasW x canvasH px); kind =
 * 'plaque' or 'stack'; field = a shared { value: Vector2(sat, bright) } uniform (the play field's filter) or
 * null; renderOrder = its place among the transparent things (the flat picture's own).
 * Returns { mesh, material, kind, setKind(k), setBox(box), setInk(color), setBody(color), setOpacity(a), dispose() }.
 * The mesh's scale is metres per em: set it with setScale(metresPerCanvasPx).
 */
export function makeTextBody(THREE, { map, canvasW, canvasH, kind = 'stack', field = null, renderOrder = 0, name = 'xr-text3d' }) {
  const kit = getKit(THREE);
  const geometry = kit.geometry(kind);   // first: a three that cannot build it throws before anything is made
  const uniforms = {
    uMap: { value: map },
    uUvC: { value: new THREE.Vector2(0.5, 0.5) },
    uUvS: { value: new THREE.Vector2(0.1, 0.1) },
    uHalf: { value: new THREE.Vector2(1, 0.5) },
    uField: field || { value: new THREE.Vector2(1, 1) },
    uInk: { value: new THREE.Color(1, 1, 1) },
    uBody: { value: new THREE.Color(0.1, 0.1, 0.1) },
    uOpacity: { value: 1 },
    uCut: { value: TEXT3D.stack.cut },
    uPlaque: { value: kind === 'plaque' ? 1 : 0 },
    uCorner: { value: TEXT3D.plaque.corner },
    uFeather: { value: TEXT3D.stack.feather },
  };
  const material = new THREE.ShaderMaterial({
    uniforms, vertexShader: TEXT_VERT, fragmentShader: TEXT_FRAG,
    transparent: true, depthTest: false, depthWrite: false, side: THREE.FrontSide,
  });
  material.toneMapped = false;
  const mesh = new THREE.Mesh(geometry, material);
  mesh.name = name;
  mesh.renderOrder = renderOrder;
  mesh.raycast = () => {};   // picks stay what they were (nothing aims at bouncing text)
  mesh.visible = false;

  let k = kind, em = 1, dead = false;
  const box = { x0: 0, y0: 0, x1: 1, y1: 1, em: 1 };
  function fit() {
    const padX = k === 'plaque' ? TEXT3D.plaque.padX : TEXT3D.stack.pad;
    const padY = k === 'plaque' ? TEXT3D.plaque.padY : TEXT3D.stack.pad;
    em = Math.max(1, box.em);
    uniforms.uHalf.value.set((box.x1 - box.x0) / 2 / em + padX, (box.y1 - box.y0) / 2 / em + padY);
    uniforms.uUvC.value.set(((box.x0 + box.x1) / 2) / canvasW, 1 - ((box.y0 + box.y1) / 2) / canvasH);
    uniforms.uUvS.value.set(em / canvasW, em / canvasH);
  }
  const body = {
    mesh, material, uniforms,
    get kind() { return k; },
    get em() { return em; },
    setKind(next) {
      if (next !== 'plaque' && next !== 'stack') return;
      if (next === k) return;
      k = next;
      mesh.geometry = kit.geometry(k);
      uniforms.uPlaque.value = k === 'plaque' ? 1 : 0;
      fit();
    },
    /** The drawn words' box in canvas px: { x0, y0, x1, y1, em } (em = the font size, or EM_OF_PICTURE of a picture's height). */
    setBox(b) {
      box.x0 = b.x0; box.y0 = b.y0; box.x1 = b.x1; box.y1 = b.y1; box.em = b.em;
      fit();
    },
    /** Metres one canvas px spans (the flat picture's own scale): the mesh is scaled to metres per em. */
    setScale(metresPerPx) { mesh.scale.setScalar(Math.max(1e-6, metresPerPx * em)); },
    setInk(c) { uniforms.uInk.value.copy(c); },
    setBody(c) { uniforms.uBody.value.copy(c); },
    setOpacity(a) {
      const v = Math.max(0, Math.min(1, Number(a) || 0));
      uniforms.uOpacity.value = v;
      mesh.visible = v > 0.002;
    },
    /** The body's thickness in metres at its present scale. */
    thicknessM() { return (k === 'plaque' ? TEXT3D.plaque.depth : TEXT3D.stack.depth) * mesh.scale.x; },
    dispose() {
      if (dead) return;
      dead = true;
      if (mesh.parent) mesh.parent.remove(mesh);
      material.dispose();
      kit.live.delete(body);
      if (!kit.live.size) kit.free();
    },
  };
  kit.live.add(body);
  fit();
  return body;
}

/** Tests and debug: how many bodies are up, and whether the shared kit is held. */
export function textBodyStats(THREE) {
  const kit = kits.get(THREE);
  return { live: kit ? kit.live.size : 0, kit: !!kit, kind: kindNow };
}
