/* ============================================================================
 * dome/onboard/load.js - when the title's dark hold lets go (wave 9, step 2).
 * Pure: no three.js, no DOM, so the node tests drive it with a fake clock.
 *
 * The fill marks in main.js are set once per page, but a niche pick re-deals
 * the dome, so the hold reads the deal in hand instead: begin() takes the
 * dealer's count of tiles dealt so far as its base, and the progress is the
 * tiles dealt since then over the tiles on the dome (dealer.counts.dealt). The
 * hold lifts on whichever comes first: the deal is full enough to look good
 * (LOAD.enough of the tiles), or LOAD.capS seconds have passed since the deal
 * began. With pictures off or a stalled feed nothing is dealt, so it lifts at
 * the cap. A pick of the niche already in force deals nothing new (the
 * dealer's switch answers "same"): full() says the deal is already done.
 *
 * While the niche card is up (wait()) nothing lifts: the card holds the dome
 * and the title only shows the deal that is filling behind it.
 * ==========================================================================*/

export const LOAD = Object.freeze({
  enough: 0.6,   // the share of the dome's tiles dealt that looks full
  capS: 12,      // the hold never lasts longer than this from the start of a deal
  minS: 1.5,     // nor shorter, so the title is read and never flickers
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

/**
 * createLoadHold({ now?, enough?, capS?, minS? }) -> { begin, wait, full, step, phase, progress, stats }
 * now() in seconds. step({ dealt, total }) once a frame; it returns true on the frame the hold lifts.
 */
export function createLoadHold({ now = () => (typeof performance !== 'undefined' ? performance.now() / 1000 : 0),
  enough = LOAD.enough, capS = LOAD.capS, minS = LOAD.minS } = {}) {
  let phase = 'idle';          // idle | card | filling | lifted
  let base = 0, at = 0, progress = 0, isFull = false, by = null, why = null, liftedAfterS = null;
  const counts = { begins: 0, lifts: 0, byFill: 0, byCap: 0 };

  return {
    /** A deal starts (the session's start, or a niche pick): dealt is the dealer's count now. */
    begin(dealt = 0, reason = 'start') {
      base = Math.max(0, Number(dealt) || 0);
      at = now(); progress = 0; isFull = false; by = null; why = reason; liftedAfterS = null;
      phase = 'filling';
      counts.begins++;
    },
    /** The niche card is up: the deal behind it shows on the bar, and nothing lifts until a pick begins a deal. */
    wait() { phase = 'card'; },
    /** The deal in hand needs nothing more (the pick was the niche already on the dome). */
    full() { isFull = true; },
    /** One frame. Returns true on the frame the hold lifts. */
    step({ dealt = 0, total = 0 } = {}) {
      if (phase === 'idle' || phase === 'lifted') return false;
      const d = Number(dealt) || 0;
      if (d < base) base = 0;   // a density pick built a new dealer, whose count starts again
      progress = isFull ? 1 : total > 0 ? clamp01((d - base) / total) : 0;
      if (phase === 'card') return false;
      const s = now() - at;
      if (s < minS) return false;
      if (progress >= enough || s >= capS) {
        phase = 'lifted';
        by = progress >= enough ? 'fill' : 'cap';
        liftedAfterS = Math.round(s * 10) / 10;
        counts.lifts++;
        if (by === 'fill') counts.byFill++; else counts.byCap++;
        return true;
      }
      return false;
    },
    /** The session ended: back to idle. */
    reset() { phase = 'idle'; progress = 0; isFull = false; },
    get phase() { return phase; },
    get progress() { return progress; },
    get holding() { return phase === 'card' || phase === 'filling'; },
    stats: () => ({ phase, why, progress: Math.round(progress * 100) / 100, by, liftedAfterS, ...counts }),
  };
}

/** The 2D entry page's fill line (index.html #note-fill), from main.js's fill marks. Pure. */
export function fillLine(fill, { dealt = 0, total = 0, pictures = true } = {}) {
  const f = fill || {};
  if (f.boot == null) return 'waking up';
  if (f.presets == null) return 'reading your niche';
  if (f.media == null) return 'asking for pictures';
  if (!pictures) return 'no pictures tonight, it opens in the headset anyway';
  if (f.allTiles != null) return 'full, it opens in the headset';
  if (f.firstTile == null) return 'hanging the first picture';
  const n = Math.min(Number(dealt) || 0, total || 0);
  return total > 0 ? `filling the dome, ${n} of ${total}` : 'filling the dome';
}
