// Bought packs on demand (lane HAIR): hairstyles from build/hair and wear pieces from build/wear, loaded only when
// asked for and bound to her live skeleton by bone name.
//   ?hair=<id>          one hairstyle from build/hair/index.json (a hex colour like ?hair=d9c6a0 stays a colour);
//                       ?hair=own is her own updo; with no ?hair= the index's "defaults" pick by outfit
//   ?hairmove=0         long hair rides rigidly with the head (no spring step)
//   ?wear=<id>,<id>     wear pieces from build/wear/index.json
//   ?set=<id>           a bought outfit set from build/wear/index.json "sets" (lane CLOTHES): replaces the built-in
//                       outfit it covers; ?wear= pieces go on top of it
// A hairstyle hides her built-in updo; a wear piece hides the home-made pieces it lists in `hides` (the white bra
// and briefs) and shows only while the piece it replaces would show (a worn dress that covers the underwear covers
// it too). The panel gets one section, "Bought packs". With no parameter and no click nothing is fetched and the page
// is exactly as before.
// Materials reuse STAGE's look (stage/look.js createLook): hair gets the same two passes, shader and tint as her own
// hair, and the panel's hair colour drives both. Morph targets on a piece (body shape keys, jawOpen) follow her
// morph values each frame.
import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { MeshoptDecoder } from 'three/addons/libs/meshopt_decoder.module.js';
import { createLook } from '../stage/look.js';
import { createHairSim, HAIR_PARAMS } from './hairsim.js';
import { hairPullFor } from './hairpull.js';
import { dyePiece, readyDye, dyeRule, loadDyeMask } from '../stage/dye.js';
import { placementFor, placementKey } from './placement.js';

const BUILD = new URL('../../build/', import.meta.url);
const HEX = /^#?[0-9a-f]{6}$/i;

export function isHairColourParam(v) { return !!v && HEX.test(v); }

