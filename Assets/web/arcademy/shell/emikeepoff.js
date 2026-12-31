/* ============================================================================
 * shell/emikeepoff.js - WHAT EMI MAY NOT STAND ON, OFF THE CAMPUS, ON A PHONE.
 *
 * The campus already hands EMI its doors (shell.js "EMI KEEPS OFF THE DOORS",
 * emi/widget.js "EMI KEEPS OFF THE ALLEY"). Inside a room nothing did, and on a
 * 390px glass her body - the one thing on her layer that takes a pointer - sat
 * across the Sort door's Back button and five keys of the Daily Trigger
 * keyboard (ccp-bugs #1956 sweep). This answers the boxes for every OTHER
 * screen: the visible controls under the screen and the topbar, plus the phone
 * app's Leave pill (core/device.js hostPillRect) so a slide never parks her on
 * that either. The widget's slide, its session-only rule and "the player
 * out-ranks the rule" are unchanged - this file only measures.
 *
 * IMPORT SAFETY: nothing touches document or window at module scope.
 * ==========================================================================*/

/** What counts as a control she must keep off. `[data-emi-keepoff]` is the
 *  seam for a screen's own must-see area that is not a control - the Daily
 *  Trigger's letter grid, where she hid the letters being typed. */
export const KEEP_OFF_CONTROLS = 'button, a[href], input, select, textarea, [role="button"], [data-emi-keepoff]';

/** A board that MOVES under her (Lost & Found's wall: tiles drifting by
 *  transform) is one box, its own rect, and nothing inside it is measured. Tile
 *  by tile, the least-covered spot changed every time the rows slid and she
 *  hopped between corners (round 5). */
export const KEEP_OFF_REGION = '[data-emi-keepoff-region]';

/** A cap on boxes measured per place(). Only boxes that land on the glass are
 *  counted against it - an off-screen node is skipped BEFORE the cap is read -
 *  so a long list that runs past the glass never crowds out what comes after. */
export const KEEP_OFF_MAX = 200;

function visible(n, win) {
  try {
    if (n.hidden) return false;
    if (win && typeof win.getComputedStyle === 'function') {
      const cs = win.getComputedStyle(n);
      if (cs && (cs.display === 'none' || cs.visibility === 'hidden')) return false;
    }
  } catch (e) { /* a double with no styles is visible */ }
  return true;
}

function inside(n, sel) {
  try { return !!(n && n.closest && n.closest(sel)); } catch (e) { return false; }
}

/**
 * The visible controls under `roots`, in viewport px.
 * @param {Array<Object>} roots   DOM nodes to search (nulls are skipped)
 * @param {Object=} opts
 * @param {Object=} opts.extra    one more box to append (the host pill), or null
 * @param {Object=} opts.win      window, for getComputedStyle (optional)
 * @returns {Array<Object>} rects
 */
export function screenControlRects(roots, opts) {
  const o = opts || {};
  const out = [];
  const win = o.win || (typeof window !== 'undefined' ? window : null);
  const vw = Number(win && win.innerWidth) || 0;
  const vh = Number(win && win.innerHeight) || 0;
  const take = (n) => {
    try {
      if (inside(n, '.arc-emi')) return;   // her own dock and chips
      const b = n.getBoundingClientRect ? n.getBoundingClientRect() : null;
      if (!b || !(b.width > 0) || !(b.height > 0)) return;
      if (vw > 0 && vh > 0 && (b.right <= 0 || b.bottom <= 0 || b.left >= vw || b.top >= vh)) return;
      if (!visible(n, win)) return;
      if (out.length < KEEP_OFF_MAX) out.push(b);
    } catch (e) { /* one odd node never costs the list */ }
  };
  for (const root of roots || []) {
    if (!root || typeof root.querySelectorAll !== 'function') continue;
    let regions = [];
    let nodes = [];
    try { regions = root.querySelectorAll(KEEP_OFF_REGION); } catch (e) { regions = []; }
    try { nodes = root.querySelectorAll(KEEP_OFF_CONTROLS); } catch (e) { continue; }
    for (const r of regions) take(r);
    for (const n of nodes) {
      if (out.length >= KEEP_OFF_MAX) break;
      if (inside(n, KEEP_OFF_REGION)) continue;
      take(n);
    }
  }
  if (o.extra) out.push(o.extra);
  return out;
}

/**
 * Does this batch of MutationRecords change what she must keep off? Only an
 * ELEMENT added or removed that is (or holds) a control or a marked area, and
 * is not inside a moving region. A clock's text, a typed letter (text nodes),
 * attribute churn and a drifting wall's tiles are not - re-placing on those
 * ran place() about once a second and, with no clear spot, moved her.
 */
export function mutationsMatter(records) {
  const isEl = (n) => !!n && n.nodeType === 1;
  const holds = (n) => {
    try {
      if (n.matches && n.matches(KEEP_OFF_CONTROLS + ', ' + KEEP_OFF_REGION)) return true;
      return !!(n.querySelector && n.querySelector(KEEP_OFF_CONTROLS + ', ' + KEEP_OFF_REGION));
    } catch (e) { return false; }
  };
  for (const rec of records || []) {
    if (!rec || rec.type !== 'childList') continue;
    if (inside(rec.target, KEEP_OFF_REGION)) continue;
    for (const list of [rec.addedNodes, rec.removedNodes]) {
      for (const n of list || []) if (isEl(n) && holds(n)) return true;
    }
  }
  return false;
}

export default { KEEP_OFF_CONTROLS, KEEP_OFF_REGION, KEEP_OFF_MAX, screenControlRects, mutationsMatter };
