/* ============================================================================
 * engine/xr/hands/haptics.js - the one place a controller is made to buzz
 * (VR wave 9, lane H). Pure logic with the clock and the actuators passed in.
 *
 * The call: gamepad.hapticActuators[0].pulse(intensity 0..1, milliseconds),
 * the GamepadHapticActuator extension that three.js r169's own
 * webxr_xr_haptics example uses on WebXR input sources (guarded by
 * 'hapticActuators' in gamepad and a non-empty list). MDN notes that a new
 * pulse() overrides one still playing. Where hapticActuators is missing the
 * standard gamepad.vibrationActuator is tried (pulse, then playEffect
 * 'dual-rumble'), and where nothing exists the call does nothing at all.
 *
 * The rate limit, per hand: no two pulses closer than MIN_GAP_MS (25 a second)
 * unless the new one is stronger than the one still playing, which then wins
 * and replaces it; and never more than MAX_PER_SECOND in any one second, even
 * with stronger pulses cutting in. Intensity 0 (or less) is a stop: it ends a
 * playing pulse at once, bypasses the limit and is not counted.
 * ==========================================================================*/

export const HAPTIC_LIMIT = Object.freeze({ minGapMs: 40, maxPerSecond: 25, maxMs: 2000 });
export const HANDS = Object.freeze(['left', 'right']);

/** The actuator call for one gamepad, or null: (intensity, ms) => void, never throwing. */
export function actuatorOf(gamepad) {
  if (!gamepad) return null;
  try {
    const list = gamepad.hapticActuators;
    const h = list && list.length ? list[0] : null;
    if (h && typeof h.pulse === 'function') return (v, ms) => quiet(h.pulse(v, ms));
    const va = gamepad.vibrationActuator;
    if (va && typeof va.pulse === 'function') return (v, ms) => quiet(va.pulse(v, ms));
    if (va && typeof va.playEffect === 'function') {
      return (v, ms) => quiet(va.playEffect('dual-rumble', { duration: ms, strongMagnitude: v, weakMagnitude: v, startDelay: 0 }));
    }
  } catch (e) { /* a gamepad that throws on read has no haptics */ }
  return null;
}
function quiet(p) { if (p && typeof p.catch === 'function') p.catch(() => {}); }

/**
 * createHaptics({ actuatorFor(hand) -> fn|null, now?, enabled? })
 * pulse(hand, intensity01, ms) -> number of hands that fired; stop(hand); stats().
 * hand is 'left' | 'right' | 'both'.
 */
export function createHaptics({ actuatorFor, now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()),
  enabled = true } = {}) {
  const per = new Map();   // hand -> { at, until, v, ring: number[], ri }
  let fired = 0, dropped = 0;
  function rec(hand) {
    let r = per.get(hand);
    if (!r) {
      r = { at: -Infinity, until: -Infinity, v: 0, ring: new Array(HAPTIC_LIMIT.maxPerSecond).fill(-Infinity), ri: 0 };
      per.set(hand, r);
    }
    return r;
  }
  function one(hand, v, ms, t) {
    const act = actuatorFor ? actuatorFor(hand) : null;
    if (!act) return 0;
    const r = rec(hand);
    if (!(v > 0)) {   // a stop: end what plays now, uncounted
      if (t < r.until) { try { act(0, 1); } catch (e) { /* ignore */ } }
      r.until = t; r.v = 0;
      return 0;
    }
    const close = t - r.at < HAPTIC_LIMIT.minGapMs;
    if (close && !(t < r.until && v > r.v)) { dropped++; return 0; }
    if (t - r.ring[r.ri] < 1000) { dropped++; return 0; }   // 25 already fired inside the last second
    try { act(v, ms); } catch (e) { return 0; }
    r.ring[r.ri] = t; r.ri = (r.ri + 1) % r.ring.length;
    r.at = t; r.until = t + ms; r.v = v;
    fired++;
    return 1;
  }
  function pulse(hand, intensity, ms) {
    if (!enabled) return 0;
    const v = Math.max(0, Math.min(1, Number(intensity) || 0));
    const d = Math.max(1, Math.min(HAPTIC_LIMIT.maxMs, Math.round(Number(ms) || 0)));
    const t = now();
    if (hand === 'both') return one('left', v, d, t) + one('right', v, d, t);
    if (hand !== 'left' && hand !== 'right') return 0;
    return one(hand, v, d, t);
  }
  return {
    pulse,
    stop(hand = 'both') { return pulse(hand, 0, 1); },
    stats() { return { fired, dropped, enabled }; },
    reset() { per.clear(); },
  };
}
