/* ============================================================================
 * dome/cut/hud/streakBar.js - pass 27, lane STREAK: the streak bar.
 *
 * The owner: "make also the streak counter way more visible , and we lose the
 * streak when we get hit, not when we miss a shot (ideally the streak is a bar
 * that fills up , and trembles when full , with streak visible in 3d over it
 * (without coverin the video)".
 *
 * One bar under the picture's foot, centred, SBAR.wDeg wide, facing the seat:
 *   the bar     a dark track with a pale outline and twelve cells, one a hit
 *               toward the next Rush (cut.buff.count of RUSH.hits). The fill
 *               runs from the left in the room's tone and warms to gold as it
 *               nears the end. While a Rush runs the bar is FULL: gold, a soft
 *               glow round it, a slow sheen along it, and it TREMBLES (a small
 *               fast shake of the bar alone, thinning over the Rush's last two
 *               bars; steady in low motion). When the Rush ends the fill runs
 *               out and starts again toward the next one
 *   the number  cut.streak.n standing on the bar as 3D digits: each digit is a
 *               stack of SBAR.layers copies stepping back and down to the right
 *               (the extrusion, real depth in the headset), the front one lit
 *               from the top left (a pale bevel on its upper left edges, a
 *               shade on its lower right). The number punches on every hit (a
 *               swell of its size, never of its brightness) and keeps counting
 *               past the Rush
 *   the word    "streak" at the bar's left end, small, in the digits' own draw
 *   the loss    'streak' lost: the bar cracks at three jagged lines, its pieces
 *               slip apart, the fill turns to ash and runs out, the digits tip
 *               and drop away; then the pieces close again (SBAR.lostS in all)
 * Low motion: no tremble, no punch, no slipping pieces, no falling digits (the
 * cracks show, the fill runs out, the digits fade).
 *
 * WHERE (barPlace): at the instrument's own distance (SBAR.dist, 2.2 m), where
 * the dome's floor hides nothing above about 28 degrees down, under the
 * picture's VISIBLE foot: the picture's own foot, or the floor's line at the
 * picture's distance where the floor hides the foot (the seated default lowers
 * the picture 8 degrees, so its last degrees are behind the floor). The digits'
 * top stays SBAR.gapDeg under that foot, so nothing of the bar is ever over the
 * video. The waveform sinks under the bar (hud/index.js, waveSinkDeg).
 *
 * THE PERFORMANCE LAW: two draws (the bar's shader quad; the digits, every
 * layer of every digit in one mesh), normal blended, colours capped at the
 * room's luminance (never added light), one 256 px atlas drawn once at mount,
 * nothing allocated in a frame, compiled with the hud's hidden parts.
 * ==========================================================================*/

import { RUSH } from '../core/flow.js';
import { capLum, END_CAP, toLin } from '../sync/tone.js';
import { ramp } from '../sync/room.js';
import { CUE_RGB } from './cueColours.js';
import { placeFacing } from './ui.js';
import { floorCutEl } from './rails.js';

export const SBAR = Object.freeze({
  wDeg: 24, hDeg: 1.9,           // the bar (1.3 read as a line in the first still)
  dist: 2.2,                     // metres: the instrument's own distance (hud/ui.js LAYOUT.dist)
  gapDeg: 0.5,                   // between the picture's visible foot and the digits' top
  digitDeg: 4.6,                 // the digits' height (the board's streak tile was 1.6, its total is 2.6)
  digitGap: 0.25,                // between the bar's top and the digits' foot
  waveGap: 0.3,                  // the waveform's tallest peak stays this far under the bar's foot
  floorClearDeg: 0.4,            // the bar's foot stays this far over the floor's line at its own distance
  quadW: 28, quadH: 6.4,         // the bar's quad: room for the halo, the glow and the slipping pieces
  cells: RUSH.hits,              // one cell a hit toward the Rush
  corner: 0.45, inset: 0.17,     // the bar's corners; the fill sits this far inside the outline
  riseS: 0.3,                    // every change of brightness or colour eases over this long at least
  fillS: 0.22,                   // the fill follows a hit over this long (a cell)
  drainS: 0.7,                   // and runs out over this long (a loss, a Rush's end)
  trembleDeg: 0.16,              // the full bar's shake, to each side
  trembleHz: Object.freeze([13, 19, 11, 17]),   // two sines across, two up and down (never a brightness change)
  punch: 0.24, punchUpS: 0.07, punchDownS: 0.3,   // a hit: the number swells this much, up and back down
  lostS: 1.5,                    // the loss, start to end
  crackInS: 0.15, slipS: 0.5, healAt: 1.0,   // the cracks show, the pieces slip, then they close from here
  fallG: 26,                     // the dropped digits' fall, degrees a second squared
  fallFadeAt: 0.45, fallS: 1.1,  // they fade from here to here
  layers: 7,                     // copies a digit: the first is its ink halo, the last its face, the rest the extrusion
  depthDeg: Object.freeze([0.36, -0.4]),   // the extrusion: the back copy stands this far right and down ...
  depthM: 0.035,                 // ... and this far behind the face (metres at the bar's distance)
  maxDigits: 3,                  // 999 at most
  atlas: 256, cols: 4, rows: 3,  // the digits' atlas: a 256 px canvas, cells of 64 by 85
  glyphPx: 80,                   // the digit drawn in each cell
  glyphShare: 0.66,              // a digit's own height as a share of its cell's
  advance: 0.56,                 // a digit's advance as a share of its height
  skirtPx: 7,                    // the soft skirt of alpha drawn round each glyph in the atlas (the ink halo reads it)
  label: 'streak',               // the word at the bar's left end, in the atlas's last two cells (index 10, twice as wide)
  labelPx: 32, labelScale: 0.5, // drawn this large in the atlas; shown at this share of a digit's cell (letters about a degree tall)
  labelX: 2.9, labelY: 0.9,     // its middle: this far in from the bar's left end, this far over the bar's top
});
/** How long a hit's punch runs. */
export const PUNCH_S = SBAR.punchUpS + SBAR.punchDownS;

