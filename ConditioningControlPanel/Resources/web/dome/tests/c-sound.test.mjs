import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createDome, ROOM } from '../core/state.js';
import { createMixer, dbToGain, LAYERS } from '../sound/mixer.js';
import { createClip, clipPoint, wantsRoute, duckFor } from '../sound/clip.js';
import { createBinaural, earsFor, stepPreset, BINAURAL } from '../sound/binaural.js';
import { parseTracks, urlsFor, nextIndex, createLofi, LOFI } from '../sound/lofi.js';
import { createBeat, bpmFor, POPS, CUE_FILES, SWAP_CHOICES, PAGE_CHOICES } from '../sound/effects.js';
import { fakeCtx, fakeStorage, madeOf, FakeNode } from './c-fakes.mjs';

/* Clip sound, binaural, lo-fi and the pulse (lane C points 2, 4, 5 and 6), against a recording fake AudioContext.
 * Nothing here can say how any of it sounds; only the owner's ear in the headset can. */

const here = path.dirname(fileURLToPath(import.meta.url));

test('clip: a focused video is routed to the clip bus, unmuted only once captured; duck takes the layers 12 dB down', () => {
  const ctx = fakeCtx();
  const mixer = createMixer({ ctx, storage: fakeStorage() });
  const anchor = { position: { x: 0, y: 0, z: 0 } };
  let mode = 'duck';
  const timers = [];
  const clip = createClip({ ctx, bus: mixer.bus('clip'), mixer, anchor, getMode: () => mode,
    setTimer: (f) => { timers.push(f); return timers.length; }, clearTimer: () => {} });
  const runTimers = () => { while (timers.length) timers.shift()(); };
  const v1 = { muted: true }, v2 = { muted: true };
  const f1 = { id: 'a', kind: 'video', dir: { x: 0, y: 0, z: -1 }, distance: 3, pinned: false, media: v1 };
  ctx.currentTime = 3;
  clip.onFocus(f1);
  clip.frame(f1);
  assert.equal(clip.routed, true);
  assert.equal(v1.muted, false);
  assert.equal(mixer.duckState, 'duck');
  for (const n of LAYERS) assert.ok(Math.abs(mixer.bus(n).gain.lastRamp(3)[0] - mixer.gainOf(n)) < 1e-9 && mixer.bus(n).gain.lastRamp(3)[1] === 0.4);
  assert.ok(Math.abs(mixer.gainOf('lofi') - mixer.levelOf('lofi') * dbToGain(-12)) < 1e-9);
  assert.deepEqual(anchor.position, { x: 0, y: ROOM.centreY, z: -3 });
  // a second tile: the first fades out and is muted again when its fade ends; only one clip is ever held
  clip.onFocus({ ...f1, id: 'b', media: v2 });
  assert.equal(v2.muted, false);
  assert.equal(clip.element, v2);
  runTimers();
  assert.equal(v1.muted, true);
  assert.equal(madeOf(ctx, 'media').length, 2);
  // the same element again reuses its capture (createMediaElementSource is once per element)
  clip.onFocus({ ...f1, media: v1 });
  assert.equal(madeOf(ctx, 'media').length, 2);
  // a still tile, or release: the clip goes, the layers come back up
  clip.onFocus({ id: 'c', kind: 'still', dir: f1.dir, distance: 3, media: null });
  runTimers();
  assert.equal(clip.routed, false);
  assert.equal(mixer.duckState, 'none');
  assert.equal(v1.muted, true); assert.equal(v2.muted, true);
  // solo and off
  mode = 'solo'; clip.onFocus(f1); assert.equal(mixer.duckState, 'solo'); assert.equal(mixer.gainOf('speech'), 0);
  mode = 'off'; clip.onFocus(f1); runTimers(); assert.equal(clip.routed, false); assert.equal(v1.muted, true); assert.equal(mixer.duckState, 'none');
  assert.equal(wantsRoute(f1, 'off'), false);
  assert.equal(duckFor('duck', false), 'none');
  assert.deepEqual(clipPoint({ dir: { x: 1, y: 0, z: 0 }, distance: 2 }, {}), { x: 2, y: ROOM.centreY, z: 0 });
});

test('binaural: two sines on a 174 Hz carrier, the right a beat above, into a merger and the bus, never a panner', () => {
  const ctx = fakeCtx();
  const bus = ctx.createGain();
  const b = createBinaural({ ctx, bus, preset: '6' });
  assert.equal(b.running, false, 'nothing runs while the layer is off');
  b.setOn(true);
  const n = b.nodes();
  assert.equal(n.oscL.frequency.value, 174);
  assert.equal(n.oscR.frequency.value, 180);
  assert.ok(n.bed.out.has(bus));
  assert.equal(madeOf(ctx, 'panner').length + madeOf(ctx, 'stereo').length, 0);
  assert.equal(n.bed.gain.value, BINAURAL.gainMax);
  ctx.currentTime = 1;
  b.step(1);
  assert.equal(b.preset.key, '10');
  assert.deepEqual(n.oscR.frequency.lastRamp(1), [184, 2]);
  assert.deepEqual(earsFor('4'), { left: 174, right: 178, beatHz: 4 });
  assert.equal(stepPreset('4', -1).key, '10');
  assert.equal(stepPreset('nope', 1).key, '10', 'an unknown preset reads as 6 Hz');
  b.setOn(false);
  b.tick(1); assert.equal(b.running, true, 'held through the mixer\'s 2 s fade');
  b.tick(1.5); assert.equal(b.running, false);
  assert.ok(n.oscL.stopped && n.oscR.stopped);
});

