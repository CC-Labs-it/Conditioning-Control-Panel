// Lane TUBE: the 17 tube performances, one place to tune them.
//
// Every clip is 6000 ms at 15 fps (90 frames, frame i at t = i / 15 s). tube.js blends the whole pose toward one shared
// REST state over the first TUBE.ramp[0] seconds and the last TUBE.ramp[1] seconds, so frame 0 and frame 89 of every
// clip are the same picture and the tube can cross-fade any clip into any other. Keep the action between about 0.4 s
// and 5.3 s.
//
// A performance:
//   seed     LIFE's random seed (breathing, sway, saccades come out the same every run)
//   script   [{ t, emotion | emote | say | look | clip }]   LIFE events at clip time t (t <= 0 = before frame 0)
//            emotion: neutral softSmile happy flirty pout surprised shy blissed smug
//            emote:   giggle wink nod headTilt blowKiss eyeRoll gasp   (silent: no sound in the tube)
//            say:     a key of TRACKS (hand-made viseme track, no audio)
//            look:    [yaw, pitch] degrees from the viewer (+ yaw = toward screen right, + pitch = up)
//            clip:    a body clip id from build/anims (lane RETARGET); skipped while that clip does not exist
//   blinks   times of the blinks the tube puts in (LIFE's own random blinks are off in the tube)
//   body(t, k)  the tube's body layer on top of LIFE (see body.js for k)
//   talk     true for talk clips: clip_timing.json gets the speaking window of the track

export const TUBE = {
  w: 384, h: 618, scale: 2, fps: 15, frames: 90,
  yawDeg: 20,          // the body turned toward screen right, like the camera Rain's clips were made with
  standingPx: 475,     // feet to the top of the hair at rest, in pixels of the 384x618 canvas (Rain: 475)
  baselineRow: 610,    // lowest opaque row of the feet at rest (Rain: 610)
  offsetXPx: 0,        // the figure is centred on its rest box
  ramp: [0.45, 0.5],   // seconds blended from REST at the start and back to REST at the end
  warm: 1.5,           // seconds LIFE runs before frame 0 (emotion settles, the gaze finds the viewer)
  seed: 7,
  lookDistance: 2.0,   // metres to the gaze target
};

export const REST = { emotion: 'softSmile' };

// The turntable (lane TUBE, avwear-1215; owner: "rotate the avatar in the tube like i do in the dressing room"): her
// rest pose, the exact picture every clip starts and ends on, turned a full circle about the vertical in even steps
// under the same camera, crop, lights and floor line. Frame i is the rest yaw plus i/steps of a turn (+ = her front
// toward screen right, so a drag to the right walks the frames up); frame 0 is the shared rest frame and the circle
// closes on it. The tube scrubs it under the player's drag; it is never played as a clip.
export const TURN = { clip: 'turn', steps: 72 };

// ------------------------------------------------------------------ helpers
const clamp01 = (x) => (x < 0 ? 0 : x > 1 ? 1 : x);
const sm = (x) => { x = clamp01(x); return x * x * (3 - 2 * x); };
// rises from t0 over a seconds, falls to zero at t1 over the r seconds before it
const env = (t, t0, t1, a = 0.35, r = 0.45) => sm((t - t0) / a) * sm((t1 - t) / r);
const bump = (t, c, w) => { const x = (t - c) / w; return Math.abs(x) >= 1 ? 0 : 0.5 + 0.5 * Math.cos(Math.PI * x); };
const osc = (t, f, ph = 0) => Math.sin(2 * Math.PI * f * t + ph);
const TAU = Math.PI * 2;
// a blink at each time: close 75 ms, hold 30 ms, open 150 ms; hold can be longer for a slow, happy blink
function blinks(t, times, hold = 0.03) {
  let v = 0;
  for (const b of times) {
    const [t0, h] = Array.isArray(b) ? b : [b, hold];
    const x = t - t0;
    if (x < 0 || x > 0.075 + h + 0.15) continue;
    v = Math.max(v, x < 0.075 ? Math.pow(x / 0.075, 1.6) : x < 0.075 + h ? 1 : 1 - Math.pow((x - 0.075 - h) / 0.15, 0.8));
  }
  return v;
}

