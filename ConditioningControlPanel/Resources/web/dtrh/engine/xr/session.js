/* ============================================================================
 * session.js - the DtRH headset core (WebXR, Meta Quest browser).
 *
 * Never runs inside the desktop app: scene.js imports this module only when
 * bridge.isHosted is false, and builds the headset only when navigator.xr
 * offers immersive-vr. Carried over from the Chaos tunnel spike (tunnel/xr.js +
 * camera.js at b3be2ad642), which ran on the real headset at 90 fps and whose
 * comfort the owner approved: the rig, the turning rule (engine/fallNav.js
 * placeMount), the in-world fade and vignette ring, the thumbstick speed
 * tuning, the Enter button and the debug object.
 *
 * The contract the other lanes code against (wave 1 brief, "Fixed contract"):
 *
 *   xr.offered            navigator.xr has immersive-vr and the page is not hosted
 *   xr.presenting         live
 *   xr.on(ev, fn)         'start' | 'end' | 'frame' (fn(dt) in seconds); returns an unsubscribe
 *   xr.head               the THREE.PerspectiveCamera three.js moves by the head pose
 *   xr.rig                the Group the head sits in; the fall moves the rig, never the head
 *   xr.headLocked         child of rig, eases after the head (position + yaw, ~0.25 s lag)
 *   xr.rigLocked          child of rig, fixed in the cockpit
 *   xr.addRayTarget(t)    t = { object3D, onRay(evt) }; returns a remove function
 *   xr.speedScale         live fall speed multiplier in the headset (thumbsticks and the picker's fall speed
 *                         slider tune it; wave 9b: a plain number that eases to each new value, never jumps)
 *
 * Added in VR wave 9 (lane H; additive, nothing above changed):
 *
 *   xr.haptic(hand, intensity01, ms)   hand 'left' | 'right' | 'both'; one rate-limited pulse
 *                         (engine/xr/hands/haptics.js: at most about 25 a second per hand, a stronger
 *                         pulse cuts in, intensity 0 stops); does nothing without a session, without
 *                         an actuator or with ?off=haptics. Returns the number of hands that buzzed.
 *   xr.on('button', fn)   fn({ hand, name, pressed, pointerId, ray }), edge events only, name one of
 *                         'grip' | 'a' | 'b' | 'stick' (a / b are the lower / upper face buttons, so X
 *                         and Y on the left hand report as 'a' and 'b'); ray is that controller's world
 *                         ray. The trigger stays the select ray below. A stick press also opens and
 *                         closes the option picker (engine/xr/hands/picker.js); while it is open the
 *                         sticks step the picker and the fall speed is left alone.
 *   xr.hands              { left, right }: a Group each in the rig following that controller's grip
 *                         pose, hidden and at the origin while untracked, userData.speed in m/s
 *                         (userData.tracked, userData.ray as well).
 *   ray events also carry hand ('left' | 'right' | null) beside pointerId.
 *
 * Added for the FYP dome page (dome/core/boot.js; additive, nothing above changed):
 *
 *   installXR({ ..., flicks })   flicks = fn({ hand, dir }) with dir 'up' | 'down' | 'left' | 'right'.
 *                         When given, the sticks are left alone: no fall speed tuning and no speed
 *                         readout; each push of a stick past the threshold reports ONE flick along its
 *                         stronger axis (no repeat while held; it re-arms once the stick comes back).
 *                         The stick press still opens the option picker, and while the picker is open
 *                         no flick is reported. Without the option the game's behaviour is unchanged.
 *
 * Added in VR wave 10 (lane F; additive):
 *
 *   xr.now()              ms on the performance.now() clock that follows the XR frame's own time while
 *                         presenting (the wall clock off a session or with ?off=xrclock); the headset
 *                         payload and veil layers animate on it. The simulation steps by the same frame
 *                         times (core.frameDelta, called by scene.js).
 *   options `rate` (72 | 90, asked through session.updateTargetFrameRate, live) and `sharp`
 *                         (full | soft | softer, the framebuffer scale, at the next session); ?off=rate,
 *                         ?off=sharp. window.__dtrhVR.rate = { supported, asked, got }, .sharp = { choice, scale }.
 *                         A page may hand its own table instead, installXR({ ..., sharp: { scales, fallback } })
 *                         (the FYP dome: '1' | '1.2' | '1.4', 1.2 by default); absent, DtRH's table stands. The
 *                         scale is still set here only, once at each Enter. Pages that share an origin share the
 *                         option's saved value, and the switches only take a saved value that is in the page's own
 *                         choices, so tables with no choice in common never read each other's (each falls back).
 *
 * Added for PC VR (lane PCVR, 2026-12-10; additive): the setup after requestSession goes through start.js
 * (reference space, layer path and framebuffer scale each fall back within the session; a PC browser takes three's
 * XRWebGLLayer path, a standalone headset browser keeps the Layers path first). window.__dtrhVR.xrStart =
 * { space, layer, scale, tries }; a failed start's error carries xrStep ('request' | 'space' | 'layer') and xrAlso.
 *
 * Ray events: every frame each controller (or hand) ray is cast at the visible
 * ray targets, nearest first; the nearest gets onRay({ phase: 'hover', uv,
 * point, distance, pointerId }) and 'leave' when the ray moves off it. On a
 * trigger press the targets under the ray get 'down' nearest first; the first
 * that returns true captures the pointer until its 'up' and the game never sees
 * the press. Otherwise the press goes into the game's own pointer routing as a
 * mouse press at that ray (domPointer.js).
 *
 * The game camera: every system in the engine was built around ONE parentless
 * camera (it reads camera.position / quaternion as world values and projects
 * through it). While presenting, scene.js renders through xr.head, and this
 * module copies the head's world pose and projection onto that game camera
 * each frame after the rig moves, so every system sees the real head without
 * being touched. Uses only APIs the vendored three.js r169 has.
 * ==========================================================================*/
import * as THREE from 'three';
import { createDomPointer } from './domPointer.js';
import { createHands } from './hands/index.js';
import { createStepper } from './hands/input.js';
import { createBeams } from './hands/beam.js';
import { warmScene } from './warm.js';
import * as uiKit from './ui/index.js';
import * as switches from './switches.js';
import { setUpSession, layerMode } from './start.js';

// The fall's own pace is 3.5 units a second calm to 16 hot (engine/director.js), far under the old tunnel's 26,
// whose 0.2..1.5 range and 0.6 default made this game crawl at about 2 a second with steps too small to feel.
// The scale is a multiplier on that pace: each thumbstick step is a clear 15 % and the range runs half to four times (64 a second at the hottest).
// Wave 9b: the default is a calmer 2 (was 2.5; the owner settles the real value with the slider), and the scale is also
// the option picker's "fall speed" slider (switches.js range 'speed', saved on the device, ?opt=speed:1.5), one stop a
// quarter, fifteen stops from half to four times. The ?speed= debug knob still wins over everything when present.
// Wave 10: the default drops to 1.5 (the owner on the live site: "the speed might feel a bit too much"). The device keeps
// a slider value only when the player moved it (switches.setRange saves on the picker's and the thumbstick's steps; a
// session start and the ?speed= knob never write it), so nobody holds the old default without having chosen it: a
// player who never touched the slider gets 1.5, and a value the player chose stays.
// Wave 12 (lane A): the top reaches six times (96 a second at the hottest; a Quest 2 admin played at 4 and "could have
// gone faster"), so the slider runs twenty-three stops from half to six; the default and the saving rule are unchanged.
const SPEED_MIN = 0.5, SPEED_MAX = 6, SPEED_STEP = 1.15, SPEED_DEFAULT = 1.5;
const SPEED_STOP = 0.25;
const SPEED_RANGE = 'speed';
// Every change of the fall speed, from the slider or the thumbstick, eases in on a critically damped spring
// (no overshoot, a new target mid-way carries on without a jolt): a tenth of the change by 0.09 s, two thirds by 0.4 s,
// nine tenths by 0.65 s, and it lands on the value within about 1.5 s. xr.speedScale stays a plain number: it is the eased value, written
// once a frame before the fall moves, so every reader (fallNav, the dust, the vignette) follows the ease for free.
const SPEED_EASE_W = 6;                // rad/s
/**
 * createSpeedEase(start) -> { value, target, aim(v), snap(v), step(dt) }: the fall speed's ease (exported for tests).
 * step(dt) advances the exact critically damped solution, stable for any dt, and lands exactly on the target.
 */
