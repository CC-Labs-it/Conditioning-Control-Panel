/* ============================================================================
 * dome/cut/hud/rushWord.js - pass 32, lane SHOW: the Rush's word on the video's
 * top border.
 *
 * The owner: "also make the rush visible with a text above the video (the top
 * border, pretty big) so they know when is on".
 *
 * While a Rush runs, one line sits inside the picture's top border, centred:
 * "rush" in gold and the running buff's name beside it ("chain", "pierce",
 * "stream") in pale. The letters are about RWORD.wDeg wide for the widest line
 * on a landscape picture (never wider than RWORD.maxShare of the picture), the
 * ascenders' top RWORD.topGapDeg under the picture's top edge, so the line
 * covers the picture's top band only and stays under the scoreboard (which
 * hangs above the picture, hud/board.js BOARD.gapDeg over its edge).
 *
 * Built the streak bar's way (hud/streakBar.js, the 3D digits the owner
 * approved): one 256 px atlas drawn once at mount (white words with a soft
 * skirt of alpha), each word a stack of RWORD.layers copies in one mesh (the
 * first its ink halo, the rest stepping back and down to the right as the
 * extrusion, the last its face lit from the top left), normal blended, its
 * colours the streak bar's own caps (never added light).
 *
 * In: the line rises over RWORD.inS (a short lift of RWORD.liftDeg, none at low
 * motion, where it only fades in). Out: it fades over RWORD.outS when the Rush
 * ends. Steady in between: no flash, no shake, no pulse. The house's pause
 * fades it with the board (hush). One draw while it shows, none at rest,
 * nothing allocated in a frame.
 * ==========================================================================*/

import { capLum, END_CAP, toLin } from '../sync/tone.js';
import { ramp } from '../sync/room.js';
import { placeFacing } from './ui.js';
import { BAR_GOLD, barColour } from './streakBar.js';

export const RWORD = Object.freeze({
  words: Object.freeze(['rush', 'chain', 'pierce', 'stream']),   // the atlas: one row a word
  atlas: 256, rowPx: 64,         // a 256 px atlas, four rows of 64
  fontPx: 50, weight: 800,       // each word drawn this large ...
  baseline: 46,                  // ... on this line of its row (px from the row's top)
  ascent: 0.74, descent: 0.22,   // the font's reach over and under the baseline, as shares of fontPx
  skirtPx: 6,                    // the soft skirt of alpha round each word (the ink halo reads it)
  padPx: 8,                      // each word starts this far in from its row's left edge
  gapEm: 0.32,                   // between "rush" and the name, as a share of fontPx
  wDeg: 18,                      // the widest line ("rush" and the longest name) on a landscape picture, degrees
  maxShare: 0.8,                 // never wider than this share of the picture's width
  topGapDeg: 0.35,               // the ascenders' top stays this far under the picture's top edge
  inM: 0.22,                     // metres in front of the picture's face (the board is 0.3; every target flies nearer)
  layers: 5,                     // copies a word: the ink halo, three of extrusion, the face
  depthDeg: Object.freeze([0.2, -0.24]),   // the back copy stands this far right and down (degrees at full size) ...
  depthM: 0.04,                  // ... and this far behind the face (metres)
  inS: 0.45, outS: 0.6,          // the in (at least 300 ms) and the out
  liftDeg: 0.6,                  // the in rises this far into place (none at low motion)
  hushS: 0.3,                    // the house's pause fades it with the board
});

const DEG = Math.PI / 180;
const MPD = 2 * Math.tan(DEG / 2);   // metres a degree spans at 1 m (the kit's own measure)
const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v === v ? v : 0);
const smooth = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };
const hexLin = (hex) => { const n = parseInt(String(hex).replace('#', ''), 16); return { r: toLin(((n >> 16) & 255) / 255), g: toLin(((n >> 8) & 255) / 255), b: toLin((n & 255) / 255) }; };
const PALE_LIN = Object.freeze(capLum(hexLin('#fff0f6'), END_CAP * 1.9));   // the streak bar's digits' face
const INK_LIN = Object.freeze(hexLin('#0e0614'));

/** The picture's face before the light shell has said (as hud/board.js). */
const FACE_FALLBACK = Object.freeze({ halfAz: 15.3, halfEl: 27, el: 18, lo: -9, hi: 45 });

/**
 * Draw the words into a canvas of RWORD.atlas px, one row each, white with a soft skirt (once, at mount). Answers the
 * measured width of each word in px ({ rush: w, chain: w, ... }), each at most what its row holds.
 */
