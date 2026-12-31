/* render/post.js - RenderPipeline (r183+ name for PostProcessing): scene pass, the item screen effect
 * (render/screenfx.js, CONTRACT-B1), bloom at the tier's resolution, then one tiny composite: edge tint,
 * vignette, rescue white fade, finish swell.
 * Bloom reads the raw scene and is added AFTER the screen effect, so rails and the racing line glow
 * through every effect (never fully blind). Every number that moves here comes from FxState, which
 * already asked photosafe and Gentle; fx.screen (fx/effects.js) drives the screen effect.
 * Polish 2 (perf): MSAA lives on the scene pass only (Q.antialias, 4 samples); the canvas gets the one
 * composite quad and needs none. compileAsync() builds the scene pass pipelines for its own target.
 * HIT CAM (render/hitCam.js): the inset picture is its own small render target (`inset.target`, linear HDR like
 * the scene pass), laid over the finished frame in this same composite quad as a rotated rect in CSS px
 * (screenUV is top-left origin on both backends, and three flips render target uvs on WebGL2, so one law
 * serves WebGPU and WebGL2). setInset(null) turns it off; the tone map then runs over both alike.
 */
import { RenderPipeline, Color, RenderTarget, HalfFloatType, LinearFilter, Vector2, Vector4 } from 'three/webgpu';
import { pass, uniform, screenUV, smoothstep, mix, vec2, vec3, vec4, clamp, texture, step, abs, float, Fn, If } from 'three/tsl';
import { bloom } from 'three/addons/tsl/display/BloomNode.js';
import { LOOK } from './look.js';
import { Q } from './quality.js';
import { DEVICE } from './deviceClass.js';

// the SCREENFX lane's module; a missing or broken one leaves the plain scene (the race still runs)
const screenMod = await import('./screenfx.js').catch((e) => { console.warn('[glassroad/post] no screenfx: ' + (e && e.message)); return null; });
// the boost speed rim (render/boostRim.js): the same optional boundary, a missing module leaves no rim
const rimMod = await import('./boostRim.js').catch((e) => { console.warn('[glassroad/post] no boost rim: ' + (e && e.message)); return null; });

const rgb = (hex) => { const c = new Color(hex); return vec3(c.r, c.g, c.b); };
const NONE = Object.freeze({ kind: 'none', t: 0, durS: 0, k: 0, strength: 0, prevKind: 'none', prevK: 0,
  params: Object.freeze({ gentle: false, corner: false, dimOnly: false, blurMul: 1, flicker: false, cover: 0, seed: 0, by: -1 }) });

