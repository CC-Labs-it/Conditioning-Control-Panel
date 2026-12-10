/* ============================================================================
 * dome/cut/show/nudge.js - the beat nudge (lane COLLAGE, point 4). Pure: no
 * three.js, no DOM; node tests read it bare.
 *
 * The owner asked for "actual screenshake (subtle, on the beat)". In the
 * headset the camera and the rig never move (rule 5), so the ROOM moves: on
 * each kick the dome's world group (the shell, the tiles, the floor, the room's
 * air) gives one small soft push, down and a little away, and settles before
 * the next beat. The play field, the cards, the blades and the picture of the
 * video hang in the rig, so they stay where they are. The voice: the kick.
 *
 * The push is an attack and decay, x e^(1 - x) with x = age / tau: 0 at the
 * kick, 1 at tau (about 50 ms at 128 BPM), under a hundredth by nine tenths of
 * a beat. Its size is a few millimetres (`soft`) to about a centimetre
 * (`strong`), scaled by the kick's strength, larger for a few bars after a drop,
 * and nothing at all in low motion or with `nudge: off`. A few pushes may
 * overlap; their sum is capped. On the flat page the same push turns the
 * camera a few pixels (FLAT_RAD_PER_M).
 * ==========================================================================*/

export const NUDGE_CHOICES = Object.freeze(['off', 'soft', 'strong']);
export const NUDGE_DEFAULT = 'soft';
/** Metres of push for a kick of strength 1, per choice. */
export const NUDGE_M = Object.freeze({ off: 0, soft: 0.004, strong: 0.008 });
export const NUDGE = Object.freeze({
  tauShare: 0.11,             // tau as a share of the beat ...
  tauS: Object.freeze([0.035, 0.07]),   // ... kept inside this
  dropBoost: 0.8,             // a drop adds this share while cut.energy.drop is 1
  capShare: 1.6,              // the sum of overlapping pushes never passes this many single pushes
  lifeBeats: 1.2,             // a push is dropped after this many beats
  minStrength: 0.12,          // a kick weaker than this pushes nothing
  flatRadPerM: 0.8,           // the flat page: camera pitch per metre of push (4 mm is about 3 pixels)
  dir: Object.freeze({ x: 0, y: -0.8, z: -0.6 }),   // down and a little away, in the scene
  sway: 0.22,                 // alternate kicks lean this much left and right
});

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);

/** The push's tau for a beat of beatS seconds. */
export const nudgeTau = (beatS) => clamp((beatS > 0 ? beatS : 0.5) * NUDGE.tauShare, NUDGE.tauS[0], NUDGE.tauS[1]);

/** The shape of one push at `age` seconds: 0 at the kick, 1 at tau, settling after. Pure. */
export function nudgeShape(age, tau) {
  if (!(age > 0) || !(tau > 0)) return 0;
  const x = age / tau;
  return x * Math.exp(1 - x);
}

/**
 * createNudge(size = 4) -> { kick(strength, beatS, choice, motionLow, drop), step(dt), offset { x, y, z }, metres() }.
 * offset is the room's push this frame in metres (scene axes). motionLow is the dome's low share (0 full .. 1 low):
 * the push fades with it and is nothing in low.
 */
export function createNudge(size = 4) {
  const pool = [];
  for (let i = 0; i < size; i++) pool.push({ live: false, age: 0, tau: 0.05, amp: 0, life: 1, x: 0, y: 0, z: 0 });
  let next = 0, count = 0;
  const offset = { x: 0, y: 0, z: 0 };
  return {
    offset,
    get count() { return count; },
    kick(strength, beatS, choice, motionLow = 0, drop = 0) {
      const s = clamp(Number(strength) || 0, 0, 1);
      const m = (NUDGE_M[choice] == null ? NUDGE_M[NUDGE_DEFAULT] : NUDGE_M[choice]) * (1 - clamp(motionLow, 0, 1));
      if (s < NUDGE.minStrength || m <= 0) return false;
      const k = pool[next]; next = (next + 1) % pool.length;
      const side = (count++ % 2 === 0 ? 1 : -1) * NUDGE.sway;
      const L = Math.hypot(NUDGE.dir.x + side, NUDGE.dir.y, NUDGE.dir.z) || 1;
      k.live = true; k.age = 0; k.tau = nudgeTau(beatS);
      k.life = Math.max(0.2, (beatS > 0 ? beatS : 0.5) * NUDGE.lifeBeats);
      k.amp = m * s * (1 + NUDGE.dropBoost * clamp(drop, 0, 1));
      k.x = (NUDGE.dir.x + side) / L; k.y = NUDGE.dir.y / L; k.z = NUDGE.dir.z / L;
      return true;
    },
    step(dt) {
      const d = clamp(Number(dt) || 0, 0, 0.1);
      offset.x = 0; offset.y = 0; offset.z = 0;
      let biggest = 0;
      for (const k of pool) {
        if (!k.live) continue;
        k.age += d;
        if (k.age >= k.life) { k.live = false; continue; }
        const a = nudgeShape(k.age, k.tau) * k.amp;
        offset.x += k.x * a; offset.y += k.y * a; offset.z += k.z * a;
        if (k.amp > biggest) biggest = k.amp;
      }
      const len = Math.hypot(offset.x, offset.y, offset.z), cap = biggest * NUDGE.capShare;
      if (len > cap && len > 0) { const f = cap / len; offset.x *= f; offset.y *= f; offset.z *= f; }
      return offset;
    },
    metres() { return Math.hypot(offset.x, offset.y, offset.z); },
    clear() { for (const k of pool) k.live = false; offset.x = 0; offset.y = 0; offset.z = 0; },
  };
}
