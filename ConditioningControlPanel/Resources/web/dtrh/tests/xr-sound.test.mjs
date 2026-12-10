import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

/* Sound in space (VR wave 9, lane S): the listener follows the head in rig space, a pool of at most eight panners
 * steals its quietest voice first, the stinger router maps every name the game sends to a recorded file or to the
 * silent list, the whisper travels from one ear round behind to the other, pops and stingers land at their bubble,
 * video cards are placed and given back, the listening room keeps its votes, and nothing of this loads inside the
 * desktop app. Proven with a fake AudioContext and a fake xr; nobody heard any of it, and nothing here can say how
 * a single sound comes across in a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const dtrh = path.join(here, '..');
const read = (rel) => fs.readFileSync(path.join(dtrh, rel), 'utf8');

// ---- a fake Web Audio graph ----
class FakeParam {
  constructor(v) { this.value = v; this.ramps = 0; }
  linearRampToValueAtTime(v) { this.value = v; this.ramps++; }
  setValueAtTime(v) { this.value = v; }
  setTargetAtTime(v) { this.value = v; }
  cancelScheduledValues() {}
}
class FakeNode extends EventTarget {
  constructor(ctx, kind) { super(); this.ctx = ctx; this.kind = kind; this.outs = new Set(); }
  connect(n) { this.outs.add(n); return n; }
  disconnect(n) {
    if (n === undefined) { this.outs.clear(); return; }
    if (!this.outs.has(n)) throw new Error('InvalidAccessError: not connected');
    this.outs.delete(n);
  }
}
class FakeCtx {
  constructor() {
    this.currentTime = 0; this.state = 'running';
    this.made = { panner: 0, gain: 0, stereo: 0, src: 0 };
    this.destination = new FakeNode(this, 'destination');
    const P = (v) => new FakeParam(v);
    this.listener = { positionX: P(0), positionY: P(0), positionZ: P(0), forwardX: P(0), forwardY: P(0), forwardZ: P(-1), upX: P(0), upY: P(1), upZ: P(0) };
  }
  createGain() { const g = new FakeNode(this, 'gain'); g.gain = new FakeParam(1); this.made.gain++; return g; }
  createPanner() {
    const p = new FakeNode(this, 'panner');
    p.positionX = new FakeParam(0); p.positionY = new FakeParam(0); p.positionZ = new FakeParam(0);
    this.made.panner++; return p;
  }
  createStereoPanner() { const s = new FakeNode(this, 'stereo'); s.pan = new FakeParam(0); this.made.stereo++; return s; }
  createBiquadFilter() { const f = new FakeNode(this, 'filter'); f.frequency = new FakeParam(20000); f.Q = new FakeParam(1); f.type = 'lowpass'; return f; }
  createBufferSource() {
    const s = new FakeNode(this, 'src'); this.made.src++;
    s.start = () => { s.started = true; };
    s.stop = () => { s.stopped = true; };
    s.end = () => s.dispatchEvent(new Event('ended'));
    return s;
  }
  createAnalyser() { const a = new FakeNode(this, 'analyser'); a.fftSize = 2048; a.level = 0; a.getFloatTimeDomainData = (buf) => buf.fill(a.level); return a; }
  createMediaElementSource() { return new FakeNode(this, 'media'); }
  decodeAudioData(raw, res) { const b = { duration: 0.5, raw }; if (res) res(b); return Promise.resolve(b); }
  resume() { return Promise.resolve(); }
}

// One shared context stands in for the page's (engine/audioBus.js builds it through window.AudioContext).
const sharedCtx = new FakeCtx();
const fakeWindow = new EventTarget();
fakeWindow.AudioContext = function AudioContext() { return sharedCtx; };
fakeWindow.innerWidth = 1000; fakeWindow.innerHeight = 500;
globalThis.window = fakeWindow;

const bus = await import('../engine/audioBus.js');
const { createSpace, SPACE, invertAffine, mulAffine, inverseGain, makeupFor, MODELS } = await import('../engine/xr/audio/space.js');
const { createWhisperPath, WHISPER } = await import('../engine/xr/audio/whisper.js');
const { createSfxRouter, SFX_FILES, SFX_SILENT, SFX_MOUNT, fileFor, levelFor } = await import('../webhost/sfxRouter.js');
const { createXrSound, installXrSound, SOUND_PLACE } = await import('../game/xrSound.js');
const { createSoundRoom, ROOM_MAPPINGS, ROOM_KEY, ROOM_STINGERS, readVotes } = await import('../engine/xr/audio/room.js');
const switches = await import('../engine/xr/switches.js');
const kit = await import('../engine/xr/ui/index.js');

// ---- a fake xr: the rig falls, the head sits in it ----
function yawMat(x, y, z, yaw = 0) {
  const c = Math.cos(yaw), s = Math.sin(yaw);
  return [c, 0, -s, 0, 0, 1, 0, 0, s, 0, c, 0, x, y, z, 1];
}
function makeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const xr = {
    presenting: false,
    rig: { matrixWorld: { elements: yawMat(0, 0, 0) }, parent: null },
    head: { matrixWorld: { elements: yawMat(0, 1.6, 0) } },
    rigLocked: { matrix: { elements: yawMat(0, 0, 0) }, add() {}, remove() {} },
    targets: new Set(),
    addRayTarget(t) { xr.targets.add(t); return () => xr.targets.delete(t); },
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { for (const f of [...subs[ev]]) f(arg); },
    subs,
    /** Put the rig in the world and the head at a rig-local pose. */
    pose(rig, headLocal) {
      xr.rig.matrixWorld.elements = rig;
      xr.head.matrixWorld.elements = mulAffine(rig, headLocal, new Array(16));
    },
  };
  return xr;
}
const near = (a, b, eps = 1e-6) => Math.abs(a - b) < eps;
const L = (ctx) => ctx.listener;

