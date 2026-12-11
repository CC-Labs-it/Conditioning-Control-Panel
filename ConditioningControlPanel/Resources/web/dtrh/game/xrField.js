/* ============================================================================
 * xrField.js - the bubble field in the headset (VR wave 2).
 *
 * The field (chaosField.js) is DOM in screen px, which an immersive WebXR
 * session cannot show. This module PRESENTS it in the world and feeds the
 * headset's controller rays back into it; it never simulates anything.
 *
 * Reading: chaosField hands its live port through onChaosField(). Every
 * session frame the presenter walks port.live (the very Set the field
 * integrates) and draws each bubble where its b.x / b.y put it, on a patch of
 * a sphere round the rig origin (engine/xr/field/shell.js; it lives in
 * xr.rigLocked, so it rides the fall and the player looks round it). A bubble
 * is one quad and one draw call (engine/xr/field/bubbleMaterial.js): its face
 * is the bubble's own living canvas from bubbleLife.js (uploaded only when
 * that canvas redrew, a few a frame at most) or its own sprite, and the CSS
 * parts (fuse ring, hold ring, halos, glows, label) are drawn by the shader
 * with the CSS colours and proportions (engine/xr/field/looks.js). How a
 * bubble leaves (pop, detonate, drift-off, shatter) is read from the class
 * the field put on its wrap. The Wand's ink, lightning, threads, residue and
 * the rest of fieldFx come through fieldFx.peek(); pop words, bursts, hold
 * rings and ripples through port.listen(); all are drawn calm.
 *
 * Input: the whole shell is ONE ray target (engine/xr/session.js
 * addRayTarget) whose raycast is a single analytic ray-sphere test plus the
 * DOM's own hit rules in px (engine/xr/field/hit.js), so it reports a hit only
 * over a bubble (or anywhere while a hold is captured) and every other ray
 * goes on to the game's own pointer routing untouched. A trigger press on a
 * bubble calls port.press() (the field's pressOn: a treat pops, a live starts
 * its HOLD channel) and returns true so the press never ALSO reaches the
 * page; release over the bubble, or the ray leaving it, calls port.release()
 * (endChannel, exactly as pointerup / pointerleave do). The cursor the field's
 * physics read (The Pull, the Pump, the vibe sweep, the Wand's ink, the
 * thoughts' orbit) is where the active ray meets the shell, in px, both over
 * bubbles and off them (port.setCursorFromRay). While presenting, the unseen
 * DOM field stands aside (port.setDomShown(false)) so no fall-through press
 * can land on a DOM bubble the player cannot see.
 *
 * Lifecycle: autoInstall() is imported by chaosField.js only when the page is
 * not hosted by the desktop app; it waits for xr 'start', draws on 'frame' and
 * on 'end' removes every object and frees every texture.
 *
 * Depth (VR wave 6): the shell became a play VOLUME (engine/xr/field/
 * volume.js). Each bubble keeps the direction its px give it and floats at its
 * own eased distance between 1.3 and 4.5 m, its world size following that
 * distance so its angular size is the flat game's; it is drawn as a real
 * sphere (bubbleMaterial.js: the soap film traced per eye with the face on a
 * billboard inside it), still one draw call. The rabbits, hearts, droplets,
 * materials and the bouncing logos get layered depth in the same shader. The
 * field's drawables are painted back to front by their distance from the head
 * (renderOrder), the one ray target meets each bubble at its own distance and
 * hands the press to the nearest one along the ray, and nothing floats nearer
 * than 1.6 m in the solid angle behind a HUD panel.
 *
 * Effects with depth (VR wave 7): the flat overlay canvas the effects were
 * painted on is gone. engine/xr/field/fxLayer.js places each effect in the
 * volume from the same fieldFx.peek() buffers and port.listen() taps, and this
 * presenter only tells it where things are: fxFind pins a px point to the
 * bubble (live or leaving) or logo drawn there, fxFollow keeps a bolt's end on
 * its bubble while that slot still draws it, and cursorDepth (eased) is how far
 * the active ray met the field, where the ink and the vibe trail are laid.
 * ==========================================================================*/

import { onChaosField } from './chaosField.js';
import { lifeOf } from './bubbleLife.js';
import { motionScale } from '../shared/motion.js';
import { dimLevels } from './fieldFeel.js';
import { SHELL, pxToAngles, anglesToLocal, localToPx, raySphere, pxForDeg, degPerPx }
  from '../engine/xr/field/shell.js';
import { overBubble, nearestOnRay, reachOnRay } from '../engine/xr/field/hit.js';
import { newLook, bubbleLook, exitKindOf, exitLook, dimAt, LOOK_COLORS, LOOK_GEOM } from '../engine/xr/field/looks.js';
import { makeSharedUniforms, makeBubbleMaterial, makeHullGeometry, HULL } from '../engine/xr/field/bubbleMaterial.js';
import { createGlyphAtlas } from '../engine/xr/field/atlas.js';
import { createFxLayer } from '../engine/xr/field/fxLayer.js';
import { createFloatText } from '../engine/xr/field/floatText.js';
import { createDroplets } from '../engine/xr/field/droplets.js';
import { DEPTH, baseDepth, targetDepth, easeDepth, hudFloor, metresForPx, dirFrom, yawDegOf, orderFor,
  PLANES, farPlane, pickPlane, planeDepth, planeSizeK } from '../engine/xr/field/volume.js';
import { familyOff } from '../engine/xr/switches.js';
import { LEGIBILITY } from '../engine/xr/ui/theme.js';
import { sendRipple } from '../engine/xr/hands/ripple.js';
import { createHandFeel } from '../engine/xr/hands/handFeel.js';
import { textBodyKind, makeTextBody, createTumble, driftDepth, poseBody, boxOfMetrics, EM_OF_PICTURE, TEXT3D } from '../engine/xr/text/text3d.js';

/* Hands (VR wave 9, lane H): the grip and the lower face button of either controller cast the Ripple at the
 * point where THAT controller's ray meets the field, through the right-click entry chaosRun already has
 * (engine/xr/hands/ripple.js), and the ripple the field then casts gives that hand xr.haptic(hand, 0.6, 60).
 * Pops, holds and detonations buzz the hand whose ray did them (engine/xr/hands/handFeel.js): a pop made by a
 * press belongs to the pressing hand, any other pop to the hand whose ray meets the field nearest it (within
 * HAND_REACH_PX), and a hold to the hand holding it. placeOf(bubbleId) below answers where a bubble floats in
 * rig space, read-only, for the sound and effects lanes. */
const RIPPLE_BUTTONS = new Set(['grip', 'a']);
const RIPPLE_HAPTIC = Object.freeze({ v: 0.6, ms: 60, windowS: 2.5 });   // the skipping stone's two more waves (1 s apart) buzz too
const HAND_REACH_PX = 140;

// bubble ids: stable for a bubble's life, across sessions (the field's bubbles carry none of their own)
const bubbleIds = new WeakMap();
let bubbleIdSeq = 0;
/** The id placeOf() answers for one of the field's bubble objects (made on first ask). */
export function bubbleIdOf(b) {
  if (!b || typeof b !== 'object') return null;
  let id = bubbleIds.get(b);
  if (id == null) { id = ++bubbleIdSeq; bubbleIds.set(b, id); }
  return id;
}
let livePresenter = null;   // the mounted presenter, for placeOf()
/**
 * Where a bubble floats right now, in RIG space (the xr.rig's own frame), as a new { x, y, z }, or null when
 * nothing draws it. ref is a bubble id (bubbleIdOf), one of the field's bubble objects, or a field px point
 * { x, y } (the bubble drawn nearest that point within its radius: a 'dtrh:feel' pop carries only x and y, and
 * the popped bubble is still drawn for the rest of that frame). Read-only: never changes where anything is.
 */
export function placeOf(ref) {
  return livePresenter ? livePresenter.placeInRig(ref) : null;
}

/**
 * The ripple's reach by angle (lane DESCENT, 2026-12-11): how far a bubble drawn at `bubble` (rig space, metres) is
 * from a ripple centred where `centre` lies (rig space, on the reference shell), measured as the angle between the
 * two as seen from `head`, in the shell's px (radPerPx = the radians one field px spans on plane 0), less the
 * difference the bubble's drawn size makes against its field size (drawnPx vs sizePx), so chaosField's own rule
 * `d <= radius + size / 2` reads "the ring's sphere of directions touches what the player sees". Pure; null when
 * either direction is degenerate.
 */
export function rippleReachPx(centre, bubble, head, radPerPx, sizePx, drawnPx) {
  const cx = centre.x - head.x, cy = centre.y - head.y, cz = centre.z - head.z;
  const bx = bubble.x - head.x, by = bubble.y - head.y, bz = bubble.z - head.z;
  const lc = Math.hypot(cx, cy, cz), lb = Math.hypot(bx, by, bz);
  if (!(lc > 1e-6) || !(lb > 1e-6) || !(radPerPx > 0)) return null;
  const cos = Math.max(-1, Math.min(1, (cx * bx + cy * by + cz * bz) / (lc * lb)));
  const angPx = Math.acos(cos) / radPerPx;
  return angPx - ((drawnPx || 0) - (sizePx || 0)) / 2;
}

