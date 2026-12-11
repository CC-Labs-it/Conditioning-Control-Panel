/* ============================================================================
 * engine/xr/hands/ripple.js - the Ripple from a controller button (VR wave 9,
 * lane H).
 *
 * On the flat page the Ripple is the right mouse button: game/chaosRun.js
 * listens for pointerdown on window in the capture phase (onPointerDownGlobal)
 * and, for button 2, checks the run state, the freeze, the focus cost, the
 * bubbles or flash clips near the point, then speaks the teach line, casts the
 * wave (and the skipping stone's two more) and flings the flashes. In the
 * headset nothing sends a right button, so a grip or lower face press sends
 * exactly that: one right-button pointerdown at the field px where that
 * controller's ray meets the field, dispatched on window, carrying the
 * controller's ray as e.dtrhXr like every other headset pointer event. Only
 * window listeners see it, as only window listeners decide a right click
 * today; no element is pressed and nothing on the page changes beyond what a
 * right click there would do.
 * ==========================================================================*/

export const RIPPLE_POINTER_BASE = 7200;   // synthetic ids, clear of the mouse and of domPointer's 7100 + i

/** One right-button press at field px (x, y) on win. Returns true when it was dispatched. */
export function sendRipple(win, x, y, { pointerId = 0, payload = null } = {}) {
  if (!win || typeof win.dispatchEvent !== 'function' || !isFinite(x) || !isFinite(y)) return false;
  const init = {
    bubbles: true, cancelable: true, composed: true, clientX: x, clientY: y, screenX: x, screenY: y,
    button: 2, buttons: 2, pointerId: RIPPLE_POINTER_BASE + (pointerId | 0), pointerType: 'mouse', isPrimary: true,
    width: 1, height: 1, pressure: 0.5,
  };
  let ev = null;
  try {
    const Ctor = typeof PointerEvent === 'function' ? PointerEvent : null;
    if (Ctor) ev = new Ctor('pointerdown', { ...init, view: win });
  } catch (e) { ev = null; }
  if (!ev) {
    // no PointerEvent (a node test): a plain Event with the same fields
    ev = new Event('pointerdown', { bubbles: true, cancelable: true });
    for (const k of ['clientX', 'clientY', 'screenX', 'screenY', 'button', 'buttons', 'pointerId', 'pointerType', 'isPrimary']) {
      try { Object.defineProperty(ev, k, { value: init[k], configurable: true }); } catch (e) { /* ignore */ }
    }
  }
  ev.dtrhXr = payload;
  ev.dtrhRipple = true;
  try { win.dispatchEvent(ev); } catch (e) { return false; }
  return true;
}
