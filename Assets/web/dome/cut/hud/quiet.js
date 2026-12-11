/* ============================================================================
 * dome/cut/hud/quiet.js - the quiet room of theater mode (lane HOUSE, round 9).
 * Pure: no three.js, no DOM; node tests read it bare.
 *
 * In every theater mode (cut.theater: 'watch', 'bubbles', 'deeper') the hud
 * shows no score, no corner score, no streak meter and no hit marks, and the
 * waveform under the video is soft. In 'watch' and 'deeper' the room's beat
 * nudge is off as well (the director's defaults: with nothing to do for up to
 * twenty minutes, the room should not move round the viewer on every kick).
 * Both stay one flip away in the options the owner already uses (`wave`,
 * `nudge`): once he flips one while such a run is on, his pick holds for the
 * rest of the page's life in those modes, and play keeps its own as before.
 *
 *   createQuietChoice({ quiet, when }) -> { value(mode, stored), flipped(mode), get touched }
 *     quiet  the value a quiet run starts with ('soft', 'off')
 *     when   (mode) -> true for the modes that start quiet
 *   value()  the choice in force: stored in play (and in a quiet mode once he flipped it), else quiet
 *   flipped() call it when the option changes: it counts only during a quiet mode
 * ==========================================================================*/

/** The modes whose waveform starts soft (every theater mode) and whose beat nudge starts off (watch and deeper). */
export const quietWave = (mode) => mode === 'watch' || mode === 'bubbles' || mode === 'deeper';
export const quietNudge = (mode) => mode === 'watch' || mode === 'deeper';
export const QUIET = Object.freeze({ wave: 'soft', nudge: 'off' });

export function createQuietChoice({ quiet, when }) {
  let touched = false;
  return {
    value(mode, stored) { return when(mode) && !touched ? quiet : stored; },
    flipped(mode) { if (when(mode)) touched = true; },
    get touched() { return touched; },
  };
}

/** What the hud shows of the game in a mode: the score parts and the hit marks only in play. Pure. */
export function hudParts(theater) {
  const on = !theater;
  return { score: on, corner: on, meter: on, marks: on, targets: on };
}
