// Pass 31 (lane HOUSE): a sound file that fails to load leaves the game silent and running. The pops, the shot tick,
// the thud and the two ready chimes (play/sound.js) are each asked for once; a refused fetch, a 404, a network error
// and a file the browser cannot decode each leave that sound out, never throw, and the others still play.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createSound, createChimes, POP_FILES, SHOT_FILE, STRUCK_FILE, CHIME_FILES } from '../play/sound.js';

function fakeCut() {
  const started = [];
  const p = () => ({ value: 0, setValueAtTime() {}, cancelScheduledValues() {}, linearRampToValueAtTime() {} });
  const ctx = {
    currentTime: 0,
    createGain() { return { gain: p(), connect() {}, disconnect() {} }; },
    createStereoPanner() { return { pan: p(), connect() {} }; },
    createBufferSource() { const s = { buffer: null, playbackRate: p(), connect() {}, start() { started.push(s.buffer.name); }, stop() {} }; return s; },
    decodeAudioData(b, ok, bad) { if (b.name === 'garbage') bad(new Error('EncodingError')); else ok({ name: b.name, duration: 1 }); },
  };
  return { cut: { audio: { ready: true, ctx, sfx: { connect() {} }, music: null } }, started };
}
const settle = () => new Promise((r) => setTimeout(r, 10));
const body = (name) => ({ name, slice() { return this; } });

/** A fetch where each address fails its own way. */
function failing(map) {
  return (u) => {
    const how = map[u];
    if (how === 'throw') return Promise.reject(new TypeError('Failed to fetch'));
    if (how === '404') return Promise.resolve({ ok: false, status: 404, arrayBuffer: () => Promise.resolve(body('404 page')) });
    if (how === 'garbage') return Promise.resolve({ ok: true, arrayBuffer: () => Promise.resolve(body('garbage')) });
    return Promise.resolve({ ok: true, arrayBuffer: () => Promise.resolve(body(u.split('/').pop())) });
  };
}

test('every sound file missing: the hits, the tick and the thud are silent and nothing throws', async () => {
  const all = Object.fromEntries([...POP_FILES, SHOT_FILE, STRUCK_FILE].map((u) => [u, '404']));
  const { cut, started } = fakeCut();
  const s = createSound({ cut, fetchFn: failing(all) });
  s.warm(); await settle(); s.warm(); await settle();
  assert.equal(s.hit('pop'), false);
  assert.equal(s.hit('cut', { rate: 1.2, onBeat: true }), false);
  assert.equal(s.shot(0.3), false);
  assert.equal(s.struck('card'), false);
  assert.deepEqual(started, []);
  assert.equal(s.stats().loaded, 0);
  assert.ok(s.stats().failed >= 5, 'each failure counted');
  s.dispose();
});

test('one pop file broken, one refused, the shot tick undecodable: the rest still play', async () => {
  const { cut, started } = fakeCut();
  const s = createSound({ cut, fetchFn: failing({ [POP_FILES[0]]: 'throw', [POP_FILES[1]]: 'garbage', [SHOT_FILE]: 'garbage' }) });
  s.warm(); await settle();
  assert.equal(s.stats().loaded, 1, 'Pop3 alone');
  assert.equal(s.hit('pop'), true);
  assert.equal(s.hit('word'), true, 'a word plays three copies of the one pop left');
  assert.equal(s.shot(), false, 'no tick');
  assert.equal(s.struck('bubble'), true, 'the thud still plays');
  assert.ok(started.every((n) => n === 'Pop3.mp3' || n === 'thud.mp3'), started.join());
});

test('the ready chimes missing: play() says no, hush() and dispose() still run', async () => {
  const { cut, started } = fakeCut();
  const c = createChimes({ cut, fetchFn: failing({ [CHIME_FILES.slow]: '404', [CHIME_FILES.laser]: 'garbage' }) });
  c.warm(); await settle();
  assert.equal(c.play('slow'), false);
  assert.equal(c.play('laser'), false);
  c.hush();
  assert.equal(c.stats().loaded, 0);
  assert.equal(c.stats().refused, 2);
  assert.deepEqual(started, []);
  c.dispose();
});

test('no fetch at all (a host with none) and no sound context: silent, no throw', () => {
  const s = createSound({ cut: { audio: null }, fetchFn: null });
  assert.equal(s.hit('pop'), false); assert.equal(s.shot(), false); assert.equal(s.struck('card'), false);
  const c = createChimes({ cut: { audio: null }, fetchFn: null });
  assert.equal(c.play('slow'), false); c.hush(); c.dispose(); s.dispose();
});
