/* ============================================================================
 * xrVeil.js - the tunnel veils in the headset (VR wave 8).
 *
 * Falling through a veil (engine/spawner.js VEIL_KINDS: spiral, pinkfilter,
 * glitch, flash) calls bubbles.triggerVeil, and everything that fires draws
 * into the flat page's DOM layer (engine/bubbles.js: an overlay picture, an
 * rh-fx wash, a flash clip, a whispered word). An immersive WebXR session
 * shows only the WebGL canvas, so in the headset a crossing showed nothing.
 * This module gives each of those effects a calm world version, fed by ONE
 * source: the observer seam on the live bubble field (onBubblesFx /
 * field.observe), which carries the very values the DOM was given.
 *
 * What each one becomes, reusing the wave 3 pieces rather than drawing new ones:
 *   - the spiral overlay is the payload layer's own spiral hold (game/xrPayload.js,
 *     the disc of engine/xr/fx/spiral.js, centred on the gaze since wave 10), started
 *     through its handle(): one spiral disc in the scene, never two. A spiral still
 *     on the disc keeps its weave and is only held longer; every other crossing
 *     paints a fresh one (wave 10: before, only the first crossing of a session
 *     did, see spiralOn). The overlay's own picture (a
 *     bundled gif, a saved spiral's gif, the custom spiral, spiral.png) is only
 *     the key the disc weaves Loom params for (engine/xr/fx/loomPick.js): the
 *     headset never shows it as a picture;
 *   - the pink wash (.rh-fx-flash) and the drain vignette (.rh-fx-drain) are wash
 *     shells round the eyes (engine/xr/fx/washShell.js) with the CSS colours;
 *   - the glitch (the canvas filter, the glitch clip and the .rh-fx-glitch lines)
 *     is the slow colour-split drift the payload layer's glitch uses, on a faint
 *     shell of its own; the DOM's stepped shudder is not carried over;
 *   - the glitch clip itself (.rh-fx-glitchvid: one of the player's pictures or
 *     clips, cover-fit over the whole flat screen at 0.3 times the glitch slider,
 *     saturated and warmed by its CSS filter) is a faded picture on a shell of
 *     its own round the eyes, laid over most of the view and feathered out, the
 *     clip playing on it at most 20 frames a second (wave 9b: before this the
 *     headset showed the colour split only, with no picture);
 *   - a flash clip is a tile quad from engine/xr/fx/tiles.js at 2 m where the DOM
 *     puts it (a gate's clip taken round where the player looks as it lands, wave
 *     10, ?off=veilgaze for the tube's straight ahead), showing a still of the clip (the DOM element's own frame when it
 *     has one, else one frame from a short-lived muted copy, then let go);
 *   - a whispered word is the payload layer's world word (its 'subliminal' word).
 * Each has an IN and an OUT of at least 300 ms, lasts as long as its DOM twin,
 * and a second crossing during a live effect holds it longer instead of
 * stacking a second copy. The prism's DOM flash is not carried over: its real
 * effect, the tube's colour scramble, is already drawn in the world.
 *
 * Budget: four shells share one sphere (each one draw while it shows), the
 * glitch picture is one 512 x 288 canvas texture and at most one muted clip,
 * freed once it has faded, pictures use a pool of at most four
 * 512 px tiles, nothing is allocated in the frame loop, tiles are freed a few
 * seconds after the last one fades, and everything when the session ends. The
 * Surfacing (read off the payload layer, as xrPayload.js reads it) eases the
 * layer out and ends whatever is up.
 *
 * Attach: autoInstall(), loaded by engine/bubbles.js only on the web page with
 * the browser host stand-in, follows the live field at once, mounts on xr
 * 'start', draws on 'frame' and unmounts on 'end'. Inside the desktop app this
 * file is never imported.
 * ==========================================================================*/

import { onBubblesFx } from '../engine/bubbles.js';
import { onPayloadFx } from './payloadFx.js';
import { ORDER, LAYOUT as PAYLOAD_LAYOUT, TIMING as PAYLOAD_TIMING } from './xrPayload.js';
import { motionLevel } from '../shared/motion.js';
import * as F from '../engine/xr/fx/index.js';
import { familyOff } from '../engine/xr/switches.js';
import { createPictureGaze, picOffset, PIC_GAZE } from '../engine/xr/fx/spiral.js';

/** Timings in ms. DOM values are named; where the headset softens one, the comment says so. */
export const VEIL_TIMING = Object.freeze({
  washInMs: 400,          // rhFade30 / rhFadePink reach their opacity at 8 % of 5 s
  washHoldFrac: 0.86,     // ...hold it to 86 %
  washOutMs: 700,         // ...and fade over the last 14 %
  glitchInMs: PAYLOAD_TIMING.glitchInMs,
  glitchOutMs: PAYLOAD_TIMING.glitchOutMs,
  glitchMinHoldMs: 700,   // softened: the 0.42 s canvas glitch is held long enough to ease in and out
  glitchDriftMs: PAYLOAD_TIMING.glitchDriftMs,   // the split drifts once every 5.2 s, as the payload glitch does
  spiralRampMs: 400,      // the spiral overlay rides rhFade30 too
  clipInMs: 300,          // softened: .rh-fx-flashclip fades in over 0.2 s
  clipOutMs: 600,         // softened: the DOM's soft leave is 160 ms
  domFrameWaitMs: 1500,   // how long a clip's still waits on the DOM element's first frame before loading its own
  stillWaitMs: 4000,      // how long a muted copy may take to show its first frame
  poolIdleMs: PAYLOAD_TIMING.poolIdleMs,
  surfSampleMs: PAYLOAD_TIMING.surfSampleMs,
  picFrameMs: 50,         // the glitch clip is redrawn at most 20 times a second
});

