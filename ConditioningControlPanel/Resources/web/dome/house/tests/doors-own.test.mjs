// Lane DOORS (pass 15, the owner's "still some tearing on the first menu when i put it on"): the doors, watch and niche
// screens light their doors, cards, rows, back and Y lines on quads of their own (ownquads.js), so a ray sweep never
// redraws a 2100 x 1347 screen, and the first frame in the headset links no program for the controllers' ray lines
// (warm.js). Node proves the wiring with the real UI kit; whether the shifting is gone only the owner can see.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { mountDoors } from '../doors.js';
import { OWN } from '../ownquads.js';
import { warmRayLine } from '../warm.js';
import { rayMaterial, isDomeRay } from '../../core/rays.js';
import { yLine as helpYLine } from '../help/look.js';
import { presetList } from '../../presets/table.js';
import { THREE, stubCanvas, uvOf, fakeXr } from './fakes.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));

function setup() {
  const list = presetList();
  let cur = list[0];
  const presets = { list: () => list, get preset() { return { ...cur }; }, pick(x) { cur = list.find((p) => p.id === x) || cur; return cur; } };
  const ups = [];
  const yLine = (panel, x, y, w, h) => helpYLine({ kit, panel, x, y, w, h, onPress: () => {} });
  const d = mountDoors({ THREE, kit, xr: fakeXr(), field: new THREE.Group(), canvasFn: stubCanvas, yLine, presets, on: {}, upload: (t) => ups.push(t) });
  d.show('doors');
  const run = (n, dt = 1 / 72) => { for (let i = 0; i < n; i++) d.frame(dt); };
  return { d, ups, run, presets };
}
const ownOf = (p) => p.mesh.children.filter((c) => c.name === 'house-own');
const drawsOf = (d) => ['watch', 'drift', 'cell'].map((w) => d.widget(w, 0)[0].draws);

test('every picture is drawn ahead, a few a frame, the shown screen first, and each screen once', () => {
  const { d, ups, run } = setup();
  const perFrame = [];
  for (let i = 0; i < 80; i++) { const n0 = ups.length; d.frame(1 / 72); perFrame.push(ups.length - n0); }
  assert.ok(Math.max(...perFrame) <= OWN.perFrame, 'never more than ' + OWN.perFrame + ' upload a frame: ' + Math.max(...perFrame));
  const st = d.state().own;
  assert.equal(st.waiting, 0, 'every picture drawn in 80 frames');
  assert.equal(st.screenDraws, 3, 'each screen drawn once');
  assert.deepEqual(drawsOf(d), [1, 1, 1]);
  // the doors screen's own pictures came first
  const [doorsP] = d.widget('watch');
  assert.ok(ups.indexOf(doorsP.mesh.material.map) === 0, 'the shown screen goes first');
  run(10);
  assert.equal(ups.length, perFrame.reduce((a, v) => a + v, 0), 'nothing more once all are drawn');
});

test('a ray across the doors, the niche row, back and the Y lines lights their own quads and never redraws a screen', () => {
  const { d, ups, run } = setup();
  run(80);
  const draws0 = drawsOf(d), ups0 = ups.length;
  const [doorsP, watch] = d.widget('watch');
  const quads0 = ownOf(doorsP).length;
  for (const what of ['watch', 'play', 'niche', 'y']) {
    const [p, wd] = d.widget(what);
    p.onRay({ phase: 'hover', uv: uvOf(p, wd), pointerId: 1 });
    run(3);
    assert.equal(d.state().own.lit, 1, what + ' lights one quad');
  }
  doorsP.onRay({ phase: 'leave', pointerId: 1 });
  run(2);
  assert.equal(d.state().own.lit, 0, 'nothing lit once the ray leaves');
  d.show('watch'); run(40);
  for (const what of ['drift', 'session', 'back', 'y']) {
    const [p, wd] = d.widget(what);
    p.onRay({ phase: 'hover', uv: uvOf(p, wd), pointerId: 1 });
    run(3);
    assert.equal(d.state().own.lit, 1, what + ' lights one quad');
    p.onRay({ phase: 'leave', pointerId: 1 });
    run(1);
  }
  assert.deepEqual(drawsOf(d), draws0, 'no screen drawn again');
  assert.equal(ups.length, ups0, 'no upload at all while the ray swept: every lit picture was drawn ahead');
  assert.equal(ownOf(doorsP).length, quads0, 'no quad made on a hover');
  // a lit door hides its rest picture and stands raised by the lift
  d.show('doors'); run(40);
  doorsP.onRay({ phase: 'hover', uv: uvOf(doorsP, watch), pointerId: 1 });
  run(2);
  const kx = doorsP.widthM / doorsP.width;
  const cx = ((watch.x + watch.w / 2) / doorsP.width - 0.5) * doorsP.widthM;
  const pair = ownOf(doorsP).filter((q) => Math.abs(q.position.x - cx) < 1e-9 && q.userData.ownCanvas.height > watch.h);
  assert.equal(pair.length, 2, 'the Watch door at rest and lit');
  const lit = pair.find((q) => q.visible), rest = pair.find((q) => !q.visible);
  assert.ok(lit && rest, 'the door at rest is hidden while lit');
  assert.ok(Math.abs((lit.position.y - rest.position.y) - Math.round(12 * kit.CSS_PX / 2) * kx) < 1e-9, 'raised by the lift');
  assert.ok(d.looks()[0].t > 0, 'its look line fills');
});

