/* ui/perf.js - phone budget helpers. Nothing here changes what the game does, only how often and how finely it draws.
 *
 * LITE: a phone or a small touch tablet (coarse pointer, no fine pointer, short screen side) or a device that reports
 * 2 GB or less. Canvas painters draw at a lower pixel ratio and frame rate there. `?lite=1` / `?lite=0` force it.
 *
 * frameRect(el): getBoundingClientRect, read at most once per element per frame. Every FX that aims at the button or
 * the counter used to read it on its own, between other writes, and each read forced a fresh style + layout pass (five
 * to seven a frame on a full page). app.js starts each frame with nextFrame() and reads the shared targets first, while
 * the page is still clean. Use it for aiming effects only, never for drag or resize maths. */

import { livePagesHost } from './live-hosts.js';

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
  /* Hectic-run round (2026-11-30, handoff-1130/tc-beta-perf PLAN.md): one lever per fix of lanes A and C, so each can be
     turned off from the address on a tune host (`heat-trailSprites=0`) and compared on the phone. HEAT reads them as
     the other numbers (0 on a desktop); fixOn(name) below reads them for a fix that runs everywhere. */
  trailSprites: 1,    // 1: a trail word is drawn once into a small sprite and stamped, not stroked and filled each frame
  tapPool: 1,         // 1: a tap's float, sparks and burst particles reuse pooled elements instead of new ones per tap
  layerFit: 1,        // 1: the big translucent layers are sized to what they show (no 150vmax boxes)
  wallMovers: 1,      // live clip or gif tiles (decoders)
  hiddenStop: 1,      // 1: the shared frame loop stops while document.hidden and starts again when shown
  tablet: 1,          // 1: a big touch tablet takes the caps too
});

/* Each number can be set from the page address, so one build measures before and after on a real phone: `?heat=off`
 * is today's behaviour, `?heat-loopFps=0`, `?heat-wallTiles=24` and so on set one. Only on local, LAN and *.pages.dev
 * previews; the live site ignores them. Phone beta (2026-11-30): the pages.dev addresses that serve a build players
 * reach (the live project's own address and every address of the beta project, ui/live-hosts.js) are no tune host. */
const TUNE_HOST = /^(localhost|127\.0\.0\.1|\[::1\]|10\.\d+\.\d+\.\d+|192\.168\.\d+\.\d+|172\.(1[6-9]|2\d|3[01])\.\d+\.\d+)$|\.pages\.dev$/;
/** True on the hosts that take these dev numbers (local, LAN, *.pages.dev previews). The live site and the beta never are. */
export const tuneHost = (hostname) => TUNE_HOST.test(String(hostname || '')) && !livePagesHost(hostname);
function heatTune() {
  const out = { ...HEAT_DEFAULTS };
  if (!win) return out;
  try {
    if (!tuneHost(win.location.hostname || '')) return out;
    const p = new URLSearchParams(win.location.search);
    if (p.get('heat') === 'off') for (const k of Object.keys(out)) out[k] = 0;
    for (const k of Object.keys(out)) {
      const v = p.get('heat-' + k);
      if (v !== null && v !== '' && Number.isFinite(Number(v))) out[k] = Math.max(0, Number(v));
    }
  } catch { /* defaults */ }
  return out;
}

/* ---- the phone shell (2026-11-29, handoff-1129/tc-phone-ux direction A, step 1) ----
 * ONE reading of "this is a phone" for the shell and the live budget: a touch-only screen (coarse pointer, no fine
 * pointer, no hover) whose short side is under 600 CSS px, in either orientation. Every iPad (short side 744 and up) and
 * every desktop keeps today's layout exactly. LITE, CAPS and TABLET keep their meaning: this is a third reading beside
 * them. `?phone-shell=1` / `?phone-shell=0` force it, only on the tune hosts below (the live site ignores it). */
