// The look bake (owner pick 2026-12-10, "local bake on close"): her tube clips for the look she wears, rendered on the
// player's PC. This is the tube clip page that baked her shipped set (C:/Projects/ccp-avatar/viewer/tube/tube.js, the
// mocap set under the full framing), driven by the app instead of a headless browser, and dressed from her look record
// (Core Avatar3dLookRecord) instead of one built-in look. The same camera, framing (framed by her default look, so the
// floor line, scale and centre match the shipped set), clip list, frame counts, rest pose, hair spring and readback as
// the shipped set, from copies of the same modules (./tube/, ./life/: keep them in step with the ones that bake the
// shipped clips, and bump Core Avatar3dLookHash.BakeRevision when they change).
//
// Host frames (the app's hidden web view, Avalonia Avatar3dLookBaker):
//   out { type:'ready', protocol:1 } once the page runs
//   in  { type:'bake', look: <record> }            dress her and frame her (once per page; the same look sent again
//                                                  is ignored)
//   out { type:'baking', start: true }             the record is her start look: its clips ship with the app, nothing
//                                                  is rendered
//   out { type:'baking', w, h, fps, clips: [{ name, frames }] }
//   in  { type:'frame', clip, i }                  frames are asked in order, clip after clip
//   out { type:'frame', clip, i, w, h, enc:'deflate'|'raw', data:<base64 straight RGBA, rows top-down> }
//   out { type:'error', msg }                      the bake cannot go on (the host stops and keeps the shipped clips)
//   out { type:'log', level, msg }
// The page never makes a sound: every media element and audio context is switched off before anything loads.
import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { DRACOLoader } from 'three/addons/loaders/DRACOLoader.js';
import { MeshoptDecoder } from 'three/addons/libs/meshopt_decoder.module.js';
import { carrier } from '../../shared/carrier.js';
import { createStage, fitRig } from '../viewer/stage/env.js';
import { createLook } from '../viewer/stage/look.js';
import { createParts } from '../viewer/stage/parts.js';
import * as morphs from '../viewer/stage/morphs.js';
import { armRoom } from '../viewer/stage/clearance.js';
import { HAIR_PRESETS } from '../viewer/panel/panel.js';
import { createLife } from './life/index.js';
import { createBody } from './tube/body.js';
import { TUBE, MOCAP_PERFORMANCES as PERFORMANCES, MOCAP, TUBE_ACTS, FRAMINGS, TRACKS, trackDoc, TURN } from './tube/performances.js';

// ---- silence: nothing on this page may ever be heard
try { HTMLMediaElement.prototype.play = function play() { return Promise.reject(new Error('the bake page is silent')); }; } catch { /* fine */ }
try { window.AudioContext = window.webkitAudioContext = undefined; } catch { /* fine */ }

const host = carrier(window);
const post = (m) => { try { host?.postMessage(m); } catch { /* host gone */ } };
const log = (level, msg) => post({ type: 'log', level, msg: 'look bake: ' + String(msg) });

