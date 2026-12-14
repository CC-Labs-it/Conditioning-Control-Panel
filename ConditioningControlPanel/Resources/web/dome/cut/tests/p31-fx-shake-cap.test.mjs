// node --test dome/cut/tests/p31-fx-shake-cap.test.mjs   pass 31 (FX, review): jolts from hits close together add up.
// A card that reaches the player is meant to move the field by struckAmp('card') at most (10 mm on the soft shake,
// 18 mm on strong), but two or three hits inside one jolt's life stacked to 12.35 mm in the headset probe. The SUM
// of the running jolts is now held to that size, scaled by the shake option; a single hit moves exactly as before.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { stage, mountIt } from './stage-harness.mjs';
import * as switches from '../../../dtrh/engine/xr/switches.js';
import { struckAmp, STRUCK, shakeAt } from '../play/rules.js';

async function trace(choice, hits, gapS) {
  const s = stage('');
  const h = await mountIt(s);
  switches.setOption('shake', choice);
  let peak = 0, k = 0, t = 0;
  const dt = 1 / 60;
  const steps = Math.round((STRUCK.lifeS * 2 + gapS * hits) / dt);
  for (let i = 0; i < steps; i++) {
    s.cut.tick(dt); t += dt;
    while (k < hits && t >= k * gapS) { s.cut.emit('struck', { by: 'card', point: { x: 0.3, y: 0, z: -0.6 } }); k++; }
    h.frame(dt);
    peak = Math.max(peak, h.api.stats().shake);
    if (i % 30 === 0) await new Promise((r) => setImmediate(r));
  }
  if (h.dispose) h.dispose();
  switches.setOption('shake', 'soft');
  return peak;
}

test('one card hit moves the field as before: its own jolt, under the cap', async () => {
  const one = await trace('soft', 1, 0);
  let shapePeak = 0;
  for (let a = 0; a < STRUCK.lifeS; a += 1 / 600) shapePeak = Math.max(shapePeak, Math.abs(shakeAt(a, STRUCK.lifeS)));
  assert.ok(one > 0, 'a hit moves the field');
  assert.ok(one <= struckAmp('card') * shapePeak * 1000 + 0.2, 'one hit ' + one);
});

test('hits close together never move the field past one card hit\'s size, on soft and on strong', async () => {
  for (const choice of ['soft', 'strong']) {
    const capMm = struckAmp('card', choice) * 1000;
    let worst = 0;
    for (const gap of [0, 1 / 60, 0.05, 0.12]) {
      const peak = await trace(choice, 4, gap);
      worst = Math.max(worst, peak);
      assert.ok(peak <= capMm + 0.05, choice + ' gap ' + gap + ': ' + peak + ' mm over ' + capMm);
    }
    assert.ok(worst > capMm * 0.6, choice + ': stacked hits still read as a hit (' + worst + ' mm)');
  }
});

test('with the shake option off nothing moves however many hits land', async () => {
  assert.equal(await trace('off', 4, 0.02), 0);
});
