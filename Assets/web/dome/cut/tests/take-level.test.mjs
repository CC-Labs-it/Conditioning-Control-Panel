// Lane TAKE (round 5): from the owner's take to a hand-made level (take/level.js), no browser. A made-up take with
// a known lag: the offset is found and taken off, each press snaps onto its beat or onset, bounces merge, bubbles
// come round all four kinds, a word press takes the heard word near it, and the result is a level the page accepts.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { PLAY, makeGrid, beatTime } from '../core/contract.js';
import { takeToHand, estimateOffset, snapTargets, snapTaps, mergeTaps, kindOf, kindTurns, inWindow, nearestTarget, wordChoices, nearestWord,
  TAKE, BUTTONS, TAKE_FORMAT, HAND_FORMAT } from '../take/level.js';
import { KINDS, spreadPlace, seedOf, inPlanLimit, FACE_DEFAULT } from '../sync/plan.js';
import { checkLevel, checkBubble } from '../sync/level.js';
import { chooseLevel } from '../sync/hand.js';
import { CCP_DEFAULT_POOL } from '../../air/words.js';

const here = (p) => new URL(p, import.meta.url);
const level = JSON.parse(readFileSync(here('../levels/113466.json'), 'utf8'));
const wordsFile = JSON.parse(readFileSync(here('../levels/113466.words.json'), 'utf8'));
const grid = makeGrid(level.grid);

// a small seeded wobble, so the made-up hand is not perfectly steady
function wobble(seed) { let a = seed >>> 0; return () => { a = (a * 1664525 + 1013904223) >>> 0; return a / 4294967296 - 0.5; }; }

/** A take pressed `lag` late on beats n (each with +-jit seconds of wobble). */
function madeTake(ns, lag, { jit = 0.03, button = 'trigger', hand = 'right', g = grid, seed = 7, az = 5, el = 10 } = {}) {
  const w = wobble(seed);
  const taps = ns.map((n) => ({ t: beatTime(g, n) + lag + w() * 2 * jit, hand, button, az, el }));
  return { format: TAKE_FORMAT, video: '113466', length: 134.8, taps, grid: { bpm: g.bpm, offset: g.beats ? g.beats[0] : g.offset } };
}

test('the buttons: right trigger a bubble, left trigger a card, a face button a word, and the flat page the same', () => {
  assert.equal(kindOf({ button: 'trigger', hand: 'right' }), 'bubble');
  assert.equal(kindOf({ button: 'trigger', hand: 'left' }), 'card');
  for (const b of ['a', 'b', 'x', 'y']) assert.equal(kindOf({ button: b, hand: 'left' }), 'word');
  assert.equal(kindOf({ button: 'click', hand: 'mouse' }), 'bubble');
  assert.equal(kindOf({ button: 'rightclick', hand: 'mouse' }), 'card');
  assert.equal(kindOf({ button: 'space', hand: 'mouse' }), 'word');
  assert.equal(kindOf({ button: 'grip', hand: 'left' }), null);
  assert.ok(Object.isFrozen(BUTTONS));
});

test('the offset: a known lag is found from the take itself (median against the beat, refined on the onsets)', () => {
  const ns = [];
  for (let n = 16; n < 240; n += 3) ns.push(n);
  for (const lag of [0.06, 0.14, 0.21, -0.05]) {
    const take = madeTake(ns, lag, { seed: Math.round(lag * 1000) + 100 });
    const tg = snapTargets(level, grid, 140);
    const off = estimateOffset(take.taps.map((p) => p.t), grid, tg);
    assert.ok(Math.abs(off - lag) < 0.02, `lag ${lag}: found ${off.toFixed(3)}`);
  }
  // on an even grid with no onsets too
  const even = makeGrid({ bpm: 120, offset: 0.25 });
  const take = madeTake([8, 9, 12, 15, 20, 21, 30], 0.17, { g: even, jit: 0.01 });
  assert.ok(Math.abs(estimateOffset(take.taps.map((p) => p.t), even) - 0.17) < 0.015);
  assert.equal(estimateOffset([], grid), 0);
});

