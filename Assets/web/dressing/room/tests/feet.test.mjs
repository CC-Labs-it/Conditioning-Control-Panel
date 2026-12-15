// Her feet are never cut off at a line above the bottom of the room (lane ARMS, avwear-1215): the stage canvas fills the
// stage, and the camera (../../viewer/stage/camera.js, run here for real on the vendored three.js) frames her in its top
// h - 62 pixels exactly as on the old, shorter canvas, drawing more of the same picture under it.
// Run: node --test Assets/web/dressing/room/tests/
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { registerHooks } from 'node:module';

const vendor = new URL('../../../vendor/three/', import.meta.url).href;
registerHooks({
  resolve(spec, ctx, next) {
    if (spec === 'three') return { url: vendor + 'three.module.min.js', shortCircuit: true };
    if (spec.startsWith('three/addons/')) return { url: vendor + 'addons/' + spec.slice('three/addons/'.length), shortCircuit: true };
    return next(spec, ctx);
  },
});
const THREE = await import('three');
const { createCameraRig } = await import('../../viewer/stage/camera.js');

// what OrbitControls asks of its element
function fakeCanvas(w, h) {
  const el = { style: {}, clientWidth: w, clientHeight: h, addEventListener() {}, removeEventListener() {}, setPointerCapture() {}, releasePointerCapture() {},
    getBoundingClientRect: () => ({ left: 0, top: 0, width: w, height: h, right: w, bottom: h }) };
  el.getRootNode = () => el; el.ownerDocument = el;
  return el;
}
function rig(w, h, below, shift = 0) {
  const r = createCameraRig(fakeCanvas(w, h), { orbit: false });
  r.setFigure({ head: new THREE.Vector3(0, 1.62, 0), height: 1.82, ground: 0 });
  r.setShift(shift);
  r.setBelow?.(below);
  r.resize(w, h);
  return r;
}
const POINTS = [[0, 0, 0], [0, 0.5, 0], [0.25, 0.95, 0.1], [0, 1.7, 0], [-0.3, 1.2, -0.1], [0.1, 0.05, 0.3]];
const pixels = (r, w, h) => POINTS.map((p) => { const v = new THREE.Vector3(...p).project(r.camera); return [(v.x * 0.5 + 0.5) * w, (-v.y * 0.5 + 0.5) * h]; });

test('the room canvas fills the stage and leaves the button row its 62 pixels through the camera instead', () => {
  const css = readFileSync(new URL('../room.css', import.meta.url), 'utf8').replace(/\r\n/g, '\n');
  const rule = css.match(/\.stage canvas \{[^}]*\}/);
  assert.ok(rule, 'a rule for the stage canvas');
  assert.match(rule[0], /height: 100%;/);
  assert.doesNotMatch(rule[0], /calc\(100% - 62px\)/, 'no line 62 pixels over the bottom');
  assert.match(rule[0], /--frame-below: 62px;/);
  const boot = readFileSync(new URL('../boot.js', import.meta.url), 'utf8');
  assert.match(boot, /cam\.setBelow\(/);
});

for (const cam of ['full', 'portrait', 'face', 'feet']) {
  for (const [w, shift] of [[1600, 0], [1600, 380], [760, 380]]) {
    test(`${cam} at ${w} px wide${shift ? ', panel open' : ''}: every point she has lands on the same pixel as before`, () => {
      const H = 900, below = 62;
      const old = rig(w, H - below, 0, shift), now = rig(w, H, below, shift);
      old.go(cam, true); now.go(cam, true);
      old.camera.updateMatrixWorld(); now.camera.updateMatrixWorld();
      const a = pixels(old, w, H - below), b = pixels(now, w, H);
      for (let i = 0; i < a.length; i++) {
        assert.ok(Math.abs(a[i][0] - b[i][0]) < 1e-6 && Math.abs(a[i][1] - b[i][1]) < 1e-6, `point ${i}: ${a[i]} then ${b[i]}`);
      }
      // a drag turns and pans her as far for a pixel as before
      assert.ok(Math.abs(now.controls.rotateSpeed * (H - below) / H - old.controls.rotateSpeed) < 1e-9);
      assert.ok(Math.abs(now.controls.panSpeed * (H - below) / H - old.controls.panSpeed) < 1e-9);
    });
  }
}

test('a point below her old bottom edge is drawn now, inside the canvas, instead of cut off', () => {
  const H = 900, below = 62, w = 1600;
  const now = rig(w, H, below);
  now.go('full', true);
  // move the camera up so her soles sit 30 pixels under the old bottom edge
  const old = rig(w, H - below, 0); old.go('full', true);
  for (let i = 0; i < 200; i++) {
    const y = pixels(old, w, H - below)[0][1];
    if (y > H - below + 30) break;
    old.camera.position.y += 0.01; old.controls.target.y += 0.01; old.camera.updateMatrixWorld();
    now.camera.position.y += 0.01; now.controls.target.y += 0.01; now.camera.updateMatrixWorld();
  }
  const soleOld = pixels(old, w, H - below)[0][1], soleNow = pixels(now, w, H)[0][1];
  assert.ok(soleOld > H - below, 'past the old canvas: cut');
  assert.ok(Math.abs(soleOld - soleNow) < 1e-6 && soleNow < H, 'on the new canvas, at the same pixel');
});
