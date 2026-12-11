import test from 'node:test';
import assert from 'node:assert/strict';
import { createMixer } from '../sound/mixer.js';
import { createEffects, SNAP_FILES, SNAP_CHOICES, SNAP_DEFAULT, POP_LEVEL } from '../sound/effects.js';
import { fakeCtx, fakeStorage, madeOf } from './c-fakes.mjs';

/* The subliminal's snap (wave 2, lane B, in the sound lane's placed-effect path): recorded files only, decoded up
 * front, played quietly at the word, and silent when switched off. It proves the wiring and the numbers against a
 * recording fake AudioContext; whether the snap sounds right, and how loud, is only the owner's ear. */

function fakeTHREE() {
  class Object3D { constructor() { this.position = { set(x, y, z) { this.x = x; this.y = y; this.z = z; } }; this.parent = null; } updateMatrixWorld() {} }
  return { Object3D };
}
const world = { add(o) { o.parent = world; }, remove(o) { o.parent = null; } };

async function setup(choice = SNAP_DEFAULT) {
  const asked = [];
  globalThis.fetch = async (u) => { asked.push(u); return { ok: true, arrayBuffer: async () => new ArrayBuffer(8) }; };
  const ctx = fakeCtx();
  const mixer = createMixer({ ctx, storage: fakeStorage() });
  let snap = choice;
  const fx = createEffects({ ctx, THREE: fakeTHREE(), world, space: null, mixer, getSnap: () => snap });
  await fx.snapsReady;
  return { ctx, mixer, fx, asked, set: (v) => { snap = v; } };
}

test('the snap: the two recorded candidates and off, finger first; quieter than a pop; never Burst.mp3', () => {
  assert.deepEqual(SNAP_CHOICES, ['finger', 'ripple', 'off']);
  assert.equal(SNAP_DEFAULT, 'finger');
  for (const k of Object.keys(SNAP_FILES)) {
    const [urls, secs, where, level] = SNAP_FILES[k];
    assert.ok(urls.length && urls.every((u) => /\.mp3$/.test(u) && !/Burst/i.test(u)), k);
    assert.ok(secs > 0 && secs <= 1.0 && where.length > 10);
    assert.ok(level > 0 && level < 0.3, k + ' plays quietly');
  }
  assert.ok(SNAP_FILES.finger[3] > POP_LEVEL * 0.5, 'still heard beside the pops');
});

test('the snap is decoded up front and plays once at the word, through the fx bus, and not at all when off', async () => {
  const s = await setup('finger');
  assert.ok(s.asked.includes('/__dome/sfx/finger-snap.mp3') && s.asked.includes('/__sfx/snap.mp3'), 'both decoded when the sound mounts');
  const before = madeOf(s.ctx, 'buffer').length;
  s.fx.snap({ point: { x: 0, y: 1.2, z: -1.8 }, kind: 'word', frames: 2 });
  const src = madeOf(s.ctx, 'buffer');
  assert.equal(src.length, before + 1);
  assert.ok(src.at(-1).started, 'it plays at once, on the word\'s first frame');
  assert.equal(s.fx.stats().snaps, 1);
  s.set('off');
  s.fx.snap({ point: { x: 0, y: 1.2, z: -1.8 } });
  assert.equal(madeOf(s.ctx, 'buffer').length, before + 1, 'off is silent');
  s.set('ripple');
  s.fx.snap({ point: { x: 0, y: 1.2, z: -1.8 } });
  assert.equal(s.fx.stats().snaps, 2);
  s.fx.snap(null);
  assert.equal(s.fx.stats().snaps, 2, 'no point, no snap');
  s.fx.dispose();
});