test('a ray that gets to a door before its lit picture is drawn gets it next, still one picture a frame', () => {
  const { d, ups, run } = setup();
  run(2);   // the screen and a picture or so: the doors' lit pictures are not drawn yet
  const [p, wd] = d.widget('play');
  p.onRay({ phase: 'hover', uv: uvOf(p, wd), pointerId: 1 });
  const n0 = ups.length;
  run(1);
  assert.equal(ups.length - n0, 1, 'one upload in that frame');
  assert.equal(d.state().own.lit, 1, 'and it is the lit door');
  assert.equal(d.state().own.atOnce, 1);
});

test('a door picture that arrives goes to its own quad (no art drawn again), a niche pick draws the row and the list, a device change the Y lines and back', () => {
  const { d, ups, run, presets } = setup();
  run(80);
  const draws0 = drawsOf(d);
  const drawn0 = d.state().own.drawn;
  let n0 = ups.length;
  // lane GIFDOORS: the picture is the Watch door's own quad's texture, sent once; the door's art is not drawn again
  const src = { tex: new THREE.CanvasTexture({ width: 320, height: 240 }), aspect: 4 / 3 };
  assert.equal(d.setPicture(0, src), true);
  run(10);
  assert.equal(ups.length - n0, 1, 'the picture\'s texture alone');
  assert.equal(ups[ups.length - 1], src.tex);
  assert.equal(d.state().own.drawn, drawn0, 'no door art drawn again');
  assert.equal(d.pictures, 1);
  n0 = ups.length;
  assert.equal(d.setPicture(0, src), false, 'the same picture again changes nothing');
  run(5);
  assert.equal(ups.length - n0, 0, 'the same pictures again draw nothing');
  presets.pick('goon');
  d.refresh();
  run(30);
  assert.equal(ups.length - n0, 2 + 7 * 2, 'the niche row and the seven niches, at rest and lit');
  n0 = ups.length;
  for (const what of ['watch', 'drift', 'cell']) d.widget(what, 0)[0].invalidate();   // the help lane's refreshYLines
  run(20);
  assert.equal(ups.length - n0, 3 * 2 + 2, 'three Y lines and back, at rest and lit');
  assert.deepEqual(drawsOf(d), draws0, 'no screen drawn again');
});

test('dispose takes every own quad away', () => {
  const { d, run } = setup();
  run(80);
  const ps = ['watch', 'drift', 'cell'].map((w) => d.widget(w, 0)[0]);
  assert.ok(ps.every((p) => ownOf(p).length > 0));
  d.dispose();
  assert.ok(ps.every((p) => ownOf(p).length === 0));
});

test('the warm ray line wears the material the dome draws the kit\'s ray in (core/rays.js), and stays hidden', () => {
  // lane RAYHUM (pass 16): the dome swaps the kit's solid line material for its dashed one on 'connected', so the
  // program the first headset frame would link is the dashed one; the twin keeps that one linked
  const src = readFileSync(path.resolve(here, '..', '..', 'core', 'boot.js'), 'utf8');
  assert.match(src, /installDomeRays\(/, 'the dome restyles the kit\'s lines');
  const made = [];
  const T = {
    BufferGeometry: class { setFromPoints(p) { this.p = p; return this; } },
    Vector3: class { constructor(x, y, z) { Object.assign(this, { x, y, z }); } },
    Color: class { constructor(c) { this.c = c; } },
    ShaderMaterial: class { constructor(o) { Object.assign(this, o); this.userData = {}; made.push(this); } },
    Line: class { constructor(g, mat) { this.geometry = g; this.material = mat; this.visible = true; } },
  };
  const line = warmRayLine(T);
  assert.equal(line.visible, false);
  assert.equal(made.length, 1);
  assert.ok(isDomeRay(line.material));
  const want = rayMaterial(T);
  assert.equal(line.material.vertexShader, want.vertexShader);
  assert.equal(line.material.fragmentShader, want.fragmentShader);
});
