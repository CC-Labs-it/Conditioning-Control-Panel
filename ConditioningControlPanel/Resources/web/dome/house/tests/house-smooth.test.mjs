// Lane SMOOTH (owner 2026-12-10: the pause "feels like a jumpscare", and "when the card popped up ... the lasers got
// stuck too"): the pause clock (house/still.js) slows the room to a stop and brings it back, the hush (house/hush.js)
// ducks the sound and slows the video pictures and gives back exactly what the lanes and the player set, the mode
// scope hands the lanes dt x the room's speed, and the pointer keeper shows the session's own rays while the room is
// held.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createPauseClock, createPointerKeeper, rampAt, duckOf, videoRateOf, POINTER_DRAWINGS, LINE_ORDER } from '../still.js';
import { ORDER } from '../help/hud.js';
import { installHush } from '../hush.js';
import { createScope } from '../scope.js';
import { createHouse, PAUSE } from '../contract.js';
import { fakeXr } from './fakes.mjs';

// ---- fakes -----------------------------------------------------------------------------------------------------
function fakeMediaProto() {
  const proto = {
    play() { this.paused = false; this.plays = (this.plays || 0) + 1; return Promise.resolve(); },
    pause() { this.paused = true; this.pauses = (this.pauses || 0) + 1; },
  };
  Object.defineProperty(proto, 'volume', { configurable: true, enumerable: true,
    get() { return this._vol == null ? 1 : this._vol; },
    set(v) { if (!(v >= 0 && v <= 1)) throw new RangeError('IndexSizeError'); this._vol = v; this.volSets = (this.volSets || 0) + 1; } });
  Object.defineProperty(proto, 'playbackRate', { configurable: true, enumerable: true,
    get() { return this._rate == null ? 1 : this._rate; },
    set(v) { if (!(v >= 0.0625 && v <= 16)) throw new RangeError('NotSupportedError'); this._rate = v; } });
  const make = () => { const el = Object.create(proto); el.paused = true; el.ended = false; el.currentTime = 0; return el; };
  return { proto, make };
}
function fakeAudio() {
  const nodeProto = {
    connect(dest) { (this.outs || (this.outs = [])).push(dest); return dest; },
    disconnect(dest) { if (dest === undefined) { this.outs = []; return; } const i = (this.outs || []).indexOf(dest); if (i < 0) throw new Error('InvalidAccessError'); this.outs.splice(i, 1); },
  };
  const ctxProto = { createMediaElementSource(el) { const n = Object.create(nodeProto); n.context = this; n.el = el; return n; } };
  const makeCtx = () => {
    const ctx = Object.create(ctxProto);
    ctx.currentTime = 0;
    ctx.destination = Object.create(nodeProto); ctx.destination.context = ctx;
    ctx.createGain = () => {
      const g = Object.create(nodeProto); g.context = ctx;
      g.gain = { value: 1, events: [],
        setTargetAtTime(v, t, tau) { this.events.push(['target', v, t, tau]); this.value = v; },   // the fake lands at once
        cancelScheduledValues(t) { this.events.push(['cancel', t]); },
        setValueAtTime(v, t) { this.events.push(['set', v, t]); this.value = v; } };
      return g;
    };
    return ctx;
  };
  return { nodeProto, ctxProto, makeCtx };
}
function clockAt() { const c = { ms: 0, now: () => c.ms, step(s) { c.ms += s * 1000; } }; return c; }
const timers = () => { const list = []; return { list, set: (fn, ms) => { list.push({ fn, ms }); return list.length; }, clear: () => {} }; };

// ---- the maths ---------------------------------------------------------------------------------------------------
test('the ramp eases from where the room is to where it goes, the sound is gone before the room stops, a picture slows to half', () => {
  assert.equal(rampAt(1, 0, 1, 0), 1);
  assert.equal(rampAt(1, 0, 1, 1), 0);
  assert.equal(rampAt(1, 0, 1, 2), 0);
  assert.equal(rampAt(0, 1, 0, 0), 1, 'no time: there at once');
  let prev = 1;
  for (let s = 0.05; s <= 1; s += 0.05) { const r = rampAt(1, 0, 1, s); assert.ok(r <= prev + 1e-12, 'never speeds up on the way down'); prev = r; }
  assert.ok(Math.abs(rampAt(1, 0, 1, 0.5) - 0.5) < 1e-9, 'half way at half time');
  assert.ok(rampAt(1, 0, 1, 0.1) > 0.95, 'it eases out: the first tenth barely slows');
  assert.equal(duckOf(1), 1);
  assert.equal(duckOf(0), 0);
  assert.equal(duckOf(PAUSE.quietAt), 0, 'silent a little before the room stops');
  assert.ok(duckOf(0.5) > 0.3 && duckOf(0.5) < 0.7);
  assert.equal(videoRateOf(1), 1);
  assert.equal(videoRateOf(0), PAUSE.videoFloor);
  assert.ok(PAUSE.slowS >= 0.6 && PAUSE.slowS <= 1.5 && PAUSE.wakeS >= 0.6 && PAUSE.wakeS <= 1.5, 'about a second each way');
});