// ---- the listener ----
test('the listener follows the head in rig space, and the fall itself never moves it', () => {
  const ctx = new FakeCtx(), out = ctx.createGain(), xr = makeXr();
  const sp = createSpace({ ctx, out, xr });
  sp.mount();
  // the rig has fallen 100 m and turned; the head sits 0.1 right, 1.6 up, 0.2 back, looking a quarter turn left
  xr.pose(yawMat(5, 0, -100, 0.3), yawMat(0.1, 1.6, 0.2, Math.PI / 2));
  sp.frame(1 / 72);
  assert.ok(near(L(ctx).positionX.value, 0.1) && near(L(ctx).positionY.value, 1.6) && near(L(ctx).positionZ.value, 0.2), 'listener at the head, rig space');
  assert.ok(near(L(ctx).forwardX.value, -1) && near(L(ctx).forwardZ.value, 0, 1e-9), 'facing a quarter turn left');
  assert.ok(near(L(ctx).upY.value, 1));
  // fall another 50 m: the listener does not move
  xr.pose(yawMat(5, 0, -150, 0.3), yawMat(0.1, 1.6, 0.2, Math.PI / 2));
  sp.frame(1 / 72);
  assert.ok(near(L(ctx).positionZ.value, 0.2), 'no doppler from the fall');
  assert.ok(L(ctx).positionX.ramps >= 2, 'moved by a ramp each frame');
  sp.unmount();
  assert.ok(near(L(ctx).positionY.value, 0) && near(L(ctx).forwardZ.value, -1), 'listener back at the origin after the session');
});

test('the affine inverse is exact for a turned, moved rig', () => {
  const m = yawMat(3, -2, 40, 1.1), inv = invertAffine(m, new Array(16)), id = mulAffine(m, inv, new Array(16));
  const I = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
  id.forEach((v, i) => assert.ok(near(v, I[i], 1e-9), `element ${i}`));
});

// ---- the pool ----
test('the pool never holds more than eight panners and steals the quietest voice first', () => {
  const ctx = new FakeCtx(), out = ctx.createGain(), xr = makeXr();
  const sp = createSpace({ ctx, out, xr });
  sp.mount();
  assert.equal(ctx.made.panner, SPACE.maxPanners);
  assert.equal(SPACE.maxPanners, 8);
  const hs = [];
  for (let i = 0; i < 8; i++) hs.push(sp.place(ctx.createGain(), { x: i - 4, y: 1.6, z: -2 }, { level: 0.1 * (i + 1) }));
  assert.ok(hs.every((h) => h.placed));
  assert.equal(sp.stats().busy, 8);
  const loud = sp.place(ctx.createGain(), { x: 0, y: 1.6, z: -3 }, { level: 0.55 });
  assert.ok(loud.placed, 'a louder voice gets a panner');
  assert.ok(!hs[0].placed && hs[0].stereo, 'the quietest (0.1) was stolen and keeps sounding, panned');
  assert.ok(hs.slice(1).every((h) => h.placed), 'nobody else lost a panner');
  const quiet = sp.place(ctx.createGain(), { x: 2, y: 1.6, z: -1 }, { level: 0.01 });
  assert.ok(!quiet.placed && quiet.stereo, 'a voice quieter than every placed one gets equal-power panning');
  assert.equal(sp.stats().busy, 8);
  assert.equal(ctx.made.panner, 8, 'no panner is ever made beyond the pool');
  for (let i = 0; i < 40; i++) sp.place(ctx.createGain(), { x: 0, y: 0, z: -1 }, { level: Math.random() });
  assert.equal(ctx.made.panner, 8);
  assert.ok(sp.stats().busy <= 8);
  sp.unmount();
});

