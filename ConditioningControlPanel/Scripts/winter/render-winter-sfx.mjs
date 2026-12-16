/**
 * The winter sound set, second design (handoff-1201/WINTER-SFX-DESIGN.md). Twelve one-shots, no beds:
 *   snow_puff_1..4   ElevenLabs sound effects takes, trimmed to the onset, 150 Hz - 8 kHz, 240 ms
 *   snow_slump_1..3  ElevenLabs takes, 120 Hz - 8 kHz, 440 ms, thud at the start
 *   bauble_pop_1..3  CCP's own Pop.mp3 / Pop2 / Pop3 + a real glass tink (Kenney CC0) tuned to A6, C#7, E7,
 *                    6 dB under the pop, + glitter grains cut from Kenney glass tinks 14 dB under; levelled
 *                    under POP_REF like every other bubble skin pop (Scripts/render-bubble-pops.mjs)
 *   gift_open        ElevenLabs paper tear, Pop3.mp3 at 350 ms, one real sleigh bell shake (Freesound CC0)
 *                    from 380 ms, silent by 1.3 s
 *   tink             the tink layer of bauble_pop_1 alone (unmute answer), 300 ms
 *
 * Nothing here synthesises a sound: every layer is a recording or a pre-rendered generation, cut, filtered,
 * resampled and mixed. Sources and licences: Resources/sounds/winter/CREDITS.txt.
 *
 * Run (ffmpeg on PATH, one decode at a time):
 *   node render-winter-sfx.mjs --src C:/wt-winter/sfx-src --pops <dir with Pop.mp3, Pop2.mp3, Pop3.mp3> --out <Resources/sounds/winter>
 * The pops live in LFS: in a filter-off tree pass the folder of a checkout that has the real bytes.
 * Same inputs, same bytes.
 */
import { execFileSync } from 'node:child_process';
import { writeFileSync, mkdirSync } from 'node:fs';
import { join } from 'node:path';

const SR = 44100;
const arg = n => { const i = process.argv.indexOf('--' + n); return i > 0 ? process.argv[i + 1] : null; };
const SRC = arg('src'), POPS = arg('pops'), OUT = arg('out');
if (!SRC || !POPS || !OUT) { console.error('usage: --src <dir> --pops <dir> --out <dir>'); process.exit(1); }

/** POP_REF from render-bubble-pops.mjs: Pop.mp3 decoded, peak / loudest 50 ms / loudest 400 ms in dBFS. */
const POP_REF = { peakDb: -3.33, st50Db: -12.73, m400Db: -21.75 };
const UNDER_PEAK_DB = 1, UNDER_DB = 1;
const FILE_PEAK_DB = -1;   // every non-bauble file peaks here; the mixer sets the level

const ms = v => Math.round(v * SR / 1000);
const dbToLin = d => 10 ** (d / 20);
const linToDb = v => 20 * Math.log10(Math.max(v, 1e-9));

function decode(path, af = null) {
  const a = ['-v', 'error', '-i', path];
  if (af) a.push('-af', af);
  a.push('-ac', '1', '-ar', String(SR), '-f', 'f32le', '-');
  const b = execFileSync('ffmpeg', a, { maxBuffer: 1 << 28 });
  return Float32Array.from(new Float32Array(b.buffer, b.byteOffset, b.length / 4));
}

function peakOf(x) { let p = 0; for (const v of x) p = Math.max(p, Math.abs(v)); return p; }
function onsetOf(x, rel = 0.1) { const p = peakOf(x) * rel; let i = 0; while (i < x.length && Math.abs(x[i]) < p) i++; return i; }
function scale(x, g) { for (let i = 0; i < x.length; i++) x[i] *= g; return x; }
function slice(x, start, len) { const y = new Float32Array(len); for (let i = 0; i < len; i++) { const j = start + i; y[i] = j >= 0 && j < x.length ? x[j] : 0; } return y; }
function fadeIn(x, n) { for (let i = 0; i < Math.min(n, x.length); i++) x[i] *= 0.5 - 0.5 * Math.cos(Math.PI * i / n); return x; }
/** Cosine fade from `from` to the end, reaching true zero on the last sample. */
function fadeOutFrom(x, from) {
  const n = x.length - from;
  for (let i = 0; i < n; i++) x[from + i] *= 0.5 + 0.5 * Math.cos(Math.PI * Math.min(1, (i + 1) / n));
  x[x.length - 1] = 0;
  return x;
}
function mixInto(dst, src, at, gain = 1) { for (let i = 0; i < src.length; i++) { const j = at + i; if (j >= 0 && j < dst.length) dst[j] += src[i] * gain; } }
function normPeak(x, db = FILE_PEAK_DB) { return scale(x, dbToLin(db) / Math.max(peakOf(x), 1e-9)); }

