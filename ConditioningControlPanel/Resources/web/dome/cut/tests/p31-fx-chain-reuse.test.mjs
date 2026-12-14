// node --test dome/cut/tests/p31-fx-chain-reuse.test.mjs   pass 31 (FX, review): in a Chain Rush the shot that lands
// frees its flight, then says 'cut' (or 'pop'); the chain hears it at once and launches its hop on the first free flight,
// which could be the very flight still landing. The hop then wrote its own direction (toward the next target, metres
// long), its hand and a zero flight time into the record the landing hit was still using for its jolt, its sparks and
// its sound's delay. A landing flight is now never handed to a new shot until its hit has played.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { stage, mountIt, frames } from './stage-harness.mjs';

test('a card shot in a Chain Rush jolts along its own shot, not along the chain\'s hop', async () => {
  const s = stage('', { presenting: true });
  // two cards side by side at the same depth: the shot goes mostly forward, the hop mostly sideways
  s.cut.setPlan([{ type: 'card', at: 0.5, popAt: 3.5, az: -8, el: 2 }, { type: 'card', at: 0.5, popAt: 3.5, az: 8, el: 2 }]);
  const h = await mountIt(s);
  await frames(s, h, 0.2);
  s.cut.flowDev({ buff: 'chain' });
  await frames(s, h, 1.0);
  assert.equal(s.cut.buff.on, true, 'the Chain Rush runs');
  const t = h.api.targets();
  assert.equal(t.cards.length, 2, 'both cards are up');
  const left = t.cards.reduce((m, c) => (c.x < m.x ? c : m));
  const cuts = [];
  s.cut.on('cut', (e) => cuts.push({ id: e.id, by: e.by, now: s.cut.time(), dir: { x: e.dir.x, y: e.dir.y, z: e.dir.z } }));
  h.api.fireAt(left, 'right', { x: 0, y: -0.3, z: -0.3 });
  // follow the field's jolt from the first cut until just before the hop lands
  let maxX = 0, maxZ = 0, cutAt = -1;
  for (let i = 0; i < 40; i++) {
    await frames(s, h, 1 / 60);
    if (cutAt < 0 && cuts.length) cutAt = s.cut.time();
    if (cutAt >= 0 && s.cut.time() - cutAt < 0.25 && cuts.length === 1) {
      maxX = Math.max(maxX, Math.abs(s.field.position.x)); maxZ = Math.max(maxZ, Math.abs(s.field.position.z));
    }
  }
  assert.ok(cuts.length >= 1 && cuts[0].by === 'shot', 'the shot cut the left card ' + JSON.stringify(cuts));
  assert.ok(cuts.length === 2 && cuts[1].by === 'chain', 'the chain hopped to the right card');
  assert.ok(Math.abs(cuts[0].dir.z) > Math.abs(cuts[0].dir.x) && Math.abs(Math.hypot(cuts[0].dir.x, cuts[0].dir.y, cuts[0].dir.z) - 1) < 1e-6, 'the shot\'s cut says the shot\'s own direction ' + JSON.stringify(cuts[0].dir));
  assert.ok(maxZ > 0, 'the field jolted');
  assert.ok(maxX < maxZ, 'the jolt runs along the shot (forward), not the hop (sideways): x ' + maxX + ' z ' + maxZ);
  h.dispose();
});