test('the snap: with the lag taken off each press lands on its beat, the raw time is kept beside it', () => {
  const ns = [];
  for (let n = 20; n < 200; n += 4) ns.push(n);
  const lag = 0.18;
  const take = madeTake(ns, lag, { jit: 0.02 });
  const hand = takeToHand({ take, level, heard: [], pool: CCP_DEFAULT_POOL, n: 1 });
  assert.equal(hand.format, HAND_FORMAT);
  assert.ok(Math.abs(hand.offsetS - lag) < 0.02, String(hand.offsetS));
  assert.equal(hand.taps.length, ns.length);
  let onBeat = 0;
  hand.taps.forEach((p, i) => {
    const beat = beatTime(grid, ns[i]);
    assert.ok(p.snap, 'snapped');
    // it lands on the beat itself, or on an onset of the level the analyser heard just beside it
    assert.ok(Math.abs(p.t - beat) < 0.06, `tap ${i}: ${p.t} against beat ${beat} (${p.snap})`);
    if (Math.abs(p.t - beat) < 1e-6) onBeat++;
    assert.ok(Math.abs(p.raw - take.taps[i].t) < 1e-3, 'raw time kept');
  });
  assert.ok(onBeat >= 0.7 * ns.length, `${onBeat} of ${ns.length} exactly on the beat`);
  // a press far from any beat or onset keeps its own (corrected) time
  const lone = { t: 50, raw: 50 };
  const tg = [{ t: 49, band: 'beat' }, { t: 51, band: 'beat' }];
  const [s] = snapTaps([{ t: 50.2, button: 'click', hand: 'mouse' }], 0.2, tg);
  assert.equal(s.snap, null);
  assert.ok(Math.abs(s.t - lone.t) < 1e-9);
  // a beat wins a tie with an onset on it
  assert.equal(nearestTarget([{ t: 1, band: 'hat' }, { t: 1, band: 'beat' }], 1.01).band, 'beat');
});

test('a press is the moment its target is shot: popAt is the snapped press, at = popAt - PLAY.leadS', () => {
  const take = madeTake([24, 32, 40], 0.12, { jit: 0 });
  const hand = takeToHand({ take, level, n: 2 });
  assert.equal(hand.plan.length, 3);
  hand.plan.forEach((e, i) => {
    assert.ok(Math.abs(e.popAt - hand.taps[i].t) < 1e-6);
    assert.ok(Math.abs(e.at - (e.popAt - PLAY.leadS)) < 1e-6);
  });
});

test('kinds: bubbles rotate through the four kinds, each comes round, never the same twice running', () => {
  const next = kindTurns(12345);
  const seq = Array.from({ length: 40 }, next);
  for (let i = 1; i < seq.length; i++) assert.notEqual(seq[i], seq[i - 1], 'twice running at ' + i);
  for (let i = 0; i + 4 <= seq.length; i += 4) assert.deepEqual(seq.slice(i, i + 4).sort(), KINDS.slice().sort());
  // in a hand level too, with cards between
  const ns = [];
  for (let n = 16; n < 120; n += 2) ns.push(n);
  const take = madeTake(ns, 0.1, { jit: 0.01 });
  take.taps.forEach((p, i) => { if (i % 5 === 4) p.hand = 'left'; });
  const hand = takeToHand({ take, level, n: 3 });
  const kinds = hand.plan.filter((e) => e.type === 'bubble').map((e) => e.kind);
  for (let i = 1; i < kinds.length; i++) assert.notEqual(kinds[i], kinds[i - 1]);
  for (const k of KINDS) assert.ok(kinds.includes(k), k);
  assert.ok(hand.plan.some((e) => e.type === 'card'));
});

