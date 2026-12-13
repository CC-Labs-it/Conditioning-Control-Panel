/* ============================================================================
 * dome/cut/show/spiral.js - the floor spiral that morphs with the song (lane
 * COLLAGE, point 3). Pure: no three.js, no DOM; node tests read it bare.
 *
 * The floor under the player is the dome's own floor (dome/air/floor.js), the
 * Loom's field spiral woven into a disc, mounted by sync/air.js with its morph
 * seam on: its arms, turns and thickness become numbers this file moves.
 *   the section   picks the shape: arm count (always even, so the two thread
 *                 colours meet cleanly), how far the arms wind (turns) and how
 *                 thick they are; a change of count cross-fades over a few
 *                 seconds, turns and thickness ease
 *   the build     winds the arms tighter as it rises toward a drop
 *   the bar       turns it: a few degrees each bar, most of it in the bar's
 *                 first half, so the floor steps round with the music
 *   the kick      swells the arms (thicker and a little brighter)
 *   the drop      blooms it: the threads brighten and a bright ring runs out
 *                 from under the player to the rim over about a bar and a half
 * It never leaves the floor and never lifts into the view. `react: off` holds
 * it at the Hypnodrome's own spiral, low motion halves every term, and the
 * `collage` choice scales them (calm, alive, wild).
 * ==========================================================================*/

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
const smooth = (u) => { const x = clamp(u, 0, 1); return x * x * (3 - 2 * x); };
const DEG = Math.PI / 180;

/** The Hypnodrome's own field spiral (floor.js FIELD): the rest every shape eases from. */
export const SPIRAL_REST = Object.freeze({ arms: 4, turns: 1.25, duty: 0.42 });
/** The shape of each section kind. Unknown kinds go by their energy (spiralLook). */
export const SPIRAL_LOOK = Object.freeze({
  intro: Object.freeze({ arms: 2, turns: 0.95, duty: 0.36 }),
  build: Object.freeze({ arms: 4, turns: 1.3, duty: 0.4 }),
  drop: Object.freeze({ arms: 6, turns: 1.65, duty: 0.47 }),
  break: Object.freeze({ arms: 2, turns: 0.7, duty: 0.3 }),
  float: Object.freeze({ arms: 2, turns: 0.6, duty: 0.28 }),
  outro: Object.freeze({ arms: 2, turns: 0.8, duty: 0.32 }),
});
export const SPIRAL = Object.freeze({
  morphS: 2.8,            // a change of arm count cross-fades over this long
  easeS: 2.4,             // turns and thickness ease with this time constant
  buildTurns: 0.45,       // a full build winds this many extra turns
  barStepDeg: 4,          // the floor's turn each bar (alive) ...
  barStepShare: 0.5,      // ... most of it within this first share of the bar
  kickDuty: 0.07, kickSwell: 0.5,
  bloomBars: 1.5,         // the drop's ring reaches the rim in this many bars
  dropEdge: 0.3,          // cut.energy.drop rising past this is a drop
  openTurns: 0.4, openDuty: 0.08, openSwell: 0.25,   // pass 20 (lane ROOM): the ladder's open floor at full (guesses)
});

export function spiralLook(kind, energy = 0.5) {
  if (SPIRAL_LOOK[kind]) return SPIRAL_LOOK[kind];
  const e = clamp(energy, 0, 1);
  return { arms: e > 0.8 ? 6 : e > 0.45 ? 4 : 2, turns: 0.7 + 0.9 * e, duty: 0.3 + 0.16 * e };
}

/** How far through its bar's turn the floor is at bar position barPos (bars, continuous): whole bars plus an eased share. */
export function barTurn(barPos) {
  const n = Math.floor(barPos), f = barPos - n;
  return n + smooth(f / SPIRAL.barStepShare);
}

/**
 * createSpiralMorph() -> { u, step(dt, inp) } where u holds the floor's morph uniforms by name (uArmA, uArmB,
 * uArmMix, uTurns, uDuty, uSpin, uSwell, uBloom, uBloomR). inp: { energy (cut.energy), section { kind, energy },
 * barPos, beatS, choice (react's), collage (0.6 calm .. 1 alive .. 1.4 wild), motion (1 .. 0.5), playing }.
 */
