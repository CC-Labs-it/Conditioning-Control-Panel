// node --test dome/cut/tests/   the contract's own behaviour: the grid maths, the beat cursor, the phases
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createCut, makeGrid, beatAt, beatCount, beatTime, ONBEAT_S } from '../core/contract.js';

test('an even grid counts and times its beats', () => {
  const g = makeGrid({ bpm: 120, offset: 1 });
  assert.equal(beatCount(g, 0.5), 0);
  assert.equal(beatCount(g, 1), 1);
  assert.equal(beatCount(g, 2.01), 3);
  assert.equal(beatTime(g, 4), 3);
  const b = beatAt(g, 1.45);
  assert.equal(b.nearest, 1);
  assert.ok(Math.abs(b.err + 0.05) < 1e-9);
});

test('a listed grid is searched, and ends', () => {
  const g = makeGrid({ bpm: 100, beats: [2, 1, 3.5], source: 'file' });
  assert.deepEqual(g.beats, [1, 2, 3.5]);
  assert.equal(beatCount(g, 2), 2);
  assert.equal(beatTime(g, 3), null);
  assert.equal(beatAt(g, 3.4).nearest, 2);
});

test('the free clock runs only in play and emits each beat once', () => {
  const cut = createCut();
  const beats = [];
  cut.on('beat', (b) => beats.push(b.n));
  cut.tick(1);
  assert.equal(cut.time(), 0);
  cut.setPhase('play');
  for (let i = 0; i < 100; i++) cut.tick(0.02);   // 2 s at 100 BPM: beats 0..3 (0, 0.6, 1.2, 1.8); beat 0 is the start itself
  assert.deepEqual(beats, [1, 2, 3]);
});

test('a seek emits nothing, and a handed clock is used', () => {
  const cut = createCut();
  let t = 0;
  const beats = [];
  cut.on('beat', (b) => beats.push(b.n));
  cut.setClock(() => t);
  cut.setPhase('play');
  t = 30; cut.tick(0.016);
  assert.equal(beats.length, 0);
  t = 30.61; cut.tick(0.016);
  assert.equal(beats.length, 1);
  t = 5; cut.tick(0.016);
  assert.equal(beats.length, 1);
});

test('judge names a time on the beat', () => {
  const cut = createCut();
  cut.setGrid({ bpm: 120, offset: 0, source: 'file' });
  assert.equal(cut.judge(1.0 + ONBEAT_S / 2).onBeat, true);
  assert.equal(cut.judge(1.25).onBeat, false);
});

test('the plan is kept sorted and the score resets', () => {
  const cut = createCut();
  cut.setPlan([{ at: 4, popAt: 5, az: 0, el: 0, cards: [] }, { at: 1, popAt: 2, az: 0, el: 0, cards: [] }]);
  assert.equal(cut.plan[0].at, 1);
  cut.score.score = 50; cut.reset();
  assert.equal(cut.score.score, 0);
});

test('round 2: the level, the words and the live lists', () => {
  const cut = createCut();
  let seen = 0;
  cut.on('words', () => { seen++; });
  cut.on('level', () => { seen++; });
  cut.setWords([{ id: 'b', text: 'drop', showAt: 9, flyAt: 10, cutAt: 11 }, { id: 'a', text: 'sink', showAt: 2, flyAt: 3, cutAt: 4 }]);
  assert.equal(cut.words[0].id, 'a');
  cut.setWords([]);
  assert.equal(cut.words, null);
  cut.setLevel({ format: 'cut-level/2' });
  assert.equal(cut.level.format, 'cut-level/2');
  assert.equal(seen, 3);
  assert.equal(cut.live.blades.length, 3);
  assert.equal(cut.live.blades[2].hand, 'mouse');
  assert.equal(cut.live.cards.n, 0);
  assert.equal(cut.live.cards.list.length, 28);
  assert.equal(cut.energy.snare, 0);
  cut.score.words = 4; cut.reset();
  assert.equal(cut.score.words, 0);
});

test('round 4: the aim, the live words and the live bubbles', () => {
  const cut = createCut();
  assert.equal(cut.live.aim.length, 3);
  assert.equal(cut.live.aim[1].hand, 'right');
  assert.equal(cut.live.words.list.length, 8);
  assert.equal(cut.live.bubbles.list.length, 12);
  assert.equal(cut.live.bubbles.n, 0);
});

