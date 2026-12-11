/* ============================================================================
 * dome/sound/clip.js - the watched clip's own sound (lane C, family
 * `clipsound`, option `clip`: under | duck | solo | off, default under).
 *
 * When dome.focus carries a media element (lane A hands the watched tile's
 * live <video> on the 'focus' event, muted), the element is captured once with
 * createMediaElementSource, given a gain of its own and routed into the
 * mixer's clip bus, which the sound module keeps placed (one HRTF panner,
 * direction only) at an anchor in the world group that follows the tile while
 * it eases forward. The clip bus sits at the clip level (the menu's Clip
 * volume, 35 percent at the start) while Clip sound is on.
 *
 *   under  the three layers keep their level; the clip fades in beneath them (the default, wave 3)
 *   duck   as under, and the layers go 12 dB down over 400 ms while the clip plays
 *   solo   as under, and the layers go silent over 400 ms
 *   off    the clip stays muted and nothing ducks (reached through the stick-press picker)
 *
 * In every mode the element's own gain rises from silence over CLIP_FADE.inS
 * (600 ms) once it is taken and falls to silence over CLIP_FADE.outS (400 ms)
 * when it is let go, and only then is it disconnected and muted again, so
 * neither end starts or stops the sound at full level. Exactly one element is
 * held at a time: a new one (another tile, or a still on the same tile melting
 * into a clip) lets the old one go first, and the old one is only finishing
 * its fade-out. An element that comes back while it is still fading out is
 * taken back from where its fade had got to.
 *
 * Holding the element unmuted: lane A writes `media.muted = true` on the
 * watched tile's video every frame (focus/index.js), which would silence a
 * routed clip one frame after it was taken. While the sound lane holds an
 * element it puts an own `muted` property on that element instance which
 * reads the real state and ignores writes (counted as `stomps`), and removes
 * it again when the element is let go, after which the element is muted
 * through the real setter. Nothing is changed on any prototype.
 *
 * Clips without an audio track are common: they are silence, never a fault
 * (counted as `silent` when the browser can tell).
 *
 * A seam for lane A, needing no import: while the sound lane holds an element
 * its `data-dome-sound` attribute reads `held`, while it fades out `fading`,
 * and the attribute is gone once it is muted again. A pause() during `fading`
 * cuts the fade short (heard as a hard stop), so the feed may wait for the
 * attribute to go before it pauses or unloads that element (about 460 ms).
 * ==========================================================================*/

import { ROOM } from '../core/state.js';

export const CLIP_MODES = Object.freeze(['under', 'duck', 'solo', 'off']);
export const CLIP_DEFAULT = 'under';
export const CLIP_FADE = Object.freeze({ inS: 0.6, outS: 0.4 });
export const CLIP_STEP = 0.05;          // the menu's slider moves the clip level in 5 percent steps

/** The mode table: what each mode does to the three layers and whether the clip is heard at all. */
export const CLIP_TABLE = Object.freeze({
  under: Object.freeze({ duck: 'none', heard: true, label: 'under the mix' }),
  duck: Object.freeze({ duck: 'duck', heard: true, label: 'ducks the mix' }),
  solo: Object.freeze({ duck: 'solo', heard: true, label: 'alone' }),
  off: Object.freeze({ duck: 'none', heard: false, label: 'off in the picker' }),
});
export const modeOf = (m) => (Object.prototype.hasOwnProperty.call(CLIP_TABLE, m) ? m : CLIP_DEFAULT);
/** The modes the menu's left and right walk through (off stays with the picker and the trigger). */
export const HEARD_MODES = Object.freeze(CLIP_MODES.filter((m) => CLIP_TABLE[m].heard));

/** The next heard mode from `mode` in direction dir (+1 | -1); from off it starts at under. */
export function stepMode(mode, dir) {
  const i = HEARD_MODES.indexOf(modeOf(mode));
  if (i < 0) return CLIP_DEFAULT;
  const n = HEARD_MODES.length;
  return HEARD_MODES[(i + (dir < 0 ? -1 : 1) + n) % n];
}

/** The clip level one slider step up or down, on the 5 percent grid, kept in 0 .. 1. */
export function stepLevel(level, dir, step = CLIP_STEP) {
  const n = Math.round((Number(level) || 0) / step) + (dir < 0 ? -1 : 1);
  const v = Math.max(0, Math.min(1, n * step));
  return Math.round(v * 100) / 100;
}
export const percentOf = (level) => `${Math.round((Number(level) || 0) * 100)} %`;