export function createSpiralMorph() {
  const u = { uArmA: SPIRAL_REST.arms, uArmB: SPIRAL_REST.arms, uArmMix: 0, uTurns: SPIRAL_REST.turns, uDuty: SPIRAL_REST.duty,
    uSpin: 0, uSwell: 0, uBloom: 0, uBloomR: 0 };
  let turnWas = null, dropWas = false, bloomAge = 99, dutyBase = SPIRAL_REST.duty;
  const st = {
    u,
    step(dt, inp) {
      const d = clamp(Number(dt) || 0, 0, 0.1);
      const on = !!inp.playing && inp.choice !== 'off';
      const amt = on ? (inp.collage == null ? 1 : inp.collage) : 0;
      const mk = inp.motion == null ? 1 : inp.motion;
      const E = inp.energy || {};
      const sec = inp.section || { kind: 'build', energy: 0.5 };
      const look = on ? spiralLook(sec.kind, sec.energy) : SPIRAL_REST;
      const share = clamp(amt, 0, 1.6) * clamp(mk, 0, 1);
      const k = 1 - Math.exp(-d / SPIRAL.easeS);
      // the arm count: calm keeps nearer the rest (2 and 6 become 4 below half the amount)
      const armsWant = amt < 0.75 && look.arms !== 4 ? (look.arms < 4 ? 2 : 4) : look.arms;
      if (u.uArmMix <= 0 && armsWant !== u.uArmA) { u.uArmB = armsWant; u.uArmMix = 1e-6; }
      if (u.uArmMix > 0) {
        u.uArmMix = Math.min(1, u.uArmMix + d / SPIRAL.morphS);
        if (u.uArmMix >= 1) { u.uArmA = u.uArmB; u.uArmMix = 0; }
      }
      // turns and thickness: the section's, the build winding tighter, scaled by the amount from the rest
      // pass 20 (lane ROOM): the multiplier's steps 6 and 7 open the floor (inp.open 0..1, eased by the caller): the arms
      // unwind and thicken a little and glow a little more; at motion low the opening is half
      const open = on ? clamp(inp.open || 0, 0, 1) * clamp(mk, 0.5, 1) : 0;
      const turnsWant = SPIRAL_REST.turns + (look.turns - SPIRAL_REST.turns) * share + SPIRAL.buildTurns * clamp(E.build || 0, 0, 1) * share - SPIRAL.openTurns * open;
      const dutyWant = SPIRAL_REST.duty + (look.duty - SPIRAL_REST.duty) * share + SPIRAL.openDuty * open;
      u.uTurns += (turnsWant - u.uTurns) * k;
      dutyBase += (dutyWant - dutyBase) * k;
      // the kick swells the arms (known ahead: cut.energy.kick peaks on the hit): thicker and a little brighter
      const kick = on ? clamp(E.kick || 0, 0, 1) : 0;
      u.uSwell = kick * SPIRAL.kickSwell * share + SPIRAL.openSwell * open;
      u.uDuty = clamp(dutyBase + SPIRAL.kickDuty * kick * share, 0.15, 0.7);
      // the bar turns it, a little each bar; a seek or a jump never spins it
      if (on && inp.barPos != null && Number.isFinite(inp.barPos)) {
        const bt = barTurn(inp.barPos);
        if (turnWas != null) {
          const step = bt - turnWas;
          // pass 20 (lane ROOM): in a Stillness the turn slows with the room (inp.rate)
          if (step > 0 && step < 1.5) u.uSpin += step * SPIRAL.barStepDeg * DEG * share * (inp.rate == null ? 1 : clamp(inp.rate, 0, 2));
        }
        turnWas = bt;
      } else turnWas = null;
      if (u.uSpin > 1000) u.uSpin -= 2 * Math.PI * 100;
      // the drop: a bloom of the threads and a ring running out to the rim
      const drop = on ? clamp(E.drop || 0, 0, 1) : 0;
      // cut.energy.drop starts at the drop's strength (about 0.8 to 0.9 on the test level), so a rise past
      // SPIRAL.dropEdge is the drop
      if (drop > SPIRAL.dropEdge && !dropWas) bloomAge = 0;
      dropWas = drop > SPIRAL.dropEdge;
      bloomAge += d;
      const barS = (inp.beatS > 0 ? inp.beatS : 0.5) * 4;
      u.uBloomR = clamp(bloomAge / (SPIRAL.bloomBars * barS), 0, 1.2);
      u.uBloom = Math.min(1, drop / 0.85) * share * (u.uBloomR < 1.15 ? 1 : 0.6);
      return u;
    },
  };
  return st;
}
