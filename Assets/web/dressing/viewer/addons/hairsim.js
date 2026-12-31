// Soft movement for the long bought hairstyles (lane HAIR, round 2).
//
// tools/hair/fit_hair.py hangs a few chains of hair bones from her head bone (back, back left and right, sides, front
// left and right; mesh.extras.hairChains) and weights the lengths to them; the roots and scalp keep their rigid head
// weights. This module moves those chains with a small spring step:
//   - joint 0 of each chain is fixed on the head; joints 1..N are particles (Verlet, fixed substeps, model space)
//   - each segment is pulled toward its rest direction turned only by the upper chest's heading (spine_05, yaw only,
//     so the lengths hang as made whatever the torso's lean: gravity in effect), and near the root partly by the head;
//     so when the head tips back or turns the lengths keep hanging instead of standing off her back as one board, when
//     she bows they fall toward the floor, and when she moves they lag, swing and settle
//   - a cone keeps every segment within a few tens of degrees of that direction (no flips over the shoulders)
//   - segment lengths are kept, and joints are pushed out of her body: a stack of rings round the torso and the
//     dress, a capsule down each upper arm, a sphere for the head (build/hair/index.json "colliders", bind space)
//   - the bones are then turned so each points at the next particle
// Deterministic: the same poses and the same dt give the same result, so the tube bake can step it by hand (see
// addons.js hairMotion and lanes/HAIR.md "Round 2: movement").
import * as THREE from 'three';

export const HAIR_PARAMS = {
  rate: 120,                       // substeps per second (?q=low uses 60)
  stiff: [70, 45, 32, 26, 22, 20, 18], // pull toward the rest direction per segment, 1/s^2, root first
  headFollow: [0.7, 0.35, 0.12],   // how much the rest direction of the first segments follows the head, not the chest
  damping: 6,                      // 1/s
  cone: [30, 40, 45, 50, 50, 50, 50], // most a segment may swing away from its rest direction, degrees, root first
  hit: null,                       // collider margin (m); null = the index value
};

const _v = new THREE.Vector3(), _w = new THREE.Vector3(), _q = new THREE.Quaternion(), _q2 = new THREE.Quaternion();
const _m = new THREE.Matrix4();

