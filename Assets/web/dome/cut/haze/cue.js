/* ============================================================================
 * dome/cut/haze/cue.js - the room's own cues of the Deeper performance (lane
 * HOUSE, round 9). Pure: no three.js, no DOM; node tests read it bare.
 *
 * In 'deeper' the contract's clock steps the show list and emits 'cue' and
 * 'cueend' (core/contract.js ROUND 9). The room performs four of them, each a
 * swell that eases in, holds for the authored span and eases out on 'cueend'
 * (a seek ends what runs, so it eases out then too), never a cut:
 *   shake   show/   the ROOM is pushed, sized by k, and one large seam strike
 *                   fires; a run of shakes inside CUE.shake.mergeBeats is one
 *                   push (show/shake.js); the view never moves
 *   pink    sync/   a band of CUE.pink.washS or longer: the room takes the pink
 *                   tone pair for the band (sync/tone.js hold) and the steam
 *                   swells; a shorter one is a soft pulse of pink room light
 *           haze/   the steam's swell and pink, the light shell's pink glow
 *   drain   sync/   the video's own picture softens with the ramp, under
 *   melt            THEATER.bandCap * k so it still ghosts through; melt adds
 *                   a slow flowing warp (sync/heart.js)
 *   haptic  haze/   the light in the steam swells along the toy pattern's own
 *                   simple envelope (hapticWave); no controller rumble
 *
 * Every level here is 0..1 and the lanes that draw it slew it again under the
 * room's comfort rule (haze/light.js FULL_RISE_S: the whole field never moves
 * the full range faster than 0.3 s), so no pattern can strobe.
 *
 *   createCueBank({ take(e) -> name | null }) -> { cue(e), end(e), step(dt), level(name), clear(), endAll(), count }
 *     take    which cues this lane keeps, and under what name (null: not ours)
 *     level   the strongest of that name now: k times its envelope (times the pattern for a haptic)
 * ==========================================================================*/

export const CUE = Object.freeze({
  // a band's ease: in over its authored ramp, never quicker than inS (the dome's washes ease in over 800 ms or more);
  // out over outS after its 'cueend'
  band: Object.freeze({ inS: 0.8, outS: 0.9 }),
  pink: Object.freeze({
    washS: 1.5,          // a band this long or longer takes the room's tone; a shorter one is a pulse of pink light
    pulseInS: 0.3, pulseOutS: 0.7,
    swell: 0.6,          // the steam's swell under a long band (a share of its own thickness and light)
    tintLong: 0.35,      // how far the steam leans to pink under a long band (the room's tone is already pink then)
    tintPulse: 0.7,      // and under a short pulse, the room's tone unchanged
  }),
  haptic: Object.freeze({ inS: 0.25, outS: 0.5 }),
  shake: Object.freeze({ mergeBeats: 2 }),
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v === v ? v : 0);
const smooth = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };
const TAU = Math.PI * 2;

/**
 * A band's envelope at `age` seconds since it began: up over inS (smooth), held, then down over outS once `rel`
 * (seconds since its 'cueend', or null while it runs) starts. Pure.
 */
export function bandEnv(age, rel, inS, outS) {
  const up = inS > 0 ? smooth(age / inS) : 1;
  if (rel == null) return up;
  return up * (1 - smooth(rel / Math.max(1e-3, outS)));
}

/** The toy patterns a track names (Pulse, Tease, Climax, Steady, Throb, Wave), and custom for anything else. */
export const PATTERNS = Object.freeze(['pulse', 'tease', 'climax', 'steady', 'throb', 'wave', 'custom']);
export const patternOf = (name) => { const s = String(name || '').trim().toLowerCase(); return PATTERNS.includes(s) ? s : 'custom'; };

/**
 * A toy pattern as a light envelope, 0..1, at `age` seconds into a span of `span` seconds. Each is a different simple
 * shape, slow enough that the light's slew keeps it soft (the quickest, pulse, beats at 1.25 a second). Pure.
 */
