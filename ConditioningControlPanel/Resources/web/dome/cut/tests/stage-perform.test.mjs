// Lane STAGE (round 9): the play lane's part of the performance ('deeper', contract ROUND 9), no browser. The decision
// part (play/stage.js) bare, then the lane mounted in node: a flash card leaves the video ahead of its cue, is whole on
// its time, holds and dissolves softly, never a target; a short text says the author's words with its own short gap;
// a spiral band starts, joins the next and ends on its last 'cueend' and on a seek; a bubbles span deals plain bubbles
// that pop themselves softly with no effect; in every theater mode nothing of the shooter plan is dealt and nothing is
// scored, and 'play' still plays as before.
import test from 'node:test';
import assert from 'node:assert/strict';
import { SHOW, THEATER, makeShow } from '../core/contract.js';
import { createStage, schedule, playsHere, STAGE, bandOpacity, flashSpot } from '../play/stage.js';
import { stage as harness, mountIt, frames, fakeCanvas } from './stage-harness.mjs';

const E = (id, at, end, cue, more = {}) => ({ id, at, end, cue, k: 1, ramp: 0, text: null, pattern: null, ...more });

function recorder() {
  const log = [];
  const hooks = {
    say: (text, k, t) => log.push(['say', text, t]),
    spiralOn: (o) => log.push(['on', o.k, o.ramp, o.t]),
    spiralTo: (k, t) => log.push(['to', k, t]),
    spiralOff: (t) => log.push(['off', t]),
    cardOut: (e, t, late) => log.push(['card', e.id, t, late]),
    cardEnd: (id, t) => log.push(['cardEnd', id, t]),
    bubble: (b) => log.push(['bubble', b.at, b.popAt]),
    beatS: () => 0.5,
    liveBubbles: () => 0,
  };
  return { log, hooks };
}

test('the play lane performs short texts, flashes, spirals and bubbles; long texts, labels, says and the room cues are not its own', () => {
  assert.equal(playsHere(E('a', 1, 1.2, 'text')), true);
  assert.equal(playsHere(E('a', 1, 1 + SHOW.printS, 'text')), false, 'a text held SHOW.printS prints on the video (words)');
  for (const c of ['flash', 'spiral', 'bubbles']) assert.equal(playsHere(E('a', 1, 2, c)), true, c);
  for (const c of ['label', 'say', 'pink', 'drain', 'melt', 'shake', 'haptic']) assert.equal(playsHere(E('a', 1, 2, c)), false, c);
  assert.equal(bandOpacity(1), THEATER.bandCap);
  assert.equal(bandOpacity(0.5), THEATER.bandCap / 2);
  assert.notDeepEqual(flashSpot(0), flashSpot(1), 'two flash cards in a row hold in different places');
});

test('texts: fast repeats keep their own short gap; one waits for it, a third inside the same gap is skipped', () => {
  const { log, hooks } = recorder();
  const s = createStage(hooks);
  s.cue(E('t1', 1, 1.2, 'text', { text: 'one' }), 1);
  s.cue(E('t2', 1.05, 1.25, 'text', { text: 'two' }), 1.05);
  s.cue(E('t3', 1.06, 1.26, 'text', { text: 'three' }), 1.06);
  s.frame(1.08, null);
  assert.deepEqual(log.filter((l) => l[0] === 'say').map((l) => l[1]), ['one']);
  s.frame(1.13, null);
  assert.deepEqual(log.filter((l) => l[0] === 'say').map((l) => l[1]), ['one', 'two'], 'the second plays when the gap is over');
  assert.equal(s.stats().textSkipped, 1);
  // the bubble payload's 2.4 s gap would have merged a text a quarter second later away: here it plays
  s.cue(E('t4', 1.4, 1.6, 'text', { text: 'four' }), 1.4);
  assert.equal(log.filter((l) => l[0] === 'say').length, 3);
  assert.ok(STAGE.textGapS < 0.3);
});

test('flash: the card leaves STAGE.flashLeadS ahead of its cue, ends on cueend, and one more than STAGE.flashMax is skipped', () => {
  const { log, hooks } = recorder();
  const s = createStage(hooks);
  const show = makeShow([E('f1', 2, 2.8, 'flash'), E('f2', 2.1, 2.9, 'flash'), E('f3', 2.2, 3, 'flash'), E('f4', 2.3, 3.1, 'flash'), E('f5', 2.4, 3.2, 'flash')]);
  s.frame(1.3, show);
  assert.equal(log.length, 0, 'nothing before the lead');
  s.frame(2 - STAGE.flashLeadS, show);
  assert.deepEqual(log[0].slice(0, 2), ['card', 'f1']);
  assert.equal(log[0][3], false, 'out ahead, not late');
  s.frame(2.4 - STAGE.flashLeadS + 0.01, show);
  assert.equal(log.filter((l) => l[0] === 'card').length, STAGE.flashMax);
  assert.equal(s.stats().flashSkipped, 1);
  s.cue(show[0], 2);   // the cue itself plays nothing more: the card is already out
  assert.equal(log.filter((l) => l[0] === 'card').length, STAGE.flashMax);
  s.cueend(show[0], 2.8);
  assert.deepEqual(log[log.length - 1], ['cardEnd', 'f1', 2.8]);
  // a flash whose lead was jumped over comes out late at its cue
  const s2 = createStage(hooks);
  s2.cue(E('g', 5, 5.5, 'flash'), 5);
  assert.deepEqual(log[log.length - 1].slice(0, 4), ['card', 'g', 5, true]);
});