export const PHONE_SIDE = 600;
/** Pure: the phone reading from media facts. */
export const phoneReading = ({ coarse = false, fine = false, hover = false, side = Infinity } = {}) =>
  !!coarse && !fine && !hover && Number(side) < PHONE_SIDE;

/** The live budget on a phone: the most alive at one moment (ui/live-budget.js hands out the seats). 0 = no limit.
 *  Each one is tunable as `heat-<name>=<n>` on the tune hosts, like the heat numbers. */
export const BUDGET_DEFAULTS = Object.freeze({
  canvases: 2,        // canvases painting; the rest hold their place hidden and paint again when they get a seat
  anims: 12,          // endless loops (CSS or WAAPI) running; the rest hold still until it is their turn
  videos: 1,          // videos playing; the rest hold their frame
  turnS: 20,          // seconds each ambient effect plays before the next one takes its turn
  seatMs: 1000,       // how often the seats are handed out again
  /* Round nine (owner: "the racing thoughts was still", "i couldnt see the spiral"): the budget is counted in what things
     cost, not in a count of two (ui/live-budget.js planCost). heat-seatCost=0 is the old two-seat rule, to compare. */
  seatCost: 1,        // 1: the cost budget below; 0: the old rule (canvases, anims and videos as plain counts)
  liveMp: 3,          // canvas megapixels painted per frame, all live canvases together (a resting one counts at its rate)
  restEvery: 2,       // a resting 2D canvas (a prop nobody touches, a backdrop) paints every Nth frame
  rotateS: 2,         // when the resting ones do not all fit, they take turns this long, so none stands still longer
  videoMp: 1,         // decoded video megapixels playing at once (a clip's own size, not its size on screen)
  videoTurnS: 6,      // videos past that take turns this long (a video restarting every 2 s would stutter)
  glassBlur: 10,      // the phone cockpit's glass window: backdrop blur in px behind an opened toy (0 = no blur, a plain tint)
  /* Switches to split a dead tab on the phone (crash lane, 2026-11-29); the bench presets set them. */
  ckGlass: 1,         // 0: an opened or grown toy stands with no glass window and no dim behind it (its X stays)
  ckAutoOpen: 1,      // 0: nothing opens by itself; a ready tag waits for a tap, whatever Heads Up says
  ckFitOnce: 0,       // 1: the dock's zoom on an object is written once per fit and then held
  ckTweens: 1,        // 0: the cockpit's tweens (round three) are instant changes
  toyDpr: 2,          // device scale cap for the backing store of a canvas drawn inside an opened or grown toy
  /* Round fifteen (owner on his iPhone: "The button/bubble seems too big"): the main button's size on the phone cockpit
     against round fourteen's (1 = that size), never under BTN_MIN_PX (ui/cockpit-rules.js mainButtonK). */
  btnScale: 0.8,
});

const tune = heatTune();