export function createAddons(ctx) {
  const { scene, model, manifest, parts, look, morphs, opts = {}, autoTick = true } = ctx;
  const loader = new GLTFLoader();
  loader.setMeshoptDecoder(MeshoptDecoder);
  const bones = {};
  model.traverse((o) => { if (o.isBone && !bones[o.name]) bones[o.name] = o; });
  const index = { hair: null, wear: null };
  const loaded = { hair: new Map(), wear: new Map() }; // id -> { root, meshes, look, entry }
  const state = { hair: null, wear: new Set(), set: null };
  // piece colours (lane COLOUR): wear id -> '#rrggbb', kept for pieces not loaded yet and put on as each one loads
  const tints = new Map();
  const builtInHair = parts.hair();
  const subLooks = [];
  const listeners = new Set();
  const say = (...a) => console.log('[addons]', ...a);

  // The panel's hair colour drives the bought hair too.
  const baseSetHair = look.setHairColor;
  look.setHairColor = (hex) => { baseSetHair(hex); for (const l of subLooks) l.setHairColor(hex); };

  async function getIndex(kind) {
    if (index[kind]) return index[kind];
    try {
      const r = await fetch(new URL(kind + '/index.json', BUILD), { cache: 'no-store' });
      index[kind] = r.ok ? await r.json() : { items: [] };
    } catch { index[kind] = { items: [] }; }
    return index[kind];
  }

  // Rebind every skinned mesh of a loaded piece to her bones (same names, her inverse bind matrices). Hair bones of a
  // moving style (hair_<chain>_<k>) are not on her skeleton: they are made here, once per piece, under her head bone,
  // with the rest transform their inverse bind matrices give (local = IBM(parent) * inverse(IBM(bone))).
  function bindToHer(root, own = {}) {
    const meshes = [];
    root.updateMatrixWorld(true);
    root.traverse((o) => { if (o.isSkinnedMesh) meshes.push(o); });
    const missing = new Set();
    for (const m of meshes) {
      const ibmOf = new Map(m.skeleton.bones.map((b, i) => [b.name, m.skeleton.boneInverses[i]]));
      for (const b of m.skeleton.bones) {
        if (bones[b.name] || own[b.name] || !b.name.startsWith('hair_')) continue;
        const parentName = b.parent?.name;
        const parent = own[parentName] || bones[parentName];
        if (!parent || !ibmOf.has(parentName)) continue;
        const nb = new THREE.Bone();
        nb.name = 'addon_' + b.name;
        new THREE.Matrix4().copy(ibmOf.get(parentName)).multiply(new THREE.Matrix4().copy(ibmOf.get(b.name)).invert())
          .decompose(nb.position, nb.quaternion, nb.scale);
        parent.add(nb);
        nb.updateMatrixWorld(true);
        own[b.name] = nb;
        (own.__bones ??= []).push(nb);
        own['ibm:' + b.name] = ibmOf.get(b.name);
      }
      for (const [n, i] of ibmOf) if (!own['ibm:' + n]) own['ibm:' + n] = i;
      const list = m.skeleton.bones.map((b) => { const hb = bones[b.name] || own[b.name]; if (!hb) missing.add(b.name); return hb || bones.head; });
      m.bind(new THREE.Skeleton(list, m.skeleton.boneInverses.map((x) => x.clone())), m.bindMatrix.clone());
      m.frustumCulled = false;
      m.castShadow = false;
      m.receiveShadow = true;
    }
    if (missing.size) say('bones not on her skeleton, bound to head:', [...missing].join(', '));
    return meshes;
  }

  // Morphs on a piece follow her values (setMorph writes her meshes; this copies before each draw).
  function followMorphs(mesh) {
    const dict = mesh.morphTargetDictionary;
    if (!dict) return;
    const pairs = Object.entries(dict);
    mesh.onBeforeRender = () => { for (const [n, i] of pairs) mesh.morphTargetInfluences[i] = morphs.getMorph(n) || 0; };
  }

  // One load per file at a time (a preload and a click may ask together), and preload: fetch, parse and build the
  // shaders of several files a few at a time without putting anything on her (the dressing room's loading card).
  const inflight = new Map();
  function load(kind, id) {
    const k = kind + ':' + id;
    if (!inflight.has(k)) inflight.set(k, loadNow(kind, id).finally(() => inflight.delete(k)));
    return inflight.get(k);
  }
  async function preload(kind, ids, at = 4) {
    const q = [...new Set(ids)].filter((id) => !loaded[kind].has(id));
    await Promise.all(Array.from({ length: Math.min(at, q.length) }, async () => { while (q.length) { try { await load(kind, q.shift()); } catch (e) { say('no', kind, e); } } }));
  }
  async function loadNow(kind, id) {
    if (loaded[kind].has(id)) return loaded[kind].get(id);
    const idx = await getIndex(kind);
    const entry = (idx.items || []).find((x) => x.id === id);
    if (!entry) { say(`no ${kind} "${id}" in build/${kind}/index.json`); return null; }
    const url = new URL(kind + '/' + entry.file, BUILD);
    const gltf = await loader.loadAsync(url.href);
    const root = gltf.scene;
    const own = {};
    const meshes = bindToHer(root, own);
    // Only the meshes join her model; the scaffold skeleton of the file is dropped.
    const group = new THREE.Group();
    group.name = `addon_${kind}_${id}`;
    for (const m of meshes) group.add(m);
    model.add(group);
    let sub = null;
    if (kind === 'hair') {
      // STAGE's hair look on these meshes: two passes, the strand shader, the tint. Its head centre uniform is
      // shared with her own look, so the depth cue follows the head bone without a second update.
      sub = createLook(group, { materials: { hair: 'M_Hair' }, height: manifest.height }, opts);
      sub.hairUniforms.hairHeadC = look.hairUniforms.hairHeadC;
      // No anisotropic highlight on the bought cards: without stored tangents three.js takes the strand direction
      // from UV derivatives, and on this pack's rotated and mirrored card islands the anisotropic lobe turned whole
      // curls into glassy sheets reflecting the room (lanes/HAIR-proof/work/diag/vera_diag2.jpg). Isotropic is clean.
      for (const m of sub.hairMats) { m.anisotropy = 0; m.needsUpdate = true; }
      sub.setHairColor(look.hairColor() || manifest.hair?.[0]?.defaultColor || '#d9c6a0');
      subLooks.push(sub);
      if (sub.hairUniforms?.hairPull) sub.hairUniforms.hairPull.value = pull.value;
    } else {
      sub = createLook(group, { materials: {} }, opts);
      // A garment that carries the skin that shows (shoes carry the foot) names it SKIN_BODY: it wears her own body
      // skin material, the same object her torso and feet use, so tone and the skin look match (lane CLOTHES).
      const skin = bodySkinMaterial();
      group.traverse((o) => {
        if (!o.isMesh) return;
        const mats = Array.isArray(o.material) ? o.material : [o.material];
        if (mats.some((m) => (m?.name || '').startsWith('SKIN_BODY'))) o.userData.wearMaterial = 'SKIN_BODY';
        const out = mats.map((m) => ((m?.name || '').startsWith('SKIN_BODY') && skin ? skin : m));
        o.material = Array.isArray(o.material) ? out : out[0];
      });
    }
    group.traverse((o) => { if (o.isMesh) { o.castShadow = kind === 'wear'; followMorphs(o); } });
    // an open shoe's skin foot takes a net shell that shows with the fishnets (stage/footnet.js, through parts)
    if (kind === 'wear' && (entry.zones || []).includes('feet') && parts.netShell) {
      const feet = [];
      group.traverse((o) => { if (o.isSkinnedMesh && !o.userData.netShell && /^SKIN_BODY/.test(o.userData.wearMaterial || '')) feet.push(o); });
      for (const o of feet) parts.netShell(o);
    }
    // a piece coloured by a painted mask brings it before it shows (lane COLOUR)
    const dmask = kind === 'wear' ? dyeRule('w:' + id)?.mask : null;
    if (dmask) await loadDyeMask(THREE, dmask, new URL('wear/', BUILD)).catch((e) => say(`colour mask of ${id} did not load: ${e?.message || e}`));
    if (kind === 'wear' && tints.get(id)) dyePiece(THREE, group, 'w:' + id, tints.get(id));
    else if (kind === 'wear' && ctx.prepare) readyDye(THREE, group, 'w:' + id);   // in the room, where a colour can be picked
    const rec = { group, meshes, look: sub, entry, sim: null, ownBones: own.__bones || [] };
    // Soft movement: chains from the file's mesh extras, colliders from the index.
    const chainsMeta = gltf.parser.json.meshes?.[0]?.extras?.hairChains;
    if (kind === 'hair' && chainsMeta?.length) {
      try {
        const chains = chainsMeta.map((c) => ({
          name: c.name,
          bones: c.bones.map((n) => own[n]),
          bind: c.bones.map((n) => new THREE.Vector3().setFromMatrixPosition(new THREE.Matrix4().copy(own['ibm:' + n]).invert())),
        })).filter((c) => c.bones.every(Boolean));
        rec.sim = createHairSim({
          model, chains, colliders: idx.colliders, params: motion.params,
          bone: (n) => bones[n], ibm: (n) => own['ibm:' + n],
        });
        rec.sim.reset();
      } catch (e) { say('hair movement off for', id, e); rec.sim = null; }
    }
    group.visible = false;
    // Its shaders are built off the main thread before it is first drawn (the room passes prepare).
    if (ctx.prepare) { try { await ctx.prepare(group); } catch { /* built on its first frame */ } }
    loaded[kind].set(id, rec);
    if (kind === 'wear') placeByHair(rec);
    return rec;
  }

  // A head piece whose index entry has `byHair` (placement.js) moves to the placement of the worn hairstyle. The move
  // is made on the vertices in her bind space: a skinned mesh's own transform is cancelled by its bind matrix. The
  // built positions and normals are kept, so every change starts from the file and repeated changes never drift.
  function placeByHair(rec) {
    if (!rec?.entry?.byHair) return;
    const m = placementFor(rec.entry, state.hair);
    const key = placementKey(m);
    if (rec.placed === key) return;
    rec.placed = key;
    const move = m ? new THREE.Matrix4().fromArray(m) : null;
    const v = new THREE.Vector3();
    for (const mesh of rec.meshes) {
      const g = mesh.geometry;
      const pos = g.attributes.position;
      const nor = g.attributes.normal;
      g.userData.builtPos ??= pos.array.slice();
      if (nor) g.userData.builtNor ??= nor.array.slice();
      pos.array.set(g.userData.builtPos);
      if (nor) nor.array.set(g.userData.builtNor);
      if (move) {
        // bindMatrix itself, inverted: in "attached" mode three.js keeps bindMatrixInverse equal to the mesh's current
        // world matrix inverse, so once she stands lifted in the scene it no longer undoes the bind matrix
        const local = new THREE.Matrix4().copy(mesh.bindMatrix).invert().multiply(move).multiply(mesh.bindMatrix);
        const turn = new THREE.Matrix3().getNormalMatrix(local);
        for (let i = 0; i < pos.count; i++) { v.fromBufferAttribute(pos, i).applyMatrix4(local); pos.setXYZ(i, v.x, v.y, v.z); }
        if (nor) for (let i = 0; i < nor.count; i++) { v.fromBufferAttribute(nor, i).applyMatrix3(turn).normalize(); nor.setXYZ(i, v.x, v.y, v.z); }
      }
      pos.needsUpdate = true;
      if (nor) nor.needsUpdate = true;
      g.computeBoundingBox();
      g.computeBoundingSphere();
    }
  }

  // ----- what shows
  const hairEntry = () => (state.hair ? loaded.hair.get(state.hair) : null);
  function applyHair() {
    for (const [id, rec] of loaded.hair) rec.group.visible = id === state.hair;
    parts.setHair(state.hair ? '__bought__' : builtInHair);
    for (const w of loaded.wear.values()) placeByHair(w);
    const rec = hairEntry();
    if (rec?.sim) { if (motion.enabled) rec.sim.reset(); else rec.sim.rest(); }
    motion.last = null;
    updatePull();
  }

  // ----- the hair's depth pull over worn cloth (hairpull.js, lane HAIRCLIP): the largest value among the pieces that
  // show now, bought or built-in, on her own hair and every bought style. It changes in the same frame as the clothes.
  const pull = { value: 0 };
  function updatePull() {
    const ids = [];
    for (const [id, rec] of loaded.wear) if (rec.group.visible) ids.push(id);
    for (const p of parts.list()) if (p.kind === 'outfit' && parts.isShown(p.id)) ids.push(p.id);
    const v = hairPullFor(ids);
    if (v === pull.value) return;
    pull.value = v;
    for (const l of [look, ...subLooks]) if (l.hairUniforms?.hairPull) l.hairUniforms.hairPull.value = v;
  }

  // ----- soft movement of long hair (hairsim.js). The page steps it once a frame, right after the mixer and LIFE
  // and before the render (look.update runs there); the tube bake switches that off and steps it by hand.
  const motion = {
    enabled: opts.hairMove !== false && !(typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches),
    auto: true,
    last: null,
    params: { ...HAIR_PARAMS, rate: opts.hairRate ?? (opts.quality === 'low' ? 60 : HAIR_PARAMS.rate) },
  };
  const curSim = () => hairEntry()?.sim || null;
  const baseLookUpdate = look.update;
  look.update = (...a) => {
    const r = baseLookUpdate?.apply(look, a);
    const sim = curSim();
    if (sim && motion.enabled && motion.auto) {
      const now = performance.now() / 1000;
      const dt = motion.last == null ? 0 : now - motion.last;
      motion.last = now;
      if (dt > 0.25 || dt <= 0) { if (dt > 0.25) sim.reset(); } else sim.step(Math.min(dt, 1 / 20));
    }
    return r;
  };
  // The documented hand-stepping API for lane TUBE (lanes/HAIR.md, "Round 2: movement").
  const hairMotion = {
    has: () => !!curSim(),
    enabled: () => motion.enabled,
    setEnabled(on) { motion.enabled = !!on; const s = curSim(); if (s) { if (on) s.reset(); else s.rest(); } motion.last = null; },
    auto: () => motion.auto,
    setAuto(on) { motion.auto = !!on; motion.last = null; },
    reset() { curSim()?.reset(); motion.last = null; },
    step(dt) { if (motion.enabled) curSim()?.step(dt); },
    settle(seconds = 1, dt = 1 / 60) { const s = curSim(); if (!s || !motion.enabled) return; for (let t = 0; t < seconds - 1e-9; t += dt) s.step(dt); },
    getState: () => curSim()?.getState() || null,
    setState(st) { if (st) curSim()?.setState(st); },
    params: motion.params,
  };
  // ----- wear (lane CLOTHES). A piece worn on its own that only replaces the base underwear (a bikini top) shows while
  // the piece it replaces would show, so a worn dress covers it as it covers the bra. Any other piece, and every piece
  // of a set, shows while worn. A shown piece hides the built-in parts in its `hides` (body parts it carries its own
  // skin for, the underwear it replaces, the built-in shoes). A set (?set=<id>) also hides every built-in outfit piece
  // listed in build/wear/index.json builtInOutfit.setHides, so it replaces the built-in look in one step and
  // gives it back when it comes off. The panel's own outfit state is never changed.
  function bodySkinMaterial() {
    for (const id of ['feet', 'torso', 'legs', 'hands']) {
      let mat = null;
      parts.list().find((p) => p.id === id)?.obj?.traverse((x) => {
        if (mat || !x.isMesh) return;
        const m = Array.isArray(x.material) ? x.material[0] : x.material;
        if (m?.userData?.stageKind === 'skin') mat = m;
      });
      if (mat) return mat;
    }
    return null;
  }
  const baseIds = () => new Set(parts.baseLayer ? parts.baseLayer() : []);
  const outfitLift = (shown) => Math.max(0, ...parts.list().filter((p) => p.kind === 'outfit' && typeof p.lift === 'number' && (shown ? parts.isShown(p.id) : parts.isWorn(p.id))).map((p) => p.lift));
  // The panel (made before the addons) lifts the model for the built-in heels; with ?panel=0 nothing does.
  const panelLifts = typeof document !== 'undefined' && !!document.querySelector('#panel-root .panel-body');
  const lift = { baseY: model.position.y - (panelLifts ? outfitLift(false) : 0), owned: false, morphs: new Set() };
  let lastHideKey = '';
  // ----- what can be worn together (lane CLOTHES round 2, build/wear/index.json `layer`, `zones`, `excludes`, `builtIn`).
  // Every piece covers body zones at one layer (under, legwear, main, over, footwear, accessory). Two pieces on the
  // same layer that share a zone replace each other, and so do two that list each other in `excludes` (pairs the
  // collision measure found crossing). Between bought pieces the one put on last stays. A bought piece never takes a
  // built-in piece off (the panel owns those): it hides it, unless the bought piece is the inner one, which then hides.
  const layerRank = (l) => { const order = index.wear?.rules?.layers || []; const k = order.indexOf(l); return k < 0 ? 99 : k; };
  function ruleOf(id) {
    const e = loaded.wear.get(id)?.entry || (index.wear?.items || []).find((x) => x.id === id);
    if (e) return e;
    const b = index.wear?.builtIn?.[id];
    return b ? { id, ...b } : null;
  }
  function clashes(a, b) {
    if (!a || !b || a.id === b.id) return false;
    if ((a.excludes || []).includes(b.id) || (b.excludes || []).includes(a.id)) return true;
    return !!a.layer && a.layer === b.layer && (a.zones || []).some((z) => (b.zones || []).includes(z));
  }
  function setPieces() {
    const s = state.set && (index.wear?.sets || []).find((x) => x.id === state.set);
    return new Set(s ? s.pieces : []);
  }
  function refreshWear() {
    const inSet = setPieces();
    const hide = new Set(state.set ? index.wear?.builtInOutfit?.setHides || [] : []);
    const base = baseIds();
    const covered = (id) => parts.list().some((p) => p.kind === 'outfit' && parts.isWorn(p.id) && !hide.has(p.id) && (p.hides || []).includes(id));
    const shown = [];
    for (const [id, rec] of loaded.wear) {
      let vis = state.wear.has(id);
      const repl = rec.entry.hides || [];
      if (vis && !inSet.has(id) && repl.length && repl.every((r) => base.has(r))) vis = repl.some((r) => parts.isWorn(r) && !covered(r));
      // a worn built-in piece that clashes with it: the inner of the two stays out of sight
      if (vis) {
        for (const p of parts.list()) {
          if (p.kind !== 'outfit' || !parts.isWorn(p.id) || hide.has(p.id) || covered(p.id)) continue;
          const b = ruleOf(p.id);
          if (!clashes(rec.entry, b)) continue;
          if (layerRank(rec.entry.layer) < layerRank(b.layer)) { vis = false; break; }
          hide.add(p.id);
        }
      }
      rec.group.visible = vis;
      if (vis) shown.push(rec);
    }
    for (const rec of shown) for (const h of rec.entry.hides || []) hide.add(h);
    const key = [...hide].sort().join(',');
    if (key !== lastHideKey) {
      lastHideKey = key;
      for (const p of parts.list()) parts.hideBody(p.id, hide.has(p.id));
    }
    updatePull();
    // Stance: while anything bought is on, the model root height is the page's base plus the largest lift of what
    // shows (built-in heels hidden by a set no longer lift her; flat bought shoes stand on the floor as made), and the
    // morphs a bought shoe names (a heel shape) are held. With nothing bought on, the panel's own lift comes back.
    if (state.wear.size || state.set) {
      let l = outfitLift(true);
      const want = new Map();
      for (const rec of shown) {
        if (typeof rec.entry.lift === 'number') l = Math.max(l, rec.entry.lift);
        for (const [n, v] of Object.entries(rec.entry.shapeMorphs || {})) want.set(n, v);
      }
      model.position.y = lift.baseY + l;
      for (const n of lift.morphs) if (!want.has(n)) morphs.setMorph(n, 0);
      for (const [n, v] of want) { morphs.setMorph(n, v); lift.morphs.add(n); }
      lift.owned = true;
    } else if (lift.owned) {
      for (const n of lift.morphs) morphs.setMorph(n, 0);
      lift.morphs.clear();
      model.position.y = lift.baseY + (panelLifts ? outfitLift(false) : 0);
      lift.owned = false;
    }
  }
  const wearVisibility = refreshWear;
  const applyWear = refreshWear;
  // ----- default hairstyle by outfit (build/hair/index.json "defaults"): with no ?hair= and no pick in the panel,
  // the first rule whose outfit piece is worn picks the style, else her own updo.
  const defaults = { follow: false, busy: false, rules: [], own: 'own' };
  function defaultHair() {
    for (const r of defaults.rules) if (parts.isWorn(r.whenWorn)) return r.hair;
    return null;
  }
  async function followDefaults() {
    if (!defaults.follow || defaults.busy) return;
    const want = defaultHair();
    if ((want || null) === (state.hair || null)) return;
    defaults.busy = true;
    try { await setHair(want, true); } finally { defaults.busy = false; }
  }

  // Outfit changes happen in the panel without an event: check the wear visibility and the default hair every frame
  // (a few comparisons). Callers with their own stoppable render loop (room/boot.js) pass autoTick:false and call step()
  // inside their frame callback so paused or closed rooms run zero background rAF loops.
  const step = () => { if (state.wear.size || state.set || lift.owned) refreshWear(); else updatePull(); if (defaults.follow) followDefaults(); };
  if (autoTick) {
    const tick = () => { step(); requestAnimationFrame(tick); };
    requestAnimationFrame(tick);
  }

  async function setHair(id, byDefault = false) {
    if (!byDefault) defaults.follow = false;
    if (id === defaults.own) id = null;
    if (id) { const rec = await load('hair', id); if (!rec) id = null; }
    state.hair = id || null;
    applyHair();
    emit();
    return hairEntry();
  }

  // Called once by the page: ?hair= wins (?hair=own = her updo); without it the defaults follow the outfit.
  async function start({ hairStyle, wear, set } = {}) {
    if (hairStyle) await setHair(hairStyle);
    else {
      const idx = await getIndex('hair');
      defaults.rules = idx.defaults?.rules || [];
      defaults.own = idx.defaults?.own || 'own';
      defaults.follow = defaults.rules.length > 0;
      await followDefaults();
    }
    // ?set=<id> dresses her in a bought set (build/wear/index.json "sets"); ?wear= pieces go on top of it.
    const setId = set !== undefined ? set : (typeof location !== 'undefined' ? new URLSearchParams(location.search).get('set') : null);
    if (setId) await setSet(setId);
    if (wear) await setWear([...state.wear, ...wear.split(',')]);
  }
  const slotKey = (e) => (e?.slot ? e.slot + (e.sub ? ':' + e.sub : '') : null);
  async function setWear(ids) {
    const want = new Set((ids || []).filter(Boolean));
    for (const id of want) { const rec = await load('wear', id); if (!rec) want.delete(id); }
    // one piece per slot: a later piece in the list replaces an earlier one in the same slot
    const bySlot = new Map();
    for (const id of want) { const k = slotKey(loaded.wear.get(id)?.entry) || 'piece:' + id; bySlot.delete(k); bySlot.set(k, id); }
    // and one piece per layer and zone (or per `excludes` pair): a later piece replaces an earlier one it clashes with
    const kept = [];
    for (const id of bySlot.values()) {
      const e = ruleOf(id);
      for (let i = kept.length - 1; i >= 0; i--) if (clashes(ruleOf(kept[i]), e)) kept.splice(i, 1);
      kept.push(id);
    }
    state.wear = new Set(kept);
    refreshWear();
    emit();
  }
  // A piece put on by hand takes off the worn piece in the same slot (a second pair of shoes, a second bikini top).
  function toggleWear(id) {
    if (state.wear.has(id)) return setWear([...state.wear].filter((x) => x !== id));
    const entry = (index.wear?.items || []).find((x) => x.id === id);
    const k = slotKey(entry);
    const keep = [...state.wear].filter((x) => !k || slotKey(loaded.wear.get(x)?.entry) !== k);
    return setWear([...keep, id]);
  }
  // A set replaces whatever bought pieces were on; setSet(null) takes it off and gives the built-in look back.
  async function setSet(id) {
    const idx = await getIndex('wear');
    const s = id ? (idx.sets || []).find((x) => x.id === id) : null;
    if (id && !s) say(`no set "${id}" in build/wear/index.json`);
    state.set = s ? s.id : null;
    await setWear(s ? s.pieces : []);
  }

  // A colour for a bought piece (hex '#rrggbb', or null for as made), now or when it loads; false when it takes none.
  function setTint(id, hex) {
    if (!dyeRule('w:' + id)) return false;
    if (hex) tints.set(id, hex); else tints.delete(id);
    const rec = loaded.wear.get(id);
    if (rec) dyePiece(THREE, rec.group, 'w:' + id, hex || null);
    return true;
  }

  function emit() { for (const f of listeners) f(); }

  // ----- panel section "Bought packs"
  function attachPanel(panelRoot) {
    const body = panelRoot?.querySelector('.panel-body');
    if (!body) return;
    const el = (tag, attrs = {}, ...kids) => {
      const e = document.createElement(tag);
      for (const [k, v] of Object.entries(attrs)) {
        if (k === 'class') e.className = v; else if (k.startsWith('on')) e.addEventListener(k.slice(2), v); else e.setAttribute(k, v);
      }
      for (const k of kids) if (k != null) e.append(k);
      return e;
    };
    const sec = el('details', { class: 'sec' });
    const qs = typeof location !== 'undefined' ? new URLSearchParams(location.search) : new URLSearchParams();
    sec.open = !!(state.hair || state.wear.size || qs.has('set') || qs.has('wear'));
    sec.append(el('summary', {}, 'Bought packs'));
    const hairSec = [...body.querySelectorAll(':scope > details.sec')].find((d) => d.querySelector('summary')?.textContent === 'Hair');
    if (hairSec) hairSec.after(sec); else body.append(sec);
    const fill = async () => {
      const [hi, wi] = await Promise.all([getIndex('hair'), getIndex('wear')]);
      sec.replaceChildren(sec.firstChild);
      const hairs = hi.items || [];
      if (hairs.length) {
        sec.append(el('div', { class: 'note' }, 'Hairstyle'));
        const row = el('div', { class: 'row' });
        const chips = [];
        const mark = () => { for (const [id, b] of chips) b.classList.toggle('on', (state.hair || null) === id); };
        const add = (id, label, title) => {
          const b = el('button', { class: 'chip', title: title || '', onclick: async () => { b.disabled = true; await setHair(id); b.disabled = false; mark(); } }, label);
          chips.push([id, b]); row.append(b);
        };
        add(null, 'Own updo', 'The hair the model came with');
        for (const h of hairs) add(h.id, h.label || h.id, [h.length, h.notes].filter(Boolean).join(': '));
        sec.append(row);
        listeners.add(mark);
        mark();
      }
      const sets = wi.sets || [];
      if (sets.length) {
        sec.append(el('div', { class: 'note' }, 'Outfit sets'));
        const row = el('div', { class: 'row' });
        const chips = [];
        const mark = () => { for (const [id, b] of chips) b.classList.toggle('on', (state.set || null) === id); };
        const add = (id, label, title) => {
          const b = el('button', { class: 'chip', title: title || '', onclick: async () => { b.disabled = true; await setSet(id); b.disabled = false; mark(); } }, label);
          chips.push([id, b]); row.append(b);
        };
        add(null, 'Off', 'Take the bought set off: the built-in look comes back');
        for (const s of sets) add(s.id, s.label || s.id, s.notes || '');
        sec.append(row);
        listeners.add(mark);
        mark();
      }
      const wears = wi.items || [];
      if (wears.length) {
        sec.append(el('div', { class: 'note' }, 'Wear'));
        const row = el('div', { class: 'row' });
        const chips = [];
        const mark = () => { for (const [id, b] of chips) b.classList.toggle('on', state.wear.has(id)); };
        for (const w of wears) {
          const b = el('button', { class: 'chip', title: w.notes || '', onclick: async () => { b.disabled = true; await toggleWear(w.id); b.disabled = false; mark(); } }, w.label || w.id);
          chips.push([w.id, b]); row.append(b);
        }
        sec.append(row);
        listeners.add(mark);
        mark();
      }
      if (!hairs.length && !wears.length) sec.append(el('div', { class: 'note' }, 'No bought packs built yet.'));
    };
    // The lists are fetched only when the section is opened (or already open from a URL parameter).
    let filled = false;
    const open = () => { if (!filled && sec.open) { filled = true; fill(); } };
    sec.addEventListener('toggle', open);
    open();
  }

  // Dispose a cached, non-worn wear or hair GLB to bound GPU memory on phone/SHM devices.
  function evict(kind, id) {
    if (kind === 'hair' && state.hair === id) return false;
    if (kind === 'wear' && state.wear.has(id)) return false;
    const rec = loaded[kind]?.get(id);
    if (!rec) return false;
    loaded[kind].delete(id);
    rec.group.parent?.remove(rec.group);
    for (const b of rec.ownBones || []) b.parent?.remove(b);
    const subIdx = subLooks.indexOf(rec.look);
    if (subIdx >= 0) subLooks.splice(subIdx, 1);
    const skin = bodySkinMaterial();
    const seenGeo = new Set(), seenMat = new Set(), seenTex = new Set();
    rec.group.traverse((o) => {
      if (o.geometry && !seenGeo.has(o.geometry)) { seenGeo.add(o.geometry); o.geometry.dispose?.(); }
      if (o.userData?.netShell) return;
      const mats = Array.isArray(o.material) ? o.material : (o.material ? [o.material] : []);
      for (const m of mats) {
        if (!m || seenMat.has(m) || m === skin || m.userData?.stageKind === 'skin') continue;
        seenMat.add(m);
        for (const v of Object.values(m)) {
          if (v && v.isTexture && !seenTex.has(v)) { seenTex.add(v); v.dispose?.(); }
        }
        m.dispose?.();
      }
    });
    return true;
  }
  function evictUnworn() {
    let n = 0;
    for (const id of [...loaded.wear.keys()]) if (evict('wear', id)) n++;
    for (const id of [...loaded.hair.keys()]) if (evict('hair', id)) n++;
    return n;
  }

  return {
    setHair, setWear, toggleWear, setSet, attachPanel, start, step, hairMotion, preload, evict, evictUnworn,
    hairPull: () => pull.value, updatePull,
    setTint, tint: (id) => tints.get(id) || null, tintable: (id) => !!dyeRule('w:' + id),
    hair: () => state.hair, wear: () => [...state.wear], set: () => state.set,
    loaded: () => ({ hair: [...loaded.hair.keys()], wear: [...loaded.wear.keys()] }),
    index: getIndex,
    group: (kind, id) => loaded[kind].get(id)?.group || null,
  };
}
