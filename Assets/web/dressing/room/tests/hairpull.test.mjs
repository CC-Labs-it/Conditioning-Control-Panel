// The hair's depth pull over worn cloth (../../viewer/addons/hairpull.js, lane HAIRCLIP). Run: node --test Assets/web/dressing/room/tests/
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { hairPullFor, HAIR_PULL_CM } from '../../viewer/addons/hairpull.js';

test('nothing from the list worn means no pull: the default look and every unlisted look keep their hair as built', () => {
  assert.equal(hairPullFor([]), 0);
  assert.equal(hairPullFor(null), 0);
  assert.equal(hairPullFor(['underwear_bra', 'underwear_briefs', 'outfit_pinup_dress', 'outfit_pinup_stockings', 'outfit_pinup_heels']), 0);
  assert.equal(hairPullFor(['santa_hat', 'antlers', 'bunny_ears']), 0, 'head pieces never pull');
});

test('the largest value among the pieces shown wins, in metres', () => {
  assert.equal(hairPullFor(['harness_ruffle']), HAIR_PULL_CM.harness_ruffle / 100);
  assert.equal(hairPullFor(['harness_collar', 'santa_dress', 'boots_thigh']), HAIR_PULL_CM.santa_dress / 100);
  assert.equal(hairPullFor(['santa_dress', 'harness_collar']), hairPullFor(['harness_collar', 'santa_dress']), 'order does not matter');
  assert.equal(hairPullFor(['x', 'y'], { x: 1, y: 3 }), 0.03);
});

test('every value is a small positive number of centimetres (a large pull would draw hair over her neck and hands)', () => {
  for (const [id, cm] of Object.entries(HAIR_PULL_CM)) assert.ok(cm > 0 && cm <= 6, id);
});

test('the shader pull is off at 0, fades out under her chin, and keeps the shadow and picture position', () => {
  const look = readFileSync(new URL('../../viewer/stage/look.js', import.meta.url), 'utf8');
  assert.match(look, /hairPull: \{ value: 0 \}/);
  assert.match(look, /if \( hairPull > 0\.0 \)/);
  assert.match(look, /smoothstep\( hairPullY0, hairPullY1, hBy \)/);
  assert.match(look, /gl_Position\.z = hC\.z \/ hC\.w \* gl_Position\.w;/, 'only depth changes');
  const addons = readFileSync(new URL('../../viewer/addons/addons.js', import.meta.url), 'utf8');
  assert.match(addons, /import \{ hairPullFor \} from '\.\/hairpull\.js'/);
  const bake = readFileSync(new URL('../../bake/bake.js', import.meta.url), 'utf8');
  assert.match(bake, /import\('\.\.\/viewer\/addons\/addons\.js'\)/, 'the tube bake shares addons.js and look.js (no copy to keep in step)');
});
