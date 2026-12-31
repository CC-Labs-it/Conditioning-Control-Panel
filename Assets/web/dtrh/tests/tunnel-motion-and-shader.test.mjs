import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const dir = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(dir, '..', rel), 'utf8');

test('wallPosters ATLAS_FRAG uses clean GLSL3 fragColor output without pc_fragColor macro collision', () => {
  const src = read('engine/wallPosters.js');
  const m = src.match(/const ATLAS_FRAG = `([\s\S]*?)`;/);
  assert.ok(m, 'ATLAS_FRAG shader present');
  const frag = m[1];
  assert.match(frag, /\bout vec4 fragColor;/);
  assert.match(frag, /\bfragColor = linearToOutputTexel\(/);
  assert.doesNotMatch(frag, /pc_fragColor/);
  assert.doesNotMatch(frag, /#define gl_FragColor/);
  assert.doesNotMatch(frag, /#include <colorspace_fragment>/);
});

test('tunnel and junction shaders scroll rings, spirals, and streaks toward the camera in +depth space', () => {
  const tunnel = read('engine/tunnel.js');
  assert.match(tunnel, /float ringCoord = len \* uRings \+ scroll \+ wave;/);
  assert.match(tunnel, /float lw = len \* uSpiralTurns \+ scroll \* uSpiralDir;/);
  assert.match(tunnel, /aFold \* uArms \+ len \* uSpiralTurns \+ scroll \* uSpiralDir/);
  assert.match(tunnel, /\(aMir \+ ripple\) \* uArms \+ len \* uSpiralTurns \+ scroll \* uSpiralDir/);
  assert.match(tunnel, /around \* uArms - len \* uSpiralTurns - scroll \* uSpiralDir/);
  assert.match(tunnel, /pulse\(len \* 60\.0 \+ uTime \* 9\.0, 2\.0\)/);
  assert.match(tunnel, /pulse\(len \* 6\.2831 \* 10\.0 \+ uTime \* 11\.0, 2\.0\)/);

  const junctions = read('engine/junctions.js');
  assert.match(junctions, /float ringCoord = len \+ scroll;/);
  assert.match(junctions, /float hCore = len \* 0\.8 \+ scroll \* 0\.8 \+ drift;/);
  assert.match(junctions, /around \* 3\.0 - len \* 0\.8 - scroll \* 0\.8 - drift \* 0\.6/);
});

test('scene.js deduplicates applyDpr resizes and guards render on context loss', () => {
  const scene = read('engine/scene.js');
  assert.match(scene, /if \(!force && Math\.abs\(dpr - lastAppliedDpr\) < 1e-3 && w === lastAppliedW && h === lastAppliedH\) return;/);
  assert.match(scene, /if \(renderer\.getContext\?\.\(\)\?\.isContextLost\?\.\(\)\) return;/);
});
