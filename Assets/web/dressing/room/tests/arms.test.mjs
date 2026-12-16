// Room for her arms in a wide piece (lane ARMS, avwear-1215): the per-piece data (../../viewer/stage/clearance.js),
// LIFE's arm clearance on a small stand-in skeleton (../../viewer/life/index.js, run for real),
// and the wiring in the room and the bake (both sharing ../../viewer/life/). Run: node --test Assets/web/dressing/room/tests/
import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import * as THREE from '../../../vendor/three/three.core.js';
import { ARM_ROOM, armRoom } from '../../viewer/stage/clearance.js';
import { createLife } from '../../viewer/life/index.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8').replace(/\r\n/g, '\n');

test('the worn piece that asks for the most room wins, and a look without a wide piece asks for none', () => {
  assert.equal(armRoom([]), 0);
  assert.equal(armRoom(['outfit_warrior_top', 'w:naomi_jeans', 'w:boots_thigh']), 0, 'nothing wide: no room');
  assert.equal(armRoom(['w:no_such_piece']), 0);
  const ids = Object.keys(ARM_ROOM);
  assert.ok(ids.includes('w:santa_dress'), 'the Santa dress asks for room (the owner picture)');
  const most = ids.reduce((a, b) => (ARM_ROOM[a].r >= ARM_ROOM[b].r ? a : b));
  assert.equal(armRoom(ids), ARM_ROOM[most].r);
  for (const id of ids) {
    const e = ARM_ROOM[id];
    assert.ok(e.r > 0.2 && e.r < 0.5, id + ': a radius in metres from her centre line');
    for (const k of Object.values(e.grow || {})) assert.ok(k >= 0 && k < 0.1, id + ': a shape adds a few centimetres at most');
  }
});

test('a shape that widens the piece asks for more room, up to the slider end, and never less', () => {
  const maid = ARM_ROOM['w:maid_dress'];
  const hips = maid.grow?.Body_HipsBigger || 0;
  assert.ok(hips > 0, 'the hip slider widens the maid skirt');
  const at = (v) => armRoom(['w:maid_dress'], (n) => (n === 'Body_HipsBigger' ? v : 0));
  assert.equal(at(0), maid.r);
  assert.ok(Math.abs(at(1) - (maid.r + hips)) < 1e-4);
  assert.equal(at(4), at(1), 'clamped at the end');
  assert.equal(at(-1), maid.r, 'a negative value never takes room away');
  // with the slider's end the maid skirt can ask for more than the Santa dress: the most still wins
  assert.equal(armRoom(['w:santa_dress', 'w:maid_dress'], () => 1), Math.max(ARM_ROOM['w:santa_dress'].r, +(maid.r + hips + maid.grow.Body_WeightPos).toFixed(4)));
});

// a small stand-in: pelvis, spine, and two arms hanging straight down 18 cm either side of her centre line
function rig() {
  const model = new THREE.Group();
  const mk = (n, parent, pos) => { const b = new THREE.Bone(); b.name = n; b.position.set(...pos); (parent || model).add(b); return b; };
  const pelvis = mk('pelvis', null, [0, 0.9, 0]);
  const spine = mk('spine_01', pelvis, [0, 0.1, 0]);
  const arm = (s, x) => { const up = mk('upperarm_' + s, spine, [x, 0.4, 0]); const lo = mk('lowerarm_' + s, up, [0, -0.28, 0]); const hand = mk('hand_' + s, lo, [0, -0.26, 0]); return { up, lo, hand }; };
  const l = arm('l', 0.18), r = arm('r', -0.18);
  model.updateMatrixWorld(true);
  const life = createLife({ THREE, scene: new THREE.Scene(), model, manifest: {}, mixer: new THREE.AnimationMixer(model), getMorph: () => 0, setMorph: () => {},
    options: { seed: 7, defaultSfx: false, fidgets: false } });
  // the clip's pose, written fresh every frame as the mixer does
  const pose = new Map();
  const setPose = (bone, q) => pose.set(bone, q.clone());
  const step = (dt = 1 / 60) => { for (const [b, q] of pose) b.quaternion.copy(q); life.update(dt); model.updateMatrixWorld(true); };
  const wrist = (a) => { const p = a.hand.getWorldPosition(new THREE.Vector3()); return Math.hypot(p.x, p.z); };
  for (const a of [l, r]) for (const b of [a.up, a.lo]) setPose(b, b.quaternion);
  return { model, life, l, r, step, setPose, wrist };
}
const quiet = (life) => { for (const k of Object.keys(life.layers)) life.setLayer(k, false); };

test('LIFE: without room asked her arms are left exactly as the clip put them', () => {
  const { life, l, r, step } = rig();
  quiet(life);
  for (let i = 0; i < 30; i++) step();
  for (const a of [l, r]) { assert.deepEqual(a.up.quaternion.toArray(), [0, 0, 0, 1]); assert.deepEqual(a.lo.quaternion.toArray(), [0, 0, 0, 1]); }
  assert.deepEqual(life.armClearance().arms, []);
});