export function createSpeedEase(start = SPEED_DEFAULT, w = SPEED_EASE_W) {
  let x = start, v = 0, to = start;
  return {
    get value() { return x; },
    get target() { return to; },
    get moving() { return x !== to || v !== 0; },
    aim(t) { const n = Number(t); if (Number.isFinite(n)) to = n; },
    snap(t) { const n = Number(t); if (Number.isFinite(n)) { x = to = n; v = 0; } },
    step(dt) {
      if (x === to && v === 0) return x;
      const h = Math.max(0, Number(dt) || 0);
      const e = Math.exp(-w * h);
      const d = x - to;
      const c = v + w * d;
      x = to + (d + c * h) * e;
      v = (v - w * c * h) * e;
      if (Math.abs(x - to) < 2e-3 && Math.abs(v) < 2e-2) { x = to; v = 0; }   // the last thousandth: unfelt
      return x;
    },
  };
}
const speedEase = createSpeedEase(SPEED_DEFAULT);
/** Registers the fall speed slider (once) and returns its live value. */
function speedRange() {
  return switches.range(SPEED_RANGE, { min: SPEED_MIN, max: SPEED_MAX, step: SPEED_STOP, fallback: SPEED_DEFAULT,
    label: 'fall speed' });
}
export const SPEED = Object.freeze({ min: SPEED_MIN, max: SPEED_MAX, fallback: SPEED_DEFAULT, stop: SPEED_STOP });

// ---- wave 12 (lane A): the seat ------------------------------------------------------------------------------
// An admin "felt like i was sitting on top of the centerline of the tunnel, and would have liked to drop myself down
// a bit". Option `seat` (centre as before, low, lower) drops the rig that far along its own down, below the line the
// fall rides. Everything the player reaches or reads rides the rig (the bubble field, the menus, the cards and the
// end card on rigLocked, the HUD on headLocked), so it drops with the view and stays where it was in it; only the
// world (the tunnel, its ribs, the lure and what the spawner sets on the line ahead) is seen from below. A change eases
// in and out over about a second; a new session starts in the chosen seat at once, under the entry fade.
export const SEAT = Object.freeze({ drops: Object.freeze({ centre: 0, low: 0.8, lower: 1.6 }), fallback: 'centre', easeS: 0.35 });
export const SEAT_CHOICES = Object.freeze(Object.keys(SEAT.drops));
/** The drop in metres for a seat choice (unknown: centre). */
export function seatDropM(choice) {
  return Object.prototype.hasOwnProperty.call(SEAT.drops, choice) ? SEAT.drops[choice] : 0;
}

// ---- wave 10 (lane F): a frame rate the game can hold, and the frame clock -----------------------------------
// The real headset measured 69 to 78 frames a second in quiet stretches against its 90 Hz display, so the compositor
// filled the missed frames, which shows as doubling and flicker on anything near or moving. Option `rate` asks the
// session for a rate it can hold (a steady 72 beats a 90 the game misses); option `sharp` is the framebuffer scale,
// which three can only set before a session starts, so a pick made during a session takes effect at the next one.
// ?off=rate leaves the device's own rate, ?off=sharp keeps the scale at 1.0.
export const RATE_CHOICES = Object.freeze(['72', '90']);
export const RATE_FALLBACK = '72';
export const SHARP_SCALE = Object.freeze({ full: 1.0, soft: 0.85, softer: 0.72 });
export const SHARP_FALLBACK = 'soft';

/**
 * chooseFrameRate(supported, want) -> the rate to ask for, or null when the device lists none. The wanted rate when the
 * device offers it; otherwise the highest rate under it (steady beats fast); otherwise the lowest the device has.
 */
export function chooseFrameRate(supported, want) {
  const list = [];
  if (supported && typeof supported.length === 'number') {
    for (let i = 0; i < supported.length; i++) { const n = Number(supported[i]); if (Number.isFinite(n) && n > 0) list.push(n); }
  }
  const w = Number(want);
  if (!list.length || !Number.isFinite(w) || !(w > 0)) return null;
  list.sort((a, b) => a - b);
  const same = list.find((r) => Math.abs(r - w) < 0.5);
  if (same != null) return same;
  let below = null;
  for (const r of list) if (r < w) below = r;
  return below != null ? below : list[0];
}

/**
 * sharpTable(given) -> { scales, fallback }: a page's own `sharp` table when it is a usable one (every scale a
 * finite number above 0, keys lowercased, the fallback one of them, else its first), otherwise DtRH's.
 */
export function sharpTable(given) {
  const kit = { scales: SHARP_SCALE, fallback: SHARP_FALLBACK };
  if (!given || typeof given !== 'object' || !given.scales || typeof given.scales !== 'object') return kit;
  const scales = {};
  for (const [k, v] of Object.entries(given.scales)) {
    const n = Number(v);
    if (Number.isFinite(n) && n > 0) scales[String(k).toLowerCase()] = n;
  }
  const keys = Object.keys(scales);
  if (!keys.length) return kit;
  const fb = String(given.fallback == null ? '' : given.fallback).toLowerCase();
  return { scales: Object.freeze(scales), fallback: keys.includes(fb) ? fb : keys[0] };
}

/** The framebuffer scale of a `sharp` choice (unknown -> the fallback's), in DtRH's table or the one given. */
export function sharpScale(choice, table = null) {
  const t = table || { scales: SHARP_SCALE, fallback: SHARP_FALLBACK };
  const k = String(choice || '').toLowerCase();
  return Object.prototype.hasOwnProperty.call(t.scales, k) ? t.scales[k] : t.scales[t.fallback];
}

/**
 * applyFrameRate(session, { want, off }) -> Promise<{ supported, asked, got }>: read supportedFrameRates, ask for
 * chooseFrameRate(supported, want) through updateTargetFrameRate (unless off), and report what the session runs at.
 * Never throws: a refusal leaves asked as it was asked and got as the session reports.
 */
export async function applyFrameRate(session, { want = RATE_FALLBACK, off = false } = {}) {
  const out = { supported: null, asked: null, got: null };
  if (!session) return out;
  try {
    const s = session.supportedFrameRates;
    if (s && typeof s.length === 'number') out.supported = Array.from(s, (n) => Number(n));
  } catch (e) { out.supported = null; }
  const rateNow = () => { try { const f = session.frameRate; return Number.isFinite(Number(f)) && f != null ? Number(f) : null; } catch (e) { return null; } };
  if (!off) {
    out.asked = chooseFrameRate(out.supported, want);
    if (out.asked != null && typeof session.updateTargetFrameRate === 'function') {
      try { await session.updateTargetFrameRate(out.asked); } catch (e) { out.error = String((e && e.message) || e).slice(0, 120); }
    }
  }
  out.got = rateNow();
  return out;
}

