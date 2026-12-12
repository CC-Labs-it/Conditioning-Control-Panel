import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const dir = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(dir, '..', rel), 'utf8');

test('T&C scheduleFrame uses direct rAF on full-fidelity desktop and keeps setTimeout pacing only for lighter/shmPaced', () => {
  const app = read('ui/app.js');
  assert.match(
    app,
    /if \(HEAT\.loopFps > 0 \|\| shell\?\.toyOpen \|\| doc\.body\?\.dataset\?\.expo \|\| \(!lighterOn && !shmPaced\)\)/,
    'full-fidelity desktop bypasses 50 ms paceTimer'
  );
  assert.match(app, /const gap = lighterOn \? 100 : 50;/, 'lighter and shmPaced keep paced timeout');
});

test('T&C spiral rotates every frame when neither lighter nor shmPaced is active', () => {
  const spiral = read('fx/spiral.js');
  assert.match(spiral, /import \{ isLighter, isShmPaced \} from '\.\.\/ui\/perf\.js';/);
  assert.match(spiral, /if \(isLighter\(\) \|\| isShmPaced\(\)\) \{[\s\S]*?turnGap = 1 \/ \(isLighter\(\) \? 10 : 15\)/);
  assert.match(spiral, /\} else \{\s*turnSpent = 0;\s*turn\(turnDt\);/);
});

test('fuzz expo media-panes ATLAS_FRAG uses clean GLSL3 fragColor output', () => {
  const src = read('ui/expo/media-panes.js');
  const m = src.match(/const ATLAS_FRAG = `([\s\S]*?)`;/);
  assert.ok(m, 'ATLAS_FRAG shader present');
  const frag = m[1];
  assert.match(frag, /\bout vec4 fragColor;/);
  assert.match(frag, /\bfragColor = linearToOutputTexel\(/);
  assert.doesNotMatch(frag, /pc_fragColor/);
  assert.doesNotMatch(frag, /#define gl_FragColor/);
  assert.doesNotMatch(frag, /#include <colorspace_fragment>/);
});
