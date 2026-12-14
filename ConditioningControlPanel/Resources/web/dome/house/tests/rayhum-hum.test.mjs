// Lane RAYHUM (pass 16, the owner: "to check if audio works, we should put a super low hum tone in the background,
// removing it ducking it when other audios like the video start"): the hum's gain over time, stepped frame by frame.
// Nobody can hear: these numbers prove what the gain does, never that the hum sounds right.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createHum, createHumEnvelope, shape, HUM, HUM_LEVEL, HUM_PITCH } from '../hum.js';
import { installHush } from '../hush.js';

const FPS = 72;
const DT = 1 / FPS;

// ---- fakes: media elements, and Web Audio with oscillators, analysers and params that keep their schedule ----------
function fakeMediaProto() {
  const proto = {
    play() { this.paused = false; return Promise.resolve(); },
    pause() { this.paused = true; },
  };
  Object.defineProperty(proto, 'volume', { configurable: true, enumerable: true,
    get() { return this._vol == null ? 1 : this._vol; }, set(v) { this._vol = v; } });
  const make = () => { const el = Object.create(proto); el.paused = true; el.ended = false; el.muted = false; return el; };
  return { proto, make };
}
function fakeAudio() {
  const nodeProto = {
    connect(dest) { (this.outs || (this.outs = [])).push(dest); return dest; },
    disconnect() { this.outs = []; },
  };
  const ctxProto = {};
  const param = (v) => ({ value: v, events: [],
    setTargetAtTime(x, t, tau) { this.events.push(['target', x, t, tau]); this.value = x; },
    cancelScheduledValues(t) { this.events.push(['cancel', t]); },
    setValueAtTime(x, t) { this.events.push(['set', x, t]); this.value = x; },
    linearRampToValueAtTime(x, t) { this.events.push(['ramp', x, t]); this.value = x; } });
  const made = [];
  class Ctx {
    constructor(opts) {
      this.opts = opts; this.currentTime = 0; this.state = 'suspended'; this.level = 0;
      this.destination = Object.create(nodeProto); this.destination.context = this;
      this.oscs = []; made.push(this);
    }
    createGain() { const g = Object.create(nodeProto); g.context = this; g.gain = param(1); return g; }
    createOscillator() { const o = Object.create(nodeProto); o.context = this; o.type = 'sine'; o.frequency = param(440); o.start = () => { o.started = true; }; this.oscs.push(o); return o; }
    createAnalyser() {
      const a = Object.create(nodeProto); a.context = this; a.fftSize = 2048;
      const ctx = this;
      a.getFloatTimeDomainData = (buf) => { for (let i = 0; i < buf.length; i++) buf[i] = ctx.level * Math.sin(i * 0.3); };
      return a;
    }
    resume() { this.state = 'running'; return Promise.resolve(); }
    suspend() { this.state = 'suspended'; return Promise.resolve(); }
    close() { this.state = 'closed'; }
  }
  Object.setPrototypeOf(Ctx.prototype, ctxProto);
  return { nodeProto, ctxProto, Ctx, made };
}
function fakeWorld() {
  const fns = { start: new Set(), end: new Set() };
  const xr = { presenting: false, on(n, f) { fns[n].add(f); return () => fns[n].delete(f); }, emit(n) { for (const f of fns[n]) f(); } };
  const house = { paused: false };
  const away = new Set();
  const dome = { surfacing: false, on(n, f) { if (n === 'away') away.add(f); return () => away.delete(f); }, away(on) { for (const f of away) f({ away: on }); } };
  return { xr, house, dome };
}
/** Run the hum for s seconds at FPS; sample its gain every `every` s: [[t, gain], ...]. */
function run(hum, clock, s, every = 0.25) {
  const out = [];
  const n = Math.round(s * FPS);
  for (let i = 0; i < n; i++) {
    clock.t += DT;
    hum.frame(DT);
    if (Math.abs(clock.t / every - Math.round(clock.t / every)) < DT / every / 2) out.push([+clock.t.toFixed(2), hum.stats().gain]);
  }
  return out;
}
const at = (rows, t) => rows.reduce((b, r) => (Math.abs(r[0] - t) < Math.abs(b[0] - t) ? r : b))[1];

// ---- the envelope ------------------------------------------------------------------------------------------------
test('the level and the pitch are one number each, at the top of the file, and quiet', () => {
  assert.equal(HUM_LEVEL, 0.025, 'about -32 dBFS at the loudest');
  assert.equal(HUM_PITCH, 110);
  assert.ok(HUM_LEVEL <= 0.05, 'a very low level');
  assert.equal(HUM.duckS, 1, 'a slow fade, about a second');
  assert.ok(HUM.backS > HUM.duckS, 'it comes back slower than it goes');
});

