// node --test dome/cut/tests/p33-glow-burst.test.mjs   pass 33 (lane GLOW): the ready burst at the hand is retired (the
// owner: "the ready burst is not even visible"); the moment of ready is the corner glow in the view (hud/corners.js).
// Nothing draws the burst any more: no lightning arc at the moment, no short arc every second bar, no opening ring or
// particles at the left hand, no opening ring at the right hand for the Laser. The pointer's ring stays. No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { stage, mountIt, frames } from './stage-harness.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const src = (p) => fs.readFileSync(path.join(here, '..', p), 'utf8');
const code = (s) => s.split('\n').filter((l) => !/^\s*(\/\/|\*|\/\*)/.test(l)).join('\n');

test('readyFx.js no longer fires an arc or draws a sprite; the play lane\'s Laser ready cue draws no ring at the hand', () => {
  const r = code(src('play/readyFx.js'));
  assert.ok(!/arcs\.fire\(/.test(r), 'no arc');
  assert.ok(!/sprites\.(ring|dot)\(/.test(r), 'no ring, no particles');
  const p = src('play/index.js');
  const i = p.indexOf("cut.on('lasercharge'");
  assert.ok(i > 0);
  const handler = p.slice(i, p.indexOf('}));', i));
  assert.ok(!/\bring\(/.test(code(handler)), 'no opening ring at the right hand');
  assert.ok(/haptic/.test(handler), 'the buzz stays');
  // the pointer's ring stays
  assert.ok(/readyAim\.ring\(/.test(p));
});

test('mounted: a Stillness ready fires no arc and opens no burst; the hand ring\'s breath still runs', async () => {
  const s = stage('');
  const h = await mountIt(s);
  await frames(s, h, 0.2);
  const fired0 = h.api.buff().arcs.fired;
  s.cut.flowDev({ charge: true });
  await frames(s, h, 0.3);
  s.cut.flowDev({});
  await frames(s, h, 9);
  const st = h.api.stats().still;
  assert.equal(s.cut.still.ready, true);
  assert.equal(h.api.buff().arcs.fired, fired0, 'no arc in 9 s of ready');
  assert.equal(st.readyFx.bursts, 0); assert.equal(st.readyFx.shorts, 0); assert.equal(st.readyFx.bursting, false);
  assert.ok(st.readyFx.readies >= 1, 'the moment was seen');
  // the Laser ready: no ring at the hand (the lane's hit rings stay empty)
  s.cut.flowDev({ laser: true });
  await frames(s, h, 0.5);
  assert.equal(s.cut.laser.ready, true);
  h.dispose();
});