test('a placed voice keeps its flat level where it starts, and an ended one frees its panner', () => {
  const ctx = new FakeCtx(), out = ctx.createGain(), xr = makeXr();
  xr.pose(yawMat(0, 0, 0), yawMat(0, 0, 0));
  const sp = createSpace({ ctx, out, xr });
  sp.mount();
  const src = ctx.createBufferSource();
  const g = ctx.createGain();
  const h = sp.place(g, { x: 0, y: 0, z: -2.4 }, { level: 0.07, endsWith: src });
  const slot = [...g.outs][0];
  assert.equal(slot.kind, 'gain', 'the voice goes into a slot input');
  assert.ok(near(slot.gain.value, 2.4, 1e-9), 'make-up gain gives back what the inverse law takes at 2.4 m');
  assert.ok(near(inverseGain(2.4) * makeupFor(2.4), 1, 1e-12));
  const panner = [...slot.outs][0];
  assert.equal(panner.panningModel, MODELS.on);
  assert.equal(panner.distanceModel, 'inverse');
  assert.equal(panner.refDistance, 1);
  assert.ok(near(panner.positionZ.value, -2.4));
  assert.equal(sp.stats().busy, 1);
  src.end();
  assert.ok(h.done);
  assert.equal(sp.stats().busy, 0, 'ended: the panner is free again');
  assert.equal(g.outs.size, 0, 'an ended one-shot is not reconnected anywhere');
  // rolloff 0 (a card the spawner fades itself): no make-up, direction only
  const c = ctx.createGain();
  sp.place(c, { x: 3, y: 0, z: -9 }, { rolloff: 0 });
  const slot2 = [...c.outs][0];
  assert.equal(slot2.gain.value, 1);
  assert.equal([...slot2.outs][0].rolloffFactor, 0);
  sp.unmount();
  assert.ok(c.outs.has(out), 'unmount hands a still-sounding voice back to the flat mix');
});

test('option hrtf: pan switches every panner to equal-power and back', () => {
  const ctx = new FakeCtx(), out = ctx.createGain(), xr = makeXr();
  const sp = createSpace({ ctx, out, xr, model: 'pan' });
  sp.mount();
  const g = ctx.createGain();
  sp.place(g, { x: 1, y: 0, z: -1 });
  const panner = [...[...g.outs][0].outs][0];
  assert.equal(panner.panningModel, 'equalpower');
  sp.setModel('on');
  assert.equal(panner.panningModel, 'HRTF');
  sp.unmount();
});

// ---- the whisper's path ----
test('the whisper starts at the left ear 35 cm out, passes behind the head and ends at the right ear', () => {
  const pose = { x: 0, y: 1.6, z: 0, fx: 0, fy: 0, fz: -1 };
  const w = createWhisperPath(pose);
  w.newLine(4);
  const p = {};
  w.point(p);
  assert.ok(near(p.x, -WHISPER.radiusM) && near(p.z, 0, 1e-9), `left ear ${JSON.stringify(p)}`);
  assert.ok(WHISPER.radiusM >= 0.3 && WHISPER.radiusM <= 0.4);
  w.tick(2); w.point(p);
  assert.ok(near(p.x, 0, 1e-9) && near(p.z, WHISPER.radiusM), 'halfway: behind the head');
  w.tick(2); w.point(p);
  assert.ok(near(p.x, WHISPER.radiusM) && near(p.z, 0, 1e-9), 'the right ear at the end of the line');
  w.newLine(4); w.point(p);
  assert.ok(near(p.x, WHISPER.radiusM), 'the next line starts where the last one ended');
  // the path is laid in the facing at the line's start: turning afterwards does not drag the voice along
  pose.fx = -1; pose.fz = 0; w.point(p);
  assert.ok(near(p.x, WHISPER.radiusM), 'head-turn does not move the whisper');
});

// ---- the stinger router ----
// The installed app's Resources/sounds/chaos listing (2026-12-06), the fixture every mapped name must be found in.
const CHAOS_LISTING = new Set(['boon_pick', 'capstone_reached', 'cards_in', 'chain_pop', 'chip_pop', 'collar_save', 'count_tick',
  'countdown_tick', 'defuse_hiss', 'depth_change', 'dling', 'dvd_bounce', 'dvd_launch', 'estim_zap', 'fall_in', 'focus_empty',
  'freeze_catch', 'freeze_shatter', 'freeze_trigger', 'fx_drain', 'fx_freeze', 'fx_rain_start', 'fx_text', 'glass_shatter',
  'golden_pop', 'heartbeat', 'menu_theme', 'pb_fanfare', 'pocket_sewn', 'rabbit_catch', 'rabbit_spawn', 'rank_settle', 'rank_up',
  'resist_absorb', 'resist_crumble', 'reveal_chime', 'ripple_cast', 'shield_thunk', 'sin_accept', 'sin_reveal', 'sink', 'snap',
  'streak_milestone', 'surface', 'tally_tick', 'thud', 'ticktock', 'time_slow_in', 'time_slow_out', 'toy_denied', 'toy_ready',
  'trigger', 'tunnel_ambient', 'tunnel_exit', 'tunnel_fall', 'tunnel_powerup_collect', 'tunnel_powerup_spawn', 'tunnel_zone',
  'ui_click', 'ui_deepen', 'ui_denied', 'ui_equip', 'ui_unequip', 'ui_unlock', 'unlock_card', 'vibe_buzz'].map((n) => n + '.mp3'));

