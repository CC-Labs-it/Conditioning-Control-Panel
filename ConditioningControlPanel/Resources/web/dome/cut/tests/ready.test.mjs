// Pass 22, lane READY: the seated default screen (a saved height wins), the left grip's Stillness, the ready burst's
// and the breath's timing, and the Stillness mark's place beside the waveform.
import { test } from 'node:test';
import assert from 'node:assert/strict';

const F = await import('../sync/screenFit.js');
const { pictureSpans, faceDeg } = await import('../sync/heart.js');
const R = await import('../play/readyFx.js');
const { createArcs } = await import('../play/buffFx.js');
const { LAYOUT, layoutBoxes, markBox } = await import('../hud/ui.js');
const { makeGrid } = await import('../core/contract.js');

const DEG = Math.PI / 180;
const memory = (init = null) => { const m = new Map(); if (init) m.set(F.FIT_KEY, init); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), m }; };

test('the default screen is one tilt step lower for a seated player, in a Session and in Play', () => {
  assert.equal(F.FIT_DEFAULT.tilt, 'lower');
  const lower = F.FIT.tilt.find((s) => s.id === 'lower').deg;
  for (const a of [16 / 9, 9 / 16]) {
    const s = pictureSpans(a, 'far');
    const o = F.fitSpans(s, F.FIT_DEFAULT);
    assert.ok(Math.abs((o.el - s.el) / DEG - lower) < 1e-9, 'the middle comes down by the lower step');
    assert.equal(o.halfAz, s.halfAz); assert.equal(o.halfEl, s.halfEl); assert.equal(o.r, s.r);
    assert.ok(Math.abs((o.drop - s.drop) / DEG + lower) < 1e-9, 'the drop carries it, so the instrument follows');
  }
  // Play wears the tilt row alone, one frozen object a step
  assert.deepEqual(F.playFit({ distance: 'far', size: 'bigger', tilt: 'higher' }), { distance: 'standard', size: 'standard', tilt: 'higher' });
  assert.equal(F.playFit(F.FIT_DEFAULT), F.playFit({ tilt: 'lower' }));
  // the plan's face turns with it
  const f0 = faceDeg(9 / 16, 'far'), f1 = F.tiltFace(f0, F.FIT_DEFAULT);
  assert.equal(f1.el, f0.el + lower); assert.equal(f1.lo, f0.lo + lower); assert.equal(f1.hi, f0.hi + lower);
  assert.equal(F.tiltFace(f0, { tilt: 'standard' }), f0);
});

test('a saved height wins; a record from before whose tilt nobody picked gets the seated default', () => {
  assert.deepEqual(F.createFitStore({ storage: memory() }).get(), F.FIT_DEFAULT, 'nothing saved: the seated default');
  // before pass 22 every record carried tilt 'standard' by default: a player who only moved the distance
  const only = F.createFitStore({ storage: memory(JSON.stringify({ distance: 'back', size: 'standard', tilt: 'standard' }))}).get();
  assert.deepEqual(only, { distance: 'back', size: 'standard', tilt: 'lower' });
  // a player who chose a height keeps it
  for (const t of ['higher', 'lying']) {
    assert.equal(F.createFitStore({ storage: memory(JSON.stringify({ distance: 'standard', size: 'standard', tilt: t }))}).get().tilt, t);
  }
  // picking 'usual' now is remembered as a pick
  const st = memory();
  const a = F.createFitStore({ storage: st });
  a.pick('screenTilt', 'standard');
  assert.equal(JSON.parse(st.m.get(F.FIT_KEY)).tiltPicked, true);
  assert.equal(F.createFitStore({ storage: st }).get().tilt, 'standard', 'the usual height picked in the menu stays');
  // the reset row puts the seated default back and is offered only away from it
  assert.equal(F.fitRows('session', F.FIT_DEFAULT).find((r) => r.key === F.RESET_KEY).on, false);
  assert.equal(F.fitRows('session', { tilt: 'standard' }).find((r) => r.key === F.RESET_KEY).on, true);
  a.pick(F.RESET_KEY);
  assert.deepEqual(F.createFitStore({ storage: st }).get(), F.FIT_DEFAULT);
});

test('only the left grip (or the flat page) starts the Stillness; the right is kept for the next power-up', () => {
  assert.equal(R.STILL_HAND, 'left');
  assert.equal(R.stillHand('left'), true);
  assert.equal(R.stillHand('mouse'), true);
  assert.equal(R.stillHand('right'), false);
  assert.equal(R.stillHand(undefined), false);
});

test('the ready burst rises over at least 0.3 s and is gone by 0.6 s, the ring opening outward', () => {
  const o = { a: 0, k: 0, done: true };
  assert.equal(R.READY.burstS, 0.6);
  assert.ok(R.READY.riseS >= 0.3);
  let prev = -1;
  for (let t = 0; t <= R.READY.riseS + 1e-9; t += 0.01) { R.burstLook(t, false, o); assert.ok(o.a >= prev - 1e-12, 'never falls while it rises'); prev = o.a; }
  assert.ok(R.burstLook(0.05, false, o).a < 0.2, 'no flash: barely there at 50 ms');
  assert.ok(Math.abs(R.burstLook(R.READY.riseS, false, o).a - 1) < 1e-9);
  assert.ok(R.burstLook(0.5, false, o).a < R.burstLook(0.4, false, { a: 0, k: 0, done: true }).a);
  assert.equal(R.burstLook(0.6, false, o).done, true);
  assert.equal(o.a, 0);
  assert.ok(R.burstLook(0.3, false, o).k > R.burstLook(0.1, false, { a: 0, k: 0, done: true }).k, 'the ring opens outward');
  assert.equal(R.burstLook(0.3, true, o).k, 0, 'low motion: the ring does not move');
  // the arcs' own shapes rise over the same floor
  for (const sh of [R.BURST_ARC, R.SHORT_ARC]) {
    assert.ok(sh.inS >= 0.3);
    assert.ok(R.shapeAlpha(0.04, sh) < 0.1);
    assert.equal(R.shapeAlpha(sh.lifeS, sh), 0);
  }
});

