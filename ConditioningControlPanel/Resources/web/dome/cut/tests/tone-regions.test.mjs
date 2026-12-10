// Lane TONE (round 6): a catalogue track's named regions ("Intro", "Intense section", "Climax") become the level's
// sections (take/track.js regionSections), on the beat nearest where the author put them, so the room's tone changes
// where the author marked a stretch; the sync lane lays them on the grid (sync/hand.js), and a track with none keeps
// the analysed sections. Made-up tracks on a made-up 120 BPM level (a beat 0.5 s, a bar 2 s).
import test from 'node:test';
import assert from 'node:assert/strict';
import { makeGrid } from '../core/contract.js';
import { regionSections, regionKind, trackToLevel, REGION, TRACK_FORMAT } from '../take/track.js';
import { chooseLevel, handSections } from '../sync/hand.js';
import { checkLevel, sectionState } from '../sync/level.js';

const BEAT = 0.5;
function madeLevel(duration = 120) {
  const beats = [];
  for (let t = 0.1; t < duration; t += BEAT) beats.push(Math.round(t * 1000) / 1000);
  return {
    format: 'cut-level/2', id: '4321', duration,
    grid: { bpm: 120, offset: 0.1, beats, beatsPerBar: 4, sections: [{ t: 0.1, kind: 'intro', energy: 0.4 }, { t: 40.1, kind: 'drop', energy: 0.9 }, { t: 80.1, kind: 'break', energy: 0.2 }], source: 'file' },
    onsets: { kick: beats.map((t) => [t, 0.8]), snare: [], hat: [] }, drops: [], builds: [], plan: [],
  };
}
const region = (id, start, end, label) => ({ id, start, end, label, color: '#ff00ff' });
const item = (start, effect_type, extra = {}) => ({ kind: 'Effect', start, duration: 0.5, effect_type, enabled: true, ...extra });
const madeTrack = (regions, items = []) => ({ $schema: TRACK_FORMAT, version: 1, metadata: { name: 'made-up', creator: 'maker' }, timeline_items: items, regions });

test('the labels: an intense stretch is a drop, a calm one a break, the start an intro, the end an outro', () => {
  assert.equal(regionKind('Intense section 2').kind, 'drop');
  assert.equal(regionKind('Climax').kind, 'drop');
  assert.equal(regionKind('climax_no_blink').kind, 'drop');
  assert.equal(regionKind('Escalation').kind, 'build');
  assert.equal(regionKind('Intensity Ramp').kind, 'build');
  assert.equal(regionKind('Intro').kind, 'intro');
  assert.equal(regionKind('Outro').kind, 'outro');
  assert.equal(regionKind('Breakdown').kind, 'break');
  assert.equal(regionKind('Deepen').kind, 'float');
  assert.equal(regionKind('Mouth Open').kind, 'region', 'a label that says nothing of the energy');
  assert.equal(regionKind('Mouth Open').energy, null);
  assert.ok(regionKind('Climax').energy > regionKind('Escalation').energy && regionKind('Escalation').energy > regionKind('Intro').energy);
});

test('named regions become sections with the right times: on the beat nearest the author\'s start', () => {
  const lv = madeLevel();
  const grid = makeGrid(lv.grid);
  const tr = madeTrack([region('a', 0, 30.2, 'Intro'), region('b', 30.23, 61.9, 'Intense section'), region('c', 61.9, 100, 'Outro')]);
  const s = regionSections(tr, { grid, duration: 120, analysed: lv.grid.sections });
  assert.deepEqual(s.map((x) => x.label), ['Intro', 'Intense section', 'Outro', null]);
  assert.deepEqual(s.map((x) => x.t), [0.1, 30.1, 62.1, 100.1], 'each on its nearest beat');
  assert.deepEqual(s.slice(0, 3).map((x) => x.start), [0, 30.23, 61.9], 'the author\'s own times kept');
  for (const x of s.slice(0, 3)) assert.ok(Math.abs(x.t - x.start) <= BEAT / 2 + 1e-9);
  assert.deepEqual(s.map((x) => x.kind), ['intro', 'drop', 'outro', 'break']);
  assert.ok(s[1].energy > s[0].energy && s[1].energy > s[2].energy, 'the intense stretch carries the most energy');
  assert.deepEqual(s.map((x) => x.from), ['region', 'region', 'region', 'gap'], 'the regions run back to back to 100 s, and 100 to 120 is a gap with the analysed break');
});