// ------------------------------------------------------------------ hand-made viseme tracks (no audio)
// Tokens are VISEME:ms with the leading v dropped (AA = vAA), _ for silence. Written by ear from a spoken sentence;
// the tube only needs speech-like movement that reads at its size.
export const TRACKS = {
  // "Hey, you're back. ... I was just thinking about you."
  talk_a: '_:60 EH:150 IY:90 _:120 IY:60 UW:110 ER:90 M:80 AA:170 K:80 _:420 AA:130 IY:70 W:70 AA:100 S:90 SH:70 UW:90 S:70 T:60 TH:80 IH:90 K:60 IH:70 K:70 AA:70 M:70 OW:120 T:60 IY:60 UW:200 _:120',
  // "Mm, that's so good. ... Keep going, for me, okay?"
  talk_b: '_:60 M:260 _:200 TH:70 AA:140 T:60 S:90 S:70 OW:160 K:70 UW:110 T:70 _:380 K:70 IY:120 M:80 K:60 OW:110 IH:80 K:80 _:110 F:80 ER:100 M:80 IY:150 _:140 OW:120 K:70 EH:140 IY:180 _:100',
  // "You know exactly ... what you're doing to me."
  talk_c: '_:60 IY:60 UW:140 _:60 L:70 OW:200 IH:60 K:70 S:80 AA:130 K:60 T:60 L:70 IY:170 _:520 W:80 AA:120 T:60 IY:60 UW:110 ER:80 T:70 UW:120 IH:70 K:80 T:60 UW:100 M:90 IY:260 _:120',
};
export function trackDoc(str) {
  const cues = [];
  let t = 0;
  for (const tok of str.trim().split(/\s+/)) {
    const [v, ms] = tok.split(':');
    cues.push({ t: +t.toFixed(3), v: v === '_' ? 'sil' : 'v' + v });
    t += (+ms) / 1000;
  }
  return { version: 1, audio: '', duration: +t.toFixed(3), cues };
}
// the speaking window of a talk clip in ms: first voiced cue to the end of the last voiced cue, from its say event
export function speakWindow(def) {
  if (!def.talk) return null;
  const ev = (def.script || []).find((e) => e.say);
  if (!ev) return null;
  const doc = trackDoc(TRACKS[ev.say]);
  const voiced = doc.cues.map((c, i) => ({ ...c, end: i + 1 < doc.cues.length ? doc.cues[i + 1].t : doc.duration })).filter((c) => c.v !== 'sil');
  return { speakStartMs: Math.round((ev.t + voiced[0].t) * 1000), speakEndMs: Math.round((ev.t + voiced[voiced.length - 1].end) * 1000) };
}
// stressed syllables of a track (long open vowels), for small nods while talking
function stresses(name, at) {
  const doc = trackDoc(TRACKS[name]);
  const out = [];
  doc.cues.forEach((c, i) => {
    const end = i + 1 < doc.cues.length ? doc.cues[i + 1].t : doc.duration;
    if (/vAA|vOW|vEH|vIY|vUW/.test(c.v) && end - c.t >= 0.14) out.push(at + c.t);
  });
  return out;
}
const talkJaw = (k, t, t0, name) => { const d = trackDoc(TRACKS[name]).duration; k.jaw(1 + 0.7 * env(t, t0, t0 + d + 0.1, 0.1, 0.2)); };

// arm poses, written for her left arm (+x = out to her side); the right arm mirrors x
const ARM = {
  wave: { up: [0.86, -0.42, 0.28], fore: [0.18, 0.97, 0.12], wrist: [0, 0, 0] },
  yay: { up: [0.62, 0.74, 0.25], fore: [0.3, 0.94, 0.12] },
  hip: { up: [0.74, -0.6, -0.22], fore: [-0.62, -0.55, 0.52] },
  offer: { up: [0.38, -0.86, 0.24], fore: [0.42, 0.08, 0.9] },
  clasp: { up: [0.12, -0.99, 0.0], fore: [-0.48, -0.54, 0.69] },   // elbows at the sides, hands together in front
  palmsUp: { up: [0.3, -0.9, 0.3], fore: [0.18, -0.05, 0.98] },
  explain: { up: [0.2, -0.95, 0.22], fore: [0.12, -0.25, 0.96] },
  lips: { up: [-0.12, -0.52, 0.85], fore: [-0.32, 0.88, -0.3] },   // wrist under the chin, fingers at the lips
  mouth: { up: [-0.12, -0.52, 0.85], fore: [-0.34, 0.875, -0.33] },
  hug: { up: [0.42, -0.75, 0.5], fore: [-0.94, -0.33, -0.07] },   // hand on her middle, elbow out
  cheer: { up: [0.72, -0.45, 0.35], fore: [0.1, 0.95, 0.25] },
  kissOut: { up: [0.12, -0.25, 0.96], fore: [0.12, 0.2, 0.97] },
};
const mix = (a, b, w) => ({
  up: a.up.map((v, i) => v + (b.up[i] - v) * w),
  fore: a.fore.map((v, i) => v + (b.fore[i] - v) * w),
  wrist: (a.wrist || [0, 0, 0]).map((v, i) => v + ((b.wrist || [0, 0, 0])[i] - v) * w),
});

