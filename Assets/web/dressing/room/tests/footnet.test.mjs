// Her fishnets reach her feet and her pink heels no longer bring them (../../viewer/stage/footnet.js, wired in
// ../../viewer/stage/parts.js, which the room and the tube bake share, and ../../viewer/addons/addons.js for bought
// shoes). Run: node --test Assets/web/dressing/room/tests/
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { register } from 'node:module';

// parts.js imports 'three' through the page's import map: point the bare name at the vendored copy for this test.
const THREE_URL = new URL('../../../vendor/three/three.module.min.js', import.meta.url).href;
register('data:text/javascript,' + encodeURIComponent(
  `export async function resolve(s, c, next) { return s === 'three' ? { url: ${JSON.stringify(THREE_URL)}, shortCircuit: true } : next(s, c); }`));
const THREE = await import('three');
const { createParts } = await import('../../viewer/stage/parts.js');
const { netShellData, NET, NET_MATERIAL } = await import('../../viewer/stage/footnet.js');
const { dyePiece } = await import('../../viewer/stage/dye.js');

// A small foot: two triangles at the toes, one above the ankle line, a seam (two corners at one place with different
// normals), skinned to one bone, with one body slider.
function footMesh(name) {
  const g = new THREE.BufferGeometry();
  const P = [0, 0, 0.1, 0.02, 0, 0.1, 0, 0.02, 0.05, 0.02, 0, 0.1, 0, 0.12, 0, 0.02, 0.12, 0];
  g.setAttribute('position', new THREE.BufferAttribute(new Float32Array(P), 3));
  g.setAttribute('normal', new THREE.BufferAttribute(new Float32Array([0, 1, 0, 1, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0, 1, 0, 0, 1]), 3));
  g.setAttribute('uv', new THREE.BufferAttribute(new Float32Array([1.7, 0.4, 1.71, 0.4, 1.7, 0.41, 1.71, 0.4, 1.7, 0.5, 1.71, 0.5]), 2));
  g.setAttribute('skinIndex', new THREE.BufferAttribute(new Uint16Array(24), 4));
  g.setAttribute('skinWeight', new THREE.BufferAttribute(new Float32Array(24).map((_, i) => (i % 4 === 0 ? 1 : 0)), 4));
  g.morphAttributes.position = [new THREE.BufferAttribute(new Float32Array(18), 3)];
  g.setIndex([0, 1, 2, 3, 4, 5]);
  const m = new THREE.SkinnedMesh(g, Object.assign(new THREE.MeshStandardMaterial(), { name: 'MI_Skin_F_Body_A' }));
  m.name = name;
  m.morphTargetDictionary = { Body_LegSizePos: 0 };
  m.morphTargetInfluences = [0];
  const bone = new THREE.Bone();
  m.add(bone);
  m.bind(new THREE.Skeleton([bone]));
  return m;
}
const mat = (name, color = 0xffffff) => Object.assign(new THREE.MeshStandardMaterial({ color }), { name });

function rig() {
  const feet = footMesh('F3_Feet');
  const stockings = new THREE.Mesh(new THREE.BufferGeometry(), mat(NET_MATERIAL, 0x222222));
  const heels = new THREE.Group();
  const heelSkin = new THREE.Mesh(new THREE.BufferGeometry(), mat('MI_Skin_F_Body_A'));
  const heelNet = new THREE.Mesh(new THREE.BufferGeometry(), mat(NET_MATERIAL, 0x222222));
  const heelShoe = new THREE.Mesh(new THREE.BufferGeometry(), mat('M_Pinup_Heels', 0xb5052f));
  heels.add(heelSkin, heelNet, heelShoe);
  const nodes = { F3_Feet: feet, PU_Stockings: stockings, PU_Heels: heels };
  const manifest = { parts: [
    { id: 'feet', node: 'F3_Feet', kind: 'body', default: true },
    { id: 'outfit_pinup_stockings', node: 'PU_Stockings', kind: 'outfit', slot: 'legwear', set: 'pinup', hides: [] },
    { id: 'outfit_pinup_heels', node: 'PU_Heels', kind: 'outfit', slot: 'shoes', set: 'pinup', hides: ['feet'] },
  ] };
  const parts = createParts(manifest, (n) => nodes[n]);
  const shell = feet.children.find((c) => c.userData.netShell);
  return { parts, feet, stockings, heels, heelNet, heelShoe, shell };
}
// on screen: the object and every parent visible
const seen = (o) => { for (let x = o; x; x = x.parent) if (!x.visible) return false; return true; };
const S = 'outfit_pinup_stockings', H = 'outfit_pinup_heels';