test('the envelope: up over backS from silence, down over duckS when another sound plays, back only after quietS', () => {
  const e = createHumEnvelope();
  let t = 0;
  const step = (s, o) => { for (let i = 0; i < Math.round(s * FPS); i++) { e.step(DT, o); t += DT; } return e.gain; };
  assert.ok(Math.abs(step(1.5, { on: true }) - shape(1.5 / HUM.backS)) < 0.02, 'the first session: rising from the doors at once');
  assert.equal(step(2, { on: true }), 1, 'full after backS');
  const g = [];
  for (let i = 0; i < FPS * 1.2; i++) { e.step(DT, { on: true, others: true }); g.push(e.gain); }
  assert.ok(g[Math.round(FPS * 0.25)] > 0.7, 'a slow fade, not a cut: still most of the level after a quarter second');
  assert.ok(g[Math.round(FPS * 0.5)] < 0.6 && g[Math.round(FPS * 0.5)] > 0.4, 'half way at half a second');
  assert.equal(g[FPS], 0, 'silent after a second');
  assert.equal(step(HUM.quietS - 0.05, { on: true, others: false }), 0, 'held silent while everything else has been quiet less than quietS');
  step(0.1, { on: true });
  assert.ok(e.gain > 0 && e.gain < 0.01, 'then it begins to come back');
  assert.equal(step(HUM.backS, { on: true }), 1);
  e.cut();
  assert.equal(e.gain, 0, 'cut: silent at once');
});

// ---- the hum in a page: the hush, the session, the room, the stop -------------------------------------------------
function setup() {
  const m = fakeMediaProto();
  const a = fakeAudio();
  const hush = installHush({ proto: m.proto, audioNode: a.nodeProto, audioCtx: a.ctxProto });
  const w = fakeWorld();
  const timers = [];
  const clock = { t: 0 };
  const hum = createHum({ hush, xr: w.xr, house: w.house, dome: w.dome, AudioContextCtor: a.Ctx, setTimer: (fn, ms) => timers.push({ fn, ms }), now: () => clock.t * 1000 });
  return { m, a, hush, ...w, hum, timers, clock };
}

test('the graph: a low sine at HUM_PITCH, an octave above it, one slow swell, through the hush to the speakers', () => {
  const s = setup();
  assert.equal(s.a.made.length, 0, 'no context before a gesture or a session');
  s.hum.resume();
  const ctx = s.a.made[0];
  assert.equal(ctx.state, 'running');
  const f = ctx.oscs.map((o) => o.frequency.value).sort((x, y) => x - y);
  assert.deepEqual(f, [1 / HUM.swellS, HUM_PITCH, HUM_PITCH * 2]);
  assert.ok(ctx.oscs.every((o) => o.type === 'sine' && o.started), 'sines only: no noise, no buzz');
  const st = s.hum.stats();
  assert.equal(st.gain, 0, 'silent on the flat page');
  // the hum's output reaches the destination through the hush's duck gain for its context (the pause holds it too)
  assert.equal(s.hush.stats().contexts, 1, 'the hush hung a duck gain in front of the hum\'s destination');
  s.hush.dispose();
});

test('gain over time: rises on the doors, ducks to silence within about a second when a video plays, comes back slowly', () => {
  const s = setup();
  s.xr.presenting = true;
  s.xr.emit('start');
  const ctx = s.a.made[0];
  assert.equal(ctx.state, 'running');
  const doors = run(s.hum, s.clock, 4);
  assert.ok(at(doors, 1) > 0 && at(doors, 1) < HUM_LEVEL, 'rising');
  assert.equal(at(doors, 3.5), HUM_LEVEL, 'full on the doors after backS');
  // a session's video starts: an element that plays aloud
  const video = s.m.make();
  video.play();
  const duck = run(s.hum, s.clock, 3);
  const g = (dt) => at(duck, +(4 + dt).toFixed(2));
  assert.ok(g(0.25) > HUM_LEVEL * 0.7, 'a slow fade: most of it still there a quarter second in');
  assert.ok(g(0.5) < HUM_LEVEL * 0.6, 'half way down at half a second');
  assert.equal(g(1.0), 0, 'silent one second after the video started');
  assert.equal(g(3), 0, 'and stays silent while it plays');
  assert.equal(s.hum.stats().others.playing, 1);
  // the video stops: quietS of silence, then back over backS
  video.pause();
  const back = run(s.hum, s.clock, 5);
  const b = (dt) => at(back, +(7 + dt).toFixed(2));
  assert.equal(b(1.25), 0, 'still silent before quietS');
  assert.ok(b(2.5) > 0 && b(2.5) < HUM_LEVEL * 0.5, 'coming back slowly');
  assert.equal(b(4.75), HUM_LEVEL, 'full again');
  // the table the handback quotes: one sample a quarter second across the whole run
  const table = [...doors, ...duck, ...back].filter((r) => (r[0] * 4) % 2 === 0);
  console.log('hum gain over time (s, gain): ' + table.map((r) => r[0] + ':' + r[1]).join(' '));
  s.hush.dispose();
});

