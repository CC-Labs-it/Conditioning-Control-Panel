/* ui/perf.js - phone budget helpers. Nothing here changes what the game does, only how often and how finely it draws.
 *
 * LITE: a phone or a small touch tablet (coarse pointer, no fine pointer, short screen side) or a device that reports
 * 2 GB or less. Canvas painters draw at a lower pixel ratio and frame rate there. `?lite=1` / `?lite=0` force it.
 *
 * frameRect(el): getBoundingClientRect, read at most once per element per frame. Every FX that aims at the button or
 * the counter used to read it on its own, between other writes, and each read forced a fresh style + layout pass (five
 * to seven a frame on a full page). app.js starts each frame with nextFrame() and reads the shared targets first, while
 * the page is still clean. Use it for aiming effects only, never for drag or resize maths. */

const win = typeof window !== 'undefined' ? window : null;

function detect() {
  if (!win) return false;
  try {
    const q = new URLSearchParams(win.location.search).get('lite');
    if (q === '1') return true;
    if (q === '0') return false;
    const mm = (s) => !!win.matchMedia?.(s).matches;
    const touchOnly = mm('(pointer: coarse)') && !mm('(any-pointer: fine)');
    const side = Math.min(win.screen?.width || win.innerWidth, win.screen?.height || win.innerHeight);
    const lowMemory = (win.navigator?.deviceMemory || 8) <= 2;
    return (touchOnly && side <= 900) || lowMemory;
  } catch { return false; }
}

export const LITE = detect();

/* ---- phone heat (2026-11-29, handoff-1129/tc-heat): every number of the heat fixes lives here ----
 * A big touch tablet (a 13 inch iPad has a short side of 1024, over LITE's 900) is not LITE: it keeps the full layout
 * and the full particle counts, and takes only the pixel and frame caps below. Found by touch points plus a coarse
 * primary pointer, or touch points on a Mac platform (iPadOS asks for desktop pages and calls itself MacIntel; a real
 * Mac reports 0 touch points). A touch laptop has a fine primary pointer and stays a desktop. `?tablet=1/0` forces it.
 * CAPS = LITE or such a tablet: it gates canvasDpr, paintEvery and every HEAT number. A desktop has CAPS false and
 * HEAT all zero, so it runs exactly as before. */
function detectTablet() {
  if (!win || LITE) return false;
  try {
    const p = new URLSearchParams(win.location.search);
    if (p.get('lite') === '0' || p.get('tablet') === '0') return false;
    if (p.get('tablet') === '1') return true;
    const nav = win.navigator || {};
    if ((nav.maxTouchPoints || 0) < 2) return false;
    const coarse = !!win.matchMedia?.('(pointer: coarse)').matches;
    const ipadDesk = /^(MacIntel|iPad)/.test(nav.platform || '');
    const side = Math.min(win.screen?.width || win.innerWidth, win.screen?.height || win.innerHeight);
    return (coarse || ipadDesk) && side <= 1440;
  } catch { return false; }
}

/** The heat numbers on a phone or tablet. 0 turns a fix off. */
export const HEAT_DEFAULTS = Object.freeze({
  loopFps: 30,        // the shared frame loop steps the engine and the stage at most this often; the spiral turn stays per frame
  sweepMs: 1000,   // how often endless loops (CSS or WAAPI) on elements nobody can see are paused (and woken when seen again)
  tunnelPx: 0.6,      // Warp Tunnel backing scale, times canvasDpr() (desktop keeps 0.6 x devicePixelRatio)
  tunnelFps: 30,      // Warp Tunnel draws a second; a still tunnel draws only when its size or colours change
  wallTiles: 16,      // Wall of Frames tiles at most (bigger cells); desktop keeps about 34 on the page
  wallKenBurns: 4,    // tiles nearest the middle that keep their own drift and zoom; the rest hold a still pose under the sway
  wallTurns: 2,       // tile turn-overs a second at most
  wallMovers: 1,      // live clip or gif tiles (decoders)
  hiddenStop: 1,      // 1: the shared frame loop stops while document.hidden and starts again when shown
  tablet: 1,          // 1: a big touch tablet takes the caps too
});

/* Each number can be set from the page address, so one build measures before and after on a real phone: `?heat=off`
 * is today's behaviour, `?heat-loopFps=0`, `?heat-wallTiles=24` and so on set one. Only on local, LAN and *.pages.dev
 * previews; the live site ignores them. */
const TUNE_HOST = /^(localhost|127\.0\.0\.1|\[::1\]|10\.\d+\.\d+\.\d+|192\.168\.\d+\.\d+|172\.(1[6-9]|2\d|3[01])\.\d+\.\d+)$|\.pages\.dev$/;
/** True on the hosts that take these dev numbers (local, LAN, *.pages.dev). The live site is never one. */
export const tuneHost = (hostname) => TUNE_HOST.test(String(hostname || ''));
function heatTune() {
  const out = { ...HEAT_DEFAULTS };
  if (!win) return out;
  try {
    if (!TUNE_HOST.test(win.location.hostname || '')) return out;
    const p = new URLSearchParams(win.location.search);
    if (p.get('heat') === 'off') for (const k of Object.keys(out)) out[k] = 0;
    for (const k of Object.keys(out)) {
      const v = p.get('heat-' + k);
      if (v !== null && v !== '' && Number.isFinite(Number(v))) out[k] = Math.max(0, Number(v));
    }
  } catch { /* defaults */ }
  return out;
}

const tune = heatTune();
export const TABLET = !!tune.tablet && detectTablet();
export const CAPS = LITE || TABLET;
/** The heat numbers in force: the tuned ones under CAPS, all zero on a desktop. */
export const HEAT = Object.freeze(Object.fromEntries(Object.entries(tune).map(([k, v]) => [k, CAPS ? v : 0])));

/** Pixel ratio cap for canvases that redraw often. */
export const canvasDpr = (cap = 2) => Math.min(CAPS ? Math.min(cap, 1.5) : cap, win?.devicePixelRatio || 1);

/** Milliseconds between repaints of a decorative canvas that runs at `fps` on a desktop. */
export const paintEvery = (fps = 60) => 1000 / (CAPS ? Math.min(fps, 30) : fps);

let epoch = 0;
const cache = new WeakMap();

/** Start of a frame: rects taken before this are stale. */
export function nextFrame() { epoch++; }

export function frameRect(el) {
  const c = cache.get(el);
  if (c && c.epoch === epoch) return c.rect;
  const rect = el.getBoundingClientRect();
  cache.set(el, { epoch, rect });
  return rect;
}
