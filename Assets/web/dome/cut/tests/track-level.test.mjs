// Lane TRACKS (round 6): a catalogue track (the Deeper format, `ccp-enhancement/v1`) becomes a level (take/track.js),
// no browser. Small made-up tracks only, on a made-up analysed level of an even 120 BPM grid (a beat 0.5 s, a bar
// 2 s): the moments are read the way the engine plays them, each kind of moment maps to its target, a moment snaps
// onto its beat with the reaction offset off, a wall is capped, empty stretches are filled from the analysed plan,
// the shakes move the room through 'drop', and the result is a level the page accepts under level=track.
import test from 'node:test';
import assert from 'node:assert/strict';
import { PLAY, makeGrid } from '../core/contract.js';
import { momentsOf, pressesOf, evenRuns, capTargets, fillFrom, dropsFrom, trackToLevel, TRACK, TRACK_FORMAT } from '../take/track.js';
import { HAND_FORMAT } from '../take/level.js';
import { chooseLevel, readHand } from '../sync/hand.js';
import { checkLevel } from '../sync/level.js';
import { planHandWords } from '../words/plan.js';

const BEAT = 0.5, BAR = 2;
/** A made-up analysed level: 60 s, a beat every 0.5 s from 0, a kick on every beat, a drop at 32 s, and an analysed
 *  plan of one bubble every bar (a spiral; the side alternates). */
function madeLevel(duration = 60) {
  const beats = [];
  for (let t = 0; t < duration; t += BEAT) beats.push(Math.round(t * 1000) / 1000);
  const plan = [];
  for (let t = 1; t < duration - 1; t += BAR) plan.push({ type: 'bubble', kind: 'spiral', at: t - PLAY.leadS, popAt: t, az: (plan.length % 2 ? -1 : 1) * 15, el: 8, cards: [] });
  return {
    format: 'cut-level/2', id: '1234', duration,
    grid: { bpm: 120, offset: 0, beats, beatsPerBar: 4, sections: [{ t: 0, kind: 'intro', energy: 0.4 }], source: 'file' },
    onsets: { kick: beats.map((t) => [t, 0.8]), snare: [], hat: [] },
    drops: [{ t: 32, bar: 16, strength: 0.8 }], builds: [], plan,
  };
}
const item = (start, effect_type, extra = {}) => ({ kind: 'Effect', start, duration: 0.5, effect_type, enabled: true, ...extra });
const madeTrack = (items, more = {}) => ({ $schema: TRACK_FORMAT, version: 1, metadata: { name: 'made-up track', creator: 'maker' }, timeline_items: items, ...more });

test('momentsOf: timeline items, legacy rules and haptic events not already there, and the regions', () => {
  const tr = madeTrack([item(1, 'subliminal', { effect_text: 'alpha' }), item(2, 'haptic'), item(3, 'overlay', { effect_overlay_kind: 'spiral', duration: 4 }),
    item(5, 'flash', { enabled: false })], {
    rules: [
      { trigger: { type: 'time_reached', time: 7 }, action: { type: 'screen_shake', duration_ms: 500, intensity: 0.5 } },
      { trigger: { type: 'blink_detected' }, action: { type: 'trigger_effect', effect_type: 'subliminal', text: 'gamma' } },
    ],
    haptic_tracks: [{ id: 'p', events: [{ start: 2, duration: 0.1, intensity: 0.5 }, { start: 9, duration: 0.1, intensity: 0.5 }] }],
    regions: [{ id: 'r1', start: 0, end: 10, label: 'Intro' }],
  });
  const ms = momentsOf(tr);
  const fams = ms.map((m) => m.fam);
  assert.deepEqual(fams.filter((f) => f === 'haptic').length, 2, 'the haptic event at 2 s is the timeline item itself');
  assert.ok(fams.includes('band:spiral') && fams.includes('shake') && fams.includes('region') && fams.includes('webcam:blink_detected'));
  assert.equal(ms.find((m) => m.fam === 'subliminal').text, 'alpha');
  assert.equal(ms.find((m) => m.fam === 'flash').on, false);
  for (let i = 1; i < ms.length; i++) assert.ok(ms[i].t >= ms[i - 1].t);
  assert.deepEqual(momentsOf(null), []);
});