/** Every stinger name the game's code can send: string literals inside sfx(...) calls, plus the Warren's cue fields. */
function sentNames() {
  const names = new Set();
  const walk = (dir) => {
    for (const e of fs.readdirSync(path.join(dtrh, dir), { withFileTypes: true })) {
      const rel = path.join(dir, e.name);
      if (e.isDirectory()) { if (!['tests', 'smoke', 'vendor'].includes(e.name)) walk(rel); continue; }
      if (!e.name.endsWith('.js')) continue;
      const src = read(rel);
      for (const call0 of src.match(/[sS]fx\([^)]*\)/g) || []) {
        const call = call0.replace(/[=!]==?\s*'[a-z_0-9]+'/g, '');   // `s === 'go' ? ...`: a comparison operand, not a name
        for (const q of call.match(/'([a-z_0-9]+)'/g) || []) names.add(q.slice(1, -1));
      }
      for (const q of src.match(/cue:\s*'([a-z_0-9]+)'/g) || []) names.add(q.replace(/cue:\s*'|'/g, ''));
    }
  };
  for (const d of ['game', 'engine', 'race']) walk(d);
  for (const q of (read('loomBoot.js').match(/[sS]fx\([^)]*\)/g) || []).join(' ').match(/'([a-z_0-9]+)'/g) || []) names.add(q.slice(1, -1));
  names.delete('video');   // chaosRun.js `sfx(kind === 'video' ? 'trigger' : 'fx_rain_start')`: a comparison, not a name
  return names;
}

test('every stinger name the game sends maps to a file in the app folder or is on the silent list', () => {
  const names = sentNames();
  assert.ok(names.size >= 40, `found ${names.size} names in the game's code`);
  for (const n of names) {
    const inFiles = Object.prototype.hasOwnProperty.call(SFX_FILES, n);
    const inSilent = Object.prototype.hasOwnProperty.call(SFX_SILENT, n);
    assert.ok(inFiles !== inSilent, `${n} is in exactly one table`);
    if (inFiles) assert.ok(CHAOS_LISTING.has(SFX_FILES[n]), `${n} -> ${SFX_FILES[n]} exists in the app's chaos folder`);
    else assert.ok(!CHAOS_LISTING.has(n + '.mp3'), `${n} is silent because no file of that name ships`);
  }
  for (const [n, f] of Object.entries(SFX_FILES)) assert.ok(CHAOS_LISTING.has(f), `${n}: ${f} in the listing`);
  assert.deepEqual(Object.keys(SFX_SILENT).sort(), ['detonate_thud', 'dive', 'wave_clear']);
  assert.equal(fileFor('detonate_thud'), null);
  assert.equal(fileFor('golden_pop'), 'golden_pop.mp3');
  assert.equal(fileFor('../x'), null, 'no path out of the mount');
  assert.equal(fileFor('not_in_table'), 'not_in_table.mp3', 'an unknown name is tried as ChaosSfx.Play would');
  assert.equal(SFX_MOUNT, '/__sfx/');
});