/** Strongest partial in Hz over the first 200 ms (Hann window, parabolic peak). */
function mainPartial(x) {
  const seg = slice(x, onsetOf(x), ms(200));
  let n = 1; while (n < seg.length) n <<= 1; n <<= 2;
  const re = new Float64Array(n), im = new Float64Array(n);
  for (let i = 0; i < seg.length; i++) re[i] = seg[i] * (0.5 - 0.5 * Math.cos(2 * Math.PI * i / (seg.length - 1)));
  for (let i = 1, j = 0; i < n; i++) { let b = n >> 1; for (; j & b; b >>= 1) j ^= b; j ^= b; if (i < j) { [re[i], re[j]] = [re[j], re[i]]; } }
  for (let len = 2; len <= n; len <<= 1) {
    const a = -2 * Math.PI / len, wr = Math.cos(a), wi = Math.sin(a);
    for (let i = 0; i < n; i += len) { let cr = 1, ci = 0; for (let k = 0; k < len / 2; k++) {
      const p = i + k, q = p + len / 2, vr = re[q] * cr - im[q] * ci, vi = re[q] * ci + im[q] * cr;
      re[q] = re[p] - vr; im[q] = im[p] - vi; re[p] += vr; im[p] += vi; const t = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = t; } }
  }
  const hz = SR / n; let best = 0, bi = 0;
  for (let i = Math.floor(300 / hz); i < n / 2 - 1; i++) { const m = Math.hypot(re[i], im[i]); if (m > best) { best = m; bi = i; } }
  const m0 = Math.hypot(re[bi - 1], im[bi - 1]), m2 = Math.hypot(re[bi + 1], im[bi + 1]);
  const d = 0.5 * (m0 - m2) / (m0 - 2 * best + m2);
  return (bi + d) * hz;
}

function loudest(x, sec) {
  const win = ms(sec * 1000), hop = ms(5); let best = 0;
  for (let s = 0; s === 0 || s + win <= x.length; s += hop) { let e = 0; for (let i = s; i < Math.min(x.length, s + win); i++) e += x[i] * x[i]; best = Math.max(best, Math.sqrt(e / win)); }
  return best;
}
function underPopRef(x) {
  const s = { peakDb: linToDb(peakOf(x)), st50Db: linToDb(loudest(x, 0.05)), m400Db: linToDb(loudest(x, 0.4)) };
  const g = Math.min(POP_REF.peakDb - UNDER_PEAK_DB - s.peakDb, POP_REF.st50Db - UNDER_DB - s.st50Db, POP_REF.m400Db - UNDER_DB - s.m400Db);
  return scale(x, dbToLin(g));
}

function wav(x) {
  const data = Buffer.alloc(x.length * 2);
  for (let i = 0; i < x.length; i++) data.writeInt16LE(Math.round(Math.max(-1, Math.min(1, x[i])) * 32767), i * 2);
  const h = Buffer.alloc(44);
  h.write('RIFF', 0); h.writeUInt32LE(36 + data.length, 4); h.write('WAVE', 8); h.write('fmt ', 12); h.writeUInt32LE(16, 16);
  h.writeUInt16LE(1, 20); h.writeUInt16LE(1, 22); h.writeUInt32LE(SR, 24); h.writeUInt32LE(SR * 2, 28); h.writeUInt16LE(2, 32);
  h.writeUInt16LE(16, 34); h.write('data', 36); h.writeUInt32LE(data.length, 40);
  return Buffer.concat([h, data]);
}

const out = {};
const put = (name, x) => { out[name] = x; };

// ---- snow: trim to the onset (3 ms early, 3 ms fade in), cut, fade the tail to true silence -------------
const PUFFS = ['puff_a', 'puff_b', 'puff_c', 'puff_d'];
PUFFS.forEach((n, i) => {
  const x = decode(join(SRC, 'el', n + '.mp3'), 'highpass=f=150:p=2,lowpass=f=8000:p=2');
  const y = slice(x, onsetOf(x) - ms(3), ms(240));
  fadeIn(y, ms(3)); fadeOutFrom(y, ms(130));
  put(`snow_puff_${i + 1}`, normPeak(y));
});
// slump_c from the first pass (the one take with a clear thud), slump2_b and slump2_d from the one retry.
const SLUMPS = ['slump_c', 'slump2_b', 'slump2_d'];
SLUMPS.forEach((n, i) => {
  const x = decode(join(SRC, 'el', n + '.mp3'), 'highpass=f=120:p=2,lowpass=f=8000:p=2');
  const y = slice(x, onsetOf(x) - ms(3), ms(440));
  fadeIn(y, ms(3)); fadeOutFrom(y, ms(280));
  put(`snow_slump_${i + 1}`, normPeak(y));
});

