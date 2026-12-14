// Pass 31, lane RULES: the hold's paths no test walked before. A Pierce shot inside a hold marks every target on its
// line and the release pops and pays each one; a wild card marked in a hold pays two and a half cards times its mark's
// step; a barred card's three marks pay a card each, times each mark's own step; the level's end inside a hold drops
// the marks with nothing booked (the contract's rule for a run's end, as a seek does).
import test from 'node:test';
import assert from 'node:assert/strict';
import { STILL } from '../core/contract.js';
import { pointsFor, SPECIAL } from '../play/rules.js';
import { stage, mountIt, frames, HAND } from './stage-harness.mjs';

function listen(s) {
  const ev = { still: [], mark: [], release: [], markpop: [], bar: [] };
  for (const k of Object.keys(ev)) s.cut.on(k, (e) => ev[k].push({ ...e, now: s.cut.time() }));
  return ev;
}
/** The points a release books for mark i (0-based) on a card at the combo after it, at multiplier 1 (pure). */
const markPts = (i, combo, k = 1) => Math.round(pointsFor('cut', true, combo) * (1 + STILL.markStep * i) * k);

// todo until lane FX's patch lands (play/index.js resolve: `if (pier) {` becomes `if (pier && !holding) {`); then drop the todo option
test('pierce in a hold: one shot marks every target on its line, nothing leaves in the hold, the release pops and pays each', { todo: 'pass 31 RULES: needs the FX patch in play/index.js resolve' }, async () => {
  const s = stage('');
  const ev = listen(s);
  s.cut.flowDev({ charge: true, buff: 'pierce' });
  s.cut.setPlan([
    { type: 'bubble', kind: 'subliminal', at: 0.4, popAt: 0.82, az: -24, el: 6 },
    { type: 'bubble', kind: 'spiral', at: 0.6, popAt: 1.02, az: -8, el: 10 },
    { type: 'bubble', kind: 'glitch', at: 0.8, popAt: 1.22, az: 8, el: 4 },
    { type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: 24, el: 12 },
  ]);
  const h = await mountIt(s);
  await frames(s, h, 1.8);
  assert.equal(s.cut.buff.on, true); assert.equal(s.cut.buff.kind, 'pierce');
  s.cut.flowDev({ charge: true, buff: 'pierce' });
  assert.ok(h.api.squeeze('right'), 'the hold began');
  await frames(s, h, 0.4);
  const B = h.api.targets().bubbles.slice().sort((a, b) => Math.hypot(a.x, a.y, a.z) - Math.hypot(b.x, b.y, b.z));
  assert.ok(B.length >= 2, 'bubbles in the air: ' + B.length);
  const A = B[0], Z = B[B.length - 1];
  const dx = Z.x - A.x, dy = Z.y - A.y, dz = Z.z - A.z, L = Math.hypot(dx, dy, dz);
  assert.ok(L > 0.4, 'two bubbles apart: ' + L);
  h.api.fire('right', { x: A.x - dx / L * 0.6, y: A.y - dy / L * 0.6, z: A.z - dz / L * 0.6 }, { x: dx / L, y: dy / L, z: dz / L });
  await frames(s, h, 1 / 60);
  const ids = ev.mark.map((m) => m.id);
  assert.ok(ids.includes(A.id) && ids.includes(Z.id), 'both ends of the line marked: ' + JSON.stringify(ids));
  assert.equal(new Set(ids).size, ids.length, 'one mark a target');
  assert.equal(s.events.shot.length, 1, 'one shot');
  assert.equal(s.events.shot[0].still, true);
  assert.equal(s.events.pop.length + s.events.cut.length, 0, 'nothing leaves in the hold');
  assert.equal(s.cut.score.score, 0, 'nothing booked in the hold');
  assert.equal(h.api.stats().still.hanging, ev.mark.length, 'a hanging shot for every mark');
  await frames(s, h, 6);
  assert.equal(ev.release.length, 1);
  assert.equal(ev.markpop.length, ev.mark.length, 'every mark pops');
  for (const id of ids) {
    const p = s.events.pop.find((e) => e.id === id);
    assert.ok(p, 'popped: ' + id);
    assert.equal(p.by, 'still', 'by the release');
    assert.equal(p.onBeat, true);
  }
  assert.ok(s.cut.score.score > 0, 'the release paid');
  assert.equal(h.api.stats().still.hanging, 0, 'nothing hangs any more');
  assert.equal(s.cut.still.on || s.cut.still.catching, false, 'the hold is over');
  h.dispose();
});