/**
 * createFrameClock({ off, wall }) -> { tick(time, wallDt, presenting), now(), reset() } (exported for tests).
 * tick: the raw delta (seconds) to step the simulation by. While presenting it is the delta between this XR frame's
 * time and the last one's (the display's own clock), so a callback that runs late no longer moves the world by more
 * than the frame it shows; off a session, on the first frame of one, or with off (?off=xrclock) it is the wall clock's.
 * now: milliseconds on the same clock as performance.now(), following the XR frame times while presenting (anchored
 * to the wall clock at the session's first frame, whatever epoch the runtime's times are on), never going backwards.
 */
export function createFrameClock({ off = false, wall = () => (typeof performance !== 'undefined' && performance.now ? performance.now() : Date.now()) } = {}) {
  let last = null, first = 0, base = 0, live = false, mono = -Infinity;
  const isOff = typeof off === 'function' ? off : () => !!off;
  return {
    tick(time, wallDt, presenting) {
      const w = Math.max(0, Number(wallDt) || 0);
      if (!presenting || isOff() || typeof time !== 'number' || !Number.isFinite(time)) { last = null; live = false; return w; }
      if (last == null) { last = first = time; base = wall(); live = true; return w; }
      const d = (time - last) / 1000;
      last = time;
      return d >= 0 ? d : w;
    },
    now() {
      const v = live && last != null ? base + (last - first) : wall();
      if (v > mono) mono = v;
      return mono;
    },
    reset() { last = null; live = false; },
  };
}
const frameClock = createFrameClock({ off: () => switches.familyOff('xrclock') });
const FADE_ENTRY = 0.9;              // s, fade up from black on session start (the spike's curtain timing)
const FADE_CUT = 0.6;                // s, fade up after the fall teleports (a fresh plunge)
const VIG_INNER = 0.52;              // rad from the line of sight where the ring starts (~30 deg)
const VIG_OUTER = 0.96;              // rad where it reaches full strength (~55 deg)
const STICK_ON = 0.6, STICK_OFF = 0.3;      // thumbstick thresholds with hysteresis
const STICK_DELAY = 0.4, STICK_REPEAT = 0.15; // s: one push = one step, holding repeats
const RAY_LEN = 6;                   // m, the thin pointer line on each controller
const HEAD_LAG = 0.25;               // s, time constant of headLocked easing after the head
const SCREEN_DEPTH = 5;              // m along a ray: the point mapped onto the flat screen (about the tube radius)

// ---- the contract object ------------------------------------------------------
const listeners = { start: new Set(), end: new Set(), frame: new Set(), button: new Set() };
const targets = new Set();
let core = null;

const head = new THREE.PerspectiveCamera(70, 1, 0.1, 400);
head.name = 'xr-head';
const rig = new THREE.Group();
rig.name = 'xr-rig';
rig.visible = false;                 // nothing in the rig draws on the flat page
const headLocked = new THREE.Group();
headLocked.name = 'xr-head-locked';
const rigLocked = new THREE.Group();
rigLocked.name = 'xr-rig-locked';
rig.add(head, headLocked, rigLocked);
// the hands (wave 9): empty Groups that follow each controller's grip pose while a session presents
function makeHand(side) {
  const g = new THREE.Group();
  g.name = `xr-hand-${side}`;
  g.visible = false;
  g.userData.speed = 0;
  g.userData.tracked = false;
  g.userData.ray = null;
  rig.add(g);
  return g;
}
const hands = { left: makeHand('left'), right: makeHand('right') };

export const xr = {
  offered: false,
  presenting: false,
  on(event, fn) {
    const set = listeners[event];
    if (!set || typeof fn !== 'function') return () => {};
    set.add(fn);
    return () => set.delete(fn);
  },
  head,
  rig,
  headLocked,
  rigLocked,
  addRayTarget(target) {
    if (!target || !target.object3D || typeof target.onRay !== 'function') return () => {};
    targets.add(target);
    return () => {
      targets.delete(target);
      if (core) core.forget(target);
    };
  },
  speedScale: SPEED_DEFAULT,
  // ---- wave 9 (lane H), additive ----
  hands,
  haptic(hand, intensity01, ms) {
    if (!core || !core.presenting || typeof core.haptic !== 'function') return 0;
    try { return core.haptic(hand, intensity01, ms); } catch (err) { noteError(window.__dtrhVR, err); return 0; }
  },
  // ---- wave 10 (lane F), additive ----
  /** ms on the performance.now() clock, following the XR frame's own time while presenting (createFrameClock). */
  now() { return frameClock.now(); },
  // ---- lane DESCENT-PANIC (2026-12-11), additive ----
  /** Ends the immersive session now (the CCP app's stop): true when one was running and was asked to end. */
  end() {
    if (!core || typeof core.end !== 'function') return false;
    try { return core.end(); } catch (err) { noteError(window.__dtrhVR, err); return false; }
  },
};

function emit(event, arg) {
  for (const fn of listeners[event]) {
    try { fn(arg); } catch (err) { noteError(window.__dtrhVR, err); }
  }
}

// ---- small exported helpers (scene.js) -------------------------------------
export function clampSpeed(v) {
  const n = Number(v);
  if (!isFinite(n)) return null;
  return Math.round(Math.min(SPEED_MAX, Math.max(SPEED_MIN, n)) * 100) / 100;
}

/**
 * URL knobs: speed=0.5..6 (the debug knob: wins over everything; without it the fall speed slider's value, saved on
 * the device, else 1.5), vig=0|1 (default 1), hud=0|1 (debug readout, default 0). speedFromUrl says the knob was there.
 */
export function readKnobs(search) {
  const p = new URLSearchParams(search || '');
  const sp = p.has('speed') ? clampSpeed(p.get('speed')) : null;
  const slid = sp != null ? null : clampSpeed(speedRange());
  return { speed: sp != null ? sp : (slid != null ? slid : SPEED_DEFAULT), speedFromUrl: sp != null,
    vig: p.get('vig') !== '0', hud: p.get('hud') === '1',
    // lane PCVR (start.js): ?xrlayer=layers|base forces three's layer path for a test; absent, the browser decides
    layer: ['layers', 'base'].includes(p.get('xrlayer')) ? p.get('xrlayer') : null };
}

/** The fall speed now, at once (page load, before any session): the knob also moves the slider, unsaved. */
function setSpeedNow(value, fromKnob) {
  const s = clampSpeed(value);
  if (s == null) return;
  speedRange();
  if (fromKnob) switches.setRange(SPEED_RANGE, s, { save: false });
  speedEase.snap(s);
  xr.speedScale = s;
}

/** Resolves true only when immersive-vr can be offered (the caller already knows it is not hosted). */
export function probeHeadset(timeoutMs = 1500) {
  const nx = navigator.xr;
  if (!nx || typeof nx.isSessionSupported !== 'function') return Promise.resolve(false);
  let ask;
  try { ask = Promise.resolve(nx.isSessionSupported('immersive-vr')).then((ok) => ok === true, () => false); }
  catch (_) { return Promise.resolve(false); }
  return Promise.race([ask, new Promise((res) => setTimeout(() => res(false), timeoutMs))]);
}

