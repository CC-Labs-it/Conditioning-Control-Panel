// Lane QUIET (owner in the headset, 2026-12-10: "while trying out a session: first of all we should turn off the
// lofi"). The dome's lo-fi is Drift's: the hush holds it while Drift sleeps (a Session, Play, the doors) and plays it
// again where it stood when Drift wakes, and the sound context stays suspended asleep whatever asks it to run. The
// player's own lo-fi switch and level are never touched. Node proves the wiring with the real keeper, hush and lo-fi
// layer; whether it is silent in the headset is the owner's ear.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createKeeper, ownerFromStack } from '../keeper.js';
import { installHush } from '../hush.js';
import { createHouse } from '../contract.js';
import { mountDrift } from '../drift.js';
import { createDome } from '../../core/state.js';
import { createLofi } from '../../sound/lofi.js';
import { THREE, fakeXr } from './fakes.mjs';

test('a play() that comes in through the hush is named by the frames under the hush, never by the house\'s owner closure', () => {
  const through = (caller) => ['Error',
    '    at classify (http://h/dome/house/keeper.js:60:40)',
    '    at Object.owner (http://h/dome/house/keeper.js:85:20)',
    '    at owner (http://h/dome/house/main.js:120:50)',      // installHush({ owner: () => keeper.owner() })
    '    at remember (http://h/dome/house/hush.js:95:10)',
    '    at HTMLAudioElement.play (http://h/dome/house/hush.js:102:5)',
    `    at load (http://h${caller}:126:20)`,
    '    at main (http://h/dome/house/main.js:300:3)'].join('\n');
  assert.equal(ownerFromStack(through('/dome/sound/lofi.js')), 'drift', 'the lo-fi decks are Drift\'s');
  assert.equal(ownerFromStack(through('/dome/sound/speech.js')), 'drift');
  assert.equal(ownerFromStack(through('/dome/cut/stream/index.js')), 'cut');
  assert.equal(ownerFromStack(through('/dome/feed/media.js')), null, 'the room\'s tiles stay nobody\'s');
  assert.equal(ownerFromStack(through('/dome/house/still.js')), null, 'a play the house asks for itself is nobody\'s');
});

/** Media elements as node fakes: play, pause, the events the lo-fi layer listens to. */
function fakeMedia() {
  const proto = {
    play() { this.paused = false; this.plays = (this.plays || 0) + 1; return Promise.resolve(); },
    pause() { this.paused = true; },
    addEventListener() {}, removeEventListener() {},
  };
  const make = () => { const el = Object.create(proto); Object.assign(el, { paused: true, ended: false, src: '', currentTime: 0, duration: 180 }); return el; };
  return { proto, make };
}
function fakeCtx() {
  const param = () => ({ value: 0, cancelScheduledValues() {}, setValueAtTime(v) { this.value = v; }, linearRampToValueAtTime(v) { this.value = v; } });
  const node = () => ({ gain: param(), connect() {}, disconnect() {} });
  return { currentTime: 0, createGain: node, createMediaElementSource: () => node() };
}
const TRACKS = [{ id: 'a', title: 'A', station: 's', src: 'audio/a.mp3', duration: 180 }, { id: 'b', title: 'B', station: 's', src: 'audio/b.mp3', duration: 180 }];

test('the real lo-fi layer under the real keeper and hush: held while Drift sleeps, where it stood on wake, its switch untouched', () => {
  const { proto, make } = fakeMedia();
  const keeper = createKeeper();
  // the house's own wiring (dome/house/main.js): the owner asked through a closure in the house's folder
  const hush = installHush({ proto, owner: () => keeper.owner(), audioNode: null, audioCtx: null });
  try {
    const lofi = createLofi({ ctx: fakeCtx(), bus: {}, tracks: TRACKS, startId: 'a', makeAudio: make });
    lofi.setOn(true);   // the first play() is the lo-fi layer's own (dome/sound/lofi.js)
    const deck = lofi.decks[0].el;
    assert.equal(deck.paused, false, 'Drift\'s bed plays');
    assert.equal(hush.stats().known, 1);
    hush.sleep('drift');   // a Session or Play: Drift asleep
    assert.equal(deck.paused, true, 'the lo-fi deck is held while Drift sleeps');
    assert.equal(hush.stats().held, 1);
    lofi.step(1);          // a crossfade asked for meanwhile: the other deck waits too
    assert.equal(lofi.decks[1].el.paused, true, 'a play() asked while Drift sleeps waits');
    hush.freeze(); hush.thaw();   // a card over the run: the thaw never wakes Drift's bed
    assert.equal(deck.paused, true);
    assert.equal(lofi.stats().on, true, 'the player\'s lo-fi switch is not touched');
    hush.wake('drift');
    assert.equal(deck.paused, false, 'back in Drift it plays again');
    assert.equal(hush.stats().held, 0);
  } finally { hush.dispose(); }
});

test('Drift\'s sound context stays suspended while Drift sleeps, whatever asks it to run, and runs again on wake', async () => {
  const xr = fakeXr();
  const dome = createDome();
  const house = createHouse();
  const scene = new THREE.Group();
  const ls = new Set();
  const ctx = {
    state: 'running', resumes: 0,
    addEventListener: (n, fn) => { if (n === 'statechange') ls.add(fn); },
    set(s) { if (ctx.state === s) return; ctx.state = s; for (const fn of [...ls]) fn(); },
    suspend() { ctx.set('suspended'); }, resume() { ctx.resumes++; ctx.set('running'); },
  };
  const lane = { async mount() { return { ctx, dispose() {} }; } };
  const h = await mountDrift({ THREE, renderer: {}, scene, world: scene, xr, dome, media: {}, boot: {}, house, switches: { familyOff: () => true },
    keeper: createKeeper({ classify: () => 'drift' }), lanes: ['sound'], importLane: async () => lane });
  assert.equal(ls.size, 1, 'Drift listens to its context');
  h.sleep();
  assert.equal(ctx.state, 'suspended');
  ctx.resume();   // the sound lane's own resume on a gesture, or anything else
  assert.equal(ctx.state, 'suspended', 'asleep it goes still again at once');
  h.wake();
  assert.equal(ctx.state, 'running');
  ctx.suspend(); ctx.resume();
  assert.equal(ctx.state, 'running', 'awake, a resume stands');
  h.dispose();
  ctx.suspend(); ctx.resume();
  assert.equal(ctx.state, 'running', 'disposed, Drift leaves it alone');
});
