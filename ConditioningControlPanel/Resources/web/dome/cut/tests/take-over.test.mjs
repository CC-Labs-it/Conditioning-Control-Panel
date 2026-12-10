// Lane OVER (round 8): a take recorded OVER a catalogue level, merged into it (take/over.js), no browser. A made-up
// catalogue level made the way the real ones are (take/track.js on a made-up track and analysed level of an even 120
// BPM grid: a beat 0.5 s, a sixteenth 0.125 s), then made-up presses over it: a press within a sixteenth of a target of
// its kind is that target (his aim moves it), every other press is added and none is dropped by the per bar cap, and
// the level's own targets, words, sections, drops and author line are kept; the result loads as the page loads it.
import test from 'node:test';
import assert from 'node:assert/strict';
import { PLAY, makeGrid } from '../core/contract.js';
import { trackToLevel, TRACK, TRACK_FORMAT } from '../take/track.js';
import { TAKE_FORMAT, HAND_FORMAT } from '../take/level.js';
import { overToHand, unionTargets, overOf, isBase, OVER } from '../take/over.js';
import { buildTake, overOfLevel, playItSearch, againSearch, makeTap } from '../take/record.js';
import { chooseLevel } from '../sync/hand.js';
import { checkLevel } from '../sync/level.js';
import { planHandWords } from '../words/plan.js';

const BEAT = 0.5;
function madeLevel(duration = 60) {
  const beats = [];
  for (let t = 0; t < duration; t += BEAT) beats.push(Math.round(t * 1000) / 1000);
  return {
    format: 'cut-level/2', id: '1234', duration,
    grid: { bpm: 120, offset: 0, beats, beatsPerBar: 4, sections: [{ t: 0, kind: 'intro', energy: 0.4 }], source: 'file' },
    onsets: { kick: beats.map((t) => [t, 0.8]), snare: [], hat: [] },
    drops: [{ t: 32, bar: 16, strength: 0.8 }], builds: [], plan: [],
  };
}
const item = (start, effect_type, extra = {}) => ({ kind: 'Effect', start, duration: 0.5, effect_type, enabled: true, ...extra });
const level = madeLevel();
/** The catalogue level: a word at 4 s, a card at 8 s, a spiral bubble at 12 s, a named region, a shake. */
const base = trackToLevel({
  track: { $schema: TRACK_FORMAT, metadata: { name: 'made', creator: 'nobody' },
    timeline_items: [item(4, 'subliminal', { effect_text: 'sink' }), item(8, 'flash'), item(12, 'overlay', { effect_overlay_kind: 'spiral' }),
      { kind: 'Rule', start: 20, duration: 0.5, trigger: { type: 'time_reached', time: 20 }, action: { type: 'screen_shake', intensity: 0.6 } }],
    regions: [{ id: 1, start: 0, end: 30, label: 'Intro' }, { id: 2, start: 30, end: 60, label: 'Climax' }] },
  level, info: { id: '1234', title: 'made track', author: 'maker a', catalogue: 'c-1' },
});
const tap = (t, hand, button, az = null, el = null) => ({ t, hand, button, az, el });
const takeOver = (taps) => ({ format: TAKE_FORMAT, video: '1234', length: 60, grid: { bpm: 120, offset: 0 }, over: { level: 'track', catalogue: 'c-1' }, taps });

test('the base: a catalogue level is one a take can be recorded over, and a take says what it was recorded over', () => {
  assert.equal(isBase(base), true);
  assert.equal(isBase({ ...base, handInfo: { from: 'take' } }), false);
  assert.equal(isBase(null), false);
  assert.deepEqual(overOf({ over: { level: 'track', catalogue: 'c-1' } }), { level: 'track', catalogue: 'c-1' });
  assert.equal(overOf({ over: { level: 'hand' } }), null);
  assert.equal(overOf({}), null);
  assert.equal(OVER.sameBeats, 0.25, 'a sixteenth');
});