// ---- the clock ---------------------------------------------------------------------------------------------------
test('a pausable pauses only once the room stands still, and resumes at once on the resume edge', () => {
  const c = clockAt(); const tm = timers();
  const house = createHouse();
  const clock = createPauseClock({ house, now: c.now, setTimer: tm.set, clearTimer: tm.clear });
  const add0 = house.addPausable; house.addPausable = (p) => add0(clock.wrap(p));
  const log = [];
  house.addPausable({ pause: () => log.push('pause'), resume: () => log.push('resume') });
  clock.frame();
  house.pause('card');
  assert.equal(house.paused, true, 'the house is paused at the edge: a card takes a press at once');
  assert.deepEqual(log, [], 'nothing stops at the edge');
  c.step(0.5); clock.frame();
  assert.ok(clock.rate() > 0.4 && clock.rate() < 0.6);
  assert.deepEqual(log, []);
  c.step(0.5); clock.frame();
  assert.equal(clock.rate(), 0);
  assert.deepEqual(log, ['pause'], 'paused once still');
  house.resume('card');
  assert.deepEqual(log, ['pause', 'resume'], 'resumed at the edge, before the room speeds up');
  assert.equal(clock.rate(), 0, 'it starts from still');
  c.step(PAUSE.wakeS / 2); assert.ok(clock.rate() > 0.4 && clock.rate() < 0.6);
  c.step(PAUSE.wakeS / 2); assert.equal(clock.rate(), 1);
});

test('a card closed while the room is still slowing drops the pause it owed and turns back from where the room is', () => {
  const c = clockAt(); const tm = timers();
  const house = createHouse();
  const clock = createPauseClock({ house, now: c.now, setTimer: tm.set, clearTimer: tm.clear });
  const add0 = house.addPausable; house.addPausable = (p) => add0(clock.wrap(p));
  const log = [];
  house.addPausable({ pause: () => log.push('pause'), resume: () => log.push('resume') });
  house.pause('card');
  c.step(0.3); clock.frame();
  const at = clock.rate();
  house.resume('card');
  assert.deepEqual(log, [], 'no pause ran, so no resume runs');
  assert.ok(Math.abs(clock.rate() - at) < 1e-9, 'no jump on the reversal');
  c.step(PAUSE.wakeS); clock.frame();
  assert.equal(clock.rate(), 1);
  assert.equal(clock.stats().dropped, 1);
});

test('the holders still count: the options opened over a card keep the room still with no second ramp', () => {
  const c = clockAt(); const tm = timers();
  const house = createHouse();
  const clock = createPauseClock({ house, now: c.now, setTimer: tm.set, clearTimer: tm.clear });
  house.pause('card');
  c.step(2); clock.frame();
  house.pause('options'); house.resume('card');
  assert.equal(clock.rate(), 0);
  assert.equal(clock.stats().pauses, 1);
  assert.equal(clock.stats().resumes, 0);
});

test('with no frame coming (a hidden page) the timer still pauses the media once the ramp is over', () => {
  const c = clockAt(); const tm = timers();
  const house = createHouse();
  const clock = createPauseClock({ house, now: c.now, setTimer: tm.set, clearTimer: tm.clear });
  const add0 = house.addPausable; house.addPausable = (p) => add0(clock.wrap(p));
  let paused = 0;
  house.addPausable({ pause: () => { paused++; }, resume() {} });
  house.pause('card');
  assert.equal(tm.list.length, 1);
  assert.ok(tm.list[0].ms >= PAUSE.slowS * 1000);
  c.step(PAUSE.slowS + 0.2);
  tm.list[0].fn();
  assert.equal(paused, 1);
});

test('vnow runs at the room\'s speed: the time the room stood still is not counted', () => {
  const c = clockAt();
  const house = createHouse();
  const clock = createPauseClock({ house, now: c.now, setTimer: () => 0, clearTimer: () => {} });
  clock.frame();
  c.step(1); clock.frame();
  assert.equal(clock.vnow(), 1000, 'running: real time');
  house.pause('card');
  for (let i = 0; i < 60; i++) { c.step(1 / 60); clock.frame(); }   // the slow down
  for (let i = 0; i < 60; i++) { c.step(1 / 60); clock.frame(); }   // still
  const v = clock.vnow();
  assert.ok(v > 1300 && v < 1700, 'about half the slow down and none of the still second: ' + v);
});

