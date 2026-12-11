/* ============================================================================
 * xrPayload.js - the payload layer in the headset (VR wave 3).
 *
 * In an immersive WebXR session only the WebGL canvas reaches the headset, so
 * the DOM payload layer (game/payloadFx.js: spiral holds, the pinned centre
 * spiral, pink, melt, braindrain, glitch, the gif wash, blackout, flash
 * pictures, subliminal pictures and words, the freeze word, bouncing text, the
 * gif cascade and the video card) is invisible there. This module gives each
 * of them a calm world version, fed by ONE source: the observer seam on the
 * live payload layer (fx.observe / fx.snapshot / onPayloadFx), which carries
 * the very values the DOM elements were given, so both layers show the same
 * effect at the same moment with the same picture.
 *
 * Where each lives:
 *   - full-view washes (pink, melt, braindrain and its glitch, the gif wash,
 *     blackout, the freeze frost) are shells round the eyes on xr.head, drawn
 *     after the scene and under the HUD (engine/xr/fx/washShell.js);
 *   - the spiral hold and the pinned spiral are discs woven live by the game's
 *     own Loom field (engine/xr/fx/spiral.js), centred on the gaze in a gaze
 *     anchor that follows where the head points with a soft lag and no roll
 *     (wave 10, lane Y; ?off=spiralfollow puts them back straight down the
 *     tube in xr.rigLocked), so the spiral is in front of the player wherever
 *     they look and never sticks to the face;
 *   - pictures, words, bouncing text, the cascade and the video card are quads
 *     in xr.rigLocked at 1.8 to 2.3 m, laid out on a patch of view that stands
 *     in for the flat screen the DOM lays them out on (engine/xr/fx/ease.js);
 *   - the Surfacing (the hud root's .cf-surfacing) eases the whole layer out.
 *
 * Comfort: every wash eases in over at least 300 ms and out again, nothing
 * repeats faster than three times a second, the glitch is a slow colour-split
 * drift, the blackout is a fade, and nothing shakes or rushes at the face. The
 * numbers that soften each effect sit in TIMING and LAYOUT below.
 *
 * Budget: shells and discs share one geometry each, pictures come from a pool
 * of 512 px canvas textures, the one video is drawn at most 30 times a second,
 * nothing is allocated in the frame loop, and every texture is freed when its
 * effect has faded and every object when the session ends.
 *
 * Attach: autoInstall() (loaded by payloadFx.js only on the web page with the
 * browser host stand-in) follows the live payload layer at once, so an effect
 * that starts before the session is known when it starts; it mounts on xr
 * 'start', draws on 'frame' and unmounts on 'end'. Inside the desktop app this
 * file is never imported.
 * ==========================================================================*/

import { onPayloadFx, packWord } from './payloadFx.js';
import { motionLevel } from '../shared/motion.js';
import * as F from '../engine/xr/fx/index.js';
import { createGazeAnchor, createPictureGaze, picOffset, PIC_GAZE } from '../engine/xr/fx/spiral.js';
import { textBodyKind, makeTextBody, createTumble, driftDepth, poseBody, measureTextBox, TEXT3D } from '../engine/xr/text/text3d.js';
import { option, optionValue, onOption, familyOff } from '../engine/xr/switches.js';

/** Where each world version sits (degrees, metres) and how big it is. */
export const LAYOUT = Object.freeze({
  washRadiusM: 0.5,                                         // the shells round the eyes
  spiral: { sizeDeg: 104, distanceM: 1.15, spinSec: 14, mask: [0.55, 1.0] },   // wave 9b: the 'fill' placement (was 40 deg at 4 m), see SPIRAL_PLACES
  pinned: { sizeDeg: 24, distanceM: 4.6, spinSec: 34, mask: [0.566, 1.0], opacity: 0.38 },   // smaller and dimmer than the DOM's 0.5
  flash: { distanceM: 2.0, longVmin: 0.38 },                // .sf-pfx-flash max 38vmin
  cascade: { distanceM: 2.3, widthVmin: 0.22 },             // .sf-pfx-cascade 22vmin wide
  sub: { distanceM: 2.0, longVmin: 0.54, wordVmin: 0.09 },  // .sf-pfx-sub 54vmin, .sf-pfx-word 9vmin
  freeze: { distanceM: 2.0, wordVmin: 0.12, lacquerVmin: 0.10 },
  bounce: { distanceM: 2.2, wordVmin: 0.06 },
  video: { distanceM: 1.8, widthVmin: 0.84 },               // .sf-pfx-videocard 84vmin
});

/** Draw order: under the HUD panels (20) and the session's fade and vignette (998 and up). */
export const ORDER = Object.freeze({ spiral: 8, wash: 10, tile: 12, blackout: 13, text: 15, video: 16 });

/** Timings in ms. DOM values are named; where the headset softens one, the comment says so. */
export const TIMING = Object.freeze({
  holdInMs: 450,         // .sf-pfx-layer transition 0.45 s
  holdOutMs: 450,
  blackoutInMs: 400,     // softened: the DOM cuts in over 120 ms
  blackoutOutMs: 1000,   // .sf-pfx-black transition 1 s
  glitchInMs: 400,
  glitchOutMs: 600,
  glitchDriftMs: 5200,   // softened: the DOM shudders at 6 Hz; the split drifts once every 5.2 s
  dripMs: 7200,          // sf-pfx-drip 3.6 s alternate = one full sway in 7.2 s
  pinnedFadeMs: 1200,    // .sf-pfx-pinned transition 1.2 s
  videoInMs: 500,        // softened: the card fades in where the DOM rushes it at the face
  videoOutMs: 700,
  freezeOutMs: 500,      // .sf-pfx-freeze.sf-pfx-out 0.5 s
  bounceOutMs: 400,      // .sf-pfx-bounce.sf-pfx-out 0.4 s
  hueEaseMs: 400,        // softened: a wall hit recolours over 0.4 s instead of at once
  poolIdleMs: 4000,      // picture textures are freed after this long with nothing on screen
  surfSampleMs: 200,     // how often the Surfacing is read off the hud root
});

/**
 * The subliminal word (wave 9b, the owner: "the subliminals should be bigger in VR, i see the words faint and pretty
 * small"). Its em height in view is the DOM's 9vmin (baseDeg, 3.4 degrees at 2 m) times the owner's `words` option,
 * it reaches full white instead of 0.9, and it is drawn on its own wide canvas at a font size fitted to the word, so
 * the longest phrase in the game's lists (a custom word may run to 24 characters) is never cut with an ellipsis; a
 * word that would be wider than maxWidthDeg in view is drawn smaller instead of running off the sides. The life is
 * the comfort-floored blip it always was (at least 300 ms in, 300 held, 300 out).
 */
export const SUB_WORD = Object.freeze({
  sizes: Object.freeze({ big: 1.5, bigger: 2, huge: 2.75 }),   // times today's height
  fallback: 'bigger',
  baseDeg: F.vminToDeg(0.09),   // .sf-pfx-word 9vmin, the height before wave 9b
  maxWidthDeg: 60,              // never wider than about the patch that stands in for the flat screen
  peak: 1,                      // was 0.9
  canvasW: 1024, canvasH: 320, textPx: 160, marginPx: 48,
  glowBlur: 18,                 // CSS px (the kit scales them); sized so the glow stays inside the canvas
  letterSpacing: 0.04,          // .sf-pfx-word letter-spacing
  legiblePx: 53,                // the kit's legibility floor (1.1 degrees at 48 texels a degree)
});

/**
 * Where the spiral hold sits (wave 9b, the owner: "the spiral eff might wanna be bigger and closer to the pov"), the
 * owner's `spiral` option. sizeDeg is the disc edge to edge; its mask keeps it solid to 55 % of that radius and fades
 * it out at the edge. Wave 10 (lane Y, the owner overruled the rig lock): centred on the gaze at this distance and
 * size, following the head with a soft lag (engine/xr/fx/spiral.js createGazeAnchor; ?off=spiralfollow brings back
 * the rig lock straight down the tube), never nearer than MIN_DISC_M, a change eased over placeMs. The pinned spiral
 * keeps its own size and distance (LAYOUT.pinned) and hangs on the same gaze anchor.
 */
