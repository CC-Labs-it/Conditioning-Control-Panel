/* ============================================================================
 * dome/cut/words/title.js - words from the playing video's title (pass 30,
 * lane FRAMES).
 *
 * The house knows a video's title where the kit index or the track info has one
 * (cut.track.title from the picker, else a catalogue track level's
 * handInfo.title). Its meaningful words (letters only, 3 to 12 of them, no stop
 * word, no word the trigger pool already has) join the word pool for the word
 * targets, at most TITLE.max, behind the level's own trigger words (plan.js
 * planWords `extra`). Pure; nothing here is ever written into a level file.
 * ==========================================================================*/

export const TITLE = Object.freeze({ max: 6, minLetters: 3, maxLetters: 12 });

/** Grammar words and the words video titles are padded with: never a target. */
export const STOP = new Set([
  'the', 'and', 'for', 'with', 'you', 'sent', 'video', 'your', 'yours', 'are', 'was', 'were', 'this', 'that', 'these', 'those', 'from', 'into',
  'onto', 'but', 'not', 'all', 'can', 'her', 'his', 'him', 'she', 'they', 'them', 'our', 'out', 'its', 'has', 'have', 'had',
  'who', 'what', 'when', 'where', 'why', 'how', 'will', 'just', 'get', 'got', 'than', 'then', 'too', 'very', 'over', 'under',
  'about', 'after', 'before', 'again', 'more', 'most', 'some', 'any', 'each', 'every', 'only', 'own', 'same', 'such', 'off',
  'one', 'two', 'three', 'four', 'five', 'yes', 'let', 'lets', 'via', 'per', 'til', 'till', 'until', 'while', 'there',
  'here', 'also', 'like', 'make', 'made', 'being', 'been', 'does', 'did', 'doing', 'should', 'would', 'could', 'may', 'might',
  // padding of video titles
  'pmv', 'hmv', 'cmv', 'edit', 'edits', 'video', 'videos', 'part', 'parts', 'version', 'remix', 'mix', 'compilation',
  'official', 'full', 'extended', 'loop', 'music', 'audio', 'vol', 'volume', 'episode', 'final', 'new', 'old', 'best', 'free',
  'trailer', 'preview', 'teaser', 'clip', 'clips', 'feat', 'featuring', 'ver', 'mins', 'minutes', 'hour', 'hours', 'min',
]);

/** The title's words worth flying, upper-cased, in title order, none in `skip` (upper-cased words), at most TITLE.max. */
export function titleWords(title, skip = null) {
  if (typeof title !== 'string' || !title.trim()) return [];
  const out = [], seen = new Set();
  const parts = title.normalize('NFKC').split(/[^\p{L}']+/u);
  for (const raw of parts) {
    const w = raw.replace(/^'+|'+$/g, '').replace(/'s$/i, '');
    if (!w || /'/.test(w)) continue;
    const n = w.length;
    if (n < TITLE.minLetters || n > TITLE.maxLetters) continue;
    const low = w.toLowerCase();
    if (STOP.has(low)) continue;
    const up = w.toUpperCase();
    if (seen.has(up) || (skip && skip.has(up))) continue;
    seen.add(up); out.push(up);
    if (out.length >= TITLE.max) break;
  }
  return out;
}

/** The playing video's title as the house knows it: the track's own (when it is a real title, not the bare id), else a
 *  catalogue track level's. Null when neither has one. */
export function titleOf(track, level) {
  const id = track && track.id != null ? String(track.id) : null;
  const t = track && typeof track.title === 'string' ? track.title.trim() : '';
  if (t && t !== id) return t;
  const h = level && level.handInfo && typeof level.handInfo.title === 'string' ? level.handInfo.title.trim() : '';
  return h || null;
}
