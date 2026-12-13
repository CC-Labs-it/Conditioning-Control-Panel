// Pass 27, lane LASER: the Laser and a flash bubble (the one that holds three cards) inside a Stillness. Before this
// pass the beam that opened the bubble cut its three cards in the next frames, while they still sat inside it (the
// owner: "they just pop with the things inside"). Now a thrown card lets the beam through until the beam has left it
// once, and cards thrown in a hold spill out of the bubble a little ahead of the nearly frozen field (still.js SPILL).
import test from 'node:test';
import assert from 'node:assert/strict';
import { stage, mountIt, frames, HAND } from './stage-harness.mjs';
import { SPILL, spillLead, beamGate } from '../play/still.js';
import { FLASH } from '../play/rules.js';

const sub = (a, b) => ({ x: a.x - b.x, y: a.y - b.y, z: a.z - b.z });
const dist = (a, b) => Math.hypot(a.x - b.x, a.y - b.y, a.z - b.z);
const away = (s, h) => h.api.beam(HAND, { x: 0.9, y: 0.3, z: 0.2 });
/** Sweep the beam from HAND across a point, from `dx` metres left of it to `dx` right, over `n` frames. */
async function sweepAcross(s, h, p, dx = 0.3, n = 10) {
  for (let i = 0; i <= n; i++) {
    const x = p.x - dx + (2 * dx * i) / n;
    h.api.beam(HAND, sub({ x, y: p.y, z: p.z }, HAND));
    await frames(s, h, 1 / 60);
  }
}
const thrown = (h, bid) => h.api.targets().cards.filter((c) => String(c.id).startsWith(bid + '.'));

test('spillLead: on the game clocks, the way of a card thrown in this hold runs at SPILL.rate of the song (never slower than the field), to SPILL.leadS at most, and the lead is given back on field time after', () => {
  let l = 0;
  for (let i = 0; i < 60; i++) l = spillLead(l, 1 / 60, 0.03 / 60, true);   // a second of hold, the field at 0.03
  assert.ok(Math.abs(l - (SPILL.rate - 0.03)) < 1e-9, 'a second of hold: rate less the field rate: ' + l);
  assert.equal(spillLead(0, 1, 0.03, false), 0, 'a card thrown before the hold keeps the field rate');
  for (let i = 0; i < 600; i++) l = spillLead(l, 1 / 60, 0.03 / 60, true);
  assert.equal(l, SPILL.leadS, 'never more than leadS');
  assert.equal(spillLead(0.2, 0.1, 0.05, true), 0.2, 'no gain while the field is faster than the spill (the ease in), and never a loss');
  const back = spillLead(0.3, 0.1, 0.1, false);
  assert.ok(Math.abs(back - (0.3 - 0.1 * SPILL.settle)) < 1e-9, 'after the hold it shrinks by settle of each field second');
  assert.ok(spillLead(0.3, 0.1, 0.25, false) < back, 'faster in the catch-up, on field time');
  assert.ok(SPILL.settle < 1, 'the card\'s own clock never stops or runs back');
  assert.equal(spillLead(0.01, 1, 1, false), 0, 'never below 0');
  assert.equal(spillLead(NaN, NaN, NaN, true), 0, 'bad numbers: none');
  assert.equal(spillLead(0.1, 0, 0, false), 0.1, 'a frame where no clock moved (a held clock) changes nothing');
  // the whole lead is given back within leadS / settle field seconds, under the shortest thrown flight (FLASH.leastS)
  // less what a hold moves the field, so a spilled card still reaches the edge on its beat
  assert.ok(SPILL.leadS / SPILL.settle < FLASH.leastS - 0.1, 'given back before the edge');
});

test('beamGate: a waiting card is never cut, and stops waiting the first frame the beam does not touch it', () => {
  assert.deepEqual({ ...beamGate(true, true) }, { cut: false, off: true });
  assert.deepEqual({ ...beamGate(true, false) }, { cut: false, off: false });
  assert.deepEqual({ ...beamGate(false, true) }, { cut: true, off: false });
  assert.deepEqual({ ...beamGate(false, null) }, { cut: false, off: false });
  const out = { cut: false, off: false };
  assert.equal(beamGate(false, { at: 1 }, out), out, 'writes into the object it is given');
});

