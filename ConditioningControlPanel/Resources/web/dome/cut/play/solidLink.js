/* ============================================================================
 * dome/cut/play/solidLink.js - how the SOLID lane's own parts find each other
 * without play/index.js handing them across (that file is the RULES lane's).
 *
 * index.js makes the bubbles (bubbleLook.js), the pictures (pictures.js) and
 * the cards (cards.js) one after the other with the same THREE namespace, and
 * calls cards.begin() / end() once a frame after it has written the bubbles.
 * Each part puts itself here under that namespace, so the cards' end() can ask
 * the bubble look to add the small cards held inside each bubble, and the
 * bubble look can ask the pictures which layers were lent this frame.
 * A WeakMap: nothing is kept once the page lets the namespace go.
 * ==========================================================================*/

const links = new WeakMap();

/** The link object for one THREE namespace: { bubbles, pictures, cards }, each null until that part is made. */
export function linkOf(THREE) {
  const key = THREE && (typeof THREE === 'object' || typeof THREE === 'function') ? THREE : linkOf;
  let l = links.get(key);
  if (!l) { l = { bubbles: null, pictures: null, cards: null }; links.set(key, l); }
  return l;
}
