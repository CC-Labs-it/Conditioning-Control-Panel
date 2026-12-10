// Lane HOUSE (round 9): the sync lane hands the performance in (sync/hand.js chooseLevel, showFor, gridFor) and a
// catalogue track with no beat analysis keeps following the sound live instead of the converter's made-up grid.
// Made-up levels only.
import test from 'node:test';
import assert from 'node:assert/strict';
import { chooseLevel, gridFor, showFor } from '../sync/hand.js';
import { createCut, makeShow } from '../core/contract.js';

const show = [
  { id: 's0', at: 1.5, end: 1.7, cue: 'text', k: 1, ramp: 0, text: 'hello', pattern: null },
  { id: 's1', at: 4, end: 14, cue: 'spiral', k: 0.6, ramp: 2, text: null, pattern: null },
  { id: 's2', at: 6, end: 7.5, cue: 'haptic', k: 0.8, ramp: 0, text: null, pattern: 'Pulse' },
];
const trackLevel = (extra = {}) => ({
  format: 'cut-hand/1', id: '100', grid: { bpm: 120, offset: 0, beatsPerBar: 4 }, plan: [{ at: 1, popAt: 1.4 }], words: [],
  handInfo: { from: 'track', title: 't' }, sections: [{ t: 0, kind: 'intro', energy: 0.4 }, { t: 20, kind: 'drop', energy: 0.9 }], show, ...extra,
});
const analysed = { format: 'cut-level/2', id: '100', grid: { bpm: 128, offset: 0.2, beats: [0.2, 0.67, 1.14], beatsPerBar: 4, sections: [{ t: 0, kind: 'intro', energy: 0.5 }] }, plan: [] };

test('a track level carries its show list over the analysed level, and on its own', () => {
  const over = chooseLevel({ analysed, hand: trackLevel(), want: true, id: '100' });
  assert.equal(over.source, 'hand');
  assert.deepEqual(over.level.show, show);
  assert.equal(over.level.gridless, undefined, 'an analysed grid is a real one');
  assert.equal(over.level.grid.bpm, 128);
  const bare = chooseLevel({ analysed: null, hand: trackLevel(), want: true, id: '100' });
  assert.deepEqual(bare.level.show, show);
  const none = chooseLevel({ analysed, hand: trackLevel({ show: undefined }), want: true, id: '100' });
  assert.equal(none.level.show, undefined, 'a level made before round 9 has no show');
});

test('showFor: the performance only in deeper; every other mode hands in null', () => {
  const lv = chooseLevel({ analysed, hand: trackLevel(), want: true, id: '100' }).level;
  assert.equal(showFor('deeper', lv), show);
  for (const m of ['play', 'watch', 'bubbles']) assert.equal(showFor(m, lv), null, m);
  assert.equal(showFor('deeper', null), null);
  assert.equal(showFor('deeper', { ...lv, show: [] }), null);
  assert.equal(showFor('deeper', analysed), null, 'an analysed level alone has no show');
});

test('a catalogue track with no beat analysis is gridless: the stand-in pulse with its sections, then the live grid', () => {
  const r = chooseLevel({ analysed: null, hand: trackLevel(), want: true, id: '100' });
  assert.equal(r.level.gridless, true);
  assert.match(r.why, /live/);
  const g0 = gridFor(r.level);
  assert.equal(g0.source, 'pulse', 'never the converter\'s made-up 120 BPM file grid');
  assert.notEqual(g0.bpm, 120);
  assert.deepEqual(g0.sections.map((s) => s.t), [0, 20], 'the author\'s named regions still drive the tone');
  const live = { bpm: 131, offset: 0.31, beats: null, beatsPerBar: 4, sections: [], source: 'analysis' };
  const g1 = gridFor(r.level, live);
  assert.equal(g1.bpm, 131);
  assert.equal(g1.source, 'analysis');
  assert.deepEqual(g1.sections.map((s) => s.t), [0, 20]);
  // a hand take with no analysed level keeps its own grid (its taps were snapped to it)
  const take = chooseLevel({ analysed: null, hand: trackLevel({ handInfo: {} }), want: true, id: '100' });
  assert.equal(take.level.gridless, undefined);
  assert.equal(gridFor(take.level).bpm, 120);
  // an analysed level is laid as it is, and with no level the live grid is
  const lv = chooseLevel({ analysed, hand: trackLevel(), want: true, id: '100' }).level;
  assert.equal(gridFor(lv), lv.grid);
  assert.equal(gridFor(null, live), live);
});

test('handed to the contract in deeper, the show steps cue and cueend on the clock', () => {
  const cut = createCut();
  let t = 0;
  cut.setClock(() => t);
  cut.setMode('deeper');
  const lv = chooseLevel({ analysed, hand: trackLevel(), want: true, id: '100' }).level;
  cut.setShow(showFor(cut.mode, lv));
  assert.deepEqual(cut.show, makeShow(show));
  const got = [];
  cut.on('cue', (e) => got.push('cue ' + e.cue));
  cut.on('cueend', (e) => got.push('end ' + e.cue));
  cut.setPhase('play');
  for (t = 0; t <= 15; t += 0.25) cut.tick(0.25);
  assert.deepEqual(got, ['cue text', 'end text', 'cue spiral', 'cue haptic', 'end haptic', 'end spiral']);
  cut.setMode('watch');
  cut.setShow(showFor(cut.mode, lv));
  assert.equal(cut.show, null);
});