test('a stretch with no region after the last one ends is a section of its own, so is the lead before the first', () => {
  const lv = madeLevel();
  const grid = makeGrid(lv.grid);
  const tr = madeTrack([region('a', 10, 30, 'Escalation'), region('b', 50, 70, 'Climax')]);
  const s = regionSections(tr, { grid, duration: 120, analysed: lv.grid.sections });
  assert.deepEqual(s.map((x) => [x.t, x.from, x.kind]), [[0, 'lead', 'intro'], [10.1, 'region', 'build'], [30.1, 'gap', 'intro'], [50.1, 'region', 'drop'], [70.1, 'gap', 'drop']],
    'the lead and the gaps take the analysed section in force there');
  for (let i = 1; i < s.length; i++) assert.ok(s[i].t > s[i - 1].t);
});

test('short regions (a moment, not a stretch), unnamed ones, and a start too near the last section add none', () => {
  const lv = madeLevel();
  const grid = makeGrid(lv.grid);
  const tr = madeTrack([region('a', 0, 40, 'Intro'), region('b', 41, 44, 'Blink Trap'), region('c', 45, 80, ''), region('d', 40.5, 70, 'Climax'), region('e', 80, 110, 'Outro')]);
  const s = regionSections(tr, { grid, duration: 120, analysed: lv.grid.sections });
  assert.deepEqual(s.filter((x) => x.from === 'region').map((x) => x.label), ['Intro', 'Climax', 'Outro']);
  assert.deepEqual(s.filter((x) => x.from === 'gap').map((x) => x.t), [70.1, 110.1], 'the stretches with no region running');
  assert.ok(3 < REGION.minS);
  // a region within two bars of the last section's start is folded into it
  const s2 = regionSections(madeTrack([region('a', 0, 40, 'Intro'), region('b', 2, 40, 'Deepen')]), { grid, duration: 120, analysed: lv.grid.sections });
  assert.deepEqual(s2.filter((x) => x.from === 'region').map((x) => x.label), ['Intro']);
  // no named region that counts: none, so the analysed sections serve
  assert.deepEqual(regionSections(madeTrack([region('a', 153.5, 158.5, 'Blink Trap')]), { grid, duration: 170 }), []);
  assert.deepEqual(regionSections(madeTrack([]), { grid }), []);
  assert.deepEqual(regionSections(null, { grid }), []);
});

test('the energy of an unlabelled stretch comes from the track: busier and stronger is more', () => {
  const lv = madeLevel();
  const grid = makeGrid(lv.grid);
  const busy = [];
  for (let t = 40; t < 60; t += 1) busy.push(item(t, 'flash', { effect_intensity: 1 }));
  const quiet = [item(12, 'flash', { effect_intensity: 0.5 })];
  const s = regionSections(madeTrack([region('a', 10, 30, 'Mouth Open'), region('b', 40, 60, 'Stare')], [...quiet, ...busy]), { grid, duration: 120 });
  const [a, b] = s.filter((x) => x.from === 'region');
  assert.equal(a.kind, 'region');
  assert.ok(b.energy > a.energy + 0.3, `busy ${b.energy} against quiet ${a.energy}`);
});

test('a track level carries its sections, the sync lane lays them on the grid, and the page accepts it', () => {
  const lv = madeLevel();
  const tr = madeTrack([region('a', 0, 30, 'Intro'), region('b', 30, 90, 'Intense section'), region('c', 90, 118, 'Outro')], [item(20, 'flash'), item(50, 'subliminal', { effect_text: 'sink' })]);
  const hand = trackToLevel({ track: tr, level: lv, info: { id: '4321', title: 't', author: 'a' } });
  assert.deepEqual(hand.sections.map((x) => x.label), ['Intro', 'Intense section', 'Outro']);
  assert.equal(hand.counts.track.sections, 3);
  const pick = chooseLevel({ analysed: lv, hand: JSON.parse(JSON.stringify(hand)), want: true, id: '4321' });
  assert.equal(pick.source, 'hand');
  assert.deepEqual(pick.level.grid.sections.map((x) => x.t), hand.sections.map((x) => x.t));
  assert.equal(pick.level.grid.beats, lv.grid.beats, 'the grid itself is the analysed one');
  assert.equal(lv.grid.sections.length, 3, 'the analysed level is left alone');
  assert.equal(checkLevel(pick.level).ok, true);
  const sec = { index: -1 };
  sectionState(pick.level.grid.sections, 45, sec);
  assert.equal(sec.kind, 'drop');
  // a take level has no sections: the analysed ones stay; a broken list is refused whole
  const bare = { ...hand, sections: undefined };
  assert.equal(chooseLevel({ analysed: lv, hand: bare, want: true, id: '4321' }).level.grid, lv.grid);
  assert.deepEqual(handSections([{ t: 5, kind: 'x' }, { t: 2, kind: 'y' }]), []);
  assert.deepEqual(handSections([{ t: 5 }]), []);
  assert.equal(handSections([{ t: 1, kind: 'x' }])[0].energy, 0.5);
});
