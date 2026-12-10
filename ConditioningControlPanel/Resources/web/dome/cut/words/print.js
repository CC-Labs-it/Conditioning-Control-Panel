/* ============================================================================
 * dome/cut/words/print.js - the performance's printed words (round 9, lane
 * STAGE: theater mode 'deeper', contract ROUND 9). Pure: no three.js, no DOM.
 *
 * In 'deeper' the words lane prints three of the performance's cues flat on
 * the video for their span, the way a shooter word prints before it flies:
 * a text held SHOW.printS or longer (the author's words), a label (a webcam
 * span the headset cannot police, "don't blink") and a say (a speak prompt's
 * cue). They never fly and are never targets. Two or more at once stack, each
 * on its own row, and never overlap. A print rises in over PATH.showFadeS and
 * goes over PRINT.fadeS after its end, never a cut.
 * ==========================================================================*/

import { SHOW } from '../core/contract.js';
import { PATH, facing, textHalfWidth } from './cursor.js';
import { pointAt } from './plan.js';

export const PRINT = Object.freeze({
  rows: 4,                    // the most prints at once (the drawing has four word slots)
  rowDeg: 6.5,                // one row under the other, this far apart (a printed letter is about 4 degrees tall)
  highK: 0.15,                // the first row sits this share of the picture's half height above its middle (look d3: the videos' own captions sit in the lower half)
  fadeS: 0.45,                // a print goes over this after its end
  hK: 0.85,                   // a print's letters, a share of a shooter word's on the video (quieter, it stays longer)
});
/** The cues the words lane prints, of a show list's entries. */
export function printsHere(e) {
  if (!e) return false;
  if (e.cue === 'label' || e.cue === 'say') return !!e.text;
  if (e.cue === 'text') return !!e.text && (Number(e.end) - Number(e.at)) >= SHOW.printS;
  return false;
}
/** The lowest free row of `used` (an array of booleans, PRINT.rows long), or -1 when all are taken. */
export function freeRow(used) {
  for (let i = 0; i < PRINT.rows; i++) if (!used[i]) return i;
  return -1;
}
/** Row i's place on the picture (degrees): the first in its upper part, each next one a row below. */
export function rowSpot(i, face = null) {
  const mid = face && Number.isFinite(face.el) ? face.el : 12;
  const half = face && Number.isFinite(face.halfEl) ? face.halfEl : 12;
  const first = mid + PRINT.highK * half;
  const step = -i;
  return { az: 0, el: first + step * PRINT.rowDeg };
}
/** A print's opacity at t: rising in over PATH.showFadeS from its start, going over PRINT.fadeS after its end. */
export function printOpacity(t, at, end) {
  if (t < at) return 0;
  const rise = Math.min(1, (t - at) / PATH.showFadeS);
  const fall = t <= end ? 1 : Math.max(0, 1 - (t - end) / PRINT.fadeS);
  return Math.max(0, Math.min(rise, fall));
}
/** The pose a print is drawn with (words/cursor.js makePose shape), flat on the picture at row spot; writes into out. */
export function printPose(text, spot, out) {
  pointAt(spot.az, spot.el, PATH.screenDist, out.pos);
  const fit = Math.min(1, PATH.maxHalfWVideo / textHalfWidth(text, PATH.hFar * PRINT.hK));
  out.phase = 'show';
  out.h = PATH.hFar * PRINT.hK * fit;
  facing(out);
  out.hh = out.h * 0.5; out.hw = textHalfWidth(text, out.h);
  out.u = 0;
  return out;
}
/** Whether two printed rows' boxes overlap on the picture (a test helper): their centres closer than their heights. */
export function rowsOverlap(a, b) {
  const dy = Math.abs(a.pos.y - b.pos.y), dz = Math.abs(a.pos.z - b.pos.z);
  return Math.hypot(dy, dz) < a.hh + b.hh;
}
