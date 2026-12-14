/* ============================================================================
 * dome/cut/hud/board.js - the scoreboard over the top band of the video (pass
 * 22, lane SCORE; design C:/wt-vr-kit/deepcut/DESIGN-22-SCORE.md).
 *
 * The owner: "make clear, on the hud and visually, that we are on a streak, or
 * we lost a streak, or we are using a power up ... we should definitely add
 * scorepoints that go up and change effects, kinda like the balatro scoreboard
 * in view on top of the video".
 *
 * One board, centred over the picture as it hangs (haze/bus.js heartFaceDeg),
 * BOARD.inM in front of its face, so every target flying nearer covers it:
 *   row 1   the total, counting up as the gain chip pours into it
 *   row 2   a tile "x3" labelled "depth" and the gain chip "+120" (gold when
 *           the last hit was on the beat). Pass 27 (lane STREAK): the streak
 *           tile and its "x" are gone, the streak is the bar under the
 *           picture's foot (hud/streakBar.js); a lost streak still sinks the
 *           tier for a moment, its words are the bar's
 *   row 3   twelve pips toward the Rush (cut.buff.count), or, while a power-up
 *           runs, its name and its time (newest wins): "stillness" and four
 *           lights going out one a beat, "chain" / "pierce" / "stream" and a
 *           bar draining with cut.buff.left, "laser" and its bar (lane BLADE's
 *           cut.laser, read behind a guard)
 *   sockets at the two ends: the Stillness charge (left) and the laser's
 *           charge (right, only once cut.laser exists)
 * Its look climbs in tiers on the room's LADDER (sync/room.js): x1 outlined
 * tiles and pale digits; x2-3 the depth tile fills; x4-5 the tile runs hot and
 * an ember line shows under the tiles; x6-7 low flames behind the tiles and a
 * gold total; x8 and a Rush taller flames. Never added light: every colour is
 * normal blended and capped at the room's own luminance (sync/tone.js capLum).
 * Every change rises over 0.3 s at least; nothing flashes, shakes or sounds.
 *
 * Pass 23 (lane HUD; the owner: "the scoreboard should not stay on top of the
 * video, rather above it"): the board hangs ABOVE the picture's top edge
 * (boardPlace), its foot BOARD.gapDeg clear of it, for every picture shape; the
 * plate is lighter (it no longer fights the bright video) and the flames are
 * tongues rising over the plate's top edge.
 *
 * Two draws: one shader plate (tiles, pips, bars, sockets, flames) and one kit
 * text panel (its canvas redrawn only when what it says changes, 24 a second
 * at most). Nothing allocates per frame.
 * ==========================================================================*/

import { LADDER, holdLights, ramp } from '../sync/room.js';
import { capLum, END_CAP, toLin } from '../sync/tone.js';
import { STILL_LIN } from '../sync/tone.js';
import { RUSH, LASER } from '../core/contract.js';
import { burstLook, barAt, breathOf } from '../play/readyFx.js';   // third pass: READY's burst and the bar's breath, one clock
import { scoreText, placeFacing } from './ui.js';
import { createBoardFlames } from './boardFlames.js';   // pass 27 (lane CHAIN, mounted at the join): tongues that rise above the plate
import { cueLin } from './cueColours.js';   // pass 24 (lane CUES): blue for the slow-mo, orange for the Laser

export const BOARD = Object.freeze({
  wDeg: 14, hDeg: 6.2,           // the board, degrees
  inM: 0.3,                      // metres in front of the picture's face (behind every target)
  // pass 23 (lane HUD; the owner: "the scoreboard should not stay on top of the video, rather above it"): the board
  // hangs ABOVE the picture's top edge, its lowest drawn part gapDeg clear of it, whatever the picture's shape
  gapDeg: 1.5,                   // between the picture's top edge and the plate's foot
  maxEl: 80,                     // never past this (a screen tilted overhead)
  totalDeg: 2.6,                 // row 1's digits
  tileDeg: 1.6, labelDeg: 1.1, chipDeg: 1.4, rowDeg: 1.1,
  pips: RUSH.hits,               // one pip a hit toward the Rush
  pourDelayS: 0.3,               // the chip pours on the first beat this long after the last hit, or on the bar line
  pourS: 0.4,                    // over this long
  swell: Object.freeze([0.04, 0.04, 0.04, 0.06, 0.08]),   // how much the total swells on a pour, by tier
  depthSwell: 0.12,              // the depth tile on a step up
  riseS: 0.3, fallS: 0.3,        // every swell's rise and fall
  tierUpS: 0.6, tierDownS: 0.8,  // the tiers ease in and out (the ladder's own)
  lostMin: 4,                    // a lost streak this long or longer reads "streak of N"
  lostS: 1.6,                    // for this long
  pipsOutS: 0.6,                 // the pips go out over this long
  // pass 23 (HUD): the flames are tongues rising ABOVE the plate's top edge (the band behind the tiles read as a dim
  // smear); their tallest, by tier
  flameDeg: Object.freeze([0, 0, 0, 3.4, 4.8]),
  tongueDeg: 1.5,                // one tongue's width at its base (0.95 read as a comb of spikes in the first still)
  plateA: 0.72,                  // pass 23: lighter, now that the plate hangs over the dome and not over the bright video
  // pass 23 (HUD, PERF's finding): the words and numbers canvas (742 x 329) is drawn and uploaded at most this often, and
  // only when what it says changed (it was up to 24 a second, about 2 megapixels a second while firing); the count-up
  // steps at this rate and the swells are the meshes' own scale (no upload)
  textHz: 4,
  hushS: 0.3,                    // the board fades out and back over this long while the house is paused (its pill)
  lostLabelDeg: 0.8,             // "streak of" over the lost count, inside the streak tile
  quadW: 21.2, quadLo: 4.1, quadHi: 7.6,   // the plate's quad (degrees under and over its middle): room round the plate
                                 // for the sockets, their opening ring and the tallest tongues; everything outside what
                                 // is drawn is discarded early
});
/** Pass 23 (HUD): the plate's top edge (degrees over the board's middle) and where the tongues rise from. */
export const PLATE_TOP = BOARD.hDeg / 2 - 0.25;
export const TONGUE_BASE = PLATE_TOP - 0.35;
/** The board's lowest drawn part under its middle at size 1 (the plate's foot), degrees. */
export const BOARD_FOOT = BOARD.hDeg / 2;