// ------------------------------------------------------------------ the 17 clips
export const PERFORMANCES = {
  idle: {
    seed: 11,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 2.3, look: [14, -7] }, { t: 3.25, look: [0, 0] }],
    blinks: [1.45, 3.3],
    body(t, k) {
      const e = env(t, 0.4, 5.3, 1.3, 1.3);
      k.pelvis(0.012 * e, 0, 0);          // weight drifts onto her left leg and back
      k.hips(0, 0, -2.0 * e);
      k.spine(0, 1.2 * e, 1.6 * e);
      k.head(0, 0, -2.5 * e);
      k.blink(blinks(t, this.blinks));
    },
  },

  listening: {
    seed: 12,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.7, emote: 'headTilt' }, { t: 3.2, emote: 'nod' }],
    blinks: [2.6, 4.55],
    body(t, k) {
      const e = env(t, 0.4, 5.2, 0.8, 0.9);
      k.spine(3.5 * e, -2 * e, 0);         // leans in a little
      k.shoulders(0, 1.5 * e, 0);
      k.morph('browInnerUp', 0.22 * e); k.morph('browOuterUpLeft', 0.1 * e); k.morph('browOuterUpRight', 0.1 * e);
      k.blink(blinks(t, this.blinks));
    },
  },

  talk_a: {
    seed: 13, talk: true,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.4, say: 'talk_a' }, { t: 2.2, emotion: 'happy' }, { t: 4.4, emotion: 'softSmile' }],
    blinks: [1.75, 4.25],
    body(t, k) {
      talkJaw(k, t, 0.4, 'talk_a');
      let nod = 0; for (const s of stresses('talk_a', 0.4)) nod += bump(t, s + 0.05, 0.22);
      k.head(3 * nod, 0, 0);
      k.morph('browInnerUp', 0.18 * nod);
      const e = env(t, 0.5, 5.1, 0.8, 0.8);
      k.head(0, 3 * e * osc(t, 0.25), -3 * e * bump(t, 2.9, 1.2));
      k.spine(1.5 * e, 0, 0);
      k.shoulders(1.5 * bump(t, 2.0, 0.35), 0, 0);
      const g = env(t, 2.05, 4.6, 0.45, 0.7);
      k.arm('l', mix(ARM.offer, ARM.explain, 0.3 + 0.3 * nod), g); k.hand('l', 0.8 * g);
      k.blink(blinks(t, this.blinks));
    },
  },

  talk_b: {
    seed: 14, talk: true,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.35, say: 'talk_b' }, { t: 0.4, emotion: 'blissed' }, { t: 1.6, emotion: 'happy' }, { t: 4.3, emotion: 'softSmile' }],
    blinks: [1.55, 3.75],
    body(t, k) {
      talkJaw(k, t, 0.35, 'talk_b');
      let nod = 0; for (const s of stresses('talk_b', 0.35)) nod += bump(t, s + 0.05, 0.22);
      k.head(2.5 * nod, 0, 0);
      const e = env(t, 0.4, 5.2, 0.9, 0.9);
      k.head(0, 0, 5 * e * osc(t, 0.2, -0.4));
      k.spine(2 * e, 2 * e, 0);
      // a small explaining hand on the far side
      const g = env(t, 1.5, 4.5, 0.5, 0.7);
      k.arm('l', mix(ARM.explain, ARM.offer, 0.5 + 0.4 * osc(t, 0.8)), g); k.hand('l', 0.75 * g);
      k.blink(blinks(t, this.blinks));
    },
  },

  talk_c: {
    seed: 15, talk: true,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.4, say: 'talk_c' }, { t: 0.5, emotion: 'flirty' }, { t: 4.3, emotion: 'softSmile' }],
    blinks: [2.3, 4.6],
    body(t, k) {
      talkJaw(k, t, 0.4, 'talk_c');
      const e = env(t, 0.4, 5.2, 0.9, 0.9);
      k.pelvis(-0.016 * e, 0, 0);
      k.hips(0, 0, 3 * e);
      k.spine(0, -2 * e, -2 * e);
      k.head(4 * e, -2 * e, -5 * e);   // chin a little down, tilted: eyes up at you
      k.arm('l', ARM.hip, env(t, 0.5, 4.8, 0.6, 0.7));
      k.blink(blinks(t, this.blinks));
    },
  },

  greeting: {
    seed: 16,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.3, emotion: 'happy' }, { t: 4.2, emotion: 'softSmile' }],
    blinks: [4.55],
    body(t, k) {
      const up = env(t, 0.35, 4.1, 0.55, 0.75);
      const waveEnv = env(t, 0.85, 3.6, 0.3, 0.4);
      const sw = osc(t - 0.85, 2.3) * waveEnv;
      const pose = { up: [ARM.wave.up[0], ARM.wave.up[1] + 0.06 * sw, ARM.wave.up[2]], fore: [ARM.wave.fore[0] + 0.42 * sw, ARM.wave.fore[1], ARM.wave.fore[2]], wrist: [0, 0, 10 * sw] };
      k.arm('l', pose, up);
      k.hand('l', 0.9 * up);
      k.spine(-1.5 * up, 2 * up, -2.5 * up);
      k.head(-2 * up, 0, -4 * up);
      k.morph('browInnerUp', 0.3 * bump(t, 0.6, 0.5)); k.morph('browOuterUpLeft', 0.25 * bump(t, 0.6, 0.5)); k.morph('browOuterUpRight', 0.25 * bump(t, 0.6, 0.5));
      k.blink(blinks(t, this.blinks));
    },
  },

  giggle: {
    seed: 17,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.55, emotion: 'happy' }, { t: 0.6, emote: 'giggle' }, { t: 2.55, emote: 'giggle' }, { t: 4.1, emotion: 'softSmile' }],
    blinks: [4.6],
    body(t, k) {
      const e = env(t, 0.55, 4.4, 0.3, 0.7);
      const b = Math.max(0, osc(t - 0.6, 5.2)) * (env(t, 0.6, 2.4, 0.1, 0.5) + 0.6 * env(t, 2.6, 4.2, 0.1, 0.6));
      k.pelvis(0, -0.01 * b - 0.012 * e, 0);
      k.spine(4 * e * bump(t, 1.3, 1.0) - 2 * e * bump(t, 3.2, 0.9), 0, 0);
      k.shoulders(3 * e, 1.5 * e, 0);
      // a hand comes up to the mouth for the laugh, the other hugs her middle
      const hand = env(t, 0.5, 4.0, 0.35, 0.6);
      k.arm('r', ARM.mouth, hand); k.hand('r', 0.6 * hand);
      k.arm('l', ARM.hug, 0.8 * hand);
      k.blink(blinks(t, this.blinks));
    },
  },

  smirk: {
    seed: 18,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.5, emotion: 'smug' }, { t: 2.6, emote: 'wink' }, { t: 4.3, emotion: 'softSmile' }],
    blinks: [1.3, 4.7],
    body(t, k) {
      const e = env(t, 0.45, 4.9, 0.7, 0.8);
      k.head(-3 * e, 4 * e, -3 * e);
      k.shoulders(0, 0, 3 * e * bump(t, 2.0, 1.2));
      k.pelvis(0.014 * e, 0, 0);
      k.hips(0, -3 * e, -2.5 * e);
      k.blink(blinks(t, this.blinks));
    },
  },

  shy_glance: {
    seed: 19,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.4, emotion: 'shy' }, { t: 0.55, look: [-22, -16] }, { t: 2.0, look: [0, -1] },
      { t: 3.0, look: [-18, -18] }, { t: 4.45, look: [0, 0] }, { t: 4.4, emotion: 'softSmile' }],
    blinks: [2.95, 4.85],
    body(t, k) {
      const e = env(t, 0.4, 5.0, 0.6, 0.8);
      const back = bump(t, 2.5, 0.6); // the moment she looks back up at you
      k.shoulders(3.5 * e, 1.5 * e, 0);
      k.head(6 * e - 4 * back, -6 * e + 4 * back, 3 * e);
      k.spine(1.5 * e, -2 * e, 0);
      k.morph('mouthRollLower', 0.15 * e);
      k.blink(blinks(t, this.blinks));
    },
  },

  shy_hold: {
    seed: 20,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.4, emotion: 'shy' }, { t: 0.5, look: [-4, 4] }, { t: 4.45, look: [0, 0] }, { t: 4.4, emotion: 'softSmile' }],
    blinks: [2.1, 3.9],
    body(t, k) {
      const e = env(t, 0.4, 5.0, 0.7, 0.8);
      k.arm('l', ARM.clasp, e); k.arm('r', ARM.clasp, e);
      k.shoulders(4 * e, 2.5 * e, 0);
      k.head(8 * e, -3 * e, 4 * e + 2 * e * osc(t, 0.35));
      k.spine(2 * e, 0, 1.5 * e * osc(t, 0.35));
      k.morph('mouthRollLower', 0.28 * e); k.morph('mouthPressLeft', 0.1 * e);
      k.blink(blinks(t, this.blinks));
    },
  },

  shy_sway: {
    seed: 21,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.4, emotion: 'shy' }, { t: 2.6, emotion: 'softSmile' }, { t: 2.8, emotion: 'shy' }, { t: 4.4, emotion: 'softSmile' }],
    blinks: [1.8, 4.2],
    body(t, k) {
      const e = env(t, 0.4, 5.3, 0.9, 1.0);
      const s = osc(t - 0.4, 0.42) * e;
      k.pelvis(0.016 * s, 0, 0);
      k.hips(0, -6 * s, -2.5 * s);
      k.spine(1.5 * e, 7 * s, 2 * s);
      k.head(4 * e, 0, -4 * s);
      k.shoulders(2 * e, 1 * e, 0);
      k.blink(blinks(t, this.blinks));
    },
  },

  jump: {
    seed: 22,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.4, emotion: 'happy' }, { t: 4.4, emotion: 'softSmile' }],
    blinks: [4.65],
    body(t, k) {
      // two hops: crouch, air, land and absorb (the second one smaller), then a little bounce and settle
      const hop = (t0, h, air) => {
        const c = -0.07 * h * sm((t - (t0 - 0.38)) / 0.32) * (1 - sm((t - (t0 - 0.06)) / 0.06));
        const a = t > t0 && t < t0 + air ? 4 * 0.15 * h * ((t - t0) / air) * (1 - (t - t0) / air) : 0;
        const l = t >= t0 + air && t < t0 + air + 0.5 ? -0.06 * h * Math.sin(Math.PI * (t - t0 - air) / 0.5) : 0;
        return { dy: c + a + l, air: a > 0 ? Math.sin(Math.PI * (t - t0) / air) : 0, crouch: -c / 0.07, land: -l / 0.06 };
      };
      const h1 = hop(0.85, 1.0, 0.5), h2 = hop(2.15, 0.62, 0.4);
      const dy = h1.dy + h2.dy;
      k.pelvis(0, dy, 0);
      const inAir = h1.air > 0 || h2.air > 0;
      k.plant(inAir ? 0 : 1);
      if (inAir) k.knees(22 * Math.max(h1.air, h2.air));
      k.spine(10 * (h1.crouch + h2.crouch) - 3 * (h1.air + h2.air) + 6 * (h1.land + h2.land), 0, 0);
      const arms = env(t, 0.72, 3.4, 0.2, 0.8);
      const pump = 0.35 * (h2.crouch + h2.land);
      k.arm('l', mix(ARM.yay, ARM.cheer, pump), arms); k.arm('r', mix(ARM.yay, ARM.cheer, pump), arms);
      k.hand('l', 0.85 * arms); k.hand('r', 0.85 * arms);
      k.head(-5 * arms, 0, 3 * arms * osc(t, 0.7));
      // a happy shimmy after the landing
      const sh = env(t, 3.0, 4.4, 0.3, 0.4) * osc(t - 3.0, 2.2);
      k.shoulders(0, 0, 3 * sh); k.spine(0, 4 * sh, 0);
      k.blink(blinks(t, this.blinks));
    },
  },

  joy: {
    seed: 23,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.4, emotion: 'happy' }, { t: 4.3, emotion: 'softSmile' }],
    blinks: [4.65],
    body(t, k) {
      // a little cheer: fists up at the shoulders, three bounces on the knees, a happy sway
      const e = env(t, 0.45, 4.2, 0.35, 0.8);
      const b = env(t, 1.0, 3.6, 0.2, 0.3) * (0.5 - 0.5 * Math.cos(TAU * 1.6 * (t - 1.0)));
      k.arm('l', mix(ARM.cheer, ARM.yay, 0.25 * b), e); k.arm('r', mix(ARM.cheer, ARM.yay, 0.25 * b), e);
      k.pelvis(0, -0.035 * b, 0);
      k.spine(-2 * e + 3 * b, 0, 0);
      k.head(-4 * e + 2 * b, 0, 5 * e * osc(t - 0.45, 0.55));
      k.shoulders(3 * b, 0, 0);
      k.hips(0, 0, 2.5 * e * osc(t - 0.45, 0.55));
      k.blink(blinks(t, this.blinks));
    },
  },

  surprise: {
    seed: 24,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.65, emotion: 'surprised' }, { t: 0.7, emote: 'gasp' }, { t: 2.3, emotion: 'happy' }, { t: 4.2, emotion: 'softSmile' }],
    blinks: [2.35, 4.75],
    body(t, k) {
      const hit = sm((t - 0.65) / 0.15) * (1 - sm((t - 1.9) / 0.9));
      const e = env(t, 0.65, 4.4, 0.15, 0.9);
      k.spine(-5 * hit, 0, 0);
      k.shoulders(6 * hit, -1.5 * hit, 0);
      k.head(-3 * hit, 0, -3 * e * (1 - hit));
      k.arm('l', ARM.palmsUp, 0.75 * hit); k.arm('r', ARM.palmsUp, 0.75 * hit);
      k.hand('l', 0.9 * hit); k.hand('r', 0.9 * hit);
      k.blink(blinks(t, this.blinks));
    },
  },

  affection: {
    seed: 25,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.4, emotion: 'blissed' }, { t: 2.45, emote: 'blowKiss' }, { t: 4.3, emotion: 'softSmile' }],
    blinks: [[0.95, 0.45], 4.6],
    body(t, k) {
      const e = env(t, 0.4, 5.0, 0.8, 0.9);
      k.head(2 * e, 0, -7 * e);
      k.spine(2 * e, 0, -2 * e);
      k.shoulders(2 * e, 1 * e, 0);
      // a hand to her lips, then out toward you with the kiss
      const toLips = env(t, 2.0, 4.6, 0.5, 0.7);
      const out = sm((t - 3.25) / 0.35);
      k.arm('l', mix(ARM.lips, ARM.kissOut, out), toLips);
      k.hand('l', (0.45 + 0.5 * out) * toLips);
      k.blink(blinks(t, this.blinks));
    },
  },

  confidence: {
    seed: 26,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.45, emotion: 'smug' }, { t: 3.0, emote: 'nod' }, { t: 4.3, emotion: 'softSmile' }],
    blinks: [1.9, 4.65],
    body(t, k) {
      const e = env(t, 0.45, 4.7, 0.7, 0.8);
      k.arm('l', ARM.hip, e); k.arm('r', ARM.hip, env(t, 0.65, 4.55, 0.7, 0.8));
      k.pelvis(0.018 * e, 0, 0);
      k.hips(0, -3 * e, -3 * e);
      k.spine(-3 * e, 2 * e, 2 * e);
      k.shoulders(0, -3 * e, 1.5 * e);
      k.head(-4 * e, 2 * e, -2 * e);
      k.blink(blinks(t, this.blinks));
    },
  },

  disappointment: {
    seed: 27,
    script: [{ t: 0, emotion: 'softSmile' }, { t: 0.45, emotion: 'pout' }, { t: 0.7, look: [-6, -14] }, { t: 3.6, look: [0, 0] }, { t: 4.2, emotion: 'softSmile' }],
    blinks: [1.6, 3.55],
    body(t, k) {
      const e = env(t, 0.45, 4.7, 0.6, 1.0);
      const sigh = bump(t, 0.9, 0.45);
      k.shoulders(4 * sigh - 4 * e * (1 - sigh), 1.5 * e, 0);
      k.spine(4 * e, 0, 0);
      const shake = env(t, 1.6, 3.5, 0.3, 0.4) * osc(t - 1.6, 1.0);
      k.head(6 * e, 7 * shake, 2 * e);
      k.blink(blinks(t, this.blinks));
    },
  },
};

