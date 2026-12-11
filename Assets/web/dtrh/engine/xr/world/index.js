/* ============================================================================
 * engine/xr/world/index.js - the Hole gets a body (VR wave 9, lane P).
 *
 * Headset tier only. engine/scene.js imports this module by dynamic import, and
 * only when the page is not hosted, runs in web mode (?host=web), resolved the
 * headset quality tier (Q.xr) and installed the session (engine/xr/session.js).
 * Inside the desktop app none of it is ever fetched.
 *
 * While a session presents it fills the bore with three families, each behind
 * its switch in engine/xr/switches.js (?off=ribs,dust,lure):
 *
 *   ribs  real opaque rings every 8 m, placed by the tube's own frame at depth
 *         (ribs.js), rising out of the wall far ahead and passing around you;
 *   dust  about 1,500 soft motes round the head from half a metre out to the
 *         wall, closing on you slower than the walls stream (dust.js), with the
 *         owner's option `near` (stream, drift, rush) cycled live;
 *   lure  a warm light breathing at the vanishing point (lure.js).
 *
 * Budget first: while the dust is on it replaces the engine/fx.js sparkles
 * (hidden through fx.setSparklesShown) and the shared/fog.js sprites are drawn
 * smaller (fog.setSizeScale); both come back exactly when the session ends or
 * when the dust family is switched off.
 *
 * Speed without acceleration, option `boost`: in the headset a sudden speed
 * change is an acceleration cue, so with `streak` (the default) the rig keeps
 * its speed through a pop's boost (director.setBoostAside) and the dust's
 * streaks lengthen for the boost's life instead; `rig` keeps today's behaviour.
 * No game number changes: the boost is still earned and decays as before, it
 * is only shown differently. Without the dust there is nothing to show it on,
 * so the boost then stays on the rig.
 *
 * Everything is built on xr 'start', drawn on 'frame' and freed on 'end'.
 * Nothing is allocated per frame. window.__dtrhVR.world carries a debug block
 * (switches, options, counts, draw calls and an on-demand estimate of the view
 * the transparent pixels cover) for the probes; it costs nothing until asked.
 * ==========================================================================*/

import * as THREE from 'three';
import { familyOff, option, optionValue, onOption } from '../switches.js';
import { XR_BUDGET } from '../../../shared/quality.js';
import { createRibs, RIBS } from './ribs.js';
import { createDust, DUST, NEAR_CHOICES, moteAt } from './dust.js';
import { createLure, LURE } from './lure.js';

export const BOOST_CHOICES = Object.freeze(['streak', 'rig']);
export const FAMILIES = Object.freeze(['ribs', 'dust', 'lure']);

// The fog sprites in the headset: half their size, and none wider than this many pixels of the eye buffer
// (shared/fog.js lets the nearest reach 420 px each, the plan's first suspect for fill).
export const FOG_HEADSET = Object.freeze({ sizeMult: 0.5, maxPx: 64 });

/** Speeds above this many units a second between two frames are a jump (a rebase, a fresh plunge), not travel. */
const JUMP_UPS = 150;

/**
 * Mount the headset world. deps = { xr, scene, layout, tunnel, fog, fx, nav, director, junctions, renderer }.
 * Returns { dispose, setPull(x, y, z, strength), parts() } (setPull: wave 10's hold pulls the dust in).
 */