export function createPost(three, scene, camera, opts = null) {
  const pipe = new RenderPipeline(three);
  let webPicturesActive = opts?.webPicturesActive !== false;
  const u = { strength: uniform(LOOK.bloomStrength), aberration: uniform(0), white: uniform(0), flash: uniform(0), edge: uniform(0), side: uniform(0), submerged: uniform(0), webPictures: uniform(webPicturesActive ? 1 : 0), speedBlur: uniform(0) };
  const fallbackSamples = Q.antialias && !three?.backend?.compatibilityMode && !three?.shmCompositor && !DEVICE.shmCompositor && Q.name !== 'phone' ? 4 : 0;
  const rawSamples = Number.isFinite(opts?.samples) ? opts.samples : Number.isFinite(three?.msaaSamples) ? three.msaaSamples : fallbackSamples;
  const samples = three?.backend?.compatibilityMode ? 0 : rawSamples;
  const scenePass = pass(scene, camera, { samples: samples });
  const col = scenePass.getTextureNode('output');
  let screen = null;
  try { screen = screenMod ? screenMod.createScreenFx(three) : null; } catch (e) { console.warn('[glassroad/post] screenfx failed: ' + (e && e.message)); }
  // feel wave: trauma chromatic aberration (fx.aberrationPx, 0 at rest and under Gentle) and
  // speed wave: edge blur (fx.speedBlur, 0 at rest, under Motion off and on the phone tier);
  // col is sampled unconditionally in uniform control flow before any If() branch so col.a is always valid.
  const base = Fn(() => {
    const c0 = vec4(col).toVar();
    const out = (screen ? screen.node(col) : c0.rgb).toVar();
    If(u.aberration.greaterThan(0.001), () => {
      const abUv = screenUV.sub(0.5).mul(u.aberration);
      out.addAssign(vec3(col.sample(screenUV.add(abUv)).r.sub(c0.r), 0, col.sample(screenUV.sub(abUv)).b.sub(c0.b)));
    });
    if (Q.name !== 'phone') {
      If(u.speedBlur.greaterThan(0.001), () => {
        const rd = screenUV.sub(0.5), rw = smoothstep(LOOK.speedBlurIn, 1, rd.length().mul(Math.SQRT2)).mul(u.speedBlur).mul(LOOK.speedBlurUv);
        const tap = (k) => col.sample(screenUV.sub(rd.mul(rw.mul(k)))).rgb;
        out.addAssign(tap(0.25).add(tap(0.5)).add(tap(0.75)).add(tap(1)).mul(0.25).sub(c0.rgb));
      });
    }
    return vec4(out, c0.a);
  })();
  let rim = null;
  try { rim = rimMod ? rimMod.createBoostRim() : null; } catch (e) { console.warn('[glassroad/post] boost rim failed: ' + (e && e.message)); }
  let bloomNode = null, builtBloom = null;
  // the hit cam inset: centre and half size in CSS px (rect), rotation (cos, sin), the CSS view size
  const insetTarget = new RenderTarget(2, 2, { type: HalfFloatType, depthBuffer: true, generateMipmaps: false, minFilter: LinearFilter, magFilter: LinearFilter });
  insetTarget.texture.name = 'hit-cam-inset';
  const iu = { on: uniform(0), rect: uniform(new Vector4(0, 0, 1, 1)), rot: uniform(new Vector2(1, 0)), view: uniform(new Vector2(1, 1)) };
  /** The hit cam picture over `out`; `inside` is 1 on the inset (it stays opaque over web picture windows). */
  function insetOver(out) {
    const res = Fn(() => {
      const rgbOut = vec3(out).toVar();
      const inside = float(0).toVar();
      If(iu.on.greaterThan(0.5), () => {
        const p = screenUV.mul(iu.view).sub(iu.rect.xy);
        const l = vec2(p.x.mul(iu.rot.x).add(p.y.mul(iu.rot.y)), p.y.mul(iu.rot.x).sub(p.x.mul(iu.rot.y)));
        const hit = step(abs(l.x), iu.rect.z).mul(step(abs(l.y), iu.rect.w));
        inside.assign(hit);
        const pic = texture(insetTarget.texture, l.div(iu.rect.zw.mul(2)).add(0.5)).rgb;
        rgbOut.assign(mix(rgbOut, pic, hit));
      });
      return vec4(rgbOut, inside);
    })();
    return { rgb: res.xyz, inside: res.w };
  }

  function build() {
    if (bloomNode) { bloomNode.dispose(); bloomNode = null; }
    let out = base.rgb;
    if (Q.bloom) {
      bloomNode = bloom(col, u.strength, LOOK.bloomRadius, LOOK.bloomThreshold);
      bloomNode.setResolutionScale(Q.bloomScale);
      const nativeUpdateBefore = bloomNode.updateBefore.bind(bloomNode);
      bloomNode.updateBefore = (frame) => {
        if (u.strength.value <= 0.001) return;
        nativeUpdateBefore(frame);
      };
      const baseOut = out;
      out = Fn(() => {
        const res = vec3(baseOut).toVar();
        If(u.strength.greaterThan(0.001), () => {
          res.addAssign(bloomNode.rgb.mul(screen ? screen.bloomGate() : 1));
        });
        return res;
      })();
    }
    const vig = smoothstep(LOOK.vignetteIn, LOOK.vignetteOut, screenUV.sub(0.5).length().mul(Math.SQRT2));
    const sideW = clamp(screenUV.x.sub(0.5).mul(u.side).mul(2).add(1), 0, 1);
    out = mix(out, rgb(LOOK.edgeTint), vig.mul(u.edge).mul(sideW).mul(0.6));
    out = out.mul(vig.mul(LOOK.vignetteDark).oneMinus());
    out = mix(out, vec3(1, 1, 1), u.white).add(rgb(LOOK.flashTint).mul(u.flash));
    // A steady coolant tint eases with depth; no strobe, blur or loss of the driving corridor.
    out = mix(out, out.mul(vec3(0.48, 0.82, 1.02)).add(vec3(0.006, 0.035, 0.055)), u.submerged.mul(0.8));
    // boost speed rim (render/boostRim.js): screen-space edges only, under the hit cam inset (the inset stays clean)
    if (rim) out = rim.apply(out);
    const inset = insetOver(out);
    out = inset.rgb;
    // Only display-only world screens write zero alpha. Their DOM pictures sit
    // behind the canvas, so the scene's normal depth test supplies occlusion.
    // Fullscreen effects close those windows instead of letting pictures escape; the hit cam inset is opaque.
    const alpha = mix(mix(1, base.a, u.webPictures), 1, inset.inside);
    pipe.outputNode = vec4(out.mul(alpha), alpha);
    pipe.needsUpdate = true;
    builtBloom = Q.bloom;
  }
  build();

  return {
    pipe,
    antialias: Q.antialias,
    samples,
    /** Reuse the same scene-pass targets, effect nodes and composite pipeline for the next course. */
    setScene(nextScene,nextCamera){
      scene=nextScene;camera=nextCamera;scenePass.scene=nextScene;scenePass.camera=nextCamera;
    },
    detachScene(){scene=null;camera=null;scenePass.scene=null;scenePass.camera=null;},
    /** Compile every visible scene object for the scene pass target (no draw). */
    async compileAsync(onProgress = null) {
      const target = three.getRenderTarget(), mrt = three.getMRT();
      try {
        three.setRenderTarget(scenePass.renderTarget);
        three.setMRT(scenePass.getMRT());
        // The pipeline quad renders at depth +1, its scene pass at +2. Match that
        // cache context without changing the shared recursion counter across awaits.
        await three.compileAsync(scene, camera, null, onProgress, three._callDepth + 2);
      } finally {
        three.setRenderTarget(target);
        three.setMRT(mrt);
      }
    },
    /** compileAsync for frames that keep running (render/stagedWarm.js): the render list is taken and the target
     *  handed back in this task, so a frame drawn while the pipelines build never lands in the scene pass target. */
    compileStart(onProgress = null) {
      const target = three.getRenderTarget(), mrt = three.getMRT();
      try {
        three.setRenderTarget(scenePass.renderTarget);
        three.setMRT(scenePass.getMRT());
        return three.compileAsync(scene, camera, null, onProgress, three._callDepth + 2);
      } finally {
        three.setRenderTarget(target);
        three.setMRT(mrt);
      }
    },
    /** Call after a quality step. */
    retier() { if (builtBloom !== Q.bloom) build(); else if (bloomNode) bloomNode.setResolutionScale(Q.bloomScale); },
    update(fx, dt = 0, aspect = 16 / 9, view = {}) {
      if (screen) screen.update((fx && fx.screen) || NONE, dt, aspect, view, fx?.fog, fx?.fogTheme);
      if (rim) rim.update(fx, dt, aspect, view && view.boostRim);
      if (!fx) return;
      u.strength.value = LOOK.bloomStrength * (1 + (fx.bloomBoost || 0) * LOOK.bloomBoostGain);
      u.white.value = fx.whiteFade || 0;
      u.flash.value = fx.flashLevel || 0;
      u.edge.value = fx.edgeGlow || 0;
      u.side.value = fx.edgeSide || 0;
      u.submerged.value = fx.submerged || 0;
      u.speedBlur.value = fx.speedBlur || 0;
      // px -> uv per unit of centre distance (aberrationPx at the edge of a 1280 px wide frame); 0 = no shift
      u.aberration.value = Math.min(2.5, fx.aberrationPx || 0) / 640;
      const scr = fx.screen;
      u.webPictures.value = !webPicturesActive ? 0 : (Math.max(scr?.k || 0, scr?.prevK || 0, fx.whiteFade || 0,
        fx.submerged || 0, fx.fog?.k || 0) > .0001 ? 0 : 1);
    },
    setWebPicturesActive(on) {
      webPicturesActive = !!on;
      if (!webPicturesActive) u.webPictures.value = 0;
    },
    /** The composite uniforms (tests read them). */
    uniforms: u,
    /** The boost speed rim (its stats feed the dev debug), or null. */
    get boostRim() { return rim; },
    get bloomNode() { return bloomNode; },
    /** The hit cam's render target (its picture is drawn into it before render()). */
    inset: { target: insetTarget },
    /** r = { cx, cy, w, h, rotRad } in CSS px with the CSS view size, or null to turn the inset off. */
    setInset(r, viewW = 1, viewH = 1) {
      if (!r) { iu.on.value = 0; return; }
      iu.on.value = 1;
      iu.rect.value.set(r.cx, r.cy, r.w / 2, r.h / 2);
      iu.rot.value.set(Math.cos(r.rotRad || 0), Math.sin(r.rotRad || 0));
      iu.view.value.set(Math.max(1, viewW), Math.max(1, viewH));
    },
    render() { pipe.render(); },
    dispose() { if (bloomNode) bloomNode.dispose(); if (screen) screen.dispose(); insetTarget.dispose(); pipe.dispose(); },
  };
}
