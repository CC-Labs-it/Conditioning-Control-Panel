/* ============================================================================
 * dome/cut/play/cards.js - every picture card and every piece of a shot card
 * in ONE draw, and the light round them in two more (round 2 lane SOLID: the
 * cards are solid objects with depth; round 3 lane CARDS: big, with flair;
 * round 4 lane TARGETS: a shot card SHATTERS from the hit point).
 *
 * A card is the Descent's headset card body (dtrh/engine/xr/cards/slab.js, laid
 * out at deck size by deck.js): a framed slab with rounded corners, the
 * picture set back behind its front frame, sides lit by the one lamp from the
 * top left (baked into the vertex colours, the app's depth law), a plain back,
 * in the finish of option `card` (glass, gilt or block, as the Descent has it,
 * block by default). The whole deck is instances of that one mesh, so every
 * card, every piece of a shot card and every small card held inside a bubble
 * (bubbleLook.js) is ONE draw call: the picture comes from the array texture
 * (pictures.js), the frame wears the preset's accent.
 *
 * In flight (round 3, kept): the frame's outer edge glows in the accent and
 * brightens as the card nears, a sheen sweeps across the picture as it turns
 * and drifts, a soft aura and a faint trail of light follow it (cardFx.js).
 * The edge pop (put's trailing `pop`, 0..1) swells it toward the eye and
 * dissolves it from the middle outward, its glow rising over 0.3 s at least.
 *
 * THE HIT (round 4). The owner: "lets make it a shooter"; anything can be shot
 * at any moment. A card hit shatters from the point the shot met it
 * (targetShatter.js): radial jagged pieces, each the same card body drawn as
 * one more instance with a region test in the shader (its wedge round the hit
 * and its band of radius) and collapsed in the vertex shader onto its own box,
 * so a piece rasterises little more than its own area. The pieces hold for a
 * moment, then fly outward from the hit and away from the player with weight,
 * tumbling, their broken edges glowing hot and cooling, the solid core showing
 * through the break, and burn away into embers. Cracks of light run out from
 * the hit, a ring and sparks in the picture's own colour; a PERFECT (on the
 * beat) is gold, with a second ring, more sparks and more pieces.
 *
 * How a hit is known, so play/index.js needs no new call beyond listen(cut):
 *   - listen(cut) hears 'cut' { point, onBeat, ... }: the hit point is matched
 *     to the whole card it lies on among those drawn in the last frames (the
 *     shot is resolved against what was drawn, so a card hit in its very first
 *     frame is known), and a hit that matches none yet waits three frames for
 *     the card's first put. That card shatters from its last drawn pose.
 *   - A put with a clip (the round 3 play lane's two halves) is read as a hit
 *     on that card: it shatters at the event's point if one was heard, else at
 *     the middle of the clip line. The halves are never drawn.
 * Once a card is shot, every later put of its picture layer is swallowed (the
 * play lane may keep its record for a while), until pictures.js lends that
 * layer anew; pictures.js holds a layer given back while its pieces still fly.
 *
 * The flash bubble's cards (round 4): a card born within TARGET.flourishWithinS
 * of a bubble pop and near it was thrown by it, and leaves with a flourish: it
 * turns once about its up and overshoots its size a little as it settles
 * (targetLook.js flourishLook), with a small ring and a puff of its colour.
 * Heard through 'pop' with listen(cut), or told by bubbleLook.js (notePop).
 *
 * The calling shape is the one play/index.js uses: begin(), put(...) per
 * instance, end(), setPalette(pal), mesh, count, dispose(). Optional: put's
 * trailing `pop`, listen(cut), notePop(x, y, z), holds(layer), stats().
 * Nothing allocates per frame.
 *
 * PASS 25 (lane TARGETS): the two special cards (core/variants.js), both
 * inside this one draw. put's trailing (variant, mask, rows, heat):
 *   - 'barred' (variant 1): three black slabs lie across the picture, one
 *     trigger word on each (barred.js). A slab is one more instance of the
 *     card body collapsed onto its strip and stood proud of the face, so the
 *     slab has real sides the lamp lights; its word comes from one 256 px
 *     sheet of words (setBarWords). `mask` says which bars are still on:
 *     a bar the play lane takes away is seen here as a lost bit, and that
 *     bar pops off the card, tumbles and burns out (barFlight, Breakout's
 *     brick), with a small burst where the bar sat. When the card shatters
 *     the bars still on leave the same way.
 *   - 'wild' (variant 2): a deep purple frame, a purple wash over the
 *     picture's edge, and the card's own aura and trail recoloured purple
 *     and reaching further (wild.js WILD). `heat` 0..1 brightens its rim
 *     while it darts. Its pieces stay purple.
 * No new draw call, no new light: the bars are instances of the deck, the
 * word sheet is one more sampler of the deck's own material.
 * ==========================================================================*/

import { DECK, FINISHES, deckArrays, deckSpec } from './deck.js';
import { CARD_DEPTH } from '../../../dtrh/engine/xr/depth/cardDepth.js';
import * as switches from '../../../dtrh/engine/xr/switches.js';
import { motionK } from '../../core/motion.js';
import { linkOf } from './solidLink.js';
import { createCardFx } from './cardFx.js';
import { JUICE, chordOf, edgePopLook, birthShine, auraAlpha, nearOf, viewScale, embersDue, clamp01 } from './cardJuice.js';
import { SHATTER, ASPECT, makePiece, shardPlan, slicePlan, pieceAt, pieceLife, inPiece, wedgesFor, facePointOf, seeded } from './targetShatter.js';
import { TARGET, flourishLook } from './targetLook.js';
import { BARS, barFlight, barWords, rowOf } from './barred.js';   // pass 25 (TARGETS)
import { WILD } from './wild.js';

/** The deck card (the play lane hits against hw x hh times its scale). thick is the default finish's thickness. */
export const CARD = Object.freeze({ cap: 28, hw: DECK.hw, hh: DECK.hh, thick: DECK.depth.block, frameX: 0.06, frameY: 0.045 });
/** The instance room: the play lane's flying cards, the pieces of shot cards, and the small cards inside the bubbles. */
export const DECK_CAP = 128;   // pass 25 (TARGETS): 96 and room for the bars of the barred cards (three instances a card)
/** Pass 25: knocked bars in the air at once (each half a second). */
export const BARS_FLYING = 10;
/** Shatters running at once (each up to 16 pieces, SHATTER.cap pieces in all). */
export const SHATTERS = 6;
/**
 * Option `card`: the Descent's three finishes. Default block: in the emulated headset and the flat lens stills it reads
 * deepest (a thick body whose four-facet rounded edges catch the lamp on every turn, against glass whose straight
 * chamfer shows as a thin line and a gilt that reads as a stiff playing card).
 */
export const CARD_OPTION = Object.freeze({ name: 'card', choices: FINISHES, fallback: 'block' });

