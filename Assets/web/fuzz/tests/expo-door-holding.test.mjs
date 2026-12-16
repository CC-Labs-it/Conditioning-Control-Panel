// Owner 2026-12-01 (iPhone): opening a door showed the room all white for a moment. A room streamed in ahead is held
// undrawn while its shaders settle (zones.js settleMounted), and the doorway showed the pale scene backdrop through it.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const read = (p) => readFileSync(new URL('../' + p, import.meta.url), 'utf8');

test('a door never opens onto a room that is still held undrawn', () => {
  const zones = read('ui/expo/zones.js'), doors = read('ui/expo/doors.js');
  assert.match(zones, /zone\.holding=hold\.length>0;/, 'a held room says so');
  assert.match(zones, /const show=\(\)=>\{zone\.holding=false;/, 'and stops saying so the moment it shows (or the hold limit runs out)');
  assert.match(doors, /ready=d\.rooms\.every\(id=>rooms\.has\(id\)&&!rooms\.get\(id\)\.holding\)/, 'the door waits for it');
});
