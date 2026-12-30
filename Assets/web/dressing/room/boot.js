// The dressing room's stage: her real model. This file only wires the viewer's modules (stage, look, parts, morphs,
// addons, life) into the room's canvas. Her files (../build/) are served by the app from a private folder; without
// them the manifest does not load and bootStage throws an error marked notInstalled.
import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { MeshoptDecoder } from 'three/addons/libs/meshopt_decoder.module.js';
import { createStage, fitRig } from '../viewer/stage/env.js';
import { createDressingDynRes, shouldEvictUnworn } from '../viewer/stage/quality.js';
import { createCameraRig } from '../viewer/stage/camera.js';
import { createLook } from '../viewer/stage/look.js';
import { createParts, TINTS } from '../viewer/stage/parts.js';
import * as morphs from '../viewer/stage/morphs.js';
import { armRoom } from '../viewer/stage/clearance.js';
import { HAIR_PRESETS, EYE_PRESETS } from '../viewer/panel/panel.js';

export { TINTS, HAIR_PRESETS, EYE_PRESETS };

const BUILD = new URL('../build/', import.meta.url);

// The same options /viewer/ runs with, fixed here instead of read from the address.
const OPTS = {
  panel: false, cam: 'full', orbit: false, outfit: 'pinup', hair: null, hairStyle: null, wear: null, hairMove: true,
  eye: null, bg: 'transparent', toneMapping: 'neutral', exposure: 1.0, shot: false, life: true, gpu: false,
  quality: new URLSearchParams(location.search).get('q') === 'low' ? 'low' : 'high', hairPasses: 2, hairCut: undefined,
  morph: null, tune: null, glow: null, dev: { skinNormals: true, skinRough: true, skinPlain: false },
};

/** The built-in look she starts in, the one her tube clips show. */
export const START_OUTFIT = OPTS.outfit;

async function getJson(url, fallback) {
  try { const r = await fetch(url, { cache: 'no-store' }); return r.ok ? await r.json() : fallback; } catch { return fallback; }
}

// The load's timeline (lane zroomload): ms since the page started, per step, logged by the room once she is ready.
export const timeline = [];
export function mark(name) { const ms = Math.round(performance.now()); timeline.push([name, ms]); try { performance.mark('room:' + name); } catch { /* fine */ } return ms; }

// Give the page a breath between heavy steps (the loading card's progress paints, input is read). A hidden page has
// no animation frames, so this never waits on one.
export const breath = () => new Promise((r) => {
  if (typeof MessageChannel === 'undefined') { setTimeout(r, 0); return; }
  const ch = new MessageChannel(); ch.port1.onmessage = () => r(); ch.port2.postMessage(0);
});

// Every texture her materials use goes to the GPU, one per task, so no single task holds them all. A texture already
// sent (same version) is skipped without a breath, so this can run again over a whole scene for the few new ones
// (lane zwarm: her start look's hair and pieces, which come after the boot's upload, were sent inside her first frame
// on screen; on a warmed page that was the open itself).
const sent = new WeakMap();
async function uploadTextures(renderer, scene) {
  const all = new Set();
  scene.traverse((o) => {
    if (!o.material) return;
    for (const m of Array.isArray(o.material) ? o.material : [o.material]) {
      for (const v of Object.values(m)) if (v && v.isTexture) all.add(v);
      for (const u of Object.values(m.uniforms || {})) if (u?.value?.isTexture) all.add(u.value);
    }
  });
  for (const t of all) {
    if (!t.version || sent.get(t) === t.version) continue;
    try { renderer.initTexture(t); sent.set(t, t.version); } catch { /* drawn with the first frame instead */ }
    await breath();
  }
}

