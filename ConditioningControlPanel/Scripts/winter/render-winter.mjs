// Renders the winter sound set offline (brief handoff-1201/WINTER-BRIEF.md, lane 3 SOUNDS).
// Same recipes as the owner-approved mockup's WebAudio code (brushSnd, wind bed, crackle + rumble,
// bell / jingle), written out once as files so the app plays recorded files and synthesises nothing live.
// Deterministic (seeded noise): a rerun gives the same bytes.
//
//   node render-winter.mjs [outDir]      (default: this folder)
//
// Every file is normalised to a -1 dBFS peak; WinterSounds.cs sets the playback level in dB.
import { writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const OUT = process.argv[2] || dirname(fileURLToPath(import.meta.url));

// ---- tiny DSP kit ---------------------------------------------------------------------------
function rng(seed) {            // mulberry32
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6D2B79F5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

// RBJ cookbook biquad; coefficients can be recomputed per sample for sweeps.
class Biquad {
  constructor(type, sr) { this.type = type; this.sr = sr; this.x1 = this.x2 = this.y1 = this.y2 = 0; }
  set(f, q) {
    const w = 2 * Math.PI * Math.min(f, this.sr * 0.45) / this.sr, cs = Math.cos(w), al = Math.sin(w) / (2 * q);
    let b0, b1, b2;
    if (this.type === 'lowpass') { b0 = (1 - cs) / 2; b1 = 1 - cs; b2 = (1 - cs) / 2; }
    else { b0 = al; b1 = 0; b2 = -al; }                 // bandpass, constant 0 dB peak gain (WebAudio's)
    const a0 = 1 + al;
    this.b0 = b0 / a0; this.b1 = b1 / a0; this.b2 = b2 / a0; this.a1 = -2 * cs / a0; this.a2 = (1 - al) / a0;
    return this;
  }
  run(x) {
    const y = this.b0 * x + this.b1 * this.x1 + this.b2 * this.x2 - this.a1 * this.y1 - this.a2 * this.y2;
    this.x2 = this.x1; this.x1 = x; this.y2 = this.y1; this.y1 = y;
    return y;
  }
}

function normalise(chs, peakDb = -1) {
  let m = 0;
  for (const c of chs) for (const v of c) m = Math.max(m, Math.abs(v));
  const g = m > 0 ? Math.pow(10, peakDb / 20) / m : 1;
  for (const c of chs) for (let i = 0; i < c.length; i++) c[i] *= g;
  return chs;
}

// Equal-power crossfade of the tail onto the head: render L + X, return L samples that loop clean.
function loopify(c, L, X) {
  const out = new Float32Array(L);
  for (let i = 0; i < L; i++) out[i] = c[i];
  for (let i = 0; i < X; i++) {
    const p = (i / X) * Math.PI / 2;
    out[i] = c[i] * Math.sin(p) + c[L + i] * Math.cos(p);
  }
  return out;
}

function writeWav(name, chs, sr) {
  const n = chs[0].length, ch = chs.length, data = n * ch * 2;
  const b = Buffer.alloc(44 + data);
  b.write('RIFF', 0); b.writeUInt32LE(36 + data, 4); b.write('WAVE', 8);
  b.write('fmt ', 12); b.writeUInt32LE(16, 16); b.writeUInt16LE(1, 20); b.writeUInt16LE(ch, 22);
  b.writeUInt32LE(sr, 24); b.writeUInt32LE(sr * ch * 2, 28); b.writeUInt16LE(ch * 2, 32); b.writeUInt16LE(16, 34);
  b.write('data', 36); b.writeUInt32LE(data, 40);
  let o = 44;
  for (let i = 0; i < n; i++) for (let c = 0; c < ch; c++) {
    const v = Math.max(-1, Math.min(1, chs[c][i]));
    b.writeInt16LE(Math.round(v * 32767), o); o += 2;
  }
  writeFileSync(join(OUT, name), b);
  console.log(name, (n / sr).toFixed(3) + ' s', ch + ' ch', sr + ' Hz');
}

const SR = 44100;   // one-shots
const BED = 22050;  // beds (nothing above ~6 kHz in them)

// ---- snow brush: bandpass noise swept 3600 -> 900 Hz, 30 ms rise, gone by 0.34 s -----------
for (let v = 1; v <= 3; v++) {
  const r = rng(100 + v), len = Math.round(SR * 0.4), out = new Float32Array(len);
  const bp = new Biquad('bandpass', SR);
  const f0 = 3600 * (1 + (v - 2) * 0.08), f1 = 900 * (1 + (v - 2) * 0.1), sweep = 0.28 + (v - 2) * 0.03;
  for (let i = 0; i < len; i++) {
    const t = i / SR;
    const f = t < sweep ? f0 * Math.pow(f1 / f0, t / sweep) : f1;
    bp.set(f, 1.1);
    const g = t < 0.03 ? t / 0.03 : Math.max(0, Math.pow(1e-4, (t - 0.03) / 0.31));
    out[i] = bp.run(r() * 2 - 1) * g;
  }
  // 5 ms tail fade so the last sample is silence
  for (let i = 0; i < 220; i++) out[len - 1 - i] *= i / 220;
  writeWav(`brush_${v}.wav`, normalise([out]), SR);
}

// ---- bell (the mockup's bell(): four sine partials, 3 ms strike, short ring) ----------------
function bell(buf, start, base, vol, sr) {
  [1, 1.48, 2.02, 2.74].forEach((m, k) => {
    const f = base * m, dec = 0.25 + 0.25 / (k + 1), amp = vol / (k + 1);
    const n = Math.round(sr * 0.6);
    for (let i = 0; i < n && start + i < buf.length; i++) {
      const t = i / sr;
      const env = t < 0.003 ? t / 0.003 : Math.pow(1e-4, (t - 0.003) / dec);
      const tail = i > n - 220 ? (n - i) / 220 : 1;
      buf[start + i] += Math.sin(2 * Math.PI * f * t) * env * amp * tail;
    }
  });
}

for (let v = 1; v <= 3; v++) {
  const r = rng(200 + v), out = new Float32Array(Math.round(SR * 0.6));
  bell(out, 0, 2200 + r() * 500, 1, SR);
  writeWav(`chime_${v}.wav`, normalise([out]), SR);
}

// ---- jingle: five bells 45 ms apart with a little jitter (mockup jingle()), light stereo spread
{
  const r = rng(300), len = Math.round(SR * 1.0), L = new Float32Array(len), R = new Float32Array(len);
  for (let k = 0; k < 5; k++) {
    const start = Math.round(SR * (k * 0.045 + r() * 0.03)), base = 2200 + r() * 500;
    const one = new Float32Array(len);
    bell(one, start, base, 1, SR);
    const pan = (r() * 2 - 1) * 0.5, gl = Math.cos((pan + 1) * Math.PI / 4), gr = Math.sin((pan + 1) * Math.PI / 4);
    for (let i = 0; i < len; i++) { L[i] += one[i] * gl; R[i] += one[i] * gr; }
  }
  writeWav('jingle.wav', normalise([L, R]), SR);
}

// ---- wind bed: noise -> lowpass 520 -> bandpass 380 Q .6, centre swaying +-160 Hz ------------
// The sway is one cycle per loop (16 s, the mockup's .07 Hz rounded), so the loop point is clean.
{
  const Ls = 16, X = 2, pre = 2, L = Ls * BED, n = (Ls + X + pre) * BED, chs = [];
  for (let c = 0; c < 2; c++) {
    const r = rng(400 + c), lp = new Biquad('lowpass', BED).set(520, 0.7), bp = new Biquad('bandpass', BED);
    const raw = new Float32Array(n);
    for (let i = 0; i < n; i++) {
      const t = (i - pre * BED) / BED;
      bp.set(380 + 160 * Math.sin(2 * Math.PI * t / Ls + c * 0.6), 0.6);
      raw[i] = bp.run(lp.run(r() * 2 - 1));
    }
    chs.push(loopify(raw.subarray(pre * BED), L, X * BED));
  }
  writeWav('wind_bed.wav', normalise(chs), BED);
}

// ---- fireplace bed: a low rumble (lowpass 160) under crackle grains -------------------------
// Mockup ratios: rumble gain .03; crackles 6-16 a second, each 3-14 ms of bandpass noise
// (1.4-5.2 kHz, Q .8-3) at .02-.09 with a 20 ms decay. Grains are panned a little.
{
  const Ls = 20, X = 2, pre = 2, L = Ls * BED, n = (Ls + X + pre) * BED;
  const raw = [new Float32Array(n), new Float32Array(n)];
  for (let c = 0; c < 2; c++) {
    const r = rng(500 + c), lp = new Biquad('lowpass', BED).set(160, 0.7);
    for (let i = 0; i < n; i++) raw[c][i] = lp.run(r() * 2 - 1) * 0.03;
  }
  const r = rng(600);
  let t = 0;
  while (t < Ls + X + pre) {
    t += -Math.log(1 - r()) / (6 + r() * 10);
    const start = Math.round(t * BED), len = 0.003 + r() * 0.011, amp = 0.02 + r() * 0.07;
    const bp = new Biquad('bandpass', BED).set(1400 + r() * 3800, 0.8 + r() * 2.2);
    const pan = (r() * 2 - 1) * 0.6, gl = Math.cos((pan + 1) * Math.PI / 4), gr = Math.sin((pan + 1) * Math.PI / 4);
    const m = Math.round((len + 0.03) * BED);
    for (let i = 0; i < m && start + i < n; i++) {
      const tt = i / BED;
      const env = amp * Math.pow(1e-4 / amp, Math.min(1, tt / (len + 0.02)));
      const v = bp.run(r() * 2 - 1) * env;
      raw[0][start + i] += v * gl; raw[1][start + i] += v * gr;
    }
  }
  const chs = raw.map(c => loopify(c.subarray(pre * BED), L, X * BED));
  writeWav('fire_bed.wav', normalise(chs), BED);
}
