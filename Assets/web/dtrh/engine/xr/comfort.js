/* ============================================================================
 * engine/xr/comfort.js - the headset's comfort guard (VR wave 9, lane C).
 *
 * THE CONTRACT. Every headset effect that changes the brightness of a large part
 * of the view, starts or ends an ease, or decides how much of itself to show,
 * asks here first. Wave 10 routes its effects through these calls; their meaning
 * does not change without a new brief.
 *
 *   allowFlash(areaShare, now?)  -> boolean
 *       Ask before a brightness change. `areaShare` is the part of one eye's view
 *       the change covers, 0..1 (an estimate is fine). A change of COMFORT.largeArea
 *       or less is always allowed and not counted. A large one is allowed while
 *       fewer than COMFORT.flashesPerSecond large changes were allowed inside the
 *       last second (a sliding window, not a clock second), and counted when
 *       allowed; a refused one is not counted and the caller simply skips it (it
 *       never queues it for later). Three a second is the photosensitivity line
 *       the plan holds: nothing flashing over a large area more than three times
 *       a second.
 *
 *   easeMs(ms)  -> number
 *       The duration to use for any fade in or out: `ms`, floored at
 *       COMFORT.minEaseMs (300). Anything not a finite number gets the floor.
 *       Every effect has an in AND an out, and both go through this.
 *
 *   spectacle(now?)  -> number in [COMFORT.dipLevel .. 1] (today 0.4 .. 1)
 *       One scalar later waves multiply their density, count or brightness by.
 *       It rests at 1. A detonation (noteDetonation, or a 'detonate' dtrh:feel
 *       event once attachFeel has run) eases it down to 0.4, it stays there until
 *       eight seconds after the LAST detonation, then eases back to 1. It is
 *       continuous in time: it never jumps, whatever the order or spacing of the
 *       calls, because it is computed from closed-form exponential eases between
 *       the moments its target changed. Outside a run it rests at 1 as well (a
 *       detonation only happens in a run); wave 12 shapes the arc per chamber
 *       through this same call.
 *
 *   noteDetonation(now?)          a detonation happened now
 *   attachFeel(target = window)   listen to the game's window 'dtrh:feel' events
 *                                 (kind 'detonate'); idempotent; returns a detach
 *
 * `now` is milliseconds on the performance.now() clock; leave it out in page
 * code. Pure logic: no THREE, no DOM beyond the optional event target, so the
 * node tests import it bare. createComfort() makes a private instance (tests);
 * the named exports above share one instance for the whole page.
 * ==========================================================================*/

export const COMFORT = Object.freeze({
  largeArea: 0.2,          // a change over 20 % of the view is a large-area change
  flashesPerSecond: 3,     // large-area changes allowed inside any one second
  windowMs: 1000,
  minEaseMs: 300,          // the floor for any in or out
  dipLevel: 0.4,           // spectacle after a detonation
  dipHoldMs: 8000,         // ... until this long after the last detonation
  downTauMs: 600,          // time constant of the ease down (about 95 % in 1.8 s)
  upTauMs: 1500,           // and of the ease back up (about 95 % in 4.5 s)
});

const clockNow = () => (typeof performance !== 'undefined' && performance.now ? performance.now() : Date.now());

/** A private guard with its own state (the page shares the default one below). */
export function createComfort() {
  const flashes = [];          // times of the allowed large changes inside the window (at most flashesPerSecond)
  // spectacle: the value at `at`, easing toward `target`; `switchAt` is when the target next changes (or Infinity)
  let value = 1, at = null, target = 1, switchAt = Infinity;

  function allowFlash(areaShare, now = clockNow()) {
    const a = Number(areaShare);
    if (!(a > COMFORT.largeArea)) return true;
    while (flashes.length && now - flashes[0] >= COMFORT.windowMs) flashes.shift();
    if (flashes.length >= COMFORT.flashesPerSecond) return false;
    flashes.push(now);
    return true;
  }

  function easeMs(ms) {
    const n = Number(ms);
    return Number.isFinite(n) ? Math.max(COMFORT.minEaseMs, n) : COMFORT.minEaseMs;
  }

  // closed-form exponential ease from (value, at) toward target over dt ms
  function easeTo(t) {
    if (at === null) { at = t; return; }
    const dt = t - at;
    if (!(dt > 0)) return;
    const tau = target < value ? COMFORT.downTauMs : COMFORT.upTauMs;
    value = target + (value - target) * Math.exp(-dt / tau);
    if (Math.abs(value - target) < 1e-4) value = target;
    at = t;
  }

  /** Bring the state up to `t`, crossing the moment the dip ends if it falls in between. */
  function advance(t) {
    if (at !== null && t < at) return;   // a stale clock never moves it backwards
    if (switchAt <= t) {
      easeTo(switchAt);
      target = 1;
      switchAt = Infinity;
    }
    easeTo(t);
  }

  function spectacle(now = clockNow()) {
    advance(now);
    return value;
  }

  function noteDetonation(now = clockNow()) {
    advance(now);
    target = COMFORT.dipLevel;
    switchAt = now + COMFORT.dipHoldMs;
  }

  let detachFeel = null;
  function attachFeel(eventTarget = (typeof window !== 'undefined' ? window : null)) {
    if (detachFeel) return detachFeel;
    if (!eventTarget || typeof eventTarget.addEventListener !== 'function') return () => {};
    const onFeel = (e) => {
      const d = e && e.detail;
      if (d && d.kind === 'detonate') noteDetonation();
    };
    eventTarget.addEventListener('dtrh:feel', onFeel);
    detachFeel = () => {
      try { eventTarget.removeEventListener('dtrh:feel', onFeel); } catch (e) { /* ignore */ }
      detachFeel = null;
    };
    return detachFeel;
  }

  return { allowFlash, easeMs, spectacle, noteDetonation, attachFeel };
}

const shared = createComfort();
export const allowFlash = shared.allowFlash;
export const easeMs = shared.easeMs;
export const spectacle = shared.spectacle;
export const noteDetonation = shared.noteDetonation;
export const attachFeel = shared.attachFeel;
