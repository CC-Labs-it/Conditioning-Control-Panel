/* ============================================================================
 * dome/cut/haze/light.js - the light that plays in the steam (lane HAZE, points
 * 2 to 4). Pure: no three.js, no DOM, so node tests read it bare. One reading
 * of the music for the steam, the shafts AND the sync lane's light shell
 * (sync/lights.js), so the three are one picture and never two effects
 * fighting: everything they draw is read from the one state this steps.
 *
 * ONE LAYER, ONE VOICE (research/SYNC-2.md, the Racing Thoughts rule):
 *   kick    the pulse: a soft shell of light leaves the video and runs out
 *           through the field to the player and past him (pulse slots, each
 *           started by a kick 'onset', as tall as the kick)
 *   bass    the warmth: a clear bright and dark recovery. A bass swell warms
 *           and brightens the steam, and as it passes the steam sinks a little
 *           darker than at rest before it settles (bright is the fast reading,
 *           dark what the slow reading holds after it)
 *   hat     the glints: small sparks inside the puffs, a new set lit by every
 *           hat (glint and glintSeed)
 *   snare   a sector: one side of the room flashes softly, the next snare the
 *           other side (sector, sectorAz)
 *   build   the gather: the light draws in toward the video as a build rises
 *   drop    the bloom: the whole field opens up on the drop and settles over a
 *           few bars, with one wide pulse of its own
 *   bar     the shafts' breath (barPhase)
 *   section the colours: heat 0 cool .. 1 hot, eased over seconds
 *   round 9 (lane HOUSE), the Deeper performance's room cues (haze/cue.js),
 *   set each frame with room({ pink, swell, glow }):
 *   pink    the steam leans to the pink pair and the shell lights pink
 *   swell   the steam thickens and brightens (a pink band)
 *   glow    the light in the steam swells along a toy pattern (a haptic)
 *
 * COMFORT. No strobe: what changes the brightness of the whole field (warmth,
 * gather, bloom, heat) rises no faster than the full range in FULL_RISE_S
 * (0.3 s); the pulse is a moving band and the sector one side, both soft.
 * Motion `low` halves every amount (k). Lights `soft` scales them by
 * LIGHTS.soft; `rich` is the full show.
 * ==========================================================================*/

export const LIGHTS_CHOICES = Object.freeze(['soft', 'rich']);
export const LIGHTS_DEFAULT = 'rich';
export const LIGHTS = Object.freeze({ soft: 0.6, rich: 1 });
export const FULL_RISE_S = 0.3;

export const PULSE = Object.freeze({
  slots: 3,              // pulses in flight at once
  speed: 7.5,            // metres a second out from the video (the player, 5 m away, is reached in about 0.65 s)
  width: 0.7,            // the band's half width, metres
  life: 1.3,             // seconds a pulse lives (it is past the player and fading by then)
  refractory: 0.16,      // the Racing Thoughts kick refractory time: a second kick inside it only tops the first up
  dropAmp: 1.6,          // the drop's own pulse
});
export const SECTOR = Object.freeze({ rise: 0.07, fall: 0.55, width: 0.55, step: 2.4 });
export const GLINT = Object.freeze({ fall: 0.12 });
/** A section kind's heat, as the sync lane's room reads it (cool in a break, hot on a drop); unknown kinds by energy. */
export const HEAT = Object.freeze({ intro: 0.3, build: 0.55, drop: 1, break: 0.1, float: 0.05, outro: 0 });

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
/** Move cur toward target, no faster than the full range in riseS going up or fallS going down. Pure. */
export function slew(cur, target, dt, riseS, fallS = riseS) {
  const d = target - cur;
  if (d > 0) return cur + Math.min(d, dt / riseS);
  return cur + Math.max(d, -dt / fallS);
}
/** An exponential ease toward target with time constant tau. Pure. */
export const ease = (cur, target, dt, tau) => cur + (target - cur) * (1 - Math.exp(-dt / Math.max(1e-4, tau)));