const VERT = /* glsl */`
attribute vec2 aAnchor;
attribute float aKind;
attribute vec3 aShade;   // the baked lamp shade times the finish's edge tint
attribute vec4 aC;       // centre (field), scale
attribute vec3 aR;       // unit right
attribute vec3 aU;       // unit up
attribute vec4 aLook;    // picture layer, fade, flash, glow
attribute vec4 aShard;   // a piece of a shot card: the hit point (face units), its wedge's start angle and width
attribute vec4 aBand;    // its band of radius (card half heights), the broken edges' heat, on (1) or a whole card (0)
attribute vec4 aBox;     // its box in face units (x0, y0, x1, y1): the card is collapsed onto it
attribute vec4 aFx;      // the edge pop: its dissolve front (unit radius) and its glow; pass 25: the variant (1 a bar, 2 wild), the bar's word row or the wild card's heat
uniform vec2 uPicHalf;
uniform vec2 uFaceHalf;
varying vec2 vXY;
varying vec2 vUv;
varying float vKind;
varying vec3 vCol;
varying vec4 vLook;
varying vec4 vShard;
varying vec4 vBand;
varying vec2 vView;
varying vec4 vFx;
varying vec2 vBar;
varying float vNear;
varying float vSeed;
void main() {
  vec3 rn = normalize(aR), un = normalize(aU);
  vec3 fn = cross(rn, un);
  vec2 fxy = aAnchor * uPicHalf + position.xy;
  vec2 tuv = uv;
  bool isBar = aFx.z > 0.5 && aFx.z < 1.5;
  if (aBand.w > 0.5 || isBar) {
    // a piece: the card is collapsed onto the piece's box, the picture's uv following (uv = anchor / 2 + 1 / 2)
    fxy = clamp(fxy, aBox.xy * uFaceHalf, aBox.zw * uFaceHalf);
    if (aKind > 0.5) { fxy = clamp(fxy, -uPicHalf, uPicHalf); tuv = fxy / uPicHalf * 0.5 + 0.5; }
  }
  vec3 loc = vec3(fxy, position.z) * aC.w;
  vec3 p = aC.xyz + rn * loc.x + un * loc.y + fn * loc.z;
  vXY = fxy / uFaceHalf;
  vBar = (vXY - aBox.xy) / max(aBox.zw - aBox.xy, vec2(0.0001));   // pass 25: across a bar's own face, 0..1
  vUv = tuv;
  vKind = aKind;
  vCol = aShade;
  vLook = aLook;
  vShard = aShard;
  vBand = aBand;
  vFx = aFx;
  vSeed = fract(aLook.x * 0.618034 + 0.137);
  vec4 wp = modelMatrix * vec4(p, 1.0);
  vec4 wc = modelMatrix * vec4(aC.xyz, 1.0);
  // how near the card is: 0 four and a half metres out, 1 at arm's length (cardJuice.js nearOf reads the same)
  vNear = smoothstep(4.5, 0.6, length(cameraPosition - wc.xyz));
  // where the eye sits in the card's own frame, for the gloss and the sheen that slide with it
  vec3 toEye = normalize(cameraPosition - wp.xyz);
  vec3 rw = normalize(mat3(modelMatrix) * rn), uw = normalize(mat3(modelMatrix) * un);
  vView = vec2(dot(toEye, rw), dot(toEye, uw));
  gl_Position = projectionMatrix * viewMatrix * wp;
}`;

const FRAG = /* glsl */`
precision highp sampler2DArray;
uniform sampler2DArray uPics;
uniform vec3 uFrame;
uniform vec3 uCore;
uniform vec3 uSeam;
uniform vec3 uHot;
uniform vec3 uEmber;
uniform float uGloss;
uniform float uSheen;
uniform float uTime;
uniform float uAspect;
uniform float uJagA;
uniform float uJagR;
uniform sampler2D uWords;   // pass 25 (TARGETS): the bars' words, one 256 px sheet
uniform vec3 uBarInk;
uniform vec3 uWild;
uniform vec3 uWildRim;
varying vec2 vBar;
varying vec2 vXY;
varying vec2 vUv;
varying float vKind;
varying vec3 vCol;
varying vec4 vLook;
varying vec4 vShard;
varying vec4 vBand;
varying vec2 vView;
varying vec4 vFx;
varying float vNear;
varying float vSeed;
float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float vnoise(vec2 p) {
  vec2 i = floor(p), f = fract(p);
  f = f * f * (3.0 - 2.0 * f);
  return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), f.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), f.x), f.y);
}
void main() {
  bool piece = vBand.w > 0.5;
  float heat = 0.0, edge = 0.0, edgeSoft = 0.0;
  if (piece) {
    // the piece's region: its wedge about the hit point and its band of radius, both edges jagged by a noise every
    // piece of the card shares (the seed is the picture layer's), so the pieces tile the card exactly
    vec2 q = (vXY - vShard.xy) * vec2(uAspect, 1.0);
    float rad = length(q);
    float ang = atan(q.y, q.x);
    float aj = ang + uJagA * (vnoise(vec2(rad * 6.0, vSeed * 31.0)) - 0.5);
    float d = mod(aj - vShard.z, 6.2831853);
    if (d >= vShard.w) discard;
    float rj = rad + uJagR * (vnoise(vec2(cos(ang), sin(ang)) * 2.3 + vSeed * 17.0) - 0.5);
    if (rj < vBand.x || rj >= vBand.y) discard;
    float e = min(d, vShard.w - d) * max(rad, 0.03);
    if (vBand.x > 0.0) e = min(e, rj - vBand.x);
    if (vBand.y < 50.0) e = min(e, vBand.y - rj);
    edge = 1.0 - smoothstep(0.0, 0.045, e);
    edgeSoft = 1.0 - smoothstep(0.0, 0.3, e);
    heat = clamp(vBand.z, 0.0, 1.0);
  }
  // the fade: a burn through soft noise with a warm ember edge; a piece burns from its broken edges inward
  float fade = vLook.y;
  float burn = 0.0;
  if (fade < 0.999) {
    float nz = vnoise(vXY * 3.1 + vSeed * 17.0) * 0.62 + vnoise(vXY * 8.3 - vSeed * 9.0) * 0.38;
    float v = piece ? 0.66 * nz + 0.34 * edgeSoft : nz;
    v = 0.04 + 0.92 * v;
    if (fade < v) discard;
    burn = 1.0 - smoothstep(0.0, 0.1, fade - v);
  }
  // the edge pop: it dissolves from its middle outward, a soft light along the front
  float popEdge = 0.0;
  if (vFx.x > 0.0) {
    float d2 = length(vXY) + (vnoise(vXY * 4.0 + vSeed * 5.0) - 0.5) * 0.3 - vFx.x;
    if (d2 < 0.0) discard;
    popEdge = (1.0 - smoothstep(0.0, 0.24, d2)) * vFx.y;
  }
  // the picture is sampled outside any branch (a sample inside one has no sure mip on a phone GPU)
  vec3 pic = texture(uPics, vec3(vUv.x, 1.0 - vUv.y, vLook.x)).rgb;
  // pass 25 (TARGETS): a bar's word, sampled outside any branch like the picture
  bool bar = vFx.z > 0.5 && vFx.z < 1.5;
  bool wild = vFx.z > 1.5;
  vec2 wq = vec2((vBar.x - 0.07) / 0.86, (vBar.y - 0.08) / 0.84);
  float wrow = floor(vFx.w + 0.5);
  vec2 wcell = vec2(mod(wrow, 2.0), floor(wrow * 0.5));
  float ink = texture(uWords, (wcell + clamp(vec2(wq.x, 1.0 - wq.y), 0.004, 0.996)) / vec2(2.0, 6.0)).r;
  ink *= step(0.0, wq.x) * step(wq.x, 1.0) * step(0.0, wq.y) * step(wq.y, 1.0);
  vec3 col;
  if (bar) {
    // a black slab: its face lit by the one lamp from the top left, a pale line where its top edge catches the lamp,
    // its sides in the body's own baked shade, its word in pale letters on the front
    if (vKind > 0.5) {
      float lamp = 0.5 * (1.0 - vBar.x) + 0.5 * vBar.y;
      // linear values: the page shows them in sRGB, where 0.004 is a near black and 0.07 a soft pale line
      col = vec3(0.0035, 0.0035, 0.006) + vec3(0.009, 0.009, 0.015) * lamp;
      col += vec3(0.075, 0.075, 0.105) * smoothstep(0.86, 0.985, vBar.y) * (0.45 + 0.55 * (1.0 - vBar.x));
      col *= 1.0 - 0.55 * (1.0 - smoothstep(0.0, 0.14, vBar.y));
      if (gl_FrontFacing) col = mix(col, uBarInk, ink);
    } else {
      col = vec3(0.011, 0.011, 0.017) * (0.3 + 1.3 * vCol);
    }
  } else if (!gl_FrontFacing) {
    // the solid core, seen through a break; warm right at the broken edge, hot while it is fresh
    col = mix(wild ? mix(uCore, uWild, 0.6) : uCore, uSeam, edge * 0.8);
    col = mix(col, uHot, edge * heat);
  } else if (vKind > 0.5) {
    col = pic;
    if (uGloss > 0.0) {
      float along = (vUv.x - vUv.y) * 0.7071 + 0.35 * (vView.x - vView.y);
      float band = exp(-((along + 0.24) * (along + 0.24)) / 0.0098) + 0.35 * exp(-((along + 0.05) * (along + 0.05)) / 0.0512);
      col += vec3(band * uGloss * min(1.0, 0.25 + 1.1 * vUv.y));
    }
    // the sheen: a soft band sweeping across the picture, slowly with time and quickly as the card turns
    float diag = (vUv.x + vUv.y) * 0.7071;
    float at = fract(uTime * 0.11 + vSeed) * 2.2 - 0.4 + 2.4 * (vView.x * 0.7 + vView.y * 0.3);
    float sheen = exp(-((diag - at) * (diag - at)) / 0.0045) + 0.4 * exp(-((diag - at + 0.09) * (diag - at + 0.09)) / 0.0016);
    col += uSeam * sheen * uSheen * (0.45 + 0.55 * vNear);
    if (wild) {
      // pass 25: the wild card: the picture still shown, washed violet, deep purple toward its edge
      float we = smoothstep(0.42, 1.0, max(abs(vUv.x - 0.5), abs(vUv.y - 0.5)) * 2.0);
      col = mix(col * vec3(0.8, 0.62, 1.0) + uWild * 0.08, uWild * 1.2, we * 0.85);
      col += uWildRim * we * we * (0.1 + 0.3 * vFx.w);
    }
  } else if (wild) {
    // pass 25: the wild card's frame: deep purple, its outer edge alight, brighter while it darts
    float rim = smoothstep(0.86, 1.0, max(abs(vXY.x), abs(vXY.y)));
    col = uWild * vCol * (0.9 + 0.3 * vLook.w + 0.25 * vNear);
    col += uWildRim * rim * (0.5 + 0.3 * vNear + 0.6 * vFx.w);
  } else {
    // the frame: the accent, lit by the lamp, its outer edge glowing brighter as the card nears
    float rim = smoothstep(0.9, 1.0, max(abs(vXY.x), abs(vXY.y)));
    col = uFrame * vCol * (0.82 + 0.3 * vLook.w + 0.25 * vNear);
    col += uFrame * rim * (0.18 + 0.5 * vNear + 0.35 * vLook.w);
  }
  if (piece && gl_FrontFacing) {
    // a piece's broken edge, hot at the break and cooling
    col = mix(col, uHot, edge * heat * 0.85) + uHot * edge * heat * 0.25;
  }
  col = mix(col, uEmber, burn * 0.9) + uEmber * burn * 0.35;
  col = mix(col, uSeam, popEdge * 0.75);
  col = mix(col, uHot, clamp(vLook.z, 0.0, 1.0) * 0.7);
  gl_FragColor = vec4(col, 1.0);
  #include <colorspace_fragment>
}`;

