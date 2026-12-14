// node --test dome/cut/tests/p31-fx-pierce-hold.test.mjs   pass 31 (FX, patch request R1 from RULES): a Pierce shot
// inside a hold must MARK every target on its line, each to pop by 'still' at the release. resolve() returned into
// launchPierce before the hold's own marking loop, so only the nearest target was marked, its flight landed as a plain
// shot in the middle of the hold (its mark left behind with nothing on it), and the far one was pierced through.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { stage, mountIt, frames } from './stage-harness.mjs';

test('a pierce in a hold marks every target on its line and pops them all at the release', async () => {
  const s = stage('');
  const marks = [];
  s.cut.on('mark', (e) => marks.push(String(e.id)));
  s.cut.flowDev({ charge: true, buff: 'pierce' });
  s.cut.setPlan([
    { type: 'bubble', kind: 'subliminal', at: 0.4, popAt: 0.82, az: -24, el: 6 },
    { type: 'bubble', kind: 'spiral', at: 0.6, popAt: 1.02, az: -8, el: 10 },
    { type: 'bubble', kind: 'glitch', at: 0.8, popAt: 1.22, az: 8, el: 4 },
    { type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: 24, el: 12 },
  ]);
  const h = await mountIt(s);
  await frames(s, h, 1.8);
  h.api.squeeze('right');
  await frames(s, h, 0.4);
  assert.ok(s.cut.still && s.cut.still.on, 'the hold is on');
  const B = h.api.targets().bubbles.slice().sort((a, b) => Math.hypot(a.x, a.y, a.z) - Math.hypot(b.x, b.y, b.z));
  const A = B[0], Z = B[B.length - 1];
  const dx = Z.x - A.x, dy = Z.y - A.y, dz = Z.z - A.z, L = Math.hypot(dx, dy, dz);
  h.api.fire('right', { x: A.x - dx / L * 0.6, y: A.y - dy / L * 0.6, z: A.z - dz / L * 0.6 }, { x: dx / L, y: dy / L, z: dz / L });
  await frames(s, h, 1 / 60);
  assert.ok(marks.includes(String(A.id)) && marks.includes(String(Z.id)), 'both ends of the line are marked: ' + marks.join(','));
  const popsBefore = s.events.pop.length;
  await frames(s, h, 1.2);
  assert.equal(s.events.pop.length, popsBefore, 'nothing pops while the hold runs');
  await frames(s, h, 5);
  const byId = new Map(s.events.pop.map((e) => [String(e.id), e.by]));
  assert.equal(byId.get(String(A.id)), 'still', 'the near target pops at the release');
  assert.equal(byId.get(String(Z.id)), 'still', 'the far target pops at the release');
  assert.equal(h.api.stats().still.hanging, 0, 'no mark is left behind');
  h.dispose();
});
