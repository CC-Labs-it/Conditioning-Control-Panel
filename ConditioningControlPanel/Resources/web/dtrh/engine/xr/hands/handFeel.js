/* ============================================================================
 * engine/xr/hands/handFeel.js - what the hands feel (VR wave 9, lane H).
 *
 * It listens to what the field already reports on the window 'dtrh:feel'
 * event and answers in the hand that did it, through xr.haptic:
 *
 *   pop       (chaosRun, after the game counted it: x, y in field px, streak)
 *             a tick, about 0.4 for 14 ms, a little stronger as the streak
 *             grows, in the hand whose ray made the pop (handAt(x, y));
 *   hold      (chaosField: start, progress about 10 a second, end; t 0..1)
 *             a thrum that rises with the hold's progress in the hand holding
 *             it (holdHand()), each pulse a little longer than the gap to the
 *             next report so it runs on, and a stop on its end;
 *   detonate  one soft thud in both hands;
 *   phase     leaving the run stops whatever still plays.
 *
 * Nothing pulses on a timer of its own: every pulse answers a report.
 * ==========================================================================*/

export const FEEL_HAPTICS = Object.freeze({
  tick: { base: 0.4, streakMax: 0.15, streakFull: 12, ms: 14 },
  thrum: { from: 0.12, to: 0.55, ms: 130 },
  thud: { v: 0.45, ms: 90 },
});

/** The tick strength for a pop at this streak. */
export function tickStrength(streak) {
  const t = FEEL_HAPTICS.tick;
  const s = Math.max(0, Math.min(1, ((Number(streak) || 0) - 1) / t.streakFull));
  return t.base + t.streakMax * s;
}
/** The thrum strength at hold progress t (0..1). */
export function thrumStrength(t) {
  const h = FEEL_HAPTICS.thrum;
  const k = Math.max(0, Math.min(1, Number(t) || 0));
  return h.from + (h.to - h.from) * k;
}

/**
 * createHandFeel({ xr, win, handAt(x, y) -> 'left'|'right'|null, holdHand() -> 'left'|'right'|null })
 * Returns { dispose(), stats() }.
 */
export function createHandFeel({ xr, win = (typeof window !== 'undefined' ? window : null), handAt, holdHand } = {}) {
  let thrumHand = null, ticks = 0, thrums = 0, thuds = 0;
  const buzz = (hand, v, ms) => (xr && typeof xr.haptic === 'function' ? xr.haptic(hand, v, ms) : 0);
  function stopThrum() {
    if (thrumHand) { buzz(thrumHand, 0, 1); thrumHand = null; }
  }
  function onFeel(e) {
    const d = e && e.detail;
    if (!d) return;
    try {
      switch (d.kind) {
        case 'pop': {
          const hand = handAt ? handAt(d.x, d.y) : null;
          if (hand && buzz(hand, tickStrength(d.streak), FEEL_HAPTICS.tick.ms)) ticks++;
          break;
        }
        case 'hold': {
          if (d.phase === 'end') { stopThrum(); break; }
          const hand = holdHand ? holdHand() : null;
          if (!hand) break;
          if (thrumHand && thrumHand !== hand) stopThrum();
          thrumHand = hand;
          if (buzz(hand, thrumStrength(d.t), FEEL_HAPTICS.thrum.ms)) thrums++;
          break;
        }
        case 'detonate':
          stopThrum();
          if (buzz('both', FEEL_HAPTICS.thud.v, FEEL_HAPTICS.thud.ms)) thuds++;
          break;
        case 'phase':
          if (d.state !== 'running' && d.state !== 'surfacing') stopThrum();
          break;
        default: break;
      }
    } catch (err) { /* a buzz must never break the game */ }
  }
  if (win && typeof win.addEventListener === 'function') win.addEventListener('dtrh:feel', onFeel);
  return {
    dispose() {
      stopThrum();
      if (win && typeof win.removeEventListener === 'function') win.removeEventListener('dtrh:feel', onFeel);
    },
    stats: () => ({ ticks, thrums, thuds, thrumHand }),
  };
}