// ---- the hush ----------------------------------------------------------------------------------------------------
test('the duck scales an element\'s volume and gives back exactly the volume set, which reads back unchanged all along', async () => {
  const { proto, make } = fakeMediaProto();
  const hush = installHush({ proto, audioNode: null, audioCtx: null });
  const el = make();
  el.volume = 0.73;   // the lane's or the player's own level
  await el.play();
  hush.setDuck(0.5);
  assert.equal(el._vol, 0.365, 'the element plays at half');
  assert.equal(el.volume, 0.73, 'el.volume reads what was set');
  el.volume = 0.6;    // a level set during the duck
  assert.equal(el._vol, 0.3);
  hush.setDuck(0);
  assert.equal(el._vol, 0);
  hush.setDuck(1);
  assert.equal(el._vol, 0.6, 'exactly the level set, nothing else');
  assert.equal(el.volume, 0.6);
  assert.throws(() => { el.volume = 2; }, RangeError, 'an out-of-range volume throws as it always did');
  assert.equal(el.volume, 0.6);
  hush.dispose();
  assert.equal(Object.getOwnPropertyDescriptor(proto, 'volume').get.call(el), 0.6);
});

test('an element never given a volume is ducked from where it was and given exactly that back', async () => {
  const { proto, make } = fakeMediaProto();
  const hush = installHush({ proto, audioNode: null, audioCtx: null });
  const el = make();
  el._vol = 0.81;   // set before the hush (or by the browser)
  await el.play();
  hush.setDuck(0.25);
  assert.ok(Math.abs(el._vol - 0.2025) < 1e-12);
  hush.setDuck(1);
  assert.equal(el._vol, 0.81);
  hush.dispose();
});

test('the slow takes a picture down to a share of the rate its lane set and gives exactly that rate back', async () => {
  const { proto, make } = fakeMediaProto();
  const hush = installHush({ proto, audioNode: null, audioCtx: null });
  const v = make();
  v.playbackRate = 1.25;
  await v.play();
  hush.setSlow(0.5);
  assert.equal(v.playbackRate, 0.625, 'the rate it really plays at reads back (the track clock needs it)');
  v.playbackRate = 1;   // a lane setting its own rate during the slow
  assert.equal(v.playbackRate, 0.5);
  hush.setSlow(1);
  assert.equal(v.playbackRate, 1);
  hush.dispose();
});

test('every sound graph reaches its context\'s destination through one duck gain; a routed element is ducked there only', async () => {
  const { proto, make } = fakeMediaProto();
  const a = fakeAudio();
  const hush = installHush({ proto, audioNode: a.nodeProto, audioCtx: a.ctxProto });
  const ctx = a.makeCtx();
  const master = ctx.createGain();
  const back = master.connect(ctx.destination);
  assert.equal(back, ctx.destination, 'connect answers the destination it was asked for');
  assert.equal(master.outs.length, 1);
  const duckNode = master.outs[0];
  assert.notEqual(duckNode, ctx.destination);
  assert.deepEqual(duckNode.outs, [ctx.destination]);
  const other = ctx.createGain();
  other.connect(ctx.destination);
  assert.equal(other.outs[0], duckNode, 'one duck gain per context');
  other.disconnect(ctx.destination);
  assert.deepEqual(other.outs, [], 'a disconnect from the destination takes the duck link');
  const el = make();
  el.volume = 0.9;
  ctx.createMediaElementSource(el);
  await el.play();
  hush.setDuck(0.3);
  assert.equal(duckNode.gain.value, 0.3);
  assert.equal(el._vol, 0.9, 'a routed element keeps its own volume: the context is ducked instead');
  hush.setDuck(1);
  hush.settleDuck();
  assert.equal(duckNode.gain.value, 1);
  assert.deepEqual(duckNode.gain.events.slice(-2).map((e) => e[0]), ['cancel', 'set'], 'settled exactly');
  hush.dispose();
  const g = ctx.createGain();
  g.connect(ctx.destination);
  assert.equal(g.outs[0], ctx.destination, 'dispose puts connect back');
});

