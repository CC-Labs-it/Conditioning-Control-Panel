// Lane RAYHUM (pass 16, the owner: "make the line pointer tratteggiato and less noticeable"): the kit's pointer line on
// each controller wears the dome's dashed, faint material; the line object stays the kit's, so every place that shows,
// hides, lengthens or lifts it works as before, and the kit's own file is never changed.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { RAY_LOOK, rayMaterial, isDomeRay, installDomeRays } from '../core/rays.js';
import { warmRayLine } from '../house/warm.js';

const THREE = await import('../../dtrh/vendor/three/three.module.min.js');
const here = path.dirname(fileURLToPath(import.meta.url));

/** Controllers as three's renderer.xr gives them, with the kit's 'connected' listener (session.js) first in line. */
function rig() {
  const ctls = [0, 1].map(() => new THREE.Group());
  const kitLines = [];
  for (const c of ctls) {
    c.addEventListener('connected', () => {
      const g = new THREE.BufferGeometry().setFromPoints([new THREE.Vector3(0, 0, 0), new THREE.Vector3(0, 0, -1)]);
      const line = new THREE.Line(g, new THREE.LineBasicMaterial({ color: 0xffffff, transparent: true, opacity: 0.5, fog: false }));
      line.scale.z = 6; line.renderOrder = 45; line.frustumCulled = false;
      c.add(line); kitLines.push(line);
    });
    c.addEventListener('disconnected', () => { for (const l of c.children.filter((x) => x.isLine)) { c.remove(l); l.material.dispose(); } });
  }
  const frames = new Set();
  const xr = { on(n, f) { if (n === 'frame') frames.add(f); return () => frames.delete(f); }, frame() { for (const f of frames) f(1 / 72); } };
  const renderer = { xr: { getController: (i) => ctls[i] } };
  return { ctls, kitLines, xr, renderer };
}

test('the look: dashed, fainter than the kit\'s solid 0.5, fading toward the far end', () => {
  assert.ok(RAY_LOOK.nearAlpha < 0.5, 'less noticeable than the kit\'s line at the hand');
  assert.ok(RAY_LOOK.farAlpha < RAY_LOOK.nearAlpha, 'fading toward the far end');
  assert.ok(RAY_LOOK.dashM > 0 && RAY_LOOK.gapM > 0, 'dashes with gaps');
  const m = rayMaterial(THREE);
  assert.ok(m.isShaderMaterial && m.transparent && !m.depthWrite && !m.fog);
  assert.ok(isDomeRay(m));
  assert.equal(m.uniforms.nearAlpha.value, RAY_LOOK.nearAlpha);
  assert.equal(m.uniforms.dashM.value, RAY_LOOK.dashM);
  assert.match(m.fragmentShader, /discard/, 'the gaps are cut out');
  assert.match(m.vertexShader, /modelMatrix/, 'the length in metres comes from the line\'s own scale, nothing per frame');
});

test('on connect the kit\'s line takes the dome\'s material; the line object, its length, order and visibility stay the kit\'s', () => {
  const r = rig();
  const rays = installDomeRays({ THREE, renderer: r.renderer, xr: r.xr });
  r.ctls[0].dispatchEvent({ type: 'connected', data: { targetRayMode: 'tracked-pointer' } });
  r.ctls[1].dispatchEvent({ type: 'connected', data: { targetRayMode: 'tracked-pointer' } });
  assert.equal(r.kitLines.length, 2);
  for (const l of r.kitLines) {
    assert.ok(isDomeRay(l.material), 'swapped before any frame draws it');
    assert.equal(l.scale.z, 6); assert.equal(l.renderOrder, 45); assert.equal(l.visible, true);
  }
  assert.notEqual(r.kitLines[0].material, r.kitLines[1].material, 'one material per line: the kit disposes it on disconnect');
  assert.deepEqual(rays.stats(), { swapped: 2, late: 0 });
  // the lanes still hide and show the same line (air/hands.js, cut/play, house/still.js)
  r.kitLines[0].visible = false;
  r.xr.frame();
  assert.equal(r.kitLines[0].visible, false, 'never shown by the look');
  // disconnect and connect again: a new kit line, swapped again
  r.ctls[0].dispatchEvent({ type: 'disconnected' });
  r.ctls[0].dispatchEvent({ type: 'connected', data: { targetRayMode: 'tracked-pointer' } });
  assert.ok(isDomeRay(r.kitLines[2].material));
  rays.dispose();
});

test('a line the connect missed (a controller handed back) is swapped on the next frame', () => {
  const r = rig();
  const rays = installDomeRays({ THREE, renderer: r.renderer, xr: r.xr });
  const g = new THREE.BufferGeometry();
  const old = new THREE.LineBasicMaterial({ color: 0xffffff, transparent: true, opacity: 0.5 });
  let disposed = 0;
  old.addEventListener('dispose', () => disposed++);
  const line = new THREE.Line(g, old);
  r.ctls[1].add(line);
  r.xr.frame();
  assert.ok(isDomeRay(line.material));
  assert.equal(disposed, 1, 'the kit\'s material, never drawn, let go');
  assert.equal(rays.stats().late, 1);
  r.xr.frame();
  assert.equal(rays.stats().swapped, 1, 'swapped once only');
  rays.dispose();
});

test('the kit is untouched: session.js still makes its own solid line, the dome restyles it from outside', () => {
  const src = readFileSync(path.resolve(here, '..', '..', 'dtrh', 'engine', 'xr', 'session.js'), 'utf8');
  assert.match(src, /new THREE\.Line\(g, new THREE\.LineBasicMaterial\(\{ color: 0xffffff, transparent: true, opacity: 0\.5, fog: false \}\)\)/);
  const boot = readFileSync(path.resolve(here, '..', 'core', 'boot.js'), 'utf8');
  assert.match(boot, /installDomeRays\(\{ THREE, renderer, xr \}\)/, 'every dome page that boots restyles the rays');
});

test('the warm-up line wears the same dashed material, hidden (the first headset frame links no program for it)', () => {
  const line = warmRayLine(THREE);
  assert.equal(line.visible, false);
  assert.ok(isDomeRay(line.material));
  const a = rayMaterial(THREE);
  assert.equal(line.material.vertexShader, a.vertexShader);
  assert.equal(line.material.fragmentShader, a.fragmentShader);
  assert.equal(line.material.transparent, a.transparent);
  assert.equal(line.material.depthWrite, a.depthWrite);
});
