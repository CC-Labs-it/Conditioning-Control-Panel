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

/* ---- lane UPGRADES (Christmas round 2, owner survey 2026-12-16): the four Christmas things the owner picked ----
 * Every number they use lives here, in one place, so the owner can tune them; none of them changes another row's price,
 * pay or pacing. Prices are fixed and shown as written (like the Button Shop's), not scaled by CONFIG.PRICE_SCALE. */
export const SEASON_UPS = Object.freeze({
  /** Snow Shovel, a chip in the Looks row: about a mid-run toy (the shop shows The Deep End at 13,500, Mini Slots at 18,750). */
  shovelPrice: 15000,
  /** What one full pile of knocked-off snow pays, in taps: one tap's worth (rates().manualClick, the pay of a hand tap). */
  shovelTapsPerPile: 1,
  /** One press pays for at most this many full piles, whatever it hit at once. */
  shovelMaxPiles: 3,
  /** Fairy Lights, a chip in the Looks row: priced like the look beside it (Page Colour shows 7,500). */
  lightsPrice: 7500,
  /** Bauble, a Button Shop style: priced like Human Check, the other still face there. */
  baublePrice: 1500,
  /** The second Christmas sticker (x_snow): presses that knocked snow off, in a lifetime. data/content/stickers.js
   *  writes the same number in its `when` ('life.snow:50'); tests/season-ups.test.mjs keeps the two equal. */
  stickerClears: 50,
  /** A press counts toward the sticker only if it knocked off at least this share of one full pile. */
  clearMin: 0.1,
});
/** The ids of the four, as the lifetime mark writes them. The sticker is not bought, so it has no mark. */
export const SEASON_UP_IDS = Object.freeze(['shovel', 'lights', 'bauble']);
/** Where the lifetime mark lives: life.store.season_ups.own = { [id]: 1 }. Both save parsers keep life.store as it is. */
export const SEASON_UPS_KEY = 'season_ups';

/** The ids this player ever bought in a season (the lifetime mark), unknown ids included: a later winter's id survives a
 *  save read by this year's game. Never throws. */
export function seasonMarks(life) {
  const own = life?.store?.[SEASON_UPS_KEY]?.own;
  return own && typeof own === 'object' && !Array.isArray(own) ? Object.keys(own).filter((id) => own[id]) : [];
}
/** A row shows in season for everyone, and off season only for a player who bought that thing in a season. */
export const seasonRowShows = (id, { on = false, life = null } = {}) => !!on || seasonMarks(life).includes(id);
/** Writes the mark for one id; keeps every other key, known or not. Answers true when the mark is new. */
export function markSeasonUp(life, id) {
  if (!life || typeof id !== 'string' || !id) return false;
  life.store ||= {};
  const bag = life.store[SEASON_UPS_KEY] && typeof life.store[SEASON_UPS_KEY] === 'object' ? life.store[SEASON_UPS_KEY] : (life.store[SEASON_UPS_KEY] = {});
  if (!bag.own || typeof bag.own !== 'object' || Array.isArray(bag.own)) bag.own = {};
  if (bag.own[id]) return false;
  bag.own[id] = 1;
  return true;
}
