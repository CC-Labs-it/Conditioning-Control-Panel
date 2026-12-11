import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

/* Lane DESCENT (2026-12-11): a Quest 2 starts at the softer sharpness; a Quest 3 never goes lower than the kit's. */

const here = path.dirname(fileURLToPath(import.meta.url));
const { isQuest2, sharpForDevice } = await import('../engine/deviceProfile.js');
const SCALES = Object.freeze({ full: 1.0, soft: 0.85, softer: 0.72 });   // engine/xr/session.js SHARP_SCALE
const Q2 = 'Mozilla/5.0 (X11; Linux x86_64; Quest 2) AppleWebKit/537.36 (KHTML, like Gecko) OculusBrowser/36.2.0.4.53 SamsungBrowser/4.0 Chrome/130.0.6723.170 VR Safari/537.36';
const Q3 = 'Mozilla/5.0 (X11; Linux x86_64; Quest 3) AppleWebKit/537.36 (KHTML, like Gecko) OculusBrowser/36.2.0.4.53 SamsungBrowser/4.0 Chrome/130.0.6723.170 VR Safari/537.36';
const Q3S = Q3.replace('Quest 3', 'Quest 3S');
const WOLVIC = 'Mozilla/5.0 (Android 10; Mobile VR; rv:121.0) Gecko/121.0 Firefox/121.0 Wolvic/1.6';

test('only a Quest 2 reads as a Quest 2', () => {
  assert.equal(isQuest2(Q2), true);
  for (const ua of [Q3, Q3S, WOLVIC, '', null, undefined]) assert.equal(isQuest2(ua), false, String(ua));
});

test('a Quest 2 gets the kit scales with softer first; every other device keeps the session\'s own table', () => {
  assert.deepEqual(sharpForDevice(Q2, SCALES), { scales: SCALES, fallback: 'softer' });
  for (const ua of [Q3, Q3S, WOLVIC, '']) assert.equal(sharpForDevice(ua, SCALES), null, ua);
  assert.equal(sharpForDevice(Q2, null), null, 'no scales: nothing changes');
  assert.equal(sharpForDevice(Q2, { full: 1 }), null, 'a table without softer: nothing changes');
});

test('the session reads the table, and the scales stay the kit\'s (the session file is the source)', () => {
  const session = fs.readFileSync(path.join(here, '..', 'engine/xr/session.js'), 'utf8');
  assert.match(session, /export const SHARP_SCALE = Object\.freeze\(\{ full: 1\.0, soft: 0\.85, softer: 0\.72 \}\)/);
  const scene = fs.readFileSync(path.join(here, '..', 'engine/scene.js'), 'utf8');
  assert.match(scene, /sharp: sharpForDevice\(typeof navigator !== 'undefined' \? navigator\.userAgent : '', xrMod\.SHARP_SCALE\)/);
});
