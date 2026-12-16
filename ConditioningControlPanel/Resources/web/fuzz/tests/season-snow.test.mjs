/* Settled snow (lane S, Christmas update 2026-12-16, item 4, seasonal; ui/season-snow.js): loaded only in season, builds
 * slowly and unevenly to a cap, no frame loop, never over text, calm under gentle visuals. */
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { SNOW_MAX, SNOW_STEP_MS, SNOW_CSS, stepLevels, stillBuilding, snowKey, mountSeasonSnow } from '../ui/season-snow.js';

const src = readFileSync(new URL('../ui/season-snow.js', import.meta.url), 'utf8');

test('off season nothing loads: main.js only imports the snow file behind the season switch', () => {
  const main = readFileSync(new URL('../main.js', import.meta.url), 'utf8');
  assert.doesNotMatch(main, /^import[^\n]*season-snow/m, 'no static import');
  assert.match(main, /if \(snowSeason\(\)\) import\('\.\/ui\/season-snow\.js'\)/);
  assert.match(main, /import \{ isChristmas as snowSeason \} from '\.\/sim\/season\.js';/);
});

test('a build step grows some caps by one, never past full, and stops when all are full', () => {
  const levels = new Map([['a', 0], ['b', 3], ['c', SNOW_MAX]]);
  let r = 0;
  const seq = [0.1, 0.9];   // a grows, b waits
  const changed = stepLevels(levels, () => seq[r++]);
  assert.deepEqual(changed, ['a']);
  assert.deepEqual([...levels.values()], [1, 3, SNOW_MAX]);
  for (let i = 0; i < 10; i++) stepLevels(levels, () => 0);
  assert.deepEqual([...levels.values()], [SNOW_MAX, SNOW_MAX, SNOW_MAX]);
  assert.equal(stillBuilding(levels), false);
  assert.ok(SNOW_STEP_MS >= 10000, 'slow');
});

test('a tile copy keeps the key of the tile it copies', () => {
  assert.equal(snowKey({ dataset: { id: 'quiz' } }), 'quiz');
  assert.equal(snowKey({ dataset: { next: 'x1' } }), 'x1');
  assert.equal(snowKey({ id: 'locked-tile', dataset: {} }), 'locked-tile');
  assert.equal(snowKey({ dataset: {} }), '');
});

test('no frame loop, no rng of the sim, no sound, no falling flakes', () => {
  assert.doesNotMatch(src, /requestAnimationFrame|setInterval/);
  assert.doesNotMatch(src, /ctx\.rng|audio|\.play\(/);
  assert.doesNotMatch(SNOW_CSS, /infinite|@keyframes/);
});

test('the caps are thin, take no presses, and only fade under gentle visuals or reduced motion', () => {
  const h = [...SNOW_CSS.matchAll(/height: (\d+)px/g)].map((m) => Number(m[1]));
  assert.ok(h.length && h.every((x) => x <= 7), 'a few pixels, never down over a price or a name');
  assert.match(SNOW_CSS, /\.tc-snow \{[^}]*pointer-events: none/);
  assert.match(SNOW_CSS, /body\.gentle \.tc-snow, body\.gentle \.tc-snow\.knocked \{ transform: none; transition: opacity \.6s/);
  assert.match(SNOW_CSS, /prefers-reduced-motion: reduce\) \{ \.tc-snow, \.tc-snow\.knocked \{ transform: none; transition: opacity \.6s/);
  assert.match(src, /function puff\(cap\) \{\s*if \(calm\(\)\) return;/);
});

test('without a document it does nothing', () => {
  assert.equal(mountSeasonSnow({ doc: null }), null);
});