// ------------------------------------------------------------------ round 2: framings and the mocap option clips
// A framing decides only where the camera looks; every framing uses the same 384x618 canvas and the same clips.
//   full    feet on row 610 and 475 px tall, exactly like Rain (the set1 framing)
//   three   three-quarter: the hair top on row topRow, the bottom edge cutM metres above the soles (just over the knees)
//   bust    head and chest: the bottom edge at the hips
// fadePx fades the alpha over the bottom rows of a cropped framing so the cut edge is soft, not a hard line.
export const FRAMINGS = {
  full: { standingPx: 475, baselineRow: 610 },
  three: { topRow: 96, cutM: 0.60, fadePx: 46 },
  bust: { topRow: 74, cutM: 1.00, fadePx: 54 },
};


// ---------------------------------------------------------------------------------------------- set2 (round B)
// The 17 clips on the mocap in build/anims (lane CLEAN), choices from lane ACT's viewer/life/acting.json.
// One base idle under everything, pinned: every clip starts it at phase 0, and it is at phase 0 again on the clip's
// last frame (idle and talk clips run exactly one loop of it; in an acted clip the hidden base is re-timed while the
// one-shot covers it). The rest pose every clip starts and ends on is that base at phase 0 with the soft smile, eyes
// open, gaze on the viewer. The feet are held on the rest footprint with the leg IK (knee kept in its own plane).
// rate = performance speed (0.85 = the acted one-shots, slowed on the owner's word; face and body follow it alike);
// seconds = performance length, so a clip lasts seconds / rate on screen.
// neutral A: the calm standing loop (CLEAN aligned every clip's feet to its frame 0, and its loop closes to 2.5 degrees
// summed over all bones); breathdeep loops in 86 frames but heaves the whole chest and tips the head back every time
export const MOCAP = { base: 'as_neutral_a_idle_f', phase: 0, loop: 9.7 };
// a loop clip runs the base exactly once: whole frames, so the rate is a hair under 1 (9.7 s in 146 frame steps)
const LOOP_FRAMES = Math.round(MOCAP.loop * 15), LOOP_RATE = MOCAP.loop / (LOOP_FRAMES / 15);
const MOCAP_SEED = 31;
const ACTED = 0.85;
const LEAD = 0.3, TAIL = 0.7;

