// Lane LIFE: makes the avatar look alive. Blink, gaze, breathing and idle body, emotions, emotes, speech.
//
// Contract (BRIEF.md):
//   createLife({ THREE, scene, model, manifest, mixer, getMorph, setMorph, bones })
//     -> { update(dt), setEmotion(name), playEmote(name, audioUrl?), say(clipUrl, visemeTrackUrl), stopSpeaking(), list() }
// Extras (additive, optional): camera, options in the argument; lookAt(), setCamera(), setLayer(), layers, preload(),
// time, state(), act(name, {sound}), stopAct(), giggle({sound, soft, big, hand}), laugh({sound}), sounds(), tracksReady.
// Call update(dt) every frame AFTER mixer.update(dt).
//
// How it layers on top of everything else:
// - Morphs: LIFE only writes ARKit shapes and visemes. Each frame it reads the current value; if somebody else
//   (a clip, a slider) changed it since LIFE last wrote, that becomes the new base. LIFE writes base + its offset.
// - Bones: LIFE adds small rotations after the mixer ran. At the start of the next update it takes them off again,
//   unless the mixer already wrote a fresh value for that bone (then the fresh value is the base). Nothing drifts.
// - Rotations are given in the MODEL frame (+X her left, +Y up, +Z forward), so they do not depend on bone rolls.

import { createDirector } from './director.js';

const DEG = Math.PI / 180;
const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
const clamp01 = (v) => clamp(v, 0, 1);
const smooth = (x) => { x = clamp01(x); return x * x * (3 - 2 * x); };
const lerp = (a, b, t) => a + (b - a) * t;
const expApproach = (cur, target, dt, tau) => cur + (target - cur) * (1 - Math.exp(-dt / Math.max(1e-4, tau)));

