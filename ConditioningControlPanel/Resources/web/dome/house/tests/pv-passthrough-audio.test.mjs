// Preview bug 44 (a tester, 12 Dec: "the audio in the dome has it's bit rate get chopped tremendously whenever you
// double tap the side of the headset to enter passthrough ... the issue immediately ends when passthrough is ended").
// The owner's pick (13 Dec, blind fix): every context the dome makes asks for the larger 'playback' buffer, and the
// silent hum's context is suspended while a Quest window or passthrough has the session (dome 'away'), woken on return.
// Nobody can hear here: these tests prove what the page asks for and what it suspends, never how it sounds.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createAudio } from '../../cut/core/audio.js';
import { createHum, HUM, HUM_LEVEL } from '../hum.js';
import { installHush } from '../hush.js';

const here = dirname(fileURLToPath(import.meta.url));
const domeDir = join(here, '..', '..');
const FPS = 72;
const DT = 1 / FPS;

function fakeAudio() {
  const nodeProto = { connect(d) { (this.outs || (this.outs = [])).push(d); return d; }, disconnect() { this.outs = []; } };
  const ctxProto = {};
  const param = (v) => ({ value: v, setTargetAtTime(x) { this.value = x; }, cancelScheduledValues() {}, setValueAtTime(x) { this.value = x; }, linearRampToValueAtTime(x) { this.value = x; } });
  const made = [];
  class Ctx {
    constructor(opts) {
      this.opts = opts; this.currentTime = 0; this.state = 'suspended'; this.level = 0; this.suspends = 0; this.resumes = 0;
      this.destination = Object.create(nodeProto); this.destination.context = this;
      made.push(this);
    }
    createGain() { const g = Object.create(nodeProto); g.context = this; g.gain = param(1); return g; }
    createOscillator() { const o = Object.create(nodeProto); o.context = this; o.frequency = param(440); o.start = () => {}; return o; }
    createDynamicsCompressor() { const c = Object.create(nodeProto); c.context = this; for (const k of ['threshold', 'knee', 'ratio', 'attack', 'release']) c[k] = param(0); return c; }
    createAnalyser() { const a = Object.create(nodeProto); a.context = this; a.fftSize = 2048; const ctx = this; a.getFloatTimeDomainData = (b) => { for (let i = 0; i < b.length; i++) b[i] = ctx.level * Math.sin(i * 0.3); }; return a; }
    resume() { this.resumes++; this.state = 'running'; return Promise.resolve(); }
    suspend() { this.suspends++; this.state = 'suspended'; return Promise.resolve(); }
    close() { this.state = 'closed'; }
  }
  Object.setPrototypeOf(Ctx.prototype, ctxProto);
  return { nodeProto, ctxProto, Ctx, made };
}
function fakeMediaProto() {
  const proto = { play() { this.paused = false; this.plays = (this.plays || 0) + 1; return Promise.resolve(); }, pause() { this.paused = true; this.pauses = (this.pauses || 0) + 1; } };
  Object.defineProperty(proto, 'volume', { configurable: true, enumerable: true, get() { return this._vol == null ? 1 : this._vol; }, set(v) { this._vol = v; } });
  Object.defineProperty(proto, 'playbackRate', { configurable: true, enumerable: true, get() { return this._rate == null ? 1 : this._rate; }, set(v) { this._rate = v; } });
  const make = () => { const el = Object.create(proto); el.paused = true; el.ended = false; el.muted = false; return el; };
  return { proto, make };
}
function setup() {
  const m = fakeMediaProto();
  const a = fakeAudio();
  const hush = installHush({ proto: m.proto, audioNode: a.nodeProto, audioCtx: a.ctxProto });
  const fns = { start: new Set(), end: new Set() };
  const xr = { presenting: false, on(n, f) { fns[n].add(f); return () => fns[n].delete(f); }, emit(n) { for (const f of fns[n]) f(); } };
  const awayFns = new Set();
  const dome = { surfacing: false, on(n, f) { if (n === 'away') awayFns.add(f); return () => awayFns.delete(f); }, away(on) { for (const f of awayFns) f({ away: on, state: on ? 'visible-blurred' : 'visible' }); } };
  const timers = [];
  const clock = { t: 0 };
  const hum = createHum({ hush, xr, house: { paused: false }, dome, AudioContextCtor: a.Ctx, setTimer: (fn, ms) => timers.push({ fn, ms }), now: () => clock.t * 1000 });
  const run = (s) => { for (let i = 0; i < Math.round(s * FPS); i++) { clock.t += DT; hum.frame(DT); } };
  return { m, a, hush, xr, dome, hum, timers, run };
}