test('the mapping: a text is a word with its own text, a flash a card, a spiral start a spiral bubble, a melt a glitch bubble', () => {
  const ms = momentsOf(madeTrack([item(4, 'subliminal', { effect_text: '  alpha   beta ' }), item(8, 'flash'), item(12, 'overlay', { effect_overlay_kind: 'spiral', duration: 6 }),
    item(20, 'overlay', { effect_overlay_kind: 'braindrain_melt', duration: 9 }), item(24, 'bubble'), item(26, 'haptic'), item(27, 'overlay', { effect_overlay_kind: 'pink_filter' }),
    item(28, 'speak', { effect_speak_target: 'x' }), item(30, 'flash', { enabled: false })]));
  const { presses, counts } = pressesOf(ms, { beatS: BEAT, per: 4 });
  const at = (t) => presses.find((p) => p.t === t);
  assert.deepEqual(at(4), { t: 4, kind: 'word', text: 'alpha beta', from: 'subliminal' });
  assert.equal(at(8).kind, 'card');
  assert.equal(at(12).bubble, 'spiral');
  assert.equal(at(20).bubble, 'glitch');
  assert.equal(at(24).kind, 'bubble');
  assert.equal(at(24).bubble, undefined, 'the Deeper bubble takes its kind from the rotation');
  assert.equal(presses.length, 5, 'haptics, the pink filter, speak prompts and a disabled flash make no target');
  assert.equal(counts.noSeam.haptic, 1);
  assert.equal(counts.noSeam['band:pink_filter'], 1);
  assert.equal(counts.ignored.speak, 1);
  assert.equal(counts.off, 1);
});

test('fast repeats of text: three or more within a bar are one subliminal bubble with the first word, the rest dropped', () => {
  const ms = momentsOf(madeTrack([item(10, 'subliminal', { effect_text: 'one' }), item(10.5, 'subliminal', { effect_text: 'one' }), item(11.2, 'subliminal', { effect_text: 'two' }),
    item(20, 'subliminal', { effect_text: 'three' }), item(21, 'subliminal', { effect_text: 'four' })]));
  const { presses, counts } = pressesOf(ms, { beatS: BEAT, per: 4 });
  assert.deepEqual(presses.map((p) => [p.t, p.kind, p.bubble || null, p.text]), [[10, 'bubble', 'subliminal', 'one'], [20, 'word', null, 'three'], [21, 'word', null, 'four']]);
  assert.equal(counts.repeats, 2);
  assert.equal(counts.repeatBubbles, 1);
});

test('an even run of flashes becomes flash bubbles, one for every PLAY.flashCards of them; an uneven scatter stays cards', () => {
  const run = [30, 31, 32, 33, 34, 35];   // six flashes a beat pair apart: one run
  const ms = momentsOf(madeTrack([...run.map((t) => item(t, 'flash')), item(40, 'flash'), item(41.3, 'flash'), item(44, 'flash')]));
  assert.deepEqual(evenRuns(ms.map((m) => m.t), BAR), [{ from: 0, to: 5 }]);
  const { presses, counts } = pressesOf(ms, { beatS: BEAT, per: 4 });
  const bubbles = presses.filter((p) => p.bubble === 'flash');
  assert.equal(bubbles.length, Math.round(6 / TRACK.runChunk));
  assert.deepEqual(bubbles.map((p) => p.t), [30, 33]);
  assert.deepEqual(presses.filter((p) => p.kind === 'card').map((p) => p.t), [40, 41.3, 44]);
  assert.equal(counts.runFlashes, 6);
  assert.deepEqual(evenRuns([1, 6, 11, 16], BAR), [], 'a pulse slower than a bar is lone cards');
});

test('the snap: onto the beat within 120 ms, left alone farther off, and no reaction offset is taken out', () => {
  const level = madeLevel();
  // every moment 0.2 s after its beat: a take's offset estimate would pull them all back; a track's must not
  const LATE = [4, 7, 8.5, 11, 13.5];   // uneven, so they stay lone cards
  const late = LATE.map((t) => item(t + 0.2, 'flash'));
  const near = [item(16.08, 'flash'), item(17.95, 'subliminal', { effect_text: 'delta' })];
  const out = trackToLevel({ track: madeTrack([...late, ...near]), level, info: { id: '1234', title: 't', author: 'a' } });
  assert.equal(out.offsetS, 0);
  const authored = out.plan.filter((e) => !e.from);
  for (const t of LATE) assert.ok(authored.some((e) => Math.abs(e.popAt - (t + 0.2)) < 1e-6), 'stays at ' + (t + 0.2));
  assert.ok(authored.some((e) => e.popAt === 16), '16.08 snaps onto 16');
  assert.equal(out.words[0].popAt, 18, '17.95 snaps onto 18');
  assert.equal(out.words[0].text, 'delta');
  assert.ok(Math.abs(out.words[0].at - (18 - PLAY.leadS)) < 1e-6);
  assert.equal(out.counts.track.snapped, 2);
});

test('the cap: at most four targets a bar, the first kept, a word before a card on one beat', () => {
  const grid = makeGrid(madeLevel().grid);
  const t = (popAt, kind) => ({ popAt, kind, ref: { popAt, kind } });
  const list = [t(10, 'card'), t(10, 'word'), t(10.5, 'card'), t(11, 'bubble'), t(11.5, 'card'), t(11.5, 'card'), t(12, 'card')];
  const { kept, dropped } = capTargets(list, grid);
  assert.equal(kept.filter((x) => x.popAt < 12).length, TRACK.capPerBar);
  assert.ok(kept.some((x) => x.kind === 'word' && x.popAt === 10), 'the word wins its beat');
  assert.deepEqual(dropped.map((x) => [x.popAt, x.kind]), [[11.5, 'card'], [11.5, 'card']], 'the last of the run go');
  assert.ok(kept.some((x) => x.popAt === 12), 'the next bar starts afresh');
});