/**
 * Where the pictures sit. A clip keeps the DOM's place and size, held to at least the payload flash's size. The
 * glitch picture covers a patch mapScale times the patch that stands in for the flat screen (about 85 by 52 degrees,
 * most of the headset's view, as the clip covers the whole flat screen), feathered out between `feather` of it.
 */
export const VEIL_LAYOUT = Object.freeze({
  washRadiusM: PAYLOAD_LAYOUT.washRadiusM,
  clip: { distanceM: PAYLOAD_LAYOUT.flash.distanceM, minDeg: F.vminToDeg(PAYLOAD_LAYOUT.flash.longVmin), maxHeightVh: 0.43, maxElDeg: 70 },
  pic: { mapW: 512, mapH: 288, mapScale: 1.45, feather: [0.86, 1.2], filter: 'saturate(1.5) contrast(1.2) hue-rotate(8deg)' },
});

const MAX_TILES = 4;
const GLITCH_PEAK = 0.9;
const CLIP_S0 = 0.96;
const SURFACE_END = 0.9;   // a Surfacing this far along ends every veil effect
const SPIRAL_FALLBACK = '/dtrh/assets/bubbles/effects/spiral.png';   // the spiral veil's own picture: a key for the weave, never drawn
const PAYLOAD_SPIRAL_PEAK = 0.85;   // xrPayload's PEAK.spiral: its hold channel carries opacity times this
const DOM_ACCENT = '255, 105, 180';   // styles.css :root --fx-accent-rgb
const WASH_KINDS = ['pink', 'drain', 'glitch'];