/** Where the clip sits in the world group: from the dome centre along dir, distance metres out. */
export function clipPoint(focus, out) {
  const d = Number(focus && focus.distance) || ROOM.heroDistance;
  const v = (focus && focus.dir) || { x: 0, y: 0, z: -1 };
  out.x = v.x * d; out.y = ROOM.centreY + v.y * d; out.z = v.z * d;
  return out;
}

/** What a focus asks of the clip path: route its element, or nothing. Any media element counts (a still melting into a clip too). */
export function wantsRoute(focus, mode, on = true) {
  return !!(on && CLIP_TABLE[modeOf(mode)].heard && focus && focus.media);
}
export const duckFor = (mode, routed) => (routed ? CLIP_TABLE[modeOf(mode)].duck : 'none');

/**
 * The gain the watched clip ends up at, before the master limiter: the clip bus level times the element's own
 * fade (1 once faded in). Zero when Clip sound is off, the mode is off, or nothing is routed. The layers' own
 * gain is the mixer's busTarget with duckFor(mode, routed).
 */
export function clipGain({ mode, on, level, routed }) {
  if (!routed || !on || !CLIP_TABLE[modeOf(mode)].heard) return 0;
  const n = Number(level);
  return n > 0 ? (n < 1 ? n : 1) : 0;
}

/** Whether the element has a sound track: true, false, or null while the browser cannot tell yet. */
export function hasAudio(el) {
  if (!el) return null;
  if (typeof el.mozHasAudio === 'boolean') return el.mozHasAudio;
  if (el.audioTracks && typeof el.audioTracks.length === 'number') return el.audioTracks.length > 0;
  if (typeof el.webkitAudioDecodedByteCount === 'number') {
    if (el.webkitAudioDecodedByteCount > 0) return true;
    return (Number(el.currentTime) || 0) > 1.5 ? false : null;
  }
  return null;
}

// ---- holding an element unmuted against lane A's per-frame mute ---------------------------
const HELD = Symbol('dome-clip-held');
/** The data-dome-sound attribute: 'held', 'fading', or null to remove it. */
export function markElement(el, what) {
  const ds = el && el.dataset;
  if (!ds) return;
  try { if (what) ds.domeSound = what; else delete ds.domeSound; } catch (e) { /* ignore */ }
}
function mutedSetterOf(el) {
  for (let p = Object.getPrototypeOf(el); p; p = Object.getPrototypeOf(p)) {
    const d = Object.getOwnPropertyDescriptor(p, 'muted');
    if (d) return d.set && d.get ? d : null;
  }
  return null;
}
function holdUnmuted(el, onStomp) {
  const own = Object.getOwnPropertyDescriptor(el, 'muted');
  if (el[HELD]) { try { el[HELD].set.call(el, false); } catch (e) { /* ignore */ } return; }
  const d = own ? null : mutedSetterOf(el);
  if (!d) { try { el.muted = false; } catch (e) { /* ignore */ } return; }   // a plain object (the node tests)
  try {
    Object.defineProperty(el, 'muted', { configurable: true, enumerable: false,
      get() { return d.get.call(el); },
      set(v) { if (v) onStomp(); } });
    el[HELD] = d;
  } catch (e) { /* a sealed element: fall back to the plain write */ }
  try { d.set.call(el, false); } catch (e) { /* ignore */ }
}
function letMute(el) {
  const d = el[HELD];
  if (d) {
    try { delete el.muted; } catch (e) { /* ignore */ }
    try { delete el[HELD]; } catch (e) { /* ignore */ }
  }
  try { el.muted = true; } catch (e) { /* ignore */ }
}

/**
 * createClip({ ctx, bus, mixer, anchor, getMode, getOn, setTimer, clearTimer })
 * anchor: an Object3D in the world group the clip bus is placed at (or a { position } stand-in in tests).
 * getOn: whether Clip sound is on (the menu's toggle, the mixer's clip bus).
 * Returns { onFocus(focus), frame(focus), release(now?), routed, element, stats(), dispose() }.
 */