export function mountWorld(deps) {
  const { xr, scene, layout, tunnel, fog, fx, nav, director, junctions, renderer } = deps || {};
  if (!xr || !scene || !layout || !tunnel) return { dispose() {}, setPull() {}, parts: () => null };
  const spectacle = (XR_BUDGET && XR_BUDGET.spectacle) || null;
  const ribsAhead = (spectacle && spectacle.ribs) || RIBS.ahead;
  const moteCount = (spectacle && spectacle.dust) || DUST.count;

  option('near', NEAR_CHOICES, 'stream');
  option('boost', BOOST_CHOICES, 'streak');

  let parts = null;              // { ribs, dust, lure, budget } while presenting
  let lastDepth = null, v = 0, clockT = 0;
  let inVein = false, span = null;
  const head = new THREE.Vector3();
  const handL = new THREE.Vector3(), handR = new THREE.Vector3();
  const dustState = { v: 0, speedScale: 1, boost: 0, head };
  const hideRib = (d) => inVein || (!!span && d >= span.lo && d <= span.hi);

  function applyBoost() {
    if (!director || typeof director.setBoostAside !== 'function') return;
    director.setBoostAside(!!(parts && parts.dust && optionValue('boost') === 'streak'));
  }

  function start() {
    if (parts) return;
    const uni = tunnel.material && tunnel.material.uniforms;
    const p = { ribs: null, dust: null, lure: null, budget: false };
    if (!familyOff('ribs')) {
      p.ribs = createRibs({ THREE, layout, uniforms: uni, ahead: ribsAhead });
      scene.add(p.ribs.mesh);
    }
    if (!familyOff('dust')) {
      p.dust = createDust({ THREE, uniforms: uni, count: moteCount, near: optionValue('near') || 'stream' });
      xr.rig.add(p.dust.mesh);
      // win the budget back before spending it
      if (fx && typeof fx.setSparklesShown === 'function') fx.setSparklesShown(false);
      if (fog && typeof fog.setSizeScale === 'function') fog.setSizeScale(FOG_HEADSET.sizeMult, FOG_HEADSET.maxPx);
      p.budget = true;
    }
    if (!familyOff('lure')) {
      p.lure = createLure({ THREE, layout, uniforms: uni });
      scene.add(p.lure.mesh);
    }
    parts = p;
    lastDepth = null; v = 0;
    applyBoost();
  }

  function end() {
    if (!parts) return;
    const p = parts;
    parts = null;
    for (const k of FAMILIES) if (p[k]) { try { p[k].dispose(); } catch (e) { /* freeing must not stop the rest */ } }
    if (p.budget) {
      if (fx && typeof fx.setSparklesShown === 'function') fx.setSparklesShown(true);
      if (fog && typeof fog.setSizeScale === 'function') fog.setSizeScale(1);
    }
    applyBoost();
  }

  function rigPoint(obj, out) {
    if (obj.parent === xr.rig) return out.copy(obj.position);
    obj.getWorldPosition(out);
    return xr.rig.worldToLocal(out);
  }

  function frame(dt) {
    if (!parts) return;
    const step = Math.max(0, Number(dt) || 0);
    clockT += step;
    const depth = nav ? nav.getDepth() : 0;
    inVein = !!(nav && nav.isInVein && nav.isInVein());
    span = junctions && junctions.getBlockedSpan ? junctions.getBlockedSpan() : null;
    // the speed the rig really travels: its depth change (speed scale and every time dilation in), a vein ride's own
    let vNow = v;
    if (inVein) vNow = (nav.getSpeed ? nav.getSpeed() : 0) * (xr.speedScale || 1);
    else if (lastDepth != null && step > 0) {
      const dd = depth - lastDepth;
      if (dd >= 0 && dd < JUMP_UPS * step) vNow = dd / step;
    }
    v += (vNow - v) * Math.min(1, step * 4);
    lastDepth = depth;

    if (parts.ribs) parts.ribs.update(depth, step, hideRib);
    if (parts.dust) {
      head.copy(xr.head.position);
      dustState.v = v;
      dustState.speedScale = xr.speedScale || 1;
      dustState.boost = (optionValue('boost') === 'streak' && director && director.getBoost) ? director.getBoost() : 0;
      parts.dust.update(step, dustState);
      const hands = xr.hands;
      if (hands) {
        const l = hands.left && hands.left.visible ? rigPoint(hands.left, handL) : null;
        const r = hands.right && hands.right.visible ? rigPoint(hands.right, handR) : null;
        parts.dust.setHands(l, r);
      }
    }
    if (parts.lure) {
      const ahead = depth + LURE.ahead;
      parts.lure.update(depth, step, clockT, inVein || (!!span && ahead >= span.lo - 4));
    }
  }

  const offs = [
    xr.on('start', start),
    xr.on('end', end),
    xr.on('frame', frame),
    onOption('near', (val) => { if (parts && parts.dust) parts.dust.setNear(val); }),
    onOption('boost', () => applyBoost()),
  ];
  if (xr.presenting) start();

  // ---- debug (probes): nothing here runs unless a probe calls it -----------------------
  function info() {
    const r = renderer && renderer.info && renderer.info.render;
    if (!r) return null;
    const eyes = xr.presenting ? 2 : 1;
    return { calls: r.calls, triangles: r.triangles, points: r.points, eyes,
      callsPerEye: r.calls / eyes, trianglesPerEye: r.triangles / eyes };
  }
  // Share of one eye's buffer (Quest 3 default, 1680 x 1760) that each transparent family covers right now,
  // counted as rasterised area (overlaps counted twice, as the GPU pays them). An estimate from positions and
  // sizes, not a GPU measurement.
  function coverage(eye = { w: 1680, h: 1760 }) {
    const cam = (renderer && renderer.xr && renderer.xr.isPresenting && renderer.xr.getCamera().cameras[0]) || deps.camera;
    if (!cam) return null;
    const P = cam.projectionMatrix.elements;
    const fpx = P[5] * eye.h / 2;              // pixels per unit of size at one unit of distance
    const area = eye.w * eye.h;
    const V = new THREE.Matrix4().copy(cam.matrixWorld).invert();
    const p = new THREE.Vector3(), q = new THREE.Vector3();
    const inView = (vp) => { q.copy(vp).applyMatrix4(cam.projectionMatrix); return vp.z < -0.05 && Math.abs(q.x) <= 1.05 && Math.abs(q.y) <= 1.05; };
    const out = {};
    // fog sprites: gl_PointSize = min(aSize * uSizeScale / z, uMaxPx) framebuffer pixels (twinkle averaged)
    if (fog && fog.mesh) {
      const g = fog.mesh.geometry, u = fog.mesh.material.uniforms;
      const pos = g.attributes.position.array, sz = g.attributes.aSize.array;
      const maxPx = u.uMaxPx ? u.uMaxPx.value : 420;
      let px = 0;
      for (let i = 0; i < sz.length; i++) {
        p.set(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]).applyMatrix4(V);
        if (!inView(p)) continue;
        const s = Math.min(sz[i] * u.uSizeScale.value / -p.z, maxPx);
        px += s * s;
      }
      out.fog = px / area;
    }
    // the fx sparkles (PointsMaterial, size attenuated by the renderer's height) when shown
    let sparkPx = 0;
    scene.traverse((o) => {
      if (!o.isPoints || o === (fog && fog.mesh) || !o.visible || !o.material || !o.material.isPointsMaterial) return;
      const a = o.geometry.attributes.position.array;
      const h = renderer && renderer.getSize ? renderer.getSize(new THREE.Vector2()).y : 720;
      const scale = h * 0.5 * (renderer && renderer.getPixelRatio ? renderer.getPixelRatio() : 1);
      for (let i = 0; i < a.length; i += 3) {
        p.set(a[i], a[i + 1], a[i + 2]).applyMatrix4(V);
        if (!inView(p)) continue;
        const s = o.material.size * scale / -p.z;
        sparkPx += s * s;
      }
    });
    out.sparkles = sparkPx / area;
    if (parts && parts.dust) {
      const d = parts.dust, U = d.uniforms;
      const seeds = d.mesh.geometry.attributes.aSeed.array, jit = d.mesh.geometry.attributes.aJit.array;
      const prm = { rMin: U.uR.value.x, rMax: U.uR.value.y, front: U.uLen.value.x, back: U.uLen.value.y,
        travel: U.uTravel.value, head: U.uHead.value, nearFloor: U.uNear.value, density: U.uDensity.value };
      d.mesh.updateMatrixWorld(true);
      let px = 0;
      const sd = [0, 0, 0, 0];
      for (let i = 0; i < d.count; i++) {
        sd[0] = seeds[i * 4]; sd[1] = seeds[i * 4 + 1]; sd[2] = seeds[i * 4 + 2]; sd[3] = seeds[i * 4 + 3];
        const m = moteAt(sd, prm);
        if (m.alpha * U.uAlpha.value < 0.003) continue;
        p.set(m.x, m.y, m.z).applyMatrix4(d.mesh.matrixWorld).applyMatrix4(V);
        if (!inView(p)) continue;
        const dist = p.length();
        const size = Math.max(U.uSize.value * jit[i * 2], dist * U.uMinAng.value);
        const w = 2 * size * fpx / dist;
        px += w * w * U.uStretch.value;
      }
      out.dust = px / area;
    }
    if (parts && parts.lure) {
      const U = parts.lure.uniforms;
      p.copy(U.uCenter.value).applyMatrix4(V);
      let px = 0;
      if (p.z < 0) for (const h of LURE.halos) { const w = 2 * h[0] * fpx / -p.z; px += w * w; }
      out.lure = px / area;
    }
    out.total = Object.values(out).reduce((a, b) => a + b, 0);
    for (const k of Object.keys(out)) out[k] = Math.round(out[k] * 10000) / 10000;
    return out;
  }
  const debug = {
    families: () => ({ ribs: !familyOff('ribs'), dust: !familyOff('dust'), lure: !familyOff('lure') }),
    options: () => ({ near: optionValue('near'), boost: optionValue('boost') }),
    stats: () => parts ? {
      ribs: parts.ribs ? parts.ribs.stats() : null,
      dust: parts.dust ? parts.dust.stats() : null,
      lure: parts.lure ? parts.lure.stats() : null,
      v: Math.round(v * 100) / 100, inVein, budget: parts.budget,
      head: [xr.head.position.x, xr.head.position.y, xr.head.position.z].map((c) => Math.round(c * 1000) / 1000),
      trianglesPerEye: (parts.ribs ? parts.ribs.trianglesPerEye : 0) + (parts.dust ? parts.dust.trianglesPerEye : 0)
        + (parts.lure ? parts.lure.trianglesPerEye : 0),
      callsPerEye: (parts.ribs ? 1 : 0) + (parts.dust ? 1 : 0) + (parts.lure ? 1 : 0),
    } : null,
    info, coverage,
  };
  try { if (typeof window !== 'undefined' && window.__dtrhVR) window.__dtrhVR.world = debug; } catch (e) { /* no page */ }

  function dispose() {
    end();
    for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
    offs.length = 0;
    try { if (typeof window !== 'undefined' && window.__dtrhVR && window.__dtrhVR.world === debug) delete window.__dtrhVR.world; } catch (e) { /* ignore */ }
  }

  return {
    dispose,
    setPull(x, y, z, strength) { if (parts && parts.dust) parts.dust.setPull(x, y, z, strength); },
    parts: () => parts,
    debug,
  };
}