export function drawWordAtlas(canvas, fontOf, R = RWORD) {
  const ctx = canvas.getContext('2d');
  const widths = {};
  const room = R.atlas - R.padPx - R.skirtPx - 2;
  if (ctx.clearRect) ctx.clearRect(0, 0, R.atlas, R.atlas);
  ctx.font = fontOf ? fontOf(R.fontPx, R.weight) : `${R.weight} ${R.fontPx}px sans-serif`;
  ctx.textAlign = 'left';
  ctx.textBaseline = 'alphabetic';
  ctx.fillStyle = '#ffffff';
  ctx.shadowColor = '#ffffff'; ctx.shadowBlur = R.skirtPx; ctx.shadowOffsetX = 0; ctx.shadowOffsetY = 0;
  for (let i = 0; i < R.words.length; i++) {
    const w = R.words[i];
    const m = ctx.measureText ? Number(ctx.measureText(w).width) || 0 : 0;
    widths[w] = Math.max(1, Math.min(room, m || R.fontPx * 0.6 * w.length));
    ctx.fillText(w, R.padPx, i * R.rowPx + R.baseline, room);
  }
  return widths;
}

/**
 * The line's layout for the widths (px) of "rush" and the name, in degrees at full size: { cell (a row's height),
 * rushX, nameX (each word's middle from the line's middle), rushW, nameW (each word's quad, skirt included), width (the
 * letters' own), top (the ascenders' top over the row's middle), bottom (the descenders' foot under it) }. The cell
 * is fixed by the widest line, so the letters are one size whatever the buff. Pure.
 */
export function lineLayout(widths, name, R = RWORD, out = {}) {
  const wr = widths.rush || 1;
  let widest = 0;
  for (let i = 1; i < R.words.length; i++) widest = Math.max(widest, widths[R.words[i]] || 0);
  const gap = R.gapEm * R.fontPx;
  const cell = (R.wDeg * R.rowPx) / (wr + gap + widest);
  const k = cell / R.rowPx;   // degrees a px
  const wn = name ? widths[name] || 0 : 0;
  const total = name ? wr + gap + wn : wr;
  out.cell = cell;
  out.width = total * k;
  out.rushX = (-total / 2 + wr / 2) * k;
  out.nameX = name ? (-total / 2 + wr + gap + wn / 2) * k : 0;
  out.rushW = (wr + 2 * R.skirtPx) * k;
  out.nameW = (wn + 2 * R.skirtPx) * k;
  out.top = (R.rowPx / 2 - (R.baseline - R.ascent * R.fontPx)) * k;
  out.bottom = (R.baseline + R.descent * R.fontPx - R.rowPx / 2) * k;
  return out;
}

/**
 * Where the line hangs for a picture face (degrees, as heartFaceDeg) at r metres, and its size: out { el (the row's
 * middle), dist, k (the size against full: under 1 only when the picture is too narrow), top, bottom (the letters'
 * reach, degrees), width }. lay is lineLayout's answer for the widest line. Pure.
 */
export function wordPlace(face, r, lay, out = {}, R = RWORD) {
  const f = face && Number.isFinite(face.hi) && Number.isFinite(face.halfAz) ? face : FACE_FALLBACK;
  const R0 = Number(r) > 1 ? Number(r) : 5;
  const fit = (2 * f.halfAz * R.maxShare) / Math.max(1e-6, R.wDeg);
  const k = Math.max(0.2, Math.min(1, fit));
  out.k = k;
  out.top = f.hi - R.topGapDeg;
  out.el = out.top - lay.top * k;
  out.bottom = out.el - lay.bottom * k;
  out.width = R.wDeg * k;
  out.dist = R0 - R.inM;
  return out;
}

const f3 = (v) => Number(v).toFixed(3);
const VERT = /* glsl */`
attribute vec3 aQ;       // a corner (x, y in -0.5..0.5) and the copy (0 the halo, then the back .. 1 the face)
attribute float aWord;   // 0 "rush", 1 the name
uniform vec4 uBox[2];    // each word: middle x, y (degrees), quad width, height (degrees)
uniform vec4 uUv[2];     // each word: its atlas rect u0, v0, du, dv
uniform vec2 uWA;        // each word's alpha
uniform vec3 uDepth;     // the extrusion: the back copy's shift right and up (degrees), and behind (local metres)
varying vec2 vUv; varying float vCopy; varying float vA; varying float vY; varying float vWord;
void main() {
  int i = int(aWord + 0.5);
  vec4 b = uBox[i]; vec4 u = uUv[i];
  float halo = step(aQ.z, 0.001);
  float back = (1.0 - aQ.z) * (1.0 - halo);
  vec2 q = aQ.xy * b.zw;
  vec3 p = vec3((b.xy + q + uDepth.xy * back) * ${MPD.toFixed(7)}, -uDepth.z * back);
  p.z -= halo * uDepth.z * 1.05;   // the halo stands just behind the back copy
  vUv = vec2(u.x + (aQ.x + 0.5) * u.z, u.y + (aQ.y + 0.5) * u.w);
  vCopy = aQ.z; vA = i == 0 ? uWA.x : uWA.y; vY = aQ.y + 0.5; vWord = aWord;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`;