// the tube's own acts, merged in memory over acting.json's (that file is lane ACT's and is never written)
export const TUBE_ACTS = {
  tube_greeting: { clips: ['as_wave_hello_f_action'], face: 'happy', gaze: 'you', dur: 4.15 },
  tube_jump: { clips: ['as_excitedjump_f_reaction'], face: 'happy', gaze: 'you', dur: 4.02 },
  tube_joy: { clips: ['as_excited_f_gesture'], face: 'happy', gaze: 'you', dur: 4.55 },
  tube_confidence: { clips: ['as_confidentpose_f_gesture'], from: 1.63, to: 5.9, face: 'smug', faceK: 0.6, gaze: 'you', dur: 4.27 },
  // checking her nails, smug (confidence already has the hands on the hips)
  tube_smirk: { clips: ['as_checknails_idle_f'], from: 0.43, to: 4.7, face: 'smug', faceK: 0.8, dur: 4.27 },
  tube_shy_glance: { clips: ['as_look_left_idle_f'], face: 'shy', faceK: 0.6, gaze: 'head', dur: 3.98 },
  tube_shy_hold: { clips: ['as_embarrassed_facecover_f_reaction'], from: 2.0, to: 6.5, face: 'shy', dur: 4.5 },
  tube_shy_sway: { clips: ['as_hairtuckbehindear_idle_f'], face: 'shy', faceK: 0.7, dur: 4.15 },
  tube_affection: { clips: ['as_sigh_idle_f'], face: 'blissed', faceK: 0.7, dur: 4.78 },
  tube_disappointment: { clips: ['as_disappointed_f_gesture'], face: 'pout', faceK: 0.6, dur: 4.58 },
  // a slow attentive nod (lane ACT's yes span); the curious head tilt walks its hips 16 cm sideways and, with the feet
  // held, sank her into a crouch
  tube_listening: { clips: ['as_nod_yes_f_gesture'], from: 1.9, to: 5.0, face: 'softSmile', gaze: 'you', dur: 3.1 },
  // lane TRANCE: the four trance emotes, Drunk Animation Pack clips (build/anims dr_*), the same face keys as the acts
  // of the same name in acting.json; dazed loops there, here it is one finite span of its sway.
  // lane TRANCE2 (stronger round, the owner's pick): dazed = dr_dazed (dr_39 cut to a loop) over both of its swings,
  // dizzy = dr_13's wide-leg buckle, woozy = dr_12's buckle and stagger, stumble = dr_stumble (dr_33's walk pinned on
  // her spot); first round: dazed dr_04 0.2-5.0, dizzy dr_15 0.0-5.0, woozy dr_02 0.2-4.6
  tube_dazed: { clips: ['dr_dazed'], from: 3.0, to: 8.2, fade: 0.6, out: 0.7, face: 'blissed', gaze: 'head', faceAdd: { jawOpen: 0.12, browInnerUp: 0.12 }, lid: 0.62, drift: [3, 5.0], dur: 5.2 },
  tube_dizzy: { clips: ['dr_13'], from: 0.6, to: 4.8, fade: 0.6, out: 0.7, face: 'blissed', gaze: 'head', faceAdd: { jawOpen: 0.1, browInnerUp: 0.3, browOuterUpLeft: 0.1 }, lid: 0.4, drift: [6, 2.4], emote: 'gasp', emoteAt: 1.55, dur: 4.2 },
  tube_under: { clips: ['dr_under'], from: 0.0, to: 5.3, face: 'blissed', gaze: 'head', faceAdd: { jawOpen: 0.12, browInnerUp: 0.1 }, lid: 0.6, closedSpan: [1.1, 3.8], closedEase: 0.5, dur: 5.3 },
  tube_woozy: { clips: ['dr_12'], from: 2.4, to: 7.2, fade: 0.6, out: 0.7, face: 'blissed', gaze: 'head', faceAdd: { mouthSmileLeft: 0.16, mouthSmileRight: 0.12, jawOpen: 0.08, cheekSquintLeft: 0.06, cheekSquintRight: 0.06 }, lid: 0.45, drift: [5, 3.0], dur: 4.8 },
  tube_stumble: { clips: ['dr_stumble'], from: 0.0, to: 4.8, fade: 0.6, out: 0.8, face: 'blissed', gaze: 'head', faceAdd: { jawOpen: 0.14, browInnerUp: 0.28, browOuterUpRight: 0.12, mouthSmileLeft: 0.1, mouthSmileRight: 0.04 }, lid: 0.5, drift: [4, 2.6], dur: 4.8 },
};
// the two emotes keep acting.json's own body clip and span
const EMOTE_DUR = { giggle: 5.6 - 2.2, gasp: 6.9 - 3.1 };

