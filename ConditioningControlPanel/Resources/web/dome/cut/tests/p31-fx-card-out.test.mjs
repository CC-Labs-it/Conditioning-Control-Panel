// node --test dome/cut/tests/p31-fx-card-out.test.mjs   pass 31 (FX, review): pass 15 promised that nothing of Play
// draws on once a run ends (the results card, "back to the doors"); endRun cleared the targets, shots, motes, rings and
// text, but a card's shatter (its pieces fly for up to SHATTER.lifeS, 0.9 s) and the deck's own sparks, rings and cracks
// went on. Left by "back to the doors" the play lane is not stepped while asleep, so those pieces finished their flight
// in the NEXT visit's picker. The run's end now clears them as well.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { stage, mountIt, frames } from './stage-harness.mjs';

test('a card shattering when the run ends is gone in the frame the phase leaves play', async () => {
  const s = stage('');
  s.cut.setPlan([{ type: 'card', at: 0.5, popAt: 2.5, az: 0, el: 4 }]);
  const h = await mountIt(s);
  await frames(s, h, 1.2);
  const t = h.api.targets();
  assert.equal(t.cards.length, 1, 'the card is up');
  h.api.fireAt(t.cards[0], 'right', { x: 0.17, y: -0.3, z: -0.28 });
  let cutSeen = false;
  s.cut.on('cut', () => { cutSeen = true; });
  for (let i = 0; i < 30 && !cutSeen; i++) await frames(s, h, 1 / 60);
  assert.ok(cutSeen, 'the shot cut the card');
  await frames(s, h, 2 / 60);
  const during = h.api.stats().deck;
  assert.ok(during.shattersLive > 0, 'its pieces fly');
  s.cut.setPhase('done');
  await frames(s, h, 1 / 60);
  const after = h.api.stats().deck;
  assert.equal(after.shattersLive, 0, 'no piece of the card flies on');
  assert.equal(after.fx.partsLive, 0, 'none of the deck\'s sparks either');
  h.dispose();
});
