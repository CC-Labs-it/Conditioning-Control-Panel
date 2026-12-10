/* ============================================================================
 * dome/cut/stream/stretch.js - a level that is one stretch of a longer video
 * (lane POOL-B, round 14). Pure: no three.js, no DOM; node tests import it.
 *
 * Five videos of the app's HypnoTube pool run 24 to 65 minutes, so their level
 * is ONE stretch of 5 to 10 minutes: the part with the clearest steady beat.
 * The level file says where it sits in the video, `stretch: { startS, endS,
 * videoS }` (seconds of the video: its start, its end, the video's own length),
 * and everything else in that file is on the stretch's own clock, from 0 at
 * startS: the beat analysis was made from the stretch's sound alone, so the
 * grid, the curves, the onsets and the plan start at 0 and the file's duration
 * is endS - startS.
 *
 * The stream lane plays such a video as that stretch every time it starts it
 * (a card, "again", the address, the CCP app's pick): it seeks the video to
 * startS before the countdown, hands the run a clock that reads
 * currentTime - startS, gives cut.track the stretch's length as its duration
 * (and `stretch` beside it), and ends the run at the stretch's end. So the
 * run's clock, its targets, its result and "again" all follow the stretch, and
 * nothing downstream of cut.time() needs to know. The 26 catalogue levels have
 * no stretch: for them every number here is the whole video, as before.
 *
 * STRETCHES mirrors the level files' own `stretch` fields (the test
 * tests/pool-stretch.test.mjs reads every levels/<id>.json and checks both
 * ways), so the stream knows a stretch before it fetches anything.
 * ==========================================================================*/

/** id -> { startS, endS, videoS }: the stretches written in levels/<id>.json. */
export const STRETCHES = Object.freeze({
  // the stretch with the clearest steady beat of each long pool video (C:/wt-vr-kit/deepcut/analyze/stretch/
  // pick-stretch.mjs: steady beats, kicks on the beat, pulse, a seated tempo, music not voice; the reasons are in
  // progress-pool-b.log)
  56194: { startS: 416.242, endS: 837.522, videoS: 1955.724 },
  75092: { startS: 905.869, endS: 1207.524, videoS: 1432.903 },
  96290: { startS: 2892.516, endS: 3402.693, videoS: 3904.981 },
  106170: { startS: 327.843, endS: 628.617, videoS: 1793.088 },
  112015: { startS: 764.68, endS: 1064.995, videoS: 1571.114 },
});

const isNum = (v) => typeof v === 'number' && Number.isFinite(v);
/** Two stretch ends are the same within this (the level file and the run both write milliseconds). */
export const SAME_S = 0.05;

/** A stretch checked: { startS, endS, videoS? } with 0 <= startS < endS, or null. */
export function readStretch(raw) {
  if (!raw || typeof raw !== 'object') return null;
  const startS = Number(raw.startS), endS = Number(raw.endS);
  if (!isNum(startS) || !isNum(endS) || startS < 0 || endS <= startS) return null;
  const videoS = Number(raw.videoS);
  return isNum(videoS) && videoS >= endS - SAME_S ? { startS, endS, videoS } : { startS, endS };
}

/** The stretch a video plays as, or null (the whole video). table: STRETCHES unless a test hands its own. */
export function stretchOf(id, table = STRETCHES) {
  if (id == null || !table) return null;
  return readStretch(table[String(id)]);
}

/**
 * The run of one start: { startS, lenS, stretch } where startS is where the video is put before the countdown, lenS
 * the run's whole length on its own clock (what cut.track.duration says), and stretch the { startS, endS, videoS }
 * that cut.track carries (null for a whole video). videoS: the video element's duration (or the resolver's). A
 * stretch that runs past the video's real end is cut at the end; one that starts past it plays the whole video.
 */
export function runOf(id, videoS, table = STRETCHES) {
  const whole = { startS: 0, lenS: isNum(videoS) && videoS > 0 ? videoS : null, stretch: null };
  const s = stretchOf(id, table);
  if (!s) return whole;
  const end = isNum(videoS) && videoS > 0 ? Math.min(s.endS, videoS) : s.endS;
  if (!(end - s.startS > 1)) return whole;
  return { startS: s.startS, lenS: end - s.startS, stretch: { startS: s.startS, endS: end, videoS: isNum(videoS) && videoS > 0 ? videoS : (s.videoS || null) } };
}

/**
 * A picker card as the run will play it: a video whose level is a stretch shows the stretch's length (the pool lists
 * the whole video's) and carries part { startS, endS }, the minutes of the video it plays (flow.js cardLine names
 * them). Any other card is the same object.
 */
export function cardOf(v, table = STRETCHES) {
  const s = v && stretchOf(v.id, table);
  return s ? { ...v, duration: Math.round((s.endS - s.startS) * 10) / 10, part: { startS: s.startS, endS: s.endS } } : v;
}

/**
 * Where a run stops on its own clock and what the stop is called: the length pill's cap ('cap'), else a stretch's own
 * end ('end': the video goes on past it, so nothing else would end the run), else null (the video's end does).
 */
export function stopOf(capS, span) {
  if (isNum(capS)) return { stopS: capS, by: 'cap' };
  if (span && span.stretch && isNum(span.lenS)) return { stopS: span.lenS, by: 'end' };
  return null;
}

/**
 * How many seconds are buffered ahead of `from` (the stretch's start, 0 for a whole video): the end of the buffered
 * range that holds it, less from. ranges: a TimeRanges, or [[start, end], ...] in tests.
 */
export function aheadOf(ranges, from = 0) {
  let ahead = 0;
  const n = ranges ? (Array.isArray(ranges) ? ranges.length : ranges.length | 0) : 0;
  for (let i = 0; i < n; i++) {
    let a, b;
    try { a = Array.isArray(ranges) ? ranges[i][0] : ranges.start(i); b = Array.isArray(ranges) ? ranges[i][1] : ranges.end(i); } catch (e) { continue; }
    if (a <= from + 0.05 && b > from) ahead = Math.max(ahead, b - from);
  }
  return ahead;
}

/**
 * Whether a level fits the run it is loaded for. A level with no `stretch` field fits any run (the 26 catalogue
 * levels, his takes). A level that is a stretch fits only a run that plays that same stretch: a run of the whole
 * video would lay its grid and its plan on the wrong minutes, so the sync lane leaves such a file aside and follows
 * the sound live. track: cut.track ({ stretch } or none).
 */
export function stretchFits(level, track) {
  const want = level && readStretch(level.stretch);
  if (!want) return true;
  const got = track && readStretch(track.stretch);
  if (!got) return false;
  return Math.abs(got.startS - want.startS) <= SAME_S && got.endS <= want.endS + SAME_S;
}
