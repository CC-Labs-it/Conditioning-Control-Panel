// Pass 20, lane STILL: the play lane's own rules for the Stillness and the multiplier (play/still.js), pure.
import test from 'node:test';
import assert from 'node:assert/strict';
import { PLAY, STILL, createCut } from '../core/contract.js';
import { bookHit, PITCH_STEPS } from '../play/rules.js';
import { along, FEEL } from '../play/shotFx.js';
import { MARK, CHARGE, multOf, bookMul, ageAt, streakShare, fxRate, streakBase, releaseRate, payloadMark, edgePower, sealRadius, easeTo, chargeDots, chargeShown } from '../play/still.js';

const fresh = () => ({ score: 0, combo: 0, best: 0, pops: 0, cuts: 0, misses: 0, words: 0 });

test('the score: at x1 a hit books exactly what bookHit books, and at x3 three times its points', () => {
  const a = fresh(), b = fresh(), c = fresh();
  for (const [kind, beat] of [['pop', true], ['cut', false], ['word', true], ['pop', false]]) {
    assert.equal(bookMul(a, kind, beat, 1), bookHit(b, kind, beat));
    const p = bookMul(c, kind, beat, 3);
    assert.equal(p % 3, 0);
  }
  assert.deepEqual(a, b, 'x1 is bookHit itself, combo and counts included');
  assert.equal(c.score, a.score * 3, 'x3 triples every hit');
  assert.equal(c.combo, a.combo);
  // a mark's own step: 1.5 rounds to whole points
  const d = fresh();
  assert.equal(bookMul(d, 'pop', true, 1.5), Math.round(bookHit(fresh(), 'pop', true) * 1.5));
  assert.equal(d.score, Math.round(32 * 1.5));
});

test('the multiplier in force is cut.mult.x in play with the rules on, and 1 off them', () => {
  const cut = createCut();
  cut.mult.x = 4;
  assert.equal(multOf(cut), 4);
  cut.setFlow(false); cut.mult.x = 4;
  assert.equal(multOf(cut), 1, 'flow=off');
  cut.setFlow(true); cut.setMode('deeper'); cut.mult.x = 4;
  assert.equal(multOf(cut), 1, 'a theater mode');
  cut.setMode('play'); cut.setRecording(true);
  assert.equal(multOf(cut), 1, 'a take');
  assert.equal(multOf(null), 1);
});

test('pass 24: a released shot streaks from its share at the hold end to its target, arriving exactly on its pop', () => {
  assert.equal(streakShare(9.9, 0.4, 10, 10.1), 0.4, 'in the hold it keeps its share');
  assert.equal(streakShare(10, 0.4, 10, 10.1), 0.4);
  const mid = streakShare(10.05, 0.4, 10, 10.1);
  assert.ok(mid > 0.4 && mid < 0.4 + 0.6 * 0.5 + 1e-9, 'accelerating: under half its way at half the time ' + mid);
  assert.ok(Math.abs(streakShare(10.1, 0.4, 10, 10.1) - 1) < 1e-9, 'on its target at its pop');
  assert.equal(streakShare(10.3, 0.4, 10, 10.1), 1);
  assert.ok(Math.abs(streakShare(10.05, 0.4, 10, 10.1, true) - 0.7) < 1e-9, 'motion low: an even pace, no stretch');
  assert.equal(streakShare(10.05, 0.4, 10, Infinity), 0.4, 'no pop time yet: it holds');
  let last = 0;
  for (let t = 9.9; t <= 10.2; t += 0.005) { const v = streakShare(t, 0.3, 10, 10.12); assert.ok(v >= last - 1e-12, 'never back'); last = v; }
});

test('pass 24: the fx clock is the field\'s slow rate while a hold runs and normal speed the moment it ends', () => {
  assert.equal(fxRate({ on: true, rate: 0.03 }), 0.03);
  assert.equal(fxRate({ on: true, rate: 0.5 }), 0.5, 'eases in with the field');
  assert.equal(fxRate({ on: false, catching: true, rate: 0.03 }), 1, 'the release plays at normal speed');
  assert.equal(fxRate({ on: false, catching: true, rate: 2.2 }), 1, 'never the catch-up\'s hurry');
  assert.equal(fxRate({ on: true, rate: 0 }), 1, 'a bad rate never freezes the fx');
  assert.equal(fxRate(null), 1);
});