export function noteError(dbg, err) {
  if (!dbg) return;
  try { dbg.lastError = String((err && (err.message || err.reason || err)) || 'unknown error').slice(0, 300); } catch (_) {}
}

/** window.__dtrhVR (web page only), refreshed once a second, plus page error capture into lastError. */
export function installDebug(knobs) {
  const dbg = {
    offered: false, presenting: false, frames: 0, fps: 0, fpsLow: null,
    speedScale: xr.speedScale, vignette: !!(knobs && knobs.vig), selects: 0, state: null, lastError: null,
  };
  if (knobs) setSpeedNow(knobs.speed, !!knobs.speedFromUrl);
  dbg.speedScale = xr.speedScale;
  dbg.speedTarget = speedEase.target;
  window.__dtrhVR = dbg;
  window.addEventListener('error', (e) => noteError(dbg, e.error || e.message));
  window.addEventListener('unhandledrejection', (e) => noteError(dbg, e.reason));
  const refresh = () => {
    dbg.offered = xr.offered;
    dbg.presenting = xr.presenting;
    dbg.speedScale = xr.speedScale;
    dbg.speedTarget = speedEase.target;
    const h = window.__dtrhHost;
    dbg.state = (h && typeof h.state === 'string') ? h.state : null;
  };
  refresh();
  dbg._timer = setInterval(refresh, 1000);
  return dbg;
}

// ---- in-world comfort stand-ins (the spike's) -------------------------------
const VIG_VERT = `
  varying vec3 vDir;
  void main() {
    vDir = normalize(position);
    gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
  }`;
const VIG_FRAG = `
  precision mediump float;
  varying vec3 vDir;
  uniform float uStrength, uInner, uOuter;
  void main() {
    float ang = acos(clamp(dot(normalize(vDir), vec3(0.0, 0.0, -1.0)), -1.0, 1.0));
    gl_FragColor = vec4(0.0, 0.0, 0.0, smoothstep(uInner, uOuter, ang) * uStrength);
  }`;

/**
 * Build the headset mode. Called by scene.js only when the page is not hosted
 * and xr is offered. Returns the per-frame hooks scene.js drives:
 *   beginFrame(time, rawDt)  first thing in an XR frame (runs the page's queued rAF callbacks)
 *   afterNav(dt)             after the fall moved the rig: head pose, game camera, headLocked, rays
 */
