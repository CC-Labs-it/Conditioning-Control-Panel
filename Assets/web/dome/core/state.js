/* ============================================================================
 * dome/core/state.js - the one shared object of the FYP dome (headset page).
 *
 * The dome is built by three lanes that never import each other: the shell and
 * feed (dome/shell, dome/feed, dome/focus), the air (dome/air) and the sound
 * and menu (dome/sound, dome/menu). Everything they need to know about each
 * other goes through this object, so this file is the fixed contract and it
 * stays free of three.js and of the DOM (node tests import it bare).
 *
 *   const dome = createDome();
 *
 * Values (read anywhere, written only by the owner named):
 *   dome.depth      0..1, how deep the session is. tick() moves it; the arc
 *                   carries it from DEPTH_START to 1 over ARC_SECONDS and then
 *                   holds. setDepth(v) is the menu dial: it takes the value by
 *                   hand and the arc stops until resumeArc().
 *   dome.dim        0..1, how far the lights are down round the focused tile.
 *                   Written by the focus module through setDim(); the air dims
 *                   its own families by it and the focused tile never does.
 *   dome.focus      null, or { id, kind, dir:{x,y,z}, distance, pinned, media }
 *                   for the tile being watched: kind is 'video' | 'gif' |
 *                   'still', dir is a unit vector from the dome centre in the
 *                   world group, media is the HTMLVideoElement of a video tile
 *                   (kept muted by the shell; the sound lane routes it) or null.
 *                   Written by the focus module through setFocus().
 *   dome.tiltStep   0..TILT_STEPS, how far the dome is tipped back for lying
 *                   down; one step is TILT_STEP_RAD. setTilt(step) is called by
 *                   the menu, the shell turns the world group behind a fade.
 *                   Wave 12: down to -TILT_UP_STEPS, tipped the other way, so
 *                   the top of the dome comes down in front of a seated player.
 *   dome.menuHand   null, or 'left' | 'right' while that hand holds the audio
 *                   menu open: its stick drives the menu and the feed ignores
 *                   it. Written by the menu through setMenuHand().
 *   dome.surfacing  true once the gentle exit has begun (surface()).
 *   dome.preset     (wave 5) the niche preset in force, set by dome/presets/
 *                   before any lane mounts and never null once presets are in
 *                   (a lane that finds it undefined behaves as 'trance' with
 *                   core/palette.js paletteFor()). Frozen:
 *                     { id      'trance' | 'bimbo' | 'sissy' | 'drone' | 'goon' |
 *                               'chastity' | 'censored'
 *                       name, blurb               what the card shows
 *                       niches  string[]          Scrolller catalog ids, plus
 *                                                 'own' for the owner's own
 *                       words   string[]          the subliminal words, resolved
 *                       veil    { spiral, pinkfilter, glitch, flash }  the pack's
 *                                                 word for each effect
 *                       voice   'sissy' | 'circe' | null
 *                       station string | null     the lo-fi station tag
 *                       palette { accent, hot, pale, soft, second, deep,
 *                                 ground, ink }   '#rrggbb' (core/palette.js)
 *                       bouncing string[] }       the bouncing text (additive)
 *                   Written only by dome/presets/index.js; everything that
 *                   decides it comes through core/input.js.
 *
 * Events, dome.on(name, fn) returns an unsubscribe, dome.emit(name, data, ...rest)
 * calls fn(data, ...rest): every further argument reaches every listener, and a
 * call with data alone calls fn(data) as before ('preset' sends its meta second):
 *   'stick'    { hand, dir }       dir 'up' | 'down' | 'left' | 'right', one per
 *                                  flick (the shell feeds it from the session)
 *   'button'   { hand, name, pressed }   the session's button edges, passed on
 *   'focus'    focus | null        the watched tile changed
 *   'swap'     { id, dir }         the focused tile was swapped left or right
 *   'page'     { origin:{x,y,z} }  the whole dome turns over from that direction
 *   'pop'      { point:{x,y,z}, payload, by, hand }   a bubble popped; by is
 *                                  'self' | 'ray' | 'touch' | 'dismiss', point is
 *                                  in the world group, payload names the effect;
 *                                  by 'dismiss' (a flash picture waved away with
 *                                  the ray) carries payload: null
 *   'beat'     { strength }        the sound lane's pulse, for the hands
 *   'preset'   preset, { first, pick, by }   (wave 5) the preset in force
 *                                  changed: once at start with first: true
 *                                  (after every lane has mounted), then on every
 *                                  pick (pick: true, by 'card' | 'menu' | 'host')
 *                                  and on a change that is not a pick (pick:
 *                                  false: the `words` option, a host palette).
 *                                  Repaint live, colours eased over about 1 s.
 *   'turn'     { yaw, rate, by }   (wave 2, core/turn.js) the view's yaw in
 *                                  radians, positive to the left; the world
 *                                  group turns -yaw; by 'gaze' | 'stick' | null
 *   'subliminal' { point, kind, frames, gentle }  (wave 2, lane B) a
 *                                  subliminal's first frame; the sound lane
 *                                  plays its snap at the point (world group)
 *   'depth'    value               depth moved by more than DEPTH_EPS
 *   'dim'      value               dim moved by more than DIM_EPS
 *   'tilt'     step
 *   'menu'     hand | null
 *   'surface'  {}                  fade everything out, then the session ends
 *
 * A listener that throws is caught and reported once, so one lane's bug never
 * stops another lane's frame.
 * ==========================================================================*/

