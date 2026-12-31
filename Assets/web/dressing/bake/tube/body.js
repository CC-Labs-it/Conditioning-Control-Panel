// Lane TUBE: a small body layer for the tube performances, applied AFTER LIFE each frame and taken off again after
// the frame is drawn (tube.js restores the bones and morphs), so LIFE never sees it and nothing drifts.
//
// Everything is given in the MODEL frame, the same convention LIFE uses: +X her left, +Y up, +Z forward.
//   rotation vectors in degrees: x + = a bone that points up tips forward (chin down), y + = turns to her left,
//   z + = top of an upright bone goes to her right / a hanging bone swings toward her left.
// Helpers a performance gets in body(t, k):
//   k.head(p, y, r)            neck and head, LIFE's split (0.3, 0.25, 0.45)
//   k.spine(p, y, r)           spread over spine_01..05 (the head gives most of it back, as LIFE does)
//   k.shoulders(up, fwd, side) clavicles, LIFE's convention (side + lifts her left shoulder)
//   k.pelvis(dx, dy, dz)       move the pelvis in metres (model frame); with planted feet the knees take it up
//   k.hips(p, y, r)            turn the pelvis (degrees)
//   k.plant(v)                 1 = feet stay where they were (two-bone leg IK), 0 = feet follow the pelvis (a hop)
//   k.knees(deg)               extra knee bend while not planted (tuck in the air)
//   k.arm(side, pose, w)       side 'l' or 'r'; pose { up: [x,y,z], fore: [x,y,z], wrist: [p,y,r] } directions of the
//                              upper arm and forearm in the model frame, written for her LEFT arm (x is mirrored for
//                              the right); w blends from the current arm (0) to the pose (1)
//   k.rot(bone, x, y, z)       any bone, degrees
//   k.morph(name, v)           add to a morph; k.blink(v) closes both eyes from wherever the lids are
//   k.jaw(gain)                multiplies the jaw LIFE set this frame (talk clips read better at tube size)
//   k.hand(side, open)         fingers toward the bind pose (an open hand), 0..1

const DEG = Math.PI / 180;

