// node --test dome/cut/tests/p31-levels-fit-feed.test.mjs   pass 31, lane LEVELS: the look hands the picture its fit
// only when the store's fit or the theater changes (sync/look.js createFitFeed). Before, every frame built a clean copy
// of the fit and its key (heart.setFit, screenFit.js cleanFit and fitKey): an allocation in every frame.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createFitFeed } from '../sync/look.js';
import { playFit, FIT_DEFAULT } from '../sync/screenFit.js';

test('a frame hands nothing on while the fit and the theater stay; a pick or a theater change hands it once', () => {
  const got = [];
  const feed = createFitFeed({ setFit: (f) => got.push(f) });
  const fit = { ...FIT_DEFAULT, size: 'big' };
  assert.equal(feed(fit, false), true);
  for (let i = 0; i < 500; i++) assert.equal(feed(fit, false), false);
  assert.equal(got.length, 1);
  assert.equal(got[0], playFit(fit), 'Play wears the tilt alone, the frozen step object');
  assert.equal(feed(fit, true), true);
  assert.equal(got[1], fit, 'a Session wears the whole fit');
  for (let i = 0; i < 100; i++) feed(fit, true);
  const picked = { ...fit, tilt: 'standard' };
  assert.equal(feed(picked, true), true);
  assert.equal(got.length, 3);
});
