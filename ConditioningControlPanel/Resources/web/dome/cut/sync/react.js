/* ============================================================================
 * dome/cut/sync/react.js - what moves to what (lane SYNC). Pure: no three.js,
 * no DOM; node tests read it bare. look.js feeds it the sound and the grid each
 * frame and hands its `drive` to the things that draw.
 *
 * ONE LAYER, ONE VOICE (research/SYNC.md: Rez, Thumper):
 *   kick     the breath: the tiles and the picture swell a little (zoom), a
 *            ring runs out across the floor, a soft glow round the heart
 *   bass     the fog: it thickens and swells, and the mist with it
 *   mids     light: shimmers travel across the dome, faster as the mids rise
 *   highs    the dust: it brightens and sparkles
 *   the bar  a wave of light from the heart outward across the tiles
 *   the section   the colours move (heat: cool in a break, hot on a drop), the
 *            fog clears in a break, and the bar before a drop everything pulls
 *            back a little (hush) so the drop has somewhere to come from
 *   the drop the big moment: a wide wave, the fog and the glow surge, the
 *            heart's light opens, then it settles over a few seconds
 *   the floor (wave 2, lane COLLAGE) the spiral morphs: drive.spiral holds the
 *            floor's morph uniforms from show/spiral.js (the section shapes it,
 *            the bar turns it, the kick swells it, the drop blooms it), scaled
 *            by inp.collage; sync/air.js hands them to the floor
 *
 * COMFORT. Nothing here is a strobe: every term that changes brightness over
 * the whole view (amb, sky, fog, the drop's surge) is slew-limited so that even
 * a jump of its input takes FULL_VIEW_RISE_S (0.3 s) to arrive. The per-beat
 * terms are small and local (a swell of 1 to 2 per cent, a ring, a travelling
 * band). Motion `low` halves every one of them (the dome's motion share, 1 in
 * full, 0.5 in low). `react: off` holds everything at rest.
 * ==========================================================================*/

import { createSpiralMorph } from '../show/spiral.js';

export const REACT_CHOICES = Object.freeze(['soft', 'strong', 'off']);
export const REACT_DEFAULT = 'soft';
export const FULL_VIEW_RISE_S = 0.3;

/** How much each choice moves the room. */
export const GAINS = Object.freeze({
  off: Object.freeze({ zoom: 0, fog: 0, light: 0, wave: 0, ring: 0, dust: 0, colour: 0, drop: 0 }),
  soft: Object.freeze({ zoom: 0.012, fog: 0.3, light: 0.7, wave: 0.7, ring: 0.7, dust: 0.7, colour: 1, drop: 0.7 }),
  strong: Object.freeze({ zoom: 0.022, fog: 0.5, light: 1, wave: 1, ring: 1, dust: 1, colour: 1, drop: 1 }),
});

/** A section kind's fog (1 = the dome's own amount) and heat (0 cool .. 1 hot). Unknown kinds go by their energy. */
export const SECTION_LOOK = Object.freeze({
  intro: Object.freeze({ fog: 0.85, heat: 0.3 }),
  build: Object.freeze({ fog: 1.0, heat: 0.55 }),
  drop: Object.freeze({ fog: 1.12, heat: 1 }),
  break: Object.freeze({ fog: 0.6, heat: 0.1 }),
  float: Object.freeze({ fog: 0.7, heat: 0.05 }),
  outro: Object.freeze({ fog: 0.7, heat: 0 }),
});
export function sectionLook(kind, energy = 0.5) {
  return SECTION_LOOK[kind] || { fog: 0.6 + 0.5 * energy, heat: Math.max(0, Math.min(1, energy)) };
}

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
/** Move cur toward target, no faster than the whole range in riseS going up or fallS going down. Pure. */
export function slew(cur, target, dt, riseS, fallS = riseS, range = 1) {
  const d = target - cur;
  if (d > 0) return cur + Math.min(d, (range * dt) / riseS);
  return cur + Math.max(d, -(range * dt) / fallS);
}