/** Board-local layout in degrees (x right, y up, origin the board's middle). */
export const BOARD_LAYOUT = Object.freeze({
  totalY: 1.9,
  tileY: -0.6, tileH: 2.5, tileW: 3.4, numY: -0.15, labelY: -1.3, lostLabelY: 0.25, lostNumY: -0.8,
  streakX: -3.6, timesX: -1.35,   // retired in pass 27 (the streak tile and its x sign are gone)
  depthX: -1.9, chipX: 2.3, chipW: 3.0,   // pass 27: the depth tile and the chip, centred
  rowY: -2.5, pipsHalf: 4.4, pipR: 0.2,
  nameX: -5.2, barX0: -1.2, barX1: 5.2, barR: 0.14, lightsX: Object.freeze([0.0, 1.5, 3.0, 4.5]),
  // the charge sockets, the heads-up ready signs (third pass): a ring of sockR at each end, half outside the plate,
  // filling clockwise with the charge; at the ready moment one ring opens to burstR over READY.burstS (play/readyFx.js)
  sockX: 7.4, sockY: -0.6, sockR: 1.0, sockW: 0.11, burstR: 3.0,
  emberY: -1.95,
});

/** The picture's face before the light shell has said (haze/bus.js HEART_DEFAULT at SHRINK, in degrees). */
const FACE_FALLBACK = Object.freeze({ halfAz: 15.3, halfEl: 27, el: 18, lo: -9, hi: 45 });

/**
 * Where the board hangs for a picture face (degrees, as heartFaceDeg) at r metres: { az, el, dist } of its middle.
 * Pass 23 (HUD): ABOVE the picture, el = face.hi + gapDeg + BOARD_FOOT * size (its foot gapDeg clear of the picture's
 * top edge at any ui size), at most maxEl. The picture is neither moved nor resized. Pure.
 */
export function boardPlace(face, r, out = { az: 0, el: 0, dist: 0 }, B = BOARD, size = 1) {
  const f = face && Number.isFinite(face.el) && Number.isFinite(face.hi) ? face : FACE_FALLBACK;
  const R = Number(r) > 1 ? Number(r) : 5;
  const k = Number(size) > 0 ? Number(size) : 1;
  out.az = 0;
  out.el = Math.min(B.maxEl, f.hi + B.gapDeg + (B.hDeg / 2) * k);
  out.dist = R - B.inM;
  return out;
}

/** The board's tier for a multiplier x: 0 (x1), then one a part of the room's LADDER: 1 (x2-3), 2 (x4-5), 3 (x6-7),
 *  4 (x8, or any Rush). Pure. */
export function tierOf(x, rush = false) {
  if (rush) return 4;
  const v = Math.floor(Number(x) || 0);
  if (v >= LADDER.steam[0]) return 4;
  if (v >= LADDER.floor[0]) return 3;
  if (v >= LADDER.seams[0]) return 2;
  if (v >= LADDER.wave[0]) return 1;
  return 0;
}

/** A swell's envelope a seconds after it began: up over riseS, down over fallS, 0 outside. Smooth. Pure. */
export function swellAt(a, riseS = BOARD.riseS, fallS = BOARD.fallS) {
  if (!(a >= 0) || a >= riseS + fallS) return 0;
  const u = a < riseS ? a / riseS : 1 - (a - riseS) / fallS;
  return u * u * (3 - 2 * u);
}

/**
 * createBank() -> the gain chip and the total. Each frame step(dt, score, t) with the score booked now; hits add into
 * the chip, and beat(t, downbeat) pours it into the total on the first beat BOARD.pourDelayS after the last hit, or on
 * a bar line, over BOARD.pourS. hold(true) keeps it in the chip (a Stillness's release), pourNow() pours it (its last
 * mark). total + chip always equals the score, so the total is never above it. A lower score is a new run.
 */
export function createBank(B = BOARD) {
  const st = { banked: 0, pour: 0, chip: 0, age: -1, lastHit: -1e9, held: false, due: false, swellAge: -1, pours: 0 };
  function start() {
    if (st.age >= 0) { st.banked += st.pour; st.pour = 0; st.age = -1; }
    if (st.chip <= 0) return false;
    st.pour = st.chip; st.chip = 0; st.age = 0; st.swellAge = 0; st.pours++;
    return true;
  }
  const bank = {
    step(dt, score, t) {
      const s = Math.max(0, Math.floor(Number(score) || 0));
      const sum = st.banked + st.pour + st.chip;
      if (s < sum) { st.banked = s; st.pour = 0; st.chip = 0; st.age = -1; st.swellAge = -1; st.held = false; st.due = false; }
      else if (s > sum) { st.chip += s - sum; st.lastHit = Number.isFinite(t) ? t : st.lastHit; }
      if (st.due) { st.due = false; st.held = false; start(); }
      const d = dt > 0 ? dt : 0;
      if (st.age >= 0) { st.age += d; if (st.age >= B.pourS) { st.banked += st.pour; st.pour = 0; st.age = -1; } }
      if (st.swellAge >= 0) { st.swellAge += d; if (st.swellAge >= B.riseS + B.fallS) st.swellAge = -1; }
      return bank;
    },
    beat(t, downbeat) {
      if (st.held || st.chip <= 0) return false;
      if (downbeat || t - st.lastHit >= B.pourDelayS - 1e-6) return start();
      return false;
    },
    hold(on) { st.held = !!on; },
    pourNow() { st.due = true; },
    /** The total as shown (counting up through a pour) and the chip as shown; their sum is the score. */
    get total() { if (st.age < 0) return st.banked; const u = Math.min(1, st.age / B.pourS); return st.banked + Math.floor(st.pour * (1 - (1 - u) * (1 - u))); },
    get chip() { return st.banked + st.pour + st.chip - bank.total; },
    get swell() { return st.swellAge < 0 ? 0 : swellAt(st.swellAge, B.riseS, B.fallS); },
    get pouring() { return st.age >= 0; },
    get stats() { return { banked: st.banked, pour: st.pour, chip: st.chip, held: st.held, pours: st.pours }; },
  };
  return bank;
}

/**
 * What row 3 shows: { kind: 'still' | 'rush' | 'laser' | null, name, k (a bar 0..1), lights (true for the four
 * lights) }, the newest of the power-ups running (by its since). The laser is lane BLADE's (cut.laser { on, since,
 * until, left }), read only when it is there. Pure (writes into out).
 */
