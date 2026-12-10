/* ============================================================================
 * dome/cut/score/records.js - the player's records of Play, kept on the device
 * (lane SCORE, pass 15, 2026-12-10). Pure: no three.js, no DOM; node tests
 * import it with a fake storage.
 *
 * The owner: "start thinking of tracking the scores, and even have some
 * progression (tracking their stats, times, best on each level, etc ... stars
 * on the cards for completion on easy medium and hard - with a threshold to
 * pass)".
 *
 * One localStorage key, RECORDS_KEY, holds plain JSON shaped so it can later
 * sync to the player's CCP account (no names, no addresses, numbers and ids):
 *   { v: 1,
 *     levels: { <level key>: { easy | medium | hard: {
 *         bestScore, bestAccuracy (0..1, targets hit of targets dealt), bestStreak,
 *         plays, passes, timeS (seconds played), firstAt, lastAt (ms since 1970 UTC) } } },
 *     totals: { runs, timeS, firstAt, lastAt } }
 * A level key is the level's id (the HypnoTube video id); a level that is one
 * stretch of a longer video adds '@' and the stretch's start in whole seconds,
 * so a stretch records under its own key (levelKey).
 *
 * A PASS is a finished run with accuracy at or above PASS[difficulty]. A level
 * card's three stars are easy, medium and hard, each lit once that difficulty
 * was passed. Only Play records: a Session (watching), a take and an overdub
 * record nothing (the stream lane asks recordable()).
 * ==========================================================================*/

export const RECORDS_KEY = 'deepcut.records.v1';
export const RECORDS_VERSION = 1;
export const DIFFS = Object.freeze(['easy', 'medium', 'hard']);
/** The share of the targets dealt a run must hit to pass that difficulty (the owner tunes these). */
export const PASS = Object.freeze({ easy: 0.5, medium: 0.6, hard: 0.7 });

const num = (v, d = 0) => (typeof v === 'number' && Number.isFinite(v) ? v : d);
const cleanDiff = (d) => (DIFFS.includes(d) ? d : 'easy');

/** The key a level records under: its id, and for a stretch of a longer video '@' and the stretch's start (s). */
export function levelKey(id, stretch = null) {
  if (id == null || id === '') return null;
  const s = stretch && num(Number(stretch.startS), NaN);
  return Number.isFinite(s) && s > 0 ? `${id}@${Math.round(s)}` : String(id);
}

/** Targets hit of targets dealt, 0..1 (0 when nothing was dealt). */
export function accuracyOf(hits, dealt) {
  const h = Math.max(0, num(hits)), d = Math.max(0, num(dealt));
  return d > 0 ? Math.min(1, h / d) : 0;
}

/** Whether an accuracy passes a difficulty (compared in tenths of a percent, so 0.6 of 0.6 passes). */
export function passes(difficulty, accuracy) {
  return Math.round(num(accuracy) * 1000) >= Math.round(PASS[cleanDiff(difficulty)] * 1000);
}

/** Whether a run of this cut contract may record: Play only, with a track, never a take, an overdub or a theater mode. */
export function recordable(cut) {
  return !!(cut && cut.mode === 'play' && !cut.theater && !cut.recording && !cut.overdub && cut.track && cut.track.id != null);
}

function emptyRow() { return { bestScore: 0, bestAccuracy: 0, bestStreak: 0, plays: 0, passes: 0, timeS: 0, firstAt: 0, lastAt: 0 }; }
function cleanRow(r) {
  const o = emptyRow();
  if (!r || typeof r !== 'object') return null;
  for (const k of Object.keys(o)) o[k] = Math.max(0, num(r[k]));
  o.bestAccuracy = Math.min(1, o.bestAccuracy);
  return o.plays > 0 ? o : null;
}
function emptyData() { return { v: RECORDS_VERSION, levels: {}, totals: { runs: 0, timeS: 0, firstAt: 0, lastAt: 0 } }; }

/** The stored records, checked: anything unreadable is left out; a newer version is read as empty. */
export function readRecords(raw) {
  const out = emptyData();
  let j = raw;
  if (typeof raw === 'string') { try { j = JSON.parse(raw); } catch (e) { return out; } }
  if (!j || typeof j !== 'object' || j.v !== RECORDS_VERSION) return out;
  for (const [key, lv] of Object.entries(j.levels || {})) {
    if (!lv || typeof lv !== 'object') continue;
    const row = {};
    for (const d of DIFFS) { const r = cleanRow(lv[d]); if (r) row[d] = r; }
    if (Object.keys(row).length) out.levels[key] = row;
  }
  const t = j.totals || {};
  for (const k of Object.keys(out.totals)) out.totals[k] = Math.max(0, num(t[k]));
  return out;
}