// onProgress(k): the model's download, 0..1. onStep(name): 'files', 'model', 'shaders', 'textures', 'first-frame'.
// audioVolume(): the gain of her recorded sounds, read as each one starts (the app's master volume, preview bug 47).
export async function bootStage(canvas, { onProgress = () => {}, onStep = () => {}, audioVolume = () => 1 } = {}) {
  mark('boot');
  onStep('files');
  const [manifest, hairIndex, wearIndex] = await Promise.all([
    getJson(new URL('manifest.json', BUILD), null),
    getJson(new URL('hair/index.json', BUILD), { items: [] }),
    getJson(new URL('wear/index.json', BUILD), { items: [] }),
  ]);
  if (!manifest) throw Object.assign(new Error('build/manifest.json did not load'), { notInstalled: true });

  const opts = { ...OPTS };
  const stage = createStage(canvas, opts);
  const { renderer, scene, lights, profile } = stage;
  const cam = createCameraRig(canvas, opts);
  const { camera, controls } = cam;
  controls.enablePan = false;

  const loader = new GLTFLoader();
  loader.setMeshoptDecoder(MeshoptDecoder);
  const glbUrl = new URL(manifest.glb || 'avatar.glb', BUILD);
  glbUrl.searchParams.set('v', String(Date.now()));
  mark('indexes');
  const gltf = await loader.loadAsync(glbUrl.href, (e) => { if (e.total) onProgress(e.loaded / e.total); });
  mark('model');
  onStep('model');
  const model = gltf.scene;
  scene.add(model);
  model.animations = gltf.animations;
  model.traverse((o) => { if (o.isLight || o.isCamera) o.visible = false; });

  // Original glTF node names (the manifest uses them; GLTFLoader sanitises names).
  const byIndex = new Map();
  for (const [obj, assoc] of gltf.parser.associations) if (assoc && assoc.nodes !== undefined && !byIndex.has(assoc.nodes)) byIndex.set(assoc.nodes, obj);
  const byName = new Map();
  (gltf.parser.json.nodes || []).forEach((n, i) => { if (n.name && byIndex.has(i) && !byName.has(n.name)) byName.set(n.name, byIndex.get(i)); });
  const findNode = (name) => byName.get(name) || model.getObjectByName(THREE.PropertyBinding.sanitizeNodeName(name)) || null;

  const look = createLook(model, manifest, opts);
  const parts = createParts(manifest, findNode);
  morphs.bindMorphs(model, manifest, findNode);

  const mixer = new THREE.AnimationMixer(model);
  const rest = gltf.animations.find((a) => a.name === 'pose_relaxed');
  if (rest) mixer.clipAction(rest).setLoop(THREE.LoopRepeat, Infinity).play();
  mixer.update(0);
  model.updateMatrixWorld(true);

  const bones = {};
  model.traverse((o) => { if (o.isBone && !bones[o.name]) bones[o.name] = o; });
  const sk = manifest.skeleton || {};
  const headBone = bones[sk.head || 'head'];
  const height = manifest.height || 1.82;
  const box = new THREE.Box3().setFromObject(model, true);
  const groundY = Number.isFinite(box.min.y) ? Math.max(-0.2, Math.min(0.2, box.min.y)) : 0;
  const head = headBone ? headBone.getWorldPosition(new THREE.Vector3()) : new THREE.Vector3(0, groundY + height * 0.9, 0);
  stage.ground.position.y = groundY;
  cam.setFigure({ head, height, ground: groundY });
  fitRig(lights, new THREE.Vector3(head.x, groundY + height * 0.5, head.z), height, null);
  cam.go('full', true);
  look.setHairColor(HAIR_PRESETS[0].hex);
  look.attachRig(bones, sk);
  for (const h of parts.hairList()) h.obj?.traverse((o) => { if (o.isMesh) o.castShadow = false; });

  // Heels: a worn piece may name a foot morph and a lift (the panel does the same in viewer/panel/panel.js).
  const outfits = parts.outfits();
  const liftMorphs = new Set([...(manifest.looks || []).flatMap((l) => Object.keys(l.morphs || {})), ...outfits.map((p) => p.morph).filter(Boolean)]);
  let modelRoot = outfits.find((p) => p.obj)?.obj || model;
  while (modelRoot && modelRoot.parent && !modelRoot.parent.isScene) modelRoot = modelRoot.parent;
  const baseY = modelRoot.position.y;
  // keepHeight: a bought piece is on, and the add-ons own how high she stands while one is (bought shoes have lifts).
  function settleHeels(keepHeight = false) {
    for (const n of liftMorphs) if (morphs.hasMorph(n)) morphs.setMorph(n, 0);
    let lift = 0;
    for (const p of outfits) {
      if (!parts.isWorn(p.id)) continue;
      if (p.morph && morphs.hasMorph(p.morph)) morphs.setMorph(p.morph, 1);
      if (typeof p.lift === 'number') lift = Math.max(lift, p.lift);
    }
    if (!keepHeight) modelRoot.position.y = baseY + lift;
  }

  const { createAddons } = await import('../viewer/addons/addons.js');
  // prepare: a loaded hairstyle or piece has its shaders built off the main thread before it is first drawn.
  // autoTick: false drives addons.step() from frame() so paused/closed rooms run zero background rAF loops.
  const addons = createAddons({ scene, model, manifest, parts, look, morphs, opts, prepare, autoTick: false });
  // the room her hanging arms keep for what she wears now (lane ARMS: a wide skirt's hem took her hands into it)
  const armNow = () => armRoom([...outfits.filter((p) => parts.isWorn(p.id)).map((p) => p.id), ...(addons.wear?.() || []).map((w) => 'w:' + w)], morphs.getMorph);

  let life = null;
  try {
    const mod = await import('../viewer/life/index.js');
    // Her giggles are recorded clips; the page hands LIFE a clip only when the sound switch is on.
    life = mod.createLife({ THREE, scene, model, manifest, mixer, getMorph: morphs.getMorph, setMorph: morphs.setMorph, bones, camera, options: { defaultSfx: false, audioVolume } });
  } catch (e) { console.warn('[editor] life layer not loaded:', e); }

  // ----- shaders for what is about to be drawn, built off the main thread (KHR_parallel_shader_compile; without it this
  // waits as before): the materials, and for whatever casts a shadow the shadow pass's depth variants (one per morph
  // count), which compileAsync alone does not cover and which otherwise stall the first frame that shows the piece. The
  // stand-ins copy what WebGLShadowMap.getDepthMaterial sets and are compiled into a render target as the shadow map
  // is, so the shadow pass finds the same programs already built.
  const shadowRT = new THREE.WebGLRenderTarget(1, 1);
  const SHADOW_SIDE = { [THREE.FrontSide]: THREE.BackSide, [THREE.BackSide]: THREE.FrontSide, [THREE.DoubleSide]: THREE.DoubleSide };
  async function prepare(root, { textures = true } = {}) {
    const standIns = new THREE.Group();
    if (renderer.shadowMap.enabled) root.traverse((o) => {
      if (!o.isMesh || !o.castShadow || !o.material || o.customDepthMaterial) return;
      for (const m of Array.isArray(o.material) ? o.material : [o.material]) {
        if (!m || m.visible === false) continue;
        const d = new THREE.MeshDepthMaterial();
        d.side = m.shadowSide != null ? m.shadowSide : SHADOW_SIDE[m.side];
        d.alphaMap = m.alphaMap; d.alphaTest = m.alphaToCoverage === true ? 0.5 : m.alphaTest; d.map = m.map; d.wireframe = m.wireframe;
        d.displacementMap = m.displacementMap; d.displacementScale = m.displacementScale; d.displacementBias = m.displacementBias;
        const p = o.isSkinnedMesh ? new THREE.SkinnedMesh(o.geometry, d) : new THREE.Mesh(o.geometry, d);
        if (o.isSkinnedMesh) p.bind(o.skeleton, o.bindMatrix);
        p.receiveShadow = o.receiveShadow; p.morphTargetInfluences = o.morphTargetInfluences;
        standIns.add(p);
      }
    });
    const waits = [renderer.compileAsync(root, camera, scene)];
    if (standIns.children.length) {
      const before = renderer.getRenderTarget();
      renderer.setRenderTarget(shadowRT);
      try { waits.push(renderer.compileAsync(standIns, camera, scene)); } finally { renderer.setRenderTarget(before); }
    }
    await Promise.all(waits);
    // Each new program's first use (three's uniform and attribute tables) runs here, between frames, not inside the
    // first frame that draws it: measured, that first use cost about a second on her first frame (lane zroomload).
    for (const p of renderer.info.programs) { try { p.getUniforms(); p.getAttributes(); } catch { /* fine */ } }
    // and its textures go up one per task now (a piece loaded behind the card or while the room is closed), not inside
    // the first frame that shows it (lane zwarm)
    if (textures) await uploadTextures(renderer, root);
  }

  // ----- frame loop
  const timer = new THREE.Timer();
  const hooks = new Set();
  let lifeBroken = false;
  let running = false;
  let contextLost = false;
  let wasRunningBeforeLoss = false;
  let disposed = false;
  const dynRes = createDressingDynRes({
    baseDpr: profile.dprMax,
    onDpr: (dpr) => { if (!disposed && !contextLost) renderer.setPixelRatio(dpr); },
  });
  function renderNow() { if (!contextLost && !disposed) renderer.render(scene, camera); }
  // One frame drawn and thrown away (lane zwarm): what is on her now gets its textures, its shadow pass and the GPU's
  // own per-draw shader variants made before any frame of hers is shown. A hidden page shows nothing of it.
  function drawOnce() { if (contextLost || disposed) return; model.updateMatrixWorld(true); renderNow(); }
  // Resolves once the GPU has finished everything asked of it so far (a fence polled between tasks, never a blocking
  // wait); at most about a second.
  const gl = renderer.getContext();
  function gpuIdle() {
    if (typeof gl.fenceSync !== 'function') return Promise.resolve();
    const sync = gl.fenceSync(gl.SYNC_GPU_COMMANDS_COMPLETE, 0);
    if (!sync) return Promise.resolve();
    gl.flush();
    const t0 = performance.now();
    return new Promise((resolve) => {
      const poll = () => {
        let done = true;
        try { done = gl.clientWaitSync(sync, 0, 0) !== gl.TIMEOUT_EXPIRED; } catch { /* lost: done */ }
        if (done || performance.now() - t0 > 1000) { try { gl.deleteSync(sync); } catch { /* fine */ } resolve(); return; }
        breath().then(poll);
      };
      poll();
    });
  }
  // How high she stands on screen (avfix-1215 fault 3): the heels and the add-ons set her height at once (a picture
  // needs it so), and on screen it follows softly, so a change of shoes moves her once in about a quarter of a second,
  // never in a step. Reduced motion: at once.
  const calmMotion = typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches;
  let shownY = null;
  function frame(time) {
    if (contextLost || disposed) return;
    if (running) dynRes.sample(time, true);
    timer.update(time);
    const dt = Math.max(0, Math.min(timer.getDelta(), 0.1));
    mixer.update(dt);
    if (life && !lifeBroken) { try { life.setArmClearance(armNow(), { instant: calmMotion }); life.update(dt); } catch (e) { lifeBroken = true; console.warn('[editor] life paused:', e); } }
    look.update?.();
    addons.step();
    for (const h of hooks) h(dt);
    cam.update(dt);
    const wantY = modelRoot.position.y;
    shownY = shownY === null || calmMotion || Math.abs(wantY - shownY) < 1e-4 ? wantY : shownY + (wantY - shownY) * (1 - Math.exp(-dt / 0.07));
    modelRoot.position.y = shownY;
    cam.setLift(shownY - baseY);   // the framing follows her shoes
    renderNow();
    modelRoot.position.y = wantY;
  }
  // Her stance before anyone sees her (avfix-1215 fault 3): her body clips and LIFE are stepped behind the cover until
  // her first idle has fully taken over from the rest pose (at least a second and a half of her time), so the first
  // frame on screen shows her standing as she goes on standing, not the rest pose easing into the idle. Fidgets wait.
  async function settle({ maxMs = 4000, fidgets = true } = {}) {
    if (!life || lifeBroken) return;
    try { await Promise.race([life.clipsReady, new Promise((r) => setTimeout(r, maxMs))]); } catch { /* fine */ }
    try { life.setFidgets(false); life.setArmClearance(armNow(), { instant: true }); } catch { /* fine */ }
    const t0 = performance.now(), step = 1 / 30;
    let n = 0;
    try {
      while (performance.now() - t0 < maxMs) {
        mixer.update(step); life.update(step); n++;
        let w = 1;
        try { w = life.state().bodyWeight; } catch { /* fine */ }
        if (w >= 0.999 && n * step >= 1.5) break;
        if (n % 10 === 0) await breath();   // her first idle clip is fetched on her first update
      }
    } catch (e) { lifeBroken = true; console.warn('[editor] life paused:', e); }
    try { life.setFidgets(fidgets); } catch { /* fine */ }
    model.updateMatrixWorld(true);
    shownY = null;
  }
  // the canvas fills the stage, its bottom strip under the button row (room.css --frame-below): she is framed above it
  const below = () => { const v = parseFloat(getComputedStyle(canvas).getPropertyValue('--frame-below')); return Number.isFinite(v) ? v : 0; };
  function resize() {
    if (disposed) return;
    const w = canvas.clientWidth || 2, h = canvas.clientHeight || 2;
    renderer.setSize(w, h, false);
    cam.setBelow(h > 2 ? below() : 0);
    cam.resize(w, h);
    // a new size clears the canvas: while she is on screen draw her again before this frame paints, or the open of a
    // warmed room (shown and sized at once) paints one empty stage first (lane zwarm)
    if (running) renderNow();
  }
  const resizeObserver = new ResizeObserver(resize);
  resizeObserver.observe(canvas);
  resize();
  mark('rig');
  // Before anyone sees her (lane zroomload): her shaders are built off the main thread (KHR_parallel_shader_compile;
  // without it this waits as before), her textures go up one per task, and one frame is drawn so the morph and shadow
  // data exist. The frame loop is the room's to start (run), so the first frame on screen is a smooth one, and a page
  // warmed in the background draws nothing until it is opened.
  onStep('shaders');
  parts.readyColours?.();
  try { await prepare(scene, { textures: false }); } catch (e) { console.warn('[room] shaders:', e); }
  mark('shaders');
  onStep('textures');
  await uploadTextures(renderer, scene);
  mark('textures');
  onStep('first-frame');
  frame(performance.now());
  await breath();
  mark('first-frame');
  function run(on) {
    on = !!on;
    if (disposed) return;
    if (contextLost) {
      wasRunningBeforeLoss = on;
      if (running) {
        running = false;
        dynRes.reset();
        renderer.setAnimationLoop(null);
      }
      return;
    }
    if (on === running) return;
    running = on;
    dynRes.reset();
    if (on) {
      if (typeof timer.reset === 'function') timer.reset();
      else timer.update(performance.now());
    }
    renderer.setAnimationLoop(on ? frame : null);
  }
  const onContextLost = (e) => {
    e.preventDefault();
    contextLost = true;
    wasRunningBeforeLoss = running;
    if (running) {
      running = false;
      dynRes.reset();
      renderer.setAnimationLoop(null);
    }
    console.warn('[room] WebGL context lost');
  };
  const onContextRestored = () => {
    if (disposed) return;
    contextLost = false;
    dynRes.reset();
    console.info('[room] WebGL context restored');
    if (wasRunningBeforeLoss) {
      wasRunningBeforeLoss = false;
      run(true);
    }
  };
  canvas.addEventListener('webglcontextlost', onContextLost, false);
  canvas.addEventListener('webglcontextrestored', onContextRestored, false);

  function dispose() {
    if (disposed) return;
    disposed = true;
    running = false;
    wasRunningBeforeLoss = false;
    renderer.setAnimationLoop(null);
    resizeObserver.disconnect();
    canvas.removeEventListener('webglcontextlost', onContextLost, false);
    canvas.removeEventListener('webglcontextrestored', onContextRestored, false);
    window.removeEventListener('pagehide', onPageHide);
    try { life?.dispose?.(); } catch { /* ignore */ }
    try { controls.dispose?.(); } catch { /* ignore */ }
    try { shadowRT.dispose(); } catch { /* ignore */ }
    try { stage.envRT?.dispose?.(); } catch { /* ignore */ }
    try { stage.envTex?.dispose?.(); } catch { /* ignore */ }
    const seenGeo = new Set(), seenMat = new Set(), seenTex = new Set();
    scene.traverse((o) => {
      if (o.geometry && !seenGeo.has(o.geometry)) { seenGeo.add(o.geometry); o.geometry.dispose?.(); }
      const mats = Array.isArray(o.material) ? o.material : (o.material ? [o.material] : []);
      for (const m of mats) {
        if (!m || seenMat.has(m)) continue;
        seenMat.add(m);
        for (const v of Object.values(m)) {
          if (v && v.isTexture && !seenTex.has(v)) { seenTex.add(v); v.dispose?.(); }
        }
        m.dispose?.();
      }
    });
    try { renderer.dispose(); } catch { /* ignore */ }
  }
  const onPageHide = () => dispose();
  window.addEventListener('pagehide', onPageHide, { once: true });

  // ----- camera turn (one eased full turn round her) and how far the camera is from the full-body framing
  let spin = null;
  const off = new THREE.Vector3(), sph = new THREE.Spherical();
  hooks.add((dt) => {
    if (!spin) return;
    const k0 = spin.k;
    spin.t = Math.min(1, spin.t + dt / spin.dur);
    const e = spin.t * spin.t * (3 - 2 * spin.t);
    spin.k = e;
    off.copy(camera.position).sub(controls.target);
    sph.setFromVector3(off);
    sph.theta += (e - k0) * spin.angle;
    off.setFromSpherical(sph);
    camera.position.copy(controls.target).add(off);
    if (spin.t >= 1) spin = null;
  });
  const turn = (angle = Math.PI * 2, dur = 2.4) => { if (!cam.moving()) spin = { t: 0, k: 0, dur, angle }; };
  const zoomK = () => camera.position.distanceTo(controls.target) / cam.fullDist(); // 1 = full body, smaller = closer

  // ----- where a bone is on the canvas, in CSS pixels
  const v = new THREE.Vector3();
  function project(boneName, lift = 0) {
    const b = bones[boneName];
    if (!b) return null;
    b.getWorldPosition(v); v.y += lift;
    v.project(camera);
    return { x: (v.x * 0.5 + 0.5) * canvas.clientWidth, y: (-v.y * 0.5 + 0.5) * canvas.clientHeight };
  }

  // ----- a picture of her as she stands, taken between two frames (never shown on screen).
  // view: { y: height of the centre as a share of her height, span: metres the picture covers top to bottom,
  //         yaw: degrees round her, aspect: width / height, px: output height }.
  const snapCam = new THREE.PerspectiveCamera(20, 1, 0.05, 50);
  const shot = document.createElement('canvas');
  function snap({ y = 0.52, span = 2.0, yaw = 0, aspect = 1, px = 240, type = 'image/webp' } = {}) {
    const W = canvas.width, H = canvas.height;
    if (W < 8 || H < 8) return null;
    // crop: the largest box of the wanted aspect that fits the canvas, centred
    let ch = H, cw = Math.round(H * aspect);
    if (cw > W) { cw = W; ch = Math.round(W / aspect); }
    const worldH = span * (H / ch);
    const dist = (worldH / 2) / Math.tan(THREE.MathUtils.degToRad(snapCam.fov / 2));
    const a = THREE.MathUtils.degToRad(yaw);
    const cy = groundY + (modelRoot.position.y - baseY) + height * y;
    snapCam.aspect = W / H;
    snapCam.position.set(head.x + Math.sin(a) * dist, cy + dist * 0.03, head.z + Math.cos(a) * dist);
    snapCam.lookAt(head.x, cy, head.z);
    snapCam.updateProjectionMatrix();
    model.updateMatrixWorld(true);
    renderer.render(scene, snapCam);
    shot.width = Math.round(px * aspect); shot.height = px;
    const g = shot.getContext('2d');
    g.clearRect(0, 0, shot.width, shot.height);
    g.drawImage(canvas, (W - cw) / 2, (H - ch) / 2, cw, ch, 0, 0, shot.width, shot.height);
    renderNow(); // the real view goes back before the browser shows anything
    return shot.toDataURL(type, 0.86);
  }

  // Whether a picture has not one drawn pixel, read from a 48 px copy averaged down from it (lane zwarm: reading the
  // whole picture back from a CPU canvas cost about 100 ms a picture with her on screen; the small copy is a few).
  const probe = document.createElement('canvas');
  probe.width = probe.height = 48;
  const probeG = probe.getContext('2d', { willReadFrequently: true });
  probeG.imageSmoothingQuality = 'high';
  function blankPicture(src) {
    try {
      probeG.clearRect(0, 0, 48, 48);
      probeG.drawImage(src, 0, 0, 48, 48);
      const d = probeG.getImageData(0, 0, 48, 48).data;
      for (let i = 3; i < d.length; i += 4) if (d[i]) return false;
      return true;
    } catch { return false; }
  }
  // The same picture without stalling the page (lane zroomload): the frame is copied on the GPU in this task (so she can
  // be dressed back at once), then scaled and encoded later, off the frame; resolves to an object URL (or null).
  // Where createImageBitmap is missing it falls back to snap.
  function snapAsync({ y = 0.52, span = 2.0, yaw = 0, aspect = 1, px = 240, type = 'image/webp' } = {}) {
    if (typeof createImageBitmap !== 'function') return Promise.resolve(snap({ y, span, yaw, aspect, px, type }));
    const W = canvas.width, H = canvas.height;
    if (W < 8 || H < 8) return Promise.resolve(null);
    let ch = H, cw = Math.round(H * aspect);
    if (cw > W) { cw = W; ch = Math.round(W / aspect); }
    const worldH = span * (H / ch);
    const dist = (worldH / 2) / Math.tan(THREE.MathUtils.degToRad(snapCam.fov / 2));
    const a = THREE.MathUtils.degToRad(yaw);
    const cy = groundY + (modelRoot.position.y - baseY) + height * y;
    snapCam.aspect = W / H;
    snapCam.position.set(head.x + Math.sin(a) * dist, cy + dist * 0.03, head.z + Math.cos(a) * dist);
    snapCam.lookAt(head.x, cy, head.z);
    snapCam.updateProjectionMatrix();
    model.updateMatrixWorld(true);
    renderer.render(scene, snapCam);
    let copy;
    try { copy = createImageBitmap(canvas, Math.round((W - cw) / 2), Math.round((H - ch) / 2), cw, ch); } catch { copy = null; }
    renderNow();
    if (!copy) return Promise.resolve(null);
    const w = Math.round(px * aspect), h = px;
    return copy.then((bmp) => new Promise((resolve) => {
      const c = document.createElement('canvas');
      c.width = w; c.height = h;
      c.getContext('2d').drawImage(bmp, 0, 0, w, h);
      bmp.close?.();
      // her stage clears to transparent: a picture with not one drawn pixel is an empty one (a canvas the page did not
      // draw), and the room queues it again instead of keeping it (lane zfix5)
      if (blankPicture(c)) { resolve(null); return; }
      c.toBlob((b) => resolve(b ? URL.createObjectURL(b) : null), type, 0.86);
    })).catch(() => null);
  }

  // ----- a photo of what the room's camera shows now (round 3, Mort: a picture of her look to keep and share): drawn
  // and copied in one task, so it is the frame on screen, on a clear background, as a PNG data URL (or null).
  function photo({ maxPx = 1600 } = {}) {
    const W = canvas.width, H = canvas.height;
    if (W < 8 || H < 8) return null;
    const g0 = scene.getObjectByName('__ground'), gv = g0?.visible;
    if (g0) g0.visible = false;
    renderNow();
    const k = Math.min(1, maxPx / Math.max(W, H));
    const c = document.createElement('canvas');
    c.width = Math.round(W * k); c.height = Math.round(H * k);
    const g = c.getContext('2d');
    g.imageSmoothingQuality = 'high';
    g.drawImage(canvas, 0, 0, c.width, c.height);
    if (g0) g0.visible = gv;
    renderNow();
    if (blankPicture(c)) return null;
    return c.toDataURL('image/png');
  }

  const api = {
    THREE, manifest, hairIndex, wearIndex, renderer, scene, camera, cam, controls, parts, look, morphs, addons, life, bones,
    profile, dynRes, shouldEvictUnworn: () => shouldEvictUnworn(profile), dispose,
    hooks, settleHeels, turn, turning: () => !!spin, zoomK, project, snap, snapAsync, photo, run, running: () => running, height, mixer,
    upload: (root = scene) => uploadTextures(renderer, root), drawOnce, gpuIdle, settle,
  };
  window.dressing = api;
  return api;
}
