// node --test dome/cut/tests/p31-fx-frame-alloc.test.mjs   pass 31 (FX, review): THE PERFORMANCE LAW says no
// allocation in a frame. The play lane looked its controllers up with ctls.find((q) => ...) in six places that run every
// frame (the aims, the laser's pose and ring, the Rush name's hand, the Stillness hand, the ghost's hand), each one a
// new closure a frame. They now share validCtl(hand), a plain loop; only the probe's handPose() keeps its find.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { stage, mountIt, frames, THREE } from './stage-harness.mjs';

const src = readFileSync(fileURLToPath(new URL('../play/index.js', import.meta.url)), 'utf8');

test('no controller lookup by closure in the frame path', () => {
  const finds = src.split('ctls.find((').length - 1;
  assert.equal(finds, 1, 'only the probe\'s handPose() may look a controller up with a closure');
  assert.match(src, /handPose\(hand = 'right'\) \{ const h = ctls\.find\(\(/);
});

test('the aim test (run every frame for every hand) makes no closure', () => {
  const body = src.slice(src.indexOf('function aimAt('), src.indexOf('function takeAim('));
  assert.ok(body.length > 200, 'aimAt found');
  assert.doesNotMatch(body, /=>/, 'no arrow function inside aimAt');
});

test('the aims still follow each valid hand, and an invalid hand shows none', async () => {
  const ctl = [new THREE.Group(), new THREE.Group()];
  const s = stage('', { presenting: true, controllers: ctl });
  for (const c of ctl) s.scene.add(c);
  const h = await mountIt(s);
  ctl[0].dispatchEvent({ type: 'connected', data: { handedness: 'left' } });
  ctl[1].dispatchEvent({ type: 'connected', data: { handedness: 'right' } });
  ctl[1].position.set(0.2, -0.3, -0.3); ctl[1].updateMatrixWorld(true);
  await frames(s, h, 0.1);
  const aims = s.cut.live.aim;
  assert.equal(aims[0].on, true); assert.equal(aims[1].on, true);
  assert.ok(Math.abs(aims[1].origin.x - 0.2) < 1e-6, 'the right aim starts at the right hand');
  s.scene.remove(ctl[0]);   // a controller with no parent is not valid
  await frames(s, h, 0.05);
  assert.equal(s.cut.live.aim[0].on, false);
  assert.equal(s.cut.live.aim[1].on, true);
  h.dispose();
});