/**
 * createRecords(storage) -> { book(run), stars(key), best(key, difficulty), totals(levelKeys?), data, save() }
 * storage: localStorage-like or null (then the records live for the page only). A stored version this file does not
 * know is never written over.
 */
export function createRecords(storage = null, { now = () => Date.now() } = {}) {
  let raw = null;
  try { raw = storage ? storage.getItem(RECORDS_KEY) : null; } catch (e) { raw = null; }
  let foreign = false;
  if (raw) { try { const j = JSON.parse(raw); foreign = !!(j && typeof j === 'object' && j.v !== RECORDS_VERSION); } catch (e) { foreign = false; } }
  const data = readRecords(raw);

  function save() {
    if (!storage || foreign) return false;
    try { storage.setItem(RECORDS_KEY, JSON.stringify(data)); return true; } catch (e) { return false; }
  }
  function stars(key) {
    const lv = key ? data.levels[key] : null;
    return { easy: !!(lv && lv.easy && lv.easy.passes > 0), medium: !!(lv && lv.medium && lv.medium.passes > 0), hard: !!(lv && lv.hard && lv.hard.passes > 0) };
  }
  function row(key, difficulty) { const lv = key ? data.levels[key] : null; return lv ? lv[cleanDiff(difficulty)] || null : null; }

  /**
   * Book one run: { key, difficulty, score, hits, dealt, streak, timeS, finished }. Returns the result card's numbers:
   * { key, difficulty, score, accuracy, streak, timeS, passed, need, firstPass, newBest: { score, accuracy, streak },
   *   earlier (plays before this one), stars (after it) } or null with no key.
   */
  function book(run) {
    const key = run && run.key;
    if (!key) return null;
    const difficulty = cleanDiff(run.difficulty);
    const at = num(now(), 0);
    const score = Math.max(0, Math.round(num(run.score)));
    const streak = Math.max(0, Math.round(num(run.streak)));
    const timeS = Math.max(0, num(run.timeS));
    const accuracy = accuracyOf(run.hits, run.dealt);
    const passed = run.finished !== false && passes(difficulty, accuracy);
    const lv = data.levels[key] || (data.levels[key] = {});
    const was = lv[difficulty] || null;
    const r = lv[difficulty] = was || { ...emptyRow(), firstAt: at };
    const earlier = r.plays;
    const newBest = {
      score: earlier > 0 && score > r.bestScore,
      accuracy: earlier > 0 && Math.round(accuracy * 1000) > Math.round(r.bestAccuracy * 1000),
      streak: earlier > 0 && streak > r.bestStreak,
    };
    const firstPass = passed && r.passes === 0;
    r.bestScore = Math.max(r.bestScore, score);
    r.bestAccuracy = Math.max(r.bestAccuracy, Math.round(accuracy * 1000) / 1000);
    r.bestStreak = Math.max(r.bestStreak, streak);
    r.plays++; if (passed) r.passes++;
    r.timeS = Math.round((r.timeS + timeS) * 10) / 10;
    r.lastAt = at; if (!r.firstAt) r.firstAt = at;
    const t = data.totals;
    t.runs++; t.timeS = Math.round((t.timeS + timeS) * 10) / 10; t.lastAt = at; if (!t.firstAt) t.firstAt = at;
    save();
    return { key, difficulty, score, accuracy, streak, timeS, passed, need: PASS[difficulty], firstPass, newBest, earlier, stars: stars(key) };
  }

  /**
   * Totals across every level: { runs, timeS, passed: { easy, medium, hard } (levels passed), stars (earned), of (the
   * stars there are: 3 for each level in levelKeys, or each level with a record when none is handed in) }.
   */
  function totals(levelKeys = null) {
    const keys = Array.isArray(levelKeys) ? levelKeys.filter(Boolean) : Object.keys(data.levels);
    const passed = { easy: 0, medium: 0, hard: 0 };
    let earned = 0;
    for (const k of Object.keys(data.levels)) {
      const s = stars(k);
      for (const d of DIFFS) if (s[d]) { passed[d]++; if (!levelKeys || keys.includes(k)) earned++; }
    }
    return { runs: data.totals.runs, timeS: data.totals.timeS, passed, stars: earned, of: keys.length * 3 };
  }

  return { book, stars, best: (key, d) => { const r = row(key, d); return r ? r.bestScore : null; }, row, totals, save, get data() { return data; } };
}