const blinkBody = function (t, k) { k.blink(blinks(t, this.blinks)); };
function loopClip(o) {
  // loops: the clip's last frame is its own first frame in time too (round D: the hair spring pre-rolls one loop)
  return { seed: MOCAP_SEED, rate: LOOP_RATE, seconds: MOCAP.loop, blinks: [], body: blinkBody, loops: true, ...o };
}
function acted({ act, emote, blinks: bl = [], extra = [], rate = ACTED, pinOff = false }) {
  const dur = act ? TUBE_ACTS[act].dur : EMOTE_DUR[emote];
  const seconds = LEAD + dur + TAIL;
  const def = {
    seed: MOCAP_SEED, rate, seconds, blinks: bl, body: blinkBody,
    script: [{ t: 0, emotion: 'softSmile' }, act ? { t: LEAD, act } : { t: LEAD, emote }, ...extra],
  };
  // a jump leaves the floor: the feet are held only before and after it
  if (pinOff) def.pin = (t) => 1 - env(t, LEAD + 0.1, LEAD + dur - 0.1, 0.3, 0.3);
  return def;
}
// round E (owner: "fix the glance"): with long loose hair the mocap's full look to her left turned the back of her head
// to the camera and the hair hid the whole face for about 1.5 s. For a look with moving hair the head and neck keep
// 15 % of the clip's turn away from the rest pose and the pelvis and spine 30 %, the eyes go further to her left and the
// chin dips a little, so it reads as a shy look away with the face in three-quarter view (and the torso twist that
// swung the locks out over her left shoulder is mostly gone). The default look (updo) keeps the clip as it was:
// tube.js uses longHair only when a moving bought hairstyle is loaded.
export const GLANCE_SOFT = { keep: 0.15, spine: 0.3, eyes: 0.65, chin: 5 };
function shyGlanceLongHair(t, k) {
  const e = env(t, LEAD + 0.05, LEAD + TUBE_ACTS.tube_shy_glance.dur - 0.05, 0.5, 0.7);
  k.damp(['neck_01', 'neck_02', 'head'], 1 - (1 - GLANCE_SOFT.keep) * e);
  k.damp(['pelvis', 'spine_01', 'spine_02', 'spine_03', 'spine_04', 'spine_05'], 1 - (1 - GLANCE_SOFT.spine) * e);
  k.head(GLANCE_SOFT.chin * e, 0, 0);
  // her left eye outward and her right eye inward (the In/Out shapes are swapped on this head, see LIFE)
  k.morph('eyeLookInLeft', GLANCE_SOFT.eyes * e); k.morph('eyeLookOutRight', GLANCE_SOFT.eyes * e);
  k.blink(blinks(t, this.blinks));
}
// round F (LIFE's giggle sync): the giggle is LIFE's matched call with a named recording from its face-only pool, so the
// face, head bob and shoulders follow that sound's measured track (build/sfx/giggles.json) and the app can play the same
// file with the clip. It runs at the capture's own speed (rate 1), or the motion would drift off the recording.
// hehehe: the loudest of the pool (motion size 1.0), a giggle, a smiling pause and a second giggle, audible 0.15 to
// 2.77 s; LIFE ends the face 0.35 s after it. The clip length leaves room for giggle5 (the hand version, 0.1 s later).
// ?giggle=<file> swaps the recording for a comparison bake.
// lane LAUGH (2026-12-10): with acting.json giggleDefault 'M' the giggle is the whole recorded light laugh (4.0 s of clip
// plus a 0.7 s fade into the idle), the sound 0.7 s into it; the clip is long enough for that whatever the sound.
// ?giggle=<file>&sfx=<folder> bakes it to another recording's mouth track (the owner's pick from LAUGH's page).
// lane zlaugh2 (owner pick 2026-12-10): the shipped giggle is the M clip baked to laugh_mmhehe's mouth track; the app
// plays one of nine recorded laughs with it (clip_timing soundPool), 1.1 s in.
export const GIGGLE = { sound: 'laugh_mmhehe.mp3', at: 0.4 };
function giggleClip() {
  return {
    seed: MOCAP_SEED, rate: 1, seconds: GIGGLE.at + 4.0 + 0.7 + 0.4, blinks: [], body: blinkBody,
    script: [{ t: 0, emotion: 'softSmile' }, { t: GIGGLE.at, giggle: { sound: GIGGLE.sound } }],
    sound: { file: GIGGLE.sound, at: GIGGLE.at },
  };
}
const talkClip = (name, at, bl) => loopClip({
  talk: true, blinks: bl,
  script: [{ t: 0, emotion: 'softSmile' }, { t: at, say: name }],
  // the same mouth as round 1 (jaw a little wider than life while the track runs), nothing more
  body(t, k) { talkJaw(k, t, at, name); k.blink(blinks(t, this.blinks)); },
});