export function createHairSim({ model, chains, colliders, bone, ibm, params = HAIR_PARAMS }) {
  // chains: [{ name, bones: [Bone, ...] (joint 0 .. tip), bind: [Vector3, ...] (joint positions in bind space) }]
  // bone(name) -> her Bone; ibm(name) -> her inverse bind Matrix4
  const P = { ...HAIR_PARAMS, ...params };
  const hit = P.hit ?? colliders?.hit ?? 0.012;
  const need = new Set(['head', 'spine_05']);
  for (const r of colliders?.rings || []) need.add(r.bone);
  for (const c of colliders?.capsules || []) need.add(c.bone);
  for (const s of colliders?.spheres || []) need.add(s.bone);
  const mats = {};  // name -> { b: Bone, ibm, M (bind -> model), Mi (model -> bind) }
  for (const n of need) { const b = bone(n), i = ibm(n); if (b && i) mats[n] = { b, ibm: i, M: new THREE.Matrix4(), Mi: new THREE.Matrix4() }; }
  const chest = mats.spine_05 ? 'spine_05' : 'head';
  const modelInv = new THREE.Matrix4();
  let scale = 1;

  const C = chains.map((c) => {
    const n = c.bones.length;
    const seg = [];
    for (let k = 1; k < n; k++) seg.push(c.bind[k].clone().sub(c.bind[k - 1]));
    return {
      ...c, n, seg, len: seg.map((s) => s.length()),
      restQ: c.bones.map((b) => b.quaternion.clone()),
      restT: c.bones.map((b) => b.position.clone()),
      cur: Array.from({ length: n }, () => new THREE.Vector3()),
      prev: Array.from({ length: n }, () => new THREE.Vector3()),
      root: new THREE.Vector3(),
    };
  });

  function frameMats() {
    model.updateMatrixWorld(true);
    modelInv.copy(model.matrixWorld).invert();
    for (const k in mats) {
      const m = mats[k];
      m.M.multiplyMatrices(modelInv, m.b.matrixWorld).multiply(m.ibm);
      m.Mi.copy(m.M).invert();
    }
    scale = new THREE.Vector3().setFromMatrixColumn(mats.head.M, 0).length();
    for (const c of C) c.root.copy(c.bind[0]).applyMatrix4(mats.head.M);
  }

  // ----- colliders (all tests in her bind space, metres)
  const rings = colliders?.rings || [], caps = colliders?.capsules || [], sph = colliders?.spheres || [];
  const capA = caps.map((c) => new THREE.Vector3(...c.a)), capB = caps.map((c) => new THREE.Vector3(...c.b));
  const sphC = sph.map((s) => new THREE.Vector3(...s.c));
  const q = new THREE.Vector3();
  function collide(p) {
    // p: model space, changed in place; returns true if moved
    let moved = false;
    for (let i = 0; i < rings.length; i++) {
      const r = rings[i], m = mats[r.bone];
      if (!m) continue;
      q.copy(p).applyMatrix4(m.Mi);
      if (Math.abs(q.y - r.y) > r.half) continue;
      const dx = q.x - r.c[0], dz = q.z - r.c[1];
      const d = Math.hypot(dx, dz);
      const nb = r.r.length;
      let b = (Math.atan2(dx, dz) * 180 / Math.PI + 180) / (360 / nb) - 0.5;
      const i0 = ((Math.floor(b) % nb) + nb) % nb, u = b - Math.floor(b);
      const rr = r.r[i0] * (1 - u) + r.r[(i0 + 1) % nb] * u + hit;
      if (d < rr && d > 1e-6) { q.x = r.c[0] + (dx / d) * rr; q.z = r.c[1] + (dz / d) * rr; p.copy(q).applyMatrix4(m.M); moved = true; }
    }
    for (let i = 0; i < caps.length; i++) {
      const c = caps[i], m = mats[c.bone];
      if (!m) continue;
      q.copy(p).applyMatrix4(m.Mi);
      _v.subVectors(capB[i], capA[i]);
      const t = THREE.MathUtils.clamp(_w.subVectors(q, capA[i]).dot(_v) / _v.lengthSq(), 0, 1);
      _w.copy(capA[i]).addScaledVector(_v, t);
      const d = q.distanceTo(_w), rr = c.r + hit;
      if (d < rr && d > 1e-6) { q.sub(_w).multiplyScalar(rr / d).add(_w); p.copy(q).applyMatrix4(m.M); moved = true; }
    }
    for (let i = 0; i < sph.length; i++) {
      const s = sph[i], m = mats[s.bone];
      if (!m) continue;
      q.copy(p).applyMatrix4(m.Mi);
      const d = q.distanceTo(sphC[i]), rr = s.r + hit;
      if (d < rr && d > 1e-6) { q.sub(sphC[i]).multiplyScalar(rr / d).add(sphC[i]); p.copy(q).applyMatrix4(m.M); moved = true; }
    }
    return moved;
  }

  const dc = new THREE.Vector3(), dh = new THREE.Vector3(), tgt = new THREE.Vector3(), nxt = new THREE.Vector3();
  const vel = new THREE.Vector3(), pre = new THREE.Vector3();
  const rotC = new THREE.Matrix3(), rotH = new THREE.Matrix3();

  function substep(h) {
    for (const c of C) {
      for (let k = 1; k < c.n; k++) {
        const parent = k === 1 ? c.root : c.cur[k - 1];
        const len = c.len[k - 1] * scale;
        dc.copy(c.seg[k - 1]).applyMatrix3(rotC).normalize();
        dh.copy(c.seg[k - 1]).applyMatrix3(rotH).normalize();
        const w = P.headFollow[k - 1] ?? 0;
        dc.multiplyScalar(1 - w).addScaledVector(dh, w).normalize();
        tgt.copy(parent).addScaledVector(dc, len);
        const cur = c.cur[k], prev = c.prev[k];
        vel.subVectors(cur, prev).multiplyScalar(Math.max(0, 1 - P.damping * h));
        const ks = P.stiff[Math.min(k - 1, P.stiff.length - 1)];
        nxt.copy(cur).add(vel).addScaledVector(_w.subVectors(tgt, cur), ks * h * h);
        // cone: a segment swings at most cone[k] degrees away from its rest direction, so a fast turn or a deep bow
        // never flips the lengths over the shoulders or out sideways as a flat wing
        _w.subVectors(nxt, parent).normalize();
        const maxA = THREE.MathUtils.degToRad(P.cone[Math.min(k - 1, P.cone.length - 1)]);
        const ang = Math.acos(THREE.MathUtils.clamp(_w.dot(dc), -1, 1));
        if (ang > maxA) {
          _q.setFromUnitVectors(dc, _w);
          _q2.identity().slerp(_q, maxA / ang);
          _w.copy(dc).applyQuaternion(_q2);
        }
        nxt.copy(parent).addScaledVector(_w, len);
        pre.copy(nxt);
        if (collide(nxt)) { nxt.sub(parent).setLength(len).add(parent); collide(nxt); }
        // contact without bounce: the push does not turn into outward speed
        prev.copy(cur).add(_w.subVectors(nxt, pre));
        cur.copy(nxt);
      }
    }
  }

  // rotC: the chest's heading only (turn about the vertical), read from its side axis, which stays level when she bows
  // or leans back; rotH: the head's full rotation.
  const _r3 = new THREE.Matrix3();
  function rotationsOf() {
    _r3.setFromMatrix4(mats[chest].M).multiplyScalar(1 / scale);
    const side = new THREE.Vector3(1, 0, 0).applyMatrix3(_r3);
    const yaw = Math.atan2(-side.z, side.x);
    rotC.setFromMatrix4(_m.makeRotationY(yaw));
    rotH.setFromMatrix4(mats.head.M); rotH.multiplyScalar(1 / scale);
  }

  const pQ = new THREE.Quaternion(), rQ = new THREE.Quaternion(), nQ = new THREE.Quaternion();
  const rd = new THREE.Vector3(), cd = new THREE.Vector3(), pk = new THREE.Vector3();
  function applyBones() {
    for (const c of C) {
      // the head's rotation in model space
      _m.multiplyMatrices(modelInv, c.bones[0].parent.matrixWorld);
      _m.decompose(_v, pQ, _w);
      for (let k = 0; k < c.n - 1; k++) {
        rQ.copy(pQ).multiply(c.restQ[k]);
        rd.copy(c.restT[k + 1]).applyQuaternion(rQ).normalize();
        pk.copy(k === 0 ? c.root : c.cur[k]);
        cd.subVectors(c.cur[k + 1], pk).normalize();
        _q.setFromUnitVectors(rd, cd);
        nQ.copy(_q).multiply(rQ);
        c.bones[k].quaternion.copy(_q2.copy(pQ).invert().multiply(nQ));
        pQ.copy(nQ);
      }
      c.bones[0].updateMatrixWorld(true);
    }
  }

  function rigid() {
    for (const c of C) for (let k = 0; k < c.n; k++) c.cur[k].copy(c.bind[k]).applyMatrix4(mats.head.M);
  }

  const api = {
    params: P,
    chains: C.map((c) => c.name),
    // Back to rest on her current pose: every joint where the head would carry it rigidly, no speed.
    reset() {
      frameMats(); rotationsOf(); rigid();
      for (const c of C) for (let k = 0; k < c.n; k++) c.prev[k].copy(c.cur[k]);
      for (const c of C) for (let k = 1; k < c.n; k++) { collide(c.cur[k]); c.prev[k].copy(c.cur[k]); }
      applyBones();
    },
    // Advance by dt seconds in fixed substeps (n = round(dt * rate), at least 1). Reads her pose as it is now.
    step(dt) {
      frameMats(); rotationsOf();
      const n = Math.max(1, Math.round(dt * P.rate));
      const h = dt / n;
      for (let i = 0; i < n; i++) substep(h);
      applyBones();
    },
    // Bones back to their rest rotation: the hair rides rigidly with the head, as in round 1.
    rest() { for (const c of C) { c.bones.forEach((b, k) => b.quaternion.copy(c.restQ[k])); c.bones[0].updateMatrixWorld(true); } },
    getState() {
      const out = [];
      for (const c of C) for (let k = 0; k < c.n; k++) out.push(c.cur[k].x, c.cur[k].y, c.cur[k].z, c.prev[k].x, c.prev[k].y, c.prev[k].z);
      return Float64Array.from(out);
    },
    setState(s) {
      let i = 0;
      for (const c of C) for (let k = 0; k < c.n; k++) { c.cur[k].set(s[i], s[i + 1], s[i + 2]); c.prev[k].set(s[i + 3], s[i + 4], s[i + 5]); i += 6; }
      frameMats(); applyBones();
    },
  };
  return api;
}