test('the bare foot gets a net shell under her skeleton, with her morphs, and the heels keep their own net', () => {
  const r = rig();
  assert.ok(r.shell, 'a shell on the bare foot');
  assert.ok(r.shell.isSkinnedMesh && r.shell.skeleton === r.feet.skeleton, 'bound to her skeleton');
  assert.equal(r.shell.morphTargetInfluences, r.feet.morphTargetInfluences, 'the sliders move the foot and its net together');
  assert.deepEqual(r.parts.netMeshes().sort((a, b) => a.id - b.id), [r.heelNet, r.shell].sort((a, b) => a.id - b.id));
});

test('pink heels alone stand on a bare foot: no net anywhere', () => {
  const r = rig();
  r.parts.wearSet([H], true);
  assert.ok(seen(r.heelShoe));
  assert.ok(!seen(r.heelNet), 'the net the heels carry is off');
  assert.ok(!seen(r.shell) && !seen(r.stockings));
});

test('pink heels with fishnets: the net on the leg and on the foot in the shoe, as the pinup look always had', () => {
  const r = rig();
  r.parts.wearSet([S, H], true);
  assert.ok(seen(r.stockings) && seen(r.heelNet) && seen(r.heelShoe));
  assert.ok(!seen(r.shell), 'the bare foot and its shell are inside the shoe, hidden');
});

test('fishnets without shoes cover her bare feet', () => {
  const r = rig();
  r.parts.wearSet([S], true);
  assert.ok(seen(r.feet) && seen(r.shell) && seen(r.stockings));
  assert.equal(r.shell.material, r.stockings.material, 'the foot net wears the fishnets material');
});

test('a piece that brings its own stocking (it hides the fishnets) takes every net away, and gives it back', () => {
  const r = rig();
  r.parts.wearSet([S], true);
  r.parts.hideBody(S, true);
  assert.ok(!seen(r.shell) && !seen(r.heelNet));
  r.parts.hideBody(S, false);
  assert.ok(seen(r.shell));
});

test('put on and taken off in either order, the net follows the fishnets only', () => {
  for (const order of [[S, H], [H, S]]) {
    const r = rig();
    r.parts.wearSet([], true);
    for (const id of order) r.parts.wear(id, true);
    assert.ok(seen(r.heelNet) && !seen(r.shell), order.join(' then '));
    r.parts.wear(S, false);
    assert.ok(!seen(r.heelNet) && !seen(r.shell), 'fishnets off: heels on a bare foot');
    r.parts.wear(S, true);
    assert.ok(seen(r.heelNet), 'fishnets back on (undo)');
    r.parts.wear(H, false);
    assert.ok(seen(r.shell) && !seen(r.heelNet), 'heels off: the net on her bare feet');
    r.parts.wear(H, true);
    assert.ok(seen(r.heelNet) && !seen(r.shell), 'heels back on (undo)');
  }
});

test('the fishnets colour reaches every net, the heels colour only the shoe', () => {
  const r = rig();
  r.parts.wearSet([S, H], true);
  r.parts.setTint(S, '#b3263a');
  const net = r.stockings.material;
  assert.equal(net.userData.dye?.dyeOn.value, 1, 'the fishnets are coloured');
  assert.equal(r.heelNet.material, net);
  assert.equal(r.shell.material, net);
  r.parts.setTint(H, '#9cc4e4');
  assert.equal(r.heelNet.material, net, 'the heels colour never reaches their net');
  assert.equal(r.heelShoe.material.userData.dye?.dyeOn.value, 1, 'the shoe takes its colour');
});

