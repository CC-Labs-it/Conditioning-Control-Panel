// node --test dome/cut/tests/hud-rush.test.mjs   the streak mode's look, the pure parts (lane HUD, round 3): the rim's
// flow stays under 3 Hz a pixel, the lines are born outside the middle and never in the wedge straight down, the speed
// follows the level and the choice, the buffers are what the draw budget says, the hues follow the palette
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { RIM, LINES, RINGS, RUSH_LOOKS, RUSH_CHOICES, RUSH_DEFAULT, rimFlowHz, lineBirth, flowSpeed, buildLineBuffers, buildRimBuffers,
  buildRingBuffers, rimHues, hexToHsl } from '../hud/rush.js';

test('the rim flows under 3 Hz on any pixel and never touches the middle of the view', () => {
  assert.ok(rimFlowHz() < 3, 'flow ' + rimFlowHz());
  assert.ok(RIM.theta[0] >= 20, 'the middle stays clear');
  assert.equal(RUSH_DEFAULT, 'soft');
  assert.deepEqual([...RUSH_CHOICES].sort(), ['off', 'soft', 'strong']);
});

test('lines are born off the axis and never in the wedge straight down', () => {
  const gap = LINES.bottomGapDeg * Math.PI / 180;
  for (let i = 0; i <= 100; i++) {
    const b = lineBirth(i / 100, (i * 37 % 101) / 100);
    assert.ok(b.r >= LINES.radius[0] - 1e-9 && b.r <= LINES.radius[1] + 1e-9);
    // angle from straight down (phi = -pi/2)
    let d = Math.abs(((b.phi + Math.PI / 2) % (2 * Math.PI) + 2 * Math.PI) % (2 * Math.PI));
    d = Math.min(d, 2 * Math.PI - d);
    assert.ok(d >= gap - 1e-9);
  }
  // at the far end the nearest line is outside the video's middle (more than 10 degrees off the axis)
  assert.ok(Math.atan(LINES.radius[0] / LINES.far) * 180 / Math.PI > 10);
});

test('the flow quickens with the level, surges on the kick, is gentler when soft and still when off', () => {
  const soft = RUSH_LOOKS.soft, strong = RUSH_LOOKS.strong;
  assert.equal(flowSpeed(0, strong), 0);
  assert.ok(flowSpeed(1, strong) > flowSpeed(0.4, strong));
  assert.ok(flowSpeed(0.6, strong, 1) > flowSpeed(0.6, strong, 0));
  assert.ok(flowSpeed(0.6, soft) < flowSpeed(0.6, strong));
  assert.equal(flowSpeed(1, RUSH_LOOKS.off), 0);
  assert.ok(soft.alpha < strong.alpha && soft.density < strong.density);
});

test('the buffers: one quad a line, a band for the rim, a strip a ring, all within the triangle budget', () => {
  const l = buildLineBuffers();
  assert.equal(l.N, LINES.streaks + LINES.motes);
  assert.equal(l.index.length, l.N * 6);
  assert.equal(l.corner.length, l.N * 8);
  // the show seeds are spread over 0..1 so the density switches lines on in steps, never all at once
  const shows = new Set(); for (let i = 0; i < l.N; i++) shows.add(Math.round(l.seed[i * 16 + 3] * 10));
  assert.ok(shows.size >= 8);
  const r = buildRimBuffers();
  assert.equal(r.triangles, RIM.segPhi * RIM.segTheta * 2);
  assert.ok(Math.max(...r.index) < r.vertices);
  const g = buildRingBuffers();
  assert.equal(g.triangles, RINGS.count * RINGS.seg * 2);
  assert.ok(Math.max(...g.index) < g.ring.length / 3);
  const tris = l.N * 2 + r.triangles + g.triangles;
  assert.ok(tris < 3000, 'triangles ' + tris);
  // the same seed builds the same field
  assert.deepEqual(buildLineBuffers().seed, l.seed);
});

test('the rim hues lean toward the palette and stay light and saturated', () => {
  const out = rimHues('#3ddc84', '#8d99a1');
  assert.equal(out.length, RIM.hueStops * 3);
  for (const v of out) assert.ok(v >= 0 && v <= 1);
  const [h0] = hexToHsl('#3ddc84');
  const r = out[0], gg = out[1], b = out[2];
  assert.ok(gg > r && gg > b, 'the first stop is the drone green');
  assert.ok(Math.abs(h0 - 0.41) < 0.05);
});