test('merging: presses of one kind nearer than a sixteenth are one, other kinds never merge', () => {
  const beatS = 60 / grid.bpm;
  const t0 = beatTime(grid, 40);
  const taps = [
    { t: t0, kind: 'bubble', merged: 0 }, { t: t0 + beatS * 0.2, kind: 'bubble', merged: 0 },   // a bounce
    { t: t0 + beatS * 0.1, kind: 'card', merged: 0 },                                             // both triggers at once
    { t: t0 + beatS * 0.3, kind: 'bubble', merged: 0 },                                           // a real second press
  ];
  const out = mergeTaps(taps, beatS);
  assert.deepEqual(out.map((p) => p.kind), ['bubble', 'card', 'bubble']);
  assert.equal(out[0].merged, 1);
  // end to end: a double press of the trigger becomes one bubble
  const take = madeTake([30, 30, 36], 0.1, { jit: 0.005 });
  take.taps[1].t += 0.04;
  const hand = takeToHand({ take, level, n: 4 });
  assert.equal(hand.plan.length, 2);
  assert.equal(hand.counts.merged, 1);
});

test('a word press takes the heard word near it, a sure one first, never the same said word twice', () => {
  const heard = wordsFile.heard;
  const choices = wordChoices(heard, CCP_DEFAULT_POOL);
  assert.ok(choices.sure.length > 20);
  // "obey" is said about 13.0 s in: a press half a second later takes it
  const obey = heard.find((h) => /^obey$/i.test(h.text));
  const used = new Set();
  const w = nearestWord(choices, obey.t + 0.5, used);
  assert.equal(w.text, 'OBEY');
  assert.ok(w.strong);
  // pressing again right there takes another word, not "obey" a second time
  const w2 = nearestWord(choices, obey.t + 0.5, used);
  assert.ok(w2 && w2.text !== 'OBEY');
  // far from any word: none
  assert.equal(nearestWord({ sure: [], all: [] }, 10, new Set()), null);

  const take = { format: TAKE_FORMAT, video: '113466', length: 134.8, grid: { bpm: grid.bpm, offset: grid.beats[0] },
    taps: [{ t: obey.t + 0.55, hand: 'right', button: 'a', az: 3, el: 6 }] };
  const hand = takeToHand({ take, level, heard, pool: CCP_DEFAULT_POOL, n: 5 });
  assert.equal(hand.plan.length, 0, 'words are not targets of the play lane');
  assert.equal(hand.words.length, 1);
  const [a] = hand.words;
  assert.equal(a.text, 'OBEY'); assert.equal(a.src, 'heard'); assert.ok(Math.abs(a.heardAt - obey.t) < 0.01);
  assert.deepEqual(a.aim, { az: 3, el: 6 });
  assert.ok(Math.abs(a.popAt - hand.taps[0].t) < 1e-6);

  // with no word near, the next of the video's own trigger words, in the order it says them, then round again
  const few = [{ t: 10, end: 10.3, text: 'obey', conf: 1, sure: true }, { t: 11, end: 11.4, text: 'table', conf: 1, sure: true },
    { t: 20, end: 20.4, text: 'Drop', conf: 1, sure: true }];
  const lone = { ...take, taps: [40, 50, 60].map((t) => ({ t, hand: 'left', button: 'y', az: 80, el: 6 })) };
  const h2 = takeToHand({ take: lone, level, heard: few, pool: CCP_DEFAULT_POOL, n: 6 });
  assert.deepEqual(h2.words.map((w) => [w.text, w.src]), [['OBEY', 'placed'], ['DROP', 'placed'], ['OBEY', 'placed']]);
  assert.equal(h2.words[0].aim, undefined, 'aimed outside the seated window: no aim');
  // and with no words file at all, the pool in turn
  const h3 = takeToHand({ take: lone, level, heard: [], pool: CCP_DEFAULT_POOL, n: 7 });
  assert.deepEqual(h3.words.map((w) => w.text), CCP_DEFAULT_POOL.slice(0, 3));
});

