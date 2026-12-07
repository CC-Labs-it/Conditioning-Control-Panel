// Phone heat (2026-11-29, handoff-1129/tc-heat): the numbers stay off on a desktop, the Wall grid shrinks only when
// told, the spiral turn between two steps is never paid twice, and the CSS sweep's rules.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { HEAT, HEAT_DEFAULTS, CAPS, LITE, TABLET } from '../ui/perf.js';
import { boxSeen, sweepable } from '../ui/loop-sweep.js';
import { wallGrid, middleCells } from '../ui/unlocks/routes/slides.js';

test('without a window (a desktop stand-in) every heat number is 0 and the caps are off', () => {
  assert.equal(LITE, false); assert.equal(TABLET, false); assert.equal(CAPS, false);
  assert.deepEqual(Object.keys(HEAT).sort(), Object.keys(HEAT_DEFAULTS).sort());
  for (const v of Object.values(HEAT)) assert.equal(v, 0);
  assert.ok(HEAT_DEFAULTS.loopFps > 0 && HEAT_DEFAULTS.wallTiles > 0 && HEAT_DEFAULTS.wallMovers > 0);
});

test('the Wall grid is the old one with no cap, and fits the cap with the overhang cell when given one', () => {
  for (const [w, h] of [[390, 844], [1440, 900], [1024, 1366], [320, 568]]) {
    const old = Math.ceil(Math.sqrt((w * h) / 34));
    assert.deepEqual(wallGrid(w, h, 0), { cell: old, cols: Math.ceil((w + old) / old), rows: Math.ceil((h + old) / old) });
    const g = wallGrid(w, h, 16);
    assert.ok(g.cols * g.rows <= 16, `${w}x${h} -> ${g.cols}x${g.rows}`);
    assert.ok(g.cols * g.cell >= w + g.cell / 2 && g.rows * g.cell >= h + g.cell / 2, 'the sway never shows an edge');
  }
});

test('the drifting tiles are the ones nearest the middle of the page', () => {
  const { cell, cols, rows } = wallGrid(390, 844, 16);
  const mid = middleCells(cols, rows, cell, 390, 844, 4);
  assert.equal(mid.size, 4);
  const cx = 390 / 2 + cell / 2, cy = 844 / 2 + cell / 2;
  const d = (i) => Math.hypot((i % cols + 0.5) * cell - cx, (Math.floor(i / cols) + 0.5) * cell - cy);
  const worstIn = Math.max(...[...mid].map(d));
  for (let i = 0; i < cols * rows; i++) if (!mid.has(i)) assert.ok(d(i) >= worstIn - 1e-9);
  assert.equal(middleCells(cols, rows, cell, 390, 844, 0).size, 0);
});

test('the loop sweep pauses only endless loops on boxes off the page', () => {
  assert.equal(boxSeen({ width: 10, height: 10, left: 5, top: 5, right: 15, bottom: 15 }, 100, 100), true);
  assert.equal(boxSeen({ width: 0, height: 10, left: 5, top: 5, right: 5, bottom: 15 }, 100, 100), false);
  assert.equal(boxSeen({ width: 10, height: 10, left: 120, top: 5, right: 130, bottom: 15 }, 100, 100), false);
  assert.equal(boxSeen({ width: 10, height: 10, left: -20, top: 5, right: -10, bottom: 15 }, 100, 100), false);
  const loop = (name, iterations) => ({ animationName: name, effect: { getTiming: () => ({ iterations }) } });
  assert.equal(sweepable(loop('dk-new-shine', Infinity)), true);
  assert.equal(sweepable(loop('pop', 1)), false);
  assert.equal(sweepable({ effect: { getTiming: () => ({ iterations: Infinity }) } }), true, 'an endless WAAPI loop too');
  assert.equal(sweepable({ effect: { getTiming: () => ({ iterations: 3 }) } }), false);
});

test('a spiral glided between steps lands where a spiral stepped every frame lands, and turns on every frame', async () => {
  const anything = new Proxy(() => anything, { get: (_, k) => (k === Symbol.toPrimitive ? () => 0 : anything), apply: () => anything });
  globalThis.window = { innerWidth: 390, innerHeight: 844, devicePixelRatio: 3, addEventListener() {}, removeEventListener() {} };
  globalThis.performance ??= { now: () => 0 };
  const { createSpiral, glideSpirals } = await import('../fx/spiral.js');
  const canvas = () => ({ width: 0, height: 0, style: { transform: '' }, classList: { add() {}, remove() {} }, getContext: () => anything });
  const angle = (c) => Number(/rotate\(([-\d.]+)rad\)/.exec(c.style.transform)?.[1]);
  const ca = canvas(), cb = canvas();
  const a = createSpiral(ca, { manual: true }), b = createSpiral(cb, { manual: true });
  a.show();
  const f = 1 / 60, seen = [];
  for (let i = 0; i < 90; i++) a.step(f);
  a.hide();   // a off the glide list: only b glides
  b.show();
  for (let i = 0; i < 45; i++) { glideSpirals(f); seen.push(angle(cb)); b.step(2 * f); seen.push(angle(cb)); }
  assert.ok(Math.abs(angle(ca) - angle(cb)) < 1e-4, `${angle(ca)} vs ${angle(cb)}`);
  for (let i = 1; i < seen.length; i++) assert.ok(seen[i] !== seen[i - 1], 'the turn moved on every frame');
  b.dispose(); a.dispose();
  delete globalThis.window;
});
