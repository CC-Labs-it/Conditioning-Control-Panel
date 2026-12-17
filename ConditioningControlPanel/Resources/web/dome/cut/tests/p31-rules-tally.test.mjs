// Pass 31, lane RULES: the tally (score/tally.js) behind a run's accuracy and its pass line. A bubble or a card the
// player destroyed with a power-up (a mark's release, a chain, a pierce, the laser) is a hit like a shot; what went
// off by itself at the edge or passed uncut is passed; a theater pop (by 'beat', 'gaze', 'overdub') counts neither.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createCut } from '../core/contract.js';
import { createTally, PLAYER_BY } from '../score/tally.js';

function run() {
  const cut = createCut();
  cut.setTrack({ id: '123', title: 't', duration: 60 });
  cut.setPhase('play');
  return { cut, tally: createTally(cut) };
}

test('a target destroyed by a power-up is a hit: still, chain, pierce and laser count as a shot does', () => {
  const { cut, tally } = run();
  assert.deepEqual([...PLAYER_BY], ['shot', 'still', 'chain', 'pierce', 'laser']);
  let n = 0;
  for (const by of PLAYER_BY) {
    cut.emit('pop', { id: 'b' + n++, by, onBeat: true });
    cut.emit('cut', { id: 'c' + n++, by, onBeat: true });
  }
  cut.emit('cut', { id: 'c-old', onBeat: false });   // a cut with no by, as the deck's oldest callers send it
  assert.deepEqual(tally.read(), { hits: 11, passed: 0, dealt: 11 });
  tally.dispose();
});

test('a hold of eight marks and two targets that passed: accuracy is eight of ten, not none of two', () => {
  const { cut, tally } = run();
  for (let i = 0; i < 4; i++) cut.emit('pop', { id: 'b' + i, by: 'still', onBeat: true });
  for (let i = 0; i < 4; i++) cut.emit('cut', { id: 'c' + i, by: 'still', onBeat: true });
  cut.emit('pop', { id: 'e', by: 'edge' });
  cut.emit('miss', { id: 'm', kind: 'card' });
  assert.deepEqual(tally.read(), { hits: 8, passed: 2, dealt: 10 });
  tally.dispose();
});

test('what nobody shot passes, theater pops count neither way, and nothing counts outside a recordable play run', () => {
  const { cut, tally } = run();
  cut.emit('pop', { id: 'x', by: 'edge' });
  cut.emit('pop', { id: 'y', by: 'beat' });
  cut.emit('pop', { id: 'z', by: 'gaze' });
  cut.emit('pop', { id: 'o', by: 'overdub' });
  cut.emit('miss', { id: 'm', kind: 'card' });
  assert.deepEqual(tally.read(), { hits: 0, passed: 2, dealt: 2 });
  cut.setPhase('done');
  cut.emit('pop', { id: 'late', by: 'still' });
  assert.deepEqual(tally.read(), { hits: 0, passed: 2, dealt: 2 }, 'after the run nothing counts');
  cut.setPhase('play'); cut.setMode('watch');
  cut.emit('pop', { id: 'w', by: 'shot' });
  assert.equal(tally.read().hits, 0, 'a theater mode records nothing');
  tally.dispose();
});
