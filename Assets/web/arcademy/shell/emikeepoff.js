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

/** A cap on boxes measured per place(). Off-screen nodes do not count against
 *  it: a Lost & Found wall runs past the glass, and capping on DOM order alone
 *  dropped the Peek button that comes after the tiles. */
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
  for (const root of roots || []) {
    if (!root || typeof root.querySelectorAll !== 'function') continue;
    let nodes = [];
    try { nodes = root.querySelectorAll(KEEP_OFF_CONTROLS); } catch (e) { continue; }
    for (const n of nodes) {
      if (out.length >= KEEP_OFF_MAX) break;
      try {
        if (n.closest && n.closest('.arc-emi')) continue;   // her own dock and chips
        const b = n.getBoundingClientRect ? n.getBoundingClientRect() : null;
        if (!b || !(b.width > 0) || !(b.height > 0)) continue;
        if (vw > 0 && vh > 0 && (b.right <= 0 || b.bottom <= 0 || b.left >= vw || b.top >= vh)) continue;
        if (!visible(n, win)) continue;
        out.push(b);
      } catch (e) { /* one odd node never costs the list */ }
    }
  }
  if (o.extra) out.push(o.extra);
  return out;
}

export default { KEEP_OFF_CONTROLS, KEEP_OFF_MAX, screenControlRects };
