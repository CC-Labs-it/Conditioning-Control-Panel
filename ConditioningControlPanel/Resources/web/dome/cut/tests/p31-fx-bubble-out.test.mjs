// node --test dome/cut/tests/p31-fx-bubble-out.test.mjs   pass 31 (FX16, review): like the card pieces (FX15), a shot
// bubble's droplets (up to 0.8 s), its ghost flare and its rings went on after the run ended; asleep after "back to the
// doors" the lane is not stepped, so they finished in the next visit. The run's end now clears them. How a pop looks
// while the level runs is unchanged.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { stage, mountIt, frames, THREE } from './stage-harness.mjs';
import { linkOf } from '../play/solidLink.js';

test('a bubble burst when the run ends leaves no droplet, ghost or ring behind', async () => {
  const s = stage('');
  s.cut.setPlan([{ type: 'bubble', kind: 'subliminal', at: 0.4, popAt: 2.5, az: 0, el: 6 }]);
  const h = await mountIt(s);
  await frames(s, h, 1.0);
  const b = h.api.targets().bubbles[0];
  assert.ok(b, 'the bubble is up');
  h.api.fireAt(b, 'right', { x: 0.17, y: -0.3, z: -0.28 });
  let popped = false;
  s.cut.on('pop', () => { popped = true; });
  for (let i = 0; i < 30 && !popped; i++) await frames(s, h, 1 / 60);
  assert.ok(popped, 'the shot popped the bubble');
  await frames(s, h, 2 / 60);
  const look = linkOf(THREE).bubbles;
  assert.ok(look.stats().dropsLive > 0, 'its droplets fly');
  s.cut.setPhase('done');
  await frames(s, h, 1 / 60);
  const st = look.stats();
  assert.equal(st.dropsLive, 0, 'no droplet flies on');
  assert.equal(st.ghostsLive, 0, 'no ghost flare either');
  assert.equal(st.ringsLive, 0, 'nor a ring');
  h.dispose();
});
