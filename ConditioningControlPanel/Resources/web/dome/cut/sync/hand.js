/* ============================================================================
 * dome/cut/sync/hand.js - a hand-made level over the analysed one (lane TAKE,
 * round 5). Pure: no three.js, no DOM; node tests import it bare.
 *
 * With the address knob hand=1 the sync lane asks the kit server for the
 * newest hand level of the video (GET /__cut/hand/<id>.json, `cut-hand/1`,
 * made from the owner's latest take by take/level.js) beside the analysed
 * level file. chooseLevel() decides which the page plays:
 *   - hand=1 and a readable hand level: the analysed level with the hand
 *     level's plan in place of its own, level.hand true and the hand level's
 *     words in level.handWords (the words lane places exactly those), so the
 *     grid, the curves, the onsets, the drops and the builds still move the
 *     room; with no analysed file, a bare level on the take's own even grid;
 *   - otherwise the analysed level as before (hand=1 with no take yet falls
 *     back to it, and says why).
 * ==========================================================================*/

export const HAND_FORMAT = 'cut-hand/1';

const isNum = (v) => typeof v === 'number' && Number.isFinite(v);

/** Check a fetched hand level: { ok: true, hand } or { ok: false, why }. id, when given, must match. */
export function readHand(obj, id = null) {
  if (!obj || typeof obj !== 'object') return { ok: false, why: 'not an object' };
  if (obj.format !== HAND_FORMAT) return { ok: false, why: 'format is not ' + HAND_FORMAT };
  if (id != null && String(obj.id) !== String(id)) return { ok: false, why: 'another video' };
  if (!Array.isArray(obj.plan)) return { ok: false, why: 'no plan' };
  if (obj.words != null && !Array.isArray(obj.words)) return { ok: false, why: 'words' };
  if (!obj.grid || !isNum(obj.grid.bpm) || obj.grid.bpm < 30 || obj.grid.bpm > 300) return { ok: false, why: 'grid' };
  return { ok: true, hand: obj };
}

/** A hand level's own sections, checked: [{ t, kind, energy, ... }] rising in time, or [] (none, or any one broken). Pure. */
export function handSections(list) {
  if (!Array.isArray(list) || !list.length) return [];
  const out = [];
  for (const s of list) {
    if (!s || !isNum(s.t) || typeof s.kind !== 'string' || (out.length && s.t < out[out.length - 1].t)) return [];
    out.push(isNum(s.energy) ? s : { ...s, energy: 0.5 });
  }
  return out;
}

/**
 * Which level the page plays. analysed: the checked analysed level or null; hand: a fetched hand level (unchecked)
 * or null; want: the address asked for hand=1. Returns { level, source: 'hand' | 'file' | 'none', why }.
 */
export function chooseLevel({ analysed = null, hand = null, want = false, id = null } = {}) {
  if (!want) return { level: analysed, source: analysed ? 'file' : 'none', why: null };
  const r = hand ? readHand(hand, id) : { ok: false, why: 'no take yet' };
  if (!r.ok) return { level: analysed, source: analysed ? 'file' : 'none', why: r.why };
  const h = r.hand;
  const words = Array.isArray(h.words) ? h.words : [];
  // round 6 (lane TRACKS): a level made from a catalogue track says so in its handInfo ({ from: 'track', title,
  // author }), kept here, and may add drops (its shakes, moving the room through the seam 'drop'), merged by time
  const own = h.handInfo && typeof h.handInfo === 'object' ? h.handInfo : {};
  const info = { ...own, take: h.take == null ? null : h.take, offsetS: isNum(h.offsetS) ? h.offsetS : 0, counts: h.counts || null };
  const extra = Array.isArray(h.drops) ? h.drops.filter((d) => d && isNum(d.t)) : [];
  // round 6 (lane TONE): a track level's sections (its author's named regions, take/track.js regionSections) take the
  // place of the analysed ones on the grid, so the room's tone changes where the author marked a stretch
  const secs = handSections(h.sections);
  // round 9 (lane HOUSE): a track level's performance (its show list, contract ROUND 9) rides along; the sync lane hands
  // it to cut.setShow only in 'deeper' (showFor)
  const show = Array.isArray(h.show) ? h.show : null;
  if (analysed) {
    const lv = { ...analysed, plan: h.plan, hand: true, handWords: words, handInfo: info };
    if (show) lv.show = show;
    if (extra.length) lv.drops = [...(Array.isArray(analysed.drops) ? analysed.drops : []), ...extra].sort((a, b) => a.t - b.t);
    if (secs.length && analysed.grid) lv.grid = { ...analysed.grid, sections: secs };
    return { level: lv, source: 'hand', why: null };
  }
  const g = h.grid;
  // round 9 (lane HOUSE): a catalogue track's level with no beat analysis has only the converter's made-up even grid
  // (take/track.js: 120 BPM from 0). It is marked gridless, so the sync lane keeps following the sound live and never
  // lays that grid on the room (gridFor); its sections (the author's named regions, in seconds) still drive the tone.
  const gridless = own.from === 'track';
  const level = {
    format: 'cut-level/2', id: String(h.id), duration: null,
    grid: { bpm: g.bpm, offset: isNum(g.offset) ? g.offset : 0, beats: null, beatsPerBar: g.beatsPerBar || 4, sections: secs, source: 'file' },
    plan: h.plan, hand: true, handWords: words, handInfo: info,
  };
  if (show) level.show = show;
  if (gridless) level.gridless = true;
  return { level, source: 'hand', why: gridless ? 'no analysed level: the sound is followed live' : 'no analysed level: the take\'s own grid' };
}

/**
 * Round 9 (lane HOUSE): the grid the sync lane lays when a level loads. A level with an analysed grid: its own. A
 * gridless one (above): the stand-in pulse with the level's sections, until the live follower hears a steady beat
 * (then liveGrid, still with the level's sections). Pure.
 */
export function gridFor(level, liveGrid = null) {
  if (!level || !level.grid) return liveGrid;
  if (!level.gridless) return level.grid;
  const sections = Array.isArray(level.grid.sections) ? level.grid.sections : [];
  if (liveGrid) return { ...liveGrid, sections };
  return { bpm: 100, offset: 0, beats: null, beatsPerBar: 4, sections, source: 'pulse' };
}

/** Round 9 (lane HOUSE): the performance the sync lane hands to cut.setShow: the level's show list in 'deeper', else null. Pure. */
export function showFor(mode, level) {
  return mode === 'deeper' && level && Array.isArray(level.show) && level.show.length ? level.show : null;
}