export const SPIRAL_PLACES = Object.freeze({
  wide: Object.freeze({ sizeDeg: 72, distanceM: 1.5 }),    // a wide disc an arm's length and a half away
  fill: Object.freeze({ sizeDeg: 104, distanceM: 1.15 }),  // fills most of the view (solid across about 70 degrees)
  wrap: Object.freeze({ sizeDeg: 150, distanceM: 0.95 }),  // runs past the edges of sight
});
export const SPIRAL_FALLBACK_PLACE = 'fill';
export const SPIRAL_PLACE_MS = 600;

/** Register the owner's two options (engine/xr/switches.js) and read them back. */
export function registerGazeOptions() {
  option('words', Object.keys(SUB_WORD.sizes), SUB_WORD.fallback);
  option('spiral', Object.keys(SPIRAL_PLACES), SPIRAL_FALLBACK_PLACE);
}
export function subWordDeg() {
  const k = SUB_WORD.sizes[optionValue('words')] || SUB_WORD.sizes[SUB_WORD.fallback];
  return SUB_WORD.baseDeg * k;
}
export function spiralPlace() {
  return SPIRAL_PLACES[optionValue('spiral')] || SPIRAL_PLACES[SPIRAL_FALLBACK_PLACE];
}
/**
 * The font size a word is drawn at and its em height in view. measure(px) is the word's width in canvas px at that
 * font size (letter spacing is added here). Returns { px, emDeg, widthDeg }.
 */
export function fitSubWord(measure, text, sizeDeg) {
  const P = SUB_WORD.textPx;
  const n = String(text || '').length;
  let w0 = Number(measure(P)) || 0;
  w0 += SUB_WORD.letterSpacing * P * n;
  const room = SUB_WORD.canvasW - 2 * SUB_WORD.marginPx;
  const px = w0 > room ? Math.max(SUB_WORD.legiblePx, Math.floor((P * room) / w0)) : P;
  const wide = (sizeDeg * w0) / P;
  const emDeg = wide > SUB_WORD.maxWidthDeg ? (sizeDeg * SUB_WORD.maxWidthDeg) / wide : sizeDeg;
  return { px, emDeg, widthDeg: (emDeg * w0) / P };
}

/**
 * Bouncing text (wave 10, lane X; the owner's packs run their thoughts to 32 characters, and the bimbo pack's
 * "BAMBI FREEZE" showed as "BAMBI F..." on the old 512 px panel). The phrase is drawn on its own wide canvas at a font
 * size fitted to it, the way fitSubWord fits the subliminal word, and its em height in view stays the DOM's 6vmin
 * (LAYOUT.bounce.wordVmin) whatever size it is drawn at. When one line would put the letters under the kit's
 * legibility floor (legiblePx, 1.1 degrees at 48 texels a degree) the phrase breaks onto two lines at the space that
 * keeps the two halves closest in width. No phrase is ever cut: a phrase too long even for two lines at the floor is
 * drawn smaller instead, and wider than maxWidthDeg in view it is drawn smaller in view too.
 */
export const BOUNCE_WORD = Object.freeze({
  canvasW: 1024, canvasH: 352, textPx: 112, marginPx: 48,
  legiblePx: 53,                // the kit's legibility floor (engine/xr/ui/theme.js textPx('small'))
  lineGap: 1.12,                // line pitch in em for a two-line phrase (the thoughts are upper case: no descenders)
  letterSpacing: 0.05,          // .sf-pfx-bounce letter-spacing, as today
  glowBlur: 22,                 // CSS px at textPx (scaled with the drawn size, so the glow keeps its look)
  maxWidthDeg: 48,              // a line never wider than this in view
});

/**
 * Fit a bouncing phrase: measure(str, px) is the width of str in canvas px at that font size (no letter spacing; it is
 * added here). emDeg is the em height in view. Returns { lines: [one or two strings], px, emDeg, widthDeg }, where px
 * is the font size on the canvas and widthDeg the widest line in view. The lines joined with one space give the phrase
 * back (no letter is ever dropped or replaced by an ellipsis).
 */
export function fitBounce(measure, text, emDeg) {
  const B = BOUNCE_WORD, P = B.textPx;
  const phrase = String(text == null ? '' : text).replace(/\s+/g, ' ').trim();
  const width = (s) => (Number(measure(s, P)) || 0) + B.letterSpacing * P * s.length;
  const room = B.canvasW - 2 * B.marginPx;
  const roomH = B.canvasH - 2 * B.marginPx;
  const fitPx = (w, n) => Math.min(P, Math.floor((P * room) / Math.max(1, w)), Math.floor(roomH / (n * B.lineGap)));
  const w1 = width(phrase);
  let lines = [phrase], widest = w1, px = fitPx(w1, 1);
  if (px < B.legiblePx && phrase.indexOf(' ') > 0) {
    let best = null;
    for (let i = phrase.indexOf(' '); i > 0; i = phrase.indexOf(' ', i + 1)) {
      const a = phrase.slice(0, i), b = phrase.slice(i + 1);
      const w = Math.max(width(a), width(b));
      if (!best || w < best.w) best = { a, b, w };
    }
    const px2 = fitPx(best.w, 2);
    if (px2 > px) { lines = [best.a, best.b]; widest = best.w; px = px2; }
  }
  px = Math.max(1, px);
  const wide = (emDeg * widest) / P;
  const em = wide > B.maxWidthDeg ? (emDeg * B.maxWidthDeg) / wide : emDeg;
  return { lines, px, emDeg: em, widthDeg: (em * widest) / P };
}

/** Peak scale against the DOM's own opacity: the screen blend is approximated by adding light, a touch lower. */
const PEAK = Object.freeze({ spiral: 0.85, pink: 1, braindrain: 1, gifwash: 1, blackout: 1 });
const HOLD_KINDS = ['spiral', 'pink', 'braindrain', 'gifwash', 'blackout'];
const MAX_TILES = 16;
const GAZE_KINDS = new Set(['flash', 'sub']);   // the picture kinds that hang on the pictures' gaze anchor (wave 12)
const MAX_BOUNCE = 2;
const WORD_W = 512, WORD_H = 176, WORD_TEXT_PX = 112;
const DOM_ACCENT = '255, 105, 180';   // styles.css :root --fx-accent-rgb

/**
 * The washes, copied from styles.css (each names its rule). Stops are [css colour, alpha].
 * `palette` (optional, added for the FYP dome's niche presets) recolours the fixed deep pinks and darks of the
 * washes the dome fires, by the role names of dome/core/palette.js: { hot, deep, ink, ground }, each '#rrggbb' and
 * each optional. hot takes the pink's and the melt's deep pink, deep the melt's deepest stop, ink the drain's sheet,
 * ground the gif wash's sheet. Without it (every DtRH caller) nothing changes. The freeze, lacquer and blackout keep
 * their own colours.
 */
export function washLooks(accent = '#ff69b4', palette = null) {
  const role = (name, css) => (palette && typeof palette[name] === 'string' && palette[name] ? palette[name] : css);
  return {
    // .sf-pfx-pink: radial at 50% 45%, accent 0.5 -> deep pink 0.62, mix-blend-mode screen
    pink: { a: [accent, 0.5], b: [role('hot', '#ff1493'), 0.62], centre: [0.5, 0.45], radius: [0.8, 0.8] },
    // .sf-pfx-pink.is-melting: ellipse 120% 90% at 50% 22%, accent 0.42 -> pink 0.68 at 62% -> 0.82
    melt: { a: [accent, 0.42], b: [role('hot', '#ff1493'), 0.68], c: [role('deep', '#d6087a'), 0.82], mid: 0.62, centre: [0.5, 0.22], radius: [0.6, 0.75] },
    // .sf-pfx-drain: #0a0410 under a luminosity-blended picture (the blur behind it is not carried over)
    braindrain: { a: [role('ink', '#0a0410'), 1], b: [role('ink', '#0a0410'), 1], centre: [0.5, 0.5], radius: [1, 1] },
    // .sf-pfx-gifwash: #120610 under the picture, feathered at the edges
    gifwash: { a: [role('ground', '#120610'), 0.6], b: [role('ground', '#120610'), 0], centre: [0.5, 0.42], radius: [0.9, 0.85] },
    // .sf-pfx-black
    blackout: { a: ['#000000', 1], b: ['#000000', 1], centre: [0.5, 0.5], radius: [1, 1] },
    // .sf-pfx-freeze: radial rgba(255,190,225,.5) -> rgba(255,20,147,.35)
    frost: { a: ['#ffbee1', 0.5], b: ['#ff1493', 0.35], centre: [0.5, 0.5], radius: [0.8, 0.8] },
    // .sf-pfx-freeze.is-lacquer: ellipse 92% 78% at 50% 46%, rgba(255,122,196,.56) -> (214,8,122,.5) at 68% -> (96,4,56,.62)
    lacquer: { a: ['#ff7ac4', 0.56], b: ['#d6087a', 0.5], c: ['#600438', 0.62], mid: 0.68, centre: [0.5, 0.46], radius: [0.46, 0.39] },
  };
}