/** Presenter budget: the most bubble slots, life-canvas uploads a frame, spare textures kept per size. */
export const FIELD_BUDGET = Object.freeze({
  maxSlots: 96,          // live + leaving bubbles drawn at once (the field reaches about 40)
  lifeUploadsPerFrame: 6,
  spareLifeTextures: 6,
  dvdSlots: 8,
  renderOrder: 10,       // the field's band: weather fx 10, droplets 10.01, bubbles / words / logos 10.02..10.97 back to front, fx ribbons 10.98 and sparks 10.985; HUD panels 20
});

/** The sprite things (no soap film: a layered picture instead), by bubble kind. */
export const SPRITE_KINDS = Object.freeze(new Set(['darter', 'heart', 'droplet', 'material']));
const BOB_M = 0.012, BOB_HZ = 0.35;      // a sprite thing's gentle bob
const YAW_RAD = 3.5 * Math.PI / 180;     // and its slow wobble toward the viewer, each way
const LOGO_DEPTH_M = 2.8, THOUGHT_DEPTH_M = 2.0;   // the DVD logo floats far, a text thought (it orbits the cursor) nearer
const POP_EXITS = new Set(['pop', 'popJelly', 'shatter']);
const WORD_NEAREST_M = DEPTH.nearM - DEPTH.wordLeadM - DEPTH.wordRiseM;   // the nearest a pop word ever gets (0.9 m)
const TAU = Math.PI * 2;

const INCOG_PLAIN_SPRITE = '/dtrh/assets/bubbles/bubble.png';   // chaosField's Incognito disguise
const DVD_ART = 'https://ccp.art/announce/dvd.png';
const LABEL_MIN_DEG = LEGIBILITY.minTextDeg;