const DEG = Math.PI / 180;
const MPD = 2 * Math.tan(DEG / 2);   // metres a degree spans at 1 m (the kit's own measure)
const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v === v ? v : 0);

/**
 * Where the bar hangs for a picture face (degrees, as heartFaceDeg): out { foot (the picture's visible foot), top (the
 * digits' top), digitEl (their middle), barEl (the bar's middle), bottom (its foot), dist, lifted (degrees the floor
 * pushed it up) }. floorFar: the floor's line at the picture's distance (degrees; the foot under it is hidden), floorNear:
 * the floor's line at the bar's own distance; either may be null (no floor known). size: the ui option's scale. Pure.
 */
export function barPlace(face, floorFar = null, floorNear = null, out = {}, B = SBAR, size = 1) {
  const lo = face && Number.isFinite(face.lo) ? face.lo : -9;
  const k = Number(size) > 0 ? Number(size) : 1;
  const foot = Number.isFinite(floorFar) ? Math.max(lo, floorFar) : lo;
  let top = foot - B.gapDeg;
  let bottom = top - (B.digitDeg + B.digitGap + B.hDeg) * k;
  let lifted = 0;
  if (Number.isFinite(floorNear) && bottom < floorNear + B.floorClearDeg) { lifted = floorNear + B.floorClearDeg - bottom; top += lifted; bottom += lifted; }
  out.foot = foot; out.top = top; out.bottom = bottom; out.lifted = lifted;
  out.barEl = bottom + (B.hDeg * k) / 2;
  out.digitEl = top - (B.digitDeg * k) / 2;
  out.dist = B.dist;
  return out;
}

/**
 * How far the waveform sinks so its tallest peak (waveTop, degrees) stays B.waveGap under the bar's foot, never so far
 * that its lowest part (waveLow, the song line) goes under the floor's line at its distance. Pure.
 */
export function waveSinkDeg(barBottom, waveTop, waveLow, floorNear = null, B = SBAR) {
  let sink = Math.max(0, waveTop - (barBottom - B.waveGap));
  if (Number.isFinite(floorNear)) sink = Math.min(sink, Math.max(0, waveLow - (floorNear + B.floorClearDeg)));
  return sink;
}

/** What the bar holds: { fill 0..1, full }. Full while a Rush runs; else the hits toward the next one. Pure. */
export function barLevel(cut, out = { fill: 0, full: false }) {
  const b = cut && cut.buff;
  out.full = !!(b && b.on);
  out.fill = out.full ? 1 : clamp01(((b && b.count) || 0) / RUSH.hits);
  return out;
}

/** A hit's punch a seconds after it: up over punchUpS, back over punchDownS, 0 outside. Pure. */
export function punchAt(a, B = SBAR) {
  if (!(a >= 0) || a >= B.punchUpS + B.punchDownS) return 0;
  if (a < B.punchUpS) { const u = a / B.punchUpS; return u * (2 - u); }
  const u = 1 - (a - B.punchUpS) / B.punchDownS;
  return u * u * (3 - 2 * u);
}

/**
 * The full bar's shake at time t (seconds): out { x, y } in degrees, each within +-amp. Two sines a way, so it never
 * repeats in step. amp 0 (low motion, not full) is no shake. Pure.
 */
export function trembleAt(t, amp, out = { x: 0, y: 0 }, B = SBAR) {
  const a = Number(amp) > 0 ? Number(amp) : 0, h = B.trembleHz, w = 2 * Math.PI * (Number(t) || 0);
  out.x = a * (0.6 * Math.sin(w * h[0]) + 0.4 * Math.sin(w * h[1] + 1.3));
  out.y = a * 0.7 * (0.6 * Math.sin(w * h[2] + 0.7) + 0.4 * Math.sin(w * h[3] + 2.1));
  return out;
}

/**
 * The loss a seconds after it: out { crack (the cracks' strength 0..1), slip (how far the pieces stand apart 0..1), ash
 * (the fill's ash 0..1), on }. The cracks show over crackInS, the pieces slip over slipS, and from healAt both close
 * again by lostS. low: no slipping. Pure.
 */
export function lossAt(a, low = false, out = { crack: 0, slip: 0, ash: 0, on: false }, B = SBAR) {
  out.crack = 0; out.slip = 0; out.ash = 0; out.on = false;
  if (!(a >= 0) || a >= B.lostS) return out;
  out.on = true;
  const heal = clamp01((a - B.healAt) / (B.lostS - B.healAt)), h = 1 - heal * heal * (3 - 2 * heal);
  out.crack = clamp01(a / B.crackInS) * h;
  const s = clamp01(a / B.slipS);
  out.slip = low ? 0 : s * (2 - s) * h;
  out.ash = clamp01(a / B.riseS) * h;
  return out;
}

