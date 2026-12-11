import test from 'node:test';
import assert from 'node:assert/strict';
import { createMixer, loadState, DEFAULTS, SAVE_KEY, SAVE_VERSION, busTarget, dbToGain, LAYERS } from '../sound/mixer.js';
import { createClip, CLIP_MODES, CLIP_DEFAULT, CLIP_TABLE, CLIP_FADE, HEARD_MODES, modeOf, stepMode, stepLevel, percentOf,
  wantsRoute, duckFor, clipGain, hasAudio } from '../sound/clip.js';
import { fakeCtx, fakeStorage, madeOf } from './c-fakes.mjs';

/* Wave 3, lane C: the watched clip's sound under the mix (mode `under`, the default), the Clip sound toggle and the
 * Clip volume slider. These prove the numbers, the mode table and the handover between elements against a recording
 * fake AudioContext; nobody has heard any of it, and the level and the fades are owed to the owner's ear. */

/** A stand-in <video>: `muted` is an accessor on the prototype, as on a real HTMLMediaElement. */
class FakeVideo {
  constructor() { this._muted = true; this.writes = 0; this.paused = false; this.currentTime = 0; this.dataset = {}; }
  get muted() { return this._muted; }
  set muted(v) { this._muted = !!v; this.writes++; }
}

function rig({ mode = 'under', on = true } = {}) {
  const ctx = fakeCtx();
  const mixer = createMixer({ ctx, storage: fakeStorage() });
  const timers = new Map();
  let id = 0;
  const st = { mode, on };
  const clip = createClip({ ctx, bus: mixer.bus('clip'), mixer, anchor: { position: { x: 0, y: 0, z: 0 } },
    getMode: () => st.mode, getOn: () => st.on,
    setTimer: (f, ms) => { timers.set(++id, { f, ms }); return id; }, clearTimer: (t) => { timers.delete(t); } });
  const run = () => { for (const [k, t] of [...timers]) { timers.delete(k); t.f(); } };
  return { ctx, mixer, clip, st, timers, run };
}
const focusOn = (media, id = 'a') => ({ id, kind: 'video', dir: { x: 0, y: 0, z: -1 }, distance: 3, pinned: false, media });
const gainOf = (ctx, media) => madeOf(ctx, 'media').find((s) => s.el === media);
const elGain = (ctx, media) => [...gainOf(ctx, media).out][0];

test('the mode table: under is the default and keeps the layers, duck is 12 dB, solo silences them, off is not heard', () => {
  assert.deepEqual(CLIP_MODES, ['under', 'duck', 'solo', 'off']);
  assert.equal(CLIP_DEFAULT, 'under');
  assert.deepEqual(HEARD_MODES, ['under', 'duck', 'solo']);
  assert.deepEqual(Object.fromEntries(CLIP_MODES.map((m) => [m, [CLIP_TABLE[m].duck, CLIP_TABLE[m].heard]])),
    { under: ['none', true], duck: ['duck', true], solo: ['solo', true], off: ['none', false] });
  const lofi = { on: true, level: 0.5 };
  // what each mode does to a layer while a clip plays, and what the clip itself ends at (35 percent, on)
  const table = Object.fromEntries(CLIP_MODES.map((m) => [m, {
    layer: +busTarget('lofi', lofi, { duck: duckFor(m, true) }).toFixed(4),
    clip: clipGain({ mode: m, on: true, level: 0.35, routed: wantsRoute({ media: {} }, m) }),
  }]));
  assert.deepEqual(table, {
    under: { layer: 0.5, clip: 0.35 },
    duck: { layer: +(0.5 * dbToGain(-12)).toFixed(4), clip: 0.35 },
    solo: { layer: 0, clip: 0.35 },
    off: { layer: 0.5, clip: 0 },
  });
  assert.equal(clipGain({ mode: 'under', on: false, level: 0.35, routed: true }), 0, 'Clip sound off is silence');
  assert.equal(clipGain({ mode: 'under', on: true, level: 4, routed: true }), 1);
  assert.equal(clipGain({ mode: 'under', on: true, level: 0.35, routed: false }), 0);
  assert.equal(modeOf('nonsense'), 'under');
  assert.equal(wantsRoute({ kind: 'still', media: {} }, 'under'), true, 'a still melting into a clip hands an element: it is routed');
  assert.equal(wantsRoute({ kind: 'video', media: null }, 'under'), false);
  assert.equal(wantsRoute({ kind: 'video', media: {} }, 'under', false), false);
});

