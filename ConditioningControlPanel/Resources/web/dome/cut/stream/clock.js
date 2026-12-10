/* ============================================================================
 * dome/cut/stream/clock.js - the track clock the stream lane hands to
 * cut.setClock: seconds on the video, smooth from frame to frame.
 *
 * A video element's currentTime moves in steps (it is the playback position
 * as of the last task, and on some devices it only moves a few times a
 * second), so a beat timed on it would stutter. This clock carries itself
 * forward by the frame time while the element really plays, and leans toward
 * each new currentTime it sees by a share of the difference (GAIN), never
 * stepping backwards while it plays; a gap wider than SNAP_S (a seek, a stall,
 * a tab that slept) is taken at once. While the element is paused, seeking,
 * waiting for data or ended, the clock holds on currentTime.
 *
 * now() is a millisecond clock that is the same for every call within one
 * frame (the kit's xr.now(), which follows the XR frame's own time while
 * presenting), so cut.time() asked twice in a frame answers the same number.
 * It runs only while the clock is read, and it allocates nothing per frame.
 * stats() is numbers only: how far the clock was from currentTime.
 * Round 14 (lane POOL-B): startS, a stretch's start in the video (stream/
 * stretch.js). time() then reads seconds from that start (currentTime less
 * startS), so a level that is one stretch of a longer video runs on its own
 * clock; the smoothing, the samples and stats() stay on the video.
 * ==========================================================================*/

export const SNAP_S = 0.25;
export const GAIN = 0.12;
export const MAX_STEP_S = 0.25;
const HAVE_FUTURE_DATA = 3;

export function createTrackClock({ video, now, sampleEveryS = 1, startS = 0 }) {
  const from = Number.isFinite(startS) && startS > 0 ? startS : 0;
  let o = 0, lastNow = null, lastCt = null;
  const st = { steps: 0, snaps: 0, maxAbs: 0, sumAbs: 0, n: 0, last: 0, samples: [], lastSampleAt: -Infinity };

  function step(t) {
    const dt = lastNow == null ? 0 : Math.max(0, Math.min(MAX_STEP_S, (t - lastNow) / 1000));
    lastNow = t;
    const v = video;
    const ct = Number(v.currentTime) || 0;
    const running = !v.paused && !v.seeking && !v.ended && (v.readyState == null || v.readyState >= HAVE_FUTURE_DATA);
    st.steps++;
    if (!running) { o = ct; lastCt = ct; return; }
    const before = o;
    o += dt * (Number(v.playbackRate) || 1);
    if (ct !== lastCt) {
      lastCt = ct;
      const e = ct - o;
      if (Math.abs(e) > SNAP_S) { o = ct; st.snaps++; return; }
      o += e * GAIN;
      if (o < before) o = before;   // never backwards while it plays
    }
    const d = o - ct;
    const ad = Math.abs(d);
    st.last = d;
    if (ad > st.maxAbs) st.maxAbs = ad;
    st.sumAbs += ad; st.n++;
    if (ct - st.lastSampleAt >= sampleEveryS) { st.lastSampleAt = ct; st.samples.push([Math.round(ct * 10) / 10, Math.round(d * 1000)]); if (st.samples.length > 7200) st.samples.shift(); }
  }

  function time() {
    const t = now();
    if (t !== lastNow) step(t);
    return o - from;
  }
  /** After a seek the page made itself: take currentTime as it is. */
  function reset() { o = Number(video.currentTime) || 0; lastCt = o; lastNow = null; }
  function stats() {
    return { steps: st.steps, snaps: st.snaps, maxAbsMs: Math.round(st.maxAbs * 1000), meanAbsMs: st.n ? Math.round((st.sumAbs / st.n) * 10000) / 10 : 0,
      lastMs: Math.round(st.last * 1000), samples: st.samples.length };
  }
  return { time, reset, stats, samples: () => st.samples.slice() };
}
