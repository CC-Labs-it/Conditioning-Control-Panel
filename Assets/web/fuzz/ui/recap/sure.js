/* ui/recap/sure.js - the recap's leave confirm (owner 2026-12-01: "add a confirm button telling them they cannot go
 * back to this recap card, are they sure?"). Renew and New run first ask inline on the card; "Yes, go on" goes,
 * "Not yet" leaves the card as it was. The same on every layout, calm or not (no animation). Pure state, no DOM. */

export const RECAP_SURE = Object.freeze({
  ask: "You can't come back to this card. Sure?",
  yes: 'Yes, go on',
  no: 'Not yet',
});

/** press(action): the first press asks and returns false (nothing runs). yes(): runs the asked action and returns true.
 *  no(): forgets it. pending: the action waiting for an answer, or null. */
export function createSure() {
  let pending = null;
  return {
    get pending() { return pending; },
    press(action) { if (typeof action !== 'function') return false; pending = action; return false; },
    yes() { const a = pending; pending = null; if (!a) return false; a(); return true; },
    no() { pending = null; },
  };
}