function rgbVarToHex(v) {
  const parts = String(v || '').split(',').map((s) => parseInt(s, 10));
  if (parts.length < 3 || parts.some((n) => !Number.isFinite(n))) return '#ff69b4';
  return '#' + parts.slice(0, 3).map((n) => Math.max(0, Math.min(255, n)).toString(16).padStart(2, '0')).join('');
}
function defaultAccent() {
  try {
    const v = getComputedStyle(document.documentElement).getPropertyValue('--fx-accent-rgb');
    return rgbVarToHex(v && v.trim() ? v : DOM_ACCENT);
  } catch (e) { return rgbVarToHex(DOM_ACCENT); }
}
const defaultNow = () => (typeof performance !== 'undefined' && performance.now ? performance.now() : Date.now());

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('xr payload: no canvas available');
}

/**
 * createXrPayload({ THREE, kit, xr, source?, now?, loadImage?, createCanvas?, createVideo?, fieldFactory?, motion?, accent? })
 * kit = the engine/xr/ui exports. Returns { mount(), unmount(), tick(dt), handle(type, data), setSource(fx), state, mounted }.
 * State is kept from the first event on, mounted or not, so a session that starts mid-effect shows it.
 */
export function createXrPayload({ THREE, kit, xr = null, source = null, now = null, loadImage = F.createImageLoader(),
  createCanvas = defaultCanvas, createVideo = null, fieldFactory = undefined, motion = motionLevel, accent = null,
  whisperWord = packWord, whisperWords = !familyOff('whisperword') } = {}) {
  // wave 10: everything animates on the headset's own frame clock (xr.now(), the XR frame's time while presenting,
  // the wall clock with ?off=xrclock or off a session), so a late frame callback no longer shows as a jump
  if (typeof now !== 'function') now = (xr && typeof xr.now === 'function') ? () => xr.now() : defaultNow;

  // ---------------- state (kept whether or not a session is up) ----------------
  const holds = {};
  for (const k of HOLD_KINDS) holds[k] = { ch: F.createChannel(), deadline: Infinity, outMs: TIMING.holdOutMs, src: null, melt: false, meltT0: 0, meltDur: 1 };
  const glitch = { ch: F.createChannel(), until: 0 };
  const pinned = { ch: F.createChannel(), on: false, src: null };
  let freeze = null;      // { text, lacquer, born, outAt, end }
  let sub = null;         // { word, born, life, inMs, outMs } (a picture blip is a tile)
  const bounces = [];
  for (let i = 0; i < MAX_BOUNCE; i++) bounces.push({ active: false, id: 0, text: '', x: 0, y: 0, vx: 0, vy: 0, born: 0, endAt: 0, hue: 0, hueFrom: 0, hueTo: 0, hueT0: -1e9, panel: null, widget: null, body: null, tumble: null, boxText: null, phase: 0, fit: null, fitText: null });
  let video = null;       // { url, born, endAt, failed }
  const surf = { melt: 0, drain: 0, next: 0 };
  const surfOut = { melt: 0, drain: 0 };
  const ang = { az: 0, el: 0 };
  let mul = 1;            // the Surfacing's ease-out, times every opacity

  // ---------------- world (only while mounted) ----------------
  let mounted = false;
  let gen = 0;            // bumped on mount and unmount: a picture that lands late is dropped
  let offSource = null;
  let W = null;           // { shellGeo, quadGeo, shells, looks, discs, pool, masks, weaver, words, washMaps, video }
  let poolIdleAt = 0;
  const stats = { tilesShown: 0, tilesSkipped: 0, loadsFailed: 0 };
  registerGazeOptions();
  let offOptions = null;   // the option listeners, while mounted
  let subFit = null;       // the live word's fit (font px, em height and width in degrees), for a probe

  // ---------------- helpers ----------------
  const rig = () => (xr && xr.rigLocked) || null;
  const headObj = () => (xr && xr.head) || null;
  const motionNow = () => { try { return motion(); } catch (e) { return 'full'; } };
  /** Whether anything on the pictures' gaze anchor shows (wave 12): a picture tile on it, or the whispered word. */
  function picShowing() {
    if (!W || !W.picGaze) return false;
    if (sub && W.words.sub && W.words.sub.panel.mesh.parent === W.picGaze.group) return true;
    const tiles = W.pool.tiles;
    for (let i = 0; i < tiles.length; i++) {
      const tl = tiles[i];
      if (tl.active && tl.mesh.visible && tl.mesh.parent === W.picGaze.group) return true;
    }
    return false;
  }

  function newTexture(canvas) {
    const tex = new THREE.CanvasTexture(canvas);
    if ('colorSpace' in tex && THREE.SRGBColorSpace) tex.colorSpace = THREE.SRGBColorSpace;
    return tex;
  }
  function maskTexture(inner, outer) {
    const c = createCanvas(64, 64);
    F.drawRoundMask(c, inner, outer);
    return newTexture(c);
  }
  /** A feathered rectangle (white inside, dark at the edges) for picture tiles. */
  function featherTexture() {
    const c = createCanvas(64, 64);
    const ctx = c.getContext('2d');
    ctx.fillStyle = '#ffffff';
    ctx.fillRect(0, 0, 64, 64);
    const edge = 7;
    const strip = (x0, y0, x1, y1, rx, ry, rw, rh) => {
      const g = ctx.createLinearGradient(x0, y0, x1, y1);
      g.addColorStop(0, 'rgba(0, 0, 0, 1)');
      g.addColorStop(1, 'rgba(0, 0, 0, 0)');
      ctx.fillStyle = g;
      ctx.fillRect(rx, ry, rw, rh);
    };
    strip(0, 0, edge, 0, 0, 0, edge, 64);
    strip(64, 0, 64 - edge, 0, 64 - edge, 0, edge, 64);
    strip(0, 0, 0, edge, 0, 0, 64, edge);
    strip(0, 64, 0, 64 - edge, 0, 64 - edge, 64, edge);
    return newTexture(c);
  }

  // ---------------- wash pictures (braindrain, gif wash) ----------------
  function washMap(kind, create) {
    const m = W.washMaps[kind];
    if (m || !create) return m || null;
    const canvas = createCanvas(512, 288);
    const map = { canvas, ctx: canvas.getContext('2d'), texture: newTexture(canvas), gen: 0, ready: false };
    W.washMaps[kind] = map;
    return map;
  }
  function releaseWashMap(kind) {
    const m = W && W.washMaps[kind];
    if (!m) return;
    m.gen++;
    W.shells[kind].setMap(null);
    try { m.texture.dispose(); } catch (e) { /* ignore */ }
    W.washMaps[kind] = null;
  }
  function paintWash(kind, src) {
    if (!mounted || !W) return;
    const url = src && typeof src === 'object' ? (src.href || null) : src;
    if (!url) return;
    const m = washMap(kind, true);
    const my = ++m.gen;
    const g0 = gen;
    loadImage(url, (img) => {
      if (!img) { stats.loadsFailed++; return; }
      if (g0 !== gen || !W || W.washMaps[kind] !== m || my !== m.gen) return;
      try {
        const iw = img.naturalWidth || img.width || 1, ih = img.naturalHeight || img.height || 1;
        const s = Math.max(512 / iw, 288 / ih);
        const sw = 512 / s, sh = 288 / s;
        m.ctx.clearRect(0, 0, 512, 288);
        m.ctx.drawImage(img, (iw - sw) / 2, (ih - sh) / 2, sw, sh, 0, 0, 512, 288);
        m.texture.needsUpdate = true;
        m.ready = true;
        if (kind === 'braindrain') W.shells.braindrain.setMap(m.texture, 0.35, 1, [0.85, 1.2]);
        else W.shells.gifwash.setMap(m.texture, 1, 0, [0.45, 1.0]);
      } catch (e) { stats.loadsFailed++; }
    });
  }

  // ---------------- pictures (flash, cascade, subliminal) ----------------
  function placeTile(setup, img) {
    const tile = W.pool.acquire();
    if (!tile) { stats.tilesSkipped++; return null; }
    const aspect = tile.show(img);
    const t = now();
    tile.kind = setup.kind;
    tile.born = Math.max(t, setup.bornAt || 0);
    tile.life = setup.life; tile.inMs = setup.inMs; tile.outMs = setup.outMs;
    tile.az = setup.az; tile.el0 = setup.el0; tile.el1 = setup.el1; tile.dist = setup.dist; tile.roll = setup.roll || 0;
    tile.s0 = setup.s0; tile.s1 = setup.s1; tile.peak = setup.peak;
    let size = setup.size;
    // wave 12: a flash picture and the whisper's picture hang on the pictures' gaze anchor, drawn in round the centre of
    // the view, never nearer than PIC_GAZE.minDistM nor wider than PIC_GAZE.maxDeg (a gif rain keeps the tube's frame)
    const host = W.picGaze && GAZE_KINDS.has(setup.kind) ? W.picGaze.group : rig();
    if (host && tile.mesh.parent !== host) host.add(tile.mesh);
    if (host && W.picGaze && host === W.picGaze.group) {
      tile.az = picOffset(tile.az); tile.el0 = picOffset(tile.el0); tile.el1 = picOffset(tile.el1);
      tile.dist = Math.max(PIC_GAZE.minDistM, tile.dist);
      size = Math.min(size, F.spanAt(PIC_GAZE.maxDeg, tile.dist));
    }
    // size: the long side (flash, subliminal) or the width (cascade), as the CSS sizes them
    if (setup.byWidth) { tile.w = size; tile.h = size / aspect; }
    else if (aspect >= 1) { tile.w = size; tile.h = size / aspect; }
    else { tile.h = size; tile.w = size * aspect; }
    if (setup.kind === 'cascade') {
      // the CSS top edge starts at -25vh and slides 150vh; the tile's centre sits half its height lower
      const halfVh = (setup.widthVmin / aspect) / 2;
      tile.el0 = F.screenToAngles(0.5, -0.25 + halfVh, ang).el;
      tile.el1 = F.screenToAngles(0.5, 1.25 + halfVh, ang).el;
    }
    tile.material.opacity = 0;
    tile.mesh.visible = false;
    poolIdleAt = 0;
    stats.tilesShown++;
    return tile;
  }
  function loadTile(url, setup) {
    if (!mounted || !url) return;
    const g0 = gen;
    loadImage(url, (img) => {
      if (!img) { stats.loadsFailed++; return; }   // a picture that will not load is skipped quietly
      if (g0 !== gen || !mounted) return;
      placeTile(setup, img);
    });
  }
  function flashSetup(left, top, rot, durMs, bornAt) {
    const life = Math.max(900, Number(durMs) || 0);
    F.screenToAngles(left / 100, top / 100, ang);
    const d = LAYOUT.flash.distanceM;
    return { kind: 'flash', bornAt, life, inMs: F.rise(life * 0.14), outMs: F.rise(life * 0.28), az: ang.az, el0: ang.el, el1: ang.el,
      dist: d, roll: -(Number(rot) || 0), s0: 0.92, s1: 1.02, peak: 1, size: F.spanAt(F.vminToDeg(LAYOUT.flash.longVmin), d) };
  }

  // ---------------- words (kit panels) ----------------
  function wordPanel(name, textOpts) {
    const panel = kit.createPanel({ THREE, width: WORD_W, height: WORD_H, name, background: null, overlay: true,
      renderOrder: ORDER.text, createCanvas });
    const widget = panel.add(kit.text({ x: 0, y: 0, w: WORD_W, h: WORD_H, text: '', size: WORD_TEXT_PX / kit.LEGIBILITY.texelsPerDeg,
      weight: 900, align: 'center', ...textOpts }));
    panel.setOpacity(0);
    if (rig()) rig().add(panel.mesh);
    return { panel, widget };
  }
  /** Scale a word panel so its text is `deg` tall at `d` metres (the panel's text is designed at 1 m). */
  function sizeWord(p, deg, d) {
    const k = (d * deg) / (WORD_TEXT_PX / kit.LEGIBILITY.texelsPerDeg);
    p.panel.mesh.scale.set(k, k, k);
  }
  function ensureWord(slot, name, textOpts) {
    if (!W.words[slot]) W.words[slot] = wordPanel(name, textOpts);
    return W.words[slot];
  }
  function dropWord(slot) {
    const p = W && W.words[slot];
    if (!p) return;
    p.panel.dispose();
    W.words[slot] = null;
  }
  // wave 10 (lane X): the phrase on its own wide canvas, fitted (fitBounce), one or two lines, never cut
  function drawBounce(ctx, w) {
    const k = w.props.key;
    if (!k || !k.lines || !k.lines.length) return;
    const n = k.lines.length, pitch = k.px * BOUNCE_WORD.lineGap;
    for (let i = 0; i < n; i++) {
      kit.drawText(ctx, k.lines[i], w.x + w.w / 2, w.y + w.h / 2 + (i - (n - 1) / 2) * pitch, { px: k.px, weight: 900,
        color: '#ffffff', align: 'center', glow: 'rgba(255, 255, 255, 0.8)', glowBlur: k.glowBlur, letterSpacing: BOUNCE_WORD.letterSpacing,
        maxW: 0 });   // no width cap: fitBounce already made it fit, and a cap is what cut the phrase before
    }
  }
  function bouncePanel(b) {
    if (!b.panel) {
      const panel = kit.createPanel({ THREE, width: BOUNCE_WORD.canvasW, height: BOUNCE_WORD.canvasH, name: 'xr-payload-bounce', background: null,
        overlay: true, renderOrder: ORDER.text, createCanvas });
      b.widget = panel.add(kit.paint({ x: 0, y: 0, w: BOUNCE_WORD.canvasW, h: BOUNCE_WORD.canvasH, key: null, draw: drawBounce }));
      panel.setOpacity(0);
      if (rig()) rig().add(panel.mesh);
      b.panel = panel;
      b.fitText = null;
    }
    if (b.fitText !== b.text) {
      const word = b.text;
      const f = fitBounce((s, px) => measureWord(s, px), word, F.vminToDeg(LAYOUT.bounce.wordVmin));
      b.fit = f; b.fitText = word;
      b.widget.set({ key: { lines: f.lines, px: f.px, glowBlur: Math.round(BOUNCE_WORD.glowBlur * kit.CSS_PX * f.px / BOUNCE_WORD.textPx) } });
      const k = (LAYOUT.bounce.distanceM * f.emDeg) / (f.px / kit.LEGIBILITY.texelsPerDeg);   // the em is f.emDeg tall in view
      b.panel.mesh.scale.set(k, k, k);
    }
    return b.panel;
  }
  function dropBouncePanel(b) {
    dropBounceBody(b);
    if (b.panel) { b.panel.dispose(); b.panel = null; b.widget = null; }
  }
  // wave 9b (lane T): the phrase with a body (engine/xr/text/text3d.js, option `text`, family `text3d`). The body is
  // drawn from the panel's own canvas in the panel's place, so it costs the panel's one draw; 'flat' is today's panel.
  let bodyBroken = false;
  function dropBounceBody(b) {
    if (!b.body) return;
    b.body.dispose(); b.body = null; b.boxText = null;
    if (b.panel) b.panel.setVisible(true);
  }
  /** The body this bounce wears now (made, reshaped or dropped as the option says), or null for today's panel. */
  function bounceBody(b) {
    const kind = textBodyKind();
    if (kind === 'flat' || !rig() || bodyBroken) { dropBounceBody(b); return null; }
    if (!b.body) {
      // a body that cannot be built never takes the phrase away: today's panel stays, for the rest of the session
      try { b.body = makeTextBody(THREE, { map: b.panel.texture, canvasW: BOUNCE_WORD.canvasW, canvasH: BOUNCE_WORD.canvasH, kind, renderOrder: ORDER.text }); }
      catch (e) { bodyBroken = true; return null; }
      rig().add(b.body.mesh);
      b.panel.setVisible(false);   // its canvas still redraws; only the body is drawn
      if (!b.tumble) b.tumble = createTumble();
    } else if (b.body.kind !== kind) b.body.setKind(kind);
    if (b.boxText !== b.text) {
      b.boxText = b.text;
      b.body.setBox(bounceBox(b.panel.ctx, b.fit, bodyBox));
      b.body.setScale(b.panel.mesh.scale.x * b.panel.widthM / b.panel.width);
    }
    return b.body;
  }
  /** The box the fitted lines are drawn in (canvas px, both lines when there are two), measured as drawBounce draws. */
  const bodyBox = { x0: 0, y0: 0, x1: 1, y1: 1, em: 1 };
  const lineBox = { x0: 0, y0: 0, x1: 1, y1: 1, em: 1 };
  function bounceBox(ctx, f, out) {
    const lines = (f && f.lines) || [''];
    const px = (f && f.px) || BOUNCE_WORD.textPx;
    const n = lines.length, pitch = px * BOUNCE_WORD.lineGap;
    const cx = BOUNCE_WORD.canvasW / 2, cy = BOUNCE_WORD.canvasH / 2;
    out.x0 = Infinity; out.y0 = Infinity; out.x1 = -Infinity; out.y1 = -Infinity;
    for (let i = 0; i < n; i++) {
      measureTextBox(ctx, { text: lines[i], px, weight: 900, maxW: 0, letterSpacing: BOUNCE_WORD.letterSpacing,
        cx, cy: cy + (i - (n - 1) / 2) * pitch }, lineBox);
      out.x0 = Math.min(out.x0, lineBox.x0); out.y0 = Math.min(out.y0, lineBox.y0);
      out.x1 = Math.max(out.x1, lineBox.x1); out.y1 = Math.max(out.y1, lineBox.y1);
    }
    out.em = px;
    return out;
  }
  /** Place the body: its own slow depth round the flat sheet's 2.2 m, half turned down the tube, tumbling into its motion. */
  function poseBounceBody(b, body, t, step, still, alpha) {
    const P = TEXT3D.payload;
    const d = driftDepth(t / 1000, b.phase, LAYOUT.bounce.distanceM, P.ampM, P.periodS, still ? 0 : 1);
    F.placeFacing(body.mesh, ang.az, ang.el, d, 0);
    b.tumble.step(step, b.vx / 14, b.vy / 12, still ? 0 : 1, t / 1000, b.phase);   // the DOM's 14 vw/s and 12 vh/s
    poseBody(body.mesh, b.tumble.yaw, b.tumble.pitch);
    body.uniforms.uInk.value.setHSL(b.hue, 0.9, 0.7);    // the letters: today's tint
    body.uniforms.uBody.value.setHSL(b.hue, 0.55, 0.16, THREE.SRGBColorSpace);  // a plaque: the same hue, deep
    body.setOpacity(alpha);
  }

  // ---------------- video ----------------
  function startVideo() {
    if (!mounted || !video || video.failed || W.video) return;
    const vt = F.createVideoTile({ THREE, createVideo, createCanvas, geometry: W.quadGeo, renderOrder: ORDER.video, parent: rig() });
    W.video = vt;
    const d = LAYOUT.video.distanceM;
    F.placeFacing(vt.mesh, 0, 0, d, 0);
    const w = F.spanAt(F.vminToDeg(LAYOUT.video.widthVmin), d);
    vt.mesh.scale.set(w, w * 9 / 16, 1);
    const v = video;
    vt.open(v.url, (aspect) => { if (W && W.video === vt) vt.mesh.scale.set(w, w / Math.max(0.2, aspect), 1); },
      () => { v.failed = true; stats.loadsFailed++; });
  }
  function stopVideo() {
    if (W && W.video) { W.video.dispose(); W.video = null; }
  }

  // ---------------- the seam ----------------
  function handle(type, data) {
    const t = now();
    let d = data || {};
    switch (type) {
      case 'hold': {
        const h = holds[d.kind];
        if (!h) break;
        const target = F.clamp01(Number(d.opacity) || 0) * PEAK[d.kind];
        const inMs = d.kind === 'blackout' ? TIMING.blackoutInMs : F.rise(d.rampMs || TIMING.holdInMs);
        h.outMs = d.kind === 'blackout' ? TIMING.blackoutOutMs : TIMING.holdOutMs;
        if (d.kind === 'pink') {
          // a melt deepens what is there over its whole hold (softened: the DOM's 0.06 floor is a small
          // jump, so the headset ramps from wherever the tint is); a plain pink takes the melt look back off
          h.melt = !!d.melt; h.meltT0 = t; h.meltDur = Math.max(1, Number(d.durMs) || 1);
          if (mounted) W.shells.pink.setGradient(h.melt ? W.looks.melt : W.looks.pink);
        }
        F.channelTo(h.ch, target, t, inMs);
        h.deadline = t + Math.max(0, Number(d.durMs) || 0);
        break;
      }
      case 'holdEnd': {
        const h = holds[d.kind];
        if (!h) break;
        if (h.ch.to !== 0) F.channelTo(h.ch, 0, t, h.outMs);
        h.deadline = Infinity;
        break;
      }
      case 'paint': {
        const h = holds[d.kind];
        if (!h) break;
        h.src = d.src || null;
        if (!mounted) break;
        if (d.kind === 'spiral') W.discs.spiral.setSource(h.src, t);
        else if (d.kind === 'braindrain' || d.kind === 'gifwash') paintWash(d.kind, h.src);
        break;
      }
      case 'glitch': {
        const ms = Math.max(0, Number(d.ms) || 0);
        glitch.until = t + ms;
        F.channelTo(glitch.ch, 1, t, TIMING.glitchInMs);
        // payloadFx keeps the drain alive at least as long as the shudder
        if (holds.braindrain.deadline !== Infinity) holds.braindrain.deadline = Math.max(holds.braindrain.deadline, t + ms);
        break;
      }
      case 'glitchEnd':
        glitch.until = 0;
        if (glitch.ch.to !== 0) F.channelTo(glitch.ch, 0, t, TIMING.glitchOutMs);
        break;
      case 'pinned':
        pinned.on = !!d.on;
        if (d.on) pinned.src = d.src || null;
        F.channelTo(pinned.ch, d.on ? LAYOUT.pinned.opacity : 0, t, TIMING.pinnedFadeMs);
        if (mounted && d.on) W.discs.pinned.setSource(pinned.src, t);
        break;
      case 'flash': {
        // the Descent's flash goes through the engine's clips (bubbles.js); the headset draws its own,
        // the same count from the same DOM-safe door, staggered the way the fallback burst staggers them
        if (!d.burst || !mounted || !source || typeof source.pickImage !== 'function') break;
        const n = Math.max(1, Math.min(6, Number(d.amount) || 1));
        for (let i = 0; i < n; i++) {
          const left = 14 + Math.random() * 72, top = 16 + Math.random() * 64, rot = Math.random() * 16 - 8;
          const setup = flashSetup(left, top, rot, d.durMs, t + i * (Number(d.durMs) || 900) * 0.32);
          const g0 = gen;
          Promise.resolve().then(() => source && source.pickImage()).then((url) => { if (g0 === gen) loadTile(url, setup); }, () => {});
        }
        break;
      }
      case 'flashImage':
        loadTile(d.url, flashSetup(d.left, d.top, d.rot, d.durMs, t));
        break;
      case 'subliminal': {
        const c = F.comfortLife(d.durMs, 300);   // softened: a 320-560 ms blip is held to at least 900 ms
        // wave 12 (an admin: "Sometimes the whisper bubbles showed flash images instead of subliminal whispers"):
        // the flat page's whisper blip is a picture half the time (payloadFx.subliminal), a 320-560 ms flicker
        // there; held to the comfort floor at 54vmin in the headset it reads as a flash. Here it whispers a word
        // from the same pool instead (?off=whisperword brings the picture back).
        if (d.url && !d.word && whisperWords) {
          let w = null;
          try { w = whisperWord(); } catch (e) { w = null; }
          if (w) d = { ...d, url: null, word: String(w) };
        }
        if (d.url) {
          loadTile(d.url, { kind: 'sub', life: c.life, inMs: c.inMs, outMs: c.outMs, az: 0, el0: 0, el1: 0, dist: LAYOUT.sub.distanceM,
            s0: 0.96, s1: 1, peak: 0.85, size: F.spanAt(F.vminToDeg(LAYOUT.sub.longVmin), LAYOUT.sub.distanceM) });
        } else if (d.word) {
          sub = { word: String(d.word), born: t, life: c.life, inMs: c.inMs, outMs: c.outMs };
          if (mounted) primeSub();
        }
        break;
      }
      case 'freeze':
        freeze = { text: String(d.text || 'FREEZE'), lacquer: !!d.lacquer, born: t, outAt: t + (Number(d.outAtMs) || 1200),
          end: t + Math.max((Number(d.outAtMs) || 1200) + TIMING.freezeOutMs, Number(d.endMs) || 1700) };
        if (mounted) primeFreeze();
        break;
      case 'bounce': {
        let b = null;
        for (let i = 0; i < bounces.length; i++) if (!bounces[i].active) { b = bounces[i]; break; }
        if (!b) { b = bounces[0]; for (let i = 1; i < bounces.length; i++) if (bounces[i].born < b.born) b = bounces[i]; }
        b.active = true; b.id = d.id | 0; b.text = String(d.text || '');
        b.x = Number(d.x) || 0; b.y = Number(d.y) || 0; b.vx = Number(d.vx) || 0; b.vy = Number(d.vy) || 0;
        b.born = t; b.endAt = t + Math.max(500, Number(d.durMs) || 8000);
        b.hue = b.hueFrom = b.hueTo = Math.random(); b.hueT0 = -1e9;
        b.phase = Math.random(); if (b.tumble) b.tumble.reset();
        if (mounted) bouncePanel(b);
        break;
      }
      case 'bounceEnd':
        for (let i = 0; i < bounces.length; i++) {
          const b = bounces[i];
          if (b.active && b.id === (d.id | 0)) b.endAt = Math.min(b.endAt, t + TIMING.bounceOutMs);
        }
        break;
      case 'cascade':
      case 'cascadeEnd':
        break;   // the rain is its pictures: each one arrives as a cascadeImage, and the falling ones finish
      case 'cascadeImage': {
        const fall = Math.max(0.5, Number(d.fallS) || 3) * 1000;
        const widthVmin = LAYOUT.cascade.widthVmin;
        // the CSS left edge plus half the 22vmin width (vmin is vh on a landscape screen: 9/16 of a vw)
        F.screenToAngles((Number(d.left) || 0) / 100 + (widthVmin * 9 / 16) / 2, 0.5, ang);
        loadTile(d.url, { kind: 'cascade', life: fall, inMs: F.rise(fall * 0.12), outMs: F.rise(fall * 0.10), az: ang.az, el0: 0, el1: 0,
          dist: LAYOUT.cascade.distanceM, s0: 0.45, s1: 1, peak: 0.9, byWidth: true, widthVmin,
          size: F.spanAt(F.vminToDeg(widthVmin), LAYOUT.cascade.distanceM) });
        break;
      }
      case 'video':
        if (video && W && W.video) stopVideo();
        video = { url: d.url, born: t, endAt: t + Math.max(1000, Number(d.holdMs) || 15000), failed: false };
        if (mounted) startVideo();
        break;
      case 'videoEnd':
        if (video) video.endAt = Math.min(video.endAt, t);
        break;
      default: break;
    }
  }

  // ---------------- mount / unmount ----------------
  /** The subliminal word's own panel (wave 9b): a wide canvas so no phrase is cut, full white, a pink glow inside it. */
  function subPanel() {
    const panel = kit.createPanel({ THREE, width: SUB_WORD.canvasW, height: SUB_WORD.canvasH, name: 'xr-payload-word', background: null,
      overlay: true, renderOrder: ORDER.text, createCanvas });
    const widget = panel.add(kit.text({ x: 0, y: 0, w: SUB_WORD.canvasW, h: SUB_WORD.canvasH, text: '',
      size: SUB_WORD.textPx / kit.LEGIBILITY.texelsPerDeg, weight: 900, align: 'center', color: '#ffffff',
      glow: 'rgba(255, 20, 147, 1)', glowBlur: SUB_WORD.glowBlur, letterSpacing: SUB_WORD.letterSpacing }));
    panel.setOpacity(0);
    if (rig()) rig().add(panel.mesh);
    return { panel, widget };
  }
  function measureWord(text, px) {
    const m = W && W.measure;
    if (!m) return String(text || '').length * px * 0.62;
    m.font = kit.fontOf(px, 900);
    if ('letterSpacing' in m) m.letterSpacing = '0px';
    return m.measureText(String(text || '')).width;
  }
  function primeSub() {
    if (!W.words.sub) W.words.sub = subPanel();
    const p = W.words.sub;
    const word = sub.word;
    const f = fitSubWord((px) => measureWord(word, px), word, subWordDeg());
    const d = LAYOUT.sub.distanceM;
    p.widget.set({ text: word, size: f.px / kit.LEGIBILITY.texelsPerDeg });
    const k = (d * f.emDeg) / (f.px / kit.LEGIBILITY.texelsPerDeg);
    p.panel.mesh.scale.set(k, k, k);
    // wave 12: the whispered word hangs on the pictures' gaze anchor, centred where the player looks
    if (W.picGaze && p.panel.mesh.parent !== W.picGaze.group) W.picGaze.group.add(p.panel.mesh);
    F.placeFacing(p.panel.mesh, 0, 0, d, 0);
    subFit = f;
  }
  /** The spiral hold to the owner's placement: eased while it shows, set at once while it does not. */
  function placeSpiral() {
    if (!W) return;
    const pl = spiralPlace();
    W.discs.spiral.setPlacement(pl.sizeDeg, pl.distanceM, now(), SPIRAL_PLACE_MS);
  }
  function primeFreeze() {
    const lac = freeze.lacquer;
    const p = ensureWord('freeze', 'xr-payload-freeze', { color: '#ffffff', glow: 'rgba(255, 20, 147, 1)', glowBlur: 40, letterSpacing: 0.06 });
    p.widget.set({ text: freeze.text, color: lac ? '#fff2fa' : '#ffffff', letterSpacing: lac ? 0.1 : 0.06 });
    sizeWord(p, F.vminToDeg(lac ? LAYOUT.freeze.lacquerVmin : LAYOUT.freeze.wordVmin), LAYOUT.freeze.distanceM);
    F.placeFacing(p.panel.mesh, 0, 0, LAYOUT.freeze.distanceM, 0);
    W.shells.frost.setGradient(lac ? W.looks.lacquer : W.looks.frost);
  }

  function mount() {
    if (mounted) return;
    gen++;
    const looks = washLooks(accent || defaultAccent());
    const shellGeo = new THREE.SphereGeometry(LAYOUT.washRadiusM, 32, 16);
    const quadGeo = new THREE.PlaneGeometry(1, 1);
    const shell = (name, additive, order) => F.createWashShell({ THREE, name, geometry: shellGeo, additive, renderOrder: order });
    const shells = {
      pink: shell('xr-wash-pink', true, ORDER.wash),
      braindrain: shell('xr-wash-drain', false, ORDER.wash),
      gifwash: shell('xr-wash-gif', false, ORDER.wash),
      frost: shell('xr-wash-frost', false, ORDER.wash),
      blackout: shell('xr-wash-black', false, ORDER.blackout),
    };
    shells.pink.setGradient(looks.pink);
    shells.braindrain.setGradient(looks.braindrain);
    shells.gifwash.setGradient(looks.gifwash);
    shells.frost.setGradient(looks.frost);
    shells.blackout.setGradient(looks.blackout);
    const head = headObj();
    for (const k of Object.keys(shells)) if (head) head.add(shells[k].mesh);
    const masks = {
      spiral: maskTexture(LAYOUT.spiral.mask[0], LAYOUT.spiral.mask[1]),
      pinned: maskTexture(LAYOUT.pinned.mask[0], LAYOUT.pinned.mask[1]),
      tile: featherTexture(),
    };
    const weaver = F.createWeaver(fieldFactory ? { createCanvas, fieldFactory } : { createCanvas });
    const disc = (cfg, mask, name, order) => F.createSpiralDisc({ THREE, sizeDeg: cfg.sizeDeg, distanceM: cfg.distanceM, spinSec: cfg.spinSec,
      alphaMap: mask, geometry: quadGeo, renderOrder: order, name, createCanvas, weaver, motion: motionNow });
    const discs = {
      pinned: disc(LAYOUT.pinned, masks.pinned, 'xr-spiral-pinned', ORDER.spiral - 1),
      spiral: disc({ ...LAYOUT.spiral, ...spiralPlace() }, masks.spiral, 'xr-spiral-hold', ORDER.spiral),
    };
    // wave 10 (lane Y): both discs hang on the gaze anchor, which follows where the head points (?off=spiralfollow: the rig lock)
    const gaze = familyOff('spiralfollow') ? null : createGazeAnchor({ THREE });
    if (gaze) { gaze.group.add(discs.pinned.mesh); gaze.group.add(discs.spiral.mesh); if (rig()) rig().add(gaze.group); }
    else if (rig()) { rig().add(discs.pinned.mesh); rig().add(discs.spiral.mesh); }
    // wave 10: each slot its own draw order and a small step nearer, so overlapping flashes never swap (?off=flashfix)
    const pool = F.createTilePool({ THREE, max: MAX_TILES, geometry: quadGeo, alphaMap: masks.tile, createCanvas, renderOrder: ORDER.tile, parent: rig(),
      layer: 0, stepped: !familyOff('flashfix') });
    let measure = null;
    try { measure = createCanvas(8, 8).getContext('2d'); } catch (e) { measure = null; }
    // wave 12: the pictures' own gaze anchor (flash pictures, the whisper's picture and word; ?off=picfollow: the rig lock)
    const picGaze = familyOff('picfollow') ? null : createPictureGaze({ THREE });
    if (picGaze && rig()) rig().add(picGaze.group);
    W = { shellGeo, quadGeo, shells, looks, masks, weaver, discs, gaze, picGaze, pool, words: { sub: null, freeze: null }, washMaps: { braindrain: null, gifwash: null }, video: null, measure };
    const offWords = onOption('words', () => { if (W && W.words.sub && sub) primeSub(); });
    const offSpiral = onOption('spiral', () => placeSpiral());
    offOptions = () => { offWords(); offSpiral(); };
    mounted = true;
    poolIdleAt = 0;
    surf.next = 0;

    // an effect already running comes in as it stands
    const t = now();
    if (holds.pink.melt) shells.pink.setGradient(looks.melt);
    const live = (k) => holds[k].src && (holds[k].ch.to > 0 || F.channelAt(holds[k].ch, t) > 0);
    if (live('spiral')) discs.spiral.setSource(holds.spiral.src, t);
    if (live('braindrain')) paintWash('braindrain', holds.braindrain.src);
    if (live('gifwash')) paintWash('gifwash', holds.gifwash.src);
    if (pinned.on && pinned.src) discs.pinned.setSource(pinned.src, t);
    if (freeze && t < freeze.end) primeFreeze();
    if (sub && t < sub.born + sub.life) primeSub();
    for (let i = 0; i < bounces.length; i++) if (bounces[i].active) bouncePanel(bounces[i]);
    if (video && t < video.endAt) startVideo();
    tick(0);
  }

  function unmount() {
    if (!mounted) return;
    mounted = false;
    gen++;
    if (offOptions) { offOptions(); offOptions = null; }
    stopVideo();
    for (const k of Object.keys(W.washMaps)) releaseWashMap(k);
    for (const k of Object.keys(W.shells)) W.shells[k].dispose();
    W.discs.spiral.dispose();
    W.discs.pinned.dispose();
    if (W.gaze && W.gaze.group.parent) W.gaze.group.parent.remove(W.gaze.group);
    if (W.picGaze && W.picGaze.group.parent) W.picGaze.group.parent.remove(W.picGaze.group);
    W.weaver.dispose();
    W.pool.dispose();
    dropWord('sub');
    dropWord('freeze');
    for (let i = 0; i < bounces.length; i++) dropBouncePanel(bounces[i]);
    for (const k of Object.keys(W.masks)) { try { W.masks[k].dispose(); } catch (e) { /* ignore */ } }
    try { W.shellGeo.dispose(); } catch (e) { /* ignore */ }
    try { W.quadGeo.dispose(); } catch (e) { /* ignore */ }
    W = null;
  }

  /** The live payload layer went away (null) or a new one came: drop or catch up. */
  function reset() {
    const t = now();
    for (const k of HOLD_KINDS) { const h = holds[k]; F.channelSet(h.ch, 0); h.deadline = Infinity; h.src = null; h.melt = false; }
    F.channelSet(glitch.ch, 0); glitch.until = 0;
    F.channelSet(pinned.ch, 0); pinned.on = false; pinned.src = null;
    freeze = null; sub = null;
    for (let i = 0; i < bounces.length; i++) { bounces[i].active = false; if (mounted) dropBouncePanel(bounces[i]); }
    if (video) { video.endAt = Math.min(video.endAt, t); }
    if (mounted) {
      stopVideo(); video = null;
      W.discs.spiral.release(); W.discs.pinned.release();
      for (const k of Object.keys(W.washMaps)) releaseWashMap(k);
      for (let i = 0; i < W.pool.tiles.length; i++) W.pool.release(W.pool.tiles[i]);
      dropWord('sub'); dropWord('freeze');
    } else video = null;
  }
  function prime(src) {
    if (!src || typeof src.snapshot !== 'function') return;
    let s = null;
    try { s = src.snapshot(); } catch (e) { s = null; }
    if (!s) return;
    const t = now();
    for (const k of Object.keys(s.holds || {})) {
      const h = holds[k], x = s.holds[k];
      if (!h || !x) continue;
      F.channelTo(h.ch, F.clamp01(Number(x.opacity) || 0) * PEAK[k], t, TIMING.holdInMs);
      h.deadline = t + Math.max(0, Number(x.remainingMs) || 0);
      h.src = x.src || null;
    }
    if (s.pinned) handle('pinned', { on: true, src: s.pinned.src });
    if (s.video && s.video.remainingMs > 1000) handle('video', { url: s.video.url, holdMs: s.video.remainingMs });
  }
  function setSource(src) {
    if (offSource) { try { offSource(); } catch (e) { /* ignore */ } offSource = null; }
    const next = src || null;
    if (next !== source) {
      source = next;
      reset();
      prime(source);
    }
    if (source && typeof source.observe === 'function') offSource = source.observe(handle);
  }

  // ---------------- the frame ----------------
  function setHoldOpacity(kind, v) {
    if (kind === 'spiral') W.discs.spiral.setOpacity(v);
    else W.shells[kind].setOpacity(v);
  }

  /** One session frame (dt in seconds). Moves every effect on; allocates nothing. */
  function tick(dt) {
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    const t = now();
    // the holds' own deadlines (the page's timers may lag inside a headset)
    for (let i = 0; i < HOLD_KINDS.length; i++) {
      const h = holds[HOLD_KINDS[i]];
      if (t >= h.deadline) { F.channelTo(h.ch, 0, t, h.outMs); h.deadline = Infinity; }
    }
    if (glitch.until && t >= glitch.until) { glitch.until = 0; F.channelTo(glitch.ch, 0, t, TIMING.glitchOutMs); }
    if (freeze && t >= freeze.end) freeze = null;
    if (sub && t >= sub.born + sub.life) sub = null;
    for (let i = 0; i < bounces.length; i++) if (bounces[i].active && t >= bounces[i].endAt) bounces[i].active = false;
    if (video && t >= video.endAt + TIMING.videoOutMs) video = null;
    if (!mounted) return;

    // the Surfacing: the whole layer eases out under the white (its blur is not carried over)
    if (t >= surf.next) {
      surf.next = t + TIMING.surfSampleMs;
      const s = source && typeof source.surfacing === 'function' ? source.surfacing(surfOut) : null;
      surf.melt = s ? s.melt : 0;
      surf.drain = s ? s.drain : 0;
    }
    mul = 1 - 0.85 * F.clamp01(surf.drain);
    const still = motionNow() === 'off';

    // the spirals' gaze anchor (wave 10, lane Y): on the gaze at once while neither disc shows, so a spiral that starts
    // comes in centred where the player looks, then eased after the head with no roll
    // (eased on the frame clock's own step, so a frame the simulation clamps at 50 ms still eases in real time)
    if (W.gaze) {
      const gdt = W.gazeT ? Math.max(0, Math.min(0.1, (t - W.gazeT) / 1000)) : step;
      W.gazeT = t;
      W.gaze.follow(headObj(), gdt, !(W.discs.spiral.material.opacity > 0.002 || W.discs.pinned.material.opacity > 0.002));
    }
    // the pictures' gaze anchor (wave 12): on the gaze while nothing on it shows, then eased after the head
    if (W.picGaze) {
      const pdt = W.picT ? Math.max(0, Math.min(0.1, (t - W.picT) / 1000)) : step;
      W.picT = t;
      W.picGaze.step(headObj(), pdt, motionNow(), picShowing());
    }

    // the holds
    for (let i = 0; i < HOLD_KINDS.length; i++) {
      const k = HOLD_KINDS[i];
      const v = F.channelAt(holds[k].ch, t);
      setHoldOpacity(k, v * mul);
      // a hold that has faded all the way gives its picture back
      if (v <= 0 && holds[k].ch.to === 0 && !F.channelMoving(holds[k].ch, t)) {
        if (k === 'spiral') { if (W.discs.spiral.texture) W.discs.spiral.release(); }
        else if (k === 'braindrain' || k === 'gifwash') { if (W.washMaps[k]) releaseWashMap(k); }
      }
    }
    const pu = W.shells.pink.uniforms;
    if (holds.pink.melt) {
      pu.uSag.value = F.clamp01((t - holds.pink.meltT0) / holds.pink.meltDur);
      pu.uDrip.value = still ? 0.5 : 0.5 + 0.5 * Math.sin((2 * Math.PI * t) / TIMING.dripMs);
    } else { pu.uSag.value = 0; pu.uDrip.value = 0.5; }
    const du = W.shells.braindrain.uniforms;
    du.uSplit.value = F.channelAt(glitch.ch, t);
    du.uPhase.value = still ? 0.8 : (2 * Math.PI * (t % TIMING.glitchDriftMs)) / TIMING.glitchDriftMs;   // wrapped: a GPU sin loses precision on hours of ms
    W.discs.spiral.tick(t, step);

    // the pinned spiral
    const pv = F.channelAt(pinned.ch, t);
    W.discs.pinned.setOpacity(pv * mul);
    W.discs.pinned.tick(t, step);
    if (!pinned.on && pv <= 0 && W.discs.pinned.texture && !F.channelMoving(pinned.ch, t)) W.discs.pinned.release();

    // the freeze: frost wash + word, in at the comfort floor, out from outAt
    let fa = 0;
    if (freeze) fa = F.lifeAlpha(t - freeze.born, freeze.end - freeze.born, F.COMFORT.minRiseMs, freeze.end - freeze.outAt);
    W.shells.frost.setOpacity(fa * mul);
    if (W.words.freeze) {
      W.words.freeze.panel.setOpacity(fa * mul);
      if (fa > 0) W.words.freeze.panel.update(t);
      else if (!freeze) dropWord('freeze');
    }

    // the subliminal word
    if (W.words.sub) {
      const sa = sub ? F.lifeAlpha(t - sub.born, sub.life, sub.inMs, sub.outMs) : 0;
      W.words.sub.panel.setOpacity(sa * SUB_WORD.peak * mul);
      if (sa > 0) W.words.sub.panel.update(t);
      else if (!sub) dropWord('sub');
    }

    // bouncing text: the DOM's drift in vw / vh, bouncing off the same walls
    for (let i = 0; i < bounces.length; i++) {
      const b = bounces[i];
      if (!b.active) { if (b.panel) dropBouncePanel(b); continue; }
      if (!b.panel) bouncePanel(b);
      if (!still) {
        b.x += b.vx * step; b.y += b.vy * step;
        let hit = false;
        if (b.x < 0) { b.x = 0; b.vx = Math.abs(b.vx); hit = true; } else if (b.x > 92) { b.x = 92; b.vx = -Math.abs(b.vx); hit = true; }
        if (b.y < 0) { b.y = 0; b.vy = Math.abs(b.vy); hit = true; } else if (b.y > 92) { b.y = 92; b.vy = -Math.abs(b.vy); hit = true; }
        if (hit) { b.hueFrom = b.hue; b.hueTo = Math.random(); b.hueT0 = t; }
      }
      const hu = F.clamp01((t - b.hueT0) / TIMING.hueEaseMs);
      let dh = b.hueTo - b.hueFrom;
      if (dh > 0.5) dh -= 1; else if (dh < -0.5) dh += 1;
      b.hue = (b.hueFrom + dh * F.smooth(hu) + 1) % 1;
      const mat = b.panel.material;
      if (mat && mat.color && mat.color.setHSL) mat.color.setHSL(b.hue, 0.9, 0.7);
      F.screenToAngles((b.x + 4) / 100, (b.y + 3) / 100, ang);
      const ba = F.lifeAlpha(t - b.born, b.endAt - b.born, F.COMFORT.minRiseMs, TIMING.bounceOutMs) * mul;
      const body = bounceBody(b);
      if (body) poseBounceBody(b, body, t, step, still, ba);
      else F.placeFacing(b.panel.mesh, ang.az, ang.el, LAYOUT.bounce.distanceM, 0);
      b.panel.setOpacity(ba);
      b.panel.update(t);
    }

    // pictures
    const tiles = W.pool.tiles;
    let live = 0;
    for (let i = 0; i < tiles.length; i++) {
      const tl = tiles[i];
      if (!tl.active) continue;
      const age = t - tl.born;
      if (age >= tl.life) { W.pool.release(tl); continue; }
      live++;
      const u = age <= 0 ? 0 : age / tl.life;
      const a = F.lifeAlpha(age, tl.life, tl.inMs, tl.outMs) * tl.peak * mul;
      const s = tl.s0 + (tl.s1 - tl.s0) * u;
      const near = tl.near || 0, keep = near ? tl.keep(tl.dist) : 1;   // the slot's layer (tiles.js), same size in view
      F.placeFacing(tl.mesh, tl.az, tl.el0 + (tl.el1 - tl.el0) * u, tl.dist - near, tl.roll);
      tl.mesh.scale.set(tl.w * s * keep, tl.h * s * keep, 1);
      tl.material.opacity = a;
      tl.mesh.visible = a > 0.002;
    }
    if (live === 0 && tiles.length) {
      if (!poolIdleAt) poolIdleAt = t + TIMING.poolIdleMs;
      else if (t >= poolIdleAt) { W.pool.dispose(); poolIdleAt = 0; }
    } else poolIdleAt = 0;

    // the video card
    if (W.video) {
      if (!video) stopVideo();
      else {
        const vt = W.video;
        const inA = F.clamp01((t - video.born) / TIMING.videoInMs);
        const outA = t <= video.endAt ? 1 : 1 - F.clamp01((t - video.endAt) / TIMING.videoOutMs);
        const a = F.smooth(inA) * F.smooth(outA) * mul;
        vt.frame(t);
        vt.material.opacity = a;
        vt.mesh.visible = a > 0.002 && vt.ready;
        if (t >= video.endAt + TIMING.videoOutMs) { stopVideo(); video = null; }
      }
    }
  }

  // a source handed in at creation is followed at once, like one that arrives later
  if (source) { const first = source; source = null; setSource(first); }

  return {
    mount, unmount, tick, handle, setSource,
    get mounted() { return mounted; },
    get world() { return W; },
    state: { holds, glitch, pinned, bounces, get freeze() { return freeze; }, get sub() { return sub; }, get video() { return video; }, surf,
      get subFit() { return subFit; } },
    stats,
  };
}