test('the union: a press of one kind within a sixteenth of a target of that kind is that target, his aim moves it; other kinds stay two', () => {
  const baseCard = base.plan.find((e) => e.type === 'card' && e.from !== 'fill');
  const baseBubble = base.plan.find((e) => e.kind === 'spiral');
  const hand = overToHand({ take: takeOver([
    tap(baseCard.popAt + 0.1, 'left', 'trigger', -20, 12),     // a card press 100 ms off the level's card, aimed: the same card, moved
    tap(baseBubble.popAt - 0.05, 'right', 'trigger'),           // a bubble press on the level's spiral, not aimed: the same bubble, left where it is
    tap(baseCard.popAt, 'right', 'trigger', 5, 5),              // a bubble press on the card's beat: another kind, a new bubble
    tap(30, 'right', 'trigger', 8, 9),                          // a bubble press far from anything: a new bubble at his aim
  ]), base, level, n: 2 });
  const merge = hand.counts.merge;
  assert.equal(merge.same, 2); assert.equal(merge.moved, 1); assert.equal(merge.added, 2);
  const card = hand.plan.find((e) => e.type === 'card' && Math.abs(e.popAt - baseCard.popAt) < 1e-6);
  assert.deepEqual(card.aim, { az: -20, el: 12 });
  assert.equal(card.az, -20); assert.equal(card.el, 12);
  assert.equal(card.cutAt, baseCard.cutAt, 'its time is the level\'s own');
  assert.equal(card.cards[0].cutAt, baseCard.cards[0].cutAt);
  const spiral = hand.plan.find((e) => e.kind === 'spiral');
  assert.equal(spiral.popAt, baseBubble.popAt, 'the level\'s own bubble keeps its kind and time');
  assert.equal(spiral.aim, undefined, 'no aim of his, so it stays where the play lane spreads it');
  assert.equal(hand.plan.filter((e) => e.from === 'take').length, 2);
  const far = hand.plan.find((e) => e.from === 'take' && Math.abs(e.popAt - 30) < 0.2);
  assert.deepEqual(far.aim, { az: 8, el: 9 });
  assert.equal(hand.plan.length, base.plan.length + 2, 'every target of the level is kept');
});

test('a press just past a sixteenth is its own target, and each target of the level answers one press at most', () => {
  const baseCard = base.plan.find((e) => e.type === 'card' && e.from !== 'fill');
  // the snap would pull a press back onto the beat, so the press lands on a hat a sixteenth and a bit away from the card
  const lv = { ...level, onsets: { kick: level.onsets.kick, snare: [], hat: [[baseCard.popAt + 0.16, 0.5], [baseCard.popAt + 0.375, 0.5]] } };
  // a few presses right on beats far from the level's targets keep the offset estimate at zero
  const steady = [44, 44.5, 45, 45.5].map((t) => tap(t, 'right', 'trigger'));
  const h1 = overToHand({ take: takeOver([...steady, tap(baseCard.popAt + 0.16, 'left', 'trigger')]), base, level: lv, n: 1 });
  assert.equal(h1.offsetS, 0);
  assert.equal(h1.counts.merge.same, 0, JSON.stringify(h1.counts.merge));
  assert.equal(h1.counts.merge.added, 5, JSON.stringify(h1.counts.merge));
  const h2 = overToHand({ take: takeOver([...steady, tap(baseCard.popAt + 0.1, 'left', 'trigger')]), base, level, n: 1 });
  assert.equal(h2.counts.merge.same, 1, 'within a sixteenth: the same card');
  const u =unionTargets(base, { plan: [{ ...baseCard, popAt: baseCard.popAt - 0.1, from: 'x' }, { ...baseCard, popAt: baseCard.popAt + 0.1, from: 'y' }], words: [] }, BEAT);
  assert.equal(u.counts.same, 1); assert.equal(u.counts.added, 1, 'the second press near the same card is a target of its own');
});

test('his presses survive the per bar cap: a wall of presses in one bar are all kept beside the level\'s own', () => {
  const t0 = 40;   // a bar with nothing of the level in it
  const taps = [];
  for (let k = 0; k < 8; k++) taps.push(tap(t0 + k * BEAT * 0.5, k % 2 ? 'left' : 'right', 'trigger'));
  const hand = overToHand({ take: takeOver(taps), base, level, n: 3 });
  const inBar = hand.plan.filter((e) => e.from === 'take');
  assert.equal(inBar.length, 8, 'eight presses an eighth apart, two kinds: none merged, none capped');
  assert.ok(inBar.length > TRACK.capPerBar);
});

