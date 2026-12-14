// Pass 31 (lane HOUSE): the pictures' per-frame work (play/pictures.js frame(), and the helpers it calls each frame)
// makes no closure: the layer counts and the first free or staged layer are plain loops. A source check (node cannot
// count allocations); the behaviour is pinned by pictures-gif.test.mjs and the other picture tests.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const src = readFileSync(new URL('../play/pictures.js', import.meta.url), 'utf8');
const body = (name, next) => { const a = src.indexOf(name); const b = src.indexOf(next, a + name.length); assert.ok(a > 0 && b > a, name); return src.slice(a, b); };

test('frame() and the helpers it calls every frame build no arrow function', () => {
  const frame = body('  function frame() {', '  /** The scratch canvas into layer s');
  assert.ok(!/=>/.test(frame), 'frame() has an arrow function');
  assert.ok(!/\.(find|filter|reduce|map|some)\(/.test(frame), 'frame() calls an array method with a callback');
  const count = src.match(/const count = \(s\) => \{[^\n]*\n/);
  assert.ok(count && !/=>[^{]*=>/.test(count[0]) && !/reduce|filter/.test(count[0]), 'count is a plain loop');
  const first = src.match(/const firstIn = \(s\) => \{[^\n]*\n/);
  assert.ok(first && !/\.find\(/.test(first[0]), 'firstIn is a plain loop');
  const frameAhead = src.match(/const frameAhead = \(\) => \{[^\n]*\n/);
  assert.ok(frameAhead && !/=>[^{]*=>/.test(frameAhead[0]), 'frameAhead is a plain loop');
  const stage = body('  function stageFrame() {', '  /** Pass 30 (FRAMES): a ready frame layer');
  assert.ok(!/\.(find|filter|reduce|map|some)\(/.test(stage), 'stageFrame() calls an array method with a callback');
});
