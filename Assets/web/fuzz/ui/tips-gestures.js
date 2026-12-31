/* ui/tips-gestures.js - what the phone's gesture tips point at (ui/tips.js, ui/tips-schedule.js PHONE_GESTURE_TIPS).
 * Pure over the elements handed in, so the choice is tested without a page. */

/** Resting states of a cockpit object the player can pinch (ui/cockpit.js stateOf): a prop, a skill toy at its small
 *  size, or one already left at a free size. Docked, tag, open, grown and big are not a resting picture in a slot. */
export const PINCH_STATES = Object.freeze(['prop', 'small', 'free']);

const onScreen = (r, win) => !!r && r.left >= 0 && r.top >= 0 && r.right <= win.innerWidth && r.bottom <= win.innerHeight;

/** The first object standing in a slot at rest, whole on screen, or null. */
export function gestureObject(list, rectOf, win) {
  for (const el of list || []) {
    if (el.classList?.contains('min') || el.classList?.contains('door')) continue;
    if (!PINCH_STATES.includes(el.dataset?.phoneState)) continue;
    if (onScreen(rectOf(el), win)) return el;
  }
  return null;
}

/** The first pill in the bottom strip whose feature has made a sound, whole on screen, or null. With anywhere, the
 *  first such pill even scrolled out of view along the strip (the tip brings it into view when it shows). */
export function soundPill(list, rectOf, win, hasSound, { anywhere = false } = {}) {
  let first = null;
  for (const el of list || []) {
    const owner = el.dataset?.fzOwner;
    if (!owner || !hasSound(owner)) continue;
    if (onScreen(rectOf(el), win)) return el;
    first ??= el;
  }
  return anywhere ? first : null;
}

/* ---- the clutter tip (owner 2026-11-30: "Too much on screen? Tap a tab to hide it. Tap again to bring it back.") ---- */

/** Cockpit states that are not out on the page: docked in the strip, or folded to a round tag. Everything else (a prop, a
 *  skill toy small or grown, a free or big size, an opened timed toy) stands on the page. */
export const NOT_OUT = Object.freeze(['docked', 'tag']);
export const isOut = (state) => !!state && !NOT_OUT.includes(state);
/** How many cockpit objects are out on the page. objs: [{ state }] (the pile's card, the power-up strip and the banners
 *  are not cockpit objects, so they never come in). */
export const clutterCount = (objs) => (objs || []).filter((o) => isOut(o?.state)).length;
/** Which kind of thing the tip points at first: hiding a passive picture or screen loses the least. */
export const CLUTTER_KIND_ORDER = Object.freeze(['passive', 'alive', 'skill', 'timed']);
const kindRank = (k) => { const i = CLUTTER_KIND_ORDER.indexOf(k); return i < 0 ? CLUTTER_KIND_ORDER.length : i; };

/** The tab the clutter tip points at: a lit pill in the bottom strip whose thing is out on the page, a passive one first,
 *  whole on screen. With anywhere, the best such pill even scrolled out along the strip (the tip brings it in when it
 *  shows, like the volume tip). pills: the strip's chips (dataset.fzOwner, class 'on' while the thing is not docked);
 *  objs: [{ owner, state, kind }]. */
export function clutterPill(pills, objs, rectOf, win, { anywhere = false } = {}) {
  const rank = new Map();
  for (const o of objs || []) if (o?.owner && isOut(o.state)) rank.set(o.owner, Math.min(rank.get(o.owner) ?? Infinity, kindRank(o.kind)));
  let seen = null, any = null;
  for (const el of pills || []) {
    const owner = el?.dataset?.fzOwner;
    if (!owner || !el.classList?.contains('on') || !rank.has(owner)) continue;
    const r = rank.get(owner);
    if (!any || r < any.r) any = { el, r };
    if (onScreen(rectOf(el), win) && (!seen || r < seen.r)) seen = { el, r };
  }
  if (!anywhere) return seen?.el || null;
  return seen && seen.r <= (any?.r ?? Infinity) ? seen.el : any?.el || null;
}

/** The player hid something with its tab: a tap on a lit pill, and that pill went dark soon after (the cockpit docked
 *  its thing). A held pill (the volume card) docks nothing, so it never counts. tap: { lit, at } read at the tap;
 *  litNow: the pill's class now. */
export const HIDE_TAP_MS = 1500;
export const hidTab = (tap, litNow, now) => !!tap && !!tap.lit && !litNow && now - tap.at <= HIDE_TAP_MS;

/** Two fingers down on the SAME cockpit object: the player found the pinch. Two thumbs on the main button, or one finger
 *  on each of two things, is not a pinch and must not cancel the tip before it ever shows. */
export function pinchFound(touches, sel = '#l-side .dk[data-phone-state]') {
  const on = [...(touches || [])].map((t) => t?.target?.closest?.(sel)).filter(Boolean);
  return on.some((el, i) => on.indexOf(el) !== i);
}

/** How far to scroll the strip so the pill stands whole in it, `pad` px in from the nearer edge (0 when it already does). */
export function stripShift(pill, strip, pad = 12) {
  if (!pill || !strip) return 0;
  if (pill.left < strip.left + pad) return pill.left - strip.left - pad;
  if (pill.right > strip.right - pad) return pill.right - strip.right + pad;
  return 0;
}
