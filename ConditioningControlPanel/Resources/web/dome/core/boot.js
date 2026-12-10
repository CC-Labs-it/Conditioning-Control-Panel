/* ============================================================================
 * dome/core/boot.js - the renderer, the scene, the world group and the DtRH
 * headset session for the FYP dome (lane A, point 1).
 *
 * The session is DtRH's own engine/xr/session.js, installed with a stand-in
 * `nav` (no fall: mount is a no-op and the speed is always 0) and with its
 * `flicks` option, so the thumbsticks never tune a fall speed and each push of
 * a stick arrives here as one flick. Flicks and button edges are passed on as
 * dome.emit('stick', ...) and dome.emit('button', ...); the stick press keeps
 * opening the option picker (engine/xr/hands/picker.js).
 *
 * The world group: origin on the floor under the player, +Y up, metres. The
 * session's 'local' space puts its origin at the head, so the world sits
 * ROOM.centreY below it, and the tilt turns it about the head (the dome's
 * centre) rather than about the floor. A tilt is never seen as a rotation: the
 * view dips to dark, the world turns while it is dark, and the view comes back.
 * On 'surface' the view fades to dark over SURFACE_S and the session ends.
 *
 * The turn (wave 2, core/turn.js): looking past a dead zone to one side, or the
 * left stick pushed left or right, turns the world group slowly about its own
 * pole inside the tilt (never the rig, which carries the body: the head, the
 * hands, the menu, the payload anchor and the listener). The left stick's left
 * and right flicks stop here and never reach the swap, unless the left hand
 * holds the menu. Option `turn` (off, slow, faster; default slow) is the gaze
 * turn; the stick turn is always on. Every change is told as dome 'turn'
 * { yaw, rate, by }, yaw in radians, positive to the left; the world turns -yaw.
 *
 * The framebuffer scale (wave 5, the option clash settled): DtRH's session
 * (engine/xr/session.js, wave 10) registers the option `sharp` and sets the
 * scale once, at each Enter, just before three makes the layer, so a pick made
 * in the headset takes effect on the next Enter. The dome no longer registers
 * or applies anything itself; it hands the kit its own table (SHARP below: 1,
 * 1.2, 1.4, default 1.2, the dome's since wave 1, because the owner finds the
 * pictures grainy below that), so a choice he stored before still counts.
 * DtRH's table (full, soft, softer) shares no choice with it, and the switches
 * only take a saved value that is in the page's own choices, so a value saved
 * by one page is never read as the other's: each falls back to its default.
 *
 * The clear colour (wave 5) is the preset palette's `ink`, eased over
 * CLEAR_EASE_S on every 'preset' (set at once on the first). The hold
 * (setHold) keeps the dome dark behind the niche card: the dip's sphere at a
 * held level, eased over HOLD_EASE_S, under whatever the dip itself does.
 *
 * Wave 6 (lane FRAMES), steady frames: while presenting the loop steps by the
 * XR frame times (core/frames.js stepOf, the kit's frameDelta), so the turn,
 * the tiles and the air move by exactly the frame the display shows, and the
 * kit's xr.now() follows the same clock. The kit asks the session for the
 * `rate` option's rate (72 unless picked otherwise). The frame meter
 * (core/frames.js) times every frame and books the texture uploads, mipmaps
 * and program links the WebGL context sees; frames() answers it, numbers only.
 *
 * Lane PCVR (2026-12-10): the headset is asked for before the renderer is made, and with one offered the WebGL
 * context is born XR compatible (xrContext below), so three's setSession never calls makeXRCompatible, which may lose
 * and move the context to the headset's GPU in the middle of a start on a PC with two GPUs. The kit's start
 * (dtrh/engine/xr/start.js) falls back where a PC runtime refuses; a failed start shows on the flat page
 * (core/startError.js) and is handed to onStartRecord listeners (the house's frame log); xrInfo().start says which
 * path a session took.
 *
 * URL knobs: depth=<0..1> start depth (the arc still runs), vig=1 the session's
 * comfort ring (off by default: nothing here moves the player), off=<family>,
 * opt=<name>:<choice> (engine/xr/switches.js), videos=<n> (dome/feed/media.js).
 * ==========================================================================*/

