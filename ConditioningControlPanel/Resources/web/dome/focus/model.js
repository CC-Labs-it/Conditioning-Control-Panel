/* ============================================================================
 * dome/focus/model.js - when a tile is watched, and how far the lights go down
 * (lane A, point 5). Pure, no three.js: node tests drive it with numbers.
 *
 * The head's line of sight resting inside one tile for DWELL_S focuses it;
 * looking away for RELEASE_S lets it go unless it is pinned. A trigger press on
 * a tile focuses and pins it; a second press on the pinned tile unpins it (it
 * stays watched until the eyes leave). The tile the gaze has rested on for
 * WARM_S is "warm": a video there starts waking before the focus lands, so it
 * is live from its poster about half a second after the second is up.
 *
 * The dim is the desktop Lights Down curve: in toward the ceiling with a 1.1 s
 * time constant (about 63 percent of the way in 1.1 s), out with 0.4 s; the
 * ceiling is 0.64 at the start of a session and rises to 0.85 with depth.
 *
 * Wave 12: a tile pushed away with the stick (pushAway) is not pulled forward
 * again by the gaze resting on it: the gaze has to leave it for LEAVE_S first
 * and then dwell on it anew. A trigger press still pulls it at once.
 * ==========================================================================*/

export const FOCUS = Object.freeze({
  dwellS: 1.0, releaseS: 0.6, warmS: 0.25,
  dimInTau: 1.1, dimOutTau: 0.4, ceilShallow: 0.64, ceilDeep: 0.85,
  leaveS: 0.5,   // wave 12: how long the gaze must be off a pushed-away tile before it may pull it again
});

/** The Lights Down ceiling for a depth normalised 0 (session start) .. 1 (deepest). */
export function dimCeiling(depthN) {
  const d = depthN < 0 ? 0 : depthN > 1 ? 1 : depthN;
  return FOCUS.ceilShallow + (FOCUS.ceilDeep - FOCUS.ceilShallow) * d;
}

/** One frame of the dim toward `target`: exponential, 1.1 s going in, 0.4 s coming out. */
export function stepDim(cur, target, dt) {
  const tau = target > cur ? FOCUS.dimInTau : FOCUS.dimOutTau;
  return cur + (target - cur) * (1 - Math.exp(-Math.max(0, dt) / tau));
}

export function createFocusModel() {
  let focused = -1, pinned = false, cand = -1, candT = 0, awayT = 0;
  let pushed = -1, pushedAwayT = 0;   // wave 12: the tile the stick pushed away, and how long the gaze has been off it
  return {
    get focused() { return focused; },
    get pinned() { return pinned; },
    get warm() { return cand >= 0 && candT >= FOCUS.warmS && cand !== focused && cand !== pushed ? cand : -1; },
    get candidate() { return cand; },
    get pushed() { return pushed; },
    /** One frame: `gaze` is the tile the line of sight rests in (or -1). Returns true when the focus changed. */
    update(dt, gaze) {
      const before = focused, beforePin = pinned;
      const d = Math.max(0, dt || 0);
      if (gaze !== cand) { cand = gaze; candT = 0; } else candT += d;
      if (pushed >= 0) {
        // the pushed tile stays refused while the eyes rest on it; once they have been off it for LEAVE_S the
        // refusal ends, and coming back starts a fresh dwell (cand changed, so candT restarted)
        if (gaze === pushed) pushedAwayT = 0;
        else if ((pushedAwayT += d) >= FOCUS.leaveS) { pushed = -1; pushedAwayT = 0; }
      }
      if (focused >= 0) {
        if (gaze === focused) awayT = 0;
        else {
          awayT += d;
          if (!pinned && awayT >= FOCUS.releaseS) { focused = -1; awayT = 0; }
        }
      }
      if (!pinned && cand >= 0 && cand !== focused && cand !== pushed && candT >= FOCUS.dwellS) { focused = cand; awayT = 0; }
      return focused !== before || pinned !== beforePin;
    },
    /** A trigger press on tile i: focus and pin it, or unpin it when it is the pinned one. Lifts a push at once. */
    press(i) {
      if (i < 0) return false;
      if (i === pushed) { pushed = -1; pushedAwayT = 0; }
      if (i === focused && pinned) { pinned = false; awayT = 0; return true; }
      focused = i; pinned = true; awayT = 0;
      return true;
    },
    /** Let go of everything (a page turn, a rebuild). */
    release() { focused = -1; pinned = false; awayT = 0; cand = -1; candT = 0; pushed = -1; pushedAwayT = 0; },
    /**
     * The stick pushed the watched tile away (a page turn): let go like release(), and refuse the gaze on tile i
     * (the watched one, else the one the eyes were settling on) until it has left that tile and come back.
     */
    pushAway(i = focused >= 0 ? focused : cand) {
      focused = -1; pinned = false; awayT = 0; cand = -1; candT = 0;
      pushed = i >= 0 ? i : -1; pushedAwayT = 0;
      return pushed;
    },
  };
}