/** The light state at rest: what every reader starts from. */
export function restLight() {
  return {
    t: 0, k: 1, gain: 1,
    pulseAge: [9, 9, 9], pulseAmp: [0, 0, 0],      // per slot: seconds since it left the video, its height
    warm: 0, bright: 0, dark: 0,                     // the bass: warmth and its bright and dark recovery
    glint: 0, glintSeed: 0,                          // the hats
    sector: 0, sectorAz: 0,                          // the snare
    gather: 0, bloom: 0, heat: 0.4,                  // the build, the drop, the section
    barPhase: 0, breath: 0,                          // the bar, and the shafts' breath on it (0..1, 1 on the one)
    level: 0,
    pink: 0, swell: 0, glow: 0,                      // round 9 (lane HOUSE): the performance's pink and haptic cues
  };
}

/** The radius (m) a pulse has travelled at its age, and its light there (0..1) at a distance d from the video. Pure. */
export const pulseR = (age) => age * PULSE.speed;
export function pulseAt(L, d) {
  let s = 0;
  for (let i = 0; i < PULSE.slots; i++) {
    const a = L.pulseAge[i];
    if (a >= PULSE.life || L.pulseAmp[i] <= 0) continue;
    const x = (d - pulseR(a)) / PULSE.width;
    s += L.pulseAmp[i] * Math.exp(-x * x) * (1 - a / PULSE.life);
  }
  return s * L.k * L.gain;
}

/**
 * createLightPlay() -> { L, kick(strength), snare(strength), hat(strength), drop(strength), step(dt, energy, opts) }.
 * The events call kick/snare/hat/drop as the sync lane emits them ('onset', 'drop'); step runs once a frame with
 * cut.energy and { motion (0.5 .. 1), choice ('soft' | 'rich'), playing, sectionKind }.
 */
