// Lane COLLAGE: the Ken Burns paths on the collage (show/kenburns.js) and the `collage` option table.
import test from 'node:test';
import assert from 'node:assert/strict';
import { KB, kbSeed, kbWindow, composeFit, barPush, createKenBurns } from '../show/kenburns.js';
import { COLLAGE_CHOICES, COLLAGE_DEFAULT, collageOf } from '../show/collage.js';

test('the collage option has three steps with the middle as default, scaling every effect upward', () => {
  assert.deepEqual([...COLLAGE_CHOICES], ['calm', 'alive', 'wild']);
  assert.equal(COLLAGE_DEFAULT, 'alive');
  for (const k of ['kb', 'pace', 'motes', 'spiral']) {
    assert.ok(collageOf('calm')[k] < collageOf('alive')[k] && collageOf('alive')[k] < collageOf('wild')[k], k);
  }
  assert.equal(collageOf('nonsense'), collageOf('alive'));
});

test('a window never shows past its picture, at any travel up to wild', () => {
  for (let i = 0; i < 72; i++) {
    const s = kbSeed(i);
    for (let tau = 0; tau < 600; tau += 3.7) {
      for (const amt of [0, 0.5, 1, 1.45 * 1.35]) {
        const w = kbWindow(s, tau, amt);
        assert.ok(w.z >= 1 - 1e-9, 'never zooms out');
        assert.ok(w.ox >= -1e-9 && w.oy >= -1e-9, 'inside at the low edge');
        assert.ok(w.ox + w.s <= 1 + 1e-9 && w.oy + w.s <= 1 + 1e-9, 'inside at the high edge');
      }
    }
  }
});

test('each tile has its own path: no two neighbours share a period or a phase', () => {
  const seen = new Set();
  for (let i = 0; i < 72; i++) {
    const s = kbSeed(i);
    const key = s.w1.toFixed(5) + ':' + s.p1.toFixed(4);
    assert.ok(!seen.has(key), 'tile ' + i);
    seen.add(key);
    const P = (2 * Math.PI) / s.w1;
    assert.ok(P >= KB.periodS[0] - 1e-6 && P <= KB.periodS[1] + 1e-6, 'the slowest sine sits in the period range');
  }
});

test('never still and never fast: the window moves every second of a long run, and slowly', () => {
  const inp = { amount: 1, pace: 1, sectionE: 0.6, barPhase: 0, playing: true, motion: 1 };
  for (let i = 0; i < 20; i++) {
    const kb = createKenBurns();
    const seed = kbSeed(i);
    let prev = kbWindow(seed, kb.tau, kb.travel, {});
    let minMove = Infinity, maxSpeed = 0;
    let tau = 0;
    for (let s = 0; s < 600; s++) {
      // one second of wall time at a bar every 1.875 s (128 BPM): the bar push is in the mix
      for (let f = 0; f < 30; f++) { inp.barPhase = ((s * 30 + f) / 30 / 1.875) % 1; kb.step(1 / 30, inp); }
      tau = kb.tau;
      const w = kbWindow(seed, tau, kb.travel, {});
      const move = Math.hypot(w.ox - prev.ox, w.oy - prev.oy) + Math.abs(w.s - prev.s);
      if (move < minMove) minMove = move;
      if (move > maxSpeed) maxSpeed = move;
      prev = w;
    }
    assert.ok(minMove > 2e-4, `tile ${i} was still for a second (${minMove})`);
    // a tile is about 25 degrees across: 8 per cent of its picture a second is the dome's own comfort ceiling of 2 degrees
    assert.ok(maxSpeed < 0.08, `tile ${i} moved too fast (${maxSpeed} of the picture in a second)`);
  }
});

test('the music leans on it: the clock runs faster just after a bar line and in a hotter section, and halves in low motion', () => {
  assert.equal(barPush(0), 1);
  assert.equal(barPush(0.5), 0);
  assert.ok(barPush(0.1) > barPush(0.2));
  const a = createKenBurns(), b = createKenBurns(), c = createKenBurns(), low = createKenBurns();
  a.step(0.1, { amount: 1, pace: 1, sectionE: 0.2, barPhase: 0.6, playing: true, motion: 1 });
  b.step(0.1, { amount: 1, pace: 1, sectionE: 0.2, barPhase: 0.0, playing: true, motion: 1 });
  c.step(0.1, { amount: 1, pace: 1, sectionE: 0.95, barPhase: 0.6, playing: true, motion: 1 });
  low.step(0.1, { amount: 1, pace: 1, sectionE: 0.2, barPhase: 0.6, playing: true, motion: 0.5 });
  assert.ok(b.rate > a.rate * 1.5, 'the push on a bar line');
  assert.ok(c.rate > a.rate, 'a hotter section');
  assert.ok(Math.abs(low.rate - a.rate / 2) < 1e-9, 'half in low motion');
  // the travel eases toward the section's: no jump on a section change
  const t = createKenBurns();
  const before = t.travel;
  t.step(1 / 60, { amount: 1, pace: 1, sectionE: 1, barPhase: 0.6, playing: true, motion: 1 });
  assert.ok(Math.abs(t.travel - before) < 0.01, 'a frame moves the travel a hair, never a jump');
});

test('composing a window into a cover fit keeps the picture inside the fit, and a held tile is left alone', () => {
  const fit = { x: 0.5, y: 1, z: 0.25, w: 0 };   // a wide picture fitted to a taller patch
  const w = { z: 1.2, s: 1 / 1.2, ox: 0.1, oy: 0.05 };
  composeFit(fit, w);
  assert.ok(Math.abs(fit.x - 0.5 / 1.2) < 1e-12 && Math.abs(fit.z - (0.25 + 0.5 * 0.1)) < 1e-12);
  assert.ok(fit.z >= 0.25 && fit.z + fit.x <= 0.75 + 1e-12, 'still inside the original fit window');
  const held = { x: 0.5, y: 1, z: 0.25, w: 0 };
  composeFit(held, w, 1);
  assert.deepEqual(held, { x: 0.5, y: 1, z: 0.25, w: 0 });
});