test('pass 27: in a Stillness the laser opens a flash bubble, its three cards spill out slowly, each is cut by laser in the hold, and every break ends at normal speed', async () => {
  const s = stage('');
  s.cut.setPlan([{ type: 'bubble', kind: 'flash', at: 1.0, popAt: 1.42, az: 0, el: 6 }]);
  const h = await mountIt(s);
  s.cut.flowDev({ charge: true, laseron: true });
  away(s, h);
  await frames(s, h, 1.3);
  const b = h.api.targets().bubbles[0];
  assert.ok(b && b.kind === 'flash', 'a flash bubble is up');
  assert.ok(h.api.squeeze('left'), 'time stopped');
  await frames(s, h, 0.4);   // past the field's ease in
  const b1 = h.api.targets().bubbles.find((q) => q.id === b.id);
  const thrown0 = h.api.stats().flashCards;
  const score0 = s.cut.score.score;
  // the beam goes into the bubble and RESTS there
  h.api.beam(HAND, sub(b1, HAND));
  await frames(s, h, 1 / 60);
  await frames(s, h, 1 / 60);
  const pop = s.events.pop.find((e) => e.id === b.id);
  assert.ok(pop && pop.by === 'laser', 'the laser opened it');
  assert.equal(s.cut.still.on, true, 'in the hold');
  assert.equal(h.api.stats().flashCards - thrown0, 3, 'three cards thrown');
  for (let i = 0; i < 50; i++) { h.api.beam(HAND, sub(b1, HAND)); await frames(s, h, 1 / 60); }
  assert.equal(s.events.cut.filter((e) => e.bubble === b.id).length, 0, 'the beam resting where the bubble was cuts none of its cards');
  assert.ok(h.api.stats().laser.letThrough > 0, 'it let them through');
  // they come out of the bubble, fanned, slowly (well short of their real speed)
  const up = thrown(h, b.id);
  assert.equal(up.length, 3, 'three cards in the air');
  for (const c of up) {
    const d = dist(c, b1);
    assert.ok(d > 0.12, 'out of the bubble after a second: ' + d.toFixed(3));
    assert.ok(d < 1.2, 'slowly: ' + d.toFixed(3));
  }
  const sorted = up.slice().sort((p, q) => p.x - q.x);
  assert.ok(dist(sorted[0], sorted[2]) > 0.1, 'fanned apart: ' + dist(sorted[0], sorted[2]).toFixed(3));
  assert.ok(h.api.stats().laser.leads.every((l) => l > 0), 'their way runs ahead of the field');
  // the beam steps off (the frame it moves still sweeps across them; the next one is clear of them), then takes each
  // card in turn, in the hold
  away(s, h);
  await frames(s, h, 2 / 60);
  assert.equal(h.api.stats().laser.waiting, 0, 'the beam left them: none waits');
  for (const c of up) {
    const now = thrown(h, b.id).find((q) => q.id === c.id) || c;
    await sweepAcross(s, h, now, 0.25, 8);
    away(s, h);
    await frames(s, h, 1 / 60);
    const cut = s.events.cut.find((e) => e.id === c.id);
    assert.ok(cut, 'card ' + c.id + ' cut');
    assert.equal(cut.by, 'laser');
  }
  assert.equal(s.cut.still.on, true, 'all three cut inside the hold');
  assert.equal(s.events.cut.filter((e) => e.bubble === b.id).length, 3, 'three cards cut');
  assert.ok(s.cut.score.score > score0, 'their points counted');
  const br = h.api.breaking();
  assert.equal(br.cards.filter((q) => String(q.id).startsWith(b.id + '.')).length, 3, 'all three breaking in slow motion');
  assert.ok(br.fx < 0.1, 'on the slow fx clock');
  for (let i = 0; i < 600 && s.cut.still.on; i++) await frames(s, h, 1 / 60);
  assert.equal(s.cut.still.on, false, 'the hold ended');
  assert.equal(h.api.breaking().fx, 1, 'normal speed from the end of the hold');
  await frames(s, h, 0.45);
  assert.equal(h.api.breaking().cards.length, 0, 'every break finished');
  assert.equal(h.api.breaking().bubbles.length, 0, 'the bubble\'s pop finished too');
  assert.equal(s.events.miss.filter((e) => String(e.id).startsWith(b.id + '.')).length, 0, 'nothing lost');
  h.dispose();
});

