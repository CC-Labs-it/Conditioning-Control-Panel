// Lane CATALOGUE (round 11): the substitutions in the show list (take/track.js substitute, through showOf), no
// browser. Small made-up tracks only: a toy moment, a webcam span or a speak prompt may play as a spiral or a heads up
// picture ('glitch'), spaced by the contract's SUB, in turn starting with the spiral, the same on every remake.
import test from 'node:test';
import assert from 'node:assert/strict';
import { SUB, SHOW_CUES, makeShow } from '../core/contract.js';
import { showOf, substitute, trackToLevel, SUBS, TRACK, TRACK_FORMAT } from '../take/track.js';

const item = (start, effect_type, extra = {}) => ({ kind: 'Effect', start, duration: 0.5, effect_type, enabled: true, ...extra });
const haptic = (start, duration = 2, intensity = 0.7) => item(start, 'haptic', { duration, effect_intensity: intensity, effect_pattern_name: 'Pulse' });
const madeTrack = (items, more = {}) => ({ $schema: TRACK_FORMAT, version: 1, metadata: { name: 'made-up track', creator: 'maker' }, timeline_items: items, ...more });
const subsOf = (show) => show.filter((e) => (e.cue === 'spiral' || e.cue === 'glitch') && e.ramp === SUBS.ramp && e.text == null);

test('toy moments take turns as spiral then heads up picture, at their own start, k their strength, SUB.gapS apart', () => {
  // 100 s video: share budget 20 s; toys every 4 s from 10 s, each 2 s long
  const toys = [];
  for (let t = 10; t < 60; t += 4) toys.push(haptic(t, 2, 0.7));
  const { show, counts } = showOf(madeTrack(toys), { duration: 100 });
  const subs = subsOf(show);
  // a 2 s moment ends 2 s later, the next may start SUB.gapS after that end: 10, 18, 26, ... (every second toy)
  assert.deepEqual(subs.map((e) => [e.at, e.end, e.cue]), [[10, 12, 'spiral'], [18, 20, 'glitch'], [26, 28, 'spiral'], [34, 36, 'glitch'], [42, 44, 'spiral'], [50, 52, 'glitch'], [58, 60, 'spiral']]);
  for (const e of subs) { assert.equal(e.k, 0.7); assert.equal(e.ramp, SUBS.ramp); assert.equal(e.pattern, null); }
  // a picked toy is written only as its substitution, the others stay haptic
  assert.deepEqual(show.filter((e) => e.cue === 'haptic').map((e) => e.at), [14, 22, 30, 38, 46, 54]);
  assert.deepEqual([counts.sub.spiral, counts.sub.glitch, counts.sub.passed, counts.sub.why.gap], [4, 3, 6, 6]);
  assert.equal(counts.sub.share, 0.14);
  assert.equal(counts.haptic, 6);
  for (const e of show) assert.ok(SHOW_CUES.includes(e.cue));
  assert.equal(makeShow(show).length, show.length);
  // the same file on every remake
  assert.equal(JSON.stringify(showOf(madeTrack(toys), { duration: 100 })), JSON.stringify({ show, counts }));
});

test('the length is the moment\'s own held between SUB.minS and SUB.maxS, and cut at the video\'s end', () => {
  const { show } = showOf(madeTrack([haptic(5, 0.3), haptic(20, 12), haptic(40, 2.5), haptic(58.5, 3)]), { duration: 60 });
  const subs = subsOf(show);
  assert.deepEqual(subs.map((e) => [e.at, e.end]), [[5, 5 + SUB.minS], [20, 20 + SUB.maxS], [40, 42.5], [58.5, 60]]);
  // less than SUB.minS left before the end: passed over
  const late = showOf(madeTrack([haptic(59, 3)]), { duration: 60 });
  assert.equal(subsOf(late.show).length, 0);
  assert.equal(late.counts.sub.why.end, 1);
  assert.equal(late.counts.haptic, 1);
});

test('webcam spans and speak prompts are candidates too, keep their own entries, and take 0.6 with no strength', () => {
  const tr = madeTrack([item(30, 'speak', { duration: 3, effect_speak_target: 'yes' }), item(50, 'speak', { duration: 2, effect_speak_target: 'yes', effect_intensity: 0.9 })], {
    regions: [{ id: 'a', start: 10, end: 20, label: "Don't Blink" }],
    rules: [{ trigger: { type: 'blink_detected' }, action: { type: 'loop_region' }, region_constraint: 'a' }],
  });
  const { show, counts } = showOf(tr, { duration: 100 });
  assert.deepEqual(subsOf(show).map((e) => [e.at, e.end, e.cue, e.k]), [[10, 14, 'spiral', 0.6], [30, 33, 'glitch', 0.6], [50, 52, 'spiral', 0.9]]);
  assert.equal(show.filter((e) => e.cue === 'label').length, 1, 'the label stays');
  assert.equal(show.filter((e) => e.cue === 'say').length, 2, 'both says stay');
  assert.deepEqual([counts.sub.spiral, counts.sub.glitch, counts.sub.passed], [2, 1, 0]);
});

