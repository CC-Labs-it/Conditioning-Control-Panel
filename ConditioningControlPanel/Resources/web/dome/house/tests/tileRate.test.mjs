// Pass 23 (lane PERF): the room's live tile clips upload 15 a second in a running Play level, 30 everywhere else.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { levelTileStep, tileRateFull, TILE_RATE } from '../tileRate.js';

const run = { awake: 'cut', where: 'play', phase: 'play', mode: 'play', paused: false };

test('a running Play level asks for 15 uploads a second, everything else keeps 30', () => {
  assert.equal(levelTileStep(run), 1 / 15);
  assert.equal(levelTileStep({ ...run, paused: true }), 1 / 30);
  assert.equal(levelTileStep({ ...run, phase: 'end' }), 1 / 30);
  assert.equal(levelTileStep({ ...run, where: 'session', mode: 'watch' }), 1 / 30);
  assert.equal(levelTileStep({ ...run, awake: 'drift', where: 'drift' }), 1 / 30);
  assert.equal(levelTileStep({ awake: null, where: 'doors' }), 1 / 30);
  assert.equal(levelTileStep({}), TILE_RATE.restS);
});

test('?tilerate=full keeps 30 in a level', () => {
  assert.equal(tileRateFull('?tilerate=full'), true);
  assert.equal(tileRateFull('?frames=1'), false);
  assert.equal(levelTileStep({ ...run, full: true }), 1 / 30);
});

test('the dealer takes the step and the house frame passes it before the dealer frame', () => {
  const dealer = readFileSync(new URL('../../feed/dealer.js', import.meta.url), 'utf8');
  assert.match(dealer, /setLiveStep\(s\)/);
  assert.equal((dealer.match(/tick\(liveStepS\)/g) || []).length, 2);
  assert.doesNotMatch(dealer, /\.tick\(1 \/ 30\)/);
  const main = readFileSync(new URL('../main.js', import.meta.url), 'utf8');
  const a = main.indexOf('dealer.setLiveStep(levelTileStep('), b = main.indexOf('dealer.frame(dt * speed');
  assert.ok(a > 0 && b > a);
});