test('pass 24: in the release the light line shrinks to a streak behind the head; motion low keeps the whole line', () => {
  assert.ok(Math.abs(streakBase(0.9, 4) - (0.9 - MARK.streakM / 4)) < 1e-12);
  assert.equal(streakBase(0.1, 4), 0, 'never behind the hand');
  assert.equal(streakBase(0.9, 4, true), 0, 'motion low: no stretch');
  assert.equal(streakBase(0.9, 0), 0);
});

test('ageAt is the inverse of the shot\'s own easing, so a comet is held exactly where it should be', () => {
  for (const s of [0, 0.3, 1.7, 3.9]) {
    const a = ageAt(s, 4, 0.2);
    assert.ok(Math.abs(along(a / 0.2) * 4 - s) < 1e-9, 'at ' + s);
  }
  assert.equal(ageAt(9, 4, 0.2), 0.2, 'never past its flight');
  assert.ok(FEEL.launchEase > 0);
});

test('the release: the pitch climbs the combo\'s ladder per mark', () => {
  const r = [0, 1, 2, 3, 4, 5, 6, 7].map(releaseRate);
  for (let i = 1; i < r.length; i++) assert.ok(r[i] >= r[i - 1], 'never lower than the one before');
  assert.equal(r[0], PITCH_STEPS[0]);
  assert.equal(r[1], PITCH_STEPS[1], 'each a step higher');
  assert.equal(r[7], PITCH_STEPS[PITCH_STEPS.length - 1], 'held at the top of the ladder');
});

test('only the last marked effect bubble plays its payload; a flash bubble and a card never count', () => {
  const kinds = { b1: 'spiral', b2: 'flash', b3: 'glitch', b4: 'flash' };
  const of = (id) => kinds[id] || null;
  assert.equal(payloadMark([{ type: 'bubble', id: 'b1' }, { type: 'bubble', id: 'b3' }, { type: 'bubble', id: 'b4' }, { type: 'card', id: 'c1' }], of), 'b3');
  assert.equal(payloadMark([{ type: 'bubble', id: 'b2' }, { type: 'word', id: 'w' }], of), null);
  assert.equal(payloadMark(null, of), null);
});

test('a bubble the hold or its catch-up carries to the edge goes off at PLAY.powerFloor; at rest at full power', () => {
  assert.equal(edgePower({ on: false, catching: false }, false, 0.25), 1);
  assert.equal(edgePower({ on: true, catching: false }, false, 0.25), PLAY.powerFloor);
  assert.equal(edgePower({ on: false, catching: true }, false, 0.25), PLAY.powerFloor);
  assert.equal(edgePower({ on: false, catching: true }, true, 0.3), 0.3, 'a theater bubble keeps its own soft power');
});

test('the seal tightens onto its target over MARK.sealS, and stands still at low motion', () => {
  assert.ok(Math.abs(sealRadius(0, 1) - MARK.sealFrom) < 1e-9);
  assert.ok(Math.abs(sealRadius(MARK.sealS, 1) - MARK.sealTo) < 1e-9);
  assert.ok(sealRadius(0.1, 1) < sealRadius(0.05, 1));
  assert.equal(sealRadius(0, 1, true), MARK.sealTo);
  assert.ok(MARK.sealS >= 0.3 && MARK.fadeS >= 0.3, 'nothing changes in under 0.3 s');
});

test('the charge ring never jumps: it moves a whole ring in CHARGE.easeS at most, and lights its dots in order', () => {
  assert.ok(CHARGE.easeS >= 0.3);
  let v = 0, n = 0;
  while (v < 1 && n < 1000) { v = easeTo(v, 1, 1 / 72); n++; }
  assert.ok(n / 72 >= CHARGE.easeS - 1 / 72, 'took ' + (n / 72).toFixed(3) + ' s');
  assert.equal(easeTo(0.5, 0.5, 1), 0.5);
  assert.equal(easeTo(0.8, 0.2, 0.06), 0.8 - 0.06 / CHARGE.easeS);
  assert.deepEqual(chargeDots(0), { lit: 0, frac: 0 });
  assert.deepEqual(chargeDots(1), { lit: CHARGE.dots, frac: 0 });
  const h = chargeDots(0.5 + 0.5 / CHARGE.dots);
  assert.equal(h.lit, CHARGE.dots / 2);
  assert.ok(Math.abs(h.frac - 0.5) < 1e-9);
  const cut = createCut();
  assert.equal(chargeShown(cut), false, 'not before play');
  cut.setPhase('play');
  assert.equal(chargeShown(cut), true);
  cut.setFlow(false);
  assert.equal(chargeShown(cut), false, 'flow=off: no ring');
  assert.ok(STILL.maxMarks >= 1);
});
