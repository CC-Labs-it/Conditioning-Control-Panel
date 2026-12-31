/* ============================================================================
 * dome/shell/drift.js - the dome's slow drift (lane A, wave 2, item 3). Pure
 * numbers, no three.js, so node tests drive it.
 *
 * The owner: "we might wanna have some shifting, so the images and vids
 * actually move, except the one we are focussing on". Each latitude band turns
 * slowly round the vertical axis, neighbouring bands the other way (two bands
 * turning against each other give no single flow for the eye to read as the
 * room turning), and each tile bobs a little in elevation. A tile that is
 * watched or pinned is HELD: its own turn and bob ease to nothing as it comes
 * forward and it stays exactly where it is. Let go, it eases back into the
 * drift and catches its band up at a capped rate, so it never jumps and never
 * outruns the comfort ceiling (DRIFT.maxDegS, about two degrees a second).
 *
 * Option `drift`: off | slow | more, default slow. Off stops the turning and the
 * bob (a tile still catches up to its band if it lagged); the pictures' own
 * slide inside their frames follows the same level through `pic`.
 * ==========================================================================*/

export const DEG = Math.PI / 180;
export const DRIFT_CHOICES = Object.freeze(['off', 'slow', 'more']);
export const DRIFT_DEFAULT = 'slow';

export const DRIFT = Object.freeze({
  bandDegS: Object.freeze([0.34, -0.26, 0.42, -0.3, 0.38, -0.22]),   // slow: degrees a second per band, bottom first (wave 4: up to six)
  bobDeg: 1.1, bobPeriodS: 19, bobSpreadS: 6,
  catchPerS: 0.35,                                 // proportional catch-up toward the band, per second
  catchMaxDegS: 0.7,
  maxDegS: 2,                                      // the comfort ceiling nothing here may pass
});

const LEVELS = Object.freeze({
  off: Object.freeze({ rate: 0, bob: 0, pic: 0 }),
  slow: Object.freeze({ rate: 1, bob: 1, pic: 1 }),
  more: Object.freeze({ rate: 2.4, bob: 1.5, pic: 1.6 }),
});

/** The multipliers of a choice (rate of the band turn, bob size, picture slide). */
export const driftLevel = (v) => LEVELS[v] || LEVELS[DRIFT_DEFAULT];

const wrap = (a) => Math.atan2(Math.sin(a), Math.cos(a));

/**
 * createDrift(layout) for the tiles of computeLayout() ({ band } each).
 *   step(dt, level, holdOf)  holdOf(i) -> 0 (drifting) .. 1 (held)
 *   azOff(i)                 radians to add to the tile's base azimuth
 *   elOff(i, time, level, hold)  radians to add to its elevation (the bob)
 *   speed(i)                 the last step's azimuth speed of tile i, radians a second (tests)
 */
export function createDrift(layout) {
  const n = layout.length;
  const bands = Math.max(1, 1 + layout.reduce((m, t) => Math.max(m, t.band | 0), 0));
  const bandOff = new Float64Array(bands);
  const off = new Float64Array(n);
  const spd = new Float64Array(n);
  const bandOf = layout.map((t) => t.band | 0);
  const bobP = layout.map((t, i) => DRIFT.bobPeriodS + DRIFT.bobSpreadS * Math.sin(i * 2.39));
  const bobPh = layout.map((t, i) => (i * 1.618) % (2 * Math.PI));
  return {
    step(dt, level, holdOf) {
      const d = Math.max(0, Math.min(0.1, dt || 0));
      const lv = level || LEVELS.slow;
      for (let b = 0; b < bands; b++) bandOff[b] = wrap(bandOff[b] + (DRIFT.bandDegS[b % DRIFT.bandDegS.length] || 0) * lv.rate * DEG * d);
      for (let i = 0; i < n; i++) {
        const b = bandOf[i];
        const hold = Math.max(0, Math.min(1, holdOf ? holdOf(i) : 0));
        const w = (DRIFT.bandDegS[b % DRIFT.bandDegS.length] || 0) * lv.rate * DEG;
        const lag = wrap(bandOff[b] - off[i]);
        const cmax = DRIFT.catchMaxDegS * DEG;
        let c = lag * DRIFT.catchPerS;
        c = c > cmax ? cmax : c < -cmax ? -cmax : c;
        let v = (w + c) * (1 - hold);
        const vmax = DRIFT.maxDegS * DEG;
        v = v > vmax ? vmax : v < -vmax ? -vmax : v;
        off[i] = wrap(off[i] + v * d);
        spd[i] = v;
      }
    },
    azOff: (i) => off[i] || 0,
    elOff(i, time, level, hold) {
      const lv = level || LEVELS.slow;
      return DRIFT.bobDeg * DEG * lv.bob * (1 - (hold || 0)) * Math.sin((2 * Math.PI * time) / bobP[i] + bobPh[i]);
    },
    speed: (i) => spd[i] || 0,
    bandOff: (b) => bandOff[b] || 0,
    lag: (i) => wrap(bandOff[bandOf[i]] - off[i]),
  };
}