test('spiral: a band starts with its ramp, a second one joins it, it fades on the last cueend; a seek ends it', () => {
  const { log, hooks } = recorder();
  const s = createStage(hooks);
  s.cue(E('a', 3, 12, 'spiral', { k: 0.6, ramp: 9 }), 3);
  s.cue(E('b', 11.9, 20, 'spiral', { k: 0.3 }), 11.9);
  s.cueend(E('a', 3, 12, 'spiral'), 12);
  assert.deepEqual(log.map((l) => l[0]), ['on', 'to'], 'one spiral turning, eased to the new strength, no fade between');
  assert.deepEqual(log[0].slice(1, 3), [0.6, 9]);
  s.cueend(E('b', 11.9, 20, 'spiral'), 20);
  assert.deepEqual(log.map((l) => l[0]), ['on', 'to', 'off']);
  s.cue(E('c', 30, 40, 'spiral', { k: 1 }), 30);
  s.clear(31);
  assert.deepEqual(log.slice(-1)[0], ['off', 31], 'a seek fades it');
  assert.equal(s.stats().spiralJoined, 1);
});

test('bubbles: a span deals a plain bubble every STAGE.bubbleEveryBeats beats until its end, each popping STAGE.bubbleLifeBeats beats later', () => {
  const { log, hooks } = recorder();
  const s = createStage(hooks);
  s.cue(E('u', 10, 14, 'bubbles'), 10);
  for (let t = 10; t < 15; t += 1 / 60) s.frame(t, null);
  const b = log.filter((l) => l[0] === 'bubble');
  assert.equal(b.length, 4, 'one a second at two beats of half a second, for four seconds');
  for (const x of b) assert.ok(Math.abs(x[2] - x[1] - STAGE.bubbleLifeBeats * 0.5) < 1e-6);
});

test('schedule: the rules over a whole show list count what plays, joins, waits and is skipped', () => {
  const show = makeShow([E('t1', 1, 1.2, 'text', { text: 'a' }), E('t2', 1.02, 1.2, 'text', { text: 'b' }), E('p', 2, 9, 'pink'),
    E('s1', 3, 8, 'spiral'), E('s2', 7, 10, 'spiral'), E('f', 5, 6, 'flash'), E('l', 1, 9, 'label', { text: 'x' })]);
  const r = schedule(show);
  assert.equal(r.text, 2); assert.equal(r.textWaited, 1); assert.equal(r.textSkipped, 0);
  assert.equal(r.spiral, 1); assert.equal(r.spiralJoined, 1);
  assert.equal(r.flash, 1); assert.equal(r.flashSkipped, 0);
  assert.equal(r.cues, 5, 'the pink and the label are not the play lane\'s');
});

// ---- the lane mounted ------------------------------------------------------------------------------------------------
const PLAN = [
  { type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: -6, el: 6 },
  { type: 'card', at: 2.0, popAt: 2.42, az: 6, el: 6 },
];