export function hapticWave(pattern, age, span = 1) {
  const a = Math.max(0, Number(age) || 0);
  switch (patternOf(pattern)) {
    case 'pulse': { const u = (a / 0.8) % 1; return Math.pow(Math.sin(Math.PI * u), 2); }                      // even beats
    case 'tease': return 0.2 + 0.6 * Math.pow(Math.sin(Math.PI * a / 3), 2);                                      // slow come and go
    case 'climax': { const r = span > 0 ? clamp01(a / span) : 1; return clamp01(0.15 + 0.85 * Math.pow(r, 1.6) * (0.85 + 0.15 * Math.sin(TAU * a * 1.2))); }   // climbs to the end
    case 'steady': return 0.8;                                                                                     // held
    case 'throb': { const u = (a / 1.1) % 1; const b = (c, w) => Math.exp(-((u - c) / w) * ((u - c) / w)); return clamp01(b(0.12, 0.09) + 0.65 * b(0.38, 0.09)); }   // a heartbeat
    case 'wave': return 0.5 + 0.5 * Math.sin(TAU * a / 2 - Math.PI / 2);                                           // a slow sea
    default: return 0.45 + 0.35 * Math.sin(TAU * a / 1.6);                                                          // custom: a soft sway
  }
}

/** The ease a cue name takes in and out. */
function easeOf(name, e) {
  if (name === 'haptic') return { inS: CUE.haptic.inS, outS: CUE.haptic.outS };
  if (name === 'pinkPulse') return { inS: CUE.pink.pulseInS, outS: CUE.pink.pulseOutS };
  return { inS: Math.max(CUE.band.inS, e.ramp || 0), outS: CUE.band.outS };
}

/** Whether a pink cue is a wash (the room's tone) or a pulse of light. Pure. */
/** (The contract's 'cue' payload carries its start as t; a show entry as at.) */
export const pinkIsWash = (e) => !!e && Number(e.end) - Number(e.t != null ? e.t : e.at) >= CUE.pink.washS;

export function createCueBank({ take } = {}) {
  const live = [];
  const pick = typeof take === 'function' ? take : (e) => e.cue;
  const bank = {
    get count() { return live.length; },
    get live() { return live; },
    /** A 'cue' event: kept when this lane performs it. */
    cue(e) {
      if (!e) return null;
      const name = pick(e);
      if (!name) return null;
      const span = Math.max(0, (Number(e.end) || 0) - (Number(e.t != null ? e.t : e.at) || 0));
      const k = clamp01(Number.isFinite(Number(e.k)) ? Number(e.k) : 1);
      const x = { id: String(e.id), name, k, span, pattern: e.pattern || null, age: 0, rel: null, ...easeOf(name, e) };
      live.push(x);
      return x;
    },
    /** A 'cueend' event: the cue eases out. */
    end(e) { if (!e) return; for (const x of live) if (x.id === String(e.id) && x.rel == null) x.rel = 0; },
    endAll() { for (const x of live) if (x.rel == null) x.rel = 0; },
    clear() { live.length = 0; },
    step(dt) {
      const d = Math.max(0, Math.min(0.1, Number(dt) || 0));
      for (let i = live.length - 1; i >= 0; i--) {
        const x = live[i];
        x.age += d;
        if (x.rel != null) { x.rel += d; if (x.rel >= x.outS) live.splice(i, 1); }
      }
    },
    /** The strongest cue of a name now, 0..1. */
    level(name) {
      let m = 0;
      for (const x of live) {
        if (x.name !== name) continue;
        let v = x.k * bandEnv(x.age, x.rel, x.inS, x.outS);
        if (name === 'haptic') v *= hapticWave(x.pattern, x.age, x.span);
        if (v > m) m = v;
      }
      return m;
    },
  };
  return bank;
}