test('the router plays a stinger at the app volume, holds while the VN speaks and keeps barks silent', async () => {
  const ctx = new FakeCtx(), master = ctx.createGain();
  const fetched = [];
  let t = 0;
  const r = createSfxRouter({
    getCtx: () => ctx, getOut: () => master, tap: () => false, loadHeadset: false, win: null,
    fetchImpl: async (u) => { fetched.push(u); return CHAOS_LISTING.has(u.slice(SFX_MOUNT.length)) ? { ok: true, arrayBuffer: async () => new ArrayBuffer(8) } : { ok: false, status: 404 }; },
    muted: () => false, ducked: () => false, masterVolume: () => 32, now: () => t,
  });
  r.message({ type: 'sfx', name: 'golden_pop', scale: 0.5 });
  await new Promise((res) => setTimeout(res, 10));
  assert.ok(fetched.every((u) => u.startsWith('/__sfx/')), 'only the read-only mount is asked');
  assert.equal(r.stats().played, 1, 'the first cue plays once its file decodes');
  assert.equal(fetched.length, Object.keys(SFX_FILES).length, 'the first cue preloads every mapped file once');
  r.message({ type: 'sfx', name: 'golden_pop', scale: 0.5 });
  assert.equal(r.stats().played, 2, 'a decoded cue plays at once');
  assert.ok(near(levelFor('golden_pop', 0.5, 32), 0.16), 'clamp(master / 100 x scale)');
  assert.ok(near(levelFor('wave_clear', 0.1, 50), 0.4), 'the fixed-level cue ignores the page scale');
  assert.ok(near(levelFor('x', undefined, 100), 0.6), 'no scale: 0.6, as C# defaults it');
  r.message({ type: 'vn-speaking', on: true });
  r.message({ type: 'sfx', name: 'golden_pop', scale: 0.5 });
  assert.equal(r.stats().vnHeld, 1);
  r.message({ type: 'vn-speaking', on: false });
  r.message({ type: 'sfx', name: 'detonate_thud', scale: 0.4 });
  r.message({ type: 'bark', event: 'detonated' });
  r.message({ type: 'bark', event: 'detonated' });
  const s = r.stats();
  assert.equal(s.silent.detonate_thud, 1);
  assert.equal(s.barks.detonated, 2, 'barks are counted and stay silent');
  assert.equal(s.played, 2);
  // a cue whose file arrives late is dropped, never played late
  let t2 = 0;
  const r2 = createSfxRouter({
    getCtx: () => ctx, getOut: () => master, tap: () => false, loadHeadset: false, win: null,
    fetchImpl: async () => ({ ok: true, arrayBuffer: async () => new ArrayBuffer(8) }),
    muted: () => false, ducked: () => false, masterVolume: () => 32, now: () => t2,
  });
  assert.equal(r2.play('ui_click'), 'pending');
  t2 = 1000;   // the file took a second to arrive
  await new Promise((res) => setTimeout(res, 10));
  assert.equal(r2.stats().late, 1);
  assert.equal(r2.stats().played, 0);
  assert.equal(r2.play('ui_click'), 'played', 'the next cue of that name plays at once');
  assert.equal(createSfxRouter({ getCtx: () => ctx, loadHeadset: false, win: null, muted: () => true, ducked: () => false }).play('ui_click'), 'muted');
});

// ---- placing the descent's sounds ----
function fieldEvt(kind, detail) { fakeWindow.dispatchEvent(new CustomEvent(kind, { detail })); }

test('a pop sample lands at its bubble, a stinger right after a detonation at that bubble, the rest stays flat', () => {
  const xr = makeXr();
  xr.pose(yawMat(0, 0, -30), yawMat(0, 1.6, 0));
  const master = sharedCtx.createGain();
  let T = 1000;
  const s = createXrSound({ xr, ctx: sharedCtx, out: master, win: fakeWindow, getView: () => ({ w: 1000, h: 500 }), now: () => T });
  s.mount();
  // the field pops a bubble at px (750, 250): right of centre on the play shell
  fieldEvt('dtrh:field', { kind: 'pop', x: 750, y: 250, bubble: 'treat' });
  T += 3;
  const g = sharedCtx.createGain(), src = sharedCtx.createBufferSource();
  assert.equal(bus.tapSpatial(g, { kind: 'sfx', src: '/dtrh/assets/bubbles/sfx/Pop2.mp3', level: 0.07, source: src }), true, 'placed through the audioBus seam');
  const v = s.space.voices[s.space.voices.length - 1];
  const az = 27.5 * Math.PI / 180, el = -10 * Math.PI / 180;
  assert.ok(near(v.where.x, 2.2 * Math.cos(el) * Math.sin(az), 1e-9) && near(v.where.z, -2.2 * Math.cos(el) * Math.cos(az), 1e-9), 'at the bubble on the shell');
  // a chime with no pop, or a pop sample too late, stays flat
  T += 100;
  assert.equal(bus.tapSpatial(sharedCtx.createGain(), { kind: 'sfx', src: '/dtrh/assets/bubbles/sfx/Pop.mp3', level: 0.07 }), false);
  assert.equal(bus.tapSpatial(sharedCtx.createGain(), { kind: 'sfx', src: '/dtrh/assets/bubbles/sfx/chime1.mp3', level: 0.07 }), false);
  // a detonation, then its stinger inside the window
  fieldEvt('dtrh:feel', { kind: 'detonate', x: 200, y: 400, strength: 1 });
  T += 120;
  assert.equal(bus.tapSpatial(sharedCtx.createGain(), { kind: 'stinger', name: 'fx_drain', level: 0.05 }), true);
  T += SOUND_PLACE.stingerWindowMs + 1;
  assert.equal(bus.tapSpatial(sharedCtx.createGain(), { kind: 'stinger', name: 'ui_click', level: 0.05 }), false, 'a Warren click stays flat');
  const st = s.stats();
  assert.equal(st.popsPlaced, 1); assert.equal(st.stingersPlaced, 1);
  s.unmount();
  assert.equal(bus.tapSpatial(sharedCtx.createGain(), { kind: 'sfx', src: '/x/Pop.mp3' }), false, 'session over: the seam is closed');
});

