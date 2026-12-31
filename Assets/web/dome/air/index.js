/* ============================================================================
 * dome/air/index.js - the air of the FYP dome (lane B): the floor, the mist,
 * the dust, the bubbles and their pops, the payload effects, the hands and the
 * breathing light. Headset page only; the desktop app never loads it.
 *
 * Its only door to the page is mount() below (the brief's shared contract):
 * lane A's dome/main.js imports this file inside a try/catch and calls
 *
 *   const air = await mount({ THREE, renderer, scene, world, xr, dome, media });
 *   ...
 *   air.dispose();
 *
 * Everything of the room hangs under `world` (the tilt turns it as one); the
 * hands' trails and the payload anchor live in the session's rig, beside the
 * head. Each family asks familyOff('<name>') once (?off=floor,dust,...) and
 * the floor look is the option `floor` (weave | well | rings) the owner cycles
 * with the stick-press picker. Drawing happens on xr.on('frame'); everything is
 * freed on dispose() and on the session's 'end' (and built again on a later
 * 'start' if the page has not disposed the air).
 *
 * A pop (on its own, by a trigger with the ray on a bubble, or by a hand's
 * touch) emits dome.emit('pop', { point, payload, by, hand }) with the point in
 * the world group, scatters a dozen motes there, fires its payload and ticks the
 * hand that popped it.
 *
 * Wave 2: each bubble is dealt its payload at birth and shows it (kinds.js, the
 * DtRH bubble faces), and the pop fires that kind (the event also carries it as
 * `shown`). Three more options for the picker: `spiral` (near | mid | kit |
 * off), `spiralhold` (world | follow) and `subframes` (1 | 2 | 3 | 4 | 6 |
 * gentle). A subliminal's first frame emits dome.emit('subliminal', { point,
 * kind, frames, gentle }) with the point in the world group, where the sound
 * lane plays its snap. Until wave 5 the words were fetched once from the kit
 * server's /__dome/subliminals.json; from wave 5 they come with the preset.
 *
 * Wave 3: `spiralhold` defaults to `follow` (rigid on the line of sight,
 * spiral.js), `subframes` is 2 | 4 | 6 | 9 | 14 | 22 | gentle with 9 the
 * default, and `subflash` (on | off, default on) washes the view for one frame
 * on a subliminal's first frame (flash.js).
 *
 * Wave 4: `spiraldepth` (flat | funnel | deep, default funnel) gives the spiral
 * real depth along the view axis (spiral.js), and `poppics` (plain | faint,
 * default plain) is how strongly a pop's pictures show over a watched tile
 * (curves.js POP_PICTURES). mount's effectsOptions.spirals hands in the Loom
 * param sets a spiral pop weaves, the seam a niche preset sets its weave and
 * colours through. After the owner wore the first cut: a subliminal is always a
 * word (the picture subliminal is retired, curves.js PAYLOADS), and a flash
 * bubble puts up a batch of pictures fixed in the room (flashbatch.js, option
 * `flashcount`: few | some | many, default some) that a trigger press with the
 * ray on one sends away; that click emits dome 'pop' with by 'dismiss', no
 * payload and the picture's place, which is all the sound lane's pop cue needs.
 *
 * The dimming of the room is each family's own (1 - k * dome.dim, k in
 * curves.js DIM_K), never a dark sheet before the eye; every family grows with
 * dome.depth; 'surface' fades every family out over three seconds.
 *
 * Wave 5, the niche presets ("pick a niche and we jump right in"). The air
 * reads dome.preset at mount and again on every dome 'preset' event (the
 * contract of BRIEF-W5: { id, words, veil, palette, ... }, set by lane P before
 * any lane mounts). Its palette repaints every colour the air draws, each a
 * tone of a role (tones.js), easing over about a second (at once on the first
 * preset, before anything has been seen); its words are the subliminals'
 * (dome.preset.words, already resolved by lane P: the pack's or his own set,
 * so this lane no longer asks the kit's words route itself); its veil gives the
 * word a spiral, pink, glitch or flash pop speaks when it lands as a word. With
 * no dome.preset at all the air behaves as `trance`: DtRH's trance pack and
 * paletteFor('trance'), which are the colours and words of before.
 *
 * Lane CLICK (the owner: "sometimes the bubbles arent clickable"): a press goes
 * to what the eye sees on top, not only to what the hand's ray meets first. The
 * flash pictures are drawn over everything (no depth test) at 1.9 to 2.3 m, so
 * a bubble a picture is drawn over, as the eye sees it, is behind that picture
 * for the ray too (the bubbles' raycast turns it down), and a bubble the eye
 * sees uncovered wins over a picture the hand's ray happens to cross on the way
 * (the batch's yieldRay asks visibleBubbleOnRay): the hand sits a little below
 * and aside of the eye, so near a picture's edge the two lines part, and a
 * fading picture the bubble shows through used to take the press. "Covered"
 * means a picture at least BATCH.coverAlpha (0.5) solid that the pointer's ray
 * also crosses (one the ray passes beside leaves the bubble to the press, or the
 * press would fall through both to the tile behind). A press pops the very
 * bubble the ray entered (the raycast's own pick), not the bubble nearest that
 * point. The press log (api.pressLog(), also in stats().press) counts what took
 * every trigger press and, for a press no bubble took, how far the ray passed
 * from the nearest bubble's edge and whether it rested on one a moment before:
 * the numbers to read on the real headset through window.__dome.lanes.air.
 * The director's call after the numbers: the hit is forgiving by angle. A ray
 * passing within BUBBLES.aimMarginDeg (1.5) of a film's edge, seen from the
 * ray's start, is on that bubble for hover (the beam shortens onto it) and for
 * the press; a real entry still beats a near miss, the smallest gap wins among
 * near misses, and a near miss never beats a picture the ray truly meets or a
 * panel it meets nearer.
 *
 * Wave 6, the low motion setting (core/motion.js): every frame the families
 * get frameState.motion, the eased share of full movement (1 in full, 0.5 in
 * low, about a second between), and scale their own speeds or distances by it:
 * the floor's turns and twist, the mist's sway, the dust's swirl and wobble,
 * the bubbles' drift, bob, breathing and the spiral face's spin, and the
 * washes' drip, sag and colour-split. The spiral, the subliminal, the flash and
 * the flash pictures read the shared level, which the setting sets. The hand
 * trails follow his hands and stay; popping, its motes and every press stay.
 * ==========================================================================*/