/** Pure: the shell switch for one page. `query` is the page's search string; it counts only on a tune host. */
export function phoneShellFor({ hostname = '', search = '', media = {} } = {}) {
  if (tuneHost(hostname)) {
    let q = null;
    try { q = new URLSearchParams(search).get('phone-shell'); } catch { /* an odd query changes nothing */ }
    if (q === '1') return true;
    if (q === '0') return false;
  }
  return phoneReading(media);
}
function detectPhone() {
  if (!win) return false;
  try {
    const mm = (s) => !!win.matchMedia?.(s).matches;
    const side = Math.min(win.screen?.width || win.innerWidth, win.screen?.height || win.innerHeight);
    return phoneShellFor({ hostname: win.location.hostname || '', search: win.location.search || '',
      media: { coarse: mm('(pointer: coarse)'), fine: mm('(any-pointer: fine)'), hover: mm('(any-hover: hover)'), side } });
  } catch { return false; }
}
/** Pure: the safari-pinch switch (ui/cockpit-rules.js pinchOwner): always (default), pause or off, on a tune host only. */
export function safariPinchFor({ hostname = '', search = '' } = {}) {
  if (tuneHost(hostname)) {
    let q = null;
    try { q = new URLSearchParams(search).get('safari-pinch'); } catch { /* an odd query changes nothing */ }
    if (q === 'pause' || q === 'off' || q === 'always') return q;
  }
  return 'always';
}
/** This page's safari-pinch mode. */
export const SAFARI_PINCH = (() => { try { return win ? safariPinchFor({ hostname: win.location.hostname || '', search: win.location.search || '' }) : 'always'; } catch { return 'always'; } })();
/** The phone shell is on: the frame (ui/phone-shell.js) and the live budget (ui/live-budget.js). */
export const PHONE_SHELL = detectPhone();
/** Pure: the budget numbers for a page, tuned by `heat-<name>` on a tune host; all zero (no limit) without the shell. */
export function budgetFor({ shell = false, hostname = '', search = '' } = {}) {
  const out = { ...BUDGET_DEFAULTS };
  if (tuneHost(hostname)) {
    try {
      const p = new URLSearchParams(search);
      for (const k of Object.keys(out)) {
        const v = p.get('heat-' + k);
        if (v !== null && v !== '' && Number.isFinite(Number(v))) out[k] = Math.max(0, Number(v));
      }
    } catch { /* defaults */ }
  }
  return Object.freeze(Object.fromEntries(Object.entries(out).map(([k, v]) => [k, shell ? v : 0])));
}
/** The budget in force: the tuned numbers with the shell on, all zero without it. */
export const BUDGET = budgetFor({ shell: PHONE_SHELL, hostname: win?.location?.hostname || '', search: win?.location?.search || '' });

export const TABLET = !!tune.tablet && detectTablet();
export const CAPS = LITE || TABLET;
/** The heat numbers in force: the tuned ones under CAPS, all zero on a desktop. */
export const HEAT = Object.freeze(Object.fromEntries(Object.entries(tune).map(([k, v]) => [k, CAPS ? v : 0])));
/** A fix lever (trailSprites, tapPool, layerFit) on every device: on unless the address turned it off on a tune host. */
export const fixOn = (name) => !!tune[name];

/* ---- the viewport size, read once (hectic-run round, 2026-11-30) ----
 * innerWidth and innerHeight are layout reads: in a frame that has written styles they force a style and layout pass.
 * viewSize() answers the last reading and reads again only after a resize, an orientation change or a visual viewport
 * resize, so a per-frame or per-press caller never forces one. Use it where innerWidth / innerHeight were read. */
let view = null, viewHooked = null;   // null: not tried yet; false: no events here, so it reads each time
const viewStale = () => { view = null; };
export function viewSize() {
  if (!win) return { w: 0, h: 0 };
  if (viewHooked === null) {
    try {
      win.addEventListener('resize', viewStale, { passive: true });
      win.addEventListener('orientationchange', viewStale, { passive: true });
      win.visualViewport?.addEventListener?.('resize', viewStale, { passive: true });
      viewHooked = true;
    } catch { viewHooked = false; }
  }
  if (!view || !viewHooked) view = Object.freeze({ w: win.innerWidth || 0, h: win.innerHeight || 0 });
  return view;
}

/* Runtime lighter mode (desktop host caps.lighter / live setting 'lighter'): never mutates static LITE/CAPS/HEAT/BUDGET. */
let lighter = false;
let shmPaced = false;
export function setLighter(on) { lighter = !!on; }
export function isLighter() { return lighter; }
export function setShmPaced(on) { shmPaced = !!on; }
export function isShmPaced() { return shmPaced || (typeof document !== 'undefined' && !!document.body?.classList?.contains?.('shm-paced')); }

/** Pixel ratio cap for canvases that redraw often. */
export const canvasDpr = (cap = 2) => {
  const w = typeof window !== 'undefined' ? window : win;
  const maxCap = CAPS ? Math.min(cap, 1.5) : lighter ? Math.min(cap, 1) : cap;
  return Math.min(maxCap, w?.devicePixelRatio || 1);
};