test('pass 27: out of a hold the resting beam lets a flash bubble\'s cards fly out, a sweep then cuts them; a shot-popped flash bubble\'s cards are cut at the first touch', async () => {
  const s = stage('');
  s.cut.setPlan([
    { type: 'bubble', kind: 'flash', at: 1.0, popAt: 1.42, az: -14, el: 6 },
    { type: 'bubble', kind: 'flash', at: 1.0, popAt: 1.42, az: 14, el: 6 },
  ]);
  const h = await mountIt(s);
  s.cut.flowDev({ laseron: true });
  away(s, h);
  await frames(s, h, 1.3);
  const [bl, br] = h.api.targets().bubbles.slice().sort((p, q) => p.x - q.x);
  assert.ok(bl && br, 'two flash bubbles');
  h.api.beam(HAND, sub(bl, HAND));
  for (let i = 0; i < 6; i++) { h.api.beam(HAND, sub(bl, HAND)); await frames(s, h, 1 / 60); }
  assert.ok(s.events.pop.find((e) => e.id === bl.id && e.by === 'laser'), 'the beam opened it');
  assert.equal(s.events.cut.filter((e) => e.bubble === bl.id).length, 0, 'not one of its cards cut by the beam that opened it');
  assert.equal(thrown(h, bl.id).length, 3);
  away(s, h);
  await frames(s, h, 2 / 60);
  for (const c of thrown(h, bl.id)) await sweepAcross(s, h, thrown(h, bl.id).find((q) => q.id === c.id) || c, 0.3, 8);
  assert.equal(s.events.cut.filter((e) => e.bubble === bl.id && e.by === 'laser').length, 3, 'a sweep cuts each of them');
  // the other one popped by a shot: its cards wait for nothing
  away(s, h);
  h.api.fireAt(br, 'right', HAND);
  for (let i = 0; i < 40 && !s.events.pop.find((e) => e.id === br.id); i++) await frames(s, h, 1 / 60);
  assert.ok(s.events.pop.find((e) => e.id === br.id && e.by !== 'laser'), 'shot');
  assert.equal(h.api.stats().laser.waiting, 0, 'a shot bubble\'s cards wait for no beam');
  h.dispose();
});

test('pass 27: the other kinds in a Stillness: the laser pops each by laser, the pop plays slowly in the hold and ends at normal speed, and plays no effect (pass 22)', async () => {
  for (const kind of ['subliminal', 'spiral', 'glitch']) {
    const s = stage('');
    s.cut.setPlan([{ type: 'bubble', kind, at: 1.0, popAt: 1.42, az: 0, el: 6 }]);
    const h = await mountIt(s);
    s.cut.flowDev({ charge: true, laseron: true });
    away(s, h);
    await frames(s, h, 1.3);
    const b = h.api.targets().bubbles[0];
    assert.ok(h.api.squeeze('left'));
    await frames(s, h, 0.4);
    await sweepAcross(s, h, h.api.targets().bubbles.find((q) => q.id === b.id), 0.3, 10);
    const pop = s.events.pop.find((e) => e.id === b.id);
    assert.ok(pop && pop.by === 'laser', kind + ' popped by laser');
    assert.equal(s.cut.still.on, true);
    await frames(s, h, 0.8);
    const k = h.api.breaking().bubbles.find((q) => q.id === b.id);
    assert.ok(k && k.age < 0.1, kind + ' pops slowly in the hold');
    for (let i = 0; i < 600 && s.cut.still.on; i++) await frames(s, h, 1 / 60);
    await frames(s, h, 0.5);
    assert.equal(h.api.breaking().bubbles.length, 0, kind + ' pop finished after the hold');
    assert.equal(s.events.payload.filter((p) => p.id === b.id).length, 0, kind + ': no effect, as every laser pop (pass 22)');
    h.dispose();
  }
});