const FRAG = /* glsl */`
uniform sampler2D uMap;
uniform vec3 uFaceA, uFaceB, uHi, uSideA, uSideB, uInk;
uniform float uAlpha;
varying vec2 vUv; varying float vCopy; varying float vA; varying float vY; varying float vWord;
void main() {
  float tex = texture2D(uMap, vUv).a;
  float m = vCopy < 0.001 ? smoothstep(0.06, 0.42, tex) * 0.78 : smoothstep(0.72, 0.9, tex);
  float a = m * vA * uAlpha;
  if (a < 0.004) discard;
  vec3 face = vWord < 0.5 ? uFaceA : uFaceB, side = vWord < 0.5 ? uSideA : uSideB;
  vec3 col;
  if (vCopy < 0.001) {
    col = uInk;   // the halo: the line reads over a bright picture
  } else if (vCopy > 0.99) {
    // the face, lit from the top left: its upper left edges catch the light, its lower right edges fall in shade
    vec2 o = vec2(-2.0, 2.0) / ${f3(RWORD.atlas)};
    float g = texture2D(uMap, vUv + o).a - texture2D(uMap, vUv - o).a;
    col = mix(face, uHi, clamp(-g * 1.8, 0.0, 1.0) * 0.9);
    col = mix(col, side, clamp(g * 1.8, 0.0, 1.0) * 0.6);
    col = mix(col, uHi, 0.16 * smoothstep(0.45, 0.85, vY));
  } else {
    col = mix(uInk, side, 0.25 + 0.75 * vCopy * vCopy);   // the side: dark at the back, the word's colour toward the face
  }
  gl_FragColor = vec4(col, a);
  #include <colorspace_fragment>
}`;

/**
 * createRushWord({ THREE, kit, parent, createCanvas, renderOrder }) -> { group, mesh, frame(dt, v), hush(dt, on),
 * stats(), dispose() }. v (read, never kept): { on (a Rush runs), name ('chain' | 'pierce' | 'stream' | null), face
 * (degrees, as heartFaceDeg), r (the picture's distance), size (the ui option's scale), low 0..1, tone (cut.tone) }.
 */
