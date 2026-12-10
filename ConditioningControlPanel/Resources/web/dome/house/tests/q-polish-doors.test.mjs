// Polish round 2026-12-10, lane DOME (the owner's "screen tearing here n there ... mostly on movement"): looking at a
// door filled its look line by redrawing the whole doors screen (a 2100 x 1347 canvas, uploaded with mipmaps) every
// frame for 0.9 s; the emulator counted 35 such uploads in 10 s of pointer sweeps. The fill is now a small quad, so the
// screen redraws only when the hover starts and ends.
import test from 'node:test';
import assert from 'node:assert/strict';
import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { mountDoors, PLACE } from '../doors.js';
import { standInYLine } from '../yline.js';
import { presetList } from '../../presets/table.js';
import { THREE, stubCanvas, uvOf, fakeXr } from './fakes.mjs';

function setup() {
  const list = presetList();
  const presets = { list: () => list, get preset() { return { ...list[0] }; }, pick() { return list[0]; } };
  const d = mountDoors({ THREE, kit, xr: fakeXr(), field: new THREE.Group(), canvasFn: stubCanvas, yLine: standInYLine(kit, () => {}), presets, on: {} });
  d.show('doors');
  for (let i = 0; i < 30; i++) { d.frame(0.05); for (const p of d.panels()) p.update(i * 50); }
  return d;
}

test('looking at a door fills its line on a quad, and the doors screen redraws only as the hover starts and ends', () => {
  const d = setup();
  const [panel, door] = d.widget('watch');
  const drawsBefore = panel.draws;
  const uv = uvOf(panel, door);
  panel.onRay({ phase: 'hover', uv, pointerId: 1 });
  let ms = 2000;
  const steps = Math.ceil(PLACE.ringS / 0.0139) + 10;   // a little more than the fill takes at 72 frames a second
  for (let i = 0; i < steps; i++) { d.frame(1 / 72); panel.update(ms += 14); }
  const looks = d.looks();
  assert.equal(looks[0].t, 1, 'the Watch door line is full');
  assert.ok(looks[0].shown, 'its fill quad shows');
  assert.ok(panel.draws - drawsBefore <= 1, `the screen redrew ${panel.draws - drawsBefore} times while the line filled (one for the hover glow)`);
  // the quad spans the painted track when full: 76 % of the door's width, in the panel's metres
  const bar = panel.mesh.children.find((c) => c.name === 'house-door-look' && c.visible);
  assert.ok(bar, 'the visible fill quad hangs on the doors panel');
  const kx = panel.widthM / panel.width;
  assert.ok(Math.abs(bar.scale.x - door.w * 0.76 * kx) < 1e-6, 'full width at t = 1');
  // the hover ends: the line empties and its quad hides, with one more redraw for the glow
  panel.onRay({ phase: 'leave', uv, pointerId: 1 });
  d.frame(1 / 72); panel.update(ms += 14);
  assert.equal(d.looks()[0].t, 0);
  assert.equal(d.looks()[0].shown, false);
  assert.ok(panel.draws - drawsBefore <= 2);
  d.dispose();
  assert.equal(panel.mesh.children.filter((c) => c.name === 'house-door-look').length, 0, 'the quads leave with the doors');
});

test('a hidden screen never shows a fill quad', () => {
  const d = setup();
  const [panel, door] = d.widget('watch');
  panel.onRay({ phase: 'hover', uv: uvOf(panel, door), pointerId: 1 });
  d.show('watch');
  for (let i = 0; i < 40; i++) d.frame(1 / 72);
  assert.equal(d.looks()[0].shown, false, 'the doors panel faded out, its quad with it');
});
