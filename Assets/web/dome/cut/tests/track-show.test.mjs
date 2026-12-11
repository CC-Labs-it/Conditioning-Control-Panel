// Lane STAGE (round 9): the performance of 'deeper', the level file's show list (take/track.js showOf), no browser.
// Small made-up tracks only: every authored moment at the author's own time with its length, strength and ramp, the
// cue names of the contract, webcam spans as labels, the dropped families counted, and the shooter's own fields of
// the level unchanged by it.
import test from 'node:test';
import assert from 'node:assert/strict';
import { SHOW_CUES, makeShow, createCut } from '../core/contract.js';
import { momentsOf, showOf, trackToLevel, readableLabel, WEBCAM_LABELS, SHOW_TRACK, TRACK_FORMAT } from '../take/track.js';

const item = (start, effect_type, extra = {}) => ({ kind: 'Effect', start, duration: 0.5, effect_type, enabled: true, ...extra });
const madeTrack = (items, more = {}) => ({ $schema: TRACK_FORMAT, version: 1, metadata: { name: 'made-up track', creator: 'maker' }, timeline_items: items, ...more });
function madeLevel(duration = 60) {
  const beats = [];
  for (let t = 0; t < duration; t += 0.5) beats.push(Math.round(t * 1000) / 1000);
  return { format: 'cut-level/2', id: '1234', duration, grid: { bpm: 120, offset: 0, beats, beatsPerBar: 4, sections: [], source: 'file' },
    onsets: { kick: beats.map((t) => [t, 0.8]), snare: [], hat: [] }, drops: [], builds: [],
    plan: [{ type: 'bubble', kind: 'spiral', at: 0.58, popAt: 1, az: 10, el: 5, cards: [] }] };
}

test('each kind of moment maps to its cue, on the author\'s own time with its length, never snapped', () => {
  const tr = madeTrack([
    item(1.13, 'subliminal', { effect_text: '  alpha   beta ', duration: 0.2, effect_intensity: 0.8 }),
    item(2.07, 'flash', { duration: 0.8 }),
    item(3.01, 'overlay', { effect_overlay_kind: 'spiral', duration: 9.9, effect_opacity: 0.6 }),
    item(4.2, 'overlay', { effect_overlay_kind: 'braindrain', duration: 7, effect_opacity: 0.5 }),
    item(5.3, 'overlay', { effect_overlay_kind: 'braindrain_melt', duration: 8, effect_opacity: 0.4 }),
    item(6.4, 'overlay', { effect_overlay_kind: 'pink_filter', duration: 1.2, effect_opacity: 0.3 }),
    item(7.5, 'haptic', { duration: 1.5, effect_intensity: 0.6, effect_pattern_name: 'Throb' }),
    item(8.6, 'bubble', { duration: 16 }),
    item(9.7, 'speak', { duration: 6, effect_speak_target: 'yes' }),
    item(10.8, 'flash', { enabled: false }),
  ], { rules: [
    { trigger: { type: 'time_reached', time: 11.9 }, action: { type: 'screen_shake', duration_ms: 500, intensity: 0.5 } },
    { trigger: { type: 'time_reached', time: 12.3 }, action: { type: 'seek', to: 0 } },
    { trigger: { type: 'time_reached', time: 12.4 }, action: { type: 'set_intensity', value: 1 } },
    { trigger: { type: 'time_reached', time: 12.5 }, action: { type: 'play_audio', path: 'x' } },
  ], haptic_tracks: [{ events: [{ start: 13, duration: 0.6, intensity: 1, custom_pattern: [[0, 0], [1, 1]] }] }],
  regions: [{ id: 'r', start: 0, end: 20, label: 'Intro' }] });
  const { show, counts } = showOf(tr, { duration: 60 });
  const by = (cue) => show.filter((e) => e.cue === cue);
  for (const e of show) assert.ok(SHOW_CUES.includes(e.cue), e.cue);
  assert.deepEqual(by('text').map((e) => [e.at, e.end, e.k, e.text]), [[1.13, 1.33, 0.8, 'alpha beta']]);
  assert.deepEqual(by('flash').map((e) => [e.at, e.end]), [[2.07, 2.87]], 'the switched off flash is not there');
  assert.deepEqual(by('spiral').map((e) => [e.at, e.end, e.k, e.ramp]), [[3.01, 12.91, 0.6, 0]]);
  assert.deepEqual(by('drain').map((e) => [e.at, e.end, e.k]), [[4.2, 11.2, 0.5]]);
  assert.deepEqual(by('melt').map((e) => [e.at, e.end, e.k]), [[5.3, 13.3, 0.4]]);
  assert.deepEqual(by('pink').map((e) => [e.at, e.end, e.k]), [[6.4, 7.6, 0.3]]);
  assert.deepEqual(by('haptic').map((e) => [e.at, e.pattern, e.k]), [[7.5, 'Throb', 0.6], [13, 'custom', 1]]);
  assert.deepEqual(by('bubbles').map((e) => [e.at, e.end]), [[8.6, 24.6]]);
  assert.deepEqual(by('say').map((e) => [e.at, e.end, e.text]), [[9.7, 15.7, 'say yes']]);
  assert.deepEqual(by('shake').map((e) => [e.at, e.end, e.k]), [[11.9, 12.4, 0.5]]);
  assert.equal(counts.dropped.off, 1);
  assert.equal(counts.dropped.region, 1);
  assert.ok(counts.dropped.seek === 1 && counts.dropped.set_intensity === 1 && counts.dropped.play_audio === 1, JSON.stringify(counts.dropped));
  // ids in time order, the list sorted, every field of the contract present
  show.forEach((e, i) => {
    assert.equal(e.id, 's' + i);
    assert.deepEqual(Object.keys(e), ['id', 'at', 'end', 'cue', 'k', 'ramp', 'text', 'pattern']);
    if (i) assert.ok(e.at >= show[i - 1].at);
  });
  // the contract takes it as it is
  assert.equal(makeShow(show).length, show.length);
});

