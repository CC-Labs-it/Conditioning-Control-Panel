/* ============================================================================
 * engine/xr/audio/space.js - sound in space for the headset (VR wave 9, lane S).
 *
 * While a session presents, the Web Audio listener follows xr.head every
 * frame, position and orientation, in RIG space: the fall moves the rig, so a
 * sound placed in rig space never streams past the ear because of the fall
 * (no doppler, no whoosh by speed), only because of the head and the thing
 * itself moving. place(node, where) routes an audio node through one of at
 * most SPACE.maxPanners PannerNodes (HRTF, inverse distance, reference 1 m);
 * when every panner is busy the QUIETEST voice is stolen first (it moves on to
 * equal-power stereo panning, so nothing is ever cut off), and a new voice
 * quieter than every placed one gets the equal-power panning itself.
 *
 * Levels: a placed voice keeps today's loudness at the moment it is placed.
 * Its panner applies the inverse distance law from 1 m, and a make-up gain in
 * front of it gives back exactly what the law takes at the distance the voice
 * starts from (capped at SPACE.makeupCap), so a pop at a bubble 2.4 m away is
 * as loud as the flat pop and only the head moving afterwards changes it. A
 * voice whose owner already fades it by distance (a video card, spawner.js)
 * is placed with rolloff 0: direction only.
 *
 * where: an Object3D (its world position, read each frame through the rig's
 * inverse), a plain { x, y, z } already in rig space, or a function(out) that
 * fills a rig-space point each frame (the whisper's path round the head).
 *
 * The family is `space` (engine/xr/switches.js; ?off=space keeps today's flat
 * stereo) and the option `hrtf` with `on` (HRTF panners) and `pan` (the same
 * panners with equal-power panning), because the HRTF cost on the Quest is
 * unverified: game/xrSound.js registers both and hands the choice to
 * setModel(). This file imports nothing; the context, the out node and the xr
 * contract are handed in, so node tests drive it with a fake AudioContext.
 * Nothing in the frame loop allocates.
 * ==========================================================================*/

export const SPACE = Object.freeze({
  maxPanners: 8,        // XR_BUDGET.spectacle.panners in the census lane's block; the HRTF soak plays all eight
  refDistanceM: 1,      // inverse distance law, full level inside 1 m (the whisper sits at 0.35 m)
  rolloff: 1,
  maxDistanceM: 60,
  makeupCap: 4,         // the most a make-up gain gives back (a source placed 7 m out or nearer is exact)
  rampMaxS: 0.1,        // a frame's parameter ramp never runs longer than this
  coneDeg: 360,         // omnidirectional sources
});

export const MODELS = Object.freeze({ on: 'HRTF', pan: 'equalpower' });

// ---- small affine helpers on three.js Matrix4.elements (column-major) ----------
/** out = inverse of the affine 4x4 m (rotation, uniform or no scale, translation). */
export function invertAffine(m, out) {
  const a = m[0], b = m[1], c = m[2], d = m[4], e = m[5], f = m[6], g = m[8], h = m[9], i = m[10];
  const det = a * (e * i - h * f) - d * (b * i - h * c) + g * (b * f - e * c);
  const k = Math.abs(det) > 1e-12 ? 1 / det : 0;
  const i00 = (e * i - h * f) * k, i01 = (g * f - d * i) * k, i02 = (d * h - g * e) * k;
  const i10 = (h * c - b * i) * k, i11 = (a * i - g * c) * k, i12 = (g * b - a * h) * k;
  const i20 = (b * f - e * c) * k, i21 = (d * c - a * f) * k, i22 = (a * e - d * b) * k;
  const tx = m[12], ty = m[13], tz = m[14];
  out[0] = i00; out[1] = i10; out[2] = i20; out[3] = 0;
  out[4] = i01; out[5] = i11; out[6] = i21; out[7] = 0;
  out[8] = i02; out[9] = i12; out[10] = i22; out[11] = 0;
  out[12] = -(i00 * tx + i01 * ty + i02 * tz);
  out[13] = -(i10 * tx + i11 * ty + i12 * tz);
  out[14] = -(i20 * tx + i21 * ty + i22 * tz);
  out[15] = 1;
  return out;
}
/** out = a * b (both column-major 4x4); out must not be a or b. */
export function mulAffine(a, b, out) {
  for (let col = 0; col < 4; col++) {
    for (let row = 0; row < 4; row++) {
      out[col * 4 + row] = a[row] * b[col * 4] + a[4 + row] * b[col * 4 + 1] + a[8 + row] * b[col * 4 + 2] + a[12 + row] * b[col * 4 + 3];
    }
  }
  return out;
}
/** The point (x, y, z) through m, into out { x, y, z }. */
export function applyPoint(m, x, y, z, out) {
  out.x = m[0] * x + m[4] * y + m[8] * z + m[12];
  out.y = m[1] * x + m[5] * y + m[9] * z + m[13];
  out.z = m[2] * x + m[6] * y + m[10] * z + m[14];
  return out;
}

