/* ui/renewal-nudge.js - the Renewal nudge (owner 2026-12-01, beta feedback). When a finished run's New run is pressed
 * on the recap by a player who owns Renewal (a prestige record, in an edition that has Renewal) and can afford at least
 * one star, the Renewal Sky opens first and its own Sign and start begins the run (main.js newRun). Renew already opens
 * the Sky. Pure: P is the prestige API (sim/prestige.js) or null while it is not loaded. */

export function renewNudge({ renewal = false, ended = false, prestige = null, P = null } = {}) {
  if (!renewal || !ended || !prestige || typeof P?.anyAffordable !== 'function') return false;
  try { return !!P.anyAffordable(prestige); } catch { return false; }
}