test('round 9: the mode is a runtime value and an unknown one is play', async () => {
  const { MODES, THEATER } = await import('../core/contract.js');
  const cut = createCut();
  const seen = [];
  cut.on('mode', (m) => seen.push(m.mode + ':' + m.theater));
  assert.equal(cut.mode, 'play');
  assert.equal(cut.theater, false);
  cut.setMode('deeper'); cut.setMode('deeper'); cut.setMode('nonsense'); cut.setMode('bubbles');
  assert.deepEqual(seen, ['deeper:true', 'play:false', 'bubbles:true']);
  assert.deepEqual([...MODES], ['play', 'watch', 'bubbles', 'deeper']);
  assert.ok(!THEATER.kinds.includes('flash'));
});

test('round 9: the performance is stepped by the clock, ended by a seek, and cleaned on the way in', () => {
  const cut = createCut();
  let now = 0;
  cut.setClock(() => now);
  const go = (to) => { while (now < to - 1e-9) { now = Math.min(to, now + 0.1); cut.tick(0.1); } };
  const log = [];
  cut.on('cue', (c) => log.push('on ' + c.id + ' ' + c.cue));
  cut.on('cueend', (c) => log.push('off ' + c.id));
  cut.setShow([
    { id: 'b', at: 2, end: 6, cue: 'spiral', k: 3, ramp: 1 },
    { id: 'a', at: 1, end: 1, cue: 'text', text: ' sink ' },
    { id: 'x', at: 1.5, cue: 'nonsense' },
    { id: 'c', at: 9, end: 4, cue: 'shake', k: 0.5 },
  ]);
  assert.equal(cut.show.length, 3);
  assert.equal(cut.show[0].id, 'a');
  assert.equal(cut.show[0].text, 'sink');
  assert.equal(cut.show[1].k, 1);
  assert.equal(cut.show[2].end, 9);
  go(1.2);
  assert.deepEqual(log, [], 'nothing is stepped off the play phase');
  cut.setPhase('play');
  go(1.25);
  assert.deepEqual(log, [], 'what lies behind the start of play is not fired');
  go(2.1);
  assert.deepEqual(log, ['on b spiral']);
  go(6.05);
  assert.deepEqual(log, ['on b spiral', 'off b']);
  go(9.01);
  assert.deepEqual(log.slice(2), ['on c shake', 'off c'], 'a cue with no length starts and ends in one tick');
  log.length = 0;
  now = 2.5; cut.tick(0.016);
  assert.deepEqual(log, ['on b spiral'], 'a seek into a span rejoins it');
  go(2.6);
  assert.deepEqual(log, ['on b spiral']);
  go(9.02);
  assert.deepEqual(log, ['on b spiral', 'off b', 'on c shake', 'off c']);
  log.length = 0;
  now = 5.8; cut.tick(0.016);
  assert.deepEqual(log, [], 'a span with less than SHOW.rejoinS left is not rejoined');
  cut.setShow(null);
  assert.equal(cut.show, null);
});

test('round 10: the difficulty is a runtime value, easy by default, and harder means more', async () => {
  const { DIFFICULTIES, DIFFICULTY } = await import('../core/contract.js');
  const cut = createCut();
  const seen = [];
  cut.on('difficulty', (d) => seen.push(d.difficulty));
  assert.equal(cut.difficulty, 'easy');
  cut.setDifficulty('hard'); cut.setDifficulty('hard'); cut.setDifficulty('nonsense'); cut.setDifficulty('medium');
  assert.deepEqual(seen, ['hard', 'easy', 'medium']);
  assert.deepEqual([...DIFFICULTIES], ['easy', 'medium', 'hard']);
  assert.ok(DIFFICULTY.easy.targets >= 2, 'pass 25: easy deals at least twice the level own count');
  assert.ok(DIFFICULTY.medium.targets > DIFFICULTY.easy.targets && DIFFICULTY.hard.targets > DIFFICULTY.medium.targets);
  assert.ok(DIFFICULTY.hard.perBar > DIFFICULTY.medium.perBar && DIFFICULTY.medium.perBar > DIFFICULTY.easy.perBar);
  assert.ok(DIFFICULTY.hard.approach < DIFFICULTY.medium.approach && DIFFICULTY.medium.approach < 1);
});

test('round 11: the heads up picture is a cue, and substitutions are spaced', async () => {
  const { SHOW_CUES, SUB, MODES, makeShow } = await import('../core/contract.js');
  assert.ok(SHOW_CUES.includes('glitch') && SHOW_CUES.includes('spiral'));
  assert.ok(MODES.includes('bubbles'), 'the retired mode stays a value so nothing that names it breaks');
  assert.ok(SUB.gapS > SUB.maxS && SUB.maxS > SUB.minS && SUB.share > 0 && SUB.share < 0.5);
  const show = makeShow([{ id: 'g', at: 3, end: 6, cue: 'glitch', k: 0.5 }]);
  assert.equal(show[0].cue, 'glitch');
});
