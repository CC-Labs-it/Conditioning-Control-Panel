// Owner 2026-12-01 (iPhone): walking with the stick while dragging the camera froze both in the Expo. The phone
// cockpit's page-wide two-finger pinch took the pair as its own or handed it to Safari; it must stand down there.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const read = (p) => readFileSync(new URL('../' + p, import.meta.url), 'utf8');

test('the cockpit pinch stands down while the Expo is open', () => {
  const cockpit = read('ui/cockpit.js'), scene = read('ui/expo/scene.js');
  assert.match(scene, /root\.className = 'expo-root'/, 'the Expo root still carries the class the cockpit looks for');
  assert.match(cockpit, /const expoOpen = \(\) => !!doc\.querySelector\('\.expo-root'\)/);
  assert.match(cockpit, /if \(ev\.touches\.length < 2 \|\| expoOpen\(\)\) return;/, 'a second finger in the Expo starts no pinch and cancels nothing');
  assert.match(cockpit, /if \(expoOpen\(\)\) \{ ev\.preventDefault\(\); return; \}/, 'Safari never zooms the Expo');
});
