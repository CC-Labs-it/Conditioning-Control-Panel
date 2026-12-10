/* ============================================================================
 * dome/cut/hud/streak.js - the streak meter and the streak mode's rules (lane
 * HUD, round 3). Pure: no three.js, no DOM, so node tests drive it bare.
 *
 * The owner: "we can even add a combo mode where when we get a streak we get
 * the speed effect from the acceleration in the racing thoughts". The meter
 * counts hits in a row (round 4, the shooter: a bubble, a card or a word
 * shot). It reads them from the play lane's own combo (the 'score' event):
 * every step up of cut.score.combo is a hit, and any step down is the combo
 * easing (the player stopped shooting while things flew), which breaks the
 * streak. A shot that hits nothing and a target nobody shot change nothing,
 * as in the play lane (zen: nothing is punished). A fresh run (the contract's
 * reset, score and combo back to 0) empties it too.
 *
 * When the count reaches STREAK.full (the director's pick, 12) the mode opens
 * at the first level; every STREAK.stepCuts more hits it deepens one step,
 * up to 1. A break ends it softly: the level eases down (settle below), the
 * meter drains over STREAK.drainS, and the room's rush fades with them.
 *
 * The settle is the critically damped spring Racing Thoughts' boost rim uses
 * (glassroad/render/boostRimMath.js createRimState, read from origin/main and
 * ported by hand, never imported: this page cannot reach that tree), slower
 * here because this is a trance game: it rises over riseS and falls over
 * fallS, with no step and no overshoot.
 * ==========================================================================*/

export const STREAK = Object.freeze({
  full: 12,                       // hits in a row that fill the meter and open the streak mode
  stepCuts: 8,                    // every this many more hits the mode deepens one step (the name kept from round 3)
  levels: Object.freeze([0.4, 0.6, 0.8, 1]),   // the mode's level at each step (the first is the opening)
  riseS: 0.9,                     // the level rises this long to a new step (95 per cent), never a pop
  fallS: 1.8,                     // and falls this long when the streak breaks
  meterRiseS: 0.18,               // the meter's fill follows a hit this fast
  drainS: 1.2,                    // and drains this slowly on a break
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

/** The mode's step for a count of hits in a row: 0 (closed) below full, then 1, 2, ... up to levels.length. */
export function rushStepOf(count, S = STREAK) {
  const n = Math.floor(Number(count) || 0);
  if (n < S.full) return 0;
  return Math.min(S.levels.length, 1 + Math.floor((n - S.full) / S.stepCuts));
}

/** The mode's target level for a step (0 when closed). */
export function rushLevelOf(step, S = STREAK) {
  return step > 0 ? S.levels[Math.min(S.levels.length, step) - 1] : 0;
}

/** The meter's fill 0..1 for a count: it charges toward the mode and stays full while the mode is open. */
export function meterOf(count, S = STREAK) {
  return clamp01((Number(count) || 0) / S.full);
}

/**
 * createStreak(S) -> { score(score) -> event|null, reset() -> event|null, state }
 * Feed it every 'score' event's cut.score. It answers what the mode did on that change:
 *   null, or { kind: 'begin' | 'deepen' | 'end', step, level }
 * state: { count, step, on, combo }.
 */
export function createStreak(S = STREAK) {
  const st = { count: 0, step: 0, on: false, combo: 0 };
  function brk() {
    st.count = 0;
    const was = st.on;
    st.on = false; st.step = 0;
    return was ? { kind: 'end', step: 0, level: 0 } : null;
  }
  function score(s) {
    const combo = Math.max(0, Math.floor((s && s.combo) || 0));
    const total = (s && s.score) || 0;
    const prev = st.combo;
    st.combo = combo;
    if (combo === prev) return null;
    if (combo < prev || (combo === 0 && total === 0)) return brk();
    st.count += combo - prev;
    const step = rushStepOf(st.count, S);
    if (step > st.step) {
      const kind = st.step === 0 ? 'begin' : 'deepen';
      st.step = step; st.on = true;
      return { kind, step, level: rushLevelOf(step, S) };
    }
    return null;
  }
  function reset() { st.combo = 0; return brk(); }
  return { score, reset, state: st };
}

/**
 * The critically damped settle: s = { x, v } moves toward target over riseS (going up) or fallS (going down), 95 per
 * cent in that time, clamped to 0..1, with no overshoot. dt <= 0 changes nothing. Returns s.x. Pure but for s.
 */
export function settle(s, target, dt, riseS, fallS) {
  if (!(dt > 0)) return s.x;
  const w = 4.744 / Math.max(0.02, target > s.x ? riseS : fallS);
  const n = Math.min(24, Math.ceil(dt * 120)), h = Math.min(dt, 0.2) / n;
  for (let k = 0; k < n; k++) { s.v += (w * w * (target - s.x) - 2 * w * s.v) * h; s.x += s.v * h; }
  if (s.x < 0) { s.x = 0; s.v = Math.max(0, s.v); }
  if (s.x > 1) { s.x = 1; s.v = Math.min(0, s.v); }
  if (Math.abs(s.x - target) < 1e-4 && Math.abs(s.v) < 1e-3) { s.x = target; s.v = 0; }
  return s.x;
}

/** A first-order ease of v toward target over tauS (about 95 per cent in 3 tau). */
export function ease(v, target, dt, tauS) {
  if (!(dt > 0)) return v;
  return v + (target - v) * (1 - Math.exp(-dt / Math.max(1e-3, tauS)));
}