test('a band whose opacity rises has ramp = its length and k = its top; one that falls keeps its start as k', () => {
  const tr = madeTrack([
    item(2, 'overlay', { effect_overlay_kind: 'spiral', duration: 4, effect_opacity: 0.2, effect_opacity_start: 0.2, effect_opacity_end: 0.9 }),
    item(8, 'overlay', { effect_overlay_kind: 'pink_filter', duration: 1, effect_opacity: 0.5, effect_opacity_start: 0.5, effect_opacity_end: 0 }),
    item(50, 'overlay', { effect_overlay_kind: 'pink_filter', duration: 100, effect_opacity: 0, effect_opacity_start: 0, effect_opacity_end: 1 }),
  ]);
  const { show } = showOf(tr, { duration: 60 });
  assert.deepEqual([show[0].k, show[0].ramp], [0.9, 4]);
  assert.deepEqual([show[1].k, show[1].ramp], [0.5, 0]);
  // past the video's end: it rises only as far as the video lets it, and ends with the video
  assert.deepEqual([show[2].end, show[2].ramp, show[2].k], [60, 10, 0.1]);
});

test('webcam spans print as labels: the span\'s own label when it reads as words, else the plain one, one label a span', () => {
  const tr = madeTrack([], {
    regions: [
      { id: 'a', start: 10, end: 20, label: "Don't Blink" },
      { id: 'b', start: 30, end: 35, label: 'stare_01' },
      { id: 'c', start: 40, end: 45, label: '' },
    ],
    rules: [
      { trigger: { type: 'blink_detected' }, action: { type: 'loop_region' }, region_constraint: 'a' },
      { trigger: { type: 'attention_lost' }, action: { type: 'loop_region' }, region_constraint: 'b' },
      { trigger: { type: 'blink_detected' }, action: { type: 'seek' }, region_constraint: 'b' },
      { trigger: { type: 'mouth_open' }, action: { type: 'trigger_effect', effect_type: 'subliminal', text: 'never shown' }, region_constraint: 'c' },
      { trigger: { type: 'gaze_target' }, action: { type: 'noop' } },
    ],
  });
  const { show, counts } = showOf(tr, { duration: 60 });
  const labels = show.filter((e) => e.cue === 'label').map((e) => [e.at, e.end, e.text]);
  assert.deepEqual(labels, [
    [SHOW_TRACK.wholeAt, SHOW_TRACK.wholeAt + SHOW_TRACK.wholeS, WEBCAM_LABELS.gaze_target],
    [10, 20, "Don't Blink"],
    [30, 35, WEBCAM_LABELS.blink_detected],
    [40, 45, WEBCAM_LABELS.mouth_open],
  ]);
  assert.equal(counts.dropped['label:same span'], 1);
  assert.ok(!show.some((e) => e.text === 'never shown'), 'what a webcam rule fires on a blink is not performed');
  assert.equal(readableLabel('Blink?'), 'Blink?');
  assert.equal(readableLabel('Blink reset 2'), null);
  assert.equal(readableLabel('Intensity Ramp'), null);
  assert.equal(readableLabel('First_blink'), null);
});

test('a moment at the very start plays a hair late, so the clock does not pass over it as the run starts', () => {
  const tr = madeTrack([item(0, 'overlay', { effect_overlay_kind: 'pink_filter', duration: 30, effect_opacity: 0.5 })]);
  const { show } = showOf(tr, { duration: 60 });
  assert.equal(show[0].at, SHOW_TRACK.startS);
  assert.equal(show[0].end, 30);
  const cut = createCut();
  let t = 0;
  cut.setClock(() => t);
  cut.setShow(show);
  cut.setPhase('play');
  const cues = [];
  cut.on('cue', (c) => cues.push(c.cue));
  t = 0.1; cut.tick(0.016);
  assert.deepEqual(cues, ['pink']);
});

test('the level gains show and showInfo, and the shooter\'s plan, words, sections and drops are what they were', () => {
  const tr = madeTrack([item(4, 'subliminal', { effect_text: 'alpha' }), item(8, 'flash'), item(12, 'overlay', { effect_overlay_kind: 'spiral', duration: 6 }),
    item(20, 'overlay', { effect_overlay_kind: 'pink_filter', duration: 2 })], {
    rules: [{ trigger: { type: 'time_reached', time: 30 }, action: { type: 'screen_shake', duration_ms: 500, intensity: 0.5 } }],
    regions: [{ id: 'r', start: 0, end: 30, label: 'Intro' }] });
  const level = trackToLevel({ track: tr, level: madeLevel(), info: { id: '1234', title: 't', author: 'a' } });
  assert.ok(Array.isArray(level.show) && level.show.length === 5);
  assert.equal(level.showInfo.counts.text, 1);
  // the same track without the moments only the show reads gives the same shooter fields
  const bare = momentsOf(tr);
  assert.ok(bare.every((m) => !('show' in m)));
  const again = trackToLevel({ track: tr, level: madeLevel(), info: { id: '1234', title: 't', author: 'a' } });
  for (const k of ['plan', 'words', 'sections', 'drops', 'counts']) assert.equal(JSON.stringify(again[k]), JSON.stringify(level[k]));
  assert.equal(level.counts.track.moments, 5, 'the shooter\'s count of moments is unchanged by the new fields');
});
