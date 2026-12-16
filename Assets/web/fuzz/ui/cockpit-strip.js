/* ui/cockpit-strip.js - the order of the phone cockpit's bottom strip, rules with no page (lane T of the T&C phone beta
 * layout fix round, 2026-12-01, handoff-1130/tc-playtest/FIX-BRIEF.md call 6 and the picture pill part of call 4).
 * Owner: a new toy or game tile arrives on the LEFT as the most recent, so the oldest are the ones you scroll to; a long
 * press enters a rearrange mode like the iPhone home screen (the tiles wiggle, the device vibrates where it can, a tile is
 * dragged to a new place); the player's order is saved with the run and survives a reload; a tile that arrives later still
 * enters on the left; the tiles never change order while a finger is near them. ui/cockpit.js does the page side. */

/** A press held this long on a tile opens its volume card (ui/dock-volume.js HOLD_OPEN_MS, owner 2026-11-29) or, on a
 *  tile with no sound, enters the rearrange mode. */
export const ARRANGE_HOLD_MS = 500;
/** Held on past the volume card this long in all, it enters the rearrange mode as well (the iPhone's own two steps: a
 *  quick-action menu first, then the wiggle). */
export const ARRANGE_LONG_MS = 900;
/** A finger that moves further than this after the hold has fired starts dragging the tile (rearrange mode). */
export const ARRANGE_DRAG_SLOP = 8;
/** Untouched this long, the rearrange mode ends by itself (there is no Done button: no new words on the phone). */
export const ARRANGE_IDLE_MS = 8000;
/** The device's buzz on entering the mode, in ms (navigator.vibrate; iOS Safari has none and the wiggle is the signal). */
export const ARRANGE_BUZZ_MS = 12;
/** A finger closer than this (px) above the strip counts as near it: no tile moves while one is there. */
export const NEAR_PX = 56;
/** After the last finger near the strip lifts, its order waits this long before it may change. */
export const NEAR_HOLD_MS = 600;
/** Saved under this key in the phone layouts (ui/app.js extras.phoneLayouts), with the run's seed. */
export const STRIP_ORDER_KEY = 'cockpit:strip';

const uniq = (a) => [...new Set(a)];

/** Pure: the order to draw. present = the tiles' keys in the order they arrived (oldest first); saved = the remembered
 *  order (newest first) or null. A key the saved order knows keeps its place among the others; a key it does not know is
 *  new and goes on the left, the most recent first. Answers the keys, left to right. */
export function stripOrder(present = [], saved = null) {
  const here = uniq(present);
  const known = Array.isArray(saved) ? uniq(saved).filter((k) => here.includes(k)) : [];
  const fresh = here.filter((k) => !known.includes(k)).reverse();
  return [...fresh, ...known];
}

/** Pure: the order to save. shown = the strip now, left to right; saved = the old saved order. Keys saved earlier but not
 *  on the strip now (a load still under way, an object that comes back later) keep their place: each goes right after the
 *  nearest key before it in the old order that is still there, or first. */
export function mergeOrder(shown = [], saved = null) {
  const out = uniq(shown);
  const old = Array.isArray(saved) ? uniq(saved) : [];
  for (let i = 0; i < old.length; i++) {
    const k = old[i];
    if (out.includes(k)) continue;
    let at = 0;
    for (let j = i - 1; j >= 0; j--) { const p = out.indexOf(old[j]); if (p >= 0) { at = p + 1; break; } }
    out.splice(at, 0, k);
  }
  return out;
}

/** Pure: the saved order for this run. value = what the layouts hold ({ seed, order }); a different run's order is not
 *  this run's, so a new run starts with none. */
export function savedOrderFor(value, seed) {
  if (!value || typeof value !== 'object' || !Array.isArray(value.order)) return null;
  if (seed != null && value.seed != null && value.seed !== seed) return null;
  return value.order.filter((k) => typeof k === 'string' && k.length < 200).slice(0, 400);
}

/** Pure: whether the strip may change order now. fingers = the touches down now ({ x, y }); stripTop = the strip's top
 *  edge (CSS px); lastNear = when a finger was last near it; t = now. */
export function stripCalm({ fingers = [], stripTop = Infinity, lastNear = -Infinity, t = 0, near = NEAR_PX, hold = NEAR_HOLD_MS } = {}) {
  if (fingers.some((f) => f && f.y >= stripTop - near)) return false;
  return t - lastNear >= hold;
}

/** Pure: the index a dragged tile lands on. centres = the other tiles' centre x (left to right, the dragged one left
 *  out); x = the finger's x. */
export function dropIndex(centres = [], x = 0) {
  const i = centres.findIndex((c) => x < c);
  return i < 0 ? centres.length : i;
}

/** Pure: what a held press on a tile does at time `held` ms after it began. sound = its volume card opened at the hold;
 *  moved = the finger travelled past the slop since the hold fired. Answers 'wait', 'volume' (leave the card be) or
 *  'arrange'. */
export function holdStep({ held = 0, sound = false, moved = false, hold = ARRANGE_HOLD_MS, long = ARRANGE_LONG_MS } = {}) {
  if (held < hold) return 'wait';
  if (!sound || moved || held >= long) return 'arrange';
  return 'volume';
}
