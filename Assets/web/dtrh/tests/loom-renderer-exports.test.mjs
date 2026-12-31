import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as loom from '../shared/loomField.js';
import * as vendored from '../../arcademy/engine/loom/loomField.js';

test('every Loom path is a door to the one shared implementation', () => {
  for (const key of ['LOOM_GOLDEN_K', 'loomSpanRad', 'loomLayerRotationRad', 'loomHueRows',
    'loomStyleT', 'loomStyleR', 'loomHelix', 'loomBandAt', 'loomPulseZoom', 'loomWobble', 'loomHueRad',
    'createFieldRenderer', 'normalizeParams2']) {
    assert.ok(key in loom, key);
    assert.equal(vendored[key], loom[key], key);
  }
  const source = readFileSync(new URL('../../shared/loomField.js', import.meta.url), 'utf8');
  assert.match(source, /\/\/ ---- band maths for other renderers/);
  for (const door of ['../shared/loomField.js', '../shared/loomSpiral.js', '../../arcademy/engine/loom/loomField.js', '../../arcademy/engine/loom/loomSpiral.js']) {
    assert.match(readFileSync(new URL(door, import.meta.url), 'utf8'), /^export \* from '[./]+shared\/loom(Field|Spiral)\.js';$/m, door);
  }
});

test('renderer helpers preserve radial mappings and neutral sidecar behavior', () => {
  const q = loom.normalizeParams2({ schema: 1, arms: 6, style: 'arch', speed: 2, colors: ['#ff0000'], bg: '#102030' });
  assert.deepEqual([q.layer.arms, q.layer.style, q.speed, q.bg.color], [6, 'arch', 2, '#102030']);
  assert.equal(loom.loomPulseZoom(q, .25), 1);
  assert.equal(loom.loomWobble(q, .5, .25), 0);
  assert.equal(loom.loomHueRad(q, .25), 0);
  for (const style of loom.LOOM_STYLES) {
    for (const radius of [0, .1, .5, .9, 1]) {
      assert.ok(Math.abs(loom.loomStyleR(loom.loomStyleT(radius, style), style) - radius) < 1e-6, style);
    }
  }
});