export const MOCAP_PERFORMANCES = {
  idle: loopClip({ script: [{ t: 0, emotion: 'softSmile' }, { t: 3.6, look: [8, -3] }, { t: 5.0, look: [0, 0] }], blinks: [1.8, 4.6, 7.6] }),
  listening: acted({ act: 'tube_listening', blinks: [3.9] }),
  talk_a: talkClip('talk_a', 0.6, [4.5, 7.4]),
  talk_b: talkClip('talk_b', 0.5, [4.6, 7.9]),
  talk_c: talkClip('talk_c', 0.6, [1.9, 4.5, 7.2]),
  greeting: acted({ act: 'tube_greeting', blinks: [4.6] }),
  giggle: giggleClip(),
  smirk: acted({ act: 'tube_smirk', blinks: [2.9] }),
  shy_glance: { ...acted({ act: 'tube_shy_glance', blinks: [3.6] }), longHair: { body: shyGlanceLongHair } },
  shy_hold: acted({ act: 'tube_shy_hold' }),
  shy_sway: acted({ act: 'tube_shy_sway', blinks: [3.5] }),
  jump: acted({ act: 'tube_jump', blinks: [4.5], pinOff: true }),
  joy: acted({ act: 'tube_joy', blinks: [5.0] }),
  surprise: acted({ emote: 'gasp', blinks: [4.3] }),
  affection: acted({ act: 'tube_affection' }),
  confidence: acted({ act: 'tube_confidence', blinks: [3.2] }),
  disappointment: acted({ act: 'tube_disappointment', blinks: [1.4] }),
  // lane TRANCE (clip time = act time + LEAD 0.3); [t, hold] = a slow blink
  dazed: acted({ act: 'tube_dazed', blinks: [[2.6, 0.3]] }),
  dizzy: acted({ act: 'tube_dizzy', blinks: [[3.4, 0.2]] }),
  under: acted({ act: 'tube_under', blinks: [0.55, 0.9] }),
  woozy: acted({ act: 'tube_woozy', blinks: [[1.6, 0.25], [4.0, 0.35]] }),
  // lane TRANCE2: a walk, so the feet follow the clip while she staggers (held on the footprint only before and after)
  stumble: acted({ act: 'tube_stumble', blinks: [[2.7, 0.3]], pinOff: true }),
};

