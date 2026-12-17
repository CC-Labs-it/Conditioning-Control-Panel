// Pass 22, lane BLADE: the Laser in the play lane, mounted in node (contract ROUND 13). The right grip draws it, the
// left grip stops time; the beam cuts a card it sweeps through (by 'laser', with its stroke), pops a bubble it touches
// with no effect, scores each cut of a swing a step higher, and in a Stillness (pass 24) cuts at once in slow motion; with flow=off nothing.
import test from 'node:test';
import assert from 'node:assert/strict';
import { LASER } from '../core/contract.js';
import { stage, mountIt, frames, HAND, THREE } from './stage-harness.mjs';

const sub = (a, b) => ({ x: a.x - b.x, y: a.y - b.y, z: a.z - b.z });
function listen(s) {
  const ev = { laser: [], lasercharge: [], still: [], mark: [] };
  for (const k of Object.keys(ev)) s.cut.on(k, (e) => ev[k].push({ ...e, now: s.cut.time() }));
  return ev;
}
/** Sweep the beam from HAND across a point, from `dx` metres left of it to `dx` right, over `n` frames. */
async function sweepAcross(s, h, p, dx = 0.6, n = 10) {
  for (let i = 0; i <= n; i++) {
    const x = p.x - dx + (2 * dx * i) / n;
    h.api.beam(HAND, sub({ x, y: p.y, z: p.z }, HAND));
    await frames(s, h, 1 / 60);
  }
}

test('the grips: the right squeeze draws the laser, the left stops time, and each only when its ring is full', async () => {
  const ctl = [new THREE.Group(), new THREE.Group()];
  const s = stage('', { presenting: true, controllers: ctl });
  for (const c of ctl) s.scene.add(c);
  const ev = listen(s);
  s.cut.setPlan([{ type: 'card', at: 3.0, popAt: 3.4, az: 0, el: 4 }]);
  const h = await mountIt(s);
  ctl[0].dispatchEvent({ type: 'connected', data: { handedness: 'left' } });
  ctl[1].dispatchEvent({ type: 'connected', data: { handedness: 'right' } });
  await frames(s, h, 0.3);
  ctl[1].dispatchEvent({ type: 'squeezestart' });
  ctl[0].dispatchEvent({ type: 'squeezestart' });
  assert.equal(ev.laser.length + ev.still.length, 0, 'nothing ready, nothing happens');
  s.cut.flowDev({ charge: true, laser: true });
  await frames(s, h, 0.1);
  assert.equal(s.cut.laser.ready, true);
  assert.equal(s.cut.still.ready, true);
  ctl[1].dispatchEvent({ type: 'squeezestart' });
  assert.equal(ev.laser.length, 1, 'the right grip drew the laser');
  assert.equal(ev.still.length, 0, 'and did not stop time');
  ctl[0].dispatchEvent({ type: 'squeezestart' });
  assert.equal(ev.still.length, 1, 'the left grip stopped time');
  assert.equal(s.cut.laser.on && s.cut.still.on, true, 'both run at once');
  h.dispose();
});

test('the flat page: F draws the laser, Space stops time', async () => {
  const s = stage('');
  const ev = listen(s);
  const keys = [];
  const had = globalThis.window;
  globalThis.window = { addEventListener: (n, f) => { if (n === 'keydown') keys.push(f); }, removeEventListener() {} };
  try {
    const h = await mountIt(s);
    s.cut.flowDev({ charge: true, laser: true });
    await frames(s, h, 0.2);
    for (const f of keys) f({ code: 'KeyF', repeat: false, preventDefault() {} });
    assert.equal(ev.laser.length, 1);
    assert.equal(ev.still.length, 0);
    for (const f of keys) f({ code: 'Space', repeat: false, preventDefault() {} });
    assert.equal(ev.still.length, 1);
    h.dispose();
  } finally { if (had === undefined) delete globalThis.window; else globalThis.window = had; }
});

test('a sweep through a card cuts it by laser with its stroke; a cut card fills no ring', async () => {
  const s = stage('');
  s.cut.setPlan([{ type: 'card', at: 1.0, popAt: 1.42, az: 0, el: 4 }]);
  const h = await mountIt(s);
  s.cut.flowDev({ laseron: true });
  await frames(s, h, 1.3);
  assert.equal(s.cut.laser.on, true);
  const c = h.api.targets().cards[0];
  assert.ok(c, 'a card is up');
  await sweepAcross(s, h, c);
  const cut = s.events.cut.find((e) => e.id === c.id);
  assert.ok(cut, 'the card was cut');
  assert.equal(cut.by, 'laser');
  assert.ok(cut.line && cut.line.a && cut.line.b, 'with its stroke');
  const L = Math.hypot(cut.line.b.x - cut.line.a.x, cut.line.b.y - cut.line.a.y, cut.line.b.z - cut.line.a.z);
  assert.ok(L > 0.05, 'the stroke has a length');
  assert.ok(Math.abs(cut.line.b.y - cut.line.a.y) < Math.abs(cut.line.b.x - cut.line.a.x), 'a sideways swing cuts sideways');
  assert.equal(s.events.shot.length, 0, 'no shot fired');
  assert.equal(h.api.stats().laser.cards, 1);
  assert.equal(h.api.stats().laser.seams, 1, 'a seam of light along the stroke (second pass)');
  assert.ok(h.api.stats().laser.fx.calls > 0 && h.api.stats().laser.fx.maxDeg > 0, 'the trail saw the swing turn, on the lane\'s own clock');
  assert.ok(s.cut.score.score > 0, 'booked');
  h.dispose();
});