export function installXR({ renderer, scene, camera, nav, canvas, dbg, knobs, getSpeed, onStart, onEnd, flicks, sharp = null, onStartError = null }) {
  if (core) return core;
  const note = (err) => noteError(dbg, err);
  const vigOn = knobs ? !!knobs.vig : true;
  const flickMode = typeof flicks === 'function';   // the dome page: sticks report flicks, the speed is left alone
  const hudOn = knobs ? !!knobs.hud && !flickMode : false;

  renderer.xr.enabled = true;
  head.near = camera.near; head.far = camera.far;
  head.updateProjectionMatrix();
  scene.add(rig);
  xr.offered = true;
  if (dbg) { dbg.offered = true; dbg.vignette = vigOn; }

  let presenting = false;
  let requesting = false;
  const fade = { cur: 1, from: 1, to: 1, t: 0, dur: 0 };
  let vigNow = 0.12;
  const win = { start: 0, frames: 0 };
  let fps = null, fpsLow = null, hudDirty = true;
  const sticks = {};
  let headSnap = true, yawNow = 0;
  const _hf = new THREE.Vector3(), _s = new THREE.Vector3(), _pt = new THREE.Vector3();
  const raycaster = new THREE.Raycaster();

  // ---- head-locked stand-ins: fade, vignette ring, debug readout ----------
  const fadeMesh = new THREE.Mesh(
    new THREE.SphereGeometry(0.25, 16, 12),
    new THREE.MeshBasicMaterial({ color: 0x000000, transparent: true, opacity: 1, side: THREE.BackSide, depthTest: false, depthWrite: false, fog: false }));
  fadeMesh.renderOrder = 1000;
  fadeMesh.frustumCulled = false;
  fadeMesh.visible = false;
  head.add(fadeMesh);

  const vigMesh = new THREE.Mesh(
    new THREE.SphereGeometry(0.3, 32, 16),
    new THREE.ShaderMaterial({
      uniforms: { uStrength: { value: 0 }, uInner: { value: VIG_INNER }, uOuter: { value: VIG_OUTER } },
      vertexShader: VIG_VERT, fragmentShader: VIG_FRAG,
      side: THREE.BackSide, transparent: true, depthTest: false, depthWrite: false,
    }));
  vigMesh.renderOrder = 998;
  vigMesh.frustumCulled = false;
  vigMesh.visible = false;
  head.add(vigMesh);

  const hudCanvas = document.createElement('canvas');
  hudCanvas.width = 384; hudCanvas.height = 132;
  const hudTex = new THREE.CanvasTexture(hudCanvas);
  hudTex.colorSpace = THREE.SRGBColorSpace;
  const hudMesh = new THREE.Mesh(
    new THREE.PlaneGeometry(0.36, 0.124),
    new THREE.MeshBasicMaterial({ map: hudTex, transparent: true, depthTest: false, depthWrite: false, fog: false }));
  hudMesh.position.set(0, -0.22, -0.7);
  hudMesh.rotation.x = 0.3;                 // tilt up toward the eye
  hudMesh.renderOrder = 999;
  hudMesh.frustumCulled = false;
  hudMesh.visible = false;
  head.add(hudMesh);

  // ---- page rAF while presenting ---------------------------------------------
  // The page's own requestAnimationFrame loops (the bubble field integrator, the
  // heartbeat, card and HUD animations in game/) are window rAF, which does not
  // fire during an immersive session. From here on window rAF goes through a thin
  // wrapper: on the flat page it schedules on the real rAF and only remembers the
  // pending callbacks; while presenting it holds them, and the session's frame
  // loop runs them first thing every frame; at session end they go back onto the
  // real rAF, so no loop is lost in either direction. Ids are the wrapper's own.
  const nativeRaf = window.requestAnimationFrame;
  const nativeCaf = window.cancelAnimationFrame;
  const pendingRaf = new Map();     // wrapper id -> { cb, nid } scheduled on the real rAF
  let rafQueue = new Map();         // wrapper id -> cb, held while presenting
  let rafNext = 0x7f000000, rafHeld = false;
  function scheduleNative(id, cb) {
    const rec = { cb, nid: 0 };
    rec.nid = nativeRaf.call(window, (t) => { pendingRaf.delete(id); cb(t); });
    pendingRaf.set(id, rec);
  }
  // A WebXR runtime that is itself a script (a polyfill, an emulator) schedules its
  // session frames on window rAF, so holding window rAF would also hold the session
  // and nothing would ever drain the queue. The pump covers that: while callbacks
  // are held and no session frame has drained them for a quarter second, one real
  // rAF drains them. On a native session the session frame gets there first every
  // frame and the pump never arms, so no callback runs twice.
  let rafDraining = false, rafPump = 0, lastXrDrain = -1e9;
  function armPump() {
    if (!rafHeld || rafPump || performance.now() - lastXrDrain < 250) return;
    rafPump = nativeRaf.call(window, (t) => { rafPump = 0; drainRaf(t, false); });
  }
  function dropPump() {
    if (rafPump) { nativeCaf.call(window, rafPump); rafPump = 0; }
  }
  function wrapRaf(cb) {
    const id = rafNext++;
    if (rafHeld) { rafQueue.set(id, cb); armPump(); } else scheduleNative(id, cb);
    return id;
  }
  function wrapCaf(id) {
    if (rafQueue.delete(id)) return;
    const rec = pendingRaf.get(id);
    if (rec) { pendingRaf.delete(id); nativeCaf.call(window, rec.nid); return; }
    nativeCaf.call(window, id);   // an id the real rAF handed out before the wrapper existed
  }
  window.requestAnimationFrame = wrapRaf;
  window.cancelAnimationFrame = wrapCaf;
  function holdRaf() {
    if (rafHeld) return;
    rafHeld = true;
    for (const [id, rec] of pendingRaf) { nativeCaf.call(window, rec.nid); rafQueue.set(id, rec.cb); }
    pendingRaf.clear();
    lastXrDrain = -1e9;
    armPump();
  }
  function releaseRaf() {
    if (!rafHeld) return;
    rafHeld = false;
    dropPump();
    const q = rafQueue;
    rafQueue = new Map();
    for (const [id, cb] of q) scheduleNative(id, cb);
  }
  function drainRaf(time, fromSession = true) {
    if (rafDraining) return;          // a session frame running inside the pump's own drain
    if (fromSession) { lastXrDrain = performance.now(); dropPump(); }
    if (!rafQueue.size) return;
    const q = rafQueue;
    rafQueue = new Map();
    const t = (typeof time === 'number') ? time : performance.now();
    rafDraining = true;
    try {
      for (const cb of q.values()) {
        try { cb(t); } catch (err) { note(err); console.error(err); }
      }
    } finally { rafDraining = false; }
    if (!fromSession) armPump();      // callbacks that re-registered during the pump's drain
  }

  // ---- pointers ----------------------------------------------------------------
  const dom = createDomPointer({ canvas, onError: note });
  let primary = 0;   // the controller that acts as the page's one mouse (the last one pressed)

  function shownInScene(obj) {
    let o = obj;
    while (o) {
      if (!o.visible) return false;
      if (o === scene) return true;
      o = o.parent;
    }
    return false;
  }
  function shownWithin(obj, root) {
    for (let o = obj; o && o !== root; o = o.parent) if (!o.visible) return false;
    return true;
  }
  function hitTarget(p, t) {
    if (!shownInScene(t.object3D)) return null;
    raycaster.ray.copy(p.ray);
    raycaster.camera = camera;
    let hits;
    try { hits = raycaster.intersectObject(t.object3D, true); } catch (err) { note(err); return null; }
    for (const h of hits) if (shownWithin(h.object, t.object3D)) return h;
    return null;
  }
  function hitTargets(p) {
    const out = [];
    for (const t of targets) {
      const h = hitTarget(p, t);
      if (h) out.push({ target: t, hit: h });
    }
    out.sort((a, b) => a.hit.distance - b.hit.distance);
    return out;
  }
  function callRay(t, phase, hit, p) {
    const evt = {
      phase,
      uv: hit && hit.uv ? hit.uv.clone() : null,
      point: hit ? hit.point.clone() : null,
      distance: hit ? hit.distance : null,
      pointerId: p.i,
      hand: p.hand || null,
    };
    try { return t.onRay(evt) === true; } catch (err) { note(err); return false; }
  }

  function makePointer(i) {
    const c = renderer.xr.getController(i);
    rig.add(c);
    const p = {
      i, c, connected: false, line: null, ray: new THREE.Ray(),
      cam: new THREE.PerspectiveCamera(50, 1, 0.01, camera.far),
      sx: -1, sy: -1, hover: null, captor: null, pressed: false, payload: null,
      src: null, hand: null,
    };
    p.payload = { ray: p.ray, pointerCam: p.cam, pointerId: i };
    p.cam.updateProjectionMatrix();
    c.addEventListener('connected', (e) => {
      p.connected = true;
      const src = e.data;
      p.src = src || null;
      p.hand = src && (src.handedness === 'left' || src.handedness === 'right') ? src.handedness : null;
      if (!src || src.targetRayMode !== 'tracked-pointer' || p.line) return;
      const g = new THREE.BufferGeometry().setFromPoints([new THREE.Vector3(0, 0, 0), new THREE.Vector3(0, 0, -1)]);
      const line = new THREE.Line(g, new THREE.LineBasicMaterial({ color: 0xffffff, transparent: true, opacity: 0.5, fog: false }));
      line.scale.z = RAY_LEN;
      line.frustumCulled = false;
      // Drawn after every overlay panel (HUD 20, voice cards to 32, the picker 40), so the HUD's chips never hide
      // the laser (the owner, wave 10); it still tests depth, so the world's solid things cover it as before.
      line.renderOrder = 45;
      c.add(line);
      p.line = line;
    });
    c.addEventListener('disconnected', () => {
      if (p.pressed) releasePointer(p);
      if (p.hover) { callRay(p.hover, 'leave', null, p); p.hover = null; }
      dom.away(i);
      p.connected = false;
      if (handsCore) handsCore.forget(p.hand);
      p.src = null; p.hand = null;
      if (p.line) { c.remove(p.line); p.line.geometry.dispose(); p.line.material.dispose(); p.line = null; }
    });
    c.addEventListener('selectstart', () => { try { pressPointer(p); } catch (err) { note(err); } });
    c.addEventListener('selectend', () => { try { releasePointer(p); } catch (err) { note(err); } });
    return p;
  }

  function setPrimary(i) {
    if (i === primary) return;
    if (!dom.isDown(primary)) dom.away(primary);
    primary = i;
  }

  function pressPointer(p) {
    if (!presenting || p.pressed) return;
    if (dbg) dbg.selects++;
    p.pressed = true;
    setPrimary(p.i);
    for (const { target, hit } of hitTargets(p)) {
      if (callRay(target, 'down', hit, p)) { p.captor = target; return; }
    }
    dom.move(p.i, p.sx, p.sy, p.payload);   // the cursor arrives at the ray first, as a mouse would
    dom.down(p.i, p.sx, p.sy, p.payload);
  }

  function releasePointer(p) {
    if (!p.pressed) return;
    p.pressed = false;
    if (p.captor) {
      const t = p.captor;
      p.captor = null;
      callRay(t, 'up', hitTarget(p, t), p);
      return;
    }
    dom.up(p.i, p.sx, p.sy, p.payload);
  }

  const pointers = [0, 1].map(makePointer);
  // wave 12: the dome's soft cone beam draws each pointer; the line stays (hidden) as the cast's length
  // merge of wave 12 into the dome line (lane DESCENT-PANIC): the dome page (flicks) draws its own trail beams and hides
  // these rays itself (dome/air/hands.js), so the cone beam is the Descent's only; a second one would double the dome's
  const beams = flickMode ? null : createBeams({ THREE, xr, pointers, maxM: RAY_LEN });
  if (beams) rig.add(beams.mesh);

  // wave 12: the shader programs compiled a few frames in, under the entry fade, so the first e-stim (and every
  // later strike) links nothing mid-run (engine/xr/warm.js); ?off=warm skips it
  const WARM_AFTER_FRAMES = 3;
  const warmOff = switches.familyOff('warm');
  let warmLeft = -1, warmed = null;

  // ---- hands (wave 9): buttons, grip poses, haptics, the option picker ----
  const handsCore = createHands({ THREE, renderer, xr, pointers, kit: uiKit, switches, note,
    emit: (e) => emit('button', e) });

  function updatePointers() {
    if (!pointers[primary].connected) {
      const other = pointers.find((q) => q.connected);
      if (other) setPrimary(other.i);
    }
    const w = window.innerWidth, h = window.innerHeight;
    for (const p of pointers) {
      if (!p.connected) continue;
      raycaster.setFromXRController(p.c);
      p.ray.copy(raycaster.ray);
      p.c.matrixWorld.decompose(p.cam.position, p.cam.quaternion, _s);
      p.cam.updateMatrixWorld(true);
      // where this ray sits on the flat screen: a point SCREEN_DEPTH along it, through the head
      _pt.copy(p.ray.origin).addScaledVector(p.ray.direction, SCREEN_DEPTH).project(camera);
      if (_pt.z > -1 && _pt.z < 1) { p.sx = (_pt.x + 1) * 0.5 * w; p.sy = (1 - _pt.y) * 0.5 * h; }
      else { p.sx = -1; p.sy = -1; }   // behind the view: off screen

      let lineLen = RAY_LEN;
      if (p.captor) {
        const hit = hitTarget(p, p.captor);
        if (hit) { callRay(p.captor, 'hover', hit, p); lineLen = hit.distance; }
      } else {
        const top = hitTargets(p)[0] || null;
        if (p.hover && (!top || top.target !== p.hover)) { callRay(p.hover, 'leave', null, p); p.hover = null; }
        if (top) { p.hover = top.target; callRay(top.target, 'hover', top.hit, p); lineLen = top.hit.distance; }
      }
      if (p.line) p.line.scale.z = Math.max(0.05, Math.min(RAY_LEN, lineLen));

      // the game sees the active ray as its mouse; a ray resting on an in-world panel is not over the game
      const domDown = dom.isDown(p.i);
      if (p.i === primary || domDown) {
        if (!domDown && (p.captor || p.hover)) dom.away(p.i);
        else dom.move(p.i, p.sx, p.sy, p.payload);
      }
    }
  }

  // ---- Enter button (hand-written; no VRButton.js) ------------------------------
  // Built here rather than in index.html so the page inside the app carries no new
  // DOM at all (rule zero); a static #enter-vr, if one is ever added, is reused.
  const ownButton = !document.getElementById('enter-vr');
  const button = document.getElementById('enter-vr') || document.createElement('button');
  button.hidden = false;
  button.id = 'enter-vr';
  button.type = 'button';
  button.textContent = 'Enter VR';
  button.style.cssText = 'position:fixed;left:50%;bottom:24px;transform:translateX(-50%);z-index:60;'
    + 'padding:12px 22px;font:600 16px system-ui,sans-serif;color:#fff;background:rgba(20,12,28,.78);'
    + 'border:1px solid rgba(255,255,255,.5);border-radius:8px;cursor:pointer;pointer-events:auto';
  button.addEventListener('pointerdown', (e) => e.stopPropagation());   // not a game press
  // Drop focus after the press: a focused button takes Enter and Space as clicks, and the
  // game uses both keys to advance a line, which would end the session it had just started.
  button.addEventListener('click', (e) => { e.stopPropagation(); try { button.blur(); } catch (_) {} toggle(); });
  if (ownButton) document.body.appendChild(button);

  async function toggle() {
    const cur = renderer.xr.getSession();
    if (cur) {
      try { await cur.end(); } catch (err) { note(err); }
      return;
    }
    if (requesting) return;
    requesting = true;
    let session = null, step = 'request';
    try {
      // requestSession runs before any await so it stays inside the click gesture
      session = await navigator.xr.requestSession('immersive-vr', { optionalFeatures: ['local-floor', 'hand-tracking'] });
      if (typeof renderer.xr.setFoveation === 'function') renderer.xr.setFoveation(1);
      const scale = setSharp();   // the framebuffer scale: three reads it when setSession makes the layer
      // lane PCVR (start.js): 'local' puts the origin at the head, i.e. on the tube centreline; the space, the layer
      // path and the scale each fall back where a PC runtime refuses them, all within this one session
      const got = await setUpSession({ renderer, session, want: 'local', scale, onStep: (s) => { step = s; },
        mode: layerMode(navigator.userAgent, knobs && knobs.layer) });
      if (dbg) dbg.xrStart = got;
    } catch (err) {
      try { if (err && typeof err === 'object' && !err.xrStep) err.xrStep = step; } catch (_) {}
      note(err);
      // dome wave 10 (additive): a page that passes onStartError hears the failed start, with the session if one was
      // granted (null when requestSession itself refused); without it nothing here changes
      if (typeof onStartError === 'function') { try { onStartError(err, session); } catch (_) {} }
      if (session) { try { await session.end(); } catch (_) {} }
    } finally {
      requesting = false;
    }
  }

  // ---- fade -------------------------------------------------------------------
  function startFade(from, to, dur) {
    fade.cur = from; fade.from = from; fade.to = to; fade.t = 0; fade.dur = dur;
    if (!(dur > 0)) { fade.cur = fade.from = to; }
  }
  function stepFade(dt) {
    if (fade.cur === fade.to && fade.from === fade.to) return;
    if (!(fade.dur > 0)) { fade.cur = fade.from = fade.to; return; }
    fade.t = Math.min(fade.dur, fade.t + dt);
    const u = fade.t / fade.dur;
    fade.cur = fade.from + (fade.to - fade.from) * (u * u * (3 - 2 * u));   // close to the CSS 'ease' curve
    if (fade.t >= fade.dur) { fade.cur = fade.from = fade.to; }
  }

  // ---- thumbstick speed tuning (the spike's) -------------------------------------
  // The dome page's flicks: one stepper per hand and axis, no repeat while held (delay Infinity), re-armed
  // under STICK_OFF. A push reports along its stronger axis only, so a diagonal is one flick, not two.
  const flickSteps = {};
  function pollFlicks(session, dt) {
    const claimed = handsCore.stickClaimed();
    for (const src of session.inputSources) {
      const gp = src.gamepad;
      if (!gp || !gp.axes || !gp.axes.length) continue;
      const hand = src.handedness === 'left' || src.handedness === 'right' ? src.handedness : null;
      if (!hand) continue;
      const ax = gp.axes.length >= 4 ? 2 : 0;
      const x = +gp.axes[ax] || 0, y = +gp.axes[ax + 1] || 0;
      const st = flickSteps[hand] || (flickSteps[hand] = {
        x: createStepper({ on: STICK_ON, off: STICK_OFF, delay: Infinity }),
        y: createStepper({ on: STICK_ON, off: STICK_OFF, delay: Infinity }),
        held: false,
      });
      if (claimed) { st.held = true; continue; }
      if (st.held) {   // a stick still pushed when the picker closes must come back to the middle first
        if (Math.abs(x) >= STICK_OFF || Math.abs(y) >= STICK_OFF) continue;
        st.held = false; st.x.reset(); st.y.reset();
      }
      const sx = st.x.step(x, dt), sy = st.y.step(y, dt);
      let dir = null;
      if (sx !== 0 && Math.abs(x) >= Math.abs(y)) dir = sx > 0 ? 'right' : 'left';
      else if (sy !== 0 && Math.abs(y) > Math.abs(x)) dir = sy > 0 ? 'down' : 'up';   // forward is negative y
      if (dir) { try { flicks({ hand, dir }); } catch (err) { note(err); } }
    }
  }

  function pollSticks(dt) {
    const session = renderer.xr.getSession();
    if (!session) return;
    if (flickMode) { pollFlicks(session, dt); return; }
    const claimed = handsCore.stickClaimed();   // the option picker owns the sticks while it is open
    for (const src of session.inputSources) {
      const gp = src.gamepad;
      if (!gp || !gp.axes || !gp.axes.length) continue;
      const y = gp.axes.length >= 4 ? gp.axes[3] : (gp.axes[1] || 0);
      const key = src.handedness || 'none';
      const st = sticks[key] || (sticks[key] = { dir: 0, t: 0 });
      if (claimed) {
        // no speed change while the picker is open, and a stick still pushed when it closes must come
        // back to the middle before it changes the speed again (no repeat, no fresh step)
        st.dir = y <= -STICK_OFF ? 1 : (y >= STICK_OFF ? -1 : 0);
        st.t = Infinity;
        continue;
      }
      let dir = st.dir;
      if (y <= -STICK_ON) dir = 1;          // push forward = faster
      else if (y >= STICK_ON) dir = -1;     // pull back = slower
      else if (Math.abs(y) < STICK_OFF || Math.sign(-y) !== st.dir) dir = 0;
      if (dir !== st.dir) {
        st.dir = dir;
        if (dir !== 0) { stepSpeed(dir); st.t = STICK_DELAY; }
      } else if (dir !== 0) {
        st.t -= dt;
        if (st.t <= 0) { stepSpeed(dir); st.t = STICK_REPEAT; }
      }
    }
  }
  // the closed-panel stick steps from where the speed is heading (not from the eased value, which lags), and writes the
  // slider's saved value; the slider's listener below aims the ease, so both doors change the fall the same way
  function stepSpeed(dir) {
    const cur = speedEase.target;
    const next = clampSpeed(dir > 0 ? cur * SPEED_STEP : cur / SPEED_STEP);
    if (switches.setRange(SPEED_RANGE, next) == null) aimSpeed(next);
  }
  function aimSpeed(v) {
    const s = clampSpeed(v);
    if (s == null) return;
    speedEase.aim(s);
    if (dbg) dbg.speedTarget = s;
    hudDirty = true;
  }
  function easeSpeed(dt) {
    if (!speedEase.moving) return;
    xr.speedScale = Math.min(SPEED_MAX, Math.max(SPEED_MIN, speedEase.step(dt)));
    hudDirty = true;
  }
  speedRange();
  const offSpeed = switches.onRange(SPEED_RANGE, (v) => aimSpeed(v));

  // ---- wave 10: the frame rate and the framebuffer scale -----------------------------
  const rateOff = switches.familyOff('rate'), sharpOff = switches.familyOff('sharp');
  if (!rateOff) switches.option('rate', RATE_CHOICES, RATE_FALLBACK, { label: 'frame rate' });
  const sharpT = sharpTable(sharp);   // the page's own table, or DtRH's
  if (!sharpOff) switches.option('sharp', Object.keys(sharpT.scales), sharpT.fallback, { label: 'sharpness, next session' });

  // ---- wave 12: the seat (see SEAT): taken off before the fall moves the rig, put back after ----
  // the seat is the fall's; the dome page (flicks) keeps its rig where its own code puts it, with no seat row
  if (!flickMode) switches.option('seat', SEAT_CHOICES, SEAT.fallback, { label: 'seat' });
  const seatEase = createSpeedEase(0);   // the same critically damped ease as the speed, in metres
  const seatApplied = new THREE.Vector3();
  const seatWant = () => (flickMode ? 0 : seatDropM(switches.optionValue('seat')));
  function seatLift() { rig.position.sub(seatApplied); seatApplied.set(0, 0, 0); }
  function seatDrop(dt) {
    seatEase.aim(seatWant());
    const d = seatEase.step(dt);
    if (!(d > 0)) return;
    seatApplied.set(0, -d, 0).applyQuaternion(rig.quaternion);
    rig.position.add(seatApplied);
  }
  if (dbg) dbg.seat = () => ({ choice: switches.optionValue('seat'), dropM: seatEase.value, want: seatWant() });
  const rateState = { supported: null, asked: null, got: null };
  if (dbg) dbg.rate = rateState;
  function publishRate(r) {
    Object.assign(rateState, r);
    if (dbg) dbg.rate = rateState;
  }
  function askRate(session) {
    const want = Number(switches.optionValue('rate') || RATE_FALLBACK);
    applyFrameRate(session, { want, off: rateOff })
      .then((r) => { if (renderer.xr.getSession() === session) publishRate(r); })
      .catch(note);
  }
  const offRate = rateOff ? () => {} : switches.onOption('rate', () => {
    const s = renderer.xr.getSession();
    if (s && presenting) askRate(s);   // live: the session changes its rate at once
  });
  function onRateChange(e) {
    const s = e && e.session;
    try { if (s && s.frameRate != null) rateState.got = Number(s.frameRate); } catch (_) {}
  }
  function setSharp() {
    const choice = sharpOff ? null : switches.optionValue('sharp');
    const scale = sharpOff ? 1.0 : sharpScale(choice, sharpT);
    try { if (typeof renderer.xr.setFramebufferScaleFactor === 'function') renderer.xr.setFramebufferScaleFactor(scale); } catch (err) { note(err); }
    if (dbg) dbg.sharp = { choice, scale };
    return scale;
  }

  function drawHud() {
    hudDirty = false;
    const g = hudCanvas.getContext('2d');
    g.clearRect(0, 0, hudCanvas.width, hudCanvas.height);
    g.fillStyle = 'rgba(0,0,0,0.6)';
    g.fillRect(0, 0, hudCanvas.width, hudCanvas.height);
    g.fillStyle = '#ffffff';
    g.font = '26px monospace';
    g.textBaseline = 'top';
    const f = fps != null ? fps.toFixed(1) : '-';
    const low = fpsLow != null ? fpsLow.toFixed(1) : '-';
    g.fillText(`fps ${f}  low ${low}`, 12, 12);
    const ups = ((getSpeed ? getSpeed() : 0) * xr.speedScale).toFixed(1);
    g.fillText(`speed ${xr.speedScale.toFixed(2)}  ${ups} u/s`, 12, 52);
    g.fillText(`state ${(dbg && dbg.state) || '-'}`, 12, 92);
    hudTex.needsUpdate = true;
  }

  // ---- session lifecycle ----------------------------------------------------------
  function onSessionStart() {
    presenting = true;
    xr.presenting = true;
    rig.visible = true;
    holdRaf();
    head.position.set(0, 0, 0);
    head.quaternion.identity();
    // a new session starts at the slider's value (saved on the device, or the ?speed= knob), at once under the entry fade
    setSpeedNow(switches.rangeValue(SPEED_RANGE), false);
    seatApplied.set(0, 0, 0);
    seatEase.snap(seatWant());   // wave 12: the chosen seat at once, under the entry fade
    nav.mount(rig, {
      speedScale: () => xr.speedScale,
      onCut: () => startFade(1, 0, FADE_CUT),   // a fresh plunge teleports the fall: cut under black, fade up
    });
    headSnap = true;
    for (const k of Object.keys(sticks)) delete sticks[k];
    for (const k of Object.keys(flickSteps)) delete flickSteps[k];
    win.start = 0; win.frames = 0; fps = null; fpsLow = null;
    startFade(1, 0, FADE_ENTRY);
    warmLeft = warmOff ? -1 : WARM_AFTER_FRAMES;
    fadeMesh.visible = true;
    vigMesh.visible = vigOn;
    hudMesh.visible = hudOn;
    hudDirty = true;
    button.textContent = 'Exit VR';
    frameClock.reset();
    const live = renderer.xr.getSession();
    if (live) {
      try { live.addEventListener('frameratechange', onRateChange); } catch (_) {}
      askRate(live);
    }
    if (dbg) { dbg.presenting = true; dbg.fps = 0; dbg.fpsLow = null; dbg.speedScale = xr.speedScale; }
    try { if (onStart) onStart(); } catch (err) { note(err); }
    emit('start');
  }

  function onSessionEnd() {
    presenting = false;
    seatLift();
    warmLeft = -1;
    if (warmed) { try { warmed.release(); } catch (err) { note(err); } warmed = null; }
    xr.presenting = false;
    for (const p of pointers) {
      if (p.captor) { const t = p.captor; p.captor = null; callRay(t, 'up', null, p); }
      if (p.hover) { callRay(p.hover, 'leave', null, p); p.hover = null; }
      p.pressed = false;
    }
    dom.releaseAll();
    try { handsCore.end(); } catch (err) { note(err); }
    nav.mount(null);
    frameClock.reset();
    rig.visible = false;
    fadeMesh.visible = false; vigMesh.visible = false; hudMesh.visible = false;
    releaseRaf();
    button.textContent = 'Enter VR';
    if (dbg) { dbg.presenting = false; dbg.speedScale = xr.speedScale; }
    try { if (onEnd) onEnd(); } catch (err) { note(err); }
    emit('end');
  }

  const onXrStart = () => { try { onSessionStart(); } catch (err) { note(err); } };
  const onXrEnd = () => { try { onSessionEnd(); } catch (err) { note(err); } };
  renderer.xr.addEventListener('sessionstart', onXrStart);
  renderer.xr.addEventListener('sessionend', onXrEnd);

  // ---- per frame ---------------------------------------------------------------------
  function beginFrame(time, rawDt) {
    if (!presenting) return;
    const dt = Math.min(rawDt || 0, 0.05);
    drainRaf(time);
    stepFade(dt);
    seatLift();   // wave 12: the fall places the rig on its line; the seat goes back on in afterNav
    try { handsCore.poll(dt); } catch (err) { note(err); }   // button edges and the picker, before the speed stick
    pollSticks(dt);
    easeSpeed(dt);

    // comfort ring strength follows the speed actually travelled (the spike's formula)
    const travelled = (getSpeed ? getSpeed() : 0) * xr.speedScale;
    const target = 0.12 + 0.55 * Math.min(1, Math.max(0, (travelled - 12) / 60));
    vigNow += (target - vigNow) * (1 - Math.exp(-4 * dt));
    vigMesh.material.uniforms.uStrength.value = vigNow;
    fadeMesh.material.opacity = fade.cur;
    fadeMesh.visible = fade.cur > 0.002;

    // frame stats: fps = mean over the last full second, fpsLow = slowest second this session
    const now = performance.now();
    if (dbg) dbg.frames++;
    if (!win.start) win.start = now;
    win.frames++;
    const el = now - win.start;
    if (el >= 1000) {
      fps = Math.round((win.frames * 1000 / el) * 10) / 10;
      fpsLow = fpsLow == null ? fps : Math.min(fpsLow, fps);
      if (dbg) { dbg.fps = fps; dbg.fpsLow = fpsLow; }
      win.start = now; win.frames = 0;
      hudDirty = true;
    }
    if (hudOn && hudDirty) drawHud();
  }

  function afterNav(dt) {
    if (!presenting) return;
    seatLift();
    seatDrop(dt);   // wave 12: the seat, below the line the fall just placed the rig on
    // the head pose for this frame, inside the rig the fall just moved
    rig.updateMatrixWorld(true);
    renderer.xr.updateCamera(head);
    // the engine's camera becomes the head in world space (pose + projection)
    head.matrixWorld.decompose(camera.position, camera.quaternion, _s);
    camera.updateMatrixWorld(true);
    camera.projectionMatrix.copy(head.projectionMatrix);
    camera.projectionMatrixInverse.copy(head.projectionMatrixInverse);

    // headLocked: eased position + yaw after the head (rig space), never glued to the face
    const k = headSnap ? 1 : 1 - Math.exp(-Math.max(0, dt) / HEAD_LAG);
    headLocked.position.lerp(head.position, k);
    _hf.set(0, 0, -1).applyQuaternion(head.quaternion);
    if (_hf.x * _hf.x + _hf.z * _hf.z > 0.01 || headSnap) {
      const want = Math.atan2(-_hf.x, -_hf.z);
      let d = want - yawNow;
      d = Math.atan2(Math.sin(d), Math.cos(d));   // shortest way round
      yawNow += d * k;
    }
    headLocked.rotation.set(0, yawNow, 0);
    headSnap = false;

    emit('frame', dt);
    if (warmLeft > 0 && --warmLeft === 0) {
      warmLeft = -1;
      try {
        warmed = warmScene({ THREE, renderer, scene, camera });
        if (dbg) dbg.warm = { compiled: warmed.compiled, materials: warmed.materials, programsBefore: warmed.programsBefore,
          programsAfter: warmed.programsAfter, ms: warmed.ms };
      } catch (err) { note(err); }
    }
    rig.updateMatrixWorld(true);   // panels the frame listeners moved, before the rays look at them
    updatePointers();
    if (beams) { try { beams.update(); } catch (err) { note(err); } }
    try { handsCore.track(dt, performance.now()); } catch (err) { note(err); }
  }

  function forget(t) {
    for (const p of pointers) {
      if (p.hover === t) p.hover = null;
      if (p.captor === t) p.captor = null;
    }
  }

  function dispose() {
    const s = renderer.xr.getSession();
    if (s) { try { s.end(); } catch (_) {} }
    if (presenting) onXrEnd();
    releaseRaf();
    window.requestAnimationFrame = nativeRaf;
    window.cancelAnimationFrame = nativeCaf;
    renderer.xr.removeEventListener('sessionstart', onXrStart);
    renderer.xr.removeEventListener('sessionend', onXrEnd);
    offSpeed();
    offRate();
    try { if (ownButton) button.remove(); else button.hidden = true; } catch (_) {}
    if (beams) { try { beams.dispose(); } catch (_) {} }
    scene.remove(rig);
    hudTex.dispose();
    core = null;
  }

  /** The raw delta (s) the simulation steps by this frame: the XR frame times' while presenting (createFrameClock). */
  function frameDelta(time, wallDt) { return frameClock.tick(time, wallDt, presenting); }

  core = {
    get presenting() { return presenting; },
    head,
    beginFrame,
    frameDelta,
    afterNav,
    forget,
    dispose,
    haptic: (hand, intensity01, ms) => handsCore.haptic(hand, intensity01, ms),
    hands: handsCore,
    // lane DESCENT-PANIC: xr.end(), the session.end() of the session three holds (the sessionend event runs onXrEnd)
    end() {
      const s = renderer.xr.getSession();
      if (!s) return false;
      const p = s.end();
      if (p && typeof p.catch === 'function') p.catch((err) => noteError(window.__dtrhVR, err));
      return true;
    },
  };
  return core;
}