const IDENT = Object.freeze([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);
const elementsOf = (o) => (o && o.matrixWorld && o.matrixWorld.elements) || IDENT;

/** The inverse distance law of a PannerNode (distanceModel 'inverse'). */
export function inverseGain(d, ref = SPACE.refDistanceM, rolloff = SPACE.rolloff) {
  if (!(rolloff > 0)) return 1;
  const dd = Math.max(ref, Number(d) || 0);
  return ref / (ref + rolloff * (dd - ref));
}
/** The make-up gain that keeps a voice at its flat level at distance d. */
export function makeupFor(d, rolloff = SPACE.rolloff, ref = SPACE.refDistanceM, cap = SPACE.makeupCap) {
  return Math.min(cap, 1 / inverseGain(d, ref, rolloff));
}

function setParam(param, v, end) {
  if (!param) return;
  if (typeof param.linearRampToValueAtTime === 'function' && end != null) {
    try { param.linearRampToValueAtTime(v, end); return; } catch (e) { /* fall through */ }
  }
  try { param.value = v; } catch (e) { /* ignore */ }
}
function setNow(param, v, t) {
  if (!param) return;
  try { if (typeof param.cancelScheduledValues === 'function') param.cancelScheduledValues(t); } catch (e) { /* ignore */ }
  try { if (typeof param.setValueAtTime === 'function') param.setValueAtTime(v, t); else param.value = v; }
  catch (e) { try { param.value = v; } catch (e2) { /* ignore */ } }
}

/**
 * createSpace({ ctx, out, xr, model? })
 * Returns { mount(), unmount(), frame(dt), place(node, where, opts), setModel(choice), pose, stats(), voices }.
 * place opts: { level (number | () => number, how loud the voice is now, for stealing), rolloff (default 1),
 *   endsWith (a source node whose 'ended' frees the voice), keep (on release and on unmount the node goes back
 *   to the out node, flat, instead of being left disconnected), kind (a tag for stats) }.
 * place() returns a handle { release(), placed, stereo } or null when the space is not mounted (the caller
 * then connects the node to the out node as it always did).
 */
export function createSpace({ ctx, out, xr, model = 'on' }) {
  const slots = [];        // { input: GainNode, panner: PannerNode, voice }
  const voices = [];       // live voices, placed or panned (an array: the frame loop walks it without an iterator)
  let mounted = false;
  let panModel = MODELS[model] || MODELS.on;
  const counts = { placed: 0, stolen: 0, stereo: 0, released: 0 };
  const rigInv = new Array(16).fill(0);
  const headInRig = new Array(16).fill(0);
  /** The head in rig space, refreshed every frame: position, forward, up and right (unit). */
  const pose = { x: 0, y: 0, z: 0, fx: 0, fy: 0, fz: -1, ux: 0, uy: 1, uz: 0, rx: 1, ry: 0, rz: 0 };
  const _p = { x: 0, y: 0, z: 0 };

  function refreshPose() {
    invertAffine(elementsOf(xr && xr.rig), rigInv);
    mulAffine(rigInv, elementsOf(xr && xr.head), headInRig);
    const m = headInRig;
    pose.x = m[12]; pose.y = m[13]; pose.z = m[14];
    let l = Math.hypot(m[8], m[9], m[10]) || 1;
    pose.fx = -m[8] / l; pose.fy = -m[9] / l; pose.fz = -m[10] / l;
    l = Math.hypot(m[4], m[5], m[6]) || 1;
    pose.ux = m[4] / l; pose.uy = m[5] / l; pose.uz = m[6] / l;
    l = Math.hypot(m[0], m[1], m[2]) || 1;
    pose.rx = m[0] / l; pose.ry = m[1] / l; pose.rz = m[2] / l;
  }

  /** where -> rig-space point in out (false when it cannot be read). */
  function rigPoint(where, outP) {
    if (!where) return false;
    if (typeof where === 'function') { try { return where(outP) !== false; } catch (e) { return false; } }
    if (where.matrixWorld && where.matrixWorld.elements) {
      const e = where.matrixWorld.elements;
      applyPoint(rigInv, e[12], e[13], e[14], outP);
      return true;
    }
    if (typeof where.x === 'number') { outP.x = where.x; outP.y = where.y || 0; outP.z = where.z || 0; return true; }
    return false;
  }

  function levelOf(v) {
    if (typeof v.level === 'function') { try { return Number(v.level()) || 0; } catch (e) { return 0; } }
    return Number(v.level) || 0;
  }

  function makePanner() {
    const p = ctx.createPanner();
    p.panningModel = panModel;
    p.distanceModel = 'inverse';
    p.refDistance = SPACE.refDistanceM;
    p.maxDistance = SPACE.maxDistanceM;
    p.rolloffFactor = SPACE.rolloff;
    p.coneInnerAngle = SPACE.coneDeg; p.coneOuterAngle = SPACE.coneDeg; p.coneOuterGain = 1;
    return p;
  }

  function mount() {
    if (mounted || !ctx) return;
    mounted = true;
    for (let i = 0; i < SPACE.maxPanners; i++) {
      const input = ctx.createGain();
      input.gain.value = 1;
      const panner = makePanner();
      input.connect(panner);
      panner.connect(out);
      slots.push({ input, panner, voice: null });
    }
    refreshPose();
    writeListener(null);
  }

  function writeListener(end) {
    const L = ctx && ctx.listener;
    if (!L) return;
    if (L.positionX) {
      setParam(L.positionX, pose.x, end); setParam(L.positionY, pose.y, end); setParam(L.positionZ, pose.z, end);
      setParam(L.forwardX, pose.fx, end); setParam(L.forwardY, pose.fy, end); setParam(L.forwardZ, pose.fz, end);
      setParam(L.upX, pose.ux, end); setParam(L.upY, pose.uy, end); setParam(L.upZ, pose.uz, end);
    } else {
      try { if (L.setPosition) L.setPosition(pose.x, pose.y, pose.z); } catch (e) { /* ignore */ }
      try { if (L.setOrientation) L.setOrientation(pose.fx, pose.fy, pose.fz, pose.ux, pose.uy, pose.uz); } catch (e) { /* ignore */ }
    }
  }

  function writePanner(panner, x, y, z, end) {
    if (panner.positionX) { setParam(panner.positionX, x, end); setParam(panner.positionY, y, end); setParam(panner.positionZ, z, end); }
    else { try { panner.setPosition(x, y, z); } catch (e) { /* ignore */ } }
  }
  function placePannerNow(panner, x, y, z) {
    const t = ctx.currentTime || 0;
    if (panner.positionX) { setNow(panner.positionX, x, t); setNow(panner.positionY, y, t); setNow(panner.positionZ, z, t); }
    else { try { panner.setPosition(x, y, z); } catch (e) { /* ignore */ } }
  }

  /** Equal-power pan of a rig-space point as heard from the head: -1 left .. 1 right. */
  function panOf(p) {
    const dx = p.x - pose.x, dy = p.y - pose.y, dz = p.z - pose.z;
    const len = Math.hypot(dx, dy, dz);
    if (len < 1e-4) return 0;
    const s = (dx * pose.rx + dy * pose.ry + dz * pose.rz) / len;
    return s < -1 ? -1 : s > 1 ? 1 : s;
  }

  function toStereo(v) {
    v.slot = null;
    let st = null;
    try { st = typeof ctx.createStereoPanner === 'function' ? ctx.createStereoPanner() : null; } catch (e) { st = null; }
    v.stereo = st;
    try {
      if (st) {
        if (rigPoint(v.where, _p)) st.pan.value = panOf(_p);
        v.node.connect(st); st.connect(out);
      } else {
        v.node.connect(out);   // no stereo panner at all: flat, as today
      }
    } catch (e) { /* ignore */ }
    counts.stereo++;
  }

  function toSlot(v, slot) {
    v.slot = slot;
    v.stereo = null;
    slot.voice = v;
    const has = rigPoint(v.where, _p);
    const d = has ? Math.hypot(_p.x - pose.x, _p.y - pose.y, _p.z - pose.z) : SPACE.refDistanceM;
    slot.panner.rolloffFactor = v.rolloff;
    const t = ctx.currentTime || 0;
    setNow(slot.input.gain, makeupFor(d, v.rolloff), t);
    if (has) placePannerNow(slot.panner, _p.x, _p.y, _p.z);
    try { v.node.connect(slot.input); } catch (e) { /* ignore */ }
  }

  function detach(v) {
    try {
      if (v.slot) v.node.disconnect(v.slot.input);
      else if (v.stereo) { v.node.disconnect(v.stereo); v.stereo.disconnect(); }
      else v.node.disconnect(out);
    } catch (e) { /* the owner may have disconnected it already */ }
    if (v.slot) { v.slot.voice = null; v.slot = null; }
    v.stereo = null;
  }

  function release(v, back) {
    if (!v || v.done) return;
    v.done = true;
    detach(v);
    const i = voices.indexOf(v);
    if (i >= 0) voices.splice(i, 1);
    counts.released++;
    if (back && !v.gone) { try { v.node.connect(out); } catch (e) { /* ignore */ } }
  }

  function place(node, where, opts = {}) {
    if (!mounted || !node) return null;
    const v = {
      node, where, level: opts.level == null ? 1 : opts.level,
      rolloff: opts.rolloff == null ? SPACE.rolloff : Math.max(0, Number(opts.rolloff) || 0),
      keep: !!opts.keep, kind: opts.kind || 'sound', slot: null, stereo: null, done: false, gone: false,
    };
    voices.push(v);
    counts.placed++;
    let slot = slots.find((s) => !s.voice) || null;
    if (!slot) {
      let q = null, ql = Infinity;
      for (const s of slots) { const l = levelOf(s.voice); if (l < ql) { ql = l; q = s; } }
      if (q && ql < levelOf(v)) {
        const old = q.voice;
        detach(old);
        toStereo(old);   // the stolen voice keeps sounding, panned
        counts.stolen++;
        slot = q;
      }
    }
    if (slot) toSlot(v, slot); else toStereo(v);
    const ender = opts.endsWith;
    if (ender && typeof ender.addEventListener === 'function') {
      ender.addEventListener('ended', () => { v.gone = !v.keep; release(v, v.keep); });
    }
    return {
      release(back = v.keep) { release(v, back); },
      /** The owner let the node go (it is disposed): free the voice without giving the node back. */
      drop() { v.gone = true; release(v, false); },
      get placed() { return !!v.slot; },
      get stereo() { return !v.slot && !v.done; },
      get done() { return v.done; },
      voice: v,
    };
  }

  function frame(dt) {
    if (!mounted) return;
    refreshPose();
    const t = ctx.currentTime || 0;
    const end = t + Math.min(SPACE.rampMaxS, Math.max(0, Number(dt) || 0));
    writeListener(end);
    for (let i = 0; i < voices.length; i++) {
      const v = voices[i];
      if (!rigPoint(v.where, _p)) continue;
      if (v.slot) writePanner(v.slot.panner, _p.x, _p.y, _p.z, end);
      else if (v.stereo) setParam(v.stereo.pan, panOf(_p), end);
    }
  }

  function setModel(choice) {
    panModel = MODELS[choice] || MODELS.on;
    for (const s of slots) { try { s.panner.panningModel = panModel; } catch (e) { /* ignore */ } }
    return panModel;
  }

  function unmount() {
    if (!mounted) return;
    for (const v of voices.slice()) release(v, v.keep || !v.gone);
    for (const s of slots) {
      try { s.input.disconnect(); } catch (e) { /* ignore */ }
      try { s.panner.disconnect(); } catch (e) { /* ignore */ }
    }
    slots.length = 0;
    // the listener back at the origin looking down -Z, as the flat page had it (only panners hear it)
    pose.x = pose.y = pose.z = 0; pose.fx = 0; pose.fy = 0; pose.fz = -1; pose.ux = 0; pose.uy = 1; pose.uz = 0;
    pose.rx = 1; pose.ry = 0; pose.rz = 0;
    const L = ctx && ctx.listener;
    if (L && L.positionX) {
      const t = ctx.currentTime || 0;
      for (const [k, val] of [['positionX', 0], ['positionY', 0], ['positionZ', 0], ['forwardX', 0], ['forwardY', 0], ['forwardZ', -1], ['upX', 0], ['upY', 1], ['upZ', 0]]) setNow(L[k], val, t);
    } else writeListener(null);
    mounted = false;
  }

  function stats() {
    let busy = 0, stereo = 0;
    for (const s of slots) if (s.voice) busy++;
    for (const v of voices) if (!v.slot && !v.done) stereo++;
    // busy / stereo: voices now; placed / stolen / stereoed / released: totals since the space was made
    return { mounted, panners: slots.length, busy, stereo, model: panModel, placed: counts.placed, stolen: counts.stolen, stereoed: counts.stereo, released: counts.released };
  }

  return { mount, unmount, frame, place, setModel, stats, pose, get voices() { return voices; }, get mounted() { return mounted; },
    rigPoint: (where, o) => (rigPoint(where, o) ? o : null) };
}