// Pokes (lane TUBE, avwear-1215; owner on the test page: "remove chest n hips , the rest is cool"): a poke on her head,
// face, tummy or legs plays one of these, cut from owned mocap; the 5th poke in a row is no, the 6th annoyed. Each starts
// and ends on the shared rest frame. The laughs are not baked in: the tube plays one of her recorded laughs with laugh and
// tickle. Cuts as approved on the test page (tc-stage/poke-1215), the flustered one left out.
Object.assign(TUBE_ACTS, {
  pk_laugh: { clips: ['as_laugh_light_f_gesture'], from: 2.45, to: 5.1, fade: 0.18, out: 0.5, face: 'happy', gaze: 'you', emote: 'giggle', emoteAt: 0.35, dur: 2.65 },
  pk_tickle: { clips: ['as_laugh_big_f_gesture'], from: 2.2, to: 6.5, fade: 0.18, out: 0.6, face: 'happy', gaze: 'you', emote: 'giggle', emoteAt: 0.35, dur: 4.3 },
  pk_face: { clips: ['as_handsonface_shock_f_reaction'], from: 0.25, to: 2.9, fade: 0.12, out: 0.5, face: 'surprised', gaze: 'you', dur: 2.65 },
  pk_startle: { clips: ['as_shocked_stepback_f_reaction'], from: 0.3, to: 3.1, fade: 0.12, out: 0.6, face: 'surprised', gaze: 'you', dur: 2.8 },
  pk_no: { clips: ['as_shake_no_f_gesture'], from: 1.3, to: 4.1, fade: 0.2, out: 0.5, face: 'pout', faceK: 0.7, gaze: 'you', dur: 2.8 },
  pk_annoyed: { clips: ['as_annoyed_f_gesture'], from: 2.1, to: 4.6, fade: 0.2, out: 0.6, face: 'pout', faceK: 0.9, dur: 2.5 },
  pk_pat: { clips: ['as_sigh_idle_f'], from: 1.9, to: 4.5, fade: 0.3, out: 0.6, face: 'blissed', faceK: 1, dur: 2.6 },
});
const POKE_LEAD = 0.07;
function pokeClip(act, { pinOff = false } = {}) {
  const d = TUBE_ACTS[act].dur;
  const def = { seed: MOCAP_SEED, rate: 1, seconds: POKE_LEAD + d + 0.6, blinks: [], body: blinkBody, script: [{ t: 0, emotion: 'softSmile' }, { t: POKE_LEAD, act }] };
  if (pinOff) def.pin = (t) => 1 - env(t, POKE_LEAD, POKE_LEAD + d, 0.15, 0.3);
  return def;
}
export const POKES = ['pat', 'face', 'laugh', 'tickle', 'startle', 'no', 'annoyed'];
for (const k of POKES) MOCAP_PERFORMANCES['poke_' + k] = pokeClip('pk_' + k, { pinOff: k === 'startle' });
