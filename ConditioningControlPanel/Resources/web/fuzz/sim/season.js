/* sim/season.js - the one switch for the Christmas update (owner 2026-12-16: a small Christmas update that turns itself
 * off after 6 January, like the winter playlist on the CCP radio). Pure: no DOM, no rng. Everything seasonal asks here,
 * once, when it mounts; nothing seasonal reads a date of its own. The dates are the player's own clock, the same as the
 * CCP winter look, and they name the year on purpose: next winter is a new decision, not a repeat.
 *
 * Preview: `?season=christmas` turns it on and `?season=off` turns it off, only on a local or preview address
 * (ui/perf.js tuneHost), never on the live site. */

import { tuneHost } from '../ui/perf.js';

/** First moment in, first moment out (month is 0-based): 15 Dec 2026 to the end of 6 Jan 2027. */
export const CHRISTMAS_FROM = Object.freeze([2026, 11, 15]);
export const CHRISTMAS_UNTIL = Object.freeze([2027, 0, 7]);

export function isChristmas({ now = new Date(), hostname = globalThis.location?.hostname || '', search = globalThis.location?.search || '' } = {}) {
  if (tuneHost(hostname)) {
    let q = null;
    try { q = new URLSearchParams(search).get('season'); } catch { /* an odd query changes nothing */ }
    if (q === 'christmas') return true;
    if (q === 'off') return false;
  }
  const t = now.getTime();
  return t >= new Date(...CHRISTMAS_FROM).getTime() && t < new Date(...CHRISTMAS_UNTIL).getTime();
}