test('lo-fi: the 38 tracks read from tracks.js, the local copy first and media.cclabs.app second', () => {
  const text = fs.readFileSync(path.join(here, '..', '..', 'fuzz', 'assets', 'lofi', 'tracks.js'), 'utf8');
  const tracks = parseTracks(text);
  assert.equal(tracks.length, 38);
  assert.deepEqual(urlsFor(tracks.find((t) => t.id === 'ten-to-one')), ['/__lofi/ten-to-one.mp3', 'https://media.cclabs.app/tc/lofi/v1/ten-to-one.mp3']);
  assert.equal(nextIndex(37, 1, 38), 0);
  assert.equal(nextIndex(0, -1, 38), 37);
  assert.deepEqual(parseTracks('nothing'), []);
});

test('lo-fi: next crossfades over 2 s onto the idle deck, a dead local file falls to the remote one, the end of a track rolls on', () => {
  const ctx = fakeCtx();
  const els = [];
  const makeAudio = () => {
    const ls = {};
    const el = { ls, paused: true, src: '', currentTime: 0, duration: NaN, addEventListener: (t, f) => { ls[t] = f; },
      play() { this.paused = false; return Promise.resolve(); }, pause() { this.paused = true; }, removeAttribute() {}, load() {} };
    els.push(el);
    return el;
  };
  const tracks = [{ id: 'a', title: 'A', src: 'audio/a.mp3' }, { id: 'b', title: 'B', src: 'audio/b.mp3' }, { id: 'c', title: 'C', src: 'audio/c.mp3' }];
  const seen = [];
  const lofi = createLofi({ ctx, bus: ctx.createGain(), tracks, startId: 'b', makeAudio, onTrack: (t) => seen.push(t.id) });
  lofi.setOn(true);
  assert.equal(lofi.current().id, 'b');
  assert.equal(els[0].src, '/__lofi/b.mp3');
  els[0].ls.error();                                     // not in the installed app: the remote copy
  assert.equal(els[0].src, LOFI.remoteBase + 'b.mp3');
  ctx.currentTime = 10;
  lofi.step(1);
  assert.equal(lofi.current().id, 'c');
  assert.deepEqual(lofi.decks[1].gain.gain.lastRamp(10), [1, 2]);
  assert.deepEqual(lofi.decks[0].gain.gain.lastRamp(10), [0, 2]);
  // the playing track nears its end: the next one starts the crossfade 2.2 s before it
  els[1].duration = 100; els[1].currentTime = 97.9;
  lofi.tick(0.1);
  assert.equal(lofi.current().id, 'a');
  assert.deepEqual(seen, ['b', 'c', 'a']);
  lofi.step(-1);
  assert.equal(lofi.current().id, 'c');
  lofi.dispose();
});

test('the pulse: 84 a minute at depth 0, 60 at depth 1, on the audio clock', () => {
  assert.equal(bpmFor(0), 84);
  assert.equal(bpmFor(1), 60);
  assert.equal(bpmFor(0.5), 72);
  const ctx = fakeCtx();
  const dome = createDome({ depth: 0 });
  const beats = [];
  dome.on('beat', (b) => beats.push(b));
  const beat = createBeat({ ctx, dome });
  for (let i = 0; i <= 600; i++) { ctx.currentTime = i / 60; beat.tick(); }   // 10 s at 60 frames a second
  assert.ok(beats.length >= 13 && beats.length <= 14, String(beats.length));   // 84 a minute = 14 in 10 s
  dome.setDepth(1);
  const n = beats.length;
  for (let i = 601; i <= 1200; i++) { ctx.currentTime = i / 60; beat.tick(); }
  assert.ok(beats.length - n >= 9 && beats.length - n <= 11, String(beats.length - n));
  assert.ok(beats[beats.length - 1].strength > beats[0].strength);
  ctx.state = 'suspended';
  const m = beats.length;
  for (let i = 1201; i <= 1500; i++) { ctx.currentTime = i / 60; beat.tick(); }
  assert.equal(beats.length, m, 'a held context holds the pulse');
});

test('effects: the three CCP pops only (never Burst.mp3), and every cue choice starts with off', () => {
  assert.deepEqual(POPS, ['Pop.mp3', 'Pop2.mp3', 'Pop3.mp3']);
  assert.ok(!JSON.stringify(CUE_FILES).includes('Burst'));
  assert.equal(SWAP_CHOICES[0], 'off');
  assert.equal(PAGE_CHOICES[0], 'off');
  for (const k of [...SWAP_CHOICES, ...PAGE_CHOICES]) if (k !== 'off') assert.ok(CUE_FILES[k], k);
  assert.ok(new FakeNode('x'));
});
