/* ============================================================================
 * dome/cut/show/kenburns.js - Ken Burns on the collage (lane COLLAGE, point 1).
 * Pure: no three.js, no DOM; node tests read it bare.
 *
 * Every tile of the dome's wall slowly zooms and pans inside its own frame,
 * each on its own slow path: a zoom between KB.zMin and zMin + zSpan and a pan
 * that never shows past the picture, three sines per tile with periods drawn
 * from its index so no two tiles move alike and none of them is ever still.
 * The paths all run on ONE phase clock, so the music leans on every tile at
 * once: the clock runs a little faster as the section's energy rises, and it
 * gets a gentle push just after each bar line (the voice: the bar). The travel
 * (how far each tile zooms and pans) follows the section's energy too, eased
 * over a few seconds so a section change never jumps a picture.
 *
 * The path is applied on top of the tile's own cover fit (shell/tiles.js sets
 * uFitA and uFitB every frame; show/index.js composes this window into them
 * after the shell has stepped), so the dome's own slow drift, its crops and
 * its flipbooks are kept. Low motion halves the travel and the pace.
 * ==========================================================================*/

export const KB = Object.freeze({
  zMin: 1.05,            // the least zoom: a pan always has room
  zSpan: 0.17,           // how much further a tile zooms at full travel (alive, a calm section)
  panShare: 0.9,         // of the room a zoom leaves, how much the pan uses
  periodS: Object.freeze([24, 41]),   // the slowest sine of a tile, from its index
  barPush: 0.7,          // the clock's extra pace just after a bar line ...
  barPushShare: 0.3,     // ... over this first share of the bar
  sectionPace: 0.45,     // the clock's pace grows by this share at a section energy of 1
  sectionTravel: 0.55,   // the travel grows by this share at a section energy of 1
  travelEaseS: 3,        // a change of travel arrives over about this long
});

const TAU = Math.PI * 2;
const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
const fract = (v) => v - Math.floor(v);

/** The three frequencies (radians per phase second) and phases of tile i: fixed by its index, never the same twice. */
export function kbSeed(i, out = { w1: 0, w2: 0, w3: 0, p1: 0, p2: 0, p3: 0 }) {
  const u = fract(Math.sin(i * 12.9898 + 4.1) * 43758.5453);
  const v = fract(Math.sin(i * 78.233 + 1.7) * 24634.6345);
  const P = KB.periodS[0] + (KB.periodS[1] - KB.periodS[0]) * u;
  out.w1 = TAU / P;                         // the zoom, the slowest
  out.w2 = TAU / (P * (0.61 + 0.18 * v));   // the pan across
  out.w3 = TAU / (P * (0.83 + 0.21 * u));   // the pan up and down
  out.p1 = TAU * fract(i * 0.6180339);
  out.p2 = TAU * fract(i * 0.4142135 + 0.3);
  out.p3 = TAU * fract(i * 0.7320508 + 0.6);
  return out;
}

/**
 * Where tile seed s looks at phase time `tau` with travel `amt` (0 none .. about 2): { z, s, ox, oy } where the
 * window over the picture is uv -> (ox, oy) + uv * s (s = 1 / z), always inside 0..1.
 */
export function kbWindow(seed, tau, amt, out = { z: 1, s: 1, ox: 0, oy: 0 }) {
  const a = Math.max(0, amt);
  const z = 1 + (KB.zMin - 1) * Math.min(1, a) + KB.zSpan * a * (0.5 + 0.5 * Math.sin(seed.w1 * tau + seed.p1));
  const s = 1 / z;
  const h = (1 - s) * 0.5 * KB.panShare;   // how far the window's centre may sit from the middle
  const cx = 0.5 + h * Math.sin(seed.w2 * tau + seed.p2);
  const cy = 0.5 + h * Math.sin(seed.w3 * tau + seed.p3);
  out.z = z; out.s = s; out.ox = cx - 0.5 * s; out.oy = cy - 0.5 * s;
  return out;
}

/** Compose the window into a cover fit vec4-like { x, y, z, w } (scale xy, offset zw) in place. */
export function composeFit(fit, win, hold = 0) {
  const k = 1 - clamp(hold, 0, 1);
  if (k <= 0) return fit;
  const s = 1 + (win.s - 1) * k, ox = win.ox * k, oy = win.oy * k;
  fit.z += fit.x * ox; fit.w += fit.y * oy;
  fit.x *= s; fit.y *= s;
  return fit;
}

/** The share of extra pace just after a bar line, from the bar's phase (0 on the line). */
export function barPush(barPhase) {
  const p = clamp(barPhase, 0, 1) / KB.barPushShare;
  if (p >= 1) return 0;
  const k = 1 - p;
  return k * k;
}

/**
 * createKenBurns() -> { tau, travel, step(dt, { amount, pace, sectionE, barPhase, playing, motion }) }.
 * amount and pace come from the `collage` choice, sectionE is cut.energy.section, motion the dome's share (1 .. 0.5).
 */
export function createKenBurns() {
  const st = {
    tau: 0, travel: 1, rate: 1,
    step(dt, inp) {
      const d = clamp(Number(dt) || 0, 0, 0.1);
      const mk = inp.motion == null ? 1 : inp.motion;
      const on = !!inp.playing;
      const sec = on ? clamp(inp.sectionE || 0, 0, 1) : 0.3;
      const push = on ? barPush(inp.barPhase == null ? 1 : inp.barPhase) : 0;
      st.rate = (inp.pace == null ? 1 : inp.pace) * mk * (0.85 + KB.sectionPace * sec) * (1 + KB.barPush * push);
      st.tau += d * st.rate;
      const want = (inp.amount == null ? 1 : inp.amount) * mk * (0.8 + KB.sectionTravel * sec);
      st.travel += (want - st.travel) * (1 - Math.exp(-d / KB.travelEaseS));
      return st;
    },
  };
  return st;
}