function parseCssRgb(s) {
  const m = /rgba?\(([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)/.exec(String(s || ''));
  if (m) return [m[1] / 255, m[2] / 255, m[3] / 255];
  const h = /^#([0-9a-f]{6})$/i.exec(String(s || ''));
  if (h) { const n = parseInt(h[1], 16); return [((n >> 16) & 255) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255]; }
  return [1, 0.41, 0.71];
}

function cssSeconds(body, name, dflt) {
  try {
    const st = body && body.style;
    const v = st && (typeof st.getPropertyValue === 'function' ? st.getPropertyValue(name) : st[name]);
    const n = parseFloat(v);
    return isFinite(n) ? n : dflt;
  } catch (e) { return dflt; }
}

function defaultLoadImage() {
  const cache = new Map();
  return function loadImage(url, onSettle) {
    if (!url) return null;
    let e = cache.get(url);
    if (!e) {
      e = { img: null, ok: null, waiters: [] };
      cache.set(url, e);
      try {
        const img = new Image();
        img.crossOrigin = 'anonymous';   // a response without CORS fails to load instead of tainting WebGL
        img.decoding = 'async';
        img.onload = () => { e.ok = true; for (const f of e.waiters.splice(0)) f(true); };
        img.onerror = () => { e.ok = false; for (const f of e.waiters.splice(0)) f(false); };
        img.src = url;
        e.img = img;
      } catch (err) { e.ok = false; }
    }
    if (onSettle) { if (e.ok == null) e.waiters.push(onSettle); else onSettle(e.ok); }
    return e.ok === false ? null : e.img;
  };
}

function pageCanvas(w, h) {
  const c = document.createElement('canvas');
  c.width = w; c.height = h;
  return c;
}

/** A canvas a page script may read back (a cross-origin sprite drawn into it would make WebGL refuse it). */
function canvasIsClean(canvas) {
  try { const c = canvas.getContext('2d'); if (c && c.getImageData) c.getImageData(0, 0, 1, 1); return true; }
  catch (e) { return false; }
}

/**
 * createXrField({ THREE, xr, port?, win?, createCanvas?, loadImage?, resolveUrl?, lifeOf?, motion?, isClean? })
 * Returns { mount(parent), unmount(), tick(dt), setPort(port), target, stats(), root }.
 */
export function createXrField({ THREE, xr, port = null, win = (typeof window !== 'undefined' ? window : null),
  createCanvas, loadImage = defaultLoadImage(), resolveUrl = (u) => u, lifeOf: lifeLookup = lifeOf,
  motion = motionScale, isClean = canvasIsClean, planes = !familyOff('planes') } = {}) {
  const R = SHELL.radiusM;   // the reference distance (DEPTH.refM): the fx layer and the off-bubble cursor
  const root = new THREE.Group();
  root.name = 'xr-field';
  const geometry = makeHullGeometry(THREE);   // one low-poly sphere shared by every bubble and logo
  const shared = makeSharedUniforms(THREE);
  const atlas = createGlyphAtlas({ THREE, createCanvas });
  shared.uAtlas.value = atlas.texture;
  // the field's effects in depth (wave 7): each one pinned to the bubble or logo drawn where the field put it
  // (fxPlace below), or to the ray's eased hit depth, from the same fieldFx buffers and port taps as before
  const fx = createFxLayer({ THREE, renderOrder: FIELD_BUDGET.renderOrder, place: {
    find: (x, y, anc) => fxFind(x, y, anc), follow: (anc) => fxFollow(anc), cursorDepth: () => cursorDepth } });
  const words = createFloatText({ THREE, createCanvas, radius: R,
    floor: (az, el) => floorAt(az, el, R, 3, WORD_NEAREST_M), order: (dist, born) => orderFor(FIELD_BUDGET.renderOrder, dist, born) });
  const drops = createDroplets({ THREE, renderOrder: FIELD_BUDGET.renderOrder + 0.01 });
  root.add(fx.group, words.group, drops.mesh);
  let cursorDepth = R, cursorDepthWant = R;   // how far the active ray met the field (a bubble's depth, else the reference shell)
  const CURSOR_DEPTH_EASE_S = 0.15;

  let mounted = false, parent = null, removeTarget = null, offTap = null, disposed = false;
  let t = 0, frameNo = 0, bindSeq = 0;
  let view = { w: 0, h: 0 };
  let dimStart = -1, dimLv = null;
  let heldMix = 0;
  const _dim = { sat: 1, bright: 1 };
  const _a = { az: 0, el: 0 };
  const _px = { x: 0, y: 0, t: 0 }, _cur = { x: 0, y: 0 }, _v = { w: 0, h: 0 };
  const _flags = { held: false, inputLocked: false };
  const _pk = {};

  // ---- the head and the HUD, read once a frame (the painter's order and the HUD keep-out) ----
  const _invF = new THREE.Matrix4();
  const headL = new THREE.Vector3();          // the head in the root's space
  const hudPose = { x: 0, y: 0, z: 0, yaw: 0 };
  const _dir = { az: 0, el: 0, len: 0 };
  const _p = new THREE.Vector3();
  const _up = new THREE.Vector3();
  function readHead() {
    root.updateWorldMatrix(true, false);   // itself and its parents only (the renderer updates the children)
    _invF.copy(root.matrixWorld).invert();
    if (xr && xr.head && xr.head.matrixWorld) headL.setFromMatrixPosition(xr.head.matrixWorld).applyMatrix4(_invF);
    else headL.set(0, 0, 0);
    // headLocked rides the rig with the head's position and yaw (never pitch); the field sits in rigLocked,
    // whose frame is the rig's, so its local pose is the HUD's pose in the field's frame
    const hl = xr && xr.headLocked;
    if (hl) { hudPose.x = hl.position.x; hudPose.y = hl.position.y; hudPose.z = hl.position.z; hudPose.yaw = yawDegOf(hl.quaternion); }
    shared.uOrigin.value.setFromMatrixPosition(root.matrixWorld);
    shared.uUpW.value.copy(_up.setFromMatrixColumn(root.matrixWorld, 1).normalize());
  }
  /** The HUD floor (metres) for a thing at rig-space direction (az, el radians) about d metres out, radDeg wide each way. */
  function floorAt(az, el, d, radDeg, base = DEPTH.nearM) {
    anglesToLocal(az, el, d, _p);
    dirFrom(_p.x, _p.y, _p.z, hudPose.x, hudPose.y, hudPose.z, _dir);
    return hudFloor(_dir.az, _dir.el, radDeg, hudPose.yaw, base);
  }
  function orderAt(pos, tie) {
    return orderFor(FIELD_BUDGET.renderOrder, Math.hypot(pos.x - headL.x, pos.y - headL.y, pos.z - headL.z), tie);
  }

  // ---- slots: one pooled mesh + material per drawn bubble ----
  const slots = [];          // every slot ever made (bounded by maxSlots)
  const free = [];
  const active = [];         // slots drawing this frame (live or leaving)
  const byBubble = new Map();
  function makeSlot() {
    const mat = makeBubbleMaterial(THREE, shared);
    const mesh = new THREE.Mesh(geometry, mat);
    mesh.frustumCulled = false;
    mesh.visible = false;
    mesh.name = 'xr-bubble';
    root.add(mesh);
    const s = { mesh, mat, look: newLook(), base: newLook(), b: null, seen: 0, exit: null, exitAge: 0,
      life: null, lifeTex: null, lifeRev: -1, lifeStale: 0, sprite: null, tint: [1, 1, 1], ck: {},
      breathDur: 4, breathDelay: 0, spot: 0, hover: 0, seq: 0, url: '',
      mode: 0, phase: 0, depthBase: R, depth: R, drawDepth: R, unit: 0.1, plane: 0, k: 1, kS: 1 };
    slots.push(s);
    return s;
  }

  // ---- textures: one per sprite url (shared), one per living canvas (pooled by size) ----
  const spriteTex = new Map();   // url -> { tex, ok }
  const dirtyUrls = new Set();   // urls whose living canvases turned out unreadable to WebGL
  const cleanUrls = new Set();   // urls already proven readable (the probe reads a pixel back, so once per url)
  const lifePool = new Map();    // 'w x h' -> [CanvasTexture]
  let lifeUploads = 0, lifeUploadsTotal = 0, rr = 0;

  function spriteFor(url) {
    if (!url) return null;
    let e = spriteTex.get(url);
    if (e) return e;
    e = { tex: null, ok: null };
    spriteTex.set(url, e);
    const img = loadImage(resolveUrl(url), (ok) => {
      e.ok = !!ok;
      if (ok && e.tex) e.tex.needsUpdate = true;
    });
    if (img) {
      e.tex = new THREE.Texture(img);
      if ('colorSpace' in e.tex && THREE.SRGBColorSpace) e.tex.colorSpace = THREE.SRGBColorSpace;
      if (e.ok === null && img.complete && (img.naturalWidth || img.width)) e.ok = true;
      if (e.ok) e.tex.needsUpdate = true;
    } else e.ok = false;
    return e;
  }
  function takeLifeTex(canvas) {
    const key = `${canvas.width}x${canvas.height}`;
    const list = lifePool.get(key);
    let tex = list && list.length ? list.pop() : null;
    if (!tex) {
      tex = new THREE.CanvasTexture(canvas);
      if ('colorSpace' in tex && THREE.SRGBColorSpace) tex.colorSpace = THREE.SRGBColorSpace;
      tex.generateMipmaps = false;
      if (THREE.LinearFilter != null) tex.minFilter = THREE.LinearFilter;
    } else {
      // wave 12: a pooled texture still holds its last bubble's picture on the GPU (a flash bubble's face on a whisper
      // bubble, say) until an upload lands, and uploads are budgeted; upload the new canvas now, as a new texture does
      tex.image = canvas;
      tex.needsUpdate = true;
    }
    tex.userData.key = key;
    return tex;
  }
  function giveLifeTex(tex) {
    if (!tex) return;
    const key = tex.userData.key;
    let list = lifePool.get(key);
    if (!list) { list = []; lifePool.set(key, list); }
    if (list.length < FIELD_BUDGET.spareLifeTextures) { tex.image = null; list.push(tex); }
    else tex.dispose();
  }

  function setCol(s, name, arr) {
    if (s.ck[name] === arr) return;
    s.ck[name] = arr;
    s.mat.uniforms[name].value.setRGB(arr[0], arr[1], arr[2], THREE.SRGBColorSpace);
  }

  // the drawn distance of a placed, still-live bubble on plane 0 (null when it has none): what a newcomer stacks in front of
  const placedDepth = (o) => { const q = byBubble.get(o); return q && !q.exit && q.plane === 0 ? q.drawDepth : null; };

  /**
   * The plane a newcomer must share (wave 12), or -1 for its own pick: an escort rides its host's plane (and a host
   * bound after its escort the escort's); a bubble whose centre is born on far bubbles only (in field px, the way the DOM stacks
   * them) goes on the front-most one's plane. Over any plane-0 bubble it stays on plane 0, in front of it.
   */
  function inheritPlane(b) {
    const mate = (b.orbit && b.orbit.host) || b.escort || null;
    if (mate) { const q = byBubble.get(mate); if (q) return q.plane; }
    let best = null;
    for (let i = 0; i < active.length; i++) {
      const q = active[i], o = q.b;
      if (!o || o === b || q.exit) continue;
      if (!(Math.hypot(o.x - b.x, o.y - b.y) < (o.size || 0) / 2)) continue;   // its centre is on that bubble
      if (q.plane === 0) return 0;
      if (!best || q.drawDepth < best.drawDepth) best = q;
    }
    return best ? best.plane : -1;
  }
  /** Seat a freshly bound slot on its plane: its base depth and its direction and size factors. */
  function seatPlane(s, b) {
    const pi = planes ? pickPlane(b, s.seq, inheritPlane(b)) : 0;
    const P = farPlane(pi);
    s.plane = P ? pi : 0; s.k = P ? P.k : 1; s.kS = 1;
    if (!P) { s.depthBase = baseDepth(b, s.seq, port ? port.live : null, placedDepth); return; }
    let d = planeDepth(pi, s.seq);
    // born over a far bubble on this plane: in front of it, as the newer sibling is on top on the flat page
    for (let i = 0; i < active.length; i++) {
      const q = active[i], o = q.b;
      if (!o || o === b || q.exit || q.plane !== pi) continue;
      const reach = ((o.size || 0) + (b.size || 0)) / 2;
      if (Math.hypot(o.x - b.x, o.y - b.y) < reach && d > q.drawDepth - PLANES.stackGapM) d = q.drawDepth - PLANES.stackGapM;
    }
    s.depthBase = Math.max(DEPTH.farM, d);
  }

  // ---- bind a bubble to a slot ----
  function bind(b) {
    if (active.length >= FIELD_BUDGET.maxSlots) return null;
    const s = free.pop() || (slots.length < FIELD_BUDGET.maxSlots ? makeSlot() : null);
    if (!s) return null;
    s.b = b; s.exit = null; s.exitAge = 0; s.seen = frameNo; s.seq = ++bindSeq;
    s.spot = 0; s.hover = 0; s.lifeRev = -1; s.lifeStale = 0;
    // its own place in the volume, held for its life (volume.js says what decides it), on its plane (wave 12)
    seatPlane(s, b);
    s.depth = s.depthBase; s.drawDepth = s.depthBase;
    s.phase = (s.seq * 0.3819660112501051) % 1;
    s.mode = b.spec && SPRITE_KINDS.has(b.spec.kind) && !b.look ? 1 : 0;
    s.mat.uniforms.uMode.value = s.mode;
    s.mat.uniforms.uPhase.value = s.phase * TAU;
    s.tint = parseCssRgb(b.tint || (b.spec && b.spec.tint));
    s.ck.uTint = null;
    setCol(s, 'uTint', s.tint);
    s.mat.uniforms.uFilmCol.value.copy(s.mat.uniforms.uTint.value);
    s.breathDur = cssSeconds(b.body, '--breath-dur', 4);
    s.breathDelay = cssSeconds(b.body, '--breath-delay', 0);
    s.url = b.look ? INCOG_PLAIN_SPRITE : ((b.spec && b.spec.sprite) || '');
    s.sprite = s.url ? spriteFor(s.url) : null;
    const u = s.mat.uniforms;
    // the label, from the shared atlas
    const cell = b.spec && b.spec.label && !b.look ? atlas.cellFor(b.spec.label) : null;
    if (cell) u.uLabel.value.set(cell[0], cell[1], cell[2], cell[3]);
    else u.uLabelA.value = 0;
    s.hasLabel = !!cell;
    s.life = null;
    pickFace(s);
    s.mesh.visible = true;
    active.push(s);
    byBubble.set(b, s);
    return s;
  }

  function releaseSlot(s) {
    if (s.lifeTex) { giveLifeTex(s.lifeTex); s.lifeTex = null; }
    s.life = null;
    s.mat.uniforms.uMap.value = null;
    s.mesh.visible = false;
    if (s.b && byBubble.get(s.b) === s) byBubble.delete(s.b);
    s.b = null; s.exit = null;
    free.push(s);
  }

  /** Choose the face: the living canvas when it is drawing and readable, else the sprite, else the CSS gradient. */
  function pickFace(s) {
    const b = s.b, u = s.mat.uniforms;
    const life = b.look ? null : lifeLookup(b.body);
    if (life && !dirtyUrls.has(s.url) && life.rev > 0) {
      if (s.life !== life) {
        if (s.lifeTex) giveLifeTex(s.lifeTex);
        const clean = cleanUrls.has(s.url) || isClean(life.canvas);
        if (clean) cleanUrls.add(s.url);
        if (!clean) { dirtyUrls.add(s.url); s.lifeTex = null; s.life = null; }
        else { s.life = life; s.lifeTex = takeLifeTex(life.canvas); s.lifeRev = -1; }
      }
      if (s.life) {
        u.uMap.value = s.lifeTex; u.uHasMap.value = 1; u.uGrad.value = 0;
        u.uFace.value = LOOK_GEOM.body * (life.halo ? LOOK_GEOM.halo : 1);
        return;
      }
    } else if (s.life && s.life !== life) {
      giveLifeTex(s.lifeTex); s.lifeTex = null; s.life = null;
    }
    const sp = s.sprite;
    u.uFace.value = LOOK_GEOM.body;
    if (sp && sp.ok && sp.tex) { u.uMap.value = sp.tex; u.uHasMap.value = 1; u.uGrad.value = 0; }
    else if (sp && sp.ok === null) { u.uMap.value = null; u.uHasMap.value = 0; u.uGrad.value = 0; }   // still loading: the body is empty, as on the page
    else { u.uMap.value = null; u.uHasMap.value = 0; u.uGrad.value = 1; }   // no sprite (or it failed): chaosField's own gradient
  }

  // ---- the per-frame draw ----
  const env = { t: 0, m: 1, frozen: false, held: false, breathDur: 4, breathDelay: 0, spot: 0, hover: 0 };
  const _fc = new THREE.Color();

  function updateSlot(s, dtMs) {
    const b = s.b, u = s.mat.uniforms, look = s.look;
    if (!s.exit) {
      // the spotlight eases in and out (.cf-spotlight opacity 0.3 s)
      const spotOn = !!(b.spotEl && !(b.spotEl.classList && b.spotEl.classList.contains('cf-spotlight--out')));
      s.spot += ((spotOn ? 1 : 0) - s.spot) * Math.min(1, dtMs / 300);
      const hov = hoverCount(b) ? 1 : 0;
      s.hover += (hov - s.hover) * Math.min(1, dtMs / 200);
      env.breathDur = s.breathDur; env.breathDelay = s.breathDelay; env.spot = s.spot; env.hover = s.hover;
      bubbleLook(b, env, look);
      pickFace(s);
    } else {
      s.exitAge += dtMs;
      Object.assign(look, s.base);
      if (!exitLook(s.exit, s.exitAge, env.m, look)) return false;
    }
    // where it is: the field's px give the direction; its own eased distance along it (frozen once it leaves)
    pxToAngles(b.x, b.y, view.w, view.h, _a);
    const size = Math.max(1, b.size);
    const dpp = degPerPx(view.w, view.h);
    // a far plane (wave 12) draws the field as a smaller screen further off: the angle and the size times its k
    if (s.k !== 1) { _a.az *= s.k; _a.el *= s.k; s.kS = planeSizeK(s.k, size * dpp); } else s.kS = 1;
    const vSize = size * s.kS;   // the px it spans in view
    if (!s.exit) s.depth = easeDepth(s.depth, targetDepth(b, s.depthBase, t, s.phase, env.m), dtMs / 1000);
    // never nearer than the HUD floor in this direction (a continuous floor, so this never steps)
    const radDeg = vSize * LOOK_GEOM.fuseR * dpp;
    const d = s.exit ? s.drawDepth : Math.max(s.depth, floorAt(_a.az, _a.el, s.depth, radDeg));
    s.drawDepth = d;
    anglesToLocal(_a.az, _a.el, d, s.mesh.position);
    if (s.mode === 1 && env.m > 0) s.mesh.position.y += BOB_M * Math.min(1, env.m) * Math.sin((t * BOB_HZ + s.phase) * TAU);
    // its world size follows its distance: the angular size is the flat game's at every depth (on plane 0)
    const unit = metresForPx(vSize, view.w, view.h, d);
    s.unit = unit;
    s.mesh.scale.setScalar(unit * HULL.radius);
    s.mesh.renderOrder = orderAt(s.mesh.position, s.seq);
    // the look, into the uniforms
    u.uUnit.value = unit;
    u.uPx.value = 1 / vSize;
    u.uFilm.value = look.film;
    u.uYaw.value = s.mode === 1 && env.m > 0 ? YAW_RAD * Math.min(1, env.m) * Math.sin((t * 0.09 + s.phase) * TAU) : 0;
    // the film borrows the state's own glow colour (held, gilded, frozen...), eased so a state change never steps
    const fc = look.glow2A > 0.01 ? look.glow2 : s.tint;
    _fc.setRGB(fc[0], fc[1], fc[2], THREE.SRGBColorSpace);
    u.uFilmCol.value.lerp(_fc, Math.min(1, dtMs / 400));
    u.uOpacity.value = look.opacity;
    u.uBody.value.set(look.bx, look.by);
    u.uSat.value = look.sat; u.uBright.value = look.bright; u.uHue.value = look.hue;
    u.uGlowA.value = look.glowA; u.uGlowW.value = look.glowPx / size;
    setCol(s, 'uGlow2', look.glow2); u.uGlow2A.value = look.glow2A; u.uGlow2W.value = look.glow2Px / size;
    u.uFuse.value = look.fuseFrac; u.uFuseA.value = look.fuseA; setCol(s, 'uFuseCol', look.fuseCol);
    u.uChan.value = look.chan; setCol(s, 'uChanCol', LOOK_COLORS.chan);
    setCol(s, 'uHalo', look.halo); u.uHaloA.value = look.haloA; u.uHaloR.value = look.haloR;
    u.uHaloStops.value.set(look.haloStops[0], look.haloStops[1], look.haloStops[2], look.haloStops[3]);
    setCol(s, 'uRingCol', LOOK_COLORS.shieldRing); u.uRingA.value = look.ringA;
    setCol(s, 'uSpotCol', LOOK_COLORS.spot); u.uSpotA.value = look.spotA; u.uSpotScale.value = look.spotScale;
    if (s.hasLabel) {
      // .cf-bubble-label 1.6rem, never under the legibility floor
      // (on a far plane the floor holds in view: the label takes more of its smaller bubble, never past its face)
      const fontPx = Math.min(size * 0.8, Math.max(LOOK_GEOM.labelPx, pxForDeg(LABEL_MIN_DEG, view.w, view.h) / s.kS));
      u.uLabelSize.value = (atlas.cellPxFor(fontPx) / size) * look.labelScale;
      u.uLabelA.value = look.labelA; setCol(s, 'uLabelCol', look.labelCol);
    } else u.uLabelA.value = 0;
    u.uHover.value = look.hover;
    return true;
  }

  function uploadLives() {
    // a living canvas is uploaded only when it redrew, a few a frame at most, oldest first round the ring
    lifeUploads = 0;
    const n = active.length;
    if (!n) return;
    for (let k = 0; k < n && lifeUploads < FIELD_BUDGET.lifeUploadsPerFrame; k++) {
      const s = active[(rr + k) % n];
      if (s.exit || !s.life || !s.lifeTex) continue;
      if (s.life.rev !== s.lifeRev) {
        s.lifeRev = s.life.rev;
        s.lifeTex.needsUpdate = true;
        lifeUploads++; lifeUploadsTotal++;
      }
    }
    rr = (rr + 1) % Math.max(1, n);
  }

  // ---- logos (Porn DVD, intrusive thoughts): a pooled sphere each, a layered sprite (mode 1), drawn once ----
  const dvdSlots = [];
  const dvdBy = new Map();
  let dvdSeq = 0;
  const DVD_REF_PXS = 320;   // chaosField's logo speed at speed 1, px a second: the tumble's full lean
  function dvdSlotFor(d) {
    let s = dvdBy.get(d);
    if (s) return s;
    s = dvdSlots.find((q) => !q.d);
    if (!s) {
      if (dvdSlots.length >= FIELD_BUDGET.dvdSlots) return null;
      const canvas = (createCanvas || pageCanvas)(512, 256);
      const tex = new THREE.CanvasTexture(canvas);
      if ('colorSpace' in tex && THREE.SRGBColorSpace) tex.colorSpace = THREE.SRGBColorSpace;
      const mat = makeBubbleMaterial(THREE, shared);
      const u = mat.uniforms;
      u.uMap.value = tex; u.uHasMap.value = 1; u.uGrad.value = 0; u.uMode.value = 1; u.uFilm.value = 0;
      u.uFace.value = 1; u.uFaceAR.value.set(1, 0.5);   // the 512 x 256 canvas holds the 190 x 90 box, letterboxed
      u.uGlowA.value = 0; u.uGlow2A.value = 0; u.uHaloA.value = 0; u.uFuse.value = -1; u.uFuseA.value = 0;
      u.uChan.value = -1; u.uRingA.value = 0; u.uSpotA.value = 0; u.uLabelA.value = 0;
      u.uTint.value.setRGB(1, 105 / 255, 180 / 255, THREE.SRGBColorSpace);   // its shadow-glow: .cf-dvd drop-shadow rgba(255,105,180)
      const mesh = new THREE.Mesh(geometry, mat);
      mesh.name = 'xr-logo';
      mesh.frustumCulled = false;
      root.add(mesh);
      // wave 9b (lane T): s.mesh is whichever draws the logo, the hull (today's) or its body (text3d.js), never both
      s = { canvas, ctx: canvas.getContext('2d'), tex, mat, mesh, hull: mesh, body: null, tumble: null, box: { x0: 0, y0: 0, x1: 1, y1: 1, em: 1 },
        px: 0, py: 0, tT: 0, d: null, drawnAs: '', seq: 0 };
      dvdSlots.push(s);
    }
    s.d = d; s.drawnAs = ''; s.seq = ++dvdSeq;
    s.px = d.x; s.py = d.y; s.tT = t;
    if (s.tumble) s.tumble.reset();
    dvdBy.set(d, s);
    return s;
  }
  /** The body this logo wears now (made, reshaped or dropped as option `text` says), or null for today's hull. */
  function dvdBody(s) {
    const kind = textBodyKind();
    const want = kind === 'flat' ? null : kind;
    if (want && !s.body) {
      s.body = makeTextBody(THREE, { map: s.tex, canvasW: 512, canvasH: 256, kind: want, field: shared.uField });
      s.body.setBox(s.box);
      s.body.uniforms.uBody.value.setRGB(0.3, 0.06, 0.18, THREE.SRGBColorSpace);   // a deep plum: .cf-dvd's pink, in shadow
      root.add(s.body.mesh);
      if (!s.tumble) s.tumble = createTumble();
    } else if (want && s.body.kind !== want) s.body.setKind(want);
    const m = want ? s.body.mesh : s.hull;
    if (s.mesh !== m) { m.visible = s.mesh.visible; s.mesh.visible = false; s.mesh = m; }
    if (!want && s.body) { s.body.dispose(); s.body = null; }
    return want ? s.body : null;
  }
  function drawDvd(s, d) {
    const art = d.text ? null : spriteFor(DVD_ART);
    const want = d.text ? `t:${d.text}` : (art && art.ok ? 'img' : art && art.ok === null ? 'wait' : 't:📀 PORN DVD');
    if (want === s.drawnAs || want === 'wait') { s.mesh.visible = want !== 'wait'; return; }
    s.drawnAs = want;
    const c = s.ctx;
    c.clearRect(0, 0, 512, 256);
    if (want === 'img') {
      const img = art.tex.image;
      const iw = img.naturalWidth || img.width || 1, ih = img.naturalHeight || img.height || 1;
      const k = Math.min(512 / iw, 256 / ih);
      c.save(); c.shadowColor = 'rgba(255, 105, 180, 0.6)'; c.shadowBlur = 20;   // .cf-dvd drop-shadow
      c.drawImage(img, (512 - iw * k) / 2, (256 - ih * k) / 2, iw * k, ih * k); c.restore();
      const bx = s.box;   // the body's box: the picture as drawn, its em a part of its height
      bx.x0 = (512 - iw * k) / 2; bx.x1 = (512 + iw * k) / 2; bx.y0 = (256 - ih * k) / 2; bx.y1 = (256 + ih * k) / 2; bx.em = ih * k * EM_OF_PICTURE;
    } else {
      const text = want.slice(2);
      c.save(); c.font = `900 64px 'Segoe UI', system-ui, sans-serif`; c.textAlign = 'center'; c.textBaseline = 'middle';
      c.shadowColor = 'rgba(255, 105, 180, 0.9)'; c.shadowBlur = 24; c.fillStyle = '#ff8fc8';   // .cf-dvd--text
      let px = 64; while (px > 24 && c.measureText(text).width > 492) { px -= 4; c.font = `900 ${px}px 'Segoe UI', system-ui, sans-serif`; }
      c.fillText(text, 256, 128);
      boxOfMetrics(c.measureText(text), 256, 128, px, s.box);   // the body's box: the words as drawn
      c.restore();
    }
    if (s.body) s.body.setBox(s.box);
    s.tex.needsUpdate = true;
    s.mesh.visible = true;
  }
  function updateDvds() {
    const list = port ? port.dvds : null;
    for (const s of dvdSlots) s.keep = false;
    if (list) {
      for (const d of list) {
        const s = dvdSlotFor(d);
        if (!s) continue;
        s.keep = true;
        drawDvd(s, d);
        const body = dvdBody(s);
        if (body) { poseDvdBody(s, d, body); continue; }
        pxToAngles(d.x, d.y, view.w, view.h, _a);
        const want = d.text ? THOUGHT_DEPTH_M : LOGO_DEPTH_M;
        const dep = Math.max(want, floorAt(_a.az, _a.el, want, d.w * 0.5 * degPerPx(view.w, view.h)));
        anglesToLocal(_a.az, _a.el, dep, s.mesh.position);
        const ph = (s.seq * 0.3819660112501051) % 1, mm = Math.min(1, env.m);
        if (mm > 0) s.mesh.position.y += BOB_M * mm * Math.sin((t * BOB_HZ + ph) * TAU);
        const unit = metresForPx(d.w, view.w, view.h, dep);
        s.mesh.scale.setScalar(unit * HULL.radius);
        s.mesh.renderOrder = orderAt(s.mesh.position, s.seq);
        const u = s.mat.uniforms;
        u.uUnit.value = unit; u.uPx.value = 1 / Math.max(1, d.w);
        u.uYaw.value = mm > 0 ? YAW_RAD * mm * Math.sin((t * 0.09 + ph) * TAU) : 0;
      }
    }
    for (const s of dvdSlots) {
      if (s.keep || !s.d) continue;
      dvdBy.delete(s.d); s.d = null; s.mesh.visible = false;
    }
  }
  /**
   * A logo with a body: where the field puts it, at a slow depth of its own round today's (never nearer than 1.2 m
   * or the HUD floor), its world size the flat logo's at that middle depth (so nearer it looks bigger, as a thing
   * does), half turned down the tube and tumbling into its own motion (read from how far it moved, so a thought
   * orbiting the cursor leans round with it).
   */
  function poseDvdBody(s, d, body) {
    pxToAngles(d.x, d.y, view.w, view.h, _a);
    const mid = d.text ? THOUGHT_DEPTH_M : LOGO_DEPTH_M;
    const P = d.text ? TEXT3D.thought : TEXT3D.logo;
    const ph = (s.seq * 0.3819660112501051) % 1, mm = Math.min(1, env.m);
    const drift = driftDepth(t, ph, mid, P.ampM, P.periodS, mm);
    const dep = Math.max(drift, floorAt(_a.az, _a.el, drift, d.w * 0.5 * degPerPx(view.w, view.h)));
    anglesToLocal(_a.az, _a.el, dep, s.mesh.position);
    body.setScale(metresForPx(d.w, view.w, view.h, mid) / 512);   // the 512 px canvas spans the logo's d.w
    s.mesh.renderOrder = orderAt(s.mesh.position, s.seq);
    const dtS = t - s.tT;
    if (dtS > 0) {
      s.tumble.step(dtS, (d.x - s.px) / dtS / DVD_REF_PXS, (d.y - s.py) / dtS / DVD_REF_PXS, mm, t, ph);
      s.px = d.x; s.py = d.y; s.tT = t;
    }
    poseBody(s.mesh, s.tumble.yaw, s.tumble.pitch);
  }

  // ---- where an effect sits in depth: the bubble (live or on its way out) or logo drawn nearest a px point ----
  function fxFind(x, y, anc) {
    let best = null, bd = Infinity;
    for (let i = 0; i < active.length; i++) {
      const s = active[i], b = s.b;
      if (!b || !s.mesh.visible) continue;
      const d = Math.hypot(b.x - x, b.y - y);
      if (d <= Math.max(1, b.size) / 2 && d < bd) { bd = d; best = s; }
    }
    for (let i = 0; i < dvdSlots.length; i++) {
      const s = dvdSlots[i], dv = s.d;
      if (!dv || !s.mesh.visible) continue;
      const d = Math.hypot(dv.x - x, dv.y - y);
      if (d <= Math.max(1, dv.w) / 2 && d < bd) { bd = d; best = s; }
    }
    if (!best) { anc.ref = null; anc.b = null; return false; }
    anc.ref = best; anc.b = best.b || best.d;
    anc.k = best.kS || 1;   // a far-plane bubble is drawn smaller (wave 12): its burst and rings are too
    const p = best.mesh.position;
    anc.x = p.x; anc.y = p.y; anc.z = p.z;
    return true;
  }
  /** Keep an effect's end on its bubble while the slot still draws that bubble (a recycled slot lets go). */
  function fxFollow(anc) {
    const s = anc.ref;
    if (!s || (s.b !== anc.b && s.d !== anc.b)) return false;
    const p = s.mesh.position;
    anc.x = p.x; anc.y = p.y; anc.z = p.z;
    return true;
  }

  function tick(dt) {
    if (!mounted) return;
    dt = Math.max(0, Math.min(0.1, dt || 0));
    t += dt; frameNo++;
    const dtMs = dt * 1000;
    const m = motion();
    const v = port ? port.view(_v) : view;
    if (v.w !== view.w || v.h !== view.h) { view = { w: v.w, h: v.h }; fx.resize(view.w, view.h); }
    env.t = t; env.m = m;
    env.frozen = !!(port && port.frozen);
    env.held = !!(port && port.held);
    readHead();
    readHandRays();
    shared.uTime.value = t;

    // the field-wide filter: the held field (.cf-layer.cf-held) and a detonation's drain
    heldMix += ((env.held ? 1 : 0) - heldMix) * Math.min(1, dt / 0.3);
    if (dimLv && dimStart >= 0) dimAt((t - dimStart) * 1000, dimLv, _dim); else { _dim.sat = 1; _dim.bright = 1; }
    shared.uField.value.set(_dim.sat * (1 - 0.3 * heldMix), _dim.bright * (1 - 0.15 * heldMix));
    fx.setLight(_dim.bright * (1 - 0.15 * heldMix));

    // live bubbles: bind the new, mark the seen
    if (port) {
      for (const b of port.live) {
        let s = byBubble.get(b);
        if (!s) s = bind(b);
        if (s) s.seen = frameNo;
      }
    }
    // the ones that left the field this frame begin their way out
    for (let i = 0; i < active.length; i++) {
      const s = active[i];
      if (!s.exit && s.seen !== frameNo) {
        s.exit = exitKindOf(s.b);
        s.exitAge = 0;
        Object.assign(s.base, s.look);
        byBubble.delete(s.b);   // its living canvas keeps the last picture uploaded; no more uploads
        // a popped film lets go into a few soft droplets that fall away (a detonation makes none: it subtracts)
        if (s.mode === 0 && POP_EXITS.has(s.exit)) {
          const p = s.mesh.position;
          drops.emit(p.x, p.y, p.z, HULL.filmR * s.unit * Math.max(s.look.bx, s.look.by), s.tint, m);
        }
      }
    }
    // draw every active slot; drop the ones whose exit is over
    for (let i = active.length - 1; i >= 0; i--) {
      const s = active[i];
      if (!updateSlot(s, dtMs)) { active.splice(i, 1); releaseSlot(s); }
    }
    uploadLives();
    atlas.flush();
    updateDvds();
    cursorDepth += (cursorDepthWant - cursorDepth) * (1 - Math.exp(-dt / CURSOR_DEPTH_EASE_S));
    fx.frame(dt, port && port.fx && typeof port.fx.peek === 'function' ? port.fx.peek(_pk) : null, m, headL);
    words.frame(dt, view, m);
    drops.frame(dt, _dim.bright * (1 - 0.15 * heldMix));
  }

  /** The distance a pop word starts at: a little nearer than the bubble under (x, y), or the reference shell. */
  function wordDepthAt(x, y) {
    let best = Infinity;
    wordK = 1;
    for (const s of active) {
      const b = s.b;
      if (!b || Math.hypot(b.x - x, b.y - y) > Math.max(1, b.size) / 2) continue;
      if (s.drawDepth < best) { best = s.drawDepth; wordK = s.k; }
    }
    const d = best < Infinity ? best : R;
    return Math.max(DEPTH.nearM - DEPTH.wordLeadM, d - DEPTH.wordLeadM);
  }
  let wordK = 1;   // the plane factor of the bubble wordDepthAt last found (a pop word rises where its bubble is drawn)

  function clearSlots() {
    for (let i = active.length - 1; i >= 0; i--) releaseSlot(active[i]);
    active.length = 0;
    byBubble.clear();
    for (const s of dvdSlots) { if (s.d) dvdBy.delete(s.d); s.d = null; s.mesh.visible = false; }
    fx.clear(); words.clear(); drops.clear();
  }

  // ---- input: the volume as one ray target ----
  const ptrs = new Map();       // pointerId -> { hover, held, inside }
  let activePointer = null;
  const _inv = new THREE.Matrix4();
  const _ray = new THREE.Ray();
  const _lp = new THREE.Vector3();
  const _hitPoint = new THREE.Vector3();
  const _isect = { distance: 0, point: null, object: null, uv: null };
  const _ro = new THREE.Vector3(), _rd = new THREE.Vector3(0, 0, -1);   // the ray being judged, in the root's space
  const _hp = { x: 0, y: 0, t: 0 }, _sc = { x: 0, y: 0, t: 0 };
  // the last few rays this target was cast with, by the world point it answered, so onRay (which hears only that
  // point) judges the very same ray; session.js calls onRay right after casting the pointer it belongs to
  const RAY_MEMORY = 4;
  const rayMem = [];
  for (let i = 0; i < RAY_MEMORY; i++) rayMem.push({ px: NaN, py: NaN, pz: NaN, ox: 0, oy: 0, oz: 0, dx: 0, dy: 0, dz: -1 });
  let rayMemAt = 0;
  function ptr(id) {
    let p = ptrs.get(id);
    if (!p) { p = { hover: null, held: null, inside: false, hand: null, cx: NaN, cy: NaN }; ptrs.set(id, p); }
    return p;
  }
  let pressingHand = null;     // the hand whose press is being handed to the field right now (its pops are its own)
  const handPx = { left: { x: 0, y: 0, t: 0, ok: false }, right: { x: 0, y: 0, t: 0, ok: false } };
  function readHandRays() {
    const hs = xr && xr.hands;
    for (const h of ['left', 'right']) {
      const g = hs && hs[h];
      const ray = g && g.userData && g.userData.tracked ? g.userData.ray : null;
      handPx[h].ok = !!(ray && view.w && rayToPx(ray, handPx[h]));
    }
  }
  /** The hand whose ray made a pop at field px (x, y): the pressing hand, else the nearest ray within reach. */
  function handAt(x, y) {
    if (pressingHand) return pressingHand;
    let best = null, bd = HAND_REACH_PX;
    for (const h of ['left', 'right']) {   // where each hand's ray met the field this frame (xr.hands, read in tick)
      const q = handPx[h];
      if (!q.ok) continue;
      const d = Math.hypot(q.x - x, q.y - y);
      if (d <= bd) { bd = d; best = h; }
    }
    if (best) return best;
    for (const p of ptrs.values()) {
      if (!p.hand || !isFinite(p.cx)) continue;
      const d = Math.hypot(p.cx - x, p.cy - y);
      if (d <= bd) { bd = d; best = p.hand; }
    }
    return best;
  }
  /** The hand holding a bubble (a captured hold), else the pressing hand. */
  function holdHand() {
    for (const p of ptrs.values()) if (p.held && p.hand) return p.hand;
    return pressingHand;
  }
  function hoverCount(b) {
    for (const p of ptrs.values()) if (p.hover === b) return 1;
    return 0;
  }
  function anyHeld() {
    for (const p of ptrs.values()) if (p.held) return true;
    return false;
  }
  /** A world ray -> where it meets the reference shell, in field px (into out), or null. */
  // session.js updates the rig's world matrices after the frame listeners and before it casts the rays
  function rayToPx(ray, out) {
    _inv.copy(root.matrixWorld).invert();
    _ray.copy(ray).applyMatrix4(_inv);
    const o = _ray.origin, d = _ray.direction;
    const tt = raySphere(o.x, o.y, o.z, d.x, d.y, d.z, R);
    if (tt < 0) return null;
    _lp.set(o.x + d.x * tt, o.y + d.y * tt, o.z + d.z * tt);
    localToPx(_lp.x, _lp.y, _lp.z, view.w, view.h, out);
    out.t = tt;
    return out;
  }
  function judgeWorldRay(ray) {
    _inv.copy(root.matrixWorld).invert();
    _ray.copy(ray).applyMatrix4(_inv);
    _ro.copy(_ray.origin); _rd.copy(_ray.direction).normalize();
  }
  /** pxAt for hit.js: where the judged ray crosses bubble b's own distance, in field px, and how far along it. */
  function pxAt(b, out) {
    const s = byBubble.get(b);
    const d = s ? s.drawDepth : R;
    const tt = raySphere(_ro.x, _ro.y, _ro.z, _rd.x, _rd.y, _rd.z, d);
    if (tt < 0) return false;
    const x = _ro.x + _rd.x * tt, y = _ro.y + _rd.y * tt, z = _ro.z + _rd.z * tt;
    if (s && s.k !== 1) planePx(s, b, x, y, z, out);
    else localToPx(x, y, z, view.w, view.h, out);
    out.t = tt;
    return true;
  }
  const _pa = { az: 0, el: 0 };
  /**
   * A point by a far-plane bubble (wave 12) back to field px, about that bubble: its offset in view from where the
   * bubble is drawn, over the size it is drawn at, so the DOM's hit rules (its px circle) hold over what is seen.
   */
  function planePx(s, b, x, y, z, out) {
    const len = Math.hypot(x, y, z) || 1;
    const el = Math.asin(Math.max(-1, Math.min(1, y / len))), az = Math.atan2(x, -z);
    pxToAngles(b.x, b.y, view.w, view.h, _pa);
    const rpp = degPerPx(view.w, view.h) * (Math.PI / 180) * s.kS;
    out.x = b.x + (az - _pa.az * s.k) / rpp;
    out.y = b.y - (el - _pa.el * s.k) / rpp;
    return out;
  }
  /** The judged ray's point on the reference shell, in px (the cursor off the bubbles). */
  function shellPx(out) {
    const tt = raySphere(_ro.x, _ro.y, _ro.z, _rd.x, _rd.y, _rd.z, R);
    if (tt < 0) return false;
    localToPx(_ro.x + _rd.x * tt, _ro.y + _rd.y * tt, _ro.z + _rd.z * tt, view.w, view.h, out);
    out.t = tt;
    return true;
  }
  /** Take up the ray an event's point was answered for (or, failing that, the ray from the rig origin through it). */
  function judgeEventRay(point) {
    for (const m of rayMem) {
      if (m.px === point.x && m.py === point.y && m.pz === point.z) {
        _ro.set(m.ox, m.oy, m.oz); _rd.set(m.dx, m.dy, m.dz);
        return;
      }
    }
    _inv.copy(root.matrixWorld).invert();
    _lp.copy(point).applyMatrix4(_inv);
    _ro.set(0, 0, 0); _rd.copy(_lp).normalize();
  }
  /** What the judged ray presses: the nearest live along it (a held one raised), else the Silk Touch near miss. */
  function pressAlong(out) {
    const top = nearestOnRay(port.live, pxAt, out, _sc);
    if (top) { _pressDirect = true; return top; }
    _flags.held = port.held; _flags.inputLocked = port.inputLocked;
    const near = reachOnRay(port.live, pxAt, port.phys, _flags, out, _sc);
    _pressDirect = false;
    return near;
  }
  let _pressDirect = false;

  const target = new THREE.Object3D();
  target.name = 'xr-field-target';
  _isect.object = target;
  // One analytic test per ray: it meets each live bubble at that bubble's own distance (a ray-sphere test and
  // the DOM's hit rules in px), and answers only over a bubble (or a Silk Touch near miss), at the nearest one's
  // distance, or, while a hold is captured, anywhere on the reference shell (so the hold can see the ray leave).
  target.raycast = (raycaster, intersects) => {
    if (!mounted || !port || !view.w) return;
    judgeWorldRay(raycaster.ray);
    let tt = -1;
    if (pressAlong(_hp)) tt = _hp.t;
    else if (anyHeld()) tt = raySphere(_ro.x, _ro.y, _ro.z, _rd.x, _rd.y, _rd.z, R);
    if (!(tt > 0)) return;
    _lp.set(_ro.x + _rd.x * tt, _ro.y + _rd.y * tt, _ro.z + _rd.z * tt);
    const point = _hitPoint.copy(_lp).applyMatrix4(root.matrixWorld);   // session.js clones it before the next ray
    const distance = raycaster.ray.origin.distanceTo(point);
    if (distance < raycaster.near || distance > raycaster.far) return;
    const m = rayMem[rayMemAt]; rayMemAt = (rayMemAt + 1) % RAY_MEMORY;
    m.px = point.x; m.py = point.y; m.pz = point.z;
    m.ox = _ro.x; m.oy = _ro.y; m.oz = _ro.z; m.dx = _rd.x; m.dy = _rd.y; m.dz = _rd.z;
    _isect.distance = distance; _isect.point = point;
    intersects.push(_isect);
  };
  root.add(target);

  function onRay(evt) {
    if (!port || !evt) return false;
    const p = ptr(evt.pointerId);
    if (evt.hand) p.hand = evt.hand;
    if (evt.point) judgeEventRay(evt.point);
    switch (evt.phase) {
      case 'hover': {
        if (!evt.point) return false;
        // the cursor: on the bubble under the ray (at its distance), else on the reference shell
        const top = nearestOnRay(port.live, pxAt, _hp, _sc);
        if (!top && !shellPx(_hp)) return false;
        p.cx = _hp.x; p.cy = _hp.y;   // where this hand's ray meets the field (whose pop is whose)
        if (activePointer == null || activePointer === evt.pointerId) {
          activePointer = evt.pointerId; port.setCursor(_hp.x, _hp.y);
          const ts = top ? byBubble.get(top) : null;
          cursorDepthWant = ts ? ts.drawDepth : R;   // the ink and the vibe trail are laid at this depth
        }
        if (p.held) {
          const over = pxAt(p.held, _sc) && overBubble(p.held, _sc.x, _sc.y);
          if (p.inside && !over) { const b = p.held; p.held = null; p.inside = false; port.release(b); }   // pointerleave
          else if (!p.inside && over) p.inside = true;
        }
        if (top !== p.hover) { p.hover = top; if (top) port.enter(top); }   // pointerenter (the Brittle shatters)
        return false;
      }
      case 'down': {
        if (!evt.point) return false;
        const b = pressAlong(_hp);
        if (!b) return false;     // not on a bubble: the press goes on to the game's own routing
        activePointer = evt.pointerId;
        port.setCursor(_hp.x, _hp.y);
        p.cx = _hp.x; p.cy = _hp.y;
        pressingHand = p.hand;
        try { port.press(b, _hp.x, _hp.y); } finally { pressingHand = null; }
        p.held = b; p.inside = _pressDirect;
        return true;              // handled: the page never sees this press (no double pop)
      }
      case 'up': {
        const b = p.held;
        p.held = null; p.inside = false;
        if (b && (!evt.point || (pxAt(b, _sc) && overBubble(b, _sc.x, _sc.y)))) port.release(b);   // pointerup on the bubble
        return false;
      }
      case 'leave':
        p.hover = null;
        p.cx = NaN; p.cy = NaN;   // the ray is off the field (a panel, the floor): its pops are not its own
        return false;
      default: return false;
    }
  }

  function onTap(type, d) {
    if (!mounted || !d) return;
    if (type === 'float') { const wd = wordDepthAt(d.x, d.y); words.spawn(d.text, d.x, d.y, d.cls, view, wd, wordK); }
    else if (type === 'burst') fx.burst(d.x, d.y, d.kind, d.size, d.tint);
    else if (type === 'holdRing') fx.holdRing(d.x, d.y, d.size, d.how, d.t);
    else if (type === 'ripple') {
      fx.ripple(d.x, d.y, d.r, d.lifeMs, d.sonar);
      // a ripple a hand cast (its first wave now, the skipping stone's later ones) buzzes that hand
      if (rippleHand && rippleWaves > 0 && t <= rippleUntil) {
        rippleWaves--;
        if (xr && typeof xr.haptic === 'function') xr.haptic(rippleHand, RIPPLE_HAPTIC.v, RIPPLE_HAPTIC.ms);
      }
    }
  }

  // ---- the Ripple from a controller button (grip or the lower face button): one press, one cast ----
  let rippleHand = null, rippleUntil = -1, rippleWaves = 0, ripplesSent = 0;
  const _rp = { x: 0, y: 0, t: 0 };
  function onButton(e) {
    if (!mounted || !port || !e || !e.pressed || !RIPPLE_BUTTONS.has(e.name) || !e.ray || !view.w) return false;
    root.updateWorldMatrix(true, false);
    const c = rayToPx(e.ray, _rp);   // where THAT controller's ray meets the field, in field px
    if (!c) return false;
    rippleHand = e.hand === 'left' || e.hand === 'right' ? e.hand : null;
    rippleUntil = t + RIPPLE_HAPTIC.windowS;
    rippleWaves = 3;   // the cast and, with the skipping stone, its two more waves
    const sent = sendRipple(win, c.x, c.y, { pointerId: e.pointerId, payload: { ray: e.ray, pointerId: e.pointerId } });
    if (sent) ripplesSent++;
    return sent;
  }

  /** placeOf for the module export: the drawn slot for a bubble id, a bubble or a field px point, in rig space. */
  const _rigP = new THREE.Vector3();
  function slotFor(ref) {
    if (ref == null) return null;
    if (typeof ref === 'number') {
      for (const s of active) if (s.b && bubbleIds.get(s.b) === ref && s.mesh.visible) return s;
      return null;
    }
    if (typeof ref !== 'object') return null;
    if (ref.spec || ref.wrap) {
      const s = byBubble.get(ref) || active.find((q) => q.b === ref);
      return s && s.mesh.visible ? s : null;
    }
    if (isFinite(ref.x) && isFinite(ref.y)) {
      let best = null, bd = Infinity;
      for (const s of active) {
        const b = s.b;
        if (!b || !s.mesh.visible) continue;
        const d = Math.hypot(b.x - ref.x, b.y - ref.y);
        if (d <= Math.max(1, b.size) / 2 && d < bd) { bd = d; best = s; }
      }
      return best;
    }
    return null;
  }
  function placeInRig(ref) {
    if (!mounted) return null;
    const s = slotFor(ref);
    if (!s) return null;
    _rigP.copy(s.mesh.position);
    const top = xr && xr.rig;
    for (let o = root; o && o !== top; o = o.parent) {
      if (o.matrixAutoUpdate) o.updateMatrix();
      _rigP.applyMatrix4(o.matrix);
    }
    return { x: _rigP.x, y: _rigP.y, z: _rigP.z };
  }
  function onFeelEvt(e) {
    const d = e && e.detail;
    if (d && d.kind === 'detonate') { dimLv = dimLevels(motion()); dimStart = t; }
  }
  function onFieldEvt(e) {
    const d = e && e.detail;
    if (mounted && d && d.kind === 'emotes' && motion() > 0) fx.emotes(d.x, d.y, d.count);
  }

  // the ripple's reach (lane DESCENT): the ripple's centre on the reference shell and bubble b where it is drawn, by
  // their angle from the head; a bubble not drawn (or leaving) answers null and keeps the flat distance
  const _rc = { x: 0, y: 0, z: 0 }, _ra = { az: 0, el: 0 };
  function rippleReachOf(b, x, y) {
    const s = byBubble.get(b);
    if (!s || s.exit || !s.mesh || !view) return null;
    pxToAngles(x, y, view.w, view.h, _ra);
    anglesToLocal(_ra.az, _ra.el, R, _rc);
    const rpp = degPerPx(view.w, view.h) * (Math.PI / 180);
    const size = Math.max(1, b.size);
    return rippleReachPx(_rc, s.mesh.position, headL, rpp, size, size * (s.kS || 1));
  }
  function attachPort() {
    if (!port || !mounted) return;
    port.setDomShown(false);
    port.setCursorFromRay((xp) => {
      if (!xp || !xp.ray) return null;
      const c = rayToPx(xp.ray, _cur);
      if (c && xp.pointerId != null) activePointer = xp.pointerId;
      return c;
    });
    offTap = port.listen(onTap);
    if (typeof port.setRippleReach === 'function') port.setRippleReach(rippleReachOf);   // lane DESCENT
    const v0 = port.view(_v);
    view = { w: v0.w, h: v0.h };
    fx.resize(view.w, view.h);
  }
  function detachPort() {
    if (offTap) { try { offTap(); } catch (e) { /* ignore */ } offTap = null; }
    if (port) {
      for (const p of ptrs.values()) if (p.held) { const b = p.held; p.held = null; try { port.release(b); } catch (e) { /* ignore */ } }
      try { port.setCursorFromRay(null); } catch (e) { /* ignore */ }
      try { if (typeof port.setRippleReach === 'function') port.setRippleReach(null); } catch (e) { /* ignore */ }
      try { port.setDomShown(true); } catch (e) { /* ignore */ }
    }
    ptrs.clear();
    activePointer = null;
  }

  function setPort(next) {
    if (next === port) return;
    if (mounted) { detachPort(); clearSlots(); }
    port = next || null;
    if (mounted) attachPort();
  }

  function mount(into) {
    if (mounted) return;
    mounted = true;
    parent = into || xr.rigLocked;
    parent.add(root);
    root.visible = true;
    removeTarget = xr.addRayTarget({ object3D: target, onRay });
    if (win) { win.addEventListener('dtrh:feel', onFeelEvt); win.addEventListener('dtrh:field', onFieldEvt); }
    attachPort();
    livePresenter = api;
  }

  function unmount() {
    if (!mounted) return;
    if (livePresenter === api) livePresenter = null;
    detachPort();
    clearSlots();
    mounted = false;
    rippleHand = null; rippleWaves = 0; pressingHand = null;
    if (removeTarget) { try { removeTarget(); } catch (e) { /* ignore */ } removeTarget = null; }
    if (win) { win.removeEventListener('dtrh:feel', onFeelEvt); win.removeEventListener('dtrh:field', onFieldEvt); }
    if (parent) parent.remove(root);
    parent = null;
    // free every texture and material the presenter made
    for (const s of slots) { s.mat.dispose(); root.remove(s.mesh); }
    slots.length = 0; free.length = 0;
    for (const list of lifePool.values()) for (const tex of list) tex.dispose();
    lifePool.clear();
    for (const e of spriteTex.values()) if (e.tex) e.tex.dispose();
    spriteTex.clear();
    dirtyUrls.clear(); cleanUrls.clear();
    for (const s of dvdSlots) { if (s.body) s.body.dispose(); s.tex.dispose(); s.mat.dispose(); root.remove(s.hull); }
    dvdSlots.length = 0; dvdBy.clear();
    fx.dispose(); words.dispose(); drops.dispose(); atlas.dispose(); geometry.dispose();
    disposed = true;
  }

  function stats() {
    let visible = 0;
    for (const s of active) if (s.mesh.visible) visible++;
    let dvd = 0;
    for (const s of dvdSlots) if (s.mesh.visible) dvd++;
    return {
      slots: slots.length, active: active.length, live: byBubble.size, visible,
      drawCalls: visible + dvd + fx.draws + words.live + (drops.mesh.visible ? 1 : 0), fxDraws: fx.draws,
      lifeUploads, lifeUploadsTotal, fxUploads: fx.uploads, wordUploads: words.uploads,
      spriteTextures: spriteTex.size, spareLifeTextures: [...lifePool.values()].reduce((a, l) => a + l.length, 0),
      lifeTextures: active.filter((s) => s.lifeTex).length,
      droplets: drops.live, dropletsEmitted: drops.emitted,
      disposed,
    };
  }

  /** Where a bubble floats (tests and debug): { depth, drawDepth, base, mode, unit, mesh } or null. */
  function placeOf(b) {
    const s = byBubble.get(b) || active.find((q) => q.b === b);
    return s ? { depth: s.depth, drawDepth: s.drawDepth, base: s.depthBase, mode: s.mode, unit: s.unit, mesh: s.mesh,
      plane: s.plane, k: s.k, kS: s.kS } : null;
  }

  const api = { mount, unmount, tick, setPort, target, onRay, stats, placeOf, root, words, fx,
    onButton, handAt, holdHand, placeInRig, get ripplesSent() { return ripplesSent; },
    get port() { return port; }, get mounted() { return mounted; } };
  return api;
}

/**
 * Wire an xr session (engine/xr/session.js contract) to the live chaos field: mount on 'start', tick on
 * 'frame', unmount on 'end' (a new presenter each session, so nothing outlives the session).
 */
export function installXrField({ THREE, xr, onField = onChaosField, ...opts } = {}) {
  if (!xr || typeof xr.on !== 'function') return null;
  let port = null;
  let field = null;
  let offFrame = null, offButton = null, feel = null;
  const offField = onField((p) => { port = p; if (field) field.setPort(p); });
  const onStart = () => {
    if (field) return;
    field = createXrField({ THREE, xr, port, ...opts });
    field.mount(xr.rigLocked);
    offFrame = xr.on('frame', (dt) => { if (field) field.tick(dt); });
    // wave 9 (lane H): the Ripple on grip / lower face button, and the hands' buzz, where the session has them
    try { offButton = xr.on('button', (e) => { if (field) field.onButton(e); }); } catch (e) { offButton = null; }   // an older xr has no 'button'
    if (typeof xr.haptic === 'function') {
      const f = field;
      feel = createHandFeel({ xr, win: opts.win !== undefined ? opts.win : (typeof window !== 'undefined' ? window : null),
        handAt: (x, y) => f.handAt(x, y), holdHand: () => f.holdHand() });
    }
  };
  const onEnd = () => {
    if (offFrame) { try { offFrame(); } catch (e) { /* ignore */ } offFrame = null; }
    if (offButton) { try { offButton(); } catch (e) { /* ignore */ } offButton = null; }
    if (feel) { try { feel.dispose(); } catch (e) { /* ignore */ } feel = null; }
    if (field) { field.unmount(); field = null; }
  };
  const offStart = xr.on('start', onStart);
  const offEnd = xr.on('end', onEnd);
  if (xr.presenting) onStart();
  return {
    field: () => field,
    feel: () => feel,
    dispose() {
      onEnd();
      for (const off of [offField, offStart, offEnd]) { try { if (typeof off === 'function') off(); } catch (e) { /* ignore */ } }
    },
  };
}

let installed = null;
/** Loaded by chaosField.js when the page is not hosted: bring in three and the session, then wait for 'start'. */
export async function autoInstall() {
  if (installed) return installed;
  installed = (async () => {
    const [THREE, session] = await Promise.all([import('three'), import('../engine/xr/session.js')]);
    const xr = session && session.xr;
    if (!xr) return null;
    return installXrField({ THREE, xr });
  })().catch(() => null);
  return installed;
}