export function restDrive() {
  return { zoom: 0, fog: 1, puffs: 1, sky: 0, amb: 0.3, shimmer: 0, flow: 0, waveR: 2, waveA: 0, ringR: 2, ringA: 0, beat: 0,
    dust: 0, mist: 0, heat: 0.4, hush: 0, drop: 0, swell: 0, glow: 0.6, breathT: 0, k: 1, dim: 0 };
}

/**
 * createReact() -> { drive, step(dt, inp) }.
 * inp: { energy { level, kick, bass, mid, high }, beatS (a beat's length), sinceBeat, sinceBar (seconds since the
 *   last beat and the last bar's one), barPos (bars elapsed, continuous), beatHeight (0..1, how strong the last beat
 *   was), section { kind, energy, since, until, next }, choice 'soft' | 'strong' | 'off', motion (1 .. 0.5),
 *   playing, roomDim (how far the room's own lights are down under the picture, 0..1), dropE (cut.energy.drop,
 *   round 2: 1 on a drop the level marks, so a drop with no 'drop' section still surges) }.
 * drive (see restDrive): zoom (scale share), fog and puffs (multipliers of the dome's fog), sky (added lift), amb
 *   (the heart's spill, 0..1), shimmer 0..1 and flow (radians, running), waveR (radians from the heart) and waveA,
 *   ringR (0..1 across the floor) and ringA, beat (the soft glow), dust, mist, heat 0..1, hush 0..1, drop 0..1,
 *   swell (the picture's own breath), glow (the picture's light), breathT (the crown halos' time), k (the share
 *   left by the motion setting), dim (the dome's own dim, 0..1).
 */