const opts = {
  outfit: 'pinup', hair: null, eye: null, bg: 'transparent', toneMapping: 'neutral', exposure: 1.0, shot: true, quality: 'high',
  hairPasses: 2, hairCut: undefined, morph: null, tune: null, dev: { skinNormals: true, skinRough: true, skinPlain: false },
};
const FRAMING = FRAMINGS.full;
const W = TUBE.w * TUBE.scale, H = TUBE.h * TUBE.scale;
const rateOf = (d) => (d && d.rate) || 1;
const framesOf = (d) => (d && d.seconds ? Math.round(d.seconds / rateOf(d) * TUBE.fps) + 1 : TUBE.frames);
const STEP = 1 / 60, SUB = Math.round(60 / TUBE.fps);
const BUILD = new URL('../build/', import.meta.url);
const hex = (v) => (typeof v === 'string' && /^#[0-9a-f]{6}$/i.test(v) ? v.toLowerCase() : null);
// ?start=bake renders her start look too (a proof against the shipped set; the app never asks for it)
const FORCE_START = new URLSearchParams(location.search).get('start') === 'bake';
const MAKEUP = { skin: 'setSkinTone', nails: 'setNails', lips: 'setLips', blush: 'setBlush', shadow: 'setEyeshadow' };

async function getJson(url, fallback) {
  try { const r = await fetch(url, { cache: 'no-store' }); return r.ok ? await r.json() : fallback; } catch { return fallback; }
}

function nodeFinder(gltf) {
  const json = gltf.parser.json;
  const byIndex = new Map();
  for (const [obj, assoc] of gltf.parser.associations) if (assoc && assoc.nodes !== undefined && !byIndex.has(assoc.nodes)) byIndex.set(assoc.nodes, obj);
  const byName = new Map();
  (json.nodes || []).forEach((n, i) => { if (n.name && byIndex.has(i) && !byName.has(n.name)) byName.set(n.name, byIndex.get(i)); });
  return (name) => byName.get(name) || gltf.scene.getObjectByName(THREE.PropertyBinding.sanitizeNodeName(name)) || null;
}

/** Her start look as the dressing room writes it: the built-in look her shipped clips show, its default hairstyle, the
 *  first hair colour, nothing else. Its clips ship with the app. */
function isStartLook(rec, manifest, hairIndex) {
  const look = (manifest.looks || []).find((l) => l.id === opts.outfit);
  if (!look) return false;
  const base = new Set((manifest.parts || []).filter((p) => p.default === true).map((p) => p.id));
  const pieces = (look.parts || []).filter((id) => !base.has(id)).sort();
  const parts = [...(rec.parts || [])].sort();
  if (JSON.stringify(parts) !== JSON.stringify(pieces)) return false;
  const rule = ((hairIndex.defaults && hairIndex.defaults.rules) || []).find((r) => parts.includes(r.whenWorn));
  if ((rec.hair || 'own') !== ((rule && rule.hair) || 'own')) return false;
  const tints = { ...(rec.tints || {}) };
  if (tints.hair && tints.hair === String(HAIR_PRESETS[0].hex).toLowerCase()) delete tints.hair;
  return Object.keys(tints).length === 0 && Object.keys(rec.morphs || {}).length === 0;
}

let job = null;   // the prepared page: { renderFrame, grab, info }

async function prepare(rec) {
  const [manifest, hairIndex] = await Promise.all([getJson(new URL('manifest.json', BUILD), null), getJson(new URL('hair/index.json', BUILD), { items: [] })]);
  if (!manifest) throw new Error('her files are not installed');
  if (!FORCE_START && isStartLook(rec, manifest, hairIndex)) return { start: true };

  const canvas = document.getElementById('tube');
  const stage = createStage(canvas, opts);
  const { renderer, scene, lights } = stage;
  renderer.setPixelRatio(1);
  renderer.setSize(W, H, false);
  stage.ground.visible = false;
  const camera = new THREE.OrthographicCamera(-1, 1, 1, -1, 0.05, 40);

  const loader = new GLTFLoader();
  loader.setDRACOLoader(new DRACOLoader().setDecoderPath(new URL('../../vendor/three/addons/libs/draco/gltf/', import.meta.url).href));
  loader.setMeshoptDecoder(MeshoptDecoder);
  const gltf = await loader.loadAsync(new URL(manifest.glb || 'avatar.glb', BUILD).href);
  const model = gltf.scene;
  const findNode = nodeFinder(gltf);
  model.animations = gltf.animations;
  scene.add(model);
  model.traverse((o) => { if (o.isLight || o.isCamera) o.visible = false; });

  const look = createLook(model, manifest, opts);
  const parts = createParts(manifest, findNode);
  morphs.bindMorphs(model, manifest, findNode);

  // ---- the record's built-in pieces and her shapes, set before every pose and morph snapshot so they stay on through
  // all of them (the shipped set does the same with its look's heel morph). Unknown ids are dropped, as in the room.
  const outfits = parts.outfits();
  const outfitIds = new Set(outfits.map((p) => p.id));
  const builtin = (rec.parts || []).filter((id) => outfitIds.has(id));
  const wear = (rec.parts || []).filter((id) => typeof id === 'string' && id.startsWith('w:')).map((id) => id.slice(2));
  parts.wearSet(builtin);
  for (const [n, v] of Object.entries(rec.morphs || {})) if (morphs.hasMorph(n) && typeof v === 'number') morphs.setMorph(n, Math.max(0, Math.min(1, v)));
  let LIFT = 0;
  for (const p of outfits) {
    if (!parts.isWorn(p.id)) continue;
    if (p.morph && morphs.hasMorph(p.morph)) morphs.setMorph(p.morph, 1);
    if (typeof p.lift === 'number') LIFT = Math.max(LIFT, p.lift);
  }
  const LOOKS = Array.isArray(manifest.looks) ? manifest.looks : [];
  const DEFAULT_LOOK = LOOKS.find((l) => l.id === (manifest.defaultLook || 'warrior')) || null;

  const mixer = new THREE.AnimationMixer(model);
  const poseClip = gltf.animations.find((a) => a.name === 'pose_relaxed');
  const bindQ = new Map();
  model.traverse((o) => { if (o.isBone) bindQ.set(o, o.quaternion.clone()); });
  if (poseClip) { const a = mixer.clipAction(poseClip); a.setLoop(THREE.LoopRepeat, Infinity); a.play(); }
  mixer.update(0);
  model.updateMatrixWorld(true);
  const bones = {};
  model.traverse((o) => { if (o.isBone && !bones[o.name]) bones[o.name] = o; });
  const sk = manifest.skeleton || {};
  const height = manifest.height || 1.82;
  const headBone = bones[sk.head || 'head'];
  const box = new THREE.Box3().setFromObject(model, true);
  const groundY = Number.isFinite(box.min.y) ? Math.max(-0.2, Math.min(0.2, box.min.y)) : 0;
  const head = headBone ? headBone.getWorldPosition(new THREE.Vector3()) : new THREE.Vector3(0, groundY + height * 0.9, 0);
  fitRig(lights, new THREE.Vector3(head.x, groundY + height * 0.5, head.z), height, opts.tune);

  // ---- bought pieces: the add-ons stand her at the right height while one is on (their shoes carry lifts and heel
  // shapes); without one the built-in heels lift her, as in the shipped set
  const plainChildren = new Set(model.children);
  // the add-ons hide the body parts a bought piece replaces; framing puts them back for a moment
  const bodyHidden = new Set();
  const hideBody = parts.hideBody;
  parts.hideBody = (id, hide) => { if (hide) bodyHidden.add(id); else bodyHidden.delete(id); hideBody(id, hide); };
  const baseY = model.position.y;
  const { createAddons } = await import('../viewer/addons/addons.js');
  const addons = createAddons({ scene, model, manifest, parts, look, morphs, opts: { ...opts, hairMove: true } });
  if (wear.length) await addons.setWear(wear);
  if (!(addons.wear?.() || []).length && LIFT) { model.position.y = baseY + LIFT; model.updateMatrixWorld(true); }
  const t = rec.tints || {};
  look.setHairColor(hex(t.hair) || HAIR_PRESETS[0].hex);
  if (hex(t.eyes)) look.setEyeColor(hex(t.eyes));
  for (const p of parts.tintable()) if (hex(t[p.id])) parts.setTint(p.id, hex(t[p.id]));
  // bought pieces' colours (lane COLOUR): the record keeps them under 'w:<wear id>', as the room does
  for (const w of addons.wear?.() || []) if (hex(t['w:' + w])) addons.setTint?.(w, hex(t['w:' + w]));
  for (const [k, fn] of Object.entries(MAKEUP)) if (hex(t[k]) && typeof look[fn] === 'function') look[fn](hex(t[k]));
  look.attachRig(bones, sk);
  for (const h of parts.hairList()) h.obj?.traverse((o) => { if (o.isMesh) o.castShadow = false; });
  // the room her hanging arms keep in what she wears (lane ARMS: a wide skirt's hem took her hands into it), as the
  // dressing room works it out; every clip and the rest pose they share are posed with it
  const ARM_ROOM_R = armRoom([...outfits.filter((p) => parts.isWorn(p.id)).map((p) => p.id), ...(addons.wear?.() || []).map((w) => 'w:' + w)], morphs.getMorph);
  let armRoomNow = ARM_ROOM_R;

  model.rotation.y = TUBE.yawDeg * Math.PI / 180;
  model.updateMatrixWorld(true);

  const snap = { bones: [], morphs: new Map() };
  model.traverse((o) => { if (o.isBone) snap.bones.push([o, o.quaternion.clone(), o.position.clone(), o.scale.clone()]); });
  for (const n of morphs.morphNames()) snap.morphs.set(n, morphs.getMorph(n));
  const allBones = snap.bones.map((b) => b[0]);
  const morphNames = morphs.morphNames();
  function resetPose() {
    for (const [o, qq, p, s] of snap.bones) { o.quaternion.copy(qq); o.position.copy(p); o.scale.copy(s); }
    for (const [n, v] of snap.morphs) morphs.setMorph(n, v);
    mixer.stopAllAction(); mixer.setTime(0);
    if (poseClip) { const a = mixer.clipAction(poseClip); a.reset().play(); a.setEffectiveWeight(1); }
    mixer.update(0);
    model.updateMatrixWorld(true);
  }
  const captureState = () => ({ q: allBones.map((b) => b.quaternion.clone()), p: allBones.map((b) => b.position.clone()), m: morphNames.map((n) => morphs.getMorph(n)) });
  function restoreState(s) {
    allBones.forEach((b, i) => { b.quaternion.copy(s.q[i]); b.position.copy(s.p[i]); });
    morphNames.forEach((n, i) => morphs.setMorph(n, s.m[i]));
  }

  const trackUrl = {};
  for (const [name, def] of Object.entries(TRACKS)) trackUrl[name] = URL.createObjectURL(new Blob([JSON.stringify(trackDoc(def))], { type: 'application/json' }));

  const body = createBody({ THREE, model, bones, getMorph: morphs.getMorph, setMorph: morphs.setMorph, bindQ });
  const eyeMid = () => {
    const a = bones[sk.eyeL || 'eye_l'], b = bones[sk.eyeR || 'eye_r'];
    if (a && b) return a.getWorldPosition(new THREE.Vector3()).add(b.getWorldPosition(new THREE.Vector3())).multiplyScalar(0.5);
    return head.clone().add(new THREE.Vector3(0, 0.08, 0.06));
  };
  let restEye = null;
  function lookPoint(yp) {
    const [yaw, pitch] = yp || [0, 0];
    const d = new THREE.Vector3(0, 0, 1).applyAxisAngle(new THREE.Vector3(1, 0, 0), -pitch * Math.PI / 180).applyAxisAngle(new THREE.Vector3(0, 1, 0), yaw * Math.PI / 180);
    return restEye.clone().addScaledVector(d, TUBE.lookDistance);
  }

  let run = null;
  let HM = null, REST_HAIR = null;
  const HAIR_PREROLL = 2, HAIR_SETTLE = 4;
  let ACTING = null;
  try {
    const a = await (await fetch(new URL('./life/acting.json', import.meta.url), { cache: 'no-store' })).json();
    ACTING = { ...a, acts: { ...(a.acts || {}), ...TUBE_ACTS } };
  } catch (e) { log('warn', 'acting.json did not load: ' + (e?.message || e)); }
  const clipCache = new Map();
  const animsBase = new URL('anims/', BUILD);
  const loadClip = (e) => {
    if (!clipCache.has(e.id)) clipCache.set(e.id, new GLTFLoader().loadAsync(new URL(e.file || e.id + '.glb', animsBase).href).then((g) => g.animations[0]));
    return clipCache.get(e.id);
  };
  async function makeLife(seed) {
    const life = createLife({ THREE, scene, model, manifest, mixer, getMorph: morphs.getMorph, setMorph: morphs.setMorph, bones,
      options: { seed, manualClock: true, defaultSfx: false, fidgets: false, loadClip, ...(ACTING ? { acting: ACTING } : {}) } });
    life.setIdleSet?.([MOCAP.base]);
    life.setArmClearance(armRoomNow, { instant: true });
    if (life.actingReady) await life.actingReady;
    if (life.tracksReady) await life.tracksReady;
    await life.clipsReady; await life.preloadClips();
    life.setFidgets?.(false);
    for (const u of Object.values(trackUrl)) await life.preload(null, u);
    return life;
  }
  function fire(life, ev) {
    if (ev.emotion) { life.setEmotion(ev.emotion, { quiet: !ev.entry }); life.setIdleSet?.([MOCAP.base]); }
    if (ev.act) life.act(ev.act);
    if (ev.emote) life.playEmote(ev.emote, null, ev.noBody ? { noBody: true } : undefined);
    if (ev.say) life.say(null, trackUrl[ev.say]);
    if (ev.look !== undefined) life.lookAt(lookPoint(ev.look));
    if (ev.layer) life.setLayer(ev.layer[0], ev.layer[1]);
    if (ev.clip && life.list().clips.some((c) => c.id === ev.clip)) life.playClip(ev.clip);
    if (ev.giggle) life.giggle({ ...ev.giggle });
  }
  function baseAction() {
    return (mixer._actions || []).find((a) => a.getClip().name === MOCAP.base && a.loop === THREE.LoopRepeat && a.isRunning()) || null;
  }
  function step(r, rate = r.rate) {
    while (r.ei < r.events.length && r.events[r.ei].t <= r.now + 1e-9) fire(r.life, r.events[r.ei++]);
    const dt = STEP * rate;
    mixer.update(dt); r.life.update(dt); r.now += dt; r.steps++;
    if (r.steps > 0 && !r.repinned && r.now > 0.2) {
      const a = baseAction();
      if (a && a.getEffectiveWeight() < 1e-4) {
        const L = a.getClip().duration, endPerf = (r.frames - 1) / TUBE.fps * r.rate;
        a.time = (((L - (endPerf - r.now)) % L) + L) % L;
        r.repinned = true;
      }
    }
  }
  async function start(clip) {
    const r = await startRun(clip);
    if (!HM) return r;
    HM.setState(REST_HAIR);
    if (!r.def.loops || HAIR_PREROLL <= 0) return r;
    const last = (r.frames - 1) * SUB;
    for (let k = 0; k < HAIR_PREROLL; k++) {
      const rr = k === 0 ? r : await startRun(clip);
      while (rr.steps < last) { step(rr); hairStep(rr); }
    }
    return startRun(clip);
  }
  async function startRun(clip) {
    let def = PERFORMANCES[clip];
    if (!def) throw new Error('no performance ' + clip);
    if (HM && def.longHair) def = { ...def, ...def.longHair, longHair: undefined };
    run?.life.dispose();
    resetPose();
    const life = await makeLife(def.seed ?? TUBE.seed);
    life.setLayer('blink', false);
    life.lookAt(lookPoint([0, 0]));
    const events = (def.script || []).map((e) => ({ ...e, t: e.t <= 0 ? -TUBE.warm : e.t })).sort((a, b) => a.t - b.t);
    const r = { clip, def, life, frame: -1, now: -TUBE.warm, events, ei: 0, rate: rateOf(def), steps: 0, frames: framesOf(def) };
    life.setLayer('idle', false); life.setLayer('breath', false);
    life.setEmotion('softSmile', { quiet: true });
    const warmSteps = Math.round(TUBE.warm / STEP);
    for (let i = 0; i < warmSteps; i++) step(r, 1);
    const a = baseAction();
    if (!a) throw new Error('base idle ' + MOCAP.base + ' is not running');
    a.time = MOCAP.phase;
    a.setEffectiveWeight(1);
    mixer.update(0); life.update(0);
    r.now = 0; r.steps = 0;
    run = r;
    return r;
  }
  async function makeRest() {
    await start(Object.keys(PERFORMANCES)[0]);
    const s = captureState();
    run.life.dispose(); run = null;
    return s;
  }
  function visibleBox() {
    model.updateMatrixWorld(true);
    const b = new THREE.Box3();
    model.traverse((o) => { if (o.isMesh && o.visible && !o.userData.stageHelper) b.union(new THREE.Box3().setFromObject(o, true)); });
    return b;
  }
  // framed by her default look in the same rest pose, with nothing bought on and no shapes, as the shipped set is
  function frameBox() {
    if (!DEFAULT_LOOK) return visibleBox();
    const worn = outfits.filter((p) => parts.isWorn(p.id)).map((p) => p.id);
    const keepM = new Map(morphNames.map((n) => [n, morphs.getMorph(n)]));
    const keepY = model.position.y;
    const hidden = model.children.filter((c) => !plainChildren.has(c) && c.visible);
    for (const c of hidden) c.visible = false;
    // visibleBox reads each mesh's own switch: hide the bought pieces' meshes too, or their boots set the floor (a
    // tall heel put her 19.5 cm above the tube floor, avwear-1215)
    const hiddenMeshes = [];
    for (const c of hidden) c.traverse((o) => { if (o.isMesh && o.visible) { o.visible = false; hiddenMeshes.push(o); } });
    const covered = [...bodyHidden];
    for (const id of covered) hideBody(id, false);
    for (const n of morphNames) morphs.setMorph(n, 0);
    parts.wearSet(parts.outfitSet(DEFAULT_LOOK.id));
    for (const [n, v] of Object.entries(DEFAULT_LOOK.morphs || {})) morphs.setMorph(n, v);
    model.position.y = baseY + (DEFAULT_LOOK.lift || 0);
    const b = visibleBox();
    model.position.y = keepY;
    parts.wearSet(worn, true);
    for (const [n, v] of keepM) morphs.setMorph(n, v);
    for (const o of hiddenMeshes) o.visible = true;
    for (const c of hidden) c.visible = true;
    for (const id of covered) hideBody(id, true);
    model.updateMatrixWorld(true);
    return b;
  }
  function frameCamera() {
    const b = frameBox();
    const sole = b.min.y, top = b.max.y;
    const ppm = (FRAMING.standingPx || TUBE.standingPx) / (top - sole);
    const cx = (b.min.x + b.max.x) / 2 + TUBE.offsetXPx / ppm;
    return aimCamera(sole, top, ppm, cx);
  }
  function aimCamera(sole, top, ppm, cx) {
    const bottom = sole - (TUBE.h - 1 - (FRAMING.baselineRow || TUBE.baselineRow) + 0.5) / ppm;
    const hM = TUBE.h / ppm, wM = TUBE.w / ppm;
    camera.left = cx - wM / 2; camera.right = cx + wM / 2; camera.bottom = bottom; camera.top = bottom + hM;
    camera.position.set(0, 0, 10); camera.lookAt(0, 0, 0);
    camera.near = 0.05; camera.far = 40;
    camera.updateProjectionMatrix();
    return { sole: +sole.toFixed(4), top: +top.toFixed(4), ppm: +ppm.toFixed(2), centreX: +cx.toFixed(4) };
  }

  resetPose();
  restEye = eyeMid();
  const REST_STATE = await makeRest();
  body.setRest(new Map(allBones.map((b, i) => [b, REST_STATE.q[i].clone()])));
  restoreState(REST_STATE);
  model.updateMatrixWorld(true);
  const PIN_FEET = body.footprint();
  // framed from the rest pose without that room for her arms: the default look's box would otherwise follow her arms out
  // (her left turns further than her right) and set her a few pixels aside in the tube
  let framing;
  if (ARM_ROOM_R > 0) {
    armRoomNow = 0;
    const plain = await makeRest();
    armRoomNow = ARM_ROOM_R;
    restoreState(plain); model.updateMatrixWorld(true);
    framing = frameCamera();
    restoreState(REST_STATE); model.updateMatrixWorld(true);
  } else framing = frameCamera();
  look.update();

  // Room for her head: a bought look can stand taller than the tube (platform boots lift her about 20 cm, a hat or
  // bunny ears add more). Her worn rest pose, hair and head pieces included, keeps HEAD_ROOM pixels above it (a jump
  // lifts her about 30); a look that does not fit is drawn smaller about the same floor row, and her worn soles stand on
  // that row. Looks with nothing bought,
  // the start look among them, keep their framing as before.
  const HEAD_ROOM = 40;
  function shownBox() {
    model.updateMatrixWorld(true);
    const b = new THREE.Box3();
    model.traverseVisible((o) => { if (o.isMesh && !o.userData.stageHelper) b.union(new THREE.Box3().setFromObject(o, true)); });
    return b;
  }
  function fitHead() {
    if (!(addons.wear?.() || []).length) return;
    const b = shownBox();
    const floorRow = (FRAMING.baselineRow || TUBE.baselineRow) + 0.5;
    let ppm = framing.ppm;
    // bought shoes stand on their own soles: those go on the tube's floor row, not the default look's
    let row = floorRow - (b.max.y - b.min.y) * ppm;
    framing.headRow = Math.round(row);
    if (row < HEAD_ROOM) {
      ppm = (floorRow - HEAD_ROOM) / (b.max.y - b.min.y);
      framing.scale = +(ppm / framing.ppm).toFixed(4);
      framing.headRow = HEAD_ROOM;
    }
    const cx = (camera.left + camera.right) / 2;
    Object.assign(framing, aimCamera(b.min.y, framing.top, ppm, cx));
  }

  // her hairstyle: her own updo, or a bought style with its spring stepped by hand (never by the clock)
  const style = typeof rec.hair === 'string' && rec.hair !== 'own' ? rec.hair : null;
  if (style) {
    await addons.setHair(style);
    const hm = addons.hairMotion;
    hm.setAuto(false);
    if (addons.hair() && hm.has() && hm.enabled()) {
      restoreState(REST_STATE);
      model.updateMatrixWorld(true);
      hm.reset();
      hm.settle(HAIR_SETTLE, STEP);
      REST_HAIR = hm.getState();
      HM = hm;
    }
    look.update();
  }
  restoreState(REST_STATE);
  model.updateMatrixWorld(true);
  if (HM) HM.setState(REST_HAIR);
  look.update();
  const TOP0 = camera.top, PPM0 = framing.ppm;
  fitHead();
  // where her body stands against the start look's picture, for the tube's pokes (Core TubePoke): a row y of this look
  // shows the part of her that the start look shows at row y * k + d
  const STAND = (() => {
    const ppm = TUBE.h / (camera.top - camera.bottom);
    const up = model.position.y - (baseY + (DEFAULT_LOOK?.lift || 0));
    return { k: +(PPM0 / ppm).toFixed(4), d: +(PPM0 * (TOP0 - camera.top + up)).toFixed(2) };
  })();

  const ramp = (tt, frames = TUBE.frames) => {
    const [a, b] = TUBE.ramp, end = (frames - 1) / TUBE.fps;
    const s = (x) => { x = Math.max(0, Math.min(1, x)); return x * x * x * (x * (x * 6 - 15) + 10); };
    return s(tt / a) * s((end - tt) / b);
  };
  function poseAt(r) {
    const tt = r.now;
    const tReal = r.steps / 60;
    const pinK = PIN_FEET ? (r.def.pin ? r.def.pin(tt) : 1) : 0;
    body.apply(r.def.body ? (x, k) => r.def.body.call(r.def, x, k) : null, tt, pinK > 0 ? { amount: pinK, feet: PIN_FEET, toes: model.position.y > baseY + 1e-4 } : null);
    const w = ramp(tReal, r.frames);
    if (w < 1) {
      allBones.forEach((b, i) => { b.quaternion.slerp(REST_STATE.q[i], 1 - w); b.position.lerp(REST_STATE.p[i], 1 - w); });
      morphNames.forEach((n, i) => { const v = morphs.getMorph(n); morphs.setMorph(n, v + (REST_STATE.m[i] - v) * (1 - w)); });
    }
    model.updateMatrixWorld(true);
    return w;
  }
  function hairStep(r) {
    if (!HM) return;
    const keep = captureState();
    poseAt(r);
    HM.step(STEP);
    restoreState(keep);
    model.updateMatrixWorld(true);
  }
  const mixState = (a, b, k) => { const o = new Float64Array(a.length); for (let i = 0; i < a.length; i++) o[i] = a[i] + (b[i] - a[i]) * k; return o; };
  function draw(r) {
    const keep = captureState();
    const w = poseAt(r);
    const sim = HM ? HM.getState() : null;
    if (HM) HM.setState(w < 1 ? mixState(sim, REST_HAIR, 1 - w) : sim);
    look.update();
    renderer.setRenderTarget(null);
    renderer.clear();
    renderer.render(scene, camera);
    if (HM) HM.setState(sim);
    restoreState(keep);
    model.updateMatrixWorld(true);
  }
  // the turntable: the rest state (bones, shapes, hair at rest) turned about the vertical, then everything put back as
  // it was, so a performance run in flight carries on untouched
  const YAW0 = model.rotation.y;
  function renderTurn(i) {
    i = ((i | 0) % TURN.steps + TURN.steps) % TURN.steps;
    const keep = captureState();
    const sim = HM ? HM.getState() : null;
    restoreState(REST_STATE);
    model.rotation.y = YAW0 + i * 2 * Math.PI / TURN.steps;
    model.updateMatrixWorld(true);
    if (HM) HM.setState(REST_HAIR);
    look.update();
    renderer.setRenderTarget(null);
    renderer.clear();
    renderer.render(scene, camera);
    model.rotation.y = YAW0;
    restoreState(keep);
    model.updateMatrixWorld(true);
    if (HM) HM.setState(sim);
  }
  async function renderFrame(clip, i) {
    if (clip === TURN.clip) { renderTurn(i); return; }
    if (!PERFORMANCES[clip]) throw new Error('unknown clip ' + clip);
    i = Math.max(0, Math.min(framesOf(PERFORMANCES[clip]) - 1, i | 0));
    if (!run || run.clip !== clip || i < run.frame) await start(clip);
    const target = i * SUB;
    while (run.steps < target) { step(run); hairStep(run); }
    while (run.ei < run.events.length && run.events[run.ei].t <= run.now + 1e-9) fire(run.life, run.events[run.ei++]);
    run.frame = i;
    draw(run);
  }

  // readback: premultiplied RGBA at 2x, boxed down to straight RGBA at the tube size (the shipped set's readback)
  const gl = renderer.getContext();
  const buf = new Uint8Array(W * H * 4);
  const out = new Uint8Array(TUBE.w * TUBE.h * 4);
  function grab() {
    gl.readPixels(0, 0, W, H, gl.RGBA, gl.UNSIGNED_BYTE, buf);
    const f = TUBE.scale, n = f * f, w = TUBE.w, h = TUBE.h;
    for (let y = 0; y < h; y++) {
      for (let x = 0; x < w; x++) {
        let r = 0, g = 0, b = 0, a = 0;
        for (let dy = 0; dy < f; dy++) {
          let s = ((H - 1 - (y * f + dy)) * W + x * f) * 4;
          for (let dx = 0; dx < f; dx++, s += 4) { r += buf[s]; g += buf[s + 1]; b += buf[s + 2]; a += buf[s + 3]; }
        }
        const o = (y * w + x) * 4;
        if (a === 0) { out[o] = out[o + 1] = out[o + 2] = out[o + 3] = 0; continue; }
        out[o] = Math.min(255, Math.round(r * 255 / a)); out[o + 1] = Math.min(255, Math.round(g * 255 / a));
        out[o + 2] = Math.min(255, Math.round(b * 255 / a)); out[o + 3] = Math.round(a / n);
      }
    }
    const fp = FRAMING.fadePx | 0;
    for (let y = Math.max(0, h - fp); y < h; y++) {
      const x0 = (h - 1 - y + 0.5) / fp, k = x0 * x0 * (3 - 2 * x0);
      for (let x = 0; x < w; x++) { const o = (y * w + x) * 4 + 3; out[o] = Math.round(out[o] * k); }
    }
    return out;
  }

  // no compileAsync: it polls on timers, which a hidden web view slows to a crawl; the first frame compiles
  const clips = [...Object.keys(PERFORMANCES).map((name) => ({ name, frames: framesOf(PERFORMANCES[name]) })), { name: TURN.clip, frames: TURN.steps }];
  const glName = (() => { const e = gl.getExtension('WEBGL_debug_renderer_info'); return e ? gl.getParameter(e.UNMASKED_RENDERER_WEBGL) : gl.getParameter(gl.RENDERER); })();
  log('info', `dressed: ${builtin.length} built-in pieces, ${wear.length} bought, hair ${style || 'own'}, ${clips.length} clips, framing ${JSON.stringify(framing)}, gl ${glName}`);
  return { start: false, clips, stand: STAND, renderFrame, grab };
}

// ---- the frame's bytes for the host: deflated where the browser can (zlib, as .NET's ZLibStream reads it), then base64
async function pack(u8) {
  if (typeof CompressionStream === 'function') {
    try {
      const stream = new Blob([u8]).stream().pipeThrough(new CompressionStream('deflate'));
      return { enc: 'deflate', bytes: new Uint8Array(await new Response(stream).arrayBuffer()) };
    } catch { /* raw below */ }
  }
  return { enc: 'raw', bytes: u8 };
}
function b64(u8) {
  let s = '';
  for (let i = 0; i < u8.length; i += 0x8000) s += String.fromCharCode.apply(null, u8.subarray(i, i + 0x8000));
  return btoa(s);
}

let busy = Promise.resolve();
let asked = null;   // the look this page was asked to bake, as text
async function onHost(m) {
  if (m.type === 'bake') {
    // the host sends its order again when the first one may have come before this page listened (WebKitGTK reports the
    // finished load early): the same look twice is one order
    const want = JSON.stringify(m.look || {});
    if (asked === want) return;
    if (job || asked !== null) { post({ type: 'error', msg: 'one look per page' }); return; }
    asked = want;
    try {
      job = await prepare(m.look || {});
      if (job.start) { post({ type: 'baking', start: true }); return; }
      post({ type: 'baking', start: false, w: TUBE.w, h: TUBE.h, fps: TUBE.fps, clips: job.clips, stand: job.stand });
    } catch (e) {
      log('warn', e?.stack || e);
      post({ type: 'error', msg: String(e?.message || e) });
    }
  } else if (m.type === 'frame') {
    if (!job || job.start) { post({ type: 'error', msg: 'nothing to bake' }); return; }
    try {
      await job.renderFrame(m.clip, m.i);
      const { enc, bytes } = await pack(job.grab());
      post({ type: 'frame', clip: m.clip, i: m.i, w: TUBE.w, h: TUBE.h, enc, data: b64(bytes) });
    } catch (e) {
      log('warn', e?.stack || e);
      post({ type: 'error', msg: String(e?.message || e) });
    }
  }
}
host?.addEventListener('message', (e) => {
  const m = e.data;
  if (!m || typeof m.type !== 'string') return;
  busy = busy.then(() => onHost(m)).catch(() => {});
});
post({ type: 'ready', protocol: 1 });
