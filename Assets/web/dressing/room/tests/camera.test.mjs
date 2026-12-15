// The room's camera buttons and the presets they name (../room.js, ../../viewer/stage/camera.js).
// Run: node --test Assets/web/dressing/room/tests/camera.test.mjs
// camera.js imports three through the page's import map, so this reads the source instead of running it.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const room = readFileSync(new URL('../room.js', import.meta.url), 'utf8');
const cam = readFileSync(new URL('../../viewer/stage/camera.js', import.meta.url), 'utf8');

test('round 3 (Mort): a Feet button frames her shoes, from the floor to above the knee', () => {
  assert.match(room, /\['feet', ICON\.feet, 'Feet'\]/);
  assert.match(room, /^\s*feet: svg\(/m);
  const m = cam.match(/const feet = new THREE\.Vector3\(head\.x, ground \+ ([\d.]+) \* s, head\.z\);/);
  assert.ok(m, 'the feet target sits on the floor line');
  const p = cam.match(/feet: \{ target: feet, dist: fit\(([\d.]+) \* s, (\d+)\), fov: \2, lift: ([\d.]+) \}/);
  assert.ok(p, 'the feet preset is fitted like the others');
  const [centre, span, lift] = [Number(m[1]), Number(p[1]), Number(p[3])];
  assert.ok(centre - span / 2 < 0, 'the floor under her soles is in the frame');
  assert.ok(centre + span / 2 >= 0.55, 'an over-knee boot top is in the frame (knee at about 0.5 of her scale)');
  // the orbit's polar limits are 0.18 pi to 0.62 pi: the preset's lift must sit inside them
  const polar = Math.PI / 2 - lift;
  assert.ok(polar > Math.PI * 0.18 && polar < Math.PI * 0.62);
});

test('the whole view leaves room for the button bars, and the framing follows her shoes', () => {
  const t = cam.match(/ground \+ tall \* ([\d.]+), head\.z/), d = cam.match(/fit\(tall \* ([\d.]+), 26\)/);
  assert.ok(t && d, 'the whole view is fitted to her height in her shoes');
  const top = (Number(t[1]) + Number(d[1]) / 2 - 1) / Number(d[1]), under = (Number(d[1]) / 2 - Number(t[1])) / Number(d[1]);
  assert.ok(top >= 0.1, 'her head is under the camera buttons');
  assert.ok(under >= 0.05 && under <= top, 'her shoes are over the moves');
  const boot = readFileSync(new URL('../boot.js', import.meta.url), 'utf8');
  assert.match(boot, /cam\.setLift\(shownY - baseY\);/);
});

test('every camera button names a preset the camera has', () => {
  const list = room.match(/for \(const \[id, icon, title\] of (\[\[.*?\]\])\) \{/);
  assert.ok(list);
  for (const id of [...list[1].matchAll(/\['(\w+)'/g)].map((x) => x[1]))
    assert.match(cam, new RegExp(`\\b${id}: \\{ target:`), id + ' is a preset');
});

test('round 3 (Mort): a photo button on the camera row sends the frame on screen to the host as a PNG', () => {
  assert.match(room, /ICON\.photo\); ph\.title = 'Take a photo of her';/);
  assert.match(room, /sendPhoto\(png\);/);
  assert.match(room, /photoFrames\(png, \{ id \}\)/);
  assert.match(room, /m\.type === 'photo-saved'\) photoSaved\(m\)/);
  // the soft white fade never plays with Gentle visuals or reduced motion
  assert.match(room, /if \(!calm\(\)\) \{ const f = el\('div', 'flash'\);/);
  const boot = readFileSync(new URL('../boot.js', import.meta.url), 'utf8');
  assert.match(boot, /return c\.toDataURL\('image\/png'\);/);
});