test("lane H's placeOf wins when the pop names its bubble", () => {
  const xr = makeXr();
  let T = 0;
  const s = createXrSound({ xr, ctx: sharedCtx, out: sharedCtx.createGain(), win: fakeWindow, now: () => T, placeOf: (id) => (id === 7 ? { x: -1, y: 1.2, z: -3.3 } : null) });
  s.mount();
  fieldEvt('dtrh:field', { kind: 'pop', id: 7, x: 10, y: 10 });
  assert.equal(bus.tapSpatial(sharedCtx.createGain(), { kind: 'sfx', src: '/dtrh/assets/bubbles/sfx/Pop.mp3', level: 0.07 }), true);
  const v = s.space.voices[s.space.voices.length - 1];
  assert.deepEqual([v.where.x, v.where.y, v.where.z], [-1, 1.2, -3.3]);
  s.unmount();
});

test('the drift whisper moves to its bus, is placed by the ear on each new line and goes back flat at the end', () => {
  const xr = makeXr();
  xr.pose(yawMat(0, 0, -10), yawMat(0, 1.6, 0));
  const master = bus.getMasterOut();
  bus.enableVoiceBuses(true);
  const wb = bus.voiceBus('whisper');
  assert.ok(wb && wb.outs.has(master), 'the bus feeds the master out');
  const s = createXrSound({ xr, ctx: sharedCtx, out: master, win: fakeWindow });
  s.mount();
  s.frame(1 / 72);
  assert.ok(!wb.outs.has(master), 'taken off the master while presenting');
  const an = [...wb.outs][0];
  assert.equal(an.kind, 'analyser');
  an.level = 0.1;                     // a line starts
  s.frame(1 / 72);
  assert.equal(s.stats().whisperLines, 1);
  const slot = [...an.outs][0], panner = [...slot.outs][0];
  assert.ok(near(panner.positionX.value, -WHISPER.radiusM, 0.01) && near(panner.positionY.value, 1.6 - WHISPER.dropM, 0.01), 'beside the left ear');
  for (let i = 0; i < 20; i++) s.frame(1 / 72);
  an.level = 0;                       // the gap between lines
  for (let i = 0; i < 40; i++) s.frame(1 / 72);
  an.level = 0.1;
  s.frame(1 / 72);
  assert.equal(s.stats().whisperLines, 2, 'a new line after a pause');
  assert.ok(panner.positionX.value > 0.2, 'the next line starts at the right ear');
  s.unmount();
  assert.ok(wb.outs.has(master) && wb.outs.size === 1, 'the bus is back on the master out alone');
  bus.enableVoiceBuses(false);
});

test('an audible video card is placed at its card (direction only) and given back when quiet or gone', () => {
  const xr = makeXr();
  const scene = { children: [] };
  xr.rig.parent = scene;
  const master = sharedCtx.createGain();
  const gain = sharedCtx.createGain();
  gain.gain.value = 0.3;
  gain.connect(master);
  const group = { userData: {}, visible: true, parent: scene, matrixWorld: { elements: yawMat(3, 1, -4) } };
  const rec = { group, gainNode: gain, videoEl: {} };
  group.userData.rec = rec;
  scene.children.push(group);
  const s = createXrSound({ xr, ctx: sharedCtx, out: master, win: fakeWindow });
  s.mount();
  s.frame(1.1);
  assert.ok(!gain.outs.has(master), 'moved off the master');
  const slot = [...gain.outs][0];
  assert.equal([...slot.outs][0].rolloffFactor, 0, 'the spawner keeps its own distance fade');
  assert.equal(s.stats().cards, 1);
  gain.gain.value = 0;
  s.frame(1.0); s.frame(1.0); s.frame(1.0);
  assert.equal(s.stats().cards, 0);
  assert.ok(gain.outs.has(master), 'quiet: back on the master');
  gain.gain.value = 0.4;
  s.frame(1.1);
  assert.equal(s.stats().cards, 1);
  scene.children.length = 0; group.parent = null; gain.disconnect();   // the spawner disposed the card
  s.frame(1.1);
  assert.equal(s.stats().cards, 0);
  assert.equal(gain.outs.size, 0, 'a disposed card is never reconnected');
  s.unmount();
});

// ---- family and option switches ----
test('family space off: nothing mounts, the seam stays shut and the option is never registered', () => {
  switches._reset('?off=space');
  const xr = makeXr();
  const inst = installXrSound({ xr, isHeadset: () => true, search: '' });
  xr.presenting = true;
  xr.emit('start');
  assert.equal(inst.sound, null);
  assert.equal(bus.tapSpatial(sharedCtx.createGain(), { kind: 'sfx', src: '/a/Pop.mp3' }), false);
  assert.equal(switches.optionValue('hrtf'), null);
  xr.emit('end');
  inst.dispose();
  switches._reset('');
});