/**
 * A dropped digit a seconds after the loss: out { y (degrees, down is negative), roll (radians), a (alpha) }. i is
 * the digit's place (each tips its own way). low: it only fades. Pure.
 */
export function fallAt(a, i, low = false, out = { y: 0, roll: 0, a: 0 }, B = SBAR) {
  out.y = 0; out.roll = 0; out.a = 0;
  if (!(a >= 0) || a >= B.fallS) return out;
  out.a = 1 - clamp01((a - B.fallFadeAt) / (B.fallS - B.fallFadeAt));
  if (low) { out.a = 1 - clamp01(a / B.fallS); return out; }
  const lag = 0.05 * i, u = Math.max(0, a - lag);
  out.y = 1.1 * u - 0.5 * B.fallG * u * u;           // a small hop, then the fall
  out.roll = (i % 2 === 0 ? 1 : -1) * (0.5 + 0.35 * i) * u * 2.2;
  return out;
}

/** The digits of a streak (0 shows none), most significant first, into out (an array of maxDigits); returns how many. */
export function digitsOf(n, out, B = SBAR) {
  let v = Math.max(0, Math.min(Math.pow(10, B.maxDigits) - 1, Math.floor(Number(n) || 0)));
  if (v <= 0) return 0;
  let k = 0;
  const tmp = digitsOf.tmp;
  while (v > 0 && k < B.maxDigits) { tmp[k++] = v % 10; v = Math.floor(v / 10); }
  for (let i = 0; i < k; i++) out[i] = tmp[k - 1 - i];
  return k;
}
digitsOf.tmp = [0, 0, 0, 0, 0, 0];

const hexLin = (hex) => { const n = parseInt(String(hex).replace('#', ''), 16); return { r: toLin(((n >> 16) & 255) / 255), g: toLin(((n >> 8) & 255) / 255), b: toLin((n & 255) / 255) }; };
const lin255 = (c) => ({ r: toLin(c[0] / 255), g: toLin(c[1] / 255), b: toLin(c[2] / 255) });
/** The bar's fixed colours, linear: gold (full), a warm rose (what a tone too near a power-up's colour is pulled to). */
export const BAR_GOLD = Object.freeze(capLum(hexLin('#ffd27a'), END_CAP * 1.6));
export const BAR_ROSE = Object.freeze(capLum(hexLin('#ff8fc0'), END_CAP * 1.6));
const PALE_LIN = Object.freeze(capLum(hexLin('#fff0f6'), END_CAP * 1.9));
const INK_LIN = Object.freeze(hexLin('#0e0614'));
const ASH_LIN = Object.freeze(hexLin('#6d6470'));
const CUE_LIN = Object.freeze([Object.freeze(lin255(CUE_RGB.slow)), Object.freeze(lin255(CUE_RGB.laser))]);

/** How unlike two linear colours are, by their shares of red, green and blue (0 the same hue, about 1.4 at most). Pure. */
export function hueGap(a, b) {
  const sa = a.r + a.g + a.b || 1, sb = b.r + b.g + b.b || 1;
  const dr = a.r / sa - b.r / sb, dg = a.g / sa - b.g / sb, db = a.b / sa - b.b / sb;
  return Math.sqrt(dr * dr + dg * dg + db * db);
}
/** The nearest a colour may come to the slow-mo's blue or the Laser's orange (hud/cueColours.js). */
export const CUE_CLEAR = 0.3;

/**
 * The fill's colour for a room tone (linear { r, g, b }) at warmth k (0 an empty bar .. 1 full): the tone, pulled to
 * a warm rose while it is nearer than CUE_CLEAR to the slow-mo's blue or the Laser's orange, warming to gold with k;
 * capped at the room's luminance. Into out. Pure.
 */
export function barColour(tone, k, out = { r: 0, g: 0, b: 0 }) {
  const t = tone && Number.isFinite(tone.r) ? tone : BAR_ROSE;
  let r = t.r, g = t.g, b = t.b;
  for (let i = 0; i < 5; i++) {
    out.r = r; out.g = g; out.b = b;
    if (hueGap(out, CUE_LIN[0]) >= CUE_CLEAR && hueGap(out, CUE_LIN[1]) >= CUE_CLEAR) break;
    r += (BAR_ROSE.r - r) * 0.35; g += (BAR_ROSE.g - g) * 0.35; b += (BAR_ROSE.b - b) * 0.35;
  }
  const w = clamp01(k), e = w * w * (3 - 2 * w);
  out.r = r + (BAR_GOLD.r - r) * e; out.g = g + (BAR_GOLD.g - g) * e; out.b = b + (BAR_GOLD.b - b) * e;
  const c = capLum(out, END_CAP * 1.6);
  out.r = c.r; out.g = c.g; out.b = c.b;
  return out;
}