test('deeper, mounted: the flash card is whole on its cue, holds, dissolves softly; the text, the spiral, the plain bubbles; no shooter plan, no score', async () => {
  const canvas = fakeCanvas();
  const s = harness('auto=1', { canvas });
  s.cut.setMode('deeper');
  s.cut.setPlan(PLAN);
  s.cut.setShow([E('f', 2, 3.5, 'flash'), E('t', 1.5, 1.7, 'text', { text: 'made up' }), E('s', 2.5, 4.5, 'spiral', { k: 0.5 }), E('b', 1, 3, 'bubbles'),
    E('w', 1, 3, 'label', { text: 'not mine' })]);
  const cues = [];
  s.cut.on('cue', (c) => cues.push(c.cue));
  const h = await mountIt(s);
  const seen = { early: null, atCue: null, hold: null, after: null };
  await frames(s, h, 5, (t) => {
    const f = h.api.shows().find((c) => c.id === 'f');
    if (f && seen.early == null) seen.early = t;
    if (f && t >= 2 && seen.atCue == null) seen.atCue = f.fade;
    if (f && t >= 3 && t < 3.4 && f.state === 'show') seen.hold = f.fade;
    if (t >= 3.55 && t < 3.6) seen.after = f ? f.state : 'gone';
    assert.equal(s.cut.live.cards.n, 0, 'a performance card is never a target');
  });
  assert.ok(seen.early <= 2 - STAGE.flashLeadS + 0.05, 'the card came out ahead of its cue: ' + seen.early);
  assert.equal(seen.atCue, 1, 'whole on its cue');
  assert.equal(seen.hold, 1, 'holding');
  assert.equal(seen.after, 'hit', 'dissolving after its end, the soft way');
  const st = h.api.stats();
  assert.equal(st.theater.flashCards, 1); assert.equal(st.theater.flashEnded, 1);
  assert.equal(st.stage.text, 1, 'the short text was said');
  assert.equal(st.payload.stage, 1, 'through the payload\'s own word, not the bubble gap');
  assert.equal(st.stage.spiral, 1);
  assert.ok(st.theater.stageBubbles >= 2, 'plain bubbles for the span (100 BPM: one every 1.2 s): ' + st.theater.stageBubbles);
  const pops = s.events.pop;
  assert.ok(pops.length >= 2 && pops.every((p) => p.by === 'edge' && p.power === 0 && p.hand === null), 'they pop themselves softly');
  assert.equal(s.events.payload.length, 0, 'with no effect');
  // nothing of the shooter plan, no shot, no score, no miss, no streak
  assert.equal(s.events.spawn.filter((e) => e.type === 'card').length, 0);
  assert.equal(s.events.spawn.length, st.theater.stageBubbles, 'only the plain bubbles were dealt');
  assert.equal(s.events.shot.length + s.events.cut.length + s.events.miss.length, 0);
  assert.equal(s.cut.score.score, 0); assert.equal(s.events.score, 0);
  assert.equal(st.floats, 0, 'no PERFECT, no points');
  assert.equal(st.theater.frames.deeper > 200, true);
  h.dispose();
  const c = s.counts();
  assert.ok(c.released >= c.picked - 1, 'every picture lent is given back');
});

test('watch, mounted: nothing is dealt at all; a click shoots nothing; then play again plays the plan as before', async () => {
  const canvas = fakeCanvas();
  const s = harness('', { canvas });
  s.cut.setMode('watch');
  s.cut.setPlan(PLAN);
  const h = await mountIt(s);
  await frames(s, h, 1.2);
  canvas.fire('pointermove', { clientX: 640, clientY: 300 });
  canvas.fire('pointerdown', { clientX: 640, clientY: 300, button: 0 });
  await frames(s, h, 3);
  assert.equal(s.events.spawn.length + s.events.shot.length + s.events.miss.length, 0);
  assert.equal(h.api.stats().theater.frames.watch > 200, true);
  // the picker sets 'play' for the next run, with no reload
  s.cut.setPhase('done');
  s.cut.setMode('play');
  s.cut.reset();
  s.cut.setPhase('play');
  const t0 = s.cut.time();
  s.cut.setPlan(PLAN.map((e) => ({ ...e, at: e.at + t0, popAt: e.popAt + t0 })));
  await frames(s, h, 11);   // pass 27: the card floats about 40 % longer
  assert.equal(s.events.spawn.length, 2, 'play deals the plan again');
  assert.equal(s.events.miss.length, 1, 'and an unshot card is a miss again');
  h.dispose();
});

test('round 9b, mounted: a span the clock starts inside is rejoined once (late flash card, band, text), and a seek rejoins only what is left', async () => {
  const s = harness('', { canvas: fakeCanvas() });
  s.cut.setMode('deeper');
  let T = 5;
  s.cut.setClock(() => T);
  s.cut.setShow([E('f', 4, 7, 'flash'), E('sp', 3, 12, 'spiral', { k: 0.6 }), E('tx', 4.6, 5.55, 'text', { text: 'made up' })]);
  const h = await mountIt(s);   // setPhase('play') rejoins all three just before 'phase' is heard
  await frames(s, h, 1, (t, dt) => { T += dt; });
  let st = h.api.stats();
  assert.equal(st.stage.flash, 1, 'the flash card came out late, once');
  assert.equal(st.stage.flashLate, 1);
  assert.equal(h.api.shows().filter((c) => c.id === 'f').length, 1);
  assert.equal(st.stage.spiral, 1, 'the band started once');
  assert.equal(st.stage.spiralJoined, 0, 'and never joined itself');
  assert.equal(st.stage.text, 1, 'the text said once');
  // a second reshow (a show list handed in again) never starts the same id twice
  s.cut.reshow();
  await frames(s, h, 0.2, (t, dt) => { T += dt; });
  st = h.api.stats();
  assert.equal(st.stage.text, 1);
  assert.equal(h.api.shows().filter((c) => c.id === 'f' && c.state === 'show').length, 1, 'one card for the flash, not two');
  // a seek past the flash: the band is rejoined for what is left, the flash is not
  T = 9.5;
  await frames(s, h, 0.3, (t, dt) => { T += dt; });
  st = h.api.stats();
  assert.equal(h.api.shows().filter((c) => c.state === 'show').length, 0, 'no flash card after the seek');
  assert.ok(st.stage.band && st.stage.band.owners === 1, 'the band runs again: ' + JSON.stringify(st.stage.band));
  h.dispose();
});
