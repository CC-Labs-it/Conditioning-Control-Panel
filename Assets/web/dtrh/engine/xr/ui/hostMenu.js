/* ============================================================================
 * engine/xr/ui/hostMenu.js - what the browser host lends the headset menu
 * (VR wave 10, lane M).
 *
 * The headset Warren (game/xrWarren.js) shows a row "skip the tutorial" while
 * the tutorial is still ahead of the save, and pressing it asks the host to
 * skip. The save lives in the browser host (webhost/host.js, through
 * webhost/meta.js), which the page itself never holds, so the host lends the
 * menu exactly two calls through this registry and says when they may answer
 * differently:
 *
 *   provideHostMenu({ tutorialOpen(), skipTutorial() })   the host, once
 *   hostMenuChanged()                                    the host, after every save broadcast
 *   hostMenu()                                           the menu: the provider, or null
 *   onHostMenu(fn)                                       the menu: fn(provider) on every change
 *
 * Imported only by webhost/host.js and game/xrWarren.js, both of which load
 * on the web page alone (the browser stand-in host); the desktop app never
 * runs a line of it. No imports, no DOM, no timers.
 * ==========================================================================*/

let provider = null;
const listeners = new Set();

function notify() {
  for (const fn of [...listeners]) {
    try { fn(provider); } catch (e) { /* a listener never breaks the host */ }
  }
}

/** The host lends its calls; returns the withdraw function. */
export function provideHostMenu(p) {
  provider = p || null;
  notify();
  return () => { if (provider === p) { provider = null; notify(); } };
}

/** The save moved: listeners read the calls again. */
export function hostMenuChanged() { notify(); }

/** The live provider, or null when no browser host lent one. */
export function hostMenu() { return provider; }

/** fn(provider) after every change; returns the unsubscribe. */
export function onHostMenu(fn) {
  if (typeof fn !== 'function') return () => {};
  listeners.add(fn);
  return () => listeners.delete(fn);
}

/** Is the tutorial still ahead (false with no provider or on any fault). */
export function tutorialOpen() {
  try { return !!(provider && typeof provider.tutorialOpen === 'function' && provider.tutorialOpen()); } catch (e) { return false; }
}

/** Ask the host to skip it; true when the save took it. */
export function skipTutorial() {
  try { return !!(provider && typeof provider.skipTutorial === 'function' && provider.skipTutorial()); } catch (e) { return false; }
}