export function createReact() {
  const drive = restDrive();
  let dropHeld = 0, lastKind = null, bigWave = 0, dropWas = false;
  // wave 2 (lane COLLAGE): the floor spiral's morph rides the same inputs
  const spiral = createSpiralMorph();
  const spIn = { energy: null, section: null, barPos: 0, beatS: 0.5, choice: REACT_DEFAULT, collage: 1, motion: 1, playing: false };
  drive.spiral = spiral.u;
  return {
    drive,
    step(dt, inp) {
      const step = clamp(dt || 0, 0, 0.1);
      const g = GAINS[inp.choice] || GAINS[REACT_DEFAULT];
      const mk = inp.motion == null ? 1 : inp.motion;
      const on = inp.playing && inp.choice !== 'off';
      const E = inp.energy;
      const sec = inp.section || { kind: 'build', energy: 0.5, since: 99, until: Infinity, next: null };
      const look = sectionLook(sec.kind, sec.energy);
      const beatS = inp.beatS > 0 ? inp.beatS : 0.6;
      const barS = beatS * (inp.beatsPerBar || 4);
      drive.k = mk;

      // the bar before a drop: pull back
      const hushWant = on && sec.next === 'drop' && sec.until < barS ? 1 - sec.until / barS : 0;
      drive.hush = slew(drive.hush, hushWant, step, 0.5, 0.4);
      // the drop: a surge that arrives over the full-view rise and settles over a few seconds
      if (sec.kind !== lastKind) {
        if (on && sec.kind === 'drop' && sec.since < 1.5) { dropHeld = 1; bigWave = 1; }
        lastKind = sec.kind;
      }
      // round 2: a drop the level marks ahead (or the live follower notices) surges the room the same way
      const dropE = inp.dropE || 0;
      // (wave 2, lane COLLAGE: cut.energy.drop starts at the drop's strength, 0.82 to 0.88 on the test level, so the
      // old test for 0.9 never fired; a rise past 0.3 is the drop)
      if (on && dropE > 0.3 && !dropWas) { dropHeld = 1; bigWave = 1; }
      dropWas = dropE > 0.3;
      dropHeld = Math.max(0, dropHeld - step / 4.5);
      drive.drop = slew(drive.drop, on ? dropHeld * g.drop : 0, step, FULL_VIEW_RISE_S, 1.2);

      // kick: the breath (small, local, known ahead when a level file is loaded)
      drive.zoom = on ? E.kick * g.zoom * mk * (1 + 0.6 * drive.drop) : 0;
      drive.swell = on ? E.kick * (g.zoom * 1.6) * mk : 0;
      drive.beat = on ? E.kick * g.light * mk * (1 - 0.5 * drive.hush) : 0;
      // the ring on the floor: out from the centre over one beat, as tall as the beat was
      const ru = inp.sinceBeat >= 0 ? inp.sinceBeat / beatS : 2;
      drive.ringR = clamp(ru, 0, 2);
      drive.ringA = on ? g.ring * mk * (0.35 + 0.65 * (inp.beatHeight == null ? 0.7 : inp.beatHeight)) * Math.max(0, 1 - ru) * (1 - 0.6 * drive.hush) : 0;

      // bass: the fog (a whole-view change, so slewed) and the mist
      const fogWant = on ? clamp(look.fog * (1 - 0.25 * drive.hush) * (1 + g.fog * (Math.pow(E.bass, 1.5) * 1.2 - 0.3)) + 0.25 * drive.drop, 0.45, 1.5) : 1;
      drive.fog = slew(drive.fog, fogWant, step, 0.6, 0.9);
      drive.puffs = slew(drive.puffs, on ? clamp(0.55 + 0.45 * look.fog + 0.2 * drive.drop, 0.5, 1) : 1, step, 2, 2);
      drive.mist = slew(drive.mist, on ? 0.45 * g.fog / 0.3 * E.bass * mk : 0, step, 0.4, 0.6);
      drive.sky = slew(drive.sky, on ? clamp(0.10 * E.level * g.light + 0.14 * drive.drop - 0.05 * drive.hush, 0, 0.3) : 0, step, FULL_VIEW_RISE_S * 1.5, 0.8, 0.3);

      // mids: the shimmers (their brightness is local, their travel follows the mids)
      drive.shimmer = slew(drive.shimmer, on ? clamp(Math.pow(E.mid, 1.3) * g.light * (0.5 + 0.5 * look.heat + 0.3 * drive.drop) * (1 - 0.5 * drive.hush), 0, 1) * mk : 0, step, 0.15, 0.3);
      drive.flow += step * mk * (on ? 0.25 + 1.6 * E.mid : 0.1);
      if (drive.flow > 6283.18) drive.flow -= 6283.18;

      // highs: the dust
      drive.dust = slew(drive.dust, on ? clamp(Math.pow(E.high, 1.2) * g.dust, 0, 1) : 0, step, 0.1, 0.25);

      // the bar: a wave from the heart outward, over two beats; the drop's own is wider, slower and brighter
      const wu = inp.sinceBar >= 0 ? inp.sinceBar / (2 * beatS) : 2;
      if (bigWave > 0 && wu > 1.6) bigWave = 0;
      const big = bigWave > 0 ? 1 : 0;
      drive.waveR = clamp(wu, 0, 2) * (1.9 + 0.6 * big);
      drive.waveA = on ? g.wave * mk * (0.35 + 0.45 * sec.energy + 0.9 * big * g.drop) * Math.max(0, 1 - wu * (big ? 0.7 : 1)) * (1 - 0.6 * drive.hush) : 0;

      // the heart's spill and light (whole-view: slewed)
      drive.amb = slew(drive.amb, on ? clamp((0.3 + 0.7 * E.level) * (1 - 0.35 * drive.hush) + 0.3 * drive.drop, 0, 1.3) : 0.3, step, FULL_VIEW_RISE_S * 1.3, 0.8, 1.3);
      drive.glow = slew(drive.glow, on ? clamp(0.6 + 0.4 * E.level * g.light + 0.5 * drive.drop - 0.2 * drive.hush, 0.3, 1.5) : 0.6, step, FULL_VIEW_RISE_S * 1.3, 0.8, 1.5);

      // the room's own lights (the dome's dim): down while a track plays so the heart is the light of the room, a
      // little further down in the hush before a drop, and opened by the drop (a whole-view change: slewed)
      const dimBase = inp.roomDim > 0 ? inp.roomDim : 0;
      // pass 22 (lane SCORE): the streak draws the room in round the targets (inp.focus 0..1, already slewed over 1.2 s)
      const focusDim = inp.playing && inp.focus > 0 ? 0.25 * Math.min(1, inp.focus) : 0;
      drive.dim = slew(drive.dim, inp.playing && (dimBase > 0 || focusDim > 0) ? clamp(dimBase * (1 + 0.3 * drive.hush - 0.45 * drive.drop) + focusDim, 0, 0.8) : 0, step, 1.2, 1.2);

      // the section: the colours move
      drive.heat = slew(drive.heat, on && g.colour ? clamp(look.heat + 0.15 * drive.drop, 0, 1) : 0.4, step, 2.5, 2.5);
      // the crown halos swell once every two bars (breath.js runs a ten second sine on this time)
      drive.breathT = on && inp.barPos != null ? (inp.barPos / 2) * 10 : drive.breathT + step;
      // the floor spiral (lane COLLAGE)
      spIn.energy = E; spIn.section = sec; spIn.barPos = inp.barPos; spIn.beatS = beatS; spIn.choice = inp.choice;
      spIn.collage = inp.collage == null ? 1 : inp.collage; spIn.motion = mk; spIn.playing = !!inp.playing;
      spIn.open = inp.open || 0; spIn.rate = inp.rate == null ? 1 : inp.rate;   // pass 20 (lane ROOM): the ladder, the Stillness
      spiral.step(step, spIn);
      return drive;
    },
  };
}

