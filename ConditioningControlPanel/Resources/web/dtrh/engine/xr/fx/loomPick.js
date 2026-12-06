/* ============================================================================
 * engine/xr/fx/loomPick.js - every headset spiral comes out of the Loom
 * (VR wave 9b, lane G).
 *
 * THE LAW. The owner's standing rule is that every game's spirals are woven by
 * the Loom, never a stock picture. The flat page hands the headset whatever its
 * picker chose (engine/loomSpirals.js): a live wrapper { loom, params, href }
 * while the Descent's book is set and the page can weave, or a plain url when it
 * cannot (a bundled sp1..7 gif, a saved Loom spiral's gif with no params, the
 * player's custom spiral, the veil's spiral.png). loomFor() turns ANY of those
 * into Loom params, so the headset disc always weaves:
 *
 *   'loom'    the pick already was a wrapper: its own params;
 *   'saved'   a saved Loom spiral, found by its url in the Loom list, redrawn
 *             from its params sidecar (or a saved wrapper);
 *   'book'    a stock picture, replaced by a weave from the run's own book (the
 *             Descent's chamber colours) through the same pickSpiral() door;
 *   'surprise' no book and no saved params: the Loom's own randomParams2 (its
 *             dice button), kept per url so one picture always maps to one weave.
 *
 * THE COUNTER. window.__dtrhVR.spiral = { woven, pictures, lastSource,
 * lastRender } tells the director, from the real device, which path ran:
 * `woven` counts discs that took a weave, `pictures` counts any disc that drew a
 * picture instead (none can since this wave: the field stays at 0 as the proof),
 * lastSource is one of the names above and lastRender is 'gl' (the Loom's WebGL
 * field) or '2d' (its own 2D fallback frame, used when the headset could not get
 * a second WebGL context). No url ever goes into it.
 * ==========================================================================*/

import { getLoomSpirals, pickSpiral } from '../../loomSpirals.js';
import { randomParams2 } from '../../../shared/loomField.js';

export const spiralCounter = { woven: 0, pictures: 0, lastSource: null, lastRender: null };

/** Put the counter on window.__dtrhVR (the session's debug block) when there is one. */
export function publishSpiralCounter() {
  try {
    if (typeof window === 'undefined') return;
    const d = window.__dtrhVR;
    if (d && d.spiral !== spiralCounter) d.spiral = spiralCounter;
  } catch (e) { /* no page */ }
}

/** Book one disc's source and how it was drawn. */
export function noteSpiral(source, render, picture = false) {
  if (picture) spiralCounter.pictures++;
  else spiralCounter.woven++;
  spiralCounter.lastSource = source || null;
  spiralCounter.lastRender = render || null;
  publishSpiralCounter();
}

const SURPRISE_KEEP = 16;
const surprises = new Map();   // picture key -> params (oldest dropped past SURPRISE_KEEP)
const BOOK_TRIES = 6;

/**
 * Loom params for any spiral pick. Returns { params, source } and never null.
 * The doors are injectable for tests: pick() is loomSpirals.pickSpiral, saved() its Loom list,
 * random() the Loom's randomParams2.
 */
export function loomFor(src, { pick = pickSpiral, saved = getLoomSpirals, random = randomParams2 } = {}) {
  if (src && typeof src === 'object' && src.loom && src.params && typeof src.params === 'object') {
    return { params: src.params, source: src.saved ? 'saved' : 'loom' };
  }
  const url = typeof src === 'string' ? src : (src && typeof src === 'object' && typeof src.href === 'string' ? src.href : null);
  if (url) {
    let list = [];
    try { list = saved() || []; } catch (e) { list = []; }
    for (let i = 0; i < list.length; i++) {
      const s = list[i];
      if (s && s.url === url && s.params && typeof s.params === 'object') return { params: s.params, source: 'saved' };
    }
  }
  // a stock picture: weave what the run's book would have drawn (the picker mixes the player's saved weaves in)
  for (let i = 0; i < BOOK_TRIES; i++) {
    let w = null;
    try { w = pick(); } catch (e) { w = null; }
    if (w && typeof w === 'object' && w.loom && w.params && typeof w.params === 'object') {
      return { params: w.params, source: w.saved ? 'saved' : 'book' };
    }
  }
  const key = url || '(none)';
  let p = surprises.get(key);
  if (!p) {
    p = random();
    surprises.set(key, p);
    if (surprises.size > SURPRISE_KEEP) surprises.delete(surprises.keys().next().value);
  }
  return { params: p, source: 'surprise' };
}
