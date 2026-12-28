// A WebP can move like a GIF (ccp-bugs #2042): only its header tells, so a "still" that turns out to move plays
// through the GIF loader, and one the decoder refuses stays a still.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { movingWebp } from '../feed/media.js';

const file = (tag, flags) => {
  const b = new Uint8Array(40);
  const put = (p, s) => [...s].forEach((c, k) => { b[p + k] = c.charCodeAt(0); });
  put(0, 'RIFF'); put(8, 'WEBP'); put(12, tag); b[16] = 10; b[20] = flags;
  return b.buffer;
};

test('only the animation flag of the extended header makes a webp move', () => {
  assert.equal(movingWebp(file('VP8X', 0x02)), true);
  assert.equal(movingWebp(file('VP8X', 0x12)), true, 'with transparency too');
  assert.equal(movingWebp(file('VP8X', 0x10)), false, 'transparent but still');
  assert.equal(movingWebp(file('VP8 ', 0x02)), false, 'a plain webp has no flags there');
  assert.equal(movingWebp(file('VP8L', 0x02)), false);
  assert.equal(movingWebp(new Uint8Array([0xff, 0xd8, 0xff]).buffer), false, 'a short file');
  const jpg = new Uint8Array(40); jpg[0] = 0xff; jpg[1] = 0xd8; jpg[20] = 2;
  assert.equal(movingWebp(jpg.buffer), false);
});

test('the dome tiles and the doors both take the loader that looks at the header', () => {
  const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
  assert.match(src('../feed/dealer.js'), /media\.loadPicture\(item, want\)/);
  assert.match(src('../house/doorPics.js'), /media\.loadPicture\(it, DOORPICS\.stillMax, DOORPICS\.gifFps\)/);
});

test('a dropped load is passed on, a broken transfer is tried again, only a refusal is for good', () => {
  const src = readFileSync(new URL('../feed/media.js', import.meta.url), 'utf8');
  const body = src.slice(src.indexOf('async function loadPicture('), src.indexOf('/** A GIF decoded at 320 px'));
  assert.match(body, /code === 'stale'\)\) throw e;/);
  assert.match(body, /if \(overBudget\(e\)[^\n]*item\.held = true/);
  assert.match(body, /loadStill\(item, want, \{ asStill: true \}\)/);
  assert.match(src, /if \(kind === 'still'\) list = list\.concat\(byKind\.gif\.filter\(\(it\) => it\.moves\)\)/);
});