test('the fill: a stretch of more than two bars with nothing takes the analysed plan, clear of the authored targets', () => {
  const level = madeLevel();
  const filled = fillFrom(level.plan, [9, 11, 40], { beatS: BEAT, per: 4, start: 0, end: 60 });
  const times = filled.map((e) => e.popAt);
  assert.ok(times.includes(1) && times.includes(7), 'the intro before the first target is filled');
  assert.ok(!times.includes(9) && !times.includes(11), 'nothing between 9 and 11 (one bar apart)');
  assert.ok(times.every((x) => Math.abs(x - 9) >= BEAT && Math.abs(x - 11) >= BEAT && Math.abs(x - 40) >= BEAT));
  assert.ok(times.includes(13) && times.includes(39 - 2) && times.includes(59 - 2), 'the long stretches after are filled');

  const out = trackToLevel({ track: madeTrack([item(9, 'flash'), item(11, 'flash')]), level, info: { id: '1234' } });
  assert.ok(out.counts.track.filled > 10);
  assert.ok(out.plan.every((e) => e.aim === undefined), 'no entry carries an aim');
  assert.ok(out.plan.filter((e) => e.from === 'fill').every((e) => e.kind === 'spiral'));
  let longest = 0;
  const ts = [0, ...out.plan.map((e) => e.popAt), 60].sort((a, b) => a - b);
  for (let i = 1; i < ts.length; i++) longest = Math.max(longest, ts[i] - ts[i - 1]);
  assert.ok(longest <= (TRACK.gapBars + 1) * BAR, 'never dead for long: ' + longest);

  // a flash bubble's cards land in the stretch after it, so the fill keeps clear of them
  const run = trackToLevel({ track: madeTrack([30, 31, 32].map((t) => item(t, 'flash'))), level, info: { id: '1234' } });
  const flash = run.plan.find((e) => e.kind === 'flash' && !e.from);
  assert.ok(flash, 'an even run of three is one flash bubble');
  for (const c of flash.cards) assert.ok(run.plan.filter((e) => e.from === 'fill').every((e) => Math.abs(e.popAt - c.cutAt) >= BEAT), 'clear of a landing card');
});

test('the room: a shake adds a drop on its beat, none near another drop; haptics and regions only counted', () => {
  const grid = makeGrid(madeLevel().grid);
  const d = dropsFrom([{ t: 10.1, intensity: 0.5 }, { t: 11, intensity: 1 }, { t: 31, intensity: 1 }, { t: 50.2, intensity: 1 }], grid, [{ t: 32 }]);
  assert.deepEqual(d.map((x) => x.t), [10, 50]);
  assert.equal(d[0].strength, 0.6);
  assert.ok(d.every((x) => x.from === 'track' && x.strength <= 0.9));
});

test('the level: cut-hand/1, the track named in handInfo, loaded by chooseLevel and accepted by the page', () => {
  const level = madeLevel();
  const track = madeTrack([item(6, 'subliminal', { effect_text: 'epsilon' }), item(9.9, 'flash'), item(14, 'overlay', { effect_overlay_kind: 'spiral', duration: 3 }),
    ...[20, 21, 22, 23].map((t) => item(t, 'flash'))], { rules: [{ trigger: { type: 'time_reached', time: 44 }, action: { type: 'screen_shake', duration_ms: 400, intensity: 0.6 } }] });
  const out = trackToLevel({ track, level, info: { id: '1234', title: 'made-up track', author: 'maker' } });
  assert.equal(out.format, HAND_FORMAT);
  assert.equal(out.id, '1234');
  assert.deepEqual(out.handInfo, { from: 'track', title: 'made-up track', author: 'maker', catalogue: null });
  assert.equal(readHand(out, '1234').ok, true);
  const pick = chooseLevel({ analysed: level, hand: out, want: true, id: '1234' });
  assert.equal(pick.source, 'hand');
  assert.equal(pick.level.handInfo.from, 'track');
  assert.equal(pick.level.handInfo.author, 'maker');
  assert.deepEqual(pick.level.drops.map((x) => x.t), [32, 44], 'the shake joins the analysed drops, in time order');
  assert.equal(level.drops.length, 1, 'the analysed level itself is left alone');
  const chk = checkLevel(pick.level);
  assert.equal(chk.ok, true, chk.why);
  const flash = out.plan.find((e) => e.kind === 'flash' && !e.from);
  assert.ok(flash && flash.cards.length === PLAY.flashCards);
  const words = planHandWords({ words: pick.level.handWords, grid: makeGrid(level.grid), plan: pick.level.plan, duration: 60 });
  assert.deepEqual(words.map((w) => w.text), ['EPSILON']);
  assert.throws(() => trackToLevel({ track: { $schema: 'other' }, level, info: { id: '1' } }));
  assert.throws(() => trackToLevel({ track, level, info: { id: '../x' } }));
});
