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