export function createLightPlay() {
  const L = restLight();
  let next = 0, lastKick = -9, sectorN = 0, bassFast = 0, bassSlow = 0, sectorWant = 0;
  const roomWant = { pink: 0, swell: 0, glow: 0 };
  const api = {
    L,
    kick(strength = 1) {
      const s = clamp(strength, 0, 1.5);
      // a second kick inside the refractory time tops the first one up instead of starting a new band
      if (L.t - lastKick < PULSE.refractory) { const j = (next + PULSE.slots - 1) % PULSE.slots; L.pulseAmp[j] = Math.max(L.pulseAmp[j], s); return; }
      lastKick = L.t;
      L.pulseAge[next] = 0; L.pulseAmp[next] = s;
      next = (next + 1) % PULSE.slots;
    },
    snare(strength = 1) {
      sectorN++;
      // one side, then the other, walking round the room so no two snares light the same place
      L.sectorAz = ((sectorN % 2 ? 1 : -1) * (0.9 + 0.35 * Math.sin(sectorN * SECTOR.step)));
      sectorWant = clamp(strength, 0, 1);
    },
    hat(strength = 1) { L.glintSeed = (L.glintSeed + 1) % 997; L.glint = Math.max(L.glint, clamp(strength, 0, 1)); },
    /** Round 9 (lane HOUSE): what the room's cues want this frame, each 0..1 (slewed in step, never jumped to). */
    room({ pink = 0, swell = 0, glow = 0 } = {}) { roomWant.pink = clamp(pink, 0, 1); roomWant.swell = clamp(swell, 0, 1); roomWant.glow = clamp(glow, 0, 1); },
    drop(strength = 1) {
      L.pulseAge[next] = 0; L.pulseAmp[next] = PULSE.dropAmp * clamp(strength, 0, 1);
      next = (next + 1) % PULSE.slots;
      lastKick = L.t;
    },
    step(dt, E, { motion = 1, choice = LIGHTS_DEFAULT, playing = true, sectionKind = null } = {}) {
      const s = clamp(dt || 0, 0, 0.1);
      L.t += s;
      L.k = clamp(motion, 0, 1);
      L.gain = LIGHTS[choice] || LIGHTS[LIGHTS_DEFAULT];
      for (let i = 0; i < PULSE.slots; i++) L.pulseAge[i] = Math.min(9, L.pulseAge[i] + s);
      const on = playing ? 1 : 0;
      const e = E || {};
      // the bass: the fast reading brightens and warms; what the slow reading still holds after it is the dark
      bassFast = ease(bassFast, on * (e.bass || 0), s, 0.08);
      bassSlow = ease(bassSlow, on * (e.bass || 0), s, 0.9);
      L.bright = slew(L.bright, clamp(Math.pow(bassFast, 1.4), 0, 1), s, FULL_RISE_S, 0.5);
      L.dark = slew(L.dark, clamp((bassSlow - bassFast) * 2.2, 0, 1), s, FULL_RISE_S * 2, 0.6);
      L.warm = slew(L.warm, clamp(0.6 * bassSlow + 0.4 * bassFast, 0, 1) * on, s, FULL_RISE_S * 2, 1.2);
      // the hats: the glint falls on its own short clock; the live energy keeps a little alive between hits
      L.glint = Math.max(L.glint * Math.exp(-s / GLINT.fall), on * 0.35 * (e.hat || 0));
      // the snare's sector: a quick soft rise, a slower fall
      if (sectorWant > 0) { L.sector = slew(L.sector, sectorWant, s, SECTOR.rise); if (L.sector >= sectorWant - 1e-3) sectorWant = 0; }
      else L.sector = Math.max(0, L.sector - s / SECTOR.fall);
      // the build gathers, the drop blooms (whole field: slew-limited)
      L.gather = slew(L.gather, on * clamp(e.build || 0, 0, 1), s, FULL_RISE_S * 2, 0.6);
      L.bloom = slew(L.bloom, on * clamp(e.drop || 0, 0, 1), s, FULL_RISE_S, 2.5);
      // the colours follow the section: its kind when known, else its energy
      const want = sectionKind && HEAT[sectionKind] != null ? HEAT[sectionKind] : clamp(e.section == null ? 0.4 : e.section, 0, 1);
      L.heat = slew(L.heat, on ? clamp(want + 0.15 * L.bloom, 0, 1) : 0.4, s, 2.5, 2.5);
      // the bar: the shafts swell toward each bar's one and ease out through the bar
      L.barPhase = clamp(e.barPhase || 0, 0, 1);
      L.breath = 0.5 + 0.5 * Math.cos(2 * Math.PI * L.barPhase);
      L.level = ease(L.level, on * (e.level || 0), s, 0.4);
      // round 9 (lane HOUSE): the room's cues, slew-limited like every whole-field change (no strobe)
      L.pink = slew(L.pink, on * roomWant.pink, s, FULL_RISE_S, 0.5);
      L.swell = slew(L.swell, on * roomWant.swell, s, FULL_RISE_S * 2, 0.6);
      L.glow = slew(L.glow, on * roomWant.glow, s, FULL_RISE_S, FULL_RISE_S);
      return L;
    },
  };
  return api;
}

/** Round 9 (lane HOUSE): the haptic glow's light at full, the steam's thickening at a full swell, the pink lean. */
export const ROOM_GLOW = 0.7;
export const ROOM_SWELL_ALPHA = 0.4;
/** The pink the steam leans to (linear), the wheel's pink pair's hot end. */
export const ROOM_PINK = Object.freeze([1.0, 0.026, 0.33]);

/**
 * The light on the steam at a place, as the shader adds it: d metres from the video, toward its share near (0..1,
 * 1 at the video) and az the place's azimuth. Mirrors steam.js so the tests read the same curve. Pure.
 */
export function lightAt(L, d, near, az) {
  const k = L.k * L.gain;
  const base = 1 + k * (0.45 * L.bright - 0.3 * L.dark);
  const gather = 1 + k * L.gather * (0.9 * near - 0.5 * (1 - near));
  const sx = (az - L.sectorAz) / SECTOR.width;
  const swell = 1 + 0.3 * k * (L.swell || 0);   // round 9 (lane HOUSE)
  return (base * gather + pulseAt(L, d) * 0.9 + k * (0.85 * L.bloom + 0.5 * L.sector * Math.exp(-sx * sx) + ROOM_GLOW * (L.glow || 0))) * swell;
}