export function powerRow(cut, t, out = { kind: null, name: '', k: 0, lights: false }) {
  out.kind = null; out.name = ''; out.k = 0; out.lights = false;
  let best = -Infinity;
  const S = cut && cut.still, R = cut && cut.buff, L = cut && cut.laser;
  if (S && S.on && S.since >= best) { best = S.since; out.kind = 'still'; out.name = 'stillness'; out.lights = true; out.k = Math.max(0, Math.min(1, (Number(S.left) || 0) / 4)); }
  if (R && R.on && R.since >= best) { best = R.since; out.kind = 'rush'; out.name = String(R.kind || 'rush'); out.lights = false; out.k = Math.max(0, Math.min(1, Number(R.left) || 0)); }
  if (L && L.on && (Number(L.since) || 0) >= best) {
    best = Number(L.since) || 0; out.kind = 'laser'; out.name = 'laser'; out.lights = false;
    const span = (Number(L.until) || 0) - (Number(L.since) || 0);
    out.k = span > 0 && Number.isFinite(t) ? Math.max(0, Math.min(1, ((Number(L.until) || 0) - t) / span))
      : Math.max(0, Math.min(1, (Number(L.left) || 0) / (LASER.bars * 4)));   // left counts beats (lane BLADE)
  }
  return out;
}

/**
 * Where the two charge sockets hang, so lanes READY and BLADE can place their ready cues on them: { left, right },
 * each { az, el, dist } in degrees and metres (the board's own place plus the socket's offset). Pure.
 */
export function boardSockets(face, r, out = { left: { az: 0, el: 0, dist: 0 }, right: { az: 0, el: 0, dist: 0 } }) {
  const p = boardPlace(face, r);
  const L = BOARD_LAYOUT;
  out.left.az = -L.sockX; out.left.el = p.el + L.sockY; out.left.dist = p.dist;
  out.right.az = L.sockX; out.right.el = p.el + L.sockY; out.right.dist = p.dist;
  return out;
}

/**
 * A socket's ready sign (third pass): ready (the power-up is ready and unused), age (seconds since it became ready, or
 * negative), phase (the song's bar phase, play/readyFx.js barAt), low (motion low). -> out { a (the opening ring's
 * strength), k (how far it has opened, 0 at the socket .. 1 at BOARD_LAYOUT.burstR), done, breath (0..1, once a bar) }.
 * The opening ring is READY's own burst (burstLook, READY.burstS); low motion has no opening ring and no breath. Pure.
 */
export function readySign(ready, age, phase, low, out = { a: 0, k: 1, done: true, breath: 0 }) {
  if (age >= 0) burstLook(age, low, out); else { out.a = 0; out.k = 1; out.done = true; }
  if (low) out.a = 0;
  out.breath = ready && !low ? breathOf(phase, false) : 0;
  return out;
}