function mulberry32(seed) {
  let a = seed >>> 0;
  return function () {
    a |= 0; a = (a + 0x6d2b79f5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

// Smooth 1D value noise in [-1, 1], one table per seed.
function makeNoise(rand) {
  const N = 256, tab = new Float32Array(N);
  for (let i = 0; i < N; i++) tab[i] = rand() * 2 - 1;
  return function noise(x, ch = 0) {
    x += ch * 37.17;
    const i = Math.floor(x), f = x - i;
    const a = tab[((i % N) + N) % N], b = tab[(((i + 1) % N) + N) % N];
    const s = f * f * (3 - 2 * f);
    return a + (b - a) * s;
  };
}
// Two octaves, slow.
const fbm = (noise, x, ch) => 0.7 * noise(x, ch) + 0.3 * noise(x * 2.3 + 11.1, ch + 5);

// ---------------------------------------------------------------- emotions
// Face presets on the ARKit shapes, plus a head bias (degrees: pitch + = chin down, yaw + = her left, roll + = top
// of head to her right), a gaze bias (degrees, pitch + = up), a lid (0..1 extra eyeBlink) and a blink-rate factor.
export const EMOTIONS = {
  neutral: { face: {}, head: [0, 0, 0] },
  softSmile: {
    label: 'Soft smile',
    face: { mouthSmileLeft: 0.32, mouthSmileRight: 0.3, cheekSquintLeft: 0.12, cheekSquintRight: 0.12, eyeSquintLeft: 0.08, eyeSquintRight: 0.08, mouthDimpleLeft: 0.1, mouthDimpleRight: 0.1 },
    head: [0, 0, -1.5],
  },
  happy: {
    label: 'Happy',
    face: { mouthSmileLeft: 0.75, mouthSmileRight: 0.73, cheekSquintLeft: 0.45, cheekSquintRight: 0.45, eyeSquintLeft: 0.28, eyeSquintRight: 0.28, jawOpen: 0.11, mouthUpperUpLeft: 0.32, mouthUpperUpRight: 0.32, mouthLowerDownLeft: 0.12, mouthLowerDownRight: 0.12, browInnerUp: 0.12, browOuterUpLeft: 0.1, browOuterUpRight: 0.1 },
    head: [-2, 0, -3], blink: 1.1,
  },
  flirty: {
    label: 'Flirty',
    face: { mouthSmileLeft: 0.5, mouthSmileRight: 0.14, mouthDimpleLeft: 0.25, cheekSquintLeft: 0.25, eyeSquintLeft: 0.22, eyeSquintRight: 0.15, browOuterUpLeft: 0.25, browDownRight: 0.12, mouthPressRight: 0.1 },
    lid: 0.32, head: [2.5, 2, -5], gaze: [0, -2], blink: 0.75,
  },
  pout: {
    label: 'Pout',
    face: { mouthPucker: 0.62, mouthFunnel: 0.1, mouthShrugLower: 0.55, mouthShrugUpper: 0.2, mouthFrownLeft: 0.42, mouthFrownRight: 0.42, mouthLowerDownLeft: 0.06, mouthLowerDownRight: 0.06, browInnerUp: 0.7, browDownLeft: 0.1, browDownRight: 0.1, cheekPuff: 0.08 },
    lid: 0.12, head: [5, -3, 4], gaze: [0, 4], blink: 1.0,
  },
  surprised: {
    label: 'Surprised',
    face: { browInnerUp: 1.0, browOuterUpLeft: 0.95, browOuterUpRight: 0.95, eyeWideLeft: 0.8, eyeWideRight: 0.8, jawOpen: 0.3, mouthFunnel: 0.22, mouthLowerDownLeft: 0.15, mouthLowerDownRight: 0.15, mouthStretchLeft: 0.05, mouthStretchRight: 0.05 },
    head: [-3, 0, 0], blink: 0.5,
  },
  shy: {
    label: 'Shy',
    face: { mouthSmileLeft: 0.22, mouthSmileRight: 0.28, mouthPressLeft: 0.2, mouthPressRight: 0.2, browInnerUp: 0.35, cheekSquintLeft: 0.1, cheekSquintRight: 0.1, mouthRollLower: 0.12 },
    lid: 0.1, head: [7, -4, 4], gaze: [-6, -9], blink: 1.3, glance: 2.5,
  },
  blissed: {
    label: 'Blissed',
    face: { mouthSmileLeft: 0.3, mouthSmileRight: 0.3, browInnerUp: 0.22, jawOpen: 0.05, mouthRollLower: 0.06, cheekSquintLeft: 0.08, cheekSquintRight: 0.08 },
    lid: 0.5, head: [2, 0, -6], gaze: [0, 2], blink: 0.55, breath: 0.8,
  },
  smug: {
    label: 'Smug',
    face: { mouthSmileLeft: 0.85, mouthSmileRight: 0.06, mouthDimpleLeft: 0.4, mouthPressRight: 0.45, mouthPressLeft: 0.15, mouthLeft: 0.2, mouthUpperUpLeft: 0.12, eyeSquintLeft: 0.42, eyeSquintRight: 0.35, browDownRight: 0.42, browOuterUpLeft: 0.5, cheekSquintLeft: 0.42, noseSneerLeft: 0.1 },
    lid: 0.3, head: [-8, 5, -4], gaze: [0, -4], blink: 0.8,
  },
};

// lane TRANCE: the extra face keys an act or a clip entry of acting.json may carry (see clipFace)
const TRANCE_KEYS = ['faceAdd', 'lid', 'blink', 'blinkSlow', 'drift', 'closedSpan', 'closedEase', 'blinks'];

// Mouth shapes that step back while she talks or giggles, so visemes and emotes read.
const MOUTH = new Set(['jawOpen', 'jawForward', 'jawLeft', 'jawRight', 'mouthClose', 'mouthFunnel', 'mouthPucker', 'mouthLeft', 'mouthRight',
  'mouthSmileLeft', 'mouthSmileRight', 'mouthFrownLeft', 'mouthFrownRight', 'mouthDimpleLeft', 'mouthDimpleRight', 'mouthStretchLeft',
  'mouthStretchRight', 'mouthRollLower', 'mouthRollUpper', 'mouthShrugLower', 'mouthShrugUpper', 'mouthPressLeft', 'mouthPressRight',
  'mouthLowerDownLeft', 'mouthLowerDownRight', 'mouthUpperUpLeft', 'mouthUpperUpRight']);
const SMILE = new Set(['mouthSmileLeft', 'mouthSmileRight', 'mouthDimpleLeft', 'mouthDimpleRight', 'cheekSquintLeft', 'cheekSquintRight']);

export const VISEMES = ['vW', 'vUW', 'vTH', 'vT', 'vSH', 'vS', 'vOW', 'vM', 'vL', 'vK', 'vIY', 'vIH', 'vF', 'vER', 'vEH', 'vEE', 'vAA'];
// Strength per viseme: closures must close, open vowels a little under full so the mouth does not gape.
// (The shapes on this head are moderate at 1.0, checked in lanes/LIFE-proof/probe-visemes-full.png.)
const VISEME_GAIN = { vM: 1.0, vF: 1.0, vW: 1.0, vUW: 1.0, vOW: 1.0, vAA: 1.0, vEH: 1.0, vEE: 0.95, vIY: 0.95, vIH: 0.95, vER: 0.95,
  vL: 0.9, vT: 0.85, vK: 0.85, vS: 0.9, vSH: 1.0, vTH: 0.9 };
// Open vowels also drop the jaw a little more than their shape does.
const VISEME_JAW = { vAA: 0.16, vOW: 0.1, vEH: 0.08, vER: 0.04, vIH: 0.04, vK: 0.04 };
const CLOSURE = new Set(['vM', 'vF']);
// Speech tuning, shared by every life on the page (the capture scripts try variants through it).
// visLead: shapes run this many seconds ahead of the sound (the eye forgives a mouth that leads, not one that lags);
// visGain: all viseme strengths; jawLoud: how much the clip's loudness opens the jaw; visTau: smoothing.
export const TUNE = { visLead: 0.04, visGain: 1.2, jawLoud: 0.2, visTau: 0.022, gapJaw: 0.3 };
const ROUND = new Set(['vW', 'vUW', 'vOW', 'vSH']);

// ---------------------------------------------------------------- emotes
// Each emote is f(t, d, k) where t is seconds since start, d its duration, k a context with helpers to add
// morphs (k.m), head rotation (k.head), spine (k.spine), shoulders (k.shoulders), chest breath (k.breath),
// eye offsets (k.eyes) and lid (k.lid). env() gives the in/out envelope.
const env = (t, d, a = 0.12, r = 0.3) => smooth(t / a) * smooth((d - t) / r);
const bump = (t, c, w) => { const x = (t - c) / w; return Math.abs(x) >= 1 ? 0 : 0.5 + 0.5 * Math.cos(Math.PI * x); };

export const EMOTES = {
  giggle: {
    label: 'Giggle', dur: 1.9, mouth: 0.75, noBlink: true, track: true, sfx: ['giggle1.mp3', 'giggle2.mp3', 'giggle3.mp3', 'giggle4.mp3', 'giggle7.mp3', 'giggle8.mp3', 'giggle_soft.mp3'],
    run(t, d, k) {
      const s = k.snd;
      if (!s && k.style) {
        // lane LAUGH: a style giggle with no measured sound (silent, or a sound not in giggles.json): the laughing face on
        // the clip alone, a steady half-open smile, never the 5.6 Hz bounce below
        const e = env(t, d, 0.2, 0.5);
        k.m('mouthSmileLeft', 0.7 * e); k.m('mouthSmileRight', 0.68 * e);
        k.m('cheekSquintLeft', 0.55 * e); k.m('cheekSquintRight', 0.55 * e);
        k.m('eyeSquintLeft', 0.3 * e); k.m('eyeSquintRight', 0.3 * e);
        k.m('jawOpen', 0.14 * e); k.m('mouthUpperUpLeft', 0.3 * e); k.m('mouthUpperUpRight', 0.3 * e);
        k.m('mouthLowerDownLeft', 0.12 * e); k.m('mouthLowerDownRight', 0.12 * e);
        k.m('browInnerUp', 0.2 * e);
        k.lid(0.06 * e);
        return;
      }
      if (s && k.style) {
        // giggle options (acting.json giggleStyles), for the owner to pick from: no per-"ha" shoulder or arm shake.
        // A and C: a recorded body clip carries her; LIFE adds only the laughing face, the mouth on the sound and a
        // small head and chest move on the low-passed loudness. B: no clip; face, narrowed eyes, mouth on the sound,
        // a small head tilt and one soft shoulder lift for the whole giggle, the body staying in her idle.
        const B = k.style === 'B';
        const e = smooth((t - s.onset + 0.14) / 0.14) * smooth((d - t) / s.release);
        const mo = s.at(t + 0.03) * s.size;
        const sm = s.soft(t) * s.size;
        k.m('mouthSmileLeft', 0.7 * e); k.m('mouthSmileRight', 0.68 * e);
        k.m('cheekSquintLeft', (B ? 0.75 : 0.55) * e); k.m('cheekSquintRight', (B ? 0.75 : 0.55) * e);
        k.m('eyeSquintLeft', (B ? 0.5 : 0.3) * e); k.m('eyeSquintRight', (B ? 0.5 : 0.3) * e);
        k.m('jawOpen', (0.08 + 0.3 * mo) * e);
        k.m('mouthUpperUpLeft', 0.3 * e); k.m('mouthUpperUpRight', 0.3 * e);
        k.m('mouthLowerDownLeft', (0.1 + 0.18 * mo) * e); k.m('mouthLowerDownRight', (0.1 + 0.18 * mo) * e);
        k.m('browInnerUp', 0.2 * e);
        k.lid((B ? 0.12 : 0.06) * e);
        if (B) {
          const lift = smooth((t - s.onset + 0.1) / 0.45) * smooth((d - t) / 0.6);
          k.head(3 * lift + 1.2 * sm, -2 * lift, 5 * lift);
          k.shoulders(2.2 * lift, 0.6 * lift);
          k.eyes(0, 1.5 * lift);
        } else {
          k.head(2.0 * sm, 0, 0);
          k.spine(1.2 * sm, 0, 0);
        }
        return;
      }
      if (s) {
        // a known sound (build/sfx/giggles.json): t is the sound's own clock. She starts as the sound starts, each "ha"
        // opens the mouth and lifts the shoulders while it sounds, a silence inside the sound lets her sink back with
        // the smile held, and she settles as the sound ends (d = sound end + release). size: a quiet clip moves softly.
        const e = smooth((t - s.onset + 0.14) / 0.14) * smooth((d - t) / s.release);
        const mo = s.at(t + 0.03) * s.size; // the mouth opens a moment before the sound it makes
        const bo = (0.65 * s.at(t + 0.01) + 0.35 * s.pulse(t)) * s.size;
        const dip = smooth((t - s.onset + 0.1) / 0.35) * smooth((d - t) / 0.6) * (0.45 + 0.55 * s.slow(t)) * (0.6 + 0.4 * s.size);
        k.m('mouthSmileLeft', 0.7 * e); k.m('mouthSmileRight', 0.68 * e);
        k.m('cheekSquintLeft', 0.55 * e); k.m('cheekSquintRight', 0.55 * e);
        k.m('eyeSquintLeft', 0.3 * e); k.m('eyeSquintRight', 0.3 * e);
        k.m('jawOpen', (0.1 + 0.34 * mo) * e);
        k.m('mouthUpperUpLeft', 0.3 * e); k.m('mouthUpperUpRight', 0.3 * e);
        k.m('mouthLowerDownLeft', (0.12 + 0.2 * mo) * e); k.m('mouthLowerDownRight', (0.12 + 0.2 * mo) * e);
        k.m('browInnerUp', 0.25 * e);
        k.lid(0.06 * e);
        k.head(7 * dip + 2.6 * bo, -3 * dip, 7 * dip);
        k.shoulders(3.8 * bo + 1.2 * dip, 2 * dip);
        k.spine(2.5 * dip + 1.0 * bo, 0, 1.2 * dip);
        k.breath(0.7 * bo);
        k.eyes(0, 2 * dip);
        return;
      }
      const e = env(t, d, 0.1, 0.45);
      // bounce: with a clip, the shoulders ride the clip's own "ha" pulses (a fast-attack follower of its loudness);
      // without one, a 5.6 Hz train that fades out
      const ph = Math.max(0, Math.sin(t * 5.6 * 2 * Math.PI)); // half-wave: shoulders go up on each "ha"
      const bounce = k.loud >= 0
        ? clamp01(k.loud * 1.5) * (0.75 + 0.25 * ph) * e
        : ph * (0.55 + 0.45 * Math.exp(-t * 1.2)) * smooth((d - 0.2 - t) / 0.5) * e;
      k.m('mouthSmileLeft', 0.7 * e); k.m('mouthSmileRight', 0.68 * e);
      k.m('cheekSquintLeft', 0.55 * e); k.m('cheekSquintRight', 0.55 * e);
      k.m('eyeSquintLeft', 0.3 * e); k.m('eyeSquintRight', 0.3 * e);
      k.m('jawOpen', (0.16 + 0.2 * bounce) * e);
      k.m('mouthUpperUpLeft', 0.3 * e); k.m('mouthUpperUpRight', 0.3 * e);
      k.m('mouthLowerDownLeft', (0.15 + 0.15 * bounce) * e); k.m('mouthLowerDownRight', (0.15 + 0.15 * bounce) * e);
      k.m('browInnerUp', 0.25 * e);
      k.lid(0.06 * e);
      // head: tilts and dips forward over the first half, comes back up; small bob with each "ha"
      const dip = smooth(t / 0.35) * smooth((d - t) / 0.6);
      k.head(7 * dip + 2.2 * bounce, -3 * dip, 7 * dip);
      k.shoulders(4 * bounce + 1.5 * dip * e, 2 * dip);
      k.spine(2.5 * dip + 0.8 * bounce, 0, 1.2 * dip);
      k.breath(0.6 * bounce);
      k.eyes(0, 2 * dip); // she keeps looking up at you while the head dips
    },
  },
  wink: {
    label: 'Wink', dur: 0.75, mouth: 0.4, noBlink: true,
    run(t, d, k) {
      const w = smooth(t / 0.09) * smooth((d - 0.1 - t) / 0.2);
      const e = env(t, d, 0.12, 0.3);
      k.m('eyeBlinkLeft', w); k.m('eyeSquintLeft', 0.35 * w); k.m('cheekSquintLeft', 0.4 * w);
      k.m('mouthSmileLeft', 0.45 * e); k.m('mouthSmileRight', 0.15 * e); k.m('mouthDimpleLeft', 0.2 * e);
      k.m('browDownLeft', 0.3 * w); k.m('browOuterUpRight', 0.15 * e);
      k.head(1.5 * e, 1.5 * e, -4 * e);
    },
  },
  nod: {
    label: 'Nod', dur: 1.0, mouth: 0.1,
    run(t, d, k) {
      const P = (x) => 7 * bump(x, 0.22, 0.2) - 1.5 * bump(x, 0.45, 0.14) + 4.5 * bump(x, 0.62, 0.18) + 1.5 * bump(x, 0.82, 0.15);
      const p = P(t), lag = P(t - 0.08); // the chest follows the head a beat late
      const e = env(t, d, 0.1, 0.25);
      k.head(p, 0, 0);
      k.spine(0.45 * lag, 0, 0);
      k.shoulders(0.35 * lag, 0.25 * lag);
      k.m('mouthSmileLeft', 0.15 * e); k.m('mouthSmileRight', 0.15 * e); k.m('browInnerUp', 0.12 * e);
    },
  },
  headTilt: {
    label: 'Head tilt', dur: 1.8, mouth: 0.2,
    run(t, d, k) {
      const e = env(t, d, 0.4, 0.5), lag = env(t - 0.12, d - 0.12, 0.45, 0.5);
      k.head(2 * e, 3 * e, -14 * e);
      k.spine(0.8 * lag, 1.5 * lag, -3 * lag);
      k.shoulders(0.6 * lag, 0, 2.2 * lag); // the shoulder on the tilt side comes up to meet the head
      k.m('mouthSmileLeft', 0.25 * e); k.m('mouthSmileRight', 0.2 * e); k.m('browInnerUp', 0.2 * e); k.m('browOuterUpLeft', 0.15 * e);
    },
  },
  blowKiss: {
    label: 'Blow a kiss', dur: 1.6, mouth: 0.85, noBlink: true,
    run(t, d, k) {
      const pucker = smooth((t - 0.1) / 0.2) * smooth((0.85 - t) / 0.12);
      const release = smooth((t - 0.8) / 0.12) * smooth((d - t) / 0.4);
      const e = env(t, d, 0.15, 0.4);
      k.m('mouthPucker', 0.85 * pucker); k.m('mouthFunnel', 0.2 * pucker);
      k.m('mouthSmileLeft', 0.45 * release); k.m('mouthSmileRight', 0.4 * release);
      k.m('cheekSquintLeft', 0.2 * release); k.m('cheekSquintRight', 0.2 * release);
      k.m('browInnerUp', 0.25 * pucker);
      k.lid(0.55 * pucker + 0.15 * release);
      const push = bump(t, 0.72, 0.16);
      k.head(-2 * pucker + 3 * push, 0, -4 * e);
      k.spine(1.5 * push, 0, 0);
    },
  },
  eyeRoll: {
    label: 'Eye roll', dur: 1.5, mouth: 0.6, noBlink: true,
    run(t, d, k) {
      const e = env(t, d, 0.15, 0.35);
      const up = smooth((t - 0.05) / 0.2) * smooth((1.05 - t) / 0.2);
      const sweep = lerp(-22, 22, smooth((t - 0.2) / 0.65));
      k.eyes(sweep * up, 24 * up);
      k.lid(0.25 * smooth((t - 0.9) / 0.2) * e);
      k.m('mouthPressLeft', 0.3 * e); k.m('mouthPressRight', 0.3 * e); k.m('mouthRight', 0.2 * e); k.m('mouthSmileRight', 0.12 * e);
      k.m('browOuterUpLeft', 0.3 * up); k.m('browOuterUpRight', 0.3 * up); k.m('browInnerUp', 0.15 * up);
      k.head(-3 * up, -3 * up, 3 * e);
      k.breath(0.5 * bump(t, 1.05, 0.3)); // the sigh after
    },
  },
  gasp: {
    label: 'Gasp', dur: 1.4, mouth: 0.8, noBlink: true,
    run(t, d, k) {
      const hit = smooth(t / 0.12);
      const e = hit * smooth((d - t) / 0.6);
      k.m('jawOpen', 0.32 * e); k.m('mouthFunnel', 0.3 * e); k.m('mouthStretchLeft', 0.06 * e); k.m('mouthStretchRight', 0.06 * e);
      k.m('eyeWideLeft', 0.7 * e); k.m('eyeWideRight', 0.7 * e);
      k.m('browInnerUp', 0.85 * e); k.m('browOuterUpLeft', 0.55 * e); k.m('browOuterUpRight', 0.55 * e);
      k.head(-4 * e, 0, 0);
      k.spine(-2.5 * e, 0, 0);
      k.shoulders(4 * e, -1 * e);
      k.breath(1.0 * e);
    },
  },
};

// ---------------------------------------------------------------- main
export function createLife({ THREE, scene, model, manifest = {}, mixer, getMorph, setMorph, bones, camera, options = {} }) {
  const opts = Object.assign({ seed: (Math.random() * 1e9) | 0, manualClock: false, defaultSfx: true, sfxBase: null, linesBase: null, audioVolume: 1, eyeLookInOutSwapped: true }, options);
  const rand = mulberry32(opts.seed);
  const noise = makeNoise(rand);
  const rr = (a, b) => a + (b - a) * rand();
  const sfxBase = opts.sfxBase || new URL('../../build/sfx/', import.meta.url).href;
  const linesBase = opts.linesBase || new URL('../../build/lines/', import.meta.url).href;
  const testLinesBase = new URL('./test-lines/', import.meta.url).href;

  // --- giggle tracks (build/sfx/giggles.json, measured once by capture/measure_giggles.py). A giggle or laugh with a
  // known sound plays from its track instead of a live analyser, so sound and motion share one clock on every machine
  // and a bake gets the same motion. options.giggles (the parsed file) replaces the fetch.
  let sfxTracks = null;
  const tracksReady = (async () => {
    try {
      if (options.giggles && typeof options.giggles === 'object') sfxTracks = options.giggles.clips || options.giggles;
      else {
        const r = await fetch(opts.gigglesUrl || sfxBase + 'giggles.json', { cache: 'no-store' });
        sfxTracks = r.ok ? ((await r.json()).clips || {}) : {};
      }
    } catch { sfxTracks = {}; }
    return sfxTracks;
  })();
  const sndName = (url) => String(url || '').split('#')[0].split('?')[0].split('/').pop();
  const sndCache = new Map();
  function sndTrack(url) {
    const f = sndName(url);
    if (!f || !sfxTracks || !sfxTracks[f]) return null;
    if (sndCache.has(f)) return sndCache.get(f);
    const j = sfxTracks[f], ev = j.env || [], rate = j.rate || 60;
    const sample = (arr, t) => { const x = t * rate, i = Math.floor(x), fr = x - i; if (i < 0 || i >= arr.length - 1) return 0; return arr[i] * (1 - fr) + arr[i + 1] * fr; };
    // slow loudness (0.6 s wide, peak 1): the head sinks back in a silence inside the sound
    const W = Math.round(0.3 * rate), slowA = new Float32Array(ev.length);
    let mx = 0;
    for (let i = 0; i < ev.length; i++) { let sm = 0, c = 0; for (let q = i - W; q <= i + W; q++) if (q >= 0 && q < ev.length) { sm += ev[q]; c++; } slowA[i] = sm / c; mx = Math.max(mx, slowA[i]); }
    if (mx > 0) for (let i = 0; i < ev.length; i++) slowA[i] /= mx;
    // soft loudness (0.25 s wide, peak 1): for the giggle options, a head and chest move that never buzzes
    const W2 = Math.round(0.12 * rate), softA = new Float32Array(ev.length);
    let mx2 = 0;
    for (let i = 0; i < ev.length; i++) { let sm = 0, c = 0; for (let q = i - W2; q <= i + W2; q++) if (q >= 0 && q < ev.length) { sm += ev[q]; c++; } softA[i] = sm / c; mx2 = Math.max(mx2, softA[i]); }
    if (mx2 > 0) for (let i = 0; i < ev.length; i++) softA[i] /= mx2;
    const pulses = j.pulses || [];
    const s = { file: f, onset: j.onset || 0, end: j.end || j.duration || 1, duration: j.duration || 1, size: j.size != null ? j.size : 1, maxGap: j.maxGap || 0, release: 0.35, pulses,
      at: (t) => sample(ev, t), slow: (t) => sample(slowA, t), soft: (t) => sample(softA, t),
      pulse: (t) => { let p = 0; for (const [pt, a] of pulses) p = Math.max(p, a * bump(t, pt - 0.02, 0.09)); return p; } };
    sndCache.set(f, s);
    return s;
  }

  const layers = { blink: true, gaze: true, breath: true, idle: true, fingers: true, emotion: true, emote: true, speech: true, body: true };

  // --- bones
  const boneMap = new Map();
  if (bones) {
    if (bones instanceof Map) for (const [k, v] of bones) boneMap.set(k, v);
    else for (const k of Object.keys(bones)) boneMap.set(k, bones[k]);
  } else {
    model.traverse((o) => { if (o.isBone) boneMap.set(o.name, o); });
  }
  const B = (n) => boneMap.get(n) || null;
  const sk = manifest.skeleton || {};
  const headBone = B(sk.head || 'head');
  const neckNames = ['neck_01', 'neck_02'].filter((n) => B(n));
  if (sk.neck && !neckNames.includes(sk.neck) && B(sk.neck)) neckNames.unshift(sk.neck);
  const spineNames = ['spine_01', 'spine_02', 'spine_03', 'spine_04', 'spine_05'].filter((n) => B(n));
  const eyeL = B(sk.eyeL || 'eye_l'), eyeR = B(sk.eyeR || 'eye_r');

  // --- body clips (lane RETARGET's build/anims); a separate random stream so the face timing stays as it was
  const director = createDirector({ THREE, model, manifest, mixer, boneNames: new Set(boneMap.keys()), rand: mulberry32((opts.seed ^ 0x5bd1e995) >>> 0), opts,
    animsBase: opts.animsBase || new URL('../../build/anims/', import.meta.url).href });

  // --- acting (lane ACT): which body clip plays for a mood, an emote or a named act, and what the face and eyes do
  // while a clip plays. One data file, viewer/life/acting.json; options.acting (an object) replaces it.
  let acting = null; // null until loaded; { emotions, emotes, acts, clips }
  const actingReady = (async () => {
    try {
      if (options.acting && typeof options.acting === 'object') acting = options.acting;
      else {
        const r = await fetch(opts.actingUrl || new URL('./acting.json', import.meta.url).href, { cache: 'no-store' });
        acting = r.ok ? await r.json() : null;
      }
    } catch { acting = null; }
    if (!acting) console.warn('[life] acting.json did not load: emotes fall back to the index aliases, acts are off');
    acting = acting || { failed: true };
    for (const k of ['emotions', 'emotes', 'acts', 'clips']) if (!acting[k] || typeof acting[k] !== 'object') acting[k] = {};
    return acting;
  })();
  // the first clip of a list that exists in the index and is not marked bad
  const pickClip = (x) => { for (const id of Array.isArray(x) ? x : x ? [x] : []) if (director.has(id) && !director.isBad(id)) return id; return null; };
  let bodyAct = null; // { id, face, gaze, span, headK } for the clip an act or emote started; acting.clips covers the rest
  const pending = []; // [{ at, fn }] on LIFE's clock
  let blinkSlowK = 1; // lane TRANCE: blinks run this many times slower while a trance act asks for it

  // --- morph availability
  const known = new Set();
  const mm = manifest.morphs || {};
  for (const k of Object.keys(mm)) if (Array.isArray(mm[k])) mm[k].forEach((n) => known.add(n));
  for (const k of Object.keys(manifest.morphNodes || {})) known.add(k);
  const hasMorph = (n) => known.size === 0 || known.has(n);

  // --- frame accumulators
  const morphAdd = new Map();
  const m = (name, v) => { if (!v || !hasMorph(name)) return; morphAdd.set(name, (morphAdd.get(name) || 0) + v); };
  const morphState = new Map(); // name -> { base, last }
  const rot = new Map(); // bone -> Vector3 rotation vector in model frame (radians)
  const rotLocal = new Map(); // bone -> Quaternion in parent frame (pre-multiplied), for rest-local deltas
  const addRot = (bone, x, y, z) => { if (!bone) return; let v = rot.get(bone); if (!v) rot.set(bone, (v = new THREE.Vector3())); v.x += x; v.y += y; v.z += z; };

  // head chain: pitch + = chin down, yaw + = her left, roll + = top to her right. Degrees.
  let headAcc = [0, 0, 0];
  const head = (p, y, r) => { headAcc[0] += p; headAcc[1] += y; headAcc[2] += r; };
  let spineAcc = [0, 0, 0];
  const spine = (p, y, r) => { spineAcc[0] += p * bodyK; spineAcc[1] += y * bodyK; spineAcc[2] += r * bodyK; };
  let shoulderAcc = [0, 0, 0]; // [up, forward, side] degrees; side + lifts her left shoulder and drops the right
  const shoulders = (up, fwd = 0, side = 0) => { shoulderAcc[0] += up * bodyK; shoulderAcc[1] += fwd * bodyK; shoulderAcc[2] += side * bodyK; };
  let bodyK = 1; // scales procedural body offsets while a clip carries the body
  let breathAcc = 0;
  const breathK = (v) => { breathAcc += v; };
  let eyeAcc = [0, 0];
  const eyes = (yaw, pitch) => { eyeAcc[0] += yaw; eyeAcc[1] += pitch; };
  let lidAcc = 0;
  const lid = (v) => { lidAcc += v; };

  const boneState = new Map(); // bone -> { pre, last }
  const tmpQ = new THREE.Quaternion(), tmpQ2 = new THREE.Quaternion(), tmpV = new THREE.Vector3(), tmpV2 = new THREE.Vector3();
  const modelQ = new THREE.Quaternion();

  function beginBones() {
    for (const [b, st] of boneState) {
      if (b.quaternion.equals(st.last)) b.quaternion.copy(st.pre);
      st.pre.copy(b.quaternion); st.last.copy(b.quaternion);
    }
  }
  // --- feet keep (acting.json acts.<name>.spans.<clip>.plant): a clip that travels while it hops is held in place.
  // The cheer's hops drifted her stance 13 to 25 cm backwards and the clip then dragged the right foot back in one
  // step; with this the pelvis slides so the midpoint of her feet stays where it was when the act began (sideways and
  // forward only, never up), weighted by the clip's weight so it fades with the clip. Taken off again next frame.
  const pelvisB = B(sk.pelvis || 'pelvis'), footLB = B('foot_l'), footRB = B('foot_r');
  let plant = null; // { id, mid0 } feet midpoint in model space when the act began
  let plantSt = null; // { pre, last } pelvis positions
  const pv1 = new THREE.Vector3(), pv2 = new THREE.Vector3(), pv3 = new THREE.Vector3();
  function feetMid(out) {
    footLB.getWorldPosition(pv1); footRB.getWorldPosition(pv2);
    return model.worldToLocal(out.copy(pv1).add(pv2).multiplyScalar(0.5));
  }
  function startPlant(id) {
    if (!pelvisB || !footLB || !footRB) return;
    model.updateMatrixWorld(true);
    plant = { id, mid0: feetMid(new THREE.Vector3()) };
  }
  function beginPlant() {
    if (plantSt && pelvisB.position.equals(plantSt.last)) pelvisB.position.copy(plantSt.pre);
    plantSt = null;
  }
  function applyPlant() {
    if (!plant) return;
    const w = director.overlayWeight(plant.id);
    if (w <= 0 && !director.overlays().some((o) => o.id === plant.id)) { plant = null; return; }
    model.updateMatrixWorld(true);
    const d = plant.mid0.clone().sub(feetMid(new THREE.Vector3()));
    d.y = 0;
    d.multiplyScalar(w);
    if (d.lengthSq() < 1e-8) return;
    // model-space offset -> the pelvis parent's space
    const p0 = pelvisB.getWorldPosition(new THREE.Vector3());
    const wOff = model.localToWorld(d.clone()).sub(model.localToWorld(pv3.set(0, 0, 0)));
    const par = pelvisB.parent;
    const target = par ? par.worldToLocal(p0.clone().add(wOff)) : p0.add(wOff);
    plantSt = { pre: pelvisB.position.clone(), last: null };
    pelvisB.position.copy(target);
    plantSt.last = pelvisB.position.clone();
  }
  function applyBones() {
    model.updateMatrixWorld(true);
    model.getWorldQuaternion(modelQ);
    const touched = new Set([...rot.keys(), ...rotLocal.keys()]);
    for (const b of touched) {
      let st = boneState.get(b);
      if (!st) { st = { pre: b.quaternion.clone(), last: b.quaternion.clone() }; boneState.set(b, st); }
      st.pre.copy(b.quaternion);
      const v = rot.get(b);
      if (v) {
        const ang = v.length();
        if (ang > 1e-7) {
          tmpV.copy(v).divideScalar(ang).applyQuaternion(modelQ);
          if (b.parent) { b.parent.getWorldQuaternion(tmpQ2); tmpV.applyQuaternion(tmpQ2.invert()); }
          tmpQ.setFromAxisAngle(tmpV.normalize(), ang);
          b.quaternion.premultiply(tmpQ);
        }
      }
      const ql = rotLocal.get(b);
      if (ql) b.quaternion.premultiply(ql);
      st.last.copy(b.quaternion);
    }
    rot.clear(); rotLocal.clear();
  }
  function flushMorphs() {
    const names = new Set([...morphState.keys(), ...morphAdd.keys()]);
    for (const n of names) {
      const cur = getMorph(n);
      if (cur === undefined || cur === null || Number.isNaN(cur)) continue;
      let st = morphState.get(n);
      if (!st) { st = { base: cur, last: cur }; morphState.set(n, st); }
      if (Math.abs(cur - st.last) > 1e-5) st.base = cur;
      const v = clamp01(st.base + (morphAdd.get(n) || 0));
      if (Math.abs(v - st.last) > 1e-6 || Math.abs(cur - v) > 1e-6) setMorph(n, v);
      st.last = v;
    }
    morphAdd.clear();
  }

  // --- rest-pose geometry (taken at creation, from whatever pose the model is in)
  model.updateMatrixWorld(true);
  model.getWorldQuaternion(modelQ);
  const modelQInv = modelQ.clone().invert();
  const toModelDir = (vWorld) => vWorld.clone().applyQuaternion(modelQInv);
  // head-local basis for gaze
  const headBasis = { fwd: new THREE.Vector3(0, 0, 1), up: new THREE.Vector3(0, 1, 0), left: new THREE.Vector3(1, 0, 0) };
  if (headBone) {
    headBone.getWorldQuaternion(tmpQ);
    const inv = tmpQ.clone().invert();
    headBasis.fwd = new THREE.Vector3(0, 0, 1).applyQuaternion(modelQ).applyQuaternion(inv);
    headBasis.up = new THREE.Vector3(0, 1, 0).applyQuaternion(modelQ).applyQuaternion(inv);
    headBasis.left = new THREE.Vector3(1, 0, 0).applyQuaternion(modelQ).applyQuaternion(inv);
  }
  // eye height offset from the head bone, in head-local units, for the gaze origin
  function eyeCenterWorld(out) {
    if (eyeL && eyeR) { eyeL.getWorldPosition(out); eyeR.getWorldPosition(tmpV2); return out.add(tmpV2).multiplyScalar(0.5); }
    if (headBone) { headBone.getWorldPosition(out); return out.add(tmpV2.set(0, 0.08, 0.06).applyQuaternion(modelQ)); }
    return model.getWorldPosition(out).add(tmpV2.set(0, 1.6, 0));
  }

  // fingers: curl axis per finger bone in its parent frame, from the rest pose
  const fingers = [];
  for (const side of ['l', 'r']) {
    const hand = B('hand_' + side);
    if (!hand) continue;
    const P = (n) => { const b = B(n); return b ? b.getWorldPosition(new THREE.Vector3()) : null; };
    const pH = P('hand_' + side), pM1 = P('middle_01_' + side), pM3 = P('middle_03_' + side), pI1 = P('index_01_' + side), pP1 = P('pinky_01_' + side);
    if (!pH || !pM1 || !pI1 || !pP1) continue;
    const along = pM1.clone().sub(pH).normalize();
    const across = pI1.clone().sub(pP1).normalize();
    const n = new THREE.Vector3().crossVectors(along, across).normalize();
    // palm side = the side the fingers already curl to; else the thumb side
    let s = pM3 ? pM3.clone().sub(pM1).dot(n) : 0;
    if (Math.abs(s) < 1e-4) { const pT = P('thumb_03_' + side) || P('thumb_02_' + side); if (pT) s = pT.clone().sub(pM1).dot(n); }
    if (s < 0) n.negate();
    const chains = ['index', 'middle', 'ring', 'pinky'];
    chains.forEach((f, fi) => {
      for (let j = 1; j <= 3; j++) {
        const b = B(`${f}_0${j}_${side}`), c = B(`${f}_0${j + 1}_${side}`);
        if (!b || !b.parent) continue;
        const pb = b.getWorldPosition(new THREE.Vector3());
        const pc = c ? c.getWorldPosition(new THREE.Vector3()) : null;
        const dir = pc ? pc.sub(pb).normalize() : along.clone();
        const axisW = new THREE.Vector3().crossVectors(dir, n).normalize();
        const pq = b.parent.getWorldQuaternion(new THREE.Quaternion()).invert();
        fingers.push({ bone: b, axis: axisW.applyQuaternion(pq).normalize(), finger: fi, joint: j, side });
      }
    });
  }

  // --- state
  let time = 0;
  let camRef = camera || null;
  let lookPoint = null; // THREE.Vector3 in world, overrides the camera
  // blink
  const blink = { next: rr(1.0, 3.0), phase: -1, tClose: 0.08, tHold: 0.03, tOpen: 0.15, double: false, v: 0 };
  // gaze
  const gaze = { sacc: [0, 0], saccNext: rr(0.5, 1.5), glance: null, glanceNext: rr(5, 10), eyeYaw: 0, eyePitch: 0, headYaw: 0, headPitch: 0, lastTarget: [0, 0] };
  // emotion
  const emoW = { neutral: 1 };
  let emotion = 'neutral';
  // breath
  let breathPhase = 0, breathRate = 1 / 4.3;
  // emotes
  let emote = null; // { name, def, t, dur, audio, env: Float32Array|null, envRate, clipAction }
  // speech
  let speech = null; // { track, audio, env, envRate, beats, t0, analyser, data, vis: {} }
  const visCur = {}; VISEMES.forEach((v) => (visCur[v] = 0));
  let nod = 0, nodVel = 0;
  let audioCtx = null;
  const cache = new Map(); // url -> Promise<{...}>
  const envDone = new Map(); // url -> decoded envelope, once ready
  const trackDone = new Map(); // url -> parsed viseme track, once ready

  // ------------------------------------------------------------ helpers: audio
  function ctx() {
    if (!audioCtx) { try { audioCtx = new (window.AudioContext || window.webkitAudioContext)(); } catch { audioCtx = null; } }
    return audioCtx;
  }
  async function decodeEnvelope(url) {
    const key = 'env:' + url;
    if (!cache.has(key)) {
      cache.set(key, (async () => {
        const buf = await (await fetch(url)).arrayBuffer();
        const OAC = window.OfflineAudioContext || window.webkitOfflineAudioContext;
        const oc = new OAC(1, 1, 44100);
        const ab = await oc.decodeAudioData(buf);
        const rate = 100; // envelope frames per second
        const hop = Math.round(ab.sampleRate / rate);
        const n = Math.ceil(ab.length / hop);
        const env = new Float32Array(n);
        const chs = []; for (let c = 0; c < ab.numberOfChannels; c++) chs.push(ab.getChannelData(c));
        for (let i = 0; i < n; i++) {
          let s = 0, cnt = 0;
          for (let j = i * hop; j < Math.min(ab.length, (i + 1) * hop + hop); j++) { let x = 0; for (const ch of chs) x += ch[j]; x /= chs.length; s += x * x; cnt++; }
          env[i] = Math.sqrt(s / Math.max(1, cnt));
        }
        const sorted = Array.from(env).sort((a, b) => a - b);
        const ref = sorted[Math.floor(sorted.length * 0.97)] || 1;
        for (let i = 0; i < n; i++) env[i] = clamp01(env[i] / ref);
        // stressed beats: local maxima of a smoothed envelope, well above the floor, at least 0.3 s apart
        const sm = new Float32Array(n);
        for (let i = 0; i < n; i++) { let s2 = 0, c2 = 0; for (let j = -6; j <= 6; j++) { const k = i + j; if (k >= 0 && k < n) { s2 += env[k]; c2++; } } sm[i] = s2 / c2; }
        const beats = [];
        for (let i = 2; i < n - 2; i++) {
          if (sm[i] > 0.45 && sm[i] >= sm[i - 1] && sm[i] >= sm[i + 1] && sm[i] > sm[i - 2]) {
            const t = i / rate;
            if (!beats.length || t - beats[beats.length - 1].t > 0.3) beats.push({ t, s: sm[i] });
            else if (sm[i] > beats[beats.length - 1].s) beats[beats.length - 1] = { t, s: sm[i] };
          }
        }
        const res = { env, rate, beats, duration: ab.duration };
        envDone.set(url, res);
        return res;
      })());
    }
    return cache.get(key);
  }
  const envAt = (e, t) => {
    if (!e) return 0;
    const x = t * e.rate, i = Math.floor(x), f = x - i;
    if (i < 0 || i >= e.env.length - 1) return 0;
    return e.env[i] * (1 - f) + e.env[i + 1] * f;
  };
  function makeAudio(url) {
    if (opts.manualClock) return null;
    const a = new Audio(url);
    // the room copy: audioVolume may be a function, read as each sound starts (the app's master volume can move)
    const v = typeof opts.audioVolume === 'function' ? opts.audioVolume() : opts.audioVolume;
    a.volume = Math.min(1, Math.max(0, Number(v) || 0));
    a.crossOrigin = 'anonymous';
    return a;
  }
  // The analyser routes the element through Web Audio. A suspended context (no click yet) would silence it, so the
  // analyser is only attached while the context runs; otherwise the decoded envelope drives the jaw instead.
  let wake = null;
  if (!opts.manualClock && typeof window !== 'undefined') {
    wake = () => { const c = ctx(); if (c && c.state === 'suspended') c.resume().catch(() => {}); };
    window.addEventListener('pointerdown', wake, { capture: true, passive: true });
    window.addEventListener('keydown', wake, { capture: true, passive: true });
  }
  function attachAnalyser(a) {
    const c = audioCtx;
    if (!c || !a || c.state !== 'running') return null;
    try {
      const src = c.createMediaElementSource(a);
      const an = c.createAnalyser(); an.fftSize = 512; an.smoothingTimeConstant = 0.3;
      src.connect(an); an.connect(c.destination);
      return { an, data: new Float32Array(an.fftSize) };
    } catch { return null; }
  }
  function analyserLevel(x) {
    if (!x) return -1;
    x.an.getFloatTimeDomainData(x.data);
    let s = 0; for (let i = 0; i < x.data.length; i++) s += x.data[i] * x.data[i];
    return Math.sqrt(s / x.data.length);
  }

  async function loadTrack(url) {
    const key = 'trk:' + url;
    if (!cache.has(key)) cache.set(key, fetch(url).then((r) => { if (!r.ok) throw new Error('viseme track ' + r.status + ' ' + url); return r.json(); }).then((j) => { trackDone.set(url, j); return j; }));
    return cache.get(key);
  }
  async function preload(clipUrl, trackUrl) {
    const [env, track] = await Promise.all([clipUrl ? decodeEnvelope(clipUrl).catch(() => null) : null, trackUrl ? loadTrack(trackUrl) : null]);
    return { env, track };
  }

  // ------------------------------------------------------------ layers
  function doBlink(dt, blinkRate, suppressed) {
    let v = 0;
    if (blink.phase < 0) {
      blink.next -= dt * blinkRate;
      if (blink.next <= 0 && !suppressed) {
        blink.phase = 0;
        blink.tClose = rr(0.065, 0.09); blink.tHold = rr(0.015, 0.045); blink.tOpen = rr(0.12, 0.19);
        if (blinkSlowK !== 1) { blink.tClose *= blinkSlowK; blink.tHold *= blinkSlowK; blink.tOpen *= blinkSlowK; } // lane TRANCE: heavy, slow blinks
        if (blink.double) { blink.double = false; blink.next = rr(2, 6); }
        else if (rand() < 0.14) { blink.double = true; blink.next = rr(0.18, 0.3); }
        else blink.next = rr(2.0, 6.0) * (rand() < 0.2 ? 0.5 : 1);
      }
    }
    if (blink.phase >= 0) {
      blink.phase += dt;
      const p = blink.phase, c = blink.tClose, h = blink.tHold, o = blink.tOpen;
      if (p < c) v = Math.pow(p / c, 1.6);
      else if (p < c + h) v = 1;
      else if (p < c + h + o) { const x = (p - c - h) / o; v = 1 - (1 - Math.pow(1 - x, 2.2)); v = clamp01(v); }
      else { v = 0; blink.phase = -1; }
    }
    blink.v = v;
    return v;
  }
  function triggerBlink(delay = 0) { if (blink.phase < 0) blink.next = Math.min(blink.next, delay); }

  function gazeTargetWorld(out) {
    if (lookPoint) return out.copy(lookPoint);
    if (camRef) return camRef.getWorldPosition(out);
    // default: a point in front of her face, about where a viewer stands
    eyeCenterWorld(out);
    return out.add(tmpV2.set(0, 0, 1.6).applyQuaternion(modelQ));
  }
  // yaw/pitch (degrees) of the target as seen from the head as the mixer left it this frame
  function targetAngles() {
    if (!headBone) return [0, 0];
    model.updateMatrixWorld(true);
    model.getWorldQuaternion(modelQ);
    const eye = eyeCenterWorld(new THREE.Vector3());
    const tgt = gazeTargetWorld(new THREE.Vector3());
    const d = tgt.sub(eye);
    if (d.lengthSq() < 1e-8) return [0, 0];
    headBone.getWorldQuaternion(tmpQ);
    d.applyQuaternion(tmpQ.invert());
    const f = d.dot(headBasis.fwd), l = d.dot(headBasis.left), u = d.dot(headBasis.up);
    const yaw = Math.atan2(l, Math.max(1e-4, f)) / DEG;
    const pitch = Math.atan2(u, Math.sqrt(f * f + l * l)) / DEG;
    return [clamp(yaw, -60, 60), clamp(pitch, -45, 45)];
  }

  function emotionMix(dt) {
    const tau = 0.28;
    for (const k of Object.keys(EMOTIONS)) {
      const target = k === emotion ? 1 : 0;
      const cur = emoW[k] || 0;
      const nv = expApproach(cur, target, dt, tau);
      if (nv < 1e-4 && target === 0) delete emoW[k]; else emoW[k] = nv;
    }
    const out = { face: {}, head: [0, 0, 0], gaze: [0, 0], lid: 0, blink: 0, breath: 0, glance: 0, wsum: 0 };
    for (const k of Object.keys(emoW)) {
      const w = emoW[k], e = EMOTIONS[k];
      out.wsum += w;
      for (const n of Object.keys(e.face)) out.face[n] = (out.face[n] || 0) + w * e.face[n];
      const h = e.head || [0, 0, 0]; out.head[0] += w * h[0]; out.head[1] += w * h[1]; out.head[2] += w * h[2];
      const g = e.gaze || [0, 0]; out.gaze[0] += w * g[0]; out.gaze[1] += w * g[1];
      out.lid += w * (e.lid || 0);
      out.blink += w * (e.blink || 1);
      out.breath += w * (e.breath || 1);
      out.glance += w * (e.glance || 1);
    }
    const ws = Math.max(1e-4, out.wsum);
    out.blink /= ws; out.breath /= ws; out.glance /= ws;
    return out;
  }

  // ---- arm clearance (lane ARMS, avwear-1215; the bake's copy in bake/life/ keeps this block word for word)
  // A piece wide at the hips (a flared skirt's hem, the Santa dress's fur) took her hanging hands and sleeve cuffs into
  // it. The page names the room the worn look needs (viewer/stage/clearance.js): how far from her centre line, across,
  // her wrists stay while her arms hang. After the clip and the rest of LIFE posed her, an arm whose wrist is closer turns
  // outward about her forward axis, at the shoulder and as far again at the elbow (the upper arm stays near her side and
  // the forearm leans out over the hem: a straight arm turned from the shoulder alone looked winged), by the smallest
  // angle that puts the wrist there (each arm on its own, every frame, so the idle's sway stays hers; the wrist is read in
  // the frame her pelvis turned and tilted to, as the skirt hangs from it). The room eases in and out as she dresses
  // (calm: at once), and each
  // arm's turn is weighed by the pose the clip gives: full while the arm hangs, nothing once the arm rises or the elbow
  // bends to put the hand on her (a wave, a cheer, the giggle's hand at her mouth, hands on cheeks or hips, a tickle),
  // so those gestures play as before. With no room asked for nothing is touched at all.
  const ARM_HANG = [24, 44];    // degrees of the upper arm from straight down: full turn below the first, none past the second
  const ARM_BEND = [38, 70];    // degrees the elbow bends: full turn below the first, none past the second
  const ARM_MAX = 24;           // degrees, the most an arm turns out
  const ARM_EASE = 0.16;        // seconds, the ease's time constant
  const ARM_ELBOW = 1;          // the elbow turns as far again on top (the forearm leans out over the hem, the upper arm stays close)
  const armClr = { on: false, want: 0, r: 0, k: 0, info: [] };   // asked radius, eased radius, eased on-weight
  const arms = ['l', 'r'].map((s) => ({ s, sign: s === 'l' ? 1 : -1, up: B('upperarm_' + s), lo: B('lowerarm_' + s), hand: B('hand_' + s) }))
    .filter((a) => a.up && a.lo && a.hand);
  const armPelvis = B(sk.pelvis || 'pelvis');
  const aP0 = new THREE.Vector3(), aP1 = new THREE.Vector3(), aP2 = new THREE.Vector3(), aP3 = new THREE.Vector3(), aQ = new THREE.Quaternion();
  // radius: metres from her centre line (through the pelvis) her wrists keep, 0 = none
  function setArmClearance(radius, { instant = false } = {}) {
    const r = Number(radius);
    const want = Number.isFinite(r) && r > 0 ? Math.min(r, 0.8) : 0;
    armClr.on = want > 0;
    if (want > 0) armClr.want = want;
    if (instant || (armClr.on && armClr.k <= 0)) armClr.r = armClr.want;
    if (instant) armClr.k = armClr.on ? 1 : 0;
    return want;
  }
  // her pelvis at rest, in the model frame: the skirt hangs from it, so the wrist's distance is read in the frame the
  // pelvis turned and tilted to since (the hem lifts on the hip she leans to)
  const armPelvisRest = new THREE.Quaternion();
  if (armPelvis) { armPelvis.getWorldQuaternion(armPelvisRest); armPelvisRest.premultiply(modelQ.clone().invert()); }
  const aV = new THREE.Vector3(), aE = new THREE.Vector3(), aS = new THREE.Vector3(), aC = new THREE.Vector3(), aD = new THREE.Quaternion(), aR = new THREE.Quaternion();
  // one arm: how far the clip turned it from hanging (its weight) and the outward turn its wrist needs, in degrees
  function armNeed(a, r) {
    model.getWorldQuaternion(aQ).invert();
    a.up.getWorldPosition(aP1); a.lo.getWorldPosition(aP2); a.hand.getWorldPosition(aP3);
    const fore = aP0.copy(aP3).sub(aP2).applyQuaternion(aQ).normalize();
    const upper = aP2.sub(aP1).applyQuaternion(aQ).normalize();
    const hang = Math.acos(clamp(-upper.y, -1, 1)) / DEG;
    const bend = Math.acos(clamp(upper.dot(fore), -1, 1)) / DEG;
    const g = (1 - smooth((hang - ARM_HANG[0]) / (ARM_HANG[1] - ARM_HANG[0]))) * (1 - smooth((bend - ARM_BEND[0]) / (ARM_BEND[1] - ARM_BEND[0])));
    if (g <= 0) return { hang, bend, g, need: 0 };
    // model frame: shoulder s, shoulder to wrist v, centre c; the pelvis's turn since rest undone (aD)
    model.worldToLocal(aS.copy(a.up.getWorldPosition(aP1)));
    model.worldToLocal(aE.copy(a.lo.getWorldPosition(aP2))).sub(aS);
    model.worldToLocal(aV.copy(a.hand.getWorldPosition(aP3))).sub(aS).sub(aE);
    if (armPelvis) { model.worldToLocal(aC.copy(armPelvis.getWorldPosition(aP2))); armPelvis.getWorldQuaternion(aD).premultiply(aQ).multiply(aR.copy(armPelvisRest).invert()).invert(); }
    else { aC.set(0, 0, 0); aD.identity(); }
    const rho = (th) => {
      const cs = Math.cos(a.sign * th), sn = Math.sin(a.sign * th);
      const t2 = a.sign * th * (1 + ARM_ELBOW), c2 = Math.cos(t2), s2 = Math.sin(t2);
      aP0.set(aE.x * cs - aE.y * sn + aV.x * c2 - aV.y * s2, aE.x * sn + aE.y * cs + aV.x * s2 + aV.y * c2, aE.z + aV.z).add(aS).sub(aC).applyQuaternion(aD);
      return Math.hypot(aP0.x, aP0.z);
    };
    if (rho(0) >= r) return { hang, bend, g, need: 0 };
    const top = ARM_MAX * DEG;
    if (rho(top) < r) return { hang, bend, g, need: ARM_MAX };
    let lo = 0, hi = top;
    for (let i = 0; i < 10; i++) { const mid = (lo + hi) / 2; if (rho(mid) < r) lo = mid; else hi = mid; }
    return { hang, bend, g, need: hi / DEG };
  }
  const armObjs = [];
  let armSaved = new Float64Array(0);
  function armClearance(dt) {
    const c = armClr;
    const goal = c.on ? 1 : 0;
    if (c.k !== goal) { c.k = expApproach(c.k, goal, dt, ARM_EASE); if (Math.abs(c.k - goal) < 0.002) c.k = goal; }
    if (c.on && c.r !== c.want) { c.r = expApproach(c.r, c.want, dt, ARM_EASE); if (Math.abs(c.r - c.want) < 1e-4) c.r = c.want; }
    c.info = [];
    if (c.k <= 0 || c.r <= 0 || !arms.length) return;
    // it reads this frame's pose from fresh world matrices, then puts the old ones back: the layers after it (her foot
    // plant reads the feet from the matrices as they were) must see exactly what they saw without the room
    armObjs.length = 0;
    model.traverse((o) => armObjs.push(o));
    if (armSaved.length < armObjs.length * 16) armSaved = new Float64Array(armObjs.length * 32);
    armObjs.forEach((o, i) => armSaved.set(o.matrixWorld.elements, i * 16));
    model.updateMatrixWorld(true);
    const need = arms.map((a) => armNeed(a, c.r));
    armObjs.forEach((o, i) => o.matrixWorld.fromArray(armSaved, i * 16));
    arms.forEach((a, i) => {
      const n = need[i];
      const deg = c.k * n.g * n.need;
      c.info.push({ side: a.s, hang: n.hang, bend: n.bend, gate: n.g, need: n.need, deg });
      if (deg > 0) { addRot(a.up, 0, 0, a.sign * deg * DEG); addRot(a.lo, 0, 0, a.sign * deg * ARM_ELBOW * DEG); }
    });
  }
  // ---- end of arm clearance

  // ------------------------------------------------------------ update
  function update(dtIn) {
    const dt = clamp(dtIn || 0, 0, 0.1);
    time += dt;
    beginBones();
    beginPlant();
    headAcc = [0, 0, 0]; spineAcc = [0, 0, 0]; shoulderAcc = [0, 0, 0]; breathAcc = 0; eyeAcc = [0, 0]; lidAcc = 0;
    // body clips: the director sets next frame's weights; while a clip carries the body, sway and finger life back off
    director.update(dt, !layers.body);
    const bodyW = director.bodyWeight();
    bodyK = 1;

    // pending act steps (an emote timed into an act's clip)
    for (let i = pending.length - 1; i >= 0; i--) if (time >= pending[i].at) { const f = pending[i].fn; pending.splice(i, 1); f(); }
    // emotion, then what a playing body clip asks of the face and eyes (acting.json)
    const emo = emotionMix(dt);
    const cf = clipFace();
    // weight of one-shot clips only (the looping idle under them does not count: it is her standing still)
    const ovW = director.overlays().reduce((a, o) => Math.max(a, o.w), 0);
    if (cf.w > 0 && layers.emotion) blendFace(emo, cf);
    if (cf.xw > 0 && layers.emotion) blendExtra(emo, cf);
    blinkSlowK = cf.x && cf.x.blinkSlow != null ? lerp(1, cf.x.blinkSlow, cf.xw) : 1;
    let mouthDuck = 1;
    // emote
    let emoteNoBlink = false;
    if (emote) {
      emote.t += dt;
      // a face that waits for its body clip (acting.json faceAt) starts its sound with it
      if (emote.t >= 0 && emote.audio && !emote.audioStarted) { emote.audioStarted = true; startAudio(emote); }
      if (emote.snd && emote.audio && emote.audioStarted && !emote.free && !opts.manualClock) {
        // a known sound: her clock is the sound's clock. Until it really plays she waits just before her first move
        // (at most half a second; a refused or broken sound lets her run on her own clock)
        if (emote.playing && !emote.audio.paused) emote.t = emote.audio.currentTime;
        else { emote.wait += dt; if (emote.wait > 0.5) emote.free = true; else emote.t = Math.min(emote.t, emote.snd.onset - 0.14); }
      } else if (!emote.snd && emote.audio && emote.audioStarted && !emote.audio.paused && !opts.manualClock) emote.t = Math.max(emote.t, emote.audio.currentTime);
      if (emote.t >= emote.dur) { endEmote(); }
      else if (emote.t < 0) { emoteNoBlink = !!emote.def.noBlink; }
      else if (layers.emote) {
        const cut = emote.bodyId ? director.overlayWeight(emote.bodyId) : 0;
        // the clip carries the head: LIFE's own head move steps back (half of it under any other clip, a fidget say)
        const hc = emote.bodyId ? 1 - (emote.headCut || 0) * cut : 1 - 0.5 * director.overlayWeight();
        const k = { m, head: (p, y, r) => head(p * hc, y * hc, r * hc), spine, shoulders, breath: breathK, eyes, lid, loud: -1 };
        bodyK = 1 - 0.7 * cut; // its own body clip does the shoulders and chest
        k.snd = emote.snd;
        k.style = emote.style || null;
        let raw = -1;
        if (emote.snd) raw = -1; // the track drives her, never the live level
        else if (emote.analyser && !opts.manualClock && !emote.audio.paused) { const lv = analyserLevel(emote.analyser); if (lv >= 0) raw = clamp01(lv * 6); }
        else if (emote.env) raw = envAt(emote.env, emote.t);
        if (raw >= 0) { emote.follow = expApproach(emote.follow || 0, raw, dt, raw > (emote.follow || 0) ? 0.025 : 0.09); k.loud = emote.follow; }
        emote.def.run(emote.t, emote.dur, k);
        bodyK = 1;
        const e = env(emote.t, emote.dur, 0.1, 0.35);
        mouthDuck = Math.min(mouthDuck, 1 - (emote.def.mouth || 0) * e);
        // no natural blink may start while an emote narrows or plays with the eyes; it waits and comes after
        emoteNoBlink = !!emote.def.noBlink;
      }
    }

    // speech
    let speaking = 0, loud = 0;
    if (speech && !speech.pending) {
      let st;
      if (speech.audio && !opts.manualClock) {
        st = speech.audio.currentTime;
        if (speech.audio.paused && !speech.started) st = time - speech.t0; // autoplay refused: run silently on the clock
        if (speech.audio.ended) st = speech.dur + 1;
      } else st = time - speech.t0;
      speech.st = st;
      if (st >= speech.dur + 0.15) { stopSpeaking(); }
      else if (layers.speech) {
        speaking = smooth(st / 0.08) * smooth((speech.dur + 0.15 - st) / 0.2);
        if (speech.analyser && !opts.manualClock && !speech.audio.paused) { const lv = analyserLevel(speech.analyser); loud = lv >= 0 ? clamp01(lv * 5) : envAt(speech.env, st); }
        else loud = envAt(speech.env, st);
        const vis = visemeWeights(speech.track.cues, st + TUNE.visLead);
        let closure = 0;
        for (const v of VISEMES) {
          const target = Math.min(1, (vis[v] || 0) * (VISEME_GAIN[v] || 0.7) * (CLOSURE.has(v) ? 1 : TUNE.visGain));
          visCur[v] = expApproach(visCur[v], target, dt, TUNE.visTau);
          if (CLOSURE.has(v)) closure = Math.max(closure, visCur[v]);
        }
        let jaw = 0, act = 0;
        for (const v of VISEMES) { m(v, visCur[v] * speaking); jaw += (VISEME_JAW[v] || 0) * visCur[v]; act = Math.max(act, visCur[v]); }
        const ld = envAt(speech.env, st + TUNE.visLead * 0.5);
        // sound with no cue under it (a whispered tail, a breath the track calls silence): the loudness parts the lips
        const gap = TUNE.gapJaw * ld * smooth((0.35 - act) / 0.35);
        m('jawOpen', (jaw * TUNE.visGain + TUNE.jawLoud * ld + gap) * (1 - closure) * speaking);
        if (gap > 0.01) { const g = 0.5 * gap * (1 - closure) * speaking; m('mouthLowerDownLeft', g); m('mouthLowerDownRight', g); }
        // stressed beats: a small nod impulse and a brow lift
        for (const b of speech.beats) {
          if (!b.done && st >= b.t - 0.06) { b.done = true; nodVel += (8 + 12 * b.s) * (rand() < 0.5 ? 1 : 0.7); }
        }
        m('browInnerUp', 0.12 * clamp01(nod / 2.5) * speaking);
        mouthDuck = Math.min(mouthDuck, 1 - 0.55 * speaking);
      }
    } else {
      for (const v of VISEMES) { if (visCur[v] > 1e-4) { visCur[v] = expApproach(visCur[v], 0, dt, 0.03); m(v, visCur[v]); } else visCur[v] = 0; }
    }
    // nod spring (critically damped-ish)
    nodVel += (-nod * 60 - nodVel * 12) * dt; nod += nodVel * dt;
    head(nod, 0, 0);

    // emotion face with micro-movement
    if (layers.emotion) {
      let i = 0;
      for (const n of Object.keys(emo.face)) {
        let v = emo.face[n];
        const micro = 1 + 0.09 * fbm(noise, time * 0.35, 40 + i++);
        v *= micro;
        if (MOUTH.has(n) || SMILE.has(n)) v *= SMILE.has(n) ? lerp(1, mouthDuck, 0.6) : mouthDuck;
        m(n, v);
      }
      const hb = 1 - 0.6 * bodyW;
      head(emo.head[0] * hb, emo.head[1] * hb, emo.head[2] * hb);
      // a held expression breathes: brows and smile drift a hair
      m('browInnerUp', 0.04 * Math.max(0, fbm(noise, time * 0.22, 61)) * emo.wsum);
    }

    // breathing and idle body
    breathRate = expApproach(breathRate, (1 / 4.3) * (layers.emotion ? emo.breath : 1) * (speaking > 0.5 ? 1.25 : 1), dt, 2);
    breathPhase += dt * breathRate * (1 + 0.08 * noise(time * 0.1, 3));
    // inhale ~40 %, exhale ~60 %, rounded
    const bp = breathPhase % 1;
    const breath = bp < 0.4 ? smooth(bp / 0.4) : 1 - smooth((bp - 0.4) / 0.6);
    const br = (layers.breath ? breath * (speaking > 0.5 ? 0.6 : 1) : 0) + breathAcc;
    if (layers.breath || breathAcc) {
      // chest opens up and back a little, collarbones lift, head counters so the face stays put
      const sp = -1.1 * br; // degrees, negative pitch = lean back
      spineNames.slice(2).forEach((n) => addRot(B(n), (sp / 3) * DEG, 0, 0));
      shoulders(1.4 * br, -0.4 * br);
      head(-sp * 0.9, 0, 0);
    }
    if (layers.idle) {
      bodyK = 1 - 0.8 * bodyW; // mocap brings its own weight shift
      const sway = fbm(noise, time * 0.09, 7), sway2 = fbm(noise, time * 0.07, 8);
      spine(0.5 * fbm(noise, time * 0.08, 9), 0.7 * sway2, 0.9 * sway);
      const hk = 1 - 0.5 * bodyW;
      head(0.9 * hk * fbm(noise, time * 0.21, 10) * (1 + speaking), 1.1 * hk * fbm(noise, time * 0.17, 11) * (1 + 0.6 * speaking), 0.8 * hk * fbm(noise, time * 0.15, 12) - 0.6 * bodyK * sway);
      shoulders(0.3 * fbm(noise, time * 0.13, 13), 0);
      bodyK = 1;
    }

    // spine stack
    if (spineAcc[0] || spineAcc[1] || spineAcc[2]) {
      const w = [0.12, 0.18, 0.22, 0.24, 0.24].slice(0, spineNames.length);
      const ws = w.reduce((a, b) => a + b, 0) || 1;
      spineNames.forEach((n, i) => addRot(B(n), (spineAcc[0] * w[i] / ws) * DEG, (spineAcc[1] * w[i] / ws) * DEG, (spineAcc[2] * w[i] / ws) * DEG));
      // the head keeps facing the viewer: give back most of the spine's yaw and roll
      head(-spineAcc[0] * 0.6, -spineAcc[1] * 0.7, -spineAcc[2] * 0.75);
    }
    // shoulders
    if (shoulderAcc[0] || shoulderAcc[1] || shoulderAcc[2]) {
      const up = shoulderAcc[0] * DEG, fwd = shoulderAcc[1] * DEG, side = shoulderAcc[2] * DEG;
      addRot(B('clavicle_l'), 0, -fwd, up + side);
      addRot(B('clavicle_r'), 0, fwd, -(up - side));
    }

    // gaze (decides eyes and some head)
    const ta = targetAngles();
    let eyeYawOut = 0, eyePitchOut = 0;
    if (layers.gaze) {
      // saccades and glances
      gaze.saccNext -= dt;
      if (gaze.saccNext <= 0) {
        gaze.sacc = [rr(-1.6, 1.6), rr(-1.0, 1.0)];
        gaze.saccNext = speaking > 0.5 ? rr(0.4, 1.4) : rr(0.6, 2.4);
      }
      gaze.glanceNext -= dt * (layers.emotion ? emo.glance : 1);
      if (!gaze.glance && gaze.glanceNext <= 0 && !emote && cf.gw < 0.2 && cf.dw < 0.2 && ovW < 0.5) {
        const side = rand() < 0.5 ? -1 : 1;
        gaze.glance = { yaw: side * rr(12, 26), pitch: rr(-12, 5), t: 0, hold: rr(0.6, 1.6) };
        if (rand() < 0.35) triggerBlink(0.05);
        gaze.glanceNext = rr(6, 14);
      }
      let gy = ta[0] + gaze.sacc[0] + (layers.emotion ? emo.gaze[0] : 0);
      let gp = ta[1] + gaze.sacc[1] + (layers.emotion ? emo.gaze[1] : 0);
      let follow = 0.28;
      // a body clip that turns the head far from you: the eyes go with the head instead of straining back
      // (eyes past about 25 degrees read as a stare), and acting.json can send them somewhere on purpose
      if (ovW > 0) {
        const far = smooth((Math.max(Math.abs(ta[0]), Math.abs(ta[1]) * 1.3) - 22) / 14) * ovW;
        const gw = Math.max(far, cf.gw);
        const tg = cf.gw > 0 ? cf.gaze : [0, 0];
        gy = lerp(gy, tg[0] + gaze.sacc[0] * 0.6, gw); gp = lerp(gp, tg[1] + gaze.sacc[1] * 0.6, gw);
        follow *= 1 - Math.max(gw, 0.6 * ovW); // and LIFE stops pulling the head back toward you
      }
      // lane TRANCE: unfocused eyes wander in a slow, slightly flattened circle (drift [degrees, seconds a turn])
      if (cf.dw > 0 && cf.drift) {
        const ph = (time / Math.max(0.5, cf.drift[1] || 4)) * 2 * Math.PI;
        const r = (cf.drift[0] || 0) * cf.dw * (1 - cf.closed);
        gy += r * Math.cos(ph); gp += 0.6 * r * Math.sin(ph);
      }
      if (gaze.glance && (cf.gw > 0.2 || cf.dw > 0.2)) gaze.glance = null;
      if (gaze.glance) {
        const gl = gaze.glance; gl.t += dt;
        if (gl.t < gl.hold) { gy = gl.yaw; gp = gl.pitch; follow = 0.45; }
        else { gaze.glance = null; if (rand() < 0.4) triggerBlink(0.03); }
      }
      // eyes jump, head follows slowly
      const jump = Math.abs(gy - gaze.eyeYaw) + Math.abs(gp - gaze.eyePitch) > 4;
      if (jump && Math.abs(gy - gaze.lastTarget[0]) > 8 && rand() < 0.02) triggerBlink(0);
      gaze.lastTarget = [gy, gp];
      gaze.eyeYaw = expApproach(gaze.eyeYaw, gy, dt, 0.035);
      gaze.eyePitch = expApproach(gaze.eyePitch, gp, dt, 0.035);
      gaze.headYaw = expApproach(gaze.headYaw, gy * follow, dt, 0.5);
      gaze.headPitch = expApproach(gaze.headPitch, gp * follow * 0.6, dt, 0.6);
      head(-gaze.headPitch, gaze.headYaw, 0);
      eyeYawOut = gaze.eyeYaw; eyePitchOut = gaze.eyePitch;
    }

    // head chain
    if (headAcc[0] || headAcc[1] || headAcc[2]) {
      const chain = [...neckNames.map(B), headBone].filter(Boolean);
      const w = chain.length === 3 ? [0.3, 0.25, 0.45] : chain.length === 2 ? [0.45, 0.55] : [1];
      chain.forEach((b, i) => addRot(b, headAcc[0] * w[i] * DEG, headAcc[1] * w[i] * DEG, headAcc[2] * w[i] * DEG));
    }
    // eyes relative to the head after LIFE turned it (the eyes stay on target while the head nods)
    let eyY = eyeYawOut - headAcc[1] + eyeAcc[0];
    let eyP = eyePitchOut + headAcc[0] + eyeAcc[1];
    if (!layers.gaze) { eyY = eyeAcc[0]; eyP = eyeAcc[1]; }
    eyY = clamp(eyY, -32, 32); eyP = clamp(eyP, -28, 28);
    if (sk.eyesAreBones && eyeL && eyeR) {
      for (const eb of [eyeL, eyeR]) {
        // rotate about the head's own axes
        const ax = headBasis.up.clone(); const ay = headBasis.left.clone();
        const q1 = new THREE.Quaternion().setFromAxisAngle(ax, eyY * DEG);
        const q2 = new THREE.Quaternion().setFromAxisAngle(ay, -eyP * DEG);
        rotLocal.set(eb, q1.multiply(q2));
      }
    }
    // the blink runs before the look shapes, because the look shapes also pull the lids: they ease off under a blink
    const bl = layers.blink ? doBlink(dt, (layers.emotion ? emo.blink : 1) * (speaking > 0.5 ? 1.2 : 1), emoteNoBlink) : 0;
    if (!(sk.eyesAreBones && eyeL && eyeR)) {
      const yr = 38, ur = 25, dr = 30, k = 1 - 0.75 * bl;
      // On this head the In/Out shapes are named the other way round (lanes/LIFE-proof/probe-look-single.png):
      // eyeLookInLeft turns her left eye outward. manifest.eyeLookInOutSwapped = false turns the swap off.
      const sw = manifest.eyeLookInOutSwapped !== undefined ? !!manifest.eyeLookInOutSwapped : opts.eyeLookInOutSwapped;
      const outL = sw ? 'eyeLookInLeft' : 'eyeLookOutLeft', inL = sw ? 'eyeLookOutLeft' : 'eyeLookInLeft';
      const outR = sw ? 'eyeLookInRight' : 'eyeLookOutRight', inR = sw ? 'eyeLookOutRight' : 'eyeLookInRight';
      if (eyY > 0) { m(outL, k * eyY / yr); m(inR, k * eyY / yr); }
      else { m(inL, -k * eyY / yr); m(outR, -k * eyY / yr); }
      if (eyP > 0) { m('eyeLookUpLeft', k * eyP / ur); m('eyeLookUpRight', k * eyP / ur); }
      else { m('eyeLookDownLeft', -k * eyP / dr); m('eyeLookDownRight', -k * eyP / dr); }
    }

    // lids: emotion lid + looking down + emote lid, then the blink closes the rest
    const down = clamp01(-eyP / 28), up = clamp01(eyP / 25);
    const lidBase = clamp01((layers.emotion ? emo.lid : 0) + 0.18 * down + lidAcc - 0.12 * up + 0.9 * cf.closed);
    if (up > 0) { m('eyeWideLeft', 0.12 * up); m('eyeWideRight', 0.12 * up); }
    const lidV = lidBase + (1 - lidBase) * bl;
    m('eyeBlinkLeft', lidV); m('eyeBlinkRight', lidV);
    if (bl > 0) { m('eyeSquintLeft', 0.12 * bl); m('eyeSquintRight', 0.12 * bl); m('browDownLeft', 0.05 * bl); m('browDownRight', 0.05 * bl); }

    // fingers: slow relaxed curl, each finger a little out of step
    if (layers.fingers && fingers.length) {
      for (const f of fingers) {
        const a = (1 - 0.85 * bodyW) * (1.6 + 0.9 * f.finger * 0.5) * (f.joint === 1 ? 1 : 0.8) * (0.6 + 0.4 * fbm(noise, time * 0.12 + f.finger * 0.31, f.side === 'l' ? 20 : 30));
        rotLocal.set(f.bone, new THREE.Quaternion().setFromAxisAngle(f.axis, a * DEG));
      }
    }

    armClearance(dt);
    applyBones();
    applyPlant();
    flushMorphs();
  }

  // ------------------------------------------------------------ acting: face and eyes during a body clip
  // spec: { face: emotion name | { morph: value }, gaze: 'you' | 'head' | 'down' | 'closed' | [yaw, pitch] (degrees from
  // where the head points), span: [from, to] clip seconds (default the whole clip), faceK: strength 0..1 }
  const GAZES = { head: [0, 0], down: [0, -20], closed: [0, -12], up: [0, 16] };
  function specFor(o) {
    if (bodyAct && bodyAct.id === o.id && bodyAct.run === o.run) return bodyAct;
    return (acting && acting.clips[o.id]) || null;
  }
  // Lane TRANCE adds (all optional, per act or per clip): faceAdd { morph: value } on top of the face, lid (0..1, the
  // resting lid instead of the face's), blink (blink-rate factor) and blinkSlow (a blink takes this many times longer),
  // drift [degrees, seconds a turn]: the eyes circle slowly by that much, closedSpan [from, to] clip seconds: the eyes
  // close over that span only (eased over closedEase seconds, default 0.35), blinks [clip seconds]: a blink at each.
  function clipFace() {
    const out = { w: 0, face: null, faceK: 1, gw: 0, gaze: [0, 0], closed: 0, x: null, xw: 0, dw: 0, drift: null, cw: 0 };
    if (!acting || !layers.body) return out;
    for (const o of director.overlays()) {
      const sp = specFor(o);
      if (!sp) continue;
      const w0 = o.w;
      let w = o.w;
      if (Array.isArray(sp.span)) w *= smooth((o.clipT - sp.span[0] + 0.3) / 0.3) * smooth((sp.span[1] + 0.3 - o.clipT) / 0.3);
      if (w0 > out.xw && (sp.faceAdd || sp.lid != null || sp.blink != null || sp.blinkSlow != null)) { out.xw = w0; out.x = sp; }
      if (Array.isArray(sp.drift) && w0 > out.dw) { out.dw = w0; out.drift = sp.drift; }
      if (Array.isArray(sp.closedSpan)) {
        const e = sp.closedEase || 0.35, cs = sp.closedSpan;
        const c = w0 * smooth((o.clipT - cs[0] + e) / e) * smooth((cs[1] + e - o.clipT) / e);
        if (c > out.cw) out.cw = c;
      }
      if (Array.isArray(sp.blinks) && o.live) {
        const last = blinkClock.get(o.run);
        if (last != null) for (const bt of sp.blinks) if ((last < bt && o.clipT >= bt) || (o.held && last > o.clipT && o.clipT >= bt)) triggerBlink(0);
        blinkClock.set(o.run, o.clipT);
      }
      if (w <= out.w && w <= out.gw) continue;
      if (sp.face && w > out.w) { out.w = w; out.face = sp.face; out.faceK = sp.faceK != null ? sp.faceK : 1; }
      if (sp.gaze && sp.gaze !== 'you' && w > out.gw) {
        out.gw = w;
        out.gaze = Array.isArray(sp.gaze) ? sp.gaze : GAZES[sp.gaze] || [0, 0];
        out.closed = sp.gaze === 'closed' ? w : 0;
      }
    }
    if (out.cw > out.closed) out.closed = out.cw;
    if (blinkClock.size > 8) { const live = new Set(director.overlays().map((o) => o.run)); for (const k of blinkClock.keys()) if (!live.has(k)) blinkClock.delete(k); }
    return out;
  }
  const blinkClock = new Map(); // overlay run -> clip time last frame (acting blinks)
  function blendFace(emo, cf) {
    const f = typeof cf.face === 'string' ? EMOTIONS[cf.face] : { face: cf.face };
    if (!f) return;
    const w = cf.w * cf.faceK;
    for (const n of Object.keys(emo.face)) emo.face[n] *= 1 - w;
    for (const [n, v] of Object.entries(f.face || {})) emo.face[n] = (emo.face[n] || 0) + w * v;
    emo.lid = emo.lid * (1 - w) + w * (f.lid || 0);
    emo.gaze = [emo.gaze[0] * (1 - w) + w * ((f.gaze && f.gaze[0]) || 0), emo.gaze[1] * (1 - w) + w * ((f.gaze && f.gaze[1]) || 0)];
    emo.head = emo.head.map((x) => x * (1 - w)); // the clip carries the head
  }
  // lane TRANCE: the extra face keys of the act or clip that plays (weight = the clip's weight)
  function blendExtra(emo, cf) {
    const x = cf.x, w = cf.xw;
    if (!x || w <= 0) return;
    if (x.faceAdd) for (const [n, v] of Object.entries(x.faceAdd)) emo.face[n] = (emo.face[n] || 0) + w * v;
    if (x.lid != null) emo.lid = emo.lid * (1 - w) + w * x.lid;
    if (x.blink != null) emo.blink = emo.blink * (1 - w) + w * x.blink;
  }

  // viseme weights at time t: trapezoids around each cue, 60 ms blends, rounding starts early
  function visemeWeights(cues, t) {
    const out = {};
    const H = 0.03;
    for (let i = 0; i < cues.length; i++) {
      const c = cues[i];
      if (c.v === 'sil' || !c.v) continue;
      const t0 = c.t, t1 = i + 1 < cues.length ? cues[i + 1].t : t0 + 0.2;
      if (t < t0 - 0.12 || t > t1 + 0.1) continue;
      const pre = ROUND.has(c.v) ? 0.07 : H;
      let w = smooth((t - (t0 - pre)) / (pre + H)) * smooth(((t1 + H) - t) / (2 * H));
      // short closures still close fully
      if (CLOSURE.has(c.v) && t1 - t0 < 0.08) w = smooth((t - (t0 - 0.04)) / 0.05) * smooth(((t1 + 0.04) - t) / 0.05);
      out[c.v] = Math.max(out[c.v] || 0, w);
    }
    return out;
  }

  // ------------------------------------------------------------ public API
  let moodIdles = false;
  function setEmotion(name, how = {}) {
    if (!EMOTIONS[name]) { console.warn('[life] unknown emotion', name); return false; }
    const changed = name !== emotion;
    emotion = name;
    const am = acting && acting.emotions[name];
    if (acting) {
      // the mood's fidget pool and idle loops (null = all of them)
      director.setFidgetPool(am && am.fidgets);
      const idles = am && Array.isArray(am.idles) ? am.idles.filter((id) => director.has(id) && !director.isBad(id)) : null;
      if (idles && idles.length) { director.setIdleSet(idles); moodIdles = true; }
      else if (moodIdles) { director.setIdleSet(null); moodIdles = false; }
      // an entry clip, once, when the mood changes and nothing else is acting
      if (changed && !how.quiet && am && am.entry && layers.body && !director.overlays().some((o) => o.live && !isFidget(o.id))) {
        const id = pickClip(am.entry);
        if (id) { bodyAct = null; director.playBody(id, { from: am.from, to: am.to, fade: am.fade != null ? am.fade : 0.45 }); }
      }
    }
    return true;
  }
  const isFidget = (id) => director.list().some((c) => c.id === id && c.fidget);

  // a named act (greeting, yes, laugh...): a body clip, the face and eyes it wants, maybe an emote timed into it.
  // how.sound: true plays the sound paired with the clip that plays (acting.json sounds.acts.<act>.<clip>), false plays
  // it silent; left out, it follows options.defaultSfx. An act with no pairing for its clip is always silent.
  function act(name, how = {}) {
    const a = acting && acting.acts[name];
    if (!a) { console.warn('[life] unknown act', name); return 0; }
    for (let i = pending.length - 1; i >= 0; i--) if (pending[i].act) pending.splice(i, 1);
    // lane TRANCE: a looping act (acts.<name>.loop, e.g. dazed) holds until stopAct(), another act or a Motion clip;
    // asking for it again while it holds ends it, so a panel or sheet button toggles it
    if (a.loop && layers.body) {
      const cur = director.overlays().find((o) => o.live && o.held && bodyAct && bodyAct.id === o.id && bodyAct.run === o.run && bodyAct.act === name);
      if (cur) { stopAct(); return 0; }
    }
    if (a.mood && EMOTIONS[a.mood]) setEmotion(a.mood, { quiet: true });
    const id = layers.body ? pickClip(a.clips || a.clip) : null;
    let dur = 0;
    if (id) {
      dur = director.playBody(id, spanFor(a, id));
      if (!dur) {
        // not loaded yet: play it as soon as it is (only if nothing else started meanwhile)
        const ask = time;
        director.load(id).then(() => { if (lastAsk === ask) startAct(a, id, name, how); }).catch(() => {});
        lastAsk = ask;
        return 0.01;
      }
      noteAct(a, id, name);
    } else if (a.fallback && EMOTES[a.fallback]) { playEmote(a.fallback, null); return EMOTES[a.fallback].dur; }
    actEmote(a, id, name, how);
    return dur;
  }
  let lastAsk = -1;
  function startAct(a, id, name, how) {
    const dur = director.playBody(id, spanFor(a, id));
    if (!dur) return;
    noteAct(a, id, name);
    actEmote(a, id, name, how);
  }
  function actEmote(a, id, name, how) {
    if (!a.emote || !EMOTES[a.emote]) return;
    const wantSound = how.sound === true || (how.sound === undefined && opts.defaultSfx);
    const pair = id && acting.sounds && acting.sounds.acts && acting.sounds.acts[name] ? acting.sounds.acts[name][id] : null;
    const f = wantSound && pair ? pickFrom(pair.sounds || []) : null;
    const at = f && pair.at != null ? pair.at : a.emoteAt;
    const go = () => playEmote(a.emote, f ? sfxBase + f : null, { noBody: true });
    if (at > 0) pending.push({ at: time + at, fn: go, act: true }); else go();
  }
  // an act's span of its clip: acts.<name>.spans.<clip> (per clip, wins) over the act's own from / to / out
  function spanFor(a, id) {
    const sp = (a.spans && a.spans[id]) || {};
    const pick = (k) => (sp[k] !== undefined ? sp[k] : a[k]);
    return { from: pick('from'), to: pick('to'), fade: pick('fade') != null ? pick('fade') : 0.3, out: pick('out'), settle: !!pick('settle'), loop: !!pick('loop') };
  }
  function noteAct(a, id, name) {
    const sp = (a.spans && a.spans[id]) || {};
    if (sp.plant || (a.plant && !a.spans)) startPlant(id); else if (plant) plant = null;
    const o = director.overlays().find((x) => x.id === id && x.live);
    const base = acting.clips[id] || {};
    bodyAct = { id, run: o ? o.run : null, act: name || null, face: a.face !== undefined ? a.face : base.face, gaze: a.gaze !== undefined ? a.gaze : base.gaze, span: a.span !== undefined ? a.span : base.span, faceK: a.faceK != null ? a.faceK : base.faceK };
    // lane TRANCE: the trance acts' extra face keys (see clipFace), the act's own over the clip's
    for (const k of TRANCE_KEYS) { const v = a[k] !== undefined ? a[k] : base[k]; if (v !== undefined) bodyAct[k] = v; }
  }
  // end a looping (or any) act: the clip fades back into the idle
  function stopAct(fade = 0.9) {
    for (let i = pending.length - 1; i >= 0; i--) if (pending[i].act) pending.splice(i, 1);
    return director.stopOverlay(fade);
  }
  function endEmote() {
    if (!emote) return;
    if (emote.audio) { try { emote.audio.pause(); } catch {} }
    emote = null;
  }
  function startAudio(e) {
    if (!e.audio) return;
    e.audio.play().catch(() => { e.free = true; });
  }

  // --- giggle and laugh sounds: which recorded clip goes with which motion (acting.json "sounds" + emotes.giggle.sound)
  // A giggle with the hand at the mouth (the light laugh clip) only for a sound long and steady enough to fill it;
  // every other giggle sound plays with the face, head and shoulders alone.
  function handFits(name, snd) {
    const ae = acting && !acting.failed ? acting.emotes[name] : null;
    const sc = ae && ae.sound;
    if (!snd || !sc) return true;
    return snd.end - snd.onset >= (sc.handMin || 0) && snd.maxGap <= (sc.handMaxGap != null ? sc.handMaxGap : 99);
  }
  let lastSnd = null;
  function pickFrom(list) {
    let c = list.filter((f) => !sfxTracks || sfxTracks[f]);
    if (c.length > 1 && lastSnd) c = c.filter((f) => f !== lastSnd);
    if (!c.length) return null;
    const f = c[Math.floor(rand() * c.length)];
    lastSnd = f;
    return f;
  }
  // how: { soft: true } a quiet one, { big: true } a loud one, { hand: true|false } with or without the hand at her mouth
  function pickSound(name, how = {}) {
    const S = acting && acting.sounds && acting.sounds[name];
    let c = ((S && S.pool) || (EMOTES[name] && EMOTES[name].sfx) || []).slice();
    if (sfxTracks) {
      c = c.filter((f) => sfxTracks[f]);
      const size = (f) => (sfxTracks[f].size != null ? sfxTracks[f].size : 1);
      if (how.soft) c = c.filter((f) => size(f) <= 0.7);
      if (how.big) c = c.filter((f) => size(f) > 0.7);
      if (how.hand === true || how.hand === false) c = c.filter((f) => handFits(name, sndTrack(f)) === how.hand);
    }
    return pickFrom(c);
  }
  // the matched calls: LIFE picks the sound and the motion together. how.sound: true (default) picks a matching
  // recorded clip, false is silent, a file name or url plays that one.
  function giggle(how = {}) {
    const GS = acting && acting.giggleStyles;
    if (how.style && GS && GS[how.style]) return giggleStyle(how.style, GS[how.style], how);
    // lane LAUGH: acting.json giggleDefault names the style every plain giggle plays (the recorded light laugh)
    const DS = defaultGiggleStyle();
    if (DS) return giggleStyle(DS, GS[DS], how);
    let url = null;
    if (typeof how.sound === 'string') url = how.sound.includes('/') ? how.sound : sfxBase + how.sound;
    else if (how.sound !== false) { const f = pickSound('giggle', how); if (f) url = sfxBase + f; }
    playEmote('giggle', url);
    return { sound: url ? sndName(url) : null, dur: emote ? emote.dur : 0, hand: !!(emote && emote.bodyId) };
  }
  // a giggle option (acting.json giggleStyles.<A|B|C>): its own sounds and body. With the sound off it plays the
  // same motion from the same sound's track, silent, so the motion does not change with the switch.
  function giggleStyle(name, G, how) {
    // its clip not loaded yet (first press on a page that did not warm it): load it, then play, rather than playing
    // the option without its body
    const bid = layers.body && G.body ? pickClip(G.body) : null;
    if (bid && !director.isReady(bid)) { director.load(bid).then(() => giggleStyle(name, G, how)).catch(() => {}); return { style: name, pending: true }; }
    // how.track: the clip whose track drives a silent run (a bake or a capture places the sound itself)
    const f = typeof how.sound === 'string' ? sndName(how.sound) : how.track ? sndName(how.track) : pickFrom(G.sounds || []);
    const silent = how.sound === false || how.sound === null;
    // a full url keeps its own folder (lane LAUGH's candidate page plays sounds from build/sfx-laugh/)
    const src = typeof how.sound === 'string' && how.sound.includes('/') ? how.sound : f ? sfxBase + f : null;
    playEmote('giggle', src, { style: name, styleDef: G, noAudio: silent });
    return { style: name, sound: f && !silent ? f : null, track: f, dur: emote ? emote.dur : 0, body: emote ? emote.bodyId : null, faceAt: emote && emote.bodyId ? (G.faceAt || 0) : 0 };
  }
  function laugh(how = {}) { return act('laugh', { sound: how.sound !== false }); }
  // what goes with what, for a page or a bake: every giggle sound with its length, size and whether the hand comes
  // up, and the act pairings
  function sounds() {
    const S = (acting && acting.sounds) || {};
    const giggles = [];
    for (const f of (S.giggle && S.giggle.pool) || []) {
      const s = sndTrack(f);
      if (s) giggles.push({ file: f, url: sfxBase + f, length: +(s.end - s.onset).toFixed(2), onset: s.onset, end: s.end, size: s.size, hand: handFits('giggle', s) });
    }
    return { giggle: giggles, acts: S.acts || {} };
  }

  // lane LAUGH: the style a plain giggle plays (acting.json giggleDefault), or null for the old sound-driven giggle
  function defaultGiggleStyle() {
    const GS = acting && !acting.failed && acting.giggleStyles;
    const id = acting && !acting.failed ? acting.giggleDefault : null;
    return id && GS && GS[id] ? id : null;
  }
  function playEmote(name, audioUrl, how = {}) {
    const def = EMOTES[name];
    if (!def) { console.warn('[life] unknown emote', name); return false; }
    // lane LAUGH: a plain playEmote('giggle', url) from a page (the dressing room's button) plays the default style with
    // that sound; an act's timed emote (noBody) keeps its own body clip and only borrows the face
    if (name === 'giggle' && !how.styleDef && !how.noBody && !how.legacy && defaultGiggleStyle()) { // legacy: the old giggle, for comparisons
      const DS = defaultGiggleStyle();
      giggleStyle(DS, acting.giggleStyles[DS], { sound: audioUrl === undefined ? true : audioUrl === null ? false : audioUrl });
      return true;
    }
    endEmote();
    let url = audioUrl;
    if (url === undefined && opts.defaultSfx && def.sfx && def.sfx.length) { const f = pickSound(name); if (f) url = sfxBase + f; }
    // a sound measured in giggles.json drives the emote from its track (only for emotes that read one: the giggle)
    const snd = url && def.track ? sndTrack(url) : null;
    const e = { name, def, t: 0, dur: def.dur, audio: null, env: null, analyser: null, clipDur: 0, bodyId: null, headCut: 0, audioStarted: false, snd, playing: false, free: false, wait: 0, style: how.style || null };
    emote = e;
    // the body clip comes from acting.json (emotes.<name>.body); the index aliases (giggle, gasp) only while
    // acting.json is missing. faceAt holds the face and the sound until the clip reaches its moment.
    const ae = acting && !acting.failed ? acting.emotes[name] : null;
    const sc = ae && ae.sound;
    let delay = 0;
    const G = how.styleDef;
    if (G) {
      // a giggle option: its own body clip (or none), the span from acting.json; a settle span is fixed, any other is
      // cut so the clip leaves as the sound ends
      const id = layers.body && G.body ? pickClip(G.body) : null;
      if (id) {
        const to = G.settle || G.keep || !snd ? G.to : Math.min(G.to != null ? G.to : 1e9, (G.from || 0) + (G.faceAt || 0) + snd.end + (G.tail != null ? G.tail : 0.4));
        e.clipDur = director.playBody(id, { from: G.from, to, fade: G.fade != null ? G.fade : 0.25, out: G.out, settle: !!G.settle });
        if (e.clipDur) {
          e.bodyId = id; e.headCut = G.headCut || 0; delay = Math.min(G.faceAt || 0, e.clipDur * 0.8);
          const o = director.overlays().find((x) => x.id === id && x.live);
          bodyAct = { id, run: o ? o.run : null, face: G.face || 'happy', gaze: G.gaze, span: null, faceK: G.faceK };
        }
      }
    } else if (layers.body && !how.noBody && handFits(name, snd)) {
      if (ae && ae.body) {
        const id = pickClip(ae.body);
        if (id) {
          // a known sound trims the clip, so the hand leaves her mouth as the sound ends
          const to = snd && sc ? Math.min(ae.to != null ? ae.to : 1e9, (ae.from || 0) + (ae.faceAt || 0) + snd.end + (sc.tail != null ? sc.tail : 0.4)) : ae.to;
          const out = snd && sc && sc.out != null ? sc.out : ae.out;
          e.clipDur = director.playBody(id, { from: ae.from, to, fade: ae.fade != null ? ae.fade : 0.25, out });
          if (e.clipDur) {
            e.bodyId = id; e.headCut = ae.headCut || 0; delay = Math.min(ae.faceAt || 0, e.clipDur * 0.8);
            const o = director.overlays().find((x) => x.id === id && x.live);
            bodyAct = { id, run: o ? o.run : null, face: ae.face, gaze: ae.gaze, span: ae.span, faceK: ae.faceK };
          }
        }
      } else if (!ae && (!acting || acting.failed)) {
        e.clipDur = director.playForEmote(name);
        if (e.clipDur) e.bodyId = name;
      }
    }
    e.t = -delay;
    const faceDur = (x) => (ae && ae.hold ? Math.max(x, e.clipDur - delay - 0.3) : x);
    // a known sound sets the length: from the sound's start to its last audible moment, then a short release
    e.dur = snd ? snd.end + snd.release : faceDur(def.dur);
    if (url) {
      if (!snd) {
        // an unmeasured sound: its decoded envelope drives the bounce and the emote lasts as long as the sound
        const cached = envDone.get(url);
        if (cached) { e.env = cached; e.dur = faceDur(Math.max(def.dur * 0.7, cached.duration + 0.35)); }
        decodeEnvelope(url).then((x) => { if (emote === e) { e.env = x; e.dur = faceDur(Math.max(def.dur * 0.7, x.duration + 0.35)); } }).catch(() => {});
      }
      const a = how.noAudio ? null : makeAudio(url);
      if (a) {
        e.audio = a;
        if (snd) {
          a.addEventListener('playing', () => { e.playing = true; });
          a.addEventListener('ended', () => { e.free = true; });
          a.addEventListener('error', () => { e.free = true; });
        } else e.analyser = attachAnalyser(a);
        if (delay <= 0) { e.audioStarted = true; startAudio(e); }
      }
    }
    return true;
  }
  function say(clipUrl, visemeTrackUrl) { return sayImpl(clipUrl, visemeTrackUrl); }
  async function sayImpl(clipUrl, visemeTrackUrl) {
    stopSpeaking();
    const token = {};
    let env, track;
    // already loaded (preload): start on this very frame, which keeps stepped renders exact
    if ((!clipUrl || envDone.has(clipUrl)) && (!visemeTrackUrl || trackDone.has(visemeTrackUrl))) {
      env = clipUrl ? envDone.get(clipUrl) : null; track = visemeTrackUrl ? trackDone.get(visemeTrackUrl) : null;
    } else {
      speech = { token, pending: true };
      ({ env, track } = await preload(clipUrl, visemeTrackUrl));
      if (!speech || speech.token !== token) return false;
    }
    const dur = (track && track.duration) || (env && env.duration) || 1;
    const s = { token, track: track || { cues: [] }, env, beats: env ? env.beats.map((b) => ({ ...b })) : [], dur, t0: time, audio: null, analyser: null, started: false };
    if (clipUrl) {
      const a = makeAudio(clipUrl);
      if (a) {
        s.audio = a; s.analyser = attachAnalyser(a);
        a.addEventListener('playing', () => { s.started = true; });
        a.play().catch(() => { s.started = false; });
      }
    }
    speech = s;
    return new Promise((res) => { s.done = res; });
  }
  function speechInfo() {
    const st = speech.st || 0;
    let cue = null;
    for (const c of speech.track.cues || []) { if (c.t <= st) cue = c.v; else break; }
    return { st, cue, loud: envAt(speech.env, st) };
  }
  function stopSpeaking() {
    if (!speech) return;
    if (speech.audio) { try { speech.audio.pause(); } catch {} }
    const done = speech.done;
    speech = null;
    if (done) done(true);
  }

  // sample lines: lane LIPSYNC's tracks in build/lines (index.json or the server's folder listing) plus our hand tests
  const lines = [
    { label: 'Test: hehe, are you still there', audio: testLinesBase + 'are-you-still-there.mp3', visemes: testLinesBase + 'are-you-still-there.visemes.json', test: true },
    { label: 'Test: relax', audio: testLinesBase + 'relax.mp3', visemes: testLinesBase + 'relax.visemes.json', test: true },
    { label: 'Test: let go', audio: testLinesBase + 'let-go.mp3', visemes: testLinesBase + 'let-go.visemes.json', test: true },
  ];
  const linesReady = (async () => {
    try {
      let names = [];
      const idx = await fetch(linesBase + 'index.json').then((r) => (r.ok ? r.json() : null)).catch(() => null);
      if (idx) {
        const arr = Array.isArray(idx) ? idx : idx.lines || [];
        for (const it of arr) {
          if (typeof it === 'string') names.push({ track: it });
          else if (it && (it.visemes || it.track)) names.push({ track: it.visemes || it.track, audio: it.audio, label: it.label });
        }
      } else {
        const html = await fetch(linesBase).then((r) => (r.ok ? r.text() : '')).catch(() => '');
        const re = /href="([^"]+\.visemes\.json)"/g; let mt;
        while ((mt = re.exec(html))) names.push({ track: decodeURIComponent(mt[1]) });
      }
      for (const n of names) {
        const trackUrl = new URL(n.track, linesBase).href;
        let audio = n.audio ? new URL(n.audio, linesBase).href : null;
        if (!audio) { const tj = await loadTrack(trackUrl).catch(() => null); if (tj && tj.audio) audio = new URL(tj.audio, linesBase).href; }
        if (!audio) continue;
        const label = n.label || n.track.replace(/\.visemes\.json$/, '').replace(/[-_]+/g, ' ');
        if (!lines.some((l) => l.visemes === trackUrl)) lines.splice(lines.findIndex((l) => l.test), 0, { label, audio, visemes: trackUrl });
      }
    } catch {}
    return lines;
  })();

  function list() {
    return {
      emotions: Object.keys(EMOTIONS),
      emotes: Object.keys(EMOTES),
      lines: lines.map(({ label, audio, visemes }) => ({ label, audio, visemes })),
      clips: director.list(),
      acts: acting ? Object.entries(acting.acts).filter(([k]) => !k.startsWith('_')).map(([id, a]) => ({ id, label: a.label || id })) : [],
      labels: { ...Object.fromEntries(Object.entries(EMOTIONS).map(([k, v]) => [k, v.label || 'Neutral'])), ...Object.fromEntries(Object.entries(EMOTES).map(([k, v]) => [k, v.label])) },
    };
  }

  const api = {
    update, setEmotion, playEmote, say, stopSpeaking, list, act, actingReady, giggle, laugh, sounds, tracksReady,
    stopAct, // lane TRANCE: end a looping act (dazed) or any act, back to the idle
    // load body clips ahead (a page that wants its first press to play at once)
    warm: (ids) => Promise.all((ids || []).map((id) => director.load(id).catch(() => null))),
    // extras
    layers,
    setLayer(name, on) { if (name in layers) layers[name] = !!on; return layers; },
    lookAt(point) { lookPoint = point ? point.clone() : null; },
    setCamera(cam) { camRef = cam || null; },
    blinkNow() { triggerBlink(0); },
    // body clips
    playClip: (id) => director.playClip(id),
    setIdleSet: (ids) => director.setIdleSet(ids),
    setState: (s) => director.setState(s),
    setFidgets: (on) => director.setFidgets(on),
    // lane ARMS: her upper arms turn this many degrees outward while they hang (a wide skirt), eased unless instant
    setArmClearance,
    armClearance: () => ({ radius: armClr.on ? armClr.want : 0, r: armClr.r, k: armClr.k, arms: armClr.info.map((x) => ({ ...x })) }),
    clipsReady: director.indexReady,
    preloadClips: () => director.loadAll(),
    preload, linesReady,
    get time() { return time; },
    get emotion() { return emotion; },
    state() { const sp = speech && !speech.pending ? speechInfo() : null; return { time, emotion, speech: sp, bodyAct: bodyAct && bodyAct.id, emote: emote && emote.name, emoteT: emote && emote.t, emoteLoud: emote ? (emote.follow == null ? -1 : emote.follow) : null, emoteAnalyser: !!(emote && emote.analyser), emoteAudioT: emote && emote.audio && !emote.audio.paused ? emote.audio.currentTime : null, emoteSound: emote && emote.snd ? emote.snd.file : null, emoteDur: emote ? emote.dur : null, emoteEnv: !!(emote && emote.env), speaking: !!(speech && !speech.pending), blink: blink.v, gaze: { ...gaze }, head: headAcc.slice(), shoulders: shoulderAcc.slice(), spine: spineAcc.slice(), body: director.info(), bodyWeight: director.bodyWeight() }; },
    dispose() {
      stopSpeaking(); endEmote(); director.dispose();
      if (wake) { window.removeEventListener('pointerdown', wake, { capture: true }); window.removeEventListener('keydown', wake, { capture: true }); }
      if (typeof window !== 'undefined' && window.__lifeInstances) { const i = window.__lifeInstances.indexOf(api); if (i >= 0) window.__lifeInstances.splice(i, 1); }
    },
  };
  // every live LIFE on the page, so a check can watch a page's own instance without that page exposing it
  if (typeof window !== 'undefined') (window.__lifeInstances = window.__lifeInstances || []).push(api);
  return api;
}
