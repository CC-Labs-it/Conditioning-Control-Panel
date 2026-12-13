import test from 'node:test';
import assert from 'node:assert/strict';
import { createGovernor, governorVerdict, dynLines, createDynRes, GOVERNOR, DYNRES } from '../render/quality.js';

function feedAt(g, ms, displayMs, seconds) {
  const out = [];
  for (let t = 0; t < seconds; t += ms / 1000) {
    const r = g.sample(ms, displayMs);
    if (r) out.push(r);
  }
  return out;
}

test('500 Hz display (2.0 ms) floors governorVerdict at 16.0 ms so 60-500 fps never drops tier', () => {
  for (const frameMs of [2.0, 4.17, 6.94, 8.33, 12.0, 16.0]) {
    const buf = Array.from({ length: 60 }, () => frameMs);
    const v = governorVerdict(buf, GOVERNOR, 2.0);
    assert.equal(v.slow, false, `frameMs=${frameMs} must not be slow at 500 Hz`);
    assert.equal(v.fast, true, `frameMs=${frameMs} must be fast enough to recover at 500 Hz`);
  }

  // Steady 120 Hz (8.33 ms) or 60 Hz (16.67 ms) on a 500 Hz monitor holds 'high' and recovers from 'phone'.
  assert.deepEqual(feedAt(createGovernor({ tier: 'high' }), 8.33, 2.0, 10), []);
  assert.deepEqual(feedAt(createGovernor({ tier: 'high' }), 16.0, 2.0, 10), []);
  assert.deepEqual(feedAt(createGovernor({ tier: 'phone', ceiling: 'high' }), 8.33, 2.0, GOVERNOR.upS * 2 + 1), ['mid', 'high']);

  // Single 18 ms hitch at 500 Hz (p95 = 18 ms) is under 48 ms and does not trigger false downgrade.
  const hitchBuf = Array.from({ length: 59 }, () => 8.0);
  hitchBuf.push(18.0);
  assert.equal(governorVerdict(hitchBuf, GOVERNOR, 2.0).slow, false);

  // Genuine slow frames (> 20 ms mean or > 48 ms p95) still step down after downS.
  assert.deepEqual(feedAt(createGovernor({ tier: 'high' }), 26.0, 2.0, GOVERNOR.downS + 0.5), ['mid']);
});

test('high-refresh displays (240 Hz, 360 Hz, 500 Hz) clamp dynLines target >= 16.0 ms so renderScale stays 1.0', () => {
  for (const displayMs of [2.0, 2.78, 4.17, 6.94]) {
    const { target, slow } = dynLines(displayMs, 0);
    assert.equal(target, 16.0, `displayMs=${displayMs} floors target at 16.0 ms`);
    assert.equal(slow, 16.0 + 16.0 * DYNRES.slowShare);

    const d = createDynRes();
    for (let t = 0; t < 15000; t += 8.33) {
      d.sample(8.33, target, slow);
    }
    assert.equal(d.scale, 1, `renderScale stays 1.0 at 120 fps on ${Math.round(1000 / displayMs)} Hz`);
  }

  // 60 Hz (16.7 ms) and slow display (33.3 ms -> clamped 17.5 ms) remain unchanged.
  const sixty = dynLines(16.7, 0);
  assert.equal(sixty.target, 16.7);
  assert.ok(Math.abs(sixty.slow - (16.7 + 16.7 * DYNRES.slowShare)) < 1e-9);
  assert.equal(dynLines(33.3, 0).target, DYNRES.displayMaxMs);
});
