// tests/sky-star-press.test.mjs - pressing the Renewal Sky's stars (owner 2026-12-17: "they just got a terrible
// hitbox"): ui/sky-layout.js says what a press reaches, ui/prestige-sky.js asks it.
import { runInNewContext } from 'node:vm';
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { SHOOTER_LAG, shooterReach, shooterUnder, starReach, starUnder, tapSlop } from '../ui/sky-layout.js';

const src = readFileSync(new URL('../ui/prestige-sky.js', import.meta.url), 'utf8');

test('a star takes a press over its whole drawn size and a margin, a finger gets more', () => {
  for (const sr of [9, 12, 17, 27, 34, 60]) {
    assert.ok(starReach(sr) >= sr + 6 && starReach(sr) >= 22, `mouse, drawn ${sr}`);
    assert.ok(starReach(sr, true) >= sr + 10 && starReach(sr, true) >= 26, `finger, drawn ${sr}`);
  }
});

test('a star that is not drawn takes no press, and the nearest of two wins', () => {
  const hidden = { id: 'hidden', sx: 100, sy: 100, sr: 0 }, a = { id: 'a', sx: 110, sy: 100, sr: 12 }, b = { id: 'b', sx: 140, sy: 100, sr: 12 };
  assert.equal(starUnder([hidden, a, b], 101, 100, true)?.id, 'a');
  assert.equal(starUnder([hidden], 100, 100, true), null);
  assert.equal(starUnder([a, b], 127, 100, true)?.id, 'b');
  assert.equal(starUnder([{ id: 'unplaced' }, a], 300, 300), null);
});

test('a Golden Star is caught across its whole glow and just behind it, not from far off', () => {
  const o = { x: 400, y: 200, s: 60, caught: false, trail: [[200, 200, 9.5], [350, 200, 9.9], [400, 200, 10]] };
  assert.ok(shooterReach(60) >= 60 && shooterReach(60, true) > shooterReach(60));
  assert.equal(shooterUnder([o], 458, 200, 10), o, 'the edge of the glow');
  assert.equal(shooterUnder([o], 290, 200, 10), o, 'where it was a tenth of a second ago');
  assert.equal(shooterUnder([o], 200, 200, 10), null, `older than ${SHOOTER_LAG} s is gone`);
  assert.equal(shooterUnder([o], 480, 200, 10), null);
  assert.equal(shooterUnder([{ ...o, caught: true }], 400, 200, 10), null, 'once');
  assert.equal(shooterUnder([{ s: 60, trail: [] }], 400, 200, 10), null, 'not drawn yet');
});

test('a finger may roll further than a mouse and still tap', () => {
  assert.equal(tapSlop('mouse'), 6);
  assert.ok(tapSlop('touch') > tapSlop('mouse'));
});

test('the sky catches a Golden Star as the press lands and measures a tap from where it landed', () => {
  const down = src.slice(src.indexOf("cv.addEventListener('pointerdown'"), src.indexOf("cv.addEventListener('pointermove'"));
  assert.match(down, /catchShooter\(/);
  assert.match(down, /if \(frozen\(\)\) return;[\s\S]*catchShooter\(/, 'never while paused');
  assert.doesNotMatch(src, /moved \+=/, 'jitter never adds up to a drag');
});

test('a caught star leaves the first finger available for a pinch and consumes only that gesture', () => {
  const handlers = {}, taps = [], catches = [];
  const input = src.slice(src.indexOf('const ptrs = new Map()'), src.indexOf("cv.addEventListener('wheel'"));
  runInNewContext(input, {
    cv: { addEventListener: (name, fn) => { handlers[name] = fn; }, classList: { remove() {} } },
    skyZoomRange: () => ({}), phone: true, cam: { z: 1 }, camFly: null, frozen: () => false,
    fingers: () => ({ d: 10, m: { x: 0, y: 0 } }), s2w: () => [0, 0],
    catchShooter: x => { catches.push(x); return x === 10; },
    tapSlop, labelAt: x => { taps.push(x); return 0; }, goLane() {},
  });
  const fire = (type, id) => handlers[type]({ type, pointerId: id, button: 0, pointerType: 'touch', clientX: 10 * id, clientY: 0 });
  fire('pointerdown', 1); fire('pointerdown', 2);
  fire('pointerup', 1); fire('pointerup', 2);
  fire('pointerdown', 1); fire('pointerup', 1);
  fire('pointerdown', 3); fire('pointerup', 3);
  assert.deepEqual(catches, [10, 10, 30]);
  assert.deepEqual(taps, [30]);
});