test('the breath is one slow swell a bar, a short arc every second bar', () => {
  const grid = makeGrid({ bpm: 120, offset: 0, source: 'test' });
  const b = { bar: 0, phase: 0 };
  // 120 bpm: a bar is 2 s; the breath is 0 on the bar line and 1 halfway, never a step
  assert.equal(R.barAt(grid, 0.001, b).bar, 0);
  assert.ok(R.breathOf(R.barAt(grid, 0.001, b).phase) < 0.01);
  assert.ok(R.breathOf(R.barAt(grid, 1.0, b).phase) > 0.99);
  assert.equal(R.barAt(grid, 2.2, b).bar, 1);
  let prev = R.breathOf(R.barAt(grid, 0, b).phase), worst = 0;
  for (let t = 0.01; t < 8; t += 0.01) { const v = R.breathOf(R.barAt(grid, t, b).phase); worst = Math.max(worst, Math.abs(v - prev)); prev = v; }
  assert.ok(worst < 0.02, 'smooth at 100 frames a second (no blink): ' + worst);
  assert.equal(R.breathOf(0.3, true), 0.5, 'low motion: steady');
  // a short arc on every second bar line
  const due = [];
  let last = 0;
  for (let t = 0; t < 12.05; t += 0.05) { const n = R.barAt(grid, t, b).bar; if (R.arcDue(last, n)) due.push(n); last = n; }
  assert.deepEqual(due, [2, 4, 6]);
});

test('the ready look draws on the sprite layer and fires at most one arc at a time, none at low motion', () => {
  const calls = { ring: 0, dot: 0 };
  const sprites = { ring: () => calls.ring++, dot: () => calls.dot++ };
  const arcs = createArcs({});
  const fx = R.createReadyFx();
  const grid = makeGrid({ bpm: 120, offset: 0, source: 'test' });
  const p = { x: -0.2, y: 1, z: -0.4 }, d = { x: 0, y: 0, z: -1 }, eye = { x: 0, y: 1.2, z: 0 };
  const cols = { ring: [255, 210, 122], spark: [255, 228, 241] };
  fx.start();
  let t = 0, peakLive = 0;
  for (let i = 0; i < 60; i++) { fx.draw(sprites, arcs, p, d, eye, 0.019, grid, t, 1 / 60, false, cols, true, 1); arcs.step(1 / 60, eye); peakLive = Math.max(peakLive, arcs.live()); t += 1 / 60; }
  assert.equal(arcs.stats().fired, 1, 'one arc for the burst');
  assert.equal(peakLive, 1);
  assert.ok(calls.ring > 20 && calls.dot >= 6 * 20, 'the ring and its particles rode the sprite layer');
  assert.equal(fx.bursting, false, 'the burst is over by 0.6 s');
  // ready and unused for 8 s more (to about 9 s): short arcs on the lines of bars 2 and 4 (4 s and 8 s)
  for (let i = 0; i < 480; i++) { fx.draw(sprites, arcs, p, d, eye, 0.019, grid, t, 1 / 60, false, cols, true, 1); arcs.step(1 / 60, eye); t += 1 / 60; }
  assert.equal(fx.stats().shorts, 2);
  // low motion: no arc at all
  const arcs2 = createArcs({});
  const fx2 = R.createReadyFx();
  fx2.start();
  for (let i = 0; i < 400; i++) fx2.draw(sprites, arcs2, p, d, eye, 0.019, grid, i / 60, 1 / 60, true, cols, true, 1);
  assert.equal(arcs2.stats().fired, 0);
  // not ready: nothing
  const before = calls.ring;
  assert.equal(fx.draw(sprites, arcs, p, d, eye, 0.019, grid, t, 1 / 60, false, cols, false, 1), 0);
  assert.equal(calls.ring, before);
});

test('the Stillness mark sits beside the waveform, clear of the score, the meter and the song line, with its twin place free', () => {
  const boxes = layoutBoxes();
  const hit = (a, b) => a.x0 < b.x1 && b.x0 < a.x1 && a.y0 < b.y1 && b.y0 < a.y1;
  for (const side of [-1, 1]) {
    const m = markBox(side);
    for (const [k, b] of Object.entries(boxes)) if (k !== 'wave') assert.equal(hit(m, b), false, `mark ${side} against ${k}`);
    assert.ok(Math.abs(m.x0 + m.x1) / 2 > LAYOUT.waveHalf, 'beside the waveform, past its end');
    assert.ok(m.y0 > -LAYOUT.hDeg / 2 && m.x0 > -LAYOUT.wDeg / 2 && m.x1 < LAYOUT.wDeg / 2, 'inside the strip (no draw of its own)');
  }
  assert.ok(LAYOUT.markX < 0, 'the left grip\'s mark on the left');
});
