/* ============================================================================
 * dome/house/governor.js - the house's frame governor (pass 23, lane PERF).
 *
 * The owner's frame log (C:/wt-vr-kit/dome/doors/frames/frames-20261210.jsonl)
 * shows his Quest 3 at 72 Hz in the pause and on the doors, with the same draw
 * calls, and at two and three refresh periods a frame while a level plays: the
 * cost is what only runs in a level. He runs no A/B tests, so the page guards
 * its own rate: while a level plays (and no Stillness, pause or card is up) it
 * counts the frames longer than GOV.lateK refresh periods, one bucket a second.
 * GOV.downHoldS seconds in a row with a late share over GOV.downShare step DOWN
 * one rung; GOV.upHoldS seconds in a row under GOV.upShare step back UP one;
 * never two steps closer than GOV.gapS. Outside a level the counts restart and
 * the rung is kept (the next level starts where his Quest settled); the house
 * applies the rung's effects in a level only (house/main.js).
 *
 * The rungs, cheapest look cost first (GOV_RUNGS, the house's own names):
 *   0 none       today's level (the room's tile clips at 15 a second, house/tileRate.js)
 *   1 foveate    fixed foveation asked at 1 again (the kit's session already asks 1; a no-op where it held)
 *   2 tiles8     the room's tile clips reach their textures 8 times a second
 *   3 tilesHeld  the room's tile clips held still, their videos paused (the decoders rest)
 * Not a rung (round 2): the level video's mip levels on every second upload (sync setMipEvery) gave no GPU time on
 * the bench and the stills could not show its blur unchanged, so the director's condition for it is not met.
 *
 * Knobs (the page address): gov=off is today's page (no governor), gov=<n> pins rung n (stills).
 * createGovernor({ now }) -> { frame(periodMs, hz, eligible), rung, steps, state(), pin(n) }. Pure but for the
 * injected clock: node tests drive it with a fake one.
 * ==========================================================================*/

export const GOV = Object.freeze({ lateK: 1.5, bucketS: 1, downShare: 0.25, downHoldS: 3, upShare: 0.08, upHoldS: 10, gapS: 3 });
export const GOV_RUNGS = Object.freeze(['none', 'foveate', 'tiles8', 'tilesHeld']);
export const GOV_TOP = GOV_RUNGS.length - 1;

/** The governor's knob: { off, pin } from the page address. Pure. */
export function govKnob(search) {
  let v = null;
  try { v = new URLSearchParams(search || '').get('gov'); } catch (e) { v = null; }
  if (v === 'off') return { off: true, pin: null };
  const n = v != null && /^[0-9]$/.test(v) ? Math.min(GOV_TOP, Number(v)) : null;
  return { off: false, pin: n };
}

/** What a rung asks of the house: { foveate, tileStepS (null = the level's own), tilesHeld, mipEvery }. Pure. */
export function rungEffects(rung) {
  const r = Math.max(0, Math.min(GOV_TOP, Math.floor(Number(rung) || 0)));
  return { foveate: r >= 1, tileStepS: r >= 2 ? 1 / 8 : null, tilesHeld: r >= 3, mipEvery: 1 };
}

export function createGovernor({ now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()), pin = null } = {}) {
  let rung = pin != null ? pin : 0, steps = 0, pinned = pin != null;
  let bucketAt = null, n = 0, late = 0, badRun = 0, goodRun = 0, lastStepAt = -1e12, lastShare = 0;
  const restart = () => { bucketAt = null; n = 0; late = 0; badRun = 0; goodRun = 0; };
  function step(dir, t) {
    const to = Math.max(0, Math.min(GOV_TOP, rung + dir));
    if (to === rung) return;
    rung = to; steps++; lastStepAt = t; badRun = 0; goodRun = 0;
  }
  return {
    /** Once a frame: periodMs = this frame's display period, hz = the session's rate, eligible = a level plays
     *  with no Stillness, pause or card. Returns the rung. */
    frame(periodMs, hz, eligible) {
      if (pinned) return rung;
      const t = now();
      if (!eligible) { restart(); return rung; }
      const p = Number(periodMs), h = Number(hz) > 0 ? Number(hz) : 72;
      if (!(p > 0)) return rung;
      if (bucketAt == null) bucketAt = t;
      n++; if (p > GOV.lateK * 1000 / h) late++;
      if (t - bucketAt >= GOV.bucketS * 1000) {
        const share = n ? late / n : 0;
        lastShare = share;
        if (share > GOV.downShare) { badRun++; goodRun = 0; } else if (share < GOV.upShare) { goodRun++; badRun = 0; } else { badRun = 0; goodRun = 0; }
        bucketAt = t; n = 0; late = 0;
        const gapOk = t - lastStepAt >= GOV.gapS * 1000;
        if (gapOk && badRun >= GOV.downHoldS / GOV.bucketS && rung < GOV_TOP) step(+1, t);
        else if (gapOk && goodRun >= GOV.upHoldS / GOV.bucketS && rung > 0) step(-1, t);
      }
      return rung;
    },
    get rung() { return rung; },
    get steps() { return steps; },
    /** gov=<n>: hold rung n (null lets go). */
    pin(r) { if (r == null) { pinned = false; return; } pinned = true; rung = Math.max(0, Math.min(GOV_TOP, Math.floor(Number(r) || 0))); },
    state: () => ({ rung, name: GOV_RUNGS[rung], steps, pinned, share: Math.round(lastShare * 100) / 100, bad: badRun, good: goodRun }),
  };
}