test('aim: inside the seated window it is the entry\'s aim, outside the target takes the spread over the video', () => {
  assert.ok(inWindow(0, 10) && inWindow(PLAY.spawnAzDeg, PLAY.spawnElDeg[0]) && !inWindow(50, 10) && !inWindow(0, -20) && !inWindow(null, 3));
  const take = madeTake([20, 24, 28, 32], 0.1, { jit: 0 });
  take.taps[0].az = -20; take.taps[0].el = 15;
  take.taps[1].az = 70; take.taps[1].el = 15;
  take.taps[2].az = null; take.taps[2].el = null;
  take.taps[3].az = 10; take.taps[3].el = -30;
  const hand = takeToHand({ take, level, n: 6 });
  const [p0, p1, p2, p3] = hand.plan;
  assert.deepEqual(p0.aim, { az: -20, el: 15 });
  assert.equal(p0.az, -20); assert.equal(p0.el, 15);
  // round 6: a bubble or card press with no aim takes the next place of the even spread over the video's face
  const seed = seedOf('spread:take:113466:6');
  [p1, p2, p3].forEach((p, i) => {
    assert.equal(p.aim, undefined);
    assert.ok(inPlanLimit(p.az, p.el));
    const s = spreadPlace(i, seed, FACE_DEFAULT);
    assert.equal(p.az, Math.round(s.az * 10) / 10); assert.equal(p.el, Math.round(s.el * 10) / 10);
  });
  for (let i = 1; i < 3; i++) {
    const a = [p1, p2, p3][i - 1], b = [p1, p2, p3][i];
    assert.ok(Math.hypot(a.az - b.az, a.el - b.el) > 8, 'two in a row are never near each other');
  }
});

test('the hand level is one the page accepts, over the analysed level (checkLevel, checkBubble)', () => {
  const ns = [];
  for (let n = 12; n < 270; n += 3) ns.push(n);
  const take = madeTake(ns, 0.16, { jit: 0.03 });
  take.taps.forEach((p, i) => { if (i % 3 === 1) p.hand = 'left'; if (i % 7 === 3) p.button = 'b'; p.az = ((i * 37) % 90) - 45; p.el = ((i * 13) % 40) - 10; });
  const hand = takeToHand({ take, level, heard: wordsFile.heard, pool: CCP_DEFAULT_POOL, n: 7 });
  for (const e of hand.plan) assert.equal(checkBubble(e), '', JSON.stringify(e));
  const pick = chooseLevel({ analysed: level, hand, want: true, id: '113466' });
  assert.equal(pick.source, 'hand');
  const r = checkLevel(pick.level);
  assert.equal(r.ok, true, r.why);
  assert.equal(pick.level.hand, true);
  assert.equal(pick.level.plan, hand.plan);
  assert.equal(pick.level.onsets, level.onsets, 'the analysed onsets stay, so the room still reacts');
  assert.ok(hand.words.length > 0 && pick.level.handWords === hand.words);
  // nothing about the owner is in it: times, kinds, buttons, places and words only
  const text = JSON.stringify(hand);
  assert.ok(!/http|\\\\|C:\//i.test(text));
});

test('a take on a video with no analysed level: the take\'s own even grid, and still a level the page accepts', () => {
  const even = makeGrid({ bpm: 124, offset: 0.4 });
  const take = madeTake([8, 12, 16, 20, 24], 0.2, { g: even, jit: 0.01 });
  take.video = '42';
  const hand = takeToHand({ take, level: null, n: 1 });
  assert.equal(hand.grid.bpm, 124);
  assert.ok(Math.abs(hand.offsetS - 0.2) < 0.02);
  const pick = chooseLevel({ analysed: null, hand, want: true, id: '42' });
  assert.equal(pick.source, 'hand');
  assert.equal(checkLevel(pick.level).ok, true, checkLevel(pick.level).why);
  assert.throws(() => takeToHand({ take: { format: 'nope' } }));
  assert.equal(TAKE.snapS, 0.12);
});
