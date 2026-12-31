// Lane HOUSE: the pure rules of the house page (house/flow.js): the cut mode of each place, the picker knob and its
// words (the contract's COPY, verbatim), and when each of the four card moments comes.
import test from 'node:test';
import assert from 'node:assert/strict';
import { cutModeFor, pickerKnob, createMoments, screenAfterGo, DOORS_AFTER_S, DRIFT_S, DRIFT_BUBBLES, CUE_AFTER_S, TARGETS_AFTER_S, LOBBY } from '../flow.js';
import { COPY, MOMENTS } from '../contract.js';

test('each place runs the cut game in its mode: plain is today\'s watch, deeper is deeper, Play is play', () => {
  assert.equal(cutModeFor('session', 'plain'), 'watch');
  assert.equal(cutModeFor('session', 'deeper'), 'deeper');
  assert.equal(cutModeFor('play', 'plain'), 'play');
  assert.ok(LOBBY.hold > 0.3 && LOBBY.hold < 0.8, 'the room is dimmed behind the doors, never blacked out');
});

test('the session picker knob carries the contract words verbatim and the show pills plain and deeper', () => {
  const k = pickerKnob('session', { session: 'plain', difficulty: 'hard' });
  assert.equal(k.kind, 'session');
  assert.deepEqual(k.pills, ['plain', 'deeper']);
  assert.equal(k.session, 'plain');
  assert.equal(k.copy.title, COPY.sessionPicker.title);
  assert.equal(k.copy.sub, COPY.sessionPicker.sub);
  assert.equal(k.copy.row, COPY.sessionPicker.row);
  assert.equal(k.copy.back, COPY.back);
  assert.equal(k.copy.hint('plain'), COPY.sessionPicker.plain);
  assert.equal(k.copy.hint('deeper'), COPY.sessionPicker.deeper);
});

test('the play picker knob has the difficulty row only, its hint, and reads an unknown choice as the contract default', () => {
  const k = pickerKnob('play', { difficulty: 'nope' });
  assert.equal(k.kind, 'play');
  assert.deepEqual(k.pills, ['easy', 'medium', 'hard']);
  assert.equal(k.difficulty, 'medium');
  assert.equal(k.copy.title, COPY.playPicker.title);
  assert.equal(k.copy.row, COPY.playPicker.row);
  assert.equal(k.copy.hint, COPY.playPicker.hint);
});

test('the doors moment waits for the dome to fill, counts only on the doors screen itself, and comes once', () => {
  const said = [];
  const m = createMoments({ moment: (n) => said.push(n) });
  m.doors(10, { screen: 'doors', filled: false });
  assert.deepEqual(said, [], 'nothing before the dome has filled');
  m.doors(DOORS_AFTER_S - 1, { screen: 'doors', filled: true });
  m.doors(5, { screen: 'niche', filled: true });
  m.doors(5, { screen: 'watch', filled: true });
  assert.deepEqual(said, [], 'the niche list and the watch screen hold the timer');
  m.doors(0, { screen: 'doors', filled: true });
  assert.deepEqual(said, [], 'a paused frame (dt 0) adds nothing');
  m.doors(1.01, { screen: 'doors', filled: true });
  assert.deepEqual(said, [MOMENTS.c1]);
  m.doors(30, { screen: 'doors', filled: true });
  assert.deepEqual(said, [MOMENTS.c1], 'once a page');
});

test('the Drift moment needs twenty running seconds and a few bubbles, and each Drift has its own', () => {
  const said = [];
  const m = createMoments({ moment: (n) => said.push(n) });
  m.enter('drift');
  m.drift(DRIFT_S + 5, { bubbles: DRIFT_BUBBLES - 1 });
  assert.deepEqual(said, [], 'not before a few bubbles float');
  m.drift(0.1, { bubbles: DRIFT_BUBBLES });
  assert.deepEqual(said, [MOMENTS.c2]);
  m.drift(50, { bubbles: 9 });
  assert.equal(said.length, 1);
  m.enter('drift');
  m.drift(DRIFT_S - 0.5, { bubbles: 9 });
  m.drift(0, { bubbles: 9 });
  assert.equal(said.length, 1, 'paused time does not count');
  m.drift(1, { bubbles: 9 });
  assert.equal(said.length, 2, 'a new Drift says it again (the help lane decides whether the card shows)');
});

test('the show moment follows the first cue of a deeper run, after the cue is on screen; plain and play never say it', () => {
  const said = [];
  const m = createMoments({ moment: (n) => said.push(n) });
  m.enter('session');
  m.cue('watch');
  m.run(5);
  assert.deepEqual(said, [], 'a plain session has no show');
  m.cue('deeper');
  m.run(CUE_AFTER_S / 2);
  m.cue('deeper');
  assert.deepEqual(said, []);
  m.run(CUE_AFTER_S);
  assert.deepEqual(said, [MOMENTS.c3]);
  m.cue('deeper'); m.run(5);
  assert.equal(said.length, 1, 'once a run');
  m.newRun(); m.cue('deeper'); m.run(1);
  assert.equal(said.length, 2, 'again on a new run');
});

test('the Play moment comes once the first targets are in the air, and a paused frame adds nothing', () => {
  const said = [];
  const m = createMoments({ moment: (n) => said.push(n) });
  m.enter('play');
  m.spawn();
  m.run(0);
  m.run(TARGETS_AFTER_S - 0.1);
  assert.deepEqual(said, []);
  m.spawn();
  m.run(0.2);
  assert.deepEqual(said, [MOMENTS.c4]);
});

test('a move back to the doors lands on the doors screen, or on a picker coming back', () => {
  assert.equal(screenAfterGo('doors', {}), 'doors');
  assert.equal(screenAfterGo('doors', { picker: 'play' }), 'pick-play');
  assert.equal(screenAfterGo('drift', {}), null);
});
