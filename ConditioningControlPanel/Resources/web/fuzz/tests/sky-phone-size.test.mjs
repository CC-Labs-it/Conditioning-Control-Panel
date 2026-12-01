// tests/sky-phone-size.test.mjs - the Renewal Sky's stars on a phone (owner 2026-12-01: "on the Sky i think the icons
// have to be way bigger"): ui/map-zoom.js skyFloor and the sky's use of it.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { SKY_FLOOR, SKY_FLOOR_PHONE, SKY_HOME_PHONE, skyFloor } from '../ui/map-zoom.js';

// ui/prestige-sky.js drawStar: a big star's icon disc is 34 world px, an ending's 20, at world radius 56 and 32, and the
// art is 1.7 times the disc's radius. These answer the art's width on screen for a floor radius.
const bigArt = (floor) => 34 * (floor / 56) * 1.7;
const endArt = (floor) => 20 * (floor / 32) * 1.7;

test('a desktop keeps its star sizes at every zoom', () => {
  for (const zr of [0.8, 1, 2, 4.5]) {
    assert.equal(skyFloor('small', false, zr), SKY_FLOOR.small);
    assert.equal(skyFloor('big', false, zr), SKY_FLOOR.big);
    assert.equal(skyFloor('end', false, zr), SKY_FLOOR.end);
  }
});

test('on a phone at its opening zoom the icons are twice as big and at least 36 px across', () => {
  const big = skyFloor('big', true, SKY_HOME_PHONE), end = skyFloor('end', true, SKY_HOME_PHONE);
  assert.ok(bigArt(big) >= 2 * bigArt(SKY_FLOOR.big) - 0.5, `big art ${bigArt(big)}`);
  assert.ok(bigArt(big) >= 36);
  assert.ok(endArt(end) >= 36, `ending art ${endArt(end)}`);
  assert.ok(endArt(end) >= 2 * endArt(SKY_FLOOR.end));
  assert.ok(skyFloor('small', true, SKY_HOME_PHONE) >= 2 * SKY_FLOOR.small);
});

test('closer than the opening zoom the phone floor holds; out at the fit it shrinks, never under the desktop', () => {
  for (const k of ['small', 'big', 'end']) {
    assert.equal(skyFloor(k, true, 4), SKY_FLOOR_PHONE[k]);
    const fit = skyFloor(k, true, 1);
    assert.ok(fit < SKY_FLOOR_PHONE[k] && fit >= SKY_FLOOR[k], `${k} at the fit: ${fit}`);
    assert.ok(skyFloor(k, true, 1.5) > fit && skyFloor(k, true, 1.5) < SKY_FLOOR_PHONE[k]);
    assert.equal(skyFloor(k, true, 0.5), fit);
  }
});

test('the sky draws its stars through skyFloor and opens closer on a phone', () => {
  const src = readFileSync(new URL('../ui/prestige-sky.js', import.meta.url), 'utf8');
  assert.match(src, /skyFloor\(n\.big \? 'big' : n\.kind === 'end' \? 'end' : 'small', phone, cam\.z \/ fitZ\)/);
  assert.match(src, /const home = phone \? homeView\(\) : \{ x: 0, y: 0, z: fitZ \}/);
  assert.match(src, /phone = PHONE_SHELL/);
});