export const DEPTH_START = 0.15;      // where a fresh session begins
export const ARC_SECONDS = 600;       // the rise from DEPTH_START to 1 (owner: about ten minutes, then it holds)
export const DEPTH_EPS = 0.004;
export const DIM_EPS = 0.004;
export const TILT_STEPS = 5;
export const TILT_STEP_RAD = (14 * Math.PI) / 180;   // five steps tip the dome back 70 degrees
// wave 12 (an admin: "tilt upward towards the top of the dome too"): the steps below 0 tip it the other way, so the
// top of the dome comes down in front of a seated player; four steps bring the view 56 degrees up the dome
export const TILT_UP_STEPS = 4;

// The room, in metres, in the world group (which the tilt turns as one). Every lane builds to these numbers.
export const ROOM = Object.freeze({
  centreY: 1.2,        // the shell is a sphere centred here, about a seated eye
  shellRadius: 7,      // the backdrop shell; tiles sit between tileNear and tileFar
  tileNear: 5.5,
  tileFar: 6.8,
  heroDistance: 3,     // where the watched tile comes forward to
  floorY: 0,
  floorRadius: 6.9,    // where the shell meets the floor
  nearClear: 0.5,      // nothing of the air comes nearer to the head than this
  bubbleNear: 1.3,
  bubbleFar: 4.5,
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

export function createDome({ depth = DEPTH_START, arcSeconds = ARC_SECONDS } = {}) {
  const listeners = new Map();
  const reported = new Set();
  let arcOn = true;
  let lastDepthTold = depth;
  let lastDimTold = 0;

  const dome = {
    depth: clamp01(depth),
    dim: 0,
    focus: null,
    tiltStep: 0,
    menuHand: null,
    surfacing: false,

    on(name, fn) {
      if (!listeners.has(name)) listeners.set(name, new Set());
      listeners.get(name).add(fn);
      return () => { const set = listeners.get(name); if (set) set.delete(fn); };
    },

    emit(name, data, ...rest) {
      const set = listeners.get(name);
      if (!set) return 0;
      let told = 0;
      for (const fn of [...set]) {
        try { fn(data, ...rest); told++; } catch (err) {
          const key = name + ':' + (err && err.message);
          if (!reported.has(key)) { reported.add(key); if (typeof console !== 'undefined') console.error('[dome] listener for ' + name + ' threw', err); }
        }
      }
      return told;
    },

    /** Advance the depth arc. Called once a frame by the shell with dt in seconds. */
    tick(dt) {
      if (arcOn && !dome.surfacing && dome.depth < 1 && dt > 0 && arcSeconds > 0) {
        dome.depth = clamp01(dome.depth + (dt * (1 - DEPTH_START)) / arcSeconds);
      }
      if (Math.abs(dome.depth - lastDepthTold) >= DEPTH_EPS || (dome.depth === 1 && lastDepthTold !== 1)) {
        lastDepthTold = dome.depth;
        dome.emit('depth', dome.depth);
      }
    },

    /** The menu dial: take the depth by hand; the arc holds there until resumeArc(). */
    setDepth(value) {
      arcOn = false;
      dome.depth = clamp01(value);
      lastDepthTold = dome.depth;
      dome.emit('depth', dome.depth);
    },

    resumeArc() { arcOn = true; },
    get arcRunning() { return arcOn; },

    setDim(value) {
      dome.dim = clamp01(value);
      if (Math.abs(dome.dim - lastDimTold) >= DIM_EPS || (dome.dim === 0 && lastDimTold !== 0)) {
        lastDimTold = dome.dim;
        dome.emit('dim', dome.dim);
      }
    },

    setFocus(focus) {
      const before = dome.focus;
      dome.focus = focus || null;
      const same = before && focus && before.id === focus.id && before.pinned === focus.pinned;
      if (!same && (before || focus)) dome.emit('focus', dome.focus);
    },

    setTilt(step) {
      const next = Math.max(-TILT_UP_STEPS, Math.min(TILT_STEPS, Math.round(step)));
      if (next === dome.tiltStep) return;
      dome.tiltStep = next;
      dome.emit('tilt', next);
    },
    get tiltRad() { return dome.tiltStep * TILT_STEP_RAD; },

    setMenuHand(hand) {
      const next = hand === 'left' || hand === 'right' ? hand : null;
      if (next === dome.menuHand) return;
      dome.menuHand = next;
      dome.emit('menu', next);
    },

    /** Begin the gentle exit. Every lane fades its own things out on 'surface'; the shell ends the session after. */
    surface() {
      if (dome.surfacing) return;
      dome.surfacing = true;
      dome.emit('surface', {});
    },
  };
  return dome;
}