/** Milliseconds between repaints of a decorative canvas that runs at `fps` on a desktop. */
export const paintEvery = (fps = 60) => 1000 / (CAPS || lighter ? Math.min(fps, 30) : fps);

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

/* PAGE TILT KEEPS THE SLOTS STILL (owner call 2026-11-30, handoff-1130/tc-beta-perf): Page Tilt turns #world, so an element
 * inside it has an on-screen box that shifts 1 to 4 px about every 2 s (and grows by width x sin of the lean). The slots
 * the phone shell, the cockpit and the pile measure from it (--ps-top, --ps-body, --ck-ups-y, --pile-*) followed it, and
 * each change restyled the whole page about 2.4 times a second. Those slots live inside #world themselves, so they turn
 * with it: they want the box as laid out, before the world's turn. untilt() takes the world's own transform out of a
 * box read inside it (every other transform, a counter's scale say, stays in), so with no tilt it is the same box. */
let tiltAt = { epoch: -1, t: -1, world: null, m: null };
/** The world's current turn as { a, b, c, d, e, f, ox, oy } (origin in viewport px), or null when it has none. */
export function worldTurn(world) {
  if (!world || !win?.getComputedStyle) return null;
  const t = win.performance?.now?.() ?? 0;
  if (tiltAt.world === world && tiltAt.epoch === epoch && t - tiltAt.t < 16) return tiltAt.m;
  let m = null;
  try {
    const cs = win.getComputedStyle(world);
    const tr = cs.transform;
    if (tr && tr !== 'none') {
      const n = /matrix\(([^)]+)\)/.exec(tr)?.[1]?.split(',').map(Number);
      if (n && n.length === 6 && n.every(Number.isFinite) && !(n[0] === 1 && n[1] === 0 && n[2] === 0 && n[3] === 1 && n[4] === 0 && n[5] === 0)) {
        const o = String(cs.transformOrigin || '').split(' ').map(parseFloat);
        m = { a: n[0], b: n[1], c: n[2], d: n[3], e: n[4], f: n[5], ox: (world.offsetLeft || 0) + (o[0] || 0), oy: (world.offsetTop || 0) + (o[1] || 0) };
      }
    }
  } catch { m = null; }
  tiltAt = { epoch, t, world, m };
  return m;
}
/** A box read inside a turned box, put back where it is laid out (pure: tests feed it the turn). */
export function unturn(r, m) {
  if (!r || !m) return r;
  const { a, b, c, d } = m;
  const det = a * d - b * c, adet = Math.abs(a) * Math.abs(d) - Math.abs(b) * Math.abs(c);
  if (!(Math.abs(det) > 0.5 && adet > 0.5)) return r;   // a turn this module does not expect (a quarter turn): as read
  const q = (v) => Math.round(v * 64) / 64;   // layout units, so a value on a half pixel never flips a rounding
  const W = r.width, H = r.height;
  const w = (Math.abs(d) * W - Math.abs(c) * H) / adet, h = (Math.abs(a) * H - Math.abs(b) * W) / adet;
  const px = r.left + W / 2 - m.ox - m.e, py = r.top + H / 2 - m.oy - m.f;
  const cx = m.ox + (d * px - c * py) / det, cy = m.oy + (-b * px + a * py) / det;
  const width = q(Math.max(0, w)), height = q(Math.max(0, h)), left = q(cx - width / 2), top = q(cy - height / 2);
  return { x: left, y: top, left, top, width, height, right: left + width, bottom: top + height };
}
/** The element's box with #world's turn taken out (fresh: getBoundingClientRect, else frameRect). Outside #world, as read. */
export function untilt(el, fresh = true) {
  if (!el) return null;
  return untiltRect(el, fresh ? el.getBoundingClientRect() : frameRect(el));
}
/** The same for a box already read from el. */
export function untiltRect(el, r) {
  const world = el?.closest?.('#world');
  return world && world !== el ? unturn(r, worldTurn(world)) : r;
}
