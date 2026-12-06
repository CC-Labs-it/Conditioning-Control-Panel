// Page Tilt keeps the slots still (owner call 2026-11-30, handoff-1130/tc-beta-perf): the slots the phone shell, the
// cockpit and the pile measure from the counter and the button zone read the box as laid out, with #world's turn taken
// out, so a lean of the world no longer moves --ps-top, --ps-body, --ck-ups-y or --pile-* (each move restyled the page).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { unturn } from '../ui/perf.js';

/** What getBoundingClientRect answers for a laid-out box under a turn about (ox, oy) plus a shift (e, f). */
function onScreen(r, m) {
  const pts = [[r.left, r.top], [r.left + r.width, r.top], [r.left, r.top + r.height], [r.left + r.width, r.top + r.height]]
    .map(([x, y]) => [m.ox + m.a * (x - m.ox) + m.c * (y - m.oy) + m.e, m.oy + m.b * (x - m.ox) + m.d * (y - m.oy) + m.f]);
  const xs = pts.map((p) => p[0]), ys = pts.map((p) => p[1]);
  const left = Math.min(...xs), top = Math.min(...ys), right = Math.max(...xs), bottom = Math.max(...ys);
  return { left, top, right, bottom, width: right - left, height: bottom - top, x: left, y: top };
}
const turn = (deg, ox = 195, oy = 422, e = 0, f = 0) => { const t = deg * Math.PI / 180; return { a: Math.cos(t), b: Math.sin(t), c: -Math.sin(t), d: Math.cos(t), e, f, ox, oy }; };
const close = (a, b, eps = 1 / 32) => Math.abs(a - b) <= eps;

test('a box read under the lean comes back to its laid-out place, at full lean both ways and between', () => {
  const counter = { left: 24, top: 70.5, width: 342, height: 46, right: 366, bottom: 116.5 };
  const zone = { left: 8, top: 600, width: 374, height: 180, right: 382, bottom: 780 };
  for (const deg of [-2.2, -1.1, -0.05, 0.05, 1.1, 2.2]) {
    for (const box of [counter, zone]) {
      const seen = onScreen(box, turn(deg));
      assert.ok(!close(seen.top, box.top, 0.5) || Math.abs(deg) < 0.5, `the lean moves the box on screen (${deg})`);
      const back = unturn(seen, turn(deg));
      for (const k of ['left', 'top', 'width', 'height', 'right', 'bottom']) assert.ok(close(back[k], box[k]), `${deg} deg ${k}: ${back[k]} vs ${box[k]}`);
    }
  }
});

test('so the slot numbers the shell writes stay the same through the whole lean', () => {
  const counter = { left: 24, top: 70.5, width: 342, height: 46 };
  const tops = new Set();
  for (let i = 0; i <= 84; i++) {
    const deg = -2.2 + (4.4 * i) / 84;
    const back = unturn(onScreen(counter, turn(deg)), turn(deg));
    tops.add(Math.max(96, Math.round(back.top + back.height + 6)));   // phone-shell measure: --ps-top
  }
  assert.deepEqual([...tops], [123]);
});

test('no turn: the box as read, the very same object', () => {
  const r = { left: 1, top: 2, width: 3, height: 4 };
  assert.equal(unturn(r, null), r);
  const shifted = unturn({ left: 10, top: 20, width: 30, height: 40 }, { a: 1, b: 0, c: 0, d: 1, e: 5, f: -3, ox: 0, oy: 0 });
  assert.deepEqual([shifted.left, shifted.top, shifted.width, shifted.height], [5, 23, 30, 40]);
  // a turn it does not expect (a quarter turn) is left as read
  const q = { left: 1, top: 2, width: 3, height: 4 };
  assert.equal(unturn(q, turn(45)), q);
});

test('the slot reads inside the world go through untilt', () => {
  const src = (f) => readFileSync(new URL('../ui/' + f, import.meta.url), 'utf8');
  assert.match(src('phone-shell.js'), /const rect = \(el\) => \(el \? untilt\(el, fresh\) : null\);/);
  assert.match(src('phone-shell.js'), /const zone = untilt\(\$\('btn-zone'\)\);/);
  assert.match(src('cockpit.js'), /safe\(\(\) => untilt\(el, fresh\)\)/);
  assert.match(src('pile.js'), /const z = at \? null : untilt\(doc\.getElementById\('btn-zone'\)\);/);
});
