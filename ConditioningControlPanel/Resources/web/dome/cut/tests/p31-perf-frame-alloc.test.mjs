// Pass 31, lane PERF: no allocation in a frame (THE PERFORMANCE LAW) in the lane's own per-frame paths. The haze's
// frame made a writer closure and an options object every frame, the show's frame two options objects and a beat
// lookup object nobody read. A scan of the frame bodies, since node cannot count a frame's garbage.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
/** The body of `function name(` up to its closing brace at the same depth. */
function bodyOf(text, name) {
  const at = text.indexOf(`function ${name}(`);
  assert.ok(at >= 0, name + ' found');
  let i = text.indexOf('{', at), depth = 0;
  for (let j = i; j < text.length; j++) {
    if (text[j] === '{') depth++;
    else if (text[j] === '}' && --depth === 0) return text.slice(i, j + 1);
  }
  throw new Error('unclosed ' + name);
}
const noLiteralArgs = (body) => !/[(,]\s*\{\s*[A-Za-z_$][\w$]*\s*[:,}]/.test(body.replace(/\/\/.*$/gm, ''));
const noClosures = (body) => !/=>/.test(body.replace(/\/\/.*$/gm, ''));

test('the haze frame and its parts writer allocate nothing', () => {
  const s = src('../haze/index.js');
  const frame = bodyOf(s, 'frame'), parts = bodyOf(s, 'fillParts');
  assert.ok(noLiteralArgs(frame), 'no object literal handed on in the haze frame');
  assert.ok(noClosures(parts), 'no closure made in fillParts');
  assert.ok(noLiteralArgs(parts), 'no object literal in fillParts');
});

test('the show frame and its late hook allocate nothing', () => {
  const s = src('../show/index.js');
  const frame = bodyOf(s, 'frame'), late = bodyOf(s, 'late');
  assert.ok(noLiteralArgs(frame), 'no object literal handed on in the show frame');
  assert.ok(!/beatS\(\)/.test(frame.replace(/\/\/.*$/gm, '')), 'no beat lookup object made for a value nobody reads');
  assert.ok(noClosures(frame) && noClosures(late), 'no closure made in the show frame or the late hook');
  assert.ok(!/new THREE\./.test(late), 'the late hook keeps its vectors');
});