import * as THREE from 'three';
import * as session from '../../dtrh/engine/xr/session.js';
import * as switches from '../../dtrh/engine/xr/switches.js';
import * as kit from '../../dtrh/engine/xr/ui/index.js';
import { installXrCredit } from '../../dtrh/engine/xr/credit.js';
import { mountCensus, displayHz } from '../../dtrh/engine/xr/census.js';
import { createDome } from './state.js';
import { worldPlacement, createDip } from './dip.js';
import { createTurn, flickPasses, worldEuler, TURN_CHOICES, TURN_DEFAULT, turnPlan, flickStep, STEP } from './turn.js';
import { installMotion, lowShare } from './motion.js';
import { paletteFor, hexNumber, DEFAULT_PALETTE_ID, createColourEase } from './palette.js';
import { SHARP } from './sharp.js';
import { stepOf, createFrameMeter, instrumentGl, createGpuTimer } from './frames.js';
import { createInputResync } from './inputResync.js';
import { createHostWatch } from './host.js';
import { installStartError } from './startError.js';
import { domeHost } from './webhost.js';
import { installDomeRays } from './rays.js';

export const CLEAR_EASE_S = 1;
export const HOLD_EASE_S = 1;
const CLEAR = hexNumber(paletteFor(DEFAULT_PALETTE_ID).ink);   // 0x140a18, the dome's dark before presets

/** The attributes three r169 asks for with the renderer's options below, plus xrCompatible (lane PCVR). */
export const XR_CONTEXT = Object.freeze({ alpha: true, depth: true, stencil: false, antialias: true, premultipliedAlpha: true,
  preserveDrawingBuffer: false, powerPreference: 'high-performance', failIfMajorPerformanceCaveat: false, xrCompatible: true });
/**
 * Lane PCVR: with a headset offered, make the canvas's WebGL2 context XR compatible before three asks for it (three
 * then gets this same context back and skips makeXRCompatible at Enter VR). Without one, or if it fails, nothing is
 * made and three makes its own as before. Returns the context or null.
 */
export function xrContext(canvas, offered) {
  if (!offered || !canvas || typeof canvas.getContext !== 'function') return null;
  try { return canvas.getContext('webgl2', XR_CONTEXT) || null; } catch (e) { return null; }
}

/** Lane PCVR: which path the last session took (labels and a count only), for the frame log. */
export function startPath(st, gl) {
  let compat = null;
  try { const a = gl && gl.getContextAttributes ? gl.getContextAttributes() : null; compat = a ? a.xrCompatible === true : null; } catch (e) { compat = null; }
  if (!st) return { xrContext: compat };
  return { space: st.space || null, layer: st.layer || null, scale: Number.isFinite(Number(st.scale)) ? Number(st.scale) : null,
    fallbacks: Array.isArray(st.tries) ? st.tries.length : 0, xrContext: compat };
}