test('LIFE: a hanging arm turns out just far enough that its wrist keeps the room, each arm on its own', () => {
  const { life, l, r, step, wrist } = rig();
  quiet(life);
  life.setArmClearance(0.3, { instant: true });
  step();
  for (const a of [l, r]) assert.ok(Math.abs(wrist(a) - 0.3) < 0.002, 'wrist at the room, not past it: ' + wrist(a));
  const info = life.armClearance().arms;
  assert.equal(info.length, 2);
  for (const x of info) assert.ok(x.deg > 5 && x.deg < 12, 'a few degrees: ' + x.deg);
  // the elbow takes as much again (the forearm leans out over the hem, the upper arm stays close)
  const lo = new THREE.Euler().setFromQuaternion(l.lo.quaternion).z / (Math.PI / 180);
  assert.ok(Math.abs(lo - info[0].deg) < 0.01);
  // an arm already clear is not touched: the clip holds her right arm out
  const out = new THREE.Quaternion().setFromAxisAngle(new THREE.Vector3(0, 0, 1), -20 * Math.PI / 180);
  const { life: life2, r: r2, l: l2, step: step2, setPose } = rig();
  quiet(life2);
  setPose(r2.up, out);
  life2.setArmClearance(0.3, { instant: true });
  step2();
  assert.deepEqual(r2.up.quaternion.toArray(), out.toArray());
  assert.ok(life2.armClearance().arms.find((x) => x.side === 'l').deg > 0);
  void l2;
});

test('LIFE: a raised arm or a hand put on her body keeps the clip pose (wave, cheer, giggle, hands on hips)', () => {
  for (const [what, bone, axis, deg] of [['arm raised forward', 'up', [1, 0, 0], -80], ['arm raised to the side', 'up', [0, 0, 1], 75], ['elbow bent to her body', 'lo', [1, 0, 0], -95]]) {
    const { life, l, step, setPose } = rig();
    quiet(life);
    const q = new THREE.Quaternion().setFromAxisAngle(new THREE.Vector3(...axis), deg * Math.PI / 180);
    setPose(l[bone], q);
    life.setArmClearance(0.4, { instant: true });
    step();
    assert.deepEqual(l[bone].quaternion.toArray(), q.toArray(), what);
    const other = bone === 'up' ? l.lo : l.up;
    assert.deepEqual(other.quaternion.toArray(), [0, 0, 0, 1], what);
    assert.equal(life.armClearance().arms.find((x) => x.side === 'l').gate, 0, what);
  }
});

test('LIFE: the room eases in when she dresses and out when she undresses, and is gone after', () => {
  const { life, l, step, wrist } = rig();
  quiet(life);
  const w0 = wrist(l);
  life.setArmClearance(0.3);
  step();
  const first = wrist(l);
  assert.ok(first > w0 && first < 0.21, 'one frame in, a small part of the way: ' + first);
  for (let i = 0; i < 90; i++) step();
  assert.ok(Math.abs(wrist(l) - 0.3) < 0.002, 'there after a second and a half');
  life.setArmClearance(0);
  step();
  assert.ok(wrist(l) > 0.25, 'leaves softly');
  for (let i = 0; i < 120; i++) step();
  assert.deepEqual(l.up.quaternion.toArray(), [0, 0, 0, 1], 'back to the clip pose exactly');
  assert.equal(life.armClearance().k, 0);
  // a change of piece moves her to the new room softly too
  life.setArmClearance(0.3, { instant: true }); step();
  life.setArmClearance(0.26); step();
  assert.ok(wrist(l) > 0.29, 'no jump to the smaller room');
});

test('the room and the bake share single-source viewer/life/ with arm clearance wired in both', () => {
  assert.equal(existsSync(new URL('../../bake/life/', import.meta.url)), false, 'duplicate bake/life/ directory is removed');
  const life = src('../../viewer/life/index.js');
  const a = life.indexOf('  // ---- arm clearance');
  const b = life.indexOf('  // ---- end of arm clearance');
  assert.ok(a > 0 && b > a);
  assert.match(life, /\n    armClearance\(dt\);\n    applyBones\(\);/);
  assert.match(life, /setArmClearance,\n/);
  const boot = src('../boot.js');
  assert.match(boot, /import \{ armRoom \} from '\.\.\/viewer\/stage\/clearance\.js';/);
  assert.match(boot, /import\('\.\.\/viewer\/life\/index\.js'\)/);
  assert.match(boot, /life\.setArmClearance\(armNow\(\), \{ instant: calmMotion \}\); life\.update\(dt\);/, 'every frame, before LIFE runs');
  assert.match(boot, /life\.setArmClearance\(armNow\(\), \{ instant: true \}\);/, 'set at once behind the cover');
  const bk = src('../../bake/bake.js');
  assert.match(bk, /import \{ createLife \} from '\.\.\/viewer\/life\/index\.js';/);
  assert.match(bk, /new URL\('\.\.\/viewer\/life\/acting\.json', import\.meta\.url\)/);
  assert.match(bk, /import \{ armRoom \} from '\.\.\/viewer\/stage\/clearance\.js';/);
  assert.match(bk, /life\.setArmClearance\(armRoomNow, \{ instant: true \}\);/);
  assert.match(bk, /let armRoomNow = ARM_ROOM_R;/);
  assert.match(bk, /armRoomNow = 0;\r?\n\s*const plain = await makeRest\(\);/, 'framed from her rest pose without the room, so she stands where she did in the tube');
});