/** The washes, copied from styles.css (each names its rule). Stops are [css colour, alpha]. */
export function veilLooks(accent = '#ff69b4') {
  return {
    // .rh-fx-flash: background rgba(var(--fx-accent-rgb), 1) at --fxop, a flat accent wash
    pink: { a: [accent, 1], b: [accent, 1], centre: [0.5, 0.5], radius: [1, 1] },
    // .rh-fx-drain: radial circle at 50% 50%, clear to 22 %, then rgba(40, 10, 50, .95) at the farthest corner
    // (the corner of a 16:9 screen is 0.574 of its width and 1.02 of its height from the centre)
    drain: { a: ['#280a32', 0], b: ['#280a32', 0], c: ['#280a32', 0.95], mid: 0.22, centre: [0.5, 0.5], radius: [0.574, 1.02] },
    // .rh-fx-glitch: faint pale blue rgba(159, 216, 255, .12), screen-blended; the slow split drift rides on it
    glitch: { a: ['#9fd8ff', 0.04], b: ['#9fd8ff', 0.12], centre: [0.5, 0.5], radius: [0.9, 0.9] },
    // .rh-fx-glitchvid: nothing but the picture (its opacity is the shell's)
    pic: { a: ['#000000', 0], b: ['#000000', 0], centre: [0.5, 0.5], radius: [1, 1] },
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
  throw new Error('xr veil: no canvas available');
}
function defaultVideo() { return typeof document !== 'undefined' ? document.createElement('video') : null; }

/** True when `url` is on the page's own origin (a picture from anywhere else would taint the texture). */
export function sameOriginUrl(url) {
  if (!url || typeof url !== 'string') return false;
  try {
    const base = (typeof location !== 'undefined' && location.href) || 'http://localhost/';
    return new URL(url, base).origin === new URL(base).origin;
  } catch (e) { return false; }
}

/**
 * createXrVeil({ THREE, xr, payload?, now?, loadImage?, createCanvas?, createVideo?, motion?, accent?, setTimer?, clearTimer? })
 * payload = the xrPayload presenter (its handle() and state), or null. Returns
 * { mount(), unmount(), tick(dt), handle(type, data), setSource(seam), setSurfacing(src), debug(), state, stats, mounted }.
 */
export function createXrVeil({ THREE, xr = null, payload = null, now = null, loadImage = F.createImageLoader(),
  createCanvas = defaultCanvas, createVideo = defaultVideo, motion = motionLevel, accent = null,
  setTimer = (fn, ms) => setTimeout(fn, ms), clearTimer = (id) => clearTimeout(id) } = {}) {
  // wave 10: the headset's own frame clock (xr.now(); the wall clock with ?off=xrclock or off a session)
  if (typeof now !== 'function') now = (xr && typeof xr.now === 'function') ? () => xr.now() : defaultNow;

  // ---------------- state (kept whether or not a session is up) ----------------
  const washes = {};
  for (const k of WASH_KINDS) washes[k] = { ch: F.createChannel(), deadline: Infinity, outMs: VEIL_TIMING.washOutMs };
  const surf = { drain: 0, next: 0, src: null };
  const surfOut = { melt: 0, drain: 0 };
  const ang = { az: 0, el: 0 };
  const stats = { events: 0, washes: 0, extended: 0, spirals: 0, spiralsPainted: 0, words: 0, wordsSkipped: 0, clips: 0, clipsShown: 0,
    clipsSkipped: 0, clipsAtGaze: 0, burstSkipped: 0, stillFromDom: 0, stillFromCopy: 0, stillFromImage: 0, stillFailed: 0, surfacings: 0,
    pics: 0, picsShown: 0, picsSkipped: 0, picsFailed: 0, picFrames: 0 };
  // the glitch clip's faded picture: its own eased channel, kept whether or not a session is up
  const pic = { ch: F.createChannel(), deadline: Infinity, outMs: VEIL_TIMING.washOutMs, gen: 0, last: -1e9 };
  let mul = 1;

  // ---------------- world (only while mounted) ----------------
  let mounted = false;
  let gen = 0;            // bumped on mount, unmount and reset: a still that lands late is dropped
  let W = null;           // { shellGeo, quadGeo, shells, looks, mask, pool }
  let poolIdleAt = 0;
  let offSource = null;
  let source = null;

  const rig = () => (xr && xr.rigLocked) || null;
  const headObj = () => (xr && xr.head) || null;
  const motionNow = () => { try { return motion(); } catch (e) { return 'full'; } };
  const gaze = { yaw: 0, pitch: 0 };
  /** Where the head points in the rig, in degrees (yaw left positive, pitch up positive); false without a head pose. */
  function gazeAngles(out) {
    const h = headObj(), q = h && h.quaternion;
    if (!q) return false;
    const fx = -2 * (q.x * q.z + q.w * q.y), fy = -2 * (q.y * q.z - q.w * q.x), fz = -(1 - 2 * (q.x * q.x + q.y * q.y));
    const flat = Math.hypot(fx, fz);
    out.yaw = flat > 1e-4 ? (Math.atan2(-fx, -fz) * 180) / Math.PI : 0;
    out.pitch = (Math.atan2(fy, flat) * 180) / Math.PI;
    return true;
  }

  function newTexture(canvas) {
    const tex = new THREE.CanvasTexture(canvas);
    if ('colorSpace' in tex && THREE.SRGBColorSpace) tex.colorSpace = THREE.SRGBColorSpace;
    return tex;
  }
  /** A feathered rectangle (white inside, dark at the edges) for the clip tiles, as the payload layer's tiles use. */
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

  // ---------------- washes ----------------
  /** Raise a wash to `target` (eased from wherever it is) and hold it to at least t + holdMs; a live one is held longer. */
  function washOn(kind, target, holdMs, inMs, outMs) {
    const w = washes[kind];
    const t = now();
    const live = w.deadline !== Infinity;
    const to = live ? Math.max(w.ch.to, target) : target;
    if (live) stats.extended++;
    if (w.ch.to !== to) F.channelTo(w.ch, to, t, F.rise(inMs));
    w.deadline = Math.max(live ? w.deadline : 0, t + holdMs);
    w.outMs = F.rise(outMs);
    stats.washes++;
  }
  function glitchOn(strength, durMs) {
    const hold = Math.max(VEIL_TIMING.glitchMinHoldMs, (Number(durMs) || 0) * VEIL_TIMING.washHoldFrac);
    washOn('glitch', F.clamp01(strength) * GLITCH_PEAK, hold, VEIL_TIMING.glitchInMs, VEIL_TIMING.glitchOutMs);
  }

  // ---------------- the spiral (the payload layer's own disc) ----------------
  function spiralOn(d) {
    if (!payload || typeof payload.handle !== 'function') { stats.spirals++; return; }
    const h = payload.state && payload.state.holds && payload.state.holds.spiral;
    const t = now();
    const target = F.clamp01(d.opacity == null ? 0.3 : Number(d.opacity) || 0);
    const holdMs = Math.max(0, (Number(d.durMs) || 5000) * VEIL_TIMING.washHoldFrac);
    const live = !!(h && h.deadline !== Infinity && h.ch.to > 0);
    // one disc: a spiral still on screen (holding or fading) keeps its picture, so nothing swaps under the eyes.
    // Wave 10 (lane Y; the owner: "passing through the spiral gates does nothing"): this is read BEFORE the hold is
    // raised, and only counts while the disc still holds its weave. The payload layer frees the disc once a hold has
    // faded but keeps the hold's last source, so the old check, made after raising the hold, read every crossing after
    // the first one of a session as "already showing" and never painted it: the disc stayed blank.
    const disc = payload.world && payload.world.discs ? payload.world.discs.spiral : null;
    const showing = !!(h && h.src && (h.ch.to > 0 || F.channelAt(h.ch, t) > 0.002) && (!disc || disc.state.mode !== 'none'));
    stats.spirals++;
    if (live && showing && h.deadline >= t + holdMs && h.ch.to >= target * PAYLOAD_SPIRAL_PEAK) { stats.extended++; return; }   // already covering it
    if (live) stats.extended++;
    const opacity = live ? Math.max(target, h.ch.to / PAYLOAD_SPIRAL_PEAK) : target;
    const durMs = live ? Math.max(holdMs, h.deadline - t) : holdMs;
    payload.handle('hold', { kind: 'spiral', opacity, durMs, rampMs: VEIL_TIMING.spiralRampMs });
    if (!showing) { payload.handle('paint', { kind: 'spiral', src: d.video ? SPIRAL_FALLBACK : (d.src || SPIRAL_FALLBACK) }); stats.spiralsPainted++; }
  }

  // ---------------- the word (the payload layer's own world word) ----------------
  function wordOn(d) {
    if (!d.word || !payload || typeof payload.handle !== 'function') { stats.wordsSkipped++; return; }
    if (payload.state && payload.state.sub) { stats.wordsSkipped++; return; }   // a word is up: no second one over it
    payload.handle('subliminal', { word: String(d.word), durMs: Number(d.durMs) || 500 });
    stats.words++;
  }

  // ---------------- the glitch clip's faded picture (wave 9b) ----------------
  function picMap() {
    if (W.picMap) return W.picMap;
    const L = VEIL_LAYOUT.pic;
    const canvas = createCanvas(L.mapW, L.mapH);
    W.picMap = { canvas, ctx: canvas.getContext('2d'), texture: newTexture(canvas), ready: false };
    return W.picMap;
  }
  /** Unload the clip (if one plays) and forget its picture; the map's canvas and texture stay for the next one. */
  function stopPicSource() {
    pic.gen++;
    if (!W) return;
    const v = W.picVideo;
    W.picVideo = null;
    if (v) {
      try { v.pause(); } catch (e) { /* ignore */ }
      try { v.removeAttribute('src'); v.load(); } catch (e) { /* ignore */ }
    }
    if (W.picMap) W.picMap.ready = false;
  }
  function releasePic() {
    stopPicSource();
    if (!W || !W.picMap) return;
    W.shells.pic.setMap(null);
    try { W.picMap.texture.dispose(); } catch (e) { /* ignore */ }
    W.picMap = null;
  }
  /** Draw a decoded picture or the clip's current frame cover-fit into the map, through the clip's CSS filter. */
  function drawPic(src) {
    const m = W && W.picMap;
    if (!m) return false;
    const L = VEIL_LAYOUT.pic;
    const iw = src.videoWidth || src.naturalWidth || src.width || 0, ih = src.videoHeight || src.naturalHeight || src.height || 0;
    if (!(iw > 0 && ih > 0)) return false;
    try {
      const s = Math.max(L.mapW / iw, L.mapH / ih);
      const sw = L.mapW / s, sh = L.mapH / s;
      m.ctx.clearRect(0, 0, L.mapW, L.mapH);
      if ('filter' in m.ctx) m.ctx.filter = L.filter;
      m.ctx.drawImage(src, (iw - sw) / 2, (ih - sh) / 2, sw, sh, 0, 0, L.mapW, L.mapH);
      if ('filter' in m.ctx) m.ctx.filter = 'none';
      m.texture.needsUpdate = true;
      if (!m.ready) { m.ready = true; W.shells.pic.setMap(m.texture, 1, 0, L.feather, L.mapScale); stats.picsShown++; }
      stats.picFrames++;
      return true;
    } catch (e) { return false; }
  }
  function startPic(url, isVideo) {
    stopPicSource();
    picMap();
    const my = pic.gen, g0 = gen;
    pic.last = -1e9;
    if (!isVideo) {
      loadImage(url, (img) => {
        if (my !== pic.gen || g0 !== gen || !W) return;
        if (!img) { stats.picsFailed++; return; }
        drawPic(img);
      });
      return;
    }
    let v = null;
    try { v = createVideo(); } catch (e) { v = null; }
    if (!v) { stats.picsFailed++; return; }
    W.picVideo = v;
    try {
      v.crossOrigin = 'anonymous';
      v.muted = true; v.loop = true; v.playsInline = true; v.autoplay = true; v.preload = 'auto';
      v.addEventListener('loadeddata', () => { if (my === pic.gen && W && W.picVideo === v) { pic.last = now(); drawPic(v); } }, { once: true });
      v.addEventListener('error', () => { if (my === pic.gen) { stats.picsFailed++; stopPicSource(); } }, { once: true });
      v.src = url;
      const p = v.play && v.play();
      if (p && p.catch) p.catch(() => { /* muted autoplay is allowed; a refusal leaves the first frame */ });
    } catch (e) { stats.picsFailed++; stopPicSource(); }
  }
  /** The glitch clip came up on the flat page: raise its faded picture (a live one is held longer, never swapped). */
  function picOn(d) {
    stats.pics++;
    const t = now();
    const target = F.clamp01(d.opacity == null ? 0.3 : Number(d.opacity) || 0);
    const holdMs = Math.max(0, (Number(d.durMs) || 5000) * VEIL_TIMING.washHoldFrac);
    const live = pic.deadline !== Infinity;
    const to = live ? Math.max(pic.ch.to, target) : target;
    if (pic.ch.to !== to) F.channelTo(pic.ch, to, t, F.rise(VEIL_TIMING.washInMs));
    pic.deadline = Math.max(live ? pic.deadline : 0, t + holdMs);
    pic.outMs = F.rise(VEIL_TIMING.washOutMs);
    if (live && W && (W.picVideo || (W.picMap && W.picMap.ready))) { stats.extended++; return; }
    if (!mounted || !d.src || !sameOriginUrl(d.src)) { stats.picsSkipped++; return; }   // another origin would taint the texture
    startPic(d.src, !!d.video);
  }

  // ---------------- flash clips (tiles) ----------------
  function liveVeilTile() {
    if (!W) return null;
    const tiles = W.pool.tiles, t = now();
    for (let i = 0; i < tiles.length; i++) {
      const tl = tiles[i];
      if (tl.active && tl.kind === 'veil' && t - tl.born < tl.life - tl.outMs) return tl;
    }
    return null;
  }
  function clipOn(d) {
    stats.clips++;
    if (d.origin === 'burst') { stats.burstSkipped++; return; }   // the payload layer draws the burst's own pictures
    if (!mounted) { stats.clipsSkipped++; return; }
    const life = Math.max(900, Number(d.durMs) || 5000);
    const kind = d.origin === 'veil' ? 'veil' : 'clip';
    if (kind === 'veil') {
      // a crossing during a live veil clip holds that picture longer instead of adding a second one
      const tl = liveVeilTile();
      if (tl) { tl.life = Math.max(tl.life, (now() - tl.born) + life); tl.id = d.id | 0; stats.extended++; return; }
    }
    if (!d.url || !sameOriginUrl(d.url)) { stats.clipsSkipped++; return; }   // a picture from another origin would taint the texture
    const setup = { id: d.id | 0, kind, life, left: Number(d.left) || 50, top: Number(d.top) || 50,
      widthVw: Number(d.widthVw) || 0, peak: F.clamp01(d.opacity == null ? 0.95 : Number(d.opacity) || 0) };
    const g0 = gen;
    grabStill(d, (img, from) => {
      if (g0 !== gen || !mounted) return;
      if (!img) { stats.stillFailed++; return; }
      if (from === 'dom') stats.stillFromDom++; else if (from === 'copy') stats.stillFromCopy++; else stats.stillFromImage++;
      placeClip(setup, img);
    });
  }
  /** A still for a clip: the DOM element's own frame when it has one, else a picture load or one frame of a muted copy. */
  function grabStill(d, done) {
    const el = d.el || null;
    if (d.kind === 'image') {
      if (el && el.complete && (el.naturalWidth || 0) > 0) { done(el, 'dom'); return; }
      loadImage(d.url, (img) => done(img, 'image'));
      return;
    }
    if (el && (el.readyState || 0) >= 2 && (el.videoWidth || 0) > 0) { done(el, 'dom'); return; }
    let settled = false, timer = 0;
    const fromDom = () => {
      if (settled) return;
      if ((el.readyState || 0) >= 2 && (el.videoWidth || 0) > 0) { settled = true; clearTimer(timer); done(el, 'dom'); }
    };
    if (el && el.addEventListener) {
      el.addEventListener('loadeddata', fromDom, { once: true });
      timer = setTimer(() => { if (settled) return; settled = true; copyFrame(d.url, done); }, VEIL_TIMING.domFrameWaitMs);
    } else copyFrame(d.url, done);
  }
  function copyFrame(url, done) {
    let v = null;
    try { v = createVideo(); } catch (e) { v = null; }
    if (!v) { done(null, 'copy'); return; }
    let settled = false, timer = 0;
    const finish = (ok) => {
      if (settled) return;
      settled = true;
      clearTimer(timer);
      try { done(ok ? v : null, 'copy'); } finally {
        try { v.pause(); } catch (e) { /* ignore */ }
        try { v.removeAttribute('src'); v.load(); } catch (e) { /* ignore */ }
      }
    };
    try {
      v.crossOrigin = 'anonymous';
      v.muted = true; v.playsInline = true; v.preload = 'auto';
      v.addEventListener('loadeddata', () => finish((v.videoWidth || 0) > 0), { once: true });
      v.addEventListener('error', () => finish(false), { once: true });
      timer = setTimer(() => finish(false), VEIL_TIMING.stillWaitMs);
      v.src = url;
    } catch (e) { finish(false); }
  }
  function placeClip(setup, img) {
    const tile = W.pool.acquire();
    if (!tile) { stats.clipsSkipped++; return; }
    let aspect = 1;
    try { aspect = tile.show(img); } catch (e) { W.pool.release(tile); stats.stillFailed++; return; }
    const d = Math.max(W.picGaze ? PIC_GAZE.minDistM : 0, VEIL_LAYOUT.clip.distanceM);
    F.screenToAngles(setup.left / 100, setup.top / 100, ang);
    // wave 12: the clip hangs on the pictures' gaze anchor, drawn in round the centre of the view, and follows the
    // gaze while it shows (?off=picfollow brings back wave 10's landing by the gaze, then standing in the world)
    const host = W.picGaze ? W.picGaze.group : rig();
    if (host && tile.mesh.parent !== host) host.add(tile.mesh);
    if (W.picGaze) { ang.az = picOffset(ang.az); ang.el = picOffset(ang.el); stats.clipsAtGaze++; }
    // wave 10 (lane Y): a gate's clip lands where the player looks at that moment (the DOM's place taken round the
    // gaze, then left standing in the world), not straight down the tube where a player looking aside never saw it.
    // ?off=veilgaze brings back the tube's own straight ahead.
    else if (setup.kind === 'veil' && !familyOff('veilgaze') && gazeAngles(gaze)) {
      ang.az -= gaze.yaw;
      ang.el = Math.max(-VEIL_LAYOUT.clip.maxElDeg, Math.min(VEIL_LAYOUT.clip.maxElDeg, ang.el + gaze.pitch));
      stats.clipsAtGaze++;
    }
    const deg = Math.min(W.picGaze ? PIC_GAZE.maxDeg : Infinity, Math.max(VEIL_LAYOUT.clip.minDeg, (setup.widthVw / 100) * F.SCREEN.hSpanDeg));
    let w = F.spanAt(deg, d), h = w / Math.max(0.2, aspect);
    const maxH = F.spanAt(VEIL_LAYOUT.clip.maxHeightVh * F.SCREEN.vSpanDeg, d);
    if (h > maxH) { h = maxH; w = h * aspect; }
    tile.kind = setup.kind; tile.id = setup.id;
    tile.born = now(); tile.life = setup.life; tile.inMs = VEIL_TIMING.clipInMs; tile.outMs = VEIL_TIMING.clipOutMs;
    tile.az = ang.az; tile.el = ang.el; tile.dist = d; tile.peak = setup.peak;
    tile.w = w; tile.h = h; tile.s0 = CLIP_S0; tile.s1 = 1;
    tile.material.opacity = 0;
    tile.mesh.visible = false;
    poolIdleAt = 0;
    stats.clipsShown++;
  }
  /** Ease a tile out from where it is (its out span starts now, so nothing jumps). */
  function tileOut(tl, t) {
    const age = t - tl.born;
    if (age < tl.life - tl.outMs) tl.life = Math.max(age + tl.outMs, 0);
  }
  function clipEnd(id) {
    if (!W || !id) return;
    const tiles = W.pool.tiles, t = now();
    for (let i = 0; i < tiles.length; i++) if (tiles[i].active && tiles[i].id === id) tileOut(tiles[i], t);
  }
  function clipsOut() {
    if (!W) return;
    const tiles = W.pool.tiles, t = now();
    for (let i = 0; i < tiles.length; i++) if (tiles[i].active) tileOut(tiles[i], t);
  }

  // ---------------- the seam ----------------
  function handle(type, data) {
    const d = data || {};
    stats.events++;
    switch (type) {
      case 'overlay':
        if (d.cls === 'rh-fx-spiralvid') spiralOn(d);
        else if (d.cls === 'rh-fx-glitchvid') {
          glitchOn(d.opacity == null ? 1 : (Number(d.opacity) || 0) / 0.3, d.durMs);   // the clip runs at 0.3 x the glitch slider
          picOn(d);   // and the clip itself, faded over the view
        }
        break;
      case 'wash':
        if (d.cls === 'rh-fx-flash') {
          washOn('pink', F.clamp01(d.opacity == null ? 0.25 : Number(d.opacity) || 0),
            (Number(d.durMs) || 5000) * VEIL_TIMING.washHoldFrac, VEIL_TIMING.washInMs, VEIL_TIMING.washOutMs);
        } else if (d.cls === 'rh-fx-drain') {
          washOn('drain', 1, (Number(d.durMs) || 5000) * VEIL_TIMING.washHoldFrac, VEIL_TIMING.washInMs, VEIL_TIMING.washOutMs);
        } else if (d.cls === 'rh-fx-glitch') glitchOn(1, d.durMs);
        break;   // the prism's conic flash is left out: its tube recolour is already in the world
      case 'canvasGlitch':
        glitchOn(1, d.durMs);
        break;
      case 'clip':
        clipOn(d);
        break;
      case 'clipEnd':
        clipEnd(d.id | 0);
        break;
      case 'clear':
        clipsOut();
        break;
      case 'word':
        wordOn(d);
        break;
      default: break;
    }
  }

  // ---------------- mount / unmount ----------------
  function mount() {
    if (mounted) return;
    gen++;
    clipPresses(source, false);
    const looks = veilLooks(accent || defaultAccent());
    const shellGeo = new THREE.SphereGeometry(VEIL_LAYOUT.washRadiusM, 32, 16);
    const quadGeo = new THREE.PlaneGeometry(1, 1);
    const shell = (name, additive, order) => F.createWashShell({ THREE, name, geometry: shellGeo, additive, renderOrder: order });
    const shells = {
      pic: shell('xr-veil-pic', false, ORDER.wash - 0.5),   // over the spiral disc, under the washes and the split drift
      pink: shell('xr-veil-pink', false, ORDER.wash),
      drain: shell('xr-veil-drain', false, ORDER.wash),
      glitch: shell('xr-veil-glitch', true, ORDER.wash),
    };
    shells.pic.setGradient(looks.pic);
    shells.pink.setGradient(looks.pink);
    shells.drain.setGradient(looks.drain);
    shells.glitch.setGradient(looks.glitch);
    const head = headObj();
    if (head) head.add(shells.pic.mesh);
    for (const k of WASH_KINDS) if (head) head.add(shells[k].mesh);
    const mask = featherTexture();
    // wave 10: the veil's clips are layer 1 of the stepped tiles, above and nearer than every payload tile (?off=flashfix)
    const pool = F.createTilePool({ THREE, max: MAX_TILES, geometry: quadGeo, alphaMap: mask, createCanvas, renderOrder: ORDER.tile, parent: rig(),
      layer: 1, stepped: !familyOff('flashfix') });
    const picGaze = familyOff('picfollow') ? null : createPictureGaze({ THREE, name: 'xr-veil-pic-gaze' });
    if (picGaze && rig()) rig().add(picGaze.group);
    W = { shellGeo, quadGeo, shells, looks, mask, pool, picGaze, picT: 0, picMap: null, picVideo: null };
    mounted = true;
    poolIdleAt = 0;
    surf.next = 0;
    tick(0);
  }

  function unmount() {
    if (!mounted) return;
    mounted = false;
    gen++;
    clipPresses(source, true);
    releasePic();
    W.shells.pic.dispose();
    for (const k of WASH_KINDS) W.shells[k].dispose();
    W.pool.dispose();
    if (W.picGaze && W.picGaze.group.parent) W.picGaze.group.parent.remove(W.picGaze.group);
    try { W.mask.dispose(); } catch (e) { /* ignore */ }
    try { W.shellGeo.dispose(); } catch (e) { /* ignore */ }
    try { W.quadGeo.dispose(); } catch (e) { /* ignore */ }
    W = null;
  }

  /** Every veil effect ends: washes ease out from where they are, pictures fade, nothing new waits. */
  function endAll(outMs) {
    const t = now();
    for (const k of WASH_KINDS) {
      const w = washes[k];
      if (w.ch.to !== 0) F.channelTo(w.ch, 0, t, F.rise(outMs));
      w.deadline = Infinity;
    }
    if (pic.ch.to !== 0) F.channelTo(pic.ch, 0, t, F.rise(outMs));
    pic.deadline = Infinity;
    gen++;
    clipsOut();
  }
  /** The live field went away (null) or a new one came: settle everything at once (nothing on screen follows it). */
  function reset() {
    for (const k of WASH_KINDS) { F.channelSet(washes[k].ch, 0); washes[k].deadline = Infinity; }
    F.channelSet(pic.ch, 0); pic.deadline = Infinity;
    gen++;
    if (mounted) {
      releasePic();
      const tiles = W.pool.tiles;
      for (let i = 0; i < tiles.length; i++) W.pool.release(tiles[i]);
    }
  }
  function setSource(src) {
    if (offSource) { try { offSource(); } catch (e) { /* ignore */ } offSource = null; }
    const next = src || null;
    if (next !== source) { clipPresses(source, true); source = next; reset(); if (mounted) clipPresses(source, false); }
    if (source && typeof source.observe === 'function') offSource = source.observe(handle);
  }
  /**
   * The flash clips' DOM presses (wave 12, the ghosts): off while the headset presents, since a clip is not where
   * the headset draws it and an unseen clip ate the ray presses meant for the world behind it (?off=clipguard keeps them).
   */
  function clipPresses(src, on) {
    if (!src || typeof src.setClipPresses !== 'function' || (!on && familyOff('clipguard'))) return;
    try { src.setClipPresses(on); } catch (e) { /* ignore */ }
  }
  /** The payload layer, read for the Surfacing only (src.surfacing(out) -> { melt, drain } or null). */
  function setSurfacing(src) { surf.src = src || null; surf.next = 0; }

  // ---------------- the frame ----------------
  /** One session frame (dt in seconds). Moves every effect on; allocates nothing. */
  function tick(dt) {
    const t = now();
    for (let i = 0; i < WASH_KINDS.length; i++) {
      const w = washes[WASH_KINDS[i]];
      if (t >= w.deadline) { F.channelTo(w.ch, 0, t, w.outMs); w.deadline = Infinity; }
    }
    if (t >= pic.deadline) { F.channelTo(pic.ch, 0, t, pic.outMs); pic.deadline = Infinity; }
    if (!mounted) return;

    // the Surfacing: the layer eases out under the white, and a Surfacing well under way ends every veil effect
    if (t >= surf.next) {
      surf.next = t + VEIL_TIMING.surfSampleMs;
      let s = null;
      try { s = surf.src && typeof surf.src.surfacing === 'function' ? surf.src.surfacing(surfOut) : null; } catch (e) { s = null; }
      const was = surf.drain;
      surf.drain = s ? F.clamp01(Number(s.drain) || 0) : 0;
      if (surf.drain >= SURFACE_END && was < SURFACE_END) { stats.surfacings++; endAll(VEIL_TIMING.washOutMs); }
    }
    mul = 1 - 0.85 * surf.drain;
    const still = motionNow() === 'off';

    W.shells.pink.setOpacity(F.channelAt(washes.pink.ch, t) * mul);
    W.shells.drain.setOpacity(F.channelAt(washes.drain.ch, t) * mul);
    const gv = F.channelAt(washes.glitch.ch, t);
    W.shells.glitch.setOpacity(gv * mul);
    const gu = W.shells.glitch.uniforms;
    gu.uSplit.value = gv > 0 ? 1 : 0;
    gu.uPhase.value = still ? 0.8 : (2 * Math.PI * (t % VEIL_TIMING.glitchDriftMs)) / VEIL_TIMING.glitchDriftMs;   // wrapped: a GPU sin loses precision on hours of ms

    // the glitch clip's faded picture: its clip plays on (at most 20 frames a second, held still under motion off),
    // and once it has faded all the way the clip is unloaded and the picture freed
    const pv = F.channelAt(pic.ch, t);
    W.shells.pic.setOpacity(W.picMap && W.picMap.ready ? pv * mul : 0);
    const v = W.picVideo;
    if (v && pv > 0 && !still && t - pic.last >= VEIL_TIMING.picFrameMs && (v.readyState == null || v.readyState >= 2) && !v.seeking) {
      pic.last = t;
      drawPic(v);
    }
    if (pv <= 0 && pic.ch.to === 0 && !F.channelMoving(pic.ch, t) && (W.picMap || W.picVideo)) releasePic();

    // the clips
    const tiles = W.pool.tiles;
    if (W.picGaze) {   // wave 12: on the gaze while no clip shows, then eased after the head
      let showing = false;
      for (let i = 0; i < tiles.length && !showing; i++) showing = tiles[i].active && tiles[i].mesh.visible;
      const pdt = W.picT ? Math.max(0, Math.min(0.1, (t - W.picT) / 1000)) : 0;
      W.picT = t;
      W.picGaze.step(headObj(), pdt, motionNow(), showing);
    }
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
      F.placeFacing(tl.mesh, tl.az, tl.el, tl.dist - near, 0);
      tl.mesh.scale.set(tl.w * s * keep, tl.h * s * keep, 1);
      tl.material.opacity = a;
      tl.mesh.visible = a > 0.002;
    }
    if (live === 0 && tiles.length) {
      if (!poolIdleAt) poolIdleAt = t + VEIL_TIMING.poolIdleMs;
      else if (t >= poolIdleAt) { W.pool.dispose(); poolIdleAt = 0; }
    } else poolIdleAt = 0;
  }

  const r3 = (v) => Math.round(v * 1000) / 1000;
  /** Numbers only, for a probe or a device read: no url, no picture. */
  function debug() {
    const t = now();
    const out = { mounted, pink: r3(F.channelAt(washes.pink.ch, t)), drain: r3(F.channelAt(washes.drain.ch, t)),
      glitch: r3(F.channelAt(washes.glitch.ch, t)), tiles: 0, tileOpacity: 0, spiral: null, spiralDisc: null, word: null, mul: r3(mul),
      pic: r3(F.channelAt(pic.ch, t)), picShell: W ? r3(W.shells.pic.uniforms.uOpacity.value) : 0,
      picReady: !!(W && W.picMap && W.picMap.ready), picVideo: !!(W && W.picVideo), stats: { ...stats } };
    if (W) for (const tl of W.pool.tiles) if (tl.active) { out.tiles++; out.tileOpacity = Math.max(out.tileOpacity, r3(tl.material.opacity)); }
    if (payload && payload.state) {
      out.spiral = r3(F.channelAt(payload.state.holds.spiral.ch, t));
      const pw = payload.world;
      out.spiralDisc = pw && pw.discs ? { visible: !!pw.discs.spiral.mesh.visible, opacity: r3(pw.discs.spiral.material.opacity) } : null;
      out.word = !!payload.state.sub;
    }
    return out;
  }

  return {
    mount, unmount, tick, handle, setSource, setSurfacing, debug,
    get mounted() { return mounted; },
    get world() { return W; },
    state: { washes, surf, pic },
    stats,
  };
}

