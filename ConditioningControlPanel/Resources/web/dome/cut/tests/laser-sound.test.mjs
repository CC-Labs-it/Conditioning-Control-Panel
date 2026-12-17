// pass 24 (director): the Laser's own sounds (play/laserSound.js): the five picked files, the hum that follows the
// swing, one switch-on and one switch-off per laser, cuts that share a sound when they land together, and loops
// that fade by themselves when frame() stops being called.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { fileURLToPath } from 'node:url';
import { createLaserSound, humLook, LASER_FILES, LASER_SOUND } from '../play/laserSound.js';

function fakeAudio() {
  const log = [];
  let now = 0;
  const param = (name) => ({ value: 0, cancelScheduledValues(t) { log.push([name, 'cancel', t]); }, setTargetAtTime(v, t) { log.push([name, 'target', v, t]); } });
  const ctx = {
    get currentTime() { return now; },
    createGain() { return { gain: param('gain'), connect() {}, disconnect() {} }; },
    createStereoPanner() { return { pan: { value: 0 }, connect() {} }; },
    createBufferSource() {
      const s = { buffer: null, loop: false, playbackRate: param('rate'), connect() {}, start() { log.push(['start', s.buffer.name, s.loop]); }, stop() { log.push(['stop', s.buffer.name]); } };
      return s;
    },
    decodeAudioData(b, ok) { ok({ name: b.name }); },
  };
  return { ctx, log, tick(dt) { now += dt; } };
}
const settle = () => new Promise((r) => setTimeout(r, 5));
function make() {
  const a = fakeAudio();
  const fetchFn = (u) => Promise.resolve({ ok: true, arrayBuffer: () => Promise.resolve({ name: u.split('/').pop(), slice() { return this; } }) });
  const cut = { audio: { ready: true, ctx: a.ctx, sfx: { connect() {} } } };
  return { a, snd: createLaserSound({ cut, fetchFn }) };
}

test('the five picked files ship beside the game, without tags', () => {
  for (const k of ['on', 'hum', 'cut', 'fizz', 'off']) {
    const p = fileURLToPath(LASER_FILES[k]);
    assert.ok(fs.existsSync(p), k + ' file exists');
    const head = fs.readFileSync(p).subarray(0, 3).toString('latin1');
    assert.notEqual(head, 'ID3', k + ' carries no ID3 tag');
  }
});

test('the hum is quiet and low at rest, louder and higher in a full swing', () => {
  const rest = humLook(0), hot = humLook(1), over = humLook(5);
  assert.ok(hot.gain > rest.gain && hot.rate > rest.rate);
  assert.deepEqual(over, hot, 'the heat is clamped');
  assert.ok(hot.gain <= 0.5, 'the hum never shouts');
});

test('one switch-on, the loops, one switch-off', async () => {
  const { a, snd } = make();
  snd.frame(false); await settle();                       // decodes
  assert.equal(snd.stats().loaded, 5);
  snd.frame(true, 0.2, false); a.tick(0.016);
  snd.frame(true, 0.9, true); a.tick(0.016);
  snd.frame(true, 0.9, true); a.tick(0.016);
  snd.frame(false); a.tick(0.016);
  snd.frame(false);
  const starts = a.log.filter((e) => e[0] === 'start').map((e) => e[1] + (e[2] ? ' loop' : ''));
  assert.deepEqual(starts, ['laser-on.mp3', 'laser-hum.mp3 loop', 'laser-fizz.mp3 loop', 'laser-off.mp3']);
  const st = snd.stats();
  assert.equal(st.ons, 1); assert.equal(st.offs, 1);
});

test('every frame books the fade that a missing frame lets happen', async () => {
  const { a, snd } = make();
  snd.frame(false); await settle();
  snd.frame(true, 0.5, true);
  const targets = a.log.filter((e) => e[0] === 'gain' && e[1] === 'target');
  const later = targets.filter((e) => e[2] === 0 && e[3] >= LASER_SOUND.keepS - 1e-9);
  assert.ok(later.length >= 2, 'the hum and the fizz each book a fade to silence keepS ahead');
  assert.ok(a.log.some((e) => e[0] === 'gain' && e[1] === 'cancel'), 'the next frame can cancel the booking');
});

test('cuts that land together share one sound', async () => {
  const { a, snd } = make();
  snd.frame(false); await settle();
  assert.equal(snd.cut(0.2), true);
  assert.equal(snd.cut(-0.2), false, 'inside the gap');
  a.tick(LASER_SOUND.cutGapS + 0.01);
  assert.equal(snd.cut(0), true);
  assert.equal(snd.stats().cuts, 2);
});

test('no sound and no throw before the audio runs', () => {
  const snd = createLaserSound({ cut: { audio: null }, fetchFn: null });
  snd.frame(true, 1, true);
  assert.equal(snd.cut(0), false);
  snd.dispose();
});