test('the slider and the mode steps: 5 percent a step in 0 .. 100, the value read as "35 %"; left and right skip off', () => {
  assert.equal(DEFAULTS.clip.level, 0.35);
  assert.equal(DEFAULTS.clip.on, true);
  assert.equal(stepLevel(0.35, 1), 0.4);
  assert.equal(stepLevel(0.35, -1), 0.3);
  assert.equal(stepLevel(0.33, 1), 0.4, 'an odd saved level snaps to the grid');
  assert.equal(stepLevel(1, 1), 1);
  assert.equal(stepLevel(0.05, -1), 0);
  assert.equal(stepLevel(0, -1), 0);
  let v = 0; for (let i = 0; i < 25; i++) v = stepLevel(v, 1);
  assert.equal(v, 1);
  assert.equal(percentOf(0.35), '35 %');
  assert.equal(percentOf(1), '100 %');
  assert.equal(stepMode('under', 1), 'duck');
  assert.equal(stepMode('solo', 1), 'under');
  assert.equal(stepMode('under', -1), 'solo');
  assert.equal(stepMode('off', 1), 'under', 'from the picker\'s off it starts at under');
});

test('under: the clip fades in over 600 ms from silence, the layers never move, and it fades out over 400 ms before it is muted', () => {
  const { ctx, mixer, clip, timers, run } = rig();
  const v = new FakeVideo();
  ctx.currentTime = 10;
  const layerCalls = LAYERS.map((n) => mixer.bus(n).gain.calls.length);
  clip.onFocus(focusOn(v));
  assert.equal(v.muted, false);
  assert.equal(v.dataset.domeSound, 'held');
  assert.equal(mixer.duckState, 'none');
  assert.deepEqual(LAYERS.map((n) => mixer.bus(n).gain.calls.length), layerCalls, 'no layer is touched in under');
  const g = elGain(ctx, v);
  assert.deepEqual(g.gain.calls.slice(0, 1), [['cancel', 10]]);
  assert.deepEqual(g.gain.calls[1], ['set', 0, 10], 'the fade starts from silence');
  assert.deepEqual(g.gain.lastRamp(10), [1, CLIP_FADE.inS]);
  assert.equal(busTarget('clip', mixer.state.clip), 0.35, 'the clip bus sits at the clip level');
  ctx.currentTime = 20;
  g.gain.value = 1;
  clip.onFocus(null);
  assert.deepEqual(g.gain.lastRamp(20), [0, CLIP_FADE.outS]);
  assert.equal(v.muted, false, 'still audible while it fades out');
  assert.equal(v.dataset.domeSound, 'fading', 'lane A can see the fade and hold its pause');
  assert.equal(clip.leaving, 1);
  assert.equal([...timers.values()][0].ms, 460);
  run();
  assert.equal(v.muted, true);
  assert.equal(v.dataset.domeSound, undefined);
  assert.equal(g.out.size, 0, 'disconnected from the clip bus once quiet');
  assert.equal(clip.leaving, 0);
});

test('lane A writes muted = true every frame: a held element stays unmuted, and is muted for real once it is let go', () => {
  const { ctx, clip, run } = rig();
  const v = new FakeVideo();
  const f = focusOn(v);
  clip.onFocus(f);
  for (let i = 0; i < 5; i++) { v.muted = true; clip.frame(f); }   // what focus/index.js does each frame
  assert.equal(v.muted, false);
  assert.equal(clip.stats().stomps, 5);
  assert.ok(Object.getOwnPropertyDescriptor(v, 'muted'), 'the hold is an own property of this element only');
  assert.ok(!Object.getOwnPropertyDescriptor(new FakeVideo(), 'muted'), 'nothing on the prototype changed');
  clip.onFocus(null);
  run();
  assert.equal(Object.getOwnPropertyDescriptor(v, 'muted'), undefined, 'the hold is gone');
  assert.equal(v.muted, true);
  v.muted = false; assert.equal(v.muted, false, 'the element behaves as before');
  assert.equal(madeOf(ctx, 'media').length, 1);
});