test('an open shoe that carries her skin foot gets a shell too, and the shoe colour leaves it alone', () => {
  const r = rig();
  const shoe = new THREE.Group();
  const skin = footMesh('sandal_foot');
  shoe.add(skin, new THREE.Mesh(new THREE.BufferGeometry(), mat('M_Wear_sandals_naomi_MI_Sandals01')));
  r.parts.wearSet([S], true);
  const shell = r.parts.netShell(skin);
  assert.ok(shell && shell.parent === skin && seen(shell));
  dyePiece(THREE, shoe, 'w:sandals_naomi', '#2a2628');
  assert.equal(shell.material, r.stockings.material);
  r.parts.wear(S, false);
  assert.ok(!seen(shell));
});

test('the shell sits off the skin along welded normals and has net UVs, and a toenail takes the UVs of the foot under it', () => {
  // the foot: a 6 x 6 grid in y = 0 (36 corners, one corner doubled at a seam with another normal); the nail: a small
  // triangle 2 mm above the grid with UVs from elsewhere in the skin map
  const P = [], N = [], UV = [], I = [];
  for (let j = 0; j < 6; j++) for (let i = 0; i < 6; i++) { P.push(i * 0.01, 0, j * 0.01); N.push(0, 1, 0); UV.push(1.7 + i * 0.004, 0.4 + j * 0.004); }
  for (let j = 0; j < 5; j++) for (let i = 0; i < 5; i++) { const a = j * 6 + i; I.push(a, a + 6, a + 1, a + 1, a + 6, a + 7); }
  const seam = P.length / 3; P.push(0.02, 0, 0.02); N.push(1, 0, 0); UV.push(1.708, 0.408); I.push(seam, 13, 20);
  const nail = P.length / 3;
  P.push(0.012, 0.002, 0.012, 0.018, 0.002, 0.012, 0.012, 0.002, 0.018); N.push(0, 1, 0, 0, 1, 0, 0, 1, 0);
  UV.push(1.95, 0.85, 1.96, 0.85, 1.95, 0.86);
  I.push(nail, nail + 1, nail + 2);
  const d = netShellData(P, N, UV, I);
  assert.equal(d.index.length, I.length, 'every triangle stays: the foot net runs up under the leg net');
  const at = (k) => [d.position[k * 3], d.position[k * 3 + 1], d.position[k * 3 + 2]];
  assert.deepEqual(at(seam), at(14), 'two corners at one place move together (no crack at a seam)');
  assert.ok(Math.abs(d.position[1] - NET.offset) < 1e-6, 'pushed out by the offset');
  assert.ok(Math.abs(d.uv[0] - 1.7 * NET.uScale) < 1e-3 && Math.abs(d.uv[1] - 0.4 * NET.vScale) < 1e-3);
  // the nail corner over foot point (0.012, 0.012): UV of the foot there
  assert.ok(Math.abs(d.uv[nail * 2] - (1.7 + 1.2 * 0.004) * NET.uScale) < 1e-3, 'nail u from the foot under it');
  assert.ok(Math.abs(d.uv[nail * 2 + 1] - (0.4 + 1.2 * 0.004) * NET.vScale) < 1e-3, 'nail v from the foot under it');
});

test('the room and the tube bake dress her through the same parts and add-ons code', () => {
  const bake = readFileSync(new URL('../../bake/bake.js', import.meta.url), 'utf8');
  const boot = readFileSync(new URL('../boot.js', import.meta.url), 'utf8');
  const addons = readFileSync(new URL('../../viewer/addons/addons.js', import.meta.url), 'utf8');
  for (const src of [bake, boot]) {
    assert.match(src, /from '\.\.\/viewer\/stage\/parts\.js'/);
    assert.match(src, /import\('\.\.\/viewer\/addons\/addons\.js'\)/);
  }
  assert.match(addons, /parts\.netShell\(o\)/, 'bought open shoes register their skin foot');
});
