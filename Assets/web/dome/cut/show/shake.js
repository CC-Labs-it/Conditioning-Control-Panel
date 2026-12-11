/* ============================================================================
 * dome/cut/show/shake.js - the Deeper performance's screen shake as a push of
 * the ROOM (lane HOUSE, round 9). Pure: no three.js, no DOM; node tests read it.
 *
 * On the desktop an author's shake moves the whole screen. In the headset the
 * view never moves (comfort: the room moves, never the player's view), so a
 * 'cue' of kind shake pushes the dome's world group (the shell, the tiles, the
 * floor, the room's air) once, down and a little away and to one side, sized
 * by the cue's strength k, and settles: the beat nudge's own shape
 * (show/nudge.js nudgeShape), longer and a few times larger. show/index.js
 * fires one large seam strike with each push. A run of shakes inside
 * SHAKE.mergeBeats beats of the last push is that same push (a stronger one
 * tops it up, and nothing new strikes). The video, the cards and the hud hang
 * in the rig and never move with it. In the dome's low motion the push is
 * nothing and only the strike stays.
 *
 *   createShake() -> { cue(k, t, beatS, motionLow) -> 'push' | 'merged' | null, step(dt), offset, metres(), clear(), pushes, merged }
 * ==========================================================================*/

import { nudgeShape } from './nudge.js';

export const SHAKE = Object.freeze({
  mergeBeats: 2,            // shakes this close to the last push are that push
  m: 0.022,                 // metres of push at k = 1 (the beat nudge's soft is 0.004)
  floorK: 0.35,             // the least a shake pushes, as a share of m (an authored shake is never invisible)
  tauS: 0.11,               // the push peaks this long after the cue
  lifeS: 1.1,               // and is gone by then
  dir: Object.freeze({ x: 0.35, y: -0.75, z: -0.55 }),   // down, a little away and to one side (alternating)
});

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);

export function createShake() {
  const p = { live: false, age: 0, amp: 0, side: 1, x: 0, y: 0, z: 0 };
  const offset = { x: 0, y: 0, z: 0 };
  let lastAt = -Infinity, pushes = 0, merged = 0;
  return {
    offset,
    get pushes() { return pushes; },
    get merged() { return merged; },
    /** A shake cue at clock time t: a new push, or merged into the last one, or null (nothing to push in low motion). */
    cue(k, t, beatS = 0.5, motionLow = 0) {
      const s = clamp(Number(k), 0, 1);
      const amp = SHAKE.m * Math.max(SHAKE.floorK, Number.isFinite(s) ? s : 1) * (1 - clamp(motionLow, 0, 1));
      const win = SHAKE.mergeBeats * (beatS > 0.05 ? beatS : 0.5);
      if (Number.isFinite(t) && t - lastAt < win && t >= lastAt) {
        merged++;
        if (p.live && amp > p.amp) p.amp = amp;   // a stronger shake in the run tops the push up, never restarts it
        return 'merged';
      }
      lastAt = Number.isFinite(t) ? t : lastAt;
      pushes++;
      if (amp <= 0) return null;
      p.side = -p.side;
      const L = Math.hypot(SHAKE.dir.x, SHAKE.dir.y, SHAKE.dir.z) || 1;
      p.x = (SHAKE.dir.x * p.side) / L; p.y = SHAKE.dir.y / L; p.z = SHAKE.dir.z / L;
      p.live = true; p.age = 0; p.amp = amp;
      return 'push';
    },
    step(dt) {
      const d = clamp(Number(dt) || 0, 0, 0.1);
      offset.x = 0; offset.y = 0; offset.z = 0;
      if (!p.live) return offset;
      p.age += d;
      if (p.age >= SHAKE.lifeS) { p.live = false; return offset; }
      // the nudge's attack and decay, faded to nothing by the end of its life so it never stops in a step
      const a = nudgeShape(p.age, SHAKE.tauS) * p.amp * (1 - Math.pow(p.age / SHAKE.lifeS, 3));
      offset.x = p.x * a; offset.y = p.y * a; offset.z = p.z * a;
      return offset;
    },
    metres() { return Math.hypot(offset.x, offset.y, offset.z); },
    /** A seek or a new run: the run is forgotten and nothing pushes. */
    clear() { p.live = false; lastAt = -Infinity; offset.x = 0; offset.y = 0; offset.z = 0; },
  };
}