// ---- glass: Kenney glass_001 tuned by resampling so its main partial lands on the chord tone -------------
const glassPath = join(SRC, 'kenney', 'interface-sounds', 'Audio', 'glass_001.ogg');
const f0 = mainPartial(decode(glassPath));
const TONES = [1760, 2217.46, 2637.02];   // A6, C#7, E7
function tinkAt(hz) {
  const r = hz / f0;
  const x = decode(glassPath, `highpass=f=900:p=2,asetrate=${Math.round(SR * r)},aresample=${SR}`);
  const y = slice(x, onsetOf(x, 0.05) - ms(1), ms(300));
  fadeIn(y, ms(1)); fadeOutFrom(y, ms(220));   // a real tink rings longer: decayed by 300 ms on purpose
  return y;
}
const tinks = TONES.map(tinkAt);

// Glitter: the first few ms of three short Kenney glass tinks, an octave up, scattered over 120 ms.
const grainSrc = ['glass_002', 'glass_005', 'glass_006'].map(n => {
  const x = decode(join(SRC, 'kenney', 'interface-sounds', 'Audio', n + '.ogg'), `highpass=f=3000:p=2,asetrate=${SR * 2},aresample=${SR},lowpass=f=12000`);
  const g = slice(x, onsetOf(x, 0.05), ms(22)); fadeIn(g, ms(1)); fadeOutFrom(g, ms(4));
  return normPeak(g, 0);
});
function glitter(seed) {
  let a = seed >>> 0;
  const rnd = () => { a = (a + 0x6D2B79F5) | 0; let t = Math.imul(a ^ (a >>> 15), 1 | a); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  const y = new Float32Array(ms(150));
  for (let k = 0; k < 9; k++) {
    const t = rnd() * 0.12, g = 0.35 + 0.65 * rnd() * (1 - t / 0.14);
    mixInto(y, grainSrc[Math.floor(rnd() * grainSrc.length)], ms(t * 1000), g);
  }
  return normPeak(y, 0);
}

// ---- bauble pops: CCP pop body, tink 15 ms later 6 dB under, glitter 8 dB under the tink ------------------
const POP_FILES = ['Pop.mp3', 'Pop2.mp3', 'Pop3.mp3'];
const pops = POP_FILES.map(f => { const x = decode(join(POPS, f)); const y = slice(x, onsetOf(x, 0.02) - ms(2), x.length); fadeIn(y, ms(2)); return y; });
for (let i = 0; i < 3; i++) {
  const pop = pops[i], pp = peakOf(pop);
  const y = new Float32Array(ms(380));
  mixInto(y, pop, 0);
  mixInto(y, tinks[i], ms(15), pp * dbToLin(-6) / peakOf(tinks[i]));
  mixInto(y, glitter(0xBA0B1E + i), ms(18), pp * dbToLin(-14));
  fadeOutFrom(y, ms(300));
  put(`bauble_pop_${i + 1}`, underPopRef(y));
}
put('tink', normPeak(Float32Array.from(tinks[0])));

// ---- the gift: paper 0-350 ms, the lid (Pop3) at 350 ms, one soft bell shake 380-1100 ms, silence by 1.3 s -
{
  const paper = decode(join(SRC, 'el', 'paper_d.mp3'), 'highpass=f=150:p=2,lowpass=f=9000:p=2');
  // paper_d: small ribbon sounds, then the tear from about 370 ms to 740 ms. Keep the tear.
  const tear = slice(paper, ms(365), ms(350)); fadeIn(tear, ms(4)); fadeOutFrom(tear, ms(290));
  const bells = decode(join(SRC, 'fs', 'bells_877659.mp3'), 'highpass=f=300:p=2,lowpass=f=6000:p=2');
  // The recording's last shake starts at about 2.65 s and rings out to 3.4 s: one shake, natural decay.
  const shake = slice(bells, ms(2650), ms(720)); fadeIn(shake, ms(30)); fadeOutFrom(shake, ms(380));
  const lid = pops[2];
  const y = new Float32Array(ms(1300));
  const ref = peakOf(lid);
  mixInto(y, tear, 0, ref * dbToLin(-3) / peakOf(tear));
  mixInto(y, lid, ms(350));
  mixInto(y, shake, ms(380), ref * dbToLin(-9) / peakOf(shake));
  fadeOutFrom(y, ms(1150));
  put('gift_open', normPeak(y));
}

mkdirSync(OUT, { recursive: true });
console.log(`glass_001 main partial ${f0.toFixed(1)} Hz`);
for (const [name, x] of Object.entries(out)) {
  writeFileSync(join(OUT, name + '.wav'), wav(x));
  console.log(`${name.padEnd(14)} ${(x.length / SR * 1000).toFixed(0).padStart(5)} ms  peak ${linToDb(peakOf(x)).toFixed(1)} dBFS`);
}