const VERT = /* glsl */`
varying vec2 vUv;
void main() {
  vUv = uv;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;

const L = BOARD_LAYOUT;
const f2 = (v) => Number(v).toFixed(3);
const FRAG = /* glsl */`
uniform vec2 uSize, uQuad;
uniform vec3 uKeep;   // pass 23 (HUD): x half width, y under the middle, z over it (the tongues)
uniform float uAlpha, uTier, uDepthSwell, uTime, uFlame, uPipsN, uPow, uPowK, uPowLights, uLost;
uniform vec4 uLights, uSockL, uSockR;
uniform vec2 uSockOn, uBurstA, uReach;
uniform vec3 uTone, uHot, uGold, uInk, uPale, uColL, uColR;
varying vec2 vUv;
vec3 C = vec3(0.0);
float A = 0.0;
void over(vec3 c, float k) { k = clamp(k, 0.0, 1.0); C = C * (1.0 - k) + c * k; A = A * (1.0 - k) + k; }
float inside(float d, float soft) { return 1.0 - smoothstep(-soft, soft, d); }
float sdBox(vec2 p, vec2 b, float r) { vec2 q = abs(p) - b + r; return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r; }
float sdCap(vec2 p, float hl, float r) { p.x = max(abs(p.x) - hl, 0.0); return length(p) - r; }
float hash(float n) { return fract(sin(n) * 43758.5453); }
float noise(float x) { float i = floor(x), f = fract(x); f = f * f * (3.0 - 2.0 * f); return mix(hash(i), hash(i + 1.0), f); }
// a socket, the heads-up ready sign: s = (charge 0..1, ready 0..1 eased, breath 0..1, the opening ring's k 0..1),
// ba the opening ring's strength, glyph 0 (the Stillness: two still bars) or 1 (the Laser: a slash)
void sock(vec2 q, vec4 s, float on, float ba, vec3 col, float glyph) {
  float ready = s.y, breath = s.z;
  float R = ${f2(L.sockR)} * (1.0 + 0.06 * breath * ready);
  float len = length(q);
  // an ink backing, so the ring reads over any picture where it hangs past the plate
  over(uInk, on * inside(len - R - 0.45, 0.25) * 0.72);
  float d = abs(len - R) - ${f2(L.sockW)} * (1.0 + 0.35 * ready);
  float rg = inside(d, 0.035) * on;
  float ang = fract(atan(q.x, q.y) / 6.2831853 + 1.0);   // clockwise from twelve o'clock
  float filled = max(ready, (1.0 - smoothstep(s.x - 0.006, s.x + 0.006, ang)) * step(0.002, s.x));
  over(uPale, rg * 0.26);                                  // the empty track
  over(mix(col, uPale, 0.3 * ready * breath), rg * filled * (0.85 + 0.15 * ready));
  // ready: the full ring glows inside, breathing once a bar, and a glyph at its heart (full never reads as nearly full)
  over(col, on * ready * inside(len - R + 0.1, 0.12) * (0.2 + 0.16 * breath));
  float g = glyph < 0.5
    ? min(sdBox(q - vec2(-0.2, 0.0), vec2(0.085, 0.34), 0.04), sdBox(q - vec2(0.2, 0.0), vec2(0.085, 0.34), 0.04))
    : sdCap(mat2(0.7071, -0.7071, 0.7071, 0.7071) * q, 0.34, 0.085);
  over(mix(uPale, col, 0.25), on * ready * inside(g, 0.03));
  // the ready moment: one ring opens from the socket and fades
  if (ba > 0.003) {
    float rr = ${f2(L.sockR)} + (${f2(L.burstR)} - ${f2(L.sockR)}) * s.w;
    over(mix(col, uPale, 0.3), on * ba * inside(abs(len - rr) - 0.16 * (1.0 - 0.4 * s.w), 0.06) * 0.9);
  }
}
void main() {
  vec2 p = (vUv - 0.5) * uQuad + vec2(0.0, ${f2((BOARD.quadHi - BOARD.quadLo) / 2)});   // pass 23: the quad reaches higher than low
  // outside the plate (and its tongues) and every socket's reach: nothing to draw
  vec2 sl = p - vec2(-${f2(L.sockX)}, ${f2(L.sockY)}), sr = p - vec2(${f2(L.sockX)}, ${f2(L.sockY)});
  if ((abs(p.x) > uKeep.x || p.y < -uKeep.y || p.y > uKeep.z) && (uSockOn.x < 0.003 || length(sl) > uReach.x) && (uSockOn.y < 0.003 || length(sr) > uReach.y)) discard;
  // a dark plate under it all, so the digits read over a bright picture (darkens, never lights; the ink is fixed, so no
  // tier or tone ever lightens it: the tone tints only the tiles, flames and pips drawn over it)
  float plate = sdBox(p, uSize * 0.5 - vec2(0.25), 0.9);
  over(uInk, inside(plate, 0.35) * ${f2(BOARD.plateA)});

  float tileY = ${f2(L.tileY)}, tileH = ${f2(L.tileH)} * 0.5, tileW = ${f2(L.tileW)} * 0.5;
  float hot = smoothstep(1.5, 2.0, uTier);
  vec3 tileC = mix(uTone, uHot, hot);
  // pass 23 (HUD): the flames (tiers 3 and 4) are tongues rising ABOVE the plate's top edge, one a tongueDeg cell, each
  // its own slow height (under 1 Hz) and a sway toward its tip (a quarter hertz); hot at the root, gold, a pale tip.
  // Normal blended over the dome (never added light), the room's tone capped as everything here
  if (uFlame > 0.01 && p.y > ${f2(TONGUE_BASE - 0.2)}) {
    float cellW = ${f2(BOARD.tongueDeg)};
    float ci = floor(p.x / cellW);
    float lx = fract(p.x / cellW) - 0.5;
    float edge = 1.0 - smoothstep(${f2(BOARD.wDeg / 2 - 2.2)}, ${f2(BOARD.wDeg / 2 - 0.6)}, abs(p.x));   // lower toward the plate's ends
    float hN = 0.4 + 0.6 * noise(ci * 1.7 + uTime * 0.8);
    float h = max(0.05, uFlame * hN * (0.35 + 0.65 * edge));
    float u = (p.y - ${f2(TONGUE_BASE)}) / h;
    float sway = 0.14 * u * u * sin(uTime * 1.6 + ci * 2.3);
    // a flame's outline: full at the root (neighbours meet in one band of fire), a belly, a curling point
    float halfW = 0.5 * pow(max(0.0, 1.0 - u), 0.75) * (1.0 + 0.25 * sin(3.1416 * clamp(u, 0.0, 1.0)));
    float d = (abs(lx - sway) - halfW) * cellW;
    float body = inside(d, 0.06) * step(0.0, u) * step(abs(p.x), ${f2(BOARD.wDeg / 2 - 0.4)});
    float core = inside(d + halfW * cellW * 0.5, 0.06) * step(0.0, u);
    vec3 fc = mix(mix(tileC, uHot, 0.6), uGold, smoothstep(0.1, 0.75, u));
    over(fc, body * (0.95 - 0.45 * u));
    over(mix(uGold, uPale, smoothstep(0.15, 0.85, u)), body * core * (0.85 - 0.45 * u));
  }
  // pass 27 (lane STREAK): the streak tile is gone; the streak is the bar under the picture's foot (hud/streakBar.js)
  // the depth tile: outlined at x1, filled from x2, hot from x4; it swells on a step up
  vec2 dq = (p - vec2(${f2(L.depthX)}, tileY)) / (1.0 + ${f2(BOARD.depthSwell)} * uDepthSwell);
  float dd = sdBox(dq, vec2(tileW, tileH), 0.35);
  float fill = smoothstep(0.5, 1.0, uTier);
  over(uInk, inside(dd, 0.05) * 0.3);
  over(tileC, inside(dd, 0.05) * fill * (0.42 + 0.18 * hot));
  over(mix(uPale, tileC, 0.5 + 0.5 * fill), inside(abs(dd) - 0.05, 0.035) * 0.75);
  // the ember line under the tiles (x4 and up)
  float ember = hot * (1.0 - smoothstep(0.0, 0.25, abs(p.y - ${f2(L.emberY)}))) * smoothstep(${f2(L.depthX)} - tileW - 0.2, ${f2(L.depthX)} - tileW + 0.4, p.x) * (1.0 - smoothstep(${f2(L.chipX + L.chipW / 2)} - 0.4, ${f2(L.chipX + L.chipW / 2)} + 0.2, p.x));
  over(mix(uHot, uGold, 0.35), ember * 0.7);
  // row 3: twelve pips toward the Rush, or a power-up's time
  vec2 rq = p - vec2(0.0, ${f2(L.rowY)});
  float pipsOn = 1.0 - uPow;
  if (pipsOn > 0.003) {
    float step = ${f2((2 * L.pipsHalf) / (BOARD.pips - 1))};
    float i = clamp(floor((rq.x + ${f2(L.pipsHalf)}) / step + 0.5), 0.0, ${f2(BOARD.pips - 1)});
    vec2 c = vec2(-${f2(L.pipsHalf)} + i * step, 0.0);
    float pd = length(rq - c) - ${f2(L.pipR)};
    float lit = clamp(uPipsN - i, 0.0, 1.0);
    over(uPale, inside(abs(pd) - 0.03, 0.03) * 0.35 * pipsOn);
    over(mix(uTone, uGold, smoothstep(9.0, 12.0, i)), inside(pd, 0.04) * lit * pipsOn);
  }
  if (uPow > 0.003) {
    if (uPowLights > 0.5) {
      for (int k = 0; k < 4; k++) {
        float lx = k == 0 ? ${f2(L.lightsX[0])} : k == 1 ? ${f2(L.lightsX[1])} : k == 2 ? ${f2(L.lightsX[2])} : ${f2(L.lightsX[3])};
        float lv = k == 0 ? uLights.x : k == 1 ? uLights.y : k == 2 ? uLights.z : uLights.w;
        float ld = length(rq - vec2(lx, 0.0)) - 0.24;
        over(uPale, inside(abs(ld) - 0.03, 0.03) * 0.3 * uPow);
        over(mix(uTone, uPale, 0.4), inside(ld, 0.04) * lv * uPow);
      }
    } else {
      float hl = (${f2(L.barX1)} - ${f2(L.barX0)}) * 0.5, bx = (${f2(L.barX1)} + ${f2(L.barX0)}) * 0.5;
      vec2 bq = rq - vec2(bx, 0.0);
      float bd = sdCap(bq, hl, ${f2(L.barR)});
      float u = (bq.x + hl) / (2.0 * hl);
      over(uPale, inside(bd, 0.03) * 0.22 * uPow);
      over(mix(uTone, uGold, 0.5 * smoothstep(3.5, 4.0, uTier)), inside(bd, 0.03) * (1.0 - smoothstep(uPowK - 0.004, uPowK + 0.004, u)) * uPow);
    }
  }
  // the charge sockets at the two ends: the Stillness (left), the laser (right)
  // a ready power-up's end of the plate gains a bright rim (steady, rising over 0.3 s; in low motion too)
  if (uSockL.y + uSockR.y > 0.003) {
    float rim = inside(abs(plate) - 0.07, 0.05);
    over(mix(uColL, uPale, 0.4), rim * smoothstep(-3.0, -6.6, p.x) * uSockL.y * uSockOn.x * 0.95);
    over(mix(uColR, uPale, 0.4), rim * smoothstep(3.0, 6.6, p.x) * uSockR.y * uSockOn.y * 0.95);
  }
  if (uSockOn.x > 0.003) sock(sl, uSockL, uSockOn.x, uBurstA.x, uColL, 0.0);
  if (uSockOn.y > 0.003) sock(sr, uSockR, uSockOn.y, uBurstA.y, uColR, 1.0);

  float a = A * uAlpha;
  if (a < 0.003) discard;
  gl_FragColor = vec4(C / max(A, 1e-4), a);
  #include <colorspace_fragment>
}`;

const GOLD_HEX = '#ffd27a';
const hexLin = (hex) => { const n = parseInt(String(hex).replace('#', ''), 16); return { r: toLin(((n >> 16) & 255) / 255), g: toLin(((n >> 8) & 255) / 255), b: toLin((n & 255) / 255) }; };
const GOLD_LIN = Object.freeze(capLum(hexLin(GOLD_HEX), END_CAP));
const PALE_LIN = Object.freeze(capLum(hexLin('#ffe8f4'), END_CAP * 1.6));
const INK_LIN = Object.freeze(hexLin('#0e0614'));
const BLUE_LIN = Object.freeze(capLum(cueLin('slow'), END_CAP * 1.6));   // pass 24 (CUES): the slow-mo socket, blue
const ORANGE_LIN = Object.freeze(capLum(cueLin('laser'), END_CAP * 1.6));   // pass 24 (CUES): the Laser socket, orange
const DEG = Math.PI / 180;
const MPD = 2 * Math.tan(DEG / 2);   // metres a degree spans at 1 m (the kit's own measure)
const nowMs = () => (typeof performance !== 'undefined' ? performance.now() : Date.now());
const q = (v, n) => Math.round(v * n) / n;
const TONE_A = Object.freeze({ r: 1, g: 0.41, b: 0.71 }), TONE_B = Object.freeze({ r: 0.62, g: 0.36, b: 1 });   // pass 31: before a tone is set

/**
 * createBoard({ THREE, kit, parent, createCanvas }) -> { group, plate, text, frame(dt, v), beat(t, downbeat),
 * stepUp(), lost(was, x), release(), markpop(last), cancel(), stats(), dispose() }. v (read, never kept): { show 0..1,
 * size (the ui option's scale), score, t, face, r, tone (cut.tone), cut, low 0..1, rate (the room's clock rate),
 * dev { x, lost, rush, s } }.
 */
export function createBoard({ THREE, kit, parent, createCanvas, renderOrder = 61, now = nowMs }) {
  const group = new THREE.Group();
  group.name = 'cut-hud-board';
  parent.add(group);
  const U = {
    uSize: { value: new THREE.Vector2(BOARD.wDeg, BOARD.hDeg) },
    uAlpha: { value: 0 }, uTier: { value: 0 }, uDepthSwell: { value: 0 }, uTime: { value: 0 }, uFlame: { value: 0 },
    uPipsN: { value: 0 }, uPow: { value: 0 }, uPowK: { value: 0 }, uPowLights: { value: 0 }, uLost: { value: 0 },
    uQuad: { value: new THREE.Vector2(BOARD.quadW, BOARD.quadLo + BOARD.quadHi) }, uKeep: { value: new THREE.Vector3(BOARD.wDeg / 2 + 0.3, BOARD.hDeg / 2 + 0.3, BOARD.hDeg / 2 + 0.3) },
    uLights: { value: new THREE.Vector4() }, uSockL: { value: new THREE.Vector4() }, uSockR: { value: new THREE.Vector4() },
    uSockOn: { value: new THREE.Vector2() }, uBurstA: { value: new THREE.Vector2() }, uReach: { value: new THREE.Vector2(L.sockR + 0.75, L.sockR + 0.75) },
    uColL: { value: new THREE.Color(BLUE_LIN.r, BLUE_LIN.g, BLUE_LIN.b) }, uColR: { value: new THREE.Color(ORANGE_LIN.r, ORANGE_LIN.g, ORANGE_LIN.b) },
    uTone: { value: new THREE.Color(1, 0.41, 0.71) }, uHot: { value: new THREE.Color(1, 0.2, 0.5) },
    uGold: { value: new THREE.Color(GOLD_LIN.r, GOLD_LIN.g, GOLD_LIN.b) }, uInk: { value: new THREE.Color(INK_LIN.r, INK_LIN.g, INK_LIN.b) },
    uPale: { value: new THREE.Color(PALE_LIN.r, PALE_LIN.g, PALE_LIN.b) },
  };
  const geo = new THREE.PlaneGeometry(BOARD.quadW * MPD, (BOARD.quadLo + BOARD.quadHi) * MPD);
  geo.translate(0, ((BOARD.quadHi - BOARD.quadLo) / 2) * MPD, 0);   // pass 23 (HUD): the quad reaches up for the tongues
  const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthWrite: false, depthTest: true });
  mat.toneMapped = false;
  const plate = new THREE.Mesh(geo, mat);
  plate.name = 'cut-hud-board-plate';
  plate.renderOrder = renderOrder;
  plate.frustumCulled = false;
  group.add(plate);
  const flameView = { flame: 0, time: 0, alpha: 0 };
  const tongues = createBoardFlames({ THREE, parent: group, renderOrder: renderOrder - 1, read: () => flameView });

  // ---- the words and numbers: one kit panel the board's size, at 1 m (the group is scaled to the distance)
  const TPD = kit.textPx(1);   // canvas pixels a degree
  const PW = Math.round(BOARD.wDeg * TPD), PH = Math.round(BOARD.hDeg * TPD);
  const panel = kit.createPanel({ THREE, createCanvas, width: PW, height: PH, background: null, name: 'cut-hud-board-text', overlay: false, maxHz: BOARD.textHz });   // pass 23: was 24
  panel.mesh.renderOrder = renderOrder + 1;
  panel.mesh.position.z = 0.0015;
  const textScale = kit.scaleForDistance(1);   // pass 23: the total's swell scales the words mesh, never redraws them
  panel.mesh.scale.setScalar(textScale);
  group.add(panel.mesh);
  const X = (deg) => (deg + BOARD.wDeg / 2) * TPD, Y = (deg) => (BOARD.hDeg / 2 - deg) * TPD;
  const W = {
    total: 0, totalGold: false, swell: 0, streak: 0, lostWas: 0, lostA: 0, x: 1, dswell: 0, chip: 0, chipGold: false,
    row: '', rowA: 0, laser: false,
  };
  const shade = 'rgba(10, 4, 16, 0.7)';
  panel.add(kit.paint({ x: 0, y: 0, w: PW, h: PH, key: '', draw: (c) => {
    const px = (deg) => Math.round(deg * TPD);
    // row 1: the total
    kit.drawText(c, scoreText(W.total), X(0), Y(L.totalY), { px: px(BOARD.totalDeg * (1 + W.swell)), weight: 700,
      color: W.totalGold ? GOLD_HEX : '#fff4fa', align: 'center', glow: shade, glowBlur: px(0.25), shadow: null, maxW: px(BOARD.wDeg - 3.2) });
    // row 2: the streak tile (or a lost streak, softly), the x, the depth tile, the gain chip
    // pass 27 (lane STREAK): row 2 is the depth tile and the gain chip; the streak's number stands on the streak bar
    kit.drawText(c, 'x' + W.x, X(L.depthX), Y(L.numY), { px: px(BOARD.tileDeg * (1 + BOARD.depthSwell * W.dswell)), weight: 700, color: '#fff4fa', align: 'center', glow: shade, glowBlur: px(0.15), shadow: null, maxW: px(L.tileW - 0.3) });
    kit.drawText(c, 'depth', X(L.depthX), Y(L.labelY), { px: px(BOARD.labelDeg), weight: 500, color: 'rgba(255, 240, 248, 0.72)', align: 'center', glow: shade, glowBlur: px(0.12), shadow: null, maxW: px(L.tileW - 0.3) });
    if (W.chip > 0) kit.drawText(c, '+' + scoreText(W.chip), X(L.chipX), Y(L.numY), { px: px(BOARD.chipDeg), weight: 700, color: W.chipGold ? GOLD_HEX : '#fff4fa', align: 'center', glow: shade, glowBlur: px(0.15), shadow: null, maxW: px(L.chipW) });
    // row 3: the power-up's name (its time is the plate's)
    if (W.rowA > 0 && W.row) kit.drawText(c, W.row, X(L.nameX), Y(L.rowY), { px: px(BOARD.rowDeg), weight: 600, color: '#fff4fa', align: 'left', glow: shade, glowBlur: px(0.12), shadow: null, alpha: W.rowA, maxW: px(L.barX0 - L.nameX - 0.3) });
  } }));
  const widget = panel.widgets[0];
  widget.hit = () => null;

  const bank = createBank();
  const pow = { kind: null, name: '', k: 0, lights: false };
  const lightsWant = new Float32Array(4), lightsNow = new Float32Array(4);
  const place = { az: 0, el: 0, dist: 0 };
  const st = {
    shown: false, alpha: 0, tier: 0, tierCap: 9, sinkUntil: -1, flame: 0, time: 0, pips: 0, pow: 0, row: '', rowKind: null,
    dswellAge: -1, lostAge: -1, lostWas: 0, lastBeatGold: false, ice: 0, sockL: 0, sockR: 0, key: '', redraws: 0, losts: 0, steps: 0,
    devLostAt: 4, hush: 0,
    wasL: false, wasR: false, readyL: 0, readyR: 0, burstL: -1, burstR: -1, bkL: 1, bkR: 1, baL: 0, baR: 0, breath: 0, readies: 0,
  };
  const bl = { a: 0, k: 1, done: true, breath: 0 }, bar = { bar: 0, phase: 0 };
  // what is drawn: the board's own show times the house pause's hush (the hush runs on real time, frames or not)
  function applyAlpha() {
    const a = st.alpha * (1 - st.hush);
    U.uAlpha.value = a;
    panel.material.opacity = a;
    group.visible = st.shown && a > 0.003;
  }
  /** The house is paused (its pill "paused: ..." sits where the total is): fade out over BOARD.hushS, back on resume.
   *  Called every frame with real time, also while the cut's own frames are held. */
  function hush(dt, on) {
    const was = st.hush;
    st.hush = ramp(st.hush, on ? 1 : 0, dt > 0 ? dt : 0, BOARD.hushS, BOARD.hushS);
    if (st.hush !== was) applyAlpha();
  }
  const tone = new THREE.Color(), hot = new THREE.Color();
  const _tc = { r: 0, g: 0, b: 0 }, _hc = { r: 0, g: 0, b: 0 };   // pass 31: the capped colours, reused
  const K = { total: NaN, chip: NaN, chipGold: null, totalGold: null, swell: NaN, x: NaN, dswell: NaN, row: null, rowA: NaN };   // pass 31: what the canvas said last

  function frame(dt, v) {
    const d = dt > 0 ? dt : 0;
    const size = Math.max(0, Number(v.size) || 0);
    const show = Math.max(0, Math.min(1, Number(v.show) || 0));
    const cut = v.cut || {};
    const dev = v.dev || {};
    const t = Number.isFinite(v.t) ? v.t : 0;
    st.lastT = t;
    bank.step(d, v.score, t);
    st.alpha = show;
    st.shown = size > 0 && show > 0.003;
    applyAlpha();
    if (!st.shown) return;
    const low = Math.max(0, Math.min(1, Number(v.low) || 0));
    const rate = Number(v.rate) > 0 ? Number(v.rate) : 1;
    const rushOn = !!(cut.buff && cut.buff.on) || !!dev.rush;
    const x = dev.x || (cut.mult ? Math.max(1, Math.floor(Number(cut.mult.x) || 1)) : 1);
    // the tier, eased up over 0.6 s a step and down over 0.8 s; a lost streak sinks it one tier for a moment
    let want = tierOf(x, rushOn);
    if (st.sinkUntil > 0) { if (t < st.sinkUntil) want = Math.min(want, st.tierCap); else st.sinkUntil = -1; }
    st.tier = ramp(st.tier, want, d, BOARD.tierUpS, BOARD.tierDownS);
    const ti = Math.round(st.tier);
    // flames (tiers 3 and 4), slower with the room's clock, none in motion low (numbers and colours only)
    const flameWant = (st.tier >= 3 ? BOARD.flameDeg[3] + (BOARD.flameDeg[4] - BOARD.flameDeg[3]) * Math.max(0, Math.min(1, st.tier - 3)) : BOARD.flameDeg[3] * Math.max(0, st.tier - 2)) * (1 - low);
    st.flame = ramp(st.flame, flameWant, d, BOARD.tierUpS * 2, BOARD.tierDownS * 2);
    st.time += d * Math.min(2, rate) * (1 - low);
    if (st.time > 1000) st.time -= 1000;
    // the pips toward the Rush: up one pip over 0.3 s, all out over 0.6 s
    const count = dev.s != null ? Math.min(BOARD.pips, dev.s) : Math.min(BOARD.pips, (cut.buff && cut.buff.count) || 0);
    st.pips = count > st.pips ? Math.min(count, st.pips + d / BOARD.riseS) : Math.max(count, st.pips - (d * BOARD.pips) / BOARD.pipsOutS);
    // row 3: the power-up's name and time, newest wins
    powerRow(cut, t, pow);
    if (!pow.kind && dev.rush) { pow.kind = 'rush'; pow.name = 'chain'; pow.k = 0.5 + 0.5 * Math.cos(t * 0.4); }
    if (pow.kind) { st.row = pow.name; st.rowKind = pow.kind; }
    st.pow = ramp(st.pow, pow.kind ? 1 : 0, d, BOARD.riseS, BOARD.riseS);
    if (st.pow <= 0) { st.row = ''; st.rowKind = null; }
    holdLights(pow.kind === 'still', cut.still ? cut.still.left : 0, lightsWant);
    for (let i = 0; i < 4; i++) lightsNow[i] = ramp(lightsNow[i], lightsWant[i], d, BOARD.riseS, BOARD.riseS);
    // the depth tile's swell, a lost streak's words
    if (st.dswellAge >= 0) { st.dswellAge += d; if (st.dswellAge >= BOARD.riseS + BOARD.fallS) st.dswellAge = -1; }
    if (dev.lost && t >= st.devLostAt) { st.devLostAt = t + 5; lost(14, x); }
    let lostA = 0;
    if (st.lostAge >= 0) {
      st.lostAge += d;
      const a = st.lostAge, f = BOARD.riseS;
      if (a >= BOARD.lostS) st.lostAge = -1; else lostA = Math.max(0, Math.min(1, Math.min(a / f, (BOARD.lostS - a) / f)));
    }
    // the colours: the room's tone (linear, capped), toward the ice tone in a Stillness, hot toward the tone's far end
    const ta = (v.tone && v.tone.a) || TONE_A, tb = (v.tone && v.tone.b) || TONE_B;
    st.ice = ramp(st.ice, pow.kind === 'still' || (cut.still && cut.still.on) ? 1 : 0, d, BOARD.riseS, 0.6);
    const ia = STILL_LIN.a, ib = STILL_LIN.b, k = st.ice;
    tone.setRGB(ta.r + (ia.r - ta.r) * k, ta.g + (ia.g - ta.g) * k, ta.b + (ia.b - ta.b) * k);
    hot.setRGB(tb.r + (ib.r - tb.r) * k, tb.g + (ib.g - tb.g) * k, tb.b + (ib.b - tb.b) * k);
    _tc.r = tone.r; _tc.g = tone.g; _tc.b = tone.b; _hc.r = hot.r; _hc.g = hot.g; _hc.b = hot.b;   // pass 31: no allocation a frame
    const tc = capLum(_tc, END_CAP), hc = capLum(_hc, END_CAP);
    U.uTone.value.setRGB(tc.r, tc.g, tc.b); U.uHot.value.setRGB(hc.r, hc.g, hc.b);
    // the sockets: the Stillness charge (left) and the laser's (right, once lane BLADE's cut.laser is there)
    // third pass: each socket is the heads-up ready sign. Charging: the ring fills clockwise. The ready moment: one ring
    // opens to burstR over READY.burstS (READY's burstLook) and that end of the plate gains a rim. Ready and unused: the
    // full ring breathes once a bar (READY's breathOf on the song's bar) with a glyph at its heart. Low motion: no
    // opening ring and no breath (the steady full ring and rim only).
    const S = cut.still || {}, LZ = cut.laser;
    st.sockL = ramp(st.sockL, 1, d, BOARD.riseS, BOARD.riseS);
    st.sockR = ramp(st.sockR, LZ ? 1 : 0, d, BOARD.riseS, BOARD.riseS);
    const lowM = low > 0.5;
    const rdyL = !!S.ready && !S.on && !S.catching, rdyR = !!(LZ && LZ.ready && !LZ.on);
    if (rdyL && !st.wasL) { st.burstL = 0; st.readies++; }
    if (rdyR && !st.wasR) { st.burstR = 0; st.readies++; }
    st.wasL = rdyL; st.wasR = rdyR;
    st.readyL = ramp(st.readyL, rdyL ? 1 : 0, d, BOARD.riseS, BOARD.riseS);
    st.readyR = ramp(st.readyR, rdyR ? 1 : 0, d, BOARD.riseS, BOARD.riseS);
    const phase = rdyL || rdyR ? barAt(cut.grid, t, bar).phase : 0;
    const bd = d * (dev.slow > 0 && dev.slow < 1 ? dev.slow : 1);   // boarddev=slowready: an eighth of the speed, for stills
    if (st.burstL >= 0) st.burstL += bd;
    if (st.burstR >= 0) st.burstR += bd;
    readySign(rdyL, st.burstL, phase, lowM, bl); st.baL = bl.a; st.bkL = bl.k; if (bl.done) st.burstL = -1;
    const brL = bl.breath;
    readySign(rdyR, st.burstR, phase, lowM, bl); st.baR = bl.a; st.bkR = bl.k; if (bl.done) st.burstR = -1;
    st.breath = Math.max(brL, bl.breath);
    U.uSockL.value.set(S.on || S.catching ? 0 : Number(S.charge) || 0, st.readyL, rdyL ? st.breath : 0, st.bkL);
    U.uSockR.value.set(LZ && !LZ.on ? Number(LZ.charge) || 0 : 0, st.readyR, rdyR ? st.breath : 0, st.bkR);
    U.uBurstA.value.set(st.baL, st.baR);
    U.uReach.value.set(st.baL > 0.003 ? L.burstR + 0.3 : L.sockR + 0.75, st.baR > 0.003 ? L.burstR + 0.3 : L.sockR + 0.75);
    U.uSockOn.value.set(st.sockL, st.sockR);
    // pass 24 (lane CUES): the Laser's socket is orange (fixed), no longer the preset's second colour
    U.uKeep.value.set(BOARD.wDeg / 2 + 0.3, BOARD.hDeg / 2 + 0.3, Math.max(BOARD.hDeg / 2, TONGUE_BASE + st.flame) + 0.3);   // pass 23: the tongues over the plate

    // the words and numbers (a redraw only when what they say changes)
    const dsw = st.dswellAge >= 0 ? swellAt(st.dswellAge) * (1 - low) : 0;
    W.total = bank.total; W.chip = bank.chip; W.chipGold = st.lastBeatGold; W.totalGold = ti >= 3;
    // pass 23 (HUD): the swell is the words mesh's scale now (smooth, no upload); the canvas draws the digits at rest size
    const swellK = bank.swell * BOARD.swell[Math.max(0, Math.min(4, ti))] * (1 - low);
    panel.mesh.scale.setScalar(textScale * (1 + swellK * 0.5));
    W.swell = 0;
    W.streak = dev.s != null ? dev.s : (cut.streak ? cut.streak.n : 0);
    W.lostWas = st.lostWas; W.lostA = q(lostA, 2); W.x = x; W.dswell = 0;   // pass 23: the depth tile's swell is the plate's (uDepthSwell), not a redraw
    W.row = st.row; W.rowA = q(st.pow, 2);   // pass 23: two steps (the 4 a second cap)
    // pass 31 (lane HUD): the redraw key is built only when what the canvas says changed (it was a new string a frame)
    if (W.total !== K.total || W.chip !== K.chip || W.chipGold !== K.chipGold || W.totalGold !== K.totalGold || W.swell !== K.swell
      || W.x !== K.x || W.dswell !== K.dswell || W.row !== K.row || W.rowA !== K.rowA) {
      K.total = W.total; K.chip = W.chip; K.chipGold = W.chipGold; K.totalGold = W.totalGold; K.swell = W.swell; K.x = W.x; K.dswell = W.dswell; K.row = W.row; K.rowA = W.rowA;
      const key = W.total + '|' + W.chip + '|' + W.chipGold + '|' + W.totalGold + '|' + W.swell + '|' + W.x + '|' + W.dswell + '|' + W.row + '|' + W.rowA;   // pass 27: the streak is no longer drawn here (no redraw a hit)
      if (key !== st.key) { st.key = key; widget.set({ key }); }
    }
    if (panel.update(now())) st.redraws++;
    applyAlpha();

    U.uTier.value = st.tier; U.uFlame.value = 0; U.uTime.value = st.time;   // pass 27: the painted flames go ("a dim pink band"), the tongues stand in
    flameView.flame = st.flame; flameView.time = st.time; flameView.alpha = U.uAlpha.value; tongues.frame();
    U.uDepthSwell.value = dsw; U.uPipsN.value = st.pips; U.uPow.value = st.pow; U.uPowK.value = pow.kind ? pow.k : U.uPowK.value;
    U.uPowLights.value = st.rowKind === 'still' ? 1 : 0; U.uLost.value = lostA;
    U.uLights.value.set(lightsNow[0], lightsNow[1], lightsNow[2], lightsNow[3]);
    // where: over the picture as it hangs now
    boardPlace(v.face, v.r, place, BOARD, size);   // pass 23 (HUD): above the picture at any ui size
    placeFacing(group, place.az, place.el, place.dist);
    group.scale.setScalar(place.dist * size);
  }

  /** A step up of the multiplier: the depth tile swells. */
  function stepUp() { st.dswellAge = 0; st.steps++; }
  /** A streak of was was lost: from BOARD.lostMin it reads "streak of was" and the tier sinks one for a moment. */
  function lost(was, x) {
    const n = Math.floor(Number(was) || 0);
    if (n < BOARD.lostMin) return false;
    st.lostWas = n; st.lostAge = 0; st.losts++;
    st.tierCap = Math.max(0, tierOf(x) - 1); st.sinkUntil = (st.lastT || 0) + BOARD.lostS;
    return true;
  }
  return {
    group, plate, text: panel.mesh, panel, frame, stepUp, hush,
    lost(was, x, t) { st.lastT = Number.isFinite(t) ? t : st.lastT; return lost(was, x); },
    beat(t, downbeat) { return bank.beat(t, downbeat); },
    hit(onBeat) { st.lastBeatGold = !!onBeat; },
    release() { bank.hold(true); },
    markpop(last) { if (last) bank.pourNow(); },
    cancel() { bank.hold(false); },
    bank,
    stats() {
      return { visible: group.visible, draws: group.visible ? 2 : 0, hush: Math.round(st.hush * 100) / 100, alpha: Math.round(U.uAlpha.value * 100) / 100,
        dswell: Math.round(U.uDepthSwell.value * 100) / 100, tier: Math.round(st.tier * 100) / 100, flame: Math.round(st.flame * 100) / 100,
        total: bank.total, chip: bank.chip, pips: Math.round(st.pips * 100) / 100, row: st.row, pow: Math.round(st.pow * 100) / 100,
        losts: st.losts, lost: st.lostAge >= 0 ? 'streak of ' + st.lostWas : null, steps: st.steps, redraws: st.redraws, panelDraws: panel.draws, place: { el: +place.el.toFixed(2), dist: +place.dist.toFixed(2) },
        sockets: [Math.round(st.sockL * 100) / 100, Math.round(st.sockR * 100) / 100], bank: bank.stats,
        ready: { left: Math.round(st.readyL * 100) / 100, right: Math.round(st.readyR * 100) / 100, readies: st.readies, breath: Math.round(st.breath * 100) / 100,
          burst: [Math.round(st.baL * 100) / 100, Math.round(st.baR * 100) / 100], open: [Math.round(st.bkL * 100) / 100, Math.round(st.bkR * 100) / 100],
          ringDeg: L.sockR, burstDeg: L.burstR } };
    },
    dispose() { tongues.dispose(); parent.remove(group); geo.dispose(); mat.dispose(); panel.dispose(); },
  };
}