test('card, slow, still, resume: the media keep playing while the room slows, pause on silence, and come back where they were', async () => {
  const c = clockAt(); const tm = timers();
  const { proto, make } = fakeMediaProto();
  const hush = installHush({ proto, audioNode: null, audioCtx: null });
  const house = createHouse();
  const clock = createPauseClock({ house, hush, now: c.now, setTimer: tm.set, clearTimer: tm.clear, settleAfterS: 0.1 });
  const add0 = house.addPausable; house.addPausable = (p) => add0(clock.wrap(p));
  house.addPausable({ pause: () => hush.freeze(), resume: () => hush.thaw() });
  const lofi = make(); lofi.volume = 0.7; await lofi.play();
  const clip = make(); await clip.play();
  house.pause('card');
  c.step(0.5); clock.frame();
  assert.equal(lofi.paused, false, 'still playing half way');
  assert.ok(lofi._vol < 0.7 && lofi._vol > 0, 'ducked half way');
  assert.ok(clip.playbackRate < 1 && clip.playbackRate > PAUSE.videoFloor, 'slowed half way');
  c.step(0.5); clock.frame();
  assert.equal(lofi.paused, true);
  assert.equal(clip.paused, true);
  assert.equal(lofi._vol, 0, 'paused on silence');
  assert.equal(clip.playbackRate, PAUSE.videoFloor, 'the picture holds still from half speed');
  house.resume('card');
  assert.equal(lofi.paused, false, 'playing again at once');
  assert.equal(lofi._vol, 0, 'from silence');
  for (let i = 0; i < 80; i++) { c.step(1 / 60); clock.frame(); }
  assert.equal(lofi._vol, 0.7, 'exactly the volume that was set');
  assert.equal(lofi.volume, 0.7);
  assert.equal(clip.playbackRate, 1);
  hush.dispose();
});

// ---- the scope ---------------------------------------------------------------------------------------------------
test('a mode scope hands its lanes dt x the room\'s speed, holds them at still, and keeps presenting for its frames only', () => {
  const xr = fakeXr();
  let paused = false, rate = 1;
  const scope = createScope({ xr, frozen: () => paused, rate: () => rate, now: () => 1234 });
  const got = [];
  let seen = null;
  scope.xr.on('frame', (dt) => { got.push(+dt.toFixed(4)); seen = scope.xr.presenting; });
  xr.emit('frame', 0.02);
  paused = true; rate = 0.5;
  xr.emit('frame', 0.02);
  assert.equal(seen, true, 'inside a frame the lane still draws for the headset');
  assert.equal(scope.xr.presenting, false, 'outside a frame (a press) the lane sees none while paused');
  rate = 0;
  xr.emit('frame', 0.02);
  assert.deepEqual(got, [0.02, 0.01]);
  assert.equal(scope.within(() => scope.xr.presenting), true, 'within() runs a frame of the house\'s own');
  assert.equal(scope.xr.now(), 1234, 'the lanes\' xr.now is the room\'s clock');
  scope.sleep();
  rate = 1; paused = false;
  xr.emit('frame', 0.02);
  assert.equal(got.length, 2, 'asleep: no frames');
});

// ---- the rays ----------------------------------------------------------------------------------------------------
function fakeScene() {
  const line = (visible) => ({ isLine: true, visible, renderOrder: 45 });
  const ctl = [{ children: [line(false)] }, { children: [line(false), { isMesh: true, visible: true }] }];
  const drawings = Object.fromEntries(POINTER_DRAWINGS.map((n) => [n, { name: n, layers: { mask: 1 } }]));
  const renderer = { xr: { getController: (i) => ctl[i] } };
  const scene = { getObjectByName: (n) => drawings[n] || null };
  return { ctl, drawings, renderer, scene };
}

test('the lasers never stick: while the room is held the session\'s own rays show and the lanes\' still drawings are set aside', () => {
  const f = fakeScene();
  const keeper = createPointerKeeper({ renderer: f.renderer, scene: f.scene });
  keeper.frame(false);
  assert.equal(f.ctl[0].children[0].visible, false, 'running: the lanes keep their own look');
  keeper.frame(true);
  assert.equal(f.ctl[0].children[0].visible, true);
  assert.equal(f.ctl[1].children[0].visible, true);
  assert.equal(f.ctl[0].children[0].renderOrder, LINE_ORDER);
  assert.ok(LINE_ORDER > ORDER.grey && LINE_ORDER < ORDER.hud, 'drawn over the grey, under the pill and the cards');
  for (const n of POINTER_DRAWINGS) assert.equal(f.drawings[n].layers.mask, 0, n + ' set aside');
  // a lane that still runs (the room slowing) hides the session's rays again on its frame: shown again after it
  f.ctl[0].children[0].visible = false;
  f.drawings['dome-trails'].layers.mask = 1;
  keeper.frame(true);
  assert.equal(f.ctl[0].children[0].visible, true);
  assert.equal(f.drawings['dome-trails'].layers.mask, 0);
  keeper.frame(false);
  for (const n of POINTER_DRAWINGS) assert.equal(f.drawings[n].layers.mask, 1, n + ' given back');
  assert.equal(f.ctl[0].children[0].renderOrder, 45, 'the line\'s own draw order given back');
  assert.equal(keeper.stats().on, false);
});