export function createRushWord({ THREE, kit, parent, createCanvas, renderOrder = 60 }) {
  const group = new THREE.Group();
  group.name = 'cut-hud-rushword';
  group.visible = false;
  parent.add(group);

  const canvas = createCanvas(RWORD.atlas, RWORD.atlas);
  const widths = drawWordAtlas(canvas, kit && kit.fontOf);
  const map = new THREE.CanvasTexture(canvas);
  map.generateMipmaps = false;
  map.minFilter = THREE.LinearFilter; map.magFilter = THREE.LinearFilter;
  map.needsUpdate = true;

  // every copy of both words in one mesh: the layers from the halo to the face, both words a layer (so they blend in order)
  const NL = RWORD.layers, nq = NL * 2;
  const aQ = new Float32Array(nq * 4 * 3), aWord = new Float32Array(nq * 4), index = [];
  let qn = 0;
  for (let l = 0; l < NL; l++) {
    for (let w = 0; w < 2; w++) {
      const v = qn * 4;
      for (let c = 0; c < 4; c++) {
        aQ[(v + c) * 3] = c % 2 === 0 ? -0.5 : 0.5; aQ[(v + c) * 3 + 1] = c < 2 ? -0.5 : 0.5; aQ[(v + c) * 3 + 2] = l / (NL - 1);
        aWord[v + c] = w;
      }
      index.push(v, v + 1, v + 2, v + 2, v + 1, v + 3);
      qn++;
    }
  }
  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.BufferAttribute(new Float32Array(nq * 4 * 3), 3));
  geo.setAttribute('aQ', new THREE.BufferAttribute(aQ, 3));
  geo.setAttribute('aWord', new THREE.BufferAttribute(aWord, 1));
  geo.setIndex(index);
  const U = {
    uMap: { value: map }, uBox: { value: [new THREE.Vector4(), new THREE.Vector4()] }, uUv: { value: [new THREE.Vector4(), new THREE.Vector4()] },
    uWA: { value: new THREE.Vector2() }, uDepth: { value: new THREE.Vector3(RWORD.depthDeg[0], RWORD.depthDeg[1], RWORD.depthM) },
    uFaceA: { value: new THREE.Color(BAR_GOLD.r, BAR_GOLD.g, BAR_GOLD.b) }, uFaceB: { value: new THREE.Color(PALE_LIN.r, PALE_LIN.g, PALE_LIN.b) },
    uHi: { value: new THREE.Color(PALE_LIN.r * 1.12, PALE_LIN.g * 1.12, PALE_LIN.b * 1.12) },
    uSideA: { value: new THREE.Color(BAR_GOLD.r * 0.62, BAR_GOLD.g * 0.62, BAR_GOLD.b * 0.62) }, uSideB: { value: new THREE.Color() },
    uInk: { value: new THREE.Color(INK_LIN.r, INK_LIN.g, INK_LIN.b) }, uAlpha: { value: 0 },
  };
  const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthWrite: false, depthTest: true, side: THREE.DoubleSide });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'cut-hud-rushword-mesh';
  mesh.renderOrder = renderOrder;
  mesh.frustumCulled = false;
  group.add(mesh);

  // each word's atlas rect (flipY on: v grows upward from the canvas's foot)
  const uvOf = (word, out) => {
    const i = Math.max(0, RWORD.words.indexOf(word)), w = widths[word] || 1, A = RWORD.atlas;
    out.set((RWORD.padPx - RWORD.skirtPx) / A, 1 - ((i + 1) * RWORD.rowPx) / A, (w + 2 * RWORD.skirtPx) / A, RWORD.rowPx / A);
  };
  uvOf('rush', U.uUv.value[0]);
  const widest = lineLayout(widths, 'stream');   // the cell (letter size) is the same for every name
  const lay = {}, place = {};
  const colSide = { r: 0, g: 0, b: 0 };
  const st = { a: 0, hush: 0, name: null, shownName: '', rise: 0, shows: 0, was: false, layKey: '' };

  function apply() {
    const a = smooth(st.a) * (1 - st.hush);
    U.uAlpha.value = a;
    group.visible = a > 0.003;
  }
  /** The house is paused: fade out over RWORD.hushS, back on resume (real time, also while the cut's frames are held). */
  function hush(dt, on) {
    const was = st.hush;
    st.hush = ramp(st.hush, on ? 1 : 0, dt > 0 ? dt : 0, RWORD.hushS, RWORD.hushS);
    if (st.hush !== was) apply();
  }

  function frame(dt, v) {
    const d = dt > 0 ? dt : 0;
    const size = Math.max(0, Number(v.size) || 0);
    const on = !!v.on && size > 0;
    if (on && !st.was) { st.rise = 0; st.shows++; }
    st.was = on;
    // the name: the running buff's, held through the out (the buff is gone by then)
    if (on) st.name = RWORD.words.indexOf(v.name) > 0 ? v.name : null;
    st.a = on ? Math.min(1, st.a + d / RWORD.inS) : Math.max(0, st.a - d / RWORD.outS);
    st.rise = Math.min(1, st.rise + d / RWORD.inS);
    apply();
    if (!group.visible) return;
    const low = (Number(v.low) || 0) > 0.5;
    const name = st.name || '';
    if (name !== st.shownName) { st.shownName = name; if (name) uvOf(name, U.uUv.value[1]); }
    lineLayout(widths, name || null, RWORD, lay);
    wordPlace(v.face, v.r, widest, place);
    const k = place.k * size;
    const lift = low ? 0 : -RWORD.liftDeg * (1 - smooth(st.rise));   // the in rises into place; low motion only fades
    U.uBox.value[0].set(lay.rushX * k, lift, lay.rushW * k, widest.cell * k);
    U.uBox.value[1].set(lay.nameX * k, lift, lay.nameW * k, widest.cell * k);
    U.uWA.value.set(1, name ? 1 : 0);
    U.uDepth.value.set(RWORD.depthDeg[0] * k, RWORD.depthDeg[1] * k, RWORD.depthM);
    // the name's sides: the room's tone, as the streak bar's digits take it
    barColour(v.tone && v.tone.a, 0.6, colSide);
    U.uSideB.value.setRGB(colSide.r * 0.62, colSide.g * 0.62, colSide.b * 0.62);
    placeFacing(group, 0, place.el, place.dist);
    group.scale.setScalar(place.dist);
  }

  const r2 = (x) => Math.round(x * 100) / 100;
  return {
    group, mesh, frame, hush, widths,
    stats: () => ({
      visible: group.visible, draws: group.visible ? 1 : 0, alpha: r2(U.uAlpha.value), name: st.shownName || null, shows: st.shows,
      place: { el: r2(place.el || 0), top: r2(place.top || 0), bottom: r2(place.bottom || 0), dist: r2(place.dist || 0), k: r2(place.k || 0),
        cellDeg: r2((widest.cell || 0) * (place.k || 0)), widthDeg: r2((lay.width || 0) * (place.k || 0)), widestDeg: r2(RWORD.wDeg * (place.k || 0)) },
      atlas: RWORD.atlas, tris: index.length / 3,
    }),
    dispose() { if (group.parent) group.parent.remove(group); geo.dispose(); mat.dispose(); map.dispose(); },
  };
}