/**
 * Wire an xr session (the engine/xr/session.js contract) to the live bubble field: follow it at once,
 * mount on 'start', draw on 'frame', unmount on 'end'. Returns { presenter, dispose }.
 */
export function installXrVeil({ THREE, xr, payload = null, onFx = onBubblesFx, onPfx = onPayloadFx, ...opts } = {}) {
  if (!xr || typeof xr.on !== 'function') return null;
  const presenter = createXrVeil({ THREE, xr, payload, ...opts });
  let offFrame = null;
  const offFx = onFx((f) => presenter.setSource(f));
  const offPfx = onPfx ? onPfx((p) => presenter.setSurfacing(p)) : null;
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
      for (const off of [offFx, offPfx, offStart, offEnd]) { try { if (typeof off === 'function') off(); } catch (e) { /* ignore */ } }
    },
  };
}

let installed = null;
/** Loaded by engine/bubbles.js on the web page only: bring in three, the session and the payload layer, then follow the field. */
export async function autoInstall() {
  if (installed) return installed;
  installed = (async () => {
    const [THREE, session, payloadMod] = await Promise.all([
      import('three'),
      import('../engine/xr/session.js'),
      import('./xrPayload.js'),
    ]);
    const xr = session && session.xr;
    if (!xr) return null;
    const pay = await payloadMod.autoInstall();
    return installXrVeil({ THREE, xr, payload: pay && pay.presenter ? pay.presenter : null });
  })().catch(() => null);
  return installed;
}