/** The geometry of one finish as a three.js instanced geometry with the deck's instance attributes. */
function buildGeometry(THREE, finish, inst) {
  const a = deckArrays(finish);
  const geo = new THREE.InstancedBufferGeometry();
  geo.setIndex(new THREE.BufferAttribute(a.index, 1));
  geo.setAttribute('position', new THREE.BufferAttribute(a.position, 3));
  geo.setAttribute('aAnchor', new THREE.BufferAttribute(a.anchor, 2));
  geo.setAttribute('aShade', new THREE.BufferAttribute(a.color, 3));
  geo.setAttribute('uv', new THREE.BufferAttribute(a.uv, 2));
  geo.setAttribute('aKind', new THREE.BufferAttribute(a.kind, 1));
  for (const k of Object.keys(inst)) geo.setAttribute(k, inst[k]);
  geo.instanceCount = 0;
  return { geo, arrays: a };
}

const NL = 32;   // per-layer records (pictures.js has 18 layers)
const PENDING = 4, PENDING_FRAMES = 3, MATCH_FRAMES = 3;

export function createCards({ THREE, texture, finish = null, cut = null }) {
  const N = DECK_CAP;
  const inst = {};
  const mk = (k) => new THREE.InstancedBufferAttribute(new Float32Array(N * k), k).setUsage(THREE.DynamicDrawUsage);
  inst.aC = mk(4); inst.aR = mk(3); inst.aU = mk(3); inst.aLook = mk(4); inst.aShard = mk(4); inst.aBand = mk(4); inst.aBox = mk(4); inst.aFx = mk(4);
  const { aC, aR, aU, aLook, aShard, aBand, aBox, aFx } = inst;
  let fin = finish && FINISHES.includes(finish) ? finish : switches.option(CARD_OPTION.name, CARD_OPTION.choices, CARD_OPTION.fallback);
  let built = buildGeometry(THREE, fin, inst);
  let spec = deckSpec(fin);
  const U = {
    uPics: { value: texture },
    uFrame: { value: new THREE.Color(0xff69b4) },
    uCore: { value: new THREE.Color(0x3a1838) },
    uSeam: { value: new THREE.Color(0xffd6ea) },
    uHot: { value: new THREE.Color(0xffe6c4) },
    uEmber: { value: new THREE.Color(0xff9a5a) },
    uGloss: { value: spec.gloss },
    uSheen: { value: 0.16 },
    uTime: { value: 0 },
    uAspect: { value: ASPECT },
    uJagA: { value: SHATTER.jagA },
    uJagR: { value: SHATTER.jagR },
    uPicHalf: { value: new THREE.Vector2(spec.picHW, spec.picHH) },
    uFaceHalf: { value: new THREE.Vector2(DECK.hw, DECK.hh) },
    // pass 25 (TARGETS)
    uWords: { value: null },
    uBarInk: { value: new THREE.Color(0xf1e8ff) },
    uWild: { value: new THREE.Color(WILD.frame) },
    uWildRim: { value: new THREE.Color(WILD.rim) },
  };
  // pass 25: the bars' words on one sheet (BARS.atlas px square, BARS.cols by BARS.rows cells), white on black
  const sheet = (() => {
    const S = BARS.atlas;
    let canvas = null;
    try {
      if (typeof document !== 'undefined' && document.createElement) { canvas = document.createElement('canvas'); canvas.width = S; canvas.height = S; }
      else if (typeof OffscreenCanvas !== 'undefined') canvas = new OffscreenCanvas(S, S);
    } catch (e) { canvas = null; }
    const g = canvas ? canvas.getContext('2d') : null;
    const tex = g ? new THREE.CanvasTexture(canvas) : new THREE.DataTexture(new Uint8Array(4), 1, 1);
    tex.flipY = false; tex.generateMipmaps = false; tex.minFilter = THREE.LinearFilter; tex.magFilter = THREE.LinearFilter;
    tex.wrapS = tex.wrapT = THREE.ClampToEdgeWrapping;
    tex.needsUpdate = true;
    return { canvas, g, tex, words: [] };
  })();
  U.uWords.value = sheet.tex;
  /** The words the bars wear: the level's own triggers first, filled up from barred.js BAR_WORDS. Not in a frame. */
  function setBarWords(list) {
    const words = barWords(list);
    sheet.words = words;
    const g = sheet.g;
    if (!g) return words.length;
    const S = BARS.atlas, cw = S / BARS.cols, ch = S / BARS.rows;
    try {
      g.setTransform(1, 0, 0, 1, 0, 0);
      g.fillStyle = '#000'; g.fillRect(0, 0, S, S);
      g.fillStyle = '#fff'; g.textAlign = 'center'; g.textBaseline = 'middle';
      g.font = '900 ' + Math.round(ch * 0.8) + 'px "Segoe UI", "Arial Black", Arial, sans-serif';
      for (let i = 0; i < words.length; i++) {
        const cx = (i % BARS.cols) * cw + cw / 2, cy = Math.floor(i / BARS.cols) * ch + ch / 2 + 1;
        const w = g.measureText(words[i]).width || 1;
        const k = Math.min(1, (cw - 8) / w);   // a long word is drawn narrower, never smaller
        g.setTransform(k, 0, 0, 1, cx, cy);
        g.fillText(words[i], 0, 0);
      }
      g.setTransform(1, 0, 0, 1, 0, 0);
    } catch (e) { /* a sheet with no words: the bars stay plain black */ }
    sheet.tex.needsUpdate = true;
    return words.length;
  }
  setBarWords(null);
  const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG, side: THREE.DoubleSide,
    transparent: false, depthTest: true, depthWrite: true });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(built.geo, mat);
  mesh.name = 'cut-cards';
  mesh.frustumCulled = false;
  mesh.renderOrder = 8;
  mesh.visible = false;
  const fx = createCardFx({ THREE });
  let n = 0, own = 0, frames = 0, clock = 0, lastNow = null, dt = 0;
  let timeScale = 1;   // a probe's slow motion of this look's own clock (stills of a shatter in a slow emulator); never gameplay
  const flying = new Set();     // the picture layers the play lane drew whole this frame (bubbleLook reads it)
  const link = linkOf(THREE);
  const rand = seeded(0x51a77e2);

  // ---- per-layer memory (a layer is one picture, so one card) ---------------------------------------------------
  const wholeLast = new Float64Array(NL).fill(-1e9), born = new Float64Array(NL).fill(-1e9);
  const popAcc = new Float32Array(NL);
  const trail = new Float32Array(NL * JUICE.trailN * 3), trailN = new Uint8Array(NL), trailHead = new Uint8Array(NL);
  const trailAt = new Float64Array(NL).fill(-1e9);
  // the pose each layer was last drawn in (tumbled, scaled), to shatter from and to match a hit against
  const poseC = new Float32Array(NL * 3), poseR = new Float32Array(NL * 3), poseU = new Float32Array(NL * 3), poseS = new Float32Array(NL);
  const poseFrame = new Int32Array(NL).fill(-1000);
  const shot = new Uint8Array(NL);            // the layer was shot: its later puts are swallowed until it is lent anew
  const flourishAt = new Float64Array(NL).fill(-1e9);
  // pass 25 (TARGETS): each layer's variant (0 plain, 1 barred, 2 wild), the bars still on it, their word rows
  const vk = new Uint8Array(NL), barMask = new Uint8Array(NL), barRowsOf = new Uint16Array(NL);
  const flyBars = [];
  for (let i = 0; i < BARS_FLYING; i++) flyBars.push({ live: false, t0: 0, i: 0, row: 0, side: 1, seed: 0, s: 1, layer: -1, c: { x: 0, y: 0, z: 0 }, r: { x: 1, y: 0, z: 0 }, u: { x: 0, y: 1, z: 0 } });
  let barSeq = 0;
  const st = { hits: 0, beatHits: 0, heard: 0, matched: 0, pending: 0, unmatched: 0, fromClip: 0, swallowed: 0, piecesPeak: 0, piecesNow: 0, flourishes: 0, firstFrameHits: 0, listened: false, bars: 0, barsOff: 0, barsFlying: 0, wild: 0 };

  // ---- the shatters (pooled) -------------------------------------------------------------------------------------
  const shatters = [];
  for (let i = 0; i < SHATTERS; i++) {
    const pieces = []; for (let k = 0; k < 16; k++) pieces.push(makePiece());
    shatters.push({ live: false, layer: -1, t0: 0, n: 0, pieces, hx: 0, hy: 0, onBeat: false, view: 1, vz: 0, ember: new Float32Array(16),
      base: { c: { x: 0, y: 0, z: 0 }, r: { x: 1, y: 0, z: 0 }, u: { x: 0, y: 1, z: 0 }, f: { x: 0, y: 0, z: 1 }, s: 1, hw: DECK.hw, hh: DECK.hh } });
  }
  const pend = [];
  for (let i = 0; i < PENDING; i++) pend.push({ live: false, frame: 0, x: 0, y: 0, z: 0, onBeat: false, sliced: false, lx: 0, ly: 0, lz: 0 });
  const pops = [];
  for (let i = 0; i < 4; i++) pops.push({ at: -1e9, x: 0, y: 0, z: 0 });
  let popNext = 0;

  // ---- what the music and the run say ----------------------------------------------------------------------------
  const heard = { cut: null, energy: null, score: null, beat: 0, lastCut: { at: -1e9, onBeat: false, point: { x: 0, y: 0, z: 0 }, has: false } };
  let chain = 0, chainAt = -1e9;   // hits in a row, counted here when nothing tells us the combo
  let offListen = [];
  /**
   * Hear the game (the merge wires it: cards.listen(cut) once after createCards). 'cut' shatters the card the shot
   * met; 'pop' tells a flash bubble's cards to leave with a flourish; cut.energy and 'beat' move the glow.
   */
  function listen(c) {
    for (const o of offListen) { try { o(); } catch (e) { /* ignore */ } }
    offListen = [];
    heard.cut = c || null; heard.energy = c ? c.energy : null; heard.score = c ? c.score : null;
    link.cut = c || null;   // pass 30 (FRAMES): pictures.js reads the video's time and track from the game's cut
    st.listened = !!c;
    if (!c || typeof c.on !== 'function') return () => {};
    offListen.push(c.on('cut', (e) => {
      if (!e) return;
      const L = heard.lastCut;
      L.at = clock; L.onBeat = !!e.onBeat; L.has = true;
      // pass 22 (BLADE): a laser cut carries its stroke (line { a, b }): the card parts in two along it
      if (e.point) { L.point.x = e.point.x; L.point.y = e.point.y; L.point.z = e.point.z; onHit(e.point, !!e.onBeat, e.by === 'laser' && e.line && e.line.a && e.line.b ? e.line : null); }
    }));
    offListen.push(c.on('pop', (e) => { if (e && e.point) notePop(e.point.x, e.point.y, e.point.z); }));
    offListen.push(c.on('beat', (b) => { heard.beat = b && b.downbeat ? 1 : 0.6; }));
    return () => listen(null);
  }

  function setFinish(name) {
    const f = FINISHES.includes(name) ? name : null;
    if (!f || f === fin) return;
    fin = f;
    const old = built.geo;
    built = buildGeometry(THREE, fin, inst);
    built.geo.instanceCount = old.instanceCount;
    mesh.geometry = built.geo;
    // the instance attributes are shared with the new geometry, so only the old index and vertex buffers go
    for (const k of Object.keys(inst)) old.deleteAttribute(k);
    old.dispose();
    spec = deckSpec(fin);
    U.uGloss.value = spec.gloss;
    U.uPicHalf.value.set(spec.picHW, spec.picHH);
  }
  const offOpt = switches.onOption(CARD_OPTION.name, (v) => setFinish(v));

  /** Palette: '#rrggbb' strings for the frame (accent), the seam (pale) and the core (ground). */
  function setPalette(pal) {
    if (!pal) return;
    if (pal.accent) U.uFrame.value.set(pal.accent);
    if (pal.pale) { U.uSeam.value.set(pal.pale); U.uHot.value.set(0xffe6c4).lerp(U.uSeam.value, 0.3); }
    if (pal.ground) { U.uCore.value.set(pal.ground); U.uCore.value.lerp(U.uFrame.value, 0.18); }
    fx.setPalette(pal);
  }

  function begin() {
    n = 0; own = 0; frames++;
    st.bars = 0; st.wild = 0;   // pass 25: the bars on cards and the wild cards drawn this frame
    flying.clear();
    // a visual clock for the tumble and the light only (gameplay never reads it)
    const now = typeof performance !== 'undefined' ? performance.now() / 1000 : frames / 72;
    dt = (lastNow != null ? Math.min(0.1, Math.max(0, now - lastNow)) : 0) * timeScale;
    clock += dt;
    lastNow = now;
    U.uTime.value = clock % 4096;
    heard.beat = Math.max(0, heard.beat - dt / 0.16);
    fx.begin(dt);
    for (const p of pend) if (p.live && frames - p.frame > PENDING_FRAMES) { p.live = false; st.unmatched++; }
  }

  const _r = { x: 0, y: 0, z: 0 }, _u = { x: 0, y: 0, z: 0 }, _f = { x: 0, y: 0, z: 0 }, _c = { x: 0, y: 0, z: 0 };
  const _pop = { swell: 1, toward: 0, front: 0, glow: 0, motes: 0 };
  const _fl = { scale: 1, flip: 0 };
  /** One instance, raw: centre c, unit right r and up u, scale s, the picture layer, fade, flash, glow, a piece or null, pop front and glow. */
  function write(c, r, u, s, layer, fade, flash, glow, pc = null, sh = null, heat = 0, front = 0, popGlow = 0, vz = 0, vw = 0) {
    if (n >= N) return false;
    aC.setXYZW(n, c.x, c.y, c.z, s);
    aR.setXYZ(n, r.x, r.y, r.z);
    aU.setXYZ(n, u.x, u.y, u.z);
    aLook.setXYZW(n, layer, fade, flash, glow);
    if (pc) {
      aShard.setXYZW(n, sh.hx, sh.hy, pc.a0, pc.w);
      aBand.setXYZW(n, pc.r0, pc.r1, heat, 1);
      aBox.setXYZW(n, pc.bx0, pc.by0, pc.bx1, pc.by1);
    } else {
      aShard.setXYZW(n, 0, 0, 0, 0); aBand.setXYZW(n, 0, 0, 0, 0); aBox.setXYZW(n, -1, -1, 1, 1);
    }
    aFx.setXYZW(n, front, popGlow, vz, vw);
    n++;
    return true;
  }
  // ---- pass 25 (TARGETS): the bars of a barred card -----------------------------------------------------------------
  const _bc = { x: 0, y: 0, z: 0 }, _br = { x: 0, y: 0, z: 0 }, _bu = { x: 0, y: 0, z: 0 };
  const _bf = { dx: 0, dy: 0, dz: 0, roll: 0, flip: 0, scale: 1, fade: 1, flash: 0, done: false };
  /**
   * Bar i of the card at centre c (unit right r, up u, scale s): the card body collapsed onto the bar's strip, stood
   * proud of the face. fl is its flight (barFlight) once knocked off, else null.
   */
  function writeBar(c, r, u, s, layer, i, row, fade, flash, front, pglow, fl) {
    if (n >= N) return false;
    const b = BARS.bands[i];
    const hb = (b[1] - b[0]) / 2, mid = (b[0] + b[1]) / 2;
    const fx2 = r.y * u.z - r.z * u.y, fy2 = r.z * u.x - r.x * u.z, fz2 = r.x * u.y - r.y * u.x;   // the card's facing
    const up = mid * DECK.hh * s, out = BARS.proud * spec.thick * s;
    let x = c.x + u.x * up + fx2 * out, y = c.y + u.y * up + fy2 * out, z = c.z + u.z * up + fz2 * out;
    _br.x = r.x; _br.y = r.y; _br.z = r.z; _bu.x = u.x; _bu.y = u.y; _bu.z = u.z;
    let sc = s * BARS.over, fd = fade, fh = flash;
    if (fl) {
      x += r.x * fl.dx + u.x * fl.dy + fx2 * fl.dz; y += r.y * fl.dx + u.y * fl.dy + fy2 * fl.dz; z += r.z * fl.dx + u.z * fl.dy + fz2 * fl.dz;
      // the tumble: a roll about the facing, then a flip about the bar's own long axis
      const cr = Math.cos(fl.roll), sr = Math.sin(fl.roll);
      const rx = r.x * cr + u.x * sr, ry = r.y * cr + u.y * sr, rz = r.z * cr + u.z * sr;
      const ux = u.x * cr - r.x * sr, uy = u.y * cr - r.y * sr, uz = u.z * cr - r.z * sr;
      const cf = Math.cos(fl.flip), sf = Math.sin(fl.flip);
      _br.x = rx; _br.y = ry; _br.z = rz;
      _bu.x = ux * cf + fx2 * sf; _bu.y = uy * cf + fy2 * sf; _bu.z = uz * cf + fz2 * sf;
      sc *= fl.scale; fd = fl.fade; fh = Math.max(fh, fl.flash);
    }
    _bc.x = x; _bc.y = y; _bc.z = z;
    aC.setXYZW(n, x, y, z, sc);
    aR.setXYZ(n, _br.x, _br.y, _br.z);
    aU.setXYZ(n, _bu.x, _bu.y, _bu.z);
    aLook.setXYZW(n, layer, fd, fh, 0);
    aShard.setXYZW(n, 0, 0, 0, 0); aBand.setXYZW(n, 0, 0, 0, 0); aBox.setXYZW(n, -1, -hb, 1, hb);
    aFx.setXYZW(n, front, pglow, 1, row);
    n++;
    return true;
  }
  /** Bar i of layer k leaves the card (pose c, r, u, s): the pop off the face, the tumble, the burst where the bar sat. */
  function knockBar(k, i, c, r, u, s) {
    let q = null;
    for (const f of flyBars) { if (!f.live) { q = f; break; } if (!q || f.t0 < q.t0) q = f; }
    q.live = true; q.t0 = clock; q.i = i; q.row = rowOf(barRowsOf[k], i); q.layer = k; q.s = s;
    q.side = (barSeq++ & 1) ? 1 : -1; q.seed = rand();
    q.c.x = c.x; q.c.y = c.y; q.c.z = c.z; q.r.x = r.x; q.r.y = r.y; q.r.z = r.z; q.u.x = u.x; q.u.y = u.y; q.u.z = u.z;
    st.barsOff++;
    // the burst in its place: a ring that opens along the bar and a handful of sparks toward the player
    const b = BARS.bands[i], mid = (b[0] + b[1]) / 2;
    const fx2 = r.y * u.z - r.z * u.y, fy2 = r.z * u.x - r.x * u.z, fz2 = r.x * u.y - r.y * u.x;
    const up = mid * DECK.hh * s, out = (BARS.proud + 0.6) * spec.thick * s;
    const px = c.x + u.x * up + fx2 * out, py = c.y + u.y * up + fy2 * out, pz = c.z + u.z * up + fz2 * out;
    const hw = DECK.hw * s, view = viewScale(eyeDist(px, py, pz));
    const m = motionK();
    const vivid = colourOf(k);
    fx.ring(px, py, pz, hw * 0.2, hw * 0.7, 0.005 * view, 0.26, C.pale, 0.38);
    const cnt = Math.round(10 * Math.max(0.4, m));
    for (let j = 0; j < cnt; j++) {
      const along = (fx.rand() * 2 - 1) * hw, sp = (0.35 + 0.5 * fx.rand()) * view;
      const a = fx.rand() * Math.PI * 2, ca = Math.cos(a) * 0.6, sa = Math.sin(a) * 0.6;
      const vx = (r.x * ca + u.x * sa + fx2 * 0.7) * sp, vy = (r.y * ca + u.y * sa + fy2 * 0.7) * sp + 0.1, vz = (r.z * ca + u.z * sa + fz2 * 0.7) * sp;
      const pick = fx.rand();
      const col = pick < 0.5 ? C.pale : pick < 0.8 && vivid ? vividRgb(vivid) : C.accent;
      fx.mote(px + r.x * along, py + r.y * along, pz + r.z * along, vx, vy, vz, (0.003 + 0.004 * fx.rand()) * view, col, 0.9, 0.25 + 0.25 * fx.rand(), 2.6, 0.7 * view);
    }
  }
  function drawBars(m) {
    let live = 0;
    for (const q of flyBars) {
      if (!q.live) continue;
      barFlight(clock - q.t0, q.side, q.seed, q.s, m, _bf);
      if (_bf.done) { q.live = false; continue; }
      live++;
      writeBar(q.c, q.r, q.u, q.s, q.layer, q.i, q.row, 1, 0, 0, 0, _bf);
    }
    st.barsFlying = live;
  }
  const colourOf = (layer) => {
    const p = link.pictures;
    return p && typeof p.colourOf === 'function' ? p.colourOf(layer) : null;
  };
  const music = () => (heard.energy ? clamp01((heard.energy.level || 0) * 0.7 + (heard.energy.kick || 0) * 0.3) : 0) * 0.7 + heard.beat * 0.3;
  const eyeDist = (x, y, z) => Math.hypot(x - eyeF.x, y - eyeF.y, z - eyeF.z);

  /**
   * One card (play/index.js): centre c, unit right r and up u, unit facing f, scale s, its picture layer, fade 0..1
   * (burnt away below 1), flash 0..1, glow 0..1 (the frame brightens), a clip [nx, ny, d] or null, and pop 0..1: the
   * edge pop's progress over about JUICE.popS. A put with a clip (round 3's halves) is a hit on that card: it
   * shatters, and nothing of the halves is drawn. A put of a layer already shot is swallowed.
   */
  function put(c, r, u, f, s, layer, fade, flash, glow, clip, pop = 0, variant = 0, mask = 0, rows = 0, heat = 0) {
    const k = layer | 0, ok = k >= 0 && k < NL;
    if (ok && shot[k]) { st.swallowed++; return true; }
    const vr = variant | 0;
    if (clip) {
      if (!ok) return false;
      // round 3's halves: the card was hit. From its last whole pose if it was drawn lately, else from this put.
      const recent = frames - poseFrame[k] <= MATCH_FRAMES;
      if (!recent) storePose(k, c, r, u, s);
      const L = heard.lastCut;
      let hx = 0, hy = 0;
      if (L.has && clock - L.at < 0.15) {
        facePointOf(L.point, pc3(poseC, k, _c), pc3(poseR, k, _r), pc3(poseU, k, _u), DECK.hw * poseS[k], DECK.hh * poseS[k], _fp);
        hx = _fp.X; hy = _fp.Y;
      } else {
        const ch = chordOf(clip, _ch);
        if (ch) { hx = (ch.x0 + ch.x1) / 2; hy = (ch.y0 + ch.y1) / 2; }
      }
      st.fromClip++;
      startShatter(k, hx, hy, L.has && clock - L.at < 0.15 ? L.onBeat : false);
      st.swallowed++;
      return true;
    }
    if (own >= CARD.cap) return false;
    const m = motionK();
    flying.add(layer);
    tumble(r, u, f, layer, _r, _u);
    _c.x = c.x; _c.y = c.y; _c.z = c.z;
    let sc = s, front = 0, pglow = 0;
    const fresh = ok && clock - wholeLast[k] > 0.3;
    if (fresh) { born[k] = clock; trailN[k] = 0; popAcc[k] = 0; flourishAt[k] = -1e9; checkFlourish(k, c, s); }
    // pass 25 (TARGETS): what this layer's card is; a new card starts with the bars the play lane says
    if (ok) { if (fresh || vk[k] !== vr) { vk[k] = vr; barMask[k] = vr === 1 ? mask & 7 : 0; } barRowsOf[k] = rows; }
    if (ok) wholeLast[k] = clock;
    if (ok && clock - flourishAt[k] < TARGET.flourishS) {
      // thrown by a flash bubble: one turn about its up, overshooting its size a little as it settles
      flourishLook(clock - flourishAt[k], m, _fl);
      sc *= _fl.scale;
      if (_fl.flip) {
        const cs = Math.cos(_fl.flip), sn = Math.sin(_fl.flip);
        const fx2 = _r.y * _u.z - _r.z * _u.y, fy2 = _r.z * _u.x - _r.x * _u.z, fz2 = _r.x * _u.y - _r.y * _u.x;
        _r.x = _r.x * cs + fx2 * sn; _r.y = _r.y * cs + fy2 * sn; _r.z = _r.z * cs + fz2 * sn;
      }
    }
    if (pop > 0) {
      edgePopLook(pop, m, _pop);
      sc *= _pop.swell;
      // toward the eye: f faces it (a tumbled card's own facing is near enough)
      const tw = _pop.toward * DECK.hh * s;
      _c.x += f.x * tw; _c.y += f.y * tw; _c.z += f.z * tw;
      front = _pop.front; pglow = _pop.glow;
    }
    // a shot still waiting for this card (it was hit before it was ever drawn): it shatters now, from this pose
    if (ok && matchPending(k, _c, _r, _u, sc)) { st.swallowed++; return true; }
    if (!write(_c, _r, _u, sc, layer, fade, flash, glow, null, null, 0, front, pglow, vr === 2 ? 2 : 0, vr === 2 ? heat : 0)) return false;
    own++;
    if (ok) storePose(k, _c, _r, _u, sc);
    if (vr === 2) st.wild++;
    if (ok && vr === 1) {
      // a bar the play lane took away since the last frame pops off; the bars still on are drawn on the card
      const lost = barMask[k] & ~mask & 7;
      if (lost) for (let i = 0; i < BARS.n; i++) if (lost & (1 << i)) knockBar(k, i, _c, _r, _u, sc);
      barMask[k] = mask & 7;
      for (let i = 0; i < BARS.n; i++) if (mask & (1 << i)) { if (writeBar(_c, _r, _u, sc, layer, i, rowOf(rows, i), fade, flash * 0.5, front, pglow, null)) st.bars++; }
    }
    lightWhole(k, ok, _c, _r, _u, sc, fade, glow, pop, m);
    return true;
  }
  const _ch = { x0: 0, y0: 0, x1: 0, y1: 0 };
  const _fp = { X: 0, Y: 0, off: 0 };
  function storePose(k, c, r, u, s) {
    poseC[k * 3] = c.x; poseC[k * 3 + 1] = c.y; poseC[k * 3 + 2] = c.z;
    poseR[k * 3] = r.x; poseR[k * 3 + 1] = r.y; poseR[k * 3 + 2] = r.z;
    poseU[k * 3] = u.x; poseU[k * 3 + 1] = u.y; poseU[k * 3 + 2] = u.z;
    poseS[k] = s; poseFrame[k] = frames;
  }
  function pc3(arr, k, out) { out.x = arr[k * 3]; out.y = arr[k * 3 + 1]; out.z = arr[k * 3 + 2]; return out; }
  /** How far a shot's point may sit off the card it hit (the play lane's cone is generous, wider for far cards). */
  const tolFor = (dist) => 0.12 + 0.07 * dist;

  const _mc = { x: 0, y: 0, z: 0 }, _mr = { x: 0, y: 0, z: 0 }, _mu = { x: 0, y: 0, z: 0 };
  /** A shot met a card at `point`: shatter the card drawn lately that it lies on, else wait a few frames for it. */
  function onHit(point, onBeat, line = null) {
    st.heard++;
    if (line) { _ld.x = line.b.x - line.a.x; _ld.y = line.b.y - line.a.y; _ld.z = line.b.z - line.a.z; }
    let best = -1, bestOff = Infinity, bx = 0, by = 0;
    for (let k = 0; k < NL; k++) {
      if (shot[k] || frames - poseFrame[k] > MATCH_FRAMES) continue;
      facePointOf(point, pc3(poseC, k, _mc), pc3(poseR, k, _mr), pc3(poseU, k, _mu), DECK.hw * poseS[k], DECK.hh * poseS[k], _fp);
      if (_fp.off < bestOff) { bestOff = _fp.off; best = k; bx = _fp.X; by = _fp.Y; }
    }
    if (best >= 0 && bestOff <= tolFor(eyeDist(point.x, point.y, point.z))) {
      st.matched++;
      startShatter(best, bx, by, onBeat, line ? _ld : null);
      return true;
    }
    // not drawn yet (or not where we thought): wait for its first put
    let p = null;
    for (const q of pend) { if (!q.live) { p = q; break; } if (!p || q.frame < p.frame) p = q; }
    p.live = true; p.frame = frames; p.x = point.x; p.y = point.y; p.z = point.z; p.onBeat = onBeat;
    p.sliced = !!line; if (line) { p.lx = _ld.x; p.ly = _ld.y; p.lz = _ld.z; }
    st.pending++;
    return false;
  }
  function matchPending(k, c, r, u, s) {
    for (const p of pend) {
      if (!p.live) continue;
      facePointOf(p, c, r, u, DECK.hw * s, DECK.hh * s, _fp);
      if (_fp.off > tolFor(eyeDist(p.x, p.y, p.z))) continue;
      p.live = false;
      storePose(k, c, r, u, s);
      st.matched++; st.firstFrameHits++;
      if (p.sliced) { _ld.x = p.lx; _ld.y = p.ly; _ld.z = p.lz; }
      startShatter(k, _fp.X, _fp.Y, p.onBeat, p.sliced ? _ld : null);
      return true;
    }
    return false;
  }

  const _angles = new Float64Array(16);
  const _ld = { x: 0, y: 0, z: 0 };   // pass 22 (BLADE): a laser stroke's direction in the field
  /** Card layer k was hit at face point (hx, hy): its pieces from its last drawn pose, its light, its layer held. */
  function startShatter(k, hx, hy, onBeat, line = null) {
    if (shot[k]) return;
    shot[k] = 1;
    let live = 0;
    for (const s of shatters) if (s.live) live += s.n;
    let sh = null;
    for (const s of shatters) { if (!s.live) { sh = s; break; } if (!sh || s.t0 < sh.t0) sh = s; }
    if (sh.live) { live -= sh.n; sh.live = false; }   // the oldest gives way
    const m = motionK();
    let wedges = wedgesFor(onBeat, live);
    while (wedges > 3 && live + wedges * 2 > SHATTER.cap) wedges--;
    // still too many in the air: the oldest others give way too, so the pieces never pass SHATTER.cap
    while (live + wedges * 2 > SHATTER.cap) {
      let old = null;
      for (const s of shatters) if (s.live && (!old || s.t0 < old.t0)) old = s;
      if (!old) break;
      live -= old.n; old.live = false;
    }
    const B = sh.base;
    pc3(poseC, k, B.c); pc3(poseR, k, B.r); pc3(poseU, k, B.u);
    B.f.x = B.r.y * B.u.z - B.r.z * B.u.y; B.f.y = B.r.z * B.u.x - B.r.x * B.u.z; B.f.z = B.r.x * B.u.y - B.r.y * B.u.x;
    B.s = poseS[k] || 1;
    sh.live = true; sh.layer = k; sh.t0 = clock; sh.hx = hx; sh.hy = hy; sh.onBeat = !!onBeat;
    // pass 25 (TARGETS): the bars still on a barred card leave with the card; a wild card's pieces stay purple
    sh.vz = vk[k] === 2 ? 2 : 0;
    if (vk[k] === 1 && barMask[k]) {
      for (let i = 0; i < BARS.n; i++) if (barMask[k] & (1 << i)) knockBar(k, i, B.c, B.r, B.u, B.s);
      barMask[k] = 0;
    }
    // pass 22 (BLADE): a laser stroke parts the card in two along it (its angle in the face's true proportion)
    if (line) {
      const lx = (line.x * B.r.x + line.y * B.r.y + line.z * B.r.z) / (DECK.hw * B.s), ly = (line.x * B.u.x + line.y * B.u.y + line.z * B.u.z) / (DECK.hh * B.s);
      sh.n = slicePlan(hx, hy, Math.atan2(ly, lx * ASPECT), rand, Math.max(0.5, m), sh.pieces);
      st.slices = (st.slices || 0) + 1;
    } else sh.n = shardPlan(hx, hy, wedges, rand, Math.max(0.5, m), sh.pieces);
    sh.ember.fill(0);
    sh.view = viewScale(eyeDist(B.c.x, B.c.y, B.c.z));
    // the wedges' start angles, for the cracks of light
    let na = 0;
    for (let i = 0; i < sh.n && na < 16; i++) { const p = sh.pieces[i]; if (p.inner || p.r0 === 0) _angles[na++] = p.a0; }
    let streak;
    if (heard.score && Number.isFinite(heard.score.combo)) streak = heard.score.combo;
    else { chain = clock - chainAt < 2.5 ? chain + 1 : 1; chainAt = clock; streak = chain; }
    fx.hit({ c: B.c, r: B.r, u: B.u, f: B.f, hw: DECK.hw * B.s, hh: DECK.hh * B.s, hx, hy, colour: colourOf(k), onBeat: !!onBeat, streak, m, view: sh.view, angles: _angles, n: na, seam: !!line });
    st.hits++; if (onBeat) st.beatHits++;
  }

  /** Whether layer k's pieces are still in the air (pictures.js keeps a layer given back until they are gone). */
  function holds(k) {
    for (const s of shatters) if (s.live && s.layer === k) return true;
    return false;
  }
  /** pictures.js lent layer k anew: a new card wears it, so its puts are drawn again. */
  function relent(k) { if (k >= 0 && k < NL) { shot[k] = 0; poseFrame[k] = -1000; wholeLast[k] = -1e9; vk[k] = 0; barMask[k] = 0; } }

  /** A bubble popped at (x, y, z): the cards born near it now or a moment ago were thrown by it. */
  function notePop(x, y, z) {
    const p = pops[popNext]; popNext = (popNext + 1) % pops.length;
    p.at = clock; p.x = x; p.y = y; p.z = z;
    // cards already born this frame or the last few (the play lane may have flown them before the pop was told)
    for (let k = 0; k < NL; k++) {
      if (shot[k] || clock - born[k] > 0.12 || flourishAt[k] > -1e8 || frames - poseFrame[k] > 2) continue;
      if (Math.hypot(poseC[k * 3] - x, poseC[k * 3 + 1] - y, poseC[k * 3 + 2] - z) > TARGET.flourishNearM) continue;
      startFlourish(k, born[k]);
    }
  }
  function checkFlourish(k, c, s) {
    for (const p of pops) {
      if (clock - p.at > TARGET.flourishWithinS) continue;
      if (Math.hypot(c.x - p.x, c.y - p.y, c.z - p.z) > TARGET.flourishNearM) continue;
      poseC[k * 3] = c.x; poseC[k * 3 + 1] = c.y; poseC[k * 3 + 2] = c.z; poseS[k] = s;
      startFlourish(k, clock);
      return;
    }
  }
  function startFlourish(k, at) {
    flourishAt[k] = at;
    st.flourishes++;
    const s = poseS[k] || 0.5;
    fx.flourish(poseC[k * 3], poseC[k * 3 + 1], poseC[k * 3 + 2], DECK.hh * s, colourOf(k), motionK());
  }

  const C = fx.C;
  /** The light of a whole card: its aura, its trail, and in an edge pop the motes off its dissolving front. */
  function lightWhole(k, ok, c, r, u, s, fade, glow, pop, m) {
    const hw = DECK.hw * s, hh = DECK.hh * s;
    const near = nearOf(eyeDist(c.x, c.y, c.z));
    const birth = ok ? birthShine(clock - born[k]) : 0;
    if (pop > 0) {
      // the aura opens out and fades with the pop's own glow
      fx.putAura(c, r, u, hw, hh, (0.04 + 0.12 * pop) * Math.max(0.5, s), C.pale, 0.55 * _pop.glow);
      if (!ok) return;
      const due = popAcc[k] + _pop.motes * dt;
      const cnt = Math.floor(due); popAcc[k] = due - cnt;
      const fr = Math.min(1.35, _pop.front);
      const fx2 = r.y * u.z - r.z * u.y, fy2 = r.z * u.x - r.x * u.z, fz2 = r.x * u.y - r.y * u.x;   // toward the eye
      const vivid = colourOf(k);
      for (let i = 0; i < cnt; i++) {
        const a = fx.rand() * Math.PI * 2;
        const ux = Math.cos(a) * fr, uy = Math.sin(a) * fr;
        if (Math.abs(ux) > 1 || Math.abs(uy) > 1) continue;
        const px = c.x + r.x * ux * hw + u.x * uy * hh, py = c.y + r.y * ux * hw + u.y * uy * hh, pz = c.z + r.z * ux * hw + u.z * uy * hh;
        const out = 0.12 + 0.18 * fx.rand();
        const ox = (r.x * Math.cos(a) + u.x * Math.sin(a)) * out, oy = (r.y * Math.cos(a) + u.y * Math.sin(a)) * out, oz = (r.z * Math.cos(a) + u.z * Math.sin(a)) * out;
        const pick = fx.rand();
        const col = pick < 0.5 ? C.pale : pick < 0.75 && vivid ? vividRgb(vivid) : C.accent;
        // out in the card's plane and a little away from the eye, never at the face
        fx.mote(px, py, pz, ox - fx2 * 0.05, oy - fy2 * 0.05 + 0.03, oz - fz2 * 0.05, 0.004 + 0.006 * fx.rand(), col, 0.7, 0.55 + 0.5 * fx.rand(), 1.6, -0.05, 1);
      }
      return;
    }
    const mus = music();
    const wildK = ok && vk[k] === 2;   // pass 25 (TARGETS): the wild card's aura is the card's own, purple and reaching further
    if (wildK) fx.putAura(c, r, u, hw, hh, (0.03 + 0.03 * near) * Math.max(0.55, s) * (1 + 0.25 * mus * m) * WILD.auraK, WILD.aura, Math.min(1, auraAlpha(near, glow, mus, birth) * 1.7 + 0.2) * fade);
    else fx.putAura(c, r, u, hw, hh, (0.03 + 0.03 * near) * Math.max(0.55, s) * (1 + 0.25 * mus * m), C.accent, auraAlpha(near, glow, mus, birth) * fade);
    if (!ok) return;
    // the trail: a point every JUICE.trailStepS, the newest first, fading behind it
    const T = JUICE.trailN;
    if (clock - trailAt[k] >= JUICE.trailStepS) {
      trailAt[k] = clock;
      trailHead[k] = (trailHead[k] + 1) % T;
      const o = (k * T + trailHead[k]) * 3;
      trail[o] = c.x; trail[o + 1] = c.y; trail[o + 2] = c.z;
      if (trailN[k] < T) trailN[k]++;
    }
    const tn = trailN[k];
    const col = wildK ? WILD.trail : birth > 0.2 ? C.pale : C.accent;
    for (let j = 1; j < tn; j++) {
      const i0 = (k * T + ((trailHead[k] - j + 1 + T) % T)) * 3, i1 = (k * T + ((trailHead[k] - j + T) % T)) * 3;
      const w = 1 - j / T;
      const a = (0.1 + 0.16 * near + 0.45 * birth) * w * fade;
      const rad = (0.006 + 0.012 * s) * (0.5 + 0.5 * w) * (1 + birth);
      for (let q = 0; q < 2; q++) {
        const t = q / 2;
        fx.dot(trail[i0] + (trail[i1] - trail[i0]) * t, trail[i0 + 1] + (trail[i1 + 1] - trail[i0 + 1]) * t, trail[i0 + 2] + (trail[i1 + 2] - trail[i0 + 2]) * t, rad, col, a);
      }
    }
  }
  const _vivid = [255, 200, 230];
  function vividRgb(v) { _vivid[0] = v[0] * 255; _vivid[1] = v[1] * 255; _vivid[2] = v[2] * 255; return _vivid; }
  const EMBER = [255, 154, 90];

  // ---- the pieces, each frame ------------------------------------------------------------------------------------
  const _pc = { x: 0, y: 0, z: 0 }, _pr = { x: 0, y: 0, z: 0 }, _pu = { x: 0, y: 0, z: 0 };
  const _lf = { t: 0, fade: 1, heat: 0 };
  function drawShatters(m) {
    let live = 0;
    for (const sh of shatters) {
      if (!sh.live) continue;
      const age = clock - sh.t0;
      if (age >= SHATTER.lifeS) { sh.live = false; continue; }
      const L = pieceLife(age, _lf);
      const flash = Math.max(0, 1 - age / 0.09);
      const gold = sh.onBeat;
      const vivid = colourOf(sh.layer);
      const B = sh.base;
      for (let i = 0; i < sh.n; i++) {
        const p = sh.pieces[i];
        if (!p.live) continue;
        const fade = pieceAt(p, age, B, sh.hx, sh.hy, sh.view, _pc, _pr, _pu);
        if (!(fade > 0)) continue;
        live++;
        if (!write(_pc, _pr, _pu, B.s, sh.layer, fade, flash, 1, p, sh, L.heat, 0, 0, sh.vz, 0)) continue;
        // embers as it burns, from points inside the piece
        if (fade < 1 && m > 0) {
          const e = embersDue(fade, dt, m, sh.ember[i]);
          sh.ember[i] = e.acc;
          const hw = DECK.hw * B.s, hh = DECK.hh * B.s;
          for (let j = 0; j < e.n; j++) {
            let X = 0, Y = 0, found = false;
            for (let tr = 0; tr < 5 && !found; tr++) {
              X = p.bx0 + (p.bx1 - p.bx0) * fx.rand(); Y = p.by0 + (p.by1 - p.by0) * fx.rand();
              found = inPiece(X, Y, sh.hx, sh.hy, p);
            }
            if (!found) continue;
            const px = _pc.x + _pr.x * X * hw + _pu.x * Y * hh, py = _pc.y + _pr.y * X * hw + _pu.y * Y * hh, pz = _pc.z + _pr.z * X * hw + _pu.z * Y * hh;
            const pick = fx.rand();
            const vk = Math.max(1, Math.sqrt(sh.view));
            const col = pick < 0.45 ? EMBER : pick < 0.7 ? (gold ? C.gold : C.warm) : vivid ? vividRgb(vivid) : C.pale;
            fx.mote(px, py, pz, (fx.rand() - 0.5) * 0.08 * vk, (0.06 + 0.1 * fx.rand()) * vk, (fx.rand() - 0.5) * 0.08 * vk, (0.0025 + 0.004 * fx.rand()) * vk, col, 0.85, 0.7 + 0.5 * fx.rand(), 1.1, -0.12 * vk, 1);
          }
        }
      }
    }
    st.piecesNow = live;
    if (live > st.piecesPeak) st.piecesPeak = live;
  }

  /** The slow tumble (cardDepth.js's slab turn): yaw about up, then pitch about right, half in low motion. */
  function tumble(r, u, f, seed, outR, outU) {
    const m = motionK();
    const ph = (seed * 0.618) % 1 * Math.PI * 2;
    const yaw = CARD_DEPTH.slabYawRad * m * Math.sin(clock * Math.PI * 2 * CARD_DEPTH.tumbleYawHz * 4 + ph);
    const pitch = CARD_DEPTH.slabPitchRad * m * Math.sin(clock * Math.PI * 2 * CARD_DEPTH.tumblePitchHz * 4 + ph * 1.7);
    const cy = Math.cos(yaw), sy = Math.sin(yaw), cp = Math.cos(pitch), sp = Math.sin(pitch);
    // yaw about u: r' = r cos + f sin (f = r x u); f' = f cos - r sin
    _f.x = r.y * u.z - r.z * u.y; _f.y = r.z * u.x - r.x * u.z; _f.z = r.x * u.y - r.y * u.x;
    outR.x = r.x * cy - _f.x * sy; outR.y = r.y * cy - _f.y * sy; outR.z = r.z * cy - _f.z * sy;
    const fx2 = _f.x * cy + r.x * sy, fy = _f.y * cy + r.y * sy, fz = _f.z * cy + r.z * sy;
    // pitch about r': u' = u cos + f' sin
    outU.x = u.x * cp + fx2 * sp; outU.y = u.y * cp + fy * sp; outU.z = u.z * cp + fz * sp;
    void f;
  }
  /** A card held inside a bubble (bubbleLook.js): the same body, never past the deck's room. */
  function putInner(c, r, u, s, layer, fade, glow) { return write(c, r, u, s, layer, fade, 0, glow); }

  // the eye in the deck's parent (the field), for the cards' nearness on the CPU side (the shader reads its own)
  const eyeF = { x: 0, y: 0, z: 0 };
  const _e = new THREE.Vector3(), _inv = new THREE.Matrix4();
  let camFn = null;
  function readEye() {
    eyeF.x = 0; eyeF.y = 0; eyeF.z = 0;
    const cam = camFn ? camFn() : null;
    if (!cam || !mesh.parent) return;
    cam.getWorldPosition(_e);
    mesh.parent.updateWorldMatrix(true, false);
    _inv.copy(mesh.parent.matrixWorld).invert();
    _e.applyMatrix4(_inv);
    eyeF.x = _e.x; eyeF.y = _e.y; eyeF.z = _e.z;
  }
  // the camera that last drew the deck (the headset's eye or the flat camera), known after its first frame
  let lastCam = null;
  mesh.onBeforeRender = function onBeforeRender(renderer, scene, camera) { lastCam = camera; };
  camFn = () => lastCam;

  function end() {
    // the pieces of shot cards, after the play lane's own cards and before the small cards inside the bubbles
    drawBars(motionK());   // pass 25 (TARGETS): the knocked bars, in the air
    drawShatters(motionK());
    // the small cards inside the bubbles, after (the bubble attributes are this frame's by now)
    if (link.bubbles && typeof link.bubbles.fill === 'function') {
      try { link.bubbles.fill(cardsLink); } catch (e) { /* the bubbles keep their film */ }
    }
    built.geo.instanceCount = n;
    mesh.visible = n > 0;
    if (n) { for (const k of Object.keys(inst)) inst[k].needsUpdate = true; }
    if (mesh.parent) fx.attach(mesh.parent);
    fx.end();
    readEye();   // for the next frame's nearness (the field does not move between frames but by millimetres)
    return n;
  }

  function api() {
    return { putInner, flying, notePop, eye: eyeF, get frame() { return frames; }, get count() { return n; }, get room() { return N - n; }, get finish() { return fin; } };
  }

  const out = {
    mesh, begin, put, end, setPalette, setFinish, putInner, listen, notePop, holds, relent, fx, setBarWords,
    get barWords() { return sheet.words.length; },
    get barWordList() { return sheet.words; },
    get count() { return n; },
    get finish() { return fin; },
    get trianglesPerCard() { return built.arrays.tris; },
    get timeScale() { return timeScale; }, set timeScale(v) { timeScale = Number(v) > 0 ? Math.min(1, Number(v)) : 1; },
    flying,
    /** Pass 31 (FX, review): the run is over: every shatter, every shot still waiting for a card and the deck's sparks go now. */
    clearFx() {
      for (const s of shatters) s.live = false;
      for (const p of pend) p.live = false;
      fx.clear();
    },
    stats: () => ({ ...st, fx: fx.stats(), instances: n, shattersLive: shatters.filter((s) => s.live).length }),
    dispose() {
      try { offOpt(); } catch (e) { /* ignore */ }
      listen(null);
      if (link.cards === cardsLink) link.cards = null;
      if (link.fx === fx) link.fx = null;
      if (link.deck === out) link.deck = null;
      if (mesh.parent) mesh.parent.remove(mesh);
      fx.dispose();
      built.geo.dispose(); mat.dispose(); sheet.tex.dispose();
    },
  };
  const cardsLink = Object.assign(api(), { holds, relent });
  link.cards = cardsLink;
  link.fx = fx;
  link.deck = out;   // the whole deck, for a probe that wires listen() the way the merge will
  if (cut) listen(cut);
  return out;
}