/**
 * Wire an xr session (the engine/xr/session.js contract) to the live payload layer: follow it at once,
 * mount on 'start', draw on 'frame', unmount on 'end'. Returns { dispose, presenter }.
 */
export function installXrPayload({ THREE, kit, xr, onFx = onPayloadFx, ...opts } = {}) {
  if (!xr || typeof xr.on !== 'function') return null;
  const presenter = createXrPayload({ THREE, kit, xr, ...opts });
  let offFrame = null;
  const offFx = onFx((fx) => presenter.setSource(fx));
  const onStart = () => {
    presenter.mount();
    if (!offFrame) offFrame = xr.on('frame', (dt) => presenter.tick(dt));
  };
  const onEnd = () => {
    if (offFrame) { try { offFrame(); } catch (e) { /* ignore */ } offFrame = null; }
    presenter.unmount();
  };
  const offStart = xr.on('start', onStart);
  const offEnd = xr.on('end', onEnd);
  if (xr.presenting) onStart();
  return {
    presenter,
    dispose() {
      onEnd();
      presenter.setSource(null);
      for (const off of [offFx, offStart, offEnd]) { try { if (typeof off === 'function') off(); } catch (e) { /* ignore */ } }
    },
  };
}

let installed = null;
/** Loaded by payloadFx.js on the web page only: bring in three, the session and the kit, then follow the layer. */
export async function autoInstall() {
  if (installed) return installed;
  installed = (async () => {
    const [THREE, session, kit] = await Promise.all([
      import('three'),
      import('../engine/xr/session.js'),
      import('../engine/xr/ui/index.js'),
    ]);
    const xr = session && session.xr;
    if (!xr) return null;
    return installXrPayload({ THREE, kit, xr });
  })().catch(() => null);
  return installed;
}