// ---- the buffer every context asks for --------------------------------------------------------------------------------
test('the cut bus (Play, and the menu shots that share createAudio) asks for the playback buffer', () => {
  const a = fakeAudio();
  const bus = createAudio({ AudioContextCtor: a.Ctx });
  bus.resume();
  assert.equal(a.made.length, 1);
  assert.equal(a.made[0].opts.latencyHint, 'playback');
});

test('the hum asks for the playback buffer', () => {
  const s = setup();
  s.hum.resume();
  assert.equal(s.a.made[0].opts.latencyHint, 'playback');
  s.hush.dispose();
});

test('Drift\'s sound lane makes its context with the playback buffer, and no dome page asks for interactive any more', () => {
  const src = readFileSync(join(domeDir, 'sound', 'index.js'), 'utf8');
  assert.match(src, /new AC\(\{ latencyHint: 'playback' \}\)/);
  assert.doesNotMatch(src, /new AC\(\)/);
  const hits = [];
  const walk = (d) => {
    for (const n of readdirSync(d)) {
      const p = join(d, n);
      if (statSync(p).isDirectory()) { if (n !== 'tests' && n !== 'node_modules' && n !== 'vendor') walk(p); continue; }
      if (!/\.(js|mjs)$/.test(n)) continue;
      if (/latencyHint:\s*'interactive'/.test(readFileSync(p, 'utf8'))) hits.push(p);
    }
  };
  walk(domeDir);
  assert.deepEqual(hits, []);
});

// ---- the hum's context while passthrough has the session -------------------------------------------------------------
test('passthrough (dome away): the hum is cut at once and its context suspended; the return wakes it and it fades back', () => {
  const s = setup();
  s.xr.presenting = true;
  s.xr.emit('start');
  const humCtx = s.a.made[0];
  s.run(HUM.backS + 0.5);
  assert.equal(s.hum.stats().gain, HUM_LEVEL);
  // something else plays meanwhile: a video aloud, and another context (the cut bus) running
  const other = new s.a.Ctx({ latencyHint: 'playback' });
  other.resume();
  const video = s.m.make();
  video.play();
  s.dome.away(true);
  assert.equal(s.hum.stats().gain, 0, 'silent at once, on the short cut ramp');
  assert.equal(s.timers.length, 1, 'the suspend waits for the cut ramp');
  assert.ok(s.timers[0].ms >= HUM.cutS * 1000, 'after the ramp, never before it');
  s.timers[0].fn();
  assert.equal(humCtx.state, 'suspended', 'the hum\'s context sleeps while away');
  assert.equal(s.hum.stats().awaySuspends, 1);
  // nothing else is paused, restarted or suspended
  assert.equal(other.state, 'running');
  assert.equal(other.suspends, 0);
  assert.equal(video.paused, false);
  assert.equal(video.pauses || 0, 0);
  assert.equal(video.plays, 1);
  s.run(2);
  assert.equal(s.hum.stats().gain, 0, 'stays silent while away');
  // back to visible
  s.dome.away(false);
  assert.equal(humCtx.state, 'running', 'woken on return');
  assert.equal(s.hum.stats().awayResumes, 1);
  video.pause();
  s.run(HUM.quietS + HUM.backS + 0.2);
  assert.equal(s.hum.stats().gain, HUM_LEVEL, 'and it fades back the usual way');
  assert.equal(video.plays, 1, 'the video was never played again by the hum');
  assert.equal(other.suspends, 0);
  s.hush.dispose();
});

test('a return before the cut ramp ends leaves the context running; away off VR suspends nothing', () => {
  const s = setup();
  s.xr.presenting = true;
  s.xr.emit('start');
  const humCtx = s.a.made[0];
  s.run(1);
  s.dome.away(true);
  s.dome.away(false);
  for (const t of s.timers) t.fn();
  assert.equal(humCtx.state, 'running');
  assert.equal(s.hum.stats().awaySuspends, 0);
  // off VR: the page already suspends on 'end'; a late away changes nothing
  s.xr.presenting = false;
  s.xr.emit('end');
  for (const t of s.timers.splice(0)) t.fn();
  assert.equal(humCtx.state, 'suspended');
  s.dome.away(false);
  assert.equal(humCtx.state, 'suspended', 'never woken on the flat page');
  s.hush.dispose();
});
