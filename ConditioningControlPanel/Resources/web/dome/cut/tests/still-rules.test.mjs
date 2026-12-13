// Pass 20, lane STILL: the play lane's own rules for the Stillness and the multiplier (play/still.js), pure.
import test from 'node:test';
import assert from 'node:assert/strict';
import { PLAY, STILL, createCut } from '../core/contract.js';
import { bookHit, PITCH_STEPS } from '../play/rules.js';
import { along, FEEL } from '../play/shotFx.js';
import { MARK, CHARGE, multOf, bookMul, hangPoint, ageAt, finishShare, releaseRate, payloadMark, edgePower, sealRadius, easeTo, chargeDots, chargeShown } from '../play/still.js';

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

test('a marked comet hangs just short of its target, more short far out, and never past half its way', () => {
  const o = { x: 0, y: 0, z: 0 };
  for (const L of [0.5, 1, 2, 4, 6]) {
    const p = { x: 0, y: 0, z: -L };
    const h = hangPoint(o, p);
    const gap = L + h.z;
    assert.ok(gap > 0, 'short at ' + L);
    assert.ok(gap <= MARK.gapMax + 1e-9 && gap <= L / 2 + 1e-9, 'not far short at ' + L + ': ' + gap.toFixed(3));
    assert.ok(Math.abs(h.x) < 1e-12 && Math.abs(h.y) < 1e-12, 'on its line');
  }
  assert.ok(-6 - hangPoint(o, { x: 0, y: 0, z: -6 }).z < -1 - hangPoint(o, { x: 0, y: 0, z: -1 }).z, 'further short far out');
});

test('ageAt is the inverse of the shot\'s own easing, so a comet is held exactly where it should be', () => {
  for (const s of [0, 0.3, 1.7, 3.9]) {
    const a = ageAt(s, 4, 0.2);
    assert.ok(Math.abs(along(a / 0.2) * 4 - s) < 1e-9, 'at ' + s);
  }
  assert.equal(ageAt(9, 4, 0.2), 0.2, 'never past its flight');
  assert.ok(FEEL.launchEase > 0);
});

test('the release: a comet finishes over MARK.finishS ending on its pop, the pitch climbs the combo\'s ladder per mark', () => {
  assert.equal(finishShare(10 - MARK.finishS - 0.01, 10), 0);
  assert.ok(Math.abs(finishShare(10 - MARK.finishS / 2, 10) - 0.5) < 1e-9);
  assert.equal(finishShare(10, 10), 1);
  assert.equal(finishShare(10, Infinity), 0, 'no pop time yet: it hangs');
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