test('handover: a new element while focus holds lets the old one fade out, one is held, and a returning one is taken back', () => {
  const { ctx, mixer, clip, st, run } = rig({ mode: 'duck' });
  const a = new FakeVideo(), b = new FakeVideo();
  clip.onFocus({ ...focusOn(null), kind: 'still' });             // a still is watched: nothing to route
  assert.equal(clip.routed, false);
  clip.onFocus({ ...focusOn(a), kind: 'still' });                // the still melts into a clip on the same tile
  assert.equal(clip.element, a);
  assert.equal(mixer.duckState, 'duck');
  ctx.currentTime = 5;
  clip.onFocus(focusOn(b, 'b'));                                 // another tile
  assert.equal(clip.element, b);
  assert.equal(clip.leaving, 1);
  assert.equal(a.muted, false, 'a is only finishing its fade');
  assert.equal(clip.stats().handovers, 1);
  assert.equal(mixer.duckState, 'duck', 'the duck holds across a handover');
  // a comes back before its fade ends: taken back, b now fades out
  clip.onFocus(focusOn(a));
  assert.equal(clip.element, a);
  assert.equal(clip.stats().returned, 1);
  assert.deepEqual(elGain(ctx, a).gain.lastRamp(5), [1, CLIP_FADE.inS]);
  run();
  assert.equal(a.muted, false); assert.equal(b.muted, true);
  assert.equal(elGain(ctx, a).out.size, 1, 'a is still on the bus');
  // a change lane A forgot to announce is caught on the next frame
  clip.frame(focusOn(b, 'b'));
  assert.equal(clip.element, b);
  run();
  assert.equal(a.muted, true);
  // Clip sound switched off: let go with the fade; on again: taken again
  st.on = false; clip.frame(focusOn(b, 'b'));
  assert.equal(clip.routed, false); assert.equal(mixer.duckState, 'none');
  run();
  assert.equal(b.muted, true);
  st.on = true; clip.frame(focusOn(b, 'b'));
  assert.equal(clip.element, b); assert.equal(b.muted, false);
  // dispose leaves nothing unmuted and nothing on the bus
  clip.dispose();
  assert.equal(b.muted, true); assert.equal(a.muted, true);
  assert.equal(madeOf(ctx, 'media').map((s) => [...s.out][0]).filter((g) => g.out.size).length, 0);
});

test('an element another graph holds is refused once and not asked again every frame; silence is counted, not a fault', () => {
  const { ctx, clip, run } = rig();
  const bad = new FakeVideo();
  const orig = ctx.createMediaElementSource;
  ctx.createMediaElementSource = () => { throw new Error('already connected'); };
  for (let i = 0; i < 10; i++) clip.frame(focusOn(bad));
  assert.equal(clip.stats().refused, 1);
  assert.equal(bad.muted, true);
  ctx.createMediaElementSource = orig;
  const quiet = Object.assign(new FakeVideo(), { webkitAudioDecodedByteCount: 0, currentTime: 4 });
  clip.onFocus(focusOn(quiet, 'q'));
  assert.equal(hasAudio(quiet), false);
  clip.onFocus(null);
  run();
  assert.equal(clip.stats().silent, 1);
  assert.equal(hasAudio({ webkitAudioDecodedByteCount: 0, currentTime: 0.2 }), null, 'too early to tell');
  assert.equal(hasAudio({ webkitAudioDecodedByteCount: 900 }), true);
  assert.equal(hasAudio({ mozHasAudio: false }), false);
  assert.equal(hasAudio({ audioTracks: { length: 1 } }), true);
  assert.equal(hasAudio(null), null);
});

test('Clip sound and Clip volume are saved with the layers; a save from before wave 3 keeps its layers and drops the old clip level', () => {
  const storage = fakeStorage();
  storage.setItem(SAVE_KEY, JSON.stringify({ lofi: { on: true, level: 0.3, pick: 'ten-to-one' }, clip: { on: true, level: 0.8, pick: null } }));
  const old = loadState(storage);
  assert.equal(old.lofi.level, 0.3);
  assert.equal(old.clip.level, 0.35, 'the 0.8 nobody chose is not read back');
  const mx = createMixer({ ctx: fakeCtx(), storage });
  mx.setLevel('clip', 0.5);
  mx.setOn('clip', false);
  const saved = JSON.parse(storage.getItem(SAVE_KEY));
  assert.equal(saved.v, SAVE_VERSION);
  assert.deepEqual([saved.clip.on, saved.clip.level, saved.lofi.level], [false, 0.5, 0.3]);
  const again = createMixer({ ctx: fakeCtx(), storage });
  assert.equal(again.levelOf('clip'), 0.5);
  assert.equal(again.isOn('clip'), false);
  assert.equal(again.gainOf('clip'), 0);
  assert.equal(loadState(fakeStorage()).clip.level, 0.35, 'a fresh device starts at 35 percent');
});