test('a muted element (a wall clip) never ducks the hum; a loud Web Audio sound in another context does; the hum\'s own context never counts', () => {
  const s = setup();
  s.xr.presenting = true;
  s.xr.emit('start');
  const humCtx = s.a.made[0];
  humCtx.level = 0.5;   // the hum's own meter reads loud: left out
  const clip = s.m.make();
  clip.muted = true;
  clip.play();
  run(s.hum, s.clock, 4);
  assert.equal(s.hum.stats().gain, HUM_LEVEL, 'a muted clip and the hum\'s own sound leave it at full');
  // a menu sound in another context (the cut game's bus), louder than otherRms
  const other = new s.a.Ctx();
  other.resume();
  const g = other.createGain();
  g.connect(other.destination);   // through the hush: a duck gain and a meter hang on it
  other.level = HUM.otherRms * 3;
  run(s.hum, s.clock, 1.1);
  assert.equal(s.hum.stats().gain, 0, 'ducked under the other context\'s sound');
  other.level = HUM.otherRms * 0.5;   // below the line: as quiet
  run(s.hum, s.clock, HUM.quietS + HUM.backS + 0.1);
  assert.equal(s.hum.stats().gain, HUM_LEVEL);
  other.level = 1;
  other.suspend();   // a suspended context's meter holds a stale buffer: never read
  run(s.hum, s.clock, 1);
  assert.equal(s.hum.stats().gain, HUM_LEVEL);
  s.hush.dispose();
});

test('the room held, a Quest window, the stop and leaving VR', () => {
  const s = setup();
  s.xr.presenting = true;
  s.xr.emit('start');
  run(s.hum, s.clock, 4);
  assert.equal(s.hum.stats().gain, HUM_LEVEL);
  s.house.paused = true;
  run(s.hum, s.clock, 1.05);
  assert.equal(s.hum.stats().gain, 0, 'the room held (a card, the options): down within a second');
  s.house.paused = false;
  run(s.hum, s.clock, HUM.quietS + HUM.backS + 0.1);
  assert.equal(s.hum.stats().gain, HUM_LEVEL, 'back once resumed and quiet');
  s.dome.away(true);
  run(s.hum, s.clock, 1.05);
  assert.equal(s.hum.stats().gain, 0, 'a Quest window over the dome');
  s.dome.away(false);
  for (const t of s.timers.splice(0)) t.fn();   // preview bug 44: the away suspend timer (back already: it does nothing)
  assert.equal(s.a.made[0].state, 'running');
  run(s.hum, s.clock, HUM.quietS + HUM.backS + 0.1);
  // the CCP app's stop (panic): silent at once, on a short ramp
  s.hum.stop();
  const ctx = s.a.made[0];
  assert.equal(s.hum.stats().gain, 0);
  assert.equal(s.hum.stats().u, 0);
  // leaving VR: cut, then the context suspended
  run(s.hum, s.clock, HUM.quietS + HUM.backS + 0.1);
  assert.equal(s.hum.stats().gain, HUM_LEVEL);
  s.xr.presenting = false;
  s.xr.emit('end');
  assert.equal(s.hum.stats().gain, 0, 'gone at once');
  assert.equal(s.timers.length, 1);
  s.timers[0].fn();
  assert.equal(ctx.state, 'suspended', 'the context sleeps off VR');
  run(s.hum, s.clock, 4);
  assert.equal(s.hum.stats().gain, 0, 'nothing on the flat page');
  s.xr.presenting = true;
  s.xr.emit('start');
  assert.equal(ctx.state, 'running', 'the next session wakes it');
  s.hum.dispose();
  assert.equal(ctx.state, 'closed');
  s.hush.dispose();
});

test('the fades run on real time: slow frames with a capped dt never stretch the duck', () => {
  const s = setup();
  s.xr.presenting = true;
  s.xr.emit('start');
  run(s.hum, s.clock, 4);
  assert.equal(s.hum.stats().gain, HUM_LEVEL);
  const video = s.m.make();
  video.play();
  // ten frames a second, each handed the page's capped 0.05 s (core/boot.js caps dt), for one real second
  for (let i = 0; i < 10; i++) { s.clock.t += 0.1; s.hum.frame(0.05); }
  assert.equal(s.hum.stats().gain, 0, 'silent one real second after the video started');
  s.hush.dispose();
});