/**
 * A palette (the eight roles as '#rrggbb') moved for a heat 0..1: cool (toward violet, paler, a little less
 * saturated) at 0, itself at HEAT_HOME, hot (warmer, more saturated) at 1. Pure; hsl is { rgbToHsl, hslToRgb } on
 * 0..1 triples and rgb is { hexToRgb, rgbToHex }, handed in so this file stays free of imports.
 */
export const HEAT_HOME = 0.5;
export const HEAT_TURN = Object.freeze({ coolHue: -0.07, hotHue: 0.035, coolSat: 0.82, hotSat: 1.12, coolLight: 1.05, hotLight: 1.0 });
export function heatPalette(palette, heat, { rgbToHsl, hslToRgb, hexToRgb, rgbToHex }, keep = ['ink', 'ground']) {
  const u = heat < HEAT_HOME ? (HEAT_HOME - heat) / HEAT_HOME : 0;          // 0..1 toward cool
  const w = heat > HEAT_HOME ? (heat - HEAT_HOME) / (1 - HEAT_HOME) : 0;    // 0..1 toward hot
  const dh = HEAT_TURN.coolHue * u + HEAT_TURN.hotHue * w;
  const ks = 1 + (HEAT_TURN.coolSat - 1) * u + (HEAT_TURN.hotSat - 1) * w;
  const kl = 1 + (HEAT_TURN.coolLight - 1) * u + (HEAT_TURN.hotLight - 1) * w;
  const out = {};
  if (u === 0 && w === 0) return { ...palette };          // at home the palette is itself, value for value
  for (const role of Object.keys(palette)) {
    if (keep.includes(role) || !/^#[0-9a-f]{6}$/i.test(String(palette[role]))) { out[role] = palette[role]; continue; }
    const [h, s, l] = rgbToHsl(hexToRgb(palette[role]));
    out[role] = rgbToHex(hslToRgb([((h + dh) % 1 + 1) % 1, clamp(s * ks, 0, 1), clamp(l * kl, 0, 1)]));
  }
  return out;
}
/** The heat a palette is cut for: a few steps, so the room is repainted on a section change and not every frame. */
export function heatStep(heat) { return Math.round(clamp(heat, 0, 1) * 4) / 4; }
