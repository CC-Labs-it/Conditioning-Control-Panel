// The dressing room's stage: her real model. This file only wires the viewer's modules (stage, look, parts, morphs,
// addons, life) into the room's canvas. Her files (../build/) are served by the app from a private folder; without
// them the manifest does not load and bootStage throws an error marked notInstalled.
import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { DRACOLoader } from 'three/addons/loaders/DRACOLoader.js';
import { MeshoptDecoder } from 'three/addons/libs/meshopt_decoder.module.js';
import { createStage, fitRig } from '../viewer/stage/env.js';
import { createCameraRig } from '../viewer/stage/camera.js';
import { createLook } from '../viewer/stage/look.js';
import { createParts, TINTS } from '../viewer/stage/parts.js';
import * as morphs from '../viewer/stage/morphs.js';
import { HAIR_PRESETS, EYE_PRESETS } from '../viewer/panel/panel.js';

export { TINTS, HAIR_PRESETS, EYE_PRESETS };

const BUILD = new URL('../build/', import.meta.url);
const VIEWER = new URL('../viewer/', import.meta.url);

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

export async function bootStage(canvas, { onProgress = () => {} } = {}) {
  const [manifest, hairIndex, wearIndex] = await Promise.all([
    getJson(new URL('manifest.json', BUILD), null),
    getJson(new URL('hair/index.json', BUILD), { items: [] }),
    getJson(new URL('wear/index.json', BUILD), { items: [] }),
  ]);
  if (!manifest) throw Object.assign(new Error('build/manifest.json did not load'), { notInstalled: true });

  const stage = createStage(canvas, OPTS);
  const { renderer, scene, lights } = stage;
  const cam = createCameraRig(canvas, OPTS);
  const { camera, controls } = cam;
  controls.enablePan = false;

  const loader = new GLTFLoader();
  loader.setDRACOLoader(new DRACOLoader().setDecoderPath(new URL('vendor/three/addons/libs/draco/gltf/', VIEWER).href));
  loader.setMeshoptDecoder(MeshoptDecoder);
  const glbUrl = new URL(manifest.glb || 'avatar.glb', BUILD);
  glbUrl.searchParams.set('v', String(Date.now()));
  const gltf = await loader.loadAsync(glbUrl.href, (e) => { if (e.total) onProgress(e.loaded / e.total); });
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

  const look = createLook(model, manifest, OPTS);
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
  const addons = createAddons({ scene, model, manifest, parts, look, morphs, opts: OPTS });

  let life = null;
  try {
    const mod = await import('../viewer/life/index.js');
    // Her giggles are recorded clips; the page hands LIFE a clip only when the sound switch is on.
    life = mod.createLife({ THREE, scene, model, manifest, mixer, getMorph: morphs.getMorph, setMorph: morphs.setMorph, bones, camera, options: { defaultSfx: false } });
  } catch (e) { console.warn('[editor] life layer not loaded:', e); }

  // ----- frame loop
  const timer = new THREE.Timer();
  const hooks = new Set();
  let lifeBroken = false;
  function renderNow() { renderer.render(scene, camera); }
  function frame(time) {
    timer.update(time);
    const dt = Math.min(timer.getDelta(), 0.1);
    mixer.update(dt);
    if (life && !lifeBroken) { try { life.update(dt); } catch (e) { lifeBroken = true; console.warn('[editor] life paused:', e); } }
    look.update?.();
    for (const h of hooks) h(dt);
    cam.update(dt);
    renderNow();
  }
  function resize() {
    const w = canvas.clientWidth || 2, h = canvas.clientHeight || 2;
    renderer.setSize(w, h, false);
    cam.resize(w, h);
  }
  new ResizeObserver(resize).observe(canvas);
  resize();
  renderer.setAnimationLoop(frame);
  await renderer.compileAsync?.(scene, camera).catch(() => {});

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
  const fullDist = () => (height * 1.12 / 2) / Math.tan(THREE.MathUtils.degToRad(13));
  const zoomK = () => camera.position.distanceTo(controls.target) / fullDist(); // 1 = full body, smaller = closer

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

  const api = {
    THREE, manifest, hairIndex, wearIndex, renderer, scene, camera, cam, controls, parts, look, morphs, addons, life, bones,
    hooks, settleHeels, turn, turning: () => !!spin, zoomK, project, snap, height, mixer,
  };
  window.dressing = api;
  return api;
}
