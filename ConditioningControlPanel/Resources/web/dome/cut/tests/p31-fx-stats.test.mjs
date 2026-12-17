// node --test dome/cut/tests/p31-fx-stats.test.mjs   pass 31 (FX, review): the play lane's stats().still carried the
// key `ready` twice (the ready burst's own counts, then the ready glow's strength), so the burst's counts never reached a
// probe. The burst's counts are `readyFx` now; `ready` stays the glow's strength, as the probes read it.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { stage, mountIt, frames } from './stage-harness.mjs';

test('stats().still shows the ready burst\'s counts and the ready glow side by side', async () => {
  const s = stage('');
  const h = await mountIt(s);
  await frames(s, h, 0.1);
  const st = h.api.stats().still;
  assert.equal(typeof st.ready, 'number', 'the ready glow\'s strength');
  assert.ok(st.readyFx && typeof st.readyFx.bursts === 'number' && typeof st.readyFx.bursting === 'boolean', 'the ready burst\'s counts');
  h.dispose();
});