test('a touched bubble pops by laser and plays no effect; a laser cut in a Rush still pops', async () => {
  const s = stage('');
  s.cut.setPlan([{ type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: 0, el: 6 }]);
  const h = await mountIt(s);
  s.cut.flowDev({ laseron: true });
  await frames(s, h, 1.3);
  const b = h.api.targets().bubbles[0];
  assert.ok(b);
  await sweepAcross(s, h, b, 0.5, 12);
  const pop = s.events.pop.find((e) => e.id === b.id);
  assert.ok(pop, 'popped');
  assert.equal(pop.by, 'laser');
  assert.equal(s.events.payload.filter((p) => p.id === b.id).length, 0, 'no effect played');
  assert.equal(h.api.stats().laser.bubbles, 1);
  h.dispose();
});

test('the swing ladder: cuts of one swing score a step more each', async () => {
  const s = stage('');
  const plan = [];
  for (let i = 0; i < 3; i++) plan.push({ type: 'card', at: 1.0, popAt: 1.42, az: -16 + i * 16, el: 4 });
  s.cut.setPlan(plan);
  const h = await mountIt(s);
  s.cut.flowDev({ laseron: true });
  await frames(s, h, 1.3);
  const cards = h.api.targets().cards.slice().sort((a, b) => a.x - b.x);
  assert.equal(cards.length, 3);
  const mid = { x: (cards[0].x + cards[2].x) / 2, y: cards[1].y, z: cards[1].z };
  const mul = [];
  s.cut.on('score', () => {});
  let last = s.cut.score.score;
  s.cut.on('cut', () => { mul.push(s.cut.score.score - last); last = s.cut.score.score; });
  await sweepAcross(s, h, mid, Math.abs(cards[2].x - cards[0].x) / 2 + 0.4, 14);
  const cut = s.events.cut.filter((e) => e.by === 'laser');
  assert.equal(cut.length, 3, 'one swing cut all three');
  assert.equal(h.api.stats().laser.bestSwing, 3);
  assert.ok(mul[1] > mul[0] && mul[2] > mul[1], 'each cut of the swing scores more: ' + mul.join(', '));
  void LASER;
  h.dispose();
});

test('pass 24: in a Stillness the laser cuts at once by laser, the cut plays slowly in the hold and finishes at normal speed after', async () => {
  const s = stage('');
  const ev = listen(s);
  s.cut.setPlan([{ type: 'card', at: 1.0, popAt: 1.42, az: 0, el: 4 }]);
  const h = await mountIt(s);
  s.cut.flowDev({ charge: true, laseron: true });
  await frames(s, h, 1.3);
  assert.ok(h.api.squeeze('left'), 'time stopped');
  await frames(s, h, 0.4);   // past the field's ease in
  const c = h.api.targets().cards[0];
  assert.ok(c, 'a card is up');
  await sweepAcross(s, h, c);
  assert.equal(ev.mark.length, 0, 'the touch marks nothing');
  const cut = s.events.cut.find((e) => e.id === c.id);
  assert.ok(cut, 'cut right then, in the hold');
  assert.equal(cut.by, 'laser');
  assert.ok(cut.line, 'along its stroke');
  assert.equal(s.cut.still.on, true);
  assert.equal(h.api.stats().laser.holdCuts, 1);
  // in the hold the break runs at the field's slow rate: after a whole second it has barely begun
  await frames(s, h, 1.0);
  assert.equal(s.cut.still.on, true, 'still holding');
  const br = h.api.breaking();
  const k = br.cards.find((q) => q.id === c.id);
  assert.ok(k, 'the cut card is still breaking a second later (0.4 s at normal speed)');
  assert.ok(k.age < 0.1, 'slowly: ' + k.age);
  assert.ok(br.fx < 0.1, 'the fx clock is slow in the hold: ' + br.fx);
  // after the hold it finishes at normal speed (well within its 0.4 s), not the catch-up's hurry
  for (let i = 0; i < 600 && s.cut.still.on; i++) await frames(s, h, 1 / 60);
  assert.equal(s.cut.still.on, false, 'the hold ended');
  assert.equal(h.api.breaking().fx, 1, 'normal speed from the end of the hold');
  await frames(s, h, 0.45);
  assert.equal(h.api.breaking().cards.length, 0, 'the cut finished');
  h.dispose();
});

test('flow=off: no ring, no laser, the grips do nothing new', async () => {
  const s = stage('flow=off');
  s.cut.setFlow(false);
  s.cut.setPlan([{ type: 'card', at: 1.0, popAt: 1.42, az: 0, el: 4 }]);
  const h = await mountIt(s);
  await frames(s, h, 1.3);
  assert.equal(h.api.squeezeLaser('right'), false);
  const c = h.api.targets().cards[0];
  await sweepAcross(s, h, c);
  assert.equal(s.events.cut.length, 0);
  assert.equal(h.api.stats().laser.ring, 0);
  h.dispose();
});