export async function boot({ canvas, search = (typeof location !== 'undefined' ? location.search : '') } = {}) {
  const params = new URLSearchParams(search || '');
  const startDepth = params.has('depth') ? Math.max(0, Math.min(1, Number(params.get('depth')) || 0)) : undefined;

  const offered = await session.probeHeadset();   // lane PCVR: asked first, so the context below can be born XR compatible
  xrContext(canvas, offered);
  const renderer = new THREE.WebGLRenderer({ canvas, antialias: true, alpha: false, powerPreference: 'high-performance' });
  renderer.setPixelRatio(Math.min(2, window.devicePixelRatio || 1));
  renderer.setSize(window.innerWidth, window.innerHeight, false);
  renderer.outputColorSpace = THREE.SRGBColorSpace;
  renderer.setClearColor(CLEAR, 1);

  const scene = new THREE.Scene();
  scene.name = 'dome-scene';
  const camera = new THREE.PerspectiveCamera(75, window.innerWidth / Math.max(1, window.innerHeight), 0.05, 60);
  camera.name = 'dome-flat-camera';
  scene.add(camera);

  const world = new THREE.Group();
  world.name = 'dome-world';
  scene.add(world);
  // The tilt in place (it changes only at the dark of its dip) and the turn (core/turn.js): the world group turns
  // about its own pole inside the tilt, Rx(tilt) * Ry(-yaw), so the head stays at the dome's centre for any pair.
  const turn = createTurn();
  let appliedTilt = 0;
  const _eu = { x: 0, y: 0, z: 0 };
  const placeWorld = (rad) => {
    if (rad != null) appliedTilt = rad;
    const p = worldPlacement(appliedTilt);
    worldEuler(appliedTilt, turn.yaw, _eu);
    world.rotation.set(_eu.x, _eu.y, _eu.z, 'XYZ');
    world.position.set(0, p.y, p.z);
    world.updateMatrixWorld(true);
  };
  placeWorld(0);

  const dome = createDome(startDepth != null ? { depth: startDepth } : {});
  // wave 6 (lane MOTION): the one motion setting (core/motion.js), set before any lane mounts; it sets the shared level
  const motion = installMotion({ dome, search });

  // ---- the session ------------------------------------------------------------------
  const knobs = session.readKnobs(search);
  knobs.vig = params.get('vig') === '1';
  knobs.hud = false;
  const dbg = session.installDebug(knobs);
  const xr = session.xr;
  let core = null;
  const nav = { mount() {}, getSpeed: () => 0, getDepth: () => 0 };   // the stand-in: the dome never falls
  // the clear colour follows the preset's ink (wave 5); `sharp` is the kit session's alone (see the top comment)
  const clear = createColourEase(CLEAR, CLEAR_EASE_S);
  const offs = [];
  offs.push(dome.on('preset', (p, meta) => {
    const ink = p && p.palette && p.palette.ink ? hexNumber(p.palette.ink) : CLEAR;
    clear.set(ink, !!(meta && meta.first));
    renderer.setClearColor(clear.value, 1);
  }));
  // wave 10 (core/startError.js): a failed start shows on the 2D page (#start-error), kept over the page's reload
  let startErr = null;
  const recordFns = new Set();   // lane PCVR: onStartRecord listeners (the house's frame log)
  try {
    startErr = installStartError({ canvas, gl: renderer.getContext(), button: document.getElementById('enter-vr'), xr,
      getSession: () => (renderer.xr.getSession ? renderer.xr.getSession() : null), supported: !!offered,
      site: domeHost().base === 'site', el: document.getElementById('start-error'),
      onRecord: (rec) => { for (const fn of recordFns) { try { fn(rec); } catch (e) { /* ignore */ } } } });
    offs.push(() => startErr.dispose());
  } catch (err) { session.noteError(dbg, err); startErr = null; }
  if (offered) {
    try {
      core = session.installXR({
        renderer, scene, camera, nav, canvas, dbg, knobs,
        getSpeed: () => 0,
        // the left stick's left and right belong to the turn (core/turn.js), unless the left hand holds the menu
        // wave 6: in low motion a left flick left or right is a turn step behind the dip (stepFlick below)
        flicks: (f) => { if (stepFlick(f)) return; if (flickPasses(f, dome.menuHand)) dome.emit('stick', { hand: f.hand, dir: f.dir }); },
        onStart: () => { renderer.setClearColor(clear.value, 1); },
        onEnd: () => { resize(); },
        sharp: SHARP,
        onStartError: (err, s) => { if (startErr) startErr.onStartError(err, s); },
      });
      offs.push(xr.on('button', (e) => dome.emit('button', { hand: e.hand, name: e.name, pressed: !!e.pressed })));
    } catch (err) {
      session.noteError(dbg, err);
      core = null;
      renderer.xr.enabled = false;
    }
  }

  // ---- the dip to dark (tilt) and the surfacing fade ----------------------------------
  const dip = createDip();
  const hold = { t: 0, to: 0 };   // the niche card's hold (setHold), 0..1, eased over HOLD_EASE_S
  const holders = new Map();      // wave 9: key -> level; hold.to is the darkest
  const dipMesh = new THREE.Mesh(
    new THREE.SphereGeometry(0.2, 16, 12),
    new THREE.MeshBasicMaterial({ color: 0x000000, transparent: true, opacity: 0, side: THREE.BackSide,
      depthTest: false, depthWrite: false, fog: false }));
  dipMesh.name = 'dome-dip';
  dipMesh.renderOrder = 1001;
  dipMesh.frustumCulled = false;
  dipMesh.visible = false;
  scene.add(dipMesh);
  offs.push(dome.on('tilt', () => dip.start(() => placeWorld(dome.tiltRad))));

  // ---- the turn (core/turn.js) --------------------------------------------------------
  // Stepped from the session's 'frame' event, which boot registers before any lane mounts: the head pose of this
  // frame is in, and every lane's frame and the rays after it see the world already turned.
  let turnMode = switches.option('turn', TURN_CHOICES, TURN_DEFAULT);
  offs.push(switches.onOption('turn', (v) => { turnMode = v; }));
  const _hf = new THREE.Vector3();
  const stickIn = { x: 0, y: 0 };
  const turnIn = { fwd: _hf, tilt: 0, stick: stickIn, gazeOk: false, stickOk: false, mode: TURN_DEFAULT };
  const turnInfo = { yaw: 0, rate: 0, by: null };
  let toldYaw = 0, toldRate = 0;
  function readLeftStick() {
    stickIn.x = 0; stickIn.y = 0;
    const s = renderer.xr.getSession && renderer.xr.getSession();
    if (!s || !s.inputSources) return false;
    for (const src of s.inputSources) {
      if (src.handedness !== 'left' || !src.gamepad || !src.gamepad.axes) continue;
      const ax = src.gamepad.axes, i = ax.length >= 4 ? 2 : 0;
      stickIn.x = +ax[i] || 0; stickIn.y = +ax[i + 1] || 0;
      return true;
    }
    return false;
  }
  // wave 6, low motion: the stick turns in steps behind the tilt's dip. A flick queues a step; the step is applied at
  // full dark (and a tilt asked for meanwhile lands in the same dark); a queued step whose dip another dip took over
  // starts its own dip once the view is idle again. A dip under way finishes as it started.
  let pendingSnap = 0, snaps = 0, gazeHeld = false;
  const HELD_BRAKE_S = 0.1;   // lane TEAR: the extra easing (s) on a gaze glide while the house holds the room
  const applyDark = () => {
    if (pendingSnap !== 0) {
      turn.snap(pendingSnap); pendingSnap = 0; snaps++;
      toldYaw = turn.yaw; toldRate = 0;
      turnInfo.yaw = turn.yaw; turnInfo.rate = 0; turnInfo.by = 'step';
      dome.emit('turn', turnInfo);
    }
    placeWorld(dome.tiltRad);
  };
  function stepFlick(f) {
    const r = flickStep(f, dome.menuHand, motion.level);
    if (!r) return false;
    if (dome.surfacing || hold.to !== 0) return true;   // a step is never taken behind a card or on the way out; the flick is still the turn's
    const cap = STEP.maxQueued * STEP.deg * Math.PI / 180;
    pendingSnap = Math.max(-cap, Math.min(cap, pendingSnap + r));
    if (dip.phase === 'idle') dip.start(applyDark);
    return true;
  }
  function stepTurn(dt) {
    const picker = !!(core && core.hands && typeof core.hands.stickClaimed === 'function' && core.hands.stickClaimed());
    const calm = dip.phase === 'idle' && !dome.surfacing && !picker && hold.to === 0;   // never while a card holds the dome
    if (pendingSnap !== 0 && calm) dip.start(applyDark);   // a step whose dip was taken over by another
    _hf.set(0, 0, -1).applyQuaternion(xr.head.quaternion);   // the head's forward in the rig, which never turns
    turnIn.tilt = appliedTilt;
    turnIn.mode = turnMode;
    // wave 6: in low motion the gaze turn is refused whatever `turn` says, and the stick glides no more (it steps)
    const plan = turnPlan(motion.level);
    // lane TEAR: a held room (a card or the options of the house) is never turned by the gaze; the rate eases down
    turnIn.gazeOk = calm && !gazeHeld && plan.gaze && turnMode !== 'off' && !dome.menuHand && !(dome.focus && dome.focus.pinned);
    turnIn.stickOk = calm && plan.stick === 'glide' && dome.menuHand !== 'left' && readLeftStick();
    // and a glide the gaze had going is braked on top of its own easing (gone in about a third of a second, never a jolt),
    // so the room is at rest by the time the card stands in front of it
    if (gazeHeld && turn.state.by === 'gaze') { const k = Math.exp(-Math.max(0, dt) / HELD_BRAKE_S); turn.state.r1 *= k; turn.state.rate *= k; }
    const before = turn.yaw;
    turn.step(dt, turnIn);
    if (turn.yaw !== before) placeWorld();
    const r = turn.rate;
    if (Math.abs(turn.yaw - toldYaw) > 5e-4 || (r === 0 && toldRate !== 0)) {
      toldYaw = turn.yaw; toldRate = r;
      turnInfo.yaw = turn.yaw; turnInfo.rate = r; turnInfo.by = turn.state.by;
      dome.emit('turn', turnInfo);
    }
  }
  const resetTurn = () => {
    turn.reset(); toldYaw = 0; toldRate = 0;
    placeWorld();
    turnInfo.yaw = 0; turnInfo.rate = 0; turnInfo.by = null;
    dome.emit('turn', turnInfo);
  };
  if (core) {
    offs.push(xr.on('frame', (dt) => { try { stepTurn(dt); } catch (err) { session.noteError(dbg, err); } }));
    offs.push(xr.on('start', resetTurn));   // a fresh session faces the way the head faces: no turn carried over
    offs.push(xr.on('end', resetTurn));
  }
  // wave 12 (core/inputResync.js): after an app switch, controllers three.js dropped are handed back to it
  let resync = null;
  if (core && renderer.xr && typeof renderer.xr.getController === 'function') {
    resync = createInputResync({ controllers: [0, 1].map((i) => renderer.xr.getController(i)), getSession: () => renderer.xr.getSession && renderer.xr.getSession() });
    offs.push(xr.on('frame', (dt) => { try { resync.check(dt); } catch (err) { session.noteError(dbg, err); } }));
    offs.push(() => resync.dispose());
  }
  // pass 16 (lane RAYHUM, core/rays.js): the kit's pointer lines drawn dashed and faint in every dome page
  let rays = null;
  if (core) {
    try { rays = installDomeRays({ THREE, renderer, xr }); offs.push(() => rays.dispose()); } catch (err) { session.noteError(dbg, err); rays = null; }
  }
  // wave 8 (core/host.js): what the session reports while a Quest window sits over the dome, told as dome 'away'
  const host = createHostWatch({ onChange: (c) => dome.emit('away', c) });
  if (core) {
    offs.push(xr.on('start', () => host.attach(renderer.xr.getSession && renderer.xr.getSession())));
    offs.push(xr.on('end', () => host.detach()));
    offs.push(() => host.dispose());
  }
  let ended = false;
  offs.push(dome.on('surface', () => dip.surface()));
  offs.push(xr.on('end', () => {
    if (dome.surfacing && !ended) { ended = true; setTimeout(() => { try { location.reload(); } catch (e) { /* ignore */ } }, 400); }
  }));

  // ---- credit, census -----------------------------------------------------------------
  const credit = installXrCredit({ THREE, kit, xr });
  const census = mountCensus({ THREE, renderer, scene, familyOff: switches.familyOff });

  // ---- the frame meter (wave 6, core/frames.js): window.__dome.frames(); ?off=frames leaves it out ----------------
  const meter = switches.familyOff('frames') ? null : createFrameMeter();
  let unGl = null;
  if (meter) { try { unGl = instrumentGl(renderer.getContext(), meter); } catch (err) { unGl = null; } }
  let wasPresenting = false;
  let gpuT = null;   // lane TEAR: the GPU timer (core/frames.js createGpuTimer), only while the kit's frame log asks

  // ---- the loop ---------------------------------------------------------------------
  // Wave 6: while presenting, everything steps by the XR frame times (core/frames.js stepOf, the kit's frameDelta),
  // the display's own clock, never by when the callback ran; that also starts the kit's frame clock behind xr.now().
  const frameFns = new Set();
  const clock = new THREE.Clock();
  const _cp = new THREE.Vector3();
  let flatYaw = 0, surfacedAt = 0;
  function loop(time) {
    const presenting = !!(core && core.presenting);
    const rawDt = stepOf(core, time, clock.getDelta(), presenting);
    const dt = Math.min(rawDt, 0.05);
    if (meter) {
      if (presenting !== wasPresenting) { meter.reset(); wasPresenting = presenting; }
      meter.begin(time, presenting);
    }
    try {
      if (presenting) core.beginFrame(time, rawDt);
      if (presenting) dome.tick(dt);
      if (presenting) core.afterNav(dt);   // head pose, headLocked, then xr 'frame' for the lanes, then the rays
      else {
        // the flat page: a slow look round from the head, a little above the horizon
        flatYaw += dt * 0.05 * (1 - lowShare());   // wave 6: in low motion the flat page's look round eases to a stop
        camera.position.set(0, 0, 0);
        camera.rotation.set(0.18, flatYaw, 0, 'YXZ');
        camera.updateMatrixWorld(true);
      }
      for (const fn of frameFns) { try { fn(dt, presenting); } catch (err) { session.noteError(dbg, err); console.error(err); } }
      if (clear.moving) renderer.setClearColor(clear.step(dt), 1);
      if (hold.t !== hold.to) hold.t = hold.to > hold.t ? Math.min(hold.to, hold.t + dt / HOLD_EASE_S) : Math.max(hold.to, hold.t - dt / HOLD_EASE_S);
      const level = Math.max(dip.step(dt), hold.t * hold.t * (3 - 2 * hold.t));
      dipMesh.visible = level > 0.002;
      dipMesh.material.opacity = level;
      const cam = presenting ? core.head : camera;
      cam.getWorldPosition(_cp);
      dipMesh.position.copy(_cp);
      if (dip.phase === 'surface' && level >= 1 && presenting) {
        surfacedAt += dt;
        if (surfacedAt > 0.2) { surfacedAt = -1e9; const s = renderer.xr.getSession(); if (s) s.end().catch(() => {}); }
      }
      if (gpuT) gpuT.begin();
      renderer.render(scene, cam);
      if (gpuT) gpuT.end();
    } catch (err) { session.noteError(dbg, err); console.error(err); }
    if (meter) meter.end();
    if (presenting) host.frame(rawDt, renderer.xr.getSession && renderer.xr.getSession());
  }

  function resize() {
    if (xr.presenting) return;
    renderer.setSize(window.innerWidth, window.innerHeight, false);
    camera.aspect = window.innerWidth / Math.max(1, window.innerHeight);
    camera.updateProjectionMatrix();
  }
  window.addEventListener('resize', resize);
  renderer.setAnimationLoop(loop);

  return {
    THREE, renderer, scene, camera, world, xr, dome, core, dbg, switches, kit, params, offered: !!core,
    /** Wave 6: the dome's motion setting (core/motion.js): level, set(), toggle(), stats(). */
    motion,
    /** Wave 12: the input slots put right after an app switch (core/inputResync.js), numbers only; null off the headset. */
    inputs() { return resync ? resync.stats() : null; },
    rays() { return rays ? rays.stats() : null; },
    /** Wave 10: the last failed VR start (core/startError.js): { kind, line, error, also, facts, factsLine }, or null. */
    startError() { return startErr ? startErr.watch.record() : null; },
    /** Lane PCVR: fn(record|null) on each change of the failed-start record; returns an unsubscribe. */
    onStartRecord(fn) { if (typeof fn !== 'function') return () => {}; recordFns.add(fn); return () => recordFns.delete(fn); },
    /** Wave 8: the session's visibility while Quest windows come and go (core/host.js), numbers only. */
    host() { return host.stats(); },
    /** Wave 6, for the probe: a left-stick flick as the session would send it (the turn step in low motion). */
    flick(f) { if (stepFlick(f)) return 'step'; if (flickPasses(f, dome.menuHand)) { dome.emit('stick', { hand: f.hand, dir: f.dir }); return 'stick'; } return 'turn'; },
    /** Every frame, flat page or session, after the head pose and the lanes' xr 'frame': fn(dt, presenting). */
    onFrame(fn) { frameFns.add(fn); return () => frameFns.delete(fn); },
    /**
     * Hold the dome dark behind a card: level 0..1 (eased over HOLD_EASE_S, at once with now). 0 lets go.
     * Wave 9: each holder has its own key ('card' by default, the niche card; 'load' is the title while the dome
     * fills, dome/onboard/title.js) and the dome is held at the darkest of them, so one letting go never lifts
     * another's hold.
     */
    setHold(level, now = false, key = 'card') {
      const v = Math.max(0, Math.min(1, Number(level) || 0));
      if (v > 0) holders.set(key, v); else holders.delete(key);
      let to = 0;
      for (const x of holders.values()) if (x > to) to = x;
      hold.to = to;
      if (now) hold.t = hold.to;
    },
    /** Wave 9: the hold each holder asks for, numbers only. */
    holds() { return Object.fromEntries(holders); },
    get holdLevel() { return hold.t; },
    /** Lane TEAR: while on, the gaze never turns the room (the house holds it behind a card or the options). */
    holdGaze(on) { gazeHeld = !!on; },
    /**
     * Lane TEAR, the kit's headset frame log: frameTag(key) books the frames from here on under key, framesDrain()
     * answers them by key and starts over, gpuTimer(true) times render() on the GPU where the context can, and
     * xrInfo() is what the session runs at (numbers only).
     */
    frameTag(key) { if (meter) meter.tag(key); },
    framesDrain() { return meter ? meter.drain() : {}; },
    gpuTimer(on) { gpuT = on && meter ? createGpuTimer(renderer.getContext(), meter) : null; return !!(gpuT && gpuT.ok); },
    xrInfo() {
      const s = renderer.xr.getSession && renderer.xr.getSession();
      const layer = renderer.xr.getBaseLayer ? renderer.xr.getBaseLayer() : null;
      const num = (v) => (Number.isFinite(Number(v)) && v != null ? Number(v) : null);
      const r = dbg && dbg.rate ? dbg.rate : {};
      return { rate: s ? num(s.frameRate) : null, asked: num(r.asked), supported: Array.isArray(r.supported) ? r.supported.slice(0, 8) : null,
        w: layer ? num(layer.textureWidth != null ? layer.textureWidth : layer.framebufferWidth) : null,
        h: layer ? num(layer.textureHeight != null ? layer.textureHeight : layer.framebufferHeight) : null,
        foveation: layer ? num(layer.fixedFoveation) : null, depthIgnored: layer && layer.ignoreDepthValues != null ? !!layer.ignoreDepthValues : null,
        sharp: dbg && dbg.sharp ? num(dbg.sharp.scale) : null, samples: num(renderer.getContext().getContextAttributes().antialias ? 4 : 0),
        calls: renderer.info.render.calls, triangles: renderer.info.render.triangles, textures: renderer.info.memory.textures,
        start: startPath(dbg && dbg.xrStart, renderer.getContext()) };
    },
    /** The clear colour now, 0xrrggbb. */
    get clearColour() { return clear.value; },
    /** The camera the frame is drawn through (the head while presenting). */
    activeCamera() { return core && core.presenting ? core.head : camera; },
    /** The turn, numbers only: the view's yaw (rad, + to the left), its rate, who drives it, the wants and the mode. */
    turnState() {
      const s = turn.state;
      return { yaw: s.yaw, rate: s.rate, by: s.by, gazeYaw: s.gazeYaw, gazeWant: s.gazeWant, stickWant: s.stickWant,
        mode: turnMode, tilt: appliedTilt, gazeOk: turnIn.gazeOk, stickOk: turnIn.stickOk,
        motion: motion.level, stick: turnPlan(motion.level).stick, snaps, pendingSnap };
    },
    /**
     * Wave 6: the frame meter's numbers (core/frames.js read) with the rate the session was asked for and granted
     * (choice = the `rate` option, supported/asked/got from the kit, refused when the device turned the ask down) and
     * the framebuffer scale. Lateness is timed against the rate granted while presenting (the census's displayHz),
     * against 60 on the flat page. Numbers only; null with ?off=frames.
     */
    frames() {
      if (!meter) return null;
      const presenting = !!(core && core.presenting);
      const r = dbg && dbg.rate ? dbg.rate : null;
      const out = meter.read({ hz: presenting ? displayHz(r) : 60 });
      const choice = Number(switches.optionValue('rate'));
      out.rate = { choice: Number.isFinite(choice) ? choice : null,
        supported: r && Array.isArray(r.supported) ? r.supported.slice() : null,
        asked: r && r.asked != null ? r.asked : null, got: r && r.got != null ? r.got : null, refused: !!(r && r.error) };
      out.sharp = dbg && dbg.sharp ? { scale: dbg.sharp.scale } : null;
      return out;
    },
    dispose() {
      renderer.setAnimationLoop(null);
      if (unGl) { try { unGl(); } catch (e) { /* ignore */ } }
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      if (credit) credit.dispose();
      if (census) census.dispose();
      if (core) core.dispose();
      window.removeEventListener('resize', resize);
      dipMesh.geometry.dispose(); dipMesh.material.dispose();
      renderer.dispose();
    },
  };
}