test('a wild card marked in a hold pays two and a half cards at the release, on the beat', async () => {
  const s = stage('variant=wild');
  const ev = listen(s);
  s.cut.flowDev({ charge: true });
  s.cut.setPlan([{ type: 'card', at: 1.0, popAt: 1.42, az: 2, el: 4 }]);
  const h = await mountIt(s);
  await frames(s, h, 1.5);
  assert.ok(h.api.squeeze('right'));
  const c = h.api.targets().cards[0];
  assert.equal(c.variant, 'wild');
  h.api.fireAt(c, 'right', HAND);
  await frames(s, h, 1 / 60);
  assert.equal(ev.mark.length, 1);
  assert.equal(s.cut.score.score, 0);
  await frames(s, h, 6);
  assert.equal(s.events.cut.length, 1);
  assert.equal(s.events.cut[0].by, 'still');
  assert.equal(s.events.cut[0].variant, 'wild');
  assert.equal(s.cut.score.score, markPts(0, 1, SPECIAL.wild), 'two and a half cards on the beat: ' + s.cut.score.score);
  assert.equal(h.api.stats().special.brokeWild, 1);
  h.dispose();
});

test('a barred card\'s three marks pay a card each at the release, each times its own mark\'s step', async () => {
  const s = stage('variant=barred');
  const ev = listen(s);
  s.cut.flowDev({ charge: true });
  s.cut.setPlan([{ type: 'card', at: 1.0, popAt: 1.42, az: 0, el: 2 }]);
  const h = await mountIt(s);
  await frames(s, h, 1.5);
  assert.ok(h.api.squeeze('right'));
  const c = h.api.targets().cards[0];
  assert.equal(c.variant, 'barred');
  for (let i = 0; i < 3; i++) { h.api.fireAt(c, 'right', HAND); await frames(s, h, 1 / 60); }
  assert.equal(ev.mark.length, 3);
  await frames(s, h, 6);
  assert.deepEqual(ev.markpop.map((m) => m.mul), [1, 1.5, 2], 'the marks\' own steps');
  assert.equal(ev.bar.length, 2); assert.equal(s.events.cut.length, 1);
  const want = markPts(0, 1) + markPts(1, 2) + markPts(2, 3);
  assert.equal(s.cut.score.score, want, 'three cards, each times its mark: ' + s.cut.score.score + ' of ' + want);
  assert.deepEqual(ev.bar.map((b) => b.points), [markPts(0, 1), markPts(1, 2)], 'each bar says what it paid');
  assert.equal(s.cut.score.cuts, 1, 'one card');
  assert.equal(s.cut.score.combo, 3, 'three hits for the streak');
  h.dispose();
});

test('the level ends inside a hold: the marks are dropped softly with nothing booked, and nothing stays held', async () => {
  const s = stage('');
  const ev = listen(s);
  s.cut.flowDev({ charge: true });
  s.cut.setPlan([
    { type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: -14, el: 8 },
    { type: 'card', at: 1.0, popAt: 1.42, az: 0, el: 2 },
  ]);
  const h = await mountIt(s);
  await frames(s, h, 1.5);
  assert.ok(h.api.squeeze('right'));
  const T = h.api.targets();
  h.api.fireAt(T.bubbles[0], 'right', HAND); await frames(s, h, 1 / 60);
  h.api.fireAt(T.cards[0], 'right', HAND); await frames(s, h, 1 / 60);
  assert.equal(ev.mark.length, 2);
  s.cut.flowDev({});
  s.cut.setPhase('done');
  await frames(s, h, 1);
  assert.equal(ev.still[ev.still.length - 1].cancelled, true, 'the hold was cut short');
  assert.equal(ev.markpop.length, 0, 'no mark popped');
  assert.equal(s.cut.score.score, 0, 'nothing booked');
  assert.equal(s.cut.still.on || s.cut.still.catching, false);
  assert.equal(s.cut.marked('bubble', T.bubbles[0].id), false, 'the target is no longer held');
  assert.equal(h.api.stats().still.hanging, 0);
  assert.equal(s.cut.fieldTime(), s.cut.time(), 'the field is back on the song\'s clock');
  h.dispose();
});
