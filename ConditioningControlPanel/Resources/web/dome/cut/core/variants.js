/* ============================================================================
 * dome/cut/core/variants.js - pass 25 (director): the two special cards, the
 * one contract lanes LEVELS and TARGETS share. Pure: no three.js, no DOM.
 *
 * The owner: "Cards with 3d black bars on top with the triggers written on
 * them that cover some cards - we shoot those 3 times ... each hit makes one
 * of the black bars visibly jump off", and "cards that act wild, changing
 * direction quickly and unpredictably while they come down toward us".
 *
 * A plan entry of type 'card' that is a LONE card may carry `variant`:
 *   'barred'  three black bars lie across the picture, a trigger word on each.
 *             A hit knocks one bar off; the third hit knocks the last bar off
 *             and breaks the card with it (BARRED.hits).
 *   'wild'    a deep purple card that darts, pauses and darts again on its way.
 * The three cards a flash bubble throws are always plain. The sync lane deals
 * the variant (sync/deal.js), the play lane gives it its body and its rules.
 *
 * The address switch `variant=` is for testing: off (none), barred or wild
 * (every lone card is that one). Anything else leaves the level's own deal.
 * ==========================================================================*/

export const VARIANTS = Object.freeze(['barred', 'wild']);
export const BARRED = Object.freeze({ hits: 3 });

/** The `variant=` switch of an address's query: 'off', 'barred', 'wild', or null when the level's own deal stands. */
export function forcedVariant(search) {
  const m = /[?&]variant=([a-z]+)/i.exec(String(search || ''));
  if (!m) return null;
  const v = m[1].toLowerCase();
  return v === 'off' || VARIANTS.includes(v) ? v : null;
}

/** Whether a plan entry is a lone card (the only kind that may be special). */
export function isLoneCard(e) {
  return !!e && e.type === 'card' && !e.kind;
}

/** The variant a plan entry plays as: the switch when one is set, else the entry's own, else null (a plain card). */
export function variantOf(e, forced = null) {
  if (!isLoneCard(e)) return null;
  if (forced === 'off') return null;
  if (forced && VARIANTS.includes(forced)) return forced;
  return VARIANTS.includes(e.variant) ? e.variant : null;
}