export function createBody({ THREE, model, bones, getMorph, setMorph, bindQ = new Map() }) {
  const B = (n) => bones[n] || null;
  const spineNames = ['spine_01', 'spine_02', 'spine_03', 'spine_04', 'spine_05'].filter((n) => B(n));
  const neckNames = ['neck_01', 'neck_02', 'head'].filter((n) => B(n));
  const modelQ = new THREE.Quaternion();
  const tq = new THREE.Quaternion(), tq2 = new THREE.Quaternion(), tv = new THREE.Vector3(), tv2 = new THREE.Vector3();

  let rot, morphAdd, pelvisMove, hipsRot, plant, knee, arms, blinkV, jawGain, hands, damps;
  // round E: the rest pose's local quaternions (tube.js hands them over once the rest pose exists), for k.damp
  let restQ = null;
  function reset() {
    rot = new Map(); morphAdd = new Map(); pelvisMove = [0, 0, 0]; hipsRot = [0, 0, 0]; plant = 1; knee = 0;
    arms = []; blinkV = 0; jawGain = 1; hands = { l: 0, r: 0 }; damps = [];
  }
  reset();
  const addRot = (name, x, y, z) => {
    const b = B(name); if (!b) return;
    let v = rot.get(b); if (!v) rot.set(b, (v = [0, 0, 0]));
    v[0] += x; v[1] += y; v[2] += z;
  };
  const k = {
    rot: addRot,
    head(p, y, r) { const w = neckNames.length === 3 ? [0.3, 0.25, 0.45] : neckNames.map(() => 1 / neckNames.length); neckNames.forEach((n, i) => addRot(n, p * w[i], y * w[i], r * w[i])); },
    spine(p, y, r) {
      const w = [0.12, 0.18, 0.22, 0.24, 0.24].slice(0, spineNames.length); const s = w.reduce((a, b) => a + b, 0) || 1;
      spineNames.forEach((n, i) => addRot(n, p * w[i] / s, y * w[i] / s, r * w[i] / s));
      k.head(-p * 0.6, -y * 0.7, -r * 0.75); // the head keeps facing the viewer, as LIFE does
    },
    shoulders(up, fwd = 0, side = 0) { addRot('clavicle_l', 0, -fwd, up + side); addRot('clavicle_r', 0, fwd, -(up - side)); },
    pelvis(dx, dy, dz) { pelvisMove[0] += dx; pelvisMove[1] += dy; pelvisMove[2] += dz; },
    hips(p, y, r) { hipsRot[0] += p; hipsRot[1] += y; hipsRot[2] += r; },
    plant(v) { plant = v; },
    knees(d) { knee += d; },
    arm(side, pose, w = 1) { if (w > 1e-4) arms.push({ side, pose, w: Math.min(1, w) }); },
    morph(name, v) { if (v) morphAdd.set(name, (morphAdd.get(name) || 0) + v); },
    blink(v) { blinkV = Math.max(blinkV, v); },
    jaw(g) { jawGain *= g; },
    hand(side, open) { hands[side] = Math.max(hands[side], Math.min(1, open)); },
    // keep only the share s (0..1) of what the clip turned these bones away from the rest pose (round E: a smaller
    // head turn); runs before the rotations above, so a k.head() added in the same frame comes on top
    damp(names, s) { if (s < 1 - 1e-6) damps.push({ names, s: Math.max(0, s) }); },
  };

  // rotation vector (model frame, degrees) -> premultiplied onto the bone's local quaternion
  function applyRot(b, v) {
    const ang = Math.hypot(v[0], v[1], v[2]) * DEG;
    if (ang < 1e-7) return;
    tv.set(v[0], v[1], v[2]).normalize().applyQuaternion(modelQ);
    if (b.parent) { b.parent.getWorldQuaternion(tq2); tv.applyQuaternion(tq2.invert()); }
    tq.setFromAxisAngle(tv.normalize(), ang);
    b.quaternion.premultiply(tq);
  }
  // set a bone's world quaternion
  function setWorldQ(b, qw) {
    if (b.parent) { b.parent.getWorldQuaternion(tq2); b.quaternion.copy(tq2.invert().multiply(qw)); }
    else b.quaternion.copy(qw);
  }
  const wpos = (b, out = new THREE.Vector3()) => b.getWorldPosition(out);
  const wquat = (b, out = new THREE.Quaternion()) => b.getWorldQuaternion(out);
  const toWorldDir = (x, y, z) => new THREE.Vector3(x, y, z).normalize().applyQuaternion(modelQ);

  // rotation taking the frame (d0, a0) onto (d1, a1); d = bone direction, a = hinge axis (both unit, roughly orthogonal)
  function frameRot(d0, a0, d1, a1) {
    const m0 = new THREE.Matrix4(), m1 = new THREE.Matrix4();
    const o0 = a0.clone().sub(d0.clone().multiplyScalar(a0.dot(d0))).normalize(), c0 = new THREE.Vector3().crossVectors(d0, o0);
    const o1 = a1.clone().sub(d1.clone().multiplyScalar(a1.dot(d1))).normalize(), c1 = new THREE.Vector3().crossVectors(d1, o1);
    m0.makeBasis(d0, o0, c0); m1.makeBasis(d1, o1, c1);
    const q0 = new THREE.Quaternion().setFromRotationMatrix(m0), q1 = new THREE.Quaternion().setFromRotationMatrix(m1);
    return q1.multiply(q0.invert());
  }

  function solveArm({ side, pose, w }) {
    const ua = B('upperarm_' + side), la = B('lowerarm_' + side), hand = B('hand_' + side);
    if (!ua || !la || !hand) return;
    const sx = side === 'l' ? 1 : -1;
    model.updateMatrixWorld(true);
    const pS = wpos(ua), pE = wpos(la), pH = wpos(hand);
    const d0 = pE.clone().sub(pS).normalize(), f0 = pH.clone().sub(pE).normalize();
    // hinge axis of the elbow as the current pose has it (forearm bends toward the palm); a nearly straight arm
    // falls back to the model's sideways axis turned with the arm
    let a0 = new THREE.Vector3().crossVectors(d0, f0);
    if (a0.lengthSq() < 1e-4) a0 = toWorldDir(1, 0, 0); else a0.normalize();
    const d1 = toWorldDir(sx * pose.up[0], pose.up[1], pose.up[2]);
    const f1 = toWorldDir(sx * pose.fore[0], pose.fore[1], pose.fore[2]);
    let a1 = new THREE.Vector3().crossVectors(d1, f1);
    if (a1.lengthSq() < 1e-4) a1 = a0.clone(); else a1.normalize();
    // keep the hinge on the same side it was (no flipped elbows)
    const full = frameRot(d0, a0, d1, a1);
    const qUA = new THREE.Quaternion().slerp(full, w);
    const quaW = wquat(ua), qlaW = wquat(la), qhW = wquat(hand);
    setWorldQ(ua, qUA.clone().multiply(quaW));
    model.updateMatrixWorld(true);
    // forearm: after the upper arm moved, rotate it so its direction blends toward f1 about the hinge
    const pE2 = wpos(la), pH2 = wpos(hand);
    const fNow = pH2.clone().sub(pE2).normalize();
    const dNow = pE2.clone().sub(wpos(ua)).normalize();
    let aNow = new THREE.Vector3().crossVectors(dNow, fNow);
    if (aNow.lengthSq() < 1e-4) aNow = a1.clone(); else aNow.normalize();
    // target forearm direction blended in the elbow plane: angle between dNow and the target
    const fT = fNow.clone().lerp(f1, w).normalize();
    let aT = new THREE.Vector3().crossVectors(dNow, fT);
    if (aT.lengthSq() < 1e-4) aT = aNow.clone(); else aT.normalize();
    const qF = frameRot(fNow, aNow, fT, aT);
    const qlaNow = wquat(la);
    setWorldQ(la, qF.clone().multiply(qlaNow));
    model.updateMatrixWorld(true);
    // hand rides with the forearm, plus an optional wrist turn
    if (pose.wrist) {
      const [p, y, r] = pose.wrist;
      const v = [p * w, sx * y * w, sx * r * w];
      applyRot(hand, v);
    }
    void qlaW; void qhW;
  }

  // two-bone leg IK: bring the foot back to where it was before the pelvis moved (amount 1) or leave it where the
  // pelvis took it (amount 0).
  // avfix-1215 (lane TUBELEG): the knee is a hinge, the same solve as the refit tool's leg_hinge_solve. Her calf bends
  // about its own local Z (forward = a negative turn from the rest pose), solved in closed form, never past straight and
  // at most 150 degrees; then the whole leg is aimed at the target by the smallest turn at the hip, and the foot keeps
  // its world rotation (or blends toward footQ). The old solve turned the calf onto the target with a free swing, which
  // tipped a pinned knee up to 22 degrees sideways with a 12 degree shin twist (the surprise act's right knee).
  // fwd (the old knee pole) is no longer needed: the knee points where the clip's thigh points it.
  const KNEE_MAX_BEND = 150 * DEG;
  const hingeQ = new THREE.Quaternion(), zAxis = new THREE.Vector3(0, 0, 1);
  function solveLeg(side, footTarget, footQ, fwd, amount) {
    const th = B('thigh_' + side), ca = B('calf_' + side), ft = B('foot_' + side);
    if (!th || !ca || !ft) return;
    model.updateMatrixWorld(true);
    const H = wpos(th), footW = wquat(ft);
    const T = wpos(ft).lerp(footTarget, amount);
    // the calf at its rest turn: knee, ankle and hinge axis in the world
    const rest = (bindQ.get(ca) || ca.quaternion).clone();
    ca.quaternion.copy(rest);
    model.updateMatrixWorld(true);
    const K = wpos(ca), t1 = K.clone().sub(H), t2 = wpos(ft).sub(K);
    const z = zAxis.clone().applyQuaternion(wquat(ca)).normalize();
    // |ankle - hip|^2 = |t1|^2 + |t2|^2 + 2 (A cos phi + B sin phi + z.t1 z.t2) for a turn phi about z
    const zt = z.dot(t1) * z.dot(t2);
    const A = t1.dot(t2) - zt, Bs = t1.dot(new THREE.Vector3().crossVectors(z, t2));
    const v = T.clone().sub(H), d = v.length();
    const C = (d * d - t1.lengthSq() - t2.lengthSq()) / 2 - zt;
    const Rm = Math.hypot(A, Bs), alpha = Math.atan2(Bs, A);   // alpha: the turn with the longest reach (leg straight)
    const straight = Math.min(alpha, 0);
    let phi = straight;
    if (Rm > 1e-9 && C < Rm) phi = Math.min(straight, alpha - Math.acos(Math.max(-1, C / Rm)));   // the forward root
    phi = Math.max(phi, -KNEE_MAX_BEND);
    ca.quaternion.copy(rest).multiply(hingeQ.setFromAxisAngle(zAxis, phi));
    model.updateMatrixWorld(true);
    // thigh: the smallest turn that aims the leg at the target
    const a = wpos(ft).sub(H);
    if (d > 1e-6 && a.lengthSq() > 1e-12) {
      const qs = new THREE.Quaternion().setFromUnitVectors(a.normalize(), v.clone().normalize());
      setWorldQ(th, qs.multiply(wquat(th)));
      model.updateMatrixWorld(true);
    }
    // the foot keeps its world rotation, blended toward footQ when planted
    setWorldQ(ft, footQ && amount > 0 ? footW.clone().slerp(footQ, amount) : footW);
    void fwd;
  }

  // fingers toward the bind pose (open hand); open 0..1
  const fingerBones = { l: [], r: [] };
  for (const s of ['l', 'r']) for (const f of ['thumb', 'index', 'middle', 'ring', 'pinky']) for (let j = 1; j <= 3; j++) { const b = B(`${f}_0${j}_${s}`); if (b) fingerBones[s].push(b); }

  // run a performance's body(t, k) and put the result on the skeleton (after LIFE, before the draw)
  // pin (round 2): { amount 0..1, feet: { l: { p, q }, r: { p, q } } } world targets; the feet are put back on that
  // spot with the leg IK every frame, so every clip stands on the same footprint whatever the mocap pelvis does
  function apply(fn, t, pin = null) {
    reset();
    if (fn) fn(t, k);
    model.updateMatrixWorld(true);
    model.getWorldQuaternion(modelQ);
    const pelvis = B('pelvis');
    const feet = ['l', 'r'].map((s) => {
      const f = B('foot_' + s), ball = B('ball_' + s);
      if (!f) return null;
      const p = wpos(f);
      const fwd = ball ? wpos(ball).sub(p) : toWorldDir(0, 0, 1);
      fwd.y = 0;
      // toes point a little out: lean the knee pole toward the body's forward so bent knees go over the feet, not out
      if (fwd.lengthSq() > 1e-8) fwd.normalize().add(toWorldDir(0, 0, 1).multiplyScalar(2.5));
      return { s, p, q: wquat(f), fwd: fwd.lengthSq() > 1e-8 ? fwd.normalize() : toWorldDir(0, 0, 1) };
    }).filter(Boolean);
    const moved = pelvis && (pelvisMove.some((v) => Math.abs(v) > 1e-6) || hipsRot.some((v) => Math.abs(v) > 1e-6));
    if (pelvis && pelvisMove.some((v) => Math.abs(v) > 1e-6)) {
      const wp = wpos(pelvis);
      wp.add(new THREE.Vector3(...pelvisMove).applyQuaternion(modelQ));
      if (pelvis.parent) pelvis.parent.worldToLocal(wp);
      pelvis.position.copy(wp);
    }
    if (pelvis && hipsRot.some((v) => Math.abs(v) > 1e-6)) applyRot(pelvis, hipsRot);
    if (restQ) for (const d of damps) for (const n of d.names) {
      const b = B(n), q0 = b && restQ.get(b);
      if (q0) b.quaternion.copy(tq.copy(q0).slerp(b.quaternion, d.s));
    }
    for (const [b, v] of rot) applyRot(b, v);
    model.updateMatrixWorld(true);
    for (const a of arms) solveArm(a);
    for (const s of ['l', 'r']) if (hands[s] > 0) for (const b of fingerBones[s]) { const q0 = bindQ.get(b); if (q0) b.quaternion.slerp(q0, hands[s]); }
    if (knee) for (const s of ['l', 'r']) {
      // a tuck: thigh forward, calf back by twice as much
      const th = B('thigh_' + s), ca = B('calf_' + s);
      if (th) applyRot(th, [-knee, 0, 0]);
      if (ca) applyRot(ca, [2 * knee, 0, 0]);
    }
    if (moved || knee) {
      for (const f of feet) solveLeg(f.s, f.p, f.q, f.fwd, plant);
    }
    if (pin && pin.amount > 0) {
      // set2: the feet back on the rest footprint (set1's leg hop was its knee pole switching on and off; since
      // avfix-1215 the knee bends about its own hinge and points where the clip's thigh points it, so no pole is used).
      // A pin below 1 blends the solved leg with the mocap's, so it never snaps.
      // a leg cannot reach its spot when the mocap lifts the hips above the straight leg (she rises a little in a
      // wave): lower the pelvis by what is missing, so the foot stays down instead of hanging in the air
      const pv = B('pelvis');
      for (let it = 0; it < 3 && pv; it++) {
        model.updateMatrixWorld(true);
        let miss = 0;
        for (const s of ['l', 'r']) {
          const g = pin.feet[s], th = B('thigh_' + s), ca = B('calf_' + s), ft = B('foot_' + s);
          if (!g || !th || !ca || !ft) continue;
          const H = wpos(th), reach = 0.997 * (wpos(ca).distanceTo(H) + wpos(ft).distanceTo(wpos(ca)));
          miss = Math.max(miss, H.distanceTo(g.p) - reach);
        }
        if (miss <= 1e-5) break;
        const wp = wpos(pv); wp.y -= miss * pin.amount;
        if (pv.parent) pv.parent.worldToLocal(wp);
        pv.position.copy(wp);
      }
      model.updateMatrixWorld(true);
      for (const f of feet) {
        const g = pin.feet[f.s]; if (!g) continue;
        // pin.toes (round 3, a look on heels): the toe joint is held too, because a pump's sole is rigid and the mocap's
        // toe bend pushed the shoe tip through the floor
        const chain = ['thigh_', 'calf_', 'foot_', ...(pin.toes ? ['ball_'] : [])].map((n) => B(n + f.s));
        const before = chain.map((b) => b && b.quaternion.clone());
        solveLeg(f.s, g.p, g.q, g.pole, 1);
        if (pin.toes && g.ballQ && chain[3]) { model.updateMatrixWorld(true); setWorldQ(chain[3], g.ballQ.clone()); }
        if (pin.amount < 1) chain.forEach((b, i) => { if (b) b.quaternion.copy(before[i].slerp(b.quaternion.clone(), pin.amount)); });
      }
      model.updateMatrixWorld(true);
    }
    // morphs
    for (const [n, v] of morphAdd) { const cur = getMorph(n) || 0; setMorph(n, Math.max(0, Math.min(1, cur + v))); }
    if (jawGain !== 1) { const j = getMorph('jawOpen') || 0; setMorph('jawOpen', Math.min(1, j * jawGain)); }
    if (blinkV > 0) {
      for (const n of ['eyeBlinkLeft', 'eyeBlinkRight']) { const c = getMorph(n) || 0; setMorph(n, c + (1 - c) * blinkV); }
      // the look shapes pull the lids too; ease them under a blink, as LIFE does
      for (const n of ['eyeLookUpLeft', 'eyeLookUpRight', 'eyeLookDownLeft', 'eyeLookDownRight', 'eyeWideLeft', 'eyeWideRight']) {
        const c = getMorph(n) || 0; if (c) setMorph(n, c * (1 - 0.75 * blinkV));
      }
      for (const n of ['eyeSquintLeft', 'eyeSquintRight']) { const c = getMorph(n) || 0; setMorph(n, Math.min(1, c + 0.12 * blinkV)); }
    }
    model.updateMatrixWorld(true);
  }

  // world position and rotation of both feet as the skeleton stands now (the pin targets)
  function footprint() {
    model.updateMatrixWorld(true);
    const out = {};
    for (const s of ['l', 'r']) {
      const f = B('foot_' + s), th = B('thigh_' + s), ca = B('calf_' + s);
      if (!f || !th || !ca) continue;
      // the knee's bend direction in this pose: the knee pole for the pinned leg
      const H = wpos(th), K = wpos(ca), A = wpos(f), u = A.clone().sub(H).normalize(), kh = K.clone().sub(H);
      const bend = kh.sub(u.clone().multiplyScalar(kh.dot(u)));
      const pole = bend.length() > 1e-4 ? bend.normalize() : toWorldDir(0, 0, 1);
      const ball = B('ball_' + s);
      out[s] = { p: A, q: wquat(f), ballQ: ball ? wquat(ball) : null, pole, reach: +(A.distanceTo(H) / (K.distanceTo(H) + A.distanceTo(K))).toFixed(4) };
    }
    return out;
  }
  const setRest = (map) => { restQ = map; };
  return { apply, k, footprint, setRest };
}