test('family on: option hrtf is registered, cycled live, and the session end frees every listener', () => {
  switches._reset('?opt=hrtf:pan');
  const xr = makeXr();
  const inst = installXrSound({ xr, isHeadset: () => true, search: '' });
  assert.equal(switches.optionValue('hrtf'), 'pan');
  assert.deepEqual(switches.listOptions().find((o) => o.name === 'hrtf').choices, ['on', 'pan']);
  xr.emit('start');
  assert.ok(inst.sound && inst.sound.mounted);
  assert.equal(inst.sound.space.stats().model, 'equalpower');
  switches.cycleOption('hrtf');
  assert.equal(inst.sound.space.stats().model, 'HRTF');
  assert.equal(xr.subs.frame.size, 1);
  xr.emit('end');
  assert.equal(inst.sound, null);
  assert.equal(xr.subs.frame.size, 0, 'no frame listener left');
  inst.dispose();
  assert.equal(xr.subs.start.size + xr.subs.end.size, 0);
  // not the headset tier: nothing mounts
  const inst2 = installXrSound({ xr, isHeadset: () => false, search: '' });
  xr.emit('start');
  assert.equal(inst2.sound, null);
  inst2.dispose();
  switches._reset('');
});

// ---- the listening room ----
class V3 { constructor() { this.x = 0; this.y = 0; this.z = 0; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class O3 { constructor() { this.position = new V3(); this.rotation = { order: 'XYZ', set() {} }; this.scale = new V3(); this.visible = true; this.userData = {}; this.children = []; this.parent = null; this.matrixWorld = { elements: yawMat(0, 0, 0) }; }
  add(...o) { for (const c of o) { c.parent = this; this.children.push(c); } } remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; } }
const FakeTHREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008,
  CanvasTexture: class { constructor(img) { this.image = img; } set needsUpdate(v) {} dispose() { this.disposed = true; } },
  MeshBasicMaterial: class { constructor(o) { Object.assign(this, { opacity: 1 }, o); } dispose() { this.disposed = true; } },
  PlaneGeometry: class { constructor(w, h) { this.parameters = { width: w, height: h }; } dispose() { this.disposed = true; } },
  Mesh: class extends O3 { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends O3 {},
};
function stubCanvas(w, h) {
  const ctx = { font: '10px x', measureText(s) { return { width: String(s).length * 10 }; }, fillText() {}, drawImage() {}, stroke() {}, fill() {}, clearRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {} };
  return { width: w, height: h, getContext: () => ctx };
}
function memStorage() { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), m }; }

function makeRoom({ storage, win, space, ctx, xr }) {
  const buf = { duration: 0.4 };
  return createSoundRoom({
    THREE: FakeTHREE, kit, xr, space, ctx, out: ctx.createGain(), createCanvas: stubCanvas,
    loadBuffer: async () => buf, router: { buffer: async () => buf, level: () => 0.05 },
    sources: { pops: ['/p1.mp3', '/p2.mp3'], whisper: '/w.mp3', video: null }, storage, win, rand: () => 0.5,
  });
}

test('the listening room: one panel per mapping, votes persist and reach window.__dtrhVR.votes', () => {
  const ctx = new FakeCtx(), xr = makeXr(), storage = memStorage(), win = { __dtrhVR: {} };
  xr.rigLocked = new O3(); xr.rigLocked.matrix = { elements: yawMat(0, 0, 0) };
  const sp = createSpace({ ctx, out: ctx.createGain(), xr }); sp.mount();
  const room = makeRoom({ storage, win, space: sp, ctx, xr });
  assert.equal(ROOM_MAPPINGS.length, 12);
  assert.deepEqual(ROOM_MAPPINGS.filter((m) => m.kind === 'stinger').map((m) => m.name), [...ROOM_STINGERS]);
  for (const want of ['pop, placed', 'pop, flat', 'whisper at the ear', 'whisper, flat', 'card audio at the card', 'eight at once']) {
    assert.ok(ROOM_MAPPINGS.some((m) => m.label === want), want);
  }
  room.mount(xr.rigLocked);
  assert.equal(room.panels.length, 12);
  assert.ok(xr.targets.size >= 15, 'every panel, the title, the card marker and the backdrop take rays');
  room.vote('pop-placed', 'yes');
  room.vote('whisper-ear', 'no');
  room.vote('whisper-ear', 'maybe');   // ignored
  assert.deepEqual(win.__dtrhVR.votes, { 'pop-placed': 'yes', 'whisper-ear': 'no' });
  assert.equal(readVotes(storage)['pop-placed'].vote, 'yes');
  assert.ok(storage.m.has(ROOM_KEY));
  room.unmount();
  assert.equal(xr.targets.size, 0, 'every ray target removed');
  assert.equal(xr.rigLocked.children.length, 0);
  // a new room reads the kept votes
  const win2 = { __dtrhVR: {} };
  const room2 = makeRoom({ storage, win: win2, space: sp, ctx, xr });
  room2.mount(xr.rigLocked);
  assert.deepEqual(win2.__dtrhVR.votes, { 'pop-placed': 'yes', 'whisper-ear': 'no' });
  const card = room2.panels.find((p) => p.id === 'card');
  assert.equal(card.play.props.label, 'no file', 'no video of the owner\'s own: the card panel says so');
  room2.unmount();
  sp.unmount();
});

