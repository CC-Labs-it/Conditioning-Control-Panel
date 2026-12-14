// node --test dome/cut/tests/p31-fx-laser-sound-out.test.mjs   pass 31 (FX, review): the Laser's sounds have an out.
// laserSound.frame() is called only while the level plays, so a laser that was on when the level ended (or when the
// player went back to the doors) left the sound's "on" memory set: the first frame of the NEXT level, with no laser,
// played laser-off.mp3 out of nowhere. Leaving 'play' now quiets the laser's sounds without playing anything.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createLaserSound } from '../play/laserSound.js';
import { stage, mountIt, frames, HAND } from './stage-harness.mjs';

function fakeAudio() {
  const log = [];
  let now = 0;
  const param = () => ({ value: 0, cancelScheduledValues() {}, setTargetAtTime() {}, setValueAtTime() {}, linearRampToValueAtTime() {}, exponentialRampToValueAtTime() {} });
  const node = () => ({ gain: param(), pan: param(), frequency: param(), Q: param(), connect() {}, disconnect() {} });
  const ctx = {
    get currentTime() { return now; },
    createGain: node, createStereoPanner: node, createBiquadFilter: node, createDynamicsCompressor: node,
    createBufferSource() {
      const s = { buffer: null, loop: false, playbackRate: param(), detune: param(), connect() {}, disconnect() {}, start() { log.push(['start', s.buffer && s.buffer.name, s.loop]); }, stop() {} };
      return s;
    },
    decodeAudioData(b, ok) { ok({ name: b && b.name, duration: 1 }); },
  };
  return { ctx, log, tick(dt) { now += dt; } };
}
const settle = () => new Promise((r) => setTimeout(r, 5));
const named = (u) => Promise.resolve({ ok: true, arrayBuffer: () => Promise.resolve({ name: String(u).split('/').pop(), slice() { return this; } }) });

test('quiet() forgets the beam without playing the switch-off, and the next level starts silent', async () => {
  const a = fakeAudio();
  const snd = createLaserSound({ cut: { audio: { ready: true, ctx: a.ctx, sfx: { connect() {} } } }, fetchFn: named });
  snd.frame(false); await settle();
  snd.frame(true, 0.2, false); a.tick(0.016);
  snd.frame(true, 0.2, false); a.tick(0.016);
  snd.quiet();                                  // the level ends with the beam out
  a.tick(2);
  snd.frame(false); snd.frame(false);           // the next level, no laser
  const starts = a.log.filter((e) => e[0] === 'start').map((e) => e[1]);
  assert.deepEqual(starts.filter((n) => n === 'laser-off.mp3'), [], 'no switch-off out of nowhere');
  assert.equal(snd.stats().humOn, false);
  // a laser in the next level still plays its own switch-on
  snd.frame(true, 0, false);
  assert.equal(a.log.filter((e) => e[0] === 'start' && e[1] === 'laser-on.mp3').length, 2);
});

test('through the play lane: a level that ends with the laser out leaves the next level silent', async () => {
  const s = stage('');
  const a = fakeAudio();
  const had = globalThis.fetch;
  globalThis.fetch = (u) => named(u);
  s.cut.audio = { ready: true, ctx: a.ctx, sfx: { connect() {}, disconnect() {} }, music: { connect() {}, disconnect() {} } };
  let h;
  try {
    h = await mountIt(s);
    await frames(s, h, 0.2);
    s.cut.flowDev({ laseron: true });
    h.api.beam(HAND, { x: 0, y: 0.1, z: -1 });
    await frames(s, h, 0.3);
    const ons = () => a.log.filter((e) => e[0] === 'start' && e[1] === 'laser-on.mp3').length;
    const offs = () => a.log.filter((e) => e[0] === 'start' && e[1] === 'laser-off.mp3').length;
    assert.equal(ons(), 1, 'the beam switched on with its sound');
    s.cut.flowDev({});                          // the dev hold off: the laser now runs as in play
    assert.equal(s.cut.laser.on, true, 'the beam is still out as the level ends');
    s.cut.setPhase('done');                     // the level ends with the beam out
    await frames(s, h, 0.3);
    h.api.beam(null);
    const before = offs();
    s.cut.setPhase('play');                     // the next level
    await frames(s, h, 0.5);
    assert.equal(s.cut.laser.on, false);
    assert.equal(offs(), before, 'the next level plays no laser-off of the last one');
  } finally {
    globalThis.fetch = had;
    if (h) h.dispose();
  }
});
