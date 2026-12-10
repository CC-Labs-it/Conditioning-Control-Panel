// Lane BOLT: the lightning's one instanced draw (show/boltDraw.js), against the real three.js, no GPU.
import test from 'node:test';
import assert from 'node:assert/strict';
import { computeLayout, bandsOf } from '../../shell/layout.js';
import { ROOM } from '../../core/state.js';
import { createCut } from '../core/contract.js';
import { seamGraph, createSeamFlow, SEAMS } from '../show/seams.js';
import { createSeamDraw, SEAM_ORDER } from '../show/boltDraw.js';

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const INP = { bandOff: () => 0, amount: 1, motion: 1, beatS: 0.47 };

function setup() {
  const cut = createCut();
  cut.energy.section = 0.9;
  cut.tone = { index: 2, a: { r: 0, g: 1, b: 0.8 }, b: { r: 0.1, g: 0.3, b: 1 }, k: 1, since: 0 };
  const flow = createSeamFlow({ seed: 4, cut, centreY: ROOM.centreY });
  flow.setGraph(seamGraph(computeLayout('56', ROOM), bandsOf('56')));
  const parent = new THREE.Group();
  const draw = createSeamDraw({ THREE, parent, centreY: ROOM.centreY, max: SEAMS.max });
  return { cut, flow, parent, draw };
}

test('one mesh, one draw, hidden while the seams are dark', () => {
  const { flow, parent, draw } = setup();
  assert.equal(parent.children.length, 1);
  assert.equal(draw.mesh.renderOrder, SEAM_ORDER);
  assert.equal(draw.mesh.material.depthWrite, false);
  flow.step(1 / 72, INP);
  draw.write(flow);
  assert.equal(draw.mesh.visible, false, 'nothing struck yet');
  flow.kick(1, 0, 1, 0);
  flow.step(1 / 72, INP);
  draw.write(flow);
  assert.equal(draw.mesh.visible, true);
  assert.ok(draw.mesh.geometry.instanceCount > 0 && draw.mesh.geometry.instanceCount <= SEAMS.max);
  for (let k = 0; k < 120; k++) { flow.step(1 / 60, INP); draw.write(flow); }
  assert.equal(draw.mesh.visible, false, 'dark again after the afterglow');
  assert.equal(draw.stats().draws, 0);
});

test('the flow\'s own arrays are the instance attributes, and only a strike sends its range', () => {
  const { flow, draw } = setup();
  flow.step(1 / 72, INP);
  flow.pulse(1, 0, 1, 0);
  draw.write(flow);
  const g = draw.mesh.geometry;
  assert.equal(g.getAttribute('iHead').array, flow.arrays.head);
  assert.equal(g.getAttribute('iTail').array, flow.arrays.tail);
  assert.equal(g.getAttribute('iLook').array, flow.arrays.look);
  const v0 = g.getAttribute('iHead').version, up0 = draw.stats().uploads;
  for (let k = 0; k < 10; k++) { flow.step(1 / 72, INP); draw.write(flow); }
  assert.equal(g.getAttribute('iHead').version, v0, 'frames without a strike send nothing');
  assert.equal(draw.stats().uploads, up0);
  flow.kick(1, 0, 1, 0);
  draw.write(flow);
  assert.ok(g.getAttribute('iHead').version > v0);
  const r = g.getAttribute('iHead').updateRanges;
  assert.ok(Array.isArray(r) && r.length === 1 && r[0].count > 0 && r[0].count < SEAMS.max * 4, 'only the written range');
});

test('the colours and the clock reach the shader from the tone and the field', () => {
  const { flow, draw } = setup();
  flow.step(0.5, INP);
  draw.write(flow);
  const U = draw.uniforms;
  assert.ok(Math.abs(U.uA.value.g - 1) < 1e-6 && Math.abs(U.uA.value.r) < 1e-6 && Math.abs(U.uB.value.b - 1) < 1e-6);
  assert.equal(U.uTime.value, flow.now);
  flow.step(0.01, { ...INP, motion: 0.5 });
  draw.write(flow);
  assert.equal(U.uLow.value, 1, 'the low motion reaches the shader');
});