const f3 = (v) => Number(v).toFixed(3);
const BAR_VERT = /* glsl */`
varying vec2 vUv;
void main() {
  vUv = uv;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;
const BAR_FRAG = /* glsl */`
uniform float uAlpha, uFill, uFull, uTime, uCrack, uSlip, uAsh, uLead;
uniform vec3 uLow, uWarm, uGold, uInk, uPale, uAshC;
varying vec2 vUv;
vec3 C = vec3(0.0);
float A = 0.0;
void over(vec3 c, float k) { k = clamp(k, 0.0, 1.0); C = C * (1.0 - k) + c * k; A = A * (1.0 - k) + k; }
float inside(float d, float soft) { return 1.0 - smoothstep(-soft, soft, d); }
float sdBox(vec2 p, vec2 b, float r) { vec2 q = abs(p) - b + r; return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r; }
float zig(float y) { return abs(fract(y) - 0.5) * 2.0 - 0.5; }
float bell(float x) { return exp(-x * x); }
void main() {
  vec2 p = (vUv - 0.5) * vec2(${f3(SBAR.quadW)}, ${f3(SBAR.quadH)});
  float hw = ${f3(SBAR.wDeg / 2)}, hh = ${f3(SBAR.hDeg / 2)};
  // the loss: three jagged cracks; the pieces between them slip apart (each its own way) and close again
  float crackD = 9.0;
  if (uCrack > 0.003) {
    float piece = 0.0;
    for (int i = 0; i < 3; i++) {
      float cx = i == 0 ? -6.6 : i == 1 ? 0.9 : 7.3;
      float zx = cx + 0.34 * zig(p.y * 1.9 + float(i) * 0.37);
      crackD = min(crackD, abs(p.x - zx));
      piece += step(zx, p.x);
    }
    float dir = mod(piece, 2.0) * 2.0 - 1.0;
    p.y += uSlip * (0.34 * dir + 0.1 * (piece - 1.5));
    p.x -= uSlip * 0.22 * (piece - 1.5);
    p = p + uSlip * 0.03 * dir * vec2(-p.y, p.x - (piece - 1.5) * 6.0);   // a small tilt of each piece
  }
  float d = sdBox(p, vec2(hw, hh), ${f3(SBAR.corner)});
  float outside = 1.0 - inside(d, 0.03);
  // full: a soft gold glow round the bar (steady; it rises with uFull over 0.3 s)
  over(uGold, inside(d - 0.75, 0.6) * outside * 0.42 * uFull);
  over(uInk, inside(d - 0.22, 0.22) * 0.6);                 // the ink halo: the bar reads over the floor and the dome
  over(uInk, inside(d, 0.04) * 0.86);                       // the dark track
  // the fill, from the left, inside the outline
  float ihw = hw - ${f3(SBAR.inset)}, ihh = hh - ${f3(SBAR.inset)};
  float fd = sdBox(p, vec2(ihw, ihh), ${f3(SBAR.corner - SBAR.inset * 0.6)});
  float x01 = (p.x + ihw) / (2.0 * ihw);
  float y01 = clamp((p.y + ihh) / (2.0 * ihh), 0.0, 1.0);
  float body = inside(fd, 0.03);
  float filled = body * (1.0 - smoothstep(uFill - 0.003, uFill + 0.003, x01)) * step(0.002, uFill);
  // the room's tone at the left warming to the fill's own warmth at its head; gold when full
  vec3 col = mix(uLow, uWarm, smoothstep(0.0, max(uFill, 0.08), x01));
  col = mix(col, uGold, uFull);
  // lit from the top left: a pale gloss along the upper third, a darker lip at the foot
  col = mix(col, uPale, 0.34 * smoothstep(0.55, 0.95, y01) * (1.0 - 0.4 * x01));
  col = mix(col, uInk, 0.3 * (1.0 - smoothstep(0.0, 0.3, y01)));
  // full: a slow pale sheen runs along the bar (once every two seconds, soft edged)
  float sh = fract(uTime * 0.5) * 1.5 - 0.25;
  col = mix(col, uPale, 0.3 * uFull * bell((x01 - sh) / 0.07));
  col = mix(col, uAshC, uAsh);
  over(col, filled * 0.97);
  // the fill's bright head while it grows
  over(mix(uWarm, uPale, 0.7), body * bell((x01 - uFill) * ${f3(SBAR.wDeg)} / 0.16) * uLead * step(0.002, uFill) * (1.0 - uFull));
  // twelve cells: a pale tick on the empty track, an ink notch through the fill
  float cx = fract(x01 * ${f3(SBAR.cells)} + 0.5) - 0.5;
  float tick = (1.0 - smoothstep(0.035, 0.075, abs(cx) * ${f3(SBAR.wDeg / SBAR.cells)})) * step(0.04, x01) * step(x01, 0.96);
  over(uPale, tick * body * (1.0 - filled) * 0.34);
  over(uInk, tick * filled * 0.4);
  // the pale outline, always; gold when full
  over(mix(uPale, uGold, 0.6 * uFull), (1.0 - smoothstep(0.03, 0.075, abs(d))) * 0.9);
  // the cracks: a dark jagged line with a pale chipped edge to its upper left
  if (uCrack > 0.003) {
    float inb = inside(d, 0.02);
    over(uPale, (1.0 - smoothstep(0.05, 0.13, crackD)) * inb * uCrack * 0.5);
    over(uInk, (1.0 - smoothstep(0.02, 0.07, crackD)) * inb * uCrack);
  }
  float a = A * uAlpha;
  if (a < 0.003) discard;
  gl_FragColor = vec4(C / max(A, 1e-4), a);
  #include <colorspace_fragment>
}`;

const SLOTS = SBAR.maxDigits * 2 + 1;   // the standing digits, the dropped ones, then the word
const DIG_VERT = /* glsl */`
attribute vec3 aQ;       // a corner (x, y in -0.5..0.5) and the copy (0 the back .. 1 the face)
attribute float aSlot;
uniform vec4 uS[${SLOTS}];   // each digit: x, y (degrees from the number's middle), its size, which digit
uniform vec4 uT[${SLOTS}];   // each digit: alpha, roll (radians)
uniform vec2 uCell;      // a digit's quad, degrees
uniform vec3 uDepth;     // the extrusion: the back copy's shift right and up (degrees), and behind (local metres)
varying vec2 vUv; varying float vCopy; varying float vA; varying float vY;
void main() {
  int i = int(aSlot + 0.5);
  vec4 s = uS[i]; vec4 t = uT[i];
  float wide = step(9.5, s.w);   // the word: two cells wide
  vec2 q = aQ.xy * uCell * s.z * vec2(1.0 + wide, 1.0);
  float c = cos(t.y), sn = sin(t.y);
  q = vec2(c * q.x - sn * q.y, sn * q.x + c * q.y);
  float halo = step(aQ.z, 0.001);   // the first copy: the ink halo, under the face, not stepped
  float back = (1.0 - aQ.z) * (1.0 - halo);
  vec3 p = vec3((s.xy + q + uDepth.xy * back * s.z) * ${MPD.toFixed(7)}, -uDepth.z * back * s.z);
  float col = mod(s.w, ${f3(SBAR.cols)}), row = floor(s.w / ${f3(SBAR.cols)} + 0.001);
  vUv = vec2((col + (aQ.x + 0.5) * (1.0 + wide)) / ${f3(SBAR.cols)}, 1.0 - (row + 0.5 - aQ.y) / ${f3(SBAR.rows)});
  vCopy = aQ.z; vA = t.x; vY = aQ.y + 0.5;
  p.z -= halo * uDepth.z * s.z * 1.05;   // the halo stands just behind the back copy
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`;
const DIG_FRAG = /* glsl */`
uniform sampler2D uMap;
uniform vec3 uFace, uHi, uSide, uInk;
uniform float uAlpha;
varying vec2 vUv; varying float vCopy; varying float vA; varying float vY;
void main() {
  float tex = texture2D(uMap, vUv).a;
  float m = vCopy < 0.001 ? smoothstep(0.06, 0.42, tex) * 0.78 : smoothstep(0.72, 0.9, tex);
  float a = m * vA * uAlpha;
  if (a < 0.004) discard;
  vec3 col;
  if (vCopy < 0.001) {
    col = uInk;   // the halo: the number reads over a bright picture or dome
  } else if (vCopy > 0.99) {
    // the face, lit from the top left: its upper left edges catch the light, its lower right edges fall in shade
    vec2 o = vec2(-2.4, 2.4) / ${f3(SBAR.atlas)};
    float g = texture2D(uMap, vUv + o).a - texture2D(uMap, vUv - o).a;
    col = mix(uFace, uHi, clamp(-g * 1.8, 0.0, 1.0) * 0.9);
    col = mix(col, uSide, clamp(g * 1.8, 0.0, 1.0) * 0.6);
    col = mix(col, uHi, 0.16 * smoothstep(0.45, 0.85, vY));
  } else {
    col = mix(uInk, uSide, 0.25 + 0.75 * vCopy * vCopy);   // the side: dark at the back, the streak's colour toward the face
  }
  gl_FragColor = vec4(col, a);
  #include <colorspace_fragment>
}`;

/** Draw the ten digits into a canvas of SBAR.atlas px, cells of cols by rows, white on nothing (once, at mount). */
export function drawAtlas(canvas, fontOf, B = SBAR) {
  const ctx = canvas.getContext('2d');
  const cw = B.atlas / B.cols, ch = B.atlas / B.rows;
  ctx.clearRect(0, 0, B.atlas, B.atlas);
  ctx.font = fontOf ? fontOf(B.glyphPx, 800) : `800 ${B.glyphPx}px sans-serif`;
  ctx.textAlign = 'center';
  ctx.textBaseline = 'alphabetic';
  ctx.fillStyle = '#ffffff';
  // a soft skirt of alpha round every glyph (the shadow), which the halo copy draws as ink; the glyph itself is where
  // the alpha is full
  ctx.shadowColor = '#ffffff'; ctx.shadowBlur = B.skirtPx; ctx.shadowOffsetX = 0; ctx.shadowOffsetY = 0;
  for (let i = 0; i < 10; i++) {
    const cx = (i % B.cols + 0.5) * cw, cy = (Math.floor(i / B.cols) + 0.5) * ch;
    ctx.fillText(String(i), cx, cy + B.glyphPx * 0.355);   // a digit is about 0.71 of the font's size tall
  }
  // the word, across the last two cells of the last row
  ctx.font = fontOf ? fontOf(B.labelPx, 700) : `700 ${B.labelPx}px sans-serif`;
  ctx.fillText(B.label, (B.cols - 1) * cw, (B.rows - 0.5) * ch + B.labelPx * 0.3, 2 * cw - 10);
  return canvas;
}

/**
 * createStreakBar({ THREE, kit, parent, createCanvas, renderOrder }) -> { group, bar, digits, frame(dt, v), lost(was),
 * stats(), dispose() }. v (read, never kept): { show 0..1, size (the ui option's scale), face (degrees, as
 * heartFaceDeg), cut, t (song time), low 0..1, tone (cut.tone), world (the room's group, for the floor), floorY,
 * dev (null, or { n, full }), slow (the loss's speed, for stills) }.
 */
export function createStreakBar({ THREE, kit, parent, createCanvas, renderOrder = 62 }) {
  const group = new THREE.Group();
  group.name = 'cut-hud-streakbar';
  group.visible = false;
  parent.add(group);

  // ---- the bar: one shader quad
  const U = {
    uAlpha: { value: 0 }, uFill: { value: 0 }, uFull: { value: 0 }, uTime: { value: 0 }, uCrack: { value: 0 }, uSlip: { value: 0 },
    uAsh: { value: 0 }, uLead: { value: 0 },
    uLow: { value: new THREE.Color(BAR_ROSE.r, BAR_ROSE.g, BAR_ROSE.b) }, uWarm: { value: new THREE.Color(BAR_ROSE.r, BAR_ROSE.g, BAR_ROSE.b) },
    uGold: { value: new THREE.Color(BAR_GOLD.r, BAR_GOLD.g, BAR_GOLD.b) }, uInk: { value: new THREE.Color(INK_LIN.r, INK_LIN.g, INK_LIN.b) },
    uPale: { value: new THREE.Color(PALE_LIN.r, PALE_LIN.g, PALE_LIN.b) }, uAshC: { value: new THREE.Color(ASH_LIN.r, ASH_LIN.g, ASH_LIN.b) },
  };
  const barGeo = new THREE.PlaneGeometry(SBAR.quadW * MPD, SBAR.quadH * MPD);
  const barMat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: BAR_VERT, fragmentShader: BAR_FRAG, transparent: true, depthWrite: false, depthTest: true });
  barMat.toneMapped = false;
  const bar = new THREE.Mesh(barGeo, barMat);
  bar.name = 'cut-hud-streakbar-bar';
  bar.renderOrder = renderOrder;
  bar.frustumCulled = false;
  group.add(bar);

  // ---- the digits: every copy of every digit in one mesh, the back copies first (so they blend in order)
  const canvas = drawAtlas(createCanvas(SBAR.atlas, SBAR.atlas), kit && kit.fontOf);
  const map = new THREE.CanvasTexture(canvas);
  map.generateMipmaps = false;
  map.minFilter = THREE.LinearFilter; map.magFilter = THREE.LinearFilter;
  map.needsUpdate = true;
  const NL = SBAR.layers, nq = SLOTS * NL;
  const aQ = new Float32Array(nq * 4 * 3), aSlot = new Float32Array(nq * 4), index = [];
  // the dropped digits draw first (behind a new number), each digit's copies from the back to the face
  let qn = 0;
  for (const s of [6, 3, 4, 5, 0, 1, 2]) {
    for (let l = 0; l < NL; l++) {
      const v = qn * 4;
      for (let c = 0; c < 4; c++) {
        aQ[(v + c) * 3] = c % 2 === 0 ? -0.5 : 0.5; aQ[(v + c) * 3 + 1] = c < 2 ? -0.5 : 0.5; aQ[(v + c) * 3 + 2] = l / (NL - 1);
        aSlot[v + c] = s;
      }
      index.push(v, v + 1, v + 2, v + 2, v + 1, v + 3);
      qn++;
    }
  }
  const digGeo = new THREE.BufferGeometry();
  digGeo.setAttribute('position', new THREE.BufferAttribute(new Float32Array(nq * 4 * 3), 3));
  digGeo.setAttribute('aQ', new THREE.BufferAttribute(aQ, 3));
  digGeo.setAttribute('aSlot', new THREE.BufferAttribute(aSlot, 1));
  digGeo.setIndex(index);
  const cellH = SBAR.digitDeg / SBAR.glyphShare, cellW = cellH * (SBAR.rows / SBAR.cols);
  const uS = [], uT = [];
  for (let i = 0; i < SLOTS; i++) { uS.push(new THREE.Vector4(0, 0, 1, 0)); uT.push(new THREE.Vector4(0, 0, 0, 0)); }
  const D = {
    uMap: { value: map }, uS: { value: uS }, uT: { value: uT }, uCell: { value: new THREE.Vector2(cellW, cellH) },
    uDepth: { value: new THREE.Vector3(SBAR.depthDeg[0], SBAR.depthDeg[1], SBAR.depthM / SBAR.dist) },
    uFace: { value: new THREE.Color(PALE_LIN.r, PALE_LIN.g, PALE_LIN.b) }, uHi: { value: new THREE.Color(1, 1, 1) },
    uSide: { value: new THREE.Color(BAR_ROSE.r, BAR_ROSE.g, BAR_ROSE.b) }, uInk: { value: new THREE.Color(INK_LIN.r, INK_LIN.g, INK_LIN.b) },
    uAlpha: { value: 0 },
  };
  const digMat = new THREE.ShaderMaterial({ uniforms: D, vertexShader: DIG_VERT, fragmentShader: DIG_FRAG, transparent: true, depthWrite: false, depthTest: true, side: THREE.DoubleSide });
  digMat.toneMapped = false;
  const digits = new THREE.Mesh(digGeo, digMat);
  digits.name = 'cut-hud-streakbar-digits';
  digits.renderOrder = renderOrder + 1;
  digits.frustumCulled = false;
  digits.position.z = 0.004;
  group.add(digits);

  const place = {}, lv = { fill: 0, full: false }, tr = { x: 0, y: 0 }, ls = { crack: 0, slip: 0, ash: 0, on: false }, fl = { y: 0, roll: 0, a: 0 };
  const colLow = { r: 0, g: 0, b: 0 }, colWarm = { r: 0, g: 0, b: 0 };
  const now = [0, 0, 0], was = [0, 0, 0];
  const st = {
    alpha: 0, n: 0, shown: 0, k: 0, fill: 0, full: 0, lead: 0, time: 0, clock: 0, punchAge: -1, numA: 0, lostAge: -1, lostWas: 0, lostK: 0,
    tremble: 0, floorFar: null, floorNear: null, losses: 0, punches: 0, tx: 0, ty: 0, warm: 0,
  };
  const M = new THREE.Matrix4();
  const advance = SBAR.digitDeg * SBAR.advance;

  function frame(dt, v) {
    const d = dt > 0 ? dt : 0;
    const size = Math.max(0, Number(v.size) || 0);
    st.alpha = ramp(st.alpha, size > 0 ? Math.max(0, Math.min(1, Number(v.show) || 0)) : 0, d, SBAR.riseS, SBAR.riseS);
    group.visible = st.alpha > 0.003;
    U.uAlpha.value = st.alpha;
    const cut = v.cut || {};
    const dev = v.dev || null;
    const n = dev && dev.n != null ? dev.n : Math.max(0, Math.floor((cut.streak && cut.streak.n) || 0));
    // a hit: the number punches (also while hidden, so the count is right when the bar shows)
    if (n > st.n) { st.punchAge = 0; st.punches++; }
    st.n = n;
    if (!group.visible) { st.lostAge = -1; st.numA = 0; return; }
    const low = (Number(v.low) || 0) > 0.5;
    const ds = d * (Number(v.slow) > 0 && Number(v.slow) < 1 ? Number(v.slow) : 1);   // boarddev=slowready: the loss at an eighth, for stills
    st.clock += d;
    if (st.clock > 3600) st.clock -= 3600;

    // where: under the picture's visible foot, in front of the floor's rim
    if (v.world && v.world.matrixWorld && parent.matrixWorld) {
      M.copy(v.world.matrixWorld).invert().multiply(parent.matrixWorld);
      const fy = Number(v.floorY) || 0;
      st.floorFar = floorCutEl(M.elements, 1, 0, -60, 20, Number(v.r) > 1 ? Number(v.r) : 5, fy, 0);
      st.floorNear = floorCutEl(M.elements, 1, 0, -70, 20, SBAR.dist, fy, 0);
    } else { st.floorFar = null; st.floorNear = null; }
    barPlace(v.face, st.floorFar, st.floorNear, place, SBAR, size);
    placeFacing(group, 0, place.barEl, place.dist);
    group.scale.setScalar(place.dist * size);

    // the level: the hits toward the next Rush, full while a Rush runs
    barLevel(cut, lv);
    if (dev && dev.full) { lv.fill = 1; lv.full = true; } else if (dev && dev.n != null) { lv.fill = clamp01(dev.n / RUSH.hits); lv.full = false; }
    const lost = st.lostAge >= 0;
    const want = lost ? 0 : lv.fill;
    const before = st.fill;
    // a cell a hit over fillS; a longer way (the Rush's start) never slower than riseS in all
    st.fill = want > st.fill ? Math.min(want, st.fill + d * Math.max(1 / (SBAR.fillS * SBAR.cells), (want - st.fill) / SBAR.riseS)) : Math.max(want, st.fill - (lost ? ds : d) / SBAR.drainS);
    st.lead = ramp(st.lead, st.fill > before + 1e-6 ? 1 : 0, d, 0.1, 0.5);
    st.full = ramp(st.full, lv.full && !lost ? 1 : 0, d, SBAR.riseS, SBAR.riseS * 2);
    st.time += d * (low ? 0 : 1);
    if (st.time > 1000) st.time -= 1000;
    // the tremble: the full bar alone, thinning over the Rush's last two bars; none in low motion
    const thin = cut.buff && cut.buff.on && !(dev && dev.full) ? clamp01(((Number(cut.buff.left) || 0) * RUSH.bars) / 2) : 1;
    st.tremble = ramp(st.tremble, lv.full && !lost && !low ? thin : 0, d, SBAR.riseS, SBAR.riseS);
    trembleAt(st.clock, SBAR.trembleDeg * st.tremble, tr);
    st.tx = tr.x; st.ty = tr.y;
    bar.position.set(tr.x * MPD, tr.y * MPD, 0);

    // the loss
    if (lost) { st.lostAge += ds; if (st.lostAge >= SBAR.lostS) st.lostAge = -1; }
    lossAt(st.lostAge, low, ls);
    U.uCrack.value = ls.crack; U.uSlip.value = ls.slip; U.uAsh.value = ls.ash;

    // the colours: the room's tone warming with the fill, gold when full
    st.warm = clamp01(st.fill);
    barColour(v.tone && v.tone.a, 0.15 * st.warm, colLow);
    barColour(v.tone && v.tone.a, 0.25 + 0.75 * st.warm, colWarm);
    U.uLow.value.setRGB(colLow.r, colLow.g, colLow.b);
    U.uWarm.value.setRGB(colWarm.r, colWarm.g, colWarm.b);
    U.uFill.value = st.fill; U.uFull.value = st.full; U.uTime.value = st.time; U.uLead.value = st.lead;

    // the number: standing digits (slots 0..2), punching on a hit; dropped digits (slots 3..5) after a loss
    if (st.punchAge >= 0) { st.punchAge += d; if (st.punchAge >= PUNCH_S) st.punchAge = -1; }
    const pk = low ? 0 : punchAt(st.punchAge);
    const k = digitsOf(n, now);
    st.k = k;
    st.numA = ramp(st.numA, k > 0 ? 1 : 0, d, 0.12, 0.25);
    const sc = 1 + SBAR.punch * pk;
    const y0 = (place.digitEl - place.barEl) / size + SBAR.digitDeg * 0.5 * (sc - 1);   // it swells from its foot
    for (let i = 0; i < SBAR.maxDigits; i++) {
      const on = i < k;
      uS[i].set(on ? (i - (k - 1) / 2) * advance * sc : 0, y0, sc, on ? now[i] : 0);
      uT[i].set(on ? st.numA : 0, 0, 0, 0);
    }
    for (let i = 0; i < SBAR.maxDigits; i++) {
      const j = SBAR.maxDigits + i, on = lost && i < st.lostK;
      if (on) fallAt(st.lostAge, i, low, fl); else { fl.y = 0; fl.roll = 0; fl.a = 0; }
      uS[j].set(on ? (i - (st.lostK - 1) / 2) * advance : 0, (place.digitEl - place.barEl) / size + fl.y, 1, on ? was[i] : 0);
      uT[j].set(on ? fl.a : 0, fl.roll, 0, 0);
    }
    uS[6].set(-SBAR.wDeg / 2 + SBAR.labelX, SBAR.hDeg / 2 + SBAR.labelY, SBAR.labelScale, 10);
    uT[6].set(1, 0, 0, 0);
    D.uAlpha.value = st.alpha;
    // the digits' face warms with the bar: pale, toward gold when full; their sides are the fill's own colour, darker
    const fk = 0.25 * st.warm + 0.45 * st.full;
    D.uFace.value.setRGB(PALE_LIN.r + (BAR_GOLD.r - PALE_LIN.r) * fk, PALE_LIN.g + (BAR_GOLD.g - PALE_LIN.g) * fk, PALE_LIN.b + (BAR_GOLD.b - PALE_LIN.b) * fk);
    D.uHi.value.setRGB(PALE_LIN.r * 1.12, PALE_LIN.g * 1.12, PALE_LIN.b * 1.12);
    D.uSide.value.setRGB(colWarm.r * 0.62, colWarm.g * 0.62, colWarm.b * 0.62);
  }

  /** The streak of `was` was lost ('streak' lost): the bar cracks and runs out, the digits drop away. */
  function lost(wasN) {
    const n = Math.floor(Number(wasN) || 0);
    if (n <= 0) return false;
    st.lostWas = n; st.lostK = digitsOf(n, was); st.lostAge = 0; st.losses++; st.punchAge = -1;
    return true;
  }

  const r2 = (x) => Math.round(x * 100) / 100;
  return {
    group, bar, digits, frame, lost,
    /** Where the bar hangs now (degrees), and the floor's line at its distance, for the waveform's sink. */
    place: () => place,
    floorNear: () => st.floorNear,
    stats: () => ({
      visible: group.visible, draws: group.visible ? 2 : 0, alpha: r2(st.alpha), n: st.n, digits: st.k, fill: r2(st.fill), full: r2(st.full),
      tremble: r2(st.tremble), shake: [Math.round(st.tx * 1000) / 1000, Math.round(st.ty * 1000) / 1000], punch: st.punchAge >= 0 ? r2(st.punchAge) : -1, punches: st.punches,
      lost: st.lostAge >= 0 ? r2(st.lostAge) : -1, lostWas: st.lostWas, losses: st.losses, crack: r2(U.uCrack.value), slip: r2(U.uSlip.value),
      place: { foot: r2(place.foot || 0), top: r2(place.top || 0), digitEl: r2(place.digitEl || 0), barEl: r2(place.barEl || 0), bottom: r2(place.bottom || 0), dist: place.dist || 0,
        lifted: r2(place.lifted || 0), floorFar: st.floorFar == null ? null : r2(st.floorFar), floorNear: st.floorNear == null ? null : r2(st.floorNear), wDeg: SBAR.wDeg, digitDeg: SBAR.digitDeg },
      tris: index.length / 3 + 2, atlas: SBAR.atlas,
    }),
    dispose() { if (group.parent) group.parent.remove(group); barGeo.dispose(); barMat.dispose(); digGeo.dispose(); digMat.dispose(); map.dispose(); },
  };
}
