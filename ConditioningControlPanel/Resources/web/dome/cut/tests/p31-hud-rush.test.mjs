// node --test dome/cut/tests/p31-hud-rush.test.mjs   pass 31 (lane HUD): the Rush's rings are a pool of RINGS.count; a beat
// takes a free ring, and with every ring in flight it takes the nearest one again (found without a closure since pass
// 31, as the beat lands inside a frame). No ring is born at low motion, with the mode closed or the choice off.
import { test } from 'node:test';
import assert from 'node:assert/strict';
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { createRush, RINGS } = await import('../hud/rush.js');

const open = (r, level = 1, low = 0) => r.frame(1 / 30, { level, kick: 0, low });

test('a beat takes a free ring; with all in flight it takes the nearest again, and the pool never grows', () => {
  const field = new THREE.Group();
  const r = createRush({ THREE, field });
  r.setChoice('strong');
  open(r);
  for (let i = 0; i < RINGS.count; i++) { assert.equal(r.beat(false), true); open(r); }
  assert.equal(r.stats().rings, RINGS.count, 'every ring in flight');
  assert.equal(r.beat(true), true, 'a beat with none free still lands');
  assert.equal(r.stats().rings, RINGS.count, 'the pool never grows');
  assert.equal(r.stats().born, RINGS.count + 1);
  r.dispose();
});

test('no ring with the mode closed, at low motion, or with rush=off', () => {
  const field = new THREE.Group();
  const r = createRush({ THREE, field });
  r.setChoice('strong');
  open(r, 0);
  assert.equal(r.beat(true), false, 'closed');
  open(r, 1, 1);
  assert.equal(r.beat(true), false, 'low motion');
  r.setChoice('off');
  open(r, 1, 0);
  assert.equal(r.beat(true), false, 'off');
  assert.equal(r.stats().born, 0);
  r.dispose();
});