export function createClip({ ctx, bus, mixer, anchor, getMode = () => CLIP_DEFAULT, getOn = () => true,
  setTimer = (f, ms) => setTimeout(f, ms), clearTimer = (t) => clearTimeout(t) }) {
  const chains = new WeakMap();      // element -> { el, src, g }: captured once, kept for the element's life
  const leaving = new Map();         // element -> { chain, timer }: fading out, muted when the fade ends
  let held = null;                   // the one chain that is heard
  let refusedEl = null;
  const counts = { taken: 0, released: 0, refused: 0, handovers: 0, returned: 0, muted: 0, stomps: 0, silent: 0 };
  const stomp = () => { counts.stomps++; };

  function fadeTo(g, to, sec) {
    const p = g.gain;
    const t = (ctx && ctx.currentTime) || 0;
    try {
      if (typeof p.cancelScheduledValues === 'function') p.cancelScheduledValues(t);
      if (typeof p.setValueAtTime === 'function') p.setValueAtTime(p.value, t);
      if (typeof p.linearRampToValueAtTime === 'function') { p.linearRampToValueAtTime(to, t + sec); return; }
    } catch (e) { /* fall through */ }
    try { p.value = to; } catch (e) { /* ignore */ }
  }

  function finish(el) {
    const l = leaving.get(el);
    if (!l) return;
    leaving.delete(el);
    if (l.timer != null) clearTimer(l.timer);
    try { l.chain.g.disconnect(bus); } catch (e) { /* ignore */ }
    if (hasAudio(el) === false) counts.silent++;
    letMute(el);
    markElement(el, null);
    counts.muted++;
  }

  function letGo(chain, now) {
    if (!chain) return;
    fadeTo(chain.g, 0, CLIP_FADE.outS);
    markElement(chain.el, 'fading');
    const l = { chain, timer: null };
    leaving.set(chain.el, l);
    if (now) finish(chain.el);
    else l.timer = setTimer(() => finish(chain.el), Math.round(CLIP_FADE.outS * 1000) + 60);
  }

  function release(now = false) {
    if (held) {
      const c = held;
      held = null;
      counts.released++;
      letGo(c, now);
    }
    if (now) for (const el of [...leaving.keys()]) finish(el);
    mixer.setDuck('none');
  }

  function chainFor(media) {
    let c = chains.get(media);
    if (c) return c;
    let src;
    try { src = ctx.createMediaElementSource(media); }
    catch (e) { return null; }   // an element another graph already holds
    const g = ctx.createGain();
    g.gain.value = 0;
    src.connect(g);
    c = { el: media, src, g };
    chains.set(media, c);
    return c;
  }

  function route(media) {
    if (held && held.el === media) return true;
    if (media === refusedEl) return false;
    const c = chainFor(media);
    if (!c) { counts.refused++; refusedEl = media; return false; }
    if (held) { counts.handovers++; const old = held; held = null; counts.released++; letGo(old, false); }
    const back = leaving.get(media);
    if (back) {   // it was still fading out: take it back from where the fade had got to
      leaving.delete(media);
      if (back.timer != null) clearTimer(back.timer);
      counts.returned++;
    } else {
      try { c.g.connect(bus); } catch (e) { counts.refused++; refusedEl = media; return false; }
    }
    held = c;
    holdUnmuted(media, stomp);
    markElement(media, 'held');
    fadeTo(c.g, 1, CLIP_FADE.inS);
    counts.taken++;
    return true;
  }

  function onFocus(focus) {
    const mode = getMode();
    if (wantsRoute(focus, mode, getOn())) {
      const ok = route(focus.media);
      if (!ok && held) release();
      mixer.setDuck(duckFor(mode, ok));
    } else release();
  }

  const _p = { x: 0, y: 0, z: -ROOM.heroDistance };
  return {
    onFocus,
    release,
    /** Every frame: take a changed element even if no 'focus' told of it, and follow the tile while it eases forward. */
    frame(focus) {
      const want = wantsRoute(focus, getMode(), getOn()) ? focus.media : null;
      if (want !== (held ? held.el : null) && !(want && want === refusedEl)) onFocus(focus);
      if (!held || !focus || !anchor) return;
      clipPoint(focus, _p);
      anchor.position.x = _p.x; anchor.position.y = _p.y; anchor.position.z = _p.z;
      if (typeof anchor.updateMatrixWorld === 'function') anchor.updateMatrixWorld(true);
    },
    get routed() { return !!held; },
    get element() { return held ? held.el : null; },
    get leaving() { return leaving.size; },
    stats: () => ({ routed: !!held, mode: modeOf(getMode()), on: !!getOn(), leaving: leaving.size,
      heldMuted: held ? !!held.el.muted : null, heldPaused: held ? !!held.el.paused : null, heldAudio: held ? hasAudio(held.el) : null,
      fade: held ? Math.round((Number(held.g.gain.value) || 0) * 100) / 100 : 0, ...counts }),
    dispose() { release(true); },
  };
}
