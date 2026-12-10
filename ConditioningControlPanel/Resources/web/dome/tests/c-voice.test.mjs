import test from 'node:test';
import assert from 'node:assert/strict';
import { FALL_DRIFT } from '../../dtrh/assets/barks/manifest.js';
import { voiceList, inDome, eligible, poolWeights, pickPool, gapFor, radiusFor, urlsFor, createSpeech, CHESHIRE_LINES, SPEECH } from '../sound/speech.js';
import { fakeCtx } from './c-fakes.mjs';

/* The speech layer's voice gate (lane C point 3): which voices this device may hear, which drift lines the dome
 * may speak, how often and how close. Recorded clips only; nothing here can say how a line sounds. */

test('the voices are the persona gate\'s sets plus the Cheshire', () => {
  assert.deepEqual(voiceList().map((v) => v.key), ['sissy', 'cheshire'], 'today Circe is held back (CIRCE_VO_READY false)');
  assert.deepEqual(voiceList([{ key: 'sissy' }, { key: 'circe' }]).map((v) => v.key), ['sissy', 'circe', 'cheshire']);
  assert.deepEqual(voiceList([{ key: 'bambi' }]).map((v) => v.key), ['sissy', 'cheshire'], 'an unknown set never opens a folder');
});

test('the dome speaks only the universal backbone: no chamber lines, no biome lines', () => {
  let total = 0;
  for (const pool of ['drift', 'sensory', 'descent', 'babble', 'resolve']) {
    const list = eligible(pool, 'sissy');
    assert.ok(list.length > 0, pool);
    for (const b of list) { assert.equal(b.region, undefined); assert.equal(b.biome, undefined); assert.equal(b.mod, 'sissy'); }
    assert.equal(list.length, FALL_DRIFT[pool].filter((b) => !b.region && !b.biome).length);
    total += list.length;
  }
  assert.equal(total, 96);
  assert.equal(inDome({ mod: 'circe', file: 'x', region: 2, biome: 'casino' }), false);
  assert.deepEqual(eligible('drift', 'circe').map((b) => b.file), eligible('drift', 'sissy').map((b) => b.file), 'circe falls back to the backbone, as driftChain does');
  assert.equal(eligible('drift', 'cheshire').length, 0);
  assert.equal(CHESHIRE_LINES.length, 11);
});

test('urls: the content pack first, the page\'s own path second', () => {
  const line = eligible('drift', 'sissy')[0];
  assert.deepEqual(urlsFor(line, 'sissy'), ['/__content/dtrh/assets/barks/sissy/' + line.file, '/dtrh/assets/barks/sissy/' + line.file]);
  assert.deepEqual(urlsFor('h_id4', 'cheshire'), ['/__content/dtrh/assets/vn/vo/cheshire/h_id4.mp3', '/dtrh/assets/vn/vo/cheshire/h_id4.mp3']);
});

test('one line every 12 to 25 s, sooner and closer with depth; sensory lines grow with depth', () => {
  for (let d = 0; d <= 1; d += 0.1) for (const r of [0, 0.5, 0.999]) { const g = gapFor(d, r); assert.ok(g >= 12 && g <= 25, `${d} ${r} ${g}`); }
  assert.ok(gapFor(0, 0.5) > gapFor(1, 0.5));
  assert.ok(Math.abs(gapFor(1, 0.5) - 12) < 0.01);
  assert.ok(radiusFor(0) > radiusFor(1));
  assert.equal(radiusFor(1), SPEECH.nearM);
  assert.ok(poolWeights(1).sensory > poolWeights(0).sensory);
  assert.equal(pickPool(0, 0), 'drift');
  assert.equal(pickPool(1, 0.999), 'sensory');
});

test('the layer: a line, then a gap in range, a resolve after 4 to 8 lines, never the same line twice running', () => {
  const ctx = fakeCtx();
  const played = [];
  const listeners = {};
  const el = { addEventListener: (t, f) => { listeners[t] = f; }, play() { played.push(this.src); return Promise.resolve(); }, pause() {}, removeAttribute() {}, duration: 3 };
  const pose = { x: 0, y: 1.2, z: 0, fx: 0, fy: 0, fz: -1 };
  let depth = 0.2;
  let seed = 1;
  const rand = () => { seed = (seed * 16807) % 2147483647; return (seed - 1) / 2147483646; };
  const sp = createSpeech({ ctx, bus: ctx.createGain(), pose, getDepth: () => depth, makeAudio: () => el, rand, sets: [{ key: 'sissy' }] });
  sp.setOn(true);
  for (let i = 0; i < 3000 && played.length < 30; i++) {
    sp.tick(0.5);
    if (sp.speaking && listeners.loadedmetadata) { listeners.loadedmetadata(); listeners.ended(); }
  }
  assert.ok(played.length >= 20, 'lines keep coming: ' + played.length);
  for (let i = 1; i < played.length; i++) assert.notEqual(played[i], played[i - 1]);
  assert.ok(sp.stats().resolves >= 2);
  assert.ok(played.every((u) => u.startsWith('/__content/dtrh/assets/barks/sissy/fall_')));
  // the whisper sits beside the head, closer as the session deepens
  const p = sp.where({ x: 0, y: 0, z: 0 });
  assert.ok(Math.abs(Math.hypot(p.x - pose.x, p.z - pose.z) - sp.radius) < 0.02);
  // the Cheshire speaks her own recordings
  sp.stepVoice(1);
  assert.equal(sp.voice.key, 'cheshire');
  for (let i = 0; i < 20; i++) sp.tick(0.5);
  assert.match(played[played.length - 1], /\/vn\/vo\/cheshire\/h_(gr|id)\d\.mp3$/);
  // a missing clip falls back to the second url, then the layer moves on
  const before = played.length;
  listeners.error();
  assert.equal(played.length, before + 1);
  assert.match(played[played.length - 1], /^\/dtrh\/assets\/vn\/vo\/cheshire\//);
  sp.dispose();
});