test('the room places a pop, and eight at once holds all eight panners for twenty seconds', async () => {
  const ctx = new FakeCtx(), xr = makeXr(), storage = memStorage();
  xr.rigLocked = new O3(); xr.rigLocked.matrix = { elements: yawMat(0, 0, 0) };
  const sp = createSpace({ ctx, out: ctx.createGain(), xr }); sp.mount();
  const room = makeRoom({ storage, win: null, space: sp, ctx, xr });
  room.mount(xr.rigLocked);
  assert.equal(await room.play('pop-placed'), true);
  assert.equal(sp.stats().busy, 1);
  const v = sp.voices[0];
  assert.ok(v.where.x > 0 && v.where.z < 0, 'ahead and right');
  assert.equal(await room.play('pop-flat'), true);
  assert.equal(sp.stats().busy, 1, 'the flat pop takes no panner');
  for (let i = 0; i < 60; i++) room.frame(1 / 30);
  assert.equal(await room.play('eight'), true);
  assert.equal(sp.stats().busy, 8, 'eight placed voices');
  const before = ctx.made.src;
  for (let i = 0; i < 30 * 10; i++) room.frame(1 / 30);
  assert.ok(ctx.made.src - before > 40, 'they keep firing recorded sounds');
  assert.ok(sp.stats().busy === 8 && ctx.made.panner === 8);
  for (let i = 0; i < 30 * 11; i++) room.frame(1 / 30);
  assert.equal(sp.stats().busy <= 1, true, 'after twenty seconds the soak lets go of its panners');
  room.unmount();
  sp.unmount();
});

// ---- rule zero ----
test('inside the desktop app none of it is imported, and the shared seams change nothing with nobody listening', () => {
  const bridge = read('bridge.js');
  assert.match(bridge, /if \(!webview\) \{\s*try \{ webParam = /, 'web mode needs no webview host');
  assert.match(bridge, /if \(webParam\) \{\s*import\('\.\/webhost\/host\.js'\)/, 'the stand-in host loads only in web mode');
  assert.match(read('webhost/host.js'), /import \{ createSfxRouter \} from '\.\/sfxRouter\.js';/);
  assert.match(read('webhost/sfxRouter.js'), /import\('\.\.\/game\/xrSound\.js'\)/);
  // nobody else reaches the router, the placed-sound module or engine/xr/audio
  const importers = { sfxRouter: [], xrSound: [], audio: [] };
  const walk = (dir) => {
    for (const e of fs.readdirSync(path.join(dtrh, dir), { withFileTypes: true })) {
      const rel = path.join(dir, e.name).replace(/\\/g, '/');
      if (e.isDirectory()) { if (!['tests', 'vendor', 'assets'].includes(e.name)) walk(rel); continue; }
      if (!/\.(js|html)$/.test(e.name)) continue;
      const src = read(rel);
      const imp = (re) => new RegExp("(from\\s*|import\\s*\\(\\s*)'[^']*" + re + "'").test(src);
      if (imp('sfxRouter\\.js')) importers.sfxRouter.push(rel);
      if (imp('xrSound\\.js')) importers.xrSound.push(rel);
      if (imp('xr/audio/[a-z]+\\.js') || imp('\\./(space|room|whisper)\\.js')) importers.audio.push(rel);
    }
  };
  walk('.');
  assert.deepEqual(importers.sfxRouter.map((p) => p.replace(/^\.\//, '')).filter((p) => !p.endsWith('sfxRouter.js')).sort(), ['webhost/host.js']);
  assert.deepEqual(importers.xrSound.map((p) => p.replace(/^\.\//, '')).filter((p) => !p.endsWith('xrSound.js')).sort(), ['webhost/sfxRouter.js']);
  assert.deepEqual(importers.audio.map((p) => p.replace(/^\.\//, '')).sort(), ['engine/xr/audio/room.js', 'game/xrSound.js']);
  // the seams: one check each, today's path otherwise
  assert.equal(bus.tapSpatial(sharedCtx.createGain(), { kind: 'sfx', src: '/a/Pop.mp3' }), false, 'no tap: the caller connects to the master');
  bus.enableVoiceBuses(false);
  assert.equal(bus.voiceBus('nobody'), null, 'buses off: the caller binds to the master');
  const ab = read('engine/audioBus.js');
  assert.match(ab, /if \(!\(spatialTap && tapSpatial\(gain, \{ kind: 'sfx', src, level: vol, source: node \}\)\)\) gain\.connect\(getMasterOut\(\) \|\| c\.destination\);/);
  assert.match(read('engine/driftChain.js'), /voiceGain\.connect\(voiceBus\('whisper'\) \|\| getMasterOut\(\) \|\| ctx\.destination\);/);
});
