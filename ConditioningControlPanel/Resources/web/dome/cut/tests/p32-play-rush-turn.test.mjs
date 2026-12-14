// Pass 32, lane PLAY, change 4 (the owner's pick "rush always starts on chain"): the Chain, Pierce, Stream rotation
// starts again at Chain at the start of every level (cut.reset(), which the stream lane calls before each run); the
// buff= address switch still pins one.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createCut, makeGrid, RUSH } from '../core/contract.js';

function setup() {
  const cut = createCut();
  const clock = { t: 0 };
  cut.setGrid(makeGrid({ bpm: 120, offset: 0 }));
  cut.setClock(() => clock.t);
  cut.setPhase('play');
  const go = (t) => { while (clock.t < t - 1e-9) { clock.t = Math.min(t, clock.t + 0.05); cut.tick(0.05); } };
  const hit = () => cut.emit('pop', { id: 'x', t: clock.t, onBeat: false, point: { x: 0, y: 0, z: -3 }, by: 'shot' });
  /** One Rush: answers its buff, then waits it out. */
  const rush = () => { for (let i = 0; i < RUSH.hits; i++) hit(); const k = cut.buff.kind; go(clock.t + RUSH.bars * 2 + 0.5); return k; };
  /** A new level, as the stream lane starts one: reset, the clock back to its start, play. */
  const level = () => { cut.setPhase('done'); cut.reset(); clock.t = 0; cut.resync(); cut.setPhase('play'); };
  return { cut, clock, rush, level };
}

test('every level opens on chain, whatever the last level\'s rotation reached', () => {
  const { rush, level } = setup();
  assert.deepEqual([rush(), rush()], ['chain', 'pierce'], 'the rotation inside one level');
  level();
  assert.equal(rush(), 'chain', 'the second level opens on chain');
  assert.equal(rush(), 'pierce');
  assert.equal(rush(), 'stream');
  level();
  assert.equal(rush(), 'chain', 'the third level opens on chain too');
});

test('the buff= switch still pins one across levels', () => {
  const { cut, rush, level } = setup();
  cut.pinBuff('stream');
  assert.equal(rush(), 'stream');
  level();
  assert.equal(rush(), 'stream', 'a pinned buff outlives the reset');
  cut.pinBuff(null);
  assert.equal(rush(), 'chain', 'unpinned, the rotation starts at chain (the pinned rush took no turn)');
});

test('the stream lane resets the contract before every run', () => {
  const here = path.dirname(fileURLToPath(import.meta.url));
  const src = fs.readFileSync(path.join(here, '..', 'stream', 'index.js'), 'utf8');
  const a = src.indexOf('async function start(');
  const b = src.indexOf('cut.setTrack({', a);
  assert.ok(a > 0 && b > a && src.slice(a, b).includes('cut.reset()'), 'start() calls cut.reset() before the track is set');
});