import * as switches from '../../dtrh/engine/xr/switches.js';
import { packById, PACKS } from '../../dtrh/webhost/packs.js';
import { DEFAULT_PALETTE_ID } from '../core/palette.js';
import { fullPalette, samePalette } from './tones.js';
import { FLOOR_LOOKS, PAYLOADS, breathAt, pickPayload } from './curves.js';
import { createFloor } from './floor.js';
import { createMist } from './mist.js';
import { createDust } from './dust.js';
import { createBubbles } from './bubbles.js';
import { createEffects } from './effects.js';
import { createTrails, createHaptics } from './hands.js';
import { createBreath } from './breath.js';
import { OPTIONS as FX_OPTIONS, OPTION_DEFAULTS as FX_DEFAULTS } from './effects.js';
import { motionK } from '../core/motion.js';

export const FAMILIES = Object.freeze(['floor', 'mist', 'dust', 'bubbles', 'effects', 'trails', 'haptics', 'breath']);
export const SURFACE_S = 3;
const MESH_PARTS = ['floor', 'mist', 'dust', 'bubbles', 'trails', 'breath'];
const PALETTE_PARTS = ['floor', 'mist', 'dust', 'bubbles', 'trails', 'breath', 'effects'];

/**
 * What the air takes from a preset (dome.preset, or the payload of a 'preset' event): { id, palette (all eight
 * roles), words, veil }. Undefined, or a field missing, falls back to DtRH's pack of that id and its palette, and an
 * unknown id to `trance`. Pure (the node tests read it bare).
 */
export function readPreset(p) {
  const id = p && typeof p.id === 'string' && p.id ? p.id : DEFAULT_PALETTE_ID;
  const pack = PACKS.some((k) => k.id === id) ? packById(id) : null;
  const trance = packById(DEFAULT_PALETTE_ID);
  const words = p && Array.isArray(p.words) ? p.words : (pack || trance).words;
  let veil = null;
  if (p && p.veil && typeof p.veil === 'object') veil = p.veil;
  else if (pack) veil = pack.veil;
  else if (!p) veil = trance.veil;
  return { id, palette: fullPalette(p && p.palette, id), words, veil };
}