test('an authored spiral, drain or melt band keeps them SUB.gapS away; a run of flashes only while it runs', () => {
  const tr = madeTrack([
    item(20, 'overlay', { effect_overlay_kind: 'spiral', duration: 10, effect_opacity: 0.5 }),
    haptic(15, 2), haptic(33, 2), haptic(37, 2),   // 15..17 is within the gap before 20, 33 within the gap after 30, 37 is clear
    item(60, 'flash', { duration: 0.5 }), item(61, 'flash', { duration: 0.5 }), item(62, 'flash', { duration: 0.5 }), item(63, 'flash', { duration: 0.5 }),
    haptic(62, 2),   // inside the run: passed over
    haptic(64, 2),   // just after the run ends at 63.5 (and SUB.gapS after the sub at 37): picked
    item(80, 'overlay', { effect_overlay_kind: 'braindrain_melt', duration: 5 }), haptic(90, 2),   // melt ends 85, 90 is within the gap
  ]);
  const { show, counts } = showOf(tr, { duration: 200 });
  assert.deepEqual(subsOf(show).map((e) => [e.at, e.cue]), [[37, 'spiral'], [64, 'glitch']]);
  assert.equal(counts.sub.why.cover, 4);
  // two lone flashes are not a run
  const two = showOf(madeTrack([item(10, 'flash'), item(11, 'flash'), haptic(10.5, 2)]), { duration: 100 });
  assert.equal(subsOf(two.show).length, 1);
});

test('together they cover at most SUB.share of the video; past that none are picked', () => {
  const toys = [];
  for (let t = 1; t < 59; t += 10) toys.push(haptic(t, 4));   // 1, 11, 21, 31, 41, 51: 4 s each, 10 s apart
  const { show, counts } = showOf(madeTrack(toys), { duration: 60 });   // budget 12 s: three of them
  assert.equal(subsOf(show).length, Math.floor(SUB.share * 60 / 4));
  assert.equal(counts.sub.why.share, 6 - 3);
  assert.ok(counts.sub.share <= SUB.share);
  assert.equal(counts.haptic, 3);
});

test('substitute is pure on rows: nothing picked leaves the rows as they were', () => {
  const rows = [{ at: 1, end: 2, cue: 'text', k: 1, ramp: 0, text: 'a', pattern: null }];
  const out = substitute(rows, { duration: 30 });
  assert.deepEqual(out.rows, rows);
  assert.deepEqual([out.counts.spiral, out.counts.glitch, out.counts.passed, out.counts.share], [0, 0, 0, 0]);
});

test('no target pops in the first TRACK.firstS seconds, authored or filled, and the early ones are counted', () => {
  const beats = [];
  for (let t = 0; t < 60; t += 0.5) beats.push(t);
  const plan = [0.5, 1, 1.5, 4, 8].map((p) => ({ type: 'bubble', kind: 'spiral', at: Math.max(0, p - 0.42), popAt: p, az: 0, el: 0, cards: [] }));
  const level = { format: 'cut-level/2', id: '1234', duration: 60, grid: { bpm: 120, offset: 0, beats, beatsPerBar: 4, sections: [], source: 'file' },
    onsets: { kick: beats.map((t) => [t, 0.8]), snare: [], hat: [] }, drops: [], builds: [], plan };
  const tr = madeTrack([item(0.5, 'subliminal', { effect_text: 'alpha' }), item(1.5, 'flash'), item(3, 'subliminal', { effect_text: 'beta' }), item(30, 'flash')]);
  const out = trackToLevel({ track: tr, level, info: { id: '1234', title: 't', author: 'a' } });
  const pops = [...out.plan.map((e) => e.popAt), ...out.words.map((w) => w.popAt)];
  assert.ok(pops.length >= 3);
  assert.ok(pops.every((t) => t >= TRACK.firstS), JSON.stringify(pops));
  assert.equal(out.counts.track.early, 2);
  assert.deepEqual(out.words.map((w) => w.text), ['beta']);
});

test('the shooter\'s plan, words, sections and drops are the same whatever the substitutions do', () => {
  const plain = madeTrack([item(4, 'subliminal', { effect_text: 'alpha' }), item(8, 'flash'), item(12, 'overlay', { effect_overlay_kind: 'spiral', duration: 6 })]);
  const toyed = madeTrack([...plain.timeline_items, haptic(30, 2), haptic(40, 2)]);
  const beats = [];
  for (let t = 0; t < 60; t += 0.5) beats.push(t);
  const level = () => ({ format: 'cut-level/2', id: '1234', duration: 60, grid: { bpm: 120, offset: 0, beats, beatsPerBar: 4, sections: [], source: 'file' },
    onsets: { kick: beats.map((t) => [t, 0.8]), snare: [], hat: [] }, drops: [], builds: [], plan: [{ type: 'bubble', kind: 'spiral', at: 0.58, popAt: 1, az: 10, el: 5, cards: [] }] });
  const a = trackToLevel({ track: plain, level: level(), info: { id: '1234', title: 't', author: 'a' } });
  const b = trackToLevel({ track: toyed, level: level(), info: { id: '1234', title: 't', author: 'a' } });
  assert.ok(subsOf(b.show).length >= 1);
  for (const k of ['plan', 'words', 'sections', 'drops']) assert.equal(JSON.stringify(b[k]), JSON.stringify(a[k]), k);
  assert.ok(b.showInfo.counts.sub.spiral >= 1);
});