test('the rest of the level is kept: its words, sections, drops, duration, and the author line, which also names his take', () => {
  const hand = overToHand({ take: takeOver([tap(50, 'right', 'a')]), base, level, n: 4 });
  assert.equal(hand.format, HAND_FORMAT); assert.equal(hand.id, '1234'); assert.equal(hand.take, 4);
  assert.deepEqual(hand.sections, base.sections);
  assert.ok(hand.sections.length >= 2);
  assert.deepEqual(hand.drops, base.drops);
  assert.equal(hand.duration, base.duration);
  for (const w of base.words) assert.ok(hand.words.some((x) => x.text === w.text && x.popAt === w.popAt), 'the level\'s word ' + w.text);
  assert.equal(hand.words.length, base.words.length + 1);
  const his = hand.words.find((w) => w.from === 'take');
  assert.equal(his.text.toLowerCase(), 'sink','with no heard word near, his word takes the level\'s own words first');
  assert.equal(hand.handInfo.from, 'track'); assert.equal(hand.handInfo.author, 'maker a'); assert.equal(hand.handInfo.title, 'made track');
  assert.equal(hand.handInfo.take, 4); assert.equal(hand.handInfo.over, 'track');
  // it loads the way the page loads a hand level, and the words lane places exactly its words
  const pick = chooseLevel({ analysed: level, hand, want: true, id: '1234' });
  assert.equal(pick.source, 'hand');
  assert.equal(checkLevel(pick.level).ok, true, checkLevel(pick.level).why);
  assert.equal(pick.level.handInfo.take, 4);
  assert.deepEqual(pick.level.grid.sections, hand.sections.length ? pick.level.grid.sections : level.grid.sections);
  assert.equal(planHandWords({ words: pick.level.handWords, grid: makeGrid(pick.level.grid), plan: pick.level.plan }).length, hand.words.length);
});

test('a take with no level under it, or over a level that is missing, is made as any take', () => {
  const plain = { ...takeOver([tap(10, 'right', 'trigger')]) };
  delete plain.over;
  const a = overToHand({ take: plain, base, level, n: 1 });
  assert.equal(a.handInfo, undefined); assert.equal(a.plan.length, 1);
  const b = overToHand({ take: takeOver([tap(10, 'right', 'trigger')]), base: null, level, n: 1 });
  assert.equal(b.counts.over, 'missing'); assert.equal(b.plan.length, 1);
  const c = overToHand({ take: { ...takeOver([tap(10, 'right', 'trigger')]), video: '999' }, base, level, n: 1 });
  assert.equal(c.counts.over, 'missing', 'a level of another video is never a base');
});

test('the record page: the take says it was recorded over the catalogue level only under overdub; play it and again keep to it', () => {
  const lvTrack = { hand: true, handInfo: { from: 'track', catalogue: 'c-1' } };
  assert.deepEqual(overOfLevel(true, lvTrack), { level: 'track', catalogue: 'c-1' });
  assert.equal(overOfLevel(false, lvTrack), null, 'a blank take');
  assert.equal(overOfLevel(true, { hand: true, handInfo: { take: 2 } }), null, 'his own take is never a base');
  assert.equal(overOfLevel(true, null), null);
  const t = buildTake({ video: 1234, length: 10, taps: [makeTap(1, 'right', 'trigger', null)], grid: makeGrid({ bpm: 120 }), over: overOfLevel(true, lvTrack) });
  assert.deepEqual(t.over, { level: 'track', catalogue: 'c-1' });
  assert.equal('over' in buildTake({ video: 1, length: 1, taps: [], grid: null }), false);
  // "play it" plays the merged level (hand=1), "again" records over the catalogue level again
  assert.equal(playItSearch('?record=1&over=1&level=track&v=1234&len=full', '1234', null), '?v=1234&len=full&hand=1');
  assert.equal(againSearch('?record=1&over=1&v=1234&len=full', '1234', null, true), '?record=1&over=1&v=1234&len=full&level=track');
  assert.equal(againSearch('?record=1&over=1&level=track&v=1234', '1234', null, false), '?record=1&v=1234&len=full');
  assert.equal(againSearch('?v=1&hand=1', '1', 300, true), '?v=1&record=1&over=1&level=track&len=300');
});