export async function mount({ THREE, renderer, scene, world, xr, dome, media, rand = Math.random, effectsOptions = null, wordsRoute = true } = {}) {
  if (!THREE || !world || !xr || !dome) throw new Error('dome air: mount needs THREE, world, xr and dome');
  void wordsRoute;          // wave 5: the words come with the preset (lane P resolves his own set); kept so old callers still mount
  const off = {};
  for (const f of FAMILIES) off[f] = switches.familyOff(f);
  const floorLook = switches.option('floor', FLOOR_LOOKS, 'weave');
  // wave 2: the spiral's size and hold, and how many frames a subliminal shows
  for (const name of Object.keys(FX_OPTIONS)) switches.option(name, FX_OPTIONS[name], FX_DEFAULTS[name]);
  let preset = readPreset(dome.preset);   // the preset in force (wave 5)
  let presets = 0;                        // presets applied after the first (the probe's count)

  const subs = [];          // unsubscribe functions for the whole life of the mount
  let parts = null;         // what one session builds and frees
  let disposed = false;
  let clockS = 0;
  let surfaceAt = -1;       // clockS when 'surface' arrived
  let hideAll = false;      // the probe's cost measure
  const popLog = [];        // the last few pops, for the bench
  const head = new THREE.Vector3(), gaze = new THREE.Vector3(), originW = new THREE.Vector3(), upW = new THREE.Vector3();
  const handL = new THREE.Vector3(), handR = new THREE.Vector3();
  const _inv = new THREE.Matrix4(), _q = new THREE.Quaternion(), _ray = new THREE.Ray(), _pl = new THREE.Vector3();
  const hitPts = [new THREE.Vector3(), new THREE.Vector3(), new THREE.Vector3(), new THREE.Vector3()];
  const hitIdx = [-1, -1, -1, -1];   // the bubble each of those hit points belongs to
  let hitCursor = 0;
  const _inv2 = new THREE.Matrix4(), _ray2 = new THREE.Ray(), _eye = new THREE.Vector3(), _cpW = new THREE.Vector3();
  const frameState = { depth: dome.depth, dim: dome.dim, pulse: 0, fade: 1, head, gaze, originWorld: originW, upWorld: upW, t: 0, quiet: false, motion: 1 };

  // ---- pops ----
  function onPop(b, by, hand) {
    const p = parts;
    if (!p) return;
    const point = { x: b.x, y: b.y, z: b.z };
    let payload = null;
    if (p.effects) payload = p.effects.fire(b.payload);   // the kind the bubble showed (kinds.js)
    if (p.dust) p.dust.scatter(point, clockS);
    const data = { point, payload, shown: b.payload, by, hand: hand || null };
    if (p.haptics) p.haptics.onPop(data);
    popLog.push({ by, hand: hand || null, shown: b.payload, payload, at: Math.round(clockS * 10) / 10 });
    if (popLog.length > 12) popLog.shift();
    dome.emit('pop', data);
  }

  // ---- a subliminal's first frame: tell the page (the sound lane's snap plays at it) ----
  const subPoint = new THREE.Vector3();
  function onSubliminal(info, worldPos) {
    subPoint.copy(worldPos);
    world.worldToLocal(subPoint);
    dome.emit('subliminal', { point: { x: subPoint.x, y: subPoint.y, z: subPoint.z }, kind: info.kind, frames: info.frames, gentle: info.gentle });
  }

  // ---- a click sent a flash picture away: the page hears it as a pop at the picture's place (the sound lane's pop
  // cue plays there), with no payload and by 'dismiss' so nobody takes it for a bubble ----
  const dismissPoint = new THREE.Vector3();
  function onFlashDismiss(e) {
    if (!e || !e.point) return;
    dismisses++;
    dismissPoint.copy(e.point);
    world.worldToLocal(dismissPoint);
    const data = { point: { x: dismissPoint.x, y: dismissPoint.y, z: dismissPoint.z }, payload: null, shown: null, by: 'dismiss', hand: e.hand || null };
    popLog.push({ by: 'dismiss', hand: data.hand, shown: null, payload: null, at: Math.round(clockS * 10) / 10 });
    if (popLog.length > 12) popLog.shift();
    dome.emit('pop', data);
  }

  function popNearestGaze(by = 'ray', hand = null) {
    const p = parts;
    if (!p || !p.bubbles) return null;
    const f = p.bubbles.field;
    let best = -1, bd = -2;
    for (const b of f.list) {
      if (b.state !== 'live' && b.state !== 'grow') continue;
      const dx = b.x - head.x, dy = b.y - head.y, dz = b.z - head.z;
      const L = Math.hypot(dx, dy, dz) || 1;
      const dot = (dx * gaze.x + dy * gaze.y + dz * gaze.z) / L;
      if (dot > bd) { bd = dot; best = b.i; }
    }
    return best >= 0 ? f.popAt(best, by, hand, onPop) : null;
  }

  // ---- lane CLICK: is the point t along a world-group ray covered, as the eye sees it, by a flash picture that the
  // pointer's own ray (rayW, world) also crosses? A picture the eye sees over the bubble but the ray passes beside
  // leaves the bubble to the press: otherwise the press would fall through both to the tile behind ----
  let _castW = null, _yieldW = null;
  function coveredAt(rayL, t, rayW, nearB = null) {
    const p = parts;
    const B = p && p.effects && p.effects.batch;
    if (!B || !B.mesh || !B.mesh.visible) return false;
    // a near miss is judged at the bubble itself (the ray's point beside it is not what the eye looks at)
    if (nearB) _cpW.set(nearB.x, nearB.y, nearB.z).applyMatrix4(world.matrixWorld);
    else _cpW.copy(rayL.direction).multiplyScalar(t).add(rayL.origin).applyMatrix4(world.matrixWorld);
    xr.head.getWorldPosition(_eye);
    return !!B.covers(_eye, _cpW, undefined, rayW);
  }
  const acceptCast = (b, t, near) => !coveredAt(_ray, t, _castW, near ? b : null);
  const acceptYield = (b, t) => !coveredAt(_ray2, t, _yieldW);
  /**
   * True when a world ray ENTERS a bubble the eye sees uncovered (the flash batch's yieldRay). Only a real entry: a
   * picture the ray truly meets is not stepped aside from for a bubble the ray only passes near.
   */
  function visibleBubbleOnRay(worldRay) {
    const p = parts;
    if (!p || !p.bubbles || !worldRay) return false;
    _inv2.copy(world.matrixWorld).invert();
    _ray2.copy(worldRay).applyMatrix4(_inv2);
    _yieldW = worldRay;
    return !!p.bubbles.field.nearestToRay(_ray2.origin, _ray2.direction, acceptYield, 0);
  }

  // ---- the bubbles as a ray target: the session casts every pointer at them, nearest first ----
  function bubbleRaycast(raycaster, intersects) {
    const p = parts;
    if (!p || !p.bubbles) return;
    _inv.copy(world.matrixWorld).invert();
    _ray.copy(raycaster.ray).applyMatrix4(_inv);
    _castW = raycaster.ray;
    const hit = p.bubbles.field.nearestToRay(_ray.origin, _ray.direction, acceptCast);
    if (!hit) return;
    // a near miss (BUBBLES.aimMarginDeg) never beats a flash picture the ray truly meets: that picture is drawn on top
    if (hit.near && pictureOnRay(raycaster.ray.origin, raycaster.ray.direction)) return;
    const k = hitCursor++ % hitPts.length;
    const pt = hitPts[k];
    hitIdx[k] = hit.bubble.i;
    pt.copy(_ray.direction).multiplyScalar(hit.t).add(_ray.origin).applyMatrix4(world.matrixWorld);
    intersects.push({ distance: raycaster.ray.origin.distanceTo(pt), point: pt, object: p.bubbles.mesh });
  }
  function bubbleRay(evt) {
    if (!evt || !parts || !parts.bubbles) return false;
    if (evt.phase === 'hover') { if (evt.pointerId === 0 || evt.pointerId === 1) hoverAt[evt.pointerId] = nowMs(); return false; }
    if (evt.phase !== 'down' || !evt.point) return false;
    const f = parts.bubbles.field;
    // the bubble the ray entered at this very point (the raycast's own pick), else the one nearest the point
    let b = null;
    for (let k = 0; k < hitPts.length && !b; k++) {
      const c = hitIdx[k] >= 0 ? f.list[hitIdx[k]] : null;
      if (c && (c.state === 'live' || c.state === 'grow') && hitPts[k].distanceToSquared(evt.point) < 1e-10) b = c;
    }
    if (!b) { _pl.copy(evt.point); world.worldToLocal(_pl); b = f.nearestTo(_pl); }
    if (!b) return false;
    f.popAt(b.i, 'ray', evt.hand || null, onPop);
    rayPops++;
    return true;   // the press was ours: the tile behind never sees it
  }

  // ---- the press log (lane CLICK): what took each trigger press, for the real headset through window.__dome ----
  // Heard after the session's own selectstart listener (registered at boot), so the press has been handed out by then.
  const MISS_EDGES = [0.5, 1, 2, 4];   // degrees from the nearest bubble's edge, for a press no bubble took
  const press = { presses: 0, bubble: 0, picture: 0, other: 0, bubbleThroughPicture: 0, coveredBubble: 0, hoverLost: 0,
    missDeg: [0, 0, 0, 0, 0], last: [] };
  let rayPops = 0, dismisses = 0, seenPops = 0, seenDismisses = 0;
  const hoverAt = [-1e9, -1e9];
  const nowMs = () => (typeof performance !== 'undefined' ? performance.now() : Date.now());
  const frameNow = typeof xr.now === 'function' ? () => xr.now() : nowMs;   // wave 6: the effects' clock (lane FRAMES)
  const _po = new THREE.Vector3(), _pd = new THREE.Vector3(), _pc = new THREE.Vector3(), _pr = new THREE.Ray(), _pi = new THREE.Matrix4();
  function pictureOnRay(o, d) {
    const B = parts && parts.effects && parts.effects.batch;
    if (!B || !B.mesh || !B.mesh.visible) return false;
    B.mesh.updateWorldMatrix(true, false);
    _pi.copy(B.mesh.matrixWorld).invert();
    _pr.origin.copy(o); _pr.direction.copy(d);
    _pr.applyMatrix4(_pi);
    return !!B.pick([_pr.origin.x, _pr.origin.y, _pr.origin.z], [_pr.direction.x, _pr.direction.y, _pr.direction.z]);
  }
  function onSelect(i, ctl, src) {
    const p = parts;
    if (!p || !p.bubbles || !ctl) return;
    press.presses++;
    const popped = rayPops > seenPops, dismissed = dismisses > seenDismisses;
    seenPops = rayPops; seenDismisses = dismisses;
    // the ray as the session cast it: the controller's target-ray pose of the last frame
    _po.setFromMatrixPosition(ctl.matrixWorld);
    _pd.set(0, 0, -1).transformDirection(ctl.matrixWorld);
    const onPic = pictureOnRay(_po, _pd);
    const entry = { took: 'other', hand: (src && src.handedness) || null, at: Math.round(clockS * 10) / 10, missDeg: null, hoverMs: null, covered: false };
    if (popped) { entry.took = 'bubble'; press.bubble++; if (onPic) press.bubbleThroughPicture++; }
    else if (dismissed || onPic) { entry.took = 'picture'; press.picture++; }
    else {
      press.other++;
      let best = Infinity;
      for (const b of p.bubbles.field.list) {
        if (b.state !== 'live' && b.state !== 'grow') continue;
        _pc.set(b.x, b.y, b.z).applyMatrix4(world.matrixWorld).sub(_po);
        const L = _pc.length();
        if (!(L > 1e-6)) continue;
        const ang = Math.acos(Math.max(-1, Math.min(1, _pc.dot(_pd) / L)));
        const edge = Math.asin(Math.min(1, (b.r * Math.max(0.6, b.scale)) / L));   // from the film's edge
        best = Math.min(best, (ang - edge) * 180 / Math.PI);
      }
      if (Number.isFinite(best)) {
        entry.missDeg = Math.round(best * 10) / 10;
        let k = 0;
        while (k < MISS_EDGES.length && best >= MISS_EDGES[k]) k++;
        press.missDeg[k]++;
      }
      // the ray met a bubble no target took: one a picture is drawn over (turned down on purpose)
      _inv2.copy(world.matrixWorld).invert();
      _ray2.origin.copy(_po); _ray2.direction.copy(_pd); _ray2.applyMatrix4(_inv2);
      if (p.bubbles.field.nearestToRay(_ray2.origin, _ray2.direction)) { entry.covered = true; press.coveredBubble++; }
      const ago = nowMs() - (hoverAt[i] == null ? -1e9 : hoverAt[i]);
      if (ago < 2000) entry.hoverMs = Math.round(ago);
      if (ago < 250) press.hoverLost++;
    }
    press.last.push(entry);
    if (press.last.length > 8) press.last.shift();
  }
  const pressLog = () => ({ ...press, missDeg: press.missDeg.slice(), missEdgesDeg: MISS_EDGES, last: press.last.map((e) => ({ ...e })) });

  function build() {
    if (parts || disposed) return;
    const p = {};
    const palette = preset.palette;   // every family is built in the preset's colours (no ease: nothing was on screen)
    if (!off.floor) { p.floor = createFloor({ THREE, look: switches.optionValue('floor') || floorLook, palette }); world.add(p.floor.mesh); }
    if (!off.mist) { p.mist = createMist({ THREE, palette }); world.add(p.mist.mesh); }
    if (!off.dust) { p.dust = createDust({ THREE, rand, palette }); world.add(p.dust.mesh); }
    if (!off.breath) { p.breath = createBreath({ THREE, palette }); world.add(p.breath.mesh); }
    if (!off.bubbles) {
      p.bubbles = createBubbles({ THREE, rand, palette, pickKind: (d) => pickPayload(d, rand, false), ...((effectsOptions && effectsOptions.bubbleOptions) || {}) });
      p.bubbles.mesh.raycast = bubbleRaycast;
      world.add(p.bubbles.mesh);
      p.offRay = xr.addRayTarget({ object3D: p.bubbles.mesh, onRay: bubbleRay });
    }
    if (!off.effects) {
      // wave 6 (lane FRAMES): the effects animate on the kit's frame clock (xr.now(), the XR frame's time while presenting)
      p.effects = createEffects({ THREE, xr, dome, media, rand, renderer, scene, world, onSubliminal, onFlashDismiss, palette,
        flashYield: visibleBubbleOnRay, now: frameNow, ...(effectsOptions || {}) });
      p.effects.setWords(preset.words, 'preset:' + preset.id);
      p.effects.setVeil(preset.veil);
      p.effects.mount();
    }
    if (!off.trails) { p.trails = createTrails({ THREE, xr, renderer, palette }); xr.rig.add(p.trails.mesh); }
    if (!off.haptics) p.haptics = createHaptics({ xr, dome });
    p.offFloorOpt = switches.onOption('floor', (v) => { if (p.floor) p.floor.setLook(v); });
    // the press log hears each trigger press after the session has handed it out
    p.offSelect = [];
    if (renderer && renderer.xr && typeof renderer.xr.getController === 'function') {
      for (const i of [0, 1]) {
        const c = renderer.xr.getController(i);
        if (!c || typeof c.addEventListener !== 'function') continue;
        const fn = (e) => { try { onSelect(i, c, e && e.data); } catch (err) { /* the log never stops a press */ } };
        c.addEventListener('selectstart', fn);
        p.offSelect.push(() => c.removeEventListener('selectstart', fn));
      }
    }
    parts = p;
  }

  function teardown() {
    if (!parts) return;
    const p = parts;
    parts = null;
    for (const f of [p.offFloorOpt, p.offRay, ...(p.offSelect || [])]) { try { if (f) f(); } catch (e) { /* ignore */ } }
    if (p.effects) { try { p.effects.unmount(); } catch (e) { /* ignore */ } }
    for (const k of [...MESH_PARTS, 'haptics']) { try { if (p[k]) p[k].dispose(); } catch (e) { /* ignore */ } }
  }

  function meshesOf(p) {
    const out = [];
    for (const k of MESH_PARTS) if (p[k] && p[k].mesh) out.push(p[k].mesh);
    if (p.effects) out.push(...p.effects.meshes());
    return out;
  }

  function handPoint(side, v) {
    const g = xr.hands && xr.hands[side];
    if (!g || !g.visible || g.userData.tracked === false) return null;
    g.getWorldPosition(v);
    return world.worldToLocal(v);
  }

  function frame(dt) {
    if (!parts) return;
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    clockS += step;
    // the head, its gaze and the room's up, in the world group (the tilt turns the world, not the head)
    xr.head.getWorldPosition(originW);
    head.copy(originW);
    world.worldToLocal(head);
    xr.head.getWorldDirection(gaze);
    world.getWorldQuaternion(_q);
    gaze.applyQuaternion(_q.invert()).normalize();
    upW.set(0, 1, 0).applyQuaternion(world.getWorldQuaternion(_q));
    frameState.depth = dome.depth;
    frameState.dim = dome.dim;
    frameState.pulse = breathAt(clockS);
    frameState.fade = surfaceAt < 0 ? 1 : Math.max(0, 1 - (clockS - surfaceAt) / SURFACE_S);
    frameState.quiet = surfaceAt >= 0;
    frameState.t = clockS;
    frameState.motion = motionK();   // wave 6: the share of full movement the ambient families keep (core/motion.js)
    const p = parts;
    const hl = handPoint('left', handL), hr = handPoint('right', handR);
    if (p.floor) p.floor.update(step, frameState);
    if (p.mist) p.mist.update(step, frameState);
    if (p.dust) { p.dust.setHands(hl, hr); p.dust.update(step, frameState); }
    if (p.breath) p.breath.update(step, frameState);
    if (p.bubbles) {
      p.bubbles.update(step, frameState, onPop);
      if (!frameState.quiet) {
        for (const [pt, side] of [[hl, 'left'], [hr, 'right']]) {
          if (!pt) continue;
          const b = p.bubbles.field.touching(pt);
          if (b) p.bubbles.field.popAt(b.i, 'touch', side, onPop);
        }
      }
    }
    if (p.effects) p.effects.tick(step, frameState);
    if (p.trails) p.trails.update(step, frameState);
    if (hideAll) for (const m of meshesOf(p)) m.visible = false;
  }

  subs.push(xr.on('frame', frame));
  subs.push(xr.on('end', teardown));
  subs.push(xr.on('start', build));
  subs.push(dome.on('surface', () => { if (surfaceAt < 0) surfaceAt = clockS; }));

  /**
   * A preset in force: its palette repaints every family (eased over about a second; at once when `instant`, the
   * first preset of the page), its words and veil go to the subliminals. A preset equal to the one in force in
   * palette changes no colour, so the event the page sends once at start (first: true) for the preset the air
   * already mounted with changes nothing.
   */
  function applyPreset(raw, instant = false) {
    const next = readPreset(raw);
    const repaint = !samePalette(preset.palette, next.palette);
    preset = next;
    presets++;
    const p = parts;
    if (!p) return next;     // built in these colours on the next 'start'
    if (repaint) for (const k of PALETTE_PARTS) { try { if (p[k] && p[k].setPalette) p[k].setPalette(next.palette, instant); } catch (e) { /* one family never stops the others */ } }
    if (p.effects) { p.effects.setWords(next.words, 'preset:' + next.id); p.effects.setVeil(next.veil); }
    return next;
  }
  // dome.emit('preset', preset, { first }): `first` (the page's start) paints at once; a later pick eases
  subs.push(dome.on('preset', (raw, meta) => { applyPreset(raw || dome.preset, !!(meta && meta.first)); }));
  build();

  return {
    dispose() {
      if (disposed) return;
      teardown();
      disposed = true;
      for (const f of subs) { try { f(); } catch (e) { /* ignore */ } }
      subs.length = 0;
    },
    api: {
      payloads: PAYLOADS,
      fire: (kind) => (parts && parts.effects ? parts.effects.fire(kind) : null),
      popNearestGaze,
      /** Lane CLICK: what took every trigger press (bubble | picture | other) and, for the others, how near a bubble it was. */
      pressLog,
      cycleFloor: () => switches.cycleOption('floor'),
      /** The preset the air is in now: { id, palette, words (count only), veil }. */
      preset: () => ({ id: preset.id, palette: { ...preset.palette }, words: preset.words.length, veil: preset.veil ? { ...preset.veil } : null, applied: presets }),
      applyPreset: (raw, instant = false) => applyPreset(raw, instant),
      setAllVisible(v) {
        hideAll = !v;
        if (parts && v) for (const m of meshesOf(parts)) m.visible = true;
        return parts ? meshesOf(parts).length : 0;
      },
      get parts() { return parts; },
      stats: () => {
        const p = parts;
        if (!p) return { built: false };
        return {
          families: FAMILIES.filter((k) => !off[k]),
          preset: { id: preset.id, accent: preset.palette.accent, words: preset.words.length, veil: !!preset.veil, applied: presets },
          floor: p.floor ? p.floor.stats() : null,
          dust: p.dust ? p.dust.stats() : null,
          bubbles: p.bubbles ? p.bubbles.stats() : null,
          effects: p.effects ? p.effects.stats() : null,
          trails: p.trails ? p.trails.stats() : null,
          haptics: p.haptics ? p.haptics.stats() : null,
          breath: p.breath ? p.breath.stats() : null,
          pops: popLog.slice(-6),
          press: { presses: press.presses, bubble: press.bubble, picture: press.picture, other: press.other, missDeg: press.missDeg.slice(), hoverLost: press.hoverLost },
        };
      },
    },
  };
}
