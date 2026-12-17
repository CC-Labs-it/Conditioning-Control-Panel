// node --test dome/cut/tests/   pass 29 (the owner: "lets add some screenshake for when the cards or bubble hit us ,
// and an sfx"): a target that reaches the player unshot tells the lanes ('struck'), the jolt is bigger and longer than
// a shot's and none at low motion, and the thud is CCP's own recording.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { createCut, makeGrid } from '../core/contract.js';
import { STRUCK, struckAmp, shakeAt, shakeAmp, SHAKE } from '../play/rules.js';
import { STRUCK_FILE, STRUCK_SOUND, createSound } from '../play/sound.js';

function setup() {
  const cut = createCut();
  const clock = { t: 0 };
  cut.setGrid(makeGrid({ bpm: 120, offset: 0 }));
  cut.setClock(() => clock.t);
  cut.setPhase('play');
  const told = [];
  cut.on('struck', (e) => told.push(e));
  return { cut, told };
}

test('a bubble that goes off by itself and a card that arrives uncut both say struck, with what hit and where', () => {
  const { cut, told } = setup();
  cut.emit('pop', { id: 'b', by: 'edge', onBeat: false, point: { x: 0.4, y: 0, z: -1 } });
  cut.emit('miss', { id: 'c', kind: 'card', point: { x: -0.3, y: 0.1, z: -0.6 } });
  assert.deepEqual(told.map((e) => e.by), ['bubble', 'card']);
  assert.equal(told[0].point.x, 0.4); assert.equal(told[1].point.x, -0.3);
  // a shot bubble, a missed press and a word that melts are not a hit
  cut.emit('pop', { id: 'p', by: 'shot', onBeat: true, point: { x: 0, y: 0, z: -3 } });
  cut.emit('shot', { hand: 'right', hit: null });
  cut.emit('miss', { id: 'w', kind: 'word' });
  assert.equal(told.length, 2);
  // every hit says it, with or without a streak to lose
  cut.emit('miss', { id: 'c2', kind: 'card' });
  assert.equal(told.length, 3); assert.equal(told[2].point, null);
});

test('the hit jolt is bigger and longer than a shot\'s, a card more than a bubble, none at low motion or with the shake off', () => {
  assert.ok(struckAmp('card') > shakeAmp('cut', true) * 2, 'reads as a hit, not a shot');
  assert.ok(struckAmp('card') > struckAmp('bubble') && struckAmp('bubble') > 0);
  assert.ok(STRUCK.lifeS >= SHAKE.lifeS * 2 && STRUCK.lifeS <= 0.4, 'longer, and gone inside 0.4 s');
  assert.equal(struckAmp('card', 'soft', true), 0, 'low motion');
  assert.equal(struckAmp('card', 'off'), 0);
  assert.ok(struckAmp('card', 'strong') <= STRUCK.maxM && struckAmp('card', 'strong') > struckAmp('card'));
  // with the video's own share (SHAKE.screenK more than the field) a card moves the screen under 1.5 degrees at 5 m
  const screenDeg = Math.atan(struckAmp('card', 'strong') * (1 + SHAKE.screenK) / 5) * 180 / Math.PI;
  assert.ok(screenDeg < 1.5, 'screen ' + screenDeg);
  // the shape takes the jolt's own life: zero at both ends, alive between, and a shot's shape is what it was
  assert.equal(shakeAt(0, STRUCK.lifeS), 0); assert.equal(shakeAt(STRUCK.lifeS, STRUCK.lifeS), 0);
  assert.ok(Math.abs(shakeAt(STRUCK.lifeS * 0.2, STRUCK.lifeS)) > 0.3);
  assert.ok(Math.abs(shakeAt(0.2, STRUCK.lifeS)) > 0, 'still moving after a shot\'s jolt would be over');
  assert.equal(shakeAt(0.2), 0);
  assert.equal(shakeAt(SHAKE.lifeS * 0.2), shakeAt(SHAKE.lifeS * 0.2, SHAKE.lifeS));
});

test('the thud is CCP\'s own recording, lighter and higher for a bubble, and plays once the buffer is in', async () => {
  assert.equal(STRUCK_FILE, '/__sounds/chaos/thud.mp3');
  const file = fileURLToPath(new URL('../../../../sounds/chaos/thud.mp3', import.meta.url));
  // a web-only sparse tree carries no Resources/sounds: the check runs where the folder is checked out
  if (existsSync(fileURLToPath(new URL('../../../../sounds/', import.meta.url)))) assert.ok(existsSync(file), 'Resources/sounds/chaos/thud.mp3 ships with the app');
  assert.ok(STRUCK_SOUND.bubbleGain < STRUCK_SOUND.cardGain && STRUCK_SOUND.bubbleRate > STRUCK_SOUND.cardRate);
  const started = [];
  const node = () => ({ gain: { value: 1 }, pan: { value: 0 }, connect() {}, disconnect() {} });
  const ctx = {
    currentTime: 0,
    createGain: node, createStereoPanner: node,
    createBufferSource: () => { const s = { buffer: null, playbackRate: { value: 1 }, connect() {}, start(t) { started.push({ rate: s.playbackRate.value, t }); } }; return s; },
    decodeAudioData: (b, ok) => ok({ duration: 1 }),
  };
  const fetched = [];
  const fetchFn = (u) => { fetched.push(u); return Promise.resolve({ ok: true, arrayBuffer: () => Promise.resolve(new ArrayBuffer(8)) }); };
  const cut = { audio: { ready: true, ctx, sfx: node() } };
  const sound = createSound({ cut, fetchFn });
  assert.ok(fetched.includes(STRUCK_FILE));
  assert.equal(sound.struck('card'), false, 'nothing before the buffer is decoded');
  sound.warm();
  for (let i = 0; i < 6; i++) await new Promise((r) => setTimeout(r, 0));
  assert.equal(sound.stats().struckLoaded, true);
  assert.equal(sound.struck('card', -0.5), true);
  assert.equal(sound.struck('bubble', 0.5), true);
  assert.deepEqual(started.map((s) => s.rate), [STRUCK_SOUND.cardRate, STRUCK_SOUND.bubbleRate]);
  assert.equal(sound.stats().thuds, 2);
});
