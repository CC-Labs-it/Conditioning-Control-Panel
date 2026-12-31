import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

/* The headset's frame-rate pass (VR wave 9b, lane C): the junction shatter in one draw (engine/xr/shatter.js),
 * and the proof switches ?off=video (engine/xr/video/videoGate.js) and ?off=msaa (engine/scene.js). Proven with
 * the vendored three.js (math and scene graph only, no renderer): the merged shatter puts every corner and every
 * texture coordinate where the desktop's 16 shard meshes put them. Nothing here can say how it looks or what it
 * costs in a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8').replace(/\r\n/g, '\n');
const THREE = await import(new URL('../../vendor/three/three.module.min.js', import.meta.url).href);
const { buildMergedShatter, writeMergedShatter, SHARD_SHRINK } = await import('../engine/xr/shatter.js');
const { readVideoOff } = await import('../engine/xr/video/videoGate.js');

/** The desktop shatter's shard, exactly as engine/junctions.js builds it. */
function desktopShard(N, ix, iy, sw, sh) {
  const g = new THREE.PlaneGeometry(sw * SHARD_SHRINK, sh * SHARD_SHRINK);
  const uv = g.attributes.uv;
  for (let k = 0; k < uv.count; k++) uv.setXY(k, (ix + uv.getX(k)) / N, (iy + uv.getY(k)) / N);
  return g;
}

test('the merged shatter draws the 16 desktop shards: same corners, same texture coordinates, same triangles', () => {
  const N = 4, w = 3.2, h = 1.8, sw = w / N, sh = h / N;
  const tex = new THREE.Texture();
  const merged = buildMergedShatter(THREE, tex, N, sw, sh);
  const shards = [];
  for (let iy = 0; iy < N; iy++) {
    for (let ix = 0; ix < N; ix++) {
      const p = new THREE.Object3D();
      p.position.set((ix - (N - 1) / 2) * sw + Math.sin(ix * 7 + iy) * 0.3, (iy - (N - 1) / 2) * sh - iy * 0.2, ix * 0.05);
      p.rotation.z = (ix - iy) * 0.37;
      shards.push({ mesh: p, ix, iy });
    }
  }
  writeMergedShatter(merged, shards);
  const pos = merged.geo.getAttribute('position');
  const uv = merged.geo.getAttribute('uv');
  const idx = merged.geo.getIndex();
  const v = new THREE.Vector3();
  shards.forEach((s, q) => {
    const g = desktopShard(N, s.ix, s.iy, sw, sh);
    s.mesh.updateMatrix();
    for (let c = 0; c < 4; c++) {
      v.fromBufferAttribute(g.attributes.position, c).applyMatrix4(s.mesh.matrix);
      assert.ok(Math.abs(v.x - pos.getX(q * 4 + c)) < 1e-5 && Math.abs(v.y - pos.getY(q * 4 + c)) < 1e-5 && Math.abs(v.z - pos.getZ(q * 4 + c)) < 1e-5, `shard ${q} corner ${c}`);
      assert.ok(Math.abs(g.attributes.uv.getX(c) - uv.getX(q * 4 + c)) < 1e-6 && Math.abs(g.attributes.uv.getY(c) - uv.getY(q * 4 + c)) < 1e-6, `shard ${q} uv ${c}`);
    }
    for (let k = 0; k < 6; k++) assert.equal(idx.getX(q * 6 + k), g.index.getX(k) + q * 4, `shard ${q} triangle index ${k}`);
  });
  assert.equal(idx.count, N * N * 6);
  // one material, the desktop shard's own settings, drawn once per eye
  const m = merged.mat;
  assert.equal(m.map, tex);
  assert.equal(m.transparent, true);
  assert.equal(m.depthWrite, false);
  assert.equal(m.side, THREE.DoubleSide);
  assert.equal(m.blending, THREE.NormalBlending);
  assert.equal(m.forceSinglePass, true);
  assert.equal(merged.mesh.name, 'junction-shatter');
  // the tick moves the merged corners with the pivots
  shards[0].mesh.position.x += 1;
  const before = pos.getX(0);
  writeMergedShatter(merged, shards);
  assert.ok(Math.abs(pos.getX(0) - before - 1) < 1e-5);
});

test('junctions.js uses the one-draw shatter on the headset only and keeps the desktop shatter as it was', () => {
  const j = read('engine/junctions.js');
  assert.match(j, /import \{ buildMergedShatter, writeMergedShatter \} from '\.\/xr\/shatter\.js';/);
  assert.match(j, /if \(Q\.xr\) \{   \/\/ headset:/);
  assert.match(j, /const m = new THREE\.MeshBasicMaterial\(\{ map: tex, transparent: true, side: THREE\.DoubleSide, depthWrite: false \}\);/, 'the desktop shard material is unchanged');
  assert.match(j, /if \(s\.merged\) writeMergedShatter\(s\.merged, s\.shards\);/);
  assert.match(j, /if \(s\.merged\) \{ s\.merged\.geo\.dispose\(\); s\.merged\.mat\.dispose\(\); \}/);
  assert.doesNotMatch(read('engine/xr/shatter.js'), /^\s*import\s/m, 'takes THREE by injection');
});

test('?off=video reads only the off list, any position, any case', () => {
  assert.equal(readVideoOff('?off=video'), true);
  assert.equal(readVideoOff('?host=web&off=singlepass,Video'), true);
  assert.equal(readVideoOff('?off=videos'), false);
  assert.equal(readVideoOff('?vtex=video'), false);
  assert.equal(readVideoOff(''), false);
  assert.match(read('engine/xr/video/videoGate.js'), /let MAX = readVideoOff\(typeof location !== 'undefined' \? location\.search : ''\) \? 0 : V\.maxDecoders;/);
});

test('?off=msaa drops the context antialias on the headset tier only', () => {
  const s = read('engine/scene.js');
  assert.match(s, /const msaaOff = Q\.xr && \/\[\?&\]off=\[\^&#\]\*\\bmsaa\\b\/i\.test\(location\.search \|\| ''\);/);
  assert.match(s, /antialias: Q\.antialias && !msaaOff,/);
  const re = /[?&]off=[^&#]*\bmsaa\b/i;
  assert.equal(re.test('?off=singlepass,msaa'), true);
  assert.equal(re.test('?off=msaa&x=1'), true);
  assert.equal(re.test('?off=nomsaax'), false);
  assert.equal(re.test('?x=msaa'), false);
});
